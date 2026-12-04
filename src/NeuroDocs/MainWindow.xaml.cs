using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;
using NeuroDocs.Vistas;

namespace NeuroDocs;

public partial class MainWindow : Window
{
    private static readonly string RutaPlantilla =
        Path.Combine(AppContext.BaseDirectory, "Plantillas", "PlantillaPlanRehabilitacion.docx");

    private readonly PdfTextExtractor _extractor = new();
    private readonly HistoriaClinicaParser _historiaParser = new();
    private readonly LectorOrden _lectorOrden = new();
    private readonly FirmaExtractor _firmaExtractor = new();
    private readonly GeneradorPlanWord _generador = new();
    private readonly ConvertidorPdfWord _convertidorPdf = new();

    private (DatosPaciente Paciente, DatosOrden Orden, Firma? Firma, string RutaExamen)? _lectura;
    private ResultadoWindow? _ventanaResultado;
    private int _versionLectura;   // descarta lecturas viejas si cambian los archivos mientras se leen
    private static readonly string RutaPlantillaInforme =
    Path.Combine(AppContext.BaseDirectory, "Plantillas", "PlantillaInformeEvolucion.docx");

    private readonly GeneradorInformeWord _generadorInforme = new();
    private TipoInforme? _tipoRedactado; // con qué tipo se redactó el texto actual

    private TipoInforme TipoSeleccionado =>
        TipoFinalRadio.IsChecked == true ? TipoInforme.Final : TipoInforme.EvolucionMensual;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = $"v{InfoAplicacion.Version}";
        VersionText.ToolTip = InfoAplicacion.VersionCompleta;
        InicializarEmisionPlan();
        SesionesTerapiaCombo.ItemsSource = Enumerable.Range(1, 20).ToList();
        MesesTerapiaCombo.ItemsSource = Enumerable.Range(1, 12).ToList();
        ActualizarConteos();
        ActualizarConteosInforme();
        ActualizarPasos();
        InicializarEntorno();
        InicializarBloqueo();
    }

    // ───────────── Paso 1: documentos del paciente ─────────────

    private async void DocumentoPaciente_RutaCambiada(object? sender, EventArgs e)
    {
        // Un ECC nuevo es un paciente nuevo: los informes y las funciones del anterior no deben arrastrarse.
        if (sender == HistoriaSelector) LimpiarDatosDelPacienteAnterior();

        // El segundo examen es opcional: al quitarlo vuelve a quedar solo el botón "Agregar".
        if (sender == Historia2Selector && Historia2Selector.Ruta is null)
        {
            Historia2Selector.Visibility = Visibility.Collapsed;
            AgregarExamenButton.Visibility = Visibility.Visible;
        }

        await LeerDocumentosAsync();
    }

    private void AgregarExamenButton_Click(object sender, RoutedEventArgs e)
    {
        Historia2Selector.Visibility = Visibility.Visible;
        AgregarExamenButton.Visibility = Visibility.Collapsed;
    }

    private void AgregarInformeButton_Click(object sender, RoutedEventArgs e)
    {
        Informe2Selector.Visibility = Visibility.Visible;
        AgregarInformeButton.Visibility = Visibility.Collapsed;
    }

    private void LimpiarDatosDelPacienteAnterior()
    {
        Informe1Selector.Limpiar();
        Informe2Selector.Limpiar();
        ConservadosTextBox.Clear();
        AlteradosTextBox.Clear();
        _planConIA = false;
        _informeConIA = false;

        EvaluacionSelector.Limpiar();
        CondicionTextBox.Clear();
        PlanTextBox.Clear();
        TipoMensualRadio.IsChecked = true;
        _tipoRedactado = null;
    }

    /// <summary>Lee ECC y CUPS automáticamente en cuanto ambos están seleccionados.</summary>
    private async Task LeerDocumentosAsync()
    {
        int version = ++_versionLectura;

        _lectura = null;
        ActualizarBotonesGenerar();
        _ventanaResultado?.Close();
        OcultarAviso();

        if (HistoriaSelector.Ruta is not { } rutaHistoria || OrdenSelector.Ruta is not { } rutaOrden)
        {
            ResumenBorder.Visibility = Visibility.Collapsed;
            return;
        }

        MostrarResumenCargando();

        string? rutaHistoria2 = Historia2Selector.Ruta;

        try
        {
            var lectura = await Task.Run(() =>
            {
                var examenes = new[] { rutaHistoria, rutaHistoria2 }.OfType<string>()
                    .Select(LeerExamen).ToList();
                var combinados = CombinadorExamenes.Combinar(examenes[0].Examen, examenes.ElementAtOrDefault(1).Examen);

                // Firma del examen principal; si no la trae, la del otro.
                Firma? firma = null;
                foreach (var (examen, lineas) in examenes.OrderByDescending(x => x.Examen == combinados.Principal))
                {
                    firma = _firmaExtractor.Extraer(examen.Ruta, lineas);
                    if (firma is not null) break;
                }

                _lectorOrden.TryParse(_extractor.ExtractLines(rutaOrden), out var ordenLeida);
                return (Combinados: combinados, Orden: ordenLeida, Firma: firma);
            });

            if (version != _versionLectura) return;

            if (lectura.Orden is not { } orden)
            {
                ResumenBorder.Visibility = Visibility.Collapsed;
                MostrarAviso(TipoAviso.Error, LectorOrden.MensajeNoReconocido);
                return;
            }

            var paciente = lectura.Combinados.Paciente;
            _lectura = (paciente, orden, lectura.Firma, lectura.Combinados.Principal.Ruta);
            MostrarResumen(paciente, orden);
            ActualizarBotonesGenerar();

            var advertencias = lectura.Combinados.Avisos.ToList();
            advertencias.AddRange(ValidadorDocumentos.Validar(paciente, orden));
            if (lectura.Firma is null)
                advertencias.Add("No se encontró la firma del profesional en la historia clínica.");

            // Antes de guardar nada: ¿paciente nuevo o registrado? ¿la orden ya se usó?
            var estado = EvaluarEstadoEnBase(paciente, orden);
            if (estado.OrdenRepetida is { } repetida)
                MostrarAviso(TipoAviso.Error, string.Join(Environment.NewLine, advertencias.Prepend(repetida)));
            else if (advertencias.Count > 0)
                MostrarAviso(TipoAviso.Advertencia, string.Join(Environment.NewLine, advertencias));
            if (orden.TiempoPorDefecto)
                MostrarEditorTiempo(orden);
            if (orden.AvisoNumeroOrden is not null)
                MostrarEditorNumeroOrden(orden);
        }
        catch (Exception ex)
        {
            if (version != _versionLectura) return;

            ResumenBorder.Visibility = Visibility.Collapsed;
            MostrarAviso(TipoAviso.Error, $"No se pudieron leer los documentos: {ex.Message}");
        }
    }
    private (ExamenLeido Examen, IReadOnlyList<PdfLine> Lineas) LeerExamen(string ruta)
    {
        var lineas = _extractor.ExtractLines(ruta);
        int longitud = lineas.Sum(l => l.Text.Length);
        return (new ExamenLeido(ruta, _historiaParser.Parse(lineas), longitud), lineas);
    }

    private void ActualizarBotonesGenerar()
    {
        bool listo = _lectura is not null;
        GenerarButton.IsEnabled = listo;
        GenerarInformeButton.IsEnabled = listo;
        ActualizarPasos();
    }

    /// <summary>
    /// El módulo se elige en el menú lateral. Plan e Informe comparten la tarjeta de documentos y cambian la de
    /// los pasos 2 y 3; Pacientes ocupa todo el contenido.
    /// </summary>
    private void Modo_Checked(object sender, RoutedEventArgs e)
    {
        if (TarjetaPlan is null || TarjetaInforme is null || PacientesVista is null || SeguimientoVista is null) return; // durante la construcción

        bool pacientes = PacientesModoRadio.IsChecked == true;
        bool seguimiento = SeguimientoModoRadio.IsChecked == true;
        bool informe = InformeModoRadio.IsChecked == true;
        bool documentos = !pacientes && !seguimiento;

        PacientesVista.Visibility = pacientes ? Visibility.Visible : Visibility.Collapsed;
        SeguimientoVista.Visibility = seguimiento ? Visibility.Visible : Visibility.Collapsed;
        VistaDocumentos.Visibility = documentos ? Visibility.Visible : Visibility.Collapsed;
        PasosPanel.Visibility = documentos ? Visibility.Visible : Visibility.Collapsed;
        LimpiarButton.Visibility = documentos ? Visibility.Visible : Visibility.Collapsed;

        if (pacientes)
        {
            PacientesVista.Recargar();
            Aparecer(PacientesVista);
            return;
        }
        if (seguimiento)
        {
            SeguimientoVista.Recargar();
            Aparecer(SeguimientoVista);
            return;
        }

        TarjetaPlan.Visibility = informe ? Visibility.Collapsed : Visibility.Visible;
        TarjetaInforme.Visibility = informe ? Visibility.Visible : Visibility.Collapsed;
        Aparecer(informe ? TarjetaInforme : TarjetaPlan);
        ActualizarPasos();
    }

    private void MostrarResumenCargando()
    {
        ResumenNombreText.Text = "Leyendo documentos…";
        ResumenDetalleText.Text = "";
        ResumenAvatar.Visibility = Visibility.Collapsed;
        LecturaProgress.Visibility = Visibility.Visible;
        VerDatosButton.Visibility = Visibility.Collapsed;
        EstadoBaseEtiqueta.Visibility = Visibility.Collapsed;
        GuardarBaseButton.Visibility = Visibility.Collapsed;
        ResumenBorder.Visibility = Visibility.Visible;
    }

    /// <summary>"Laura Pérez Ríos" → "LP".</summary>
    private static string Iniciales(string nombre) => PacientesVista.Iniciales(nombre);

    private void MostrarResumen(DatosPaciente paciente, DatosOrden orden)
    {
        ResumenNombreText.Text = paciente.Campos.TryGetValue(CamposPaciente.Nombre, out var nombre)
            ? nombre
            : "(nombre no encontrado)";

        ResumenDetalleText.Text = DetalleResumen(paciente, orden);
        ResumenIniciales.Text = nombre is null ? "?" : Iniciales(nombre);
        ResumenAvatar.Visibility = Visibility.Visible;
        LecturaProgress.Visibility = Visibility.Collapsed;
        VerDatosButton.Visibility = Visibility.Visible;
        Aparecer(ResumenBorder);
    }

    private static string DetalleResumen(DatosPaciente paciente, DatosOrden orden)
    {
        // "C.C. 1234567, Ciudad Ejemplo – Atlántico." o "C.C 1234567. San Andrés- Santander." → "CC 1234567"
        string documento = !paciente.Campos.TryGetValue(CamposPaciente.Identificacion, out var id)
            ? "Documento no encontrado"
            : DocumentoIdentidad.TryLeer(id, out var leido) ? leido.ToString() : id.Split(',')[0].Trim();

        string terapia = orden is { SesionesMensuales: { } s, Meses: { } m }
            ? $"{s} {(s == 1 ? "sesión" : "sesiones")} × {m} {(m == 1 ? "mes" : "meses")}"
            : "Terapia no encontrada";

        return $"{documento} · CIE-10 {orden.Cie10Codigo ?? "—"} · {terapia}";
    }

    // ───────────── Tiempo de terapia por defecto ─────────────

    private bool _ajustandoTiempo; // evita aplicar cambios mientras se cargan los valores en los combos

    /// <summary>
    /// La orden no trae sesiones ni meses: se usó el valor por defecto (10 × 1). Algunos pacientes
    /// vienen por menos sesiones, así que el aviso permite corregirlo antes de generar.
    /// </summary>
    private void MostrarEditorTiempo(DatosOrden orden)
    {
        _ajustandoTiempo = true;
        SesionesTerapiaCombo.SelectedItem = orden.SesionesMensuales;
        MesesTerapiaCombo.SelectedItem = orden.Meses;
        _ajustandoTiempo = false;
        _lineaTiempoAviso = ValidadorDocumentos.MensajeTiempoPorDefecto;
        TiempoTerapiaPanel.Visibility = Visibility.Visible;
    }

    private void TiempoTerapia_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_ajustandoTiempo || _lectura is not { } lectura) return;
        if (SesionesTerapiaCombo.SelectedItem is not int sesiones || MesesTerapiaCombo.SelectedItem is not int meses) return;

        // Elegido a mano: ya no es un valor por defecto (VerDatos deja de advertirlo).
        var orden = lectura.Orden with { SesionesMensuales = sesiones, Meses = meses, TiempoPorDefecto = false };
        _lectura = (lectura.Paciente, orden, lectura.Firma, lectura.RutaExamen);
        ResumenDetalleText.Text = DetalleResumen(lectura.Paciente, orden);

        string linea = $"Tiempo de terapia ajustado a mano: {sesiones} {(sesiones == 1 ? "sesión mensual" : "sesiones mensuales")} " +
                       $"por {meses} {(meses == 1 ? "mes" : "meses")}.";
        AvisoText.Text = AvisoText.Text.Replace(_lineaTiempoAviso, linea);
        _lineaTiempoAviso = linea;
    }

    private string _lineaTiempoAviso = ""; // la línea del aviso que habla del tiempo de terapia

    // ───────────── Número de la orden de cobro ilegible ─────────────

    private bool _ajustandoNumero;

    /// <summary>
    /// El portal a veces imprime el nombre del paciente encima del número de la orden. Si tampoco se pudo
    /// confirmar con el código de barras, el aviso pide escribirlo (o confirmar el que se leyó).
    /// </summary>
    private void MostrarEditorNumeroOrden(DatosOrden orden)
    {
        _ajustandoNumero = true;
        NumeroOrdenBox.Text = orden.NumeroOrden ?? "";
        _ajustandoNumero = false;
        NumeroOrdenEstadoText.Text = "Ejemplo: 2696-443667602";
        NumeroOrdenPanel.Visibility = Visibility.Visible;
    }

    private void NumeroOrdenBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_ajustandoNumero || _lectura is not { } lectura) return;

        string numero = System.Text.RegularExpressions.Regex.Replace(NumeroOrdenBox.Text, @"\s", "");
        if (!OrdenCobroParser.FormatoNumeroOrden.IsMatch(numero))
        {
            NumeroOrdenEstadoText.Text = "Ejemplo: 2696-443667602";
            return;
        }

        // Escrito o confirmado a mano: ya no hay aviso pendiente sobre el número.
        var orden = lectura.Orden with { NumeroOrden = numero, AvisoNumeroOrden = null };
        _lectura = (lectura.Paciente, orden, lectura.Firma, lectura.RutaExamen);

        var (_, repetida) = EvaluarEstadoEnBase(lectura.Paciente, orden);
        NumeroOrdenEstadoText.Text = repetida ?? "✓ Número listo";
    }

    private void VerDatosButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lectura is not { } lectura) return;

        var plan = ConstruirPlan(lectura.Paciente, lectura.Orden, lectura.Firma);
        MostrarResultado(Formatear(plan, ValidadorDocumentos.Validar(lectura.Paciente, lectura.Orden)));
    }

    private void InicializarEmisionPlan()
    {
        var hoy = DateTime.Today;

        MesCombo.ItemsSource = Enumerable.Range(1, 12)
            .Select(m => new OpcionMes(m, FormatoFecha.NombreMes(m)))
            .ToList();
        AnioCombo.ItemsSource = Enumerable.Range(hoy.Year - 1, 3).ToList();

        SeleccionarMesActual();
    }

    private void SeleccionarMesActual()
    {
        MesCombo.SelectedValue = DateTime.Today.Month;
        AnioCombo.SelectedItem = DateTime.Today.Year;
    }

    private DateOnly EmisionPlan => new((int)AnioCombo.SelectedItem, (int)MesCombo.SelectedValue, 1);

    // ───────────── Paso 2: funciones con IA ─────────────

    private List<string> RutasInformes =>
        new[] { Informe1Selector.Ruta, Informe2Selector.Ruta }.OfType<string>().ToList();

    private void Informe_RutaCambiada(object? sender, EventArgs e)
    {
        if (sender == Informe2Selector && Informe2Selector.Ruta is null)
        {
            Informe2Selector.Visibility = Visibility.Collapsed;
            AgregarInformeButton.Visibility = Visibility.Visible;
        }

        SugerirIAButton.IsEnabled = RutasInformes.Count > 0;
    }

    private async void SugerirIAButton_Click(object sender, RoutedEventArgs e)
    {
        var rutas = RutasInformes;
        if (rutas.Count == 0) return;

        bool hayTexto = !string.IsNullOrWhiteSpace(ConservadosTextBox.Text)
                     || !string.IsNullOrWhiteSpace(AlteradosTextBox.Text);
        if (hayTexto &&
            Dialogo.Mostrar("Esto reemplazará lo que hay en Conservados y Alterados. ¿Continuar?", "Sugerir con IA",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        SugerirIAButton.IsEnabled = false;
        MostrarPensando(PensandoPlan, true);
        MostrarAviso(TipoAviso.Informacion, "Consultando a Gemini…");
        try
        {
            var clasificador = new ClasificadorFuncionesGemini(AjustesUsuario.CargarGemini(), LectorEvaluacion.LeerTexto);
            var funciones = await clasificador.ClasificarAsync(rutas);

            ConservadosTextBox.Text = string.Join(Environment.NewLine, funciones.Conservados);
            AlteradosTextBox.Text = string.Join(Environment.NewLine, funciones.Alterados);
            _planConIA = true;
            Aparecer(ColumnasPlan);

            MostrarAviso(TipoAviso.Advertencia, "Sugerencia lista. Revisa ambas listas antes de generar el plan.");
        }
        catch (Exception ex) 
        { 
            MostrarErrorIA(ex); 
        }
        finally
        {
            MostrarPensando(PensandoPlan, false);
            SugerirIAButton.IsEnabled = RutasInformes.Count > 0;
        }
    }

    private void Funciones_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ActualizarConteos();

    private void ActualizarConteos()
    {
        // TextChanged puede dispararse mientras se construye la ventana, antes de que existan los contadores.
        if (ConservadosConteo is null || AlteradosConteo is null) return;

        ConservadosConteo.Text = DescribirConteo(ListaTexto.ParsearItems(ConservadosTextBox.Text).Count);
        AlteradosConteo.Text = DescribirConteo(ListaTexto.ParsearItems(AlteradosTextBox.Text).Count);
        ActualizarPasos();
    }

    private static string DescribirConteo(int cantidad) => cantidad == 1 ? "1 ítem" : $"{cantidad} ítems";

    // ───────────── Paso 3: generar ─────────────

    private async void GenerarButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lectura is not { } lectura) return;
        string rutaHistoria = lectura.RutaExamen;
        if (!ExistePlantilla(RutaPlantilla)) return;

        var plan = ConstruirPlan(lectura.Paciente, lectura.Orden, lectura.Firma);

        if (plan.Funciones.Conservados.Count == 0 && plan.Funciones.Alterados.Count == 0 &&
            Dialogo.Mostrar("No hay funciones conservadas ni alteradas. ¿Generar de todas formas?",
                            "Funciones vacías", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        if (plan.Firma is null &&
            Dialogo.Mostrar("No se encontró la firma en la historia clínica. ¿Generar el plan sin firma?",
                            "Firma no encontrada", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        await GenerarPdfAsync(
            NombreSugerido(plan.Paciente, rutaHistoria, plan.EmisionPlan, "PlanReha"),
            GuardarWordCheckBox.IsChecked == true,
            rutaDocx => _generador.Generar(RutaPlantilla, rutaDocx, plan),
            ClaseDocumento.Plan,
            JsonSerializer.Serialize(new { conservados = plan.Funciones.Conservados, alterados = plan.Funciones.Alterados }),
            _planConIA ? OrigenTexto.Gemini : OrigenTexto.Manual);
    }

    /// <summary>
    /// Registra al paciente (si hace falta), crea el Word y el PDF en su carpeta del mes y los anota en la base.
    /// Un solo archivo por documento: regenerar el del mismo mes lo reemplaza.
    /// </summary>
    private async Task GenerarPdfAsync(string nombreBase, bool conservarWord, Action<string> crearDocx,
                                       ClaseDocumento clase, string contenido, OrigenTexto origen)
    {
        if (GuardarEnBase(mostrarResultado: false) is not { } paciente) return;

        var carpeta = _entorno.Documentos;
        if (carpeta.ProbarEscritura() is { } sinEscritura)
        {
            MostrarAviso(TipoAviso.Error, sinEscritura);
            return;
        }
        string mes = MesDeOrden.Clave(EmisionPlan);
        string relativaPdf = carpeta.RutaRelativa(paciente, mes, nombreBase + ".pdf");
        string rutaPdf = carpeta.PrepararDestino(relativaPdf);
        if (File.Exists(rutaPdf) &&
            Dialogo.Mostrar($"Ya existe «{Path.GetFileName(rutaPdf)}» en la carpeta del paciente (creado el " +
                            $"{File.GetLastWriteTime(rutaPdf):d 'de' MMMM 'a las' h:mm tt}).\n\nSi sigues, se reemplaza por el nuevo. ¿Reemplazarlo?",
                            "Documento ya generado", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        string? relativaDocx = conservarWord ? Path.ChangeExtension(relativaPdf, ".docx") : null;
        string rutaDocx = relativaDocx is not null
            ? carpeta.PrepararDestino(relativaDocx)
            : Path.Combine(Path.GetTempPath(), $"NeuroDocs_{Guid.NewGuid():N}.docx");

        GenerarButton.IsEnabled = false;
        GenerarInformeButton.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        MostrarAviso(TipoAviso.Informacion, "Generando el documento…");
        try
        {
            await Task.Run(() => crearDocx(rutaDocx));
            await _convertidorPdf.ConvertirAsync(rutaDocx, rutaPdf);
            if (!conservarWord && File.Exists(Path.ChangeExtension(rutaPdf, ".docx")))
                relativaDocx = null; // un Word de una generación anterior queda, pero no se registra como de esta

            _entorno.RegistroDocumentos.Registrar(paciente.Id, clase, mes, relativaPdf, relativaDocx,
                CarpetaDocumentos.Sha256(rutaPdf), AutorCambio.Usuario, contenido, origen);

            MostrarAvisoDocumentoGenerado(rutaPdf);
        }
        catch (IOException ex)
        {
            MostrarAviso(TipoAviso.Error, $"No se pudo guardar el documento. Si el PDF o el Word están abiertos, ciérralos e intenta de nuevo. ({ex.Message})");
        }
        catch (COMException ex)
        {
            MostrarAviso(TipoAviso.Error, $"Word no pudo exportar el PDF. Si el PDF está abierto en otro programa, ciérralo. ({ex.Message})");
        }
        catch (Exception ex)
        {
            MostrarAviso(TipoAviso.Error, $"No se pudo generar el documento: {ex.Message}");
        }
        finally
        {
            Mouse.OverrideCursor = null;
            ActualizarBotonesGenerar();

            if (!conservarWord)
            {
                try { File.Delete(rutaDocx); } catch (IOException) { }
            }
        }
    }

    /// <summary>Aviso final: el documento ya está en la carpeta del paciente; se puede abrir, ver o copiar a otro lado.</summary>
    private void MostrarAvisoDocumentoGenerado(string rutaPdf)
    {
        string donde = _entorno.EsPrueba ? "en la carpeta temporal del modo de prueba" : "en la carpeta del paciente";
        string mensaje = $"Documento guardado {donde}: {Path.GetFileName(rutaPdf)}";
        var acciones = new List<(string, Action)>
        {
            ("Abrir", () => PacientesVista.Abrir(rutaPdf)),
            ("Mostrar en la carpeta", () => PacientesVista.MostrarEnCarpeta(rutaPdf)),
            ("Guardar copia en…", () => GuardarCopia(rutaPdf)),
        };

        // Lo importante del registro no se tapa: la orden repetida (rojo) o los datos distintos (amarillo).
        var tipo = TipoAviso.Exito;
        if (_ordenRepetidaPendiente is { } repetida)
        {
            tipo = TipoAviso.Error;
            mensaje = repetida + Environment.NewLine + mensaje;
        }
        else if (_diferenciasPendientes is { } pendientes)
        {
            tipo = TipoAviso.Advertencia;
            mensaje += Environment.NewLine +
                $"Los documentos traen {pendientes.Diferencias.Count} dato(s) distintos a los guardados: " +
                string.Join(", ", pendientes.Diferencias.Select(d => d.Etiqueta)) + ".";
            acciones.Add(("Revisar datos", () => RevisarDiferencias(pendientes.Paciente, pendientes.Diferencias)));
        }
        MostrarAviso(tipo, mensaje, acciones.ToArray());
    }

    /// <summary>Copia suelta para enviar o dejar en otro lado; la app no la sigue. En prueba, el nombre empieza por "Prueba-".</summary>
    private void GuardarCopia(string rutaPdf)
    {
        var dialogo = new SaveFileDialog
        {
            Title = "Guardar una copia",
            Filter = "Documento PDF (*.pdf)|*.pdf",
            FileName = _entorno.NombreCopia(Path.GetFileName(rutaPdf)),
        };
        if (dialogo.ShowDialog() != true) return;
        try
        {
            File.Copy(rutaPdf, dialogo.FileName, overwrite: true);
            MostrarAviso(TipoAviso.Exito, $"Copia guardada: {dialogo.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MostrarAviso(TipoAviso.Error, $"No se pudo guardar la copia: {ex.Message}");
        }
    }

    private bool ExistePlantilla(string ruta)
    {
        if (File.Exists(ruta)) return true;

        MostrarAviso(TipoAviso.Error, $"No se encontró la plantilla en: {ruta}");
        return false;
    }

    private DatosPlan ConstruirPlan(DatosPaciente paciente, DatosOrden orden, Firma? firma) =>
        new(paciente, orden, EmisionPlan,
            new FuncionesEvaluadas(
                ListaTexto.ParsearItems(ConservadosTextBox.Text),
                ListaTexto.ParsearItems(AlteradosTextBox.Text)),
            firma);

    /// <summary>
    /// Nombre del paciente sin espacios + tipo + mes/año: "OscarminMuñozJimenezEVMOctubre2026".
    /// Se toma del ECC y no del nombre del archivo, que puede traer el nombre de un examen.
    /// </summary>
    private static string NombreSugerido(DatosPaciente paciente, string rutaHistoria, DateOnly emision, string tipoDocumento)
    {
        string nombre = paciente.Campos.TryGetValue(CamposPaciente.Nombre, out var delEcc) && !string.IsNullOrWhiteSpace(delEcc)
            ? delEcc
            : Path.GetFileNameWithoutExtension(rutaHistoria);
        if (nombre.EndsWith("ECC", StringComparison.OrdinalIgnoreCase)) nombre = nombre[..^3];
        nombre = string.Concat(nombre.Where(char.IsLetterOrDigit)); // sin espacios, puntos ni otros signos

        return $"{nombre}{tipoDocumento}{FormatoFecha.NombreMes(emision.Month)}{emision.Year}";
    }


    // ───────────── Barra de avisos ─────────────

    private enum TipoAviso { Informacion, Exito, Advertencia, Error }

    private static readonly Dictionary<TipoAviso, (string Icono, string ClaveFondo, string ClaveIcono)> EstilosAviso = new()
    {
        [TipoAviso.Informacion] = ("\uE946", "AvisoInfoFondoBrush", "AvisoInfoIconoBrush"),
        [TipoAviso.Exito] = ("\uE930", "AvisoExitoFondoBrush", "AvisoExitoIconoBrush"),
        [TipoAviso.Advertencia] = ("\uE7BA", "AvisoAdvertenciaFondoBrush", "AvisoAdvertenciaIconoBrush"),
        [TipoAviso.Error] = ("\uEA39", "AvisoErrorFondoBrush", "AvisoErrorIconoBrush"),
    };

    private void MostrarAviso(TipoAviso tipo, string mensaje, params (string Texto, Action Accion)[] acciones)
    {
        var (icono, claveFondo, claveIcono) = EstilosAviso[tipo];

        AvisoBorder.Background = (Brush)FindResource(claveFondo);
        AvisoIconoText.Text = icono;
        AvisoIconoText.Foreground = (Brush)FindResource(claveIcono);
        AvisoText.Text = mensaje;
        TiempoTerapiaPanel.Visibility = Visibility.Collapsed; // solo lo muestra MostrarEditorTiempo
        NumeroOrdenPanel.Visibility = Visibility.Collapsed;   // solo lo muestra MostrarEditorNumeroOrden

        AvisoAccionesPanel.Children.Clear();
        foreach (var (texto, accion) in acciones)
        {
            var boton = new System.Windows.Controls.Button { Content = texto, Margin = new Thickness(8, 0, 0, 0) };
            boton.Click += (_, _) => accion();
            AvisoAccionesPanel.Children.Add(boton);
        }

        bool yaVisible = AvisoBorder.Visibility == Visibility.Visible;
        AvisoBorder.Visibility = Visibility.Visible;
        if (!yaVisible) AnimarAviso();
    }

    private void OcultarAviso()
    {
        AvisoBorder.Visibility = Visibility.Collapsed;
        AvisoAccionesPanel.Children.Clear();
    }

    private void CerrarAvisoButton_Click(object sender, RoutedEventArgs e) => OcultarAviso();

    // ───────────── Ventanas auxiliares ─────────────

    private void ConfiguracionButton_Click(object sender, RoutedEventArgs e)
    {
        new ConfiguracionWindow(_entorno, _entornoReal ?? _entorno) { Owner = this }.ShowDialog();
        RecargarAjustesBloqueo();
        RecargarEntornoReal();
    }
    private void LimpiarButton_Click(object sender, RoutedEventArgs e)
    {
        bool hayListas = !string.IsNullOrWhiteSpace(ConservadosTextBox.Text)
              || !string.IsNullOrWhiteSpace(AlteradosTextBox.Text)
              || !string.IsNullOrWhiteSpace(CondicionTextBox.Text)
              || !string.IsNullOrWhiteSpace(PlanTextBox.Text);

        if (hayListas &&
            Dialogo.Mostrar("Se quitarán todos los documentos y se borrarán las listas de Conservados y Alterados. ¿Continuar?",
                            "Limpiar", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        // Al vaciar los selectores se disparan sus eventos: se ocultan el resumen y los avisos,
        // se desactiva Generar y se cierra la ventana de datos.
        HistoriaSelector.Limpiar();
        Historia2Selector.Limpiar();
        OrdenSelector.Limpiar();
        LimpiarDatosDelPacienteAnterior(); // informes para la IA + listas
        SeleccionarMesActual();
        OcultarAviso();
    }

    private void MostrarResultado(string texto)
    {
        if (_ventanaResultado is null)
        {
            _ventanaResultado = new ResultadoWindow { Owner = this };
            _ventanaResultado.Closed += (_, _) => _ventanaResultado = null;
            _ventanaResultado.Show();
        }

        _ventanaResultado.MostrarContenido(texto);
        _ventanaResultado.Activate();
    }

    private static string Formatear(DatosPlan plan, IReadOnlyList<string> advertencias)
    {
        const string NoEncontrado = "(no encontrado)";
        var sb = new StringBuilder();

        if (advertencias.Count > 0)
        {
            sb.AppendLine("⚠ ADVERTENCIAS");
            foreach (var a in advertencias) sb.AppendLine($"  {a}");
            sb.AppendLine();
        }

        sb.AppendLine("IDENTIFICACIÓN (historia clínica)\n");
        foreach (var campo in CamposPaciente.Todos)
        {
            string valor = plan.Paciente.Campos.TryGetValue(campo, out var v) ? v : "— (no aparece en el documento)";
            sb.AppendLine($"{campo}: {valor}");
        }

        sb.AppendLine($"\nDIAGNÓSTICO (fuente: {plan.OrigenDiagnostico})");
        sb.AppendLine(plan.Diagnostico.Length > 0 ? plan.Diagnostico : NoEncontrado);

        sb.AppendLine(plan.Orden.Tipo == TipoOrden.OrdenCobro ? "\nORDEN DE COBRO" : "\nSOLICITUD DE ORDEN DE SERVICIO");
        sb.AppendLine($"Sesiones mensuales: {plan.Orden.SesionesMensuales?.ToString() ?? NoEncontrado}");
        sb.AppendLine($"Meses de terapia: {plan.Orden.Meses?.ToString() ?? NoEncontrado}");
        if (plan.Orden.CantidadAutorizada is { } cantidad) sb.AppendLine($"Cantidad autorizada: {cantidad}");
        sb.AppendLine(plan.Orden.Cie10Codigo is not { } codigo
            ? $"CIE-10: {NoEncontrado}"
            : plan.Orden.Cie10Descripcion is { } descripcion ? $"CIE-10: {codigo} - {descripcion}" : $"CIE-10: {codigo}");

        sb.AppendLine("\nPLAN");
        sb.AppendLine($"Emisión del Plan: {FormatoFecha.MesAnio(plan.EmisionPlan)}");

        AgregarLista(sb, "CONSERVADOS", plan.Funciones.Conservados);
        AgregarLista(sb, "ALTERADOS", plan.Funciones.Alterados);

        sb.AppendLine("\nFIRMA (historia clínica)");
        if (plan.Firma is null)
        {
            sb.AppendLine(NoEncontrado);
        }
        else
        {
            if (plan.Firma.Lineas.Count == 0) sb.AppendLine("(nombre y registro incluidos dentro de la imagen)");
            foreach (var linea in plan.Firma.Lineas) sb.AppendLine(linea);
            sb.AppendLine($"[Imagen {plan.Firma.Formato}, {plan.Firma.AnchoPt:0} × {plan.Firma.AltoPt:0} pt]");
        }

        return sb.ToString();
    }

    private static void AgregarLista(StringBuilder sb, string titulo, IReadOnlyList<string> items)
    {
        sb.AppendLine($"\n{titulo} ({items.Count})");
        if (items.Count == 0) sb.AppendLine("(sin datos)");
        foreach (var item in items) sb.AppendLine($"• {item}");
    }
    // ───────────── Informe de evolución ─────────────

    private void Evaluacion_RutaCambiada(object? sender, EventArgs e) =>
        RedactarIAButton.IsEnabled = EvaluacionSelector.Ruta is not null;

    private void TipoInforme_Checked(object sender, RoutedEventArgs e)
    {
        if (_tipoRedactado is { } redactado && redactado != TipoSeleccionado)
        {
            MostrarAviso(TipoAviso.Advertencia,
                "Cambiaste el tipo de informe después de redactarlo. Vuelve a pulsar «Sugerir con IA» para que el Plan actual corresponda (continuar o cerrar el proceso).");
        }
    }

    private async void RedactarIAButton_Click(object sender, RoutedEventArgs e)
    {
        if (EvaluacionSelector.Ruta is not { } ruta) return;

        bool hayTexto = !string.IsNullOrWhiteSpace(CondicionTextBox.Text) || !string.IsNullOrWhiteSpace(PlanTextBox.Text);
        if (hayTexto &&
            Dialogo.Mostrar("Esto reemplazará la Condición actual y el Plan actual. ¿Continuar?", "Sugerir con IA",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        var tipo = TipoSeleccionado;
        RedactarIAButton.IsEnabled = false;
        MostrarPensando(PensandoInforme, true);
        MostrarAviso(TipoAviso.Informacion, "Leyendo la evaluación y consultando a Gemini…");
        try
        {
            string evoluciones = LectorEvaluacion.LeerTexto(ruta); // hilo de UI: el RTF lo exige y es instantáneo

            string? genero = _lectura?.Paciente.Campos.GetValueOrDefault(CamposPaciente.Genero);
            string? diagnostico = _lectura is { } l ? ResolverDiagnostico.Texto(l.Paciente, l.Orden) : null;

            var redactor = new RedactorInformeGemini(AjustesUsuario.CargarGemini());
            var texto = await redactor.RedactarAsync(evoluciones, tipo, genero,
                                                     string.IsNullOrWhiteSpace(diagnostico) ? null : diagnostico);

            CondicionTextBox.Text = texto.CondicionActual;
            PlanTextBox.Text = texto.PlanActual;
            _informeConIA = true;
            _tipoRedactado = tipo;
            Aparecer(ColumnasInforme);

            MostrarAviso(TipoAviso.Advertencia, "Informe redactado. Revisa la Condición actual y el Plan actual antes de generar.");
        }
        catch (Exception ex)
        {
            MostrarErrorIA(ex);
        }
        finally
        {
            MostrarPensando(PensandoInforme, false);
            RedactarIAButton.IsEnabled = EvaluacionSelector.Ruta is not null;
        }
    }

    private async void GenerarInformeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lectura is not { } lectura) return;
        string rutaHistoria = lectura.RutaExamen;
        if (!ExistePlantilla(RutaPlantillaInforme)) return;

        string condicion = CondicionTextBox.Text.Trim();
        string planActual = PlanTextBox.Text.Trim();

        if ((condicion.Length == 0 || planActual.Length == 0) &&
            Dialogo.Mostrar("La Condición actual o el Plan actual están vacíos. ¿Generar de todas formas?",
                            "Informe incompleto", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var informe = new DatosInforme(lectura.Paciente, lectura.Orden, EmisionPlan,
                                       DateOnly.FromDateTime(DateTime.Today), condicion, planActual);

        await GenerarPdfAsync(
            NombreSugerido(informe.Paciente, rutaHistoria, informe.EmisionPlan, "EVM"),
            GuardarWordInformeCheckBox.IsChecked == true,
            rutaDocx => _generadorInforme.Generar(RutaPlantillaInforme, rutaDocx, informe),
            TipoSeleccionado == TipoInforme.Final ? ClaseDocumento.Final : ClaseDocumento.Evolucion,
            JsonSerializer.Serialize(new { condicionActual = condicion, planActual }),
            _informeConIA ? OrigenTexto.Gemini : OrigenTexto.Manual);
    }

    private void Informe_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) =>
        ActualizarConteosInforme();

    private void ActualizarConteosInforme()
    {
        if (CondicionConteo is null || PlanConteo is null) return; // TextChanged puede llegar antes de crear los contadores

        CondicionConteo.Text = DescribirPalabras(CondicionTextBox.Text);
        PlanConteo.Text = DescribirPalabras(PlanTextBox.Text);
        ActualizarPasos();
    }

    private static string DescribirPalabras(string texto)
    {
        int cantidad = texto.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return cantidad == 1 ? "1 palabra" : $"{cantidad} palabras";
    }

    /// <summary>Mensaje de error común para las dos funciones de IA.</summary>
    private void MostrarErrorIA(Exception ex) => MostrarAviso(TipoAviso.Error, ex switch
    {
        HttpRequestException => $"No se pudo conectar con Gemini. Revisa la conexión a internet. ({ex.Message})",
        TaskCanceledException => "Gemini tardó demasiado en responder. Intenta de nuevo.",
        FileNotFoundException => ex.Message,
        IOException => $"No se pudo leer el archivo. Si está abierto en otro programa, ciérralo. ({ex.Message})",
        _ => ex.Message
    });

}
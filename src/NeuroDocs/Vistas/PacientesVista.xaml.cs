using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

public enum NivelAviso { Informacion, Exito, Advertencia, Error }

/// <summary>Aviso de una vista para la barra de avisos, con botones opcionales (por ejemplo «Deshacer»).</summary>
public delegate void AvisoVista(NivelAviso nivel, string mensaje, params (string Texto, Action Accion)[] acciones);

/// <summary>Módulo Pacientes: lista con buscador y ficha editable (datos, órdenes y documentos).</summary>
public partial class PacientesVista : UserControl
{
    private Entorno? _entorno;
    private Paciente? _paciente;
    private readonly Dictionary<string, Control> _editores = new();
    private static readonly string NL = Environment.NewLine;
    private bool _cargandoFicha; // no marcar cambios mientras se llenan los campos

    /// <summary>El profesional pidió un plan (false) o un informe (true) con los documentos guardados del paciente.</summary>
    public event Action<Paciente, bool>? NuevoDocumentoSolicitado;

    /// <summary>Mensaje para la barra de avisos de la ventana.</summary>
    public event AvisoVista? Avisar;
    /// <summary>Abrir un mes del paciente en Seguimiento (desde la pestaña Citas).</summary>
    public event Action<DateOnly, long>? SeguimientoSolicitado;

    /// <summary>La ficha tiene datos editados sin guardar.</summary>
    public bool HayCambiosSinGuardar => _paciente is not null && HayCambios();

    public PacientesVista() => InitializeComponent();

    public Entorno? Entorno
    {
        get => _entorno;
        set { _entorno = value; _paciente = null; Recargar(); }
    }

    // ───────────── Lista ─────────────

    private sealed record FilaPaciente(Paciente Paciente, string Nombre, string Detalle, string Iniciales);

    /// <summary>Vuelve a leer la lista (y la ficha abierta, si la hay).</summary>
    public void Recargar(long? seleccionar = null)
    {
        if (_entorno is null) return;
        long? id = seleccionar ?? _paciente?.Id;

        var todos = _entorno.Pacientes.Todos();
        var filas = _entorno.Pacientes.Buscar(BuscarBox.Text, int.MaxValue)
            .Select(p => new FilaPaciente(p, p.Nombre, Detalle(p), Iniciales(p.Nombre)))
            .ToList();

        ListaPacientes.ItemsSource = filas;
        ConteoText.Text = todos.Count == 1 ? "1 paciente" : $"{todos.Count} pacientes";
        BuscarPista.Visibility = BuscarBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        ListaVaciaText.Visibility = filas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListaVaciaText.Text = todos.Count == 0
            ? "Todavía no hay pacientes. Se registran al generar un plan o un informe, o con «Nuevo»."
            : "Ningún paciente coincide con la búsqueda.";

        var fila = filas.FirstOrDefault(f => f.Paciente.Id == id);
        ListaPacientes.SelectedItem = fila;
        if (fila is null) MostrarFicha(null);
        else if (fila.Paciente.Id == _paciente?.Id)
        {
            // Mismo paciente: lo de solo lectura (órdenes, citas, documentos) pudo cambiar en otro módulo.
            // Los datos se redibujan solo si no hay cambios sin guardar.
            if (HayCambios())
            {
                LlenarOrdenes(fila.Paciente);
                LlenarCitas(fila.Paciente);
                LlenarDocumentos(fila.Paciente);
            }
            else MostrarFicha(fila.Paciente);
        }
    }

    /// <summary>Abre la ficha de un paciente (desde otro módulo): sin búsqueda, seleccionado y a la vista.</summary>
    public void MostrarPaciente(long pacienteId)
    {
        if (BuscarBox.Text.Length > 0) BuscarBox.Text = ""; // vuelve a cargar la lista completa
        else Recargar();
        if (ListaPacientes.ItemsSource is not IEnumerable<FilaPaciente> filas
            || filas.FirstOrDefault(f => f.Paciente.Id == pacienteId) is not { } fila) return;
        ListaPacientes.SelectedItem = fila; // si hay cambios sin guardar, pregunta antes de cambiar
        ListaPacientes.ScrollIntoView(ListaPacientes.SelectedItem);
    }

    private static string Detalle(Paciente p) => string.Join(" · ", new[]
    {
        $"{p.TipoDocumento} {p.Documento}",
        Capitalizar(p[ColumnasPaciente.Modalidad]),
        p[ColumnasPaciente.TipoCopago] is { } copago ? DescribirCopago(copago) : null,
    }.Where(t => !string.IsNullOrEmpty(t)));

    private void BuscarBox_TextChanged(object sender, TextChangedEventArgs e) => Recargar();

    private void ListaPacientes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListaPacientes.SelectedItem is not FilaPaciente fila) return;
        if (_paciente?.Id == fila.Paciente.Id && FichaPanel.Visibility == Visibility.Visible) return;

        if (HayCambios() && Dialogo.Mostrar("Hay cambios sin guardar en la ficha. ¿Descartarlos?", "Pacientes",
                                            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            ListaPacientes.SelectedItem = ((IEnumerable<FilaPaciente>)ListaPacientes.ItemsSource).FirstOrDefault(f => f.Paciente.Id == _paciente?.Id);
            return;
        }
        MostrarFicha(fila.Paciente);
    }

    private void NuevoPacienteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null) return;
        var ventana = new NuevoPacienteWindow(_entorno.Pacientes) { Owner = Window.GetWindow(this) };
        if (ventana.ShowDialog() != true || ventana.Resultado is not { Paciente: { } paciente } r) return;

        BuscarBox.Text = "";
        Recargar(paciente.Id);
        if (r.Nuevo)
            Avisar?.Invoke(NivelAviso.Exito, $"Paciente registrado: {paciente.Nombre}.");
        else if (r.Diferencias.Count > 0)
            Avisar?.Invoke(NivelAviso.Advertencia,
                $"{paciente.Nombre} ya estaba registrado. Hay {r.Diferencias.Count} dato(s) distintos en el correo que no se aplicaron: " +
                string.Join(", ", r.Diferencias.Select(d => d.Etiqueta)) + ". Corrígelos en la ficha si corresponde.");
        else
            Avisar?.Invoke(NivelAviso.Informacion, r.Completados.Count > 0
                ? $"{paciente.Nombre} ya estaba registrado. Se completaron: {string.Join(", ", r.Completados)}."
                : $"{paciente.Nombre} ya estaba registrado con esos datos.");
    }

    private void ImportarCarpetaButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null) return;
        var dialogo = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Carpeta con los documentos de los pacientes (se leen también sus subcarpetas)",
        };
        if (dialogo.ShowDialog(Window.GetWindow(this)) != true) return;

        var ventana = new ImportarCarpetaWindow(_entorno, dialogo.FolderName) { Owner = Window.GetWindow(this) };
        ventana.ShowDialog();
        if (ventana.Resumen is not { } r) return;

        Recargar(_paciente?.Id);
        if (!r.Cancelado && r.PacientesNuevos + r.PacientesActualizados + r.Documentos + r.Ordenes == 0 && r.Avisos.Count == 0)
            return; // solo se revisaron datos distintos: ya se vio en la ventana
        string texto = $"Importación {(r.Cancelado ? "detenida" : "terminada")}: {r.PacientesNuevos} paciente(s) nuevo(s), " +
                       $"{r.PacientesActualizados} actualizado(s), {r.Documentos} documento(s) y {r.Ordenes} orden(es).";
        int porRevisar = r.Avisos.Count(a => a.Gravedad != GravedadAviso.Informacion);
        Avisar?.Invoke(porRevisar > 0 || r.Cancelado ? NivelAviso.Advertencia : NivelAviso.Exito,
                       porRevisar > 0 ? $"{texto} Quedaron {porRevisar} cosa(s) por revisar, explicadas en la ventana de importación." : texto);
    }

    // ───────────── Ficha ─────────────

    private void MostrarFicha(Paciente? paciente)
    {
        _paciente = paciente;
        SinSeleccionPanel.Visibility = paciente is null ? Visibility.Visible : Visibility.Collapsed;
        FichaPanel.Visibility = paciente is null ? Visibility.Collapsed : Visibility.Visible;
        if (paciente is null || _entorno is null) return;

        FichaNombre.Text = paciente.Nombre;
        FichaIniciales.Text = Iniciales(paciente.Nombre);
        LlenarEtiquetas(paciente);
        LlenarCampos(paciente);
        LlenarOrdenes(paciente);
        LlenarCitas(paciente);
        LlenarDocumentos(paciente);
        EdicionPanel.Visibility = Visibility.Collapsed;
    }

    private void LlenarEtiquetas(Paciente p)
    {
        FichaEtiquetas.Children.Clear();
        foreach (var (texto, estilo) in new (string?, string)[]
                 {
                     ($"{p.TipoDocumento} {p.Documento}", "EtiquetaStyle"),
                     (Capitalizar(p[ColumnasPaciente.Modalidad]), "EtiquetaInfoStyle"),
                     (p[ColumnasPaciente.TipoCopago] is { } c ? DescribirCopago(c) : null, "EtiquetaDineroStyle"),
                     (p[ColumnasPaciente.Cie10] is { } cie ? $"CIE-10 {cie}" : null, "EtiquetaStyle"),
                     (p[ColumnasPaciente.FranjaHoraria], "EtiquetaInfoStyle"),
                 })
        {
            if (string.IsNullOrWhiteSpace(texto)) continue;
            FichaEtiquetas.Children.Add(new Border
            {
                Style = (Style)FindResource(estilo),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock { Text = texto, FontSize = 11.5 },
            });
        }

        // Consentimiento informado: el documento en el expediente o la casilla «CI» del Excel.
        bool conDocumento = _entorno!.RegistroDocumentos.DePaciente(p.Id).Any(d => d.Tipo == "CONSENTIMIENTO");
        bool firmado = conDocumento || p.ConsentimientoExcel == true;
        FichaEtiquetas.Children.Add(new Border
        {
            Style = (Style)FindResource("EtiquetaStyle"),
            Margin = new Thickness(0, 0, 6, 4),
            Background = firmado ? null : (Brush)FindResource("AvisoAdvertenciaFondoBrush"),
            ToolTip = conDocumento ? "El consentimiento informado está en Documentos."
                : firmado ? "El Excel de seguimiento lo marca como firmado (columna CI); el documento no está en el expediente."
                : "No hay consentimiento informado en el expediente ni marcado en el Excel.",
            Child = new TextBlock
            {
                Text = firmado ? "Consentimiento ✓" : "Sin consentimiento",
                FontSize = 11.5,
                Foreground = firmado ? (Brush)FindResource("TextoPrincipalBrush") : (Brush)FindResource("AvisoAdvertenciaIconoBrush"),
            },
        });
    }

    private static readonly Dictionary<string, string[]> Opciones = new()
    {
        [ColumnasPaciente.TipoDocumento] = ["CC", "TI", "CE", "RC", "PA", "PT", "MS", "AS"],
        [ColumnasPaciente.Modalidad] = ["", "PRESENCIAL", "VIRTUAL"],
        [ColumnasPaciente.TipoCopago] = ["", "EXENTO", "11.5", "17.3", "23"],
    };

    private void LlenarCampos(Paciente p)
    {
        _cargandoFicha = true;
        CamposGrid.Children.Clear();
        _editores.Clear();

        foreach (var campo in ColumnasPaciente.Todas)
        {
            string valor = p[campo.Columna] ?? "";
            Control editor;
            if (Opciones.TryGetValue(campo.Columna, out var opciones))
            {
                var combo = new ComboBox { ItemsSource = opciones, SelectedItem = opciones.Contains(valor) ? valor : null };
                combo.SelectionChanged += (_, _) => MarcarCambios();
                editor = combo;
            }
            else
            {
                bool largo = campo.Columna is ColumnasPaciente.Diagnostico or "direccion" or "lugar_fecha_nacimiento";
                var caja = new TextBox
                {
                    Text = valor,
                    TextWrapping = largo ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    AcceptsReturn = false,
                    ToolTip = campo.Columna == ColumnasPaciente.FechaInicio ? "AAAA-MM-DD, por ejemplo 2026-11-02" : null,
                };
                caja.TextChanged += (_, _) => MarcarCambios();
                editor = caja;
            }
            AutomationPropertiesHelper.Nombre(editor, campo.Etiqueta);
            _editores[campo.Columna] = editor;

            var etiqueta = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (p.CamposEditados.Contains(campo.Columna))
            {
                var lapiz = new TextBlock
                {
                    Text = "", FontFamily = (FontFamily)FindResource("FuenteIconos"), FontSize = 11,
                    Foreground = (Brush)FindResource("AcentoBrush"), Margin = new Thickness(6, 2, 0, 0),
                    ToolTip = "Corregido a mano: ningún PDF lo cambia sin preguntar.",
                };
                DockPanel.SetDock(lapiz, Dock.Right);
                etiqueta.Children.Add(lapiz);
            }
            etiqueta.Children.Add(new TextBlock { Text = campo.Etiqueta, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });

            var celda = new StackPanel { Margin = new Thickness(0, 0, 14, 12) };
            celda.Children.Add(etiqueta);
            celda.Children.Add(editor);
            CamposGrid.Children.Add(celda);
        }
        _cargandoFicha = false;
    }

    private string? ValorEditor(string columna) => _editores[columna] switch
    {
        ComboBox combo => combo.SelectedItem as string is { Length: > 0 } v ? v : null,
        TextBox caja => string.IsNullOrWhiteSpace(caja.Text) ? null : caja.Text.Trim(),
        _ => null,
    };

    private IEnumerable<string> ColumnasCambiadas() =>
        _paciente is null ? [] : _editores.Keys.Where(c => ValorEditor(c) != (_paciente[c] is { Length: > 0 } v ? v : null));

    private bool HayCambios() => ColumnasCambiadas().Any();

    private void MarcarCambios()
    {
        if (_cargandoFicha) return;
        EdicionPanel.Visibility = HayCambios() ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GuardarCambiosButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null || _paciente is null) return;

        // Se confirma antes de cambiar datos del paciente, con lo que había y lo nuevo.
        var cambiadas = ColumnasCambiadas().ToList();
        if (cambiadas.Count == 0) return;
        string Mostrar(string? v) => v is { Length: > 0 } ? $"«{v}»" : "(vacío)";
        string lista = string.Join(NL, cambiadas.Select(c =>
            $"• {ColumnasPaciente.Todas.FirstOrDefault(x => x.Columna == c)?.Etiqueta ?? c}: " +
            $"{Mostrar(_paciente[c])} → {Mostrar(ValorEditor(c))}"));
        if (Dialogo.Mostrar($"¿Guardar {(cambiadas.Count == 1 ? "este cambio" : $"estos {cambiadas.Count} cambios")} en los datos de {_paciente.Nombre}?{NL}{NL}{lista}",
                            "Guardar los cambios", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var errores = new List<string>();
        int guardados = 0;
        foreach (string columna in cambiadas)
        {
            if (_entorno.Pacientes.TryEditar(_paciente.Id, columna, ValorEditor(columna), AutorCambio.Usuario, out var error))
                guardados++;
            else
                errores.Add(error);
        }

        long id = _paciente.Id;
        _paciente = null; // fuerza a redibujar la ficha con lo guardado
        Recargar(id);
        if (errores.Count > 0)
            Avisar?.Invoke(NivelAviso.Error, string.Join(Environment.NewLine, errores));
        else
            Avisar?.Invoke(NivelAviso.Exito, guardados == 1 ? "Cambio guardado." : $"{guardados} cambios guardados.");
    }

    private void DescartarButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paciente is not null) MostrarFicha(_paciente);
    }

    private void DatosScroll_SizeChanged(object sender, SizeChangedEventArgs e) =>
        CamposGrid.Columns = e.NewSize.Width switch { >= 900 => 3, >= 540 => 2, _ => 1 };

    private void Pestana_Checked(object sender, RoutedEventArgs e)
    {
        if (DatosScroll is null) return; // durante la construcción
        DatosScroll.Visibility = DatosPestana.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        OrdenesScroll.Visibility = OrdenesPestana.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        DocumentosScroll.Visibility = DocumentosPestana.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        CitasScroll.Visibility = CitasPestana.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────── Órdenes y documentos ─────────────

    private sealed record FilaOrden(string Mes, string Tipo, string Detalle, string? Numero)
    {
        public Visibility VisibilidadCopiar => Numero is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CopiarNumeroOrden_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FilaOrden { Numero: { } numero } }) return;
        try
        {
            Clipboard.SetText(numero);
            Avisar?.Invoke(NivelAviso.Exito, $"Número de orden copiado: {numero}");
        }
        catch (Exception ex) { Avisar?.Invoke(NivelAviso.Error, $"No se pudo copiar: {ex.Message}"); }
    }

    private void LlenarOrdenes(Paciente p)
    {
        var filas = _entorno!.Ordenes.DePaciente(p.Id).Select(o => new FilaOrden(
            MesLegible(o.Mes) ?? "Sin mes",
            (o.Tipo == "COBRO" ? "Orden de cobro" : "Solicitud (CUPS)") + (o.Historial == 1 ? " · historial" : ""),
            string.Join(" · ", new[]
            {
                o.Numero is null ? null : $"N.º {o.Numero}",
                o.MesOriginal is { } propio ? $"es de {MesLegible(propio)?.ToLowerInvariant()}, usada en {MesLegible(o.Mes)?.ToLowerInvariant()}" : null,
                o.Historial == 1 ? "reemplazada por otra orden del mes: no se usa para cobrar" : null,
                o.SesionesMes is { } s && o.Meses is { } m ? $"{s} sesiones × {m} {(m == 1 ? "mes" : "meses")}" : null,
                o.CantidadAutorizada is { } c ? $"{c} autorizadas" : null,
                o.Cie10 is null ? null : $"CIE-10 {o.Cie10}",
                o.FechaOrden is { } f && DateOnly.TryParse(f, out var fecha) ? $"expedida el {fecha:dd/MM/yyyy}" : null,
            }.Where(t => t is not null)), o.Numero)).ToList();

        OrdenesLista.ItemsSource = filas;
        OrdenesVaciaText.Visibility = filas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record FilaCitasMes(DateOnly Fecha, string Mes, string Ciclo, string Resumen, string Fechas);

    /// <summary>Citas por mes, del más reciente al más antiguo, con el mes del ciclo y la asistencia.</summary>
    private void LlenarCitas(Paciente p)
    {
        var citas = _entorno!.Citas.DePaciente(p.Id);
        var meses = _entorno.Meses.DelPaciente(p.Id);
        var congelados = meses.Where(m => m.EstaCongelado).Select(m => MesDeOrden.DesdeClave(m.Mes)).ToList();
        var abandonos = meses.Where(m => m.Abandonado).Select(m => m.Mes).ToHashSet();
        var altas = _entorno.Ciclos.Altas([p.Id])[p.Id].ToList();
        var ordenes = _entorno.Ordenes.DePaciente(p.Id)
            .Where(o => o.Meses is > 0 && o.Mes is not null)
            .Select(o => new OrdenCiclo(MesDeOrden.DesdeClave(o.Mes!), (int)o.Meses!.Value)).ToList();
        DateOnly? inicio = DateOnly.TryParseExact(p[ColumnasPaciente.FechaInicio], "yyyy-MM-dd", out var fi) ? fi : null;
        var ahora = DateTime.Now;
        EstadoSesion Estado(Cita c) => SeguimientoMes.EstadoDe(c.ParaSeguimiento(), ahora);
        var validas = citas.Where(c => Estado(c) != EstadoSesion.Cancelada).Select(c => c.FechaInicio).ToList();
        var es = new System.Globalization.CultureInfo("es-CO");

        var filas = citas.GroupBy(c => new DateOnly(c.FechaInicio.Year, c.FechaInicio.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var ciclo = CicloTratamiento.Calcular(g.Key, validas, congelados, altas, ordenes, inicio);
                string clave = MesDeOrden.Clave(g.Key);
                string estadoCiclo = string.Join(" · ", new[]
                {
                    ciclo?.Texto,
                    ciclo is { Ingreso: true } || (ciclo is not null && g.Any(c => c.Minutos == 30)) ? "ingreso" : null,
                    ciclo is { Egreso: true } e ? (e.Alta is null ? "egreso" : "alta") : null,
                    congelados.Contains(g.Key) ? "congelado" : null,
                    abandonos.Contains(clave) ? "abandono" : null,
                }.Where(t => t is not null));
                // Como en Seguimiento: la asistencia es la marcada en la app o en el Excel, no la del calendario.
                int asistio = g.Count(c => Estado(c) == EstadoSesion.Asistio);
                int falto = g.Count(c => Estado(c) == EstadoSesion.NoAsistio);
                int sinMarcar = g.Count(c => Estado(c) == EstadoSesion.SinMarcar);
                int agendadas = g.Count(c => Estado(c) == EstadoSesion.Agendada);
                int canceladas = g.Count(c => Estado(c) == EstadoSesion.Cancelada);
                string resumen = string.Join(", ", new[]
                {
                    $"{asistio} asistida(s)",
                    falto > 0 ? $"{falto} inasistencia(s)" : null,
                    sinMarcar > 0 ? $"{sinMarcar} sin marcar" : null,
                    agendadas > 0 ? $"{agendadas} agendada(s)" : null,
                    canceladas > 0 ? $"{canceladas} cancelada(s)" : null,
                }.Where(t => t is not null));
                string fechas = string.Join("  ", g.Select(c => c.FechaInicio.ToString("d MMM", es).TrimEnd('.') + Estado(c) switch
                {
                    EstadoSesion.Asistio => " ✓",
                    EstadoSesion.NoAsistio => " ✗",
                    EstadoSesion.Cancelada => " (cancelada)",
                    EstadoSesion.SinMarcar => " (sin marcar)",
                    _ => "",
                }));
                return new FilaCitasMes(g.Key, FormatoFecha.MesAnio(g.Key), estadoCiclo, resumen, "Días: " + fechas);
            }).ToList();

        CitasMesLista.ItemsSource = filas;
        CitasVaciaText.Visibility = filas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void VerMesSeguimiento_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: DateOnly mes } && _paciente is not null)
            SeguimientoSolicitado?.Invoke(mes, _paciente.Id);
    }

    private sealed record FilaDocumento(string Tipo, string Mes, string Archivo, string Nota, Brush ColorNota, bool Existe, string? Ruta);

    private static readonly Dictionary<string, string> NombresTipo = new()
    {
        ["ECC"] = "Historia clínica", ["CUPS"] = "Solicitud (CUPS)", ["ORDEN_COBRO"] = "Orden de cobro",
        ["EXAMEN"] = "Examen", ["PLAN"] = "Plan de rehabilitación", ["EVOLUCION"] = "Informe de evolución", ["FINAL"] = "Informe final",
        ["CONSENTIMIENTO"] = "Consentimiento informado",
    };

    private void LlenarDocumentos(Paciente p)
    {
        var carpeta = _entorno!.Documentos;
        var filas = _entorno.RegistroDocumentos.DePaciente(p.Id).Select(d =>
        {
            string? relativa = d.RutaPdf ?? d.RutaDocx;
            bool existe = carpeta.Existe(relativa);
            string nota = !existe ? "No se encuentra el archivo"
                : d.OrigenTexto switch
                {
                    "GEMINI" => "Texto sugerido con Gemini y revisado",
                    "CLAUDE" => "Texto sugerido con Claude y revisado",
                    "MANUAL" => "Texto escrito a mano",
                    _ when d.NombreOriginal is { } original =>
                        $"Importado{(d.RutaDocx is not null && d.RutaPdf is not null ? " (PDF y Word)" : "")} · era «{Path.GetFileName(original)}»",
                    _ => d.RutaDocx is not null && d.RutaPdf is not null ? "PDF y Word" : "Copia del documento original",
                };
            return new FilaDocumento(
                NombresTipo.GetValueOrDefault(d.Tipo, d.Tipo), MesLegible(d.Mes) ?? "", Path.GetFileName(relativa ?? ""),
                nota, (Brush)FindResource(existe ? "TextoSecundarioBrush" : "AvisoErrorIconoBrush"), existe,
                relativa is null ? null : carpeta.Absoluta(relativa));
        }).ToList();

        DocumentosLista.ItemsSource = filas;
        DocumentosVaciaText.Visibility = filas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AbrirDocumento_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FilaDocumento { Ruta: { } ruta }) Abrir(ruta);
    }

    private void MostrarDocumento_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FilaDocumento { Ruta: { } ruta }) MostrarEnCarpeta(ruta);
    }

    // ───────────── Acciones ─────────────

    private void NuevoPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paciente is not null) NuevoDocumentoSolicitado?.Invoke(_paciente, false);
    }

    private void NuevoInformeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paciente is not null) NuevoDocumentoSolicitado?.Invoke(_paciente, true);
    }

    private void CopiarResumenButton_Click(object sender, RoutedEventArgs e)
    {
        if (_paciente is not { } p) return;
        var sb = new StringBuilder();
        sb.AppendLine(p.Nombre);
        sb.AppendLine($"{p.TipoDocumento} {p.Documento}");
        void Linea(string etiqueta, string? valor) { if (!string.IsNullOrWhiteSpace(valor)) sb.AppendLine($"{etiqueta}: {valor}"); }
        Linea("Edad", p[ColumnasPaciente.Edad]);
        Linea("Teléfonos", p[ColumnasPaciente.Telefonos]);
        Linea("Diagnóstico", p[ColumnasPaciente.Diagnostico] is { } d ? $"{d}{(p[ColumnasPaciente.Cie10] is { } c ? $" ({c})" : "")}" : null);
        Linea("Modalidad", Capitalizar(p[ColumnasPaciente.Modalidad]));
        Linea("Copago", p[ColumnasPaciente.TipoCopago] is { } cp ? DescribirCopago(cp) : null);
        Linea("Fecha de inicio", p[ColumnasPaciente.FechaInicio]);
        Linea("Horario", p[ColumnasPaciente.FranjaHoraria]);

        try
        {
            Clipboard.SetText(sb.ToString().TrimEnd());
            Avisar?.Invoke(NivelAviso.Exito, "Resumen copiado. Pégalo donde lo necesites.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Avisar?.Invoke(NivelAviso.Error, "No se pudo copiar: otro programa está usando el portapapeles. Intenta de nuevo.");
        }
    }

    private void AbrirCarpetaButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null || _paciente is null) return;
        string carpeta = _entorno.Documentos.Absoluta(_entorno.Documentos.CarpetaPaciente(_paciente));
        if (!Directory.Exists(carpeta))
        {
            Avisar?.Invoke(NivelAviso.Informacion, $"{_paciente.Nombre} todavía no tiene documentos guardados.");
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{carpeta}\"") { UseShellExecute = true });
    }

    // ───────────── Apoyo ─────────────

    public static void Abrir(string ruta) => Process.Start(new ProcessStartInfo(ruta) { UseShellExecute = true });

    public static void MostrarEnCarpeta(string ruta) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ruta}\"") { UseShellExecute = true });

    public static string Iniciales(string nombre) =>
        string.Concat(nombre.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Where(p => char.IsLetter(p[0])).Take(2).Select(p => char.ToUpper(p[0])));

    private static string? Capitalizar(string? texto) =>
        string.IsNullOrWhiteSpace(texto) ? null : TextoUtil.MayusculaInicial(texto);

    private static string DescribirCopago(string copago) => copago == "EXENTO" ? "Exento" : $"Copago {copago.Replace('.', ',')} %";

    private static string? MesLegible(string? clave) =>
        clave is not null && DateOnly.TryParseExact(clave + "-01", "yyyy-MM-dd", out var fecha) ? FormatoFecha.MesAnio(fecha) : null;
}

/// <summary>Nombre accesible para lectores de pantalla en controles creados por código.</summary>
internal static class AutomationPropertiesHelper
{
    public static void Nombre(DependencyObject control, string nombre) =>
        System.Windows.Automation.AutomationProperties.SetName(control, nombre);
}

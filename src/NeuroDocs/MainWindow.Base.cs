using System.IO;
using System.Windows;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;
using NeuroDocs.Vistas;

namespace NeuroDocs;

/// <summary>
/// La base de pacientes desde la ventana principal: entorno (real o de prueba), estado del paciente leído,
/// «Guardar en la base», copias al abrir y el modo de prueba.
/// </summary>
public partial class MainWindow
{
    private Entorno _entorno = null!;
    /// <summary>En modo de prueba, el entorno real queda aquí para volver a él al salir.</summary>
    private Entorno? _entornoReal;

    // Lo que dejó pendiente el último "Guardar en la base", para no taparlo con el aviso de "Documento guardado".
    private string? _ordenRepetidaPendiente;
    private (Paciente Paciente, IReadOnlyList<Diferencia> Diferencias)? _diferenciasPendientes;

    private bool _planConIA;     // las listas del plan salieron de "Sugerir con IA"
    private bool _informeConIA;  // el texto del informe salió de "Sugerir con IA"

    private void InicializarEntorno()
    {
        Entorno.LimpiarRestos(); // carpetas de un modo de prueba que se cerró mal
        try
        {
            _entorno = Entorno.Real(BaseDatos.RutaPorDefecto, AjustesUsuario.Cargar().RaizDocumentos);
        }
        catch (Exception ex)
        {
            Dialogo.Mostrar($"No se pudo abrir la base de datos de pacientes:\n{ex.Message}", "NeuroDocs",
                            MessageBoxButton.OK, MessageBoxImage.Error);
            Application.Current.Shutdown();
            return;
        }

        PacientesVista.Entorno = _entorno;
        PacientesVista.Avisar += (nivel, mensaje, acciones) => MostrarAviso((TipoAviso)(int)nivel, mensaje, acciones);
        PacientesVista.NuevoDocumentoSolicitado += AbrirDocumentoDePaciente;
        PacientesVista.SeguimientoSolicitado += (mes, pacienteId) =>
        {
            SeguimientoModoRadio.IsChecked = true;
            SeguimientoVista.MostrarPaciente(mes, pacienteId);
        };
        SeguimientoVista.Entorno = _entorno;
        SeguimientoVista.Avisar += (nivel, mensaje, acciones) => MostrarAviso((TipoAviso)(int)nivel, mensaje, acciones);
        Closing += ConfirmarCierre;
        SeguimientoVista.MesBorrado += () => PacientesVista.Recargar();
        SeguimientoVista.PacienteSolicitado += pacienteId =>
        {
            PacientesModoRadio.IsChecked = true;
            PacientesVista.MostrarPaciente(pacienteId);
        };
        ContentRendered += (_, _) => TareasAlAbrir();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        if (_entorno?.EsPrueba == true) _entorno.Dispose(); // borra lo temporal del modo de prueba
    }

    // ───────────── Al abrir: carpeta de documentos y copia de seguridad ─────────────

    private void TareasAlAbrir()
    {
        IniciarRelojDelDia();
        if (!VerificarCarpetaDocumentos()) return;
        _ = HacerCopiaSiTocaAsync();
        AvisarEvoluciones();
    }

    // ───────────── Evoluciones sin subir: al abrir y cada día nuevo ─────────────

    private DateOnly _diaAvisoEvoluciones;
    private System.Windows.Threading.DispatcherTimer? _relojDia;

    /// <summary>Si la app queda abierta de un día para otro, vuelve a avisar por la mañana.</summary>
    private void IniciarRelojDelDia()
    {
        if (_relojDia is not null) return;
        _relojDia = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _relojDia.Tick += (_, _) => AvisarEvoluciones();
        _relojDia.Start();
    }

    /// <summary>
    /// Una vez al día (y no con la app bloqueada: se avisa al desbloquear) dice cuántas evoluciones faltan por subir;
    /// «Ver» abre Seguimiento en el mes de la más antigua, con el filtro «Por atender».
    /// </summary>
    private void AvisarEvoluciones()
    {
        var hoy = DateOnly.FromDateTime(DateTime.Today);
        if (_bloqueada || _diaAvisoEvoluciones == hoy || _entorno is null) return;
        _diaAvisoEvoluciones = hoy;

        var pendientes = _entorno.Citas.EvolucionesPendientes(DateTime.Now);
        if (pendientes.Count == 0) return;
        var antigua = pendientes[0].FechaInicio; // vienen ordenadas por fecha
        var es = new System.Globalization.CultureInfo("es-CO");
        string texto = pendientes.Count == 1
            ? $"Tienes 1 evolución sin subir, del {antigua.ToString("dddd d 'de' MMMM", es)}."
            : $"Tienes {pendientes.Count} evoluciones sin subir; la más antigua es del {antigua.ToString("dddd d 'de' MMMM", es)}.";
        var entorno = _entorno;
        MostrarAviso(TipoAviso.Advertencia, texto, ("Ver", () =>
        {
            if (!ReferenceEquals(_entorno, entorno)) return;
            SeguimientoModoRadio.IsChecked = true;
            SeguimientoVista.MostrarPorAtender(DateOnly.FromDateTime(antigua));
        }));
    }

    /// <summary>Si la carpeta de documentos no está (la movieron por fuera), ofrece buscarla. Falso si falta.</summary>
    private bool VerificarCarpetaDocumentos()
    {
        if (_entorno.Documentos.RaizExiste || _entorno.RegistroDocumentos.TodasLasRutas().Count == 0) return true;

        MostrarAviso(TipoAviso.Error,
            $"No se encuentra la carpeta de documentos de los pacientes ({_entorno.Documentos.Raiz}). " +
            "Si la moviste o le cambiaste el nombre, indica dónde está ahora.",
            ("Buscar la carpeta…", BuscarCarpetaMovida));
        return false;
    }

    private void BuscarCarpetaMovida()
    {
        var dialogo = new OpenFolderDialog { Title = "¿Dónde está ahora la carpeta de pacientes?" };
        if (dialogo.ShowDialog() != true) return;

        var verificacion = CarpetaDocumentos.Verificar(dialogo.FolderName, _entorno.RegistroDocumentos.TodasLasRutas());
        if (!verificacion.Coincide)
        {
            MostrarAviso(TipoAviso.Error,
                $"Esa carpeta no parece ser la de los pacientes: tiene {verificacion.Encontrados} de {verificacion.Esperados} documentos registrados.",
                ("Buscar otra…", BuscarCarpetaMovida));
            return;
        }

        var ajustes = AjustesUsuario.Cargar();
        ajustes.CarpetaPacientes = dialogo.FolderName;
        ajustes.Guardar();
        RecargarEntornoReal();
        MostrarAviso(TipoAviso.Exito, $"Carpeta encontrada: {verificacion.Encontrados} de {verificacion.Esperados} documentos en su lugar.");
    }

    private async Task HacerCopiaSiTocaAsync()
    {
        if (_entorno.EsPrueba) return;
        var ajustes = AjustesUsuario.Cargar().Copias;
        if (!CopiasSeguridad.TocaCopia(ajustes, DateTime.Now)) return;

        var copias = new CopiasSeguridad(_entorno.BaseDatos, _entorno.Documentos);
        var resultado = await Task.Run(() => copias.Hacer(ajustes, DateTime.Now));
        if (!resultado.Exito)
            MostrarAviso(TipoAviso.Advertencia, resultado.Error + " Revisa la carpeta de copias en Configuración.");
    }

    /// <summary>Tras cambiar la carpeta de documentos en Configuración, el entorno real la usa.</summary>
    private void RecargarEntornoReal()
    {
        string raiz = AjustesUsuario.Cargar().RaizDocumentos;
        var real = _entornoReal ?? _entorno;
        if (string.Equals(Path.GetFullPath(raiz), real.Documentos.Raiz, StringComparison.OrdinalIgnoreCase)) return;

        var nuevo = Entorno.Real(BaseDatos.RutaPorDefecto, raiz);
        if (_entornoReal is null)
        {
            _entorno = nuevo;
            PacientesVista.Entorno = nuevo;
            SeguimientoVista.Entorno = nuevo;
        }
        else
        {
            _entornoReal = nuevo;
        }
    }

    // ───────────── Estado del paciente leído y «Guardar en la base» ─────────────

    /// <summary>
    /// Sin guardar nada, muestra si el paciente ya está registrado (y si los PDF traen datos distintos).
    /// Devuelve el mensaje de orden repetida, si la orden ya se usó.
    /// </summary>
    private (ResultadoRegistro? Registro, string? OrdenRepetida) EvaluarEstadoEnBase(DatosPaciente paciente, DatosOrden orden)
    {
        var registro = _entorno.Pacientes.Sincronizar(paciente, orden, AutorCambio.Usuario, simular: true);
        if (!registro.Exito)
        {
            EstadoBaseEtiqueta.Visibility = Visibility.Collapsed;
            GuardarBaseButton.Visibility = Visibility.Collapsed;
            return (null, null);
        }

        int cambios = registro.Completados.Count + registro.Diferencias.Count;
        EstadoBaseText.Text = registro.Nuevo ? "Paciente nuevo"
            : registro.Diferencias.Count > 0 ? $"Registrado · {registro.Diferencias.Count} dato(s) distintos"
            : "Ya registrado";
        EstadoBaseEtiqueta.Visibility = Visibility.Visible;
        GuardarBaseButton.Visibility = registro.Nuevo || cambios > 0 ? Visibility.Visible : Visibility.Collapsed;

        var ordenEstado = _entorno.Ordenes.Verificar(registro.Paciente?.Id, orden, EmisionPlan);
        if (ordenEstado.Estado == EstadoOrden.Registrada && !registro.Nuevo && orden.NumeroOrden is not null)
            GuardarBaseButton.Visibility = Visibility.Visible; // la orden del mes aún no está registrada
        return (registro, ordenEstado.Estado == EstadoOrden.Repetida ? ordenEstado.Mensaje : null);
    }

    private void GuardarBaseButton_Click(object sender, RoutedEventArgs e) => GuardarEnBase(mostrarResultado: true);

    /// <summary>
    /// Registra o completa al paciente, copia los PDF de origen a su carpeta y registra la orden del mes.
    /// Devuelve el paciente, o null si no se pudo (el motivo queda en el aviso).
    /// </summary>
    private Paciente? GuardarEnBase(bool mostrarResultado)
    {
        if (_lectura is not { } lectura) return null;

        var registro = _entorno.Pacientes.Sincronizar(lectura.Paciente, lectura.Orden, AutorCambio.Usuario);
        if (!registro.Exito || registro.Paciente is not { } paciente)
        {
            MostrarAviso(TipoAviso.Error, $"No se pudo registrar al paciente: {registro.Error}");
            return null;
        }

        var mensajes = new List<string>();
        ResultadoOrden? ordenResultado = null;
        _ordenRepetidaPendiente = null;
        _diferenciasPendientes = null;
        try
        {
            string mes = MesDeOrden.Clave(EmisionPlan);
            var carpeta = _entorno.Documentos;

            foreach (string examen in new[] { HistoriaSelector.Ruta, Historia2Selector.Ruta }.OfType<string>())
                CopiarOrigen(paciente, examen, ClaseDocumento.Ecc, mes, mensajes);

            long? documentoOrden = OrdenSelector.Ruta is { } rutaOrden
                ? CopiarOrigen(paciente, rutaOrden,
                               lectura.Orden.Tipo == TipoOrden.OrdenCobro ? ClaseDocumento.OrdenCobro : ClaseDocumento.Cups, mes)
                : null;
            ordenResultado = _entorno.Ordenes.Registrar(paciente.Id, lectura.Orden, EmisionPlan, AutorCambio.Usuario, documentoOrden);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            mensajes.Add($"El paciente quedó registrado, pero no se pudieron copiar los PDF a su carpeta: {_entorno.Documentos.ExplicarError(ex)}");
        }

        EvaluarEstadoEnBase(lectura.Paciente, lectura.Orden);
        PacientesVista.Recargar();

        if (registro.Diferencias.Count > 0) _diferenciasPendientes = (paciente, registro.Diferencias);
        if (ordenResultado is { Estado: EstadoOrden.Repetida })
        {
            _ordenRepetidaPendiente = ordenResultado.Mensaje;
            MostrarAviso(TipoAviso.Error, ordenResultado.Mensaje);
            return paciente; // el documento se puede generar igual; el aviso queda a la vista
        }

        if (registro.Diferencias.Count > 0)
        {
            var diferencias = registro.Diferencias;
            MostrarAviso(TipoAviso.Advertencia,
                $"{paciente.Nombre} ya estaba registrado y los documentos traen {diferencias.Count} dato(s) distintos: " +
                $"{string.Join(", ", diferencias.Select(d => d.Etiqueta))}. No se cambió nada.",
                ("Revisar", () => RevisarDiferencias(paciente, diferencias)));
            return paciente;
        }

        if (mensajes.Count > 0) MostrarAviso(TipoAviso.Advertencia, string.Join(Environment.NewLine, mensajes));
        else if (mostrarResultado)
            MostrarAviso(TipoAviso.Exito, registro.Nuevo
                ? $"Paciente registrado: {paciente.Nombre}. Sus documentos quedaron en su carpeta."
                : $"Datos de {paciente.Nombre} al día" + (registro.Completados.Count > 0 ? $" (se completaron: {string.Join(", ", registro.Completados)})." : "."));
        return paciente;
    }

    /// <summary>
    /// Copia un PDF de origen al expediente una sola vez (si ya hay uno idéntico del paciente, se reutiliza), con el
    /// nombre de su estándar: «LauraPérezECC», «LauraPérezAD5», «LauraPérezCUPS», «LauraPérezOrdRehaDiciembre2026».
    /// </summary>
    private long CopiarOrigen(Paciente paciente, string ruta, ClaseDocumento clase, string mes, List<string>? avisos = null)
    {
        string huella = CarpetaDocumentos.Sha256(ruta);
        var igual = _entorno.RegistroDocumentos.DePaciente(paciente.Id)
            .FirstOrDefault(d => d.Sha256 == huella && _entorno.Documentos.Existe(d.RutaPdf));
        if (igual is not null) return igual.Id;

        string? historia = null;
        if (clase == ClaseDocumento.Ecc)
        {
            var tipo = TipoHistoria.ReconocerArchivo(ruta);
            historia = tipo.Sigla;
            if (tipo.Aviso(Path.GetFileName(ruta)) is { } aviso) avisos?.Add(aviso);
        }
        string nombre = _entorno.Nombres.Nombre(clase, paciente, mes, historia: historia);
        string relativa = _entorno.Documentos.CopiarAlExpediente([ruta], paciente, CarpetaDocumentos.Subcarpeta(clase, mes), nombre)[0];
        return _entorno.RegistroDocumentos.Registrar(paciente.Id, clase, mes, relativa, null,
            CarpetaDocumentos.Sha256(_entorno.Documentos.Absoluta(relativa)), AutorCambio.Usuario,
            nombreOriginal: Path.GetFileName(ruta), subtipo: historia);
    }

    private void RevisarDiferencias(Paciente paciente, IReadOnlyList<Diferencia> diferencias)
    {
        var ventana = new DiferenciasWindow(paciente.Nombre, diferencias) { Owner = this };
        if (ventana.ShowDialog() != true || ventana.Elegidas.Count == 0)
        {
            OcultarAviso();
            return;
        }

        int aplicadas = _entorno.Pacientes.AplicarDiferencias(paciente.Id, ventana.Elegidas, AutorCambio.Usuario);
        PacientesVista.Recargar();
        if (_lectura is { } l) EvaluarEstadoEnBase(l.Paciente, l.Orden);
        MostrarAviso(TipoAviso.Exito, aplicadas == 1 ? "Se actualizó 1 dato." : $"Se actualizaron {aplicadas} datos.");
    }

    // ───────────── Desde la ficha: nuevo plan o informe con los documentos guardados ─────────────

    private void AbrirDocumentoDePaciente(Paciente paciente, bool informe)
    {
        var documentos = _entorno.RegistroDocumentos.DePaciente(paciente.Id); // del más reciente al más antiguo
        string? Ruta(params string[] tipos) => documentos
            .Where(d => tipos.Contains(d.Tipo) && _entorno.Documentos.Existe(d.RutaPdf))
            .Select(d => _entorno.Documentos.Absoluta(d.RutaPdf!))
            .FirstOrDefault();

        string? ecc = Ruta("ECC");
        string? orden = Ruta("ORDEN_COBRO", "CUPS");

        (informe ? InformeModoRadio : PlanModoRadio).IsChecked = true;
        if (ecc is null || orden is null)
        {
            MostrarAviso(TipoAviso.Informacion,
                $"No hay {(ecc is null ? "historia clínica" : "orden")} guardada de {paciente.Nombre}. Selecciónala en «Documentos del paciente».");
            if (ecc is not null) HistoriaSelector.Establecer(ecc);
            return;
        }

        HistoriaSelector.Establecer(ecc); // limpia lo del paciente anterior
        OrdenSelector.Establecer(orden);  // y con los dos, se leen solos
    }

    // ───────────── Modo de prueba ─────────────

    private void ModoPruebaButton_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno.EsPrueba)
        {
            SalirDeModoPrueba();
            return;
        }

        var ventana = new ModoPruebaWindow { Owner = this };
        if (ventana.ShowDialog() != true) return;

        try
        {
            Mouse_Espera(true);
            var prueba = ventana.ConCopia
                ? Entorno.PruebaConCopia(_entorno.BaseDatos, _entorno.Documentos.Raiz)
                : Entorno.PruebaFicticia();
            _entornoReal = _entorno;
            UsarEntorno(prueba);
            FranjaPruebaDetalle.Text = ventana.ConCopia ? "· con una copia de tus pacientes" : "· con pacientes ficticios";
            MostrarAviso(TipoAviso.Informacion,
                "Modo de prueba activo. Puedes generar, editar y registrar sin miedo: al salir se borra todo. «Sugerir con IA» sí consume tu cuota de Gemini.");
        }
        catch (Exception ex)
        {
            MostrarAviso(TipoAviso.Error, $"No se pudo entrar en modo de prueba: {ex.Message}");
        }
        finally
        {
            Mouse_Espera(false);
        }
    }

    private void SalirPruebaButton_Click(object sender, RoutedEventArgs e) => SalirDeModoPrueba();

    /// <summary>Al cerrar la app con datos de la ficha sin guardar, pregunta antes de perderlos.</summary>
    private void ConfirmarCierre(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!PacientesVista.HayCambiosSinGuardar) return;
        if (Dialogo.Mostrar("Hay cambios sin guardar en la ficha del paciente. Si cierras NeuroDocs se pierden.\n\n¿Cerrar de todas formas?",
                            "Cambios sin guardar", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            e.Cancel = true;
    }

    private void SalirDeModoPrueba()
    {
        if (_entornoReal is not { } real) return;
        if (Dialogo.Mostrar("Al salir del modo de prueba se borra todo lo que hiciste en él (pacientes, citas, documentos y cambios).\n\n¿Salir?",
                            "Salir del modo de prueba", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var prueba = _entorno;
        UsarEntorno(real);
        _entornoReal = null;
        prueba.Dispose();
        MostrarAviso(TipoAviso.Informacion, "Saliste del modo de prueba. Todo lo que hiciste ahí se borró.");
    }

    private void UsarEntorno(Entorno entorno)
    {
        _entorno = entorno;
        bool prueba = entorno.EsPrueba;
        FranjaPrueba.Visibility = prueba ? Visibility.Visible : Visibility.Collapsed;
        ModoPruebaTexto.Text = prueba ? "Salir de prueba" : "Modo de prueba";
        PacientesVista.Entorno = entorno;
        SeguimientoVista.Entorno = entorno;
        if (_lectura is { } l) EvaluarEstadoEnBase(l.Paciente, l.Orden);
    }

    private static void Mouse_Espera(bool espera) =>
        System.Windows.Input.Mouse.OverrideCursor = espera ? System.Windows.Input.Cursors.Wait : null;
}

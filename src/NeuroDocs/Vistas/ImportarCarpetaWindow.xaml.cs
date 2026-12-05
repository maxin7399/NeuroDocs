using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>
/// Importa una carpeta con documentos de pacientes: la lee (con progreso, cancelable), muestra por paciente qué se
/// importará y qué archivos no, y al confirmar copia todo al expediente. La carpeta original no se toca.
/// </summary>
public partial class ImportarCarpetaWindow : Window
{
    private enum Fase { Leyendo, VistaPrevia, Importando, Terminado }

    private static readonly CultureInfo Colombia = new("es-CO");

    private static readonly Dictionary<ClaseDocumento, string> NombresClase = new()
    {
        [ClaseDocumento.Ecc] = "Historia clínica", [ClaseDocumento.Cups] = "Solicitud (CUPS)",
        [ClaseDocumento.OrdenCobro] = "Orden de cobro", [ClaseDocumento.Examen] = "Informe de pruebas",
        [ClaseDocumento.Plan] = "Plan de rehabilitación", [ClaseDocumento.Evolucion] = "Informe de evolución",
        [ClaseDocumento.Final] = "Informe final", [ClaseDocumento.Consentimiento] = "Consentimiento informado",
    };

    private readonly Entorno _entorno;
    private readonly string _carpeta;
    private readonly ImportadorCarpeta _importador;
    private CancellationTokenSource? _cancelar;
    private AnalisisImportacion? _analisis;
    private List<FilaRevision> _revision = [];
    private Fase _fase = Fase.Leyendo;
    private bool _cerrarAlTerminar;

    /// <summary>Resultado de la importación, si se hizo (para recargar la lista y avisar).</summary>
    public ResumenImportacionCarpeta? Resumen { get; private set; }

    public ImportarCarpetaWindow(Entorno entorno, string carpeta)
    {
        InitializeComponent();
        _entorno = entorno;
        _carpeta = carpeta;
        _importador = new ImportadorCarpeta(entorno);
        CarpetaText.Text = carpeta;
        PruebaAviso.Visibility = entorno.EsPrueba ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool Ocupado => _fase is Fase.Leyendo or Fase.Importando;

    // ───────────── Lectura ─────────────

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _cancelar = new CancellationTokenSource();
        var progreso = new Progress<(int Hechos, int Total)>(p => MostrarProgreso(p, "Leyendo", "archivos"));
        try
        {
            _analisis = await Task.Run(() => _importador.Analizar(_carpeta, progreso, _cancelar.Token));
        }
        catch (OperationCanceledException)
        {
            _fase = Fase.Terminado;
            Close();
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fase = Fase.Terminado;
            Dialogo.Mostrar($"No se pudo leer la carpeta: {ex.Message}", "Importar carpeta", icono: MessageBoxImage.Error);
            Close();
            return;
        }

        _fase = Fase.VistaPrevia;
        if (_cerrarAlTerminar) { Close(); return; }
        MostrarVistaPrevia(_analisis);
    }

    private void MostrarProgreso((int Hechos, int Total) p, string verbo, string unidad)
    {
        Progreso.Maximum = Math.Max(1, p.Total);
        Progreso.Value = p.Hechos;
        ProgresoText.Text = $"{verbo} {p.Hechos} de {p.Total} {unidad}…";
    }

    private void MostrarVistaPrevia(AnalisisImportacion a)
    {
        ProgresoPanel.Visibility = Visibility.Collapsed;
        VistaPanel.Visibility = Visibility.Visible;

        int nuevos = a.Pacientes.Count(p => p.Nuevo);
        int ordenes = a.Pacientes.Sum(p => p.OrdenesNuevas);
        int conDiferencias = a.Pacientes.Count(p => p.Diferencias.Count > 0);

        if (a.Pacientes.Count == 0)
        {
            ResumenTitulo.Text = "No hay documentos de pacientes para importar.";
            ResumenText.Text = a.Ignorados.Count == 0
                ? "La carpeta no tiene PDF ni Word."
                : "Ningún archivo se reconoció como historia clínica, orden, plan o informe de un paciente. Revisa la lista de no importados.";
        }
        else if (!a.HayAlgoQueImportar)
        {
            ResumenTitulo.Text = "Todo lo de esta carpeta ya está en la base.";
            ResumenText.Text = Plural(a.Pacientes.Count, "paciente", "pacientes") + ", sin documentos nuevos." +
                               (conDiferencias > 0 ? $" {Plural(conDiferencias, "paciente trae", "pacientes traen")} datos distintos a los guardados." : "");
        }
        else
        {
            ResumenTitulo.Text = $"{Plural(a.Pacientes.Count, "paciente", "pacientes")} ({Plural(nuevos, "nuevo", "nuevos")}) · " +
                                 $"{Plural(a.DocumentosNuevos, "documento nuevo", "documentos nuevos")} · " +
                                 $"{Plural(ordenes, "orden nueva", "órdenes nuevas")}";
            ResumenText.Text = "Revisa la lista y pulsa «Importar». Los archivos se copian a la carpeta de cada paciente con el nombre " +
                               "que usa la app; tu carpeta queda igual. Antes se guarda una copia de la base." +
                               (conDiferencias > 0
                                   ? $" {Plural(conDiferencias, "paciente trae", "pacientes traen")} datos distintos a los guardados: no se cambian solos, al terminar podrás revisarlos."
                                   : "");
        }

        int dudas = a.Pacientes.Count(p => p.Duda is not null);
        if (dudas > 0)
            ResumenText.Text += $" {Plural(dudas, "paciente tiene", "pacientes tienen")} un número de documento que no cuadra con " +
                                "uno ya registrado (en rojo): se dejan para revisar salvo que marques «Importar igual».";

        PacientesPestana.Content = $"Pacientes ({a.Pacientes.Count})";
        IgnoradosPestana.Content = $"No se importan ({a.Ignorados.Count})";
        PacientesLista.ItemsSource = a.Pacientes.Select(FilaPaciente.Crear).ToList();
        IgnoradosLista.ItemsSource = a.Ignorados;
        CopiarIgnoradosButton.Visibility = a.Ignorados.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (a.Pacientes.Count == 0 && a.Ignorados.Count > 0) IgnoradosPestana.IsChecked = true;
        ActualizarVacio();

        // Ya importada, pero con datos distintos: el mismo botón lleva a revisarlos (no copia nada).
        bool soloRevisar = !a.HayAlgoQueImportar && conDiferencias > 0;
        ImportarButton.Visibility = a.HayAlgoQueImportar || soloRevisar ? Visibility.Visible : Visibility.Collapsed;
        ImportarButtonText.Text = soloRevisar ? "Revisar datos distintos" : "Importar";
        CerrarButton.Content = a.HayAlgoQueImportar ? "Cancelar" : "Cerrar";
        EstadoText.Text = "";
        if (a.HayAlgoQueImportar) ImportarButton.Focus();
    }

    private void Pestana_Checked(object sender, RoutedEventArgs e)
    {
        if (PacientesScroll is null) return; // durante InitializeComponent
        bool pacientes = PacientesPestana.IsChecked == true;
        PacientesScroll.Visibility = pacientes ? Visibility.Visible : Visibility.Collapsed;
        IgnoradosScroll.Visibility = pacientes ? Visibility.Collapsed : Visibility.Visible;
        ActualizarVacio();
    }

    private void ActualizarVacio()
    {
        bool sinPacientes = PacientesPestana.IsChecked == true && _analisis is { Pacientes.Count: 0 };
        VacioText.Visibility = sinPacientes ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────── Importación ─────────────

    private async void ImportarButton_Click(object sender, RoutedEventArgs e)
    {
        if (_analisis is not { } analisis) return;

        _fase = Fase.Importando;
        VistaPanel.Visibility = Visibility.Collapsed;
        ProgresoPanel.Visibility = Visibility.Visible;
        ProgresoTitulo.Text = analisis.HayAlgoQueImportar ? "Importando…" : "Preparando…";
        ProgresoText.Text = analisis.HayAlgoQueImportar ? "Guardando una copia de la base…" : "";
        Progreso.Value = 0;
        ImportarButton.Visibility = Visibility.Collapsed;
        CopiarIgnoradosButton.Visibility = Visibility.Collapsed;
        CerrarButton.Content = "Detener";
        EstadoText.Text = "Si la detienes, lo ya importado queda guardado; importar de nuevo la carpeta completa lo que falte.";

        _cancelar = new CancellationTokenSource();
        var progreso = new Progress<(int Hechos, int Total)>(p => MostrarProgreso(p, "Importando", "documentos"));
        try
        {
            Resumen = await Task.Run(() => _importador.Importar(analisis, progreso, _cancelar.Token));
        }
        catch (CarpetaSinEscrituraException ex)
        {
            _fase = Fase.Terminado;
            Dialogo.Mostrar($"{ex.Message}\n\nNo se importó nada. Cuando lo arregles, vuelve a importar la carpeta.",
                            "Importar carpeta", icono: MessageBoxImage.Warning);
            Close();
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or Microsoft.Data.Sqlite.SqliteException)
        {
            _fase = Fase.Terminado;
            Dialogo.Mostrar($"La importación se detuvo por un error: {ex.Message}\n\nLo importado hasta ese momento quedó guardado.",
                            "Importar carpeta", icono: MessageBoxImage.Error);
            Close();
            return;
        }

        _fase = Fase.Terminado;
        if (_cerrarAlTerminar) { Close(); return; }
        MostrarResultado(Resumen);
    }

    private void MostrarResultado(ResumenImportacionCarpeta r)
    {
        ProgresoPanel.Visibility = Visibility.Collapsed;
        VistaPanel.Visibility = Visibility.Visible;
        PestanasPanel.Visibility = Visibility.Collapsed;
        PacientesScroll.Visibility = Visibility.Collapsed;
        IgnoradosScroll.Visibility = Visibility.Collapsed;
        VacioText.Visibility = Visibility.Collapsed;

        ResumenTitulo.Text = r.Cancelado ? "Importación detenida."
            : r.PacientesNuevos + r.PacientesActualizados + r.Documentos + r.Ordenes == 0 ? "Datos distintos a los guardados."
            : "Importación terminada.";
        ResumenText.Text = ResumenTitulo.Text == "Datos distintos a los guardados." ? "No se cambió nada. Decide dato por dato con «Revisar»." :
            $"{Plural(r.PacientesNuevos, "paciente nuevo", "pacientes nuevos")}, {Plural(r.PacientesActualizados, "paciente actualizado", "pacientes actualizados")}, " +
            $"{Plural(r.Documentos, "documento copiado", "documentos copiados")} y {Plural(r.Ordenes, "orden registrada", "órdenes registradas")}." +
            (r.OrdenesYaRegistradas > 0
                ? $" {Plural(r.OrdenesYaRegistradas, "orden ya estaba registrada", "órdenes ya estaban registradas")} y se dejaron como estaban."
                : "") +
            (r.Cancelado ? " Lo que faltó se completa importando otra vez la misma carpeta." : "") +
            (r.CopiaPrevia is null ? "" : "\nAntes de importar se guardó una copia de la base, por si hiciera falta volver atrás.");
        ResumenText.ToolTip = r.CopiaPrevia;
        var grupos = GrupoAviso.Agrupar(r.Avisos);
        AvisosLista.ItemsSource = grupos;
        AvisosTitulo.Visibility = AvisosScroll.Visibility = grupos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AvisosTitulo.Text = grupos.Any(g => g.Gravedad != GravedadAviso.Informacion) ? "Para revisar" : "Para tu información";
        _revision = r.Diferencias.Select(d => new FilaRevision(d)).ToList();
        RevisionLista.ItemsSource = _revision;
        ActualizarRevision();

        CerrarButton.Content = "Cerrar";
        if (r.Diferencias.Count == 0) EstadoText.Text = "";
        if (_analisis is { Ignorados.Count: > 0 }) CopiarIgnoradosButton.Visibility = Visibility.Visible;
    }

    private void Revisar_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FilaRevision fila) return;
        var ventana = new DiferenciasWindow(fila.Datos.Paciente.Nombre, fila.PorDecidir) { Owner = this };
        if (ventana.ShowDialog() != true || ventana.Elegidas.Count == 0) return;

        _entorno.Pacientes.AplicarDiferencias(fila.Datos.Paciente.Id, ventana.Elegidas, AutorCambio.Usuario);
        fila.Aplicar(ventana.Elegidas);
        ActualizarRevision();
    }

    /// <summary>Los pacientes con datos por decidir, uno tras otro («Paciente 3 de 28»), con «Omitir» y «Terminar».</summary>
    private void RevisarTodos_Click(object sender, RoutedEventArgs e)
    {
        var pendientes = _revision.Where(f => f.Pendiente).ToList();
        for (int i = 0; i < pendientes.Count; i++)
        {
            var fila = pendientes[i];
            var ventana = new DiferenciasWindow(fila.Datos.Paciente.Nombre, fila.PorDecidir,
                                                $"Paciente {i + 1} de {pendientes.Count}") { Owner = this };
            ventana.ShowDialog();
            if (ventana.Accion == DiferenciasWindow.Decision.Terminar) break;
            if (ventana.Accion == DiferenciasWindow.Decision.Usar && ventana.Elegidas.Count > 0)
            {
                _entorno.Pacientes.AplicarDiferencias(fila.Datos.Paciente.Id, ventana.Elegidas, AutorCambio.Usuario);
                fila.Aplicar(ventana.Elegidas);
            }
        }
        ActualizarRevision();
    }

    /// <summary>Un renglón por dato («Edad: 25 pacientes»), para actualizarlo en todos a la vez o desmarcar casos.</summary>
    private void PorDato_Click(object sender, RoutedEventArgs e)
    {
        var pendientes = _revision.Where(f => f.Pendiente).ToList();
        var ventana = new DiferenciasPorDatoWindow(pendientes.Select(f => (f.Datos.Paciente, f.PorDecidir)).ToList()) { Owner = this };
        if (ventana.ShowDialog() != true) return;
        foreach (var fila in pendientes)
        {
            if (!ventana.Elegidas.TryGetValue(fila.Datos.Paciente.Id, out var elegidas) || elegidas.Count == 0) continue;
            _entorno.Pacientes.AplicarDiferencias(fila.Datos.Paciente.Id, elegidas, AutorCambio.Usuario);
            fila.Aplicar(elegidas);
        }
        ActualizarRevision();
    }

    private void ActualizarRevision()
    {
        RevisionLista.Items.Refresh();
        int pendientes = _revision.Count(f => f.Pendiente);
        // Con uno solo basta su «Revisar».
        RevisionAcciones.Visibility = pendientes > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (_revision.Count > 0)
            EstadoText.Text = pendientes == 0 ? "Todos los datos distintos están decididos."
                : "Lo que no marques se queda como está; puedes revisarlo otra vez antes de cerrar.";
    }

    // ───────────── Cerrar y cancelar ─────────────

    private void CerrarButton_Click(object sender, RoutedEventArgs e)
    {
        if (Ocupado)
        {
            _cancelar?.Cancel();
            CerrarButton.IsEnabled = false;
            ProgresoText.Text = _fase == Fase.Leyendo ? "Cancelando…" : "Deteniendo al terminar el paciente actual…";
            return;
        }
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!Ocupado) return;
        // No se deja a medias un paciente: se pide parar y la ventana se cierra cuando termina.
        e.Cancel = true;
        _cerrarAlTerminar = true;
        _cancelar?.Cancel();
        CerrarButton.IsEnabled = false;
    }

    private void CopiarIgnorados_Click(object sender, RoutedEventArgs e)
    {
        if (_analisis is null) return;
        string texto = "Archivo\tMotivo\n" + string.Join("\n", _analisis.Ignorados.Select(i => $"{i.RutaRelativa}\t{i.Motivo}"));
        try
        {
            Clipboard.SetText(texto);
            EstadoText.Text = "Lista copiada. Pégala en Excel o en un correo.";
        }
        catch (COMException)
        {
            EstadoText.Text = "No se pudo copiar: otro programa está usando el portapapeles. Intenta de nuevo.";
        }
    }

    private static string Plural(int n, string uno, string varios) => $"{n} {(n == 1 ? uno : varios)}";

    // ───────────── Filas para la vista ─────────────

    private sealed class FilaPaciente
    {
        public required string Nombre { get; init; }
        public required string Documento { get; init; }
        public required string Estado { get; init; }
        public required Brush EstadoFondo { get; init; }
        public required Brush EstadoTexto { get; init; }
        public required string Resumen { get; init; }
        public required string Diferencias { get; init; }
        public Visibility DiferenciasVisibilidad => Diferencias.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public required IReadOnlyList<FilaDocumento> Documentos { get; init; }
        public required PacienteAImportar Origen { get; init; }
        public string Duda => Origen.Duda is null ? "" : Origen.Duda + " El número de documento nunca se corrige solo.";
        public Visibility DudaVisibilidad => Origen.Duda is null ? Visibility.Collapsed : Visibility.Visible;
        public bool ImportarIgual { get => Origen.ImportarIgual; set => Origen.ImportarIgual = value; }

        public static FilaPaciente Crear(PacienteAImportar p)
        {
            int ya = p.Documentos.Count(d => d.YaEstaba);
            var partes = new List<string> { Plural(p.DocumentosNuevos, "documento nuevo", "documentos nuevos") };
            if (p.OrdenesNuevas > 0) partes.Add(Plural(p.OrdenesNuevas, "orden nueva", "órdenes nuevas"));
            if (ya > 0) partes.Add(ya == 1 ? "1 ya estaba" : $"{ya} ya estaban");
            if (p.Completados.Count > 0) partes.Add("completa: " + string.Join(", ", p.Completados));

            string estado = p.Duda is not null ? "Revisar documento" : p.Nuevo ? "Nuevo" : p.TieneCambios ? "Registrado" : "Al día";
            string fondo = p.Duda is not null ? "AvisoErrorFondoBrush" : p.Nuevo ? "AcentoSuaveBrush" : p.TieneCambios ? "AvisoInfoFondoBrush" : "FondoSuaveBrush";
            string texto = p.Duda is not null ? "AvisoErrorIconoBrush" : p.Nuevo ? "AcentoBrush" : p.TieneCambios ? "AvisoInfoIconoBrush" : "TextoSecundarioBrush";

            return new FilaPaciente
            {
                Nombre = p.Nombre,
                Documento = p.Documento is { } d ? $"· {d}" : $"· {p.Numero}",
                Estado = estado,
                EstadoFondo = Recurso(fondo),
                EstadoTexto = Recurso(texto),
                Resumen = string.Join(" · ", partes),
                Diferencias = p.Diferencias.Count == 0 ? ""
                    : $"Datos distintos a los guardados: {string.Join(", ", p.Diferencias.Select(x => x.Etiqueta))}. No se cambian solos.",
                Documentos = p.Documentos.Select(FilaDocumento.Crear).ToList(),
                Origen = p,
            };
        }
    }

    private sealed class FilaDocumento
    {
        public required string Tipo { get; init; }
        public required string Cuando { get; init; }
        public required string CuandoDetalle { get; init; }
        public required string Original { get; init; }
        public required string Nota { get; init; }
        public required string? NotaDetalle { get; init; }
        public required Brush NotaColor { get; init; }

        public static FilaDocumento Crear(DocumentoAImportar d)
        {
            var datos = d.Datos;
            string mes = FormatoFecha.MesAnio(datos.Mes) + (datos.MesAproximado ? " (aprox.)" : "");
            string detalle = datos.MesAproximado
                ? "No trae fecha ni mes en el nombre: se usó la fecha del archivo."
                : datos.Fecha switch
                {
                    { Length: 10 } f when DateOnly.TryParse(f, CultureInfo.InvariantCulture, out var dia) =>
                        datos.Clase switch
                        {
                            ClaseDocumento.Ecc => "Entrevista: ",
                            ClaseDocumento.Cups or ClaseDocumento.OrdenCobro => "Expedición: ",
                            ClaseDocumento.Evolucion or ClaseDocumento.Final => "Elaboración: ",
                            _ => "Fecha: ",
                        } + dia.ToString("d 'de' MMMM 'de' yyyy", Colombia),
                    { Length: 7 } => "Emisión del plan",
                    _ => "Mes según el nombre del archivo",
                };

            (string nota, string? notaDetalle, string color) = d switch
            {
                { YaEstaba: true } => ("Ya estaba", "Este archivo ya está en el expediente del paciente.", "TextoSecundarioBrush"),
                { Orden.Estado: EstadoOrden.Repetida } => ("Orden repetida", d.Orden!.Mensaje, "AvisoErrorIconoBrush"),
                { Orden.Estado: EstadoOrden.YaRegistrada } => ("Nuevo · orden ya registrada", d.Orden!.Mensaje, "EnlaceBrush"),
                { Orden.Reemplaza: not null } => ("Nuevo · reemplaza otra orden", d.Orden!.Mensaje, "AvisoAdvertenciaIconoBrush"),
                { Rutas.Count: 2 } => ("Nuevo · PDF y Word", null, "EnlaceBrush"),
                _ => ("Nuevo", null, "EnlaceBrush"),
            };

            return new FilaDocumento
            {
                Tipo = NombresClase.GetValueOrDefault(datos.Clase, datos.Clase.ToString()),
                Cuando = mes,
                CuandoDetalle = detalle,
                Original = d.RutaRelativa + (d.Rutas.Count == 2 ? " (+ Word)" : ""),
                Nota = nota,
                NotaDetalle = notaDetalle,
                NotaColor = Recurso(color),
            };
        }
    }

    /// <summary>
    /// Un paciente con datos distintos. Cada dato se decide por separado: los que no se marcan siguen por decidir
    /// (mientras tanto queda lo guardado) y se puede volver a «Revisar» las veces que haga falta.
    /// </summary>
    private sealed class FilaRevision(DiferenciasPaciente datos)
    {
        private readonly List<string> _actualizados = [];

        public DiferenciasPaciente Datos { get; } = datos;
        public IReadOnlyList<Diferencia> PorDecidir { get; private set; } = datos.Diferencias;
        public bool Pendiente => PorDecidir.Count > 0;

        public string Texto
        {
            get
            {
                string nombre = Datos.Paciente.Nombre;
                string pendientes = string.Join(", ", PorDecidir.Select(d => d.Etiqueta));
                if (_actualizados.Count == 0)
                    return $"{nombre}: {Plural(PorDecidir.Count, "dato distinto", "datos distintos")} ({pendientes}).";
                string hechos = $"actualizado: {string.Join(", ", _actualizados)}";
                return Pendiente
                    ? $"{nombre}: {hechos}. Por decidir: {pendientes} (mientras tanto se queda lo guardado)."
                    : $"{nombre}: {hechos}.";
            }
        }

        public void Aplicar(IReadOnlyList<Diferencia> elegidas)
        {
            _actualizados.AddRange(elegidas.Select(d => d.Etiqueta));
            PorDecidir = PorDecidir.Where(d => !elegidas.Contains(d)).ToList();
        }
    }

    private static Brush Recurso(string clave) => (Brush)Application.Current.FindResource(clave);
}

/// <summary>Los avisos de un paciente con la misma gravedad, en una tarjeta: color, ícono, nombre y frases.</summary>
internal sealed record GrupoAviso(string Paciente, GravedadAviso Gravedad, IReadOnlyList<string> Lineas)
{
    public Brush Fondo => Recurso(Gravedad switch
    {
        GravedadAviso.Problema => "AvisoErrorFondoBrush",
        GravedadAviso.Revisar => "AvisoAdvertenciaFondoBrush",
        _ => "AvisoInfoFondoBrush",
    });

    public Brush Icono => Recurso(Gravedad switch
    {
        GravedadAviso.Problema => "AvisoErrorIconoBrush",
        GravedadAviso.Revisar => "AvisoAdvertenciaIconoBrush",
        _ => "AvisoInfoIconoBrush",
    });

    /// <summary>Segoe Fluent Icons: error, advertencia, información.</summary>
    public string Glifo => Gravedad switch
    {
        GravedadAviso.Problema => "\uE783",
        GravedadAviso.Revisar => "\uE7BA",
        _ => "\uE946",
    };

    private static Brush Recurso(string clave) => (Brush)Application.Current.FindResource(clave);

    /// <summary>Primero lo más importante; dentro de cada gravedad, por nombre del paciente.</summary>
    public static IReadOnlyList<GrupoAviso> Agrupar(IEnumerable<AvisoImportacion> avisos) =>
        avisos.GroupBy(a => (a.Paciente, a.Gravedad))
              .OrderByDescending(g => g.Key.Gravedad).ThenBy(g => g.Key.Paciente, StringComparer.CurrentCulture)
              .Select(g => new GrupoAviso(g.Key.Paciente, g.Key.Gravedad, g.Select(a => a.Mensaje).ToList()))
              .ToList();
}

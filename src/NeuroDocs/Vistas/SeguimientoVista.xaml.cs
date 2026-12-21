using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>
/// Módulo Seguimiento: las citas del mes (del calendario importado), qué se cobra a cada paciente, copagos,
/// solicitud de la orden, mes congelado o abandono y evoluciones por subir.
/// </summary>
public partial class SeguimientoVista : UserControl
{
    private static readonly CultureInfo Colombia = new("es-CO");

    private Entorno? _entorno;
    private DateOnly _mes = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private ResumenSeguimiento? _resumen;
    private bool _ocultarDinero = AjustesUsuario.Cargar().OcultarDinero;
    private SeguimientoPaciente? _elegido;
    private bool _cargando; // no guardar mientras se llenan los controles

    public event AvisoVista? Avisar;

    public SeguimientoVista() => InitializeComponent();

    public Entorno? Entorno
    {
        get => _entorno;
        set { _entorno = value; _elegido = null; Recargar(); }
    }

    // ───────────── Mes y resumen ─────────────

    public void Recargar()
    {
        if (_entorno is null || !IsInitialized) return;
        MesText.Text = FormatoFecha.MesAnio(_mes);
        AsignarOrdenesDisponibles();
        _resumen = _entorno.Seguimiento.Calcular(_mes, DateTime.Now);

        ResumenPanel.Children.Clear();
        var r = _resumen;
        Etiqueta($"{r.Pacientes.Count} paciente(s)");
        Etiqueta($"{r.Nuevos} nuevo(s)");
        Etiqueta($"{r.SeCobran} se cobran · {r.Unidades} sesiones · {Pesos(r.Total)}", destacada: true);
        AgregarOjoDinero();
        if (r.SinOrden > 0) Etiqueta($"{r.SinOrden} sin orden", aviso: true);
        if (r.CopagosPendientes > 0) Etiqueta($"{r.CopagosPendientes} copago(s) pendiente(s)", aviso: true);
        int evoluciones = _entorno.Citas.EvolucionesPendientes(DateTime.Now).Count;
        if (evoluciones > 0) Etiqueta($"{evoluciones} evolución(es) sin subir", aviso: true);
        if (r.SinConsentimiento is { Count: > 0 } sinCi)
            Etiqueta($"{sinCi.Count} sin consentimiento", aviso: true,
                     ayuda: "Sin consentimiento informado (ni el documento en el expediente ni la casilla CI del Excel):\n" +
                            string.Join("\n", sinCi.Take(25).Select(p => p.Nombre)) + (sinCi.Count > 25 ? $"\n… y {sinCi.Count - 25} más" : ""));
        int sinMarcar = r.Pacientes.Sum(p => p.Resultado.SinMarcar);
        if (sinMarcar > 0) Etiqueta($"{sinMarcar} cita(s) pasada(s) sin marcar", aviso: true);
        int porRevisar = r.Pacientes.Sum(p => p.Resultado.PorRevisar);
        if (porRevisar > 0)
        {
            var boton = new Button
            {
                Content = $"Revisar {porRevisar} asistencia(s) que no coinciden…",
                Style = (Style)FindResource("BotonEnlaceStyle"),
                Foreground = Pincel("AvisoAdvertenciaIconoBrush"),
                Margin = new Thickness(0, 0, 6, 4),
                ToolTip = "El Excel, el calendario o la app dicen cosas distintas de estas citas: elige cuál vale",
            };
            boton.Click += (_, _) => RevisarAsistencias();
            ResumenPanel.Children.Add(boton);
        }

        MostrarLista();
    }

    /// <summary>Dentro de la etiqueta del cobro: el ojo para mostrar u ocultar el dinero (se recuerda al cerrar la app).</summary>
    private void AgregarOjoDinero()
    {
        if (ResumenPanel.Children[^1] is not Border { Child: TextBlock texto } borde) return;
        borde.Child = null;
        var boton = new Button
        {
            Style = (Style)FindResource("BotonEnlaceStyle"),
            Padding = new Thickness(0),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = _ocultarDinero ? "Mostrar el dinero" : "Ocultar el dinero",
            Content = new TextBlock
            {
                Style = (Style)FindResource("IconoStyle"),
                Text = _ocultarDinero ? "\uE890" : "\uED1A", // ojo / ojo tachado
                FontSize = 14,
                Foreground = Pincel("AcentoBrush"),
            },
        };
        AutomationProperties.SetName(boton, _ocultarDinero ? "Mostrar el dinero" : "Ocultar el dinero");
        boton.Click += (_, _) => CambiarOcultarDinero();
        var fila = new StackPanel { Orientation = Orientation.Horizontal };
        fila.Children.Add(texto);
        fila.Children.Add(boton);
        borde.Child = fila;
    }

    private void CambiarOcultarDinero()
    {
        _ocultarDinero = !_ocultarDinero;
        try
        {
            var ajustes = AjustesUsuario.Cargar();
            ajustes.OcultarDinero = _ocultarDinero;
            ajustes.Guardar();
        }
        catch (IOException) { } // si no se pudo guardar, vale para esta vez
        Recargar();
    }

    private void Etiqueta(string texto, bool destacada = false, bool aviso = false, string? ayuda = null)
    {
        var borde = new Border { Style = (Style)FindResource("EtiquetaStyle"), Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 2, 10, 2) };
        if (ayuda is not null) borde.ToolTip = ayuda;
        if (destacada) { borde.Background = Pincel("AcentoSuaveBrush"); borde.BorderBrush = Pincel("AcentoBrush"); }
        if (aviso) { borde.Background = Pincel("AvisoAdvertenciaFondoBrush"); borde.BorderBrush = Pincel("AvisoAdvertenciaFondoBrush"); }
        borde.Child = new TextBlock
        {
            Text = texto,
            FontWeight = destacada ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = aviso ? Pincel("AvisoAdvertenciaIconoBrush") : Pincel("TextoPrincipalBrush"),
        };
        ResumenPanel.Children.Add(borde);
    }

    /// <summary>Abre un mes con el filtro «Por atender» (lo usa el aviso de evoluciones sin subir).</summary>
    public void MostrarPorAtender(DateOnly mes)
    {
        _mes = new DateOnly(mes.Year, mes.Month, 1);
        _elegido = null;
        FiltroPendientes.IsChecked = true;
        Recargar();
    }

    /// <summary>Abre un mes con un paciente elegido (desde la pestaña Citas de la ficha).</summary>
    public void MostrarPaciente(DateOnly mes, long pacienteId)
    {
        _mes = new DateOnly(mes.Year, mes.Month, 1);
        FiltroTodos.IsChecked = true;
        _elegido = null;
        Recargar();
        if (_resumen?.Pacientes.FirstOrDefault(x => x.PacienteId == pacienteId) is not { } p) return;
        _elegido = p;
        MostrarLista();
        DetalleScroll.ScrollToHome();
    }

    private void Listados_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null) return;
        new ListadosWindow(_entorno, _mes, verPaciente: id => PacienteSolicitado?.Invoke(id)) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void MesAnterior_Click(object sender, RoutedEventArgs e) { _mes = _mes.AddMonths(-1); _elegido = null; Recargar(); }
    private void MesSiguiente_Click(object sender, RoutedEventArgs e) { _mes = _mes.AddMonths(1); _elegido = null; Recargar(); }

    // ───────────── Lista ─────────────

    public sealed record Casilla(string Texto, Brush Fondo, Brush Borde, Brush Letra, string Detalle, long CitaId, EstadoSesion Estado,
                                 OrigenAsistencia? Origen, bool PorRevisar);

    private sealed record Fila(SeguimientoPaciente Paciente, string Nombre, string Detalle, IReadOnlyList<Casilla> Casillas,
                               string Sesiones, string Estado, Brush EstadoColor, string Pendientes);

    private void MostrarLista()
    {
        if (_resumen is null) return;
        string buscar = TextoUtil.Normalizar(BuscarBox.Text.Trim());
        BuscarPista.Visibility = BuscarBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var filas = _resumen.Pacientes
            .Where(p => buscar.Length == 0 || TextoUtil.Normalizar(p.Nombre).Contains(buscar) || p.Documento.Contains(buscar))
            .Where(p => FiltroPendientes.IsChecked != true || PorAtender(p))
            .Where(p => FiltroNoCobra.IsChecked != true || !p.Resultado.SeCobra)
            .Select(CrearFila)
            .ToList();
        ListaPacientes.ItemsSource = filas;

        ListaVaciaText.Visibility = filas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListaVaciaText.Text = _resumen.Pacientes.Count == 0
            ? $"No hay citas en {FormatoFecha.MesAnio(_mes).ToLower(Colombia)}. Usa «Importar calendario…» con la exportación de Google Calendar."
            : "Ningún paciente coincide.";

        var fila = filas.FirstOrDefault(f => f.Paciente.PacienteId == _elegido?.PacienteId);
        ListaPacientes.SelectedItem = fila;
        MostrarDetalle(fila?.Paciente);
    }

    private static bool PorAtender(SeguimientoPaciente p) =>
        p.CopagoPendiente || p.EvolucionesPendientes > 0 || p.Resultado.Avisos.Count > 0
        || (p.Orden is null && p.Estado is not { EstaCongelado: true } && p.Estado is not { Abandonado: true });

    private Fila CrearFila(SeguimientoPaciente p)
    {
        var r = p.Resultado;
        var pendientes = new List<string>();
        if (p.CopagoPendiente) pendientes.Add("copago");
        if (p.EvolucionesPendientes > 0) pendientes.Add($"{p.EvolucionesPendientes} evolución(es)");
        if (r.Avisos.Count > 0) pendientes.Add(r.Avisos.Count == 1 ? "1 aviso" : $"{r.Avisos.Count} avisos");

        string detalle = string.Join(" · ", new[]
        {
            p.Documento,
            r.PrimerMes ? "Nuevo" : null,
            p.Ciclo is { Egreso: true } c ? (c.Alta is null ? "Egreso" : "Alta") : null,
            p.Modalidad is { } m ? TextoUtil.MayusculaInicial(m) : null,
            p.Exento ? null : $"Copago {p.TipoCopago} %",
        }.Where(t => t is not null));

        Brush color = r.SeCobra ? Pincel("TextoPrincipalBrush")
            : p.Orden is null && p.Estado is not { EstaCongelado: true } && p.Estado is not { Abandonado: true } ? Pincel("AvisoErrorIconoBrush")
            : Pincel("TextoSecundarioBrush");
        return new Fila(p, p.Nombre, detalle, r.Casillas.Select(CrearCasilla).ToList(),
                        r.SeCobra ? r.Unidades.ToString() : "—", r.Estado, color,
                        pendientes.Count == 0 ? "" : "Pendiente: " + string.Join(", ", pendientes));
    }

    private Casilla CrearCasilla(CasillaSesion c)
    {
        string fecha = c.Fecha.ToString("ddd d 'de' MMM, h:mm tt", Colombia);
        string plan = c.EsPlan ? " (sesión del plan, 30 min)" : "";
        string origen = c.Origen switch
        {
            OrigenAsistencia.App => " · marcada en la app",
            OrigenAsistencia.Excel => " · según el Excel",
            _ => "",
        };
        string calendario = c.Calendario == EstadoCita.NoAsistio && c.Estado != EstadoSesion.NoAsistio ? " · el calendario dice «no asistió»" : "";
        string revisar = c.PorRevisar ? " · POR REVISAR: las fuentes no coinciden" : "";
        Casilla Nueva(string texto, Brush fondo, Brush borde, Brush letra, string estado) =>
            new(texto, fondo, borde, letra, $"{fecha}: {estado}{plan}{origen}{calendario}{revisar}", c.CitaId, c.Estado, c.Origen, c.PorRevisar);
        if (c.PorRevisar)
            return Nueva("!", Pincel("AvisoAdvertenciaFondoBrush"), Pincel("AvisoAdvertenciaIconoBrush"), Pincel("AvisoAdvertenciaIconoBrush"),
                         c.Estado switch { EstadoSesion.Asistio => "asistió", EstadoSesion.NoAsistio => "no asistió", _ => "sin marcar" });
        return c.Estado switch
        {
            EstadoSesion.SinMarcar => Nueva(c.EsPlan ? "P" : "?", Brushes.Transparent, Pincel("AvisoAdvertenciaIconoBrush"),
                                            Pincel("AvisoAdvertenciaIconoBrush"), "ya pasó, sin marcar la asistencia"),
            EstadoSesion.NoAsistio => Nueva("✗", Pincel("AvisoErrorFondoBrush"), Pincel("AvisoErrorIconoBrush"), Pincel("AvisoErrorIconoBrush"), "no asistió"),
            EstadoSesion.Cancelada => Nueva("–", Brushes.Transparent, Pincel("TextoSecundarioBrush"), Pincel("TextoSecundarioBrush"), "cancelada (no cuenta)"),
            EstadoSesion.Agendada => Nueva(c.EsPlan ? "P" : "", Pincel("FondoBotonBrush"), Pincel("AcentoBrush"), Pincel("AcentoBrush"), "agendada"),
            _ => Nueva(c.EsPlan ? "P" : "✓", Pincel("AcentoBrush"), Pincel("AcentoBrush"), Brushes.White, "asistió"),
        };
    }

    /// <summary>Al tocar una cita (círculo de la lista o fila del panel): menú para marcar la asistencia a mano.</summary>
    private void Cita_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Casilla casilla } el || casilla.CitaId == 0 || _entorno is null) return;
        e.Handled = true;
        if (ListaPacientes.ItemsSource is IEnumerable<Fila> filas && filas.FirstOrDefault(f => f.Casillas.Contains(casilla)) is { } fila
            && !ReferenceEquals(ListaPacientes.SelectedItem, fila))
            ListaPacientes.SelectedItem = fila;

        if (_entorno.Citas.Obtener(casilla.CitaId) is not { } antes) return;
        var menu = new ContextMenu { PlacementTarget = el, Placement = PlacementMode.Bottom };
        void Deshacer(Entorno en, long _) => en.Citas.Restaurar(antes, AutorCambio.Usuario);

        // Por revisar: primero lo que dice cada fuente.
        if (antes.Revision is { } revision)
        {
            menu.Items.Add(new MenuItem { Header = revision.Motivo, IsEnabled = false });
            foreach (var opcion in revision.Opciones)
            {
                var item = new MenuItem { Header = $"Vale lo de: {opcion.Texto}" };
                item.Click += (_, _) => Cambiar((en, _) => en.Citas.Resolver(casilla.CitaId, opcion, AutorCambio.Usuario),
                                                $"Asistencia decidida: {opcion.Texto}.", Deshacer);
                menu.Items.Add(item);
            }
            menu.Items.Add(new MenuItem { Header = "Revisar después (dejarla así)" });
            menu.Items.Add(new Separator());
        }

        var marcada = antes.Marcada;
        void Opcion(string texto, EstadoCita estado)
        {
            var item = new MenuItem { Header = texto, IsChecked = marcada == estado };
            item.Click += (_, _) => Cambiar((en, _) => en.Citas.MarcarAsistencia(casilla.CitaId, estado, AutorCambio.Usuario),
                                            $"Cita marcada: {texto.ToLower(Colombia)}.", Deshacer);
            menu.Items.Add(item);
        }
        Opcion("Asistió", EstadoCita.Normal);
        Opcion("No asistió", EstadoCita.NoAsistio);
        Opcion("Cancelada (no cuenta)", EstadoCita.Cancelada);
        menu.Items.Add(new Separator());
        var quitar = new MenuItem { Header = "Quitar la marca (sin marcar)…", IsEnabled = marcada is not null };
        quitar.Click += (_, _) =>
        {
            // Quitar una asistencia ya marcada cambia el cobro: confirmación aparte.
            string fecha = antes.FechaInicio.ToString("dddd d 'de' MMMM, h:mm tt", Colombia);
            string de = antes.Origen == OrigenAsistencia.Excel ? "según el Excel" : "marcada en la app";
            if (Dialogo.Mostrar($"La cita del {fecha} de {_elegido?.Nombre} está como «{RegistroCitas.Texto(marcada!.Value)}» ({de}).\n\n" +
                                "Si le quitas la marca queda sin marcar y deja de contar para el cobro hasta que la vuelvas a marcar " +
                                "o importes de nuevo el Excel.\n\n¿Quitar la marca?",
                                "Quitar la marca", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            Cambiar((en, _) => en.Citas.MarcarAsistencia(casilla.CitaId, null, AutorCambio.Usuario), "La cita quedó sin marcar.", Deshacer);
        };
        menu.Items.Add(quitar);
        menu.Items.Add(new Separator());
        var reprogramar = new MenuItem { Header = "Reprogramar o mover…" };
        reprogramar.Click += (_, _) => Reprogramar(antes);
        menu.Items.Add(reprogramar);
        menu.IsOpen = true;
    }

    /// <summary>
    /// Otro día, hora o duración para la sesión, viendo la agenda de ese día. El aviso trae «Deshacer», que también
    /// devuelve las otras sesiones que se movieron para hacerle espacio.
    /// </summary>
    private void Reprogramar(Cita antes)
    {
        if (_entorno is not { } entorno) return;
        string paciente = _elegido?.PacienteId == antes.PacienteId ? _elegido.Nombre : entorno.Pacientes.Obtener(antes.PacienteId)?.Nombre ?? "";
        var ventana = new ReprogramarCitaWindow(entorno, antes, paciente) { Owner = Window.GetWindow(this) };
        bool guardar = ventana.ShowDialog() == true;
        var otras = ventana.OtrasMovidas;
        if (!guardar && otras.Count == 0) return;

        void Deshacer(Entorno en, long _)
        {
            if (guardar) en.Citas.RestaurarHorario(antes, AutorCambio.Usuario);
            foreach (var otra in Enumerable.Reverse(otras)) en.Citas.RestaurarHorario(otra, AutorCambio.Usuario);
        }
        string extra = otras.Count switch { 0 => "", 1 => " También se movió otra sesión.", _ => $" También se movieron {otras.Count} sesiones más." };
        string aviso = guardar
            ? $"Sesión movida al {ventana.Inicio.ToString("dddd d 'de' MMMM, h:mm tt", Colombia)} ({ventana.Minutos} min).{extra}"
            : otras.Count == 1 ? "Se movió otra sesión (esta quedó igual)." : $"Se movieron {otras.Count} sesiones (esta quedó igual).";
        Cambiar((en, _) => { if (guardar) en.Citas.Reprogramar(antes.Id, ventana.Inicio, ventana.Minutos, AutorCambio.Usuario); },
                aviso, Deshacer);
    }

    private void BuscarBox_TextChanged(object sender, TextChangedEventArgs e) => MostrarLista();
    private void Filtro_Checked(object sender, RoutedEventArgs e) { if (IsInitialized) MostrarLista(); }

    private void ListaPacientes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListaPacientes.SelectedItem is Fila f) MostrarDetalle(f.Paciente);
    }

    // ───────────── Detalle ─────────────

    private sealed record Evolucion(long Id, string Texto);

    // ───────────── Ciclo y alta ─────────────

    private void MostrarCiclo(SeguimientoPaciente p)
    {
        var c = p.Ciclo;
        string desde = c is null ? "" : $" Inicio: {c.Inicio.ToString("d 'de' MMMM 'de' yyyy", Colombia)}.";
        CicloText.Text = c switch
        {
            null => "Sin ciclo de tratamiento en este mes.",
            { Alta: { } alta } => $"{c.Texto}. Dado de alta el {alta.ToString("d 'de' MMMM", Colombia)}: egreso de este mes.{desde}",
            { Egreso: true } => $"{c.Texto}: cumple los meses autorizados, egresa este mes.{desde}",
            _ => $"{c.Texto}{(p.Ingreso ? " (ingreso)" : "")}.{desde}",
        };
        bool conAlta = c?.Alta is not null;
        AltaButton.Visibility = conAlta || c is null ? Visibility.Collapsed : Visibility.Visible;
        QuitarAltaButton.Visibility = conAlta ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Cierra el ciclo en la fecha de la última cita (no cancelada) hasta el fin del mes que se está viendo.</summary>
    private void Alta_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null || _elegido is not { Ciclo: { } ciclo } p) return;
        var finMes = _mes.AddMonths(1).ToDateTime(TimeOnly.MinValue);
        var citas = _entorno.Citas.DePaciente(p.PacienteId).Where(c => c.Eliminada == 0 && c.EstadoCita != EstadoCita.Cancelada).ToList();
        var ultima = citas.Where(c => c.FechaInicio < finMes && c.FechaInicio <= DateTime.Now).Select(c => c.FechaInicio).DefaultIfEmpty().Max();
        var fecha = ultima == default ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.FromDateTime(ultima);
        int despues = citas.Count(c => DateOnly.FromDateTime(c.FechaInicio) > fecha);

        string mensaje = $"Se dará de alta a {p.Nombre} con fecha del {fecha.ToString("d 'de' MMMM 'de' yyyy", Colombia)} (su última cita). " +
                         "Aparecerá como egreso de ese mes; si vuelve con una orden nueva, empieza otro ciclo.";
        if (despues > 0)
            mensaje += $"\n\nOjo: tiene {despues} cita(s) después de esa fecha en el calendario; contarán como un ciclo nuevo.";
        if (Dialogo.Mostrar(mensaje + "\n\n¿Dar de alta?", "Alta", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        long cicloId = 0;
        Cambiar((en, id) => cicloId = en.Ciclos.DarDeAlta(id, fecha, ciclo.Inicio, ciclo.MesesAutorizados, AutorCambio.Usuario),
                $"{p.Nombre} quedó de alta.",
                (en, _) => en.Ciclos.QuitarAlta(cicloId, AutorCambio.Usuario));
    }

    private void QuitarAlta_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is null || _elegido is not { Ciclo.Alta: { } alta } p) return;
        var guardado = _entorno.Ciclos.DelPaciente(p.PacienteId).LastOrDefault(c => c.Alta == alta);
        if (guardado is null) return;
        if (Dialogo.Mostrar($"Se quitará el alta del {alta.ToString("d 'de' MMMM", Colombia)}: {p.Nombre} sigue en tratamiento. ¿Quitarla?",
                            "Alta", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        Cambiar((en, _) => en.Ciclos.QuitarAlta(guardado.Id, AutorCambio.Usuario), "Se quitó el alta.");
    }

    private void MostrarDetalle(SeguimientoPaciente? p)
    {
        _elegido = p;
        SinSeleccionPanel.Visibility = p is null ? Visibility.Visible : Visibility.Collapsed;
        DetalleScroll.Visibility = p is null ? Visibility.Collapsed : Visibility.Visible;
        if (p is null || _entorno is null) return;

        _cargando = true;
        var r = p.Resultado;
        DetalleNombre.Text = p.Nombre;
        DetalleDocumento.Text = p.Documento;
        DetalleEtiquetas.Children.Clear();
        foreach (var (t, estilo) in new[] { (r.PrimerMes ? "Primer mes" : null, "EtiquetaInfoStyle"), (p.Ciclo is { Egreso: true } ? "Egreso" : null, "EtiquetaInfoStyle"),
                                            (p.Modalidad is { } m ? TextoUtil.MayusculaInicial(m) : null, "EtiquetaInfoStyle"),
                                            (p.Exento ? "Exento" : $"Copago {p.TipoCopago} %", "EtiquetaDineroStyle") })
            if (t is not null)
                DetalleEtiquetas.Children.Add(new Border { Style = (Style)FindResource(estilo), Child = new TextBlock { Text = t, FontSize = 12 } });

        EstadoText.Text = r.Estado;
        ValorText.Text = r.SeCobra
            ? $"{r.Unidades} sesión(es) × {Pesos(_resumen!.ValorSesion)} = {Pesos(r.Unidades * _resumen.ValorSesion)} · paquete de {r.PaqueteDelMes}"
            : $"{r.Asistencias} asistencia(s), {r.Inasistencias} inasistencia(s)";
        AvisosLista.ItemsSource = r.Avisos;
        CitasLista.ItemsSource = r.Casillas.Select(CrearCasilla).ToList();

        MostrarCiclo(p);
        ObservacionText.Text = p.Observacion ?? "";
        ObservacionText.Visibility = p.Observacion is null ? Visibility.Collapsed : Visibility.Visible;

        CongeladoCheck.IsChecked = p.Estado?.EstaCongelado == true;
        AbandonoCheck.IsChecked = p.Estado?.Abandonado == true;

        bool conOrden = p.Orden is not null;
        SesionesBox.IsEnabled = GuardarSesionesButton.IsEnabled = conOrden;
        SesionesBox.Text = p.Orden?.SesionesMes?.ToString() ?? (conOrden ? r.PaqueteDelMes + (r.PrimerMes ? 1 : 0) + "" : "");
        MostrarOrden(p);
        MostrarDocumentos(p);

        SolicitudCombo.SelectedIndex = (int)p.Solicitud;

        CopagoPanel.Visibility = p.Exento ? Visibility.Collapsed : Visibility.Visible;
        bool pagado = p.Estado?.CopagoPagadoEn is not null;
        CopagoText.Text = pagado
            ? $"Copago de {Pesos(p.ValorCopago)} pagado el {FechaLegible(p.Estado!.CopagoPagadoEn!)}{(p.Estado.CopagoComprobante is { } cmp ? $" ({cmp})" : "")}."
            : $"Copago de {Pesos(p.ValorCopago)} ({p.TipoCopago} %): pendiente.";
        CopagoText.Foreground = pagado ? Pincel("TextoPrincipalBrush") : Pincel("AvisoErrorIconoBrush");
        PagoPanel.Visibility = pagado ? Visibility.Collapsed : Visibility.Visible;
        DeshacerPagoButton.Visibility = pagado ? Visibility.Visible : Visibility.Collapsed;
        ComprobanteBox.Text = "";

        var evoluciones = _entorno.Citas.EvolucionesPendientes(DateTime.Now).Where(c => c.PacienteId == p.PacienteId)
            .Select(c => new Evolucion(c.Id, c.FechaInicio.ToString("dddd d 'de' MMMM, h:mm tt", Colombia))).ToList();
        EvolucionesTitulo.Text = evoluciones.Count == 0 ? "Evoluciones: todas subidas" : $"Evoluciones sin subir ({evoluciones.Count})";
        EvolucionesLista.ItemsSource = evoluciones;
        TodasSubidasButton.Visibility = evoluciones.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        WhatsAppPanel.Children.Clear();
        var telefonos = (p.Telefonos ?? "").Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(DocumentoIdentidad.SoloDigitos).Where(t => t.Length == 10 && t.StartsWith('3')).ToList();
        foreach (var t in telefonos)
        {
            var b = new Button { Content = $"{t[..3]} {t[3..6]} {t[6..]}", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), Tag = t };
            b.Click += WhatsApp_Click;
            WhatsAppPanel.Children.Add(b);
        }
        WhatsAppTitulo.Visibility = telefonos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _cargando = false;
    }

    // ───────────── Orden de cobro del mes ─────────────

    private sealed record OpcionOrden(OrdenGuardada? Orden, string Texto);

    /// <summary>
    /// La orden con que se cobra el mes: de qué mes es (amarillo si es de otro mes, rojo si es de más de 2 meses atrás)
    /// y las otras órdenes sin usar que se pueden elegir.
    /// </summary>
    private void MostrarOrden(SeguimientoPaciente p)
    {
        string mesVisto = FormatoFecha.MesAnio(_mes).ToLower(Colombia);
        OrdenAvisoBorder.Visibility = Visibility.Collapsed;
        CopiarOrdenButton.Visibility = p.Orden?.Numero is null ? Visibility.Collapsed : Visibility.Visible;
        OrdenArribaPanel.Visibility = CopiarOrdenButton.Visibility;
        OrdenArribaText.Text = p.Orden?.Numero is { } numero
            ? $"{(p.Orden.Tipo == "COBRO" ? "Orden" : "CUPS")} {numero}" : "";
        if (p.Orden is { } o)
        {
            string expedida = o.Expedicion is { } f ? $", expedida el {f:dd/MM/yyyy}" : "";
            OrdenText.Text = $"{(o.Tipo == "COBRO" ? "Orden de cobro" : "Solicitud CUPS")} N.º {o.Numero ?? "sin número"}{expedida}" +
                             $"{(o.Meses is { } meses ? $", {meses} mes(es) autorizado(s)" : "")}" +
                             $"{(o.SesionesMes is null ? ". Sesiones por defecto." : ".")}";
            int atraso = o.MesesDeAtraso(_mes);
            if (atraso > 0 && o.MesPropio is { } propio)
            {
                bool rojo = atraso > 2;
                OrdenAvisoBorder.Visibility = Visibility.Visible;
                OrdenAvisoBorder.Background = Pincel(rojo ? "AvisoErrorFondoBrush" : "AvisoAdvertenciaFondoBrush");
                OrdenAvisoText.Foreground = Pincel(rojo ? "AvisoErrorIconoBrush" : "AvisoAdvertenciaIconoBrush");
                OrdenAvisoText.Text = $"Se usa una orden de {FormatoFecha.MesAnio(propio).ToLower(Colombia)} en {mesVisto}" +
                                      (rojo ? $": es de hace {atraso} meses. Revisa que siga vigente." : ": no se usó en su mes.");
            }
        }
        else
        {
            OrdenText.Text = $"No hay orden de cobro para {mesVisto}: adjúntala aquí, o elige una sin usar de meses anteriores si la hay.";
        }

        var disponibles = _entorno!.UsoOrdenes.Disponibles(p.PacienteId, _mes);
        var opciones = new List<OpcionOrden> { new(null, p.Orden is null ? "Elegir…" : "La de arriba") };
        opciones.AddRange(disponibles.Select(d => new OpcionOrden(d,
            $"N.º {d.Numero ?? "sin número"} · de {(d.MesPropio is { } m ? FormatoFecha.MesAnio(m).ToLower(Colombia) : "mes sin saber")}" +
            (d.Expedicion is { } e ? $" · expedida el {e:dd/MM/yyyy}" : ""))));
        OtraOrdenCombo.ItemsSource = opciones;
        OtraOrdenCombo.SelectedIndex = 0;
        OtraOrdenPanel.Visibility = disponibles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OtraOrdenCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_cargando || _entorno is null || _elegido is not { } p || OtraOrdenCombo.SelectedItem is not OpcionOrden { Orden: { } orden }) return;
        string mes = FormatoFecha.MesAnio(_mes).ToLower(Colombia);
        string deMes = orden.MesPropio is { } m ? FormatoFecha.MesAnio(m).ToLower(Colombia) : "otro mes";
        string reemplaza = p.Orden is { } actual
            ? $"\n\nLa orden N.º {actual.Numero ?? "sin número"} deja de usarse en {mes} " +
              (actual.MesOriginal is null ? "y queda como historial." : "y vuelve a su mes.")
            : "";
        if (Dialogo.Mostrar($"La orden N.º {orden.Numero ?? "sin número"} es de {deMes}. Se usará para cobrar {mes} y su archivo pasará a llamarse con ese mes.{reemplaza}\n\n¿Usarla?",
                            "Orden de cobro", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            _cargando = true;
            OtraOrdenCombo.SelectedIndex = 0;
            _cargando = false;
            return;
        }
        var mesUso = _mes;
        long? anterior = p.Orden?.Id;
        Cambiar((en, _) => en.UsoOrdenes.Usar(orden.Id, mesUso, AutorCambio.Usuario), $"Se usa la orden N.º {orden.Numero} en {mes}.",
                (en, _) => { if (anterior is { } a) en.UsoOrdenes.Usar(a, mesUso, AutorCambio.Usuario); else en.UsoOrdenes.Devolver(orden.Id, AutorCambio.Usuario); });
    }

    /// <summary>Al abrir un mes (hasta el actual): los pacientes con citas y sin orden toman la orden sin usar más reciente.</summary>
    private void AsignarOrdenesDisponibles()
    {
        if (_entorno is null || _mes > new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1)) return;
        IReadOnlyList<OrdenUsada> usadas;
        try { usadas = _entorno.UsoOrdenes.AsignarDisponibles(_mes, AutorCambio.Usuario); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (usadas.Count == 0) return;
        string mes = FormatoFecha.MesAnio(_mes).ToLower(Colombia);
        string detalle = string.Join("; ", usadas.Take(4).Select(u =>
            $"{u.Paciente} (orden de {(u.Orden.MesPropio is { } m ? FormatoFecha.MesAnio(m).ToLower(Colombia) : "otro mes")})"));
        Avisar?.Invoke(NivelAviso.Advertencia,
            $"Se usaron órdenes sin usar de meses anteriores para {mes}: {detalle}{(usadas.Count > 4 ? $" y {usadas.Count - 4} más" : "")}. Revísalas en cada paciente.");
    }

    /// <summary>
    /// Adjunta el PDF de la orden de cobro: revisa que sea una orden y que sea de este paciente, pregunta en qué mes
    /// se usa, la copia al expediente y la registra (la que hubiera en ese mes queda como historial).
    /// </summary>
    private void AdjuntarOrden_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is not { } entorno || _elegido is not { } p) return;
        var dialogo = new OpenFileDialog { Title = $"Orden de cobro de {p.Nombre}", Filter = "PDF (*.pdf)|*.pdf" };
        if (dialogo.ShowDialog(Window.GetWindow(this)) != true) return;
        string ruta = dialogo.FileName;

        DatosOrden orden;
        try
        {
            var lineas = new PdfTextExtractor().ExtractLines(ruta);
            if (!new LectorOrden().TryParse(lineas, out orden))
            {
                Avisar?.Invoke(NivelAviso.Advertencia, "Ese PDF no es una orden de cobro ni una solicitud CUPS.");
                return;
            }
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo leer el PDF: {ex.Message}");
            return;
        }

        var paciente = entorno.Pacientes.Obtener(p.PacienteId);
        if (paciente is null) return;
        if (orden.NumeroDocumento is { } numero && numero != paciente.Documento)
        {
            if (Dialogo.Mostrar($"Esta orden es del documento {orden.TipoDocumento} {numero}, no de {paciente.Nombre} ({paciente.TipoDocumento} {paciente.Documento}).\n\n" +
                                $"Lo más probable es que sea de otro paciente. ¿Adjuntarla igual a {paciente.Nombre}?",
                                $"La orden no es de {paciente.Nombre}", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
        }
        else if (orden.NumeroDocumento is null)
        {
            Avisar?.Invoke(NivelAviso.Advertencia, $"La orden no trae el número de documento: revisa que sea de {paciente.Nombre}.");
        }

        var propuesto = orden.Tipo == TipoOrden.OrdenCobro && orden.FechaOrden is { } fecha ? MesDeOrden.Proponer(fecha) : _mes;
        var meses = Enumerable.Range(-3, 6).Select(i => _mes.AddMonths(i)).ToList();
        string expedida = orden.FechaOrden is { } fe ? $"Expedida el {fe:dd/MM/yyyy}" : "Sin fecha de expedición";
        if (ElegirMesWindow.Pedir(Window.GetWindow(this), "¿En qué mes se usa esta orden?",
                $"Orden N.º {orden.NumeroOrden ?? "sin número"} de {paciente.Nombre}. {expedida}; por la fecha sería de {FormatoFecha.MesAnio(propuesto).ToLower(Colombia)}. " +
                "Si el mes elegido ya tiene otra orden de cobro, esa queda como historial.",
                meses, _mes) is not { } mes)
            return;

        var verificacion = entorno.Ordenes.Verificar(paciente.Id, orden, mes);
        if (verificacion.Estado == EstadoOrden.Repetida)
        {
            Avisar?.Invoke(NivelAviso.Error, verificacion.Mensaje);
            return;
        }
        try
        {
            string clave = MesDeOrden.Clave(mes);
            bool cobro = orden.Tipo == TipoOrden.OrdenCobro;
            string nombre = entorno.Nombres.Nombre(cobro ? ClaseDocumento.OrdenCobro : ClaseDocumento.Cups, paciente, clave,
                                                   orden.FechaOrden?.ToString("yyyy-MM-dd"));
            var relativa = entorno.Documentos.CopiarAlExpediente([ruta], paciente,
                CarpetaDocumentos.Subcarpeta(cobro ? ClaseDocumento.OrdenCobro : ClaseDocumento.Cups, clave), nombre)[0];
            long documentoId = entorno.RegistroDocumentos.Registrar(paciente.Id, cobro ? ClaseDocumento.OrdenCobro : ClaseDocumento.Cups, clave,
                relativa, null, CarpetaDocumentos.Sha256(ruta), AutorCambio.Usuario,
                fechaDocumento: orden.FechaOrden?.ToString("yyyy-MM-dd"), nombreOriginal: Path.GetFileName(ruta));
            var resultado = entorno.Ordenes.Registrar(paciente.Id, orden, mes, AutorCambio.Usuario, documentoId);
            Recargar();
            Avisar?.Invoke(resultado.Estado == EstadoOrden.Repetida ? NivelAviso.Error : NivelAviso.Exito,
                           resultado.Estado == EstadoOrden.YaRegistrada ? "Esa orden ya estaba registrada para ese mes." : resultado.Mensaje);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo copiar la orden al expediente: {entorno.Documentos.ExplicarError(ex)}");
        }
    }

    // ───────────── Documentos del paciente ─────────────

    private sealed record LineaDocumento(string Marca, string Texto, Brush Color);

    /// <summary>Lo que hay en el expediente para este mes: consentimiento, plan, orden y evolución.</summary>
    private void MostrarDocumentos(SeguimientoPaciente p)
    {
        var docs = _entorno!.RegistroDocumentos.DePaciente(p.PacienteId);
        var paciente = _entorno.Pacientes.Obtener(p.PacienteId);
        string clave = MesDeOrden.Clave(_mes);
        string mes = FormatoFecha.MesAnio(_mes).ToLower(Colombia);
        var lineas = new List<LineaDocumento>();
        void Linea(bool hay, string texto, bool aviso = true) => lineas.Add(new LineaDocumento(
            hay ? "✓" : "✗", texto, hay ? Pincel("TextoPrincipalBrush") : aviso ? Pincel("AvisoAdvertenciaIconoBrush") : Pincel("TextoSecundarioBrush")));

        bool ci = docs.Any(d => d.Tipo == "CONSENTIMIENTO");
        Linea(ci || paciente?.ConsentimientoExcel == true,
              ci ? "Consentimiento informado" : paciente?.ConsentimientoExcel == true
                  ? "Consentimiento informado (según el Excel; el documento no está en el expediente)"
                  : "Falta el consentimiento informado");
        Linea(docs.Any(d => d.Tipo == "ECC"), "Historia clínica", aviso: false);
        bool plan = docs.Any(d => d.Tipo == "PLAN" && d.Mes == clave);
        Linea(plan, plan ? $"Plan de rehabilitación de {mes}" : $"Sin plan de rehabilitación de {mes}");
        bool ordenDoc = p.Orden?.DocumentoId is not null;
        Linea(ordenDoc, ordenDoc ? "Orden de cobro en el expediente" : p.Orden is null ? "Sin orden de cobro" : "La orden no tiene su PDF en el expediente");
        bool evm = docs.Any(d => d.Tipo is "EVOLUCION" or "FINAL" && d.Mes == clave);
        Linea(evm, evm ? $"Informe de evolución de {mes}" : $"Sin informe de evolución de {mes}", aviso: false);
        DocumentosLista.ItemsSource = lineas;
    }

    private void CopiarNombre_Click(object sender, RoutedEventArgs e) => Copiar(_elegido?.Nombre, "Nombre copiado.");

    private void CopiarOrden_Click(object sender, RoutedEventArgs e) => Copiar(_elegido?.Orden?.Numero, "Número de orden copiado.");

    private void CopiarDocumento_Click(object sender, RoutedEventArgs e) =>
        Copiar(_elegido is null ? null : DocumentoIdentidad.SoloDigitos(_elegido.Documento), "Número de documento copiado.");

    private void Copiar(string? texto, string aviso)
    {
        if (string.IsNullOrEmpty(texto)) return;
        try
        {
            Clipboard.SetText(texto);
            Avisar?.Invoke(NivelAviso.Exito, $"{aviso} {texto}");
        }
        catch (Exception ex) { Avisar?.Invoke(NivelAviso.Error, $"No se pudo copiar: {ex.Message}"); }
    }

    // ───────────── Asistencias por revisar ─────────────

    /// <summary>Las citas del mes en que el Excel, el calendario o la app no coinciden: se elige cuál vale o se deja.</summary>
    private void RevisarAsistencias()
    {
        if (_entorno is null) return;
        var lista = _entorno.Citas.PorRevisar(_mes.ToDateTime(TimeOnly.MinValue), _mes.AddMonths(1).ToDateTime(TimeOnly.MinValue));
        if (lista.Count == 0)
        {
            Avisar?.Invoke(NivelAviso.Informacion, "No hay asistencias por revisar en este mes.");
            return;
        }
        var ventana = new RevisarAsistenciasWindow(lista) { Owner = Window.GetWindow(this) };
        if (ventana.ShowDialog() != true || ventana.Elegidas.Count == 0) return;
        foreach (var (citaId, opcion) in ventana.Elegidas) _entorno.Citas.Resolver(citaId, opcion, AutorCambio.Usuario);
        Recargar();
        int quedan = lista.Count - ventana.Elegidas.Count;
        Avisar?.Invoke(NivelAviso.Exito, $"{ventana.Elegidas.Count} asistencia(s) decidida(s)" +
                                         (quedan > 0 ? $"; {quedan} quedan por revisar." : "."));
    }

    // ───────────── Acciones del mes ─────────────

    /// <summary>
    /// Guarda, recalcula el mes y deja elegido al mismo paciente. Con <paramref name="deshacer"/>, el aviso trae el
    /// botón «Deshacer» (solo mientras siga el mismo entorno: nunca deshace en la base real algo hecho en prueba).
    /// </summary>
    private void Cambiar(Action<Entorno, long> accion, string? aviso = null, Action<Entorno, long>? deshacer = null)
    {
        if (_cargando || _entorno is null || _elegido is null) return;
        var entorno = _entorno;
        long pacienteId = _elegido.PacienteId;
        accion(entorno, pacienteId);
        Recargar();
        if (aviso is null) return;
        if (deshacer is null)
        {
            Avisar?.Invoke(NivelAviso.Exito, aviso);
            return;
        }
        Avisar?.Invoke(NivelAviso.Exito, aviso, ("Deshacer", () =>
        {
            if (!ReferenceEquals(_entorno, entorno)) return;
            deshacer(entorno, pacienteId);
            Recargar();
            Avisar?.Invoke(NivelAviso.Informacion, "Se deshizo el cambio.");
        }));
    }

    private void CongeladoCheck_Click(object sender, RoutedEventArgs e)
    {
        var mes = _mes;
        bool congelar = CongeladoCheck.IsChecked == true;
        Cambiar((en, id) => en.Meses.Congelar(id, mes, congelar, AutorCambio.Usuario),
                congelar ? "Orden congelada: este mes no se cobra y sus citas pasan al siguiente." : "La orden ya no está congelada.",
                (en, id) => en.Meses.Congelar(id, mes, !congelar, AutorCambio.Usuario));
    }

    private void AbandonoCheck_Click(object sender, RoutedEventArgs e)
    {
        var mes = _mes;
        bool abandono = AbandonoCheck.IsChecked == true;
        Cambiar((en, id) => en.Meses.MarcarAbandono(id, mes, abandono, AutorCambio.Usuario),
                abandono ? "Marcado como abandono: este mes no se cobra." : "Se quitó el abandono.",
                (en, id) => en.Meses.MarcarAbandono(id, mes, !abandono, AutorCambio.Usuario));
    }

    private void SolicitudCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SolicitudCombo.SelectedIndex < 0) return;
        Cambiar((en, id) => en.Meses.CambiarSolicitud(id, _mes, (SolicitudOrden)SolicitudCombo.SelectedIndex, AutorCambio.Usuario));
    }

    private void GuardarSesiones_Click(object sender, RoutedEventArgs e)
    {
        if (_elegido?.Orden is not { } orden) return;
        if (!int.TryParse(SesionesBox.Text.Trim(), out int sesiones) || sesiones is < 1 or > 31)
        {
            Avisar?.Invoke(NivelAviso.Advertencia, "Escribe las sesiones mensuales de la orden (por ejemplo 10 u 8).");
            return;
        }
        int? antes = orden.SesionesMes is { } n ? (int)n : null;
        if (antes == sesiones) return;
        Cambiar((en, _) => en.Ordenes.CambiarSesionesMes(orden.Id, sesiones, AutorCambio.Usuario), $"Sesiones de la orden: {sesiones}.",
                (en, _) => en.Ordenes.CambiarSesionesMes(orden.Id, antes, AutorCambio.Usuario));
    }

    private void RegistrarPago_Click(object sender, RoutedEventArgs e)
    {
        var mes = _mes;
        Cambiar((en, id) => en.Meses.RegistrarPagoCopago(id, mes, DateOnly.FromDateTime(DateTime.Today), ComprobanteBox.Text, AutorCambio.Usuario),
                "Pago del copago registrado.",
                (en, id) => en.Meses.RegistrarPagoCopago(id, mes, null, null, AutorCambio.Usuario));
    }

    private void DeshacerPago_Click(object sender, RoutedEventArgs e)
    {
        if (Dialogo.Mostrar("Se quitará el pago registrado del copago de este mes (fecha y comprobante). ¿Quitarlo?",
                            "Copago", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        Cambiar((en, id) => en.Meses.RegistrarPagoCopago(id, _mes, null, null, AutorCambio.Usuario), "Se quitó el pago del copago.");
    }

    private void EvolucionSubida_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: long citaId, DataContext: Evolucion evolucion }) return;
        if (Dialogo.Mostrar($"¿Ya subiste la evolución de {_elegido?.Nombre} del {evolucion.Texto}?\n\nQuedará marcada como subida y deja de aparecer en los pendientes.",
                            "Evolución subida", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        {
            Cambiar((en, _) => en.Citas.MarcarEvolucion(citaId, EstadoEvolucion.Subida, AutorCambio.Usuario, DateTime.Now),
                    "Evolución marcada como subida.",
                    (en, _) => en.Citas.MarcarEvolucion(citaId, EstadoEvolucion.Pendiente, AutorCambio.Usuario, DateTime.Now));
        }
    }

    private void TodasSubidas_Click(object sender, RoutedEventArgs e)
    {
        if (EvolucionesLista.ItemsSource is not IEnumerable<Evolucion> lista) return;
        var ids = lista.Select(x => x.Id).ToList();
        if (Dialogo.Mostrar($"Se marcarán como subidas las {ids.Count} evoluciones pendientes de {_elegido?.Nombre}. ¿Seguir?",
                            "Evoluciones", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        Cambiar((en, _) => { foreach (var id in ids) en.Citas.MarcarEvolucion(id, EstadoEvolucion.Subida, AutorCambio.Usuario, DateTime.Now); },
                $"{ids.Count} evoluciones marcadas como subidas.",
                (en, _) => { foreach (var id in ids) en.Citas.MarcarEvolucion(id, EstadoEvolucion.Pendiente, AutorCambio.Usuario, DateTime.Now); });
    }

    private void WhatsApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string telefono }) return;
        string numero = $"{telefono[..3]} {telefono[3..6]} {telefono[6..]}";
        if (!ConfirmacionContrasena.Pedir("Abrir WhatsApp",
                $"Se abrirá el chat de WhatsApp de {_elegido?.Nombre ?? "este paciente"} ({numero}).",
                "Abrir WhatsApp", peligro: false, out _,
                nota: "WhatsApp está fuera de NeuroDocs: lo que escribas o envíes allí ya no lo protege la contraseña de la app. " +
                      "Revisa que el número sea el del paciente antes de escribir.",
                nivelNota: ConfirmacionContrasena.Nota.Advertencia))
            return;
        try { Process.Start(new ProcessStartInfo($"https://wa.me/57{telefono}") { UseShellExecute = true }); }
        catch (Exception ex) { Avisar?.Invoke(NivelAviso.Error, $"No se pudo abrir WhatsApp: {ex.Message}"); }
    }

    /// <summary>
    /// Borra todo rastro del mes elegido en la base (citas, órdenes, registros del mes, pacientes que solo estaban
    /// en él). Avisa si hay copia de seguridad, ofrece hacer una antes y pide la contraseña.
    /// </summary>
    private async void BorrarMes_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is not { } entorno) return;
        var mes = _mes;
        string nombre = FormatoFecha.MesAnio(mes).ToLower(Colombia);
        var borrado = new BorradoMes(entorno.BaseDatos);
        var conteo = borrado.Contar(mes);
        if (conteo.Vacio)
        {
            Avisar?.Invoke(NivelAviso.Informacion, $"No hay nada de {nombre} en la base.");
            return;
        }

        var copias = AjustesUsuario.Cargar().Copias;
        string? opcion = null;
        string nota;
        var nivel = ConfirmacionContrasena.Nota.Informacion;
        if (entorno.EsPrueba)
            nota = "Estás en modo de prueba: se borra solo de la copia de prueba. Tus datos reales no se tocan.";
        else if (string.IsNullOrWhiteSpace(copias.Carpeta) || !Directory.Exists(copias.Carpeta))
        {
            nota = "No tienes copia de seguridad: lo que se borre no se podrá recuperar. " +
                   "Si quieres poder volver atrás, cancela y elige una carpeta de copias en Configuración.";
            nivel = ConfirmacionContrasena.Nota.Peligro;
        }
        else
        {
            var ultima = CopiasSeguridad.Listar(copias.Carpeta).FirstOrDefault();
            nota = ultima is null
                ? $"Tienes carpeta de copias ({copias.Carpeta}), pero todavía no hay ninguna copia guardada."
                : $"Tienes copia de seguridad: la última es del {ultima.Fecha.ToString("d 'de' MMMM 'de' yyyy", Colombia)}, en {copias.Carpeta}.";
            if (ultima is null) nivel = ConfirmacionContrasena.Nota.Advertencia;
            opcion = "Hacer una copia de seguridad ahora, antes de borrar (recomendado)";
        }

        string mensaje = $"Se borrará de la base todo lo de {nombre}: {conteo.Texto()}\n\n" +
                         "Los planes, informes y PDF guardados en las carpetas de los pacientes no se borran. " +
                         "Esto no se puede deshacer desde la app.";
        if (!ConfirmacionContrasena.Pedir($"Borrar {nombre}", mensaje, "Borrar el mes", peligro: true, out bool copiar,
                                         nota, nivel, opcion))
            return;

        bool conCopia = opcion is not null && copiar;
        try
        {
            Mouse_Espera(true);
            if (conCopia)
            {
                var copia = await Task.Run(() => new CopiasSeguridad(entorno.BaseDatos, entorno.Documentos).Hacer(copias, DateTime.Now));
                if (!copia.Exito)
                {
                    Avisar?.Invoke(NivelAviso.Error, $"{copia.Error} No se borró nada.");
                    return;
                }
            }
            var hecho = await Task.Run(() => borrado.Borrar(mes, AutorCambio.Usuario));
            _elegido = null;
            Recargar();
            MesBorrado?.Invoke();
            Avisar?.Invoke(NivelAviso.Exito, $"Se borró {nombre}: {hecho.Texto()}" + (conCopia ? " Antes se guardó una copia de seguridad." : ""));
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo borrar {nombre}: {ex.Message}");
        }
        finally { Mouse_Espera(false); }
    }

    /// <summary>Tras borrar un mes: otras vistas (Pacientes) recargan, porque pudieron desaparecer pacientes.</summary>
    public event Action? MesBorrado;

    /// <summary>Se pidió abrir la ficha de un paciente en el módulo Pacientes (desde los listados).</summary>
    public event Action<long>? PacienteSolicitado;

    /// <summary>Relación del mes para pegar en Excel: paciente, documento, sesiones por día y total.</summary>
    private void CopiarRelacion_Click(object sender, RoutedEventArgs e)
    {
        if (_resumen is null) return;
        int dias = DateTime.DaysInMonth(_mes.Year, _mes.Month);
        var sb = new StringBuilder("No\tNombre\tDocumento\t" + string.Join("\t", Enumerable.Range(1, dias)) + "\tTotal\n");
        int n = 0;
        foreach (var p in _resumen.Pacientes.Where(p => p.Resultado.SeCobra))
        {
            var porDia = p.Resultado.UnidadesPorDia;
            sb.Append($"{++n}\t{p.Nombre.ToUpper(Colombia)}\t{p.Documento}\t")
              .Append(string.Join("\t", Enumerable.Range(1, dias).Select(d => porDia.TryGetValue(d, out int u) ? u.ToString() : "")))
              .Append($"\t{p.Resultado.Unidades}\n");
        }
        sb.Append($"\t\t\t{new string('\t', dias - 1)}\t{_resumen.Unidades}\n");
        Clipboard.SetText(sb.ToString());
        Avisar?.Invoke(NivelAviso.Exito, $"Relación de {FormatoFecha.MesAnio(_mes).ToLower(Colombia)} copiada: {n} pacientes, {_resumen.Unidades} sesiones, {Pesos(_resumen.Total)}.");
    }

    // ───────────── Importar ─────────────

    private async void ImportarCalendario_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is not { } entorno) return;
        var dialogo = new OpenFileDialog
        {
            Title = "Elegir la exportación de Google Calendar",
            Filter = "Calendario (*.zip;*.ics)|*.zip;*.ics",
        };
        if (dialogo.ShowDialog(Window.GetWindow(this)) != true) return;
        string ruta = dialogo.FileName;

        ResultadoCalendario calendario;
        ResumenImportacion previa;
        try
        {
            Mouse_Espera(true);
            string? nombre = entorno.Parametros.Obtener(Parametros.CalendarioTrabajo);
            calendario = await Task.Run(() => LectorCalendario.Leer(ruta, nombre));
            previa = await Task.Run(() => entorno.Citas.Importar(calendario, ruta, AutorCambio.Usuario, DateTime.Now, simular: true));
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo leer el calendario: {ex.Message}");
            return;
        }
        finally { Mouse_Espera(false); }

        if (calendario.Citas.Count == 0)
        {
            Avisar?.Invoke(NivelAviso.Advertencia, "El archivo no tiene citas con número de documento en el título.");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Calendario «{calendario.Calendario}», del {calendario.Desde:d 'de' MMMM yyyy} al {calendario.Hasta:d 'de' MMMM yyyy}.");
        sb.AppendLine();
        sb.AppendLine(previa.Texto());
        if (previa.PrimeraImportacion)
            sb.AppendLine("\nEs la primera importación: las citas que ya pasaron no quedan como evoluciones pendientes.");
        Lista(sb, "Títulos con una marca que no se pudo leer (revisa si faltó)", calendario.Avisos);
        Lista(sb, "Asistencias que el calendario ahora contradice (quedan por revisar, no se cambian)", previa.Avisos.Except(calendario.Avisos).ToList());
        sb.AppendLine("\nEl calendario trae las citas; la asistencia la marcan la app y el Excel.");
        Lista(sb, "Eventos que parecen de un paciente pero no tienen documento (no se importan)",
              previa.NoReconocidos.Select(x => $"{x.Inicio:d MMM}: {x.Titulo}").ToList());
        sb.AppendLine("\n¿Importar?");
        if (Dialogo.Mostrar(sb.ToString(), "Importar calendario", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            Mouse_Espera(true);
            var hecho = await Task.Run(() => entorno.Citas.Importar(calendario, ruta, AutorCambio.Usuario, DateTime.Now));
            Mouse_Espera(false);
            Recargar();
            Avisar?.Invoke(hecho.Avisos.Count > 0 ? NivelAviso.Advertencia : NivelAviso.Exito, "Calendario importado: " + hecho.Texto());
            RevisarDiferencias(hecho.Diferencias);
            OfrecerRevisarAsistencias();
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo importar el calendario: {ex.Message}");
        }
        finally { Mouse_Espera(false); }
    }

    /// <summary>
    /// La hoja a importar y su mes: la del mes que se está viendo si la hay; si no, se pregunta entre las hojas que dicen
    /// su mes; si ninguna lo dice, se pregunta el mes de la primera. Null si se cancela.
    /// </summary>
    private (string Hoja, DateOnly Mes)? ElegirHojaExcel(IReadOnlyList<ImportadorExcelSeguimiento.Hoja> hojas)
    {
        var owner = Window.GetWindow(this);
        string visto = FormatoFecha.MesAnio(_mes).ToLower(Colombia);
        if (hojas.FirstOrDefault(h => h.Mes == _mes) is { } delMes) return (delMes.Nombre, _mes);

        var conMes = hojas.Where(h => h.Mes is not null).ToList();
        if (conMes.Count > 0)
        {
            var meses = conMes.Select(h => h.Mes!.Value).Distinct().OrderBy(m => m).ToList();
            string lista = string.Join(", ", conMes.Select(h => $"«{h.Nombre}»"));
            if (ElegirMesWindow.Pedir(owner, "¿Qué mes importar?",
                    $"El Excel no tiene hoja de {visto} (estás viendo ese mes). Tiene: {lista}. " +
                    "Elige cuál importar: se importa en su propio mes, no en el que estás viendo.",
                    meses, meses[^1], "Importar ese mes") is not { } elegido)
                return null;
            return (conMes.First(h => h.Mes == elegido).Nombre, elegido);
        }

        var opciones = Enumerable.Range(-3, 7).Select(i => _mes.AddMonths(i)).ToList();
        if (ElegirMesWindow.Pedir(owner, "¿De qué mes es este Excel?",
                $"La hoja «{hojas[0].Nombre}» no dice de qué mes es. Elige el mes de sus asistencias (S1–S5): " +
                "las marcas se asignan a las citas de ese mes.", opciones, _mes, "Importar ese mes") is not { } mesElegido)
            return null;
        return (hojas[0].Nombre, mesElegido);
    }

    private async void ImportarExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is not { } entorno) return;
        var dialogo = new OpenFileDialog
        {
            Title = "Elegir el Excel de seguimiento",
            Filter = "Excel (*.xlsx)|*.xlsx",
        };
        if (dialogo.ShowDialog(Window.GetWindow(this)) != true) return;
        string ruta = dialogo.FileName;

        // El mes sale de la hoja (su nombre, «DICIEMBRE»), no del mes que se está viendo ni del nombre del archivo.
        IReadOnlyList<ImportadorExcelSeguimiento.Hoja> hojas;
        try { hojas = ImportadorExcelSeguimiento.Hojas(ruta, _mes); }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo leer el Excel (¿está abierto en Excel?): {ex.Message}");
            return;
        }
        if (hojas.Count == 0) return;
        if (ElegirHojaExcel(hojas) is not { } elegida) return;
        var (hoja, mes) = elegida;

        IReadOnlyList<FilaExcelSeguimiento> filas;
        ResumenExcel previa;
        var avisos = new List<string>();
        try
        {
            Mouse_Espera(true);
            filas = await Task.Run(() => ImportadorExcelSeguimiento.Leer(ruta, hoja, avisos));
            previa = await Task.Run(() => new ImportadorExcelSeguimiento(entorno.BaseDatos).Importar(filas, mes, AutorCambio.Usuario, avisos, simular: true));
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo leer el Excel (¿está abierto en Excel?): {ex.Message}");
            return;
        }
        finally { Mouse_Espera(false); }

        var sb = new StringBuilder();
        sb.AppendLine($"Hoja «{hoja}» → {FormatoFecha.MesAnio(mes)}. Las casillas S1–S5 marcan la asistencia de las citas del mes, en orden. " +
                      "Si el Excel no coincide con lo marcado en la app o con el calendario, esa cita queda por revisar: no se cambia sin preguntarte.");
        sb.AppendLine();
        sb.AppendLine(previa.Texto());
        Lista(sb, "Avisos", previa.Avisos);
        sb.AppendLine("\n¿Importar?");
        if (Dialogo.Mostrar(sb.ToString(), "Importar Excel de seguimiento", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            var hecho = new ImportadorExcelSeguimiento(entorno.BaseDatos).Importar(filas, mes, AutorCambio.Usuario, avisos);
            if (mes != _mes) { _mes = mes; _elegido = null; } // se muestra el mes importado
            Recargar();
            Avisar?.Invoke(hecho.AsistenciasPorRevisar > 0 ? NivelAviso.Advertencia : NivelAviso.Exito, "Excel importado: " + hecho.Texto());
            RevisarDiferencias(hecho.Diferencias);
            OfrecerRevisarAsistencias();
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo importar el Excel: {ex.Message}");
        }
    }

    /// <summary>Tras importar: si quedaron asistencias que no coinciden en el mes, se ofrece revisarlas ya o después.</summary>
    private void OfrecerRevisarAsistencias()
    {
        if (_entorno is null) return;
        int n = _entorno.Citas.PorRevisar(_mes.ToDateTime(TimeOnly.MinValue), _mes.AddMonths(1).ToDateTime(TimeOnly.MinValue)).Count;
        if (n == 0) return;
        if (Dialogo.Mostrar($"{n} asistencia(s) de {FormatoFecha.MesAnio(_mes).ToLower(Colombia)} no coinciden entre el Excel, el calendario y la app. " +
                            "¿Revisarlas ahora? Si no, quedan marcadas con «!» para revisarlas después.",
                            "Asistencias por revisar", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            RevisarAsistencias();
    }

    private static void Lista(StringBuilder sb, string titulo, IReadOnlyList<string> elementos)
    {
        if (elementos.Count == 0) return;
        sb.AppendLine($"\n{titulo}:");
        foreach (var x in elementos.Take(8)) sb.AppendLine("• " + x);
        if (elementos.Count > 8) sb.AppendLine($"• … y {elementos.Count - 8} más.");
    }

    /// <summary>Datos distintos de los guardados (nombre, teléfono, edad…): se revisan uno por uno, como en la fase 1.</summary>
    private void RevisarDiferencias(IReadOnlyList<(long PacienteId, string Paciente, IReadOnlyList<Diferencia> Diferencias)> diferencias)
    {
        if (_entorno is null || diferencias.Count == 0) return;
        if (Dialogo.Mostrar($"{diferencias.Count} paciente(s) tienen datos distintos de los guardados. ¿Revisarlos ahora?",
                            "Datos distintos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        int aplicadas = 0;
        foreach (var (id, nombre, difs) in diferencias)
        {
            var ventana = new DiferenciasWindow(nombre, difs) { Owner = Window.GetWindow(this) };
            if (ventana.ShowDialog() == true && ventana.Elegidas.Count > 0)
                aplicadas += _entorno.Pacientes.AplicarDiferencias(id, ventana.Elegidas, AutorCambio.Usuario);
        }
        if (aplicadas > 0)
        {
            Recargar();
            Avisar?.Invoke(NivelAviso.Exito, aplicadas == 1 ? "Se actualizó 1 dato." : $"Se actualizaron {aplicadas} datos.");
        }
    }

    // ───────────── Apoyo ─────────────

    private static string FechaLegible(string iso) =>
        DateOnly.TryParseExact(iso, "yyyy-MM-dd", out var f) ? f.ToString("d 'de' MMMM 'de' yyyy", Colombia) : iso;

    private string Pesos(decimal valor) => _ocultarDinero ? "$ •••" : "$" + valor.ToString("N0", Colombia);

    private Brush Pincel(string clave) => (Brush)FindResource(clave);

    private static void Mouse_Espera(bool espera) =>
        System.Windows.Input.Mouse.OverrideCursor = espera ? System.Windows.Input.Cursors.Wait : null;
}

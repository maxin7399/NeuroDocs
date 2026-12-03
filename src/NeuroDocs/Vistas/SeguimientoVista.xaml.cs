using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NeuroDocs.Datos;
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
        _resumen = _entorno.Seguimiento.Calcular(_mes, DateTime.Now);

        ResumenPanel.Children.Clear();
        var r = _resumen;
        Etiqueta($"{r.Pacientes.Count} paciente(s)");
        Etiqueta($"{r.Nuevos} nuevo(s)");
        Etiqueta($"{r.SeCobran} se cobran · {r.Unidades} sesiones · {Pesos(r.Total)}", destacada: true);
        if (r.SinOrden > 0) Etiqueta($"{r.SinOrden} sin orden", aviso: true);
        if (r.CopagosPendientes > 0) Etiqueta($"{r.CopagosPendientes} copago(s) pendiente(s)", aviso: true);
        int evoluciones = _entorno.Citas.EvolucionesPendientes(DateTime.Now).Count;
        if (evoluciones > 0) Etiqueta($"{evoluciones} evolución(es) sin subir", aviso: true);

        MostrarLista();
    }

    private void Etiqueta(string texto, bool destacada = false, bool aviso = false)
    {
        var borde = new Border { Style = (Style)FindResource("EtiquetaStyle"), Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 2, 10, 2) };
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
        new ListadosWindow(_entorno, _mes) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void MesAnterior_Click(object sender, RoutedEventArgs e) { _mes = _mes.AddMonths(-1); _elegido = null; Recargar(); }
    private void MesSiguiente_Click(object sender, RoutedEventArgs e) { _mes = _mes.AddMonths(1); _elegido = null; Recargar(); }

    // ───────────── Lista ─────────────

    public sealed record Casilla(string Texto, Brush Fondo, Brush Borde, Brush Letra, string Detalle, long CitaId, EstadoSesion Estado, bool Manual);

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
        string mano = c.Manual ? " · marcada en la app" : "";
        Casilla Nueva(string texto, Brush fondo, Brush borde, Brush letra, string estado) =>
            new(texto, fondo, borde, letra, $"{fecha}: {estado}{plan}{mano}", c.CitaId, c.Estado, c.Manual);
        return c.Estado switch
        {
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

        var menu = new ContextMenu { PlacementTarget = el, Placement = PlacementMode.Bottom };
        // Para deshacer: lo marcado antes en la app, o nulo si seguía al calendario.
        EstadoCita? anterior = !casilla.Manual ? null : casilla.Estado switch
        {
            EstadoSesion.NoAsistio => EstadoCita.NoAsistio,
            EstadoSesion.Cancelada => EstadoCita.Cancelada,
            _ => EstadoCita.Normal,
        };
        void Opcion(string texto, EstadoCita? estado, bool actual, bool habilitada = true)
        {
            var item = new MenuItem { Header = texto, IsCheckable = false, IsChecked = actual, IsEnabled = habilitada };
            item.Click += (_, _) => Cambiar((en, _) => en.Citas.MarcarAsistencia(casilla.CitaId, estado, AutorCambio.Usuario),
                estado is null ? "La cita vuelve a lo que dice el calendario." : $"Cita marcada: {texto.ToLower(Colombia)}.",
                (en, _) => en.Citas.MarcarAsistencia(casilla.CitaId, anterior, AutorCambio.Usuario));
            menu.Items.Add(item);
        }
        Opcion("Asistió", EstadoCita.Normal, casilla.Manual && casilla.Estado == EstadoSesion.Asistio);
        Opcion("No asistió", EstadoCita.NoAsistio, casilla.Manual && casilla.Estado == EstadoSesion.NoAsistio);
        Opcion("Cancelada (no cuenta)", EstadoCita.Cancelada, casilla.Manual && casilla.Estado == EstadoSesion.Cancelada);
        menu.Items.Add(new Separator());
        Opcion("Como diga el calendario", null, !casilla.Manual, habilitada: casilla.Manual);
        menu.IsOpen = true;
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
        foreach (var t in new[] { r.PrimerMes ? "Primer mes" : null, p.Ciclo is { Egreso: true } ? "Egreso" : null, p.Modalidad is { } m ? TextoUtil.MayusculaInicial(m) : null,
                                  p.Exento ? "Exento" : $"Copago {p.TipoCopago} %" })
            if (t is not null)
                DetalleEtiquetas.Children.Add(new Border { Style = (Style)FindResource("EtiquetaStyle"), Child = new TextBlock { Text = t, FontSize = 12 } });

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
        OrdenText.Text = p.Orden is { } o
            ? $"Orden {o.Numero ?? o.Tipo}{(o.Meses is { } meses ? $", {meses} mes(es) autorizado(s)" : "")}{(o.SesionesMes is null ? ". Sesiones por defecto." : ".")}"
            : "No hay orden de cobro de este mes: cárgala desde el plan o el informe (Guardar en la base).";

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
        if (sender is Button { Tag: long citaId })
            Cambiar((en, _) => en.Citas.MarcarEvolucion(citaId, EstadoEvolucion.Subida, AutorCambio.Usuario, DateTime.Now),
                    "Evolución marcada como subida.",
                    (en, _) => en.Citas.MarcarEvolucion(citaId, EstadoEvolucion.Pendiente, AutorCambio.Usuario, DateTime.Now));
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
        Lista(sb, "Citas marcadas en la app que el calendario ahora contradice", previa.Avisos.Except(calendario.Avisos).ToList());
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
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo importar el calendario: {ex.Message}");
        }
        finally { Mouse_Espera(false); }
    }

    private async void ImportarExcel_Click(object sender, RoutedEventArgs e)
    {
        if (_entorno is not { } entorno) return;
        var dialogo = new OpenFileDialog
        {
            Title = $"Elegir el Excel de seguimiento (se lee la hoja de {FormatoFecha.MesAnio(_mes).ToLower(Colombia)})",
            Filter = "Excel (*.xlsx)|*.xlsx",
        };
        if (dialogo.ShowDialog(Window.GetWindow(this)) != true) return;
        string ruta = dialogo.FileName;
        var mes = _mes;

        IReadOnlyList<FilaExcelSeguimiento> filas;
        ResumenExcel previa;
        var avisos = new List<string>();
        try
        {
            Mouse_Espera(true);
            filas = await Task.Run(() => ImportadorExcelSeguimiento.Leer(ruta, mes, avisos));
            previa = await Task.Run(() => new ImportadorExcelSeguimiento(entorno.BaseDatos).Importar(filas, mes, AutorCambio.Usuario, avisos, simular: true));
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo leer el Excel (¿está abierto en Excel?): {ex.Message}");
            return;
        }
        finally { Mouse_Espera(false); }

        var sb = new StringBuilder();
        sb.AppendLine($"Mes: {FormatoFecha.MesAnio(mes)}. Lo que ya está en la base no se cambia sin preguntarte.");
        sb.AppendLine();
        sb.AppendLine(previa.Texto());
        Lista(sb, "Avisos", previa.Avisos);
        sb.AppendLine("\n¿Importar?");
        if (Dialogo.Mostrar(sb.ToString(), "Importar Excel de seguimiento", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            var hecho = new ImportadorExcelSeguimiento(entorno.BaseDatos).Importar(filas, mes, AutorCambio.Usuario, avisos);
            Recargar();
            Avisar?.Invoke(NivelAviso.Exito, "Excel importado: " + hecho.Texto());
            RevisarDiferencias(hecho.Diferencias);
        }
        catch (Exception ex)
        {
            Avisar?.Invoke(NivelAviso.Error, $"No se pudo importar el Excel: {ex.Message}");
        }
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

    private static string Pesos(decimal valor) => "$" + valor.ToString("N0", Colombia);

    private Brush Pincel(string clave) => (Brush)FindResource(clave);

    private static void Mouse_Espera(bool espera) =>
        System.Windows.Input.Mouse.OverrideCursor = espera ? System.Windows.Input.Cursors.Wait : null;
}

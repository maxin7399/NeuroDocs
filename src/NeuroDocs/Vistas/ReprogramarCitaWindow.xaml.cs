using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NeuroDocs.Datos;

namespace NeuroDocs.Vistas;

/// <summary>
/// Reprogramar o mover una sesión: día, hora y minuto que se quiera, duración de 30 min, 1 hora u otra. A la derecha,
/// la agenda de ese día en vivo (todas las sesiones de todos los pacientes) con la nueva en su lugar; si se cruza con
/// otra, se dice con cuál y esa otra se puede mover desde aquí. No guarda la sesión que se reprograma: el que abre la
/// ventana aplica <see cref="Inicio"/> y <see cref="Minutos"/> (y su «Deshacer»). Las otras que se mueven aquí sí se
/// guardan al momento, y quedan en <see cref="OtrasMovidas"/> para deshacerlas también.
/// </summary>
public partial class ReprogramarCitaWindow : Window
{
    private static readonly CultureInfo Colombia = new("es-CO");
    private const double AltoHora = 56, MargenHoras = 58;

    private readonly Entorno _entorno;
    private readonly Cita _cita;
    private readonly string _paciente;
    private IReadOnlyList<CitaDelDia> _agenda = [];
    private bool _listo;

    /// <summary>El nuevo inicio elegido (al guardar).</summary>
    public DateTime Inicio { get; private set; }
    /// <summary>La nueva duración elegida (al guardar).</summary>
    public int Minutos { get; private set; }
    /// <summary>Otras sesiones que se movieron desde esta ventana, como estaban antes (para «Deshacer»).</summary>
    public List<Cita> OtrasMovidas { get; } = [];

    private sealed record Cruce(CitaDelDia Cita, string Texto);

    public ReprogramarCitaWindow(Entorno entorno, Cita cita, string paciente)
    {
        InitializeComponent();
        _entorno = entorno;
        _cita = cita;
        _paciente = paciente;
        TituloText.Text = $"Reprogramar la sesión de {paciente}";
        var inicio = cita.FechaInicio;
        ActualText.Text = $"Ahora: {Fecha(inicio)}, {Hora(inicio)} – {Hora(cita.FechaFin)} ({Duracion((int)cita.Minutos)}).";

        HoraCombo.ItemsSource = Enumerable.Range(0, 24).Select(h => new OpcionHora(h)).ToList();
        HoraCombo.SelectedIndex = inicio.Hour;
        MinutoCombo.ItemsSource = Enumerable.Range(0, 12).Select(i => (i * 5).ToString("00")).ToList();
        MinutoCombo.Text = inicio.Minute.ToString("00");
        switch (cita.Minutos)
        {
            case 30: Duracion30.IsChecked = true; break;
            case 60: Duracion60.IsChecked = true; break;
            default: DuracionOtra.IsChecked = true; break;
        }
        MinutosBox.Text = cita.Minutos.ToString(CultureInfo.InvariantCulture);
        DiaCalendario.SelectedDate = inicio.Date;
        _listo = true;
        Loaded += (_, _) => { CargarAgenda(); DesplazarAlNuevo(); };
    }

    private sealed record OpcionHora(int Hora)
    {
        public override string ToString() => new DateTime(2000, 1, 1, Hora, 0, 0).ToString("h tt", Colombia);
    }

    private static string Fecha(DateTime d) => d.ToString("dddd d 'de' MMMM 'de' yyyy", Colombia);
    private static string Hora(DateTime d) => d.ToString("h:mm tt", Colombia);
    private static string Duracion(int minutos) => minutos switch
    {
        60 => "1 hora",
        _ when minutos % 60 == 0 => $"{minutos / 60} horas",
        _ when minutos > 60 => $"{minutos / 60} h {minutos % 60} min",
        _ => $"{minutos} min",
    };

    // ───────────── Lo elegido ─────────────

    private DateOnly? Dia => DiaCalendario.SelectedDate is { } d ? DateOnly.FromDateTime(d) : null;

    private int? Minuto => int.TryParse(MinutoCombo.Text.Trim(), out int m) && m is >= 0 and <= 59 ? m : null;

    private int? DuracionElegida =>
        Duracion30.IsChecked == true ? 30
        : Duracion60.IsChecked == true ? 60
        : int.TryParse(MinutosBox.Text.Trim(), out int m) && m is > 0 and <= 600 ? m : null;

    private DateTime? InicioElegido => Dia is { } d && HoraCombo.SelectedItem is OpcionHora h && Minuto is { } m
        ? d.ToDateTime(new TimeOnly(h.Hora, m))
        : null;

    private void Dia_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_listo) return;
        CargarAgenda();
    }

    private void DiaAnterior_Click(object sender, RoutedEventArgs e) => MoverDia(-1);
    private void DiaSiguiente_Click(object sender, RoutedEventArgs e) => MoverDia(1);
    private void MoverDia(int dias)
    {
        if (DiaCalendario.SelectedDate is { } d) DiaCalendario.SelectedDate = d.AddDays(dias);
    }

    private void Horario_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_listo) return;
        // Al elegir de la lista, el texto del combo editable aún no cambió.
        if (sender == MinutoCombo && MinutoCombo.SelectedItem is string s) MinutoCombo.Text = s;
        Actualizar();
    }

    private void Minuto_KeyUp(object sender, KeyEventArgs e) { if (_listo) Actualizar(); }
    private void Minuto_LostFocus(object sender, RoutedEventArgs e)
    {
        if (Minuto is { } m) MinutoCombo.Text = m.ToString("00");
        Actualizar();
    }

    private void Duracion_Changed(object sender, RoutedEventArgs e)
    {
        if (MinutosBox is null) return; // durante InitializeComponent
        MinutosBox.IsEnabled = DuracionOtra.IsChecked == true;
        if (DuracionOtra.IsChecked == true && _listo) MinutosBox.Focus();
        if (_listo) Actualizar();
    }

    private void Minutos_TextChanged(object sender, TextChangedEventArgs e) { if (_listo) Actualizar(); }

    // ───────────── Agenda ─────────────

    private void CargarAgenda()
    {
        if (Dia is not { } dia) return;
        _agenda = _entorno.Citas.DelDia(dia);
        AgendaTitulo.Text = "Agenda del " + Fecha(dia.ToDateTime(TimeOnly.MinValue));
        Actualizar();
    }

    private void Actualizar()
    {
        var inicio = InicioElegido;
        var minutos = DuracionElegida;
        GuardarButton.IsEnabled = inicio is not null && minutos is not null;
        if (inicio is not { } i || minutos is not { } m)
        {
            NuevoText.Text = Minuto is null ? "Escribe un minuto entre 0 y 59." : "Escribe la duración en minutos (de 1 a 600).";
            CrucesBorder.Visibility = Visibility.Collapsed;
            Dibujar(null, null, new HashSet<long>());
            return;
        }

        var fin = i.AddMinutes(m);
        NuevoText.Text = $"Quedaría: {Fecha(i)}, {Hora(i)} – {Hora(fin)} ({Duracion(m)}).";
        var cruces = RegistroCitas.Cruces(_agenda, i, fin, _cita.Id)
            .Select(x => new Cruce(x, $"{x.Paciente}, {Hora(x.Cita.FechaInicio)} – {Hora(x.Cita.FechaFin)}"))
            .ToList();
        CrucesLista.ItemsSource = cruces;
        CrucesBorder.Visibility = cruces.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Dibujar(i, fin, cruces.Select(x => x.Cita.Cita.Id).ToHashSet());
    }

    private (int Desde, int Hasta) RangoHoras(DateTime? inicio, DateTime? fin)
    {
        int desde = 6, hasta = 21;
        foreach (var x in _agenda)
        {
            desde = Math.Min(desde, x.Cita.FechaInicio.Hour);
            hasta = Math.Max(hasta, x.Cita.FechaFin.Hour + (x.Cita.FechaFin.Minute > 0 ? 1 : 0));
        }
        if (inicio is { } i) desde = Math.Min(desde, i.Hour);
        if (fin is { } f && Dia is { } dia) hasta = f.Date > dia.ToDateTime(TimeOnly.MinValue) ? 24 : Math.Max(hasta, f.Hour + (f.Minute > 0 ? 1 : 0));
        return (desde, Math.Min(hasta, 24));
    }

    private Brush Pincel(string clave) => (Brush)FindResource(clave);

    private void Dibujar(DateTime? inicio, DateTime? fin, IReadOnlySet<long> cruzadas)
    {
        if (Dia is not { } dia) return;
        Agenda.Children.Clear();
        var (desde, hasta) = RangoHoras(inicio, fin);
        Agenda.Height = (hasta - desde) * AltoHora + 8;
        double ancho = Math.Max(120, Agenda.ActualWidth - MargenHoras - 8);
        var base0 = dia.ToDateTime(new TimeOnly(desde, 0));
        double Y(DateTime t) => (t - base0).TotalHours * AltoHora + 4;

        for (int h = desde; h <= hasta; h++)
        {
            double y = (h - desde) * AltoHora + 4;
            Agenda.Children.Add(new Line
            {
                X1 = MargenHoras - 4, X2 = MargenHoras + ancho, Y1 = y, Y2 = y,
                Stroke = Pincel("BordeTarjetaBrush"), StrokeThickness = 1,
            });
            if (h < 24)
            {
                var etiqueta = new TextBlock
                {
                    Text = new DateTime(2000, 1, 1, h, 0, 0).ToString("h tt", Colombia),
                    FontSize = 11.5, Foreground = Pincel("TextoSecundarioBrush"),
                };
                Canvas.SetLeft(etiqueta, 4);
                Canvas.SetTop(etiqueta, y - 8);
                Agenda.Children.Add(etiqueta);
            }
        }

        // Bloques: las otras sesiones del día, la de antes (si es de este día) y la nueva. Las que se pisan van en carriles.
        var bloques = new List<(DateTime Ini, DateTime Fin, string Texto, string Tipo, CitaDelDia? Cita)>();
        foreach (var x in _agenda)
        {
            if (x.Cita.Id == _cita.Id)
            {
                if (inicio != x.Cita.FechaInicio || fin != x.Cita.FechaFin)
                    bloques.Add((x.Cita.FechaInicio, x.Cita.FechaFin, $"Antes: {_paciente}", "antes", null));
                continue;
            }
            string tipo = !x.Cita.OcupaEspacio ? "cancelada" : cruzadas.Contains(x.Cita.Id) ? "cruce" : "otra";
            bloques.Add((x.Cita.FechaInicio, x.Cita.FechaFin, $"{x.Paciente}{(x.Cita.OcupaEspacio ? "" : " (cancelada)")}", tipo, x));
        }
        if (inicio is { } ni && fin is { } nf) bloques.Add((ni, nf, $"{_paciente} (nueva)", "nueva", null));

        var carriles = new List<DateTime>(); // fin del último bloque de cada carril
        var ubicados = new List<(int Carril, (DateTime Ini, DateTime Fin, string Texto, string Tipo, CitaDelDia? Cita) B)>();
        foreach (var b in bloques.OrderBy(b => b.Ini).ThenBy(b => b.Tipo == "nueva" ? 1 : 0))
        {
            int carril = carriles.FindIndex(f => f <= b.Ini);
            if (carril < 0) { carriles.Add(b.Fin); carril = carriles.Count - 1; }
            else carriles[carril] = b.Fin;
            ubicados.Add((carril, b));
        }
        int total = Math.Max(1, carriles.Count);
        double anchoCarril = ancho / total;

        foreach (var (carril, b) in ubicados)
        {
            var (fondo, borde, letra) = b.Tipo switch
            {
                "nueva" => (Pincel("AcentoBrush"), Pincel("AcentoBrush"), (Brush)Brushes.White),
                "cruce" => (Pincel("AvisoErrorFondoBrush"), Pincel("AvisoErrorIconoBrush"), Pincel("AvisoErrorIconoBrush")),
                "antes" => ((Brush)Brushes.Transparent, Pincel("TextoSecundarioBrush"), Pincel("TextoSecundarioBrush")),
                "cancelada" => ((Brush)Brushes.Transparent, Pincel("BordeTarjetaBrush"), Pincel("TextoSecundarioBrush")),
                _ => (Pincel("AcentoSuaveBrush"), Pincel("ConservadosBordeBrush"), Pincel("TextoPrincipalBrush")),
            };
            double y = Y(b.Ini), alto = Math.Max(18, Y(b.Fin) - y - 2);
            var bloque = new Border
            {
                Background = fondo, BorderBrush = borde, BorderThickness = new Thickness(b.Tipo == "nueva" ? 0 : 1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 3, 8, 3),
                Width = Math.Max(40, anchoCarril - 4), Height = alto,
                Opacity = b.Tipo is "antes" or "cancelada" ? 0.85 : 1,
                Child = new TextBlock
                {
                    Text = $"{b.Texto}\n{Hora(b.Ini)} – {Hora(b.Fin)}",
                    Foreground = letra, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = b.Tipo == "nueva" ? FontWeights.SemiBold : FontWeights.Normal,
                },
                ToolTip = $"{b.Texto}: {Hora(b.Ini)} – {Hora(b.Fin)}" + (b.Cita is { Cita.OcupaEspacio: true } ? "\nTócala para moverla." : ""),
            };
            if (b.Tipo == "antes") bloque.BorderBrush = new SolidColorBrush(((SolidColorBrush)borde).Color) { Opacity = 0.7 };
            if (b.Cita is { } otra && otra.Cita.OcupaEspacio)
            {
                bloque.Cursor = Cursors.Hand;
                bloque.MouseLeftButtonDown += (_, e) => { e.Handled = true; Mover(otra); };
            }
            else if (b.Tipo != "nueva") bloque.IsHitTestVisible = false; // un clic ahí pone la sesión en ese horario
            Canvas.SetLeft(bloque, MargenHoras + carril * anchoCarril);
            Canvas.SetTop(bloque, y + 1);
            Agenda.Children.Add(bloque);
        }
    }

    private void DesplazarAlNuevo()
    {
        if (InicioElegido is not { } i || Dia is not { } dia) return;
        var (desde, _) = RangoHoras(i, null);
        double y = (i - dia.ToDateTime(new TimeOnly(desde, 0))).TotalHours * AltoHora;
        AgendaScroll.ScrollToVerticalOffset(Math.Max(0, y - AltoHora * 1.5));
    }

    private void Agenda_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && _listo) Actualizar();
    }

    /// <summary>Un clic en un espacio de la agenda pone ahí la sesión (al cuarto de hora más cercano).</summary>
    private void Agenda_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Dia is null) return;
        var (desde, hasta) = RangoHoras(InicioElegido, null);
        double horas = (e.GetPosition(Agenda).Y - 4) / AltoHora;
        int cuartos = (int)Math.Round(horas * 4);
        int minutosDia = Math.Clamp(desde * 60 + cuartos * 15, 0, Math.Min(hasta, 24) * 60 - 15);
        _listo = false;
        HoraCombo.SelectedIndex = minutosDia / 60;
        MinutoCombo.Text = (minutosDia % 60).ToString("00");
        _listo = true;
        Actualizar();
    }

    // ───────────── Mover otra sesión ─────────────

    private void MoverOtra_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is Cruce c) Mover(c.Cita);
    }

    private void Mover(CitaDelDia otra)
    {
        var ventana = new ReprogramarCitaWindow(_entorno, otra.Cita, otra.Paciente) { Owner = this };
        if (ventana.ShowDialog() != true) return;
        _entorno.Citas.Reprogramar(otra.Cita.Id, ventana.Inicio, ventana.Minutos, AutorCambio.Usuario);
        OtrasMovidas.Add(otra.Cita);
        OtrasMovidas.AddRange(ventana.OtrasMovidas);
        CargarAgenda();
    }

    // ───────────── Guardar ─────────────

    private void Guardar_Click(object sender, RoutedEventArgs e)
    {
        if (InicioElegido is not { } inicio || DuracionElegida is not { } minutos) return;
        if (inicio == _cita.FechaInicio && minutos == _cita.Minutos)
        {
            DialogResult = false;
            return;
        }
        var cruces = RegistroCitas.Cruces(_agenda, inicio, inicio.AddMinutes(minutos), _cita.Id);
        if (cruces.Count > 0 &&
            Dialogo.Mostrar($"El nuevo horario se cruza con:\n\n{string.Join("\n", cruces.Select(x => $"• {x.Paciente}, {Hora(x.Cita.FechaInicio)} – {Hora(x.Cita.FechaFin)}"))}" +
                            "\n\nPuedes mover esa sesión con «Mover…». ¿Guardar así de todas formas?",
                            "Sesiones cruzadas", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        Inicio = inicio;
        Minutos = minutos;
        DialogResult = true;
    }
}

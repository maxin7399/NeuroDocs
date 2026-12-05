using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NeuroDocs.Vistas;

/// <summary>
/// Desplazamiento suave con la rueda del mouse: cada paso de la rueda mueve menos que el de Windows y el movimiento
/// se reparte en varios cuadros, con frenado al final. Se activa con <c>v:DesplazamientoSuave.Activo="True"</c> en un
/// ScrollViewer o en un control que tenga uno dentro (DataGrid, ListBox). Funciona en píxeles: el control debe tener
/// <c>ScrollViewer.CanContentScroll="False"</c>. Si Windows tiene las animaciones apagadas, el paso es directo.
/// Además, en toda la app (<see cref="ActivarShiftHorizontal"/>): Shift + rueda mueve hacia los lados.
/// </summary>
public static class DesplazamientoSuave
{
    /// <summary>Píxeles por paso de la rueda (Windows mueve unos 48 con tres líneas; aquí más despacio).</summary>
    private const double PixelesPorPaso = 38;
    /// <summary>Hacia los lados un poco más: las columnas son anchas.</summary>
    private const double PixelesPorPasoHorizontal = 60;
    /// <summary>Fracción de lo que falta que se recorre en cada cuadro (más bajo = más lento y suave).</summary>
    private const double Suavidad = 0.16;

    public static readonly DependencyProperty ActivoProperty = DependencyProperty.RegisterAttached(
        "Activo", typeof(bool), typeof(DesplazamientoSuave), new PropertyMetadata(false, ActivoCambiado));

    public static bool GetActivo(DependencyObject d) => (bool)d.GetValue(ActivoProperty);
    public static void SetActivo(DependencyObject d, bool valor) => d.SetValue(ActivoProperty, valor);

    private static readonly DependencyProperty EstadoVerticalProperty = DependencyProperty.RegisterAttached(
        "EstadoVertical", typeof(Estado), typeof(DesplazamientoSuave));
    private static readonly DependencyProperty EstadoHorizontalProperty = DependencyProperty.RegisterAttached(
        "EstadoHorizontal", typeof(Estado), typeof(DesplazamientoSuave));

    private sealed class Estado
    {
        public double Destino = double.NaN;
        public bool Animando;
    }

    private static bool _shiftActivado;

    /// <summary>
    /// Shift + rueda mueve hacia los lados en cualquier ScrollViewer de la app (WPF no lo trae). Se llama una vez al
    /// arrancar.
    /// </summary>
    public static void ActivarShiftHorizontal()
    {
        if (_shiftActivado) return;
        _shiftActivado = true;
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
                                          new MouseWheelEventHandler(RuedaConShift));
    }

    private static bool ShiftPresionado => (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    private static void RuedaConShift(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || !ShiftPresionado || sender is not ScrollViewer exterior) return;
        if (MoverHaciaLosLados(exterior, e.OriginalSource as DependencyObject, e.Delta)) e.Handled = true;
    }

    /// <summary>
    /// Mueve hacia los lados el ScrollViewer más interno (entre <paramref name="origen"/> y <paramref name="exterior"/>)
    /// que pueda ir en esa dirección: el evento llega primero al de más afuera. Falso si ninguno puede.
    /// </summary>
    internal static bool MoverHaciaLosLados(ScrollViewer exterior, DependencyObject? origen, int delta)
    {
        for (var d = origen; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
        {
            if (d is ScrollViewer s && s.ScrollableWidth > 0 && PuedeMoverHorizontal(s, delta))
            {
                Animar(s, EstadoHorizontalProperty, delta / 120.0 * PixelesPorPasoHorizontal, horizontal: true);
                return true;
            }
            if (ReferenceEquals(d, exterior)) break;
        }
        return false;
    }

    private static void ActivoCambiado(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement elemento) return;
        if ((bool)e.NewValue) elemento.PreviewMouseWheel += Rueda;
        else elemento.PreviewMouseWheel -= Rueda;
    }

    private static void Rueda(object sender, MouseWheelEventArgs e)
    {
        if (ShiftPresionado) return; // hacia los lados: lo atiende RuedaConShift
        if (sender is not DependencyObject d || Buscar(d) is not { } visor) return;
        // Un ScrollViewer anidado que todavía puede moverse (un cuadro de texto largo) se queda con la rueda.
        if (e.OriginalSource is DependencyObject origen && Anidado(origen, visor) is { } interno && PuedeMover(interno, e.Delta)) return;
        if (visor.ScrollableHeight <= 0) return;
        e.Handled = true;
        Animar(visor, EstadoVerticalProperty, e.Delta / 120.0 * PixelesPorPaso, horizontal: false);
    }

    /// <summary>Mueve el visor <paramref name="paso"/> píxeles hacia arriba o la izquierda (negativo: abajo o derecha).</summary>
    private static void Animar(ScrollViewer visor, DependencyProperty propiedad, double paso, bool horizontal)
    {
        double Actual() => horizontal ? visor.HorizontalOffset : visor.VerticalOffset;
        double Maximo() => horizontal ? visor.ScrollableWidth : visor.ScrollableHeight;
        void Ir(double valor)
        {
            if (horizontal) visor.ScrollToHorizontalOffset(valor);
            else visor.ScrollToVerticalOffset(valor);
        }

        var estado = (Estado?)visor.GetValue(propiedad);
        if (estado is null) { estado = new Estado(); visor.SetValue(propiedad, estado); }
        double desde = estado.Animando && !double.IsNaN(estado.Destino) ? estado.Destino : Actual();
        estado.Destino = Math.Clamp(desde - paso, 0, Maximo());

        if (!SystemParameters.ClientAreaAnimation)
        {
            Ir(estado.Destino);
            return;
        }
        if (estado.Animando) return;
        estado.Animando = true;

        void Cuadro(object? s, EventArgs a)
        {
            double actual = Actual();
            double falta = estado.Destino - actual;
            if (Math.Abs(falta) < 0.5 || !visor.IsLoaded)
            {
                Ir(estado.Destino);
                CompositionTarget.Rendering -= Cuadro;
                estado.Animando = false;
                return;
            }
            Ir(actual + falta * Suavidad);
        }
        CompositionTarget.Rendering += Cuadro;
    }

    private static ScrollViewer? Buscar(DependencyObject d)
    {
        if (d is ScrollViewer s) return s;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (Buscar(VisualTreeHelper.GetChild(d, i)) is { } encontrado) return encontrado;
        return null;
    }

    /// <summary>El ScrollViewer más cercano al origen de la rueda que está dentro del principal.</summary>
    private static ScrollViewer? Anidado(DependencyObject origen, ScrollViewer principal)
    {
        for (var d = origen; d is not null && !ReferenceEquals(d, principal); d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
            if (d is ScrollViewer s) return s;
        return null;
    }

    private static bool PuedeMover(ScrollViewer s, int delta) =>
        delta > 0 ? s.VerticalOffset > 0 : s.VerticalOffset < s.ScrollableHeight;

    private static bool PuedeMoverHorizontal(ScrollViewer s, int delta) =>
        delta > 0 ? s.HorizontalOffset > 0 : s.HorizontalOffset < s.ScrollableWidth;
}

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
/// </summary>
public static class DesplazamientoSuave
{
    /// <summary>Píxeles por paso de la rueda (Windows mueve unos 48 con tres líneas; aquí más despacio).</summary>
    private const double PixelesPorPaso = 38;
    /// <summary>Fracción de lo que falta que se recorre en cada cuadro (más bajo = más lento y suave).</summary>
    private const double Suavidad = 0.16;

    public static readonly DependencyProperty ActivoProperty = DependencyProperty.RegisterAttached(
        "Activo", typeof(bool), typeof(DesplazamientoSuave), new PropertyMetadata(false, ActivoCambiado));

    public static bool GetActivo(DependencyObject d) => (bool)d.GetValue(ActivoProperty);
    public static void SetActivo(DependencyObject d, bool valor) => d.SetValue(ActivoProperty, valor);

    private static readonly DependencyProperty EstadoProperty = DependencyProperty.RegisterAttached(
        "Estado", typeof(Estado), typeof(DesplazamientoSuave));

    private sealed class Estado
    {
        public double Destino = double.NaN;
        public bool Animando;
    }

    private static void ActivoCambiado(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement elemento) return;
        if ((bool)e.NewValue) elemento.PreviewMouseWheel += Rueda;
        else elemento.PreviewMouseWheel -= Rueda;
    }

    private static void Rueda(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject d || Buscar(d) is not { } visor) return;
        // Un ScrollViewer anidado que todavía puede moverse (un cuadro de texto largo) se queda con la rueda.
        if (e.OriginalSource is DependencyObject origen && Anidado(origen, visor) is { } interno && PuedeMover(interno, e.Delta)) return;
        if (visor.ScrollableHeight <= 0) return;
        e.Handled = true;

        var estado = (Estado?)visor.GetValue(EstadoProperty);
        if (estado is null) { estado = new Estado(); visor.SetValue(EstadoProperty, estado); }
        double desde = estado.Animando && !double.IsNaN(estado.Destino) ? estado.Destino : visor.VerticalOffset;
        estado.Destino = Math.Clamp(desde - e.Delta / 120.0 * PixelesPorPaso, 0, visor.ScrollableHeight);

        if (!SystemParameters.ClientAreaAnimation)
        {
            visor.ScrollToVerticalOffset(estado.Destino);
            return;
        }
        if (estado.Animando) return;
        estado.Animando = true;

        void Cuadro(object? s, EventArgs a)
        {
            double actual = visor.VerticalOffset;
            double falta = estado.Destino - actual;
            if (Math.Abs(falta) < 0.5 || !visor.IsLoaded)
            {
                visor.ScrollToVerticalOffset(estado.Destino);
                CompositionTarget.Rendering -= Cuadro;
                estado.Animando = false;
                return;
            }
            visor.ScrollToVerticalOffset(actual + falta * Suavidad);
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
}

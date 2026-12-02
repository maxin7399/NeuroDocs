using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NeuroDocs.Vistas;

/// <summary>
/// Preguntas y avisos con el diseño de la app, en lugar del MessageBox de Windows.
/// Misma forma de uso: <c>Dialogo.Mostrar(mensaje, titulo, MessageBoxButton.YesNo, MessageBoxImage.Question)</c>.
/// </summary>
public partial class Dialogo : Window
{
    private MessageBoxResult _resultado;

    private Dialogo() => InitializeComponent();

    public static MessageBoxResult Mostrar(string mensaje, string titulo,
                                           MessageBoxButton botones = MessageBoxButton.OK,
                                           MessageBoxImage icono = MessageBoxImage.Information)
    {
        var dialogo = new Dialogo { Title = titulo };
        dialogo.TituloText.Text = titulo;
        dialogo.MensajeText.Text = mensaje;

        var (glifo, fondo, color) = icono switch
        {
            MessageBoxImage.Question => ("", "AcentoSuaveBrush", "AcentoBrush"),
            MessageBoxImage.Warning => ("", "AvisoAdvertenciaFondoBrush", "AvisoAdvertenciaIconoBrush"),
            MessageBoxImage.Error => ("", "AvisoErrorFondoBrush", "AvisoErrorIconoBrush"),
            _ => ("", "AvisoInfoFondoBrush", "AvisoInfoIconoBrush"),
        };
        dialogo.IconoText.Text = glifo;
        dialogo.IconoFondo.Background = (Brush)dialogo.FindResource(fondo);
        dialogo.IconoText.Foreground = (Brush)dialogo.FindResource(color);

        // El primero es la acción principal (Enter); el último, la de escape (Esc o cerrar la ventana).
        var opciones = botones switch
        {
            MessageBoxButton.YesNo => new[] { ("Sí", MessageBoxResult.Yes), ("No", MessageBoxResult.No) },
            MessageBoxButton.YesNoCancel => [("Sí", MessageBoxResult.Yes), ("No", MessageBoxResult.No), ("Cancelar", MessageBoxResult.Cancel)],
            MessageBoxButton.OKCancel => [("Aceptar", MessageBoxResult.OK), ("Cancelar", MessageBoxResult.Cancel)],
            _ => [("Aceptar", MessageBoxResult.OK)],
        };
        dialogo._resultado = opciones[^1].Item2;
        for (int i = 0; i < opciones.Length; i++)
        {
            var (texto, resultado) = opciones[i];
            var boton = new Button
            {
                Content = texto,
                MinWidth = 96,
                Margin = new Thickness(10, 0, 0, 0),
                IsDefault = i == 0,
                IsCancel = i == opciones.Length - 1,
            };
            if (i == 0) boton.Style = (Style)dialogo.FindResource("BotonPrincipalStyle");
            boton.Click += (_, _) => { dialogo._resultado = resultado; dialogo.DialogResult = true; };
            dialogo.BotonesPanel.Children.Add(boton);
        }

        // Dueño: la ventana activa de la app (si no hay ninguna visible, se centra en la pantalla).
        var dueno = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != dialogo)
                    ?? Application.Current?.MainWindow;
        if (dueno is { IsVisible: true }) dialogo.Owner = dueno;
        else dialogo.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        dialogo.ShowDialog();
        return dialogo._resultado;
    }
}

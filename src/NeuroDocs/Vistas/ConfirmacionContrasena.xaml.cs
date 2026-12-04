using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>
/// Confirmación de una acción delicada con la contraseña de acceso de la app: dice qué va a pasar, muestra una nota
/// (por ejemplo, si hay copia de seguridad) y una casilla opcional, y solo deja seguir con la contraseña correcta.
/// Tras 5 intentos fallidos se cierra sin hacer nada.
/// </summary>
public partial class ConfirmacionContrasena : Window
{
    private const int IntentosMaximos = 5;
    private int _fallos;
    private Func<string, bool> _verificar = _ => false;

    private ConfirmacionContrasena() => InitializeComponent();

    /// <summary>Nivel de la nota: aviso (amarillo) o peligro (rojo).</summary>
    public enum Nota { Informacion, Advertencia, Peligro }

    /// <param name="opcion">Texto de una casilla (marcada al abrir); su valor queda en <paramref name="opcionMarcada"/>.</param>
    /// <param name="verificar">Para pruebas: por defecto, la contraseña guardada en la configuración.</param>
    public static bool Pedir(string titulo, string mensaje, string accion, bool peligro,
                             out bool opcionMarcada, string? nota = null, Nota nivelNota = Nota.Informacion,
                             string? opcion = null, Func<string, bool>? verificar = null)
    {
        var v = new ConfirmacionContrasena { Title = titulo };
        v.TituloText.Text = titulo;
        v.MensajeText.Text = mensaje;
        v.AccionButton.Content = accion;
        v._verificar = verificar ?? VerificarGuardada;

        var (glifo, fondo, color) = peligro
            ? ("", "AvisoErrorFondoBrush", "AvisoErrorIconoBrush")
            : ("", "AcentoSuaveBrush", "AcentoBrush");
        v.IconoText.Text = glifo;
        v.IconoFondo.Background = (Brush)v.FindResource(fondo);
        v.IconoText.Foreground = (Brush)v.FindResource(color);
        if (peligro)
        {
            v.AccionButton.Background = (Brush)v.FindResource("AvisoErrorIconoBrush");
            v.AccionButton.BorderBrush = (Brush)v.FindResource("AvisoErrorIconoBrush");
        }

        if (nota is not null)
        {
            v.NotaText.Text = nota;
            v.NotaBorder.Visibility = Visibility.Visible;
            var (fondoNota, colorNota) = nivelNota switch
            {
                Nota.Peligro => ("AvisoErrorFondoBrush", "AvisoErrorIconoBrush"),
                Nota.Advertencia => ("AvisoAdvertenciaFondoBrush", "AvisoAdvertenciaIconoBrush"),
                _ => ("AcentoSuaveBrush", "TextoPrincipalBrush"),
            };
            v.NotaBorder.Background = (Brush)v.FindResource(fondoNota);
            v.NotaText.Foreground = (Brush)v.FindResource(colorNota);
        }
        if (opcion is not null)
        {
            v.OpcionText.Text = opcion;
            v.OpcionCheck.IsChecked = true;
            v.OpcionCheck.Visibility = Visibility.Visible;
        }

        var dueno = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w != v)
                    ?? Application.Current?.MainWindow;
        if (dueno is { IsVisible: true }) v.Owner = dueno;
        else v.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        v.Loaded += (_, _) => v.ContrasenaBox.Focus();
        bool ok = v.ShowDialog() == true;
        opcionMarcada = v.OpcionCheck.IsChecked == true;
        return ok;
    }

    private static bool VerificarGuardada(string contrasena)
    {
        var ajustes = AjustesUsuario.Cargar();
        return ajustes.TieneContrasena && ajustes.VerificarContrasena(contrasena);
    }

    private void AccionButton_Click(object sender, RoutedEventArgs e) => Intentar();

    private void ContrasenaBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        // Se marca atendido: si no, el mismo Enter, al cerrarse esta ventana, activa el botón predeterminado de la
        // ventana de atrás (en Configuración, «Guardar», que la cerraba y hacía caer la app).
        e.Handled = true;
        Intentar();
    }

    private void Intentar()
    {
        if (ContrasenaBox.Password.Length == 0)
        {
            Error("Escribe la contraseña.");
            return;
        }
        if (_verificar(ContrasenaBox.Password))
        {
            DialogResult = true;
            return;
        }
        _fallos++;
        ContrasenaBox.Clear();
        if (_fallos >= IntentosMaximos)
        {
            DialogResult = false;
            return;
        }
        Error($"Contraseña incorrecta. Te quedan {IntentosMaximos - _fallos} intento(s).");
    }

    private void Error(string texto)
    {
        ErrorText.Text = texto;
        ErrorText.Visibility = Visibility.Visible;
        ContrasenaBox.Focus();
    }

    private void CancelarButton_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

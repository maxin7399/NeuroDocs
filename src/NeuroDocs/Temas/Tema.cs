using System.Windows;
using System.Windows.Media;
using NeuroDocs.Services;

namespace NeuroDocs.Temas;

/// <summary>Un tema de colores de Configuración: su paleta es <c>Temas/Paleta{Clave}.xaml</c>.</summary>
public sealed record OpcionTema(string Clave, string Nombre, string Descripcion, string Fondo, string Barra, string Acento)
{
    public Brush FondoMuestra => Pincel(Fondo);
    public Brush BarraMuestra => Pincel(Barra);
    public Brush AcentoMuestra => Pincel(Acento);

    private static Brush Pincel(string color)
    {
        var pincel = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        pincel.Freeze();
        return pincel;
    }
}

/// <summary>
/// Tema de colores elegido en Configuración. Se lee una sola vez al abrir la app: los estilos toman los
/// colores con StaticResource, así que un cambio se ve al reiniciar.
/// </summary>
public static class Tema
{
    public const string PorDefecto = "Pizarra";

    public static readonly IReadOnlyList<OpcionTema> Opciones =
    [
        new("Lavanda", "Lavanda", "Morado con brillos", "#E6DFF3", "#7A2FBA", "#9B3FD9"),
        new("Pizarra", "Pizarra", "Gris azulado con azul marino", "#EBF0F7", "#24395A", "#2B66AD"),
        new("Salvia", "Salvia", "Gris verdoso con verde azulado", "#EDF2F1", "#2E4A47", "#2C7A70"),
        new("Grafito", "Grafito", "Oscuro suave, para poca luz", "#2A2F37", "#20242B", "#4F86C2"),
    ];

    /// <summary>Clave del tema en uso. La variable de entorno NEURODOCS_TEMA lo fuerza (pruebas de la interfaz).</summary>
    public static string Actual { get; } = Normalizar(
        Environment.GetEnvironmentVariable("NEURODOCS_TEMA") is { Length: > 0 } forzado ? forzado : LeerAjuste());

    /// <summary>Brillos, luz que sigue al mouse y botones píldora: solo la lavanda.</summary>
    public static bool ConBrillo => Actual == "Lavanda";

    public static bool Oscuro => Actual == "Grafito";

    public static string Normalizar(string? clave) =>
        Opciones.FirstOrDefault(o => string.Equals(o.Clave, clave, StringComparison.OrdinalIgnoreCase))?.Clave ?? PorDefecto;

    public static Uri Paleta => new($"pack://application:,,,/NeuroDocs;component/Temas/Paleta{Actual}.xaml", UriKind.Absolute);

    private static string? LeerAjuste()
    {
        try { return AjustesUsuario.Cargar().Tema; }
        catch { return null; } // sin acceso a la configuración: el tema de siempre
    }
}

/// <summary>Diccionario de App.xaml que carga la paleta del tema elegido (antes que los estilos que la usan).</summary>
public sealed class PaletaActual : ResourceDictionary
{
    public PaletaActual() => Source = Tema.Paleta;
}

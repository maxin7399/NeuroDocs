using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>
/// Qué historia clínica es: «ECC» (evaluación del componente cognitivo) o una ayuda diagnóstica «AD4», «AD5»…
/// Primero por el título; si el título no lo dice, por el nombre con el que llegó el archivo; si tampoco, ECC.
/// </summary>
public static partial class TipoHistoria
{
    public const string PorDefecto = "ECC";

    // «…GomezAD5», «…RiosEcc», «ECC Laura»: la sigla al final del nombre o antes de algo que no es letra.
    [GeneratedRegex(@"(ECC|AD\d{1,2})(?=$|[^A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex SiglaEnNombre();

    /// <param name="normalizadas">Líneas del documento ya normalizadas (<see cref="TextoUtil.Normalizar"/>).</param>
    /// <param name="nombreArchivo">Nombre con el que llegó el archivo (puede ser null).</param>
    public static string Detectar(IEnumerable<string> normalizadas, string? nombreArchivo)
    {
        var titulo = normalizadas.Take(15).ToList();
        if (titulo.Any(t => t.Contains("componente cognitivo"))) return "ECC";
        // «ADMINISTRACIÓN / APLICACIÓN DE PRUEBAS NEUROPSICOLÓGICAS - AYUDA DIAGNÓSTICA» (la que el profesional llama AD5).
        if (titulo.Any(t => t.Contains("administracion") && t.Contains("aplicacion de pruebas"))) return "AD5";
        return DelNombre(nombreArchivo) ?? PorDefecto;
    }

    /// <summary>La sigla en el nombre de un archivo, en mayúsculas, o null.</summary>
    public static string? DelNombre(string? nombreArchivo)
    {
        if (string.IsNullOrWhiteSpace(nombreArchivo)) return null;
        var m = SiglaEnNombre().Matches(Path.GetFileNameWithoutExtension(nombreArchivo));
        return m.Count == 0 ? null : m[^1].Value.ToUpperInvariant();
    }

    /// <summary>Lee el PDF o el Word y detecta el tipo. Si no se puede leer, por el nombre.</summary>
    public static string DesdeArchivo(string ruta, string? nombreOriginal = null)
    {
        try
        {
            var lineas = ruta.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
                ? ClasificadorDocumentos.LineasWord(ruta)
                : new PdfTextExtractor().ExtractLines(ruta);
            return Detectar(lineas.Select(l => TextoUtil.Normalizar(l.Text)), nombreOriginal ?? Path.GetFileName(ruta));
        }
        catch (Exception)
        {
            return DelNombre(nombreOriginal ?? ruta) ?? PorDefecto;
        }
    }
}

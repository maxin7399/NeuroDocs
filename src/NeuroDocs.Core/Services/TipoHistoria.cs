using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>De dónde salió el tipo de una historia clínica.</summary>
public enum OrigenTipoHistoria
{
    /// <summary>El título dice exactamente cuál es.</summary>
    Titulo,
    /// <summary>El título dice «Ayuda diagnóstica» (es una AD) y el número salió del nombre del archivo.</summary>
    TituloYNombre,
    /// <summary>El título dice «Ayuda diagnóstica» pero ni él ni el nombre dicen qué número: queda «AD».</summary>
    TituloSinNumero,
    NombreArchivo,
    PorDefecto,
}

/// <summary>El tipo de historia (ECC, AD4, AD5…) y de dónde salió.</summary>
public sealed record TipoHistoriaDetectado(string Sigla, OrigenTipoHistoria Origen)
{
    /// <summary>El título dijo qué tipo es (aunque el número de la AD haya salido del nombre).</summary>
    public bool PorTitulo => Origen is OrigenTipoHistoria.Titulo or OrigenTipoHistoria.TituloYNombre;

    /// <summary>Aviso para cuando el título no dijo qué historia es; null si se reconoció por el título.</summary>
    public string? Aviso(string archivo) => Origen switch
    {
        OrigenTipoHistoria.TituloSinNumero =>
            $"«{archivo}»: el título dice «Ayuda diagnóstica» pero no qué número de AD; quedó como {Sigla}.",
        OrigenTipoHistoria.NombreArchivo =>
            $"«{archivo}»: no se reconoció el tipo de historia clínica por su título; quedó como {Sigla} por el nombre del archivo.",
        OrigenTipoHistoria.PorDefecto =>
            $"«{archivo}»: no se reconoció el tipo de historia clínica por su título ni por el nombre; quedó como {Sigla}, el predeterminado.",
        _ => null,
    };
}

/// <summary>
/// Qué historia clínica es: «ECC» (evaluación del componente cognitivo) o una ayuda diagnóstica «AD4», «AD5»…
/// Primero por el título; si el título no lo dice, por el nombre con el que llegó el archivo; si tampoco, ECC.
/// Si el título no dice qué es (o es una AD sin número), hay que avisar (<see cref="TipoHistoriaDetectado.Aviso"/>).
/// Títulos conocidos (decisión del profesional, 4 de diciembre de 2026):
/// «EVALUACIÓN DEL COMPONENTE COGNITIVO» = ECC; «ADMINISTRACIÓN / APLICACIÓN DE PRUEBAS NEUROPSICOLÓGICAS – AYUDA
/// DIAGNÓSTICA» = AD5; «PRUEBA COGNITIVA – AYUDA DIAGNÓSTICA» = AD4. Cualquier otro título con «AYUDA DIAGNÓSTICA» es
/// una AD: el número sale del nombre del archivo si lo trae (AD4, AD6…); si no, queda «AD» con aviso.
/// </summary>
public static partial class TipoHistoria
{
    public const string PorDefecto = "ECC";
    /// <summary>Una ayuda diagnóstica cuyo número no se sabe.</summary>
    public const string SiglaAyudaDiagnostica = "AD";

    // «…GomezAD5», «…RiosEcc», «ECC Laura»: la sigla al final del nombre o antes de algo que no es letra.
    [GeneratedRegex(@"(ECC|AD\d{1,2})(?=$|[^A-Za-z])", RegexOptions.IgnoreCase)]
    private static partial Regex SiglaEnNombre();

    /// <param name="normalizadas">Líneas del documento ya normalizadas (<see cref="TextoUtil.Normalizar"/>).</param>
    /// <param name="nombreArchivo">Nombre con el que llegó el archivo (puede ser null).</param>
    public static string Detectar(IEnumerable<string> normalizadas, string? nombreArchivo) =>
        Reconocer(normalizadas, nombreArchivo).Sigla;

    public static TipoHistoriaDetectado Reconocer(IEnumerable<string> normalizadas, string? nombreArchivo)
    {
        var lineas = normalizadas.Take(15).ToList();
        if (PorTitulo(lineas) is { } sigla) return new(sigla, OrigenTipoHistoria.Titulo);
        if (string.Join(" ", lineas).Contains("ayuda diagnostica"))
            return DelNombre(nombreArchivo) is { } ad && ad.StartsWith("AD")
                ? new(ad, OrigenTipoHistoria.TituloYNombre)
                : new(SiglaAyudaDiagnostica, OrigenTipoHistoria.TituloSinNumero);
        if (DelNombre(nombreArchivo) is { } delNombre) return new(delNombre, OrigenTipoHistoria.NombreArchivo);
        return new(PorDefecto, OrigenTipoHistoria.PorDefecto);
    }

    /// <summary>La sigla según el título (las primeras líneas), o null si el título no es uno conocido.</summary>
    public static string? PorTitulo(IEnumerable<string> normalizadas)
    {
        // El título puede venir partido en varias líneas: se busca en todas las primeras juntas.
        string titulo = string.Join(" ", normalizadas.Take(15));
        if (titulo.Contains("componente cognitivo")) return "ECC";
        if (titulo.Contains("administracion") && titulo.Contains("aplicacion de pruebas")) return "AD5";
        if (titulo.Contains("prueba cognitiva")) return "AD4";
        return null;
    }

    /// <summary>La sigla en el nombre de un archivo, en mayúsculas, o null.</summary>
    public static string? DelNombre(string? nombreArchivo)
    {
        if (string.IsNullOrWhiteSpace(nombreArchivo)) return null;
        var m = SiglaEnNombre().Matches(Path.GetFileNameWithoutExtension(nombreArchivo));
        return m.Count == 0 ? null : m[^1].Value.ToUpperInvariant();
    }

    /// <summary>Lee el PDF o el Word y detecta el tipo. Si no se puede leer, por el nombre.</summary>
    public static string DesdeArchivo(string ruta, string? nombreOriginal = null) => ReconocerArchivo(ruta, nombreOriginal).Sigla;

    public static TipoHistoriaDetectado ReconocerArchivo(string ruta, string? nombreOriginal = null)
    {
        string nombre = nombreOriginal ?? Path.GetFileName(ruta);
        try
        {
            var lineas = ruta.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
                ? ClasificadorDocumentos.LineasWord(ruta)
                : new PdfTextExtractor().ExtractLines(ruta);
            return Reconocer(lineas.Select(l => TextoUtil.Normalizar(l.Text)), nombre);
        }
        catch (Exception)
        {
            return Reconocer([], nombre);
        }
    }
}

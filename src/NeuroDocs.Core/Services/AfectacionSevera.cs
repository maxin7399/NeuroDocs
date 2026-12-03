namespace NeuroDocs.Services;

/// <summary>
/// Qué diagnósticos cuentan como «afectación severa» en los listados que pide el centro. El profesional no lleva
/// ese dato aparte: sale del código CIE-10. La lista por defecto agrupa los diagnósticos de la tabla oficial que
/// implican un deterioro cognitivo mayor o un daño cerebral grave; el trastorno cognoscitivo leve (F06.7), el
/// retraso mental leve o moderado, el TDAH, los trastornos del ánimo, etc. no cuentan.
/// Se puede pasar otra lista (por ejemplo, la que el profesional ajuste en Configuración).
/// </summary>
public static class AfectacionSevera
{
    /// <summary>Grupo de códigos: los que empiezan por <see cref="Prefijo"/> (sin punto, como guarda <see cref="Cie10"/>).</summary>
    public sealed record Grupo(string Prefijo, string Nombre);

    public static IReadOnlyList<Grupo> PorDefecto { get; } =
    [
        new("F00", "Demencia en la enfermedad de Alzheimer"),
        new("F01", "Demencia vascular"),
        new("F02", "Demencia en otras enfermedades (Pick, Parkinson, Huntington…)"),
        new("F03", "Demencia no especificada"),
        new("F04", "Síndrome amnésico orgánico"),
        new("F72", "Retraso mental grave"),
        new("F73", "Retraso mental profundo"),
        new("G10", "Enfermedad de Huntington"),
        new("G30", "Enfermedad de Alzheimer"),
        new("G310", "Atrofia cerebral circunscrita (demencia frontotemporal)"),
        new("G311", "Degeneración cerebral senil"),
        new("G318", "Otras enfermedades degenerativas especificadas (cuerpos de Lewy…)"),
        new("G931", "Lesión cerebral anóxica"),
        new("S062", "Traumatismo cerebral difuso"),
        new("S067", "Traumatismo intracraneal con coma prolongado"),
    ];

    /// <summary>El grupo severo al que pertenece el código, o null si no es severo (o no es un código válido).</summary>
    public static Grupo? Clasificar(string? codigo, IEnumerable<Grupo>? grupos = null)
    {
        if (Cie10.Normalizar(codigo) is not { } c) return null;
        return (grupos ?? PorDefecto)
            .Where(g => c.StartsWith(g.Prefijo, StringComparison.Ordinal))
            .MaxBy(g => g.Prefijo.Length); // el grupo más específico
    }

    public static bool EsSevera(string? codigo, IEnumerable<Grupo>? grupos = null) => Clasificar(codigo, grupos) is not null;

    /// <summary>
    /// Lista guardada en <c>parametros</c>: un grupo por línea, «prefijo | nombre» (el nombre es opcional).
    /// Sin texto, o sin ningún código válido, vale la lista por defecto.
    /// </summary>
    public static IReadOnlyList<Grupo> Leer(string? texto)
    {
        var grupos = (texto ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(linea =>
            {
                var partes = linea.Split('|', 2, StringSplitOptions.TrimEntries);
                string prefijo = new string(partes[0].Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
                return System.Text.RegularExpressions.Regex.IsMatch(prefijo, "^[A-Z][0-9]{1,3}[0-9X]?$")
                    ? new Grupo(prefijo, partes.Length > 1 && partes[1].Length > 0 ? partes[1] : Cie10.Descripcion(prefijo) ?? prefijo)
                    : null;
            })
            .OfType<Grupo>().ToList();
        return grupos.Count == 0 ? PorDefecto : grupos;
    }

    public static string Escribir(IEnumerable<Grupo> grupos) => string.Join("\n", grupos.Select(g => $"{g.Prefijo} | {g.Nombre}"));
}

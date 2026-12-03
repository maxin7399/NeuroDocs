using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>Lo que el profesional escribe en el título de una cita además de los datos del paciente.</summary>
public enum MarcaCita
{
    /// <summary>Cita normal: si ya pasó, cuenta como asistida.</summary>
    Ninguna,
    /// <summary>«NO ASISTIO», «NO VINO», «INASISTENCIA»…</summary>
    NoAsistio,
    /// <summary>«CANCELADA», «REPROGRAMADA», «APLAZADA»: no cuenta ni como asistencia ni como inasistencia.</summary>
    Cancelada,
    /// <summary>«BLOQUEADO»: un espacio sin citas.</summary>
    Bloqueado,
}

/// <param name="Marca">Lo que se entendió.</param>
/// <param name="Resto">El título sin la marca, para leer la línea del paciente.</param>
/// <param name="Aviso">Algo parecido a una marca que no se reconoció con seguridad: se deja como estaba y se avisa.</param>
public sealed record AnalisisTitulo(MarcaCita Marca, string Resto, string? Aviso = null);

/// <summary>
/// Reconoce las marcas del título de una cita aunque estén mal escritas: «NO ASISTIO», «NO ASITIO»,
/// «NO ASISISTO», «NOASISTIO», «NO ASIS TIO», «N0 ASISTIÓ», «NO VINO», «INASISTENCIA», «CANCELADA», «BLOQUEDO»…
/// Compara palabra por palabra con una distancia de edición (letras cambiadas, sobrantes, faltantes o
/// intercambiadas). Lo que se parece pero está demasiado lejos para estar seguros no se marca: se avisa,
/// para que el profesional lo corrija en el calendario.
/// </summary>
public static class MarcaTitulo
{
    // Palabras y números con su posición en el título original (para quitar la marca sin tocar el resto).
    private static readonly Regex Palabra = new(@"[\p{L}\p{M}0-9]+", RegexOptions.Compiled);

    /// <summary>Lo que va después de «NO» para decir que no asistió (escrito junto, sin espacios).</summary>
    private static readonly string[] TrasNo =
    [
        "ASISTIO", "ASISTE", "ASISTIERON", "VINO", "LLEGO", "CONECTO", "SECONECTO", "ENTRO",
        "SEPRESENTO", "PRESENTO", "ASISTENCIA",
    ];

    /// <summary>Una sola palabra que ya dice que no asistió.</summary>
    private static readonly string[] Inasistencia = ["INASISTENCIA", "INASISTIO", "INASISTE", "AUSENTE", "FALTO", "NOASISTIO", "NOVINO", "NOLLEGO"];
    // «FALTO» debe estar bien escrito: «FALTA ORDEN» no es una inasistencia.

    private static readonly string[] Cancelacion =
    [
        "CANCELADA", "CANCELADO", "CANCELO", "CANCELACION", // no «CANCELA»: se confunde con el nombre Candela
        "REPROGRAMADA", "REPROGRAMADO", "REPROGRAMAR", "REPROGRAMO", "APLAZADA", "APLAZADO", "SUSPENDIDA",
    ];

    private static readonly string[] Bloqueo = ["BLOQUEADO", "BLOQUEADA", "BLOQUEO"];

    private sealed record Token(string Texto, string Normal, int Inicio, int Fin);

    public static AnalisisTitulo Analizar(string? titulo)
    {
        if (string.IsNullOrWhiteSpace(titulo)) return new AnalisisTitulo(MarcaCita.Ninguna, "");

        var tokens = Palabra.Matches(titulo)
            .Select(m => new Token(m.Value, Normal(m.Value), m.Index, m.Index + m.Length))
            .ToList();

        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Normal.Length == 0 || t.Normal.All(char.IsDigit)) continue;

            // «NO» + verbo, permitiendo que el verbo venga partido en hasta tres pedazos («ASIS TIO»).
            if (EsNo(t.Normal) && i + 1 < tokens.Count)
            {
                var (fin, distancia, objetivo) = MejorUnion(tokens, i + 1, TrasNo);
                if (objetivo is not null && distancia <= Tolerancia(objetivo))
                    return Quitar(titulo, MarcaCita.NoAsistio, t.Inicio, tokens[fin].Fin);
                if (ParecidoAAsistio(tokens[i + 1].Normal))
                    return new AnalisisTitulo(MarcaCita.Ninguna, titulo.Trim(),
                        $"«{titulo.Trim()}» parece decir que no asistió, pero «{tokens[i + 1].Texto}» está muy mal escrito: " +
                        "se tomó como asistida. Si faltó, escribe «NO ASISTIO» en el calendario.");
                if (i == 0 && !tokens[i + 1].Normal.All(char.IsDigit))
                    return new AnalisisTitulo(MarcaCita.Ninguna, titulo.Trim(),
                        $"«{titulo.Trim()}» empieza con «{t.Texto}» y no se entiende qué quiere decir: se tomó como asistida. " +
                        "Si faltó, escribe «NO ASISTIO» en el calendario.");
            }

            // Palabra suelta: además debe empezar con la misma letra («ASISTIO» solo no es «NOASISTIO»).
            if (Coincide(t.Normal, Inasistencia) is { } ina && ina.Distancia <= ToleranciaSola(ina.Objetivo) && t.Normal[0] == ina.Objetivo[0])
                return Quitar(titulo, MarcaCita.NoAsistio, t.Inicio, t.Fin);
            if (Coincide(t.Normal, Cancelacion) is { } can && can.Distancia <= ToleranciaSola(can.Objetivo) && t.Normal[0] == can.Objetivo[0])
                return Quitar(titulo, MarcaCita.Cancelada, t.Inicio, t.Fin);
            if (Coincide(t.Normal, Bloqueo) is { } blo && blo.Distancia <= ToleranciaSola(blo.Objetivo) && t.Normal[0] == blo.Objetivo[0])
                return Quitar(titulo, MarcaCita.Bloqueado, t.Inicio, t.Fin);

            // Una sola palabra que empieza como «INASIST…» o «NOASIST…» pero no se reconoció.
            if (t.Normal.Length >= 6 && (t.Normal.StartsWith("INAS") || t.Normal.StartsWith("NOAS")))
                return new AnalisisTitulo(MarcaCita.Ninguna, titulo.Trim(),
                    $"«{titulo.Trim()}»: «{t.Texto}» parece una inasistencia mal escrita: se tomó como asistida. " +
                    "Si faltó, escribe «NO ASISTIO» en el calendario.");
        }

        return new AnalisisTitulo(MarcaCita.Ninguna, titulo.Trim());
    }

    /// <summary>«NO», «N0», «NOO» (no «NI» ni «NA»: podrían ser parte de un nombre o abreviatura).</summary>
    private static bool EsNo(string palabra) => palabra is "NO" or "N0" or "NOO";

    /// <summary>
    /// Palabra suelta (sin «NO» delante), más estricta porque podría ser parte de un nombre:
    /// ninguno hasta 5 letras (FALTO), 1 hasta 7 (AUSENTE), 2 hasta 10 (CANCELADA), 3 desde 11 (INASISTENCIA).
    /// </summary>
    private static int ToleranciaSola(string objetivo) => objetivo.Length switch
    {
        <= 5 => 0,
        <= 7 => 1,
        <= 10 => 2,
        _ => 3,
    };

    /// <summary>Tras «NO»: 1 error en palabras cortas (VINO), 2 desde 6 letras (ASISTIO), 3 desde 10.</summary>
    private static int Tolerancia(string objetivo) => objetivo.Length switch
    {
        <= 5 => 1,
        <= 9 => 2,
        _ => 3,
    };

    /// <summary>Demasiado lejos para marcarla, pero con pinta del verbo «asistir»: se avisa en lugar de callar.</summary>
    private static bool ParecidoAAsistio(string palabra) =>
        palabra.Length >= 3 && !palabra.Any(char.IsDigit)
        && (Distancia(palabra, "ASISTIO") <= 4
            || palabra.Contains("SIS") || palabra.Contains("SIT") || palabra.Contains("STI") || palabra.StartsWith("AS"));

    /// <summary>Une 1, 2 o 3 palabras seguidas desde <paramref name="desde"/> y devuelve la unión más parecida.</summary>
    private static (int Fin, int Distancia, string? Objetivo) MejorUnion(List<Token> tokens, int desde, string[] objetivos)
    {
        (int Fin, int Distancia, string? Objetivo) mejor = (desde, int.MaxValue, null);
        string union = "";
        for (int j = desde; j < Math.Min(tokens.Count, desde + 3); j++)
        {
            if (tokens[j].Normal.Any(char.IsDigit)) break; // el documento o la edad: ahí termina la marca
            union += tokens[j].Normal;
            if (Coincide(union, objetivos) is { } c && c.Distancia < mejor.Distancia)
                mejor = (j, c.Distancia, c.Objetivo);
        }
        return mejor;
    }

    private static (string Objetivo, int Distancia)? Coincide(string palabra, string[] objetivos)
    {
        (string, int)? mejor = null;
        foreach (string o in objetivos)
        {
            if (Math.Abs(o.Length - palabra.Length) > 3) continue;
            int d = Distancia(palabra, o);
            if (mejor is null || d < mejor.Value.Item2) mejor = (o, d);
        }
        return mejor;
    }

    private static AnalisisTitulo Quitar(string titulo, MarcaCita marca, int inicio, int fin)
    {
        // También se van los signos pegados a la marca: «NO ASISTIO - LAURA…», «(CANCELADA)».
        while (fin < titulo.Length && (char.IsWhiteSpace(titulo[fin]) || "-–:;,.)]".Contains(titulo[fin]))) fin++;
        while (inicio > 0 && "([".Contains(titulo[inicio - 1])) inicio--;
        string resto = (titulo[..inicio] + " " + titulo[fin..]).Trim().TrimEnd('-', '–', ',', ';', ':').Trim();
        return new AnalisisTitulo(marca, resto);
    }

    /// <summary>Mayúsculas sin tildes; dentro de una palabra el cero se lee como O y el uno como I («N0», «ASIST1O»).</summary>
    private static string Normal(string palabra)
    {
        string n = TextoUtil.Normalizar(palabra).ToUpperInvariant();
        return n.Any(char.IsLetter) && n.Count(char.IsDigit) <= 2 ? n.Replace('0', 'O').Replace('1', 'I') : n;
    }

    /// <summary>Distancia de Damerau-Levenshtein (intercambio de dos letras vecinas = 1 error).</summary>
    internal static int Distancia(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        for (int j = 1; j <= b.Length; j++)
        {
            int costo = a[i - 1] == b[j - 1] ? 0 : 1;
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + costo);
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
        }
        return d[a.Length, b.Length];
    }
}

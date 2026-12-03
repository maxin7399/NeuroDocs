using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>Tipo (CC, TI, CE, RC, PA, PT, MS, AS) y número de documento, sin puntos.</summary>
public sealed record DocumentoIdentidad(string Tipo, string Numero)
{
    public override string ToString() => $"{Tipo} {Numero}";

    // "C.C. 1.234.567, Ciudad" · "CC 1234569 NOMBRE" · "T.I. No. 1234" · "PPT 123456"
    private static readonly Regex Abreviado = new(
        @"(?<![A-Za-z])(C\.?\s?C|T\.?\s?I|C\.?\s?E|R\.?\s?C|P\.?\s?P\.?\s?T|P\.?\s?T|P\.?\s?A|M\.?\s?S|A\.?\s?S)\.?\s*(?:No\.?|N[º°]|#)?\s*:?\s*(\d[\d.]{3,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "Cédula de ciudadanía 1234567" · "Tarjeta de identidad: 1234"
    private static readonly (Regex Patron, string Tipo)[] PorNombre =
    [
        (new(@"c[eé]dula\s+de\s+ciudadan[ií]a", RegexOptions.IgnoreCase), "CC"),
        (new(@"tarjeta\s+de\s+identidad", RegexOptions.IgnoreCase), "TI"),
        (new(@"c[eé]dula\s+de\s+extranjer[ií]a", RegexOptions.IgnoreCase), "CE"),
        (new(@"registro\s+civil", RegexOptions.IgnoreCase), "RC"),
        (new(@"pasaporte", RegexOptions.IgnoreCase), "PA"),
        (new(@"permiso\s+(?:por\s+)?protecci[oó]n\s+temporal", RegexOptions.IgnoreCase), "PT"),
    ];

    private static readonly Regex NumeroTrasNombre = new(@"[:\s]\s*(?:No\.?|N[º°]|#)?\s*(\d[\d.]{3,})", RegexOptions.Compiled);

    /// <summary>Busca el primer documento en el texto. Falso si no hay tipo y número reconocibles.</summary>
    public static bool TryLeer(string? texto, out DocumentoIdentidad documento) => TryUbicar(texto, out documento, out _, out _);

    /// <summary>Como <see cref="TryLeer"/>, y además dónde está en el texto (para separar lo que va antes y después).</summary>
    public static bool TryUbicar(string? texto, out DocumentoIdentidad documento, out int inicio, out int fin)
    {
        documento = null!;
        inicio = fin = -1;
        if (string.IsNullOrWhiteSpace(texto)) return false;

        var m = Abreviado.Match(texto);
        if (m.Success)
        {
            string tipo = Regex.Replace(m.Groups[1].Value, @"[.\s]", "").ToUpperInvariant();
            documento = new DocumentoIdentidad(tipo == "PPT" ? "PT" : tipo, SoloDigitos(m.Groups[2].Value));
            (inicio, fin) = (m.Index, m.Index + m.Length);
            return true;
        }

        foreach (var (patron, tipo) in PorNombre)
        {
            var nombre = patron.Match(texto);
            if (!nombre.Success) continue;
            var numero = NumeroTrasNombre.Match(texto, nombre.Index + nombre.Length);
            if (!numero.Success) continue;
            documento = new DocumentoIdentidad(tipo, SoloDigitos(numero.Groups[1].Value));
            (inicio, fin) = (nombre.Index, numero.Index + numero.Length);
            return true;
        }
        return false;
    }

    public static string SoloDigitos(string texto) => Regex.Replace(texto, @"\D", "");
}

using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>
/// La línea del paciente en el título de una cita del calendario, ya sin la marca («NO ASISTIO»…):
/// con comas, guiones o solo espacios («PEDRO PABLO RUIZ SOTO 65A CC 3333333 TEL: 3000000004»),
/// «CC:123», «CC123», «TI» para menores, uno o varios teléfonos o ninguno.
/// Lo que identifica al paciente es el documento; nombre, edad y teléfonos son lo que haya.
/// </summary>
public static class TituloCita
{
    private static readonly Regex Prefijo = new(@"^\s*(?:PACIENTE\s*:?\s*)?(?:R\s*-\s*)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Edad = new(@"(?<![\p{L}\d])(\d{1,3})\s*(?:A|AÑOS?|ANOS?)\.?(?![\p{L}\d])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Telefono = new(@"(?<![\p{L}])(?:TEL[ÉE]?F?O?N?O?S?|CEL(?:ULAR)?)\.?\s*:?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Numero = new(@"(?<!\d)3\d{2}[\s-]?\d{3}[\s-]?\d{4}(?!\d)|(?<!\d)\d{7,10}(?!\d)", RegexOptions.Compiled);

    public static bool TryLeer(string? titulo, out LineaPaciente linea)
    {
        linea = null!;
        if (string.IsNullOrWhiteSpace(titulo)) return false;
        string texto = Prefijo.Replace(titulo.Trim(), "");

        if (!DocumentoIdentidad.TryUbicar(texto, out var documento, out int docInicio, out int docFin)) return false;

        var edad = Edad.Match(texto);
        var tel = Telefono.Match(texto);

        // El nombre: lo que va antes de la edad, el documento o «TEL», lo que aparezca primero.
        int corte = new[] { edad.Success ? edad.Index : int.MaxValue, docInicio, tel.Success ? tel.Index : int.MaxValue }.Min();
        string nombre = corte == int.MaxValue ? "" : texto[..Math.Min(corte, texto.Length)];
        nombre = Regex.Replace(nombre, @"[,;:\-–]+", " ");
        nombre = Regex.Replace(nombre, @"\s+", " ").Trim();
        if (nombre.Length == 0 || !nombre.Any(char.IsLetter)) return false;

        // Teléfonos: los números largos que no son el documento, después del documento o de «TEL».
        int desde = Math.Max(docFin, tel.Success ? tel.Index : 0);
        var telefonos = Numero.Matches(texto[Math.Min(desde, texto.Length)..])
            .Select(m => Regex.Replace(m.Value, @"\D", ""))
            .Where(n => n != documento.Numero)
            .Distinct()
            .ToList();

        linea = new LineaPaciente(
            LineaPaciente.NombrePropio(nombre),
            edad.Success ? $"{edad.Groups[1].Value} años" : null,
            documento,
            telefonos.Count == 0 ? null : string.Join(" / ", telefonos));
        return true;
    }

    /// <summary>¿Parece un paciente aunque no traiga documento? (edad, teléfono o «PACIENTE»/«R-» al inicio).</summary>
    public static bool PareceDePaciente(string? titulo)
    {
        if (string.IsNullOrWhiteSpace(titulo)) return false;
        string t = titulo.Trim();
        return Edad.IsMatch(t) || Numero.IsMatch(t) || Telefono.IsMatch(t)
               || Regex.IsMatch(t, @"^\s*(PACIENTE\b|R\s*-)", RegexOptions.IgnoreCase);
    }
}

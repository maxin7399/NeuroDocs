using System.Globalization;
using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>
/// La línea del paciente que usan los neuropsicólogos que asignan, en el correo y en el título de las citas
/// del calendario: <c>PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000</c>.
/// Separada del correo porque la importación del .ics (fase 2) la reutiliza.
/// </summary>
public sealed record LineaPaciente(string Nombre, string? Edad, DocumentoIdentidad Documento, string? Telefonos)
{
    // Nombre, edad ("48A", "48 AÑOS"), documento y teléfonos, separados por comas o guiones.
    private static readonly Regex Separadores = new(@"\s*[,;]\s*|\s+[-–]\s+", RegexOptions.Compiled);
    private static readonly Regex EdadRegex = new(@"^(\d{1,3})\s*(?:A|AÑOS?|ANOS?)\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TelefonoRegex = new(@"^(?:TEL[ÉE]?F?O?N?O?S?|CEL(?:ULAR)?)\.?\s*:?\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // "PACIENTE" y el "R-" que a veces traen los correos de asignación (no significa nada: se copia tal cual al calendario).
    private static readonly Regex Prefijo = new(@"^\s*(?:PACIENTE\s*:?\s*)?(?:R\s*-\s*)?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool TryLeer(string? texto, out LineaPaciente linea)
    {
        linea = null!;
        if (string.IsNullOrWhiteSpace(texto)) return false;

        var partes = Separadores.Split(Prefijo.Replace(texto.Trim(), "")).Where(p => p.Length > 0).ToList();
        if (partes.Count < 2) return false;

        string? edad = null, telefonos = null;
        DocumentoIdentidad? documento = null;
        var nombre = new List<string>();

        foreach (string parte in partes)
        {
            if (documento is null && DocumentoIdentidad.TryLeer(parte, out var doc) && parte.Length <= 25)
                documento = doc;
            else if (edad is null && EdadRegex.Match(parte) is { Success: true } e)
                edad = $"{e.Groups[1].Value} años";
            else if (TelefonoRegex.Match(parte) is { Success: true } t)
                telefonos = UnirTelefonos(telefonos, t.Groups[1].Value);
            else if (documento is null && edad is null)
                nombre.Add(parte); // lo que va antes de la edad y el documento es el nombre
        }

        if (documento is null || nombre.Count == 0) return false;

        linea = new LineaPaciente(NombrePropio(string.Join(" ", nombre)), edad, documento, telefonos);
        return true;
    }

    /// <summary>"3000000000 / 3100000000": uno o varios números, con lo que los separe.</summary>
    private static string? UnirTelefonos(string? previos, string nuevos)
    {
        if (!nuevos.Any(char.IsDigit)) return previos; // "TEL:" vacío (a veces el correo llega sin teléfono)
        var numeros = Regex.Matches(nuevos, @"\d[\d\s]{5,}\d").Select(m => Regex.Replace(m.Value, @"\s", ""));
        string texto = string.Join(" / ", numeros);
        if (texto.Length == 0) texto = nuevos.Trim();
        return previos is null ? texto : $"{previos} / {texto}";
    }

    private static readonly CultureInfo Espanol = new("es-CO");
    private static readonly HashSet<string> Minusculas = ["de", "del", "la", "las", "los", "y"];

    /// <summary>"LAURA MARCELA DE LA HOZ" → "Laura Marcela de la Hoz".</summary>
    public static string NombrePropio(string nombre)
    {
        var palabras = Regex.Split(nombre.Trim().ToLower(Espanol), @"\s+");
        return string.Join(" ", palabras.Select((p, i) =>
            i > 0 && Minusculas.Contains(p) ? p : Espanol.TextInfo.ToTitleCase(p)));
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace NeuroDocs.Services;

/// <summary>Lo que trae el correo con el que los neuropsicólogos asignan un paciente.</summary>
public sealed record CorreoAsignacion(
    LineaPaciente Paciente,
    string? Modalidad,          // PRESENCIAL / VIRTUAL
    DateOnly? FechaPrimeraCita,
    string? FranjaHoraria,      // "Lunes 9:00–10:00"
    int? SesionesMensuales)
{
    /// <summary>
    /// Lo que el correo no trajo (o no se pudo leer), para avisar al registrar: a veces llega incompleto
    /// y el dato hay que buscarlo en la historia clínica o pedirlo.
    /// </summary>
    public IReadOnlyList<string> Faltantes =>
        new (string Nombre, bool Falta)[]
        {
            ("edad", Paciente.Edad is null),
            ("teléfono", Paciente.Telefonos is null),
            ("modalidad", Modalidad is null),
            ("fecha de la primera cita", FechaPrimeraCita is null),
            ("hora", FranjaHoraria is null),
            ("sesiones del ordenamiento", SesionesMensuales is null),
        }.Where(d => d.Falta).Select(d => d.Nombre).ToList();
}

/// <summary>
/// Lee el texto pegado del correo de asignación:
/// <code>
/// MODALIDAD: VIRTUAL
/// FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
/// HORA: 9:00 aM A 10:00 AM (2 sesiones de 30 minutos cada una)
/// TERAPEUTA: ...
/// ORDENAMIENTO: 10 sesiones mensuales. Se toma 1 sesión del mes para el plan, hacer 9 restantes
/// LUGAR: ...
/// PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
/// </code>
/// </summary>
public static class LectorCorreoAsignacion
{
    private static readonly Regex Modalidad = Etiqueta(@"MODALIDAD");
    private static readonly Regex FechaCita = Etiqueta(@"FECHA\s+(?:DE\s+(?:LA\s+)?)?PRIMERA\s+CITA");
    private static readonly Regex Hora = Etiqueta(@"HORA(?:RIO)?");
    private static readonly Regex Ordenamiento = Etiqueta(@"ORDENAMIENTO");

    private static readonly Regex HoraRegex = new(
        @"(\d{1,2})(?::(\d{2}))?\s*([AaPp])\.?\s*[Mm]\.?", RegexOptions.Compiled);
    private static readonly Regex FechaTextoRegex = new(
        @"(\d{1,2})\s+(?:DE\s+)?([A-ZÁÉÍÓÚa-záéíóú]+)\s+(?:DE(?:L)?\s+)?(\d{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FechaNumericaRegex = new(
        @"(\d{1,2})[/-](\d{1,2})[/-](\d{4})", RegexOptions.Compiled);

    private static readonly string[] Meses =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio",
         "agosto", "septiembre", "octubre", "noviembre", "diciembre"];
    private static readonly string[] Dias = ["Domingo", "Lunes", "Martes", "Miércoles", "Jueves", "Viernes", "Sábado"];

    private static Regex Etiqueta(string nombre) =>
        new(@"^\s*" + nombre + @"\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary>Falso (con el motivo) si no encuentra la línea del paciente, que es lo único imprescindible.</summary>
    public static bool TryLeer(string? texto, out CorreoAsignacion correo, out string error)
    {
        correo = null!;
        error = "";
        if (string.IsNullOrWhiteSpace(texto))
        {
            error = "El texto del correo está vacío.";
            return false;
        }

        var lineas = texto.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        LineaPaciente? paciente = null;
        foreach (string linea in lineas.Where(l => l.StartsWith("PACIENTE", StringComparison.OrdinalIgnoreCase)))
        {
            if (LineaPaciente.TryLeer(linea, out var p)) { paciente = p; break; }
        }
        // Algunos correos no ponen "PACIENTE": se prueba cualquier línea con nombre, documento y teléfono.
        paciente ??= lineas.Select(l => LineaPaciente.TryLeer(l, out var p) ? p : null).FirstOrDefault(p => p is not null);

        if (paciente is null)
        {
            error = "No se encontró la línea del paciente (por ejemplo «PACIENTE NOMBRE,48A,CC 123,TEL:300…»).";
            return false;
        }

        DateOnly? fecha = LeerFecha(Valor(FechaCita, texto));
        correo = new CorreoAsignacion(
            paciente,
            LeerModalidad(Valor(Modalidad, texto)),
            fecha,
            LeerFranja(Valor(Hora, texto), fecha),
            Valor(Ordenamiento, texto) is { } orden && Regex.Match(orden, @"(\d+)\s*sesion", RegexOptions.IgnoreCase) is { Success: true } s
                ? int.Parse(s.Groups[1].Value) : null);
        return true;
    }

    private static string? Valor(Regex etiqueta, string texto) =>
        etiqueta.Match(texto) is { Success: true } m ? m.Groups[1].Value.Trim() : null;

    private static string? LeerModalidad(string? valor)
    {
        if (valor is null) return null;
        string v = TextoUtil.Normalizar(valor);
        return v.Contains("virtual") ? "VIRTUAL" : v.Contains("presencial") ? "PRESENCIAL" : null;
    }

    internal static DateOnly? LeerFecha(string? valor)
    {
        if (valor is null) return null;

        if (FechaNumericaRegex.Match(valor) is { Success: true } n
            && DateOnly.TryParseExact($"{n.Groups[3].Value}-{int.Parse(n.Groups[2].Value):00}-{int.Parse(n.Groups[1].Value):00}",
                                      "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var numerica))
            return numerica;

        if (FechaTextoRegex.Match(valor) is { Success: true } t)
        {
            int mes = Array.IndexOf(Meses, TextoUtil.Normalizar(t.Groups[2].Value).Replace("setiembre", "septiembre")) + 1;
            if (mes > 0 && DateOnly.TryParseExact($"{t.Groups[3].Value}-{mes:00}-{int.Parse(t.Groups[1].Value):00}",
                                                  "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha))
                return fecha;
        }
        return null;
    }

    /// <summary>"9:00 aM A 10:00 AM (…)" + lunes → "Lunes 9:00–10:00". Sin horas reconocibles, el texto tal cual.</summary>
    internal static string? LeerFranja(string? valor, DateOnly? fecha)
    {
        if (valor is null) return null;
        string dia = fecha is { } f ? Dias[(int)f.DayOfWeek] + " " : "";

        var horas = HoraRegex.Matches(valor).Take(2).Select(m =>
        {
            int h = int.Parse(m.Groups[1].Value) % 12;
            if (m.Groups[3].Value is "p" or "P") h += 12;
            return $"{h}:{(m.Groups[2].Success ? m.Groups[2].Value : "00")}";
        }).ToList();

        if (horas.Count == 2) return $"{dia}{horas[0]}–{horas[1]}";
        string sinParentesis = Regex.Replace(valor, @"\s*\(.*\)\s*", "").Trim();
        return $"{dia}{sinParentesis}".Trim();
    }
}

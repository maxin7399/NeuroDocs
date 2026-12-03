using System.Globalization;
using System.Text;

namespace NeuroDocs.Services;

/// <summary>Un evento del calendario ya desplegado: una fila por cada vez que ocurre.</summary>
/// <param name="Ocurrencia">Inicio original de la repetición («2026-09-02T10:00»); vacío si el evento no se repite.</param>
public sealed record EventoCalendario(string Uid, string Ocurrencia, DateTime Inicio, DateTime Fin, string Titulo);

/// <param name="Nombre">El nombre del calendario (X-WR-CALNAME), si lo trae.</param>
/// <param name="DiaCompleto">Eventos de día completo, que no son citas.</param>
/// <param name="Avisos">Lo que no se pudo entender del todo (reglas de repetición raras, fechas inválidas).</param>
public sealed record CalendarioIcs(string? Nombre, IReadOnlyList<EventoCalendario> Eventos, int DiaCompleto, IReadOnlyList<string> Avisos);

/// <summary>
/// Lee un archivo .ics (RFC 5545) como lo exporta Google Calendar. Horas en hora de Colombia (UTC−5, sin horario
/// de verano): las UTC («Z») se convierten, las de otra zona (TZID) también y las «flotantes» se toman tal cual.
/// Despliega las repeticiones semanales y diarias (COUNT, UNTIL, INTERVAL, BYDAY), quita las EXDATE y aplica
/// las excepciones (RECURRENCE-ID): una repetición movida o cancelada.
/// </summary>
public static class LectorIcs
{
    private static readonly TimeSpan Colombia = TimeSpan.FromHours(-5);
    private const int MaximoRepeticiones = 400; // una regla sin fin no se despliega para siempre

    private sealed record Propiedad(string Nombre, Dictionary<string, string> Parametros, string Valor);

    public static CalendarioIcs Leer(string contenido)
    {
        var avisos = new List<string>();
        string? nombre = null;
        var eventos = new List<List<Propiedad>>();
        List<Propiedad>? actual = null;
        int anidado = 0; // VALARM y otros dentro de VEVENT

        foreach (string linea in Desplegar(contenido))
        {
            if (linea.Length == 0) continue;
            var p = Analizar(linea);
            if (p is null) continue;

            if (p.Nombre == "BEGIN")
            {
                if (p.Valor.Equals("VEVENT", StringComparison.OrdinalIgnoreCase) && actual is null) actual = [];
                else if (actual is not null) anidado++;
                continue;
            }
            if (p.Nombre == "END")
            {
                if (actual is not null && anidado > 0) anidado--;
                else if (actual is not null && p.Valor.Equals("VEVENT", StringComparison.OrdinalIgnoreCase))
                {
                    eventos.Add(actual);
                    actual = null;
                }
                continue;
            }
            if (actual is not null && anidado == 0) actual.Add(p);
            else if (actual is null && p.Nombre == "X-WR-CALNAME") nombre = Desescapar(p.Valor).Trim();
        }

        int diaCompleto = 0;
        var principales = new List<(string Uid, DateTime Inicio, TimeSpan Duracion, string Titulo, List<Propiedad> Props)>();
        var excepciones = new List<(string Uid, DateTime Original, DateTime Inicio, TimeSpan Duracion, string Titulo, bool Cancelada)>();

        foreach (var props in eventos)
        {
            string uid = Valor(props, "UID") ?? Guid.NewGuid().ToString("N");
            string titulo = Desescapar(Valor(props, "SUMMARY") ?? "").Trim();
            var dtstart = props.FirstOrDefault(x => x.Nombre == "DTSTART");
            if (dtstart is null) continue;
            if (EsFecha(dtstart)) { diaCompleto++; continue; }

            if (!TryFecha(dtstart, out var inicio))
            {
                avisos.Add($"Fecha no válida en «{titulo}»: {dtstart.Valor}");
                continue;
            }
            var dtend = props.FirstOrDefault(x => x.Nombre == "DTEND");
            TimeSpan duracion = dtend is not null && TryFecha(dtend, out var fin) ? fin - inicio
                : Valor(props, "DURATION") is { } dur ? DuracionIcs(dur) : TimeSpan.FromHours(1);
            bool cancelada = string.Equals(Valor(props, "STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase);

            var rid = props.FirstOrDefault(x => x.Nombre == "RECURRENCE-ID");
            if (rid is not null && TryFecha(rid, out var original))
                excepciones.Add((uid, original, inicio, duracion, titulo, cancelada));
            else if (!cancelada)
                principales.Add((uid, inicio, duracion, titulo, props));
        }

        var resultado = new List<EventoCalendario>();
        foreach (var e in principales)
        {
            var rrule = Valor(e.Props, "RRULE");
            if (rrule is null)
            {
                resultado.Add(new EventoCalendario(e.Uid, "", e.Inicio, e.Inicio + e.Duracion, e.Titulo));
                continue;
            }

            var excluidas = e.Props.Where(x => x.Nombre == "EXDATE")
                .SelectMany(x => x.Valor.Split(',').Select(v => x with { Valor = v.Trim() }))
                .Select(x => TryFecha(x, out var f) ? f : (DateTime?)null)
                .OfType<DateTime>()
                .ToHashSet();

            foreach (var inicio in Repeticiones(e.Inicio, rrule, e.Titulo, avisos))
            {
                if (excluidas.Contains(inicio)) continue;
                var ex = excepciones.FirstOrDefault(x => x.Uid == e.Uid && x.Original == inicio);
                string ocurrencia = Ocurrencia(inicio);
                if (ex.Uid is null)
                    resultado.Add(new EventoCalendario(e.Uid, ocurrencia, inicio, inicio + e.Duracion, e.Titulo));
                else if (!ex.Cancelada)
                    resultado.Add(new EventoCalendario(e.Uid, ocurrencia, ex.Inicio, ex.Inicio + ex.Duracion, ex.Titulo));
            }
        }

        // Una excepción sin su evento principal (exportación parcial): se toma como evento suelto.
        foreach (var ex in excepciones.Where(x => !x.Cancelada && principales.All(p => p.Uid != x.Uid)))
            resultado.Add(new EventoCalendario(ex.Uid, Ocurrencia(ex.Original), ex.Inicio, ex.Inicio + ex.Duracion, ex.Titulo));

        resultado.Sort((a, b) => a.Inicio.CompareTo(b.Inicio));
        return new CalendarioIcs(nombre, resultado, diaCompleto, avisos);
    }

    public static string Ocurrencia(DateTime inicio) => inicio.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);

    // ───────────── Repeticiones ─────────────

    private static readonly Dictionary<string, DayOfWeek> Dias = new()
    {
        ["MO"] = DayOfWeek.Monday, ["TU"] = DayOfWeek.Tuesday, ["WE"] = DayOfWeek.Wednesday, ["TH"] = DayOfWeek.Thursday,
        ["FR"] = DayOfWeek.Friday, ["SA"] = DayOfWeek.Saturday, ["SU"] = DayOfWeek.Sunday,
    };

    private static IEnumerable<DateTime> Repeticiones(DateTime inicio, string rrule, string titulo, List<string> avisos)
    {
        var partes = rrule.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0].ToUpperInvariant(), p => p[1].ToUpperInvariant());

        string frecuencia = partes.GetValueOrDefault("FREQ", "");
        int intervalo = int.TryParse(partes.GetValueOrDefault("INTERVAL"), out int i) && i > 0 ? i : 1;
        int? cuenta = int.TryParse(partes.GetValueOrDefault("COUNT"), out int c) ? c : null;
        DateTime? hasta = partes.TryGetValue("UNTIL", out var u) && TryFecha(new Propiedad("UNTIL", [], u), out var h) ? h : null;
        if (hasta is { } fechaHasta && u!.Length == 8) hasta = fechaHasta.AddDays(1).AddTicks(-1); // UNTIL de solo fecha: incluye ese día

        if (frecuencia is not ("WEEKLY" or "DAILY"))
        {
            avisos.Add($"«{titulo}» se repite con una regla que la app no despliega ({rrule}): solo se tomó la primera vez.");
            yield return inicio;
            yield break;
        }

        var dias = partes.TryGetValue("BYDAY", out var bd)
            ? bd.Split(',').Select(d => d.Length >= 2 && Dias.TryGetValue(d[^2..], out var dia) ? dia : (DayOfWeek?)null).OfType<DayOfWeek>().ToList()
            : [inicio.DayOfWeek];

        int emitidas = 0;
        if (frecuencia == "DAILY")
        {
            for (var f = inicio; emitidas < MaximoRepeticiones; f = f.AddDays(intervalo))
            {
                if (hasta is not null && f > hasta) yield break;
                if (cuenta is not null && emitidas >= cuenta) yield break;
                emitidas++;
                yield return f;
            }
            yield break;
        }

        // Semanal: cada semana (desde el lunes de la semana de inicio), los días pedidos, a la hora del inicio.
        var lunes = inicio.Date.AddDays(-(((int)inicio.DayOfWeek + 6) % 7));
        for (int semana = 0; emitidas < MaximoRepeticiones; semana += intervalo)
        {
            foreach (var dia in dias.OrderBy(d => ((int)d + 6) % 7))
            {
                var f = lunes.AddDays(semana * 7 + ((int)dia + 6) % 7) + inicio.TimeOfDay;
                if (f < inicio) continue;
                if (hasta is not null && f > hasta) yield break;
                if (cuenta is not null && emitidas >= cuenta) yield break;
                emitidas++;
                yield return f;
            }
            if (cuenta is null && hasta is null && semana > 104) yield break; // sin fin: hasta dos años
        }
    }

    // ───────────── Formato .ics ─────────────

    /// <summary>Las líneas largas vienen partidas: la continuación empieza con un espacio o tabulación.</summary>
    private static IEnumerable<string> Desplegar(string contenido)
    {
        var sb = new StringBuilder();
        foreach (string cruda in contenido.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (cruda.Length > 0 && (cruda[0] == ' ' || cruda[0] == '\t'))
            {
                sb.Append(cruda, 1, cruda.Length - 1);
                continue;
            }
            if (sb.Length > 0) yield return sb.ToString();
            sb.Clear().Append(cruda);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>«DTSTART;TZID=America/Bogota:20261201T070000» → nombre, parámetros y valor.</summary>
    private static Propiedad? Analizar(string linea)
    {
        int dosPuntos = -1;
        bool comillas = false;
        for (int i = 0; i < linea.Length; i++)
        {
            if (linea[i] == '"') comillas = !comillas;
            else if (linea[i] == ':' && !comillas) { dosPuntos = i; break; }
        }
        if (dosPuntos < 0) return null;

        var cabeza = linea[..dosPuntos].Split(';');
        var parametros = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in cabeza.Skip(1))
        {
            int igual = p.IndexOf('=');
            if (igual > 0) parametros[p[..igual]] = p[(igual + 1)..].Trim('"');
        }
        return new Propiedad(cabeza[0].ToUpperInvariant(), parametros, linea[(dosPuntos + 1)..]);
    }

    private static string? Valor(List<Propiedad> props, string nombre) => props.FirstOrDefault(p => p.Nombre == nombre)?.Valor;

    private static string Desescapar(string valor) => valor
        .Replace(@"\n", " ").Replace(@"\N", " ").Replace(@"\,", ",").Replace(@"\;", ";").Replace(@"\\", @"\");

    private static bool EsFecha(Propiedad p) =>
        (p.Parametros.TryGetValue("VALUE", out var v) && v.Equals("DATE", StringComparison.OrdinalIgnoreCase)) || p.Valor.Trim().Length == 8;

    /// <summary>Fecha y hora en hora de Colombia.</summary>
    private static bool TryFecha(Propiedad p, out DateTime fecha)
    {
        string v = p.Valor.Trim();
        if (v.Length == 8 && DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out fecha))
            return true;

        bool utc = v.EndsWith('Z');
        if (!DateTime.TryParseExact(v.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out fecha))
            return false;

        if (utc)
        {
            fecha = fecha + Colombia;
            return true;
        }
        if (p.Parametros.TryGetValue("TZID", out var zona) && !EsColombia(zona))
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(zona);
                fecha = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(fecha, DateTimeKind.Unspecified), tz) + Colombia;
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
            {
                // Zona desconocida: se toma la hora tal cual (casi siempre es la del propio profesional).
            }
        }
        fecha = DateTime.SpecifyKind(fecha, DateTimeKind.Unspecified);
        return true;
    }

    private static bool EsColombia(string zona) =>
        zona is "America/Bogota" or "SA Pacific Standard Time" || zona.Contains("Bogota", StringComparison.OrdinalIgnoreCase);

    /// <summary>«PT1H», «PT30M», «PT1H30M», «P1D».</summary>
    private static TimeSpan DuracionIcs(string valor)
    {
        var m = System.Text.RegularExpressions.Regex.Match(valor, @"P(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?)?");
        if (!m.Success) return TimeSpan.FromHours(1);
        int N(int g) => m.Groups[g].Success ? int.Parse(m.Groups[g].Value) : 0;
        return new TimeSpan(N(1), N(2), N(3), 0);
    }
}

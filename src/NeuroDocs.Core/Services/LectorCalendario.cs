using System.IO.Compression;
using System.Text;

namespace NeuroDocs.Services;

/// <summary>Una cita leída del calendario: el paciente (por documento), cuándo y qué marca traía el título.</summary>
public sealed record CitaCalendario(
    string Uid, string Ocurrencia, DateTime Inicio, DateTime Fin, string Titulo, LineaPaciente Paciente, MarcaCita Marca)
{
    public int Minutos => (int)Math.Round((Fin - Inicio).TotalMinutes);
}

/// <summary>Un evento que parece de un paciente pero no se pudo asociar (no trae documento).</summary>
public sealed record EventoNoReconocido(DateTime Inicio, string Titulo, string Motivo);

/// <param name="Calendario">Nombre del calendario elegido dentro del zip.</param>
/// <param name="Descartados">Eventos que no son citas: bloqueos, personales, de día completo.</param>
/// <param name="Avisos">Títulos con marcas dudosas y reglas de repetición que no se entendieron.</param>
public sealed record ResultadoCalendario(
    string? Calendario, IReadOnlyList<CitaCalendario> Citas, IReadOnlyList<EventoNoReconocido> NoReconocidos,
    int Descartados, IReadOnlyList<string> Avisos)
{
    public DateTime? Desde => Citas.Count == 0 ? null : Citas.Min(c => c.Inicio);
    public DateTime? Hasta => Citas.Count == 0 ? null : Citas.Max(c => c.Fin);
}

/// <summary>
/// Lee la exportación de Google Calendar (el zip con un .ics por calendario, o un .ics suelto) y la convierte en
/// citas: una cita es un evento con tipo y número de documento en el título. El calendario de trabajo es el que se
/// llame como <paramref name="calendarioTrabajo"/> o, si no se indica, el que tenga más eventos con documento
/// (así Cumpleaños y Familia quedan fuera solos).
/// </summary>
public static class LectorCalendario
{
    public static ResultadoCalendario Leer(string ruta, string? calendarioTrabajo = null)
    {
        if (ruta.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(ruta);
            var calendarios = zip.Entries
                .Where(e => e.Name.EndsWith(".ics", StringComparison.OrdinalIgnoreCase))
                .Select(e => (Archivo: e.Name, Ics: LeerEntrada(e)))
                .ToList();
            if (calendarios.Count == 0)
                return new ResultadoCalendario(null, [], [], 0, ["El zip no trae ningún calendario (.ics)."]);
            return Elegir(calendarios, calendarioTrabajo);
        }

        var ics = LectorIcs.Leer(File.ReadAllText(ruta, Encoding.UTF8));
        return Convertir(ics, ics.Nombre ?? Path.GetFileNameWithoutExtension(ruta));
    }

    /// <summary>Desde el texto de un .ics (pruebas y MCP).</summary>
    public static ResultadoCalendario LeerTexto(string contenido)
    {
        var ics = LectorIcs.Leer(contenido);
        return Convertir(ics, ics.Nombre);
    }

    private static CalendarioIcs LeerEntrada(ZipArchiveEntry entrada)
    {
        using var lector = new StreamReader(entrada.Open(), Encoding.UTF8);
        return LectorIcs.Leer(lector.ReadToEnd());
    }

    private static ResultadoCalendario Elegir(List<(string Archivo, CalendarioIcs Ics)> calendarios, string? calendarioTrabajo)
    {
        // Google nombra cada archivo «<calendario>_<correo o id>.ics».
        static string NombreDe((string Archivo, CalendarioIcs Ics) c) =>
            c.Ics.Nombre ?? (c.Archivo.LastIndexOf('_') is > 0 and var i ? c.Archivo[..i] : Path.GetFileNameWithoutExtension(c.Archivo));

        if (!string.IsNullOrWhiteSpace(calendarioTrabajo))
        {
            var porNombre = calendarios.FirstOrDefault(c => TextoUtil.Normalizar(NombreDe(c)) == TextoUtil.Normalizar(calendarioTrabajo));
            if (porNombre.Ics is not null) return Convertir(porNombre.Ics, NombreDe(porNombre));
        }

        var convertidos = calendarios.Select(c => Convertir(c.Ics, NombreDe(c))).ToList();
        return convertidos.MaxBy(r => r.Citas.Count)!;
    }

    private static ResultadoCalendario Convertir(CalendarioIcs ics, string? nombre)
    {
        var citas = new List<CitaCalendario>();
        var noReconocidos = new List<EventoNoReconocido>();
        var avisos = new List<string>(ics.Avisos);
        int descartados = ics.DiaCompleto;

        foreach (var e in ics.Eventos)
        {
            var analisis = MarcaTitulo.Analizar(e.Titulo);
            if (TituloCita.TryLeer(analisis.Resto, out var paciente))
            {
                if (analisis.Aviso is not null) avisos.Add($"{e.Inicio:dd/MM/yyyy HH:mm}: {analisis.Aviso}");
                citas.Add(new CitaCalendario(e.Uid, e.Ocurrencia, e.Inicio, e.Fin, e.Titulo, paciente,
                    analisis.Marca == MarcaCita.Bloqueado ? MarcaCita.Ninguna : analisis.Marca));
            }
            else if (analisis.Marca != MarcaCita.Bloqueado && TituloCita.PareceDePaciente(analisis.Resto))
            {
                noReconocidos.Add(new EventoNoReconocido(e.Inicio, e.Titulo,
                    "Parece una cita, pero el título no trae el tipo y número de documento (CC o TI)."));
            }
            else
            {
                descartados++; // «BLOQUEADO», reuniones, eventos personales
            }
        }

        return new ResultadoCalendario(nombre, citas, noReconocidos, descartados, avisos);
    }
}

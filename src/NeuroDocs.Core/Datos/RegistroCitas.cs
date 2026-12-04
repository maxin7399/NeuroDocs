using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

public enum EstadoCita { Normal, NoAsistio, Cancelada }

public enum EstadoEvolucion { Pendiente, Subida, NoAplica }

/// <param name="Estado">Lo que dice el calendario (normal, «no asistió», cancelada). No es la asistencia.</param>
/// <param name="Asistencia">La asistencia marcada en la app o traída del Excel; nula si nadie la marcó.</param>
/// <param name="AsistenciaRevisar">JSON de <see cref="RevisionAsistencia"/>: fuentes que no coinciden, por decidir.</param>
public sealed record Cita(
    long Id, long PacienteId, long? CicloId, string Inicio, string Fin, long Minutos, string Estado, string Evolucion,
    string? EvolucionSubidaEn, string? Uid, string Ocurrencia, string? Titulo, long Eliminada, string CamposEditados,
    string? Asistencia = null, string? AsistenciaOrigen = null, string? AsistenciaRevisar = null)
{
    public DateTime FechaInicio => DateTime.ParseExact(Inicio, RegistroCitas.FormatoHora, CultureInfo.InvariantCulture);
    public DateTime FechaFin => DateTime.ParseExact(Fin, RegistroCitas.FormatoHora, CultureInfo.InvariantCulture);
    /// <summary>Ocupa su espacio en la agenda: no está cancelada (según lo marcado o, si no hay marca, el calendario).</summary>
    public bool OcupaEspacio => (Asistencia ?? Estado) != "CANCELADA";
    /// <summary>Lo que dice el calendario.</summary>
    public EstadoCita EstadoCita => RegistroCitas.Estado(Estado);
    /// <summary>Asistencia marcada (app o Excel); nula si nadie la marcó.</summary>
    public EstadoCita? Marcada => Asistencia is null ? null : RegistroCitas.EstadoAsistencia(Asistencia);
    public OrigenAsistencia? Origen => RegistroCitas.Origen(AsistenciaOrigen);
    public RevisionAsistencia? Revision => RevisionAsistencia.Leer(AsistenciaRevisar);

    /// <summary>Para el cálculo del mes.</summary>
    public CitaSeguimiento ParaSeguimiento() =>
        new(FechaInicio, (int)Minutos, EstadoCita, Id, Marcada, Origen, AsistenciaRevisar is not null);
}

/// <summary>Una cita de la agenda de un día, con el nombre del paciente.</summary>
public sealed record CitaDelDia(Cita Cita, string Paciente);

/// <summary>Una opción para decidir la asistencia: quién la dice y qué dice.</summary>
public sealed record OpcionAsistencia(string Fuente, EstadoCita Valor)
{
    public string Texto => $"{Fuente}: {RegistroCitas.Texto(Valor)}";
}

/// <summary>Dos fuentes que no coinciden sobre una cita (Excel, calendario, app). Se guarda en JSON en la cita.</summary>
public sealed record RevisionAsistencia(string Motivo, IReadOnlyList<OpcionAsistencia> Opciones)
{
    public const string Excel = "Excel", Calendario = "Calendario", App = "Marcado en la app";

    public string Json() => JsonSerializer.Serialize(this);

    public static RevisionAsistencia? Leer(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<RevisionAsistencia>(json); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Una asistencia por revisar, con su paciente (para la ventana de revisión).</summary>
public sealed record AsistenciaPorRevisar(Cita Cita, string Paciente, string Documento, RevisionAsistencia Revision);

/// <summary>Lo que hizo (o haría, en la vista previa) una importación del calendario.</summary>
public sealed record ResumenImportacion(
    bool PrimeraImportacion,
    int Nuevas, int Actualizadas, int Eliminadas, int Restauradas, int SinCambios,
    IReadOnlyList<string> PacientesNuevos,
    IReadOnlyList<(long PacienteId, string Paciente, IReadOnlyList<Diferencia> Diferencias)> Diferencias,
    IReadOnlyList<EventoNoReconocido> NoReconocidos,
    IReadOnlyList<string> Avisos,
    DateTime? Desde, DateTime? Hasta)
{
    public string Texto()
    {
        var partes = new List<string>
        {
            $"{Nuevas} cita(s) nueva(s)", $"{Actualizadas} actualizada(s)", $"{Eliminadas} borrada(s) del calendario",
        };
        if (Restauradas > 0) partes.Add($"{Restauradas} que volvieron al calendario");
        if (PacientesNuevos.Count > 0) partes.Add($"{PacientesNuevos.Count} paciente(s) nuevo(s)");
        if (NoReconocidos.Count > 0) partes.Add($"{NoReconocidos.Count} evento(s) sin documento");
        if (Avisos.Count > 0) partes.Add($"{Avisos.Count} aviso(s)");
        return string.Join(", ", partes) + ".";
    }
}

/// <summary>
/// Citas de los pacientes. Vienen del calendario: importar de nuevo actualiza (clave UID + ocurrencia), no duplica;
/// lo que desaparece del calendario dentro del rango importado queda como eliminado (no se borra), y lo corregido a
/// mano no se pisa. Las evoluciones: las citas ya pasadas en la primera importación no quedan pendientes.
/// </summary>
public sealed class RegistroCitas(BaseDatos baseDatos)
{
    public const string FormatoHora = "yyyy-MM-dd'T'HH:mm:ss";
    private const string Ahora = "strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime')";
    // En el orden del constructor de Cita (Dapper lo pide así para los records).
    internal const string Columnas = "id, paciente_id, ciclo_id, inicio, fin, minutos, estado, evolucion, evolucion_subida_en, uid, ocurrencia, titulo, eliminada, campos_editados, asistencia, asistencia_origen, asistencia_revisar";

    public static string Hora(DateTime fecha) => fecha.ToString(FormatoHora, CultureInfo.InvariantCulture);

    public static string Codigo(EstadoCita e) => e switch { EstadoCita.NoAsistio => "NO_ASISTIO", EstadoCita.Cancelada => "CANCELADA", _ => "NORMAL" };
    public static string Codigo(EstadoEvolucion e) => e switch { EstadoEvolucion.Subida => "SUBIDA", EstadoEvolucion.NoAplica => "NO_APLICA", _ => "PENDIENTE" };

    public static EstadoCita Estado(string codigo) => codigo switch
    {
        "NO_ASISTIO" => EstadoCita.NoAsistio,
        "CANCELADA" => EstadoCita.Cancelada,
        _ => EstadoCita.Normal,
    };

    /// <summary>Columna <c>asistencia</c>: ASISTIO, NO_ASISTIO, CANCELADA.</summary>
    public static string CodigoAsistencia(EstadoCita e) => e switch { EstadoCita.NoAsistio => "NO_ASISTIO", EstadoCita.Cancelada => "CANCELADA", _ => "ASISTIO" };

    public static EstadoCita EstadoAsistencia(string codigo) => codigo switch
    {
        "NO_ASISTIO" => EstadoCita.NoAsistio,
        "CANCELADA" => EstadoCita.Cancelada,
        _ => EstadoCita.Normal,
    };

    public static OrigenAsistencia? Origen(string? codigo) => codigo switch
    {
        "APP" => OrigenAsistencia.App,
        "EXCEL" => OrigenAsistencia.Excel,
        _ => null,
    };

    public static string Texto(EstadoCita e) => e switch
    {
        EstadoCita.NoAsistio => "no asistió", EstadoCita.Cancelada => "cancelada", _ => "asistió",
    };

    private static EstadoCita Estado(MarcaCita marca) => marca switch
    {
        MarcaCita.NoAsistio => EstadoCita.NoAsistio,
        MarcaCita.Cancelada => EstadoCita.Cancelada,
        _ => EstadoCita.Normal,
    };

    // ───────────── Consultas ─────────────

    /// <summary>Citas vigentes (no eliminadas) de un paciente, en orden.</summary>
    public IReadOnlyList<Cita> DePaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<Cita>($"SELECT {Columnas} FROM citas WHERE paciente_id = @pacienteId AND eliminada = 0 ORDER BY inicio;",
                             new { pacienteId }).ToList();
    }

    /// <summary>Citas vigentes entre dos fechas (fin excluido), de todos los pacientes.</summary>
    public IReadOnlyList<Cita> Entre(DateTime desde, DateTime hasta)
    {
        using var c = baseDatos.Abrir();
        return c.Query<Cita>($"SELECT {Columnas} FROM citas WHERE eliminada = 0 AND inicio >= @d AND inicio < @h ORDER BY inicio;",
                             new { d = Hora(desde), h = Hora(hasta) }).ToList();
    }

    /// <summary>La agenda de un día: todas las citas vigentes, de todos los pacientes, con su nombre.</summary>
    public IReadOnlyList<CitaDelDia> DelDia(DateOnly dia)
    {
        var citas = Entre(dia.ToDateTime(TimeOnly.MinValue), dia.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (citas.Count == 0) return [];
        using var c = baseDatos.Abrir();
        var nombres = c.Query<(long Id, string Nombre)>("SELECT id, nombre FROM pacientes WHERE id IN @ids;",
                                                        new { ids = citas.Select(x => x.PacienteId).Distinct().ToList() })
                       .ToDictionary(x => x.Id, x => x.Nombre);
        return citas.Select(x => new CitaDelDia(x, nombres.GetValueOrDefault(x.PacienteId, ""))).ToList();
    }

    /// <summary>Las citas de <paramref name="agenda"/> que se cruzan con ese horario (sin las canceladas ni la misma cita).</summary>
    public static IReadOnlyList<CitaDelDia> Cruces(IEnumerable<CitaDelDia> agenda, DateTime inicio, DateTime fin, long exceptoId) =>
        agenda.Where(x => x.Cita.Id != exceptoId && x.Cita.OcupaEspacio && x.Cita.FechaInicio < fin && x.Cita.FechaFin > inicio).ToList();

    /// <summary>
    /// Mueve una cita a otro día, hora y duración. Queda como editada a mano: una nueva importación del calendario no la
    /// devuelve a su horario anterior. Duración de 30 minutos o menos = sesión del plan.
    /// </summary>
    public void Reprogramar(long citaId, DateTime inicio, int minutos, AutorCambio autor)
    {
        if (minutos <= 0) throw new ArgumentOutOfRangeException(nameof(minutos), "La duración debe ser mayor que cero.");
        if (Obtener(citaId) is not { } antes) return;
        var editados = JsonSerializer.Deserialize<List<string>>(antes.CamposEditados) ?? [];
        foreach (string campo in new[] { "inicio", "fin", "minutos" })
            if (!editados.Contains(campo)) editados.Add(campo);
        string nuevoInicio = Hora(inicio), nuevoFin = Hora(inicio.AddMinutes(minutos));

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        c.Execute($"""
            UPDATE citas SET inicio = @nuevoInicio, fin = @nuevoFin, minutos = @minutos, campos_editados = @editados,
                             actualizado_en = {Ahora}
            WHERE id = @citaId;
            """, new { nuevoInicio, nuevoFin, minutos, editados = JsonSerializer.Serialize(editados), citaId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", citaId, "inicio", $"{antes.Inicio} ({antes.Minutos} min)",
                                  $"{nuevoInicio} ({minutos} min)");
        tx.Commit();
    }

    /// <summary>Deja una cita en el horario que tenía (para «Deshacer» un reprogramar).</summary>
    public void RestaurarHorario(Cita antes, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        c.Execute($"""
            UPDATE citas SET inicio = @Inicio, fin = @Fin, minutos = @Minutos, campos_editados = @CamposEditados,
                             actualizado_en = {Ahora}
            WHERE id = @Id;
            """, antes, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", antes.Id, "inicio", null, $"{antes.Inicio} ({antes.Minutos} min)");
        tx.Commit();
    }

    /// <summary>Evoluciones por subir: citas con la asistencia marcada (app o Excel), sin marcar como subidas.</summary>
    public IReadOnlyList<Cita> EvolucionesPendientes(DateTime ahora)
    {
        using var c = baseDatos.Abrir();
        return c.Query<Cita>($"""
            SELECT {Columnas} FROM citas
            WHERE eliminada = 0 AND asistencia = 'ASISTIO' AND evolucion = 'PENDIENTE' AND inicio < @ahora
            ORDER BY inicio;
            """, new { ahora = Hora(ahora) }).ToList();
    }

    /// <summary>Asistencias por revisar entre dos fechas (fin excluido), con el nombre del paciente.</summary>
    public IReadOnlyList<AsistenciaPorRevisar> PorRevisar(DateTime desde, DateTime hasta)
    {
        using var c = baseDatos.Abrir();
        var citas = c.Query<Cita>($"""
            SELECT {Columnas} FROM citas
            WHERE eliminada = 0 AND asistencia_revisar IS NOT NULL AND inicio >= @d AND inicio < @h ORDER BY inicio;
            """, new { d = Hora(desde), h = Hora(hasta) }).ToList();
        var ids = citas.Select(x => x.PacienteId).Distinct().ToList();
        var nombres = c.Query<(long Id, string Nombre, string Documento)>(
            "SELECT id, nombre, tipo_documento || ' ' || documento FROM pacientes WHERE id IN @ids;", new { ids })
            .ToDictionary(x => x.Id);
        return citas.Where(x => x.Revision is not null && nombres.ContainsKey(x.PacienteId))
            .Select(x => new AsistenciaPorRevisar(x, nombres[x.PacienteId].Nombre, nombres[x.PacienteId].Documento, x.Revision!))
            .OrderBy(x => x.Paciente, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Cita.Inicio)
            .ToList();
    }

    public void MarcarEvolucion(long citaId, EstadoEvolucion estado, AutorCambio autor, DateTime ahora)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        string? anterior = c.ExecuteScalar<string?>("SELECT evolucion FROM citas WHERE id = @citaId;", new { citaId }, tx);
        if (anterior is null || anterior == Codigo(estado)) return;
        c.Execute($"UPDATE citas SET evolucion = @e, evolucion_subida_en = @en, actualizado_en = {Ahora} WHERE id = @citaId;",
                  new { e = Codigo(estado), en = estado == EstadoEvolucion.Subida ? Hora(ahora) : null, citaId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", citaId, "evolucion", anterior, Codigo(estado));
        tx.Commit();
    }

    /// <summary>
    /// Marca la asistencia de una cita en la app (asistió, no asistió, cancelada). Nulo la deja sin marcar. Resuelve
    /// la revisión pendiente, si la había. El calendario ya no cambia la asistencia.
    /// </summary>
    public void MarcarAsistencia(long citaId, EstadoCita? estado, AutorCambio autor) =>
        Asignar(citaId, estado, estado is null ? null : OrigenAsistencia.App, autor);

    /// <summary>Decide una asistencia por revisar con la opción elegida (del Excel queda como del Excel).</summary>
    public void Resolver(long citaId, OpcionAsistencia opcion, AutorCambio autor) =>
        Asignar(citaId, opcion.Valor, opcion.Fuente == RevisionAsistencia.Excel ? OrigenAsistencia.Excel : OrigenAsistencia.App, autor);

    /// <summary>Deja como estaba una cita (para «Deshacer»): asistencia, origen y revisión.</summary>
    public void Restaurar(Cita antes, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        c.Execute($"""
            UPDATE citas SET asistencia = @Asistencia, asistencia_origen = @AsistenciaOrigen, asistencia_revisar = @AsistenciaRevisar,
                             actualizado_en = {Ahora}
            WHERE id = @Id;
            """, antes, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", antes.Id, "asistencia", null, antes.Asistencia ?? "(sin marcar)");
        tx.Commit();
    }

    public Cita? Obtener(long citaId)
    {
        using var c = baseDatos.Abrir();
        return c.QuerySingleOrDefault<Cita>($"SELECT {Columnas} FROM citas WHERE id = @citaId;", new { citaId });
    }

    private void Asignar(long citaId, EstadoCita? estado, OrigenAsistencia? origen, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        string? anterior = c.QuerySingleOrDefault<string?>("SELECT asistencia FROM citas WHERE id = @citaId;", new { citaId }, tx);
        string? nuevo = estado is { } e ? CodigoAsistencia(e) : null;
        c.Execute($"""
            UPDATE citas SET asistencia = @nuevo, asistencia_origen = @origen, asistencia_revisar = NULL, actualizado_en = {Ahora}
            WHERE id = @citaId;
            """, new { nuevo, origen = CodigoOrigen(origen), citaId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", citaId, "asistencia", anterior,
                                  nuevo is null ? "(sin marcar)" : $"{nuevo} ({(origen == OrigenAsistencia.Excel ? "Excel" : "app")})");
        tx.Commit();
    }

    /// <summary>
    /// Si lo que dice el calendario contradice una asistencia: «asistió» contra «no asistió» o «cancelada», o una
    /// inasistencia en una cita cancelada. Un calendario sin marca («normal») no contradice nada.
    /// </summary>
    internal static string? ConflictoCalendario(EstadoCita marcada, EstadoCita calendario) => (marcada, calendario) switch
    {
        (EstadoCita.Normal, EstadoCita.NoAsistio) => "Marcada como asistida y el calendario dice «no asistió».",
        (EstadoCita.Normal, EstadoCita.Cancelada) => "Marcada como asistida y en el calendario está cancelada.",
        (EstadoCita.NoAsistio, EstadoCita.Cancelada) => "Marcada como inasistencia y en el calendario está cancelada.",
        _ => null,
    };

    internal static string? CodigoOrigen(OrigenAsistencia? origen) => origen switch
    {
        OrigenAsistencia.App => "APP",
        OrigenAsistencia.Excel => "EXCEL",
        _ => null,
    };

    // ───────────── Importación del calendario ─────────────

    private sealed record Existente(long Id, long PacienteId, string Inicio, string Fin, long Minutos, string Estado,
                                    string? Titulo, long Eliminada, string CamposEditados, string Uid, string Ocurrencia,
                                    string? Asistencia, string? AsistenciaOrigen, string? AsistenciaRevisar);

    /// <param name="simular">Vista previa: hace todo en una transacción que se deshace.</param>
    public ResumenImportacion Importar(ResultadoCalendario calendario, string? archivo, AutorCambio autor,
                                       DateTime ahora, bool simular = false)
    {
        var pacientes = new RegistroPacientes(baseDatos);
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        bool primera = c.ExecuteScalar<long>("SELECT COUNT(*) FROM importaciones WHERE tipo = 'CALENDARIO';", transaction: tx) == 0;

        // 1. Pacientes, por documento. Los nuevos se crean con lo que trae el título; a los existentes solo se les
        //    completa lo vacío (el título es una copia vieja del correo: su edad o teléfono no pisan la ficha).
        var ids = new Dictionary<DocumentoIdentidad, long>();
        var nuevos = new List<string>();
        var diferencias = new List<(long, string, IReadOnlyList<Diferencia>)>();
        foreach (var grupo in calendario.Citas.GroupBy(x => x.Paciente.Documento))
        {
            // El nombre que más se repite en sus títulos (una marca ilegible pegada al nombre en una sola cita no lo
            // ensucia); a igualdad, el del título más reciente, que trae la edad y el teléfono al día.
            var linea = grupo
                .GroupBy(x => TextoUtil.Normalizar(x.Paciente.Nombre))
                .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(x => x.Inicio))
                .First().OrderByDescending(x => x.Inicio).First().Paciente;
            var existente = RegistroPacientes.ObtenerPorDocumento(c, tx, linea.Documento);
            var valores = new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = linea.Nombre };
            if (existente is null || string.IsNullOrWhiteSpace(existente[ColumnasPaciente.Edad])) valores[ColumnasPaciente.Edad] = linea.Edad;
            if (existente is null || string.IsNullOrWhiteSpace(existente[ColumnasPaciente.Telefonos])) valores[ColumnasPaciente.Telefonos] = linea.Telefonos;

            var r = pacientes.RegistrarEn(c, tx, linea.Documento, valores, AutorCambio.Importacion);
            if (!r.Exito || r.Paciente is null) continue;
            ids[linea.Documento] = r.Paciente.Id;
            if (r.Nuevo) nuevos.Add($"{r.Paciente.Nombre} ({linea.Documento})");
            if (r.Diferencias.Count > 0) diferencias.Add((r.Paciente.Id, $"{r.Paciente.Nombre} ({linea.Documento})", r.Diferencias));
        }

        // 2. Citas: alta o actualización por UID + ocurrencia.
        var existentes = c.Query<Existente>("SELECT id, paciente_id, inicio, fin, minutos, estado, titulo, eliminada, campos_editados, uid, ocurrencia, asistencia, asistencia_origen, asistencia_revisar FROM citas WHERE uid IS NOT NULL;",
                                            transaction: tx)
            .ToDictionary(x => (x.Uid, x.Ocurrencia));
        var vistas = new HashSet<(string, string)>();
        var avisos = new List<string>(calendario.Avisos);
        int nuevas = 0, actualizadas = 0, restauradas = 0, sinCambios = 0;

        foreach (var cita in calendario.Citas)
        {
            if (!ids.TryGetValue(cita.Paciente.Documento, out long pacienteId)) continue;
            if (!vistas.Add((cita.Uid, cita.Ocurrencia))) continue; // un mismo evento dos veces en el archivo

            var valores = new Dictionary<string, object?>
            {
                ["paciente_id"] = pacienteId,
                ["inicio"] = Hora(cita.Inicio),
                ["fin"] = Hora(cita.Fin),
                ["minutos"] = (long)cita.Minutos,
                ["estado"] = Codigo(Estado(cita.Marca)),
                ["titulo"] = cita.Titulo,
            };

            if (!existentes.TryGetValue((cita.Uid, cita.Ocurrencia), out var antes))
            {
                // Lo que ya pasó cuando se importa por primera vez no queda como evolución pendiente.
                string evolucion = Codigo(primera && cita.Inicio < ahora ? EstadoEvolucion.NoAplica : EstadoEvolucion.Pendiente);
                long id = c.ExecuteScalar<long>("""
                    INSERT INTO citas (paciente_id, inicio, fin, minutos, estado, evolucion, uid, ocurrencia, titulo)
                    VALUES (@paciente_id, @inicio, @fin, @minutos, @estado, @evolucion, @uid, @ocurrencia, @titulo)
                    RETURNING id;
                    """, new DynamicParameters(valores.Append(new("evolucion", evolucion)).Append(new("uid", cita.Uid)).Append(new("ocurrencia", cita.Ocurrencia))
                                               .ToDictionary(v => v.Key, v => v.Value)), tx);
                RegistroCambios.Registrar(c, tx, autor, "citas", id, null, null, $"Cita importada: {cita.Titulo} ({Hora(cita.Inicio)})");
                nuevas++;
                continue;
            }

            var editados = JsonSerializer.Deserialize<List<string>>(antes.CamposEditados) ?? [];
            var anteriores = new Dictionary<string, object?>
            {
                ["paciente_id"] = antes.PacienteId, ["inicio"] = antes.Inicio, ["fin"] = antes.Fin,
                ["minutos"] = antes.Minutos, ["estado"] = antes.Estado, ["titulo"] = antes.Titulo,
            };
            var cambios = valores.Where(v => !editados.Contains(v.Key) && !Equals(anteriores[v.Key], v.Value)).ToList();

            // El calendario ya no marca la asistencia: si su marca cambió y contradice la marcada (app o Excel), queda
            // por revisar, sin cambiar nada.
            var ahoraCalendario = Estado(cita.Marca);
            if (Codigo(ahoraCalendario) != antes.Estado && antes.Asistencia is { } marcada
                && ConflictoCalendario(EstadoAsistencia(marcada), ahoraCalendario) is { } motivo)
            {
                var revision = new RevisionAsistencia(motivo,
                [
                    new(antes.AsistenciaOrigen == "EXCEL" ? RevisionAsistencia.Excel : RevisionAsistencia.App, EstadoAsistencia(marcada)),
                    new(RevisionAsistencia.Calendario, ahoraCalendario),
                ]);
                c.Execute("UPDATE citas SET asistencia_revisar = @json WHERE id = @id;", new { json = revision.Json(), id = antes.Id }, tx);
                avisos.Add($"{cita.Inicio:dd/MM HH:mm} {cita.Paciente.Nombre}: {motivo} Queda por revisar.");
            }
            foreach (var (columna, nuevo) in cambios)
            {
                // columna sale de la lista fija de arriba, nunca del archivo.
                c.Execute($"UPDATE citas SET {columna} = @nuevo, actualizado_en = {Ahora} WHERE id = @id;", new { nuevo, id = antes.Id }, tx);
                RegistroCambios.Registrar(c, tx, autor, "citas", antes.Id, columna, anteriores[columna]?.ToString(), nuevo?.ToString());
            }
            if (antes.Eliminada == 1)
            {
                c.Execute($"UPDATE citas SET eliminada = 0, actualizado_en = {Ahora} WHERE id = @id;", new { id = antes.Id }, tx);
                RegistroCambios.Registrar(c, tx, autor, "citas", antes.Id, "eliminada", "1", "0");
                restauradas++;
            }
            else if (cambios.Count > 0) actualizadas++;
            else sinCambios++;
        }

        // 3. Lo que estaba en el rango importado y ya no viene: se borró o se movió fuera del calendario.
        int eliminadas = 0;
        if (calendario.Desde is { } desde && calendario.Hasta is { } hasta)
        {
            foreach (var e in existentes.Values.Where(e => e.Eliminada == 0 && !vistas.Contains((e.Uid, e.Ocurrencia))
                                                           && string.CompareOrdinal(e.Inicio, Hora(desde)) >= 0
                                                           && string.CompareOrdinal(e.Inicio, Hora(hasta)) <= 0))
            {
                c.Execute($"UPDATE citas SET eliminada = 1, actualizado_en = {Ahora} WHERE id = @id;", new { id = e.Id }, tx);
                RegistroCambios.Registrar(c, tx, autor, "citas", e.Id, "eliminada", "0", "1");
                eliminadas++;
            }
        }

        var resumen = new ResumenImportacion(primera, nuevas, actualizadas, eliminadas, restauradas, sinCambios,
            nuevos, diferencias, calendario.NoReconocidos, avisos, calendario.Desde, calendario.Hasta);

        c.Execute("""
            INSERT INTO importaciones (tipo, archivo, sha256, desde, hasta, resumen)
            VALUES ('CALENDARIO', @archivo, @sha, @desde, @hasta, @resumen);
            """, new
        {
            archivo = archivo is null ? null : Path.GetFileName(archivo),
            sha = archivo is not null && File.Exists(archivo) ? CarpetaDocumentos.Sha256(archivo) : null,
            desde = calendario.Desde is { } d ? Hora(d) : null,
            hasta = calendario.Hasta is { } h ? Hora(h) : null,
            resumen = JsonSerializer.Serialize(new { nuevas, actualizadas, eliminadas, restauradas, sinCambios, pacientesNuevos = nuevos.Count,
                                                     noReconocidos = calendario.NoReconocidos.Count, avisos = calendario.Avisos.Count }),
        }, tx);

        if (simular) tx.Rollback(); else tx.Commit();
        return resumen;
    }
}

using System.Data;
using System.Globalization;
using System.Text.Json;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

public enum EstadoCita { Normal, NoAsistio, Cancelada }

public enum EstadoEvolucion { Pendiente, Subida, NoAplica }

public sealed record Cita(
    long Id, long PacienteId, long? CicloId, string Inicio, string Fin, long Minutos, string Estado, string Evolucion,
    string? EvolucionSubidaEn, string? Uid, string Ocurrencia, string? Titulo, long Eliminada, string CamposEditados)
{
    public DateTime FechaInicio => DateTime.ParseExact(Inicio, RegistroCitas.FormatoHora, CultureInfo.InvariantCulture);
    public EstadoCita EstadoCita => RegistroCitas.Estado(Estado);
    /// <summary>La asistencia la marcó el profesional en la app: una importación no la pisa.</summary>
    public bool MarcadaAMano => RegistroCitas.EsManual(CamposEditados);
}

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
    private const string Columnas = "id, paciente_id, ciclo_id, inicio, fin, minutos, estado, evolucion, evolucion_subida_en, uid, ocurrencia, titulo, eliminada, campos_editados";

    public static string Hora(DateTime fecha) => fecha.ToString(FormatoHora, CultureInfo.InvariantCulture);

    public static string Codigo(EstadoCita e) => e switch { EstadoCita.NoAsistio => "NO_ASISTIO", EstadoCita.Cancelada => "CANCELADA", _ => "NORMAL" };
    public static string Codigo(EstadoEvolucion e) => e switch { EstadoEvolucion.Subida => "SUBIDA", EstadoEvolucion.NoAplica => "NO_APLICA", _ => "PENDIENTE" };

    public static EstadoCita Estado(string codigo) => codigo switch
    {
        "NO_ASISTIO" => EstadoCita.NoAsistio,
        "CANCELADA" => EstadoCita.Cancelada,
        _ => EstadoCita.Normal,
    };

    /// <summary>Si <c>campos_editados</c> incluye el estado (asistencia marcada en la app).</summary>
    public static bool EsManual(string? camposEditados) =>
        camposEditados is not null && (JsonSerializer.Deserialize<List<string>>(camposEditados) ?? []).Contains("estado");

    private static string Texto(EstadoCita e) => e switch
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

    /// <summary>Evoluciones por subir: citas asistidas, ya pasadas, sin marcar como subidas.</summary>
    public IReadOnlyList<Cita> EvolucionesPendientes(DateTime ahora)
    {
        using var c = baseDatos.Abrir();
        return c.Query<Cita>($"""
            SELECT {Columnas} FROM citas
            WHERE eliminada = 0 AND estado = 'NORMAL' AND evolucion = 'PENDIENTE' AND inicio < @ahora
            ORDER BY inicio;
            """, new { ahora = Hora(ahora) }).ToList();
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
    /// Marca a mano la asistencia de una cita (asistió, no asistió, cancelada): el calendario ya no la cambia al
    /// reimportar. Nulo devuelve la cita a lo que dice su título en el calendario.
    /// </summary>
    public void MarcarAsistencia(long citaId, EstadoCita? estado, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        var fila = c.QuerySingleOrDefault<(string Estado, string? Titulo, string CamposEditados)?>(
            "SELECT estado, titulo, campos_editados FROM citas WHERE id = @citaId;", new { citaId }, tx);
        if (fila is not { } f) return;

        var editados = JsonSerializer.Deserialize<List<string>>(f.CamposEditados) ?? [];
        editados.Remove("estado");
        if (estado is not null) editados.Add("estado");
        string nuevo = Codigo(estado ?? Estado(MarcaTitulo.Analizar(f.Titulo).Marca));

        c.Execute($"UPDATE citas SET estado = @nuevo, campos_editados = @editados, actualizado_en = {Ahora} WHERE id = @citaId;",
                  new { nuevo, editados = JsonSerializer.Serialize(editados), citaId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "citas", citaId, "estado", f.Estado,
                                  estado is null ? $"{nuevo} (según el calendario)" : nuevo);
        tx.Commit();
    }

    // ───────────── Importación del calendario ─────────────

    private sealed record Existente(long Id, long PacienteId, string Inicio, string Fin, long Minutos, string Estado,
                                    string? Titulo, long Eliminada, string CamposEditados, string Uid, string Ocurrencia);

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
        var existentes = c.Query<Existente>("SELECT id, paciente_id, inicio, fin, minutos, estado, titulo, eliminada, campos_editados, uid, ocurrencia FROM citas WHERE uid IS NOT NULL;",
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

            // Asistencia marcada en la app: se respeta; solo se avisa si el calendario cambió su marca y ahora dice otra cosa.
            if (editados.Contains("estado"))
            {
                var antesCalendario = Estado(MarcaTitulo.Analizar(antes.Titulo).Marca);
                var ahoraCalendario = Estado(cita.Marca);
                if (ahoraCalendario != antesCalendario && Codigo(ahoraCalendario) != antes.Estado)
                    avisos.Add($"{cita.Inicio:dd/MM HH:mm} {cita.Paciente.Nombre}: marcada en la app como «{Texto(Estado(antes.Estado))}» " +
                               $"y el calendario ahora dice «{Texto(ahoraCalendario)}». Se deja lo marcado en la app.");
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

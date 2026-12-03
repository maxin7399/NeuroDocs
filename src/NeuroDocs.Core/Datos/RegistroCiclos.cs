using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Un ciclo guardado (tabla <c>ciclos</c>). Hoy solo se guardan las altas: el resto del ciclo se calcula.</summary>
public sealed record CicloGuardado(long Id, long PacienteId, string? FechaInicio, long? MesesAutorizados, string Estado, string? FechaAlta)
{
    public DateOnly? Alta => FechaAlta is null ? null : DateOnly.ParseExact(FechaAlta, "yyyy-MM-dd");
}

/// <summary>
/// Altas de los pacientes. Dar de alta cierra el ciclo en la fecha indicada (por defecto, la de la última cita): las
/// citas posteriores, si vuelve con una orden nueva, forman otro ciclo (<see cref="CicloTratamiento"/>).
/// </summary>
public sealed class RegistroCiclos(BaseDatos baseDatos)
{
    private const string Columnas = "id, paciente_id, fecha_inicio, meses_autorizados, estado, fecha_alta";

    public IReadOnlyList<CicloGuardado> DelPaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<CicloGuardado>($"SELECT {Columnas} FROM ciclos WHERE paciente_id = @pacienteId ORDER BY id;", new { pacienteId }).ToList();
    }

    /// <summary>Fechas de alta de varios pacientes.</summary>
    public ILookup<long, DateOnly> Altas(IEnumerable<long> pacientes)
    {
        var ids = pacientes.Distinct().ToList();
        using var c = baseDatos.Abrir();
        return c.Query<(long PacienteId, string FechaAlta)>(
                "SELECT paciente_id, fecha_alta FROM ciclos WHERE estado = 'ALTA' AND fecha_alta IS NOT NULL AND paciente_id IN @ids;", new { ids })
            .ToLookup(x => x.PacienteId, x => DateOnly.ParseExact(x.FechaAlta, "yyyy-MM-dd"));
    }

    /// <returns>El ciclo cerrado, para poder deshacer el alta.</returns>
    public long DarDeAlta(long pacienteId, DateOnly fechaAlta, DateOnly? fechaInicio, int? mesesAutorizados, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        long id = c.ExecuteScalar<long>("""
            INSERT INTO ciclos (paciente_id, fecha_inicio, meses_autorizados, estado, fecha_alta)
            VALUES (@pacienteId, @inicio, @mesesAutorizados, 'ALTA', @alta) RETURNING id;
            """, new { pacienteId, inicio = fechaInicio?.ToString("yyyy-MM-dd"), mesesAutorizados, alta = fechaAlta.ToString("yyyy-MM-dd") }, tx);
        RegistroCambios.Registrar(c, tx, autor, "ciclos", id, "fecha_alta", null, fechaAlta.ToString("yyyy-MM-dd"));
        tx.Commit();
        return id;
    }

    /// <summary>Quita un alta (por ejemplo, dada por error): el ciclo sigue abierto.</summary>
    public void QuitarAlta(long cicloId, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        string? anterior = c.ExecuteScalar<string?>("SELECT fecha_alta FROM ciclos WHERE id = @cicloId;", new { cicloId }, tx);
        if (anterior is null) return;
        // Lo que apunte al ciclo (nada, por ahora) se suelta antes de borrarlo.
        foreach (var tabla in new[] { "citas", "ordenes", "documentos", "meses_paciente" })
            c.Execute($"UPDATE {tabla} SET ciclo_id = NULL WHERE ciclo_id = @cicloId;", new { cicloId }, tx);
        c.Execute("DELETE FROM ciclos WHERE id = @cicloId;", new { cicloId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "ciclos", cicloId, "fecha_alta", anterior, null);
        tx.Commit();
    }
}

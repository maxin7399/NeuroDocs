using Dapper;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

public enum EstadoOrden
{
    /// <summary>Orden nueva, guardada.</summary>
    Registrada,
    /// <summary>La misma orden del mismo paciente y mes ya estaba: no se hace nada.</summary>
    YaRegistrada,
    /// <summary>El número ya se usó en otro mes o para otro paciente: esa atención no se paga (aviso rojo).</summary>
    Repetida,
}

public sealed record ResultadoOrden(EstadoOrden Estado, long? OrdenId, string Mensaje);

public sealed record OrdenGuardada(
    long Id, long PacienteId, long? CicloId, string Tipo, string? Numero, string? FechaOrden, string? Mes,
    long? SesionesMes, long? Meses, long? CantidadAutorizada, string? Cie10, long? DocumentoId, string CreadoEn);

/// <summary>Órdenes de servicio (CUPS) y de cobro de cada paciente. El número de una orden de cobro se paga una sola vez.</summary>
public sealed class RegistroOrdenes(BaseDatos baseDatos)
{
    /// <param name="mes">Mes al que corresponde (día 1). Si es nulo, en la orden de cobro se propone según la fecha de expedición.</param>
    /// <param name="documentoId">El PDF de la orden ya copiado al expediente (ver <see cref="RegistroDocumentos"/>).</param>
    public ResultadoOrden Registrar(long pacienteId, DatosOrden orden, DateOnly? mes, AutorCambio autor, long? documentoId = null)
    {
        string tipo = orden.Tipo == TipoOrden.OrdenCobro ? "COBRO" : "CUPS";
        mes ??= orden.Tipo == TipoOrden.OrdenCobro && orden.FechaOrden is { } fecha ? MesDeOrden.Proponer(fecha) : null;
        string? claveMes = mes is { } m ? MesDeOrden.Clave(m) : null;

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        if (orden.NumeroOrden is { } numero)
        {
            var previa = c.QueryFirstOrDefault<(long Id, long PacienteId, string? Mes, string Nombre)>("""
                SELECT o.id, o.paciente_id, o.mes, p.nombre
                FROM ordenes o JOIN pacientes p ON p.id = o.paciente_id
                WHERE o.numero = @numero;
                """, new { numero }, tx);

            if (previa.Id != 0)
            {
                if (previa.PacienteId == pacienteId && previa.Mes == claveMes)
                    return new ResultadoOrden(EstadoOrden.YaRegistrada, previa.Id, $"La orden {numero} ya estaba registrada.");

                string cuando = previa.Mes is { } mesPrevio ? $"en {MesLegible(mesPrevio)}" : "antes";
                string quien = previa.PacienteId == pacienteId ? "este mismo paciente" : previa.Nombre;
                return new ResultadoOrden(EstadoOrden.Repetida, previa.Id,
                    $"Orden repetida: la orden {numero} ya se usó {cuando} para {quien}. Esa atención no se paga.");
            }
        }
        else
        {
            // Sin número (CUPS): es la misma si coinciden paciente, tipo, mes, tiempo y diagnóstico.
            long? igual = c.QueryFirstOrDefault<long?>("""
                SELECT id FROM ordenes
                WHERE paciente_id = @pacienteId AND tipo = @tipo AND numero IS NULL
                  AND mes IS @claveMes AND sesiones_mes IS @SesionesMensuales AND meses IS @Meses AND cie10 IS @cie10;
                """, new { pacienteId, tipo, claveMes, orden.SesionesMensuales, orden.Meses, cie10 = Cie10.Normalizar(orden.Cie10Codigo) }, tx);
            if (igual is { } id)
                return new ResultadoOrden(EstadoOrden.YaRegistrada, id, "La orden ya estaba registrada.");
        }

        long nuevaId = c.ExecuteScalar<long>("""
            INSERT INTO ordenes (paciente_id, tipo, numero, fecha_orden, mes, sesiones_mes, meses, cantidad_autorizada, cie10, documento_id)
            VALUES (@pacienteId, @tipo, @NumeroOrden, @fechaOrden, @claveMes, @SesionesMensuales, @Meses, @CantidadAutorizada, @cie10, @documentoId)
            RETURNING id;
            """,
            new
            {
                pacienteId, tipo, orden.NumeroOrden,
                fechaOrden = orden.FechaOrden?.ToString("yyyy-MM-dd"),
                claveMes,
                // Sesiones y meses por defecto (orden de cobro sin tiempo) no se guardan como si vinieran de la orden.
                SesionesMensuales = orden.TiempoPorDefecto ? null : orden.SesionesMensuales,
                Meses = orden.TiempoPorDefecto ? null : orden.Meses,
                orden.CantidadAutorizada,
                cie10 = Cie10.Normalizar(orden.Cie10Codigo),
                documentoId,
            }, tx);

        RegistroCambios.Registrar(c, tx, autor, "ordenes", nuevaId, null, null,
            $"Orden {(orden.NumeroOrden ?? tipo)} registrada{(claveMes is null ? "" : $" para {MesLegible(claveMes)}")}");
        tx.Commit();
        return new ResultadoOrden(EstadoOrden.Registrada, nuevaId,
            orden.NumeroOrden is null ? "Orden registrada." : $"Orden {orden.NumeroOrden} registrada.");
    }

    public IReadOnlyList<OrdenGuardada> DePaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<OrdenGuardada>("""
            SELECT id, paciente_id, ciclo_id, tipo, numero, fecha_orden, mes, sesiones_mes, meses,
                   cantidad_autorizada, cie10, documento_id, creado_en
            FROM ordenes WHERE paciente_id = @pacienteId
            ORDER BY mes DESC, id DESC;
            """, new { pacienteId }).ToList();
    }

    /// <summary>"2026-12" → "Diciembre 2026".</summary>
    private static string MesLegible(string clave) =>
        DateOnly.TryParseExact(clave + "-01", "yyyy-MM-dd", out var fecha) ? FormatoFecha.MesAnio(fecha) : clave;
}

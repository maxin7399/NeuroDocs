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

/// <param name="Reemplaza">Número de la orden de cobro del mismo mes que pasa (o pasaría) a historial.</param>
public sealed record ResultadoOrden(EstadoOrden Estado, long? OrdenId, string Mensaje, string? Reemplaza = null);

/// <param name="Mes">Mes en que se usa («AAAA-MM»).</param>
/// <param name="MesOriginal">El mes que tenía al registrarla, si después se usó en otro (orden sin usar que se pasó).</param>
/// <param name="Historial">1: otra orden la reemplazó en su mes; ya no se usa para cobrar.</param>
public sealed record OrdenGuardada(
    long Id, long PacienteId, long? CicloId, string Tipo, string? Numero, string? FechaOrden, string? Mes,
    long? SesionesMes, long? Meses, long? CantidadAutorizada, string? Cie10, long? DocumentoId, string CreadoEn,
    string? MesOriginal = null, long Historial = 0)
{
    public const string Columnas = """
        id, paciente_id, ciclo_id, tipo, numero, fecha_orden, mes, sesiones_mes, meses,
        cantidad_autorizada, cie10, documento_id, creado_en, mes_original, historial
        """;

    /// <summary>El mes propio de la orden: el que se le asignó al registrarla (por su expedición), aunque se use en otro.</summary>
    public DateOnly? MesPropio => (MesOriginal ?? Mes) is { } m ? MesDeOrden.DesdeClave(m) : null;

    public DateOnly? Expedicion =>
        DateOnly.TryParseExact(FechaOrden, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                               System.Globalization.DateTimeStyles.None, out var f) ? f : null;

    /// <summary>Meses entre el mes propio de la orden y <paramref name="mes"/> (0: es de ese mes).</summary>
    public int MesesDeAtraso(DateOnly mes) =>
        MesPropio is { } propio ? (mes.Year - propio.Year) * 12 + mes.Month - propio.Month : 0;
}

/// <summary>Órdenes de servicio (CUPS) y de cobro de cada paciente. El número de una orden de cobro se paga una sola vez.</summary>
public sealed class RegistroOrdenes(BaseDatos baseDatos)
{
    /// <param name="mes">Mes al que corresponde (día 1). Si es nulo, en la orden de cobro se propone según la fecha de expedición.</param>
    /// <summary>Lo que pasaría al registrar la orden (nueva, ya registrada o repetida), sin guardar nada.</summary>
    public ResultadoOrden Verificar(long? pacienteId, DatosOrden orden, DateOnly? mes)
    {
        string? claveMes = MesDe(orden, mes) is { } m ? MesDeOrden.Clave(m) : null;
        if (orden.NumeroOrden is not { } numero)
        {
            if (pacienteId is not { } id) return new ResultadoOrden(EstadoOrden.Registrada, null, "");
            using var conexion = baseDatos.Abrir();
            return IgualSinNumero(conexion, null, id, orden, claveMes) is { } igual
                ? new ResultadoOrden(EstadoOrden.YaRegistrada, igual, "La orden ya estaba registrada.")
                : new ResultadoOrden(EstadoOrden.Registrada, null, "");
        }

        using var c = baseDatos.Abrir();
        var previa = Previa(c, null, numero);
        if (Evaluar(previa, pacienteId, claveMes, numero) is { } evaluada) return evaluada;
        if (orden.Tipo == TipoOrden.OrdenCobro && pacienteId is { } pid && claveMes is not null
            && ActivaDelMes(c, pid, claveMes) is { } otra)
        {
            string numeroOtra = otra.Numero ?? "sin número";
            return new ResultadoOrden(EstadoOrden.Registrada, null,
                $"Reemplaza a la orden {numeroOtra} de {MesLegible(claveMes)}, que quedará como historial.", numeroOtra);
        }
        return new ResultadoOrden(EstadoOrden.Registrada, null, "");
    }

    /// <summary>La orden de cobro vigente (no historial) de ese paciente y mes, si la hay.</summary>
    private static (long Id, string? Numero)? ActivaDelMes(System.Data.IDbConnection c, long pacienteId, string claveMes) =>
        c.Query<(long Id, string? Numero)>("""
            SELECT id, numero FROM ordenes
            WHERE paciente_id = @pacienteId AND tipo = 'COBRO' AND mes = @claveMes AND historial = 0
            ORDER BY id DESC LIMIT 1;
            """, new { pacienteId, claveMes }).Cast<(long Id, string? Numero)?>().FirstOrDefault();

    private static DateOnly? MesDe(DatosOrden orden, DateOnly? mes) =>
        mes ?? (orden.Tipo == TipoOrden.OrdenCobro && orden.FechaOrden is { } fecha ? MesDeOrden.Proponer(fecha) : null);

    private static (long Id, long PacienteId, string? Mes, string Nombre) Previa(System.Data.IDbConnection c, System.Data.IDbTransaction? tx, string numero) =>
        c.QueryFirstOrDefault<(long Id, long PacienteId, string? Mes, string Nombre)>("""
            SELECT o.id, o.paciente_id, o.mes, p.nombre
            FROM ordenes o JOIN pacientes p ON p.id = o.paciente_id
            WHERE o.numero = @numero;
            """, new { numero }, tx);

    /// <summary>Null si el número no se ha usado.</summary>
    private static ResultadoOrden? Evaluar((long Id, long PacienteId, string? Mes, string Nombre) previa,
                                          long? pacienteId, string? claveMes, string numero)
    {
        if (previa.Id == 0) return null;
        if (previa.PacienteId == pacienteId && previa.Mes == claveMes)
            return new ResultadoOrden(EstadoOrden.YaRegistrada, previa.Id, $"La orden {numero} ya estaba registrada.");

        string cuando = previa.Mes is { } mesPrevio ? $"en {MesLegible(mesPrevio)}" : "antes";
        string quien = previa.PacienteId == pacienteId ? "este mismo paciente" : previa.Nombre;
        return new ResultadoOrden(EstadoOrden.Repetida, previa.Id,
            $"Orden repetida: la orden {numero} ya se usó {cuando} para {quien}. Esa atención no se paga.");
    }

    /// <param name="documentoId">El PDF de la orden ya copiado al expediente (ver <see cref="RegistroDocumentos"/>).</param>
    public ResultadoOrden Registrar(long pacienteId, DatosOrden orden, DateOnly? mes, AutorCambio autor, long? documentoId = null)
    {
        string tipo = orden.Tipo == TipoOrden.OrdenCobro ? "COBRO" : "CUPS";
        mes = MesDe(orden, mes);
        string? claveMes = mes is { } m ? MesDeOrden.Clave(m) : null;

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        if (orden.NumeroOrden is { } numero)
        {
            if (Evaluar(Previa(c, tx, numero), pacienteId, claveMes, numero) is { } existente)
                return existente;
        }
        else
        {
            if (IgualSinNumero(c, tx, pacienteId, orden, claveMes) is { } id)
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

        // Una orden de cobro nueva para un mes que ya tenía otra: la anterior queda como historial (ya no se cobra con
        // ella). Decisión del profesional, 4 de diciembre de 2026.
        string? reemplazada = null;
        if (tipo == "COBRO" && claveMes is not null)
        {
            var otras = c.Query<(long Id, string? Numero)>("""
                SELECT id, numero FROM ordenes
                WHERE paciente_id = @pacienteId AND tipo = 'COBRO' AND mes = @claveMes AND historial = 0 AND id <> @nuevaId;
                """, new { pacienteId, claveMes, nuevaId }, tx).ToList();
            foreach (var (otraId, otroNumero) in otras)
            {
                c.Execute("UPDATE ordenes SET historial = 1 WHERE id = @otraId;", new { otraId }, tx);
                RegistroCambios.Registrar(c, tx, autor, "ordenes", otraId, "historial", "0", "1");
                reemplazada = otroNumero ?? "sin número";
            }
        }
        tx.Commit();
        if (reemplazada is not null)
            return new ResultadoOrden(EstadoOrden.Registrada, nuevaId,
                $"Orden {orden.NumeroOrden ?? ""} registrada para {MesLegible(claveMes!)}. La orden {reemplazada} de ese mes queda como historial.".Replace("Orden  ", "Orden "),
                reemplazada);
        return new ResultadoOrden(EstadoOrden.Registrada, nuevaId,
            orden.NumeroOrden is null ? "Orden registrada." : $"Orden {orden.NumeroOrden} registrada.");
    }

    /// <summary>
    /// Sin número (CUPS): es la misma si coinciden paciente, tipo, mes, tiempo y diagnóstico. El tiempo por defecto
    /// no se guarda (queda nulo), así que se compara igual.
    /// </summary>
    private static long? IgualSinNumero(System.Data.IDbConnection c, System.Data.IDbTransaction? tx, long pacienteId,
                                        DatosOrden orden, string? claveMes)
    {
        string tipo = orden.Tipo == TipoOrden.OrdenCobro ? "COBRO" : "CUPS";
        return c.QueryFirstOrDefault<long?>("""
            SELECT id FROM ordenes
            WHERE paciente_id = @pacienteId AND tipo = @tipo AND numero IS NULL
              AND mes IS @claveMes AND sesiones_mes IS @sesiones AND meses IS @meses AND cie10 IS @cie10;
            """,
            new
            {
                pacienteId, tipo, claveMes,
                sesiones = orden.TiempoPorDefecto ? null : orden.SesionesMensuales,
                meses = orden.TiempoPorDefecto ? null : orden.Meses,
                cie10 = Cie10.Normalizar(orden.Cie10Codigo),
            }, tx);
    }

    public IReadOnlyList<OrdenGuardada> DePaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<OrdenGuardada>($"""
            SELECT {OrdenGuardada.Columnas}
            FROM ordenes WHERE paciente_id = @pacienteId
            ORDER BY mes DESC, id DESC;
            """, new { pacienteId }).ToList();
    }

    /// <summary>Corrige las sesiones mensuales de una orden (las del Excel no las traen; algunas órdenes son de 8).</summary>
    public void CambiarSesionesMes(long ordenId, int? sesiones, AutorCambio autor)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        long? anterior = c.ExecuteScalar<long?>("SELECT sesiones_mes FROM ordenes WHERE id = @ordenId;", new { ordenId }, tx);
        if (anterior == sesiones) return;
        c.Execute("UPDATE ordenes SET sesiones_mes = @sesiones WHERE id = @ordenId;", new { sesiones, ordenId }, tx);
        RegistroCambios.Registrar(c, tx, autor, "ordenes", ordenId, "sesiones_mes", anterior?.ToString(), sesiones?.ToString());
        tx.Commit();
    }

    /// <summary>"2026-12" → "Diciembre 2026".</summary>
    private static string MesLegible(string clave) =>
        DateOnly.TryParseExact(clave + "-01", "yyyy-MM-dd", out var fecha) ? FormatoFecha.MesAnio(fecha) : clave;
}

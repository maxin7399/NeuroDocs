using System.Data;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Lo que borra (o borraría, al contar) el borrado de un mes.</summary>
public sealed record ResumenBorradoMes(DateOnly Mes, int Citas, int Meses, int Ordenes, int Pacientes, int Importaciones, int Altas = 0)
{
    public bool Vacio => Citas + Meses + Ordenes + Pacientes + Importaciones + Altas == 0;

    public string Texto()
    {
        var partes = new List<string>
        {
            $"{Citas} cita(s)",
            $"{Ordenes} orden(es) del mes",
            $"{Meses} registro(s) del mes (congelado, abandono, copago, solicitud)",
        };
        if (Altas > 0) partes.Add($"{Altas} alta(s) dadas en este mes");
        if (Pacientes > 0) partes.Add($"{Pacientes} paciente(s) que solo aparecían en este mes");
        if (Importaciones > 0) partes.Add($"{Importaciones} importación(es) del calendario de solo este mes");
        return string.Join(", ", partes) + ".";
    }
}

/// <summary>
/// Borra todo rastro de un mes en la base: sus citas (también las marcadas como eliminadas), las órdenes de ese mes,
/// lo decidido del mes (congelado, abandono, copago, solicitud), las importaciones del calendario que cubrían solo
/// ese mes, las altas dadas en el mes y los pacientes que quedan sin nada (sin citas, órdenes, documentos ni meses). También borra el historial
/// de cambios de lo borrado y deja una sola línea que dice qué se borró. Los documentos (planes, informes, PDF
/// originales) no se tocan: son archivos del paciente, no del seguimiento del mes.
/// </summary>
public sealed class BorradoMes(BaseDatos baseDatos)
{
    /// <summary>Cuánto se borraría, sin borrar nada.</summary>
    public ResumenBorradoMes Contar(DateOnly mes) => Ejecutar(mes, AutorCambio.Usuario, simular: true);

    public ResumenBorradoMes Borrar(DateOnly mes, AutorCambio autor) => Ejecutar(mes, autor, simular: false);

    private ResumenBorradoMes Ejecutar(DateOnly mes, AutorCambio autor, bool simular)
    {
        mes = new DateOnly(mes.Year, mes.Month, 1);
        string clave = MesDeOrden.Clave(mes);
        string desde = RegistroCitas.Hora(mes.ToDateTime(TimeOnly.MinValue));
        string hasta = RegistroCitas.Hora(mes.AddMonths(1).ToDateTime(TimeOnly.MinValue));

        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();

        var citas = Ids(c, tx, "SELECT id, paciente_id FROM citas WHERE inicio >= @desde AND inicio < @hasta;", new { desde, hasta });
        var meses = Ids(c, tx, "SELECT id, paciente_id FROM meses_paciente WHERE mes = @clave;", new { clave });
        var ordenes = Ids(c, tx, "SELECT id, paciente_id FROM ordenes WHERE mes = @clave;", new { clave });
        var importaciones = c.Query<long>(
            "SELECT id FROM importaciones WHERE tipo = 'CALENDARIO' AND desde >= @desde AND hasta < @hasta;", new { desde, hasta }, tx).ToList();
        var altas = Ids(c, tx, "SELECT id, paciente_id FROM ciclos WHERE fecha_alta >= @d AND fecha_alta < @h;",
                        new { d = mes.ToString("yyyy-MM-dd"), h = mes.AddMonths(1).ToString("yyyy-MM-dd") });
        var afectados = citas.Concat(meses).Concat(ordenes).Concat(altas).Select(x => x.PacienteId).ToHashSet();

        // Primero lo que apunta a otras tablas: meses → órdenes; luego citas y órdenes.
        Borrar(c, tx, "meses_paciente", meses.Select(x => x.Id));
        Borrar(c, tx, "citas", citas.Select(x => x.Id));
        var idsOrdenes = ordenes.Select(x => x.Id).ToList();
        c.Execute("UPDATE meses_paciente SET orden_id = NULL WHERE orden_id IN @idsOrdenes;", new { idsOrdenes }, tx);
        Borrar(c, tx, "ordenes", idsOrdenes);
        var idsAltas = altas.Select(x => x.Id).ToList();
        foreach (var tabla in new[] { "citas", "ordenes", "documentos", "meses_paciente" })
            c.Execute($"UPDATE {tabla} SET ciclo_id = NULL WHERE ciclo_id IN @idsAltas;", new { idsAltas }, tx);
        Borrar(c, tx, "ciclos", idsAltas);
        c.Execute("DELETE FROM importaciones WHERE id IN @importaciones;", new { importaciones }, tx);

        // Pacientes que solo existían por este mes.
        var huerfanos = c.Query<long>("""
            SELECT p.id FROM pacientes p
            WHERE p.id IN @afectados
              AND NOT EXISTS (SELECT 1 FROM citas WHERE paciente_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM ordenes WHERE paciente_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM documentos WHERE paciente_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM meses_paciente WHERE paciente_id = p.id)
              AND NOT EXISTS (SELECT 1 FROM ciclos WHERE paciente_id = p.id);
            """, new { afectados }, tx).ToList();
        Borrar(c, tx, "pacientes", huerfanos);

        var resumen = new ResumenBorradoMes(mes, citas.Count, meses.Count, ordenes.Count, huerfanos.Count, importaciones.Count, altas.Count);
        if (!resumen.Vacio)
            RegistroCambios.Registrar(c, tx, autor, "meses", 0, null, null,
                $"Se borró {FormatoFecha.MesAnio(mes).ToLowerInvariant()}: {resumen.Texto()}");

        if (simular) tx.Rollback(); else tx.Commit();
        return resumen;
    }

    private sealed record Fila(long Id, long PacienteId);

    private static List<Fila> Ids(IDbConnection c, IDbTransaction tx, string sql, object parametros) =>
        c.Query<Fila>(sql, parametros, tx).ToList();

    /// <summary>Borra las filas y su historial de cambios. <paramref name="tabla"/> sale siempre de este archivo.</summary>
    private static void Borrar(IDbConnection c, IDbTransaction tx, string tabla, IEnumerable<long> ids)
    {
        var lista = ids.ToList();
        if (lista.Count == 0) return;
        foreach (var lote in lista.Chunk(500))
        {
            c.Execute($"DELETE FROM {tabla} WHERE id IN @lote;", new { lote }, tx);
            c.Execute("DELETE FROM cambios WHERE entidad = @tabla AND entidad_id IN @lote;", new { tabla, lote }, tx);
        }
    }
}

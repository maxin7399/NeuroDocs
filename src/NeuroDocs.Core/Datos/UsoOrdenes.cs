using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Una orden de cobro que pasó a usarse en otro mes.</summary>
public sealed record OrdenUsada(long PacienteId, string Paciente, OrdenGuardada Orden, DateOnly Mes);

/// <summary>
/// Órdenes de cobro sin usar: una orden de un mes en que el paciente no tuvo citas sirve para un mes siguiente
/// (decisión del profesional, 4 de diciembre de 2026). El mes de una orden sale de su expedición, no del nombre del
/// archivo; si un mes con citas no tiene orden, se usa la disponible más reciente, se avisa de qué mes es y su archivo
/// pasa a llamarse con el mes en que se usa.
/// </summary>
public sealed class UsoOrdenes(BaseDatos baseDatos, CarpetaDocumentos carpeta)
{
    /// <summary>
    /// Órdenes de cobro que se pueden usar en <paramref name="mes"/>: no están en historial, son de un mes anterior (o
    /// sin mes), no se expidieron después de ese mes y el paciente no tuvo citas en su mes. La más reciente primero.
    /// </summary>
    public IReadOnlyList<OrdenGuardada> Disponibles(long pacienteId, DateOnly mes)
    {
        using var c = baseDatos.Abrir();
        return Disponibles(c, null, pacienteId, mes);
    }

    private static List<OrdenGuardada> Disponibles(System.Data.IDbConnection c, System.Data.IDbTransaction? tx, long pacienteId, DateOnly mes) =>
        c.Query<OrdenGuardada>($"""
            SELECT {OrdenGuardada.Columnas} FROM ordenes o
            WHERE o.paciente_id = @pacienteId AND o.tipo = 'COBRO' AND o.historial = 0
              AND (o.mes IS NULL OR o.mes < @clave)
              AND (o.fecha_orden IS NULL OR o.fecha_orden < @fin)
              AND NOT EXISTS (SELECT 1 FROM citas ci
                              WHERE ci.paciente_id = o.paciente_id AND ci.eliminada = 0 AND o.mes IS NOT NULL
                                AND COALESCE(ci.asistencia, ci.estado) <> 'CANCELADA' AND substr(ci.inicio, 1, 7) = o.mes)
            ORDER BY COALESCE(o.fecha_orden, o.mes) DESC, o.id DESC;
            """, new { pacienteId, clave = MesDeOrden.Clave(mes), fin = mes.AddMonths(1).ToString("yyyy-MM-dd") }, tx).ToList();

    /// <summary>
    /// A cada paciente con citas en <paramref name="mes"/> y sin orden de ese mes (ni congelado ni abandono) le asigna
    /// la orden disponible más reciente. Devuelve las que se pasaron, para avisar.
    /// </summary>
    public IReadOnlyList<OrdenUsada> AsignarDisponibles(DateOnly mes, AutorCambio autor)
    {
        string clave = MesDeOrden.Clave(mes);
        List<(long Id, string Nombre)> sinOrden;
        using (var c = baseDatos.Abrir())
        {
            sinOrden = c.Query<(long Id, string Nombre)>("""
                SELECT p.id, p.nombre FROM pacientes p
                WHERE EXISTS (SELECT 1 FROM citas ci WHERE ci.paciente_id = p.id AND ci.eliminada = 0
                                AND COALESCE(ci.asistencia, ci.estado) <> 'CANCELADA' AND substr(ci.inicio, 1, 7) = @clave)
                  AND NOT EXISTS (SELECT 1 FROM ordenes o WHERE o.paciente_id = p.id AND o.mes = @clave AND o.historial = 0)
                  AND NOT EXISTS (SELECT 1 FROM meses_paciente m WHERE m.paciente_id = p.id AND m.mes = @clave
                                    AND (m.congelado = 1 OR m.abandono = 1));
                """, new { clave }).ToList();
        }

        var usadas = new List<OrdenUsada>();
        foreach (var (id, nombre) in sinOrden)
        {
            if (Disponibles(id, mes).FirstOrDefault() is not { } orden) continue;
            if (Usar(orden.Id, mes, autor) is { } usada) usadas.Add(new OrdenUsada(id, nombre, usada, mes));
        }
        return usadas;
    }

    /// <summary>
    /// Usa la orden en <paramref name="mes"/>: guarda su mes propio, cambia su mes y renombra su archivo. Si el mes ya
    /// tenía otra orden de cobro, esa vuelve a su mes si venía de otro, o queda como historial. Devuelve la orden ya
    /// cambiada, o null si no existe.
    /// </summary>
    public OrdenGuardada? Usar(long ordenId, DateOnly mes, AutorCambio autor)
    {
        string clave = MesDeOrden.Clave(mes);
        var orden = Obtener(ordenId);
        if (orden is null) return null;
        if (orden.Mes == clave && orden.Historial == 0) return orden;

        using (var c = baseDatos.Abrir())
        using (var tx = c.BeginTransaction())
        {
            var otras = c.Query<OrdenGuardada>($"""
                SELECT {OrdenGuardada.Columnas} FROM ordenes
                WHERE paciente_id = @PacienteId AND tipo = 'COBRO' AND mes = @clave AND historial = 0 AND id <> @Id;
                """, new { orden.PacienteId, clave, orden.Id }, tx).ToList();
            foreach (var otra in otras)
            {
                if (otra.MesOriginal is { } propio && propio != clave)
                {
                    c.Execute("UPDATE ordenes SET mes = @propio, mes_original = NULL WHERE id = @Id;", new { propio, otra.Id }, tx);
                    RegistroCambios.Registrar(c, tx, autor, "ordenes", otra.Id, "mes", clave, propio);
                }
                else
                {
                    c.Execute("UPDATE ordenes SET historial = 1 WHERE id = @Id;", new { otra.Id }, tx);
                    RegistroCambios.Registrar(c, tx, autor, "ordenes", otra.Id, "historial", "0", "1");
                }
            }

            // Si vuelve a su propio mes, ya no hace falta recordar el original.
            string? original = (orden.MesOriginal ?? orden.Mes) == clave ? null : orden.MesOriginal ?? orden.Mes;
            c.Execute("UPDATE ordenes SET mes = @clave, mes_original = @original, historial = 0 WHERE id = @Id;",
                      new { clave, original, orden.Id }, tx);
            RegistroCambios.Registrar(c, tx, autor, "ordenes", orden.Id, "mes", orden.Mes, clave);
            tx.Commit();

            foreach (var otra in otras.Where(o => o.MesOriginal is { } p && p != clave))
                RenombrarArchivo(otra.Id, autor);
        }
        RenombrarArchivo(orden.Id, autor);
        return Obtener(ordenId);
    }

    /// <summary>Devuelve la orden a su mes propio (deshacer un «usar en otro mes»).</summary>
    public void Devolver(long ordenId, AutorCambio autor)
    {
        if (Obtener(ordenId) is not { MesOriginal: { } propio } orden) return;
        Usar(orden.Id, MesDeOrden.DesdeClave(propio), autor);
    }

    public OrdenGuardada? Obtener(long ordenId)
    {
        using var c = baseDatos.Abrir();
        return c.QuerySingleOrDefault<OrdenGuardada>($"SELECT {OrdenGuardada.Columnas} FROM ordenes WHERE id = @ordenId;", new { ordenId });
    }

    /// <summary>
    /// El PDF (y su Word) de la orden pasa a la carpeta y al nombre del mes en que se usa: «…OrdenCobroDiciembre2026».
    /// Si no se puede (archivo abierto, carpeta sin permiso), queda como estaba: la base ya tiene el mes correcto.
    /// </summary>
    private void RenombrarArchivo(long ordenId, AutorCambio autor)
    {
        if (Obtener(ordenId) is not { DocumentoId: { } documentoId, Mes: { } clave } orden) return;
        using var c = baseDatos.Abrir();
        var doc = c.QuerySingleOrDefault<(string? RutaPdf, string? RutaDocx)?>(
            "SELECT ruta_pdf, ruta_docx FROM documentos WHERE id = @documentoId;", new { documentoId });
        var paciente = new RegistroPacientes(baseDatos).Obtener(orden.PacienteId);
        if (doc is not { } d || paciente is null) return;

        var actuales = new[] { d.RutaPdf, d.RutaDocx }.Where(r => r is not null && carpeta.Existe(r)).Cast<string>().ToList();
        string nombre = CarpetaDocumentos.NombreCompacto(paciente.Nombre) + "OrdenCobro" +
                        FormatoFecha.NombreMes(MesDeOrden.DesdeClave(clave).Month) + clave[..4];
        try
        {
            if (actuales.Count > 0)
            {
                var nuevas = carpeta.Renombrar(actuales, paciente, clave, nombre);
                string? pdf = nuevas.FirstOrDefault(r => r.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ?? d.RutaPdf;
                string? docx = nuevas.FirstOrDefault(r => r.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) ?? d.RutaDocx;
                c.Execute("UPDATE documentos SET mes = @clave, ruta_pdf = @pdf, ruta_docx = @docx WHERE id = @documentoId;",
                          new { clave, pdf, docx, documentoId });
                RegistroCambios.Registrar(c, null, autor, "documentos", documentoId, "ruta_pdf", d.RutaPdf, pdf);
            }
            else
            {
                c.Execute("UPDATE documentos SET mes = @clave WHERE id = @documentoId;", new { clave, documentoId });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            c.Execute("UPDATE documentos SET mes = @clave WHERE id = @documentoId;", new { clave, documentoId });
        }
    }
}

using System.Data;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

public enum SolicitudOrden { SinSolicitar, EnTramite, Descargada }

/// <summary>Lo que el profesional decide o registra de un paciente en un mes (tabla <c>meses_paciente</c>).</summary>
public sealed record MesPaciente(
    long Id, long PacienteId, string Mes, long? CicloId, long? OrdenId, long Congelado,
    string? CopagoPagadoEn, string? CopagoComprobante, string SolicitudOrden, string? Observacion, long Abandono)
{
    public bool EstaCongelado => Congelado == 1;
    public bool Abandonado => Abandono == 1;
    public SolicitudOrden Solicitud => SolicitudOrden switch
    {
        "EN_TRAMITE" => Datos.SolicitudOrden.EnTramite,
        "DESCARGADA" => Datos.SolicitudOrden.Descargada,
        _ => Datos.SolicitudOrden.SinSolicitar,
    };
}

/// <summary>
/// Estado del mes de cada paciente: congelado, abandono, pago del copago y solicitud de la orden del mes siguiente.
/// La fila se crea al primer cambio; cada cambio queda en <c>cambios</c>.
/// </summary>
public sealed class RegistroMeses(BaseDatos baseDatos)
{
    internal const string Columnas =
        "id, paciente_id, mes, ciclo_id, orden_id, congelado, copago_pagado_en, copago_comprobante, solicitud_orden, observacion, abandono";

    public static string Codigo(SolicitudOrden s) => s switch
    {
        SolicitudOrden.EnTramite => "EN_TRAMITE",
        SolicitudOrden.Descargada => "DESCARGADA",
        _ => "SIN_SOLICITAR",
    };

    public MesPaciente? Obtener(long pacienteId, DateOnly mes)
    {
        using var c = baseDatos.Abrir();
        return c.QueryFirstOrDefault<MesPaciente>($"SELECT {Columnas} FROM meses_paciente WHERE paciente_id = @pacienteId AND mes = @clave;",
                                                  new { pacienteId, clave = MesDeOrden.Clave(mes) });
    }

    /// <summary>Todos los meses registrados de un paciente, del más antiguo al más reciente.</summary>
    public IReadOnlyList<MesPaciente> DelPaciente(long pacienteId)
    {
        using var c = baseDatos.Abrir();
        return c.Query<MesPaciente>($"SELECT {Columnas} FROM meses_paciente WHERE paciente_id = @pacienteId ORDER BY mes;",
                                    new { pacienteId }).ToList();
    }

    /// <summary>Congelar la orden del mes: no se cobra; sus citas se cobran con las del mes siguiente.</summary>
    public void Congelar(long pacienteId, DateOnly mes, bool congelado, AutorCambio autor) =>
        Cambiar(pacienteId, mes, autor, ("congelado", congelado ? 1L : 0L));

    /// <summary>El paciente dejó de venir: el mes no se cobra.</summary>
    public void MarcarAbandono(long pacienteId, DateOnly mes, bool abandono, AutorCambio autor) =>
        Cambiar(pacienteId, mes, autor, ("abandono", abandono ? 1L : 0L));

    /// <param name="fecha">Nula: deshace el pago.</param>
    /// <param name="comprobante">Nombre de quien pagó y últimos 4 dígitos.</param>
    public void RegistrarPagoCopago(long pacienteId, DateOnly mes, DateOnly? fecha, string? comprobante, AutorCambio autor) =>
        Cambiar(pacienteId, mes, autor,
                ("copago_pagado_en", fecha?.ToString("yyyy-MM-dd")),
                ("copago_comprobante", fecha is null || string.IsNullOrWhiteSpace(comprobante) ? null : comprobante.Trim()));

    public void CambiarSolicitud(long pacienteId, DateOnly mes, SolicitudOrden solicitud, AutorCambio autor) =>
        Cambiar(pacienteId, mes, autor, ("solicitud_orden", Codigo(solicitud)));

    public void CambiarObservacion(long pacienteId, DateOnly mes, string? observacion, AutorCambio autor) =>
        Cambiar(pacienteId, mes, autor, ("observacion", string.IsNullOrWhiteSpace(observacion) ? null : observacion.Trim()));

    private static readonly HashSet<string> Permitidas =
        ["congelado", "abandono", "copago_pagado_en", "copago_comprobante", "solicitud_orden", "observacion"];

    private void Cambiar(long pacienteId, DateOnly mes, AutorCambio autor, params (string Columna, object? Valor)[] cambios)
    {
        using var c = baseDatos.Abrir();
        using var tx = c.BeginTransaction();
        var fila = Asegurar(c, tx, pacienteId, MesDeOrden.Clave(mes));
        var actuales = (IDictionary<string, object?>)c.QuerySingle("SELECT * FROM meses_paciente WHERE id = @id;", new { id = fila }, tx);
        foreach (var (columna, valor) in cambios)
        {
            // columna sale de las llamadas de arriba, nunca del usuario.
            if (!Permitidas.Contains(columna)) throw new ArgumentException($"Columna no permitida: {columna}");
            var anterior = actuales[columna];
            if (Equals(anterior?.ToString(), valor?.ToString())) continue;
            c.Execute($"UPDATE meses_paciente SET {columna} = @valor, actualizado_en = strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime') WHERE id = @id;",
                      new { valor, id = fila }, tx);
            RegistroCambios.Registrar(c, tx, autor, "meses_paciente", fila, columna, anterior?.ToString(), valor?.ToString());
        }
        tx.Commit();
    }

    internal static long Asegurar(IDbConnection c, IDbTransaction tx, long pacienteId, string claveMes) =>
        c.ExecuteScalar<long>("""
            INSERT INTO meses_paciente (paciente_id, mes) VALUES (@pacienteId, @claveMes)
            ON CONFLICT (paciente_id, mes) DO UPDATE SET paciente_id = paciente_id
            RETURNING id;
            """, new { pacienteId, claveMes }, tx);
}

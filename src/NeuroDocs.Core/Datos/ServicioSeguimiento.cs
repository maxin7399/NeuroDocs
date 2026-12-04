using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Un paciente en el seguimiento del mes: sus datos, la orden, lo decidido y el cálculo del cobro.</summary>
public sealed record SeguimientoPaciente(
    long PacienteId, string Nombre, string Documento, string? Modalidad, string? Telefonos, string? TipoCopago,
    OrdenGuardada? Orden, MesPaciente? Estado, ResultadoSeguimiento Resultado, int EvolucionesPendientes, decimal ValorCopago,
    EstadoCiclo? Ciclo = null, string? Observacion = null, bool Consentimiento = true)
{
    public bool Exento => TipoCopago is null or "EXENTO";
    /// <summary>Tiene copago, el mes se cobra (o se cobrará) y no está registrado el pago.</summary>
    public bool CopagoPendiente => !Exento && Resultado.SeCobra && Estado?.CopagoPagadoEn is null;
    public SolicitudOrden Solicitud => Estado?.Solicitud ?? SolicitudOrden.SinSolicitar;
    /// <summary>Entra este mes: el de la sesión del plan, o el primero de un ciclo nuevo tras un alta.</summary>
    public bool Ingreso => Resultado.PrimerMes || Ciclo is { Ingreso: true };
    public bool Egreso => Ciclo is { Egreso: true };
}

/// <summary>El mes completo: pacientes, sesiones y total a cobrar.</summary>
public sealed record ResumenSeguimiento(
    DateOnly Mes, IReadOnlyList<SeguimientoPaciente> Pacientes, decimal ValorSesion)
{
    public int Unidades => Pacientes.Sum(p => p.Resultado.Unidades);
    public decimal Total => Unidades * ValorSesion;
    public int SeCobran => Pacientes.Count(p => p.Resultado.SeCobra);
    public int Nuevos => Pacientes.Count(p => p.Resultado.PrimerMes);
    public int EvolucionesPendientes => Pacientes.Sum(p => p.EvolucionesPendientes);
    public int CopagosPendientes => Pacientes.Count(p => p.CopagoPendiente);
    public int Ingresos => Pacientes.Count(p => p.Ingreso);
    public int Egresos => Pacientes.Count(p => p.Egreso);
    /// <summary>Pacientes del mes sin consentimiento informado (ni el documento ni la casilla CI del Excel).</summary>
    public IReadOnlyList<SeguimientoPaciente> SinConsentimiento => Pacientes.Where(p => !p.Consentimiento).ToList();
    public int SinOrden => Pacientes.Count(p => p.Orden is null && p.Resultado.Casillas.Any(c => c.Estado != EstadoSesion.Cancelada)
                                                && p.Estado is not { EstaCongelado: true } && p.Estado is not { Abandonado: true });
}

/// <summary>
/// Arma el cálculo de cada paciente del mes desde la base: citas (no eliminadas) del mes, orden de cobro del mes
/// (paquete = sus sesiones mensuales o el valor por defecto), mes congelado o abandono, y las citas del mes anterior
/// si ese mes se congeló. No guarda nada.
/// </summary>
public sealed class ServicioSeguimiento(BaseDatos baseDatos)
{
    private sealed record PacienteFila(long Id, string Nombre, string Documento, string TipoDocumento,
                                       string? Modalidad, string? Telefonos, string? TipoCopago, string? FechaInicio);

    public ResumenSeguimiento Calcular(DateOnly mes, DateTime ahora)
    {
        var parametros = new Parametros(baseDatos);
        decimal valorSesion = parametros.ObtenerNumero(Parametros.ValorSesion, 13902);
        int paqueteDefecto = (int)parametros.ObtenerNumero(Parametros.SesionesPorDefecto, 10);

        var anterior = mes.AddMonths(-1);
        string clave = MesDeOrden.Clave(mes), claveAnterior = MesDeOrden.Clave(anterior);
        var desde = mes.AddMonths(-1).ToDateTime(TimeOnly.MinValue);
        var inicioMes = mes.ToDateTime(TimeOnly.MinValue);
        var hasta = mes.AddMonths(1).ToDateTime(TimeOnly.MinValue);

        using var c = baseDatos.Abrir();
        var citas = c.Query<Cita>($"""
            SELECT {RegistroCitas.Columnas} FROM citas
            WHERE eliminada = 0 AND inicio >= @d AND inicio < @h ORDER BY inicio;
            """, new { d = RegistroCitas.Hora(desde), h = RegistroCitas.Hora(hasta) })
            .Select(x => (x.PacienteId, Cita: x.ParaSeguimiento()))
            .ToList();
        var meses = c.Query<MesPaciente>($"SELECT {RegistroMeses.Columnas} FROM meses_paciente WHERE mes IN (@clave, @claveAnterior);",
                                         new { clave, claveAnterior }).ToList();
        var estados = meses.Where(m => m.Mes == clave).ToDictionary(m => m.PacienteId);
        var congeladosAntes = meses.Where(m => m.Mes == claveAnterior && m.EstaCongelado).Select(m => m.PacienteId).ToHashSet();
        var ordenes = c.Query<OrdenGuardada>($"""
            SELECT {OrdenGuardada.Columnas}
            FROM ordenes WHERE mes = @clave AND historial = 0 ORDER BY tipo = 'COBRO' DESC, id DESC;
            """, new { clave }).GroupBy(o => o.PacienteId).ToDictionary(g => g.Key, g => g.First());
        var pendientes = c.Query<(long PacienteId, long N)>("""
            SELECT paciente_id, COUNT(*) FROM citas
            WHERE eliminada = 0 AND asistencia = 'ASISTIO' AND evolucion = 'PENDIENTE' AND inicio < @ahora GROUP BY paciente_id;
            """, new { ahora = RegistroCitas.Hora(ahora) }).ToDictionary(x => x.PacienteId, x => (int)x.N);

        var delMes = citas.Where(x => x.Cita.Inicio >= inicioMes).ToLookup(x => x.PacienteId, x => x.Cita);
        var delAnterior = citas.Where(x => x.Cita.Inicio < inicioMes).ToLookup(x => x.PacienteId, x => x.Cita);
        var ids = delMes.Select(g => g.Key).Concat(congeladosAntes.Where(id => delAnterior[id].Any())).Distinct().ToList();

        var pacientes = c.Query<PacienteFila>(
            "SELECT id, nombre, documento, tipo_documento, modalidad, telefonos, tipo_copago, fecha_inicio FROM pacientes WHERE id IN @ids;", new { ids })
            .ToDictionary(p => p.Id);

        // Ciclo de cada paciente: todas sus citas no canceladas, meses congelados, altas y meses autorizados.
        var todas = c.Query<(long PacienteId, string Inicio)>(
            "SELECT paciente_id, inicio FROM citas WHERE eliminada = 0 AND COALESCE(asistencia, estado) <> 'CANCELADA' AND paciente_id IN @ids;", new { ids })
            .ToLookup(x => x.PacienteId, x => DateTime.ParseExact(x.Inicio, RegistroCitas.FormatoHora, System.Globalization.CultureInfo.InvariantCulture));
        var congelados = c.Query<(long PacienteId, string Mes)>(
            "SELECT paciente_id, mes FROM meses_paciente WHERE congelado = 1 AND paciente_id IN @ids;", new { ids })
            .ToLookup(x => x.PacienteId, x => MesDeOrden.DesdeClave(x.Mes));
        var autorizados = c.Query<(long PacienteId, string Mes, long Meses)>(
            "SELECT paciente_id, mes, meses FROM ordenes WHERE meses IS NOT NULL AND mes IS NOT NULL AND paciente_id IN @ids;", new { ids })
            .ToLookup(x => x.PacienteId, x => new OrdenCiclo(MesDeOrden.DesdeClave(x.Mes), (int)x.Meses));
        var altas = new RegistroCiclos(baseDatos).Altas(ids);
        var conConsentimiento = c.Query<long>("""
            SELECT id FROM pacientes WHERE id IN @ids AND (consentimiento_excel = 1
                OR EXISTS (SELECT 1 FROM documentos d WHERE d.paciente_id = pacientes.id AND d.tipo = 'CONSENTIMIENTO'));
            """, new { ids }).ToHashSet();

        var lista = new List<SeguimientoPaciente>();
        foreach (long id in ids)
        {
            if (!pacientes.TryGetValue(id, out var p)) continue;
            ordenes.TryGetValue(id, out var orden);
            estados.TryGetValue(id, out var estado);
            var entrada = new EntradaSeguimiento(
                delMes[id].ToList(),
                Paquete: (int?)orden?.SesionesMes ?? paqueteDefecto,
                Congelado: estado?.EstaCongelado == true,
                Arrastradas: congeladosAntes.Contains(id) ? delAnterior[id].ToList() : null,
                TieneOrden: orden is not null,
                Abandono: estado?.Abandonado == true);
            lista.Add(new SeguimientoPaciente(id, p.Nombre, $"{p.TipoDocumento} {p.Documento}", p.Modalidad, p.Telefonos, p.TipoCopago,
                orden, estado, SeguimientoMes.Calcular(entrada, ahora), pendientes.GetValueOrDefault(id),
                parametros.ValorCopago(p.TipoCopago),
                CicloTratamiento.Calcular(mes, todas[id], congelados[id], altas[id], autorizados[id], Fecha(p.FechaInicio)),
                Observacion(mes, todas[id], estado?.EstaCongelado == true, congeladosAntes.Contains(id)),
                conConsentimiento.Contains(id)));
        }

        return new ResumenSeguimiento(mes, lista.OrderBy(x => x.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList(), valorSesion);
    }

    private static DateOnly? Fecha(string? texto) =>
        DateOnly.TryParseExact(texto, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                               System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Observación automática de una orden congelada, en el mes congelado y en el siguiente.</summary>
    private static string? Observacion(DateOnly mes, IEnumerable<DateTime> citas, bool congelado, bool congeladoAntes)
    {
        if (!congelado && !congeladoAntes) return null;
        var mesCongelado = congelado ? mes : mes.AddMonths(-1);
        int En(DateOnly m) => citas.Count(c => c.Year == m.Year && c.Month == m.Month);
        return CicloTratamiento.ObservacionCongelado(mesCongelado, En(mesCongelado), En(mesCongelado.AddMonths(1)));
    }
}

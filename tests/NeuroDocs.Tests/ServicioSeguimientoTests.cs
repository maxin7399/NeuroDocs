using ClosedXML.Excel;
using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>El seguimiento del mes armado desde la base: citas, orden, congelado, abandono y copago.</summary>
public class ServicioSeguimientoTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroCitas _citas;
    private readonly RegistroMeses _meses;
    private readonly ServicioSeguimiento _servicio;
    private static readonly DateOnly Noviembre = new(2026, 11, 1), Diciembre = new(2026, 12, 1);
    private static readonly DateTime FinDeNoviembre = new(2026, 12, 1), FinDeDiciembre = new(2027, 1, 1);

    public ServicioSeguimientoTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _citas = new RegistroCitas(_bd);
        _meses = new RegistroMeses(_bd);
        _servicio = new ServicioSeguimiento(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";

    private static string Evento(string uid, int mes, int dia, string titulo = Laura, int minutos = 60) =>
        $"UID:{uid}\nDTSTART;TZID=America/Bogota:2026{mes:00}{dia:00}T090000\n" +
        $"DTEND;TZID=America/Bogota:2026{mes:00}{dia:00}T{9 + minutos / 60:00}{minutos % 60:00}00\nSUMMARY:{titulo}";

    private void Importar(params string[] eventos) =>
        _citas.Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" +
            string.Concat(eventos.Select(e => "BEGIN:VEVENT\r\n" + e.Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"),
            null, AutorCambio.Importacion, new DateTime(2026, 11, 1));

    private long Paciente()
    {
        using var c = _bd.Abrir();
        return c.ExecuteScalar<long>("SELECT id FROM pacientes;");
    }

    private void Orden(DateOnly mes, int? sesiones = null, string copago = "EXENTO")
    {
        using var c = _bd.Abrir();
        c.Execute("INSERT INTO ordenes (paciente_id, tipo, numero, mes, sesiones_mes) VALUES (@id, 'COBRO', @numero, @mes, @sesiones);",
                  new { id = Paciente(), numero = $"2696-{mes.Month:000000000}", mes = MesDeOrden.Clave(mes), sesiones });
        c.Execute("UPDATE pacientes SET tipo_copago = @copago;", new { copago });
    }

    [Fact]
    public void ConOrden_SeCobraElPaquete()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10), Evento("c", 11, 17), Evento("d", 11, 24), Evento("e", 11, 28));
        Orden(Noviembre);

        var r = _servicio.Calcular(Noviembre, FinDeNoviembre);

        var p = Assert.Single(r.Pacientes);
        Assert.Equal("CC 1234567890", p.Documento);
        Assert.Equal(10, r.Unidades);
        Assert.Equal(139020m, r.Total);
        Assert.Equal(0, r.SinOrden);
    }

    [Fact]
    public void OrdenDe8Sesiones()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10), Evento("c", 11, 17), Evento("d", 11, 24), Evento("e", 11, 28));
        Orden(Noviembre, sesiones: 8);

        Assert.Equal(8, _servicio.Calcular(Noviembre, FinDeNoviembre).Unidades);
    }

    [Fact]
    public void SinOrden_NoSeCobra_YSeCuenta()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10));

        var r = _servicio.Calcular(Noviembre, FinDeNoviembre);

        Assert.Equal(0, r.Unidades);
        Assert.Equal(1, r.SinOrden);
    }

    [Fact]
    public void Abandono_NoSeCobra()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10), Evento("c", 11, 17));
        Orden(Noviembre);
        _meses.MarcarAbandono(Paciente(), Noviembre, true, AutorCambio.Usuario);

        var r = _servicio.Calcular(Noviembre, FinDeNoviembre);

        Assert.Equal(0, r.Unidades);
        Assert.Equal(0, r.SinOrden);
        Assert.True(_meses.Obtener(Paciente(), Noviembre)!.Abandonado);
    }

    [Fact]
    public void Congelado_SeCobraConElMesSiguiente()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10), Evento("c", 12, 1), Evento("d", 12, 8), Evento("e", 12, 15));
        Orden(Noviembre);
        Orden(Diciembre);
        _meses.Congelar(Paciente(), Noviembre, true, AutorCambio.Usuario);

        Assert.Equal(0, _servicio.Calcular(Noviembre, FinDeNoviembre).Unidades);
        var dic = Assert.Single(_servicio.Calcular(Diciembre, FinDeDiciembre).Pacientes);
        Assert.Equal(10, dic.Resultado.Unidades);
        Assert.Equal(4, dic.Resultado.UnidadesArrastradas);
    }

    [Fact]
    public void Copago_PendienteHastaRegistrarElPago()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10));
        Orden(Noviembre, copago: "11.5");

        var antes = Assert.Single(_servicio.Calcular(Noviembre, FinDeNoviembre).Pacientes);
        Assert.True(antes.CopagoPendiente);
        Assert.Equal(53300m, antes.ValorCopago);

        _meses.RegistrarPagoCopago(Paciente(), Noviembre, new DateOnly(2026, 11, 2), "Laura Pérez 1234", AutorCambio.Usuario);
        var despues = Assert.Single(_servicio.Calcular(Noviembre, FinDeNoviembre).Pacientes);
        Assert.False(despues.CopagoPendiente);
        Assert.Equal("Laura Pérez 1234", despues.Estado!.CopagoComprobante);
    }

    [Fact]
    public void Solicitud_YEvolucionesPendientes()
    {
        Importar(Evento("a", 11, 3), Evento("b", 11, 10)); // importado el 1 de noviembre: las dos nacen pendientes
        // La evolución se pide de las sesiones con la asistencia marcada (Excel o app).
        foreach (var cita in _citas.Entre(new(2026, 11, 1), new(2026, 12, 1)))
            _citas.MarcarAsistencia(cita.Id, EstadoCita.Normal, AutorCambio.Usuario);
        _meses.CambiarSolicitud(Paciente(), Noviembre, SolicitudOrden.EnTramite, AutorCambio.Usuario);

        var r = _servicio.Calcular(Noviembre, FinDeNoviembre);

        Assert.Equal(SolicitudOrden.EnTramite, r.Pacientes[0].Solicitud);
        Assert.Equal(2, r.EvolucionesPendientes);
    }

    // ───────────── Noviembre real, de punta a punta por la base ─────────────

    private const string ExcelReal = "../base de seguimiento/PX_CNDC_YIL_NOVIEMBRE_REPARADO.xlsx";
    private const string Relacion = "../base de seguimiento/3. RELACION CUENTA DE COBRO DE NOVIEMBRE 2026 - YILMAR DE JESUS ALFARO DE MOYA.xlsx";

    /// <summary>
    /// Calendario y Excel importados a la base, más lo que el profesional decidió (respuestas del 2 de diciembre):
    /// dos órdenes de 8 sesiones; una orden que en el Excel seguía pendiente; de los pacientes con citas y fuera de la relación, uno sin orden, uno que abandonó
    /// y una que congeló noviembre (vuelve en diciembre). Solo totales.
    /// </summary>
    [FactConMuestra(Relacion)]
    public void Noviembre_PorLaBase_448Sesiones()
    {
        if (!File.Exists(Muestras.Ruta(LectorCalendarioTests.CalendarioReal)) || !File.Exists(Muestras.Ruta(ExcelReal))) return;
        _citas.Importar(LectorCalendario.Leer(Muestras.Ruta(LectorCalendarioTests.CalendarioReal)), null, AutorCambio.Importacion, new DateTime(2026, 12, 2));
        var avisos = new List<string>();
        new ImportadorExcelSeguimiento(_bd).Importar(ImportadorExcelSeguimiento.Leer(Muestras.Ruta(ExcelReal), Noviembre, avisos), Noviembre, AutorCambio.Importacion);

        // Sesiones de cada fila de la relación, por nombre normalizado.
        using var libro = new XLWorkbook(Muestras.Ruta(Relacion));
        var relacion = libro.Worksheet(1).RowsUsed().Where(f => f.Cell(1).TryGetValue(out int _) && !f.Cell(2).IsEmpty())
            .Select(f => (Nombre: TextoUtil.Normalizar(f.Cell(2).GetString()),
                          Sesiones: Enumerable.Range(4, 31).Sum(i => f.Cell(i).TryGetValue(out int u) ? u : 0)))
            .ToList();
        int? EnRelacion(string nombre) =>
            relacion.Where(r => TextoUtil.Normalizar(nombre).Contains(r.Nombre[..Math.Min(15, r.Nombre.Length)])).Select(r => (int?)r.Sesiones).FirstOrDefault();

        var antes = _servicio.Calcular(Noviembre, new DateTime(2026, 12, 2));
        var ordenes = new RegistroOrdenes(_bd);
        foreach (var p in antes.Pacientes)
        {
            int? sesiones = EnRelacion(p.Nombre);
            if (sesiones is not null && p.Orden is null)
            {
                // Cobrado en la relación, pero en el Excel la orden seguía pendiente: llegó después (él cargaría el PDF).
                using var c = _bd.Abrir();
                c.Execute("INSERT INTO ordenes (paciente_id, tipo, mes) VALUES (@id, 'COBRO', '2026-11');", new { id = p.PacienteId });
            }
            if (sesiones is <= 8 && p.Orden is not null) ordenes.CambiarSesionesMes(p.Orden.Id, 8, AutorCambio.Usuario);
            if (sesiones is null && p.Orden is not null)
            {
                using var c = _bd.Abrir();
                bool vuelveEnDiciembre = c.ExecuteScalar<long>("SELECT COUNT(*) FROM citas WHERE paciente_id = @id AND inicio >= '2026-12';", new { id = p.PacienteId }) > 0;
                if (vuelveEnDiciembre) _meses.Congelar(p.PacienteId, Noviembre, true, AutorCambio.Usuario);
                else _meses.MarcarAbandono(p.PacienteId, Noviembre, true, AutorCambio.Usuario);
            }
        }

        var r = _servicio.Calcular(Noviembre, new DateTime(2026, 12, 2));
        Assert.Equal(49, r.Pacientes.Count); // 46 de la relación y los 3 que no se cobraron
        Assert.Equal(1, r.SinOrden);
        Assert.Equal(1, r.Pacientes.Count(p => p.Estado?.EstaCongelado == true));
        Assert.Equal(1, r.Pacientes.Count(p => p.Estado?.Abandonado == true));
        Assert.All(r.Pacientes.Where(p => EnRelacion(p.Nombre) is not null), p => Assert.Equal(EnRelacion(p.Nombre), p.Resultado.Unidades));
        Assert.Equal(448, r.Unidades);
        Assert.Equal(6228096m, r.Total);
    }
}

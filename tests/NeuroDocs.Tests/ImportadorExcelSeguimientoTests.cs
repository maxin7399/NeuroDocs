using ClosedXML.Excel;
using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Importación única del Excel de seguimiento que el profesional llevaba a mano.</summary>
public class ImportadorExcelSeguimientoTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroPacientes _pacientes;
    private readonly ImportadorExcelSeguimiento _importador;
    private static readonly DateOnly Noviembre = new(2026, 11, 1);

    public ImportadorExcelSeguimientoTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _pacientes = new RegistroPacientes(_bd);
        _importador = new ImportadorExcelSeguimiento(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private static readonly string[] Encabezado =
    [
        "No", "NOMBRE PACIENTE", "CC", "TI", "ESTADO ORDEN", "PLAN REHA", "CI", "S1", "S2", "S3", "S4", "S5", "TOTAL ASIST.",
        "ESTADO MES", "INFORME FINAL", "FECHA DE INICIO ", "TELÉFONO", "WHATSAPP", "EDAD", "COPAGO", "PAGO COPAGO",
        "MODALIDAD ATENCIÓN", "SOLICITUD ORD REHA", "ORDEN No.", "CANTIDAD", "CIE 10", "DIAGNÓSTICO (CIE-10)",
    ];

    /// <summary>Un libro con la forma del real: título arriba, encabezado en la fila 6, hoja «NOVIEMBRE».</summary>
    private string Libro(params object?[][] filas)
    {
        string ruta = _carpeta.Archivo("seguimiento.xlsx");
        using var libro = new XLWorkbook();
        var hoja = libro.AddWorksheet("NOVIEMBRE");
        hoja.Cell(1, 1).Value = "SEGUIMIENTO DE PACIENTES";
        for (int i = 0; i < Encabezado.Length; i++) hoja.Cell(6, i + 1).Value = Encabezado[i];
        for (int f = 0; f < filas.Length; f++)
            for (int i = 0; i < filas[f].Length; i++)
                hoja.Cell(7 + f, i + 1).Value = filas[f][i] switch
                {
                    null => Blank.Value,
                    int n => n,
                    long n => n,
                    DateTime d => d,
                    var o => o.ToString(),
                };
        libro.AddWorksheet("FICHA INDIVIDUAL");
        libro.SaveAs(ruta);
        return ruta;
    }

    private static object?[] Fila(string nombre, long? cc, long? ti = null, string estadoOrden = "EN ORDEN", object? fechaInicio = null,
                                  object? telefono = null, int? edad = 48, string copago = "Exento", string? pago = "✓",
                                  string modalidad = "VIRTUAL", string? solicitud = "EN TRAMITE", string? orden = "2696-000000001",
                                  string cantidad = "3 MESES", string? cie = "F067", string? dx = "TRASTORNO COGNOSCITIVO LEVE") =>
        [1, nombre, cc, ti, estadoOrden, "✓", null, "✓", "✓", "✗", "✓", null, 3, "EN CURSO", "NO",
         fechaInicio ?? new DateTime(2026, 9, 2), telefono ?? 3000000000L, "📱 Abrir Chat", edad, copago, pago,
         modalidad, solicitud, orden, cantidad, cie, dx];

    private ResumenExcel Importar(string ruta, bool simular = false)
    {
        var avisos = new List<string>();
        var filas = ImportadorExcelSeguimiento.Leer(ruta, Noviembre, avisos);
        return _importador.Importar(filas, Noviembre, AutorCambio.Importacion, avisos, simular);
    }

    [Fact]
    public void Lee_LaHojaDelMes_ConEncabezadoMasAbajo()
    {
        var avisos = new List<string>();
        var filas = ImportadorExcelSeguimiento.Leer(Libro(
            Fila("LAURA PEREZ RIOS", 1234567890, fechaInicio: "10/09/2026", telefono: "300 111 2233 - 3014445566", copago: "11.5%"),
            Fila("SOFIA MARTINEZ GOMEZ", null, ti: 1098765432, edad: 12, orden: " 2696-000000002", cantidad: "12 MESES ")), Noviembre, avisos);

        Assert.Empty(avisos);
        Assert.Equal(2, filas.Count);
        var laura = filas[0];
        Assert.Equal(new DocumentoIdentidad("CC", "1234567890"), laura.Documento);
        Assert.Equal("2026-09-10", laura.Valores[ColumnasPaciente.FechaInicio]); // texto dd/MM/aaaa
        Assert.Equal("3001112233 / 3014445566", laura.Valores[ColumnasPaciente.Telefonos]);
        Assert.Equal("48 años", laura.Valores[ColumnasPaciente.Edad]);
        Assert.Equal("Trastorno cognoscitivo leve", laura.Valores[ColumnasPaciente.Diagnostico]);
        Assert.Equal("EN_TRAMITE", laura.SolicitudOrden);
        Assert.True(laura.CopagoPagado);

        var sofia = filas[1];
        Assert.Equal(new DocumentoIdentidad("TI", "1098765432"), sofia.Documento);
        Assert.Equal("2026-09-02", sofia.Valores[ColumnasPaciente.FechaInicio]); // fecha de Excel
        Assert.Equal("2696-000000002", sofia.NumeroOrden);
        Assert.Equal(12, sofia.Meses);
    }

    [Theory]
    [InlineData("3001112233", "3001112233")]
    [InlineData("300 111 2233", "3001112233")]
    [InlineData("3001112233 - 3014445566", "3001112233 / 3014445566")]
    [InlineData("3001112233 3014445566", "3001112233 / 3014445566")]
    [InlineData(" 3001112233-3014445566", "3001112233 / 3014445566")]
    [InlineData("3001112233- 6053334444", "3001112233 / 6053334444")]
    [InlineData("", null)]
    public void Telefonos(string texto, string? esperado) => Assert.Equal(esperado, ImportadorExcelSeguimiento.Telefonos(texto));

    [Fact]
    public void SinDocumento_NoSeImportaYAvisa()
    {
        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", null)));

        Assert.Equal(0, r.Filas);
        Assert.Contains(r.Avisos, a => a.Contains("sin documento"));
    }

    [Fact]
    public void PacienteNuevo_ConOrdenYEstadoDelMes()
    {
        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890, copago: "11.5%")));

        Assert.Single(r.PacientesNuevos);
        Assert.Equal(1, r.OrdenesNuevas);
        var laura = _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        Assert.Equal("11.5", laura[ColumnasPaciente.TipoCopago]);
        Assert.Equal("VIRTUAL", laura[ColumnasPaciente.Modalidad]);
        Assert.Equal("F067", laura[ColumnasPaciente.Cie10]);

        using var c = _bd.Abrir();
        var orden = c.QuerySingle<(string Numero, string Mes, long Meses)>("SELECT numero, mes, meses FROM ordenes;");
        Assert.Equal(("2696-000000001", "2026-11", 3L), orden);
        var mes = c.QuerySingle<(string Solicitud, string? Pagado, long? OrdenId)>("SELECT solicitud_orden, copago_pagado_en, orden_id FROM meses_paciente;");
        Assert.Equal("EN_TRAMITE", mes.Solicitud);
        Assert.NotNull(mes.Pagado);
        Assert.NotNull(mes.OrdenId);
    }

    [Fact]
    public void Exento_NoMarcaCopagoPagado_YOrdenPendienteNoSeRegistra()
    {
        Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890, estadoOrden: "PENDIENTE")));

        using var c = _bd.Abrir();
        Assert.Equal(0, c.ExecuteScalar<long>("SELECT COUNT(*) FROM ordenes;"));
        Assert.Null(c.ExecuteScalar<string?>("SELECT copago_pagado_en FROM meses_paciente;"));
    }

    [Fact]
    public void PacienteDelCalendario_SeCompleta_YLasDiferenciasNoSePisan()
    {
        _pacientes.Registrar(new DocumentoIdentidad("CC", "1234567890"),
            new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Laura Perez Rios", [ColumnasPaciente.Edad] = "47 años" },
            AutorCambio.Importacion);

        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890)));

        Assert.Empty(r.PacientesNuevos);
        Assert.True(r.Completados >= 5); // teléfono, fecha de inicio, modalidad, copago, CIE-10, diagnóstico
        var (_, _, difs) = Assert.Single(r.Diferencias);
        Assert.Equal(ColumnasPaciente.Edad, Assert.Single(difs).Columna);
        Assert.Equal("47 años", _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))![ColumnasPaciente.Edad]);
        Assert.Equal("Laura Perez Rios", _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))![ColumnasPaciente.Nombre]);
    }

    [Fact]
    public void ImportarDosVeces_NoDuplicaOrdenes()
    {
        string ruta = Libro(Fila("LAURA PEREZ RIOS", 1234567890));
        Importar(ruta);
        var r = Importar(ruta);

        Assert.Equal(0, r.OrdenesNuevas);
        Assert.Empty(r.Diferencias);
        using var c = _bd.Abrir();
        Assert.Equal(1, c.ExecuteScalar<long>("SELECT COUNT(*) FROM ordenes;"));
        Assert.Equal(1, c.ExecuteScalar<long>("SELECT COUNT(*) FROM meses_paciente;"));
    }

    [Fact]
    public void OrdenDeOtroPaciente_Avisa()
    {
        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890), Fila("SOFIA MARTINEZ GOMEZ", 22333444)));

        Assert.Equal(1, r.OrdenesNuevas);
        Assert.Contains(r.Avisos, a => a.Contains("otro paciente"));
    }

    [Fact]
    public void VistaPrevia_NoGuarda()
    {
        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890)), simular: true);

        Assert.Single(r.PacientesNuevos);
        Assert.Null(_pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890")));
    }

    // ───────────── Asistencia: columnas S1…S5 ─────────────

    private const string LauraCal = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";

    private void Calendario(params (string Uid, int Dia, string Titulo)[] eventos) =>
        new RegistroCitas(_bd).Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" + string.Concat(eventos.Select(e =>
            $"BEGIN:VEVENT\r\nUID:{e.Uid}\r\nDTSTART;TZID=America/Bogota:202611{e.Dia:00}T090000\r\n" +
            $"DTEND;TZID=America/Bogota:202611{e.Dia:00}T100000\r\nSUMMARY:{e.Titulo}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"),
            null, AutorCambio.Importacion, new DateTime(2026, 12, 1));

    [Fact]
    public void LasColumnasS_MarcanLaAsistencia_YLoQueNoCoincideQuedaPorRevisar()
    {
        // Excel: S1 ✓, S2 ✓, S3 ✗, S4 ✓. El calendario dice «no asistió» en la segunda y en la app se marcó la cuarta.
        Calendario(("a", 3, LauraCal), ("b", 10, "NO ASISTIO " + LauraCal), ("c", 17, LauraCal), ("d", 24, LauraCal));
        var citas = new RegistroCitas(_bd);
        long cuarta = citas.Entre(new(2026, 11, 24), new(2026, 11, 25)).Single().Id;
        citas.MarcarAsistencia(cuarta, EstadoCita.NoAsistio, AutorCambio.Usuario);

        var fila = Fila("LAURA PEREZ RIOS", 1234567890);
        fila[6] = "✓"; // consentimiento firmado
        var r = Importar(Libro(fila));

        var marcadas = citas.Entre(new(2026, 11, 1), new(2026, 12, 1));
        Assert.Equal([EstadoCita.Normal, null, EstadoCita.NoAsistio, EstadoCita.NoAsistio], marcadas.Select(c => c.Marcada));
        Assert.Equal(OrigenAsistencia.Excel, marcadas[0].Origen);
        Assert.Equal(OrigenAsistencia.App, marcadas[3].Origen); // lo de la app no se pisa
        Assert.Equal(2, r.AsistenciasMarcadas);
        Assert.Equal(2, r.AsistenciasPorRevisar);

        var revisar = citas.PorRevisar(new(2026, 11, 1), new(2026, 12, 1));
        Assert.Equal([RevisionAsistencia.Excel, RevisionAsistencia.Calendario], revisar[0].Revision.Opciones.Select(o => o.Fuente));
        Assert.Contains(revisar[1].Revision.Opciones, o => o.Fuente == RevisionAsistencia.App);
        Assert.True(_pacientes.Todos().Single().ConsentimientoExcel);
    }

    [Fact]
    public void ExcelSinCitas_NoInventaAsistencias_YAvisa()
    {
        Calendario(("a", 3, LauraCal));

        var r = Importar(Libro(Fila("LAURA PEREZ RIOS", 1234567890)));

        Assert.Equal(1, r.AsistenciasMarcadas);
        Assert.Contains(r.Avisos, a => a.Contains("no tienen cita"));
    }

    // ───────────── Excel real (fuera de git) ─────────────

    private const string ExcelReal = "../base de seguimiento/PX_CNDC_YIL_NOVIEMBRE_REPARADO.xlsx";

    /// <summary>Solo totales: con el calendario ya importado, el Excel completa fichas y registra las órdenes del mes.</summary>
    [FactConMuestra(ExcelReal)]
    public void ExcelReal_SeImportaSobreElCalendario()
    {
        if (File.Exists(Muestras.Ruta(LectorCalendarioTests.CalendarioReal)))
            new RegistroCitas(_bd).Importar(LectorCalendario.Leer(Muestras.Ruta(LectorCalendarioTests.CalendarioReal)), null,
                                            AutorCambio.Importacion, new DateTime(2026, 12, 2));

        var avisos = new List<string>();
        var filas = ImportadorExcelSeguimiento.Leer(Muestras.Ruta(ExcelReal), Noviembre, avisos);
        var r = _importador.Importar(filas, Noviembre, AutorCambio.Importacion, avisos);

        Assert.Equal(53, filas.Count);                    // 54 filas con datos, una sin nombre
        Assert.All(filas, f => Assert.NotNull(f.Documento));
        // Lo único que puede avisar: marcas S del Excel sin cita en el calendario (el calendario no tiene todo).
        Assert.All(r.Avisos, a => Assert.Contains("no tienen cita", a));
        Assert.True(r.OrdenesNuevas >= 50, $"Órdenes nuevas: {r.OrdenesNuevas}");
        Assert.Equal(53, filas.Count(f => f.Valores[ColumnasPaciente.Telefonos] is not null));
    }
}

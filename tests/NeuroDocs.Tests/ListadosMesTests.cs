using ClosedXML.Excel;
using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Listados del mes (egresos e ingresos, activos, menores, severos, agrupados) y su exportación.</summary>
public class ListadosMesTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly ListadosMes _listados;
    private static readonly DateOnly Nov = new(2026, 11, 1);
    private static readonly DateTime Ahora = new(2026, 12, 1);

    // Laura viene desde septiembre (3 meses autorizados: egresa en noviembre); Sofía, menor, empieza en noviembre
    // con la sesión del plan (30 min).
    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";
    private const string Sofia = @"SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432";

    public ListadosMesTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _listados = new ListadosMes(_bd);

        string Evento(string uid, int mes, int dia, string titulo, string fin = "100000") =>
            $"BEGIN:VEVENT\r\nUID:{uid}\r\nDTSTART;TZID=America/Bogota:2026{mes:00}{dia:00}T090000\r\n" +
            $"DTEND;TZID=America/Bogota:2026{mes:00}{dia:00}T{fin}\r\nSUMMARY:{titulo}\r\nEND:VEVENT\r\n";
        new RegistroCitas(_bd).Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" +
            Evento("l1", 9, 7, Laura) + Evento("l2", 10, 5, Laura) + Evento("l3", 11, 2, Laura) + Evento("l4", 11, 9, Laura) +
            Evento("s1", 11, 3, Sofia, "093000") + Evento("s2", 11, 10, Sofia) + "END:VCALENDAR\r\n"), // s1: sesión del plan, 30 min
            null, AutorCambio.Importacion, Ahora);

        using var c = _bd.Abrir();
        c.Execute("UPDATE pacientes SET cie10 = 'F067', diagnostico = 'Trastorno cognoscitivo leve', modalidad = 'PRESENCIAL', tipo_copago = '11.5' WHERE documento = '1234567890';");
        c.Execute("UPDATE pacientes SET cie10 = 'F03X', diagnostico = 'Demencia', modalidad = 'VIRTUAL', tipo_copago = 'EXENTO' WHERE documento = '1098765432';");
        c.Execute("INSERT INTO ordenes (paciente_id, tipo, numero, mes, meses) SELECT id, 'COBRO', 'N-1', '2026-09', 3 FROM pacientes WHERE documento = '1234567890';");
    }

    public void Dispose() => _carpeta.Dispose();

    private Listado Generar(TipoListado tipo) => _listados.Generar(tipo, Nov, Ahora);

    [Fact]
    public void EgresosEIngresos_ConLasColumnasDelCentro()
    {
        var l = Generar(TipoListado.EgresosIngresos);

        Assert.Equal("Egresos e ingresos — Noviembre 2026", l.Titulo);
        Assert.Equal(14, l.Columnas.Count);
        Assert.Equal(2, l.Filas.Count);
        Assert.Equal(["Ingreso", "Sofia Martinez Gomez"], l.Filas[0].Take(2));
        Assert.Equal("Sí", l.Filas[0][11]);                               // F03X: afectación severa
        var laura = l.Filas[1];
        Assert.Equal("Egreso (meses cumplidos)", laura[0]);
        Assert.Equal("07/09/2026", laura[6]);                            // fecha de inicio: la primera cita
        Assert.Equal("09/11/2026", laura[7]);                            // fecha de finalización: la última del mes
        Assert.Equal("3", laura[8]);
        Assert.Equal("11.5 % — pendiente", laura[12]);
    }

    [Fact]
    public void Menores_PorEdadOTarjetaDeIdentidad()
    {
        var l = Generar(TipoListado.Menores);

        var fila = Assert.Single(l.Filas);
        Assert.Equal("Sofia Martinez Gomez", fila[0]);
    }

    [Fact]
    public void AfectacionSevera_UsaLaListaDeConfiguracion()
    {
        Assert.Equal("Sofia Martinez Gomez", Assert.Single(Generar(TipoListado.AfectacionSevera).Filas)[1]);

        new Parametros(_bd).Guardar(Parametros.AfectacionSevera, "F067 | Leve, marcado a mano", AutorCambio.Usuario);

        Assert.Equal("Laura Perez Rios", Assert.Single(Generar(TipoListado.AfectacionSevera).Filas)[1]);
    }

    [Fact]
    public void PorCie10_UnaFilaPorPaciente_YElConteoEnElResumen()
    {
        var l = Generar(TipoListado.PorCie10);

        Assert.Equal(["CIE-10", "Descripción", "Nombre", "Documento", "Edad", "Teléfono", "Modalidad", "Diagnóstico", "Copago"], l.Columnas);
        Assert.Equal(2, l.Filas.Count);
        Assert.Equal(0, l.ColumnaGrupo);
        Assert.Equal(2, l.PacienteIds!.Distinct().Count());
        Assert.Equal(["CIE-10", "Descripción", "Pacientes"], l.Resumen!.Columnas);
        Assert.All(l.Resumen.Filas, f => Assert.Equal("1", f[2]));
    }

    [Fact]
    public void Activos_SinElQueAbandono()
    {
        using (var c = _bd.Abrir())
        {
            long sofia = c.ExecuteScalar<long>("SELECT id FROM pacientes WHERE documento = '1098765432';");
            new RegistroMeses(_bd).MarcarAbandono(sofia, Nov, true, AutorCambio.Usuario);
        }

        Assert.Equal("Laura Perez Rios", Assert.Single(Generar(TipoListado.Activos).Filas)[0]);
        Assert.Contains(Generar(TipoListado.EgresosIngresos).Filas, f => f[0] == "Egreso (abandono)" && f[1] == "Sofia Martinez Gomez");
    }

    [Fact]
    public void Excel_YTexto()
    {
        var l = Generar(TipoListado.EgresosIngresos);
        string ruta = _carpeta.Archivo("listado.xlsx");
        l.GuardarExcel(ruta);

        using var libro = new XLWorkbook(ruta);
        var hoja = libro.Worksheet(1);
        Assert.Equal(l.Titulo, hoja.Cell(1, 1).GetString());
        Assert.Equal("Movimiento", hoja.Cell(3, 1).GetString());
        Assert.Equal("Sofia Martinez Gomez", hoja.Cell(4, 2).GetString());

        var lineas = l.ComoTexto().TrimEnd().Split(Environment.NewLine);
        Assert.Equal(3, lineas.Length);
        Assert.StartsWith("Movimiento\tNombre\t", lineas[0]);
    }

    [Theory]
    [InlineData("48A", 48)]
    [InlineData("48 años", 48)]
    [InlineData(" 7", 7)]
    [InlineData("sin dato", null)]
    [InlineData(null, null)]
    public void Edad(string? texto, int? anios) => Assert.Equal(anios, ListadosMes.EdadEnAnios(texto));

    [Fact]
    public void ListaDeSeveros_SeLeeYSeEscribe()
    {
        var grupos = AfectacionSevera.Leer("F03 | Demencia\nG30\n\nbasura");
        Assert.Equal(["F03", "G30"], grupos.Select(g => g.Prefijo));
        Assert.Equal(grupos, AfectacionSevera.Leer(AfectacionSevera.Escribir(grupos)));
        Assert.Same(AfectacionSevera.PorDefecto, AfectacionSevera.Leer(""));
    }
}

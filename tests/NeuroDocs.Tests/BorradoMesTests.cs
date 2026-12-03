using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Borrar todo rastro de un mes sin tocar los demás.</summary>
public class BorradoMesTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroCitas _citas;
    private readonly RegistroPacientes _pacientes;
    private readonly BorradoMes _borrado;
    private static readonly DateOnly Noviembre = new(2026, 11, 1), Diciembre = new(2026, 12, 1);

    public BorradoMesTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _citas = new RegistroCitas(_bd);
        _pacientes = new RegistroPacientes(_bd);
        _borrado = new BorradoMes(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";
    private const string Sofia = @"SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432";

    private static string Evento(string uid, int mes, int dia, string titulo) =>
        $"UID:{uid}\nDTSTART;TZID=America/Bogota:2026{mes:00}{dia:00}T090000\nDTEND;TZID=America/Bogota:2026{mes:00}{dia:00}T100000\nSUMMARY:{titulo}";

    private ResumenImportacion Importar(params string[] eventos) =>
        _citas.Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" +
            string.Concat(eventos.Select(e => "BEGIN:VEVENT\r\n" + e.Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"),
            null, AutorCambio.Importacion, new DateTime(2026, 12, 15));

    private long Id(string numero) => _pacientes.ObtenerPorDocumento(new DocumentoIdentidad(numero.Length > 9 && numero.StartsWith("10") ? "TI" : "CC", numero))!.Id;

    private void Orden(long pacienteId, string mes)
    {
        using var c = _bd.Abrir();
        c.Execute("INSERT INTO ordenes (paciente_id, tipo, numero, mes) VALUES (@pacienteId, 'COBRO', @numero, @mes);",
                  new { pacienteId, numero = $"N-{pacienteId}-{mes}", mes });
    }

    private long Contar(string sql)
    {
        using var c = _bd.Abrir();
        return c.ExecuteScalar<long>(sql);
    }

    [Fact]
    public void BorraSoloElMes_YLosPacientesQueSoloEstabanEnEl()
    {
        Importar(Evento("l1", 11, 10, Laura));                          // Laura: noviembre
        Importar(Evento("l1", 11, 10, Laura), Evento("l2", 12, 1, Laura), Evento("s1", 12, 2, Sofia)); // y diciembre; Sofía solo diciembre
        long laura = Id("1234567890"), sofia = Id("1098765432");
        Orden(laura, "2026-11"); Orden(laura, "2026-12"); Orden(sofia, "2026-12");
        new RegistroMeses(_bd).Congelar(laura, Diciembre, true, AutorCambio.Usuario);
        var ana = _pacientes.Registrar(new DocumentoIdentidad("CC", "11111111"),
            new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Ana Torres" }, AutorCambio.Usuario); // nueva, sin citas

        var conteo = _borrado.Contar(Diciembre);
        Assert.Equal(new ResumenBorradoMes(Diciembre, Citas: 2, Meses: 1, Ordenes: 2, Pacientes: 1, Importaciones: 0), conteo);
        Assert.Equal(3, _citas.Entre(new(2026, 11, 1), new(2027, 1, 1)).Count); // contar no borra

        var r = _borrado.Borrar(Diciembre, AutorCambio.Usuario);

        Assert.Equal(conteo, r);
        Assert.Single(_citas.Entre(new(2026, 11, 1), new(2027, 1, 1)));          // queda la de noviembre
        Assert.Equal(1, Contar("SELECT COUNT(*) FROM ordenes;"));                // la de noviembre
        Assert.Equal(0, Contar("SELECT COUNT(*) FROM meses_paciente;"));
        Assert.Null(_pacientes.ObtenerPorDocumento(new DocumentoIdentidad("TI", "1098765432"))); // Sofía solo estaba en diciembre
        Assert.NotNull(_pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890")));
        Assert.NotNull(_pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "11111111")));  // nunca tuvo nada del mes
        Assert.Equal(0, Contar($"SELECT COUNT(*) FROM cambios WHERE entidad = 'pacientes' AND entidad_id = {sofia};"));
        Assert.Equal(1, Contar("SELECT COUNT(*) FROM cambios WHERE entidad = 'meses' AND valor_nuevo LIKE 'Se borró diciembre 2026%';"));
        Assert.True(ana.Exito);
    }

    [Fact]
    public void ImportacionDeSoloEseMes_SeBorra_YLaSiguienteVuelveASerLaPrimera()
    {
        Importar(Evento("l2", 12, 1, Laura), Evento("l3", 12, 20, Laura));
        var r = _borrado.Borrar(Diciembre, AutorCambio.Usuario);

        Assert.Equal(1, r.Importaciones);
        Assert.True(Importar(Evento("l2", 12, 1, Laura)).PrimeraImportacion);
    }

    [Fact]
    public void MesSinNada_NoDejaRastro()
    {
        var r = _borrado.Borrar(Noviembre, AutorCambio.Usuario);

        Assert.True(r.Vacio);
        Assert.Equal(0, Contar("SELECT COUNT(*) FROM cambios;"));
    }
}

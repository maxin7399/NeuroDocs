using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Ciclo de tratamiento: mes del ciclo, ingreso, egreso por meses autorizados o por alta, y vuelta tras el alta.</summary>
public class CicloTratamientoTests
{
    private static readonly DateOnly Sep = new(2026, 9, 1), Oct = new(2026, 10, 1), Nov = new(2026, 11, 1), Dic = new(2026, 12, 1);

    private static DateTime[] Citas(params (int Mes, int Dia)[] fechas) =>
        fechas.Select(f => new DateTime(2026, f.Mes, f.Dia, 9, 0, 0)).ToArray();

    private static EstadoCiclo? Calcular(DateOnly mes, DateTime[] citas, DateOnly[]? congelados = null, DateOnly[]? altas = null,
                                         OrdenCiclo[]? ordenes = null, DateOnly? inicio = null) =>
        CicloTratamiento.Calcular(mes, citas, congelados ?? [], altas ?? [], ordenes ?? [], inicio);

    private static readonly DateTime[] TresMeses = Citas((9, 7), (9, 14), (10, 5), (10, 12), (11, 2), (11, 9));

    [Fact]
    public void PrimerMes_DelPrimerCiclo_NoEsIngresoPorSiSolo()
    {
        // El primer ingreso lo marca la sesión del plan (SeguimientoMes.PrimerMes): lo importado puede empezar a mitad.
        var e = Calcular(Sep, TresMeses, ordenes: [new(Sep, 3)])!;

        Assert.False(e.Ingreso);
        Assert.False(e.Egreso);
        Assert.Equal("Mes 1 de 3", e.Texto);
        Assert.Equal(new DateOnly(2026, 9, 7), e.Inicio);
    }

    [Fact]
    public void AlLlegarALosMesesAutorizados_EsEgreso()
    {
        var e = Calcular(Nov, TresMeses, ordenes: [new(Sep, 3)])!;

        Assert.True(e.Egreso);
        Assert.Equal("Cumplió los meses autorizados", e.MotivoEgreso);
        Assert.Equal(new DateOnly(2026, 11, 9), e.Fin);          // la última cita del mes
    }

    [Fact]
    public void MesCongelado_NoCuenta_YCorreElEgreso()
    {
        var citas = Citas((9, 7), (10, 5), (11, 2), (12, 7));
        Assert.Equal(2, Calcular(Nov, citas, congelados: [Oct], ordenes: [new(Sep, 3)])!.MesDelCiclo);
        Assert.False(Calcular(Nov, citas, congelados: [Oct], ordenes: [new(Sep, 3)])!.Egreso);
        Assert.True(Calcular(Dic, citas, congelados: [Oct], ordenes: [new(Sep, 3)])!.Egreso);
        Assert.False(Calcular(Oct, citas, congelados: [Oct], ordenes: [new(Sep, 3)])!.Egreso); // el congelado nunca es egreso
    }

    [Fact]
    public void LaOrdenMasReciente_DiceLosMesesAutorizados()
    {
        var e = Calcular(Nov, TresMeses, ordenes: [new(Sep, 3), new(Nov, 6)])!;

        Assert.False(e.Egreso);
        Assert.Equal("Mes 3 de 6", e.Texto);
    }

    [Fact]
    public void Alta_EsEgresoDeSuMes_YLuegoVuelveConOtroCiclo()
    {
        var citas = Citas((9, 7), (10, 5), (10, 19), (12, 1), (12, 3));
        DateOnly[] altas = [new(2026, 10, 19)];

        var octubre = Calcular(Oct, citas, altas: altas)!;
        Assert.True(octubre.Egreso);
        Assert.Equal("Alta", octubre.MotivoEgreso);
        Assert.Equal(new DateOnly(2026, 10, 19), octubre.Fin);

        Assert.Null(Calcular(Nov, citas, altas: altas));          // entre ciclos no está en tratamiento

        var diciembre = Calcular(Dic, citas, altas: altas, ordenes: [new(Sep, 3), new(Dic, 2)])!;
        Assert.True(diciembre.Ingreso);
        Assert.Equal("Mes 1 de 2", diciembre.Texto);              // la orden de septiembre era del ciclo anterior
        Assert.Equal(new DateOnly(2026, 12, 1), diciembre.Inicio);
    }

    [Fact]
    public void FechaDeInicioAnterior_SumaLosMesesPrevios()
    {
        // Venía desde agosto (según la ficha), pero el calendario importado empieza en septiembre.
        var e = Calcular(Oct, TresMeses, ordenes: [new(Sep, 3)], inicio: new DateOnly(2026, 8, 10))!;

        Assert.Equal(3, e.MesDelCiclo);
        Assert.True(e.Egreso);
        Assert.Equal(new DateOnly(2026, 8, 10), e.Inicio);
    }

    [Fact]
    public void SinMesesAutorizados_SoloCuentaElMes()
    {
        var e = Calcular(Oct, TresMeses)!;

        Assert.Equal("Mes 2", e.Texto);
        Assert.False(e.Egreso);
    }

    [Fact]
    public void ObservacionDelCongelado()
    {
        Assert.Equal("Orden congelada en noviembre: 2 citas en noviembre y 3 en diciembre.",
                     CicloTratamiento.ObservacionCongelado(Nov, 2, 3));
    }
}

/// <summary>Alta guardada en la base y su efecto en el seguimiento y en el borrado del mes.</summary>
public class RegistroCiclosTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroCitas _citas;
    private readonly RegistroCiclos _ciclos;
    private readonly ServicioSeguimiento _servicio;
    private static readonly DateOnly Nov = new(2026, 11, 1), Dic = new(2026, 12, 1);

    public RegistroCiclosTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _citas = new RegistroCitas(_bd);
        _ciclos = new RegistroCiclos(_bd);
        _servicio = new ServicioSeguimiento(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";

    private void Importar(params (int Mes, int Dia)[] fechas) =>
        _citas.Importar(LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\n" + string.Concat(fechas.Select(f =>
            $"BEGIN:VEVENT\r\nUID:u{f.Mes}-{f.Dia}\r\nDTSTART;TZID=America/Bogota:2026{f.Mes:00}{f.Dia:00}T090000\r\n" +
            $"DTEND;TZID=America/Bogota:2026{f.Mes:00}{f.Dia:00}T100000\r\nSUMMARY:{Laura}\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"),
            null, AutorCambio.Importacion, new DateTime(2026, 12, 15));

    private long Paciente()
    {
        using var c = _bd.Abrir();
        return c.ExecuteScalar<long>("SELECT id FROM pacientes;");
    }

    [Fact]
    public void Alta_ApareceComoEgreso_YSePuedeQuitar()
    {
        Importar((11, 3), (11, 10), (11, 17));
        long id = _ciclos.DarDeAlta(Paciente(), new DateOnly(2026, 11, 17), new DateOnly(2026, 11, 3), null, AutorCambio.Usuario);

        var r = _servicio.Calcular(Nov, new DateTime(2026, 12, 1));
        Assert.Equal(1, r.Egresos);
        Assert.Equal("Alta", Assert.Single(r.Pacientes).Ciclo!.MotivoEgreso);

        _ciclos.QuitarAlta(id, AutorCambio.Usuario);
        Assert.Equal(0, _servicio.Calcular(Nov, new DateTime(2026, 12, 1)).Egresos);
        Assert.Empty(_ciclos.DelPaciente(Paciente()));
    }

    [Fact]
    public void Congelado_DejaLaObservacionEnElMesYEnElSiguiente()
    {
        Importar((11, 3), (11, 10), (12, 1), (12, 3), (12, 10));
        new RegistroMeses(_bd).Congelar(Paciente(), Nov, true, AutorCambio.Usuario);

        const string esperado = "Orden congelada en noviembre: 2 citas en noviembre y 3 en diciembre.";
        Assert.Equal(esperado, Assert.Single(_servicio.Calcular(Nov, new DateTime(2026, 12, 15)).Pacientes).Observacion);
        Assert.Equal(esperado, Assert.Single(_servicio.Calcular(Dic, new DateTime(2026, 12, 15)).Pacientes).Observacion);
    }

    [Fact]
    public void BorrarElMes_BorraLasAltasDeEseMes()
    {
        Importar((10, 6), (11, 3));
        _ciclos.DarDeAlta(Paciente(), new DateOnly(2026, 11, 3), null, null, AutorCambio.Usuario);

        var r = new BorradoMes(_bd).Borrar(Nov, AutorCambio.Usuario);

        Assert.Equal(1, r.Altas);
        Assert.Empty(_ciclos.DelPaciente(Paciente()));
    }
}

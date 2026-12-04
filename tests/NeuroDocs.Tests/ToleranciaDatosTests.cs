using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class ToleranciaDatosTests
{
    [Theory]
    [InlineData("LAURA MARCELA PEREZ DE LA HOZ", "Laura Marcela Perez de la Hoz")]
    [InlineData("josé  de   la hoz", "José de la Hoz")]
    [InlineData("DE LOS RÍOS MARÍA-JOSÉ", "De los Ríos María-José")]
    [InlineData("ana o'neill", "Ana O'Neill")]
    public void NombrePropio_PrimeraLetraEnMayuscula(string entrada, string esperado) =>
        Assert.Equal(esperado, ToleranciaDatos.NombrePropio(entrada));

    [Fact]
    public void Clave_IgnoraMayusculasTildesYSignos() =>
        Assert.Equal(ToleranciaDatos.Clave("Calle 10 # 20-30"), ToleranciaDatos.Clave("CALLE 10 #20 - 30"));

    [Theory]
    [InlineData("3001234", "300-1234")]
    [InlineData("300 123 4567", "(300) 123-4567")]
    [InlineData("+57 300 123 4567", "3001234567")]
    [InlineData("3001234567 / 3015556677", "301-555-6677, 300.123.4567")]
    [InlineData("30012345673015556677", "3001234567 - 3015556677")]
    public void Telefonos_MismoNumeroEnOtroFormatoUOrden_SonIguales(string guardado, string nuevo) =>
        Assert.Equal(ToleranciaDatos.ComparacionTelefonos.Iguales, ToleranciaDatos.CompararTelefonos(guardado, nuevo));

    [Fact]
    public void Telefonos_ElDocumentoTraeUnoMas_SeAgrega()
    {
        Assert.Equal(ToleranciaDatos.ComparacionTelefonos.NuevoAgregaNumeros,
                     ToleranciaDatos.CompararTelefonos("300 123 4567", "3001234567 - 3015556677"));
        Assert.Equal("300 123 4567 / 3015556677", ToleranciaDatos.UnirTelefonos("300 123 4567", "3001234567 - 3015556677"));
    }

    [Fact]
    public void Telefonos_OtroNumero_SonDistintos() =>
        Assert.Equal(ToleranciaDatos.ComparacionTelefonos.Distintos, ToleranciaDatos.CompararTelefonos("3001234567", "3109998877"));

    [Theory]
    [InlineData("Laura Marcela Pérez Ríos", "Laura Marcela Peres Ríos", true)]   // una letra
    [InlineData("Laura Marcela Pérez Ríos", "Laura Pérez Ríos", true)]           // sin el segundo nombre
    [InlineData("Laura Marcela Pérez Ríos", "Andrea Lucía Gómez Ruiz", false)]   // otra persona
    [InlineData("Laura Marcela Pérez Ríos", "Laura", false)]                     // una sola palabra no basta
    public void NombresParecidos(string a, string b, bool esperado) =>
        Assert.Equal(esperado, ToleranciaDatos.NombresParecidos(a, b));
}

/// <summary>La tolerancia al comparar lo guardado con lo que trae un documento o un correo.</summary>
public class ToleranciaRegistroTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroPacientes _pacientes;

    public ToleranciaRegistroTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _pacientes = new RegistroPacientes(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private static DatosPaciente Ecc(string nombre = "Laura Marcela Pérez Ríos", string? telefonos = null)
    {
        var campos = new Dictionary<string, string>
        {
            [CamposPaciente.Nombre] = nombre,
            [CamposPaciente.Identificacion] = "C.C. 1234567890, Barranquilla – Atlántico.",
            [CamposPaciente.Edad] = "48 años",
        };
        if (telefonos is not null) campos[CamposPaciente.Telefonos] = telefonos;
        return new DatosPaciente(campos, []);
    }

    private ResultadoRegistro Correo(string nombre, string telefono = "3000000000") =>
        _pacientes.RegistrarDesdeCorreo($"PACIENTE {nombre},48A,CC 1234567890,TEL:{telefono}", AutorCambio.Usuario);

    [Fact]
    public void NombreEnMayusculas_SeGuardaComoNombrePropio() =>
        Assert.Equal("Laura Marcela Pérez Ríos", _pacientes.Sincronizar(Ecc("LAURA MARCELA PÉREZ RÍOS"), null, AutorCambio.Usuario).Paciente!.Nombre);

    [Fact]
    public void TelefonoConGuion_NoEsDiferencia()
    {
        _pacientes.Sincronizar(Ecc(telefonos: "3001234"), null, AutorCambio.Usuario);

        var r = _pacientes.Sincronizar(Ecc(telefonos: "300-1234"), null, AutorCambio.Usuario);

        Assert.Empty(r.Diferencias);
        Assert.Equal("3001234", r.Paciente![ColumnasPaciente.Telefonos]);
    }

    [Fact]
    public void TelefonoNuevo_SeAgregaSinPreguntar()
    {
        _pacientes.Sincronizar(Ecc(telefonos: "3001234567"), null, AutorCambio.Usuario);

        var r = _pacientes.Sincronizar(Ecc(telefonos: "300 123 4567 - 3015556677"), null, AutorCambio.Usuario);

        Assert.Empty(r.Diferencias);
        Assert.Equal("3001234567 / 3015556677", r.Paciente![ColumnasPaciente.Telefonos]);
    }

    [Fact]
    public void TelefonoEditadoAMano_UnNumeroNuevoSePregunta()
    {
        long id = _pacientes.Sincronizar(Ecc(telefonos: "3001234567"), null, AutorCambio.Usuario).Paciente!.Id;
        Assert.True(_pacientes.TryEditar(id, ColumnasPaciente.Telefonos, "300 123 4567", AutorCambio.Usuario, out _));

        var r = _pacientes.Sincronizar(Ecc(telefonos: "3001234567 / 3015556677"), null, AutorCambio.Usuario);

        Assert.Equal(ColumnasPaciente.Telefonos, Assert.Single(r.Diferencias).Columna);
    }

    [Fact]
    public void NombreConUnaLetraDistinta_LaHistoriaClinicaGanaAlCorreo()
    {
        Assert.Equal("Laura Marcela Peres Rios", Correo("LAURA MARCELA PERES RIOS").Paciente!.Nombre);

        var r = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);

        Assert.Empty(r.Diferencias);
        Assert.Equal("Laura Marcela Pérez Ríos", r.Paciente!.Nombre);
        Assert.Contains("Nombre (según la historia clínica)", r.Completados);
    }

    [Fact]
    public void NombreConUnaLetraDistinta_ElCorreoNoCambiaLoDeLaHistoriaClinica()
    {
        _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);

        var r = Correo("LAURA MARCELA PERES RIOS");

        Assert.Empty(r.Diferencias);
        Assert.Equal("Laura Marcela Pérez Ríos", r.Paciente!.Nombre);
    }

    [Fact]
    public void NombreDeOrigenDesconocido_ElCorreoPregunta()
    {
        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;
        using (var c = _bd.Abrir()) // registrado antes de guardar de dónde salió el nombre
            Dapper.SqlMapper.Execute(c, "UPDATE pacientes SET nombre_origen = NULL WHERE id = @id;", new { id });

        var r = Correo("LAURA MARCELA PERES RIOS");

        Assert.Equal(ColumnasPaciente.Nombre, Assert.Single(r.Diferencias).Columna);
    }

    [Fact]
    public void NombreDeOtraPersona_SiemprePregunta()
    {
        _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);

        var r = _pacientes.Sincronizar(Ecc("Andrea Lucía Gómez Ruiz"), null, AutorCambio.Usuario);

        Assert.Equal(ColumnasPaciente.Nombre, Assert.Single(r.Diferencias).Columna);
    }

    [Fact]
    public void UnificarFormatoNombres_ArreglaLosGuardadosEnMayusculas()
    {
        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;
        using (var c = _bd.Abrir()) // como quedaban antes
            Dapper.SqlMapper.Execute(c, "UPDATE pacientes SET nombre = 'LAURA  MARCELA PÉREZ RÍOS' WHERE id = @id;", new { id });

        Assert.Equal(1, _pacientes.UnificarFormatoNombres());
        Assert.Equal("Laura Marcela Pérez Ríos", _pacientes.Obtener(id)!.Nombre);
        Assert.Equal(0, _pacientes.UnificarFormatoNombres());
    }
}

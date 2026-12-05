using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Empezar con la base vacía: se va todo menos los parámetros.</summary>
public class VaciadoBaseTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;

    public VaciadoBaseTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
    }

    public void Dispose() => _carpeta.Dispose();

    private long Contar(string tabla)
    {
        using var c = _bd.Abrir();
        return c.ExecuteScalar<long>($"SELECT COUNT(*) FROM {tabla};");
    }

    [Fact]
    public void BorraPacientesYOrdenes_YConservaLosParametros()
    {
        var parametros = new Parametros(_bd);
        parametros.Guardar(Parametros.ValorSesion, "13902", AutorCambio.Usuario);
        parametros.Guardar("nombre_archivo_plan", "{Nombre}Plan{Mes:MMMMyyyy}", AutorCambio.Usuario);
        var pacientes = new RegistroPacientes(_bd);
        var laura = pacientes.Registrar(new DocumentoIdentidad("CC", "1234567"),
            new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Laura Pérez" }, AutorCambio.Usuario);
        using (var c = _bd.Abrir())
            c.Execute("INSERT INTO ordenes (paciente_id, tipo, numero, mes) VALUES (@Id, 'COBRO', 'N-1', '2026-11');", new { laura.Paciente!.Id });
        long cie10 = Contar("cie10");

        var vaciado = new VaciadoBase(_bd);
        Assert.Equal(new ResumenVaciado(1, 0, 1, 0), vaciado.Contar());

        vaciado.Vaciar();

        Assert.True(vaciado.Contar().Vacia);
        Assert.Equal(0, Contar("cambios"));
        Assert.Equal(cie10, Contar("cie10"));
        Assert.Equal("13902", parametros.Obtener(Parametros.ValorSesion));
        Assert.Equal("{Nombre}Plan{Mes:MMMMyyyy}", parametros.Obtener("nombre_archivo_plan"));

        // La base sigue usable: se puede registrar de nuevo al mismo paciente.
        pacientes.Registrar(new DocumentoIdentidad("CC", "1234567"),
            new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Laura Pérez" }, AutorCambio.Usuario);
        Assert.Equal(1, Contar("pacientes"));
    }
}

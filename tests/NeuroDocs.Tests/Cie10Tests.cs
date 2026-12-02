using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class Cie10Tests
{
    [Theory]
    [InlineData("F06.7", "F067")]
    [InlineData(" f067 ", "F067")]
    [InlineData("F-06.7", "F067")]
    [InlineData("Y95", "Y95")]
    [InlineData("Y95X", "Y95X")]
    [InlineData("TRASTORNO", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normalizar(string? entrada, string? esperado) => Assert.Equal(esperado, Cie10.Normalizar(entrada));

    [Fact]
    public void LaTablaOficialEstaCompleta()
    {
        Assert.Equal(12634, Cie10.Todos.Count);
        Assert.Equal("TRASTORNO COGNOSCITIVO LEVE", Cie10.Descripcion("F06.7"));
    }

    [Fact]
    public void CategoriaSinSubcategoria_SeBuscaConX()
    {
        Assert.NotNull(Cie10.Descripcion("Y95"));
        Assert.Equal(Cie10.Descripcion("Y95X"), Cie10.Descripcion("Y95"));
    }

    [Fact]
    public void CodigoInexistente_DevuelveNull() => Assert.Null(Cie10.Descripcion("F999"));

    [Fact]
    public void Buscar_PorCodigoYPorPalabraSinTildes()
    {
        Assert.Equal("F067", Cie10.Buscar("F06.7")[0].Key);
        Assert.Contains(Cie10.Buscar("cognoscitivo leve"), par => par.Key == "F067");
        Assert.Empty(Cie10.Buscar("   "));
    }

    [Fact]
    public void OrdenDeCobroSinDescripcion_ElDiagnosticoSaleDeLaTabla()
    {
        var paciente = new DatosPaciente(new Dictionary<string, string>(), []);
        var orden = new LectorOrden().TryParse(new Lineas()
            .Titulo("ORDEN DE COBRO")
            .Texto("CC 1234567890 PACIENTE DE PRUEBA")
            .Texto("944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 9")
            .Lista, out var datos) ? datos : throw new Xunit.Sdk.XunitException("No leyó la orden");

        Assert.Equal("Trastorno cognoscitivo leve", ResolverDiagnostico.Texto(paciente, orden));
        Assert.Contains("tabla CIE-10", ResolverDiagnostico.Origen(paciente, orden));
    }

    [Fact]
    public void LaBaseCargaLaTablaUnaSolaVez()
    {
        using var carpeta = new CarpetaTemporal();
        var bd = new BaseDatos(carpeta.Archivo("neurodocs.db"));
        bd.Inicializar();

        using (var c = bd.Abrir())
        {
            Assert.Equal(12634, c.ExecuteScalar<int>("SELECT COUNT(*) FROM cie10;"));
            Assert.Equal("TRASTORNO COGNOSCITIVO LEVE",
                c.ExecuteScalar<string>("SELECT descripcion FROM cie10 WHERE codigo = 'F067';"));
            // Una descripción corregida a mano no se pisa mientras no cambie la versión de la tabla.
            c.Execute("UPDATE cie10 SET descripcion = 'EDITADA' WHERE codigo = 'F067';");
        }

        bd.Inicializar();

        using var c2 = bd.Abrir();
        Assert.Equal("EDITADA", c2.ExecuteScalar<string>("SELECT descripcion FROM cie10 WHERE codigo = 'F067';"));
        Assert.Equal(Cie10.VersionTabla, c2.ExecuteScalar<int>("PRAGMA user_version;"));
    }
}

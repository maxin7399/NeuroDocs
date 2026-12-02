using System.Text.RegularExpressions;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Número, fecha, vigencia y copago de la orden de cobro (paso 3 de la fase 1).</summary>
public class OrdenCobroTests
{
    private readonly LectorOrden _lector = new();

    private const string MuestraOrden = "mariaRosario/MariaDelRosarioALvaradoOrdRehaOctubre2026.pdf";

    private static IReadOnlyList<PdfLine> Orden(string fecha, string cobro, string porcentaje = "") => new Lineas()
        .Titulo("ORDEN DE COBRO")
        .Texto("IPS Genera: IPS DE PRUEBA")
        .Texto($"Fecha de Expedición: {fecha}             Hora: 09:39:14")
        .Texto("Orden No.: 2696-000000001")
        .Texto("CC 1234567890")
        .Texto("LAURA MARCELA PEREZ RIOS")
        .Texto("Fecha N: 1990/01/15")
        .Texto($"Tipo de Cobro: {cobro}")
        .Texto($"Porcentaje de Copago: {porcentaje}")
        .Texto("944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 10")
        .Titulo("OBSERVACIONES")
        .Texto("ESTE DOCUMENTO ES VÁLIDO HASTA 2027/01/04. UNA VEZ CUMPLIDO DICHO PLAZO NO HAY RESPONSABILIDAD")
        .Lista;

    [Fact]
    public void LeeNumeroFechaVigenciaYCopagoExento()
    {
        Assert.True(_lector.TryParse(Orden("2026/11/23", "EXENTO"), out var orden));

        Assert.Equal("2696-000000001", orden.NumeroOrden);
        Assert.Equal(new DateOnly(2026, 11, 23), orden.FechaOrden); // no confunde con la fecha de nacimiento
        Assert.Equal(new DateOnly(2027, 1, 4), orden.ValidaHasta);
        Assert.Equal("EXENTO", orden.TipoCopago);
        Assert.Equal("1234567890", orden.NumeroDocumento);
    }

    [Fact]
    public void FechaConAnioDeDosDigitos_EsAAMMDD()
    {
        Assert.True(_lector.TryParse(Orden("26/11/23", "EXENTO"), out var orden));

        Assert.Equal(new DateOnly(2026, 11, 23), orden.FechaOrden);
    }

    [Theory]
    [InlineData("11,5 %", "11.5")]
    [InlineData("17.30", "17.3")]
    [InlineData("23", "23")]
    public void CopagoPorPorcentaje(string porcentaje, string esperado)
    {
        Assert.True(_lector.TryParse(Orden("2026/11/23", "COPAGO", porcentaje), out var orden));

        Assert.Equal(esperado, orden.TipoCopago);
    }

    [Fact]
    public void SinNumeroNiFecha_QuedanVacios()
    {
        var lineas = new Lineas()
            .Titulo("ORDEN DE COBRO")
            .Texto("CC 1234567890 PACIENTE DE PRUEBA")
            .Texto("944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 9")
            .Lista;

        Assert.True(_lector.TryParse(lineas, out var orden));
        Assert.Null(orden.NumeroOrden);
        Assert.Null(orden.FechaOrden);
        Assert.Null(orden.TipoCopago);
    }

    [Theory]
    [InlineData(2026, 11, 23, 2026, 12)] // pedida el 20 o después → mes siguiente
    [InlineData(2026, 11, 20, 2026, 12)]
    [InlineData(2026, 11, 19, 2026, 11)]
    [InlineData(2026, 12, 22, 2027, 1)]  // cambio de año
    public void MesPropuesto_SegunElDia20(int a, int m, int d, int anioEsperado, int mesEsperado)
    {
        var mes = MesDeOrden.Proponer(new DateOnly(a, m, d));

        Assert.Equal(new DateOnly(anioEsperado, mesEsperado, 1), mes);
    }

    [Fact]
    public void ClaveDelMes() => Assert.Equal("2027-01", MesDeOrden.Clave(new DateOnly(2027, 1, 1)));

    /// <summary>Orden real (fuera de git): solo se comprueban formatos, no se copian sus datos al repositorio.</summary>
    [FactConMuestra(MuestraOrden)]
    public void MuestraReal_LeeTodosLosCamposNuevos()
    {
        var lineas = new PdfTextExtractor().ExtractLines(Muestras.Ruta(MuestraOrden));

        Assert.True(_lector.TryParse(lineas, out var orden));
        Assert.Equal(TipoOrden.OrdenCobro, orden.Tipo);
        Assert.Matches(new Regex(@"^\d{4}-\d{9}$"), orden.NumeroOrden);
        Assert.NotNull(orden.FechaOrden);
        Assert.NotNull(orden.ValidaHasta);
        Assert.True(orden.ValidaHasta > orden.FechaOrden);
        Assert.NotNull(orden.TipoCopago);
        Assert.NotNull(orden.Cie10Codigo);
        Assert.NotNull(orden.Cie10Descripcion);
        Assert.NotNull(orden.CantidadAutorizada);
    }
}

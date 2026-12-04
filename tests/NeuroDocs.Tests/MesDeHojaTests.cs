using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>El mes del Excel de seguimiento sale del nombre de la hoja, no del mes que se está viendo.</summary>
public class MesDeHojaTests
{
    [Theory]
    [InlineData("DICIEMBRE", 2026, 11, "2026-12")]
    [InlineData("Enero", 2026, 12, "2027-01")]
    [InlineData("NOVIEMBRE", 2027, 1, "2026-11")]
    [InlineData("Diciembre 2025", 2026, 11, "2025-12")]
    [InlineData("SETIEMBRE", 2026, 10, "2026-09")]
    public void ElNombreDeLaHoja_DiceElMes(string hoja, int anio, int mes, string esperado) =>
        Assert.Equal(esperado, MesDeOrden.Clave(ImportadorExcelSeguimiento.MesDeHoja(hoja, new DateOnly(anio, mes, 1))!.Value));

    [Theory]
    [InlineData("Hoja1")]
    [InlineData("Seguimiento")]
    [InlineData("Mayorga")]
    public void HojaSinMes_NoInventaUno(string hoja) =>
        Assert.Null(ImportadorExcelSeguimiento.MesDeHoja(hoja, new DateOnly(2026, 11, 1)));
}

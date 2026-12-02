using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class AfectacionSeveraTests
{
    [Theory]
    [InlineData("F03X")]   // demencia no especificada, como viene en la orden
    [InlineData("F00.1")]  // con punto, como en el Excel del profesional
    [InlineData("f009")]
    [InlineData("G301")]
    [InlineData("G318")]   // degenerativas especificadas (cuerpos de Lewy)
    [InlineData("F729")]
    [InlineData("S067")]
    public void Severos(string codigo) => Assert.True(AfectacionSevera.EsSevera(codigo));

    [Theory]
    [InlineData("F067")]   // trastorno cognoscitivo leve: el más frecuente, no es severo
    [InlineData("F900")]   // TDAH
    [InlineData("F710")]   // retraso mental moderado
    [InlineData("G319")]   // degenerativa no especificada
    [InlineData("S060")]   // conmoción cerebral
    [InlineData("I693")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("no es un código")]
    public void NoSeveros(string? codigo) => Assert.False(AfectacionSevera.EsSevera(codigo));

    [Fact]
    public void TodosLosGruposExistenEnLaTablaOficial()
    {
        foreach (var grupo in AfectacionSevera.PorDefecto)
            Assert.Contains(Cie10.Todos.Keys, k => k.StartsWith(grupo.Prefijo, StringComparison.Ordinal));
    }

    [Fact]
    public void ListaPropia_ReemplazaLaPorDefecto()
    {
        var propia = new[] { new AfectacionSevera.Grupo("F067", "Leve, marcado a mano") };

        Assert.True(AfectacionSevera.EsSevera("F067", propia));
        Assert.False(AfectacionSevera.EsSevera("F03X", propia));
    }

    [Fact]
    public void Clasificar_DevuelveElGrupo() =>
        Assert.Equal("Demencia vascular", AfectacionSevera.Clasificar("F011")?.Nombre);
}

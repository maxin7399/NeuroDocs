using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Marcas del título de una cita: inasistencias, cancelaciones y bloqueos, aunque estén mal escritas.</summary>
public class MarcaTituloTests
{
    private const string Paciente = "LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000";

    [Theory]
    // Las que ya aparecieron en el calendario real
    [InlineData("NO ASISTIO")]
    [InlineData("NO ASITIO")]
    [InlineData("NO ASISITO")]
    [InlineData("NO ASISTÍO")]
    [InlineData("NO ASISTIÓ")]
    [InlineData("NO ASISTIO ")]
    // Variantes imaginables: letras de más, de menos, cambiadas, intercambiadas
    [InlineData("no asistio")]
    [InlineData("No Asistió")]
    [InlineData("NO ASSISTIO")]
    [InlineData("NO ASISTO")]
    [InlineData("NO ASTIO")]
    [InlineData("NO AISTIO")]
    [InlineData("NO ASISTIOO")]
    [InlineData("NO ASISITIO")]
    [InlineData("NO ASIATIO")]
    [InlineData("NO AZISTIO")]
    [InlineData("NO ASISTE")]
    [InlineData("NO ASISTIERON")]
    [InlineData("NO ASISTENCIA")]
    [InlineData("NOO ASISTIO")]
    [InlineData("N0 ASISTIO")]           // cero en vez de O
    [InlineData("NO ASIST1O")]           // uno en vez de I: se separa, pero «ASIST» sigue cerca
    [InlineData("NOASISTIO")]            // junto
    [InlineData("NOASITIO")]
    [InlineData("NO ASIS TIO")]          // partido
    [InlineData("NO A SISTIO")]
    [InlineData("NO ASIS")]              // cortado
    [InlineData("NO SISTO")]
    [InlineData("NO-ASISTIO")]
    [InlineData("NO VINO")]
    [InlineData("NO VIMO")]
    [InlineData("NO LLEGO")]
    [InlineData("NO LLEGÓ")]
    [InlineData("NO SE CONECTO")]
    [InlineData("NO SE CONECTÓ")]
    [InlineData("NO CONECTO")]
    [InlineData("NO SE PRESENTO")]
    [InlineData("INASISTENCIA")]
    [InlineData("INASISTENSIA")]
    [InlineData("INASISTIO")]
    [InlineData("INASITENSA")]
    [InlineData("AUSENTE")]
    [InlineData("FALTÓ")]
    public void Inasistencia_AlInicio(string marca)
    {
        var a = MarcaTitulo.Analizar($"{marca} {Paciente}");

        Assert.Equal(MarcaCita.NoAsistio, a.Marca);
        Assert.Null(a.Aviso);
        Assert.StartsWith("LAURA", a.Resto);
    }

    [Theory]
    [InlineData(Paciente + " NO ASISTIO")]
    [InlineData(Paciente + " - NO ASISTIÓ")]
    [InlineData(Paciente + " (INASISTENCIA)")]
    [InlineData("R- " + Paciente + " no asisitio")]
    public void Inasistencia_AlFinal(string titulo)
    {
        var a = MarcaTitulo.Analizar(titulo);

        Assert.Equal(MarcaCita.NoAsistio, a.Marca);
        Assert.EndsWith("3000000000", a.Resto);
    }

    [Theory]
    [InlineData("CANCELADA")]
    [InlineData("CANCELADO")]
    [InlineData("CANCELÓ")]
    [InlineData("CANSELADA")]
    [InlineData("CANCELDA")]
    [InlineData("REPROGRAMADA")]
    [InlineData("REPROGRAMDA")]
    [InlineData("APLAZADA")]
    public void Cancelada(string marca)
    {
        var a = MarcaTitulo.Analizar($"{marca} {Paciente}");

        Assert.Equal(MarcaCita.Cancelada, a.Marca);
        Assert.StartsWith("LAURA", a.Resto);
    }

    [Theory]
    [InlineData("BLOQUEADO")]
    [InlineData("BLOQUEADO DESCANSO")]
    [InlineData("BLOQUEDO")]
    [InlineData("BLOKEADO")]
    [InlineData("bloqueo")]
    public void Bloqueado(string titulo) => Assert.Equal(MarcaCita.Bloqueado, MarcaTitulo.Analizar(titulo).Marca);

    [Theory]
    [InlineData(Paciente)]
    [InlineData("ASTRID ELENA PRADO CANO 66A CC 1234567")]   // ASTRID no es «ASISTIO»
    [InlineData("CANDELA MARIA ROCHA,40A,CC 1234567")]               // CANDELA no es «CANCELA»
    [InlineData("NOHEMI DEL CARMEN RUIZ,70A,CC 1234567")]            // empieza con NO, pero es un nombre
    [InlineData("NOEL ANTONIO PEREZ,70A,CC 1234567")]
    [InlineData("AUSENCIO MANUEL DIAZ,70A,CC 1234567")]
    [InlineData("LAURA PEREZ,48A,CC 1234567 FALTA ORDEN")]          // FALTA no es FALTÓ
    [InlineData("R-ROSA ELENA DIAZ PRADO,76A,CC 1234567")]
    [InlineData("ASISTIO LAURA PEREZ,48A,CC 1234567")]              // «asistió» no es una marca
    public void SinMarca_NiAviso(string titulo)
    {
        var a = MarcaTitulo.Analizar(titulo);

        Assert.Equal(MarcaCita.Ninguna, a.Marca);
        Assert.Null(a.Aviso);
        Assert.Equal(titulo.Trim(), a.Resto);
    }

    [Theory]
    [InlineData("NO ASSSTTTIIO")]        // demasiados errores: no se adivina, se avisa
    [InlineData("NO AISSTTIOOO")]
    [InlineData("NO ASTISISO")]
    [InlineData("NO ASSSSSSS")]
    [InlineData("INASTNSA")]
    [InlineData("NOASSTTIOO")]
    [InlineData("NO LAURA")]             // «NO» y nada más
    public void MuyMalEscrita_NoSeMarcaPeroAvisa(string marca)
    {
        var a = MarcaTitulo.Analizar($"{marca} {Paciente}");

        Assert.Equal(MarcaCita.Ninguna, a.Marca);
        Assert.NotNull(a.Aviso);
        Assert.Contains("NO ASISTIO", a.Aviso);
    }

    [Theory]
    [InlineData("ASISTIO", "ASITIO", 1)]
    [InlineData("ASISTIO", "ASISITO", 1)] // intercambio de dos letras
    [InlineData("ASISTIO", "ASTIO", 2)]
    [InlineData("", "ABC", 3)]
    public void Distancia(string a, string b, int esperada) => Assert.Equal(esperada, MarcaTitulo.Distancia(a, b));
}

using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class CorreoAsignacionTests
{
    [Theory]
    [InlineData("C.C. 1234567890, Barranquilla – Atlántico.", "CC", "1234567890")]
    [InlineData("CC 1234569 PACIENTE DE PRUEBA", "CC", "1234569")]
    [InlineData("C.C. 1.234.567", "CC", "1234567")]
    [InlineData("T.I. No. 1098765432", "TI", "1098765432")]
    [InlineData("Tarjeta de identidad: 1098765432", "TI", "1098765432")]
    [InlineData("Cédula de ciudadanía 22333444", "CC", "22333444")]
    [InlineData("PPT 5566778", "PT", "5566778")]
    public void DocumentoIdentidad_Lee(string texto, string tipo, string numero)
    {
        Assert.True(DocumentoIdentidad.TryLeer(texto, out var d));
        Assert.Equal(new DocumentoIdentidad(tipo, numero), d);
    }

    [Theory]
    [InlineData("Tomás 12345")]   // "AS" dentro de un nombre no es un tipo de documento
    [InlineData("Barranquilla")]
    [InlineData("")]
    public void DocumentoIdentidad_NoInventa(string texto) => Assert.False(DocumentoIdentidad.TryLeer(texto, out _));

    [Theory]
    [InlineData("PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000")]
    [InlineData("LAURA MARCELA PEREZ RIOS, 48A, CC 1234567890, TEL: 3000000000")]
    [InlineData("LAURA MARCELA PEREZ RIOS - 48 AÑOS - CC 1234567890 - TEL: 3000000000")]
    [InlineData("Paciente: Laura Marcela Pérez Ríos,48A,CC 1234567890,TEL:300 000 0000")]
    [InlineData("R-LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL: 3000000000")]   // «R-» copiado del correo: no es parte del nombre
    [InlineData("PACIENTE R- LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000")]
    public void LineaPaciente_ConVariaciones(string linea)
    {
        Assert.True(LineaPaciente.TryLeer(linea, out var p));

        Assert.Equal("CC", p.Documento.Tipo);
        Assert.Equal("1234567890", p.Documento.Numero);
        Assert.Equal("48 años", p.Edad);
        Assert.Equal("3000000000", p.Telefonos);
        Assert.Equal("laura marcela perez rios", TextoUtil.Normalizar(p.Nombre));
    }

    [Fact]
    public void LineaPaciente_NombrePropioYDosTelefonos()
    {
        Assert.True(LineaPaciente.TryLeer("JOSE DE LA HOZ,73A,TI 1098765432,TEL:3001112233 / 3104445566", out var p));

        Assert.Equal("Jose de la Hoz", p.Nombre);
        Assert.Equal("TI", p.Documento.Tipo);
        Assert.Equal("3001112233 / 3104445566", p.Telefonos);
    }

    [Theory]
    [InlineData("BLOQUEADO")]
    [InlineData("MODALIDAD: VIRTUAL")]
    [InlineData("LAURA PEREZ, 48A")] // sin documento no se puede identificar
    public void LineaPaciente_NoEsUnPaciente(string linea) => Assert.False(LineaPaciente.TryLeer(linea, out _));

    private const string Correo = """
        Buenas tardes, se asigna paciente:

        MODALIDAD: VIRTUAL
        FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
        HORA: 9:00 aM A 10:00 AM (2 sesiones de 30 minutos cada una)
        TERAPEUTA: PROFESIONAL DE PRUEBA
        ORDENAMIENTO: 10 sesiones mensuales. Se toma 1 sesión del mes para el plan, hacer 9 restantes
        LUGAR: CONSULTORIO DE PRUEBA
        PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
        """;

    [Fact]
    public void Correo_LeeTodosLosDatos()
    {
        Assert.True(LectorCorreoAsignacion.TryLeer(Correo, out var c, out _));

        Assert.Equal("VIRTUAL", c.Modalidad);
        Assert.Equal(new DateOnly(2026, 11, 2), c.FechaPrimeraCita);
        Assert.Equal("Lunes 9:00–10:00", c.FranjaHoraria);
        Assert.Equal(10, c.SesionesMensuales);
        Assert.Equal("1234567890", c.Paciente.Documento.Numero);
    }

    [Theory]
    [InlineData("2:00 PM A 3:00 PM", "Lunes 14:00–15:00")]
    [InlineData("12:00 pm a 1:00 pm", "Lunes 12:00–13:00")]
    [InlineData("8 a.m. a 9 a.m.", "Lunes 8:00–9:00")]
    [InlineData("A convenir (por confirmar)", "Lunes A convenir")]
    public void Correo_Franja(string hora, string esperado) =>
        Assert.Equal(esperado, LectorCorreoAsignacion.LeerFranja(hora, new DateOnly(2026, 11, 2)));

    [Theory]
    [InlineData("MIERCOLES 4 DE NOVIEMBRE DEL 2026", 2026, 11, 4)]
    [InlineData("4 de Septiembre de 2026", 2026, 9, 4)]
    [InlineData("04/11/2026", 2026, 11, 4)]
    public void Correo_Fecha(string texto, int a, int m, int d) =>
        Assert.Equal(new DateOnly(a, m, d), LectorCorreoAsignacion.LeerFecha(texto));

    [Fact]
    public void Correo_SinTelefono_SeLeeIgual()
    {
        string sinTelefono = Correo.Replace("TEL:3000000000", "TEL:");

        Assert.True(LectorCorreoAsignacion.TryLeer(sinTelefono, out var c, out _));
        Assert.Null(c.Paciente.Telefonos);
        Assert.Equal("1234567890", c.Paciente.Documento.Numero);
        Assert.Equal(["teléfono"], c.Faltantes);
    }

    [Fact]
    public void Correo_Completo_NoLeFaltaNada()
    {
        Assert.True(LectorCorreoAsignacion.TryLeer(Correo, out var c, out _));
        Assert.Empty(c.Faltantes);
    }

    [Fact]
    public void Correo_SoloLaLineaDelPaciente_ListaTodoLoQueFalta()
    {
        Assert.True(LectorCorreoAsignacion.TryLeer("PACIENTE LAURA MARCELA PEREZ RIOS,CC 1234567890", out var c, out _));
        Assert.Equal(["edad", "teléfono", "modalidad", "fecha de la primera cita", "hora", "sesiones del ordenamiento"],
                     c.Faltantes);
    }

    [Fact]
    public void Correo_SinLineaDelPaciente_DiceQueFalta()
    {
        Assert.False(LectorCorreoAsignacion.TryLeer("MODALIDAD: VIRTUAL\nHORA: 9:00 AM A 10:00 AM", out _, out var error));
        Assert.Contains("línea del paciente", error);
    }
}

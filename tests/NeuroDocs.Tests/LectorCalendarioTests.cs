using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Lectura del .ics de Google Calendar: formato, horas, repeticiones y títulos.</summary>
public class LectorCalendarioTests
{
    private static string Ics(params string[] eventos) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Consultorio de prueba\r\nX-WR-TIMEZONE:America/Bogota\r\n" +
        string.Concat(eventos.Select(e => "BEGIN:VEVENT\r\n" + e.Replace("\r\n", "\n").Trim().Replace("\n", "\r\n") +"\r\nEND:VEVENT\r\n")) +
        "END:VCALENDAR\r\n";

    [Fact]
    public void HoraUtc_SePasaAColombia()
    {
        var c = LectorIcs.Leer(Ics("""
            UID:a1
            DTSTART:20261103T120000Z
            DTEND:20261103T130000Z
            SUMMARY:LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000
            """));

        var e = Assert.Single(c.Eventos);
        Assert.Equal(new DateTime(2026, 11, 3, 7, 0, 0), e.Inicio);
        Assert.Equal(new DateTime(2026, 11, 3, 8, 0, 0), e.Fin);
        Assert.Equal("LAURA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000", e.Titulo); // sin los escapes
        Assert.Equal("Consultorio de prueba", c.Nombre);
    }

    [Fact]
    public void HoraConZonaDeBogota_SeTomaTalCual_YLineasPartidasSeUnen()
    {
        var c = LectorIcs.Leer(Ics("""
            UID:a2
            DTSTART;TZID=America/Bogota:20261201T070000
            DTEND;TZID=America/Bogota:20261201T073000
            SUMMARY:JOSE DE LA HOZ CASTRO - 73A - CC 22333444 - TE
             L: 3001112233
            """));

        var e = Assert.Single(c.Eventos);
        Assert.Equal(new DateTime(2026, 12, 1, 7, 0, 0), e.Inicio);
        Assert.Equal(30, (e.Fin - e.Inicio).TotalMinutes);
        Assert.EndsWith("TEL: 3001112233", e.Titulo);
    }

    [Fact]
    public void DiaCompleto_NoEsCita()
    {
        var c = LectorIcs.Leer(Ics("""
            UID:a3
            DTSTART;VALUE=DATE:20261108
            DTEND;VALUE=DATE:20261109
            SUMMARY:Cumpleaños
            """));

        Assert.Empty(c.Eventos);
        Assert.Equal(1, c.DiaCompleto);
    }

    [Fact]
    public void Repeticion_ConExcepcionMovida_Cancelada_YExdate()
    {
        // Cada miércoles a las 10, 5 veces; la 2.ª se movió al sábado, la 3.ª se canceló, la 4.ª se quitó (EXDATE).
        var c = LectorIcs.Leer(Ics(
            """
            UID:serie
            DTSTART:20260902T150000Z
            DTEND:20260902T160000Z
            RRULE:FREQ=WEEKLY;COUNT=5;BYDAY=WE
            EXDATE:20260923T150000Z
            SUMMARY:SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432
            """,
            """
            UID:serie
            RECURRENCE-ID:20260909T150000Z
            DTSTART:20260912T130000Z
            DTEND:20260912T140000Z
            SUMMARY:SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432
            """,
            """
            UID:serie
            RECURRENCE-ID:20260916T150000Z
            DTSTART:20260916T150000Z
            DTEND:20260916T160000Z
            STATUS:CANCELLED
            SUMMARY:SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432
            """));

        Assert.Equal(
            [new DateTime(2026, 9, 2, 10, 0, 0), new DateTime(2026, 9, 12, 8, 0, 0), new DateTime(2026, 9, 30, 10, 0, 0)],
            c.Eventos.Select(e => e.Inicio));
        // La movida conserva la ocurrencia original: reimportar la reconoce aunque cambie de día.
        Assert.Equal("2026-09-09T10:00", c.Eventos[1].Ocurrencia);
    }

    [Fact]
    public void Repeticion_HastaUnaFecha_VariosDias()
    {
        var c = LectorIcs.Leer(Ics("""
            UID:lunmie
            DTSTART;TZID=America/Bogota:20261102T090000
            DTEND;TZID=America/Bogota:20261102T100000
            RRULE:FREQ=WEEKLY;UNTIL=20261111T235959Z;BYDAY=MO,WE
            SUMMARY:LAURA PEREZ\,CC 1234567890
            """));

        Assert.Equal([2, 4, 9, 11], c.Eventos.Select(e => e.Inicio.Day));
    }

    [Fact]
    public void ReglaRara_SeTomaLaPrimeraYAvisa()
    {
        var c = LectorIcs.Leer(Ics("""
            UID:mensual
            DTSTART:20261102T140000Z
            DTEND:20261102T150000Z
            RRULE:FREQ=MONTHLY;COUNT=3
            SUMMARY:LAURA PEREZ\,CC 1234567890
            """));

        Assert.Single(c.Eventos);
        Assert.Single(c.Avisos);
    }

    // ───────────── Títulos ─────────────

    [Theory]
    [InlineData("ANA LUCIA TORRES MEJIA,48A,CC 11111111,TEL:3000000001 3000000002.", "Ana Lucia Torres Mejia", "48 años", "CC 11111111", "3000000001 / 3000000002")]
    [InlineData("ROSA ELENA DIAZ PRADO - 73A- CC 22222222 - TEL: 3000000003", "Rosa Elena Diaz Prado", "73 años", "CC 22222222", "3000000003")]
    [InlineData("PEDRO PABLO RUIZ SOTO 65A CC 3333333 TEL: 3000000004", "Pedro Pablo Ruiz Soto", "65 años", "CC 3333333", "3000000004")]
    [InlineData(" MARTA INES GIL CANO, 52A, CC44444444, TEL: 3000000005", "Marta Ines Gil Cano", "52 años", "CC 44444444", "3000000005")]
    [InlineData("JUAN CARLOS LEON ARIAS,42A,CC:55555555", "Juan Carlos Leon Arias", "42 años", "CC 55555555", null)]
    [InlineData("SARA LUCIA MORA VEGA-14A-TI 1098765432", "Sara Lucia Mora Vega", "14 años", "TI 1098765432", null)]
    [InlineData("R-TOMAS DAVID PAZ ROJAS,9A,TI 1043000000,TEL:300 111 2233", "Tomas David Paz Rojas", "9 años", "TI 1043000000", "3001112233")]
    [InlineData("PACIENTE LUIS ALBERTO NIETO,73A,CC:66666666 ,3112223344", "Luis Alberto Nieto", "73 años", "CC 66666666", "3112223344")]
    [InlineData("LAURA PEREZ CC 1234567890", "Laura Perez", null, "CC 1234567890", null)]
    public void TituloCita_Lee(string titulo, string nombre, string? edad, string documento, string? telefonos)
    {
        Assert.True(TituloCita.TryLeer(titulo, out var p));
        Assert.Equal(nombre, p.Nombre);
        Assert.Equal(edad, p.Edad);
        Assert.Equal(documento, p.Documento.ToString());
        Assert.Equal(telefonos, p.Telefonos);
    }

    [Theory]
    [InlineData("BLOQUEADO DESCANSO")]
    [InlineData("Curso de ISO 7101:2023 Atención Centrada en las Personas")]
    [InlineData("PACIENTE ")]
    [InlineData("LAURA PEREZ, 48A, TEL: 3000000000")] // sin documento
    public void TituloCita_SinDocumento_NoEsCita(string titulo) => Assert.False(TituloCita.TryLeer(titulo, out _));

    [Fact]
    public void Calendario_SeparaCitasNoReconocidosYDescartados()
    {
        var r = LectorCalendario.LeerTexto(Ics(
            "UID:1\nDTSTART:20261103T120000Z\nDTEND:20261103T130000Z\nSUMMARY:NO ASITIO LAURA PEREZ\\,48A\\,CC 1234567890",
            "UID:2\nDTSTART:20261103T130000Z\nDTEND:20261103T140000Z\nSUMMARY:BLOQUEADO DESCANSO",
            "UID:3\nDTSTART:20261103T140000Z\nDTEND:20261103T150000Z\nSUMMARY:JOSE DE LA HOZ\\, 73A\\, TEL: 3001112233",
            "UID:4\nDTSTART:20261103T150000Z\nDTEND:20261103T160000Z\nSUMMARY:Reunión de equipo",
            "UID:5\nDTSTART:20261103T160000Z\nDTEND:20261103T170000Z\nSUMMARY:NO ASSSTTTIIO SOFIA MARTINEZ\\,12A\\,TI 1098765432"));

        Assert.Equal(2, r.Citas.Count);
        Assert.Equal(MarcaCita.NoAsistio, r.Citas[0].Marca);
        Assert.Equal(MarcaCita.Ninguna, r.Citas[1].Marca);          // muy mal escrita: no se adivina…
        Assert.Contains(r.Avisos, a => a.Contains("NO ASSSTTTIIO")); // …se avisa
        var nr = Assert.Single(r.NoReconocidos);
        Assert.Contains("JOSE", nr.Titulo);
        Assert.Equal(2, r.Descartados);
    }

    // ───────────── Calendario real (fuera de git) ─────────────

    internal const string CalendarioReal = "../base de seguimiento/alfaroyilmar@gmail.com.ical.zip";

    /// <summary>Solo totales: los datos de los pacientes no se copian al repositorio.</summary>
    [FactConMuestra(CalendarioReal)]
    public void CalendarioReal_LeeTodasLasCitas()
    {
        var r = LectorCalendario.Leer(Muestras.Ruta(CalendarioReal));

        Assert.Equal(914, r.Citas.Count);           // 911 eventos con documento, con las 3 series desplegadas (12) en vez de 3 + 6 excepciones
        Assert.Equal(62, r.Citas.Count(c => c.Marca == MarcaCita.NoAsistio));
        Assert.Equal(0, r.Citas.Count(c => c.Marca == MarcaCita.Cancelada));
        Assert.Empty(r.Avisos);                     // ningún título dudoso
        Assert.Single(r.NoReconocidos);             // «PACIENTE» sin datos
        Assert.Equal(85, r.Citas.Select(c => c.Paciente.Documento).Distinct().Count());
        Assert.All(r.Citas.GroupBy(c => c.Paciente.Documento),
                   g => Assert.Single(g.Select(c => TextoUtil.Normalizar(c.Paciente.Nombre)).Distinct()));
    }
}

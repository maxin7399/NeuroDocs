using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Importación del calendario a la base: sin duplicar, sin pisar y sin perder lo borrado.</summary>
public class RegistroCitasTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly BaseDatos _bd;
    private readonly RegistroCitas _citas;
    private readonly RegistroPacientes _pacientes;
    private static readonly DateTime Ahora = new(2026, 11, 15, 12, 0, 0);

    public RegistroCitasTests()
    {
        _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        _bd.Inicializar();
        _citas = new RegistroCitas(_bd);
        _pacientes = new RegistroPacientes(_bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private const string Laura = @"LAURA PEREZ RIOS\,48A\,CC 1234567890\,TEL:3000000000";
    private const string Sofia = @"SOFIA MARTINEZ GOMEZ\,12A\,TI 1098765432";

    private static string Evento(string uid, int dia, string titulo, int hora = 9, int minutos = 60) =>
        $"UID:{uid}\nDTSTART;TZID=America/Bogota:202611{dia:00}T{hora:00}0000\n" +
        $"DTEND;TZID=America/Bogota:202611{dia:00}T{hora + minutos / 60:00}{minutos % 60:00}00\nSUMMARY:{titulo}";

    private static ResultadoCalendario Calendario(params string[] eventos) =>
        LectorCalendario.LeerTexto("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" +
            string.Concat(eventos.Select(e => "BEGIN:VEVENT\r\n" + e.Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n");

    private ResumenImportacion Importar(ResultadoCalendario cal, bool simular = false) =>
        _citas.Importar(cal, null, AutorCambio.Importacion, Ahora, simular);

    [Fact]
    public void PrimeraImportacion_CreaPacientesYCitas_LoPasadoNoQuedaPendiente()
    {
        var r = Importar(Calendario(Evento("a", 3, Laura), Evento("b", 20, Laura), Evento("c", 4, Sofia, minutos: 30)));

        Assert.True(r.PrimeraImportacion);
        Assert.Equal(3, r.Nuevas);
        Assert.Equal(2, r.PacientesNuevos.Count);
        var laura = _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        Assert.Equal("Laura Perez Rios", laura[ColumnasPaciente.Nombre]);
        Assert.Equal("48 años", laura[ColumnasPaciente.Edad]);

        var citas = _citas.DePaciente(laura.Id);
        Assert.Equal(["NO_APLICA", "PENDIENTE"], citas.OrderBy(c => c.Inicio).Select(c => c.Evolucion));
        // La evolución se pide cuando la asistencia está marcada (app o Excel), no solo porque pasó la hora.
        Assert.Empty(_citas.EvolucionesPendientes(new DateTime(2026, 11, 30)));
        _citas.MarcarAsistencia(citas.OrderBy(c => c.Inicio).Last().Id, EstadoCita.Normal, AutorCambio.Usuario);
        Assert.Single(_citas.EvolucionesPendientes(new DateTime(2026, 11, 30)));
    }

    [Fact]
    public void ReimportarIgual_NoDuplica()
    {
        var cal = Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura));
        Importar(cal);
        var r = Importar(cal);

        Assert.False(r.PrimeraImportacion);
        Assert.Equal(0, r.Nuevas);
        Assert.Equal(2, r.SinCambios);
        Assert.Equal(2, _citas.Entre(new(2026, 11, 1), new(2026, 12, 1)).Count);
    }

    [Fact]
    public void SegundaImportacion_LoNuevoPasadoSiQuedaPendiente()
    {
        Importar(Calendario(Evento("a", 3, Laura)));
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura)));

        var b = _citas.Entre(new(2026, 11, 10), new(2026, 11, 11)).Single();
        Assert.Equal("PENDIENTE", b.Evolucion);
    }

    [Fact]
    public void MarcaYHora_SeActualizan()
    {
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura)));
        var r = Importar(Calendario(Evento("a", 3, "NO ASISTIO " + Laura), Evento("b", 10, Laura, hora: 14)));

        Assert.Equal(2, r.Actualizadas);
        var citas = _citas.Entre(new(2026, 11, 1), new(2026, 12, 1));
        Assert.Equal(EstadoCita.NoAsistio, citas.Single(c => c.Uid == "a").EstadoCita);
        Assert.Equal(14, citas.Single(c => c.Uid == "b").FechaInicio.Hour);
    }

    [Fact]
    public void BorradaDelCalendario_QuedaEliminada_YSiVuelveSeRestaura()
    {
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura), Evento("c", 17, Laura)));
        var r1 = Importar(Calendario(Evento("a", 3, Laura), Evento("c", 17, Laura)));
        Assert.Equal(1, r1.Eliminadas);
        Assert.Empty(_citas.Entre(new(2026, 11, 10), new(2026, 11, 11))); // no se borra de la base: queda marcada

        var r2 = Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura), Evento("c", 17, Laura)));
        Assert.Equal(1, r2.Restauradas);
        Assert.Single(_citas.Entre(new(2026, 11, 10), new(2026, 11, 11)));
    }

    [Fact]
    public void FueraDelRangoImportado_NoSeElimina()
    {
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 20, Laura)));
        var r = Importar(Calendario(Evento("b", 20, Laura))); // el archivo nuevo empieza el 20: lo del 3 no se toca

        Assert.Equal(0, r.Eliminadas);
    }

    [Fact]
    public void VistaPrevia_NoGuardaNada()
    {
        var r = Importar(Calendario(Evento("a", 3, Laura)), simular: true);

        Assert.Equal(1, r.Nuevas);
        Assert.Single(r.PacientesNuevos);
        Assert.Null(_pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890")));
        Assert.True(Importar(Calendario(Evento("a", 3, Laura))).PrimeraImportacion);
    }

    [Fact]
    public void PacienteExistente_ElTituloNoPisaEdadNiTelefono()
    {
        Importar(Calendario(Evento("a", 3, Laura)));
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, @"LAURA PEREZ RIOS\,49A\,CC 1234567890\,TEL:3119999999")));

        var laura = _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        Assert.Equal("48 años", laura[ColumnasPaciente.Edad]);
        Assert.Equal("3000000000", laura[ColumnasPaciente.Telefonos]);
    }

    [Fact]
    public void MarcaIlegible_NoEnsuciaElNombre()
    {
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura), Evento("c", 17, "NO ASSSTTTIIO " + Laura)));

        var laura = _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        Assert.Equal("Laura Perez Rios", laura[ColumnasPaciente.Nombre]);
    }

    [Fact]
    public void AsistenciaMarcadaEnLaApp_NoSePisaAlReimportar()
    {
        var cal = Calendario(Evento("a", 3, Laura), Evento("b", 10, Laura));
        Importar(cal);
        var b = _citas.Entre(new(2026, 11, 10), new(2026, 11, 11)).Single();

        _citas.MarcarAsistencia(b.Id, EstadoCita.NoAsistio, AutorCambio.Usuario);
        var r = Importar(cal);

        var despues = _citas.Entre(new(2026, 11, 10), new(2026, 11, 11)).Single();
        Assert.Equal(EstadoCita.NoAsistio, despues.Marcada);
        Assert.Equal(OrigenAsistencia.App, despues.Origen);
        Assert.Equal(EstadoCita.Normal, despues.EstadoCita); // lo del calendario queda aparte
        Assert.Empty(r.Avisos); // el calendario no cambió: no hay nada que avisar
        Assert.DoesNotContain(_citas.EvolucionesPendientes(new DateTime(2026, 11, 30)), c => c.Id == b.Id);
    }

    [Fact]
    public void CalendarioContradiceLoMarcado_QuedaPorRevisarSinCambiar()
    {
        Importar(Calendario(Evento("a", 3, Laura)));
        var a = _citas.Entre(new(2026, 11, 1), new(2026, 12, 1)).Single();
        _citas.MarcarAsistencia(a.Id, EstadoCita.Normal, AutorCambio.Usuario);

        var r = Importar(Calendario(Evento("a", 3, "NO ASISTIO " + Laura)));

        var despues = _citas.Entre(new(2026, 11, 1), new(2026, 12, 1)).Single();
        Assert.Equal(EstadoCita.Normal, despues.Marcada);
        Assert.Equal(EstadoCita.NoAsistio, despues.EstadoCita);
        Assert.Contains(r.Avisos, x => x.Contains("«no asistió»") && x.Contains("por revisar"));
        var revision = Assert.Single(_citas.PorRevisar(new(2026, 11, 1), new(2026, 12, 1))).Revision;
        Assert.Equal([RevisionAsistencia.App, RevisionAsistencia.Calendario], revision.Opciones.Select(o => o.Fuente));

        // Se decide por el calendario: queda «no asistió», marcada en la app, sin revisión pendiente.
        _citas.Resolver(a.Id, revision.Opciones[1], AutorCambio.Usuario);
        Assert.Equal(EstadoCita.NoAsistio, _citas.Obtener(a.Id)!.Marcada);
        Assert.Empty(_citas.PorRevisar(new(2026, 11, 1), new(2026, 12, 1)));
    }

    [Fact]
    public void ElCalendarioNoMarcaLaAsistencia()
    {
        Importar(Calendario(Evento("a", 3, "NO ASISTIO " + Laura), Evento("b", 5, Laura)));

        var citas = _citas.Entre(new(2026, 11, 1), new(2026, 12, 1));
        Assert.All(citas, c => Assert.Null(c.Marcada));
        Assert.Equal(EstadoCita.NoAsistio, citas[0].EstadoCita); // queda como pista
    }

    [Fact]
    public void QuitarLaMarca_QuedaSinMarcar_YDeshacerLaDevuelve()
    {
        Importar(Calendario(Evento("a", 3, Laura)));
        var a = _citas.Entre(new(2026, 11, 1), new(2026, 12, 1)).Single();
        _citas.MarcarAsistencia(a.Id, EstadoCita.Cancelada, AutorCambio.Usuario);
        var marcada = _citas.Obtener(a.Id)!;

        _citas.MarcarAsistencia(a.Id, null, AutorCambio.Usuario);
        Assert.Null(_citas.Obtener(a.Id)!.Marcada);
        Assert.Null(_citas.Obtener(a.Id)!.Origen);

        _citas.Restaurar(marcada, AutorCambio.Usuario);
        Assert.Equal(EstadoCita.Cancelada, _citas.Obtener(a.Id)!.Marcada);
    }

    [Fact]
    public void MarcarEvolucion_SaleDePendientes()
    {
        Importar(Calendario(Evento("b", 20, Laura)));
        _citas.MarcarAsistencia(_citas.Entre(new(2026, 11, 1), new(2026, 12, 1)).Single().Id, EstadoCita.Normal, AutorCambio.Usuario);
        var cita = _citas.EvolucionesPendientes(new DateTime(2026, 11, 30)).Single();

        _citas.MarcarEvolucion(cita.Id, EstadoEvolucion.Subida, AutorCambio.Usuario, new DateTime(2026, 11, 21));

        Assert.Empty(_citas.EvolucionesPendientes(new DateTime(2026, 11, 30)));
    }
    [Fact]
    public void Reprogramar_MueveLaCita_YElCalendarioNoLaDevuelve()
    {
        var cal = Calendario(Evento("a", 3, Laura), Evento("b", 3, Sofia, hora: 11));
        Importar(cal);
        var laura = _pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        var antes = _citas.DePaciente(laura.Id).Single();

        // A las 10:30 del mismo día, 45 minutos: se cruza con la de Sofía (11:00).
        var agenda = _citas.DelDia(new DateOnly(2026, 11, 3));
        Assert.Equal(2, agenda.Count);
        var cruce = Assert.Single(RegistroCitas.Cruces(agenda, new DateTime(2026, 11, 3, 10, 30, 0), new DateTime(2026, 11, 3, 11, 15, 0), antes.Id));
        Assert.Equal("Sofia Martinez Gomez", cruce.Paciente);
        Assert.Empty(RegistroCitas.Cruces(agenda, new DateTime(2026, 11, 3, 10, 0, 0), new DateTime(2026, 11, 3, 11, 0, 0), antes.Id));

        _citas.Reprogramar(antes.Id, new DateTime(2026, 11, 5, 14, 15, 0), 45, AutorCambio.Usuario);
        var movida = _citas.Obtener(antes.Id)!;
        Assert.Equal("2026-11-05T14:15:00", movida.Inicio);
        Assert.Equal("2026-11-05T15:00:00", movida.Fin);
        Assert.Equal(45, movida.Minutos);

        // El calendario sigue diciendo el día 3 a las 9: no la devuelve.
        Importar(cal);
        Assert.Equal("2026-11-05T14:15:00", _citas.Obtener(antes.Id)!.Inicio);

        // Deshacer.
        _citas.RestaurarHorario(antes, AutorCambio.Usuario);
        var vuelta = _citas.Obtener(antes.Id)!;
        Assert.Equal(antes.Inicio, vuelta.Inicio);
        Assert.Equal(antes.CamposEditados, vuelta.CamposEditados);
    }

    [Fact]
    public void CitaCancelada_NoOcupaEspacio()
    {
        Importar(Calendario(Evento("a", 3, Laura), Evento("b", 3, Sofia)));
        var agenda = _citas.DelDia(new DateOnly(2026, 11, 3));
        var sofia = agenda.Single(x => x.Paciente.StartsWith("Sofia"));
        _citas.MarcarAsistencia(sofia.Cita.Id, EstadoCita.Cancelada, AutorCambio.Usuario);
        var laura = agenda.Single(x => x.Paciente.StartsWith("Laura"));

        Assert.Empty(RegistroCitas.Cruces(_citas.DelDia(new DateOnly(2026, 11, 3)), laura.Cita.FechaInicio, laura.Cita.FechaFin, laura.Cita.Id));
    }
}

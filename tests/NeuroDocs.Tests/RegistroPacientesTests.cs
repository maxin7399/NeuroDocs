using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class RegistroPacientesTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();
    private readonly RegistroPacientes _pacientes;
    private readonly RegistroOrdenes _ordenes;
    private readonly BaseDatos _bd;

    public RegistroPacientesTests()
    {
        var bd = _bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        bd.Inicializar();
        _pacientes = new RegistroPacientes(bd);
        _ordenes = new RegistroOrdenes(bd);
    }

    public void Dispose() => _carpeta.Dispose();

    private static DatosPaciente Ecc(string nombre = "Laura Marcela Pérez Ríos", string edad = "48 años", string? telefonos = null)
    {
        var campos = new Dictionary<string, string>
        {
            [CamposPaciente.Nombre] = nombre,
            [CamposPaciente.Identificacion] = "C.C. 1234567890, Barranquilla – Atlántico.",
            [CamposPaciente.Edad] = edad,
            [CamposPaciente.Genero] = "Femenino",
        };
        if (telefonos is not null) campos[CamposPaciente.Telefonos] = telefonos;
        return new DatosPaciente(campos, ["Trastorno cognoscitivo leve."]);
    }

    private static DatosOrden OrdenCobro(string numero = "2696-000000001", int dia = 23, int mes = 11) => new(
        TipoOrden.OrdenCobro, "1234567890", 10, 1, "F067", "TRASTORNO COGNOSCITIVO LEVE",
        CantidadAutorizada: 10, NumeroOrden: numero, FechaOrden: new DateOnly(2026, mes, dia),
        TipoCopago: "EXENTO", TipoDocumento: "CC");

    // ───────────── Pacientes ─────────────

    private ResultadoRegistro ConDiagnostico(string diagnostico, FuenteClinica fuente) =>
        _pacientes.Registrar(new DocumentoIdentidad("CC", "1234567890"),
            new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = "Laura Pérez Ríos", [ColumnasPaciente.Diagnostico] = diagnostico },
            AutorCambio.Importacion, fuentes: new Dictionary<string, FuenteClinica> { [ColumnasPaciente.Diagnostico] = fuente });

    [Fact]
    public void Diagnostico_ManDaLaHistoriaClinica_LuegoLaCups_LuegoLaOrdenDeCobro()
    {
        var r = ConDiagnostico("Trastorno cognoscitivo leve", FuenteClinica.OrdenCobro);
        Assert.Equal(FuenteClinica.OrdenCobro, r.Paciente!.Fuente(ColumnasPaciente.Diagnostico));

        // La CUPS está por encima de la orden de cobro: reemplaza sin preguntar.
        r = ConDiagnostico("Demencia en la enfermedad de Alzheimer", FuenteClinica.Cups);
        Assert.Empty(r.Diferencias);
        Assert.Equal("Demencia en la enfermedad de Alzheimer", r.Paciente![ColumnasPaciente.Diagnostico]);

        // La historia clínica, por encima de todo.
        r = ConDiagnostico("Deterioro cognitivo posterior a ACV", FuenteClinica.Historia);
        Assert.Empty(r.Diferencias);
        Assert.Equal(FuenteClinica.Historia, r.Paciente!.Fuente(ColumnasPaciente.Diagnostico));

        // Una fuente menor no lo cambia ni pregunta.
        r = ConDiagnostico("Otro diagnóstico de la orden", FuenteClinica.OrdenCobro);
        Assert.Empty(r.Diferencias);
        Assert.Equal("Deterioro cognitivo posterior a ACV", r.Paciente![ColumnasPaciente.Diagnostico]);

        // Otra historia con otro diagnóstico: eso sí lo decide el profesional.
        r = ConDiagnostico("Trastorno neurocognoscitivo mayor", FuenteClinica.Historia);
        Assert.Equal(ColumnasPaciente.Diagnostico, Assert.Single(r.Diferencias).Columna);
    }

    [Fact]
    public void Sincronizar_PacienteNuevo_LoCreaConLosDatosDelEccYLaOrden()
    {
        var r = _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario);

        Assert.True(r.Exito);
        Assert.True(r.Nuevo);
        var p = r.Paciente!;
        Assert.Equal("CC", p.TipoDocumento);
        Assert.Equal("1234567890", p.Documento);
        Assert.Equal("Laura Marcela Pérez Ríos", p.Nombre);
        Assert.Equal("Trastorno cognoscitivo leve", p[ColumnasPaciente.Diagnostico]);
        Assert.Equal("F067", p[ColumnasPaciente.Cie10]);
        Assert.Equal("EXENTO", p[ColumnasPaciente.TipoCopago]);
    }

    [Fact]
    public void Sincronizar_NombreConPuntoFinal_SeGuardaSinElPunto()
    {
        // El ECC cierra cada campo con punto: «Nombre: Laura Marcela Pérez Ríos.»
        var r = _pacientes.Sincronizar(Ecc("Laura Marcela Pérez Ríos. "), OrdenCobro(), AutorCambio.Usuario);

        Assert.Equal("Laura Marcela Pérez Ríos", r.Paciente!.Nombre);
    }

    [Fact]
    public void Sincronizar_NombreGuardadoConPunto_SeCorrigeSinAvisarDiferencia()
    {
        var p = _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario).Paciente!;
        using (var c = _bd.Abrir()) // como lo guardaba la versión 1.5.x
            Dapper.SqlMapper.Execute(c, "UPDATE pacientes SET nombre = 'Laura Marcela Pérez Ríos.' WHERE id = @id;", new { id = p.Id });

        var r = _pacientes.Sincronizar(Ecc("Laura Marcela Pérez Ríos."), OrdenCobro(), AutorCambio.Usuario);

        Assert.Empty(r.Diferencias);
        Assert.Equal("Laura Marcela Pérez Ríos", r.Paciente!.Nombre);
    }

    [Fact]
    public void Sincronizar_DosVeces_NoDuplicaNiAvisa()
    {
        _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario);
        var r = _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario);

        Assert.False(r.Nuevo);
        Assert.Empty(r.Diferencias);
        Assert.Empty(r.Completados);
        Assert.Single(_pacientes.Todos());
    }

    [Fact]
    public void Sincronizar_Existente_CompletaLoVacioYDevuelveLoDistintoSinAplicarlo()
    {
        _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);

        var r = _pacientes.Sincronizar(Ecc(edad: "49 años", telefonos: "3000000000"), null, AutorCambio.Usuario);

        Assert.Contains("Teléfonos", r.Completados);
        var d = Assert.Single(r.Diferencias);
        Assert.Equal(ColumnasPaciente.Edad, d.Columna);
        Assert.Equal("48 años", d.ValorGuardado);
        Assert.Equal("49 años", d.ValorNuevo);
        Assert.Equal("48 años", r.Paciente![ColumnasPaciente.Edad]); // no se aplicó

        Assert.Equal(1, _pacientes.AplicarDiferencias(r.Paciente.Id, r.Diferencias, AutorCambio.Usuario));
        Assert.Equal("49 años", _pacientes.Obtener(r.Paciente.Id)![ColumnasPaciente.Edad]);
    }

    [Fact]
    public void SoloCambianMayusculasOTildes_SeQuedaElMejorEscrito()
    {
        var correo = _pacientes.RegistrarDesdeCorreo(
            "PACIENTE LAURA MARCELA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000", AutorCambio.Usuario);
        Assert.Equal("Laura Marcela Perez Rios", correo.Paciente!.Nombre);

        var r = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);

        Assert.Empty(r.Diferencias);
        Assert.Equal("Laura Marcela Pérez Ríos", r.Paciente!.Nombre);
    }

    [Fact]
    public void CampoEditadoAMano_NoLoCambiaUnPdf()
    {
        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;
        Assert.True(_pacientes.TryEditar(id, ColumnasPaciente.Edad, "50 años", AutorCambio.Usuario, out _));

        var r = _pacientes.Sincronizar(Ecc(edad: "48 años"), null, AutorCambio.Usuario);

        var d = Assert.Single(r.Diferencias);
        Assert.True(d.EditadoAMano);
        Assert.Equal("50 años", r.Paciente![ColumnasPaciente.Edad]);
        Assert.Contains(ColumnasPaciente.Edad, r.Paciente.CamposEditados);
    }

    [Fact]
    public void Editar_ValidaYRegistraElCambio()
    {
        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;

        Assert.True(_pacientes.TryEditar(id, ColumnasPaciente.Modalidad, "virtual", AutorCambio.Claude, out _));
        Assert.True(_pacientes.TryEditar(id, ColumnasPaciente.TipoCopago, "11,5%", AutorCambio.Usuario, out _));
        Assert.False(_pacientes.TryEditar(id, ColumnasPaciente.Modalidad, "a domicilio", AutorCambio.Usuario, out var e1));
        Assert.Contains("PRESENCIAL o VIRTUAL", e1);
        Assert.False(_pacientes.TryEditar(id, ColumnasPaciente.Nombre, " ", AutorCambio.Usuario, out _));
        Assert.False(_pacientes.TryEditar(id, "id", "5", AutorCambio.Usuario, out _));

        var p = _pacientes.Obtener(id)!;
        Assert.Equal("VIRTUAL", p[ColumnasPaciente.Modalidad]);
        Assert.Equal("11.5", p[ColumnasPaciente.TipoCopago]);

        var historial = RegistroCambiosDe(id);
        Assert.Contains(historial, c => c.Campo == ColumnasPaciente.Modalidad && c.Autor == "CLAUDE" && c.ValorNuevo == "VIRTUAL");
    }

    [Fact]
    public void Editar_DocumentoDeOtroPaciente_DaError()
    {
        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;
        _pacientes.RegistrarDesdeCorreo("PACIENTE OTRA PERSONA,30A,CC 999888777,TEL:3000000001", AutorCambio.Usuario);

        Assert.False(_pacientes.TryEditar(id, ColumnasPaciente.Documento, "999.888.777", AutorCambio.Usuario, out var error));
        Assert.Contains("otro paciente", error);
    }

    [Fact]
    public void Correo_CreaPacienteConModalidadFechaYFranja()
    {
        var r = _pacientes.RegistrarDesdeCorreo("""
            MODALIDAD: PRESENCIAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 2:00 PM A 3:00 PM
            PACIENTE JOSE DE LA HOZ,73A,CC 22333444,TEL:3001112233
            """, AutorCambio.Usuario);

        Assert.True(r.Nuevo);
        var p = r.Paciente!;
        Assert.Equal("Jose de la Hoz", p.Nombre);
        Assert.Equal("73 años", p[ColumnasPaciente.Edad]);
        Assert.Equal("PRESENCIAL", p[ColumnasPaciente.Modalidad]);
        Assert.Equal("2026-11-02", p[ColumnasPaciente.FechaInicio]);
        Assert.Equal("Lunes 14:00–15:00", p[ColumnasPaciente.FranjaHoraria]);
    }

    [Fact]
    public void Correo_Invalido_DevuelveError()
    {
        var r = _pacientes.RegistrarDesdeCorreo("Hola, sin datos", AutorCambio.Usuario);

        Assert.False(r.Exito);
        Assert.Empty(_pacientes.Todos());
    }

    [Fact]
    public void Buscar_SinTildesEnCualquierOrdenOPorDocumento()
    {
        _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario);
        _pacientes.RegistrarDesdeCorreo("PACIENTE JOSE DE LA HOZ,73A,CC 22333444,TEL:3001112233", AutorCambio.Usuario);

        Assert.Equal("Laura Marcela Pérez Ríos", Assert.Single(_pacientes.Buscar("perez laura")).Nombre);
        Assert.Equal("Jose de la Hoz", Assert.Single(_pacientes.Buscar("22.333")).Nombre);
        Assert.Equal(2, _pacientes.Buscar("").Count);
    }

    // ───────────── Órdenes ─────────────

    private long CrearLaura() => _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario).Paciente!.Id;

    [Fact]
    public void Orden_SeRegistraConElMesPropuesto()
    {
        long id = CrearLaura();

        var r = _ordenes.Registrar(id, OrdenCobro(), null, AutorCambio.Usuario);

        Assert.Equal(EstadoOrden.Registrada, r.Estado);
        var guardada = Assert.Single(_ordenes.DePaciente(id));
        Assert.Equal("2026-12", guardada.Mes); // expedida el 23 de noviembre → diciembre
        Assert.Equal("2696-000000001", guardada.Numero);
        Assert.Equal("2026-11-23", guardada.FechaOrden);
    }

    [Fact]
    public void Orden_LaMismaDosVeces_YaEstaba()
    {
        long id = CrearLaura();
        _ordenes.Registrar(id, OrdenCobro(), null, AutorCambio.Usuario);

        var r = _ordenes.Registrar(id, OrdenCobro(), null, AutorCambio.Usuario);

        Assert.Equal(EstadoOrden.YaRegistrada, r.Estado);
        Assert.Single(_ordenes.DePaciente(id));
    }

    [Fact]
    public void Orden_RepetidaEnOtroMes_AvisaQueNoSePaga()
    {
        long id = CrearLaura();
        _ordenes.Registrar(id, OrdenCobro(), null, AutorCambio.Usuario);

        var r = _ordenes.Registrar(id, OrdenCobro(), new DateOnly(2027, 1, 1), AutorCambio.Usuario);

        Assert.Equal(EstadoOrden.Repetida, r.Estado);
        Assert.Contains("Diciembre 2026", r.Mensaje);
        Assert.Contains("no se paga", r.Mensaje);
        Assert.Single(_ordenes.DePaciente(id));
    }

    [Fact]
    public void Orden_RepetidaEnOtroPaciente_DiceDeQuien()
    {
        long laura = CrearLaura();
        long jose = _pacientes.RegistrarDesdeCorreo("PACIENTE JOSE DE LA HOZ,73A,CC 22333444,TEL:3001112233", AutorCambio.Usuario).Paciente!.Id;
        _ordenes.Registrar(laura, OrdenCobro(), null, AutorCambio.Usuario);

        var r = _ordenes.Registrar(jose, OrdenCobro(), null, AutorCambio.Usuario);

        Assert.Equal(EstadoOrden.Repetida, r.Estado);
        Assert.Contains("Laura Marcela Pérez Ríos", r.Mensaje);
    }

    [Fact]
    public void OrdenCups_SinNumero_NoSeDuplica()
    {
        long id = CrearLaura();
        var cups = new DatosOrden(TipoOrden.SolicitudServicio, "1234567890", 10, 3, "F067", "TRASTORNO COGNOSCITIVO LEVE");

        Assert.Equal(EstadoOrden.Registrada, _ordenes.Registrar(id, cups, null, AutorCambio.Usuario).Estado);
        Assert.Equal(EstadoOrden.YaRegistrada, _ordenes.Registrar(id, cups, null, AutorCambio.Usuario).Estado);
    }

    [Fact]
    public void Simular_NoGuardaNada()
    {
        var nuevo = _pacientes.Sincronizar(Ecc(), OrdenCobro(), AutorCambio.Usuario, simular: true);
        Assert.True(nuevo.Nuevo);
        Assert.Null(nuevo.Paciente);
        Assert.Empty(_pacientes.Todos());

        long id = _pacientes.Sincronizar(Ecc(), null, AutorCambio.Usuario).Paciente!.Id;
        var simulado = _pacientes.Sincronizar(Ecc(edad: "49 años", telefonos: "3000000000"), null, AutorCambio.Usuario, simular: true);

        Assert.Single(simulado.Diferencias);
        Assert.Contains("Teléfonos", simulado.Completados);
        Assert.Null(_pacientes.Obtener(id)![ColumnasPaciente.Telefonos]); // no se completó de verdad
        Assert.Single(RegistroCambiosDe(id));                              // solo la creación
    }

    [Fact]
    public void VerificarOrden_AvisaSinRegistrar()
    {
        long laura = CrearLaura();
        Assert.Equal(EstadoOrden.Registrada, _ordenes.Verificar(laura, OrdenCobro(), null).Estado);
        _ordenes.Registrar(laura, OrdenCobro(), null, AutorCambio.Usuario);

        Assert.Equal(EstadoOrden.YaRegistrada, _ordenes.Verificar(laura, OrdenCobro(), null).Estado);
        Assert.Equal(EstadoOrden.Repetida, _ordenes.Verificar(null, OrdenCobro(), null).Estado); // paciente aún no registrado
        Assert.Equal(EstadoOrden.Repetida, _ordenes.Verificar(laura, OrdenCobro(), new DateOnly(2027, 2, 1)).Estado);
        Assert.Single(_ordenes.DePaciente(laura));
    }

    private IReadOnlyList<Cambio> RegistroCambiosDe(long id)
    {
        var bd = new BaseDatos(_carpeta.Archivo("neurodocs.db"));
        using var c = bd.Abrir();
        return RegistroCambios.Historial(c, "pacientes", id);
    }
}

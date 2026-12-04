using Dapper;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

/// <summary>Estándares de nombre de los archivos (decisión del profesional, 4 de diciembre de 2026).</summary>
public class EstandaresNombreTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();
    private readonly Entorno _entorno;

    public EstandaresNombreTests() => _entorno = Entorno.Real(_tmp.Archivo("neurodocs.db"), _tmp.Archivo("Pacientes"));

    public void Dispose()
    {
        _entorno.Dispose();
        _tmp.Dispose();
    }

    [Theory]
    [InlineData(TipoArchivo.HistoriaClinica, "LauraMarcelaPérezRíosECC")]
    [InlineData(TipoArchivo.Cups, "LauraMarcelaPérezRíosCUPS")]
    [InlineData(TipoArchivo.OrdenCobro, "LauraMarcelaPérezRíosOrdRehaDiciembre2026")]
    [InlineData(TipoArchivo.Consentimiento, "LauraMarcelaPérezRíosConsentimiento")]
    [InlineData(TipoArchivo.Plan, "LauraMarcelaPérezRíosPlanRehaDiciembre2026")]
    [InlineData(TipoArchivo.Evolucion, "LauraMarcelaPérezRíosEVMDiciembre2026")]
    public void Predeterminados_SonLosDelProfesional(TipoArchivo tipo, string esperado) =>
        Assert.Equal(esperado, PlantillaNombre.Aplicar(PlantillaNombre.Predeterminada(tipo), PlantillaNombre.Ejemplo));

    [Theory]
    [InlineData("{Nombre}_{Mes:MM-yyyy}", "LauraMarcelaPérezRíos_12-2026")]
    [InlineData("{Documento} {NombreConEspacios} {Mes:MMM yy}", "1234567890 Laura Marcela Pérez Ríos Dic 26")]
    [InlineData("{TipoDocumento}{Documento}-{Fecha:yyyyMMdd}-{Cie10}", "CC1234567890-20261203-F067")]
    [InlineData("{Nombre}{Historia}{Mes:M}", "LauraMarcelaPérezRíosECC12")]
    public void Personalizado_ConDatosTextoYFechas(string plantilla, string esperado)
    {
        Assert.Null(PlantillaNombre.Error(plantilla));
        Assert.Equal(esperado, PlantillaNombre.Aplicar(plantilla, PlantillaNombre.Ejemplo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{Nombre}{Edad}")]
    [InlineData("{Nombre}{Mes:}")]
    [InlineData("{Nombre:xx}")]
    [InlineData("{Nombre}CUPS?")]
    [InlineData("CUPS{Mes:MMMMyyyy}")]
    [InlineData("{Nombre}{Mes")]
    public void Plantillas_QueNoSirven_DicenPorQue(string plantilla) => Assert.NotNull(PlantillaNombre.Error(plantilla));

    [Theory]
    [InlineData("JuanCarlosRuizGomezAD5.pdf", "AD5")]
    [InlineData("LauraPerezRiosEcc.pdf", "ECC")]
    [InlineData("Historia AD4 de Juan.pdf", "AD4")]
    [InlineData("RebeccaGomez.pdf", "ECC")]
    [InlineData("HistoriaClinica.pdf", "ECC")]
    public void TipoDeHistoria_PorElNombreDelArchivo(string archivo, string esperado) =>
        Assert.Equal(esperado, TipoHistoria.Detectar([], archivo));

    [Fact]
    public void TipoDeHistoria_ElTituloMandaSobreElNombre()
    {
        Assert.Equal("ECC", TipoHistoria.Detectar(["historia clinica", "evaluacion del componente cognitivo"], "PacienteAD5.pdf"));
        Assert.Equal("AD5", TipoHistoria.Detectar(["administracion / aplicacion de pruebas neuropsicologicas- ayuda"], "Paciente.pdf"));
        Assert.Equal("AD4", TipoHistoria.Detectar(["prueba cognitiva - ayuda diagnostica"], "PacienteAD4.pdf"));
    }

    [Fact]
    public void CambiarUnEstandar_RenombraLosArchivosGuardados()
    {
        var laura = _entorno.Pacientes.RegistrarDesdeCorreo("""
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 9:00 AM A 10:00 AM
            PACIENTE LAURA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
            """, AutorCambio.Importacion).Paciente!;
        string original = _tmp.Archivo("cups-cualquiera.pdf");
        File.WriteAllText(original, "%PDF ficticio");
        // Como quedaban antes: con el nombre con que llegó.
        string relativa = _entorno.Documentos.CopiarAlExpediente(original, laura, "2026-11");
        long id = _entorno.RegistroDocumentos.Registrar(laura.Id, ClaseDocumento.Cups, "2026-11", relativa, null, null, AutorCambio.Usuario);

        var r = _entorno.Nombres.AplicarATodos(_entorno.Documentos);
        Assert.Equal(1, r.Renombrados);
        var doc = _entorno.RegistroDocumentos.DePaciente(laura.Id).Single(d => d.Id == id);
        Assert.EndsWith(@"2026-11\LauraPerezRiosCUPS.pdf", doc.RutaPdf);
        Assert.False(_entorno.Documentos.Existe(relativa));

        _entorno.Nombres.Guardar(TipoArchivo.Cups, "{Documento}-CUPS-{Mes:MM-yyyy}", AutorCambio.Usuario);
        r = _entorno.Nombres.AplicarATodos(_entorno.Documentos, [TipoArchivo.Cups]);
        Assert.Equal(1, r.Renombrados);
        doc = _entorno.RegistroDocumentos.DePaciente(laura.Id).Single(d => d.Id == id);
        Assert.EndsWith(@"2026-11\1234567890-CUPS-11-2026.pdf", doc.RutaPdf);
        Assert.True(_entorno.Documentos.Existe(doc.RutaPdf));

        // Otra vez: ya está con el estándar.
        Assert.Equal(0, _entorno.Nombres.AplicarATodos(_entorno.Documentos).Renombrados);

        // Volver al predeterminado.
        _entorno.Nombres.Guardar(TipoArchivo.Cups, null, AutorCambio.Usuario);
        Assert.True(_entorno.Nombres.EsPredeterminada(TipoArchivo.Cups));
    }

    [Fact]
    public void HistoriaSinTipo_SeDetectaPorElNombreOriginal()
    {
        var laura = _entorno.Pacientes.RegistrarDesdeCorreo("""
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 9:00 AM A 10:00 AM
            PACIENTE LAURA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
            """, AutorCambio.Importacion).Paciente!;
        string original = _tmp.Archivo("LauraAD5.pdf");
        File.WriteAllText(original, "%PDF ficticio");
        string relativa = _entorno.Documentos.CopiarAlExpediente(original, laura, "2026-11");
        _entorno.RegistroDocumentos.Registrar(laura.Id, ClaseDocumento.Ecc, "2026-11", relativa, null, null, AutorCambio.Usuario,
                                              nombreOriginal: "LauraAD5.pdf");

        _entorno.Nombres.AplicarATodos(_entorno.Documentos);

        var doc = _entorno.RegistroDocumentos.DePaciente(laura.Id).Single();
        Assert.Equal("AD5", doc.Subtipo);
        Assert.EndsWith(@"2026-11\LauraPerezRiosAD5.pdf", doc.RutaPdf);
    }

    [Fact]
    public void ConEstandarInvalido_NoSeGuarda()
    {
        Assert.Throws<ArgumentException>(() => _entorno.Nombres.Guardar(TipoArchivo.Plan, "PlanReha", AutorCambio.Usuario));
        Assert.True(_entorno.Nombres.EsPredeterminada(TipoArchivo.Plan));
        using var c = _entorno.BaseDatos.Abrir();
        Assert.Equal(0, c.ExecuteScalar<int>("SELECT COUNT(*) FROM parametros WHERE clave LIKE 'nombre_archivo_%';"));
    }
}

using Dapper;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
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
        Assert.Equal("AD4", TipoHistoria.Detectar(["prueba cognitiva - ayuda diagnostica"], "PacienteEcc.pdf"));
    }

    [Fact]
    public void TipoDeHistoria_AvisaCuandoElTituloNoLoDice()
    {
        var porTitulo = TipoHistoria.Reconocer(["prueba cognitiva", "ayuda diagnostica"], "PacienteEcc.pdf");
        Assert.Equal(("AD4", true), (porTitulo.Sigla, porTitulo.PorTitulo));
        Assert.Null(porTitulo.Aviso("x.pdf"));

        var porNombre = TipoHistoria.Reconocer(["historia clinica"], "PacienteAD5.pdf");
        Assert.Equal(("AD5", OrigenTipoHistoria.NombreArchivo), (porNombre.Sigla, porNombre.Origen));
        Assert.NotNull(porNombre.Aviso("x.pdf"));

        var nada = TipoHistoria.Reconocer(["historia clinica"], "Paciente.pdf");
        Assert.Equal(("ECC", OrigenTipoHistoria.PorDefecto), (nada.Sigla, nada.Origen));
        Assert.NotNull(nada.Aviso("x.pdf"));
    }

    [Fact]
    public void TipoDeHistoria_CualquierAyudaDiagnosticaEsAD()
    {
        // Un título de ayuda diagnóstica que no conocemos: el número, del nombre del archivo.
        var conNumero = TipoHistoria.Reconocer(["otra evaluacion - ayuda diagnostica"], "PacienteAD6.pdf");
        Assert.Equal(("AD6", OrigenTipoHistoria.TituloYNombre), (conNumero.Sigla, conNumero.Origen));
        Assert.Null(conNumero.Aviso("x.pdf"));

        // El nombre dice ECC o nada: es una AD sin número, con aviso.
        foreach (string nombre in new[] { "PacienteEcc.pdf", "Paciente.pdf" })
        {
            var sinNumero = TipoHistoria.Reconocer(["otra evaluacion - ayuda diagnostica"], nombre);
            Assert.Equal(("AD", OrigenTipoHistoria.TituloSinNumero), (sinNumero.Sigla, sinNumero.Origen));
            Assert.NotNull(sinNumero.Aviso("x.pdf"));
        }
    }

    [Fact]
    public void HistoriasGuardadas_SeCorrigenPorElTitulo_UnaSolaVez()
    {
        var laura = _entorno.Pacientes.RegistrarDesdeCorreo("""
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 9:00 AM A 10:00 AM
            PACIENTE LAURA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
            """, AutorCambio.Importacion).Paciente!;
        // Una AD4 que quedó como ECC porque el archivo se llamaba «…Ecc».
        string original = _tmp.Archivo("LauraEcc.docx");
        using (var doc = WordprocessingDocument.Create(original, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var cuerpo = new Body();
            foreach (string texto in new[] { "PRUEBA COGNITIVA - AYUDA DIAGNÓSTICA", "Nombre: Laura Pérez Ríos" })
                cuerpo.Append(new Paragraph(new Run(new Text(texto))));
            doc.AddMainDocumentPart().Document = new Document(cuerpo);
        }
        string relativa = _entorno.Documentos.CopiarAlExpediente(original, laura, "2026-11");
        long id = _entorno.RegistroDocumentos.Registrar(laura.Id, ClaseDocumento.Ecc, "2026-11", null, relativa, null, AutorCambio.Usuario,
                                                        nombreOriginal: "LauraEcc.docx", subtipo: "ECC");
        new Parametros(_entorno.BaseDatos).Guardar("tipos_historia_por_titulo_revisados", "0", AutorCambio.Usuario);

        Assert.Equal(1, _entorno.Nombres.RevisarTiposHistoriaUnaVez(_entorno.Documentos));
        var guardado = _entorno.RegistroDocumentos.DePaciente(laura.Id).Single(d => d.Id == id);
        Assert.Equal("AD4", guardado.Subtipo);
        Assert.EndsWith(@"0DocumentosGenerales\LauraPerezRiosAD4.docx", guardado.RutaDocx);
        Assert.Equal(0, _entorno.Nombres.RevisarTiposHistoriaUnaVez(_entorno.Documentos));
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
        Assert.EndsWith(@"0DocumentosGenerales\LauraPerezRiosCUPS.pdf", doc.RutaPdf);
        Assert.False(_entorno.Documentos.Existe(relativa));
        Assert.False(Directory.Exists(Path.GetDirectoryName(_entorno.Documentos.Absoluta(relativa)))); // la carpeta del mes quedó vacía y se borró

        _entorno.Nombres.Guardar(TipoArchivo.Cups, "{Documento}-CUPS-{Mes:MM-yyyy}", AutorCambio.Usuario);
        r = _entorno.Nombres.AplicarATodos(_entorno.Documentos, [TipoArchivo.Cups]);
        Assert.Equal(1, r.Renombrados);
        doc = _entorno.RegistroDocumentos.DePaciente(laura.Id).Single(d => d.Id == id);
        Assert.EndsWith(@"0DocumentosGenerales\1234567890-CUPS-11-2026.pdf", doc.RutaPdf);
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
        Assert.EndsWith(@"0DocumentosGenerales\LauraPerezRiosAD5.pdf", doc.RutaPdf);
    }

    [Fact]
    public void GuardadosEnElMes_PasanADocumentosGenerales_UnaSolaVez_YElPlanSeQueda()
    {
        var laura = _entorno.Pacientes.RegistrarDesdeCorreo("""
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 9:00 AM A 10:00 AM
            PACIENTE LAURA PEREZ RIOS,48A,CC 1234567890,TEL:3000000000
            """, AutorCambio.Importacion).Paciente!;
        string Guardar(string nombre, ClaseDocumento clase, string? historia = null)
        {
            string original = _tmp.Archivo(nombre + ".pdf");
            File.WriteAllText(original, "%PDF ficticio " + nombre);
            string relativa = _entorno.Documentos.CopiarAlExpediente(original, laura, "2026-11"); // como quedaban antes
            _entorno.RegistroDocumentos.Registrar(laura.Id, clase, "2026-11", relativa, null, null, AutorCambio.Usuario, subtipo: historia);
            return relativa;
        }
        string ecc = Guardar("LauraPerezRiosECC", ClaseDocumento.Ecc, "ECC");
        Guardar("LauraPerezRiosCUPS", ClaseDocumento.Cups);
        string plan = Guardar("LauraPerezRiosPlanRehaNoviembre2026", ClaseDocumento.Plan);
        new Parametros(_entorno.BaseDatos).Guardar("documentos_generales_movidos_0", null, AutorCambio.Usuario); // como una base anterior

        var r = _entorno.Nombres.MoverAGeneralesUnaVez(_entorno.Documentos);

        Assert.Equal(2, r!.Renombrados);
        var docs = _entorno.RegistroDocumentos.DePaciente(laura.Id);
        Assert.EndsWith(@"0DocumentosGenerales\LauraPerezRiosECC.pdf", docs.Single(d => d.Tipo == "ECC").RutaPdf);
        Assert.EndsWith(@"0DocumentosGenerales\LauraPerezRiosCUPS.pdf", docs.Single(d => d.Tipo == "CUPS").RutaPdf);
        Assert.Equal(plan, docs.Single(d => d.Tipo == "PLAN").RutaPdf);
        Assert.All(docs, d => Assert.True(_entorno.Documentos.Existe(d.RutaPdf)));
        Assert.False(_entorno.Documentos.Existe(ecc));
        Assert.Equal("2026-11", docs.Single(d => d.Tipo == "ECC").Mes); // el mes sigue en la base
        Assert.Null(_entorno.Nombres.MoverAGeneralesUnaVez(_entorno.Documentos));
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

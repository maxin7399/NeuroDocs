using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class ClasificadorDocumentosTests
{
    private static readonly DateTime FechaArchivo = new(2026, 11, 20);

    private static Lineas Identificacion(Lineas l) => l
        .Campo("Nombre: Paciente Ficticio Uno")
        .Campo("Número de identificación: C.C. 1.234.567, Barranquilla – Atlántico.")
        .Campo("Edad: 40 años");

    [Fact]
    public void HistoriaClinica_FechaDeLaEntrevistaDaElMes()
    {
        var lineas = Identificacion(new Lineas().Titulo("HISTORIA CLÍNICA"))
            .Campo("Fecha de la entrevista: 3 de noviembre del 2026")
            .Lista;

        var d = ClasificadorDocumentos.Clasificar(lineas, "cualquiera.pdf", FechaArchivo).Documento!;

        Assert.Equal(ClaseDocumento.Ecc, d.Clase);
        Assert.Equal(new DocumentoIdentidad("CC", "1234567"), d.Documento);
        Assert.Equal("1234567", d.Numero);
        Assert.Equal("Paciente Ficticio Uno", d.Nombre);
        Assert.Equal(new DateOnly(2026, 11, 1), d.Mes);
        Assert.False(d.MesAproximado);
        Assert.Equal("2026-11-03", d.Fecha);
    }

    [Fact]
    public void Plan_LaEmisionManda_SobreElNombreDelArchivo()
    {
        var lineas = Identificacion(new Lineas().Titulo("PLAN INDIVIDUALIZADO DE REHABILITACIÓN NEUROPSICOLÓGICA COGNITIVA"))
            .Campo("Fecha de la entrevista: 3 de noviembre de 2026")
            .Campo("Emisión del Plan: Diciembre 2026")
            .Lista;

        var d = ClasificadorDocumentos.Clasificar(lineas, "PlanRehaEnero2027.pdf", FechaArchivo).Documento!;

        Assert.Equal(ClaseDocumento.Plan, d.Clase);
        Assert.Equal(new DateOnly(2026, 12, 1), d.Mes);
        Assert.Equal("2026-12", d.Fecha);
    }

    [Fact]
    public void InformeMensual_ElMesDelNombre_YLaFechaDeElaboracion()
    {
        var lineas = Identificacion(new Lineas().Titulo("INFORME MENSUAL DE REHABILITACIÓN NEUROPSICOLÓGICA COGNITIVA"))
            .Campo("Fecha elaboración de Informe: 27 de Octubre de 2026")
            .Lista;

        var d = ClasificadorDocumentos.Clasificar(lineas, "PacienteEVMOctubre2026.pdf", FechaArchivo).Documento!;
        var final = ClasificadorDocumentos.Clasificar(lineas, "PacienteInformeFinal.pdf", FechaArchivo).Documento!;

        Assert.Equal(ClaseDocumento.Evolucion, d.Clase);
        Assert.Equal(new DateOnly(2026, 10, 1), d.Mes);
        Assert.Equal("2026-10-27", d.Fecha);
        Assert.Equal(ClaseDocumento.Final, final.Clase); // misma plantilla: el nombre del archivo lo distingue
    }

    [Fact]
    public void Cups_FechaAMitadDeLinea()
    {
        var lineas = new Lineas()
            .Titulo("SOLICITUD DE ORDEN DE SERVICIO")
            .Texto("BARRANQUILLA, Colombia Fecha: 7/5/2026")
            .Texto("Nombres: PACIENTE Apellidos: FICTICIO No.Documento: 1234567")
            .Titulo("SE SOLICITA 10 SESIONES")
            .Titulo("MENSUALES POR 3 MESES")
            .Titulo("Diagnóstico CIE-10: CIE-11:")
            .Texto("F067 - TRASTORNO COGNOSCITIVO LEVE")
            .Lista;

        var d = ClasificadorDocumentos.Clasificar(lineas, "x.pdf", FechaArchivo).Documento!;

        Assert.Equal(ClaseDocumento.Cups, d.Clase);
        Assert.Null(d.Documento); // la CUPS no trae el tipo de documento
        Assert.Equal("1234567", d.Numero);
        Assert.Equal("2026-05-07", d.Fecha);
        Assert.Equal(new DateOnly(2026, 5, 1), d.Mes);
    }

    [Fact]
    public void OrdenDeCobro_SinFechaLegible_UsaElMesDelNombre()
    {
        var lineas = new Lineas()
            .Titulo("ORDEN DE COBRO")
            .Texto("CC 1234567 PACIENTE FICTICIO")
            .Texto("944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 9")
            .Lista;

        var sinMes = ClasificadorDocumentos.Clasificar(lineas, "orden.pdf", FechaArchivo).Documento!;
        var conMes = ClasificadorDocumentos.Clasificar(lineas, "PacienteOrdRehaDiciembre2026.pdf", FechaArchivo).Documento!;

        Assert.Equal(ClaseDocumento.OrdenCobro, sinMes.Clase);
        Assert.Equal(new DocumentoIdentidad("CC", "1234567"), sinMes.Documento);
        Assert.True(sinMes.MesAproximado); // sin fecha legible ni mes en el nombre: el del archivo
        Assert.Equal(new DateOnly(2026, 11, 1), sinMes.Mes);
        Assert.Equal(new DateOnly(2026, 12, 1), conMes.Mes);
        Assert.False(conMes.MesAproximado);
    }

    [Fact]
    public void OtroDocumento_SeIgnoraConMotivo()
    {
        var lineas = new Lineas().Titulo("FACTURA DE VENTA").Texto("Servicio de papelería y fotocopias para el consultorio.").Lista;

        var c = ClasificadorDocumentos.Clasificar(lineas, "factura.pdf", FechaArchivo);

        Assert.Null(c.Documento);
        Assert.Equal(ClasificadorDocumentos.NoReconocido, c.Motivo);
        Assert.Equal(ClasificadorDocumentos.SinTexto,
                     ClasificadorDocumentos.Clasificar(new Lineas().Texto("12").Lista, "escaneado.pdf", FechaArchivo).Motivo);
    }

    [Fact]
    public void HistoriaSinTipoDeDocumento_SeIgnora()
    {
        var lineas = new Lineas().Titulo("HISTORIA CLÍNICA").Campo("Nombre: Paciente Ficticio Uno")
            .Campo("Fecha de la entrevista: 3 de noviembre de 2026").Lista;

        Assert.Equal(ClasificadorDocumentos.SinDocumento, ClasificadorDocumentos.Clasificar(lineas, "x.pdf", FechaArchivo).Motivo);
    }

    [Theory]
    [InlineData("15 de septiembre de 2026", "2026-09-15")]
    [InlineData("15 de septiembre del 2026", "2026-09-15")]
    [InlineData("24 noviembre de 2025.", "2025-11-24")]
    [InlineData("1 de Setiembre de 2026", "2026-09-01")]
    [InlineData("20/9/2026", "2026-09-20")]
    [InlineData("2026/09/17 Hora: 11:17:42", "2026-09-17")]
    [InlineData("31 de febrero de 2026", null)]
    [InlineData("sin fecha", null)]
    public void LeerFecha(string texto, string? esperada) =>
        Assert.Equal(esperada, ClasificadorDocumentos.LeerFecha(texto)?.ToString("yyyy-MM-dd"));

    [Theory]
    [InlineData("LauraPlanRehaDiciembre2026.pdf", "2026-12")]
    [InlineData("EVM octubre-2026.docx", "2026-10")]
    [InlineData("PacienteECC.pdf", null)]
    public void MesDelNombre(string nombre, string? esperado) =>
        Assert.Equal(esperado, ClasificadorDocumentos.MesDelNombre(nombre)?.ToString("yyyy-MM"));
}

public class ImportadorCarpetaTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();
    private readonly Entorno _entorno;
    private readonly string _origen;

    public ImportadorCarpetaTests()
    {
        _entorno = Entorno.Real(_tmp.Archivo("neurodocs.db"), _tmp.Archivo("Pacientes"));
        _origen = Directory.CreateDirectory(_tmp.Archivo("Carpeta del profesional")).FullName;
    }

    public void Dispose() => _tmp.Dispose();

    /// <summary>Un Word con párrafos; los que empiezan con "*" llevan la etiqueta en negrita (como las plantillas).</summary>
    private string Word(string rutaRelativa, params string[] parrafos)
    {
        string ruta = Path.Combine(_origen, rutaRelativa);
        Directory.CreateDirectory(Path.GetDirectoryName(ruta)!);
        using var doc = WordprocessingDocument.Create(ruta, WordprocessingDocumentType.Document);
        var cuerpo = new Body();
        foreach (string p in parrafos)
        {
            var parrafo = new Paragraph();
            if (p.StartsWith('*') && p.IndexOf(':') is var dos and > 0)
            {
                parrafo.Append(new Run(new RunProperties(new Bold()), new Text(p[1..(dos + 1)]) { Space = SpaceProcessingModeValues.Preserve }));
                parrafo.Append(new Run(new Text(p[(dos + 1)..]) { Space = SpaceProcessingModeValues.Preserve }));
            }
            else
            {
                parrafo.Append(new Run(new RunProperties(new Bold()), new Text(p.TrimStart('*'))));
            }
            cuerpo.Append(parrafo);
        }
        doc.AddMainDocumentPart().Document = new Document(cuerpo);
        return ruta;
    }

    private string Ecc(string rutaRelativa, string fecha = "3 de noviembre de 2026", string edad = "40 años") => Word(rutaRelativa,
        "HISTORIA CLÍNICA",
        "*Nombre: Paciente Ficticio Uno",
        "*Número de identificación: C.C. 1234567, Barranquilla – Atlántico.",
        $"*Edad: {edad}",
        $"*Fecha de la entrevista: {fecha}");

    private string Plan(string rutaRelativa, string emision) => Word(rutaRelativa,
        "PLAN INDIVIDUALIZADO DE REHABILITACIÓN NEUROPSICOLÓGICA COGNITIVA",
        "*Nombre: Paciente Ficticio Uno",
        "*Número de identificación: C.C. 1234567, Barranquilla – Atlántico.",
        $"*Emisión del Plan: {emision}");

    [Fact]
    public void Carpeta_SeImportaPorPaciente_ConNombresDeLaApp_YSinTocarElOrigen()
    {
        Ecc(@"2026\noviembre\examen escaneado bien.docx");
        Plan(@"2026\diciembre\plan.docx", "Diciembre 2026");
        Word(@"pruebas.docx", "INFORME DE EVALUACIÓN NEUROPSICOLÓGICA", "Paciente: Paciente Ficticio Uno",
             "Resultados de las pruebas aplicadas durante la evaluación.");
        Word(@"otros\lista de compras.docx", "Lista de compras del consultorio: papel, tinta y carpetas.");
        File.WriteAllText(Path.Combine(_origen, "notas.txt"), "notas");
        File.Copy(Path.Combine(_origen, @"2026\diciembre\plan.docx"), Path.Combine(_origen, @"otros\plan copia.docx"));
        var antes = Directory.EnumerateFiles(_origen, "*", SearchOption.AllDirectories).ToDictionary(f => f, CarpetaDocumentos.Sha256);

        var importador = new ImportadorCarpeta(_entorno);
        var analisis = importador.Analizar(_origen);

        var p = Assert.Single(analisis.Pacientes);
        Assert.True(p.Nuevo);
        Assert.Equal("Paciente Ficticio Uno", p.Nombre);
        Assert.Equal([ClaseDocumento.Ecc, ClaseDocumento.Examen, ClaseDocumento.Plan], p.Documentos.Select(d => d.Datos.Clase).OrderBy(c => c));
        Assert.Equal(3, analisis.Ignorados.Count);
        Assert.Contains(analisis.Ignorados, i => i.RutaRelativa == "notas.txt" && i.Motivo.Contains("No es PDF ni Word"));
        Assert.Contains(analisis.Ignorados, i => i.RutaRelativa == @"otros\lista de compras.docx" && i.Motivo == ClasificadorDocumentos.NoReconocido);
        Assert.Contains(analisis.Ignorados, i => i.RutaRelativa == @"otros\plan copia.docx" && i.Motivo.Contains("mismo archivo"));
        Assert.Empty(_entorno.Pacientes.Todos()); // analizar no guarda nada

        var resumen = importador.Importar(analisis);

        Assert.Equal(1, resumen.PacientesNuevos);
        Assert.Equal(3, resumen.Documentos);
        Assert.True(File.Exists(resumen.CopiaPrevia));
        var paciente = Assert.Single(_entorno.Pacientes.Todos());
        Assert.Equal("1234567", paciente.Documento);
        var guardados = _entorno.RegistroDocumentos.DePaciente(paciente.Id);
        var ecc = guardados.Single(d => d.Tipo == "ECC");
        Assert.Equal(@"1234567 PacienteFicticioUno\0DocumentosGenerales\PacienteFicticioUnoECC.docx", ecc.RutaDocx);
        Assert.Equal("2026-11-03", ecc.FechaDocumento);
        Assert.Equal(@"2026\noviembre\examen escaneado bien.docx", ecc.NombreOriginal);
        var plan = guardados.Single(d => d.Tipo == "PLAN");
        Assert.Equal(@"1234567 PacienteFicticioUno\2026-12\PacienteFicticioUnoPlanRehaDiciembre2026.docx", plan.RutaDocx);
        Assert.Equal("2026-12", plan.FechaDocumento);
        Assert.Contains(guardados, d => d.Tipo == "EXAMEN" && d.RutaDocx!.EndsWith("PacienteFicticioUnoInformePruebas.docx"));
        Assert.All(guardados, d => Assert.True(_entorno.Documentos.Existe(d.RutaDocx)));

        // El origen queda igual: nada movido, borrado ni cambiado.
        Assert.Equal(antes, Directory.EnumerateFiles(_origen, "*", SearchOption.AllDirectories).ToDictionary(f => f, CarpetaDocumentos.Sha256));

        // Importar otra vez no duplica nada.
        var segundo = importador.Analizar(_origen);
        Assert.False(segundo.HayAlgoQueImportar);
        Assert.All(segundo.Pacientes.Single().Documentos, d => Assert.True(d.YaEstaba));
    }

    [Fact]
    public void PacienteRegistrado_ConDatosDistintos_NoSeCambianSolos()
    {
        var importador = new ImportadorCarpeta(_entorno);
        Ecc("viejo.docx", "3 de noviembre de 2026", "40 años");
        importador.Importar(importador.Analizar(_origen));
        File.Delete(Path.Combine(_origen, "viejo.docx"));
        Ecc("nuevo.docx", "1 de diciembre de 2026", "41 años");

        var analisis = importador.Analizar(_origen);
        var p = Assert.Single(analisis.Pacientes);
        Assert.False(p.Nuevo);
        Assert.Contains(p.Diferencias, d => d.Etiqueta == "Edad");

        var resumen = importador.Importar(analisis);

        Assert.Equal("40 años", _entorno.Pacientes.Todos().Single().Valores[ColumnasPaciente.Edad]);
        Assert.Contains(Assert.Single(resumen.Diferencias).Diferencias, d => d.Etiqueta == "Edad");
        // Dos historias del mismo paciente, cada una en su mes.
        Assert.Equal(["2026-12", "2026-11"], _entorno.RegistroDocumentos.DePaciente(p.Existente!.Id).Select(d => d.Mes));
    }

    private string OrdenCobro(string rutaRelativa, string numero, params string[] extra) =>
        OrdenCobroDel("2026/11/28", rutaRelativa, numero, extra);

    private string OrdenCobroDel(string expedicion, string rutaRelativa, string numero, params string[] extra) => Word(rutaRelativa,
        [
            "ORDEN DE COBRO",
            $"Fecha de Expedición: {expedicion}             Hora: 09:39:14",
            $"Orden No.: {numero}",
            "CC 1234567",
            "PACIENTE FICTICIO UNO",
            "944301 944301 944301 TERAPIA DE REHABILITACION COGNITIVA (SESION) F067 10",
            .. extra,
        ]);

    [Fact]
    public void ConsentimientoInformado_NoPasaPorInformeDePruebas()
    {
        Ecc("examen.docx");
        Word("ci firmado.docx",
            "CONSENTIMIENTO INFORMADO PARA REHABILITACIÓN NEUROPSICOLÓGICA",
            "*Nombre: Paciente Ficticio Uno",
            "*Número de identificación: C.C. 1234567, Barranquilla – Atlántico.",
            "Fecha: 5 de noviembre de 2026",
            "Autorizo la realización de las sesiones de rehabilitación descritas en este documento.");
        var importador = new ImportadorCarpeta(_entorno);
        importador.Importar(importador.Analizar(_origen));

        var guardados = _entorno.RegistroDocumentos.DePaciente(_entorno.Pacientes.Todos().Single().Id);
        var ci = Assert.Single(guardados, d => d.Tipo == "CONSENTIMIENTO");
        Assert.EndsWith("PacienteFicticioUnoConsentimiento.docx", ci.RutaDocx);
        Assert.DoesNotContain(guardados, d => d.Tipo == "EXAMEN");
    }

    [Fact]
    public void ConsentimientoDelCentro_SeReconocePorSusDatos_AunqueElArchivoNoLoDiga()
    {
        // El formato del centro impreso desde el navegador: título «Consentimiento» y los datos como «… Documento del paciente.»;
        // también trae el documento de la persona responsable, que no es el del paciente.
        Ecc("examen.docx");
        Word("escaneado 03-12.docx",
            "3/12/26, 16:33 Consentimiento",
            "CENTRO NEUROPSICOLÓGICO DE PRUEBA SAS",
            "DATOS DEL PACIENTE",
            "Nombres: PACIENTE FICTICIO No.Documento: 1234567",
            "Apellidos: UNO",
            "Yo PACIENTE FICTICIO UNO Nombre del paciente.",
            "Cédula de ciudadanía Documento del paciente.",
            "1234567 Documento del paciente.",
            "Yo PERSONA RESPONSABLE FICTICIA Nombre de la persona responsable.",
            "Cédula de ciudadanía Tipo de documento de la persona responsable.",
            "7654321 Documento de la persona responsable.");
        var importador = new ImportadorCarpeta(_entorno);
        var analisis = importador.Analizar(_origen);
        Assert.Empty(analisis.Ignorados);
        importador.Importar(analisis);

        var guardados = _entorno.RegistroDocumentos.DePaciente(_entorno.Pacientes.Todos().Single().Id);
        var ci = Assert.Single(guardados, d => d.Tipo == "CONSENTIMIENTO");
        Assert.EndsWith("PacienteFicticioUnoConsentimiento.docx", ci.RutaDocx);
    }

    [Fact]
    public void OrdenDeCobro_ElMesSaleDeLaExpedicion_NoDelNombre()
    {
        // «Dicimebre» mal escrito y, aunque estuviera bien, manda la fecha de expedición (28 de octubre → noviembre).
        Ecc("examen.docx");
        OrdenCobroDel("2026/10/28", "PacienteOrdRehaDicimebre2026.docx", "2696-000000010");
        var importador = new ImportadorCarpeta(_entorno);
        importador.Importar(importador.Analizar(_origen));

        var orden = Assert.Single(_entorno.Ordenes.DePaciente(_entorno.Pacientes.Todos().Single().Id));
        Assert.Equal("2026-11", orden.Mes);
    }

    [Fact]
    public void OrdenRepetidaEnDosArchivos_ElAvisoDiceElArchivoYElMesLeido()
    {
        // La orden de diciembre ya está registrada; después aparece el mismo número en otro archivo cuya expedición
        // (lo que manda, no el nombre) da noviembre.
        Ecc("examen.docx");
        OrdenCobro(@"Diciembre\PacienteOrdRehaDiciembre2026.docx", "2696-000000009");
        var importador = new ImportadorCarpeta(_entorno);
        Assert.Equal(1, importador.Importar(importador.Analizar(_origen)).Ordenes);
        OrdenCobroDel("2026/10/28", @"Viejos\PacienteOrdRehaNoviembre2026.docx", "2696-000000009", "Copia escaneada.");

        var resumen = importador.Importar(importador.Analizar(_origen));

        Assert.Equal(0, resumen.Ordenes);
        Assert.Single(_entorno.Ordenes.DePaciente(_entorno.Pacientes.Todos().Single().Id));
        string aviso = Assert.Single(resumen.Avisos);
        Assert.Contains(@"«Viejos\PacienteOrdRehaNoviembre2026.docx» (orden de cobro, leída como Noviembre 2026)", aviso);
        Assert.Contains("trae la orden 2696-000000009, que ya se usó en Diciembre 2026 para este mismo paciente", aviso);
        Assert.Contains("quedó registrada una sola vez", aviso);
        Assert.DoesNotContain("no se paga", aviso);
    }

    [Fact]
    public void MismoNombreConOtroNumero_SeDejaParaRevisar_SalvoQueSePidaImportarIgual()
    {
        // Ya registrado con otro número (un error al escribirlo en el correo, o es otra persona): nunca se decide solo.
        _entorno.Pacientes.RegistrarDesdeCorreo("PACIENTE PACIENTE FICTICIO UNO,40A,CC 7654321,TEL:3000000000", AutorCambio.Usuario);
        Ecc("examen.docx");
        var importador = new ImportadorCarpeta(_entorno);

        var analisis = importador.Analizar(_origen);
        var p = Assert.Single(analisis.Pacientes);
        Assert.Contains("otro número de documento", p.Duda);
        Assert.Contains("CC 7654321", p.Duda);
        var resumen = importador.Importar(analisis);

        Assert.Equal(0, resumen.PacientesNuevos);
        Assert.Contains(resumen.Avisos, a => a.Contains("se dejó para revisar"));
        Assert.Single(_entorno.Pacientes.Todos());

        var otra = importador.Analizar(_origen);
        otra.Pacientes.Single().ImportarIgual = true;
        Assert.Equal(1, importador.Importar(otra).PacientesNuevos);
        Assert.Equal(2, _entorno.Pacientes.Todos().Count);
    }

    [Fact]
    public void TarjetaDeIdentidadQuePasoACedula_MayorDeEdad_EsElMismoPaciente()
    {
        // Tenía tarjeta de identidad y la historia clínica nueva dice cédula, con 40 años.
        _entorno.Pacientes.RegistrarDesdeCorreo("PACIENTE PACIENTE FICTICIO UNO,17A,TI 1234567,TEL:3000000000", AutorCambio.Usuario);
        Ecc("examen.docx");
        var importador = new ImportadorCarpeta(_entorno);

        var p = Assert.Single(importador.Analizar(_origen).Pacientes);
        Assert.False(p.Nuevo);
        Assert.Null(p.Duda);
        Assert.Contains("Tipo de documento (T.I. → C.C.: ya es mayor de edad)", p.Completados);

        importador.Importar(importador.Analizar(_origen));
        var guardado = Assert.Single(_entorno.Pacientes.Todos());
        Assert.Equal("CC", guardado.TipoDocumento);
    }

    [Fact]
    public void MismoNumeroConOtroTipo_MenorDeEdad_SeDejaParaRevisar()
    {
        _entorno.Pacientes.RegistrarDesdeCorreo("PACIENTE PACIENTE FICTICIO UNO,16A,TI 1234567,TEL:3000000000", AutorCambio.Usuario);
        Ecc("examen.docx", edad: "16 años");

        var p = Assert.Single(new ImportadorCarpeta(_entorno).Analizar(_origen).Pacientes);

        Assert.True(p.Nuevo);
        Assert.Contains("número 1234567 pero como TI", p.Duda);
        Assert.False(p.SeImporta);
    }

    [Fact]
    public void CarpetaDeDocumentosSinEscritura_NoSeImportaNada_YSeExplicaPorQue()
    {
        // Como el «Acceso controlado a carpetas» de Windows sobre Documentos: crear la carpeta del paciente falla.
        // Aquí se simula con un archivo en el lugar de la carpeta raíz.
        string raiz = _entorno.Documentos.Raiz;
        if (Directory.Exists(raiz)) Directory.Delete(raiz, recursive: true);
        File.WriteAllText(raiz, "no es una carpeta");
        Ecc("examen.docx");
        var importador = new ImportadorCarpeta(_entorno);
        var analisis = importador.Analizar(_origen);

        var ex = Assert.Throws<CarpetaSinEscrituraException>(() => importador.Importar(analisis));

        Assert.Contains("acceso controlado a carpetas", ex.Message);
        Assert.Contains(raiz, ex.Message);
        Assert.Empty(_entorno.Pacientes.Todos()); // ni el paciente se registró a medias
        Assert.NotNull(_entorno.Documentos.ProbarEscritura());
        File.Delete(raiz);
        Assert.Null(_entorno.Documentos.ProbarEscritura());
        Assert.Empty(Directory.EnumerateFileSystemEntries(raiz)); // la prueba no deja rastro
    }

    [Fact]
    public void SoloCupsDeUnPacienteNuevo_SeIgnoraPorqueFaltaElTipoDeDocumento()
    {
        // Sin historia ni orden de cobro no se sabe si es C.C. o T.I.: no se registra a medias.
        Word("cups.docx", "SOLICITUD DE ORDEN DE SERVICIO", "BARRANQUILLA, Colombia Fecha: 7/5/2026",
             "*Nombres: PACIENTE Apellidos: FICTICIO No.Documento: 7654321", "SE SOLICITA 10 SESIONES", "MENSUALES POR 3 MESES");

        var analisis = new ImportadorCarpeta(_entorno).Analizar(_origen);

        Assert.Empty(analisis.Pacientes);
        Assert.Contains("historia clínica", Assert.Single(analisis.Ignorados).Motivo);
    }

    [FactConMuestra("LauraPerezRiosPlanRehaAgosto2026.docx")]
    public void Muestras_PdfYWordDelMismoPlan_SonUnSoloDocumento()
    {
        foreach (string archivo in new[] { "LauraPerezRiosECC.pdf", "LauraPerezRiosCUPS.pdf",
                                           "LauraPerezRiosPlanRehaAgosto2026.pdf", "LauraPerezRiosPlanRehaAgosto2026.docx" })
            File.Copy(Muestras.Ruta(archivo), Path.Combine(_origen, archivo));
        var importador = new ImportadorCarpeta(_entorno);

        var analisis = importador.Analizar(_origen);
        var resumen = importador.Importar(analisis);

        var p = Assert.Single(analisis.Pacientes);
        var plan = p.Documentos.Single(d => d.Datos.Clase == ClaseDocumento.Plan);
        Assert.Equal(2, plan.Rutas.Count);
        Assert.Equal(3, resumen.Documentos);
        Assert.Equal(1, resumen.Ordenes); // la CUPS
        var guardado = _entorno.RegistroDocumentos.DePaciente(p.Documentos[0].Datos.Numero is var n
            ? _entorno.Pacientes.Todos().Single(x => x.Documento == n).Id : 0).Single(d => d.Tipo == "PLAN");
        Assert.EndsWith("PlanRehaAgosto2026.pdf", guardado.RutaPdf);
        Assert.EndsWith("PlanRehaAgosto2026.docx", guardado.RutaDocx);
        Assert.Equal("LauraPerezRiosPlanRehaAgosto2026.pdf", guardado.NombreOriginal);
        // La CUPS no trae número de orden: aun así, la segunda vez se reconoce como ya registrada.
        var segundo = importador.Analizar(_origen);
        Assert.False(segundo.HayAlgoQueImportar);
        Assert.Equal(EstadoOrden.YaRegistrada, segundo.Pacientes.Single().Documentos.Single(d => d.Datos.Clase == ClaseDocumento.Cups).Orden?.Estado);
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using NeuroDocs.Datos;
using NeuroDocs.Models;
using static NeuroDocs.Services.TextoUtil;

namespace NeuroDocs.Services;

/// <summary>Lo que se reconoció de un archivo: qué documento es, de quién y de cuándo.</summary>
/// <param name="Numero">Número de documento del paciente, solo dígitos.</param>
/// <param name="Documento">Tipo y número, si el archivo trae el tipo (la solicitud CUPS no lo trae).</param>
/// <param name="Fecha">Fecha propia del documento: "AAAA-MM-DD", o "AAAA-MM" si solo trae el mes (emisión del plan).</param>
/// <param name="MesAproximado">No se supo el mes por el nombre ni por el contenido: se tomó el de la fecha del archivo.</param>
public sealed record DocumentoReconocido(
    ClaseDocumento Clase,
    string Numero,
    DocumentoIdentidad? Documento,
    string? Nombre,
    DateOnly Mes,
    bool MesAproximado,
    string? Fecha,
    DatosPaciente? Paciente,
    DatosOrden? Orden);

/// <summary>Resultado de leer un archivo: reconocido, o el motivo por el que no (para avisarle al profesional).</summary>
/// <param name="TextoNormalizado">Todo el texto, normalizado: sirve para buscar el nombre de un paciente en un informe de pruebas.</param>
/// <param name="ClaseProbable">Sin el documento del paciente, qué parece ser (un consentimiento informado): se le
/// asigna al paciente que nombre, como al informe de pruebas.</param>
public sealed record Clasificacion(DocumentoReconocido? Documento, string? Motivo, string TextoNormalizado = "",
                                   ClaseDocumento? ClaseProbable = null);

/// <summary>
/// Reconoce los documentos de una carpeta de pacientes por su contenido (no por el nombre del archivo): historia
/// clínica (ECC), solicitud de orden de servicio (CUPS), orden de cobro, plan de rehabilitación e informe de evolución.
/// </summary>
public static partial class ClasificadorDocumentos
{
    public const string SinTexto = "No tiene texto (¿es una imagen escaneada?).";
    public const string NoReconocido = "No se reconoció como historia clínica, orden, plan ni informe de evolución.";
    public const string SinDocumento = "No trae el número de documento del paciente.";

    private static readonly string[] Meses =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    private const string PatronMes = "enero|febrero|marzo|abril|mayo|junio|julio|agosto|septiembre|setiembre|octubre|noviembre|diciembre";

    // "PlanRehaDiciembre2026", "EVM Octubre 2026", "OrdenCobro-noviembre-2026"
    private static readonly Regex MesEnNombre = new($@"({PatronMes})[\s_\-]*(\d{{4}})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "15 de septiembre de 2026", "15 de septiembre del 2026", "24 noviembre de 2025."
    private static readonly Regex FechaLarga = new($@"(\d{{1,2}})\s*(?:de\s+)?({PatronMes})\s*(?:del?\s+)?(\d{{4}})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "Agosto 2026", "agosto de 2026"
    private static readonly Regex MesAnio = new($@"({PatronMes})\s*(?:del?\s+)?(\d{{4}})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "20/9/2026", "2026/09/17", "17-09-2026"
    private static readonly Regex FechaNumerica = new(@"(\d{1,4})[/\-](\d{1,2})[/\-](\d{1,4})", RegexOptions.Compiled);

    // La fecha de la solicitud CUPS: "Barranquilla, Colombia Fecha: 20/9/2026" (no la de nacimiento).
    private static readonly Regex FechaCups = new(@"\bfecha(?:\s+de\s+(?:expedicion|solicitud|la\s+orden))?\s*:\s*(.+)$", RegexOptions.Compiled);

    /// <summary>Lee y clasifica un PDF o un Word (.docx). Nunca lanza por un archivo dañado: lo devuelve como motivo.</summary>
    public static Clasificacion Leer(string ruta)
    {
        IReadOnlyList<PdfLine> lineas;
        try
        {
            lineas = Path.GetExtension(ruta).Equals(".docx", StringComparison.OrdinalIgnoreCase)
                ? LineasWord(ruta)
                : new PdfTextExtractor().ExtractLines(ruta);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Clasificacion(null, $"No se pudo abrir: {ex.Message}");
        }
        return Clasificar(lineas, Path.GetFileName(ruta), File.GetLastWriteTime(ruta));
    }

    /// <summary>Clasifica por el contenido. El nombre del archivo solo aporta el mes ("…Diciembre2026") y si es el informe final.</summary>
    public static Clasificacion Clasificar(IReadOnlyList<PdfLine> lineas, string nombreArchivo, DateTime fechaArchivo)
    {
        var normalizadas = lineas.Select(l => Normalizar(l.Text)).ToList();
        string texto = string.Join(" ", normalizadas);
        if (texto.Count(char.IsLetter) < 30) return new Clasificacion(null, SinTexto, texto);

        DateOnly? mesNombre = MesDelNombre(nombreArchivo);

        // Órdenes: por su título, como al seleccionarlas en la ventana principal.
        if (new LectorOrden().TryParse(lineas, out var orden))
        {
            if (orden.NumeroDocumento is not { Length: > 0 } numero)
                return new Clasificacion(null, SinDocumento, texto);

            bool cobro = orden.Tipo == TipoOrden.OrdenCobro;
            DateOnly? fecha = cobro ? orden.FechaOrden : FechaDeCups(normalizadas);
            DateOnly? mesContenido = fecha is { } f ? (cobro ? MesDeOrden.Proponer(f) : PrimerDia(f)) : null;
            var documento = orden.TipoDocumento is { } tipo ? new DocumentoIdentidad(tipo, numero) : null;
            // El mes de una orden sale de su fecha, no del nombre del archivo (un nombre mal escrito, «Dicimebre», o
            // copiado de otro mes la mandaba al mes equivocado). Después, una orden sin usar pasa al mes que la necesite.
            return Reconocido(cobro ? ClaseDocumento.OrdenCobro : ClaseDocumento.Cups, numero, documento, null,
                              mesContenido ?? mesNombre, fecha?.ToString("yyyy-MM-dd"), fechaArchivo, null, orden, texto);
        }

        bool plan = normalizadas.Any(t => t.Contains("plan individualizado de rehabilitacion"));
        bool informe = !plan && normalizadas.Any(t => t.Contains("informe mensual de rehabilitacion") || t.Contains("informe final de rehabilitacion"));

        var paciente = new HistoriaClinicaParser().Parse(lineas);
        paciente.Campos.TryGetValue(CamposPaciente.Nombre, out string? nombre);
        DocumentoIdentidad? identidad = null;
        if (paciente.Campos.TryGetValue(CamposPaciente.Identificacion, out var identificacion))
            DocumentoIdentidad.TryLeer(identificacion, out identidad);

        if (plan || informe)
        {
            if (identidad is null) return new Clasificacion(null, SinDocumento, texto);
            if (plan)
            {
                DateOnly? emision = ValorDeEtiqueta(lineas, "Emisión del Plan") is { } valor ? LeerMesAnio(valor) : null;
                return Reconocido(ClaseDocumento.Plan, identidad.Numero, identidad, nombre, emision ?? mesNombre,
                                  emision?.ToString("yyyy-MM"), fechaArchivo, paciente, null, texto);
            }

            DateOnly? elaboracion = (ValorDeEtiqueta(lineas, "Fecha elaboración de Informe")
                                     ?? ValorDeEtiqueta(lineas, "Fecha de elaboración del informe")) is { } v ? LeerFecha(v) : null;
            bool final = normalizadas.Any(t => t.Contains("informe final"))
                         || Normalizar(nombreArchivo).Contains("final");
            return Reconocido(final ? ClaseDocumento.Final : ClaseDocumento.Evolucion, identidad.Numero, identidad, nombre,
                              mesNombre ?? (elaboracion is { } e ? PrimerDia(e) : null), elaboracion?.ToString("yyyy-MM-dd"),
                              fechaArchivo, paciente, null, texto);
        }

        // Consentimiento informado: por su título (o el nombre del archivo, si el título no se lee).
        if (EsConsentimiento(normalizadas) || Normalizar(nombreArchivo).Contains("consentimiento"))
        {
            // El formato del centro trae los datos como «1234567 Documento del paciente.»: van antes que lo que lea el
            // parser de la historia (que podría tomar el documento de la persona responsable).
            if (IdentidadConsentimiento(normalizadas) is { } delCi)
            {
                identidad = delCi.Documento;
                nombre = delCi.Nombre ?? nombre;
            }
            if (identidad is null) return new Clasificacion(null, NoReconocido, texto, ClaseDocumento.Consentimiento);
            DateOnly? fechaCi = normalizadas.Select(LeerFecha).FirstOrDefault(f => f is not null);
            return Reconocido(ClaseDocumento.Consentimiento, identidad.Numero, identidad, nombre,
                              fechaCi is { } fc ? PrimerDia(fc) : mesNombre, fechaCi?.ToString("yyyy-MM-dd"), fechaArchivo, null, null, texto);
        }

        // Historia clínica (ECC): trae la identificación del paciente y la fecha de la entrevista o el título.
        bool pareceEcc = paciente.Campos.ContainsKey(CamposPaciente.FechaEntrevista)
                         || texto.Contains("historia clinica") || texto.Contains("evaluacion neuropsicologica");
        if (pareceEcc && nombre is not null)
        {
            if (identidad is null) return new Clasificacion(null, SinDocumento, texto);
            DateOnly? entrevista = paciente.Campos.TryGetValue(CamposPaciente.FechaEntrevista, out var valor) ? LeerFecha(valor) : null;
            return Reconocido(ClaseDocumento.Ecc, identidad.Numero, identidad, nombre,
                              mesNombre ?? (entrevista is { } e ? PrimerDia(e) : null), entrevista?.ToString("yyyy-MM-dd"),
                              fechaArchivo, paciente, null, texto);
        }

        return new Clasificacion(null, NoReconocido, texto);
    }

    /// <summary>El título de un consentimiento informado, en las primeras líneas (no una mención dentro de una historia).</summary>
    public static bool EsConsentimiento(IReadOnlyList<string> normalizadas) =>
        normalizadas.Take(12).Any(t => t.Contains("consentimiento informado"))
        // El del centro impreso desde el navegador: «3/12/26, 16:33 Consentimiento» y «… Documento del paciente.».
        || (normalizadas.Take(3).Any(t => EncabezadoConsentimiento().IsMatch(t))
            && normalizadas.Any(t => t.EndsWith("documento del paciente.")));

    [GeneratedRegex(@"^(.*\d{1,2}:\d{2}\s*)?consentimiento$")]
    private static partial Regex EncabezadoConsentimiento();

    [GeneratedRegex(@"^(\d[\d.]{4,})\s+documento del paciente\.?$")]
    private static partial Regex NumeroDelPaciente();

    [GeneratedRegex(@"no\.?\s*documento:?\s*(\d[\d.]{4,})")]
    private static partial Regex NoDocumento();

    [GeneratedRegex(@"^yo\s+(.+?)\s+nombre del paciente\.?$")]
    private static partial Regex NombreDelPaciente();

    /// <summary>
    /// Documento y nombre del paciente en el consentimiento del centro: «yo NOMBRE nombre del paciente.», «cedula de
    /// ciudadania documento del paciente.», «1234567 documento del paciente.» (o «no.documento: 1234567» arriba).
    /// Nunca los de la persona responsable. Null si no los trae.
    /// </summary>
    internal static (DocumentoIdentidad Documento, string? Nombre)? IdentidadConsentimiento(IReadOnlyList<string> normalizadas)
    {
        string? numero = normalizadas.Select(t => NumeroDelPaciente().Match(t)).FirstOrDefault(m => m.Success)?.Groups[1].Value
                         ?? normalizadas.Select(t => NoDocumento().Match(t)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        if (numero is null) return null;
        numero = DocumentoIdentidad.SoloDigitos(numero);

        string? tipoTexto = normalizadas.FirstOrDefault(t => t.EndsWith("documento del paciente.") && !char.IsDigit(t[0]));
        string tipo = DocumentoIdentidad.TryLeer($"{tipoTexto} {numero}", out var leido) ? leido.Tipo : "CC";

        string? nombre = normalizadas.Select(t => NombreDelPaciente().Match(t)).FirstOrDefault(m => m.Success)?.Groups[1].Value;
        if (nombre is not null) nombre = CultureInfo.GetCultureInfo("es-CO").TextInfo.ToTitleCase(nombre);
        return (new DocumentoIdentidad(tipo, numero), nombre);
    }

    private static Clasificacion Reconocido(ClaseDocumento clase, string numero, DocumentoIdentidad? documento, string? nombre,
                                            DateOnly? mes, string? fecha, DateTime fechaArchivo,
                                            DatosPaciente? paciente, DatosOrden? orden, string texto) =>
        new(new DocumentoReconocido(clase, numero, documento, nombre,
                                    mes ?? new DateOnly(fechaArchivo.Year, fechaArchivo.Month, 1), mes is null,
                                    fecha, paciente, orden), null, texto);

    private static DateOnly PrimerDia(DateOnly fecha) => new(fecha.Year, fecha.Month, 1);

    /// <summary>"LauraPlanRehaDiciembre2026.pdf" → 1/12/2026. Si hay varios, el último.</summary>
    public static DateOnly? MesDelNombre(string nombreArchivo)
    {
        var coincidencias = MesEnNombre.Matches(Path.GetFileNameWithoutExtension(nombreArchivo));
        return coincidencias.Count == 0 ? null : CrearMes(coincidencias[^1].Groups[1].Value, coincidencias[^1].Groups[2].Value);
    }

    /// <summary>"15 de septiembre del 2026" o "20/9/2026" o "2026/09/17".</summary>
    public static DateOnly? LeerFecha(string texto)
    {
        var larga = FechaLarga.Match(Normalizar(texto));
        if (larga.Success && CrearMes(larga.Groups[2].Value, larga.Groups[3].Value) is { } mes
            && int.TryParse(larga.Groups[1].Value, out int dia) && dia >= 1 && dia <= DateTime.DaysInMonth(mes.Year, mes.Month))
            return mes.AddDays(dia - 1);

        var numerica = FechaNumerica.Match(texto);
        if (!numerica.Success) return null;
        string a = numerica.Groups[1].Value, m = numerica.Groups[2].Value, b = numerica.Groups[3].Value;
        string formato = a.Length == 4 ? $"{a}-{m}-{b}" : b.Length == 4 ? $"{b}-{m}-{a}" : "";
        return DateOnly.TryParseExact(formato, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha) ? fecha : null;
    }

    /// <summary>"Agosto 2026" → 1/8/2026.</summary>
    public static DateOnly? LeerMesAnio(string texto)
    {
        var m = MesAnio.Match(Normalizar(texto));
        return m.Success ? CrearMes(m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    private static DateOnly? CrearMes(string nombreMes, string anio)
    {
        string mes = Normalizar(nombreMes) is "setiembre" ? "septiembre" : Normalizar(nombreMes);
        int numero = Array.IndexOf(Meses, mes) + 1;
        return numero > 0 && int.TryParse(anio, out int a) && a is >= 1990 and <= 2100 ? new DateOnly(a, numero, 1) : null;
    }

    private static DateOnly? FechaDeCups(IReadOnlyList<string> normalizadas)
    {
        foreach (string linea in normalizadas)
        {
            var m = FechaCups.Match(linea);
            if (m.Success && LeerFecha(m.Groups[1].Value) is { } fecha) return fecha;
        }
        return null;
    }

    /// <summary>El texto tras "Etiqueta:" en la primera línea que empieza así.</summary>
    private static string? ValorDeEtiqueta(IReadOnlyList<PdfLine> lineas, string etiqueta)
    {
        var linea = lineas.FirstOrDefault(l => EmpiezaConEtiqueta(l.Text, etiqueta));
        return linea is null ? null : linea.Text[(linea.Text.IndexOf(':') + 1)..].Trim();
    }

    /// <summary>
    /// Párrafos de un Word como líneas (también los de las tablas), con la negrita de sus runs, para que los
    /// lean los mismos parsers que los PDF.
    /// </summary>
    public static IReadOnlyList<PdfLine> LineasWord(string ruta)
    {
        using var documento = WordprocessingDocument.Open(ruta, false);
        var cuerpo = documento.MainDocumentPart?.Document?.Body;
        if (cuerpo is null) return [];

        var lineas = new List<PdfLine>();
        foreach (var parrafo in cuerpo.Descendants<Paragraph>())
        {
            var runs = parrafo.Descendants<Run>().Where(r => !string.IsNullOrWhiteSpace(r.InnerText)).ToList();
            if (runs.Count == 0) continue;
            string texto = string.Concat(parrafo.Descendants<Text>().Select(t => t.Text)).Trim();
            if (texto.Length == 0) continue;
            lineas.Add(new PdfLine(1, texto, EsNegrita(runs[0]), runs.All(EsNegrita), -lineas.Count * 12));
        }
        return lineas;
    }

    private static bool EsNegrita(Run run) =>
        run.RunProperties?.Bold is { } negrita && (negrita.Val is null || negrita.Val.Value);
}

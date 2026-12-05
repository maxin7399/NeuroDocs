using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Los tipos de archivo del expediente que tienen su propio estándar de nombre.</summary>
public enum TipoArchivo { HistoriaClinica, Cups, OrdenCobro, Consentimiento, Plan, Evolucion, InformePruebas }

/// <summary>Lo que puede ir en el nombre de un archivo.</summary>
/// <param name="Historia">Tipo de historia clínica (ECC, AD5…); null en los demás documentos.</param>
/// <param name="Fecha">Fecha propia del documento, si se sabe.</param>
public sealed record DatosNombre(string Nombre, string Documento, string TipoDocumento, string? Cie10, string? Historia,
                                 DateOnly Mes, DateOnly? Fecha);

/// <summary>Un dato que se puede poner en el estándar: «{Nombre}», «{Mes:MMMMyyyy}».</summary>
public sealed record DatoNombre(string Codigo, string Etiqueta, string? FormatoPorDefecto = null)
{
    public bool ConFormato => FormatoPorDefecto is not null;
    public string Marca(string? formato = null) => ConFormato ? $"{{{Codigo}:{formato ?? FormatoPorDefecto}}}" : $"{{{Codigo}}}";
}

/// <summary>Resultado de aplicar los estándares a los archivos ya guardados.</summary>
public sealed record ResultadoRenombrado(int Renombrados, int SinCambio, IReadOnlyList<string> Errores)
{
    /// <summary>Historias clínicas cuyo tipo no se reconoció por el título (quedaron por el nombre o como ECC).</summary>
    public IReadOnlyList<string> AvisosHistoria { get; init; } = [];
}

/// <summary>
/// Estándares de nombre de los archivos: una plantilla por tipo, con datos entre llaves y texto libre. Los
/// predeterminados son los del profesional (4 de diciembre de 2026): «LauraPérezECC», «LauraPérezCUPS»,
/// «LauraPérezOrdRehaDiciembre2026», «LauraPérezConsentimiento», «…PlanRehaDiciembre2026», «…EVMDiciembre2026».
/// </summary>
public static partial class PlantillaNombre
{
    public static readonly IReadOnlyList<DatoNombre> Datos =
    [
        new("Nombre", "Nombre (sin espacios)"),
        new("NombreConEspacios", "Nombre (con espacios)"),
        new("Documento", "Número de documento"),
        new("TipoDocumento", "Tipo de documento (CC, TI…)"),
        new("Cie10", "CIE-10"),
        new("Historia", "Tipo de historia (ECC, AD5…)"),
        new("Mes", "Mes del documento", "MMMMyyyy"),
        new("Fecha", "Fecha del documento", "ddMMyyyy"),
    ];

    public static IReadOnlyList<TipoArchivo> Tipos { get; } = Enum.GetValues<TipoArchivo>();

    public static string Etiqueta(TipoArchivo tipo) => tipo switch
    {
        TipoArchivo.HistoriaClinica => "Historia clínica (ECC, AD5…)",
        TipoArchivo.Cups => "Solicitud de orden (CUPS)",
        TipoArchivo.OrdenCobro => "Orden de cobro",
        TipoArchivo.Consentimiento => "Consentimiento informado",
        TipoArchivo.Plan => "Plan de rehabilitación",
        TipoArchivo.Evolucion => "Informe de evolución (y final)",
        _ => "Informe de pruebas",
    };

    public static string Predeterminada(TipoArchivo tipo) => tipo switch
    {
        TipoArchivo.HistoriaClinica => "{Nombre}{Historia}",
        TipoArchivo.Cups => "{Nombre}CUPS",
        TipoArchivo.OrdenCobro => "{Nombre}OrdReha{Mes:MMMMyyyy}",
        TipoArchivo.Consentimiento => "{Nombre}Consentimiento",
        TipoArchivo.Plan => "{Nombre}PlanReha{Mes:MMMMyyyy}",
        TipoArchivo.Evolucion => "{Nombre}EVM{Mes:MMMMyyyy}",
        _ => "{Nombre}InformePruebas",
    };

    public static TipoArchivo Tipo(ClaseDocumento clase) => clase switch
    {
        ClaseDocumento.Ecc => TipoArchivo.HistoriaClinica,
        ClaseDocumento.Cups => TipoArchivo.Cups,
        ClaseDocumento.OrdenCobro => TipoArchivo.OrdenCobro,
        ClaseDocumento.Consentimiento => TipoArchivo.Consentimiento,
        ClaseDocumento.Plan => TipoArchivo.Plan,
        ClaseDocumento.Evolucion or ClaseDocumento.Final => TipoArchivo.Evolucion,
        _ => TipoArchivo.InformePruebas,
    };

    /// <summary>Códigos de <c>documentos.tipo</c> de un tipo de archivo.</summary>
    public static IReadOnlyList<string> Codigos(TipoArchivo tipo) =>
        Enum.GetValues<ClaseDocumento>().Where(c => Tipo(c) == tipo).Select(RegistroDocumentos.Codigo).ToList();

    /// <summary>Un paciente de ejemplo para la vista previa.</summary>
    public static DatosNombre Ejemplo { get; } =
        new("Laura Marcela Pérez Ríos", "1234567890", "CC", "F067", "ECC", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3));

    [GeneratedRegex(@"\{(\w+)(?::([^{}]*))?\}")]
    private static partial Regex Marca();

    /// <summary>Español con los meses en mayúscula inicial y sin punto en las abreviaturas: «Diciembre», «Dic».</summary>
    private static readonly CultureInfo Cultura = CrearCultura();

    private static CultureInfo CrearCultura()
    {
        var c = (CultureInfo)CultureInfo.GetCultureInfo("es-CO").Clone();
        string Mayus(string s) => s.Length == 0 ? s : char.ToUpper(s[0], c) + s[1..].TrimEnd('.');
        c.DateTimeFormat.MonthNames = c.DateTimeFormat.MonthNames.Select(Mayus).ToArray();
        c.DateTimeFormat.MonthGenitiveNames = c.DateTimeFormat.MonthGenitiveNames.Select(Mayus).ToArray();
        c.DateTimeFormat.AbbreviatedMonthNames = c.DateTimeFormat.AbbreviatedMonthNames.Select(Mayus).ToArray();
        c.DateTimeFormat.AbbreviatedMonthGenitiveNames = c.DateTimeFormat.AbbreviatedMonthGenitiveNames.Select(Mayus).ToArray();
        return c;
    }

    private static string Fecha(DateOnly fecha, string formato) =>
        fecha.ToString(formato.Length == 1 ? "%" + formato : formato, Cultura);

    /// <summary>El nombre (sin extensión) que da la plantilla con estos datos; sin caracteres que Windows no admite.</summary>
    public static string Aplicar(string plantilla, DatosNombre d)
    {
        string texto = Marca().Replace(plantilla, m =>
        {
            string formato = m.Groups[2].Success ? m.Groups[2].Value : "";
            return m.Groups[1].Value switch
            {
                "Nombre" => CarpetaDocumentos.NombreCompacto(d.Nombre),
                "NombreConEspacios" => string.Join(' ', d.Nombre.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
                "Documento" => d.Documento,
                "TipoDocumento" => d.TipoDocumento,
                "Cie10" => d.Cie10 ?? "",
                "Historia" => d.Historia ?? TipoHistoria.PorDefecto,
                "Mes" => Fecha(d.Mes, formato.Length > 0 ? formato : "MMMMyyyy"),
                "Fecha" => Fecha(d.Fecha ?? d.Mes, formato.Length > 0 ? formato : "ddMMyyyy"),
                _ => m.Value,
            };
        });
        var invalidos = Path.GetInvalidFileNameChars();
        string limpio = new string(texto.Where(ch => !invalidos.Contains(ch)).ToArray());
        return Regex.Replace(limpio, @"\s+", " ").Trim().TrimEnd('.', ' ');
    }

    /// <summary>Qué tiene de malo una plantilla, en palabras para el profesional; null si sirve.</summary>
    public static string? Error(string plantilla)
    {
        if (string.IsNullOrWhiteSpace(plantilla)) return "El estándar está vacío.";
        if (plantilla.Count(ch => ch == '{') != plantilla.Count(ch => ch == '}'))
            return "Hay una llave «{» o «}» sin cerrar.";
        foreach (Match m in Marca().Matches(plantilla))
        {
            var dato = Datos.FirstOrDefault(x => x.Codigo == m.Groups[1].Value);
            if (dato is null) return $"«{m.Value}» no es un dato que se pueda usar.";
            if (m.Groups[2].Success && !dato.ConFormato) return $"«{m.Value}» no admite formato.";
            if (m.Groups[2].Success)
            {
                if (m.Groups[2].Value.Length == 0) return $"«{m.Value}» no tiene formato de fecha.";
                try { _ = Fecha(Ejemplo.Mes, m.Groups[2].Value); }
                catch (FormatException) { return $"El formato de fecha de «{m.Value}» no es válido."; }
            }
        }
        string resto = Marca().Replace(plantilla, "");
        if (resto.Contains('{') || resto.Contains('}')) return "Hay una llave «{» o «}» suelta.";
        if (resto.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "El texto tiene caracteres que Windows no admite en un nombre de archivo (\\ / : * ? \" < > |).";
        if (!plantilla.Contains("{Nombre") && !plantilla.Contains("{Documento}"))
            return "Debe llevar el nombre o el número de documento del paciente, para saber de quién es el archivo.";
        return Aplicar(plantilla, Ejemplo).Length == 0 ? "El estándar da un nombre vacío." : null;
    }

    /// <summary>«Laura (2)» → «Laura»: el sufijo que se agrega para no pisar otro archivo.</summary>
    internal static string SinSufijo(string nombre) => Regex.Replace(nombre, @" \(\d+\)$", "");
}

/// <summary>
/// Los estándares guardados en la base (parámetros «nombre_archivo_…»): viajan con la base y, en el modo de prueba,
/// cambiarlos solo cambia la copia. Aplicarlos renombra los archivos ya guardados.
/// </summary>
public sealed class EstandaresNombre(BaseDatos baseDatos)
{
    private static string Clave(TipoArchivo tipo) => "nombre_archivo_" + tipo.ToString().ToLowerInvariant();

    public string Plantilla(TipoArchivo tipo) =>
        new Parametros(baseDatos).Obtener(Clave(tipo)) is { Length: > 0 } guardada ? guardada : PlantillaNombre.Predeterminada(tipo);

    public bool EsPredeterminada(TipoArchivo tipo) => Plantilla(tipo) == PlantillaNombre.Predeterminada(tipo);

    /// <summary>Guarda el estándar (null o el predeterminado: vuelve al predeterminado). Lanza si no es válido.</summary>
    public void Guardar(TipoArchivo tipo, string? plantilla, AutorCambio autor)
    {
        if (plantilla is not null && PlantillaNombre.Error(plantilla) is { } error) throw new ArgumentException(error);
        string? valor = plantilla is null || plantilla == PlantillaNombre.Predeterminada(tipo) ? null : plantilla;
        new Parametros(baseDatos).Guardar(Clave(tipo), valor, autor);
    }

    /// <summary>El nombre (sin extensión) de un documento del paciente.</summary>
    /// <param name="mes">"AAAA-MM": el mes del documento (en la orden de cobro, el mes en que se usa).</param>
    /// <param name="fecha">Fecha propia del documento ("AAAA-MM-DD" o "AAAA-MM").</param>
    /// <param name="historia">Tipo de historia clínica (ECC, AD5…).</param>
    public string Nombre(ClaseDocumento clase, Paciente paciente, string? mes, string? fecha = null, string? historia = null) =>
        PlantillaNombre.Aplicar(Plantilla(PlantillaNombre.Tipo(clase)), Datos(paciente, mes, fecha, historia));

    public string Nombre(ClaseDocumento clase, Paciente paciente, DateOnly mes, string? fecha = null, string? historia = null) =>
        Nombre(clase, paciente, MesDeOrden.Clave(mes), fecha, historia);

    private static DatosNombre Datos(Paciente p, string? mes, string? fecha, string? historia)
    {
        DateOnly? propia = LeerFecha(fecha);
        DateOnly elMes = LeerFecha(mes) ?? (propia is { } f ? new DateOnly(f.Year, f.Month, 1) : DateOnly.FromDateTime(DateTime.Today));
        return new DatosNombre(p.Nombre, p.Documento, p.TipoDocumento, p[ColumnasPaciente.Cie10], historia, elMes, propia);
    }

    private static DateOnly? LeerFecha(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto)) return null;
        if (DateOnly.TryParseExact(texto, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        if (DateOnly.TryParseExact(texto, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) return m;
        return null;
    }

    private sealed record Fila(long Id, long PacienteId, string Tipo, string? Mes, string? RutaPdf, string? RutaDocx,
                               string? FechaDocumento, string? NombreOriginal, string? Subtipo);

    /// <summary>Cuántos documentos guardados hay de esos tipos (para avisar antes de renombrar).</summary>
    public int Contar(IEnumerable<TipoArchivo> tipos)
    {
        var codigos = tipos.SelectMany(PlantillaNombre.Codigos).ToList();
        using var c = baseDatos.Abrir();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM documentos WHERE tipo IN @codigos AND (ruta_pdf IS NOT NULL OR ruta_docx IS NOT NULL);",
                                    new { codigos });
    }

    /// <summary>
    /// Renombra los archivos guardados de esos tipos (todos si es null) con el estándar actual. Se quedan en su carpeta
    /// de mes. Si un archivo no se puede renombrar (abierto, sin permiso), se deja como estaba y se cuenta en Errores.
    /// A las historias clínicas sin tipo guardado se les detecta (ECC, AD5…) por el título o el nombre original.
    /// </summary>
    public ResultadoRenombrado AplicarATodos(CarpetaDocumentos carpeta, IEnumerable<TipoArchivo>? tipos = null,
                                            AutorCambio autor = AutorCambio.Usuario, IProgress<(int Hechos, int Total)>? progreso = null)
    {
        var codigos = (tipos ?? PlantillaNombre.Tipos).SelectMany(PlantillaNombre.Codigos).ToList();
        List<Fila> filas;
        using (var c = baseDatos.Abrir())
            filas = c.Query<Fila>("""
                SELECT id, paciente_id, tipo, mes, ruta_pdf, ruta_docx, fecha_documento, nombre_original, subtipo
                FROM documentos WHERE tipo IN @codigos AND (ruta_pdf IS NOT NULL OR ruta_docx IS NOT NULL) ORDER BY id;
                """, new { codigos }).ToList();

        var pacientes = new RegistroPacientes(baseDatos);
        var cache = new Dictionary<long, Paciente?>();
        int renombrados = 0, sinCambio = 0, hechos = 0;
        var errores = new List<string>();
        var avisosHistoria = new List<string>();
        foreach (var f in filas)
        {
            progreso?.Report((hechos++, filas.Count));
            if (!cache.TryGetValue(f.PacienteId, out var paciente)) cache[f.PacienteId] = paciente = pacientes.Obtener(f.PacienteId);
            if (paciente is null) continue;
            var actuales = new[] { f.RutaPdf, f.RutaDocx }.Where(r => r is not null && carpeta.Existe(r)).Cast<string>().ToList();
            if (actuales.Count == 0) { sinCambio++; continue; }

            string? historia = f.Subtipo;
            if (f.Tipo == "ECC" && historia is null)
            {
                var tipo = TipoHistoria.ReconocerArchivo(carpeta.Absoluta(actuales[0]), f.NombreOriginal);
                historia = tipo.Sigla;
                if (tipo.Aviso(f.NombreOriginal ?? Path.GetFileName(actuales[0])) is { } aviso) avisosHistoria.Add($"{paciente.Nombre}: {aviso}");
                using var c = baseDatos.Abrir();
                c.Execute("UPDATE documentos SET subtipo = @historia WHERE id = @Id;", new { historia, f.Id });
            }

            // Se queda en su carpeta de mes («<paciente>\2026-11\archivo.pdf»); historia, CUPS, consentimiento e
            // informes de pruebas van a «0DocumentosGenerales».
            string carpetaActual = Path.GetFileName(Path.GetDirectoryName(actuales[0])) ?? "";
            string mesCarpeta = carpetaActual.Length == 7 ? carpetaActual : f.Mes ?? "";
            var clase = Enum.GetValues<ClaseDocumento>().First(x => RegistroDocumentos.Codigo(x) == f.Tipo);
            string destino = CarpetaDocumentos.Subcarpeta(clase, mesCarpeta);
            string nombre = Nombre(clase, paciente, f.Mes ?? mesCarpeta, f.FechaDocumento, historia);
            if (string.Equals(carpetaActual, destino, StringComparison.OrdinalIgnoreCase) &&
                actuales.All(r => PlantillaNombre.SinSufijo(Path.GetFileNameWithoutExtension(r)) == nombre)) { sinCambio++; continue; }

            try
            {
                var nuevas = carpeta.Renombrar(actuales, paciente, destino, nombre);
                string? pdf = nuevas.FirstOrDefault(r => r.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) ?? f.RutaPdf;
                string? docx = nuevas.FirstOrDefault(r => r.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) ?? f.RutaDocx;
                using var c = baseDatos.Abrir();
                c.Execute("UPDATE documentos SET ruta_pdf = @pdf, ruta_docx = @docx WHERE id = @Id;", new { pdf, docx, f.Id });
                RegistroCambios.Registrar(c, null, autor, "documentos", f.Id, "ruta_pdf", f.RutaPdf ?? f.RutaDocx, pdf ?? docx);
                renombrados++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errores.Add($"{Path.GetFileName(actuales[0])}: {ex.Message}");
            }
        }
        progreso?.Report((filas.Count, filas.Count));
        return new ResultadoRenombrado(renombrados, sinCambio, errores) { AvisosHistoria = avisosHistoria };
    }

    /// <summary>
    /// Una sola vez: los archivos guardados antes de los estándares («…OrdenCobroDiciembre2026», «…CUPSNoviembre2026»,
    /// «…ConsentimientoInformado», o con el nombre con que llegaron) pasan al estándar.
    /// </summary>
    public ResultadoRenombrado? AplicarUnaVez(CarpetaDocumentos carpeta)
    {
        var parametros = new Parametros(baseDatos);
        const string Hecho = "estandares_nombre_aplicados";
        if (parametros.Obtener(Hecho) == "1") return null;
        var r = AplicarATodos(carpeta, autor: AutorCambio.Importacion);
        parametros.Guardar(Hecho, "1", AutorCambio.Importacion);
        return r;
    }

    /// <summary>
    /// Una sola vez: la historia clínica, la CUPS, el consentimiento y los informes de pruebas ya guardados pasan de su
    /// carpeta de mes a «0DocumentosGenerales» (y al estándar de nombre, si no lo tenían).
    /// </summary>
    public ResultadoRenombrado? MoverAGeneralesUnaVez(CarpetaDocumentos carpeta)
    {
        var parametros = new Parametros(baseDatos);
        const string Hecho = "documentos_generales_movidos_0";
        if (parametros.Obtener(Hecho) == "1") return null;
        var r = AplicarATodos(carpeta, [TipoArchivo.HistoriaClinica, TipoArchivo.Cups, TipoArchivo.Consentimiento, TipoArchivo.InformePruebas],
                              AutorCambio.Importacion);
        parametros.Guardar(Hecho, "1", AutorCambio.Importacion);
        return r;
    }

    /// <summary>
    /// Una sola vez: las historias clínicas ya guardadas cuyo título dice otro tipo que el guardado (las «PRUEBA
    /// COGNITIVA – AYUDA DIAGNÓSTICA» que quedaron como ECC por el nombre del archivo son AD4; cualquier «Ayuda
    /// diagnóstica» es una AD) se corrigen y se renombran. Si el título no dice nada, se deja lo que había. Devuelve cuántas se corrigieron.
    /// </summary>
    public int RevisarTiposHistoriaUnaVez(CarpetaDocumentos carpeta)
    {
        var parametros = new Parametros(baseDatos);
        const string Hecho = "tipos_historia_por_titulo_revisados";
        if (parametros.Obtener(Hecho) == "1") return 0;

        List<(long Id, string? RutaPdf, string? RutaDocx, string? Subtipo, string? NombreOriginal)> filas;
        using (var c = baseDatos.Abrir())
            filas = c.Query<(long, string?, string?, string?, string?)>("""
                SELECT id, ruta_pdf, ruta_docx, subtipo, nombre_original FROM documentos
                WHERE tipo = 'ECC' AND (ruta_pdf IS NOT NULL OR ruta_docx IS NOT NULL) ORDER BY id;
                """).ToList();

        int corregidas = 0;
        foreach (var f in filas)
        {
            string? ruta = new[] { f.RutaPdf, f.RutaDocx }.FirstOrDefault(r => r is not null && carpeta.Existe(r));
            if (ruta is null) continue;
            var tipo = TipoHistoria.ReconocerArchivo(carpeta.Absoluta(ruta), f.NombreOriginal);
            bool corregir = tipo.PorTitulo
                ? tipo.Sigla != f.Subtipo
                // «Ayuda diagnóstica» sin número: es una AD aunque se haya guardado como ECC.
                : tipo.Origen == OrigenTipoHistoria.TituloSinNumero && f.Subtipo?.StartsWith("AD") != true;
            if (!corregir) continue;
            using var c = baseDatos.Abrir();
            c.Execute("UPDATE documentos SET subtipo = @Sigla WHERE id = @Id;", new { tipo.Sigla, f.Id });
            RegistroCambios.Registrar(c, null, AutorCambio.Importacion, "documentos", f.Id, "subtipo", f.Subtipo, tipo.Sigla);
            corregidas++;
        }
        if (corregidas > 0) AplicarATodos(carpeta, [TipoArchivo.HistoriaClinica], AutorCambio.Importacion);
        parametros.Guardar(Hecho, "1", AutorCambio.Importacion);
        return corregidas;
    }
}

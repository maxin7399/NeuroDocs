using NeuroDocs.Models;
using NeuroDocs.Services;
using static NeuroDocs.Services.TextoUtil;

namespace NeuroDocs.Datos;

/// <summary>Un archivo de la carpeta que no se importa, y por qué (se le muestra al profesional).</summary>
public sealed record ArchivoIgnorado(string Ruta, string RutaRelativa, string Motivo);

/// <summary>Un documento de la carpeta: el PDF y, si lo hay, su Word con el mismo nombre en la misma carpeta.</summary>
/// <param name="Rutas">Rutas absolutas de origen (el PDF primero).</param>
/// <param name="RutaRelativa">Ruta del primer archivo dentro de la carpeta elegida (se guarda como nombre original).</param>
/// <param name="YaEstaba">El expediente del paciente ya tiene este mismo archivo: no se vuelve a copiar.</param>
/// <param name="Orden">Qué pasará con la orden (nueva, ya registrada o repetida); null si no es orden o se repite en la carpeta.</param>
public sealed record DocumentoAImportar(
    IReadOnlyList<string> Rutas, string RutaRelativa, string Sha256, DocumentoReconocido Datos, bool YaEstaba, ResultadoOrden? Orden)
{
    public string? RutaPdf => Rutas.FirstOrDefault(r => r.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
    public string? RutaDocx => Rutas.FirstOrDefault(r => r.EndsWith(".docx", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Lo que la carpeta trae de un paciente, comparado con la base.</summary>
/// <param name="Existente">El paciente ya registrado con ese documento, o null si es nuevo.</param>
/// <param name="Diferencias">Datos que los documentos traen distintos a los guardados: no se cambian solos.</param>
/// <param name="Completados">Datos vacíos en la base que se completarán.</param>
/// <param name="Duda">
/// El número de documento no cuadra con un paciente ya registrado (mismo nombre con otro número, o mismo número con
/// otro tipo): nunca se tolera. Por defecto el paciente se deja para revisar y no se importa.
/// </param>
public sealed record PacienteAImportar(
    string Numero, DocumentoIdentidad? Documento, string Nombre, Paciente? Existente,
    IReadOnlyList<string> Completados, IReadOnlyList<Diferencia> Diferencias, IReadOnlyList<DocumentoAImportar> Documentos,
    DatosPaciente? DatosPaciente, DatosOrden? DatosOrden, string? Duda = null)
{
    /// <summary>Con <see cref="Duda"/>: el profesional revisó y quiere importarlo igual como paciente aparte.</summary>
    public bool ImportarIgual { get; set; }
    /// <summary>Se importa ahora: sin duda sobre su documento, o con ella si el profesional lo pidió.</summary>
    public bool SeImporta => Duda is null || ImportarIgual;
    public bool Nuevo => Existente is null;
    public int DocumentosNuevos => Documentos.Count(d => !d.YaEstaba);
    public int OrdenesNuevas => Documentos.Count(d => d.Orden is { Estado: EstadoOrden.Registrada });
    /// <summary>Hay algo que hacer con este paciente.</summary>
    public bool TieneCambios => Nuevo || DocumentosNuevos > 0 || OrdenesNuevas > 0 || Completados.Count > 0;
}

public sealed record AnalisisImportacion(string Carpeta, IReadOnlyList<PacienteAImportar> Pacientes, IReadOnlyList<ArchivoIgnorado> Ignorados)
{
    public int DocumentosNuevos => Pacientes.Sum(p => p.DocumentosNuevos);
    public bool HayAlgoQueImportar => Pacientes.Any(p => p.TieneCambios);
}

/// <summary>No se puede escribir en la carpeta de documentos de los pacientes: no se importó nada.</summary>
public sealed class CarpetaSinEscrituraException(string mensaje) : IOException(mensaje);

public sealed record DiferenciasPaciente(Paciente Paciente, IReadOnlyList<Diferencia> Diferencias);

public sealed record ResumenImportacionCarpeta(
    int PacientesNuevos, int PacientesActualizados, int Documentos, int Ordenes,
    IReadOnlyList<AvisoImportacion> Avisos, IReadOnlyList<DiferenciasPaciente> Diferencias, string? CopiaPrevia, bool Cancelado,
    int OrdenesYaRegistradas = 0);

/// <summary>Qué tan importante es un aviso de la importación (para el color y el orden en que se muestra).</summary>
public enum GravedadAviso { Informacion, Revisar, Problema }

/// <summary>Un aviso de la importación, para mostrarlo agrupado por paciente y en palabras sencillas.</summary>
public sealed record AvisoImportacion(string Paciente, string Mensaje, GravedadAviso Gravedad);

/// <summary>
/// Importa una carpeta con los documentos de los pacientes (con subcarpetas, en cualquier orden): reconoce cada PDF y Word
/// por su contenido, lo agrupa por número de documento, registra pacientes y órdenes, y copia cada archivo al expediente
/// con el nombre que usa la app. La carpeta original no se toca. Importar dos veces no duplica nada.
/// </summary>
public sealed class ImportadorCarpeta(Entorno entorno)
{
    private static readonly HashSet<string> Extensiones = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".docx" };
    private static readonly HashSet<string> Sistema = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "thumbs.db", ".ds_store" };

    // ───────────── Análisis (no guarda nada) ─────────────

    public AnalisisImportacion Analizar(string carpeta, IProgress<(int Hechos, int Total)>? progreso = null, CancellationToken ct = default)
    {
        carpeta = Path.GetFullPath(carpeta);
        var ignorados = new List<ArchivoIgnorado>();
        var candidatos = new List<string>();

        foreach (string ruta in Directory.EnumerateFiles(carpeta, "*", SearchOption.AllDirectories))
        {
            string nombre = Path.GetFileName(ruta);
            if (nombre.StartsWith("~$") || Sistema.Contains(nombre)) continue; // temporales de Word y archivos de Windows
            if (Extensiones.Contains(Path.GetExtension(ruta))) candidatos.Add(ruta);
            else ignorados.Add(Ignorado(carpeta, ruta, "No es PDF ni Word (.docx)."));
        }

        // En orden alfabético: si un archivo está repetido, se queda el primero (resultado siempre igual).
        candidatos.Sort(StringComparer.OrdinalIgnoreCase);

        // Leer los PDF es lo lento: en paralelo, guardando el resultado en su posición para que el orden no cambie.
        var lecturas = new (Clasificacion Clasificacion, string Sha256)[candidatos.Count];
        int hechos = 0;
        Parallel.For(0, candidatos.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
        {
            string sha;
            try { sha = CarpetaDocumentos.Sha256(candidatos[i]); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lecturas[i] = (new Clasificacion(null, $"No se pudo abrir: {ex.Message}"), "");
                progreso?.Report((Interlocked.Increment(ref hechos), candidatos.Count));
                return;
            }
            lecturas[i] = (ClasificadorDocumentos.Leer(candidatos[i]), sha);
            progreso?.Report((Interlocked.Increment(ref hechos), candidatos.Count));
        });
        ct.ThrowIfCancellationRequested();

        // Reconocidos, y el mismo archivo repetido en otra subcarpeta se cuenta una vez.
        var reconocidos = new List<(string Ruta, string Sha, DocumentoReconocido Datos)>();
        var sinReconocer = new List<(string Ruta, string Sha, Clasificacion Clasificacion)>();
        var vistos = new Dictionary<string, string>();
        for (int i = 0; i < candidatos.Count; i++)
        {
            var (clasificacion, sha) = lecturas[i];
            if (sha.Length > 0 && vistos.TryGetValue(sha, out var primero))
            {
                ignorados.Add(Ignorado(carpeta, candidatos[i], $"Es el mismo archivo que «{Path.GetRelativePath(carpeta, primero)}»."));
                continue;
            }
            if (sha.Length > 0) vistos[sha] = candidatos[i];

            if (clasificacion.Documento is { } datos) reconocidos.Add((candidatos[i], sha, datos));
            else sinReconocer.Add((candidatos[i], sha, clasificacion));
        }

        var pacientesBase = entorno.Pacientes.Todos();

        // Un informe de pruebas no trae el documento del paciente: se reconoce si nombra a uno de la carpeta o de la base.
        var nombres = reconocidos.Where(r => r.Datos.Nombre is not null).Select(r => (Nombre: Normalizar(r.Datos.Nombre!), r.Datos.Numero))
            .Concat(pacientesBase.Select(p => (Nombre: Normalizar(p.Nombre), Numero: p.Documento)))
            .Where(n => n.Nombre.Split(' ').Length >= 3)
            .Distinct()
            .ToList();
        foreach (var (ruta, sha, clasificacion) in sinReconocer)
        {
            var numeros = clasificacion.Motivo == ClasificadorDocumentos.NoReconocido
                ? nombres.Where(n => clasificacion.TextoNormalizado.Contains(n.Nombre)).Select(n => n.Numero).Distinct().ToList()
                : [];
            if (numeros.Count == 1)
            {
                var fecha = File.GetLastWriteTime(ruta);
                var mesNombre = ClasificadorDocumentos.MesDelNombre(Path.GetFileName(ruta));
                reconocidos.Add((ruta, sha, new DocumentoReconocido(clasificacion.ClaseProbable ?? ClaseDocumento.Examen, numeros[0], null, null,
                    mesNombre ?? new DateOnly(fecha.Year, fecha.Month, 1), mesNombre is null, null, null, null)));
            }
            else
            {
                ignorados.Add(Ignorado(carpeta, ruta, clasificacion.Motivo == ClasificadorDocumentos.NoReconocido && numeros.Count > 1
                    ? "Nombra a más de un paciente: no se sabe de quién es."
                    : clasificacion.Motivo!));
            }
        }

        var pacientes = new List<PacienteAImportar>();
        foreach (var grupo in reconocidos.GroupBy(r => r.Datos.Numero))
        {
            ct.ThrowIfCancellationRequested();
            var documentos = Emparejar(carpeta, grupo.ToList());
            var paciente = AnalizarPaciente(grupo.Key, documentos, pacientesBase, out string? problema);
            if (paciente is not null) pacientes.Add(paciente);
            else ignorados.AddRange(documentos.SelectMany(d => d.Rutas).Select(r => Ignorado(carpeta, r, problema!)));
        }

        return new AnalisisImportacion(carpeta,
            pacientes.OrderBy(p => p.Nombre, StringComparer.CurrentCultureIgnoreCase).ToList(),
            ignorados.OrderBy(i => i.RutaRelativa, StringComparer.CurrentCultureIgnoreCase).ToList());
    }

    private static ArchivoIgnorado Ignorado(string carpeta, string ruta, string motivo) =>
        new(ruta, Path.GetRelativePath(carpeta, ruta), motivo);

    /// <summary>El PDF y el Word con el mismo nombre, en la misma carpeta y del mismo tipo, son un solo documento.</summary>
    private static List<(List<string> Rutas, string Relativa, string Sha, DocumentoReconocido Datos)> Emparejar(
        string carpeta, List<(string Ruta, string Sha, DocumentoReconocido Datos)> archivos)
    {
        var resultado = new List<(List<string>, string, string, DocumentoReconocido)>();
        foreach (var par in archivos.GroupBy(a => (Path.ChangeExtension(a.Ruta, null).ToLowerInvariant(), a.Datos.Clase)))
        {
            var pdf = par.Where(a => a.Ruta.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();
            var docx = par.Where(a => !a.Ruta.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)).ToList();
            if (pdf.Count == 1 && docx.Count == 1)
            {
                // El PDF manda (es el que se entrega); la huella es la del PDF.
                resultado.Add(([pdf[0].Ruta, docx[0].Ruta], Path.GetRelativePath(carpeta, pdf[0].Ruta), pdf[0].Sha, pdf[0].Datos));
                continue;
            }
            foreach (var a in par) resultado.Add(([a.Ruta], Path.GetRelativePath(carpeta, a.Ruta), a.Sha, a.Datos));
        }
        return resultado;
    }

    private PacienteAImportar? AnalizarPaciente(string numero,
        List<(List<string> Rutas, string Relativa, string Sha, DocumentoReconocido Datos)> documentos,
        IReadOnlyList<Paciente> pacientesBase, out string? problema)
    {
        problema = null;
        var porFecha = documentos.OrderByDescending(d => d.Datos.Fecha ?? d.Datos.Mes.ToString("yyyy-MM")).ToList();

        // Identidad y datos: de la historia clínica más reciente; si no hay, del plan o informe más reciente.
        var fuente = porFecha.FirstOrDefault(d => d.Datos.Clase == ClaseDocumento.Ecc).Datos
                     ?? porFecha.FirstOrDefault(d => d.Datos.Paciente is not null).Datos;
        var ordenDatos = porFecha.Where(d => d.Datos.Orden is not null).OrderByDescending(d => d.Datos.Mes).FirstOrDefault().Datos?.Orden;
        var identidad = fuente?.Documento ?? porFecha.Select(d => d.Datos.Documento).FirstOrDefault(d => d is not null);

        Paciente? existente = identidad is not null
            ? entorno.Pacientes.ObtenerPorDocumento(identidad)
            : pacientesBase.Where(p => p.Documento == numero).Take(2).ToList() is [var unico] ? unico : null;

        if (identidad is null && existente is null)
        {
            problema = "Solo hay solicitudes de servicio (CUPS) o informes de este paciente, sin el tipo de documento: " +
                       "agrega a la carpeta su historia clínica o su orden de cobro.";
            return null;
        }

        IReadOnlyList<string> completados = [];
        IReadOnlyList<Diferencia> diferencias = [];
        var datosPaciente = fuente?.Paciente ?? Identificacion(identidad ?? new DocumentoIdentidad(existente!.TipoDocumento, numero));
        var simulado = entorno.Pacientes.Sincronizar(datosPaciente, ordenDatos, AutorCambio.Importacion, simular: true);
        if (simulado.Exito)
        {
            completados = simulado.Completados;
            diferencias = simulado.Diferencias;
            // Registrado con el mismo número y la otra de T.I. / C.C., ya mayor de edad: es la misma persona.
            if (existente is null && !simulado.Nuevo && simulado.Paciente is { } mismo)
                existente = entorno.Pacientes.Obtener(mismo.Id);
        }

        IReadOnlyList<DocumentoGuardado> registrados = existente is null ? [] : entorno.RegistroDocumentos.DePaciente(existente.Id);
        var ordenesVistas = new HashSet<string>();
        var resultado = new List<DocumentoAImportar>();
        foreach (var d in documentos.OrderBy(d => d.Datos.Mes).ThenBy(d => d.Datos.Clase))
        {
            List<string> huellas = d.Rutas.Count == 1 ? [d.Sha] : d.Rutas.Select(CarpetaDocumentos.Sha256).ToList();
            bool yaEstaba = registrados.Any(r => r.Sha256 is { } s && huellas.Contains(s)
                                                 && (entorno.Documentos.Existe(r.RutaPdf) || entorno.Documentos.Existe(r.RutaDocx)));

            ResultadoOrden? orden = null;
            if (d.Datos.Orden is { } o && (o.NumeroOrden is null || ordenesVistas.Add(o.NumeroOrden)))
                orden = entorno.Ordenes.Verificar(existente?.Id, o, d.Datos.Mes);
            resultado.Add(new DocumentoAImportar(d.Rutas, d.Relativa, d.Sha, d.Datos, yaEstaba, orden));
        }

        string nombre = existente?.Nombre
                        ?? fuente?.Nombre
                        ?? documentos.Select(d => d.Datos.Nombre).FirstOrDefault(n => n is not null)
                        ?? $"Documento {numero}";
        return new PacienteAImportar(numero, identidad, nombre, existente, completados, diferencias, resultado,
                                     fuente?.Paciente, ordenDatos, existente is null ? Duda(identidad, nombre, pacientesBase) : null);
    }

    /// <summary>
    /// Un paciente nuevo cuyo documento podría estar mal: ya hay uno con el mismo número y otro tipo (T.I. que pasó a
    /// C.C., o un error al escribirlo) o con el mismo nombre y otro número. El número nunca se corrige solo.
    /// </summary>
    private static string? Duda(DocumentoIdentidad? identidad, string nombre, IReadOnlyList<Paciente> pacientesBase)
    {
        if (identidad is not null && pacientesBase.FirstOrDefault(p => p.Documento == identidad.Numero) is { } mismoNumero)
            return $"Ya hay un paciente con el número {identidad.Numero} pero como {mismoNumero.TipoDocumento}: " +
                   $"{mismoNumero.Nombre}. Este documento dice {identidad.Tipo}.";

        int palabras = nombre.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var mismoNombre = pacientesBase.FirstOrDefault(p =>
            ToleranciaDatos.Clave(p.Nombre) == ToleranciaDatos.Clave(nombre)
            || (palabras >= 3 && ToleranciaDatos.NombresParecidos(p.Nombre, nombre)));
        return mismoNombre is null ? null
            : $"Ya hay un paciente con un nombre igual o parecido y otro número de documento: {mismoNombre.Nombre} " +
              $"({mismoNombre.TipoDocumento} {mismoNombre.Documento}). Este documento dice {identidad?.ToString() ?? "otro número"}.";
    }

    /// <summary>Datos mínimos para registrar a un paciente que solo tiene órdenes: su documento.</summary>
    private static DatosPaciente Identificacion(DocumentoIdentidad documento) =>
        new(new Dictionary<string, string> { [CamposPaciente.Identificacion] = $"{documento.Tipo} {documento.Numero}" }, []);

    // ───────────── Importación ─────────────

    /// <summary>
    /// Registra lo analizado. Antes copia la base (en <c>copias-importacion</c>). Se puede cancelar entre un paciente y
    /// otro: lo importado hasta ahí queda bien guardado, y repetir la importación completa lo que falte sin duplicar.
    /// </summary>
    public ResumenImportacionCarpeta Importar(AnalisisImportacion analisis, IProgress<(int Hechos, int Total)>? progreso = null,
                                       CancellationToken ct = default)
    {
        var porHacer = analisis.Pacientes.Where(p => p.TieneCambios && p.SeImporta).ToList();
        // Antes de tocar la base: si Windows no deja escribir en la carpeta de documentos, no se importa nada a medias.
        if (porHacer.Any(p => p.DocumentosNuevos > 0) && entorno.Documentos.ProbarEscritura() is { } motivo)
            throw new CarpetaSinEscrituraException(motivo);
        string? copia = porHacer.Count > 0 ? entorno.BaseDatos.CopiarAntesDeImportar() : null; // sin nada que guardar, no hace falta
        var avisos = new List<AvisoImportacion>();
        var diferencias = new List<DiferenciasPaciente>();
        int nuevos = 0, actualizados = 0, documentos = 0, ordenes = 0, ordenesYa = 0, hechos = 0;
        foreach (var p in analisis.Pacientes.Where(p => !p.SeImporta))
            avisos.Add(new(p.Nombre, $"Se dejó para revisar y no se importó. {p.Duda}", GravedadAviso.Revisar));
        // Sin nada nuevo que guardar, sus datos distintos igual se ofrecen para revisar.
        foreach (var p in analisis.Pacientes.Where(p => !p.TieneCambios && p.Existente is not null && p.Diferencias.Count > 0))
            diferencias.Add(new DiferenciasPaciente(p.Existente!, p.Diferencias));
        int total = porHacer.Sum(p => p.Documentos.Count);

        foreach (var p in porHacer)
        {
            if (ct.IsCancellationRequested)
                return new ResumenImportacionCarpeta(nuevos, actualizados, documentos, ordenes, avisos, diferencias, copia, Cancelado: true, ordenesYa);

            var registro = entorno.Pacientes.Sincronizar(
                p.DatosPaciente ?? Identificacion(p.Documento ?? new DocumentoIdentidad(p.Existente!.TipoDocumento, p.Numero)),
                p.DatosOrden, AutorCambio.Importacion);
            var paciente = registro.Paciente ?? p.Existente;
            if (paciente is null)
            {
                avisos.Add(new(p.Nombre, $"No se pudo registrar ({registro.Error}), así que sus documentos no se importaron.", GravedadAviso.Problema));
                hechos += p.Documentos.Count;
                continue;
            }
            if (registro.Nuevo) nuevos++;
            else if (p.DocumentosNuevos > 0 || p.OrdenesNuevas > 0 || registro.Completados.Count > 0) actualizados++;
            if (registro.Diferencias.Count > 0) diferencias.Add(new DiferenciasPaciente(paciente, registro.Diferencias));

            foreach (var d in p.Documentos)
            {
                try
                {
                    long documentoId = Copiar(paciente, d, out bool copiado, out string? avisoHistoria);
                    if (copiado) documentos++;
                    if (avisoHistoria is not null) avisos.Add(new(paciente.Nombre, avisoHistoria, GravedadAviso.Revisar));
                    if (d.Orden is not null && d.Datos.Orden is { } orden)
                    {
                        var r = entorno.Ordenes.Registrar(paciente.Id, orden, d.Datos.Mes, AutorCambio.Importacion, documentoId);
                        if (r.Estado == EstadoOrden.Registrada) ordenes++;
                        if (r.Reemplaza is { } anterior)
                            avisos.Add(new(paciente.Nombre,
                                $"La orden de cobro N.º {orden.NumeroOrden ?? "nueva"} reemplaza a la N.º {anterior} de " +
                                $"{FormatoFecha.MesAnio(d.Datos.Mes).ToLowerInvariant()}; la anterior queda guardada en el historial.",
                                GravedadAviso.Informacion));
                        else if (r.Estado == EstadoOrden.Repetida && r.Mensaje.Contains("este mismo paciente"))
                            ordenesYa++; // la misma orden en otro archivo o importada otra vez: ya estaba, no hay nada que hacer
                        else if (r.Estado == EstadoOrden.Repetida) avisos.Add(AvisoOrdenRepetida(paciente, d, r));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    avisos.Add(new(paciente.Nombre, $"No se pudo copiar «{Path.GetFileName(d.RutaRelativa)}»: {ex.Message}", GravedadAviso.Problema));
                }
                progreso?.Report((++hechos, total));
            }
        }

        return new ResumenImportacionCarpeta(nuevos, actualizados, documentos, ordenes, avisos, diferencias, copia, Cancelado: false, ordenesYa);
    }

    /// <summary>
    /// El número de orden ya está registrado para otro paciente (o el mismo paciente en otro mes, si no fue la misma
    /// orden): «La orden de cobro del archivo «…pdf» (de noviembre de 2026) trae la orden 2808-1, que ya se usó…».
    /// </summary>
    public static AvisoImportacion AvisoOrdenRepetida(Paciente paciente, DocumentoAImportar d, ResultadoOrden r)
    {
        string tipo = d.Datos.Clase == ClaseDocumento.OrdenCobro ? "La orden de cobro" : "La solicitud CUPS";
        const string prefijo = "Orden repetida: la orden ";
        string detalle = r.Mensaje.StartsWith(prefijo, StringComparison.Ordinal)
            ? "el número " + r.Mensaje[prefijo.Length..].Replace(" ya se usó", ", que ya se usó")
            : r.Mensaje;
        return new AvisoImportacion(paciente.Nombre,
            $"{tipo} del archivo «{Path.GetFileName(d.RutaRelativa)}» trae {detalle} Revisa que sea la orden correcta.",
            GravedadAviso.Problema);
    }

    /// <summary>Copia el documento al expediente con el nombre de la app y lo registra. Si ya estaba, devuelve el registrado.</summary>
    private long Copiar(Paciente paciente, DocumentoAImportar d, out bool copiado, out string? avisoHistoria)
    {
        avisoHistoria = null;
        var huellas = d.Rutas.Select(CarpetaDocumentos.Sha256).ToList();
        var igual = entorno.RegistroDocumentos.DePaciente(paciente.Id).FirstOrDefault(r =>
            r.Sha256 is { } s && huellas.Contains(s) && (entorno.Documentos.Existe(r.RutaPdf) || entorno.Documentos.Existe(r.RutaDocx)));
        copiado = igual is null;
        if (igual is not null) return igual.Id;

        string mes = MesDeOrden.Clave(d.Datos.Mes);
        string? historia = null;
        if (d.Datos.Clase == ClaseDocumento.Ecc)
        {
            var tipo = TipoHistoria.ReconocerArchivo(d.RutaPdf ?? d.Rutas[0], d.RutaRelativa);
            historia = tipo.Sigla;
            avisoHistoria = tipo.Aviso(Path.GetFileName(d.RutaRelativa));
        }
        var relativas = entorno.Documentos.CopiarAlExpediente(d.Rutas, paciente, CarpetaDocumentos.Subcarpeta(d.Datos.Clase, mes),
            entorno.Nombres.Nombre(d.Datos.Clase, paciente, mes, d.Datos.Fecha, historia));
        string? pdf = relativas.FirstOrDefault(r => r.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
        string? docx = relativas.FirstOrDefault(r => r.EndsWith(".docx", StringComparison.OrdinalIgnoreCase));
        return entorno.RegistroDocumentos.Registrar(paciente.Id, d.Datos.Clase, mes, pdf, docx, huellas[0], AutorCambio.Importacion,
                                                    fechaDocumento: d.Datos.Fecha, nombreOriginal: d.RutaRelativa, subtipo: historia);
    }
}

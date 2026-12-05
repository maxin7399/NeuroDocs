using System.Security.Cryptography;

namespace NeuroDocs.Datos;

/// <summary>Resultado de mover la carpeta de documentos.</summary>
public sealed record ResultadoTraspaso(bool Exito, int Archivos, string? Error = null, string? Advertencia = null);

/// <summary>Cuántos de los archivos registrados hay en una carpeta (para reconocer la carpeta movida por fuera de la app).</summary>
public sealed record VerificacionRaiz(int Esperados, int Encontrados)
{
    /// <summary>Es la carpeta correcta si están todos, o casi todos (alguno pudo borrarse a mano).</summary>
    public bool Coincide => Esperados == 0 || Encontrados >= Math.Max(1, (int)Math.Ceiling(Esperados * 0.9));
}

/// <summary>
/// Expediente en disco: <c>&lt;raíz&gt;\&lt;documento&gt; &lt;Nombre&gt;\&lt;AAAA-MM&gt;\&lt;archivo&gt;</c>.
/// La base guarda las rutas relativas a la raíz, así que mover la raíz no toca la base.
/// </summary>
/// <param name="raizSoloLectura">
/// Modo de prueba: la carpeta real, de la que se leen los documentos que ya existen. Todo lo que se escribe va a
/// <paramref name="raiz"/> (temporal), así que la carpeta real nunca cambia.
/// </param>
public sealed class CarpetaDocumentos(string raiz, string? raizSoloLectura = null)
{
    /// <summary><c>Documentos\NeuroDocs\Pacientes</c>.</summary>
    public static string RaizPorDefecto { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NeuroDocs", "Pacientes");

    public string Raiz { get; } = Path.GetFullPath(raiz);

    public string? RaizSoloLectura { get; } = raizSoloLectura is null ? null : Path.GetFullPath(raizSoloLectura);

    public bool RaizExiste => Directory.Exists(Raiz);

    /// <summary>"Laura Marcela Pérez Ríos" → "LauraMarcelaPérezRíos" (la misma regla que el nombre de los archivos).</summary>
    public static string NombreCompacto(string nombre) => string.Concat(nombre.Where(char.IsLetterOrDigit));

    /// <summary>
    /// Carpeta del paciente, relativa a la raíz. Se busca por número de documento: si el nombre se corrige
    /// después, se sigue usando la carpeta que ya tenía y no se rompen las rutas guardadas.
    /// </summary>
    public string CarpetaPaciente(Paciente paciente)
    {
        foreach (string r in new[] { Raiz, RaizSoloLectura })
        {
            if (r is null || !Directory.Exists(r)) continue;
            var existente = Directory.EnumerateDirectories(r, paciente.Documento + " *").FirstOrDefault();
            if (existente is not null) return Path.GetFileName(existente);
        }
        return $"{paciente.Documento} {NombreCompacto(paciente.Nombre)}";
    }

    /// <summary>Carpeta del paciente para los documentos que no son de un mes: historia clínica, CUPS, consentimiento e informes de pruebas.</summary>
    public const string CarpetaGenerales = "0DocumentosGenerales";

    /// <summary>Documentos del paciente, no de un mes (su nombre no lleva mes): van a <see cref="CarpetaGenerales"/>.</summary>
    public static bool EsGeneral(ClaseDocumento clase) =>
        clase is ClaseDocumento.Ecc or ClaseDocumento.Cups or ClaseDocumento.Consentimiento or ClaseDocumento.Examen;

    /// <summary>Subcarpeta dentro de la del paciente: «0DocumentosGenerales» o la del mes («2026-11»).</summary>
    public static string Subcarpeta(ClaseDocumento clase, string mes) => EsGeneral(clase) ? CarpetaGenerales : mes;

    /// <summary>"1234567890 LauraMarcelaPérezRíos\2026-11\archivo.pdf"</summary>
    public string RutaRelativa(Paciente paciente, string mes, string nombreArchivo) =>
        Path.Combine(CarpetaPaciente(paciente), mes, nombreArchivo);

    /// <summary>Dónde leer un documento: la raíz, o la carpeta real si estamos en modo de prueba y solo está allí.</summary>
    public string Absoluta(string rutaRelativa)
    {
        string propia = Path.Combine(Raiz, rutaRelativa);
        if (RaizSoloLectura is null || File.Exists(propia)) return propia;
        string real = Path.Combine(RaizSoloLectura, rutaRelativa);
        return File.Exists(real) ? real : propia;
    }

    public bool Existe(string? rutaRelativa) => rutaRelativa is not null && File.Exists(Absoluta(rutaRelativa));

    /// <summary>Ruta donde escribir: siempre dentro de <see cref="Raiz"/>, nunca en la carpeta de solo lectura.</summary>
    private string Escritura(string rutaRelativa) => Path.Combine(Raiz, rutaRelativa);

    /// <summary>Ruta absoluta donde escribir un documento generado (crea las carpetas). Si ya existe, se reemplaza: un solo archivo por documento.</summary>
    public string PrepararDestino(string rutaRelativa)
    {
        string absoluta = Escritura(rutaRelativa);
        Directory.CreateDirectory(Path.GetDirectoryName(absoluta)!);
        return absoluta;
    }

    /// <summary>
    /// Copia un PDF de origen (ECC, CUPS, orden) al expediente. Si ya hay un archivo con ese nombre y otro
    /// contenido, se agrega " (2)", " (3)"…; nunca se pisa un documento distinto. Devuelve la ruta relativa.
    /// </summary>
    public string CopiarAlExpediente(string rutaOriginal, Paciente paciente, string mes) =>
        CopiarAlExpediente([rutaOriginal], paciente, mes, Path.GetFileNameWithoutExtension(rutaOriginal))[0];

    /// <summary>
    /// Copia uno o varios archivos del mismo documento (el PDF y su Word) con el nombre <paramref name="nombreBase"/>
    /// y la extensión de cada uno. Todos llevan el mismo " (n)" si hace falta para no pisar otro documento.
    /// El original no se toca. Devuelve las rutas relativas, en el mismo orden.
    /// </summary>
    public IReadOnlyList<string> CopiarAlExpediente(IReadOnlyList<string> rutasOriginales, Paciente paciente, string mes, string nombreBase)
    {
        string carpeta = Path.Combine(CarpetaPaciente(paciente), mes);
        Directory.CreateDirectory(Escritura(carpeta));
        var huellas = rutasOriginales.Select(Sha256).ToList();

        for (int n = 1; ; n++)
        {
            var relativas = rutasOriginales
                .Select(r => Path.Combine(carpeta, (n == 1 ? nombreBase : $"{nombreBase} ({n})") + Path.GetExtension(r).ToLowerInvariant()))
                .ToList();
            // Sirve si cada destino está libre o ya tiene este mismo archivo (copiado antes).
            if (!relativas.Select((r, i) => !File.Exists(Escritura(r)) || Sha256(Escritura(r)) == huellas[i]).All(libre => libre))
                continue;

            for (int i = 0; i < relativas.Count; i++)
                if (!File.Exists(Escritura(relativas[i]))) File.Copy(rutasOriginales[i], Escritura(relativas[i]));
            return relativas;
        }
    }

    /// <summary>
    /// Pasa documentos ya guardados a otra carpeta de mes y otro nombre (la orden de cobro que se usa en otro mes).
    /// Copia y luego borra el original, salvo que esté en la carpeta real de solo lectura (modo de prueba).
    /// Devuelve las rutas relativas nuevas, en el mismo orden.
    /// </summary>
    public IReadOnlyList<string> Renombrar(IReadOnlyList<string> relativas, Paciente paciente, string mes, string nombreBase)
    {
        var absolutas = relativas.Select(Absoluta).ToList();
        var nuevas = CopiarAlExpediente(absolutas, paciente, mes, nombreBase);
        for (int i = 0; i < relativas.Count; i++)
        {
            string propia = Escritura(relativas[i]);
            if (!string.Equals(relativas[i], nuevas[i], StringComparison.OrdinalIgnoreCase) && File.Exists(propia))
            {
                File.Delete(propia);
                BorrarSiVacia(Path.GetDirectoryName(propia)!);
            }
        }
        return nuevas;
    }

    /// <summary>La carpeta de un mes que quedó vacía al mover sus archivos se borra (nunca la raíz ni la del paciente).</summary>
    private void BorrarSiVacia(string carpeta)
    {
        try
        {
            string? padre = Path.GetDirectoryName(carpeta);
            bool dentroDePaciente = padre is not null && Path.GetDirectoryName(padre) is { } raiz &&
                                    string.Equals(Path.GetFullPath(raiz), Raiz, StringComparison.OrdinalIgnoreCase);
            if (dentroDePaciente && Directory.Exists(carpeta) && !Directory.EnumerateFileSystemEntries(carpeta).Any())
                Directory.Delete(carpeta);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* se queda vacía */ }
    }

    /// <summary>
    /// Comprueba que se puede escribir en la raíz: crea una carpeta y un archivo de prueba y los borra.
    /// Devuelve null si se puede, o el motivo en palabras para el usuario.
    /// </summary>
    public string? ProbarEscritura()
    {
        string prueba = Path.Combine(Raiz, $".prueba-escritura-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(prueba);
            File.WriteAllText(Path.Combine(prueba, "prueba.txt"), "NeuroDocs");
            Directory.Delete(prueba, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MotivoSinEscritura(Raiz);
        }
    }

    /// <summary>
    /// Windows no deja escribir en la carpeta. Lo más común es el «Acceso controlado a carpetas» de Seguridad de Windows,
    /// que protege Documentos (también si está en OneDrive) y responde con errores engañosos como «Could not find file».
    /// </summary>
    public static string MotivoSinEscritura(string carpeta) =>
        $"Windows no deja que NeuroDocs guarde archivos en «{carpeta}». Casi siempre es la protección contra ransomware " +
        "de Windows, que cuida la carpeta Documentos. Para arreglarlo: Seguridad de Windows → Protección contra virus y amenazas → " +
        "Protección contra ransomware → «Permitir una aplicación a través del acceso controlado a carpetas» → agrega NeuroDocs.exe. " +
        "Otra opción: en Configuración, «Mover a otra carpeta» los documentos de los pacientes a una carpeta fuera de Documentos.";

    /// <summary>El mensaje de un error al escribir en el expediente: si la carpeta no admite escritura, la explicación; si no, el error tal cual.</summary>
    public string ExplicarError(Exception ex) => ProbarEscritura() ?? ex.Message;

    public static string Sha256(string ruta)
    {
        using var flujo = File.OpenRead(ruta);
        return Convert.ToHexString(SHA256.HashData(flujo)).ToLowerInvariant();
    }

    /// <summary>Cuántas de las rutas relativas esperadas hay en una carpeta candidata a raíz.</summary>
    public static VerificacionRaiz Verificar(string raizCandidata, IReadOnlyCollection<string> rutasRelativas) =>
        new(rutasRelativas.Count, rutasRelativas.Count(r => File.Exists(Path.Combine(raizCandidata, r))));

    /// <summary>
    /// Mueve todo el expediente a <paramref name="nuevaRaiz"/>: copia, verifica cada archivo (tamaño y SHA-256),
    /// llama a <paramref name="aplicarNuevaRaiz"/> para guardar el ajuste y solo entonces borra la carpeta vieja.
    /// Si algo falla antes de aplicar, borra lo copiado y no cambia nada.
    /// </summary>
    public ResultadoTraspaso Mover(string nuevaRaiz, Action<string> aplicarNuevaRaiz,
                                   IProgress<(int Hechos, int Total)>? progreso = null, CancellationToken ct = default)
    {
        string destino = Path.GetFullPath(nuevaRaiz);
        string origen = Raiz;

        if (RaizSoloLectura is not null)
            return new ResultadoTraspaso(false, 0, "En modo de prueba no se puede mover la carpeta de documentos.");

        if (MismaRuta(origen, destino))
            return new ResultadoTraspaso(false, 0, "La carpeta nueva es la misma que la actual.");
        if (Contiene(origen, destino) || Contiene(destino, origen))
            return new ResultadoTraspaso(false, 0, "La carpeta nueva no puede estar dentro de la actual, ni al revés.");
        if (Directory.Exists(destino) && Directory.EnumerateFileSystemEntries(destino).Any())
            return new ResultadoTraspaso(false, 0, "La carpeta nueva no está vacía. Elige una carpeta vacía o una que no exista.");

        var archivos = Directory.Exists(origen)
            ? Directory.EnumerateFiles(origen, "*", SearchOption.AllDirectories).ToList()
            : [];
        bool destinoCreado = !Directory.Exists(destino);

        try
        {
            Directory.CreateDirectory(destino);
            for (int i = 0; i < archivos.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string relativa = Path.GetRelativePath(origen, archivos[i]);
                string copia = Path.Combine(destino, relativa);
                Directory.CreateDirectory(Path.GetDirectoryName(copia)!);
                File.Copy(archivos[i], copia);

                if (new FileInfo(copia).Length != new FileInfo(archivos[i]).Length || Sha256(copia) != Sha256(archivos[i]))
                    throw new IOException($"La copia de «{relativa}» no coincide con el original.");
                progreso?.Report((i + 1, archivos.Count));
            }

            aplicarNuevaRaiz(destino);
        }
        catch (Exception ex) // cualquier fallo antes de aplicar el ajuste deja todo como estaba
        {
            Limpiar(destino, destinoCreado);
            return new ResultadoTraspaso(false, 0, ex is OperationCanceledException
                ? "Traspaso cancelado: no se cambió nada."
                : $"No se pudo mover la carpeta: {ex.Message} No se cambió nada.");
        }

        // La nueva ya está en uso y verificada: si la vieja no se puede borrar del todo, solo se avisa.
        try
        {
            if (Directory.Exists(origen)) Directory.Delete(origen, recursive: true);
            return new ResultadoTraspaso(true, archivos.Count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ResultadoTraspaso(true, archivos.Count,
                Advertencia: $"Los documentos ya están en la carpeta nueva, pero no se pudo borrar la anterior ({origen}): {ex.Message}");
        }
    }

    private static void Limpiar(string destino, bool destinoCreado)
    {
        try
        {
            if (!Directory.Exists(destino)) return;
            if (destinoCreado) Directory.Delete(destino, recursive: true);
            else foreach (var entrada in Directory.EnumerateFileSystemEntries(destino))
                    if (Directory.Exists(entrada)) Directory.Delete(entrada, true); else File.Delete(entrada);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* lo copiado queda, el original sigue intacto */ }
    }

    private static string ConBarra(string ruta) =>
        Path.TrimEndingDirectorySeparator(ruta) + Path.DirectorySeparatorChar;

    private static bool MismaRuta(string a, string b) =>
        string.Equals(ConBarra(a), ConBarra(b), StringComparison.OrdinalIgnoreCase);

    private static bool Contiene(string padre, string hijo) =>
        ConBarra(hijo).StartsWith(ConBarra(padre), StringComparison.OrdinalIgnoreCase);
}

using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace NeuroDocs.Datos;

public enum FrecuenciaCopia { Nunca, Diaria, Semanal }

/// <summary>Ajustes de copia: carpeta de destino (p. ej. una de Google Drive), frecuencia y cuántas conservar.</summary>
public sealed record AjustesCopias(string? Carpeta, FrecuenciaCopia Frecuencia, int Conservar = 8, bool IncluirDocumentos = false);

public sealed record CopiaDisponible(string Ruta, DateOnly Fecha, long Bytes, string? RutaZip);

public sealed record ResultadoCopia(bool Exito, string? RutaBase = null, string? RutaZip = null, int Borradas = 0, string? Error = null);

public sealed record ResultadoRestauracion(bool Exito, string? CopiaPrevia = null, string? Error = null);

/// <summary>
/// Copias de la base (<c>NeuroDocs-AAAA-MM-DD.db</c>, con la API de copia en caliente de SQLite) y, si se pide,
/// de la carpeta de documentos (<c>NeuroDocs-AAAA-MM-DD-documentos.zip</c>). Restaurar valida la copia y guarda antes la base actual.
/// </summary>
public sealed class CopiasSeguridad(BaseDatos baseDatos, CarpetaDocumentos? documentos)
{
    private static readonly Regex NombreCopia = new(@"^NeuroDocs-(\d{4}-\d{2}-\d{2})\.db$", RegexOptions.Compiled);

    /// <summary>Si toca hacer copia al abrir la app según la frecuencia y la última copia de la carpeta.</summary>
    public static bool TocaCopia(AjustesCopias ajustes, DateTime ahora)
    {
        if (ajustes.Frecuencia == FrecuenciaCopia.Nunca || string.IsNullOrWhiteSpace(ajustes.Carpeta)) return false;
        var ultima = Listar(ajustes.Carpeta).FirstOrDefault();
        if (ultima is null) return true;

        var hoy = DateOnly.FromDateTime(ahora);
        return ajustes.Frecuencia == FrecuenciaCopia.Diaria
            ? ultima.Fecha < hoy
            : hoy.DayNumber - ultima.Fecha.DayNumber >= 7;
    }

    /// <summary>Copias de la carpeta, de la más reciente a la más antigua.</summary>
    public static IReadOnlyList<CopiaDisponible> Listar(string carpeta)
    {
        if (!Directory.Exists(carpeta)) return [];
        return Directory.EnumerateFiles(carpeta, "NeuroDocs-*.db")
            .Select(ruta => (ruta, m: NombreCopia.Match(Path.GetFileName(ruta))))
            .Where(x => x.m.Success)
            .Select(x =>
            {
                string zip = Path.ChangeExtension(x.ruta, null) + "-documentos.zip";
                return new CopiaDisponible(x.ruta,
                    DateOnly.ParseExact(x.m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    new FileInfo(x.ruta).Length, File.Exists(zip) ? zip : null);
            })
            .OrderByDescending(c => c.Fecha)
            .ToList();
    }

    /// <summary>Hace la copia de hoy (si ya había una de hoy, la reemplaza) y borra las que sobran.</summary>
    public ResultadoCopia Hacer(AjustesCopias ajustes, DateTime ahora)
    {
        if (string.IsNullOrWhiteSpace(ajustes.Carpeta))
            return new ResultadoCopia(false, Error: "No hay una carpeta de copias configurada.");

        try
        {
            Directory.CreateDirectory(ajustes.Carpeta);
            string nombre = $"NeuroDocs-{ahora:yyyy-MM-dd}";
            string rutaBase = Path.Combine(ajustes.Carpeta, nombre + ".db");

            // Se escribe primero un temporal: si se corta a mitad, la copia anterior de hoy sigue sana.
            string temporal = rutaBase + ".tmp";
            using (var origen = baseDatos.Abrir())
            using (var destino = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = temporal, Pooling = false }.ToString()))
            {
                destino.Open();
                origen.BackupDatabase(destino);
            }
            File.Move(temporal, rutaBase, overwrite: true);

            string? rutaZip = null;
            if (ajustes.IncluirDocumentos && documentos is { RaizExiste: true })
            {
                rutaZip = Path.Combine(ajustes.Carpeta, nombre + "-documentos.zip");
                string zipTemporal = rutaZip + ".tmp";
                File.Delete(zipTemporal);
                ZipFile.CreateFromDirectory(documentos.Raiz, zipTemporal, CompressionLevel.Optimal, includeBaseDirectory: false);
                File.Move(zipTemporal, rutaZip, overwrite: true);
            }

            return new ResultadoCopia(true, rutaBase, rutaZip, Podar(ajustes.Carpeta, Math.Max(1, ajustes.Conservar)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return new ResultadoCopia(false, Error: $"No se pudo hacer la copia de seguridad: {ex.Message}");
        }
    }

    /// <summary>Deja solo las <paramref name="conservar"/> copias más recientes (con su .zip).</summary>
    private static int Podar(string carpeta, int conservar)
    {
        int borradas = 0;
        foreach (var vieja in Listar(carpeta).Skip(conservar))
        {
            File.Delete(vieja.Ruta);
            if (vieja.RutaZip is not null) File.Delete(vieja.RutaZip);
            borradas++;
        }
        return borradas;
    }

    /// <summary>
    /// Reemplaza la base por una copia: la valida (abre, es de NeuroDocs y no es de una versión más nueva),
    /// guarda la base actual en <c>copias-restauracion\</c> y copia el contenido encima. La app debe reiniciarse después.
    /// </summary>
    public ResultadoRestauracion Restaurar(string rutaCopia)
    {
        if (!File.Exists(rutaCopia))
            return new ResultadoRestauracion(false, Error: "No se encontró el archivo de la copia.");

        string? error = Validar(rutaCopia);
        if (error is not null) return new ResultadoRestauracion(false, Error: error);

        try
        {
            string carpeta = Path.Combine(Path.GetDirectoryName(baseDatos.Ruta)!, "copias-restauracion");
            Directory.CreateDirectory(carpeta);
            string previa = Path.Combine(carpeta, $"neurodocs-antes-de-restaurar-{DateTime.Now:yyyyMMdd-HHmmss}.db");

            using var actual = baseDatos.Abrir();
            using (var destinoPrevia = AbrirSinPool(previa, SqliteOpenMode.ReadWriteCreate))
                actual.BackupDatabase(destinoPrevia);

            // Copiar el contenido sobre la base abierta (en vez de reemplazar el archivo) funciona aunque haya otras conexiones.
            using (var copia = AbrirSinPool(rutaCopia, SqliteOpenMode.ReadOnly))
                copia.BackupDatabase(actual);

            baseDatos.Inicializar(); // una copia vieja se pone al día con las migraciones
            return new ResultadoRestauracion(true, previa);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            return new ResultadoRestauracion(false, Error: $"No se pudo restaurar la copia: {ex.Message}");
        }
    }

    /// <summary>Null si la copia sirve; si no, el motivo.</summary>
    public static string? Validar(string rutaCopia)
    {
        try
        {
            using var c = AbrirSinPool(rutaCopia, SqliteOpenMode.ReadOnly);
            if (c.ExecuteScalar<string>("PRAGMA quick_check;") != "ok")
                return "La copia está dañada.";
            var tablas = c.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table';").ToHashSet();
            if (!tablas.Contains("version_esquema") || !tablas.Contains("pacientes"))
                return "El archivo no es una copia de NeuroDocs.";
            int version = BaseDatos.VersionActual(c);
            if (version > Migracion.Incrustadas.Count)
                return "La copia es de una versión más nueva de NeuroDocs. Actualiza la aplicación antes de restaurarla.";
            return null;
        }
        catch (SqliteException)
        {
            return "El archivo no es una base de datos válida.";
        }
    }

    private static SqliteConnection AbrirSinPool(string ruta, SqliteOpenMode modo)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = ruta, Mode = modo, Pooling = false }.ToString());
        c.Open();
        return c;
    }
}

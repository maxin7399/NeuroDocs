using Dapper;
using Microsoft.Data.Sqlite;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

/// <summary>Resultado de abrir la base: de qué versión a qué versión se migró y dónde quedó la copia previa.</summary>
public sealed record InicioBaseDatos(int VersionAnterior, int VersionActual, string? RutaCopiaPrevia)
{
    public bool Migro => VersionActual != VersionAnterior;
}

/// <summary>
/// Base SQLite local de NeuroDocs. Al inicializarla aplica las migraciones que falten, cada una en su
/// transacción, y antes de migrar una base con datos guarda una copia en <c>copias-migracion\</c>.
/// </summary>
public sealed class BaseDatos
{
    public const string NombreArchivo = "neurodocs.db";

    /// <summary><c>%AppData%\NeuroDocs\neurodocs.db</c>, junto a <c>configuracion.json</c>.</summary>
    public static string RutaPorDefecto { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeuroDocs", NombreArchivo);

    public string Ruta { get; }

    private readonly string _cadenaConexion;

    static BaseDatos()
    {
        // Columnas en snake_case (paciente_id) ↔ propiedades en PascalCase (PacienteId).
        DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public BaseDatos(string ruta)
    {
        Ruta = Path.GetFullPath(ruta);
        _cadenaConexion = new SqliteConnectionStringBuilder
        {
            DataSource = Ruta,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = 30, // segundos de espera si el MCP u otra ventana está escribiendo
        }.ToString();
    }

    /// <summary>Conexión ya abierta, con claves foráneas activadas. Quien la pide la cierra.</summary>
    public SqliteConnection Abrir()
    {
        var conexion = new SqliteConnection(_cadenaConexion);
        conexion.Open();
        return conexion;
    }

    /// <summary>Crea la base si no existe y aplica las migraciones pendientes.</summary>
    public InicioBaseDatos Inicializar() => Inicializar(Migracion.Incrustadas);

    internal InicioBaseDatos Inicializar(IReadOnlyList<Migracion> migraciones)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Ruta)!);

        using var conexion = Abrir();
        // WAL queda guardado en el archivo: permite leer mientras otro proceso (el MCP) escribe.
        conexion.Execute("PRAGMA journal_mode = WAL;");
        conexion.Execute("""
            CREATE TABLE IF NOT EXISTS version_esquema (
                version     INTEGER PRIMARY KEY,
                nombre      TEXT NOT NULL,
                aplicada_en TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%S', 'now', 'localtime'))
            );
            """);

        int versionAnterior = VersionActual(conexion);
        int ultima = migraciones.Count == 0 ? 0 : migraciones[^1].Version;

        if (versionAnterior > ultima)
            throw new InvalidOperationException(
                $"La base de datos es de una versión más nueva de NeuroDocs (esquema {versionAnterior}; " +
                $"esta versión conoce hasta el {ultima}). Actualiza la aplicación.");

        var pendientes = migraciones.Where(m => m.Version > versionAnterior).ToList();
        if (pendientes.Count == 0)
        {
            CargarCie10(conexion);
            return new InicioBaseDatos(versionAnterior, versionAnterior, null);
        }

        string? copia = versionAnterior > 0 ? CopiarAntesDeMigrar(conexion, versionAnterior) : null;

        foreach (var migracion in pendientes)
        {
            using var transaccion = conexion.BeginTransaction();
            try
            {
                conexion.Execute(migracion.Sql, transaction: transaccion);
                conexion.Execute("INSERT INTO version_esquema (version, nombre) VALUES (@Version, @Nombre);",
                                 new { migracion.Version, migracion.Nombre }, transaccion);
                transaccion.Commit();
            }
            catch (SqliteException ex)
            {
                transaccion.Rollback();
                throw new InvalidOperationException(
                    $"No se pudo actualizar la base de datos (migración {migracion.Version:000}_{migracion.Nombre}): {ex.Message}" +
                    (copia is null ? "" : $" La copia previa está en {copia}."), ex);
            }
        }

        CargarCie10(conexion);
        return new InicioBaseDatos(versionAnterior, VersionActual(conexion), copia);
    }

    /// <summary>
    /// Llena la tabla <c>cie10</c> con la tabla oficial incrustada. Se repite solo cuando cambia
    /// <see cref="Cie10.VersionTabla"/> (se guarda en <c>PRAGMA user_version</c>).
    /// </summary>
    private static void CargarCie10(SqliteConnection conexion)
    {
        if (conexion.ExecuteScalar<int>("PRAGMA user_version;") == Cie10.VersionTabla) return;

        using var transaccion = conexion.BeginTransaction();
        using var comando = conexion.CreateCommand();
        comando.Transaction = transaccion;
        comando.CommandText = "INSERT OR REPLACE INTO cie10 (codigo, descripcion) VALUES ($codigo, $descripcion);";
        var codigo = comando.Parameters.Add("$codigo", SqliteType.Text);
        var descripcion = comando.Parameters.Add("$descripcion", SqliteType.Text);
        foreach (var (c, d) in Cie10.Todos)
        {
            codigo.Value = c;
            descripcion.Value = d;
            comando.ExecuteNonQuery();
        }
        conexion.Execute($"PRAGMA user_version = {Cie10.VersionTabla};", transaction: transaccion);
        transaccion.Commit();
    }

    public static int VersionActual(SqliteConnection conexion) =>
        conexion.ExecuteScalar<int?>("SELECT MAX(version) FROM version_esquema;") ?? 0;

    /// <summary>
    /// Copia de la base antes de una importación grande (carpeta de documentos), junto a la base, en
    /// <c>copias-importacion</c>. Devuelve la ruta de la copia.
    /// </summary>
    public string CopiarAntesDeImportar()
    {
        using var conexion = Abrir();
        return Copiar(conexion, "copias-importacion", $"{Path.GetFileNameWithoutExtension(Ruta)}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
    }

    private string CopiarAntesDeMigrar(SqliteConnection origen, int version) =>
        Copiar(origen, "copias-migracion", $"{Path.GetFileNameWithoutExtension(Ruta)}-v{version:000}-{DateTime.Now:yyyyMMdd-HHmmss}.db");

    /// <summary>Copia consistente con la API de copia de SQLite (sirve aunque haya otras conexiones abiertas).</summary>
    private string Copiar(SqliteConnection origen, string subcarpeta, string nombre)
    {
        string carpeta = Path.Combine(Path.GetDirectoryName(Ruta)!, subcarpeta);
        Directory.CreateDirectory(carpeta);
        string destino = Path.Combine(carpeta, nombre);

        using (var copia = new SqliteConnection(new SqliteConnectionStringBuilder
               { DataSource = destino, Pooling = false }.ToString()))
        {
            copia.Open();
            origen.BackupDatabase(copia);
        }
        return destino;
    }
}

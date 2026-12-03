using Dapper;
using Microsoft.Data.Sqlite;
using NeuroDocs.Datos;

namespace NeuroDocs.Tests;

/// <summary>Carpeta temporal propia para cada test; se borra al terminar.</summary>
public sealed class CarpetaTemporal : IDisposable
{
    public string Ruta { get; } = Directory.CreateTempSubdirectory("NeuroDocsTest-").FullName;

    public string Archivo(string nombre) => Path.Combine(Ruta, nombre);

    public void Dispose()
    {
        // El pool de conexiones de SQLite deja el archivo abierto: hay que soltarlo antes de borrar.
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Ruta, recursive: true); } catch (IOException) { }
    }
}

public class BaseDatosTests : IDisposable
{
    private readonly CarpetaTemporal _carpeta = new();

    public void Dispose() => _carpeta.Dispose();

    private BaseDatos NuevaBase() => new(_carpeta.Archivo("neurodocs.db"));

    private static long CrearPaciente(SqliteConnection c, string documento = "1234567890") =>
        c.ExecuteScalar<long>("""
            INSERT INTO pacientes (tipo_documento, documento, nombre)
            VALUES ('CC', @documento, 'Laura Marcela Pérez Ríos')
            RETURNING id;
            """, new { documento });

    [Fact]
    public void Inicializar_CreaLaBaseConTodasLasTablas()
    {
        var bd = NuevaBase();

        var inicio = bd.Inicializar();

        Assert.Equal(0, inicio.VersionAnterior);
        Assert.Equal(Migracion.Incrustadas.Count, inicio.VersionActual);
        Assert.Null(inicio.RutaCopiaPrevia); // base nueva: no hay nada que copiar

        using var c = bd.Abrir();
        var tablas = c.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table';").ToHashSet();
        foreach (var tabla in new[] { "pacientes", "ciclos", "ordenes", "documentos", "cie10", "cambios", "version_esquema" })
            Assert.Contains(tabla, tablas);
    }

    [Fact]
    public void Inicializar_DosVeces_NoRepiteMigracionesNiCopia()
    {
        var bd = NuevaBase();
        bd.Inicializar();

        var segunda = bd.Inicializar();

        Assert.False(segunda.Migro);
        Assert.Null(segunda.RutaCopiaPrevia);
    }

    [Fact]
    public void Abrir_UsaWalYClavesForaneas()
    {
        var bd = NuevaBase();
        bd.Inicializar();

        using var c = bd.Abrir();
        Assert.Equal("wal", c.ExecuteScalar<string>("PRAGMA journal_mode;"));
        Assert.Equal(1, c.ExecuteScalar<int>("PRAGMA foreign_keys;"));
        Assert.Throws<SqliteException>(() =>
            c.Execute("INSERT INTO ordenes (paciente_id, tipo) VALUES (999, 'COBRO');"));
    }

    [Fact]
    public void Pacientes_NoSeRepiteElMismoDocumento()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        using var c = bd.Abrir();
        CrearPaciente(c);

        Assert.Throws<SqliteException>(() => CrearPaciente(c));
        // El mismo número con otro tipo de documento es otra persona.
        c.Execute("INSERT INTO pacientes (tipo_documento, documento, nombre) VALUES ('TI', '1234567890', 'Otro');");
    }

    [Fact]
    public void Ordenes_NumeroUnico_PeroVariasSinNumero()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        using var c = bd.Abrir();
        long id = CrearPaciente(c);

        const string insertar = "INSERT INTO ordenes (paciente_id, tipo, numero, mes) VALUES (@id, 'COBRO', @numero, '2026-12');";
        c.Execute(insertar, new { id, numero = "2696-000000001" });
        c.Execute(insertar, new { id, numero = (string?)null });
        c.Execute(insertar, new { id, numero = (string?)null });

        Assert.Throws<SqliteException>(() => c.Execute(insertar, new { id, numero = "2696-000000001" }));
    }

    [Fact]
    public void BaseDeLa152_SeActualizaConElSeguimiento()
    {
        // La 1.5.2 solo tenía la migración 001: al abrirla, la 1.6.0 agrega citas, meses, parámetros y abandono.
        var bd = NuevaBase();
        bd.Inicializar(Migracion.Incrustadas.Take(1).ToList());
        using (var c = bd.Abrir()) CrearPaciente(c);

        var inicio = bd.Inicializar();

        Assert.True(inicio.Migro);
        Assert.Equal(Migracion.Incrustadas.Count, inicio.VersionActual);
        using var c2 = bd.Abrir();
        Assert.Equal(1, c2.ExecuteScalar<int>("SELECT COUNT(*) FROM pacientes;"));
        Assert.Equal("13902", c2.ExecuteScalar<string>("SELECT valor FROM parametros WHERE clave = 'valor_sesion';"));
        Assert.Equal(0, c2.ExecuteScalar<int>("SELECT COUNT(*) FROM meses_paciente WHERE abandono = 1;"));
        Assert.Equal(0, new ServicioSeguimiento(bd).Calcular(new DateOnly(2026, 12, 1), DateTime.Now).Pacientes.Count);
    }

    [Fact]
    public void MigracionNueva_CopiaLaBaseAntesYConservaLosDatos()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        using (var c = bd.Abrir()) CrearPaciente(c);

        var migraciones = Migracion.Incrustadas
            .Append(new Migracion(Migracion.Incrustadas.Count + 1, "prueba", "ALTER TABLE pacientes ADD COLUMN apodo TEXT;"))
            .ToList();
        var inicio = bd.Inicializar(migraciones);

        Assert.True(inicio.Migro);
        Assert.NotNull(inicio.RutaCopiaPrevia);
        Assert.True(File.Exists(inicio.RutaCopiaPrevia));

        using (var copia = new SqliteConnection($"Data Source={inicio.RutaCopiaPrevia};Pooling=False"))
        {
            copia.Open();
            Assert.Equal(1, copia.ExecuteScalar<int>("SELECT COUNT(*) FROM pacientes;"));
            Assert.Equal(Migracion.Incrustadas.Count, BaseDatos.VersionActual(copia));
        }

        using var c2 = bd.Abrir();
        Assert.Equal(1, c2.ExecuteScalar<int>("SELECT COUNT(*) FROM pacientes;"));
        c2.Execute("UPDATE pacientes SET apodo = 'Lau';");
    }

    [Fact]
    public void MigracionConError_SeDeshaceYNoSubeLaVersion()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        int version = Migracion.Incrustadas.Count;

        var migraciones = Migracion.Incrustadas
            .Append(new Migracion(version + 1, "rota",
                "CREATE TABLE temporal (id INTEGER); ALTER TABLE no_existe ADD COLUMN x TEXT;"))
            .ToList();

        var ex = Assert.Throws<InvalidOperationException>(() => bd.Inicializar(migraciones));
        Assert.Contains("rota", ex.Message);

        using var c = bd.Abrir();
        Assert.Equal(version, BaseDatos.VersionActual(c));
        Assert.Equal(0, c.ExecuteScalar<int>("SELECT COUNT(*) FROM sqlite_master WHERE name = 'temporal';"));
    }

    [Fact]
    public void BaseDeUnaVersionMasNueva_NoSeToca()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        using (var c = bd.Abrir())
            c.Execute("INSERT INTO version_esquema (version, nombre) VALUES (999, 'futura');");

        var ex = Assert.Throws<InvalidOperationException>(() => bd.Inicializar());
        Assert.Contains("más nueva", ex.Message);
    }

    [Fact]
    public void RegistroCambios_GuardaAutorYValores()
    {
        var bd = NuevaBase();
        bd.Inicializar();
        using var c = bd.Abrir();
        long id = CrearPaciente(c);

        RegistroCambios.Registrar(c, null, AutorCambio.Importacion, "pacientes", id, null, null, "Laura Marcela Pérez Ríos");
        RegistroCambios.Registrar(c, null, AutorCambio.Usuario, "pacientes", id, "telefonos", null, "3000000000");

        var historial = RegistroCambios.Historial(c, "pacientes", id);

        Assert.Equal(2, historial.Count);
        Assert.Equal("IMPORTACION", historial[0].Autor);
        Assert.Null(historial[0].Campo);
        Assert.Equal("USUARIO", historial[1].Autor);
        Assert.Equal("telefonos", historial[1].Campo);
        Assert.Equal("3000000000", historial[1].ValorNuevo);
        Assert.Equal(id, historial[1].EntidadId);
    }

    [Fact]
    public void MigracionesIncrustadas_EmpiezanEnUnoYSonConsecutivas()
    {
        var versiones = Migracion.Incrustadas.Select(m => m.Version).ToList();

        Assert.NotEmpty(versiones);
        Assert.Equal(Enumerable.Range(1, versiones.Count), versiones);
        Assert.Equal("inicial", Migracion.Incrustadas[0].Nombre);
    }
}

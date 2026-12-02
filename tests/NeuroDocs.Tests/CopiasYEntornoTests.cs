using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.Sqlite;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class CopiasYEntornoTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private const string CorreoLaura = "PACIENTE LAURA MARCELA PÉREZ RÍOS,48A,CC 1234567890,TEL:3000000000";

    private Entorno EntornoReal()
    {
        var entorno = Entorno.Real(_tmp.Archivo("neurodocs.db"), _tmp.Archivo("Pacientes"));
        entorno.Pacientes.RegistrarDesdeCorreo(CorreoLaura, AutorCambio.Usuario);
        return entorno;
    }

    // ───────────── Copias ─────────────

    [Fact]
    public void Copia_GuardaLaBaseYElZipYConservaSoloLasUltimas()
    {
        var entorno = EntornoReal();
        File.WriteAllText(entorno.Documentos.PrepararDestino(Path.Combine("x", "2026-11", "plan.pdf")), "plan");
        var copias = new CopiasSeguridad(entorno.BaseDatos, entorno.Documentos);
        var ajustes = new AjustesCopias(_tmp.Archivo("Drive"), FrecuenciaCopia.Diaria, Conservar: 2, IncluirDocumentos: true);

        for (int dia = 1; dia <= 4; dia++)
            Assert.True(copias.Hacer(ajustes, new DateTime(2026, 12, dia, 8, 0, 0)).Exito);

        var lista = CopiasSeguridad.Listar(ajustes.Carpeta!);
        Assert.Equal([new DateOnly(2026, 12, 4), new DateOnly(2026, 12, 3)], lista.Select(c => c.Fecha));
        Assert.All(lista, c => Assert.NotNull(c.RutaZip));
        Assert.Equal(4, Directory.GetFiles(ajustes.Carpeta!).Length); // 2 bases + 2 zips, sin temporales
        Assert.Null(CopiasSeguridad.Validar(lista[0].Ruta));
    }

    [Theory]
    [InlineData(FrecuenciaCopia.Diaria, 1, true)]
    [InlineData(FrecuenciaCopia.Diaria, 0, false)]
    [InlineData(FrecuenciaCopia.Semanal, 6, false)]
    [InlineData(FrecuenciaCopia.Semanal, 7, true)]
    [InlineData(FrecuenciaCopia.Nunca, 30, false)]
    public void TocaCopia_SegunLaFrecuencia(FrecuenciaCopia frecuencia, int diasDesdeLaUltima, bool toca)
    {
        var entorno = EntornoReal();
        var ajustes = new AjustesCopias(_tmp.Archivo("Drive"), frecuencia);
        new CopiasSeguridad(entorno.BaseDatos, null).Hacer(ajustes with { Frecuencia = FrecuenciaCopia.Diaria }, new DateTime(2026, 12, 1));

        Assert.Equal(toca, CopiasSeguridad.TocaCopia(ajustes, new DateTime(2026, 12, 1).AddDays(diasDesdeLaUltima)));
    }

    [Fact]
    public void TocaCopia_SinCopiasPrevias() =>
        Assert.True(CopiasSeguridad.TocaCopia(new AjustesCopias(_tmp.Archivo("Vacia"), FrecuenciaCopia.Semanal), DateTime.Now));

    [Fact]
    public void Restaurar_VuelveAlEstadoDeLaCopiaYGuardaLaActual()
    {
        var entorno = EntornoReal();
        var copias = new CopiasSeguridad(entorno.BaseDatos, null);
        var copia = copias.Hacer(new AjustesCopias(_tmp.Archivo("Drive"), FrecuenciaCopia.Diaria), DateTime.Now);
        entorno.Pacientes.RegistrarDesdeCorreo("PACIENTE JOSE DE LA HOZ,73A,CC 22333444,TEL:3001112233", AutorCambio.Usuario);
        Assert.Equal(2, entorno.Pacientes.Todos().Count);

        var r = copias.Restaurar(copia.RutaBase!);

        Assert.True(r.Exito, r.Error);
        Assert.Equal("Laura Marcela Pérez Ríos", Assert.Single(entorno.Pacientes.Todos()).Nombre);
        Assert.True(File.Exists(r.CopiaPrevia));
        using var previa = new SqliteConnection($"Data Source={r.CopiaPrevia};Pooling=False;Mode=ReadOnly");
        previa.Open();
        Assert.Equal(2, previa.ExecuteScalar<int>("SELECT COUNT(*) FROM pacientes;"));
    }

    [Fact]
    public void Restaurar_ArchivoQueNoEsCopia_NoTocaNada()
    {
        var entorno = EntornoReal();
        string falso = _tmp.Archivo("falso.db");
        File.WriteAllText(falso, "esto no es una base de datos");
        string otraBase = _tmp.Archivo("otra.db");
        using (var c = new SqliteConnection($"Data Source={otraBase};Pooling=False")) { c.Open(); c.Execute("CREATE TABLE x (id INTEGER);"); }

        var copias = new CopiasSeguridad(entorno.BaseDatos, null);

        Assert.Contains("no es una base", copias.Restaurar(falso).Error);
        Assert.Contains("no es una copia de NeuroDocs", copias.Restaurar(otraBase).Error);
        Assert.Single(entorno.Pacientes.Todos());
    }

    [Fact]
    public void Copia_SinCarpeta_DaError() =>
        Assert.False(new CopiasSeguridad(EntornoReal().BaseDatos, null).Hacer(new AjustesCopias(null, FrecuenciaCopia.Diaria), DateTime.Now).Exito);

    // ───────────── Modo de prueba ─────────────

    private static string Huella(string carpeta)
    {
        SqliteConnection.ClearAllPools(); // cierra las conexiones para que el WAL quede volcado igual en ambas lecturas
        var partes = Directory.GetFiles(carpeta, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(f => Path.GetRelativePath(carpeta, f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        return string.Join("\n", partes);
    }

    [Fact]
    public void PruebaConCopia_LaBaseYLaCarpetaRealesNoCambianNiUnByte()
    {
        string carpetaReal = _tmp.Archivo("real");
        var real = Entorno.Real(Path.Combine(carpetaReal, "neurodocs.db"), Path.Combine(carpetaReal, "Pacientes"));
        var laura = real.Pacientes.RegistrarDesdeCorreo(CorreoLaura, AutorCambio.Usuario).Paciente!;
        string planReal = real.Documentos.RutaRelativa(laura, "2026-11", "plan.pdf");
        File.WriteAllText(real.Documentos.PrepararDestino(planReal), "plan real");
        string antes = Huella(carpetaReal);

        string temporal;
        using (var prueba = Entorno.PruebaConCopia(real.BaseDatos, real.Documentos.Raiz))
        {
            temporal = prueba.CarpetaTemporal!;
            Assert.True(prueba.EsPrueba);
            var copiaLaura = Assert.Single(prueba.Pacientes.Todos());      // trae los pacientes reales
            Assert.True(prueba.Documentos.Existe(planReal));                // y lee sus documentos

            // Toquetear todo: editar, crear, registrar órdenes, generar y copiar documentos.
            prueba.Pacientes.TryEditar(copiaLaura.Id, ColumnasPaciente.Edad, "99 años", AutorCambio.Usuario, out _);
            prueba.Pacientes.RegistrarDesdeCorreo("PACIENTE JOSE DE LA HOZ,73A,CC 22333444,TEL:3001112233", AutorCambio.Usuario);
            File.WriteAllText(prueba.Documentos.PrepararDestino(planReal), "plan de prueba");
            prueba.Documentos.CopiarAlExpediente(ArchivoSuelto("ECC.pdf"), copiaLaura, "2026-12");
            Assert.False(prueba.Documentos.Mover(_tmp.Archivo("otra"), _ => { }).Exito);
            Assert.Equal("Prueba-plan.pdf", prueba.NombreCopia("plan.pdf"));
        }

        Assert.Equal(antes, Huella(carpetaReal));
        Assert.False(Directory.Exists(temporal)); // lo temporal se borra al salir
        Assert.Equal("48 años", real.Pacientes.Todos().Single()[ColumnasPaciente.Edad]);
    }

    [Fact]
    public void PruebaFicticia_TraePacientesInventadosYSeBorraAlSalir()
    {
        string temporal;
        using (var prueba = Entorno.PruebaFicticia())
        {
            temporal = prueba.CarpetaTemporal!;
            var pacientes = prueba.Pacientes.Todos();
            Assert.Equal(3, pacientes.Count);
            Assert.Contains(pacientes, p => p.Nombre == "Sofía Martínez Gómez" && p.TipoDocumento == "TI");
            var laura = prueba.Pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
            Assert.Equal("2026-12", Assert.Single(prueba.Ordenes.DePaciente(laura.Id)).Mes);
        }
        Assert.False(Directory.Exists(temporal));
    }

    [Fact]
    public void EntornoReal_PermiteCambiosYNoRenombraCopias()
    {
        var real = EntornoReal();
        Assert.True(real.PermiteCambiosPermanentes);
        Assert.Equal("plan.pdf", real.NombreCopia("plan.pdf"));
        real.Dispose(); // no borra nada en el real
        Assert.True(File.Exists(real.BaseDatos.Ruta));
    }

    private string ArchivoSuelto(string nombre)
    {
        string ruta = _tmp.Archivo(nombre);
        File.WriteAllText(ruta, "contenido " + nombre);
        return ruta;
    }
}

using NeuroDocs.Datos;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Tests;

public class CarpetaDocumentosTests : IDisposable
{
    private readonly CarpetaTemporal _tmp = new();
    private readonly RegistroPacientes _pacientes;
    private readonly RegistroDocumentos _documentos;
    private readonly RegistroOrdenes _ordenes;

    public CarpetaDocumentosTests()
    {
        var bd = new BaseDatos(_tmp.Archivo("neurodocs.db"));
        bd.Inicializar();
        _pacientes = new RegistroPacientes(bd);
        _documentos = new RegistroDocumentos(bd);
        _ordenes = new RegistroOrdenes(bd);
    }

    public void Dispose() => _tmp.Dispose();

    private Paciente Laura() => _pacientes.RegistrarDesdeCorreo(
        "PACIENTE LAURA MARCELA PÉREZ RÍOS,48A,CC 1234567890,TEL:3000000000", AutorCambio.Usuario).Paciente!;

    private string Archivo(string nombre, string contenido)
    {
        string ruta = _tmp.Archivo(Path.Combine("descargas", nombre));
        Directory.CreateDirectory(Path.GetDirectoryName(ruta)!);
        File.WriteAllText(ruta, contenido);
        return ruta;
    }

    [Fact]
    public void RutaDelPaciente_DocumentoNombreYMes()
    {
        var carpeta = new CarpetaDocumentos(_tmp.Archivo("Pacientes"));

        string relativa = carpeta.RutaRelativa(Laura(), "2026-11", "LauraMarcelaPérezRíosPlanRehaNoviembre2026.pdf");

        Assert.Equal(Path.Combine("1234567890 LauraMarcelaPérezRíos", "2026-11", "LauraMarcelaPérezRíosPlanRehaNoviembre2026.pdf"), relativa);
    }

    [Fact]
    public void SiCambiaElNombre_SigueUsandoLaCarpetaQueYaTenia()
    {
        var carpeta = new CarpetaDocumentos(_tmp.Archivo("Pacientes"));
        var laura = Laura();
        carpeta.PrepararDestino(carpeta.RutaRelativa(laura, "2026-11", "plan.pdf"));

        Assert.True(_pacientes.TryEditar(laura.Id, ColumnasPaciente.Nombre, "Laura Pérez", AutorCambio.Usuario, out _));

        Assert.Equal("1234567890 LauraMarcelaPérezRíos", carpeta.CarpetaPaciente(_pacientes.Obtener(laura.Id)!));
    }

    [Fact]
    public void CopiarAlExpediente_UnaSolaVezYSinPisarOtroArchivo()
    {
        var carpeta = new CarpetaDocumentos(_tmp.Archivo("Pacientes"));
        var laura = Laura();
        string ecc = Archivo("ECC.pdf", "historia clínica");

        string primera = carpeta.CopiarAlExpediente(ecc, laura, "2026-11");
        string otraVez = carpeta.CopiarAlExpediente(ecc, laura, "2026-11");
        string distinto = carpeta.CopiarAlExpediente(Archivo(Path.Combine("otra", "ECC.pdf"), "otra historia"), laura, "2026-11");

        Assert.Equal(primera, otraVez);
        Assert.EndsWith("ECC (2).pdf", distinto);
        Assert.True(carpeta.Existe(primera));
        Assert.Equal("historia clínica", File.ReadAllText(carpeta.Absoluta(primera)));
    }

    [Fact]
    public void Documentos_RegenerarElMismoArchivoNoDuplicaElRegistro()
    {
        var laura = Laura();
        string ruta = Path.Combine("1234567890 LauraMarcelaPérezRíos", "2026-11", "plan.pdf");

        long a = _documentos.Registrar(laura.Id, ClaseDocumento.Plan, "2026-11", ruta, null, "aaa", AutorCambio.Usuario,
                                       """{"conservados":["x"]}""", OrigenTexto.Gemini);
        long b = _documentos.Registrar(laura.Id, ClaseDocumento.Plan, "2026-11", ruta, null, "bbb", AutorCambio.Usuario,
                                       """{"conservados":["y"]}""", OrigenTexto.Manual);

        Assert.Equal(a, b);
        var doc = Assert.Single(_documentos.DePaciente(laura.Id));
        Assert.Equal("PLAN", doc.Tipo);
        Assert.Equal("MANUAL", doc.OrigenTexto);
        Assert.Contains("y", doc.Contenido);
        Assert.Equal([ruta], _documentos.TodasLasRutas());
    }

    [Fact]
    public void Orden_QuedaEnlazadaASuPdf()
    {
        var laura = Laura();
        long doc = _documentos.Registrar(laura.Id, ClaseDocumento.OrdenCobro, "2026-12", "orden.pdf", null, "ccc", AutorCambio.Usuario);
        var orden = new DatosOrden(TipoOrden.OrdenCobro, "1234567890", null, null, "F067", null,
                                   NumeroOrden: "2696-000000001", FechaOrden: new DateOnly(2026, 11, 23));

        _ordenes.Registrar(laura.Id, orden, null, AutorCambio.Usuario, doc);

        Assert.Equal(doc, Assert.Single(_ordenes.DePaciente(laura.Id)).DocumentoId);
    }

    // ───────────── Traspaso ─────────────

    private CarpetaDocumentos ConDocumentos()
    {
        var carpeta = new CarpetaDocumentos(_tmp.Archivo("Pacientes"));
        var laura = Laura();
        File.WriteAllText(carpeta.PrepararDestino(carpeta.RutaRelativa(laura, "2026-11", "plan.pdf")), "plan");
        File.WriteAllText(carpeta.PrepararDestino(carpeta.RutaRelativa(laura, "2026-12", "evm.pdf")), "evolución");
        return carpeta;
    }

    [Fact]
    public void Mover_CopiaVerificaAplicaYBorraLaVieja()
    {
        var carpeta = ConDocumentos();
        string nueva = _tmp.Archivo(Path.Combine("Drive", "Pacientes"));
        string? aplicada = null;
        var avances = new List<(int, int)>();

        var r = carpeta.Mover(nueva, n => aplicada = n, new SyncProgress(avances));

        Assert.True(r.Exito, r.Error);
        Assert.Equal(2, r.Archivos);
        Assert.Equal(Path.GetFullPath(nueva), aplicada);
        Assert.False(Directory.Exists(carpeta.Raiz));
        Assert.Equal("evolución", File.ReadAllText(Path.Combine(nueva, "1234567890 LauraMarcelaPérezRíos", "2026-12", "evm.pdf")));
        Assert.Equal((2, 2), avances[^1]);
    }

    [Fact]
    public void Mover_SiFallaAlAplicar_NoCambiaNada()
    {
        var carpeta = ConDocumentos();
        string nueva = _tmp.Archivo("Nueva");

        var r = carpeta.Mover(nueva, _ => throw new IOException("disco lleno"));

        Assert.False(r.Exito);
        Assert.Contains("No se cambió nada", r.Error);
        Assert.False(Directory.Exists(nueva));
        Assert.Equal(2, Directory.GetFiles(carpeta.Raiz, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Mover_ACarpetaConArchivosOAdentroDeLaActual_NoSigue()
    {
        var carpeta = ConDocumentos();
        string ocupada = _tmp.Archivo("Ocupada");
        Directory.CreateDirectory(ocupada);
        File.WriteAllText(Path.Combine(ocupada, "algo.txt"), "x");
        bool aplicado = false;

        Assert.Contains("no está vacía", carpeta.Mover(ocupada, _ => aplicado = true).Error);
        Assert.Contains("dentro", carpeta.Mover(Path.Combine(carpeta.Raiz, "sub"), _ => aplicado = true).Error);
        Assert.Contains("misma", carpeta.Mover(carpeta.Raiz + Path.DirectorySeparatorChar, _ => aplicado = true).Error);
        Assert.False(aplicado);
    }

    [Fact]
    public void Mover_Cancelado_NoCambiaNada()
    {
        var carpeta = ConDocumentos();
        using var cancelado = new CancellationTokenSource();
        cancelado.Cancel();

        var r = carpeta.Mover(_tmp.Archivo("Nueva"), _ => { }, ct: cancelado.Token);

        Assert.False(r.Exito);
        Assert.Contains("cancelado", r.Error);
        Assert.True(Directory.Exists(carpeta.Raiz));
    }

    [Fact]
    public void CarpetaMovidaPorFuera_SeReconoceConLasRutasGuardadas()
    {
        var carpeta = ConDocumentos();
        var rutas = Directory.GetFiles(carpeta.Raiz, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(carpeta.Raiz, f)).ToList();
        string movida = _tmp.Archivo("MovidaAMano");
        Directory.Move(carpeta.Raiz, movida);

        Assert.False(carpeta.Existe(rutas[0]));
        Assert.True(CarpetaDocumentos.Verificar(movida, rutas).Coincide);
        Assert.False(CarpetaDocumentos.Verificar(_tmp.Ruta, rutas).Coincide);
    }

    /// <summary>Progress&lt;T&gt; informa en otro hilo; para el test hace falta que sea inmediato.</summary>
    private sealed class SyncProgress(List<(int, int)> destino) : IProgress<(int Hechos, int Total)>
    {
        public void Report((int Hechos, int Total) valor) => destino.Add(valor);
    }
}

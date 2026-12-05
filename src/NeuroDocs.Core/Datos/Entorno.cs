using Microsoft.Data.Sqlite;
using NeuroDocs.Models;
using NeuroDocs.Services;

namespace NeuroDocs.Datos;

public enum ModoEntorno { Real, Prueba }

/// <summary>
/// Dónde trabaja la app: la base y la carpeta de documentos. En modo de prueba son otras, temporales,
/// y se borran al salir. Los servicios reciben el entorno y no saben en cuál están, así que no hay
/// un «si es prueba, no guardes» repartido por el código.
/// </summary>
public sealed class Entorno : IDisposable
{
    private const string PrefijoTemporal = "NeuroDocs-Prueba-";

    public ModoEntorno Modo { get; }
    public BaseDatos BaseDatos { get; }
    public CarpetaDocumentos Documentos { get; }
    /// <summary>Carpeta temporal del modo de prueba (null en el real).</summary>
    public string? CarpetaTemporal { get; }

    public RegistroPacientes Pacientes { get; }
    public RegistroOrdenes Ordenes { get; }
    public RegistroDocumentos RegistroDocumentos { get; }
    public RegistroCitas Citas { get; }
    public RegistroMeses Meses { get; }
    public RegistroCiclos Ciclos { get; }
    public ListadosMes Listados { get; }
    public Parametros Parametros { get; }
    public ServicioSeguimiento Seguimiento { get; }
    public UsoOrdenes UsoOrdenes { get; }
    /// <summary>Estándares de nombre de los archivos del expediente.</summary>
    public EstandaresNombre Nombres { get; }

    public bool EsPrueba => Modo == ModoEntorno.Prueba;

    /// <summary>En prueba no se hacen copias de seguridad ni se mueve la carpeta, ni se guardan cambios de Configuración.</summary>
    public bool PermiteCambiosPermanentes => !EsPrueba;

    private Entorno(ModoEntorno modo, BaseDatos baseDatos, CarpetaDocumentos documentos, string? carpetaTemporal)
    {
        Modo = modo;
        BaseDatos = baseDatos;
        Documentos = documentos;
        CarpetaTemporal = carpetaTemporal;
        Pacientes = new RegistroPacientes(baseDatos);
        Ordenes = new RegistroOrdenes(baseDatos);
        RegistroDocumentos = new RegistroDocumentos(baseDatos);
        Citas = new RegistroCitas(baseDatos);
        Meses = new RegistroMeses(baseDatos);
        Ciclos = new RegistroCiclos(baseDatos);
        Listados = new ListadosMes(baseDatos);
        Parametros = new Parametros(baseDatos);
        Seguimiento = new ServicioSeguimiento(baseDatos);
        UsoOrdenes = new UsoOrdenes(baseDatos, documentos);
        Nombres = new EstandaresNombre(baseDatos);
        // Un solo formato para los nombres en la base (los de antes venían en mayúsculas o como los escribió cada fuente).
        Pacientes.UnificarFormatoNombres();
        // Los consentimientos informados importados antes como informe de pruebas (una sola vez).
        RegistroDocumentos.CorregirConsentimientos(documentos, Pacientes);
        // Los archivos guardados antes de los estándares de nombre pasan a ellos (una sola vez).
        Nombres.AplicarUnaVez(documentos);
        // Las historias guardadas cuyo título dice otro tipo (AD4 guardadas como ECC) se corrigen (una sola vez).
        Nombres.RevisarTiposHistoriaUnaVez(documentos);
        Nombres.MoverAGeneralesUnaVez(documentos);
    }

    /// <summary>El de todos los días: la base de %AppData% y la carpeta de documentos configurada.</summary>
    public static Entorno Real(string rutaBase, string raizDocumentos)
    {
        var bd = new BaseDatos(rutaBase);
        bd.Inicializar();
        return new Entorno(ModoEntorno.Real, bd, new CarpetaDocumentos(raizDocumentos), null);
    }

    /// <summary>
    /// Modo de prueba con una copia temporal de la base real: se prueba con los pacientes de verdad,
    /// los documentos existentes se leen de la carpeta real y lo nuevo se escribe en la temporal.
    /// </summary>
    public static Entorno PruebaConCopia(BaseDatos real, string raizDocumentosReal)
    {
        string carpeta = CrearTemporal();
        var bd = new BaseDatos(Path.Combine(carpeta, BaseDatos.NombreArchivo));
        using (var origen = real.Abrir())
        using (var destino = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = bd.Ruta, Pooling = false }.ToString()))
        {
            destino.Open();
            origen.BackupDatabase(destino);
        }
        bd.Inicializar();
        return new Entorno(ModoEntorno.Prueba, bd,
            new CarpetaDocumentos(Path.Combine(carpeta, "Pacientes"), raizDocumentosReal), carpeta);
    }

    /// <summary>Modo de prueba con pacientes inventados, para mostrar la app sin exponer datos reales.</summary>
    public static Entorno PruebaFicticia()
    {
        string carpeta = CrearTemporal();
        var bd = new BaseDatos(Path.Combine(carpeta, BaseDatos.NombreArchivo));
        bd.Inicializar();
        var entorno = new Entorno(ModoEntorno.Prueba, bd, new CarpetaDocumentos(Path.Combine(carpeta, "Pacientes")), carpeta);
        CargarPacientesFicticios(entorno);
        return entorno;
    }

    /// <summary>"Prueba-LauraPlanRehaNoviembre2026.pdf" en modo de prueba; el nombre tal cual en el real.</summary>
    public string NombreCopia(string nombreArchivo) => EsPrueba ? "Prueba-" + nombreArchivo : nombreArchivo;

    /// <summary>Borra lo temporal del modo de prueba. En el real no hace nada.</summary>
    public void Dispose()
    {
        if (CarpetaTemporal is null) return;
        SqliteConnection.ClearAllPools(); // suelta el archivo de la base temporal
        try { Directory.Delete(CarpetaTemporal, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* se limpia la próxima vez */ }
    }

    /// <summary>Borra carpetas de prueba que quedaron de una sesión que se cerró mal (llamar al arrancar).</summary>
    public static int LimpiarRestos()
    {
        int borradas = 0;
        foreach (string dir in Directory.EnumerateDirectories(Path.GetTempPath(), PrefijoTemporal + "*"))
        {
            try { Directory.Delete(dir, recursive: true); borradas++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* en uso: otra ventana en prueba */ }
        }
        return borradas;
    }

    private static string CrearTemporal() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), PrefijoTemporal + Guid.NewGuid().ToString("N")[..8])).FullName;

    private static void CargarPacientesFicticios(Entorno entorno)
    {
        string[] correos =
        [
            """
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: LUNES 2 DE NOVIEMBRE 2026
            HORA: 9:00 AM A 10:00 AM
            PACIENTE LAURA MARCELA PÉREZ RÍOS,48A,CC 1234567890,TEL:3000000000
            """,
            """
            MODALIDAD: PRESENCIAL
            FECHA PRIMERA CITA: MIERCOLES 4 DE NOVIEMBRE 2026
            HORA: 2:00 PM A 3:00 PM
            PACIENTE JOSÉ DE LA HOZ CASTRO,73A,CC 22333444,TEL:3001112233
            """,
            """
            MODALIDAD: VIRTUAL
            FECHA PRIMERA CITA: VIERNES 6 DE NOVIEMBRE 2026
            HORA: 4:00 PM A 5:00 PM
            PACIENTE SOFÍA MARTÍNEZ GÓMEZ,12A,TI 1098765432,TEL:3104445566
            """,
        ];

        foreach (string correo in correos)
        {
            var paciente = entorno.Pacientes.RegistrarDesdeCorreo(correo, AutorCambio.Importacion).Paciente!;
            entorno.Pacientes.TryEditar(paciente.Id, ColumnasPaciente.Diagnostico, "Trastorno cognoscitivo leve", AutorCambio.Importacion, out _);
            entorno.Pacientes.TryEditar(paciente.Id, ColumnasPaciente.Cie10, "F067", AutorCambio.Importacion, out _);
            entorno.Pacientes.TryEditar(paciente.Id, ColumnasPaciente.TipoCopago, "EXENTO", AutorCambio.Importacion, out _);
        }

        var laura = entorno.Pacientes.ObtenerPorDocumento(new DocumentoIdentidad("CC", "1234567890"))!;
        entorno.Ordenes.Registrar(laura.Id, new DatosOrden(
            TipoOrden.OrdenCobro, laura.Documento, 10, 3, "F067", Cie10.Descripcion("F067"),
            CantidadAutorizada: 10, NumeroOrden: "2696-000000001", FechaOrden: new DateOnly(2026, 11, 23),
            TipoCopago: "EXENTO", TipoDocumento: "CC"), null, AutorCambio.Importacion);
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NeuroDocs.Services;

/// <summary>
/// Configuración del usuario en %AppData%\NeuroDocs\configuracion.json.
/// La clave de API se guarda cifrada con DPAPI: solo esta cuenta de Windows puede descifrarla.
/// </summary>
public sealed class AjustesUsuario
{
    private static readonly string Carpeta = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeuroDocs");
    private static readonly string Ruta = Path.Combine(Carpeta, "configuracion.json");

    // Capa adicional: separa estos datos de los de otras aplicaciones que también usen DPAPI.
    private static readonly byte[] Entropia = Encoding.UTF8.GetBytes("NeuroDocs.Gemini.v1");

    public const int MinutosBloqueoPorDefecto = 15;

    public string? Modelo { get; set; }
    public string? ApiKeyCifrada { get; set; }

    /// <summary>Huella y sal de la contraseña de acceso (ver <see cref="ContrasenaAcceso"/>).</summary>
    public string? ContrasenaHuella { get; set; }
    public string? ContrasenaSal { get; set; }

    /// <summary>Minutos sin uso antes de bloquear la app; 0 = nunca. Sin valor = 15.</summary>
    public int? MinutosBloqueo { get; set; }

    /// <summary>Seguimiento: el dinero (total a cobrar, valor de las sesiones, copagos) se muestra como «$ •••».</summary>
    public bool OcultarDinero { get; set; }

    /// <summary>Tema de colores (<see cref="NeuroDocs.Temas.Tema"/>): Lavanda, Pizarra, Salvia o Grafito. Sin valor = Lavanda.</summary>
    public string? Tema { get; set; }

    [JsonIgnore]
    public bool TieneApiKey => !string.IsNullOrEmpty(ApiKeyCifrada);

    [JsonIgnore]
    public bool TieneContrasena => !string.IsNullOrEmpty(ContrasenaHuella) && !string.IsNullOrEmpty(ContrasenaSal);

    [JsonIgnore]
    public int MinutosBloqueoEfectivos => MinutosBloqueo ?? MinutosBloqueoPorDefecto;

    /// <summary>Carpeta raíz de los expedientes. Sin valor = Documentos\NeuroDocs\Pacientes.</summary>
    public string? CarpetaPacientes { get; set; }

    [JsonIgnore]
    public string RaizDocumentos => string.IsNullOrWhiteSpace(CarpetaPacientes)
        ? NeuroDocs.Datos.CarpetaDocumentos.RaizPorDefecto
        : CarpetaPacientes;

    /// <summary>Copias de seguridad: carpeta (p. ej. una de Google Drive), frecuencia, cuántas conservar y si se incluyen los documentos.</summary>
    public string? CopiasCarpeta { get; set; }
    public NeuroDocs.Datos.FrecuenciaCopia CopiasFrecuencia { get; set; } = NeuroDocs.Datos.FrecuenciaCopia.Semanal;
    public int CopiasConservar { get; set; } = 8;
    public bool CopiasIncluirDocumentos { get; set; }

    [JsonIgnore]
    public NeuroDocs.Datos.AjustesCopias Copias =>
        new(CopiasCarpeta, CopiasFrecuencia, CopiasConservar, CopiasIncluirDocumentos);

    public void EstablecerContrasena(string contrasena) =>
        (ContrasenaHuella, ContrasenaSal) = ContrasenaAcceso.Crear(contrasena);

    public bool VerificarContrasena(string contrasena) =>
        TieneContrasena && ContrasenaAcceso.Verificar(contrasena, ContrasenaHuella!, ContrasenaSal!);

    public static AjustesUsuario Cargar()
    {
        if (!File.Exists(Ruta)) return new AjustesUsuario();

        try
        {
            return JsonSerializer.Deserialize<AjustesUsuario>(File.ReadAllText(Ruta)) ?? new AjustesUsuario();
        }
        catch (JsonException)
        {
            return new AjustesUsuario(); // archivo dañado: se empieza de cero
        }
    }

    /// <summary>Configuración de Gemini con lo guardado en Configuración y, como respaldo, las variables de entorno.</summary>
    public static ConfiguracionGemini CargarGemini()
    {
        var ajustes = Cargar();
        return ConfiguracionGemini.Crear(ajustes.ObtenerApiKey(), ajustes.Modelo);
    }

    public void Guardar()
    {
        Directory.CreateDirectory(Carpeta);
        File.WriteAllText(Ruta, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public string? ObtenerApiKey()
    {
        if (ApiKeyCifrada is null) return null;

        try
        {
            byte[] datos = ProtectedData.Unprotect(
                Convert.FromBase64String(ApiKeyCifrada), Entropia, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(datos);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null; // cifrada por otro usuario o equipo: hay que volver a ingresarla
        }
    }

    public void EstablecerApiKey(string apiKey)
    {
        byte[] cifrado = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(apiKey), Entropia, DataProtectionScope.CurrentUser);
        ApiKeyCifrada = Convert.ToBase64String(cifrado);
    }
}
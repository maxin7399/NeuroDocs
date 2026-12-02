using System.Diagnostics;
using System.IO;
using System.Windows;
using NeuroDocs.Vistas;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs;

public partial class ConfiguracionWindow : Window
{
    private readonly AjustesUsuario _ajustes = AjustesUsuario.Cargar();
    private readonly Entorno _entorno;      // el que está en uso (puede ser el de prueba)
    private readonly Entorno _entornoReal;  // copias, restauración y traspaso siempre son del real
    private string? _carpetaCopias;

    public ConfiguracionWindow(Entorno entorno, Entorno entornoReal)
    {
        InitializeComponent();
        _entorno = entorno;
        _entornoReal = entornoReal;
        MaxHeight = SystemParameters.WorkArea.Height - 24; // en 768 px de alto, se desplaza en vez de cortarse
        VersionText.Text = $"NeuroDocs {InfoAplicacion.VersionCompleta}";

        ModeloCombo.ItemsSource = ConfiguracionGemini.ModelosSugeridos;
        ModeloCombo.Text = _ajustes.Modelo ?? ConfiguracionGemini.ModeloPorDefecto;

        // La clave nunca se muestra: solo se indica si ya hay una guardada.
        EstadoClaveText.Text = _ajustes.TieneApiKey
            ? "Hay una clave guardada. Deja el campo vacío para conservarla."
            : "No hay ninguna clave guardada.";

        var opciones = new List<(int Minutos, string Texto)> { (0, "Nunca"), (5, "5 minutos"), (10, "10 minutos"),
            (15, "15 minutos"), (30, "30 minutos"), (60, "1 hora") };
        int actuales = _ajustes.MinutosBloqueoEfectivos;
        if (opciones.All(o => o.Minutos != actuales)) opciones.Add((actuales, $"{actuales} minutos")); // valor editado a mano
        MinutosBloqueoCombo.ItemsSource = opciones.OrderBy(o => o.Minutos == 0 ? int.MaxValue : o.Minutos)
                                                  .Select(o => new { o.Minutos, o.Texto }).ToList();
        MinutosBloqueoCombo.SelectedValue = actuales;

        InicializarDocumentosYCopias();
    }

    // ───────────── Documentos y copias de seguridad ─────────────

    private void InicializarDocumentosYCopias()
    {
        CarpetaPacientesText.Text = _entornoReal.Documentos.Raiz;

        _carpetaCopias = _ajustes.CopiasCarpeta;
        CarpetaCopiasText.Text = _carpetaCopias ?? "Ninguna elegida (no se hacen copias)";
        FrecuenciaCombo.ItemsSource = new[]
        {
            new { Valor = FrecuenciaCopia.Diaria, Texto = "Cada día" },
            new { Valor = FrecuenciaCopia.Semanal, Texto = "Cada semana" },
            new { Valor = FrecuenciaCopia.Nunca, Texto = "Solo a mano" },
        };
        FrecuenciaCombo.SelectedValue = _ajustes.CopiasFrecuencia;
        var conservar = new[] { 3, 5, 8, 12, 20, 30 }.Append(_ajustes.CopiasConservar).Distinct().Order()
            .Select(n => new { Valor = n, Texto = $"Las últimas {n}" }).ToList();
        ConservarCombo.ItemsSource = conservar;
        ConservarCombo.SelectedValue = _ajustes.CopiasConservar;
        IncluirDocumentosCheck.IsChecked = _ajustes.CopiasIncluirDocumentos;
        MostrarUltimaCopia();

        if (_entorno.EsPrueba)
        {
            // En prueba no se cambia nada permanente: ni carpeta, ni copias, ni ajustes.
            CambiarCarpetaButton.IsEnabled = false;
            CopiaAhoraButton.IsEnabled = false;
            RestaurarButton.IsEnabled = false;
            GuardarButton.IsEnabled = false;
            PruebaNotaText.Visibility = Visibility.Visible;
        }
    }

    private AjustesCopias CopiasElegidas => new(_carpetaCopias,
        FrecuenciaCombo.SelectedValue is FrecuenciaCopia f ? f : FrecuenciaCopia.Semanal,
        ConservarCombo.SelectedValue is int n ? n : 8,
        IncluirDocumentosCheck.IsChecked == true);

    private void MostrarUltimaCopia()
    {
        var ultima = _carpetaCopias is null ? null : CopiasSeguridad.Listar(_carpetaCopias).FirstOrDefault();
        CopiasEstadoText.Text = ultima is null ? "Todavía no hay copias en esa carpeta."
            : $"Última copia: {FormatoFecha.Larga(ultima.Fecha)}{(ultima.RutaZip is null ? "" : " (con documentos)")}.";
    }

    private void ElegirCarpetaCopiasButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFolderDialog { Title = "Carpeta para las copias de seguridad" };
        if (dialogo.ShowDialog() != true) return;
        _carpetaCopias = dialogo.FolderName;
        CarpetaCopiasText.Text = _carpetaCopias;
        MostrarUltimaCopia();
    }

    private async void CopiaAhoraButton_Click(object sender, RoutedEventArgs e)
    {
        if (_carpetaCopias is null)
        {
            CopiasEstadoText.Text = "Elige primero la carpeta de las copias.";
            return;
        }
        CopiaAhoraButton.IsEnabled = false;
        CopiasEstadoText.Text = "Haciendo la copia…";
        var copias = new CopiasSeguridad(_entornoReal.BaseDatos, _entornoReal.Documentos);
        var ajustes = CopiasElegidas;
        var resultado = await Task.Run(() => copias.Hacer(ajustes, DateTime.Now));
        CopiaAhoraButton.IsEnabled = true;
        if (resultado.Exito) MostrarUltimaCopia();
        else CopiasEstadoText.Text = resultado.Error;
    }

    private void RestaurarButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Elegir la copia a restaurar",
            Filter = "Copia de NeuroDocs (NeuroDocs-*.db)|NeuroDocs-*.db|Base de datos (*.db)|*.db",
            InitialDirectory = _carpetaCopias,
        };
        if (dialogo.ShowDialog() != true) return;

        if (CopiasSeguridad.Validar(dialogo.FileName) is { } error)
        {
            Dialogo.Mostrar(error, "Restaurar", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Dialogo.Mostrar(
                $"Los pacientes, órdenes y documentos registrados volverán a como estaban en «{Path.GetFileName(dialogo.FileName)}». " +
                "Antes se guarda una copia de la base actual. Los archivos de la carpeta de documentos no se tocan.\n\n" +
                "NeuroDocs se reiniciará. ¿Continuar?",
                "Restaurar una copia", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var resultado = new CopiasSeguridad(_entornoReal.BaseDatos, null).Restaurar(dialogo.FileName);
        if (!resultado.Exito)
        {
            Dialogo.Mostrar(resultado.Error ?? "No se pudo restaurar la copia.", "Restaurar", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Dialogo.Mostrar($"Copia restaurada. La base anterior quedó guardada en:\n{resultado.CopiaPrevia}\n\nNeuroDocs se reiniciará.",
                        "Restaurar", MessageBoxButton.OK, MessageBoxImage.Information);
        if (Environment.ProcessPath is { } exe) Process.Start(exe);
        Application.Current.Shutdown();
    }

    private async void CambiarCarpetaButton_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFolderDialog { Title = "Nueva carpeta para los documentos de los pacientes (vacía)" };
        if (dialogo.ShowDialog() != true) return;

        var carpeta = _entornoReal.Documentos;
        int archivos = carpeta.RaizExiste ? Directory.GetFiles(carpeta.Raiz, "*", SearchOption.AllDirectories).Length : 0;
        if (Dialogo.Mostrar(
                $"Se moverán {archivos} archivo(s) a:\n{dialogo.FolderName}\n\nCada archivo se comprueba después de copiarlo; " +
                "la carpeta anterior se borra solo si todo salió bien. ¿Continuar?",
                "Mover documentos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        CambiarCarpetaButton.IsEnabled = false;
        TraspasoProgress.Visibility = Visibility.Visible;
        TraspasoProgress.Value = 0;
        TraspasoText.Text = "Moviendo…";
        var progreso = new Progress<(int Hechos, int Total)>(p =>
        {
            TraspasoProgress.Maximum = Math.Max(1, p.Total);
            TraspasoProgress.Value = p.Hechos;
            TraspasoText.Text = $"Moviendo… {p.Hechos} de {p.Total}";
        });

        string destino = dialogo.FolderName;
        var resultado = await Task.Run(() => carpeta.Mover(destino, nueva =>
        {
            // Se guarda de inmediato: los archivos ya están en la carpeta nueva, se pulse o no "Guardar".
            var ajustes = AjustesUsuario.Cargar();
            ajustes.CarpetaPacientes = nueva;
            ajustes.Guardar();
        }, progreso));

        TraspasoProgress.Visibility = Visibility.Collapsed;
        CambiarCarpetaButton.IsEnabled = true;
        if (resultado.Exito)
        {
            CarpetaPacientesText.Text = Path.GetFullPath(destino);
            TraspasoText.Text = $"Listo: {resultado.Archivos} archivo(s) movidos." + (resultado.Advertencia is { } a ? " " + a : "");
        }
        else
        {
            TraspasoText.Text = resultado.Error;
        }
    }

    /// <summary>Valida el cambio de contraseña; null si no se pidió cambiarla o si es válido.</summary>
    private string? ErrorCambioContrasena()
    {
        string nueva = ContrasenaNuevaBox.Password;
        if (nueva.Length == 0 && ContrasenaConfirmarBox.Password.Length == 0) return null;

        if (_ajustes.TieneContrasena && !_ajustes.VerificarContrasena(ContrasenaActualBox.Password))
            return "La contraseña actual no es correcta.";
        if (nueva.Length < ContrasenaAcceso.LongitudMinima)
            return $"La nueva contraseña debe tener al menos {ContrasenaAcceso.LongitudMinima} caracteres.";
        if (nueva != ContrasenaConfirmarBox.Password)
            return "Las contraseñas nuevas no coinciden.";
        return null;
    }

    private string ModeloIngresado => ModeloCombo.Text.Trim();

    private string? ClaveParaUsar =>
        string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? _ajustes.ObtenerApiKey() : ApiKeyBox.Password.Trim();

    private async void ProbarButton_Click(object sender, RoutedEventArgs e)
    {
        if (ClaveParaUsar is not { } clave)
        {
            ResultadoPruebaText.Text = "Ingresa una clave para probar la conexión.";
            return;
        }
        if (ModeloIngresado.Length == 0)
        {
            ResultadoPruebaText.Text = "Escribe o selecciona un modelo.";
            return;
        }

        ProbarButton.IsEnabled = false;
        ResultadoPruebaText.Text = "Probando conexión…";
        try
        {
            await ClienteGemini.VerificarAsync(clave, ModeloIngresado);
            ResultadoPruebaText.Text = "✔ Conexión correcta: la clave y el modelo funcionan.";
        }
        catch (Exception ex)
        {
            ResultadoPruebaText.Text = $"✖ {ex.Message}";
        }
        finally
        {
            ProbarButton.IsEnabled = true;
        }
    }

    private void GuardarButton_Click(object sender, RoutedEventArgs e)
    {
        if (ModeloIngresado.Length == 0)
        {
            Dialogo.Mostrar("Escribe o selecciona un modelo.", "Configuración",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (ErrorCambioContrasena() is { } error)
        {
            ContrasenaErrorText.Text = error;
            ContrasenaErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (!string.IsNullOrWhiteSpace(ApiKeyBox.Password))
        {
            _ajustes.EstablecerApiKey(ApiKeyBox.Password.Trim());
        }
        _ajustes.Modelo = ModeloIngresado;
        if (MinutosBloqueoCombo.SelectedValue is int minutos) _ajustes.MinutosBloqueo = minutos;

        var copias = CopiasElegidas;
        _ajustes.CopiasCarpeta = copias.Carpeta;
        _ajustes.CopiasFrecuencia = copias.Frecuencia;
        _ajustes.CopiasConservar = copias.Conservar;
        _ajustes.CopiasIncluirDocumentos = copias.IncluirDocumentos;
        _ajustes.CarpetaPacientes = AjustesUsuario.Cargar().CarpetaPacientes; // la pudo cambiar el traspaso
        if (ContrasenaNuevaBox.Password.Length > 0) _ajustes.EstablecerContrasena(ContrasenaNuevaBox.Password);

        try
        {
            _ajustes.Guardar();
            DialogResult = true; // cierra la ventana
        }
        catch (IOException ex)
        {
            Dialogo.Mostrar($"No se pudo guardar la configuración:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
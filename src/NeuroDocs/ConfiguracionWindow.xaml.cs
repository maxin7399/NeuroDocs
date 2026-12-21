using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NeuroDocs.Vistas;
using Microsoft.Data.Sqlite;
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

    /// <summary>Se guardó un tema distinto del que está en uso: se verá al reiniciar.</summary>
    public bool TemaCambiado { get; private set; }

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

        TemaCombo.ItemsSource = Temas.Tema.Opciones;
        TemaCombo.SelectedValue = Temas.Tema.Normalizar(_ajustes.Tema);

        InicializarDocumentosYCopias();
        InicializarParametros();
        MostrarEstandares();
    }

    // ───────────── Nombres de los archivos ─────────────

    private void MostrarEstandares()
    {
        int personalizados = PlantillaNombre.Tipos.Count(t => !_entorno.Nombres.EsPredeterminada(t));
        string ejemplo = PlantillaNombre.Aplicar(_entorno.Nombres.Plantilla(TipoArchivo.OrdenCobro), PlantillaNombre.Ejemplo);
        EstandaresText.Text = (personalizados == 0 ? "Los predeterminados" : $"{personalizados} personalizado(s)") +
                              $". Por ejemplo, la orden de cobro: «{ejemplo}.pdf».";
    }

    /// <summary>Cambiar un estándar renombra los archivos guardados: se pide la contraseña siempre.</summary>
    private void PersonalizarNombres_Click(object sender, RoutedEventArgs e)
    {
        if (!Vistas.ConfirmacionContrasena.Pedir("Personalizar los nombres de los archivos",
                "Vas a cambiar cómo se llaman los archivos que guarda la app. Al guardar un estándar nuevo, los archivos ya " +
                "guardados de ese tipo se renombran.", "Continuar", peligro: false, out _))
            return;
        var ventana = new Vistas.EstandaresNombreWindow(_entorno);
        if (IsVisible) ventana.Owner = this;
        else ventana.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ventana.ShowDialog();
        if (!IsVisible) return;
        MostrarEstandares();
    }

    // ───────────── Seguimiento y cobro (tabla parametros de la base en uso) ─────────────

    private static readonly CultureInfo Invariante = CultureInfo.InvariantCulture;
    private static readonly CultureInfo Colombia = new("es-CO");

    private void InicializarParametros()
    {
        var p = _entorno.Parametros;
        ValorSesionBox.Text = Pesos(p.ObtenerNumero(Parametros.ValorSesion, 13902));
        SesionesDefectoBox.Text = p.ObtenerNumero(Parametros.SesionesPorDefecto, 10).ToString(Invariante);
        Copago115Box.Text = Pesos(p.ObtenerNumero(Parametros.Copago("11.5"), 0));
        Copago173Box.Text = Pesos(p.ObtenerNumero(Parametros.Copago("17.3"), 0));
        Copago23Box.Text = Pesos(p.ObtenerNumero(Parametros.Copago("23"), 0));
        SeverosBox.Text = AfectacionSevera.Escribir(p.GruposSeveros()).Replace("\n", Environment.NewLine);
        _parametrosIniciales = FirmaParametros();
    }

    private static string Pesos(decimal valor) => valor.ToString("#,0", Colombia);

    /// <summary>«13.902», «$ 13902», «13,902» → 13902. Nulo si no es un número entero positivo.</summary>
    private static decimal? LeerPesos(string texto)
    {
        string digitos = new(texto.Where(char.IsDigit).ToArray());
        return digitos.Length is > 0 and <= 9 && decimal.Parse(digitos, Invariante) is > 0 and var v ? v : null;
    }

    private void SeverosPorDefecto_Click(object sender, RoutedEventArgs e) =>
        SeverosBox.Text = AfectacionSevera.Escribir(AfectacionSevera.PorDefecto).Replace("\n", Environment.NewLine);

    /// <summary>Valida y guarda los parámetros; devuelve el error a mostrar o nulo si todo quedó guardado.</summary>
    private string _parametrosIniciales = "";

    /// <summary>Lo que hay escrito en «Seguimiento y cobro», para saber si se cambió algo.</summary>
    private string FirmaParametros() => string.Join("|", ValorSesionBox.Text.Trim(), SesionesDefectoBox.Text.Trim(),
        Copago115Box.Text.Trim(), Copago173Box.Text.Trim(), Copago23Box.Text.Trim(), SeverosBox.Text.Replace("\r", "").Trim());

    private string? GuardarParametros()
    {
        var valores = new (string Clave, TextBox Caja, string Nombre)[]
        {
            (Parametros.ValorSesion, ValorSesionBox, "el valor de la sesión"),
            (Parametros.Copago("11.5"), Copago115Box, "el copago del 11.5 %"),
            (Parametros.Copago("17.3"), Copago173Box, "el copago del 17.3 %"),
            (Parametros.Copago("23"), Copago23Box, "el copago del 23 %"),
        };
        var leidos = new List<(string Clave, string? Valor)>();
        foreach (var (clave, caja, nombre) in valores)
        {
            if (LeerPesos(caja.Text) is not { } v) return $"Revisa {nombre}: escribe un valor en pesos, sin decimales.";
            leidos.Add((clave, v.ToString(Invariante)));
        }
        if (!int.TryParse(SesionesDefectoBox.Text.Trim(), out int sesiones) || sesiones is < 1 or > 31)
            return "Revisa las sesiones por defecto: un número entre 1 y 31.";
        leidos.Add((Parametros.SesionesPorDefecto, sesiones.ToString(Invariante)));

        var grupos = AfectacionSevera.Leer(SeverosBox.Text.Replace("\r", ""));
        bool porDefecto = AfectacionSevera.Escribir(grupos) == AfectacionSevera.Escribir(AfectacionSevera.PorDefecto);
        leidos.Add((Parametros.AfectacionSevera, porDefecto ? null : AfectacionSevera.Escribir(grupos)));

        // Cambiar el cobro (valor de la sesión, copagos, sesiones, grupos severos) pide la contraseña.
        if (FirmaParametros() != _parametrosIniciales &&
            !Vistas.ConfirmacionContrasena.Pedir("Cambiar el seguimiento y cobro",
                "Vas a cambiar los valores con los que se calcula el cobro del mes.", "Guardar", peligro: false, out _))
            return "Los cambios de seguimiento y cobro necesitan la contraseña: no se guardó nada.";

        foreach (var (clave, valor) in leidos) _entorno.Parametros.Guardar(clave, valor, AutorCambio.Usuario);
        return null;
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
            VaciarBaseButton.IsEnabled = false;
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

    /// <summary>
    /// Deja la base vacía para volver a importar desde cero (sin copia aparte: es para cuando todavía no hay trabajo
    /// real). La carpeta de documentos va a la Papelera, para que la importación nueva no choque con los archivos
    /// viejos. Se conservan los parámetros del cobro y de los nombres, y todo lo de configuracion.json.
    /// </summary>
    private void VaciarBaseButton_Click(object sender, RoutedEventArgs e)
    {
        var vaciado = new VaciadoBase(_entornoReal.BaseDatos);
        var resumen = vaciado.Contar();
        string raiz = _entornoReal.Documentos.Raiz;
        bool hayCarpeta = Directory.Exists(raiz) && Directory.EnumerateFileSystemEntries(raiz).Any();
        if (resumen.Vacia && !hayCarpeta)
        {
            Dialogo.Mostrar("La base ya está vacía: no hay nada que borrar.", "Empezar con la base vacía",
                            MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string mensaje = "Se borra de la base: " + resumen.Texto() +
                         " También los meses (congelado, copago…), las altas, las importaciones del calendario y el historial de cambios." +
                         (hayCarpeta ? $"\n\nLa carpeta de documentos ({raiz}) se manda a la Papelera de reciclaje." : "") +
                         "\n\nSe conservan la contraseña, la clave de Gemini, el seguimiento y cobro y los nombres de archivo." +
                         " No se guarda copia de la base. NeuroDocs se reiniciará.";
        if (!Vistas.ConfirmacionContrasena.Pedir("Empezar con la base vacía", mensaje, "Vaciar la base", peligro: true, out _,
                "Esto no se puede deshacer desde la app.", Vistas.ConfirmacionContrasena.Nota.Peligro))
            return;

        if (hayCarpeta && Papelera.EnviarCarpeta(raiz) is { } error)
        {
            Dialogo.Mostrar(error + "\n\nNo se borró nada.", "Empezar con la base vacía", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            vaciado.Vaciar();
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            Dialogo.Mostrar("No se pudo vaciar la base: " + ex.Message, "Empezar con la base vacía", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        Dialogo.Mostrar("La base quedó vacía. NeuroDocs se reiniciará; después usa «Importar» en Pacientes.",
                        "Empezar con la base vacía", MessageBoxButton.OK, MessageBoxImage.Information);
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

        if (GuardarParametros() is { } errorParametros)
        {
            ParametrosErrorText.Text = errorParametros;
            ParametrosErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (!string.IsNullOrWhiteSpace(ApiKeyBox.Password))
        {
            _ajustes.EstablecerApiKey(ApiKeyBox.Password.Trim());
        }
        _ajustes.Modelo = ModeloIngresado;
        if (MinutosBloqueoCombo.SelectedValue is int minutos) _ajustes.MinutosBloqueo = minutos;
        if (TemaCombo.SelectedValue is string tema) _ajustes.Tema = tema;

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
            TemaCambiado = Temas.Tema.Normalizar(_ajustes.Tema) != Temas.Tema.Actual;
            DialogResult = true; // cierra la ventana
        }
        catch (IOException ex)
        {
            Dialogo.Mostrar($"No se pudo guardar la configuración:\n{ex.Message}", "Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
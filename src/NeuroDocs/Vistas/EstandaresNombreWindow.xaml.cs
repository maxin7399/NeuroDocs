using System.Windows;
using System.Windows.Controls;
using NeuroDocs.Datos;

namespace NeuroDocs.Vistas;

/// <summary>
/// Personalizar el estándar de nombre de cada tipo de archivo: datos del paciente o del documento entre llaves, texto
/// libre y fechas en el formato que se quiera, con vista previa. Al guardar, los archivos ya guardados de los tipos que
/// cambiaron se renombran con el estándar nuevo. Se abre después de pedir la contraseña (Configuración).
/// </summary>
public partial class EstandaresNombreWindow : Window
{
    private readonly Entorno _entorno;
    private readonly Dictionary<TipoArchivo, string> _guardadas = [];
    private readonly Dictionary<TipoArchivo, string> _editadas = [];
    private bool _cambiando;

    private sealed record OpcionTipo(TipoArchivo Tipo, string Texto);
    private sealed record OpcionFormato(string Formato, string Texto)
    {
        public override string ToString() => Formato;
    }

    private static readonly string[] Formatos =
        ["MMMMyyyy", "MMMM yyyy", "MMMyyyy", "MM-yyyy", "yyyy-MM", "MMyyyy", "ddMMyyyy", "dd-MM-yyyy", "yyyyMMdd", "yyyy-MM-dd"];

    public EstandaresNombreWindow(Entorno entorno)
    {
        InitializeComponent();
        _entorno = entorno;
        PruebaBorder.Visibility = entorno.EsPrueba ? Visibility.Visible : Visibility.Collapsed;
        foreach (var tipo in PlantillaNombre.Tipos)
        {
            _guardadas[tipo] = entorno.Nombres.Plantilla(tipo);
            _editadas[tipo] = _guardadas[tipo];
        }

        foreach (var dato in PlantillaNombre.Datos)
        {
            var boton = new Button { Content = dato.Etiqueta, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(10, 3, 10, 3), Tag = dato };
            boton.Click += InsertarDato_Click;
            DatosPanel.Children.Add(boton);
        }

        FormatoCombo.ItemsSource = Formatos.Select(f => new OpcionFormato(f, f)).ToList();
        FormatoCombo.Text = "MMMMyyyy";
        LlenarTipos(PlantillaNombre.Tipos[0]);
    }

    private void LlenarTipos(TipoArchivo elegido)
    {
        _cambiando = true;
        var opciones = PlantillaNombre.Tipos.Select(t => new OpcionTipo(t, PlantillaNombre.Etiqueta(t) +
            (_editadas[t] != _guardadas[t] ? "  · sin guardar" : _editadas[t] != PlantillaNombre.Predeterminada(t) ? "  · personalizado" : ""))).ToList();
        TiposLista.ItemsSource = opciones;
        TiposLista.SelectedItem = opciones.First(o => o.Tipo == elegido);
        _cambiando = false;
        MostrarTipo(elegido);
    }

    private TipoArchivo? Elegido => (TiposLista.SelectedItem as OpcionTipo)?.Tipo;

    private void Tipos_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_cambiando && Elegido is { } tipo) MostrarTipo(tipo);
    }

    private void MostrarTipo(TipoArchivo tipo)
    {
        TipoTitulo.Text = PlantillaNombre.Etiqueta(tipo);
        _cambiando = true;
        PlantillaBox.Text = _editadas[tipo];
        _cambiando = false;
        foreach (Button b in DatosPanel.Children)
            b.Visibility = b.Tag is DatoNombre { Codigo: "Historia" } && tipo != TipoArchivo.HistoriaClinica ? Visibility.Collapsed : Visibility.Visible;
        ActualizarVista();
    }

    private void Plantilla_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_cambiando || Elegido is not { } tipo) return;
        bool antes = _editadas[tipo] != _guardadas[tipo];
        _editadas[tipo] = PlantillaBox.Text;
        if (antes != (_editadas[tipo] != _guardadas[tipo]))
        {
            int cursor = PlantillaBox.CaretIndex;
            LlenarTipos(tipo); // actualiza «sin guardar» en la lista
            PlantillaBox.CaretIndex = cursor;
            PlantillaBox.Focus();
        }
        ActualizarVista();
    }

    private void ActualizarVista()
    {
        if (Elegido is not { } tipo) return;
        string plantilla = _editadas[tipo];
        var datos = tipo == TipoArchivo.HistoriaClinica ? PlantillaNombre.Ejemplo : PlantillaNombre.Ejemplo with { Historia = null };
        if (PlantillaNombre.Error(plantilla) is { } error)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            VistaPreviaText.Text = "—";
        }
        else
        {
            ErrorText.Visibility = Visibility.Collapsed;
            VistaPreviaText.Text = PlantillaNombre.Aplicar(plantilla, datos) + ".pdf";
        }
    }

    private void InsertarDato_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DatoNombre dato) return;
        string formato = string.IsNullOrWhiteSpace(FormatoCombo.Text) ? dato.FormatoPorDefecto ?? "" : FormatoCombo.Text.Trim();
        string marca = dato.Marca(dato.ConFormato ? formato : null);
        int i = PlantillaBox.SelectionStart;
        PlantillaBox.Text = PlantillaBox.Text.Remove(i, PlantillaBox.SelectionLength).Insert(i, marca);
        PlantillaBox.CaretIndex = i + marca.Length;
        PlantillaBox.Focus();
    }

    private void Formato_TextChanged(object sender, TextChangedEventArgs e) => MostrarEjemploFormato();
    private void Formato_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Dispatcher.BeginInvoke(MostrarEjemploFormato); // el texto del combo cambia después de la selección

    private void MostrarEjemploFormato()
    {
        if (FormatoEjemplo is null) return;
        string formato = FormatoCombo.Text.Trim();
        string prueba = "{Nombre}{Fecha:" + formato + "}";
        FormatoEjemplo.Text = formato.Length == 0 || PlantillaNombre.Error(prueba) is not null
            ? "formato no válido"
            : "→ " + PlantillaNombre.Aplicar("{Fecha:" + formato + "}", PlantillaNombre.Ejemplo);
    }

    private void Predeterminado_Click(object sender, RoutedEventArgs e)
    {
        if (Elegido is { } tipo) PlantillaBox.Text = PlantillaNombre.Predeterminada(tipo);
    }

    private async void Guardar_Click(object sender, RoutedEventArgs e)
    {
        var cambiados = PlantillaNombre.Tipos.Where(t => _editadas[t] != _guardadas[t]).ToList();
        if (cambiados.Count == 0)
        {
            // Sin cambios: sirve para renombrar los que quedaron con el nombre anterior (estaban abiertos).
            if (Dialogo.Mostrar("No cambiaste ningún estándar. ¿Revisar los archivos guardados y renombrar los que no siguen su estándar?",
                                "Nombres de los archivos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            await Renombrar(PlantillaNombre.Tipos.ToList());
            return;
        }
        foreach (var t in cambiados)
        {
            if (PlantillaNombre.Error(_editadas[t]) is { } error)
            {
                LlenarTipos(t);
                Dialogo.Mostrar($"{PlantillaNombre.Etiqueta(t)}: {error}", "Estándar no válido", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        int archivos = _entorno.Nombres.Contar(cambiados);
        string lista = string.Join("\n", cambiados.Select(t =>
            $"• {PlantillaNombre.Etiqueta(t)}: {PlantillaNombre.Aplicar(_editadas[t], PlantillaNombre.Ejemplo)}"));
        if (Dialogo.Mostrar($"Estándares nuevos:\n\n{lista}\n\n" +
                            (archivos == 0 ? "No hay archivos guardados de estos tipos: se usarán desde ahora."
                                           : $"Se renombrarán {archivos} documento(s) ya guardados con el estándar nuevo (se quedan en su carpeta de mes). ") +
                            "\n\n¿Guardar?", "Cambiar los nombres de los archivos", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var t in cambiados) _entorno.Nombres.Guardar(t, _editadas[t], AutorCambio.Usuario);
        await Renombrar(cambiados);
    }

    private async Task Renombrar(IReadOnlyList<TipoArchivo> tipos)
    {
        GuardarButton.IsEnabled = false;
        Progreso.Visibility = Visibility.Visible;
        EstadoText.Text = "Renombrando los archivos…";
        var progreso = new Progress<(int Hechos, int Total)>(p =>
        {
            Progreso.Maximum = Math.Max(1, p.Total);
            Progreso.Value = p.Hechos;
        });
        var entorno = _entorno;
        ResultadoRenombrado r;
        try
        {
            r = await Task.Run(() => entorno.Nombres.AplicarATodos(entorno.Documentos, tipos, AutorCambio.Usuario, progreso));
        }
        catch (Exception ex)
        {
            Dialogo.Mostrar($"Los estándares quedaron guardados, pero no se pudieron renombrar los archivos: {ex.Message}",
                            "Nombres de los archivos", MessageBoxButton.OK, MessageBoxImage.Error);
            DialogResult = true;
            return;
        }

        string mensaje = r.Renombrados == 1 ? "Se renombró 1 archivo." : $"Se renombraron {r.Renombrados} archivos.";
        if (r.Errores.Count > 0)
            mensaje += $"\n\n{r.Errores.Count} no se pudieron renombrar (¿están abiertos?) y quedaron con el nombre anterior:\n" +
                       string.Join("\n", r.Errores.Take(10)) + (r.Errores.Count > 10 ? "\n…" : "") +
                       "\n\nCiérralos y vuelve a abrir esta ventana: «Guardar» sin cambios los renombra.";
        if (r.AvisosHistoria.Count > 0)
            mensaje += "\n\n" + string.Join("\n", r.AvisosHistoria.Take(10)) + (r.AvisosHistoria.Count > 10 ? "\n…" : "");
        Dialogo.Mostrar(mensaje, "Nombres de los archivos", MessageBoxButton.OK,
                        r.Errores.Count > 0 || r.AvisosHistoria.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        DialogResult = true;
    }
}

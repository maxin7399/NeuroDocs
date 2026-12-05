using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>
/// Listados del mes que pide el centro (egresos e ingresos, activos, menores, afectación severa, por diagnóstico y
/// por modalidad): una fila por paciente, agrupados cuando el listado lo pide, con buscador y filtros de modalidad y
/// copago. «Ver ficha» (o doble clic) cierra la ventana y abre al paciente en Pacientes. Lo que se ve se copia o se
/// guarda en Excel.
/// </summary>
public partial class ListadosWindow : Window
{
    private const string Todas = "Todas las modalidades";
    private const string TodoCopago = "Todo copago";
    private const string Exento = "Exentos";
    private const string Pendiente = "Copago pendiente";
    private const string Pagado = "Copago pagado";

    private readonly Entorno _entorno;
    private readonly DateOnly _mes;
    private readonly Action<long>? _verPaciente;
    private Listado? _listado;
    private List<FilaListado> _filas = [];
    private ICollectionView? _vista;
    private int? _colModalidad, _colCopago;
    private bool _llenandoFiltros;

    /// <summary>Una fila de la tabla: sus celdas, el paciente y el grupo con que se muestra.</summary>
    public sealed class FilaListado(IReadOnlyList<string> celdas, long? pacienteId, string? grupo)
    {
        public IReadOnlyList<string> Celdas { get; } = celdas;
        public long? PacienteId { get; } = pacienteId;
        public string? Grupo { get; } = grupo;
        public string Texto { get; } = TextoUtil.Normalizar(string.Join(" ", celdas));
    }

    public ListadosWindow(Entorno entorno, DateOnly mes, TipoListado inicial = TipoListado.EgresosIngresos, Action<long>? verPaciente = null)
    {
        InitializeComponent();
        _entorno = entorno;
        _mes = mes;
        _verPaciente = verPaciente;
        TituloText.Text = $"Listados de {FormatoFecha.MesAnio(mes).ToLowerInvariant()}{(entorno.EsPrueba ? " (modo de prueba)" : "")}";

        foreach (var tipo in Enum.GetValues<TipoListado>())
        {
            var boton = new RadioButton
            {
                Content = ListadosMes.Nombre(tipo),
                GroupName = "Listado",
                Style = (Style)FindResource("PestanaStyle"),
                Tag = tipo,
                Margin = new Thickness(0, 0, 4, 4),
            };
            boton.Checked += (_, _) => Mostrar(tipo);
            TiposPanel.Children.Add(boton);
        }
        Loaded += (_, _) => ((RadioButton)TiposPanel.Children[(int)inicial]).IsChecked = true;
    }

    private void Mostrar(TipoListado tipo)
    {
        _listado = _entorno.Listados.Generar(tipo, _mes, DateTime.Now);
        int? grupo = _listado.ColumnaGrupo;
        // Con grupos, la columna del grupo (y su descripción) va en el encabezado de cada grupo, no en cada fila.
        var ocultas = new HashSet<int>();
        if (grupo is int g)
        {
            ocultas.Add(g);
            if (g + 1 < _listado.Columnas.Count && _listado.Columnas[g + 1] == "Descripción") ocultas.Add(g + 1);
        }

        _filas = _listado.Filas.Select((f, i) => new FilaListado(f, _listado.PacienteIds?[i], grupo is int c ? NombreGrupo(f, c, ocultas) : null))
                               .ToList();

        Tabla.Columns.Clear();
        if (_verPaciente is not null && _listado.PacienteIds is not null)
            Tabla.Columns.Add(ColumnaVer());
        for (int i = 0; i < _listado.Columnas.Count; i++)
        {
            if (ocultas.Contains(i)) continue;
            string encabezado = _listado.Columnas[i];
            string corto = Corto(encabezado);
            Tabla.Columns.Add(new DataGridTextColumn
            {
                Header = corto == encabezado ? encabezado : new TextBlock { Text = corto, ToolTip = encabezado },
                Binding = new Binding($"Celdas[{i}]"),
                Width = Ancho(encabezado),
                MinWidth = encabezado switch
                {
                    "Diagnóstico" or "Observación" => 200,
                    "Nombre" => 160,
                    "Copago" or "Grupo" => 110,
                    _ => 50,
                },
                ElementStyle = (Style)FindResource(encabezado == "Nombre" ? "CeldaNombreStyle" : "CeldaListadoStyle"),
            });
        }

        _vista = new ListCollectionView(_filas);
        if (grupo is not null) _vista.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FilaListado.Grupo)));
        _vista.Filter = o => Coincide((FilaListado)o);
        Tabla.ItemsSource = _vista;

        LlenarFiltros();
        Actualizar();
    }

    /// <summary>Lo que dice el encabezado del grupo: «F067 — Trastorno cognoscitivo leve», «Virtual», «Ingreso».</summary>
    private static string NombreGrupo(IReadOnlyList<string> fila, int columna, HashSet<int> ocultas)
    {
        string nombre = fila[columna];
        // La descripción del CIE-10 viene en mayúsculas del catálogo: en el encabezado se lee mejor en tipo oración.
        if (ocultas.Contains(columna + 1) && fila[columna + 1] is { Length: > 0 } descripcion)
            nombre += " — " + TextoUtil.MayusculaInicial(descripcion.ToLower(System.Globalization.CultureInfo.CurrentCulture)).Replace(" ,", ",");
        return nombre;
    }

    /// <summary>En pantalla, encabezados cortos para dejar el ancho a los datos (el Excel y lo copiado llevan el nombre entero).</summary>
    private static string Corto(string columna) => columna switch
    {
        "Mes del tratamiento" => "Mes",
        "Sesiones a cobrar" => "A cobrar",
        "Fecha de inicio" => "Inicio",
        "Fecha de finalización" => "Fin",
        "Meses autorizados" => "Meses",
        "Afectación severa" => "Severa",
        _ => columna,
    };

    /// <summary>Las columnas de texto largo se reparten el ancho sobrante; el resto, lo justo.</summary>
    private static DataGridLength Ancho(string columna) => columna switch
    {
        "Nombre" => new DataGridLength(2, DataGridLengthUnitType.Star),
        "Diagnóstico" or "Observación" => new DataGridLength(3, DataGridLengthUnitType.Star),
        "Grupo" or "Copago" => new DataGridLength(1, DataGridLengthUnitType.Star),
        _ => DataGridLength.Auto,
    };

    private DataGridTemplateColumn ColumnaVer()
    {
        var boton = new FrameworkElementFactory(typeof(Button));
        boton.SetValue(StyleProperty, FindResource("BotonEnlaceStyle"));
        boton.SetValue(ToolTipProperty, "Abrir la ficha del paciente en Pacientes");
        boton.SetValue(MarginProperty, new Thickness(2, 0, 0, 0));
        boton.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(VerFicha_Click));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icono = new FrameworkElementFactory(typeof(TextBlock));
        icono.SetValue(StyleProperty, FindResource("IconoStyle"));
        icono.SetValue(TextBlock.TextProperty, "\uE77B");
        icono.SetValue(TextBlock.FontSizeProperty, 12.0);
        icono.SetValue(MarginProperty, new Thickness(0, 0, 5, 0));
        var texto = new FrameworkElementFactory(typeof(TextBlock));
        texto.SetValue(TextBlock.TextProperty, "Ver ficha");
        panel.AppendChild(icono);
        panel.AppendChild(texto);
        boton.AppendChild(panel);
        return new DataGridTemplateColumn
        {
            Header = "",
            // Ancho fijo: «SizeToCells» se medía con las primeras filas dibujadas y, con grupos o al desplazarse,
            // la columna quedaba más angosta que el botón («Ver fi…»).
            Width = 112,
            MinWidth = 112,
            CanUserResize = false,
            CellTemplate = new DataTemplate { VisualTree = boton },
        };
    }

    // ───────────── Buscador y filtros ─────────────

    private void LlenarFiltros()
    {
        _llenandoFiltros = true;
        try
        {
            _colModalidad = Columna("Modalidad");
            _colCopago = Columna("Copago");

            var modalidades = _colModalidad is int m
                ? _filas.Select(f => f.Celdas[m]).Where(v => v.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList()
                : [];
            string? modalidadAntes = ModalidadCombo.SelectedItem as string;
            ModalidadCombo.ItemsSource = new[] { Todas }.Concat(modalidades).ToList();
            ModalidadCombo.SelectedItem = modalidades.Contains(modalidadAntes ?? "") ? modalidadAntes : Todas;
            ModalidadCombo.Visibility = modalidades.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            string? copagoAntes = CopagoCombo.SelectedItem as string;
            CopagoCombo.ItemsSource = new[] { TodoCopago, Exento, Pendiente, Pagado };
            CopagoCombo.SelectedItem = copagoAntes ?? TodoCopago;
            CopagoCombo.Visibility = _colCopago is null ? Visibility.Collapsed : Visibility.Visible;
        }
        finally { _llenandoFiltros = false; }
    }

    private int? Columna(string nombre) =>
        _listado?.Columnas.ToList().IndexOf(nombre) is int i and >= 0 ? i : null;

    private bool Coincide(FilaListado fila)
    {
        if (_colModalidad is int m && ModalidadCombo.Visibility == Visibility.Visible
            && ModalidadCombo.SelectedItem is string modalidad && modalidad != Todas && fila.Celdas[m] != modalidad)
            return false;

        if (_colCopago is int c && CopagoCombo.SelectedItem is string copago && copago != TodoCopago)
        {
            string valor = fila.Celdas[c];
            bool ok = copago switch
            {
                Exento => valor.StartsWith("Exento", StringComparison.OrdinalIgnoreCase),
                Pendiente => valor.EndsWith("pendiente", StringComparison.OrdinalIgnoreCase),
                _ => valor.EndsWith("pagado", StringComparison.OrdinalIgnoreCase),
            };
            if (!ok) return false;
        }

        var palabras = TextoUtil.Normalizar(BuscarBox.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return palabras.All(p => fila.Texto.Contains(p, StringComparison.Ordinal));
    }

    private bool HayFiltro =>
        BuscarBox.Text.Trim().Length > 0
        || (ModalidadCombo.Visibility == Visibility.Visible && ModalidadCombo.SelectedItem as string is { } m && m != Todas)
        || (CopagoCombo.Visibility == Visibility.Visible && CopagoCombo.SelectedItem as string is { } c && c != TodoCopago);

    private void Filtro_Changed(object sender, EventArgs e)
    {
        if (_llenandoFiltros || _vista is null) return;
        _vista.Refresh();
        Actualizar();
    }

    private void LimpiarFiltros_Click(object sender, RoutedEventArgs e)
    {
        _llenandoFiltros = true;
        BuscarBox.Text = "";
        ModalidadCombo.SelectedItem = Todas;
        CopagoCombo.SelectedItem = TodoCopago;
        _llenandoFiltros = false;
        Filtro_Changed(sender, e);
    }

    private List<FilaListado> Visibles() => _vista?.Cast<FilaListado>().ToList() ?? [];

    private void Actualizar()
    {
        int total = _filas.Count, visibles = Visibles().Count;
        BuscarPista.Visibility = BuscarBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LimpiarButton.Visibility = HayFiltro ? Visibility.Visible : Visibility.Collapsed;

        string pacientes(int n) => n == 1 ? "1 paciente" : $"{n} pacientes";
        int grupos = _vista?.Groups?.Count ?? 0;
        ConteoText.Text = (visibles == total ? pacientes(total) : $"{pacientes(visibles)} de {total}") +
                          (grupos > 0 ? $" · {grupos} grupo(s)" : "");

        VacioText.Text = total == 0 ? "No hay pacientes para este listado en el mes." : "Ningún paciente coincide con la búsqueda o los filtros.";
        VacioText.Visibility = visibles == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tabla.Visibility = total == 0 ? Visibility.Hidden : Visibility.Visible;
        CopiarButton.IsEnabled = ExcelButton.IsEnabled = visibles > 0;
        EstadoText.Text = "";
    }

    /// <summary>El listado tal como se ve: con filtros, solo lo filtrado (y sin la hoja de resumen, que sería de todos).</summary>
    private Listado? ParaExportar()
    {
        if (_listado is null) return null;
        if (!HayFiltro) return _listado;
        var visibles = Visibles();
        return new Listado(_listado.Titulo + " (filtrado)", _listado.Columnas, visibles.Select(f => f.Celdas).ToList());
    }

    // ───────────── Ver ficha ─────────────

    private void VerFicha_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FilaListado fila) VerFicha(fila);
    }

    private void Tabla_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Solo sobre una fila (no en el encabezado ni en la barra de desplazamiento).
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is DataGridRow { Item: FilaListado fila }) { VerFicha(fila); return; }
    }

    /// <summary>Clic derecho en una fila: copiar la celda, el nombre, el documento o la fila entera.</summary>
    private void Tabla_ClicDerecho(object sender, MouseButtonEventArgs e)
    {
        DataGridCell? celda = null;
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : null)
        {
            if (d is DataGridCell c) celda = c;
            if (d is not DataGridRow { Item: FilaListado fila } filaVisual) continue;

            e.Handled = true;
            Tabla.SelectedItem = fila;
            var menu = new ContextMenu { PlacementTarget = filaVisual };
            void Opcion(string titulo, string? texto)
            {
                if (string.IsNullOrWhiteSpace(texto)) return;
                var item = new MenuItem { Header = titulo };
                item.Click += (_, _) => CopiarTexto(texto);
                menu.Items.Add(item);
            }

            if (celda?.Column is DataGridTextColumn { Binding: Binding { Path.Path: { } ruta } }
                && int.TryParse(ruta.Replace("Celdas[", "").TrimEnd(']'), out int i) && i < fila.Celdas.Count)
            {
                string valor = fila.Celdas[i];
                Opcion($"Copiar «{(valor.Length > 40 ? valor[..40] + "…" : valor)}»", valor);
            }
            int nombre = _listado?.Columnas.ToList().IndexOf("Nombre") ?? -1;
            int documento = _listado?.Columnas.ToList().IndexOf("Documento") ?? -1;
            if (nombre >= 0 && nombre < fila.Celdas.Count) Opcion("Copiar el nombre", fila.Celdas[nombre]);
            if (documento >= 0 && documento < fila.Celdas.Count)
                Opcion("Copiar el número de documento", DocumentoIdentidad.SoloDigitos(fila.Celdas[documento]));
            Opcion("Copiar la fila", string.Join('\t', fila.Celdas));
            if (_verPaciente is not null && fila.PacienteId is not null)
            {
                menu.Items.Add(new Separator());
                var ver = new MenuItem { Header = "Ver ficha" };
                ver.Click += (_, _) => VerFicha(fila);
                menu.Items.Add(ver);
            }
            menu.IsOpen = true;
            return;
        }
    }

    private void CopiarTexto(string texto)
    {
        try
        {
            Clipboard.SetText(texto);
            EstadoText.Text = $"Copiado: {(texto.Length > 60 ? texto[..60] + "…" : texto)}";
        }
        catch (Exception ex)
        {
            EstadoText.Text = $"No se pudo copiar: {ex.Message}";
        }
    }

    private void VerFicha(FilaListado fila)
    {
        if (_verPaciente is null || fila.PacienteId is not long id) return;
        Close();
        _verPaciente(id);
    }

    // ───────────── Copiar y Excel ─────────────

    private void Copiar_Click(object sender, RoutedEventArgs e)
    {
        if (ParaExportar() is not { } listado) return;
        try
        {
            Clipboard.SetText(listado.ComoTexto());
            EstadoText.Text = HayFiltro ? "Copiado lo filtrado: pégalo en Excel o en un correo." : "Copiado: pégalo en Excel o en un correo.";
        }
        catch (Exception ex)
        {
            EstadoText.Text = $"No se pudo copiar: {ex.Message}";
        }
    }

    private void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (ParaExportar() is not { } listado) return;
        string nombre = string.Concat($"{listado.Titulo.Replace(" — ", " ")}.xlsx".Split(Path.GetInvalidFileNameChars()));
        var dialogo = new SaveFileDialog
        {
            Title = "Guardar el listado en Excel",
            FileName = _entorno.NombreCopia(nombre),
            Filter = "Libro de Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            listado.GuardarExcel(dialogo.FileName);
            EstadoText.Text = $"Guardado en {dialogo.FileName}";
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{dialogo.FileName}\"") { UseShellExecute = true });
        }
        catch (IOException ex)
        {
            Dialogo.Mostrar($"No se pudo guardar el archivo (¿está abierto en Excel?):\n{ex.Message}", "Listados",
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

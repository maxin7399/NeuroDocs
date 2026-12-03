using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>
/// Listados del mes que pide el centro (egresos e ingresos, activos, menores, afectación severa, por diagnóstico y
/// por modalidad): se eligen arriba, se ven en la tabla y se copian o se guardan en Excel.
/// </summary>
public partial class ListadosWindow : Window
{
    private readonly Entorno _entorno;
    private readonly DateOnly _mes;
    private Listado? _listado;

    public ListadosWindow(Entorno entorno, DateOnly mes, TipoListado inicial = TipoListado.EgresosIngresos)
    {
        InitializeComponent();
        _entorno = entorno;
        _mes = mes;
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
        Tabla.Columns.Clear();
        for (int i = 0; i < _listado.Columnas.Count; i++)
            Tabla.Columns.Add(new DataGridTextColumn
            {
                Header = _listado.Columnas[i],
                Binding = new Binding($"[{i}]"),
                MaxWidth = 340,
                ElementStyle = (Style)FindResource("CeldaListadoStyle"),
            });
        Tabla.ItemsSource = _listado.Filas;

        int n = _listado.Filas.Count;
        ConteoText.Text = tipo is TipoListado.PorCie10 or TipoListado.PorModalidad
            ? $"{n} grupo(s)"
            : $"{n} fila(s)";
        VacioText.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        CopiarButton.IsEnabled = ExcelButton.IsEnabled = n > 0;
        EstadoText.Text = "";
    }

    private void Copiar_Click(object sender, RoutedEventArgs e)
    {
        if (_listado is null) return;
        try
        {
            Clipboard.SetText(_listado.ComoTexto());
            EstadoText.Text = "Copiado: pégalo en Excel o en un correo.";
        }
        catch (Exception ex)
        {
            EstadoText.Text = $"No se pudo copiar: {ex.Message}";
        }
    }

    private void Excel_Click(object sender, RoutedEventArgs e)
    {
        if (_listado is null) return;
        string nombre = string.Concat($"{_listado.Titulo.Replace(" — ", " ")}.xlsx".Split(Path.GetInvalidFileNameChars()));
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
            _listado.GuardarExcel(dialogo.FileName);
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

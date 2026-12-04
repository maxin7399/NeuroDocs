using System.Windows;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>Pregunta un mes de una lista (en qué mes se usa una orden de cobro).</summary>
public partial class ElegirMesWindow : Window
{
    private sealed record OpcionMes(DateOnly Mes, string Texto);

    private ElegirMesWindow(string titulo, string mensaje, IReadOnlyList<DateOnly> meses, DateOnly elegido)
    {
        InitializeComponent();
        TituloText.Text = titulo;
        MensajeText.Text = mensaje;
        var opciones = meses.Select(m => new OpcionMes(m, FormatoFecha.MesAnio(m))).ToList();
        MesCombo.ItemsSource = opciones;
        MesCombo.SelectedItem = opciones.FirstOrDefault(o => o.Mes == elegido) ?? opciones.FirstOrDefault();
    }

    private void Aceptar_Click(object sender, RoutedEventArgs e) => DialogResult = MesCombo.SelectedItem is OpcionMes;

    /// <summary>El mes elegido, o null si se canceló.</summary>
    public static DateOnly? Pedir(Window? owner, string titulo, string mensaje, IReadOnlyList<DateOnly> meses, DateOnly elegido)
    {
        var ventana = new ElegirMesWindow(titulo, mensaje, meses, elegido) { Owner = owner };
        return ventana.ShowDialog() == true && ventana.MesCombo.SelectedItem is OpcionMes o ? o.Mes : null;
    }
}

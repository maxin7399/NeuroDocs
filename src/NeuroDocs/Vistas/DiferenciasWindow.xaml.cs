using System.Windows;
using NeuroDocs.Datos;

namespace NeuroDocs.Vistas;

/// <summary>El profesional decide, dato por dato, si usa lo que trae el documento o deja lo guardado.</summary>
public partial class DiferenciasWindow : Window
{
    public sealed class Opcion(Diferencia diferencia)
    {
        public Diferencia Diferencia { get; } = diferencia;
        public string Etiqueta => Diferencia.Etiqueta;
        public string Guardado => Diferencia.ValorGuardado ?? "";
        public string Nuevo => Diferencia.ValorNuevo;
        public string Nota => Diferencia.EditadoAMano ? "Este dato lo corregiste a mano." : "";
        // Lo corregido a mano queda desmarcado: por defecto se respeta.
        public bool Usar { get; set; } = !diferencia.EditadoAMano;
    }

    private readonly List<Opcion> _opciones;

    public IReadOnlyList<Diferencia> Elegidas => _opciones.Where(o => o.Usar).Select(o => o.Diferencia).ToList();

    public DiferenciasWindow(string paciente, IReadOnlyList<Diferencia> diferencias)
    {
        InitializeComponent();
        TituloText.Text = $"Datos distintos · {paciente}";
        _opciones = diferencias.Select(d => new Opcion(d)).ToList();
        Lista.ItemsSource = _opciones;
    }

    private void AplicarButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

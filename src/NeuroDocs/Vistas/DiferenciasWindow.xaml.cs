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

    /// <summary>Qué hizo el profesional: usar lo marcado, dejar este paciente para después o terminar la ronda.</summary>
    public enum Decision { Usar, Omitir, Terminar }

    private readonly List<Opcion> _opciones;

    /// <summary>Omitir si se cerró con «Dejar lo guardado», «Omitir» o la X (en la ronda, la X termina).</summary>
    public Decision Accion { get; private set; } = Decision.Omitir;

    public IReadOnlyList<Diferencia> Elegidas => _opciones.Where(o => o.Usar).Select(o => o.Diferencia).ToList();

    /// <param name="progreso">«Paciente 3 de 28» cuando se revisan todos seguidos: muestra «Omitir» y «Terminar».</param>
    public DiferenciasWindow(string paciente, IReadOnlyList<Diferencia> diferencias, string? progreso = null)
    {
        InitializeComponent();
        TituloText.Text = $"Datos distintos · {paciente}";
        if (progreso is not null)
        {
            ProgresoText.Text = progreso;
            ProgresoText.Visibility = Visibility.Visible;
            TerminarButton.Visibility = Visibility.Visible;
            DejarButton.Content = "Omitir";
            DejarButton.ToolTip = "Pasa al siguiente; este queda por decidir";
            UsarButton.Content = "Usar los marcados y seguir";
            Accion = Decision.Terminar; // cerrar con la X termina la ronda
            DejarButton.Click += (_, _) => { Accion = Decision.Omitir; DialogResult = false; };
        }
        _opciones = diferencias.Select(d => new Opcion(d)).ToList();
        Lista.ItemsSource = _opciones;
    }

    private void AplicarButton_Click(object sender, RoutedEventArgs e)
    {
        Accion = Decision.Usar;
        DialogResult = true;
    }

    private void TerminarButton_Click(object sender, RoutedEventArgs e)
    {
        Accion = Decision.Terminar;
        DialogResult = false;
    }
}

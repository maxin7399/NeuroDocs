using System.Windows;

namespace NeuroDocs.Vistas;

/// <summary>Confirmación corta para entrar en modo de prueba y elegir con qué datos.</summary>
public partial class ModoPruebaWindow : Window
{
    /// <summary>true = copia de los pacientes reales; false = pacientes ficticios.</summary>
    public bool ConCopia { get; private set; }

    public ModoPruebaWindow() => InitializeComponent();

    private void CopiaButton_Click(object sender, RoutedEventArgs e)
    {
        ConCopia = true;
        DialogResult = true;
    }

    private void FicticiosButton_Click(object sender, RoutedEventArgs e)
    {
        ConCopia = false;
        DialogResult = true;
    }
}

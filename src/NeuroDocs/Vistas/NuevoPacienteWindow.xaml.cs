using System.Windows;
using NeuroDocs.Datos;
using NeuroDocs.Services;

namespace NeuroDocs.Vistas;

/// <summary>Registrar un paciente pegando el correo de asignación o escribiendo documento y nombre.</summary>
public partial class NuevoPacienteWindow : Window
{
    private readonly RegistroPacientes _pacientes;

    public ResultadoRegistro? Resultado { get; private set; }

    public NuevoPacienteWindow(RegistroPacientes pacientes)
    {
        InitializeComponent();
        _pacientes = pacientes;
        TipoCombo.ItemsSource = new[] { "CC", "TI", "CE", "RC", "PA", "PT", "MS", "AS" };
        TipoCombo.SelectedIndex = 0;
        Loaded += (_, _) => CorreoBox.Focus();
    }

    private void Forma_Checked(object sender, RoutedEventArgs e)
    {
        if (CorreoPanel is null) return; // durante la construcción
        bool correo = CorreoRadio.IsChecked == true;
        CorreoPanel.Visibility = correo ? Visibility.Visible : Visibility.Collapsed;
        ManoPanel.Visibility = correo ? Visibility.Collapsed : Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
        (correo ? (UIElement)CorreoBox : NumeroBox).Focus();
    }

    /// <summary>Muestra lo que se entendió del correo antes de registrar.</summary>
    private void CorreoBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CorreoBox.Text)) { VistaPreviaText.Text = ""; return; }
        if (!LectorCorreoAsignacion.TryLeer(CorreoBox.Text, out var c, out var error)) { VistaPreviaText.Text = error; return; }

        var partes = new List<string> { c.Paciente.Nombre, c.Paciente.Documento.ToString() };
        if (c.Paciente.Edad is { } edad) partes.Add(edad);
        if (c.Modalidad is { } modalidad) partes.Add(TextoUtil.MayusculaInicial(modalidad));
        if (c.FechaPrimeraCita is { } fecha) partes.Add($"inicia el {FormatoFecha.Larga(fecha)}");
        if (c.FranjaHoraria is { } franja) partes.Add(franja);
        VistaPreviaText.Text = "Se registrará: " + string.Join(" · ", partes);
        if (c.Faltantes is { Count: > 0 } faltan)
        {
            string lista = faltan.Count == 1 ? faltan[0] : $"{string.Join(", ", faltan.SkipLast(1))} ni {faltan[^1]}";
            VistaPreviaText.Text += $"\nEl correo no trae {lista}: búscalo en la historia clínica " +
                                    "o pídelo, y agrégalo en la ficha del paciente.";
        }
    }

    private void RegistrarButton_Click(object sender, RoutedEventArgs e)
    {
        ResultadoRegistro resultado;
        if (CorreoRadio.IsChecked == true)
        {
            resultado = _pacientes.RegistrarDesdeCorreo(CorreoBox.Text, AutorCambio.Usuario);
        }
        else
        {
            string numero = DocumentoIdentidad.SoloDigitos(NumeroBox.Text);
            if (numero.Length < 4 || string.IsNullOrWhiteSpace(NombreBox.Text))
            {
                MostrarError("Escribe el número de documento y el nombre completo.");
                return;
            }
            resultado = _pacientes.Registrar(new DocumentoIdentidad((string)TipoCombo.SelectedItem, numero),
                new Dictionary<string, string?> { [ColumnasPaciente.Nombre] = LineaPaciente.NombrePropio(NombreBox.Text) },
                AutorCambio.Usuario);
        }

        if (!resultado.Exito)
        {
            MostrarError(resultado.Error!);
            return;
        }
        Resultado = resultado;
        DialogResult = true;
    }

    private void MostrarError(string mensaje)
    {
        ErrorText.Text = mensaje;
        ErrorText.Visibility = Visibility.Visible;
    }
}

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using NeuroDocs.Datos;

namespace NeuroDocs.Vistas;

/// <summary>
/// Los datos distintos de varios pacientes agrupados por dato («Edad: 25 pacientes»): se marca el dato para
/// actualizarlo en todos y se abre para desmarcar casos sueltos.
/// </summary>
public partial class DiferenciasPorDatoWindow : Window
{
    public abstract class Notificador : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        protected void Avisar([CallerMemberName] string? propiedad = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propiedad));
    }

    public sealed class Caso(Paciente paciente, Diferencia diferencia, Grupo grupo) : Notificador
    {
        private bool _usar = !diferencia.EditadoAMano && diferencia.Columna != ColumnasPaciente.Nombre;

        public Paciente PacienteGuardado { get; } = paciente;
        public Diferencia Diferencia { get; } = diferencia;
        public string Paciente => PacienteGuardado.Nombre;
        public string Guardado => Diferencia.ValorGuardado ?? "";
        public string Nuevo => Diferencia.ValorNuevo;
        public string Nota => Diferencia.EditadoAMano ? "Este dato lo corregiste a mano." : "";
        public Visibility NotaVisibilidad => Diferencia.EditadoAMano ? Visibility.Visible : Visibility.Collapsed;

        public bool Usar
        {
            get => _usar;
            set { if (_usar == value) return; _usar = value; Avisar(); grupo.CasoCambio(); }
        }
    }

    public sealed class Grupo : Notificador
    {
        public Grupo(string etiqueta, IEnumerable<(Paciente Paciente, Diferencia Diferencia)> casos)
        {
            Etiqueta = etiqueta;
            Casos = casos.Select(c => new Caso(c.Paciente, c.Diferencia, this)).ToList();
        }

        public string Etiqueta { get; }
        public IReadOnlyList<Caso> Casos { get; }
        public int Marcados => Casos.Count(c => c.Usar);

        public string Resumen => Marcados == Casos.Count
            ? $"· {Casos.Count} {(Casos.Count == 1 ? "paciente" : "pacientes")} · actualizar {(Casos.Count == 1 ? "" : "todos")}".TrimEnd()
            : Marcados == 0 ? $"· {Casos.Count} {(Casos.Count == 1 ? "paciente" : "pacientes")} · dejar lo guardado"
            : $"· actualizar {Marcados} de {Casos.Count} pacientes";

        /// <summary>Marcado si están todos; al marcarlo o desmarcarlo cambian todos los casos.</summary>
        public bool Todos
        {
            get => Marcados == Casos.Count;
            set
            {
                foreach (var c in Casos) c.Usar = value;
                CasoCambio();
            }
        }

        public event Action? Cambio;

        internal void CasoCambio()
        {
            Avisar(nameof(Todos));
            Avisar(nameof(Resumen));
            Cambio?.Invoke();
        }
    }

    private readonly List<Grupo> _grupos;

    /// <summary>Lo marcado, por id de paciente.</summary>
    public IReadOnlyDictionary<long, List<Diferencia>> Elegidas =>
        _grupos.SelectMany(g => g.Casos).Where(c => c.Usar)
               .GroupBy(c => c.PacienteGuardado.Id)
               .ToDictionary(g => g.Key, g => g.Select(c => c.Diferencia).ToList());

    public DiferenciasPorDatoWindow(IReadOnlyList<(Paciente Paciente, IReadOnlyList<Diferencia> Diferencias)> pacientes)
    {
        InitializeComponent();
        var orden = ColumnasPaciente.Todas.Select((c, i) => (c.Columna, i)).ToDictionary(x => x.Columna, x => x.i);
        _grupos = pacientes
            .SelectMany(p => p.Diferencias.Select(d => (p.Paciente, Diferencia: d)))
            .GroupBy(x => x.Diferencia.Columna)
            .OrderBy(g => orden.GetValueOrDefault(g.Key, int.MaxValue))
            .Select(g => new Grupo(g.First().Diferencia.Etiqueta, g.OrderBy(x => x.Paciente.Nombre, StringComparer.CurrentCultureIgnoreCase)))
            .ToList();
        foreach (var g in _grupos) g.Cambio += ActualizarCuenta;
        Lista.ItemsSource = _grupos;
        ActualizarCuenta();
    }

    private void ActualizarCuenta()
    {
        int marcados = _grupos.Sum(g => g.Marcados);
        int total = _grupos.Sum(g => g.Casos.Count);
        CuentaText.Text = $"{marcados} de {total} datos marcados";
    }

    private void AplicarButton_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

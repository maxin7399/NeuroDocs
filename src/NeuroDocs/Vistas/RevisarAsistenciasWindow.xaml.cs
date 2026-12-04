using System.ComponentModel;
using System.Globalization;
using System.Windows;
using NeuroDocs.Datos;

namespace NeuroDocs.Vistas;

/// <summary>Decide las asistencias que no coinciden entre el Excel, el calendario y la app, o las deja para después.</summary>
public partial class RevisarAsistenciasWindow : Window
{
    private static readonly CultureInfo Colombia = new("es-CO");

    public sealed class Opcion(string grupo, OpcionAsistencia? valor, string texto) : INotifyPropertyChanged
    {
        private bool _elegida;
        public string Grupo { get; } = grupo;
        /// <summary>Null: revisar después.</summary>
        public OpcionAsistencia? Valor { get; } = valor;
        public string Texto { get; } = texto;
        public bool Elegida
        {
            get => _elegida;
            set { _elegida = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Elegida))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public sealed record Fila(long CitaId, string Paciente, string Fecha, string Motivo, IReadOnlyList<Opcion> Opciones);

    private readonly List<Fila> _filas;

    /// <summary>Lo decidido: cita → opción elegida (las que quedan «revisar después» no están).</summary>
    public IReadOnlyList<(long CitaId, OpcionAsistencia Opcion)> Elegidas =>
        _filas.SelectMany(f => f.Opciones.Where(o => o.Elegida && o.Valor is not null).Select(o => (f.CitaId, o.Valor!))).ToList();

    public RevisarAsistenciasWindow(IReadOnlyList<AsistenciaPorRevisar> lista)
    {
        InitializeComponent();
        TituloText.Text = $"Asistencias por revisar ({lista.Count})";
        _filas = lista.Select(x =>
        {
            string grupo = "cita" + x.Cita.Id;
            var opciones = x.Revision.Opciones.Select(o => new Opcion(grupo, o, o.Texto))
                .Append(new Opcion(grupo, null, "Revisar después") { Elegida = true }).ToList();
            return new Fila(x.Cita.Id, x.Paciente, x.Cita.FechaInicio.ToString("dddd d 'de' MMMM, h:mm tt", Colombia), x.Revision.Motivo, opciones);
        }).ToList();
        Lista.ItemsSource = _filas;
    }

    private void Elegir(Func<Opcion, bool> cual)
    {
        foreach (var f in _filas)
            if (f.Opciones.FirstOrDefault(cual) is { } o) o.Elegida = true;
    }

    private void TodasExcel_Click(object sender, RoutedEventArgs e) => Elegir(o => o.Valor?.Fuente == RevisionAsistencia.Excel);
    private void TodasDespues_Click(object sender, RoutedEventArgs e) => Elegir(o => o.Valor is null);
    private void Guardar_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}

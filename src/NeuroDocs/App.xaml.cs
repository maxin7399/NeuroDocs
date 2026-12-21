using System.Windows;

namespace NeuroDocs
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        public App()
        {
            // Shift + rueda del mouse mueve hacia los lados en toda la app (tablas anchas, listados).
            Vistas.DesplazamientoSuave.ActivarShiftHorizontal();
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // Grafito es oscuro: los controles estándar (cuadros de texto, listas, combos) también.
            if (Temas.Tema.Oscuro) ThemeMode = ThemeMode.Dark;
            base.OnStartup(e);
        }
    }

}

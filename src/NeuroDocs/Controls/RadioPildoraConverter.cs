using System.Globalization;
using System.Windows;
using System.Windows.Data;
using NeuroDocs.Temas;

namespace NeuroDocs.Controls;

/// <summary>
/// Radio de esquina = mitad de la altura: forma de píldora real.
/// (Un radio mayor, como 999, hace que WPF deforme el borde en un óvalo.)
/// Los temas sobrios (todos menos la lavanda) usan esquinas apenas redondeadas.
/// </summary>
public sealed class RadioPildoraConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is double alto && alto > 0 ? new CornerRadius(Tema.ConBrillo ? alto / 2 : Math.Min(alto / 2, 6)) : new CornerRadius(0);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

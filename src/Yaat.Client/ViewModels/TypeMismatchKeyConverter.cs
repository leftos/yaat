using System.Globalization;
using Avalonia.Data.Converters;
using Yaat.Client.Theming;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Palette key that paints the Aircraft List's filed-type marker in the warning color when the aircraft is physically a
/// different type than its flight plan files (<see cref="Yaat.Client.Models.AircraftModel.HasFiledTypeMismatch"/>), and
/// null otherwise, which leaves the inherited foreground alone. Bind it through <c>ThemeBrush</c>.
/// </summary>
public class TypeMismatchKeyConverter : IValueConverter
{
    public static readonly TypeMismatchKeyConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? ThemeKeys.Warning : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

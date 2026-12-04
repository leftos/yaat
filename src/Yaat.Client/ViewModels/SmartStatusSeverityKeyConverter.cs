using System.Globalization;
using Avalonia.Data.Converters;
using Yaat.Client.Theming;
using Yaat.Sim;

namespace Yaat.Client.ViewModels;

/// <summary>Palette key for an aircraft's smart-status severity. Bind it through <c>ThemeBrush</c> so the color follows the theme.</summary>
public class SmartStatusSeverityKeyConverter : IValueConverter
{
    public static readonly SmartStatusSeverityKeyConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            AircraftStatusSeverity.Warning => ThemeKeys.Warning,
            AircraftStatusSeverity.Critical => ThemeKeys.Danger,
            _ => ThemeKeys.Text,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

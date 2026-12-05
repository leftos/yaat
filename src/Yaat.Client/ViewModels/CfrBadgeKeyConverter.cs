using System.Globalization;
using Avalonia.Data.Converters;
using Yaat.Client.Theming;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Palette key for the Info-column CFR release-window badge: warning while active, danger once expired. Bind it through
/// <c>ThemeBrush</c> so the color follows the theme.
/// </summary>
public class CfrBadgeKeyConverter : IValueConverter
{
    public static readonly CfrBadgeKeyConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? ThemeKeys.Danger : ThemeKeys.Warning;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

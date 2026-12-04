using System.Globalization;
using Avalonia.Data.Converters;
using Yaat.Client.Services;
using Yaat.Client.Theming;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Palette brush for a suggestion's kind, looked up under the current theme each time a row binds. Suggestion rows are
/// built each time the popup opens, so a theme switch shows on the next open; a switch while one is open keeps the
/// old colors until then (the command input binds this converter, so it cannot take a theme key).
/// </summary>
public class SuggestionKindColorConverter : IValueConverter
{
    public static readonly SuggestionKindColorConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value switch
        {
            SuggestionKind.RouteFix => ThemeBrush.Resolve(ThemeKeys.Success),
            SuggestionKind.Macro => ThemeBrush.Resolve(ThemeKeys.Warning),
            _ => ThemeBrush.Resolve(ThemeKeys.Text),
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

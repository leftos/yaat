using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;

namespace Yaat.Client.UI.Tests.Helpers;

/// <summary>The color a palette key (<c>ThemeKeys</c>) resolves to, for asserting a themed brush.</summary>
internal static class PaletteColor
{
    /// <summary>The color <paramref name="key"/> resolves to in <paramref name="variant"/>, the app's present variant when null.</summary>
    public static Color Of(string key, ThemeVariant? variant = null)
    {
        Application app = Application.Current!;
        Assert.True(app.TryGetResource(key, variant ?? app.ActualThemeVariant, out object? value), $"{key} is not a resource");
        return Assert.IsType<ISolidColorBrush>(value, exactMatch: false).Color;
    }

    /// <summary>The color of <paramref name="brush"/>, which must be a solid brush.</summary>
    public static Color Of(IBrush? brush) => Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;
}

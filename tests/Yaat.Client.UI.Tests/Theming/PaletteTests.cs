using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;
using Yaat.Client.Theming;

namespace Yaat.Client.UI.Tests.Theming;

public class PaletteTests
{
    private static readonly ThemeVariant[] Variants = [ThemeVariant.Dark, ThemeVariant.Light];

    private static IEnumerable<string> AllKeys() =>
        typeof(ThemeKeys)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(ThemeKeys.RadarMenuClass))
            .Select(f => (string)f.GetRawConstantValue()!);

    private static Color Brush(string key, ThemeVariant variant)
    {
        Assert.True(Application.Current!.TryGetResource(key, variant, out object? v), $"{key} missing in {variant}");
        return Assert.IsAssignableFrom<ISolidColorBrush>(v).Color;
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte b)
        {
            double s = b / 255.0;
            return (s <= 0.03928) ? (s / 12.92) : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return (0.2126 * Lin(c.R)) + (0.7152 * Lin(c.G)) + (0.0722 * Lin(c.B));
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    [AvaloniaFact]
    public void EveryKey_ResolvesInBothVariants()
    {
        List<string> keys = [.. AllKeys()];
        Assert.NotEmpty(keys);
        foreach (string key in keys)
        {
            foreach (ThemeVariant variant in Variants)
            {
                Assert.True(Application.Current!.TryGetResource(key, variant, out object? v), $"{key} missing in {variant}");
                Assert.IsAssignableFrom<ISolidColorBrush>(v);
            }
        }
    }

    [AvaloniaFact]
    public void TextOnSurface_MeetsContrast()
    {
        foreach (ThemeVariant variant in Variants)
        {
            Color surface = Brush(ThemeKeys.Surface, variant);
            Assert.True(Contrast(Brush(ThemeKeys.Text, variant), surface) >= 4.5, $"Text on Surface, {variant}");
            Assert.True(Contrast(Brush(ThemeKeys.Text, variant), Brush(ThemeKeys.SurfaceRaised, variant)) >= 4.5, $"Text on Raised, {variant}");
            Assert.True(Contrast(Brush(ThemeKeys.TextSubtle, variant), surface) >= 4.5, $"Subtle on Surface, {variant}");
            Assert.True(Contrast(Brush(ThemeKeys.Accent, variant), surface) >= 3.0, $"Accent on Surface, {variant}");
        }
    }

    [AvaloniaFact]
    public void GlyphFamilies_ReadOnSurface_AndKeepTheirDarkHues()
    {
        string[] families = [ThemeKeys.GlyphTower, ThemeKeys.GlyphGround, ThemeKeys.GlyphFlight, ThemeKeys.GlyphPattern, ThemeKeys.GlyphScopeAndSim];
        foreach (ThemeVariant variant in Variants)
        {
            Color surface = Brush(ThemeKeys.Surface, variant);
            foreach (string key in families)
            {
                Assert.True(Contrast(Brush(key, variant), surface) >= 3.0, $"{key} on Surface, {variant}");
            }
        }

        string[] dark = ["#FFC062", "#6EE0CE", "#A8CAFF", "#DDBDFF", "#DCE2E8"];
        for (int i = 0; i < families.Length; i++)
        {
            Assert.Equal(Color.Parse(dark[i]), Brush(families[i], ThemeVariant.Dark));
        }
    }

    [AvaloniaFact]
    public void PanelPartKeys_KeepTheirDarkLiterals_AndReadInLight()
    {
        (string Key, string Dark)[] parts =
        [
            (ThemeKeys.AltitudeValue, "#E4E7EB"),
            (ThemeKeys.AltitudeGreyed, "#7D838B"),
            (ThemeKeys.Mva, "#E0A84A"),
            (ThemeKeys.LitText, "#FFFFFF"),
            (ThemeKeys.ChipLine, "#33383F"),
            (ThemeKeys.VerbCode, "#9AA3AD"),
            (ThemeKeys.PlainGlyph, "#CCCCCC"),
        ];
        foreach ((string key, string dark) in parts)
        {
            Assert.Equal(Color.Parse(dark), Brush(key, ThemeVariant.Dark));
        }

        // Text keys read on Surface in Light; the greyed value and MVA at the 3.0 of large or secondary text.
        Color surface = Brush(ThemeKeys.Surface, ThemeVariant.Light);
        foreach (string key in new[] { ThemeKeys.AltitudeValue, ThemeKeys.VerbCode, ThemeKeys.PlainGlyph })
        {
            Assert.True(Contrast(Brush(key, ThemeVariant.Light), surface) >= 4.5, $"{key} on Surface, Light");
        }
        foreach (string key in new[] { ThemeKeys.AltitudeGreyed, ThemeKeys.Mva })
        {
            Assert.True(Contrast(Brush(key, ThemeVariant.Light), surface) >= 3.0, $"{key} on Surface, Light");
            Assert.True(Contrast(Brush(key, ThemeVariant.Dark), Brush(ThemeKeys.Surface, ThemeVariant.Dark)) >= 3.0, $"{key} on Surface, Dark");
        }

        // Lit text sits on the lit fill.
        foreach (ThemeVariant variant in Variants)
        {
            Assert.True(
                Contrast(Brush(ThemeKeys.LitText, variant), Brush(ThemeKeys.ToggleOnFill, variant)) >= 4.5,
                $"LitText on ToggleOnFill, {variant}"
            );
        }
    }

    [AvaloniaFact]
    public void StripWell_PointerOver_DiffersFromLatched_InBothVariants()
    {
        foreach (ThemeVariant variant in Variants)
        {
            Color hover = Brush(Yaat.Client.ContextMenus.QuickCommandStrip.WellPointerOverKey, variant);
            Assert.NotEqual(Brush(Yaat.Client.ContextMenus.QuickCommandStrip.StickyKey, variant), hover);
            Assert.NotEqual(Brush(Yaat.Client.ContextMenus.QuickCommandStrip.WellKey, variant), hover);
            Assert.NotEqual(
                Brush(Yaat.Client.ContextMenus.QuickCommandStrip.StickyKey, variant),
                Brush(Yaat.Client.ContextMenus.QuickCommandStrip.WellPressedKey, variant)
            );
        }
    }

    [AvaloniaFact]
    public void DarkBrushes_MatchSpecAndPreviousGridValues()
    {
        Assert.Equal(Color.Parse("#9DA3AD"), Brush(ThemeKeys.TextSubtle, ThemeVariant.Dark));
        Assert.Equal(Color.Parse("#1AFFFFFF"), Brush(ThemeKeys.DataGridAlternateRow, ThemeVariant.Dark));
        Assert.Equal(Color.Parse("#2D5B86"), Brush(ThemeKeys.DataGridSelectedRow, ThemeVariant.Dark));
        Assert.Equal(Color.Parse("#356CA5"), Brush(ThemeKeys.DataGridSelectedRowHover, ThemeVariant.Dark));
    }

    [AvaloniaFact]
    public void ThemeBind_FollowsVariantAndPinnedScope()
    {
        Application app = Application.Current!;
        ThemeVariant? original = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var free = new Border();
            var pinnedBorder = new Border();
            var scope = new ThemeVariantScope { RequestedThemeVariant = ThemeVariant.Light, Child = pinnedBorder };
            var window = new Window { Content = new StackPanel { Children = { free, scope } } };
            window.Show();

            ThemeBind.Brush(free, Border.BackgroundProperty, ThemeKeys.Surface);
            ThemeBind.Brush(pinnedBorder, Border.BackgroundProperty, ThemeKeys.Surface);

            Assert.Equal(Brush(ThemeKeys.Surface, ThemeVariant.Dark), ((ISolidColorBrush)free.Background!).Color);
            Assert.Equal(Brush(ThemeKeys.Surface, ThemeVariant.Light), ((ISolidColorBrush)pinnedBorder.Background!).Color);

            app.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal(Brush(ThemeKeys.Surface, ThemeVariant.Light), ((ISolidColorBrush)free.Background!).Color);
            window.Close();
        }
        finally
        {
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public void ThemeBind_BeforeAttach_ResolvesOnAttachAndFollowsVariant()
    {
        Application app = Application.Current!;
        ThemeVariant? original = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var item = new Border();
            ThemeBind.Brush(item, Border.BackgroundProperty, ThemeKeys.Surface);
            ThemeBind.Double(item, Border.OpacityProperty, "UiFontSize");

            var window = new Window { Content = item };
            window.Show();

            Assert.Equal(Brush(ThemeKeys.Surface, ThemeVariant.Dark), ((ISolidColorBrush)item.Background!).Color);
            Assert.Equal(12, item.Opacity);

            app.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal(Brush(ThemeKeys.Surface, ThemeVariant.Light), ((ISolidColorBrush)item.Background!).Color);
            window.Close();
        }
        finally
        {
            app.RequestedThemeVariant = original;
        }
    }
}

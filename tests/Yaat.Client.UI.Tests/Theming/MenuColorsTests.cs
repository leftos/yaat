using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Theming;
using Yaat.Client.UI.Tests.Helpers;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>The context menus' palette bindings (<see cref="MenuColors"/>) follow the variant live and can be repainted.</summary>
public class MenuColorsTests
{
    [AvaloniaFact]
    public void Paint_Again_ReplacesTheEarlierBinding()
    {
        Application app = Application.Current!;
        ThemeVariant? original = app.RequestedThemeVariant;
        var window = new Window();
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var border = new Border();
            window.Content = border;
            window.Show();

            border.Paint(Border.BackgroundProperty, ThemeKeys.NowFill);
            Assert.Equal(PaletteColor.Of(ThemeKeys.NowFill, ThemeVariant.Dark), PaletteColor.Of(border.Background));

            border.Paint(Border.BackgroundProperty, null);
            app.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal(Colors.Transparent, PaletteColor.Of(border.Background));

            border.Paint(Border.BackgroundProperty, ThemeKeys.Danger);
            Assert.Equal(PaletteColor.Of(ThemeKeys.Danger, ThemeVariant.Light), PaletteColor.Of(border.Background));
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }

    [AvaloniaFact]
    public void SetterValue_MissingKey_Throws()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => MenuColors.SetterValue("YaatNoSuchBrush"));
        Assert.Contains("YaatNoSuchBrush", error.Message);
    }

    [AvaloniaFact]
    public void Paint_PaintFaded_AndThemedResource_MissingKey_Throw()
    {
        var border = new Border();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => border.Paint(Border.BackgroundProperty, "YaatNoSuchBrush"));
        Assert.Contains("YaatNoSuchBrush", error.Message);
        Assert.Throws<InvalidOperationException>(() => border.PaintFaded(Border.BackgroundProperty, "YaatNoSuchBrush", 0.5));
        Assert.Throws<InvalidOperationException>(() => border.SetThemedResource("ButtonBackground", "YaatNoSuchBrush"));
    }

    [AvaloniaFact]
    public void RoseLook_MissingPaletteKey_Throws_AndAMissingOverrideFallsBack()
    {
        var rose = new Border();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => RoseLook.Resolve(rose, "YaatNoSuchBrush"));
        Assert.Contains("YaatNoSuchBrush", error.Message);
        Assert.Equal(PaletteColor.Of(ThemeKeys.Text), RoseLook.Resolve(rose, "YaatNoSuchOverride", ThemeKeys.Text).Color);
    }

    [AvaloniaFact]
    public void ThemedResource_FollowsTheVariant_AndCanBeRemoved()
    {
        Application app = Application.Current!;
        ThemeVariant? original = app.RequestedThemeVariant;
        var window = new Window();
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            var button = new Button();
            window.Content = button;
            window.Show();

            button.SetThemedResource("ButtonBackgroundPointerOver", ThemeKeys.Hover);
            ISolidColorBrush brush = Assert.IsType<ISolidColorBrush>(button.Resources["ButtonBackgroundPointerOver"], exactMatch: false);
            Assert.Equal(PaletteColor.Of(ThemeKeys.Hover, ThemeVariant.Dark), brush.Color);

            app.RequestedThemeVariant = ThemeVariant.Light;
            Assert.Equal(PaletteColor.Of(ThemeKeys.Hover, ThemeVariant.Light), brush.Color);

            button.RemoveThemedResource("ButtonBackgroundPointerOver");
            Assert.False(button.Resources.ContainsKey("ButtonBackgroundPointerOver"));
        }
        finally
        {
            window.Close();
            app.RequestedThemeVariant = original;
        }
    }
}

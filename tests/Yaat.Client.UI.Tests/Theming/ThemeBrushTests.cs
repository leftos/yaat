using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.Theming;

public class ThemeBrushTests
{
    [AvaloniaFact]
    public void KeyedBrushes_FollowTheThemeOnEveryTarget()
    {
        var text = new TextBlock();
        var button = new Button();
        var border = new Border();
        var path = new Avalonia.Controls.Shapes.Path();
        ThemeBrush.SetForegroundKey(text, ThemeKeys.Danger);
        ThemeBrush.SetForegroundKey(button, ThemeKeys.Danger);
        ThemeBrush.SetBorderBrushKey(border, ThemeKeys.Danger);
        ThemeBrush.SetBackgroundKey(border, ThemeKeys.Danger);
        ThemeBrush.SetStrokeKey(path, ThemeKeys.Danger);
        ThemeBrush.SetFillKey(path, ThemeKeys.Danger);
        var window = new Window { Content = new StackPanel { Children = { text, button, border, path } } };
        try
        {
            window.Show();
            App.ApplyTheme(AppThemeMode.Dark);
            var dark = Color.Parse("#E08A8A");
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(text.Foreground, exactMatch: false).Color);
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(button.Foreground, exactMatch: false).Color);
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(border.BorderBrush, exactMatch: false).Color);
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(border.Background, exactMatch: false).Color);
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(path.Stroke, exactMatch: false).Color);
            Assert.Equal(dark, Assert.IsType<ISolidColorBrush>(path.Fill, exactMatch: false).Color);

            App.ApplyTheme(AppThemeMode.Light);
            var light = Color.Parse("#C62828");
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(text.Foreground, exactMatch: false).Color);
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(button.Foreground, exactMatch: false).Color);
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(border.BorderBrush, exactMatch: false).Color);
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(border.Background, exactMatch: false).Color);
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(path.Stroke, exactMatch: false).Color);
            Assert.Equal(light, Assert.IsType<ISolidColorBrush>(path.Fill, exactMatch: false).Color);

            ThemeBrush.SetForegroundKey(text, null);
            Assert.NotEqual(light, Assert.IsType<ISolidColorBrush>(text.Foreground, exactMatch: false).Color);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Resolve_MissingKey_Throws()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => ThemeBrush.Resolve("YaatNoSuchBrush"));
        Assert.Contains("YaatNoSuchBrush", error.Message);
    }

    [Fact]
    public void KeyConverters_PickSemanticKeys()
    {
        Assert.Equal(
            ThemeKeys.Danger,
            CfrBadgeKeyConverter.Instance.Convert(true, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture)
        );
        Assert.Equal(
            ThemeKeys.Warning,
            CfrBadgeKeyConverter.Instance.Convert(false, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture)
        );
        Assert.Equal(
            ThemeKeys.Warning,
            TypeMismatchKeyConverter.Instance.Convert(true, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture)
        );
        Assert.Null(TypeMismatchKeyConverter.Instance.Convert(false, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture));
    }
}

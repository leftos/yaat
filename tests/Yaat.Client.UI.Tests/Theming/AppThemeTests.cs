using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.Theming;

public class AppThemeTests
{
    [AvaloniaFact]
    public void ApplyTheme_SetsRequestedVariant()
    {
        try
        {
            App.ApplyTheme(AppThemeMode.Light);
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
            App.ApplyTheme(AppThemeMode.System);
            Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);
            App.ApplyTheme(AppThemeMode.Dark);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }

    [AvaloniaFact]
    public void OpenWindow_RecolorsOnSwitch()
    {
        var window = new Window();
        ThemeBind.Brush(window, TemplatedControl.BackgroundProperty, ThemeKeys.WindowBackground);
        try
        {
            window.Show();
            App.ApplyTheme(AppThemeMode.Light);
            Assert.Equal(Color.Parse("#F4F5F7"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
            App.ApplyTheme(AppThemeMode.Dark);
            Assert.Equal(Color.Parse("#1C1D20"), Assert.IsAssignableFrom<ISolidColorBrush>(window.Background).Color);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
            window.Close();
        }
    }

    [AvaloniaFact]
    public void SettingsThemeChange_PreviewsAndReverts()
    {
        try
        {
            var prefs = new UserPreferences();
            var settings = new SettingsViewModel(prefs);
            Assert.Equal((int)AppThemeMode.Dark, settings.SelectedAppThemeIndex);

            // The same hook MainWindow wires: a visual change previews the staged theme.
            settings.VisualSettingsChanged += () => App.ApplyTheme((AppThemeMode)settings.SelectedAppThemeIndex);

            settings.SelectedAppThemeIndex = (int)AppThemeMode.Light;
            Assert.Equal(ThemeVariant.Light, Application.Current!.RequestedThemeVariant);
            Assert.Equal(AppThemeMode.Dark, prefs.AppTheme);

            // Cancel restores the saved preference.
            App.ApplyTheme(prefs.AppTheme);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
        }
        finally
        {
            App.ApplyTheme(AppThemeMode.Dark);
        }
    }
}

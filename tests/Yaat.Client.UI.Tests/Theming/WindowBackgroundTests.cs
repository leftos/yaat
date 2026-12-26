using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// Pop-out windows and dialogs that set no background of their own take the palette's window background, a dark gray
/// in Dark and a light gray in Light, instead of Fluent's pure black or white.
/// </summary>
public class WindowBackgroundTests
{
    public static TheoryData<string> Windows => ["Settings", "Connect", "About"];

    [AvaloniaTheory]
    [MemberData(nameof(Windows))]
    public void Window_UsesPaletteBackground_InBothThemes(string which)
    {
        Window window = which switch
        {
            "Settings" => new SettingsWindow(),
            "Connect" => new ConnectWindow(),
            _ => new AboutWindow(),
        };
        window.ShowAndRunLayout();
        try
        {
            Assert.Equal(Color.Parse("#1C1D20"), Assert.IsType<ISolidColorBrush>(window.Background, exactMatch: false).Color);

            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Equal(Color.Parse("#F4F5F7"), Assert.IsType<ISolidColorBrush>(window.Background, exactMatch: false).Color);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    }
}

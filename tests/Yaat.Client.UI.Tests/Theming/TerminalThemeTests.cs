using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Theming;

/// <summary>
/// The terminal switches with the app theme: the console background and the filter toggles' kind colors follow it,
/// and a color the operator customized stays as set.
/// </summary>
public class TerminalThemeTests
{
    [AvaloniaFact]
    public void Terminal_RecolorsOnThemeSwitch_AndKeepsCustomColors()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.Preferences.SetTerminalColors(TerminalColorScheme.Default with { Chat = "#FF00FF" });
        var view = new TerminalPanelView();
        var window = new Window
        {
            Width = 900,
            Height = 300,
            Content = view,
            DataContext = vm,
        };
        window.ShowAndRunLayout();
        try
        {
            TextEditor editor = view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "TerminalEditor");
            ToggleButton cmd = Toggle(view, "CmdToggle");
            ToggleButton chat = Toggle(view, "ChatToggle");

            Assert.Equal(Color.Parse("#16171A"), ((ISolidColorBrush)editor.Background!).Color);
            Assert.Equal(Color.Parse("#FFFFFF"), ((ISolidColorBrush)cmd.Foreground!).Color);

            Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
            HeadlessWindowExtensions.PumpDispatcher();

            Assert.Equal(Color.Parse("#FFFFFF"), ((ISolidColorBrush)editor.Background!).Color);
            Assert.Equal(Color.Parse("#1B1C1E"), ((ISolidColorBrush)cmd.Foreground!).Color);
            Assert.Equal(Color.Parse("#FF00FF"), ((ISolidColorBrush)chat.Foreground!).Color);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    }

    private static ToggleButton Toggle(TerminalPanelView view, string name) =>
        view.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == name);
}

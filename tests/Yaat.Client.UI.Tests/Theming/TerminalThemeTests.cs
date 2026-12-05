using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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

    [AvaloniaFact]
    public void AllChips_ReadWhenOn_InBothThemes()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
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
            foreach (ThemeVariant variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Application.Current!.RequestedThemeVariant = variant;
                foreach (string name in AllChips)
                {
                    ToggleButton chip = Toggle(view, name);
                    chip.IsChecked = true;
                    HeadlessWindowExtensions.PumpDispatcher();
                    ContentPresenter presenter = chip.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
                    double ratio = Contrast(PaletteColor.Of(chip.Foreground), PaletteColor.Of(presenter.Background));
                    Assert.True(ratio >= 4.5, $"{name} on, {variant}: {ratio:F2}:1");
                }
            }
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    }

    private static readonly string[] AllChips =
    [
        "CmdToggle",
        "RspToggle",
        "SysToggle",
        "SayToggle",
        "WrnToggle",
        "ErrToggle",
        "ChatToggle",
        "TdlsToggle",
        "StripToggle",
    ];

    /// <summary>The WCAG contrast ratio of two opaque colors.</summary>
    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a);
        double lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c) => (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));

    private static double Linear(byte channel)
    {
        double s = channel / 255.0;
        return (s <= 0.03928) ? (s / 12.92) : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static ToggleButton Toggle(TerminalPanelView view, string name) =>
        view.GetVisualDescendants().OfType<ToggleButton>().Single(t => t.Name == name);
}

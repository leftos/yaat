using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Xunit;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The bottom of the main window has room to breathe: the command row sits clear of the status bar and the window
/// edge, the terminal is one framed panel, and its filter toggles share one chip size.
/// </summary>
public class BottomAreaLayoutTests
{
    [AvaloniaFact(Timeout = 60_000)]
    public void CommandRow_HasBottomGap_AndTheAreaIsInset()
    {
        (MainWindow main, MainViewModel _) = MainWindowHost.Boot();
        try
        {
            CommandInputView input = Named<CommandInputView>(main, "CommandInputView");
            Border status = Named<Border>(main, "StatusBar");
            StackPanel area = Named<StackPanel>(main, "BottomArea");

            Point inputBottom = input.TranslatePoint(new Point(0, input.Bounds.Height), main)!.Value;
            Point statusTop = status.TranslatePoint(new Point(0, 0), main)!.Value;
            Assert.True(statusTop.Y - inputBottom.Y >= 8 - 0.5, $"command row ends {statusTop.Y - inputBottom.Y:F1}px above the status bar");

            Point areaOrigin = area.TranslatePoint(new Point(0, 0), main)!.Value;
            Assert.Equal(8, areaOrigin.X, 0.5);
            Assert.True(main.ClientSize.Height - (areaOrigin.Y + area.Bounds.Height) >= 8 - 0.5, "bottom area touches the window edge");
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void TerminalChips_ShareOneSize()
    {
        (MainWindow main, MainViewModel _) = MainWindowHost.Boot();
        try
        {
            TerminalPanelView terminal = main.GetVisualDescendants().OfType<TerminalPanelView>().First(t => t.IsVisible);
            ToggleButton[] chips = [.. terminal.GetVisualDescendants().OfType<ToggleButton>().Where(t => t.Name?.EndsWith("Toggle") == true)];

            Assert.Equal(9, chips.Length);
            Assert.All(chips, c => Assert.Contains("terminal-chip", c.Classes));
            Assert.Single(chips.Select(c => Math.Round(c.Bounds.Height, 1)).Distinct());
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void TerminalPanel_IsFramed()
    {
        (MainWindow main, MainViewModel _) = MainWindowHost.Boot();
        try
        {
            TerminalPanelView terminal = main.GetVisualDescendants().OfType<TerminalPanelView>().First(t => t.IsVisible);
            Border frame = Assert.IsType<Border>(terminal.Content);

            Assert.Equal(new CornerRadius(6), frame.CornerRadius);
            Assert.Equal(new Thickness(1), frame.BorderThickness);
            Assert.True(frame.ClipToBounds);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    [AvaloniaFact(Timeout = 60_000)]
    public void MainWindow_UsesPaletteBackground_NotFluentBlack()
    {
        (MainWindow main, MainViewModel _) = MainWindowHost.Boot();
        try
        {
            Assert.Equal(Color.Parse("#1C1D20"), Assert.IsAssignableFrom<ISolidColorBrush>(main.Background).Color);
        }
        finally
        {
            MainWindowHost.CloseAll(main);
        }
    }

    private static T Named<T>(Control root, string name)
        where T : Control => root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);
}

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// Recorded lines that playback reaches are inserted into the terminal document where a rebuild would put them, so the
/// document after a reveal reads the same as after a rebuild and nothing jumps.
/// </summary>
public class TerminalPanelRevealTests
{
    private static readonly DateTime Wall = new(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc);

    [AvaloniaFact]
    public void RevealedLine_IsInsertedAboveLaterLiveLines_AsARebuildWouldPlaceIt()
    {
        var vm = new MainViewModel(new FakeFilePickerService()) { ShowSystemEntries = true, TerminalSearchText = "" };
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
            vm.RepopulateTerminalFromRecording([Broadcast("at zero", 0), Broadcast("at sixty", 60), Broadcast("at ninety", 90)]);
            vm.AddSystemEntry("Recording loaded");
            Dispatcher.UIThread.RunJobs();

            vm.ScenarioElapsedSeconds = 60;
            Dispatcher.UIThread.RunJobs();
            string revealed = Editor(view).Document.Text;
            string rebuiltAtSixty = AsRebuilt(vm, 60);
            vm.ScenarioElapsedSeconds = 95;
            Dispatcher.UIThread.RunJobs();
            string revealedTwice = Editor(view).Document.Text;

            Assert.Equal(rebuiltAtSixty, revealed);
            Assert.Equal(AsRebuilt(vm, 95), revealedTwice);
            Assert.EndsWith("Recording loaded", revealedTwice, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The text <c>RebuildDocument</c> writes for the view model's lines shown at <paramref name="position"/>.</summary>
    private static string AsRebuilt(MainViewModel vm, double position)
    {
        Assert.Equal(position, vm.ScenarioElapsedSeconds);
        return string.Join('\n', vm.GetFilteredTerminalEntries().Select(e => TerminalPanelView.FormatEntry(e, vm.TerminalTimestampMode)));
    }

    private static TextEditor Editor(TerminalPanelView view) =>
        view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "TerminalEditor");

    private static TerminalBroadcastDto Broadcast(string message, double elapsedSeconds) =>
        new("", "System", "", message, Wall.AddSeconds(elapsedSeconds), elapsedSeconds, PilotKind: null, Voiced: false, Frequency: null);
}

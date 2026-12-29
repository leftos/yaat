using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The two lines under an AI controller's command: what it says (kind <c>ControllerSay</c>, with the SAY chip) and why (kind
/// <c>Why</c>, with a chip of its own), and what they do with the filter, the clipboard, the bubbles and the preferences.
/// </summary>
public class TerminalAiLinesTests
{
    private const string Words = "Southwest 919, Oakland Ground, pushback onto TE approved";
    private const string Reason = "way out clear, onto TE";
    private static readonly string Indent = new(' ', 20);
    private static readonly DateTime Wall = new(2026, 3, 21, 10, 31, 9, DateTimeKind.Local);

    [Fact]
    public void Words_ReadAsASayLineWithTheInitials() =>
        Assert.Equal(
            $"10:31:09  SAY   AI  SWA919  {Words}",
            TerminalPanelView.FormatEntry(Entry("ControllerSay", Words), TerminalTimestampMode.WallClock)
        );

    [Theory]
    [InlineData(TerminalTimestampMode.WallClock)]
    [InlineData(TerminalTimestampMode.SimElapsed)]
    [InlineData(TerminalTimestampMode.Both)]
    public void AReason_IsItsTextAloneUnderTheMessageColumn(TerminalTimestampMode mode) =>
        Assert.Equal(Indent + Reason, TerminalPanelView.FormatEntry(Entry("Why", Reason), mode));

    [Theory]
    [InlineData("ControllerSay", TerminalEntryKind.ControllerSay)]
    [InlineData("Why", TerminalEntryKind.Why)]
    [InlineData("SayPosition", TerminalEntryKind.Say)]
    [InlineData("SomethingNewer", TerminalEntryKind.System)]
    public void AWireKind_MapsToItsChannel(string wire, TerminalEntryKind expected) => Assert.Equal(expected, Entry(wire, "text").Kind);

    [Fact]
    public void DefaultColors_AreTheControllersBlueAndTheSubtleText()
    {
        Assert.Equal("#60A5FA", TerminalColorScheme.Default.For(TerminalEntryKind.ControllerSay));
        Assert.Equal("#9DA3AD", TerminalColorScheme.Default.For(TerminalEntryKind.Why));
        Assert.Equal(TerminalColorScheme.LightDefault.ControllerSay, TerminalColorScheme.Default.ForTheme(isDark: false).ControllerSay);
        Assert.Equal(TerminalColorScheme.LightDefault.Why, TerminalColorScheme.Default.ForTheme(isDark: false).Why);
    }

    [AvaloniaTheory]
    [InlineData(true, true, "CMD,SAY,SAY AI,why")]
    [InlineData(true, false, "CMD,SAY,SAY AI")]
    [InlineData(false, true, "CMD,why")]
    [InlineData(false, false, "CMD")]
    public async Task TheSayAndWhyChips_HideTheirLines(bool say, bool why, string expected)
    {
        await using Terminal terminal = await Terminal.ShowAsync();

        terminal.Vm.ShowSayEntries = say;
        terminal.Vm.ShowWhyEntries = why;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(expected, string.Join(',', terminal.Lines().Select(Name)));
    }

    [AvaloniaFact]
    public async Task TheWhyChip_IsBeforeCmd_AndShiftClickSolosIt()
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        List<ToggleButton> chips = [.. terminal.View.GetVisualDescendants().OfType<ToggleButton>().Where(b => b.Classes.Contains("terminal-chip"))];
        Assert.Equal(["Why", "CMD"], chips.Take(2).Select(b => b.Content));
        Assert.True(chips[0].IsChecked);

        ShiftClick(terminal.Window, chips[0]);
        Assert.Equal([Indent + Reason], terminal.Lines());

        ShiftClick(terminal.Window, chips[0]);
        Assert.Equal(4, terminal.Lines().Length);
    }

    [AvaloniaFact]
    public async Task HiddenReasons_StayHiddenAfterARestart()
    {
        await using (Terminal terminal = await Terminal.ShowAsync())
        {
            terminal.Vm.ShowWhyEntries = false;
        }

        var restarted = new MainViewModel(new FakeFilePickerService());

        Assert.False(restarted.ShowWhyEntries);
        Assert.True(restarted.ShowSayEntries);
    }

    [AvaloniaTheory]
    [InlineData("PUSH TE", "CMD,why")]
    [InlineData("SWA919", "CMD,SAY,SAY AI,why")]
    [InlineData("way out", "")]
    [InlineData("Southwest", "SAY AI")]
    public async Task TheFilter_KeepsAReasonExactlyWithTheCommandAboveIt(string filter, string expected)
    {
        await using Terminal terminal = await Terminal.ShowAsync();

        terminal.Vm.TerminalSearchText = filter;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(expected, string.Join(',', terminal.Lines().Where(line => line.Length > 0).Select(Name)));
    }

    [AvaloniaFact]
    public async Task TheFilter_JudgesAReasonThatArrivesByItsOwnAircraftsCommand()
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        terminal.Vm.TerminalSearchText = "HAL47";

        terminal.Add("Command", "HAL47", "HP");
        terminal.Add("Why", "HAL47", "traffic ahead");
        terminal.Add("Why", "SWA919", "another's");

        Assert.Equal(["CMD", "why"], terminal.Lines().Select(Name));
        Assert.EndsWith("traffic ahead", terminal.Lines()[^1], StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopyingAReason_CopiesItsText(bool selected)
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        int line = terminal.Lines().Length;
        SelectLines(terminal.Editor, line, line, selected);

        Assert.Equal([Reason], terminal.PressCopy());
    }

    [AvaloniaFact]
    public async Task CopyingACommandWithItsReason_KeepsTheCommandAsShown()
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        string[] lines = terminal.Lines();
        SelectLines(terminal.Editor, lines.Length - 1, lines.Length, selected: true);

        Assert.Equal([$"{lines[^2]}{Environment.NewLine}{Reason}"], terminal.PressCopy());
    }

    [AvaloniaFact]
    public async Task NeitherLine_MakesASoundOrABubble()
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        foreach (TerminalEntryKind kind in new[] { TerminalEntryKind.ControllerSay, TerminalEntryKind.Why })
        {
            Assert.Null(SoundCueRules.Decide(kind, isHistory: false, visible: true, spokenAloud: false, new SoundCueSettings(true, true)));
            Assert.Null(AircraftSpeechBubble.TryBuild(true, true, false, kind, "text", 1.0, false, DateTime.UtcNow));
        }
    }

    [AvaloniaFact]
    public async Task EachLine_HasItsColor()
    {
        await using Terminal terminal = await Terminal.ShowAsync();
        terminal.Editor.TextArea.TextView.EnsureVisualLines();

        Assert.Equal(["#ffffffff", "#ff32cd32", "#ff60a5fa", "#ff9da3ad"], Enumerable.Range(1, 4).Select(line => ColorOf(terminal.Editor, line)));
    }

    private static string ColorOf(TextEditor editor, int line) =>
        editor.TextArea.TextView.GetVisualLine(line)!.Elements[^1].TextRunProperties.ForegroundBrush is ISolidColorBrush brush
            ? brush.Color.ToString().ToLowerInvariant() switch
            {
                "white" => "#ffffffff",
                "limegreen" => "#ff32cd32",
                var hex => hex,
            }
            : "none";

    /// <summary>A line's channel as a reader tells it: the tag, "SAY AI" for the controller's words, "why" for a reason.</summary>
    private static string Name(string line)
    {
        if (line.StartsWith(Indent, StringComparison.Ordinal))
        {
            return "why";
        }

        string tag = line.Substring(10, 4).Trim();
        return ((tag == "SAY") && line.Contains("  AI  ", StringComparison.Ordinal)) ? "SAY AI" : tag;
    }

    private static void SelectLines(TextEditor editor, int first, int last, bool selected)
    {
        int start = editor.Document.GetLineByNumber(first).Offset;
        editor.CaretOffset = start;
        if (selected)
        {
            editor.Select(start, editor.Document.GetLineByNumber(last).EndOffset - start);
        }
    }

    private static void ShiftClick(Window window, Control control)
    {
        Point center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left, RawInputModifiers.Shift);
        window.MouseUp(center, MouseButton.Left, RawInputModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
    }

    private static TerminalEntry Entry(string kind, string message) =>
        MainViewModel.TerminalEntryFromBroadcast(Broadcast("AI", kind, "SWA919", message), isHistory: false);

    private static TerminalBroadcastDto Broadcast(string initials, string kind, string callsign, string message) =>
        new(initials, kind, callsign, message, Wall.ToUniversalTime(), 69, PilotKind: null, Voiced: false, Frequency: null);

    /// <summary>A shown terminal holding a push: AB's nothing, the pilot's request, the command, its words and its reason.</summary>
    private sealed class Terminal : IAsyncDisposable
    {
        private readonly List<string> _copied = [];

        private Terminal(MainViewModel vm)
        {
            Vm = vm;
            View = new TerminalPanelView
            {
                ClipboardWriter = text =>
                {
                    _copied.Add(text);
                    return Task.CompletedTask;
                },
            };
            Window = new Window
            {
                Width = 1100,
                Height = 300,
                Content = View,
                DataContext = vm,
            };
        }

        public MainViewModel Vm { get; }

        public TerminalPanelView View { get; }

        public Window Window { get; }

        public TextEditor Editor => View.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "TerminalEditor");

        public static async Task<Terminal> ShowAsync()
        {
            var vm = new MainViewModel(new FakeFilePickerService());
            await HangGuard.AwaitOrHangAsync(vm.CrcAliasLoad, "the startup CRC alias load");
            Dispatcher.UIThread.RunJobs();
            vm.TerminalEntries.Clear();
            var terminal = new Terminal(vm);
            terminal.Window.ShowAndRunLayout();
            terminal.Add("Command", "SWA919", "PUSH TE");
            vm.OnTerminalEntry(Broadcast("", "SayPilot", "SWA919", "request pushback"));
            terminal.Add("ControllerSay", "SWA919", Words);
            terminal.Add("Why", "SWA919", Reason);
            return terminal;
        }

        public void Add(string kind, string callsign, string message)
        {
            Vm.OnTerminalEntry(Broadcast("AI", kind, callsign, message));
            Dispatcher.UIThread.RunJobs();
        }

        public string[] Lines() => Editor.Document.Text.Split('\n');

        /// <summary>Presses Ctrl+C in the terminal and returns what it put on the clipboard by itself.</summary>
        public List<string> PressCopy()
        {
            Editor.TextArea.Focus();
            Window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            Dispatcher.UIThread.RunJobs();
            return _copied;
        }

        public ValueTask DisposeAsync()
        {
            Window.Close();
            return ValueTask.CompletedTask;
        }
    }
}

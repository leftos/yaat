using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.UI.Tests.ViewModels;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The terminal's right-click Flag…: offered on a line of the present run whose second has come, and flagging the line it
/// was clicked on, whatever line is right-clicked while the note is being typed. A flag never lands in another run.
/// </summary>
public class TerminalFlagMenuTests
{
    private static readonly DateTime Wall = new(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc);

    [AvaloniaFact]
    public void Flag_IsOff_OnALineWithNoTime()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> _) = Terminal();
        try
        {
            RightClickLine(window, editor, "turning late");
            Assert.True(FlagItem(editor).IsEnabled, "A line with a scenario second can be flagged.");

            RightClickLine(window, editor, "no time here");
            Assert.False(FlagItem(editor).IsEnabled, "A line with no scenario second cannot be flagged.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_FlagsTheClickedLine_AfterAnotherLineWasRightClicked()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> sent) = Terminal();
        try
        {
            RightClickLine(window, editor, "turning late");
            (Popup popup, TextBox note) = ClickFlag(editor);
            popup.Close();
            RightClickLine(window, editor, "ramp is full");
            Send(note, "watch the turn");

            Assert.Equal([(12, "watch the turn", "SWA12")], sent);

            Send(ClickFlag(editor).Note, "gridlock");

            Assert.Equal((60, "gridlock", null), sent[^1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_IsOff_OnALineLaterThanTheCurrentSecond()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            vm.ScenarioElapsedSeconds = 300;
            AddLine(vm, "UAL1", "not yet", 500);
            AddLine(vm, "UAL2", "right now", 300);

            RightClickLine(window, editor, "not yet");
            Assert.False(FlagItem(editor).IsEnabled, "A line later than the current second cannot be flagged.");

            RightClickLine(window, editor, "right now");
            Assert.True(FlagItem(editor).IsEnabled, "A line at the current second can be flagged.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_IsOff_OnALineFromBeforeTheScenarioLoad()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            vm.OnRoomLoadingChanged("AB");
            AddLine(vm, "UAL1", "said by the load", 0);
            vm.OnScenarioLoaded(new ScenarioLoadedDto("scenario-1", "OAK Ground", "OAK", true, 1, [], [], [], SessionStartUtc: null));
            Dispatcher.UIThread.RunJobs();
            vm.ScenarioElapsedSeconds = 95;

            RightClickLine(window, editor, "turning late");
            Assert.False(FlagItem(editor).IsEnabled, "A line of an earlier run cannot be flagged.");

            RightClickLine(window, editor, "said by the load");
            Assert.True(FlagItem(editor).IsEnabled, "A line the load itself said belongs to the new run.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Flag_SendsNothing_WhenTheScenarioRestartsWhileTheNoteIsTyped()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> sent) = Terminal();
        MainViewModel vm = Vm(window);
        try
        {
            await HangGuard.AwaitOrHangAsync(vm.NavDataInitialization, "the startup navigation data load");
            RightClickLine(window, editor, "turning late");
            TextBox note = ClickFlag(editor).Note;

            vm.ApplyScenarioRestart([], null);
            Send(note, "watch the turn");

            Assert.Empty(sent);
            Assert.Equal(MainViewModel.FlagRunChangedStatus, vm.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_StillSends_WhenTheTimelineRewindsWhileTheNoteIsTyped()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> sent) = Terminal();
        try
        {
            RightClickLine(window, editor, "turning late");
            TextBox note = ClickFlag(editor).Note;

            Vm(window).ApplyRewindResult(new RewindResultDto(true, null, [], [], SessionStartUtc: null), 30, "Rewound to 00:30");
            Send(note, "watch the turn");

            Assert.Equal([(12, "watch the turn", "SWA12")], sent);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_IsOn_OnALoadedRecordingsOwnHistory()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            vm.ApplyRecordingResult(new RewindResultDto(true, null, [], [], SessionStartUtc: null, ScenarioId: "scenario-2"));
            vm.RepopulateTerminalFromRecording([Broadcast("UAL1", "from the tape", 20)]);
            vm.ScenarioElapsedSeconds = 95;
            Dispatcher.UIThread.RunJobs();

            RightClickLine(window, editor, "from the tape");

            Assert.True(FlagItem(editor).IsEnabled, "A loaded recording's history belongs to its run.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_KeepsTheRunAcrossAReconnect_AndEndsItOnLeavingTheRoom()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            DateTime started = Wall;
            vm.ApplyRoomState(RoomState(started));
            AddLine(vm, "UAL1", "said in the run", 20);
            vm.ApplyRoomState(RoomState(started) with { ElapsedSeconds = 95 });

            RightClickLine(window, editor, "said in the run");
            Assert.True(FlagItem(editor).IsEnabled, "A reconnect into the same run keeps it.");

            vm.ApplyRoomState(RoomState(started.AddMinutes(5)) with { ElapsedSeconds = 95 });
            RightClickLine(window, editor, "said in the run");
            Assert.False(FlagItem(editor).IsEnabled, "A restart missed while disconnected is another run.");

            AddLine(vm, "UAL2", "said in the next run", 20);
            vm.ClearRoomState();
            vm.ScenarioElapsedSeconds = 95;
            RightClickLine(window, editor, "said in the next run");
            Assert.False(FlagItem(editor).IsEnabled, "Leaving the room ends its run.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_OnAGlobalTimersLine_NamesNoAircraft()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> sent) = Terminal();
        try
        {
            AddLine(Vm(window), "TIMER", "timer expired", 30);
            RightClickLine(window, editor, "timer expired");

            Send(ClickFlag(editor).Note, "sequence check");

            Assert.Equal([(30, "sequence check", null)], sent);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Flag_SendsNothing_WhenAMemberLoadsRightAfterAQuietJoin()
    {
        (Window window, TextEditor editor, List<(double Seconds, string Note, string? Callsign)> sent) = Terminal();
        MainViewModel vm = Vm(window);
        try
        {
            await HangGuard.AwaitOrHangAsync(vm.NavDataInitialization, "the startup navigation data load");
            vm.ApplyRoomState(RoomState(Wall));
            vm.ScenarioElapsedSeconds = 95;
            new ClientMenuHost(vm, null, editor).ShowFlagFlyout("SWA12");
            Dispatcher.UIThread.RunJobs();
            Popup popup = OverlayLayer.GetOverlayLayer(editor)!.Children.OfType<Popup>().Last();
            TextBox note = Assert.Single(popup.Child!.GetLogicalDescendants().OfType<TextBox>());

            LoadByAMember(vm);
            Send(note, "watch the turn");

            Assert.Empty(sent);
            Assert.Equal(MainViewModel.FlagRunChangedStatus, vm.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_IsOn_OnTheLinesOfALoadJoinedWhileItRan()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            vm.ApplyRoomState(RoomState(Wall) with { LoadingBy = "AB" });
            AddLine(vm, "UAL1", "said by the load", 0);
            LoadByAMember(vm);
            vm.ScenarioElapsedSeconds = 95;

            RightClickLine(window, editor, "said by the load");

            Assert.True(FlagItem(editor).IsEnabled, "A line of the load joined mid-way belongs to the new run.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Flag_IsOff_OnOldLines_WhenAReconnectFindsALoadAfterAFailedOne()
    {
        (Window window, TextEditor editor, _) = Terminal();
        try
        {
            MainViewModel vm = Vm(window);
            vm.ApplyRoomState(RoomState(Wall));
            vm.OnRoomLoadingChanged("AB");
            Dispatcher.UIThread.RunJobs();
            vm.ReportLoadFailure(MainViewModelActiveRunwaysTests.LoadResult([], [], promptNeeded: false) with { Success = false });
            AddLine(vm, "UAL1", "said after the failure", 20);

            vm.ApplyRoomState(RoomState(Wall) with { LoadingBy = "CD" });
            LoadByAMember(vm);
            vm.ScenarioElapsedSeconds = 95;
            RightClickLine(window, editor, "said after the failure");

            Assert.False(FlagItem(editor).IsEnabled, "A line from before the load that ran is of an earlier run.");
        }
        finally
        {
            window.Close();
        }
    }

    private static void LoadByAMember(MainViewModel vm)
    {
        vm.OnScenarioLoaded(new ScenarioLoadedDto("scenario-2", "OAK Ground", "OAK", true, 1, [], [], [], SessionStartUtc: null));
        Dispatcher.UIThread.RunJobs();
    }

    private static MainViewModel Vm(Window window) => (MainViewModel)window.DataContext!;

    private static void AddLine(MainViewModel vm, string callsign, string message, double elapsedSeconds)
    {
        vm.OnTerminalEntry(Broadcast(callsign, message, elapsedSeconds));
        Dispatcher.UIThread.RunJobs();
    }

    private static RoomStateDto RoomState(DateTime sessionStartUtc) =>
        new(
            RoomId: "ROOM-A",
            CreatorInitials: "CX",
            CreatorArtccId: "ZOA",
            Members: [],
            ScenarioName: "OAK Ground",
            ScenarioId: "scenario-1",
            IsPaused: true,
            SimRate: 1.0,
            PrimaryAirportId: "OAK",
            AllAircraft: [],
            AircraftGenerators: [],
            VfrArrivalGenerators: [],
            OverflightGenerators: [],
            Positions: [],
            ActiveRunways: [],
            ToweredAirports: [],
            ElapsedSeconds: 0,
            SessionStartUtc: sessionStartUtc,
            EramCrrGroups: null
        );

    /// <summary>A terminal showing a line about SWA12 at 12 s, a line about no aircraft at 60 s and a line with no time.</summary>
    private static (Window Window, TextEditor Editor, List<(double Seconds, string Note, string? Callsign)> Sent) Terminal()
    {
        List<(double Seconds, string Note, string? Callsign)> sent = [];
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ShowSystemEntries = true,
            TerminalSearchText = "",
            FlagSubmitter = (seconds, note, callsign) =>
            {
                sent.Add((seconds, note, callsign));
                return Task.FromResult(new CommandResultDto(true, null));
            },
        };
        vm.RepopulateTerminalFromRecording([Broadcast("SWA12", "turning late", 12), Broadcast("", "ramp is full", 60)]);
        vm.AddSystemEntry("no time here");
        vm.ScenarioElapsedSeconds = 95;
        var view = new TerminalPanelView();
        var window = new Window
        {
            Width = 900,
            Height = 300,
            Content = view,
            DataContext = vm,
        };
        Helpers.HeadlessWindowExtensions.ShowAndRunLayout(window);
        return (window, view.GetVisualDescendants().OfType<TextEditor>().Single(e => e.Name == "TerminalEditor"), sent);
    }

    /// <summary>Right-clicks the line holding <paramref name="text"/> with the mouse, then closes the menu it opened.</summary>
    private static void RightClickLine(Window window, TextEditor editor, string text)
    {
        TextView textView = editor.TextArea.TextView;
        textView.EnsureVisualLines();
        int offset = editor.Document.Text.IndexOf(text, StringComparison.Ordinal);
        Assert.True(offset >= 0, $"The terminal does not show '{text}'.");
        var position = new TextViewPosition(editor.Document.GetLocation(offset + 2));
        Point inView = textView.GetVisualPosition(position, VisualYPosition.LineMiddle) - textView.ScrollOffset;
        Point? point = textView.TranslatePoint(inView, window);
        Assert.NotNull(point);

        window.MouseDown(point.Value, MouseButton.Right);
        window.MouseUp(point.Value, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.ContextMenu!.IsOpen, "The right-click should open the terminal's menu.");
        editor.ContextMenu.Close();
        Dispatcher.UIThread.RunJobs();
    }

    private static MenuItem FlagItem(TextEditor editor) =>
        Assert.Single(editor.ContextMenu!.Items.OfType<MenuItem>(), item => (item.Header as string) == "Flag…");

    private static (Popup Popup, TextBox Note) ClickFlag(TextEditor editor)
    {
        FlagItem(editor).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Popup popup = OverlayLayer.GetOverlayLayer(editor)!.Children.OfType<Popup>().Last();
        return (popup, Assert.Single(popup.Child!.GetLogicalDescendants().OfType<TextBox>()));
    }

    private static void Send(TextBox note, string text)
    {
        note.Text = text;
        note.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Dispatcher.UIThread.RunJobs();
    }

    private static TerminalBroadcastDto Broadcast(string callsign, string message, double elapsedSeconds) =>
        new("", "System", callsign, message, Wall.AddSeconds(elapsedSeconds), elapsedSeconds, PilotKind: null, Voiced: false, Frequency: null);
}

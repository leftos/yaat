using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Simulation;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// Bookmarks are server-authoritative shared room state (GitHub issue #288). The client is a mirror:
/// add / rename / delete go out as hub RPCs and the collection is only ever rebuilt from a broadcast
/// (<see cref="MainViewModel.ApplyBookmarks"/>) or the join-time room-state seed. These tests cover the
/// mirror + name-prompt behavior; the RPC/broadcast round-trip is covered server-side.
/// </summary>
public class MainViewModelBookmarksTests
{
    private static TimelineBookmarkDto Bm(string id, double time, string? name, string? creator = null) => new(id, time, name, creator);

    [AvaloniaFact]
    public void ApplyBookmarks_SortsByTime()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("c", 30, "C"), Bm("a", 10, null), Bm("b", 20, "B")]);

        Assert.Equal([10, 20, 30], vm.Bookmarks.Select(b => b.TimeSeconds));
        Assert.True(vm.HasBookmarks);
    }

    [AvaloniaFact]
    public void ApplyBookmarks_SurfacesCreatorInitials()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("a", 5, "First", "JD")]);

        TimelineBookmarkVm bookmark = Assert.Single(vm.Bookmarks);
        Assert.Equal("JD", bookmark.CreatorInitials);
        Assert.Contains("JD", bookmark.ListLabel);
        Assert.Contains("JD", bookmark.ToolTipText);
    }

    [AvaloniaFact]
    public void ApplyBookmarks_EnforcesCap()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        var many = Enumerable.Range(0, 600).Select(i => Bm($"bm-{i}", i, null)).ToList();

        vm.ApplyBookmarks(many);

        Assert.Equal(500, vm.Bookmarks.Count);
    }

    [AvaloniaFact]
    public void ApplyBookmarks_ThenSnapshotRoundTrips()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("c", 30, "C", "AB"), Bm("a", 10, null), Bm("b", 20, "B")]);

        IReadOnlyList<TimelineBookmark> snapshot = vm.SnapshotBookmarks();
        Assert.Equal([10, 20, 30], snapshot.Select(b => b.TimeSeconds));
        Assert.Null(snapshot[0].Name);
        Assert.Equal("B", snapshot[1].Name);
        Assert.Equal("AB", snapshot[2].CreatorInitials);
    }

    [AvaloniaFact]
    public void AFlagsReason_ShowsInTheTooltip_AndIsKeptInTheSnapshot()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("a", 5, "why push", "JD") with { Callsign = "SWA919", Reason = "way out clear" }, Bm("b", 6, "none")]);

        Assert.Contains("way out clear", vm.Bookmarks[0].ToolTipText, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", vm.Bookmarks[1].ToolTipText, StringComparison.Ordinal);
        Assert.Equal(["way out clear", null], vm.SnapshotBookmarks().Select(b => b.Reason));
    }

    [AvaloniaFact]
    public void ApplyBookmarks_Null_ClearsCollection()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("a", 5, "First")]);

        vm.ApplyBookmarks(null);

        Assert.Empty(vm.Bookmarks);
        Assert.False(vm.HasBookmarks);
    }

    [AvaloniaFact]
    public void ClearBookmarks_EmptiesCollection()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("a", 5, "First")]);

        vm.ClearBookmarks();

        Assert.Empty(vm.Bookmarks);
        Assert.False(vm.HasBookmarks);
    }

    [AvaloniaFact]
    public void AddBookmark_RaisesNamePromptForNewBookmark()
    {
        var vm = new MainViewModel(new FakeFilePickerService()) { ScenarioElapsedSeconds = 5 };

        BookmarkNamePrompt? prompted = null;
        vm.BookmarkNamePromptRequested += p => prompted = p;

        vm.AddBookmarkCommand.Execute(null);

        Assert.NotNull(prompted);
        Assert.Null(prompted!.InitialName);
    }

    [AvaloniaFact]
    public void QuickAdd_DoesNotRaiseNamePrompt()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        bool raised = false;
        vm.BookmarkNamePromptRequested += _ => raised = true;

        vm.QuickAddBookmarkCommand.Execute(null);

        Assert.False(raised);
    }

    [AvaloniaFact]
    public async Task BmList_PrintsEachBookmarkLocallyWithItsId()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-1", 10, null), Bm("bm-2", 20, "Conflict", "JD")]);
        vm.TerminalEntries.Clear();

        await vm.HandleBookmarkGlobalCommand("LIST");

        Assert.Equal(2, vm.TerminalEntries.Count);
        Assert.Contains("bm-1", vm.TerminalEntries[0].Message);
        Assert.Contains("(unnamed)", vm.TerminalEntries[0].Message);
        Assert.Contains("bm-2", vm.TerminalEntries[1].Message);
        Assert.Contains("Conflict", vm.TerminalEntries[1].Message);
        Assert.Contains("JD", vm.TerminalEntries[1].Message);
    }

    [AvaloniaFact]
    public async Task BmList_WithNoBookmarks_SaysSo()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.TerminalEntries.Clear();

        await vm.HandleBookmarkGlobalCommand("LIST");

        Assert.Equal("No bookmarks", Assert.Single(vm.TerminalEntries).Message);
    }

    [AvaloniaFact]
    public async Task BmGoto_UnknownId_ReportsItWithoutSeeking()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.ApplyBookmarks([Bm("bm-1", 10, null)]);

        await vm.HandleBookmarkGlobalCommand("GO 9");

        Assert.Equal("No bookmark bm-9", vm.StatusText);
    }

    [AvaloniaFact]
    public async Task BmMalformed_ReportsTheParseFailure()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        await vm.HandleBookmarkGlobalCommand("DEL xyz");

        Assert.Contains("BM DEL requires a bookmark id or ALL", vm.StatusText);
    }

    [AvaloniaFact]
    public async Task BmNext_WithNothingAhead_IsANoOp()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.ApplyBookmarks([Bm("bm-1", 10, null)]);
        vm.ScenarioElapsedSeconds = 30;
        vm.StatusText = "unchanged";

        await vm.HandleBookmarkGlobalCommand("NEXT");

        Assert.Equal("unchanged", vm.StatusText);
    }

    [AvaloniaFact]
    public void FindNextAndPrev_SkipTheBookmarkUnderTheCursor()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-1", 10, null), Bm("bm-2", 20, null), Bm("bm-3", 30, null)]);
        vm.ScenarioElapsedSeconds = 20;

        // The 0.5s deadband keeps the bookmark we are parked on out of both directions.
        Assert.Equal("bm-3", vm.FindNextBookmark()?.Id);
        Assert.Equal("bm-1", vm.FindPrevBookmark()?.Id);
    }

    [AvaloniaFact]
    public void FindNextAndPrev_AtTheEnds_ReturnNull()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-1", 10, null)]);

        vm.ScenarioElapsedSeconds = 0;
        Assert.Null(vm.FindPrevBookmark());

        vm.ScenarioElapsedSeconds = 100;
        Assert.Null(vm.FindNextBookmark());
    }

    [AvaloniaFact]
    public void TooltipOfASecondWithSeveralBookmarks_NamesEachInListOrder()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("bm-1", 10.8, "second"), Bm("bm-0", 10.2, "first"), Bm("bm-2", 11.0, "alone", "JD")]);

        string shared = "0:00:10 — first\n0:00:10 — second";
        Assert.Equal([shared, shared, "0:00:11 — alone (by JD)"], vm.Bookmarks.Select(b => b.ToolTipText));
    }

    [AvaloniaFact]
    public void ListLabel_LeadsWithTheId()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-4", 5, "Conflict")]);

        Assert.StartsWith("bm-4", Assert.Single(vm.Bookmarks).ListLabel);
    }

    [AvaloniaFact]
    public void ItemRenameCommand_RaisesNamePromptWithCurrentName()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("a", 5, "First")]);
        TimelineBookmarkVm bookmark = Assert.Single(vm.Bookmarks);

        BookmarkNamePrompt? prompted = null;
        vm.BookmarkNamePromptRequested += p => prompted = p;

        bookmark.RenameCommand.Execute(null);

        Assert.NotNull(prompted);
        Assert.Equal("First", prompted!.InitialName);
    }

    [AvaloniaFact]
    public void SnapshotBookmarks_KeepsAFlagsCallsign()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("bm-0", 10, "took the long way", "JD") with { Callsign = "SWA12" }, Bm("bm-1", 20, "ramp is gridlocked")]);

        Assert.Equal(["SWA12", null], vm.SnapshotBookmarks().Select(b => b.Callsign));
    }

    [AvaloniaFact]
    public void AFlagsCallsign_IsShownBeforeItsNote()
    {
        var vm = new MainViewModel(new FakeFilePickerService());

        vm.ApplyBookmarks([Bm("bm-0", 10, "took the long way") with { Callsign = "SWA12" }, Bm("bm-1", 20, "ramp is gridlocked")]);

        Assert.Equal("bm-0  0:00:10  SWA12: took the long way", vm.Bookmarks[0].ListLabel);
        Assert.Equal("0:00:10 — SWA12: took the long way", vm.Bookmarks[0].ToolTipText);
        Assert.Equal("bm-1  0:00:20  ramp is gridlocked", vm.Bookmarks[1].ListLabel);
        Assert.Equal("0:00:20 — ramp is gridlocked", vm.Bookmarks[1].ToolTipText);
    }

    [AvaloniaFact]
    public async Task BmList_ShowsAFlagsCallsign()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-0", 10, "took the long way") with { Callsign = "SWA12" }]);
        vm.TerminalEntries.Clear();

        await vm.HandleBookmarkGlobalCommand("LIST");

        Assert.Contains("SWA12: took the long way", Assert.Single(vm.TerminalEntries).Message);
    }

    /// <summary>The flag stands at the click, not at the send, and the server's refusal shows in the status line.</summary>
    [AvaloniaFact]
    public async Task AircraftFlag_KeepsTheSecondOfTheClick_WhileTheClockRunsOn()
    {
        List<(double Seconds, string Note, string? Callsign)> sent = [];
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ScenarioElapsedSeconds = 60,
            FlagSubmitter = (seconds, note, callsign) =>
            {
                sent.Add((seconds, note, callsign));
                return Task.FromResult(new CommandResultDto(false, "refused by the server"));
            },
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        var anchor = new Border();
        var window = new Window { Content = anchor };
        window.ShowAndRunLayout();
        try
        {
            new ClientMenuHost(vm, null, anchor).ShowFlagFlyout("SWA12");
            vm.ScenarioElapsedSeconds = 75;
            Dispatcher.UIThread.RunJobs();

            Popup popup = Assert.Single(OverlayLayer.GetOverlayLayer(anchor)!.Children.OfType<Popup>());
            TextBox textBox = Assert.Single(popup.Child!.GetLogicalDescendants().OfType<TextBox>());
            textBox.Text = "turned late";
            vm.ScenarioElapsedSeconds = 95;
            textBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Dispatcher.UIThread.RunJobs();

            Assert.Equal([(60, "turned late", "SWA12")], sent);
            Assert.Equal("refused by the server", vm.StatusText);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AircraftFlag_AfterAScrub_SendsTheSecondTheServerReached()
    {
        List<double> sent = [];
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            FlagSubmitter = (seconds, _, _) =>
            {
                sent.Add(seconds);
                return Task.FromResult(new CommandResultDto(true, null));
            },
            RewindSender = _ => Task.FromResult<RewindResultDto?>(new RewindResultDto(true, null, [], [], SessionStartUtc: null)),
        };

        await vm.RewindToSeconds(100.6);
        Dispatcher.UIThread.RunJobs();
        FlagAircraft(vm, "turned late");

        Assert.Equal([100], sent);
    }

    [AvaloniaTheory]
    [InlineData("SWA12")]
    [InlineData(null)]
    public async Task Flag_Added_ShowsTheAircraftAndTheTimeInTheStatusLine(string? callsign)
    {
        var vm = new MainViewModel(new FakeFilePickerService()) { FlagSubmitter = (_, _, _) => Task.FromResult(new CommandResultDto(true, null)) };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        SendFromFlyout(
            vm,
            anchor => MenuPopups.ShowFlag(anchor, callsign, 60, note => vm.SendFlagAsync(60, note, callsign, vm.RunNumber)),
            "turned late"
        );

        Assert.Contains("1:00", vm.StatusText, StringComparison.Ordinal);
        Assert.DoesNotContain("01:00", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(callsign is not null, vm.StatusText.Contains("SWA12", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Flag_SendFails_ShowsTheErrorInTheStatusLine()
    {
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            ScenarioElapsedSeconds = 60,
            FlagSubmitter = (_, _, _) => Task.FromException<CommandResultDto>(new InvalidOperationException("hub is down")),
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        FlagAircraft(vm, "turned late");

        Assert.Contains("hub is down", vm.StatusText, StringComparison.Ordinal);
    }

    /// <summary>Flags SWA12 through the client's menu host, typing <paramref name="note"/> into the popup.</summary>
    private static void FlagAircraft(MainViewModel vm, string note) =>
        SendFromFlyout(vm, anchor => new ClientMenuHost(vm, null, anchor).ShowFlagFlyout("SWA12"), note);

    /// <summary>Opens a flag popup on a window's control with <paramref name="open"/>, types <paramref name="note"/> and sends it.</summary>
    private static void SendFromFlyout(MainViewModel vm, Action<Control> open, string note)
    {
        var anchor = new Border();
        var window = new Window { Content = anchor, DataContext = vm };
        window.ShowAndRunLayout();
        try
        {
            open(anchor);
            Dispatcher.UIThread.RunJobs();
            Popup popup = Assert.Single(OverlayLayer.GetOverlayLayer(anchor)!.Children.OfType<Popup>());
            TextBox textBox = Assert.Single(popup.Child!.GetLogicalDescendants().OfType<TextBox>());
            textBox.Text = note;
            textBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NextAndPrev_StepOverAFractionalBookmark_AsTheWholeSecondClockShowsIt()
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.ApplyBookmarks([Bm("bm-0", 100.6, "first"), Bm("bm-1", 200, "second")]);

        vm.ScenarioElapsedSeconds = 100;
        Assert.Equal(200, vm.FindNextBookmark()?.TimeSeconds);

        vm.ScenarioElapsedSeconds = 200;
        Assert.Equal(100.6, vm.FindPrevBookmark()?.TimeSeconds);
    }

    /// <summary>A view model with SWA12 in the room whose sends are captured as "{callsign}/{command}" and accepted.</summary>
    private static async Task<(MainViewModel Vm, List<string> Sent)> FlagVmAsync()
    {
        var sent = new List<string>();
        var vm = new MainViewModel(new FakeFilePickerService())
        {
            CommandSubmitter = (callsign, command) =>
            {
                sent.Add($"{callsign}/{command}");
                return Task.FromResult(new CommandResultDto(true, null));
            },
        };
        await vm.NavDataInitialization.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        vm.OnAircraftUpdated(
            new AircraftDto
            {
                Callsign = "SWA12",
                AircraftType = "B737",
                Latitude = 37.62,
                Longitude = -122.22,
                Heading = 90,
                Altitude = 1500,
                GroundSpeed = 90,
                BeaconCode = 1200,
                TransponderMode = "ModeC",
                IsIdenting = false,
                VerticalSpeed = 0,
                AssignedHeading = null,
                AssignedAltitude = null,
                AssignedSpeed = null,
                Departure = "OAK",
                Destination = "SFO",
                Route = "",
                FlightRules = "IFR",
                Status = "Active",
            }
        );
        Dispatcher.UIThread.RunJobs();
        return (vm, sent);
    }

    private static async Task TypeAsync(MainViewModel vm, string text)
    {
        vm.CommandText = text;
        await vm.SendCommandCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The verb is sent upper case, as every typed command is; the note keeps the case it was typed in.</summary>
    [AvaloniaTheory]
    [InlineData("SWA12 FLAG took the long way", "SWA12/FLAG took the long way")]
    [InlineData("swa12 flag Why so long", "SWA12/FLAG Why so long")]
    [InlineData("FLAG ramp is gridlocked", "/FLAG ramp is gridlocked")]
    [InlineData("SWA12 FLAG slow; FH 270", "SWA12/FLAG slow; FH 270")]
    [InlineData("SWA12 FLAG stopped, at the ramp", "SWA12/FLAG stopped, at the ramp")]
    [InlineData("SWA12 FLAG slow; turned late", "SWA12/FLAG slow; turned late")]
    [InlineData("FLAG ramp is full, then it cleared", "/FLAG ramp is full, then it cleared")]
    public async Task TypedFlag_IsSentWithTheCallsignInFront(string typed, string expected)
    {
        (MainViewModel vm, List<string> sent) = await FlagVmAsync();

        await TypeAsync(vm, typed);

        Assert.Equal([expected], sent);
    }

    [AvaloniaTheory]
    [InlineData("SWA12 NOTE Watch wake", "SWA12/NOTE Watch wake")]
    [InlineData("SWA12 TIMER 30 Ready to copy", "SWA12/TIMER 30 Ready to copy")]
    [InlineData("TIMER 1:00 check Strips", "/TIMER 1:00 check Strips")]
    public async Task TypedNoteOrTimer_IsSentWithItsTextInTheTypedCase(string typed, string expected)
    {
        (MainViewModel vm, List<string> sent) = await FlagVmAsync();

        await TypeAsync(vm, typed);

        Assert.Equal([expected], sent);
    }

    [AvaloniaTheory]
    [InlineData("SWA12 FH 270; FLAG slow")]
    [InlineData("SWA12 AT SUNOL FLAG slow")]
    public async Task TypedFlag_InAChainOrBehindACondition_IsRefused(string typed)
    {
        (MainViewModel vm, List<string> sent) = await FlagVmAsync();

        await TypeAsync(vm, typed);

        Assert.Empty(sent);
        Assert.Contains("FLAG slow", vm.StatusText);
    }
}

using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// A loaded recording's terminal lines show only once playback has reached their time: later lines appear as playback
/// reaches them and hide again on a seek back. Leaving playback or starting a new run drops the lines not yet reached.
/// Lines the live session adds are always shown.
/// </summary>
public class MainViewModelRecordedTerminalTests
{
    private static readonly DateTime Wall = new(2026, 3, 21, 12, 0, 0, DateTimeKind.Utc);

    [AvaloniaFact]
    public void RecordingLoad_AtPositionZero_ShowsOnlyLinesAtOrBeforeZero()
    {
        MainViewModel vm = NewViewModel();

        LoadRecording(vm);

        Assert.Equal(["at zero"], VisibleMessages(vm));
    }

    [AvaloniaFact]
    public void PlaybackAdvancingPastALine_RevealsItWithoutARebuild()
    {
        MainViewModel vm = NewViewModel();
        LoadRecording(vm);
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 60;

        Assert.Equal(["at zero", "at sixty"], VisibleMessages(vm));
        Assert.Equal(
            [
                ["at sixty@1"],
            ],
            events.Revealed
        );
        Assert.Equal(0, events.Rebuilds);
    }

    [AvaloniaFact]
    public void Reveal_CarriesTheCollectionIndex_SoTheLineLandsAboveLaterLiveLines()
    {
        MainViewModel vm = NewViewModel();
        LoadRecording(vm);
        vm.AddSystemEntry("Recording loaded");
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 60;

        Assert.Equal(
            [
                ["at sixty@1"],
            ],
            events.Revealed
        );
        Assert.Equal(["at zero", "at sixty", "Recording loaded"], VisibleMessages(vm));
    }

    [AvaloniaFact]
    public void RecordedLineTrimmedByTheCap_RaisesNoTerminalEventAfterwards()
    {
        MainViewModel vm = NewViewModel();
        vm.RepopulateTerminalFromRecording([Broadcast("at sixty", 60), Broadcast("at zero", 0)]);
        for (int i = 0; i < 1999; i++)
        {
            vm.TerminalEntries.Add(LiveEntry($"live {i}", 0));
        }

        vm.AddSystemEntry("one past the cap");
        Assert.DoesNotContain(vm.TerminalEntries, e => e.Message == "at sixty");
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 100;
        vm.ScenarioElapsedSeconds = 30;

        Assert.Empty(events.Revealed);
        Assert.Equal(0, events.Rebuilds);
    }

    [AvaloniaFact]
    public void SeekBackBeforeALine_HidesItAgainWithARebuild()
    {
        MainViewModel vm = NewViewModel();
        LoadRecording(vm);
        vm.ScenarioElapsedSeconds = 120;
        Assert.Equal(["at zero", "at sixty"], VisibleMessages(vm));
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 30;

        Assert.Equal(["at zero"], VisibleMessages(vm));
        Assert.Equal(1, events.Rebuilds);
        Assert.Empty(events.Revealed);
    }

    [AvaloniaFact]
    public void LiveEntryAddedAfterLoad_LaterThanThePosition_IsShown()
    {
        MainViewModel vm = NewViewModel();
        LoadRecording(vm);

        vm.TerminalEntries.Add(LiveEntry("live at ninety", 90));

        Assert.Equal(["at zero", "live at ninety"], VisibleMessages(vm));
    }

    /// <summary>A guard: it passes on the code before the filter too, and pins that a session with no recording is untouched.</summary>
    [AvaloniaFact]
    public void WithoutARecording_TheTerminalIsUnchanged()
    {
        MainViewModel vm = NewViewModel();
        vm.TerminalEntries.Add(LiveEntry("live at ninety", 90));
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 30;

        Assert.Equal(["live at ninety"], VisibleMessages(vm));
        Assert.Equal(0, events.Rebuilds);
        Assert.Empty(events.Revealed);
    }

    [AvaloniaFact]
    public void LeavingPlayback_DropsTheLinesNotYetReached_SoTheyNeverAppear()
    {
        MainViewModel vm = NewViewModel();
        vm.IsPlaybackMode = true;
        vm.RepopulateTerminalFromRecording([Broadcast("at zero", 0), Broadcast("at two hundred", 200), Broadcast("at four hundred", 400)]);
        vm.ScenarioElapsedSeconds = 300;

        vm.IsPlaybackMode = false;
        vm.ScenarioElapsedSeconds = 500;

        Assert.Equal(["at zero", "at two hundred"], VisibleMessages(vm));
        Assert.DoesNotContain(vm.TerminalEntries, e => e.Message == "at four hundred");
    }

    [AvaloniaFact]
    public async Task NewRun_WithTheClearSettingOff_DropsTheLinesNotYetReached()
    {
        MainViewModel vm = NewViewModel();
        await vm.CrcAliasLoad;
        vm.Preferences.SetClearTerminalOnScenarioLoad(false);
        vm.RepopulateTerminalFromRecording([Broadcast("at zero", 0), Broadcast("at sixty", 60), Broadcast("at two hundred", 200)]);
        vm.ScenarioElapsedSeconds = 100;

        vm.ApplyScenarioRestart([], sessionStartUtc: null);
        vm.ScenarioElapsedSeconds = 300;

        Assert.Equal(["at zero", "at sixty"], VisibleMessages(vm));
    }

    /// <summary>A guard: it passes on the code before the fix round too, and pins that a second recording replaces the first.</summary>
    [AvaloniaFact]
    public void SecondRecording_ReplacesTheFirst()
    {
        MainViewModel vm = NewViewModel();
        vm.RepopulateTerminalFromRecording([Broadcast("first at zero", 0), Broadcast("first at sixty", 60)]);

        vm.RepopulateTerminalFromRecording([Broadcast("second at zero", 0), Broadcast("second at thirty", 30)]);
        vm.ScenarioElapsedSeconds = 100;

        Assert.Equal(["second at zero", "second at thirty"], VisibleMessages(vm));
    }

    [AvaloniaFact]
    public void ClearDuringPlayback_ThenAdvance_RaisesNoTerminalEventForTheClearedLines()
    {
        MainViewModel vm = NewViewModel();
        LoadRecording(vm);
        vm.ClearTerminal();
        var events = TerminalEvents.Watch(vm);

        vm.ScenarioElapsedSeconds = 100;
        vm.ScenarioElapsedSeconds = 30;

        Assert.Empty(VisibleMessages(vm));
        Assert.Equal(0, events.Rebuilds);
        Assert.Empty(events.Revealed);
    }

    private static MainViewModel NewViewModel() =>
        new(new FakeFilePickerService())
        {
            // Pin the filter so the persisted preferences cannot hide the lines under test.
            ShowSystemEntries = true,
            TerminalSearchText = "",
        };

    private static void LoadRecording(MainViewModel vm) => vm.RepopulateTerminalFromRecording([Broadcast("at zero", 0), Broadcast("at sixty", 60)]);

    private static TerminalBroadcastDto Broadcast(string message, double elapsedSeconds) =>
        new("", "System", "", message, Wall.AddSeconds(elapsedSeconds), elapsedSeconds, PilotKind: null, Voiced: false, Frequency: null);

    private static TerminalEntry LiveEntry(string message, double elapsedSeconds) =>
        new()
        {
            Timestamp = Wall.AddSeconds(elapsedSeconds),
            ElapsedSeconds = elapsedSeconds,
            Initials = "",
            Kind = TerminalEntryKind.System,
            Callsign = "",
            Message = message,
            PilotKind = null,
            Voiced = false,
        };

    private static List<string> VisibleMessages(MainViewModel vm) => [.. vm.GetFilteredTerminalEntries().Select(e => e.Message)];

    /// <summary>The terminal's two update signals: a full rebuild, and recorded lines revealed ("message@collection index").</summary>
    private sealed class TerminalEvents
    {
        public int Rebuilds { get; private set; }

        public List<List<string>> Revealed { get; } = [];

        public static TerminalEvents Watch(MainViewModel vm)
        {
            var events = new TerminalEvents();
            vm.TerminalFilterChanged += () => events.Rebuilds++;
            vm.TerminalEntriesRevealed += entries => events.Revealed.Add([.. entries.Select(e => $"{e.Entry.Message}@{e.Index}")]);
            return events;
        }
    }
}

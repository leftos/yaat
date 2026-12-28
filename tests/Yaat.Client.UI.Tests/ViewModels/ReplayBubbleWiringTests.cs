using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;

namespace Yaat.Client.UI.Tests.ViewModels;

// The Timeline Bar replay's command bubbles as MainViewModel feeds them: normal playback bubbles every command it reveals at
// any rate; a jump (the own seek, another member's rewind, any backward move) clears them and bubbles only the commands within
// 4 s before the new position; leaving the replay clears them; a paused replay does not age them.
public class ReplayBubbleWiringTests
{
    private const double TapeEnd = 100;

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(16)]
    public void NormalPlayback_BubblesEveryRevealedCommand_AtAnyRate(int rate) =>
        WithReplay(main =>
        {
            Load(main, 2 * rate);
            Play(main, rate, 0);

            Play(main, rate, rate);
            Assert.All(Seconds(1, rate), s => Assert.Single(main.ReplayCommandBubbles.For(Callsign(s))));

            Play(main, rate, 2 * rate);
            Assert.All(Seconds(rate + 1, 2 * rate), s => Assert.Single(main.ReplayCommandBubbles.For(Callsign(s))));
        });

    [AvaloniaFact]
    public void OwnForwardSeek_BubblesOnlyTheLastFourSeconds() =>
        WithReplay(main =>
        {
            Load(main, 30);
            Play(main, 1, 0);

            main.ApplyRewindResult(Rewound(), 30, "Rewound");

            AssertBubbledExactly(main, 30, Seconds(26, 30));
        });

    [AvaloniaFact]
    public void OwnBackwardSeek_Clears() =>
        WithReplay(main =>
        {
            Load(main, 30);
            Play(main, 1, 0);
            Play(main, 1, 20);
            Assert.True(main.ReplayCommandBubbles.HasAny);

            main.ApplyRewindResult(Rewound(), 10, "Rewound");

            Assert.False(main.ReplayCommandBubbles.HasAny);
        });

    [AvaloniaFact]
    public void BackwardMove_Clears_AndTheNextMoveIsNormalPlayback() =>
        WithReplay(main =>
        {
            Load(main, 30);
            Play(main, 1, 0);
            Play(main, 1, 20);

            Play(main, 1, 10);
            Assert.False(main.ReplayCommandBubbles.HasAny);

            Play(main, 16, 26);
            Assert.All(Seconds(11, 26), s => Assert.Single(main.ReplayCommandBubbles.For(Callsign(s))));
        });

    [AvaloniaFact]
    public void AnotherMembersRewind_Clears_AndItsJumpBubblesOnlyTheLastFourSeconds() =>
        WithReplay(main =>
        {
            Load(main, 30);
            Play(main, 1, 0);
            Play(main, 1, 10);
            Assert.True(main.ReplayCommandBubbles.HasAny);

            main.ApplyScenarioRewind([]);
            Assert.False(main.ReplayCommandBubbles.HasAny);

            Play(main, 1, 30);
            AssertBubbledExactly(main, 30, Seconds(26, 30));
        });

    [AvaloniaFact]
    public void LeavingPlayback_Clears() =>
        WithReplay(main =>
        {
            Load(main, 10);
            Play(main, 1, 0);
            Play(main, 1, 10);
            Assert.True(main.ReplayCommandBubbles.HasAny);

            main.ApplySimState(false, 1, 10, false, TapeEnd);

            Assert.False(main.ReplayCommandBubbles.HasAny);
        });

    [AvaloniaFact]
    public void ALiveSession_Clears() =>
        WithReplay(main =>
        {
            Load(main, 10);
            Play(main, 1, 0);
            Play(main, 1, 10);
            Assert.True(main.ReplayCommandBubbles.HasAny);

            main.IsLiveSession = true;

            Assert.False(main.ReplayCommandBubbles.HasAny);
        });

    [AvaloniaFact]
    public void OlderRecordingsEcho_GivesExactlyOneBubblePerCommand() =>
        WithReplay(main =>
        {
            Play(main, 1, 9);
            Play(main, 1, 10);

            main.OnTerminalEntry(Command("AAL123", "FH 030", 10));
            Dispatcher.UIThread.RunJobs();
            Play(main, 1, 11);

            Assert.Equal("FH 030", Assert.Single(main.ReplayCommandBubbles.For("AAL123")).Text);
        });

    [AvaloniaFact]
    public void Pause_StopsAgeing() =>
        WithReplay(main =>
        {
            Load(main, 10);
            Play(main, 1, 0);
            Play(main, 1, 10);

            main.ApplySimState(true, 1, 10, true, TapeEnd);
            main.ReplayCommandBubbles.Advance(TimeSpan.FromSeconds(30));
            Assert.Single(main.ReplayCommandBubbles.For(Callsign(10)));

            main.ApplySimState(false, 1, 10, true, TapeEnd);
            main.ReplayCommandBubbles.Advance(TimeSpan.FromSeconds(4));
            Assert.False(main.ReplayCommandBubbles.HasAny);
        });

    [AvaloniaFact]
    public void AnotherMembersBackwardSeek_WhosePositionArrivesFirst_LeavesTheNextStepUnlimited() =>
        WithReplay(main =>
        {
            Load(main, 40);
            Play(main, 16, 0);
            Play(main, 16, 20);

            Play(main, 16, 10);
            main.ApplyScenarioRewind([]);
            Assert.False(main.ReplayCommandBubbles.HasAny);

            Play(main, 16, 26);
            Assert.All(Seconds(11, 26), s => Assert.Single(main.ReplayCommandBubbles.For(Callsign(s))));
        });

    [AvaloniaFact]
    public void BackwardMove_ThenOwnForwardSeek_BubblesOnlyTheLastFourSeconds() =>
        WithReplay(main =>
        {
            Load(main, 40);
            Play(main, 1, 0);
            Play(main, 1, 20);
            Play(main, 1, 10);

            main.ApplyRewindResult(Rewound(), 40, "Rewound");

            AssertBubbledExactly(main, 40, Seconds(36, 40));
        });

    // A main view model with the toggle on for the body, the saved toggle put back after.
    private static void WithReplay(Action<MainViewModel> body)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        bool savedToggle = main.ShowReplayCommandBubbles;
        try
        {
            main.ShowReplayCommandBubbles = true;
            body(main);
        }
        finally
        {
            main.ShowReplayCommandBubbles = savedToggle;
        }
    }

    // One command a second, each to its own aircraft, from second 1 to the last.
    private static void Load(MainViewModel main, int lastSecond) =>
        main.RepopulateTerminalFromRecording([.. Seconds(1, lastSecond).Select(s => Command(Callsign(s), $"FH {s:D3}", s))]);

    // A sim-state update of a playing replay at the rate, at the position.
    private static void Play(MainViewModel main, int rate, double position) => main.ApplySimState(false, rate, position, true, TapeEnd);

    private static void AssertBubbledExactly(MainViewModel main, int lastSecond, IEnumerable<int> bubbled)
    {
        HashSet<int> expected = [.. bubbled];
        Assert.All(Seconds(1, lastSecond), s => Assert.Equal(expected.Contains(s) ? 1 : 0, main.ReplayCommandBubbles.For(Callsign(s)).Count));
    }

    private static IEnumerable<int> Seconds(int first, int last) => Enumerable.Range(first, last - first + 1);

    private static string Callsign(int second) => $"N{second}AB";

    private static RewindResultDto Rewound() => new(true, null, [], [], null, Aircraft: []);

    private static TerminalBroadcastDto Command(string callsign, string text, double elapsed) =>
        new("LA", "Command", callsign, text, DateTime.UnixEpoch, elapsed, null, false, null);
}

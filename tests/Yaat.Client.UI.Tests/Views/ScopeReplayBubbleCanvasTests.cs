using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Views;

// The Timeline Bar replay's command bubbles on the Scope: a recorded command line the replay reaches puts a bubble above-right of
// its aircraft's datablock, and a stack of three climbs upward with the newest on top and the tail on the bottom one.
public class ScopeReplayBubbleCanvasTests
{
    [AvaloniaFact]
    public async Task ReplayedCommand_PutsABubbleAboveRightOfTheDatablock()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        (ScopeView view, Window window, bool savedToggle) = Show(scope);
        try
        {
            Place(main, view.Canvas, "UAL238", 300, 300);
            Replay(main, [Command("UAL238", "FH 030", "LA", 9)], 10);
            Rebuild(view);

            ScopeTrack track = Assert.Single(view.Canvas.CurrentFrame.Tracks);
            Assert.NotEmpty(track.Block.Fields);
            ScopeReplayBubble bubble = Assert.Single(view.Canvas.CurrentReplayBubbles);
            Assert.Equal("RPO", bubble.Prefix);
            Assert.Equal("FH 030", bubble.Text);
            Assert.True(bubble.Rect.Left > track.Block.Bounds.Right, $"bubble {bubble.Rect} not right of block {track.Block.Bounds}");
            Assert.True(bubble.Rect.Bottom < track.Block.Bounds.Top, $"bubble {bubble.Rect} not above block {track.Block.Bounds}");
            Assert.NotNull(bubble.TailTip);
        }
        finally
        {
            Close(main, window, savedToggle);
        }
    }

    [AvaloniaFact]
    public async Task ThreeReplayedCommands_StackUpward_NewestOnTop()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeTestFixture.OpenScopeAsync();
        (ScopeView view, Window window, bool savedToggle) = Show(scope);
        try
        {
            Place(main, view.Canvas, "SWA789", 300, 300);
            Replay(main, [Command("SWA789", "DM 040", "LA", 8), Command("SWA789", "SPD 180", "CRC", 9), Command("SWA789", "CVA 29R", "LA", 10)], 10);
            Rebuild(view);

            IReadOnlyList<ScopeReplayBubble> bubbles = view.Canvas.CurrentReplayBubbles;
            Assert.Equal(["DM 040", "SPD 180", "CVA 29R"], bubbles.Select(b => b.Text));
            Assert.Equal("CRC", bubbles[1].Prefix);
            Assert.NotNull(bubbles[0].TailTip);
            Assert.Null(bubbles[1].TailTip);
            Assert.Null(bubbles[2].TailTip);
            Assert.True(bubbles[1].Rect.Bottom < bubbles[0].Rect.Top);
            Assert.True(bubbles[2].Rect.Bottom < bubbles[1].Rect.Top);
            Assert.Equal(bubbles[0].Rect.Left, bubbles[2].Rect.Left);
        }
        finally
        {
            Close(main, window, savedToggle);
        }
    }

    // The recorded log loads with the replay at 0, playback starts, and the replay position moves to the given second.
    private static void Replay(MainViewModel main, IReadOnlyList<TerminalBroadcastDto> log, double position)
    {
        main.ShowReplayCommandBubbles = true;
        main.RepopulateTerminalFromRecording(log);
        main.IsPlaybackMode = true;
        main.ScenarioElapsedSeconds = position;
    }

    private static TerminalBroadcastDto Command(string callsign, string text, string initials, double elapsed) =>
        new(initials, "Command", callsign, text, DateTime.UnixEpoch, elapsed, null, false, null);

    // The view in a window, with the toggle as it was, for Close to put back.
    private static (ScopeView View, Window Window, bool SavedToggle) Show(ScopeViewModel scope)
    {
        bool savedToggle = scope.Main.ShowReplayCommandBubbles;
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        return (view, window, savedToggle);
    }

    private static void Place(MainViewModel main, ScopeCanvas canvas, string callsign, double screenX, double screenY)
    {
        AircraftModel ac = ScopeTestFixture.AddAircraft(main, callsign, 5000);
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)screenX, (float)screenY);
        ac.Position = new LatLon(lat, lon);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Rebuild(ScopeView view)
    {
        view.Canvas.MarkDirty();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Close(MainViewModel main, Window window, bool savedToggle)
    {
        main.ShowReplayCommandBubbles = savedToggle;
        main.IsPlaybackMode = false;
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}

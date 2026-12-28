using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SkiaSharp;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Scope;
using Yaat.Sim;

namespace Yaat.Client.UI.Tests.Views;

// The Timeline Bar replay's command bubbles on the Ground view: a recorded command line the replay reaches puts a bubble
// above-right of its aircraft's ground datablock, a stack of three climbs upward with the newest on top, the toggle off shows
// none, and an aircraft whose datablock is hidden gets none.
public class GroundReplayBubbleCanvasTests
{
    [AvaloniaFact]
    public async Task ReplayedCommand_PutsABubbleAboveRightOfTheGroundDatablock()
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        (GroundCanvas canvas, Window window, bool savedToggle) = Show(main);
        try
        {
            AircraftModel ac = Place(main, "UAL238");
            Replay(main, [Command("UAL238", "TAXI 28R VIA C B", "LA", 9)], 10);

            SKRect block = canvas.DataBlockRect(ac);
            ScopeReplayBubble bubble = Assert.Single(canvas.CurrentReplayBubbles);
            Assert.Equal("UAL238", bubble.Callsign);
            Assert.Equal("RPO", bubble.Prefix);
            Assert.Equal("TAXI 28R VIA C B", bubble.Text);
            Assert.True(bubble.Rect.Left > block.Right, $"bubble {bubble.Rect} not right of block {block}");
            Assert.True(bubble.Rect.Bottom < block.Top, $"bubble {bubble.Rect} not above block {block}");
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
        MainViewModel main = await ScopeTestFixture.MainAsync();
        (GroundCanvas canvas, Window window, bool savedToggle) = Show(main);
        try
        {
            Place(main, "SWA789");
            Replay(main, [Command("SWA789", "PUSH", "LA", 8), Command("SWA789", "HOLD", "CRC", 9), Command("SWA789", "TAXI 28R", "LA", 10)], 10);

            IReadOnlyList<ScopeReplayBubble> bubbles = canvas.CurrentReplayBubbles;
            Assert.Equal(["PUSH", "HOLD", "TAXI 28R"], bubbles.Select(b => b.Text));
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

    [AvaloniaFact]
    public async Task ToggleOff_DrawsNoBubble()
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        (GroundCanvas canvas, Window window, bool savedToggle) = Show(main);
        try
        {
            Place(main, "UAL238");
            Replay(main, [Command("UAL238", "TAXI 28R", "LA", 9)], 10);
            Assert.Single(canvas.CurrentReplayBubbles);

            main.ShowReplayCommandBubbles = false;
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(canvas.CurrentReplayBubbles);
        }
        finally
        {
            Close(main, window, savedToggle);
        }
    }

    [AvaloniaFact]
    public async Task HiddenDatablock_DrawsNoBubble()
    {
        MainViewModel main = await ScopeTestFixture.MainAsync();
        (GroundCanvas canvas, Window window, bool savedToggle) = Show(main);
        try
        {
            Place(main, "UAL238");
            Place(main, "SWA789");
            Replay(main, [Command("UAL238", "TAXI 28R", "LA", 9), Command("SWA789", "HOLD", "LA", 9)], 10);

            canvas.ToggleHiddenDataBlock("UAL238");
            Assert.True(canvas.IsDataBlockHidden("UAL238"));

            ScopeReplayBubble bubble = Assert.Single(canvas.CurrentReplayBubbles);
            Assert.Equal("SWA789", bubble.Callsign);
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
        Dispatcher.UIThread.RunJobs();
    }

    private static TerminalBroadcastDto Command(string callsign, string text, string initials, double elapsed) =>
        new(initials, "Command", callsign, text, DateTime.UnixEpoch, elapsed, null, false, null);

    // A Ground view over the committed OAK layout, in a window whose DataContext is the main view model, as the app hosts it;
    // with the toggle as it was, for Close to put back.
    private static (GroundCanvas Canvas, Window Window, bool SavedToggle) Show(MainViewModel main)
    {
        bool savedToggle = main.ShowReplayCommandBubbles;
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.OakLayoutForClient);
        var view = new GroundView { DataContext = main.Ground };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            DataContext = main,
            Content = view,
        };
        window.Show();
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        GroundCanvas canvas = view.FindControl<GroundCanvas>("Canvas") ?? throw new InvalidOperationException("no ground canvas");
        canvas.SetStartWithAllHidden(false);
        return (canvas, window, savedToggle);
    }

    // An on-ground B738 at the layout's centre, added to the traffic the view draws.
    private static AircraftModel Place(MainViewModel main, string callsign)
    {
        var ac = new AircraftModel
        {
            Callsign = callsign,
            AircraftType = "B738",
            FlightRules = "IFR",
            TransponderMode = "C",
            IsOnGround = true,
            Position = new LatLon(main.Ground.AirportCenterLat, main.Ground.AirportCenterLon),
        };
        main.Aircraft.Add(ac);
        Dispatcher.UIThread.RunJobs();
        return ac;
    }

    private static void Close(MainViewModel main, Window window, bool savedToggle)
    {
        main.ShowReplayCommandBubbles = savedToggle;
        main.IsPlaybackMode = false;
        window.Close();
        Dispatcher.UIThread.RunJobs();
    }
}

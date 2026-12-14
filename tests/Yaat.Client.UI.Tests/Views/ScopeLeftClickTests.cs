using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using static Yaat.Client.UI.Tests.Helpers.ScopeTestFixture;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// A left click on a STARS-dialect track runs the entry in the preview, as CRC's HandleItemClicked does, once the entry needs
/// one clicked track: a supported STARS entry and a dot command with text run on the clicked track, which the run targets even
/// when another track was selected, and the preview clears. The two-click entries (the implied <c>*</c>'s <c>*T</c> line,
/// <c>MIN</c>), an ERAM entry and an ERAM-owned track's, an unsupported STARS entry, a lone dot, a <c>$</c> entry and an empty
/// preview keep filling and waiting as before.
/// </summary>
public class ScopeLeftClickTests
{
    private static async Task<(MainViewModel Main, ScopeViewModel Scope)> ScopeAsync(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await OpenScopeAsync();
        scope.ProfileKind = profile;
        // No server here: sends are stubbed and recorded by the view model itself.
        scope.YaatEntrySender = (_, _, _) => Task.CompletedTask;
        scope.EramEntrySender = _ => Task.FromResult(new ScopeEramEntryResultDto(true, ["ACCEPT"], null));
        return (main, scope);
    }

    private static async Task<(MainViewModel Main, ScopeViewModel Scope, ScopeView View, Window Window)> ShowScopeAsync(ScopeProfileKind profile)
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(profile);
        var view = new ScopeView { DataContext = scope };
        var window = new Window
        {
            Width = 800,
            Height = 600,
            Content = view,
        };
        window.Closed += (_, _) => scope.Dispose();
        window.Show();
        Settle(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        return (main, scope, view, window);
    }

    private static void Settle(Window window)
    {
        for (int i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void FocusCanvas(Window window, ScopeView view)
    {
        Point? inWindow = view.Canvas.TranslatePoint(new Point(20, view.Canvas.Bounds.Height / 2), window);
        Assert.NotNull(inWindow);
        window.MouseDown(inWindow.Value, MouseButton.Left);
        window.MouseUp(inWindow.Value, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void ClickTrack(Window window, ScopeView view, AircraftModel ac)
    {
        (float x, float y) = view.Canvas.Viewport.LatLonToScreen(ac.Position.Lat, ac.Position.Lon);
        Point? inWindow = view.Canvas.TranslatePoint(new Point(x, y), window);
        Assert.NotNull(inWindow);
        window.MouseDown(inWindow.Value, MouseButton.Left);
        window.MouseUp(inWindow.Value, MouseButton.Left);
        Settle(window);
    }

    private static AircraftModel AddOnScreen(MainViewModel main, ScopeCanvas canvas, string callsign, Point screen, double track)
    {
        (double lat, double lon) = canvas.Viewport.ScreenToLatLon((float)screen.X, (float)screen.Y);
        AircraftModel ac = AddAircraft(main, callsign, 5000);
        ac.Position = new LatLon(lat, lon);
        ac.TrueTrack = track;
        Dispatcher.UIThread.RunJobs();
        return ac;
    }

    // Two airborne tracks 10 NM apart on reciprocal tracks: a converging pair for MIN.
    private static void AddConvergingPair(MainViewModel main, string a, string b)
    {
        AircraftModel west = AddAircraft(main, a, 5000);
        west.Position = new LatLon(37.7, -122.3);
        west.TrueTrack = 90;
        AircraftModel east = AddAircraft(main, b, 6000);
        east.Position = new LatLon(37.7, -122.3 + (10.0 / (60.0 * Math.Cos(37.7 * Math.PI / 180.0))));
        east.TrueTrack = 270;
    }

    // A track the Mixed profile reads as ERAM's: an ERAM sector's owner and sector code.
    private static AircraftModel AddEramOwned(MainViewModel main, string callsign)
    {
        AircraftModel ac = AddAircraft(main, callsign, 5000);
        ac.Owner = "OAK_36_CTR";
        ac.OwnerSectorCode = "C36";
        return ac;
    }

    // A track the Mixed profile reads as STARS's: a STARS position's sector code.
    private static AircraftModel AddStarsOwned(MainViewModel main, string callsign)
    {
        AircraftModel ac = AddAircraft(main, callsign, 5000);
        ac.OwnerSectorCode = "1A";
        return ac;
    }

    /// <summary>A STARS entry needing one clicked track runs on it, as typing the callsign and pressing Enter does.</summary>
    [AvaloniaFact]
    public async Task AStarsEntry_RunsOnTheClickedTrack_AndThePreviewClears()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("AAL1 LDR 4", scope.LastSentEntryText);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>A dot command takes the clicked callsign appended and runs.</summary>
    [AvaloniaFact]
    public async Task ADotCommand_RunsWithTheClickedCallsignAppended()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, ".FF"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(".FF AAL1", scope.LastSentEntryText);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>On Mixed a STARS-owned track reads the entry as STARS's, so the click runs it as it does on the STARS profile.</summary>
    [AvaloniaFact]
    public async Task OnMixed_AStarsOwnedTrack_RunsTheEntry()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Mixed);
        using (scope)
        {
            AddStarsOwned(main, "AAL1");
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("AAL1 LDR 4", scope.LastSentEntryText);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>On Mixed an ERAM-owned track reads the entry as ERAM's: the click fills it and sends nothing.</summary>
    [AvaloniaFact]
    public async Task OnMixed_AnEramOwnedTrack_FillsOnly()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Mixed);
        using (scope)
        {
            AddEramOwned(main, "AAL1");
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("4 AAL1", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>Mixed with the EuroScope datablock reads a STARS-owned track as Mixed does: the click runs the entry on it.</summary>
    [AvaloniaFact]
    public async Task OnMixedWithTheEuroScopeDatablock_AStarsOwnedTrack_RunsTheEntry()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Mixed);
        using (scope)
        {
            scope.DatablockKind = ScopeDatablockKind.EuroScope;
            AddStarsOwned(main, "AAL1");
            Assert.True(ScopeKeyedEntry.Type(scope, "4"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("AAL1 LDR 4", scope.LastSentEntryText);
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>A dot command runs only where the display reads STARS for the track: on an ERAM-owned track it fills only.</summary>
    [AvaloniaFact]
    public async Task ADotCommand_OnAnEramDialectTrack_FillsOnly()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Mixed);
        using (scope)
        {
            AddEramOwned(main, "AAL1");
            Assert.True(ScopeKeyedEntry.Type(scope, ".FF"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(".FF AAL1", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>A lone dot is no dot command: the click fills it and sends nothing.</summary>
    [AvaloniaFact]
    public async Task ALoneDot_FillsOnly()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "."));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal(". AAL1", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>An ERAM entry is no STARS entry: the click fills the track and sends nothing, as before.</summary>
    [AvaloniaFact]
    public async Task AnEramEntry_FillsOnly()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Eram);
        using (scope)
        {
            AddAircraft(main, "UAL238", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "QQ 250"));
            Assert.Equal(ScopeEntryKind.Eram, scope.EntryReading.Kind);

            scope.LeftClickTrack("UAL238");
            await scope.LastEntryRun;

            Assert.Equal("QQ 250 UAL238", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A <c>$</c> YAAT command reads as the pilot command it is: the click fills it and sends nothing.</summary>
    [AvaloniaFact]
    public async Task APilotDollarEntry_FillsOnly()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "$FH 270"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("$AAL1 FH 270", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
        }
    }

    /// <summary>A STARS entry with no YAAT command and the implied <c>*</c> run nothing on the click: they fill and wait.</summary>
    [AvaloniaTheory]
    [InlineData("*", null, "* AAL1")]
    [InlineData("MAPS", "MAPS", "AAL1")]
    public async Task AnUnsupportedStarsEntry_FillsOnly(string typed, string? command, string entry)
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, typed));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal((command, entry), (scope.EntryKey?.Command, scope.EntryText));
            Assert.Null(scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>
    /// A bare entry that needs no track of its own runs on the click too: <c>+</c> clears scratchpad 2, so the click runs it,
    /// and the callsign its fill appends leaves the entry one the parser no longer reads, as a click then Enter did before.
    /// </summary>
    [AvaloniaFact]
    public async Task ABarePlusEntry_RunsOnTheClick()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "+"));

            scope.LeftClickTrack("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(StarsErrorText.NotSupported, scope.EntryResponse?.Message);
        }
    }

    /// <summary>The <c>*T</c> line takes the click as its anchor and waits; the next pick completes it, as before.</summary>
    [AvaloniaFact]
    public async Task AStarTLine_AnchorsOnTheClick_AndTheNextPickCompletesIt()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "UAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "*T"));

            scope.LeftClickTrack("UAL1");

            Assert.Equal(new RblPendingAnchor(RblEndpoint.OnAircraft("UAL1"), RblView.Scope, scope), main.Measure.Anchor);
            Assert.Equal("", scope.EntryText);
            Assert.Null(scope.EntryResponse);
            Assert.Empty(main.Measure.Lines);
            Assert.Null(scope.LastSentEntryText);

            scope.PickMeasurePoint(RblEndpoint.AtPoint(new LatLon(37.8, -122.0), ""));

            RangeBearingLine line = Assert.Single(main.Measure.Lines);
            Assert.Equal("UAL1", line.A.Callsign);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>MIN takes the first click as its first track and runs on the second, as before.</summary>
    [AvaloniaFact]
    public async Task MinSep_WaitsForTheSecondClick_ThenRuns()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddConvergingPair(main, "UAL1", "DAL2");
            Assert.True(ScopeKeyedEntry.Type(scope, "MIN"));

            scope.LeftClickTrack("UAL1");

            Assert.Equal(("MIN", "UAL1"), (scope.EntryKey?.Command, scope.EntryText));
            Assert.Null(scope.MinSep);
            Assert.Null(scope.EntryResponse);

            scope.LeftClickTrack("DAL2");
            await scope.LastEntryRun;

            Assert.Equal(("UAL1", "DAL2"), (scope.MinSep?.CallsignA, scope.MinSep?.CallsignB));
            Assert.Equal("", scope.EntryText);
        }
    }

    /// <summary>
    /// The run targets the clicked track whatever was selected before: an entry with no slew of its own is resolved against the
    /// selection at the run, which the click has already moved to that track.
    /// </summary>
    [AvaloniaFact]
    public async Task TheRun_TargetsTheClickedTrack_NotThePreviousSelection()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AircraftModel clicked = AddAircraft(main, "AAL1", 5000);
            AircraftModel selected = AddAircraft(main, "DAL2", 6000);
            main.SelectedAircraft = selected;
            string? targeted = null;
            scope.YaatEntrySender = (_, _, _) =>
            {
                targeted = main.SelectedAircraft?.Callsign;
                return Task.CompletedTask;
            };
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y"));

            scope.LeftClickTrack(clicked.Callsign);
            await scope.LastEntryRun;

            Assert.Equal("AAL1", targeted);
            Assert.Equal("AAL1 SP1", scope.LastSentEntryText);
        }
    }

    /// <summary>
    /// With nothing slewed the token after <c>MF Y</c> is a callsign, not text: <c>MF Y AAL1</c> clears AAL1's scratchpad 1,
    /// though AAL1 is short enough to be text for a slewed track.
    /// </summary>
    [AvaloniaFact]
    public async Task NoSlew_ShortCallsignToken_ClearsThatTracksScratchpad()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y AAL1"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal("AAL1 SP1", scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>With nothing slewed and no aircraft of that callsign, the entry answers NO TRK and sends nothing.</summary>
    [AvaloniaFact]
    public async Task NoSlew_CallsignTokenOfNoAircraft_AnswersNoTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "DAL2", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y UAL238"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(StarsErrorText.NoTrack, scope.EntryResponse?.Message);
        }
    }

    /// <summary>With a track slewed, the token is that track's scratchpad 1 text, whatever its length or shape.</summary>
    [AvaloniaFact]
    public async Task Slew_ShortToken_SetsTheSlewedTracksScratchpadText()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            main.SelectedAircraft = AddAircraft(main, "DAL2", 6000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y ABCD"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal("DAL2 SP1 ABCD", scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>A token of 5+ characters is sent as-is for the slewed track, as the sim's scratchpad check judges it.</summary>
    [AvaloniaFact]
    public async Task Slew_LongToken_SetsTheSlewedTracksScratchpadText()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            main.SelectedAircraft = AddAircraft(main, "DAL2", 6000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y UAL238"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Equal("DAL2 SP1 UAL238", scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>
    /// A clicked track is the slew whatever is selected: the body after <c>MF Y</c> is text for the clicked track, not for the
    /// one selected before the click.
    /// </summary>
    [AvaloniaFact]
    public async Task Slew_AClickedTrack_TakesTheTextNotTheSelection()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "DAL2", 5000);
            main.SelectedAircraft = AddAircraft(main, "UAL5", 6000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y AB"));

            scope.FillTrackAndRun("DAL2");
            await scope.LastEntryRun;

            Assert.Equal("DAL2 SP1 AB", scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>Bare <c>MF Y</c> names no track with nothing slewed: it answers NO TRK and sends nothing.</summary>
    [AvaloniaFact]
    public async Task NoSlew_BareScratchpad1_AnswersNoTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "DAL2", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(StarsErrorText.NoTrack, scope.EntryResponse?.Message);
        }
    }

    /// <summary>
    /// A click whose fill leaves the entry as it was appended no callsign: <c>MF Y AAL1</c> clicked on AAL1 keeps its token as
    /// that track's scratchpad text rather than clearing its scratchpad.
    /// </summary>
    [AvaloniaFact]
    public async Task Slew_ClickOnATrackTheEntryAlreadyNames_KeepsTheTokenAsText()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "AAL1", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y AAL1"));

            scope.FillTrackAndRun("AAL1");
            await scope.LastEntryRun;

            Assert.Equal("AAL1 SP1 AAL1", scope.LastSentEntryText);
            Assert.Null(scope.EntryResponse);
        }
    }

    /// <summary>With nothing slewed, a token that is no aircraft's callsign answers NO TRK and sends nothing.</summary>
    [AvaloniaFact]
    public async Task NoSlew_NonCallsignToken_AnswersNoTrack()
    {
        (MainViewModel main, ScopeViewModel scope) = await ScopeAsync(ScopeProfileKind.Stars);
        using (scope)
        {
            AddAircraft(main, "DAL2", 5000);
            Assert.True(ScopeKeyedEntry.Type(scope, "MF Y 12"));

            Assert.True(scope.ExecuteEntry());
            await scope.LastEntryRun;

            Assert.Null(scope.LastSentEntryText);
            Assert.Equal(StarsErrorText.NoTrack, scope.EntryResponse?.Message);
        }
    }

    /// <summary>A press with an empty preview is the track's own, as the canvas asks first: it selects and sends nothing.</summary>
    [AvaloniaFact]
    public async Task ALeftClick_WithAnEmptyPreview_SelectsOnly()
    {
        (MainViewModel main, ScopeViewModel scope, ScopeView view, Window window) = await ShowScopeAsync(ScopeProfileKind.Stars);
        try
        {
            AircraftModel ac = AddOnScreen(main, view.Canvas, "AAL1", new Point(300, 200), 90);
            Settle(window);
            FocusCanvas(window, view);
            Assert.False(scope.FillsOnLeftClick(ac.Callsign));

            ClickTrack(window, view, ac);
            await scope.LastEntryRun;

            Assert.Equal("AAL1", main.SelectedAircraft?.Callsign);
            Assert.Equal("", scope.EntryText);
            Assert.Null(scope.LastSentEntryText);
        }
        finally
        {
            window.Close();
        }
    }
}

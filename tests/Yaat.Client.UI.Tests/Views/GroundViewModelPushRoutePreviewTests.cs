using System.Collections.Specialized;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Helpers;
using Yaat.Client.ViewModels;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The Push route… preview of a B738 on OAK gate 26 with another on gate 27: an aircraft about, parked or holding, may cost
/// the planner a replan, so the plan is made in the background and its answer drawn when it lands.
/// </summary>
public class GroundViewModelPushRoutePreviewTests
{
    /// <summary>A stand on the north field, past the longest move a tug makes from the terminal.</summary>
    private const string FarStand = "SIG1";

    [AvaloniaFact]
    public async Task ParkedAircraftAbout_TheOldPreviewStandsUntilTheAnswerLands()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Assert.Null(draw.Ground.PushRoutePreview);
        Assert.Null(draw.Ground.PushRouteRefusal);
        await Landed(draw.Ground.PushRoutePreviewSettled);

        TugPlan shown = Assert.IsType<TugPlan>(draw.Ground.PushRoutePreview);
        Assert.Null(draw.Ground.PushRouteRefusal);
        AssertSamePlan(PlanTo(draw, draw.OnTe), shown);

        Assert.True(draw.Ground.AddPushWaypoint(draw.Far.Id));
        Assert.Same(shown, draw.Ground.PushRoutePreview);
        Assert.Null(draw.Ground.PushRouteRefusal);
        await Landed(draw.Ground.PushRoutePreviewSettled);

        Assert.Null(draw.Ground.PushRoutePreview);
        Assert.Contains("2000 ft", draw.Ground.PushRouteRefusal, StringComparison.Ordinal);
    }

    /// <summary>The target and its neighbour both waiting on their gates with a taxi clearance: the preview is the parked aircraft's.</summary>
    [AvaloniaFact]
    public async Task TaxisWaitingOnTheirGates_ThePreviewIsTheOneFromTheGate()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        TugPlan parked = PlanTo(draw, draw.OnTe);
        draw.Target.CurrentPhase = "Taxiing";
        draw.Neighbour.CurrentPhase = "Taxiing";

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        await Landed(draw.Ground.PushRoutePreviewSettled);

        AssertSamePlan(parked, Assert.IsType<TugPlan>(draw.Ground.PushRoutePreview));
    }

    [AvaloniaFact]
    public async Task TwoClicksInARow_ShowOnlyTheSecondsAnswer()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        List<TugPlan?> published = PublishedPreviews(draw.Ground);

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task first = draw.Ground.PushRoutePreviewSettled;
        Assert.False(first.IsCompleted);
        Assert.True(draw.Ground.AddPushWaypoint(draw.Far.Id));
        Task second = draw.Ground.PushRoutePreviewSettled;
        await Landed(Task.WhenAll(first, second));

        Assert.Empty(published);
        Assert.Contains("2000 ft", draw.Ground.PushRouteRefusal, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task CancelBeforeTheAnswer_LeavesNoPreview()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task pending = draw.Ground.PushRoutePreviewSettled;
        Assert.False(pending.IsCompleted);

        draw.Ground.CancelDrawRoute();
        await Landed(pending);

        Assert.Null(draw.Ground.PushRoutePreview);
        Assert.Null(draw.Ground.PushRouteRefusal);
        Assert.False(draw.Ground.IsDrawingRoute);
    }

    /// <summary>A right-click adds the last target and finishes in one go: the command waits for the answer to that very plan.</summary>
    [AvaloniaFact]
    public async Task AddThenFinish_ReturnsTheCommandOnceTheAnswerLands_AndPlansOnce()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        List<TugPlan?> published = PublishedPreviews(draw.Ground);

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task pending = draw.Ground.PushRoutePreviewSettled;
        Task<string?> finish = draw.Ground.FinishPushRouteAsync();

        Assert.False(finish.IsCompleted);
        Assert.Same(pending, draw.Ground.PushRoutePreviewSettled);
        Assert.Empty(published);
        Assert.True(draw.Ground.IsDrawingRoute);

        Assert.Equal($"PUSH #{draw.OnTe.Id}", await Finished(finish));

        // The one answer, then the drawing's end.
        Assert.Collection(published, Assert.NotNull, Assert.Null);
        Assert.Same(pending, draw.Ground.PushRoutePreviewSettled);
        Assert.False(draw.Ground.IsDrawingRoute);
    }

    [AvaloniaFact]
    public async Task FinishWhilePending_DoesNotSendARefusedMove()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Assert.True(draw.Ground.AddPushWaypoint(draw.Far.Id));

        Task<string?> finish = draw.Ground.FinishPushRouteAsync();
        Assert.False(finish.IsCompleted);

        Assert.Null(await Finished(finish));
        Assert.True(draw.Ground.IsDrawingRoute);
        Assert.Contains("2000 ft", draw.Ground.PushRouteRefusal, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task CancelWhileAFinishWaits_SendsNothing()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task<string?> finish = draw.Ground.FinishPushRouteAsync();
        Assert.False(finish.IsCompleted);

        draw.Ground.CancelDrawRoute();

        Assert.Null(await Finished(finish));
        Assert.Null(draw.Ground.PushRoutePreview);
        Assert.False(draw.Ground.IsDrawingRoute);
    }

    [AvaloniaFact]
    public async Task ASecondFinishWhileOneWaits_SendsNothingTwice()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task<string?> first = draw.Ground.FinishPushRouteAsync();
        Assert.False(first.IsCompleted);

        Task<string?> second = draw.Ground.FinishPushRouteAsync();

        Assert.Null(await Finished(second));
        Assert.Equal($"PUSH #{draw.OnTe.Id}", await Finished(first));
    }

    /// <summary>What a waiting finish is overtaken by: none of them is the drawing the finish was given on.</summary>
    public enum Overtaken
    {
        NewWaypoint,
        Undo,
        SelectionChange,
        NewDrawing,
    }

    [AvaloniaTheory]
    [InlineData(Overtaken.NewWaypoint)]
    [InlineData(Overtaken.Undo)]
    [InlineData(Overtaken.SelectionChange)]
    [InlineData(Overtaken.NewDrawing)]
    public async Task DrawingChangedWhileAFinishWaits_SendsNothing(Overtaken by)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Task<string?> finish = FinishWaiting(draw);

        switch (by)
        {
            case Overtaken.NewWaypoint:
                Assert.True(draw.Ground.AddPushWaypoint(draw.Far.Id));
                break;
            case Overtaken.Undo:
                draw.Ground.UndoPushWaypoint();
                break;
            case Overtaken.SelectionChange:
                draw.Main.SelectedAircraft = draw.Neighbour;
                break;
            case Overtaken.NewDrawing:
                draw.Ground.StartPushRoute(draw.Neighbour);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(by), by, "Unknown change");
        }

        Assert.Null(await Finished(finish));
        Assert.Equal(by != Overtaken.SelectionChange, draw.Ground.IsDrawingRoute);
    }

    /// <summary>The answer is kept before it is shown: a subscriber that throws on it neither hangs the finish nor sends the move.</summary>
    [AvaloniaFact]
    public async Task ASubscriberThrowingOnARefusal_EndsTheFinish_AndNothingIsSent()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        await Landed(draw.Ground.PushRoutePreviewSettled);
        Assert.NotNull(draw.Ground.PushRoutePreview);

        int thrown = 0;
        draw.Ground.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GroundViewModel.PushRoutePreview))
            {
                thrown++;
                throw new InvalidOperationException("a subscriber that fails on the preview");
            }
        };
        static void swallow(object _, DispatcherUnhandledExceptionEventArgs e) => e.Handled = true;
        Dispatcher.UIThread.UnhandledException += swallow;
        try
        {
            Assert.True(draw.Ground.AddPushWaypoint(draw.Far.Id));
            Task<string?> finish = draw.Ground.FinishPushRouteAsync();
            Assert.False(finish.IsCompleted);

            Assert.Null(await Finished(finish));
            Assert.Equal(1, thrown);
            Assert.Null(await Finished(draw.Ground.FinishPushRouteAsync()));
            Assert.True(draw.Ground.IsDrawingRoute);
        }
        finally
        {
            Dispatcher.UIThread.UnhandledException -= swallow;
        }
    }

    /// <summary>How the aircraft a push is drawn for leaves the list while another one is selected.</summary>
    public enum Departure
    {
        Deleted,
        ScenarioRewind,
        TimelineRewind,
        ScenarioLoadedByAnotherMember,
        RoomWithNoScenario,
        ScenarioCleared,
        RecordingLoaded,
    }

    /// <summary>
    /// The drawing is over by the time the list is emptied, not merely once something later in the same change, such as a cleared
    /// layout, ends it.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(Departure.Deleted)]
    [InlineData(Departure.ScenarioRewind)]
    [InlineData(Departure.TimelineRewind)]
    [InlineData(Departure.ScenarioLoadedByAnotherMember)]
    [InlineData(Departure.RoomWithNoScenario)]
    [InlineData(Departure.ScenarioCleared)]
    [InlineData(Departure.RecordingLoaded)]
    public async Task DrawnAircraftLeavingTheList_WhileAFinishWaits_SendsNothing(Departure departure)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        draw.Main.SelectedAircraft = draw.Neighbour;
        draw.Ground.StartPushRoute(draw.Target);
        Task<string?> finish = FinishWaiting(draw);
        bool? drawingWhenEmptied = null;
        draw.Main.Aircraft.CollectionChanged += (_, e) =>
            drawingWhenEmptied = e.Action == NotifyCollectionChangedAction.Reset ? draw.Ground.IsDrawingRoute : drawingWhenEmptied;

        switch (departure)
        {
            case Departure.Deleted:
                draw.Main.OnAircraftDeleted(draw.Target.Callsign);
                break;
            case Departure.ScenarioRewind:
                draw.Main.ApplyScenarioRewind([]);
                break;
            case Departure.TimelineRewind:
                draw.Main.ApplyRewindResult(new RewindResultDto(true, null, [], [], SessionStartUtc: null), 30, "Rewound to 00:30");
                break;
            case Departure.ScenarioLoadedByAnotherMember:
                draw.Main.OnScenarioLoaded(new ScenarioLoadedDto("scenario-2", "OAK Ground", "OAK", true, 1, [], [], [], SessionStartUtc: null));
                break;
            case Departure.RoomWithNoScenario:
                draw.Main.ApplyRoomState(RoomWithNoScenario());
                break;
            case Departure.ScenarioCleared:
                draw.Main.ClearScenarioState();
                break;
            case Departure.RecordingLoaded:
                draw.Main.ApplyRecordingResult(new RewindResultDto(true, null, [], [], null, [], "scenario-3", "OAK Ground", "OAK"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(departure), departure, "Unknown departure");
        }

        Assert.Null(await Finished(finish));
        Assert.Equal(departure == Departure.Deleted ? null : false, drawingWhenEmptied);
        Assert.False(draw.Ground.IsDrawingRoute);
    }

    [AvaloniaFact]
    public async Task AnotherAircraftDeleted_TheDrawingGoesOn()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Task<string?> finish = FinishWaiting(draw);

        draw.Main.OnAircraftDeleted(draw.Neighbour.Callsign);

        Assert.Equal($"PUSH #{draw.OnTe.Id}", await Finished(finish));
    }

    /// <summary>Every way the layout the drawing lies on is replaced or cleared.</summary>
    public enum LayoutSwap
    {
        Loaded,
        Cleared,
        Mirrored,
        SetForTesting,
        DomainSetForTesting,
    }

    [AvaloniaTheory]
    [InlineData(LayoutSwap.Loaded)]
    [InlineData(LayoutSwap.Cleared)]
    [InlineData(LayoutSwap.Mirrored)]
    [InlineData(LayoutSwap.SetForTesting)]
    [InlineData(LayoutSwap.DomainSetForTesting)]
    public async Task LayoutSwappedWhileAFinishWaits_SendsNothing(LayoutSwap swap)
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        Task<string?> finish = FinishWaiting(draw);

        switch (swap)
        {
            case LayoutSwap.Loaded:
                draw.Ground.ApplyLoadedLayout(MenuGoldenFixtures.SfoLayoutForClient);
                break;
            case LayoutSwap.Cleared:
                draw.Ground.ClearLayout();
                break;
            case LayoutSwap.Mirrored:
                (_, MainViewModel other, _) = ClientMenuHostGroundTests.AtGate26(OakPushTargetSeedCopy.NoSeed());
                draw.Ground.MirrorLayoutFrom(other.Ground);
                break;
            case LayoutSwap.SetForTesting:
                draw.Ground.SetLayoutForTesting(MenuGoldenFixtures.SfoLayoutForClient);
                break;
            case LayoutSwap.DomainSetForTesting:
                draw.Ground.SetDomainLayoutForTesting(MenuGoldenFixtures.OakLayoutForSim);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(swap), swap, "Unknown swap");
        }

        Assert.Null(await Finished(finish));
        Assert.False(draw.Ground.IsDrawingRoute);
    }

    /// <summary>An aircraft holding after its push can be planned around too, so it alone sends the plan to the background.</summary>
    [AvaloniaFact]
    public async Task OnlyAHoldingAircraftAbout_TheClickReturnsWithThePlanPending()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        draw.Neighbour.CurrentPhase = "Holding After Pushback";

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));

        Assert.False(draw.Ground.PushRoutePreviewSettled.IsCompleted);
        Assert.Null(draw.Ground.PushRoutePreview);
        Assert.Null(draw.Ground.PushRouteRefusal);
        await Landed(draw.Ground.PushRoutePreviewSettled);
        Assert.True((draw.Ground.PushRoutePreview is not null) || (draw.Ground.PushRouteRefusal is not null));
    }

    /// <summary>
    /// The node menu offers Push route… to a node the tug can reach, whoever is parked about: with the neighbour moved onto
    /// the aircraft itself every push is refused, and the refusal shows after the click instead.
    /// </summary>
    [AvaloniaFact]
    public void CanPushRouteTo_LooksPastParkedAircraft()
    {
        using IDisposable navScope = NavigationDatabase.ScopedOverride(MenuGoldenFixtures.EnsureNavData());
        PushDraw draw = StartDraw();
        draw.Neighbour.Position = draw.Target.Position;

        Assert.True(draw.Ground.CanPushRouteTo(draw.Target, draw.OnTe.Id));
        Assert.False(draw.Ground.CanPushRouteTo(draw.Target, draw.Far.Id));

        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Assert.Contains(ClientMenuHostGroundTests.Gate27Neighbour, draw.Ground.PushRouteRefusal, StringComparison.Ordinal);
    }

    private static RoomStateDto RoomWithNoScenario() =>
        new(
            RoomId: "ROOM-B",
            CreatorInitials: "CX",
            CreatorArtccId: "ZOA",
            Members: [],
            ScenarioName: null,
            ScenarioId: null,
            IsPaused: true,
            SimRate: 1.0,
            PrimaryAirportId: null,
            AllAircraft: [],
            AircraftGenerators: [],
            VfrArrivalGenerators: [],
            OverflightGenerators: [],
            Positions: [],
            ActiveRunways: [],
            ToweredAirports: [],
            SessionStartUtc: null,
            EramCrrGroups: null
        );

    /// <summary>A push route being drawn off gate 26: the aircraft, its neighbour, a TE node the tug reaches and a stand it does not.</summary>
    private sealed record PushDraw(MainViewModel Main, AircraftModel Target, AircraftModel Neighbour, GroundNode OnTe, GroundNode Far)
    {
        internal GroundViewModel Ground => Main.Ground;
    }

    private static PushDraw StartDraw()
    {
        AircraftModel neighbour = ClientMenuHostGroundTests.ParkedAt("27", ClientMenuHostGroundTests.Gate27Neighbour);
        (AircraftModel target, MainViewModel main, _) = ClientMenuHostGroundTests.AtGate26(OakPushTargetSeedCopy.NoSeed(), neighbour);
        AirportGroundLayout layout = main.Ground.DomainLayout!;
        GroundNode onTe = Assert.IsType<GroundNode>(layout.FindExitByTaxiway(target.Position, "TE"));
        GroundNode far = Assert.IsType<GroundNode>(layout.FindParkingByName(FarStand));
        main.Ground.StartPushRoute(target);
        return new PushDraw(main, target, neighbour, onTe, far);
    }

    /// <summary>Adds the target the tug reaches and finishes: the finish waits for the plan's answer.</summary>
    private static Task<string?> FinishWaiting(PushDraw draw)
    {
        Assert.True(draw.Ground.AddPushWaypoint(draw.OnTe.Id));
        Task<string?> finish = draw.Ground.FinishPushRouteAsync();
        Assert.False(finish.IsCompleted);
        return finish;
    }

    /// <summary>What the simulation would plan for the push to <paramref name="node"/>, the parked neighbour in its view.</summary>
    private static TugPlan PlanTo(PushDraw draw, GroundNode node)
    {
        AirportGroundLayout layout = draw.Ground.DomainLayout!;
        NeighbourCandidate subject = GroundViewModel.TugCandidateOf(draw.Target);
        NeighbourCandidate[] others = [subject, GroundViewModel.TugCandidateOf(draw.Neighbour)];
        (List<TugGoal>? goals, double? facingTrueDeg, string? goalRefusal) = GroundViewModel.ResolvePushPreviewGoals(
            layout,
            draw.Target,
            [PushDestination.AtNode(node.Id, null)]
        );
        Assert.Null(goalRefusal);
        var request = new TugRequest
        {
            Start = new PushbackPose(draw.Target.Position, draw.Target.Heading.Degrees),
            StartsAtStand = true,
            StandName = null,
            Footprint = AircraftFootprint.FromType(draw.Target.AircraftType),
            MovementArea = MovementAreaClassification.For(layout),
            Goals = goals!,
            ParkedNeighbours = TugParkedNeighbours.Build(subject, others),
            DistantNeighbours = TugParkedNeighbours.BuildDistant(subject, others),
            FinalFacingTrueDeg = facingTrueDeg,
            PreviousKind = null,
            Forced = false,
        };
        TugPlan? plan = TugMovePlanner.Plan(layout, request, out string refusal);
        Assert.True(plan is not null, refusal);
        return plan;
    }

    private static void AssertSamePlan(TugPlan expected, TugPlan actual)
    {
        Assert.Equal(expected.Moves.Select(m => m.Move), actual.Moves.Select(m => m.Move));
        Assert.Equal(expected.End, actual.End);
    }

    /// <summary>Every preview the view model shows from now on, in order, null when it clears one.</summary>
    private static List<TugPlan?> PublishedPreviews(GroundViewModel ground)
    {
        var published = new List<TugPlan?>();
        ground.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GroundViewModel.PushRoutePreview))
            {
                published.Add(ground.PushRoutePreview);
            }
        };
        return published;
    }

    private static async Task<string?> Finished(Task<string?> finish)
    {
        await HangGuard.AwaitOrHangAsync(finish, "finishing the push route");
        return await finish;
    }

    private static Task Landed(Task preview) => HangGuard.AwaitOrHangAsync(preview, "the push route preview");
}

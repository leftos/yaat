using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-684: a CROSS that names a runway crossing and a hold-short is all or nothing. The crossing half and the
/// hold-short half are both planned before either is applied, so a refused hold-short leaves the runway's bar exactly
/// as it found it — uncleared.
///
/// The rig is KOAK: a C700 at JSX1 cleared <c>RWY 30 TAXI C B W</c>, taxiway B crossing both north-field parallels
/// (28R, then 28L) on the way south to runway 30, with AutoCross off so neither crossing starts cleared. "Nothing
/// changed" is asserted by snapshotting every bar's identity and the state the two halves write, before and after.
/// </summary>
public class CrossHoldShortAtomicityTests(ITestOutputHelper output)
{
    private const string Callsign = "N684AT";

    /// <summary>JSX1 → runway 30, crossing 28R and then 28L on taxiway B.</summary>
    private const string Taxi = "RWY 30 TAXI C B W";

    private sealed record Rig(SimulationEngine Engine, AircraftState Aircraft, TaxiRoute Route);

    /// <summary>The rig, or null when navdata or the KOAK layout is unavailable.</summary>
    private Rig? SetUp()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout("OAK");
        if (layout is null)
        {
            output.WriteLine("SKIP: KOAK layout unavailable");
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "yaat-684-cross-hs-atomicity",
            ScenarioName = "CROSS runway HS target is all or nothing",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };

        CommandResult taxi = engine.SendCommand(Callsign, Taxi);
        Assert.True(taxi.Success, $"{Taxi} was rejected: {taxi.Message}");
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        return new Rig(engine, aircraft, route);
    }

    /// <summary>The route's bar for <paramref name="runway"/> — a crossing, or one a hold short has since re-armed.</summary>
    private static HoldShortPoint CrossingBar(TaxiRoute route, string runway) =>
        Assert.Single(
            route.HoldShortPoints,
            h => (h.Reason != HoldShortReason.DestinationRunway) && (h.TargetName is { } name) && RunwayIdentifier.Parse(name).Contains(runway)
        );

    /// <summary>Every bar's identity and the state the crossing and hold-short halves write, in list order.</summary>
    private static string State(TaxiRoute route) =>
        string.Join(
            "; ",
            route.HoldShortPoints.Select(h =>
                $"{h.NodeId}:{h.TargetName}:{h.Reason}:{h.IsCleared}:{h.ClearedByAutoCross}:{h.WindowJudged}:{h.StopMoved}"
            )
        );

    /// <summary>A taxiway from the brief's candidate list that no segment of the route runs on.</summary>
    private static string OffRouteTaxiway(TaxiRoute route)
    {
        HashSet<string> onRoute = [.. route.Segments.Select(s => s.TaxiwayName)];
        foreach (string candidate in new[] { "K", "M", "W", "J" })
        {
            if (!onRoute.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"every candidate taxiway is a segment of the route ({string.Join(", ", onRoute)})");
    }

    /// <summary>Clears 28R and ticks until the aircraft has taxied past its bar, still short of the 28L bar ahead.</summary>
    private static void Cross28RAndPassIt(Rig rig)
    {
        HoldShortPoint bar28R = CrossingBar(rig.Route, "28R");
        int barSegment = rig.Route.SegmentIndexAhead(bar28R.NodeId);
        Assert.True(barSegment < rig.Route.Segments.Count, "the 28R crossing is not ahead on the route");

        CommandResult cross = rig.Engine.SendCommand(Callsign, "CROSS 28R");
        Assert.True(cross.Success, cross.Message);

        bool passed = false;
        for (int second = 0; (second < 600) && !passed; second++)
        {
            rig.Engine.TickOneSecond();
            passed = rig.Route.CurrentSegmentIndex > barSegment;
        }

        Assert.True(passed, $"the aircraft never taxied past the 28R crossing; segment {rig.Route.CurrentSegmentIndex} of bar {barSegment}");
        Assert.True(bar28R.IsCleared, "the CROSS 28R clearance did not survive the crossing");
        Assert.True(
            rig.Route.SegmentIndexAhead(CrossingBar(rig.Route, "28L").NodeId) < rig.Route.Segments.Count,
            "the 28L crossing is no longer ahead of the aircraft"
        );
    }

    [Fact]
    public void CrossAndValidHoldShort_CrossingClearedAndHoldArmed()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 28R HS 28L");

        Assert.True(result.Success, result.Message);
        Assert.True(CrossingBar(rig.Route, "28R").IsCleared, "the 28R crossing was not pre-cleared");
        HoldShortPoint bar28L = CrossingBar(rig.Route, "28L");
        Assert.False(bar28L.IsCleared, "the 28L hold short must stop the aircraft");
        Assert.Equal(HoldShortReason.ExplicitHoldShort, bar28L.Reason);
    }

    [Fact]
    public void CrossOfARunwayNotOnTheRoute_ChangesNothing()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 01L HS 28L");

        Assert.False(result.Success);
        Assert.Contains("No hold-short for 01L in taxi route", result.Message);
        Assert.Equal(before, State(rig.Route));
    }

    [Fact]
    public void CrossOfTheDestinationRunway_ChangesNothing()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 30 HS 28L");

        Assert.False(result.Success);
        Assert.Contains("Cannot cross destination runway", result.Message);
        Assert.Equal(before, State(rig.Route));
    }

    [Fact]
    public void CrossWithAHoldShortOffTheRoute_LeavesTheCrossingUncleared()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        string taxiway = OffRouteTaxiway(rig.Route);
        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, $"CROSS 28R HS {taxiway}");

        Assert.False(result.Success);
        Assert.Contains($"No match for HS {taxiway} in taxi route", result.Message);
        Assert.Equal(before, State(rig.Route));
        Assert.False(CrossingBar(rig.Route, "28R").IsCleared, "the refused CROSS left 28R pre-cleared");
    }

    [Fact]
    public void CrossWithAHoldShortOnARunwayAlreadyEntered_LeavesTheCrossingUncleared()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        Cross28RAndPassIt(rig);

        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 28L HS 28R");

        Assert.False(result.Success);
        Assert.Contains("Already entered RWY 28R", result.Message);
        Assert.Equal(before, State(rig.Route));
        Assert.False(CrossingBar(rig.Route, "28L").IsCleared, "the refused CROSS left 28L pre-cleared");
    }

    [Fact]
    public void CrossWhoseSecondHoldShortFails_LeavesTheCrossingUnclearedAndTheFirstTargetUnarmed()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        Cross28RAndPassIt(rig);

        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 28L HS W 28R");

        Assert.False(result.Success);
        Assert.Contains("Already entered RWY 28R", result.Message);
        Assert.Equal(before, State(rig.Route));
        Assert.False(CrossingBar(rig.Route, "28L").IsCleared, "the refused CROSS left 28L pre-cleared");
    }

    [Fact]
    public void HoldShortOnlyCrossWhoseTargetFails_ChangesNothing()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        string before = State(rig.Route);
        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS HS 09L");

        Assert.False(result.Success);
        Assert.Contains("No match for HS 09L in taxi route", result.Message);
        Assert.Equal(before, State(rig.Route));
    }

    [Fact]
    public void CrossAndHoldShortOfTheSameRunway_EndsWithTheBarArmed()
    {
        if (SetUp() is not { } rig)
        {
            return;
        }

        CommandResult result = rig.Engine.SendCommand(Callsign, "CROSS 28L HS 28L");

        Assert.True(result.Success, result.Message);
        HoldShortPoint bar28L = CrossingBar(rig.Route, "28L");
        Assert.Equal(HoldShortReason.ExplicitHoldShort, bar28L.Reason);
        Assert.False(bar28L.IsCleared, "the hold short named after the crossing must win");
    }

    [Fact]
    public void CrossWithNoTaxiRoute_IsRefusedAndAssignsNothing()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        var groundData = new TestAirportGroundData();
        AirportGroundLayout? layout = groundData.GetLayout("OAK");
        if (layout is null)
        {
            output.WriteLine("SKIP: KOAK layout unavailable");
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);

        CommandResult result = engine.SendCommand(Callsign, "CROSS 28R HS 28L");

        Assert.False(result.Success);
        Assert.Equal("No taxi route assigned", result.Message);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
    }
}

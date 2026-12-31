using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// <c>PUSHP</c> given to an aircraft that taxied and stopped on a taxiway, at SFO: the tug moves it back along the taxiway
/// past a crossing taxiway behind it, dropping its taxi route and any hold; a rolling aircraft, one at a runway and one whose
/// push the planner refuses keep what they were doing.
/// </summary>
public class PushTaxiingAircraftTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";
    private const string Other = "UAL2";
    private const string Narrowbody = "B738";
    private const string Taxiway = "A";
    private const string Spot = "2";
    private const string TaxiAlongA = "TAXI A E B Z S S3 10R";
    private const string CannotPushFromHere = "Unable, cannot push from here";
    private const string StillTaxiing = "Unable, still taxiing; HOLD first";
    private const string RouteCleared = "(taxi route cleared)";
    private const string TakeoffDropped = "(dropped: takeoff clearance for 10R)";
    private const string LineUpDropped = "(dropped: line up and wait clearance for 10R)";

    /// <summary>The tick budget for any one stage, seconds.</summary>
    private const int BudgetSeconds = 600;

    /// <summary>How far off the taxiway's centreline an aircraft may be and still be on it, feet.</summary>
    private const double OnTaxiwayFt = 5.0;

    /// <summary>How far abeam a junction or node of the taxiway may lie and still be behind or ahead of the aircraft along it, feet.</summary>
    private const double AbeamFt = 150.0;

    /// <summary>The step the line to a point behind is sampled for a runway in, feet.</summary>
    private const double RunwaySampleFt = 25.0;

    /// <summary>How long a tow runs before it is captured mid-push, seconds.</summary>
    private const int MidTowSeconds = 30;

    /// <summary>How long a tow is watched beside the traffic behind it, seconds.</summary>
    private const int TrafficWatchSeconds = 180;

    /// <summary>How far ahead of the spot the pusher is when the traffic behind it starts to taxi, feet.</summary>
    private const double TrailStartFt = 600.0;

    /// <summary>How near the pusher the traffic behind it is told to hold, feet.</summary>
    private const double TrailHoldFt = 200.0;

    /// <summary>How far the tug has to move an aircraft to have moved it, feet.</summary>
    private const double MovedFt = 20.0;

    private const string ParkedAtSfo = """
        {
          "id": "test",
          "name": "Test",
          "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "ac1",
              "aircraftId": "UAL1",
              "aircraftType": "B738",
              "startingConditions": { "type": "Parking", "parking": "A4" },
              "flightplan": { "rules": "IFR", "departure": "KSFO", "destination": "KLAX" },
              "airportId": "SFO"
            }
          ]
        }
        """;

    [Fact]
    public void Pushp_StoppedTaxierOnItsTaxiway_PushesBackPastThePoint()
    {
        if (TaxiAndHold() is not var (ground, aircraft))
        {
            return;
        }

        Junction point = PointBehind(ground.Layout, aircraft, Taxiway);
        LatLon start = aircraft.Position;
        TrueHeading nose = aircraft.TrueHeading;

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, point.Name));

        Assert.True(result.Success, result.Message);
        Assert.EndsWith(RouteCleared, result.Message, StringComparison.Ordinal);
        Assert.Null(aircraft.Ground.Hold);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
        Assert.True(FlyToRest(ground.Engine) > 0, "the tow never came to rest");

        LatLon noseAt = AircraftBody.Of(Narrowbody).PointOf(AircraftBodyPart.Nose, aircraft.Position, aircraft.TrueHeading.Degrees);
        double movedFt = AlongFt(aircraft.Position, start, nose);
        double nosePastFt = -AlongFt(noseAt, point.Node.Position, nose);
        output.WriteLine($"moved {movedFt:F0} ft, nose {nosePastFt:F0} ft past {point.Name}");
        Assert.True(movedFt < 0.0, $"the aircraft moved {movedFt:F0} ft ahead, not back");
        Assert.True(nosePastFt > 0.0, $"the nose stopped {-nosePastFt:F0} ft short of {point.Name}");
        Assert.True(OffTaxiwayFt(ground.Layout, aircraft) <= OnTaxiwayFt, "the tow left the taxiway's centreline");
    }

    [Fact]
    public void Pushp_RollingTaxier_IsRefusedUntilHeld()
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return;
        }

        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name));

        Assert.False(result.Success, result.Message);
        Assert.Equal(StillTaxiing, result.Message);
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Same(route, aircraft.Ground.AssignedTaxiRoute);
    }

    [Fact]
    public void Pushp_HoldingShortOfARunway_IsRefused()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnAtSpot(ground, Pusher, Narrowbody, Spot);
        Assert.True(Send(ground.Engine, "TAXI A A1 1R").Success);
        Assert.True(
            SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.Phases?.CurrentPhase is HoldingShortPhase, BudgetSeconds, null) > 0,
            "the taxi never reached the runway's hold short"
        );

        CommandResult result = Send(ground.Engine, "PUSHP A1 A N");

        Assert.False(result.Success, result.Message);
        Assert.Equal(CannotPushFromHere, result.Message);
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotNull(aircraft.Ground.AssignedTaxiRoute);
    }

    [Fact]
    public void Pushp_HoldingInPositionOnARunway_IsRefused()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Pusher,
            Narrowbody,
            (crossing.BeyondNode, AcrossRunway(crossing)),
            new HoldingInPositionPhase()
        );

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, SfoGroundHarness.CrossingTaxiway, Taxiway));

        Assert.False(result.Success, result.Message);
        Assert.Equal(CannotPushFromHere, result.Message);
        Assert.IsType<HoldingInPositionPhase>(aircraft.Phases?.CurrentPhase);
    }

    /// <summary>
    /// Taxied off the far side of a runway and held there, the only taxiway behind lies across the runway: the planner refuses,
    /// and the hold, the route and the phase stay as they were.
    /// </summary>
    [Fact]
    public void Pushp_RunwayBehind_IsRefusedAndChangesNothing()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        const string F = SfoGroundHarness.CrossingTaxiway;
        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Pusher,
            Narrowbody,
            (crossing.FarBar, AcrossRunway(crossing)),
            new HoldingInPositionPhase()
        );
        Assert.True(Send(ground.Engine, "TAXI F RWY 28L CROSS 1R").Success);
        Assert.True(SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.GroundSpeed > 3.0, BudgetSeconds, null) > 0, "the taxi never rolled");
        HoldToRest(ground.Engine, aircraft);
        HoldDirective? hold = aircraft.Ground.Hold;
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        Phase? phase = aircraft.Phases?.CurrentPhase;
        Assert.NotNull(hold);
        Assert.NotNull(route);
        Junction beyond = JunctionsBehind(ground.Layout, aircraft, F).First(j => RunwayBetween(aircraft.Position, j.Node.Position));

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, F, beyond.Name));

        Assert.False(result.Success, result.Message);
        Assert.Contains("runway", result.Message);
        Assert.Same(hold, aircraft.Ground.Hold);
        Assert.Same(route, aircraft.Ground.AssignedTaxiRoute);
        Assert.Same(phase, aircraft.Phases?.CurrentPhase);
    }

    [Fact]
    public void Pushp_UnderHoldPosition_Moves()
    {
        if (TaxiAndHold() is not var (ground, aircraft))
        {
            return;
        }

        Assert.NotNull(aircraft.Ground.Hold);
        LatLon start = aircraft.Position;
        Assert.True(Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name)).Success);

        int second = SfoGroundHarness.TickUntil(ground.Engine, () => DistanceFt(start, aircraft.Position) > MovedFt, BudgetSeconds, null);

        Assert.True(second > 0, "the held aircraft accepted the push and never moved");
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
    }

    [Theory]
    [InlineData("CTO", TakeoffDropped)]
    [InlineData("LUAW", LineUpDropped)]
    public void Pushp_StoredDepartureClearance_IsNamedAsDropped(string clearance, string note)
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return;
        }

        Assert.True(Send(ground.Engine, clearance).Success);
        HoldToRest(ground.Engine, aircraft);
        Assert.NotNull(aircraft.Phases?.DepartureClearance);

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name));

        Assert.True(result.Success, result.Message);
        Assert.EndsWith($"{note} {RouteCleared}", result.Message, StringComparison.Ordinal);
        Assert.Null(aircraft.Phases?.DepartureClearance);
    }

    [Fact]
    public void Pushp_NoStoredClearance_NamesNothingDropped()
    {
        if (TaxiAndHold() is not var (ground, aircraft))
        {
            return;
        }

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name));

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("dropped", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pushp_Refused_DropsNoStoredClearance()
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return;
        }

        Assert.True(Send(ground.Engine, "CTO").Success);
        DepartureClearanceInfo? stored = aircraft.Phases?.DepartureClearance;
        Assert.NotNull(stored);

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name));

        Assert.False(result.Success, result.Message);
        Assert.DoesNotContain("dropped", result.Message, StringComparison.Ordinal);
        Assert.Same(stored, aircraft.Phases?.DepartureClearance);
    }

    /// <summary>A crew already on the taxiway pushes back along it; it is not pushing onto it.</summary>
    [Fact]
    public void Pushp_AlreadyOnTheTaxiway_ReadsBackPushBackOnIt()
    {
        if (TaxiAndHold() is not var (ground, aircraft))
        {
            return;
        }

        string point = PointBehind(ground.Layout, aircraft, Taxiway).Name;

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, point));

        Assert.True(result.Success, result.Message);
        Assert.Contains($"push back on {Taxiway}, past {point}", result.Message, StringComparison.OrdinalIgnoreCase);
        PilotSpeechText spoken = result.PilotReadback?.Speech ?? throw new InvalidOperationException("the push has no readback");
        Assert.StartsWith($"push back on {Taxiway}, past {point}", spoken.Terminal, StringComparison.Ordinal);
        Assert.StartsWith("push back on alpha, past ", spoken.Tts, StringComparison.Ordinal);
    }

    /// <summary>An aircraft the conflict detector stopped behind another at rest was never told to hold, and is pushed too.</summary>
    [Fact]
    public void Pushp_StoppedBehindTrafficWithNoHold_IsAccepted()
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return;
        }

        GroundNode ahead =
            ground
                .Layout.GetNodesOnTaxiway(Taxiway)
                .Where(n => (AlongFt(n.Position, aircraft) >= 450.0) && (AbeamOfFt(n.Position, aircraft) <= AbeamFt))
                .MinBy(n => AlongFt(n.Position, aircraft))
            ?? throw new InvalidOperationException($"no node of {Taxiway} ahead to stop traffic on");
        SfoGroundHarness.SpawnAt(ground, Other, Narrowbody, (ahead, aircraft.TrueHeading), new HoldingInPositionPhase());
        TickToRest(ground.Engine, aircraft);
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Null(aircraft.Ground.Hold);

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name));

        Assert.True(result.Success, result.Message);
        Assert.EndsWith(RouteCleared, result.Message, StringComparison.Ordinal);
        Assert.True(FlyToRest(ground.Engine) > 0, "the tow never came to rest");
    }

    /// <summary>
    /// A second aircraft in trail holds some way behind the held one. Pushed back past a point beyond it, the tug moves, then
    /// stops short of it and keeps its room, rather than pushing into it.
    /// </summary>
    [Fact]
    public void Pushp_TrafficBehind_TugStopsShort()
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return;
        }

        LatLon spot = ground.Layout.FindSpotNodeByName(Spot)!.Position;
        SfoGroundHarness.TickUntil(ground.Engine, () => DistanceFt(spot, aircraft.Position) > TrailStartFt, BudgetSeconds, null);
        AircraftState behind = SfoGroundHarness.SpawnAtSpot(ground, Other, Narrowbody, Spot);
        CommandResult trail = ground.Engine.SendCommand(Other, TaxiAlongA);
        Assert.True(trail.Success, trail.Message);
        HoldToRest(ground.Engine, aircraft);
        SfoGroundHarness.TickUntil(ground.Engine, () => GroundOutline.ClearanceBetween(aircraft, false, behind) <= TrailHoldFt, BudgetSeconds, null);
        Assert.True(ground.Engine.SendCommand(Other, "HOLD").Success);
        TickToRest(ground.Engine, behind);
        double startFt = GroundOutline.ClearanceBetween(aircraft, false, behind);
        Assert.True(startFt > GroundOutlineSweep.WingtipBufferFt + MovedFt, $"the traffic behind stopped only {startFt:F0} ft clear");
        Junction point = PointsBehind(ground.Layout, aircraft, Taxiway)
            .First(j => AlongFt(j.Node.Position, aircraft) < AlongFt(behind.Position, aircraft));
        LatLon start = aircraft.Position;
        output.WriteLine($"{Other} {behind.Phases?.CurrentPhase?.Name}, {startFt:F0} ft clear, {AlongFt(behind.Position, aircraft):F0} ft along");

        CommandResult result = Send(ground.Engine, PushpPast(aircraft, Taxiway, point.Name));
        Assert.True(result.Success, result.Message);
        double closestFt = startFt;
        for (int second = 0; second < TrafficWatchSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            closestFt = Math.Min(closestFt, GroundOutline.ClearanceBetween(aircraft, false, behind));
        }

        output.WriteLine(
            $"after {TrafficWatchSeconds}s: {aircraft.Phases?.CurrentPhase?.Name}, moved {DistanceFt(start, aircraft.Position):F0} ft, "
                + $"{aircraft.GroundSpeed:F2} kt, closest {closestFt:F1} ft, yields to {aircraft.Ground.AutoYieldTarget}; "
                + $"{Other} {behind.Phases?.CurrentPhase?.Name} {behind.GroundSpeed:F2} kt, yields to {behind.Ground.AutoYieldTarget}"
        );
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(DistanceFt(start, aircraft.Position) > MovedFt, "the tug never moved the aircraft");
        Assert.True(aircraft.GroundSpeed <= TugReleasePhase.AtRestKts, "the tug kept pushing");
        Assert.True(closestFt >= Math.Min(startFt, GroundOutlineSweep.WingtipBufferFt) - (2.0 * GroundOutlineSweep.OutlineClearanceSlackFt));
    }

    /// <summary>
    /// A push off a taxiway captured mid-push, carried through the recording's JSON and restored into a fresh engine, ends at
    /// the pose the run it was captured from ends at.
    /// </summary>
    [Fact]
    public void Pushp_RestoredMidPush_EndsAtTheSamePose()
    {
        if (TaxiAndHold() is not var (ground, aircraft))
        {
            return;
        }

        Assert.True(Send(ground.Engine, PushpPast(aircraft, Taxiway, PointBehind(ground.Layout, aircraft, Taxiway).Name)).Success);
        Tick(ground.Engine, MidTowSeconds);
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(aircraft.GroundSpeed > SfoGroundHarness.StationarySpeedKts, "the tow was not under way when it was captured");
        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        SfoGround restoredGround =
            SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off)
            ?? throw new InvalidOperationException("SFO loaded once and not again");
        restoredGround.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState restored = restoredGround.Engine.FindAircraft(Pusher) ?? throw new InvalidOperationException("the restore lost the aircraft");
        Assert.IsType<PushbackPhase>(restored.Phases?.CurrentPhase);
        Assert.Null(restored.Ground.AssignedTaxiRoute);
        Assert.Null(restored.Ground.Hold);

        int seconds = FlyToRest(ground.Engine);
        Assert.True(seconds > 0, "the tow never came to rest");
        Assert.Equal(seconds, FlyToRest(restoredGround.Engine));
        AssertSamePose(aircraft, restored);
    }

    /// <summary>A recording of a taxi, a hold and the push replays to the pose the live run ended at.</summary>
    [Fact]
    public void Pushp_Replayed_EndsAtTheSamePose()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("SFO") is not { } layout)
        {
            return;
        }

        var live = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        live.LoadScenario(ParkedAtSfo, rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        AircraftState aircraft = live.FindAircraft(Pusher) ?? throw new InvalidOperationException("the scenario has no pusher");
        Tick(live, 1);
        Assert.True(Send(live, "TAXIAUTO 28L").Success);
        TickPastAPoint(live, layout, aircraft);
        HoldToRest(live, aircraft);
        Assert.True(Send(live, PushpPast(aircraft, Taxiway, PointBehind(layout, aircraft, Taxiway).Name)).Success);
        Assert.True(FlyToRest(live) > 0, "the tow never came to rest");

        SimScenarioState scenario = live.Scenario!;
        var recording = new SessionRecording
        {
            ScenarioJson = ParkedAtSfo,
            RngSeed = 42,
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
        };
        var replay = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        replay.Replay(recording, scenario.ElapsedSeconds);

        AircraftState replayed = replay.FindAircraft(Pusher) ?? throw new InvalidOperationException("the replay lost the aircraft");
        Assert.IsType<HoldingAfterPushbackPhase>(replayed.Phases?.CurrentPhase);
        AssertSamePose(aircraft, replayed);
    }

    private void AssertSamePose(AircraftState expected, AircraftState actual)
    {
        output.WriteLine($"{expected.Position} {expected.TrueHeading.Degrees} against {actual.Position} {actual.TrueHeading.Degrees}");
        Assert.Equal(expected.Position, actual.Position);
        Assert.Equal(expected.TrueHeading, actual.TrueHeading);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            engine.TickOneSecond();
        }
    }

    private (SfoGround Ground, AircraftState Aircraft)? TaxiAndHold()
    {
        if (TaxiPastAPoint() is not var (ground, aircraft))
        {
            return null;
        }

        HoldToRest(ground.Engine, aircraft);
        return (ground, aircraft);
    }

    /// <summary>The pusher rolling along the taxiway with a point behind it to be pushed past; null without the SFO layout.</summary>
    private (SfoGround Ground, AircraftState Aircraft)? TaxiPastAPoint()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnAtSpot(ground, Pusher, Narrowbody, Spot);
        Assert.True(Send(ground.Engine, TaxiAlongA).Success);
        TickPastAPoint(ground.Engine, ground.Layout, aircraft);
        return (ground, aircraft);
    }

    private static void TickPastAPoint(SimulationEngine engine, AirportGroundLayout layout, AircraftState aircraft)
    {
        int second = SfoGroundHarness.TickUntil(
            engine,
            () =>
                (aircraft.Phases?.CurrentPhase is TaxiingPhase)
                && (aircraft.GroundSpeed > SfoGroundHarness.StationarySpeedKts)
                && (OffTaxiwayFt(layout, aircraft) <= OnTaxiwayFt)
                && PointsBehind(layout, aircraft, Taxiway).Any(),
            BudgetSeconds,
            null
        );
        Assert.True(second > 0, $"the aircraft never taxied along {Taxiway} past a crossing taxiway");
    }

    private void HoldToRest(SimulationEngine engine, AircraftState aircraft)
    {
        Assert.True(Send(engine, "HOLD").Success);
        TickToRest(engine, aircraft);
    }

    private static void TickToRest(SimulationEngine engine, AircraftState aircraft) =>
        Assert.True(
            SfoGroundHarness.TickUntil(engine, () => aircraft.GroundSpeed <= TugReleasePhase.AtRestKts, BudgetSeconds, null) > 0,
            "the aircraft never came to rest"
        );

    private static int FlyToRest(SimulationEngine engine) =>
        SfoGroundHarness.TickUntil(engine, () => engine.FindAircraft(Pusher)?.Phases?.CurrentPhase is HoldingAfterPushbackPhase, BudgetSeconds, null);

    private CommandResult Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        return result;
    }

    /// <summary>The PUSHP along <paramref name="taxiway"/> past <paramref name="point"/>, facing the way the aircraft faces now.</summary>
    private static string PushpPast(AircraftState aircraft, string taxiway, string point)
    {
        var facing = new MagneticHeading(MagneticDeclination.TrueToMagnetic(aircraft.TrueHeading.Degrees, aircraft.Position));
        return $"PUSHP {taxiway} {point} {GroundCommandParser.CardinalToken(facing)}";
    }

    /// <summary>A taxiway's junction with the one the aircraft is on.</summary>
    private readonly record struct Junction(string Name, GroundNode Node);

    /// <summary>The nearest taxiway behind the aircraft to push it past, no runway between.</summary>
    private static Junction PointBehind(AirportGroundLayout layout, AircraftState aircraft, string taxiway) =>
        PointsBehind(layout, aircraft, taxiway).First();

    private static IEnumerable<Junction> PointsBehind(AirportGroundLayout layout, AircraftState aircraft, string taxiway) =>
        JunctionsBehind(layout, aircraft, taxiway).Where(j => !RunwayBetween(aircraft.Position, j.Node.Position));

    /// <summary>
    /// The taxiways meeting <paramref name="taxiway"/> at least one aircraft length behind the tail, nearest first, each at its
    /// nearest junction behind.
    /// </summary>
    private static IEnumerable<Junction> JunctionsBehind(AirportGroundLayout layout, AircraftState aircraft, string taxiway)
    {
        double lengthFt = AircraftBody.Of(aircraft.AircraftType).LengthFt;
        return layout
            .GetNodesOnTaxiway(taxiway)
            .Where(n => (AlongFt(n.Position, aircraft) < 0.0) && (AbeamOfFt(n.Position, aircraft) <= AbeamFt))
            .SelectMany(n => CrossingNames(n, taxiway).Select(name => new Junction(name, n)))
            .GroupBy(j => j.Name)
            .Select(g => g.MaxBy(j => AlongFt(j.Node.Position, aircraft)))
            .Where(j => AlongFt(j.Node.Position, aircraft) <= -1.5 * lengthFt)
            .OrderByDescending(j => AlongFt(j.Node.Position, aircraft));
    }

    private static IEnumerable<string> CrossingNames(GroundNode node, string taxiway)
    {
        List<GroundEdge> edges = [.. node.Edges.OfType<GroundEdge>()];
        return edges.Exists(e => e.MatchesTaxiway(taxiway))
            ? edges
                .Where(e => !e.MatchesTaxiway(taxiway) && !e.IsRunwayCenterline && !e.IsRunwayCrossingLink && (e.TaxiwayName != "RAMP"))
                .Select(e => e.TaxiwayName)
                .Distinct()
            : [];
    }

    private static bool RunwayBetween(LatLon from, LatLon to)
    {
        double totalFt = DistanceFt(from, to);
        var toward = new TrueHeading(GeoMath.BearingTo(from, to));
        return Enumerable
            .Range(0, (int)(totalFt / RunwaySampleFt) + 1)
            .Select(i => GeoMath.ProjectPoint(from, toward, i * RunwaySampleFt / GeoMath.FeetPerNm))
            .Any(p => RunwayOccupancy.AirportRunways("SFO").Any(r => RunwayOccupancy.IsWithinPavement(p, r)));
    }

    /// <summary>The heading across the runway, away from the side the crossing is entered from.</summary>
    private static TrueHeading AcrossRunway(SfoCrossing crossing) => new(GeoMath.BearingTo(crossing.ApproachBar.Position, crossing.FarBar.Position));

    private static double OffTaxiwayFt(AirportGroundLayout layout, AircraftState aircraft) =>
        SfoGroundHarness.DistanceToTaxiwayFt(layout, Taxiway, aircraft.Position);

    private static double AlongFt(LatLon point, AircraftState aircraft) => AlongFt(point, aircraft.Position, aircraft.TrueHeading);

    private static double AlongFt(LatLon point, LatLon from, TrueHeading heading) =>
        GeoMath.AlongTrackDistanceNm(point, from, heading) * GeoMath.FeetPerNm;

    private static double AbeamOfFt(LatLon point, AircraftState aircraft) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, aircraft.Position, aircraft.TrueHeading)) * GeoMath.FeetPerNm;

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
}

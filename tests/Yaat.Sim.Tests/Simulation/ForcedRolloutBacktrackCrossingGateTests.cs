using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4138, on SFO 28L with real navdata and layout: a forced (CLANDF) landing with every end turnoff occupied stops short of the
/// end with no exit ahead, and the runway exit's backstop turns it about and back-taxis it along the runway to the exit behind
/// (R). The AI crossing gate (<see cref="RunwayCrossingGate.IsClear"/>, over the same rows and rules that
/// <see cref="RunwayCrossingRule"/> and <see cref="ApproveCrossingRule"/> judge a crossing by) must stay closed while that aircraft
/// is on the runway: a back-taxi uses the runway's surface (P/CG BACK-TAXI, 7110.65 §3-1-3.d), it is not crossing it.
/// </summary>
public class ForcedRolloutBacktrackCrossingGateTests(ITestOutputHelper output)
{
    private const int BudgetSeconds = 240;

    /// <summary>How far back from the 28L pavement end (ft) a hold-short counts as an end-of-runway turnoff's.</summary>
    private const double EndTurnoffWindowFt = 250.0;

    /// <summary>How far back from the 28L landing distance (ft) the crosser's bar lies at least: behind the forced stop.</summary>
    private const double CrosserBehindEndFt = 1000.0;

    private sealed record Sfo28L(RunwayInfo Runway, AirportGroundLayout Layout, LatLon Threshold, double LandingDistanceFt);

    /// <summary>One second of the arrival on the ground in the landing or the runway exit, as the gate sees it.</summary>
    private sealed record Sample(int T, string Row, double AlongFt, bool OnPavement, bool GateClear, int? TargetHoldShortNodeId);

    private static Sfo28L Load()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28L");
        Assert.NotNull(runway);
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        Assert.NotNull(layout);
        return new Sfo28L(runway, layout, LandingThreshold.Resolve(runway, layout), ForcedLandingProfile.LandingDistanceFt(runway, layout));
    }

    private static double AlongFt(Sfo28L rwy, LatLon position) =>
        GeoMath.AlongTrackDistanceNm(position, rwy.Threshold, rwy.Runway.TrueHeading) * GeoMath.FeetPerNm;

    private static AircraftState NewAircraft(string callsign, string type, LatLon position, TrueHeading heading, double altitudeFt, double iasKts) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = altitudeFt,
            IndicatedAirspeed = iasKts,
            IsOnGround = iasKts <= 0,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "SFO",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(3000),
            },
        };

    private static SimulationEngine NewEngine() =>
        new(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-y4138",
                ScenarioName = "SFO forced rollout backtrack crossing gate",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "SFO",
            },
        };

    private static List<GroundNode> Bars28L(Sfo28L rwy) =>
        [.. rwy.Layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId?.Contains(rwy.Runway.Designator) == true))];

    /// <summary>An aircraft holding after exit at each of 28L's end-of-runway hold-shorts, so no exit ahead of the stop is free.</summary>
    private static void BlockEndTurnoffs(SimulationEngine engine, Sfo28L rwy)
    {
        foreach (GroundNode bar in Bars28L(rwy).Where(n => AlongFt(rwy, n.Position) > rwy.LandingDistanceFt - EndTurnoffWindowFt))
        {
            AircraftState blocker = NewAircraft($"BLK{bar.Id}", "CRJ7", bar.Position, rwy.Runway.TrueHeading, rwy.Runway.ElevationFt, 0);
            blocker.Phases = new PhaseList();
            blocker.Phases.Add(new HoldingAfterExitPhase(rwy.Runway.Designator, exitTaxiway: null, bar.Id, heldShortOfRunway: null));
            blocker.Ground.Layout = rwy.Layout;
            engine.World.AddAircraft(blocker);
        }
    }

    /// <summary>
    /// A CRJ7 <paramref name="pastThresholdNm"/> past the 28L threshold at 20 ft and 120 kt, with <paramref name="clearance"/> issued.
    /// </summary>
    private static (AircraftState Aircraft, RunwayExitPhase Exit) AddArrival(
        SimulationEngine engine,
        Sfo28L rwy,
        string clearance,
        double pastThresholdNm
    )
    {
        LatLon start = GeoMath.ProjectPoint(rwy.Threshold, rwy.Runway.TrueHeading, pastThresholdNm);
        AircraftState aircraft = NewAircraft("TSTAC", "CRJ7", start, rwy.Runway.TrueHeading, rwy.Runway.ElevationFt + 20, 120);
        aircraft.Targets.TargetSpeed = 120;
        aircraft.Phases = new PhaseList { AssignedRunway = rwy.Runway };
        aircraft.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        aircraft.Phases.Add(new LandingPhase());
        var exit = new RunwayExitPhase();
        aircraft.Phases.Add(exit);
        aircraft.Phases.Add(new HoldingAfterExitPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, rwy.Layout));
        aircraft.Ground.Layout = rwy.Layout;
        engine.World.AddAircraft(aircraft);
        CommandResult result = engine.SendCommand("TSTAC", clearance);
        Assert.True(result.Success, $"{clearance} failed: {result.Message}");
        return (aircraft, exit);
    }

    /// <summary>
    /// Ticks the arrival until it leaves the runway exit, sampling every second on the ground in the landing or the runway exit
    /// what the crossing gate decides for <paramref name="crosser"/> with only the arrival as traffic, and why.
    /// </summary>
    private static List<Sample> Run(SimulationEngine engine, Sfo28L rwy, AircraftState aircraft, RunwayExitPhase exit, AircraftState crosser)
    {
        List<Sample> samples = [];
        for (int t = 1; t <= BudgetSeconds; t++)
        {
            engine.TickOneSecond();
            Phase? phase = aircraft.Phases?.CurrentPhase;
            if (phase is HoldingAfterExitPhase or TaxiingPhase)
            {
                break;
            }

            if (!aircraft.IsOnGround || (phase is not (LandingPhase or RunwayExitPhase)))
            {
                continue;
            }

            bool backtrackPending = (exit.ToSnapshot() as RunwayExitPhaseDto)?.BacktrackPending ?? false;
            RunwayInfo end = RunwayOccupancy.AlignedEnd(aircraft.TrueTrack.Degrees, rwy.Runway);
            RunwayUseKind? kind = RunwayOccupancy.Classify(aircraft, end, rwy.Layout)?.Kind;
            bool clear = RunwayCrossingGate.IsClear(
                crosser,
                rwy.Runway,
                [crosser, aircraft],
                new CrossingSite(rwy.Layout, null, null),
                out string reason
            );
            bool onPavement = RunwayOccupancy.IsWithinPavement(aircraft.Position, rwy.Runway);
            string row =
                FormattableString.Invariant($"t={t} {phase.Name} gs={aircraft.GroundSpeed:F2} kt hdg={aircraft.TrueHeading.Degrees:F1} ")
                + FormattableString.Invariant(
                    $"along={AlongFt(rwy, aircraft.Position):F0} ft onPavement={onPavement} onCenterline={exit.IsOnCenterline} "
                )
                + FormattableString.Invariant(
                    $"target={exit.TargetHoldShortNodeId} exit={exit.ExitTaxiway ?? "-"} backtrackPending={backtrackPending} "
                )
                + FormattableString.Invariant(
                    $"reportedNoExitAhead={aircraft.Phases!.ReportedNoExitAhead} forcedRollout={aircraft.Phases.ForcedRollout} "
                )
                + FormattableString.Invariant($"classify={kind?.ToString() ?? "null"} gateClear={clear} reason='{reason}'");
            samples.Add(new Sample(t, row, AlongFt(rwy, aircraft.Position), onPavement, clear, exit.TargetHoldShortNodeId));
        }

        return samples;
    }

    /// <summary>
    /// The forced rollout stops on 28L with no free exit ahead, and the backstop commits it to R behind the stop without the
    /// crew's "unable to exit" call (<see cref="PhaseList.ReportedNoExitAhead"/> stays false: a forced rollout calls only when it
    /// finds no exit behind either). From that commit it turns about at under 2 kt and back-taxis along the runway to R, and
    /// on every second it is on the 28L pavement the crossing gate must stay closed to a crosser waiting at a 28L bar behind it.
    /// </summary>
    [Fact]
    public void ForcedRolloutBacktrack_OnTheRunway_KeepsTheAiCrossingGateClosed()
    {
        Sfo28L rwy = Load();
        SimulationEngine engine = NewEngine();
        BlockEndTurnoffs(engine, rwy);
        GroundNode crosserBar = Bars28L(rwy)
            .Where(n => AlongFt(rwy, n.Position) < rwy.LandingDistanceFt - CrosserBehindEndFt)
            .OrderByDescending(n => AlongFt(rwy, n.Position))
            .First();

        // Kept out of the engine so it changes nothing the arrival does; the gate reads only its callsign and its hold.
        AircraftState crosser = NewAircraft("CROSSER", "C172", crosserBar.Position, rwy.Runway.TrueHeading.ToReciprocal(), rwy.Runway.ElevationFt, 0);
        (AircraftState aircraft, RunwayExitPhase exit) = AddArrival(engine, rwy, "CLANDF", pastThresholdNm: 1.55);

        List<Sample> samples = Run(engine, rwy, aircraft, exit, crosser);
        string trace = string.Join(Environment.NewLine, samples.Select(s => s.Row));
        output.WriteLine(FormattableString.Invariant($"crosser at 28L bar {crosserBar.Id}, {AlongFt(rwy, crosserBar.Position):F0} ft along"));
        output.WriteLine(trace);

        Sample? committed = samples.FirstOrDefault(s => s.TargetHoldShortNodeId is not null);
        Assert.True(committed is not null, $"the forced rollout never committed an exit:{Environment.NewLine}{trace}");
        Sample stop = samples.Last(s => s.T < committed.T);
        GroundNode exitBar = rwy.Layout.Nodes[committed.TargetHoldShortNodeId!.Value];
        Assert.True(
            AlongFt(rwy, exitBar.Position) < stop.AlongFt,
            FormattableString.Invariant(
                $"the committed exit {exitBar.Id} at {AlongFt(rwy, exitBar.Position):F0} ft is not behind the stop at {stop.AlongFt:F0} ft"
            )
        );
        Assert.True(stop.GateClear is false, $"the gate was open with the aircraft stopped on the runway:{Environment.NewLine}{stop.Row}");

        List<Sample> open = [.. samples.Where(s => (s.T >= committed.T) && s.OnPavement && s.GateClear)];
        Assert.True(
            open.Count == 0,
            FormattableString.Invariant(
                $"the crossing gate opened on {open.Count} of the seconds the backtracking aircraft was on 28L, from t={open.FirstOrDefault()?.T}:"
            )
                + Environment.NewLine
                + string.Join(Environment.NewLine, open.Select(s => s.Row))
        );
    }

    /// <summary>
    /// A runway-exit snapshot with no backtrack serializes byte-for-byte as it did before the backtrack latch was added: the new
    /// <see cref="RunwayExitPhaseDto.Backtracking"/> field is not written while false, as <c>ReportedNoExitAhead</c> is not, so
    /// snapshots already written keep their bytes and hash.
    /// </summary>
    [Fact]
    public void RunwayExitSnapshot_WithoutBacktrack_SerializesByteIdenticalToBeforeTheLatch()
    {
        string json = JsonSerializer.Serialize(new RunwayExitPhase().ToSnapshot(), RecordingJsonOptions.Default);
        output.WriteLine(json);

        Assert.Equal(TodayRunwayExitSnapshotJson, json);
        Assert.DoesNotContain("Backtracking", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// A forced rollout backtracks to an exit behind the stop; a snapshot taken mid-backtrack (the route built, the latch
    /// pending cleared) and restored through JSON keeps the backtrack state (<see cref="RunwayExitPhase.IsBacktracking"/>), so the
    /// restored back-taxi is still classified as on the runway's surface and the AI crossing gate stays closed to the crosser.
    /// </summary>
    [Fact]
    public void BacktrackSnapshot_RestoredMidBacktrack_KeepsIsBacktrackingAndGateClosed()
    {
        Sfo28L rwy = Load();
        SimulationEngine engine = NewEngine();
        BlockEndTurnoffs(engine, rwy);
        GroundNode crosserBar = Bars28L(rwy)
            .Where(n => AlongFt(rwy, n.Position) < rwy.LandingDistanceFt - CrosserBehindEndFt)
            .OrderByDescending(n => AlongFt(rwy, n.Position))
            .First();
        AircraftState crosser = NewAircraft("CROSSER", "C172", crosserBar.Position, rwy.Runway.TrueHeading.ToReciprocal(), rwy.Runway.ElevationFt, 0);
        (AircraftState aircraft, RunwayExitPhase exit) = AddArrival(engine, rwy, "CLANDF", pastThresholdNm: 1.55);

        bool midBacktrack = false;
        for (int t = 1; t <= BudgetSeconds; t++)
        {
            engine.TickOneSecond();
            Phase? phase = aircraft.Phases?.CurrentPhase;
            if (phase is HoldingAfterExitPhase or TaxiingPhase)
            {
                break;
            }
            if ((phase is not RunwayExitPhase) || !aircraft.IsOnGround || (exit.TargetHoldShortNodeId is null) || exit.IsOnCenterline || exit.Vacated)
            {
                continue;
            }
            if (!RunwayOccupancy.IsWithinPavement(aircraft.Position, rwy.Runway))
            {
                continue;
            }
            midBacktrack = true;
            break;
        }
        Assert.True(midBacktrack, "the forced rollout was never mid-backtrack on the 28L pavement");
        Assert.True(exit.IsBacktracking, "the live exit is not backtracking at the snapshot point");

        StateSnapshotDto snapshot = JsonSerializer.Deserialize<StateSnapshotDto>(
            JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default),
            RecordingJsonOptions.Default
        )!;
        SimulationEngine restored = NewEngine();
        restored.RestoreFromSnapshot(snapshot);

        AircraftState restoredAircraft =
            restored.World.FindAircraft("TSTAC") ?? throw new InvalidOperationException("TSTAC is gone after the restore");
        RunwayExitPhase restoredExit = Assert.IsType<RunwayExitPhase>(restoredAircraft.Phases?.CurrentPhase);
        RunwayInfo end = RunwayOccupancy.AlignedEnd(restoredAircraft.TrueTrack.Degrees, rwy.Runway);
        Assert.True(restoredExit.IsBacktracking, "the restored exit lost its backtrack latch");
        Assert.Equal(RunwayUseKind.OnSurface, RunwayOccupancy.Classify(restoredAircraft, end, rwy.Layout)?.Kind);
        bool clear = RunwayCrossingGate.IsClear(
            crosser,
            rwy.Runway,
            [crosser, restoredAircraft],
            new CrossingSite(rwy.Layout, null, null),
            out string reason
        );
        Assert.False(clear, $"the crossing gate opened to the restored backtracking aircraft: {reason}");
    }

    private const string TodayRunwayExitSnapshotJson =
        "{\"$type\":\"RunwayExit\",\"ExitNodeId\":null,\"ReachedExitNode\":false,\"ExitTaxiway\":null,"
        + "\"RunwayId\":null,\"LastResolvedPreference\":null,\"LastResolvedPreferenceTaxiway\":null,"
        + "\"InferredSideValue\":null,\"ExitWaypointNodeIds\":null,\"ExitWaypointIndex\":0,\"ExitSpeed\":0,"
        + "\"TimeSinceLastLog\":0,\"RunwayHeadingDeg\":0,\"ExitStateValue\":0,\"TurnStarted\":false,"
        + "\"TurnOffDecelRate\":null,\"BacktrackPending\":false,\"VoidedLahsoCrossingRunwayId\":null,"
        + "\"Vacated\":false,\"PullUpReachKts\":null,\"StopTailInsideLine\":false,\"StopHeldShortOfBarNodeId\":null,"
        + "\"Navigator\":null,\"Status\":0,\"ElapsedSeconds\":0,\"Requirements\":null}";
}

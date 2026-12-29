using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1467 (YAAT-3043): an S2-SFO-4 session where CMD257, rolling out on 28R, was told "EXIT 1L" and refused it as
/// "Unable, no 1L ahead". A runway crossing the landing runway downfield is an exit like a taxiway: the aircraft turns off onto it,
/// stops once all of it is past 28R's holding position marking on 1L (AIM 4-3-21.b), and never passes 28L's marking. A bare
/// EXIT {runway} takes the ramp side the arrival's own parking gives.
/// </summary>
public class Issue1467ExitOntoRunwayTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1467-sfo-exit-onto-runway-recording.yaat-bug-report-bundle.zip";
    private const string GateF14 = "/V/ GATE F14, 28R";
    private const string Signature = "/V/ PARKING SIGNATURE, 28R";

    [Fact]
    public void Cmd257_Exit1L_TurnsOffOnto1LAndHoldsBetween28RAnd28L()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("an exit onto a crossing runway needs the runway split at the crossing node"),
            PushPlanStore.CreateShipped()
        );
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        var lines = new List<string>();
        Capture(engine, aircraft, lines);

        CommandResult result = engine.SendCommand("CMD257", "EXIT 1L");
        output.WriteLine($"EXIT 1L: {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);

        AssertStopsOn1L(engine, aircraft, ExitSide.Left);
        Assert.Contains(lines, line => line.Contains("clear of runway 28R on runway 1L", StringComparison.Ordinal));
    }

    /// <summary>
    /// YAAT-4163 (owner ruling): a lander that exited onto 1L is counted on 1L from the moment its nose passes 1L's edge until
    /// its tail clears 1L, including while holding between 28R and 28L: RunwayOccupancy reports it OnSurface on 1L (a 1L arrival
    /// sees the runway occupied and can go around, a 1L departure is held). 28R is freed once its tail is past 28R's marking.
    /// </summary>
    [Fact]
    public void Cmd257_Exit1L_CountsOn1LFromNosePastEdgeUntilHold()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        AirportGroundLayout layout = SfoLayout();
        RunwayInfo runway1L = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "1L"));
        RunwayInfo runway28R = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        var body = AircraftBody.Of(aircraft.AircraftType);

        Assert.NotEqual(RunwayUseKind.OnSurface, KindOn(aircraft, runway1L, layout));
        CommandResult result = engine.SendCommand("CMD257", "EXIT 1L");
        output.WriteLine($"EXIT 1L: {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);

        bool sawBeforeEdge = false;
        bool sawOn1L = false;
        bool sawHoldOn1L = false;
        int on1LSeconds = 0;
        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            Phase? phase = aircraft.Phases?.CurrentPhase;
            if (phase is not (RunwayExitPhase or HoldingAfterExitPhase))
            {
                continue;
            }

            bool over1L = OverlapsPavement(aircraft, body, runway1L);
            RunwayUseKind? use1L = KindOn(aircraft, runway1L, layout);
            if (!over1L)
            {
                sawBeforeEdge = true;
                Assert.NotEqual(RunwayUseKind.OnSurface, use1L);
            }
            else
            {
                sawOn1L = true;
                on1LSeconds++;
                Assert.Equal(RunwayUseKind.OnSurface, use1L);
            }

            if ((phase is HoldingAfterExitPhase) && (aircraft.GroundSpeed < 0.5))
            {
                AssertHeldOn1L(aircraft, layout, runway1L, runway28R);
                sawHoldOn1L = true;
                break;
            }
        }

        output.WriteLine($"on 1L: {on1LSeconds} s; before edge={sawBeforeEdge}, on 1L={sawOn1L}, hold={sawHoldOn1L}");
        Assert.True(sawBeforeEdge, "CMD257 was never in an exit phase short of 1L's edge");
        Assert.True(sawOn1L, "CMD257 was never over 1L's pavement in an exit phase");
        Assert.True(sawHoldOn1L, "CMD257 never held on 1L between 28R and 28L");
    }

    /// <summary>
    /// YAAT-4163 fix round 1: CMD257 holding on 1L after EXIT 1L is an exit-runway occupant of 1L, not a user of the crossing
    /// runway 28L: a simulated-tower 28L departure is not held for it, while a 1L departure still is.
    /// </summary>
    [Fact]
    public void Cmd257_HeldOn1L_DoesNotHoldASimulatedTower28LDeparture()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);
        AssertStopsOn1L(engine, aircraft, ExitSide.Left);
        AirportGroundLayout layout = SfoLayout();
        RunwayInfo runway1L = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "1L"));
        RunwayInfo runway28L = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28L"));

        AircraftState departure28L = SimulatedTowerDeparture(runway28L);
        string? held28L = SimulatedTowerRunwayGuard.ReasonToWait(
            new TowerTakeoff(departure28L, runway28L, null),
            [departure28L, aircraft],
            layout,
            0
        );
        output.WriteLine($"28L departure held for CMD257 on 1L: {held28L ?? "(none)"}");
        Assert.Null(held28L);

        AircraftState departure1L = SimulatedTowerDeparture(runway1L);
        string? held1L = SimulatedTowerRunwayGuard.ReasonToWait(new TowerTakeoff(departure1L, runway1L, null), [departure1L, aircraft], layout, 0);
        output.WriteLine($"1L departure held for CMD257 on 1L: {held1L ?? "(none)"}");
        Assert.NotNull(held1L);
        Assert.Contains("CMD257", held1L, StringComparison.Ordinal);
    }

    private void AssertHeldOn1L(AircraftState aircraft, AirportGroundLayout layout, RunwayInfo runway1L, RunwayInfo runway28R)
    {
        var body = AircraftBody.Of(aircraft.AircraftType);
        bool over1L = OverlapsPavement(aircraft, body, runway1L);
        RunwayUseKind? use1L = KindOn(aircraft, runway1L, layout);
        RunwayUseKind? use28R = KindOn(aircraft, runway28R, layout);
        GroundRunway runway1LGround = layout.Runways.First(r => r.Id.Contains("1L"));
        double halfFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        LatLon tail = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, -halfFt / GeoMath.FeetPerNm);
        double tailDepthFt = DepthPastNearestEdgeBarFt(layout, runway1LGround, "28R", tail, aircraft.Position);
        output.WriteLine($"hold: on1L={over1L} use1L={use1L} use28R={use28R?.ToString() ?? "none"} tail past 28R marking {tailDepthFt:F1} ft");
        Assert.True(over1L, "CMD257 stopped off 1L's pavement");
        Assert.Equal(RunwayUseKind.OnSurface, use1L);
        Assert.True(tailDepthFt < 0.0, $"the tail is {tailDepthFt:F1} ft past 28R's holding position marking on 1L");
        Assert.False(RunwayOccupancy.OccupiesSurface(use28R), $"28R is still occupied ({use28R}) with CMD257 holding clear of it on 1L");
    }

    private static RunwayUseKind? KindOn(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout layout) =>
        RunwayOccupancy.Classify(aircraft, runway, layout)?.Kind;

    /// <summary>Whether any part of <paramref name="aircraft"/>'s body lies over <paramref name="runway"/>'s strict pavement.</summary>
    private static bool OverlapsPavement(AircraftState aircraft, AircraftBody body, RunwayInfo runway) =>
        RunwayOccupancy.AnyPartOverStrictPavement(body, AircraftBody.AllParts, (aircraft.Position, aircraft.TrueHeading.Degrees), runway);

    /// <summary>
    /// A simulated-tower departure at <paramref name="runway"/>'s threshold, as <see cref="SimulatedTowerRunwayGuardTests"/> stages
    /// one.
    /// </summary>
    private static AircraftState SimulatedTowerDeparture(RunwayInfo runway) =>
        new()
        {
            Callsign = "SWA1234",
            AircraftType = "B738",
            AirportId = runway.AirportId,
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = runway.TrueHeading,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };

    /// <summary>
    /// A snapshot taken mid-rollout after EXIT 1L, once the 1L candidate is chosen, restores into a fresh engine that
    /// finishes the exit exactly as the unrestored run does: it ends holding on 1L between 28R and 28L at the same
    /// hold-short node, within 1 ft of the live rest position.
    /// </summary>
    [Fact]
    public void SnapshotMidRollout_With1LCandidateChosen_RestoresToHoldOn1LBetween28RAnd28L()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        SessionRecording recording = archive.ToBaseSessionRecording();
        AircraftState aircraft = ReplayToTheRollout(engine, recording);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);

        StateSnapshotDto snapshot = CaptureWhen(
            engine,
            aircraft,
            ac => (ac.Phases?.CurrentPhase is LandingPhase landing) && (landing.CandidateExit?.TaxiwayName is "1L"),
            "the 1L candidate chosen during the landing rollout"
        );
        Assert.IsType<LandingPhase>(aircraft.Phases?.CurrentPhase);
        output.WriteLine($"mid-rollout snapshot: t={engine.Scenario.ElapsedSeconds} twy={aircraft.Ground.CurrentTaxiway}");
        AssertRestoredRestMatchesLive(recording, engine, aircraft, snapshot);
    }

    /// <summary>
    /// A snapshot taken mid-turn onto 1L restores into a fresh engine that finishes the exit onto 1L exactly as the
    /// unrestored run does: holding on 1L between 28R and 28L at the same hold-short node, within 1 ft of the live rest
    /// position.
    /// </summary>
    [Fact]
    public void SnapshotMidTurnOnto1L_RestoresToHoldOn1LBetween28RAnd28L()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        SessionRecording recording = archive.ToBaseSessionRecording();
        AircraftState aircraft = ReplayToTheRollout(engine, recording);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);

        StateSnapshotDto snapshot = CaptureWhen(
            engine,
            aircraft,
            ac => (ac.Phases?.CurrentPhase is RunwayExitPhase exit) && (exit.TurnStarted) && (!exit.IsOnCenterline),
            "CMD257 turning off 28R onto 1L"
        );
        Assert.IsType<RunwayExitPhase>(aircraft.Phases?.CurrentPhase);
        output.WriteLine($"mid-turn snapshot: t={engine.Scenario.ElapsedSeconds} twy={aircraft.Ground.CurrentTaxiway}");
        AssertRestoredRestMatchesLive(recording, engine, aircraft, snapshot);
    }

    private static StateSnapshotDto CaptureWhen(SimulationEngine engine, AircraftState aircraft, Func<AircraftState, bool> condition, string what)
    {
        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            if (condition(aircraft))
            {
                return engine.CaptureSnapshot();
            }
        }

        Assert.Fail($"CMD257 never reached {what}; phase {aircraft.Phases?.CurrentPhase?.Name}");
        return null!;
    }

    /// <summary>
    /// Ticks the live engine on from its snapshot to rest on 1L between 28R and 28L, restores the snapshot into a fresh
    /// engine through the recording's JSON options, ticks it on the same way, and asserts both hold at the same node
    /// within 1 ft of each other.
    /// </summary>
    private void AssertRestoredRestMatchesLive(
        SessionRecording recording,
        SimulationEngine liveEngine,
        AircraftState liveAircraft,
        StateSnapshotDto snapshot
    )
    {
        StateSnapshotDto reread = JsonSerializer.Deserialize<StateSnapshotDto>(
            JsonSerializer.Serialize(snapshot, RecordingJsonOptions.Default),
            RecordingJsonOptions.Default
        )!;
        AssertStopsOn1L(liveEngine, liveAircraft, ExitSide.Left);
        HoldingAfterExitPhase livePhase = Assert.IsType<HoldingAfterExitPhase>(liveAircraft.Phases?.CurrentPhase);

        SimulationEngine restoredEngine = BuildEngine();
        restoredEngine.Replay(recording, 0);
        restoredEngine.RestoreFromSnapshot(reread);
        AircraftState restored = Assert.IsType<AircraftState>(restoredEngine.FindAircraft("CMD257"));
        AssertStopsOn1L(restoredEngine, restored, ExitSide.Left);
        HoldingAfterExitPhase restoredPhase = Assert.IsType<HoldingAfterExitPhase>(restored.Phases?.CurrentPhase);

        double driftFt = GeoMath.DistanceNm(liveAircraft.Position, restored.Position) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"rest: live node={livePhase.HoldShortNodeId} pos=({liveAircraft.Position.Lat:F6},{liveAircraft.Position.Lon:F6}) | "
                + $"restored node={restoredPhase.HoldShortNodeId} pos=({restored.Position.Lat:F6},{restored.Position.Lon:F6}) drift={driftFt:F2}ft"
        );
        Assert.Equal("RWY01L/19R", restored.Ground.CurrentTaxiway);
        Assert.Equal(livePhase.HoldShortNodeId, restoredPhase.HoldShortNodeId);
        Assert.True(driftFt <= 1.0, $"restored aircraft rests {driftFt:F2} ft from the live aircraft's rest position");
    }

    /// <summary>
    /// Held on 1L after the exit, short of 28L as after a taxiway exit between the runways, CROSS 28L takes CMD257 across 28L along
    /// 1L until its tail is past 28L's far runway-edge bar, where it holds.
    /// </summary>
    [Fact]
    public void Cmd257_HeldOn1L_CrossesOnCross28L()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);
        AssertStopsOn1L(engine, aircraft, ExitSide.Left);

        CommandResult cross = engine.SendCommand("CMD257", "CROSS 28L");
        output.WriteLine($"CROSS 28L: {cross.Success} {cross.Message}");
        Assert.True(cross.Success, cross.Message);
        AssertCrosses28LAlong1L(engine, aircraft);
    }

    /// <summary>
    /// Held on 1L after EXIT 1L, CMD257 reads CROSS 28L back naming the runway it holds on, as the exit read it back ("left on
    /// runway one left"): terminal "... at runway 1L", spoken "... at runway one left", never the centreline's RWY name.
    /// </summary>
    [Fact]
    public void Cmd257_HeldOn1L_ReadsCross28LBackAtRunway1L()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = false;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);
        AssertStopsOn1L(engine, aircraft, ExitSide.Left);

        CommandResult cross = engine.SendCommand("CMD257", "CROSS 28L");
        output.WriteLine($"CROSS 28L: {cross.Success} '{cross.PilotReadback?.Speech.Terminal}' / '{cross.PilotReadback?.Speech.Tts}'");
        Assert.True(cross.Success, cross.Message);
        Assert.NotNull(cross.PilotReadback);
        Assert.Contains("at runway 1L", cross.PilotReadback.Speech.Terminal, StringComparison.Ordinal);
        Assert.Contains("at runway one left", cross.PilotReadback.Speech.Tts, StringComparison.Ordinal);
        Assert.DoesNotContain("RWY", cross.PilotReadback.Speech.Terminal, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RWY", cross.PilotReadback.Speech.Tts, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// With AutoPullUpToParallel on, CMD257's exit onto 1L pulls up along 1L to 28L's runway-edge bar and holds short of 28L there,
    /// nose short of the marking; CROSS 28L then takes it across.
    /// </summary>
    [Fact]
    public void Cmd257_AutoPullUp_HoldsShortOf28LOn1L_ThenCrosses()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimulationEngine engine = BuildEngine();
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        Assert.NotNull(engine.Scenario);
        engine.Scenario.AutoPullUpToParallel = true;
        Assert.True(engine.SendCommand("CMD257", "EXIT 1L").Success);

        HoldingShortPhase? hold = null;
        for (int t = 1; (t <= 400) && ((hold is null) || (aircraft.GroundSpeed >= 0.5)); t++)
        {
            engine.TickOneSecond();
            hold = aircraft.Phases?.CurrentPhase as HoldingShortPhase;
            if (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase)
            {
                break;
            }
        }

        output.WriteLine($"pull-up: phase={aircraft.Phases?.CurrentPhase?.Name} twy={aircraft.Ground.CurrentTaxiway} gs={aircraft.GroundSpeed:F1}");
        Assert.True(hold is not null, $"CMD257 did not pull up to 28L's bar on 1L; phase {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.NotNull(hold.HoldShort.TargetName);
        Assert.True(RunwayIdentifier.Parse(hold.HoldShort.TargetName).Contains("28L"), $"held short of {hold.HoldShort.TargetName}, not 28L");
        AirportGroundLayout layout = SfoLayout();
        GroundRunway runway1L = layout.Runways.First(r => r.Id.Contains("1L"));
        double halfFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        LatLon nose = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, halfFt / GeoMath.FeetPerNm);
        double noseDepthFt = DepthPastNearestEdgeBarFt(layout, runway1L, "28L", nose, aircraft.Position);
        output.WriteLine($"held: nose {noseDepthFt:F1} ft past 28L's marking, {SignedCrossTrackFt(aircraft.Position, "28L"):F0} ft from 28L");
        Assert.True(noseDepthFt <= 0.0, $"the nose is {noseDepthFt:F1} ft past 28L's holding position marking on 1L");
        Assert.True(SignedCrossTrackFt(aircraft.Position, "28L") > 0.0, "CMD257 is not north of 28L");

        CommandResult cross = engine.SendCommand("CMD257", "CROSS 28L");
        output.WriteLine($"CROSS 28L: {cross.Success} {cross.Message}");
        Assert.True(cross.Success, cross.Message);
        AssertCrosses28LAlong1L(engine, aircraft);
    }

    private SimulationEngine BuildEngine()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(
            RecordingGroundData.Evergreen("an exit onto a crossing runway needs the runway split at the crossing node"),
            PushPlanStore.CreateShipped()
        );
    }

    /// <summary>
    /// After a CROSS 28L the aircraft enters the crossing and comes to rest clear on the far side: south of 28L's centreline on 1L,
    /// its tail past 28L's far runway-edge bar.
    /// </summary>
    private void AssertCrosses28LAlong1L(SimulationEngine engine, AircraftState aircraft)
    {
        bool sawCrossing = false;
        bool finished = false;
        for (int t = 1; (t <= 400) && !finished; t++)
        {
            engine.TickOneSecond();
            Phase? phase = aircraft.Phases?.CurrentPhase;
            sawCrossing |= phase is CrossingRunwayPhase;
            finished = sawCrossing && (phase is HoldingInPositionPhase or HoldingAfterExitPhase) && (aircraft.GroundSpeed < 1.0);
        }

        output.WriteLine($"after CROSS: phase={aircraft.Phases?.CurrentPhase?.Name} {SignedCrossTrackFt(aircraft.Position, "28L"):F0} ft from 28L");
        Assert.True(sawCrossing, "CMD257 never entered CrossingRunwayPhase after CROSS 28L");
        Assert.True(finished, $"CMD257 did not come to rest clear of 28L; phase {aircraft.Phases?.CurrentPhase?.Name}");
        AirportGroundLayout layout = SfoLayout();
        GroundRunway runway1L = layout.Runways.First(r => r.Id.Contains("1L"));
        double halfFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        LatLon tail = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, -halfFt / GeoMath.FeetPerNm);
        double tailDepthFt = DepthPastNearestEdgeBarFt(layout, runway1L, "28L", tail, aircraft.Position);
        Assert.True(SignedCrossTrackFt(aircraft.Position, "28L") < 0.0, "CMD257 is not south of 28L after the crossing");
        Assert.True(tailDepthFt < 0.0, $"the tail is {tailDepthFt:F1} ft past 28L's far holding position marking");
    }

    /// <summary>
    /// The bundle's own sequence, EXIT 1L at t=1379 then a bare EXIT E: the side the pilot reads back for 1L is the ramp side it
    /// takes, never written as the controller's (RequestedExit.Side stays null), so the later bare EXIT E inherits no side.
    /// </summary>
    [Fact]
    public void Cmd257_Exit1LThenExitE_LeavesTheSideUnsaid()
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("an exit onto a crossing runway needs the runway split at the crossing node"),
            PushPlanStore.CreateShipped()
        );
        AircraftState aircraft = ReplayToTheRollout(engine, archive);
        engine.TickOneSecond();
        CommandResult exit1L = engine.SendCommand("CMD257", "EXIT 1L");
        Assert.True(exit1L.Success, exit1L.Message);
        Assert.Equal("Left on runway 1L", exit1L.PilotReadback?.Speech.Terminal);
        Assert.Null(aircraft.Phases?.RequestedExit?.Side);

        for (int t = 1380; t <= 1390; t++)
        {
            engine.TickOneSecond();
        }

        CommandResult exitE = engine.SendCommand("CMD257", "EXIT E");
        output.WriteLine($"EXIT E: {exitE.Success} {exitE.Message}");
        Assert.Null(aircraft.Phases?.RequestedExit?.Side);
    }

    private AircraftState ReplayToTheRollout(SimulationEngine engine, RecordingArchive archive) =>
        ReplayToTheRollout(engine, archive.ToBaseSessionRecording());

    private AircraftState ReplayToTheRollout(SimulationEngine engine, SessionRecording recording)
    {
        engine.Replay(recording, 1378);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft("CMD257"));
        output.WriteLine(
            $"t=1378: pos=({aircraft.Position.Lat:F6},{aircraft.Position.Lon:F6}) gs={aircraft.GroundSpeed:F0} "
                + $"phase={aircraft.Phases?.CurrentPhase?.Name}"
        );
        Assert.IsType<LandingPhase>(aircraft.Phases?.CurrentPhase);
        return aircraft;
    }

    private static void Capture(SimulationEngine engine, AircraftState aircraft, List<string> lines)
    {
        engine.WarningEmitted += (callsign, line) =>
        {
            if (callsign == aircraft.Callsign)
            {
                lines.Add(line);
            }
        };
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Callsign == aircraft.Callsign)
            {
                lines.Add(entry.Message);
            }
        };
    }

    [Fact]
    public void PassengerGateArrival_BareExit1L_ExitsLeftOnto1L()
    {
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "B738", "UAL1", 2.0) is not { } spawned)
        {
            return;
        }

        spawned.Aircraft.FlightPlan.ReplaceRemarks(GateF14);
        AircraftState aircraft = spawned.Aircraft;
        TickUntilRolling(spawned.Engine, aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        output.WriteLine($"EXIT 1L: {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal("Left on runway 1L", result.PilotReadback?.Speech.Terminal);
        Assert.Null(aircraft.Phases?.RequestedExit?.Side);

        AssertStopsOn1L(spawned.Engine, aircraft, ExitSide.Left);
    }

    /// <summary>
    /// An SFO 28R arrival parking at Signature, the FBO on the north side of 28R (the ramp side right), takes a bare EXIT 1L to the
    /// right, north onto 1L, and stops with its tail past 28R's marking there.
    /// </summary>
    [Fact]
    public void SignatureArrival_BareExit1L_ExitsRightOnto1L()
    {
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "B738", "UAL1", 2.0) is not { } spawned)
        {
            return;
        }

        spawned.Aircraft.FlightPlan.ReplaceRemarks(Signature);
        AircraftState aircraft = spawned.Aircraft;
        TickUntilRolling(spawned.Engine, aircraft);
        CommandResult result = spawned.Engine.SendCommand("UAL1", "EXIT 1L");
        output.WriteLine($"EXIT 1L: {result.Success} {result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal("Right on runway 1L", result.PilotReadback?.Speech.Terminal);
        Assert.Null(aircraft.Phases?.RequestedExit?.Side);

        AssertStopsOn1L(spawned.Engine, aircraft, ExitSide.Right);
    }

    /// <summary>An exit onto 1L with 1L on the search's forbidden list (an authored noTurnoff) is no exit.</summary>
    [Fact]
    public void ForbiddenRunwayExit_IsNoExit()
    {
        AirportGroundLayout layout = SfoLayout();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        GroundNode crossing = CrossingNode(layout, "28R", "1L");
        var preference = new ExitPreference { Taxiway = "1L" };

        Assert.NotNull(layout.FindAdjacentHoldShort(crossing, "28R", runway.TrueHeading, preference));
        HashSet<string> forbidden = new(StringComparer.OrdinalIgnoreCase) { "1L" };
        Assert.Null(layout.FindAdjacentHoldShort(crossing, "28R", runway.TrueHeading, preference, null, forbidden));
    }

    /// <summary>
    /// A runway target is another runway: the landing runway by either of its ends (10L is 28R's other end) and a taxiway name are
    /// not.
    /// </summary>
    [Theory]
    [InlineData("1L", true)]
    [InlineData("01L", true)]
    [InlineData("28R", false)]
    [InlineData("10L", false)]
    [InlineData("B", false)]
    public void ExitRunwayTarget_IsAnotherRunwayOfTheAirport(string token, bool expected) =>
        Assert.Equal(expected, SfoLayout().TryGetExitRunwayCenterline(token, "28R", out _));

    /// <summary>The bar an exit onto a runway ends at protects the landing runway by its whole designator: 8L is not 28L.</summary>
    [Fact]
    public void LandingRunwayBar_MatchesTheWholeDesignator()
    {
        AirportGroundLayout layout = SfoLayout();
        GroundNode bar = layout.Nodes.Values.First(n =>
            (n.Type == GroundNodeType.RunwayHoldShort)
            && (n.EdgeOfRunway is { } on)
            && on.Contains("1L")
            && (n.RunwayId is { } p)
            && p.Contains("28L")
        );

        Assert.True(AirportGroundLayout.IsLandingRunwayBar(bar, "28L"));
        Assert.True(AirportGroundLayout.IsLandingRunwayBar(bar, "10R"));
        Assert.False(AirportGroundLayout.IsLandingRunwayBar(bar, "8L"));
        Assert.False(AirportGroundLayout.IsLandingRunwayBar(bar, "28R"));
    }

    /// <summary>
    /// A turn off one runway onto another is flown at the standard exit speed whatever its angle: SFO 28R onto 1L (about 76°), and
    /// DCA 1 right onto 4, an acute corner a high-speed taxiway at that angle would take faster.
    /// </summary>
    [Theory]
    [InlineData("SFO", "28R", "1L", ExitSide.Left, false)]
    [InlineData("DCA", "1", "04", ExitSide.Right, true)]
    public void RunwayExit_TurnsOffAtTheStandardExitSpeed(string airport, string landing, string exitRunway, ExitSide side, bool acute)
    {
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airport));
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway(airport, landing));
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        AirportGroundLayout.CenterlineExitResult? found = layout.FindOnSidePreferredExit(
            threshold.Lat,
            threshold.Lon,
            runway.TrueHeading,
            runway.Designator,
            new ExitPreference { Taxiway = exitRunway, Side = side },
            side,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: AirportGroundLayout.DefaultMaxIterations
        );
        Assert.NotNull(found);
        AirportGroundLayout.CenterlineExitResult exit = found.Value;
        output.WriteLine($"{airport} {landing} onto {exitRunway}: {exit.Side} at {exit.ExitAngle:F1} deg");
        Assert.Equal(side, exit.Side);
        Assert.Equal(acute, exit.ExitAngle <= 46.0);

        AircraftCategory category = AircraftCategorization.Categorize("B738");
        Assert.Equal(CategoryPerformance.StandardExitSpeed(category), exit.TurnOffSpeed(category));
    }

    private static AirportGroundLayout SfoLayout() => Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));

    private static GroundNode CrossingNode(AirportGroundLayout layout, string a, string b)
    {
        Assert.True(layout.TryGetRunwayCenterlineName(a, out string? nameA));
        Assert.True(layout.TryGetRunwayCenterlineName(b, out string? nameB));
        return layout.Nodes.Values.First(n =>
            n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesTaxiway(nameA)) && n.Edges.Any(e => e.IsRunwayCenterline && e.MatchesTaxiway(nameB))
        );
    }

    /// <summary>Ticks the spawned arrival to its landing rollout, still fast enough that 1L is ahead and reachable.</summary>
    internal static void TickUntilRolling(SimulationEngine engine, AircraftState aircraft)
    {
        for (int t = 1; t <= 300; t++)
        {
            engine.TickOneSecond();
            if ((aircraft.Phases?.CurrentPhase is LandingPhase) && aircraft.IsOnGround)
            {
                return;
            }
        }

        Assert.Fail($"{aircraft.Callsign} never touched down; phase {aircraft.Phases?.CurrentPhase?.Name}");
    }

    private void AssertStopsOn1L(SimulationEngine engine, AircraftState aircraft, ExitSide side)
    {
        for (int t = 1; t <= 400; t++)
        {
            engine.TickOneSecond();
            if (t % 10 == 0)
            {
                output.WriteLine(
                    $"t+{t}: gs={aircraft.GroundSpeed:F0} hdg={aircraft.TrueHeading.Degrees:F0} twy={aircraft.Ground.CurrentTaxiway ?? "(none)"} "
                        + $"phase={aircraft.Phases?.CurrentPhase?.Name}"
                );
            }

            if ((aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase) && (aircraft.GroundSpeed < 0.5))
            {
                break;
            }
        }

        Assert.IsType<HoldingAfterExitPhase>(aircraft.Phases?.CurrentPhase);
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));
        GroundRunway runway1L = layout.Runways.First(r => r.Id.Contains("1L"));
        RunwayInfo info1L = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "1L"));
        double offCentrelineFt =
            Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(
                    aircraft.Position,
                    new LatLon(info1L.ThresholdLatitude, info1L.ThresholdLongitude),
                    info1L.TrueHeading
                )
            ) * GeoMath.FeetPerNm;
        Assert.True(offCentrelineFt < 20.0, $"{aircraft.Callsign} stopped {offCentrelineFt:F0} ft off 1L's centreline");

        double halfFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        LatLon nose = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, halfFt / GeoMath.FeetPerNm);
        LatLon tail = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, -halfFt / GeoMath.FeetPerNm);
        double tailDepthFt = DepthPastNearestEdgeBarFt(layout, runway1L, "28R", tail, aircraft.Position);
        double noseDepthFt = DepthPastNearestEdgeBarFt(layout, runway1L, "28L", nose, aircraft.Position);
        double from28RFt = SignedCrossTrackFt(aircraft.Position, "28R");
        double from28LFt = SignedCrossTrackFt(aircraft.Position, "28L");
        output.WriteLine(
            $"stop: tail {tailDepthFt:F1} ft past 28R's marking, nose {noseDepthFt:F1} ft past 28L's; {from28RFt:F0} ft from 28R's centreline"
        );
        Assert.True(tailDepthFt < 0.0, $"the tail is {tailDepthFt:F1} ft past 28R's holding position marking on 1L");
        Assert.True(noseDepthFt <= 0.0, $"the nose is {noseDepthFt:F1} ft past 28L's holding position marking on 1L");
        if (side == ExitSide.Left)
        {
            // Between the two runways: left (south) of 28R's centreline and right (north) of 28L's.
            Assert.True(
                (from28RFt < 0.0) && (from28LFt > 0.0),
                $"{aircraft.Callsign} stopped {from28RFt:F0} ft from 28R's centreline and {from28LFt:F0} ft from 28L's, not between them"
            );
        }
        else
        {
            Assert.True(from28RFt > 0.0, $"{aircraft.Callsign} stopped {from28RFt:F0} ft from 28R's centreline, not north of it");
        }
    }

    private static double SignedCrossTrackFt(LatLon position, string end)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", end));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return GeoMath.SignedCrossTrackDistanceNm(position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// How far (ft) <paramref name="point"/> lies past the marking of the runway-edge bar on <paramref name="held"/> protecting
    /// <paramref name="protectedEnd"/> nearest the aircraft, toward that runway.
    /// </summary>
    private static double DepthPastNearestEdgeBarFt(AirportGroundLayout layout, GroundRunway held, string protectedEnd, LatLon point, LatLon from)
    {
        RunwayInfo protectedInfo = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", protectedEnd));
        GroundNode? bar = layout
            .Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort)
                && (n.EdgeOfRunway is { } on)
                && on.Equals(held.Id)
                && (n.RunwayId is { } protects)
                && protects.Contains(protectedEnd)
            )
            .MinBy(n => GeoMath.DistanceNm(n.Position, from));
        Assert.NotNull(bar);
        return RunwayHoldBars.DepthPastMarkingFt(layout, protectedInfo, bar, point, from);
    }
}

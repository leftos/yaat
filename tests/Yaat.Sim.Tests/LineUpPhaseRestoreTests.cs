using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// A <see cref="LineUpPhase"/> that comes back from a snapshot must still fly the line-up it was in the middle of.
/// The snapshot carries the phase's mode and progress but not its maneuver — the plan, the graph route, the
/// navigator and the arc playback are live objects — and <see cref="PhaseRunner"/> only calls <c>OnStart</c> on a
/// Pending phase, so a restored Active instance rebuilds itself on its first <c>OnTick</c> from the aircraft's
/// current pose (the same contract <see cref="Phases.Ground.CrossingRunwayPhase"/> uses for its navigator).
///
/// <para>
/// The rebuild has to hold at <em>every</em> second of the maneuver, not just the taxiway end of it: a restore
/// taken in the back half of the turn sits within a main-gear turn radius of the centerline, where the taxiway graph
/// has nothing to route and <see cref="LineUpGeometry.Compute"/> declines to plan. The theories below restore one
/// snapshot per second of the whole line-up and require each one to finish it.
/// </para>
///
/// <para>
/// Recording: S2-OAK-4 diagonal-lineup fixture — N436MS receives <c>CTO</c> at t=47 from hold-short of 28R on
/// taxiway B, the same fixture <see cref="Simulation.DiagonalLineup28rTests"/> uses for the un-restored contract.
/// </para>
/// </summary>
public class LineUpPhaseRestoreTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/diagonal-lineup-28r-recording.zip";
    private const string Callsign = "N436MS";
    private const int CtoSecond = 47;
    private const int BudgetSeconds = 90;

    /// <summary>Seconds of maneuver the bands must cover, so a shorter fixture cannot silently gut the theories.</summary>
    private const int MinimumBandSeconds = 20;

    /// <summary>Offset used by the single-case tests: far enough in to be past the taxiway, short of the centerline.</summary>
    private const int MidManeuverSeconds = 2;

    /// <summary>Seconds allowed for the hold to settle after the line-up hands off, before the end state is judged.</summary>
    private const int SettleSeconds = 15;

    /// <summary>Widest the LUAW hold sits off the centerline when the line-up was resumed on the straight rollout.</summary>
    private const double ResumedRolloutMaxCrossFt = 25.0;

    /// <summary>Most the LUAW hold sits off the runway heading when the line-up was resumed on the straight rollout.</summary>
    private const double ResumedRolloutMaxHeadingOffDeg = 10.0;

    /// <summary>The snapshot fields that carry a line-up's saved maneuver (state and start pose) as the recording JSON writes them.</summary>
    private static readonly string[] SavedManeuverFields = ["ManeuverState", "PlanStartLat", "PlanStartLon", "PlanStartHeadingDeg"];

    // One pass per mode captures a snapshot for every second the aircraft spends in LineUpPhase, so each theory
    // case pays only for its own restore. The DTOs are read-only to the restore path (it builds fresh state).
    private static readonly Lazy<IReadOnlyList<StateSnapshotDto>> RollingBand = new(() => CaptureBand(luaw: false));
    private static readonly Lazy<IReadOnlyList<StateSnapshotDto>> LuawBand = new(() => CaptureBand(luaw: true));

    private static SessionRecording? LoadRecording() => RecordingLoader.Load(RecordingPath);

    private static SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        return TestVnasData.NavigationDb is null ? null : new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
    }

    /// <summary>
    /// Replay to the clearance, then tick one second at a time, capturing the world at every second the aircraft
    /// spends in <see cref="LineUpPhase"/>. Empty when the fixture is unavailable — the tests skip on that.
    /// </summary>
    private static List<StateSnapshotDto> CaptureBand(bool luaw)
    {
        var band = new List<StateSnapshotDto>();
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return band;
        }

        // LUAW replaces the recorded CTO: stop one second short of it and issue the clearance instead.
        engine.Replay(recording, luaw ? CtoSecond - 1 : CtoSecond);
        if (luaw)
        {
            engine.SendCommand(Callsign, "LUAW");
        }

        for (int i = 0; i < 30; i++)
        {
            if (engine.FindAircraft(Callsign)?.Phases?.CurrentPhase is LineUpPhase)
            {
                break;
            }
            engine.TickOneSecond();
        }

        for (int second = 1; second <= BudgetSeconds; second++)
        {
            engine.TickOneSecond();
            if (engine.FindAircraft(Callsign)?.Phases?.CurrentPhase is not LineUpPhase)
            {
                break;
            }
            band.Add(engine.CaptureSnapshot());
        }

        return band;
    }

    /// <summary>Load the scenario into a second engine and hand it the snapshot's world.</summary>
    private static SimulationEngine? RestoreInFreshEngine(StateSnapshotDto snapshot)
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? engine = BuildEngine();
        if (recording is null || engine is null)
        {
            return null;
        }

        engine.Replay(recording, 1);
        engine.RestoreFromSnapshot(snapshot);
        return engine;
    }

    /// <summary>
    /// A band snapshot restored into the resumed aligned rollout: its second of the band, the snapshot, the ground yaw
    /// rate the rollout published, and the engine it was restored into (already ticked once, so the rebuild has run).
    /// </summary>
    private readonly record struct ResumedRollout(int Second, StateSnapshotDto Snapshot, double Rate, SimulationEngine Engine);

    /// <summary>
    /// The first band snapshot whose restore rebuilds into the resumed aligned rollout: one tick after the restore the
    /// phase is still current, in <see cref="LineUpPhase.State.Rollout"/>, with the ground yaw rate published. That is
    /// the phase's restore-only answer to a mid-turn pose and the only place it writes
    /// <see cref="ControlTargets.TurnRateOverride"/>; the snapshot itself carries none, because the live run the band
    /// was captured from never published one.
    ///
    /// <para>
    /// The snapshot's saved maneuver is stripped first (an older snapshot's shape, see
    /// <see cref="StripSavedManeuver"/>): a snapshot that carries one resumes the maneuver it recorded and never
    /// reaches the rollout, so the resumed rollout exists only for the shape the issue was filed against.
    /// </para>
    /// </summary>
    private static ResumedRollout? FindResumedRollout(IReadOnlyList<StateSnapshotDto> band)
    {
        for (int i = 0; i < band.Count; i++)
        {
            StateSnapshotDto stripped = StripSavedManeuver(band[i]);
            SimulationEngine? engine = RestoreInFreshEngine(stripped);
            if (engine is null)
            {
                return null;
            }

            engine.TickOneSecond();
            AircraftState? ac = engine.FindAircraft(Callsign);
            if ((ac?.Phases?.CurrentPhase is LineUpPhase { CurrentState: LineUpPhase.State.Rollout }) && (ac.Targets.TurnRateOverride is { } rate))
            {
                return new ResumedRollout(i + 1, stripped, rate, engine);
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="snapshot"/> with the saved-maneuver state and start pose taken out of its line-up phase on the
    /// way through the recording JSON, so the restore rebuilds the line-up from the aircraft's pose instead of
    /// resuming the maneuver it recorded.
    /// </summary>
    private static StateSnapshotDto StripSavedManeuver(StateSnapshotDto snapshot)
    {
        JsonNode node = Assert.IsType<JsonNode>(JsonSerializer.SerializeToNode(snapshot, RecordingJsonOptions.Default), exactMatch: false);
        List<JsonObject> lineUps = [.. LineUpPhaseObjects(node)];
        Assert.NotEmpty(lineUps);
        foreach (JsonObject lineUp in lineUps)
        {
            foreach (string field in SavedManeuverFields)
            {
                lineUp.Remove(field);
            }
        }

        return Assert.IsType<StateSnapshotDto>(node.Deserialize<StateSnapshotDto>(RecordingJsonOptions.Default));
    }

    /// <summary>Every JSON object under <paramref name="node"/> that is a <see cref="LineUpPhaseDto"/>.</summary>
    private static IEnumerable<JsonObject> LineUpPhaseObjects(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if ((obj["$type"] is JsonValue type) && (type.GetValueKind() == JsonValueKind.String) && (type.GetValue<string>() == "LineUp"))
            {
                yield return obj;
            }

            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                foreach (JsonObject found in LineUpPhaseObjects(property.Value))
                {
                    yield return found;
                }
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                foreach (JsonObject found in LineUpPhaseObjects(item))
                {
                    yield return found;
                }
            }
        }
    }

    private readonly record struct RunResult(bool Reached, int Seconds, LatLon Position, double GroundSpeedKts, string EndPhase);

    /// <summary>Tick until the aircraft leaves <see cref="LineUpPhase"/>, reporting where and when it happened.</summary>
    private static RunResult RunUntilLineUpEnds(SimulationEngine engine, int budgetSeconds)
    {
        for (int second = 1; second <= budgetSeconds; second++)
        {
            engine.TickOneSecond();
            AircraftState? ac = engine.FindAircraft(Callsign);
            if (ac is null)
            {
                break;
            }

            Phase? phase = ac.Phases?.CurrentPhase;
            if (phase is not LineUpPhase)
            {
                return new RunResult(true, second, ac.Position, ac.GroundSpeed, phase?.GetType().Name ?? "(none)");
            }
        }

        AircraftState? last = engine.FindAircraft(Callsign);
        return new RunResult(
            false,
            budgetSeconds,
            last?.Position ?? new LatLon(0, 0),
            last?.GroundSpeed ?? 0,
            last?.Phases?.CurrentPhase?.GetType().Name ?? "(none)"
        );
    }

    /// <summary>
    /// Tick sub-tick by sub-tick until the phase the line-up hands off to has settled, and report that phase.
    ///
    /// <para>
    /// A <c>CTO</c> pre-satisfies <see cref="LinedUpAndWaitingPhase"/>'s only requirement, and a mid-phase rolling
    /// upgrade leaves the LUAW in the phase list, so a rolling line-up whose list still carries one hands off
    /// <em>through</em> it: <see cref="PhaseRunner"/> advances one phase per tick, so the LUAW is the current
    /// phase for exactly one physics sub-tick and completes on the next. Sampling once a second catches that
    /// hand-off only when the line-up happens to end on the last sub-tick of a second — a sampling artifact of
    /// the taxi/rollout speed profile, not a state the aircraft dwells in. This steps over that single tick and
    /// nothing more: a LUAW still current a tick later is a real hold and is reported as the end phase.
    /// </para>
    /// </summary>
    private static RunResult RunUntilLineUpSettles(SimulationEngine engine, int budgetSeconds)
    {
        const int handOffTickAllowance = 1;
        double subDelta = 1.0 / SimulationEngine.PhysicsSubTickRate;
        int handOffTicks = 0;

        for (int second = 1; second <= budgetSeconds; second++)
        {
            RunResult? settled = null;

            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(subDelta, sub);

                AircraftState? ac = engine.FindAircraft(Callsign);
                if (ac is null)
                {
                    break;
                }

                Phase? phase = ac.Phases?.CurrentPhase;
                if (phase is LineUpPhase)
                {
                    continue;
                }

                if (phase is LinedUpAndWaitingPhase && handOffTicks < handOffTickAllowance)
                {
                    handOffTicks++;
                    continue;
                }

                settled ??= new RunResult(true, second, ac.Position, ac.GroundSpeed, phase?.GetType().Name ?? "(none)");
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);

            if (settled is { } result)
            {
                return result;
            }
        }

        AircraftState? last = engine.FindAircraft(Callsign);
        return new RunResult(
            false,
            budgetSeconds,
            last?.Position ?? new LatLon(0, 0),
            last?.GroundSpeed ?? 0,
            last?.Phases?.CurrentPhase?.GetType().Name ?? "(none)"
        );
    }

    private static RunwayInfo Runway28R()
    {
        RunwayInfo? runway = TestVnasData.NavigationDb!.GetRunway("KOAK", "28R");
        Assert.NotNull(runway);
        return runway;
    }

    /// <summary>Cross-track (ft, unsigned) and heading offset (°) of the restored pose — the two the rebuild judges.</summary>
    private static (double CrossFt, double HeadingOffDeg) PoseAgainstRunway(AircraftState ac, RunwayInfo runway)
    {
        double crossFt =
            Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(ac.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading)
            ) * GeoMath.FeetPerNm;
        return (crossFt, Math.Abs(runway.TrueHeading.SignedAngleTo(ac.TrueHeading)));
    }

    /// <summary>Restore one band snapshot and run it out, logging the pose it started from.</summary>
    private RunResult RestoreAndRun(StateSnapshotDto snapshot, int offsetSeconds)
    {
        SimulationEngine? engine = RestoreInFreshEngine(snapshot);
        Assert.NotNull(engine);
        AircraftState? ac = engine.FindAircraft(Callsign);
        Assert.NotNull(ac);
        Assert.IsType<LineUpPhase>(ac.Phases?.CurrentPhase);

        (double crossFt, double headingOffDeg) = PoseAgainstRunway(ac, Runway28R());
        RunResult run = RunUntilLineUpEnds(engine, BudgetSeconds);
        output.WriteLine(
            $"+{offsetSeconds}s: restored at cross={crossFt:F1}ft hdgOff={headingOffDeg:F1}° gs={ac.GroundSpeed:F1}kt "
                + $"-> {run.EndPhase} at +{run.Seconds}s gs={run.GroundSpeedKts:F1}kt"
        );
        return run;
    }

    /// <summary>Both bands must cover the whole maneuver, or the per-second theories below prove nothing.</summary>
    [Fact]
    public void LineUpBands_CoverTheWholeManeuver()
    {
        if (RollingBand.Value.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        output.WriteLine($"rolling band: {RollingBand.Value.Count}s, LUAW band: {LuawBand.Value.Count}s");
        Assert.True(RollingBand.Value.Count >= MinimumBandSeconds, $"rolling line-up band is only {RollingBand.Value.Count}s");
        Assert.True(LuawBand.Value.Count >= MinimumBandSeconds, $"LUAW line-up band is only {LuawBand.Value.Count}s");
    }

    /// <summary>
    /// A rolling CTO restored at any second of the line-up still reaches <see cref="TakeoffPhase"/>. The back-half
    /// offsets are the ones that bite: the aircraft is inside a main-gear turn radius of the centerline, where the
    /// taxiway graph cannot route and the synthetic geometry declines to plan.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    public void RollingCto_RestoredAtEachSecondOfTheLineUp_ReachesTakeoff(int offsetSeconds)
    {
        IReadOnlyList<StateSnapshotDto> band = RollingBand.Value;
        if (band.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        if (offsetSeconds > band.Count)
        {
            output.WriteLine($"SKIP: +{offsetSeconds}s is past the {band.Count}s maneuver");
            return;
        }

        RunResult run = RestoreAndRun(band[offsetSeconds - 1], offsetSeconds);
        Assert.Equal("TakeoffPhase", run.EndPhase);
    }

    /// <summary>
    /// The LUAW counterpart: a restore at any second of the line-up ends stopped on the centerline in
    /// <see cref="LinedUpAndWaitingPhase"/>, never parked short of the pavement by the fault branch.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    public void Luaw_RestoredAtEachSecondOfTheLineUp_HoldsInPositionOnTheCentreline(int offsetSeconds)
    {
        IReadOnlyList<StateSnapshotDto> band = LuawBand.Value;
        if (band.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        if (offsetSeconds > band.Count)
        {
            output.WriteLine($"SKIP: +{offsetSeconds}s is past the {band.Count}s maneuver");
            return;
        }

        SimulationEngine? engine = RestoreInFreshEngine(band[offsetSeconds - 1]);
        Assert.NotNull(engine);
        AircraftState? restored = engine.FindAircraft(Callsign);
        Assert.NotNull(restored);
        LineUpPhase restoredPhase = Assert.IsType<LineUpPhase>(restored.Phases?.CurrentPhase);
        Assert.False(restoredPhase.RollingMode, "fixture check: a LUAW line-up is not rolling");

        RunwayInfo runway = Runway28R();
        (double crossFt, double headingOffDeg) = PoseAgainstRunway(restored, runway);
        RunResult run = RunUntilLineUpEnds(engine, BudgetSeconds);
        output.WriteLine($"+{offsetSeconds}s: restored at cross={crossFt:F1}ft hdgOff={headingOffDeg:F1}° -> {run.EndPhase} at +{run.Seconds}s");

        Assert.Equal("LinedUpAndWaitingPhase", run.EndPhase);

        // A line-up that was already aligned when the snapshot was taken hands off while still rolling, and
        // LinedUpAndWaitingPhase brakes it to a stop of its own (TargetSpeed = 0 in OnStart). Judge the hold once
        // it has settled rather than at the instant of hand-off.
        for (int i = 0; i < SettleSeconds; i++)
        {
            if (engine.FindAircraft(Callsign) is { GroundSpeed: < 0.5 })
            {
                break;
            }
            engine.TickOneSecond();
        }

        AircraftState? ac = engine.FindAircraft(Callsign);
        Assert.NotNull(ac);
        Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases?.CurrentPhase);

        (double endCrossFt, double endHeadingOffDeg) = PoseAgainstRunway(ac, runway);
        output.WriteLine($"+{offsetSeconds}s: settled at cross={endCrossFt:F1}ft hdgOff={endHeadingOffDeg:F1}° gs={ac.GroundSpeed:F2}kt");

        Assert.True(RunwayOccupancy.IsWithinPavement(ac.Position, runway), $"holding off the pavement ({endCrossFt:F1}ft from centerline)");
        Assert.True(ac.GroundSpeed < 1.0, $"a LUAW hold must be stopped, gs={ac.GroundSpeed:F2}kt");

        // Bounds of the resumed rollout, not of a normal line-up. A restore taken in the front half re-plans the
        // turn and holds on the paint (< 5 ft); one taken deep in the turn finishes on the straight rollout, which
        // carries the aircraft outward while the nose comes round and can stop it a few degrees short of the
        // runway heading. These pin that band where it is — the un-restored contract (cross < 5 ft, hdg < 2°)
        // lives in DiagonalLineup28rTests.
        Assert.True(endCrossFt <= ResumedRolloutMaxCrossFt, $"cross-centerline {endCrossFt:F1}ft exceeds {ResumedRolloutMaxCrossFt:F1}ft");
        Assert.True(endHeadingOffDeg <= ResumedRolloutMaxHeadingOffDeg, $"holding {endHeadingOffDeg:F1}° off the runway heading");
    }

    /// <summary>
    /// The restored aircraft flies the rest of the line-up the way the un-restored one does: same hand-off second
    /// (within two) from the same place (within 50 ft).
    /// </summary>
    [Fact]
    public void RollingCto_RestoredMidLineUp_ReachesTakeoffLikeTheUnrestoredTwin()
    {
        SessionRecording? recording = LoadRecording();
        SimulationEngine? twin = BuildEngine();
        if (recording is null || twin is null)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        twin.Replay(recording, CtoSecond);
        for (int i = 0; i < 30; i++)
        {
            if (twin.FindAircraft(Callsign)?.Phases?.CurrentPhase is LineUpPhase)
            {
                break;
            }
            twin.TickOneSecond();
        }

        for (int i = 0; i < MidManeuverSeconds; i++)
        {
            twin.TickOneSecond();
        }

        AircraftState? live = twin.FindAircraft(Callsign);
        Assert.NotNull(live);
        LineUpPhase livePhase = Assert.IsType<LineUpPhase>(live.Phases?.CurrentPhase);
        Assert.True(livePhase.RollingMode, "fixture check: the recorded CTO must put the line-up in rolling mode");

        SimulationEngine? restoredEngine = RestoreInFreshEngine(twin.CaptureSnapshot());
        Assert.NotNull(restoredEngine);
        AircraftState? restoredAc = restoredEngine.FindAircraft(Callsign);
        Assert.NotNull(restoredAc);
        LineUpPhase restoredPhase = Assert.IsType<LineUpPhase>(restoredAc.Phases?.CurrentPhase);
        Assert.True(restoredPhase.RollingMode, "RollingMode must survive the snapshot round trip");

        RunResult twinRun = RunUntilLineUpEnds(twin, BudgetSeconds);
        RunResult restoredRun = RunUntilLineUpEnds(restoredEngine, BudgetSeconds);

        output.WriteLine($"twin:     +{twinRun.Seconds}s -> {twinRun.EndPhase} gs={twinRun.GroundSpeedKts:F1}kt");
        output.WriteLine($"restored: +{restoredRun.Seconds}s -> {restoredRun.EndPhase} gs={restoredRun.GroundSpeedKts:F1}kt");

        Assert.True(twinRun.Reached, $"fixture check: the un-restored twin never left LineUpPhase within {BudgetSeconds}s");
        Assert.Equal("TakeoffPhase", twinRun.EndPhase);
        Assert.Equal("TakeoffPhase", restoredRun.EndPhase);

        int secondsDelta = Math.Abs(restoredRun.Seconds - twinRun.Seconds);
        Assert.True(secondsDelta <= 2, $"restored reached takeoff {secondsDelta}s from the twin (+{restoredRun.Seconds}s vs +{twinRun.Seconds}s)");

        double offsetFt = GeoMath.DistanceNm(twinRun.Position, restoredRun.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"hand-off offset: {offsetFt:F1}ft");
        Assert.True(offsetFt <= 50.0, $"restored handed off {offsetFt:F1}ft from the twin's hand-off position");
    }

    /// <summary>
    /// A <c>CTO</c> that lands on a restored line-up before its first tick must upgrade it to rolling. The phase
    /// has not rebuilt yet, so its state machine still reads <c>Setup</c> — the upgrade gate must not mistake that
    /// for a phase that never started.
    ///
    /// <para>
    /// The restored list still carries the <see cref="LinedUpAndWaitingPhase"/> the snapshot was taken under, and
    /// the <c>CTO</c> pre-satisfies it, so the hand-off runs through it for one sub-tick. Judged by
    /// <see cref="RunUntilLineUpSettles"/> rather than at second boundaries, where catching that tick is down to
    /// where in the second the rollout happens to end.
    /// </para>
    /// </summary>
    [Fact]
    public void RestoredLuaw_CtoBeforeTheFirstTick_UpgradesToRollingAndTakesOff()
    {
        IReadOnlyList<StateSnapshotDto> band = LuawBand.Value;
        if (band.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        SimulationEngine? engine = RestoreInFreshEngine(band[band.Count / 2]);
        Assert.NotNull(engine);
        AircraftState? ac = engine.FindAircraft(Callsign);
        Assert.NotNull(ac);
        LineUpPhase phase = Assert.IsType<LineUpPhase>(ac.Phases?.CurrentPhase);
        Assert.False(phase.RollingMode);
        Assert.True(
            ac.IndicatedAirspeed > LineUpPhase.RollingUpgradeMinSpeedKts,
            $"fixture check: the upgrade gate needs the aircraft still moving, ias={ac.IndicatedAirspeed:F1}kt"
        );

        CommandResult result = engine.SendCommand(Callsign, "CTO");
        Assert.True(result.Success, $"CTO refused: {result.Message}");
        Assert.True(phase.RollingMode, "CTO on a restored, not-yet-rebuilt line-up must upgrade it to rolling");

        RunResult run = RunUntilLineUpSettles(engine, BudgetSeconds);
        output.WriteLine($"restored LUAW + CTO: -> {run.EndPhase} at +{run.Seconds}s gs={run.GroundSpeedKts:F1}kt");
        Assert.Equal("TakeoffPhase", run.EndPhase);
    }

    /// <summary>
    /// A <c>CM</c> that fires during a restored mid-turn LUAW rollout must leave the resumed rollout's ground yaw rate
    /// in place. The line-up accepts CM/DM, applies them without touching <see cref="ControlTargets.TurnRateOverride"/>,
    /// and keeps the phase, so the rest of the swing still runs at the taxiing yaw rate rather than reverting to the
    /// airborne one.
    /// </summary>
    [Fact]
    public void RestoredLuawResumedRollout_ClimbMaintainMidSwing_KeepsTheGroundYawRate()
    {
        IReadOnlyList<StateSnapshotDto> band = LuawBand.Value;
        if (band.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        ResumedRollout? candidate = FindResumedRollout(band);
        Assert.True(candidate.HasValue, $"no second of the {band.Count}s LUAW band restores into the resumed rollout");
        ResumedRollout run = candidate.Value;
        output.WriteLine($"+{run.Second}s: resumed rollout published yaw={run.Rate:F3}°/s");

        CommandResult result = run.Engine.SendCommand(Callsign, "CM 050");
        Assert.True(result.Success, $"CM 050 refused during the resumed rollout: {result.Message}");

        AircraftState? after = run.Engine.FindAircraft(Callsign);
        Assert.NotNull(after);
        Assert.IsType<LineUpPhase>(after.Phases?.CurrentPhase);
        Assert.Equal(run.Rate, after.Targets.TurnRateOverride);

        int ticks = 0;
        for (int second = 1; second <= BudgetSeconds; second++)
        {
            run.Engine.TickOneSecond();
            AircraftState? ac = run.Engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            if (ac.Phases?.CurrentPhase is not LineUpPhase)
            {
                break;
            }

            ticks++;
            Assert.True(
                (ac.Targets.TurnRateOverride is { } rate) && (rate == run.Rate),
                $"+{run.Second + second}s: the ground yaw rate became "
                    + $"{ac.Targets.TurnRateOverride?.ToString("F3", CultureInfo.InvariantCulture) ?? "none"} "
                    + $"during LineUpPhase (was {run.Rate:F3}°/s)"
            );
        }

        output.WriteLine($"+{run.Second}s: override held for {ticks} tick(s) after CM 050");
        Assert.True(ticks > 0, "fixture check: the resumed rollout ended before a tick could observe the rate");
    }

    /// <summary>
    /// The same restored rollout accepts a <c>CTO</c> mid-swing: the upgrade to rolling leaves the published ground yaw
    /// rate alone (it only flips <see cref="LineUpPhase.RollingMode"/>), and the aircraft then takes off.
    /// </summary>
    [Fact]
    public void RestoredLuawResumedRollout_CtoMidSwing_KeepsTheGroundYawRateAndTakesOff()
    {
        IReadOnlyList<StateSnapshotDto> band = LuawBand.Value;
        if (band.Count == 0)
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        ResumedRollout? candidate = FindResumedRollout(band);
        Assert.True(candidate.HasValue, $"no second of the {band.Count}s LUAW band restores into the resumed rollout");
        ResumedRollout run = candidate.Value;

        AircraftState? restored = run.Engine.FindAircraft(Callsign);
        Assert.NotNull(restored);
        LineUpPhase phase = Assert.IsType<LineUpPhase>(restored.Phases?.CurrentPhase);
        Assert.Equal(LineUpPhase.State.Rollout, phase.CurrentState);
        Assert.Equal(run.Rate, restored.Targets.TurnRateOverride);
        output.WriteLine(
            $"+{run.Second}s: restored mid-swing at gs={restored.GroundSpeed:F1}kt ias={restored.IndicatedAirspeed:F1}kt, " + $"yaw={run.Rate:F3}°/s"
        );

        CommandResult result = run.Engine.SendCommand(Callsign, "CTO");
        Assert.True(result.Success, $"CTO refused during the resumed rollout: {result.Message}");

        AircraftState? cleared = run.Engine.FindAircraft(Callsign);
        Assert.NotNull(cleared);
        Assert.True(
            (cleared.Targets.TurnRateOverride is { } keptRate) && (keptRate == run.Rate),
            "CTO changed the resumed rollout's ground yaw rate to "
                + $"{cleared.Targets.TurnRateOverride?.ToString("F3", CultureInfo.InvariantCulture) ?? "none"} "
                + $"(was {run.Rate:F3}°/s)"
        );

        RunResult takeoff = RunUntilLineUpSettles(run.Engine, BudgetSeconds);
        output.WriteLine($"+{run.Second}s: CTO -> {takeoff.EndPhase} at +{takeoff.Seconds}s gs={takeoff.GroundSpeedKts:F1}kt");
        Assert.Equal("TakeoffPhase", takeoff.EndPhase);
    }

    /// <summary>
    /// A restore without the saved maneuver (an older snapshot's shape), taken with the aircraft already aligned on
    /// the runway, has no line-up left to fly: the rebuild from the pose completes the phase on its first tick and
    /// hands off, rather than re-planning (or faulting) around a pose whose maneuver already ran. A snapshot that
    /// carries the maneuver resumes its rollout instead (<see cref="Simulation.LineUpRestoreRoundTripTests"/>).
    /// </summary>
    [Fact]
    public void RestoredWithoutTheSavedManeuver_AlreadyAlignedOnRunway_CompletesOnTheFirstTick()
    {
        const double rwyHeadingDeg = 280.0;
        const double threshLat = 37.0;
        const double threshLon = -122.0;
        (double endLat, double endLon) = GeoMath.ProjectPoint(threshLat, threshLon, new TrueHeading(rwyHeadingDeg), 2.0);
        RunwayInfo runway = TestRunwayFactory.Make(
            designator: "28R",
            thresholdLat: threshLat,
            thresholdLon: threshLon,
            endLat: endLat,
            endLon: endLon,
            heading: rwyHeadingDeg
        );

        // On the centerline 500 ft downfield, on runway heading: the pose a rolling line-up ends in.
        (double acLat, double acLon) = GeoMath.ProjectPoint(threshLat, threshLon, new TrueHeading(rwyHeadingDeg), 500.0 / GeoMath.FeetPerNm);
        var aircraft = new AircraftState
        {
            Callsign = "LUTEST",
            AircraftType = "B738",
            Position = new LatLon(acLat, acLon),
            TrueHeading = new TrueHeading(rwyHeadingDeg),
            IndicatedAirspeed = 8,
            IsOnGround = true,
        };

        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 0.25,
            Runway = runway,
            FieldElevation = 0,
            GroundLayout = new AirportGroundLayout { AirportId = "KTEST" },
            Logger = NullLogger.Instance,
        };

        var phase = new LineUpPhase();
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Add(new TakeoffPhase());
        phase.OnStart(ctx);
        phase.Status = PhaseStatus.Active;
        Assert.True(phase.RollingMode, "fixture check: a TakeoffPhase next in the list means rolling mode");

        LineUpPhaseDto captured = Assert.IsType<LineUpPhaseDto>(phase.ToSnapshot());
        Assert.NotNull(captured.ManeuverState);
        var withoutManeuver = new LineUpPhaseDto
        {
            Status = captured.Status,
            ElapsedSeconds = captured.ElapsedSeconds,
            Requirements = captured.Requirements,
            RunwayHeadingDeg = captured.RunwayHeadingDeg,
            RollingMode = captured.RollingMode,
            HoldPosition = captured.HoldPosition,
        };
        var restored = LineUpPhase.FromSnapshot(withoutManeuver);

        Assert.True(restored.RollingMode, "RollingMode must survive the snapshot round trip");
        Assert.True(
            restored.OnTick(ctx),
            $"a restored line-up already aligned on the runway must complete on its first tick (state={restored.CurrentState})"
        );
    }
}

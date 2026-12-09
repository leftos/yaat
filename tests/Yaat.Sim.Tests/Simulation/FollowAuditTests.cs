using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// E2E tests born from the FOLLOW audit of bundle
/// `S2-OAK-3 (2) | VFR Sequencing` (recorded 2026-05-10). The audit identified
/// five distinct FOLLOW behaviors that did not match user expectations across
/// seven FOLLOW commands in the recording. Each `[Fact]` here pins one of them
/// against the bundled snapshot stream so a regression is caught at CI time.
///
/// Bundle is installed under
/// `TestData/4d4344011a72.zip`
/// (distinct from `s2-oak3-vfr-sequencing-recording...` used by
/// <see cref="FollowBreaksOnLeaderPatternEntryTests"/>).
/// </summary>
public class FollowAuditTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/4d4344011a72.zip";

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase? navDb = TestVnasData.NavigationDb;
        if (navDb is null)
        {
            return null;
        }

        var groundData = new TestAirportGroundData();
        SimLogBuilder
            .CreateForTest(output)
            .EnableCategory("VfrFollowPhase", LogLevel.Debug)
            .EnableCategory("AirborneFollowHelper", LogLevel.Debug)
            .EnableCategory("CommandDispatcher", LogLevel.Debug)
            .InitializeSimLog();

        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    /// <summary>
    /// Bug 1: FOLLOW issued while the follower is on Upwind (just touched-and-went
    /// and is climbing on the next circuit) currently throws away the in-pattern
    /// state and routes through `[PatternEntry] -> Downwind -> Base -> Final ->
    /// Landing` with a `[PTN-LEADIN, PTN-ENTRY]` route — even though the new lead
    /// is on the same runway. After the fix, the existing UpwindPhase should be
    /// preserved and only `FollowingCallsign` updated.
    ///
    /// Recorded incident: at t=1108, N172SP (in UpwindPhase after the t=1060
    /// touch-and-go) was given `FOLLOW N2BP`. Recording shows phases rebuilt to
    /// PatternEntry at t=1110.
    /// </summary>
    [Fact]
    public void Bug1_FollowFromUpwind_PreservesPattern()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);

            // Snapshot at t=1107 lands on snap=221 (t=1105) — 3s before FOLLOW
            // at t=1108. Replay forward to t=1115 to observe the post-FOLLOW
            // phase rebuild (recording shows it at t=1110).
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(1107);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=1107 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);
            int startTime = (int)snapshot.ElapsedSeconds;
            output.WriteLine($"Restored snapshot at t={startTime}");

            engine.ReplayRange(startTime, 1115, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N172SP");
            Assert.NotNull(follower);
            int phaseCount = follower.Phases?.Phases.Count ?? 0;
            output.WriteLine(
                $"t=1115: N172SP phase={follower.Phases?.CurrentPhase?.GetType().Name ?? "(null)"} "
                    + $"chainLen={phaseCount} "
                    + $"following={follower.Approach.FollowingCallsign ?? "(null)"} "
                    + $"route=[{string.Join(",", follower.Targets.NavigationRoute.Select(n => n.Name))}]"
            );

            Assert.Equal("N2BP", follower.Approach.FollowingCallsign);
            // The fix should preserve the existing pattern circuit (12 phases from
            // the t=1090 MRT rebuild covering one full TG circuit + the next).
            // Under the bug, VfrFollowPhase rebuilds to a 5-phase chain
            // [PatternEntry, Downwind, Base, Final, Landing] with a [PTN-LEADIN,
            // PTN-ENTRY] route. Either symptom would be a regression.
            Assert.NotNull(follower.Phases);
            Assert.True(
                follower.Phases.Phases.Count >= 8,
                $"Expected the existing pattern circuit (≥8 phases) to be preserved; got {follower.Phases.Phases.Count}"
            );
            Assert.False(
                follower.Phases.CurrentPhase is PatternEntryPhase,
                "FOLLOW from Upwind should not route the follower back through PatternEntry"
            );
            Assert.DoesNotContain(follower.Targets.NavigationRoute, n => n.Name == "PTN-LEADIN" || n.Name == "PTN-ENTRY");
        }
    }

    /// <summary>
    /// Bug 2: in pattern phases, FollowingCallsign currently leaks for hundreds
    /// of seconds after the lead is despawned. Recording: at t=1108 N172SP began
    /// FOLLOW N2BP. N2BP was deleted at t=1257. N172SP's FollowingCallsign was
    /// cleared only at t=1460 — 200 s of stale "following N2BP" prefix.
    ///
    /// Fix: pattern-phase OnTick calls AirborneFollowHelper.CheckLeadLifecycle,
    /// which mirrors VfrFollowPhase's lookup-null branch (clear + transmission)
    /// for any aircraft with FollowingCallsign set.
    /// </summary>
    [Fact]
    public void Bug2_FollowingCleared_AfterLeadDespawn()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);

            // Snapshot at t=1255 — 2 s before N2BP DEL action at t=1257. N172SP
            // is in DownwindPhase (per recording history). Replay through the
            // despawn and on for 30 s to give the lifecycle helper time to fire.
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(1255);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=1255 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);
            int startTime = (int)snapshot.ElapsedSeconds;
            output.WriteLine($"Restored snapshot at t={startTime}");

            engine.ReplayRange(startTime, 1290, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N172SP");
            Assert.NotNull(follower);
            AircraftState? lead = engine.FindAircraft("N2BP");
            output.WriteLine(
                $"t=1290: N172SP phase={follower.Phases?.CurrentPhase?.GetType().Name ?? "(null)"} "
                    + $"following={follower.Approach.FollowingCallsign ?? "(null)"} "
                    + $"leadExists={(lead is not null)}"
            );

            // N2BP was despawned 33 s ago. Lifecycle watchdog should have fired.
            Assert.Null(lead);
            Assert.Null(follower.Approach.FollowingCallsign);
        }
    }

    /// <summary>
    /// Bug 3: in pattern phases, FollowingCallsign currently does not clear when
    /// the lead transitions to on-ground (Landing → RunwayExit → HoldingAfterExit).
    /// Recording: at t=420 N172SP began FOLLOW N569SX. N569SX touched down at
    /// t=460 and exited the runway by t=500, but N172SP closed to within 0.39 nm
    /// of the now-stationary lead without any "traffic landed" cancellation.
    ///
    /// Fix: same `CheckLeadLifecycle` helper picks up the on-ground branch.
    /// </summary>
    [Fact]
    public void Bug3_FollowingCleared_AfterLeadOnGround()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);

            // Snapshot at t=455 — 5 s before N569SX hits LandingPhase at t=460.
            // Replay through Landing → RunwayExit → HoldingAfterExit (lead becomes
            // IsOnGround at t=480 when RunwayExit phase activates).
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(455);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=455 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);
            int startTime = (int)snapshot.ElapsedSeconds;
            output.WriteLine($"Restored snapshot at t={startTime}");

            engine.ReplayRange(startTime, 510, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N172SP");
            Assert.NotNull(follower);
            AircraftState? lead = engine.FindAircraft("N569SX");
            Assert.NotNull(lead);
            output.WriteLine(
                $"t=510: N172SP follow={follower.Approach.FollowingCallsign ?? "(null)"} "
                    + $"leadOnGround={lead.IsOnGround} leadIas={lead.IndicatedAirspeed:F0}"
            );

            // Lead has been on the ground for ~30 s. Lifecycle watchdog should fire.
            Assert.True(lead.IsOnGround, "Test setup: lead expected on ground by t=510");
            Assert.Null(follower.Approach.FollowingCallsign);
        }
    }

    /// <summary>
    /// Bug 5: in pattern phases, FollowingCallsign currently does not auto-cancel
    /// when the gap to the lead grows monotonically beyond the 30 s grace window
    /// (the runaway-distance check exists only in VfrFollowPhase). Recording: at
    /// t=1138 N2BP began FOLLOW N80ZU; N80ZU was on short final, slowed for
    /// landing then stopped. The gap diverged from 0.75 nm at t=1160 to 1.50 nm
    /// by t=1205 (45 s of monotonic growth) with no cancellation.
    ///
    /// Fix: same `CheckLeadLifecycle` helper picks up the runaway-distance branch.
    /// </summary>
    [Fact]
    public void Bug5_FollowingCleared_OnRunawayDistance()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);

            // Snapshot at t=1135 — 3 s before FOLLOW action at t=1138.
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(1135);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=1135 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);
            int startTime = (int)snapshot.ElapsedSeconds;
            output.WriteLine($"Restored snapshot at t={startTime}");

            engine.ReplayRange(startTime, 1200, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N2BP");
            Assert.NotNull(follower);
            output.WriteLine(
                $"t=1200: N2BP phase={follower.Phases?.CurrentPhase?.GetType().Name ?? "(null)"} "
                    + $"following={follower.Approach.FollowingCallsign ?? "(null)"}"
            );

            // Gap began monotonically diverging at t=1165 (lead landing). By t=1200
            // (35 s later) the runaway watchdog should have fired. Either path that
            // ends up with FollowingCallsign cleared is acceptable — the on-ground
            // branch may fire first (lead lands at t=1190).
            Assert.Null(follower.Approach.FollowingCallsign);
        }
    }

    /// <summary>
    /// Bug 4: a follower geographically close to its lead but pattern-flow-AHEAD
    /// (e.g. follower on Downwind, lead still on PatternEntry feeder) should not
    /// be slowed down — the lead has yet to enter the pattern leg the follower
    /// is already flying. Recorded incident: at t=1691 N172SP turned Downwind on
    /// 28R; gap to N428KK (still on PatternEntry from the NW) was only 0.67 nm.
    /// The helper saw "too close, desired ≈ 1.0 nm" and slowed N172SP to 62 KIAS
    /// for the entire downwind, doubling the leg duration (160 s vs ~80 s normal).
    ///
    /// Fix: AirborneFollowHelper.GetAdjustedSpeed[FreeFlight] returns null when
    /// `IsLeadPatternFlowBehind` is true, so the phase keeps its baseline speed.
    /// </summary>
    [Fact]
    public void Bug4_FollowSuppressed_WhenLeadPatternFlowBehind()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);

            // Snapshot at t=1690 — 1 s before FOLLOW action at t=1691. N172SP is
            // on Downwind for 28R; N428KK is on PatternEntry feeder for 28R.
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(1690);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=1690 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);
            int startTime = (int)snapshot.ElapsedSeconds;
            output.WriteLine($"Restored snapshot at t={startTime}");

            // Replay only while N428KK is still on the PatternEntry feeder. At ~t=1710 it
            // joins the downwind 0.69 nm AHEAD of N172SP, so from then on it is ahead in
            // sequence by position on the shared leg and the same-leg spacing takes over
            // (too close at minimum speed: the follower extends the downwind) — no longer the
            // pattern-flow-behind case this test covers. Under the bug the target speed is pulled toward
            // Vref (62 KIAS) as soon as the follow is set; with the fix it stays at the
            // Downwind baseline (~77.5 KIAS for piston).
            engine.ReplayRange(startTime, 1705, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N172SP");
            Assert.NotNull(follower);
            output.WriteLine(
                $"t=1705: N172SP phase={follower.Phases?.CurrentPhase?.GetType().Name ?? "(null)"} "
                    + $"following={follower.Approach.FollowingCallsign ?? "(null)"} "
                    + $"ias={follower.IndicatedAirspeed:F1} "
                    + $"tgtSpd={follower.Targets.TargetSpeed?.ToString("F1", CultureInfo.InvariantCulture) ?? "(null)"}"
            );

            Assert.Equal("N428KK", follower.Approach.FollowingCallsign);
            Assert.IsType<DownwindPhase>(follower.Phases?.CurrentPhase);
            // Downwind baseline for piston is 77.5 KIAS. The bug pulled IAS down
            // toward Vref (62 KIAS).
            Assert.True(
                follower.Targets.TargetSpeed is null or >= 70.0,
                $"Expected target speed near Downwind baseline (≥70 kt) while lead is pattern-flow-behind; got {follower.Targets.TargetSpeed?.ToString("F1", CultureInfo.InvariantCulture) ?? "null"}"
            );
        }
    }

    /// <summary>
    /// The Bug 4 recording past t=1710, when N428KK joins the downwind 0.69 nm AHEAD of N172SP: on the shared leg it is ahead
    /// by position and too close at N172SP's minimum speed. N172SP keeps the follow at its speed floor and extends the
    /// downwind for spacing instead of cancelling it, lets N428KK turn base first, and turns base itself with the pattern
    /// spacing projected at its rollout, within the base-spacing keep margin (<see cref="BaseFollowSpacing.KeepMarginNm"/>). It
    /// lands second, at least the pattern spacing less that margin from the threshold as N428KK crosses it.
    /// </summary>
    [Fact]
    public void Bug4_FollowKept_LeadJoinsDownwindAheadTooClose_ExtendsAndTurnsBaseBehind()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            SimulationEngine? engine = BuildEngine();
            if (engine is null)
            {
                return;
            }

            engine.Replay(recording, 0);
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(1690);
            if (snapshot is null)
            {
                output.WriteLine("No snapshot near t=1690 — skipping");
                return;
            }
            engine.RestoreFromSnapshot(snapshot.State);

            // A Warning tap scoped to this test's flow: the minimum-speed cancel logs "cancelled follow" at Warning.
            using var tap = new CapturingSimLogProvider(LogLevel.Warning, 1_000);
            using ILoggerFactory factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(tap));
            SimLog.InitializeForTest(factory);

            engine.ReplayRange((int)snapshot.ElapsedSeconds, 1750, recording.Actions);

            AircraftState? follower = engine.FindAircraft("N172SP");
            Assert.NotNull(follower);
            Assert.Equal("N428KK", follower.Approach.FollowingCallsign);
            Assert.DoesNotContain(tap.Drain(), r => r.Message.Contains("cancelled follow", StringComparison.Ordinal));

            int? leadBaseAt = null;
            int? followerBaseAt = null;
            int? leadLandedAt = null;
            int? followerLandedAt = null;
            int? leadThresholdAt = null;
            double gapAtFollowerBaseNm = double.NaN;
            double gapAtThresholdNm = double.NaN;
            double requiredNm = double.NaN;
            for (int t = 1750; (t < 2400) && (followerLandedAt is null); t++)
            {
                engine.ReplayRange(t, t + 1, recording.Actions);
                AircraftState? lead = engine.FindAircraft("N428KK");
                follower = engine.FindAircraft("N172SP");
                Assert.NotNull(lead);
                Assert.NotNull(follower);
                RunwayInfo? runway = follower.Phases?.AssignedRunway;
                Assert.NotNull(runway);
                requiredNm = AirborneFollowHelper.PatternSpacingNm(lead);
                if ((leadBaseAt is null) && (lead.Phases?.CurrentPhase is BasePhase or FinalApproachPhase or LandingPhase))
                {
                    leadBaseAt = t + 1;
                }
                if ((leadLandedAt is null) && lead.IsOnGround)
                {
                    leadLandedAt = t + 1;
                }
                if ((followerBaseAt is null) && (follower.Phases?.CurrentPhase is BasePhase))
                {
                    followerBaseAt = t + 1;
                    gapAtFollowerBaseNm = BaseFollowSpacing.ProjectedBaseGapNm(ContextFor(follower, runway, engine), lead, runway);
                }
                if ((leadThresholdAt is null) && (leadBaseAt is not null) && IsPastThreshold(lead, runway))
                {
                    // The in-trail landing spacing: how far N172SP is from the threshold as N428KK crosses it.
                    leadThresholdAt = t + 1;
                    gapAtThresholdNm = GeoMath.DistanceNm(follower.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
                }
                if ((followerBaseAt is not null) && follower.IsOnGround)
                {
                    followerLandedAt = t + 1;
                }
            }

            output.WriteLine(
                $"N428KK base t={leadBaseAt}, threshold t={leadThresholdAt}, landed t={leadLandedAt}; N172SP base t={followerBaseAt} "
                    + $"(projected gap {gapAtFollowerBaseNm:F2}), {gapAtThresholdNm:F2} nm out at N428KK's threshold crossing, "
                    + $"landed t={followerLandedAt}; required {requiredNm:F2}"
            );
            Assert.NotNull(leadBaseAt);
            Assert.NotNull(followerBaseAt);
            Assert.True(leadBaseAt < followerBaseAt, $"N172SP turned base at t={followerBaseAt}, before N428KK (t={leadBaseAt})");
            Assert.True(
                gapAtFollowerBaseNm >= requiredNm - BaseFollowSpacing.KeepMarginNm,
                $"N172SP turned base with a projected gap of {gapAtFollowerBaseNm:F2} nm; required {requiredNm:F2} nm less the keep margin"
            );
            Assert.NotNull(leadThresholdAt);
            Assert.NotNull(leadLandedAt);
            Assert.NotNull(followerLandedAt);
            Assert.True(leadLandedAt < followerLandedAt, $"N172SP landed at t={followerLandedAt}, before N428KK (t={leadLandedAt})");
            Assert.True(
                gapAtThresholdNm >= requiredNm - BaseFollowSpacing.KeepMarginNm,
                $"N172SP was {gapAtThresholdNm:F2} nm from the threshold as N428KK crossed it; required {requiredNm:F2} nm less the keep margin"
            );
        }
    }

    /// <summary>True once <paramref name="aircraft"/> is at or past <paramref name="runway"/>'s landing threshold, along its heading.</summary>
    private static bool IsPastThreshold(AircraftState aircraft, RunwayInfo runway) =>
        GeoMath.AlongTrackDistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading) >= 0.0;

    private static PhaseContext ContextFor(AircraftState aircraft, RunwayInfo runway, SimulationEngine engine) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            AircraftLookup = engine.FindAircraft,
            Logger = NullLogger.Instance,
        };
}

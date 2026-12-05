using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests;

/// <summary>
/// The brakes-held static takeoff of the afterburning fighters (YAAT-34 part c): an F15, F16, F18 or F22 holds on
/// the centreline for an 8 s run-up, releases at 6 kt/s and spools to its steady rate over 2 s. The takeoff-roll start the
/// departure intervals are timed from is the brake release, the run-up is a stopped aircraft on the runway, and a
/// static-start type never makes a rolling takeoff. Every other type keeps its category ramp.
/// </summary>
[Collection("NavDbMutator")]
public sealed class StaticTakeoffTests
{
    /// <summary>The shipping sim runs four physics sub-ticks per second; a ground roll must be ticked at that rate.</summary>
    private const double SubTick = 0.25;

    private const double RunwayHeading = 280;

    private const double RunUpSeconds = 8.0;

    /// <summary>The diagonal OAK 28R line-up recording <see cref="LineUpPhaseRestoreTests"/> replays, and its clearance second.</summary>
    private const string RecordingPath = "TestData/diagonal-lineup-28r-recording.zip";

    private const string Callsign = "N436MS";
    private const int CtoSecond = 47;
    private const int BudgetSeconds = 120;

    /// <summary>The static-start designators: F15, F16, F18, F22.</summary>
    public static TheoryData<string> Fighters => ["F15", "F16", "F18", "F22"];

    private readonly ITestOutputHelper _output;

    public StaticTakeoffTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    // -------------------------------------------------------------------------
    // a. The ramp from brake release
    // -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Fighters))]
    public void Fighter_ramp_releases_at_six_knots_per_second_and_spools_in_two_seconds(string type)
    {
        AircraftCategory category = AircraftCategorization.Categorize(type);
        var profile = GroundRollProfile.For(type, category);

        Assert.Equal(6.0, profile.IdleRateKtPerSec, 1e-9);
        Assert.Equal(2.0, profile.SpoolSeconds, 1e-9);
        Assert.Equal(AircraftPerformance.GroundAccelRate(type, category), profile.SteadyRateKtPerSec, 1e-9);
    }

    [Fact]
    public void Airliner_ramp_is_unchanged()
    {
        // The B738 ramp at the base: category idle 1.0 kt/s, its 5.0 kt/s steady rate, a 5 s spool.
        var profile = GroundRollProfile.For("B738", AircraftCategory.Jet);

        Assert.Equal(1.0, profile.IdleRateKtPerSec, 1e-9);
        Assert.Equal(5.0, profile.SteadyRateKtPerSec, 1e-9);
        Assert.Equal(5.0, profile.SpoolSeconds, 1e-9);
    }

    // -------------------------------------------------------------------------
    // b. The run-up, the brake-release stamp and the roll to Vr
    // -------------------------------------------------------------------------

    [Fact]
    public void F16_cleared_for_takeoff_holds_for_the_run_up_then_rolls_to_vr()
    {
        const double start = 100;
        RollTrace trace = FlyFromStandstill("F16", start);
        double releaseSeconds = trace.LastStandstillSeconds - start;
        double releaseToVr = trace.LiftoffSeconds - trace.LastStandstillSeconds;
        _output.WriteLine(
            $"F16: standstill until +{releaseSeconds:F2}s, roll start stamp {trace.RollStartStamp:F2}, liftoff +{trace.LiftoffSeconds - start:F2}s, "
                + $"release to Vr {trace.Vr:F0} kt in {releaseToVr:F2}s (ramp {trace.Profile.TimeAtSpeed(trace.Vr):F2}s)"
        );

        Assert.InRange(releaseSeconds, RunUpSeconds - SubTick, RunUpSeconds + SubTick);
        Assert.Null(trace.StampDuringRunUp);
        Assert.NotNull(trace.RollStartStamp);
        Assert.Equal(trace.LastStandstillSeconds, trace.RollStartStamp.Value, SubTick);
        Assert.InRange(releaseToVr, 16.9 - 1.5, 16.9 + 1.5);
    }

    // -------------------------------------------------------------------------
    // c. A rolling clearance: stop on the centreline, then the static start
    // -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Fighters))]
    public void Fighter_is_never_eligible_for_a_rolling_takeoff(string type) => Assert.False(LineUpPhase.IsAircraftEligibleForRollingTakeoff(type));

    [Fact]
    public void Airliner_stays_eligible_for_a_rolling_takeoff() => Assert.True(LineUpPhase.IsAircraftEligibleForRollingTakeoff("B738"));

    [Fact]
    public void F16_under_a_rolling_clearance_stops_on_the_centreline_then_makes_the_static_start()
    {
        SimulationEngine? engine = ClearedAsF16();
        if (engine is null)
        {
            _output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        bool rolling = false;
        int? takeoffSecond = null;
        for (int second = 1; (second <= BudgetSeconds) && (takeoffSecond is null); second++)
        {
            engine.TickOneSecond();
            Phase? phase = engine.FindAircraft(Callsign)?.Phases?.CurrentPhase;
            rolling |= phase is LineUpPhase { RollingMode: true };
            takeoffSecond = phase is TakeoffPhase ? second : null;
        }

        Assert.False(rolling, "the F16 lined up in rolling mode");
        Assert.NotNull(takeoffSecond);

        // OnStart ran somewhere inside the takeoff's first second, so the next seven whole seconds are all run-up.
        AircraftState ac = engine.FindAircraft(Callsign)!;
        for (int second = 1; second < RunUpSeconds; second++)
        {
            Assert.Equal(0.0, ac.IndicatedAirspeed, 1e-9);
            Assert.Null(ac.Ground.TakeoffRollStartedAtSeconds);
            engine.TickOneSecond();
        }

        int airborneAfter = TickUntilAirborne(engine);
        _output.WriteLine(
            $"takeoff phase at +{takeoffSecond}s, roll start stamp {ac.Ground.TakeoffRollStartedAtSeconds:F2}, airborne {airborneAfter}s later"
        );
        Assert.True(airborneAfter > 0, "the F16 never lifted off");
        Assert.NotNull(ac.Ground.TakeoffRollStartedAtSeconds);
    }

    // -------------------------------------------------------------------------
    // d. A snapshot mid-run-up resumes the rest of the run-up
    // -------------------------------------------------------------------------

    [Fact]
    public void F16_restored_mid_run_up_releases_after_the_rest_of_it_like_the_unrestored_twin()
    {
        SimulationEngine? twin = ClearedAsF16();
        if (twin is null)
        {
            _output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        for (int second = 1; (second <= BudgetSeconds) && (twin.FindAircraft(Callsign)?.Phases?.CurrentPhase is not TakeoffPhase); second++)
        {
            twin.TickOneSecond();
        }

        Assert.IsType<TakeoffPhase>(twin.FindAircraft(Callsign)?.Phases?.CurrentPhase);
        for (int second = 0; second < 4; second++)
        {
            twin.TickOneSecond();
        }

        double snapshotSeconds = twin.Scenario!.ElapsedSeconds;
        StateSnapshotDto snapshot = twin.CaptureSnapshot();
        SimulationEngine restored = BuildEngine();
        restored.Replay(RecordingLoader.Load(RecordingPath)!, 1);
        restored.RestoreFromSnapshot(snapshot);

        AircraftState twinAc = twin.FindAircraft(Callsign)!;
        AircraftState restoredAc = restored.FindAircraft(Callsign)!;
        Assert.Null(twinAc.Ground.TakeoffRollStartedAtSeconds);
        Assert.Null(restoredAc.Ground.TakeoffRollStartedAtSeconds);

        for (int second = 1; (second <= BudgetSeconds) && twinAc.IsOnGround; second++)
        {
            twin.TickOneSecond();
            restored.TickOneSecond();
            if (twinAc.Ground.TakeoffRollStartedAtSeconds is null)
            {
                continue;
            }

            double distanceFt = GeoMath.DistanceNm(twinAc.Position, restoredAc.Position) * GeoMath.FeetPerNm;
            _output.WriteLine(
                $"+{second}s: twin {twinAc.IndicatedAirspeed:F2}kt, restored {restoredAc.IndicatedAirspeed:F2}kt, {distanceFt:F1}ft apart"
            );
            Assert.Equal(twinAc.IndicatedAirspeed, restoredAc.IndicatedAirspeed, 0.5);
            Assert.Equal(twinAc.IsOnGround, restoredAc.IsOnGround);
            Assert.True(distanceFt <= 50.0, $"restored {distanceFt:F1}ft from the twin");
        }

        Assert.False(twinAc.IsOnGround, "the twin never lifted off");
        Assert.NotNull(twinAc.Ground.TakeoffRollStartedAtSeconds);
        Assert.NotNull(restoredAc.Ground.TakeoffRollStartedAtSeconds);
        double twinRelease = twinAc.Ground.TakeoffRollStartedAtSeconds.Value;
        _output.WriteLine(
            $"snapshot at {snapshotSeconds:F2}s; release twin {twinRelease:F2}s, restored {restoredAc.Ground.TakeoffRollStartedAtSeconds:F2}s"
        );
        Assert.Equal(twinRelease, restoredAc.Ground.TakeoffRollStartedAtSeconds.Value, 1e-6);
        Assert.InRange(twinRelease - snapshotSeconds, 3.0 - 1.0, 4.0 + 1.0);
    }

    // -------------------------------------------------------------------------
    // e. Intervals are timed from brake release
    // -------------------------------------------------------------------------

    /// <summary>
    /// The roll start every same-runway interval reader times from (<see cref="AircraftGroundOps.TakeoffRollStartedAtSeconds"/>,
    /// read by the simulated tower's wake interval): a B738 lead starts its roll with the takeoff, an F16 lead at brake
    /// release, so a follower's interval behind the F16 runs from 8 s after its clearance was acted on.
    /// </summary>
    [Theory]
    [InlineData("B738", 0.0)]
    [InlineData("F16", RunUpSeconds)]
    public void Roll_start_stamp_is_brake_release(string leadType, double expectedDelay)
    {
        const double start = 500;
        RollTrace trace = FlyFromStandstill(leadType, start);
        _output.WriteLine($"{leadType}: takeoff at {start:F2}s, roll start stamp {trace.RollStartStamp:F2}s");

        Assert.NotNull(trace.RollStartStamp);
        Assert.Equal(start + expectedDelay, trace.RollStartStamp.Value, SubTick);
        Assert.Equal(expectedDelay > 0 ? null : start, trace.StampDuringRunUp);
    }

    // -------------------------------------------------------------------------
    // f. The predictors start the ramp after the run-up
    // -------------------------------------------------------------------------

    /// <summary>
    /// An F16 with its whole 8 s run-up still to hold is a stopped aircraft whose ramp starts 8 s from now: 20 s ahead it
    /// is 12 s into its roll (116 kt, short of Vr 165), 26 s ahead 18 s into it (176 kt, flying).
    /// </summary>
    [Fact]
    public void F16_mid_run_up_is_projected_flying_only_after_the_run_up()
    {
        RunwayInfo runway = SfoRunway();
        AircraftState leader = InRunUp(runway, "VIPER1", 0.2, RunUpSeconds);

        Assert.False(SameRunwaySeparation.WillBeFlying(leader, 20));
        Assert.True(SameRunwaySeparation.WillBeFlying(leader, 26));
    }

    /// <summary>
    /// The ground run a trailer's §3-9-6.a check projects for an F16 leader in its run-up starts after the run-up: over the
    /// reaction window it covers the ramp's distance from brake release to (window − run-up), not the whole window's.
    /// </summary>
    [Fact]
    public void Preceding_departure_block_projects_the_run_up_into_the_leaders_ground_run()
    {
        RunwayInfo runway = SfoRunway();
        const double aheadNm = 0.2;
        double dFt = aheadNm * GeoMath.FeetPerNm;
        AircraftState leader = InRunUp(runway, "VIPER1", aheadNm, RunUpSeconds);
        var trailer = new AircraftState
        {
            Callsign = "SWA1",
            AircraftType = "B738",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            IndicatedAirspeed = 0,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };

        PrecedingDepartureBlock.Blocks(trailer, leader, runway, dFt, out double projectedFt);

        var profile = GroundRollProfile.For("F16", AircraftCategorization.Categorize("F16"));
        double ktSecondsToFt = GeoMath.FeetPerNm / 3600.0;
        double withRunUpFt = profile.DistanceKtSecondsAt(RejectedTakeoff.ReactionSeconds - RunUpSeconds) * ktSecondsToFt;
        double withoutRunUpFt = profile.DistanceKtSecondsAt(RejectedTakeoff.ReactionSeconds) * ktSecondsToFt;
        _output.WriteLine(
            $"leader run over {RejectedTakeoff.ReactionSeconds:F1}s: {projectedFt - dFt:F1}ft (run-up {withRunUpFt:F1}, none {withoutRunUpFt:F1})"
        );

        Assert.Equal(withRunUpFt, projectedFt - dFt, 1.0);
        Assert.True(withRunUpFt < withoutRunUpFt, "fixture check: the reaction window must reach past the run-up's effect");
    }

    // -------------------------------------------------------------------------
    // Harness
    // -------------------------------------------------------------------------

    private static RunwayInfo SfoRunway() => TestRunwayFactory.Make(designator: "28L", airportId: "KSFO", heading: RunwayHeading, elevationFt: 0);

    /// <summary>
    /// An F16 stopped on <paramref name="runway"/>'s centreline <paramref name="aheadNm"/> past the threshold, in a takeoff
    /// phase with <paramref name="runUpSeconds"/> of run-up still to hold.
    /// </summary>
    private static AircraftState InRunUp(RunwayInfo runway, string callsign, double aheadNm, double runUpSeconds)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "F16",
            Position = GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, aheadNm),
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            IndicatedAirspeed = 0,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        aircraft.Phases.Add(
            TakeoffPhase.FromSnapshot(
                new TakeoffPhaseDto
                {
                    Status = (int)PhaseStatus.Active,
                    ElapsedSeconds = 0,
                    Airborne = false,
                    FieldElevation = 0,
                    RunwayHeadingDeg = RunwayHeading,
                    ThresholdLat = runway.ThresholdLatitude,
                    ThresholdLon = runway.ThresholdLongitude,
                    RollElapsedSeconds = 0,
                    RunUpRemainingSeconds = runUpSeconds,
                }
            )
        );
        return aircraft;
    }

    /// <summary>
    /// One roll from a standstill: the last time the aircraft was still stopped, the roll-start stamp halfway through an
    /// 8 s run-up and at the end, liftoff, and the type's Vr and ramp.
    /// </summary>
    private sealed record RollTrace(
        double LastStandstillSeconds,
        double? StampDuringRunUp,
        double? RollStartStamp,
        double LiftoffSeconds,
        double Vr,
        GroundRollProfile Profile
    );

    /// <summary>
    /// A <see cref="TakeoffPhase"/> flown by hand from a standing start on KSFO 28L at sea level, calm wind, sub-tick by
    /// sub-tick (the <see cref="StandstillAccelerationProfileTests"/> roll), each sub-tick handed the scenario time it starts at.
    /// </summary>
    private static RollTrace FlyFromStandstill(string type, double startSeconds)
    {
        AircraftCategory category = AircraftCategorization.Categorize(type);
        double vr = AircraftPerformance.RotationSpeed(type, category);
        RunwayInfo runway = TestRunwayFactory.Make(designator: "28L", airportId: "KSFO", heading: RunwayHeading, elevationFt: 0);
        var aircraft = new AircraftState
        {
            Callsign = "VIPER1",
            AircraftType = type,
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = new TrueHeading(RunwayHeading),
            TrueTrack = new TrueHeading(RunwayHeading),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };

        var phase = new TakeoffPhase();
        phase.OnStart(Context(aircraft, runway, category, startSeconds));
        FlightPhysics.Update(aircraft, SubTick, null, null, simTimeSeconds: startSeconds);

        double lastStandstill = startSeconds;
        double? stampDuringRunUp = null;
        double liftoff = -1;
        const int maxSubTicks = (int)(120 / SubTick);
        for (int k = 1; k <= maxSubTicks; k++)
        {
            double t = startSeconds + (k * SubTick);
            phase.OnTick(Context(aircraft, runway, category, t - SubTick));
            if (!aircraft.IsOnGround)
            {
                liftoff = t;
                break;
            }

            FlightPhysics.Update(aircraft, SubTick, null, null, simTimeSeconds: t);
            if (aircraft.IndicatedAirspeed <= 0)
            {
                lastStandstill = t;
            }

            if (Math.Abs(t - (startSeconds + (RunUpSeconds / 2))) < 1e-9)
            {
                stampDuringRunUp = aircraft.Ground.TakeoffRollStartedAtSeconds;
            }
        }

        var profile = GroundRollProfile.For(type, category);
        return new RollTrace(lastStandstill, stampDuringRunUp, aircraft.Ground.TakeoffRollStartedAtSeconds, liftoff, vr, profile);
    }

    private static PhaseContext Context(AircraftState aircraft, RunwayInfo runway, AircraftCategory category, double scenarioSeconds) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = category,
            DeltaSeconds = SubTick,
            Runway = runway,
            FieldElevation = 0,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = scenarioSeconds,
        };

    private static SimulationEngine BuildEngine() => new(new TestAirportGroundData(), PushPlanStore.CreateShipped());

    /// <summary>
    /// The diagonal OAK 28R recording replayed to one second short of its recorded clearance, its aircraft made an F16, and
    /// a bare CTO issued at the hold short: the clearance a rolling takeoff would fly. Null when the fixture is unavailable.
    /// </summary>
    private static SimulationEngine? ClearedAsF16()
    {
        SessionRecording? recording = RecordingLoader.Load(RecordingPath);
        if ((recording is null) || (TestVnasData.NavigationDb is null))
        {
            return null;
        }

        SimulationEngine engine = BuildEngine();
        engine.Replay(recording, CtoSecond - 1);
        AircraftState ac = engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"fixture check: no {Callsign}");
        ac.AircraftType = "F16";
        CommandResult cto = engine.SendCommand(Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        return engine;
    }

    /// <summary>Whole seconds ticked until the aircraft is airborne, or 0 when it is still rolling after the budget.</summary>
    private static int TickUntilAirborne(SimulationEngine engine)
    {
        for (int second = 1; second <= BudgetSeconds; second++)
        {
            engine.TickOneSecond();
            if (engine.FindAircraft(Callsign) is { IsOnGround: false })
            {
                return second;
            }
        }

        return 0;
    }
}

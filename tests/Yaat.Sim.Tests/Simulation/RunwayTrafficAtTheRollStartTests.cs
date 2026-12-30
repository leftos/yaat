using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// What a pilot does, and what the controller is told, on the tick a takeoff roll begins on SFO 28R with another aircraft ahead, on the real
/// ground layout; and what a snapshot keeps of that tick.
/// </summary>
public class RunwayTrafficAtTheRollStartTests
{
    private const string OtherCallsign = "SWA300";
    private const double NowSeconds = 1000;

    public RunwayTrafficAtTheRollStartTests() => TestVnasData.EnsureInitialized();

    private static RunwayInfo Runway => NavigationDatabase.Instance.GetRunway("SFO", "28R")!;

    private static RunwayInfo Parallel => NavigationDatabase.Instance.GetRunway("SFO", "28L")!;

    private static AirportGroundLayout Layout => new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("no SFO layout");

    // --- What the pilot does ---

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void DepartureAheadAlreadyFlying_HeGoes_AndTheControllerIsWarned(double kts)
    {
        AircraftState pilot = BeginRoll(kts, Airborne(2000, Runway), rejects: true);

        Assert.IsType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.Contains($"with {OtherCallsign} not far enough ahead: same runway separation is not met (7110.65 3-9-6)", RollWarning(pilot));
    }

    [Fact]
    public void DepartureFlyingTowardHim_IsRefused()
    {
        RunwayInfo otherEnd = RunwayClearance.OtherEndOf(Runway);
        AircraftState pilot = BeginRoll(0, Airborne(Runway.PavementLengthFt - 5000, otherEnd), rejects: true);

        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A headwind and his taxi speed put the indicated airspeed past the low-speed limit, and he could fly over the other one: before the roll
    /// he declines all the same.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void OverflyableTrafficBeforeTheRoll_IsDeclinedInAStrongHeadwind(double kts)
    {
        AircraftState pilot = Pilot("C172", kts);
        double headingRad = Runway.TrueHeading.Degrees * (Math.PI / 180.0);
        pilot.WindComponents = (-25 * Math.Cos(headingRad), -25 * Math.Sin(headingRad));
        Assert.True(
            RejectedTakeoff.CanOverfly(pilot, AircraftCategorization.Categorize("C172"), 2400 - RejectedTakeoff.StopMarginFt),
            "fixture: the other one must be one he could overfly"
        );
        PhaseContext ctx = Context(pilot, [Put(new LinedUpAndWaitingPhase(), (2400, 0, 0))], rejects: true);

        pilot.Phases!.Start(ctx);
        PhaseRunner.Tick(pilot, ctx);

        Assert.IsNotType<TakeoffPhase>(pilot.Phases.CurrentPhase);
        Assert.NotEqual(false, (pilot.Phases.CurrentPhase as RejectedTakeoffPhase)?.DeclinedBeforeTheRoll);
    }

    /// <summary>However fast he taxis out of the line-up, he judges a leader still on the ground as from a standstill.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public void LeaderRollingTooClose_IsRefusedAtAnyTaxiSpeed(double kts)
    {
        AircraftState pilot = BeginRoll(kts, Put(new TakeoffPhase(), (3000, 0, 60)), rejects: true);

        Assert.IsNotType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.Null(RollWarning(pilot));
    }

    [Fact]
    public void LanderTurningOffInTime_IsAccepted_AndTheControllerIsWarned()
    {
        AircraftState pilot = BeginRoll(0, TurningOff(stopsWithItsTailInside: false), rejects: true);

        Assert.IsType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.Contains($"{OtherCallsign} still on it", RollWarning(pilot));
    }

    [Fact]
    public void LanderTurningOffToAStopWithItsTailInside_IsRefused()
    {
        AircraftState pilot = BeginRoll(0, TurningOff(stopsWithItsTailInside: true), rejects: true);

        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
    }

    /// <summary>It brakes at once, so a stop that only the reaction window would have spoilt is no finding.</summary>
    [Theory]
    [InlineData(540, false)]
    [InlineData(505, true)]
    public void DeclinedOnARollingLineUp_IsHisOwnRefusal_ScoredForAStopTooLong(double aheadFt, bool isTooClose)
    {
        AircraftState pilot = BeginRoll(13, Put(new LinedUpAndWaitingPhase(), (aheadFt, 0, 0)), rejects: true);

        RejectedTakeoffPhase braking = Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.True(braking.AutoTriggered);
        Assert.Equal(isTooClose ? OtherCallsign : null, braking.CannotStopShortOf);
    }

    [Fact]
    public void Declined_BrakesOnItsFirstTick_AlsoAfterARestore_AndTheSnapshotTellsItFromAReject()
    {
        AircraftState pilot = BeginRoll(13, Put(new LinedUpAndWaitingPhase(), (3000, 0, 0)), rejects: true);
        RejectedTakeoffPhase declined = Assert.IsType<RejectedTakeoffPhase>(pilot.Phases?.CurrentPhase);
        string json = Json(declined.ToSnapshot());
        Assert.Contains("\"DeclinedBeforeTheRoll\":true", json);
        Assert.Equal(json, Json(RejectedTakeoffPhase.FromSnapshot((RejectedTakeoffPhaseDto)declined.ToSnapshot()).ToSnapshot()));
        Assert.DoesNotContain("DeclinedBeforeTheRoll", Json(new RejectedTakeoffPhase(5).ToSnapshot()));

        declined.OnTick(Context(pilot, [], rejects: true));
        Assert.True(pilot.IndicatedAirspeed < 13, $"at {pilot.IndicatedAirspeed:F1} kt");
    }

    // --- What the controller is told ---

    [Fact]
    public void ExiterOfTheParallelCrossingInTime_IsNoLanderHere()
    {
        AircraftState other = Put(ExitPhaseFixture.ExitOffTheCentreline(Parallel), (5000, 0, 15));
        other.Phases!.AssignedRunway = Parallel;
        TurnRight(other, 90, 60);

        AircraftState pilot = BeginRoll(0, other, rejects: true);

        Assert.IsType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        Assert.Null(RollWarning(pilot));
    }

    [Fact]
    public void ExiterOffThePavementWithItsTailPastTheHoldLine_StillCounts()
    {
        ExitPose pose = Assert.IsType<ExitPose>(HighSpeedExitFixture.TailOverThePavementOnAHighSpeedExit("KSFO", "28R", "B77W"));
        AircraftState exiting = pose.Stopped();
        exiting.IndicatedAirspeed = 15;
        Assert.Null(RunwayOccupancy.Classify(exiting, Runway, Layout));

        AircraftState pilot = BeginRoll(0, exiting, rejects: false);

        Assert.Contains($"{exiting.Callsign} still on it", RollWarning(pilot));
    }

    [Theory]
    [InlineData(3000, 0, true)]
    [InlineData(7000, 0, false)]
    [InlineData(3000, 45, false)]
    [InlineData(12500, 0, false)]
    public void DepartureInItsClimb_CountsUntilItIsFarEnoughOrTurnedOrPastTheEnd(double aheadFt, double turnedDeg, bool counts)
    {
        AircraftState leader = Put(new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 }, (aheadFt, 600, 160));
        leader.VerticalSpeed = 2000;
        leader.TrueTrack = new TrueHeading(Runway.TrueHeading.Degrees + turnedDeg);
        leader.LastRunwayUse = new LastRunwayUse(Runway.AirportId, Runway.Designator, NowSeconds - 50, NowSeconds - 15, 0);

        string? warning = RollWarning(BeginRoll(0, leader, rejects: true));

        Assert.Equal(counts, warning?.Contains($"{OtherCallsign} not far enough ahead", StringComparison.Ordinal) ?? false);
        Assert.Equal(counts, warning is not null);
    }

    [Theory]
    [InlineData("lined up", "still on it: same runway separation is not met (7110.65 3-9-6)")]
    [InlineData("landed", "still on it: same runway separation is not met (7110.65 3-9-6)")]
    [InlineData("landing", "landing on it: same runway separation is not met (7110.65 3-9-6)")]
    [InlineData("standing across", "on the runway (7110.65 3-1-3)")]
    [InlineData("holding in position", "on the runway (7110.65 3-1-3)")]
    [InlineData("stopped crossing", "on the runway (7110.65 3-1-3)")]
    public void TheWarningSaysWhatTheOtherOneIs(string state, string words)
    {
        AircraftState other = state switch
        {
            "lined up" => Put(new LinedUpAndWaitingPhase(), (5000, 0, 0)),
            "landed" => Put(new LandingPhase(), (5000, 0, 60)),
            "landing" => Put(new LandingPhase(), (5000, 20, 135)),
            "standing across" => Put(new TaxiingPhase(), (5000, 0, 0)),
            "stopped crossing" => Put(HoldingInPositionPhase.AfterFollowBreakOff(null, Runway.Designator), (5000, 0, 0)),
            _ => Put(new HoldingInPositionPhase(), (5000, 0, 0)),
        };
        if (state == "standing across")
        {
            TurnRight(other, 90, 0);
        }

        AircraftState pilot = BeginRoll(0, other, rejects: false);

        Assert.Equal($"SWA200 begins its takeoff roll on runway 28R with {OtherCallsign} {words}", RollWarning(pilot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveAircraftAssumedInItsRoll_IsNotJudgedAsBeginningIt(bool restoredBeforeItsFirstTick)
    {
        LatLon at = GateTraffic.PointAlong(Runway, 1000);
        var sample = new LiveTrafficSample(0, at.Lat, at.Lon, Runway.ElevationFt, 80, Runway.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex, 4521);
        var plan = new AircraftFlightPlan
        {
            HasFlightPlan = true,
            Departure = "KSFO",
            Destination = "KLAX",
        };
        AircraftState pilot = LiveTrafficKinematics.CreateShadow("UAL123", "B738", sample, plan);
        DispatchContext dispatch = TestDispatch.Context(new Random(1), groundLayout: Layout, findAircraft: _ => pilot, listAircraft: () => [pilot]);
        Assert.True(CommandDispatcher.Dispatch(new AssumeCommand(), pilot, dispatch).Success);
        TakeoffPhase rolling = Assert.IsType<TakeoffPhase>(pilot.Phases?.CurrentPhase);
        if (restoredBeforeItsFirstTick)
        {
            pilot.Phases = new PhaseList { AssignedRunway = Runway, DepartureRunway = Runway };
            pilot.Phases.Add(TakeoffPhase.FromSnapshot((TakeoffPhaseDto)rolling.ToSnapshot()));
        }

        PhaseContext ctx = Context(pilot, [Put(new LinedUpAndWaitingPhase(), (9000, 0, 0))], rejects: true);
        pilot.Phases!.Start(ctx);
        PhaseRunner.Tick(pilot, ctx);

        Assert.IsType<TakeoffPhase>(pilot.Phases.CurrentPhase);
        Assert.Null(RollWarning(pilot));
    }

    // --- What a snapshot keeps ---

    [Fact]
    public void RestoredBeforeItsFirstTick_TheRollIsStillJudgedAsItBegins()
    {
        AircraftState pilot = Pilot("B738", 0);
        PhaseContext ctx = Context(pilot, [Put(new LinedUpAndWaitingPhase(), (8000, 0, 0))], rejects: true);
        pilot.Phases!.Start(ctx);
        var dto = (TakeoffPhaseDto)pilot.Phases.CurrentPhase!.ToSnapshot();
        Assert.True(dto.RollYetToBegin);

        Restore(pilot, dto);
        PhaseRunner.Tick(pilot, ctx);
        PhaseRunner.Tick(pilot, ctx);

        Assert.NotNull(RollWarning(pilot));
        Assert.Null(((TakeoffPhaseDto)pilot.Phases.CurrentPhase!.ToSnapshot()).RollYetToBegin);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoredInAStaticRunUp_TheRollIsJudgedOnceWhenItBegins(bool hasTheField)
    {
        AircraftState pilot = Pilot("F16", 0);
        PhaseContext ctx = Context(pilot, [Put(new LinedUpAndWaitingPhase(), (8000, 0, 0))], rejects: true);
        pilot.Phases!.Start(ctx);
        PhaseRunner.Tick(pilot, ctx);
        var dto = (TakeoffPhaseDto)pilot.Phases.CurrentPhase!.ToSnapshot();
        Assert.True(dto.RunUpRemainingSeconds > 0, "no run-up");
        Assert.True(dto.RollYetToBegin);
        Assert.Null(RollWarning(pilot));

        Restore(pilot, hasTheField ? dto : WithoutTheField(dto));
        for (int i = 0; i < 20; i++)
        {
            PhaseRunner.Tick(pilot, ctx);
        }

        Assert.NotNull(RollWarning(pilot));
    }

    private static TakeoffPhaseDto WithoutTheField(TakeoffPhaseDto dto) =>
        new()
        {
            Status = dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
            Airborne = dto.Airborne,
            FieldElevation = dto.FieldElevation,
            RunwayHeadingDeg = dto.RunwayHeadingDeg,
            ThresholdLat = dto.ThresholdLat,
            ThresholdLon = dto.ThresholdLon,
            RollElapsedSeconds = dto.RollElapsedSeconds,
            RunUpRemainingSeconds = dto.RunUpRemainingSeconds,
        };

    private static void Restore(AircraftState pilot, TakeoffPhaseDto dto)
    {
        pilot.Phases = new PhaseList { AssignedRunway = Runway };
        pilot.Phases.Add(TakeoffPhase.FromSnapshot(dto));
    }

    private static string Json(PhaseDto dto) => JsonSerializer.Serialize(dto);

    /// <summary>The one warning about the start of the roll; null when none was given.</summary>
    private static string? RollWarning(AircraftState pilot) =>
        pilot.PendingWarnings.SingleOrDefault(warning => warning.Contains("begins its takeoff roll", StringComparison.Ordinal));

    /// <summary>The pilot at the start of the runway at <paramref name="kts"/> after the first tick of its takeoff phase.</summary>
    private static AircraftState BeginRoll(double kts, AircraftState other, bool rejects)
    {
        AircraftState pilot = Pilot("B738", kts);
        PhaseContext ctx = Context(pilot, [other], rejects);
        pilot.Phases!.Start(ctx);
        PhaseRunner.Tick(pilot, ctx);
        return pilot;
    }

    private static PhaseContext Context(AircraftState pilot, AircraftState[] others, bool rejects) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = pilot,
            Targets = pilot.Targets,
            Category = AircraftCategorization.Categorize(pilot.AircraftType),
            DeltaSeconds = 1.0,
            ScenarioElapsedSeconds = NowSeconds,
            Runway = Runway,
            FieldElevation = Runway.ElevationFt,
            GroundLayout = Layout,
            Logger = NullLogger.Instance,
            ListAircraft = () => [pilot, .. others],
            AutoRejectTakeoffOnOccupiedRunway = rejects,
        };

    private static AircraftState Pilot(string type, double kts)
    {
        AircraftState pilot = At("SWA200", type);
        DepartureBarMovingTrafficTests.Put(pilot, Runway, new TaxiingPhase(), (0, 0, kts));
        pilot.Phases = new PhaseList { AssignedRunway = Runway };
        pilot.Phases.Add(new TakeoffPhase());
        return pilot;
    }

    private static AircraftState Put(Phase phase, (double AheadFt, double AglFt, double Kts) at)
    {
        AircraftState other = At(OtherCallsign, "B738");
        DepartureBarMovingTrafficTests.Put(other, Runway, phase, at);
        return other;
    }

    /// <summary>A departure from <paramref name="end"/> still in its takeoff phase, 200 ft up, so far down the runway from that end.</summary>
    private static AircraftState Airborne(double alongFt, RunwayInfo end)
    {
        AircraftState other = At(OtherCallsign, "B738");
        DepartureBarMovingTrafficTests.Put(other, end, new TakeoffPhase(), (alongFt, 0, 150));
        other.IsOnGround = false;
        other.Altitude = end.ElevationFt + 200;
        other.VerticalSpeed = 2000;
        return other;
    }

    /// <summary>Half off the runway 2,900 ft ahead at 15 kt.</summary>
    private static AircraftState TurningOff(bool stopsWithItsTailInside)
    {
        var exit = RunwayExitPhase.FromSnapshot(
            new RunwayExitPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 20,
                ReachedExitNode = false,
                ExitSpeed = 10,
                TimeSinceLastLog = 0,
                RunwayId = Runway.Designator,
                RunwayHeadingDeg = Runway.TrueHeading.Degrees,
                ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
                StopTailInsideLine = stopsWithItsTailInside,
            },
            groundLayout: null
        );
        AircraftState other = Put(exit, (2900, 0, 15));
        TurnRight(other, 45, 60);
        return other;
    }

    /// <summary>Turns the aircraft right of the runway heading and moves it right of the centreline.</summary>
    private static void TurnRight(AircraftState other, double degrees, double abeamFt)
    {
        other.Position = GeoMath.ProjectPoint(other.Position, new TrueHeading(Runway.TrueHeading.Degrees + 90), abeamFt / GeoMath.FeetPerNm);
        other.TrueHeading = new TrueHeading(Runway.TrueHeading.Degrees + degrees);
        other.TrueTrack = other.TrueHeading;
    }

    private static AircraftState At(string callsign, string type) => new() { Callsign = callsign, AircraftType = type };
}

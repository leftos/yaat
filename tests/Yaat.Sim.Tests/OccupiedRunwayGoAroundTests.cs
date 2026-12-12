using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests;

/// <summary>
/// Pilot-initiated go-around when the runway is occupied on short final (AIM 5-2-5.9: never land on
/// an occupied runway even with a clearance; AIM 5-5-5.a.2: say why). The gate is time-to-threshold
/// with the 7110.65 §3-10-3 landmark exceptions, so a landed aircraft far enough down the runway does
/// not trigger it.
/// </summary>
public class OccupiedRunwayGoAroundTests
{
    private const double ElevationFt = 100;

    private static readonly RunwayInfo Runway = MakeRunway();

    public OccupiedRunwayGoAroundTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static RunwayInfo MakeRunway()
    {
        var threshold = new LatLon(37.0, -122.0);
        LatLon end = GeoMath.ProjectPoint(threshold, new TrueHeading(280), 10_000 / GeoMath.FeetPerNm);
        return TestRunwayFactory.Make(
            designator: "28",
            thresholdLat: threshold.Lat,
            thresholdLon: threshold.Lon,
            endLat: end.Lat,
            endLon: end.Lon,
            heading: 280,
            elevationFt: ElevationFt
        );
    }

    private static LatLon Threshold => new(Runway.ThresholdLatitude, Runway.ThresholdLongitude);

    private static LatLon OnRunway(double alongFt) => GeoMath.ProjectPoint(Threshold, Runway.TrueHeading, alongFt / GeoMath.FeetPerNm);

    private static AircraftState Arrival(string type, double distanceNm, double aglFt)
    {
        var ac = new AircraftState
        {
            Callsign = "ARR1",
            AircraftType = type,
            Position = GeoMath.ProjectPoint(Threshold, Runway.TrueHeading.ToReciprocal(), distanceNm),
            TrueHeading = Runway.TrueHeading,
            TrueTrack = Runway.TrueHeading,
            Altitude = ElevationFt + aglFt,
            IndicatedAirspeed = type == "C172" ? 70 : 130,
            VerticalSpeed = -600,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "KTEST", Destination = "KTEST" },
            Phases = new PhaseList { AssignedRunway = Runway },
        };
        ac.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        return ac;
    }

    private static AircraftState Occupant(string type, LatLon position, double groundSpeedKts, Phase? phase, bool onGround)
    {
        var ac = new AircraftState
        {
            Callsign = "OCC1",
            AircraftType = type,
            Position = position,
            TrueHeading = Runway.TrueHeading,
            TrueTrack = Runway.TrueHeading,
            Altitude = ElevationFt,
            IndicatedAirspeed = groundSpeedKts,
            IsOnGround = onGround,
        };
        if (phase is not null)
        {
            ac.Phases = new PhaseList { AssignedRunway = Runway };
            ac.Phases.Add(phase);
            ac.Phases.CurrentPhase!.Status = PhaseStatus.Active;

            // The sim never carries a rolling TakeoffPhase with a zero roll clock: OnStart seeds it from
            // the speed the roll enters at, and every predictor reads that clock through
            // GroundRollProfile.RollClockSeconds. Seed it here too, or an occupant rolling at 100 kt is
            // projected as though it had just released the brakes.
            if (phase is TakeoffPhase takeoff)
            {
                takeoff.SeedRollClockIfUnset(ac, AircraftCategorization.Categorize(type));
            }
        }

        return ac;
    }

    private static PhaseContext Ctx(AircraftState arrival, IReadOnlyList<AircraftState> all, bool setting) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = arrival,
            Targets = arrival.Targets,
            Category = AircraftCategorization.Categorize(arrival.AircraftType),
            DeltaSeconds = 1.0,
            Runway = Runway,
            FieldElevation = Runway.ElevationFt,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = setting ? AutoGoAroundReasonsExtensions.All : AutoGoAroundReasonsExtensions.SimDefault,
            ListAircraft = () => all,
        };

    private static bool GoesAround(AircraftState arrival, AircraftState occupant, bool setting)
    {
        PhaseContext ctx = Ctx(arrival, [arrival, occupant], setting);
        arrival.Phases!.Start(ctx);
        arrival.Phases.CurrentPhase!.OnTick(ctx);
        return arrival.Phases.CurrentPhase is GoAroundPhase;
    }

    [Fact]
    public void LinedUpOccupant_TriggersGoAroundWithSpokenReason()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("going around, traffic on the runway", StringComparison.Ordinal));
    }

    /// <summary>
    /// An arrival about 16 s out on a KOAK runway's final (a B738 at 130 kt 0.6 nm, a C172 at 70 kt 0.3 nm), inside the decision
    /// window, with the ground layout in its context.
    /// </summary>
    private static bool GoesAroundAtOak(
        RunwayInfo runway,
        AirportGroundLayout layout,
        AircraftState occupant,
        string arrivalType,
        out AircraftState arrival
    ) => GoesAroundAt((runway, layout), occupant, arrivalType, arrivalType == "C172" ? 0.3 : 0.6, out arrival);

    /// <summary>A B738 at 130 kt 1.0 nm out: about 28 s from the threshold, inside the decision window, before the commit point.</summary>
    private const double ThirtySecondsOutNm = 1.0;

    /// <summary>A B738 at 130 kt 0.4 nm out: about 12 s from the threshold.</summary>
    private const double PastTheCommitPointNm = 0.4;

    /// <summary>An arrival's height above the runway below the projected-occupant commit height (100 ft AGL).</summary>
    private const double BelowTheCommitHeightAglFt = 90.0;

    /// <summary>
    /// A B738 arrival <paramref name="distanceNm"/> out on a KOAK runway's final at <see cref="BelowTheCommitHeightAglFt"/>, with the
    /// ground layout in its context: a projected occupant still not clear commits the go-around.
    /// </summary>
    private static bool GoesAroundAtCommitHeight(
        (RunwayInfo Runway, AirportGroundLayout Layout) oak,
        AircraftState occupant,
        double distanceNm,
        out AircraftState arrival
    )
    {
        arrival = ArrivalOnFinal(oak.Runway, "B738", distanceNm, BelowTheCommitHeightAglFt, verticalSpeedFpm: -600);
        return GoesAroundWith(oak, occupant, arrival);
    }

    /// <summary>
    /// The occupied-runway trigger alone (<see cref="OccupiedRunwayGoAround.TryTrigger"/>) for <paramref name="arrival"/> against
    /// <paramref name="occupant"/> on the test runway: no other final-approach gate can go around for it.
    /// </summary>
    private static bool Triggers((RunwayInfo Runway, AirportGroundLayout Layout) oak, AircraftState arrival, AircraftState occupant)
    {
        AircraftState self = arrival;
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = arrival,
            Targets = arrival.Targets,
            Category = AircraftCategorization.Categorize(arrival.AircraftType),
            DeltaSeconds = 1.0,
            Runway = oak.Runway,
            FieldElevation = oak.Runway.ElevationFt,
            GroundLayout = oak.Layout,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = AutoGoAroundReasonsExtensions.All,
            ListAircraft = () => [self, occupant],
        };
        arrival.Phases!.Start(ctx);
        return OccupiedRunwayGoAround.TryTrigger(ctx);
    }

    /// <summary>
    /// A B738 arrival on <paramref name="oak"/>'s final <paramref name="seconds"/> at 130 kt from the landing threshold (displacement
    /// included), at <paramref name="aglFt"/>.
    /// </summary>
    private static AircraftState ArrivalSecondsFromTheLandingThreshold(
        (RunwayInfo Runway, AirportGroundLayout Layout) oak,
        double seconds,
        double aglFt
    )
    {
        AircraftState arrival = ArrivalOnFinal(oak.Runway, "B738", 1.0, aglFt, verticalSpeedFpm: -600);
        LatLon threshold = LandingThreshold.Resolve(oak.Runway, oak.Layout);
        arrival.Position = GeoMath.ProjectPoint(threshold, oak.Runway.TrueHeading.ToReciprocal(), arrival.GroundSpeed * seconds / 3600.0);
        return arrival;
    }

    /// <summary>
    /// An arrival <paramref name="distanceNm"/> out on a KOAK runway's final (a B738 at 130 kt, a C172 at 70 kt), 200 ft above the
    /// field, with the ground layout in its context.
    /// </summary>
    private static bool GoesAroundAt(
        (RunwayInfo Runway, AirportGroundLayout Layout) oak,
        AircraftState occupant,
        string arrivalType,
        double distanceNm,
        out AircraftState arrival
    )
    {
        arrival = ArrivalOnFinal(oak.Runway, arrivalType, distanceNm, aglFt: 200, verticalSpeedFpm: -600);
        return GoesAroundWith(oak, occupant, arrival);
    }

    /// <summary>
    /// An arrival about 28 s out on a KOAK runway's final at <paramref name="aglFt"/> with <paramref name="verticalSpeedFpm"/>:
    /// the commit look-ahead's arm, well before the threshold.
    /// </summary>
    private static bool GoesAroundAtVerticalSpeed(
        (RunwayInfo Runway, AirportGroundLayout Layout) oak,
        AircraftState occupant,
        double aglFt,
        double verticalSpeedFpm
    ) => GoesAroundWith(oak, occupant, ArrivalOnFinal(oak.Runway, "B738", ThirtySecondsOutNm, aglFt, verticalSpeedFpm));

    /// <summary>
    /// An arrival on <paramref name="runway"/>'s final <paramref name="distanceNm"/> out at <paramref name="aglFt"/> with
    /// <paramref name="verticalSpeedFpm"/>, its own final-approach phase to tick.
    /// </summary>
    private static AircraftState ArrivalOnFinal(RunwayInfo runway, string arrivalType, double distanceNm, double aglFt, double verticalSpeedFpm)
    {
        bool piston = arrivalType == "C172";
        var arrival = new AircraftState
        {
            Callsign = "ARR1",
            AircraftType = arrivalType,
            Position = GeoMath.ProjectPoint(
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                runway.TrueHeading.ToReciprocal(),
                distanceNm
            ),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + aglFt,
            IndicatedAirspeed = piston ? 70 : 130,
            VerticalSpeed = verticalSpeedFpm,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "KOAK", Destination = "KOAK" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        arrival.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        return arrival;
    }

    /// <summary>
    /// <paramref name="arrival"/>'s first final-approach tick against <paramref name="occupant"/>, the layout in its context.
    /// </summary>
    private static bool GoesAroundWith((RunwayInfo Runway, AirportGroundLayout Layout) oak, AircraftState occupant, AircraftState arrival)
    {
        AircraftState self = arrival;
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = arrival,
            Targets = arrival.Targets,
            Category = AircraftCategorization.Categorize(arrival.AircraftType),
            DeltaSeconds = 1.0,
            Runway = oak.Runway,
            FieldElevation = oak.Runway.ElevationFt,
            GroundLayout = oak.Layout,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = AutoGoAroundReasonsExtensions.All,
            ListAircraft = () => [self, occupant],
        };
        arrival.Phases!.Start(ctx);
        arrival.Phases.CurrentPhase!.OnTick(ctx);
        return arrival.Phases.CurrentPhase is GoAroundPhase;
    }

    /// <summary>A B738 held on a taxi with its nose <paramref name="nosePastFt"/> past <paramref name="bar"/>'s holding position marking.</summary>
    private static AircraftState HeldFouler(RunwayInfo runway, GroundNode bar, double nosePastFt) =>
        Held(RunwayOccupancyTests.SquareToTheMarking(runway, bar, "B738", facingRunway: true, nosePastFt, alongFt: 0));

    [Fact]
    public void FoulerPartOnThePavement_GoesAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // The issue's B738, 150 ft past the 175 ft line of the 75 ft runway: its nose is 25 ft from the centreline, over the
        // 37.5 ft half-width, so a part of it is on the runway pavement and a pilot on short final sees it in the landing corridor.
        AircraftState fouler = HeldFouler(oak.Runway, oak.Bar, nosePastFt: 150.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(fouler, oak.Runway, oak.Layout)?.Kind);
        Assert.True(GoesAroundAtOak(oak.Runway, oak.Layout, fouler, "B738", out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains($"{fouler.Callsign} on 33 (inside the hold line, ", StringComparison.Ordinal));
    }

    [Fact]
    public void FoulerEveryPartPastTheEdge_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A nose 10 ft over the line leaves every part far past the runway edge: a hold-line overrun for the controller's advisory,
        // not traffic the pilot goes around for.
        AircraftState fouler = HeldFouler(oak.Runway, oak.Bar, nosePastFt: 10.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(fouler, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, fouler, "B738", out _));
    }

    [Fact]
    public void HeldAfterExit_EveryPartPastTheEdge_NoGoAroundFromEitherEnd()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A landed C172 held after its exit with its tail 140 ft from the centreline (inside the marking, past the 75 ft edge), on
        // a bar that is short of 3,000 ft from one landing threshold and beyond it from the other. Every part is past the edge, so
        // it is clear of the runway whatever holds it: a C172 arrival lands from either end, the landmark distance aside.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState held = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "C172", facingRunway: false, barFt - 140.0, alongFt: 0);
        held.Phases = new PhaseList { AssignedRunway = oak.Runway };
        held.Phases.Add(new HoldingAfterExitPhase(oak.Runway.Designator, exitTaxiway: null, oak.Bar.Id, heldShortOfRunway: null));
        held.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        held.Ground.Hold = HoldDirective.HoldPosition;

        RunwayInfo[] ends = [oak.Runway, Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("OAK", "10R"))];
        double DownfieldFt(RunwayInfo end) =>
            GeoMath.AlongTrackDistanceNm(held.Position, LandingThreshold.Resolve(end, oak.Layout), end.TrueHeading) * GeoMath.FeetPerNm;
        RunwayInfo near = ends.First(e => DownfieldFt(e) < 2800.0);
        RunwayInfo far = ends.First(e => DownfieldFt(e) > 3200.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(held, far, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(near, oak.Layout, held, "C172", out _));
        Assert.False(GoesAroundAtOak(far, oak.Layout, held, "C172", out _));
    }

    [Fact]
    public void RestrictedExitingFouler_IsNeverProjectedClear()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A landed B738 on its exit with its tail 30 ft from the centreline, over 33's 37.5 ft half-width, held while still rolling:
        // its exit plan alone would read it clear before the arrival's threshold, but the hold keeps its tail on the pavement.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState exiting = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "B738", facingRunway: false, barFt - 30.0, alongFt: 0);
        exiting.IndicatedAirspeed = 10;
        exiting.Phases = new PhaseList { AssignedRunway = oak.Runway };
        exiting.Phases.Add(
            RunwayExitPhase.FromSnapshot(
                new RunwayExitPhaseDto
                {
                    Status = (int)PhaseStatus.Active,
                    ElapsedSeconds = 20,
                    ExitNodeId = oak.Bar.Id,
                    ReachedExitNode = false,
                    ExitSpeed = 10,
                    TimeSinceLastLog = 0,
                    RunwayHeadingDeg = oak.Runway.TrueHeading.Degrees,
                    ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
                },
                oak.Layout
            )
        );
        exiting.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        exiting.Ground.Hold = HoldDirective.HoldPosition;

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(exiting, oak.Runway, oak.Layout)?.Kind);
        Assert.True(GoesAroundAtOak(oak.Runway, oak.Layout, exiting, "B738", out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(landing rollout, stopping on the runway, ", StringComparison.Ordinal));
    }

    /// <summary>A B738 crossing runway 33 at 15 kt with its nose 20 ft past the centreline, its centre still on the near half.</summary>
    private static AircraftState MidCrossing(AirportGroundLayout layout, RunwayInfo runway, GroundNode bar) =>
        CrossingAt(layout, runway, bar, noseBeyondCentrelineFt: 20.0);

    /// <summary>
    /// A B738 crossing <paramref name="runway"/> at 15 kt from <paramref name="bar"/>, its nose <paramref name="noseBeyondCentrelineFt"/>
    /// past the centreline.
    /// </summary>
    private static AircraftState CrossingAt(AirportGroundLayout layout, RunwayInfo runway, GroundNode bar, double noseBeyondCentrelineFt)
    {
        double barFt = RunwayHoldBars.CentrelineFt(runway, bar.Position);
        AircraftState crossing = RunwayOccupancyTests.SquareToTheRunway(
            runway,
            bar,
            "B738",
            facingRunway: true,
            barFt + noseBeyondCentrelineFt,
            alongFt: 0
        );
        crossing.IndicatedAirspeed = 15;
        crossing.Targets.TargetSpeed = 15;
        crossing.Phases = new PhaseList();
        crossing.Phases.Add(new CrossingRunwayPhase(bar.Id, RunwayOccupancyTests.FarSideBar(layout, runway, bar).Id, runway.Designator));
        crossing.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return crossing;
    }

    [Fact]
    public void MovingCrossing_ClearBeforeThreshold_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // About 180 ft to tail-clear of the far pavement edge at 15 kt: 7 s, against 16 s to the threshold (3-7-2.g.2(a)).
        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, crossing, "B738", out _));
    }

    [Fact]
    public void CrossingFarBar_LayoutOfAnotherAirport_IsNotAFarBar()
    {
        if ((RunwayBarFixture.RunwayBar("MIA", "12") is not { } mia) || (new TestAirportGroundData().GetLayout("OAK") is not { } oak))
        {
            return;
        }

        // Real layouts: a crossing on MIA's 12/30 pavement, judged with OAK's layout. OAK's hold-short bars say nothing about MIA's
        // runway, so the crossing is refused by the generic branch ("crossing the runway, N ft down") instead of the crossing
        // projection's answer, which would read it clear and let the arrival land. OAK's node with the same numeric id as MIA's far
        // bar is itself a 12/30 hold-short bar, which is what makes this guard observable on real data.
        AircraftState crossing = MidCrossing(mia.Layout, mia.Runway, mia.Bar);
        AircraftState arrival = Arrival("B738", 0.6, 150);

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, mia.Runway, mia.Layout)?.Kind);
        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [crossing],
            arrival,
            mia.Runway,
            oak,
            secondsToThreshold: 16.0
        );

        Assert.NotNull(blocker);
        Assert.Contains("crossing the runway", blocker.Reason, StringComparison.Ordinal);
        Assert.Contains(" ft down", blocker.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("not clear in", blocker.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void CrossingTooSlowToClearBeforeThreshold_GoesAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // Moving and unrestricted, but at 2 kt toward a 3 kt ceiling its tail needs well over the time left to the threshold to pass
        // the far edge (row 4b). It is moving, so the pilot keeps watching it down to the commit height: no go-around 16 s out at
        // 200 ft, and a go-around below 100 ft with the prediction still failing.
        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        crossing.IndicatedAirspeed = 2;
        crossing.Targets.TargetSpeed = 3;

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, crossing, "B738", out _));
        Assert.True(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), crossing, PastTheCommitPointNm, out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(crossing the runway, not past the runway edge in ", StringComparison.Ordinal));
    }

    [Fact]
    public void MovingCrossing_CommandedToStop_GoesAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // Rolling at 15 kt but commanded to a stop that no hold or yield names: its present speed says it clears in 7 s, but it
        // is braking to a standstill on the runway.
        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        crossing.Targets.TargetSpeed = 0;

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        Assert.True(GoesAroundAtOak(oak.Runway, oak.Layout, crossing, "B738", out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(crossing the runway, stopping on the runway)", StringComparison.Ordinal));
    }

    /// <summary>
    /// The mid-crossing B738 above rolled onto the runway and taxiing along it: nose 20 ft past the centreline, heading the
    /// runway's own, so its present heading does not close on the far side.
    /// </summary>
    private static AircraftState ParallelToTheRunway(AirportGroundLayout layout, RunwayInfo runway, GroundNode bar)
    {
        AircraftState crossing = MidCrossing(layout, runway, bar);
        crossing.TrueHeading = runway.TrueHeading;
        crossing.TrueTrack = runway.TrueHeading;
        return crossing;
    }

    /// <summary>
    /// The mid-crossing B738 above turned back toward the near side: still on the pavement, but its heading closes on the far side
    /// by less than nothing, so <c>SecondsToClearAcross</c>'s heading projection is infinite.
    /// </summary>
    private static AircraftState HeadingAwayFromTheFarSide(AirportGroundLayout layout, RunwayInfo runway, GroundNode bar)
    {
        AircraftState crossing = MidCrossing(layout, runway, bar);
        crossing.TrueHeading = crossing.TrueHeading.ToReciprocal();
        crossing.TrueTrack = crossing.TrueHeading;
        return crossing;
    }

    [Fact]
    public void MovingCrosserHeadingAwayFromTheFarSide_IsProjectedNotOutright()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // Turned back toward the near side instead of across: its heading closes on the far side by less than nothing, so the
        // projection is infinite. It is moving, with no hold, no yield and no route stop on the pavement, so the pilot keeps
        // watching it to the commit point rather than going around from the decision window.
        AircraftState crossing = HeadingAwayFromTheFarSide(oak.Layout, oak.Runway, oak.Bar);

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [crossing],
            Arrival("B738", 0.6, 150),
            oak.Runway,
            oak.Layout,
            secondsToThreshold: 16.0
        );

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
    }

    [Fact]
    public void MovingCrosserHeadingParallelToTheRunway_IsProjectedNotOutright()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // Rolling along the runway instead of across it: its present heading does not close on the far side, so the projection is
        // infinite. It is moving, with no hold, no yield and no route stop on the pavement, so the pilot keeps watching it to the
        // commit point rather than going around from the decision window.
        AircraftState crossing = ParallelToTheRunway(oak.Layout, oak.Runway, oak.Bar);

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [crossing],
            Arrival("B738", 0.6, 150),
            oak.Runway,
            oak.Layout,
            secondsToThreshold: 16.0
        );

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
    }

    [Fact]
    public void MovingCrosserHeadingParallel_CommandedToStop_IsOutright()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // The same crosser braking to a standstill on the runway: a commanded stop is not a projection to watch, so it blocks from
        // the decision window.
        AircraftState crossing = ParallelToTheRunway(oak.Layout, oak.Runway, oak.Bar);
        crossing.Targets.TargetSpeed = 0;

        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [crossing],
            Arrival("B738", 0.6, 150),
            oak.Runway,
            oak.Layout,
            secondsToThreshold: 16.0
        );

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
    }

    /// <summary>How a crossing is stopped on the runway: a HOLD, zero speed, or a ground-conflict yield.</summary>
    public enum CrosserStop
    {
        Hold,
        ZeroSpeed,
        Yield,
    }

    [Theory]
    [InlineData(CrosserStop.Hold)]
    [InlineData(CrosserStop.ZeroSpeed)]
    [InlineData(CrosserStop.Yield)]
    public void StoppedCrossing_GoesAroundFromThirtySeconds(CrosserStop stoppedBy)
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A crossing stopped on the runway, by a HOLD, at zero speed or yielding to ground traffic, is not watched to a commit point:
        // the pilot goes around as soon as it is inside the decision window.
        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        switch (stoppedBy)
        {
            case CrosserStop.Hold:
                crossing.Ground.Hold = HoldDirective.HoldPosition;
                break;
            case CrosserStop.ZeroSpeed:
                crossing.IndicatedAirspeed = 0;
                break;
            case CrosserStop.Yield:
                crossing.Ground.SpeedLimit = 0;
                crossing.Ground.AutoYieldTarget = "ANOTHER1";
                break;
        }

        Assert.True(GoesAroundAt((oak.Runway, oak.Layout), crossing, "B738", ThirtySecondsOutNm, out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(crossing the runway, stopping on the runway)", StringComparison.Ordinal));
    }

    [Fact]
    public void LinedUpOccupant_GoesAroundFromThirtySeconds()
    {
        AircraftState arrival = Arrival("B738", ThirtySecondsOutNm, 300);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    /// <summary>
    /// A B738 crossing OAK 28L from <paramref name="oak"/>'s bar, past the far pavement edge at 15 kt facing away from the runway with
    /// its tail <paramref name="tailFt"/> from the centreline, its taxi route stopping it at an uncleared hold-short beyond the far bar
    /// that leaves its tail <paramref name="stopTailFt"/> from the centreline: the shape of GitHub #1423's crossers, whose route stop at
    /// B left part of them inside 28L's far marking.
    /// </summary>
    private static AircraftState FarSideCrosser((AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) oak, double tailFt, double stopTailFt)
    {
        GroundNode far = RunwayOccupancyTests.FarSideBar(oak.Layout, oak.Runway, oak.Bar);
        double farFt = RunwayHoldBars.CentrelineFt(oak.Runway, far.Position);
        AircraftState crosser = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, far, "B738", facingRunway: false, farFt - tailFt, alongFt: 0);
        crosser.IndicatedAirspeed = 15;
        crosser.Targets.TargetSpeed = 15;
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(new CrossingRunwayPhase(oak.Bar.Id, far.Id, oak.Runway.Designator));
        crosser.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        GroundNode OtherEnd(IGroundEdge edge) => (edge.Nodes[0].Id == far.Id) ? edge.Nodes[1] : edge.Nodes[0];
        IGroundEdge away = far.Edges.OrderByDescending(e => RunwayHoldBars.CentrelineFt(oak.Runway, OtherEnd(e).Position)).First();
        LatLon stop = GeoMath.ProjectPoint(crosser.Position, crosser.TrueHeading, (stopTailFt - tailFt) / GeoMath.FeetPerNm);
        crosser.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments =
            [
                new TaxiRouteSegment
                {
                    Edge = new DirectionalEdge
                    {
                        Edge = away,
                        FromNode = far,
                        ToNode = OtherEnd(away),
                    },
                    TaxiwayName = "B",
                },
            ],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = OtherEnd(away).Id,
                    Reason = HoldShortReason.ExplicitHoldShort,
                    TargetName = "B",
                    Latitude = stop.Lat,
                    Longitude = stop.Lon,
                },
            ],
        };
        return crosser;
    }

    [Fact]
    public void MovingCrosserPastTheFarEdge_RouteStopShortOfTheHoldLine_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // GitHub #1423's shape: a crosser whose route stops it with its tail 210 ft from 28L's centreline, wholly past the 75 ft edge
        // but inside the far hold line. Every part is already past the edge, so it is clear of the runway whatever stops it short of
        // the hold line, and the arrival lands from the decision window down to the commit height.
        AircraftState crosser = FarSideCrosser(oak, tailFt: 140.0, stopTailFt: 210.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(crosser, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAt((oak.Runway, oak.Layout), crosser, "B738", ThirtySecondsOutNm, out _));
        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), crosser, PastTheCommitPointNm, out _));
    }

    [Fact]
    public void MovingCrosser_RouteStopOnThePavement_GoesAroundFromThirtySeconds()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // The same crosser with its tail 30 ft from the centreline and a route stop that leaves its tail 50 ft out, still on 28L's
        // pavement (75 ft half-width): it will stand on the runway, so no projection clears it and the pilot goes around as soon as
        // it is inside the decision window.
        AircraftState crosser = FarSideCrosser(oak, tailFt: 30.0, stopTailFt: 50.0);

        Assert.True(GoesAroundAt((oak.Runway, oak.Layout), crosser, "B738", ThirtySecondsOutNm, out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(crossing the runway, stopping on the runway)", StringComparison.Ordinal));
    }

    [Fact]
    public void FindBlockingOccupant_OutrightOccupantWinsOverAProjectedOne()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A crosser projected clear only after the threshold is watched, not refused. An aircraft lined up and waiting on the same
        // runway blocks outright, so the arrival goes around for it from the decision window whatever the crosser's projection says.
        AircraftState projected = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        projected.IndicatedAirspeed = 2;
        projected.Targets.TargetSpeed = 3;
        AircraftState linedUp = OnRunwayIn(oak.Runway, "B738", 300, 0, new LinedUpAndWaitingPhase());

        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [projected, linedUp],
            Arrival("B738", 0.6, 150),
            oak.Runway,
            oak.Layout,
            secondsToThreshold: 16.0
        );

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
        Assert.Same(linedUp, blocker.Aircraft);
    }

    /// <summary>The blocker <see cref="OccupiedRunwayGoAround.FindBlockingOccupant"/> finds for <paramref name="occupant"/> alone.</summary>
    private static OccupiedRunwayGoAround.BlockingOccupant? BlockerAt25Seconds(AircraftState occupant) =>
        OccupiedRunwayGoAround.FindBlockingOccupant([occupant], Arrival("B738", 0.9, 250), Runway, layout: null, secondsToThreshold: 25.0);

    [Fact]
    public void FindBlockingOccupant_LandedLeaderRollingOut_IsProjected()
    {
        // A Category III leader rolling out at 30 kt 1,000 ft down blocks only by its projection: watched to the commit point.
        AircraftState leader = Occupant("B738", OnRunway(1000), 30, new LandingPhase(), onGround: true);

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerAt25Seconds(leader);

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
    }

    [Fact]
    public void FindBlockingOccupant_LandedLeaderCommandedToStop_IsOutright()
    {
        // The same leader braking to a standstill on the runway is not a projection to watch.
        AircraftState leader = Occupant("B738", OnRunway(1000), 30, new LandingPhase(), onGround: true);
        leader.Targets.TargetSpeed = 0;

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerAt25Seconds(leader);

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
    }

    [Fact]
    public void FindBlockingOccupant_LandingLeaderAirborneInTheFlare_IsProjected()
    {
        // A Category III leader still in its flare 20 ft over the runway at 60 kt has not landed, so it earns no landed credit, but it is
        // moving: watched to the commit point like one rolling out on the ground.
        AircraftState leader = Occupant("B738", OnRunway(1000), 60, new LandingPhase(), onGround: false);
        leader.Altitude = ElevationFt + 20;

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerAt25Seconds(leader);

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
    }

    [Fact]
    public void FindBlockingOccupant_DepartureRolling_IsProjected()
    {
        // A Category III departure rolling at 60 kt 500 ft down is projected short of 6,000 ft at the crossing: watched, not refused.
        AircraftState departure = Occupant("B738", OnRunway(500), 60, new TakeoffPhase(), onGround: true);

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerAt25Seconds(departure);

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
    }

    [Fact]
    public void FindBlockingOccupant_DepartureLinedUpAndStopped_IsOutright()
    {
        // Lined up and waiting at a standstill: no motion to project, so it blocks from the decision window.
        AircraftState departure = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerAt25Seconds(departure);

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
    }

    /// <summary>
    /// A <paramref name="type"/> on SFO 1R with its centre <paramref name="shortFt"/> short of 28L's centreline, rolling at
    /// <paramref name="speedKts"/> in <paramref name="phase"/>, and 28L, the runway it is judged on.
    /// </summary>
    private static (RunwayInfo Sfo28L, AircraftState Departure) On1RAcross28L(string type, double shortFt, double speedKts, Phase phase)
    {
        RunwayInfo sfo28L = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28L"));
        RunwayInfo sfo1R = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "1R"));
        var threshold1R = new LatLon(sfo1R.ThresholdLatitude, sfo1R.ThresholdLongitude);
        double intersectionFt = Enumerable
            .Range(0, 1201)
            .Select(i => i * 10.0)
            .MinBy(alongFt => RunwayHoldBars.CentrelineFt(sfo28L, GeoMath.ProjectPoint(threshold1R, sfo1R.TrueHeading, alongFt / GeoMath.FeetPerNm)));
        return (sfo28L, OnRunwayIn(sfo1R, type, intersectionFt - shortFt, speedKts, phase));
    }

    /// <summary>The blocker <see cref="OccupiedRunwayGoAround.FindBlockingOccupant"/> finds on 28L for <paramref name="departure"/> alone.</summary>
    private static OccupiedRunwayGoAround.BlockingOccupant? BlockerOn28L(RunwayInfo sfo28L, AircraftState departure, double seconds) =>
        OccupiedRunwayGoAround.FindBlockingOccupant([departure], ArrivalSecondsOut(sfo28L, "B738", seconds), sfo28L, layout: null, seconds);

    [Fact]
    public void FindBlockingOccupant_DepartureRollingSlowlyAcrossFromAnIntersectingRunway_IsProjected()
    {
        // A B77W rolling on SFO 1R at 18 kt with its centre 90 ft short of 28L's centreline: its tail passes 28L's far edge only
        // after the arrival's threshold 10 s out (3-10-4.a.1 not met), so it blocks as a projection the arrival keeps watching
        // rather than outright.
        (RunwayInfo sfo28L, AircraftState departure) = On1RAcross28L("B77W", shortFt: 90.0, speedKts: 18, new TakeoffPhase());

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerOn28L(sfo28L, departure, 10.0);

        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
        Assert.Same(departure, blocker.Aircraft);
    }

    [Fact]
    public void FindBlockingOccupant_DepartureStoppedOnAnIntersectingRunwayOnTheCentreline_IsOutright()
    {
        // A B738 in its takeoff phase on SFO 1R standing on 28L's centreline: no motion to project, so it blocks from the decision
        // window like any other stopped occupant.
        (RunwayInfo sfo28L, AircraftState departure) = On1RAcross28L("B738", shortFt: 0.0, speedKts: 0, new TakeoffPhase());

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerOn28L(sfo28L, departure, 25.0);

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
    }

    [Fact]
    public void FindBlockingOccupant_RotorcraftDepartingOnAnIntersectingRunway_IsOutright()
    {
        // A helicopter in its takeoff phase moving along SFO 1R across 28L at 20 kt: a preceding rotorcraft has no §3-10-3 or
        // §3-10-4 exception, so it is refused outright, not watched as a departure.
        (RunwayInfo sfo28L, AircraftState departure) = On1RAcross28L("EC35", shortFt: 0.0, speedKts: 20, new TakeoffPhase());

        OccupiedRunwayGoAround.BlockingOccupant? blocker = BlockerOn28L(sfo28L, departure, 25.0);

        Assert.NotNull(blocker);
        Assert.False(blocker.IsProjected);
        Assert.Contains("rotorcraft", blocker.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectedCrosser_ArrivalDroppingThroughTheFloor_CommitsBeforeTheCommitPoint()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A crosser projected clear only after the threshold is watched down to the commit height. 28 s out with 110 ft under the
        // arrival, 480 fpm still leaves 102 ft on the next tick, above the 100 ft commit height, so it keeps watching; the arrival
        // commits when its next tick would put it at or below that height.
        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        crossing.IndicatedAirspeed = 2;
        crossing.Targets.TargetSpeed = 3;

        Assert.False(GoesAroundAtVerticalSpeed((oak.Runway, oak.Layout), crossing, aglFt: 110, verticalSpeedFpm: -480));
        Assert.True(GoesAroundAtVerticalSpeed((oak.Runway, oak.Layout), crossing, aglFt: 110, verticalSpeedFpm: -1200));
    }

    private const double FtPerSecondPerKt = GeoMath.FeetPerNm / 3600.0;

    [Fact]
    public void TaxiSecondsToCover_CommandedStop_NeverClears()
    {
        Assert.Equal(double.PositiveInfinity, OccupiedRunwayGoAround.TaxiSecondsToCover(300.0, 15.0, 0.0, 1.0, 5.0));
        Assert.Equal(
            double.PositiveInfinity,
            OccupiedRunwayGoAround.TaxiSecondsToCover(300.0, 15.0, RunwayOccupancy.StoppedGroundSpeedKts, 1.0, 5.0)
        );
    }

    [Fact]
    public void TaxiSecondsToCover_CommandedBelowPresentSpeed_BrakesToItAndHoldsIt()
    {
        // 15 kt braking at 5 kt/s to 8 kt: 1.4 s over the 11.5 kt mean, then the rest of 300 ft at 8 kt.
        double seconds = OccupiedRunwayGoAround.TaxiSecondsToCover(300.0, 15.0, 8.0, 1.0, 5.0);
        double brakeFt = 11.5 * 1.4 * FtPerSecondPerKt;

        Assert.True(seconds > 300.0 / (15.0 * FtPerSecondPerKt), $"{seconds:F2} s is no slower than holding 15 kt");
        Assert.Equal(1.4 + ((300.0 - brakeFt) / (8.0 * FtPerSecondPerKt)), seconds, 6);
    }

    [Fact]
    public void TaxiSecondsToCover_PathEndsBeforeTheCommandedSpeed_SolvesTheQuadratic()
    {
        // From rest toward 20 kt at 1 kt/s the speed is reached after 169 ft; a 50 ft path ends first: d = a·t²/2.
        Assert.Equal(Math.Sqrt(2.0 * 50.0 / FtPerSecondPerKt), OccupiedRunwayGoAround.TaxiSecondsToCover(50.0, 0.0, 20.0, 1.0, 5.0), 6);

        // Braking from 15 kt toward 8 kt at 5 kt/s takes 27 ft; a 10 ft path ends first, between the two speeds' times.
        double braking = OccupiedRunwayGoAround.TaxiSecondsToCover(10.0, 15.0, 8.0, 1.0, 5.0);
        double v0 = 15.0 * FtPerSecondPerKt;
        double a = -5.0 * FtPerSecondPerKt;
        Assert.Equal((Math.Sqrt((v0 * v0) + (2.0 * a * 10.0)) - v0) / a, braking, 6);
        Assert.InRange(braking, 10.0 / v0, 10.0 / (8.0 * FtPerSecondPerKt));
    }

    [Fact]
    public void HeldCrossing_GoesAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        AircraftState crossing = MidCrossing(oak.Layout, oak.Runway, oak.Bar);
        crossing.Ground.Hold = HoldDirective.HoldPosition;

        Assert.True(GoesAroundAtOak(oak.Runway, oak.Layout, crossing, "B738", out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(crossing the runway", StringComparison.Ordinal));
    }

    [Fact]
    public void ExitingArrivalMovingUnrestricted_TailInside_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        AircraftState exiting = RunwayOccupancyTests.SquareToTheMarking(oak.Runway, oak.Bar, "B738", facingRunway: false, 20.0, alongFt: 0);
        exiting.IndicatedAirspeed = 10;
        exiting.Phases = new PhaseList { AssignedRunway = oak.Runway };
        exiting.Phases.Add(Helpers.ExitPhaseFixture.ExitOffTheCentreline(oak.Runway));
        exiting.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, exiting, "B738", out _));
    }

    /// <summary>
    /// A landed <paramref name="type"/> at <paramref name="position"/> on its exit onto <paramref name="oak"/>'s bar, off the centreline.
    /// </summary>
    private static AircraftState TurningOffOnto(
        (AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) oak,
        LatLon position,
        TrueHeading heading,
        double groundSpeedKts,
        string type,
        bool stopTailInsideLine,
        List<int>? exitPathNodeIds
    )
    {
        var exiting = new AircraftState
        {
            Callsign = "EXIT1",
            AircraftType = type,
            Position = position,
            TrueHeading = heading,
            TrueTrack = heading,
            Altitude = oak.Runway.ElevationFt,
            IndicatedAirspeed = groundSpeedKts,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = oak.Runway },
        };
        exiting.Phases.Add(
            RunwayExitPhase.FromSnapshot(
                new RunwayExitPhaseDto
                {
                    Status = (int)PhaseStatus.Active,
                    ElapsedSeconds = 20,
                    ExitNodeId = oak.Bar.Id,
                    ReachedExitNode = false,
                    ExitSpeed = groundSpeedKts,
                    TimeSinceLastLog = 0,
                    RunwayHeadingDeg = oak.Runway.TrueHeading.Degrees,
                    ExitStateValue = (int)RunwayExitPhase.ExitState.FollowingExitPath,
                    StopTailInsideLine = stopTailInsideLine,
                    ExitWaypointNodeIds = exitPathNodeIds,
                },
                oak.Layout
            )
        );
        exiting.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return exiting;
    }

    [Fact]
    public void TurningOffLeaderReachingTheBarBeforeTheThreshold_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A landed B738 5 ft off the centreline abeam F, 5 degrees into its 90-degree turn-off at 20 kt: its tail closes on the runway
        // edge too slowly to pass it before the threshold, but its rollout along the exit reaches the bar first, so it is clear.
        LatLon foot = GeoMath
            .FootOfPerpendicular(oak.Bar.Position, new LatLon(oak.Runway.Lat1, oak.Runway.Lon1), new LatLon(oak.Runway.Lat2, oak.Runway.Lon2))
            .Foot;
        var towardBar = new TrueHeading(GeoMath.BearingTo(foot, oak.Bar.Position));
        double runwayDeg = oak.Runway.TrueHeading.Degrees;
        double turnDeg = (oak.Runway.TrueHeading.SignedAngleTo(towardBar) > 0.0) ? 5.0 : -5.0;
        AircraftState exiting = TurningOffOnto(
            (oak.Layout, oak.Runway, oak.Bar),
            GeoMath.ProjectPoint(foot, towardBar, 5.0 / GeoMath.FeetPerNm),
            new TrueHeading(runwayDeg + turnDeg),
            groundSpeedKts: 20,
            type: "B738",
            stopTailInsideLine: false,
            exitPathNodeIds: null
        );
        AircraftState arrival = ArrivalOnFinal(oak.Runway, "B738", 0.48, BelowTheCommitHeightAglFt, verticalSpeedFpm: -600);
        double seconds = RunwayOccupancy.SecondsToLandingThreshold(arrival, oak.Runway, oak.Layout);
        SameRunwayArrivalProtection.LeaderRollout rollout = Assert.NotNull(SameRunwayArrivalProtection.TryBuildRollout(exiting, 0.0));
        double rolloutSeconds = SameRunwayArrivalProtection.SecondsToRunwayClear(rollout);

        Assert.True(seconds <= OccupiedRunwayGoAround.DecisionWindowSeconds, $"threshold in {seconds:F1} s");
        Assert.True(rolloutSeconds <= seconds, $"rollout clear in {rolloutSeconds:F1} s, threshold in {seconds:F1} s");
        Assert.False(GoesAroundWith((oak.Runway, oak.Layout), exiting, arrival));
    }

    [Fact]
    public void ExitingLeaderCommandedToStop_TailPastTheEdge_IsNotARunwayUser_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // A landed B738 on its exit onto F, commanded to a stop with its tail 10 ft past the 75 ft runway's edge: off the pavement,
        // moving, with no hold, yield or route stop, so the classifier does not count it as a runway user at all (a classifier pin).
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        double edgeFt = oak.Runway.WidthFt / 2.0;
        AircraftState placed = RunwayOccupancyTests.SquareToTheRunway(
            oak.Runway,
            oak.Bar,
            "B738",
            facingRunway: false,
            barFt - (edgeFt + 10.0),
            alongFt: 0
        );
        AircraftState exiting = TurningOffOnto(
            (oak.Layout, oak.Runway, oak.Bar),
            placed.Position,
            placed.TrueHeading,
            groundSpeedKts: 10,
            type: "B738",
            stopTailInsideLine: false,
            exitPathNodeIds: null
        );
        exiting.Targets.TargetSpeed = 0;

        Assert.Null(RunwayOccupancy.Classify(exiting, oak.Runway, oak.Layout));
        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), exiting, PastTheCommitPointNm, out _));
    }

    [Fact]
    public void StopperBetweenTheStandoffAndThePaint_IsFouling_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28R", "P") is not { } oak)
        {
            return;
        }

        // OAK 28R's P paint sits well beyond S: a B738 held with its mains between S and the paint is past the marking it holds
        // at, but every part of it is past the runway edge, so it is the controller's advisory, never a go-around.
        GroundRunway ground = oak.Layout.Runways.Single(r => r.Id.Overlaps(oak.Runway.Id));
        double standoffFt = Assert.IsType<double>(ground.HoldShortStandoffFt);
        double paintFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        Assert.True(paintFt > standoffFt + 10.0, $"OAK 28R P bar at {paintFt:F1} ft, S {standoffFt:F1} ft");

        double mainsFt = (standoffFt + paintFt) / 2.0;
        double nosePastFt = paintFt - mainsFt + (AircraftLength.ResolveFt("B738") / 2.0);
        AircraftState stopper = Held(RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "B738", facingRunway: true, nosePastFt, alongFt: 0));

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(stopper, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, stopper, "B738", out _));
    }

    [Fact]
    public void NoseWithinTheToleranceOfThePaint_IsNotFouling()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28R", "P") is not { } oak)
        {
            return;
        }

        AircraftState held = HeldFouler(oak.Runway, oak.Bar, nosePastFt: RunwayOccupancy.HoldLineFoulToleranceFt - 1.0);

        Assert.NotEqual(RunwayUseKind.Fouling, RunwayOccupancy.Classify(held, oak.Runway, oak.Layout)?.Kind);
    }

    [Fact]
    public void FarSideCrosserHeldPastTheEdge_IsJudgedAgainstItsTargetBar_NoGoAround()
    {
        if ((new TestAirportGroundData().GetLayout("OAK") is not { } real) || (NavigationDatabase.Instance.GetRunway("OAK", "28R") is not { } runway))
        {
            return;
        }

        // A crosser held past 28R's far edge, its tail 145 ft out, inside the line of its target, a far-side bar at S. Its main
        // gear stands on the short bar's taxiway (moved in to 160 ft), so the nearest same-side bar is the short one. The crosser is
        // judged fouling against its target, but every part of it is past the edge, so the hold short of its
        // line does not matter: it is clear of the runway.
        AirportGroundLayout layout = LayoutCloner.DeepClone(real);
        GroundNode shortBar = ShortBar(layout, runway, ShortBarFt);
        bool shortSide = RunwayHoldBars.IsRightOfCentreline(runway, shortBar.Position);
        GroundNode target = AbeamBars(layout, runway)
            .Where(b => (b.Id != shortBar.Id) && (RunwayHoldBars.IsRightOfCentreline(runway, b.Position) == shortSide))
            .OrderBy(b => SquarenessDeg(runway, b))
            .First();
        GroundNode approach = AbeamBars(layout, runway).First(b => RunwayHoldBars.IsRightOfCentreline(runway, b.Position) != shortSide);
        AircraftState crosser = RunwayOccupancyTests.SquareToTheRunway(runway, shortBar, "B738", facingRunway: false, ShortBarFt - 145.0, alongFt: 0);
        crosser.Phases = new PhaseList { AssignedRunway = runway };
        crosser.Phases.Add(new CrossingRunwayPhase(approach.Id, target.Id, "28R"));
        crosser.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        crosser.Ground.Hold = HoldDirective.HoldPosition;

        Assert.Same(shortBar, RunwayHoldBars.NearestSameSideBar(layout, runway, crosser.Position));
        Assert.Same(target, RunwayOccupancy.FoulingBarOf(crosser, runway, layout));
        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(crosser, runway, layout)?.Kind);
        Assert.False(GoesAroundAtOak(runway, layout, crosser, "B738", out _));
    }

    private const double ShortBarFt = 160.0;

    /// <summary>A B738 held on a taxi where <paramref name="fouler"/> stands.</summary>
    private static AircraftState Held(AircraftState fouler)
    {
        fouler.Phases = new PhaseList();
        fouler.Phases.Add(new TaxiingPhase());
        fouler.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        fouler.Ground.Hold = HoldDirective.HoldPosition;
        return fouler;
    }

    /// <summary>The bars of <paramref name="runway"/> abeam its pavement (foot of perpendicular not off either end).</summary>
    private static IEnumerable<GroundNode> AbeamBars(AirportGroundLayout layout, RunwayInfo runway)
    {
        var end1 = new LatLon(runway.Lat1, runway.Lon1);
        var end2 = new LatLon(runway.Lat2, runway.Lon2);
        return RunwayHoldBars.RunwayBars(layout, runway).Where(b => !GeoMath.FootOfPerpendicular(b.Position, end1, end2).Clamped);
    }

    /// <summary>How far (deg) the taxiway axis at <paramref name="bar"/> is from square to <paramref name="runway"/>.</summary>
    private static double SquarenessDeg(RunwayInfo runway, GroundNode bar)
    {
        double offDeg = Math.Abs(GeoMath.SignedBearingDifference(RunwayHoldBars.TaxiwayAxisBearingDeg(runway, bar), runway.TrueHeading.Degrees));
        return Math.Abs(90.0 - offDeg);
    }

    /// <summary>
    /// The abeam bar of <paramref name="runway"/> on the taxiway most nearly square to it, moved in along the perpendicular to
    /// <paramref name="distanceFt"/> from the centreline, on its own side, before any query reads its marking.
    /// </summary>
    private static GroundNode ShortBar(AirportGroundLayout layout, RunwayInfo runway, double distanceFt)
    {
        GroundNode bar = AbeamBars(layout, runway).OrderBy(b => SquarenessDeg(runway, b)).First();
        LatLon foot = GeoMath.FootOfPerpendicular(bar.Position, new LatLon(runway.Lat1, runway.Lon1), new LatLon(runway.Lat2, runway.Lon2)).Foot;
        // Relocate leaves the bar's edge lengths stale, harmless here: these tests read geometry only, never route along them.
        bar.Relocate(GeoMath.ProjectPoint(foot, new TrueHeading(GeoMath.BearingTo(foot, bar.Position)), distanceFt / GeoMath.FeetPerNm));
        return bar;
    }

    [Fact]
    public void TurningOffLeaderEveryPartPastTheEdgeOfAWideRunway_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // Row 2b: a landed C172 turning off 28L (150 ft wide) at 3 kt, its main gear 95 ft from the centreline and its tail and
        // wingtips past the 75 ft edge, with nothing stopping it short of the hold line: clear of the runway (AIM 4-3-21.b), so a
        // B738 below the commit height lands.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        double tailFt = 95.0 - (AircraftBody.Of("C172").LengthFt / 2.0);
        AircraftState placed = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "C172", facingRunway: false, barFt - tailFt, alongFt: 0);
        AircraftState exiting = TurningOffOnto(
            oak,
            placed.Position,
            placed.TrueHeading,
            groundSpeedKts: 3,
            type: "C172",
            stopTailInsideLine: false,
            exitPathNodeIds: null
        );
        exiting.Targets.TargetSpeed = 3;

        Assert.True(tailFt > (oak.Runway.WidthFt / 2.0), $"tail {tailFt:F0} ft from the centreline");
        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), exiting, 0.3, out _));
    }

    [Fact]
    public void LandedLeaderMovingOffPastTheEdge_NothingStoppingIt_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "33", "F") is not { } oak)
        {
            return;
        }

        // Row 3, a characterization pin: a landed B738 taxiing off 33 at 10 kt with its tail 10 ft past the edge, no hold, yield or
        // route stop short of the hold line. It is clear of the runway now (AIM 4-3-21.b), so the arrival lands.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState placed = RunwayOccupancyTests.SquareToTheRunway(
            oak.Runway,
            oak.Bar,
            "B738",
            facingRunway: false,
            barFt - ((oak.Runway.WidthFt / 2.0) + 10.0),
            alongFt: 0
        );
        AircraftState exiting = TurningOffOnto(
            (oak.Layout, oak.Runway, oak.Bar),
            placed.Position,
            placed.TrueHeading,
            groundSpeedKts: 10,
            type: "B738",
            stopTailInsideLine: false,
            exitPathNodeIds: null
        );

        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), exiting, PastTheCommitPointNm, out _));
    }

    [Fact]
    public void MovingCrosserTailPastTheFarEdgeBeforeTheThreshold_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // Row 4: a B738 crossing 28L (150 ft wide) at 15 kt with its main gear 60 ft past the centreline. Its tail passes the far
        // edge before the arrival's threshold (3-7-2.g.2(a), judged by the edge rule), though not 150 ft out, so the arrival lands.
        double halfLengthFt = AircraftBody.Of("B738").LengthFt / 2.0;
        AircraftState crossing = CrossingAt(oak.Layout, oak.Runway, oak.Bar, noseBeyondCentrelineFt: 60.0 + halfLengthFt);
        double ftPerSecond = 15.0 * FtPerSecondPerKt;
        double edgeSeconds = ((oak.Runway.WidthFt / 2.0) + halfLengthFt - 60.0) / ftPerSecond;
        double bandSeconds = (150.0 + halfLengthFt - 60.0) / ftPerSecond;
        AircraftState arrival = ArrivalOnFinal(oak.Runway, "B738", 0.165, BelowTheCommitHeightAglFt, verticalSpeedFpm: -600);
        double seconds = RunwayOccupancy.SecondsToLandingThreshold(arrival, oak.Runway, oak.Layout);

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(crossing, oak.Runway, oak.Layout)?.Kind);
        Assert.InRange(seconds, edgeSeconds + 0.5, bandSeconds - 0.5);
        Assert.False(GoesAroundWith((oak.Runway, oak.Layout), crossing, arrival));
    }

    [Fact]
    public void ProjectedLeaderNotClear_WatchedFourteenSecondsOutAt250Ft_GoesAroundBelowTheCommitHeight()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A Category III leader rolling out 5,000 ft down OAK 28L at 60 kt has no landmark exception and no exit to be judged clear
        // by. About 14 s out at 250 ft the pilot keeps watching it; at the same distance 100 ft above the runway it goes around.
        AircraftState high = ArrivalSecondsFromTheLandingThreshold((oak.Runway, oak.Layout), 14.0, 250);
        AircraftState low = ArrivalSecondsFromTheLandingThreshold((oak.Runway, oak.Layout), 14.0, 100);

        Assert.InRange(RunwayOccupancy.SecondsToLandingThreshold(high, oak.Runway, oak.Layout), 12.0, 15.0);
        Assert.False(Triggers((oak.Runway, oak.Layout), high, RollingOutOn28L(oak.Runway, oak.Layout)));
        Assert.True(Triggers((oak.Runway, oak.Layout), low, RollingOutOn28L(oak.Runway, oak.Layout)));
    }

    /// <summary>A B738 rolling out at 60 kt 5,000 ft past <paramref name="runway"/>'s landing threshold, in its landing phase.</summary>
    private static AircraftState RollingOutOn28L(RunwayInfo runway, AirportGroundLayout layout)
    {
        double displacementFt = LandingThreshold.DisplacementFt(runway, layout);
        return OnRunwayIn(runway, "B738", displacementFt + 5000.0, 60, new LandingPhase());
    }

    [Fact]
    public void ProjectedLeaderNotClear_ArrivalHighOverTheThreshold_GoesAroundOnTheLastTick()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // An arrival still 200 ft up 2 s from OAK 28L's threshold never reaches the commit height before it: it keeps watching the
        // rolling leader until the threshold is less than one tick away, then goes around.
        AircraftState twoSeconds = ArrivalSecondsFromTheLandingThreshold((oak.Runway, oak.Layout), 2.0, 200);
        AircraftState lastTick = ArrivalSecondsFromTheLandingThreshold((oak.Runway, oak.Layout), 0.8, 200);

        Assert.InRange(RunwayOccupancy.SecondsToLandingThreshold(twoSeconds, oak.Runway, oak.Layout), 1.5, 2.5);
        Assert.InRange(RunwayOccupancy.SecondsToLandingThreshold(lastTick, oak.Runway, oak.Layout), 0.1, 1.0);
        Assert.False(Triggers((oak.Runway, oak.Layout), twoSeconds, RollingOutOn28L(oak.Runway, oak.Layout)));
        Assert.True(Triggers((oak.Runway, oak.Layout), lastTick, RollingOutOn28L(oak.Runway, oak.Layout)));
    }

    [Fact]
    public void FindBlockingOccupant_DepartureRollingAcrossFromAnIntersectingRunway_PassedAtTheFarEdge()
    {
        // Row 13: a B738 rolling on SFO 1R at 20 kt across 28L's centreline. 3-10-4.a.1's "passed the intersection" is judged at
        // 28L's far edge: with the arrival's threshold after its tail passes that edge, though before it would be 150 ft out, it
        // has passed.
        (RunwayInfo sfo28L, AircraftState departure) = On1RAcross28L("B738", shortFt: 0.0, speedKts: 20, new TakeoffPhase());
        double halfLengthFt = AircraftBody.Of("B738").LengthFt / 2.0;
        double ftPerSecond = 20.0 * FtPerSecondPerKt;
        double edgeSeconds = ((sfo28L.WidthFt / 2.0) + halfLengthFt) / ftPerSecond;
        double bandSeconds = (150.0 + halfLengthFt) / ftPerSecond;

        Assert.True(bandSeconds - edgeSeconds > 1.0, $"28L is {sfo28L.WidthFt} ft wide");
        Assert.Null(BlockerOn28L(sfo28L, departure, (edgeSeconds + bandSeconds) / 2.0));
    }

    /// <summary>
    /// Gives <paramref name="aircraft"/>, facing away from <paramref name="runway"/> past <paramref name="bar"/>'s side, a taxi route
    /// along the bar's edge away from the runway that stops it <paramref name="stopAheadFt"/> ahead of where it stands.
    /// </summary>
    private static void RouteStopAhead(AircraftState aircraft, RunwayInfo runway, GroundNode bar, double stopAheadFt)
    {
        GroundNode OtherEnd(IGroundEdge edge) => (edge.Nodes[0].Id == bar.Id) ? edge.Nodes[1] : edge.Nodes[0];
        IGroundEdge away = bar.Edges.OrderByDescending(e => RunwayHoldBars.CentrelineFt(runway, OtherEnd(e).Position)).First();
        LatLon stop = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, stopAheadFt / GeoMath.FeetPerNm);
        aircraft.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments =
            [
                new TaxiRouteSegment
                {
                    Edge = new DirectionalEdge
                    {
                        Edge = away,
                        FromNode = bar,
                        ToNode = OtherEnd(away),
                    },
                    TaxiwayName = "F",
                },
            ],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = OtherEnd(away).Id,
                    Reason = HoldShortReason.ExplicitHoldShort,
                    TargetName = "F",
                    Latitude = stop.Lat,
                    Longitude = stop.Lon,
                },
            ],
        };
    }

    /// <summary>
    /// A landed B738 on its exit onto OAK 28L's squarest abeam bar at 10 kt, facing away from the runway with its tail 60 ft from the
    /// centreline, routed to stop <paramref name="stopAheadFt"/> on.
    /// </summary>
    private static AircraftState LandedFoulerTailOnThePavement(
        (AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) fixture,
        double stopAheadFt
    )
    {
        // The bar on the taxiway most nearly square to the runway, so the route's stop faces the way the aircraft does.
        GroundNode squareBar = AbeamBars(fixture.Layout, fixture.Runway).OrderBy(b => SquarenessDeg(fixture.Runway, b)).First();
        (AirportGroundLayout Layout, RunwayInfo Runway, GroundNode Bar) oak = (fixture.Layout, fixture.Runway, squareBar);
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState placed = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "B738", facingRunway: false, barFt - 60.0, alongFt: 0);
        AircraftState exiting = TurningOffOnto(
            oak,
            placed.Position,
            placed.TrueHeading,
            groundSpeedKts: 10,
            type: "B738",
            stopTailInsideLine: false,
            exitPathNodeIds: null
        );
        RouteStopAhead(exiting, oak.Runway, oak.Bar, stopAheadFt);
        return exiting;
    }

    [Fact]
    public void MovingLandedFoulerTailOnThePavement_RouteCarriesItPastTheEdge_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A landed B738 leaving 28L at 10 kt with its tail 60 ft from the centreline, routed to stop 90 ft on with every part past
        // the 75 ft edge though short of the hold line: a fouler (its route stops it short of the marking), but its tail passes the
        // edge long before the arrival's threshold, so it is projected clear and the arrival lands.
        AircraftState exiting = LandedFoulerTailOnThePavement(oak, stopAheadFt: 90.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(exiting, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), exiting, PastTheCommitPointNm, out _));
    }

    [Fact]
    public void MovingLandedFoulerStoppingWithItsTailOnThePavement_GoesAroundFromThirtySeconds()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // The same leader routed to stop 10 ft on, its tail still on the pavement: it will stand on the runway, so the arrival goes
        // around from the decision window.
        AircraftState exiting = LandedFoulerTailOnThePavement(oak, stopAheadFt: 10.0);

        Assert.Equal(RunwayUseKind.Fouling, RunwayOccupancy.Classify(exiting, oak.Runway, oak.Layout)?.Kind);
        Assert.True(GoesAroundAt((oak.Runway, oak.Layout), exiting, "B738", ThirtySecondsOutNm, out AircraftState arrival));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("(landing rollout, stopping on the runway, ", StringComparison.Ordinal));
    }

    [Fact]
    public void TurningOffOntoAnExitThatStopsPastTheEdge_TailPassesTheEdgeBeforeTheThreshold_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A landed B738 turning off 28L at 10 kt, its tail 70 ft from the centreline, on an exit whose stop the phase marks as leaving
        // its tail inside the runway's line. The stop past the bar leaves every part past the 75 ft edge, so the exit is judged by
        // its tail passing the edge, 5 ft on, long before the threshold: the arrival lands.
        GroundNode OtherEnd(IGroundEdge edge) => (edge.Nodes[0].Id == oak.Bar.Id) ? edge.Nodes[1] : edge.Nodes[0];
        GroundNode toward = oak.Bar.Edges.Select(OtherEnd).OrderBy(n => RunwayHoldBars.CentrelineFt(oak.Runway, n.Position)).First();
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState placed = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "B738", facingRunway: false, barFt - 70.0, alongFt: 0);
        AircraftState exiting = TurningOffOnto(
            oak,
            placed.Position,
            placed.TrueHeading,
            groundSpeedKts: 10,
            type: "B738",
            stopTailInsideLine: true,
            exitPathNodeIds: [toward.Id, oak.Bar.Id]
        );

        Assert.Equal(RunwayUseKind.OnSurface, RunwayOccupancy.Classify(exiting, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtCommitHeight((oak.Runway, oak.Layout), exiting, 0.3, out _));
    }

    [Fact]
    public void HoldingInPositionWithItsTailInsideTheLine_EveryPartPastTheEdge_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A B738 holding in position with its tail inside 28L's line (classified on the runway by its phase), the tail 80 ft from the
        // centreline: every part is past the 75 ft edge, so it is clear of the runway and the arrival lands.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState holding = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "B738", facingRunway: false, barFt - 80.0, alongFt: 0);
        holding.Phases = new PhaseList { AssignedRunway = oak.Runway };
        holding.Phases.Add(new HoldingInPositionPhase(heldShortOfRunway: null, tailInsideRunway: oak.Runway.Designator));
        holding.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        Assert.Equal(RunwayUseKind.OnSurface, RunwayOccupancy.Classify(holding, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, holding, "B738", out _));
    }

    [Fact]
    public void CrossingByPositionWithNoCrossingPhase_EveryPartPastTheEdge_NoGoAround()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A C172 taxiing off 28L at 5 kt, its main gear within the pavement's half-width plus slack (so classified a crossing by
        // position) but its tail 77 ft from the centreline: every part is past the 75 ft edge, so it is clear and the arrival lands.
        double barFt = RunwayHoldBars.CentrelineFt(oak.Runway, oak.Bar.Position);
        AircraftState taxiing = RunwayOccupancyTests.SquareToTheRunway(oak.Runway, oak.Bar, "C172", facingRunway: false, barFt - 77.0, alongFt: 0);
        taxiing.IndicatedAirspeed = 5;
        taxiing.Phases = new PhaseList();
        taxiing.Phases.Add(new TaxiingPhase());
        taxiing.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        Assert.Equal(RunwayUseKind.Crossing, RunwayOccupancy.Classify(taxiing, oak.Runway, oak.Layout)?.Kind);
        Assert.False(GoesAroundAtOak(oak.Runway, oak.Layout, taxiing, "B738", out _));
    }

    [Fact]
    public void HeldAfterExitInsideTheHoldingDistance_KeepsTheLandmarkException()
    {
        // Held after its exit at a bar inside the runway's holding distance, a landed C172 is still on the runway (OnSurface), but
        // it landed here: 3-10-3.a.1's 3,000 ft (Category I behind Category I) applies to it, not "no exception at any distance".
        static AircraftState HeldAfterExit(double alongFt) =>
            Occupant(
                "C172",
                OnRunway(alongFt),
                0,
                HoldingAfterExitPhase.FromSnapshot(
                    new HoldingAfterExitPhaseDto
                    {
                        Status = (int)PhaseStatus.Active,
                        ElapsedSeconds = 10,
                        RunwayId = Runway.Designator,
                        StoppedInsideHoldingDistance = true,
                    }
                ),
                onGround: true
            );

        AircraftState beyond = HeldAfterExit(3500);
        AircraftState inside = HeldAfterExit(2000);

        Assert.Equal(RunwayUseKind.OnSurface, RunwayOccupancy.Classify(beyond, Runway, layout: null)?.Kind);
        Assert.False(GoesAround(Arrival("C172", 0.4, 120), beyond, setting: true));
        Assert.True(GoesAround(Arrival("C172", 0.4, 120), inside, setting: true));
    }

    [Fact]
    public void SettingOff_NoGoAround()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: false));
    }

    [Fact]
    public void ForcedLanding_NoGoAround()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        arrival.Phases!.ForceLanding = true;
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void ArrivalStillOutsideThirtySeconds_NoGoAround()
    {
        AircraftState arrival = Arrival("B738", 2.0, 600);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void BelowThresholdCrossingHeight_NoGoAround()
    {
        // Under 50 ft AGL the aircraft is landing; there is no balked landing from the flare for traffic.
        AircraftState arrival = Arrival("B738", 0.1, 30);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void HelicopterArrival_NoGoAround()
    {
        AircraftState arrival = Arrival("EC35", 0.4, 120);
        AircraftState occupant = Occupant("B738", OnRunway(300), 0, new LinedUpAndWaitingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LandedCategoryIAheadBeyondLandmark_NoGoAround()
    {
        // §3-10-3.a.1: a Category I arrival may cross the threshold with a landed Category I still
        // rolling 3,000 ft down the runway.
        AircraftState arrival = Arrival("C172", 0.4, 120);
        AircraftState occupant = Occupant("C172", OnRunway(3500), 40, new LandingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LandedCategoryIAheadInsideLandmark_ProjectedToThresholdCrossing()
    {
        // §3-10-3 is judged when the arrival crosses the threshold: a rollout still moving at 40 kt
        // 2,000 ft down the runway will be past 3,000 ft by then; one that has stopped there will not.
        AircraftState rolling = Arrival("C172", 0.4, 120);
        AircraftState rollingOccupant = Occupant("C172", OnRunway(2000), 40, new LandingPhase(), onGround: true);
        AircraftState stopped = Arrival("C172", 0.4, 120);
        AircraftState stoppedOccupant = Occupant("C172", OnRunway(2000), 0, new LandingPhase(), onGround: true);

        Assert.False(GoesAround(rolling, rollingOccupant, setting: true));
        Assert.True(GoesAround(stopped, stoppedOccupant, setting: true));
    }

    [Fact]
    public void StopAndGoStoppedBeyondLandmark_GoesAround()
    {
        // 7110.65 3-8-2 makes a stop-and-go a departure from its complete stop; YAAT classifies it at liftoff as a
        // simplification and judges its ground interval by §3-10-3.a.2, so it earns no §3-10-3.a.1 landed-distance credit
        // 3,500 ft down. Stopped before its second roll it does not meet a.2, so it blocks.
        AircraftState arrival = Arrival("C172", 0.4, 120);
        var stopped = StopAndGoPhase.FromSnapshot(
            new StopAndGoPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 20,
                FieldElevation = Runway.ElevationFt,
                RunwayHeadingDeg = Runway.TrueHeading.Degrees,
                ThresholdLat = Runway.ThresholdLatitude,
                ThresholdLon = Runway.ThresholdLongitude,
                PauseDuration = 5,
                PauseElapsed = 1,
                Stopped = true,
                Reaccelerating = false,
                Airborne = false,
                GoTriggered = false,
            }
        );
        AircraftState occupant = Occupant("C172", OnRunway(3500), 0, stopped, onGround: true);

        Assert.True(stopped.HasStopped);
        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void BrakingStopAndGo_IsJudgedByTheLandedRule()
    {
        // 7110.65 3-8-2: a stop-and-go is an arrival until it makes a complete stop, so while it is still braking it is a landed
        // aircraft judged by §3-10-3.a.1: a Category I braking 3,500 ft down is past the 3,000 ft landmark for a Category I
        // arrival; one braking 1,000 ft down will not be past it, nor clear of the runway, when the arrival crosses.
        AircraftState beyond = Arrival("C172", 0.4, 120);
        AircraftState beyondOccupant = Occupant("C172", OnRunway(3500), 30, new StopAndGoPhase(), onGround: true);
        AircraftState inside = Arrival("C172", 0.4, 120);
        AircraftState insideOccupant = Occupant("C172", OnRunway(1000), 20, new StopAndGoPhase(), onGround: true);
        insideOccupant.Targets.TargetSpeed = 0;

        Assert.False(GoesAround(beyond, beyondOccupant, setting: true));
        Assert.True(GoesAround(inside, insideOccupant, setting: true));
        Assert.Contains(
            inside.PendingWarnings,
            w => w.Contains("OCC1 on 28 (landing rollout, stopping on the runway, 1,000 ft down", StringComparison.Ordinal)
        );
    }

    /// <summary>A touch-and-go that has lifted off, climbing out over the runway <paramref name="alongFt"/> down it.</summary>
    private static AircraftState AirborneTouchAndGo(string type, double alongFt, double groundSpeedKts)
    {
        AircraftState occupant = Occupant(type, OnRunway(alongFt), groundSpeedKts, LiftedOffOptionPhases.TouchAndGo(Runway), onGround: false);
        occupant.Altitude = ElevationFt + 150;
        occupant.VerticalSpeed = 1500;
        return occupant;
    }

    [Fact]
    public void AirborneTouchAndGoPastTheDepartureDistance_NoGoAround()
    {
        // 7110.65 3-8-2: once airborne a touch-and-go is a departure, so §3-10-3.a.2 protects the arrival behind it —
        // airborne and 6,000 ft down (Category III) when the arrival crosses the threshold. Judged as a landed occupant
        // instead, a Category III pair has no landmark exception and the arrival would go around.
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = AirborneTouchAndGo("B738", 5000, 150);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void AirborneTouchAndGoShortOfTheDepartureDistance_GoesAroundAsADeparture()
    {
        // 12.5 s out, below the 100 ft commit height for a moving departure. Airborne but projected short of 6,000 ft and of the
        // runway end at the threshold crossing: §3-10-3.a.2 is not met.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = AirborneTouchAndGo("B738", 1500, 130);

        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("OCC1 on 28 (departing, 1,500 ft down)", StringComparison.Ordinal));
    }

    [Fact]
    public void AirborneTouchAndGoShortOfTheDepartureDistance_WatchedUntilTheCommitPoint()
    {
        // The same climbing touch-and-go with the arrival about 25 s out: a moving departure blocks only by its projection, so the
        // pilot keeps watching it down to the 100 ft commit height instead of going around from the 30 s decision window.
        AircraftState arrival = Arrival("B738", 0.9, 250);
        // At 100 kt it is projected 5,700 ft down at the crossing, short of the 6,000 ft a.2 asks of a Category III pair.
        AircraftState occupant = AirborneTouchAndGo("B738", 1500, 100);

        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [occupant],
            arrival,
            Runway,
            layout: null,
            secondsToThreshold: 25.0
        );
        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LowApproachPastTheThresholdShortOfTheDepartureDistance_GoesAroundAsADeparture()
    {
        // A low approach is a departure once it crosses the landing threshold, so §3-10-3.a.2 protects the arrival behind
        // it; projected short of 6,000 ft and of the runway end at the arrival's threshold crossing, it is not met.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("B738", OnRunway(1500), 130, new LowApproachPhase(), onGround: false);
        occupant.Altitude = ElevationFt + 150;
        occupant.VerticalSpeed = 1500;

        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("OCC1 on 28 (departing, 1,500 ft down)", StringComparison.Ordinal));
    }

    [Fact]
    public void TouchAndGoStillRollingBeyondLandmark_GoesAround()
    {
        // 7110.65 3-8-2 makes a touch-and-go a departure from touchdown; YAAT classifies it at liftoff as a simplification
        // and judges its ground interval by §3-10-3.a.2, so it earns no §3-10-3.a.1 landed credit however far down it is.
        // It will not be flying by the threshold crossing, so a.2 is not met and it blocks as a departure. It re-accelerates
        // from the speed it carries, so it is barely rolling: at 5 kt it is still short of Vr 60 when the arrival, 14.4 s out
        // (below the 100 ft commit height), crosses.
        AircraftState arrival = Arrival("C172", 0.28, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("C172", OnRunway(3500), 5, new TouchAndGoPhase(), onGround: true);

        Assert.False(SameRunwaySeparation.WillBeFlying(occupant, 20.0));
        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("OCC1 on 28 (departing, 3,500 ft down)", StringComparison.Ordinal));
    }

    [Fact]
    public void TouchAndGoRollingProjectedAirbornePastTheLandmark_NoGoAround()
    {
        // The ground interval of a touch-and-go is judged by §3-10-3.a.2: rolling 1,000 ft down at 50 kt, it will be flying
        // and past 3,000 ft (Category I pair) when the arrival, about 28 s out, crosses the threshold.
        AircraftState arrival = Arrival("C172", 0.55, 150);
        AircraftState occupant = Occupant("C172", OnRunway(1000), 50, new TouchAndGoPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void TouchAndGoAheadB738_ArrivalThirtySecondsOut_ProjectsAirbornePastTheLandmark_NoGoAround()
    {
        // A touch-and-go re-accelerates from the speed it carries off its rollout dwell, not from a standstill: a B738 just
        // touched down 1,500 ft down SFO 28R slows to about 130 kt over its 10 s dwell and reaches Vr about 5 s later, so it is
        // flying and well past 6,000 ft (Category III pair, §3-10-3.a.2) when the arrival, about 30 s out, crosses the threshold.
        RunwayInfo runway = Sfo28R();
        AircraftState arrival = ArrivalSecondsOut(runway, "B738", 29.5);
        AircraftState occupant = OnRunwayIn(runway, "B738", 1500, 140, TouchAndGoInItsDwell(runway, rolloutSeconds: 10, rolloutElapsed: 0));

        Assert.InRange(RunwayOccupancy.SecondsToLandingThreshold(arrival, runway, null), 25.0, OccupiedRunwayGoAround.DecisionWindowSeconds);
        Assert.False(GoesAroundOn(runway, arrival, occupant));
    }

    /// <summary>
    /// The touch-and-go projection follows the phase as the sim flies it — the rollout dwell's deceleration, then the
    /// re-acceleration ramp from the speed carried off the dwell — so the time to Vr it projects from the touchdown tick and
    /// from a mid-dwell tick is the tick the phase actually lifts off on, to within one tick.
    /// </summary>
    [Theory]
    [InlineData("B738")]
    [InlineData("AT72")]
    [InlineData("C172")]
    public void WillBeFlying_TouchAndGo_AgreesWithTheSimulatedLiftoff(string type)
    {
        AircraftCategory category = AircraftCategorization.Categorize(type);
        int midDwellTick = (int)(CategoryPerformance.TouchAndGoRolloutSeconds(category) / 2.0);
        var touchAndGo = new TouchAndGoPhase();
        AircraftState aircraft = OnRunwayIn(Runway, type, 1000, AircraftPerformance.TouchdownSpeed(type, category), touchAndGo);
        aircraft.IsOnGround = false;
        PhaseContext ctx = new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = category,
            DeltaSeconds = 1.0,
            Runway = Runway,
            FieldElevation = Runway.ElevationFt,
            Logger = NullLogger.Instance,
            ListAircraft = () => [aircraft],
        };
        aircraft.Phases!.Start(ctx);

        double projectedFromTouchdown = SecondsUntilFlying(aircraft);
        double projectedFromMidDwell = double.NaN;
        int tick = 0;
        while (aircraft.IsOnGround && (tick < 200))
        {
            if (tick == midDwellTick)
            {
                projectedFromMidDwell = tick + SecondsUntilFlying(aircraft);
            }

            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
            touchAndGo.OnTick(ctx);
            tick++;
        }

        Assert.True(touchAndGo.HasLiftedOff, $"the {type} touch-and-go never lifted off");
        Assert.InRange(projectedFromTouchdown, tick - 1.0, tick + 1.0);
        Assert.InRange(projectedFromMidDwell, tick - 1.0, tick + 1.0);
    }

    /// <summary>The first horizon, to 0.05 s, at which <see cref="SameRunwaySeparation.WillBeFlying"/> says the aircraft is flying.</summary>
    private static double SecondsUntilFlying(AircraftState aircraft)
    {
        for (int step = 0; step <= 3000; step++)
        {
            if (SameRunwaySeparation.WillBeFlying(aircraft, step * 0.05))
            {
                return step * 0.05;
            }
        }

        return double.PositiveInfinity;
    }

    private static RunwayInfo Sfo28R() => Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));

    /// <summary>
    /// A touch-and-go on the ground in its rollout dwell, <paramref name="rolloutElapsed"/> of <paramref name="rolloutSeconds"/> in.
    /// </summary>
    private static TouchAndGoPhase TouchAndGoInItsDwell(RunwayInfo runway, double rolloutSeconds, double rolloutElapsed) =>
        TouchAndGoPhase.FromSnapshot(
            new TouchAndGoPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = rolloutElapsed,
                FieldElevation = runway.ElevationFt,
                RunwayHeadingDeg = runway.TrueHeading.Degrees,
                ThresholdLat = runway.ThresholdLatitude,
                ThresholdLon = runway.ThresholdLongitude,
                RolloutDuration = rolloutSeconds,
                RolloutElapsed = rolloutElapsed,
                Reaccelerating = false,
                Airborne = false,
                RollElapsedSeconds = 0,
            }
        );

    /// <summary>
    /// An aircraft on the ground <paramref name="alongFt"/> down <paramref name="runway"/> at <paramref name="speedKts"/>,
    /// flying <paramref name="phase"/>.
    /// </summary>
    private static AircraftState OnRunwayIn(RunwayInfo runway, string type, double alongFt, double speedKts, Phase phase)
    {
        var occupant = new AircraftState
        {
            Callsign = "OCC1",
            AircraftType = type,
            Position = GeoMath.ProjectPoint(
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                runway.TrueHeading,
                alongFt / GeoMath.FeetPerNm
            ),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IndicatedAirspeed = speedKts,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        occupant.Phases.Add(phase);
        occupant.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return occupant;
    }

    /// <summary>
    /// An arrival on <paramref name="runway"/>'s final that reaches its threshold in <paramref name="seconds"/> at its own
    /// ground speed.
    /// </summary>
    private static AircraftState ArrivalSecondsOut(RunwayInfo runway, string type, double seconds)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var arrival = new AircraftState
        {
            Callsign = "ARR1",
            AircraftType = type,
            Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), 1.0),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + 320,
            IndicatedAirspeed = 130,
            VerticalSpeed = -700,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan { Departure = "KSFO", Destination = "KSFO" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        double distanceNm = arrival.GroundSpeed * seconds / 3600.0;
        arrival.Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), distanceNm);
        arrival.Altitude = runway.ElevationFt + (distanceNm * 318);
        arrival.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        return arrival;
    }

    private static bool GoesAroundOn(RunwayInfo runway, AircraftState arrival, AircraftState occupant)
    {
        PhaseContext ctx = new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = arrival,
            Targets = arrival.Targets,
            Category = AircraftCategorization.Categorize(arrival.AircraftType),
            DeltaSeconds = 1.0,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
            AutoClearedToLand = true,
            AutoGoArounds = AutoGoAroundReasonsExtensions.All,
            ListAircraft = () => [arrival, occupant],
        };
        arrival.Phases!.Start(ctx);
        arrival.Phases.CurrentPhase!.OnTick(ctx);
        return arrival.Phases.CurrentPhase is GoAroundPhase;
    }

    [Fact]
    public void StopAndGoOnItsSecondRollProjectedAirbornePastTheLandmark_NoGoAround()
    {
        // A stop-and-go on its second roll is judged by §3-10-3.a.2 the same way as a rolling touch-and-go.
        AircraftState arrival = Arrival("C172", 0.55, 150);
        var secondRoll = StopAndGoPhase.FromSnapshot(
            new StopAndGoPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 30,
                FieldElevation = Runway.ElevationFt,
                RunwayHeadingDeg = Runway.TrueHeading.Degrees,
                ThresholdLat = Runway.ThresholdLatitude,
                ThresholdLon = Runway.ThresholdLongitude,
                PauseDuration = 5,
                PauseElapsed = 5,
                Stopped = true,
                Reaccelerating = true,
                Airborne = false,
                GoTriggered = true,
                RollElapsedSeconds = 10,
            }
        );
        AircraftState occupant = Occupant("C172", OnRunway(1000), 50, secondRoll, onGround: true);

        Assert.True(secondRoll.IsTakeoffRoll);
        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void AirborneLandingFloatingPastTheLandmark_NoLandedCredit_GoesAround()
    {
        // §3-10-3.a.1 credits an aircraft that has landed: one still floating in its landing phase 3,500 ft down has not, so
        // the Category I landmark does not apply to it. It is moving, so the go-around commits below 100 ft.
        AircraftState arrival = Arrival("C172", 0.28, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("C172", OnRunway(3500), 60, new LandingPhase(), onGround: false);
        occupant.Altitude = ElevationFt + 20;

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LandedCategoryIRollingShortOfTheLandmark_ReasonNamesTheLandmark()
    {
        if (RunwayBarFixture.RunwayBar("OAK", "28L") is not { } oak)
        {
            return;
        }

        // A C172 rolling out at 10 kt 1,000 ft past OAK 28L's landing threshold, no exit to judge it clear by, behind which a C172
        // arrival below the commit height crosses about 14 s later: projected 1,240 ft down, short of the 3,000 ft a.1 landmark the
        // Category I pair was allowed, so the reason names the landmark as well as clearing the runway.
        AircraftState leader = OnRunwayIn(
            oak.Runway,
            "C172",
            LandingThreshold.DisplacementFt(oak.Runway, oak.Layout) + 1000.0,
            10,
            new LandingPhase()
        );
        AircraftState arrival = ArrivalOnFinal(oak.Runway, "C172", 0.28, BelowTheCommitHeightAglFt, verticalSpeedFpm: -600);

        Assert.True(GoesAroundWith((oak.Runway, oak.Layout), leader, arrival));
        Assert.Contains(
            arrival.PendingWarnings,
            w => w.Contains("(landing rollout, 1,000 ft down, not clear or past the landmark in ", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void ExitingOffTheCenterlineInsidePavement_UsesTheLandingLandmark()
    {
        // A light twin still inside the pavement rectangle while turning off at 5,000 ft: a.1 (4,500 ft) is met.
        AircraftState arrival = Arrival("C172", 0.4, 120);
        AircraftState occupant = Occupant("BE58", OnRunway(5000), 15, new RunwayExitPhase(), onGround: true);
        occupant.TrueHeading = new TrueHeading(250);
        occupant.TrueTrack = new TrueHeading(250);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void CategoryIIIArrivalBehindLandedAircraft_GoesAround()
    {
        // 12.5 s out, below the 100 ft commit height for a moving leader. No landmark exception when either aircraft is
        // Category III: the runway must be clear.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("B738", OnRunway(5000), 60, new LandingPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void CategoryIIIArrivalBehindLandedAircraft_StillRollingOut_WatchedUntilTheCommitPoint()
    {
        // The same rolling leader with the arrival about 25 s out: it blocks only by its projection, so the pilot keeps watching it
        // down to the 100 ft commit height instead of going around from the 30 s decision window.
        AircraftState arrival = Arrival("B738", 0.9, 250);
        AircraftState occupant = Occupant("B738", OnRunway(5000), 60, new LandingPhase(), onGround: true);

        OccupiedRunwayGoAround.BlockingOccupant? blocker = OccupiedRunwayGoAround.FindBlockingOccupant(
            [occupant],
            arrival,
            Runway,
            layout: null,
            secondsToThreshold: 25.0
        );
        Assert.NotNull(blocker);
        Assert.True(blocker.IsProjected);
        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LandedCategoryIIIWithNoResolvedExit_FailsClosedAndGoesAround()
    {
        // §3-10-3.a.1 is judged at the threshold crossing, so the occupant is asked whether it will be CLEAR of the
        // runway by then — but a rollout with no exit resolved (no ground layout, or the planner has not committed)
        // is an unknown, and an unknown must read as "not clear". Category III either side means no landmark
        // exception, so the arrival still goes around once below the 100 ft commit height.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("B738", OnRunway(5000), 90, new LandingPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    /// <summary>
    /// A <see cref="LandingPhase"/> carrying a resolved candidate exit — the only shape
    /// <c>SameRunwayArrivalProtection.TryBuildRollout</c> can predict a vacate from, and the one every other test here
    /// lacks because none of them builds a ground layout. Restored through the phase's own snapshot path rather than
    /// reaching into its state: a two-node layout (branch point on the centerline, hold-short node
    /// <paramref name="holdShortOffsetFt"/> off to the side) and those node ids in the DTO.
    /// </summary>
    private static LandingPhase RollingOutToExit(double branchAlongFt, double holdShortOffsetFt, double turnOffSpeedKts)
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var branch = new GroundNode
        {
            Id = 1,
            Position = OnRunway(branchAlongFt),
            Type = GroundNodeType.TaxiwayIntersection,
        };
        var holdShort = new GroundNode
        {
            Id = 2,
            Position = GeoMath.ProjectPoint(branch.Position, Runway.TrueHeading + 90, holdShortOffsetFt / GeoMath.FeetPerNm),
            Type = GroundNodeType.RunwayHoldShort,
        };
        layout.Nodes[branch.Id] = branch;
        layout.Nodes[holdShort.Id] = holdShort;

        var dto = new LandingPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 20.0,
            FieldElevation = ElevationFt,
            RunwayHeadingDeg = Runway.TrueHeading.Degrees,
            ThresholdLat = Threshold.Lat,
            ThresholdLon = Threshold.Lon,
            TouchedDown = true,
            CanGoAround = false,
            LahsoHoldShortDistNm = 0,
            HasLahso = false,
            StoppedForLahso = false,
            CurrentStateValue = (int)LandingPhase.State.Rollout,
            CandidateExitBranchPointId = branch.Id,
            CandidateExitHoldShortId = holdShort.Id,
            CandidateExitTaxiway = "A",
            CandidateExitTurnOffSpeed = turnOffSpeedKts,
            CandidateExitPathNodeIds = [],
        };

        return LandingPhase.FromSnapshot(dto, layout);
    }

    [Fact]
    public void LandedCategoryIIIProjectedClearOfTheRunwayInTime_NoGoAround()
    {
        // §3-10-6.a: separation may be anticipated when the positions say it will exist at the threshold crossing.
        // The arrival is 16.5 s out. The occupant is 74 kt at 5,000 ft with its exit 300 ft ahead: braking to the
        // 20 kt turn-off it covers that at the 47 kt mean (3.8 s), then 200 ft of exit plus its tail across the bar
        // at 20 kt (7.8 s) — clear in ~12 s, inside the crossing. Category III either side, so nothing but the
        // vacate prediction can save it. Below the 100 ft commit height, so a failing prediction would commit the go-around.
        AircraftState arrival = Arrival("B738", 0.6, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant(
            "B738",
            OnRunway(5000),
            74,
            RollingOutToExit(branchAlongFt: 5300, holdShortOffsetFt: 200, turnOffSpeedKts: 20),
            onGround: true
        );

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void LandedCategoryIIIStillOnTheRunwayAtTheCrossing_GoesAround()
    {
        // Same occupant with its exit 1,000 ft ahead instead of 300: 12.6 s of rollout at the 47 kt braking mean plus
        // 7.8 s of exit and tail clearance is ~20 s, past the arrival's 12.5 s crossing. Flying that rollout at the
        // leader's present 74 kt (8.0 s) or stopping "clear" at the hold-short bar instead of a fuselage past it
        // (5.9 s) both report it clear in time — this arm is what catches either regressing.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant(
            "B738",
            OnRunway(5000),
            74,
            RollingOutToExit(branchAlongFt: 6000, holdShortOffsetFt: 200, turnOffSpeedKts: 20),
            onGround: true
        );

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void GoAround_TerminalEntryNamesTheBlockerAndWhy()
    {
        // The pilot's transmission stays generic (a pilot does not read out the blocker's callsign); the instructor
        // gets a separate terminal line saying which aircraft it was and what it was doing.
        AircraftState arrival = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState occupant = Occupant("B738", OnRunway(5000), 60, new LandingPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(
            arrival.PendingWarnings,
            w => w.Contains("ARR1 go-around: OCC1 on 28 (landing rollout, 5,000 ft down, not clear in ", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(
            arrival.PendingWarnings,
            w => w.Contains("OCC1", StringComparison.Ordinal) && w.Contains("going around, traffic", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void CrossingOccupant_TerminalEntrySaysCrossing()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(6000), 15, new TaxiingPhase(), onGround: true);
        occupant.TrueHeading = new TrueHeading(10);
        occupant.TrueTrack = new TrueHeading(10);

        Assert.True(GoesAround(arrival, occupant, setting: true));
        Assert.Contains(arrival.PendingWarnings, w => w.Contains("crossing the runway", StringComparison.Ordinal));
    }

    [Fact]
    public void StoppedOccupantBeyondLandmark_GoesAround()
    {
        AircraftState arrival = Arrival("C172", 0.4, 120);
        AircraftState occupant = Occupant("C172", OnRunway(4000), 0, new HoldingInPositionPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void AirborneDeparture_LandmarkIs6000FtForCategoryIII()
    {
        // §3-10-3.a.2: an airborne departure need not have crossed the runway end when it is 6,000 ft
        // (either aircraft Category III) from the landing threshold — projected to the arrival's crossing.
        AircraftState near = Arrival("B738", 0.45, BelowTheCommitHeightAglFt);
        AircraftState nearOccupant = Occupant("B738", OnRunway(1000), 150, new TakeoffPhase(), onGround: false);
        nearOccupant.Altitude = ElevationFt + 100;
        AircraftState far = Arrival("B738", 0.6, 150);
        AircraftState farOccupant = Occupant("B738", OnRunway(4000), 150, new TakeoffPhase(), onGround: false);
        farOccupant.Altitude = ElevationFt + 300;

        Assert.True(GoesAround(near, nearOccupant, setting: true));
        Assert.False(GoesAround(far, farOccupant, setting: true));
    }

    [Fact]
    public void RollingDeparture_ProjectedPastTheLandmark_NoGoAround()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(5000), 100, new TakeoffPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void RejectedTakeoff_DeceleratingOnTheRunway_GoesAround()
    {
        // A live departure that aborted at 80 kt is still doing 60 kt 500 ft down the runway. Projected at constant
        // speed it would sit past the 3,000 ft landmark when the arrival crosses — but it is stopping, not flying.
        AircraftState arrival = Arrival("B738", 1.0, 250);
        AircraftState? rto = null;
        foreach ((double t, double gs) in new[] { (0.0, 80.0), (1.0, 75.0), (2.0, 70.0), (3.0, 65.0), (4.0, 60.0) })
        {
            LatLon pos = OnRunway(500);
            var sample = new LiveTrafficSample(t, pos.Lat, pos.Lon, ElevationFt, gs, Runway.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex, 4521);
            if (rto is null)
            {
                rto = LiveTrafficKinematics.CreateShadow("OCC1", "B738", sample, new AircraftFlightPlan { HasFlightPlan = true });
            }
            else
            {
                LiveTrafficKinematics.Apply(rto, sample);
            }
        }

        Assert.True(GoesAround(arrival, rto!, setting: true));
    }

    [Fact]
    public void DepartureLinedUpAndStopped_GoesAround()
    {
        // Neither landed nor departed: no exception at any distance.
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(4000), 0, new TakeoffPhase(), onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void CrossingOccupant_GoesAround()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(6000), 15, new TaxiingPhase(), onGround: true);
        occupant.TrueHeading = new TrueHeading(10);
        occupant.TrueTrack = new TrueHeading(10);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void OccupantOffThePavement_NoGoAround()
    {
        LatLon beside = GeoMath.ProjectPoint(OnRunway(2000), Runway.TrueHeading + 90, 400 / GeoMath.FeetPerNm);
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", beside, 15, new TaxiingPhase(), onGround: true);

        Assert.False(GoesAround(arrival, occupant, setting: true));
    }

    [Fact]
    public void HelicopterHoveringDownOntoTheRunwayBeyondTheLandmark_GoesAround()
    {
        // A preceding rotorcraft has no §3-10-3 exception: it has not landed (a.1) and never rolled (a.2), and the
        // landmark categories are fixed-wing classes — 4,000 ft down the runway it still blocks.
        AircraftState arrival = Arrival("C172", 0.4, 120);
        AircraftState hovering = Occupant("EC35", OnRunway(4000), 5, phase: null, onGround: false);
        hovering.Altitude = ElevationFt + 40;
        hovering.VerticalSpeed = -200;

        Assert.True(GoesAround(arrival, hovering, setting: true));
    }

    [Fact]
    public void PhaselessOccupantParkedOnThePavement_GoesAround()
    {
        AircraftState arrival = Arrival("B738", 0.6, 150);
        AircraftState occupant = Occupant("B738", OnRunway(1500), 0, phase: null, onGround: true);

        Assert.True(GoesAround(arrival, occupant, setting: true));
    }
}

using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The silent simulated tower's runway guard (YAAT-1180) on real runways: a crosser on the departure runway, an arrival
/// inside the crossing gate's final gate (3 nm or 90 s), the wake turbulence interval behind a preceding departure on the
/// same runway (7110.65 3-9-6.f), and an arrival to a runway that crosses the departure runway (3-9-8) each keep a
/// departure waiting.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerRunwayGuardTests
{
    private const string DepartureCallsign = "SWA1234";

    public SimulatedTowerRunwayGuardTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void RunwayCrossingTraffic_Waits()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        var midfield = new LatLon((runway.Lat1 + runway.Lat2) / 2, (runway.Lon1 + runway.Lon2) / 2);
        var crosser = new AircraftState
        {
            Callsign = "N152SP",
            AircraftType = "C172",
            AirportId = "OAK",
            Position = midfield,
            TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90),
            TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + 90),
            IndicatedAirspeed = 10,
            IsOnGround = true,
            Phases = new PhaseList(),
        };

        string? reason = Reason(departure, runway, [departure, crosser], 0);
        Assert.NotNull(reason);
        Assert.Contains("N152SP", reason, StringComparison.Ordinal);

        crosser.Position = GeoMath.ProjectPoint(midfield, crosser.TrueHeading, 0.3);
        Assert.Null(Reason(departure, runway, [departure, crosser], 0));
    }

    [Fact]
    public void ArrivalAtEightySeconds_Waits()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState arrival = OnFinalSecondsOut(runway, "N152SP", 80);
        Assert.True(
            RunwayOccupancy.DistanceToLandingThresholdNm(arrival, runway, null) > RunwayCrossingGate.FinalGateNm,
            "the arrival is inside 3 nm"
        );

        string? reason = Reason(departure, runway, [departure, arrival], 0);
        Assert.NotNull(reason);
        Assert.Contains("N152SP", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ArrivalAtFourNmAndOverNinetySeconds_DoesNotWait()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState arrival = OnFinal(runway, "N152SP", 4.0);
        Assert.True(
            RunwayOccupancy.SecondsToLandingThreshold(arrival, runway, null) > RunwayCrossingGate.FinalGateSeconds,
            "the arrival is inside 90 s"
        );

        Assert.Null(Reason(departure, runway, [departure, arrival], 0));
    }

    [Fact]
    public void HeavyAheadThenNarrowbody_WaitsTheWakeInterval()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        const double rollStart = 1000;
        AircraftState heavy = Climbout(runway, "BAW1", "B77W", rollStart);
        DepartureWakeInterval interval =
            RunwayDepartureSeparation.DepartureWakeIntervalFor(
                RunwayDepartureSeparation.CwtCategoryOf("B77W"),
                RunwayDepartureSeparation.CwtCategoryOf("B738"),
                sameRunwayOrParallelUnder700Ft: true
            ) ?? throw new InvalidOperationException("no wake interval for a B738 behind a B77W");

        string? reason = Reason(departure, runway, [heavy, departure], rollStart + interval.Seconds - 1);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [heavy, departure], rollStart + interval.Seconds));
    }

    [Fact]
    public void IntersectingRunwayArrivalInsideTheGate_Waits()
    {
        RunwayInfo departureRunway = Runway("SFO", "1L");
        RunwayInfo landingRunway = Runway("SFO", "28L");
        AircraftState departure = Departure(departureRunway, "B738");

        AircraftState near = OnFinal(landingRunway, "UAL1", 2.0);
        string? reason = Reason(departure, departureRunway, [departure, near], 0);
        Assert.NotNull(reason);
        Assert.Contains("UAL1", reason, StringComparison.Ordinal);

        AircraftState far = OnFinal(landingRunway, "UAL1", 6.0);
        Assert.Null(Reason(departure, departureRunway, [departure, far], 0));
    }

    /// <summary>
    /// A lander rolling out on the crossing runway itself (1L) holds a 28L departure until it has passed the intersection: only an
    /// aircraft that exited off another runway onto 1L is exempt from the crossing-runway check (YAAT-4163).
    /// </summary>
    [Fact]
    public void LandingOnCrossingRunway_RollingOutOnIt_StillHoldsTheDeparture()
    {
        RunwayInfo departureRunway = Runway("SFO", "28L");
        RunwayInfo crossingRunway = Runway("SFO", "1L");
        AircraftState departure = Departure(departureRunway, "B738");
        var lander = new AircraftState
        {
            Callsign = "UAL1",
            AircraftType = "B738",
            AirportId = "SFO",
            Position = new LatLon(crossingRunway.ThresholdLatitude, crossingRunway.ThresholdLongitude),
            TrueHeading = crossingRunway.TrueHeading,
            TrueTrack = crossingRunway.TrueHeading,
            IndicatedAirspeed = 80,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = crossingRunway },
        };
        var rollout = RunwayExitPhase.FromSnapshot(
            new RunwayExitPhaseDto
            {
                Status = (int)PhaseStatus.Active,
                ElapsedSeconds = 5,
                ReachedExitNode = false,
                ExitSpeed = 30,
                TimeSinceLastLog = 0,
                RunwayHeadingDeg = crossingRunway.TrueHeading.Degrees,
                RunwayId = crossingRunway.Designator,
                ExitStateValue = (int)RunwayExitPhase.ExitState.RollingOnCenterline,
            },
            groundLayout: null
        );
        lander.Phases.Add(rollout);

        string? reason = Reason(departure, departureRunway, [departure, lander], 0);
        Assert.NotNull(reason);
        Assert.Contains("UAL1", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void LowApproachPastTheThreshold_HoldsTheDepartureOnlyBelow400FtAgl()
    {
        // A low approach past the threshold is a departure off the runway until 400 ft AGL; above it the runway is free.
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        var lowApproach = new AircraftState
        {
            Callsign = "N74LA",
            AircraftType = "B738",
            AirportId = runway.AirportId,
            Position = GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, 0.5),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + 300,
            IndicatedAirspeed = 150,
            VerticalSpeed = 1500,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        lowApproach.Phases.Add(new LowApproachPhase());
        lowApproach.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        string? reason = Reason(departure, runway, [departure, lowApproach], 0);
        Assert.NotNull(reason);
        Assert.Contains("N74LA", reason, StringComparison.Ordinal);

        lowApproach.Altitude = runway.ElevationFt + 500;
        Assert.Null(Reason(departure, runway, [departure, lowApproach], 0));
    }

    [Fact]
    public void SecondTakeoff_TimesTheWakeFromTheNewRoll()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Climbout(runway, "BAW1", "B77W", 1000);

        string? reason = Reason(departure, runway, [heavy, departure], 1001);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);
    }

    /// <summary>A C172 owes nothing behind a B738, and two minutes behind a B752 that left before it (7110.65 3-9-6.g).</summary>
    [Fact]
    public void EarlierB752BehindALaterB738_StillHoldsTheC172()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "C172");
        AircraftState b752 = Climbout(runway, "UAL1", "B752", 0);
        AircraftState b738 = Climbout(runway, "SWA2", "B738", 60);

        string? reason = Reason(departure, runway, [b752, b738, departure], 100);
        Assert.NotNull(reason);
        Assert.Contains("UAL1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [b752, b738, departure], 120));
    }

    /// <summary>A rejected takeoff clears the aircraft's recorded use: nothing is owed behind it.</summary>
    [Fact]
    public void RejectedDeparture_OwesNoWake()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState rejected = Climbout(runway, "BAW1", "B77W", 100);
        var midfield = new LatLon((runway.Lat1 + runway.Lat2) / 2, (runway.Lon1 + runway.Lon2) / 2);
        rejected.Position = GeoMath.ProjectPoint(midfield, new TrueHeading(runway.TrueHeading.Degrees + 90), 0.3);
        rejected.Altitude = runway.ElevationFt;
        rejected.IndicatedAirspeed = 0;
        rejected.VerticalSpeed = 0;
        rejected.IsOnGround = true;
        rejected.LastRunwayUse = null;

        Assert.Null(Reason(departure, runway, [rejected, departure], 101));
    }

    /// <summary>A touch-and-go has no roll: at full length the interval runs from its liftoff (7110.65 3-9-6.f).</summary>
    [Fact]
    public void TouchAndGoAhead_TimesFromAirborne()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Climbout(runway, "BAW1", "B77W", 0);
        GroundFrame.RecordRunwayUse(heavy, runway, null, 100, null);
        double opensAt = 100 + WakeSeconds("B77W", "B738");

        string? reason = Reason(departure, runway, [heavy, departure], opensAt - 1);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [heavy, departure], opensAt));
    }

    /// <summary>OAK 28L and 28R are under 2,500 ft apart: a departure off one owes the interval behind the other's roll (7110.65 3-9-6.f).</summary>
    [Fact]
    public void ParallelHeavy_HoldsTheDeparture()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Climbout(parallel, "BAW1", "B77W", 1000);
        Assert.False(RollStart.AreApart(parallel, 0, runway, 0), "the 28L and 28R full-length starts are abeam each other");
        double opensAt = 1000 + WakeSeconds("B77W", "B738");

        string? reason = Reason(departure, runway, [heavy, departure], opensAt - 1);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [heavy, departure], opensAt));
    }

    /// <summary>Behind a departure the other way the interval runs from its liftoff, a minute longer (7110.65 3-9-6.j).</summary>
    [Fact]
    public void OppositeEndDeparture_HoldsFromItsLiftoff()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Climbout(Runway("OAK", "10L"), "BAW1", "B77W", 0);
        double opensAt = GateTiming.SecondsToAirborne("B77W", headwindKts: 0) + WakeSeconds("B77W", "B738") + DepartureWake.LongIntervalExtraSeconds;

        string? reason = Reason(departure, runway, [heavy, departure], opensAt - 1);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [heavy, departure], opensAt));
    }

    /// <summary>
    /// OAK 28L and 28R are over 700 ft apart, so a B752 owes a C172 two minutes only when the flight paths cross, and the
    /// clearance about to be given says whether they do (7110.65 3-9-6.g.2).
    /// </summary>
    [Fact]
    public void ParallelLead_IsJudgedByTheClearanceAboutToBeGiven()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "C172");
        departure.FlightPlan.FlightRules = "VFR";
        AircraftState b752 = Climbout(Runway("OAK", "28L"), "UAL1", "B752", 0);
        var straight = new TowerTakeoff(departure, runway, new IntendedDeparture(new DefaultDeparture(), null));
        TowerTakeoff across = straight with { Clearance = new IntendedDeparture(new RelativeTurnDeparture(90, TurnDirection.Left), null) };

        Assert.Null(SimulatedTowerRunwayGuard.ReasonToWait(straight, [b752, departure], null, 30));

        Assert.NotNull(SimulatedTowerRunwayGuard.ReasonToWait(across, [b752, departure], null, 30));
        Assert.NotNull(SimulatedTowerRunwayGuard.ReasonToWait(across, [b752, departure], null, 119));
        Assert.Null(SimulatedTowerRunwayGuard.ReasonToWait(across, [b752, departure], null, 120));
    }

    [Fact]
    public void LeadClearedFromTheOtherEndOfTheParallel_HoldsTheDeparture()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo opposite = Runway("OAK", "10R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Departure(opposite, "B77W");
        heavy.Callsign = "BAW1";
        heavy.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        Stand(heavy.Phases, new LinedUpAndWaitingPhase());

        string? reason = Reason(departure, runway, [heavy, departure], 0);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);
        Assert.Contains("not yet timed", reason, StringComparison.Ordinal);
    }

    /// <summary>A clearance stored while the lead taxis holds nobody until it is at its runway.</summary>
    [Fact]
    public void LeadClearedWhileTaxiing_HoldsOnlyFromItsBar()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Departure(parallel, "B77W");
        heavy.Callsign = "BAW1";
        var midfield = new LatLon((parallel.Lat1 + parallel.Lat2) / 2, (parallel.Lon1 + parallel.Lon2) / 2);
        heavy.Position = GeoMath.ProjectPoint(midfield, new TrueHeading(parallel.TrueHeading.Degrees - 90), 0.3);
        heavy.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        Stand(heavy.Phases, new TaxiingPhase());

        Assert.Null(Reason(departure, runway, [heavy, departure], 0));

        heavy.Phases.Phases.Clear();
        var bar = new HoldShortPoint
        {
            NodeId = 0,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28L",
        };
        var hold = new HoldingShortPhase(bar, HoldShortArrival.HeldShort);
        Stand(heavy.Phases, hold);
        hold.SatisfyClearance(ClearanceType.RunwayCrossing);
        heavy.Phases.DepartureClearance = null;
        var wait = new LinedUpAndWaitingPhase();
        wait.SatisfyClearance(ClearanceType.ClearedForTakeoff);
        heavy.Phases.Add(new LineUpPhase());
        heavy.Phases.Add(wait);
        heavy.Phases.Add(new TakeoffPhase());

        string? reason = Reason(departure, runway, [heavy, departure], 0);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);
        Assert.Contains("not yet timed", reason, StringComparison.Ordinal);
    }

    /// <summary>From an intersection the wait runs from the lead's liftoff, a minute longer (7110.65 3-9-7.a.3).</summary>
    [Fact]
    public void IntersectionStart_WaitsFromTheLeadsLiftoff()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        departure.Position = GeoMath.ProjectPoint(departure.Position, runway.TrueHeading, 2000 / GeoMath.FeetPerNm);
        AircraftState heavy = Climbout(runway, "BAW1", "B77W", 1000);
        double opensAt =
            1000 + GateTiming.SecondsToAirborne("B77W", headwindKts: 0) + WakeSeconds("B77W", "B738") + DepartureWake.LongIntervalExtraSeconds;

        string? reason = Reason(departure, runway, [heavy, departure], opensAt - 1);
        Assert.NotNull(reason);
        Assert.Contains("BAW1", reason, StringComparison.Ordinal);

        Assert.Null(Reason(departure, runway, [heavy, departure], opensAt));
    }

    /// <summary>Of several intervals the one that ends last is named, and one whose start is not known yet ends after any other.</summary>
    [Fact]
    public void SeveralWakes_NameTheOneThatEndsLast()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState early = Climbout(runway, "BAW1", "B77W", 0);
        AircraftState late = Climbout(runway, "BAW2", "B77W", 50);
        AircraftState opposite = Climbout(Runway("OAK", "10L"), "BAW3", "B77W", 0);
        GroundFrame.RecordRunwayUse(opposite, Runway("OAK", "10L"), 0, 40, null);
        AircraftState untimed = Climbout(Runway("OAK", "10L"), "BAW4", "B77W", 0);
        GroundFrame.RecordRunwayUse(untimed, Runway("OAK", "10L"), 0, null, null);

        Assert.Equal("wake interval behind BAW2, 70 s left (7110.65 3-9-6.f)", Reason(departure, runway, [early, late, departure], 100));
        Assert.Equal("wake interval behind BAW3, 120 s left (7110.65 3-9-6.j)", Reason(departure, runway, [late, opposite, early, departure], 100));
        Assert.Equal(
            "wake interval behind BAW4, not yet timed (7110.65 3-9-6.j)",
            Reason(departure, runway, [opposite, untimed, late, departure], 100)
        );
    }

    /// <summary>Two that end together: the first of the traffic is named.</summary>
    [Fact]
    public void WakesThatEndTogether_NameTheFirst()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState one = Climbout(runway, "BAW1", "B77W", 0);
        AircraftState two = Climbout(runway, "BAW2", "B77W", 0);

        Assert.Contains("BAW2", Reason(departure, runway, [two, one, departure], 100) ?? "", StringComparison.Ordinal);
        Assert.Contains("BAW1", Reason(departure, runway, [one, two, departure], 100) ?? "", StringComparison.Ordinal);
    }

    /// <summary>A lead cleared from the other end that would owe nothing holds nobody, where the controller AI's gate would close.</summary>
    [Fact]
    public void LightLeadClearedFromTheOtherEndOfTheParallel_HoldsNobody()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState light = Departure(Runway("OAK", "10R"), "B738");
        light.Callsign = "SWA2";
        light.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        Stand(light.Phases, new LinedUpAndWaitingPhase());

        Assert.Null(Reason(departure, runway, [light, departure], 0));
    }

    /// <summary>SFO 10R and 28R are over 700 ft apart: a B752 gone off 10R holds a C172 off 28R only when the paths cross (3-9-6.k.2).</summary>
    [Fact]
    public void OppositeParallelLead_HoldsOnlyWithCrossingPaths()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState departure = Departure(runway, "C172");
        departure.FlightPlan.FlightRules = "VFR";
        AircraftState b752 = Climbout(Runway("SFO", "10R"), "UAL1", "B752", 0);
        var straight = new TowerTakeoff(departure, runway, new IntendedDeparture(new RunwayHeadingDeparture(), null));
        TowerTakeoff across = straight with { Clearance = new IntendedDeparture(new RelativeTurnDeparture(90, TurnDirection.Left), null) };
        TowerTakeoff away = straight with { Clearance = new IntendedDeparture(new RelativeTurnDeparture(90, TurnDirection.Right), null) };

        Assert.Null(SimulatedTowerRunwayGuard.ReasonToWait(straight, [b752, departure], null, 100));
        string?[] turned =
        [
            .. new[] { across, away }.Select(takeoff => SimulatedTowerRunwayGuard.ReasonToWait(takeoff, [b752, departure], null, 100)),
        ];
        Assert.Contains("3-9-6.k", Assert.Single(turned, reason => reason is not null), StringComparison.Ordinal);
    }

    /// <summary>An aircraft still on its way to its runway with a stored clearance holds nobody, whatever it did before.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoredClearanceWhileTaxiing_HoldsNobody(bool flownBefore)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Departure(runway, "B738");
        AircraftState other = Departure(runway, "B738");
        other.Callsign = "SWA2";
        other.Position = GeoMath.ProjectPoint(other.Position, new TrueHeading(runway.TrueHeading.Degrees + 90), 0.3);
        other.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        Stand(other.Phases, new TaxiingPhase());
        if (flownBefore)
        {
            GroundFrame.RecordRunwayUse(other, runway, 0, 40, null);
        }

        Assert.Null(Reason(departure, runway, [other, departure], 500));
    }

    /// <summary>
    /// Flown off 28L, back on the ground and taxiing with a stored takeoff clearance: the departure waits out the use it made, and no
    /// longer for the takeoff to come.
    /// </summary>
    [Fact]
    public void FlownAircraftTaxiingAgain_HoldsForItsLastUseOnly()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo parallel = Runway("OAK", "28L");
        AircraftState departure = Departure(runway, "B738");
        AircraftState heavy = Departure(parallel, "B77W");
        heavy.Callsign = "BAW1";
        heavy.Position = GeoMath.ProjectPoint(heavy.Position, new TrueHeading(parallel.TrueHeading.Degrees - 90), 0.3);
        heavy.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };
        Stand(heavy.Phases, new TaxiingPhase());
        GroundFrame.RecordRunwayUse(heavy, parallel, 1000, 1040, null);
        double opensAt = 1000 + WakeSeconds("B77W", "B738");

        Assert.Equal("wake interval behind BAW1, 1 s left (7110.65 3-9-6.f)", Reason(departure, runway, [heavy, departure], opensAt - 1));
        Assert.Null(Reason(departure, runway, [heavy, departure], opensAt));
    }

    private static string? Reason(AircraftState departure, RunwayInfo runway, IReadOnlyList<AircraftState> traffic, double nowSeconds) =>
        SimulatedTowerRunwayGuard.ReasonToWait(new TowerTakeoff(departure, runway, null), traffic, null, nowSeconds);

    private static void Stand(PhaseList phases, Phase phase)
    {
        phase.Status = PhaseStatus.Active;
        phases.Add(phase);
    }

    private static double WakeSeconds(string lead, string follower) =>
        RunwayDepartureSeparation
            .DepartureWakeIntervalFor(
                RunwayDepartureSeparation.CwtCategoryOf(lead),
                RunwayDepartureSeparation.CwtCategoryOf(follower),
                sameRunwayOrParallelUnder700Ft: true
            )
            ?.Seconds
        ?? throw new InvalidOperationException($"no wake interval for a {follower} behind a {lead}");

    private static RunwayInfo Runway(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    /// <summary>The transferred departure at the runway's threshold.</summary>
    private static AircraftState Departure(RunwayInfo runway, string type) =>
        new()
        {
            Callsign = DepartureCallsign,
            AircraftType = type,
            AirportId = runway.AirportId,
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            TrueHeading = runway.TrueHeading,
            IsOnGround = true,
            Phases = new PhaseList { AssignedRunway = runway },
        };

    /// <summary>A departure off <paramref name="runway"/> climbing out three miles past its far end, its roll begun at <paramref name="rollStartSeconds"/>.</summary>
    private static AircraftState Climbout(RunwayInfo runway, string callsign, string type, double rollStartSeconds)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            AirportId = runway.AirportId,
            Position = GeoMath.ProjectPoint(new LatLon(runway.EndLatitude, runway.EndLongitude), runway.TrueHeading, 3.0),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + 3000,
            IndicatedAirspeed = 220,
            VerticalSpeed = 2500,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };
        GroundFrame.RecordRunwayUse(aircraft, runway, rollStartSeconds, rollStartSeconds + GateTiming.SecondsToAirborne(type, headwindKts: 0), null);
        return aircraft;
    }

    /// <summary>An arrival on <paramref name="runway"/>'s final that reaches its threshold in <paramref name="seconds"/> at its own ground speed.</summary>
    private static AircraftState OnFinalSecondsOut(RunwayInfo runway, string callsign, double seconds)
    {
        AircraftState probe = OnFinal(runway, callsign, 3.0);
        return OnFinal(runway, callsign, probe.GroundSpeed * seconds / 3600.0);
    }

    private static AircraftState OnFinal(RunwayInfo runway, string callsign, double distanceNm)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            AirportId = runway.AirportId,
            Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), distanceNm),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + (distanceNm * 318),
            IndicatedAirspeed = 140,
            VerticalSpeed = -700,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };
    }
}

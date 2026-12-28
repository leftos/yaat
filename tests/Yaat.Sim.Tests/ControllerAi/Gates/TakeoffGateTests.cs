using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using TakeoffGate = Yaat.Sim.ControllerAi.Gates.TakeoffGate;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The takeoff gate on real runways: each reason it closes, the case beside it that leaves it open, and when it opens.</summary>
[Collection("NavDbMutator")]
public partial class TakeoffGateTests
{
    private const string DepartureCallsign = "N172SP";
    private const double LagSeconds = 5;

    public TakeoffGateTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void EmptyRunway_IsOpen()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        GateResult result = Evaluate(InPosition(runway, "C172"), runway, 100);
        Assert.True(result.IsOpen);
        Assert.Null(result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
    }

    [Fact]
    public void HeldForRelease_ClosesWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "B738", DepartureCallsign);
        departure.Ground.HeldForRelease = true;
        AssertOnly(Evaluate(departure, runway, 100), new GateBlock(GateBlockKind.HeldForRelease, null, "4-3-4", null));
    }

    [Theory]
    [InlineData("B77W", 12, true)]
    [InlineData("B77W", 0, false)]
    [InlineData("B738", 12, false)]
    public void HeavyStillMoving_Closes(string type, double speedKts, bool closes)
    {
        RunwayInfo runway = Runway("SFO", "28L");
        AircraftState departure = AtHoldShort(runway, type, DepartureCallsign);
        departure.IndicatedAirspeed = speedKts;
        AssertClosesOnly(closes, Evaluate(departure, runway, 100), new GateBlock(GateBlockKind.HeavyInMotion, null, "3-9-6.c", null));
    }

    /// <summary>A crossing cleared and not yet made is still a crossing left on the route (3-9-10.d).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RouteCrossingNotMade_Closes(bool cleared)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, HoldShort(HoldShortReason.RunwayCrossing, "28L/10R", cleared));
        AssertOnly(Evaluate(departure, runway, 100), new GateBlock(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null));
    }

    [Fact]
    public void LanderOnTheRunway_Closes()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lander = Aircraft("UAL1", "B738", runway, Along(runway, 3000));
        lander.IndicatedAirspeed = 80;
        lander.Phases = WithPhase(runway, new LandingPhase());
        GateResult result = Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 100, lander);
        AssertOnly(result, new GateBlock(GateBlockKind.RunwayOccupied, "UAL1", "3-9-6.b", null));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1500, false)]
    public void AircraftCrossing_Closes(double pastCentrelineFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState crosser = Aircraft("N152SP", "C172", runway, Abeam(runway, 3000, pastCentrelineFt));
        crosser.TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90);
        crosser.IndicatedAirspeed = 10;
        crosser.Phases = new PhaseList();
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, crosser);
        AssertClosesOnly(closes, result, new GateBlock(GateBlockKind.CrossingInProgress, "N152SP", "3-1-3", null));
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(-200, false)]
    public void AircraftStoppedPastTheHoldLine_Closes(double pastBarFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AirportGroundLayout layout = Layout("OAK");
        GroundNode bar =
            RunwayHoldBars.NearestSameSideBar(layout, runway, Abeam(runway, 100, 300)) ?? throw new InvalidOperationException("no bar on 28R");
        bool right = GeoMath.SignedCrossTrackDistanceNm(bar.Position, Along(runway, 0), runway.TrueHeading) > 0;
        double sideDeg = right ? -90 : 90;
        var towardRunway = new TrueHeading(runway.TrueHeading.Degrees + sideDeg);
        AircraftState stopped = Aircraft("N152SP", "C172", runway, Move(bar.Position, towardRunway, pastBarFt));
        stopped.TrueHeading = towardRunway;
        stopped.Phases = new PhaseList();
        stopped.Phases.Add(new HoldingInPositionPhase());
        GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, stopped);
        AssertClosesOnly(closes, result, new GateBlock(GateBlockKind.RunwayFouled, "N152SP", "3-9-6.b", null));
    }

    [Fact]
    public void PrecedingDepartureShortOfItsDistance_OpensWhenItWillHaveIt()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        const double now = 1000;
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", 3600);
        double ftPerSecond = leader.GroundSpeed * GateTiming.KtSecondsToFt;
        double opensAt = now + Math.Ceiling(((6000 - 3600) / ftPerSecond) + TakeoffTiming.PrecedingTrafficSpareSeconds);

        GateResult closed = Evaluate(InPosition(runway, "B738"), runway, now, leader);
        AssertOnly(closed, new GateBlock(GateBlockKind.PrecedingDeparture, "UAL1", "3-9-6.a", opensAt));
        Assert.Equal(opensAt, closed.OpensAtSeconds);

        leader.Position = Along(runway, 3600 + (ftPerSecond * (opensAt - now - 1)));
        Assert.False(Evaluate(InPosition(runway, "B738"), runway, opensAt - 1, leader).IsOpen);
        leader.Position = Along(runway, 3600 + (ftPerSecond * (opensAt - now)));
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, opensAt, leader).IsOpen);
    }

    /// <summary>From the hold short the roll starts 10 s later, so the same leader has gone where one in position still waits.</summary>
    [Fact]
    public void PrecedingDeparture_IsJudgedAtTheEarliestRollStart()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", 5500);
        Assert.False(Evaluate(InPosition(runway, "B738"), runway, 1000, leader).IsOpen);
        Assert.True(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 1000, leader).IsOpen);
    }

    [Fact]
    public void PrecedingDepartureStillRolling_ClosesUntilItIsAirborneAndFarEnough()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = Aircraft("UAL1", "B738", runway, Along(runway, 0));
        leader.Phases = WithPhase(runway, new TakeoffPhase());
        GateBlock block = Assert.Single(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 1000, leader).Blocks);
        Assert.Equal((GateBlockKind.PrecedingDeparture, "UAL1", "3-9-6.a"), (block.Kind, block.AircraftId, block.Rule));
        Assert.True(
            block.OpensAtSeconds > 1000 + GateTiming.SecondsToAirborne("B738", headwindKts: 0) - TakeoffTiming.EarliestRollFromHoldShortSeconds
        );
    }

    /// <summary>Category I behind category I needs 3,000 ft; the same leader keeps a category III waiting for 6,000 ft.</summary>
    [Theory]
    [InlineData("C172", true)]
    [InlineData("B738", false)]
    public void PrecedingDeparture_UsesTheSameRunwayCategories(string type, bool open)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = JustAirborne(runway, "N152SP", "C172", 4000);
        leader.IndicatedAirspeed = 70;
        Assert.Equal(open, Evaluate(InPosition(runway, type), runway, 1000, leader).IsOpen);
    }

    [Fact]
    public void PrecedingDepartureTurnedAway_IsOpen()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", 5000);
        Assert.False(Evaluate(InPosition(runway, "B738"), runway, 1000, leader).IsOpen);
        leader.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + 45);
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 1000, leader).IsOpen);
    }

    /// <summary>A leader whose projection never reaches the separation has no opening time.</summary>
    [Fact]
    public void PrecedingDepartureThatNeverGetsFarEnough_HasNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", 3600);
        leader.IndicatedAirspeed = 0;
        AssertOnly(
            Evaluate(InPosition(runway, "B738"), runway, 1000, leader),
            new GateBlock(GateBlockKind.PrecedingDeparture, "UAL1", "3-9-6.a", null)
        );
    }

    [Fact]
    public void LeaderLinedUp_IsALineUpOperation()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState leader = Aircraft("N152SP", "C172", runway, Along(runway, 50));
        leader.Phases = WithPhase(runway, new LinedUpAndWaitingPhase());
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, leader), LineUp("N152SP"));
    }

    /// <summary>A touch-and-go is a departure from its touchdown (3-8-2); its second roll is not projected, so it has no opening time.</summary>
    [Fact]
    public void TouchAndGoOnTheRunway_IsAPrecedingDeparture()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState leader = Aircraft("N152SP", "C172", runway, Along(runway, 1500));
        leader.IndicatedAirspeed = 45;
        leader.Phases = WithPhase(runway, new TouchAndGoPhase());
        AssertOnly(
            Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, leader),
            new GateBlock(GateBlockKind.PrecedingDeparture, "N152SP", "3-9-6.a", null)
        );
    }

    [Theory]
    [InlineData("28R", true)]
    [InlineData("33", false)]
    public void ClearanceStoredWhileHoldingShort_IsALineUpOperationOnItsOwnRunway(string clearedOnto, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState other = AtHoldShort(Runway("OAK", clearedOnto), "C172", "N152SP");
        other.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.LineUpAndWait, Departure = new DefaultDeparture() };
        AssertClosesOnly(closes, Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other), LineUp("N152SP"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClearanceInItsReactionDelay_CountsAsIssued(bool isReactionDelay)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        foreach (ParsedCommand command in new ParsedCommand[] { new LineUpAndWaitCommand(), new ClearedForTakeoffCommand(new DefaultDeparture()) })
        {
            AircraftState other = AtHoldShort(runway, "C172", "N152SP");
            Defer(other, isReactionDelay, command);
            GateResult result = Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other);
            AssertClosesOnly(isReactionDelay, result, LineUp("N152SP"));
        }
    }

    [Fact]
    public void ReactionDelayedWait_IsNotYetAClearance()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState other = AtHoldShort(runway, "C172", "N152SP");
        Defer(other, isReactionDelay: true, new WaitCommand(30), new LineUpAndWaitCommand());
        Assert.True(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, 100, other).IsOpen);
    }

    /// <summary>The B738 behind the B752 owes the C172 nothing; the B752 still does, so the latest departure alone is not enough.</summary>
    [Fact]
    public void WakeBehindAnEarlierDeparture_OpensWhenItsIntervalHasRun()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState[] leads = [Climbout(runway, "UPS1", "B752", 0), Climbout(runway, "SWA2", "B738", 60)];
        GateResult result = Evaluate(InPosition(runway, "C172"), runway, 100, leads);
        AssertOnly(result, new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.1", 120));
        Assert.False(Evaluate(InPosition(runway, "C172"), runway, 119, leads).IsOpen);
        Assert.True(Evaluate(InPosition(runway, "C172"), runway, 120, leads).IsOpen);
    }

    /// <summary>The clearance itself waits for the interval (3-9-6 NOTE 2), so the hold short gives no head start.</summary>
    [Fact]
    public void WakeFromTheHoldShort_OpensAtTheSameTime()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = Climbout(runway, "UPS1", "B752", 0);
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        AssertOnly(Evaluate(departure, runway, 115, lead), new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.1", 120));
        Assert.True(Evaluate(departure, runway, 120, lead).IsOpen);
    }

    [Theory]
    [InlineData("B763", "B77W", null)]
    [InlineData("B763", "B738", 120.0)]
    [InlineData("A388", "B738", 180.0)]
    public void WakeOnTheSameRunway_FollowsTheCategoryTable(string lead, string follower, double? opensAt)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        GateResult result = Evaluate(InPosition(runway, follower), runway, 60, Climbout(runway, "UAL1", lead, 0));
        AssertClosesOnly(opensAt is not null, result, new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", opensAt));
    }

    [Fact]
    public void WakeFromACloseParallel_Closes()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(Runway("SFO", "28L"), "UAL1", "B77W", 0);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", 120));
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 120, lead).IsOpen);
    }

    [Fact]
    public void WakeFromAParallelUnder700Ft_ClosesForCategoryIBehindE()
    {
        RunwayInfo runway = Runway("SNA", "20R");
        AircraftState lead = Climbout(Runway("SNA", "20L"), "UPS1", "B752", 0);
        GateResult result = Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 60, lead);
        AssertOnly(result, new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.1", 120));
    }

    /// <summary>OAK's parallels are 1,000 ft apart: a category I behind a category E waits only when the flight paths cross.</summary>
    [Fact]
    public void WakeFromAParallel700FtOrMore_NeedsCrossingPathsForCategoryIBehindE()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = Climbout(Runway("OAK", "28L"), "UPS1", "B752", 0);
        var closed = new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.2", 120);

        Assert.True(Evaluate(InPosition(runway, "C172", new RunwayHeadingDeparture()), runway, 60, lead).IsOpen);
        Assert.True(Evaluate(InPosition(runway, "C172", new RelativeTurnDeparture(90, TurnDirection.Right)), runway, 60, lead).IsOpen);
        AssertOnly(Evaluate(InPosition(runway, "C172", new RelativeTurnDeparture(90, TurnDirection.Left)), runway, 60, lead), closed);
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, 60, lead), closed);
    }

    [Theory]
    [InlineData(-60, true)]
    [InlineData(60, false)]
    public void WakeFromAParallel_ReadsTheSidsFirstTurn(double turnDeg, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState lead = Climbout(Runway("OAK", "28L"), "UPS1", "B752", 0);
        AircraftState departure = InPosition(runway, "C172");
        departure.FlightPlan = new AircraftFlightPlan { FlightRules = "IFR" };
        departure.Phases!.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.LineUpAndWait,
            Departure = new DefaultDeparture(),
            SidDepartureHeadingMagnetic = new TrueHeading(runway.TrueHeading.Degrees + turnDeg).ToMagnetic(departure.Declination).Degrees,
        };
        AssertClosesOnly(closes, Evaluate(departure, runway, 60, lead), new GateBlock(GateBlockKind.Wake, "UPS1", "3-9-6.g.2", 120));
    }

    /// <summary>With the lead's roll begun abeam the departure's start, so that no intersection interval is owed.</summary>
    [Theory]
    [InlineData("B77W", "B738", "3-9-6.h")]
    [InlineData("B752", "C172", "3-9-6.g.2")]
    public void WakeFromAParallel2500FtOrMore_NeedsCrossingPaths(string leadType, string type, string rule)
    {
        RunwayInfo runway = Runway("LAX", "24L");
        RunwayInfo own = Runway("LAX", "25R");
        double abeamFt = GateTraffic.AlongFt(Along(runway, 0), own);
        Assert.True(abeamFt > 0, $"24L starts {abeamFt:F0} ft down 25R");
        AircraftState lead = RolledFrom(Climbout(own, "UAL1", leadType, 0), abeamFt);
        Assert.True(Evaluate(InPosition(runway, type, new RunwayHeadingDeparture()), runway, 60, lead).IsOpen);
        AssertOnly(
            Evaluate(InPosition(runway, type, new RelativeTurnDeparture(60, TurnDirection.Left)), runway, 60, lead),
            new GateBlock(GateBlockKind.Wake, "UAL1", rule, 120)
        );
    }

    /// <summary>From an intersection the interval is a minute longer and runs from liftoff (3-9-7.a), past the full-length interval.</summary>
    [Theory]
    [InlineData(2500, true)]
    [InlineData(400, false)]
    public void IntersectionDepartureBehindAWakeLead_Closes(double alongFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = InPosition(runway, "C172");
        departure.Position = Along(runway, alongFt);
        GateResult result = Evaluate(departure, runway, 130, Climbout(runway, "UPS1", "B752", 0));
        double opensAt = GateTiming.SecondsToAirborne("B752", headwindKts: 0) + 180;
        AssertClosesOnly(closes, result, new GateBlock(GateBlockKind.IntersectionDeparture, "UPS1", "3-9-7.a.2", opensAt));
    }

    /// <summary>A departure still taxiing is judged at the bar its route ends at, not where it is.</summary>
    [Fact]
    public void IntersectionDeparture_StartsAtTheRoutesRunwayBar()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        GroundNode bar =
            RunwayHoldBars.NearestSameSideBar(Layout("OAK"), runway, Abeam(runway, 3000, 300))
            ?? throw new InvalidOperationException("no bar on 28R");
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [],
            HoldShortPoints =
            [
                new HoldShortPoint
                {
                    NodeId = bar.Id,
                    Reason = HoldShortReason.DestinationRunway,
                    TargetName = "28R",
                },
            ],
        };
        GateResult result = Evaluate(departure, runway, 130, Climbout(runway, "UPS1", "B752", 0));
        double opensAt = GateTiming.SecondsToAirborne("B752", headwindKts: 0) + 180;
        AssertOnly(result, new GateBlock(GateBlockKind.IntersectionDeparture, "UPS1", "3-9-7.a.2", opensAt));
    }

    [Fact]
    public void IntersectionDepartureBehindAnF_ClosesOnlyForCategoryI()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(runway, "UAL1", "B738", 0);
        AircraftState small = InPosition(runway, "C172");
        small.Position = Along(runway, 2500);
        AircraftState airliner = InPosition(runway, "B738");
        airliner.Position = Along(runway, 2500);

        double opensAt = GateTiming.SecondsToAirborne("B738", headwindKts: 0) + 180;
        AssertOnly(Evaluate(small, runway, 130, lead), new GateBlock(GateBlockKind.IntersectionDeparture, "UAL1", "3-9-7.a.1", opensAt));
        Assert.True(Evaluate(airliner, runway, 130, lead).IsOpen);
        Assert.True(Evaluate(small, runway, opensAt, lead).IsOpen);
    }

    [Theory]
    [InlineData("28R", "10L", true)]
    [InlineData("28R", "10R", true)]
    [InlineData("28R", "28R", false)]
    [InlineData("28R", "12", false)]
    public void ArrivalFromTheOtherEnd_Closes(string departureRunway, string arrivalRunway, bool closes)
    {
        RunwayInfo runway = Runway("OAK", departureRunway);
        RunwayInfo landing = Runway("OAK", arrivalRunway);
        AircraftState arrival = Aircraft("SWA2", "B738", landing, Along(landing, -5 * GeoMath.FeetPerNm));
        arrival.IsOnGround = false;
        arrival.Altitude = landing.ElevationFt + 1590;
        arrival.IndicatedAirspeed = 140;
        arrival.VerticalSpeed = -700;
        arrival.Phases = WithPhase(landing, new FinalApproachPhase());
        AssertClosesOnly(closes, Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 100, arrival), Opposite("SWA2"));
    }

    [Theory]
    [InlineData("10L")]
    [InlineData("10R")]
    public void DepartureLinedUpAtTheOtherEnd_Closes(string otherEnd)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo other = Runway("OAK", otherEnd);
        AircraftState linedUp = Aircraft("SWA2", "B738", other, Along(other, 50));
        linedUp.Phases = WithPhase(other, new LinedUpAndWaitingPhase());
        AssertOnly(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 100, linedUp), Opposite("SWA2"));
    }

    /// <summary>Opposite-direction wake (3-9-6.j, .k, .m) keeps a departure waiting after the other one has gone.</summary>
    [Fact]
    public void OppositeDepartureGone_ClosesOnlyWhileItsWakeCounts()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState lead = Climbout(Runway("SFO", "10L"), "UAL1", "B77W", 0);
        double opensAt = GateTiming.SecondsToAirborne("B77W", headwindKts: 0) + 180;
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 150, lead), Opposite("UAL1") with { OpensAtSeconds = opensAt });
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, opensAt, lead).IsOpen);
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 150, Climbout(Runway("SFO", "10L"), "UAL1", "B738", 0)).IsOpen);
    }

    [Fact]
    public void SeveralReasons_AreAllListedInKindThenCallsignOrder()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState departure = AtHoldShort(runway, "B738", DepartureCallsign);
        departure.Ground.HeldForRelease = true;
        AircraftState lander = Aircraft("ZZZ9", "B738", runway, Along(runway, 6000));
        lander.IndicatedAirspeed = 40;
        lander.Phases = WithPhase(runway, new LandingPhase());
        AircraftState[] others = [Climbout(runway, "UAL2", "B77W", 0), lander, Climbout(runway, "AAL3", "B763", 20)];

        GateResult result = Evaluate(departure, runway, 60, others);

        Assert.Equal(
            [
                new GateBlock(GateBlockKind.HeldForRelease, null, "4-3-4", null),
                new GateBlock(GateBlockKind.RunwayOccupied, "ZZZ9", "3-9-6.b", null),
                new GateBlock(GateBlockKind.Wake, "AAL3", "3-9-6.f", 140),
                new GateBlock(GateBlockKind.Wake, "UAL2", "3-9-6.f", 120),
            ],
            result.Blocks
        );
        Assert.Null(result.OpensAtSeconds);
        Assert.Equal(result.Blocks, Evaluate(departure, runway, 60, [.. others.Reverse()]).Blocks);

        departure.Ground.HeldForRelease = false;
        Assert.Equal(140, Evaluate(departure, runway, 60, others[0], others[2]).OpensAtSeconds);
    }

    private static GateBlock LineUp(string callsign) => new(GateBlockKind.LineUpOperation, callsign, "3-9-6.a", null);

    private static GateBlock Opposite(string callsign) => new(GateBlockKind.OppositeDirection, callsign, "3-9-6.j", null);

    private static void AssertOnly(GateResult result, GateBlock expected)
    {
        Assert.Equal([expected], result.Blocks);
        Assert.False(result.IsOpen);
        Assert.Equal(expected.OpensAtSeconds, result.OpensAtSeconds);
    }

    private static void AssertClosesOnly(bool closes, GateResult result, GateBlock expected)
    {
        if (closes)
        {
            AssertOnly(result, expected);
            return;
        }

        Assert.Empty(result.Blocks);
    }

    private static GateResult Evaluate(AircraftState departure, RunwayInfo runway, double now, params AircraftState[] others) =>
        EvaluateInWind(null, departure, runway, now, others);

    private static GateResult EvaluateInWind(
        SurfaceWind? wind,
        AircraftState departure,
        RunwayInfo runway,
        double now,
        params AircraftState[] others
    ) =>
        TakeoffGate.Evaluate(
            departure,
            new GateInputs
            {
                Runway = runway,
                Layout = Layout(runway.AirportId),
                Aircraft = [.. others, departure],
                AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
                NowSeconds = now,
                LagSeconds = LagSeconds,
                Wind = wind,
            }
        );

    private static AirportGroundLayout Layout(string airport) =>
        new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"no layout for {airport}");

    private static RunwayInfo Runway(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    private static LatLon Move(LatLon from, TrueHeading heading, double feet) => GeoMath.ProjectPoint(from, heading, feet / GeoMath.FeetPerNm);

    private static LatLon Along(RunwayInfo runway, double feet) =>
        Move(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, feet);

    private static LatLon Abeam(RunwayInfo runway, double alongFt, double rightFt) =>
        Move(Along(runway, alongFt), new TrueHeading(runway.TrueHeading.Degrees + 90), rightFt);

    private static PhaseList WithPhase(RunwayInfo runway, Phase phase)
    {
        var phases = new PhaseList { AssignedRunway = runway };
        phase.Status = PhaseStatus.Active;
        phases.Add(phase);
        return phases;
    }

    private static HoldingShortPhase HoldShort(HoldShortReason reason, string target, bool cleared) =>
        new(
            new HoldShortPoint
            {
                NodeId = 0,
                Reason = reason,
                TargetName = target,
                IsCleared = cleared,
            },
            HoldShortArrival.HeldShort
        );

    /// <summary>A stationary aircraft on the ground at <paramref name="position"/>, pointing along the runway.</summary>
    private static AircraftState Aircraft(string callsign, string type, RunwayInfo runway, LatLon position) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            AirportId = runway.AirportId,
            Position = position,
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
        };

    /// <summary>The judged departure lined up at the full length, with its departure instruction when one is given.</summary>
    private static AircraftState InPosition(RunwayInfo runway, string type, DepartureInstruction? instruction = null)
    {
        AircraftState departure = Aircraft(DepartureCallsign, type, runway, Along(runway, 0));
        departure.Phases = WithPhase(runway, new LinedUpAndWaitingPhase());
        if (instruction is not null)
        {
            departure.Phases.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.LineUpAndWait, Departure = instruction };
        }

        return departure;
    }

    /// <summary>An aircraft holding short of the full length, clear of the runway's markings.</summary>
    private static AircraftState AtHoldShort(RunwayInfo runway, string type, string callsign)
    {
        AircraftState aircraft = Aircraft(callsign, type, runway, Abeam(runway, 0, 600));
        aircraft.Phases = WithPhase(runway, HoldShort(HoldShortReason.DestinationRunway, runway.Designator, cleared: false));
        return aircraft;
    }

    /// <summary>A departure on its takeoff phase, off the ground <paramref name="alongFt"/> down the runway.</summary>
    private static AircraftState JustAirborne(RunwayInfo runway, string callsign, string type, double alongFt)
    {
        AircraftState leader = Aircraft(callsign, type, runway, Along(runway, alongFt));
        leader.IsOnGround = false;
        leader.Altitude = runway.ElevationFt + 100;
        leader.IndicatedAirspeed = 155;
        leader.VerticalSpeed = 1500;
        leader.Phases = WithPhase(runway, new TakeoffPhase());
        return leader;
    }

    /// <summary>A departure flying runway heading three miles past the far end, its roll begun at <paramref name="rollStart"/>.</summary>
    private static AircraftState Climbout(RunwayInfo runway, string callsign, string type, double rollStart)
    {
        AircraftState lead = Aircraft(callsign, type, runway, Along(runway, runway.PavementLengthFt + (3 * GeoMath.FeetPerNm)));
        lead.IsOnGround = false;
        lead.Altitude = runway.ElevationFt + 3000;
        lead.IndicatedAirspeed = 200;
        lead.VerticalSpeed = 2000;
        lead.Phases = WithPhase(runway, new InitialClimbPhase { Departure = new RunwayHeadingDeparture() });
        lead.LastRunwayUse = Use(runway, rollStart, rollStart + GateTiming.SecondsToAirborne(type, headwindKts: 0));
        return lead;
    }

    private static LastRunwayUse Use(RunwayInfo runway, double? rollStart, double? airborne) =>
        new(runway.AirportId, runway.Designator, rollStart, airborne, null);

    private static void Defer(AircraftState aircraft, bool isReactionDelay, params ParsedCommand[] commands) =>
        aircraft.DeferredDispatches.Add(
            new DeferredDispatch(4, new CompoundCommand([new ParsedBlock(null, [.. commands])])) { IsReactionDelay = isReactionDelay }
        );
}

using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>
/// The next arrival to the departure's own end (7110.65 3-10-3.a.2): how far out it must be, and how long the gate then stays open.
/// </summary>
public partial class TakeoffGateTests
{
    private const double Now = 1000;

    /// <summary>
    /// Seconds a B738 on SFO 28R, or a C172 on OAK 28R, needs before the next arrival of its type: latest roll start, separation and
    /// margin. The separation is found on whole seconds, so the need is up to a second more than the exact sum.
    /// </summary>
    [Theory]
    [InlineData("SFO", "B738", 140, true, 56.5)]
    [InlineData("SFO", "B738", 140, false, 82.5)]
    [InlineData("OAK", "C172", 65, false, 80.3)]
    public void NextArrival_ClosesInsideTheTimeTheDepartureNeeds(string airport, string type, double kts, bool inPosition, double needs)
    {
        RunwayInfo runway = Runway(airport, "28R");
        AircraftState departure = inPosition ? InPosition(runway, type) : AtHoldShort(runway, type, DepartureCallsign);
        GateResult open = Evaluate(departure, runway, Now, FinalSecondsOut(runway, type, kts, needs + 60));
        Assert.True(open.IsOpen);
        Assert.InRange(open.ClosesAtSeconds!.Value - Now, 60 - 1, 60 + 1);

        AssertOnly(Evaluate(departure, runway, Now, FinalSecondsOut(runway, type, kts, needs - 1.1)), Arrival("N9AR"));
        Assert.True(Evaluate(departure, runway, Now, FinalSecondsOut(runway, type, kts, needs + 1.1)).IsOpen);
    }

    [Fact]
    public void SfoB738InPosition_OpenWithTheArrival64SecondsOut_ClosedAt51()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState departure = InPosition(runway, "B738");
        Assert.True(Evaluate(departure, runway, Now, FinalSecondsOut(runway, "B738", 140, 64)).IsOpen);
        GateResult closed = Evaluate(departure, runway, Now, FinalSecondsOut(runway, "B738", 140, 51));
        AssertOnly(closed, Arrival("N9AR"));
        Assert.Null(closed.ClosesAtSeconds);
    }

    [Fact]
    public void B738ShortOfTheThresholdOnFinal_Closes()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = Aircraft("UAL1", "B738", runway, Along(runway, -6000));
        arrival.IndicatedAirspeed = 140;
        arrival.IsOnGround = false;
        arrival.Altitude = runway.ElevationFt + 330;
        arrival.Phases = WithPhase(runway, new FinalApproachPhase());
        AssertOnly(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 100, arrival), Arrival("UAL1"));
    }

    /// <summary>1.11 NM of path at 65 kt is 62 s, and a C172 at the hold short needs 80.3 s.</summary>
    [Fact]
    public void OakC172OnRightBase_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = InTheAir(runway, "C172", FollowTestHelpers.OffFinal(runway, 0.7, 0.5), 65);
        FollowTestHelpers.PutOnCircuit(arrival, runway, PatternEntryLeg.Base);
        arrival.TrueHeading = arrival.TrueTrack = runway.TrueHeading - 90;
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, arrival), Arrival("N9AR"));
    }

    [Fact]
    public void ArrivalOnBaseWithNoMeasurablePath_OrWithNoGroundSpeed_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState onBase = InTheAir(runway, "C172", FollowTestHelpers.OffFinal(runway, 3, 3), 65);
        onBase.Phases = WithPhase(runway, new BasePhase());
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, Now, onBase), Arrival("N9AR"));

        AircraftState hovering = InTheAir(runway, "H60", FollowTestHelpers.OffFinal(runway, 5, 0), 0);
        hovering.Phases = WithPhase(runway, new FinalApproachPhase());
        AssertOnly(Evaluate(InPosition(runway, "C172"), runway, Now, hovering), Arrival("N9AR"));
    }

    /// <summary>A slow category III arrival passes the time test inside 2 NM; at SFO it must be 2 NM out when the roll starts, at OAK not.</summary>
    [Theory]
    [InlineData("SFO", "B738", 1.95, true)]
    [InlineData("SFO", "B738", 2.3, false)]
    [InlineData("OAK", "B738", 1.95, false)]
    [InlineData("SFO", "C172", 1.95, false)]
    public void CategoryIiiArrivalAtSfo_MustBe2NmOutAtTheLatestRollStart(string airport, string arrivalType, double outNm, bool closes)
    {
        RunwayInfo runway = Runway(airport, "28R");
        const double kts = 90;
        AircraftState arrival = FinalSecondsOut(runway, arrivalType, kts, outNm / kts * 3600);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, Now, arrival);
        AssertClosesOnly(closes, result, Arrival("N9AR"));
        if (airport == "SFO" && arrivalType == "B738" && !closes)
        {
            double secondsTo2Nm = (outNm - 2) / kts * 3600;
            Assert.Equal(Now + secondsTo2Nm - LagSeconds, result.ClosesAtSeconds!.Value, 0.2);
        }
    }

    [Fact]
    public void PendingLandingClearanceOnTheDownwind_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = InTheAir(runway, "C172", FollowTestHelpers.OffFinal(runway, -0.1, 0.4), 120);
        FollowTestHelpers.PutOnCircuit(arrival, runway, PatternEntryLeg.Downwind);
        arrival.TrueHeading = arrival.TrueTrack = runway.TrueHeading.ToReciprocal();
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        Assert.Empty(Evaluate(departure, runway, Now, arrival).Blocks);
        Defer(arrival, isReactionDelay: true, new ClearedToLandCommand());
        AssertOnly(Evaluate(departure, runway, Now, arrival), Arrival("N9AR"));
    }

    [Fact]
    public void PendingGoAround_ReleasesNothing()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "B738", 140, 30);
        Defer(arrival, isReactionDelay: true, new GoAroundCommand(null, null, null, false));
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, arrival), Arrival("N9AR"));
    }

    [Fact]
    public void SeveralArrivals_TheGateClosesForTheFirstOfThem()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = InPosition(runway, "C172");
        AircraftState near = FinalSecondsOut(runway, "C172", 65, 100);
        AircraftState far = FinalSecondsOut(runway, "C172", 65, 160);
        far.Callsign = "N1FAR";
        double nearAlone = Evaluate(departure, runway, Now, near).ClosesAtSeconds!.Value;
        Assert.Equal(nearAlone, Evaluate(departure, runway, Now, far, near).ClosesAtSeconds);
        Assert.Equal(nearAlone + 60, Evaluate(departure, runway, Now, far).ClosesAtSeconds!.Value, 0.5);
    }

    /// <summary>
    /// A steady headwind shortens the run to liftoff but slows the flight to the 6,000 ft point: the departure's times are taken in it, and the
    /// gust is not read.
    /// </summary>
    [Fact]
    public void Headwind_ChangesTheTimeTheDepartureNeeds()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState departure = InPosition(runway, "B738");
        AircraftState arrival = FinalSecondsOut(runway, "B738", 140, 120);
        double magnetic = runway.TrueHeading.ToMagnetic(departure.Declination).Degrees;
        double needsFt = 6000 + LandingThreshold.DisplacementFt(runway, Layout("SFO"));
        foreach (double headwindKts in new double[] { 30, 0, -10 })
        {
            double direction = (headwindKts < 0) ? (magnetic + 180) % 360 : magnetic;
            var wind = new SurfaceWind(direction, Math.Abs(headwindKts), Math.Abs(headwindKts) + 20, Variable: false);
            double separation = Math.Ceiling(
                Math.Max(GateTiming.SecondsToAirborne("B738", headwindKts), GateTiming.SecondsToDistance("B738", needsFt, headwindKts))
            );
            double closesAt = EvaluateInWind(wind, departure, runway, Now, arrival).ClosesAtSeconds!.Value;
            Assert.Equal(Now + 120 - LagSeconds - separation - TakeoffTiming.NextArrivalSpareSeconds, closesAt, 0.2);
        }
    }

    /// <summary>Its go-around phase has ended in the upwind leg, but it is still short of the threshold and comes over the runway.</summary>
    [Fact]
    public void WentAroundAndNowOnTheUpwindShortOfTheThreshold_Closes()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = InTheAir(runway, "C172", FollowTestHelpers.OffFinal(runway, 1.1, 0), 75);
        FollowTestHelpers.PutOnCircuit(arrival, runway, PatternEntryLeg.Upwind);
        AssertOnly(Evaluate(AtHoldShort(runway, "C172", DepartureCallsign), runway, Now, arrival), Arrival("N9AR"));
    }

    /// <summary>Lining up is not in position yet: at the latest the roll starts as from the hold short.</summary>
    [Theory]
    [InlineData(64, true)]
    [InlineData(85, false)]
    public void DepartureStillLiningUp_NeedsTheHoldShortTime(double arrivalSeconds, bool closes)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState departure = InPosition(runway, "B738");
        departure.Phases = WithPhase(runway, new LineUpPhase());
        GateResult result = Evaluate(departure, runway, Now, FinalSecondsOut(runway, "B738", 140, arrivalSeconds));
        AssertClosesOnly(closes, result, Arrival("N9AR"));
    }

    [Fact]
    public void DepartureStillTaxiingToTheBar_NeedsItsTaxiTimeToo()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "C172", 65, 300);
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, new TaxiingPhase());
        departure.Ground.AssignedTaxiRoute = RouteTo(runway, HoldShortReason.DestinationRunway, "28R", endsAtBar: true);
        LatLon bar = BarOf(Layout("OAK"), runway).Position;
        departure.Position = bar;
        double atTheBar = Evaluate(departure, runway, Now, arrival).ClosesAtSeconds!.Value;

        departure.Position = Move(bar, new TrueHeading(runway.TrueHeading.Degrees + 90), 1500);
        double taxiSeconds = 1500 / (CategoryPerformance.TaxiSpeed(AircraftCategory.Piston) * GateTiming.KtSecondsToFt);
        Assert.Equal(atTheBar - taxiSeconds, Evaluate(departure, runway, Now, arrival).ClosesAtSeconds!.Value, 0.5);
    }

    /// <summary>
    /// Under FOLLOWG the route driven is the follow route: 3,000 ft from the bar it needs that taxi time, past the bar none, and on a route
    /// that never reaches the bar its assigned route still names it has no latest roll start.
    /// </summary>
    [Fact]
    public void FollowingDeparture_IsTimedOnTheRouteItDrives()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState farArrival = FinalSecondsOut(runway, "C172", 65, 300);
        TaxiRoute toTheBar = RouteTo(runway, HoldShortReason.DestinationRunway, "28R", endsAtBar: true);
        double atTheBar = Evaluate(Following(runway, toTheBar, 0), runway, Now, farArrival).ClosesAtSeconds!.Value;

        double taxiSeconds = 3000 / (CategoryPerformance.TaxiSpeed(AircraftCategory.Piston) * GateTiming.KtSecondsToFt);
        Assert.Equal(atTheBar - taxiSeconds, Evaluate(Following(runway, toTheBar, 3000), runway, Now, farArrival).ClosesAtSeconds!.Value, 0.5);

        TaxiRoute pastTheBar = RouteTo(runway, HoldShortReason.DestinationRunway, "28R", endsAtBar: false);
        pastTheBar.CurrentSegmentIndex = 1;
        Assert.Equal(atTheBar, Evaluate(Following(runway, pastTheBar, 3000), runway, Now, farArrival).ClosesAtSeconds!.Value, 0.5);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    public void FollowingDepartureOnARouteWithoutTheBar_ClosesForAnyArrival(double arrivalSeconds)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState departure = Following(runway, RouteShortOfTheBar(runway), 3000);
        AssertOnly(Evaluate(departure, runway, Now, FinalSecondsOut(runway, "C172", 65, arrivalSeconds)), Arrival("N9AR"));
    }

    /// <summary>
    /// Holding short with no bar of the runway on its route, the departure is at the runway only when the hold is the runway's own:
    /// short of a taxiway the way left is not known, as when taxiing, and the gate closes.
    /// </summary>
    [Theory]
    [InlineData(HoldShortReason.ExplicitHoldShort)]
    [InlineData(HoldShortReason.RouteIncomplete)]
    public void DepartureHoldingShortOfATaxiway_ClosesForAnyArrival(HoldShortReason reason)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        GroundNode junction = Layout("OAK").Nodes.Values.First(node => node.Type != GroundNodeType.RunwayHoldShort);
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, HoldAt(junction, reason, "B"));
        AssertOnly(Evaluate(departure, runway, Now, FinalSecondsOut(runway, "C172", 65, 100)), Arrival("N9AR"));
    }

    [Fact]
    public void DepartureHoldingExplicitlyAtTheRunwaysBar_NeedsNoTaxiTime()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "C172", 65, 100);
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        departure.Phases = WithPhase(runway, HoldAt(BarOf(Layout("OAK"), runway), HoldShortReason.ExplicitHoldShort, "28R"));
        Assert.DoesNotContain(Arrival("N9AR"), Evaluate(departure, runway, Now, arrival).Blocks);
    }

    private static HoldingShortPhase HoldAt(GroundNode node, HoldShortReason reason, string target) =>
        new(
            new HoldShortPoint
            {
                NodeId = node.Id,
                Reason = reason,
                TargetName = target,
            },
            HoldShortArrival.HeldShort
        );

    /// <summary>A C172 under FOLLOWG on <paramref name="driven"/>, its assigned route still ending at the runway's bar.</summary>
    private static AircraftState Following(RunwayInfo runway, TaxiRoute driven, double fromBarFt)
    {
        AircraftState departure = AtHoldShort(runway, "C172", DepartureCallsign);
        AirportGroundLayout layout = Layout(runway.AirportId);
        var follow = new FollowingPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 1,
            TargetCallsign = "N1LD",
            TimeSinceLastLog = 0,
            FollowRoute = driven.ToSnapshot(),
        };
        departure.Phases = WithPhase(runway, FollowingPhase.FromSnapshot(follow, layout));
        Assert.NotNull(FollowingPhase.DrivenRouteOf(departure));
        departure.Ground.AssignedTaxiRoute = RouteTo(runway, HoldShortReason.DestinationRunway, "28R", endsAtBar: true);
        departure.Position = Move(BarOf(layout, runway).Position, new TrueHeading(runway.TrueHeading.Degrees + 90), fromBarFt);
        return departure;
    }

    /// <summary>One segment that leaves the node before the runway's bar for another node than the bar.</summary>
    private static TaxiRoute RouteShortOfTheBar(RunwayInfo runway)
    {
        GroundNode bar = BarOf(Layout(runway.AirportId), runway);
        GroundNode before = bar.Edges[0].OtherNode(bar);
        IGroundEdge away = before.Edges.First(edge => !edge.HasNode(bar.Id));
        return new TaxiRoute
        {
            Segments = [new TaxiRouteSegment { Edge = away.Directed(before, away.OtherNode(before)), TaxiwayName = away.TaxiwayName }],
            HoldShortPoints = [],
        };
    }

    /// <summary>The wake interval it still owes has an end; the aircraft itself, back on this final, has none.</summary>
    [Fact]
    public void OppositeDepartureBackOnThisFinal_HasNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState arrival = FinalSecondsOut(runway, "B77W", 140, 30);
        arrival.LastRunwayUse = Use(Runway("SFO", "10L"), Now - 100, Now - 60);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, Now, arrival);
        Assert.Contains(result.Blocks, block => (block.Kind == GateBlockKind.OppositeDirection) && (block.OpensAtSeconds is not null));
        Assert.Contains(Arrival("N9AR"), result.Blocks);
        Assert.Null(result.OpensAtSeconds);
    }

    private static GateBlock Arrival(string callsign) => new(GateBlockKind.Arrival, callsign, "3-10-3.a.2", null);

    /// <summary>N9AR on the final at <paramref name="kts"/> over the ground, <paramref name="seconds"/> from the landing threshold.</summary>
    private static AircraftState FinalSecondsOut(RunwayInfo runway, string type, double kts, double seconds)
    {
        double outFt = (seconds * kts * GateTiming.KtSecondsToFt) - LandingThreshold.DisplacementFt(runway, Layout(runway.AirportId));
        AircraftState arrival = InTheAir(runway, type, Along(runway, -outFt), kts);
        arrival.Phases = WithPhase(runway, new FinalApproachPhase());
        return arrival;
    }

    private static AircraftState InTheAir(RunwayInfo runway, string type, LatLon position, double kts)
    {
        AircraftState arrival = Aircraft("N9AR", type, runway, position);
        arrival.IsOnGround = false;
        arrival.Altitude = runway.ElevationFt + 700;
        arrival.IndicatedAirspeed = kts * 100 / WindInterpolator.IasToTas(100, arrival.Altitude);
        arrival.VerticalSpeed = -500;
        return arrival;
    }
}

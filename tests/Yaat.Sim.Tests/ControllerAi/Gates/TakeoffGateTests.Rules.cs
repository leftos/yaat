using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>The corners of the rules about departures ahead, their wake turbulence and traffic from the other end.</summary>
public partial class TakeoffGateTests
{
    /// <summary>Behind a departure far down the runway the leader crosses the runway end before it is 6,000 ft ahead (3-9-6.a).</summary>
    [Fact]
    public void PrecedingDepartureOverTheRunwayEnd_IsFarEnoughAtAnyDistance()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        double startFt = runway.PavementLengthFt - 5000;
        double leaderFt = runway.PavementLengthFt - 800;
        AircraftState leader = JustAirborne(runway, "UAL1", "B738", leaderFt);
        double ftPerSecond = leader.GroundSpeed * GateTiming.KtSecondsToFt;
        double opensAt = 1000 + Math.Ceiling((800 / ftPerSecond) + TakeoffTiming.PrecedingTrafficSpareSeconds);

        AssertOnly(
            Evaluate(InPositionAt(runway, "B738", startFt), runway, 1000, leader),
            new GateBlock(GateBlockKind.PrecedingDeparture, "UAL1", "3-9-6.a", opensAt)
        );
    }

    /// <summary>From the same place one in position rolls 10 s sooner, so the same rolling leader keeps it waiting 10 s longer.</summary>
    [Fact]
    public void PrecedingDepartureStillRolling_KeepsOneInPositionWaitingLonger()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = Aircraft("UAL1", "B738", runway, Along(runway, 0));
        leader.Phases = WithPhase(runway, new TakeoffPhase());

        GateBlock fromHoldShort = Assert.Single(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 1000, leader).Blocks);
        GateBlock inPosition = Assert.Single(Evaluate(InPositionAt(runway, "B738", LineUpFt), runway, 1000, leader).Blocks);

        Assert.NotNull(fromHoldShort.OpensAtSeconds);
        Assert.Equal(fromHoldShort with { OpensAtSeconds = fromHoldShort.OpensAtSeconds + 10 }, inPosition);
    }

    /// <summary>A B77W is airborne 4,775 ft down 1R, short of where it crosses 28R's path (3-9-8.b.4).</summary>
    [Fact]
    public void LeaderOffARunwayThatIsNoParallel_OwesWakeWhereThePathsCross()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState leader = Climbout(Runway("SFO", "1R"), "UAL1", "B77W", 0);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 60, leader), new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-8.b.4", 120));
        Assert.True(Evaluate(InPosition(runway, "B738"), runway, 120, leader).IsOpen);
    }

    /// <summary>
    /// On a parallel under 700 ft a category I behind a category E owes the intersection interval only when it starts from an
    /// intersection itself (3-9-7.a.2(a)), not when the leader did.
    /// </summary>
    [Theory]
    [InlineData(0, 2500, true)]
    [InlineData(2500, 0, false)]
    public void ParallelUnder700Ft_OwesTheIntersectionIntervalFromAnIntersectionOnly(double leaderFt, double departureFt, bool intersection)
    {
        RunwayInfo runway = Runway("SNA", "20R");
        AircraftState lead = RolledFrom(Climbout(Runway("SNA", "20L"), "UPS1", "B752", 0), leaderFt);
        AircraftState departure = InPositionAt(runway, "C172", departureFt);
        departure.Phases!.DepartureClearance = LinedUpWith(new RunwayHeadingDeparture());
        double opensAt = intersection ? GateTiming.SecondsToAirborne("B752", headwindKts: 0) + 180 : 120;
        AssertOnly(
            Evaluate(departure, runway, 60, lead),
            new GateBlock(GateBlockKind.Wake, "UPS1", intersection ? "3-9-7.a.2" : "3-9-6.g.1", opensAt)
        );
    }

    /// <summary>From an intersection a category I waits behind a category H too, and not behind another category I (3-9-7.a.1).</summary>
    [Theory]
    [InlineData(CwtCategory.H, true)]
    [InlineData(CwtCategory.I, false)]
    public void IntersectionDepartureOfCategoryI_WaitsBehindEveryCategoryAboveItsOwn(CwtCategory leadCategory, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        string leadType = TypeOf(leadCategory - CwtCategory.A);
        double opensAt = GateTiming.SecondsToAirborne(leadType, headwindKts: 0) + 180;
        AssertClosesOnly(
            closes,
            Evaluate(InPositionAt(runway, "C172", 2500), runway, 60, Climbout(runway, "N1LEAD", leadType, 0)),
            new GateBlock(GateBlockKind.IntersectionDeparture, "N1LEAD", "3-9-7.a.1", opensAt)
        );
    }

    /// <summary>Traffic at the other end closes outright, by the paragraph of the wake it would leave there.</summary>
    [Theory]
    [InlineData("10L", CwtCategory.B, "B738", 0, "3-9-6.j")]
    [InlineData("10L", CwtCategory.E, "C172", 0, "3-9-6.k")]
    [InlineData("10R", CwtCategory.E, "C172", 0, "3-9-6.k")]
    [InlineData("10L", CwtCategory.F, "C172", 0, "3-9-6.m")]
    [InlineData("10L", CwtCategory.G, "C172", 0, "3-9-6.m")]
    [InlineData("10R", CwtCategory.F, "C172", 0, "3-9-6.j")]
    [InlineData("10L", CwtCategory.H, "C172", 0, "3-9-6.j")]
    [InlineData("10L", CwtCategory.H, "C172", 2500, "3-9-7.a.1")]
    [InlineData("10L", CwtCategory.F, "B738", 0, "3-9-6.j")]
    public void TrafficLinedUpAtTheOtherEnd_NamesTheParagraphThatApplies(
        string otherEnd,
        CwtCategory leadCategory,
        string type,
        double alongFt,
        string rule
    )
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo other = Runway("SFO", otherEnd);
        AircraftState linedUp = Aircraft("UAL1", TypeOf(leadCategory - CwtCategory.A), other, Along(other, 50));
        linedUp.Phases = WithPhase(other, new LinedUpAndWaitingPhase());
        AssertOnly(Evaluate(InPositionAt(runway, type, alongFt), runway, 100, linedUp), Opposite("UAL1") with { Rule = rule });
    }

    [Fact]
    public void OppositeLeaderWhoseLiftoffIsNotKnown_ClosesWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "10L");
        AircraftState lead = Climbout(own, "UAL1", "B77W", 0);
        lead.LastRunwayUse = Use(own, 0, null);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 60, lead), Opposite("UAL1"));
    }

    /// <summary>It is listed as opposite traffic and not also as an aircraft on the runway.</summary>
    [Fact]
    public void LanderRollingOutFromTheOtherEnd_IsListedAsOppositeOnly()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "10L");
        AircraftState lander = Aircraft("UAL1", "B738", own, Along(own, 3000));
        lander.IndicatedAirspeed = 80;
        lander.Phases = WithPhase(own, new LandingPhase());
        AssertOnly(Evaluate(AtHoldShort(runway, "B738", DepartureCallsign), runway, 100, lander), Opposite("UAL1"));
    }

    /// <summary>What it left departing the one way counts beside its coming back the other way.</summary>
    [Fact]
    public void DepartureComingBackToTheOtherEnd_IsListedForItsWakeAndAsOpposite()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo landing = Runway("SFO", "10L");
        AircraftState lead = Aircraft("UAL1", "B77W", landing, Along(landing, -5 * GeoMath.FeetPerNm));
        lead.IsOnGround = false;
        lead.Altitude = landing.ElevationFt + 1590;
        lead.IndicatedAirspeed = 140;
        lead.VerticalSpeed = -700;
        lead.Phases = WithPhase(landing, new FinalApproachPhase());
        lead.LastRunwayUse = Use(runway, 0, 40);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, 60, lead);
        Assert.Equal([new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", 120), Opposite("UAL1")], result.Blocks);
    }

    /// <summary>Gone from the other end and cleared for takeoff on the parallel, it closes for both.</summary>
    [Fact]
    public void OppositeLeaderClearedOnTheParallel_IsListedForBoth()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "28L");
        AircraftState lead = Aircraft("UAL1", "B77W", own, Along(own, 50));
        lead.Phases = WithPhase(own, ClearedInPosition());
        lead.LastRunwayUse = Use(Runway("SFO", "10L"), 0, 40);
        GateResult result = Evaluate(InPosition(runway, "B738"), runway, 60, lead);
        Assert.Equal([new GateBlock(GateBlockKind.Wake, "UAL1", "3-9-6.f", null), Opposite("UAL1") with { OpensAtSeconds = 220 }], result.Blocks);
    }
}

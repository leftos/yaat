using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>Wake turbulence left where the paths of two crossing runways meet (7110.65 3-9-8.b.4).</summary>
public partial class TakeoffGateTests
{
    /// <summary>1L crosses 28R 5,305 ft down: a B77W off the full length is airborne there, one that began 1,000 ft down is not.</summary>
    [Theory]
    [InlineData("B77W", "B738", 0, 120.0)]
    [InlineData("B77W", "B738", 1000, null)]
    [InlineData("B77W", "B738", 6000, null)]
    [InlineData("A388", "B738", 0, null)]
    [InlineData("B763", "B738", 0, 120.0)]
    [InlineData("B763", "B763", 0, null)]
    [InlineData("B752", "C172", 0, 120.0)]
    [InlineData("B738", "B738", 0, null)]
    [InlineData("B738", "C172", 0, null)]
    public void DepartureOffACrossingRunway_OwesWakeWhenAirborneAtTheCrossing(string lead, string follower, double startFt, double? opensAt)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = RolledFrom(Climbout(Runway("SFO", "1L"), Crosser, lead, 0), startFt);
        AssertClosesOnly(opensAt is not null, Evaluate(InPosition(runway, follower), runway, 60, other), CrossingWakeOf(opensAt));
        Assert.Empty(Evaluate(InPosition(runway, follower), runway, 120, other).Blocks);
    }

    /// <summary>A headwind shortens the ground run enough to be airborne at the crossing.</summary>
    [Fact]
    public void GroundRun_IsTheOneInTheWindOnTheCrossingRunway()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = RolledFrom(Climbout(own, Crosser, "B77W", 0), 1000);
        var wind = new Yaat.Sim.ControllerAi.SurfaceWind(own.TrueHeading.ToMagnetic(other.Declination).Degrees, 20, null, Variable: false);
        AssertOnly(EvaluateInWind(wind, InPosition(runway, "B738"), runway, 60, other), CrossingWakeOf(120));
    }

    /// <summary>Seen in the air before the crossing, it is airborne there whatever its type's ground run says.</summary>
    [Fact]
    public void DepartureSeenAirborneShortOfTheCrossing_IsNotOnTheGroundThere()
    {
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = ClimbingOut(own, "B77W", 4900, 160);
        other.LastRunwayUse = Use(own, Now - 36, Now - 1) with { RollStartedAlongFt = 1000 };
        CrossingWake wake = WakeRow(Runway("SFO", "28R"), other);
        Assert.False(wake.OnGroundAtCrossing);
        Assert.Equal(Now - 36, wake.ClockStartedAtSeconds);
    }

    /// <summary>1L crosses 28R 5,305 ft down: a heavy that lifted off short of it was airborne there, wherever it is now.</summary>
    [Theory]
    [InlineData(4900)]
    [InlineData(7000)]
    public void DepartureRecordedLiftingOffShortOfTheCrossing_OwesWakeBeforeAndAfterItPassesIt(double seenAtFt)
    {
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = ClimbingOut(own, "B77W", seenAtFt, 160);
        other.LastRunwayUse = Use(own, Now - 36, Now - 1) with { RollStartedAlongFt = 1000, AirborneAlongFt = 4900 };
        Assert.False(WakeRow(Runway("SFO", "28R"), other).OnGroundAtCrossing);
    }

    [Fact]
    public void DepartureRecordedLiftingOffPastTheCrossing_OwesNoWake()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = ClimbingOut(own, "B77W", 7000, 160);
        other.LastRunwayUse = Use(own, Now - 36, Now - 1) with { RollStartedAlongFt = 0, AirborneAlongFt = 6000 };
        Assert.True(WakeRow(runway, other).OnGroundAtCrossing);
        Assert.DoesNotContain(Evaluate(InPosition(runway, "B738"), runway, Now, other).Blocks, block => block.Kind == GateBlockKind.Wake);
    }

    /// <summary>
    /// A touch-and-go or stop-and-go airborne again: one that touched down short of the crossing was on the ground there if it lifted off past
    /// it; one that touched down past it flew over it on the way in; with no touchdown recorded, nothing places it there.
    /// </summary>
    [Theory]
    [InlineData(4000.0, 4900, 5000, false)]
    [InlineData(4000.0, 4900, 8000, false)]
    [InlineData(4000.0, 6000, 8000, true)]
    [InlineData(5600.0, 6000, 5000, false)]
    [InlineData(5600.0, 7000, 8000, false)]
    [InlineData(null, 4900, 5000, false)]
    [InlineData(null, 4900, 8000, false)]
    [InlineData(null, 6000, 8000, false)]
    public void TouchAndGoAirborneAgain_IsPlacedByItsTouchdownAndLiftoff(double? downFt, double upFt, double seenFt, bool onGround)
    {
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = ClimbingOut(own, "B77W", seenFt, 160);
        other.LastRunwayUse = Use(own, null, Now - 1) with { TouchedDownAlongFt = downFt, AirborneAlongFt = upFt };
        Assert.Equal(onGround, WakeRow(Runway("SFO", "28R"), other).OnGroundAtCrossing);
    }

    /// <summary>One that touched down past the crossing flew over it, so it owes its wake while it still rolls or stands past it.</summary>
    [Theory]
    [InlineData(4000.0, 4800, false, false)]
    [InlineData(4000.0, 5600, false, true)]
    [InlineData(4000.0, 5600, true, true)]
    [InlineData(6000.0, 4800, false, false)]
    [InlineData(6000.0, 6500, false, false)]
    [InlineData(6000.0, 6500, true, false)]
    [InlineData(null, 4800, false, false)]
    [InlineData(null, 5600, false, true)]
    [InlineData(null, 5600, true, true)]
    public void TouchAndGoOnTheRunway_OwesWakeUnlessItRolledOverTheCrossing(double? downFt, double alongFt, bool stopped, bool onGround)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        Phase phase = stopped ? new StopAndGoPhase() : new TouchAndGoPhase();
        AircraftState other = OnTheGround("1L", alongFt, stopped ? 0 : 100, phase);
        other.AircraftType = "B77W";
        other.LastRunwayUse = Use(Runway("SFO", "1L"), null, null) with { TouchedDownAlongFt = downFt };
        Assert.Equal(onGround, WakeRow(runway, other).OnGroundAtCrossing);
        IEnumerable<GateBlock> blocks = Evaluate(InPosition(runway, "B738"), runway, Now, other).Blocks;
        Assert.Equal(!onGround, blocks.Any(block => block.Kind == GateBlockKind.Wake));
    }

    /// <summary>A use from a snapshot with no touchdown place, taken in the roll, says nothing about where its liftoff puts it.</summary>
    [Fact]
    public void TouchAndGoRestoredWithNoTouchdownPlace_IsNotPlacedByItsLiftoff()
    {
        RunwayInfo own = Runway("SFO", "1L");
        AircraftState other = OnTheGround("1L", 6000, 100, new TouchAndGoPhase());
        other.AircraftType = "B77W";
        other.LastRunwayUse = LastRunwayUse.FromSnapshot(Use(own, null, null).ToSnapshot());

        GroundFrame.LiftOff(other, 150, own, Now);

        Assert.NotNull(other.LastRunwayUse?.AirborneAlongFt);
        Assert.False(WakeRow(Runway("SFO", "28R"), other).OnGroundAtCrossing);
    }

    /// <summary>With no takeoff roll recorded nothing places its liftoff, and the interval runs from when it flew.</summary>
    [Fact]
    public void LeadWithNoTakeoffRoll_OwesWakeFromItsLiftoff()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = Climbout(Runway("SFO", "1L"), Crosser, "B77W", 0);
        other.LastRunwayUse = Use(Runway("SFO", "1L"), null, 30);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, 60, other), CrossingWakeOf(150));
    }

    [Fact]
    public void LeadWithNoRecord_OwesWakeWithNoOpeningTime()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = JustAirborne(Runway("SFO", "1L"), Crosser, "B77W", 7000);
        Assert.Contains(CrossingWakeOf(null), Evaluate(InPosition(runway, "B738"), runway, Now, other).Blocks);
        Assert.False(WakeRow(runway, other).OnGroundAtCrossing);
    }

    [Theory]
    [InlineData(5000, false)]
    [InlineData(5400, true)]
    public void TouchAndGoOnTheGround_IsPlacedByWhereItIs(double alongFt, bool onGroundAtCrossing)
    {
        AircraftState other = OnTheGround("1L", alongFt, 100, new TouchAndGoPhase());
        other.LastRunwayUse = Use(Runway("SFO", "1L"), null, null);
        Assert.Equal(onGroundAtCrossing, WakeRow(Runway("SFO", "28R"), other).OnGroundAtCrossing);
    }

    /// <summary>Two departures that have not rolled must never each wait for the other's wake.</summary>
    [Fact]
    public void HeavyClearedAndNotRolling_ClosesByBeingAheadAlone()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", 50, 0, ClearedInPosition());
        other.AircraftType = "B77W";
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
        Assert.Null(Row(InPosition(runway, "B738"), runway, other)!.Wake);
    }

    [Fact]
    public void HeavyRejectingItsTakeoff_LeavesNoWake()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = OnTheGround("1L", 3000, 80, new RejectedTakeoffPhase(20));
        other.AircraftType = "B77W";
        other.LastRunwayUse = Use(Runway("SFO", "1L"), Now - 20, null);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), DepartingAhead(null));
    }

    [Fact]
    public void HeavyRollingOut_LeavesNoWake()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState other = OnTheGround("28R", 3000, 90, new LandingPhase());
        other.AircraftType = "B77W";
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), LanderAhead(null));
    }

    [Fact]
    public void HeavyOnTheDownwindAgainAfterItsGoAround_OwesTheWakeOfThatPass()
    {
        RunwayInfo runway = Runway("SFO", "1L");
        RunwayInfo own = Runway("SFO", "28R");
        AircraftState other = AirborneAt(own, "B77W", 0, 170, new FinalApproachPhase());
        other.Position = FollowTestHelpers.OffFinal(own, -1.5, 1.5);
        FollowTestHelpers.PutOnCircuit(other, own, PatternEntryLeg.Downwind);
        other.TrueHeading = other.TrueTrack = own.TrueHeading.ToReciprocal();
        other.LastRunwayUse = Use(own, null, Now - 60);
        AssertOnly(Evaluate(InPosition(runway, "B738"), runway, Now, other), CrossingWakeOf(Now + 60));
        Assert.Null(Row(InPosition(runway, "B738"), runway, other)!.Ahead);
    }

    [Theory]
    [InlineData(100, true)]
    [InlineData(179, true)]
    [InlineData(180, false)]
    public void HeavyThatArrivesAgain_KeepsTheWakeOfItsLastPassForThreeMinutes(double secondsAgo, bool hasWake)
    {
        RunwayInfo runway = Runway("SFO", "1L");
        AircraftState other = OnFinalTo(Runway("SFO", "28R"), "B77W", 8, 140);
        other.LastRunwayUse = Use(Runway("SFO", "28R"), null, Now - secondsAgo);
        CrossingTrafficRow row = Row(InPosition(runway, "B738"), runway, other)!;
        Assert.NotNull(row.Arrival);
        Assert.Null(row.Ahead);
        Assert.Equal(hasWake ? Now - secondsAgo : null, row.Wake?.ClockStartedAtSeconds);
    }

    /// <summary>A departure from 33 begins past the 28s' paths; one that flew over 33 crossed them on its final.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Oak33_LeavesWakeOnThe28sOnlyWhenItFlewIn(bool rolled, bool hasWake)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo own = Runway("OAK", "33");
        AircraftState other = ClimbingOut(own, "C172", 3000, 70);
        other.LastRunwayUse = Use(own, rolled ? Now - 40 : null, Now - 15);
        Assert.Equal(hasWake, Row(InPosition(runway, "C172"), runway, other)?.Wake is not null);
    }

    /// <summary>The paths of 30 and the 28s meet miles past their ends.</summary>
    [Fact]
    public void PathsThatCrossBeyondTheLimits_OweNoWake()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        Assert.Empty(Evaluate(InPosition(runway, "C172"), runway, 60, Climbout(Runway("OAK", "30"), Crosser, "B77W", 0)).Blocks);
    }

    private static GateBlock CrossingWakeOf(double? opensAt) => new(GateBlockKind.Wake, Crosser, "3-9-8.b.4", opensAt);

    private static CrossingWake WakeRow(RunwayInfo runway, AircraftState other)
    {
        CrossingWake? wake = Row(InPosition(runway, "B738"), runway, other)?.Wake;
        Assert.NotNull(wake);
        return wake;
    }
}

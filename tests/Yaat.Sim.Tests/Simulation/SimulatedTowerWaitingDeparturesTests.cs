using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The simulated tower's runway guard around departures that wait for their clearance at SFO, where 28R crosses 1L: whoever cannot move before a
/// waiting departure has gone holds nobody, and whoever can still get in front of it does.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerWaitingDeparturesTests
{
    private const string ToIntersectionL = "TAXI A L 28R";

    public SimulatedTowerWaitingDeparturesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// Lined up and waiting out a wake, a departure is not held by one that taxis behind it with a stored takeoff clearance, nor once that one
    /// has refused the clearance and holds at its bar, with automatic rejected takeoffs or without: it goes when the wake has run.
    /// </summary>
    [Theory]
    [InlineData(400, false)]
    [InlineData(2500, false)]
    [InlineData(400, true)]
    [InlineData(2500, true)]
    public void ClearedAircraftTaxiingThenRefusingBehindALinedUpDeparture_DoesNotHoldIt(double alongFt, bool refusesToRoll)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = refusesToRoll;
        AircraftState departure = room.LineUpAt("SWA300", "28R", alongFt);
        AircraftState behind = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        LeaveAWakeOn(room, "28R");
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);
        Assert.Contains("wake", room.ReasonToWait(departure, "28R"), StringComparison.Ordinal);

        bool refusedAtItsBar = false;
        bool wentUp = room.TickUntil(
            () =>
            {
                if (room.Cleared.Count == 0)
                {
                    refusedAtItsBar |= (behind.Phases?.CurrentPhase is HoldingShortPhase) && (behind.Ground.RefusedTakeoffAtSeconds is not null);
                    if (behind.Phases?.CurrentPhase is not (TakeoffPhase or RejectedTakeoffPhase))
                    {
                        Assert.DoesNotContain(behind.Callsign, room.ReasonToWait(departure, "28R") ?? "", StringComparison.Ordinal);
                    }
                }

                return !departure.IsOnGround;
            },
            500
        );
        Assert.True(wentUp, "never took off");
        Assert.True(refusedAtItsBar, "the other never refused its clearance at its bar");
        Assert.Equal([departure.Callsign], room.Cleared);
    }

    /// <summary>Behind a lined-up departure that waits, an aircraft holds it neither with a takeoff clearance nor without, in each phase.</summary>
    [Theory]
    [InlineData("lining up")]
    [InlineData("lined up")]
    [InlineData("lined up, cleared")]
    [InlineData("taking off")]
    [InlineData("holding in position")]
    public void StandingBehindALinedUpDeparture_HoldsNobody(string state)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState ahead = room.LineUpAt("SWA300", "28R", 2500);
        AircraftState behind = room.LineUpAt("SWA200", "28R", 100);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        SetStanding(behind, state);

        Assert.Null(room.ReasonToWait(ahead, "28R"));
        Assert.Null(room.ReasonToWait(crossing, "1L"));
    }

    /// <summary>A cleared heavy behind a lined-up departure owes nobody a wake yet, on the parallel runway either.</summary>
    [Fact]
    public void ClearedHeavyBehindALinedUpDeparture_HoldsNoDepartureOffTheParallel()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState parallel = room.HoldShortAt("SWA200", "28L", room.Bar("28L", 0));
        AircraftState heavy = room.LineUpAt("UAL900", "28R", 100);
        SetStanding(heavy, "lined up, cleared");
        AssertHeldBy(heavy, room.ReasonToWait(parallel, "28L"));

        room.LineUpAt("SWA300", "28R", 2500);
        Assert.Null(room.ReasonToWait(parallel, "28L"));
    }

    /// <summary>
    /// Behind a lined-up departure a lander rolling out and an aircraft crossing the runway hold it, and one cleared for takeoff holds a
    /// departure at a bar farther on, which it is about to roll past.
    /// </summary>
    [Theory]
    [InlineData("rolling out")]
    [InlineData("crossing")]
    [InlineData("cleared, with the departure at its bar")]
    public void MovingUpFromBehind_Holds(string state)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        bool atTheBar = state == "cleared, with the departure at its bar";
        AircraftState departure = atTheBar ? room.HoldShortAt("SWA300", "28R", room.Bar("28R", 2400)) : room.LineUpAt("SWA300", "28R", 2500);
        AircraftState behind = room.LineUpAt("SWA200", "28R", 100);
        switch (state)
        {
            case "rolling out":
                behind.Phases = InPhase(new LandingPhase());
                behind.IndicatedAirspeed = 60;
                break;
            case "crossing":
                var across = new TrueHeading(SfoDepartureRoom.Runway("28R").TrueHeading.Degrees + 90);
                behind.TrueHeading = across;
                behind.TrueTrack = across;
                behind.Phases = InPhase(new CrossingRunwayPhase(room.Bar("28R", 0).Id, room.Bar("28L", 0).Id, "28R"));
                break;
            default:
                SetStanding(behind, "lined up, cleared");
                break;
        }

        AssertHeldBy(behind, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>A departure at a bar farther on goes after the one that was cleared at the runway end behind it.</summary>
    [Fact]
    public void AtTheBarAheadOfOneClearedToRoll_GoesAfterIt()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 2400));
        AircraftState rolling = room.LineUpAt("SWA200", "28R", 100);
        room.Send(rolling.Callsign, "CTO");
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 300), "never cleared");
        Assert.False(rolling.IsOnGround, "cleared before the one behind had gone past");
        Assert.True(room.TickUntil(() => !departure.IsOnGround, 200), "never took off");
    }

    /// <summary>
    /// On its way to a start 300 ft ahead of a lined-up departure, an aircraft with a stored takeoff clearance can still get in front: it holds
    /// that departure, and one on the crossing runway too.
    /// </summary>
    [Fact]
    public void StartJustAheadOfALinedUpDeparture_HoldsItAndTheCrossingRunway()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        AircraftState linedUp = room.LineUpAt("SWA300", "28R", StartFt(room, other) - 300);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));

        AssertHeldBy(other, room.ReasonToWait(linedUp, "28R"));
        AssertHeldBy(other, room.ReasonToWait(crossing, "1L"));
    }

    /// <summary>
    /// The one whose start is ahead takes off first, and the lined-up departure after it: 300 ft, as nearer than that the two do not fit and the
    /// ground conflict detector all but stops the one turning on.
    /// </summary>
    [Fact]
    public void StartAheadOfALinedUpDeparture_GoesFirst_ThenTheDeparture()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        AircraftState linedUp = room.LineUpAt("SWA300", "28R", StartFt(room, other) - 300);
        SfoDepartureRoom.MakeDue(linedUp, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 400), $"never cleared: {room.ReasonToWait(linedUp, "28R")}");
        Assert.False(other.IsOnGround, "cleared before the one ahead had gone");
        Assert.True(room.TickUntil(() => !linedUp.IsOnGround, 200), "never took off");
    }

    /// <summary>
    /// Lined up on two crossing runways, each with a cleared aircraft behind it, at first still taxiing or already on the runway: one of the
    /// two goes, then the other.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinedUpOnCrossingRunwaysWithClearedAircraftBehind_BothTakeOff(bool standing)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState one = room.LineUpAt("SWA300", "28R", 900);
        AircraftState two = room.LineUpAt("UAL900", "1L", 900);
        two.AircraftType = "B738";
        AircraftState[] followers = standing
            ? [room.LineUpAt("SWA200", "28R", 100), room.LineUpAt("SWA400", "1L", 100)]
            : [room.TaxiTowards("SWA200", "28R", "CTO", 20), room.TaxiTowards("SWA400", "1L", "CTO", 20)];
        if (standing)
        {
            Array.ForEach(followers, follower => SetStanding(follower, "lined up, cleared"));
        }

        Assert.Null(room.ReasonToWait(one, "28R"));
        Assert.Null(room.ReasonToWait(two, "1L"));
        SfoDepartureRoom.MakeDue(one, room.Now + 1, released: true);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 30), "both waited");
        Assert.Single(room.Cleared);
        Assert.True(room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 600), "one of the two never took off");
        Assert.Equal(2, room.Cleared.Count);
    }

    /// <summary>
    /// At a 1L bar a departure is held by neither the one lined up on 28R nor the cleared one behind that, which then waits for it.
    /// </summary>
    [Fact]
    public void AtTheBarOfTheCrossingRunway_IsHeldByNeitherTheLinedUpOneNorItsFollower()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState linedUp = room.LineUpAt("SWA300", "28R", 900);
        SetStanding(room.LineUpAt("SWA200", "28R", 100), "lined up, cleared");
        AircraftState departure = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        Assert.Null(room.ReasonToWait(departure, "1L"));

        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: true);
        SfoDepartureRoom.MakeDue(linedUp, room.Now + 2, released: true);
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 30), "neither was cleared");
        Assert.Equal([departure.Callsign], room.Cleared);
        AssertHeldBy(departure, room.ReasonToWait(linedUp, "28R"));
        Assert.True(room.TickUntil(() => !departure.IsOnGround && !linedUp.IsOnGround, 600), "not both took off");
    }

    /// <summary>Node ids repeat across airports: a departure waiting at another airport's bar of the same id has nobody here behind it.</summary>
    [Fact]
    public void WaitingAtABarOfTheSameIdElsewhere_LeavesTheTaxierCounted()
    {
        if ((SfoDepartureRoom.Load(null) is not { } room) || (new TestAirportGroundData().GetLayout("OAK") is not { } oak))
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 500));
        AircraftState elsewhere = room.HoldShortAt("SWA400", "28R", room.DepartureBarOf(other));
        Assert.Null(room.ReasonToWait(departure, "28R"));

        elsewhere.Ground.Layout = oak;
        elsewhere.Position = oak.Nodes.Values.First().Position;
        elsewhere.Phases!.AssignedRunway = NavigationDatabase.Instance.GetRunway("OAK", "28R");
        AssertHeldBy(other, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>
    /// The reach behind a heavy covers its interval, which runs from its takeoff, and the time from the clearance to that takeoff: at the bar at
    /// full length it holds for one still 215 seconds from an intersection.
    /// </summary>
    [Fact]
    public void WakeOfAHeavyAtFullLength_ReachesOneFarFromAnIntersection()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiVia("SWA300", "TAXI B Q 28R", "CTO", 215);
        AircraftState heavy = room.HoldShortAt("UAL900", "28R", room.Bar("28R", 0));

        AssertHeldBy(other, room.ReasonToWait(heavy, "28R"));
    }

    /// <summary>
    /// Behind one that yields to the departure, an aircraft bound for another bar is stuck once it stands; while it still rolls along it can
    /// get there.
    /// </summary>
    [Theory]
    [InlineData(15, true)]
    [InlineData(0, false)]
    public void BehindOneThatYieldsToTheDeparture_HoldsOnlyWhileItRolls(double speedKts, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 500));
        room.Aircraft("SWA400").Ground.AutoYieldTarget = departure.Callsign;
        other.Ground.AutoYieldTarget = "SWA400";
        other.IndicatedAirspeed = speedKts;

        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>
    /// Before a crossing of the departure's runway a cleared taxier holds it, standing as well as rolling: that it stands says nothing of whom
    /// it stands for.
    /// </summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 15)]
    [InlineData(false, 0)]
    [InlineData(false, 15)]
    public void TaxierBeforeACrossingOfTheRunway_Holds(bool linedUp, double speedKts)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState taxier = TaxierBeforeRunway1L(room, 8);
        AircraftState departure = linedUp ? room.LineUpAt("SWA300", "1L", 100) : room.HoldShortAt("SWA300", "1L", room.Bar("1L", 0));
        taxier.IndicatedAirspeed = speedKts;

        AssertHeldBy(taxier, room.ReasonToWait(departure, "1L"));
    }

    /// <summary>
    /// A runway spawn stands at the runway end, behind the start of a roll from the full-length bar: it does not wait for a cleared aircraft on
    /// its way there, and takes off at once.
    /// </summary>
    [Theory]
    [InlineData("28R")]
    [InlineData("28L")]
    [InlineData("1L")]
    [InlineData("1R")]
    public void RunwaySpawn_IsNotHeldByOneOnItsWayToTheFullLengthBar(string designator)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", designator, "CTO", 20);
        AircraftState spawn = room.LineUpAt("SWA300", designator, 0);
        SfoDepartureRoom.MakeDue(spawn, room.Now, released: true);
        Assert.Null(room.ReasonToWait(spawn, designator));

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 5), "not cleared at once");
        Assert.True(room.TickUntil(() => !spawn.IsOnGround, 100), "never took off");
        Assert.True(other.IsOnGround, "the other went first");
        Assert.True(room.TickUntil(() => !other.IsOnGround, 200), "the other never took off");
    }

    /// <summary>
    /// The same when the spawn waits out a wake first and the other gets to the runway meanwhile: it refuses its clearance and holds at its bar, the
    /// spawn is cleared when the wake has run and takes off, and the other is cleared again after it.
    /// </summary>
    [Theory]
    [InlineData("28R")]
    [InlineData("28L")]
    [InlineData("1L")]
    [InlineData("1R")]
    public void RunwaySpawnWaitingOutAWake_IsNotHeldByOneThatReachesTheRunwayMeanwhile(string designator)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", designator, "CTO", 20);
        AircraftState spawn = room.LineUpAt("SWA300", designator, 0);
        LeaveAWakeOn(room, designator);
        SfoDepartureRoom.MakeDue(spawn, room.Now, released: true);

        Assert.True(
            room.TickUntil(() => (other.Phases?.CurrentPhase is HoldingShortPhase) && (other.Ground.RefusedTakeoffAtSeconds is not null), 80),
            "the other never refused its clearance at its bar"
        );
        Assert.Empty(room.Cleared);
        Assert.Contains("wake", room.ReasonToWait(spawn, designator), StringComparison.Ordinal);
        Assert.True(room.TickUntil(() => !spawn.IsOnGround, 200), $"never took off: {room.ReasonToWait(spawn, designator)}");
        Assert.True(other.IsOnGround, "the other went first");
        Assert.True(room.TickUntil(() => !other.IsOnGround, 200), "the other never took off");
    }

    /// <summary>
    /// Lining up from the full-length bar, an aircraft has no room ahead of a runway spawn at the runway end: it holds neither the spawn nor a
    /// departure on the crossing runway, with a takeoff clearance or without.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiningUpAtTheFullLengthBar_HoldsNeitherARunwaySpawnNorTheCrossingRunway(bool cleared)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState spawn = room.LineUpAt("SWA300", "28R", 0);
        AircraftState other = room.LineUpAt("SWA200", "28R", 0);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        LineUpFrom(other, room.Bar("28R", 0), cleared);

        Assert.Null(room.ReasonToWait(spawn, "28R"));
        Assert.Null(room.ReasonToWait(crossing, "1L"));
    }

    /// <summary>
    /// Runway spawns at the ends of two crossing runways, each with a cleared aircraft on its way behind it: one goes, then the other.
    /// </summary>
    [Fact]
    public void RunwaySpawnsOnCrossingRunwaysWithClearedAircraftBehind_DoNotStopEachOther()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState one = room.LineUpAt("SWA300", "28R", 0);
        AircraftState two = room.LineUpAt("UAL900", "1L", 0);
        two.AircraftType = "B738";
        room.TaxiTowards("SWA200", "28R", "CTO", 60);
        room.TaxiTowards("SWA400", "1L", "CTO", 60);
        SfoDepartureRoom.MakeDue(one, room.Now + 1, released: true);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 10), "both waited");
        Assert.Single(room.Cleared);
        Assert.True(room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 300), "one of the two never took off");
    }

    /// <summary>
    /// At a 1L bar a departure is held neither by a runway spawn at the end of 28R nor by the cleared aircraft on its way behind that.
    /// </summary>
    [Fact]
    public void AtTheBarOfTheCrossingRunway_IsHeldByNeitherTheRunwaySpawnNorItsFollower()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        AssertHeldBy(other, room.ReasonToWait(departure, "1L"));

        room.LineUpAt("SWA300", "28R", 0);
        Assert.Null(room.ReasonToWait(departure, "1L"));
    }

    /// <summary>
    /// With just the room to line up ahead of a waiting departure, an aircraft gets off within two minutes and the departure waits for it: the
    /// ground conflict detector does not stop it on its way onto the centreline.
    /// </summary>
    [Theory]
    [InlineData("B738", "B738")]
    [InlineData("B738", "B77W")]
    [InlineData("C172", "B738")]
    public void RoomToLineUpAhead_IsEnoughToGoFirst(string aheadType, string linedUpType)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.Aircraft("SWA200").AircraftType = aheadType;
        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        double roomFt =
            ((AircraftFootprint.ResolveWingspanFt(aheadType) + AircraftFootprint.ResolveWingspanFt(linedUpType)) / 2)
            + GroundOutlineSweep.WingtipBufferFt
            + RollStart.LineUpAdvanceFt;
        AircraftState linedUp = LineUpBehindTheStartOf(room, other, roomFt + 1, linedUpType);
        SfoDepartureRoom.MakeDue(linedUp, room.Now, released: true);
        AssertHeldBy(other, room.ReasonToWait(linedUp, "28R"));

        Assert.True(room.TickUntil(() => !other.IsOnGround, 120), "the one ahead never took off");
        Assert.Empty(room.Cleared);
    }

    /// <summary>A B738 can turn on 250 ft ahead of another, so that one waits for it.</summary>
    [Fact]
    public void B738StartingJustFarEnoughAheadOfAnother_GoesFirst()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        AircraftState linedUp = LineUpBehindTheStartOf(room, other, 250, "B738");
        SfoDepartureRoom.MakeDue(linedUp, room.Now, released: true);
        AssertHeldBy(other, room.ReasonToWait(linedUp, "28R"));

        Assert.True(room.TickUntil(() => !other.IsOnGround, 120), "the one ahead never took off");
        Assert.Empty(room.Cleared);
        Assert.True(room.TickUntil(() => !linedUp.IsOnGround, 200), "the lined-up one never took off");
    }

    /// <summary>An A388 has no room to turn on 375 ft ahead of another, whose wings are in its way, so that one goes first.</summary>
    [Fact]
    public void A388StartingTooCloseAheadOfAnother_GoesAfterIt()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.Aircraft("SWA200").AircraftType = "A388";
        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        AircraftState linedUp = LineUpBehindTheStartOf(room, other, 375, "A388");
        SfoDepartureRoom.MakeDue(linedUp, room.Now, released: true);

        Assert.True(room.TickUntil(() => !linedUp.IsOnGround, 200), $"never took off: {room.ReasonToWait(linedUp, "28R")}");
        Assert.True(other.IsOnGround, "the other went first");
        Assert.True(room.TickUntil(() => !other.IsOnGround, 400), "the other never took off");
    }

    /// <summary>
    /// A start 150 ft ahead of a lined-up departure leaves no room to line up in front of it: the departure goes first, held neither by the
    /// aircraft on its way there nor holding the crossing runway through it.
    /// </summary>
    [Fact]
    public void StartWithoutRoomAheadOfALinedUpDeparture_GoesAfterIt()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 25);
        AircraftState linedUp = room.LineUpAt("SWA300", "28R", StartFt(room, other) - 150);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        Assert.Null(room.ReasonToWait(linedUp, "28R"));
        Assert.Null(room.ReasonToWait(crossing, "1L"));

        SfoDepartureRoom.MakeDue(linedUp, room.Now, released: true);
        Assert.True(room.TickUntil(() => !linedUp.IsOnGround, 100), "never took off");
        Assert.True(other.IsOnGround, "the other went first");
        Assert.True(room.TickUntil(() => !other.IsOnGround, 200), "the other never took off");
    }

    /// <summary>
    /// Standing behind a lined-up departure of 28R, but on its intersection with 1L, an aircraft holds a 1L departure: that one's roll would run
    /// into it.
    /// </summary>
    [Theory]
    [InlineData("holding in position")]
    [InlineData("lined up")]
    [InlineData("lined up, cleared")]
    [InlineData("lining up")]
    [InlineData("taking off")]
    public void StandingBehindALinedUpDepartureOnTheIntersection_HoldsTheCrossingRunway(string state)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        double intersectionFt = SfoDepartureRoom.IntersectionFt("28R", "1L");
        AircraftState ahead = room.LineUpAt("SWA300", "28R", intersectionFt + 1000);
        AircraftState onIt = room.LineUpAt("SWA200", "28R", intersectionFt);
        AircraftState departure = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        SetStanding(onIt, state);

        Assert.Null(room.ReasonToWait(ahead, "28R"));
        AssertHeldBy(onIt, room.ReasonToWait(departure, "1L"));
    }

    /// <summary>
    /// Tail to tail on one runway: one cleared for takeoff from the other end can roll at once, so the lined-up departure and one on the crossing
    /// runway wait for it, and all get off.
    /// </summary>
    [Fact]
    public void ClearedTailToTailFromTheOtherEnd_HoldsTheDepartureAndTheCrossingRunway()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        (AircraftState departure, AircraftState other) = TailToTail(room);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        Assert.Null(room.ReasonToWait(departure, "28R"));

        SetStanding(other, "lined up, cleared");
        AssertHeldBy(other, room.ReasonToWait(departure, "28R"));
        AssertHeldBy(other, room.ReasonToWait(crossing, "1L"));

        SfoDepartureRoom.MakeDue(departure, room.Now, released: true);
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 300), "never cleared");
        Assert.False(other.IsOnGround, "cleared before the one from the other end had gone");
        Assert.True(room.TickUntil(() => !departure.IsOnGround, 200), "never took off");
    }

    /// <summary>In its takeoff from the other end, standing or rolling, an aircraft holds as well.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(40)]
    public void TakingOffTailToTailFromTheOtherEnd_HoldsTheDeparture(double speedKts)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        (AircraftState departure, AircraftState other) = TailToTail(room);
        SetStanding(other, "taking off");
        other.IndicatedAirspeed = speedKts;

        AssertHeldBy(other, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>Tail to tail with no clearance for either, both due: one goes, and the other once it has gone.</summary>
    [Fact]
    public void LinedUpTailToTail_OneGoesThenTheOther()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        (AircraftState one, AircraftState two) = TailToTail(room);
        SfoDepartureRoom.MakeDue(one, room.Now + 1, released: true);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, released: true);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 30), "both waited");
        AircraftState first = room.Aircraft(Assert.Single(room.Cleared));
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 300), "the second was never cleared");
        Assert.False(first.IsOnGround, "the second was cleared before the first had gone");
        Assert.True(room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 200), "one of the two never took off");
    }

    /// <summary>Rolling behind a lined-up departure an aircraft holds it and one on the crossing runway: it does not stand behind it.</summary>
    [Fact]
    public void RollingBehindALinedUpDeparture_HoldsItAndTheCrossingRunway()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState linedUp = room.LineUpAt("SWA300", "28R", 6000);
        AircraftState rolling = room.LineUpAt("SWA200", "28R", 1500);
        AircraftState crossing = room.HoldShortAt("SWA400", "1L", room.Bar("1L", 0));
        SetStanding(rolling, "taking off");
        rolling.IndicatedAirspeed = 100;

        AssertHeldBy(rolling, room.ReasonToWait(linedUp, "28R"));
        AssertHeldBy(rolling, room.ReasonToWait(crossing, "1L"));
    }

    /// <summary>Two lined up on one runway with their tails to each other and no clearance, the second from the end of 10L.</summary>
    private static (AircraftState From28R, AircraftState From10L) TailToTail(SfoDepartureRoom room)
    {
        double lengthFt = SfoDepartureRoom.Runway("28R").PavementLengthFt;
        double from28RFt = SfoDepartureRoom.IntersectionFt("28R", "1L") + 1200;
        return (room.LineUpAt("SWA300", "28R", from28RFt), room.LineUpAt("SWA200", "10L", lengthFt - from28RFt + 400));
    }

    /// <summary>Turns the lined-up aircraft into one that has just begun to line up from <paramref name="bar"/>, across the runway.</summary>
    private static void LineUpFrom(AircraftState aircraft, GroundNode bar, bool cleared)
    {
        if (cleared)
        {
            aircraft.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single().SatisfyClearance(ClearanceType.ClearedForTakeoff);
        }

        SetStanding(aircraft, "lining up");
        RunwayInfo runway = aircraft.Phases!.AssignedRunway!;
        aircraft.Position = bar.Position;
        aircraft.TrueHeading = new TrueHeading(
            GeoMath.BearingTo(bar.Position, GateTraffic.PointAlong(runway, GateTraffic.AlongFt(bar.Position, runway)))
        );
        aircraft.TrueTrack = aircraft.TrueHeading;
    }

    /// <summary>On its way to 28R at taxiway L with a takeoff clearance, before its crossing of 1L.</summary>
    private static AircraftState TaxierBeforeRunway1L(SfoDepartureRoom room, double secondsBefore)
    {
        AircraftState taxier = room.TaxiVia("SWA200", ToIntersectionL, "CTO", 10);
        HoldShortPoint crossing = taxier.Ground.AssignedTaxiRoute!.HoldShortPoints.Single(point => point.TargetName == "01L/19R");
        SfoDepartureRoom.PutBefore(taxier, room.Layout.Nodes[crossing.NodeId], secondsBefore);
        return taxier;
    }

    /// <summary>A heavy has just left the runway and is out of the way, its wake still to run.</summary>
    private static void LeaveAWakeOn(SfoDepartureRoom room, string designator)
    {
        RunwayInfo runway = SfoDepartureRoom.Runway(designator);
        room.Aircraft("UAL900").LastRunwayUse = new LastRunwayUse(runway.AirportId, runway.Designator, room.Now - 36, room.Now, 0);
    }

    /// <summary>Feet down 28R where the roll of an aircraft on its way there starts: 100 ft past its bar, once turned onto the centreline.</summary>
    private static double StartFt(SfoDepartureRoom room, AircraftState aircraft) =>
        GateTraffic.AlongFt(room.DepartureBarOf(aircraft).Position, SfoDepartureRoom.Runway("28R")) + 100;

    /// <summary>
    /// Lines SWA300 up on 28R, as a <paramref name="type"/>, <paramref name="gapFt"/> before the start of the roll of <paramref name="other"/>,
    /// by the distance down the runway the guard reads, which is a few feet more than the one projected.
    /// </summary>
    private static AircraftState LineUpBehindTheStartOf(SfoDepartureRoom room, AircraftState other, double gapFt, string type)
    {
        RunwayInfo runway = SfoDepartureRoom.Runway("28R");
        double alongFt = StartFt(room, other) - gapFt;
        double excessFt = GateTraffic.AlongFt(GateTraffic.PointAlong(runway, alongFt), runway) - alongFt;
        AircraftState linedUp = room.LineUpAt("SWA300", "28R", alongFt - excessFt);
        linedUp.AircraftType = type;
        return linedUp;
    }

    private static void SetStanding(AircraftState aircraft, string state)
    {
        LinedUpAndWaitingPhase waiting = aircraft.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single();
        switch (state)
        {
            case "lined up":
                break;
            case "lined up, cleared":
                waiting.SatisfyClearance(ClearanceType.ClearedForTakeoff);
                break;
            case "lining up":
                aircraft.Phases = InPhase(new LineUpPhase(), aircraft.Phases.AssignedRunway!, waiting, new TakeoffPhase());
                break;
            case "taking off":
                aircraft.Phases = InPhase(new TakeoffPhase(), aircraft.Phases.AssignedRunway!);
                break;
            case "holding in position":
                aircraft.Phases = InPhase(new HoldingInPositionPhase(), aircraft.Phases.AssignedRunway!);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "no such state");
        }
    }

    private static PhaseList InPhase(Phase current) => InPhase(current, SfoDepartureRoom.Runway("28R"));

    private static PhaseList InPhase(Phase current, RunwayInfo runway, params Phase[] after)
    {
        current.Status = PhaseStatus.Active;
        var phases = new PhaseList { AssignedRunway = runway };
        phases.Add(current);
        Array.ForEach(after, phases.Add);
        return phases;
    }

    private static void AssertHeldBy(AircraftState? holder, string? reason)
    {
        if (holder is null)
        {
            Assert.Null(reason);
            return;
        }

        Assert.NotNull(reason);
        Assert.Contains(holder.Callsign, reason, StringComparison.Ordinal);
    }
}

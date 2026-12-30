using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The simulated tower's runway guard between two departures at SFO, where 28R crosses 1L: one cleared and not yet gone on the crossing
/// runway, one on its way to its bar with a stored takeoff clearance, and two lined up on one runway.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerTwoDeparturesTests
{
    public SimulatedTowerTwoDeparturesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>Due in the same second on 28R and 1L: one goes, and the other once the first is past the intersection.</summary>
    [Fact]
    public void DueTogetherOnCrossingRunways_TheSecondWaitsForTheIntersection()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState one = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState two = room.HoldShortAt("SWA300", "1L", room.Bar("1L", 0));
        double dueAt = room.Now + 25;
        SfoDepartureRoom.MakeDue(one, dueAt, released: false);
        SfoDepartureRoom.MakeDue(two, dueAt, released: false);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), "neither was cleared");
        string first = Assert.Single(room.Cleared);
        (AircraftState leader, string own, string crossed) = (first == one.Callsign) ? (one, "28R", "1L") : (two, "1L", "28R");

        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 300), "the second was never cleared");
        double alongFt = GateTraffic.AlongFt(leader.Position, SfoDepartureRoom.Runway(own));
        Assert.True(alongFt > SfoDepartureRoom.IntersectionFt(own, crossed), $"the first was {alongFt:0} ft down {own} when the second was cleared");
    }

    /// <summary>
    /// At its bar on the crossing runway a takeoff clearance holds the departure from the moment it is issued, while the pilot has yet to
    /// react as well as taken; a line-up clearance does not.
    /// </summary>
    [Theory]
    [InlineData("CTO", false, true)]
    [InlineData("CTO", true, true)]
    [InlineData("LUAW", false, false)]
    [InlineData("LUAW", true, false)]
    public void ClearedAtItsBarOnTheCrossingRunway_HoldsForATakeoffOnly(string command, bool taken, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState other = room.HoldShortAt("SWA300", "1L", room.Bar("1L", 0));
        Assert.Null(room.ReasonToWait(departure, "28R"));

        if (taken)
        {
            room.Send(other.Callsign, command);
        }
        else
        {
            ParsedCommand pending = command == "CTO" ? new ClearedForTakeoffCommand(new DefaultDeparture()) : new LineUpAndWaitCommand();
            other.DeferredDispatches.Add(new DeferredDispatch(4, new CompoundCommand([new ParsedBlock(null, [pending])])) { IsReactionDelay = true });
        }

        Assert.IsType<HoldingShortPhase>(other.Phases!.CurrentPhase);
        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>
    /// Turning onto 1L or lined up there, heading across it or along it, an aircraft holds the 28R departure when it is cleared for takeoff
    /// and not without: across the runway its track points nearer to 19R, from whose end it would be past the intersection.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void OnTheCrossingRunway_HoldsOnlyWhenClearedForTakeoff(bool liningUp, bool cleared)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState other = room.LineUpAt("SWA300", "1L", 100);
        if (liningUp)
        {
            var across = new TrueHeading(SfoDepartureRoom.Runway("1L").TrueHeading.Degrees - 91);
            other.TrueHeading = across;
            other.TrueTrack = across;
            PhaseList phases = new() { AssignedRunway = SfoDepartureRoom.Runway("1L") };
            phases.Add(new LineUpPhase { Status = PhaseStatus.Active });
            phases.Add(new LinedUpAndWaitingPhase());
            phases.Add(new TakeoffPhase());
            other.Phases = phases;
        }

        if (cleared)
        {
            other.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single().SatisfyClearance(ClearanceType.ClearedForTakeoff);
        }

        AssertHeldBy(cleared ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>A start beyond the intersection, the departure's or the other's, takes the crossing runway out of the question.</summary>
    [Fact]
    public void StartBeyondTheIntersection_IsNotHeldByTheCrossingRunway()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt("SWA200", "28R", room.Bar("28R", 500));
        AircraftState other = room.HoldShortAt("SWA300", "1L", room.Bar("1L", 0));
        room.Send(other.Callsign, "CTO");
        AssertHeldBy(other, room.ReasonToWait(departure, "28R"));

        room.HoldShortAt(departure.Callsign, "28R", room.Bar("28R", SfoDepartureRoom.IntersectionFt("28R", "1L") + 300));
        Assert.Null(room.ReasonToWait(departure, "28R"));

        room.HoldShortAt(departure.Callsign, "28R", room.Bar("28R", 500));
        room.HoldShortAt(other.Callsign, "1L", room.Bar("1L", SfoDepartureRoom.IntersectionFt("1L", "28R") + 300));
        room.Send(other.Callsign, "CTO");
        Assert.Null(room.ReasonToWait(departure, "28R"));
    }

    /// <summary>
    /// On its way to another bar of 28R, or to 1L, with a takeoff clearance stored, an aircraft holds the departure from 90 seconds of taxi
    /// before its bar on.
    /// </summary>
    [Theory]
    [InlineData("28R", 20, true)]
    [InlineData("28R", 89, true)]
    [InlineData("28R", 91, false)]
    [InlineData("1L", 20, true)]
    [InlineData("1L", 91, false)]
    public void StoredTakeoffClearance_HoldsWithinItsReach(string runway, double seconds, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards(runway == "28R" ? "SWA200" : "SWA400", runway, "CTO", seconds);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 500));

        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>
    /// A heavy departure's wake would hold the one on its way for two minutes, from its roll behind the same start and from its takeoff at an
    /// intersection. The reach takes the later for both: that interval, 26 seconds to line up, 35.6 seconds of a B77W's roll to its liftoff and a
    /// margin of 30.
    /// </summary>
    [Theory]
    [InlineData("UAL900", 120 + 26 + 35.6 + 30 - 1, true)]
    [InlineData("UAL900", 120 + 26 + 35.6 + 30 + 1, false)]
    [InlineData("SWA200", 149, false)]
    public void WakeOfTheJudgedDeparture_ExtendsTheReach(string judged, double seconds, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA300", "28R", "CTO", seconds);
        AircraftState departure = room.HoldShortAt(judged, "28R", room.Bar("28R", 500));

        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>What an aircraft 20 seconds from another bar of 28R is, and whether its stored takeoff clearance still holds the departure.</summary>
    [Theory]
    [InlineData("as cleared", true)]
    [InlineData("told to hold position", true)]
    [InlineData("to the same bar", false)]
    [InlineData("yielding to the departure", false)]
    [InlineData("yielding to one that yields to the departure", false)]
    [InlineData("held for release", false)]
    [InlineData("without a route", false)]
    [InlineData("before an uncleared runway bar", false)]
    [InlineData("cleared to line up only", false)]
    public void StoredTakeoffClearance_HoldsOnlyWhenItCanBeUsed(string state, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", "28R", state == "cleared to line up only" ? "LUAW" : "CTO", 20);
        GroundNode bar = (state == "to the same bar") ? room.DepartureBarOf(other) : room.Bar("28R", 500);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", bar);
        switch (state)
        {
            case "told to hold position":
                room.Send(other.Callsign, "HOLD");
                break;
            case "yielding to the departure":
                other.Ground.AutoYieldTarget = departure.Callsign;
                break;
            case "yielding to one that yields to the departure":
                other.Ground.AutoYieldTarget = "SWA400";
                room.Aircraft("SWA400").Ground.AutoYieldTarget = departure.Callsign;
                break;
            case "held for release":
                other.Ground.HeldForRelease = true;
                break;
            case "without a route":
                other.Ground.AssignedTaxiRoute = null;
                break;
            case "before an uncleared runway bar":
                other.Ground.AssignedTaxiRoute!.HoldShortPoints.Last(point => point.Reason == HoldShortReason.RunwayCrossing).IsCleared = false;
                break;
            default:
                break;
        }

        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>A stored clearance for the crossing runway holds nobody whose start, or its own, lies beyond the intersection.</summary>
    [Fact]
    public void StoredTakeoffClearanceForTheCrossingRunway_DoesNotHoldAStartBeyondIt()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA400", "1L", "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 500));
        AssertHeldBy(other, room.ReasonToWait(departure, "28R"));

        room.HoldShortAt(departure.Callsign, "28R", room.Bar("28R", SfoDepartureRoom.IntersectionFt("28R", "1L") + 300));
        Assert.Null(room.ReasonToWait(departure, "28R"));
    }

    /// <summary>The one on its way takes off on the clearance it has; the departure that waited for it goes after it.</summary>
    [Fact]
    public void StoredTakeoffClearance_IsUsedAndNeverWithdrawn()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        AircraftState departure = room.HoldShortAt("SWA300", "28R", room.Bar("28R", 500));
        SfoDepartureRoom.MakeDue(departure, room.Now + 1, released: false);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 400), "the waiting departure was never cleared");
        Assert.Equal([departure.Callsign], room.Cleared);
        Assert.False(other.IsOnGround, "cleared before the one on its way had gone");
        Assert.NotNull(other.LastRunwayUse?.AirborneAtSeconds);
    }

    /// <summary>
    /// Two queues, at the bars of 28R and 1L, each with a cleared aircraft stuck behind one that waits for its own clearance: neither first
    /// one waits for the aircraft behind the other, and both take off.
    /// </summary>
    [Fact]
    public void TwoQueuesWithStoredClearancesBehind_DoNotStopEachOther()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState behindOne = room.TaxiTowards("SWA200", "28R", "CTO", 20);
        AircraftState behindTwo = room.TaxiTowards("SWA400", "1L", "CTO", 20);
        AircraftState one = room.HoldShortAt("SWA300", "28R", room.DepartureBarOf(behindOne));
        AircraftState two = room.HoldShortAt("UAL900", "1L", room.DepartureBarOf(behindTwo));
        two.AircraftType = "B738";
        Assert.Null(room.ReasonToWait(one, "28R"));
        Assert.Null(room.ReasonToWait(two, "1L"));

        SfoDepartureRoom.MakeDue(one, room.Now + 1, released: false);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, released: false);

        Assert.True(room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 600), "the two queues stopped each other");
    }

    /// <summary>Lined up at full length and at an intersection of 28R, both due: the one ahead goes, then the other.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoLinedUpOnOneRunway_TheOneAheadGoesFirst(bool released)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState behind = room.LineUpAt("SWA200", "28R", 100);
        AircraftState ahead = room.LineUpAt("SWA300", "28R", 2500);
        SfoDepartureRoom.MakeDue(behind, room.Now + 2, released);
        SfoDepartureRoom.MakeDue(ahead, room.Now + 2, released);

        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 30), "neither was cleared");
        Assert.Equal([ahead.Callsign], room.Cleared);
        Assert.True(room.TickUntil(() => room.Cleared.Count == 2, 300), "the one behind was never cleared");
        Assert.False(ahead.IsOnGround, "the one behind was cleared before the one ahead had gone");
    }

    /// <summary>An aircraft lined up that does not wait for the simulated tower holds the departure from ahead of it, and not from behind.</summary>
    [Theory]
    [InlineData(100, false)]
    [InlineData(4000, true)]
    public void LinedUpButNotForTheSimulatedTower_HoldsOnlyFromAhead(double alongFt, bool holds)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState other = room.LineUpAt("SWA200", "28R", alongFt);
        AircraftState departure = room.LineUpAt("SWA300", "28R", 2500);
        SfoDepartureRoom.MakeDue(departure, room.Now, released: false);

        AssertHeldBy(holds ? other : null, room.ReasonToWait(departure, "28R"));
    }

    /// <summary>Lined up nose to nose at both ends of the runway neither is cleared, and each wait is logged once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LinedUpNoseToNose_BothWaitAndAreLoggedOnce(bool released)
    {
        var log = new DebugLogCapture(["waits for its takeoff clearance"]);
        if (SfoDepartureRoom.Load(log) is not { } room)
        {
            return;
        }

        AircraftState one = room.LineUpAt("SWA200", "28R", 100);
        AircraftState two = room.LineUpAt("SWA300", "10L", 100);
        SfoDepartureRoom.MakeDue(one, room.Now + 1, released);
        SfoDepartureRoom.MakeDue(two, room.Now + 1, released);

        Assert.False(room.TickUntil(() => room.Cleared.Count > 0, 60), "one was cleared into the other");
        Assert.Single(log.Lines, line => line.Contains($"{one.Callsign} waits", StringComparison.Ordinal));
        Assert.Single(log.Lines, line => line.Contains($"{two.Callsign} waits", StringComparison.Ordinal));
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

using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A pilot cleared for takeoff while another aircraft has yet to leave the runway ahead: it says "unable, traffic on the runway" at the bar and
/// stays there without a clearance, whether it was cleared at the bar or on its way there.
/// </summary>
[Collection("NavDbMutator")]
public class DepartureBarRefusalTests
{
    private const string Words = "unable, traffic on the runway";
    private const string Ready = "ready for departure";
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";

    public DepartureBarRefusalTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("lined up")]
    [InlineData("lined up, cleared")]
    [InlineData("lined up from the other end")]
    [InlineData("lining up")]
    [InlineData("holding in position")]
    [InlineData("landed, standing")]
    public void ClearedAtTheBar_WithAnotherAhead_IsRefused(string state)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = AtTheBar(room, Pilot, "28R", 0);
        room.Send(Pilot, "CTO");
        PutOnTheRunway(room, state, GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway("28R")) + 1500);
        room.Engine.TickOneSecond();

        AssertRefused(room, pilot, "28R");
    }

    [Theory]
    [InlineData("lined up", -1500)]
    [InlineData("lined up, cleared", -1500)]
    [InlineData("rolling", 1500)]
    public void ClearedAtTheBar_WithNobodyInTheWay_Goes(string state, double fromTheBarFt)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = AtTheBar(room, Pilot, "28R", 2000);
        room.Send(Pilot, "CTO");
        PutOnTheRunway(room, state, GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway("28R")) + fromTheBarFt);
        room.Engine.TickOneSecond();

        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, Words));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Refusal_HoldsWithAutomaticRejectsOnAndOff(bool rejects)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = rejects;
        AircraftState pilot = AtTheBar(room, Pilot, "28R", 0);
        room.LineUpAt(Other, "28R", 2500);
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Words) > 0, 5), $"said nothing: {room.Heard(Pilot)}");
        AssertRefused(room, pilot, "28R");
    }

    [Theory]
    [InlineData("LUAW", false)]
    [InlineData("LUAW", true)]
    public void LineUpClearance_IsNeverRefused(string clearance, bool stored)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.LineUpAt(Other, "28R", 2500);
        AircraftState pilot = stored ? room.TaxiTowards(Pilot, "28R", clearance, 10) : AtTheBar(room, Pilot, "28R", 0);
        if (!stored)
        {
            room.Send(Pilot, clearance);
        }

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LinedUpAndWaitingPhase, 120), $"never lined up: {room.Heard(Pilot)}");
        Assert.Equal(0, room.TimesSaid(Pilot, Words));
    }

    [Theory]
    [InlineData("SFO", "28R", "TAXIAUTO 28R")]
    [InlineData("SFO", "19L", "TAXI A E V 19L")]
    [InlineData("SFO", "28L", "TAXIAUTO 28L")]
    [InlineData("OAK", "30", "TAXIAUTO 30")]
    public void StoredClearance_WithAnotherAhead_IsRefusedBeforeTheBar(string airport, string designator, string taxi)
    {
        if (LoadAt(airport) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, taxi, "CTO", 20);
        GroundNode bar = room.DepartureBarOf(pilot);
        room.LineUpAt(Other, designator, GateTraffic.AlongFt(bar.Position, room.RunwayHere(designator)) + 1500);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 90), "never got to the bar");
        AssertRefused(room, pilot, designator);
        Assert.Equal(HoldShortArrival.HeldShort, ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).Arrival);
    }

    [Theory]
    [InlineData(-1500.0)]
    [InlineData(null)]
    public void StoredClearance_WithNobodyInTheWay_IsUsed(double? otherFromTheBarFt)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", "CTO", 20);
        if (otherFromTheBarFt is { } fromTheBarFt)
        {
            room.LineUpAt(Other, "28R", GateTraffic.AlongFt(room.DepartureBarOf(pilot).Position, SfoDepartureRoom.Runway("28R")) + fromTheBarFt);
        }

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 90), "never got to the bar");
        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, Words));
    }

    [Fact]
    public void StoredClearance_TooLateToStop_GoesOn()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", 0.5);
        pilot.IndicatedAirspeed = 15;
        room.LineUpAt(Other, "28R", 2500);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 10), "never got to the bar");
        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, Words));
    }

    [Theory]
    [InlineData("TAXI A E 28R")]
    [InlineData("TAXI F C 28R")]
    public void StoredClearance_OverACrossingBeforeTheBar_IsRefused(string taxi)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, taxi, "CTO", 5);
        SfoDepartureRoom.PutBefore(pilot, room.Layout.Nodes[CrossingOf28L(pilot).NodeId], 5);
        room.LineUpAt(Other, "28R", GateTraffic.AlongFt(room.DepartureBarOf(pilot).Position, SfoDepartureRoom.Runway("28R")) + 1500);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is CrossingRunwayPhase, 30), "never crossed");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 90), "never got to the bar");
        AssertRefused(room, pilot, "28R");
    }

    /// <summary>The crossing of 28L ends at the bar of 28R itself, so it has the departure behind it and no clearance is stored any more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ClearedOverACrossingThatEndsAtTheBar_IsRefusedOnlyForOneInTheWay(bool inTheWay)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiVia(Pilot, "TAXI F C 28R", "CTO", 5);
        GroundNode nearBar = room.Layout.Nodes[CrossingOf28L(pilot).NodeId];
        GroundNode bar = room.DepartureBarOf(pilot);
        SfoDepartureRoom.PutBefore(pilot, nearBar, 0.1);
        pilot.Ground.AssignedTaxiRoute!.CurrentSegmentIndex++;
        PhaseList phases = InPhase(
            new CrossingRunwayPhase(nearBar.Id, bar.Id, "10R/28L"),
            SfoDepartureRoom.Runway("28R"),
            new LineUpPhase(),
            new TakeoffPhase(),
            new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 }
        );
        phases.CurrentPhase!.Status = PhaseStatus.Pending;
        pilot.Phases = phases;
        phases.Start(CommandDispatcher.BuildMinimalContext(pilot, ActiveRunways.Empty));
        double barFt = GateTraffic.AlongFt(bar.Position, SfoDepartureRoom.Runway("28R"));
        room.LineUpAt(Other, "28R", barFt + (inTheWay ? 1500 : -1500));

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 120), "never got to the bar");
        if (inTheWay)
        {
            AssertRefused(room, pilot, "28R");
            Assert.False(RunwayOccupancy.IsOnPavement(room.Aircraft(Pilot), SfoDepartureRoom.Runway("28R")));
            return;
        }

        Assert.IsType<LineUpPhase>(pilot.Phases?.CurrentPhase);
        Assert.Equal(0, room.TimesSaid(Pilot, Words));
    }

    private static HoldShortPoint CrossingOf28L(AircraftState pilot) =>
        pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.First(point =>
            (point.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(point.TargetName!).Contains("28L")
        );

    [Theory]
    [InlineData("transferred")]
    [InlineData("released")]
    [InlineData("never transferred")]
    public void SimulatedTower_ClearsTheRefusedOneAgain(string how)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", 10);
        AircraftState ahead = room.LineUpAt(Other, "28R", 2500);
        if (how == "transferred")
        {
            SfoDepartureRoom.MakeDue(pilot, room.Now, released: false);
        }
        else if (how == "released")
        {
            SfoDepartureRoom.MakeDue(pilot, room.Now + 1, released: true);
        }

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the bar");
        Assert.True(pilot.Phases?.DepartureClearance is null, "kept its clearance");
        for (int i = 0; i < 30; i++)
        {
            room.Engine.TickOneSecond();
        }

        Assert.Empty(room.Cleared);
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
        SfoDepartureRoom.MakeDue(ahead, room.Now, released: true);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"never took off: {room.ReasonToWait(pilot, "28R")}");
        Assert.Equal([Other, Pilot], room.Cleared);
        Assert.Null(pilot.Ground.RefusedTakeoffAtSeconds);
    }

    [Fact]
    public void StudentTower_ThePilotCallsReadyAgain_AndANewClearanceWorks()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = RefusedBehind(room, out AircraftState ahead);

        Assert.True(pilot.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Takeoff }, "asks for nothing");
        double dueAt = pilot.PendingPilotRequest.NextFollowUpDueSeconds;
        Assert.Equal(PilotRequestTracker.NormalFollowUpDelaySeconds, dueAt - pilot.Ground.RefusedTakeoffAtSeconds!.Value);
        int before = pilot.PendingPilotRequest.FollowUpsVoiced;
        Assert.True(room.TickUntil(() => pilot.PendingPilotRequest!.FollowUpsVoiced > before, 200), $"never called again: {room.Heard(Pilot)}");
        Assert.True(room.Now >= dueAt, "called again too soon");

        GoesOnANewClearance(room, pilot, ahead);
    }

    [Fact]
    public void RpoRoom_ThePilotCallsReadyAgain_TheSameAfterARestore_AndANewClearanceWorks()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: false);
        AircraftState pilot = RefusedBehind(room, out _);
        double refusedAt = pilot.Ground.RefusedTakeoffAtSeconds!.Value;
        Assert.Equal(0, room.TimesSaid(Pilot, Ready));
        room.TickUntil(() => false, 60);
        StateSnapshotDto snapshot = room.Engine.CaptureSnapshot();

        double[] live = SecondsOfTheNextTwoCalls(room);
        Assert.All(live, second => Assert.InRange((second - refusedAt) % PilotRequestTracker.NormalFollowUpDelaySeconds, 0, 1));
        Assert.Equal(PilotRequestTracker.NormalFollowUpDelaySeconds, live[1] - live[0]);
        room.Engine.RestoreFromSnapshot(snapshot);
        Assert.Equal(live, SecondsOfTheNextTwoCalls(room));

        GoesOnANewClearance(room, room.Aircraft(Pilot), room.Aircraft(Other));
    }

    [Theory]
    [InlineData("LUAW")]
    [InlineData("TAXIAUTO 1L")]
    [InlineData("HP")]
    [InlineData("the student takes the tower")]
    public void RpoRoom_TheReadyCallsStop(string when)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: false);
        RefusedBehind(room, out _);
        SecondsOfTheNextTwoCalls(room);
        int before = room.TimesSaid(Pilot, Ready);
        if (when == "the student takes the tower")
        {
            room.StaffTheTower(solo: true);
        }
        else
        {
            room.Send(Pilot, when);
        }

        room.TickUntil(() => false, 250);
        Assert.True(before == room.TimesSaid(Pilot, Ready), $"{room.Aircraft(Pilot).Phases?.CurrentPhase?.Name}, heard {room.Heard(Pilot)}");
    }

    /// <summary>The pilot at the full-length bar has refused its clearance for the one lined up ahead.</summary>
    private static AircraftState RefusedBehind(SfoDepartureRoom room, out AircraftState ahead)
    {
        AircraftState pilot = AtTheBar(room, Pilot, "28R", 0);
        ahead = room.LineUpAt(Other, "28R", 2500);
        room.Engine.TickOneSecond();
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Words) > 0, 10), $"never refused: {room.Heard(Pilot)}");
        return pilot;
    }

    private static double[] SecondsOfTheNextTwoCalls(SfoDepartureRoom room)
    {
        var seconds = new List<double>();
        while (seconds.Count < 2)
        {
            int before = room.TimesSaid(Pilot, Ready);
            Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Ready) > before, 130), $"never called again: {room.Heard(Pilot)}");
            seconds.Add(room.Now);
        }

        return [.. seconds];
    }

    private static void GoesOnANewClearance(SfoDepartureRoom room, AircraftState pilot, AircraftState ahead)
    {
        room.Send(Other, "CTO");
        Assert.True(room.TickUntil(() => !ahead.IsOnGround, 120), "the one ahead never took off");
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), "never took off on the new clearance");
        Assert.Equal(1, room.TimesSaid(Pilot, Words));
    }

    /// <summary>The one ahead waits out a wake while the other gets to the bar with its stored clearance.</summary>
    [Fact]
    public void WaitingOneDelayedByAWake_GoesFirst_ThenTheRefusedOne()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.TaxiTowards(Pilot, "28R", "CTO", 20);
        AircraftState waiting = room.LineUpAt(Other, "28R", 0);
        RunwayInfo runway = SfoDepartureRoom.Runway("28R");
        room.Aircraft("UAL900").LastRunwayUse = new LastRunwayUse(runway.AirportId, runway.Designator, room.Now - 36, room.Now, 0);
        SfoDepartureRoom.MakeDue(waiting, room.Now, released: true);

        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase or LineUpPhase, 80), "never got to the bar");
        AssertRefused(room, pilot, "28R");
        pilot = room.Aircraft(Pilot);
        waiting = room.Aircraft(Other);
        Assert.True(room.TickUntil(() => !waiting.IsOnGround, 200), "the waiting one never took off");
        Assert.True(pilot.IsOnGround, "the refused one went first");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"the refused one never took off: {room.ReasonToWait(pilot, "28R")}");
        Assert.Equal([Other, Pilot], room.Cleared);
    }

    /// <summary>The simulated tower itself never clears a departure behind one that has not begun its roll, cleared or not.</summary>
    [Theory]
    [InlineData("lined up")]
    [InlineData("lined up, cleared")]
    [InlineData("lining up")]
    [InlineData("holding in position")]
    public void SimulatedTower_NeverClearsBehindOneThatHasNotBegunItsRoll(string state)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = AtTheBar(room, Pilot, "28R", 0);
        PutOnTheRunway(room, state, 2500);

        Assert.Contains(Other, room.ReasonToWait(pilot, "28R"), StringComparison.Ordinal);
    }

    /// <summary>The waiting one is not cleared while the taxier still turns onto the runway close ahead of it.</summary>
    [Theory]
    [InlineData("19L via V")]
    [InlineData("19L via C")]
    public void TurningOnCloseAhead_KeepsTheWaitingOneWaiting(string name)
    {
        var entry = RunwayEntry.Of(name);
        if (entry.Load() is not { } room)
        {
            return;
        }

        AircraftState taxier = entry.TaxiIn(room, "B738", 5);
        RunwayInfo runway = room.RunwayHere(entry.Designator);
        Assert.True(
            room.TickUntil(() => (taxier.Phases?.CurrentPhase is LineUpPhase) && RunwayOccupancy.IsOnPavement(taxier, runway), 60),
            "never turned on"
        );
        taxier.IndicatedAirspeed = 8;
        AircraftState waiting = room.LineUpAt(Other, entry.Designator, GateTraffic.AlongFt(taxier.Position, runway) - 149);

        Assert.Contains(Pilot, room.ReasonToWait(waiting, entry.Designator), StringComparison.Ordinal);
    }

    /// <summary>
    /// The pilot and the simulated tower agree: over seeded scenes of a departure at a bar and one or two others, whenever the pilot would refuse
    /// for one of them, the tower has a reason to wait.
    /// </summary>
    [Theory]
    [InlineData("28R")]
    [InlineData("19L")]
    [InlineData("1L")]
    public void WheneverThePilotWouldRefuse_TheTowerWaits(string designator)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        RunwayInfo runway = SfoDepartureRoom.Runway(designator);
        GroundNode[] bars =
        [
            .. room
                .Layout.Nodes.Values.Where(node => RunwayOccupancy.IsBarOf(room.Layout, node.Id, runway))
                .Where(node => GateTraffic.AlongFt(node.Position, runway) < runway.PavementLengthFt / 2)
                .OrderBy(node => node.Id),
        ];
        var random = new Random(4507);
        int refusals = 0;
        var refusedFor = new HashSet<string>();
        for (int scene = 0; scene < 400; scene++)
        {
            AircraftState pilot = AtTheBar(room, Pilot, designator, bars[random.Next(bars.Length)]);
            string staging = $"scene {scene}: bar {GateTraffic.AlongFt(pilot.Position, runway):F0} ft";
            bool alone = random.Next(2) == 0;
            // Out of the scene unless it is staged, wherever the scene before left it.
            DepartureBarMovingTrafficTests.Put(room.Aircraft("SWA400"), runway, new HoldingInPositionPhase(), (-20000, 0, 0));
            string state = "";
            foreach (string callsign in alone ? new[] { Other } : [Other, "SWA400"])
            {
                (state, string where) = Stage(room, random, callsign, runway);
                staging += $", {callsign} {state} {where}";
            }

            BarTraffic? inTheWay = DepartureBarRefusal.InTheWay(
                pilot,
                runway,
                (pilot.Position, pilot.TrueHeading),
                (room.Engine.World.GetSnapshot(), room.Now),
                room.Layout
            );
            if (inTheWay is not null)
            {
                refusals++;
                if (alone)
                {
                    refusedFor.Add(state);
                }

                Assert.True(room.ReasonToWait(pilot, designator) is not null, $"the tower clears what the pilot refuses, {staging}");
            }
        }

        Assert.InRange(refusals, 50, 399);
        Assert.Superset(
            new HashSet<string> { "takeoff", "rejected takeoff", "landing rollout", "back-taxi", "arrival 20 s out", "hover" },
            refusedFor
        );
        Assert.DoesNotContain("arrival 40 s out", refusedFor);
    }

    /// <summary>Puts the aircraft on the runway, over it or beside it in a drawn state, and says which and how.</summary>
    private static (string State, string Where) Stage(SfoDepartureRoom room, Random random, string callsign, RunwayInfo runway)
    {
        double alongFt = random.NextDouble() * runway.PavementLengthFt;
        bool otherEnd = random.Next(4) == 0;
        RunwayInfo end = otherEnd ? RunwayClearance.OtherEndOf(runway) : runway;
        AircraftState other = room.LineUpAt(callsign, end.Designator, otherEnd ? runway.PavementLengthFt - alongFt : alongFt);
        other.AircraftType = random.Next(2) == 0 ? "B738" : "C172";
        other.IsOnGround = true;
        other.Altitude = end.ElevationFt;
        other.VerticalSpeed = 0;
        LinedUpAndWaitingPhase waiting = other.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single();
        double onEndFt = otherEnd ? runway.PavementLengthFt - alongFt : alongFt;
        if (random.Next(2) == 0)
        {
            string moving = StageMoving(room, random, other, end, onEndFt);
            return (moving, $"{other.AircraftType} on {end.Designator} at {alongFt:F0} ft, {other.IndicatedAirspeed:F0} kt");
        }

        int state = random.Next(7);
        double speedKts = random.Next(2) * 12;
        switch (state)
        {
            case 0:
                break;
            case 1:
                waiting.SatisfyClearance(ClearanceType.ClearedForTakeoff);
                break;
            case 2:
                other.Phases = InPhase(new LineUpPhase(), end, new LinedUpAndWaitingPhase(), new TakeoffPhase());
                break;
            case 3:
                other.Phases = InPhase(new HoldingInPositionPhase(), end);
                break;
            case 4:
                other.Phases = InPhase(new HoldingAfterExitPhase(), end);
                break;
            case 5:
                other.Phases = InPhase(new TakeoffPhase(), end);
                break;
            default:
                other.Phases = InPhase(new TaxiingPhase(), end);
                other.TrueHeading = new TrueHeading(end.TrueHeading.Degrees + 90);
                other.Position = GeoMath.ProjectPoint(other.Position, other.TrueHeading, random.NextDouble() * 200 / GeoMath.FeetPerNm);
                break;
        }

        other.IndicatedAirspeed = state is 2 or 5 or 6 ? speedKts : 0;
        string where = $"{other.AircraftType} on {end.Designator} at {alongFt:F0} ft, {other.IndicatedAirspeed:F0} kt";
        return (state == 5 ? "takeoff" : $"state {state}", where);
    }

    /// <summary>Puts the aircraft in a drawn state that moves along the runway, comes to it or hovers over it, and names it.</summary>
    private static string StageMoving(SfoDepartureRoom room, Random random, AircraftState other, RunwayInfo end, double alongFt)
    {
        int state = random.Next(8);
        switch (state)
        {
            case 0:
                DepartureBarMovingTrafficTests.Put(other, end, new TakeoffPhase(), (alongFt, 0, 90));
                return "takeoff";
            case 1:
                DepartureBarMovingTrafficTests.Put(other, end, new RejectedTakeoffPhase(15), (alongFt, 0, 60));
                return "rejected takeoff";
            case 2:
                DepartureBarMovingTrafficTests.Put(other, end, new LandingPhase(), (alongFt, 0, 80));
                return "landing rollout";
            case 3:
                DepartureBarMovingTrafficTests.Put(other, end, new TaxiingPhase(), (alongFt, 0, 15));
                return "back-taxi";
            case 4:
                DepartureBarMovingTrafficTests.PutOnFinal(room.Layout, other, end, 20);
                return "arrival 20 s out";
            case 5:
                DepartureBarMovingTrafficTests.PutOnFinal(room.Layout, other, end, 40);
                return "arrival 40 s out";
            case 6:
                other.AircraftType = "EC35";
                DepartureBarMovingTrafficTests.Put(other, end, new VfrHoldPhase(), (alongFt, 50, 0));
                return "hover";
            default:
                DepartureBarMovingTrafficTests.Put(
                    other,
                    end,
                    new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 },
                    (alongFt, 450, 150)
                );
                return "climbing out";
        }
    }

    private static SfoDepartureRoom? LoadAt(string airport) =>
        SfoDepartureRoom.LoadAt(airport, airport == "SFO" ? ["D3", "D2", "A8", "E4"] : ["25", "27", "29", "31"], null);

    /// <summary>At the bar with its nose to the runway, as a taxi leaves it.</summary>
    internal static AircraftState AtTheBar(SfoDepartureRoom room, string callsign, string designator, double minAlongFt) =>
        AtTheBar(room, callsign, designator, room.Bar(designator, minAlongFt));

    private static AircraftState AtTheBar(SfoDepartureRoom room, string callsign, string designator, GroundNode bar)
    {
        AircraftState aircraft = room.HoldShortAt(callsign, designator, bar);
        RunwayInfo runway = room.RunwayHere(designator);
        aircraft.TrueHeading = new TrueHeading(
            GeoMath.BearingTo(bar.Position, GateTraffic.PointAlong(runway, GateTraffic.AlongFt(bar.Position, runway)))
        );
        aircraft.TrueTrack = aircraft.TrueHeading;
        return aircraft;
    }

    private static void PutOnTheRunway(SfoDepartureRoom room, string state, double alongFt)
    {
        RunwayInfo runway = SfoDepartureRoom.Runway("28R");
        if (state == "lined up from the other end")
        {
            room.LineUpAt(Other, "10L", runway.PavementLengthFt - alongFt);
            return;
        }

        AircraftState other = room.LineUpAt(Other, "28R", alongFt);
        LinedUpAndWaitingPhase waiting = other.Phases!.Phases.OfType<LinedUpAndWaitingPhase>().Single();
        switch (state)
        {
            case "lined up":
                break;
            case "lined up, cleared":
                waiting.SatisfyClearance(ClearanceType.ClearedForTakeoff);
                break;
            case "lining up":
                other.Phases = InPhase(new LineUpPhase(), runway, new LinedUpAndWaitingPhase(), new TakeoffPhase());
                break;
            case "holding in position":
                other.Phases = InPhase(new HoldingInPositionPhase(), runway);
                break;
            case "landed, standing":
                other.Phases = InPhase(new HoldingAfterExitPhase(), runway);
                break;
            case "rolling":
                other.Phases = InPhase(
                    new TakeoffPhase(),
                    runway,
                    new InitialClimbPhase { Departure = new DefaultDeparture(), CruiseAltitude = 35000 }
                );
                other.IndicatedAirspeed = 80;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "no such state");
        }
    }

    private static PhaseList InPhase(Phase current, RunwayInfo runway, params Phase[] after)
    {
        current.Status = PhaseStatus.Active;
        var phases = new PhaseList { AssignedRunway = runway };
        phases.Add(current);
        Array.ForEach(after, phases.Add);
        return phases;
    }

    /// <summary>It said so once, holds at the bar with nothing left of the clearance, and a restore of that moment is the same.</summary>
    internal static void AssertRefused(SfoDepartureRoom room, AircraftState pilot, string designator) =>
        AssertRefused(room, pilot, designator, Words);

    /// <summary>The same with the <paramref name="words"/> it refuses with.</summary>
    internal static void AssertRefused(SfoDepartureRoom room, AircraftState pilot, string designator, string words)
    {
        AssertHoldsWithoutAClearance(pilot, designator);
        Assert.True(pilot.Ground.RefusedTakeoffAtSeconds is not null, "the refusal is not remembered");
        RefusedTakeoff? refused = pilot.Ground.RefusedTakeoff;
        // The frequency may still be busy with the readbacks before it.
        Assert.True(
            (room.TimesSaid(pilot.Callsign, words) > 0) || room.TickUntil(() => room.TimesSaid(pilot.Callsign, words) > 0, 30),
            $"heard: {room.Heard(pilot.Callsign)}"
        );
        room.TickUntil(() => false, 3);

        AssertHoldsWithoutAClearance(pilot, designator);
        Assert.True(room.TimesSaid(pilot.Callsign, words) == 1, $"heard: {room.Heard(pilot.Callsign)}");

        StateSnapshotDto snapshot = room.Engine.CaptureSnapshot();
        room.Engine.RestoreFromSnapshot(snapshot);
        AircraftState restored = room.Aircraft(pilot.Callsign);
        AssertHoldsWithoutAClearance(restored, designator);
        Assert.Equal(refused, restored.Ground.RefusedTakeoff);
    }

    private static void AssertHoldsWithoutAClearance(AircraftState pilot, string designator)
    {
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
        Assert.False(hold.HoldShort.IsCleared, "the bar is open");
        Assert.DoesNotContain(hold.Requirements, requirement => requirement.IsSatisfied);
        Assert.DoesNotContain(pilot.Phases!.Phases, phase => phase is LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase or InitialClimbPhase);
        Assert.Null(pilot.Phases.DepartureClearance);
        Assert.Null(pilot.Phases.LineUpIntersectionTaxiway);
        Assert.Null(pilot.Targets.AssignedAltitude);
        Assert.False(pilot.Ground.IsExpeditingLineup);
        Assert.Equal(designator, pilot.Phases.AssignedRunway?.Designator);
        Assert.Equal(designator, pilot.Procedure.DepartureRunway);
    }
}

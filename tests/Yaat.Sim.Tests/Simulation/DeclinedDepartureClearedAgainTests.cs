using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A pilot who declines his takeoff clearance on SFO 28R before the roll, for an aircraft lined up ahead, stays lined up without one until the
/// simulated tower clears him again with what the first clearance said.
/// </summary>
[Collection("NavDbMutator")]
public class DeclinedDepartureClearedAgainTests
{
    private const string Pilot = "SWA200";
    private const string Ahead = "SWA300";
    private const string AtTheBarBehind = "SWA400";
    private const string LinedUpBehind = "UAL900";
    private const string Runway = "28R";

    public DeclinedDepartureClearedAgainTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("CTO 250 050")]
    [InlineData("CTO MRT")]
    public void DeclinedOnARollingLineUp_IsClearedAgain_WithTheWordsOfTheFirst(string clearance)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = DeclinesOnARollingLineUp(room, clearance);
        AssertIsClearedAgainAndLeaves(room, pilot, clearance);
    }

    [Theory]
    [InlineData("CTO 250 050")]
    [InlineData("CTO MRT")]
    public void DeclinedAtAStandstill_IsClearedAgain_WithTheWordsOfTheFirst(string clearance)
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = DeclinesAtAStandstill(room, clearance, 1000);
        AssertIsClearedAgainAndLeaves(room, pilot, clearance);
    }

    [Fact]
    public void WithOneAtTheBarAndOneLinedUpBehind_AllLeave()
    {
        if (Load() is not { } room)
        {
            return;
        }

        double barFt = GateTraffic.AlongFt(HoldsAtTheBar(room, AtTheBarBehind).Position, SfoDepartureRoom.Runway(Runway));
        room.Aircraft(LinedUpBehind).AircraftType = "B738";
        room.LineUpAt(LinedUpBehind, Runway, barFt + 1500);
        DeclinesAtAStandstill(room, "CTO", barFt + 3000);
        SfoDepartureRoom.MakeDue(room.Aircraft(LinedUpBehind), room.Now, released: true);
        SfoDepartureRoom.MakeDue(room.Aircraft(AtTheBarBehind), room.Now, released: false);
        SendTheOneAheadOff(room);

        string[] all = [Ahead, Pilot, LinedUpBehind, AtTheBarBehind];
        var gone = new HashSet<string>();
        bool allLeft = room.TickUntil(
            () =>
            {
                gone.UnionWith(all.Where(callsign => room.Engine.FindAircraft(callsign) is not { IsOnGround: true }));
                return gone.Count == all.Length;
            },
            1200
        );
        Assert.True(
            allLeft,
            $"left: {string.Join(", ", gone)}; "
                + string.Join("; ", all.Except(gone).Select(callsign => $"{callsign} waits for {room.ReasonToWait(room.Aircraft(callsign), Runway)}"))
        );
    }

    [Theory]
    [InlineData("never transferred")]
    [InlineData("transferred long before")]
    [InlineData("released long before")]
    public void IsClearedTheTowersDelayAfterTheRefusal(string history)
    {
        if (Load() is not { } room)
        {
            return;
        }

        room.TickUntil(() => false, 30);
        AircraftState pilot = room.Aircraft(Pilot);
        pilot.Ground.LeftStudentFrequencyAtSeconds = history == "transferred long before" ? 1 : null;
        pilot.Ground.ReleasedAtSeconds = history == "released long before" ? 1 : 0;
        DeclinesAtAStandstill(room, "CTO", 1000);
        double refusedAt = Assert.NotNull(pilot.Ground.RefusedTakeoffAtSeconds);
        TakeTheOneAheadAway(room);

        double delay =
            history == "released long before"
                ? SimulationEngine.ReleaseAutoCtoJitterSeconds(Pilot)
                : SimulationEngine.SimulatedTowerCtoDelaySeconds(Pilot);
        Assert.InRange(ClearedAt(room) - refusedAt, delay, delay + 1);
    }

    [Fact]
    public void OneThatHadItsRelease_IsClearedAgainWithoutANewOne()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, Runway, 0);
        room.TickUntil(() => false, 30);
        SfoDepartureRoom.MakeDue(pilot, room.Now, released: true);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 30), "never cleared the first time");
        Assert.Equal([Pilot], room.Cleared);
        Declines(room, pilot);

        SendTheOneAheadOff(room);
        Assert.True(room.TickUntil(() => room.Cleared.Count(callsign => callsign == Pilot) == 2, 400), "never cleared again");
        Assert.True(room.TimesSaid(Pilot, "[HFR]") == 2, $"not cleared by its release: {room.Heard(Pilot)}");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>The student works the tower and cleared him himself, so a release still standing gives no clearance either.</summary>
    [Fact]
    public void WhereTheStudentWorksTheTower_OnlyTheStudentClearsAReleasedOneAgain()
    {
        if (Load() is not { } room)
        {
            return;
        }

        room.StaffTheTower(solo: true);
        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, Runway, 0);
        room.TickUntil(() => false, 30);
        pilot.Ground.ReleasedForDeparture = true;
        pilot.Ground.ReleasedAtSeconds = room.Now;
        room.Send(Pilot, "LUAW");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 10), "never lined up");
        room.Send(Pilot, "CTO");
        Declines(room, pilot);
        TakeTheOneAheadAway(room);
        room.TickUntil(() => false, 120);

        Assert.Empty(room.Cleared);
        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
        room.Send(Pilot, "CTO");
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>Declined on two runways that cross, for one that stood where they do.</summary>
    [Fact]
    public void DeclinedOnCrossingRunways_BothTakeOff()
    {
        if (Load() is not { } room)
        {
            return;
        }

        double crossingFt = SfoDepartureRoom.IntersectionFt("1L", Runway);
        (AircraftState one, AircraftState two) = DeclineOnCrossingRunways(room, crossingFt - 3000);
        AssertBothTakeOff(room, one, two);
    }

    /// <summary>Behind each stands one told to hold, with a takeoff clearance it cannot use before the pilot ahead has gone.</summary>
    [Fact]
    public void DeclinedOnCrossingRunways_WithClearedAircraftBehind_BothTakeOff()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState behindOn1L = room.TaxiTowards(AtTheBarBehind, "1L", "CTO", 10);
        room.Send(AtTheBarBehind, "HOLD");
        double barFt = GateTraffic.AlongFt(room.DepartureBarOf(behindOn1L).Position, SfoDepartureRoom.Runway("1L"));
        (AircraftState one, AircraftState two) = DeclineOnCrossingRunways(room, barFt + 1000);
        room.HoldShortAt(Ahead, "28L", room.Bar("28L", 0));
        room.TaxiTowards(Ahead, Runway, "CTO", 10);
        room.Send(Ahead, "HOLD");

        Assert.True(
            room.TickUntil(() => !one.IsOnGround || !two.IsOnGround, 300),
            $"both waited: {one.Callsign} for {room.ReasonToWait(one, Runway)}; {two.Callsign} for {room.ReasonToWait(two, "1L")}"
        );
        // The way of the aircraft behind the first to go is free now, and its clearance holds the other pilot until it has gone too.
        room.Send(Ahead, "RES");
        room.Send(AtTheBarBehind, "RES");
        AssertBothTakeOff(room, one, two);
    }

    [Fact]
    public void ClearedForClosedTrafficOnAnotherRunway_DepartsAgainFromTheOneHeStandsOn()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = DeclinesAtAStandstill(room, "CTO MLT 28L", 1000);
        AssertDepartsAgainFrom(room, pilot, Runway);
    }

    [Fact]
    public void TaxiedForAnotherRunway_DepartsAgainFromTheOneHeStandsOn()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        room.Send(Pilot, "TAXI F C 28R");
        HoldShortPoint bar = pilot.Ground.AssignedTaxiRoute!.HoldShortPoints.First(point =>
            (point.Reason == HoldShortReason.RunwayCrossing) && RunwayIdentifier.Parse(point.TargetName!).Contains("28L")
        );
        SfoDepartureRoom.PutBefore(pilot, room.Layout.Nodes[bar.NodeId], 5);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the crossing");
        room.Send(Pilot, "CTO 28L");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 10), "never lined up");
        Declines(room, pilot, "28L");
        AssertDepartsAgainFrom(room, pilot, "28L");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoredBetweenTheRefusalAndTheClearance_IsClearedInTheSameSecond(bool stillBraking)
    {
        if (
            ClearedAfterADecline(restored: false, stillBraking) is not { } control
            || ClearedAfterADecline(restored: true, stillBraking) is not { } restored
        )
        {
            return;
        }

        Assert.Equal(control, restored);
    }

    [Fact]
    public void InAnRpoRoom_NobodyClearsHim()
    {
        if (Load() is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.SoloTrainingMode = false;
        AircraftState pilot = DeclinesOnARollingLineUp(room, "CTO");
        TakeTheOneAheadAway(room);
        room.TickUntil(() => false, 200);

        Assert.Empty(room.Cleared);
        Assert.IsType<HoldingInPositionPhase>(pilot.Phases?.CurrentPhase);
        Assert.NotNull(pilot.Ground.RefusedTakeoff);
    }

    private static SfoDepartureRoom? Load()
    {
        var room = SfoDepartureRoom.Load(null);
        room?.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = true;
        return room;
    }

    /// <summary>One lined up on 28R and one on 1L have declined, each short of the crossing, and the one that stood on it is gone.</summary>
    private static (AircraftState One, AircraftState Two) DeclineOnCrossingRunways(SfoDepartureRoom room, double on1LFt)
    {
        double crossingFt = SfoDepartureRoom.IntersectionFt(Runway, "1L");
        AircraftState one = room.LineUpAt(Pilot, Runway, crossingFt - 3000);
        AircraftState two = room.LineUpAt(LinedUpBehind, "1L", on1LFt);
        two.AircraftType = "B738";
        DepartureBarMovingTrafficTests.Put(room.Aircraft(Ahead), SfoDepartureRoom.Runway(Runway), new HoldingInPositionPhase(), (crossingFt, 0, 0));
        room.Send(one.Callsign, "CTO");
        room.Send(two.Callsign, "CTO");
        Assert.True(
            room.TickUntil(() => (one.Phases?.CurrentPhase is HoldingInPositionPhase) && (two.Phases?.CurrentPhase is HoldingInPositionPhase), 10),
            $"not both declined: {one.Phases?.CurrentPhase?.Name}, {two.Phases?.CurrentPhase?.Name}"
        );
        room.HoldShortAt(Ahead, "28L", room.Bar("28L", 10000));
        return (one, two);
    }

    private static void AssertBothTakeOff(SfoDepartureRoom room, AircraftState one, AircraftState two) =>
        Assert.True(
            room.TickUntil(() => !one.IsOnGround && !two.IsOnGround, 600),
            $"{one.Callsign} waits for {room.ReasonToWait(one, Runway)}; {two.Callsign} waits for {room.ReasonToWait(two, "1L")}"
        );

    private static void AssertDepartsAgainFrom(SfoDepartureRoom room, AircraftState pilot, string runway)
    {
        Assert.Equal(runway, pilot.Phases?.AssignedRunway?.Designator);
        Assert.Null(pilot.Phases?.DepartureRunway);
        Assert.Equal(runway, pilot.Procedure.DepartureRunway);
        TakeTheOneAheadAway(room);
        Assert.True(room.TickUntil(() => room.Cleared.Contains(Pilot), 200), $"never cleared again: {room.ReasonToWait(pilot, runway)}");
        Assert.Equal(1, room.TimesSaid(Pilot, $"[Sim tower] Cleared for takeoff, runway {runway}"));
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
    }

    private static double? ClearedAfterADecline(bool restored, bool stillBraking)
    {
        if (Load() is not { } room)
        {
            return null;
        }

        if (stillBraking)
        {
            AircraftState pilot = LinesUp(room, "CTO 250 050");
            LineUpAhead(room, pilot, Runway);
            Assert.True(
                room.TickUntil(() => pilot.Phases?.CurrentPhase is RejectedTakeoffPhase { DeclinedBeforeTheRoll: true }, 90),
                "never seen braking"
            );
            TakeTheOneAheadAway(room);
        }
        else
        {
            DeclinesOnARollingLineUp(room, "CTO 250 050");
            TakeTheOneAheadAway(room);
            room.Engine.TickOneSecond();
        }

        Assert.DoesNotContain(Pilot, room.Cleared);
        if (restored)
        {
            string json = JsonSerializer.Serialize(room.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            room.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        }

        return ClearedAt(room);
    }

    private static double ClearedAt(SfoDepartureRoom room)
    {
        Assert.True(
            room.TickUntil(() => room.Cleared.Contains(Pilot), 200),
            $"never cleared again: {room.ReasonToWait(room.Aircraft(Pilot), Runway)}"
        );
        return room.Now;
    }

    /// <summary>The pilot taxis in with <paramref name="clearance"/>, and another aircraft lines up ahead while he turns onto the runway.</summary>
    private static AircraftState DeclinesOnARollingLineUp(SfoDepartureRoom room, string clearance)
    {
        AircraftState pilot = LinesUp(room, clearance);
        Assert.True(Declines(room, pilot), "stood still when he declined");
        return pilot;
    }

    private static AircraftState LinesUp(SfoDepartureRoom room, string clearance)
    {
        AircraftState pilot = room.TaxiVia(Pilot, "TAXI A L 28R", clearance, 20);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 120), "never lined up");
        return pilot;
    }

    /// <summary>Taxis the aircraft up to its departure bar, short of the marking.</summary>
    private static AircraftState HoldsAtTheBar(SfoDepartureRoom room, string callsign)
    {
        AircraftState aircraft = room.Aircraft(callsign);
        room.Send(callsign, "TAXIAUTO 28R");
        aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.ForEach(point => point.IsCleared = point.Reason != HoldShortReason.DestinationRunway);
        SfoDepartureRoom.PutBefore(aircraft, room.DepartureBarOf(aircraft), 5);
        Assert.True(room.TickUntil(() => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 60), "never held at the bar");
        return aircraft;
    }

    private static AircraftState DeclinesAtAStandstill(SfoDepartureRoom room, string clearance, double alongFt)
    {
        AircraftState pilot = room.LineUpAt(Pilot, Runway, alongFt);
        room.Send(Pilot, clearance);
        Assert.False(Declines(room, pilot), "was still moving when he declined");
        return pilot;
    }

    /// <summary>Lines another aircraft up ahead and waits for the pilot to hold in position; returns whether he had to brake for it.</summary>
    private static bool Declines(SfoDepartureRoom room, AircraftState pilot) => Declines(room, pilot, Runway);

    private static bool Declines(SfoDepartureRoom room, AircraftState pilot, string runway)
    {
        LineUpAhead(room, pilot, runway);
        bool braked = false;
        bool holds = room.TickUntil(
            () =>
            {
                braked |= pilot.Phases?.CurrentPhase is RejectedTakeoffPhase { DeclinedBeforeTheRoll: true };
                return pilot.Phases?.CurrentPhase is HoldingInPositionPhase;
            },
            90
        );
        Assert.True(holds, $"never declined: {pilot.Phases?.CurrentPhase?.Name}, {room.Heard(Pilot)}");
        return braked;
    }

    private static void LineUpAhead(SfoDepartureRoom room, AircraftState pilot, string runway) =>
        room.LineUpAt(Ahead, runway, GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway(runway)) + 3500);

    private static void SendTheOneAheadOff(SfoDepartureRoom room) => SfoDepartureRoom.MakeDue(room.Aircraft(Ahead), room.Now, released: true);

    /// <summary>Puts the aircraft ahead at the bar of another runway, where nothing makes it due.</summary>
    private static void TakeTheOneAheadAway(SfoDepartureRoom room) => room.HoldShortAt(Ahead, "1L", room.Bar("1L", 0));

    private static void AssertIsClearedAgainAndLeaves(SfoDepartureRoom room, AircraftState pilot, string clearance)
    {
        room.TickUntil(() => false, 30);
        Assert.Empty(room.Cleared);
        SendTheOneAheadOff(room);
        ClearedAt(room);

        ClearedForTakeoffCommand said = CommandParser
            .ParseCompound(clearance, null)
            .Value!.Blocks.SelectMany(block => block.Commands)
            .OfType<ClearedForTakeoffCommand>()
            .Single();
        Assert.Equal(said.Departure, pilot.Phases!.Phases.OfType<TakeoffPhase>().Single().Departure);
        Assert.Equal(said.AssignedAltitude, pilot.Targets.AssignedAltitude);
        Assert.Null(pilot.Ground.RefusedTakeoff);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 300), $"never took off: {pilot.Phases?.CurrentPhase?.Name}, {room.Heard(Pilot)}");
    }
}

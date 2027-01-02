using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// With nobody on Ground the simulated tower clears a pilot who gave up his takeoff across each runway on his way back, and for takeoff only once
/// he is at the beginning of his own.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerTaxiBackCrossingTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";
    private const string Departure = "SWA400";
    private const string Arrival = "UAL1";
    private const string Order = "[Sim tower] Taxi off at";
    private const string Crossing = "[Sim tower] Cross runway ";

    public SimulatedTowerTaxiBackCrossingTests() => TestVnasData.EnsureInitialized();

    /// <summary>
    /// Stopped on <paramref name="runway"/>, he is cleared across <paramref name="crossed"/> in turn, or needs no word with auto-cross.
    /// </summary>
    [Theory]
    [InlineData("1L", 4500, "1R 28R 28L", AutoCrossRunwayMode.Off)]
    [InlineData("28R", 2700, "1L 1R", AutoCrossRunwayMode.Off)]
    [InlineData("28R", 2700, "1L 1R", AutoCrossRunwayMode.All)]
    public void HeIsClearedAcrossEachRunway_AndThenForTakeoffAsBefore(string runway, double stopFt, string crossed, AutoCrossRunwayMode autoCross)
    {
        if (OrderedOff(runway, stopFt, autoCross, null) is not { } room)
        {
            return;
        }

        string[] expected = autoCross == AutoCrossRunwayMode.Off ? crossed.Split(' ') : [];
        ComesBackAcross(room, runway, expected);
    }

    /// <summary>A hold short of a taxiway on the way back adds a bar to the route; resumed, he is brought back as before.</summary>
    [Fact]
    public void HeldShortOfATaxiwayOnTheWayBack_ThenResumed_HeIsCrossedAndClearedAsBefore()
    {
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is TaxiingPhase, 300), "never off the runway");
        room.Send(Pilot, "HS L");
        HoldsAtACrossing(room, pilot);
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is CrossingRunwayPhase, 5), $"never crossed: {room.Heard(Pilot)}");
        HoldShortPoint held = Holds(room, pilot);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, held.Reason);
        room.Send(Pilot, "RES");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is not HoldingShortPhase, 5), $"never resumed: {room.Heard(Pilot)}");

        ComesBackAcross(room, "1L", ["28R", "28L"]);
    }

    /// <summary>Cleared across each of <paramref name="expected"/> in turn, back at the beginning, and cleared for takeoff as before.</summary>
    private static void ComesBackAcross(SfoDepartureRoom room, string runway, string[] expected)
    {
        AircraftState pilot = room.Aircraft(Pilot);
        RejectedTakeoffRecord record = Assert.IsType<RejectedTakeoffRecord>(pilot.Ground.RejectedTakeoff);
        int said = room.TimesSaid(Pilot, Crossing);
        for (int i = 0; i < expected.Length; i++)
        {
            HoldShortPoint bar = HoldsAtACrossing(room, pilot);
            Assert.True(RunwayIdentifier.Parse(bar.TargetName!).Contains(expected[i]), $"holds short of {bar.TargetName}, not {expected[i]}");
            Assert.Equal(record, pilot.Ground.RejectedTakeoff);
            Assert.Equal(said + i, room.TimesSaid(Pilot, Crossing));
            Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is CrossingRunwayPhase, 5), $"never crossed: {room.Heard(Pilot)}");
            Assert.Equal(said + i + 1, room.TimesSaid(Pilot, Crossing));
        }

        SimulatedTowerTaxiBackTests.AssertComesBackToTheBeginning(room, pilot, runway);
        Assert.Equal(said + expected.Length, room.TimesSaid(Pilot, Crossing));
        Assert.Empty(room.Cleared);
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 60), $"never cleared again: {room.Heard(Pilot)}");
        Assert.Null(pilot.Ground.RejectedTakeoff);
        SimulatedTowerTaxiBackTests.AssertClearedAsBefore(pilot, record);
        Assert.True(room.TickUntil(() => !pilot.IsOnGround, 200), $"never took off: {pilot.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void AnArrivalToTheRunwayHeCrosses_KeepsHimAtTheBarUntilItHasLanded()
    {
        var log = new DebugLogCapture([$"{Pilot} waits"]);
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, log) is not { } room)
        {
            return;
        }

        AircraftState arrival = ArrivesOn1R(room);
        AircraftState pilot = room.Aircraft(Pilot);
        HoldsAtACrossing(room, pilot);
        Assert.False(arrival.IsOnGround);
        bool either = room.TickUntil(() => (room.TimesSaid(Pilot, Crossing) > 0) || arrival.IsOnGround, 200);

        Assert.True(either, "neither crossed nor landed");
        Assert.Equal(0, room.TimesSaid(Pilot, Crossing));
        Assert.Contains(log.Lines, line => line.Contains(Arrival, StringComparison.Ordinal));
        Assert.Empty(room.Cleared);
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Crossing) > 0, 200), $"never crossed: {string.Join(" | ", log.Lines)}");
    }

    /// <summary>A departure rolling on the runway goes first, and one that is due in the second he is sent across waits for him.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeAndADepartureFromTheRunwayHeCrosses_GoOneAfterTheOther(bool departureFirst)
    {
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, null) is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt(Departure, "1R", room.Bar("1R", 0));
        AircraftState pilot = room.Aircraft(Pilot);
        if (departureFirst)
        {
            Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is TaxiingPhase, 300), "never off the runway");
            SfoDepartureRoom.MakeDue(departure, room.Now, released: false);
            Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 5), "the departure was not cleared");
            HoldsAtACrossing(room, pilot);
            Assert.True(departure.IsOnGround, "the departure left before he reached the bar");
            bool flewFirst = room.TickUntil(() => !departure.IsOnGround || (room.TimesSaid(Pilot, Crossing) > 0), 200);
            Assert.True(flewFirst && (room.TimesSaid(Pilot, Crossing) == 0), "crossed ahead of the departure");
            Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Crossing) > 0, 120), "never crossed behind the departure");
            return;
        }

        HoldsAtACrossing(room, pilot);
        SfoDepartureRoom.MakeDue(departure, room.Now, released: false);
        room.Engine.TickOneSecond();
        Assert.Equal(1, room.TimesSaid(Pilot, Crossing));
        room.TickUntil(() => pilot.Phases?.CurrentPhase is not CrossingRunwayPhase, 120);
        Assert.Empty(room.Cleared);
        Assert.False(RunwayOccupancy.IsOnPavement(pilot, room.RunwayHere("1R")));
        Assert.True(room.TickUntil(() => room.Cleared.Contains(Departure), 60), "the departure was never cleared");
    }

    [Fact]
    public void ToldToHoldAtTheBar_HeIsNotClearedAcross()
    {
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        HoldsAtACrossing(room, pilot);
        room.Send(Pilot, "HOLD");
        room.TickUntil(() => false, 60);

        Assert.Equal(0, room.TimesSaid(Pilot, Crossing));
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);

        room.Send(Pilot, "RES");
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Crossing) > 0, 60), $"never crossed after RES: {room.Heard(Pilot)}");
    }

    /// <summary>Restored while he waits at the bar for an arrival, he is cleared across in the same second and takes the same way.</summary>
    [Fact]
    public void RestoredAtTheCrossingBar_HeIsClearedAcrossInTheSameSecond()
    {
        if (WayBack(restoredAtTheBar: false) is not { } control || WayBack(restoredAtTheBar: true) is not { } restored)
        {
            return;
        }

        Assert.Equal(control, restored);
    }

    [Fact]
    public void WithTheStudentOnGround_NothingIsCrossedForHim()
    {
        if (SimulatedTowerTaxiBackTests.Load("SFO", null) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoPullUpToParallel = true;
        AircraftState pilot = StandsWithTheLeftExitTaken(room);
        HoldsAtACrossing(room, pilot);
        room.TickUntil(() => false, 120);

        Assert.Equal(0, room.TimesSaid(Pilot, Crossing));
        Assert.IsType<HoldingShortPhase>(pilot.Phases?.CurrentPhase);
    }

    /// <summary>Sent elsewhere by the instructor once off the runway, he is no longer on his way back to it.</summary>
    [Theory]
    [InlineData("TAXIAUTO 28L")]
    [InlineData("TAXIAUTO @D3")]
    public void TaxiedElsewhere_HisRejectedTakeoffIsOver(string taxi)
    {
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, null) is not { } room)
        {
            return;
        }

        AircraftState pilot = room.Aircraft(Pilot);
        HoldsAtACrossing(room, pilot);
        room.Send(Pilot, taxi);
        room.Engine.TickOneSecond();

        Assert.Null(pilot.Ground.RejectedTakeoff);
        Assert.Null(pilot.Ground.RefusedTakeoff);
    }

    /// <summary>When he was cleared across and for takeoff, the words of it, and the route he drove.</summary>
    private static (double CrossedAt, double ClearedAt, string Heard, string Route)? WayBack(bool restoredAtTheBar)
    {
        if (OrderedOff("1L", 4500, AutoCrossRunwayMode.Off, null) is not { } room)
        {
            return null;
        }

        ArrivesOn1R(room);
        HoldsAtACrossing(room, room.Aircraft(Pilot));
        if (restoredAtTheBar)
        {
            SimulatedTowerTaxiBackTests.Restore(room);
        }

        Assert.Equal(0, room.TimesSaid(Pilot, Crossing));
        Assert.True(room.TickUntil(() => room.TimesSaid(Pilot, Crossing) > 0, 300), "never crossed");
        double crossedAt = room.Now;
        string route = JsonSerializer.Serialize(room.Aircraft(Pilot).Ground.AssignedTaxiRoute!.ToSnapshot());
        Assert.True(room.TickUntil(() => room.Cleared.Count > 0, 900), $"never cleared again: {room.Heard(Pilot)}");
        return (crossedAt, room.Now, room.Heard(Pilot), route);
    }

    /// <summary>A radar student's room in which the pilot, stopped on the runway, has just been ordered off it.</summary>
    private static SfoDepartureRoom? OrderedOff(string runway, double stopFt, AutoCrossRunwayMode autoCross, DebugLogCapture? log)
    {
        if (SimulatedTowerTaxiBackTests.Load("SFO", log) is not { } room)
        {
            return null;
        }

        SimulatedTowerTaxiBackTests.LeaveGroundToNobody(room);
        room.Engine.Scenario!.AutoCrossRunwayMode = autoCross;
        if (runway == "1L")
        {
            StandsWithTheLeftExitTaken(room);
        }
        else
        {
            SimulatedTowerTaxiBackTests.StandsAfterAReject(room, Pilot, runway, stopFt);
        }

        bool ordered = room.TickUntil(() => room.TimesSaid(Pilot, Order) > 0, 35);
        Assert.True(ordered, $"no order: {room.Heard(Pilot)} {string.Join(" | ", log?.Lines ?? [])}");
        Assert.True(room.TimesSaid(Pilot, $"back to runway {room.RunwayHere(runway).Designator}") == 1, $"other words: {room.Heard(Pilot)}");
        return room;
    }

    /// <summary>Stopped 4,500 ft down 1L, where the exit C on the left is taken, so that he leaves towards 1R.</summary>
    private static AircraftState StandsWithTheLeftExitTaken(SfoDepartureRoom room)
    {
        AircraftState pilot = SimulatedTowerTaxiBackTests.StandsAfterAReject(room, Pilot, "1L", 4500);
        room.HoldShortAt(Other, "1L", SimulatedTowerTaxiBackTests.BarAt(room, "1L", "C", ExitSide.Left));
        return pilot;
    }

    private static HoldShortPoint HoldsAtACrossing(SfoDepartureRoom room, AircraftState pilot)
    {
        HoldShortPoint bar = Holds(room, pilot);
        Assert.Equal(HoldShortReason.RunwayCrossing, bar.Reason);
        return bar;
    }

    private static HoldShortPoint Holds(SfoDepartureRoom room, AircraftState pilot)
    {
        Assert.True(
            room.TickUntil(() => pilot.Phases?.CurrentPhase is HoldingShortPhase, 600),
            $"holds nowhere: {pilot.Phases?.CurrentPhase?.Name}; {room.Heard(Pilot)}"
        );
        return ((HoldingShortPhase)pilot.Phases!.CurrentPhase!).HoldShort;
    }

    private static AircraftState ArrivesOn1R(SfoDepartureRoom room)
    {
        AircraftState arrival = ShortFinalArrival.SpawnClearedToLand("SFO", "1R", "B738", Arrival, 3)!.Aircraft;
        room.Engine.World.AddAircraft(arrival);
        return arrival;
    }
}

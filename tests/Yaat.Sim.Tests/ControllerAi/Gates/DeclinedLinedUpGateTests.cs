using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>
/// A pilot who declined his takeoff clearance lined up, for an aircraft ahead that has since gone, is in position on his runway for the AI
/// tower's gates, as one lined up and waiting is.
/// </summary>
[Collection("NavDbMutator")]
public class DeclinedLinedUpGateTests
{
    private const string Pilot = "SWA200";
    private const string Ahead = "SWA300";
    private const string Judged = "SWA400";
    private const string Runway = "28R";
    private const string Crossing = "1L";

    public DeclinedLinedUpGateTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void ForAnArrival_HeIsInPosition()
    {
        if (DeclinedWhereItsRouteCrosses() is not { } room)
        {
            return;
        }

        AircraftState arrival = room.Aircraft(Judged);
        (double AlongFt, double AglFt, double Kts) threeMilesOut = (-3 * GeoMath.FeetPerNm, 950, 140);
        DepartureBarMovingTrafficTests.Put(arrival, SfoDepartureRoom.Runway(Runway), new FinalApproachPhase(), threeMilesOut);
        LandingQuestion question = LandingRows.QuestionOf(arrival, Inputs(room, Runway));

        Assert.Contains(new LandingLeader.InPosition(Pilot), question.Ahead);
        Assert.DoesNotContain(question.Surface, use => use.AircraftId == Pilot);
    }

    [Fact]
    public void ForADepartureBehind_HeIsLiningUp()
    {
        if (DeclinedWhereItsRouteCrosses() is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt(Judged, Runway, room.Bar(Runway, 0));
        TakeoffQuestion question = TakeoffRows.QuestionOf(departure, Inputs(room, Runway));

        Assert.Equal(SurfaceUseKind.LiningUp, Assert.Single(question.Runway.Surface, use => use.AircraftId == Pilot).Kind);
    }

    [Fact]
    public void ForADepartureFromTheOtherEnd_HeUsesTheRunwayFromHis()
    {
        if (DeclinedWhereItsRouteCrosses() is not { } room)
        {
            return;
        }

        AircraftState departure = room.HoldShortAt(Judged, "10L", room.Bar("10L", 0));
        TakeoffQuestion question = TakeoffRows.QuestionOf(departure, Inputs(room, "10L"));

        Assert.Equal(OtherEndUse.SameRunway, Assert.Single(question.Leaders, leader => leader.AircraftId == Pilot).UsesFromOtherEnd);
    }

    /// <summary>His taxi route went on across the runway he was cleared to take off from.</summary>
    [Fact]
    public void HisOwnDeparture_HasNoCrossingLeft()
    {
        if (DeclinedWhereItsRouteCrosses() is not { } room)
        {
            return;
        }

        Assert.False(RunwaySurface.HasCrossingLeft(room.Aircraft(Pilot), Inputs(room, Runway)));
    }

    [Fact]
    public void ForADepartureOnACrossingRunway_HeIsThere()
    {
        if (Load() is not { } room)
        {
            return;
        }

        AircraftState pilot = room.LineUpAt(Pilot, Runway, SfoDepartureRoom.IntersectionFt(Runway, Crossing) - 3000);
        room.Send(Pilot, "CTO");
        Declines(room, pilot);
        AircraftState departure = room.LineUpAt(Judged, Crossing, 50);
        TakeoffQuestion question = TakeoffRows.QuestionOf(departure, Inputs(room, Crossing));

        Assert.True(question.Crossing.SingleOrDefault(row => row.AircraftId == Pilot)?.IsThere);
    }

    /// <summary>Cleared for takeoff at a line of 28R his route to 28L crosses, he declined lined up there, and the runway is free again.</summary>
    private static SfoDepartureRoom? DeclinedWhereItsRouteCrosses()
    {
        if (Load() is not { } room)
        {
            return null;
        }

        AircraftState pilot = RejectedTakeoffRecordTests.HoldsAtACrossingOf28R(room, "28L");
        room.Send(Pilot, "CTO 28R");
        Assert.True(room.TickUntil(() => pilot.Phases?.CurrentPhase is LineUpPhase, 10), "never lined up");
        Declines(room, pilot);
        return room;
    }

    private static SfoDepartureRoom? Load()
    {
        var room = SfoDepartureRoom.Load(null);
        room?.Engine.Scenario!.AutoRejectTakeoffOnOccupiedRunway = true;
        return room;
    }

    /// <summary>Has the pilot decline for one lined up ahead, which is then put at the bar of another runway.</summary>
    private static void Declines(SfoDepartureRoom room, AircraftState pilot)
    {
        room.LineUpAt(Ahead, Runway, GateTraffic.AlongFt(pilot.Position, SfoDepartureRoom.Runway(Runway)) + 3500);
        Assert.True(room.TickUntil(() => RejectedTakeoff.AwaitsAnotherClearance(pilot), 90), $"never declined: {room.Heard(Pilot)}");
        room.HoldShortAt(Ahead, "28L", room.Bar("28L", 0));
    }

    private static GateInputs Inputs(SfoDepartureRoom room, string designator) =>
        new()
        {
            Runway = SfoDepartureRoom.Runway(designator),
            Layout = room.Layout,
            Aircraft = room.Engine.World.GetSnapshot(),
            AirportRunways = RunwayOccupancy.AirportRunways("SFO"),
            NowSeconds = room.Now,
            LagSeconds = 5,
            Wind = null,
        };
}

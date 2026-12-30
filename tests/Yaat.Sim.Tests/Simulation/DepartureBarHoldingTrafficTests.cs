using Xunit;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A pilot at its departure bar, cleared for takeoff while a departure from the other end, told to hold, still flies down the runway toward it.
/// </summary>
[Collection("NavDbMutator")]
public class DepartureBarHoldingTrafficTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";

    /// <summary>A fix on the extended centreline of 10L, past its far end.</summary>
    private const string FixAhead = "FABLA";

    public DepartureBarHoldingTrafficTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("HFIXR FABLA", typeof(VfrHoldPhase))]
    [InlineData("HPPR", typeof(VfrHoldPhase))]
    [InlineData("HOLDP FABLA 104 1M R", typeof(HoldingPatternPhase))]
    public void DepartureFromTheOtherEnd_ToldToHold_StillStopsThePilot(string hold, Type holdingPhase)
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 2000);
        RunwayInfo otherEnd = SfoDepartureRoom.Runway("10L");
        AircraftState other = DepartFromTheOtherEnd(room, otherEnd);

        room.Send(Other, hold);
        room.Send(Pilot, "CTO");
        room.Engine.TickOneSecond();

        Assert.IsType(holdingPhase, other.Phases?.CurrentPhase);
        Assert.False(GateTraffic.HasTurnedAway(other, otherEnd), "it has turned away");
        Assert.InRange(GateTraffic.AlongFt(other.Position, otherEnd), 0, otherEnd.PavementLengthFt);
        DepartureBarRefusalTests.AssertRefused(room, pilot, "28R", "unable, opposite direction traffic");

        if (!hold.Contains(FixAhead, StringComparison.Ordinal))
        {
            return;
        }

        // The refusal check restores a snapshot, which replaces every aircraft in the room.
        AircraftState flying = room.Aircraft(Other);
        RunwayInfo runway = SfoDepartureRoom.Runway("28R");
        Assert.True(room.TickUntil(() => GateTraffic.AlongFt(flying.Position, runway) < 0, 120), "never passed the far end");
        room.Send(Pilot, "CTO");
        room.Engine.TickOneSecond();

        Assert.IsType<LineUpPhase>(room.Aircraft(Pilot).Phases?.CurrentPhase);
        Assert.Equal(1, room.TimesSaid(Pilot, "unable"));
    }

    [Fact]
    public void SimulatedTower_NamesADepartureFromTheOtherEnd_ToldToHold()
    {
        if (SfoDepartureRoom.Load(null) is not { } room)
        {
            return;
        }

        AircraftState pilot = DepartureBarRefusalTests.AtTheBar(room, Pilot, "28R", 2000);
        DepartFromTheOtherEnd(room, SfoDepartureRoom.Runway("10L"));

        room.Send(Other, $"HFIXR {FixAhead}");
        room.Engine.TickOneSecond();

        Assert.Contains($"{Other} coming the other way", room.ReasonToWait(pilot, "28R"), StringComparison.Ordinal);
    }

    /// <summary>The other departure, off <paramref name="end"/> and 500 ft up.</summary>
    private static AircraftState DepartFromTheOtherEnd(SfoDepartureRoom room, RunwayInfo end)
    {
        AircraftState other = room.LineUpAt(Other, end.Designator, 0);
        room.Send(Other, "CTO");
        Assert.True(room.TickUntil(() => other.Altitude - end.ElevationFt >= 500, 120), "never got to 500 ft");
        return other;
    }
}

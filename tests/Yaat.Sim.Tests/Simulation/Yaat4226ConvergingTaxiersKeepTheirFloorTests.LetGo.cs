using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// What a new order does to the A/M1 standoff (<see cref="StageMergeStandoff"/>): each one drops the stop the goer carried, and the
/// aircraft it lets go is still judged at contact before it moves.
/// </summary>
public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    /// <summary>How long (s) the two stand under HOLD or behind the traffic before they are let go.</summary>
    private const int HeldSeconds = 5;

    /// <summary>How long (s) the pair is watched after the order.</summary>
    private const int LetGoWatchSeconds = 60;

    [Theory]
    [InlineData("BBB2", "TAXI M1 M3")]
    [InlineData("BBB2", "TAXI A")]
    [InlineData("BBB2", "TAXIAUTO 1L")]
    [InlineData("BBB2", "TAXIAUTO 28R")]
    [InlineData("BBB2", "FOLLOWG AAA1")]
    [InlineData("AAA1", "FOLLOWG BBB2")]
    public void MergeStandoff_OneGetsANewOrder_TheOutlinesKeepTheContactFloor(string ordered, string command)
    {
        if (StageMergeStandoff() is not { } standoff)
        {
            return;
        }

        Order(standoff, ordered, command);
        AssertContactFloorKept(standoff, $"{ordered} {command}");
    }

    [Fact]
    public void MergeStandoff_YielderHeldThenResumed_TheOutlinesKeepTheContactFloor()
    {
        if (StageMergeStandoff() is not { } standoff)
        {
            return;
        }

        Order(standoff, "BBB2", "HOLD");
        RunSeconds(standoff.Ground.Engine, (1, HeldSeconds), (_, _) => { });
        Order(standoff, "BBB2", "RES");
        AssertContactFloorKept(standoff, "BBB2 HOLD, RES");
    }

    [Theory]
    [InlineData("RES")]
    [InlineData("TAXI M1 M3")]
    public void MergeStandoff_BothHeldAndTheYielderLetGo_TheOutlinesKeepTheContactFloor(string command)
    {
        if (StageMergeStandoff() is not { } standoff)
        {
            return;
        }

        Order(standoff, "AAA1", "HOLD");
        Order(standoff, "BBB2", "HOLD");
        RunSeconds(standoff.Ground.Engine, (1, HeldSeconds), (_, _) => { });
        Order(standoff, "BBB2", command);
        AssertContactFloorKept(standoff, $"both HOLD, BBB2 {command}");
    }

    [Fact]
    public void MergeStandoff_YielderPushedClear_ThePushStartsAndTheOtherGoesOn()
    {
        if (StageMergeStandoff() is not { } standoff)
        {
            return;
        }

        LatLon yielderAt = standoff.Yielder.Position;
        LatLon winnerAt = standoff.Winner.Position;
        Order(standoff, "BBB2", "PUSHP M1 A FACE W");
        AssertContactFloorKept(standoff, "BBB2 PUSHP M1 A FACE W");
        Assert.True(FeetBetween(yielderAt, standoff.Yielder.Position) > 50.0, "the push never started");
        Assert.True(FeetBetween(winnerAt, standoff.Winner.Position) > 50.0, "the pick never went on");
    }

    private static void Order(MergeStandoff standoff, string callsign, string command)
    {
        CommandResult result = standoff.Ground.Engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"staging: {callsign} {command}: {result.Message}");
    }

    private void AssertContactFloorKept(MergeStandoff standoff, string order)
    {
        double leastFt = double.MaxValue;
        RunSeconds(
            standoff.Ground.Engine,
            (1, LetGoWatchSeconds),
            (_, _) => leastFt = Math.Min(leastFt, GroundOutline.ClearanceBetween(standoff.Winner, false, standoff.Yielder))
        );
        output.WriteLine($"{order}: least clearance {leastFt:F3} ft");
        Assert.True(leastFt >= GroundOutlineSweep.OutlineClearanceSlackFt, $"the two came {leastFt:F3} ft apart after {order}");
    }
}

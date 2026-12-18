using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3906: the conflict detector now sweeps a tug move against a neighbour whatever the neighbour's bearing, so a
/// neighbour behind or abeam whose outline is already under the floor at the live pose could hold a tow at 0 for good.
/// Two aircraft at adjacent SFO stands, each its stand's usual type, are given a bare PUSH in the same second: both must
/// finish their pushes, and their outlines must never come inside the pair's floor.
/// </summary>
public class Yaat3906SimultaneousPushTests(ITestOutputHelper output)
{
    private const string First = "UAL301";
    private const string Second = "UAL302";

    /// <summary>Both pushes finish well inside this; a frozen tow never does.</summary>
    private const int PushBudgetSeconds = 300;

    [Theory]
    [InlineData("D3", "D4")]
    public void SimultaneousBarePushes_AtAdjacentStands_BothComplete_OutsideTheFloor(string firstStand, string secondStand)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState first = Spawn(ground, First, firstStand);
        AircraftState second = Spawn(ground, Second, secondStand);
        var frame = new GroundOutlineFrame(first.Position);
        var firstSize = GroundOutlineSize.Of(AircraftFootprint.FromType(first.AircraftType), towedNoseFirst: false);
        var secondSize = GroundOutlineSize.Of(AircraftFootprint.FromType(second.AircraftType), towedNoseFirst: false);
        double ClearanceFt() =>
            GroundOutline.Clearance(
                GroundOutline.At(frame.ToLocal(first.Position), first.TrueHeading.Degrees, firstSize),
                GroundOutline.At(frame.ToLocal(second.Position), second.TrueHeading.Degrees, secondSize)
            );
        double startFt = ClearanceFt();
        double floorFt = GroundOutlineSweep.FloorFt(startFt, GroundOutlineSweep.PairWingtipBufferFt(firstSize.DesignGroup, secondSize.DesignGroup));

        CommandResult firstPush = ground.Engine.SendCommand(First, "PUSH");
        CommandResult secondPush = ground.Engine.SendCommand(Second, "PUSH");
        output.WriteLine($"{First} {first.AircraftType} at {firstStand}: PUSH {firstPush.Success} \"{firstPush.Message}\"");
        output.WriteLine($"{Second} {second.AircraftType} at {secondStand}: PUSH {secondPush.Success} \"{secondPush.Message}\"");
        Assert.True(firstPush.Success, firstPush.Message);
        Assert.True(secondPush.Success, secondPush.Message);

        double leastFt = startFt;
        int doneSecond = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (first.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase),
            PushBudgetSeconds,
            _ => leastFt = Math.Min(leastFt, ClearanceFt())
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"start {startFt:F2} ft, floor {floorFt:F2} ft, least {leastFt:F2} ft, done at {doneSecond}; "
                    + $"{First} {first.Phases?.CurrentPhase?.Name} at {first.GroundSpeed:F1} kt "
                    + $"yielding to {first.Ground.AutoYieldTarget ?? "nobody"}, "
                    + $"{Second} {second.Phases?.CurrentPhase?.Name} at {second.GroundSpeed:F1} kt "
                    + $"yielding to {second.Ground.AutoYieldTarget ?? "nobody"}"
            )
        );

        Assert.True(doneSecond > 0, $"both pushes had not finished after {PushBudgetSeconds} s");
        Assert.True(
            leastFt >= floorFt,
            string.Create(CultureInfo.InvariantCulture, $"the outlines came {leastFt:F2} ft apart, inside the {floorFt:F2} ft floor")
        );
    }

    /// <summary>An aircraft of the stand's usual type parked at it.</summary>
    private static AircraftState Spawn(SfoGround ground, string callsign, string stand)
    {
        string type = RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, type, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }
}

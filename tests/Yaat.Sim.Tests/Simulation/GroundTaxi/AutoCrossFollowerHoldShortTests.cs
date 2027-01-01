using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Under auto-cross a runway the controller gave a <c>FOLLOWG</c> follower an <c>HS</c> of is the one runway bar it stops at, until a
/// crossing clearance for that runway or a new taxi clearance.
/// </summary>
public sealed class AutoCrossFollowerHoldShortTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    [Theory]
    [InlineData("CROSS 1L")]
    [InlineData("RES CROSS 1L")]
    public void HsWhileRolling_HoldsThereUntilACrossing(string release)
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        HoldingShortPhase hold = TickToHoldAt(ground, follower, "1L");
        HoldAtTheBar(ground, follower, hold);
        SetMode(ground, AutoCrossRunwayMode.All, []);
        HoldAtTheBar(ground, follower, hold);

        AssertSent(ground, Follower, release);
        AssertGetsOn(ground, follower, "1L");
    }

    [Fact]
    public void CrossWhileRollingAfterTheHs_LiftsIt()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        AssertSent(ground, Follower, "CROSS 1L");

        AssertGetsOn(ground, follower, "1L");
    }

    [Fact]
    public void HsToTheQueuedFollow_HoldsThere()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1R");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Fact]
    public void HsOfTheTaxiRoute_GoesAlongWithTheFollow()
    {
        if (Stage("TAXI A F1 F RWY 28L HS 1R", "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Fact]
    public void SnapshotWhileTheHsStands_KeepsIt()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restoredGround = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All));
        restoredGround.Engine.RestoreFromSnapshot(snapshot);
        AircraftState restored = Assert.IsType<AircraftState>(restoredGround.Engine.FindAircraft(Follower));

        HoldAtTheBar(restoredGround, restored, TickToHoldAt(restoredGround, restored, "1L"));
        TickToHoldAt(ground, follower, "1L");
    }

    [Fact]
    public void NewTaxi_DropsTheHs()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        AssertSent(ground, Follower, TaxiToOneLeftBar);

        AssertGetsOn(ground, follower, "1L");
    }

    [Fact]
    public void HsTooLateToMake_IsAnsweredUnableAndTheFollowerContinuesAcross()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: false) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        CommandResult result = ground.Engine.SendCommand(Follower, "HS 1L");
        Output.WriteLine($"HS 1L -> {result.Success} {result.Message}");
        Assert.True(result.Success);
        Assert.Contains("continuing across", result.Message, StringComparison.Ordinal);

        AssertGetsOn(ground, follower, "1L");
    }

    [Fact]
    public void HsOfTheHeldRunway_KeepsTheFollowerAtTheBar()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, "HS 1L");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        HoldAtTheBar(ground, follower, hold);
    }
}

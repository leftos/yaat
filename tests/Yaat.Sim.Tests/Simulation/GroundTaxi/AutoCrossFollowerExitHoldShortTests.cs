using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// An <c>HS</c> given on the landing rollout goes along with a <c>FOLLOWG</c> given once the arrival holds there: auto-cross does not
/// take the follower across, until a crossing clearance for that runway.
/// </summary>
public sealed class AutoCrossFollowerExitHoldShortTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private const string Arrival = "UAL1";

    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly)]
    [InlineData(AutoCrossRunwayMode.Off)]
    public void FollowGAtTheHeldBar_StaysThereAndSaysSo(AutoCrossRunwayMode mode)
    {
        if (HeldShortOfTwoEightLeft() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState arrival, HoldingShortPhase hold) = staged;
        SetMode(ground, mode, []);
        CommandResult followed = ground.Engine.SendCommand(Arrival, $"FOLLOWG {Leader}");
        Output.WriteLine($"FOLLOWG -> {followed.Success} {followed.Message}");
        Assert.True(followed.Success, followed.Message);
        Assert.Equal($"Follow {Leader}, hold short of 10R", followed.Message);
        AssertStaysIn(ground, arrival, hold);
    }

    [Fact]
    public void WithTheLeadGoneAndASnapshotRestored_StaysThere()
    {
        if (HeldShortOfTwoEightLeft() is not { } staged)
        {
            return;
        }

        (SfoGround ground, _, _) = staged;
        AssertSent(ground, Arrival, $"FOLLOWG {Leader}");
        ground.Engine.World.RemoveAircraft(Leader);
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restoredGround = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All));
        restoredGround.Engine.RestoreFromSnapshot(snapshot);
        AircraftState restored = Assert.IsType<AircraftState>(restoredGround.Engine.FindAircraft(Arrival));

        AssertStaysIn(restoredGround, restored, Assert.IsType<HoldingShortPhase>(restored.Phases?.CurrentPhase));
    }

    [Theory]
    [InlineData("HOLD")]
    [InlineData(null)]
    public void ASecondFollowG_StaysThere(string? between)
    {
        if (HeldShortOfTwoEightLeft() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState arrival, HoldingShortPhase hold) = staged;
        AssertSent(ground, Arrival, $"FOLLOWG {Leader}");
        if (between is not null)
        {
            AssertSent(ground, Arrival, between);
        }

        AssertSent(ground, Arrival, $"FOLLOWG {Leader}");
        AssertStaysIn(ground, arrival, hold);
    }

    [Theory]
    [InlineData("CROSS 28L")]
    [InlineData("RES CROSS 28L")]
    public void ACrossing_LiftsItForGood(string crossing)
    {
        if (HeldShortOfTwoEightLeft() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState arrival, _) = staged;
        AssertSent(ground, Arrival, $"FOLLOWG {Leader}");
        AssertSent(ground, Arrival, crossing);
        AssertGetsOn(ground, arrival, "28L");
        Assert.Null(arrival.Phases?.RequestedExit?.HoldShortRunway);
    }

    [Fact]
    public void ACrossOnTheRollout_LiftsIt()
    {
        if (Rolling() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState arrival) = staged;
        AssertSent(ground, Arrival, "EXIT D");
        AssertSent(ground, Arrival, "HS 28L");
        AssertSent(ground, Arrival, "CROSS 28L");
        AssertGetsOn(ground, arrival, "28L");
        Assert.Null(arrival.Phases?.RequestedExit?.HoldShortRunway);
    }

    private static void AssertStaysIn(SfoGround ground, AircraftState arrival, HoldingShortPhase hold)
    {
        for (int second = 1; second <= HeldSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            Assert.Same(hold, arrival.Phases?.CurrentPhase);
        }
    }

    /// <summary>The arrival on 28R stopped at 28L's bar on D by <c>EXIT D</c> and <c>HS 28L</c>, auto-cross on for every runway.</summary>
    private (SfoGround Ground, AircraftState Arrival, HoldingShortPhase Hold)? HeldShortOfTwoEightLeft()
    {
        if (Rolling() is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState arrival) = staged;
        AssertSent(ground, Arrival, "EXIT D");
        AssertSent(ground, Arrival, "HS 28L");
        HoldingShortPhase hold = TickToHoldAt(ground, arrival, "28L");
        SfoGroundHarness.TickUntil(ground.Engine, () => arrival.GroundSpeed < SfoGroundHarness.StationarySpeedKts, HeldSeconds, null);
        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AssertSent(ground, Leader, LeaderDownF);
        ground.Engine.TickOneSecond();
        return (ground, arrival, hold);
    }

    private (SfoGround Ground, AircraftState Arrival)? Rolling()
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("SFO", "28R", Type, Arrival, 2.0) is not { } spawned)
        {
            return null;
        }

        var ground = new SfoGround(spawned.Engine, Assert.IsType<AirportGroundLayout>(spawned.Aircraft.Ground.Layout));
        SetMode(ground, AutoCrossRunwayMode.All, []);
        Issue1467ExitOntoRunwayTests.TickUntilRolling(spawned.Engine, spawned.Aircraft);
        return (ground, spawned.Aircraft);
    }
}

using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// The runways an aircraft's follow holds short of (<see cref="AircraftGroundOps.RunwayHoldShorts"/>): kept once each, lifted by either
/// end, snapshotted, and dropped whole by a push, by parking, and by the takeoff.
/// </summary>
public class RunwayHoldShortsTests(ITestOutputHelper output)
{
    [Fact]
    public void ARunway_IsKeptOnceAndLiftedByEitherEnd()
    {
        var ground = new AircraftGroundOps();
        ground.HoldShortOfRunway(RunwayIdentifier.Parse("1L"), lead: null);
        ground.HoldShortOfRunway(RunwayIdentifier.Parse("19R"), lead: null);
        ground.HoldShortOfRunway(RunwayIdentifier.Parse("1R"), lead: null);
        Assert.Equal(2, ground.RunwayHoldShorts.Count);

        ground.LiftRunwayHoldShort(RunwayIdentifier.Parse("19R"));
        Assert.False(ground.IsToldToHoldShortOf(RunwayIdentifier.Parse("1L")));
        Assert.True(ground.IsToldToHoldShortOf(RunwayIdentifier.Parse("1R")));
    }

    [Fact]
    public void ASnapshot_KeepsThem_AndWritesNothingWithNone()
    {
        var ground = new AircraftGroundOps();
        Assert.Null(ground.ToSnapshot().RunwayHoldShorts);
        ground.HoldShortOfRunway(RunwayIdentifier.Parse("1L"), lead: null);

        var restored = AircraftGroundOps.FromSnapshot(ground.ToSnapshot(), null);

        Assert.True(restored.IsToldToHoldShortOf(RunwayIdentifier.Parse("1L")));
    }

    [Fact]
    public void ASnapshot_KeepsThatTheWayIsAFollows_AndWritesNothingOtherwise()
    {
        var ground = new AircraftGroundOps();
        Assert.DoesNotContain("IsOnFollowWay", JsonSerializer.Serialize(ground.ToSnapshot()), StringComparison.Ordinal);
        ground.StartFollowWay("UAL2");

        AircraftGroundOpsDto written = Assert.IsType<AircraftGroundOpsDto>(
            JsonSerializer.Deserialize<AircraftGroundOpsDto>(JsonSerializer.Serialize(ground.ToSnapshot()))
        );

        Assert.True(AircraftGroundOps.FromSnapshot(written, null).IsOnFollowWay);
    }

    [Fact]
    public void AWarp_EndsTheFollowsWay()
    {
        var ground = new AircraftGroundOps();
        ground.StartFollowWay("UAL2");

        ground.ForgetGroundWay();

        Assert.False(ground.IsOnFollowWay);
    }

    [Fact]
    public void APush_DropsThem()
    {
        if (Parked() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        aircraft.Ground.StartFollowWay("UAL2");
        aircraft.Ground.HoldShortOfRunway(RunwayIdentifier.Parse("1L"), lead: null);
        CommandResult pushed = ground.Engine.SendCommand(aircraft.Callsign, "PUSH");
        output.WriteLine($"PUSH -> {pushed.Success} {pushed.Message}");
        Assert.True(pushed.Success, pushed.Message);
        Assert.Empty(aircraft.Ground.RunwayHoldShorts);
        Assert.False(aircraft.Ground.IsOnFollowWay);
    }

    [Fact]
    public void Parking_DropsThem() => AssertStartDrops(new AtParkingPhase());

    [Fact]
    public void ATakeoff_DropsThem() => AssertStartDrops(new TakeoffPhase());

    [Fact]
    public void AHelicopterTakeoff_DropsThem() => AssertStartDrops(new HelicopterTakeoffPhase());

    [Fact]
    public void AnAirTaxi_DropsThem()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N1",
            AircraftType = "EC35",
            IsOnGround = true,
        };
        aircraft.Ground.StartFollowWay("UAL2");
        aircraft.Ground.HoldShortOfRunway(RunwayIdentifier.Parse("1L"), lead: null);

        GroundFrame.LiftIntoAirTaxi(aircraft, 20.0);

        Assert.Empty(aircraft.Ground.RunwayHoldShorts);
        Assert.False(aircraft.Ground.IsOnFollowWay);
    }

    /// <summary>A follower held at a bar with no way across says so once, also after a restore.</summary>
    [Fact]
    public void ASnapshotOfAHold_KeepsThatNoWayAcrossWasSaid()
    {
        var dto = new HoldingShortPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 5,
            HoldShortNodeId = 1,
            RunwayId = "01L/19R",
            SaidNoWayAcross = true,
        };

        HoldingShortPhaseDto again = Assert.IsType<HoldingShortPhaseDto>(HoldingShortPhase.FromSnapshot(dto).ToSnapshot());

        Assert.True(again.SaidNoWayAcross);
    }

    private void AssertStartDrops(Phase phase)
    {
        if (Parked() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        aircraft.Ground.StartFollowWay("UAL2");
        aircraft.Ground.HoldShortOfRunway(RunwayIdentifier.Parse("1L"), lead: null);
        aircraft.Phases = new PhaseList { AssignedRunway = SfoGroundHarness.Runway("28L") };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));

        Assert.Empty(aircraft.Ground.RunwayHoldShorts);
        Assert.False(aircraft.Ground.IsOnFollowWay);
    }

    private (SfoGround Ground, AircraftState Aircraft)? Parked()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        return (ground, SfoGroundHarness.SpawnParked(ground, "UAL1", "B738", "B12"));
    }
}

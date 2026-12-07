using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests;

/// <summary>
/// The pass-at-apply gate (<see cref="FlightPhysics.PassesAtApply"/>): a Ground block whose commands are all Immediate,
/// carrying no track command, applied with a phase active is done at once; every other shape keeps its own completion path
/// (YAAT-90).
/// </summary>
public class PassesAtApplyTests
{
    [Fact]
    public void GroundImmediateBlock_WithAPhase_Passes()
    {
        AircraftState ac = Aircraft(withPhase: true);

        Assert.True(FlightPhysics.PassesAtApply(ac, Block(CommandDimension.Ground, TrackedCommandType.Immediate)));
    }

    [Fact]
    public void WaitBlock_DoesNotPass()
    {
        AircraftState ac = Aircraft(withPhase: true);

        Assert.False(FlightPhysics.PassesAtApply(ac, Block(CommandDimension.Ground, TrackedCommandType.Wait)));
    }

    [Fact]
    public void SpeedDimensionBlock_DoesNotPass()
    {
        AircraftState ac = Aircraft(withPhase: true);

        Assert.False(FlightPhysics.PassesAtApply(ac, Block(CommandDimension.Speed, TrackedCommandType.Immediate)));
    }

    [Fact]
    public void TrackBearingBlock_DoesNotPass()
    {
        AircraftState ac = Aircraft(withPhase: true);

        Assert.False(FlightPhysics.PassesAtApply(ac, Block(CommandDimension.Ground, TrackedCommandType.Immediate, trackCommand: true)));
    }

    [Fact]
    public void TakeoffClearanceWithADeparture_DoesNotPass()
    {
        AircraftState ac = Aircraft(withPhase: true);
        CommandDimension dimensions = CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical;

        Assert.False(FlightPhysics.PassesAtApply(ac, Block(dimensions, TrackedCommandType.Immediate)));
    }

    [Fact]
    public void GroundImmediateBlock_WithNoPhase_DoesNotPass()
    {
        AircraftState ac = Aircraft(withPhase: false);

        Assert.False(FlightPhysics.PassesAtApply(ac, Block(CommandDimension.Ground, TrackedCommandType.Immediate)));
    }

    private static AircraftState Aircraft(bool withPhase)
    {
        var aircraft = new AircraftState
        {
            Callsign = "TST90",
            AircraftType = "B738",
            Position = new LatLon(37.7213, -122.2208),
            TrueHeading = new TrueHeading(090),
            Altitude = 9,
            IndicatedAirspeed = 0,
            IsOnGround = true,
        };

        if (!withPhase)
        {
            return aircraft;
        }

        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return aircraft;
    }

    private static CommandBlock Block(CommandDimension dimensions, TrackedCommandType type, bool trackCommand = false) =>
        new()
        {
            Dimensions = dimensions,
            HasTrackCommand = trackCommand,
            Commands = [new TrackedCommand { Type = type }],
        };
}

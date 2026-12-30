using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>What follows a command that was applied: what it ends and what it tells the instructor.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// The commands, beside a takeoff or line-up clearance, that end what a refused takeoff clearance leaves behind
    /// (<see cref="AircraftGroundOps.RefusedTakeoff"/>): a new taxi clearance everywhere, and in an RPO room, where it only makes the pilot repeat
    /// its ready call, a hold or a crossing too. In a solo room those two keep it: the simulated tower clears by it.
    /// </summary>
    private static void EndTakeoffRefusal(AircraftState aircraft, ParsedCommand command, DispatchContext ctx)
    {
        bool ends = command switch
        {
            TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand => true,
            HoldPositionCommand or CrossRunwayCommand => !ctx.SoloTrainingMode,
            _ => false,
        };
        if (ends)
        {
            aircraft.Ground.RefusedTakeoff = null;
        }
    }

    /// <summary>
    /// Surfaces an instructor-facing advisory (e.g. a procedure resolved from a retired AIRAC cycle) on the
    /// terminal via <see cref="DispatchContext.TerminalEmitter"/>. A no-op during dry-run validation, whose
    /// context nulls the emitter — so it never double-fires when a command is validated then applied.
    /// </summary>
    private static void EmitProcedureAdvisory(CommandResult? result, AircraftState aircraft, DispatchContext ctx)
    {
        if (result is { Advisory: { Length: > 0 } advisory })
        {
            ctx.TerminalEmitter?.Invoke(new TerminalEntry("Warning", aircraft.Callsign, advisory));
        }
    }
}

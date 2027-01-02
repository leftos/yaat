using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>What follows a command that was applied: what it ends and what it tells the instructor.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// The commands, beside a takeoff or line-up clearance, that end what a refused takeoff clearance leaves behind
    /// (<see cref="AircraftGroundOps.RefusedTakeoff"/>): a new taxi clearance everywhere, and in an RPO room, where it only makes the pilot repeat
    /// its ready call, a hold or a crossing too. In a solo room those two keep it: the simulated tower clears by it. A new taxi clearance also ends
    /// the line it last entered a runway by (<see cref="AircraftGroundOps.RunwayEntryBarNodeId"/>). Each taxi, line-up and takeoff clearance, and a
    /// RES, is also the word an aircraft waits for after a clearance was taken back (<see cref="AircraftGroundOps.AwaitsWordAfterTakeBack"/>).
    /// </summary>
    private static void EndTakeoffRefusal(AircraftState aircraft, ParsedCommand command, DispatchContext ctx)
    {
        bool isTaxi = command is TaxiCommand or TaxiAutoCommand or ReRouteTaxiCommand;
        if (isTaxi)
        {
            aircraft.Ground.RunwayEntryBarNodeId = null;
        }

        if (isTaxi || IsTakeoffClearance(command) || (command is LineUpAndWaitCommand or ResumeCommand))
        {
            aircraft.Ground.AwaitsWordAfterTakeBack = false;
        }

        if (isTaxi || (!ctx.SoloTrainingMode && (command is HoldPositionCommand or CrossRunwayCommand)))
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

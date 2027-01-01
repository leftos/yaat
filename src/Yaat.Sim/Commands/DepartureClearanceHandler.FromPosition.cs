using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>A takeoff or line-up clearance for an aircraft that holds in position.</summary>
internal static partial class DepartureClearanceHandler
{
    /// <summary>
    /// Lines up an aircraft that holds in position, after a warp onto the pavement or a declined takeoff, on its assigned runway, and has it wait
    /// there or take off. A pilot who declined lined up (<see cref="RejectedTakeoff.AwaitsAnotherClearance"/>) at a field with no ground layout
    /// gets no <see cref="LineUpPhase"/>, which cannot work without one: he stands on the centreline already.
    /// </summary>
    internal static CommandResult LineUpFromPosition(
        AircraftState aircraft,
        DepartureRequest request,
        AirportGroundLayout? groundLayout,
        ILogger logger,
        ActiveRunways activeRunways
    )
    {
        (ClearanceType clearanceType, DepartureInstruction departure, int? assignedAltitude, _, _, _, _) = request;
        if (aircraft.Phases?.AssignedRunway is not { } runway)
        {
            return new CommandResult(false, "No runway assigned — use RWY first");
        }

        // Unlike the hold-short path, this one starts the rebuilt phase list itself instead of leaving
        // it to the tick loop, so the layout has to be threaded in: LineUpPhase.OnStart faults on a null
        // ctx.GroundLayout and the aircraft accepts the clearance without ever moving (issue #315).
        AirportGroundLayout? layout = groundLayout ?? aircraft.Ground.Layout;

        bool isLinedUpAlready = (layout is null) && RejectedTakeoff.AwaitsAnotherClearance(aircraft);

        // Clear the holding phase and rebuild with tower departure phases
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout);
        aircraft.Phases.Clear(ctx);

        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Procedure.DepartureRunway = runway.Designator;
        DepartureRouteResult? routeResult = InsertTowerPhasesAfterCurrent(
            aircraft,
            clearanceType,
            departure,
            assignedAltitude,
            runway,
            logger,
            activeRunways
        );
        if (isLinedUpAlready)
        {
            aircraft.Phases.Phases.RemoveAll(phase => phase is LineUpPhase);
        }

        // No route to the room's active runways: this handler is not given the dispatch context.
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        SyncControllerAssignedAltitude(aircraft, clearanceType, assignedAltitude);

        return BuildDepartureMessage(request, runway.Designator) with
        {
            Advisory = ProcedureSourceSidAdvisory(clearanceType, routeResult, aircraft),
        };
    }
}

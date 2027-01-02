using Yaat.Sim.Commands;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Pilot;

/// <summary>
/// The request of a pilot who holds under a GIVEWAY for traffic that has stopped (<see cref="PilotPendingRequestKind.GiveWayStopped"/>):
/// its call, what answers it, and when it needs no answer any more.
/// </summary>
internal static class StoppedGiveWayRequest
{
    /// <summary>
    /// Says that the aircraft holds for the traffic, which appears stopped, and asks for instructions
    /// (<see cref="PilotResponder.BuildHoldingForStoppedTraffic"/>), routed by where the pilot is tuned, and opens the request.
    /// </summary>
    internal static void Make(PhaseContext ctx, string trafficCallsign)
    {
        AircraftState aircraft = ctx.Aircraft;
        PilotSpeechText line = PilotResponder.BuildHoldingForStoppedTraffic(aircraft, trafficCallsign);
        aircraft.Ground.GiveWayStoppedTrafficReported = true;

        // Routed first: the request then sees that its call still waits for the air.
        PilotResponder.RouteByTunedPosition(aircraft, PilotReportRouting.From(ctx), line);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.GiveWayStopped,
            ctx.ScenarioElapsedSeconds,
            line,
            PilotRequestContext.None
        );
    }

    /// <summary>What <paramref name="command"/> says to the request: whatever moves the pilot on or gives him something else to hold for.</summary>
    internal static PilotPendingRequestResponseState AnswerOf(ParsedCommand command) =>
        command is ResumeCommand or TaxiCommand or TaxiAutoCommand or HoldPositionCommand or GiveWayCommand or FollowGroundCommand
            ? PilotPendingRequestResponseState.Satisfied
            : PilotPendingRequestResponseState.None;

    /// <summary>
    /// Closes the open request once the GIVEWAY it is about is gone, or its traffic no longer stands still. In the second case the pilot may
    /// call again under the same GIVEWAY, should the traffic stop again.
    /// </summary>
    internal static void CloseWhenMoot(AircraftState aircraft, Func<string, AircraftState?>? aircraftLookup)
    {
        if (
            (aircraft.PendingPilotRequest is not { IsOpen: true, Kind: PilotPendingRequestKind.GiveWayStopped } request)
            || StillHoldsForIt(aircraft, aircraftLookup)
        )
        {
            return;
        }

        request.ResponseState = PilotPendingRequestResponseState.Superseded;
        aircraft.Ground.GiveWayStoppedTrafficReported = false;
    }

    private static bool StillHoldsForIt(AircraftState aircraft, Func<string, AircraftState?>? aircraftLookup) =>
        aircraft.Ground.GiveWayStoppedTrafficReported
        && (
            (aircraftLookup is null)
            || (
                (aircraft.Ground.Hold?.YieldTarget is { } traffic)
                && (aircraftLookup(traffic) is { } target)
                && FlightPhysics.IsHeldForStoppedTraffic(aircraft, target)
            )
        );
}

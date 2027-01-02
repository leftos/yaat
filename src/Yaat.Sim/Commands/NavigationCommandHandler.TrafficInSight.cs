namespace Yaat.Sim.Commands;

/// <summary>The pilot's answer to a request to report one aircraft in sight.</summary>
internal static partial class NavigationCommandHandler
{
    /// <summary>
    /// Answers "traffic in sight" when the pilot picks <paramref name="target"/> up now, or has reported it and still sees it, and
    /// makes it the traffic last reported; else he goes on looking for it.
    /// </summary>
    private static CommandResult DispatchReportTrafficInSightForTarget(
        AircraftState aircraft,
        string targetCallsign,
        AircraftState target,
        DispatchContext ctx
    )
    {
        VisualAcquisitionResult result = VisualAcquisition.TryAcquireTraffic(aircraft, target, ctx.Weather);

        if (result.Acquired || (HasNamedInSight(aircraft, targetCallsign) && StillSees(aircraft, target, ctx)))
        {
            aircraft.Approach.ReportTrafficInSight(targetCallsign);
            Pilot.PilotResponder.RouteRpoSayReadback(
                aircraft,
                ctx.SoloTrainingMode,
                ctx.RpoShowPilotSpeech,
                Pilot.PilotResponder.BuildTrafficInSight(aircraft, targetCallsign)
            );
            // Traffic in sight supersedes any in-flight "looking" state.
            aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);
            return CommandDispatcher.Ok("Traffic in sight");
        }

        // Soft-fail: pilot acknowledges the request but can't see the traffic yet.
        // Record the reason in a pilot readback and keep looking each tick via
        // PilotObservationUpdater. A new RTIS (same or different callsign) replaces
        // the prior observation — the latest request always wins.
        string targetCallsignUpper = targetCallsign.ToUpperInvariant();
        aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);
        aircraft.PendingObservations.Add(
            new TrafficAcquisitionObservation(targetCallsignUpper, ctx.ScenarioElapsedSeconds, ArmedAirborne: !aircraft.IsOnGround)
        );
        Pilot.PilotResponder.RouteRpoSayReadback(
            aircraft,
            ctx.SoloTrainingMode,
            ctx.RpoShowPilotSpeech,
            Pilot.PilotResponder.BuildTrafficNegativeContactLooking(aircraft, target.Callsign, result.Reason)
        );
        return CommandDispatcher.Ok($"Looking for traffic — {FormatTrafficFailureHint(result, target)}");
    }

    /// <summary>
    /// Whether the request asks about the traffic last reported, or none, and the report still holds: nothing has hidden that
    /// traffic since. One gone from the session is still reported.
    /// </summary>
    private static bool StandsOnTheLastReport(AircraftState aircraft, string? callsign, DispatchContext ctx)
    {
        AircraftApproachState approach = aircraft.Approach;
        if (!approach.HasReportedTrafficInSight || ((callsign is not null) && (callsign != approach.LastReportedTrafficCallsign)))
        {
            return false;
        }

        return (approach.LastReportedTrafficCallsign is not { } last)
            || (ctx.FindAircraft?.Invoke(last) is not { } traffic)
            || StillSees(aircraft, traffic, ctx);
    }

    private static bool StillSees(AircraftState aircraft, AircraftState traffic, DispatchContext ctx) =>
        VisualAcquisition.TryMaintainTrafficContact(aircraft, traffic, ctx.Weather).Acquired;

    /// <summary>Whether the pilot has reported this very aircraft; a report that named none does not say which it was.</summary>
    private static bool HasNamedInSight(AircraftState aircraft, string callsign) =>
        (aircraft.Approach.LastReportedTrafficCallsign is not null) && aircraft.Approach.HasReportedInSight(callsign);
}

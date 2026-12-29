using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>When a controller has heard the request a pilot's line voices, kept on the request as its line airs, garbles or is answered.</summary>
public sealed partial class SimulationWorld
{
    /// <summary>
    /// The controller's command answered the very request <paramref name="droppedRecall"/> voiced: its words were heard in
    /// effect, so the request stops waiting to be heard. A re-call dropped for any other reason (an unrelated command
    /// answering a check-in, a pilot retuned away) leaves the request unheard until the pilot's re-ask airs clean.
    /// </summary>
    private static void MarkAnsweredRequestHeard(AircraftState aircraft, PilotTransmission droppedRecall, string? answeredRequestLine)
    {
        if (
            (answeredRequestLine is not null)
            && string.Equals(droppedRecall.Text, answeredRequestLine, StringComparison.Ordinal)
            && (aircraft.PendingPilotRequest is { Unheard: true } request)
            && string.Equals(droppedRecall.Text, request.LastPilotLine, StringComparison.Ordinal)
        )
        {
            request.Unheard = false;
            request.AwaitingAir = false;
        }
    }

    private static void StampUnrecordedHearing(PilotPendingRequest request)
    {
        if (request is { HeardAtSeconds: null, Unheard: false, AwaitingAir: false })
        {
            request.HeardAtSeconds = request.FirstRequestedAtSeconds;
        }
    }

    /// <summary>
    /// Marks the speaking aircraft's pending request unheard when the line that voices it went out garbled, and heard again
    /// when it goes out clean (its re-call, or a later re-ask of the same words), so a controller AI answers only what it
    /// heard. The first clean airing of a request still awaiting the air, keyed at <paramref name="elapsedSeconds"/>, also
    /// records the second it ends (<see cref="PilotPendingRequest.HeardAtSeconds"/>). A garbled line first stamps a request
    /// already heard with no airing recorded, so the hearing outlives it.
    /// </summary>
    private void MarkRequestHeard(PilotTransmission transmission, double elapsedSeconds)
    {
        if (
            (FindAircraft(transmission.Callsign)?.PendingPilotRequest is { } request)
            && string.Equals(transmission.Text, request.LastPilotLine, StringComparison.Ordinal)
        )
        {
            if (transmission.IsGarbled)
            {
                StampUnrecordedHearing(request);
            }

            request.Unheard = transmission.IsGarbled;
            if (!transmission.IsGarbled && (request is { AwaitingAir: true, HeardAtSeconds: null }))
            {
                request.HeardAtSeconds = elapsedSeconds + FrequencyState.EstimateAirtimeSeconds(transmission.SpeechText);
                request.AwaitingAir = false;
            }
        }
    }
}

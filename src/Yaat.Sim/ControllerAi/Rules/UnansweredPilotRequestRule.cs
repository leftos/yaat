using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Watchdog: a pilot request this position should answer (taxi, pushback and a give-way to stopped traffic for Ground; takeoff
/// and landing for Local; approach and airspace entry for the radar roles) that is still open after the controller heard it and
/// the pilot has had to ask again — the follow-up the pilot makes on its own clock
/// (<see cref="PilotRequestTracker.NormalFollowUpDelaySeconds"/>). An acknowledged wait never counts: a request standing by, or
/// re-asked after a STANDBY (P/CG STAND BY: the caller re-establishes contact if the delay is
/// lengthy; <see cref="PilotPendingRequest.ReaskedAfterStandby"/>), is not flagged until it goes unanswered after that re-ask and
/// the pilot asks once more. A departure holding for release cannot be cleared (AIM 5-2-7), so its takeoff request is never
/// overdue while the hold stands. A taxi request whose wait never ends by itself, held in a circle of waits nothing breaks or
/// with no route that can be put into words (<see cref="TaxiChooser"/> opens the anomaly, saying which), counts until it is
/// answered, acknowledged or not.
/// </summary>
public sealed class UnansweredPilotRequestRule : IDecisionRule
{
    public string Name => "unanswered-pilot-request";

    public void Evaluate(AiRuleScope scope)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            PilotPendingRequest? request = aircraft.PendingPilotRequest;
            // A call never yet heard (queued, on the air or garbled) is not one left unanswered; a garbled repeat does not undo a hearing.
            if (request is not { IsOpen: true } || !request.HasBeenHeardBy(scope.Now) || !Answers(scope.Position.Role, request.Kind))
            {
                continue;
            }

            if (WaitsWithoutEnd(scope, aircraft, request))
            {
                seen.Add(aircraft.Callsign);
                continue;
            }

            if (!IsOverdue(aircraft, request))
            {
                continue;
            }

            seen.Add(aircraft.Callsign);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.UnansweredPilotRequest,
                scope.Position.PositionId,
                aircraft.Callsign,
                scope.Now,
                $"{request.Kind} request first made at {request.FirstRequestedAtSeconds:F0}s, asked again at {request.LastRequestedAtSeconds:F0}s: {request.LastPilotLine}"
            );
        }

        scope.CloseVanished(AiAnomalyKind.UnansweredPilotRequest, seen);
    }

    private static bool WaitsWithoutEnd(AiRuleScope scope, AircraftState aircraft, PilotPendingRequest request) =>
        scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? memo) && (memo.EndlessWaitAskedAtSeconds == request.FirstRequestedAtSeconds);

    private static bool IsOverdue(AircraftState aircraft, PilotPendingRequest request)
    {
        bool askedAgain = request.LastRequestedAtSeconds > request.ControllerHeardAtSeconds;
        bool waitAcknowledged = (request.ResponseState == PilotPendingRequestResponseState.Standby) || request.ReaskedAfterStandby;
        bool heldForRelease = (request.Kind == PilotPendingRequestKind.Takeoff) && aircraft.Ground.HeldForRelease;
        return askedAgain && !waitAcknowledged && !heldForRelease;
    }

    public static bool Answers(ControlRole role, PilotPendingRequestKind kind) =>
        kind switch
        {
            PilotPendingRequestKind.Taxi or PilotPendingRequestKind.Pushback or PilotPendingRequestKind.GiveWayStopped => role == ControlRole.Ground,
            PilotPendingRequestKind.Takeoff or PilotPendingRequestKind.Landing => role == ControlRole.Local,
            PilotPendingRequestKind.Approach or PilotPendingRequestKind.AirspaceEntry => role is ControlRole.Approach or ControlRole.Center,
            // No AI delivery or radar position answers a clearance or release request yet.
            PilotPendingRequestKind.Clearance or PilotPendingRequestKind.Release => false,
            _ => false,
        };
}

using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// An aircraft this position has given up on (<see cref="AiAircraftMemo.GaveUp"/>): a
/// <see cref="AiAnomalyKind.CommandAbandoned"/> episode tells the room a person has to take it over, and Ground answers its pilot's
/// taxi or pushback request with <c>STBY</c>, once for each asking, so the pilot is not left unanswered. It runs after the rules
/// that serve requests. The episode closes when the aircraft leaves the jurisdiction, its memo is dropped, or it is at a parking
/// stand asking for nothing with no command waiting; never because a request was answered. A departure given up at its stand
/// still asks, and stays flagged.
/// </summary>
public sealed class GivenUpRule : IDecisionRule
{
    public string Name => "given-up";

    public void Evaluate(AiRuleScope scope)
    {
        var flagged = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (!scope.Memos.TryGetValue(aircraft.Callsign, out AiAircraftMemo? memo) || !memo.GaveUp)
            {
                continue;
            }

            PilotPendingRequest? request = MoveRequestOf(aircraft);
            if ((request is null) && IsSettledAtAStand(aircraft))
            {
                continue;
            }

            flagged.Add(aircraft.Callsign);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.CommandAbandoned,
                scope.Position.PositionId,
                aircraft.Callsign,
                scope.Now,
                memo.LastRefusal ?? "no refusal noted"
            );
            if ((request is not null) && OwesStandby(scope, memo, request))
            {
                scope.TryStandBy(aircraft, memo, null, new AiIntent(Name, "given up: the pilot's request waits for a person"), request);
            }
        }

        scope.CloseVanished(AiAnomalyKind.CommandAbandoned, flagged);
    }

    /// <summary>
    /// Parked with nothing waiting out a reaction delay: a waiting push or taxi has answered the request already, and the aircraft
    /// is still to move.
    /// </summary>
    private static bool IsSettledAtAStand(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is AtParkingPhase) && !aircraft.DeferredDispatches.Exists(deferred => deferred.IsReactionDelay);

    private static PilotPendingRequest? MoveRequestOf(AircraftState aircraft) =>
        aircraft.PendingPilotRequest
            is {
                IsOpen: true,
                Kind: PilotPendingRequestKind.Taxi or PilotPendingRequestKind.Pushback or PilotPendingRequestKind.GiveWayStopped
            } request
            ? request
            : null;

    /// <summary>
    /// A request no longer standing by is one not yet answered in this asking: a pilot who asks again after a standby is back at
    /// no answer (<see cref="PilotPendingRequest.ReaskedAfterStandby"/>).
    /// </summary>
    private static bool OwesStandby(AiRuleScope scope, AiAircraftMemo memo, PilotPendingRequest request) =>
        UnansweredPilotRequestRule.Answers(scope.Position.Role, request.Kind)
        && request.HasBeenHeardBy(scope.Now)
        && (request.ResponseState == PilotPendingRequestResponseState.None)
        && (memo.InFlight is null);
}

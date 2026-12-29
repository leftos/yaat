using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Watchdog: a taxi request the controller has heard that is still without a taxi long after its first ask, whatever was answered
/// and whatever the aircraft's phase, so an acknowledged wait (P/CG STAND BY) counts here. A landed arrival off its stand is waited
/// for <see cref="ArrivalWaitSeconds"/>, any other aircraft <see cref="WaitSeconds"/>. A request the controller has never heard does
/// not count; one heard once still counts while a later repeat is garbled (<see cref="PilotPendingRequest.HasBeenHeardBy"/>). A pushback
/// request is <see cref="PushOffStandRule"/>'s to report
/// (<see cref="AiAnomalyKind.PushbackHeld"/>). Keeps nothing between ticks: the request carries its first ask.
/// </summary>
public sealed class LongWaitRule : IDecisionRule
{
    public const double ArrivalWaitSeconds = 300.0;
    public const double WaitSeconds = 600.0;

    public string Name => "long-wait";

    public void Evaluate(AiRuleScope scope)
    {
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (
                aircraft.PendingPilotRequest is not { IsOpen: true, Kind: PilotPendingRequestKind.Taxi } request
                || !request.HasBeenHeardBy(scope.Now)
            )
            {
                continue;
            }

            double waited = scope.Now - request.FirstRequestedAtSeconds;
            if (waited < LongestWaitFor(aircraft, request))
            {
                continue;
            }

            waiting.Add(aircraft.Callsign);
            scope.Tick.Anomalies.Open(
                AiAnomalyKind.LongWait,
                scope.Position.PositionId,
                aircraft.Callsign,
                scope.Now,
                $"taxi request first made {waited:F0}s ago: {request.LastPilotLine}"
            );
        }

        scope.CloseVanished(AiAnomalyKind.LongWait, waiting);
    }

    private static double LongestWaitFor(AircraftState aircraft, PilotPendingRequest request) =>
        (request.TaxiIn && (aircraft.Phases?.CurrentPhase is not AtParkingPhase)) ? ArrivalWaitSeconds : WaitSeconds;
}

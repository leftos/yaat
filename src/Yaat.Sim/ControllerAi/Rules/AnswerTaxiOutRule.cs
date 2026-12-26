using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 1: a parked (or pushed-back) departure with an open ready-to-taxi request gets <c>TAXIAUTO</c> to the
/// airport's runway in use (7110.65 §3-7-2; the pathfinder routes, the phases hold short of every runway on the way) — the
/// runway the facility's assignment policy gives this aircraft when the airport has a knowledge file.
/// </summary>
public sealed class AnswerTaxiOutRule : IQueueServingRule
{
    public string Name => "answer-taxi-out";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.TaxiOut;

    public void BeginPass(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (!Applies(aircraft))
            {
                scope.MemoFor(aircraft).ForgetObservation(Name);
            }
        }
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        AircraftState aircraft = entry.Aircraft;
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (!memo.CanAct(scope.Now) || (aircraft.PendingPilotRequest is not { } request))
        {
            return;
        }

        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (string.IsNullOrWhiteSpace(airport) || scope.Tick.RunwayInUse.For(airport, scope.Tick, scope.Position.PositionId) is not { } decision)
        {
            return;
        }

        string runway = scope.Tick.RunwayInUse.DepartureRunwayFor(aircraft, decision, scope.Tick);
        var intent = new AiIntent(Name, $"ready to taxi answered with runway {runway} ({decision.Rationale})");
        if (scope.TryAnswer(aircraft, memo, $"TAXIAUTO {runway}", intent, request))
        {
            memo.Intent = GroundIntent.TaxiIssued;
        }
    }

    public void EndPass(AiRuleScope scope) { }

    public static bool Applies(AircraftState aircraft) =>
        aircraft.IsOnGround
        && aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, TaxiIn: false, ParkingName: null }
        && aircraft.Phases?.CurrentPhase
            is AtParkingPhase
                or HoldingAfterPushbackPhase
                // A spawn's preset taxi ends at a spot or a taxiway bar, and its delayed call opens the request there.
                or HoldingInPositionPhase
                or HoldingShortPhase { ProtectsARunway: false };
}

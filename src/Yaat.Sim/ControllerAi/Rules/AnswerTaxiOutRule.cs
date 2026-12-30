using Yaat.ControllerAi.Rules;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 1: a parked (or pushed-back) departure with an open ready-to-taxi request gets a <c>TAXI</c>
/// naming the taxiways to the airport's runway in use (7110.65 §3-7-2; the pathfinder routes, the phases hold short of every
/// runway on the way) — the runway the facility's assignment policy gives this aircraft when the airport has a knowledge file.
/// A route that meets other traffic head-on is replaced by another or a standby, and one that cannot be put into words by a
/// standby (<see cref="TaxiChooser"/>).
/// </summary>
public sealed class AnswerTaxiOutRule : IQueueServingRule
{
    private readonly TaxiDeferrals _deferrals = new();

    public string Name => "answer-taxi-out";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.TaxiOut;

    /// <summary>
    /// Forgets the think time of every aircraft in the jurisdiction this rule does not answer, forgets the deferral of every
    /// aircraft it does not answer (one that left the jurisdiction or the world included), and clears the wait edges it wrote
    /// for any aircraft it no longer answers; other rules' edges stay.
    /// </summary>
    public void BeginPass(AiRuleScope scope)
    {
        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (Applies(aircraft, scope.Now))
            {
                answered.Add(aircraft.Callsign);
                continue;
            }

            scope.MemoFor(aircraft).ForgetObservation(Name);
        }

        _deferrals.KeepOnly(answered);
        scope.Waits.KeepOwned(Name, answered);
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        AircraftState aircraft = entry.Aircraft;
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (!memo.CanAct(scope.Now) || (aircraft.PendingPilotRequest is not { } request))
        {
            return;
        }

        var ask = new TaxiAsk(aircraft, memo, request, Name);
        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        if (string.IsNullOrWhiteSpace(airport) || scope.Tick.RunwayInUse.For(airport, scope.Tick, scope.Position.PositionId) is not { } decision)
        {
            scope.Waits.Clear(Name, aircraft.Callsign);
            _deferrals.StandbyIfDeferred(scope, ask, "no runway in use resolved");
            return;
        }

        string runway = scope.Tick.RunwayInUse.DepartureRunwayFor(aircraft, decision, scope.Tick);
        if (ReservedTaxiHold.Holds(scope, ask, layout => ReservedTaxiHold.RouteToRunway(scope, aircraft, layout, runway)))
        {
            return;
        }

        string why = $"ready to taxi answered with runway {runway} ({decision.Rationale})";
        TaxiAnswerOutcome outcome = TaxiChooser.Answer(scope, ask, TaxiDestination.ToRunway(runway), why);
        if (outcome == TaxiAnswerOutcome.Issued)
        {
            memo.Intent = GroundIntent.TaxiIssued;
        }
        else if (outcome == TaxiAnswerOutcome.NotSaid)
        {
            _deferrals.NoteUnanswered(scope, ask);
        }
    }

    /// <summary>Forgets every deferral: a snapshot restore resets the brain.</summary>
    public void Reset() => _deferrals.Clear();

    /// <summary>Whether the rule still keeps a taxi deferral for <paramref name="callsign"/>.</summary>
    internal bool KeepsDeferralFor(string callsign) => _deferrals.Remembers(callsign);

    public void EndPass(AiRuleScope scope) { }

    /// <summary>The aircraft the rule acts on: stopped on the ground where a departure calls ready to taxi, its open call heard.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="nowSeconds">The tick's time: a request whose call is not heard by then is not answered.</param>
    /// <returns>Whether the rule answers its request.</returns>
    public static bool Applies(AircraftState aircraft, double nowSeconds) =>
        aircraft.IsOnGround
        && aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, TaxiIn: false, ParkingName: null } request
        && request.IsHeardBy(nowSeconds)
        && aircraft.Phases?.CurrentPhase
            is AtParkingPhase
                or HoldingAfterPushbackPhase
                // A spawn's preset taxi ends at a spot or a taxiway bar, and its delayed call opens the request there.
                or HoldingInPositionPhase
                or HoldingShortPhase { ProtectsARunway: false };
}

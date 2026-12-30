using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 4: a landed aircraft that has called clear of the runway asking for taxi to a parking spot gets
/// a <c>TAXI</c> naming the taxiways to that spot — or, when the spot has been taken in the meantime, to the pilot's next
/// choice (the readback tells the pilot where it is actually going). A taxi-in request that names no spot is left unanswered
/// for the instructor to assign one. A route that meets other traffic head-on is replaced by another or a standby, and one
/// that cannot be put into words by a standby (<see cref="TaxiChooser"/>).
/// </summary>
public sealed class AnswerTaxiInRule : IQueueServingRule
{
    private static readonly ILogger Log = SimLog.CreateLogger("AnswerTaxiInRule");

    /// <summary>Aircraft already logged as left for the instructor because no other spot fits once theirs was taken.</summary>
    private readonly HashSet<string> _leftForInstructor = new(StringComparer.OrdinalIgnoreCase);

    private readonly TaxiDeferrals _deferrals = new();

    public string Name => "answer-taxi-in";

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.TaxiIn;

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
        if (!memo.CanAct(scope.Now) || (aircraft.PendingPilotRequest is not { ParkingName: { } requested } request))
        {
            return;
        }

        var ask = new TaxiAsk(aircraft, memo, request, Name);
        HashSet<string> taken = ArrivalParkingPicker.TakenSpots(scope.Tick.Snapshot, aircraft.Callsign);
        string? parking = requested;
        string why = $"taxi-in request answered with the parking the pilot asked for, {requested}";
        if (taken.Contains(requested))
        {
            parking = ArrivalParkingPicker.Pick(aircraft, scope.Tick.LayoutFor(aircraft), scope.Tick.Snapshot, 1, scope.Tick.NavDb.AirportSidecars);
            why = $"{requested} is taken; re-picked {parking}";
        }

        if (parking is null)
        {
            LogLeftForInstructorOnce(aircraft.Callsign, requested);
            scope.Waits.Clear(Name, aircraft.Callsign);
            _deferrals.StandbyIfDeferred(scope, ask, $"{requested} is taken and no other spot fits");
            return;
        }

        if (ReservedTaxiHold.Holds(scope, ask, layout => ReservedTaxiHold.RouteToParking(scope, aircraft, layout, parking)))
        {
            return;
        }

        TaxiAnswerOutcome outcome = TaxiChooser.Answer(scope, ask, TaxiDestination.ToParking(parking), why);
        if (outcome == TaxiAnswerOutcome.Issued)
        {
            memo.Intent = GroundIntent.TaxiInIssued;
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

    private void LogLeftForInstructorOnce(string callsign, string requested)
    {
        if (_leftForInstructor.Add(callsign))
        {
            Log.IsTakenAndNoOtherSpot(callsign, requested);
        }
    }

    /// <summary>The aircraft the rule acts on: stopped on the ground where an arrival asks to taxi in, its open call, naming a spot, heard.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="nowSeconds">The tick's time: a request whose call is not heard by then is not answered.</param>
    /// <returns>Whether the rule answers its request.</returns>
    public static bool Applies(AircraftState aircraft, double nowSeconds) =>
        aircraft.IsOnGround
        && aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, TaxiIn: true, ParkingName: not null } request
        && request.IsHeardBy(nowSeconds)
        // A taxiway spawn bound for its own field asks for parking from where it spawned (AtParkingPhase).
        && aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingInPositionPhase or AtParkingPhase;
}

internal static partial class AnswerTaxiInRuleLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: {Requested} is taken and no other spot fits; left for the instructor")]
    internal static partial void IsTakenAndNoOtherSpot(this ILogger logger, string callsign, string requested);
}

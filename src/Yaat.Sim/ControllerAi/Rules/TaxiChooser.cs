using System.Diagnostics;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>What AI Ground answers a taxi request with.</summary>
internal abstract record TaxiDecision
{
    /// <summary>Issue the taxi.</summary>
    /// <param name="Route">The route its words resolve to.</param>
    /// <param name="Why">What to add to the rationale; empty for the first choice.</param>
    internal sealed record Clear(TaxiRoute Route, string Why) : TaxiDecision
    {
        /// <summary>The core's taxi.</summary>
        public required Instruction.Taxi Taxi { get; init; }
    }

    /// <summary>Stand by: every route within the cost bound meets other traffic, or no route can be put into words.</summary>
    /// <param name="Said">The reason the crew hears, whose coded form the command carries.</param>
    /// <param name="Logged">The reason in the rationale, by callsign.</param>
    /// <param name="WaitsOn">The callsigns waited for; empty when it waits for no traffic.</param>
    /// <param name="NeverEnds">Why nothing the AI does ends the wait, the anomaly's detail; null for a wait that ends.</param>
    internal sealed record Hold(SaidReason Said, string Logged, IReadOnlySet<string> WaitsOn, string? NeverEnds) : TaxiDecision
    {
        /// <summary>The core's standby as an instruction.</summary>
        public required Instruction.Standby Standby { get; init; }

        /// <summary>The core's standby, with the reason the crew hears for it.</summary>
        internal static Hold Of(TaxiChoice.Standby standby, SaidReason said) =>
            new(said, standby.Logged, standby.Blockers.ToHashSet(StringComparer.Ordinal), standby.NeverEnds)
            {
                Standby = new Instruction.Standby(standby.Cause, standby.Blockers),
            };
    }

    /// <summary>
    /// Stand by for a held push whose reserved alley the first choice enters, as <see cref="ReservedTaxiHold"/> holds one the router's
    /// rough route enters. A held push makes its reservation again on each tick it is held, so
    /// this is never remembered: the next pass judges it again.
    /// </summary>
    /// <param name="Reservation">The reservation.</param>
    internal sealed record Reserved(GroundReservation Reservation) : TaxiDecision;
}

/// <summary>A taxi request judged to wait, and what it was judged for: another first ask or destination is another request.</summary>
/// <param name="FirstRequestedAtSeconds">The request's first ask.</param>
/// <param name="To">Where it was to taxi.</param>
/// <param name="JudgedAtSeconds">When its routes were compared with the traffic.</param>
/// <param name="Decision">The standby decided.</param>
internal sealed record HeldTaxi(double FirstRequestedAtSeconds, TaxiDestination To, double JudgedAtSeconds, TaxiDecision.Hold Decision);

/// <summary>What came of answering a taxi request on one tick.</summary>
internal enum TaxiAnswerOutcome
{
    /// <summary>The taxi was issued.</summary>
    Issued,

    /// <summary>The request waits: for other traffic, or for a route that can be put into words.</summary>
    Held,

    /// <summary>Nothing could be said yet; a later tick tries again.</summary>
    NotSaid,
}

/// <summary>
/// Answers a taxi request with what the core chooses (<see cref="TaxiChoice"/>), over the tick's traffic, the router and the wording of
/// taxis (<see cref="RouteService"/>). Every taxi names its taxiways, as a controller says it, and the route those words resolve to is
/// the one judged, remembered and issued. What the crew hears of a standby is worded here, when it is judged.
/// </summary>
internal static class TaxiChooser
{
    /// <summary>The standby's reason when several aircraft block the route.</summary>
    internal static readonly SaidReason MultipleAircraft = SaidReason.Of("multiple aircraft on your route", new MultipleOnRoute());

    /// <summary>The standby's reason when no route can be put into words.</summary>
    internal static readonly SaidReason WorkingOnRoute = SaidReason.Of("working on your route", new WorkingOnRoute());

    /// <summary>
    /// Answers <paramref name="ask"/> with a taxi to <paramref name="to"/>, or a standby said once per asking, as
    /// <see cref="ReservedTaxiHold"/> says its own. No route is computed on a tick that could not transmit the answer.
    /// </summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="ask">The request.</param>
    /// <param name="to">Where the aircraft is to taxi.</param>
    /// <param name="why">The rationale of a taxi to there.</param>
    public static TaxiAnswerOutcome Answer(AiRuleScope scope, TaxiAsk ask, TaxiDestination to, string why)
    {
        if (!IsReady(scope, ask))
        {
            // Too early to be sent: all TryAnswer would do now is keep the think clock running, and there is no command to name yet.
            ask.Memo.Observe(ask.Rule, scope.Now);
            return TaxiAnswerOutcome.NotSaid;
        }

        TaxiDecision decision = Decide(scope, ask, to);
        if (decision is TaxiDecision.Hold hold)
        {
            StandBy(scope, ask, hold);
            return TaxiAnswerOutcome.Held;
        }

        if (decision is TaxiDecision.Reserved reserved)
        {
            ReservedTaxiHold.StandBy(scope, ask, reserved.Reservation);
            return TaxiAnswerOutcome.Held;
        }

        var clear = (TaxiDecision.Clear)decision;
        string rationale = (clear.Why.Length == 0) ? why : $"{why}; {clear.Why}";
        if (!scope.TryAnswer(ask, clear.Taxi, rationale, standbySaid: null))
        {
            return TaxiAnswerOutcome.NotSaid;
        }

        scope.Waits.Clear(ask.Rule, ask.Aircraft.Callsign);
        ask.Memo.EndlessWaitAskedAtSeconds = null;
        ask.Memo.IssuedTaxi = IssuedOf(clear.Route, to, scope, ask);
        return TaxiAnswerOutcome.Issued;
    }

    /// <summary>What to remember of an issued taxi; null when it has nothing to drive, the aircraft already standing where it goes.</summary>
    private static IssuedTaxi? IssuedOf(TaxiRoute route, TaxiDestination to, AiRuleScope scope, TaxiAsk ask) =>
        (route.Segments.Count == 0) ? null : new IssuedTaxi(route, to, scope.Now, ask.Aircraft.Ground.AssignedTaxiRoute);

    /// <summary>
    /// The core's answer to this very request (<see cref="TaxiChoice.ForRequest"/>): the standby last judged for it, with the words it was
    /// given then, until it is due to be judged again.
    /// </summary>
    private static TaxiDecision Decide(AiRuleScope scope, TaxiAsk ask, TaxiDestination to)
    {
        var judging = new Judging(scope, ask, to);
        AircraftMemory memory = ask.Memo.Memory;
        RememberedStandby? before = memory.HeldTaxi;
        var choice = TaxiChoice.ForRequest(judging.Question, ask.Request.FirstRequestedAtSeconds, memory);
        if (!ReferenceEquals(memory.HeldTaxi, before))
        {
            ask.Memo.KeepHeldWords((memory.HeldTaxi is { } judged) ? judging.Said(judged.Standby) : null);
        }

        return (ask.Memo.HeldTaxi is { } held) ? held.Decision : judging.DecisionOf(choice);
    }

    /// <summary>
    /// Records what the asker waits on and says so, once per asking. A wait that never ends by itself opens an anomaly saying why,
    /// which <see cref="UnansweredPilotRequestRule"/> keeps open until the request is answered.
    /// </summary>
    private static void StandBy(AiRuleScope scope, TaxiAsk ask, TaxiDecision.Hold hold)
    {
        scope.Waits.Set(ask.Rule, ask.Aircraft.Callsign, hold.WaitsOn);
        if (hold.NeverEnds is { } detail)
        {
            ask.Memo.EndlessWaitAskedAtSeconds = ask.Request.FirstRequestedAtSeconds;
            scope.Tick.Anomalies.Open(AiAnomalyKind.UnansweredPilotRequest, scope.Position.PositionId, ask.Aircraft.Callsign, scope.Now, detail);
        }

        if (ask.Request.ResponseState == PilotPendingRequestResponseState.None)
        {
            scope.TryAnswer(ask, hold.Standby, $"taxi requested; standby: {hold.Logged}", hold.Said);
        }
    }

    private static bool IsReady(AiRuleScope scope, TaxiAsk ask) =>
        scope.Pacing.CanTransmit(scope.Now)
        && (scope.Now >= ask.Request.ControllerHeardAtSeconds + AiPacing.ThinkTimeSeconds(ask.Aircraft.Callsign, ask.Rule));

    /// <summary>One request put to the core: the question, and what its answer's tickets and ids stand for.</summary>
    private sealed class Judging
    {
        private readonly AiRuleScope _scope;
        private readonly TaxiAsk _ask;
        private readonly RouteService _routes;

        /// <summary>The reservation the route last asked about enters; null when it enters none.</summary>
        private GroundReservation? _reservation;

        public Judging(AiRuleScope scope, TaxiAsk ask, TaxiDestination to)
        {
            _scope = scope;
            _ask = ask;
            _routes = new RouteService(scope);
            Question = new TaxiQuestion
            {
                Asker = scope.Picture.AircraftOf(ask.Aircraft.Callsign),
                Goal = new TaxiGoal(to.Runway, to.Parking),
                Traffic = scope.Picture,
                Routes = _routes,
                IssuedTo = id => scope.Memos.GetValueOrDefault(id)?.Memory.IssuedRoute,
                Waits = scope.Waits.Core,
                EntersReservedAlley = route => EntersReservedAlley(route.Ticket),
            };
        }

        public TaxiQuestion Question { get; }

        /// <summary>
        /// The answer a choice other than a standby stands for. A standby never comes here: <see cref="TaxiChoice.ForRequest"/> remembers
        /// every one it returns, and it is answered from the memo, with the words it was judged with.
        /// </summary>
        public TaxiDecision DecisionOf(TaxiChoice choice) =>
            choice switch
            {
                TaxiChoice.Issue issue => ClearOf(issue),
                TaxiChoice.Reserved => new TaxiDecision.Reserved(
                    _reservation ?? throw new InvalidOperationException($"{_ask.Aircraft.Callsign} is held for a reservation no route entered")
                ),
                _ => throw new UnreachableException($"{choice.GetType().Name} is neither a taxi to issue nor one held for a reservation"),
            };

        private TaxiDecision.Clear ClearOf(TaxiChoice.Issue issue)
        {
            var taxi = new Instruction.Taxi(issue.Route.Taxiways, Question.Goal, issue.Route.Ticket);
            return new TaxiDecision.Clear(_routes.RouteOf(taxi.Ticket), issue.Why) { Taxi = taxi };
        }

        /// <summary>What the crew hears of the standby, with the traffic as it is now.</summary>
        public SaidReason Said(TaxiChoice.Standby standby) =>
            standby.Cause switch
            {
                StandbyCause.TrafficOnRoute => TrafficSaid(standby),
                StandbyCause.SeveralOnRoute => MultipleAircraft,
                StandbyCause.NoRoute => WorkingOnRoute,
                _ => throw new ArgumentOutOfRangeException(nameof(standby), standby.Cause, "Not a defined StandbyCause value"),
            };

        private SaidReason TrafficSaid(TaxiChoice.Standby standby)
        {
            string callsign = standby.Blockers.Single();
            AircraftState blocker = _scope.Tick.Snapshot.First(aircraft => string.Equals(aircraft.Callsign, callsign, StringComparison.Ordinal));
            AirportGroundLayout layout =
                _scope.Tick.LayoutFor(_ask.Aircraft)
                ?? throw new InvalidOperationException($"{_ask.Aircraft.Callsign} waits for traffic on its route and is on no ground layout");
            return GroundTrafficSaid.Traffic(blocker, layout, standby.BlockerHasRoute);
        }

        private bool EntersReservedAlley(int ticket)
        {
            _reservation = ReservedTaxiHold.ReservationOn(_scope, _ask, _routes.RouteOf(ticket));
            return _reservation is not null;
        }
    }
}

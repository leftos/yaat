using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>What AI Ground remembers of its answer to a taxi request, in the words the crew hears.</summary>
internal abstract record TaxiDecision
{
    /// <summary>Stand by: every route within the cost bound meets other traffic, or no route can be put into words.</summary>
    /// <param name="Said">The reason the crew hears, whose coded form the command carries.</param>
    /// <param name="WaitsOn">The callsigns waited for; empty when it waits for no traffic.</param>
    /// <param name="NeverEnds">Why nothing the AI does ends the wait, the anomaly's detail; null for a wait that ends.</param>
    internal sealed record Hold(SaidReason Said, IReadOnlySet<string> WaitsOn, string? NeverEnds) : TaxiDecision
    {
        /// <summary>The core's standby, with the reason the crew hears for it.</summary>
        internal static Hold Of(TaxiChoice.Standby standby, SaidReason said) =>
            new(said, standby.Blockers.ToHashSet(StringComparer.Ordinal), standby.NeverEnds);
    }
}

/// <summary>A taxi request judged to wait, and what it was judged for: another first ask or destination is another request.</summary>
/// <param name="FirstRequestedAtSeconds">The request's first ask.</param>
/// <param name="To">Where it was to taxi.</param>
/// <param name="JudgedAtSeconds">When its routes were compared with the traffic.</param>
/// <param name="Decision">The standby decided.</param>
internal sealed record HeldTaxi(double FirstRequestedAtSeconds, TaxiDestination To, double JudgedAtSeconds, TaxiDecision.Hold Decision);

/// <summary>
/// Answers a taxi request with what the core decides (<see cref="TaxiAnswer"/>), over the tick's traffic, the router and the wording of
/// taxis (<see cref="RouteService"/>), and sends it. Every taxi names its taxiways, as a controller says it, and the route those words
/// resolve to is the one judged, remembered and issued. What the crew hears of a standby is worded here, when it is judged.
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
    /// <returns>What came of it.</returns>
    public static TaxiAnswerOutcome Answer(AiRuleScope scope, TaxiAsk ask, TaxiDestination to, string why)
    {
        var judging = new Judging(scope, ask, to);
        AircraftMemory memory = ask.Memo.Memory;
        RememberedStandby? before = memory.HeldTaxi;
        TaxiReply reply = TaxiAnswer.To(judging.RequestOf(why));
        if (!ReferenceEquals(memory.HeldTaxi, before))
        {
            ask.Memo.KeepHeldWords((memory.HeldTaxi is { } judged) ? judging.Said(judged.Standby) : null);
        }

        if (reply.Finding is { } finding)
        {
            // UnansweredPilotRequestRule keeps the episode open until the request is answered.
            scope.Tick.Anomalies.Open(AiAnomalyKind.UnansweredPilotRequest, finding.PositionId, finding.AircraftId, scope.Now, finding.Detail);
        }

        if (reply.Issued is { } issued)
        {
            scope.SendAnswer(ask, issued, judging.SaidWith(reply));
        }

        if (reply.Route is { } route)
        {
            ask.Memo.IssuedTaxi = IssuedOf(judging.RouteOf(route), to, scope, ask);
        }

        return reply.Outcome;
    }

    /// <summary>What to remember of an issued taxi; null when it has nothing to drive, the aircraft already standing where it goes.</summary>
    private static IssuedTaxi? IssuedOf(TaxiRoute route, TaxiDestination to, AiRuleScope scope, TaxiAsk ask) =>
        (route.Segments.Count == 0) ? null : new IssuedTaxi(route, to, scope.Now, ask.Aircraft.Ground.AssignedTaxiRoute);

    /// <summary>One request put to the core: the question, and what its answer's tickets and ids stand for.</summary>
    private sealed class Judging
    {
        private readonly AiRuleScope _scope;
        private readonly TaxiAsk _ask;
        private readonly RouteService _routes;
        private readonly TaxiQuestion _question;

        /// <summary>The reservation the route last asked about enters; null when it enters none.</summary>
        private Reservation? _reservation;

        public Judging(AiRuleScope scope, TaxiAsk ask, TaxiDestination to)
        {
            _scope = scope;
            _ask = ask;
            _routes = new RouteService(scope);
            _question = new TaxiQuestion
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

        /// <summary>The request as the core answers it.</summary>
        /// <param name="why">The rationale of a taxi to its goal.</param>
        public TaxiRequest RequestOf(string why) =>
            new()
            {
                Question = _question,
                Hold = ReservedTaxiHold.QuestionOf(_scope, _ask),
                ReservationFound = () => _reservation,
                Why = why,
                CanTransmit = _scope.Pacing.CanTransmit(_scope.Now),
                Desk = _scope.Desk,
                Memory = _ask.Memo.Memory,
            };

        /// <summary>The taxi route a route of the core's answer stands for.</summary>
        public TaxiRoute RouteOf(WordedRoute route) => _routes.RouteOf(route.Ticket);

        /// <summary>
        /// The reason the crew hears with the answer's instruction: for a held push it is worded now, for any other standby it is the
        /// one kept when the standby was judged, which may be an earlier tick; null for a taxi.
        /// </summary>
        public SaidReason? SaidWith(TaxiReply reply) =>
            reply.Issued?.Instruction switch
            {
                Instruction.Standby { Cause: StandbyCause.PushingAhead } standby => InstructionWords.ReasonOf(
                    standby,
                    _ask.Aircraft,
                    (reply.HeldBy is { } held) ? _scope.Reservations.MadeFrom(held).Holder : null
                ),
                Instruction.Standby => _ask.Memo.HeldTaxi?.Decision.Said,
                _ => null,
            };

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

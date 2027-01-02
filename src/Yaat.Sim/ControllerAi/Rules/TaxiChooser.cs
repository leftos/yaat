using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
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
/// Runs the core's taxi rules (<see cref="TaxiRequestRule"/>) over the tick's traffic, with the router, the wording of taxis and the
/// field's runways and stands behind them (<see cref="TaxiAnswerHost"/>), and sends what they decide. Every taxi names its taxiways, as
/// a controller says it, and the route those words resolve to is the one judged, remembered and issued. What the crew hears of a standby
/// is worded here, when it is judged.
/// </summary>
internal static class TaxiChooser
{
    /// <summary>The standby's reason when several aircraft block the route.</summary>
    internal static readonly SaidReason MultipleAircraft = SaidReason.Of("multiple aircraft on your route", new MultipleOnRoute());

    /// <summary>The standby's reason when no route can be put into words.</summary>
    internal static readonly SaidReason WorkingOnRoute = SaidReason.Of("working on your route", new WorkingOnRoute());

    /// <summary>
    /// The pass of <paramref name="rule"/> over the jurisdiction (<see cref="TaxiRequestRule.BeginPass"/>). The memo of every aircraft it
    /// does not answer is asked for, which also notes the ground layout the aircraft is on now.
    /// </summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="rule">The core's rule.</param>
    /// <param name="applies">Whether the rule answers an aircraft's request at that time.</param>
    public static void BeginPass(AiRuleScope scope, TaxiRequestRule rule, Func<AircraftState, double, bool> applies)
    {
        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            if (applies(aircraft, scope.Now))
            {
                answered.Add(aircraft.Callsign);
            }
            else
            {
                scope.MemoFor(aircraft);
            }
        }

        rule.BeginPass(scope.Jurisdiction.Select(aircraft => aircraft.Callsign), answered, scope.Desk, scope.Waits.Core);
    }

    /// <summary>Has <paramref name="rule"/> serve the open request of <paramref name="aircraft"/>, and sends what it decides.</summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="aircraft">The aircraft whose turn it is.</param>
    /// <param name="rule">The core's rule.</param>
    /// <returns>What the core decided.</returns>
    public static TaxiServed Serve(AiRuleScope scope, AircraftState aircraft, TaxiRequestRule rule)
    {
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (aircraft.PendingPilotRequest is not { } request)
        {
            return new TaxiServed();
        }

        var ask = new TaxiAsk(aircraft, memo, request, rule.Name);
        var host = new TaxiAnswerHost(scope);
        TaxiTurn turn = host.TurnOf(ask);
        RememberedStandby? before = memo.Memory.HeldTaxi;
        TaxiServed served = rule.Serve(turn);
        if ((served.Standby is { } standby) && TrySayStandby(scope, ask, standby, served.HeldBy))
        {
            rule.NoteSaid(turn.Asker, standby);
        }

        if (served.Answer is { } reply)
        {
            CarryOut(scope, ask, host, before, reply);
        }

        return served;
    }

    /// <summary>
    /// Answers <paramref name="ask"/> with a taxi to <paramref name="to"/>, or a standby said once per asking, with no look at the
    /// reservations first. No route is computed on a tick that could not transmit the answer.
    /// </summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="ask">The request.</param>
    /// <param name="to">Where the aircraft is to taxi.</param>
    /// <param name="why">The rationale of a taxi to there.</param>
    /// <returns>What came of it.</returns>
    public static TaxiAnswerOutcome Answer(AiRuleScope scope, TaxiAsk ask, TaxiDestination to, string why)
    {
        var host = new TaxiAnswerHost(scope);
        RememberedStandby? before = ask.Memo.Memory.HeldTaxi;
        TaxiReply reply = TaxiAnswer.To(host.TurnOf(ask).RequestUnder(ask.Rule, new TaxiGoal(to.Runway, to.Parking), why));
        CarryOut(scope, ask, host, before, reply);
        return reply.Outcome;
    }

    /// <summary>Says a standby the core gave in place of an answer, once the think time is over and the position may transmit.</summary>
    /// <param name="scope">The rule evaluation.</param>
    /// <param name="ask">The request.</param>
    /// <param name="standby">The standby.</param>
    /// <param name="heldBy">The reservation that holds the request; null for a plain standby.</param>
    /// <returns>Whether it went out.</returns>
    internal static bool TrySayStandby(AiRuleScope scope, TaxiAsk ask, StandbyAnswer standby, Reservation? heldBy)
    {
        SaidReason? said = InstructionWords.ReasonOf(standby.Instruction, ask.Aircraft, HolderOf(scope, heldBy));
        return scope.TryStandBy(ask.Aircraft, ask.Memo, said, new AiIntent(standby.Why.Rule, standby.Why.Detail), ask.Request);
    }

    /// <summary>Keeps the words of a standby just judged, opens the anomaly, sends the answer and remembers the taxi, in that order.</summary>
    private static void CarryOut(AiRuleScope scope, TaxiAsk ask, TaxiAnswerHost host, RememberedStandby? before, TaxiReply reply)
    {
        RememberedStandby? held = ask.Memo.Memory.HeldTaxi;
        if (!ReferenceEquals(held, before))
        {
            ask.Memo.KeepHeldWords((held is null) ? null : Said(scope, ask, held.Standby));
        }

        if (reply.Finding is { } finding)
        {
            OpenEndlessWait(scope, finding);
        }

        if (reply.Issued is not { } issued)
        {
            return;
        }

        scope.SendAnswer(ask, issued, SaidWith(scope, ask, reply));
        if ((reply.Route is { } route) && (issued.Instruction is Instruction.Taxi taxi))
        {
            TaxiRoute given = host.RouteOf(route.Ticket);
            ask.Memo.IssuedTaxi = IssuedOf(given, taxi, scope, ask);
            ask.Memo.StretchHold =
                (taxi.HoldShortOf is null)
                    ? null
                    : new StretchHold(given.HoldShortPoints.Single(bar => bar.Reason == HoldShortReason.ExplicitHoldShort).NodeId, null);
        }
    }

    /// <summary>
    /// Opens the anomaly of a wait that never ends; <see cref="UnansweredPilotRequestRule"/> keeps the episode open until the request is
    /// answered.
    /// </summary>
    internal static void OpenEndlessWait(AiRuleScope scope, Finding.EndlessTaxiWait finding) =>
        scope.Tick.Anomalies.Open(AiAnomalyKind.UnansweredPilotRequest, finding.PositionId, finding.AircraftId, scope.Now, finding.Detail);

    /// <summary>What to remember of an issued taxi; null when it has nothing to drive, the aircraft already standing where it goes.</summary>
    private static IssuedTaxi? IssuedOf(TaxiRoute route, Instruction.Taxi taxi, AiRuleScope scope, TaxiAsk ask) =>
        (route.Segments.Count == 0)
            ? null
            : new IssuedTaxi(
                route,
                new TaxiDestination(taxi.Goal.RunwayEnd, taxi.Goal.Stand),
                scope.Now,
                ask.Aircraft.Ground.AssignedTaxiRoute,
                taxi.Condition?.AircraftId
            );

    /// <summary>
    /// The reason the crew hears with the answer's instruction: for a held push it is worded now, for any other standby it is the one kept
    /// when the standby was judged, which may be an earlier tick; null for a taxi.
    /// </summary>
    private static SaidReason? SaidWith(AiRuleScope scope, TaxiAsk ask, TaxiReply reply) =>
        reply.Issued?.Instruction switch
        {
            Instruction.Standby { Cause: StandbyCause.PushingAhead } standby => InstructionWords.ReasonOf(
                standby,
                ask.Aircraft,
                HolderOf(scope, reply.HeldBy)
            ),
            Instruction.Standby => ask.Memo.HeldTaxi?.Decision.Said,
            _ => null,
        };

    private static AircraftState? HolderOf(AiRuleScope scope, Reservation? heldBy) =>
        (heldBy is null) ? null : scope.Reservations.MadeFrom(heldBy).Holder;

    /// <summary>What the crew hears of the standby, with the traffic as it is now.</summary>
    internal static SaidReason Said(AiRuleScope scope, TaxiAsk ask, TaxiChoice.Standby standby) =>
        standby.Cause switch
        {
            StandbyCause.TrafficOnRoute => TrafficSaid(scope, ask, standby),
            StandbyCause.SeveralOnRoute => MultipleAircraft,
            StandbyCause.NoRoute => WorkingOnRoute,
            _ => throw new ArgumentOutOfRangeException(nameof(standby), standby.Cause, "Not a defined StandbyCause value"),
        };

    private static SaidReason TrafficSaid(AiRuleScope scope, TaxiAsk ask, TaxiChoice.Standby standby)
    {
        string callsign = standby.Blockers.Single();
        AircraftState blocker = scope.Tick.Snapshot.First(aircraft => string.Equals(aircraft.Callsign, callsign, StringComparison.Ordinal));
        AirportGroundLayout layout =
            scope.Tick.LayoutFor(ask.Aircraft)
            ?? throw new InvalidOperationException($"{ask.Aircraft.Callsign} waits for traffic on its route and is on no ground layout");
        return GroundTrafficSaid.Traffic(blocker, layout, standby.BlockerHasRoute);
    }
}

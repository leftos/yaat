using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Rules;

/// <summary>One taxi request whose turn it is in the position's queue, and all that its answer is decided from.</summary>
internal sealed record TaxiTurn
{
    /// <summary>The aircraft that asks, as <see cref="Traffic"/> shows it.</summary>
    public required AircraftPicture Asker { get; init; }

    /// <summary>The traffic.</summary>
    public required TrafficPicture Traffic { get; init; }

    /// <summary>The position's desk.</summary>
    public required Desk Desk { get; init; }

    /// <summary>What the position remembers of the asker.</summary>
    public required AircraftMemory Memory { get; init; }

    /// <summary>The position may speak now.</summary>
    public required bool CanTransmit { get; init; }

    /// <summary>The tick's reservations.</summary>
    public required Reservations Reservations { get; init; }

    /// <summary>The position's waits, which the answer changes.</summary>
    public required WaitGraph Waits { get; init; }

    /// <summary>The ids an aircraft yields to by itself or was told to wait for.</summary>
    public required Func<string, IEnumerable<string>> YieldsOf { get; init; }

    /// <summary>The taxi last issued to another aircraft; null when it has none.</summary>
    public required Func<string, IssuedRoute?> IssuedTo { get; init; }

    /// <summary>The host's answers.</summary>
    public required ITaxiAnswerHost Host { get; init; }

    /// <summary>The request as a held push's reservation may hold it.</summary>
    /// <param name="rule">The name of the rule that answers.</param>
    /// <returns>The question.</returns>
    public HoldQuestion HoldUnder(string rule) =>
        new()
        {
            Asker = Asker,
            Rule = rule,
            Reservations = Reservations,
            Waits = Waits,
            YieldsOf = YieldsOf,
        };

    /// <summary>The request with its goal, as <see cref="TaxiAnswer"/> answers it.</summary>
    /// <param name="rule">The name of the rule that answers.</param>
    /// <param name="goal">Where the asker is to taxi.</param>
    /// <param name="why">Why there, for the developer.</param>
    /// <returns>The request.</returns>
    public TaxiRequest RequestUnder(string rule, TaxiGoal goal, string why)
    {
        HoldQuestion hold = HoldUnder(rule);
        Reservation? entered = null;
        return new TaxiRequest
        {
            Question = new TaxiQuestion
            {
                Asker = Asker,
                Goal = goal,
                Traffic = Traffic,
                Routes = Host.Routes,
                IssuedTo = IssuedTo,
                Waits = Waits,
                EntersReservedAlley = route =>
                {
                    entered = ReservedHold.ReservationOn(hold, () => route.Route);
                    return entered is not null;
                },
                ConditionFor = (route, conflict) =>
                    Host.ConditionFor(
                        new ConditionQuery(
                            Asker.Id,
                            route.Ticket,
                            conflict.AircraftId,
                            conflict.Leg,
                            conflict.LastLeg,
                            conflict.Kind == RouteConflictKind.HeadOn
                        )
                    ),
            },
            Hold = hold,
            ReservationFound = () => entered,
            Why = why,
            CanTransmit = CanTransmit,
            Desk = Desk,
            Memory = Memory,
        };
    }
}

/// <summary>What serving a taxi request came to, for the host to say and to remember; nothing at all when every member is unset.</summary>
internal sealed record TaxiServed
{
    /// <summary>
    /// A standby to say in place of an answer, for a held push or a plain one. It has no number yet: the host has the desk give it one,
    /// and tells <see cref="TaxiRequestRule.NoteSaid"/> when it went out.
    /// </summary>
    public StandbyAnswer? Standby { get; init; }

    /// <summary>The reservation that holds the request before it is answered; null when none does.</summary>
    public Reservation? HeldBy { get; init; }

    /// <summary>The answer; null when the request was not brought that far.</summary>
    public TaxiReply? Answer { get; init; }

    /// <summary>There is nowhere to send the asker.</summary>
    public bool HasNoGoal { get; init; }
}

/// <summary>Where a rule sends the asker, or why it cannot.</summary>
/// <param name="Goal">The goal; null when there is none.</param>
/// <param name="Why">Why there, or why nowhere, for the developer.</param>
internal readonly record struct TaxiPlan(TaxiGoal? Goal, string Why);

/// <summary>
/// The part the two rules that answer taxi requests share; they differ in where they send the asker. One object per rule and position,
/// since it keeps the requests the rule passed over. The host ranks the requests among the position's other work, so a rule runs in
/// parts: a pass over the position's aircraft, then each request at its turn.
/// </summary>
/// <param name="name">The rule's name.</param>
/// <param name="issued">What the position has done for an aircraft once the rule has issued its taxi.</param>
internal abstract class TaxiRequestRule(string name, AircraftIntent issued)
{
    private readonly TaxiDeferrals _deferrals = new();

    /// <summary>The rule's name.</summary>
    public string Name => name;

    /// <summary>
    /// Forgets the think time, the passed-over request and the rule's waits of every aircraft it does not answer. Other rules' waits stay.
    /// </summary>
    /// <param name="responsibleFor">The ids of the aircraft the position is responsible for.</param>
    /// <param name="answered">The ids of those among them whose request the rule answers.</param>
    /// <param name="desk">The position's desk.</param>
    /// <param name="waits">The position's waits.</param>
    public void BeginPass(IEnumerable<string> responsibleFor, IReadOnlySet<string> answered, Desk desk, WaitGraph waits)
    {
        foreach (string id in responsibleFor.Where(id => !answered.Contains(id)))
        {
            desk.Forget(name, id);
        }

        _deferrals.KeepOnly(answered);
        waits.KeepOwned(name, answered);
    }

    /// <summary>
    /// Serves one request: nothing while the asker may be told nothing or asks for nothing; else its goal is found, a held push may hold
    /// it, and what is left is answered.
    /// </summary>
    /// <param name="turn">The request.</param>
    /// <returns>What to say and to remember.</returns>
    public TaxiServed Serve(TaxiTurn turn)
    {
        string asker = turn.Asker.Id;
        if (!turn.Memory.CanAct(turn.Traffic.NowSeconds) || (turn.Asker.Ask is null))
        {
            return new TaxiServed();
        }

        TaxiPlan plan = PlanFor(turn.Host, asker);
        if (plan.Goal is not { } goal)
        {
            turn.Waits.Clear(name, asker);
            return new TaxiServed { HasNoGoal = true, Standby = _deferrals.StandbyIfDeferred(turn.Asker, name, plan.Why) };
        }

        if (ReservedHold.Judge(turn.HoldUnder(name), turn.CanTransmit, () => turn.Host.RoughRoute(asker, goal)) is { } held)
        {
            return new TaxiServed { HeldBy = held.By, Standby = held.Standby };
        }

        TaxiReply reply = TaxiAnswer.To(turn.RequestUnder(name, goal, plan.Why));
        Remember(turn, reply.Outcome);
        return new TaxiServed { Answer = reply };
    }

    /// <summary>Notes that a standby of <see cref="Serve"/> went out: a plain one is said once per asking.</summary>
    /// <param name="asker">The aircraft that asks, with its open request.</param>
    /// <param name="standby">The standby.</param>
    public void NoteSaid(AircraftPicture asker, StandbyAnswer standby)
    {
        if (standby.Instruction.Cause == StandbyCause.NotSaid)
        {
            _deferrals.NoteSaid(asker);
        }
    }

    /// <summary>Whether the rule still keeps a passed-over request of the aircraft, or the plain standby said for one.</summary>
    public bool KeepsDeferralFor(string aircraftId) => _deferrals.Remembers(aircraftId);

    /// <summary>Forgets every passed-over request.</summary>
    public void Reset() => _deferrals.Clear();

    /// <summary>Asks the host where the asker is to taxi.</summary>
    /// <param name="host">The host.</param>
    /// <param name="aircraftId">The asker's id.</param>
    /// <returns>The goal, or why there is none.</returns>
    protected abstract TaxiPlan PlanFor(ITaxiAnswerHost host, string aircraftId);

    private void Remember(TaxiTurn turn, TaxiAnswerOutcome outcome)
    {
        if (outcome == TaxiAnswerOutcome.Issued)
        {
            turn.Memory.SetIntent(issued);
        }
        else if (outcome == TaxiAnswerOutcome.NotSaid)
        {
            _deferrals.NoteUnanswered(turn.Asker, name, turn.Traffic.NowSeconds, turn.CanTransmit);
        }
    }
}

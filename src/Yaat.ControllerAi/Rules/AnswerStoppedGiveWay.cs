using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Rules;

/// <summary>What was decided for a pilot who gives way to stopped traffic, for the host to say; nothing at all when every member is unset.</summary>
internal sealed record StoppedGiveWayReply
{
    /// <summary>The instruction to send, numbered by the desk; null when nothing is said on this tick.</summary>
    public IssuedInstruction? Issued { get; init; }

    /// <summary>Why he waits; null when he is told to go on, or nothing was judged.</summary>
    public TaxiChoice.Standby? Standby { get; init; }

    /// <summary>What is wrong with the wait; null when it ends by itself.</summary>
    public Finding.EndlessTaxiWait? Finding { get; init; }
}

/// <summary>
/// Ground's answer to a pilot who holds under a GIVEWAY and says that the traffic appears stopped: he goes on once the traffic stands clear
/// of all that is left of his route and nothing else is in his way, else he is told to stand by, once per asking, and the wait is judged
/// again every <see cref="TaxiChoice.HeldRecheckSeconds"/>. One object per position, since it keeps those waits.
/// </summary>
internal sealed class AnswerStoppedGiveWay
{
    /// <summary>The rule's name.</summary>
    public const string RuleName = "answer-stopped-give-way";

    private readonly Dictionary<string, Judgement> _waiting = new(StringComparer.Ordinal);

    /// <summary>Forgets the think time and the waits of every aircraft the rule does not answer.</summary>
    /// <param name="responsibleFor">The ids of the aircraft the position is responsible for.</param>
    /// <param name="answered">The ids of those among them whose request the rule answers.</param>
    /// <param name="desk">The position's desk.</param>
    /// <param name="waits">The position's waits.</param>
    public void BeginPass(IEnumerable<string> responsibleFor, IReadOnlySet<string> answered, Desk desk, WaitGraph waits)
    {
        foreach (string id in responsibleFor.Where(id => !answered.Contains(id)))
        {
            desk.Forget(RuleName, id);
        }

        foreach (string id in _waiting.Keys.Where(id => !answered.Contains(id)).ToList())
        {
            _waiting.Remove(id);
        }

        waits.KeepOwned(RuleName, answered);
    }

    /// <summary>Forgets every wait.</summary>
    public void Reset() => _waiting.Clear();

    /// <summary>
    /// Serves one request: nothing while the asker may be told nothing, his call has not been thought over, or the traffic he names has left
    /// the picture.
    /// </summary>
    /// <param name="turn">The request.</param>
    /// <returns>What to say.</returns>
    public StoppedGiveWayReply Serve(TaxiTurn turn)
    {
        if (
            (turn.Asker.Ask is not { Kind: AskKind.PastStoppedTraffic } ask)
            || !IsReady(turn, ask)
            || (GivenWayTo(turn.Asker, turn.Traffic) is not { } stopped)
        )
        {
            return new StoppedGiveWayReply();
        }

        // The think time runs from when the call was heard and is over, whatever another rule notices of the aircraft meanwhile.
        turn.Desk.NoticeThoughtOver(RuleName, turn.Asker.Id);
        return (StandbyFor(turn, ask, stopped) is { } standby) ? StandBy(turn, ask, stopped, standby) : GoOn(turn, ask, stopped);
    }

    private static bool IsReady(TaxiTurn turn, PilotAsk ask) =>
        turn.CanTransmit
        && turn.Memory.CanAct(turn.Traffic.NowSeconds)
        && (turn.Traffic.NowSeconds >= ask.HeardAtSeconds + Pacing.ThinkSeconds(turn.Asker.Id, RuleName));

    private static AircraftPicture? GivenWayTo(AircraftPicture asker, TrafficPicture traffic) =>
        (asker.HeldUpBy.FirstOrDefault(held => held.Cause == HoldCause.ToldToGiveWay) is { By: var id })
            ? traffic.Aircraft.FirstOrDefault(other => string.Equals(other.Id, id, StringComparison.Ordinal))
            : null;

    /// <summary>The standby last judged for this very request while it is not due to be judged again, else a new judgement.</summary>
    private TaxiChoice.Standby? StandbyFor(TaxiTurn turn, PilotAsk ask, AircraftPicture stopped)
    {
        string asker = turn.Asker.Id;
        double nowSeconds = turn.Traffic.NowSeconds;
        if (_waiting.TryGetValue(asker, out Judgement? last) && StillHolds(last, ask, turn.Traffic))
        {
            return last.Standby;
        }

        _waiting.Remove(asker);
        if (Judge(turn, stopped) is not { } standby)
        {
            return null;
        }

        _waiting[asker] = new Judgement(ask.FirstAskedAtSeconds, nowSeconds, standby);
        return standby;
    }

    /// <summary>
    /// Whether a judgement still serves: made for this asking, not yet due again, and every aircraft it names still in the picture.
    /// </summary>
    private static bool StillHolds(Judgement last, PilotAsk ask, TrafficPicture traffic) =>
        (last.FirstAskedAtSeconds == ask.FirstAskedAtSeconds)
        && (traffic.NowSeconds < last.AtSeconds + TaxiChoice.HeldRecheckSeconds)
        && last.Standby.Blockers.All(blocker => traffic.Aircraft.Any(other => string.Equals(other.Id, blocker, StringComparison.Ordinal)));

    private static StoppedGiveWayReply GoOn(TaxiTurn turn, PilotAsk ask, AircraftPicture stopped)
    {
        var why = new Reason(RuleName, $"gives way to {stopped.Id}, stopped: it stands clear of the route");
        if (turn.Desk.TryAnswer(turn.Asker.Id, new Instruction.Resume(), why, ask.HeardAtSeconds) is not { } issued)
        {
            return new StoppedGiveWayReply();
        }

        turn.Waits.Clear(RuleName, turn.Asker.Id);
        turn.Memory.EndlessWaitAskedAtSeconds = null;
        return new StoppedGiveWayReply { Issued = issued };
    }

    private static StoppedGiveWayReply StandBy(TaxiTurn turn, PilotAsk ask, AircraftPicture stopped, TaxiChoice.Standby standby)
    {
        string asker = turn.Asker.Id;
        turn.Waits.Set(RuleName, asker, WaitsOn(stopped, standby.Blockers));
        Finding.EndlessTaxiWait? finding = null;
        if (standby.NeverEnds is { } detail)
        {
            turn.Memory.EndlessWaitAskedAtSeconds = ask.FirstAskedAtSeconds;
            finding = new Finding.EndlessTaxiWait(turn.Desk.PositionId, asker, ask.FirstAskedAtSeconds, detail);
        }

        var why = new Reason(RuleName, $"gives way to {stopped.Id}, stopped; standby: {standby.Logged}");
        return new StoppedGiveWayReply
        {
            Issued = ask.Answered
                ? null
                : turn.Desk.TryAnswer(asker, new Instruction.Standby(standby.Cause, standby.Blockers), why, ask.HeardAtSeconds),
            Standby = standby,
            Finding = finding,
        };
    }

    private static HashSet<string> WaitsOn(AircraftPicture stopped, IEnumerable<string> blockers) =>
        new(blockers.Append(stopped.Id), StringComparer.Ordinal);

    /// <summary>
    /// Why the asker may not go on; null when he may. That the traffic waits on him, through any chain, is no reason to hold him where the
    /// way is clear; where it is not, nothing ends the wait.
    /// </summary>
    private static TaxiChoice.Standby? Judge(TaxiTurn turn, AircraftPicture stopped)
    {
        List<(string Id, string How)> inTheWay = [.. InTheWay(turn, stopped).DistinctBy(each => each.Id)];
        if (inTheWay.Count == 0)
        {
            return null;
        }

        List<string> blockers = [.. inTheWay.Select(each => each.Id)];
        string logged = string.Join(", ", inTheWay.Select(each => $"{each.Id} {each.How}"));
        bool isCircle = turn.Waits.Reach(WaitsOn(stopped, blockers), id => YieldsOf(turn, id)).Contains(turn.Asker.Id);
        return new TaxiChoice.Standby
        {
            Cause = (blockers.Count == 1) ? StandbyCause.TrafficOnRoute : StandbyCause.SeveralOnRoute,
            Blockers = blockers,
            BlockerHasRoute = (blockers.Count == 1) && turn.Traffic.Aircraft.Any(other => (other.Id == blockers[0]) && other.Rolling),
            Logged = logged,
            NeverEnds = isCircle ? $"Give-way to stopped {stopped.Id} held in a circle of waits: {logged}" : null,
        };
    }

    private static IEnumerable<string> YieldsOf(TaxiTurn turn, string aircraftId) =>
        TaxiChoice.YieldsOf(turn.Traffic, turn.IssuedTo, aircraftId, alsoWhileRolling: false);

    /// <summary>Every aircraft that keeps the asker from going on, and how; one may come twice.</summary>
    private static IEnumerable<(string Id, string How)> InTheWay(TaxiTurn turn, AircraftPicture stopped)
    {
        AircraftPicture asker = turn.Asker;
        if ((asker.Route is not { } route) || (route.LegsDriven >= route.Legs.Count))
        {
            return [(stopped.Id, "stopped, and the asker has no route to judge it by")];
        }

        IReadOnlyList<RouteTraffic> traffic = RouteConflicts.TrafficFor(turn.Traffic, asker, turn.IssuedTo);
        return
        [
            .. OfTheStopped(asker, route, stopped),
            .. RouteConflicts
                .Find(asker, route, traffic, turn.Traffic.ReactionSeconds)
                .Select(conflict => (conflict.AircraftId, $"{TaxiChoice.WordOf(conflict.Kind)} on the route")),
            .. OfTheLine(turn, route, stopped, traffic),
        ];
    }

    private static IEnumerable<(string Id, string How)> OfTheStopped(AircraftPicture asker, FieldRoute route, AircraftPicture stopped)
    {
        if (ConditionalTaxi.IsByARunway(asker) || ConditionalTaxi.IsByARunway(stopped))
        {
            yield return (stopped.Id, "stopped, and one of the two is by a runway");
        }

        if (stopped.Position is null)
        {
            yield return (stopped.Id, "stopped at no known position");
        }
        else if (!IsClear(asker, route, stopped))
        {
            yield return (stopped.Id, "stopped on the route");
        }
    }

    /// <summary>
    /// The line going on would lock in: each aircraft behind the stopped one that stands on the route, whichever way it faces, and the stopped
    /// one itself when a wider one is held up ahead of it on the way over the route.
    /// </summary>
    private static IEnumerable<(string Id, string How)> OfTheLine(
        TaxiTurn turn,
        FieldRoute route,
        AircraftPicture stopped,
        IReadOnlyList<RouteTraffic> traffic
    )
    {
        foreach (AircraftPicture waiting in LineBehind(turn, stopped).Where(other => other.Position is not null))
        {
            if (!IsClear(turn.Asker, route, waiting))
            {
                yield return (waiting.Id, $"on the route, in line behind {stopped.Id}");
            }
        }

        if (RouteConflicts.MeetsAWiderOneHeldUpWith(turn.Asker, route, stopped.Id, traffic))
        {
            yield return (stopped.Id, "stopped with a wider one held up ahead of it");
        }
    }

    private static bool IsClear(AircraftPicture asker, FieldRoute route, AircraftPicture other) =>
        string.Equals(other.FieldId, asker.FieldId, StringComparison.Ordinal) && RouteConflicts.StandsClearOf(asker, route, other);

    /// <summary>The aircraft that stand and wait on the stopped one, through any chain that does not go by the asker.</summary>
    private static IEnumerable<AircraftPicture> LineBehind(TaxiTurn turn, AircraftPicture stopped)
    {
        var line = new HashSet<string>(StringComparer.Ordinal) { stopped.Id };
        List<AircraftPicture> others = [.. turn.Traffic.Aircraft.Where(other => !other.Rolling && (other.Id != turn.Asker.Id))];
        int before;
        do
        {
            before = line.Count;
            line.UnionWith(others.Where(other => YieldsOf(turn, other.Id).Any(line.Contains)).Select(other => other.Id));
        } while (line.Count > before);

        return others.Where(other => line.Contains(other.Id) && (other.Id != stopped.Id));
    }

    /// <summary>A standby and when it was judged, for the asking first made at that time.</summary>
    private sealed record Judgement(double FirstAskedAtSeconds, double AtSeconds, TaxiChoice.Standby Standby);
}

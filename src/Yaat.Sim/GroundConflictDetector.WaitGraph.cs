using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// The pass's wait-for graph: every stop <see cref="ApplyMinLimit"/> sets (a limit at or under 0) is an edge from the stopped
/// aircraft to the one it stops for (<see cref="LimitCause.Other"/>). After the pairs, this pass's edges and the last pass's
/// (a held aircraft's stop can flicker pass to pass), among aircraft at rest (<see cref="WaitGraphAtRestKts"/>) and not told to
/// break, are searched for cycles, each a standoff none of its members can leave. A carried edge counts only while its waiter has
/// no positive limit this pass. The RPO gets one amber line per cycle, carried by its lowest callsign (ordinal), once the cycle has
/// stood two passes in a row (<see cref="AircraftGroundOps.WaitCycleSeenLastPass"/>), and once while it stands
/// (<see cref="AircraftGroundOps.AnnouncedWaitCycle"/>). Report only: no limit, hold or release changes here. A cycle already
/// explained by the held-short line (<see cref="WarnHeldForLateParked"/>) gets no line of its own. A standoff through a
/// controller HOLD or GIVEWAY sets no stop, so it has no edge and is not reported.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// The stops the <see cref="ApplySpeedLimits"/> pass in flight set (<see cref="WaitEdge"/>: waiter, blocker and kind), in the
    /// order set. Thread-static and pooled: cleared when the pass opens and closes, so a pass with no stop allocates nothing.
    /// </summary>
    [ThreadStatic]
    private static List<WaitEdge>? _waitEdges;

    /// <summary>The callsign edges of <see cref="_waitEdges"/> between aircraft at rest, pooled like it.</summary>
    [ThreadStatic]
    private static List<(string Waiter, string Blocker)>? _restWaitEdges;

    /// <summary>Whether an <see cref="ApplySpeedLimits"/> pass is in flight on this thread, so its stops are edges.</summary>
    [ThreadStatic]
    private static bool _waitGraphOpen;

    /// <summary>
    /// The head-on and convergence merge holds the pass in flight placed (<see cref="NoteMutualStopHold"/>), in the order placed:
    /// the aircraft held and its note, carried to <see cref="AircraftGroundOps.MutualStopHeldForLastPass"/> when the pass closes.
    /// Pooled like <see cref="_waitEdges"/>.
    /// </summary>
    [ThreadStatic]
    private static List<(AircraftState Held, AircraftGroundOps.MutualStopNote Note)>? _mutualStopNotes;

    /// <summary>
    /// The pairs of which the pass in flight stopped both by a mutual stop (<see cref="NoteBothStopped"/>), the order's holder first.
    /// Pooled like <see cref="_waitEdges"/>.
    /// </summary>
    [ThreadStatic]
    private static List<(AircraftState Holder, AircraftState Goer)>? _bothStopped;

    /// <summary>
    /// The ground speed at or under which an aircraft counts as at rest in the wait-for graph, knots: a held aircraft's
    /// pass-to-pass creep stays under it.
    /// </summary>
    internal const double WaitGraphAtRestKts = 0.5;

    /// <summary>How many passes in a row an announced cycle must be missing from the graph before its members forget it.</summary>
    internal const int WaitCycleClearPasses = 2;

    /// <summary>No cycle: what a pass with no stopped cycle finds.</summary>
    private static readonly IReadOnlyList<WaitCycle> NoWaitCycles = [];

    /// <summary>One stopped cycle: its members' callsigns in ordinal order and its signature, the same joined by commas.</summary>
    private readonly record struct WaitCycle(string Signature, IReadOnlyList<string> Members);

    /// <summary>The number of edges the pass has noted so far (0 outside a pass).</summary>
    private static int WaitEdgeCount => _waitEdges?.Count ?? 0;

    /// <summary>Opens the pass's wait-for graph, empty.</summary>
    private static void OpenWaitGraphPass()
    {
        _waitEdges?.Clear();
        _mutualStopNotes?.Clear();
        _bothStopped?.Clear();
        _waitGraphOpen = true;
    }

    /// <summary>
    /// Notes the edge <paramref name="waiter"/> to <paramref name="blocker"/>, of <paramref name="kind"/>, when
    /// <paramref name="limitKts"/> stops the waiter (at or under 0), inside a pass. The kind is carried only: the cycle search
    /// reads every edge alike.
    /// </summary>
    private static void NoteWaitEdge(AircraftState waiter, double limitKts, AircraftState blocker, EdgeKind kind)
    {
        if (!_waitGraphOpen || (limitKts > 0.0))
        {
            return;
        }

        (_waitEdges ??= []).Add(new WaitEdge(waiter, blocker, kind));
    }

    /// <summary>
    /// Drops the edges from <paramref name="waiter"/> noted since the pass had <paramref name="mark"/> edges: the stops a pair
    /// wrote and then threw away (<see cref="OneSidedPair.Finish"/>), which would otherwise be phantom edges.
    /// </summary>
    private static void DropWaitEdgesSince(AircraftState waiter, int mark)
    {
        if (_waitEdges is not { } edges)
        {
            return;
        }

        for (int i = edges.Count - 1; i >= mark; i--)
        {
            if (ReferenceEquals(edges[i].Waiter, waiter))
            {
                edges.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Closes the pass's wait-for graph: judges the pass's edges (<see cref="JudgeWaitGraph"/>) and empties it, and carries the
    /// pass's mutual-stop holds to the next pass (<see cref="CarryMutualStopNotes"/>).
    /// </summary>
    private static void CloseWaitGraphPass(List<AircraftState> aircraft)
    {
        _waitGraphOpen = false;
        JudgeWaitGraph(aircraft, _waitEdges);
        _waitEdges?.Clear();
        _bothStopped?.Clear();
        CarryMutualStopNotes(aircraft);
    }

    /// <summary>
    /// Notes that the pass in flight held <paramref name="held"/> for <paramref name="other"/> by a mutual stop logged with
    /// <paramref name="reason"/>: only a head-on hold or a convergence merge hold, and never one on a push or a shadow. Nothing
    /// outside a pass.
    /// </summary>
    private static void NoteMutualStopHold(AircraftState held, AircraftState other, string reason)
    {
        bool carriedReason = reason is HeadOnHoldReason or MergeHoldReason;
        if (!_waitGraphOpen || !carriedReason || held.IsShadow || (held.Phases?.CurrentPhase is PushbackPhase))
        {
            return;
        }

        (_mutualStopNotes ??= []).Add((held, new AircraftGroundOps.MutualStopNote(other.Callsign, reason)));
    }

    /// <summary>Notes that a mutual stop of the pass in flight stopped both of its pair. Nothing outside a pass.</summary>
    private static void NoteBothStopped(AircraftState holder, AircraftState goer)
    {
        if (_waitGraphOpen)
        {
            (_bothStopped ??= []).Add((holder, goer));
        }
    }

    /// <summary>Whether a mutual stop of the pass in flight stopped both <paramref name="a"/> and <paramref name="b"/> for each other.</summary>
    private static bool WereBothStopped(AircraftState a, AircraftState b) =>
        _bothStopped?.Exists(pair =>
            (ReferenceEquals(pair.Holder, a) && ReferenceEquals(pair.Goer, b)) || (ReferenceEquals(pair.Holder, b) && ReferenceEquals(pair.Goer, a))
        ) == true;

    /// <summary>
    /// Takes the pass's mutual-stop notes for <paramref name="lead"/> off <paramref name="follower"/>, which is exempt toward it, and
    /// gives them to the lead, held for the follower, when it is the lead that <paramref name="leadStops"/>.
    /// </summary>
    private static void PassMutualStopNoteOn(AircraftState follower, AircraftState lead, bool leadStops)
    {
        if (_mutualStopNotes is not { } notes)
        {
            return;
        }

        for (int i = notes.Count - 1; i >= 0; i--)
        {
            (AircraftState held, AircraftGroundOps.MutualStopNote note) = notes[i];
            if (!ReferenceEquals(held, follower) || !string.Equals(note.Other, lead.Callsign, StringComparison.Ordinal))
            {
                continue;
            }

            notes.RemoveAt(i);
            if (leadStops)
            {
                NoteMutualStopHold(lead, follower, note.Reason);
            }
        }
    }

    /// <summary>
    /// Replaces every aircraft's <see cref="AircraftGroundOps.MutualStopHeldForLastPass"/> with the first hold the pass noted for it,
    /// or null, and empties the notes.
    /// </summary>
    private static void CarryMutualStopNotes(List<AircraftState> aircraft)
    {
        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.MutualStopHeldForLastPass = null;
        }

        if (_mutualStopNotes is not { } notes)
        {
            return;
        }

        foreach ((AircraftState held, AircraftGroundOps.MutualStopNote note) in notes)
        {
            held.Ground.MutualStopHeldForLastPass ??= note;
        }

        notes.Clear();
    }

    /// <summary>
    /// Whether the last pass held <paramref name="held"/> for <paramref name="other"/> by a mutual stop logged with
    /// <paramref name="reason"/> (<see cref="AircraftGroundOps.MutualStopHeldForLastPass"/>).
    /// </summary>
    private static bool WasMutualStopHeldFor(AircraftState held, AircraftState other, string reason) =>
        (held.Ground.MutualStopHeldForLastPass is { } note)
        && string.Equals(note.Reason, reason, StringComparison.Ordinal)
        && string.Equals(note.Other, other.Callsign, StringComparison.Ordinal);

    /// <summary>
    /// Judges one pass's stop <paramref name="edges"/> (null: none) over <paramref name="aircraft"/>: says each stopped cycle that
    /// stood the last pass too and is not yet announced with its members, carries the edges on to the next pass
    /// (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>), and forgets the cycle of every aircraft that has been in no stopped
    /// cycle of that signature for <see cref="WaitCycleClearPasses"/> passes. Allocates nothing when no cycle is found.
    /// </summary>
    internal static void JudgeWaitGraph(List<AircraftState> aircraft, List<WaitEdge>? edges)
    {
        IReadOnlyList<WaitCycle> cycles = StoppedWaitCycles(aircraft, edges);
        CarryWaitEdges(aircraft, edges);
        _restWaitEdges?.Clear();
        for (int i = 0; i < cycles.Count; i++)
        {
            AnnounceWaitCycle(cycles[i], aircraft);
        }

        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.WaitCycleSeenLastPass = WaitCycleSignatureOf(ac.Callsign, cycles);
            ForgetWaitCycleUnlessStanding(ac, cycles);
        }
    }

    /// <summary>The signature of the cycle among <paramref name="cycles"/> that has <paramref name="callsign"/>, or null.</summary>
    private static string? WaitCycleSignatureOf(string callsign, IReadOnlyList<WaitCycle> cycles)
    {
        for (int i = 0; i < cycles.Count; i++)
        {
            if (cycles[i].Members.Contains(callsign, StringComparer.Ordinal))
            {
                return cycles[i].Signature;
            }
        }

        return null;
    }

    /// <summary>
    /// Counts a pass <paramref name="ac"/>'s announced cycle does not stand in, and forgets the cycle once it has missed
    /// <see cref="WaitCycleClearPasses"/> passes in a row; a pass it stands in starts the count again.
    /// </summary>
    private static void ForgetWaitCycleUnlessStanding(AircraftState ac, IReadOnlyList<WaitCycle> cycles)
    {
        if (ac.Ground.AnnouncedWaitCycle is not { } signature)
        {
            return;
        }

        if (IsInWaitCycle(ac.Callsign, signature, cycles))
        {
            ac.Ground.WaitCycleMissedPasses = 0;
            return;
        }

        ac.Ground.WaitCycleMissedPasses++;
        if (ac.Ground.WaitCycleMissedPasses >= WaitCycleClearPasses)
        {
            ac.Ground.AnnouncedWaitCycle = null;
            ac.Ground.WaitCycleMissedPasses = 0;
        }
    }

    /// <summary>Replaces every aircraft's carried edges with the blockers this pass stopped it for.</summary>
    private static void CarryWaitEdges(List<AircraftState> aircraft, List<WaitEdge>? edges)
    {
        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.WaitBlockersLastPass?.Clear();
        }

        if (edges is null)
        {
            return;
        }

        foreach ((AircraftState waiter, AircraftState blocker, _) in edges)
        {
            (waiter.Ground.WaitBlockersLastPass ??= []).Add(blocker.Callsign);
        }
    }

    /// <summary>
    /// The cycles among the union of this pass's edges and the last pass's (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>),
    /// kept between aircraft at rest and not told to break (<see cref="IsAtRestInWaitGraph"/>): none, allocating nothing, when no
    /// edge is left once every edge into a sink or out of a source is pruned (<see cref="PruneToCycleEdges"/>).
    /// </summary>
    private static IReadOnlyList<WaitCycle> StoppedWaitCycles(List<AircraftState> aircraft, List<WaitEdge>? edges)
    {
        List<(string Waiter, string Blocker)> rest = _restWaitEdges ??= [];
        rest.Clear();
        if (edges is not null)
        {
            foreach ((AircraftState waiter, AircraftState blocker, _) in edges)
            {
                AddRestWaitEdge(rest, waiter, blocker);
            }
        }

        AddCarriedWaitEdges(rest, aircraft);
        PruneToCycleEdges(rest);
        if (rest.Count == 0)
        {
            return NoWaitCycles;
        }

        return [.. FindWaitCycles(rest).Select(members => new WaitCycle(string.Join(",", members), members))];
    }

    /// <summary>
    /// Adds the last pass's edges of every aircraft with no positive limit this pass (a waiter released this pass waits for nobody)
    /// whose blocker is still in <paramref name="aircraft"/>.
    /// </summary>
    private static void AddCarriedWaitEdges(List<(string Waiter, string Blocker)> rest, List<AircraftState> aircraft)
    {
        foreach (AircraftState waiter in aircraft)
        {
            if ((waiter.Ground.WaitBlockersLastPass is not { Count: > 0 } carried) || (waiter.Ground.SpeedLimit is > 0.0))
            {
                continue;
            }

            foreach (string callsign in carried)
            {
                if (FindByCallsign(aircraft, callsign) is { } blocker)
                {
                    AddRestWaitEdge(rest, waiter, blocker);
                }
            }
        }
    }

    private static void AddRestWaitEdge(List<(string Waiter, string Blocker)> rest, AircraftState waiter, AircraftState blocker)
    {
        if (IsAtRestInWaitGraph(waiter) && IsAtRestInWaitGraph(blocker) && !ReferenceEquals(waiter, blocker))
        {
            rest.Add((waiter.Callsign, blocker.Callsign));
        }
    }

    /// <summary>The aircraft of <paramref name="aircraft"/> with <paramref name="callsign"/> (ordinal), or null.</summary>
    private static AircraftState? FindByCallsign(List<AircraftState> aircraft, string callsign)
    {
        foreach (AircraftState ac in aircraft)
        {
            if (string.Equals(ac.Callsign, callsign, StringComparison.Ordinal))
            {
                return ac;
            }
        }

        return null;
    }

    /// <summary>At rest (<see cref="WaitGraphAtRestKts"/>) and not told to break, so its stops can stand.</summary>
    private static bool IsAtRestInWaitGraph(AircraftState ac) =>
        (ac.GroundSpeed <= WaitGraphAtRestKts) && (ac.Ground.ConflictBreakRemainingSeconds <= 0.0);

    /// <summary>
    /// Removes, until none is left to remove, every edge whose blocker waits for nobody or whose waiter nobody waits for: such an
    /// edge is in no cycle. What is left is empty exactly when there is no cycle.
    /// </summary>
    private static void PruneToCycleEdges(List<(string Waiter, string Blocker)> edges)
    {
        bool removed = true;
        while (removed)
        {
            removed = false;
            for (int i = edges.Count - 1; i >= 0; i--)
            {
                if (!WaitsForSomeone(edges, edges[i].Blocker) || !IsWaitedFor(edges, edges[i].Waiter))
                {
                    edges.RemoveAt(i);
                    removed = true;
                }
            }
        }
    }

    private static bool WaitsForSomeone(List<(string Waiter, string Blocker)> edges, string callsign)
    {
        foreach ((string waiter, _) in edges)
        {
            if (string.Equals(waiter, callsign, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWaitedFor(List<(string Waiter, string Blocker)> edges, string callsign)
    {
        foreach ((_, string blocker) in edges)
        {
            if (string.Equals(blocker, callsign, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInWaitCycle(string callsign, string signature, IReadOnlyList<WaitCycle> cycles)
    {
        for (int i = 0; i < cycles.Count; i++)
        {
            if (
                string.Equals(cycles[i].Signature, signature, StringComparison.Ordinal)
                && cycles[i].Members.Contains(callsign, StringComparer.Ordinal)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Says <paramref name="cycle"/>'s line on its lowest callsign and stamps every member with its signature, once every member
    /// was in it the last pass too (<see cref="AircraftGroundOps.WaitCycleSeenLastPass"/>); not when every member already carries
    /// it or the held-short line already explains it (<see cref="IsHeldShortStandoff"/>).
    /// </summary>
    private static void AnnounceWaitCycle(WaitCycle cycle, List<AircraftState> aircraft)
    {
        List<AircraftState> members = [.. cycle.Members.Select(callsign => FindByCallsign(aircraft, callsign)).OfType<AircraftState>()];
        if (
            !members.TrueForAll(m => string.Equals(m.Ground.WaitCycleSeenLastPass, cycle.Signature, StringComparison.Ordinal))
            || members.TrueForAll(m => string.Equals(m.Ground.AnnouncedWaitCycle, cycle.Signature, StringComparison.Ordinal))
            || IsHeldShortStandoff(members)
        )
        {
            return;
        }

        foreach (AircraftState member in members)
        {
            member.Ground.AnnouncedWaitCycle = cycle.Signature;
            member.Ground.WaitCycleMissedPasses = 0;
        }

        string line = WaitCycleLine(members);
        members[0].PendingWarnings.Add(line);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.WaitGraphWarnedForCycle(members[0].Callsign, line, cycle.Signature);
        }
    }

    /// <summary>
    /// Whether a member under tow already carries another member in its once-only warnings
    /// (<see cref="AircraftGroundOps.TowHeldWarnings"/>) and that one is a push still waiting on its stand: the held-short line
    /// (<see cref="WarnHeldForLateParked"/>) has told the RPO of this standoff with its own advice.
    /// </summary>
    private static bool IsHeldShortStandoff(List<AircraftState> members) =>
        members.Exists(mover =>
            (mover.Phases?.CurrentPhase is PushbackPhase)
            && members.Exists(waiting =>
                !ReferenceEquals(waiting, mover) && StandPresence.PushWaitsOnStand(waiting) && mover.Ground.TowHeldWarnings.Contains(waiting.Callsign)
            )
        );

    /// <summary>
    /// The RPO's line for a stopped cycle, members in ordinal callsign order, the parentheses saying what each is doing: "UAL301
    /// and UAL302 are blocking each other (UAL301 pushing, UAL302 taxiing): give UAL301 a TAXI". A member doing none of those
    /// (<see cref="WaitActivity"/>) is left out of the parentheses, which are left out when none is.
    /// </summary>
    private static string WaitCycleLine(List<AircraftState> members)
    {
        string names =
            members.Count == 2
                ? $"{members[0].Callsign} and {members[1].Callsign}"
                : $"{string.Join(", ", members.Take(members.Count - 1).Select(m => m.Callsign))} and {members[^1].Callsign}";
        string doing = string.Join(", ", members.Where(m => WaitActivity(m) is not null).Select(m => $"{m.Callsign} {WaitActivity(m)}"));
        string inParentheses = doing.Length > 0 ? $" ({doing})" : "";
        return $"{names} are blocking each other{inParentheses}: {WaitCycleAdvice(members)}";
    }

    /// <summary>What <see cref="WaitActivity"/> calls a taxier.</summary>
    private const string TaxiingActivity = "taxiing";

    /// <summary>What an aircraft in a cycle is doing: pushing, pulling, or taxiing (FOLLOWG included); null for any other phase.</summary>
    private static string? WaitActivity(AircraftState ac) =>
        ac.Phases?.CurrentPhase switch
        {
            PushbackPhase { Kind: PushbackLegKind.Pull } => "pulling",
            PushbackPhase => "pushing",
            TaxiingPhase or FollowingPhase => TaxiingActivity,
            _ => null,
        };

    /// <summary>
    /// What the RPO is told to do: for two aircraft, one a push and the other not under tow, a new PUSH for a push still waiting
    /// on its stand (<see cref="StandPresence.PushWaitsOnStand"/>), else a TAXI for the push; for two taxiers
    /// (<see cref="AreTwoTaxiers"/>), a PUSHP or another TAXI for one of them, and not BREAK, which would drive a pair stopped too
    /// close to pass through each other; "move one of them" for a pull, two tows, a member doing none of these or three or more
    /// aircraft.
    /// </summary>
    private static string WaitCycleAdvice(List<AircraftState> members)
    {
        if (AreTwoTaxiers(members))
        {
            return "push one back (PUSHP) or taxi it another way (TAXI)";
        }

        AircraftState? pusher = members.Find(m => m.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Push });
        if ((members.Count != 2) || (pusher is null) || members.Exists(m => !ReferenceEquals(m, pusher) && (m.Phases?.CurrentPhase is PushbackPhase)))
        {
            return "move one of them";
        }

        return StandPresence.PushWaitsOnStand(pusher) ? $"give {pusher.Callsign} a new PUSH" : $"give {pusher.Callsign} a TAXI";
    }

    private static bool AreTwoTaxiers(List<AircraftState> members) =>
        (members.Count == 2) && members.TrueForAll(m => string.Equals(WaitActivity(m), TaxiingActivity, StringComparison.Ordinal));

    /// <summary>
    /// The cycles of a wait-for graph given as (waiter, blocker) callsign edges: each strongly connected set of two or more
    /// aircraft, its callsigns in ordinal order, the cycles ordered by their first callsign. Deterministic: the walk visits
    /// callsigns in ordinal order whatever the order of <paramref name="edges"/>.
    /// </summary>
    internal static List<IReadOnlyList<string>> FindWaitCycles(IReadOnlyList<(string Waiter, string Blocker)> edges)
    {
        var next = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach ((string waiter, string blocker) in edges)
        {
            if (!next.TryGetValue(waiter, out SortedSet<string>? blockers))
            {
                blockers = new SortedSet<string>(StringComparer.Ordinal);
                next.Add(waiter, blockers);
            }

            blockers.Add(blocker);
        }

        var walk = new WaitCycleWalk(next);
        foreach (string callsign in next.Keys)
        {
            walk.VisitIfNew(callsign);
        }

        return [.. walk.Cycles.OrderBy(cycle => cycle[0], StringComparer.Ordinal)];
    }

    /// <summary>Tarjan's strongly connected components over a callsign graph, keeping the components of two or more.</summary>
    private sealed class WaitCycleWalk(SortedDictionary<string, SortedSet<string>> next)
    {
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _low = new(StringComparer.Ordinal);
        private readonly Stack<string> _stack = new();
        private readonly HashSet<string> _onStack = new(StringComparer.Ordinal);

        internal List<IReadOnlyList<string>> Cycles { get; } = [];

        internal void VisitIfNew(string callsign)
        {
            if (!_index.ContainsKey(callsign))
            {
                Visit(callsign);
            }
        }

        private void Visit(string callsign)
        {
            _index[callsign] = _low[callsign] = _index.Count;
            _stack.Push(callsign);
            _onStack.Add(callsign);
            foreach (string blocker in next.GetValueOrDefault(callsign) ?? [])
            {
                if (!_index.TryGetValue(blocker, out int blockerIndex))
                {
                    Visit(blocker);
                    _low[callsign] = Math.Min(_low[callsign], _low[blocker]);
                }
                else if (_onStack.Contains(blocker))
                {
                    _low[callsign] = Math.Min(_low[callsign], blockerIndex);
                }
            }

            if (_low[callsign] == _index[callsign])
            {
                PopComponent(callsign);
            }
        }

        private void PopComponent(string root)
        {
            List<string> component = [];
            string popped;
            do
            {
                popped = _stack.Pop();
                _onStack.Remove(popped);
                component.Add(popped);
            } while (!string.Equals(popped, root, StringComparison.Ordinal));

            if (component.Count > 1)
            {
                component.Sort(StringComparer.Ordinal);
                Cycles.Add(component);
            }
        }
    }
}

internal static partial class GroundConflictDetectorWaitGraphLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[WaitGraph] {Callsign}: warned \"{Warning}\" for cycle {Cycle}")]
    internal static partial void WaitGraphWarnedForCycle(this ILogger logger, string callsign, string warning, string cycle);
}

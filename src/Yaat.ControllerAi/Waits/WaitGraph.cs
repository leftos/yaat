namespace Yaat.ControllerAi.Waits;

/// <summary>
/// Who waits on whom, by aircraft id: the edges each rule records for a waiter, kept until that rule clears them. What an aircraft
/// yields to by itself is not recorded here; <see cref="Reach"/> asks the host for it.
/// </summary>
public sealed class WaitGraph
{
    private readonly Dictionary<string, WaitEdges> _edges = new(StringComparer.Ordinal);

    /// <summary>
    /// Records what <paramref name="waiter"/> waits on now, written by the rule named <paramref name="owner"/>: the edges replace
    /// the waiter's earlier ones (an aircraft has one request, so one rule waits for it); an empty set clears the owner's edges.
    /// The graph keeps a copy of <paramref name="waitsOn"/>, so a later change to the caller's set never changes the edges.
    /// </summary>
    public void Set(string owner, string waiter, IReadOnlySet<string> waitsOn)
    {
        if (waitsOn.Count == 0)
        {
            Clear(owner, waiter);
            return;
        }

        _edges[waiter] = new WaitEdges(owner, new HashSet<string>(waitsOn, StringComparer.Ordinal));
    }

    /// <summary>
    /// Records that <paramref name="waiter"/> waits on <paramref name="holder"/> alone, written by the rule named
    /// <paramref name="owner"/>.
    /// </summary>
    public void Set(string owner, string waiter, string holder) => Set(owner, waiter, new HashSet<string>(StringComparer.Ordinal) { holder });

    /// <summary>
    /// Clears <paramref name="waiter"/>'s edges when the rule named <paramref name="owner"/> wrote them: its request is answered,
    /// withdrawn or no longer held. Edges another rule wrote stay.
    /// </summary>
    public void Clear(string owner, string waiter)
    {
        if (_edges.TryGetValue(waiter, out WaitEdges? edges) && string.Equals(edges.Owner, owner, StringComparison.Ordinal))
        {
            _edges.Remove(waiter);
        }
    }

    /// <summary>
    /// Clears the edges the rule named <paramref name="owner"/> wrote for every waiter not in <paramref name="stillItsOwn"/>: its
    /// request no longer applies, or it left the position's jurisdiction.
    /// </summary>
    public void KeepOwned(string owner, IReadOnlySet<string> stillItsOwn)
    {
        List<string> dropped = [.. _edges.Where(kv => IsOwnedBy(kv.Value, owner) && !stillItsOwn.Contains(kv.Key)).Select(kv => kv.Key)];
        foreach (string waiter in dropped)
        {
            _edges.Remove(waiter);
        }
    }

    /// <summary>Drops the edges of every waiter not in <paramref name="present"/> (an aircraft that left the world).</summary>
    public void KeepOnly(IReadOnlySet<string> present)
    {
        foreach (string gone in _edges.Keys.Where(waiter => !present.Contains(waiter)).ToList())
        {
            _edges.Remove(gone);
        }
    }

    /// <summary>Forgets every edge.</summary>
    public void Reset() => _edges.Clear();

    /// <summary>The ids recorded for <paramref name="waiter"/>, in no order; none when it has no edges.</summary>
    public IEnumerable<string> WaitsOf(string waiter) => _edges.TryGetValue(waiter, out WaitEdges? edges) ? edges.WaitsOn : [];

    /// <summary>
    /// Every aircraft reached from <paramref name="direct"/> through any chain of waits, <paramref name="direct"/> included: the
    /// recorded edges, and what <paramref name="yieldsOf"/> says each reached aircraft yields to.
    /// Walked breadth first in ordinal id order with a visited set, so the set is the same on every run and a cycle ends the walk.
    /// </summary>
    public HashSet<string> Reach(IReadOnlySet<string> direct, Func<string, IEnumerable<string>> yieldsOf)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(direct.Order(StringComparer.Ordinal));
        while (pending.TryDequeue(out string? next))
        {
            if (!seen.Add(next))
            {
                continue;
            }

            foreach (string id in WaitsOf(next).Concat(yieldsOf(next)).Where(id => !seen.Contains(id)).Order(StringComparer.Ordinal))
            {
                pending.Enqueue(id);
            }
        }

        return seen;
    }

    private static bool IsOwnedBy(WaitEdges edges, string owner) => string.Equals(edges.Owner, owner, StringComparison.Ordinal);

    /// <summary>One waiter's edges: the rule that wrote them and the ids it waits on.</summary>
    private sealed record WaitEdges(string Owner, IReadOnlySet<string> WaitsOn);
}

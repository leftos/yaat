using System.Globalization;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier B: a ground gridlock. Each sim second builds the yield graph (each aircraft to its
/// <see cref="AircraftGroundOps.AutoYieldTarget"/> in the snapshot) and finds its cycles whose every member is held at
/// <see cref="AircraftGroundOps.SpeedLimit"/> 0. A cycle with the same member set for more than
/// <see cref="GridlockAfterSeconds"/> opens one condition keyed by the sorted member callsigns joined by '+'; the aircraft
/// whose yield path reaches the cycle are attached as occurrences. Closes when the set breaks. Livelock is not detected.
/// </summary>
public sealed class GridlockDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "gridlock";
    public const double GridlockAfterSeconds = 120.0;

    private readonly SortedDictionary<string, CycleTrack> _cycles = new(StringComparer.Ordinal);

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.Progress;

    public void Observe(SoakTickContext ctx)
    {
        double now = ctx.ElapsedSeconds;
        List<AircraftState> ordered = SoakSnapshot.Ordered(ctx.Snapshot);
        Dictionary<string, AircraftState> byCallsign = SoakSnapshot.IndexByCallsign(ctx.Snapshot);
        SortedDictionary<string, List<string>> stopped = StoppedCycles(ordered, byCallsign);
        CloseBroken(stopped, now);
        Dictionary<string, SortedSet<string>> chains = ChainMembers(ordered, byCallsign, stopped);
        foreach ((string key, List<string> members) in stopped)
        {
            if (!_cycles.TryGetValue(key, out CycleTrack? track))
            {
                track = new CycleTrack(members, now);
                _cycles[key] = track;
            }

            ObserveHeld(key, track, chains.GetValueOrDefault(key), now);
        }
    }

    public void Finish(SoakTickContext ctx)
    {
        foreach ((string key, CycleTrack track) in _cycles)
        {
            if (track.Opened)
            {
                aggregator.Close(DetectorId, key, ctx.ElapsedSeconds);
            }
        }

        _cycles.Clear();
    }

    private static string? Next(AircraftState aircraft, Dictionary<string, AircraftState> byCallsign) =>
        (aircraft.Ground.AutoYieldTarget is { } target) && byCallsign.TryGetValue(target, out AircraftState? next) && !ReferenceEquals(next, aircraft)
            ? next.Callsign
            : null;

    /// <summary>
    /// Every cycle of the yield graph whose members are all at SpeedLimit 0, keyed by sorted members; each starts at its least
    /// callsign.
    /// </summary>
    private static SortedDictionary<string, List<string>> StoppedCycles(List<AircraftState> ordered, Dictionary<string, AircraftState> byCallsign)
    {
        var cycles = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (List<string> cycle in Cycles(ordered, byCallsign))
        {
            if (cycle.TrueForAll(c => byCallsign[c].Ground.SpeedLimit == 0))
            {
                cycles[string.Join('+', cycle.Order(StringComparer.Ordinal))] = Rotated(cycle);
            }
        }

        return cycles;
    }

    private static List<List<string>> Cycles(List<AircraftState> ordered, Dictionary<string, AircraftState> byCallsign)
    {
        var cycles = new List<List<string>>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState start in ordered)
        {
            var path = new List<string>();
            var onPath = new HashSet<string>(StringComparer.Ordinal);
            string? current = start.Callsign;
            while ((current is not null) && !done.Contains(current) && onPath.Add(current))
            {
                path.Add(current);
                current = Next(byCallsign[current], byCallsign);
            }

            if ((current is not null) && onPath.Contains(current))
            {
                cycles.Add(path[path.IndexOf(current)..]);
            }

            done.UnionWith(path);
        }

        return cycles;
    }

    private static List<string> Rotated(List<string> cycle)
    {
        string least = cycle.Min(StringComparer.Ordinal)!;
        int at = cycle.IndexOf(least);
        return [.. cycle.Skip(at), .. cycle.Take(at)];
    }

    /// <summary>For each stopped cycle, the aircraft outside it whose yield path reaches it.</summary>
    private static Dictionary<string, SortedSet<string>> ChainMembers(
        List<AircraftState> ordered,
        Dictionary<string, AircraftState> byCallsign,
        SortedDictionary<string, List<string>> stopped
    )
    {
        var memberOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, List<string> members) in stopped)
        {
            members.ForEach(m => memberOf[m] = key);
        }

        var chains = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (AircraftState aircraft in ordered.Where(a => !memberOf.ContainsKey(a.Callsign)))
        {
            if (ReachedCycle(aircraft, byCallsign, memberOf) is { } key)
            {
                if (!chains.TryGetValue(key, out SortedSet<string>? set))
                {
                    set = new SortedSet<string>(StringComparer.Ordinal);
                    chains[key] = set;
                }

                set.Add(aircraft.Callsign);
            }
        }

        return chains;
    }

    private static string? ReachedCycle(AircraftState aircraft, Dictionary<string, AircraftState> byCallsign, Dictionary<string, string> memberOf)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { aircraft.Callsign };
        string? current = Next(aircraft, byCallsign);
        while ((current is not null) && visited.Add(current))
        {
            if (memberOf.TryGetValue(current, out string? key))
            {
                return key;
            }

            current = Next(byCallsign[current], byCallsign);
        }

        return null;
    }

    private void CloseBroken(SortedDictionary<string, List<string>> stopped, double now)
    {
        foreach (string key in _cycles.Keys.Where(k => !stopped.ContainsKey(k)).ToList())
        {
            if (_cycles[key].Opened)
            {
                aggregator.Close(DetectorId, key, now);
            }

            _cycles.Remove(key);
        }
    }

    private void ObserveHeld(string key, CycleTrack track, SortedSet<string>? chain, double now)
    {
        double held = now - track.SinceSeconds;
        if (!track.Opened)
        {
            if (held <= GridlockAfterSeconds)
            {
                return;
            }

            track.Opened = true;
            string path = string.Join(" -> ", track.Members.Append(track.Members[0]));
            string message = string.Create(CultureInfo.InvariantCulture, $"gridlock: {path} at 0 kt for {held:F0}s");
            aggregator.Open(new SoakConditionOpen(DetectorId, key, null, Tier, now, message, null, null));
        }

        foreach (string member in chain ?? [])
        {
            aggregator.Update(new SoakConditionUpdate(DetectorId, key, now, null, null, member));
        }
    }

    private sealed class CycleTrack(List<string> members, double sinceSeconds)
    {
        public List<string> Members { get; } = members;

        public double SinceSeconds { get; } = sinceSeconds;

        public bool Opened { get; set; }
    }
}

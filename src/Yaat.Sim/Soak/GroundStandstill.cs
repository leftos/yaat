using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Soak;

/// <summary>An aircraft standing still at the last sample, and its stop so far.</summary>
/// <param name="Aircraft">The aircraft as the last sample saw it.</param>
/// <param name="Stop">Its open stop.</param>
internal sealed record StandingAircraft(AircraftState Aircraft, GroundStopRecord Stop);

/// <summary>An aircraft that stands, on a taxiway or with its push held on its stand, and may wait for another.</summary>
/// <param name="Aircraft">The aircraft as the last sample saw it.</param>
/// <param name="Seconds">How long it has stood or its push has waited, unbroken, in seconds.</param>
internal sealed record WaitingAircraft(AircraftState Aircraft, int Seconds);

/// <summary>
/// Judges the aircraft standing still at the end of a run: which are stuck, whom each waits for, and which wait for each other in
/// a circle. Every list is in ordinal order, so one world gives one answer.
/// </summary>
internal static class GroundStandstill
{
    /// <summary>The stop, in seconds, from which an aircraft counts as stuck at the end.</summary>
    public const int StuckAtEndSeconds = 900;

    /// <summary>The aircraft that have stood for <see cref="StuckAtEndSeconds"/> or longer.</summary>
    /// <param name="standing">The aircraft standing still, in ordinal callsign order.</param>
    /// <param name="circles">The circles of waits among them.</param>
    /// <param name="aiWaits">The callsigns the controller AI has an aircraft wait for.</param>
    /// <returns>The stuck aircraft, in the order given.</returns>
    public static List<StuckAircraftRecord> StuckAtEnd(
        IReadOnlyList<StandingAircraft> standing,
        IReadOnlyList<WaitCircle> circles,
        Func<string, IEnumerable<string>> aiWaits
    ) => [.. standing.Where(s => s.Stop.LengthSeconds >= StuckAtEndSeconds).Select(s => StuckRecord(s, circles, aiWaits))];

    /// <summary>
    /// The circles of waits whose members have each waited for <see cref="GridlockDetector.GridlockAfterSeconds"/> or longer: for
    /// each aircraft the shortest circle through it, each set of members once. A chain of waits that ends is none.
    /// </summary>
    /// <param name="waiting">The aircraft standing still, those whose push waits on its stand included.</param>
    /// <param name="aiWaits">The callsigns the controller AI has an aircraft wait for.</param>
    /// <returns>The circles, in ordinal order of their members.</returns>
    public static List<WaitCircle> Circles(IReadOnlyList<WaitingAircraft> waiting, Func<string, IEnumerable<string>> aiWaits)
    {
        var held = new Dictionary<string, AircraftState>(StringComparer.OrdinalIgnoreCase);
        foreach (WaitingAircraft w in waiting.Where(w => w.Seconds >= GridlockDetector.GridlockAfterSeconds))
        {
            held[w.Aircraft.Callsign] = w.Aircraft;
        }

        var waits = held.Values.ToDictionary(
            a => a.Callsign,
            a => WaitsFor(a, aiWaits).Where(held.ContainsKey).Select(name => held[name].Callsign).ToList(),
            StringComparer.Ordinal
        );
        var circles = new SortedDictionary<string, WaitCircle>(StringComparer.Ordinal);
        foreach (string start in waits.Keys.Order(StringComparer.Ordinal))
        {
            if (ShortestCircle(start, waits) is { } members)
            {
                circles.TryAdd(
                    string.Join('+', members.Order(StringComparer.Ordinal)),
                    new WaitCircle { Members = FromTheLeast(members), Kind = KindOf(members.ConvertAll(m => held[m])) }
                );
            }
        }

        return [.. circles.Values];
    }

    /// <summary>The explicit hold short the aircraft waits at, not cleared past it; null when it waits at none.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>The bar, or null.</returns>
    public static HoldShortPoint? ExplicitBar(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.ExplicitHoldShort, IsCleared: false } bar })
            ? bar
            : null;

    private static StuckAircraftRecord StuckRecord(
        StandingAircraft standing,
        IReadOnlyList<WaitCircle> circles,
        Func<string, IEnumerable<string>> aiWaits
    ) =>
        new()
        {
            Callsign = standing.Stop.Callsign,
            StoppedSeconds = standing.Stop.LengthSeconds,
            Phase = standing.Aircraft.Phases?.CurrentPhase?.Name,
            Taxiway = standing.Stop.Taxiway,
            Cause = standing.Stop.Cause,
            WaitsFor = WaitsFor(standing.Aircraft, aiWaits),
            CircleMembers = circles.FirstOrDefault(c => c.Members.Contains(standing.Stop.Callsign, StringComparer.Ordinal))?.Members ?? [],
        };

    /// <summary>
    /// Every other aircraft it waits for, in ordinal order: its yield target or follow lead, its give-way hold's target, what its
    /// deferred orders wait for, the ground conflict detector's blockers, what its tow or its taxi past a tow waits for, and what the
    /// controller AI has it wait for.
    /// </summary>
    private static List<string> WaitsFor(AircraftState aircraft, Func<string, IEnumerable<string>> aiWaits) =>
        [
            .. new[] { GroundWaitChain.ChainNext(aircraft), aircraft.Ground.Hold?.YieldTarget }
                .OfType<string>()
                .Concat(aircraft.DeferredDispatches.SelectMany(deferral => deferral.AircraftWaitedFor))
                .Concat(aircraft.Ground.WaitBlockersLastPass ?? [])
                .Concat(aircraft.Ground.TowWaitsFor)
                .Concat(aircraft.Ground.TaxierHeldFor)
                .Concat(aiWaits(aircraft.Callsign))
                .Where(name => (name.Length > 0) && !string.Equals(name, aircraft.Callsign, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>The shortest path of waits from <paramref name="start"/> back to it, searched breadth first; null when there is none.</summary>
    private static List<string>? ShortestCircle(string start, Dictionary<string, List<string>> waits)
    {
        var reachedFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        var open = new Queue<string>([start]);
        while (open.TryDequeue(out string? at))
        {
            foreach (string next in waits[at])
            {
                if (string.Equals(next, start, StringComparison.Ordinal))
                {
                    return PathTo(at, reachedFrom);
                }

                if (reachedFrom.TryAdd(next, at))
                {
                    open.Enqueue(next);
                }
            }
        }

        return null;
    }

    private static List<string> PathTo(string end, Dictionary<string, string> reachedFrom)
    {
        List<string> path = [end];
        while (reachedFrom.TryGetValue(path[^1], out string? previous))
        {
            path.Add(previous);
        }

        path.Reverse();
        return path;
    }

    private static List<string> FromTheLeast(List<string> circle)
    {
        int at = circle.IndexOf(circle.Min(StringComparer.Ordinal)!);
        return [.. circle.Skip(at), .. circle.Take(at)];
    }

    private static WaitCircleKind KindOf(List<AircraftState> members)
    {
        if (members.Exists(m => m.Phases?.CurrentPhase is HoldingAfterPushbackPhase))
        {
            return WaitCircleKind.Alley;
        }

        return members.Exists(StandPresence.PushWaitsOnStandForAircraft) ? WaitCircleKind.Stand : WaitCircleKind.Other;
    }
}

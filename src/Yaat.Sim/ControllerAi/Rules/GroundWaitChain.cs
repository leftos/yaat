using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Who a stopped ground aircraft waits on, followed aircraft to aircraft through a snapshot: its yield target (or follow lead),
/// else the ground conflict detector's wait-for edges from it (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>, the blockers
/// its last pass stopped it for). Also which departure runway an aircraft queues for, and whether it holds at that runway's bar.
/// </summary>
internal static class GroundWaitChain
{
    /// <summary>The longest chain walked before it is judged not to end.</summary>
    private const int MaxChainLength = 64;

    /// <summary>
    /// The aircraft it waits on: its <see cref="AircraftGroundOps.AutoYieldTarget"/>, else the lead of its
    /// <see cref="FollowingPhase"/> (the ground conflict detector never limits a follower against its lead chain).
    /// </summary>
    public static string? ChainNext(AircraftState aircraft) =>
        aircraft.Ground.AutoYieldTarget ?? (aircraft.Phases?.CurrentPhase as FollowingPhase)?.TargetCallsign;

    /// <summary>
    /// The last aircraft of the chain from <paramref name="aircraft"/>, followed through <see cref="ChainNext"/>, else through the
    /// ordinal-first of its wait-for blockers; the aircraft itself when it has neither. Null when the chain repeats an aircraft,
    /// outgrows the longest chain walked or names one not in the snapshot.
    /// </summary>
    public static AircraftState? HeadOf(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign)
    {
        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aircraft.Callsign };
        AircraftState at = aircraft;
        while ((ChainNext(at) ?? at.Ground.WaitBlockersLastPass?.Order(StringComparer.Ordinal).FirstOrDefault()) is { } name)
        {
            if ((path.Count > MaxChainLength) || !path.Add(name) || !byCallsign.TryGetValue(name, out AircraftState? next))
            {
                return null;
            }

            at = next;
        }

        return at;
    }

    /// <summary>
    /// Whether the aircraft waits on <paramref name="callsign"/>, directly or through others that wait in turn: each step goes to
    /// every aircraft the one it is at gives way to (a GIVEWAY's target), stands still for (<see cref="ChainNext"/>, or a deferred
    /// order's <see cref="DeferredDispatch.AircraftWaitedFor"/>), or was stopped for
    /// (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>). One that rolls along behind another trails it and does not wait on it.
    /// </summary>
    public static bool WaitsOn(AircraftState aircraft, string callsign, IReadOnlyDictionary<string, AircraftState> byCallsign)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aircraft.Callsign };
        var open = new Queue<AircraftState>([aircraft]);
        while (open.TryDequeue(out AircraftState? at))
        {
            foreach (string name in WaitedOnBy(at).Where(seen.Add))
            {
                if (string.Equals(name, callsign, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (byCallsign.TryGetValue(name, out AircraftState? next))
                {
                    open.Enqueue(next);
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> WaitedOnBy(AircraftState aircraft)
    {
        // One still rolling drives on: neither what it follows nor an order it has not carried out holds it yet.
        bool stands = StandsStill(aircraft);
        return new[] { aircraft.Ground.Hold?.YieldTarget, stands ? ChainNext(aircraft) : null }
            .OfType<string>()
            .Concat(aircraft.Ground.WaitBlockersLastPass ?? [])
            .Concat(stands ? aircraft.DeferredDispatches.SelectMany(deferral => deferral.AircraftWaitedFor) : []);
    }

    /// <summary>Slower than any taxi: held, by itself or for another.</summary>
    internal static bool StandsStill(AircraftState aircraft) => aircraft.GroundSpeed < GroundConflictDetector.HeldStationarySpeedKts;

    /// <summary>
    /// The aircraft holds short at the bar its taxi route ends at (<see cref="HoldShortReason.DestinationRunway"/>), and that bar's
    /// runway is <paramref name="own"/>, a departure runway.
    /// </summary>
    public static bool IsBarHolder(AircraftState aircraft, RunwayIdentifier own) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } barRunway } })
        && own.Overlaps(RunwayIdentifier.Parse(barRunway));

    /// <summary>
    /// The aircraft is a bar holder (<see cref="IsBarHolder"/>) at its own departure runway: the runway its phases carry
    /// (<see cref="RunwaySpawnCall.RunwayOf"/>), or the bar's when they carry none.
    /// </summary>
    public static bool IsAtOwnDepartureBar(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.DestinationRunway, TargetName: { } bar } })
        && IsBarHolder(aircraft, RunwaySpawnCall.RunwayOf(aircraft)?.Id ?? RunwayIdentifier.Parse(bar));

    /// <summary>
    /// Whether the aircraft's chain, followed through the snapshot (<see cref="ChainReachesBar"/>), ends at one holding short of the
    /// departure bar of the aircraft's own departure runway (<see cref="OwnDepartureRunway"/>).
    /// </summary>
    public static bool IsQueuedForDeparture(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign) =>
        (OwnDepartureRunway(aircraft) is { } own)
        && ChainReachesBar(aircraft, new ChainWalk(own, byCallsign, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { aircraft.Callsign }, []));

    /// <summary>
    /// Whether the chain from <paramref name="at"/> ends at the bar holder of the walk's runway: through its
    /// <see cref="ChainNext"/> when it has one, else through every wait-for blocker (<see cref="AircraftGroundOps.WaitBlockersLastPass"/>),
    /// each distinct one of which must be that holder or a departure for the same runway and lead on to the holder. A chain that repeats an
    /// aircraft (a cycle), outgrows <see cref="MaxChainLength"/>, names an aircraft not in the snapshot, or ends with no next, is not
    /// queued.
    /// </summary>
    private static bool ChainReachesBar(AircraftState at, ChainWalk walk)
    {
        if (IsBarHolder(at, walk.Runway))
        {
            return true;
        }

        if (walk.Path.Count > MaxChainLength)
        {
            return false;
        }

        if (ChainNext(at) is { } target)
        {
            return walk.ByCallsign.TryGetValue(target, out AircraftState? next) && StepReachesBar(next, walk);
        }

        return (at.Ground.WaitBlockersLastPass is { Count: > 0 } blockers)
            && blockers.Distinct(StringComparer.OrdinalIgnoreCase).All(b => WaitStepReachesBar(b, walk));
    }

    /// <summary>A wait-for hop to <paramref name="blocker"/>: it must be the bar holder or a departure for the walk's runway.</summary>
    private static bool WaitStepReachesBar(string blocker, ChainWalk walk) =>
        walk.ByCallsign.TryGetValue(blocker, out AircraftState? next)
        && (IsBarHolder(next, walk.Runway) || (OwnDepartureRunway(next)?.Overlaps(walk.Runway) ?? false))
        && StepReachesBar(next, walk);

    /// <summary>
    /// Walks on from <paramref name="next"/>: true at once when the walk has already shown it reaches the bar
    /// (<see cref="ChainWalk.Reaches"/>), false when it is already on the walk's path (a cycle).
    /// </summary>
    private static bool StepReachesBar(AircraftState next, ChainWalk walk)
    {
        if (walk.Reaches.Contains(next.Callsign))
        {
            return true;
        }

        if (!walk.Path.Add(next.Callsign))
        {
            return false;
        }

        bool reaches = ChainReachesBar(next, walk);
        walk.Path.Remove(next.Callsign);
        if (reaches)
        {
            walk.Reaches.Add(next.Callsign);
        }

        return reaches;
    }

    /// <summary>
    /// The departure runway of an aircraft taxiing out or following: its phases' runway (<see cref="RunwaySpawnCall.RunwayOf"/>), else,
    /// following with none of its own, the lead's departure bar it latched (<see cref="FollowingPhase.LeadDeparture"/>). A following
    /// aircraft whose flight plan does not depart its airport (<c>FollowingPhase.DepartsFromThisAirport</c>) has none.
    /// Null in any other phase: an arrival keeps its landing runway assigned through the runway exit and clear-runway phases.
    /// </summary>
    private static RunwayIdentifier? OwnDepartureRunway(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            TaxiingPhase => RunwaySpawnCall.RunwayOf(aircraft)?.Id,
            FollowingPhase following when DepartsFromThisAirport(aircraft) => RunwaySpawnCall.RunwayOf(aircraft)?.Id
                ?? LeadDepartureRunway(following),
            _ => null,
        };

    private static bool DepartsFromThisAirport(AircraftState aircraft) =>
        FollowingPhase.DepartsFromThisAirport(aircraft.FlightPlan, aircraft.Ground.Layout?.AirportId ?? aircraft.AirportId);

    private static RunwayIdentifier? LeadDepartureRunway(FollowingPhase following) =>
        following.LeadDeparture is { } lead ? RunwayIdentifier.Parse(lead.RunwayEnd) : null;

    /// <summary>
    /// One queued-for-departure walk: the stalled aircraft's departure runway, the snapshot, the callsigns on the path, and the
    /// callsigns already shown to reach the bar (only a true result is kept: a false one fails the walk).
    /// </summary>
    private sealed record ChainWalk(
        RunwayIdentifier Runway,
        IReadOnlyDictionary<string, AircraftState> ByCallsign,
        HashSet<string> Path,
        HashSet<string> Reaches
    );
}

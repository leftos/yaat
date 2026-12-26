using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Simulation;

/// <summary>
/// Whether a due runway start (an aircraft that spawns lined up and waiting on its runway) may spawn this tick. It waits in the
/// delayed queue while any aircraft departs, lands, is on, crosses, fouls or is on short final to its runway, either end of the
/// pavement, and only one runway start spawns per runway per tick; it spawns once the runway is clear, and its preset CTO then
/// runs as for any spawn. Reads only the world and the queue, so a replay chooses alike.
/// </summary>
public static class RunwayStartGate
{
    private static readonly ILogger Log = SimLog.CreateLogger("RunwayStartGate");

    /// <summary>The queued entries whose deferral was already logged, so each is logged once however many ticks it waits.</summary>
    private static readonly ConditionalWeakTable<DelayedSpawn, object> LoggedDeferrals = [];

    /// <summary>True for an aircraft that spawns lined up and waiting on its runway.</summary>
    public static bool IsRunwayStart(AircraftState state) => state.Phases?.CurrentPhase is LinedUpAndWaitingPhase;

    /// <summary>
    /// The due runway starts that must wait this tick: walking them by scheduled time then queue order, one whose runway is
    /// occupied, or whose runway an earlier one already takes this tick. A held candidate the hold-for-release gate keeps off the
    /// scope is not a due runway start here; one it lets spawn (<paramref name="heldRunwaySpawns"/>) is, unless it spawns at a bar.
    /// </summary>
    public static HashSet<DelayedSpawn> SelectBlocked(SimScenarioState scenario, SimulationWorld world, IReadOnlySet<DelayedSpawn> heldRunwaySpawns)
    {
        var blocked = new HashSet<DelayedSpawn>();
        List<DelayedSpawn> due = DueRunwayStartsInOrder(scenario, heldRunwaySpawns);
        if (due.Count == 0)
        {
            return blocked;
        }

        IReadOnlyList<AircraftState> traffic = world.GetSnapshot();
        var taken = new List<(RunwayInfo Runway, string Callsign)>();
        foreach (DelayedSpawn entry in due)
        {
            AircraftState state = entry.Aircraft.State;
            if (state.Phases?.AssignedRunway is not { } runway)
            {
                continue;
            }

            int earlier = taken.FindIndex(t => SamePavement(t.Runway, runway));
            RunwayUse? occupant = (earlier < 0) ? FindOccupant(state, traffic) : null;
            if ((earlier < 0) && (occupant is null))
            {
                taken.Add((runway, state.Callsign));
                continue;
            }

            blocked.Add(entry);
            (string blocker, string kind) =
                (occupant is null) ? (taken[earlier].Callsign, "runway start this tick") : (occupant.Callsign, occupant.Kind.ToString());
            LogDeferral(entry, runway, blocker, kind);
        }

        return blocked;
    }

    /// <summary>
    /// The runway starts among a load's immediate aircraft that wait in the delayed queue instead of being placed: every
    /// immediate aircraft that is not a runway start is placed first, then the runway starts in list order, each one waiting
    /// when its runway is occupied by <paramref name="world"/>'s aircraft or by one placed before it. Reads only the loaded
    /// aircraft and the world, so a live load and its replay defer alike.
    /// </summary>
    public static HashSet<LoadedAircraft> DeferredAtLoad(IReadOnlyList<LoadedAircraft> immediate, IReadOnlyList<AircraftState> world)
    {
        var deferred = new HashSet<LoadedAircraft>(ReferenceEqualityComparer.Instance);
        List<AircraftState> placed = [.. world, .. immediate.Where(l => !IsRunwayStart(l.State)).Select(l => l.State)];
        foreach (LoadedAircraft start in immediate.Where(l => IsRunwayStart(l.State)))
        {
            if (FindOccupant(start.State, placed) is null)
            {
                placed.Add(start.State);
            }
            else
            {
                deferred.Add(start);
            }
        }

        return deferred;
    }

    /// <summary>
    /// The first aircraft in <paramref name="traffic"/> using <paramref name="spawning"/>'s runway, either end of the pavement, by
    /// <see cref="RunwayOccupancy.Classify"/> against the spawn's ground layout, or an arrival to that runway on short final.
    /// </summary>
    private static RunwayUse? FindOccupant(AircraftState spawning, IReadOnlyList<AircraftState> traffic)
    {
        if (spawning.Phases?.AssignedRunway is not { } runway)
        {
            return null;
        }

        AirportGroundLayout? layout = spawning.Ground.Layout;
        foreach (AircraftState other in traffic)
        {
            if (ReferenceEquals(other, spawning))
            {
                continue;
            }

            RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, runway);
            if ((RunwayOccupancy.Classify(other, end, layout) ?? ShortFinalTo(other, end, layout)) is { } use)
            {
                return use;
            }
        }

        return null;
    }

    /// <summary>
    /// An arrival assigned to <paramref name="end"/>'s pavement inside two miles of its landing threshold on the final approach
    /// course (<see cref="RunwayUseKind.ShortFinal"/> by geometry). <see cref="RunwayOccupancy.Classify"/> gives that kind only to
    /// an aircraft with no phases, and the assignment keeps an arrival to a close parallel from matching.
    /// </summary>
    private static RunwayUse? ShortFinalTo(AircraftState other, RunwayInfo end, AirportGroundLayout? layout)
    {
        bool arrivalToIt = (!other.IsOnGround) && (other.Phases?.AssignedRunway is { } assigned) && SamePavement(assigned, end);
        return (arrivalToIt && (RunwayOccupancy.ClassifyByGeometry(other, end, layout) == RunwayUseKind.ShortFinal))
            ? new RunwayUse(other.Callsign, end, RunwayUseKind.ShortFinal)
            : null;
    }

    /// <summary>The due runway starts that may spawn this tick but for the runway, by scheduled time then queue order.</summary>
    private static List<DelayedSpawn> DueRunwayStartsInOrder(SimScenarioState scenario, IReadOnlySet<DelayedSpawn> heldRunwaySpawns) =>
        [
            .. scenario
                .DelayedQueue.Select((entry, index) => (entry, index))
                .Where(p =>
                    (p.entry.SpawnAtSeconds <= scenario.ElapsedSeconds)
                    && IsRunwayStart(p.entry.Aircraft.State)
                    && SpawnsOnTheRunwayThisTick(scenario, p.entry, heldRunwaySpawns)
                )
                .OrderBy(p => p.entry.SpawnAtSeconds)
                .ThenBy(p => p.index)
                .Select(p => p.entry),
        ];

    /// <summary>
    /// A held spawn the hold-for-release gate lets through spawns at its runway's bar when the runway has one, taking the bar and
    /// not the runway (the hold-for-release gate's own place check governs it), and lined up only where there is no bar; any other
    /// held candidate stays off the scope.
    /// </summary>
    private static bool SpawnsOnTheRunwayThisTick(SimScenarioState scenario, DelayedSpawn entry, IReadOnlySet<DelayedSpawn> heldRunwaySpawns) =>
        heldRunwaySpawns.Contains(entry)
            ? (HeldRunwaySpawnBuilder.FindDepartureBar(entry.Aircraft.State) is null)
            : !HeldReleaseService.IsSpawnHeld(scenario, entry);

    private static bool SamePavement(RunwayInfo a, RunwayInfo b) =>
        NavigationDatabase.AirportIdsMatch(a.AirportId, b.AirportId) && a.Id.Overlaps(b.Id);

    private static void LogDeferral(DelayedSpawn entry, RunwayInfo runway, string blocker, string kind)
    {
        if ((!LoggedDeferrals.TryAdd(entry, runway)) || (!Log.IsEnabled(LogLevel.Debug)))
        {
            return;
        }

        Log.WaitsToSpawnOnRunway(entry.Aircraft.State.Callsign, runway.Designator, blocker, kind);
    }
}

internal static partial class RunwayStartGateLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign} waits to spawn on runway {Runway}: {Blocker} ({Kind})")]
    internal static partial void WaitsToSpawnOnRunway(this ILogger logger, string callsign, string runway, string blocker, string kind);
}

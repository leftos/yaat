using Microsoft.Extensions.Logging;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The core's push check on one tick: the stand's plan from the world's store (<see cref="PushPlanStore"/>), each target
/// graded by <see cref="PushTargetLiveCheck"/>. A push that would wait on the stand for an aircraft is graded blocked by it,
/// so AI Ground stands by rather than pushing into the wait.
/// </summary>
/// <param name="tick">The tick's traffic.</param>
/// <param name="replans">The replan memo of the aircraft asked about.</param>
internal sealed class PushService(AiTickContext tick, PushReplanMemo replans) : IPushCheck
{
    private static readonly ILogger Log = SimLog.CreateLogger("PushService");

    public IReadOnlyList<PushOption>? Check(string aircraftId, IReadOnlySet<string> skip)
    {
        if (PlanFor(aircraftId) is not var (aircraft, layout, entry))
        {
            return null;
        }

        PushTargetLiveCheckRequest request = RequestFor(aircraft, layout);
        return [.. entry.Targets.Select(target => Grade(target, request, skip))];
    }

    public PushOption? CheckOne(string aircraftId, string key, IReadOnlySet<string> skip)
    {
        if (PlanFor(aircraftId) is not var (aircraft, layout, entry))
        {
            return null;
        }

        PrecomputedPushTarget? target = entry.Targets.FirstOrDefault(t => string.Equals(t.Command, key, StringComparison.OrdinalIgnoreCase));
        return target is null ? null : Grade(target, RequestFor(aircraft, layout), skip);
    }

    private PushTargetLiveCheckRequest RequestFor(AircraftState aircraft, AirportGroundLayout layout) =>
        new()
        {
            Subject = NeighbourCandidate.From(aircraft),
            Actual = AircraftFootprint.FromType(aircraft.AircraftType),
            Layout = layout,
            Others = NeighbourCandidate.OnGround(tick.Snapshot),
            Replans = replans,
        };

    private static PushOption Grade(PrecomputedPushTarget target, PushTargetLiveCheckRequest request, IReadOnlySet<string> skip)
    {
        if (skip.Contains(target.Command))
        {
            return Option(target, PushVerdict.Unflyable, blocker: null);
        }

        PushTargetLiveVerdict verdict = PushTargetLiveCheck.Check(target, request);
        return verdict.Outcome switch
        {
            PushTargetLiveOutcome.Unflyable => Option(target, PushVerdict.Unflyable, blocker: null),
            PushTargetLiveOutcome.Blocked => Option(target, PushVerdict.Blocked, verdict.BlockerCallsign),
            PushTargetLiveOutcome.WaitsFor => Option(target, PushVerdict.Blocked, verdict.WaitsForCallsign),
            PushTargetLiveOutcome.Clear => Option(target, PushVerdict.Clear, blocker: null),
            _ => throw new ArgumentOutOfRangeException(nameof(request), verdict.Outcome, "Unknown push target outcome"),
        };
    }

    private static PushOption Option(PrecomputedPushTarget target, PushVerdict verdict, string? blocker) =>
        new(target.Command, target.Name, verdict, blocker is null ? [] : [blocker]);

    /// <summary>
    /// The aircraft, its layout and the stand's push plan for its design group, read from the store, where the scenario load
    /// or the aircraft's spawn put it. A plan missing there is a bug: it is logged and the stand is planned now, on the tick,
    /// and stored, under the layout node's own name, as the seed and the planner match it exactly. Null when the aircraft is
    /// on no stand of a layout, or the stand has no plan.
    /// </summary>
    private (AircraftState Aircraft, AirportGroundLayout Layout, PushTargetEntry Entry)? PlanFor(string aircraftId)
    {
        AircraftState? aircraft = tick.Snapshot.FirstOrDefault(other => string.Equals(other.Callsign, aircraftId, StringComparison.Ordinal));
        if (
            (aircraft?.Ground.ParkingSpot is not { } spot)
            || (tick.LayoutFor(aircraft) is not { } layout)
            || (layout.FindParkingByName(spot) is not { Name: { } stand })
        )
        {
            return null;
        }

        AirplaneDesignGroup group = AirplaneDesignGroups.GroupForType(aircraft.AircraftType);
        if (!tick.World.PushPlans.TryGet(layout, stand, group, out PushTargetEntry? entry))
        {
            Log.ThePushPlanOfStandAt(aircraft.Callsign, stand, layout.AirportId);
            entry = tick.World.PushPlans.PlanStand(layout, stand, group);
        }

        return entry is null ? null : (aircraft, layout, entry);
    }
}

internal static partial class PushServiceLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: the push plan of stand {Stand} at {Airport} was not made before the tick; planning it on the tick"
    )]
    internal static partial void ThePushPlanOfStandAt(this ILogger logger, string callsign, string stand, string airport);
}

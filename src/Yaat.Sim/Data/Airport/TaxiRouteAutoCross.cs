using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Applies the scenario's <see cref="AutoCrossRunwayMode"/> to a resolved taxi route's <see cref="HoldShortPoint"/>s:
/// <see cref="AutoCrossRunwayMode.Off"/> pre-clears no runway crossing, <see cref="AutoCrossRunwayMode.All"/> pre-clears
/// every one on the way (not the bar a route with no destination ends at), and
/// <see cref="AutoCrossRunwayMode.InactiveOnly"/> pre-clears only crossings of runways outside the airport's
/// active-runway list (any use; with none named, every runway is inactive). The same logic runs at TAXI-command resolution
/// time (in <see cref="Yaat.Sim.Commands.GroundCommandHandler"/>), when the mode is changed mid-session, and when the active
/// runways change under <see cref="AutoCrossRunwayMode.InactiveOnly"/>, by walking every active route in
/// <see cref="Yaat.Sim.SimulationWorld.ApplyAutoCrossToActiveTaxiRoutes(AutoCrossRunwayMode, ActiveRunways)"/>.
/// </summary>
public static class TaxiRouteAutoCross
{
    /// <summary>
    /// Aligns every <see cref="HoldShortReason.RunwayCrossing"/> hold-short on <paramref name="route"/> with
    /// <paramref name="mode"/>:
    /// <list type="bullet">
    ///   <item><description>A crossing the mode pre-clears (every one under <see cref="AutoCrossRunwayMode.All"/>; under
    ///     <see cref="AutoCrossRunwayMode.InactiveOnly"/>, one whose runway overlaps no end in
    ///     <paramref name="activeAtAirport"/>) is marked <see cref="HoldShortPoint.IsCleared"/> = true and tagged with
    ///     <see cref="HoldShortPoint.ClearedByAutoCross"/> = true when still uncleared. Already-cleared crossings are left
    ///     alone (their existing clearance source stays authoritative).</description></item>
    ///   <item><description>A crossing the mode does not pre-clear reverts to uncleared only when tagged
    ///     <see cref="HoldShortPoint.ClearedByAutoCross"/>. Crossings cleared by other sources (first-crossing-resume in
    ///     <c>GroundCommandHandler.TryTaxi</c>, explicit CROSS keyword, CTO commands) keep their clearance.</description></item>
    /// </list>
    /// Hold-shorts with a non-RunwayCrossing reason (ExplicitHoldShort, DestinationRunway)
    /// are never touched. Nor is the runway bar a route without a
    /// destination ends at (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>): a route issued up
    /// to a runway's hold-short point is the hold-short instruction (7110.65 §3-7-2.a.1), so the
    /// aircraft holds there until a CROSS clears it. Nor are the bars of a pull-up to a parallel runway, by an arrival or
    /// by an aircraft whose follow a HOLD ended (<see cref="HoldShortPoint.AwaitsTaxiClearance"/>): it waits there for a taxi
    /// clearance or a CROSS.
    /// </summary>
    public static void Apply(TaxiRoute route, AutoCrossRunwayMode mode, IReadOnlyList<ActiveRunway> activeAtAirport)
    {
        foreach (HoldShortPoint hs in route.HoldShortPoints)
        {
            if ((hs.Reason != HoldShortReason.RunwayCrossing) || hs.EndsNoDestinationRoute || hs.AwaitsTaxiClearance)
            {
                continue;
            }

            RunwayIdentifier? crossed = hs.TargetName is { Length: > 0 } target ? RunwayIdentifier.Parse(target) : null;
            if (Covers(mode, crossed, activeAtAirport))
            {
                if (!hs.IsCleared)
                {
                    hs.IsCleared = true;
                    hs.ClearedByAutoCross = true;
                }
            }
            else if (hs.ClearedByAutoCross)
            {
                hs.IsCleared = false;
                hs.ClearedByAutoCross = false;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="mode"/> takes an aircraft across the runway <paramref name="crossed"/> without a <c>CROSS</c>: the one
    /// rule a taxi route's bars and a <c>FOLLOWG</c> follower's are both judged by. Null is a crossing with no runway name.
    /// </summary>
    public static bool Covers(AutoCrossRunwayMode mode, RunwayIdentifier? crossed, IReadOnlyList<ActiveRunway> activeAtAirport) =>
        mode switch
        {
            AutoCrossRunwayMode.All => true,
            AutoCrossRunwayMode.InactiveOnly => !IsActive(crossed, activeAtAirport),
            _ => false,
        };

    /// <summary>
    /// The crossed runway overlaps an end in <paramref name="activeAtAirport"/>. A crossing with no runway name cannot be told
    /// inactive, so it counts as active whenever the airport has any active runway.
    /// </summary>
    private static bool IsActive(RunwayIdentifier? crossed, IReadOnlyList<ActiveRunway> activeAtAirport) =>
        (activeAtAirport.Count > 0)
        && ((crossed is not { } runway) || activeAtAirport.Any(active => runway.Overlaps(RunwayIdentifier.Parse(active.Designator))));
}

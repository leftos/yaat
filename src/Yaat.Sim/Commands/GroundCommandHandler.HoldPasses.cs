using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

/// <summary>
/// What a TAXI does to a hold short the route passes twice, first leaving the runway over its bar and later entering it there
/// (<see cref="HoldShortPoint.ExemptFromNodeId"/>).
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// Clears the landing runway's bar where the route leaves the runway: a crossing of <paramref name="landedRunway"/> at the route's
    /// start or before its first runway hold-short node. A bar the route comes back over later stays uncleared: it does not hold the
    /// aircraft on the way out, and the later crossing needs its own CROSS. Returns the bar's runway for the readback, or null when
    /// none was cleared.
    /// </summary>
    private static string? ClearLandingRunwayBar(AirportGroundLayout layout, TaxiRoute route, string landedRunway)
    {
        if ((landedRunway.Length == 0) || (route.Segments.Count == 0))
        {
            return null;
        }

        HashSet<int> leg = FirstLegNodes(layout, route);
        var landed = RunwayIdentifier.Parse(landedRunway);
        List<HoldShortPoint> leftBy = route.HoldShortPoints.FindAll(bar =>
            (bar.ExemptFromNodeId is null) && leg.Contains(bar.NodeId) && IsCrossingOf(bar, landed)
        );
        leftBy.ForEach(static bar => bar.IsCleared = true);
        return leftBy.FirstOrDefault()?.TargetName;
    }

    /// <summary>The nodes of <paramref name="route"/> from its start to its first runway hold-short node.</summary>
    private static HashSet<int> FirstLegNodes(AirportGroundLayout layout, TaxiRoute route)
    {
        HashSet<int> leg = [route.Segments[0].FromNodeId];
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            if (layout.Nodes.GetValueOrDefault(segment.FromNodeId)?.Type == GroundNodeType.RunwayHoldShort)
            {
                break;
            }

            leg.Add(segment.ToNodeId);
        }

        return leg;
    }

    private static bool IsCrossingOf(HoldShortPoint bar, RunwayIdentifier runway) =>
        (bar.Reason == HoldShortReason.RunwayCrossing)
        && (bar.TargetName is { Length: > 0 } target)
        && RunwayIdentifier.Parse(target).Overlaps(runway);

    /// <summary>
    /// <paramref name="explicitRoute"/> as extended to a stand: driven over <paramref name="combined"/>, its own segments and those of
    /// the extension, with what the clearance said of it kept. Its exit passes are judged again, since the way on to the stand can
    /// cross back over the bar the explicit route left the runway by.
    /// </summary>
    internal static TaxiRoute ExtendedParkingRoute(
        AirportGroundLayout layout,
        TaxiRoute explicitRoute,
        List<TaxiRouteSegment> combined,
        List<HoldShortPoint> holdShorts,
        List<string> warnings
    )
    {
        var extended = new TaxiRoute
        {
            Segments = combined,
            HoldShortPoints = holdShorts,
            Warnings = warnings,
            ImpliedLanes = [.. explicitRoute.ImpliedLanes],
            ClearanceTaxiways = explicitRoute.ClearanceTaxiways,
            MandatoryConnectorCount = explicitRoute.MandatoryConnectorCount,
        };
        extended.StampExitPasses(layout);
        return extended;
    }

    /// <summary>
    /// The hold-shorts of <paramref name="complete"/> on the <paramref name="kept"/> part, ending the route held short:
    /// a runway bar at the cut stays the hold there, uncleared (the route goes no further, so the aircraft holds short of
    /// the runway; <see cref="HoldAtCut"/>); any other hold already there stands; with none, a
    /// <see cref="HoldShortReason.RouteIncomplete"/> hold of <paramref name="missing"/> is added. With
    /// <paramref name="endsNoDestinationRoute"/>, the hold at the cut is marked as the one ending the route
    /// (<see cref="HoldShortPoint.EndsNoDestinationRoute"/>).
    /// </summary>
    private static List<HoldShortPoint> HoldShortsAtCut(TaxiRoute complete, List<TaxiRouteSegment> kept, string missing, bool endsNoDestinationRoute)
    {
        int holdNodeId = kept[^1].ToNodeId;
        var keptNodes = new HashSet<int>(kept.Select(s => s.ToNodeId)) { kept[0].FromNodeId };
        List<HoldShortPoint> holdShorts =
        [
            .. complete.HoldShortPoints.Where(h => keptNodes.Contains(h.NodeId)).Select(h => h.NodeId == holdNodeId ? HoldAtCut(h, kept) : h),
        ];
        if (!holdShorts.Any(h => h.NodeId == holdNodeId))
        {
            holdShorts.Add(
                new HoldShortPoint
                {
                    NodeId = holdNodeId,
                    Reason = HoldShortReason.RouteIncomplete,
                    TargetName = missing,
                }
            );
        }

        if (endsNoDestinationRoute)
        {
            foreach (HoldShortPoint end in holdShorts.Where(h => h.NodeId == holdNodeId))
            {
                end.EndsNoDestinationRoute = true;
            }
        }

        return holdShorts;
    }

    /// <summary>
    /// The hold ending the <paramref name="kept"/> part of a route at <paramref name="hold"/>'s bar. When that part ends leaving the
    /// runway over the bar, the later crossing is cut off and the aircraft stops there, so the hold binds on every pass. When it ends
    /// on the later pass, a cleared runway hold is uncleared, and the way out over the bar stays free if it is still in the route.
    /// Otherwise the hold itself, shared with the complete route.
    /// </summary>
    private static HoldShortPoint HoldAtCut(HoldShortPoint hold, List<TaxiRouteSegment> kept)
    {
        if (hold.ExemptFromNodeId == kept[^1].FromNodeId)
        {
            return Uncleared(hold);
        }

        if (!hold.IsCleared || !IsRunwayHold(hold))
        {
            return hold;
        }

        HoldShortPoint held = Uncleared(hold);
        held.ExemptFromNodeId = LeavesRunwayOver(kept, hold) ? hold.ExemptFromNodeId : null;
        return held;
    }

    /// <summary>
    /// Whether <paramref name="segments"/> make the exit pass over <paramref name="hold"/>'s bar, a route starting on the bar included
    /// (<see cref="TaxiRoute.IsExitPass"/>).
    /// </summary>
    private static bool LeavesRunwayOver(List<TaxiRouteSegment> segments, HoldShortPoint hold) =>
        ((segments[0].FromNodeId == hold.NodeId) && (hold.ExemptFromNodeId == hold.NodeId))
        || segments.Exists(s => (s.ToNodeId == hold.NodeId) && (s.FromNodeId == hold.ExemptFromNodeId));

    /// <summary>
    /// True when some segment after the pass where <paramref name="hold"/> binds (<see cref="BarSegment"/>) runs along a
    /// taxiway the controller named (exact segment name — a junction arc like <c>"C - E"</c> is the turn
    /// OFF the cleared taxiway, not travel along it). A bar at the route's start node counts as index −1,
    /// mirroring the materialiser's start-node hold-short handling.
    /// </summary>
    internal static bool ContinuesOnClearedTaxiwayPast(TaxiRoute route, HoldShortPoint hold, IReadOnlyList<string> path)
    {
        int bindsAt = BarSegment(route, hold);
        return (bindsAt != int.MaxValue)
            && route
                .Segments.Skip(bindsAt + 1)
                .Any(s =>
                    path.Any(token => !NodeRefToken.IsNodeReference(token) && string.Equals(token, s.TaxiwayName, StringComparison.OrdinalIgnoreCase))
                );
    }
}

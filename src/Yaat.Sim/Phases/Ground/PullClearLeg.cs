using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Ground;

/// <summary>What a <see cref="PullClearLeg"/> is built from.</summary>
/// <param name="Layout">The airport's ground layout.</param>
/// <param name="ArrivedOn">The edge the route reaches the exit bar by, directed toward the bar.</param>
/// <param name="AircraftType">The aircraft's ICAO type.</param>
/// <param name="Runway">The runway the aircraft gets clear of.</param>
/// <param name="Callsign">The callsign a stopped walk is logged under.</param>
/// <param name="Start">Where the aircraft is and how it moves as it is told to get clear.</param>
/// <param name="Log">The caller's logger.</param>
internal sealed record PullClearInput(
    AirportGroundLayout Layout,
    DirectionalEdge ArrivedOn,
    string AircraftType,
    RunwayIdentifier Runway,
    string Callsign,
    PullClearStart Start,
    ILogger Log
);

/// <summary>The aircraft a <see cref="PullClearLeg"/> is flown by, as it starts out.</summary>
/// <param name="Position">Where its centre is.</param>
/// <param name="HeadingTrueDeg">Its nose heading, degrees true.</param>
/// <param name="SpeedKts">Its speed.</param>
/// <param name="CommandedTaxiSpeedKts">The taxi speed the controller gave it; null for its own.</param>
/// <param name="IsExpediting">Whether it was told to taxi without delay.</param>
/// <param name="Lead">Its way to the bar, empty when its centre is past it.</param>
internal sealed record PullClearStart(
    LatLon Position,
    double HeadingTrueDeg,
    double SpeedKts,
    double? CommandedTaxiSpeedKts,
    bool IsExpediting,
    IReadOnlyList<TaxiRouteSegment> Lead
);

/// <summary>What a search for a place to turn about cost.</summary>
/// <param name="Places">How many places it flew the way out and back for.</param>
/// <param name="SubTicks">The physics sub-ticks of all those flights.</param>
internal readonly record struct PullClearCost(int Places, int SubTicks);

/// <summary>
/// The way out past a runway's exit bar until all of the aircraft is past the line, and back to the bar: an aircraft taxied back over
/// the runway it is leaving turns about at the far end (<see cref="TaxiRoute.IsTurnAboutPoint"/>) rather than on the line.
/// </summary>
/// <param name="Out">The segments from the bar to <paramref name="ClearPoint"/>.</param>
/// <param name="Back">The same nodes back to the bar; empty when the aircraft has no room to turn about.</param>
/// <param name="ClearPoint">Where the way out ends.</param>
/// <param name="CutShortOf">The other runway's bar the way out was cut short of; null when none was, as it always is when it fits.</param>
/// <param name="Cost">What the search for the clear point flew.</param>
internal sealed record PullClearLeg(
    IReadOnlyList<TaxiRouteSegment> Out,
    IReadOnlyList<TaxiRouteSegment> Back,
    GroundNode ClearPoint,
    GroundNode? CutShortOf,
    PullClearCost Cost
)
{
    /// <summary>How much farther on (ft) each next place to turn about is looked for.</summary>
    private const double SearchStepFt = 5.0;

    /// <summary>
    /// How far (ft) past the ordinary clear point the search goes where no junction ends it, so it ends on a taxiway that runs out.
    /// </summary>
    private const double MaxSearchFt = 1000.0;

    /// <summary>
    /// How far (ft) past the clear point the aircraft may roll before its turn about starts: it gets there still rolling, and brakes to its
    /// pivot speed from there on. An aircraft that braked for the point in time starts to turn up to 8.3 ft past it; one farther on did not.
    /// </summary>
    internal const double RollPastFt = 10.0;

    /// <summary>
    /// The room (ft) kept behind the clear point besides the pivot radius: the aircraft may get there up to the navigator's arrival
    /// threshold, 1.8 ft, short of it, and the navigator refuses a turn about within the radius of the node behind.
    /// </summary>
    private const double ShortArrivalFt = 3.0;

    /// <summary>
    /// The most places the way out and back is flown for (<see cref="GroundNavigator.FlyPullClear"/>) before the type counts as not
    /// fitting: a taxi clearance waits for the answer.
    /// </summary>
    internal const int MaxPlacesFlown = 20;

    /// <summary>A node with more straight edges than a taxiway passing through it has is a junction.</summary>
    private const int ThroughNodeEdges = 2;

    /// <summary>Whether the aircraft has room to turn about past the bar, so there is a way back.</summary>
    public bool Fits => Back.Count > 0;

    /// <summary>The way out walked to one reach, where it ends, and the other runway's bar it was cut short of, if any.</summary>
    private sealed record Walk(List<TaxiRouteSegment> Segments, GroundNode End, GroundNode? CutShortOf);

    /// <summary>
    /// The leg past the bar <see cref="PullClearInput.ArrivedOn"/> ends at. It ends where the tail is
    /// <see cref="RunwayTailClearance.MarginFt"/> past the line, or as little farther on as gives the aircraft room to turn about
    /// (<see cref="MayBeTurnAboutSpot"/>) and lets it fly the whole way out and back as it should (<see cref="FliesOutAndBack"/>), short
    /// of the first junction past there. With no such place the leg does not fit, as it never does for a helicopter, which turns about
    /// without the jog the place is chosen for: the way out then ends at the ordinary clear point, cut short of another runway's bar if
    /// one is close, and there is no way back.
    /// </summary>
    internal static PullClearLeg Of(PullClearInput input)
    {
        double clearFt = RunwayTailClearance.PastBarFt(AircraftLength.ResolveFt(input.AircraftType));
        Walk ordinary = WalkOut(input, clearFt, input.Log);
        AircraftCategory category = AircraftCategorization.Categorize(input.AircraftType);
        TurnAboutFitResult fit = TurnAboutFit.Evaluate(input.AircraftType, category);
        if (!fit.Fits || (category == AircraftCategory.Helicopter))
        {
            return DoesNotFit(ordinary, new PullClearCost(0, 0));
        }

        if (RunwayLeft(input) is null)
        {
            input.Log.PullClearNoRunwayToJudgeBy(input.Callsign, input.Runway.ToString(), input.ArrivedOn.ToNodeId);
            return DoesNotFit(ordinary, new PullClearCost(0, 0));
        }

        return Search(input, ordinary, clearFt, fit.RadiusFt);
    }

    /// <summary>The runway the aircraft gets clear of, as the navigation data has it; null when it has none of that name there.</summary>
    internal static RunwayInfo? RunwayLeft(PullClearInput input) =>
        RunwayOccupancy.AirportRunways(input.Layout.AirportId).FirstOrDefault(runway => runway.Id.Overlaps(input.Runway));

    /// <summary>
    /// The leg to the first place from the ordinary clear point <paramref name="clearFt"/> past the bar on that a pivot of
    /// <paramref name="radiusFt"/> has room at and the aircraft can be flown out to and back from.
    /// </summary>
    private static PullClearLeg Search(PullClearInput input, Walk ordinary, double clearFt, double radiusFt)
    {
        var cost = new PullClearCost(0, 0);
        Walk walk = ordinary;
        double endFt = clearFt + MaxSearchFt;
        for (double reachFt = clearFt; (reachFt <= endFt) && MayTurnAboutOn(walk, ordinary); reachFt += SearchStepFt)
        {
            PullClearLeg leg = OutAndBack(walk, cost);
            if (MayBeTurnAboutSpot(input, leg, radiusFt) && MayRollPast(input, reachFt))
            {
                if (cost.Places == MaxPlacesFlown)
                {
                    break;
                }

                if (FliesOutAndBack(input, leg, ref cost))
                {
                    return leg with { Cost = cost };
                }
            }

            // A longer walk that runs into another runway's bar or out of taxiway says nothing about where the aircraft stops.
            walk = WalkOut(input, reachFt + SearchStepFt, NullLogger.Instance);
        }

        return DoesNotFit(ordinary, cost);
    }

    private static PullClearLeg DoesNotFit(Walk ordinary, PullClearCost cost) => new(ordinary.Segments, [], ordinary.End, ordinary.CutShortOf, cost);

    private static PullClearLeg OutAndBack(Walk walk, PullClearCost cost) =>
        new(walk.Segments, [.. walk.Segments.AsEnumerable().Reverse().Select(Reversed)], walk.End, null, cost);

    /// <summary>
    /// Whether the aircraft, flown from where it is, turns about at the end of <paramref name="leg"/> and holds clear at the bar
    /// (<see cref="GroundNavigator.FlyPullClear"/>). A cleared runway is not in the navigator's check of the hold line, so the turn made
    /// then must be the same way round as the one that was checked.
    /// </summary>
    private static bool FliesOutAndBack(PullClearInput input, PullClearLeg leg, ref PullClearCost cost)
    {
        PullClearRun held = GroundNavigator.FlyPullClear(input, leg, isCleared: false);
        cost = new PullClearCost(cost.Places + 1, cost.SubTicks + held.Track.Count);
        if (held.Outcome != PullClearOutcome.HoldsClear)
        {
            return false;
        }

        PullClearRun cleared = GroundNavigator.FlyPullClear(input, leg, isCleared: true);
        cost = cost with { SubTicks = cost.SubTicks + cleared.Track.Count };
        return TurnsTheSameWay(held, cleared);
    }

    /// <summary>
    /// Whether the aircraft turns about with the bar's hold cleared, <paramref name="cleared"/>, as it does uncleared, <paramref name="held"/>.
    /// </summary>
    internal static bool TurnsTheSameWay(PullClearRun held, PullClearRun cleared) =>
        (cleared.Outcome == PullClearOutcome.HoldsClear) && (cleared.TurnsRight == held.TurnsRight);

    /// <summary>
    /// A route of its own over this leg for one dry run, holding short at the bar on the way back unless <paramref name="isCleared"/>.
    /// It goes on over the bar, as a turn about can depend on the way the route bends after the first node back.
    /// </summary>
    internal TaxiRoute ScratchRoute(PullClearInput input, bool isCleared)
    {
        DirectionalEdge arrivedOn = input.ArrivedOn;
        var hold = new HoldShortPoint
        {
            NodeId = arrivedOn.ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = input.Runway.ToString(),
            IsCleared = isCleared,
        };
        TaxiRouteSegment overTheBar = Reversed(new TaxiRouteSegment { TaxiwayName = arrivedOn.Edge.TaxiwayName, Edge = arrivedOn });
        return Compose(input.Layout, input.Start.Lead, this, new TaxiRoute { Segments = [overTheBar], HoldShortPoints = [hold] });
    }

    /// <summary>
    /// The whole route: <paramref name="lead"/> up to the bar (empty when the aircraft's centre is past it), <paramref name="leg"/> out and
    /// back, then <paramref name="onward"/> from the bar (no segments when the route ends holding there). It takes over
    /// <paramref name="onward"/>'s hold shorts and sets which pass each binds on, so the bar holds the aircraft on the way back only. Their
    /// painted stops are the caller's to place on the route returned.
    /// </summary>
    /// <exception cref="ArgumentException">The leg does not fit, or a part does not meet the bar.</exception>
    internal static TaxiRoute Compose(AirportGroundLayout layout, IReadOnlyList<TaxiRouteSegment> lead, PullClearLeg leg, TaxiRoute onward)
    {
        if (!leg.Fits)
        {
            throw new ArgumentException("the leg has no way back to the bar", nameof(leg));
        }

        int barId = leg.Out[0].FromNodeId;
        if ((lead.Count > 0) && (lead[^1].ToNodeId != barId))
        {
            throw new ArgumentException($"the lead ends at node {lead[^1].ToNodeId}, not at the bar #{barId}", nameof(lead));
        }

        if ((onward.Segments.Count > 0) && (onward.Segments[0].FromNodeId != barId))
        {
            throw new ArgumentException($"the onward route starts at node {onward.Segments[0].FromNodeId}, not at the bar #{barId}", nameof(onward));
        }

        List<TaxiRouteSegment> toBar = [.. lead, .. leg.Out, .. leg.Back];
        var route = new TaxiRoute
        {
            Segments = [.. toBar, .. onward.Segments],
            HoldShortPoints = onward.HoldShortPoints,
            Warnings = onward.Warnings,
            ImpliedLanes = onward.ImpliedLanes,
            ClearanceTaxiways = onward.ClearanceTaxiways,
            MandatoryConnectorCount = onward.MandatoryConnectorCount,
            ClearOfRunwayEnd = onward.ClearOfRunwayEnd,
            DestinationParking = onward.DestinationParking,
            DestinationSpot = onward.DestinationSpot,
            DestinationParkingArea = onward.DestinationParkingArea,
            SpotLineUpPullFromSegment = onward.SpotLineUpPullFromSegment + toBar.Count,
        };
        route.StampExitPasses(layout);

        // A departure's hold is never stamped, as a departure holds whichever side it comes from; this one leaves the runway first.
        if (route.HoldOfNode(barId) is { Reason: HoldShortReason.DestinationRunway } departure)
        {
            departure.ExemptFromNodeId = lead.Count > 0 ? lead[^1].FromNodeId : barId;
        }

        return route;
    }

    private static double FeetBetween(LatLon point, GroundNode node) => GeoMath.DistanceNm(point, node.Position) * GeoMath.FeetPerNm;

    private static Walk WalkOut(PullClearInput input, double reachFt, ILogger log)
    {
        List<TaxiRouteSegment> segments = [];
        var tailWalk = new TailWalkInput(
            input.Layout,
            input.ArrivedOn,
            reachFt / GeoMath.FeetPerNm,
            AircraftLength.ResolveFt(input.AircraftType),
            input.Runway,
            null,
            null,
            input.Callsign,
            log
        );
        GroundNode? cutShortOf = TailWalk.Append(tailWalk, segments);
        return new Walk(segments, segments.Count > 0 ? segments[^1].Edge.ToNode : input.ArrivedOn.ToNode, cutShortOf);
    }

    /// <summary>
    /// Whether the search may look at the end of <paramref name="walk"/>: it was not cut short of another runway's bar, and it reaches no
    /// junction the walk to the ordinary clear point, <paramref name="ordinary"/>, did not.
    /// </summary>
    private static bool MayTurnAboutOn(Walk walk, Walk ordinary) =>
        (walk.CutShortOf is null)
        && !walk
            .Segments.Select(segment => segment.Edge.ToNode)
            .Any(node => IsJunction(node, ordinary) && !ordinary.Segments.Exists(segment => segment.ToNodeId == node.Id));

    /// <summary>
    /// Whether another taxiway meets, at <paramref name="node"/>, the one <paramref name="ordinary"/> ends on. The corner fillets of a
    /// junction leave the taxiway at nodes of their own before it, where nothing else meets it.
    /// </summary>
    private static bool IsJunction(GroundNode node, Walk ordinary)
    {
        if ((ordinary.Segments.FindLast(segment => segment.Edge.Edge is not GroundArc) is not { } last) || VirtualNode.IsVirtualNode(node))
        {
            return false;
        }

        List<IGroundEdge> straight = node.Edges.FindAll(edge => edge is not GroundArc);
        return (straight.Count > ThroughNodeEdges) || straight.Exists(edge => !edge.MatchesTaxiway(last.TaxiwayName));
    }

    /// <summary>
    /// Whether the aircraft may roll on past a clear point <paramref name="reachFt"/> from the bar with its nose still short of every other
    /// runway's bar (<see cref="LeavesRoomToRoll"/>).
    /// </summary>
    private static bool MayRollPast(PullClearInput input, double reachFt)
    {
        Walk farther = WalkOut(input, reachFt + RollPastFt, NullLogger.Instance);
        double? cutFt = (farther.CutShortOf is null) ? null : farther.Segments.Sum(segment => segment.Edge.DistanceNm) * GeoMath.FeetPerNm;
        return LeavesRoomToRoll(reachFt, cutFt);
    }

    /// <summary>
    /// Whether a clear point <paramref name="clearPointFt"/> past the bar lies at least <see cref="RollPastFt"/> before the point the way out
    /// is cut at so the nose stays short of another runway's bar, <paramref name="cutFt"/> past the bar; null when it is not cut.
    /// </summary>
    internal static bool LeavesRoomToRoll(double clearPointFt, double? cutFt) => (cutFt is null) || ((clearPointFt + RollPastFt) <= cutFt);

    /// <summary>
    /// Whether the aircraft may have room to turn about at the end of <paramref name="leg"/>, before it is flown: the end is inside a
    /// straight turn-about taxiway edge, more than the pivot radius <paramref name="radiusFt"/> and <see cref="ShortArrivalFt"/> from its
    /// node behind, and that radius and <see cref="RollPastFt"/> from its node ahead.
    /// </summary>
    private static bool MayBeTurnAboutSpot(PullClearInput input, PullClearLeg leg, double radiusFt)
    {
        LatLon end = leg.ClearPoint.Position;
        if (
            !VirtualNode.IsVirtualNode(leg.ClearPoint)
            || (input.Layout.FindOccupiedTaxiEdge(end) is not { IntermediatePoints.Count: 0 } edge)
            || !GroundNavigator.IsTurnAboutTaxiway(edge, input.Layout)
        )
        {
            return false;
        }

        int behindId = leg.Back[0].ToNodeId;
        return edge.HasNode(behindId)
            && edge.Nodes.All(node => FeetBetween(end, node) > (radiusFt + (node.Id == behindId ? ShortArrivalFt : RollPastFt)));
    }

    /// <summary><paramref name="segment"/> driven the other way, a leg with a virtual end made anew from its ends.</summary>
    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment)
    {
        (GroundNode from, GroundNode to) = (segment.Edge.ToNode, segment.Edge.FromNode);
        return VirtualNode.IsVirtualEdge(segment.Edge.Edge)
            ? VirtualNode.CreateSegment(from, to, segment.TaxiwayName)
            : new TaxiRouteSegment { TaxiwayName = segment.TaxiwayName, Edge = segment.Edge.Edge.Directed(from, to) };
    }
}

internal static partial class PullClearLegLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[PullClear] {Callsign}: no runway {Runway} in the navigation data to judge the line at #{Bar} by; no place to turn about"
    )]
    internal static partial void PullClearNoRunwayToJudgeBy(this ILogger logger, string callsign, string runway, int bar);
}

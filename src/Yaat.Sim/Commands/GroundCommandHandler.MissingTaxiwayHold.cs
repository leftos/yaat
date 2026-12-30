using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

/// <summary>
/// Where a route that needs a taxiway X the clearance does not name is held: before X is first driven. A turn back that
/// the clearance has not cleared, by naming the taxiway the aircraft stands on, refuses the TAXI naming X instead.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>The widest off the aircraft's nose a route's first node or first segment may lie before it turns the aircraft back.</summary>
    private const double TurnBackDeg = 90.0;

    /// <summary>How far off a node of a taxiway may be for a TAXI to start there instead of at the nearest node, feet.</summary>
    private const double TaxiwayAnchorMaxFt = 100.0;

    /// <summary>
    /// What the clearance's missing taxiways leave the TAXI with: <paramref name="Held"/>, a route held short of the
    /// taxiway the route needs, or <paramref name="Refusal"/>, the reason naming that taxiway when no route is left or the one
    /// resolved turns the aircraft back.
    /// </summary>
    private sealed record MissingTaxiwayFallback(TaxiRoute? Held, string? Refusal)
    {
        /// <summary>The route the TAXI is left with: none when refused, else the held one, else <paramref name="resolved"/>.</summary>
        public TaxiRoute? AppliedTo(TaxiRoute? resolved) => Refusal is null ? Held ?? resolved : null;
    }

    /// <summary>
    /// The recoveries for a clearance whose taxiways do not join up, run after every other one. First the start: when it does not reach the
    /// clearance's first taxiway through the taxiways cleared (N9225L <c>TAXI D @NEW1</c> from the E exit needs C), the aircraft holds short of the
    /// missing link on the taxiway it occupies, or the refusal names that link: with no route at all, or one that turns back to reach the taxiway the
    /// clearance names first. Then the end (OAK <c>RWY 28R TAXI F C HS 33</c> from OLD1): the named route does not reach its destination — a runway
    /// route that resolved without reaching its runway counts — but one more movement-area taxiway would, so the route is taxied as issued and held
    /// short of it. A start that never reaches the first taxiway is refused rather than held at the end: that hold would drive the missing link
    /// silently. A route that ends at the hold short of a taxiway the clearance names (<paramref name="endsAtTargetHold"/>, OAK <c>TAXI D C HS E RWY
    /// 28R</c>) ends where the controller put it and gets no end recovery.
    /// </summary>
    private static MissingTaxiwayFallback ApplyMissingTaxiwayFallbacks(
        StartLinkInputs inputs,
        TaxiRoute? route,
        bool endsAtTargetHold,
        Func<TaxiCommand, TaxiRoute?> resolve
    )
    {
        if (CheckStartReachesFirstCleared(inputs, route, resolve) is { } link)
        {
            LogStartLinkOutcome(inputs, link, route);
            if ((link.Held is not null) || (route is null) || link.RouteTurnsBack)
            {
                return new MissingTaxiwayFallback(link.Held, link.Held is null ? link.Refusal : null);
            }
        }

        bool shortOfDestination = (route is null) || (!endsAtTargetHold && IsRunwayRouteShortOfItsRunway(route, inputs.Taxi));
        MissingTaxiwayFallback end = shortOfDestination ? TryHoldShortOfMissingTaxiway(inputs, resolve) : new MissingTaxiwayFallback(null, null);
        return route is null ? end : end with { Refusal = null };
    }

    /// <summary>
    /// Where a clearance is resolved from again: <paramref name="Node"/>, on <paramref name="OccupiedTaxiway"/>, in place of
    /// <paramref name="Replaced"/>, which is not; <paramref name="Along"/>, the edge the aircraft stands mid-way along when the node is
    /// one of its ends, so that a way back over it is judged as a turn about.
    /// </summary>
    private sealed record SecondTaxiStart(GroundNode Replaced, GroundNode Node, string OccupiedTaxiway, GroundEdge? Along);

    /// <summary>
    /// The start on the taxiway the aircraft occupies that the clearance is resolved from again, when <paramref name="fallback"/> refuses
    /// or holds it before its first taxiway from a start that does not lie on the occupied one; else null. Where two taxiways run side
    /// by side the nearest node can be the neighbour's (OAK's D beside C), and the way from there needs a taxiway the way ahead does
    /// not. A rollout keeps its start: it is planned from the exit, not from where the aircraft is.
    /// </summary>
    private static SecondTaxiStart? SecondStartFor(AircraftState aircraft, StartLinkInputs link, MissingTaxiwayFallback fallback)
    {
        if (
            (link.OccupiedTaxiway is not { } occupied)
            || !RunwayTaxiStart.Of(aircraft).FromCenterline
            || link.StartNode.Edges.Any(e => e.MatchesTaxiway(occupied))
            || !StopsBeforeFirstCleared(link, fallback)
        )
        {
            return null;
        }

        GroundNode? node = NodeAheadOnTaxiway(link, occupied) ?? link.Layout.FindNearestNodeOnTaxiway(link.Position, occupied, TaxiwayAnchorMaxFt);
        return node is null ? null : new SecondTaxiStart(link.StartNode, node, occupied, MidwayAlongTo(link, node));
    }

    /// <summary>
    /// The straight taxi edge ending at <paramref name="end"/> that the aircraft stands on, away from both its ends; else null. Unlike
    /// <see cref="AirportGroundLayout.FindMidEdgeTaxiStart"/> a node of a neighbouring taxiway close by does not count: that node is
    /// why the clearance is resolved again.
    /// </summary>
    private static GroundEdge? MidwayAlongTo(StartLinkInputs link, GroundNode end) =>
        (link.Layout.FindOccupiedTaxiEdge(link.Position) is { } edge)
        && edge.Nodes.Contains(end)
        && edge.Nodes.All(n => GeoMath.DistanceNm(link.Position, n.Position) * GeoMath.FeetPerNm > AirportGroundLayout.AtNodeToleranceFt)
            ? edge
            : null;

    /// <summary>The level a failed resolution logs at: Debug when a second start's answer replaces it.</summary>
    private static LogLevel FailureLevelOf(TaxiResolveInputs inputs, SecondTaxiStart? secondStart) =>
        secondStart is null ? inputs.FailureLogLevel : LogLevel.Debug;

    /// <summary>
    /// Whether the clearance's very first taxiway is still ahead and <paramref name="fallback"/> refuses the TAXI or holds it before that
    /// taxiway is driven.
    /// </summary>
    private static bool StopsBeforeFirstCleared(StartLinkInputs link, MissingTaxiwayFallback fallback)
    {
        if (FirstClearedTaxiwayAhead(link.Layout, link.StartNode, link.Requested, link.OccupiedTaxiway) != 0)
        {
            return false;
        }

        return (fallback.Refusal is not null)
            || ((fallback.Held is { } held) && !held.Segments.Exists(s => s.Edge.Edge.MatchesTaxiway(link.Requested.Path[0])));
    }

    /// <summary>The nearer end ahead of the aircraft of the edge of <paramref name="taxiway"/> it stands along, or null.</summary>
    private static GroundNode? NodeAheadOnTaxiway(StartLinkInputs link, string taxiway) =>
        (link.Layout.FindNearestTaxiEdge(link.Position) is { } along) && along.Edge.MatchesTaxiway(taxiway)
            ? along.Edge.Nodes.Where(n => !IsBehind(link, n)).MinBy(n => GeoMath.DistanceNm(link.Position, n.Position))
            : null;

    /// <summary>Whether <paramref name="node"/> lies more than <see cref="TurnBackDeg"/> off the aircraft's nose.</summary>
    private static bool IsBehind(StartLinkInputs link, GroundNode node) =>
        GeoMath.AbsBearingDifference(link.Heading.Degrees, GeoMath.BearingTo(link.Position, node.Position)) > TurnBackDeg;

    /// <summary>
    /// The clearance with <paramref name="missing"/> appended, when that reaches the destination and can be held short of
    /// <paramref name="missing"/>. A route that needs it on the way to the last cleared taxiway is held before it is first
    /// driven, and is no candidate when that turns the aircraft back uncleared (<see cref="HeldTurnsBack"/>); any other is held at the first node on
    /// it once the last cleared taxiway is reached.
    /// </summary>
    private static (MissingTaxiwayCandidate? Candidate, bool TurnsBack) EvaluateMissingTaxiway(
        StartLinkInputs inputs,
        MissingTaxiwayTarget target,
        string missing,
        Func<TaxiCommand, TaxiRoute?> resolve
    )
    {
        if (CompleteThrough(target, missing, resolve) is not { } complete)
        {
            return (null, false);
        }

        int reached = complete.Segments.FindIndex(s => s.Edge.Edge.MatchesTaxiway(target.LastCleared));
        if (reached < 0)
        {
            return (null, false);
        }

        bool neededFirst = complete.Segments.Take(reached).Any(s => (s.Edge.Edge is not GroundArc) && s.Edge.Edge.MatchesTaxiway(missing));
        var cut = new TaxiwayCut(missing, MissingTaxiwayWarning(target.Taxi, missing), EndsNoDestinationRoute: false);
        TaxiRoute? held = HoldShortBeforeTaxiway(complete, inputs.Layout, neededFirst ? 0 : reached, cut);
        if (held is null)
        {
            return (null, false);
        }

        return neededFirst && HeldTurnsBack(inputs, held)
            ? (null, true)
            : (new MissingTaxiwayCandidate(missing, complete, held, DestinationEntryToThresholdNm(inputs.Layout, complete, target.Threshold)), false);
    }

    /// <summary>The route of the clearance with <paramref name="missing"/> appended, when it reaches the destination; else null.</summary>
    private static TaxiRoute? CompleteThrough(MissingTaxiwayTarget target, string missing, Func<TaxiCommand, TaxiRoute?> resolve)
    {
        TaxiCommand taxi = target.Taxi;
        TaxiCommand augmented = taxi with { Path = [.. taxi.Path, missing], PathTurnHints = taxi.PathTurnHints is { } h ? [.. h, null] : null };
        TaxiRoute? complete = resolve(augmented);
        return (complete is not null) && ReachesDestination(complete, taxi, target.DestinationNode) ? complete : null;
    }

    /// <summary>
    /// Whether <paramref name="held"/>, a route held short of a taxiway the clearance does not name, turns the aircraft back
    /// without a clearance to. False for an aircraft that occupies no taxiway: one on a stand has no way ahead to keep. False too when
    /// the clearance as given names the occupied taxiway first: that clears turning round on it.
    /// </summary>
    private static bool HeldTurnsBack(StartLinkInputs inputs, TaxiRoute held) =>
        (inputs.OccupiedTaxiway is { } occupied)
        && !string.Equals(inputs.Requested.Path.FirstOrDefault(), occupied, StringComparison.OrdinalIgnoreCase)
        && TurnsBack(inputs, held.Segments, held.Segments.Count - 1);

    /// <summary>
    /// Whether <paramref name="segments"/> up to <paramref name="lastIndex"/> turn the aircraft back: they start at a node behind it
    /// (<see cref="StartsBehind"/>), start off behind it, or reverse on the way.
    /// </summary>
    private static bool TurnsBack(StartLinkInputs inputs, List<TaxiRouteSegment> segments, int lastIndex) =>
        StartsBehind(inputs, segments[0].Edge.FromNode)
        || (GeoMath.AbsBearingDifference(inputs.Heading.Degrees, segments[0].Edge.DepartureBearing) > TurnBackDeg)
        || (ReversalUpTo(segments, lastIndex) is not null);

    /// <summary>
    /// Whether the aircraft turns back to get to <paramref name="start"/>, whatever way the route leaves it. Within
    /// <see cref="AirportGroundLayout.AtNodeToleranceFt"/> it stands at the node, and the bearing to it says nothing.
    /// </summary>
    private static bool StartsBehind(StartLinkInputs inputs, GroundNode start) =>
        (GeoMath.DistanceNm(inputs.Position, start.Position) * GeoMath.FeetPerNm > AirportGroundLayout.AtNodeToleranceFt) && IsBehind(inputs, start);

    /// <summary>
    /// Whether <paramref name="route"/> turns the aircraft back before it reaches <paramref name="first"/>, the first cleared
    /// taxiway. False without a route, and for an aircraft that occupies no taxiway: one on a stand has no way ahead to keep.
    /// Asked only when that taxiway is the clearance's first token: naming the occupied one first clears the turn round.
    /// </summary>
    private static bool ReachesByTurningBack(StartLinkInputs inputs, TaxiRoute? route, string first)
    {
        if ((route is null) || (inputs.OccupiedTaxiway is null))
        {
            return false;
        }

        int reached = route.Segments.FindIndex(s => s.Edge.Edge.MatchesTaxiway(first));
        int leg = reached < 0 ? route.Segments.Count : reached;
        return (leg > 0) && TurnsBack(inputs, route.Segments, leg - 1);
    }

    /// <summary>
    /// The refusal of a TAXI that needs <paramref name="missing"/> and could hold short of it only by turning back. It names
    /// the first cleared taxiway ahead, or the destination when the aircraft reaches that one without
    /// <paramref name="missing"/> (OAK <c>TAXI F RWY 28R</c> from D: F lies straight over 15/33, and 28R needs C past it) or is
    /// already on every cleared one.
    /// </summary>
    private static string TurnBackRefusal(StartLinkInputs inputs, string missing)
    {
        int ahead = FirstClearedTaxiwayAhead(inputs.Layout, inputs.StartNode, inputs.Taxi, inputs.OccupiedTaxiway);
        return (ahead < 0) || MeetsFirstCleared(inputs, ahead)
            ? MissingLinkRefusal(DestinationWords(inputs.Taxi), null, missing)
            : MissingLinkRefusal(inputs.Taxi.Path[ahead], inputs.OccupiedTaxiway, missing);
    }

    /// <summary>
    /// Whether the cleared taxiway at <paramref name="ahead"/> meets the taxiway the aircraft occupies, or a cleared one it is
    /// already on, at a junction or straight over a runway.
    /// </summary>
    private static bool MeetsFirstCleared(StartLinkInputs inputs, int ahead)
    {
        IEnumerable<string> cleared = inputs.Taxi.Path.Take(ahead);
        IEnumerable<string> stoodOn = inputs.OccupiedTaxiway is { } occupied ? cleared.Append(occupied) : cleared;
        return stoodOn.Any(name => Meets(inputs.Layout, name, inputs.Taxi.Path[ahead]));
    }

    /// <summary>
    /// <c>Unable, route to F from D needs K, not in clearance</c>, without <c>from D</c> when <paramref name="occupied"/> is null.
    /// </summary>
    private static string MissingLinkRefusal(string toward, string? occupied, string missing) =>
        occupied is null
            ? $"Unable, route to {toward} needs {missing}, not in clearance"
            : $"Unable, route to {toward} from {occupied} needs {missing}, not in clearance";

    /// <summary>
    /// A clearance's destination as the command writes it (<c>RWY 28R</c>, <c>@D1</c>, <c>$9</c>); its last taxiway when it has none.
    /// </summary>
    private static string DestinationWords(TaxiCommand taxi) =>
        taxi.DestinationRunway is { } rwy ? $"RWY {RunwayIdentifier.ToDisplayDesignator(rwy)}"
        : taxi.DestinationParking is { } parking ? $"@{parking}"
        : taxi.DestinationSpot is { } spot ? $"${spot}"
        : taxi.Path.LastOrDefault(t => !t.StartsWith('#')) ?? "the destination";
}

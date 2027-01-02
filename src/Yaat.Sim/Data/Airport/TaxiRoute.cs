using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// A resolved taxi route: an ordered sequence of segments with hold-short points.
/// </summary>
public sealed partial class TaxiRoute
{
    public required List<TaxiRouteSegment> Segments { get; init; }
    public required List<HoldShortPoint> HoldShortPoints { get; init; }
    public List<string> Warnings { get; init; } = [];

    /// <summary>
    /// The one-way lanes the resolver implied into the route, uncleared, as the way to a gate or spot (SFO <c>TAXI T A @B2</c>
    /// enters the Terminal 1 ramp on M1). The readback names them, and they are not warned as taxiways outside the route
    /// issued: the route carries its own <c>M1 not in clearance</c> note (<see cref="Pathfinding.RouteMaterialiser.NotInClearanceWarning"/>).
    /// Read when the TAXI is issued; not snapshotted, like <see cref="Warnings"/>.
    /// </summary>
    public List<string> ImpliedLanes { get; init; } = [];

    /// <summary>
    /// The taxiways the TAXI clearance named, in clearance order: a <c>CROSS</c> or <c>RES</c> continuation readback names
    /// these and the <see cref="ImpliedLanes"/>, as the TAXI readback did, and not an unnamed connector the route drives. Null
    /// when unknown (a synthetic route, a TAXIAUTO, a route restored from a snapshot written without it): every leg is read.
    /// Empty when the clearance named none. Snapshotted, and carried by every copy of the route.
    /// </summary>
    public List<string>? ClearanceTaxiways { get; set; }

    /// <summary>
    /// Number of mandatory connector insertions the resolver had to bridge between cleared taxiways
    /// that shared no direct junction (the "X and Y do not connect directly — taxi via Z" case). A
    /// route that honors the clearance without any blind detour has 0; used by
    /// <see cref="Pathfinding.SegmentExpander.Run"/> to prefer a clearance-honoring variant (e.g. one
    /// threaded through a curated connector) over a shorter route that had to blind-detour.
    /// </summary>
    public int MandatoryConnectorCount { get; init; }

    /// <summary>
    /// The bare crossing this route ends clear of, past the crossed runway's far bar (null when it ends no such way): the TAXI
    /// handler reads it to say in the readback whether the aircraft holds short of that runway or crosses it. Read when the
    /// TAXI is issued; not snapshotted, like <see cref="Warnings"/>.
    /// </summary>
    public Pathfinding.ClearOfRunwayEnd? ClearOfRunwayEnd { get; init; }

    /// <summary>Parking destination name (@ prefix), if any.</summary>
    public string? DestinationParking { get; init; }

    /// <summary>Spot destination name ($ prefix), if any.</summary>
    public string? DestinationSpot { get; init; }

    /// <summary>
    /// The parking area the aircraft was cleared to (<c>@GATE</c> through a flight-plan remark) when every stand in it that
    /// fits the type was taken: the route ends at the area's ramp edge, clear of the taxiway, and holds no stand
    /// (<see cref="DestinationParking"/> is null). Snapshotted, and carried beside <see cref="DestinationParking"/> by every
    /// copy of the route.
    /// </summary>
    public string? DestinationParkingArea { get; init; }

    /// <summary>
    /// For a spot line-up (<see cref="RampLaneReposition.TryPlanSpotLineUp"/>), the index of the first segment on the
    /// spot's lane: from there the taxi holds the slow pull speed up the lane onto the spot
    /// (<see cref="Phases.Ground.TaxiingPhase.SpotLineUpPullSpeedKts"/>). Null on every other route.
    /// </summary>
    public int? SpotLineUpPullFromSegment { get; init; }

    /// <summary>
    /// How the clearance turns the aircraft about on the taxiway it stood mid-way along, toward that edge's node behind it
    /// (<see cref="TurnAboutTargetNodeId"/>). Set by the TAXI handler on the route it assigns, and cleared to
    /// <see cref="TaxiTurnAboutShape.None"/> by <see cref="Phases.Ground.TaxiingPhase"/> once a
    /// <see cref="TaxiTurnAboutShape.FromFarEnd"/> turn about with no leg back to its target (segment 0 starts on the
    /// target) reaches that target; <see cref="TaxiTurnAboutShape.None"/> on every other route.
    /// </summary>
    public TaxiTurnAboutShape TurnAboutShape { get; set; }

    /// <summary>
    /// The far node of the edge the aircraft stood mid-way along, which the turn about (<see cref="TurnAboutShape"/>) turns
    /// it toward, for either shape; null on a route without a turn about. Set by the TAXI handler with the shape, and
    /// cleared to null with it by <see cref="Phases.Ground.TaxiingPhase"/> when a no-leg far-end turn about reaches it.
    /// </summary>
    public int? TurnAboutTargetNodeId { get; set; }

    /// <summary>
    /// The shape of the turn about this route starts with (<see cref="TurnAboutShape"/>) while the aircraft has yet to finish
    /// it: it is still on segment 0, and the shape has not been cleared at its target (a far-end turn about with no leg back
    /// ends when the aircraft reaches the target, still on segment 0). <see cref="TaxiTurnAboutShape.None"/> once either
    /// happens, and on every route without one.
    /// </summary>
    public TaxiTurnAboutShape PendingTurnAboutShape =>
        ((CurrentSegmentIndex == 0) && (Segments.Count > 0)) ? TurnAboutShape : TaxiTurnAboutShape.None;

    public double TotalDistanceNm => Segments.Sum(s => s.Edge.DistanceNm);

    /// <summary>The whole route's length in feet — the unit every ground-distance rule in the taxi stack is written in.</summary>
    public double TotalDistanceFt => TotalDistanceNm * GeoMath.FeetPerNm;

    /// <summary>
    /// Length in feet of the first <paramref name="segmentCount"/> segments — how far along the route the node
    /// that segment count ends at lies. <c>0</c> is the route's start node, <see cref="Segments"/>.Count its end.
    /// </summary>
    public double PrefixDistanceFt(int segmentCount) => Segments.Take(segmentCount).Sum(s => s.Edge.DistanceNm) * GeoMath.FeetPerNm;

    /// <summary>
    /// How far (ft) an aircraft at <paramref name="position"/> has to go along the route to the node the first
    /// <paramref name="segmentCount"/> segments end at: the segment in progress (<see cref="CurrentSegmentIndex"/>, or segment 0
    /// before the route starts) measured straight from the position to its end node, then each later segment up to that count by
    /// its length. The in-progress leg is measured straight rather than along the navigator's primitive, which publishes no
    /// remaining distance, so on a fillet it reads the chord, a little short of the arc. The route must have a segment in progress.
    /// </summary>
    public double RemainingDistanceFt(LatLon position, int segmentCount)
    {
        int current = Math.Max(0, CurrentSegmentIndex);
        double inProgressFt = GeoMath.DistanceNm(position, Segments[current].Edge.ToNode.Position) * GeoMath.FeetPerNm;
        return inProgressFt + PrefixDistanceFt(segmentCount) - PrefixDistanceFt(current + 1);
    }

    /// <summary>
    /// The cleared taxiways in order for operator-facing display. Junction/membership arcs
    /// (<c>"D - RAMP"</c>) are transitions between taxiways, not a leg of one, so they never appear as
    /// a named part of the route, and ramp pavement is dropped: a route out of a stand through the
    /// RAMP↔D corner and on down D, C, B reads <c>"D C B"</c>. A route that ends holding short of a taxiway it does not
    /// drive (<see cref="EndHoldTaxiway"/>) names that hold last: OAK <c>TAXI S HS B</c> reads <c>"S HS B"</c>, so the
    /// client's Ground View preview ends at the hold short. Drives the Aircraft List Info column and the DTO TaxiRoute field.
    /// </summary>
    public string FormatTaxiwaySequence()
    {
        List<string> taxiways = [.. TaxiwaySequence([], null).Select(t => t.Display)];
        if (EndHoldTaxiway(taxiways) is { } hold)
        {
            taxiways.Add($"HS {hold}");
        }

        return string.Join(" ", taxiways);
    }

    /// <summary>
    /// The taxiway the route ends holding short of without driving it: an uncleared route-incomplete or explicit hold at the
    /// route's last node whose target is a taxiway outside <paramref name="drivenTaxiways"/>. Null when the route ends any
    /// other way, a runway bar included.
    /// </summary>
    private string? EndHoldTaxiway(List<string> drivenTaxiways)
    {
        if ((Segments.Count == 0) || (Segments[^1].Edge.ToNode.Type == GroundNodeType.RunwayHoldShort))
        {
            return null;
        }

        int endNodeId = Segments[^1].ToNodeId;
        HoldShortPoint? hold = HoldShortPoints.LastOrDefault(h =>
            (h.NodeId == endNodeId)
            && !h.IsCleared
            && (h.Reason is HoldShortReason.RouteIncomplete or HoldShortReason.ExplicitHoldShort)
            && !string.IsNullOrEmpty(h.TargetName)
        );
        string? target = hold?.TargetName;
        return (target is null) || drivenTaxiways.Contains(target, StringComparer.OrdinalIgnoreCase) ? null : target;
    }

    /// <summary>
    /// The cleared taxiways in order, from the shared <see cref="TaxiRouteFormatter.TaxiwayLegs"/>
    /// walk — composite junction labels (<c>"C - E"</c>) decomposed to the taxiway actually being
    /// followed, ramp edges dropped. A runway taxied along is rewritten to its operator-facing end.
    /// </summary>
    private List<(string Display, bool IsRunway)> TaxiwaySequence(IReadOnlyCollection<string> clearedRunways, string? standingRunway)
    {
        var taxiways = new List<(string, bool)>();
        List<TaxiRouteFormatter.TaxiwayLeg> legs = TaxiRouteFormatter.TaxiwayLegs(this);
        int lead = TaxiRouteFormatter.IsUnsaidStandingRunwayLead(legs, clearedRunways, standingRunway) ? 1 : 0;
        foreach (TaxiRouteFormatter.TaxiwayLeg leg in legs.Skip(lead))
        {
            taxiways.Add(leg.IsRunway ? (RunwayDisplay(leg.Segment, clearedRunways), true) : (leg.Name, false));
        }

        return taxiways;
    }

    /// <summary>
    /// Operator-facing token for a runway taxied ALONG. The segment carries the internal combined
    /// centerline name (<c>"RWY28R/10L"</c>); show the single FAA end the controller cleared (matched
    /// from <paramref name="clearedRunways"/> — the command path) de-padded to <c>"28R"</c>. With no
    /// command context — a snapshot, the Aircraft List, or a drawn route whose path is all node
    /// references — name the end the aircraft is travelling toward instead.
    /// </summary>
    private static string RunwayDisplay(TaxiRouteSegment seg, IReadOnlyCollection<string> clearedRunways)
    {
        foreach (string designator in clearedRunways)
        {
            if (seg.Edge.Edge.MatchesRunway(designator))
            {
                return RunwayIdentifier.ToDisplayDesignator(designator);
            }
        }

        string name = TaxiRouteFormatter.RunwayCenterlineName(seg.TaxiwayName);
        if (!name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        var id = RunwayIdentifier.Parse(name[3..]);
        return RunwayIdentifier.ToDisplayDesignator(EndTravelledToward(seg, id));
    }

    /// <summary>
    /// Which end of a runway the aircraft is taxiing toward. Designators are magnetic and the two ends
    /// are reciprocal, so comparing them against the segment's true bearing is safe — magnetic
    /// variation never approaches the 90° needed to flip the choice. Falls back to
    /// <see cref="RunwayIdentifier.End1"/> when a designator carries no leading number.
    /// </summary>
    private static string EndTravelledToward(TaxiRouteSegment seg, RunwayIdentifier id)
    {
        double travelBearing = GeoMath.BearingTo(seg.Edge.FromNode.Position, seg.Edge.ToNode.Position);
        double? end1 = RunwayIdentifier.DesignatorHeadingDeg(id.End1);
        double? end2 = RunwayIdentifier.DesignatorHeadingDeg(id.End2);
        if ((end1 is null) || (end2 is null))
        {
            return id.End1;
        }

        return
            Math.Abs(GeoMath.SignedBearingDifference(end1.Value, travelBearing))
            <= Math.Abs(GeoMath.SignedBearingDifference(end2.Value, travelBearing))
            ? id.End1
            : id.End2;
    }

    /// <summary>
    /// Returns a shallow copy of this route truncated to end at the segment whose
    /// ToNodeId matches <paramref name="nodeId"/>, past a pass that only leaves a runway over a bar there
    /// (<see cref="IsExitPass"/>). If no such segment is found, returns this route. A spot line-up's
    /// pull (<see cref="SpotLineUpPullFromSegment"/>) survives when its first segment is kept. A hold-short on the route's
    /// own start node survives too, in whatever cleared state it carries: an aircraft standing at a runway bar holds there
    /// with no segment ending at it, as <see cref="Pathfinding.RouteMaterialiser"/>'s cut of the last required stop keeps it.
    /// </summary>
    public TaxiRoute TruncateAt(int nodeId)
    {
        for (int i = 0; i < Segments.Count; i++)
        {
            if ((Segments[i].ToNodeId == nodeId) && !IsExitPass(i))
            {
                int startNodeId = Segments[0].FromNodeId;
                return new TaxiRoute
                {
                    Segments = [.. Segments.Take(i + 1)],
                    HoldShortPoints =
                    [
                        .. HoldShortPoints.Where(hs => (hs.NodeId == startNodeId) || Segments.Take(i + 1).Any(s => s.ToNodeId == hs.NodeId)),
                    ],
                    Warnings = Warnings,
                    ImpliedLanes = ImpliedLanes,
                    ClearanceTaxiways = ClearanceTaxiways,
                    SpotLineUpPullFromSegment = SpotLineUpPullFromSegment <= i ? SpotLineUpPullFromSegment : null,
                    TurnAboutShape = TurnAboutShape,
                    TurnAboutTargetNodeId = TurnAboutTargetNodeId,
                };
            }
        }

        return this;
    }

    /// <summary>Current segment index being traversed.</summary>
    public int CurrentSegmentIndex { get; set; }

    public TaxiRouteSegment? CurrentSegment =>
        CurrentSegmentIndex >= 0 && CurrentSegmentIndex < Segments.Count ? Segments[CurrentSegmentIndex] : null;

    public bool IsComplete => CurrentSegmentIndex >= Segments.Count;

    /// <summary>
    /// The first hold short still ahead of the aircraft and not cleared, in the order the route reaches them rather than the
    /// order <see cref="HoldShortPoints"/> lists them: a hold short added while taxiing is appended to the list. A bar is ahead
    /// when a segment from <see cref="CurrentSegmentIndex"/> on ends at its node, a pass that only leaves the runway over it left out
    /// (<see cref="BindingSegmentIndexAhead"/>). "Next" is route order from the current segment by design: a bar behind the aircraft is
    /// never next, whatever its cleared state. Null when there is none.
    /// </summary>
    public HoldShortPoint? NextUnclearedHoldShortAhead() => FirstHoldShortAhead(skipCleared: true);

    /// <summary>
    /// The first hold short still ahead of the aircraft, cleared or not, in route order as <see cref="NextUnclearedHoldShortAhead"/>
    /// orders them. Null when there is none.
    /// </summary>
    public HoldShortPoint? NextHoldShortAhead() => FirstHoldShortAhead(skipCleared: false);

    private HoldShortPoint? FirstHoldShortAhead(bool skipCleared)
    {
        HoldShortPoint? next = null;
        int nextIndex = int.MaxValue;
        foreach (HoldShortPoint hs in HoldShortPoints)
        {
            if (skipCleared && hs.IsCleared)
            {
                continue;
            }

            int index = BindingSegmentIndexAhead(hs);
            if (index < nextIndex)
            {
                next = hs;
                nextIndex = index;
            }
        }

        return next;
    }

    /// <summary>
    /// True while the route is still being taxied and its next uncleared hold short ahead
    /// (<see cref="NextUnclearedHoldShortAhead"/>) is taxiway-class (<see cref="IsTaxiwayClassHoldShort"/>): the bar a bare
    /// <c>RES</c> pre-clears.
    /// </summary>
    public bool HasTaxiwayHoldShortAhead() => !IsComplete && (NextUnclearedHoldShortAhead() is { } next) && IsTaxiwayClassHoldShort(next);

    /// <summary>
    /// Whether <paramref name="holdShort"/> is a controller's explicit hold short that protects no runway: a taxiway or a spot
    /// (<c>HS B</c>, <c>HS $17</c>). A runway crossing, the destination runway, an explicit runway hold short (<c>HS 28R</c>)
    /// and the bar ending an incomplete route are not.
    /// </summary>
    public static bool IsTaxiwayClassHoldShort(HoldShortPoint holdShort) =>
        (holdShort.Reason == HoldShortReason.ExplicitHoldShort) && !HoldingShortPhase.ProtectsRunway(holdShort);

    /// <summary>
    /// The index of the first segment from <see cref="CurrentSegmentIndex"/> on that ends at <paramref name="nodeId"/>, or
    /// <see cref="int.MaxValue"/> when none does — a bar already passed, or one on no segment of the route.
    /// </summary>
    public int SegmentIndexAhead(int nodeId)
    {
        for (int i = Math.Max(0, CurrentSegmentIndex); i < Segments.Count; i++)
        {
            if (Segments[i].ToNodeId == nodeId)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    /// <summary>How close (ft) a bar's stop must lie to a segment's chord to count as on that segment.</summary>
    private const double StopOnChordToleranceFt = 3.0;

    /// <summary>
    /// How much closer (ft) a stop must lie to a segment further back from the bar to be read on it instead: collinear legs
    /// of a doubled-back route tie to float noise. A stop within the margin of a bend node is read at the bend, an error
    /// bounded by the margin.
    /// </summary>
    private const double StopOnChordTieMarginFt = 0.5;

    /// <summary>Slack (nm, ~1 ft) when deciding whether a bar's stop lies on the segment that ends at its node.</summary>
    private const double StopOnSegmentToleranceNm = 1.0 / GeoMath.FeetPerNm;

    /// <summary>
    /// How far (nm, along the route) <paramref name="holdShort"/>'s stop sits back from the node it protects, the far end of
    /// segment <paramref name="barSegmentIndex"/>. A painted stop is placed on the route's own geometry — the chord between
    /// a straight segment's nodes, the curve of a fillet arc — possibly several segments back, so the walk goes backward
    /// from the bar's segment to the segment the stop lies on; whole segments count at their own length (an arc's arc
    /// length), the one the stop lies on pro rata. A segment is read on whichever of its chord and its arc the stop lies
    /// closer to, and on the arc the stop's distance to the
    /// segment's end is measured along the arc (<see cref="GroundArc.Locate"/>). The stop is kept on the stretch of route
    /// ahead of the aircraft and nearest the bar: the walk first goes back only to the segment in progress, and reaches
    /// the segments behind it only when no segment ahead carries the stop, so a route that doubles back over its stop reads
    /// it on the leg that drives into the bar. A stop on no segment counts its straight-line distance to the node. Zero
    /// when the bar has no stop position.
    /// </summary>
    /// <param name="barSegmentIndex">Index of the segment whose far node is the bar's node.</param>
    /// <param name="holdShort">The bar.</param>
    /// <returns>The setback in nautical miles.</returns>
    internal double HoldShortSetbackNm(int barSegmentIndex, HoldShortPoint holdShort) =>
        HoldShortSetbackNm(barSegmentIndex, Math.Max(0, CurrentSegmentIndex), holdShort);

    /// <summary>
    /// Every input <see cref="HoldShortSetbackNm(int, int, HoldShortPoint)"/> reads: the two segment indices, the bar's stop and
    /// the segment count (a crossing appended to the route changes it), so a memo entry never outlives what it was walked from.
    /// </summary>
    private readonly record struct SetbackKey(int BarSegmentIndex, int StartSegmentIndex, double Lat, double Lon, int SegmentCount);

    /// <summary>
    /// The setbacks already walked on this route, created on first use. A memo of a deterministic walk, not route state: not
    /// snapshotted, and a copy of the route (<see cref="TruncateAt"/>, <see cref="FromSnapshot"/>) starts with none. It relies on
    /// the route's segments being append-only with their geometry fixed once built, so <see cref="SetbackKey"/> (bar segment,
    /// start segment, stop position, segment count) covers every input. It assumes one thread per route: rooms may tick on
    /// different threads, but a route belongs to one room.
    /// </summary>
    private Dictionary<SetbackKey, double>? _setbackMemo;

    /// <summary>
    /// <see cref="HoldShortSetbackNm(int, HoldShortPoint)"/> with the walk back toward the aircraft bounded by segment
    /// <paramref name="startSegmentIndex"/> rather than by the route's cursor: the read for an aircraft off its route, whose cursor
    /// stays behind its progress (a crossing aircraft on its onward route). A stop lying behind that segment is on no stretch of
    /// route ahead of the aircraft.
    /// </summary>
    /// <param name="barSegmentIndex">Index of the segment whose far node is the bar's node.</param>
    /// <param name="startSegmentIndex">Segment the stretch of route ahead starts at.</param>
    /// <param name="holdShort">The bar.</param>
    /// <returns>The setback in nautical miles.</returns>
    internal double HoldShortSetbackNm(int barSegmentIndex, int startSegmentIndex, HoldShortPoint holdShort)
    {
        if (
            (holdShort.Latitude is not { } lat)
            || (holdShort.Longitude is not { } lon)
            || (barSegmentIndex < 0)
            || (barSegmentIndex >= Segments.Count)
        )
        {
            return 0.0;
        }

        var key = new SetbackKey(barSegmentIndex, startSegmentIndex, lat, lon, Segments.Count);
        _setbackMemo ??= [];
        if (_setbackMemo.TryGetValue(key, out double memoNm))
        {
            return memoNm;
        }

        double setbackNm = WalkSetbackNm(barSegmentIndex, startSegmentIndex, new LatLon(lat, lon));
        _setbackMemo[key] = setbackNm;
        return setbackNm;
    }

    /// <summary>
    /// The walk <see cref="HoldShortSetbackNm(int, int, HoldShortPoint)"/> memoises, for a bar whose stop is <paramref name="stop"/>.
    /// </summary>
    private double WalkSetbackNm(int barSegmentIndex, int startSegmentIndex, LatLon stop)
    {
        int inProgressIndex = Math.Min(barSegmentIndex, Math.Max(0, startSegmentIndex));
        (double? aheadNm, double walkedNm) = WalkBackToStop(stop, barSegmentIndex, inProgressIndex, 0.0);
        return aheadNm
            ?? WalkBackToStop(stop, inProgressIndex - 1, 0, walkedNm).SetbackNm
            ?? GeoMath.DistanceNm(stop, Segments[barSegmentIndex].Edge.ToNode.Position);
    }

    /// <summary>
    /// Walks the route back from segment <paramref name="fromIndex"/> to segment <paramref name="toIndex"/> for the
    /// segment <paramref name="stop"/> lies on, <paramref name="walkedNm"/> already walked from the bar's node to the end
    /// of <paramref name="fromIndex"/>.
    /// </summary>
    /// <returns>
    /// The stop's distance (nm) along the route from the bar's node, null when no segment walked lies within
    /// <see cref="StopOnChordToleranceFt"/> of it; and the distance walked to the start of <paramref name="toIndex"/>.
    /// </returns>
    private (double? SetbackNm, double WalkedNm) WalkBackToStop(LatLon stop, int fromIndex, int toIndex, double walkedNm)
    {
        // The chord the stop is closest to, not the first within tolerance: a stop a foot or two before a bend is within
        // tolerance of the next chord's start too, and taking that one reads the setback short by the gap. A segment further
        // back wins only by more than the tie margin, so collinear legs keep the one nearest the bar.
        double bestOffFt = StopOnChordToleranceFt;
        double? setbackNm = null;
        for (int j = fromIndex; j >= toIndex; j--)
        {
            DirectionalEdge edge = Segments[j].Edge;
            (double offFt, double toEndNm) = StopOnSegment(edge, stop);
            double mustBeUnderFt = setbackNm is null ? bestOffFt : bestOffFt - StopOnChordTieMarginFt;
            if (offFt < mustBeUnderFt)
            {
                bestOffFt = offFt;
                setbackNm = walkedNm + toEndNm;
            }

            walkedNm += edge.DistanceNm;
        }

        return (setbackNm, walkedNm);
    }

    /// <summary>
    /// True when a stop <paramref name="chordOffFt"/> off <paramref name="arc"/>'s chord cannot lie within
    /// <see cref="StopOnChordToleranceFt"/> of the arc itself, so the arc walk (<see cref="GroundArc.Locate"/>) can be
    /// skipped: the curve stays inside the convex hull of its control points, so no point of it lies further from the chord
    /// than the further of P1 and P2.
    /// </summary>
    private static bool TooFarFromArc(GroundArc arc, LatLon from, LatLon to, double chordOffFt)
    {
        double arcBoundFt = Math.Max(
            GeoMath.DistanceToSegmentFt(new LatLon(arc.P1Lat, arc.P1Lon), from, to),
            GeoMath.DistanceToSegmentFt(new LatLon(arc.P2Lat, arc.P2Lon), from, to)
        );
        return (chordOffFt - arcBoundFt) > StopOnChordToleranceFt;
    }

    /// <summary>
    /// How far (ft) <paramref name="stop"/> lies off <paramref name="edge"/>, and how far (nm) along it the stop sits from
    /// its end node: on the chord between its nodes, counted pro rata of the edge's length, or — on a fillet arc the stop
    /// lies closer to than to that chord — on the arc itself, measured along it. The arc is walked only when the stop can
    /// lie within tolerance of it (<see cref="TooFarFromArc"/>).
    /// </summary>
    private static (double OffFt, double ToEndNm) StopOnSegment(DirectionalEdge edge, LatLon stop)
    {
        LatLon from = edge.FromNode.Position;
        LatLon to = edge.ToNode.Position;
        double chordOffFt = GeoMath.DistanceToSegmentFt(stop, from, to);
        if ((edge.Edge is GroundArc arc) && !TooFarFromArc(arc, from, to, chordOffFt))
        {
            (double alongFt, double arcOffFt) = arc.Locate(edge.ToNode, stop);
            if (arcOffFt < chordOffFt)
            {
                return (arcOffFt, alongFt / GeoMath.FeetPerNm);
            }
        }

        double chordNm = GeoMath.DistanceNm(from, to);
        double fraction = chordNm < 1e-9 ? 0.0 : Math.Min(1.0, GeoMath.DistanceNm(stop, to) / chordNm);
        return (chordOffFt, fraction * edge.DistanceNm);
    }

    /// <summary>
    /// True when segment <paramref name="segmentIndex"/> ends at <paramref name="bar"/>'s node and the bar's stop lies on
    /// that segment, so a navigator aimed at the stop reaches it before the node. False for a stop set back past the
    /// segment's start (a setback longer than the segment), which the taxi phase takes on an earlier segment.
    /// </summary>
    /// <param name="segmentIndex">Index of the segment to test.</param>
    /// <param name="bar">The bar.</param>
    /// <returns>True when the stop is on the segment that ends at the bar's node.</returns>
    internal bool StopLiesOnSegment(int segmentIndex, HoldShortPoint bar) =>
        (segmentIndex >= 0)
        && (segmentIndex < Segments.Count)
        && (Segments[segmentIndex].ToNodeId == bar.NodeId)
        && (HoldShortSetbackNm(segmentIndex, bar) <= Segments[segmentIndex].Edge.DistanceNm + StopOnSegmentToleranceNm);

    /// <summary>A taxiway as the summary names it: "left on C" / "right on A" when the controller gave it a turn glyph.</summary>
    private static string WithTurnHint(IReadOnlyDictionary<string, TurnDirection>? turnHints, string twy) =>
        ((turnHints is not null) && turnHints.TryGetValue(twy, out TurnDirection dir))
            ? $"{(dir == TurnDirection.Left ? "left" : "right")} on {twy}"
            : twy;

    public string ToSummary() => ToSummary(null, []);

    public string ToSummary(IReadOnlyDictionary<string, TurnDirection>? turnHints) => ToSummary(turnHints, []);

    /// <summary>
    /// Build a human-readable taxi route summary (e.g., "S T U W W1 HS 28L, RWY 30"). When
    /// <paramref name="turnHints"/> is supplied (keyed by taxiway name), a cleared taxiway the
    /// controller prefixed with a turn glyph (<c>&gt;A</c> / <c>&lt;C</c>) renders as "right on A" /
    /// "left on C" — matching the pilot readback — so the controller's echo confirms the requested turn.
    /// A runway taxied ALONG renders as "on 28R" (7110.65 §3-7-2.a "ON (runway)"), with the single cleared
    /// end resolved from <paramref name="clearedRunways"/> (pass the command's taxi path; non-runway tokens
    /// are ignored).
    /// </summary>
    public string ToSummary(IReadOnlyDictionary<string, TurnDirection>? turnHints, IReadOnlyCollection<string> clearedRunways) =>
        ToSummary(turnHints, clearedRunways, static _ => true, [], withoutDelay: false);

    /// <summary>
    /// The summary above naming only the taxiways <paramref name="includeTaxiway"/> keeps: the TAXI readback
    /// renders the clearance as issued, not every lane the driven path adds. Runways taxied along, hold-shorts
    /// and the destination are always shown. A taxiway left adjacent to itself by a dropped leg is named once.
    /// <paramref name="issuedBeyondRoute"/> are issued taxiways the route stops short of (it ends at the junction
    /// where they begin); they follow the driven ones, before the hold-shorts, so the readback is the route as issued.
    /// <paramref name="withoutDelay"/> ("taxi without delay", 7110.65 §3-7-2.j) adds ", without delay" after the route and
    /// before the hold-shorts and destination, as the pilot readback places it ("B B5, without delay, HS 28R"); when no taxiway is
    /// shown before it, after the last part shown ("@A1, without delay").
    /// </summary>
    public string ToSummary(
        IReadOnlyDictionary<string, TurnDirection>? turnHints,
        IReadOnlyCollection<string> clearedRunways,
        Func<string, bool> includeTaxiway,
        IReadOnlyList<string> issuedBeyondRoute,
        bool withoutDelay
    ) => ToSummary(new SummaryOptions(turnHints, clearedRunways, includeTaxiway, issuedBeyondRoute, withoutDelay));

    /// <summary>
    /// What <see cref="ToSummary(SummaryOptions)"/> reads: the parameters of the five-argument summary, and the runway the aircraft
    /// stands on (<see cref="StandingRunway"/>), whose leading roll the summary leaves out when the clearance does not name it
    /// (<see cref="TaxiRouteFormatter.IsUnsaidStandingRunwayLead"/>).
    /// </summary>
    public sealed record SummaryOptions(
        IReadOnlyDictionary<string, TurnDirection>? TurnHints,
        IReadOnlyCollection<string> ClearedRunways,
        Func<string, bool> IncludeTaxiway,
        IReadOnlyList<string> IssuedBeyondRoute,
        bool WithoutDelay
    )
    {
        /// <summary>The runway the aircraft stands on, or null off every runway.</summary>
        public string? StandingRunway { get; init; }
    }

    /// <summary>The summary of the five-argument overload, the leading roll along <see cref="SummaryOptions.StandingRunway"/> left out.</summary>
    public string ToSummary(SummaryOptions options)
    {
        (
            IReadOnlyDictionary<string, TurnDirection>? turnHints,
            IReadOnlyCollection<string> clearedRunways,
            Func<string, bool> includeTaxiway,
            IReadOnlyList<string> issuedBeyondRoute,
            bool withoutDelay
        ) = options;
        var parts = new List<string>();
        string? lastShown = null;
        bool droppedSinceLast = false;
        foreach ((string? twy, bool isRunway) in TaxiwaySequence(clearedRunways, options.StandingRunway))
        {
            if (!isRunway && !includeTaxiway(twy))
            {
                droppedSinceLast = true;
                continue;
            }

            if (droppedSinceLast && string.Equals(twy, lastShown, StringComparison.OrdinalIgnoreCase))
            {
                droppedSinceLast = false;
                continue;
            }

            lastShown = twy;
            droppedSinceLast = false;
            if (isRunway)
            {
                parts.Add($"on {twy}");
            }
            else
            {
                parts.Add(WithTurnHint(turnHints, twy));
            }
        }

        foreach (string twy in issuedBeyondRoute)
        {
            if (!string.Equals(twy, lastShown, StringComparison.OrdinalIgnoreCase))
            {
                parts.Add(WithTurnHint(turnHints, twy));
                lastShown = twy;
            }
        }

        int withoutDelayIndex = -1;
        if (withoutDelay && (parts.Count > 0))
        {
            AppendWithoutDelay(parts);
            withoutDelayIndex = parts.Count - 1;
        }

        // Emit each explicit hold-short. A runway bar is located with "at (taxiway)" per 7110.65
        // §3-7-2 phraseology, and shows the single commanded end when the command context names one
        // ("HS 33 at F, HS 33 at C" — two distinct stops, never collapsed into one entry; hiding an
        // armed bar from the echo is how a hold-short gets missed). Only true duplicates of the same
        // bar text collapse — a taxiway hold-short annotated at several adjacent nodes still reads
        // "HS B" once.
        string? lastHoldShort = null;
        for (int i = 0; i < HoldShortPoints.Count; i++)
        {
            HoldShortPoint hs = HoldShortPoints[i];
            if (hs.Reason != HoldShortReason.ExplicitHoldShort || hs.TargetName is null)
            {
                continue;
            }

            string entry = DisplayHoldShortTarget(hs, clearedRunways);
            if (string.Equals(entry, lastHoldShort, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (lastHoldShort is not null)
            {
                parts[^1] += ",";
            }

            parts.Add("HS");
            parts.Add(entry);
            lastHoldShort = entry;
        }

        // Append destination runway assignment
        foreach (HoldShortPoint hs in HoldShortPoints)
        {
            if (hs.Reason == HoldShortReason.DestinationRunway && hs.TargetName is not null)
            {
                parts.Add("RWY");
                parts.Add(hs.TargetName);
                break;
            }
        }

        // Append parking or spot destination
        if (DestinationParking is not null)
        {
            parts.Add($"@{DestinationParking}");
        }
        else if (DestinationSpot is not null)
        {
            parts.Add($"${DestinationSpot}");
        }

        if (withoutDelay && (withoutDelayIndex < 0))
        {
            // No taxiway shown before the phrase: it follows the destination ("@A1, without delay"), never leads the summary.
            AppendWithoutDelay(parts);
        }
        else if ((withoutDelayIndex >= 0) && (withoutDelayIndex < parts.Count - 1))
        {
            parts[withoutDelayIndex] += ",";
        }

        return string.Join(" ", parts);
    }

    /// <summary>Adds "without delay" after what the summary shows so far, a comma on the part before it.</summary>
    private static void AppendWithoutDelay(List<string> parts)
    {
        if (parts.Count > 0)
        {
            parts[^1] += ",";
        }

        parts.Add("without delay");
    }

    /// <summary>
    /// Operator-facing text for one explicit hold-short. A runway bar shows the single commanded
    /// end when the command's path names one (else the combined pair) and is located with
    /// "at (taxiway)" so two bars for the same runway on one route read as the two distinct stops
    /// they are. A taxiway hold-short stays the bare name.
    /// </summary>
    private string DisplayHoldShortTarget(HoldShortPoint hs, IReadOnlyCollection<string> clearedRunways)
    {
        string target = hs.TargetName!;
        GroundNode? node = FindRouteNode(hs.NodeId);
        if (node is null || node.Type != GroundNodeType.RunwayHoldShort)
        {
            return target;
        }

        string display = target;
        var id = RunwayIdentifier.Parse(target);
        foreach (string token in clearedRunways)
        {
            if (id.Contains(token))
            {
                display = RunwayIdentifier.ToDisplayDesignator(token);
                break;
            }
        }

        foreach (IGroundEdge edge in node.Edges)
        {
            string name = edge.TaxiwayName;
            if (edge is GroundArc arc)
            {
                string? arcName = Array.Find(arc.TaxiwayNames, n => !IsRunwayOrRampName(n));
                if (arcName is null)
                {
                    continue;
                }

                name = arcName;
            }

            if (!IsRunwayOrRampName(name))
            {
                return $"{display} at {name}";
            }
        }

        return display;
    }

    private static bool IsRunwayOrRampName(string name) =>
        name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase);

    /// <summary>The route's node instance for <paramref name="nodeId"/>, or null when no segment touches it.</summary>
    private GroundNode? FindRouteNode(int nodeId)
    {
        foreach (TaxiRouteSegment seg in Segments)
        {
            if (seg.FromNodeId == nodeId)
            {
                return seg.Edge.FromNode;
            }

            if (seg.ToNodeId == nodeId)
            {
                return seg.Edge.ToNode;
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="segment"/> as a snapshot segment: its end node ids and taxiway, and — for a free-space leg — the
    /// positions of its virtual ends. <see cref="ResolveSegment"/> restores it.
    /// </summary>
    public static TaxiSegmentDto ToSegmentSnapshot(TaxiRouteSegment segment) =>
        new()
        {
            FromNodeId = segment.FromNodeId,
            ToNodeId = segment.ToNodeId,
            TaxiwayName = segment.TaxiwayName,
            IsFreeSpace = VirtualNode.IsVirtualEdge(segment.Edge.Edge),
            FromLatitude = segment.FromNodeId < 0 ? segment.Edge.FromNode.Position.Lat : null,
            FromLongitude = segment.FromNodeId < 0 ? segment.Edge.FromNode.Position.Lon : null,
            ToLatitude = segment.ToNodeId < 0 ? segment.Edge.ToNode.Position.Lat : null,
            ToLongitude = segment.ToNodeId < 0 ? segment.Edge.ToNode.Position.Lon : null,
        };

    public TaxiRouteDto ToSnapshot() =>
        new()
        {
            Segments = [.. Segments.Select(ToSegmentSnapshot)],
            CurrentSegmentIndex = CurrentSegmentIndex,
            HoldShortPoints =
            [
                .. HoldShortPoints.Select(hs => new HoldShortPointDto
                {
                    NodeId = hs.NodeId,
                    RunwayId = hs.TargetName ?? "",
                    IsSatisfied = hs.IsCleared,
                    Latitude = hs.Latitude,
                    Longitude = hs.Longitude,
                    Reason = hs.Reason,
                    ClearedByAutoCross = hs.ClearedByAutoCross,
                    ExemptFromNodeId = hs.ExemptFromNodeId,
                    IsExpedited = hs.IsExpedited ? true : null,
                    TailOverRunwayNodeId = hs.TailOverRunwayNodeId,
                    Unable = hs.Unable,
                    StopMoved = hs.StopMoved ? true : null,
                    WindowJudged = hs.WindowJudged ? true : null,
                    EndsNoDestinationRoute = hs.EndsNoDestinationRoute,
                    AwaitsTaxiClearance = hs.AwaitsTaxiClearance,
                }),
            ],
            Description = ToSummary(),
            DestinationParking = DestinationParking,
            DestinationSpot = DestinationSpot,
            DestinationParkingArea = DestinationParkingArea,
            SpotLineUpPullFromSegment = SpotLineUpPullFromSegment,
            TurnAboutShape = TurnAboutShape,
            TurnAboutTargetNodeId = TurnAboutTargetNodeId,
            ClearanceTaxiways = ClearanceTaxiways is null ? null : [.. ClearanceTaxiways],
        };

    /// <summary>
    /// A snapshot segment endpoint: the layout node by id, or — for a virtual node the layout never held —
    /// a fresh <see cref="VirtualNode"/> at the recorded position. Null when neither is available.
    /// </summary>
    private static GroundNode? ResolveSnapshotNode(AirportGroundLayout layout, int nodeId, double? latitude, double? longitude)
    {
        if (layout.Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return node;
        }

        return latitude is { } lat && longitude is { } lon ? VirtualNode.Create(lat, lon) : null;
    }

    /// <summary>
    /// The snapshot segment <paramref name="seg"/> over <paramref name="layout"/>: the first of its from node's edges to its to
    /// node, pointed that way — every snapshot segment resolves through this, so two nodes joined by more than one edge restore
    /// to the same one everywhere — or, for a free-space leg (a ramp-lane cut), the virtual edge rebuilt from its ends. Null when
    /// an end node or the edge is not in the layout.
    /// </summary>
    public static TaxiRouteSegment? ResolveSegment(AirportGroundLayout layout, TaxiSegmentDto seg)
    {
        GroundNode? fromNode = ResolveSnapshotNode(layout, seg.FromNodeId, seg.FromLatitude, seg.FromLongitude);
        GroundNode? toNode = ResolveSnapshotNode(layout, seg.ToNodeId, seg.ToLatitude, seg.ToLongitude);
        if ((fromNode is null) || (toNode is null))
        {
            return null;
        }

        if ((fromNode.Id < 0) || (toNode.Id < 0) || seg.IsFreeSpace)
        {
            return VirtualNode.CreateSegment(fromNode, toNode, seg.TaxiwayName ?? "");
        }

        IGroundEdge? edge = fromNode.Edges.FirstOrDefault(e => e.HasNode(seg.ToNodeId));
        return edge is null
            ? null
            : new TaxiRouteSegment { TaxiwayName = seg.TaxiwayName ?? edge.TaxiwayName, Edge = edge.Directed(fromNode, toNode) };
    }

    public static TaxiRoute? FromSnapshot(TaxiRouteDto dto, AirportGroundLayout? layout)
    {
        if (layout is null)
        {
            return null;
        }

        List<TaxiRouteSegment> segments = [];
        foreach (TaxiSegmentDto seg in dto.Segments)
        {
            if (ResolveSegment(layout, seg) is not { } segment)
            {
                return null;
            }

            segments.Add(segment);
        }

        List<HoldShortPoint> holdShorts = [];
        if (dto.HoldShortPoints is not null)
        {
            foreach (HoldShortPointDto hs in dto.HoldShortPoints)
            {
                holdShorts.Add(
                    new HoldShortPoint
                    {
                        NodeId = hs.NodeId,
                        Reason = hs.Reason ?? HoldShortReason.ExplicitHoldShort,
                        TargetName = hs.RunwayId,
                        IsCleared = hs.IsSatisfied,
                        ClearedByAutoCross = hs.ClearedByAutoCross,
                        ExemptFromNodeId = hs.ExemptFromNodeId,
                        IsExpedited = hs.IsExpedited ?? false,
                        Latitude = hs.Latitude,
                        Longitude = hs.Longitude,
                        TailOverRunwayNodeId = hs.TailOverRunwayNodeId,
                        Unable = hs.Unable,
                        StopMoved = hs.StopMoved == true,
                        WindowJudged = hs.WindowJudged == true,
                        EndsNoDestinationRoute = hs.EndsNoDestinationRoute,
                        AwaitsTaxiClearance = hs.AwaitsTaxiClearance,
                    }
                );
            }
        }

        return new TaxiRoute
        {
            Segments = segments,
            HoldShortPoints = holdShorts,
            CurrentSegmentIndex = dto.CurrentSegmentIndex,
            DestinationParking = dto.DestinationParking,
            DestinationSpot = dto.DestinationSpot,
            DestinationParkingArea = dto.DestinationParkingArea,
            SpotLineUpPullFromSegment = dto.SpotLineUpPullFromSegment,
            TurnAboutShape = dto.TurnAboutShape,
            TurnAboutTargetNodeId = dto.TurnAboutTargetNodeId,
            ClearanceTaxiways = dto.ClearanceTaxiways is null ? null : [.. dto.ClearanceTaxiways],
        };
    }
}

public sealed class TaxiRouteSegment
{
    public required DirectionalEdge Edge { get; init; }
    public required string TaxiwayName { get; init; }

    public int FromNodeId => Edge.FromNodeId;
    public int ToNodeId => Edge.ToNodeId;
}

public enum HoldShortReason
{
    RunwayCrossing,
    ExplicitHoldShort,
    DestinationRunway,

    /// <summary>
    /// The end of a route that could not reach its destination as cleared: the aircraft holds short of the taxiway
    /// the destination needs and the clearance did not name. It stops there like an explicit hold-short, but it is
    /// the resolver's, not the controller's: a later <c>HS</c> of that taxiway or a new TAXI replaces it.
    /// </summary>
    RouteIncomplete,
}

public sealed class HoldShortPoint
{
    public required int NodeId { get; init; }
    public required HoldShortReason Reason { get; set; }

    /// <summary>Runway ID or taxiway name this hold-short protects.</summary>
    public string? TargetName { get; init; }

    /// <summary>
    /// The neighbour node the route's exit pass over this bar arrives from, or the bar's own <see cref="NodeId"/> when the route
    /// starts on the bar and leaves the runway there. The bar does not hold the aircraft on that pass: it is leaving the runway,
    /// and stopping there would keep its tail over it. Null when the bar binds on every pass. Set by
    /// <see cref="TaxiRoute.StampExitPasses"/>.
    /// </summary>
    public int? ExemptFromNodeId { get; set; }

    /// <summary>Whether this hold-short has been cleared (e.g., CROSS command issued).</summary>
    public bool IsCleared { get; set; }

    /// <summary>
    /// True when <see cref="IsCleared"/> was set by the scenario auto-cross (<see cref="AutoCrossRunwayMode"/>)
    /// (either at TAXI-resolution time or via a mid-session toggle that re-evaluated
    /// already-active routes). Distinguishes AutoCross-driven clearance from other
    /// sources (first-crossing-resume, explicit CROSS keyword, future user CTO commands)
    /// so toggling AutoCross OFF only reverts the clearances it owns.
    /// </summary>
    public bool ClearedByAutoCross { get; set; }

    /// <summary>
    /// True when a <c>CROSS … EXP</c> released or pre-cleared this crossing "without delay" (7110.65 §3-7-2.j): the
    /// <see cref="Phases.Ground.CrossingRunwayPhase"/> that crosses here flies the expedite cap and acceleration. It lives
    /// with this one crossing, so <c>CROSS 28L 28R EXP</c> marks each runway's bar.
    /// </summary>
    public bool IsExpedited { get; set; }

    /// <summary>
    /// Computed hold-short position: where the aircraft's centre stops. For taxiway hold-shorts, offset back from the intersection
    /// node by the aircraft's fuselage length + buffer. For runway hold-shorts and spots, half the fuselage back from the node, so
    /// the nose stops at it. Null when not yet computed (legacy snapshots).
    /// </summary>
    public double? Latitude { get; set; }

    /// <summary>
    /// Computed hold-short position longitude. See <see cref="Latitude"/>.
    /// </summary>
    public double? Longitude { get; set; }

    /// <summary>
    /// True when the aircraft was already inside its own braking distance of this bar when the bar was
    /// armed, so the painted stop cannot be made. <see cref="Latitude"/>/<see cref="Longitude"/> are then
    /// moved forward to the point the aircraft can actually stop at (never past the node the bar protects),
    /// the taxi brakes at the firm rate onto it, and the pilot answers "unable … stopping" instead of
    /// reading back a hold it will not fly. Set once, at the moment the bar is armed; a bar the aircraft has
    /// room for is never flagged.
    /// </summary>
    public bool Unable { get; set; }

    /// <summary>
    /// True once the taxi phase has moved this bar's stop forward to the point the aircraft can reach: an
    /// <see cref="Unable"/> bar's, or a makeable taxiway bar's whose firm-rate stop lies past its set-back stop but short of the
    /// crossed taxiway's wingtip envelope. Kept on the bar rather than the phase so the stop is moved once per bar: a later taxi
    /// phase over the same route — a follow resuming its assigned route, a restore — would otherwise project it again from
    /// wherever the aircraft then stands.
    /// </summary>
    public bool StopMoved { get; set; }

    /// <summary>
    /// True once the taxi phase has judged this bar against the crossed taxiway's wingtip envelope window, on the tick it was first
    /// the first uncleared bar ahead, whatever the verdict. Kept on the bar for the reason <see cref="StopMoved"/> is: a later
    /// taxi phase over the same route would otherwise judge it again near the bar, where the last feet of a routine stop read as
    /// inside the flown stop.
    /// </summary>
    public bool WindowJudged { get; set; }

    /// <summary>
    /// When this taxiway hold-short sits within a fuselage length past a runway the route crosses, the
    /// aircraft holds at the taxiway line with its tail over the runway's hold-short bars and cannot
    /// fully clear the runway (issue #172). This is the runway hold-short node the tail hangs over; the
    /// runway is "not clear" while the aircraft holds here. Null in the normal case.
    /// </summary>
    public int? TailOverRunwayNodeId { get; set; }

    /// <summary>
    /// True for the hold that ends a route cut short of a taxiway it never drives: a clearance with no destination held short
    /// of its last taxiway (<c>TAXI C B</c>, <c>TAXI C HS B</c>), or a route ended at the hold short of a taxiway it would drive
    /// (<c>TAXI D C HS E RWY 28R</c>). The route goes nowhere past it, so <c>RES</c> and <c>CROSS</c> do not release it; only
    /// a new TAXI moves the aircraft on.
    /// </summary>
    public bool EndsNoDestinationRoute { get; set; }

    /// <summary>
    /// True at the bars of a pull-up to a parallel runway, which no taxi clearance gave: an arrival's own, and that of an aircraft whose
    /// follow a <c>HOLD</c> ended, cleared across the runway before it. Auto-cross passes them over and is this flag's only reader.
    /// Every other command treats them as plain crossings.
    /// </summary>
    public bool AwaitsTaxiClearance { get; set; }
}

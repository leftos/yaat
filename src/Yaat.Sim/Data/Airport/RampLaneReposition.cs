using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// A taxi clearance honoured by cutting across the ramp: the lane the aircraft repositions onto, the graph
/// node where it re-acquires painted lines, the length of the free-space leg, and the full route (that
/// virtual leg followed by the graph route resolved from <see cref="TargetNode"/>).
/// </summary>
public sealed record RampLaneRepositionPlan(GroundNode TargetNode, string Lane, double CrossingFt, TaxiRoute Route);

/// <summary>
/// A parking/spot clearance honoured by cutting across the ramp at the far end: the cleared lane is taxied as far
/// as <see cref="FromNode"/>, the pilot then drives straight across open apron to <see cref="ToNode"/> on the
/// destination's own lane (<see cref="DestinationLane"/>) and follows the graph to the stand. The route is the head
/// along the clearance, the free-space leg between two layout nodes, and the graph tail.
/// </summary>
public sealed record RampLaneDestinationCutPlan(
    GroundNode FromNode,
    GroundNode ToNode,
    string Lane,
    string DestinationLane,
    double CrossingFt,
    TaxiRoute Route
);

/// <summary>What <see cref="RampLaneReposition.TryPlan"/> plans a start-of-route lane switch from.</summary>
public sealed record RampLaneRepositionRequest
{
    /// <summary>Where the aircraft is.</summary>
    public required LatLon Position { get; init; }

    /// <summary>The aircraft's true heading; only read when it is rolling on a lane.</summary>
    public required TrueHeading Heading { get; init; }

    /// <summary>The taxiway the aircraft reports it is on, or null when it is parked or off the graph.</summary>
    public required string? CurrentTaxiway { get; init; }

    /// <summary>The cleared taxiway path; its first entry is the lane to switch onto.</summary>
    public required IReadOnlyList<string> Path { get; init; }

    /// <summary>The routing options the graph route from the new lane is resolved with.</summary>
    public required ExplicitPathOptions Options { get; init; }

    /// <summary>The aircraft's performance category.</summary>
    public required AircraftCategory Category { get; init; }

    /// <summary>The aircraft's wake-turbulence class; one-way taxiway constraints can exempt a class.</summary>
    public required WakeTurbulenceData.WakeClass WakeClass { get; init; }

    /// <summary>The level the plan's route-shape line logs at: Debug for a route only previewed.</summary>
    public required LogLevel PlanLogLevel { get; init; }
}

/// <summary>What <see cref="RampLaneReposition.TryPlanDestinationCut"/> plans a destination-end apron cut from.</summary>
public sealed record RampLaneDestinationCutRequest
{
    /// <summary>The graph node the clearance is resolved from.</summary>
    public required int StartNodeId { get; init; }

    /// <summary>The cleared taxiway path; its last lane is the one the cut leaves from.</summary>
    public required IReadOnlyList<string> Path { get; init; }

    /// <summary>The parking, spot or helipad node the clearance ends at.</summary>
    public required GroundNode Destination { get; init; }

    /// <summary>The routing options both graph halves are resolved with.</summary>
    public required ExplicitPathOptions Options { get; init; }

    /// <summary>The aircraft's performance category.</summary>
    public required AircraftCategory Category { get; init; }

    /// <summary>The aircraft's wake-turbulence class; one-way taxiway constraints can exempt a class.</summary>
    public required WakeTurbulenceData.WakeClass WakeClass { get; init; }

    /// <summary>
    /// The aircraft's fuselage length, feet; sets how much lane run a spot arrival needs and how far out from a stand
    /// the roll-in onto its heading starts.
    /// </summary>
    public required double AircraftLengthFt { get; init; }

    /// <summary>The level the plan's route-shape line logs at: Debug for a route only previewed.</summary>
    public required LogLevel PlanLogLevel { get; init; }
}

/// <summary>What <see cref="RampLaneReposition.TryPlanRampConfinedRoute"/> plans a bare spot or gate TAXI from inside the ramp from.</summary>
public sealed record RampConfinedRouteRequest
{
    /// <summary>The graph node the route starts from.</summary>
    public required int StartNodeId { get; init; }

    /// <summary>The spot, stand or helipad node the TAXI names.</summary>
    public required GroundNode Destination { get; init; }

    /// <summary>The aircraft's performance category; sets the sharpest turn onto or off a cut.</summary>
    public required AircraftCategory Category { get; init; }

    /// <summary>The aircraft's wake-turbulence class; one-way taxiway constraints can exempt a class.</summary>
    public required WakeTurbulenceData.WakeClass WakeClass { get; init; }

    /// <summary>The aircraft's fuselage length, feet; sets how much lane run a spot arrival needs after a cut.</summary>
    public required double AircraftLengthFt { get; init; }

    /// <summary>The aircraft's callsign; tells it apart from itself in <see cref="OtherGroundAircraft"/>.</summary>
    public required string Callsign { get; init; }

    /// <summary>ICAO type designator; sets the wingspan the cut keeps clear of other aircraft with.</summary>
    public required string AircraftType { get; init; }

    /// <summary>
    /// Every aircraft on the ground the caller can see; may include the aircraft itself. The cut's straight leg may not
    /// pass within a wingtip buffer of one, or of the stand one is parked on.
    /// </summary>
    public required IReadOnlyList<NeighbourCandidate> OtherGroundAircraft { get; init; }

    /// <summary>The level the plan's route-shape line logs at: Debug for a route only previewed.</summary>
    public required LogLevel PlanLogLevel { get; init; }
}

/// <summary>What <see cref="RampLaneReposition.TryPlanSpotLineUp"/> re-plans a ramp line-up on a spot from.</summary>
public sealed record SpotLineUpRequest
{
    /// <summary>Where the aircraft stands.</summary>
    public required LatLon Position { get; init; }

    /// <summary>The route the clearance resolved to; it ends at <see cref="Spot"/>.</summary>
    public required TaxiRoute Route { get; init; }

    /// <summary>The spot the clearance ends at.</summary>
    public required GroundNode Spot { get; init; }

    /// <summary>The aircraft's performance category.</summary>
    public required AircraftCategory Category { get; init; }

    /// <summary>The aircraft's wake-turbulence class; one-way taxiway constraints can exempt a class.</summary>
    public required WakeTurbulenceData.WakeClass WakeClass { get; init; }

    /// <summary>The aircraft's fuselage length, feet; sets how much lane run the arrival needs.</summary>
    public required double AircraftLengthFt { get; init; }

    /// <summary>The aircraft's callsign; tells it apart from itself in <see cref="OtherGroundAircraft"/>.</summary>
    public required string Callsign { get; init; }

    /// <summary>ICAO type designator; sets the wingspan the free-space legs keep clear of other aircraft with.</summary>
    public required string AircraftType { get; init; }

    /// <summary>
    /// The taxiways the clearance named, as the controller worded it. The line-up only re-plans a clearance that
    /// names nothing or only the spot's own lane and its family: every other named taxiway is taxied for real.
    /// </summary>
    public required IReadOnlyList<string> ClearedTaxiways { get; init; }

    /// <summary>
    /// Every aircraft on the ground the caller can see; may include the aircraft itself. Neither free-space leg may
    /// pass within a wingtip buffer of one, or of the stand one is parked on.
    /// </summary>
    public required IReadOnlyList<NeighbourCandidate> OtherGroundAircraft { get; init; }

    /// <summary>The level the plan's route-shape line logs at: Debug for a route only previewed.</summary>
    public required LogLevel PlanLogLevel { get; init; }
}

/// <summary>
/// Lets the pilot switch between parallel ramp taxilanes the ground map does not connect. SFO's Terminal 1
/// ramp has M3 / M4 / M5 side by side with open apron between them and no painted connectors; the graph
/// joins M4 to the rest of the field only at M1, so <c>TAXI M4 …</c> from a gate on M3's alley — or from an
/// aircraft already rolling on M3 — resolves to "M4 is not connected". Ramps and aprons are normally
/// nonmovement area: ATC does not specify the path there, and routing is the pilot's discretion in
/// coordination with ramp control (7110.65 §3-7-2 NOTE 2; AIM 4-3-20.g.7), and the apron between parallel
/// taxilanes is aircraft-usable pavement (AIM 2-3-4.c.2). So the pilot drives straight across to the named
/// lane and picks up the graph route there. The numeric suffix is the clue: only a lane sharing the current
/// lane's letter prefix (M3 → M4, M5) qualifies, the cut is bounded by <see cref="MaxCrossingFt"/>, and it must
/// not cross a runway holding-position marking, a runway centerline, or any taxiway outside that lane family —
/// a taxiway across the field stays a hard rejection. The plan is a real <see cref="TaxiRoute"/> whose first
/// segment is a <see cref="VirtualNode"/> leg, so the navigator, snapshots and the client overlay need nothing
/// special. Known limitation: a heavy at a nose-in stand still pivots out instead of being pushed first (YAAT
/// has no pushback model for a gate <c>TAXI</c>); the diagonal is the right net displacement, not the tug leg.
/// </summary>
public static class RampLaneReposition
{
    private static readonly ILogger Log = SimLog.CreateLogger("RampLaneReposition");

    /// <summary>
    /// Sanity bound on the free-space leg. No regulation limits apron transit; the family / apron-only /
    /// runway guards do the real work, and this only refuses cuts long enough that "adjacent lanes on one
    /// ramp" has stopped being true (≈2× a B777 span, ≈1.8× the widest SFO M-lane spacing; B20S → M4 is ≈410 ft).
    /// </summary>
    public const double MaxCrossingFt = 450.0;

    /// <summary>Candidates within this margin of the nearest reachable lane node compete on heading, not distance alone.</summary>
    private const double CandidateMarginFt = 50.0;

    /// <summary>A crossing that starts more than this far behind a rolling aircraft's nose is a reversal, not a lane switch.</summary>
    private const double MaxReversalDeg = 100.0;

    /// <summary>How far a parked aircraft's ramp lead-out is walked to find the lane it opens onto.</summary>
    private const int MaxLeadOutHops = 12;

    /// <summary>How many points on the cleared lane, nearest the stand first, are tried as the start of a destination cut.</summary>
    private const int MaxCutOrigins = 4;

    /// <summary>An aircraft this close to a parking node is treated as parked there for lane inference.</summary>
    private const double ParkedToleranceFt = 30.0;

    /// <summary>
    /// The shortest run along its lane a spot arrival is given: <see cref="SpotAlignmentRunFt"/> never drops below
    /// it, however short the aircraft. Not a published figure: 100 ft is a fuselage length for the regional jets and
    /// turboprops that use SFO's spot lanes, and a run shorter than one of those is short for anything. It floors
    /// the run and is not a length for an unknown type — that comes from
    /// <see cref="Faa.AircraftLength.CwtFallbackLengthFt"/>, which reads the type's wake category.
    /// </summary>
    private const double MinimumAlignmentRunFt = 100.0;

    /// <summary>
    /// How much run along its own lane an arrival at a spot needs before the spot node. A spot marking is
    /// entered along the lane it sits on — that is what makes the aircraft end up parked along the lane rather
    /// than across it — so a crossing may only land far enough up the lane for the aircraft to be straight by
    /// the time it reaches the marking. One fuselage of run, because that is the length that has to end up on
    /// the line: a 242 ft widebody landing 110 ft up the lane is still crossing it when it reaches the marking,
    /// where a 106 ft regional jet is straight.
    /// </summary>
    /// <param name="aircraftLengthFt">Fuselage length of the arriving aircraft, in feet.</param>
    /// <returns>Required run in feet.</returns>
    private static double SpotAlignmentRunFt(double aircraftLengthFt) => Math.Max(MinimumAlignmentRunFt, aircraftLengthFt);

    /// <summary>
    /// How many times longer than the straight drive the remaining graph route must be before a resolved route is
    /// re-cut. Measured, not published: nothing in 7110.65 or the AIM says when a pilot leaves the painted line for
    /// the apron, so the bound comes from the cases either side of it — SFO D2 → $5A cuts at 5.36, B20S → M4 at
    /// 3.75 and mid-M3 → M4 at 11.62, while OAK <c>V T TE @23</c> (1.10) and <c>V T TC @22</c> (≈1.0) must not.
    /// </summary>
    private const double MinDetourRatio = 2.0;

    /// <summary>
    /// How much shorter the cut must make the route, on top of <see cref="MinDetourRatio"/>. Also measured: it is
    /// what separates OAK <c>V T TE @23</c>'s 19 ft from SFO D2 → $5A's 310 ft, and keeps a short lane whose ratio
    /// happens to look good from being replaced by a crossing that saves the pilot nothing.
    /// </summary>
    private const double MinDetourSavingFt = 100.0;

    /// <summary>How far from the aircraft the lane it currently occupies may be when inferred from geometry.</summary>
    public const double CurrentLaneMaxFt = 150.0;

    /// <summary>
    /// How far (deg) a spot arrival may run off its lane's bearing toward the lane's movement-area end and still
    /// count as lined up to leave the ramp — the same 15° the spot-alignment tests hold a resting heading to.
    /// </summary>
    private const double LineUpToleranceDeg = 15.0;

    /// <summary>
    /// How far out from the lane, in turn radii, a line-up's approach point sits. The navigator starts rounding a
    /// square corner one radius before it and never more than 0.45 of the leg in, so the straight run in needs
    /// more than 2.2 radii for the quarter turn onto the lane to be one arc at the full radius; three leave the
    /// turn onto the approach line its own rounding clear of it.
    /// </summary>
    private const double LineUpApproachRadii = 3.0;

    /// <summary>
    /// The least straight, in fuselage lengths, a line-up leaves between rolling out of its turn onto the lane and
    /// the nose-at-spot stop: half a fuselage, the stretch the taxi's spot-approach crawl already covers.
    /// </summary>
    private const double LineUpStraightFuselages = 0.5;

    /// <summary>
    /// Plan a lane switch for a clearance whose first taxiway the resolver reported as not connected. Null when
    /// the failure is something else, the taxiway is not a sibling ramp lane of the aircraft's current lane, no
    /// lane node lies within <see cref="MaxCrossingFt"/> across open apron, or the graph route from that node
    /// does not resolve — the caller then falls through to its other recoveries. The cut is the only leg that may leave the
    /// clearance: the route from the lane node is resolved as issued, and when two of its named taxiways do not connect
    /// (<see cref="PathfindingFailure.RefusesPair"/>) that refusal is <paramref name="tailRefusal"/> and no other lane node is tried.
    /// </summary>
    public static RampLaneRepositionPlan? TryPlan(
        AirportGroundLayout layout,
        RampLaneRepositionRequest request,
        PathfindingFailure failure,
        out PathfindingFailure? tailRefusal
    )
    {
        tailRefusal = null;
        LatLon position = request.Position;
        TrueHeading heading = request.Heading;
        string? currentTaxiway = request.CurrentTaxiway;
        IReadOnlyList<string> path = request.Path;
        ExplicitPathOptions options = request.Options;
        AircraftCategory category = request.Category;
        WakeTurbulenceData.WakeClass wakeClass = request.WakeClass;

        if ((path.Count == 0) || !IsLaneUnreachableFailure(failure, path[0]))
        {
            return null;
        }

        string lane = path[0];
        if (!IsRampTaxilane(layout, lane))
        {
            return null;
        }

        (string? currentLane, bool rolling) = ResolveCurrentLane(layout, position, currentTaxiway);
        if ((currentLane is null) || !SameLaneFamily(currentLane, lane))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.RepositionIsNotASiblingOf(lane, currentLane ?? "(none)");
            }
            return null;
        }

        HashSet<string> family = LaneFamily(layout, lane);
        List<GroundNode> candidates = RankTargets(layout, position, rolling ? heading.Degrees : null, lane, family);
        if (candidates.Count == 0)
        {
            Log.RepositionNoNodeWithinFtOf(lane, MaxCrossingFt);
            return null;
        }

        foreach (GroundNode target in candidates)
        {
            TaxiRoute? tail = TaxiPathfinder.ResolveExplicitPathDetailed(
                layout,
                target.Id,
                [.. path],
                out PathfindingFailure? tailFailure,
                options,
                category,
                wakeClass
            );
            if (tail is null)
            {
                Log.RepositionRouteFromNodeDoesNot(lane, target.Id, tailFailure?.HumanMessage);
                if (tailFailure is { RefusesPair: true })
                {
                    tailRefusal = tailFailure;
                    return null;
                }

                continue;
            }

            // Re-acquiring the painted line on a spot marking with nothing left to taxi would end the clearance
            // on the spot at the crossing's own heading — across the lane. A spot is entered along its lane.
            if ((target.Type == GroundNodeType.Spot) && (tail.Segments.Count == 0))
            {
                Log.RepositionNodeIsASpotThe(lane, target.Id);
                continue;
            }

            return BuildPlan(request, currentLane, lane, target, tail);
        }

        return null;
    }

    private static RampLaneRepositionPlan BuildPlan(
        RampLaneRepositionRequest request,
        string currentLane,
        string lane,
        GroundNode target,
        TaxiRoute tail
    )
    {
        LatLon position = request.Position;
        double crossingFt = DistanceFt(position, target.Position);
        TaxiRouteSegment crossing = VirtualNode.CreateSegment(VirtualNode.Create(position.Lat, position.Lon), target, tail.Segments[0].TaxiwayName);
        var route = new TaxiRoute
        {
            Segments = [crossing, .. tail.Segments],
            HoldShortPoints = tail.HoldShortPoints,
            Warnings = tail.Warnings,
            ImpliedLanes = tail.ImpliedLanes,
            ClearanceTaxiways = tail.ClearanceTaxiways,
            MandatoryConnectorCount = tail.MandatoryConnectorCount,
            DestinationParking = tail.DestinationParking,
            DestinationSpot = tail.DestinationSpot,
            DestinationParkingArea = tail.DestinationParkingArea,
        };
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.RepositionCuttingAcrossTheRampFrom(request.PlanLogLevel, currentLane, lane, target.Id, crossingFt, tail.ToSummary());
        }
        return new RampLaneRepositionPlan(target, lane, crossingFt, route);
    }

    /// <summary>
    /// Plan a cut at the destination end of a parking / spot clearance whose named path resolved but whose last
    /// lane the graph does not join to the stand's lane: OAK <c>TAXI V T TE @22</c>, where TE's ramp end and TC's
    /// (spot 22's lane) are ~330 ft apart across open apron with no painted connector. The aircraft taxis the
    /// clearance to the point on the last lane nearest the stand, crosses to the nearest reachable node on the
    /// stand's lane (or the RAMP lead-in the stand hangs off), and follows the graph in. The caller decides when
    /// a cut is wanted (the server: the resolver reported the destination unreachable without blaming a taxiway;
    /// the client overlay: the graph route it rebuilt doubles back). Null when the last lane or the stand's lane
    /// is not a ramp taxilane, the two are not siblings, no crossing within <see cref="MaxCrossingFt"/> over open
    /// apron exists, or either graph half does not resolve — the caller then falls through to its other recoveries.
    /// </summary>
    public static RampLaneDestinationCutPlan? TryPlanDestinationCut(AirportGroundLayout layout, RampLaneDestinationCutRequest request)
    {
        int startNodeId = request.StartNodeId;
        IReadOnlyList<string> path = request.Path;
        GroundNode destination = request.Destination;
        ExplicitPathOptions options = request.Options;
        AircraftCategory category = request.Category;
        WakeTurbulenceData.WakeClass wakeClass = request.WakeClass;
        double aircraftLengthFt = request.AircraftLengthFt;

        if (destination.Type is not (GroundNodeType.Parking or GroundNodeType.Spot or GroundNodeType.Helipad))
        {
            return null;
        }

        string? lane = path.LastOrDefault(t => !t.StartsWith('#'));
        if ((lane is null) || !IsRampTaxilane(layout, lane))
        {
            return null;
        }

        (string? destinationLane, List<GroundNode>? leadIn) = LeadOut(destination);
        if ((destinationLane is null) || !IsRampTaxilane(layout, destinationLane) || !AreSiblingLanes(lane, destinationLane))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.RepositionSitsOnNotASibling(destination.Name, destinationLane ?? "(none)", lane);
            }
            return null;
        }

        HashSet<string> family = LaneFamily(layout, lane);

        // A stand is cut to directly from the named lane: the aircraft leaves the lane it was cleared along and drives
        // across the apron to the stand, rolling in on the stand's heading when it has one, rather than onto a sibling
        // lane and in along the stand's lead-in. A spot keeps the lane-then-lead-in shape, because it is entered along
        // its own lane.
        if (destination.Type != GroundNodeType.Spot)
        {
            RampLaneDestinationCutPlan? direct = TryPlanDirectStandCut(layout, request, lane, destinationLane, family);
            if (direct is not null)
            {
                return direct;
            }
        }

        var targets = layout
            .GetNodesOnTaxiway(destinationLane)
            .Where(n => HasStraightEdgeOf(n, destinationLane))
            .Concat(leadIn)
            .Where(n => !AirportGroundLayout.HasRunwayCenterlineEdge(n))
            .ToList();
        var origins = layout
            .GetNodesOnTaxiway(lane)
            .Where(n => HasStraightEdgeOf(n, lane) && !AirportGroundLayout.HasRunwayCenterlineEdge(n))
            .OrderBy(n => DistanceFt(n.Position, destination.Position))
            .Take(MaxCutOrigins)
            .ToList();

        foreach (GroundNode? origin in origins)
        {
            var reachable = targets
                .Select(t => (Node: t, Ft: DistanceFt(origin.Position, t.Position)))
                .Where(c =>
                    (c.Ft <= MaxCrossingFt)
                    && !layout.RunwayCenterlineBetween(origin.Position, c.Node.Position)
                    && !CrossesForeignPavement(layout, origin.Position, c.Node, family)
                )
                .OrderBy(c => c.Ft)
                .ToList();
            if (reachable.Count == 0)
            {
                continue;
            }

            TaxiRoute? head = ResolveHeadTo(layout, startNodeId, path, origin, options, category, wakeClass);
            if (head is null)
            {
                Log.RepositionClearanceDoesNotResolveTo(lane, origin.Id);
                continue;
            }

            foreach ((GroundNode? target, double crossingFt) in reachable)
            {
                TaxiRoute? tail = TaxiPathfinder.FindRoute(layout, target.Id, destination.Id, category, wakeClass);
                if ((tail is null) || !EntersSpotAlongItsLane(destination, destinationLane, tail, aircraftLengthFt))
                {
                    continue;
                }

                return BuildDestinationCutPlan(request, lane, destinationLane, origin, target, crossingFt, head, tail);
            }
        }

        Log.RepositionNoNodeWithinFtOf2(destinationLane, MaxCrossingFt, lane);
        return null;
    }

    /// <summary>
    /// The destination cut from the cleared lane to the stand: SFO <c>TAXI B K A T5A @D1</c> drives T5A to the point
    /// nearest D1 and crosses the apron to the stand, never onto T5B. The stand is rolled into on its heading: the
    /// crossing ends at <see cref="RollInApproachNode"/>, one fuselage out on the stand's centreline, and a second
    /// straight leg runs in on the stand heading, so the aircraft parks lined up with the stand rather than at whatever
    /// angle the crossing arrived on. Origins are straight-edge nodes of the lane, tried shortest drive first (up to
    /// <see cref="MaxCutOrigins"/> whose clearance head resolves); the whole drive must stay within
    /// <see cref="MaxCrossingFt"/> and pass <see cref="IsRollInCuttable"/>. Null when the stand has no heading or no
    /// origin qualifies — the caller then plans the sibling-lane cut.
    /// </summary>
    private static RampLaneDestinationCutPlan? TryPlanDirectStandCut(
        AirportGroundLayout layout,
        RampLaneDestinationCutRequest request,
        string lane,
        string destinationLane,
        HashSet<string> family
    )
    {
        GroundNode destination = request.Destination;
        if (RollInApproachNode(destination, request.AircraftLengthFt) is not { } approach)
        {
            return null;
        }

        var laneNodes = layout
            .GetNodesOnTaxiway(lane)
            .Where(n => HasStraightEdgeOf(n, lane) && !AirportGroundLayout.HasRunwayCenterlineEdge(n))
            .Select(n => (Node: n, Ft: RollInDriveFt(n, approach, destination)))
            .OrderBy(c => c.Ft)
            .ToList();
        var origins = laneNodes
            .Where(c => (c.Ft <= MaxCrossingFt) && IsRollInCuttable(layout, c.Node, approach, destination, family))
            .Take(MaxCutOrigins)
            .ToList();
        if (origins.Count == 0)
        {
            foreach ((GroundNode node, double ft) in laneNodes.Take(MaxCutOrigins))
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.RepositionDirectCutNodeRollingIn(
                        lane,
                        node.Id,
                        destination.Name,
                        ft,
                        IsRollInCuttable(layout, node, approach, destination, family)
                    );
                }
            }
        }

        foreach ((GroundNode origin, double _) in origins)
        {
            TaxiRoute? head = ResolveHeadTo(layout, request.StartNodeId, request.Path, origin, request.Options, request.Category, request.WakeClass);
            if (head is null)
            {
                Log.RepositionClearanceDoesNotResolveTo2(lane, origin.Id);
                continue;
            }

            return BuildDirectStandCutPlan(head, origin, approach, request, (lane, destinationLane));
        }

        Log.RepositionNoNodeWithinFtOf3(lane, MaxCrossingFt, destination.Name);
        return null;
    }

    /// <summary>
    /// Where a roll-in onto a stand starts: on the stand's centreline, one fuselage out from the stand node along the
    /// reciprocal of its heading, so the last fuselage length is driven on the stand heading and the aircraft stops
    /// lined up with the stand. Null when the stand carries no heading.
    /// </summary>
    private static GroundNode? RollInApproachNode(GroundNode stand, double aircraftLengthFt)
    {
        if (stand.TrueHeading is not { } standHeading)
        {
            return null;
        }

        LatLon point = GeoMath.ProjectPoint(stand.Position, standHeading.ToReciprocal(), aircraftLengthFt / GeoMath.FeetPerNm);
        return VirtualNode.Create(point.Lat, point.Lon);
    }

    /// <summary>The free-space drive from <paramref name="origin"/> through the roll-in point to the stand.</summary>
    private static double RollInDriveFt(GroundNode origin, GroundNode approach, GroundNode destination) =>
        DistanceFt(origin.Position, approach.Position) + DistanceFt(approach.Position, destination.Position);

    /// <summary>
    /// <paramref name="node"/> is a point the pilot can leave the painted line at to roll into the stand: it carries a
    /// straight edge of the stand's lane family (so the aircraft is on that ramp's pavement, not passing it on a
    /// taxiway), and both free-space legs — from the node to <paramref name="approach"/>, and from there in to the
    /// stand — cross no runway centerline and only apron and family lanes.
    /// </summary>
    private static bool IsRollInCuttable(
        AirportGroundLayout layout,
        GroundNode node,
        GroundNode approach,
        GroundNode destination,
        HashSet<string> family
    ) =>
        (node.Id != destination.Id)
        && family.Any(lane => HasStraightEdgeOf(node, lane))
        && IsClearLeg(layout, node.Position, approach, family)
        && IsClearLeg(layout, approach.Position, destination, family);

    /// <summary>
    /// The two free-space legs of a roll-in, both apron rather than a lane: named RAMP so the broadcast taxiway
    /// sequence and the readback stay the clearance as issued, and the client rebuilds the same cut from the destination.
    /// </summary>
    private static List<TaxiRouteSegment> RollInLegs(GroundNode origin, GroundNode approach, GroundNode destination) =>
        [VirtualNode.CreateSegment(origin, approach, "RAMP"), VirtualNode.CreateSegment(approach, destination, "RAMP")];

    /// <summary>
    /// The direct stand cut's route: the clearance head to <paramref name="origin"/>, then across the apron to
    /// <paramref name="approach"/> and in on the stand heading.
    /// </summary>
    private static RampLaneDestinationCutPlan BuildDirectStandCutPlan(
        TaxiRoute head,
        GroundNode origin,
        GroundNode approach,
        RampLaneDestinationCutRequest request,
        (string Lane, string DestinationLane) lanes
    )
    {
        GroundNode destination = request.Destination;
        List<TaxiRouteSegment> legs = RollInLegs(origin, approach, destination);
        double driveFt = legs.Sum(l => l.Edge.DistanceNm) * GeoMath.FeetPerNm;
        var route = new TaxiRoute
        {
            Segments = [.. head.Segments, .. legs],
            HoldShortPoints = [.. head.HoldShortPoints],
            Warnings = [.. head.Warnings],
            ImpliedLanes = [.. head.ImpliedLanes],
            ClearanceTaxiways = head.ClearanceTaxiways,
            MandatoryConnectorCount = head.MandatoryConnectorCount,
            DestinationParking = destination.Name,
        };
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.RepositionTaxiingToNodeCuttingFt(request.PlanLogLevel, lanes.Lane, origin.Id, driveFt, destination.Name ?? "(null)");
        }
        return new RampLaneDestinationCutPlan(origin, destination, lanes.Lane, lanes.DestinationLane, driveFt, route);
    }

    /// <summary>
    /// Improve a parking route that already resolved but only reaches the stand the long way round: OAK
    /// <c>TAXI @22</c> out of a stand whose alley the graph joins to the rest of the ramp only at its far end.
    /// Every node the route passes that carries a lane of the stand's own family is tried as the point where
    /// the pilot leaves the painted line and drives across the apron to the stand, rolling in on its heading from
    /// <see cref="RollInApproachNode"/> as the direct stand cut does; the shortest <em>drive</em> wins — ties to the
    /// earlier point on the route — because the drive is unmodelled pavement with no graph guidance, so the aircraft
    /// stays on the painted line as far as it goes and then steps the shortest distance across, the way a ramp is
    /// actually driven. Both legs keep the existing bounds — <see cref="MaxCrossingFt"/> in total, no runway
    /// centerline, no pavement outside "family ∪ RAMP" (see <see cref="CrossesForeignPavement"/>);
    /// <see cref="MinDetourRatio"/> / <see cref="MinDetourSavingFt"/> are measured thresholds, not published values.
    /// Null when the destination is not a stand with a heading on a ramp taxilane, or no candidate clears both bars —
    /// the caller then keeps the route the graph gave it.
    ///
    /// <para>A spot is never re-cut to. The drive here always ends on the destination node itself, and a spot
    /// is entered along the lane it sits on (see <see cref="EntersSpotAlongItsLane"/>), so there is no candidate
    /// landing point this shape could offer: SFO <c>TAXI $5A</c> from gate D2 takes the long way round the five
    /// alley and arrives up T5A, rather than stopping across the lane 71 ft after leaving spot 5.</para>
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="resolvedRoute">The route the graph resolved to the stand.</param>
    /// <param name="destination">The stand the route ends at.</param>
    /// <param name="aircraftLengthFt">Fuselage length of the aircraft, feet; how far out from the stand the roll-in starts.</param>
    /// <param name="planLogLevel">The level the plan's route-shape line logs at: Debug for a route only previewed.</param>
    /// <returns>The cut plan, or null to keep the resolved route.</returns>
    public static RampLaneDestinationCutPlan? TryPlanResolvedRouteCut(
        AirportGroundLayout layout,
        TaxiRoute resolvedRoute,
        GroundNode destination,
        double aircraftLengthFt,
        LogLevel planLogLevel
    )
    {
        if ((resolvedRoute.Segments.Count == 0) || (destination.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad)))
        {
            if (destination.Type == GroundNodeType.Spot)
            {
                Log.RepositionIsASpotEnteredAlong(destination.Name);
            }

            return null;
        }

        (string? destinationLane, List<GroundNode> _) = LeadOut(destination);
        if ((destinationLane is null) || !IsRampTaxilane(layout, destinationLane))
        {
            return null;
        }

        if (RollInApproachNode(destination, aircraftLengthFt) is not { } approach)
        {
            return null;
        }

        HashSet<string> family = LaneFamily(layout, destinationLane);
        double totalFt = resolvedRoute.TotalDistanceFt;
        (GroundNode Node, int HeadSegments, double CutFt, double ResultFt)? best = null;
        for (int i = 0; i <= resolvedRoute.Segments.Count; i++)
        {
            GroundNode node = i == 0 ? resolvedRoute.Segments[0].Edge.FromNode : resolvedRoute.Segments[i - 1].Edge.ToNode;
            double prefixFt = resolvedRoute.PrefixDistanceFt(i);
            double cutFt = RollInDriveFt(node, approach, destination);
            if (!IsWorthCutting(totalFt - prefixFt, cutFt) || !IsRollInCuttable(layout, node, approach, destination, family))
            {
                continue;
            }

            if ((best is null) || (cutFt < best.Value.CutFt))
            {
                best = (node, i, cutFt, prefixFt + cutFt);
            }
        }

        if (best is null)
        {
            Log.RepositionNoNodeOnTheRoute(destination.Name);
            return null;
        }

        string lane = family.Order(StringComparer.Ordinal).FirstOrDefault(l => HasStraightEdgeOf(best.Value.Node, l)) ?? destinationLane;
        if (Log.IsEnabled(planLogLevel))
        {
            Log.RepositionLeavingAtNodeAndDriving(
                planLogLevel,
                lane,
                best.Value.Node.Id,
                best.Value.CutFt,
                destination.Name ?? "(null)",
                destinationLane,
                best.Value.ResultFt,
                totalFt
            );
        }
        return BuildResolvedRouteCutPlan(resolvedRoute, destination, approach, (lane, destinationLane), best.Value);
    }

    /// <summary>
    /// The graph is enough longer than the drive to justify leaving the painted line: at least
    /// <see cref="MinDetourRatio"/> times as long and <see cref="MinDetourSavingFt"/> longer, with the drive itself
    /// inside <see cref="MaxCrossingFt"/>. A ratio alone would re-cut a route that is barely longer than the
    /// straight line; a saving alone would re-cut a long taxi to save a rounding error at the end.
    /// </summary>
    private static bool IsWorthCutting(double remainingGraphFt, double cutFt) =>
        (cutFt <= MaxCrossingFt) && (remainingGraphFt >= (cutFt * MinDetourRatio)) && ((remainingGraphFt - cutFt) >= MinDetourSavingFt);

    private static RampLaneDestinationCutPlan BuildResolvedRouteCutPlan(
        TaxiRoute resolvedRoute,
        GroundNode destination,
        GroundNode approach,
        (string Lane, string DestinationLane) lanes,
        (GroundNode Node, int HeadSegments, double CutFt, double ResultFt) cut
    )
    {
        var head = resolvedRoute.Segments.Take(cut.HeadSegments).ToList();
        var route = new TaxiRoute
        {
            Segments = [.. head, .. RollInLegs(cut.Node, approach, destination)],
            HoldShortPoints = [.. resolvedRoute.HoldShortPoints.Where(hs => head.Any(s => s.ToNodeId == hs.NodeId))],
            Warnings = resolvedRoute.Warnings,
            ImpliedLanes = resolvedRoute.ImpliedLanes,
            ClearanceTaxiways = resolvedRoute.ClearanceTaxiways,
            MandatoryConnectorCount = resolvedRoute.MandatoryConnectorCount,
            DestinationParking = destination.Name,
        };
        return new RampLaneDestinationCutPlan(cut.Node, destination, lanes.Lane, lanes.DestinationLane, cut.CutFt, route);
    }

    /// <summary>How many landing nodes near the destination, nearest first, a ramp-confined cut is tried onto.</summary>
    private const int MaxRampCutTargets = 24;

    /// <summary>How many cut origins a ramp-confined cut resolves the graph route to before settling on the best found.</summary>
    private const int MaxRampCutHeads = 12;

    /// <summary>
    /// A bare TAXI to a spot or gate from inside the ramp — no taxiway named, the aircraft on nonmovement pavement — stays
    /// inside the ramp: 7110.65 §3-7-2 has the controller issue the route to follow on the movement area, so a clearance
    /// naming none leaves the aircraft only the ramp, where its movement is the pilot's (§3-7-2 NOTE 2). The route runs over
    /// ramp taxilanes and RAMP with at most one of the airport's one-way lanes implied
    /// (<see cref="TaxiPathfinder.FindRampConfinedRoute"/>). Where the graph alone does not join the start to the
    /// destination, the aircraft cuts once across the apron from one lane to another, under the guards of the other ramp
    /// cuts (see <see cref="TryPlanRampConfinedCut"/>): SFO pushed off B2 onto M5, <c>TAXI $1</c> runs out along M2 and
    /// crosses the ramp onto M1 short of spot 1, instead of taxiing A. Null when no route stays inside the ramp; the caller
    /// then refuses the TAXI.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="request">The start node, the destination and the aircraft.</param>
    /// <returns>The route, or null.</returns>
    public static TaxiRoute? TryPlanRampConfinedRoute(AirportGroundLayout layout, RampConfinedRouteRequest request)
    {
        TaxiRoute? graph = TaxiPathfinder.FindRampConfinedRoute(
            layout,
            request.StartNodeId,
            request.Destination.Id,
            request.Category,
            request.WakeClass
        );
        if (graph is not null)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.RampConfinedToOverTheRampGraph(request.StartNodeId, request.Destination.Name, graph.ToSummary());
            }
            return graph;
        }

        return TryPlanRampConfinedCut(layout, request);
    }

    /// <summary>A lane node a ramp-confined cut lands on, and the graph route from it into the destination.</summary>
    private sealed record RampCutTail(GroundNode Target, TaxiRoute Route);

    /// <summary>One cut candidate: the ramp node it leaves from, the tail it lands on, and the straight drive between them.</summary>
    private sealed record RampCut(GroundNode Origin, RampCutTail Tail, double CutFt);

    /// <summary>
    /// The ramp-confined route with one free-space cut: the graph route inside the ramp from the start to a ramp node
    /// (the head), a straight drive across the apron to a lane node near the destination, and the graph route from there in
    /// (the tail). The landing node carries only ramp pavement or one of the airport's one-way lanes and lies within
    /// <see cref="MaxCrossingFt"/> of the destination; the tail enters a spot along one of its own lanes with a fuselage of
    /// run (<see cref="SpotAlignmentRunFt"/>). The drive leaves a node that carries only ramp pavement, is at most
    /// <see cref="MaxCrossingFt"/> long, crosses no runway centreline and nothing but apron and ramp taxilanes — the
    /// across-the-ramp push's pavement, as the other ramp cuts judge it (<see cref="CrossesForeignPavement"/>) — and turns
    /// no more than the category's sharpest admissible turn off the head and onto the tail. Head and tail together imply at
    /// most one one-way lane. The shortest head + drive + tail wins. Null when no cut qualifies.
    /// </summary>
    private static TaxiRoute? TryPlanRampConfinedCut(AirportGroundLayout layout, RampConfinedRouteRequest request)
    {
        var classification = MovementAreaClassification.For(layout);
        var rampLanes = new HashSet<string>(layout.AllTaxiwayNames.Where(classification.IsRampTaxilane), StringComparer.OrdinalIgnoreCase);
        List<RampCutTail> tails = RampCutTails(layout, request, rampLanes);
        if (tails.Count == 0)
        {
            Log.RampConfinedNoLaneNodeWithinFt(MaxCrossingFt, request.Destination.Name);
            return null;
        }

        List<IGroundEdge> foreign = ForeignEdgesNear(layout, request.Destination.Position, 3.0 * MaxCrossingFt, rampLanes);
        var cuts = tails
            .SelectMany(tail => RampCutOrigins(layout, tail.Target, rampLanes).Select(o => new RampCut(o.Node, tail, o.Ft)))
            .OrderBy(c => c.CutFt + c.Tail.Route.TotalDistanceFt)
            .ToList();
        if (ChooseRampCut(layout, request, cuts, foreign) is not { } chosen)
        {
            Log.RampConfinedNoCutAcrossTheRamp(request.Destination.Name, request.StartNodeId);
            return null;
        }

        return BuildRampCutRoute(chosen.Head, chosen.Cut, request);
    }

    /// <summary>
    /// The shortest head + drive + tail among <paramref name="cuts"/>, which come ordered by drive + tail: once that alone
    /// is no shorter than the best whole route found, no later cut can win. The head is resolved once per origin, for at
    /// most <see cref="MaxRampCutHeads"/> origins. Null when no cut is clear, has a head and fits.
    /// </summary>
    private static (TaxiRoute Head, RampCut Cut, double TotalFt)? ChooseRampCut(
        AirportGroundLayout layout,
        RampConfinedRouteRequest request,
        List<RampCut> cuts,
        List<IGroundEdge> foreign
    )
    {
        var heads = new Dictionary<int, TaxiRoute?>();
        (TaxiRoute Head, RampCut Cut, double TotalFt)? best = null;
        foreach (RampCut cut in cuts)
        {
            double partialFt = cut.CutFt + cut.Tail.Route.TotalDistanceFt;
            bool headsSpent = !heads.ContainsKey(cut.Origin.Id) && (heads.Count >= MaxRampCutHeads);
            if ((best?.TotalFt <= partialFt) || headsSpent)
            {
                break;
            }

            if (!IsClearRampCut(layout, request, foreign, cut))
            {
                continue;
            }

            if (!heads.TryGetValue(cut.Origin.Id, out TaxiRoute? head))
            {
                head = RampCutHead(layout, request, cut.Origin);
                heads[cut.Origin.Id] = head;
            }

            double totalFt = (head?.TotalDistanceFt ?? 0.0) + partialFt;
            if ((head is not null) && FitsRampCut(head, cut, request.Category) && !(best?.TotalFt <= totalFt))
            {
                best = (head, cut, totalFt);
            }
        }

        return best;
    }

    /// <summary>
    /// The lane nodes within <see cref="MaxCrossingFt"/> of the destination a cut may land on, nearest first (at most
    /// <see cref="MaxRampCutTargets"/>), each with its ramp-confined graph route into the destination. A landing node carries
    /// a straight edge, only ramp pavement or one-way lanes, and no runway; a spot's tail enters it along one of the spot's
    /// own lanes, straight, with a fuselage of run.
    /// </summary>
    private static List<RampCutTail> RampCutTails(AirportGroundLayout layout, RampConfinedRouteRequest request, HashSet<string> rampLanes)
    {
        GroundNode destination = request.Destination;
        IReadOnlySet<string> oneWayLanes = OneWayResolver.GetOneWayLaneTaxiways(layout);
        var spotLanes = destination
            .Edges.Where(e => (e is GroundEdge) && !e.IsRamp)
            .Select(e => e.TaxiwayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<(GroundNode Node, double Ft)> targets =
        [
            .. layout
                .Nodes.Values.Where(n => (n.Id != destination.Id) && IsCutEnd(n) && n.Edges.All(e => IsRampOrLaneEdge(e, rampLanes, oneWayLanes)))
                .Select(n => (Node: n, Ft: DistanceFt(n.Position, destination.Position)))
                .Where(t => t.Ft <= MaxCrossingFt)
                .OrderBy(t => t.Ft)
                .ThenBy(t => t.Node.Id)
                .Take(MaxRampCutTargets),
        ];
        var tails = new List<RampCutTail>();
        foreach ((GroundNode target, double _) in targets)
        {
            TaxiRoute? tail = EndingAt(
                TaxiPathfinder.FindRampConfinedRoute(layout, target.Id, destination.Id, request.Category, request.WakeClass),
                destination.Id
            );
            if ((tail is null) || (tail.Segments.Count == 0))
            {
                continue;
            }

            TaxiRouteSegment last = tail.Segments[^1];
            bool entersAlongLane =
                (last.Edge.Edge is GroundEdge)
                && ((spotLanes.Count == 0) || spotLanes.Contains(last.TaxiwayName))
                && (tail.TotalDistanceFt >= SpotAlignmentRunFt(request.AircraftLengthFt));
            if ((destination.Type != GroundNodeType.Spot) || entersAlongLane)
            {
                tails.Add(new RampCutTail(target, tail));
            }
        }

        return tails;
    }

    /// <summary>The ramp nodes within <see cref="MaxCrossingFt"/> of <paramref name="target"/> a cut onto it may leave from.</summary>
    private static List<(GroundNode Node, double Ft)> RampCutOrigins(AirportGroundLayout layout, GroundNode target, HashSet<string> rampLanes) =>
        [
            .. layout
                .Nodes.Values.Where(n => (n.Id != target.Id) && IsCutEnd(n) && n.Edges.All(e => IsRampOrLaneEdge(e, rampLanes, null)))
                .Select(n => (Node: n, Ft: DistanceFt(n.Position, target.Position)))
                .Where(o => o.Ft <= MaxCrossingFt),
        ];

    /// <summary>A node a cut may start or end at: on a straight edge, not a stand, helipad or runway holding position, off every runway.</summary>
    private static bool IsCutEnd(GroundNode node) =>
        (node.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad or GroundNodeType.RunwayHoldShort))
        && node.Edges.Any(e => e is GroundEdge)
        && !AirportGroundLayout.HasRunwayCenterlineEdge(node);

    /// <summary>
    /// Every name <paramref name="edge"/> carries is RAMP, a ramp taxilane, or one of <paramref name="oneWayLanes"/>; an
    /// unnamed edge counts as ramp.
    /// </summary>
    private static bool IsRampOrLaneEdge(IGroundEdge edge, HashSet<string> rampLanes, IReadOnlySet<string>? oneWayLanes) =>
        !edge.IsRunwayCenterline
        && SegmentExpander
            .EdgeNames(edge)
            .All(n =>
                (n.Length == 0)
                || n.Equals("RAMP", StringComparison.OrdinalIgnoreCase)
                || rampLanes.Contains(n)
                || (oneWayLanes?.Contains(n) ?? false)
            );

    /// <summary>
    /// The edges within <paramref name="radiusFt"/> of <paramref name="center"/> a cut may not cross: every edge that is
    /// neither apron nor a ramp taxilane, and every edge touching a runway holding position (<see cref="CrossesForeignPavement"/>'s rule).
    /// </summary>
    private static List<IGroundEdge> ForeignEdgesNear(AirportGroundLayout layout, LatLon center, double radiusFt, HashSet<string> rampLanes) =>
        [
            .. layout.AllEdges.Where(e =>
                (TouchesHoldShort(e) || !(e.IsRamp || IsFamilyEdge(e, rampLanes)))
                && (GeoMath.DistanceToSegmentFt(center, e.Nodes[0].Position, e.Nodes[1].Position) <= radiusFt)
            ),
        ];

    /// <summary>
    /// The straight drive of <paramref name="cut"/> crosses no runway centreline, none of <paramref name="foreign"/> but the
    /// landing node's own edges, and passes within a wingtip buffer of no other aircraft on the ground nor of the stand one is
    /// parked on — a taxi across the apron blasts exhaust over the stands it passes (<see cref="FindLegObstacle"/>).
    /// </summary>
    private static bool IsClearRampCut(AirportGroundLayout layout, RampConfinedRouteRequest request, List<IGroundEdge> foreign, RampCut cut)
    {
        LatLon from = cut.Origin.Position;
        GroundNode target = cut.Tail.Target;
        if (layout.RunwayCenterlineBetween(from, target.Position))
        {
            return false;
        }

        if (
            FindLegObstacle(
                layout,
                request.Callsign,
                AircraftFootprint.ResolveWingspanFt(request.AircraftType) / 2.0,
                request.OtherGroundAircraft,
                from,
                target.Position
            ) is
            { } obstacle
        )
        {
            Log.RampConfinedCutToTheDrivePasses(cut.Origin.Id, target.Id, obstacle);
            return false;
        }

        return !foreign.Any(e =>
            !e.HasNode(target.Id) && (GeoMath.SegmentsIntersect(from, target.Position, e.Nodes[0].Position, e.Nodes[1].Position) is not null)
        );
    }

    /// <summary>The ramp-confined graph route from the start to <paramref name="origin"/>; an empty route when the start is the origin.</summary>
    private static TaxiRoute? RampCutHead(AirportGroundLayout layout, RampConfinedRouteRequest request, GroundNode origin) =>
        origin.Id == request.StartNodeId
            ? new TaxiRoute { Segments = [], HoldShortPoints = [] }
            : EndingAt(TaxiPathfinder.FindRampConfinedRoute(layout, request.StartNodeId, origin.Id, request.Category, request.WakeClass), origin.Id);

    /// <summary><paramref name="route"/> cut back to end at <paramref name="nodeId"/>; null when it never reaches it.</summary>
    private static TaxiRoute? EndingAt(TaxiRoute? route, int nodeId)
    {
        if ((route is null) || (route.Segments.Count == 0))
        {
            return route;
        }

        TaxiRoute ending = route.Segments[^1].ToNodeId == nodeId ? route : route.TruncateAt(nodeId);
        return ending.Segments[^1].ToNodeId == nodeId ? ending : null;
    }

    /// <summary>
    /// The drive turns off the head and onto the tail within the category's sharpest admissible turn, and head and tail
    /// imply at most one one-way lane between them.
    /// </summary>
    private static bool FitsRampCut(TaxiRoute head, RampCut cut, AircraftCategory category)
    {
        double maxTurnDeg = CategoryLimits.MaxHeadingChangeDeg(category);
        double cutBearingDeg = GeoMath.BearingTo(cut.Origin.Position, cut.Tail.Target.Position);
        bool leaves =
            (head.Segments.Count == 0) || (GeoMath.AbsBearingDifference(head.Segments[^1].Edge.ArrivalBearing, cutBearingDeg) <= maxTurnDeg);
        bool lands = GeoMath.AbsBearingDifference(cutBearingDeg, cut.Tail.Route.Segments[0].Edge.DepartureBearing) <= maxTurnDeg;
        int lanes = head.ImpliedLanes.Concat(cut.Tail.Route.ImpliedLanes).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        return leaves && lands && (lanes <= 1);
    }

    /// <summary>
    /// The head, the drive across the apron (named RAMP, so the broadcast sequence and the readback name only the lanes)
    /// and the tail, as one route.
    /// </summary>
    private static TaxiRoute BuildRampCutRoute(TaxiRoute head, RampCut cut, RampConfinedRouteRequest request)
    {
        TaxiRoute tail = cut.Tail.Route;
        TaxiRouteSegment crossing = VirtualNode.CreateSegment(cut.Origin, cut.Tail.Target, "RAMP");
        var route = new TaxiRoute
        {
            Segments = [.. head.Segments, crossing, .. tail.Segments],
            HoldShortPoints = [.. head.HoldShortPoints, .. tail.HoldShortPoints],
            Warnings = [.. head.Warnings.Concat(tail.Warnings).Distinct()],
            ImpliedLanes = [.. head.ImpliedLanes.Concat(tail.ImpliedLanes).Distinct(StringComparer.OrdinalIgnoreCase)],
            ClearanceTaxiways = head.ClearanceTaxiways,
        };
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.RampConfinedToNodeCuttingFtAcross(
                request.PlanLogLevel,
                request.Destination.Name ?? "(null)",
                head.Segments.Count == 0 ? "from the start" : head.ToSummary(),
                cut.Origin.Id,
                cut.CutFt,
                cut.Tail.Target.Id,
                tail.ToSummary()
            );
        }
        return route;
    }

    /// <summary>The clearance resolved so that it ends exactly at <paramref name="origin"/>, or null.</summary>
    private static TaxiRoute? ResolveHeadTo(
        AirportGroundLayout layout,
        int startNodeId,
        IReadOnlyList<string> path,
        GroundNode origin,
        ExplicitPathOptions options,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass
    )
    {
        var headOptions = new ExplicitPathOptions
        {
            StartPose = null,
            OccupiedTaxiway = options.OccupiedTaxiway,
            ImpliedLeadTaxiway = null,
            AircraftLengthFt = options.AircraftLengthFt,
            ExplicitHoldShorts = options.ExplicitHoldShorts,
            DestinationRunway = null,

            DestinationHintNode = origin,
            DiagnosticLog = options.DiagnosticLog,
            PathTurnHints = options.PathTurnHints,
            StartHeadingTrue = options.StartHeadingTrue,
        };
        TaxiRoute? head = TaxiPathfinder.ResolveExplicitPathDetailed(layout, startNodeId, [.. path], out _, headOptions, category, wakeClass);
        if (head is null)
        {
            return null;
        }

        if (head.Segments.Count == 0)
        {
            return startNodeId == origin.Id ? head : null;
        }

        if (head.Segments[^1].ToNodeId != origin.Id)
        {
            head = head.TruncateAt(origin.Id);
        }

        return head.Segments[^1].ToNodeId == origin.Id ? head : null;
    }

    private static RampLaneDestinationCutPlan BuildDestinationCutPlan(
        RampLaneDestinationCutRequest request,
        string lane,
        string destinationLane,
        GroundNode origin,
        GroundNode target,
        double crossingFt,
        TaxiRoute head,
        TaxiRoute tail
    )
    {
        GroundNode destination = request.Destination;

        // The crossing is apron, not the lane: named RAMP so the broadcast taxiway sequence and the readback stay
        // the clearance as issued ("V T TE"), and the client reconstructs the cut from the destination instead.
        TaxiRouteSegment crossing = VirtualNode.CreateSegment(origin, target, "RAMP");
        var route = new TaxiRoute
        {
            Segments = [.. head.Segments, crossing, .. tail.Segments],
            HoldShortPoints = [.. head.HoldShortPoints, .. tail.HoldShortPoints],
            Warnings = [.. head.Warnings, .. tail.Warnings],
            ImpliedLanes = [.. head.ImpliedLanes.Concat(tail.ImpliedLanes).Distinct(StringComparer.OrdinalIgnoreCase)],
            ClearanceTaxiways = head.ClearanceTaxiways,
            MandatoryConnectorCount = head.MandatoryConnectorCount + tail.MandatoryConnectorCount,
            DestinationParking = destination.Type == GroundNodeType.Spot ? null : destination.Name,
            DestinationSpot = destination.Type == GroundNodeType.Spot ? destination.Name : null,
        };
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.RepositionTaxiingToNodeCuttingAcross(request.PlanLogLevel, lane, origin.Id, destinationLane, target.Id, crossingFt, tail.ToSummary());
        }
        return new RampLaneDestinationCutPlan(origin, target, lane, destinationLane, crossingFt, route);
    }

    /// <summary>
    /// The graph tail brings the aircraft into a spot along the spot's own lane, with at least
    /// <see cref="SpotAlignmentRunFt"/> of run to straighten out on: the last edge is an edge of that lane
    /// ending at the spot node. A crossing that lands on the spot itself, or one node short of it, leaves the
    /// aircraft stopped on the marking at whatever heading the free-space leg happened to arrive on — which is
    /// across its own lane, not along it. Only spots are constrained; a gate is entered on its stand heading.
    /// </summary>
    /// <param name="destination">The stand or spot the clearance ends at.</param>
    /// <param name="destinationLane">The lane that destination sits on.</param>
    /// <param name="tail">The graph route from the crossing's landing point to the destination.</param>
    /// <param name="aircraftLengthFt">Fuselage length of the arriving aircraft, in feet.</param>
    /// <returns>True when the tail enters the spot along its lane with enough run.</returns>
    internal static bool EntersSpotAlongItsLane(GroundNode destination, string destinationLane, TaxiRoute tail, double aircraftLengthFt)
    {
        if (destination.Type != GroundNodeType.Spot)
        {
            return true;
        }

        if (tail.Segments.Count == 0)
        {
            return false;
        }

        TaxiRouteSegment last = tail.Segments[^1];
        return (last.ToNodeId == destination.Id)
            && last.Edge.Edge.MatchesTaxiway(destinationLane)
            && (tail.TotalDistanceFt >= SpotAlignmentRunFt(aircraftLengthFt));
    }

    /// <summary>
    /// The aircraft is off the movement area: at its stand (<paramref name="atParking"/>, which the phase knows),
    /// within <see cref="ParkedToleranceFt"/> of a parking node, or with apron or a ramp taxilane as the nearest
    /// straight taxi edge and no movement-area taxiway within its own half-span — an aircraft whose wing overhangs a
    /// movement-area taxiway is on the movement area, whatever lane lies nearer. A pushback earns nothing of its own:
    /// an aircraft pushed onto a taxiway is on that taxiway. Pavement is classified exactly as a tug move classifies
    /// it (<see cref="PavementClassifier.MovementAreaName"/>): an edge is movement area only when none of its names
    /// is RAMP or a ramp taxilane. A spot cleared from here is a line-up to leave the ramp
    /// (<see cref="TryPlanSpotLineUp"/>).
    /// </summary>
    /// <param name="layout">The airport the aircraft is on.</param>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="atParking">The aircraft is at its stand.</param>
    /// <param name="aircraftType">ICAO type designator; sets the half-span a movement-area taxiway must stay beyond.</param>
    /// <returns>True when the aircraft starts off the movement area.</returns>
    public static bool StartsOffMovementArea(AirportGroundLayout layout, LatLon position, bool atParking, string aircraftType)
    {
        if (atParking)
        {
            return true;
        }

        GroundNode? nearest = layout.FindNearestNode(position);
        if ((nearest is { Type: GroundNodeType.Parking }) && (DistanceFt(position, nearest.Position) <= ParkedToleranceFt))
        {
            return true;
        }

        return IsOffMovementArea(layout, position) && !IsNearMovementArea(layout, position, AircraftFootprint.ResolveWingspanFt(aircraftType) / 2.0);
    }

    /// <summary>The nearest straight taxi edge to <paramref name="position"/> is apron or a ramp taxilane, not movement area.</summary>
    private static bool IsOffMovementArea(AirportGroundLayout layout, LatLon position) =>
        (layout.FindNearestTaxiEdge(position) is { } edge)
        && (new PavementClassifier(layout, MovementAreaClassification.For(layout)).MovementAreaName(edge.Edge) is null);

    /// <summary>Some straight movement-area edge lies within <paramref name="rangeFt"/> of <paramref name="position"/>.</summary>
    private static bool IsNearMovementArea(AirportGroundLayout layout, LatLon position, double rangeFt)
    {
        var pavement = new PavementClassifier(layout, MovementAreaClassification.For(layout));
        foreach (IGroundEdge edge in layout.AllEdges)
        {
            if (
                (edge is GroundEdge)
                && (GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[1].Position) <= rangeFt)
                && (pavement.MovementAreaName(edge) is not null)
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Re-plan a spot arrival for an aircraft that starts off the movement area (see <see cref="StartsOffMovementArea"/>)
    /// so it lines up to leave the ramp (#456): a spot cleared from the ramp is where the aircraft waits to taxi out, so
    /// it arrives from the ramp side and stops facing along its lane toward the one end of that lane that joins a
    /// movement-area taxiway. SFO <c>TAXI T7A $7A</c> after a pushback off F8 resolves from T7A's north end straight
    /// down the lane, leaving the aircraft on the spot facing into the ramp; this plan instead drives across the apron
    /// to T7A on the ramp side of the spot, turns onto the lane in one quarter turn and pulls up the lane onto the spot,
    /// ending facing taxiway A.
    ///
    /// <para>The shape is a pilot's turn onto a lane: the aircraft drives across the apron to an approach point on the
    /// lane's perpendicular through the join, on its own side of the lane and <see cref="LineUpApproachRadii"/> turn
    /// radii out, runs straight in toward the lane, and turns ~90° onto it at the join, rolling out lined up. The join is
    /// the nearest lane node on the ramp side of the spot that leaves, after that turn's radius, at least
    /// <see cref="LineUpStraightFuselages"/> of a fuselage of straight before the nose-at-spot stop — a short, slow pull
    /// up to the marking (the taxi's own spot-approach crawl, <c>TaxiingPhase.SpotApproachSpeedKts</c>, covers the last
    /// half fuselage of it). Both free-space legs keep every guard of the other ramp cuts: together within
    /// <see cref="MaxCrossingFt"/>, no runway centerline, nothing crossed but apron and lanes of the spot lane's family —
    /// so no runway holding position and no movement-area taxiway (see <see cref="CrossesForeignPavement"/>) — and the
    /// approach point itself off the movement area — and each passes a wingtip buffer clear of every other aircraft on
    /// the ground and of every occupied stand. An aircraft already on a join's run-in finishes it rather than being sent
    /// back out to the approach point.</para>
    ///
    /// <para>An aircraft standing past the spot on the lane's exit side, at any distance off the lane, lines up from past
    /// the spot instead (<see cref="TryPlanFromPastTheSpot"/>): it joins the lane on the exit side, taxis along it
    /// past the spot to the first ramp-side lane node where its turn about fits, turns about there toward the side with
    /// room, and comes back down the lane onto the spot. An aircraft on the lane between the spot and its movement-area end,
    /// or one the client rebuilds from the spot itself with an empty resolved route, gets only the run-in exception: the
    /// past-spot line-up when it is already on that line-up's run-in, else nothing.</para>
    ///
    /// <para>Null — keep the resolved route — when the clearance names a taxiway beyond the spot lane's family, when the
    /// route already arrives toward the movement-area end, when the aircraft is on the lane between the spot and that end
    /// (or the route is empty) and not on a past-spot run-in, when the spot's lane does not have exactly one such end, or
    /// when no ramp-side join fits the turn and the straight inside the guards; each is logged at Debug.</para>
    /// </summary>
    /// <param name="layout">The airport the route was resolved on.</param>
    /// <param name="request">The aircraft, its resolved route and the spot it ends at.</param>
    /// <returns>The line-up route, or null.</returns>
    public static TaxiRoute? TryPlanSpotLineUp(AirportGroundLayout layout, SpotLineUpRequest request)
    {
        GroundNode spot = request.Spot;
        TaxiRoute route = request.Route;

        // An empty resolved route — the client rebuilding from the spot itself, where the pathfinder has nothing to
        // resolve — is planned only for an aircraft already on a past-spot line-up's run-in.
        bool emptyRoute = route.Segments.Count == 0;
        if ((spot.Type != GroundNodeType.Spot) || (!emptyRoute && (route.Segments[^1].ToNodeId != spot.Id)))
        {
            return null;
        }

        if (FindSpotLaneEnds(layout, spot) is not { } ends)
        {
            return null;
        }

        HashSet<string> family = LaneFamily(layout, ends.Lane);
        double halfSpanFt = AircraftFootprint.ResolveWingspanFt(request.AircraftType) / 2.0;
        if (LineUpRefusal(request, ends, family) is { } refusal)
        {
            Log.SpotLineUpToKeepingTheRouteAs(request.Callsign, spot.Name, refusal);
            return null;
        }

        double turnRadiusFt = CategoryPerformance.MainGearTurnRadiusFt(request.Category, request.AircraftType);
        double minimumRunFt = turnRadiusFt + (request.AircraftLengthFt / 2.0) + (LineUpStraightFuselages * request.AircraftLengthFt);
        List<LineUpJoin> joins = FindLineUpJoins(layout, request, ends, minimumRunFt);
        var planning = new LineUpPlanning(layout, request, family, halfSpanFt, LineUpApproachRadii * turnRadiusFt);
        if (TryDecideFromPastTheSpot(planning, new LineUpLane(ends, joins, minimumRunFt, turnRadiusFt), emptyRoute, out TaxiRoute? pastSpot))
        {
            return pastSpot;
        }

        if ((TryRejoinRunIn(planning, joins) ?? TryPlanFromApproach(planning, joins)) is { } lineUp)
        {
            return lineUp;
        }

        Log.SpotLineUpNoNodeOnTheRamp(ends.Lane, spot.Name, minimumRunFt, MaxCrossingFt);
        return null;
    }

    /// <summary>A ramp-side lane node a line-up can join, its run along the lane from the spot, and the lane route from it to the spot.</summary>
    private sealed record LineUpJoin(GroundNode Join, double RunFt, TaxiRoute Tail);

    /// <summary>The inputs every join of one line-up is tried against.</summary>
    /// <param name="Layout">The airport.</param>
    /// <param name="Request">The line-up request.</param>
    /// <param name="Family">The spot lane's family: the lanes a free-space leg may cross.</param>
    /// <param name="HalfSpanFt">The aircraft's half wingspan, feet.</param>
    /// <param name="OffsetFt">How far out from the lane the approach point sits, feet.</param>
    private sealed record LineUpPlanning(
        AirportGroundLayout Layout,
        SpotLineUpRequest Request,
        HashSet<string> Family,
        double HalfSpanFt,
        double OffsetFt
    );

    /// <summary>The spot's lane as one line-up sees it.</summary>
    /// <param name="Ends">The lane's ends either side of the spot.</param>
    /// <param name="Joins">The ramp-side lane nodes a line-up can join, nearest the spot first.</param>
    /// <param name="MinimumRunFt">The least run of lane back to the spot a join must leave, feet.</param>
    /// <param name="TurnRadiusFt">The aircraft type's main-gear turn radius (its category's, raised by its wheelbase), feet.</param>
    private sealed record LineUpLane(SpotLaneEnds Ends, List<LineUpJoin> Joins, double MinimumRunFt, double TurnRadiusFt);

    /// <summary>
    /// Whether the aircraft's place on the exit side of the spot decides the line-up, and how (<paramref name="route"/>):
    /// the past-spot line-up when it plans (<see cref="TryPlanFromPastTheSpot"/>), or null — keep the resolved route — for
    /// an aircraft on the lane between the spot and its movement-area end (<see cref="IsOnExitStretch"/>) or with an
    /// <paramref name="emptyRoute"/>, which re-planning past the spot would turn round: those plan only a past-spot
    /// line-up whose run-in they are already on. False — the ramp-side joins decide — otherwise.
    /// </summary>
    private static bool TryDecideFromPastTheSpot(LineUpPlanning planning, LineUpLane lane, bool emptyRoute, out TaxiRoute? route)
    {
        SpotLineUpRequest request = planning.Request;
        bool runInOnly = emptyRoute || IsOnExitStretch(request.Position, request.Spot, lane.Ends, planning.HalfSpanFt);
        route = TryPlanFromPastTheSpot(planning, lane, runInOnly);
        if ((route is not null) || !runInOnly)
        {
            return route is not null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpotLineUpToAndNotOnA(
                request.Callsign,
                request.Spot.Name,
                emptyRoute ? "no route resolved" : $"the aircraft is on {lane.Ends.Lane} between the spot and the movement area"
            );
        }
        return true;
    }

    /// <summary>
    /// Why a line-up is not planned for this clearance, or null when it may be: the clearance names a taxiway beyond the
    /// spot lane's family (the #454 rule — every named taxiway is taxied for real), the resolved route already arrives
    /// toward the movement area. An aircraft on the lane between the spot and its movement-area end is refused after the
    /// past-spot line-up has had its chance to finish its own run-in (<see cref="TryPlanSpotLineUp"/>).
    /// </summary>
    private static string? LineUpRefusal(SpotLineUpRequest request, SpotLaneEnds ends, HashSet<string> family)
    {
        if (request.ClearedTaxiways.FirstOrDefault(t => !family.Contains(t)) is { } named)
        {
            return $"the clearance names {named}, not only {ends.Lane} or its family";
        }

        if (ArrivesToward(request.Route, ends.ExitBearingDeg))
        {
            return $"the route already arrives along {ends.Lane} toward the movement area";
        }

        return null;
    }

    /// <summary>
    /// The aircraft's nearest point on the spot's lane lies between the spot and the lane's movement-area end, within
    /// its own half-span of the lane's centreline.
    /// </summary>
    private static bool IsOnExitStretch(LatLon position, GroundNode spot, SpotLaneEnds ends, double halfSpanFt)
    {
        double exitFt = DistanceToLaneFt(position, spot, ends.ExitSide);
        return (exitFt <= halfSpanFt) && (exitFt < DistanceToLaneFt(position, spot, ends.RampSide));
    }

    /// <summary>
    /// The closest <paramref name="position"/> comes to the lane walked from <paramref name="spot"/> through
    /// <paramref name="nodes"/>, feet.
    /// </summary>
    private static double DistanceToLaneFt(LatLon position, GroundNode spot, List<(GroundNode Node, double RunFt)> nodes)
    {
        double closestFt = double.PositiveInfinity;
        LatLon from = spot.Position;
        foreach ((GroundNode node, double _) in nodes)
        {
            closestFt = Math.Min(closestFt, GeoMath.DistanceToSegmentFt(position, from, node.Position));
            from = node.Position;
        }

        return closestFt;
    }

    /// <summary>
    /// The ramp-side lane nodes, nearest the spot first, with at least <paramref name="minimumRunFt"/> of lane before the
    /// spot and a lane route from them that enters the spot along its lane toward the movement area.
    /// </summary>
    private static List<LineUpJoin> FindLineUpJoins(AirportGroundLayout layout, SpotLineUpRequest request, SpotLaneEnds ends, double minimumRunFt)
    {
        var joins = new List<LineUpJoin>();
        foreach ((GroundNode join, double runFt) in ends.RampSide.Where(n => n.RunFt >= minimumRunFt))
        {
            TaxiRoute? tail = TaxiPathfinder.FindRoute(layout, join.Id, request.Spot.Id, request.Category, request.WakeClass);
            if (
                (tail is not null)
                && EntersSpotAlongItsLane(request.Spot, ends.Lane, tail, request.AircraftLengthFt)
                && ArrivesToward(tail, ends.ExitBearingDeg)
            )
            {
                joins.Add(new LineUpJoin(join, runFt, tail));
            }
        }

        return joins;
    }

    /// <summary>
    /// The line-up the aircraft is already flying, when it is on one's run-in: within its half-span of the straight in
    /// from the approach point to the join, past the approach point and short of the join. Planning afresh from there
    /// would send it back out to the approach point; this finishes the run-in instead. Null when it is on no run-in.
    /// </summary>
    private static TaxiRoute? TryRejoinRunIn(LineUpPlanning planning, List<LineUpJoin> joins)
    {
        LatLon position = planning.Request.Position;
        foreach (LineUpJoin join in joins)
        {
            LatLon approach = ApproachPoint(position, join.Join, join.Tail.Segments[0].Edge.DepartureBearing, planning.OffsetFt);
            if (IsOnRunIn(planning, approach, join.Join) && (FindObstacle(planning, position, join.Join.Position) is null))
            {
                return BuildSpotLineUp(planning.Request, null, join);
            }
        }

        return null;
    }

    /// <summary>
    /// The aircraft is on the straight in from <paramref name="approach"/> to <paramref name="join"/>: within its
    /// half-span of it, past the approach point and short of the join.
    /// </summary>
    private static bool IsOnRunIn(LineUpPlanning planning, LatLon approach, GroundNode join)
    {
        LatLon position = planning.Request.Position;
        var inbound = new TrueHeading(GeoMath.BearingTo(approach, join.Position));
        double crossFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, approach, inbound)) * GeoMath.FeetPerNm;
        double alongFt = GeoMath.AlongTrackDistanceNm(position, approach, inbound) * GeoMath.FeetPerNm;
        return (crossFt <= planning.HalfSpanFt)
            && (alongFt > 0.0)
            && (alongFt < DistanceFt(approach, join.Position) - AirportGroundLayout.AtNodeToleranceFt);
    }

    /// <summary>
    /// The line-up for an aircraft standing past the spot on its exit side — between the spot and the lane's
    /// movement-area end, at any distance off the lane: it joins the lane on the exit side, taxis along it
    /// into the ramp past the spot, turns about at the first ramp-side join where its turn about fits
    /// (<see cref="FindTurnAbout"/>), and lines up back along the lane onto the spot, the line-up's own nose-at-spot
    /// stop. It never loops out toward the movement area to come back in from the ramp side.
    ///
    /// <para>The lane is joined one main-gear turn radius out from the spot (or where the aircraft stands abeam,
    /// if nearer), so the quarter turn onto the lane rolls out at the spot; the drive to it is the ramp-side line-up's:
    /// an approach point <see cref="LineUpPlanning.OffsetFt"/> out on the lane's perpendicular there, then straight in,
    /// with every guard of <see cref="IsDrivableApproach"/> and <see cref="FindObstacle"/>. The join and the approach
    /// point both lie no further toward the movement area than the aircraft itself, so the drive never closes on the
    /// taxiway the lane exits onto.</para>
    ///
    /// <para>Null — leaving the ramp-side line-up to plan — when the aircraft is not past the spot on the exit side, the
    /// type has no join to turn about at, the lane walk out to it leaves the lane, or the drive to the lane is refused;
    /// each is logged at Debug. With <paramref name="runInOnly"/> — the aircraft stands within its half-span of the lane
    /// between the spot and the movement area — only a line-up whose run-in it is already on is planned.</para>
    /// </summary>
    private static TaxiRoute? TryPlanFromPastTheSpot(LineUpPlanning planning, LineUpLane lane, bool runInOnly)
    {
        SpotLineUpRequest request = planning.Request;
        SpotLaneEnds ends = lane.Ends;
        double alongFt = AlongExitFt(request.Position, request.Spot, ends);
        if ((alongFt <= 0.0) || (alongFt >= ends.ExitSide[^1].RunFt))
        {
            return null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.SpotLineUpStandsFtPastTowardThe(
                request.Callsign,
                alongFt,
                request.Spot.Name,
                DistanceToLaneFt(request.Position, request.Spot, ends.ExitSide),
                ends.Lane
            );
        }
        if (
            (FindTurnAbout(planning, ends.Lane, lane.Joins, lane.MinimumRunFt) is not { } turn)
            || (OutboundAlongLane(planning.Layout, request, ends.Lane, turn) is not { } outbound)
            || (PastSpotLead(planning, ends, Math.Min(lane.TurnRadiusFt, alongFt), runInOnly) is not { } lead)
        )
        {
            return null;
        }

        TaxiRoute route = AssembleLineUp(request, [.. lead, .. outbound.Segments], turn);
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.SpotLineUpLiningUpOnFromPast(
                request.PlanLogLevel,
                request.Callsign,
                request.Spot.Name ?? "(null)",
                lead.Count,
                lead.Sum(l => l.Edge.DistanceNm) * GeoMath.FeetPerNm,
                ends.Lane,
                outbound.TotalDistanceFt,
                turn.Join.Id,
                turn.Tail.ToSummary()
            );
        }
        return route;
    }

    /// <summary>How far <paramref name="position"/> lies along the spot's lane from the spot toward its movement-area end, feet.</summary>
    private static double AlongExitFt(LatLon position, GroundNode spot, SpotLaneEnds ends) =>
        GeoMath.AlongTrackDistanceNm(position, spot.Position, new TrueHeading(ends.ExitBearingDeg)) * GeoMath.FeetPerNm;

    /// <summary>
    /// Where a line-up from past the spot turns about: the first ramp-side join, nearest the spot, at which the type's
    /// turn about fits — its wingtip circle, the type's turn-about radius (<see cref="TurnAboutFit.EvaluateAt"/>, the
    /// radius the navigator draws the turn about on) plus its half-span, centred on the node, stays clear of every other
    /// taxiway's centreline (<see cref="NearestOtherCentrelineFt"/>). Every join already leaves the
    /// <paramref name="minimumRunFt"/> of lane back to the spot that the turn's roll-out and the straight pull need. A
    /// ramp is apron, not a taxiway of the type's design group, so the design group's half-width does not bound it.
    /// Null when the turn about fits at none.
    /// </summary>
    private static LineUpJoin? FindTurnAbout(LineUpPlanning planning, string lane, List<LineUpJoin> joins, double minimumRunFt)
    {
        SpotLineUpRequest request = planning.Request;
        foreach (LineUpJoin join in joins)
        {
            TurnAboutFitResult fit = TurnAboutFit.EvaluateAt(request.AircraftType, request.Category, planning.Layout, join.Join.Position, null);
            double reachFt = fit.RadiusFt + planning.HalfSpanFt;
            double roomFt = NearestOtherCentrelineFt(planning.Layout, join.Join.Position, lane);
            if (roomFt >= reachFt)
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.SpotLineUpTurnAboutAtNodeThe(
                        join.Join.Id,
                        request.Spot.Name ?? "(null)",
                        join.RunFt,
                        minimumRunFt,
                        roomFt,
                        request.AircraftType,
                        reachFt,
                        fit.RadiusFt
                    );
                }
                return join;
            }
        }

        Log.SpotLineUpAFitsATurnAbout(request.AircraftType, joins.Count, request.Spot.Name);
        return null;
    }

    /// <summary>
    /// The distance from <paramref name="position"/> to the nearest straight centreline of any taxiway or taxilane
    /// other than <paramref name="lane"/> — apron (RAMP) edges are no centreline — in feet; infinity when there is none.
    /// </summary>
    internal static double NearestOtherCentrelineFt(AirportGroundLayout layout, LatLon position, string lane)
    {
        double nearestFt = double.PositiveInfinity;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (edge.MatchesTaxiway(lane) || edge.TaxiwayName.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            nearestFt = Math.Min(nearestFt, GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[1].Position));
        }

        return nearestFt;
    }

    /// <summary>The lane route from the spot out to <paramref name="turn"/>'s node; null, logged, when it leaves the lane.</summary>
    private static TaxiRoute? OutboundAlongLane(AirportGroundLayout layout, SpotLineUpRequest request, string lane, LineUpJoin turn)
    {
        TaxiRoute? outbound = TaxiPathfinder.FindRoute(layout, request.Spot.Id, turn.Join.Id, request.Category, request.WakeClass);
        if ((outbound is null) || (outbound.Segments.Count == 0) || outbound.Segments.Any(s => !s.Edge.Edge.MatchesTaxiway(lane)))
        {
            Log.SpotLineUpNoRouteAlongFromOut(lane, request.Spot.Name, turn.Join.Id);
            return null;
        }

        return outbound;
    }

    /// <summary>
    /// The drive from where the aircraft stands onto the lane <paramref name="joinFt"/> out from the spot toward the
    /// movement area, then down the lane onto the spot: through the approach point on the lane's perpendicular there, or
    /// straight in when the aircraft is already on that run-in. Null, logged, when the drive is refused or passes another
    /// aircraft.
    /// </summary>
    private static List<TaxiRouteSegment>? PastSpotLead(LineUpPlanning planning, SpotLaneEnds ends, double joinFt, bool runInOnly)
    {
        SpotLineUpRequest request = planning.Request;
        LatLon joinPoint = GeoMath.ProjectPoint(request.Spot.Position, new TrueHeading(ends.ExitBearingDeg), joinFt / GeoMath.FeetPerNm);
        GroundNode join = VirtualNode.Create(joinPoint.Lat, joinPoint.Lon);
        GroundNode start = VirtualNode.Create(request.Position.Lat, request.Position.Lon);
        LatLon approach = ApproachPoint(request.Position, join, (ends.ExitBearingDeg + 180.0) % 360.0, planning.OffsetFt);
        List<TaxiRouteSegment> lead;
        if (IsOnRunIn(planning, approach, join))
        {
            lead = [VirtualNode.CreateSegment(start, join, "RAMP")];
        }
        else if (
            !runInOnly
            && IsDrivableApproach(planning.Layout, request.Position, approach, join, planning.Family)
            && ((FindObstacle(planning, request.Position, approach) ?? FindObstacle(planning, approach, joinPoint)) is null)
        )
        {
            GroundNode approachNode = VirtualNode.Create(approach.Lat, approach.Lon);
            lead = [VirtualNode.CreateSegment(start, approachNode, "RAMP"), VirtualNode.CreateSegment(approachNode, join, "RAMP")];
        }
        else
        {
            Log.SpotLineUpTheDriveOntoFtPast(ends.Lane, joinFt, request.Spot.Name);
            return null;
        }

        lead.Add(VirtualNode.CreateSegment(join, request.Spot, ends.Lane));
        return lead;
    }

    /// <summary>
    /// The line-up through the first join whose drive — across the apron to its approach point and straight in to the
    /// join — the ramp cuts allow and passes clear of every other aircraft on the ground; null when none does.
    /// </summary>
    private static TaxiRoute? TryPlanFromApproach(LineUpPlanning planning, List<LineUpJoin> joins)
    {
        LatLon position = planning.Request.Position;
        foreach (LineUpJoin join in joins)
        {
            LatLon approach = ApproachPoint(position, join.Join, join.Tail.Segments[0].Edge.DepartureBearing, planning.OffsetFt);
            if (!IsDrivableApproach(planning.Layout, position, approach, join.Join, planning.Family))
            {
                continue;
            }

            if ((FindObstacle(planning, position, approach) ?? FindObstacle(planning, approach, join.Join.Position)) is { } obstacle)
            {
                Log.SpotLineUpJoinAFreeSpaceLeg(join.Join.Id, obstacle);
                continue;
            }

            return BuildSpotLineUp(planning.Request, approach, join);
        }

        return null;
    }

    /// <summary>
    /// The first other aircraft on the ground, or the stand one is parked on, that the straight leg from
    /// <paramref name="from"/> to <paramref name="to"/> passes within the aircraft's half-span, the other's half-span
    /// and <see cref="GroundOutlineSweep.WingtipBufferFt"/> of; null when it passes clear of all of them. Empty stands
    /// are no obstacle. One the aircraft already stands that close to is an obstacle only when the leg closes on it.
    /// </summary>
    private static string? FindObstacle(LineUpPlanning planning, LatLon from, LatLon to) =>
        FindLegObstacle(planning.Layout, planning.Request.Callsign, planning.HalfSpanFt, planning.Request.OtherGroundAircraft, from, to);

    /// <summary>
    /// The first other aircraft on the ground, or the stand one is parked on, that the straight leg from
    /// <paramref name="from"/> to <paramref name="to"/> passes within <paramref name="ownHalfSpanFt"/>, the other's
    /// half-span and <see cref="GroundOutlineSweep.WingtipBufferFt"/> of; null when it passes clear of all of them. Empty
    /// stands are no obstacle. One the leg already starts that close to is an obstacle only when the leg closes on it: a
    /// leg leaving a neighbour abeam opens instead. Three callers, one rule: the spot line-up's free-space legs, the
    /// ramp-confined cut, and the taxi start pick (<see cref="AirportGroundLayout.FindTaxiStartNode"/>).
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="callsign">The moving aircraft's callsign; tells it apart from itself in <paramref name="others"/>.</param>
    /// <param name="ownHalfSpanFt">The moving aircraft's half wingspan, feet.</param>
    /// <param name="others">Every aircraft on the ground the caller can see.</param>
    /// <param name="from">The leg's start.</param>
    /// <param name="to">The leg's end.</param>
    /// <returns>The blocking aircraft or stand, or null.</returns>
    internal static string? FindLegObstacle(
        AirportGroundLayout layout,
        string callsign,
        double ownHalfSpanFt,
        IReadOnlyList<NeighbourCandidate> others,
        LatLon from,
        LatLon to
    )
    {
        foreach (NeighbourCandidate other in others)
        {
            if (string.Equals(other.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            double clearFt = ownHalfSpanFt + (AircraftFootprint.ResolveWingspanFt(other.AircraftType) / 2.0) + GroundOutlineSweep.WingtipBufferFt;
            if (LegCloses(from, to, other.Position, clearFt))
            {
                return other.Callsign;
            }

            if (
                (other.StandName is { } standName)
                && (layout.FindParkingByName(standName) is { } stand)
                && LegCloses(from, to, stand.Position, clearFt)
            )
            {
                return $"stand {standName} ({other.Callsign})";
            }
        }

        return null;
    }

    /// <summary>The leg passes within <paramref name="clearFt"/> of <paramref name="obstacle"/>, closer than it starts.</summary>
    private static bool LegCloses(LatLon from, LatLon to, LatLon obstacle, double clearFt)
    {
        double closestFt = GeoMath.DistanceToSegmentFt(obstacle, from, to);
        return (closestFt < clearFt) && (closestFt < DistanceFt(from, obstacle) - 1.0);
    }

    /// <summary>The route's last segment runs within <see cref="LineUpToleranceDeg"/> of <paramref name="bearingDeg"/>.</summary>
    private static bool ArrivesToward(TaxiRoute route, double bearingDeg) =>
        (route.Segments.Count > 0) && (GeoMath.AbsBearingDifference(route.Segments[^1].Edge.ArrivalBearing, bearingDeg) <= LineUpToleranceDeg);

    /// <summary>
    /// The point on the lane's perpendicular through <paramref name="join"/>, <paramref name="offsetFt"/> out on the
    /// side of the lane the aircraft stands on, from which a straight run in meets the lane square at the join.
    /// </summary>
    private static LatLon ApproachPoint(LatLon position, GroundNode join, double laneBearingDeg, double offsetFt)
    {
        LatLon right = GeoMath.ProjectPoint(join.Position, new TrueHeading((laneBearingDeg + 90.0) % 360.0), offsetFt / GeoMath.FeetPerNm);
        LatLon left = GeoMath.ProjectPoint(join.Position, new TrueHeading((laneBearingDeg + 270.0) % 360.0), offsetFt / GeoMath.FeetPerNm);
        return DistanceFt(position, right) <= DistanceFt(position, left) ? right : left;
    }

    /// <summary>
    /// The drive from <paramref name="from"/> through <paramref name="approach"/> to <paramref name="join"/> is one the
    /// ramp cuts allow: together within <see cref="MaxCrossingFt"/>, onto no runway, with the approach point off the
    /// movement area, and each leg across no runway centerline and over nothing but apron and family lanes.
    /// </summary>
    private static bool IsDrivableApproach(AirportGroundLayout layout, LatLon from, LatLon approach, GroundNode join, HashSet<string> family)
    {
        double driveFt = DistanceFt(from, approach) + DistanceFt(approach, join.Position);
        if ((driveFt > MaxCrossingFt) || AirportGroundLayout.HasRunwayCenterlineEdge(join) || !IsOffMovementArea(layout, approach))
        {
            Log.SpotLineUpJoinTheFtDriveThrough(join.Id, driveFt);
            return false;
        }

        GroundNode approachNode = VirtualNode.Create(approach.Lat, approach.Lon);
        return IsClearLeg(layout, from, approachNode, family) && IsClearLeg(layout, approach, join, family);
    }

    /// <summary>The straight leg crosses no runway centerline and nothing but apron and family lanes.</summary>
    private static bool IsClearLeg(AirportGroundLayout layout, LatLon from, GroundNode target, HashSet<string> family) =>
        !layout.RunwayCenterlineBetween(from, target.Position) && !CrossesForeignPavement(layout, from, target, family);

    /// <summary>
    /// The line-up route: across the apron to <paramref name="approach"/> and straight in to the join (or, with no
    /// approach point, straight in from where the aircraft is), then up the lane onto the spot. The resolved route's
    /// explicit hold-shorts and warnings carry over — the clearance's own instructions survive the re-plan.
    /// </summary>
    private static TaxiRoute BuildSpotLineUp(SpotLineUpRequest request, LatLon? approach, LineUpJoin join)
    {
        // The free-space legs are apron, not the lane: named RAMP so the broadcast taxiway sequence and the readback
        // stay the clearance as issued.
        GroundNode start = VirtualNode.Create(request.Position.Lat, request.Position.Lon);
        List<TaxiRouteSegment> legs = [];
        if (approach is { } approachPoint)
        {
            GroundNode approachNode = VirtualNode.Create(approachPoint.Lat, approachPoint.Lon);
            legs.Add(VirtualNode.CreateSegment(start, approachNode, "RAMP"));
            legs.Add(VirtualNode.CreateSegment(approachNode, join.Join, "RAMP"));
        }
        else
        {
            legs.Add(VirtualNode.CreateSegment(start, join.Join, "RAMP"));
        }

        TaxiRoute route = AssembleLineUp(request, legs, join);
        if (Log.IsEnabled(request.PlanLogLevel))
        {
            Log.SpotLineUpLiningUpOnToLeave(
                request.PlanLogLevel,
                request.Callsign,
                request.Spot.Name ?? "(null)",
                legs.Count,
                legs.Sum(l => l.Edge.DistanceNm) * GeoMath.FeetPerNm,
                join.Join.Id,
                join.RunFt,
                join.Tail.ToSummary()
            );
        }
        return route;
    }

    /// <summary>
    /// The line-up route: <paramref name="lead"/>, then <paramref name="join"/>'s lane tail onto the spot, where the
    /// pull starts. The resolved route's explicit hold-shorts and warnings carry over — the clearance's own instructions
    /// survive the re-plan.
    /// </summary>
    private static TaxiRoute AssembleLineUp(SpotLineUpRequest request, List<TaxiRouteSegment> lead, LineUpJoin join)
    {
        TaxiRoute resolved = request.Route;
        var tailNodes = join.Tail.HoldShortPoints.Select(h => h.NodeId).ToHashSet();
        List<TaxiRouteSegment> segments = [.. lead, .. join.Tail.Segments];
        return new TaxiRoute
        {
            Segments = segments,
            HoldShortPoints =
            [
                .. join.Tail.HoldShortPoints,
                .. resolved.HoldShortPoints.Where(h => (h.Reason == HoldShortReason.ExplicitHoldShort) && !tailNodes.Contains(h.NodeId)),
            ],
            Warnings = [.. resolved.Warnings, .. join.Tail.Warnings.Where(w => !resolved.Warnings.Contains(w))],
            ImpliedLanes = [.. resolved.ImpliedLanes.Concat(join.Tail.ImpliedLanes).Distinct(StringComparer.OrdinalIgnoreCase)],
            ClearanceTaxiways = resolved.ClearanceTaxiways,
            MandatoryConnectorCount = join.Tail.MandatoryConnectorCount,
            DestinationSpot = request.Spot.Name,
            // The pull starts where the tail does, after however many segments lead to it.
            SpotLineUpPullFromSegment = segments.Count - join.Tail.Segments.Count,
        };
    }

    /// <summary>
    /// A spot's own lane seen from the spot: the lane's name, the bearing from the spot toward its one movement-area
    /// end, the lane nodes toward that end (the last one on the movement area) and the lane nodes on the other side,
    /// each with its run along the lane from the spot, nearest first.
    /// </summary>
    private sealed record SpotLaneEnds(
        string Lane,
        double ExitBearingDeg,
        List<(GroundNode Node, double RunFt)> ExitSide,
        List<(GroundNode Node, double RunFt)> RampSide
    );

    /// <summary>
    /// Walk the spot's lane both ways from the spot. Null, logged, unless the spot sits mid-lane on one ramp taxilane
    /// (two straight edges of it) and exactly one of the two directions reaches movement-area pavement.
    /// </summary>
    private static SpotLaneEnds? FindSpotLaneEnds(AirportGroundLayout layout, GroundNode spot)
    {
        var laneEdges = spot.Edges.Where(e => e is GroundEdge).ToList();
        var names = laneEdges.Select(e => e.TaxiwayName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if ((laneEdges.Count != 2) || (names.Count != 1) || !IsRampTaxilane(layout, names[0]))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.SpotLineUpDoesNotSitMidLane(spot.Name, string.Join(", ", names));
            }
            return null;
        }

        string lane = names[0];
        var pavement = new PavementClassifier(layout, MovementAreaClassification.For(layout));
        var walks = laneEdges.Select(e => (Edge: e, Walk: WalkLane(spot, e, lane, pavement))).ToList();
        var exits = walks.Where(w => w.Walk.ReachesMovementArea).ToList();
        if (exits.Count != 1)
        {
            Log.SpotLineUpJoinsTheMovementAreaAt(lane, exits.Count, spot.Name);
            return null;
        }

        double exitBearingDeg = GeoMath.BearingTo(spot.Position, exits[0].Edge.OtherNode(spot).Position);
        return new SpotLaneEnds(lane, exitBearingDeg, exits[0].Walk.Nodes, walks.First(w => !w.Walk.ReachesMovementArea).Walk.Nodes);
    }

    /// <summary>
    /// The lane nodes walked from a spot in one direction, with their run from the spot, and whether the walk met the
    /// movement area.
    /// </summary>
    private sealed record LaneWalk(List<(GroundNode Node, double RunFt)> Nodes, bool ReachesMovementArea);

    /// <summary>
    /// Follow <paramref name="lane"/>'s straight edges from <paramref name="spot"/> out along <paramref name="first"/>,
    /// taking the straightest continuation at each node, until a node touches movement-area pavement (the lane's
    /// movement-area end) or the lane ends on the ramp.
    /// </summary>
    private static LaneWalk WalkLane(GroundNode spot, IGroundEdge first, string lane, PavementClassifier pavement)
    {
        var nodes = new List<(GroundNode Node, double RunFt)>();
        var visited = new HashSet<int> { spot.Id };
        GroundNode from = spot;
        IGroundEdge? edge = first;
        double runFt = 0.0;
        while (edge is not null)
        {
            GroundNode node = edge.OtherNode(from);
            if (!visited.Add(node.Id))
            {
                break;
            }

            runFt += edge.DistanceNm * GeoMath.FeetPerNm;
            nodes.Add((node, runFt));
            if (node.Edges.Any(e => pavement.MovementAreaName(e) is not null))
            {
                return new LaneWalk(nodes, true);
            }

            IGroundEdge arrivedOn = edge;
            double inDeg = GeoMath.BearingTo(from.Position, node.Position);
            edge = node
                .Edges.Where(e => (e != arrivedOn) && (e is GroundEdge) && e.MatchesTaxiway(lane))
                .MinBy(e => GeoMath.AbsBearingDifference(inDeg, GeoMath.BearingTo(node.Position, e.OtherNode(node).Position)));
            from = node;
        }

        return new LaneWalk(nodes, false);
    }

    private static bool HasStraightEdgeOf(GroundNode node, string lane) => node.Edges.Any(e => (e is GroundEdge) && e.MatchesTaxiway(lane));

    /// <summary>
    /// The resolver could not get onto <paramref name="lane"/>: either it said so outright (no bridge onto the
    /// first taxiway), or — from mid-lane, where it first tries a connector detour around the missing leg — it
    /// ran out of route before the destination without ever naming another taxiway as the culprit. A failure
    /// that blames a later taxiway ("A does not reach 28L") is never a lane problem. Other unnamed dead ends
    /// (a node reference that does not exist, no hold-short for the runway) reach the geometry gates and then
    /// fail again when the tail is re-resolved from the lane, so they cannot produce a cut.
    /// </summary>
    private static bool IsLaneUnreachableFailure(PathfindingFailure failure, string lane)
    {
        bool blamesLane = string.Equals(failure.InfeasibleTaxiway, lane, StringComparison.OrdinalIgnoreCase);
        return failure.Kind switch
        {
            FailureKind.TaxiwayNotConnected => blamesLane,
            FailureKind.DestinationUnreachable => blamesLane || (failure.InfeasibleTaxiway is null),
            _ => false,
        };
    }

    /// <summary>
    /// A non-movement ramp taxilane. Defers to the layout's <see cref="MovementAreaClassification"/>, which holds the
    /// rules and the airport sidecar's overrides; the tug planner reads the same verdict.
    /// </summary>
    public static bool IsRampTaxilane(AirportGroundLayout layout, string name) => MovementAreaClassification.For(layout).IsRampTaxilane(name);

    /// <summary>Two distinct ramp-taxilane names on one ramp: same leading letter (<c>TE</c> / <c>TC</c>, <c>M3</c> / <c>M5</c>).</summary>
    public static bool AreSiblingLanes(string a, string b) => SameLaneFamily(a, b) && !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Both names have the taxilane form and share their leading letter — the same lane counts, since an aircraft
    /// already reported on the cleared lane (or on its stub) may still need the cut to pick up its painted line.
    /// </summary>
    private static bool SameLaneFamily(string a, string b) =>
        HasTaxilaneNameForm(a) && HasTaxilaneNameForm(b) && (char.ToUpperInvariant(a[0]) == char.ToUpperInvariant(b[0]));

    /// <summary>
    /// Leading letters, then at most one digit run, then an optional trailing letter group, and nothing else:
    /// <c>TE</c>, <c>M3</c>, <c>T5A</c>, <c>T41E</c>. A bare single letter (<c>A</c>) is a taxiway, not a lane;
    /// a second digit run (<c>T5A6</c>) or any non-alphanumeric character disqualifies the name.
    /// </summary>
    private static bool HasTaxilaneNameForm(string name)
    {
        int i = 0;
        while ((i < name.Length) && char.IsAsciiLetter(name[i]))
        {
            i++;
        }

        int letters = i;
        if (letters == 0)
        {
            return false;
        }

        while ((i < name.Length) && char.IsAsciiDigit(name[i]))
        {
            i++;
        }

        int digits = i - letters;

        while ((i < name.Length) && char.IsAsciiLetter(name[i]))
        {
            i++;
        }

        if (i != name.Length)
        {
            return false;
        }

        return (letters >= 2) || (digits > 0);
    }

    /// <summary>The lane itself plus every ramp taxilane sharing its leading letter — the pavement one ramp is made of.</summary>
    private static HashSet<string> LaneFamily(AirportGroundLayout layout, string lane)
    {
        var family = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { lane };
        foreach (string name in layout.AllTaxiwayNames)
        {
            if (AreSiblingLanes(lane, name) && IsRampTaxilane(layout, name))
            {
                family.Add(name);
            }
        }

        return family;
    }

    /// <summary>
    /// The lane the aircraft is on now and whether it is rolling along it. A reported current taxiway wins;
    /// a parked aircraft's lane is the one its ramp lead-out opens onto; otherwise it is the nearest straight
    /// taxi edge within <see cref="CurrentLaneMaxFt"/>.
    /// </summary>
    private static (string? Lane, bool Rolling) ResolveCurrentLane(AirportGroundLayout layout, LatLon position, string? currentTaxiway)
    {
        if (!string.IsNullOrEmpty(currentTaxiway) && !currentTaxiway.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
        {
            return (currentTaxiway, true);
        }

        GroundNode? nearest = layout.FindNearestNode(position);
        if ((nearest is { Type: GroundNodeType.Parking }) && (DistanceFt(position, nearest.Position) <= ParkedToleranceFt))
        {
            return (LeadOutLane(nearest), false);
        }

        AirportGroundLayout.NearestTaxiEdge? edge = layout.FindNearestTaxiEdge(position);
        if ((edge is { } e) && ((e.DistNm * GeoMath.FeetPerNm) <= CurrentLaneMaxFt))
        {
            return (e.Edge.TaxiwayName, true);
        }

        return (null, false);
    }

    private static double DistanceFt(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>Walk RAMP pavement out of a parking node to the first named taxiway it reaches.</summary>
    public static string? LeadOutLane(GroundNode parking) => LeadOut(parking).Lane;

    /// <summary>
    /// The first named taxiway a parking node's RAMP lead-out reaches, plus every RAMP node walked on the way
    /// (the stand's lead-in, excluding the stand itself) — the pavement a crossing may aim for.
    /// </summary>
    private static (string? Lane, List<GroundNode> RampNodes) LeadOut(GroundNode parking)
    {
        var rampNodes = new List<GroundNode>();
        var visited = new HashSet<int> { parking.Id };
        var queue = new Queue<(GroundNode Node, int Depth)>();
        queue.Enqueue((parking, 0));
        while (queue.Count > 0)
        {
            (GroundNode? node, int depth) = queue.Dequeue();
            foreach (IGroundEdge edge in node.Edges)
            {
                string? lane = FirstNamedTaxiway(edge);
                if (lane is not null)
                {
                    return (lane, rampNodes);
                }

                GroundNode next = edge.OtherNode(node);
                if (((depth + 1) <= MaxLeadOutHops) && visited.Add(next.Id))
                {
                    rampNodes.Add(next);
                    queue.Enqueue((next, depth + 1));
                }
            }
        }

        return (null, rampNodes);
    }

    /// <summary>
    /// The first non-RAMP, non-runway name an edge carries (a membership arc <c>M3 - RAMP</c> yields <c>M3</c>).
    /// Only the first: a caller that has to see every name an edge carries — SFO's <c>M1</c> arc is also
    /// taxiway <c>Y</c> — reads <see cref="EdgeNames"/> instead.
    /// </summary>
    internal static string? FirstNamedTaxiway(IGroundEdge edge)
    {
        if (edge.IsRunwayCenterline)
        {
            return null;
        }

        foreach (string name in EdgeNames(edge))
        {
            if (!name.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>Every taxiway name an edge carries — an arc may be shared pavement and carry several.</summary>
    internal static string[] EdgeNames(IGroundEdge edge) => edge is GroundArc arc ? arc.TaxiwayNames : [edge.TaxiwayName];

    /// <summary>
    /// Lane nodes to try re-acquiring, best first: every node carrying a straight edge of <paramref name="lane"/>
    /// within <see cref="MaxCrossingFt"/> whose straight-line approach crosses only apron and lanes of the same
    /// family, nearest first — except that a rolling aircraft (<paramref name="noseBearing"/> set) moves any
    /// candidate within <see cref="CandidateMarginFt"/> of the nearest reachable one that lies ahead of its
    /// nose to the front, so the cut is a lane change rather than a reversal. A parked aircraft has no
    /// meaningful nose and simply takes them nearest first.
    /// </summary>
    private static List<GroundNode> RankTargets(AirportGroundLayout layout, LatLon position, double? noseBearing, string lane, HashSet<string> family)
    {
        var reachable = new List<(GroundNode Node, double Ft)>();
        foreach (GroundNode node in layout.GetNodesOnTaxiway(lane))
        {
            if (AirportGroundLayout.HasRunwayCenterlineEdge(node) || !node.Edges.Any(e => (e is GroundEdge) && e.MatchesTaxiway(lane)))
            {
                continue;
            }

            double ft = DistanceFt(position, node.Position);
            bool clear = !layout.RunwayCenterlineBetween(position, node.Position) && !CrossesForeignPavement(layout, position, node, family);
            if ((ft <= MaxCrossingFt) && clear)
            {
                reachable.Add((node, ft));
            }
        }

        reachable.Sort((a, b) => a.Ft.CompareTo(b.Ft));
        if ((noseBearing is null) || (reachable.Count == 0))
        {
            return [.. reachable.Select(c => c.Node)];
        }

        double marginFt = reachable[0].Ft + CandidateMarginFt;
        bool Ahead((GroundNode Node, double Ft) c) =>
            (c.Ft <= marginFt) && (GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, c.Node.Position), noseBearing.Value) <= MaxReversalDeg);
        return [.. reachable.Where(Ahead).Concat(reachable.Where(c => !Ahead(c))).Select(c => c.Node)];
    }

    /// <summary>
    /// True when the straight cut from <paramref name="from"/> to <paramref name="target"/> crosses pavement it
    /// may not: any edge that is neither apron (RAMP) nor a lane of the same family — a lettered taxiway or a
    /// runway edge lying between the lanes means this is not one ramp — or any edge touching a runway
    /// holding-position node, family or not: no part of the aircraft may pass the holding-position marking
    /// without a crossing clearance (AIM 2-3-5.a.1, 4-3-18.a.5). The GeoJSON does not carry continuous
    /// (aircraft-prohibited) versus dashed (apron) edge markings, so "family ∪ RAMP" is the usable-pavement proxy.
    /// </summary>
    private static bool CrossesForeignPavement(AirportGroundLayout layout, LatLon from, GroundNode target, HashSet<string> family)
    {
        foreach (IGroundEdge edge in layout.AllEdges)
        {
            if (edge.HasNode(target.Id))
            {
                continue;
            }

            if (!TouchesHoldShort(edge) && (edge.IsRamp || IsFamilyEdge(edge, family)))
            {
                continue;
            }

            if (GeoMath.SegmentsIntersect(from, target.Position, edge.Nodes[0].Position, edge.Nodes[1].Position) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TouchesHoldShort(IGroundEdge edge) =>
        (edge.Nodes[0].Type == GroundNodeType.RunwayHoldShort) || (edge.Nodes[1].Type == GroundNodeType.RunwayHoldShort);

    private static bool IsFamilyEdge(IGroundEdge edge, HashSet<string> family)
    {
        if (edge.IsRunwayCenterline)
        {
            return false;
        }

        foreach (string name in EdgeNames(edge))
        {
            if (!family.Contains(name) && !name.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

internal static partial class RampLaneRepositionLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] {Lane} is not a sibling of current lane {Current}; no ramp cut")]
    internal static partial void RepositionIsNotASiblingOf(this ILogger logger, string lane, string current);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] no {Lane} node within {Max:F0} ft of the aircraft across open apron")]
    internal static partial void RepositionNoNodeWithinFtOf(this ILogger logger, string lane, double max);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] route from {Lane} node {Node} does not resolve: {Reason}")]
    internal static partial void RepositionRouteFromNodeDoesNot(this ILogger logger, string lane, int node, string? reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Reposition] {Lane} node {Node} is a spot the clearance would end on from the side; trying the next"
    )]
    internal static partial void RepositionNodeIsASpotThe(this ILogger logger, string lane, int node);

    [LoggerMessage(Message = "[Reposition] cutting across the ramp from {Current} onto {Lane} at node {Node} ({Ft:F0} ft), then {Summary}")]
    internal static partial void RepositionCuttingAcrossTheRampFrom(
        this ILogger logger,
        LogLevel level,
        string current,
        string lane,
        int node,
        double ft,
        string summary
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] {Dest} sits on {DestLane}, not a sibling ramp lane of {Lane}; no destination cut")]
    internal static partial void RepositionSitsOnNotASibling(this ILogger logger, string? dest, string destLane, string lane);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] clearance does not resolve to {Lane} node {Node}; trying the next origin")]
    internal static partial void RepositionClearanceDoesNotResolveTo(this ILogger logger, string lane, int node);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] no {DestLane} node within {Max:F0} ft of {Lane} across open apron")]
    internal static partial void RepositionNoNodeWithinFtOf2(this ILogger logger, string destLane, double max, string lane);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Reposition] direct cut {Lane} node {Node} → {Dest} rolling in: {Ft:F0} ft, drivable {Drivable}"
    )]
    internal static partial void RepositionDirectCutNodeRollingIn(this ILogger logger, string lane, int node, string? dest, double ft, bool drivable);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Reposition] clearance does not resolve to {Lane} node {Node}; trying the next direct-cut origin"
    )]
    internal static partial void RepositionClearanceDoesNotResolveTo2(this ILogger logger, string lane, int node);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] no {Lane} node within {Max:F0} ft of {Dest} cuts to it; trying the sibling lane")]
    internal static partial void RepositionNoNodeWithinFtOf3(this ILogger logger, string lane, double max, string? dest);

    [LoggerMessage(
        Message = "[Reposition] taxiing {Lane} to node {Origin}, cutting {Ft:F0} ft across the ramp to {Dest}, rolling in on the stand heading"
    )]
    internal static partial void RepositionTaxiingToNodeCuttingFt(
        this ILogger logger,
        LogLevel level,
        string lane,
        int origin,
        double ft,
        string dest
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] {Dest} is a spot — entered along its own lane, never cut to from the side")]
    internal static partial void RepositionIsASpotEnteredAlong(this ILogger logger, string? dest);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Reposition] no node on the route to {Dest} is worth cutting to the stand from")]
    internal static partial void RepositionNoNodeOnTheRoute(this ILogger logger, string? dest);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RampConfined] #{Start} to {Dest} over the ramp graph: {Summary}")]
    internal static partial void RampConfinedToOverTheRampGraph(this ILogger logger, int start, string? dest, string summary);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RampConfined] no lane node within {Max:F0} ft of {Dest} leads into it inside the ramp")]
    internal static partial void RampConfinedNoLaneNodeWithinFt(this ILogger logger, double max, string? dest);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RampConfined] no cut across the ramp reaches {Dest} from #{Start}")]
    internal static partial void RampConfinedNoCutAcrossTheRamp(this ILogger logger, string? dest, int start);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[RampConfined] cut #{Origin} to #{Target}: the drive passes within a wingtip buffer of {Obstacle}"
    )]
    internal static partial void RampConfinedCutToTheDrivePasses(this ILogger logger, int origin, int target, string obstacle);

    [LoggerMessage(Message = "[RampConfined] {Dest}: {Head} to node {Origin}, cutting {Ft:F0} ft across the ramp to node {Target}, then {Tail}")]
    internal static partial void RampConfinedToNodeCuttingFtAcross(
        this ILogger logger,
        LogLevel level,
        string dest,
        string head,
        int origin,
        double ft,
        int target,
        string tail
    );

    [LoggerMessage(
        Message = "[Reposition] taxiing {Lane} to node {Origin}, cutting across the ramp onto {DestLane} at node {Target} ({Ft:F0} ft), then "
            + "{Summary}"
    )]
    internal static partial void RepositionTaxiingToNodeCuttingAcross(
        this ILogger logger,
        LogLevel level,
        string lane,
        int origin,
        string destLane,
        int target,
        double ft,
        string summary
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] {Callsign} to {Spot}: {Refusal}; keeping the route as resolved")]
    internal static partial void SpotLineUpToKeepingTheRouteAs(this ILogger logger, string callsign, string? spot, string refusal);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] no {Lane} node on the ramp side of {Spot} leaves the {Run:F0} ft a quarter turn and a straight pull need "
            + "within {Max:F0} ft of apron and clear of other aircraft; keeping the route as resolved"
    )]
    internal static partial void SpotLineUpNoNodeOnTheRamp(this ILogger logger, string lane, string? spot, double run, double max);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] {Callsign} to {Spot}: {Reason} and not on a past-spot line-up's run-in; keeping the route as resolved"
    )]
    internal static partial void SpotLineUpToAndNotOnA(this ILogger logger, string callsign, string? spot, string reason);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] {Callsign} stands {Along:F0} ft past {Spot} toward the movement area and {Off:F0} ft off {Lane}: "
            + "past the spot on its exit side: planning the join and turn about beyond the spot"
    )]
    internal static partial void SpotLineUpStandsFtPastTowardThe(
        this ILogger logger,
        string callsign,
        double along,
        string? spot,
        double off,
        string lane
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] a {Type} fits a turn about at none of the {Count} node(s) past {Spot} on the ramp side"
    )]
    internal static partial void SpotLineUpAFitsATurnAbout(this ILogger logger, string type, int count, string? spot);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] no route along {Lane} from {Spot} out to node {Node}")]
    internal static partial void SpotLineUpNoRouteAlongFromOut(this ILogger logger, string lane, string? spot, int node);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] the drive onto {Lane} {Join:F0} ft past {Spot} is refused or blocked")]
    internal static partial void SpotLineUpTheDriveOntoFtPast(this ILogger logger, string lane, double join, string? spot);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] join {Join}: a free-space leg passes within a wingtip buffer of {Obstacle}")]
    internal static partial void SpotLineUpJoinAFreeSpaceLeg(this ILogger logger, int join, string obstacle);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] join {Join}: the {Ft:F0} ft drive through the approach point is out of bounds or on the movement area"
    )]
    internal static partial void SpotLineUpJoinTheFtDriveThrough(this ILogger logger, int join, double ft);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] {Spot} does not sit mid-lane on one ramp taxilane ([{Lanes}])")]
    internal static partial void SpotLineUpDoesNotSitMidLane(this ILogger logger, string? spot, string lanes);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[SpotLineUp] {Lane} joins the movement area at {Count} of its two ends from {Spot}")]
    internal static partial void SpotLineUpJoinsTheMovementAreaAt(this ILogger logger, string lane, int count, string? spot);

    // Ten placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[SpotLineUp] turn about at node {Node}: the nearest node past {Spot} on the ramp side with {Run:F0} ft of lane back "
            + "to the spot (at least the {Min:F0} ft a roll-out and a straight pull need) whose nearest other centreline, "
            + "{Room:F0} ft off, clears a {Type}'s {Reach:F1} ft wingtip circle (turn-about radius {Radius:F1} ft)"
    )]
    internal static partial void SpotLineUpTurnAboutAtNodeThe(
        this ILogger logger,
        int node,
        string spot,
        double run,
        double min,
        double room,
        string type,
        double reach,
        double radius
    );

    // Seven placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Message = "[Reposition] leaving {Lane} at node {Node} and driving {Ft:F0} ft across the ramp to {Dest} on {DestLane}, rolling in on "
            + "the stand heading: {ResultFt:F0} ft instead of the {GraphFt:F0} ft the graph resolved"
    )]
    internal static partial void RepositionLeavingAtNodeAndDriving(
        this ILogger logger,
        LogLevel level,
        string lane,
        int node,
        double ft,
        string dest,
        string destLane,
        double resultFt,
        double graphFt
    );

    // Eight placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Message = "[SpotLineUp] {Callsign} lining up on {Spot} from past it: {Legs} leg(s) of {Ft:F0} ft onto {Lane}, {Out:F0} ft along it "
            + "to node {Turn} to turn about, then {Summary}"
    )]
    internal static partial void SpotLineUpLiningUpOnFromPast(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string spot,
        int legs,
        double ft,
        string lane,
        double @out,
        int turn,
        string summary
    );

    // Seven placeholders: the generator's own formatting struct prints null as "", so the maybe-null parts come pre-formatted.
    [LoggerMessage(
        Message = "[SpotLineUp] {Callsign} lining up on {Spot} to leave the ramp: {Legs} free-space leg(s) of {Ft:F0} ft to node {Join}, "
            + "{Run:F0} ft up the lane, then {Summary}"
    )]
    internal static partial void SpotLineUpLiningUpOnToLeave(
        this ILogger logger,
        LogLevel level,
        string callsign,
        string spot,
        int legs,
        double ft,
        int join,
        double run,
        string summary
    );
}

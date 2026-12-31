namespace Yaat.Sim.Data.Airport.Pathfinding;

/// <summary>
/// What the route must reach at its terminal end.
/// </summary>
public enum DestinationKind
{
    Node,
    Runway,
    Parking,
    Spot,
    EndOfLastTaxiway,
    Helipad,
}

/// <summary>
/// Describes the terminal target of a route.
/// </summary>
public sealed record DestinationDescriptor(int? TargetNodeId, string? RunwayId, string? ParkingName, string? SpotName, DestinationKind Kind);

/// <summary>
/// Records a connector the pathfinder had to insert between two consecutive cleared taxiways
/// that have no direct edge or arc joining them (verified mandatory). Surfaced to the controller
/// as an informative route notification rather than an "unauthorized taxiway" warning.
/// </summary>
public sealed record ConnectorInsertion(string FromTaxiway, string ToTaxiway, IReadOnlyList<string> Connectors);

/// <summary>
/// Compiled context for one pathfinding call. Immutable after construction.
/// </summary>
public sealed record SearchContext(
    AirportGroundLayout Layout,
    int StartNodeId,
    DestinationDescriptor Destination,
    IReadOnlyList<string> WaypointSequence,
    IReadOnlySet<string>? AuthorizedTaxiways,
    IReadOnlySet<HoldShortTarget> ExplicitHoldShorts,
    AircraftCategory Category,
    WakeTurbulenceData.WakeClass WakeClass,
    RoutePreference? Preference,
    Action<string>? DiagnosticLog
)
{
    /// <summary>
    /// The taxiway the aircraft occupies at the start node (<see cref="ExplicitPathOptions.OccupiedTaxiway"/>), or
    /// null. The leading segments that follow it onto the first cleared taxiway are not a deviation from the route
    /// issued. Explicit routes set it; every other search leaves it null.
    /// </summary>
    public string? OccupiedTaxiway { get; init; }

    /// <summary>
    /// The occupied taxiway the handler put in front of the clearance (<see cref="ExplicitPathOptions.ImpliedLeadTaxiway"/>),
    /// or null. The bridge from it onto the next taxiway is the start leg, not a connector between two named taxiways.
    /// </summary>
    public string? ImpliedLeadTaxiway { get; init; }

    /// <summary>
    /// The rules a connector detour's bridge obeys inside the search (<see cref="IsForbiddenBridgeMove"/>), or null for every other
    /// search. Set by <see cref="SegmentExpander"/> for each bridge it searches, so every entry node offers its cheapest legal
    /// bridge rather than a cheaper one the post-hoc filter then drops.
    /// </summary>
    public BridgeRules? Bridge { get; init; }

    /// <summary>
    /// Longest run along the runway the aircraft stands on that a bridge may take to leave it: about the distance to the first
    /// taxiway (OAK D/G off 15/33: 33 ft; MIA Z/M off 12/30: 61 ft), well short of a back-taxi (COS C6/C7: 460 ft).
    /// </summary>
    public const double MaxStartRunwayExitFt = 150.0;

    /// <summary>
    /// True when extending <paramref name="current"/> with <paramref name="edge"/> would give a bridge something
    /// <see cref="Bridge"/> forbids (<see cref="BridgeMoveRefusal(PartialRoute, IGroundEdge, GroundNode)"/>).
    /// </summary>
    public bool IsForbiddenBridgeMove(PartialRoute current, IGroundEdge edge, GroundNode nextNode) =>
        BridgeMoveRefusal(current, edge, nextNode) is not null;

    /// <summary>
    /// Why <see cref="Bridge"/> refuses extending <paramref name="current"/> with <paramref name="edge"/>, or null when it allows
    /// it or this search has no bridge rules: the search's call of the one judgement
    /// (<see cref="BridgeMoveRefusal(BridgeRules, BridgeProgress, GroundNode, IGroundEdge, GroundNode)"/>), its inputs the
    /// progress the partial route carries (<see cref="PartialRoute.BridgeProgress"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">This search has bridge rules and <paramref name="current"/> carries no progress.</exception>
    public string? BridgeMoveRefusal(PartialRoute current, IGroundEdge edge, GroundNode nextNode)
    {
        if ((Bridge is not { } rules) || !Layout.Nodes.TryGetValue(current.HeadNodeId, out GroundNode? head))
        {
            return null;
        }

        if (current.BridgeProgress is not { } progress)
        {
            throw new InvalidOperationException(
                $"The bridge search's route at #{current.HeadNodeId} carries no bridge progress: seed its start with "
                    + $"{nameof(BridgeProgressAtStart)} and each move with {nameof(BridgeProgressAfter)}."
            );
        }

        return BridgeMoveRefusal(rules, progress, head, edge, nextNode);
    }

    /// <summary>
    /// The progress a bridge search starts with from <paramref name="start"/> (<see cref="BridgeProgress.AtStart"/>, judged
    /// against the start's own last edge), or null when this search has no bridge rules.
    /// </summary>
    public BridgeProgress? BridgeProgressAtStart(PartialRoute start) => Bridge is { } rules ? BridgeProgress.AtStart(start.LastEdge, rules) : null;

    /// <summary>
    /// The progress <paramref name="current"/> carries after driving <paramref name="edge"/> out of <paramref name="from"/>, its
    /// head (<see cref="BridgeProgress.After"/>), or null when this search has no bridge rules.
    /// </summary>
    public BridgeProgress? BridgeProgressAfter(PartialRoute current, GroundNode from, IGroundEdge edge) =>
        (Bridge is { } rules) && (current.BridgeProgress is { } progress) ? progress.After(from, edge, rules) : null;

    /// <summary>
    /// The one judgement of one bridge move, for the search and the post-hoc filter alike: why <paramref name="rules"/> refuse
    /// driving <paramref name="edge"/> out of <paramref name="from"/> to <paramref name="next"/> after <paramref name="before"/>,
    /// or null when they allow it. The move "runs along" a runway centreline, unless it is the runway the aircraft stands on and
    /// the bridge has driven nothing else since its start, within <see cref="MaxStartRunwayExitFt"/>; "turns at" a centreline
    /// node of a runway the clearance does not name (<see cref="IsTurnAtUnclearedRunway"/>, judged against the edge the bridge
    /// arrives on: a runway entry or reversal, where a straight crossing on one taxiway is the route's own runway crossing);
    /// "turns onto" a runway by an arc ending on a centreline node; or, once the bridge's connector has begun, "needs" an excluded
    /// taxiway (<see cref="BridgeRules.ExcludedTaxiways"/>, an arc carrying two names excepted).
    /// </summary>
    public string? BridgeMoveRefusal(BridgeRules rules, BridgeProgress before, GroundNode from, IGroundEdge edge, GroundNode next) =>
        RunwayUseRefusal(rules, before, from, edge, next) ?? ExcludedTaxiwayRefusal(rules, before, from, edge);

    private string? RunwayUseRefusal(BridgeRules rules, BridgeProgress before, GroundNode from, IGroundEdge edge, GroundNode next)
    {
        if (edge.IsRunwayCenterline)
        {
            return IsLeavingStartRunway(rules, before, edge) ? null : $"runs along {edge.TaxiwayName}";
        }

        if (IsTurnAtUnclearedRunway(before.Arrival, from, edge))
        {
            return TurnedRunway(from, edge) is { } turned
                ? $"turns at {turned.Runway} (#{turned.Node.Id} onto {edge.TaxiwayName})"
                : $"turns at a runway (#{from.Id} onto {edge.TaxiwayName})";
        }

        return (edge is GroundArc) && next.Edges.FirstOrDefault(e => e.IsRunwayCenterline) is { } centreline
            ? $"turns onto {centreline.TaxiwayName}"
            : null;
    }

    private static bool IsLeavingStartRunway(BridgeRules rules, BridgeProgress before, IGroundEdge edge) =>
        (rules.StartRunway is { } startRunway)
        && edge.MatchesTaxiway(startRunway)
        && (before.StartRunwayFt is { } runFt)
        && (runFt + (edge.DistanceNm * GeoMath.FeetPerNm) <= MaxStartRunwayExitFt);

    private static string? ExcludedTaxiwayRefusal(BridgeRules rules, BridgeProgress before, GroundNode from, IGroundEdge edge)
    {
        bool onConnector = before.OnConnector || from.Edges.Any(e => e.MatchesTaxiway(rules.FromTaxiway));
        if ((rules.ExcludedTaxiways.Count == 0) || !onConnector || (edge is GroundArc { TaxiwayNames.Length: >= 2 }))
        {
            return null;
        }

        string name = RouteCostFunction.ResolveTaxiwayName(edge, from.Id);
        return rules.ExcludedTaxiways.Contains(name) ? $"needs {name}, not in the clearance" : null;
    }

    /// <summary>The centreline node <paramref name="edge"/> turns at, the arc's corner else <paramref name="from"/>, and its runway.</summary>
    private static (GroundNode Node, string Runway)? TurnedRunway(GroundNode from, IGroundEdge edge)
    {
        GroundNode at =
            (edge is GroundArc arc) && (arc.Corner() is { } corner) && corner.Node.Edges.Any(e => e.IsRunwayCenterline) ? corner.Node : from;
        return at.Edges.FirstOrDefault(e => e.IsRunwayCenterline) is { } runway ? (at, runway.TaxiwayName) : null;
    }

    /// <summary>
    /// True when <paramref name="node"/> lies on the centreline of a runway the clearance does not name
    /// (<see cref="AllowedCenterlineNames"/>).
    /// </summary>
    public bool TouchesUnclearedRunway(GroundNode node) => node.Edges.Any(IsUnclearedCenterline);

    /// <summary>
    /// True when driving <paramref name="edge"/> from <paramref name="head"/>, reached along <paramref name="arrival"/> (null at the
    /// walk's start), turns at a centreline node of a runway the clearance does not name: the edge is an arc cutting such a
    /// corner whose two straight edges are no straight crossing (the fillet around KCOS A3/C3's join on 17R/35L; SFO H's own
    /// 25° bend at its 1L/19R crossing, #384, is one), it leaves such a node by an arc, or it leaves such a node other than
    /// straight across (<see cref="SegmentExpander.IsStraightRunwayCrossing"/>: in on one side, out on the other, bending at
    /// most <see cref="SegmentExpander.MaxStraightCrossingTurnDeg"/>). A straight crossing, the taxiway changing name at the
    /// runway or not (SFO Z1 onto S3 over 10R/28L at #662), is the route's own runway crossing and not a turn, and so is leaving
    /// the node by a stitched <c>RWY…:link</c> crossing edge whatever the arrival angle (SFO H onto 1R/19L's link at #358, 25°
    /// off the runway).
    /// </summary>
    public bool IsTurnAtUnclearedRunway(IGroundEdge? arrival, GroundNode head, IGroundEdge edge)
    {
        if ((edge is GroundArc arc) && (arc.Corner() is { } corner) && TouchesUnclearedRunway(corner.Node))
        {
            return !SegmentExpander.IsStraightRunwayCrossing(corner.Node, corner.ToFirst, corner.ToSecond);
        }

        if (!TouchesUnclearedRunway(head) || edge.TaxiwayName.Contains(":link", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if ((arrival is null) || arrival.IsRunwayCenterline)
        {
            return edge is GroundArc;
        }

        return !SegmentExpander.IsStraightRunwayCrossing(head, arrival, edge);
    }

    private static readonly IReadOnlySet<string> EmptyAvoidedTaxiways = new HashSet<string>();
    private static readonly IReadOnlySet<(int, int)> EmptyForbiddenMoves = new HashSet<(int, int)>();
    private static readonly IReadOnlySet<(int, int, int)> EmptyBlockedTurns = new HashSet<(int, int, int)>();

    /// <summary>
    /// Taxiway names the AUTO router should avoid at this airport, resolved from
    /// <see cref="NavigationDatabase.AirportSidecars"/> keyed by <c>Layout.AirportId</c>. Empty when the
    /// feature is off or the airport is unconfigured. Honoured only by <see cref="AutoRouter"/> /
    /// <see cref="RouteCostFunction"/> in auto mode; <see cref="SegmentExpander"/> (explicit named-taxiway
    /// paths) never reads it, so controller <c>TAXI</c> commands are unaffected.
    /// </summary>
    public IReadOnlySet<string> AvoidedTaxiways { get; init; } = EmptyAvoidedTaxiways;

    /// <summary>How the avoided taxiways are enforced for this search; see <see cref="AvoidTaxiwayMode"/>.</summary>
    public AvoidTaxiwayMode AvoidMode { get; init; } = AvoidTaxiwayMode.Off;

    /// <summary>
    /// Directed node moves <c>(fromId, toId)</c> forbidden by this airport's one-way taxiway constraints,
    /// resolved from <see cref="NavigationDatabase.AirportSidecars"/> against <c>Layout</c>. Empty when the
    /// airport has none. See <see cref="OneWayResolver"/>.
    /// </summary>
    public IReadOnlySet<(int From, int To)> ForbiddenOneWayMoves { get; init; } = EmptyForbiddenMoves;

    /// <summary>How one-way constraints are enforced for this search; see <see cref="Pathfinding.OneWayMode"/>.</summary>
    public OneWayMode OneWayMode { get; init; } = OneWayMode.Off;

    /// <summary>
    /// True when traversing <paramref name="fromId"/> → <paramref name="toId"/> is hard-forbidden by an
    /// active one-way constraint. Only <see cref="Pathfinding.OneWayMode.HardExclude"/> (auto-routes)
    /// hard-blocks; in <see cref="Pathfinding.OneWayMode.Warn"/> the move is allowed and surfaced as a
    /// route warning by <see cref="RouteMaterialiser"/> instead.
    /// </summary>
    public bool IsForbiddenMove(int fromId, int toId) => OneWayMode == OneWayMode.HardExclude && ForbiddenOneWayMoves.Contains((fromId, toId));

    /// <summary>
    /// A directed move <c>(fromId, toId)</c> the route may not start with: never taken as the first edge out of
    /// <see cref="StartNodeId"/>, though a later edge of the route may take it. A follower re-planning its follow route forbids
    /// the move back along the edge it came in on, so its new route never turns it about. Hard on both search passes; null
    /// forbids nothing.
    /// </summary>
    public (int From, int To)? ForbiddenFirstMove { get; init; }

    /// <summary>
    /// True when <paramref name="fromId"/> → <paramref name="toId"/> is <see cref="ForbiddenFirstMove"/> and is the route's first
    /// edge: taken from <see cref="StartNodeId"/> by a path of <paramref name="depth"/> 0.
    /// </summary>
    public bool IsForbiddenFirstMove(int fromId, int toId, int depth) =>
        (depth == 0) && (fromId == StartNodeId) && (ForbiddenFirstMove is { } forbidden) && (forbidden == (fromId, toId));

    /// <summary>
    /// The stretches a route pays extra for each time it enters them (<see cref="CostedStretch"/>), added to its cost by
    /// <see cref="RouteCostFunction.IncrementalCost"/>. Empty unless the caller of the search gives some.
    /// </summary>
    public IReadOnlyList<CostedStretch> CostedStretches { get; init; } = [];

    /// <summary>
    /// True when this search hard-excludes avoided taxiways (<see cref="AvoidTaxiwayMode.HardExclude"/>) or one-way wrong-way
    /// moves (<see cref="Pathfinding.OneWayMode.HardExclude"/>) — the gates <see cref="RelaxHardGates"/> relaxes.
    /// </summary>
    public bool HasHardGates => (AvoidMode == AvoidTaxiwayMode.HardExclude) || (OneWayMode == OneWayMode.HardExclude);

    /// <summary>
    /// This context with its hard gates relaxed: avoided taxiways become a heavy soft penalty
    /// (<see cref="AvoidTaxiwayMode.SoftPenalty"/>) and one-way wrong-way moves are permitted but warned
    /// (<see cref="Pathfinding.OneWayMode.Warn"/>). Modes that are not hard are kept.
    /// </summary>
    public SearchContext RelaxHardGates() =>
        this with
        {
            AvoidMode = AvoidMode == AvoidTaxiwayMode.HardExclude ? AvoidTaxiwayMode.SoftPenalty : AvoidMode,
            OneWayMode = OneWayMode == OneWayMode.HardExclude ? OneWayMode.Warn : OneWayMode,
        };

    /// <summary>
    /// Directed pivot turns <c>(prev, apex, next)</c> a blocked turn forbids — the sharp straight pivot
    /// through a surviving intersection apex. Resolved from <see cref="NavigationDatabase.AirportSidecars"/>
    /// against <c>Layout</c>; empty when the airport has none. See <see cref="BlockedTurnResolver"/>.
    /// </summary>
    public IReadOnlySet<(int Prev, int Apex, int Next)> BlockedTurnTriples { get; init; } = EmptyBlockedTurns;

    /// <summary>
    /// Directed 2-node moves over a blocked turn's fillet corner arc (the smooth bypass of the apex).
    /// Resolved alongside <see cref="BlockedTurnTriples"/>; empty when the airport has none.
    /// </summary>
    public IReadOnlySet<(int From, int To)> BlockedArcMoves { get; init; } = EmptyForbiddenMoves;

    /// <summary>
    /// True when arriving at <paramref name="apexId"/> from <paramref name="prevId"/> and departing to
    /// <paramref name="nextId"/> is a blocked turn. Hard for both AUTO and explicit routes — unlike
    /// one-way constraints, a blocked turn has no painted line, so it is never warned-through.
    /// </summary>
    public bool IsBlockedTurn(int prevId, int apexId, int nextId) => BlockedTurnTriples.Contains((prevId, apexId, nextId));

    /// <summary>
    /// True when traversing the blocked-turn corner arc <paramref name="fromId"/> → <paramref name="toId"/> is forbidden (hard, both route kinds).
    /// </summary>
    public bool IsBlockedArcMove(int fromId, int toId) => BlockedArcMoves.Contains((fromId, toId));

    /// <summary>
    /// Canonical centerline names (<c>"RWY28R/10L"</c>) of runways this route may travel ALONG:
    /// every runway the controller named as a path waypoint, plus any runway whose centerline passes
    /// through the start node (a landed or lined-up aircraft must be able to taxi off the surface it
    /// is standing on). For every other runway, a search may keep at most
    /// <see cref="MaxUnclearedCenterlineRunNm"/> of consecutive centerline pavement — enough to
    /// CROSS a runway whose crossing is stitched through centerline nodes (MIA taxiway S over
    /// 12/30), never enough to back-taxi one (OAK "TAXI C D @GA1" back-taxied all of 10L).
    /// </summary>
    public IReadOnlySet<string> AllowedCenterlineNames { get; init; } = EmptyAvoidedTaxiways;

    /// <summary>
    /// Longest consecutive along-runway run permitted on a runway the route is not cleared onto —
    /// generous for a perpendicular-to-diagonal crossing (~900 ft), far below any real back-taxi.
    /// </summary>
    private const double MaxUnclearedCenterlineRunNm = 0.15;

    /// <summary>
    /// The run (nm) along an uncleared runway's centreline after driving <paramref name="edge"/> out of a node reached by
    /// <paramref name="arrival"/> with <paramref name="arrivalRunNm"/> already run: the run goes on along the same runway, through its
    /// edge bars and crossing nodes, and restarts at zero on any other pavement. Zero when <paramref name="edge"/> is no uncleared
    /// centreline edge.
    /// </summary>
    public double UnclearedRunAfterNm(IGroundEdge? arrival, double arrivalRunNm, IGroundEdge edge)
    {
        if (!IsUnclearedCenterline(edge))
        {
            return 0.0;
        }

        bool continuesRun = (arrival is { IsRunwayCenterline: true }) && arrival.SharesTaxiway(edge);
        return (continuesRun ? arrivalRunNm : 0.0) + edge.DistanceNm;
    }

    /// <summary>True when an along-runway run of <paramref name="runNm"/> on an uncleared runway is longer than a crossing needs.</summary>
    public static bool IsOverUnclearedRun(double runNm) => runNm > MaxUnclearedCenterlineRunNm;

    /// <summary>
    /// True when extending <paramref name="current"/> with <paramref name="edge"/> would run the
    /// route along an uncleared runway's pavement for longer than a crossing needs, or turn onto that runway from another
    /// runway's centreline (<see cref="IsTurnOntoUnclearedRunway"/>).
    /// </summary>
    public bool IsForbiddenCenterlineMove(PartialRoute current, IGroundEdge edge)
    {
        if (!IsUnclearedCenterline(edge))
        {
            return false;
        }

        if (IsTurnOntoUnclearedRunway(current.LastEdge, edge))
        {
            return true;
        }

        double runNm = edge.DistanceNm;
        for (PartialRoute? p = current; p is { LastEdge: { } prevEdge }; p = p.Previous)
        {
            if (!prevEdge.IsRunwayCenterline || !prevEdge.SharesTaxiway(edge))
            {
                break;
            }

            runNm += prevEdge.DistanceNm;
        }

        return runNm > MaxUnclearedCenterlineRunNm;
    }

    /// <summary>
    /// True when driving <paramref name="edge"/> after <paramref name="arrival"/> moves from one runway's centreline onto another
    /// runway's centreline the clearance does not name (<see cref="AllowedCenterlineNames"/>): at a runway x runway crossing node
    /// that is a turn onto the uncleared runway, however short its centreline edges. A taxiway crossing the runway straight
    /// through a crossing node arrives on no centreline, a run along one runway stays on it, and a runway the clearance names
    /// (the start runway among them) is allowed. The one judge of it for the bridge search
    /// (<see cref="SegmentExpander"/>'s bridge candidates) and <see cref="AutoRouter"/> (<see cref="IsForbiddenCenterlineMove"/>).
    /// </summary>
    public bool IsTurnOntoUnclearedRunway(IGroundEdge? arrival, IGroundEdge edge) =>
        (arrival is { IsRunwayCenterline: true }) && edge.IsRunwayCenterline && !edge.SharesTaxiway(arrival) && IsUnclearedCenterline(edge);

    private bool IsUnclearedCenterline(IGroundEdge edge)
    {
        if (!edge.IsRunwayCenterline)
        {
            return false;
        }

        foreach (string allowed in AllowedCenterlineNames)
        {
            if (edge.MatchesTaxiway(allowed))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when the edge sequence contains an uncleared centerline run that ENTERS and EXITS on
    /// the SAME side of the runway. A genuine crossing comes out the opposite side; an
    /// enter-here-exit-there hop between two exits on one side is travel ALONG the runway that the
    /// per-run length cap alone cannot catch (OAK: onto 10L at G, off at the adjacent E exit).
    /// Checked on a candidate route rather than per-expansion — side depends on how the run was
    /// entered, and folding that history into A* admissibility would poison the
    /// (node, bearing-bucket) closed set with path-dependent dead ends.
    /// </summary>
    public bool HasSameSideCenterlineRun(IReadOnlyList<DirectionalEdge> edges)
    {
        for (int i = 0; i < edges.Count; i++)
        {
            if (!IsUnclearedCenterline(edges[i].Edge))
            {
                continue;
            }

            IGroundEdge runEdge = edges[i].Edge;

            // Extend over everything sharing the runway name — including the flanking junction
            // arcs ("G - RWY28R/10L"), whose outer endpoints are the off-runway entry/exit nodes.
            int a = i;
            while (a > 0 && edges[a - 1].Edge.SharesTaxiway(runEdge))
            {
                a--;
            }

            int b = i;
            while (b < edges.Count - 1 && edges[b + 1].Edge.SharesTaxiway(runEdge))
            {
                b++;
            }

            LatLon axisA = runEdge.Nodes[0].Position;
            LatLon axisB = runEdge.Nodes[1].Position;
            double entrySide = SideOfLine(axisA, axisB, edges[a].FromNode.Position);
            double exitSide = SideOfLine(axisA, axisB, edges[b].ToNode.Position);
            if ((entrySide * exitSide) > 0)
            {
                return true;
            }

            i = b;
        }

        return false;
    }

    /// <summary>Signed side of <paramref name="p"/> relative to the line A→B (local equirectangular cross product).</summary>
    private static double SideOfLine(LatLon a, LatLon b, LatLon p)
    {
        double cosLat = Math.Cos(a.Lat * Math.PI / 180.0);
        double abX = (b.Lon - a.Lon) * cosLat;
        double abY = b.Lat - a.Lat;
        double apX = (p.Lon - a.Lon) * cosLat;
        double apY = p.Lat - a.Lat;
        return (abX * apY) - (abY * apX);
    }

    /// <summary>
    /// The airport's implicit connectors (e.g. <c>LF</c> between <c>L</c> and <c>F</c>), resolved from
    /// <see cref="NavigationDatabase.AirportSidecars"/>. Used both to authorize a connector contextually
    /// and to let an explicit named-taxiway transition prefer the painted connector over crossing at the
    /// taxiways' shared apex. Empty when the airport has none.
    /// </summary>
    public IReadOnlyList<ImplicitConnectorEntry> ImplicitConnectors { get; init; } = [];

    /// <summary>
    /// The airport's taxiway pairs declared a crossing of a runway (KCOS A2/C2 across 17R/35L), resolved from
    /// <see cref="NavigationDatabase.AirportSidecars"/>. The offset-crossing rule waives its oblique-join test for them.
    /// Empty when the airport has none.
    /// </summary>
    public IReadOnlyList<CrossingPair> CrossingPairs { get; init; } = [];

    /// <summary>
    /// The connector taxiway bridging <paramref name="fromTaxiway"/> and <paramref name="toTaxiway"/> (unordered), or null when none.
    /// </summary>
    public string? GetImplicitConnectorName(string fromTaxiway, string toTaxiway)
    {
        foreach (ImplicitConnectorEntry connector in ImplicitConnectors)
        {
            if (connector.Between.Count == 2 && PairMatches(connector.Between[0], connector.Between[1], fromTaxiway, toTaxiway))
            {
                return connector.Connector;
            }
        }

        return null;
    }

    /// <summary>
    /// Per-taxiway turn-direction hints (issue #172 W7), index-aligned with <see cref="WaypointSequence"/>:
    /// entry <c>i</c> is the turn the aircraft should make onto <c>WaypointSequence[i]</c> (null = no hint).
    /// Null when no token carries a hint. Read only by <see cref="SegmentExpander"/> junction selection.
    /// </summary>
    public IReadOnlyList<TurnDirection?>? WaypointTurnHints { get; init; }

    /// <summary>
    /// The aircraft's current true heading in degrees, the turn reference for a hint on the first
    /// taxiway. Null when unknown or irrelevant (auto routes, mid-route-only hints).
    /// </summary>
    public double? StartHeadingTrue { get; init; }

    /// <summary>
    /// The aircraft's pose (main gear, heading, body) when the route starts at the aircraft, which decides whether a runway bar
    /// at the start node holds it (<see cref="HoldShortAnnotator.StartBarHolds"/>): only on a first leg toward the runway, while
    /// the bar is still ahead of every part of the body; never for an aircraft leaving the runway. A destination runway's bar
    /// also holds an aircraft whose nose is already past it, while the main gear is within
    /// <see cref="TaxiPathfinder.AtRunwayHoldShortRadiusFt"/> of the bar and no part of the aircraft is on that runway's
    /// pavement.
    /// Null when the route does not start at an aircraft (a planner, a preview, an extension past another route's end): the
    /// start bar is then held only when the route goes on to cross its runway.
    /// </summary>
    public required StartPose? StartPose { get; init; }

    /// <summary>
    /// The aircraft's length in feet (<see cref="ExplicitPathOptions.AircraftLengthFt"/>), given to <see cref="Compile"/>: a
    /// bare taxi that crosses a runway ends half of it plus <see cref="Phases.Ground.RunwayTailClearance.MarginFt"/> past
    /// the far bar. Null for an auto route, whose search never ends a bare crossing; the explicit resolver refuses to end one
    /// without it.
    /// </summary>
    public double? AircraftLengthFt { get; init; }

    /// <summary>
    /// Where the explicit resolver ended a bare taxi past a crossed runway's far bar, shared across <c>with</c> copies as
    /// <see cref="ResolutionAdvisories"/> is: <see cref="RouteMaterialiser"/> keeps a route that ends on one of these nodes
    /// whole, reports its advisory, and does not call the taxiway the end protrudes into a deviation.
    /// </summary>
    public ClearOfRunwayEnds ClearOfRunwayEnds { get; init; } = new();

    /// <summary>
    /// Sink for advisories the explicit resolver appends while committing the route — a
    /// <c>&gt;</c>/<c>&lt;</c> turn hint it could not honor at the committed junction, or a bare final
    /// taxiway with no onward direction that makes the route hold at the transition junction. Mutable so
    /// the resolver records into it as it commits each transition; <see cref="RouteMaterialiser"/> copies
    /// the entries onto the route's warnings so the controller's TAXI echo reports them.
    /// One list per search (shared across <c>with</c> copies); only the top-level resolution records.
    /// </summary>
    public List<string> ResolutionAdvisories { get; init; } = [];

    /// <summary>
    /// Build a <see cref="SearchContext"/> from parsed command inputs.
    /// Resolves destination token to a node id, assembles authorized-taxiway set,
    /// and reads category limits. Pure — does not mutate the layout.
    /// </summary>
    public static SearchContext Compile(
        AirportGroundLayout layout,
        int startNodeId,
        IReadOnlyList<string> waypointSequence,
        string? destinationRunway,
        string? destinationParking,
        string? destinationSpot,
        int? destinationNodeId,
        IReadOnlyList<HoldShortTarget>? explicitHoldShorts,
        AircraftCategory category,
        WakeTurbulenceData.WakeClass wakeClass,
        RoutePreference? preference,
        Action<string>? diagnosticLog,
        IReadOnlyList<TurnDirection?>? waypointTurnHints,
        double? startHeadingTrue,
        StartPose? startPose,
        double? aircraftLengthFt
    )
    {
        IReadOnlySet<HoldShortTarget> holdShorts = explicitHoldShorts is { Count: > 0 }
            ? (IReadOnlySet<HoldShortTarget>)new HashSet<HoldShortTarget>(explicitHoldShorts)
            : (IReadOnlySet<HoldShortTarget>)new HashSet<HoldShortTarget>();

        IReadOnlyList<ImplicitConnectorEntry> implicitConnectors = ResolveImplicitConnectors(layout);
        IReadOnlySet<string>? authorized = BuildAuthorizedTaxiwaySet(waypointSequence, implicitConnectors);

        DestinationDescriptor destination = ResolveDestination(layout, destinationRunway, destinationParking, destinationSpot, destinationNodeId);

        // Per-airport avoided taxiways apply to AUTO routes only (empty waypoint sequence). An explicit
        // named-taxiway path (waypointSequence non-empty) is a controller instruction and is never
        // re-routed around an avoided taxiway, so AvoidMode stays Off for it.
        IReadOnlySet<string> avoidedTaxiways = ResolveAvoidedTaxiways(layout);
        AvoidTaxiwayMode avoidMode =
            (avoidedTaxiways.Count > 0) && (waypointSequence.Count == 0) ? AvoidTaxiwayMode.HardExclude : AvoidTaxiwayMode.Off;

        // One-way constraints hard-exclude the wrong direction on auto routes; an explicit named-taxiway
        // path (waypointSequence non-empty) is allowed to traverse the wrong way but is flagged with a
        // warning by RouteMaterialiser.
        IReadOnlySet<(int, int)> forbiddenOneWay = ResolveOneWayMoves(layout, wakeClass);
        OneWayMode oneWayMode =
            forbiddenOneWay.Count == 0 ? OneWayMode.Off
            : waypointSequence.Count == 0 ? OneWayMode.HardExclude
            : OneWayMode.Warn;

        // Blocked turns are hard for AUTO and explicit alike (no painted line at the apex), so they are
        // resolved unconditionally — there is no warn mode and no waypoint-sequence gate.
        BlockedTurnResult blocked = ResolveBlockedTurns(layout);

        // Along-runway travel is admissible only for runways the controller named in the path, plus
        // the runway the aircraft is already standing on (post-landing / lined-up starts).
        var allowedCenterlines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in waypointSequence)
        {
            if (layout.TryGetRunwayCenterlineName(token, out string? centerlineName))
            {
                allowedCenterlines.Add(centerlineName);
            }
            else if (token.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
            {
                allowedCenterlines.Add(token);
            }
        }

        if (layout.Nodes.TryGetValue(startNodeId, out GroundNode? startNode))
        {
            allowedCenterlines.UnionWith(StartRunwayCenterlines(startNode, startHeadingTrue));
        }

        return new SearchContext(
            layout,
            startNodeId,
            destination,
            waypointSequence,
            authorized,
            holdShorts,
            category,
            wakeClass,
            preference,
            diagnosticLog
        )
        {
            AvoidedTaxiways = avoidedTaxiways,
            AvoidMode = avoidMode,
            ForbiddenOneWayMoves = forbiddenOneWay,
            OneWayMode = oneWayMode,
            BlockedTurnTriples = blocked.ForbiddenTurns,
            BlockedArcMoves = blocked.ForbiddenArcMoves,
            ImplicitConnectors = implicitConnectors,
            CrossingPairs = ResolveCrossingPairs(layout),
            WaypointTurnHints = waypointTurnHints,
            StartHeadingTrue = startHeadingTrue,
            StartPose = startPose,
            AircraftLengthFt = aircraftLengthFt,
            AllowedCenterlineNames = allowedCenterlines,
        };
    }

    /// <summary>
    /// The centreline names of the runway the aircraft stands on at <paramref name="startNode"/>: the one runway whose centreline
    /// passes through it; at a node on two or more runways' centrelines (a runway x runway crossing node), only the runway whose
    /// centreline edge out of the node lies nearest <paramref name="headingTrue"/>, either way along it. With no heading, every
    /// runway through the node.
    /// </summary>
    private static List<string> StartRunwayCenterlines(GroundNode startNode, double? headingTrue)
    {
        List<(IGroundEdge Edge, string Name)> centrelines =
        [
            .. startNode
                .Edges.Where(static edge => edge.IsRunwayCenterline)
                .Select(edge => (edge, RouteCostFunction.ResolveTaxiwayName(edge, startNode.Id))),
        ];
        List<string> names = [.. centrelines.Select(static c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase)];
        if ((names.Count <= 1) || (headingTrue is not { } heading))
        {
            return names;
        }

        (IGroundEdge _, string standing) = centrelines.MinBy(c =>
        {
            double diff = GeoMath.AbsBearingDifference(heading, GeoMath.BearingTo(startNode.Position, c.Edge.OtherNode(startNode).Position));
            return Math.Min(diff, 180.0 - diff);
        });
        return [standing];
    }

    /// <summary>
    /// Resolves the forbidden directed moves for <paramref name="layout"/>'s one-way constraints via
    /// <see cref="OneWayResolver"/> (per-layout cached), skipping the constraints that exempt <paramref name="wakeClass"/>.
    /// Empty when no database is initialized or the airport is unconfigured.
    /// </summary>
    private static IReadOnlySet<(int, int)> ResolveOneWayMoves(AirportGroundLayout layout, WakeTurbulenceData.WakeClass wakeClass) =>
        NavigationDatabase.InstanceOrNull is null ? EmptyForbiddenMoves : OneWayResolver.GetForbiddenMoves(layout, wakeClass);

    /// <summary>
    /// Resolves the blocked turns for <paramref name="layout"/> via <see cref="BlockedTurnResolver"/>
    /// (per-layout cached). Empty when no database is initialized or the airport is unconfigured.
    /// </summary>
    private static BlockedTurnResult ResolveBlockedTurns(AirportGroundLayout layout) =>
        NavigationDatabase.InstanceOrNull is null ? BlockedTurnResult.Empty : BlockedTurnResolver.GetBlocked(layout);

    /// <summary>
    /// Looks up the avoided-taxiway set for <paramref name="layout"/>'s airport from the global
    /// <see cref="NavigationDatabase"/>. Best-effort: returns an empty set when no database is
    /// initialized (e.g. synthetic-layout unit tests) or the airport is unconfigured. Reads a
    /// process-global catalog and mutates nothing — the layout is untouched.
    /// </summary>
    private static IReadOnlySet<string> ResolveAvoidedTaxiways(AirportGroundLayout layout)
    {
        NavigationDatabase? db = NavigationDatabase.InstanceOrNull;
        return db is null ? EmptyAvoidedTaxiways : db.AirportSidecars.GetAvoidedTaxiways(layout.AirportId);
    }

    /// <summary>
    /// Looks up the implicitly-allowed named connectors for <paramref name="layout"/>'s airport from the
    /// global <see cref="NavigationDatabase"/>. Best-effort: empty when no database is initialized or the
    /// airport is unconfigured.
    /// </summary>
    private static IReadOnlyList<ImplicitConnectorEntry> ResolveImplicitConnectors(AirportGroundLayout layout)
    {
        NavigationDatabase? db = NavigationDatabase.InstanceOrNull;
        return db is null ? [] : db.AirportSidecars.GetImplicitConnectors(layout.AirportId);
    }

    /// <summary>
    /// Looks up the taxiway pairs declared a crossing for <paramref name="layout"/>'s airport from the global
    /// <see cref="NavigationDatabase"/>. Best-effort: empty when no database is initialized or the airport is unconfigured.
    /// </summary>
    internal static IReadOnlyList<CrossingPair> ResolveCrossingPairs(AirportGroundLayout layout)
    {
        NavigationDatabase? db = NavigationDatabase.InstanceOrNull;
        return db is null ? [] : db.AirportSidecars.GetCrossingPairs(layout.AirportId);
    }

    /// <summary>
    /// Build the authorized-taxiway set from the waypoint sequence.
    /// Letter-only taxiway names (e.g., "A", "Y") become the authorization boundary.
    /// Numbered taxiways (e.g., "A1", "AY1") are excluded — they are always free.
    /// An implicit connector (e.g. "LF") is added when the sequence places its two
    /// <c>between</c> taxiways adjacent (unordered) — so it is authorized for "L F" but not "L A F".
    /// Returns null when the sequence is empty (auto-route — all taxiways allowed).
    /// </summary>
    internal static IReadOnlySet<string>? BuildAuthorizedTaxiwaySet(
        IReadOnlyList<string> waypointSequence,
        IReadOnlyList<ImplicitConnectorEntry> implicitConnectors
    )
    {
        if (waypointSequence.Count == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in waypointSequence)
        {
            if (IsLetterOnlyTaxiway(token))
            {
                set.Add(token);
            }
        }

        AddContextualConnectors(waypointSequence, implicitConnectors, set);

        return set.Count == 0 ? null : set;
    }

    private static void AddContextualConnectors(
        IReadOnlyList<string> waypointSequence,
        IReadOnlyList<ImplicitConnectorEntry> implicitConnectors,
        HashSet<string> set
    )
    {
        if (implicitConnectors.Count == 0)
        {
            return;
        }

        for (int i = 0; i + 1 < waypointSequence.Count; i++)
        {
            string a = waypointSequence[i];
            string b = waypointSequence[i + 1];
            foreach (ImplicitConnectorEntry connector in implicitConnectors)
            {
                if (connector.Between.Count == 2 && PairMatches(connector.Between[0], connector.Between[1], a, b))
                {
                    set.Add(connector.Connector);
                }
            }
        }
    }

    private static bool PairMatches(string x, string y, string a, string b)
    {
        bool forward = x.Equals(a, StringComparison.OrdinalIgnoreCase) && y.Equals(b, StringComparison.OrdinalIgnoreCase);
        bool reverse = x.Equals(b, StringComparison.OrdinalIgnoreCase) && y.Equals(a, StringComparison.OrdinalIgnoreCase);
        return forward || reverse;
    }

    /// <summary>
    /// Returns true when <paramref name="name"/> is a letter-only taxiway name
    /// (e.g., "A", "B", "Y") — controllers explicitly authorize these.
    /// Numbered taxiways ("A1", "AY1", "M1") contain at least one digit.
    /// Node-reference tokens ("#1234") and runway tokens are excluded.
    /// <c>RAMP</c> is apron / parking access, not a controller-authorized lettered taxiway, so it
    /// is excluded too — otherwise RAMP edges would draw an unauthorized-taxiway cost penalty
    /// (<see cref="RouteCostFunction"/>) and "not in the route issued" warnings
    /// (<see cref="RouteMaterialiser"/>) even though apron access is always permitted.
    /// </summary>
    public static bool IsLetterOnlyTaxiway(string name)
    {
        if (string.IsNullOrEmpty(name) || name[0] == '#')
        {
            return false;
        }

        if (name.Equals("RAMP", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (char c in name)
        {
            if (char.IsDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static DestinationDescriptor ResolveDestination(
        AirportGroundLayout layout,
        string? runwayId,
        string? parkingName,
        string? spotName,
        int? nodeId
    )
    {
        if (runwayId is not null)
        {
            return new DestinationDescriptor(null, runwayId, null, null, DestinationKind.Runway);
        }

        if (parkingName is not null)
        {
            // Try helipad first, then parking — matches AirportGroundLayout.FindParkingByName conventions
            // and lets the node's actual GroundNodeType drive DestinationKind classification.
            GroundNode? helipadNode = layout.FindHelipadByName(parkingName);
            if (helipadNode is not null)
            {
                return new DestinationDescriptor(helipadNode.Id, null, parkingName, null, DestinationKind.Helipad);
            }

            GroundNode? parkingNode = layout.FindParkingByName(parkingName);
            return new DestinationDescriptor(parkingNode?.Id, null, parkingName, null, DestinationKind.Parking);
        }

        if (spotName is not null)
        {
            int? resolvedId = layout.FindSpotNodeByName(spotName)?.Id;
            return new DestinationDescriptor(resolvedId, null, null, spotName, DestinationKind.Spot);
        }

        if (nodeId is not null)
        {
            return new DestinationDescriptor(nodeId, null, null, null, DestinationKind.Node);
        }

        return new DestinationDescriptor(null, null, null, null, DestinationKind.EndOfLastTaxiway);
    }
}

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Data.Airport;

public enum GroundNodeType
{
    TaxiwayIntersection,
    Parking,
    Spot,
    RunwayHoldShort,
    Helipad,
}

public sealed class GroundNode
{
    private LatLon _position;
    private TrueHeading? _trueHeading;

    public required int Id { get; init; }

    /// <summary>Geographic position of the node. Only the layout build moves it afterwards (<see cref="Relocate"/>).</summary>
    public required LatLon Position
    {
        get => _position;
        init => _position = value;
    }

    /// <summary>
    /// Moves the node to <paramref name="position"/>. The caller keeps the layout consistent with the move: the length of every
    /// edge at the node and any coordinate index holding it.
    /// </summary>
    /// <param name="position">The node's new position.</param>
    internal void Relocate(LatLon position) => _position = position;

    public required GroundNodeType Type { get; set; }
    public string? Name { get; init; }

    /// <summary>
    /// Parking heading (nose-in direction, degrees true). Only set for parking and helipad nodes.
    /// </summary>
    public TrueHeading? TrueHeading
    {
        get => _trueHeading;
        init => _trueHeading = value;
    }

    /// <summary>
    /// Sets <see cref="TrueHeading"/> once the node exists: the layout build derives the heading of a stand whose map carries
    /// none from the foot of the stand's connection, which is only known after the node has been created and connected.
    /// </summary>
    /// <param name="heading">The derived heading.</param>
    internal void SetTrueHeading(TrueHeading heading) => _trueHeading = heading;

    /// <summary>
    /// Whether the stand is pushed back or taxied out of, by its geometry alone (<see cref="StandDepartures.Classify"/>),
    /// so never <see cref="Airport.StandDeparture.Either"/>. Only set for Parking nodes, by the layout build; null on a
    /// parking node only in a layout serialised before this field existed, which reads as
    /// <see cref="Airport.StandDeparture.PushBack"/>. Read through <see cref="StandDepartures.StandDepartureOf"/>, which
    /// applies the airport sidecar's per-name overrides and area rules, and may answer any of the three.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StandDeparture? StandDeparture { get; set; }

    /// <summary>
    /// Runway ID that this hold-short node protects. Only set for RunwayHoldShort nodes.
    /// </summary>
    public RunwayIdentifier? RunwayId { get; set; }

    /// <summary>
    /// The runway this holding position is painted on, for a runway-edge bar that protects another runway (<see cref="RunwayId"/>)
    /// where two runways cross; null on every other node.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunwayIdentifier? EdgeOfRunway { get; set; }

    /// <summary>
    /// Whether this <see cref="GroundNodeType.RunwayHoldShort"/> node is a short bar: a fallback bar inside its runway's holding
    /// distance (true), or the runway's hold line (false). Set by the layout build for every hold-short node whose runway is in
    /// the layout; null on any other node, and on every node of a layout serialised before this field existed, where readers
    /// measure the bar's distance from the runway centerline instead.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsShortBar { get; set; }

    /// <summary>
    /// The index, among the airport's tower-cab videomap segments in file order, of the painted bar this
    /// <see cref="GroundNodeType.RunwayHoldShort"/> node was seated on (<see cref="RunwayPaintPairing"/>); null on a bar seated
    /// by the standoff rule and on every other node.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PaintSegmentIndex { get; set; }

    /// <summary>
    /// Adjacent edges for graph traversal. Populated during layout construction.
    /// Not serialized — rebuilt by <see cref="AirportGroundLayout.RebuildAdjacencyLists"/> after deserialization.
    /// </summary>
    [JsonIgnore]
    public List<IGroundEdge> Edges { get; init; } = [];

    /// <summary>
    /// Diagnostic provenance: which code path created or last modified this node.
    /// Not serialized — only populated during layout construction for debugging.
    /// </summary>
    [JsonIgnore]
    public string? Origin { get; set; }

    /// <summary>
    /// For tangent-point nodes created by <see cref="FilletArcGenerator"/>: the position of
    /// the intersection node this tangent was created for. Used during coincident-node merging
    /// to position the merged node at the midpoint between two source intersections.
    /// Null for non-tangent nodes.
    /// </summary>
    [JsonIgnore]
    public (double Lat, double Lon)? SourceIntersectionPosition { get; set; }
}

/// <summary>
/// Common interface for ground graph edges — straight lines and circular arcs.
/// Both <see cref="GroundEdge"/> and <see cref="GroundArc"/> implement this.
/// </summary>
public interface IGroundEdge
{
    /// <summary>The two endpoint nodes. Fixed-size 2, no implied direction.</summary>
    GroundNode[] Nodes { get; }
    string TaxiwayName { get; }
    double DistanceNm { get; }

    /// <summary>
    /// Returns true if this edge belongs to the given taxiway.
    /// For <see cref="GroundArc"/>s at junctions this also checks the secondary taxiway name.
    /// </summary>
    bool MatchesTaxiway(string name);

    /// <summary>
    /// True if this edge is a runway centerline segment — an edge that exists purely
    /// on the runway surface. For straight edges: TaxiwayName starts with "RWY".
    /// For arcs: true only if ALL taxiway names are RWY (same-taxiway runway arc).
    /// Junction arcs between a runway and a taxiway return false — they are transitions,
    /// not centerline segments.
    /// </summary>
    bool IsRunwayCenterline { get; }

    /// <summary>
    /// Returns true if this edge is a runway edge for the given designator.
    /// Runway edge names are "RWY{end1}/{end2}" (e.g., "RWY10L/28R");
    /// this checks if <paramref name="designator"/> matches either end.
    /// </summary>
    bool MatchesRunway(string designator);

    /// <summary>True if this edge is a ramp connection (TaxiwayName is "RAMP").</summary>
    bool IsRamp { get; }

    /// <summary>
    /// Maximum safe speed (kts) for traversing this edge for the given aircraft category.
    /// Straight edges return <see cref="double.MaxValue"/>; arcs compute from a lateral-acceleration
    /// (tire-scrub / comfort) limit on the curvature radius, capped by the angle-based corner speed.
    /// </summary>
    double MaxSafeSpeedKts(AircraftCategory category);

    /// <summary>
    /// Returns true if this edge shares any taxiway name with <paramref name="other"/>.
    /// W overlaps W/W3 → true. Use for "could these be part of the same route?" checks.
    /// </summary>
    bool SharesTaxiway(IGroundEdge other);

    /// <summary>
    /// Returns true if this edge has the exact same taxiway identity as <paramref name="other"/>.
    /// W == W → true, W != W/W3 → false. Use for "is this the same taxiway continuing?" checks.
    /// </summary>
    bool SameTaxiway(IGroundEdge other);

    GroundNode OtherNode(GroundNode node);
    int OtherNodeId(int nodeId);
    bool HasNode(int nodeId);

    /// <summary>
    /// Diagnostic provenance: which code path created or last modified this edge/arc.
    /// Not serialized — only populated during layout construction for debugging.
    /// </summary>
    string? Origin { get; set; }

    /// <summary>
    /// Create a <see cref="DirectionalEdge"/> capturing a specific traversal direction.
    /// </summary>
    DirectionalEdge Directed(GroundNode fromNode, GroundNode toNode);

    /// <summary>
    /// Checks if a runway edge name (e.g., "RWY10L/28R") contains the given designator
    /// as an exact segment match. Strips the "RWY" prefix, splits by "/", and checks each part.
    /// </summary>
    static bool RunwayNameContainsDesignator(string rwyEdgeName, string designator)
    {
        // "RWY10L/28R" → "10L/28R" → ["10L", "28R"]. Normalize each end and the query so a
        // single-digit designator matches its zero-padded form ("8R" == "08R"). RunwayIdentifier
        // normalizes the same way; the two matchers must agree or auto-routing mis-resolves a
        // bare "RWY 8R" against an "08R/26L" edge.
        ReadOnlySpan<char> name = rwyEdgeName.AsSpan();
        if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
        {
            name = name[3..];
        }

        string normalizedDesignator = RunwayIdentifier.NormalizeDesignator(designator);
        foreach (Range part in name.Split('/'))
        {
            if (RunwayIdentifier.NormalizeDesignator(name[part].ToString()).Equals(normalizedDesignator, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// A non-directional straight edge in the airport ground graph connecting two nodes.
/// <c>Nodes[0]</c> and <c>Nodes[1]</c> are the two endpoints — no implied direction.
/// For directional traversal (routes, navigation), wrap via <see cref="Directed"/>.
/// </summary>
public sealed class GroundEdge : IGroundEdge
{
    /// <summary>The two endpoint nodes. Fixed-size 2, no implied direction.</summary>
    public required GroundNode[] Nodes { get; init; }
    public required string TaxiwayName { get; init; }
    public required double DistanceNm { get; set; }

    /// <inheritdoc/>
    [JsonIgnore]
    public string? Origin { get; set; }

    /// <summary>
    /// Intermediate coordinates along this edge (lat, lon pairs) for curved paths.
    /// Does NOT include endpoint node positions — those are looked up from <see cref="Nodes"/>.
    /// </summary>
    public List<(double Lat, double Lon)> IntermediatePoints { get; init; } = [];

    public bool MatchesTaxiway(string name) => string.Equals(TaxiwayName, name, StringComparison.OrdinalIgnoreCase);

    public double MaxSafeSpeedKts(AircraftCategory category) => double.MaxValue;

    public bool SharesTaxiway(IGroundEdge other) => other.MatchesTaxiway(TaxiwayName);

    public bool SameTaxiway(IGroundEdge other) =>
        other switch
        {
            GroundEdge e => string.Equals(TaxiwayName, e.TaxiwayName, StringComparison.OrdinalIgnoreCase),
            GroundArc { TaxiwayNames.Length: 1 } a => string.Equals(TaxiwayName, a.TaxiwayNames[0], StringComparison.OrdinalIgnoreCase),
            _ => false, // junction arc has multiple names — never "same" as a single-name edge
        };

    public bool IsRunwayCenterline => IsRunwayCenterlineName(TaxiwayName);

    /// <summary>
    /// Whether <paramref name="name"/> names a runway centreline (<c>RWY01L/19R</c>), not a <c>RWY…:link</c> crossing connector.
    /// </summary>
    public static bool IsRunwayCenterlineName(string name) => name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) && !name.Contains(":link");

    /// <summary>
    /// True if this edge is a runway-crossing connector (<c>RWY…:link</c>) joining a taxiway
    /// hold-short representative to the runway centerline. These are connectivity artifacts, not
    /// taxi corners — fillet must ignore them (never curve a taxiway onto a runway crossing link).
    /// </summary>
    public bool IsRunwayCrossingLink => IsRunwayCrossingLinkName(TaxiwayName);

    /// <summary>The suffix that marks a runway-crossing connector's edge name (<c>"RWY10L/28R:link"</c>).</summary>
    public const string RunwayCrossingLinkSuffix = ":link";

    /// <summary>
    /// True when <paramref name="name"/> carries a runway-crossing <c>:link</c>: the name of a <see cref="IsRunwayCrossingLink"/>
    /// edge, or of a junction arc that joins one.
    /// </summary>
    public static bool IsRunwayCrossingLinkName(string name) => name.Contains(RunwayCrossingLinkSuffix, StringComparison.OrdinalIgnoreCase);

    public bool MatchesRunway(string designator) => IsRunwayCenterline && IGroundEdge.RunwayNameContainsDesignator(TaxiwayName, designator);

    public bool IsRamp => string.Equals(TaxiwayName, "RAMP", StringComparison.OrdinalIgnoreCase);

    public GroundNode OtherNode(GroundNode node) => Nodes[0].Id == node.Id ? Nodes[1] : Nodes[0];

    public int OtherNodeId(int nodeId) => Nodes[0].Id == nodeId ? Nodes[1].Id : Nodes[0].Id;

    public bool HasNode(int nodeId) => Nodes[0].Id == nodeId || Nodes[1].Id == nodeId;

    public DirectionalEdge Directed(GroundNode fromNode, GroundNode toNode) =>
        new()
        {
            Edge = this,
            FromNode = fromNode,
            ToNode = toNode,
        };
}

/// <summary>
/// A circular arc edge connecting two tangent-point nodes at a filleted intersection.
/// Bidirectional — can be traversed in either direction. The navigator follows
/// the curve using lookahead-based path tracking rather than point-to-point steering.
/// <para>
/// The arc is always the minor arc (shorter path around the circle, ≤180°).
/// Sweep direction is determined at traversal time by which node is "from" vs "to".
/// Start/end angles are derived from <c>BearingTo(Center, Node)</c> — not stored.
/// </para>
/// </summary>
public sealed class GroundArc : IGroundEdge
{
    public required GroundNode[] Nodes { get; init; }

    /// <inheritdoc/>
    [JsonIgnore]
    public string? Origin { get; set; }

    /// <summary>
    /// Bezier control points P1 and P2. P0 = Nodes[0].Lat/Lon, P3 = Nodes[1].Lat/Lon.
    /// P1 lies along edge-A direction from P0; P2 lies along edge-B direction from P3.
    /// </summary>
    public required double P1Lat { get; set; }
    public required double P1Lon { get; set; }
    public required double P2Lat { get; set; }
    public required double P2Lon { get; set; }

    /// <summary>
    /// Tightest radius of curvature along the bezier, precomputed at construction time.
    /// Used for worst-case speed constraint back-propagation.
    /// </summary>
    public required double MinRadiusOfCurvatureFt { get; set; }

    // --- Fillet construction parameters ---
    // Stored so that later passes (e.g., MergeCoincidentNodes) can recompute P1/P2
    // from the new node positions instead of translating stale control points.
    // Serialized, so a layout read back from an archive gives the corner speeds and
    // route costs of the parsed one bit for bit.

    /// <summary>
    /// Bearing (degrees true) from Nodes[0] toward the fillet intersection center.
    /// This is the direction P1 was projected along during construction. May differ
    /// from the simple reverse of the outbound edge bearing when the tangent point
    /// was placed past shape-point nodes during the taxiway walk.
    /// </summary>
    public double EdgeBearingAtNode0Deg { get; set; }

    /// <summary>
    /// Bearing (degrees true) from Nodes[1] toward the fillet intersection center.
    /// This is the direction P2 was projected along during construction.
    /// </summary>
    public double EdgeBearingAtNode1Deg { get; set; }

    /// <summary>
    /// Turn angle (degrees) between the two edges that this arc bridges.
    /// Used with kappa = (4/3) * tan(sweep/4) to compute control point depth.
    /// </summary>
    public double TurnAngleDeg { get; set; }

    public required double DistanceNm { get; set; }

    /// <summary>
    /// The taxiway(s) this arc belongs to. Length 1 when both edges share the same name,
    /// length 2 at a junction between different taxiways (e.g., ["W", "W3"]).
    /// No implied precedence — the arc belongs equally to both.
    /// </summary>
    public required string[] TaxiwayNames { get; init; }

    /// <summary>
    /// Display name for the arc: single name for same-taxiway arcs, "W - W3" for junctions.
    /// Uses " - " separator to avoid collision with "/" in runway identifiers (e.g., "RWY30/12").
    /// For membership checks, use <see cref="MatchesTaxiway"/> instead.
    /// </summary>
    public string TaxiwayName => TaxiwayNames.Length == 1 ? TaxiwayNames[0] : string.Join(" - ", TaxiwayNames);

    public bool MatchesTaxiway(string name)
    {
        foreach (string twName in TaxiwayNames)
        {
            if (string.Equals(twName, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The id of the junction node whose corner the fillet generator built this arc to round, or null for an arc built for
    /// none. Serialized, so a layout read back from a recording archive or a checkpoint still names it; a layout written
    /// before it was recorded reads null.
    /// </summary>
    public int? CornerNodeId { get; set; }

    /// <summary>
    /// The arc rounds the corner at <paramref name="junction"/>: its shape's <see cref="Corner"/> is that node, or the fillet
    /// generator built it for that node's corner (<see cref="CornerNodeId"/>) where another fillet's node splits an edge
    /// between the arc's ends and the junction.
    /// </summary>
    /// <param name="junction">The junction node.</param>
    /// <returns>Whether the arc rounds that corner.</returns>
    public bool CornersAt(GroundNode junction) => ((Corner() is { } corner) && (corner.Node.Id == junction.Id)) || (CornerNodeId == junction.Id);

    /// <summary>
    /// The corner this arc cuts: the node both of its ends reach by a straight edge (the junction the fillet rounds), with the
    /// two straight edges from it to the arc's ends; null for an arc built without one.
    /// </summary>
    public (GroundNode Node, IGroundEdge ToFirst, IGroundEdge ToSecond)? Corner()
    {
        GroundNode a = Nodes[0];
        GroundNode b = Nodes[1];
        foreach (IGroundEdge fromA in a.Edges)
        {
            if (fromA is GroundArc)
            {
                continue;
            }

            GroundNode candidate = fromA.OtherNode(a);
            if (candidate.Id == b.Id)
            {
                continue;
            }

            IGroundEdge? fromB = b.Edges.FirstOrDefault(e => (e is not GroundArc) && (e.OtherNode(b).Id == candidate.Id));
            if (fromB is not null)
            {
                return (candidate, fromA, fromB);
            }
        }

        return null;
    }

    /// <summary>
    /// Construct a <see cref="CubicBezier"/> from this arc's control points and node positions.
    /// </summary>
    public CubicBezier ToBezier() =>
        new(Nodes[0].Position.Lat, Nodes[0].Position.Lon, P1Lat, P1Lon, P2Lat, P2Lon, Nodes[1].Position.Lat, Nodes[1].Position.Lon);

    /// <summary>How many chords the arc is sampled into when a distance is measured along it rather than by its parameter.</summary>
    private const int LengthSamples = 64;

    /// <summary>
    /// The point <paramref name="alongFt"/> along this arc measured from <paramref name="from"/>, walking the curve, since
    /// neither its parameter nor the chord between its nodes is proportional to its length.
    /// </summary>
    /// <param name="from">The end the distance is measured from.</param>
    /// <param name="alongFt">Distance along the arc in feet.</param>
    /// <returns>The point on the arc.</returns>
    public LatLon PointAtFt(GroundNode from, double alongFt)
    {
        bool forward = Nodes[0].Id == from.Id;
        CubicBezier curve = ToBezier();
        double wantFt = Math.Max(0.0, alongFt);
        double walkedFt = 0.0;
        (double Lat, double Lon) previous = curve.Evaluate(forward ? 0.0 : 1.0);
        for (int i = 1; i <= LengthSamples; i++)
        {
            double t = forward ? (double)i / LengthSamples : 1.0 - ((double)i / LengthSamples);
            (double lat, double lon) = curve.Evaluate(t);
            double stepFt = GeoMath.DistanceNm(new LatLon(previous.Lat, previous.Lon), new LatLon(lat, lon)) * GeoMath.FeetPerNm;
            if ((walkedFt + stepFt) >= wantFt)
            {
                double frac = stepFt <= 0.0 ? 0.0 : (wantFt - walkedFt) / stepFt;
                return new LatLon(previous.Lat + ((lat - previous.Lat) * frac), previous.Lon + ((lon - previous.Lon) * frac));
            }

            walkedFt += stepFt;
            previous = (lat, lon);
        }

        return new LatLon(previous.Lat, previous.Lon);
    }

    /// <summary>
    /// Where <paramref name="point"/> lies against this arc: how far (ft) along it from <paramref name="from"/> its nearest
    /// point is, and how far (ft) off the arc the point is. The arc is walked as <see cref="LengthSamples"/> chords and the
    /// point projected onto the nearest one, so a point on the curve reads its along-arc distance to well under a foot.
    /// </summary>
    /// <param name="from">The end the distance is measured from.</param>
    /// <param name="point">The point to place along the arc.</param>
    /// <returns>The distance along the arc and the distance off it, both in feet.</returns>
    public (double AlongFt, double OffFt) Locate(GroundNode from, LatLon point)
    {
        bool forward = Nodes[0].Id == from.Id;
        CubicBezier curve = ToBezier();
        double bestAlongFt = 0.0;
        double bestOffFt = double.MaxValue;
        double walkedFt = 0.0;
        (double Lat, double Lon) start = curve.Evaluate(forward ? 0.0 : 1.0);
        var previous = new LatLon(start.Lat, start.Lon);
        for (int i = 1; i <= LengthSamples; i++)
        {
            double t = forward ? (double)i / LengthSamples : 1.0 - ((double)i / LengthSamples);
            (double lat, double lon) = curve.Evaluate(t);
            var next = new LatLon(lat, lon);
            double stepFt = GeoMath.DistanceNm(previous, next) * GeoMath.FeetPerNm;
            double offFt = GeoMath.DistanceToSegmentFt(point, previous, next);
            if (offFt < bestOffFt)
            {
                bestOffFt = offFt;
                bestAlongFt = walkedFt + AlongChordFt(previous, next, stepFt, point);
            }

            walkedFt += stepFt;
            previous = next;
        }

        return (bestAlongFt, bestOffFt);
    }

    /// <summary>How far (ft) from <paramref name="a"/> the projection of <paramref name="point"/> onto the chord a→b falls, within it.</summary>
    private static double AlongChordFt(LatLon a, LatLon b, double chordFt, LatLon point)
    {
        if (chordFt <= 0.0)
        {
            return 0.0;
        }

        double toAFt = GeoMath.DistanceNm(point, a) * GeoMath.FeetPerNm;
        double toBFt = GeoMath.DistanceNm(point, b) * GeoMath.FeetPerNm;
        double alongFt = ((toAFt * toAFt) - (toBFt * toBFt) + (chordFt * chordFt)) / (2.0 * chordFt);
        return Math.Clamp(alongFt, 0.0, chordFt);
    }

    /// <summary>
    /// Maximum safe taxi speed (kts) along this arc, the min of three curvature limits, floored at
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/> so a degenerate-radius arc never commands a stop:
    /// <list type="bullet">
    /// <item>a lateral-acceleration limit — the speed at which centripetal acceleration v²/r reaches
    /// <see cref="CategoryPerformance.TaxiLateralAccelMps2"/> (degrades as √r: ~4.7 kt @15 ft, ~7.6 kt @40 ft, ~9.1 kt @56 ft);</item>
    /// <item>the angle-based <see cref="CategoryPerformance.CornerSpeedForAngle"/> ceiling;</item>
    /// <item>a yaw-rate limit <c>v = ω·r</c> at the gear-limited <see cref="CategoryPerformance.GroundTurnRate"/>
    /// (<see cref="CategoryPerformance.TurnRateLimitedSpeedKts"/>) — without it a tight fillet whose lateral-accel
    /// speed exceeds ω·r is traversed faster than the nose wheel can track, and the aircraft yaws past the ceiling
    /// (the KOAK taxi-out fillet swung 45 °/s at 20 kt). This is the arc analogue of the straight-segment
    /// <see cref="CategoryPerformance.GroundYawRateAtSpeed(AircraftCategory, string?, double)"/> coupling.</item>
    /// </list>
    /// </summary>
    public double MaxSafeSpeedKts(AircraftCategory category) => SafeSpeedForRadiusKts(category, MinRadiusOfCurvatureFt);

    /// <summary>
    /// The <see cref="MaxSafeSpeedKts"/> limits evaluated at one radius of curvature: lateral acceleration
    /// and the yaw-rate coupling at that radius, and the angle-comfort ceiling for the arc's <em>whole</em> turn
    /// angle — a per-corner workload ceiling, not a local term, so it applies uniformly along the curve and
    /// bounds how much a gentle stretch may run ahead of a tight one — floored at
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/>.
    /// </summary>
    public double SafeSpeedForRadiusKts(AircraftCategory category, double radiusFt)
    {
        double radiusM = radiusFt * CategoryPerformance.MetersPerFoot;
        double lateralAccelKts = Math.Sqrt(CategoryPerformance.TaxiLateralAccelMps2 * radiusM) / CategoryPerformance.KnotsToMetersPerSecond;
        double cornerCeilingKts = CategoryPerformance.CornerSpeedForAngle(category, TurnAngleDeg);
        double yawRateKts = CategoryPerformance.TurnRateLimitedSpeedKts(category, radiusFt);
        double curvatureCapKts = Math.Min(Math.Min(lateralAccelKts, cornerCeilingKts), yawRateKts);
        return Math.Max(curvatureCapKts, CategoryPerformance.SlowTurnSpeedKts);
    }

    /// <summary>One point of <see cref="SpeedProfile"/>: arc length from <c>Nodes[0]</c> and the local cornering speed there.</summary>
    public readonly record struct SpeedSample(double LengthFt, double SpeedKts);

    private const int SpeedProfileSamples = 16;

    /// <summary>Scan resolution for the curve's tightest point: a finer scan than the stored <see cref="MinRadiusOfCurvatureFt"/> one.</summary>
    private const int TightestPointScanSamples = 64;

    /// <summary>A tightest point this close in t to an evenly spaced sample is that sample: no second one is inserted.</summary>
    private const double TightestSampleDedupeT = 1e-3;
    private readonly Dictionary<AircraftCategory, SpeedSample[]> _speedProfiles = [];

    /// <summary>
    /// Local cornering-speed profile along the stored curve (from <c>Nodes[0]</c>): evenly spaced parameter
    /// samples with their arc length and <see cref="SafeSpeedForRadiusKts"/> at the local radius of curvature.
    /// A distorted cubic — one long gentle sweep with a single tight stretch, which the fillet generator emits
    /// at asymmetric junctions — is slow only where it is tight; <see cref="MaxSafeSpeedKts"/>, the tightest
    /// point alone, would hold the whole length at walking pace (SFO junction J133's B bend: 107 ft and 56°
    /// with a 22 ft minimum radius, 21 s at 3 kt). Samples are evenly spaced in the curve parameter, not in
    /// arc length, plus one more at the curve's true tightest point (<see cref="CubicBezier.MinRadiusOfCurvature"/>)
    /// when that falls between two of them, so the profile's slowest sample is the curve's real minimum and a reader
    /// taking the lower of two neighbouring samples is never faster than the curve allows between them. Ordered by
    /// arc length, first sample at <c>Nodes[0]</c> and last at <c>Nodes[^1]</c>. Cached per category; the geometry is
    /// fixed once the layout is built.
    /// </summary>
    public IReadOnlyList<SpeedSample> SpeedProfile(AircraftCategory category)
    {
        lock (_speedProfiles)
        {
            if (!_speedProfiles.TryGetValue(category, out SpeedSample[]? profile))
            {
                profile = BuildSpeedProfile(category);
                _speedProfiles[category] = profile;
            }

            return profile;
        }
    }

    private SpeedSample[] BuildSpeedProfile(AircraftCategory category)
    {
        CubicBezier curve = ToBezier();
        double refLat = Nodes[0].Position.Lat;
        List<double> parameters = SpeedProfileParameters(curve, refLat);
        var samples = new SpeedSample[parameters.Count];
        double lengthFt = 0.0;
        (double Lat, double Lon) previous = curve.Evaluate(0.0);
        for (int i = 0; i < parameters.Count; i++)
        {
            double t = parameters[i];
            if (i > 0)
            {
                (double Lat, double Lon) point = curve.Evaluate(t);
                lengthFt += GeoMath.DistanceNm(new LatLon(previous.Lat, previous.Lon), new LatLon(point.Lat, point.Lon)) * GeoMath.FeetPerNm;
                previous = point;
            }

            samples[i] = new SpeedSample(lengthFt, SafeSpeedForRadiusKts(category, curve.RadiusOfCurvatureFt(t, refLat)));
        }

        return samples;
    }

    /// <summary>
    /// The curve parameters <see cref="SpeedProfile"/> samples, ascending: the evenly spaced ones, plus the true
    /// tightest point unless it lies within <see cref="TightestSampleDedupeT"/> of one of them (the ends included).
    /// </summary>
    private static List<double> SpeedProfileParameters(CubicBezier curve, double refLat)
    {
        var parameters = new List<double>(SpeedProfileSamples + 2);
        for (int i = 0; i <= SpeedProfileSamples; i++)
        {
            parameters.Add((double)i / SpeedProfileSamples);
        }

        (double tightestT, _) = curve.MinRadiusOfCurvature(refLat, TightestPointScanSamples);
        double nearestUniformT = Math.Round(tightestT * SpeedProfileSamples) / SpeedProfileSamples;
        if (Math.Abs(tightestT - nearestUniformT) > TightestSampleDedupeT)
        {
            parameters.Add(tightestT);
            parameters.Sort();
        }

        return parameters;
    }

    /// <summary>
    /// Seconds to play the whole arc at its local cornering speed, stepping between profile samples with no
    /// acceleration or braking between them — a lower bound on what the navigator actually flies, used to rank
    /// route candidates, not to predict a taxi time.
    /// </summary>
    public double TraversalSeconds(AircraftCategory category)
    {
        IReadOnlyList<SpeedSample> profile = SpeedProfile(category);
        double seconds = 0.0;
        for (int i = 1; i < profile.Count; i++)
        {
            double stepFt = profile[i].LengthFt - profile[i - 1].LengthFt;
            double speedKts = Math.Min(profile[i].SpeedKts, profile[i - 1].SpeedKts);
            seconds += stepFt / (speedKts * GeoMath.FeetPerNm / 3600.0);
        }

        return seconds;
    }

    public bool SharesTaxiway(IGroundEdge other)
    {
        foreach (string twName in TaxiwayNames)
        {
            if (other.MatchesTaxiway(twName))
            {
                return true;
            }
        }

        return false;
    }

    public bool SameTaxiway(IGroundEdge other)
    {
        if (other is GroundArc otherArc)
        {
            // Same if name sets are identical
            if (TaxiwayNames.Length != otherArc.TaxiwayNames.Length)
            {
                return false;
            }

            foreach (string name in TaxiwayNames)
            {
                if (!otherArc.MatchesTaxiway(name))
                {
                    return false;
                }
            }

            return true;
        }

        // Arc vs straight edge: same only if the arc has a single name that matches
        return TaxiwayNames.Length == 1 && other.MatchesTaxiway(TaxiwayNames[0]);
    }

    /// <summary>
    /// Always false — a runway centerline is straight by definition. Arcs are never
    /// centerline segments; they are either taxiway junctions or same-taxiway curves.
    /// </summary>
    public bool IsRunwayCenterline => false;

    /// <summary>
    /// True if this arc connects a runway edge to a taxiway edge — the transition
    /// between the runway surface and a taxiway. Exactly one name is RWY, at least one is not.
    /// </summary>
    public bool IsRunwayJunction
    {
        get
        {
            if (TaxiwayNames.Length < 2)
            {
                return false;
            }

            bool hasRwy = false;
            bool hasNonRwy = false;
            foreach (string name in TaxiwayNames)
            {
                if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
                {
                    hasRwy = true;
                }
                else
                {
                    hasNonRwy = true;
                }
            }

            return hasRwy && hasNonRwy;
        }
    }

    /// <summary>
    /// True if this is a membership junction arc between two TAXIWAYS (e.g. "A - Q1", "A - RAMP")
    /// — a turn OFF the current taxiway onto a crossing one, not a continuation of it. Excludes
    /// runway-crossing arcs (<see cref="IsRunwayJunction"/>, e.g. "H - RWY01L/19R"), which DO
    /// continue the taxiway across a runway. Used by requirement ① to rank a single-name
    /// continuation above such an arc when walking a named taxiway.
    /// </summary>
    public bool IsMembershipTaxiwayJunctionArc => TaxiwayNames.Length >= 2 && !IsRunwayJunction;

    public bool MatchesRunway(string designator)
    {
        foreach (string name in TaxiwayNames)
        {
            if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) && IGroundEdge.RunwayNameContainsDesignator(name, designator))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsRamp => string.Equals(TaxiwayNames[0], "RAMP", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the first non-runway taxiway name from this arc.
    /// E.g., for TaxiwayNames = ["G", "RWY28R/10L"], returns "G".
    /// Falls back to TaxiwayName if all names are runway names.
    /// </summary>
    public string FirstNonRunwayName()
    {
        foreach (string name in TaxiwayNames)
        {
            if (!name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return TaxiwayName;
    }

    public GroundNode OtherNode(GroundNode node) => Nodes[0].Id == node.Id ? Nodes[1] : Nodes[0];

    public int OtherNodeId(int nodeId) => Nodes[0].Id == nodeId ? Nodes[1].Id : Nodes[0].Id;

    public bool HasNode(int nodeId) => Nodes[0].Id == nodeId || Nodes[1].Id == nodeId;

    public DirectionalEdge Directed(GroundNode fromNode, GroundNode toNode) =>
        new()
        {
            Edge = this,
            FromNode = fromNode,
            ToNode = toNode,
        };

    /// <summary>
    /// Returns the tangent bearing at <paramref name="atNode"/> when traversing the arc
    /// from <paramref name="fromNode"/> toward the arc's other end.
    /// Computed from the bezier tangent direction at the relevant endpoint.
    /// <paramref name="atNode"/> must be one of the arc's two nodes.
    /// </summary>
    public double TangentBearingAt(GroundNode atNode, GroundNode fromNode)
    {
        CubicBezier bezier = ToBezier();
        bool forward = fromNode.Id == Nodes[0].Id;

        if (forward)
        {
            // Forward traversal: P0→P3. t=0 at fromNode, t=1 at toNode.
            return atNode.Id == fromNode.Id ? bezier.TangentBearing(0.0) : bezier.TangentBearing(1.0);
        }

        // Reversed traversal: P3→P0. Tangent directions flip 180°.
        double t = atNode.Id == fromNode.Id ? 1.0 : 0.0;
        return (bezier.TangentBearing(t) + 180.0) % 360.0;
    }
}

/// <summary>
/// A directional view of an <see cref="IGroundEdge"/> — captures a specific traversal direction.
/// Created when building routes/paths. Multiple instances can reference the same edge
/// (different directions, or same direction for U-turns).
/// </summary>
public sealed class DirectionalEdge
{
    public required IGroundEdge Edge { get; init; }
    public required GroundNode FromNode { get; init; }
    public required GroundNode ToNode { get; init; }

    public string TaxiwayName => Edge.TaxiwayName;
    public double DistanceNm => Edge.DistanceNm;
    public int FromNodeId => FromNode.Id;
    public int ToNodeId => ToNode.Id;

    /// <summary>
    /// Bearing at the start of traversal (departing FromNode).
    /// For arcs: tangent at FromNode in the sweep direction.
    /// For straight edges: bearing from FromNode to ToNode.
    /// </summary>
    public double DepartureBearing =>
        Edge is GroundArc arc ? arc.TangentBearingAt(FromNode, FromNode) : GeoMath.BearingTo(FromNode.Position, ToNode.Position);

    /// <summary>
    /// Bearing at the end of traversal (arriving at ToNode).
    /// For arcs: tangent at ToNode continuing in the same sweep direction as the traversal.
    /// For straight edges: bearing from FromNode to ToNode (same as departure).
    /// </summary>
    public double ArrivalBearing =>
        Edge is GroundArc arc ? arc.TangentBearingAt(ToNode, FromNode) : GeoMath.BearingTo(FromNode.Position, ToNode.Position);
}

public sealed class GroundRunway
{
    public required string Name { get; init; }
    public required List<(double Lat, double Lon)> Coordinates { get; init; }
    public required double WidthFt { get; init; }

    /// <summary>
    /// Author-specified runway holding-position standoff in feet from centerline (vNAS map <c>holdShortDistance</c>). Null
    /// when unset. One input of the resolved standoff (<see cref="HoldShortStandoffFt"/>, by
    /// <see cref="HoldShortStandoff.BaseSeparationFt"/>), which uses it unless the runway is paint-calibrated (a tower-cab
    /// videomap pairs at least <see cref="HoldShortStandoff.MinCalibrationBars"/> of its bars, so
    /// <see cref="HoldShortStandoff.CalibratedFt"/> wins) or it is more than 15 ft below the rule value on a runway in the
    /// 250 ft class.
    /// </summary>
    public double? HoldShortDistanceFt { get; init; }

    /// <summary>
    /// The runway's resolved base hold-short separation S in feet from centerline: the distance its hold-line bars were
    /// seated at by the layout build (<see cref="HoldShortStandoff.BaseSeparationFt"/>): with a tower-cab videomap that pairs
    /// at least <see cref="HoldShortStandoff.MinCalibrationBars"/> of its bars, the paint calibration
    /// (<see cref="HoldShortStandoff.CalibratedFt"/>) wins; else from the authored <see cref="HoldShortDistanceFt"/> and the
    /// runway's width, length, ILS category and elevation. Null only in a layout serialised before this field existed, where
    /// readers fall back to <see cref="HoldShortDistanceFt"/>, else <see cref="RunwayCrossingDetector.HoldShortDistanceForWidth"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HoldShortStandoffFt { get; init; }

    /// <summary>
    /// Build diagnostic: how many of the runway's boundary crossings the paint planning pass had not seen (an earlier
    /// runway's bar split their boundary edge), so seating paired them with paint itself. Zero with no videomap. Not
    /// serialized; zero in a deserialized layout.
    /// </summary>
    [JsonIgnore]
    public int UnplannedPaintCrossings { get; init; }

    /// <summary>
    /// Canonical per-end identity parsed from <see cref="Name"/> (zero-pad-normalized ends, e.g.
    /// "9 - 27" → End1 "09", End2 "27"). Use this — and the <see cref="MatchesEnd"/> /
    /// <see cref="TurnoffForEnd"/> / <see cref="NoTurnoffForEnd"/> helpers — for any per-end lookup,
    /// never a raw string compare against <see cref="EndDesignators"/>, so single-digit runways
    /// match whether the caller passes the FAA "9" or the normalized "09" form.
    /// </summary>
    public RunwayIdentifier Id => RunwayIdentifier.Parse(Name);

    /// <summary>
    /// The two end designators parsed from <see cref="Name"/> (e.g. "28R - 10L" → ["28R", "10L"]).
    /// Accepts the canonical dash-with-spaces form authored in GeoJSON as well as a bare "X-Y"
    /// fallback for any publisher that omits the spaces. Use this everywhere a runway name needs
    /// to be split into ends so the separator stays consistent across the codebase.
    /// </summary>
    public IReadOnlyList<string> EndDesignators => Name.Split('-', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Author-specified preferred turn-off side per landing-end designator (left/right of nose at rollout).
    /// In ATCTrainer airport files, "turnoff" is one value per physical runway, expressed relative to the
    /// first-named end's heading. Parsing flips it for the second end so the same physical side resolves
    /// regardless of which direction the aircraft lands. Empty when no turnoff is authored. Keyed by the
    /// zero-pad-normalized designator; read it via <see cref="TurnoffForEnd"/>, never the raw map.
    /// </summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, ExitSide> TurnoffByEnd
    {
        private get;
        init => field = new Dictionary<string, ExitSide>(value, StringComparer.OrdinalIgnoreCase);
    } = new Dictionary<string, ExitSide>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Author-specified pattern altitude in feet AGL above field elevation. Null when unset.</summary>
    public double? PatternAltitudeAglFt { get; init; }

    /// <summary>Author-specified downwind offset from runway centerline in nm. Null when unset.</summary>
    public double? PatternSizeNm { get; init; }

    /// <summary>
    /// Forbidden exit taxiways keyed by landing end designator (e.g. "10L"). Exact-name match.
    /// Empty for ends without restrictions. Keyed by the zero-pad-normalized designator; read it
    /// via <see cref="NoTurnoffForEnd"/>, never the raw map.
    /// </summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NoTurnoffByEnd
    {
        private get;
        init => field = new Dictionary<string, IReadOnlyList<string>>(value, StringComparer.OrdinalIgnoreCase);
    } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Author-specified displaced-threshold distance in feet per landing-end designator (vNAS map
    /// <c>threshold</c>, e.g. <c>"0 - 957"</c>). Absent ends carry no displacement. Keyed by the
    /// zero-pad-normalized designator; read it via <see cref="ThresholdDisplacementForEnd"/>, never
    /// the raw map.
    /// </summary>
    [JsonInclude]
    public IReadOnlyDictionary<string, double> ThresholdDisplacementFtByEnd
    {
        private get;
        init => field = new Dictionary<string, double>(value, StringComparer.OrdinalIgnoreCase);
    } = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when either end of this runway is <paramref name="designator"/> (zero-pad-normalized, so "9" matches "09").</summary>
    public bool MatchesEnd(string designator) => Id.Contains(designator);

    /// <summary>Author-specified preferred turn-off side for the given landing end, or null when none is authored.</summary>
    public ExitSide? TurnoffForEnd(string designator) =>
        TurnoffByEnd.TryGetValue(RunwayIdentifier.NormalizeDesignator(designator), out ExitSide side) ? side : null;

    /// <summary>Author-specified forbidden turn-off taxiways for the given landing end (empty when none).</summary>
    public IReadOnlyList<string> NoTurnoffForEnd(string designator) =>
        NoTurnoffByEnd.TryGetValue(RunwayIdentifier.NormalizeDesignator(designator), out IReadOnlyList<string>? names) ? names : [];

    /// <summary>Displaced-threshold distance in feet for the given landing end; 0 when none is authored.</summary>
    public double ThresholdDisplacementForEnd(string designator) =>
        ThresholdDisplacementFtByEnd.TryGetValue(RunwayIdentifier.NormalizeDesignator(designator), out double ft) ? ft : 0;

    /// <summary>
    /// The landing threshold of <paramref name="designator"/> and the true course flown onto it.
    /// <see cref="Coordinates"/> endpoints are <em>pavement</em> ends, so the authored displacement is
    /// applied downfield along the landing course. Null when this runway does not have that end, or
    /// when it carries no geometry.
    /// </summary>
    public (LatLon Threshold, double LandingCourseDeg)? LandingThresholdForEnd(string designator)
    {
        if ((Coordinates.Count < 2) || !MatchesEnd(designator))
        {
            return null;
        }

        string end = RunwayIdentifier.NormalizeDesignator(designator);
        bool isEnd1 = string.Equals(end, Id.End1, StringComparison.OrdinalIgnoreCase);
        (double approachLat, double approachLon) = isEnd1 ? Coordinates[0] : Coordinates[^1];
        (double departureLat, double departureLon) = isEnd1 ? Coordinates[^1] : Coordinates[0];

        double landingCourse = GeoMath.BearingTo(approachLat, approachLon, departureLat, departureLon);
        double displacementNm = ThresholdDisplacementForEnd(end) / GeoMath.FeetPerNm;
        (double lat, double lon) = GeoMath.ProjectPointRaw(approachLat, approachLon, landingCourse, displacementNm);
        return (new LatLon(lat, lon), landingCourse);
    }
}

public sealed class AirportGroundLayout
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirportGroundLayout");

    /// <summary>
    /// The edges <see cref="FindNearestTaxiEdge"/> scans, in the order it scans them, built on its first call and dropped by
    /// <see cref="RebuildAdjacencyLists"/>, which is the only way <see cref="GroundNode.Edges"/> may change. A build that races
    /// another is harmless: each publishes its own complete list and no list is ever mutated afterwards.
    /// </summary>
    private List<GroundEdge>? _nearestTaxiEdgeCandidates;

    public required string AirportId { get; init; }

    public Dictionary<int, GroundNode> Nodes { get; init; } = [];
    public List<GroundEdge> Edges { get; init; } = [];
    public List<GroundArc> Arcs { get; init; } = [];
    public List<GroundRunway> Runways { get; init; } = [];

    /// <summary>True when the layout has a taxi graph; a runway-only layout carries runway records and no nodes.</summary>
    public bool HasTaxiGraph => Nodes.Count > 0;

    /// <summary>
    /// Find the runway whose two-end name (e.g. "10L - 28R") matches the given designator on either end.
    /// Returns null when no runway in the layout names this end.
    /// </summary>
    public GroundRunway? FindRunway(string designator) => Runways.FirstOrDefault(rwy => rwy.MatchesEnd(designator));

    /// <summary>All edges (straight and arc) for iteration.</summary>
    public IEnumerable<IGroundEdge> AllEdges => Edges.Cast<IGroundEdge>().Concat(Arcs);

    /// <summary>
    /// Returns true if the node with <paramref name="nodeId"/> has any edge
    /// whose taxiway matches <paramref name="taxiwayName"/> (case-insensitive,
    /// includes secondary names on junction arcs). Returns false when the node
    /// is not in this layout.
    /// </summary>
    public bool NodeHasEdgeTo(int nodeId, string taxiwayName)
    {
        if (!Nodes.TryGetValue(nodeId, out GroundNode? node))
        {
            return false;
        }

        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.MatchesTaxiway(taxiwayName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Rebuild <see cref="GroundNode.Edges"/> adjacency lists from the <see cref="Edges"/> collection, and clear what the
    /// rebuilt graph leaves stale: the exit search's memos (<see cref="SearchMemo"/>, <see cref="WalkStart"/>) and the
    /// nearest-taxi-edge candidate list.
    /// Call after constructing all edges (e.g., in tests or client-side layout reconstruction).
    /// </summary>
    public void RebuildAdjacencyLists()
    {
        foreach (GroundNode node in Nodes.Values)
        {
            node.Edges.Clear();
        }

        foreach (IGroundEdge edge in AllEdges)
        {
            if (Nodes.TryGetValue(edge.Nodes[0].Id, out GroundNode? nodeA))
            {
                nodeA.Edges.Add(edge);
            }

            if (Nodes.TryGetValue(edge.Nodes[1].Id, out GroundNode? nodeB))
            {
                nodeB.Edges.Add(edge);
            }
        }

        Volatile.Write(ref _nearestTaxiEdgeCandidates, null);

        // Build the taxiway-node index eagerly so concurrent readers don't race.
        var index = new Dictionary<string, List<GroundNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNode node in Nodes.Values)
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (!index.TryGetValue(edge.TaxiwayName, out List<GroundNode>? list))
                {
                    list = [];
                    index[edge.TaxiwayName] = list;
                }

                if (list.Count == 0 || list[^1].Id != node.Id)
                {
                    list.Add(node);
                }
            }
        }

        _nodesByTaxiway = index;
        Volatile.Write(ref _searchMemo, null);
        Volatile.Write(ref _lastWalkStart, null);
        Volatile.Write(ref _runwayCenterlines, null);
    }

    /// <summary>
    /// Returns all nodes that have at least one edge on the named taxiway.
    /// Index is built eagerly by <see cref="RebuildAdjacencyLists"/>.
    /// </summary>
    public List<GroundNode> GetNodesOnTaxiway(string taxiwayName) => _nodesByTaxiway?.GetValueOrDefault(taxiwayName) ?? [];

    private Dictionary<string, List<GroundNode>>? _nodesByTaxiway;

    /// <summary>True when some edge of this layout carries a taxiway named <paramref name="name"/> (case-insensitive).</summary>
    public bool HasTaxiwayName(string name) => _nodesByTaxiway?.ContainsKey(name) ?? false;

    /// <summary>Every taxiway / runway-centerline / RAMP name that at least one edge carries.</summary>
    public IEnumerable<string> AllTaxiwayNames => _nodesByTaxiway?.Keys ?? Enumerable.Empty<string>();

    /// <summary>
    /// True when the straight line from <paramref name="from"/> to <paramref name="to"/> crosses a runway
    /// centerline — the target sits on the far side of a runway, however close it is. Keeps gate-adjacent
    /// lookups from reaching across a runway hold line (OAK has gates within 400 ft of a holding-position bar).
    /// </summary>
    public bool RunwayCenterlineBetween(LatLon from, LatLon to)
    {
        foreach (GroundRunway runway in Runways)
        {
            for (int i = 1; i < runway.Coordinates.Count; i++)
            {
                var a = new LatLon(runway.Coordinates[i - 1].Lat, runway.Coordinates[i - 1].Lon);
                var b = new LatLon(runway.Coordinates[i].Lat, runway.Coordinates[i].Lon);
                if (GeoMath.SegmentsIntersect(from, to, a, b) is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves a runway designator (e.g. <c>"28R"</c>) to the canonical centerline edge name used as a
    /// taxiway-graph key (e.g. <c>"RWY28R/10L"</c>), so a runway can be routed as a named taxi segment.
    /// Uses the same zero-pad normalization as <see cref="IGroundEdge.MatchesRunway"/>. Returns false when
    /// no runway centerline edge carries the designator (i.e. the token is not a runway at this airport).
    /// </summary>
    public bool TryGetRunwayCenterlineName(string designator, [NotNullWhen(true)] out string? centerlineName)
    {
        if (_nodesByTaxiway is not null)
        {
            foreach (string key in _nodesByTaxiway.Keys)
            {
                if (
                    key.StartsWith("RWY", StringComparison.OrdinalIgnoreCase)
                    && !key.Contains(":link", StringComparison.OrdinalIgnoreCase)
                    && IGroundEdge.RunwayNameContainsDesignator(key, designator)
                )
                {
                    centerlineName = key;
                    return true;
                }
            }
        }

        centerlineName = null;
        return false;
    }

    public GroundNode? FindParkingByName(string name)
    {
        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type == GroundNodeType.Parking && string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }
        }

        return null;
    }

    public GroundNode? FindHelipadByName(string name)
    {
        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type == GroundNodeType.Helipad && string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>Whether the layout has a parking stand or a helipad named <paramref name="name"/> (case-insensitive).</summary>
    public bool HasStand(string name) => (FindHelipadByName(name) ?? FindParkingByName(name)) is not null;

    /// <summary>
    /// Find a named spot, searching helipads first, then parking, then spot nodes.
    /// Used by LAND command to resolve destination by name.
    /// </summary>
    public GroundNode? FindSpotByName(string name) => FindHelipadByName(name) ?? FindParkingByName(name) ?? FindSpotNodeByName(name);

    /// <summary>
    /// Find a named spot node (GroundNodeType.Spot only).
    /// Used by $ prefix commands to resolve spot-only destinations.
    /// </summary>
    public GroundNode? FindSpotNodeByName(string name)
    {
        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type == GroundNodeType.Spot && string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>
    /// Find the node where two named taxiways cross. Scans nodes on
    /// <paramref name="taxiA"/> and returns one whose adjacent edges include at least one
    /// matching <paramref name="taxiB"/>. When multiple candidates exist and
    /// <paramref name="near"/> is provided, returns the closest by great-circle distance;
    /// otherwise returns the lowest node id for determinism.
    /// </summary>
    public GroundNode? FindIntersectionNode(string taxiA, string taxiB, LatLon? near = null)
    {
        if (string.IsNullOrEmpty(taxiA) || string.IsNullOrEmpty(taxiB))
        {
            return null;
        }

        List<GroundNode> candidates = GetNodesOnTaxiway(taxiA);
        GroundNode? best = null;
        double bestMetric = double.MaxValue;

        foreach (GroundNode node in candidates)
        {
            bool matchesB = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(taxiB))
                {
                    matchesB = true;
                    break;
                }
            }
            if (!matchesB)
            {
                continue;
            }

            double metric = near is { } pos ? GeoMath.DistanceNm(pos, node.Position) : node.Id;
            if (metric < bestMetric)
            {
                bestMetric = metric;
                best = node;
            }
        }

        return best;
    }

    /// <summary>
    /// Every node where two named taxiways meet on straight edges: a node on <paramref name="taxiA"/> carrying a straight
    /// edge of each. Unlike <see cref="FindIntersectionNode"/>, a fillet arc's tangent node (an arc named for both) is not
    /// a meeting point, so the answer is the junction the fillet rounds. Ordered by node id; empty when they never meet.
    /// </summary>
    /// <param name="taxiA">The first taxiway.</param>
    /// <param name="taxiB">The second taxiway.</param>
    /// <returns>The junction nodes.</returns>
    public List<GroundNode> FindStraightIntersectionNodes(string taxiA, string taxiB) =>
        [
            .. GetNodesOnTaxiway(taxiA)
                .Where(n =>
                    n.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway(taxiA)) && n.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway(taxiB))
                )
                .OrderBy(n => n.Id),
        ];

    /// <summary>
    /// Nearest node within <paramref name="maxDistFt"/> that has at least one edge on
    /// <paramref name="taxiwayName"/>, or null when none is in range. Used to anchor a taxi
    /// command's start node to the first cleared taxiway when the heading-biased start-node
    /// heuristic lands on an adjacent parallel taxiway (post-pushback).
    /// </summary>
    public GroundNode? FindNearestNodeOnTaxiway(LatLon position, string taxiwayName, double maxDistFt)
    {
        double maxDistNm = maxDistFt / GeoMath.FeetPerNm;
        GroundNode? best = null;
        double bestDistNm = double.MaxValue;
        foreach (GroundNode node in GetNodesOnTaxiway(taxiwayName))
        {
            double dist = GeoMath.DistanceNm(position, node.Position);
            if (dist > maxDistNm || dist >= bestDistNm)
            {
                continue;
            }

            bestDistNm = dist;
            best = node;
        }

        return best;
    }

    /// <summary>
    /// The nearest node an aircraft can leave. A node with no edges (a GeoJSON spot marker joined to no taxiway,
    /// e.g. SFO spot "30") is skipped: starting a route there makes every taxi infeasible.
    /// </summary>
    /// <param name="lat">Query latitude.</param>
    /// <param name="lon">Query longitude.</param>
    /// <returns>The nearest connected node, or null for a layout with none.</returns>
    public GroundNode? FindNearestNode(double lat, double lon)
    {
        GroundNode? best = null;
        double bestDist = double.MaxValue;

        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Edges.Count == 0)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(new LatLon(lat, lon), node.Position);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = node;
            }
        }

        return best;
    }

    /// <summary>
    /// Result of a nearest-taxi-edge lookup.
    /// </summary>
    public readonly record struct NearestTaxiEdge
    {
        /// <summary>The straight <see cref="GroundEdge"/> nearest to the query point.</summary>
        public required GroundEdge Edge { get; init; }

        /// <summary>Perpendicular distance from the query point to the foot-of-perpendicular on the edge (clamped to endpoints).</summary>
        public required double DistNm { get; init; }

        /// <summary>Latitude of the foot-of-perpendicular.</summary>
        public required double FootLat { get; init; }

        /// <summary>Longitude of the foot-of-perpendicular.</summary>
        public required double FootLon { get; init; }

        /// <summary>Distance from <c>Edge.Nodes[0]</c> to the foot along the edge direction.</summary>
        public required double AlongNm { get; init; }

        /// <summary>True when the perpendicular foot fell outside the edge and was clamped to an end node.</summary>
        public required bool Clamped { get; init; }
    }

    /// <summary>
    /// Find the nearest straight taxi edge to a query point: straight edges only; arcs are
    /// <see cref="FindOccupiedFilletArc"/>'s. Filters out:
    /// <list type="bullet">
    /// <item><see cref="GroundArc"/> (fillet curves at junctions)</item>
    /// <item>runway-centerline edges (<see cref="IGroundEdge.IsRunwayCenterline"/>)</item>
    /// <item>ramp connector edges (<see cref="IGroundEdge.IsRamp"/>)</item>
    /// </list>
    /// Used by the ground-spawn snap to realign off-graph ground-coord aircraft
    /// onto a taxi surface before the first tick fires, and by <see cref="FindOccupiedTaxiEdge"/>.
    /// </summary>
    public NearestTaxiEdge? FindNearestTaxiEdge(double lat, double lon)
    {
        GroundEdge? bestEdge = null;
        double bestDistNm = double.MaxValue;
        double bestFootLat = 0;
        double bestFootLon = 0;
        double bestAlongNm = 0;
        bool bestClamped = false;

        List<GroundEdge> candidates = Volatile.Read(ref _nearestTaxiEdgeCandidates) ?? BuildNearestTaxiEdgeCandidates();
        foreach (GroundEdge straight in candidates)
        {
            (double footLat, double footLon, double alongNm, bool clamped) = GeoMath.FootOfPerpendicular(
                lat,
                lon,
                straight.Nodes[0].Position.Lat,
                straight.Nodes[0].Position.Lon,
                straight.Nodes[1].Position.Lat,
                straight.Nodes[1].Position.Lon
            );
            double distNm = GeoMath.DistanceNm(lat, lon, footLat, footLon);
            if (distNm < bestDistNm)
            {
                bestDistNm = distNm;
                bestEdge = straight;
                bestFootLat = footLat;
                bestFootLon = footLon;
                bestAlongNm = alongNm;
                bestClamped = clamped;
            }
        }

        return bestEdge is null
            ? null
            : new NearestTaxiEdge
            {
                Edge = bestEdge,
                DistNm = bestDistNm,
                FootLat = bestFootLat,
                FootLon = bestFootLon,
                AlongNm = bestAlongNm,
                Clamped = bestClamped,
            };
    }

    /// <summary>
    /// The straight non-runway-centerline non-ramp edges in first-seen node order, the order
    /// <see cref="FindNearestTaxiEdge"/> scans, so equal distances keep the same edge.
    /// </summary>
    private List<GroundEdge> BuildNearestTaxiEdgeCandidates()
    {
        var seen = new HashSet<IGroundEdge>();
        var candidates = new List<GroundEdge>();
        foreach (GroundNode node in Nodes.Values)
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (!seen.Add(edge))
                {
                    continue;
                }

                if (edge is not GroundEdge straight)
                {
                    continue;
                }

                if (edge.IsRunwayCenterline || edge.IsRamp)
                {
                    continue;
                }

                candidates.Add(straight);
            }
        }

        Volatile.Write(ref _nearestTaxiEdgeCandidates, candidates);
        return candidates;
    }

    /// <summary>
    /// The distance inside which an aircraft counts as standing AT a node: bearing-to-node is undefined this
    /// close, and an aircraft this near the node its route starts at has nothing left to taxi to.
    /// </summary>
    public const double AtNodeToleranceFt = 15.0;

    /// <summary>How far from the aircraft <see cref="FindTaxiStartNode"/> looks for a heading-aligned node, feet.</summary>
    private const double AlignedStartMaxDistFt = 100.0;

    /// <summary>
    /// How far from the aircraft <see cref="FindTaxiStartNode"/> looks for another start when the usual one is an occupied
    /// stand's parking node or its free-space leg passes a parked aircraft, feet: past the neighbouring stands' nodes and
    /// lead-ins either side of a narrow-body's stand.
    /// </summary>
    public const double OccupiedStandStartSearchFt = 300.0;

    /// <summary>
    /// On a taxiway's pavement, away from every node (within <paramref name="atNodeNm"/> of no taxi node): the end of the
    /// straight edge (<see cref="FindOccupiedTaxiEdge"/>) or fillet arc (<see cref="FindOccupiedFilletArc"/>) ahead, so the
    /// taxi starts on the taxiway the aircraft is on. The nearest node can sit on a parallel taxiway (issue #880: KOAK C/D,
    /// KSFO B/A) or behind the aircraft. Null off the pavement.
    /// </summary>
    private GroundNode? FindPavementStart(LatLon position, TrueHeading heading, double atNodeNm)
    {
        if (HasTaxiNodeWithin(position, atNodeNm))
        {
            return null;
        }

        if (FindOccupiedTaxiEdge(position) is { } occupied)
        {
            return TaxiEdgeEndpointAhead(position, heading, occupied);
        }

        return (FindOccupiedFilletArc(position) is { } arc) ? FilletArcEndAhead(position, heading, arc) : null;
    }

    /// <summary>
    /// The straight taxi edge an aircraft stands mid-way along when <see cref="FindTaxiStartNode"/> starts its taxi
    /// at that edge's endpoint ahead: at no parking node, within <see cref="AtNodeToleranceFt"/> of no taxi node, and on
    /// the edge (<see cref="FindOccupiedTaxiEdge"/>). Null otherwise.
    /// </summary>
    public GroundEdge? FindMidEdgeTaxiStart(LatLon position)
    {
        double atNodeNm = AtNodeToleranceFt / GeoMath.FeetPerNm;
        if ((FindAtParkingStart(position, atNodeNm) is not null) || HasTaxiNodeWithin(position, atNodeNm))
        {
            return null;
        }

        return FindOccupiedTaxiEdge(position);
    }

    /// <summary>
    /// The runway centreline edge an aircraft stands mid-way along: within <see cref="AtNodeToleranceFt"/> of no taxi node,
    /// and on the edge (<see cref="FindOccupiedRunwayCenterlineEdge"/>, <paramref name="preferredRunway"/>'s inside an
    /// intersection). Null otherwise.
    /// </summary>
    private GroundEdge? FindMidRunwayCenterlineStart(LatLon position, string? preferredRunway) =>
        HasTaxiNodeWithin(position, AtNodeToleranceFt / GeoMath.FeetPerNm) ? null : FindOccupiedRunwayCenterlineEdge(position, preferredRunway);

    /// <summary>
    /// The straight edge an aircraft stands mid-way along, the one judge of it for the server's taxi
    /// (<c>GroundCommandHandler.MidEdgeEndingAt</c>) and the client's turn-about drawing: the taxi edge
    /// (<see cref="FindMidEdgeTaxiStart"/>), else — unless <paramref name="runwayStart"/> keeps the rollout's start — the runway
    /// centreline edge (<see cref="FindMidRunwayCenterlineStart"/>). Null otherwise.
    /// </summary>
    public GroundEdge? FindMidEdgeStart(LatLon position, RunwayTaxiStart runwayStart) =>
        FindMidEdgeTaxiStart(position) ?? (runwayStart.FromCenterline ? FindMidRunwayCenterlineStart(position, runwayStart.AssignedRunway) : null);

    /// <summary>
    /// On a runway between two of its centreline nodes (<see cref="FindMidRunwayCenterlineStart"/>): the end of that
    /// centreline edge ahead (<see cref="TaxiEdgeEndpointAhead"/>), so the taxi starts on the runway the aircraft stands on
    /// rather than at the nearest node off it. Null off every runway centreline.
    /// </summary>
    private GroundNode? FindRunwayCenterlineStart(LatLon position, TrueHeading heading, string? preferredRunway) =>
        (FindMidRunwayCenterlineStart(position, preferredRunway) is { } edge) ? TaxiEdgeEndpointAhead(position, heading, edge) : null;

    /// <summary>
    /// Half the width (ft) of the runway whose centreline edge <paramref name="position"/> lies on
    /// (<see cref="FindOccupiedRunwayCenterlineEdge"/>), or null off every runway centreline and on a taxi edge's pavement
    /// (<see cref="FindOccupiedTaxiEdge"/>): a taxiway stub inside the runway's width is held to its own width.
    /// </summary>
    internal double? RunwayHalfWidthFtAt(LatLon position, string? preferredRunway) =>
        ((FindOccupiedTaxiEdge(position) is null) && (OccupiedRunwayCenterline(position, preferredRunway) is { } centreline))
            ? centreline.WidthFt / 2.0
            : null;

    /// <summary>Runway width (ft) used when the layout's runway record carries none.</summary>
    private const double DefaultRunwayWidthFt = 150.0;

    /// <summary>
    /// The straight runway centreline edge <paramref name="position"/> lies on: the perpendicular from the position falls
    /// strictly inside the edge, within half the runway's width (the layout's record for the runway, else
    /// <see cref="DefaultRunwayWidthFt"/>) of it. Where two runways' centrelines qualify (inside their intersection), one of
    /// <paramref name="preferredRunway"/> (the aircraft's assigned runway) wins; else the nearest. Null when there is none.
    /// </summary>
    public GroundEdge? FindOccupiedRunwayCenterlineEdge(LatLon position, string? preferredRunway) =>
        OccupiedRunwayCenterline(position, preferredRunway)?.Edge;

    /// <summary>
    /// The runway centreline edge <paramref name="position"/> lies on, with its runway's width
    /// (<see cref="FindOccupiedRunwayCenterlineEdge"/>). Null when there is none.
    /// </summary>
    private RunwayCenterline? OccupiedRunwayCenterline(LatLon position, string? preferredRunway) =>
        RunwayCenterlineEdgesAt(position)
            .OrderBy(c => ((preferredRunway is { Length: > 0 } preferred) && c.Centreline.Edge.MatchesRunway(preferred)) ? 0 : 1)
            .ThenBy(c => c.OffFt)
            .Select(c => c.Centreline)
            .FirstOrDefault();

    /// <summary>
    /// Every straight runway centreline edge <paramref name="position"/> lies on (<see cref="OnRunwayEdgeOffsetFt"/>), with its offset (ft).
    /// </summary>
    private IEnumerable<(RunwayCenterline Centreline, double OffFt)> RunwayCenterlineEdgesAt(LatLon position)
    {
        foreach (RunwayCenterline centreline in RunwayCenterlines())
        {
            if (OnRunwayEdgeOffsetFt(position, centreline) is { } offFt)
            {
                yield return (centreline, offFt);
            }
        }
    }

    /// <summary>A straight runway centreline edge and the width (ft) of its runway (<see cref="RunwayWidthFtOf"/>).</summary>
    private sealed record RunwayCenterline(GroundEdge Edge, double WidthFt);

    private RunwayCenterline[]? _runwayCenterlines;

    /// <summary>
    /// Every straight runway centreline edge of the node adjacency lists, once each, in their order, with its runway's width:
    /// built on first use and kept until <see cref="RebuildAdjacencyLists"/> rebuilds the lists. The layout has no
    /// build-complete point to fill it at, and only its builders and loaders change it, all before it is first queried.
    /// </summary>
    private RunwayCenterline[] RunwayCenterlines()
    {
        RunwayCenterline[]? cached = Volatile.Read(ref _runwayCenterlines);
        if (cached is not null)
        {
            return cached;
        }

        var seen = new HashSet<IGroundEdge>();
        var built = new List<RunwayCenterline>();
        foreach (IGroundEdge edge in Nodes.Values.SelectMany(n => n.Edges))
        {
            if (seen.Add(edge) && (edge is GroundEdge { IsRunwayCenterline: true } straight))
            {
                built.Add(new RunwayCenterline(straight, RunwayWidthFtOf(straight)));
            }
        }

        RunwayCenterline[] centrelines = [.. built];
        Volatile.Write(ref _runwayCenterlines, centrelines);
        return centrelines;
    }

    /// <summary>
    /// Distance (ft) from <paramref name="position"/> to <paramref name="centreline"/>'s edge when the perpendicular foot falls
    /// strictly inside the edge and within half the runway's width of it; else null.
    /// </summary>
    private static double? OnRunwayEdgeOffsetFt(LatLon position, RunwayCenterline centreline)
    {
        GroundEdge edge = centreline.Edge;
        (double footLat, double footLon, _, bool clamped) = GeoMath.FootOfPerpendicular(
            position.Lat,
            position.Lon,
            edge.Nodes[0].Position.Lat,
            edge.Nodes[0].Position.Lon,
            edge.Nodes[1].Position.Lat,
            edge.Nodes[1].Position.Lon
        );
        if (clamped)
        {
            return null;
        }

        double offFt = GeoMath.DistanceNm(position.Lat, position.Lon, footLat, footLon) * GeoMath.FeetPerNm;
        return (offFt <= (centreline.WidthFt / 2.0)) ? offFt : null;
    }

    /// <summary>The width (ft) of the runway <paramref name="edge"/> is a centreline of, else <see cref="DefaultRunwayWidthFt"/>.</summary>
    private double RunwayWidthFtOf(GroundEdge edge)
    {
        foreach (GroundRunway runway in Runways)
        {
            if ((runway.WidthFt > 0.0) && (edge.MatchesRunway(runway.Id.End1) || edge.MatchesRunway(runway.Id.End2)))
            {
                return runway.WidthFt;
            }
        }

        return DefaultRunwayWidthFt;
    }

    /// <summary>
    /// The start node for an aircraft essentially at a Parking/Helipad node (within <paramref name="atNodeNm"/>), or null
    /// when it is at none.
    /// <para>
    /// The parking node is the start UNLESS it has a co-located non-parking neighbor (a fillet phase-d-shorten endpoint at
    /// near-zero distance). The co-located neighbor is the natural exit point — using it lets the route skip the
    /// degenerate near-zero parking-exit edge while still keeping the route's first segment anchored at the aircraft's
    /// actual position. When no co-located neighbor exists (e.g. SFO 42-4 where the only edge from 1047 is a 42 ft RAMP
    /// to 2718), the parking node itself is the start so the route's first segment IS the parking-exit RAMP — otherwise
    /// the resolver picks a fillet vertex 90+ ft away, leaving the aircraft off-line from segment 0 and unable to
    /// converge under the short-route speed cap (slow-creep spin observed at SFO 42-4 → 10L).
    /// </para>
    /// </summary>
    private GroundNode? FindAtParkingStart(LatLon position, double atNodeNm)
    {
        foreach (GroundNode parkingNode in Nodes.Values)
        {
            if (parkingNode.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad))
            {
                continue;
            }
            if (GeoMath.DistanceNm(position, parkingNode.Position) > atNodeNm)
            {
                continue;
            }

            return FindColocatedNonParkingNeighbor(parkingNode, atNodeNm) ?? parkingNode;
        }

        return null;
    }

    /// <summary>The first non-parking neighbor of <paramref name="parkingNode"/> within <paramref name="atNodeNm"/> of it, or null.</summary>
    private static GroundNode? FindColocatedNonParkingNeighbor(GroundNode parkingNode, double atNodeNm)
    {
        foreach (IGroundEdge edge in parkingNode.Edges)
        {
            GroundNode other = edge.OtherNode(parkingNode);
            if (other.Type is GroundNodeType.Parking or GroundNodeType.Helipad)
            {
                continue;
            }
            if (GeoMath.DistanceNm(parkingNode.Position, other.Position) <= atNodeNm)
            {
                return other;
            }
        }

        return null;
    }

    /// <summary>
    /// The nearest non-parking node within <paramref name="maxDistNm"/> that is not behind the aircraft (unless within
    /// <paramref name="atNodeNm"/> of it) and has a taxi edge aligned with <paramref name="heading"/>
    /// (<see cref="HasHeadingAlignedTaxiEdge"/>), or null.
    /// </summary>
    private GroundNode? FindNearestAlignedNode(LatLon position, TrueHeading heading, double maxDistNm, double atNodeNm)
    {
        GroundNode? best = null;
        double bestDistNm = double.MaxValue;

        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type is GroundNodeType.Parking or GroundNodeType.Helipad)
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(position, node.Position);
            if (dist > maxDistNm || dist >= bestDistNm)
            {
                continue;
            }

            // Reject candidates behind the aircraft. Skipped when essentially
            // at the node so an aircraft parked on a hold-short still starts
            // there even though "bearing to self" is meaningless.
            if (dist > atNodeNm)
            {
                double bearingToNode = GeoMath.BearingTo(position, node.Position);
                if (GeoMath.AbsBearingDifference(bearingToNode, heading.Degrees) >= 90.0)
                {
                    continue;
                }
            }

            if (!HasHeadingAlignedTaxiEdge(node, heading))
            {
                continue;
            }

            bestDistNm = dist;
            best = node;
        }

        return best;
    }

    /// <summary>
    /// Lateral distance from a straight taxi edge's centreline within which an aircraft is on that taxiway (half a TDG 3/4
    /// taxiway's 50 ft width).
    /// </summary>
    public const double OnTaxiEdgeMaxOffsetFt = 25.0;

    /// <summary>
    /// True when a non-parking node an aircraft can leave lies within <paramref name="withinNm"/> of
    /// <paramref name="position"/>.
    /// </summary>
    private bool HasTaxiNodeWithin(LatLon position, double withinNm)
    {
        foreach (GroundNode node in Nodes.Values)
        {
            if ((node.Type is GroundNodeType.Parking or GroundNodeType.Helipad) || (node.Edges.Count == 0))
            {
                continue;
            }
            if (GeoMath.DistanceNm(position, node.Position) <= withinNm)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The endpoint of <paramref name="edge"/>, the straight taxi edge <paramref name="position"/> lies on, ahead of
    /// <paramref name="heading"/> (<see cref="IsNodeAhead"/>); when both or neither endpoint is ahead (a heading across the
    /// edge), the nearer one.
    /// </summary>
    private static GroundNode TaxiEdgeEndpointAhead(LatLon position, TrueHeading heading, GroundEdge edge)
    {
        GroundNode first = edge.Nodes[0];
        GroundNode second = edge.Nodes[1];
        bool firstAhead = IsNodeAhead(position, heading, first);
        bool secondAhead = IsNodeAhead(position, heading, second);
        GroundNode endpoint;
        if (firstAhead != secondAhead)
        {
            endpoint = firstAhead ? first : second;
        }
        else
        {
            endpoint = (GeoMath.DistanceNm(position, first.Position) <= GeoMath.DistanceNm(position, second.Position)) ? first : second;
        }

        Log.TaxiStartOnEdgeAwayFromEvery(edge.TaxiwayName, first.Id, second.Id, endpoint.Id);
        return endpoint;
    }

    /// <summary>
    /// The straight taxi edge an aircraft at <paramref name="position"/> is on: the nearest one
    /// (<see cref="FindNearestTaxiEdge(LatLon)"/>), when it lies within <see cref="OnTaxiEdgeMaxOffsetFt"/> of the position
    /// and the perpendicular from the position falls strictly inside it. Null otherwise: a position past an edge's end
    /// (into a fillet arc, or beside a runway junction) is not on that edge, however close its end node.
    /// </summary>
    public GroundEdge? FindOccupiedTaxiEdge(LatLon position)
    {
        if (FindNearestTaxiEdge(position) is not { } nearest)
        {
            return null;
        }

        bool onEdge = !nearest.Clamped && ((nearest.DistNm * GeoMath.FeetPerNm) <= OnTaxiEdgeMaxOffsetFt);
        return onEdge ? nearest.Edge : null;
    }

    /// <summary>Refinement passes <see cref="CubicBezier.ClosestT(LatLon, int)"/> runs for the on-fillet test.</summary>
    private const int FilletClosestIterations = 24;

    /// <summary>
    /// The fillet arc an aircraft at <paramref name="position"/> is on: the nearest taxi arc (no ramp connector, no runway
    /// centreline) whose curve passes within <see cref="OnTaxiEdgeMaxOffsetFt"/> of the position, the nearest point of the
    /// curve lying strictly between its end nodes. Null when there is none.
    /// </summary>
    public GroundArc? FindOccupiedFilletArc(LatLon position)
    {
        double maxOffsetNm = OnTaxiEdgeMaxOffsetFt / GeoMath.FeetPerNm;
        GroundArc? best = null;
        double bestDistNm = double.MaxValue;
        var seen = new HashSet<IGroundEdge>();
        foreach (GroundNode node in Nodes.Values)
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (
                    seen.Add(edge)
                    && (TryGetTaxiArc(edge) is { } arc)
                    && (OnArcDistanceNm(position, arc, maxOffsetNm) is { } distNm)
                    && (distNm < bestDistNm)
                )
                {
                    best = arc;
                    bestDistNm = distNm;
                }
            }
        }

        return best;
    }

    /// <summary><paramref name="edge"/> as a taxi fillet arc (no ramp connector, no runway centreline), or null.</summary>
    private static GroundArc? TryGetTaxiArc(IGroundEdge edge) => ((edge is GroundArc arc) && !arc.IsRamp && !arc.IsRunwayCenterline) ? arc : null;

    /// <summary>
    /// Distance from <paramref name="position"/> to <paramref name="arc"/>'s curve when it is within
    /// <paramref name="maxOffsetNm"/> and the nearest point lies strictly inside the arc (<see cref="DistanceInsideArcNm"/>),
    /// else null.
    /// </summary>
    private static double? OnArcDistanceNm(LatLon position, GroundArc arc, double maxOffsetNm)
    {
        // Every point of the curve lies within its own length of an end node.
        if (GeoMath.DistanceNm(position, arc.Nodes[0].Position) > (arc.DistanceNm + maxOffsetNm))
        {
            return null;
        }

        return (DistanceInsideArcNm(position, arc) is { } distNm) && (distNm <= maxOffsetNm) ? distNm : null;
    }

    /// <summary>
    /// Distance from <paramref name="position"/> to the nearest point of <paramref name="arc"/>'s curve, or null when that
    /// point is one of the curve's ends: the position lies past the arc, not beside it.
    /// </summary>
    private static double? DistanceInsideArcNm(LatLon position, GroundArc arc)
    {
        const double endTolerance = 1e-3;
        CubicBezier curve = arc.ToBezier();
        double t = curve.ClosestT(position, FilletClosestIterations);
        if ((t <= endTolerance) || (t >= (1.0 - endTolerance)))
        {
            return null;
        }

        (double lat, double lon) = curve.Evaluate(t);
        return GeoMath.DistanceNm(position, new LatLon(lat, lon));
    }

    /// <summary>
    /// The end node of <paramref name="arc"/>, the fillet <paramref name="position"/> lies on, whose bearing from the
    /// position is nearest <paramref name="heading"/>: the end the aircraft is driving toward, never the one it entered by.
    /// </summary>
    private static GroundNode FilletArcEndAhead(LatLon position, TrueHeading heading, GroundArc arc)
    {
        GroundNode first = arc.Nodes[0];
        GroundNode second = arc.Nodes[1];
        double firstOffDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, first.Position), heading.Degrees);
        double secondOffDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, second.Position), heading.Degrees);
        GroundNode endpoint = (firstOffDeg <= secondOffDeg) ? first : second;

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.TaxiStartOnFilletAwayFromEvery(arc.TaxiwayName, first.Id, second.Id, endpoint.Id);
        }
        return endpoint;
    }

    /// <summary>
    /// True when <paramref name="node"/> lies less than 90° off <paramref name="heading"/> as seen from
    /// <paramref name="position"/>.
    /// </summary>
    private static bool IsNodeAhead(LatLon position, TrueHeading heading, GroundNode node) =>
        GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, node.Position), heading.Degrees) < 90.0;

    /// <summary>
    /// Returns true when <paramref name="node"/> has at least one outbound
    /// taxi edge (not RAMP, not runway centerline) whose bearing from the
    /// node toward its neighbor is within 90° of <paramref name="heading"/>.
    /// Used by <see cref="FindTaxiStartNode"/> to reject candidate
    /// start nodes whose only taxi connections head away from the aircraft.
    /// </summary>
    private static bool HasHeadingAlignedTaxiEdge(GroundNode node, TrueHeading heading)
    {
        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.IsRunwayCenterline || edge.IsRamp)
            {
                continue;
            }

            GroundNode other = edge.OtherNode(node);
            double bearing = GeoMath.BearingTo(node.Position, other.Position);
            if (GeoMath.AbsBearingDifference(bearing, heading.Degrees) < 90.0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Find the nearest runway centerline node that is ahead of or abeam the
    /// aircraft along the given heading. When <paramref name="runwayDesignator"/>
    /// is provided, only considers nodes with RWY edges matching that runway.
    /// Falls back to the nearest matching centerline node if none is ahead.
    /// </summary>
    public GroundNode? FindNearestCenterlineNode(double lat, double lon, TrueHeading runwayHeading, string? runwayDesignator = null)
    {
        GroundNode? bestAhead = null;
        double bestAheadDist = double.MaxValue;
        GroundNode? bestAny = null;
        double bestAnyDist = double.MaxValue;

        foreach (GroundNode node in CenterlineNodes(runwayDesignator))
        {
            double dist = GeoMath.DistanceNm(new LatLon(lat, lon), node.Position);

            if (dist < bestAnyDist)
            {
                bestAnyDist = dist;
                bestAny = node;
            }

            double bearing = GeoMath.BearingTo(new LatLon(lat, lon), node.Position);
            double diff = runwayHeading.AbsAngleTo(new TrueHeading(bearing));
            if (diff <= 90 && dist < bestAheadDist)
            {
                bestAheadDist = dist;
                bestAhead = node;
            }
        }

        return bestAhead ?? bestAny;
    }

    /// <summary>
    /// The nodes with a runway centerline edge — of <paramref name="runwayDesignator"/> when given, of any runway when null — in
    /// <see cref="Nodes"/> order, memoized per designator (<see cref="SearchMemo"/>). Only null stands for any runway: every other
    /// designator, the empty one included, is matched as given (<see cref="HasRunwayEdgeForDesignator"/>).
    /// </summary>
    private GroundNode[] CenterlineNodes(string? runwayDesignator) =>
        CurrentSearchMemo()
            .CenterlineNodes.GetOrAdd(
                (AnyRunway: runwayDesignator is null, Designator: runwayDesignator ?? ""),
                static (key, layout) =>
                    [
                        .. layout.Nodes.Values.Where(node =>
                            HasRunwayCenterlineEdge(node) && (key.AnyRunway || HasRunwayEdgeForDesignator(node, key.Designator))
                        ),
                    ],
                this
            );

    /// <summary>
    /// Returns true if the node has a RWY edge whose name contains the given
    /// runway designator (e.g., "RWY10L/28R" contains "28R").
    /// </summary>
    private static bool HasRunwayEdgeForDesignator(GroundNode node, string designator)
    {
        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.MatchesRunway(designator))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// From a runway centerline node, find the next centerline node ahead along
    /// the given heading. Walks RWY-prefixed edges and picks the neighbor whose
    /// bearing is closest to the runway heading (within 90°).
    /// </summary>
    public static GroundNode? FindCenterlineNeighborAhead(GroundNode currentNode, TrueHeading runwayHeading, string? runwayDesignator = null)
    {
        GroundNode? best = null;
        double bestDiff = double.MaxValue;

        foreach (IGroundEdge edge in currentNode.Edges)
        {
            if (!edge.IsRunwayCenterline)
            {
                continue;
            }

            if (runwayDesignator is not null && !edge.MatchesRunway(runwayDesignator))
            {
                continue;
            }

            GroundNode neighbor = edge.OtherNode(currentNode);

            double bearing = GeoMath.BearingTo(currentNode.Position, neighbor.Position);
            double diff = runwayHeading.AbsAngleTo(new TrueHeading(bearing));
            if (diff < 90 && diff < bestDiff)
            {
                bestDiff = diff;
                best = neighbor;
            }
        }

        return best;
    }

    /// <summary>Result of <see cref="FindExitFromCenterline"/> — a single hold-short with metadata.</summary>
    public readonly record struct CenterlineExitResult(
        GroundNode HoldShort,
        string Taxiway,
        List<GroundNode> Path,
        double ExitAngle,
        ExitSide Side,
        GroundNode WalkCenterline
    )
    {
        /// <summary>
        /// The speed the aircraft turns off at onto this exit, the speed the reach judgement brakes to: by its angle
        /// (<see cref="CategoryPerformance.ExitTurnOffSpeed"/>), except that a turn onto another runway is flown at the standard
        /// exit speed whatever its angle, a runway-to-runway corner being no high-speed exit.
        /// </summary>
        public double TurnOffSpeed(AircraftCategory category) =>
            IsAlongRunwayCenterline(Path)
                ? CategoryPerformance.StandardExitSpeed(category)
                : CategoryPerformance.ExitTurnOffSpeed(category, ExitAngle);
    }

    /// <summary>
    /// Caller-supplied verdict on a candidate exit during
    /// <see cref="FindOnSidePreferredExit"/>. <c>Accept</c> commits, <c>Skip</c>
    /// excludes the entire taxiway and continues, <c>Defer</c> remembers it as
    /// an off-side fallback (used internally for the off-side rule and may be
    /// returned by callers that want the same fallback semantics for their own
    /// predicate).
    /// </summary>
    public enum CandidateVerdict
    {
        Accept,
        Skip,
        Defer,
    }

    /// <summary>The number of centerline candidates a lookahead walk visits before it commits to a deferred off-side exit.</summary>
    public const int DefaultMaxIterations = 30;

    /// <summary>
    /// Walk centerlines ahead of the aircraft and pick the next exit that
    /// satisfies the side preference. Off-side candidates (relative to
    /// <paramref name="sidePref"/>) are deferred — the search continues, and
    /// the deferred candidate is only committed if no on-side option is found.
    /// The caller-supplied <paramref name="filter"/> lets it veto candidates
    /// (e.g. comfort-braking checks); a returned <see cref="CandidateVerdict.Skip"/>
    /// excludes the candidate's taxiway from subsequent iterations in this call.
    /// Returns <see langword="null"/> when no exit (on-side or off-side fallback)
    /// is found.
    /// </summary>
    public CenterlineExitResult? FindOnSidePreferredExit(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        string runwayDesignator,
        ExitPreference? preference,
        ExitSide? sidePref,
        HashSet<int>? excludeBranchPoints,
        HashSet<int>? excludeHoldShortNodes,
        Func<CenterlineExitResult, CandidateVerdict>? filter,
        int maxIterations
    )
    {
        var localTaxiwayExclusion = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CenterlineExitResult? deferredOffSide = null;

        for (int i = 0; i < maxIterations; i++)
        {
            (GroundNode HoldShort, string Taxiway, List<GroundNode> Path, double ExitAngle, ExitSide Side, GroundNode WalkCenterline)? raw =
                FindExitFromCenterline(
                    lat,
                    lon,
                    runwayHeading,
                    runwayDesignator,
                    preference,
                    excludeBranchPoints,
                    excludeHoldShortNodes,
                    localTaxiwayExclusion.Count > 0 ? localTaxiwayExclusion : null
                );
            if (raw is null)
            {
                break;
            }

            var candidate = new CenterlineExitResult(
                raw.Value.HoldShort,
                raw.Value.Taxiway,
                raw.Value.Path,
                raw.Value.ExitAngle,
                raw.Value.Side,
                raw.Value.WalkCenterline
            );

            if (filter is not null)
            {
                CandidateVerdict verdict = filter(candidate);
                if (verdict == CandidateVerdict.Skip)
                {
                    localTaxiwayExclusion.Add(candidate.Taxiway);
                    continue;
                }
                if (verdict == CandidateVerdict.Defer)
                {
                    deferredOffSide ??= candidate;
                    localTaxiwayExclusion.Add(candidate.Taxiway);
                    continue;
                }
            }

            // Off-side relative to the side preference: defer and keep walking.
            // Excluding the entire taxiway from subsequent iterations is required
            // because BFS clusters runway centerlines that are tangent-link
            // neighbors — excluding only the walking centerline still re-finds
            // the same hold-short via the next centerline's cluster expansion.
            if ((sidePref is not null) && (candidate.Side != sidePref))
            {
                deferredOffSide ??= candidate;
                localTaxiwayExclusion.Add(candidate.Taxiway);
                continue;
            }

            return candidate;
        }

        return deferredOffSide;
    }

    /// <summary>
    /// Walk centerline nodes ahead of the aircraft and search outward at each one
    /// for an exit matching the preference. Returns the first match with its path
    /// (starting at the centerline branch point, ending at the hold-short).
    /// This is the correct search direction: runway → taxiway → hold-short.
    /// </summary>
    public (
        GroundNode HoldShort,
        string Taxiway,
        List<GroundNode> Path,
        double ExitAngle,
        ExitSide Side,
        GroundNode WalkCenterline
    )? FindExitFromCenterline(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        string runwayDesignator,
        ExitPreference? preference,
        HashSet<int>? excludeBranchPoints,
        HashSet<int>? excludeHoldShortNodes,
        HashSet<string>? excludeTaxiways
    )
    {
        // Authored noTurnoff: forbid named taxiways for this landing direction. Applied only
        // when the controller hasn't explicitly named a taxiway — explicit EXIT commands win.
        HashSet<string>? forbiddenTaxiways = null;
        if ((preference?.Taxiway is null) && (FindRunway(runwayDesignator) is { } authoredRwy))
        {
            IReadOnlyList<string> forbidden = authoredRwy.NoTurnoffForEnd(runwayDesignator);
            if (forbidden.Count > 0)
            {
                forbiddenTaxiways = new HashSet<string>(forbidden, StringComparer.OrdinalIgnoreCase);
            }
        }

        // Caller-supplied exclusion (e.g. LandingPhase deferring an entire taxiway
        // after seeing an off-side hold-short there) merges with the airport noTurnoff list.
        if (excludeTaxiways is { Count: > 0 })
        {
            forbiddenTaxiways = forbiddenTaxiways is null
                ? new HashSet<string>(excludeTaxiways, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(forbiddenTaxiways.Concat(excludeTaxiways), StringComparer.OrdinalIgnoreCase);
        }

        // Walk along-track: only consider centerline nodes ahead of the aircraft.
        // When no taxiway preference is set, defer any back-exit (>100°) and keep
        // walking — a real pilot wouldn't U-turn on the runway to reach E if G or
        // H is available further ahead. Commit to the deferred back-exit only if
        // nothing forward turns up.
        const double BackExitAngleThreshold = 100.0;
        (GroundNode Node, string Taxiway, List<GroundNode> Path, double ExitAngle, ExitSide Side, GroundNode WalkCenterline)? deferredBackExit = null;
        foreach (GroundNode current in CenterlineWalkAhead(lat, lon, runwayHeading, runwayDesignator, excludeBranchPoints))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitCLCheckingCenterlineNodeAtPref(
                    current.Id,
                    current.Position.Lat,
                    current.Position.Lon,
                    preference?.Taxiway ?? "any",
                    preference?.Side?.ToString() ?? "any"
                );
            }
            (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? result = FindAdjacentHoldShort(
                current,
                runwayDesignator,
                runwayHeading,
                preference,
                excludeHoldShortNodes,
                forbiddenTaxiways
            );
            if (result is not null)
            {
                double exitAngle = MeasureExitAngle(result.Value.Path, result.Value.Node, result.Value.Taxiway, runwayHeading);
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.ExitCLFoundExitTwyHSAngle(
                        result.Value.Taxiway,
                        result.Value.Node.Id,
                        exitAngle,
                        string.Join("→", result.Value.Path.Select(n => n.Id))
                    );
                }

                bool isBackExit = exitAngle > BackExitAngleThreshold;
                bool hasTaxiwayPreference = preference?.Taxiway is not null;
                if (isBackExit && !hasTaxiwayPreference)
                {
                    // Remember the nearest back-exit but keep walking for a forward one.
                    deferredBackExit ??= (result.Value.Node, result.Value.Taxiway, result.Value.Path, exitAngle, result.Value.Side, current);
                    continue;
                }

                return (result.Value.Node, result.Value.Taxiway, result.Value.Path, exitAngle, result.Value.Side, current);
            }
        }

        return deferredBackExit;
    }

    /// <summary>
    /// Most centerline nodes an exit can start at that an exit search's walk steps through (<see cref="CenterlineWalkAhead"/>),
    /// passed-over ones included; nodes on runway centrelines only are not counted (<see cref="BuildCenterlineChain"/>).
    /// </summary>
    private const int MaxCenterlineHops = 30;

    /// <summary>How far behind the search point a centerline node may lie and still be checked for an exit.</summary>
    private const double CenterlineBehindToleranceNm = 0.005;

    /// <summary>
    /// The centerline nodes of <paramref name="runwayDesignator"/> an exit search from (<paramref name="lat"/>, <paramref name="lon"/>)
    /// checks, in walk order: from the nearest centerline node (<see cref="FindNearestCenterlineNode(double, double, TrueHeading, string?)"/>)
    /// forward along <paramref name="runwayHeading"/> for at most <see cref="MaxCenterlineHops"/> nodes, passing over those more than
    /// <see cref="CenterlineBehindToleranceNm"/> behind the point and the branch points in <paramref name="excludeBranchPoints"/>
    /// (where the aircraft has said "unable").
    /// </summary>
    private IEnumerable<GroundNode> CenterlineWalkAhead(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        string runwayDesignator,
        HashSet<int>? excludeBranchPoints
    )
    {
        var from = new LatLon(lat, lon);
        foreach (GroundNode node in WalkFrom(lat, lon, runwayHeading, runwayDesignator).Chain)
        {
            bool behind = GeoMath.AlongTrackDistanceNm(node.Position, from, runwayHeading) < -CenterlineBehindToleranceNm;
            bool unable = (excludeBranchPoints is not null) && excludeBranchPoints.Contains(node.Id);
            if (!behind && !unable)
            {
                yield return node;
            }
        }
    }

    /// <summary>
    /// The last point an exit search walked from (<see cref="WalkFrom"/>), for the node count it was found at, and its walk: the
    /// centerline nodes it steps through (<see cref="BuildCenterlineChain"/>) from the nearest centerline node, empty with none.
    /// Every search of one exits-ahead list walks from the same point, so the one slot serves the whole list and holds one walk at
    /// most; <see cref="RebuildAdjacencyLists"/> clears it.
    /// </summary>
    private sealed record WalkStart(int NodeCount, double Lat, double Lon, double HeadingDeg, string Designator, GroundNode[] Chain)
    {
        public bool IsFor(int nodeCount, double lat, double lon, TrueHeading runwayHeading, string designator) =>
            (NodeCount == nodeCount)
            && (Lat == lat)
            && (Lon == lon)
            && (HeadingDeg == runwayHeading.Degrees)
            && string.Equals(Designator, designator, StringComparison.Ordinal);
    }

    private WalkStart? _lastWalkStart;

    /// <summary>
    /// The walk of an exit search from (<paramref name="lat"/>, <paramref name="lon"/>): the nearest centerline node
    /// (<see cref="FindNearestCenterlineNode(double, double, TrueHeading, string?)"/>) and the chain ahead of it, kept for the last point
    /// asked: a whole-runway scan and a graph walk that every search from one point would otherwise repeat.
    /// </summary>
    private WalkStart WalkFrom(double lat, double lon, TrueHeading runwayHeading, string runwayDesignator)
    {
        WalkStart? last = Volatile.Read(ref _lastWalkStart);
        if ((last is not null) && last.IsFor(Nodes.Count, lat, lon, runwayHeading, runwayDesignator))
        {
            return last;
        }

        GroundNode[] chain = FindNearestCenterlineNode(lat, lon, runwayHeading, runwayDesignator) is { } start
            ? BuildCenterlineChain(start, runwayHeading, runwayDesignator)
            : [];
        var walk = new WalkStart(Nodes.Count, lat, lon, runwayHeading.Degrees, runwayDesignator, chain);
        Volatile.Write(ref _lastWalkStart, walk);
        return walk;
    }

    /// <summary>
    /// The centerline nodes an exit search's walk steps through from <paramref name="start"/>: it and each next node ahead
    /// (<see cref="FindCenterlineNeighborAhead"/>), at most <see cref="MaxCenterlineHops"/> of them an exit can start at: a node on
    /// runway centrelines only (<see cref="IsRunwayCenterlineOnly"/>: a runway-edge bar, a runway x runway crossing node) is walked
    /// through and not counted.
    /// </summary>
    private static GroundNode[] BuildCenterlineChain(GroundNode start, TrueHeading runwayHeading, string runwayDesignator)
    {
        List<GroundNode> chain = [];
        int counted = 0;
        for (GroundNode? current = start; (current is not null) && (counted < MaxCenterlineHops); )
        {
            chain.Add(current);
            counted += IsRunwayCenterlineOnly(current) ? 0 : 1;
            current = FindCenterlineNeighborAhead(current, runwayHeading, runwayDesignator);
        }

        return [.. chain];
    }

    /// <summary>
    /// The taxiways a named exit search from (<paramref name="lat"/>, <paramref name="lon"/>) can start down: every taxiway name on
    /// an edge at the tangent cluster (<see cref="ClusterSeedTaxiways"/>) of a centerline node its walk checks
    /// (<see cref="CenterlineWalkAhead"/>). A search naming any other taxiway finds nothing, so a caller judging many taxiways from
    /// one point passes over the rest without searching. Case-insensitive, as <see cref="IGroundEdge.MatchesTaxiway"/> is.
    /// </summary>
    public HashSet<string> TaxiwaysSeededAhead(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        string runwayDesignator,
        HashSet<int>? excludeBranchPoints
    )
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNode node in CenterlineWalkAhead(lat, lon, runwayHeading, runwayDesignator, excludeBranchPoints))
        {
            names.UnionWith(ClusterSeedTaxiways(node));
        }

        return names;
    }

    /// <summary>
    /// The taxiways an exits-ahead list judges on <paramref name="runwayDesignator"/>: every taxiway name on an edge at one of the
    /// runway's centerline nodes — straight branches and junction arcs alike, so a branch that ends without a bar of its own and hops
    /// to the joining taxiway's is judged too — less the end's authored no-turnoff taxiways, which an exit is never offered onto.
    /// Sorted and de-duplicated case-insensitively (<c>OrdinalIgnoreCase</c>), memoized per runway end (<see cref="SearchMemo"/>).
    /// </summary>
    public IReadOnlyList<string> ExitListTaxiways(string runwayDesignator) =>
        CurrentSearchMemo()
            .ExitListTaxiways.GetOrAdd(runwayDesignator, static (designator, layout) => layout.CollectExitListTaxiways(designator), this);

    private IReadOnlyList<string> CollectExitListTaxiways(string runwayDesignator)
    {
        HashSet<string> noTurnoff = new(FindRunway(runwayDesignator)?.NoTurnoffForEnd(runwayDesignator) ?? [], StringComparer.OrdinalIgnoreCase);
        SortedSet<string> taxiways = new(StringComparer.OrdinalIgnoreCase);
        foreach (GroundNode node in Nodes.Values)
        {
            if (!node.Edges.Any(edge => edge.IsRunwayCenterline && edge.MatchesRunway(runwayDesignator)))
            {
                continue;
            }

            foreach (IGroundEdge edge in node.Edges)
            {
                IEnumerable<string> names = edge is GroundArc arc ? arc.TaxiwayNames : [edge.TaxiwayName];
                taxiways.UnionWith(names.Where(name => !name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase) && !noTurnoff.Contains(name)));
            }
        }

        return [.. taxiways];
    }

    /// <summary>
    /// Every taxiway name on a non-centerline edge at <paramref name="centerlineNode"/>'s tangent cluster
    /// (<see cref="ExpandCenterlineCluster"/>): the edges an exit search from the node seeds, so a search naming a taxiway outside
    /// the set has no edge to start down. Case-insensitive, memoized per node instance (<see cref="SearchMemo"/>).
    /// </summary>
    private IReadOnlySet<string> ClusterSeedTaxiways(GroundNode centerlineNode) =>
        CurrentSearchMemo()
            .ClusterSeedTaxiways.GetOrAdd(
                centerlineNode,
                static node =>
                {
                    HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
                    foreach (GroundNode clusterNode in ExpandCenterlineCluster(node, [node.Id]))
                    {
                        foreach (IGroundEdge edge in clusterNode.Edges.Where(edge => !edge.IsRunwayCenterline))
                        {
                            names.UnionWith(edge is GroundArc arc ? arc.TaxiwayNames : [edge.TaxiwayName]);
                        }
                    }

                    return names;
                }
            );

    /// <summary>
    /// From a runway centerline node, find a hold-short node reachable via
    /// non-RWY edges using BFS (max 12 hops). Each branch is constrained by
    /// the taxiway name of its first non-RWY edge. Optionally filters by
    /// runway designator, exit side, or taxiway name preference.
    /// Returns the hold-short node, taxiway name, and path from centerline.
    /// A preference naming a taxiway is the controller's instruction: a bar short of the holding distance with nothing
    /// beyond it is an exit only then.
    /// </summary>
    public (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? FindAdjacentHoldShort(
        GroundNode centerlineNode,
        string? runwayDesignator,
        TrueHeading runwayHeading,
        ExitPreference? preference,
        HashSet<int>? excludeHoldShortNodes = null,
        HashSet<string>? forbiddenTaxiways = null
    )
    {
        var search = new ExitSearch
        {
            Centerline = centerlineNode,
            RunwayDesignator = runwayDesignator,
            RunwayHeading = runwayHeading,
            Preference = preference,
            ExcludeHoldShortNodes = excludeHoldShortNodes,
            ForbiddenTaxiways = forbiddenTaxiways,
            Instructed = preference?.Taxiway is not null,
        };
        return (preference?.Taxiway is { } label) && TryGetExitRunwayCenterline(label, runwayDesignator, out string? centerlineName)
            ? FindRunwayExit(search, centerlineName, label)
            : FindAdjacentHoldShort(search);
    }

    /// <summary>
    /// Whether an exit instruction's <paramref name="token"/> (<c>EXIT 1L</c>) names a runway of this airport other than the landing
    /// runway <paramref name="landingRunway"/>, rather than a taxiway: a runway designator (<see cref="Commands.CommandParser.IsRunwayDesignator"/>,
    /// starting with a digit) that some runway centreline carries (<see cref="TryGetRunwayCenterlineName"/>), or a bare number
    /// naming a runway that crosses the landing runway when no taxiway of that name exists (<see cref="ResolveBareExitRunwayDesignators"/>).
    /// The exit then turns off onto that runway's centreline (<see cref="FindRunwayExit"/>). A token naming no runway here stays a taxiway.
    /// </summary>
    /// <param name="token">The exit instruction's taxiway argument, as given.</param>
    /// <param name="landingRunway">The runway being vacated, when known.</param>
    /// <param name="centerlineName">The crossing runway's centreline name (<c>RWY01L/19R</c>).</param>
    /// <returns>True when the token names another runway.</returns>
    public bool TryGetExitRunwayCenterline(string? token, string? landingRunway, [NotNullWhen(true)] out string? centerlineName)
    {
        centerlineName = null;
        if (string.IsNullOrEmpty(token) || !char.IsAsciiDigit(token[0]) || !IsExitRunwayForm(token, landingRunway))
        {
            return false;
        }

        // The landing runway by either of its ends (10L is 28R's other end) is the runway being vacated, not a target.
        return TryGetRunwayCenterlineName(token, out centerlineName)
            && !((landingRunway is not null) && IGroundEdge.RunwayNameContainsDesignator(centerlineName, landingRunway));
    }

    /// <summary>
    /// Whether <paramref name="token"/> is written as a runway designator, or as a bare number naming a runway that crosses the
    /// landing runway while no taxiway of that name exists at this airport.
    /// </summary>
    private bool IsExitRunwayForm(string token, string? landingRunway) =>
        Commands.CommandParser.IsRunwayDesignator(token)
        || (IsBareNumber(token) && !HasTaxiwayName(token) && (landingRunway is not null) && CenterlinesCross(token, landingRunway));

    /// <summary>
    /// The runway designators a bare-number exit token (<c>4</c>, <c>10</c>) names on this airport: no taxiway of that name
    /// exists, and each designator names a runway crossing <paramref name="landingRunway"/> with an exit ahead of
    /// <paramref name="from"/>. An unsuffixed designator (<c>04</c>, <c>30</c>) wins over suffixed ones of the same number;
    /// sorted ordinal.
    /// </summary>
    /// <param name="token">The exit instruction's token.</param>
    /// <param name="from">Where the exit search starts: the aircraft on the rollout, the forecast touchdown while airborne.</param>
    /// <param name="landingHeading">The landing runway's true heading.</param>
    /// <param name="landingRunway">The runway being vacated.</param>
    /// <returns>The matching runway designators, empty when the token is not a bare number or names none.</returns>
    public IReadOnlyList<string> ResolveBareExitRunwayDesignators(string? token, LatLon from, TrueHeading landingHeading, string landingRunway)
    {
        if (!TryParseBareRunwayNumber(token, out int number))
        {
            return [];
        }

        var candidates = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string end in RunwayEndDesignators())
        {
            if ((RunwayEndNumber(end) == number) && IsCrossingExitAhead(end, from, landingHeading, landingRunway))
            {
                candidates.Add(end);
            }
        }

        bool unsuffixed = candidates.Any(static end => end.All(char.IsAsciiDigit));
        return unsuffixed ? [.. candidates.Where(static end => end.All(char.IsAsciiDigit))] : [.. candidates];
    }

    private static bool IsBareNumber(string token) => (token.Length > 0) && token.All(char.IsAsciiDigit);

    /// <summary>
    /// The runway number a bare-number exit token (<c>4</c>, <c>10</c>) names: false for a token that is no bare number, is written
    /// as a runway designator, names a taxiway of this airport, or lies outside 1-36.
    /// </summary>
    private bool TryParseBareRunwayNumber([NotNullWhen(true)] string? token, out int number)
    {
        number = 0;
        return (token is not null)
            && IsBareNumber(token)
            && !Commands.CommandParser.IsRunwayDesignator(token)
            && !HasTaxiwayName(token)
            && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && (number is >= 1 and <= 36);
    }

    /// <summary>Every runway end designator some runway centreline carries, normalized (<c>01L</c>, <c>28R</c>).</summary>
    private HashSet<string> RunwayEndDesignators()
    {
        var ends = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_nodesByTaxiway is null)
        {
            return ends;
        }

        foreach (string key in _nodesByTaxiway.Keys)
        {
            if (!GroundEdge.IsRunwayCenterlineName(key))
            {
                continue;
            }

            foreach (string end in key[3..].Split('/'))
            {
                ends.Add(RunwayIdentifier.NormalizeDesignator(end.Trim()));
            }
        }

        return ends;
    }

    /// <summary>The magnetic runway number of an end designator's leading digits, or -1 when it has none.</summary>
    private static int RunwayEndNumber(string end) =>
        int.TryParse([.. end.TakeWhile(char.IsAsciiDigit)], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : -1;

    /// <summary>Whether <paramref name="end"/> names another runway with an exit found from <paramref name="from"/>.</summary>
    private bool IsCrossingExitAhead(string end, LatLon from, TrueHeading landingHeading, string landingRunway) =>
        TryGetExitRunwayCenterline(end, landingRunway, out _)
        && (FindRunwayExitFrom(from, landingHeading, landingRunway, end, side: null) is not null);

    /// <summary>True when the two runway centrelines share a node — where one crosses the other on this layout.</summary>
    private bool CenterlinesCross(string runwayDesignator, string otherRunwayDesignator)
    {
        if (
            !TryGetRunwayCenterlineName(runwayDesignator, out string? runway) || !TryGetRunwayCenterlineName(otherRunwayDesignator, out string? other)
        )
        {
            return false;
        }

        foreach (GroundNode node in Nodes.Values)
        {
            bool onRunway = node.Edges.Any(edge => edge.IsRunwayCenterline && edge.MatchesTaxiway(runway));
            bool onOther = node.Edges.Any(edge => edge.IsRunwayCenterline && edge.MatchesTaxiway(other));
            if (onRunway && onOther)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The exit onto another runway (<c>EXIT 1L</c>): from <see cref="ExitSearch.Centerline"/>, the node where that runway's
    /// centreline crosses the landing runway's, along its centreline edges only, either way, to the landing runway's
    /// runway-edge bar on it (<see cref="GroundNode.EdgeOfRunway"/>). A preference giving a side takes the bar on that side only, never
    /// the other one: a side the runway does not go from the landing runway is no exit. The exit carries the instruction's name (<c>1L</c>); the
    /// route along the centreline reads as that runway. Null at a node the runway does not cross, and when the exit's name
    /// <paramref name="label"/> is one the search forbids (<see cref="ExitSearch.ForbiddenTaxiways"/>).
    /// </summary>
    private static (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? FindRunwayExit(
        ExitSearch search,
        string centerlineName,
        string label
    )
    {
        if (search.ForbiddenTaxiways?.Contains(label) is true)
        {
            return null;
        }

        foreach (IGroundEdge edge in search.Centerline.Edges.Where(e => e.IsRunwayCenterline && e.MatchesTaxiway(centerlineName)))
        {
            if (WalkRunwayToLandingBar(search, edge, centerlineName) is not { } path)
            {
                continue;
            }

            ExitSide side = SideOfBar(search, path[^1]);
            if ((search.Preference?.Side is not { } wanted) || (side == wanted))
            {
                return (path[^1], label, path, side);
            }
        }

        return null;
    }

    /// <summary>
    /// The exit onto <paramref name="runwayToken"/>, another runway of this airport, that the exit search finds walking
    /// <paramref name="landingRunway"/> from <paramref name="from"/> along <paramref name="heading"/>: on <paramref name="side"/>
    /// only when one is given (<see cref="FindRunwayExit"/>), else on whichever side it meets the landing runway. Null when the
    /// runway does not meet the landing runway ahead of <paramref name="from"/> (on that side), or the token names no runway.
    /// </summary>
    /// <param name="from">Where the walk starts: the landing threshold, the forecast touchdown or the aircraft.</param>
    /// <param name="heading">The landing runway's true heading.</param>
    /// <param name="landingRunway">The landing runway's designator.</param>
    /// <param name="runwayToken">The exit instruction's argument (<c>1L</c>).</param>
    /// <param name="side">The side the controller gave, or null.</param>
    /// <returns>The exit, or null.</returns>
    public CenterlineExitResult? FindRunwayExitFrom(LatLon from, TrueHeading heading, string landingRunway, string runwayToken, ExitSide? side)
    {
        if (!TryGetExitRunwayCenterline(runwayToken, landingRunway, out _))
        {
            return null;
        }

        return FindOnSidePreferredExit(
            from.Lat,
            from.Lon,
            heading,
            landingRunway,
            new ExitPreference { Taxiway = runwayToken, Side = side },
            side,
            excludeBranchPoints: null,
            excludeHoldShortNodes: null,
            filter: null,
            maxIterations: DefaultMaxIterations
        );
    }

    /// <summary>Most centreline steps an exit onto another runway walks from the crossing node to the landing runway's bar.</summary>
    private const int MaxRunwayExitSteps = 20;

    /// <summary>
    /// The path from the crossing node down <paramref name="first"/> and on along <paramref name="centerlineName"/>'s centreline
    /// to the first bar of the landing runway, the bar last; null when the centreline ends or turns first, or the bar is
    /// occupied (<see cref="ExitSearch.ExcludeHoldShortNodes"/>).
    /// </summary>
    private static List<GroundNode>? WalkRunwayToLandingBar(ExitSearch search, IGroundEdge first, string centerlineName)
    {
        GroundNode previous = search.Centerline;
        GroundNode current = first.OtherNode(previous);
        List<GroundNode> path = [previous, current];
        for (int step = 0; step < MaxRunwayExitSteps; step++)
        {
            if (IsLandingRunwayBar(current, search.RunwayDesignator))
            {
                return (search.ExcludeHoldShortNodes?.Contains(current.Id) is true) ? null : path;
            }

            GroundNode from = previous;
            IGroundEdge? next = current.Edges.FirstOrDefault(e =>
                e.IsRunwayCenterline && e.MatchesTaxiway(centerlineName) && (e.OtherNode(current).Id != from.Id)
            );
            if (next is null)
            {
                return null;
            }

            previous = current;
            current = next.OtherNode(current);
            path.Add(current);
        }

        return null;
    }

    /// <summary>A hold-short bar protecting the runway the search vacates (any runway, when the search names none).</summary>
    internal static bool IsLandingRunwayBar(GroundNode node, string? runwayDesignator) =>
        (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.RunwayId is { } protects)
        && ((runwayDesignator is null) || IGroundEdge.RunwayNameContainsDesignator(protects.ToString(), runwayDesignator));

    /// <summary>The side of the runway heading <paramref name="bar"/> lies on, seen from the search's centreline node.</summary>
    private static ExitSide SideOfBar(ExitSearch search, GroundNode bar)
    {
        double bearing = GeoMath.BearingTo(search.Centerline.Position, bar.Position);
        return (search.RunwayHeading.SignedAngleTo(new TrueHeading(bearing)) < 0) ? ExitSide.Left : ExitSide.Right;
    }

    /// <summary>
    /// <see cref="FindAdjacentHoldShort(GroundNode, string?, TrueHeading, ExitPreference?, HashSet{int}?, HashSet{string}?)"/>
    /// for listing a runway's exits taxiway by taxiway: the preference narrows the search but is nobody's instruction, so
    /// a bar short of the holding distance with nothing beyond it is not listed.
    /// </summary>
    public (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? FindAdjacentHoldShortForListing(
        GroundNode centerlineNode,
        string runwayDesignator,
        TrueHeading runwayHeading,
        ExitPreference preference
    ) =>
        FindAdjacentHoldShort(
            new ExitSearch
            {
                Centerline = centerlineNode,
                RunwayDesignator = runwayDesignator,
                RunwayHeading = runwayHeading,
                Preference = preference,
                ExcludeHoldShortNodes = null,
                ForbiddenTaxiways = null,
                Instructed = false,
            }
        );

    private (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? FindAdjacentHoldShort(ExitSearch search)
    {
        const int maxDepth = 20;
        GroundNode centerlineNode = search.Centerline;
        ExitPreference? preference = search.Preference;

        // A named search seeds only its own taxiway's edges (SeedEdgesFromCluster): with none at the cluster there is nothing to search.
        if ((preference?.Taxiway is { } named) && !ClusterSeedTaxiways(centerlineNode).Contains(named))
        {
            Log.ExitBFSRESULTNoEdgeAtCenterline(named, centerlineNode.Id);

            return null;
        }

        var visited = new HashSet<int> { centerlineNode.Id };
        List<GroundNode> clusterNodes = ExpandCenterlineCluster(centerlineNode, visited);

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSClusterFromPrefInstructed(
                centerlineNode.Id,
                string.Join(",", clusterNodes.Select(n => n.Id)),
                preference?.Taxiway ?? "any",
                preference?.Side?.ToString() ?? "any",
                search.Instructed
            );
        }

        var queue = new Queue<(GroundNode Node, string Taxiway, List<GroundNode> Path, double TotalDist, int Depth)>();

        // Seed in two passes: arcs first, then straight edges. Fillet arcs are the
        // geometrically correct path through intersections — the straight edges
        // preserved by the fillet generator are shortcuts that skip the curve.
        // By seeding arcs first, they claim the visited set and straights to the
        // same node are skipped.
        SeedEdgesFromCluster(clusterNodes, visited, queue, search.RunwayHeading, preference, arcsOnly: true);
        SeedEdgesFromCluster(clusterNodes, visited, queue, search.RunwayHeading, preference, arcsOnly: false);

        var best = new ExitBfsBest();
        while (queue.Count > 0)
        {
            (GroundNode? current, string? branchTwy, List<GroundNode>? path, double totalDist, int depth) = queue.Dequeue();
            Log.ExitBFSDequeueTwyDepthDistType(current.Id, branchTwy, depth, totalDist, current.Type);

            if ((current.Type == GroundNodeType.RunwayHoldShort) && !IsOtherRunwayBarLeftBehind(search, current, path))
            {
                if (ResolveBarCandidate(search, new ExitCandidate(current, branchTwy, path, totalDist)) is { } barCandidate)
                {
                    OfferExitCandidate(search, best, barCandidate);
                }

                continue;
            }

            if (IsBranchDeadEnd(current, branchTwy, path))
            {
                if (HopToJoiningBar(search, new ExitCandidate(current, branchTwy, path, totalDist)) is { } hop)
                {
                    OfferExitCandidate(search, best, hop);
                }

                continue;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            EnqueueBranchSteps(queue, visited, (current, branchTwy, path, totalDist, depth));
        }

        if (best.Chosen is not { } exit)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitBFSRESULTNoExitForCenterline(centerlineNode.Id, preference?.Taxiway ?? "any");
            }
            return null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSRESULTCenterlineHSViaOnSide(
                centerlineNode.Id,
                exit.Bar.Id,
                exit.Taxiway,
                best.OnSide is not null,
                best.ChosenSide,
                string.Join("→", exit.Path.Select(n => n.Id))
            );
        }
        return (exit.Bar, exit.Taxiway, exit.Path, best.ChosenSide);
    }

    /// <summary>
    /// The starting node plus every node reachable from it over short runway tangent-link edges, each added to
    /// <paramref name="visited"/>. Fillets create separate tangent nodes for each arc pair at the same intersection —
    /// e.g., #1293 connects to the south arc while #1289 connects to the north arc. Both are part of the same crossing and
    /// the BFS must see arcs from all of them.
    /// </summary>
    private static List<GroundNode> ExpandCenterlineCluster(GroundNode centerlineNode, HashSet<int> visited)
    {
        const double tangentLinkThresholdNm = 0.03;
        var clusterNodes = new List<GroundNode> { centerlineNode };
        for (int ci = 0; ci < clusterNodes.Count; ci++)
        {
            foreach (IGroundEdge edge in clusterNodes[ci].Edges)
            {
                if (!edge.IsRunwayCenterline)
                {
                    continue;
                }

                GroundNode neighbor = edge.OtherNode(clusterNodes[ci]);
                if ((edge.DistanceNm <= tangentLinkThresholdNm) && visited.Add(neighbor.Id))
                {
                    clusterNodes.Add(neighbor);
                }
            }
        }

        return clusterNodes;
    }

    /// <summary>The fixed inputs of one <see cref="FindAdjacentHoldShort"/> search.</summary>
    private sealed record ExitSearch
    {
        public required GroundNode Centerline { get; init; }
        public required string? RunwayDesignator { get; init; }
        public required TrueHeading RunwayHeading { get; init; }
        public required ExitPreference? Preference { get; init; }
        public required HashSet<int>? ExcludeHoldShortNodes { get; init; }
        public required HashSet<string>? ForbiddenTaxiways { get; init; }

        /// <summary>
        /// The controller named this exit. Set by the public entry points; a search listing a runway's exits is never
        /// instructed, whatever taxiway its preference names.
        /// </summary>
        public required bool Instructed { get; init; }
    }

    /// <summary>A bar the exit search can end at, with the branch taxiway that names the exit and the path to the bar.</summary>
    private readonly record struct ExitCandidate(GroundNode Bar, string Taxiway, List<GroundNode> Path, double TotalDistNm);

    /// <summary>
    /// The two best candidates of an exit search: on the requested side and off it. The on-side one wins; the off-side one
    /// is the fallback when no on-side exit exists (e.g., C3 at SFO).
    /// </summary>
    private sealed class ExitBfsBest
    {
        public ExitCandidate? OnSide { get; private set; }
        public ExitSide OnSideSide { get; private set; } = ExitSide.Right;
        public ExitCandidate? OffSide { get; private set; }
        public ExitSide OffSideSide { get; private set; } = ExitSide.Right;
        private double _onSideScore = double.MaxValue;
        private double _offSideScore = double.MaxValue;

        /// <summary>The on-side candidate, else the off-side fallback (for single-sided taxiways like C3).</summary>
        public ExitCandidate? Chosen => OnSide ?? OffSide;

        /// <summary>The side <see cref="Chosen"/> lies on.</summary>
        public ExitSide ChosenSide => (OnSide is not null) ? OnSideSide : OffSideSide;

        public bool IsNewBest(bool onRequestedSide, double score) => onRequestedSide ? (score < _onSideScore) : (score < _offSideScore);

        public void Take(ExitCandidate candidate, ExitSide side, bool onRequestedSide, double score)
        {
            if (onRequestedSide)
            {
                OnSide = candidate;
                OnSideSide = side;
                _onSideScore = score;
            }
            else
            {
                OffSide = candidate;
                OffSideSide = side;
                _offSideScore = score;
            }
        }
    }

    /// <summary>Queues the unvisited next steps along the branch taxiway from a BFS node.</summary>
    private static void EnqueueBranchSteps(
        Queue<(GroundNode Node, string Taxiway, List<GroundNode> Path, double TotalDist, int Depth)> queue,
        HashSet<int> visited,
        (GroundNode Node, string Taxiway, List<GroundNode> Path, double TotalDist, int Depth) at
    )
    {
        foreach (IGroundEdge edge in at.Node.Edges)
        {
            if (edge.IsRunwayCenterline)
            {
                continue;
            }

            if (!edge.MatchesTaxiway(at.Taxiway))
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.ExitBFSSkipWalkTwy(at.Node.Id, edge.OtherNode(at.Node).Id, edge.TaxiwayName, at.Taxiway);
                }
                continue;
            }

            GroundNode next = edge.OtherNode(at.Node);
            if (!visited.Add(next.Id))
            {
                Log.ExitBFSSkipWalkAlreadyVisited(at.Node.Id, next.Id);
                continue;
            }

            var nextPath = new List<GroundNode>(at.Path) { next };
            queue.Enqueue((next, at.Taxiway, nextPath, at.TotalDist + edge.DistanceNm, at.Depth + 1));
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitBFSWalkViaDepthType(at.Node.Id, next.Id, at.Taxiway, at.Depth + 1, next.Type);
            }
        }
    }

    /// <summary>
    /// Scores a candidate and keeps it when it beats the best one on its side. The score is the path length plus a
    /// parking-proximity bias, a penalty for exits that go backward (more than 100° from the runway heading) and a bonus
    /// for high-speed exits (45° or less).
    /// </summary>
    private void OfferExitCandidate(ExitSearch search, ExitBfsBest best, ExitCandidate candidate)
    {
        if (IsOnAnotherRunway(search, candidate.Bar))
        {
            Log.ExitBFSHSTwySkipOnAnother(candidate.Bar.Id, candidate.Taxiway);
            return;
        }

        // Negative relative bearing = Left, positive = Right.
        double absBearing = GeoMath.BearingTo(search.Centerline.Position, candidate.Bar.Position);
        double absRelative = search.RunwayHeading.SignedAngleTo(new TrueHeading(absBearing));
        ExitSide actualSide = (absRelative < 0) ? ExitSide.Left : ExitSide.Right;
        bool onRequestedSide = (search.Preference?.Side is not { } side) || (actualSide == side);

        double parkingBias = AverageNearestParkingDistanceNm(candidate.Bar, ParkingSampleCount) * ParkingProximityWeight;
        ExitAngleScore angle = ScoreExitAngle(search, candidate);
        double score = candidate.TotalDistNm + parkingBias + angle.Penalty - angle.Bonus;
        bool isNewBest = best.IsNewBest(onRequestedSide, score);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSHSTwyAngleSideScore(
                candidate.Bar.Id,
                candidate.Taxiway,
                angle.Angle,
                onRequestedSide ? "ON" : "OFF",
                score,
                candidate.TotalDistNm,
                parkingBias,
                angle.Penalty,
                angle.Bonus,
                isNewBest ? " [NEW BEST]" : ""
            );
        }
        if (isNewBest)
        {
            best.Take(candidate, actualSide, onRequestedSide, score);
        }
    }

    /// <summary>An exit's angle from the runway heading, with the score penalty and bonus it earns.</summary>
    private readonly record struct ExitAngleScore(double Angle, double Penalty, double Bonus);

    /// <summary>
    /// Without the backward penalty (more than 100°) a short backward exit (E at 111° from node 230 at SFO) can outscore a
    /// longer forward exit (T at 19°) on distance alone. The high-speed bonus (45° or less) reflects the higher turn-off
    /// speed (30 kt vs 15 kt): T (19°, 0.11 nm) beats E (70°, 0.03 nm) at the same centerline node. A named exit earns
    /// neither.
    /// </summary>
    private ExitAngleScore ScoreExitAngle(ExitSearch search, ExitCandidate candidate)
    {
        double angle = MeasureExitAngle(candidate.Path, candidate.Bar, candidate.Taxiway, search.RunwayHeading);
        if (search.Preference?.Taxiway is not null)
        {
            return new ExitAngleScore(angle, 0, 0);
        }

        double penalty = (angle > 100) ? 10.0 : 0;
        double bonus = (angle <= 45.0) ? HighSpeedExitBonus : 0;
        return new ExitAngleScore(angle, penalty, bonus);
    }

    /// <summary>The exit angle (degrees) <see cref="MeasureExitAngle"/> gives an exit whose angle cannot be measured.</summary>
    public const double UnmeasuredExitAngleDeg = 90.0;

    /// <summary>
    /// The one exit-angle rule: the angle between the runway and the exit taxiway measured along <paramref name="path"/>
    /// (<see cref="ComputePathExitAngle"/>), else searched from <paramref name="holdShort"/> (<see cref="ComputeExitAngle"/>),
    /// else <see cref="UnmeasuredExitAngleDeg"/>. Exit search, exit scoring and the rollout's turn-entry lead all measure with it.
    /// </summary>
    public double MeasureExitAngle(IReadOnlyList<GroundNode> path, GroundNode holdShort, string exitTaxiway, TrueHeading runwayHeading) =>
        ComputePathExitAngle(path, exitTaxiway, runwayHeading)
        ?? RunwayExitAngle(path, runwayHeading)
        ?? ComputeExitAngle(holdShort, exitTaxiway, runwayHeading)
        ?? UnmeasuredExitAngleDeg;

    /// <summary>
    /// The turn-off angle of an exit onto another runway (<see cref="FindRunwayExit"/>), whose path runs along that runway's
    /// centreline only: the angle between <paramref name="runwayHeading"/> and the bearing from the crossing node to the bar.
    /// Null for a path with any edge off a runway centreline.
    /// </summary>
    private static double? RunwayExitAngle(IReadOnlyList<GroundNode> path, TrueHeading runwayHeading) =>
        IsAlongRunwayCenterline(path) ? runwayHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(path[0].Position, path[^1].Position))) : null;

    /// <summary>
    /// An exit path that runs along a runway centreline only (two nodes at least): the exit onto another runway
    /// (<see cref="FindRunwayExit"/>).
    /// </summary>
    internal static bool IsAlongRunwayCenterline(IReadOnlyList<GroundNode> path) =>
        (path.Count >= 2) && Enumerable.Range(0, path.Count - 1).All(i => EdgeBetween(path[i], path[i + 1]) is { IsRunwayCenterline: true });

    /// <summary>
    /// Another runway's bar the branch reaches moving away from that runway (the step onto the bar ends farther from its
    /// centerline than it started): the branch has just left that runway's holding area, so the search carries on through
    /// the bar to the landing runway's own bar beyond it. COS B1 passes runway 13/31's bar on its way to the 17R/35L bar.
    /// </summary>
    private bool IsOtherRunwayBarLeftBehind(ExitSearch search, GroundNode bar, List<GroundNode> path)
    {
        if ((search.RunwayDesignator is not { } designator) || (bar.RunwayId is not { } rwyId) || rwyId.Contains(designator) || (path.Count < 2))
        {
            return false;
        }

        if (FindRunway(rwyId.End1) is not { } otherRunway)
        {
            return false;
        }

        RunwayRectangle rect = RunwayCrossingDetector.BuildRunwayRectangle(otherRunway);
        double fromFt = DistanceFromCenterlineSegmentFt(rect, path[^2].Position);
        double barFt = DistanceFromCenterlineSegmentFt(rect, bar.Position);
        bool leftBehind = barFt > fromFt;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSHSRwyFtFromIts(bar.Id, rwyId, fromFt, barFt, leftBehind ? "moving away, passing through" : "moving toward it");
        }
        return leftBehind;
    }

    /// <summary>Distance from a runway's centerline segment: cross-track beside the runway, to the nearer end beyond it.</summary>
    private static double DistanceFromCenterlineSegmentFt(in RunwayRectangle rect, LatLon position)
    {
        var start = new LatLon(rect.RefLat, rect.RefLon);
        double alongNm = GeoMath.AlongTrackDistanceNm(position, start, rect.TrueHeading);
        if (alongNm < 0)
        {
            return GeoMath.DistanceNm(position, start) * GeoMath.FeetPerNm;
        }

        if (alongNm > rect.LengthNm)
        {
            return GeoMath.DistanceNm(position, GeoMath.ProjectPoint(start, rect.TrueHeading, rect.LengthNm)) * GeoMath.FeetPerNm;
        }

        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, start, rect.TrueHeading)) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// Whether an exit ending at <paramref name="bar"/> would stop on another runway: the bar lies on another runway's
    /// centerline or pavement. AIM 4-3-21.a: an aircraft never exits onto another runway without ATC authorization.
    /// </summary>
    private bool IsOnAnotherRunway(ExitSearch search, GroundNode bar)
    {
        if (bar.Edges.Any(edge => edge.IsRunwayCenterline))
        {
            return true;
        }

        return Runways.Any(runway =>
            ((search.RunwayDesignator is null) || !runway.Id.Contains(search.RunwayDesignator))
            && RunwayCrossingDetector.IsOnRunway(bar.Position, RunwayCrossingDetector.BuildRunwayRectangle(runway))
        );
    }

    /// <summary>
    /// A bar the BFS reached: rejected when it belongs to another runway, is occupied, or sits on a forbidden taxiway;
    /// otherwise resolved by <see cref="ResolveShortBar"/>.
    /// </summary>
    private ExitCandidate? ResolveBarCandidate(ExitSearch search, ExitCandidate candidate)
    {
        GroundNode bar = candidate.Bar;
        if ((search.RunwayDesignator is { } designator) && (bar.RunwayId is { } rwyId) && !rwyId.Contains(designator))
        {
            Log.ExitBFSHSRwySkipWrongRunway(bar.Id, rwyId);
            return null;
        }

        if ((search.ExcludeHoldShortNodes is not null) && search.ExcludeHoldShortNodes.Contains(bar.Id))
        {
            Log.ExitBFSHSSkipOccupied(bar.Id);
            return null;
        }

        // Per-end noTurnoff from the airport file.
        if ((search.ForbiddenTaxiways is not null) && search.ForbiddenTaxiways.Contains(candidate.Taxiway))
        {
            Log.ExitBFSHSTwySkipNoTurnoff(bar.Id, candidate.Taxiway);
            return null;
        }

        return ResolveShortBar(search, candidate);
    }

    /// <summary>
    /// How far short of a runway's holding distance a hold-short bar may sit and still count as at it; also how far beyond
    /// that distance the continuation from a branch end may reach.
    /// </summary>
    public const double HoldingDistanceToleranceFt = 5.0;

    /// <summary>Least outward progress, away from the runway centerline, each continuation step must make.</summary>
    private const double MinOutwardProgressFt = 1.0;

    /// <summary>
    /// A bar at the runway's holding distance is the candidate as it is. A bar inside it (a dead-end fallback bar with no
    /// bar of the runway beyond it; ATL keeps several) is an exit only when the controller named its taxiway: an
    /// uninstructed exit never stops inside the holding distance.
    /// </summary>
    private ExitCandidate? ResolveShortBar(ExitSearch search, ExitCandidate candidate)
    {
        if ((SearchRunway(search, candidate.Bar) is not { } runway) || IsAtHoldingDistance(runway.Rect, candidate.Bar))
        {
            return candidate;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSHSFtFromCenterlineInside(
                candidate.Bar.Id,
                runway.Designator,
                CrossTrackFromCenterlineFt(runway.Rect, candidate.Bar),
                runway.Rect.HoldShortNm * GeoMath.FeetPerNm,
                search.Instructed ? "named exit, stops here" : "not an uninstructed exit"
            );
        }
        return search.Instructed ? candidate : null;
    }

    /// <summary>
    /// A branch taxiway that ends inside the runway's holding distance at a junction without a bar of its own (its bar
    /// was dropped because the joining taxiway carries the runway's bar) turns onto the joining taxiway, always moving
    /// away from the centerline, and ends at that bar (AIM 4-3-21.b: absent instructions the pilot taxis beyond the runway
    /// holding position markings, even if that requires entering another taxiway). The exit keeps the branch's name. Null
    /// when the bar is occupied or out of reach.
    /// </summary>
    private ExitCandidate? HopToJoiningBar(ExitSearch search, ExitCandidate deadEnd)
    {
        if ((search.ForbiddenTaxiways is not null) && search.ForbiddenTaxiways.Contains(deadEnd.Taxiway))
        {
            return null;
        }

        if ((SearchRunway(search, deadEnd.Bar) is not { } runway) || IsAtHoldingDistance(runway.Rect, deadEnd.Bar))
        {
            return null;
        }

        OutwardWalk walk = BuildOutwardWalk(runway, search);
        if (WalkOutwardToHoldShort(deadEnd.Bar, walk) is not { } continuation)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ExitBFSEndsAtFtFromThe(deadEnd.Taxiway, deadEnd.Bar.Id, CrossTrackFromCenterlineFt(walk.Rect, deadEnd.Bar), walk.Designator);
            }
            return null;
        }

        GroundNode target = continuation.Steps[^1];
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSEndsAtFtFromThe2(
                deadEnd.Taxiway,
                deadEnd.Bar.Id,
                CrossTrackFromCenterlineFt(walk.Rect, deadEnd.Bar),
                walk.Designator,
                target.Id,
                CrossTrackFromCenterlineFt(walk.Rect, target),
                string.Join("→", continuation.Steps.Select(n => n.Id))
            );
        }
        return new ExitCandidate(
            target,
            deadEnd.Taxiway,
            [.. deadEnd.Path, .. continuation.Steps],
            deadEnd.TotalDistNm + (continuation.LengthFt / GeoMath.FeetPerNm)
        );
    }

    /// <summary>
    /// The branch taxiway ends at <paramref name="node"/>: the BFS arrived on one of the branch's own edges (not a corner arc
    /// onto another taxiway), no other edge of the branch leaves it, and another taxiway does.
    /// </summary>
    private static bool IsBranchDeadEnd(GroundNode node, string branchTwy, List<GroundNode> path)
    {
        if (path.Count < 2)
        {
            return false;
        }

        int fromId = path[^2].Id;
        bool arrivedOnBranch = node.Edges.Any(e =>
            (e.OtherNode(node).Id == fromId) && e.MatchesTaxiway(branchTwy) && (e is not GroundArc { TaxiwayNames.Length: > 1 })
        );
        if (!arrivedOnBranch)
        {
            return false;
        }

        bool branchContinues = node.Edges.Any(e => !e.IsRunwayCenterline && (e.OtherNode(node).Id != fromId) && e.MatchesTaxiway(branchTwy));
        return !branchContinues && node.Edges.Any(e => !e.IsRunwayCenterline && !e.MatchesTaxiway(branchTwy));
    }

    /// <summary>A runway the exit search measures against: its designator and rectangle.</summary>
    private readonly record struct SearchedRunway(string Designator, RunwayRectangle Rect);

    /// <summary>
    /// The runway the search measures <paramref name="node"/> against: the search's runway, else the one the node is a
    /// bar of. Null when neither names a runway in the layout.
    /// </summary>
    private SearchedRunway? SearchRunway(ExitSearch search, GroundNode node)
    {
        string? designator = search.RunwayDesignator ?? node.RunwayId?.End1;
        if ((designator is null) || (FindRunway(designator) is not { } runway))
        {
            return null;
        }

        return new SearchedRunway(designator, RunwayCrossingDetector.BuildRunwayRectangle(runway));
    }

    /// <summary>The outward walk to <paramref name="runway"/>'s bar at the holding distance, bounded by the search's exclusions.</summary>
    private OutwardWalk BuildOutwardWalk(SearchedRunway runway, ExitSearch search)
    {
        IReadOnlySet<(int From, int To)> forbiddenMoves = NavigationDatabase.InstanceOrNull is null
            ? new HashSet<(int From, int To)>()
            : OneWayResolver.GetForbiddenMoves(this, OneWayResolver.AircraftlessWakeClass);
        return new OutwardWalk(
            runway.Rect,
            runway.Designator,
            OutwardWalkBoundFt(runway.Rect),
            search.ExcludeHoldShortNodes,
            search.ForbiddenTaxiways,
            forbiddenMoves
        );
    }

    /// <summary>
    /// How far the outward walk to <paramref name="rect"/>'s runway's hold line may reach, feet: in path length and in distance
    /// from the centerline. An angled taxiway's bar sits beyond the base separation S, so the bound is the largest
    /// cross-track among the runway's hold-line bars; with none flagged, S plus the angle term's ceiling (half the
    /// taxiway width proxy, <see cref="HoldShortStandoff.TaxiwayWidthProxyFt"/>).
    /// </summary>
    internal double OutwardWalkBoundFt(in RunwayRectangle rect)
    {
        double? largestBarFt = null;
        foreach (GroundNode node in Nodes.Values)
        {
            if (IsHoldLineBarOf(node, rect))
            {
                largestBarFt = Math.Max(largestBarFt ?? 0.0, CrossTrackFromCenterlineFt(rect, node));
            }
        }

        return largestBarFt
            ?? ((rect.HoldShortNm * GeoMath.FeetPerNm) + (HoldShortStandoff.TaxiwayWidthProxyFt(RunwayCrossingDetector.RunwayWidthFt(rect)) / 2.0));
    }

    /// <summary>
    /// Whether <paramref name="node"/> is a hold-line bar of <paramref name="rect"/>'s runway that bounds the outward walk: a
    /// taxiway bar not flagged short. A runway-edge bar (<see cref="GroundNode.EdgeOfRunway"/>) sits on another runway, which
    /// the walk never reaches, so a skewed one does not widen the bound.
    /// </summary>
    private static bool IsHoldLineBarOf(GroundNode node, in RunwayRectangle rect) =>
        (node.Type == GroundNodeType.RunwayHoldShort)
        && (node.RunwayId is { } id)
        && id.Equals(rect.CombinedId)
        && (node.IsShortBar == false)
        && (node.EdgeOfRunway is null);

    /// <summary>
    /// Whether <paramref name="node"/> may serve a route that names <paramref name="namedRunways"/>: every bar that is not a
    /// runway-edge bar, and a runway-edge bar (<see cref="GroundNode.EdgeOfRunway"/>) only when the runway it is painted on is
    /// named (an HS on a route along that runway, a taxi via it). The one judge of edge-bar use for every picker.
    /// </summary>
    internal static bool IsUsableEdgeBar(GroundNode node, IReadOnlyCollection<RunwayIdentifier> namedRunways) =>
        (node.EdgeOfRunway is not { } paintedOn) || namedRunways.Any(named => named.Overlaps(paintedOn));

    /// <summary>
    /// <see cref="IsUsableEdgeBar"/> on a route whose tokens are <paramref name="routeTokens"/> (a search's waypoint sequence),
    /// the runways it names resolved (<see cref="RunwaysNamedBy"/>) only for a runway-edge bar.
    /// </summary>
    internal bool IsUsableOnRoute(GroundNode node, IEnumerable<string> routeTokens) =>
        (node.EdgeOfRunway is null) || IsUsableEdgeBar(node, RunwaysNamedBy(routeTokens));

    /// <summary>
    /// The runways <paramref name="tokens"/> name: each token that resolves to a runway centreline here
    /// (<see cref="TryGetRunwayCenterlineName"/>), as that runway's combined identifier.
    /// </summary>
    internal List<RunwayIdentifier> RunwaysNamedBy(IEnumerable<string> tokens)
    {
        var named = new List<RunwayIdentifier>();
        foreach (string token in tokens)
        {
            if (TryGetRunwayCenterlineName(token, out string? centerlineName))
            {
                named.Add(RunwayIdentifier.Parse(centerlineName[3..]));
            }
        }

        return named;
    }

    /// <summary>
    /// Whether <paramref name="bar"/> is the hold line of <paramref name="runwayDesignator"/>: its
    /// <see cref="GroundNode.IsShortBar"/> flag, else its cross-track within <see cref="HoldingDistanceToleranceFt"/> of the
    /// holding distance. True when the runway is unknown, since there is nothing to measure.
    /// </summary>
    public bool IsAtRunwayHoldingDistance(GroundNode bar, string runwayDesignator) =>
        (FindRunway(runwayDesignator) is not { } runway) || IsAtHoldingDistance(RunwayCrossingDetector.BuildRunwayRectangle(runway), bar);

    /// <summary>
    /// Whether <paramref name="node"/> sits at the rectangle's holding distance by its cross-track from the runway centerline,
    /// within <see cref="HoldingDistanceToleranceFt"/>.
    /// </summary>
    internal static bool IsAtHoldingDistanceByCrossTrack(in RunwayRectangle rect, GroundNode node) =>
        CrossTrackFromCenterlineFt(rect, node) >= (rect.HoldShortNm * GeoMath.FeetPerNm) - HoldingDistanceToleranceFt;

    private static bool IsAtHoldingDistance(in RunwayRectangle rect, GroundNode node) =>
        ((node.IsShortBar is { } isShort) && (node.RunwayId is { } runwayId) && runwayId.Equals(rect.CombinedId))
            ? !isShort
            : IsAtHoldingDistanceByCrossTrack(rect, node);

    /// <summary>The nodes a continuation adds after its start, ending at the bar, and its length.</summary>
    private readonly record struct OutwardContinuation(List<GroundNode> Steps, double LengthFt);

    /// <summary>
    /// What bounds the continuation from a branch end: the runway, the walk's bound and the exclusions.
    /// <see cref="BoundFt"/> caps both the continuation's length and how far from the centerline a step may land
    /// (<see cref="OutwardWalkBoundFt(in RunwayRectangle)"/>).
    /// </summary>
    private readonly record struct OutwardWalk(
        RunwayRectangle Rect,
        string Designator,
        double BoundFt,
        HashSet<int>? ExcludeHoldShortNodes,
        HashSet<string>? ForbiddenTaxiways,
        IReadOnlySet<(int From, int To)> ForbiddenMoves
    );

    /// <summary>
    /// Shortest-path search from <paramref name="start"/> over outward steps (<see cref="TryOutwardStep"/>), no longer in
    /// total than the holding distance, to a free bar of the runway at the holding distance; equal lengths go to the lower
    /// node id. Returns the nodes after <paramref name="start"/>, ending at that bar, with their length, or null when none
    /// is within reach.
    /// </summary>
    private static OutwardContinuation? WalkOutwardToHoldShort(GroundNode start, OutwardWalk walk)
    {
        var bestFt = new Dictionary<int, double> { [start.Id] = 0 };
        var previous = new Dictionary<int, GroundNode>();
        var targets = new HashSet<int>();
        var queue = new PriorityQueue<GroundNode, (double DistFt, int NodeId)>();
        queue.Enqueue(start, (0, start.Id));
        while (queue.TryDequeue(out GroundNode? node, out (double DistFt, int NodeId) priority))
        {
            if (priority.DistFt > bestFt[node.Id])
            {
                continue;
            }

            if (targets.Contains(node.Id))
            {
                return new OutwardContinuation(TracePath(start, node, previous), priority.DistFt);
            }

            double crossFt = CrossTrackFromCenterlineFt(walk.Rect, node);
            foreach (IGroundEdge edge in node.Edges)
            {
                if (!TryOutwardStep(node, edge, crossFt, walk, out GroundNode next, out bool isTarget))
                {
                    continue;
                }

                double distFt = priority.DistFt + (edge.DistanceNm * GeoMath.FeetPerNm);
                if ((distFt > walk.BoundFt) || (bestFt.TryGetValue(next.Id, out double knownFt) && (knownFt <= distFt)))
                {
                    continue;
                }

                bestFt[next.Id] = distFt;
                previous[next.Id] = node;
                if (isTarget)
                {
                    targets.Add(next.Id);
                }

                queue.Enqueue(next, (distFt, next.Id));
            }
        }

        return null;
    }

    private static List<GroundNode> TracePath(GroundNode start, GroundNode end, Dictionary<int, GroundNode> previous)
    {
        var steps = new List<GroundNode>();
        for (GroundNode node = end; node.Id != start.Id; node = previous[node.Id])
        {
            steps.Add(node);
        }

        steps.Reverse();
        return steps;
    }

    /// <summary>
    /// One continuation step: off the centerline, not forbidden, at least <see cref="MinOutwardProgressFt"/> farther from
    /// the centerline and no more than <see cref="HoldingDistanceToleranceFt"/> beyond the holding distance, and not onto
    /// another runway's bar or an occupied bar. <paramref name="isTarget"/> is set when the step reaches the bar sought.
    /// </summary>
    private static bool TryOutwardStep(GroundNode node, IGroundEdge edge, double crossFt, OutwardWalk walk, out GroundNode next, out bool isTarget)
    {
        next = edge.OtherNode(node);
        isTarget = false;
        if (IsForbiddenOutwardEdge(node, next, edge, walk))
        {
            return false;
        }

        double nextFt = CrossTrackFromCenterlineFt(walk.Rect, next);
        if ((nextFt < crossFt + MinOutwardProgressFt) || (nextFt > walk.BoundFt + HoldingDistanceToleranceFt))
        {
            return false;
        }

        OutwardStep step = ClassifyOutwardStep(next, walk);
        isTarget = step == OutwardStep.Target;
        return step != OutwardStep.Blocked;
    }

    private static bool IsForbiddenOutwardEdge(GroundNode node, GroundNode next, IGroundEdge edge, OutwardWalk walk)
    {
        if (edge.IsRunwayCenterline || walk.ForbiddenMoves.Contains((node.Id, next.Id)))
        {
            return true;
        }

        return (walk.ForbiddenTaxiways is not null) && walk.ForbiddenTaxiways.Any(edge.MatchesTaxiway);
    }

    private enum OutwardStep
    {
        PassThrough,
        Blocked,
        Target,
    }

    /// <summary>
    /// A non-bar node or a short bar of the same runway is passed through; the same runway's free bar at the holding
    /// distance is the target; another runway's bar or an occupied bar ends the branch.
    /// </summary>
    private static OutwardStep ClassifyOutwardStep(GroundNode node, OutwardWalk walk)
    {
        if (node.Type != GroundNodeType.RunwayHoldShort)
        {
            return OutwardStep.PassThrough;
        }

        bool sameRunway = (node.RunwayId is { } rwyId) && rwyId.Contains(walk.Designator);
        bool excluded = (walk.ExcludeHoldShortNodes is not null) && walk.ExcludeHoldShortNodes.Contains(node.Id);
        if ((!sameRunway) || excluded)
        {
            return OutwardStep.Blocked;
        }

        return IsAtHoldingDistance(walk.Rect, node) ? OutwardStep.Target : OutwardStep.PassThrough;
    }

    /// <summary>How far, feet, <paramref name="node"/> lies from <paramref name="rect"/>'s runway centerline, measured square to it.</summary>
    internal static double CrossTrackFromCenterlineFt(in RunwayRectangle rect, GroundNode node) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(node.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading)) * GeoMath.FeetPerNm;

    /// <summary>
    /// From a landing-runway exit hold-short, find an adjacent parallel runway to cross after
    /// vacating. Walks the same exit taxiway forward (away from <paramref name="comeFromNode"/>)
    /// to the parallel runway's near-side hold-short, then continues across that runway to its
    /// far-side hold-short. Returns null when there is no parallel runway ahead, when an
    /// intervening taxiway intersection is reached before the parallel hold-short (the controller
    /// may want to route the aircraft down that taxiway), or when the next runway is not
    /// (anti-)parallel to the landing runway.
    /// </summary>
    /// <param name="landingHoldShortNode">The hold-short the aircraft stopped at after vacating.</param>
    /// <param name="comeFromNode">The node the aircraft arrived from (defines "forward").</param>
    /// <param name="exitTaxiwayName">The taxiway the aircraft exited on.</param>
    /// <param name="landingRunwayDesignator">The runway just landed on (e.g. "28L").</param>
    public static (
        GroundNode NearHoldShort,
        GroundNode FarHoldShort,
        string ParallelRunwayId,
        List<GroundNode> PullUpPath,
        List<GroundNode> CrossingPath
    )? FindParallelRunwayCrossing(GroundNode landingHoldShortNode, GroundNode comeFromNode, string exitTaxiwayName, string landingRunwayDesignator) =>
        FindRunwayCrossingCore(landingHoldShortNode, comeFromNode, exitTaxiwayName, landingRunwayDesignator, parallelOnly: true);

    /// <summary>
    /// Like <see cref="FindParallelRunwayCrossing"/> for the first runway of any kind the exit taxiway leads across: the pull-up
    /// path to its near-side hold-short and the crossing path to its far-side hold-short. Null at a dead end, an intervening
    /// taxiway intersection, another landing-runway hold-short, or when the taxiway does not carry on across that runway.
    /// </summary>
    /// <param name="landingHoldShortNode">The hold-short the aircraft stopped at after vacating.</param>
    /// <param name="comeFromNode">The node the aircraft arrived from (defines "forward").</param>
    /// <param name="exitTaxiwayName">The taxiway the aircraft exited on.</param>
    /// <param name="landingRunwayDesignator">The runway just landed on (e.g. "28L").</param>
    public static (
        GroundNode NearHoldShort,
        GroundNode FarHoldShort,
        string RunwayId,
        List<GroundNode> PullUpPath,
        List<GroundNode> CrossingPath
    )? FindRunwayCrossing(GroundNode landingHoldShortNode, GroundNode comeFromNode, string exitTaxiwayName, string landingRunwayDesignator) =>
        FindRunwayCrossingCore(landingHoldShortNode, comeFromNode, exitTaxiwayName, landingRunwayDesignator, parallelOnly: false);

    /// <summary>A runway the exit taxiway leads across: its near and far bars, the walk to the near one and the walk across.</summary>
    /// <param name="NearHoldShort">The runway's bar on the near side, where a pull-up holds short.</param>
    /// <param name="FarHoldShort">The runway's bar on the far side.</param>
    /// <param name="RunwayId">The runway crossed (both ends, e.g. "10R/28L").</param>
    /// <param name="PullUpPath">The walk from the previous bar to <paramref name="NearHoldShort"/>.</param>
    /// <param name="CrossingPath">The walk from <paramref name="NearHoldShort"/> to <paramref name="FarHoldShort"/>.</param>
    public readonly record struct RunwayCrossingWalk(
        GroundNode NearHoldShort,
        GroundNode FarHoldShort,
        string RunwayId,
        List<GroundNode> PullUpPath,
        List<GroundNode> CrossingPath
    );

    /// <summary>The most runways <see cref="FindRunwayCrossings"/> follows an exit taxiway across.</summary>
    private const int MaxChainedRunwayCrossings = 4;

    /// <summary>
    /// Every runway the exit taxiway leads across from the exit's bar, nearest first: the first as <see cref="FindRunwayCrossing"/>
    /// finds it, each later one walked on from the far bar of the one before. Empty when the taxiway crosses none.
    /// </summary>
    /// <param name="landingHoldShortNode">The hold-short the aircraft stopped at after vacating.</param>
    /// <param name="comeFromNode">The node the aircraft arrived from (defines "forward").</param>
    /// <param name="exitTaxiwayName">The taxiway the aircraft exited on.</param>
    /// <param name="landingRunwayDesignator">The runway just landed on (e.g. "28L").</param>
    public static List<RunwayCrossingWalk> FindRunwayCrossings(
        GroundNode landingHoldShortNode,
        GroundNode comeFromNode,
        string exitTaxiwayName,
        string landingRunwayDesignator
    )
    {
        var crossings = new List<RunwayCrossingWalk>();
        (GroundNode from, GroundNode behind, string left) = (landingHoldShortNode, comeFromNode, landingRunwayDesignator);
        while (
            (crossings.Count < MaxChainedRunwayCrossings)
            && (FindRunwayCrossingCore(from, behind, exitTaxiwayName, left, parallelOnly: false) is { } xing)
        )
        {
            crossings.Add(new RunwayCrossingWalk(xing.NearHoldShort, xing.FarHoldShort, xing.ParallelRunwayId, xing.PullUpPath, xing.CrossingPath));
            (from, behind, left) = (xing.FarHoldShort, xing.CrossingPath[^2], RunwayIdentifier.Parse(xing.ParallelRunwayId).End1);
        }

        return crossings;
    }

    private static (
        GroundNode NearHoldShort,
        GroundNode FarHoldShort,
        string ParallelRunwayId,
        List<GroundNode> PullUpPath,
        List<GroundNode> CrossingPath
    )? FindRunwayCrossingCore(
        GroundNode landingHoldShortNode,
        GroundNode comeFromNode,
        string exitTaxiwayName,
        string landingRunwayDesignator,
        bool parallelOnly
    )
    {
        List<GroundNode>? pullUpPath = WalkToParallelNearHoldShort(landingHoldShortNode, comeFromNode.Id, exitTaxiwayName, landingRunwayDesignator);
        if (
            (pullUpPath is null)
            || (pullUpPath[^1].RunwayId is not { } nearRunwayId)
            || (parallelOnly && !IsParallelRunway(landingRunwayDesignator, nearRunwayId))
        )
        {
            return null;
        }

        GroundNode nearHoldShort = pullUpPath[^1];
        List<GroundNode>? crossingPath = WalkAcrossToFarHoldShort(nearHoldShort, pullUpPath[^2].Id, exitTaxiwayName, nearRunwayId);
        if (crossingPath is null)
        {
            return null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ParallelXingHSCrossHSViaPullUp(
                landingRunwayDesignator,
                nearHoldShort.Id,
                nearRunwayId,
                crossingPath[^1].Id,
                exitTaxiwayName,
                string.Join("→", pullUpPath.Select(n => n.Id)),
                string.Join("→", crossingPath.Select(n => n.Id))
            );
        }

        return (nearHoldShort, crossingPath[^1], nearRunwayId.ToString(), pullUpPath, crossingPath);
    }

    /// <summary>
    /// The pull-up half of <see cref="FindParallelRunwayCrossing"/>: walks <paramref name="exitTaxiwayName"/> forward
    /// (away from <paramref name="comeFromNode"/>) from <paramref name="landingHoldShortNode"/> to the (anti-)parallel
    /// runway's near-side hold-short, without requiring the taxiway to carry on across that runway. Returns null at a dead
    /// end, an intervening taxiway intersection, another landing-runway hold-short, or a runway that is not parallel.
    /// </summary>
    /// <param name="landingHoldShortNode">The landing runway's hold-short the walk starts from.</param>
    /// <param name="comeFromNode">The node behind it (defines "forward").</param>
    /// <param name="exitTaxiwayName">The taxiway to walk.</param>
    /// <param name="landingRunwayDesignator">The landing runway (e.g. "28R").</param>
    public static (GroundNode NearHoldShort, RunwayIdentifier ParallelRunwayId, List<GroundNode> Path)? FindParallelNearHoldShort(
        GroundNode landingHoldShortNode,
        GroundNode comeFromNode,
        string exitTaxiwayName,
        string landingRunwayDesignator
    )
    {
        List<GroundNode>? path = WalkToParallelNearHoldShort(landingHoldShortNode, comeFromNode.Id, exitTaxiwayName, landingRunwayDesignator);
        if ((path is null) || (path[^1].RunwayId is not { } nearRunwayId) || !IsParallelRunway(landingRunwayDesignator, nearRunwayId))
        {
            return null;
        }

        return (path[^1], nearRunwayId, path);
    }

    /// <summary>
    /// Walk the exit taxiway forward from the landing-runway hold-short to the first hold-short of
    /// a different runway (the parallel near side). Returns the path [landingHS, …, nearHS] or null
    /// at a dead end, an intervening taxiway intersection, or another landing-runway hold-short.
    /// </summary>
    private static List<GroundNode>? WalkToParallelNearHoldShort(
        GroundNode landingHoldShort,
        int comeFromId,
        string exitTaxiwayName,
        string landingRunwayDesignator
    )
    {
        const int maxHops = 10;
        var path = new List<GroundNode> { landingHoldShort };
        GroundNode current = landingHoldShort;
        int prevId = comeFromId;

        for (int hop = 0; hop < maxHops; hop++)
        {
            if (StepForwardOnTaxiway(current, prevId, exitTaxiwayName) is not { } step)
            {
                return null;
            }

            GroundNode next = step.Node;
            path.Add(next);

            if (next.Type == GroundNodeType.RunwayHoldShort && next.RunwayId is { } rid)
            {
                // Another hold-short of the runway we just left is not a parallel crossing.
                return rid.Contains(landingRunwayDesignator) ? null : path;
            }

            if (HasForeignTaxiwayBranch(next, exitTaxiwayName))
            {
                return null;
            }

            prevId = current.Id;
            current = next;
        }

        return null;
    }

    /// <summary>
    /// The longest walk <see cref="WalkAcrossToFarHoldShort"/> takes from the near bar before giving up. A crossing walk
    /// longer than this is not one runway's width plus its two bars' setbacks; it also bounds a walk round a cycle.
    /// </summary>
    private const double MaxRunwayCrossingWalkFt = 1500.0;

    /// <summary>
    /// Walk the exit taxiway forward from the parallel runway's near-side hold-short across the
    /// runway to its far-side hold-short (same <see cref="RunwayIdentifier"/>, different node).
    /// Returns the path [nearHS, …, farHS], or null at a dead end, a fork, or once the walk passes
    /// <see cref="MaxRunwayCrossingWalkFt"/>.
    /// </summary>
    internal static List<GroundNode>? WalkAcrossToFarHoldShort(
        GroundNode nearHoldShort,
        int comeFromId,
        string exitTaxiwayName,
        RunwayIdentifier parallelRunway
    )
    {
        var path = new List<GroundNode> { nearHoldShort };
        GroundNode current = nearHoldShort;
        int prevId = comeFromId;
        double walkedFt = 0.0;

        while (true)
        {
            if (StepForwardOnTaxiway(current, prevId, exitTaxiwayName) is not { } step)
            {
                return null;
            }

            walkedFt += step.Edge.DistanceNm * GeoMath.FeetPerNm;
            if (walkedFt > MaxRunwayCrossingWalkFt)
            {
                return null;
            }

            GroundNode next = step.Node;
            path.Add(next);

            if (next.Type == GroundNodeType.RunwayHoldShort && next.RunwayId is { } rid && rid.Equals(parallelRunway) && next.Id != nearHoldShort.Id)
            {
                return path;
            }

            prevId = current.Id;
            current = next;
        }
    }

    /// <summary>
    /// The walk forward from an aircraft at <paramref name="position"/> heading <paramref name="heading"/> along
    /// <paramref name="taxiwayName"/> (a runway centreline name walks that runway's centreline, <see cref="StepForwardOnTaxiway"/>)
    /// to the first runway hold-short bar it reaches, of any runway: [the node behind the aircraft on the straight edge it stands on,
    /// the node ahead, …, the bar]. No distance cap; null when the walk ends first (a dead end, a fork, a node already walked) and
    /// when the taxiway has no straight edge.
    /// </summary>
    internal List<GroundNode>? WalkToFirstBarAhead(LatLon position, TrueHeading heading, string taxiwayName)
    {
        if (NearestStraightEdgeOn(position, taxiwayName) is not { } edge)
        {
            return null;
        }

        double edgeBearing = GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position);
        bool alongEdge = GeoMath.AbsBearingDifference(heading.Degrees, edgeBearing) < 90.0;
        GroundNode current = alongEdge ? edge.Nodes[1] : edge.Nodes[0];
        var path = new List<GroundNode> { alongEdge ? edge.Nodes[0] : edge.Nodes[1], current };
        var walked = new HashSet<int>(path.Select(node => node.Id));
        while (current.Type != GroundNodeType.RunwayHoldShort)
        {
            if ((StepForwardOnTaxiway(current, path[^2].Id, taxiwayName) is not { } step) || !walked.Add(step.Node.Id))
            {
                return null;
            }

            path.Add(step.Node);
            current = step.Node;
        }

        return path;
    }

    /// <summary>
    /// The straight edge of <paramref name="taxiwayName"/> nearest <paramref name="position"/>, measured to the foot of the
    /// perpendicular on it: a runway centreline name's own centreline edges, any other name's never a runway centreline edge. Null
    /// when the taxiway has none.
    /// </summary>
    private GroundEdge? NearestStraightEdgeOn(LatLon position, string taxiwayName)
    {
        bool onRunwayCentreline = GroundEdge.IsRunwayCenterlineName(taxiwayName);
        return Nodes
            .Values.SelectMany(node => node.Edges)
            .OfType<GroundEdge>()
            .Where(edge => (edge.IsRunwayCenterline == onRunwayCentreline) && edge.MatchesTaxiway(taxiwayName))
            .MinBy(edge => GeoMath.DistanceNm(position, GeoMath.FootOfPerpendicular(position, edge.Nodes[0].Position, edge.Nodes[1].Position).Foot));
    }

    /// <summary>
    /// Step to the single same-taxiway node ahead of <paramref name="current"/>, excluding the
    /// node we came from (<paramref name="prevId"/>), with the edge that reaches it. Straight edges
    /// are preferred over fillet arcs (the arcs are corner cuts onto the runway; the straight edge
    /// is the through-line). A runway centreline name (<paramref name="taxiwayName"/>, an exit onto that
    /// runway: <c>RWY01L/19R</c>, <see cref="GroundEdge.IsRunwayCenterlineName"/>) is followed along that
    /// runway's centreline edges alone, never onto a taxiway; any other name (a taxiway, a <c>RWY…:link</c>
    /// connector) never onto a runway's centreline edges. Returns null at a dead end (no forward edge) or an
    /// ambiguous fork (more than one).
    /// </summary>
    private static (GroundNode Node, IGroundEdge Edge)? StepForwardOnTaxiway(GroundNode current, int prevId, string taxiwayName)
    {
        bool onRunwayCentreline = GroundEdge.IsRunwayCenterlineName(taxiwayName);
        (GroundNode Node, IGroundEdge Edge)? straight = null;
        int straightCount = 0;
        (GroundNode Node, IGroundEdge Edge)? arc = null;
        int arcCount = 0;

        foreach (IGroundEdge edge in current.Edges)
        {
            if ((edge.IsRunwayCenterline != onRunwayCentreline) || !edge.MatchesTaxiway(taxiwayName))
            {
                continue;
            }

            GroundNode other = edge.OtherNode(current);
            if (other.Id == prevId)
            {
                continue;
            }

            if (edge is GroundArc)
            {
                arc = (other, edge);
                arcCount++;
            }
            else
            {
                straight = (other, edge);
                straightCount++;
            }
        }

        if (straightCount == 1)
        {
            return straight;
        }

        if (straightCount == 0 && arcCount == 1)
        {
            return arc;
        }

        return null;
    }

    /// <summary>
    /// True if <paramref name="node"/> has an incident edge belonging to a different taxiway — a
    /// junction where another taxiway crosses or joins. Runway centerline edges and runway-crossing
    /// junction arcs (which continue the taxiway across a runway) do not count.
    /// </summary>
    private static bool HasForeignTaxiwayBranch(GroundNode node, string taxiwayName)
    {
        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.IsRunwayCenterline || edge.MatchesTaxiway(taxiwayName))
            {
                continue;
            }

            if (edge is GroundArc { IsRunwayJunction: true })
            {
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// True if a runway end of <paramref name="candidate"/> is (anti-)parallel to
    /// <paramref name="landingRunwayDesignator"/> — same magnetic orientation within 20°.
    /// </summary>
    private static bool IsParallelRunway(string landingRunwayDesignator, RunwayIdentifier candidate)
    {
        if (RunwayIdentifier.DesignatorHeadingDeg(landingRunwayDesignator) is not { } landingHeading)
        {
            return false;
        }

        return IsParallelHeading(landingHeading, RunwayIdentifier.DesignatorHeadingDeg(candidate.End1))
            || IsParallelHeading(landingHeading, RunwayIdentifier.DesignatorHeadingDeg(candidate.End2));
    }

    private static bool IsParallelHeading(double landingHeading, double? candidateHeading)
    {
        if (candidateHeading is not { } heading)
        {
            return false;
        }

        const double toleranceDeg = 20.0;
        double diff = Math.Abs(landingHeading - heading) % 360.0;
        return (diff <= toleranceDeg) || (Math.Abs(diff - 180.0) <= toleranceDeg) || (diff >= 360.0 - toleranceDeg);
    }

    /// <summary>
    /// Seed the BFS queue from cluster nodes. When <paramref name="arcsOnly"/> is true,
    /// only arc edges are seeded; when false, only straight edges. Called in two passes
    /// (arcs first) so arcs claim the visited set before straight shortcuts can.
    /// </summary>
    private static void SeedEdgesFromCluster(
        List<GroundNode> clusterNodes,
        HashSet<int> visited,
        Queue<(GroundNode Node, string Taxiway, List<GroundNode> Path, double TotalDist, int Depth)> queue,
        TrueHeading runwayHeading,
        ExitPreference? preference,
        bool arcsOnly
    )
    {
        foreach (GroundNode clusterNode in clusterNodes)
        {
            foreach (IGroundEdge edge in clusterNode.Edges)
            {
                if (edge.IsRunwayCenterline)
                {
                    continue;
                }

                bool isArc = edge is GroundArc;
                if (arcsOnly != isArc)
                {
                    continue;
                }

                GroundNode neighbor = edge.OtherNode(clusterNode);

                if (visited.Contains(neighbor.Id))
                {
                    LogSeedSkip("already visited", clusterNode, neighbor, edge);
                    continue;
                }

                // A named search seeds only its own taxiway: checked before the arc geometry, which it makes moot.
                if (preference?.Taxiway is { } prefTwy && !edge.MatchesTaxiway(prefTwy))
                {
                    LogSeedSkip("taxiway doesn't match the preference", clusterNode, neighbor, edge);
                    continue;
                }

                if (edge is GroundArc arc)
                {
                    double departureBearing = arc.TangentBearingAt(clusterNode, clusterNode);
                    double bearingDiff = runwayHeading.AbsAngleTo(new TrueHeading(departureBearing));
                    if (bearingDiff > 95)
                    {
                        if (Log.IsEnabled(LogLevel.Debug))
                        {
                            Log.ExitBFSSkipArcViaDepartureDiff(clusterNode.Id, neighbor.Id, edge.TaxiwayName, departureBearing, bearingDiff);
                        }

                        continue;
                    }

                    // A reverse-corner arc can be tangent to the centerline at its entry (so the
                    // departure check passes) yet sweep around to point backward — when the exit
                    // corner and the reverse corner share one fused tangent node, both arcs depart
                    // along the runway. Check the arrival tangent too: an arc that leaves the
                    // aircraft pointing >95° off the runway heading is a doubled-back turn, not an
                    // exit. The hold-short beyond it stays reachable through the preserved straight
                    // edges (seeded in the second pass) and scores as the back-exit it is.
                    double arrivalBearing = arc.TangentBearingAt(neighbor, clusterNode);
                    double arrivalDiff = runwayHeading.AbsAngleTo(new TrueHeading(arrivalBearing));
                    if (arrivalDiff > 95)
                    {
                        if (Log.IsEnabled(LogLevel.Debug))
                        {
                            Log.ExitBFSSkipArcViaArrivalDiff(clusterNode.Id, neighbor.Id, edge.TaxiwayName, arrivalBearing, arrivalDiff);
                        }

                        continue;
                    }

                    if (Log.IsEnabled(LogLevel.Debug))
                    {
                        Log.ExitBFSSeedArcViaDepartureDiff(clusterNode.Id, neighbor.Id, edge.TaxiwayName, departureBearing, bearingDiff);
                    }
                }
                else if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.ExitBFSSeedEdgeVia(clusterNode.Id, neighbor.Id, edge.TaxiwayName);
                }

                string branchName = edge is GroundArc { IsRunwayJunction: true } ja ? ja.FirstNonRunwayName() : edge.TaxiwayName;
                visited.Add(neighbor.Id);
                queue.Enqueue((neighbor, branchName, [clusterNode, neighbor], edge.DistanceNm, 1));
            }
        }
    }

    /// <summary>Logs a cluster edge the exit search does not seed, building the line only when debug logging is on.</summary>
    private static void LogSeedSkip(string reason, GroundNode clusterNode, GroundNode neighbor, IGroundEdge edge)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ExitBFSSkipVia(clusterNode.Id, neighbor.Id, edge.TaxiwayName, reason);
        }
    }

    /// <summary>
    /// Find the nearest ahead hold-short node for the given runway, measured by
    /// along-track distance. Used by LandingPhase for exit-aware braking.
    /// </summary>
    public GroundNode? FindNearestHoldShortAhead(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        string runwayDesignator,
        ExitPreference? preference
    )
    {
        GroundNode? best = null;
        double bestAlongTrack = double.MaxValue;

        foreach (GroundNode node in GetRunwayHoldShortNodes(runwayDesignator))
        {
            double alongTrack = GeoMath.AlongTrackDistanceNm(node.Position, new LatLon(lat, lon), runwayHeading);
            if (alongTrack <= 0)
            {
                continue;
            }

            if (preference?.Side is { } side)
            {
                double bearing = GeoMath.BearingTo(new LatLon(lat, lon), node.Position);
                double relative = runwayHeading.SignedAngleTo(new TrueHeading(bearing));
                bool isOnRequestedSide = side == ExitSide.Left ? relative < 0 : relative > 0;
                if (!isOnRequestedSide)
                {
                    continue;
                }
            }

            if (preference?.Taxiway is { } taxiway)
            {
                bool hasMatchingEdge = false;
                foreach (IGroundEdge edge in node.Edges)
                {
                    if (!edge.IsRunwayCenterline && edge.MatchesTaxiway(taxiway))
                    {
                        hasMatchingEdge = true;
                        break;
                    }
                }

                if (!hasMatchingEdge)
                {
                    continue;
                }
            }

            // Score by along-track distance + parking proximity bias
            double parkingBias = AverageNearestParkingDistanceNm(node, ParkingSampleCount) * ParkingProximityWeight;
            double score = alongTrack + parkingBias;
            if (score < bestAlongTrack)
            {
                bestAlongTrack = score;
                best = node;
            }
        }

        return best;
    }

    /// <summary>
    /// Find a GroundRunway where either end matches the given designator (e.g., "28L").
    /// GroundRunway.Name format: "10R/28L".
    /// </summary>
    public GroundRunway? FindGroundRunway(string designator)
    {
        foreach (GroundRunway rwy in Runways)
        {
            var id = RunwayIdentifier.Parse(rwy.Name);
            if (id.Contains(designator))
            {
                return rwy;
            }
        }

        return null;
    }

    /// <summary>
    /// Find the nearest taxiway node suitable as a runway exit, considering aircraft heading.
    /// Prefers exits that don't require turns greater than 90 degrees.
    /// When <paramref name="runwayDesignator"/> is provided, filters out exits that are closer
    /// to a different parallel runway's centerline.
    /// </summary>
    public GroundNode? FindNearestExit(double lat, double lon, TrueHeading runwayHeading, string? runwayDesignator, double maxSearchNm = 0.5)
    {
        GroundNode? best = null;
        double bestScore = double.MaxValue;
        GroundRunway? targetRunway = runwayDesignator is not null ? FindGroundRunway(runwayDesignator) : null;

        foreach (GroundNode node in Nodes.Values)
        {
            if (!IsValidExitCandidate(node, targetRunway))
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(new LatLon(lat, lon), node.Position);
            if (dist > maxSearchNm)
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(new LatLon(lat, lon), node.Position);
            double turnAngle = runwayHeading.AbsAngleTo(new TrueHeading(bearing));
            double parkingBias = AverageNearestParkingDistanceNm(node, ParkingSampleCount) * ParkingProximityWeight;
            double score = dist + (turnAngle > 90 ? 10.0 : 0.0) + parkingBias;

            if (score < bestScore)
            {
                bestScore = score;
                best = node;
            }
        }

        return best;
    }

    /// <summary>
    /// Find the nearest exit on the specified side of the runway heading.
    /// Falls back to FindNearestExit if no exits match the requested side.
    /// </summary>
    public GroundNode? FindExitBySide(
        double lat,
        double lon,
        TrueHeading runwayHeading,
        ExitSide side,
        string? runwayDesignator,
        double maxSearchNm = 0.5
    )
    {
        GroundNode? best = null;
        double bestScore = double.MaxValue;
        GroundRunway? targetRunway = runwayDesignator is not null ? FindGroundRunway(runwayDesignator) : null;

        foreach (GroundNode node in Nodes.Values)
        {
            if (!IsValidExitCandidate(node, targetRunway))
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(new LatLon(lat, lon), node.Position);
            if (dist > maxSearchNm)
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(new LatLon(lat, lon), node.Position);
            double relative = runwayHeading.SignedAngleTo(new TrueHeading(bearing));

            // Left = negative relative angle, Right = positive
            bool isOnRequestedSide = side == ExitSide.Left ? relative < 0 : relative > 0;
            if (!isOnRequestedSide)
            {
                continue;
            }

            double turnAngle = Math.Abs(relative);
            double parkingBias = AverageNearestParkingDistanceNm(node, ParkingSampleCount) * ParkingProximityWeight;
            double score = dist + (turnAngle > 90 ? 10.0 : 0.0) + parkingBias;

            if (score < bestScore)
            {
                bestScore = score;
                best = node;
            }
        }

        // Fall back to nearest exit if none found on the requested side
        return best ?? FindNearestExit(lat, lon, runwayHeading, runwayDesignator, maxSearchNm);
    }

    /// <summary>
    /// Find an exit node connected to the named taxiway.
    /// Uses a wider search radius since the taxiway might be further ahead.
    /// </summary>
    public GroundNode? FindExitByTaxiway(double lat, double lon, string taxiwayName, double maxSearchNm = 1.0)
    {
        GroundNode? best = null;
        double bestDist = double.MaxValue;

        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type is GroundNodeType.Parking or GroundNodeType.Helipad)
            {
                continue;
            }

            // Skip nodes that sit on the runway surface — they're not valid exit points
            if (HasRunwayCenterlineEdge(node))
            {
                continue;
            }

            double dist = GeoMath.DistanceNm(new LatLon(lat, lon), node.Position);
            if (dist > maxSearchNm)
            {
                continue;
            }

            // Only count straight GroundEdges, not GroundArcs. A node connected to the
            // requested taxiway only via fillet arcs (e.g. the curved entry from a RAMP
            // into T5B) is not a useful pushback target — the aircraft center would
            // stop on the curve instead of on the taxiway proper. Issue #162.
            bool hasMatchingEdge = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge is GroundEdge straight && !straight.IsRunwayCenterline && straight.MatchesTaxiway(taxiwayName))
                {
                    hasMatchingEdge = true;
                    break;
                }
            }

            if (!hasMatchingEdge)
            {
                continue;
            }

            if (dist < bestDist)
            {
                bestDist = dist;
                best = node;
            }
        }

        return best;
    }

    /// <summary>
    /// Get the heading along the named taxiway at the given node, choosing the
    /// direction closest to <paramref name="preferredBearing"/>. When every edge of the taxiway at the node
    /// points away from the preference (the node is the taxiway's end), the taxiway's line extended past the
    /// end is the answer: an aircraft lined up there can face either way along the line.
    /// Returns null if no matching taxiway edge exists at the node.
    /// </summary>
    public static double? GetEdgeBearingForTaxiway(GroundNode node, string taxiwayName, double preferredBearing)
    {
        if (GetNearestEdgeBearingForTaxiway(node, taxiwayName, preferredBearing) is not { } bearing)
        {
            return null;
        }

        if (GeoMath.AbsBearingDifference(bearing, preferredBearing) < 90.0)
        {
            return bearing;
        }

        return new TrueHeading(bearing + 180.0).Degrees;
    }

    private static double? GetNearestEdgeBearingForTaxiway(GroundNode node, string taxiwayName, double preferredBearing)
    {
        double? bestBearing = null;
        double bestDiff = double.MaxValue;

        foreach (IGroundEdge edge in node.Edges)
        {
            // Skip arcs — only straight GroundEdges define a meaningful taxiway bearing.
            // An arc's chord bearing is not the taxiway's direction. Issue #162.
            if (edge is not GroundEdge straight)
            {
                continue;
            }

            if (straight.IsRunwayCenterline)
            {
                continue;
            }

            if (!straight.MatchesTaxiway(taxiwayName))
            {
                continue;
            }

            GroundNode otherNode = straight.OtherNode(node);

            double bearing = GeoMath.BearingTo(node.Position, otherNode.Position);
            double diff = GeoMath.AbsBearingDifference(bearing, preferredBearing);

            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestBearing = bearing;
            }
        }

        return bestBearing;
    }

    /// <summary>
    /// Computes the outbound heading of a ramp spot — the direction along its sub-lane toward the parent
    /// movement-area taxiway (away from the ramp interior). A departure pushed onto a spot faces this way,
    /// ready to taxi out. Of the spot's two sub-lane neighbours, the outbound one reaches a movement-area
    /// taxiway (an edge naming a taxiway that is not the sub-lane, not RAMP, and not a runway) in the fewest
    /// hops; the other dead-ends in the ramp. Returns false if neither side reaches a movement area.
    /// Used by <c>PUSH $spot</c> (see docs/ground/pushback.md).
    /// </summary>
    public static bool TryGetSpotOutboundHeading(GroundNode spot, out double bearing)
    {
        (double Bearing, string Taxiway)? outbound = FindSpotOutbound(spot);
        bearing = outbound?.Bearing ?? 0;
        return outbound is not null;
    }

    /// <summary>
    /// The movement-area taxiway a ramp spot's outbound side leads to — the taxiway whose first reachable edge decides
    /// <see cref="TryGetSpotOutboundHeading"/>: the nose-out spot faces toward it. Returns false, with an empty name, if
    /// neither side of the spot reaches a movement area.
    /// </summary>
    /// <param name="spot">The spot node.</param>
    /// <param name="taxiway">The taxiway's name, as its edge carries it.</param>
    /// <returns>Whether the spot has an outbound side.</returns>
    public static bool TryGetSpotOutboundTaxiway(GroundNode spot, out string taxiway)
    {
        (double Bearing, string Taxiway)? outbound = FindSpotOutbound(spot);
        taxiway = outbound?.Taxiway ?? string.Empty;
        return outbound is not null;
    }

    /// <summary>
    /// The outbound side of a ramp spot: the bearing to the sub-lane neighbour that reaches a movement-area taxiway in
    /// the fewest hops, and that taxiway's name; null when neither side reaches one.
    /// </summary>
    private static (double Bearing, string Taxiway)? FindSpotOutbound(GroundNode spot)
    {
        var subLaneNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (IGroundEdge edge in spot.Edges)
        {
            if (edge is GroundEdge straight && !straight.IsRunwayCenterline && !straight.IsRamp)
            {
                subLaneNames.Add(straight.TaxiwayName);
            }
        }

        (double Bearing, string Taxiway)? best = null;
        int bestHops = int.MaxValue;
        foreach (IGroundEdge edge in spot.Edges)
        {
            if (edge is not GroundEdge first || first.IsRunwayCenterline || first.IsRamp)
            {
                continue;
            }

            if ((HopsToMovementArea(first.OtherNode(spot), spot, subLaneNames) is { } reached) && (reached.Hops < bestHops))
            {
                bestHops = reached.Hops;
                best = (GeoMath.BearingTo(spot.Position, first.OtherNode(spot).Position), reached.Taxiway);
            }
        }

        return best;
    }

    private const int SpotOutboundMaxHops = 8;

    /// <summary>
    /// BFS from <paramref name="start"/> (never crossing back through <paramref name="blocked"/>, the spot)
    /// along non-runway edges; returns the hop count at which an edge naming a movement-area taxiway is
    /// first seen (not a sub-lane name, not RAMP) with that taxiway's name, or null if none within
    /// <see cref="SpotOutboundMaxHops"/>.
    /// </summary>
    private static (int Hops, string Taxiway)? HopsToMovementArea(GroundNode start, GroundNode blocked, HashSet<string> subLaneNames)
    {
        var visited = new HashSet<int> { blocked.Id, start.Id };
        var frontier = new Queue<(GroundNode Node, int Depth)>();
        frontier.Enqueue((start, 0));

        while (frontier.Count > 0)
        {
            (GroundNode? node, int depth) = frontier.Dequeue();
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.IsRunwayCenterline)
                {
                    continue;
                }
                if (MovementAreaTaxiwayName(edge, subLaneNames) is { } taxiway)
                {
                    return (depth, taxiway);
                }
                if (depth + 1 > SpotOutboundMaxHops)
                {
                    continue;
                }
                GroundNode other = edge.OtherNode(node);
                if (visited.Add(other.Id))
                {
                    frontier.Enqueue((other, depth + 1));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The movement-area taxiway the edge names — a taxiway that is neither one of the spot's sub-lane names, nor RAMP
    /// (nonmovement), nor a runway — or null when it names none.
    /// </summary>
    private static string? MovementAreaTaxiwayName(IGroundEdge edge, HashSet<string> subLaneNames)
    {
        if (edge.IsRunwayCenterline)
        {
            return null;
        }

        string[] names = edge is GroundArc arc ? arc.TaxiwayNames : [((GroundEdge)edge).TaxiwayName];
        foreach (string name in names)
        {
            if (string.Equals(name, "RAMP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (subLaneNames.Contains(name))
            {
                continue;
            }
            return name;
        }

        return null;
    }

    /// <summary>
    /// Get all hold-short nodes for a specific runway, leaving out the runway-edge bars (<see cref="GroundNode.EdgeOfRunway"/>):
    /// the destination, lineup, exit-ahead and nearest pickers never pick one, since no route through them names a runway.
    /// </summary>
    public List<GroundNode> GetRunwayHoldShortNodes(string runwayId) => GetRunwayHoldShortNodes(runwayId, []);

    /// <summary>
    /// Get all hold-short nodes for a specific runway, a runway-edge bar only when the runway it is painted on is one of
    /// <paramref name="namedRunways"/>, the runways the route names (<see cref="IsUsableEdgeBar"/>).
    /// </summary>
    public List<GroundNode> GetRunwayHoldShortNodes(string runwayId, IReadOnlyCollection<RunwayIdentifier> namedRunways)
    {
        var result = new List<GroundNode>();
        foreach (GroundNode node in Nodes.Values)
        {
            if (
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId is { } id)
                && id.Contains(runwayId)
                && IsUsableEdgeBar(node, namedRunways)
            )
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <summary>
    /// Find the next node along the taxiway past the exit intersection, so the
    /// aircraft can roll clear of the runway surface. Follows the non-runway edge
    /// whose heading is closest to the aircraft's exit bearing.
    /// </summary>
    public static GroundNode? FindClearNode(GroundNode exitNode, string taxiwayName, TrueHeading runwayHeading)
    {
        GroundNode? best = null;
        double bestDiff = double.MaxValue;

        foreach (IGroundEdge edge in exitNode.Edges)
        {
            if (edge.IsRunwayCenterline)
            {
                continue;
            }

            if (!edge.MatchesTaxiway(taxiwayName))
            {
                continue;
            }

            GroundNode otherNode = edge.OtherNode(exitNode);

            // Prefer the direction that doesn't require turning back toward the runway
            double bearing = GeoMath.BearingTo(exitNode.Position, otherNode.Position);
            double diff = runwayHeading.AbsAngleTo(new TrueHeading(bearing));

            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = otherNode;
            }
        }

        return best;
    }

    /// <summary>
    /// How far, in feet of path past the point where the exit's centerline crosses the runway edge, its direction still counts
    /// toward the exit angle; bends beyond never do.
    /// </summary>
    private const double TurnOffWindowPastEdgeFt = 50.0;

    /// <summary>How far, in feet of path, <see cref="ComputeExitAngle"/> searches back along the exit taxiway for the runway.</summary>
    private const double ExitChainSearchFt = 1500.0;

    /// <summary>
    /// Exit angle along the path the aircraft takes: <see cref="TurnOffAngle"/> over the path from where it leaves the
    /// runway centerline (the last node of its leading run of centerline edges) to the exit's first bar or where the path
    /// leaves the exit taxiway. Unlike <see cref="ComputeExitAngle"/>, which searches the graph from the bar, this follows the
    /// direction the aircraft actually travels — a hold-short reached by doubling back through a reverse corner scores as the
    /// back-exit it is (~140°). Null when that stretch has fewer than two nodes, when the path does not start on a runway
    /// centerline, or when its runway is not in the layout.
    /// </summary>
    public double? ComputePathExitAngle(IReadOnlyList<GroundNode> path, string exitTaxiway, TrueHeading runwayHeading)
    {
        if (path.Count < 2)
        {
            return null;
        }

        // The exit is the branch taxiway up to its first bar or to where the path leaves it; a path continued onto a
        // joining taxiway from the branch's end keeps the branch's angle, not the joining taxiway's.
        int endIndex = 1;
        while (
            (endIndex < path.Count - 1)
            && (path[endIndex].Type != GroundNodeType.RunwayHoldShort)
            && StepMatchesTaxiway(path[endIndex], path[endIndex + 1], exitTaxiway)
        )
        {
            endIndex++;
        }

        int startIndex = 0;
        while ((startIndex < endIndex) && (EdgeBetween(path[startIndex], path[startIndex + 1]) is { IsRunwayCenterline: true }))
        {
            startIndex++;
        }

        if ((startIndex >= endIndex) || !HasRunwayCenterlineEdge(path[startIndex]))
        {
            return null;
        }

        var chain = new List<GroundNode>(endIndex - startIndex + 1);
        for (int i = startIndex; i <= endIndex; i++)
        {
            chain.Add(path[i]);
        }

        // The runway the path rolled along names the width, not whichever runway's centreline a crossing node lists first.
        GroundRunway? runway =
            ((startIndex > 0) && (EdgeBetween(path[startIndex - 1], path[startIndex]) is { IsRunwayCenterline: true } leading))
                ? RunwayOwning(leading, path[startIndex])
                : RunwayOfCenterlineNode(path[startIndex]);
        return (runway is null) ? null : TurnOffAngle(chain, runwayHeading, runway);
    }

    private static bool StepMatchesTaxiway(GroundNode from, GroundNode to, string taxiway) =>
        from.Edges.Any(e => (e.OtherNode(from).Id == to.Id) && e.MatchesTaxiway(taxiway));

    /// <summary>
    /// An exit's angle from the runway heading over <paramref name="chain"/>, the exit's nodes ordered from the runway
    /// centerline node outward to its bar: the largest angle of the exit centerline's direction to the runway heading, from
    /// the centerline until the exit has crossed the runway edge (cross-track from the centerline node, along the runway
    /// heading, of half the runway's width) and run <see cref="TurnOffWindowPastEdgeFt"/> further along the path, or until the
    /// bar if that comes first. A straight hop's direction is its bearing; an arc's tangent turns monotonically, so its two end
    /// tangents bound it. Every hop starting before the window ends counts; bends beyond never do. A node pair with no edge
    /// between them counts as one straight hop. The runway is the layout's runway whose centerline edge the first node
    /// carries. Null when the chain has fewer than two nodes or no layout runway owns that edge.
    /// </summary>
    internal double? TurnOffAngle(IReadOnlyList<GroundNode> chain, TrueHeading runwayHeading) =>
        ((chain.Count >= 2) && (RunwayOfCenterlineNode(chain[0]) is { } runway)) ? TurnOffAngle(chain, runwayHeading, runway) : null;

    /// <summary><see cref="TurnOffAngle(IReadOnlyList{GroundNode}, TrueHeading)"/> measured on <paramref name="runway"/>'s width.</summary>
    private static double TurnOffAngle(IReadOnlyList<GroundNode> chain, TrueHeading runwayHeading, GroundRunway runway)
    {
        double halfWidthFt = runway.WidthFt / 2.0;
        double maxAngle = 0.0;
        double pathFt = 0.0;
        double? windowEndFt = null;
        for (int i = 0; (i < chain.Count - 1) && ((windowEndFt is null) || (pathFt < windowEndFt.Value)); i++)
        {
            GroundNode from = chain[i];
            GroundNode to = chain[i + 1];
            IGroundEdge? edge = EdgeBetween(from, to);
            maxAngle = Math.Max(maxAngle, HopMaxAngle(from, to, edge, runwayHeading));
            double hopFt = (edge?.DistanceNm ?? GeoMath.DistanceNm(from.Position, to.Position)) * GeoMath.FeetPerNm;
            if ((windowEndFt is null) && (EdgeCrossingFraction(chain[0], from, to, runwayHeading, halfWidthFt) is { } fraction))
            {
                windowEndFt = pathFt + (fraction * hopFt) + TurnOffWindowPastEdgeFt;
            }

            pathFt += hopFt;
        }

        return maxAngle;
    }

    /// <summary>
    /// The layout runway owning a centerline edge of <paramref name="centerlineNode"/>, matched by either end's designator;
    /// null (with a warning, once per node) when none does.
    /// </summary>
    private GroundRunway? RunwayOfCenterlineNode(GroundNode centerlineNode) =>
        (centerlineNode.Edges.FirstOrDefault(e => e.IsRunwayCenterline) is { } centerline) ? RunwayOwning(centerline, centerlineNode) : null;

    /// <summary>
    /// The layout runway owning <paramref name="centerline"/>, a centerline edge at <paramref name="node"/>, matched by either
    /// end's designator; null when none does, with a warning the first time a node of this airport asks.
    /// </summary>
    private GroundRunway? RunwayOwning(IGroundEdge centerline, GroundNode node)
    {
        GroundRunway? runway = Runways.FirstOrDefault(r => centerline.MatchesRunway(r.Id.End1) || centerline.MatchesRunway(r.Id.End2));
        if ((runway is null) && UnownedCenterlineWarned.TryAdd((AirportId, node.Id), 0))
        {
            Log.NoLayoutRunwayOwnsCenterlineEdge(centerline.TaxiwayName, node.Id);
        }

        return runway;
    }

    /// <summary>The airport and node ids <see cref="RunwayOwning"/> has already warned about.</summary>
    private static readonly ConcurrentDictionary<(string AirportId, int NodeId), byte> UnownedCenterlineWarned = new();

    /// <summary>The largest angle to <paramref name="runwayHeading"/> of the hop's direction: its bearing, or an arc's two end tangents.</summary>
    private static double HopMaxAngle(GroundNode from, GroundNode to, IGroundEdge? edge, TrueHeading runwayHeading)
    {
        if (edge is GroundArc arc)
        {
            double leaving = runwayHeading.AbsAngleTo(new TrueHeading(arc.TangentBearingAt(from, from)));
            double arriving = runwayHeading.AbsAngleTo(new TrueHeading(arc.TangentBearingAt(to, from)));
            return Math.Max(leaving, arriving);
        }

        return runwayHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(from.Position, to.Position)));
    }

    /// <summary>
    /// The fraction of the hop at which the cross-track from <paramref name="origin"/> (along <paramref name="runwayHeading"/>)
    /// first reaches <paramref name="halfWidthFt"/>, interpolated linearly between the hop's ends; null when the hop ends inside it.
    /// </summary>
    private static double? EdgeCrossingFraction(GroundNode origin, GroundNode from, GroundNode to, TrueHeading runwayHeading, double halfWidthFt)
    {
        double fromFt = CrossTrackFromNodeFt(origin, from, runwayHeading);
        double toFt = CrossTrackFromNodeFt(origin, to, runwayHeading);
        if (fromFt >= halfWidthFt)
        {
            return 0.0;
        }

        return (toFt >= halfWidthFt) ? (halfWidthFt - fromFt) / (toFt - fromFt) : null;
    }

    /// <summary>
    /// The perpendicular distance, in feet, of <paramref name="point"/> from the line through <paramref name="origin"/> along
    /// <paramref name="heading"/>.
    /// </summary>
    private static double CrossTrackFromNodeFt(GroundNode origin, GroundNode point, TrueHeading heading)
    {
        double distanceFt = GeoMath.DistanceNm(origin.Position, point.Position) * GeoMath.FeetPerNm;
        double relativeDeg = heading.SignedAngleTo(new TrueHeading(GeoMath.BearingTo(origin.Position, point.Position)));
        return Math.Abs(distanceFt * Math.Sin(relativeDeg * Math.PI / 180.0));
    }

    /// <summary>
    /// The edge joining two nodes, preferring the arc when both a preserved straight shortcut and a corner arc join the pair —
    /// the arc's tangent is the real traversal direction; the chord would understate a reverse corner's sweep. Null when none.
    /// </summary>
    private static IGroundEdge? EdgeBetween(GroundNode from, GroundNode to) =>
        from.Edges.FirstOrDefault(e => (e is GroundArc) && (e.OtherNode(from).Id == to.Id))
        ?? from.Edges.FirstOrDefault(e => e.OtherNode(from).Id == to.Id);

    /// <summary>
    /// The angle between the runway heading and the exit taxiway at <paramref name="exitNode"/> (0 = aligned with the runway,
    /// 90 = perpendicular): <see cref="TurnOffAngle"/> over the exit's chain from the runway centerline to the node, found
    /// by <see cref="ChainFromRunway"/>, measured on <see cref="ExitChainRunway"/>'s width. With no such chain, or no layout
    /// runway owning its centerline node, the smallest angle of the node's taxiway edges leading away from the runway. Null if
    /// no taxiway edge heading can be determined.
    /// </summary>
    public double? ComputeExitAngle(GroundNode exitNode, string taxiwayName, TrueHeading runwayHeading) =>
        (ChainFromRunway(exitNode, taxiwayName, runwayHeading) is { Count: >= 2 } chain) && (ExitChainRunway(chain[0], exitNode) is { } runway)
            ? TurnOffAngle(chain, runwayHeading, runway)
            : SmallestOutwardEdgeAngle(exitNode, taxiwayName, runwayHeading);

    /// <summary>
    /// The layout runway an exit chain from <paramref name="centerlineNode"/> is measured on: the one owning the centerline
    /// edge there of the runway <paramref name="exitNode"/> protects (the match <see cref="IsOwnRunwayNode"/> ranks first),
    /// else, for a node that protects none or a chain ending on another runway, <see cref="RunwayOfCenterlineNode"/>'s.
    /// </summary>
    private GroundRunway? ExitChainRunway(GroundNode centerlineNode, GroundNode exitNode) =>
        (exitNode.RunwayId is { } runwayId)
        && (
            centerlineNode.Edges.FirstOrDefault(e => e.IsRunwayCenterline && (e.MatchesRunway(runwayId.End1) || e.MatchesRunway(runwayId.End2))) is
            { } own
        )
            ? RunwayOwning(own, centerlineNode)
            : RunwayOfCenterlineNode(centerlineNode);

    /// <summary>
    /// The exit's nodes from the runway centerline to <paramref name="exitNode"/>, ordered runway first: of the shortest paths,
    /// in feet, from the node over non-centerline edges of <paramref name="taxiwayName"/> (a junction arc matches by any of its
    /// names) to each node carrying a runway centerline edge within <see cref="ExitChainSearchFt"/> of path, the one ending on
    /// the centerline of the runway the bar protects (every runway, for a node that protects none), then leaving the centerline
    /// forward along <paramref name="runwayHeading"/> before across it before back up it (<see cref="LeavingClass"/>), then the
    /// shortest. A reversed fillet built for the other landing direction is ranked last, never dropped, so a bar reachable only
    /// by doubling back reads as the back exit it is. Equal lengths break toward the lower node id (<see cref="ChainReach"/>), so
    /// the chain does not depend on the order the layout lists a node's edges in. Null when the node itself carries a centerline
    /// edge or the search finds none.
    /// </summary>
    private static List<GroundNode>? ChainFromRunway(GroundNode exitNode, string taxiwayName, TrueHeading runwayHeading)
    {
        if (HasRunwayCenterlineEdge(exitNode))
        {
            return null;
        }

        var best = new Dictionary<int, ChainReach> { [exitNode.Id] = new ChainReach(0.0, exitNode.Id, exitNode.Id) };
        var cameFrom = new Dictionary<int, GroundNode>();
        var settled = new HashSet<int>();
        var queue = new PriorityQueue<GroundNode, ChainReach>();
        queue.Enqueue(exitNode, best[exitNode.Id]);
        List<GroundNode>? bestChain = null;
        (int OtherRunway, int Leaving) bestRank = (int.MaxValue, int.MaxValue);
        while (queue.TryDequeue(out GroundNode? node, out ChainReach reached))
        {
            if (!settled.Add(node.Id))
            {
                continue;
            }

            if ((node.Id != exitNode.Id) && HasRunwayCenterlineEdge(node))
            {
                // Nodes settle shortest first, so the first chain of each rank is that rank's shortest.
                (int OtherRunway, int Leaving) rank = (IsOwnRunwayNode(node, exitNode) ? 0 : 1, LeavingClass(node, cameFrom[node.Id], runwayHeading));
                if (rank.CompareTo(bestRank) < 0)
                {
                    bestRank = rank;
                    bestChain = UnwindToExitNode(node, cameFrom);
                }

                continue;
            }

            foreach (IGroundEdge edge in node.Edges)
            {
                GroundNode next = edge.OtherNode(node);
                var nextReach = new ChainReach(reached.PathFt + (edge.DistanceNm * GeoMath.FeetPerNm), next.Id, node.Id);
                if (
                    edge.IsRunwayCenterline
                    || !edge.MatchesTaxiway(taxiwayName)
                    || settled.Contains(next.Id)
                    || (nextReach.PathFt > ExitChainSearchFt)
                )
                {
                    continue;
                }

                if (best.TryGetValue(next.Id, out ChainReach known) && (nextReach.CompareTo(known) >= 0))
                {
                    continue;
                }

                best[next.Id] = nextReach;
                cameFrom[next.Id] = node;
                queue.Enqueue(next, nextReach);
            }
        }

        return bestChain;
    }

    /// <summary>
    /// The angle, in degrees, from the runway heading within which an exit chain's first hop off the centerline runs forward
    /// along the runway, and within which of the reciprocal it runs back up it.
    /// </summary>
    private const double ExitChainMinOffCenterlineDeg = 20.0;

    /// <summary>The angle from the runway heading beyond which an exit chain's first hop off the centerline runs back up the runway.</summary>
    private const double ExitChainReversedDeg = 180.0 - ExitChainMinOffCenterlineDeg;

    /// <summary>
    /// Whether <paramref name="centerlineNode"/> lies on the centerline of the runway <paramref name="exitNode"/> protects; every
    /// centerline node counts when the exit node protects no runway.
    /// </summary>
    private static bool IsOwnRunwayNode(GroundNode centerlineNode, GroundNode exitNode) =>
        (exitNode.RunwayId is not { } runwayId)
        || centerlineNode.Edges.Any(e => e.IsRunwayCenterline && (e.MatchesRunway(runwayId.End1) || e.MatchesRunway(runwayId.End2)));

    /// <summary>
    /// How an exit chain's first hop, from <paramref name="centerlineNode"/> to <paramref name="next"/>, leaves the centerline
    /// against <paramref name="runwayHeading"/>: 0 forward (within <see cref="ExitChainMinOffCenterlineDeg"/> of the heading),
    /// 2 back up the runway (beyond <see cref="ExitChainReversedDeg"/>), 1 across it. An arc's direction is its tangent at the
    /// centerline node, a straight hop's its bearing.
    /// </summary>
    private static int LeavingClass(GroundNode centerlineNode, GroundNode next, TrueHeading runwayHeading)
    {
        double bearing =
            (EdgeBetween(centerlineNode, next) is GroundArc arc)
                ? arc.TangentBearingAt(centerlineNode, centerlineNode)
                : GeoMath.BearingTo(centerlineNode.Position, next.Position);
        double leavingDeg = runwayHeading.AbsAngleTo(new TrueHeading(bearing));
        if (leavingDeg < ExitChainMinOffCenterlineDeg)
        {
            return 0;
        }

        return (leavingDeg > ExitChainReversedDeg) ? 2 : 1;
    }

    /// <summary>
    /// How <see cref="ChainFromRunway"/> reached a node: shortest path first, then the lower node id, then from the lower node
    /// id, so the search's order does not depend on the order the layout lists a node's edges in.
    /// </summary>
    private readonly record struct ChainReach(double PathFt, int NodeId, int FromNodeId) : IComparable<ChainReach>
    {
        public int CompareTo(ChainReach other)
        {
            int byPath = PathFt.CompareTo(other.PathFt);
            if (byPath != 0)
            {
                return byPath;
            }

            int byNode = NodeId.CompareTo(other.NodeId);
            return (byNode != 0) ? byNode : FromNodeId.CompareTo(other.FromNodeId);
        }
    }

    /// <summary>The search's path from <paramref name="runwayNode"/> back to the node it started from, in that order.</summary>
    private static List<GroundNode> UnwindToExitNode(GroundNode runwayNode, Dictionary<int, GroundNode> cameFrom)
    {
        List<GroundNode> chain = [runwayNode];
        while (cameFrom.TryGetValue(chain[^1].Id, out GroundNode? previous))
        {
            chain.Add(previous);
        }

        return chain;
    }

    /// <summary>The smallest angle from the runway heading of <paramref name="exitNode"/>'s taxiway edges leading away from the runway.</summary>
    private static double? SmallestOutwardEdgeAngle(GroundNode exitNode, string taxiwayName, TrueHeading runwayHeading)
    {
        // Find the edge that leads AWAY from the runway (neighbor is not on the
        // centerline) and return its angle from the runway heading. This is the
        // actual exit direction — a high-speed exit has a small angle (~30°), a
        // standard exit has a larger angle (~90°).
        double? bestAngle = null;

        foreach (IGroundEdge edge in exitNode.Edges)
        {
            if (edge.IsRunwayCenterline)
            {
                continue;
            }

            if (!edge.MatchesTaxiway(taxiwayName))
            {
                continue;
            }

            GroundNode otherNode = edge.OtherNode(exitNode);

            // Skip edges going toward the runway centerline — we want the away direction
            if (HasRunwayCenterlineEdge(otherNode))
            {
                continue;
            }

            double bearing = GeoMath.BearingTo(exitNode.Position, otherNode.Position);
            double angle = runwayHeading.AbsAngleTo(new TrueHeading(bearing));

            if (bestAngle is null || angle < bestAngle.Value)
            {
                bestAngle = angle;
            }
        }

        return bestAngle;
    }

    /// <summary>
    /// Returns the preferred exit side for a runway, reading any per-end sidecar override from the
    /// global <see cref="NavigationDatabase"/>. See the explicit-catalog overload for the priority order.
    /// </summary>
    public ExitSide? InferPreferredExitSide(string runwayDesignator, TrueHeading runwayHeading) =>
        InferPreferredExitSide(runwayDesignator, runwayHeading, NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty);

    /// <summary>
    /// Returns the preferred exit side for a runway. Priority:
    /// 1. Sidecar <c>exitDirections</c> override for this end (<see cref="AirportSidecarCatalog.GetExitDirection"/>)
    /// 2. Airport-authored GeoJSON "turnoff" (<see cref="GroundRunway.TurnoffForEnd"/>)
    /// 3. High-speed exits (≤45°), validated by parking proximity
    /// 4. Parking proximity
    /// 5. Parallel runway HS inheritance (for runways with no HS exits)
    /// Returns null if no preference can be determined.
    /// </summary>
    public ExitSide? InferPreferredExitSide(string runwayDesignator, TrueHeading runwayHeading, AirportSidecarCatalog sidecars)
    {
        // The sidecar override is authored per end, so it beats the GeoJSON turnoff — whose
        // reciprocal-end value is only derived by flipping the first-named end's side.
        if (sidecars.GetExitDirection(AirportId, runwayDesignator) is { } overridden)
        {
            return overridden;
        }

        // Authored data wins: when the airport file specifies a side for this end, trust it over inference.
        if (FindRunway(runwayDesignator)?.TurnoffForEnd(runwayDesignator) is { } authored)
        {
            return authored;
        }

        // Enumerate all exits on both sides
        List<(int HoldShortId, ExitSide Side, bool IsHighSpeed)> exits = EnumerateExitsBothSides(runwayDesignator, runwayHeading);
        if (exits.Count == 0)
        {
            return null;
        }

        int hsLeft = exits.Count(e => e.IsHighSpeed && (e.Side == ExitSide.Left));
        int hsRight = exits.Count(e => e.IsHighSpeed && (e.Side == ExitSide.Right));

        // Parking proximity per side: average distance from hold-shorts to nearest parking
        double avgParkLeft = AvgParkingDistForSide(exits.Where(e => e.Side == ExitSide.Left));
        double avgParkRight = AvgParkingDistForSide(exits.Where(e => e.Side == ExitSide.Right));

        ExitSide? hsSide =
            (hsLeft > hsRight) ? ExitSide.Left
            : (hsRight > hsLeft) ? ExitSide.Right
            : null;
        ExitSide? parkingSide =
            (avgParkLeft < avgParkRight) ? ExitSide.Left
            : (avgParkRight < avgParkLeft) ? ExitSide.Right
            : null;

        if (hsSide is not null)
        {
            // HS exits are a strong signal, but if parking proximity favors the
            // other side, the HS exit leads to a dead end (e.g., OAK 28R J exits
            // left toward 28L with no parking). Override with parking side.
            return (parkingSide is not null) && (parkingSide != hsSide) ? parkingSide : hsSide;
        }

        // Parking proximity is the strongest non-HS signal — airports are designed
        // so exit taxiways lead toward the terminal/ramp area. Only fall back to
        // parallel-runway HS inference when parking proximity is inconclusive.
        if (parkingSide is not null)
        {
            return parkingSide;
        }

        ExitSide? parallelHsSide = FindParallelRunwayHsSide(runwayDesignator, runwayHeading);
        if (parallelHsSide is not null)
        {
            return parallelHsSide;
        }

        return null;
    }

    /// <summary>
    /// Enumerate all exits for a runway, searching both sides per taxiway.
    /// </summary>
    private List<(int HoldShortId, ExitSide Side, bool IsHighSpeed)> EnumerateExitsBothSides(string designator, TrueHeading rwyHeading)
    {
        var exits = new List<(int HoldShortId, ExitSide Side, bool IsHighSpeed)>();
        var seen = new HashSet<(string Taxiway, int HoldShortId)>();

        foreach (GroundNode node in Nodes.Values)
        {
            bool isCenterline = node.Edges.Any(e => e.MatchesRunway(designator));
            if (!isCenterline)
            {
                continue;
            }

            var searched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.IsRunwayCenterline)
                {
                    continue;
                }

                if (!searched.Add(edge.TaxiwayName))
                {
                    continue;
                }

                ExitSide[] sides = [ExitSide.Left, ExitSide.Right];
                foreach (ExitSide side in sides)
                {
                    var pref = new ExitPreference { Taxiway = edge.TaxiwayName, Side = side };
                    (GroundNode Node, string Taxiway, List<GroundNode> Path, ExitSide Side)? result = FindAdjacentHoldShortForListing(
                        node,
                        designator,
                        rwyHeading,
                        pref
                    );
                    if (result is null)
                    {
                        continue;
                    }

                    // FindAdjacentHoldShort falls back to off-side when no on-side match
                    // exists. For enumeration we need strict side matching.
                    if (result.Value.Side != side)
                    {
                        continue;
                    }

                    // Dedupe on the exit taxiway and its bar: a branch continued onto a joining taxiway ends at that
                    // taxiway's bar and is still its own exit.
                    if (!seen.Add((result.Value.Taxiway, result.Value.Node.Id)))
                    {
                        continue;
                    }

                    double angle = MeasureExitAngle(result.Value.Path, result.Value.Node, result.Value.Taxiway, rwyHeading);
                    bool isHighSpeed = angle <= 45.0;
                    exits.Add((result.Value.Node.Id, side, isHighSpeed));
                }
            }
        }

        return exits;
    }

    /// <summary>
    /// Average distance from a side's hold-short nodes to their 3 nearest parking nodes.
    /// </summary>
    private double AvgParkingDistForSide(IEnumerable<(int HoldShortId, ExitSide Side, bool IsHighSpeed)> sideExits)
    {
        var holdShortIds = sideExits.Select(e => e.HoldShortId).Distinct().ToList();
        if (holdShortIds.Count == 0)
        {
            return double.MaxValue;
        }

        double totalAvg = 0;
        int counted = 0;
        foreach (int hsId in holdShortIds)
        {
            if (!Nodes.TryGetValue(hsId, out GroundNode? hsNode))
            {
                continue;
            }

            totalAvg += AverageNearestParkingDistanceNm(hsNode, ParkingSampleCount);
            counted++;
        }

        return counted > 0 ? totalAvg / counted : double.MaxValue;
    }

    /// <summary>
    /// Find a parallel runway (same heading ±10°) and return the side where its
    /// high-speed exits are. Used for traffic flow inheritance when this runway
    /// has no high-speed exits of its own.
    /// </summary>
    public ExitSide? FindParallelRunwayHsSide(string designator, TrueHeading runwayHeading)
    {
        foreach (GroundRunway rwy in Runways)
        {
            var id = RunwayIdentifier.Parse(rwy.Name);

            if (
                string.Equals(id.End1, designator, StringComparison.OrdinalIgnoreCase)
                || string.Equals(id.End2, designator, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            double rwBearing = GeoMath.BearingTo(rwy.Coordinates[0].Lat, rwy.Coordinates[0].Lon, rwy.Coordinates[^1].Lat, rwy.Coordinates[^1].Lon);
            double end1Heading = rwBearing;
            double end2Heading = (rwBearing + 180) % 360;

            double diff1 = Math.Abs(new TrueHeading(end1Heading).SignedAngleTo(runwayHeading));
            double diff2 = Math.Abs(new TrueHeading(end2Heading).SignedAngleTo(runwayHeading));

            string? parallelDesignator = null;
            double parallelBearing = 0;
            if (diff1 <= 10)
            {
                parallelDesignator = id.End1;
                parallelBearing = end1Heading;
            }
            else if (diff2 <= 10)
            {
                parallelDesignator = id.End2;
                parallelBearing = end2Heading;
            }

            if (parallelDesignator is null)
            {
                continue;
            }

            List<(int HoldShortId, ExitSide Side, bool IsHighSpeed)> parallelExits = EnumerateExitsBothSides(
                parallelDesignator,
                new TrueHeading(parallelBearing)
            );
            int pHsLeft = parallelExits.Count(e => e.IsHighSpeed && (e.Side == ExitSide.Left));
            int pHsRight = parallelExits.Count(e => e.IsHighSpeed && (e.Side == ExitSide.Right));

            if (pHsLeft > pHsRight)
            {
                return ExitSide.Left;
            }

            if (pHsRight > pHsLeft)
            {
                return ExitSide.Right;
            }
        }

        return null;
    }

    /// <summary>
    /// Number of nearest parking nodes to average when computing parking proximity bias.
    /// </summary>
    private const int ParkingSampleCount = 3;

    /// <summary>
    /// Weight applied to average parking distance when scoring exit candidates.
    /// Higher values make exits near parking more strongly preferred.
    /// </summary>
    private const double ParkingProximityWeight = 2.0;

    /// <summary>
    /// Score bonus (subtracted from score) for high-speed exits (≤45°) when no
    /// specific taxiway is requested. Ensures high-speed exits beat steeper exits
    /// at the same centerline node despite longer taxiway paths.
    /// </summary>
    private const double HighSpeedExitBonus = 0.15;

    /// <summary>
    /// Memoized results of the exit search's whole-layout scans and graph walks — each a pure function of the node set — for the node
    /// count they were built at: parking distances and the taxiways at a centerline node's cluster per node, and the centerline nodes
    /// and the taxiways an exits-ahead list judges per runway end. Every exit search on every rollout tick repeats them, and the
    /// exits-ahead list runs one per taxiway and side. Built once the layout is frozen; <see cref="RebuildAdjacencyLists"/> clears it,
    /// and a layout whose node set changes size starts afresh. Shared across threads: two threads filling the same entry compute the
    /// same value.
    /// </summary>
    private sealed record SearchMemo(
        int NodeCount,
        ConcurrentDictionary<(int NodeId, int Count), double> ParkingDistanceNm,
        ConcurrentDictionary<(bool AnyRunway, string Designator), GroundNode[]> CenterlineNodes,
        ConcurrentDictionary<GroundNode, IReadOnlySet<string>> ClusterSeedTaxiways,
        ConcurrentDictionary<string, IReadOnlyList<string>> ExitListTaxiways
    );

    private SearchMemo? _searchMemo;

    private SearchMemo CurrentSearchMemo()
    {
        SearchMemo? memo = Volatile.Read(ref _searchMemo);
        if ((memo is null) || (memo.NodeCount != Nodes.Count))
        {
            memo = new SearchMemo(Nodes.Count, new(), new(), new(ReferenceEqualityComparer.Instance), new(StringComparer.Ordinal));
            Volatile.Write(ref _searchMemo, memo);
        }

        return memo;
    }

    /// <summary>
    /// Whether the exit search holds a memo of this layout (<see cref="SearchMemo"/> or the last walk, <see cref="WalkStart"/>): false
    /// until a search builds one and after <see cref="RebuildAdjacencyLists"/> clears them. Read-only.
    /// </summary>
    public bool HoldsExitSearchMemo() => (Volatile.Read(ref _searchMemo) is not null) || (Volatile.Read(ref _lastWalkStart) is not null);

    /// <summary>
    /// The average distance from <paramref name="exitNode"/> to its <paramref name="count"/> nearest parking nodes
    /// (<see cref="ComputeAverageNearestParkingDistanceNm"/>), memoized per node.
    /// </summary>
    public double AverageNearestParkingDistanceNm(GroundNode exitNode, int count) =>
        CurrentSearchMemo()
            .ParkingDistanceNm.GetOrAdd(
                (exitNode.Id, count),
                static (key, state) => state.Layout.ComputeAverageNearestParkingDistanceNm(state.ExitNode, key.Count),
                (Layout: this, ExitNode: exitNode)
            );

    /// <summary>
    /// Compute the average distance from a node to the N nearest parking nodes.
    /// Returns 0 if there are no parking nodes in the layout.
    /// </summary>
    public double ComputeAverageNearestParkingDistanceNm(GroundNode exitNode, int count)
    {
        // Collect distances to all parking nodes, keep the N smallest
        Span<double> nearest = stackalloc double[count];
        nearest.Fill(double.MaxValue);

        bool anyParking = false;
        foreach (GroundNode node in Nodes.Values)
        {
            if (node.Type != GroundNodeType.Parking)
            {
                continue;
            }

            anyParking = true;
            double dist = GeoMath.DistanceNm(exitNode.Position, node.Position);

            // Insert into sorted top-N if smaller than the current largest
            if (dist < nearest[count - 1])
            {
                nearest[count - 1] = dist;
                // Bubble down to maintain sorted order
                for (int i = count - 2; i >= 0; i--)
                {
                    if (nearest[i] > nearest[i + 1])
                    {
                        (nearest[i], nearest[i + 1]) = (nearest[i + 1], nearest[i]);
                    }
                    else
                    {
                        break;
                    }
                }
            }
        }

        if (!anyParking)
        {
            return 0;
        }

        // Average only the slots that were filled (handles layouts with fewer than N parking nodes)
        double sum = 0;
        int filled = 0;
        for (int i = 0; i < count; i++)
        {
            if (nearest[i] < double.MaxValue)
            {
                sum += nearest[i];
                filled++;
            }
        }

        return filled > 0 ? sum / filled : 0;
    }

    /// <summary>
    /// Returns true if the node is closer to <paramref name="targetRunway"/>'s centerline
    /// than to any other runway's centerline. If there are no other runways, returns true.
    /// </summary>
    private bool IsCloserToRunway(GroundNode node, GroundRunway targetRunway)
    {
        double targetDist = MinDistanceToRunwayCenterline(node, targetRunway);

        foreach (GroundRunway rwy in Runways)
        {
            if (ReferenceEquals(rwy, targetRunway))
            {
                continue;
            }

            double otherDist = MinDistanceToRunwayCenterline(node, rwy);
            if (otherDist < targetDist)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Compute the minimum distance from a node to a runway's centerline polyline.
    /// Uses point-to-segment distances for each consecutive pair of coordinates.
    /// </summary>
    private static double MinDistanceToRunwayCenterline(GroundNode node, GroundRunway runway)
    {
        double minDist = double.MaxValue;
        List<(double Lat, double Lon)> coords = runway.Coordinates;

        for (int i = 0; i < coords.Count - 1; i++)
        {
            double dist = PointToSegmentDistanceNm(
                node.Position.Lat,
                node.Position.Lon,
                coords[i].Lat,
                coords[i].Lon,
                coords[i + 1].Lat,
                coords[i + 1].Lon
            );
            if (dist < minDist)
            {
                minDist = dist;
            }
        }

        // Fallback: if runway has only one coordinate, use point-to-point distance
        if (coords.Count == 1)
        {
            minDist = GeoMath.DistanceNm(node.Position, new LatLon(coords[0].Lat, coords[0].Lon));
        }

        return minDist;
    }

    /// <summary>
    /// Approximate distance from a point to a line segment on the Earth's surface.
    /// Projects the point onto the segment and returns the distance to the nearest point
    /// (endpoint or projected point).
    /// </summary>
    private static double PointToSegmentDistanceNm(double pLat, double pLon, double aLat, double aLon, double bLat, double bLon)
    {
        // Use a flat-earth approximation (valid for short distances like runway widths)
        double cosLat = Math.Cos(pLat * Math.PI / 180.0);
        double dx = (bLon - aLon) * cosLat;
        double dy = bLat - aLat;
        double px = (pLon - aLon) * cosLat;
        double py = pLat - aLat;

        double segLenSq = (dx * dx) + (dy * dy);
        if (segLenSq < 1e-20)
        {
            return GeoMath.DistanceNm(pLat, pLon, aLat, aLon);
        }

        double t = Math.Clamp(((px * dx) + (py * dy)) / segLenSq, 0.0, 1.0);
        double closestLat = aLat + (t * (bLat - aLat));
        double closestLon = aLon + (t * (bLon - aLon));

        return GeoMath.DistanceNm(pLat, pLon, closestLat, closestLon);
    }

    /// <summary>
    /// Returns true if the node is a valid runway exit candidate. Filters out:
    /// - Parking/Helipad nodes
    /// - Nodes on the runway centerline (with RWY edges)
    /// - Nodes with no taxiway edges
    /// - Nodes that are closer to a different parallel runway
    /// - Nodes within the runway surface width (intermediate routing vertices
    ///   from GeoJSON LineStrings that sit just off the centerline but aren't
    ///   real taxiway exit points)
    /// </summary>
    private bool IsValidExitCandidate(GroundNode node, GroundRunway? targetRunway)
    {
        if (node.Type is GroundNodeType.Parking or GroundNodeType.Helipad)
        {
            return false;
        }

        if (HasRunwayCenterlineEdge(node))
        {
            return false;
        }

        bool hasTaxiwayEdge = false;
        foreach (IGroundEdge edge in node.Edges)
        {
            if (!edge.IsRunwayCenterline)
            {
                hasTaxiwayEdge = true;
                break;
            }
        }

        if (!hasTaxiwayEdge)
        {
            return false;
        }

        if (targetRunway is not null && !IsCloserToRunway(node, targetRunway))
        {
            return false;
        }

        // Filter out nodes within the runway surface. These are intermediate
        // GeoJSON routing vertices that sit just off the centerline but aren't
        // real taxiway intersections where an aircraft can exit.
        if (targetRunway is not null)
        {
            double crossTrackNm = MinDistanceToRunwayCenterline(node, targetRunway);
            double runwayHalfWidthNm = (targetRunway.WidthFt / 2.0) / 6076.12;
            double minExitDistanceNm = runwayHalfWidthNm + (50.0 / 6076.12);
            if (crossTrackNm < minExitDistanceNm)
            {
                return false;
            }
        }

        return true;
    }

    internal static bool HasRunwayCenterlineEdge(GroundNode node)
    {
        foreach (IGroundEdge edge in node.Edges)
        {
            if (edge.IsRunwayCenterline)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The graph node a taxi from <paramref name="position"/>, facing <paramref name="heading"/>, starts at: the node of
    /// <see cref="PickTaxiStart"/>. Null when the layout has no node. FOLLOWG and the client's route previews start here, and
    /// TAXI at <see cref="PickTaxiStart"/>, each with the aircraft's <see cref="RunwayTaxiStart.Of(AircraftState)"/> rule.
    /// </summary>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="heading">Its nose heading.</param>
    /// <param name="traffic">The aircraft itself and the other aircraft on the ground the caller can see.</param>
    /// <param name="runwayStart">How a start on a runway centreline is treated (<see cref="RunwayTaxiStart"/>).</param>
    /// <returns>The start node, or null when the layout has no node.</returns>
    public GroundNode? FindTaxiStartNode(LatLon position, TrueHeading heading, TaxiStartTraffic traffic, RunwayTaxiStart runwayStart) =>
        PickTaxiStart(position, heading, traffic, runwayStart)?.Node;

    /// <summary>
    /// The graph node a taxi from <paramref name="position"/>, facing <paramref name="heading"/>, starts at, and the parked
    /// or held aircraft that still blocks it when no clear start was found.
    /// <para>
    /// In order: the parking node the aircraft stands at (<see cref="FindAtParkingStart"/>); on a taxiway's pavement, the
    /// end of the edge or fillet arc ahead (<see cref="FindPavementStart"/>); between two runway centreline nodes, unless
    /// <paramref name="runwayStart"/> keeps the rollout's start, the centreline node ahead (<see cref="FindRunwayCenterlineStart"/>);
    /// else the nearest non-parking node within
    /// <see cref="AlignedStartMaxDistFt"/> that is not behind the aircraft and has a taxi edge aligned with its heading
    /// (<see cref="FindNearestAlignedNode"/>), which keeps a post-pushback pose resting between nodes off the wrong branch
    /// (issue #161); else the absolute nearest node.
    /// </para>
    /// <para>
    /// A start reached by a free-space leg (the aligned node or the nearest node) never runs through a parked or held
    /// aircraft (<see cref="TaxiStartTraffic.RestingOthers"/>): when that start is an occupied stand's parking node,
    /// or its leg passes a parked aircraft or the stand it occupies (<see cref="RampLaneReposition.FindLegObstacle"/>), the
    /// taxi nodes within <see cref="OccupiedStandStartSearchFt"/> are tried instead — never a parking, helipad or runway
    /// node; ahead of the nose before behind it, a heading-aligned one first (<see cref="FallbackStartRank"/>); then nearest
    /// first — and the first whose leg is clear and crosses no runway centreline and no other taxi edge
    /// (<see cref="IsClearStartLeg"/>) is the start. When every one is ruled out the usual start stands with its blocker,
    /// and the conflict detector's yield badge names the aircraft it waits for.
    /// </para>
    /// <para>
    /// An aircraft occupies the stand it names only while it stands within <see cref="AtNodeToleranceFt"/> or half its length
    /// of that stand's parking node (<see cref="OccupiedStandOf"/>): one holding after pushback beside its stand leaves the
    /// stand empty, and is an obstacle only where it stands.
    /// </para>
    /// </summary>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="heading">Its nose heading.</param>
    /// <param name="traffic">The aircraft itself and the other aircraft on the ground the caller can see.</param>
    /// <param name="runwayStart">
    /// Whether an aircraft between two runway centreline nodes starts at the centreline node ahead
    /// (<see cref="FindRunwayCenterlineStart"/>), and which runway wins inside an intersection; a rollout keeps the
    /// nearest-node start it plans from (<see cref="RunwayTaxiStart"/>).
    /// </param>
    /// <returns>
    /// The start node, and the blocker the start was kept with ("stand 23, SWA2436", or a callsign) or null when nothing blocks
    /// it; null when the layout has no node.
    /// </returns>
    public (GroundNode Node, string? Blocker)? PickTaxiStart(
        LatLon position,
        TrueHeading heading,
        TaxiStartTraffic traffic,
        RunwayTaxiStart runwayStart
    )
    {
        using IEnumerator<(GroundNode Node, string? Blocker)> starts = TaxiStartCandidates(position, heading, traffic, runwayStart).GetEnumerator();
        return starts.MoveNext() ? starts.Current : null;
    }

    /// <summary>
    /// Every start <see cref="PickTaxiStart"/> may take, best first, its first element being <see cref="PickTaxiStart"/>'s pick:
    /// the on-surface start alone; or the usual start alone when nothing rules it out; or every fallback start nothing rules out,
    /// in rank order, then the usual start with its blocker last (<see cref="AvoidParkedTraffic"/>). Lazy, so a caller that
    /// stops at the first start that routes (<see cref="TaxiStartChooser.FirstRoutable"/>) ranks nothing past it. Empty when the
    /// layout has no node.
    /// </summary>
    /// <param name="position">Where the aircraft stands.</param>
    /// <param name="heading">Its nose heading.</param>
    /// <param name="traffic">The aircraft itself and the other aircraft on the ground the caller can see.</param>
    /// <param name="runwayStart">The runway centreline start rule (<see cref="RunwayTaxiStart"/>).</param>
    public IEnumerable<(GroundNode Node, string? Blocker)> TaxiStartCandidates(
        LatLon position,
        TrueHeading heading,
        TaxiStartTraffic traffic,
        RunwayTaxiStart runwayStart
    )
    {
        double atNodeNm = AtNodeToleranceFt / GeoMath.FeetPerNm;
        GroundNode? onSurfaceStart =
            FindAtParkingStart(position, atNodeNm)
            ?? FindPavementStart(position, heading, atNodeNm)
            ?? (runwayStart.FromCenterline ? FindRunwayCenterlineStart(position, heading, runwayStart.AssignedRunway) : null);
        if (onSurfaceStart is { } onSurface)
        {
            yield return (onSurface, null);
            yield break;
        }

        GroundNode? usual =
            FindNearestAlignedNode(position, heading, AlignedStartMaxDistFt / GeoMath.FeetPerNm, atNodeNm)
            ?? FindNearestTaxiStartNode(position, runwayStart);
        if (usual is null)
        {
            yield break;
        }

        foreach ((GroundNode Node, string? Blocker) start in AvoidParkedTraffic(usual, position, heading, traffic))
        {
            yield return start;
        }
    }

    /// <summary>
    /// How many clear fallback starts <see cref="TaxiStartCandidates"/> lists before the blocked usual start: a caller trying each
    /// in turn (<see cref="TaxiStartChooser.FirstRoutable"/>, which the deferred-TAXI preview runs every sub-tick) resolves at most
    /// this many plus one.
    /// </summary>
    private const int MaxFallbackStarts = 4;

    /// <summary>
    /// <paramref name="usual"/> alone, unless something rules it out (<see cref="StartBlocker"/>): then the first
    /// <see cref="MaxFallbackStarts"/> fallback starts (<see cref="FallbackStartCandidates"/>) that nothing rules out, in rank order,
    /// and last <paramref name="usual"/> with its blocker.
    /// </summary>
    private IEnumerable<(GroundNode Node, string? Blocker)> AvoidParkedTraffic(
        GroundNode usual,
        LatLon position,
        TrueHeading heading,
        TaxiStartTraffic traffic
    )
    {
        StartObstacles obstacles = StartObstaclesNear(position, traffic);
        if (StartBlocker(usual, position, traffic, obstacles) is not { } blocker)
        {
            yield return (usual, null);
            yield break;
        }

        List<IGroundEdge> taxiEdges = TaxiEdgesNear(position);
        int clearCount = 0;
        foreach (GroundNode candidate in FallbackStartCandidates(usual, position, heading))
        {
            if (clearCount == MaxFallbackStarts)
            {
                break;
            }

            if (IsClearStartLeg(position, candidate, taxiEdges) && (StartBlocker(candidate, position, traffic, obstacles) is null))
            {
                Log.TaxiStartNodeIsBlockedByStarting(traffic.Callsign, usual.Id, blocker, candidate.Id);
                clearCount++;
                yield return (candidate, null);
            }
        }

        if ((clearCount == 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.TaxiStartNodeIsBlockedByAnd(traffic.Callsign, usual.Id, blocker, OccupiedStandStartSearchFt);
        }

        yield return (usual, blocker);
    }

    /// <summary>
    /// The parked or held aircraft a free-space start leg is checked against, each naming a stand only while it occupies it
    /// (<see cref="OccupiedStandOf"/>), and the aircraft occupying each stand, by the stand's parking node id.
    /// </summary>
    private sealed record StartObstacles(List<NeighbourCandidate> Aircraft, Dictionary<int, NeighbourCandidate> OccupiedStands);

    /// <summary>
    /// The parked or held aircraft near enough to <paramref name="position"/> to rule out a start: within
    /// <see cref="OccupiedStandStartSearchFt"/> plus the leg's clearance (<see cref="RampLaneReposition.FindLegObstacle"/>)
    /// and the reach of the stand it occupies. Each stand is resolved once.
    /// </summary>
    private StartObstacles StartObstaclesNear(LatLon position, TaxiStartTraffic traffic)
    {
        double ownHalfSpanFt = AircraftFootprint.ResolveWingspanFt(traffic.AircraftType) / 2.0;
        var aircraft = new List<NeighbourCandidate>();
        var occupiedStands = new Dictionary<int, NeighbourCandidate>();
        foreach (NeighbourCandidate other in traffic.RestingOthers())
        {
            double reachFt =
                OccupiedStandStartSearchFt
                + ownHalfSpanFt
                + (AircraftFootprint.ResolveWingspanFt(other.AircraftType) / 2.0)
                + GroundOutlineSweep.WingtipBufferFt
                + StandToleranceFt(other);
            if ((GeoMath.DistanceNm(position, other.Position) * GeoMath.FeetPerNm) > reachFt)
            {
                continue;
            }

            GroundNode? stand = OccupiedStandOf(other);
            NeighbourCandidate obstacle = (stand is null) ? other with { StandName = null } : other;
            aircraft.Add(obstacle);
            if (stand is not null)
            {
                occupiedStands.TryAdd(stand.Id, obstacle);
            }
        }

        return new StartObstacles(aircraft, occupiedStands);
    }

    /// <summary>
    /// How far from its stand's parking node an aircraft still occupies the stand, feet: <see cref="AtNodeToleranceFt"/> or
    /// half its length, whichever is more.
    /// </summary>
    private static double StandToleranceFt(NeighbourCandidate aircraft) =>
        Math.Max(AtNodeToleranceFt, AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0);

    /// <summary>
    /// The parking node of the stand <paramref name="aircraft"/> names, while it stands within <see cref="StandToleranceFt"/>
    /// of it; null when it names none or stands away from it (pushed back beside it, say).
    /// </summary>
    private GroundNode? OccupiedStandOf(NeighbourCandidate aircraft)
    {
        if ((aircraft.StandName is not { } name) || (FindParkingByName(name) is not { } stand))
        {
            return null;
        }

        return ((GeoMath.DistanceNm(aircraft.Position, stand.Position) * GeoMath.FeetPerNm) <= StandToleranceFt(aircraft)) ? stand : null;
    }

    /// <summary>
    /// The callsign of the aircraft other than <paramref name="traffic"/>'s own that occupies the stand named
    /// <paramref name="standName"/> (<see cref="OccupiedStandOf"/>); null when the stand is free or the layout has no such stand.
    /// </summary>
    /// <param name="standName">The stand's name.</param>
    /// <param name="traffic">The taxiing aircraft and the other aircraft on the ground.</param>
    /// <returns>The occupant's callsign, or null.</returns>
    internal string? StandOccupant(string standName, TaxiStartTraffic traffic)
    {
        if (FindParkingByName(standName) is not { } stand)
        {
            return null;
        }

        foreach (NeighbourCandidate other in traffic.OtherGroundAircraft)
        {
            if (string.Equals(other.Callsign, traffic.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (OccupiedStandOf(other)?.Id == stand.Id)
            {
                return other.Callsign;
            }
        }

        return null;
    }

    /// <summary>
    /// What rules <paramref name="start"/> out as the start of a free-space leg from <paramref name="position"/>: the
    /// aircraft occupying the stand whose parking node it is, or the parked or held aircraft the leg passes, or whose stand
    /// it passes (<see cref="RampLaneReposition.FindLegObstacle"/>); null when nothing does.
    /// </summary>
    private string? StartBlocker(GroundNode start, LatLon position, TaxiStartTraffic traffic, StartObstacles obstacles)
    {
        if (obstacles.OccupiedStands.TryGetValue(start.Id, out NeighbourCandidate? occupant))
        {
            return DescribeBlocker(occupant);
        }

        double halfSpanFt = AircraftFootprint.ResolveWingspanFt(traffic.AircraftType) / 2.0;
        foreach (NeighbourCandidate other in obstacles.Aircraft)
        {
            if (RampLaneReposition.FindLegObstacle(this, traffic.Callsign, halfSpanFt, [other], position, start.Position) is not null)
            {
                return DescribeBlocker(other);
            }
        }

        return null;
    }

    /// <summary>A blocker as the TAXI response names it: "stand 23, SWA2436" for a stand occupant, else its callsign.</summary>
    private static string DescribeBlocker(NeighbourCandidate blocker) =>
        (blocker.StandName is { } standName) ? $"stand {standName}, {blocker.Callsign}" : blocker.Callsign;

    /// <summary>
    /// The nodes a blocked start may fall back to, best first: every taxi node within <see cref="OccupiedStandStartSearchFt"/>
    /// of <paramref name="position"/> but <paramref name="usual"/> and any parking, helipad or runway node
    /// (<see cref="IsFallbackStartNode"/>), ranked by <see cref="FallbackStartRank"/>, then nearest first, then by node id.
    /// </summary>
    private IEnumerable<GroundNode> FallbackStartCandidates(GroundNode usual, LatLon position, TrueHeading heading)
    {
        double searchNm = OccupiedStandStartSearchFt / GeoMath.FeetPerNm;
        double atNodeNm = AtNodeToleranceFt / GeoMath.FeetPerNm;
        return Nodes
            .Values.Where(n => (n.Id != usual.Id) && IsFallbackStartNode(n))
            .Select(n => (Node: n, DistNm: GeoMath.DistanceNm(position, n.Position)))
            .Where(c => c.DistNm <= searchNm)
            .OrderBy(c => FallbackStartRank(c.Node, c.DistNm, position, heading, atNodeNm))
            .ThenBy(c => c.DistNm)
            .ThenBy(c => c.Node.Id)
            .Select(c => c.Node);
    }

    /// <summary>A node a taxi may start at by a free-space leg: one with edges, not a parking or helipad node, on no runway centreline.</summary>
    private static bool IsFallbackStartNode(GroundNode node) =>
        (node.Edges.Count > 0) && (node.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad)) && !node.Edges.Any(e => e.IsRunwayCenterline);

    /// <summary>
    /// A fallback start's rank, lower first: 0 within 90° of the nose with a taxi edge aligned with the heading
    /// (<see cref="HasHeadingAlignedTaxiEdge"/>), 1 within 90° of the nose without one, 2 behind. A node within
    /// <paramref name="atNodeNm"/> counts as ahead, its bearing being meaningless there.
    /// </summary>
    private static int FallbackStartRank(GroundNode node, double distNm, LatLon position, TrueHeading heading, double atNodeNm)
    {
        bool ahead = (distNm <= atNodeNm) || (GeoMath.AbsBearingDifference(GeoMath.BearingTo(position, node.Position), heading.Degrees) < 90.0);
        if (!ahead)
        {
            return 2;
        }

        return HasHeadingAlignedTaxiEdge(node, heading) ? 0 : 1;
    }

    /// <summary>
    /// The edges within <see cref="OccupiedStandStartSearchFt"/> of <paramref name="position"/> a fallback start leg may not
    /// cross: every edge that is not apron (RAMP), and every edge touching a runway holding position.
    /// </summary>
    private List<IGroundEdge> TaxiEdgesNear(LatLon position) =>
        [
            .. AllEdges.Where(e =>
                ((!e.IsRamp) || e.Nodes.Any(n => n.Type == GroundNodeType.RunwayHoldShort))
                && (GeoMath.DistanceToSegmentFt(position, e.Nodes[0].Position, e.Nodes[1].Position) <= OccupiedStandStartSearchFt)
            ),
        ];

    /// <summary>
    /// The straight leg from <paramref name="position"/> to <paramref name="candidate"/> crosses no runway centreline
    /// (<see cref="RunwayCenterlineBetween"/>) and none of <paramref name="taxiEdges"/> but the candidate's own, as a
    /// ramp-confined cut may not.
    /// </summary>
    private bool IsClearStartLeg(LatLon position, GroundNode candidate, List<IGroundEdge> taxiEdges) =>
        !RunwayCenterlineBetween(position, candidate.Position)
        && !taxiEdges.Any(e =>
            !e.HasNode(candidate.Id)
            && (GeoMath.SegmentsIntersect(position, candidate.Position, e.Nodes[0].Position, e.Nodes[1].Position) is not null)
        );

    // LatLon-shaped overloads of the find methods. Thin wrappers around the scalar forms above.

    /// <summary>
    /// Whether every edge of <paramref name="node"/> is a runway centreline (a runway-edge bar, a runway x runway crossing node): no
    /// taxiway leaves it, so neither an exit nor a nearest-node taxi start begins there. False for a node with no edges.
    /// </summary>
    internal static bool IsRunwayCenterlineOnly(GroundNode node) => (node.Edges.Count > 0) && node.Edges.All(e => e.IsRunwayCenterline);

    /// <summary>
    /// The nearest node (<see cref="FindNearestNode(LatLon)"/>) a nearest-node taxi start may begin at. The rollout's start
    /// (<paramref name="runwayStart"/> not <see cref="RunwayTaxiStart.FromCenterline"/>) is none on runway centrelines only
    /// (<see cref="IsRunwayCenterlineOnly"/>), whose runway alone the route would then be cleared along, falling back to the nearest
    /// node of any kind when no other has edges; any other start is the nearest node.
    /// </summary>
    private GroundNode? FindNearestTaxiStartNode(LatLon position, RunwayTaxiStart runwayStart) =>
        runwayStart.FromCenterline
            ? FindNearestNode(position)
            : Nodes.Values.Where(n => (n.Edges.Count > 0) && !IsRunwayCenterlineOnly(n)).MinBy(n => GeoMath.DistanceNm(position, n.Position))
                ?? FindNearestNode(position);

    public GroundNode? FindNearestNode(LatLon position) => FindNearestNode(position.Lat, position.Lon);

    public NearestTaxiEdge? FindNearestTaxiEdge(LatLon position) => FindNearestTaxiEdge(position.Lat, position.Lon);

    public GroundNode? FindNearestCenterlineNode(LatLon position, TrueHeading runwayHeading, string? runwayDesignator = null) =>
        FindNearestCenterlineNode(position.Lat, position.Lon, runwayHeading, runwayDesignator);

    public GroundNode? FindNearestExit(LatLon position, TrueHeading runwayHeading, string? runwayDesignator, double maxSearchNm = 0.5) =>
        FindNearestExit(position.Lat, position.Lon, runwayHeading, runwayDesignator, maxSearchNm);

    public GroundNode? FindExitByTaxiway(LatLon position, string taxiwayName, double maxSearchNm = 1.0) =>
        FindExitByTaxiway(position.Lat, position.Lon, taxiwayName, maxSearchNm);
}

internal static partial class AirportGroundLayoutLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiStart] on {Taxiway} edge {First}-{Second}, away from every node: the taxi starts at its endpoint ahead, node {NodeId}"
    )]
    internal static partial void TaxiStartOnEdgeAwayFromEvery(this ILogger logger, string taxiway, int first, int second, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiStart] on fillet {Taxiway} {First}-{Second}, away from every node: the taxi starts at its end ahead, node {NodeId}"
    )]
    internal static partial void TaxiStartOnFilletAwayFromEvery(this ILogger logger, string taxiway, int first, int second, int nodeId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitCL] Checking centerline node #{Id} at ({Lat:F6}, {Lon:F6}), pref={PrefTwy}/{PrefSide}")]
    internal static partial void ExitCLCheckingCenterlineNodeAtPref(
        this ILogger logger,
        int id,
        double lat,
        double lon,
        string prefTwy,
        string prefSide
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitCL] Found exit: twy={Twy} HS=#{HsId} angle={Angle:F0}° path=[{Path}]")]
    internal static partial void ExitCLFoundExitTwyHSAngle(this ILogger logger, string twy, int hsId, double angle, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] RESULT: no {Pref} edge at centerline #{Id}'s cluster")]
    internal static partial void ExitBFSRESULTNoEdgeAtCenterline(this ILogger logger, string pref, int id);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] Cluster from #{CL}: [{Nodes}] pref={PrefTwy}/{PrefSide} instructed={Instructed}")]
    internal static partial void ExitBFSClusterFromPrefInstructed(
        this ILogger logger,
        int cL,
        string nodes,
        string prefTwy,
        string prefSide,
        bool instructed
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] dequeue #{Id} twy={Twy} depth={Depth} dist={Dist:F4} type={Type}")]
    internal static partial void ExitBFSDequeueTwyDepthDistType(this ILogger logger, int id, string twy, int depth, double dist, GroundNodeType type);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] RESULT: no exit for centerline #{Id} pref={Pref}")]
    internal static partial void ExitBFSRESULTNoExitForCenterline(this ILogger logger, int id, string pref);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ExitBFS] RESULT: centerline #{CL} → HS #{HS} via {Twy} onSide={OnSide} actualSide={Side} path=[{Path}]"
    )]
    internal static partial void ExitBFSRESULTCenterlineHSViaOnSide(
        this ILogger logger,
        int cL,
        int hS,
        string twy,
        bool onSide,
        ExitSide side,
        string path
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   skip walk #{From}→#{To}: twy {Twy} != {Branch}")]
    internal static partial void ExitBFSSkipWalkTwy(this ILogger logger, int from, int to, string twy, string branch);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   skip walk #{From}→#{To}: already visited")]
    internal static partial void ExitBFSSkipWalkAlreadyVisited(this ILogger logger, int from, int to);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   walk #{From}→#{To} via {Twy} depth={Depth} type={Type}")]
    internal static partial void ExitBFSWalkViaDepthType(this ILogger logger, int from, int to, string twy, int depth, GroundNodeType type);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] HS #{Id} twy={Twy}: skip (on another runway)")]
    internal static partial void ExitBFSHSTwySkipOnAnother(this ILogger logger, int id, string twy);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ExitBFS] HS #{Id} twy={Twy} angle={ExAngle:F0}° side={Side}: score={Score:F4} "
            + "(dist={Dist:F4} parking={Park:F4} anglePen={AngPen:F2} hsBonus={Hs:F2}){Result}"
    )]
    internal static partial void ExitBFSHSTwyAngleSideScore(
        this ILogger logger,
        int id,
        string twy,
        double exAngle,
        string side,
        double score,
        double dist,
        double park,
        double angPen,
        double hs,
        string result
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] HS #{Id} rwy={Rwy}: {From:F0} → {Bar:F0} ft from its centerline, {Verdict}")]
    internal static partial void ExitBFSHSRwyFtFromIts(this ILogger logger, int id, RunwayIdentifier rwy, double from, double bar, string verdict);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] HS #{Id} rwy={Rwy}: skip (wrong runway)")]
    internal static partial void ExitBFSHSRwySkipWrongRunway(this ILogger logger, int id, RunwayIdentifier rwy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] HS #{Id}: skip (occupied)")]
    internal static partial void ExitBFSHSSkipOccupied(this ILogger logger, int id);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS] HS #{Id} twy={Twy}: skip (noTurnoff)")]
    internal static partial void ExitBFSHSTwySkipNoTurnoff(this ILogger logger, int id, string twy);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ExitBFS] HS #{HS} {Rwy}: {Bar:F0} ft from centerline, inside the {Holding:F0} ft holding distance; {Verdict}"
    )]
    internal static partial void ExitBFSHSFtFromCenterlineInside(this ILogger logger, int hS, string rwy, double bar, double holding, string verdict);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ExitBFS] {Twy} ends at #{Node} {Ft:F0} ft from the {Rwy} centerline; no free bar at the holding distance beyond it"
    )]
    internal static partial void ExitBFSEndsAtFtFromThe(this ILogger logger, string twy, int node, double ft, string rwy);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ExitBFS] {Twy} ends at #{From} {FromFt:F0} ft from the {Rwy} centerline; "
            + "continuing to HS #{Target} at {TargetFt:F0} ft via [{Steps}]"
    )]
    internal static partial void ExitBFSEndsAtFtFromThe2(
        this ILogger logger,
        string twy,
        int from,
        double fromFt,
        string rwy,
        int target,
        double targetFt,
        string steps
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ParallelXing] {Land} HS #{Near} → cross {Rwy} → HS #{Far} via {Twy} pullUp=[{Pull}] crossing=[{Cross}]"
    )]
    internal static partial void ParallelXingHSCrossHSViaPullUp(
        this ILogger logger,
        string land,
        int near,
        RunwayIdentifier rwy,
        int far,
        string twy,
        string pull,
        string cross
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   skip arc #{From}->{To} via {Twy}: departure {Dep:F1} diff={Diff:F1} > 95")]
    internal static partial void ExitBFSSkipArcViaDepartureDiff(this ILogger logger, int from, int to, string twy, double dep, double diff);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   skip arc #{From}->{To} via {Twy}: arrival {Arr:F1} diff={Diff:F1} > 95")]
    internal static partial void ExitBFSSkipArcViaArrivalDiff(this ILogger logger, int from, int to, string twy, double arr, double diff);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   seed arc #{From}->{To} via {Twy}: departure {Dep:F1} diff={Diff:F1}")]
    internal static partial void ExitBFSSeedArcViaDepartureDiff(this ILogger logger, int from, int to, string twy, double dep, double diff);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   seed edge #{From}->{To} via {Twy}")]
    internal static partial void ExitBFSSeedEdgeVia(this ILogger logger, int from, int to, string twy);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExitBFS]   skip #{From}->{To} via {Twy}: {Reason}")]
    internal static partial void ExitBFSSkipVia(this ILogger logger, int from, int to, string twy, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "No layout runway owns centerline edge {Taxiway} at node #{NodeId}; its exit angle is not measured on the turn-off"
    )]
    internal static partial void NoLayoutRunwayOwnsCenterlineEdge(this ILogger logger, string taxiway, int nodeId);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiStart] {Callsign}: node {Usual} is blocked by {Blocker}; starting at node {Start} instead"
    )]
    internal static partial void TaxiStartNodeIsBlockedByStarting(this ILogger logger, string callsign, int usual, string blocker, int start);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiStart] {Callsign}: node {Usual} is blocked by {Blocker} and no node within {SearchFt:F0} ft is clear; keeping it"
    )]
    internal static partial void TaxiStartNodeIsBlockedByAnd(this ILogger logger, string callsign, int usual, string blocker, double searchFt);
}

using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport.Fillet;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Detects taxiway-runway crossings and inserts hold-short nodes at runway boundaries.
/// Based on AC 150/5300-13B Table 3-2 hold-short distance standards.
/// </summary>
internal static class RunwayCrossingDetector
{
    private static readonly ILogger Log = SimLog.CreateLogger("RunwayCrossingDetector");

    /// <summary>Tolerance (nm) for runway boundary classification (~6ft).</summary>
    internal const double RunwayTolerance = 0.001;

    /// <summary>
    /// Tolerance (ft) for reusing/snapping an existing node as hold-short instead of placing a
    /// fresh node at the exact standoff. Tied to the fillet coincident-node threshold: reuse is
    /// equivalent to exact placement only within this distance, because a fresh node closer than
    /// this to a neighbor would be collapsed into it by the later fillet coincident-node merge
    /// anyway. A larger tolerance would let the node snap to whatever shape point happens to sit
    /// nearby, scattering the standoff by up to the tolerance and pulling acute-exit holds inside
    /// the runway safety area boundary.
    /// </summary>
    private const double HoldShortSnapFt = Fillet.FilletConstants.CoincidentNodeThresholdFt;

    /// <summary>
    /// How far apart, in degrees, two edges of different names may point where one passes the other's bar and still be one
    /// pavement drawn twice. A wider angle is a taxiway crossing the barred one.
    /// </summary>
    private const double TwinDirectionToleranceDeg = 15.0;

    /// <summary>
    /// Tolerance for a reused node on the runway side of the paint line; well inside the four-line runway holding position
    /// marking (lines 6 or 12 in apart, AIM 2-3-5.a.1), so the nose stays on the marking.
    /// </summary>
    private const double PaintRunwaySideToleranceFt = 1.0;

    /// <summary>
    /// How close (ft) a plain taxiway shape point must lie to a painted bar's snap point (<see cref="ReuseDistanceFt"/>) to
    /// become that bar instead of having a bar minted beside it (<see cref="TrySeatOnNearbyNode"/>).
    /// </summary>
    internal const double PaintNodeMergeFt = 6.0;

    /// <summary>Maximum hops the junction walker takes while searching for a segment that crosses the ideal hold-short distance.</summary>
    internal const int HoldShortWalkMaxHops = 8;

    /// <summary>A paint snap that moves a bar farther than this (ft) from where the rule would have seated it is logged.</summary>
    private const double LargeSnapFt = 40.0;

    /// <summary>
    /// Backoff distance (ft) from the farthest reachable node when the walker dead-ends before reaching the ideal hold-short
    /// distance.
    /// </summary>
    private const double HoldShortFallbackBufferFt = 25.0;

    /// <summary>
    /// How far (ft) beyond another runway's base separation S a point still touches that runway's holding area
    /// (<see cref="TouchesHoldingArea"/>), so a bar seated on that runway's hold line counts as touching it.
    /// </summary>
    internal const double OtherRunwayAreaMarginFt = 5.0;

    /// <summary>
    /// How far (ft) short of where the taxiway path from S outward first enters another runway's holding area the angled
    /// bar point is clamped (<see cref="CrossingStandoffNm"/>), so an aircraft holding there stays outside that area.
    /// </summary>
    private const double OtherRunwayClampMarginFt = 5.0;

    /// <summary>
    /// The smallest angle (degrees, 0-90) between a path segment and another runway at which that runway's holding area,
    /// judged along the segment (<see cref="OtherAreaBoundFt"/>), carries the angle term; a shallower segment runs
    /// alongside the runway and is judged by its S plus <see cref="OtherRunwayAreaMarginFt"/> alone.
    /// </summary>
    private const double OtherRunwayAngleTermMinDeg = 30.0;

    /// <summary>The fraction range a minted node is clamped to along its edge, so it never lands on an endpoint.</summary>
    private const double MinEdgeFraction = 0.01;

    /// <summary>The upper bound of the fraction range a minted node is clamped to along its edge (<see cref="MinEdgeFraction"/>).</summary>
    private const double MaxEdgeFraction = 0.99;

    /// <summary>
    /// How far (ft) past <see cref="GeometricAdmissibility.NoOpEdgeThresholdNm"/> a minted node is moved off an
    /// edge end it would otherwise sit within that threshold of: a rounding margin, so the split edge cannot land on the
    /// threshold itself.
    /// </summary>
    private const double MintEndClearanceFt = 0.01;

    /// <summary>
    /// Plans every runway of the layout (<see cref="PlanRunway"/>) before any runway's bars are seated, so each crossing can
    /// see every other runway's holding area. With a videomap, every runway's crossings are first paired with paint,
    /// read-only, against the rule's or authored S (<see cref="PairWithUncalibratedStandoff"/>); a runway whose crossings pair
    /// with at least <see cref="HoldShortStandoff.MinCalibrationBars"/> painted bars takes S from their near ends
    /// (<see cref="HoldShortStandoff.CalibratedFt"/>), and its seating reuses those pairs (<see cref="RunwayPlan.Paint"/>).
    /// With no map every runway keeps the rule's or authored S and seats every bar by the rule.
    /// </summary>
    internal static List<RunwayPlan> PlanRunways(
        IReadOnlyList<GeoJsonParser.RunwayFeature> runways,
        AirportGroundLayout layout,
        string? runwayAirportCode,
        TowerCabVideoMap? videoMap
    )
    {
        if (videoMap is not { } map)
        {
            return [.. runways.Select(rwy => PlanRunway(rwy, layout.AirportId, runwayAirportCode, calibratedFt: null))];
        }

        List<(RunwayPlan Plan, HoldShortStandoffResult Standoff)> uncalibrated =
        [
            .. runways.Select(rwy => PlanWithoutWarning(rwy, runwayAirportCode, calibratedFt: null)),
        ];
        List<RunwayPlan> uncalibratedPlans = [.. uncalibrated.Select(planned => planned.Plan)];
        PaintSource paint = PaintSourceOf(map, uncalibratedPlans);
        var plans = new List<RunwayPlan>(uncalibrated.Count);
        foreach ((RunwayPlan rulePlan, HoldShortStandoffResult ruleStandoff) in uncalibrated)
        {
            (IReadOnlyDictionary<(int OnId, int OffId, string Taxiway), IReadOnlyList<PaintPair>> pairs, List<double> nearEndsFt) =
                PairWithUncalibratedStandoff(rulePlan, uncalibratedPlans, layout, paint);
            double? calibratedFt = HoldShortStandoff.CalibratedFt(nearEndsFt);
            LogCalibration(layout.AirportId, rulePlan.Feature.Name, ruleStandoff, nearEndsFt.Count, calibratedFt);
            var planned = new PlannedPaint(paint, pairs, uncalibratedPlans);
            plans.Add(PlanRunway(rulePlan.Feature, layout.AirportId, runwayAirportCode, calibratedFt) with { Paint = planned });
        }

        return plans;
    }

    /// <summary>
    /// The runway's parse-time facts: its navdata width, its base separation S (<see cref="ResolveStandoff"/>, warning
    /// when the rule overrides the authored value) and its rectangle, with no paint.
    /// </summary>
    internal static RunwayPlan PlanRunway(GeoJsonParser.RunwayFeature rwy, string airportId, string? runwayAirportCode, double? calibratedFt)
    {
        (RunwayPlan plan, HoldShortStandoffResult standoff) = PlanWithoutWarning(rwy, runwayAirportCode, calibratedFt);
        HoldShortStandoff.WarnWhenRuleOverAuthored(airportId, rwy.Name, rwy.HoldShortDistanceFt, standoff);
        return plan;
    }

    private static (RunwayPlan Plan, HoldShortStandoffResult Standoff) PlanWithoutWarning(
        GeoJsonParser.RunwayFeature rwy,
        string? runwayAirportCode,
        double? calibratedFt
    )
    {
        var combinedId = RunwayIdentifier.Parse(rwy.Name);

        // The rule's runway inputs from navdata; without navdata the width is the default and the length long.
        var inputs = RunwayStandoffInputs.Lookup(NavigationDatabase.InstanceOrNull, runwayAirportCode, combinedId);
        HoldShortStandoffResult standoff = ResolveStandoff(rwy, inputs, calibratedFt);
        RunwayRectangle rect = BuildRunwayRectangle(rwy, inputs.WidthFt, standoff.Ft, combinedId);
        return (new RunwayPlan(rwy, rect, inputs.WidthFt, standoff.Ft, Paint: null), standoff);
    }

    /// <summary>
    /// The read-only pairing pass behind a runway's paint calibration, on the layout before any runway's bars are seated:
    /// every boundary crossing's paint candidates (<see cref="RunwayPaintPairing.Candidates"/>) against its D_rule from the
    /// uncalibrated S of every runway (<paramref name="runways"/>), by the crossing's node pair and taxiway, and the near end of
    /// each painted bar some crossing pairs with first, each bar once however many crossings rank it first.
    /// </summary>
    internal static (
        IReadOnlyDictionary<(int OnId, int OffId, string Taxiway), IReadOnlyList<PaintPair>> Pairs,
        List<double> NearEndsFt
    ) PairWithUncalibratedStandoff(RunwayPlan plan, IReadOnlyList<RunwayPlan> runways, AirportGroundLayout layout, PaintSource paint)
    {
        RunwayRectangle rect = plan.Rect;
        var pairs = new Dictionary<(int OnId, int OffId, string Taxiway), IReadOnlyList<PaintPair>>();
        var nearEndBySegment = new Dictionary<int, double>();
        foreach (Crossing crossing in BoundaryCrossings(layout, rect))
        {
            double ruleFt = CrossingStandoffNm(layout, crossing, rect, runways, StandoffPass.Planning) * GeoMath.FeetPerNm;
            List<PaintPair> candidates = RunwayPaintPairing.Candidates(layout, crossing, rect, ruleFt, paint);
            pairs[(crossing.On.Id, crossing.Off.Id, crossing.Edge.TaxiwayName)] = candidates;
            if (candidates is [var first, ..])
            {
                nearEndBySegment.TryAdd(first.SegmentIndex, first.NearEndFt);
            }
        }

        return (pairs, [.. nearEndBySegment.Values]);
    }

    /// <summary>Logs a runway whose paint calibration replaced the rule's or authored S.</summary>
    private static void LogCalibration(string airportId, string runwayName, HoldShortStandoffResult uncalibrated, int pairCount, double? calibratedFt)
    {
        if (calibratedFt is not { } calibrated)
        {
            return;
        }

        Log.RunwaySCalibratedToFtThe(airportId, runwayName, calibrated, pairCount, uncalibrated.Source, uncalibrated.Ft, uncalibrated.RuleFt);
    }

    /// <summary>What crossings pair against: the videomap's segments and every planned runway's centerline.</summary>
    private static PaintSource PaintSourceOf(TowerCabVideoMap map, IReadOnlyList<RunwayPlan> runways) =>
        new(map.Segments, [.. runways.Select(other => (IReadOnlyList<LatLon>)[.. other.Feature.Coords.Select(c => new LatLon(c.Lat, c.Lon))])]);

    /// <summary>
    /// Seats the planned runway's hold-short bars on every taxiway that crosses its edge and links its on-runway nodes.
    /// <paramref name="runways"/> is every runway of the layout, planned (<see cref="PlanRunways"/>), whose holding areas
    /// an angled bar keeps out of. A crossing that pairs with a painted bar of the plan's paint (<see cref="RunwayPlan.Paint"/>:
    /// the first of its planned candidates, <see cref="CandidatesFor"/>, that <see cref="PairWithPaint"/> can seat) has its
    /// bar seated on the paint; a plan with no paint seats every bar by the rule. Returns the runway width used, the bars the
    /// dead-end fallback placed short of the holding distance at a junction, for <see cref="DropRedundantFallbackBars"/> once
    /// every runway's bars are in, the bars seated on paint and how many crossings the planning pass had not seen.
    /// </summary>
    internal static RunwayCrossingResult DetectRunwayCrossings(
        RunwayPlan plan,
        IReadOnlyList<RunwayPlan> runways,
        AirportGroundLayout layout,
        CoordinateIndex coordIndex,
        ref int nextNodeId
    )
    {
        RunwayRectangle rect = plan.Rect;
        var seating = new RunwaySeating(new CrossingContext(layout, coordIndex), runways, plan.Paint, [], []);
        foreach (Crossing crossing in BoundaryCrossings(layout, rect))
        {
            SeatCrossing(seating, crossing, rect, ref nextNodeId);
        }

        // Connect on-runway nodes with centerline edges so that taxiways
        // crossing the same runway are linked (e.g., D and F at OAK both cross
        // 15/33 but have no GeoJSON edges between them).
        ConnectOnRunwayNodes(layout, rect, coordIndex, ref nextNodeId);

        return new RunwayCrossingResult(plan.WidthFt, plan.StandoffFt, seating.FallbackBars, seating.SnappedBars, seating.UnplannedCrossings);
    }

    /// <summary>
    /// The runway's boundary crossings: each taxiway edge with one node on the runway and the other off it, once per node
    /// pair and taxiway name, in the layout's edge order, so pavement drawn under two names is walked on both. Lazy: the nodes
    /// are classified and the edges snapshotted when the walk begins, and each crossing is judged against the layout as it is
    /// when the walk reaches it, so a caller that seats bars as it goes may mutate the layout. An edge an earlier crossing's
    /// bar split is skipped, and so is a further name of a pair whose off-runway node became this runway's bar.
    /// </summary>
    private static IEnumerable<Crossing> BoundaryCrossings(AirportGroundLayout layout, RunwayRectangle rect)
    {
        HashSet<int> onRunwayNodes = [.. layout.Nodes.Where(entry => IsOnRunway(entry.Value.Position, rect)).Select(entry => entry.Key)];

        // Snapshot edges — the caller may mutate during iteration
        List<GroundEdge> edgeSnapshot = [.. layout.Edges.Where(edge => !edge.IsRunwayCenterline)];
        var pairs = new HashSet<(int OnId, int OffId)>();
        var processed = new HashSet<(int OnId, int OffId, string Taxiway)>();
        foreach (GroundEdge edge in edgeSnapshot)
        {
            if ((BoundaryCrossingOf(layout, edge, onRunwayNodes) is not { } crossing) || !layout.Edges.Contains(edge))
            {
                continue;
            }

            (int onId, int offId) = (crossing.On.Id, crossing.Off.Id);
            bool isFurtherName = !pairs.Add((onId, offId));
            if (!processed.Add((onId, offId, edge.TaxiwayName)) || (isFurtherName && IsBarOf(crossing.Off, rect)))
            {
                continue;
            }

            yield return crossing;
        }
    }

    /// <summary>The crossing <paramref name="edge"/> makes of the runway's edge, or null unless exactly one of its nodes is on the runway.</summary>
    private static Crossing? BoundaryCrossingOf(AirportGroundLayout layout, GroundEdge edge, HashSet<int> onRunwayNodes)
    {
        bool fromOn = onRunwayNodes.Contains(edge.Nodes[0].Id);
        bool toOn = onRunwayNodes.Contains(edge.Nodes[1].Id);
        if (fromOn == toOn)
        {
            return null;
        }

        int onId = fromOn ? edge.Nodes[0].Id : edge.Nodes[1].Id;
        int offId = fromOn ? edge.Nodes[1].Id : edge.Nodes[0].Id;
        return (layout.Nodes.TryGetValue(onId, out GroundNode? onNode) && layout.Nodes.TryGetValue(offId, out GroundNode? offNode))
            ? new Crossing(edge, onNode, offNode)
            : null;
    }

    /// <summary>Whether <paramref name="node"/> is a hold-short bar of the runway <paramref name="rect"/> stands for.</summary>
    private static bool IsBarOf(GroundNode node, in RunwayRectangle rect) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } id) && id.Equals(rect.CombinedId);

    /// <summary>
    /// Seats one crossing's bar: at D_paint when the crossing pairs with a painted bar (<see cref="PairWithPaint"/>), else at
    /// the rule's centerline standoff D_rule (<see cref="CrossingStandoffNm"/>). A bar seated on paint is recorded with its
    /// segment (<see cref="GroundNode.PaintSegmentIndex"/>).
    /// </summary>
    private static void SeatCrossing(RunwaySeating seating, Crossing crossing, in RunwayRectangle rect, ref int nextNodeId)
    {
        AirportGroundLayout layout = seating.Context.Layout;
        var ruleTarget = new BarTarget(rect, CrossingStandoffNm(layout, crossing, rect, seating.Runways, StandoffPass.Seating), SnapPoint: null);
        PaintPair? pair =
            (seating.Paint is { } paint) ? PairWithPaint(layout, crossing, ruleTarget, CandidatesFor(seating, paint, crossing, rect)) : null;
        BarTarget target = (pair is { } paired) ? new BarTarget(rect, paired.PaintFt / GeoMath.FeetPerNm, paired.SnapPoint) : ruleTarget;
        BarPlacement placement = ProcessBoundaryEdge(seating.Context, crossing, target, ref nextNodeId);
        if (placement.Fallback is { } fallbackBar)
        {
            seating.FallbackBars.Add(fallbackBar);
        }

        if ((pair is { } snapped) && (placement.Bar is { } bar) && (bar.RunwayId is { } barRunway) && barRunway.Equals(rect.CombinedId))
        {
            bar.PaintSegmentIndex = snapped.SegmentIndex;
            seating.SnappedBars.Add(new SnappedBar(bar, rect, snapped.PaintFt, crossing.Edge.TaxiwayName));
        }
    }

    /// <summary>
    /// The painted bars the crossing's point can pair with, innermost first: the pairs the planning pass found for it
    /// (<see cref="PlannedPaint.Pairs"/>), else, for a crossing that pass did not see (an earlier runway's bar split its
    /// boundary edge), the candidates against the D_rule its runway's uncalibrated S gives, judged against every runway's
    /// uncalibrated holding area as the planning pass judges it (<see cref="PlannedPaint.UncalibratedRunways"/>).
    /// </summary>
    private static IReadOnlyList<PaintPair> CandidatesFor(RunwaySeating seating, PlannedPaint paint, Crossing crossing, in RunwayRectangle rect)
    {
        if (paint.Pairs.TryGetValue((crossing.On.Id, crossing.Off.Id, crossing.Edge.TaxiwayName), out IReadOnlyList<PaintPair>? candidates))
        {
            return candidates;
        }

        string airportId = seating.Context.Layout.AirportId;
        RunwayIdentifier runwayId = rect.CombinedId;
        RunwayRectangle uncalibratedRect =
            paint
                .UncalibratedRunways.Where(runway => runway.Rect.CombinedId.Equals(runwayId))
                .Select(runway => (RunwayRectangle?)runway.Rect)
                .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"No uncalibrated standoff plan for runway {runwayId} at {airportId}; PlanRunways must plan every runway it seats."
            );
        AirportGroundLayout layout = seating.Context.Layout;
        double ruleFt = CrossingStandoffNm(layout, crossing, uncalibratedRect, paint.UncalibratedRunways, StandoffPass.Planning) * GeoMath.FeetPerNm;
        seating.UnplannedCrossings++;
        Log.CrossingOnNodeToWasNot(runwayId, crossing.Edge.TaxiwayName, crossing.On.Id, crossing.Off.Id, ruleFt);
        return RunwayPaintPairing.Candidates(layout, crossing, uncalibratedRect, ruleFt, paint.Source);
    }

    /// <summary>
    /// The first of <paramref name="candidates"/> (innermost first) that the placement can seat the crossing's point on. A
    /// candidate is passed over when the walk toward its D_paint would dead-end or run out of hops, or would meet D_paint
    /// farther than <see cref="HoldShortSnapFt"/> from its snap point (on another segment of a chain that turns back toward
    /// the runway); null when every one is. Logs a snap that moves the point more than <see cref="LargeSnapFt"/> from where
    /// the rule seats it.
    /// </summary>
    private static PaintPair? PairWithPaint(AirportGroundLayout layout, Crossing crossing, BarTarget ruleTarget, IReadOnlyList<PaintPair> candidates)
    {
        RunwayRectangle rect = ruleTarget.Rect;
        foreach (PaintPair candidate in candidates)
        {
            if (CanSeatOn(layout, crossing, rect, candidate))
            {
                LogLargeSnap(layout, crossing, ruleTarget, candidate);
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Whether the placement walk toward the candidate's D_paint meets it within <see cref="HoldShortSnapFt"/> of its snap point.</summary>
    private static bool CanSeatOn(AirportGroundLayout layout, Crossing crossing, in RunwayRectangle rect, PaintPair candidate)
    {
        (_, LatLon? seat) = ProbeStandoffPoint(layout, crossing, rect, candidate.PaintFt / GeoMath.FeetPerNm);
        double seatToSnapFt = (seat is { } point) ? GeoMath.DistanceNm(point, candidate.SnapPoint) * GeoMath.FeetPerNm : double.PositiveInfinity;
        if (seatToSnapFt <= HoldShortSnapFt)
        {
            return true;
        }

        Log.PaintSegmentPassedOverForOn(candidate.SegmentIndex, rect.CombinedId, crossing.Edge.TaxiwayName, candidate.PaintFt, seatToSnapFt);
        return false;
    }

    /// <summary>Logs a snap that moves the bar more than <see cref="LargeSnapFt"/> from where the rule seats it.</summary>
    private static void LogLargeSnap(AirportGroundLayout layout, Crossing crossing, BarTarget ruleTarget, PaintPair pair)
    {
        if (!Log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        RunwayRectangle rect = ruleTarget.Rect;
        double ruleFt = ruleTarget.IdealNm * GeoMath.FeetPerNm;
        (_, LatLon? rulePoint) = ProbeStandoffPoint(layout, crossing, rect, ruleTarget.IdealNm);
        double moveFt =
            (rulePoint is { } rulePosition) ? GeoMath.DistanceNm(rulePosition, pair.SnapPoint) * GeoMath.FeetPerNm : Math.Abs(pair.PaintFt - ruleFt);
        if (moveFt > LargeSnapFt)
        {
            Log.PaintSnapAtMovesTheBar(layout.AirportId, rect.CombinedId, crossing.Edge.TaxiwayName, moveFt, ruleFt, pair.PaintFt);
        }
    }

    /// <summary>
    /// The runway's base hold-short separation S from its authored <c>holdShortDistance</c> and its navdata
    /// <paramref name="inputs"/> (<see cref="HoldShortStandoff.BaseSeparationFt"/>), or its paint calibration
    /// <paramref name="calibratedFt"/> when it has one.
    /// </summary>
    internal static HoldShortStandoffResult ResolveStandoff(GeoJsonParser.RunwayFeature rwy, RunwayStandoffInputs inputs, double? calibratedFt) =>
        HoldShortStandoff.BaseSeparationFt(calibratedFt, rwy.HoldShortDistanceFt, inputs);

    internal static RunwayRectangle BuildRunwayRectangle(
        GeoJsonParser.RunwayFeature rwy,
        double widthFt,
        double holdShortFt,
        RunwayIdentifier combinedId
    )
    {
        double bearing = GeoMath.BearingTo(rwy.Coords[0].Lat, rwy.Coords[0].Lon, rwy.Coords[^1].Lat, rwy.Coords[^1].Lon);
        double lengthNm = GeoMath.DistanceNm(rwy.Coords[0].Lat, rwy.Coords[0].Lon, rwy.Coords[^1].Lat, rwy.Coords[^1].Lon);
        double halfWidthNm = (widthFt / 2.0) / GeoMath.FeetPerNm;
        double holdShortNm = holdShortFt / GeoMath.FeetPerNm;

        return new RunwayRectangle
        {
            RefLat = rwy.Coords[0].Lat,
            RefLon = rwy.Coords[0].Lon,
            TrueHeading = new TrueHeading(bearing),
            LengthNm = lengthNm,
            HalfWidthNm = halfWidthNm,
            HoldShortNm = holdShortNm,
            CombinedId = combinedId,
        };
    }

    internal static RunwayRectangle BuildRunwayRectangle(GroundRunway rwy)
    {
        List<(double Lat, double Lon)> coords = rwy.Coordinates;
        double bearing = GeoMath.BearingTo(coords[0].Lat, coords[0].Lon, coords[^1].Lat, coords[^1].Lon);
        double lengthNm = GeoMath.DistanceNm(coords[0].Lat, coords[0].Lon, coords[^1].Lat, coords[^1].Lon);
        double halfWidthNm = (rwy.WidthFt / 2.0) / GeoMath.FeetPerNm;
        double holdShortNm = (rwy.HoldShortStandoffFt ?? rwy.HoldShortDistanceFt ?? HoldShortDistanceForWidth(rwy.WidthFt)) / GeoMath.FeetPerNm;

        return new RunwayRectangle
        {
            RefLat = coords[0].Lat,
            RefLon = coords[0].Lon,
            TrueHeading = new TrueHeading(bearing),
            LengthNm = lengthNm,
            HalfWidthNm = halfWidthNm,
            HoldShortNm = holdShortNm,
            CombinedId = RunwayIdentifier.Parse(rwy.Name),
        };
    }

    /// <summary>
    /// Marks every hold-short node of <paramref name="layout"/> whose runway is in the layout as a short bar or its runway's
    /// hold line (<see cref="GroundNode.IsShortBar"/>), by its cross-track from the runway centerline; a bar seated on paint
    /// (<paramref name="snappedIds"/>) is always its runway's hold line. Runs last in the build, once fillets have settled
    /// every node's position.
    /// </summary>
    internal static void MarkShortBars(AirportGroundLayout layout, IReadOnlySet<int> snappedIds)
    {
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (
                (node.Type != GroundNodeType.RunwayHoldShort)
                || (node.RunwayId is not { } id)
                || (layout.Runways.FirstOrDefault(candidate => candidate.Id.Equals(id)) is not { } runway)
            )
            {
                continue;
            }

            node.IsShortBar =
                !snappedIds.Contains(node.Id) && !AirportGroundLayout.IsAtHoldingDistanceByCrossTrack(BuildRunwayRectangle(runway), node);
        }
    }

    internal static bool IsOnRunway(double lat, double lon, in RunwayRectangle rect)
    {
        double crossTrack = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(lat, lon, rect.RefLat, rect.RefLon, rect.TrueHeading));
        double alongTrack = GeoMath.AlongTrackDistanceNm(lat, lon, rect.RefLat, rect.RefLon, rect.TrueHeading);

        return crossTrack <= rect.HalfWidthNm + RunwayTolerance && alongTrack >= -RunwayTolerance && alongTrack <= rect.LengthNm + RunwayTolerance;
    }

    internal static bool IsOnRunway(LatLon position, in RunwayRectangle rect) => IsOnRunway(position.Lat, position.Lon, rect);

    /// <summary>
    /// Whether <paramref name="position"/> touches the runway's holding area: no farther from its centerline than its base
    /// separation S plus <see cref="OtherRunwayAreaMarginFt"/>, alongside its length (within <see cref="RunwayTolerance"/>
    /// of either end).
    /// </summary>
    internal static bool TouchesHoldingArea(LatLon position, in RunwayRectangle rect)
    {
        double crossNm = CrossTrackNm(rect, position);
        double alongNm = GeoMath.AlongTrackDistanceNm(position.Lat, position.Lon, rect.RefLat, rect.RefLon, rect.TrueHeading);
        bool alongside = (alongNm >= -RunwayTolerance) && (alongNm <= rect.LengthNm + RunwayTolerance);
        return alongside && (crossNm <= rect.HoldShortNm + (OtherRunwayAreaMarginFt / GeoMath.FeetPerNm));
    }

    /// <summary>
    /// Whether the straight segment <paramref name="from"/> → <paramref name="to"/> touches the runway's holding area
    /// (<see cref="TouchesHoldingArea"/>) at its point nearest the runway centerline: where it crosses the centerline,
    /// else its nearer end. Judging the segment rather than its nodes keeps the verdict the same whether or not another
    /// runway's bar has split it yet.
    /// </summary>
    internal static bool SegmentTouchesHoldingArea(LatLon from, LatLon to, in RunwayRectangle rect) =>
        TouchesHoldingArea(NearestToCenterline(from, to, rect), rect);

    /// <summary>The segment's point nearest the runway centerline: where it crosses the centerline, else its nearer end.</summary>
    private static LatLon NearestToCenterline(LatLon from, LatLon to, in RunwayRectangle rect)
    {
        var reference = new LatLon(rect.RefLat, rect.RefLon);
        double fromCross = GeoMath.SignedCrossTrackDistanceNm(from, reference, rect.TrueHeading);
        double toCross = GeoMath.SignedCrossTrackDistanceNm(to, reference, rect.TrueHeading);
        if ((fromCross * toCross < 0.0) && (Math.Abs(fromCross - toCross) > 1e-12))
        {
            return PointAlong(from, to, fromCross / (fromCross - toCross));
        }

        return Math.Abs(fromCross) <= Math.Abs(toCross) ? from : to;
    }

    /// <summary>
    /// The runway width the rectangle carries, feet, rounded to a micro-foot so the nm round trip cannot drop a width
    /// on a bucket edge (150 ft) into the bucket below.
    /// </summary>
    internal static double RunwayWidthFt(in RunwayRectangle rect) => Math.Round(2.0 * rect.HalfWidthNm * GeoMath.FeetPerNm, 6);

    /// <summary>
    /// The angle θ (degrees, 0-180) between the runway centerline and the taxiway centerline at the hold line: the bearing
    /// of the segment where the centerline reaches the runway's base separation S, found by following the walker's chain
    /// outward (the boundary edge <paramref name="onNode"/> → <paramref name="offNode"/>, then
    /// <see cref="PickWalkContinuation"/> hops). The hold line is painted perpendicular to the taxiway centerline there, so
    /// that segment's direction is the one the term needs. When the chain ends short of S, the last segment it reached.
    /// Measured at parse time, before fillet arcs exist.
    /// </summary>
    internal static double MeasureCrossingAngleDeg(
        AirportGroundLayout layout,
        GroundEdge edge,
        GroundNode onNode,
        GroundNode offNode,
        in RunwayRectangle rect
    )
    {
        GroundNode prev = onNode;
        GroundNode current = offNode;
        var visited = new HashSet<int> { onNode.Id, offNode.Id };
        for (int hop = 0; hop < HoldShortWalkMaxHops; hop++)
        {
            if (CrossTrackNm(rect, current.Position) >= rect.HoldShortNm)
            {
                break;
            }

            if (PickWalkContinuation(layout, new WalkStep(edge.TaxiwayName, prev, current), visited, rect) is not { } next)
            {
                break;
            }

            prev = current;
            current = next.Far;
            visited.Add(current.Id);
        }

        double segmentBearing = GeoMath.BearingTo(prev.Position, current.Position);
        return Math.Abs(NormalizeBearingDelta(segmentBearing - rect.TrueHeading.Degrees));
    }

    /// <summary>
    /// The crossing's centerline standoff, nm: D, the runway's base separation S plus the angle term for the taxiway's
    /// angle to the runway (<see cref="HoldShortStandoff.CenterlineStandoffFt"/>), clamped to
    /// <see cref="OtherRunwayClampMarginFt"/> short of where the taxiway path from the S point out to the D point first
    /// enters another runway's holding area (<see cref="FirstEntry"/>), never inside S. A walk that ends past S but short
    /// of D is judged the same way on its path from the S point to the last node it reaches. A walk that dead-ends short
    /// of S gives S when its passed nodes touch another runway's holding area (<see cref="DeadEndTouch"/>), else D.
    /// <paramref name="pass"/> labels the log lines.
    /// </summary>
    private static double CrossingStandoffNm(
        AirportGroundLayout layout,
        Crossing crossing,
        in RunwayRectangle rect,
        IReadOnlyList<RunwayPlan> runways,
        StandoffPass pass
    )
    {
        double angleDeg = MeasureCrossingAngleDeg(layout, crossing.Edge, crossing.On, crossing.Off, rect);
        double baseFt = rect.HoldShortNm * GeoMath.FeetPerNm;
        double idealFt = HoldShortStandoff.CenterlineStandoffFt(baseFt, RunwayWidthFt(rect), angleDeg);
        LogStandoff(pass, rect.CombinedId, crossing.Edge.TaxiwayName, angleDeg, baseFt, idealFt);
        if (idealFt <= baseFt)
        {
            return rect.HoldShortNm;
        }

        (List<GroundNode> passed, LatLon? point) = ProbeStandoffPoint(layout, crossing, rect, idealFt / GeoMath.FeetPerNm);
        if (ProbeSPoint(layout, crossing, rect) is not { } sPoint)
        {
            if (DeadEndTouch(passed, rect, runways) is not { } touch)
            {
                return idealFt / GeoMath.FeetPerNm;
            }

            Log.HoldShortStandoffForOnD(
                pass,
                rect.CombinedId,
                crossing.Edge.TaxiwayName,
                idealFt,
                touch.Label,
                touch.Other.Rect.CombinedId,
                touch.CrossFt,
                touch.Other.StandoffFt
            );
            return rect.HoldShortNm;
        }

        RunwayRectangle crossed = rect;
        List<LatLon> path =
        [
            sPoint,
            .. passed.Where(node => CrossTrackNm(crossed, node.Position) > crossed.HoldShortNm).Select(node => node.Position),
        ];
        if (point is { } dPoint)
        {
            path.Add(dPoint);
        }

        if (FirstEntry(path, rect, runways) is not { } entry)
        {
            return idealFt / GeoMath.FeetPerNm;
        }

        double clampedFt = Math.Min(idealFt, Math.Max(baseFt, entry.CrossFt - OtherRunwayClampMarginFt));
        Log.HoldShortStandoffForOnD2(
            pass,
            rect.CombinedId,
            crossing.Edge.TaxiwayName,
            idealFt,
            clampedFt,
            entry.Other.Rect.CombinedId,
            entry.CrossFt,
            entry.BoundFt,
            entry.Other.StandoffFt,
            entry.Segment,
            entry.SegmentFromFt,
            entry.SegmentToFt,
            entry.SegmentAngleDeg
        );
        return clampedFt / GeoMath.FeetPerNm;
    }

    private static void LogStandoff(StandoffPass pass, RunwayIdentifier runway, string taxiway, double angleDeg, double baseFt, double idealFt) =>
        Log.HoldShortStandoffGeometry(pass, runway, taxiway, angleDeg, baseFt, idealFt);

    /// <summary>
    /// For a walk that dead-ends short of S, and so has no D point either: the first part of its passed nodes that touches
    /// another runway's holding area (<see cref="FirstTouch"/>), with that runway. Null when none does.
    /// </summary>
    private static (string Label, double CrossFt, RunwayPlan Other)? DeadEndTouch(
        List<GroundNode> passed,
        in RunwayRectangle rect,
        IReadOnlyList<RunwayPlan> runways
    )
    {
        List<(string Label, LatLon Position)> path = [.. passed.Select(node => ($"node {node.Id}", node.Position))];
        foreach (RunwayPlan other in runways)
        {
            if (!other.Rect.CombinedId.Equals(rect.CombinedId) && (FirstTouch(path, other.Rect) is { } touch))
            {
                return (touch.Label, touch.CrossFt, other);
            }
        }

        return null;
    }

    /// <summary>
    /// The first point along <paramref name="path"/>, walked from its start (the S point) outward, that lies inside another
    /// runway's holding area as each segment judges it (<see cref="OtherAreaBoundFt"/>): that runway, the point's distance
    /// from <paramref name="rect"/>'s centerline (ft), the bound it entered (ft), and the entered segment: its index along
    /// the path, its ends' distances from <paramref name="rect"/>'s centerline (ft) and its angle to that runway
    /// (<see cref="SegmentAngleToRunwayDeg"/>). The earliest entry over all other runways wins. Null when the path enters
    /// none.
    /// </summary>
    private static OtherAreaEntry? FirstEntry(List<LatLon> path, in RunwayRectangle rect, IReadOnlyList<RunwayPlan> runways)
    {
        for (int i = 0; i + 1 < path.Count; i++)
        {
            if (EarliestEntryOnSegment(path[i], path[i + 1], rect, runways) is { } entry)
            {
                LatLon at = PointAlong(path[i], path[i + 1], entry.Fraction);
                return new OtherAreaEntry(
                    entry.Other,
                    CrossTrackNm(rect, at) * GeoMath.FeetPerNm,
                    entry.BoundFt,
                    i,
                    CrossTrackNm(rect, path[i]) * GeoMath.FeetPerNm,
                    CrossTrackNm(rect, path[i + 1]) * GeoMath.FeetPerNm,
                    SegmentAngleToRunwayDeg(path[i], path[i + 1], entry.Other.Rect)
                );
            }
        }

        return null;
    }

    /// <summary>
    /// Where the path from a crossing's S point first enters another runway's holding area (<see cref="FirstEntry"/>):
    /// that runway, the entry's distance from the crossed runway's centerline (ft), the bound it entered (ft), the entered
    /// segment's index along the path, its ends' distances from the crossed runway's centerline (ft), and its angle θ to
    /// the other runway (degrees, 0-90).
    /// </summary>
    private readonly record struct OtherAreaEntry(
        RunwayPlan Other,
        double CrossFt,
        double BoundFt,
        int Segment,
        double SegmentFromFt,
        double SegmentToFt,
        double SegmentAngleDeg
    );

    /// <summary>
    /// The earliest fraction along <paramref name="from"/> → <paramref name="to"/> at which the segment lies inside another
    /// runway's holding area (<see cref="SegmentEntryFraction"/>), over every runway but <paramref name="rect"/>'s, with
    /// that runway and its bound (ft). Null when the segment enters none.
    /// </summary>
    private static (RunwayPlan Other, double Fraction, double BoundFt)? EarliestEntryOnSegment(
        LatLon from,
        LatLon to,
        in RunwayRectangle rect,
        IReadOnlyList<RunwayPlan> runways
    )
    {
        (RunwayPlan Other, double Fraction, double BoundFt)? earliest = null;
        foreach (RunwayPlan other in runways)
        {
            if (other.Rect.CombinedId.Equals(rect.CombinedId))
            {
                continue;
            }

            double boundFt = OtherAreaBoundFt(from, to, other.Rect);
            if ((SegmentEntryFraction(from, to, other.Rect, boundFt) is { } fraction) && ((earliest is null) || (fraction < earliest.Value.Fraction)))
            {
                earliest = (other, fraction, boundFt);
            }
        }

        return earliest;
    }

    /// <summary>
    /// How far (ft) from <paramref name="other"/>'s centerline its holding area reaches as judged along the segment
    /// <paramref name="from"/> → <paramref name="to"/>: its S plus the angle term for the segment's own angle to the runway
    /// (<see cref="HoldShortStandoff.CenterlineStandoffFt"/>) when that angle is <see cref="OtherRunwayAngleTermMinDeg"/>
    /// or more, else S alone; plus <see cref="OtherRunwayAreaMarginFt"/>. Taking the segment's own bearing, never the
    /// other runway's crossing standoff, keeps the two runways' standoffs independent of each other.
    /// </summary>
    private static double OtherAreaBoundFt(LatLon from, LatLon to, in RunwayRectangle other)
    {
        double baseFt = other.HoldShortNm * GeoMath.FeetPerNm;
        double foldedDeg = SegmentAngleToRunwayDeg(from, to, other);
        double edgeFt =
            (foldedDeg >= OtherRunwayAngleTermMinDeg) ? HoldShortStandoff.CenterlineStandoffFt(baseFt, RunwayWidthFt(other), foldedDeg) : baseFt;
        return edgeFt + OtherRunwayAreaMarginFt;
    }

    /// <summary>
    /// The angle (degrees, folded to 0-90) between the segment <paramref name="from"/> → <paramref name="to"/> and
    /// <paramref name="other"/>'s centerline.
    /// </summary>
    private static double SegmentAngleToRunwayDeg(LatLon from, LatLon to, in RunwayRectangle other)
    {
        double angleDeg = Math.Abs(NormalizeBearingDelta(GeoMath.BearingTo(from, to) - other.TrueHeading.Degrees));
        return (angleDeg > 90.0) ? 180.0 - angleDeg : angleDeg;
    }

    /// <summary>
    /// The first fraction (0-1) along <paramref name="from"/> → <paramref name="to"/> at which the segment is alongside
    /// <paramref name="other"/>'s length (within <see cref="RunwayTolerance"/> of either end) and no farther than
    /// <paramref name="boundFt"/> from its centerline, both measured linearly along the segment. Null when it never is.
    /// </summary>
    private static double? SegmentEntryFraction(LatLon from, LatLon to, in RunwayRectangle other, double boundFt)
    {
        var reference = new LatLon(other.RefLat, other.RefLon);
        double fromCrossFt = GeoMath.SignedCrossTrackDistanceNm(from, reference, other.TrueHeading) * GeoMath.FeetPerNm;
        double toCrossFt = GeoMath.SignedCrossTrackDistanceNm(to, reference, other.TrueHeading) * GeoMath.FeetPerNm;
        double fromAlongNm = GeoMath.AlongTrackDistanceNm(from, reference, other.TrueHeading);
        double toAlongNm = GeoMath.AlongTrackDistanceNm(to, reference, other.TrueHeading);
        (double crossLo, double crossHi) = FractionsWithin(fromCrossFt, toCrossFt, -boundFt, boundFt);
        (double alongLo, double alongHi) = FractionsWithin(fromAlongNm, toAlongNm, -RunwayTolerance, other.LengthNm + RunwayTolerance);
        double lo = Math.Max(0.0, Math.Max(crossLo, alongLo));
        double hi = Math.Min(1.0, Math.Min(crossHi, alongHi));
        return (lo <= hi) ? lo : null;
    }

    /// <summary>
    /// The fractions f at which <paramref name="fromValue"/> + f · (<paramref name="toValue"/> − <paramref name="fromValue"/>)
    /// lies within [<paramref name="min"/>, <paramref name="max"/>], as an interval: unbounded when the value is constant and
    /// within, empty (low above high) when it is constant and outside.
    /// </summary>
    private static (double Lo, double Hi) FractionsWithin(double fromValue, double toValue, double min, double max)
    {
        double delta = toValue - fromValue;
        if (Math.Abs(delta) < 1e-12)
        {
            bool within = (fromValue >= min) && (fromValue <= max);
            return within ? (double.NegativeInfinity, double.PositiveInfinity) : (double.PositiveInfinity, double.NegativeInfinity);
        }

        double atMin = (min - fromValue) / delta;
        double atMax = (max - fromValue) / delta;
        return (Math.Min(atMin, atMax), Math.Max(atMin, atMax));
    }

    /// <summary>The point <paramref name="fraction"/> of the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static LatLon PointAlong(LatLon from, LatLon to, double fraction) =>
        new(from.Lat + (fraction * (to.Lat - from.Lat)), from.Lon + (fraction * (to.Lon - from.Lon)));

    /// <summary>
    /// The first part of <paramref name="path"/> that touches the runway's holding area, by the segment from a point to
    /// the next (<see cref="SegmentTouchesHoldingArea"/>) or, for the last point alone, the point itself: its label and
    /// the touching point's distance from the runway centerline, feet. Null when none does.
    /// </summary>
    private static (string Label, double CrossFt)? FirstTouch(List<(string Label, LatLon Position)> path, in RunwayRectangle rect)
    {
        for (int i = 0; i < path.Count; i++)
        {
            LatLon nearest = (i + 1 < path.Count) ? NearestToCenterline(path[i].Position, path[i + 1].Position, rect) : path[i].Position;
            if (TouchesHoldingArea(nearest, rect))
            {
                string label = (i + 1 < path.Count) ? $"{path[i].Label} → {path[i + 1].Label}" : path[i].Label;
                return (label, CrossTrackNm(rect, nearest) * GeoMath.FeetPerNm);
            }
        }

        return null;
    }

    /// <summary>
    /// How far (ft) an existing node lies from where the target seats the bar, for the reuse tolerance: straight-line to the
    /// snap point for a bar seated on paint, else the difference between the node's cross-track
    /// <paramref name="nodeCrossFt"/> and the ideal distance.
    /// </summary>
    private static double ReuseDistanceFt(BarTarget target, GroundNode node, double nodeCrossFt) =>
        (target.SnapPoint is { } snap)
            ? GeoMath.DistanceNm(node.Position, snap) * GeoMath.FeetPerNm
            : Math.Abs(nodeCrossFt - (target.IdealNm * GeoMath.FeetPerNm));

    /// <summary>
    /// Whether an existing node at cross-track <paramref name="nodeCrossFt"/> can be reused as the target's bar: within
    /// <see cref="HoldShortSnapFt"/> of where the target seats it (<see cref="ReuseDistanceFt"/>), and, for a bar seated on
    /// paint, no more than <see cref="PaintRunwaySideToleranceFt"/> on the runway side of the snap point.
    /// </summary>
    private static bool IsReusableAt(BarTarget target, GroundNode node, double nodeCrossFt) =>
        (ReuseDistanceFt(target, node, nodeCrossFt) <= HoldShortSnapFt)
        && ((target.SnapPoint is null) || (nodeCrossFt >= (target.IdealNm * GeoMath.FeetPerNm) - PaintRunwaySideToleranceFt));

    /// <summary>
    /// Seats a bar on paint on <paramref name="node"/> when it is a plain shape point (<see cref="CanTakePaintBar"/>) within
    /// <see cref="PaintNodeMergeFt"/> of the snap point, so no bar is minted beside it. A node at cross-track
    /// <paramref name="nodeCrossFt"/> on the taxiway side of the paint, or on it, becomes the bar where it stands; one on the
    /// runway side is moved onto the snap point first, so the nose never ends past the line, unless the move would crowd a
    /// neighbour (<see cref="SnapCrowdsNeighbour"/>). A node the reuse tolerance alone would have refused
    /// (<see cref="IsReusableAt"/>) still consumes one id, as a mint at this bar would have. Returns false, touching nothing,
    /// for a bar seated by the rule, a node that does not qualify, or a runway-side node whose move would crowd a neighbour.
    /// </summary>
    private static bool TrySeatOnNearbyNode(CrossingContext context, BarTarget target, GroundNode node, double nodeCrossFt, ref int nextNodeId)
    {
        if (
            (target.SnapPoint is not { } snap)
            || (ReuseDistanceFt(target, node, nodeCrossFt) > PaintNodeMergeFt)
            || !CanTakePaintBar(node, context.Layout)
        )
        {
            return false;
        }

        RunwayRectangle rect = target.Rect;
        bool runwaySide = nodeCrossFt < (target.IdealNm * GeoMath.FeetPerNm);
        if (runwaySide && SnapCrowdsNeighbour(node, snap, context.Layout))
        {
            Log.RunwayCrossingNodeNotMovedOnto(node.Id, rect.CombinedId, FilletConstants.CoincidentNodeThresholdFt);
            return false;
        }

        if (!IsReusableAt(target, node, nodeCrossFt))
        {
            nextNodeId++;
        }

        if (runwaySide)
        {
            MoveNode(context, node, snap);
        }

        node.Type = GroundNodeType.RunwayHoldShort;
        node.RunwayId = rect.CombinedId;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.RunwayCrossingNodeBecomesTheBar(
                node.Id,
                rect.CombinedId,
                runwaySide ? "moved onto the snap point from the runway side" : "in place, on the taxiway side"
            );
        }
        return true;
    }

    /// <summary>
    /// Whether moving <paramref name="node"/> onto <paramref name="snap"/> would crowd a neighbour: the node at the other end
    /// of one of its edges that is not a runway centreline lies within <see cref="FilletConstants.CoincidentNodeThresholdFt"/>
    /// of the snap point. The edge left between them would be one the pathfinder reads as a zero-length no-op
    /// (<see cref="GeometricAdmissibility.IsNoOpEdge"/>), which blocks every route that starts on the bar.
    /// </summary>
    internal static bool SnapCrowdsNeighbour(GroundNode node, LatLon snap, AirportGroundLayout layout) =>
        layout.Edges.Any(edge =>
            !edge.IsRunwayCenterline
            && edge.HasNode(node.Id)
            && (
                (GeoMath.DistanceNm(layout.Nodes[edge.OtherNodeId(node.Id)].Position, snap) * GeoMath.FeetPerNm)
                <= FilletConstants.CoincidentNodeThresholdFt
            )
        );

    /// <summary>
    /// Whether <paramref name="node"/> is a plain shape point that may become a painted bar: a taxiway node (not a spot, not
    /// already any runway's bar) on two edges of one taxiway, not already seated on paint.
    /// </summary>
    private static bool CanTakePaintBar(GroundNode node, AirportGroundLayout layout) =>
        (node.Type == GroundNodeType.TaxiwayIntersection)
        && (node.PaintSegmentIndex is null)
        && (layout.Edges.Count(edge => !edge.IsRunwayCenterline && edge.HasNode(node.Id)) == 2)
        && !HasMultipleTaxiwayConnections(node.Id, layout);

    /// <summary>
    /// Moves <paramref name="node"/> to <paramref name="position"/> with the layout around it: the length of every edge at the
    /// node and its coordinate index entry. Node adjacency lists and fillet arcs do not exist yet at bar seating.
    /// </summary>
    private static void MoveNode(CrossingContext context, GroundNode node, LatLon position)
    {
        LatLon from = node.Position;
        node.Relocate(position);
        context.CoordIndex.Move(from, position, node.Id);
        foreach (GroundEdge edge in context.Layout.Edges.Where(edge => edge.HasNode(node.Id)))
        {
            edge.DistanceNm = GeoMath.DistanceNm(edge.Nodes[0].Position, edge.Nodes[1].Position);
        }
    }

    private static BarPlacement ProcessBoundaryEdge(CrossingContext context, Crossing crossing, BarTarget target, ref int nextNodeId)
    {
        (AirportGroundLayout layout, CoordinateIndex coordIndex) = context;
        (RunwayRectangle rect, double idealNm, _) = target;
        (GroundEdge edge, GroundNode onNode, GroundNode offNode) = crossing;
        double crossOff = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(offNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading));
        double crossOn = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(onNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading));

        if (TrySeatOnNearbyNode(context, target, offNode, crossOff * GeoMath.FeetPerNm, ref nextNodeId))
        {
            return new BarPlacement(offNode, Fallback: null);
        }

        bool offReusable = IsReusableAt(target, offNode, crossOff * GeoMath.FeetPerNm);

        // Don't reuse junction nodes (connected to multiple taxiways) as hold-short —
        // aircraft holding short would block other taxiways. Only reuse simple
        // intermediate nodes that serve a single taxiway.
        bool isJunction = HasMultipleTaxiwayConnections(offNode.Id, layout);

        if (offReusable && (offNode.Type != GroundNodeType.RunwayHoldShort) && !isJunction)
        {
            // Existing node is close enough — upgrade it to hold-short in place
            offNode.Type = GroundNodeType.RunwayHoldShort;
            offNode.RunwayId = rect.CombinedId;

            LogReusedHoldShort(offNode.Id, rect.CombinedId, edge.TaxiwayName);
            return new BarPlacement(offNode, Fallback: null);
        }

        if (crossOff < idealNm)
        {
            // Off-node is still inside the ideal hold-short band. Walk outward
            // along the same taxiway to find a segment that straddles the ideal
            // distance, then interpolate on that segment. Only activates for
            // wide runways where the ideal exceeds typical boundary-edge length.
            return FindHoldShortInsertionPoint(context, crossing, target, ref nextNodeId);
        }

        // Interpolate a new HS node at the correct cross-track distance within
        // the current boundary edge (off-node is beyond the ideal hold-short distance).
        double denom = crossOff - crossOn;
        if (Math.Abs(denom) < 1e-9)
        {
            return new BarPlacement(Bar: null, Fallback: null);
        }

        double fraction = Math.Clamp((idealNm - crossOn) / denom, MinEdgeFraction, MaxEdgeFraction);
        fraction = ClearOfEdgeEnds(onNode.Position, offNode.Position, fraction, edge.TaxiwayName, rect.CombinedId).Fraction;

        double hsLat = onNode.Position.Lat + fraction * (offNode.Position.Lat - onNode.Position.Lat);
        double hsLon = onNode.Position.Lon + fraction * (offNode.Position.Lon - onNode.Position.Lon);

        int hsId = nextNodeId++;
        var hsNode = new GroundNode
        {
            Id = hsId,
            Position = new LatLon(hsLat, hsLon),
            Type = GroundNodeType.RunwayHoldShort,
            RunwayId = rect.CombinedId,
            Origin = $"RunwayCrossing:hold-short@{rect.CombinedId}",
        };
        layout.Nodes[hsId] = hsNode;
        coordIndex.Add(hsLat, hsLon, hsId);

        SplitEdgeAtOneNode(layout, edge, hsNode);
        SplitTwinEdgesAtNode(layout, edge, hsNode, rect);

        Log.RunwayCrossingBoundaryAtHoldShort(edge.TaxiwayName, rect.CombinedId, hsId, hsLat, hsLon);
        return new BarPlacement(hsNode, Fallback: null);
    }

    private static void LogReusedHoldShort(int nodeId, RunwayIdentifier runway, string taxiway) =>
        Log.ReusedNodeAsHoldShortFor(nodeId, runway, taxiway);

    /// <summary>
    /// After HS node insertion, connect the on-runway side of each HS node pair
    /// with RWY centerline edges. For each HS node, identifies the neighbor that's
    /// closer to the runway centerline (the on-runway dead-end), sorts them by
    /// along-track position, and links consecutive ones.
    /// </summary>
    private static void ConnectOnRunwayNodes(AirportGroundLayout layout, in RunwayRectangle rect, CoordinateIndex coordIndex, ref int nextNodeId)
    {
        string rwyEdgeName = $"RWY{rect.CombinedId}";

        // Classify all nodes as on/off runway for walk lookups
        var onRunwaySet = new HashSet<int>();
        foreach ((int nid, GroundNode? n) in layout.Nodes)
        {
            if (IsOnRunway(n.Position, rect))
            {
                onRunwaySet.Add(nid);
            }
        }

        // For each HS node, walk from the on-runway neighbor toward the
        // centerline to find the best representative node. Then project that
        // node onto the actual runway centerline and create a new node there.
        // This ensures runway edges follow the straight centerline exactly.
        var centerlineNodes = new List<(int Id, double AlongTrack)>();
        var seen = new HashSet<int>();

        // Track which on-runway nodes we projected so we can connect them
        // to their centerline projection with a short perpendicular edge.

        foreach ((int nodeId, GroundNode? node) in layout.Nodes.ToList())
        {
            if (node.Type != GroundNodeType.RunwayHoldShort)
            {
                continue;
            }

            if (node.RunwayId is not { } rId || !rId.Equals(rect.CombinedId))
            {
                continue;
            }

            int bestId = FindCenterlineNode(nodeId, layout, rect, onRunwaySet);

            if (bestId == -1 || !seen.Add(bestId))
            {
                continue;
            }

            GroundNode bestNode = layout.Nodes[bestId];
            double alongTrack = GeoMath.AlongTrackDistanceNm(bestNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading);
            double crossTrack = GeoMath.SignedCrossTrackDistanceNm(bestNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading);
            double crossTrackFt = Math.Abs(crossTrack) * GeoMath.FeetPerNm;

            if (crossTrackFt < 5.0)
            {
                centerlineNodes.Add((bestId, alongTrack));
            }
            else
            {
                int projId = ResolveCenterlineProjectionNode(layout, coordIndex, bestNode, alongTrack, rect, ref nextNodeId);
                centerlineNodes.Add((projId, alongTrack));
            }
        }

        if (centerlineNodes.Count < 2)
        {
            return;
        }

        centerlineNodes.Sort((a, b) => a.AlongTrack.CompareTo(b.AlongTrack));

        for (int i = 0; i < centerlineNodes.Count - 1; i++)
        {
            int fromId = centerlineNodes[i].Id;
            int toId = centerlineNodes[i + 1].Id;
            if (fromId == toId)
            {
                continue;
            }

            GroundNode from = layout.Nodes[fromId];
            GroundNode to = layout.Nodes[toId];
            double dist = GeoMath.DistanceNm(from.Position, to.Position);

            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [from, to],
                    TaxiwayName = rwyEdgeName,
                    DistanceNm = dist,
                    Origin = $"RunwayCrossing:rwy-edge@{rect.CombinedId}",
                }
            );

            LogRunwayCenterlineEdge(fromId, toId, rect.CombinedId, dist * GeoMath.FeetPerNm);
        }
    }

    private static void LogRunwayCenterlineEdge(int fromId, int toId, RunwayIdentifier runway, double distFt) =>
        Log.RunwayCenterlineEdgeOnFt(fromId, toId, runway, distFt);

    /// <summary>
    /// Resolves the node to use as a runway-centerline projection for <paramref name="bestNode"/>.
    /// If a pre-existing taxiway intersection already sits on the projected centerline point (within
    /// <see cref="Fillet.FilletConstants.CoincidentNodeThresholdFt"/>), that node is reused — instead
    /// of minting a coincident node the post-execute fillet pass would otherwise have to merge.
    /// Either way a short <c>RWY…:link</c> edge connects the on-runway node to the projection.
    /// </summary>
    private static int ResolveCenterlineProjectionNode(
        AirportGroundLayout layout,
        CoordinateIndex coordIndex,
        GroundNode bestNode,
        double alongTrack,
        in RunwayRectangle rect,
        ref int nextNodeId
    )
    {
        (double clLat, double clLon) = GeoMath.ProjectPointRaw(rect.RefLat, rect.RefLon, rect.TrueHeading.Degrees, alongTrack);
        int bestId = bestNode.Id;

        int reuseId = FindCoincidentIntersection(layout, clLat, clLon, Fillet.FilletConstants.CoincidentNodeThresholdFt, bestId);
        if (reuseId != -1)
        {
            GroundNode reuseNode = layout.Nodes[reuseId];
            layout.Edges.Add(
                new GroundEdge
                {
                    Nodes = [bestNode, reuseNode],
                    TaxiwayName = $"RWY{rect.CombinedId}:link",
                    DistanceNm = GeoMath.DistanceNm(bestNode.Position, reuseNode.Position),
                    Origin = $"RunwayCrossing:centerline-link@{rect.CombinedId} #{bestId}↔#{reuseId}",
                }
            );
            Log.ReusedAsCenterlineProjectionForOn(reuseId, bestId, rect.CombinedId);
            return reuseId;
        }

        int clId = nextNodeId++;
        var clNode = new GroundNode
        {
            Id = clId,
            Position = new LatLon(clLat, clLon),
            Type = GroundNodeType.TaxiwayIntersection,
            Origin = $"RunwayCrossing:centerline-projection@{rect.CombinedId} from #{bestId}",
        };
        layout.Nodes[clId] = clNode;
        coordIndex.Add(clLat, clLon, clId);

        layout.Edges.Add(
            new GroundEdge
            {
                Nodes = [bestNode, clNode],
                TaxiwayName = $"RWY{rect.CombinedId}:link",
                DistanceNm = GeoMath.DistanceNm(bestNode.Position, new LatLon(clLat, clLon)),
                Origin = $"RunwayCrossing:centerline-link@{rect.CombinedId} #{bestId}↔#{clId}",
            }
        );

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.ProjectedOntoCenterlineAsFtAlong(bestId, clId, alongTrack * GeoMath.FeetPerNm);
        }
        return clId;
    }

    /// <summary>
    /// Returns the id of an existing <see cref="GroundNodeType.TaxiwayIntersection"/> node within
    /// <paramref name="thresholdFt"/> of (<paramref name="lat"/>, <paramref name="lon"/>), excluding
    /// <paramref name="excludeId"/>; -1 if none. Used so the centerline projection can reuse a
    /// coincident node rather than create one. Mirrors the intersection-only domain the retired
    /// post-execute coincident-node merge operated on.
    /// </summary>
    private static int FindCoincidentIntersection(AirportGroundLayout layout, double lat, double lon, double thresholdFt, int excludeId)
    {
        int bestId = -1;
        double bestFt = double.MaxValue;
        var target = new LatLon(lat, lon);
        foreach ((int id, GroundNode? node) in layout.Nodes)
        {
            if ((id == excludeId) || (node.Type != GroundNodeType.TaxiwayIntersection))
            {
                continue;
            }

            double distFt = GeoMath.DistanceNm(node.Position, target) * GeoMath.FeetPerNm;
            if ((distFt <= thresholdFt) && (distFt < bestFt))
            {
                bestFt = distFt;
                bestId = id;
            }
        }

        return bestId;
    }

    /// <summary>
    /// Width-only hold-short distance from runway centerline (ft), the runway width standing in for the Aircraft Design Group.
    /// Read only by <see cref="BuildRunwayRectangle(GroundRunway)"/> for a runway with neither a stored resolved standoff
    /// (<see cref="GroundRunway.HoldShortStandoffFt"/>) nor an authored <c>holdShortDistance</c>, as in a layout serialised
    /// before the standoff was stored. The layout build resolves S by <see cref="HoldShortStandoff.BaseSeparationFt"/>,
    /// which also reads the runway's length, ILS category and elevation.
    /// </summary>
    internal static double HoldShortDistanceForWidth(double runwayWidthFt)
    {
        if (runwayWidthFt < 75.0)
        {
            return 125.0; // ADG I/II small GA
        }

        if (runwayWidthFt < 100.0)
        {
            return 150.0; // ADG II/III regional
        }

        if (runwayWidthFt < 150.0)
        {
            return 200.0; // ADG III narrow-body
        }

        if (runwayWidthFt < 200.0)
        {
            return 250.0; // ADG IV/V
        }

        return 280.0; // ADG V/VI wide body / CAT III
    }

    /// <summary>
    /// Starting from an HS node, walks along same-taxiway edges (through
    /// shape-point nodes, which may be off-runway) toward the runway centerline.
    /// Returns the node with the smallest cross-track distance to the centerline.
    /// </summary>
    private static int FindCenterlineNode(int hsNodeId, AirportGroundLayout layout, in RunwayRectangle rect, HashSet<int> onRunwaySet)
    {
        // Find which taxiway this hold-short is on
        string? hsTaxiway = null;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (edge.HasNode(hsNodeId) && !edge.IsRunwayCenterline)
            {
                hsTaxiway = edge.TaxiwayName;
                break;
            }
        }

        if (hsTaxiway is null)
        {
            LogFindCenterlineNoEdge(hsNodeId);
            return -1;
        }

        // BFS walk along same-taxiway edges toward the centerline.
        // Walk through all nodes (including off-runway shape-points) but
        // only consider on-runway nodes as centerline candidates.
        int bestId = -1;
        double bestCrossTrack = double.MaxValue;
        var visited = new HashSet<int> { hsNodeId };

        var queue = new Queue<int>();
        queue.Enqueue(hsNodeId);

        while (queue.Count > 0)
        {
            int current = queue.Dequeue();

            foreach (GroundEdge edge in layout.Edges)
            {
                if (edge.IsRunwayCenterline)
                {
                    continue;
                }

                if (!edge.HasNode(current))
                {
                    continue;
                }

                // Follow same-taxiway edges to stay on this taxiway's path
                if (edge.TaxiwayName != hsTaxiway)
                {
                    continue;
                }

                int nextId = edge.OtherNodeId(current);

                if (!visited.Add(nextId))
                {
                    continue;
                }

                if (!layout.Nodes.TryGetValue(nextId, out GroundNode? nextNode))
                {
                    continue;
                }

                double ct = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(nextNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading));

                LogFindCenterlineWalk(
                    hsNodeId,
                    nextId,
                    edge.TaxiwayName,
                    ct * GeoMath.FeetPerNm,
                    onRunwaySet.Contains(nextId),
                    bestId,
                    bestCrossTrack * GeoMath.FeetPerNm
                );

                // Only on-runway nodes are candidates for the centerline representative
                if (onRunwaySet.Contains(nextId) && (ct < bestCrossTrack))
                {
                    bestCrossTrack = ct;
                    bestId = nextId;
                }

                // Keep walking — the next node might be closer to centerline
                // Stop when we've crossed the centerline and are moving away
                // (cross-track increasing past the best), or hit a non-taxiway node
                if ((bestId != -1) && (ct > bestCrossTrack * 2))
                {
                    continue; // Don't enqueue — too far past centerline
                }

                queue.Enqueue(nextId);
            }
        }

        return bestId;
    }

    private static void LogFindCenterlineNoEdge(int hsNodeId) => Log.FindCenterlineHSNoTaxiwayEdgeFound(hsNodeId);

    private static void LogFindCenterlineWalk(
        int hsNodeId,
        int nextId,
        string taxiway,
        double crossTrackFt,
        bool onRunway,
        int bestId,
        double bestFt
    ) => Log.FindCenterlineHSWalkedToViaCrossTrack(hsNodeId, nextId, taxiway, crossTrackFt, onRunway, bestId, bestFt);

    /// <summary>
    /// Walks outward from the off-node along the same taxiway until a segment
    /// straddles the ideal hold-short distance, then interpolates and inserts
    /// a hold-short node there. Used when the boundary edge's off-node is
    /// still inside the FAA hold-short band — common at wide CAT III runways
    /// where the ideal distance is 250-280 ft from centerline. <paramref name="target"/> carries the crossing's
    /// centerline standoff D.
    /// </summary>
    private static BarPlacement FindHoldShortInsertionPoint(CrossingContext context, Crossing crossing, BarTarget target, ref int nextNodeId)
    {
        (AirportGroundLayout layout, _) = context;
        (RunwayRectangle rect, double idealNm, _) = target;
        (GroundEdge boundaryEdge, GroundNode startOnNode, GroundNode startOffNode) = crossing;
        string taxiwayName = boundaryEdge.TaxiwayName;
        GroundNode prevNode = startOnNode;
        GroundNode currentNode = startOffNode;
        GroundEdge lastEdge = boundaryEdge;
        var visited = new HashSet<int> { startOnNode.Id, startOffNode.Id };

        for (int hop = 0; hop < HoldShortWalkMaxHops; hop++)
        {
            double currentCrossNm = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(currentNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading)
            );

            if (currentCrossNm >= idealNm)
            {
                // lastEdge straddles the ideal band. Interpolate on it.
                return new BarPlacement(
                    InterpolateAndInsert(context, new Crossing(lastEdge, prevNode, currentNode), target, ref nextNodeId),
                    Fallback: null
                );
            }

            if (PickWalkContinuation(layout, new WalkStep(taxiwayName, prevNode, currentNode), visited, rect) is not { } next)
            {
                // Dead end: no same-taxiway continuation.
                return new BarPlacement(
                    Bar: null,
                    DeadEndFallback(context, new DeadEnd(prevNode, currentNode, lastEdge, taxiwayName), target, ref nextNodeId)
                );
            }

            prevNode = currentNode;
            currentNode = next.Far;
            lastEdge = next.Edge;
            visited.Add(next.Far.Id);
        }

        // Exhausted hop budget — fall back at the last reached node.
        return new BarPlacement(
            Bar: null,
            DeadEndFallback(context, new DeadEnd(prevNode, currentNode, lastEdge, taxiwayName), target, ref nextNodeId)
        );
    }

    /// <summary>
    /// The walker's next edge out of the step's current node: same taxiway, not the runway centerline, to a node not yet
    /// visited, the straightest continuation of the incoming hop, ties to the larger cross-track (more outward). Null at a
    /// dead end.
    /// </summary>
    internal static (GroundEdge Edge, GroundNode Far)? PickWalkContinuation(
        AirportGroundLayout layout,
        WalkStep step,
        HashSet<int> visited,
        in RunwayRectangle rect
    )
    {
        double incomingBearing = GeoMath.BearingTo(step.Prev.Position, step.Current.Position);
        (GroundEdge Edge, GroundNode Far)? best = null;
        double bestTurnDelta = double.MaxValue;
        double bestFarCross = -1.0;
        foreach (GroundEdge candidate in layout.Edges)
        {
            if (candidate.IsRunwayCenterline || !candidate.MatchesTaxiway(step.Taxiway) || !candidate.HasNode(step.Current.Id))
            {
                continue;
            }

            int farId = candidate.OtherNodeId(step.Current.Id);
            if (visited.Contains(farId) || !layout.Nodes.TryGetValue(farId, out GroundNode? farNode))
            {
                continue;
            }

            double turnDelta = Math.Abs(NormalizeBearingDelta(GeoMath.BearingTo(step.Current.Position, farNode.Position) - incomingBearing));
            double farCross = CrossTrackNm(rect, farNode.Position);
            if ((turnDelta < bestTurnDelta - 0.5) || ((Math.Abs(turnDelta - bestTurnDelta) <= 0.5) && (farCross > bestFarCross)))
            {
                bestTurnDelta = turnDelta;
                bestFarCross = farCross;
                best = (candidate, farNode);
            }
        }

        return best;
    }

    private static double CrossTrackNm(in RunwayRectangle rect, LatLon position) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading));

    /// <summary>
    /// Where the placement would seat a bar at <paramref name="idealNm"/> for <paramref name="crossing"/>, without
    /// changing the layout: the nodes the outward walk passes (the boundary edge's off-node when short of the ideal
    /// distance, and every hop short of the
    /// ideal distance) and the interpolated point, or a null point when the walk dead-ends first. Follows the same edges
    /// as <see cref="ProcessBoundaryEdge"/> and <see cref="FindHoldShortInsertionPoint"/>.
    /// </summary>
    private static (List<GroundNode> Passed, LatLon? Point) ProbeStandoffPoint(
        AirportGroundLayout layout,
        Crossing crossing,
        in RunwayRectangle rect,
        double idealNm
    )
    {
        (List<GroundNode> passed, (LatLon Near, LatLon Far)? straddle) = WalkToCrossTrack(layout, crossing, rect, idealNm);
        return (passed, (straddle is { } segment) ? InterpolateAtCrossTrack(rect, segment.Near, segment.Far, idealNm) : null);
    }

    /// <summary>
    /// The S point of <paramref name="crossing"/>'s outward walk: where the walk's segment that straddles the runway's base
    /// separation S reaches it, interpolated without the placement's clamp off the segment ends. Null when the walk
    /// dead-ends short of S.
    /// </summary>
    private static LatLon? ProbeSPoint(AirportGroundLayout layout, Crossing crossing, in RunwayRectangle rect)
    {
        if (WalkToCrossTrack(layout, crossing, rect, rect.HoldShortNm).Straddle is not { } segment)
        {
            return null;
        }

        double crossNear = CrossTrackNm(rect, segment.Near);
        double denom = CrossTrackNm(rect, segment.Far) - crossNear;
        double fraction = (Math.Abs(denom) < 1e-12) ? 1.0 : (rect.HoldShortNm - crossNear) / denom;
        return PointAlong(segment.Near, segment.Far, fraction);
    }

    /// <summary>
    /// The outward walk of <paramref name="crossing"/> to <paramref name="idealNm"/> from the centerline (the edges
    /// <see cref="ProbeStandoffPoint"/> follows): the nodes it passes short of that distance, and the segment that
    /// straddles it, or null when the walk dead-ends first.
    /// </summary>
    private static (List<GroundNode> Passed, (LatLon Near, LatLon Far)? Straddle) WalkToCrossTrack(
        AirportGroundLayout layout,
        Crossing crossing,
        in RunwayRectangle rect,
        double idealNm
    )
    {
        var passed = new List<GroundNode>();
        if (CrossTrackNm(rect, crossing.Off.Position) < idealNm)
        {
            passed.Add(crossing.Off);
        }

        GroundNode prev = crossing.On;
        GroundNode current = crossing.Off;
        var visited = new HashSet<int> { crossing.On.Id, crossing.Off.Id };
        for (int hop = 0; hop < HoldShortWalkMaxHops; hop++)
        {
            if (CrossTrackNm(rect, current.Position) >= idealNm)
            {
                return (passed, (prev.Position, current.Position));
            }

            if (PickWalkContinuation(layout, new WalkStep(crossing.Edge.TaxiwayName, prev, current), visited, rect) is not { } next)
            {
                return (passed, null);
            }

            prev = current;
            current = next.Far;
            visited.Add(current.Id);
            if (CrossTrackNm(rect, current.Position) < idealNm)
            {
                passed.Add(current);
            }
        }

        return (passed, null);
    }

    /// <summary>
    /// The point between <paramref name="near"/> and <paramref name="far"/> at <paramref name="idealNm"/> from the
    /// centerline, as the placement interpolates it.
    /// </summary>
    private static LatLon InterpolateAtCrossTrack(in RunwayRectangle rect, LatLon near, LatLon far, double idealNm)
    {
        double crossNear = CrossTrackNm(rect, near);
        double denom = CrossTrackNm(rect, far) - crossNear;
        double fraction = (Math.Abs(denom) < 1e-12) ? MaxEdgeFraction : Math.Clamp((idealNm - crossNear) / denom, MinEdgeFraction, MaxEdgeFraction);
        return PointAlong(near, far, fraction);
    }

    /// <summary>
    /// Where along a segment (0 at its near node, 1 at its far node) a minted hold-short node goes, from the raw
    /// interpolation <paramref name="rawFraction"/>. The fraction is clamped to 0.01-0.99, off the endpoints, except for a
    /// bar seated on paint (<paramref name="onPaint"/>) whose snap point lies within the clamp of an endpoint refused for
    /// reuse (<see cref="IsReusableAt"/>): that bar is minted on its snap point.
    /// </summary>
    internal static double MintFraction(double rawFraction, bool onPaint, bool nearRefused, bool farRefused)
    {
        bool onPaintNearTheNearEnd = onPaint && nearRefused && (rawFraction >= 0.0) && (rawFraction < MinEdgeFraction);
        bool onPaintNearTheFarEnd = onPaint && farRefused && (rawFraction > MaxEdgeFraction) && (rawFraction <= 1.0);
        return (onPaintNearTheNearEnd || onPaintNearTheFarEnd) ? rawFraction : Math.Clamp(rawFraction, MinEdgeFraction, MaxEdgeFraction);
    }

    /// <summary>
    /// Clears the mint point at <paramref name="fraction"/> (0 at <paramref name="from"/>, 1 at <paramref name="to"/>) of an
    /// edge end it lies within <see cref="GeometricAdmissibility.NoOpEdgeThresholdNm"/> of, moving it along the edge to
    /// <see cref="MintEndClearanceFt"/> past that threshold, and reports how far (ft) a far-end move went. A bar minted that
    /// close to a node leaves an edge the pathfinder reads as a zero-length no-op
    /// (<see cref="GeometricAdmissibility.IsNoOpEdge"/>), which blocks every route that starts on the bar. An edge too short
    /// to hold a point clear of both ends keeps the fraction it was given.
    /// </summary>
    internal static (double Fraction, double FarEndMoveFt) ClearOfEdgeEnds(
        LatLon from,
        LatLon to,
        double fraction,
        string taxiwayName,
        RunwayIdentifier runwayId
    )
    {
        double clearanceNm = GeometricAdmissibility.NoOpEdgeThresholdNm + (MintEndClearanceFt / GeoMath.FeetPerNm);
        double lengthNm = GeoMath.DistanceNm(from, to);
        if (lengthNm < (2.0 * clearanceNm))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.RunwayCrossingAtEdgeOfFt(taxiwayName, runwayId, lengthNm * GeoMath.FeetPerNm, clearanceNm * GeoMath.FeetPerNm, fraction);
            }
            return (fraction, 0.0);
        }

        LatLon mint = Along(from, to, fraction);
        if (GeoMath.DistanceNm(from, mint) < GeometricAdmissibility.NoOpEdgeThresholdNm)
        {
            return (clearanceNm / lengthNm, 0.0);
        }

        if (GeoMath.DistanceNm(mint, to) < GeometricAdmissibility.NoOpEdgeThresholdNm)
        {
            double floored = 1.0 - (clearanceNm / lengthNm);
            return (floored, GeoMath.DistanceNm(mint, Along(from, to, floored)) * GeoMath.FeetPerNm);
        }

        return (fraction, 0.0);
    }

    /// <summary>The point <paramref name="fraction"/> of the way from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static LatLon Along(LatLon from, LatLon to, double fraction) =>
        new(from.Lat + (fraction * (to.Lat - from.Lat)), from.Lon + (fraction * (to.Lon - from.Lon)));

    /// <summary>
    /// Interpolates a hold-short node on <paramref name="segment"/>'s edge between its near node (toward the runway) and
    /// its far node at <paramref name="target"/>'s ideal cross-track distance. A paint-paired bar takes an endpoint that is a
    /// shape point beside its paint (<see cref="TrySeatOnNearbyNode"/>). If the ideal lies within
    /// <see cref="HoldShortSnapFt"/> of either endpoint, upgrades that endpoint in place; a paint-paired bar refuses an
    /// endpoint on the runway side of the paint and mints on the paint (<see cref="MintFraction"/>). Returns the bar's
    /// node, or null when the segment has no extent across the runway to interpolate on.
    /// </summary>
    private static GroundNode? InterpolateAndInsert(CrossingContext context, Crossing segment, BarTarget target, ref int nextNodeId)
    {
        (AirportGroundLayout layout, CoordinateIndex coordIndex) = context;
        (RunwayRectangle rect, double idealNm, _) = target;
        (GroundEdge edge, GroundNode nearNode, GroundNode farNode) = segment;
        double crossNearFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(nearNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading))
            * GeoMath.FeetPerNm;
        double crossFarFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(farNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading))
            * GeoMath.FeetPerNm;
        double idealFt = idealNm * GeoMath.FeetPerNm;

        bool nearReusable = IsReusableAt(target, nearNode, crossNearFt);
        bool farReusable = IsReusableAt(target, farNode, crossFarFt);

        // Prefer seating the bar on an endpoint: a shape point beside the paint, else one the target can reuse.
        if (
            TrySeatOnNearbyNode(context, target, nearNode, crossNearFt, ref nextNodeId)
            || (nearReusable && TryUpgradeToHoldShort(nearNode, rect, layout))
        )
        {
            return nearNode;
        }

        if (
            TrySeatOnNearbyNode(context, target, farNode, crossFarFt, ref nextNodeId) || (farReusable && TryUpgradeToHoldShort(farNode, rect, layout))
        )
        {
            return farNode;
        }

        double denom = crossFarFt - crossNearFt;
        if (Math.Abs(denom) < 1e-9)
        {
            return null;
        }

        double mintedFraction = MintFraction(
            (idealFt - crossNearFt) / denom,
            onPaint: target.SnapPoint is not null,
            nearRefused: !nearReusable,
            farRefused: !farReusable
        );
        (double fraction, double farEndMoveFt) = ClearOfEdgeEnds(
            nearNode.Position,
            farNode.Position,
            mintedFraction,
            edge.TaxiwayName,
            rect.CombinedId
        );
        if ((farEndMoveFt > 0.0) && (target.SnapPoint is not null) && (ReuseDistanceFt(target, farNode, crossFarFt) <= PaintRunwaySideToleranceFt))
        {
            Log.RunwayCrossingWalkerAtTheBar(edge.TaxiwayName, rect.CombinedId, farEndMoveFt, farNode.Id, PaintRunwaySideToleranceFt);
        }
        double hsLat = nearNode.Position.Lat + fraction * (farNode.Position.Lat - nearNode.Position.Lat);
        double hsLon = nearNode.Position.Lon + fraction * (farNode.Position.Lon - nearNode.Position.Lon);

        int hsId = nextNodeId++;
        var hsNode = new GroundNode
        {
            Id = hsId,
            Position = new LatLon(hsLat, hsLon),
            Type = GroundNodeType.RunwayHoldShort,
            RunwayId = rect.CombinedId,
            Origin = $"RunwayCrossing:hold-short@{rect.CombinedId}",
        };
        layout.Nodes[hsId] = hsNode;
        coordIndex.Add(hsLat, hsLon, hsId);

        SplitEdgeAtOneNode(layout, edge, hsNode);
        SplitTwinEdgesAtNode(layout, edge, hsNode, rect);

        Log.RunwayCrossingWalkerBoundaryAtHold(edge.TaxiwayName, rect.CombinedId, hsId, hsLat, hsLon);
        return hsNode;
    }

    /// <summary>
    /// Upgrades an existing non-junction, non-HS node to a RunwayHoldShort for
    /// the given runway. Returns false if the node is already HS or is a junction
    /// between multiple taxiways (upgrading would block other taxi paths).
    /// </summary>
    private static bool TryUpgradeToHoldShort(GroundNode node, in RunwayRectangle rect, AirportGroundLayout layout)
    {
        if (node.Type == GroundNodeType.RunwayHoldShort)
        {
            return true; // already HS for this or another runway — nothing to do
        }

        if (HasMultipleTaxiwayConnections(node.Id, layout))
        {
            return false;
        }

        node.Type = GroundNodeType.RunwayHoldShort;
        node.RunwayId = rect.CombinedId;
        Log.UpgradedNodeToHoldShortFor(node.Id, rect.CombinedId);
        return true;
    }

    /// <summary>
    /// Dead-end fallback: the walker couldn't reach the ideal hold-short distance.
    /// Prefer upgrading the farthest reached node (currentNode) in place. If that
    /// node is a junction, try upgrading prevNode. Only split and interpolate as a
    /// last resort. A bar placed short of the junction where the taxiway meets another
    /// one is returned so <see cref="DropRedundantFallbackBars"/> can drop it when the
    /// junction's other routes all reach a bar of the runway.
    /// </summary>
    private static FallbackBar? DeadEndFallback(CrossingContext context, DeadEnd deadEnd, BarTarget target, ref int nextNodeId)
    {
        (AirportGroundLayout layout, CoordinateIndex coordIndex) = context;
        (RunwayRectangle rect, double idealNm, _) = target;
        (GroundNode prevNode, GroundNode currentNode, GroundEdge lastEdge, string taxiwayName) = deadEnd;
        double idealFt = idealNm * GeoMath.FeetPerNm;
        double currentCrossFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(currentNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading))
            * GeoMath.FeetPerNm;

        // Best outcome: upgrade the farthest reached node (it's closest to ideal). It serves this taxiway only, so no other
        // taxiway joins there.
        if (TryUpgradeToHoldShort(currentNode, rect, layout))
        {
            LogDeadEndUpgraded(currentNode.Id, rect.CombinedId, taxiwayName, idealFt, currentCrossFt);
            return null;
        }

        // Second choice: upgrade prevNode if it's within reuse tolerance of ideal
        double prevCrossFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(prevNode.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading))
            * GeoMath.FeetPerNm;
        GroundNodeType prevType = prevNode.Type;
        if (Math.Abs(prevCrossFt - idealFt) <= HoldShortSnapFt && TryUpgradeToHoldShort(prevNode, rect, layout))
        {
            LogDeadEndUpgradedPrev(prevNode.Id, rect.CombinedId, taxiwayName, idealFt, prevCrossFt);
            return (prevType == GroundNodeType.RunwayHoldShort)
                ? null
                : new FallbackBar(prevNode, currentNode, rect, prevType, Split: null, RuleCeilingFt(rect));
        }

        // Last resort: interpolate 25 ft before the dead-end on the last edge.
        // But skip if either endpoint is a junction — splitting a junction-to-junction
        // edge creates near-coincident nodes that get collapsed by fillet merge.
        bool nearIsJunction = HasMultipleTaxiwayConnections(prevNode.Id, layout);
        bool farIsJunction = HasMultipleTaxiwayConnections(currentNode.Id, layout);
        double edgeLengthFt = GeoMath.DistanceNm(prevNode.Position, currentNode.Position) * GeoMath.FeetPerNm;
        if (nearIsJunction && farIsJunction)
        {
            Log.HoldShortDeadEndOnFor(taxiwayName, rect.CombinedId, edgeLengthFt);
            return null;
        }

        double backoffFraction = Math.Clamp(1.0 - (HoldShortFallbackBufferFt / edgeLengthFt), 0.01, 0.99);
        backoffFraction = ClearOfEdgeEnds(prevNode.Position, currentNode.Position, backoffFraction, taxiwayName, rect.CombinedId).Fraction;
        double hsLat = prevNode.Position.Lat + backoffFraction * (currentNode.Position.Lat - prevNode.Position.Lat);
        double hsLon = prevNode.Position.Lon + backoffFraction * (currentNode.Position.Lon - prevNode.Position.Lon);

        int hsId = nextNodeId++;
        var hsNode = new GroundNode
        {
            Id = hsId,
            Position = new LatLon(hsLat, hsLon),
            Type = GroundNodeType.RunwayHoldShort,
            RunwayId = rect.CombinedId,
            Origin = $"RunwayCrossing:hold-short@{rect.CombinedId}",
        };
        layout.Nodes[hsId] = hsNode;
        coordIndex.Add(hsLat, hsLon, hsId);

        int lastEdgeIndex = layout.Edges.IndexOf(lastEdge);
        GroundEdge? successor = (lastEdgeIndex + 1 < layout.Edges.Count) ? layout.Edges[lastEdgeIndex + 1] : null;
        SplitEdgeAtOneNode(layout, lastEdge, hsNode);

        Log.HoldShortJunctionClampOnFor(taxiwayName, rect.CombinedId, idealFt, currentCrossFt);
        return new FallbackBar(
            hsNode,
            currentNode,
            rect,
            GroundNodeType.TaxiwayIntersection,
            new SplitEdgeRecord(lastEdge, successor),
            RuleCeilingFt(rect)
        );
    }

    private static void LogDeadEndUpgraded(int nodeId, RunwayIdentifier runway, string taxiway, double idealFt, double actualFt) =>
        Log.HoldShortDeadEndUpgradedFor(nodeId, runway, taxiway, idealFt, actualFt);

    private static void LogDeadEndUpgradedPrev(int nodeId, RunwayIdentifier runway, string taxiway, double idealFt, double actualFt) =>
        Log.HoldShortDeadEndUpgradedPrev(nodeId, runway, taxiway, idealFt, actualFt);

    /// <summary>
    /// Drops each dead-end fallback bar whose junction needs no bar of its own: every route out of the junction, other
    /// than back down the branch to the bar and onto the runway, reaches another bar of the runway within the holding
    /// distance. OAK P ends at J, whose 28R bar is a few feet on. Runs once every runway's bars are placed, so the verdict
    /// does not depend on the order runways and taxiways were processed in; a fallback bar never counts as the bar a
    /// route reaches. A dropped bar reverts to the node it was, keeping every node id. A route is judged against the ceiling
    /// of the taxiway it walks along (<see cref="EscapeCeilingFt"/>, from <paramref name="paintByTaxiway"/>).
    /// </summary>
    internal static void DropRedundantFallbackBars(
        AirportGroundLayout layout,
        List<FallbackBar> fallbackBars,
        IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> paintByTaxiway
    )
    {
        if (fallbackBars.Count == 0)
        {
            return;
        }

        Dictionary<int, List<GroundEdge>> adjacency = BuildTaxiwayAdjacency(layout);
        var fallbackIds = new HashSet<int>(fallbackBars.Select(fallback => fallback.Bar.Id));
        foreach (FallbackBar fallback in fallbackBars)
        {
            if (!EveryRouteOutReachesBar(fallback, adjacency, fallbackIds, paintByTaxiway))
            {
                Log.HoldShortDeadEndBarFor(fallback.Bar.Id, fallback.Rect.CombinedId, fallback.Junction.Id);
                continue;
            }

            RemoveFallbackBar(layout, fallback);
            Log.HoldShortDeadEndBarFor2(fallback.Bar.Id, fallback.Rect.CombinedId, fallback.Junction.Id);
        }
    }

    /// <summary>
    /// Undoes a fallback bar: a node upgraded in place gets its type back; a node the fallback split into an edge is
    /// removed and the edge restored whole, so the graph is the one no bar was placed on (the node's id stays unused).
    /// When a later split took one of the halves, the node stays as a plain taxiway node instead.
    /// </summary>
    private static void RemoveFallbackBar(AirportGroundLayout layout, FallbackBar fallback)
    {
        GroundNode bar = fallback.Bar;
        bar.Type = fallback.PreviousType;
        bar.RunwayId = null;
        if (fallback.Split is not { } split)
        {
            return;
        }

        List<GroundEdge> halves = [.. layout.Edges.Where(edge => edge.HasNode(bar.Id))];
        bool halvesIntact =
            (halves.Count == 2)
            && halves.All(half => half.HasNode(split.Edge.Nodes[0].Id) || half.HasNode(split.Edge.Nodes[1].Id))
            && (halves[0].OtherNodeId(bar.Id) != halves[1].OtherNodeId(bar.Id));
        if (!halvesIntact)
        {
            return;
        }

        foreach (GroundEdge half in halves)
        {
            layout.Edges.Remove(half);
        }

        int successorIndex = (split.Successor is { } successor) ? layout.Edges.IndexOf(successor) : -1;
        layout.Edges.Insert((successorIndex >= 0) ? successorIndex : layout.Edges.Count, split.Edge);
        layout.Nodes.Remove(bar.Id);
    }

    /// <summary>Every node's non-centerline edges (node adjacency lists are not wired up until after crossing detection).</summary>
    private static Dictionary<int, List<GroundEdge>> BuildTaxiwayAdjacency(AirportGroundLayout layout)
    {
        var adjacency = new Dictionary<int, List<GroundEdge>>();
        foreach (GroundEdge edge in layout.Edges)
        {
            if (edge.IsRunwayCenterline)
            {
                continue;
            }

            foreach (GroundNode node in edge.Nodes)
            {
                if (!adjacency.TryGetValue(node.Id, out List<GroundEdge>? edges))
                {
                    edges = [];
                    adjacency[node.Id] = edges;
                }

                edges.Add(edge);
            }
        }

        return adjacency;
    }

    /// <summary>
    /// Shortest-path walk out of the fallback's junction, not back to its bar: true when every route stops at a bar of
    /// the runway (not another fallback bar), on the runway, or at a dead end before passing the holding distance or the
    /// holding distance's worth of taxiing. A node is judged against the ceiling of the taxiway of every edge it is reached
    /// along (the junction itself against the rule's), so a step along a painted taxiway raises the ceiling for that edge
    /// alone; the distance budget is judged on the nearest arrival.
    /// </summary>
    private static bool EveryRouteOutReachesBar(
        FallbackBar fallback,
        Dictionary<int, List<GroundEdge>> adjacency,
        HashSet<int> fallbackIds,
        IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> paintByTaxiway
    )
    {
        var walk = new RouteWalk(fallback, fallbackIds, paintByTaxiway);
        walk.Frontier.Enqueue((fallback.Junction, []), 0);
        while (walk.Frontier.TryDequeue(out (GroundNode Node, IReadOnlyList<string> StepTaxiways) entry, out double distFt))
        {
            if (!walk.Expand(entry, distFt, adjacency))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The walk out of a fallback junction (<see cref="EveryRouteOutReachesBar"/>): the fallback bar and the paint its
    /// runway's ceilings are raised by, the nearest distance known for each node reached, the frontier still to expand and
    /// the fallback bars a route may not stop at.
    /// </summary>
    private sealed class RouteWalk(
        FallbackBar fallback,
        HashSet<int> fallbackIds,
        IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> paintByTaxiway
    )
    {
        public Dictionary<int, double> BestFt { get; } = new() { [fallback.Junction.Id] = 0 };

        public PriorityQueue<(GroundNode Node, IReadOnlyList<string> StepTaxiways), double> Frontier { get; } = new();

        /// <summary>
        /// Judges one arrival and expands it: false when some route out of the junction passes the holding distance without a
        /// bar (<see cref="ClassifyRouteNode"/>), else true.
        /// </summary>
        /// <param name="entry">The node dequeued and the taxiway names of the edge the walk reached it along.</param>
        /// <param name="distFt">The distance along the walk to it (ft).</param>
        /// <param name="adjacency">Each node's non-centerline edges.</param>
        /// <returns>False when a route out escapes.</returns>
        public bool Expand((GroundNode Node, IReadOnlyList<string> StepTaxiways) entry, double distFt, Dictionary<int, List<GroundEdge>> adjacency)
        {
            GroundNode node = entry.Node;
            if (distFt > BestFt[node.Id])
            {
                return true;
            }

            RouteNode verdict = ClassifyRouteNode(fallback, node, distFt, new RouteStep(entry.StepTaxiways, paintByTaxiway), fallbackIds);
            if (verdict == RouteNode.Escapes)
            {
                return false;
            }

            if (verdict == RouteNode.Closed)
            {
                Log.RouteOutOfJunctionEndsAt(fallback.Junction.Id, node.Id, node.Type, distFt);
                return true;
            }

            foreach (GroundEdge edge in adjacency.GetValueOrDefault(node.Id, []))
            {
                if (!Relax(node, edge, distFt))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Relaxes one edge out of <paramref name="node"/>: false when the step shows a route past the ceiling.</summary>
        /// <param name="node">The node the walk is expanding.</param>
        /// <param name="edge">One of its edges.</param>
        /// <param name="distFt">The distance along the walk to <paramref name="node"/> (ft).</param>
        /// <returns>False when the node the edge leads to escapes.</returns>
        private bool Relax(GroundNode node, GroundEdge edge, double distFt)
        {
            GroundNode next = edge.OtherNode(node);
            bool backToBar = (node.Id == fallback.Junction.Id) && (next.Id == fallback.Bar.Id);
            if (backToBar)
            {
                return true;
            }

            // Every edge judges the node it leads to, before the walk decides whether that arrival is the nearest one: a node
            // first reached along a taxiway whose ceiling it stays inside still escapes along a later edge whose taxiway's
            // ceiling it has passed, whichever arrival is nearest.
            if (StepEscapes(fallback, next, edge, fallbackIds, paintByTaxiway))
            {
                return false;
            }

            double nextFt = distFt + (edge.DistanceNm * GeoMath.FeetPerNm);
            if (BestFt.TryGetValue(next.Id, out double knownFt) && (knownFt <= nextFt))
            {
                return true;
            }

            BestFt[next.Id] = nextFt;
            Frontier.Enqueue((next, StepTaxiways(edge)), nextFt);
            return true;
        }
    }

    internal enum RouteNode
    {
        Open,
        Closed,
        Escapes,
    }

    internal static RouteNode ClassifyRouteNode(FallbackBar fallback, GroundNode node, double distFt, RouteStep step, HashSet<int> fallbackIds)
    {
        RunwayRectangle rect = fallback.Rect;
        if ((node.Id != fallback.Junction.Id) && IsOnRunway(node.Position, rect))
        {
            return RouteNode.Closed;
        }

        // The budget binds before the bar: a bar farther along than the holding distance is not the junction's marking.
        // The holding distance here is the ceiling of the taxiway the step walks along (EscapeCeilingFt): the angle term's,
        // S + W_twy / 2, since an angled bar sits out to it, raised to the farthest bar of the runway seated on paint on that
        // same taxiway. A far painted bar on another taxiway of the runway never raises it.
        double holdingFt = EscapeCeilingFt(rect.CombinedId, step.Taxiways, step.PaintByTaxiway, fallback.CeilingFt);
        if (distFt > holdingFt)
        {
            return RouteNode.Escapes;
        }

        if (IsRunwayBarOf(rect, node) && !fallbackIds.Contains(node.Id))
        {
            return RouteNode.Closed;
        }

        // A node between S and an angled bar at D is still inside the holding area along its taxiway, so it escapes only past the ceiling.
        return BeyondCeilingAcrossTrack(rect, node, holdingFt) ? RouteNode.Escapes : RouteNode.Open;
    }

    /// <summary>
    /// Whether the walk's step to <paramref name="next"/> along <paramref name="edge"/> shows a route out of the junction past
    /// the holding distance: the ceiling of that edge's taxiway (<see cref="EscapeCeilingFt"/>), judged on a node the walk
    /// does not stop at short of it (on the runway or at a bar of it that is no fallback's).
    /// </summary>
    private static bool StepEscapes(
        FallbackBar fallback,
        GroundNode next,
        GroundEdge edge,
        HashSet<int> fallbackIds,
        IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> paintByTaxiway
    )
    {
        bool stopsFirst =
            ((next.Id != fallback.Junction.Id) && IsOnRunway(next.Position, fallback.Rect))
            || (IsRunwayBarOf(fallback.Rect, next) && !fallbackIds.Contains(next.Id));
        if (stopsFirst)
        {
            return false;
        }

        double ceilingFt = EscapeCeilingFt(fallback.Rect.CombinedId, StepTaxiways(edge), paintByTaxiway, fallback.CeilingFt);
        return BeyondCeilingAcrossTrack(fallback.Rect, next, ceilingFt);
    }

    /// <summary>Whether <paramref name="node"/> stands at or beyond <paramref name="ceilingFt"/> from the runway's centreline.</summary>
    private static bool BeyondCeilingAcrossTrack(in RunwayRectangle rect, GroundNode node, double ceilingFt)
    {
        double crossFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(node.Position, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading)) * GeoMath.FeetPerNm;
        return crossFt >= ceilingFt - AirportGroundLayout.HoldingDistanceToleranceFt;
    }

    /// <summary>Whether <paramref name="node"/> is a runway hold-short bar node of <paramref name="rect"/>'s runway.</summary>
    private static bool IsRunwayBarOf(in RunwayRectangle rect, GroundNode node) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } id) && id.Equals(rect.CombinedId);

    /// <summary>The rule's holding-distance ceiling for a fallback bar, feet: the angle term's, S + W_twy / 2.</summary>
    internal static double RuleCeilingFt(in RunwayRectangle rect) =>
        (rect.HoldShortNm * GeoMath.FeetPerNm) + (HoldShortStandoff.TaxiwayWidthProxyFt(RunwayWidthFt(rect)) / 2.0);

    /// <summary>
    /// The farthest D_paint of each runway's bars seated on paint, per taxiway the bar was seated for (the key's taxiway upper
    /// case; a bar with no taxiway name is left out), for <see cref="EscapeCeilingFt"/>.
    /// </summary>
    internal static Dictionary<(RunwayIdentifier Runway, string Taxiway), double> PaintFtByTaxiway(IEnumerable<SnappedBar> snappedBars)
    {
        var paintByTaxiway = new Dictionary<(RunwayIdentifier Runway, string Taxiway), double>();
        foreach (SnappedBar snapped in snappedBars.Where(snapped => snapped.Taxiway.Length > 0))
        {
            (RunwayIdentifier, string) key = (snapped.Rect.CombinedId, snapped.Taxiway.ToUpperInvariant());
            paintByTaxiway[key] = Math.Max(paintByTaxiway.GetValueOrDefault(key), snapped.PaintFt);
        }

        return paintByTaxiway;
    }

    /// <summary>
    /// The holding distance (ft) a step along a taxiway is judged against, out from <paramref name="runway"/>: the rule's
    /// ceiling (<paramref name="ruleCeilingFt"/>, S + W_twy / 2) raised to the farthest bar of the runway seated on paint on
    /// one of <paramref name="stepTaxiways"/> (<see cref="PaintFtByTaxiway"/>), so a route that reaches such a bar beyond the
    /// rule's ceiling is judged against it. A far painted bar on another taxiway never raises it; an empty name matches nothing.
    /// </summary>
    internal static double EscapeCeilingFt(
        RunwayIdentifier runway,
        IReadOnlyList<string> stepTaxiways,
        IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> paintByTaxiway,
        double ruleCeilingFt
    )
    {
        double ceilingFt = ruleCeilingFt;
        foreach (string taxiway in stepTaxiways.Where(taxiway => taxiway.Length > 0))
        {
            if (paintByTaxiway.TryGetValue((runway, taxiway.ToUpperInvariant()), out double paintFt))
            {
                ceilingFt = Math.Max(ceilingFt, paintFt);
            }
        }

        return ceilingFt;
    }

    /// <summary>
    /// The taxiway names a step along <paramref name="edge"/> walks: each of a fillet arc's names (its joined display name,
    /// "A - B", matches no bar), else the edge's own name.
    /// </summary>
    internal static IReadOnlyList<string> StepTaxiways(IGroundEdge edge) => (edge is GroundArc arc) ? arc.TaxiwayNames : [edge.TaxiwayName];

    /// <summary>Normalizes a bearing delta in degrees to the range (-180, 180].</summary>
    private static double NormalizeBearingDelta(double deltaDeg)
    {
        double d = deltaDeg % 360.0;
        if (d > 180.0)
        {
            d -= 360.0;
        }
        else if (d <= -180.0)
        {
            d += 360.0;
        }

        return d;
    }

    /// <summary>
    /// Returns true if the node has edges connecting to more than one distinct
    /// non-runway taxiway, making it a junction that shouldn't be reused as hold-short.
    /// Checks layout.Edges directly because node adjacency lists (GroundNode.Edges)
    /// are not populated until after crossing detection completes.
    /// </summary>
    private static bool HasMultipleTaxiwayConnections(int nodeId, AirportGroundLayout layout)
    {
        string? firstTaxiway = null;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (!edge.HasNode(nodeId))
            {
                continue;
            }

            if (edge.IsRunwayCenterline)
            {
                continue;
            }

            if (firstTaxiway is null)
            {
                firstTaxiway = edge.TaxiwayName;
            }
            else if (!edge.MatchesTaxiway(firstTaxiway))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Splits at the bar node every other non-centreline edge that draws <paramref name="barredEdge"/>'s pavement again: one
    /// joining the same two nodes, or one of another name that passes the bar (<see cref="PassesBar"/>) in the barred edge's
    /// direction (<see cref="RunsAlong"/>), not one that crosses it at a junction beside the bar. So a taxiway the vNAS map
    /// draws under two names cannot route around the bar on the name the bar was not seated for. The twins are collected before
    /// any split, so removing one from <see cref="AirportGroundLayout.Edges"/> never disturbs the walk. Touches only
    /// <see cref="AirportGroundLayout.Edges"/>: node adjacency lists are stale until the caller runs
    /// <see cref="AirportGroundLayout.RebuildAdjacencyLists"/>.
    /// </summary>
    private static void SplitTwinEdgesAtNode(AirportGroundLayout layout, GroundEdge barredEdge, GroundNode hsNode, RunwayRectangle rect)
    {
        int firstId = barredEdge.Nodes[0].Id;
        int secondId = barredEdge.Nodes[1].Id;
        List<GroundEdge> twins =
        [
            .. layout.Edges.Where(edge =>
                !edge.IsRunwayCenterline
                && (
                    (edge.HasNode(firstId) && edge.HasNode(secondId))
                    || ((edge.TaxiwayName != barredEdge.TaxiwayName) && PassesBar(edge, hsNode, rect) && RunsAlong(edge, barredEdge))
                )
            ),
        ];

        List<string> split = [];
        foreach (GroundEdge twin in twins)
        {
            SplitEdgeAtOneNode(layout, twin, hsNode);
            split.Add(twin.TaxiwayName);
        }

        if (split.Count > 0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.RunwayCrossingSplitTwinEdgeS(string.Join("|", split), firstId, secondId, hsNode.Id);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="edge"/> runs past the bar <paramref name="bar"/>: within <see cref="HoldShortSnapFt"/> of it, one
    /// end nearer the runway than the bar and the other farther, with neither end already a bar of the runway.
    /// </summary>
    private static bool PassesBar(GroundEdge edge, GroundNode bar, in RunwayRectangle rect)
    {
        (GroundNode first, GroundNode second) = (edge.Nodes[0], edge.Nodes[1]);
        if (IsBarOf(first, rect) || IsBarOf(second, rect))
        {
            return false;
        }

        double barNm = CrossTrackNm(rect, bar.Position);
        (double firstNm, double secondNm) = (CrossTrackNm(rect, first.Position), CrossTrackNm(rect, second.Position));
        return (Math.Min(firstNm, secondNm) < barNm)
            && (Math.Max(firstNm, secondNm) > barNm)
            && (GeoMath.DistanceToSegmentFt(bar.Position, first.Position, second.Position) <= HoldShortSnapFt);
    }

    /// <summary>Whether the two straight edges point the same way within <see cref="TwinDirectionToleranceDeg"/>, either way round.</summary>
    private static bool RunsAlong(GroundEdge edge, GroundEdge other)
    {
        double apartDeg = GeoMath.AbsBearingDifference(
            GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position),
            GeoMath.BearingTo(other.Nodes[0].Position, other.Nodes[1].Position)
        );
        return Math.Min(apartDeg, 180.0 - apartDeg) <= TwinDirectionToleranceDeg;
    }

    /// <summary>
    /// Splits an edge into two segments through one intermediate node.
    /// Replaces: from-to with from-mid, mid-to.
    /// Touches only <see cref="AirportGroundLayout.Edges"/>: node adjacency lists are stale until the caller runs
    /// <see cref="AirportGroundLayout.RebuildAdjacencyLists"/> (the parse does so in its Step 7).
    /// </summary>
    internal static void SplitEdgeAtOneNode(AirportGroundLayout layout, GroundEdge edge, GroundNode midNode)
    {
        layout.Edges.Remove(edge);

        GroundNode nodeA = edge.Nodes[0];
        GroundNode nodeB = edge.Nodes[1];

        var edgeA = new GroundEdge
        {
            Nodes = [nodeA, midNode],
            TaxiwayName = edge.TaxiwayName,
            DistanceNm = GeoMath.DistanceNm(nodeA.Position, midNode.Position),
            Origin = $"RunwayCrossing:split-edge({edge.Origin ?? edge.TaxiwayName})",
        };

        var edgeB = new GroundEdge
        {
            Nodes = [midNode, nodeB],
            TaxiwayName = edge.TaxiwayName,
            DistanceNm = GeoMath.DistanceNm(midNode.Position, nodeB.Position),
            Origin = $"RunwayCrossing:split-edge({edge.Origin ?? edge.TaxiwayName})",
        };

        layout.Edges.Add(edgeA);
        layout.Edges.Add(edgeB);
        // Node adjacency lists are wired up in GeoJsonParser Step 7.
    }
}

/// <summary>
/// Geometric representation of a runway as an oriented rectangle for node classification.
/// </summary>
internal readonly struct RunwayRectangle
{
    public required double RefLat { get; init; }
    public required double RefLon { get; init; }
    public required TrueHeading TrueHeading { get; init; }
    public required double LengthNm { get; init; }
    public required double HalfWidthNm { get; init; }
    public required double HoldShortNm { get; init; }
    public required RunwayIdentifier CombinedId { get; init; }
}

/// <summary>
/// What <see cref="RunwayCrossingDetector.DetectRunwayCrossings"/> found for one runway: its width, the base hold-short
/// separation S its bars were seated at (<see cref="HoldShortStandoff.BaseSeparationFt"/>), its junction fallback bars, its
/// bars seated on paint and how many of its crossings the planning pass had not seen, which were paired with paint at
/// seating (an earlier runway's bar split their boundary edge).
/// </summary>
internal readonly record struct RunwayCrossingResult(
    double WidthFt,
    double HoldShortStandoffFt,
    List<FallbackBar> FallbackBars,
    List<SnappedBar> SnappedBars,
    int UnplannedPaintCrossings
);

/// <summary>
/// A bar the dead-end fallback placed short of the holding distance on a taxiway that ends at a junction with another
/// taxiway, and what the node was before, so the bar can be dropped. <see cref="CeilingFt"/> is the rule's holding distance
/// a route out of the junction is judged against, before the paint on the route's taxiway raises it
/// (<see cref="RunwayCrossingDetector.EscapeCeilingFt"/>).
/// </summary>
internal readonly record struct FallbackBar(
    GroundNode Bar,
    GroundNode Junction,
    RunwayRectangle Rect,
    GroundNodeType PreviousType,
    SplitEdgeRecord? Split,
    double CeilingFt
);

/// <summary>A bar seated on a painted bar: its node, its runway's rectangle, D_paint in feet and the taxiway it was seated for.</summary>
internal readonly record struct SnappedBar(GroundNode Bar, RunwayRectangle Rect, double PaintFt, string Taxiway);

/// <summary>
/// A step of a route out of a fallback junction (<see cref="RunwayCrossingDetector.ClassifyRouteNode"/>): the taxiway names
/// of the edge it arrived along (<see cref="RunwayCrossingDetector.StepTaxiways"/>, none at the junction) and the paint
/// its ceiling is raised by (<see cref="RunwayCrossingDetector.PaintFtByTaxiway"/>).
/// </summary>
internal readonly record struct RouteStep(
    IReadOnlyList<string> Taxiways,
    IReadOnlyDictionary<(RunwayIdentifier Runway, string Taxiway), double> PaintByTaxiway
);

/// <summary>
/// Where <see cref="RunwayCrossingDetector"/> seated a crossing's bar (null when it seated none) and the fallback bar it
/// left, if any.
/// </summary>
internal readonly record struct BarPlacement(GroundNode? Bar, FallbackBar? Fallback);

/// <summary>
/// One runway's bar seating: the layout and its coordinate index, every planned runway, the runway's planned paint (null
/// with no videomap) and the fallback bars and paint-seated bars collected so far, and how many crossings the planning pass
/// had not seen (<see cref="RunwayCrossingResult.UnplannedPaintCrossings"/>).
/// </summary>
internal sealed record RunwaySeating(
    CrossingContext Context,
    IReadOnlyList<RunwayPlan> Runways,
    PlannedPaint? Paint,
    List<FallbackBar> FallbackBars,
    List<SnappedBar> SnappedBars
)
{
    public int UnplannedCrossings { get; set; }
}

/// <summary>
/// A runway planned for bar placement (<see cref="RunwayCrossingDetector.PlanRunways"/>): its feature, its parse-time
/// rectangle (carrying S), its navdata width, its base separation S in feet and its planned paint, null with no videomap.
/// </summary>
internal readonly record struct RunwayPlan(
    GeoJsonParser.RunwayFeature Feature,
    RunwayRectangle Rect,
    double WidthFt,
    double StandoffFt,
    PlannedPaint? Paint
);

/// <summary>
/// A runway's paint, planned before any bar was seated (<see cref="RunwayCrossingDetector.PairWithUncalibratedStandoff"/>):
/// what its crossings pair against, each boundary crossing's paint candidates by its node pair (on the runway, off it)
/// and taxiway, innermost first, and every runway planned with its uncalibrated S, the rule's or authored, which the pairing band is
/// judged from.
/// </summary>
internal sealed record PlannedPaint(
    PaintSource Source,
    IReadOnlyDictionary<(int OnId, int OffId, string Taxiway), IReadOnlyList<PaintPair>> Pairs,
    IReadOnlyList<RunwayPlan> UncalibratedRunways
);

/// <summary>Which pass computes a crossing's D_rule, for the log: pairing paint before any bar is seated, or seating.</summary>
internal enum StandoffPass
{
    Planning,
    Seating,
}

/// <summary>
/// A taxiway edge and its two ends, the one nearer the runway first: a boundary edge crossing a runway's edge (its node
/// on the runway, then its node off it), or a walk segment straddling the ideal distance.
/// </summary>
internal readonly record struct Crossing(GroundEdge Edge, GroundNode On, GroundNode Off);

/// <summary>
/// Where a crossing's bar goes: the runway's parse-time rectangle (carrying S), the ideal distance, nm, and for a bar seated
/// on paint its snap point, which an existing node must lie within the reuse tolerance of to be reused.
/// </summary>
internal readonly record struct BarTarget(RunwayRectangle Rect, double IdealNm, LatLon? SnapPoint);

/// <summary>The layout a crossing's bar is seated in and its coordinate index.</summary>
internal readonly record struct CrossingContext(AirportGroundLayout Layout, CoordinateIndex CoordIndex);

/// <summary>One step of the hold-short walker: the taxiway it follows, the node it came from and the node it is at.</summary>
internal readonly record struct WalkStep(string Taxiway, GroundNode Prev, GroundNode Current);

/// <summary>Where the hold-short walker stopped short of the holding distance: the last two nodes, the edge between them and the taxiway.</summary>
internal readonly record struct DeadEnd(GroundNode Prev, GroundNode Current, GroundEdge LastEdge, string Taxiway);

/// <summary>An edge the fallback split for its bar, and the edge that followed it in the layout's edge list (the order later passes see).</summary>
internal readonly record struct SplitEdgeRecord(GroundEdge Edge, GroundEdge? Successor);

internal static partial class RunwayCrossingDetectorLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Airport} runway {Runway}: S calibrated to {CalibratedFt:F1} ft, the median near end of {Count} paint-paired bars, "
            + "replacing the {Source} value {UncalibratedFt:F1} ft (rule {RuleFt:F1} ft)"
    )]
    internal static partial void RunwaySCalibratedToFtThe(
        this ILogger logger,
        string airport,
        string runway,
        double calibratedFt,
        int count,
        HoldShortStandoffSource source,
        double uncalibratedFt,
        double ruleFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Runway} crossing on {Taxiway} (node {On} to {Off}) was not in the"
            + " planning pass; pairing it at its uncalibrated D_rule={RuleFt:F1} ft"
    )]
    internal static partial void CrossingOnNodeToWasNot(this ILogger logger, RunwayIdentifier runway, string taxiway, int on, int off, double ruleFt);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Paint segment {Segment} passed over for {Runway} on {Taxiway}: the placement cannot seat the bar on it "
            + "(D_paint={PaintFt:F1} ft, {Off:F1} ft off)"
    )]
    internal static partial void PaintSegmentPassedOverForOn(
        this ILogger logger,
        int segment,
        RunwayIdentifier runway,
        string taxiway,
        double paintFt,
        double off
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Paint snap at {Airport} moves the {Runway} bar on {Taxiway} {MoveFt:F0} ft: D_rule={RuleFt:F1} ft, D_paint={PaintFt:F1} ft"
    )]
    internal static partial void PaintSnapAtMovesTheBar(
        this ILogger logger,
        string airport,
        RunwayIdentifier runway,
        string taxiway,
        double moveFt,
        double ruleFt,
        double paintFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short standoff ({Pass}) for {Runway} on {Taxiway}: D={IdealFt:F1} ft dropped to S, {Touch} touches the {Other} "
            + "holding area ({TouchFt:F1} ft from its centerline, S={OtherFt:F1} ft)"
    )]
    internal static partial void HoldShortStandoffForOnD(
        this ILogger logger,
        StandoffPass pass,
        RunwayIdentifier runway,
        string taxiway,
        double idealFt,
        string touch,
        RunwayIdentifier other,
        double touchFt,
        double otherFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short standoff ({Pass}) for {Runway} on {Taxiway}: D={IdealFt:F1} ft clamped to D′={ClampedFt:F1} ft, the path from S "
            + "enters the {Other} holding area at {EntryFt:F1} ft (its bound {BoundFt:F1} ft from its centerline, S={OtherFt:F1} ft) on "
            + "segment {Segment} ({SegmentFromFt:F1} → {SegmentToFt:F1} ft) at θ={SegmentAngle:F1}° to it"
    )]
    internal static partial void HoldShortStandoffForOnD2(
        this ILogger logger,
        StandoffPass pass,
        RunwayIdentifier runway,
        string taxiway,
        double idealFt,
        double clampedFt,
        RunwayIdentifier other,
        double entryFt,
        double boundFt,
        double otherFt,
        int segment,
        double segmentFromFt,
        double segmentToFt,
        double segmentAngle
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short standoff ({Pass}) for {Runway} on {Taxiway}: θ={Angle:F1}°, S={BaseFt:F1} ft, D={IdealFt:F1} ft"
    )]
    internal static partial void HoldShortStandoffGeometry(
        this ILogger logger,
        StandoffPass pass,
        RunwayIdentifier runway,
        string taxiway,
        double angle,
        double baseFt,
        double idealFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing: node {NodeId} not moved onto the {Runway} paint: the snap point is within {ThresholdFt} ft of a neighbour"
    )]
    internal static partial void RunwayCrossingNodeNotMovedOnto(this ILogger logger, int nodeId, RunwayIdentifier runway, double thresholdFt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Runway crossing: node {NodeId} becomes the {Runway} bar on its paint ({How})")]
    internal static partial void RunwayCrossingNodeBecomesTheBar(this ILogger logger, int nodeId, RunwayIdentifier runway, string how);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing: {Taxiway} boundary at {Runway} — hold-short node {NodeId} at ({Lat:F6}, {Lon:F6})"
    )]
    internal static partial void RunwayCrossingBoundaryAtHoldShort(
        this ILogger logger,
        string taxiway,
        RunwayIdentifier runway,
        int nodeId,
        double lat,
        double lon
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reused node {NodeId} as hold-short for {Runway} on {Taxiway}")]
    internal static partial void ReusedNodeAsHoldShortFor(this ILogger logger, int nodeId, RunwayIdentifier runway, string taxiway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Runway centerline edge: {From}->{To} on {Runway} ({DistFt:F0}ft)")]
    internal static partial void RunwayCenterlineEdgeOnFt(this ILogger logger, int from, int to, RunwayIdentifier runway, double distFt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reused #{ReuseId} as centerline projection for #{BestId} on {Runway}")]
    internal static partial void ReusedAsCenterlineProjectionForOn(this ILogger logger, int reuseId, int bestId, RunwayIdentifier runway);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Projected #{OnId} onto centerline as #{ClId} ({AlongFt:F0}ft along)")]
    internal static partial void ProjectedOntoCenterlineAsFtAlong(this ILogger logger, int onId, int clId, double alongFt);

    [LoggerMessage(Level = LogLevel.Debug, Message = "  FindCenterline(HS#{Hs}): no taxiway edge found")]
    internal static partial void FindCenterlineHSNoTaxiwayEdgeFound(this ILogger logger, int hs);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "  FindCenterline(HS#{Hs}): walked to #{Next} via {Tw} crossTrack={Ct:F0}ft onRunway={On} (best: #{Best} at {BestCt:F0}ft)"
    )]
    internal static partial void FindCenterlineHSWalkedToViaCrossTrack(
        this ILogger logger,
        int hs,
        int next,
        string tw,
        double ct,
        bool on,
        int best,
        double bestCt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing: {Taxiway} at {Runway}: edge of {LengthFt:F2} ft too short"
            + " to clear {ClearanceFt:F2} ft off both ends; fraction {Fraction:F4} kept"
    )]
    internal static partial void RunwayCrossingAtEdgeOfFt(
        this ILogger logger,
        string taxiway,
        RunwayIdentifier runway,
        double lengthFt,
        double clearanceFt,
        double fraction
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing (walker): {Taxiway} at {Runway} — the bar moved {MovedFt:F2} ft"
            + " off far node #{FarNodeId}, which sits within {ToleranceFt:F1} ft of the paint"
    )]
    internal static partial void RunwayCrossingWalkerAtTheBar(
        this ILogger logger,
        string taxiway,
        RunwayIdentifier runway,
        double movedFt,
        int farNodeId,
        double toleranceFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing (walker): {Taxiway} boundary at {Runway} — hold-short node {NodeId} at ({Lat:F6}, {Lon:F6})"
    )]
    internal static partial void RunwayCrossingWalkerBoundaryAtHold(
        this ILogger logger,
        string taxiway,
        RunwayIdentifier runway,
        int nodeId,
        double lat,
        double lon
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Upgraded node {NodeId} to hold-short for {Runway}")]
    internal static partial void UpgradedNodeToHoldShortFor(this ILogger logger, int nodeId, RunwayIdentifier runway);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Hold-short dead-end on {Taxiway} for {Runway}: both endpoints are junctions and edge is too short ({Len:F0}ft), skipping"
    )]
    internal static partial void HoldShortDeadEndOnFor(this ILogger logger, string taxiway, RunwayIdentifier runway, double len);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Hold-short junction clamp on {Taxiway} for {Runway}: ideal={Ideal:F0}ft reached={Reached:F0}ft, placing at dead-end backoff"
    )]
    internal static partial void HoldShortJunctionClampOnFor(
        this ILogger logger,
        string taxiway,
        RunwayIdentifier runway,
        double ideal,
        double reached
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short dead-end: upgraded {Node} for {Runway} on {Taxiway} (ideal={Ideal:F0}ft, actual={Actual:F0}ft)"
    )]
    internal static partial void HoldShortDeadEndUpgradedFor(
        this ILogger logger,
        int node,
        RunwayIdentifier runway,
        string taxiway,
        double ideal,
        double actual
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short dead-end: upgraded {Node} (prev) for {Runway} on {Taxiway} (ideal={Ideal:F0}ft, actual={Actual:F0}ft)"
    )]
    internal static partial void HoldShortDeadEndUpgradedPrev(
        this ILogger logger,
        int node,
        RunwayIdentifier runway,
        string taxiway,
        double ideal,
        double actual
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short dead-end bar #{Bar} for {Runway} kept: a route out of"
            + " junction #{Junction} passes the holding distance without a bar"
    )]
    internal static partial void HoldShortDeadEndBarFor(this ILogger logger, int bar, RunwayIdentifier runway, int junction);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Hold-short dead-end bar #{Bar} for {Runway} dropped: every route out of junction #{Junction} reaches a bar of the runway"
    )]
    internal static partial void HoldShortDeadEndBarFor2(this ILogger logger, int bar, RunwayIdentifier runway, int junction);

    [LoggerMessage(Level = LogLevel.Debug, Message = "  route out of junction #{Junction} ends at #{Node} ({Type}) after {Dist:F0} ft")]
    internal static partial void RouteOutOfJunctionEndsAt(this ILogger logger, int junction, int node, GroundNodeType type, double dist);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Runway crossing: split twin edge(s) {Taxiways} of the edge between nodes {FirstId}-{SecondId} at hold-short node {NodeId}"
    )]
    internal static partial void RunwayCrossingSplitTwinEdgeS(this ILogger logger, string taxiways, int firstId, int secondId, int nodeId);
}

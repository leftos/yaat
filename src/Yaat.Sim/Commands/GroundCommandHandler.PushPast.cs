using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// <c>PUSHP &lt;taxiway&gt; &lt;X&gt; &lt;facing&gt;</c>: a push onto a taxiway that carries on along it until the whole airframe is
/// beyond X — a crossing taxiway, a spot or gate's lead-in junction, or a node — in the direction the tail travels, with
/// the nose and both wingtips at least max(H(X), the fillet tangent on the push side) + 5 ft past X's clearance line,
/// measured perpendicular to it, and the nose past the fillet tangent. The handler resolves X, H(X) and the stop (so it
/// can refuse), walking the push taxiway's edges from the join; the planner flies a <see cref="TugGoalKind.TaxiwayLine"/>
/// goal along those edges' lines, one line move per straight run, to that stop.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The most a PUSHP facing may lie off the push taxiway's along-line direction and still be snapped onto it, degrees
    /// (1.5 compass points: any taxiway direction is then nearer one end than the other).
    /// </summary>
    internal const double PushPastMaxFacingOffDeg = 67.5;

    /// <summary>How far off the push taxiway's line a junction may lie and still be one the stopped aircraft sits beside, feet.</summary>
    private const double PushPastJunctionOnLineFt = 50.0;

    /// <summary>
    /// How far past the clearance the reference-point stop is placed, feet: a tug move completes up to 1 ft short of its
    /// stop (<see cref="TugKinematics.IsComplete"/>), so the nose still ends clear.
    /// </summary>
    private const double PushPastStopToleranceFt = 1.0;

    /// <summary>The step the nose's position is searched along the push taxiway in, feet.</summary>
    private const double PushPastSearchStepFt = 1.0;

    /// <summary>
    /// The shortest straight run between two bends of the push taxiway the tow flies a line move of its own, feet: shorter
    /// runs between bends are taken as one leg on the chord across them (<see cref="MergeShortRuns"/>).
    /// </summary>
    private const double PushPastShortRunFt = 100.0;

    /// <summary>The most a node of a straight run, or of short runs taken as one leg, may lie off the chord its leg flies, feet.</summary>
    private const double PushPastChordFt = 5.0;

    /// <summary>How near the join a reference point counts as at it, feet: no stop line runs from the join to itself.</summary>
    private const double PushPastAtJoinFt = 0.01;

    /// <summary>How far along the push taxiway the stop is searched for, feet.</summary>
    private static double PushPastSearchLimitFt => 2.0 * TugMovePlanner.MaxGoalDistanceFt;

    /// <summary>
    /// Why a PUSHP cannot start from where <paramref name="aircraft"/> is, or null from a stand or the hold after a push: a cleared
    /// tow still braking takes no new push, a running tow is re-planned only by PUSHM or left by a taxi, and any other
    /// state is not at parking.
    /// </summary>
    private static string? PushPastPhaseRefusal(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingAfterPushbackPhase => null,
            _ when StandPresence.IsStillOnStand(aircraft) => null,
            TugReleasePhase => "Unable, tug stopping",
            PushbackPhase => "Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out",
            _ => "Pushback requires aircraft to be at parking",
        };

    /// <summary>A PUSHP: resolves X and the stop past it, plans the tow and installs it, or refuses.</summary>
    /// <param name="aircraft">The aircraft to push.</param>
    /// <param name="push">The parsed command.</param>
    /// <param name="groundLayout">The airport's ground layout, or null when it has none.</param>
    /// <param name="listAircraft">Every aircraft in the world, for <see cref="OverlapRefusal"/>; null when the caller has no world.</param>
    /// <param name="activeRunways">The room's active runways, for the phases the tow installs.</param>
    /// <returns>The push's acceptance, or why it was refused.</returns>
    internal static CommandResult TryPushbackPast(
        AircraftState aircraft,
        PushbackPastCommand push,
        AirportGroundLayout? groundLayout,
        Func<IReadOnlyList<AircraftState>>? listAircraft,
        ActiveRunways activeRunways
    )
    {
        if (PushPastPhaseRefusal(aircraft) is { } phaseRefusal)
        {
            return new CommandResult(false, phaseRefusal);
        }

        if (groundLayout is null)
        {
            return new CommandResult(false, "No airport ground layout available");
        }

        PushPastResolution resolved = ResolvePushPast(groundLayout, push, aircraft.Position, aircraft.AircraftType);
        if (resolved.Stop is not { } stop)
        {
            return new CommandResult(false, resolved.Refusal);
        }

        LogPushPast(aircraft.Callsign, stop);
        bool atStand = StandPresence.IsStillOnStand(aircraft);
        return PlanPushPast(new PushPastContext(aircraft, push, groundLayout, listAircraft, activeRunways, atStand), stop);
    }

    /// <summary>
    /// Resolves a PUSHP from where the aircraft is: the join (the push taxiway's exit node), the facing snapped onto the
    /// taxiway, X's point, H(X) and the stop, or the refusal.
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="push">The parsed command.</param>
    /// <param name="position">Where the aircraft is.</param>
    /// <param name="aircraftType">The aircraft's type, for its nose and wingtips.</param>
    /// <returns>The stop, or the refusal.</returns>
    internal static PushPastResolution ResolvePushPast(AirportGroundLayout layout, PushbackPastCommand push, LatLon position, string aircraftType)
    {
        string taxiway = push.Taxiway;
        if (layout.FindExitByTaxiway(position, taxiway) is not { } join)
        {
            return PushPastResolution.Refused($"Unable, cannot find taxiway {taxiway} near us");
        }

        double facingTrueDeg = MagneticDeclination.MagneticToTrue(push.Facing.Degrees, position);
        double alongDeg = AirportGroundLayout.GetEdgeBearingForTaxiway(join, taxiway, facingTrueDeg) ?? facingTrueDeg;
        if (GeoMath.AbsBearingDifference(alongDeg, facingTrueDeg) > PushPastMaxFacingOffDeg)
        {
            return PushPastResolution.Refused(SayFacingRefusal(taxiway, alongDeg, join.Position));
        }

        var line = new PushPastLine(layout, MovementAreaClassification.For(layout), join, taxiway, alongDeg);
        if (ResolvePastPoint(line, push, out string refusal) is not { } past)
        {
            return PushPastResolution.Refused(refusal);
        }

        PushPastStop stop = ComputePushPastStop(line, past, AircraftBody.Of(aircraftType));
        if (stop.Side == PushPastSide.NoseSide)
        {
            return PushPastResolution.Refused($"Unable, {past.Label} is not behind us facing {GroundCommandParser.CardinalWord(push.Facing)}");
        }

        if (stop.BeyondTaxiwayEnd)
        {
            return PushPastResolution.Refused($"Unable, {taxiway} ends before we clear {past.Label}");
        }

        return FacingAtStop(stop, facingTrueDeg);
    }

    /// <summary>
    /// X's point on the push taxiway (<see cref="PushPastPoint"/>), or null with the refusal: a taxiway X that never meets
    /// the push taxiway, or a spot, gate or node the layout does not carry.
    /// </summary>
    /// <param name="line">The push taxiway's line.</param>
    /// <param name="push">The parsed command.</param>
    /// <param name="refusal">Why X cannot be resolved; empty when it is.</param>
    /// <returns>X's point, or null.</returns>
    internal static PushPastPoint? ResolvePastPoint(PushPastLine line, PushbackPastCommand push, out string refusal)
    {
        PushPastPoint? past = push switch
        {
            { PastTaxiway: { } taxiway } => TaxiwayPastPoint(line, taxiway),
            { PastPoint.Spot: { } spot } => SpotPastPoint(line, spot),
            { PastPoint.Parking: { } gate } => GatePastPoint(line, gate),
            { PastPoint.NodeId: { } id } => NodeIdPastPoint(line, id),
            _ => null,
        };
        refusal = past is null ? NoPastPointRefusal(line, push) : string.Empty;
        return past;
    }

    /// <summary>The clearance the nose keeps from X's clearance line: max(H(X), the fillet tangent) + the 5 ft margin, feet.</summary>
    /// <param name="halfWidthFt">H(X), feet.</param>
    /// <param name="filletTangentFt">The fillet's tangent distance along the push taxiway on the push side, feet; 0 for none.</param>
    /// <returns>The clearance, feet.</returns>
    internal static double PushPastClearanceFt(double halfWidthFt, double filletTangentFt) =>
        Math.Max(halfWidthFt, filletTangentFt) + TugTaxiwayClearance.ClearanceMarginFt;

    /// <summary>
    /// Which side of the join X lies on (consult ruling 1): <paramref name="alongFt"/> is X's signed distance from the join
    /// in the tail-travel direction. At or beyond the join X is behind; short of it but within the clearance the join is
    /// already past X (still inside X's clearance zone); further short, X is on the nose side.
    /// </summary>
    /// <param name="alongFt">X's signed distance from the join in the tail-travel direction, feet.</param>
    /// <param name="clearanceFt">The clearance (<see cref="PushPastClearanceFt"/>), feet.</param>
    /// <returns>The side.</returns>
    internal static PushPastSide ClassifyPushPastSide(double alongFt, double clearanceFt)
    {
        if (alongFt >= 0.0)
        {
            return PushPastSide.Behind;
        }

        return alongFt > -clearanceFt ? PushPastSide.JoinPastPoint : PushPastSide.NoseSide;
    }

    /// <summary>
    /// The fillet tangent distance on the push side of <paramref name="junction"/>: the longest walk along the push
    /// taxiway's straight edges from the junction, toward the tail-travel side and short of the next junction, to a
    /// tangent node carrying an arc that corners at the junction (<see cref="GroundArc.CornersAt"/>), feet; 0 when no
    /// fillet rounds it on that side.
    /// </summary>
    /// <param name="junction">X's node on the push taxiway.</param>
    /// <param name="taxiway">The push taxiway.</param>
    /// <param name="travelTrueDeg">The tail-travel direction, degrees true.</param>
    /// <returns>The tangent distance, feet.</returns>
    internal static double FilletTangentFt(GroundNode junction, string taxiway, double travelTrueDeg) =>
        PushPastLine
            .EdgesFrom(junction, taxiway, travelTrueDeg, PushPastLine.MaxFirstTurnDeg)
            .TakeWhile((edge, index) => (index == 0) || !IsOtherJunction(edge.From, taxiway))
            .Where(edge => edge.To.Edges.OfType<GroundArc>().Any(a => a.CornersAt(junction)))
            .Select(edge => edge.EndFt)
            .DefaultIfEmpty(0.0)
            .Max();

    private static bool IsOtherJunction(GroundNode node, string taxiway) => node.Edges.OfType<GroundEdge>().Any(e => !e.MatchesTaxiway(taxiway));

    /// <summary>
    /// The stop past X: the first reference-point position along the push taxiway's edges from the join (searched in
    /// <see cref="PushPastSearchStepFt"/> steps from the join, the lined-up stop) with the nose past the fillet tangent and
    /// the nose and both wingtips (<see cref="AircraftBody.LeadingParts"/>, placed about the reference point along the stop
    /// line there, <see cref="StopLineTravelDeg"/>) at least the clearance past X's clearance line, perpendicular to it; the
    /// stop is placed <see cref="PushPastStopToleranceFt"/> further on. A stop beyond the push taxiway's last edge, or none within
    /// <see cref="PushPastSearchLimitFt"/>, is <see cref="PushPastStop.BeyondTaxiwayEnd"/>.
    /// </summary>
    /// <param name="line">The push taxiway's line.</param>
    /// <param name="past">X's point.</param>
    /// <param name="body">The aircraft's body.</param>
    /// <returns>The stop.</returns>
    internal static PushPastStop ComputePushPastStop(PushPastLine line, PushPastPoint past, AircraftBody body)
    {
        double tangentFt = past.Node is { } node ? FilletTangentFt(node, line.Taxiway, line.TravelTrueDeg) : 0.0;
        double clearanceFt = PushPastClearanceFt(past.HalfWidthFt, tangentFt);
        double? referenceAlongFt = ReferenceClearAlongFt(line, past, (clearanceFt, tangentFt), body);
        PushWalkPoint stop = line.At((referenceAlongFt ?? PushPastSearchLimitFt) + PushPastStopToleranceFt);
        double noseTrueDeg = new TrueHeading(StopLineTravelDeg(line, stop)).ToReciprocal().Degrees;
        double noseOffsetFt = body.LengthFt / 2.0;
        return new PushPastStop(line, past, tangentFt, clearanceFt, line.AlongFt(past.Point), stop.Point, noseOffsetFt, noseTrueDeg, stop.From)
        {
            BeyondTaxiwayEnd = (referenceAlongFt is null) || stop.BeyondEnd,
        };
    }

    private static double? ReferenceClearAlongFt(
        PushPastLine line,
        PushPastPoint past,
        (double ClearanceFt, double TangentFt) need,
        AircraftBody body
    )
    {
        for (double alongFt = 0.0; alongFt < PushPastSearchLimitFt; alongFt += PushPastSearchStepFt)
        {
            if (IsClearAt(line, past, need, body, line.At(alongFt)))
            {
                return alongFt;
            }
        }

        return null;
    }

    private static bool IsClearAt(
        PushPastLine line,
        PushPastPoint past,
        (double ClearanceFt, double TangentFt) need,
        AircraftBody body,
        PushWalkPoint reference
    )
    {
        // The airframe lies along the stop line through the reference point, the nose trailing the tail's travel.
        double noseDeg = StopLineTravelDeg(line, reference) + 180.0;
        LatLon nose = body.PointOf(AircraftBodyPart.Nose, reference.Point, noseDeg);
        double pastFt = GeoMath.AlongTrackDistanceNm(nose, past.Point, new TrueHeading(line.TravelTrueDeg)) * GeoMath.FeetPerNm;
        return (pastFt >= need.TangentFt)
            && AircraftBody.LeadingParts.All(part =>
                PastClearanceLineFt(line, past, body.PointOf(part, reference.Point, noseDeg)) >= need.ClearanceFt
            );
    }

    /// <summary>
    /// The tail's direction along the stop line (<see cref="StopLine"/>) for <paramref name="reference"/> taken as the stop,
    /// over the push taxiway's edges walked from the join through the one that holds it, degrees true; past the taxiway's
    /// end, the walk's last bearing; at the join (within <see cref="PushPastAtJoinFt"/>), the walk's first bearing there.
    /// </summary>
    private static double StopLineTravelDeg(PushPastLine line, PushWalkPoint reference) =>
        (reference.BeyondEnd || (DistanceFt(reference.Point, line.Join.Position) <= PushPastAtJoinFt))
            ? reference.TravelTrueDeg
            : StopLine([.. line.EdgesThrough(reference.From)], reference.Point).BearingDeg;

    /// <summary>
    /// A point's perpendicular distance past X's clearance line (<see cref="PerpendicularFt"/>), feet: positive on the
    /// tail-travel side, negative short of it.
    /// </summary>
    private static double PastClearanceLineFt(PushPastLine line, PushPastPoint past, LatLon point)
    {
        LatLon ahead = GeoMath.ProjectPoint(past.Point, new TrueHeading(line.TravelTrueDeg), 1.0 / GeoMath.FeetPerNm);
        var across = new TrueHeading(ClearanceLineDeg(line, past));
        double side = Math.Sign(GeoMath.SignedCrossTrackDistanceNm(ahead, past.Point, across));
        return side * GeoMath.SignedCrossTrackDistanceNm(point, past.Point, across) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// A point's perpendicular distance from X's clearance line, feet: the line through X's point on X's centreline
    /// bearing, or, for X with none (a bare node, a projection), square across the push taxiway.
    /// </summary>
    private static double PerpendicularFt(PushPastLine line, PushPastPoint past, LatLon point)
    {
        var across = new TrueHeading(ClearanceLineDeg(line, past));
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, past.Point, across)) * GeoMath.FeetPerNm;
    }

    private static double ClearanceLineDeg(PushPastLine line, PushPastPoint past) => past.LineTrueDeg ?? (line.TravelTrueDeg + 90.0);

    /// <summary>
    /// The facing re-measured along the stop line at the stop (<see cref="StopLineTravelDeg"/>): the stop's along-line nose
    /// heading is kept when it lies within <see cref="PushPastMaxFacingOffDeg"/> of the facing, else the push is refused.
    /// </summary>
    private static PushPastResolution FacingAtStop(PushPastStop stop, double facingTrueDeg) =>
        GeoMath.AbsBearingDifference(stop.NoseTrueDeg, facingTrueDeg) > PushPastMaxFacingOffDeg
            ? PushPastResolution.Refused(SayFacingRefusal(stop.Line.Taxiway, stop.NoseTrueDeg, stop.StopAt))
            : PushPastResolution.Of(stop);

    /// <summary>
    /// <c>Unable, A runs north-south, say facing north or south</c>: the taxiway's two along-line directions as magnetic
    /// cardinal words, in compass order clockwise from north (north before south, east before west).
    /// </summary>
    private static string SayFacingRefusal(string taxiway, double alongTrueDeg, LatLon at)
    {
        string[] words =
        [
            .. new[] { alongTrueDeg, alongTrueDeg + 180.0 }
                .Select(trueDeg => new TrueHeading(MagneticDeclination.TrueToMagnetic(new TrueHeading(trueDeg).Degrees, at)).Degrees)
                .OrderBy(magneticDeg => (magneticDeg + 22.5) % 360.0)
                .Select(magneticDeg => GroundCommandParser.CardinalWord(new MagneticHeading(magneticDeg))),
        ];
        return $"Unable, {taxiway} runs {words[0]}-{words[1]}, say facing {words[0]} or {words[1]}";
    }

    private static string NoPastPointRefusal(PushPastLine line, PushbackPastCommand push) =>
        push switch
        {
            { PastTaxiway: { } taxiway } => $"Unable, {taxiway} does not meet {line.Taxiway}",
            { PastPoint.Spot: { } spot } => $"Unable, cannot find spot {spot}",
            { PastPoint.Parking: { } gate } => $"Unable, cannot find gate {gate}",
            { PastPoint.NodeId: { } id } => $"Unable, cannot find node {id}",
            _ => "Unable, a PUSHP names a taxiway, spot, gate or node to push past",
        };

    /// <summary>
    /// A taxiway X: its straight-edge junction with the push taxiway (<see cref="AirportGroundLayout.FindStraightIntersectionNodes"/>)
    /// nearest the join on the tail-travel side, else the nearest on the nose side; H(X) is half X's object-free area and
    /// its clearance line X's straight centreline edge there. Null when they never meet.
    /// </summary>
    private static PushPastPoint? TaxiwayPastPoint(PushPastLine line, string taxiway)
    {
        List<GroundNode> junctions = line.Layout.FindStraightIntersectionNodes(line.Taxiway, taxiway);
        GroundNode? behind = junctions.Where(n => line.AlongFt(n.Position) >= 0.0).MinBy(n => line.AlongFt(n.Position));
        if ((behind ?? junctions.MaxBy(n => line.AlongFt(n.Position))) is not { } chosen)
        {
            return null;
        }

        AirplaneDesignGroup group = AirplaneDesignGroups.ForTaxiway(line.Layout, line.Classification, taxiway);
        double? lineDeg = SmallestAngleEdgeBearing(chosen, taxiway, line.TravelTrueDeg);
        return new PushPastPoint(taxiway, chosen.Position, chosen, AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(group), false, lineDeg);
    }

    /// <summary>
    /// The bearing of <paramref name="taxiway"/>'s straight edge at <paramref name="node"/> nearest the push taxiway's line:
    /// a taxiway that bends at the junction offers more than one, and the one nearest the line puts the stop furthest
    /// along, so it holds the clearance from every one. Null when the node carries none.
    /// </summary>
    private static double? SmallestAngleEdgeBearing(GroundNode node, string taxiway, double lineTrueDeg)
    {
        List<double> bearings =
        [
            .. node
                .Edges.OfType<GroundEdge>()
                .Where(e => e.MatchesTaxiway(taxiway))
                .Select(e => GeoMath.BearingTo(node.Position, e.OtherNode(node).Position)),
        ];
        return bearings.Count == 0 ? null : bearings.MinBy(deg => AcuteToLineDeg(deg, lineTrueDeg));
    }

    private static double AcuteToLineDeg(double bearingDeg, double lineDeg)
    {
        double offDeg = GeoMath.AbsBearingDifference(bearingDeg, lineDeg);
        return Math.Min(offDeg, 180.0 - offDeg);
    }

    private static PushPastPoint? SpotPastPoint(PushPastLine line, string spot) =>
        line.Layout.FindSpotNodeByName(spot) is { } node ? LeadInPastPoint(line, node, $"spot {spot}") : null;

    private static PushPastPoint? GatePastPoint(PushPastLine line, string gate) =>
        (line.Layout.FindParkingByName(gate) ?? line.Layout.FindHelipadByName(gate)) is { } node ? LeadInPastPoint(line, node, $"gate {gate}") : null;

    private static PushPastPoint? NodeIdPastPoint(PushPastLine line, int id) =>
        line.Layout.Nodes.GetValueOrDefault(id) is { } node ? NodePastPoint(line, node) : null;

    /// <summary>
    /// A spot or gate X: where its lead-in meets the push taxiway (<see cref="TugPlanBuilder.LeadInJunction"/>, ramp edges
    /// within 400 ft), its clearance line the lead-in's last edge; the point itself when it sits on the push taxiway; else
    /// the perpendicular projection onto the push taxiway's line. H(X) is half the taxilane object-free area at the push
    /// taxiway's design group.
    /// </summary>
    private static PushPastPoint LeadInPastPoint(PushPastLine line, GroundNode point, string label)
    {
        double halfWidthFt = AirplaneDesignGroups.TaxilaneObjectFreeHalfWidthFt(line.Group);
        if (point.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway(line.Taxiway)))
        {
            return new PushPastPoint(label, point.Position, point, halfWidthFt, false, null);
        }

        return TugPlanBuilder.LeadInJunction(label, point, line.Taxiway) is { } junction
            ? new PushPastPoint(label, junction.Node.Position, junction.Node, halfWidthFt, false, junction.NoseTrueDeg)
            : new PushPastPoint(label, line.Project(point.Position), null, halfWidthFt, true, null);
    }

    /// <summary>
    /// A node X: on the push taxiway, the node itself, else its projection onto the line. H(X) is the widest pavement the
    /// node's other edges carry — a movement-area taxiway's half object-free area, a lane's half taxilane object-free area
    /// at the push taxiway's group — its clearance line that pavement's straight edge nearest the push taxiway's line
    /// (<see cref="SmallestAngleEdgeBearing"/>); for a bare node on the push
    /// taxiway, that group's taxiway wingtip clearance, square across the taxiway.
    /// </summary>
    private static PushPastPoint NodePastPoint(PushPastLine line, GroundNode node)
    {
        string label = $"node {node.Id}";
        (double halfWidthFt, double? lineDeg) = NodePavement(line, node);
        return node.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway(line.Taxiway))
            ? new PushPastPoint(label, node.Position, node, halfWidthFt, false, lineDeg)
            : new PushPastPoint(label, line.Project(node.Position), null, halfWidthFt, true, null);
    }

    private static (double HalfWidthFt, double? LineTrueDeg) NodePavement(PushPastLine line, GroundNode node)
    {
        string? widest = node
            .Edges.SelectMany(PushPastEdgeNames)
            .Where(name =>
                !name.Equals(line.Taxiway, StringComparison.OrdinalIgnoreCase) && !name.StartsWith("RWY", StringComparison.OrdinalIgnoreCase)
            )
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .MaxBy(name => OtherPavementHalfWidthFt(line, name));
        return widest is null
            ? (AirplaneDesignGroups.TaxiwayWingtipClearanceFt(line.Group), null)
            : (OtherPavementHalfWidthFt(line, widest), SmallestAngleEdgeBearing(node, widest, line.TravelTrueDeg));
    }

    private static IEnumerable<string> PushPastEdgeNames(IGroundEdge edge) =>
        edge switch
        {
            GroundArc arc => arc.TaxiwayNames,
            GroundEdge straight => [straight.TaxiwayName],
            _ => [],
        };

    private static double OtherPavementHalfWidthFt(PushPastLine line, string name) =>
        line.Classification.IsMovementArea(name)
            ? AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(AirplaneDesignGroups.ForTaxiway(line.Layout, line.Classification, name))
            : AirplaneDesignGroups.TaxilaneObjectFreeHalfWidthFt(line.Group);

    private static CommandResult PlanPushPast(PushPastContext ctx, PushPastStop stop)
    {
        AircraftState aircraft = ctx.Aircraft;
        var footprint = AircraftFootprint.FromType(aircraft.AircraftType);

        TugGoal goal = PushPastGoal(stop, footprint);
        var request = new TugRequest
        {
            Start = PoseOf(aircraft),
            StartsAtStand = ctx.AtStand,
            StandName = ctx.AtStand ? aircraft.Ground.ParkingSpot : null,
            Footprint = footprint,
            MovementArea = stop.Line.Classification,
            Goals = [goal],
            ParkedNeighbours = ParkedNeighboursNear(aircraft, ctx.ListAircraft),
            DistantNeighbours = ParkedNeighboursBeyond(aircraft, ctx.ListAircraft),
            FinalFacingTrueDeg = null,
            PreviousKind = null,
            Forced = false,
        };

        // No forced form of PUSHP exists, so a planner refusal is returned as it stands.
        TugPlan? plan = TugMovePlanner.Plan(ctx.Layout, request, out string refusal);
        if (plan is null)
        {
            return new CommandResult(false, refusal);
        }

        if (OverlapRefusal(aircraft, plan, ctx.ListAircraft) is { } refused)
        {
            return refused;
        }

        // The sanity guard measures the whole planned tow, the stretch along the taxiway to the stop included.
        double towFt = plan.Moves.Sum(t => t.PathLengthFt);
        if (towFt > TugMovePlanner.MaxGoalDistanceFt)
        {
            string guard = $"past the {TugMovePlanner.MaxGoalDistanceFt:0} ft sanity guard on a tug move";
            return new CommandResult(false, $"Unable, the push past {stop.Past.Label} tows {towFt:0} ft — {guard}");
        }

        string? standNote = TaxiOutStandNote(aircraft, ctx.Layout);
        TugPlan noted = plan with { Warnings = [.. plan.Warnings, .. StopsInClearanceWarnings(stop, plan.End)] };

        // The stop lives on the goal, which a mid-push facing change would re-plan without: the tow keeps its plan.
        var tow = new TugTow(Terminus: TugTerminus.Holding(stop.Line.Taxiway), Amendment: null, KeptPlan: PushPlanKind.PushPast, Forced: false);
        InstallTugMove(aircraft, ctx.Layout, plan, tow, ctx.ActiveRunways);
        var readback = new PushReadback(PushReadbackPhrases.FromCommand(ctx.Push), PushPastNote(stop, plan.End));
        return PushAccepted(CanonicalCommandType.PushbackPast, WithRpoNote(readback, standNote), noted, ctx.AtStand);
    }

    /// <summary>
    /// The tow's goal along the push taxiway (<see cref="PushPastLegs"/>): the first leg's line through its start node to
    /// its stop, then each following leg's line (<see cref="TugGoal.ThenAlong"/>), the last to the stop.
    /// </summary>
    private static TugGoal PushPastGoal(PushPastStop stop, AircraftFootprint footprint)
    {
        List<PushPastLeg> legs = PushPastLegs(stop, footprint);
        PushPastLeg first = legs[0];
        double noseDeg = new TrueHeading(first.TravelTrueDeg).ToReciprocal().Degrees;
        return TugGoal.TaxiwayLine(first.LineNode, stop.Line.Taxiway, noseDeg) with
        {
            StopAt = first.StopAt,
            ThenAlong = [.. legs.Skip(1).Select(leg => new TugLineLeg(leg.LineNode.Position, leg.TravelTrueDeg, leg.StopAt))],
        };
    }

    /// <summary>
    /// The line moves of a PUSHP tow along the push taxiway from the join to the stop: one per straight run of its edges, on
    /// the run's chord (a run ends where its next edge would carry a node more than <see cref="PushPastChordFt"/> off its
    /// chord), short runs after the join's taken as one leg on their chord (<see cref="MergeShortRuns"/>). The last run is
    /// re-split at the stop (<see cref="StopLineStart"/>): its nodes back from the stop within <see cref="PushPastChordFt"/>
    /// of the stop line (<see cref="StopLine"/>) form the last leg, which flies that line to the stop, so the aircraft ends
    /// on the stop line, and its nodes before them one more chord leg; on the chord fallback the last leg may start at the
    /// chord's first edge instead (<see cref="ChordLegStart"/>). Each leg but the last stops at its
    /// turn's lead point, R·tan(θ/2) short of its bend node (R the tow's routine turn radius, θ the turn onto the next leg),
    /// so the turn's arc is centred on the corner; the last stops at the stop. When the join's own stretch to its lead point is
    /// shorter than the tow's line capture (the roll-out radius, <see cref="TugKinematics.RolloutMarginRadii"/> turn
    /// radii), the tow starts on the next leg's line instead. A leg shorter than the leads of its turns in and out is
    /// still flown as planned, with a warning.
    /// </summary>
    /// <param name="stop">The stop.</param>
    /// <param name="footprint">The aircraft's dimensions, for the tow's turn radius.</param>
    /// <returns>The legs in tow order.</returns>
    internal static List<PushPastLeg> PushPastLegs(PushPastStop stop, AircraftFootprint footprint) =>
        LegsAlong([.. stop.Line.EdgesThrough(stop.LineNode)], stop.StopAt, TugKinematics.TurnRadiusFt(footprint, tight: false), stop.Line.Taxiway);

    /// <summary>
    /// The legs of <see cref="PushPastLegs"/> along <paramref name="edges"/>, the push taxiway's edges walked from the
    /// join through the one that holds the stop.
    /// </summary>
    /// <param name="edges">The walked edges in walk order, the last holding the stop.</param>
    /// <param name="stopAt">The stop.</param>
    /// <param name="radiusFt">The tow's routine turn radius, feet.</param>
    /// <param name="taxiway">The push taxiway, for the warning.</param>
    /// <returns>The legs in tow order.</returns>
    internal static List<PushPastLeg> LegsAlong(IReadOnlyList<PushWalkEdge> edges, LatLon stopAt, double radiusFt, string taxiway)
    {
        (List<PushPastRun> runs, PushStopLine stopLine) = StraightRuns(edges, stopAt);
        List<PushPastLeg> legs = RunLegs(runs, stopLine, stopAt);
        List<PushPastLeg> led = [.. legs.Select((leg, i) => (i < (legs.Count - 1)) ? WithLead(leg, legs[i + 1], radiusFt) : leg)];
        double captureFt = TugKinematics.RolloutMarginRadii * radiusFt;
        List<PushPastLeg> flown = ((led.Count > 1) && (led[0].StretchFt < captureFt)) ? [.. led.Skip(1)] : led;
        WarnOverlappingLeads(taxiway, flown);
        return flown;
    }

    /// <summary>
    /// Warns of each flown leg shorter than the leads of its turns in and out: the lead of the turn into it (the previous
    /// leg's; none on the first) and of the turn out of it (none on the last) together longer than the leg, measured from
    /// its start node.
    /// </summary>
    private static void WarnOverlappingLeads(string taxiway, List<PushPastLeg> flown)
    {
        for (int i = 0; i < flown.Count; i++)
        {
            PushPastLeg leg = flown[i];
            double inFt = (i > 0) ? flown[i - 1].LeadFt : 0.0;
            if ((inFt + leg.LeadFt) > leg.LengthFt)
            {
                Log.PushbackPUSHPOnTheTurnLeads(taxiway, leg.StartNode.Id, inFt, leg.LeadFt, leg.LengthFt);
            }
        }
    }

    /// <summary>
    /// The legs of <paramref name="runs"/>: the join's run on its own, the runs between merged by
    /// <see cref="MergeShortRuns"/> (judged on every node of each run, so no merged leg carries a node of them more than
    /// <see cref="PushPastChordFt"/> off its chord), each on its chord to its bend node; the last run, from its first node,
    /// on the stop line (<see cref="StopLine"/>) to the stop.
    /// </summary>
    private static List<PushPastLeg> RunLegs(List<PushPastRun> runs, PushStopLine stopLine, LatLon stopAt)
    {
        GroundNode start = runs[^1].First.From;
        var last = new PushPastLeg(stopLine.Through, stopLine.BearingDeg, DistanceFt(start.Position, stopAt), stopAt) { StartNode = start };
        if (runs.Count == 1)
        {
            return [last];
        }

        List<PushPastRun> between = runs.GetRange(1, runs.Count - 2);
        List<(int First, int Last)> merged = MergeShortRuns([.. between.Select(run => run.Nodes)]);
        return
        [
            RunLeg(runs[0]),
            .. merged.Select(m => (m.First == m.Last) ? RunLeg(between[m.First]) : ChordLeg(between[m.First], between[m.Last])),
            last,
        ];
    }

    private static PushPastLeg RunLeg(PushPastRun run) => ChordLeg(run, run);

    private static PushPastLeg ChordLeg(PushPastRun first, PushPastRun last)
    {
        GroundNode from = first.First.From;
        LatLon to = last.Last.To.Position;
        return new PushPastLeg(from, GeoMath.BearingTo(from.Position, to), DistanceFt(from.Position, to), to);
    }

    /// <summary>
    /// <paramref name="leg"/> stopping at its turn's lead point: R·tan(θ/2) back along its line from its bend node, θ the
    /// turn onto <paramref name="next"/>'s line; never back past the leg's start.
    /// </summary>
    private static PushPastLeg WithLead(PushPastLeg leg, PushPastLeg next, double radiusFt)
    {
        double turnDeg = GeoMath.AbsBearingDifference(leg.TravelTrueDeg, next.TravelTrueDeg);
        double leadFt = radiusFt * Math.Tan(turnDeg / 2.0 * Math.PI / 180.0);
        var back = new TrueHeading(leg.TravelTrueDeg + 180.0);
        LatLon lead = GeoMath.ProjectPoint(leg.StopAt, back, Math.Min(leadFt, leg.LengthFt) / GeoMath.FeetPerNm);
        return leg with { StopAt = lead, LeadFt = leadFt };
    }

    /// <summary>
    /// Which consecutive straight runs the tow flies as one leg, as index ranges into <paramref name="runs"/> (each run its
    /// nodes in walk order): a run shorter than <see cref="PushPastShortRunFt"/> end to end (its chord, so the merge is the
    /// same however the run is drawn) takes in the short runs after it while every node of them, inner nodes included, lies
    /// within <see cref="PushPastChordFt"/> of the chord from its first node to the last; a new leg starts at the first run
    /// that would carry a node past it.
    /// </summary>
    /// <param name="runs">The runs in walk order, each its nodes in walk order.</param>
    /// <returns>Each leg's first and last run.</returns>
    internal static List<(int First, int Last)> MergeShortRuns(IReadOnlyList<IReadOnlyList<LatLon>> runs)
    {
        List<(int First, int Last)> legs = [];
        int first = 0;
        while (first < runs.Count)
        {
            int last = first;
            while (((last + 1) < runs.Count) && IsShortRun(runs[first]) && IsShortRun(runs[last + 1]) && ChordHolds(runs, first, last + 1))
            {
                last++;
            }

            legs.Add((first, last));
            first = last + 1;
        }

        return legs;
    }

    private static bool IsShortRun(IReadOnlyList<LatLon> nodes) => DistanceFt(nodes[0], nodes[^1]) < PushPastShortRunFt;

    private static bool ChordHolds(IReadOnlyList<IReadOnlyList<LatLon>> runs, int first, int last)
    {
        LatLon from = runs[first][0];
        LatLon to = runs[last][^1];
        return WithinChord(runs.Skip(first).Take(last - first + 1).SelectMany(nodes => nodes), from, to);
    }

    private static bool WithinChord(IEnumerable<LatLon> nodes, LatLon from, LatLon to) =>
        nodes.All(node => GeoMath.DistanceToSegmentFt(node, from, to) <= PushPastChordFt);

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    /// <summary>
    /// The straight runs of <paramref name="edges"/>, and the stop line (<see cref="StopLine"/>) the last leg flies: a run
    /// takes in the next edge while every node from its first to that edge's end lies within <see cref="PushPastChordFt"/> of
    /// the chord between them, so a curve drawn as many short edges splits where its sagitta passes that; the bound holds
    /// however finely it is drawn. On the chord fallback with every node from the chord's first edge to the stop within the
    /// bound of the chord (<see cref="ChordLegStart"/>), the last leg starts at that edge: the runs before it end there, a run
    /// that straddles it cut there. Otherwise the last run is re-split at the stop (<see cref="StopLineStart"/>); its piece
    /// before the stop line holds the same bound on its own chord, as every prefix of a run of two or more edges was checked
    /// while the run grew. Each run carries its walked edges.
    /// </summary>
    private static (List<PushPastRun> Runs, PushStopLine StopLine) StraightRuns(IReadOnlyList<PushWalkEdge> edges, LatLon stopAt)
    {
        List<LatLon> nodes = [.. edges.Select(edge => edge.From.Position), edges[^1].To.Position];
        PushStopLine stopLine = StopLine(edges, stopAt);
        int? chordStart = ChordLegStart(edges, stopLine, stopAt);
        List<PushPastRun> runs = [];
        int first = 0;
        for (int next = 1; next < (chordStart ?? edges.Count); next++)
        {
            if (!WithinChord(nodes.Skip(first).Take(next - first + 2), nodes[first], nodes[next + 1]))
            {
                runs.Add(PushPastRun.Of(edges, first, next - 1));
                first = next;
            }
        }

        int lastLegStart = chordStart ?? StopLineStart(edges, first, stopLine, stopAt);
        if (lastLegStart > first)
        {
            runs.Add(PushPastRun.Of(edges, first, lastLegStart - 1));
        }

        runs.Add(PushPastRun.Of(edges, lastLegStart, edges.Count - 1));
        return (runs, stopLine);
    }

    /// <summary>
    /// Where the last leg starts on the chord fallback (<see cref="PushStopLine.ChordFirstEdge"/>), an index into
    /// <paramref name="edges"/>: the edge the chord starts at, when every start node from it to the stop lies within
    /// <see cref="PushPastChordFt"/> of the chord; null when one lies farther off, or the stop line is an edge's own.
    /// </summary>
    private static int? ChordLegStart(IReadOnlyList<PushWalkEdge> edges, PushStopLine stopLine, LatLon stopAt) =>
        (stopLine.ChordFirstEdge is { } chordFirst)
        && WithinChord(edges.Skip(chordFirst).Select(edge => edge.From.Position), edges[chordFirst].From.Position, stopAt)
            ? chordFirst
            : null;

    /// <summary>
    /// Where the last leg starts, an index into <paramref name="edges"/>: walking back from the edge that holds the stop to
    /// the last run's first edge, <paramref name="lastRunFirst"/>, the furthest edge whose start node, and every start node
    /// after it, lies within <see cref="PushPastChordFt"/> of <paramref name="stopLine"/>, measured from the infinite line
    /// (where <see cref="ChordLegStart"/> measures from the chord's segment); on the chord fallback, reached here
    /// only when a node from the chord's first edge to the stop lies more than <see cref="PushPastChordFt"/> off the chord
    /// (<see cref="ChordLegStart"/>), the bound wins: it never goes back past the edge the chord starts at, and may start
    /// after it. The stop edge's start node and the stop are on the line by construction
    /// (<see cref="StopLine"/> falls back to the chord to the stop when either is off it), so either off it is a bug.
    /// </summary>
    private static int StopLineStart(IReadOnlyList<PushWalkEdge> edges, int lastRunFirst, PushStopLine stopLine, LatLon stopAt)
    {
        var line = new TrueHeading(stopLine.BearingDeg);
        int start = edges.Count - 1;
        double nodeFt = OffLineFt(edges[start].From.Position, stopLine.Through.Position, line);
        double stopFt = OffLineFt(stopAt, stopLine.Through.Position, line);
        if ((nodeFt > PushPastChordFt) || (stopFt > PushPastChordFt))
        {
            throw new InvalidOperationException(
                $"the stop edge's start node {edges[start].From.Id} lies {nodeFt:F2} ft off the stop line, the stop {stopFt:F2} ft"
            );
        }

        while ((start > lastRunFirst) && OnLine(edges[start - 1].From.Position, stopLine, line))
        {
            start--;
        }

        return (stopLine.ChordFirstEdge is { } chordFirst) ? Math.Max(start, chordFirst) : start;
    }

    /// <summary>
    /// The line the last leg flies, a point on it and the tail's direction along it: the line of the nearest edge of at least
    /// <see cref="PushPastChordFt"/> walking back from the stop over <paramref name="walked"/>, the whole walk from the join (a
    /// shorter stop edge is a stub — a near-duplicate vertex, or a split at a bend — whose own bearing is off the centreline),
    /// unless that line misses the stop, or a node between that edge and the stop, by more than
    /// <see cref="PushPastChordFt"/>, when the chord from that edge's start node to the stop is flown instead; when every
    /// edge is that short, the chord from the walk's first node to the stop.
    /// </summary>
    /// <param name="walked">The push taxiway's walked edges in walk order, the last holding the stop.</param>
    /// <param name="stopAt">The stop.</param>
    private static PushStopLine StopLine(IReadOnlyList<PushWalkEdge> walked, LatLon stopAt)
    {
        for (int i = walked.Count - 1; i >= 0; i--)
        {
            if (walked[i].LengthFt >= PushPastChordFt)
            {
                LatLon from = walked[i].From.Position;
                var line = new TrueHeading(walked[i].BearingDeg);
                bool drifts =
                    (OffLineFt(stopAt, from, line) > PushPastChordFt)
                    || walked.Skip(i + 1).Any(edge => OffLineFt(edge.From.Position, from, line) > PushPastChordFt);
                return drifts
                    ? new PushStopLine(walked[i].From, GeoMath.BearingTo(from, stopAt), i)
                    : new PushStopLine(walked[i].From, walked[i].BearingDeg, null);
            }
        }

        GroundNode join = walked[0].From;
        return new PushStopLine(join, GeoMath.BearingTo(join.Position, stopAt), null);
    }

    private static bool OnLine(LatLon point, PushStopLine line, TrueHeading heading) =>
        OffLineFt(point, line.Through.Position, heading) <= PushPastChordFt;

    private static double OffLineFt(LatLon point, LatLon through, TrueHeading line) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, through, line)) * GeoMath.FeetPerNm;

    /// <summary>The line the last leg of a PUSHP tow flies (<see cref="StopLine"/>): a node on it and the tail's direction along it.</summary>
    /// <param name="Through">A node on the line.</param>
    /// <param name="BearingDeg">The tail's direction of travel along the line, degrees true.</param>
    /// <param name="ChordFirstEdge">The edge the chord fallback starts at, or null when the line is an edge's own.</param>
    private readonly record struct PushStopLine(GroundNode Through, double BearingDeg, int? ChordFirstEdge);

    /// <summary>A straight run of the push taxiway: its walked edges in walk order.</summary>
    private readonly record struct PushPastRun(IReadOnlyList<PushWalkEdge> Edges)
    {
        /// <summary>Its first walked edge.</summary>
        internal PushWalkEdge First => Edges[0];

        /// <summary>Its last walked edge.</summary>
        internal PushWalkEdge Last => Edges[^1];

        /// <summary>Its nodes in walk order: each edge's start node, then the last edge's end node.</summary>
        internal IReadOnlyList<LatLon> Nodes => [.. Edges.Select(edge => edge.From.Position), Last.To.Position];

        /// <summary>The run of <paramref name="edges"/> from index <paramref name="first"/> through <paramref name="last"/>.</summary>
        internal static PushPastRun Of(IReadOnlyList<PushWalkEdge> edges, int first, int last) => new([.. edges.Skip(first).Take(last - first + 1)]);
    }

    /// <summary>
    /// <c>(nose 173 ft past G)</c>, the nose's perpendicular distance from X's clearance line at the plan's end; when the
    /// join was already past X (<see cref="PushPastSide.JoinPastPoint"/>), the aircraft never passes X, so
    /// <c>(nose 173 ft clear of G)</c>. A projected X adds <c>(past point projected onto A)</c>.
    /// </summary>
    /// <param name="stop">The stop.</param>
    /// <param name="end">The plan's end pose.</param>
    /// <returns>The RPO note.</returns>
    internal static string PushPastNote(PushPastStop stop, PushbackPose end)
    {
        LatLon nose = GeoMath.ProjectPoint(end.Position, new TrueHeading(end.NoseTrueDeg), stop.NoseOffsetFt / GeoMath.FeetPerNm);
        double clearFt = PerpendicularFt(stop.Line, stop.Past, nose);
        string relation = stop.Side == PushPastSide.JoinPastPoint ? "clear of" : "past";
        string note = $"(nose {clearFt:F0} ft {relation} {stop.Past.Label})";
        return stop.Past.Projected ? $"{note} (past point projected onto {stop.Line.Taxiway})" : note;
    }

    /// <summary>
    /// A <see cref="TugStopsInTaxiwayClearanceWarning"/> for each other movement-area taxiway meeting the push taxiway whose
    /// junction lies, along the line, within its half object-free area of the stopped airframe.
    /// </summary>
    private static IEnumerable<TugPlanWarning> StopsInClearanceWarnings(PushPastStop stop, PushbackPose end)
    {
        PushPastLine line = stop.Line;
        return line
            .Layout.GetNodesOnTaxiway(line.Taxiway)
            .SelectMany(n => n.Edges.OfType<GroundEdge>().Where(e => IsOtherTaxiway(line, stop.Past, e)).Select(e => (Node: n, Name: e.TaxiwayName)))
            .Where(j => IsInClearance(line, stop.NoseOffsetFt, end, j))
            .Select(j => j.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => new TugStopsInTaxiwayClearanceWarning(name));
    }

    private static bool IsOtherTaxiway(PushPastLine line, PushPastPoint past, GroundEdge edge) =>
        !edge.MatchesTaxiway(line.Taxiway)
        && !edge.IsRunwayCenterline
        && !edge.IsRunwayCrossingLink
        && line.Classification.IsMovementArea(edge.TaxiwayName)
        && !string.Equals(edge.TaxiwayName, past.Label, StringComparison.OrdinalIgnoreCase);

    private static bool IsInClearance(PushPastLine line, double halfLengthFt, PushbackPose end, (GroundNode Node, string Name) junction)
    {
        var travel = new TrueHeading(end.NoseTrueDeg + 180.0);
        double alongFt = GeoMath.AlongTrackDistanceNm(junction.Node.Position, end.Position, travel) * GeoMath.FeetPerNm;
        double acrossFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(junction.Node.Position, end.Position, travel)) * GeoMath.FeetPerNm;
        double gapFt = Math.Max(0.0, Math.Abs(alongFt) - halfLengthFt);
        AirplaneDesignGroup group = AirplaneDesignGroups.ForTaxiway(line.Layout, line.Classification, junction.Name);
        return (acrossFt <= PushPastJunctionOnLineFt) && (gapFt < AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(group));
    }

    private static void LogPushPast(string callsign, PushPastStop stop)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushbackPUSHPPastOnXFt(
                callsign,
                stop.Past.Label,
                stop.Line.Taxiway,
                stop.AlongFt,
                stop.Line.Join.Id,
                stop.Side,
                stop.Past.HalfWidthFt,
                stop.FilletTangentFt,
                stop.ClearanceFt,
                stop.LineNode.Id,
                stop.NoseTrueDeg
            );
        }
    }

    /// <summary>What a PUSHP's planning reads from the dispatch.</summary>
    private sealed record PushPastContext(
        AircraftState Aircraft,
        PushbackPastCommand Push,
        AirportGroundLayout Layout,
        Func<IReadOnlyList<AircraftState>>? ListAircraft,
        ActiveRunways ActiveRunways,
        bool AtStand
    );
}

/// <summary>
/// The push taxiway a PUSHP stops on: from the join (the taxiway's exit node nearest the aircraft), on the facing snapped
/// onto the taxiway there; the tail travels the reciprocal. Positions along it are walked along its straight edges
/// (<see cref="At"/>), so a bent taxiway is followed, not cut.
/// </summary>
/// <param name="Layout">The airport's ground layout.</param>
/// <param name="Classification">The layout's movement-area classification.</param>
/// <param name="Join">Where the push meets the taxiway.</param>
/// <param name="Taxiway">The push taxiway.</param>
/// <param name="NoseTrueDeg">The facing along the taxiway at the join, degrees true.</param>
internal sealed record PushPastLine(
    AirportGroundLayout Layout,
    MovementAreaClassification Classification,
    GroundNode Join,
    string Taxiway,
    double NoseTrueDeg
)
{
    /// <summary>The most the walk turns at a node to carry on along the taxiway, degrees.</summary>
    private const double MaxWalkTurnDeg = 60.0;

    /// <summary>The most a walk's first edge may lie off its starting direction: any edge on that side of the start node, degrees.</summary>
    internal const double MaxFirstTurnDeg = 90.0;

    /// <summary>The direction the tail travels along the line at the join, degrees true.</summary>
    internal double TravelTrueDeg => new TrueHeading(NoseTrueDeg).ToReciprocal().Degrees;

    /// <summary>The push taxiway's design group.</summary>
    internal AirplaneDesignGroup Group => AirplaneDesignGroups.ForTaxiway(Layout, Classification, Taxiway);

    /// <summary>A point's signed straight-line distance from the join in the tail-travel direction, feet.</summary>
    internal double AlongFt(LatLon point) => GeoMath.AlongTrackDistanceNm(point, Join.Position, new TrueHeading(TravelTrueDeg)) * GeoMath.FeetPerNm;

    /// <summary>
    /// The point <paramref name="alongFt"/> from the join along the taxiway's edges in the tail-travel direction (negative:
    /// toward the nose), carrying on nearest straight ahead at each node and past the taxiway's end on its last bearing
    /// (<see cref="PushWalkPoint.BeyondEnd"/>).
    /// </summary>
    internal PushWalkPoint At(double alongFt) => alongFt >= 0.0 ? Walk(TravelTrueDeg, alongFt) : Walk(NoseTrueDeg, -alongFt).Reversed();

    /// <summary>A point's perpendicular projection onto the line through the join.</summary>
    internal LatLon Project(LatLon point)
    {
        double alongFt = AlongFt(point);
        double headingDeg = alongFt >= 0.0 ? TravelTrueDeg : NoseTrueDeg;
        return GeoMath.ProjectPoint(Join.Position, new TrueHeading(headingDeg), Math.Abs(alongFt) / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// The taxiway's straight edges from the join in the tail-travel direction, through the one starting at
    /// <paramref name="last"/>.
    /// </summary>
    internal IEnumerable<PushWalkEdge> EdgesThrough(GroundNode last)
    {
        foreach (PushWalkEdge edge in EdgesFrom(Join, Taxiway, TravelTrueDeg, MaxWalkTurnDeg))
        {
            yield return edge;
            if (edge.From.Id == last.Id)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// <paramref name="taxiway"/>'s straight edges walked from <paramref name="start"/>: the first the nearest
    /// <paramref name="headingDeg"/> within <paramref name="firstTurnLimitDeg"/>, then at each node the one nearest straight
    /// ahead within <see cref="MaxWalkTurnDeg"/>, until none is or the walk comes back to a node it passed.
    /// </summary>
    /// <param name="start">The node the walk starts at.</param>
    /// <param name="taxiway">The taxiway walked.</param>
    /// <param name="headingDeg">The direction to start in, degrees true.</param>
    /// <param name="firstTurnLimitDeg">How far the first edge may lie off that direction, degrees.</param>
    /// <returns>The edges in walk order.</returns>
    internal static IEnumerable<PushWalkEdge> EdgesFrom(GroundNode start, string taxiway, double headingDeg, double firstTurnLimitDeg)
    {
        var passed = new HashSet<int> { start.Id };
        GroundNode at = start;
        double startFt = 0.0;
        PushWalkEdge? previous = null;
        while (
            NextEdge(at, previous?.Edge, taxiway, previous?.BearingDeg ?? headingDeg, previous is null ? firstTurnLimitDeg : MaxWalkTurnDeg)
                is { } edge
        )
        {
            GroundNode next = edge.OtherNode(at);
            var walked = new PushWalkEdge(edge, at, GeoMath.BearingTo(at.Position, next.Position), startFt, edge.DistanceNm * GeoMath.FeetPerNm);
            yield return walked;
            if (!passed.Add(next.Id))
            {
                yield break;
            }

            startFt = walked.EndFt;
            at = next;
            previous = walked;
        }
    }

    private PushWalkPoint Walk(double startDeg, double distanceFt)
    {
        PushWalkEdge? last = null;
        foreach (PushWalkEdge edge in EdgesFrom(Join, Taxiway, startDeg, MaxWalkTurnDeg))
        {
            if (distanceFt <= edge.EndFt)
            {
                return edge.PointAt(distanceFt);
            }

            last = edge;
        }

        if (last is not { } tail)
        {
            LatLon ahead = GeoMath.ProjectPoint(Join.Position, new TrueHeading(startDeg), distanceFt / GeoMath.FeetPerNm);
            return new PushWalkPoint(ahead, startDeg, Join) { BeyondEnd = true };
        }

        LatLon beyond = GeoMath.ProjectPoint(tail.To.Position, new TrueHeading(tail.BearingDeg), (distanceFt - tail.EndFt) / GeoMath.FeetPerNm);
        return new PushWalkPoint(beyond, tail.BearingDeg, tail.To) { BeyondEnd = true };
    }

    private static GroundEdge? NextEdge(GroundNode at, GroundEdge? came, string taxiway, double headingDeg, double turnLimitDeg) =>
        at
            .Edges.OfType<GroundEdge>()
            .Where(e => !ReferenceEquals(e, came) && e.MatchesTaxiway(taxiway))
            .Select(e => (Edge: e, OffDeg: GeoMath.AbsBearingDifference(GeoMath.BearingTo(at.Position, e.OtherNode(at).Position), headingDeg)))
            .Where(c => c.OffDeg < turnLimitDeg)
            .OrderBy(c => c.OffDeg)
            .Select(c => c.Edge)
            .FirstOrDefault();
}

/// <summary>A point walked along the push taxiway.</summary>
/// <param name="Point">The point.</param>
/// <param name="TravelTrueDeg">The direction of the walk there (the edge's bearing), degrees true.</param>
/// <param name="From">The node at the start of the edge that holds the point (the walk's last node past its end).</param>
internal readonly record struct PushWalkPoint(LatLon Point, double TravelTrueDeg, GroundNode From)
{
    /// <summary>The point lies past the walk's last edge: off the taxiway's end, or past a turn of it too sharp to walk.</summary>
    internal bool BeyondEnd { get; init; }

    /// <summary>The same point walked the other way.</summary>
    internal PushWalkPoint Reversed() => this with { TravelTrueDeg = new TrueHeading(TravelTrueDeg + 180.0).Degrees };
}

/// <summary>A straight edge of the push taxiway, walked (<see cref="PushPastLine.EdgesFrom"/>).</summary>
/// <param name="Edge">The edge.</param>
/// <param name="From">The node the walk enters it at.</param>
/// <param name="BearingDeg">Its bearing in the walk's direction, degrees true.</param>
/// <param name="StartFt">How far along the walk it starts, feet.</param>
/// <param name="LengthFt">Its length, feet.</param>
internal readonly record struct PushWalkEdge(GroundEdge Edge, GroundNode From, double BearingDeg, double StartFt, double LengthFt)
{
    /// <summary>The node the walk leaves it at.</summary>
    internal GroundNode To => Edge.OtherNode(From);

    /// <summary>How far along the walk it ends, feet.</summary>
    internal double EndFt => StartFt + LengthFt;

    /// <summary>The point <paramref name="alongFt"/> along the walk, on this edge.</summary>
    internal PushWalkPoint PointAt(double alongFt) =>
        new(GeoMath.ProjectPoint(From.Position, new TrueHeading(BearingDeg), (alongFt - StartFt) / GeoMath.FeetPerNm), BearingDeg, From);
}

/// <summary>One line move of a PUSHP tow along the push taxiway (<see cref="GroundCommandHandler.PushPastLegs"/>).</summary>
/// <param name="LineNode">The node the leg's line runs through: its chord's first node; on the last leg, a node on the stop line.</param>
/// <param name="TravelTrueDeg">The tail's direction of travel along the line, degrees true.</param>
/// <param name="LengthFt">How far the leg runs from its start node to its bend node (on the last leg, to the stop), feet.</param>
/// <param name="StopAt">Where along the line the reference point stops: the turn's lead point, or the stop on the last leg.</param>
internal sealed record PushPastLeg(GroundNode LineNode, double TravelTrueDeg, double LengthFt, LatLon StopAt)
{
    private readonly GroundNode? _startNode;

    /// <summary>How far short of its bend node the leg stops, the turn's lead R·tan(θ/2), feet; 0 on the last leg.</summary>
    internal double LeadFt { get; init; }

    /// <summary>
    /// The node the leg starts at: its line node, except on the last leg, whose run may start before the edge that holds
    /// the stop.
    /// </summary>
    internal GroundNode StartNode
    {
        get => _startNode ?? LineNode;
        init => _startNode = value;
    }

    /// <summary>How far the leg runs from its start node to where it stops, feet.</summary>
    internal double StretchFt => LengthFt - LeadFt;
}

/// <summary>X's point on the push taxiway.</summary>
/// <param name="Label">How refusals and notes name X: <c>G</c>, <c>spot 24</c>, <c>gate B14</c>, <c>node 1926</c>.</param>
/// <param name="Point">The point on the push taxiway.</param>
/// <param name="Node">The node there, when X's point is a node on the push taxiway; null for a projection.</param>
/// <param name="HalfWidthFt">H(X), feet.</param>
/// <param name="Projected">X's point is the perpendicular projection, no lead-in reaching the push taxiway.</param>
/// <param name="LineTrueDeg">X's clearance line's bearing through the point, degrees true; null for square across the push taxiway.</param>
internal sealed record PushPastPoint(string Label, LatLon Point, GroundNode? Node, double HalfWidthFt, bool Projected, double? LineTrueDeg);

/// <summary>Which side of the join X lies on (<see cref="GroundCommandHandler.ClassifyPushPastSide"/>).</summary>
internal enum PushPastSide
{
    /// <summary>At or beyond the join in the tail-travel direction: the stop is extended past X.</summary>
    Behind,

    /// <summary>Short of the join but inside X's clearance: the lined-up stop, extended until the nose clears.</summary>
    JoinPastPoint,

    /// <summary>On the nose side beyond X's clearance: refused.</summary>
    NoseSide,
}

/// <summary>A PUSHP's stop.</summary>
/// <param name="Line">The push taxiway.</param>
/// <param name="Past">X's point.</param>
/// <param name="FilletTangentFt">The fillet tangent distance on the push side at X, feet; 0 for none.</param>
/// <param name="ClearanceFt">max(H(X), the fillet tangent) + 5 ft.</param>
/// <param name="AlongFt">X's signed distance from the join in the tail-travel direction, feet.</param>
/// <param name="StopAt">Where the reference point stops, on the push taxiway's centreline.</param>
/// <param name="NoseOffsetFt">The nose's distance ahead of the reference point, feet.</param>
/// <param name="NoseTrueDeg">The facing to end on: along the stop line, degrees true.</param>
/// <param name="LineNode">The node at the start of the edge that holds the stop.</param>
internal sealed record PushPastStop(
    PushPastLine Line,
    PushPastPoint Past,
    double FilletTangentFt,
    double ClearanceFt,
    double AlongFt,
    LatLon StopAt,
    double NoseOffsetFt,
    double NoseTrueDeg,
    GroundNode LineNode
)
{
    /// <summary>Which side of the join X lies on.</summary>
    internal PushPastSide Side => GroundCommandHandler.ClassifyPushPastSide(AlongFt, ClearanceFt);

    /// <summary>The stop lies past the push taxiway's last edge, or no stop clears X within the search: refused.</summary>
    internal bool BeyondTaxiwayEnd { get; init; }
}

/// <summary>A resolved PUSHP, or why it cannot be resolved.</summary>
/// <param name="Stop">The stop, or null when refused.</param>
/// <param name="Refusal">The refusal; empty when resolved.</param>
internal readonly record struct PushPastResolution(PushPastStop? Stop, string Refusal)
{
    internal static PushPastResolution Refused(string refusal) => new(null, refusal);

    internal static PushPastResolution Of(PushPastStop stop) => new(stop, string.Empty);
}

internal static partial class GroundCommandHandlerPushPastLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Pushback] PUSHP on {Twy}: the turn leads into and out of the leg from node {Node} ({InFt:F0} + {OutFt:F0} ft) "
            + "are longer than the leg ({LengthFt:F0} ft)"
    )]
    internal static partial void PushbackPUSHPOnTheTurnLeads(this ILogger logger, string twy, int node, double inFt, double outFt, double lengthFt);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Pushback] {Callsign}: PUSHP past {Past} on {Twy}: X {AlongFt:F0} ft from join {Join} ({Side}), H {HalfFt:F1} ft,"
            + " fillet {TangentFt:F1} ft, clearance {ClearanceFt:F1} ft, stop edge node {LineNode}, nose {Nose:F1}°"
    )]
    internal static partial void PushbackPUSHPPastOnXFt(
        this ILogger logger,
        string callsign,
        string past,
        string twy,
        double alongFt,
        int join,
        PushPastSide side,
        double halfFt,
        double tangentFt,
        double clearanceFt,
        int lineNode,
        double nose
    );
}

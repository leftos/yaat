using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Phases.Ground;

/// <summary>Turn-about geometry: square stop lines, junction pavement, roll-out holds, re-aims, jogs and ramp-lane reversals.</summary>
public sealed partial class GroundNavigator
{
    /// <summary>
    /// Drop the offset line the held straight is on and lay it on <paramref name="centreline"/> (the edge's own bearing)
    /// through <paramref name="stop"/>, from abeam the offset line's start; the offset is dropped whether or not the stop is
    /// ahead on that line.
    /// </summary>
    private void ReLayHeldStraightSquareToStop(PhaseContext ctx, LatLon stop, TrueHeading centreline)
    {
        double offsetFt = _turnAboutRollOutOffsetFt;
        _turnAboutRollOutOffsetFt = 0.0;
        if (LayStraightSquareToStop(stop, new LatLon(_segmentFromLat, _segmentFromLon), centreline))
        {
            Log.NavStopAtNodeOnThe(ctx.Aircraft.Callsign, TargetNodeId, offsetFt, centreline.Degrees);
            return;
        }

        Log.NavStopAtNodeOnThe2(ctx.Aircraft.Callsign, TargetNodeId, offsetFt, centreline.Degrees);
    }

    /// <summary>
    /// Lay the straight to <paramref name="stop"/> on the line through it on <paramref name="bearing"/> (the taxiway edge's
    /// own bearing, off whose centreline the aircraft rolled out of a turn about), from abeam <paramref name="from"/>, so
    /// the aircraft re-acquires the centreline and stops on it square to the bar rather than on the chord from where it
    /// stands. Returns false, leaving the line as it is, when the stop is not ahead of <paramref name="from"/> on that
    /// bearing.
    /// </summary>
    private bool LayStraightSquareToStop(LatLon stop, LatLon from, TrueHeading bearing)
    {
        double lineLengthNm = GeoMath.AlongTrackDistanceNm(stop, from, bearing);
        if (lineLengthNm <= 0.0)
        {
            return false;
        }

        LatLon lineFrom = GeoMath.ProjectPoint(stop, new TrueHeading(bearing.Degrees + 180.0), lineLengthNm);
        _segmentFromLat = lineFrom.Lat;
        _segmentFromLon = lineFrom.Lon;
        _turnAboutSquareStopLine = true;
        return true;
    }

    /// <summary>
    /// The taxiway an aircraft at rest stands on, as its unable names it: that of the straight taxi edge it is on
    /// (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>); standing on a node, where no edge's perpendicular falls
    /// strictly inside it, that of the straight taxi edge adjoining the nearest node, within
    /// <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>, that lies most nearly along its heading either way. Null when
    /// there is neither, or the edge has no name.
    /// </summary>
    private static string? TaxiwayStoodOn(PhaseContext ctx)
    {
        if (ctx.GroundLayout is not { } layout)
        {
            return null;
        }

        LatLon position = ctx.Aircraft.Position;
        GroundEdge? edge = layout.FindOccupiedTaxiEdge(position) ?? AdjoiningTaxiEdgeAlong(layout, position, ctx.Aircraft.TrueHeading.Degrees);
        return (edge?.TaxiwayName is { Length: > 0 } name) ? name : null;
    }

    /// <summary>
    /// The straight taxi edge (no runway centreline, no ramp connector) adjoining the node nearest <paramref name="position"/>,
    /// when that node lies within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>, whose bearing from the node lies
    /// nearest <paramref name="headingDeg"/> or its reciprocal; null when there is none.
    /// </summary>
    private static GroundEdge? AdjoiningTaxiEdgeAlong(AirportGroundLayout layout, LatLon position, double headingDeg)
    {
        if (
            (layout.FindNearestNode(position) is not { } node)
            || ((GeoMath.DistanceNm(position, node.Position) * GeoMath.FeetPerNm) > AirportGroundLayout.OnTaxiEdgeMaxOffsetFt)
        )
        {
            return null;
        }

        double AxisOffDeg(GroundEdge edge)
        {
            double offDeg = GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, edge.OtherNode(node).Position), headingDeg);
            return Math.Min(offDeg, 180.0 - offDeg);
        }

        return node.Edges.OfType<GroundEdge>().Where(e => !e.IsRunwayCenterline && !e.IsRamp).MinBy(AxisOffDeg);
    }

    /// <summary>
    /// The runway an unable names for <paramref name="runway"/>, as a runway-crossing hold short's report names it: the end a pilot
    /// names it by (<see cref="RunwayCrossingEnd.Spoken"/>: the active end, else the nearest).
    /// </summary>
    private static string RunwayNamed(PhaseContext ctx, RunwayInfo runway) =>
        RunwayCrossingEnd.Spoken(ctx.Aircraft, runway.Id.ToString(), ctx.GroundLayout, ctx.ActiveRunways);

    /// <summary>
    /// The unable an aircraft with no room to turn about says (<see cref="_turnAboutHold"/>), routed as a pilot's unsolicited call
    /// is (<see cref="PilotResponder.RouteByTunedPosition"/>): with a runway, the refusal that holds short of it
    /// (<see cref="PilotResponder.BuildUnableNoRoomToTurnAroundAtRunway"/>), else the one that asks for a route ahead
    /// (<see cref="PilotResponder.BuildUnableNoRoomToTurnAround"/>), each naming <paramref name="hold"/>'s taxiway when it
    /// stands on one. Said from the first tick of the stop, whose context carries the session's solo mode and student
    /// position; the stop is planned when the clearance is dispatched, whose context does not.
    /// </summary>
    private static void SayUnableToTurnAbout(PhaseContext ctx, TurnAboutHold hold)
    {
        PilotSpeechText unable = (hold.Runway, hold.Taxiway) switch
        {
            ({ } runway, var taxiway) => PilotResponder.BuildUnableNoRoomToTurnAroundAtRunway(ctx.Aircraft, taxiway, runway),
            (null, var taxiway) => PilotResponder.BuildUnableNoRoomToTurnAround(ctx.Aircraft, taxiway),
        };
        PilotResponder.RouteByTunedPosition(ctx.Aircraft, PilotReportRouting.From(ctx), unable);
    }

    /// <summary>
    /// Whether a rolling jet's taxi-rate stop straight ahead, <paramref name="taxiStopFt"/> on from where it stands, ends on the
    /// straight edge continuing <paramref name="junction"/>'s occupied edge past its node ahead (<see cref="TurnAboutContinuation"/>)
    /// (<see cref="HoldUnableToTurnAbout"/>): that edge is longer than the stop's overrun past the node (a runway's hold line
    /// beyond is the caller's footprint check, <see cref="LeadingPartsCrossing"/>), and the stop, its chord from the
    /// aircraft with it, stays on the junction's pavement (<see cref="StopStaysOnJunctionPavement"/>). Logged when it does not.
    /// </summary>
    private static bool TaxiRateStopStaysOnTheContinuation(
        PhaseContext ctx,
        (GroundEdge Occupied, GroundNode NodeAhead) junction,
        double forwardDeg,
        double taxiStopFt
    )
    {
        GroundNode nodeAhead = junction.NodeAhead;
        if (TurnAboutContinuation(ctx, junction, forwardDeg) is not { } next)
        {
            return false;
        }

        GroundNode farNode = next.OtherNode(nodeAhead);
        double overrunFt = taxiStopFt - ToNodeAheadFt(ctx, nodeAhead, forwardDeg);
        double continuationFt = next.DistanceNm * GeoMath.FeetPerNm;
        LatLon stopPoint = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(forwardDeg), taxiStopFt / GeoMath.FeetPerNm);
        double boundFt = JunctionPavementBoundFt(ctx);
        bool stays =
            (overrunFt < continuationFt)
            && StopStaysOnJunctionPavement(nodeAhead, ctx.Aircraft.Position, stopPoint, boundFt, TurnAboutFitOf(ctx).RadiusFt);
        if (!stays)
        {
            Log.NavATaxiRateStopFt(ctx.Aircraft.Callsign, overrunFt, nodeAhead.Id, next.TaxiwayName, nodeAhead.Id, farNode.Id, continuationFt);
        }

        return stays;
    }

    /// <summary>How far (deg) <paramref name="edge"/>, leaving <paramref name="node"/>, bends off <paramref name="forwardDeg"/>.</summary>
    private static double BendDeg(GroundNode node, GroundEdge edge, double forwardDeg) =>
        GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, edge.OtherNode(node).Position), forwardDeg);

    /// <summary>
    /// How far (ft) an aircraft rolls braking from <paramref name="speedKts"/> to <paramref name="pivotKts"/> at
    /// <paramref name="rateKtsPerSec"/>.
    /// </summary>
    private static double BrakeToPivotFt(double speedKts, double pivotKts, double rateKtsPerSec) =>
        Math.Max(0.0, (speedKts * speedKts) - (pivotKts * pivotKts)) / (2.0 * rateKtsPerSec) * GroundStopBraking.FeetPerSecondPerKt;

    /// <summary>The bearing (deg true) along <paramref name="edge"/> nearer <paramref name="headingDeg"/>: the way an aircraft on it rolls.</summary>
    private static double ForwardBearingDeg(GroundEdge edge, double headingDeg)
    {
        double edgeBearingDeg = GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position);
        return (GeoMath.AbsBearingDifference(edgeBearingDeg, headingDeg) <= 90.0) ? edgeBearingDeg : (edgeBearingDeg + 180.0) % 360.0;
    }

    /// <summary>The end node of <paramref name="edge"/> that <paramref name="forwardDeg"/> runs toward.</summary>
    private static GroundNode NodeAhead(GroundEdge edge, double forwardDeg) =>
        (GeoMath.AbsBearingDifference(GeoMath.BearingTo(edge.Nodes[0].Position, edge.Nodes[1].Position), forwardDeg) <= 90.0)
            ? edge.Nodes[1]
            : edge.Nodes[0];

    /// <summary>
    /// The pavement a turn about at <paramref name="node"/>, or a brake leg's chord through it, may use, as centreline pieces:
    /// the straight edges meeting at the node, and the junction's own corner fillets (<see cref="JunctionFillets"/>), each
    /// fillet as <see cref="FilletPavementPieces"/> chords along its curve.
    /// </summary>
    private static List<(LatLon A, LatLon B)> JunctionPavement(GroundNode node) =>
        [
            .. node.Edges.OfType<GroundEdge>().Select(e => (e.Nodes[0].Position, e.Nodes[1].Position)),
            .. JunctionFillets(node).SelectMany(FilletCentreline),
        ];

    /// <summary>
    /// The junction's own corner fillets at <paramref name="node"/> (<see cref="JunctionPavement"/>): the <see cref="GroundArc"/>s
    /// at the node or at the far end of one of the straight edges meeting there whose tangent nodes all lie within
    /// <see cref="JunctionFilletReachFt"/> of the node, never a neighbouring junction's.
    /// </summary>
    private static GroundArc[] JunctionFillets(GroundNode node) =>
        [
            .. node
                .Edges.OfType<GroundEdge>()
                .Select(e => e.OtherNode(node))
                .Prepend(node)
                .SelectMany(n => n.Edges.OfType<GroundArc>())
                .Distinct()
                .Where(a => a.Nodes.All(n => FeetBetween(node.Position, n.Position) <= JunctionFilletReachFt)),
        ];

    /// <summary><paramref name="fillet"/>'s curve as <see cref="FilletPavementPieces"/> chords, evenly spaced in the curve parameter.</summary>
    private static IEnumerable<(LatLon A, LatLon B)> FilletCentreline(GroundArc fillet)
    {
        CubicBezier curve = fillet.ToBezier();
        LatLon previous = fillet.Nodes[0].Position;
        for (int i = 1; i <= FilletPavementPieces; i++)
        {
            (double lat, double lon) = curve.Evaluate((double)i / FilletPavementPieces);
            var point = new LatLon(lat, lon);
            yield return (previous, point);
            previous = point;
        }
    }

    /// <summary>
    /// How far (ft) the centre of a <paramref name="aircraftType"/> may stray from a junction's centrelines and corner fillets
    /// (<see cref="StaysOnJunctionPavement"/>) with its main gear still on the pavement: its taxiway half-width
    /// (<see cref="TurnAboutFitResult.HalfWidthFt"/>), less half its main-gear width where the FAA record gives one.
    /// </summary>
    internal static double JunctionPavementBoundFt(string aircraftType, AircraftCategory category) =>
        TurnAboutFit.Evaluate(aircraftType, category).HalfWidthFt - ((MainGearWidthFt(aircraftType) ?? 0.0) / 2.0);

    /// <summary>
    /// <see cref="JunctionPavementBoundFt(string, AircraftCategory)"/> for the aircraft of <paramref name="ctx"/>: a junction's
    /// pavement is bounded by the type's taxiway half-width wherever the aircraft stands, a runway node's taxiway stubs
    /// included. Only the turn about on a runway centreline edge itself is judged against the runway's half-width
    /// (<see cref="TurnAboutFitOf"/>).
    /// </summary>
    public static double JunctionPavementBoundFt(PhaseContext ctx) => JunctionPavementBoundFt(ctx.Aircraft.AircraftType, ctx.Category);

    /// <summary>
    /// Whether every one of <paramref name="samples"/> lies within <paramref name="boundFt"/> of the pavement at
    /// <paramref name="node"/> (<see cref="JunctionPavement"/>): the straight edges meeting there and its corner fillets.
    /// </summary>
    public static bool StaysOnJunctionPavement(GroundNode node, IEnumerable<LatLon> samples, double boundFt) =>
        SamplesStayOnPavement(samples, JunctionPavement(node), boundFt);

    /// <summary>
    /// Whether the straight chord from <paramref name="from"/> (the aircraft) to <paramref name="to"/>, sampled every
    /// <see cref="ChordSampleSpacingFt"/>, stays on the pavement at <paramref name="node"/> (<see cref="StaysOnJunctionPavement"/>)
    /// inside the junction: the brake leg a rolling turn about flies onto the straight edge beyond the node. The aircraft's own
    /// position is on pavement whatever its offset, so only the stretch inside the junction is held to it: the samples no
    /// farther from the node than its farthest fillet tangent point (<see cref="JunctionFillets"/>), or, at a node with no
    /// fillet, those at least <paramref name="clearOfStartFt"/> past <paramref name="from"/>.
    /// </summary>
    public static bool ChordStaysOnJunctionPavement(GroundNode node, LatLon from, LatLon to, double boundFt, double clearOfStartFt)
    {
        double lengthFt = GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
        int pieces = Math.Max(1, (int)Math.Ceiling(lengthFt / ChordSampleSpacingFt));
        var bearing = new TrueHeading(GeoMath.BearingTo(from, to));
        GroundArc[] fillets = JunctionFillets(node);
        double junctionReachFt = fillets.SelectMany(a => a.Nodes).Select(n => FeetBetween(node.Position, n.Position)).DefaultIfEmpty(0.0).Max();
        bool InsideJunction(LatLon p) =>
            (fillets.Length > 0) ? (FeetBetween(node.Position, p) <= junctionReachFt) : (FeetBetween(from, p) >= clearOfStartFt);
        IEnumerable<LatLon> samples = Enumerable
            .Range(0, pieces + 1)
            .Select(i => GeoMath.ProjectPoint(from, bearing, lengthFt * i / pieces / GeoMath.FeetPerNm))
            .Where(InsideJunction);
        return StaysOnJunctionPavement(node, samples, boundFt);
    }

    /// <summary>
    /// Whether a stop straight ahead from <paramref name="from"/> (the aircraft) to <paramref name="stop"/>, past
    /// <paramref name="node"/>, stays on that junction's pavement: its chord inside the junction
    /// (<see cref="ChordStaysOnJunctionPavement"/>), and the stop point itself wherever it lies (<see cref="StaysOnJunctionPavement"/>).
    /// </summary>
    public static bool StopStaysOnJunctionPavement(GroundNode node, LatLon from, LatLon stop, double boundFt, double clearOfStartFt) =>
        ChordStaysOnJunctionPavement(node, from, stop, boundFt, clearOfStartFt) && StaysOnJunctionPavement(node, [stop], boundFt);

    /// <summary>How far apart (ft) <paramref name="a"/> and <paramref name="b"/> are.</summary>
    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>
    /// Whether every one of <paramref name="samples"/> lies within <paramref name="boundFt"/> of one of <paramref name="pavement"/>.
    /// </summary>
    private static bool SamplesStayOnPavement(IEnumerable<LatLon> samples, List<(LatLon A, LatLon B)> pavement, double boundFt) =>
        samples.All(p => pavement.Any(l => GeoMath.DistanceToSegmentFt(p, l.A, l.B) <= boundFt));

    /// <summary>
    /// Whether every sample of <paramref name="plan"/>'s jog and reversal lies on <paramref name="pavement"/>, the junction's
    /// pavement a turn about at a node may use (<see cref="JunctionPavement"/>), within <see cref="JunctionPavementBoundFt"/>.
    /// </summary>
    private static bool ArcsStayOnPavement(PhaseContext ctx, TaxiwayTurnAboutPlan plan, List<(LatLon A, LatLon B)> pavement)
    {
        double boundFt = JunctionPavementBoundFt(ctx);
        IEnumerable<LatLon> samples = (plan.Jog is { } jog ? ArcSamples(jog) : []).Concat(ArcSamples(plan.Reversal));
        bool stays = SamplesStayOnPavement(samples, pavement, boundFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTurnAboutAtAJunction(ctx.Aircraft.Callsign, stays ? "stays" : "does not stay", boundFt);
        }
        return stays;
    }

    /// <summary>
    /// Whether the reversal from <paramref name="start"/>'s pose has a tangent through <paramref name="aimNode"/>, the node
    /// a turning diameter away it would have been aimed at. Without one there is no turn about at all and the alignment
    /// falls back to the comfortable-radius aims, whatever the re-aim or the roll-out would make of it.
    /// </summary>
    private static bool ReversalReachesAimNode(PhaseContext ctx, TurnAboutStart start, int toNodeId, LatLon aimNode)
    {
        PathPrimitiveSlowTurn? reversalToAimNode = PathPrimitiveBuilder.SlowTurnToPointDirected(
            fromLat: start.From.Lat,
            fromLon: start.From.Lon,
            fromHdgDeg: start.FromHdgDeg,
            radiusFt: start.RadiusFt,
            targetLat: aimNode.Lat,
            targetLon: aimNode.Lon,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, start.RadiusFt),
            toNodeId: toNodeId,
            rightTurn: start.RightTurn
        );
        if (reversalToAimNode is not null)
        {
            return true;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavNoTurnAboutOnAt(ctx.Aircraft.Callsign, start.Edge.TaxiwayName, start.RadiusFt, start.Jog?.SweepDeg ?? 0.0);
        }
        return false;
    }

    /// <summary>
    /// The turn about's plan when its reversal is not re-aimed: the jog, then the reversal rolled out on the edge's own
    /// bearing back toward <paramref name="seg"/>'s to-node, with whether the straight after it holds that bearing to
    /// abeam the node (<see cref="HoldsRollOutBearing"/>).
    /// </summary>
    private static TaxiwayTurnAboutPlan BuildRolledOutTurnAbout(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        TurnAboutStart start,
        double nextTurnDeg
    )
    {
        PathPrimitiveSlowTurn reversal = PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: start.From.Lat,
            fromLon: start.From.Lon,
            fromHdgDeg: start.FromHdgDeg,
            toHdgDeg: ReversedEdgeBearingDeg(start.Edge, start.ReturnNodeId),
            radiusFt: start.RadiusFt,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, start.RadiusFt),
            toNodeId: seg.FromNodeId,
            rightTurn: start.RightTurn
        );
        return new TaxiwayTurnAboutPlan
        {
            Edge = start.Edge,
            Jog = start.Jog,
            Reversal = reversal,
            AimSegmentIndex = -1,
            ReversalFlip = start.ReversalFlip,
            RollsOutAlongEdge = HoldsRollOutBearing(route, seg, ctx, reversal, nextTurnDeg),
        };
    }

    /// <summary>
    /// Whether the straight after a rolled-out <paramref name="reversal"/> holds its bearing to abeam <paramref name="seg"/>'s
    /// to-node (<see cref="_turnAboutRollsOutAlongEdge"/>) rather than re-centring on the node. The reversal ends off the
    /// centreline on the side opposite its own sense (a radius off after the jog, a diameter after a helicopter's lone
    /// arc), so this is only when the route then turns more than <see cref="EntryAlignmentThresholdDeg"/> to that side
    /// onto a straight edge, the aircraft already on the inside of the turn; when the main gear at that offset stays
    /// within the type's taxiway half-width (<see cref="TurnAboutFitResult.HalfWidthFt"/>) of the centreline; and when the straight is no longer than
    /// <see cref="RollOutHoldMaxRadii"/> turning radii. An aircraft type with no FAA main-gear width never holds it.
    /// </summary>
    private static bool HoldsRollOutBearing(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx,
        PathPrimitiveSlowTurn reversal,
        double nextTurnDeg
    )
    {
        int nextIndex = route.CurrentSegmentIndex + 1;
        bool straightNext = (nextIndex < route.Segments.Count) && (route.Segments[nextIndex].Edge.Edge is GroundEdge);
        bool insideNextTurn = (Math.Abs(nextTurnDeg) > EntryAlignmentThresholdDeg) && ((nextTurnDeg > 0.0) != reversal.RightTurn);
        if (!straightNext || !insideNextTurn)
        {
            return false;
        }

        if (IsBarNode(route, ctx, seg.ToNodeId))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.NavTurnAboutEndsAtThe(ctx.Aircraft.Callsign, seg.ToNodeId);
            }
            return false;
        }

        if (MainGearWidthFt(ctx.Aircraft.AircraftType) is not { } gearWidthFt)
        {
            Log.NavNoFAAMainGearWidth(ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            return false;
        }

        return RollOutHoldFits(ctx, seg, nextTurnDeg, reversal, gearWidthFt);
    }

    /// <summary>
    /// Whether the main gear of a <paramref name="gearWidthFt"/>-wide type stays within its taxiway half-width
    /// (<see cref="TurnAboutFitResult.HalfWidthFt"/>) of the centreline at the offset a rolled-out <paramref name="reversal"/>
    /// ends at, and the straight from its end to abeam the segment's to-node is no longer than <see cref="RollOutHoldMaxFt"/>
    /// for the route's next turn.
    /// </summary>
    private static bool RollOutHoldFits(
        PhaseContext ctx,
        TaxiRouteSegment seg,
        double nextTurnDeg,
        PathPrimitiveSlowTurn reversal,
        double gearWidthFt
    )
    {
        double offsetFt = (ctx.Category == AircraftCategory.Helicopter) ? 2.0 * reversal.RadiusFt : reversal.RadiusFt;
        var bearing = new TrueHeading(reversal.ExitTangentBearingDeg);
        double straightFt =
            GeoMath.AlongTrackDistanceNm(seg.Edge.ToNode.Position, PathPrimitiveBuilder.ExitPose(reversal).Position, bearing) * GeoMath.FeetPerNm;
        bool gearFits = (offsetFt + (gearWidthFt / 2.0)) <= TurnAboutFitOf(ctx).HalfWidthFt;
        double maxFt = RollOutHoldMaxFt(reversal.RadiusFt, offsetFt, MainGearRadiusFt(ctx), nextTurnDeg);
        bool shortEnough = straightFt <= maxFt;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavTurnAboutEndsFtInside(ctx.Aircraft.Callsign, offsetFt, seg.ToNodeId, straightFt, gearFits, shortEnough, maxFt);
        }
        return gearFits && shortEnough;
    }

    /// <summary>
    /// The longest straight (ft) a turn about holds its roll-out bearing over to abeam the node, rolled out
    /// <paramref name="offsetFt"/> (d) off the centreline on a turn-about radius of <paramref name="radiusFt"/> (R), with the
    /// route then turning <paramref name="nextTurnDeg"/> (δ) at the node: max(<see cref="RollOutHoldMaxRadii"/>·R,
    /// S + ρ·tan(|δ|/2) + R), ρ the comfortable main-gear radius <paramref name="mainGearRadiusFt"/>
    /// (<see cref="CategoryPerformance.MainGearTurnRadiusFt(AircraftCategory, string?)"/>) and S = 2ρ·sin φ,
    /// cos φ = 1 − d/(2ρ), the run an S-turn at ρ takes to bring the offset back to the centreline. Over a longer straight the pilot re-centres first (AIM 2-3-4.b.1):
    /// one no longer than that S-turn, the node turn's tangent length and a turning radius has no room to.
    /// </summary>
    private static double RollOutHoldMaxFt(double radiusFt, double offsetFt, double mainGearRadiusFt, double nextTurnDeg)
    {
        double cosPhi = Math.Clamp(1.0 - (offsetFt / (2.0 * mainGearRadiusFt)), -1.0, 1.0);
        double sTurnFt = 2.0 * mainGearRadiusFt * Math.Sin(Math.Acos(cosPhi));
        double halfTurnRad = Math.Abs(nextTurnDeg) * Math.PI / 360.0;
        return Math.Max(RollOutHoldMaxRadii * radiusFt, sTurnFt + (mainGearRadiusFt * Math.Tan(halfTurnRad)) + radiusFt);
    }

    /// <summary>
    /// The bearing (deg true) along <paramref name="edge"/> toward its end node <paramref name="toNodeId"/>: the way a turn
    /// about on it faces once reversed.
    /// </summary>
    private static double ReversedEdgeBearingDeg(GroundEdge edge, int toNodeId)
    {
        GroundNode to = (edge.Nodes[0].Id == toNodeId) ? edge.Nodes[0] : edge.Nodes[1];
        return GeoMath.BearingTo(edge.OtherNode(to).Position, to.Position);
    }

    /// <summary>
    /// A turn-about reversal aimed past the bend at the to-node of segment <paramref name="bendSegmentIndex"/>, from the
    /// aircraft's own pose with no jog, at the first node on the leg out of the bend a turning diameter from the aircraft
    /// (<see cref="FindAimNode"/>, which still stops at a bar), with the index of the segment that node ends.
    ///
    /// <para>
    /// Only when the bend qualifies (<see cref="ReAimBoundFt"/>) and the arc and the straight from it to that node stay, at
    /// every sample, within that bound of the turn-about edge's centreline or the outgoing leg's
    /// (<see cref="CutStaysOnPavement"/>). A cut that leaves those strips crosses the unpaved wedge between the two
    /// taxiways. Null otherwise.
    /// </para>
    /// </summary>
    private static (PathPrimitiveSlowTurn Arc, int SegmentIndex)? ReAimPastTheBend(
        TaxiRoute route,
        PhaseContext ctx,
        GroundEdge edge,
        (int BendSegmentIndex, bool RightTurn) bend,
        TurnAboutPose pose
    )
    {
        (int bendSegmentIndex, bool rightTurn) = bend;
        if (ReAimBoundFt(route, ctx, bendSegmentIndex, rightTurn) is not { } boundFt)
        {
            return null;
        }

        int outgoingIndex = bendSegmentIndex + 1;
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        if (FindAimNode(route, ctx, outgoingIndex, pose.Position, 2.0 * radiusFt) is not { } aim)
        {
            return null;
        }

        if (PavedCentrelines(edge, route, outgoingIndex, aim.SegmentIndex) is not { } centrelines)
        {
            return null;
        }

        var aimNode = new LatLon(aim.Lat, aim.Lon);
        PathPrimitiveSlowTurn? arc = PathPrimitiveBuilder.SlowTurnToPointDirected(
            fromLat: pose.Position.Lat,
            fromLon: pose.Position.Lon,
            fromHdgDeg: pose.HeadingDeg,
            radiusFt: radiusFt,
            targetLat: aimNode.Lat,
            targetLon: aimNode.Lon,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, radiusFt),
            toNodeId: route.Segments[route.CurrentSegmentIndex].FromNodeId,
            rightTurn: rightTurn
        );
        if (arc is null)
        {
            return null;
        }

        bool fits = CutStaysOnPavement(arc, aimNode, centrelines, boundFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavBendAtSegmentSNode(ctx.Aircraft.Callsign, bendSegmentIndex, aim.SegmentIndex, fits ? "stays" : "does not stay", boundFt);
        }
        return fits ? (arc, aim.SegmentIndex) : null;
    }

    /// <summary>
    /// The bound (ft) a cut past the bend at segment <paramref name="bendSegmentIndex"/>'s to-node must stay within of a
    /// centreline (<see cref="ReAimCutBoundFt"/>): the type's taxiway half-width less the further of its main and nose gear's
    /// reach outside the path. Null, and no re-aim, when no leg follows the bend, the bend node is a bar (a cut past it
    /// would drive through the hold-short without arriving at it), the bend does not run against the reversal's sense
    /// (<paramref name="rightTurn"/>) or is no sharper than <see cref="ReAimMinBendDeg"/> — the route would otherwise turn
    /// about to the node only to turn most of the way back — the type has no FAA main-gear width or wheelbase, or its gear
    /// reaches past the taxiway's half-width.
    /// </summary>
    private static double? ReAimBoundFt(TaxiRoute route, PhaseContext ctx, int bendSegmentIndex, bool rightTurn)
    {
        int outgoingIndex = bendSegmentIndex + 1;
        int bendNodeId = route.Segments[bendSegmentIndex].ToNodeId;
        if ((outgoingIndex >= route.Segments.Count) || IsBarNode(route, ctx, bendNodeId))
        {
            Log.NavNoReAimPastNode(ctx.Aircraft.Callsign, bendNodeId);
            return null;
        }

        double bendDeg = GeoMath.SignedBearingDifference(
            route.Segments[bendSegmentIndex].Edge.ArrivalBearing,
            route.Segments[outgoingIndex].Edge.DepartureBearing
        );
        if (((bendDeg > 0.0) == rightTurn) || (Math.Abs(bendDeg) <= ReAimMinBendDeg))
        {
            return null;
        }

        if (MainGearWidthFt(ctx.Aircraft.AircraftType) is not { } gearWidthFt)
        {
            Log.NavNoReAimNoFAA(ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            return null;
        }

        if (FaaAircraftDatabase.Get(ctx.Aircraft.AircraftType)?.WheelbaseFt is not { } wheelbaseFt)
        {
            Log.NavNoReAimNoFAA2(ctx.Aircraft.Callsign, ctx.Aircraft.AircraftType);
            return null;
        }

        double boundFt = ReAimCutBoundFt(TurnAboutFitOf(ctx), gearWidthFt, wheelbaseFt);
        Log.NavBendAtNodeAgainstThe(ctx.Aircraft.Callsign, bendDeg, bendNodeId, boundFt);
        if (boundFt <= 0.0)
        {
            Log.NavNoReAimGearReaches(ctx.Aircraft.Callsign);
            return null;
        }

        return boundFt;
    }

    /// <summary>
    /// How far (ft) the path of the main-gear midpoint on a re-aimed cut may stray from a centreline for a type with
    /// <paramref name="fit"/>, a main gear <paramref name="gearWidthFt"/> wide and <paramref name="wheelbaseFt"/> of
    /// wheelbase: its taxiway half-width less how far its gear reaches outside that path — half the main-gear width, or,
    /// when it is further, the nose gear's reach outside a turn of the type's radius R, √(R² + WB²) − R.
    /// </summary>
    public static double ReAimCutBoundFt(TurnAboutFitResult fit, double gearWidthFt, double wheelbaseFt)
    {
        double noseOutsideFt = Math.Sqrt((fit.RadiusFt * fit.RadiusFt) + (wheelbaseFt * wheelbaseFt)) - fit.RadiusFt;
        return fit.HalfWidthFt - Math.Max(gearWidthFt / 2.0, noseOutsideFt);
    }

    /// <summary>
    /// The main-gear width (ft) of <paramref name="aircraftType"/> from its FAA aircraft characteristics record, or null
    /// for a type with no record or a record without the figure: the pavement checks then fail closed.
    /// </summary>
    private static double? MainGearWidthFt(string aircraftType) => FaaAircraftDatabase.Get(aircraftType)?.MainGearWidthFt;

    /// <summary>
    /// The centrelines a re-aimed cut may stay near: <paramref name="edge"/>'s and those of route segments
    /// <paramref name="firstOutgoing"/> through <paramref name="lastOutgoing"/>. Null when one of those segments is a
    /// curve: a leg that bends is not checked, and the reversal is not re-aimed onto it.
    /// </summary>
    private static List<(LatLon A, LatLon B)>? PavedCentrelines(GroundEdge edge, TaxiRoute route, int firstOutgoing, int lastOutgoing)
    {
        List<(LatLon A, LatLon B)> centrelines = [(edge.Nodes[0].Position, edge.Nodes[1].Position)];
        for (int i = firstOutgoing; i <= lastOutgoing; i++)
        {
            TaxiRouteSegment outgoing = route.Segments[i];
            if (outgoing.Edge.Edge is not GroundEdge)
            {
                return null;
            }

            centrelines.Add((outgoing.Edge.FromNode.Position, outgoing.Edge.ToNode.Position));
        }

        return centrelines;
    }

    /// <summary>
    /// Whether every sample of <paramref name="arc"/> and of the straight from its exit to <paramref name="aimNode"/> lies
    /// within <paramref name="boundFt"/> of one of <paramref name="centrelines"/>. The samples are the aircraft's reference
    /// point, and the bound already takes off the further of the main gear's and the nose gear's reach outside that path
    /// (<see cref="ReAimCutBoundFt"/>).
    /// </summary>
    private static bool CutStaysOnPavement(PathPrimitiveSlowTurn arc, LatLon aimNode, List<(LatLon A, LatLon B)> centrelines, double boundFt) =>
        CutSamples(arc, aimNode).All(p => centrelines.Any(l => GeoMath.DistanceToSegmentFt(p, l.A, l.B) <= boundFt));

    /// <summary>
    /// Points every <see cref="CutSampleSpacingFt"/> along <paramref name="arc"/> and the straight from its exit to
    /// <paramref name="aimNode"/>.
    /// </summary>
    private static IEnumerable<LatLon> CutSamples(PathPrimitiveSlowTurn arc, LatLon aimNode)
    {
        foreach (LatLon onArc in ArcSamples(arc))
        {
            yield return onArc;
        }

        LatLon exit = PathPrimitiveBuilder.ExitPose(arc).Position;
        double straightFt = GeoMath.DistanceNm(exit, aimNode) * GeoMath.FeetPerNm;
        int straightSteps = Math.Max(1, (int)Math.Ceiling(straightFt / CutSampleSpacingFt));
        for (int i = 1; i <= straightSteps; i++)
        {
            double fraction = (double)i / straightSteps;
            yield return new LatLon(exit.Lat + ((aimNode.Lat - exit.Lat) * fraction), exit.Lon + ((aimNode.Lon - exit.Lon) * fraction));
        }
    }

    /// <summary>Points every <see cref="CutSampleSpacingFt"/> along <paramref name="arc"/>, both ends included.</summary>
    private static IEnumerable<LatLon> ArcSamples(PathPrimitiveSlowTurn arc)
    {
        var centre = new LatLon(arc.CenterLat, arc.CenterLon);
        double arcFt = arc.RadiusFt * arc.SweepDeg * Math.PI / 180.0;
        int arcSteps = Math.Max(1, (int)Math.Ceiling(arcFt / CutSampleSpacingFt));
        for (int i = 0; i <= arcSteps; i++)
        {
            double sweptDeg = arc.SweepDeg * i / arcSteps;
            double fromCentreDeg = arc.StartBearingFromCenterDeg + (arc.RightTurn ? sweptDeg : -sweptDeg);
            yield return GeoMath.ProjectPoint(centre, new TrueHeading(fromCentreDeg), arc.RadiusNm);
        }
    }

    /// <summary>
    /// The turn-about fit of the aircraft's type (<see cref="TurnAboutFit"/>): the radius its turn about is drawn on and the
    /// half-width its pavement checks use, the same geometry the taxi gate decided on.
    /// </summary>
    private static TurnAboutFitResult TurnAboutFitOf(PhaseContext ctx) =>
        TurnAboutFit.EvaluateAt(
            ctx.Aircraft.AircraftType,
            ctx.Category,
            ctx.GroundLayout,
            ctx.Aircraft.Position,
            ctx.Aircraft.Phases?.AssignedRunway?.Designator
        );

    /// <summary>
    /// The jog that centres a turn about on <paramref name="edge"/>'s centreline (<see cref="PathPrimitiveBuilder.TurnAboutJogDeg"/>),
    /// measured in the frame of the aircraft's forward direction along the edge, turned against the reversal's sense
    /// (<paramref name="rightTurn"/>) at the turn about's pivot speed, from <paramref name="pose"/>. Null when that pose
    /// already stands where the reversal alone is centred.
    /// </summary>
    private static PathPrimitiveSlowTurn? BuildTurnAboutJog(GroundEdge edge, PhaseContext ctx, TurnAboutPose pose, int toNodeId, bool rightTurn)
    {
        double radiusFt = TurnAboutFitOf(ctx).RadiusFt;
        double headingDeg = pose.HeadingDeg;
        double forwardDeg = ForwardBearingDeg(edge, headingDeg);
        double offsetRightFt =
            GeoMath.SignedCrossTrackDistanceNm(pose.Position, edge.Nodes[0].Position, new TrueHeading(forwardDeg)) * GeoMath.FeetPerNm;
        double headingOffDeg = GeoMath.SignedBearingDifference(forwardDeg, headingDeg);
        double jogDeg = PathPrimitiveBuilder.TurnAboutJogDeg(offsetRightFt, headingOffDeg, radiusFt, rightTurn);
        if (jogDeg < MinTurnAboutJogDeg)
        {
            return null;
        }

        return PathPrimitiveBuilder.SlowTurnDirected(
            fromLat: pose.Position.Lat,
            fromLon: pose.Position.Lon,
            fromHdgDeg: headingDeg,
            toHdgDeg: headingDeg + (rightTurn ? -jogDeg : jogDeg),
            radiusFt: radiusFt,
            maxSpeedKts: CategoryPerformance.TurnAboutSpeedKts(ctx.Category, radiusFt),
            toNodeId: toNodeId,
            rightTurn: !rightTurn
        );
    }

    /// <summary>
    /// The taxiway edge a reversal turns about on: the straight edge the aircraft stands inside
    /// (<see cref="AirportGroundLayout.FindOccupiedTaxiEdge"/>: within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>
    /// of its centreline, its foot strictly inside the edge) and more than <paramref name="radiusFt"/> from both its end
    /// nodes, when the route reverses back over that same edge — a free-space leg running to one of its end nodes, or the
    /// painted segment being the edge itself — and the edge is a turn-about taxiway (<see cref="IsTurnAboutTaxiway"/>).
    ///
    /// <para>
    /// Null otherwise, and the comfortable-radius aims run: a mid-route reversal at a junction (the aircraft arrives at the
    /// node, at a tangent point on the edge it is leaving, not inside the edge it reverses over, or inside that edge but
    /// within <paramref name="radiusFt"/> of one of its end nodes, where the turn about would not fit before the node) keeps
    /// rounding over the fillet at its corner speed, as do reversals on ramps, aprons, stand lead-ins and runways.
    /// </para>
    /// </summary>
    private GroundEdge? TurnAboutTaxiwayEdge(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, double radiusFt, LatLon position)
    {
        if (ReversalTaxiwayEdge(route, seg, ctx, position) is not { } edge)
        {
            return null;
        }

        bool clearOfEnds = edge.Nodes.All(n => (GeoMath.DistanceNm(position, n.Position) * GeoMath.FeetPerNm) > radiusFt);
        return clearOfEnds ? edge : null;
    }

    /// <summary>
    /// The turn-about taxiway edge (<see cref="IsTurnAboutTaxiway"/>) <paramref name="position"/> stands inside, whatever its distance
    /// from the ends, when the route reverses back over it: the painted segment is the edge itself, or a leg from a virtual node, the
    /// route's first or a turn-about point (<see cref="TaxiRoute.IsTurnAboutPoint"/>), runs to one of its end nodes. Null otherwise.
    /// </summary>
    private GroundEdge? ReversalTaxiwayEdge(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, LatLon position)
    {
        if ((ctx.GroundLayout is not { } layout) || (layout.FindOccupiedTaxiEdge(position) is not { } edge))
        {
            return null;
        }

        bool fromVirtual = _segmentFromIsVirtual || route.IsTurnAboutPoint(seg.FromNodeId);
        bool reversesOverIt = fromVirtual ? edge.Nodes.Any(n => n.Id == seg.ToNodeId) : ReferenceEquals(seg.Edge.Edge, edge);
        return (reversesOverIt && IsTurnAboutTaxiway(edge, layout)) ? edge : null;
    }

    /// <summary>
    /// Whether a turn about on <paramref name="edge"/> must stay inside its width: a named movement-area taxiway
    /// (<see cref="MovementAreaClassification.IsMovementArea"/>: not apron, not a ramp taxilane), no ramp connector or runway
    /// centreline, touching no parking or helipad node (no stand lead-in).
    /// </summary>
    public static bool IsTurnAboutTaxiway(GroundEdge edge, AirportGroundLayout layout) =>
        !edge.IsRamp
        && !edge.IsRunwayCenterline
        && (edge.TaxiwayName.Length > 0)
        && edge.Nodes.All(n => n.Type is not (GroundNodeType.Parking or GroundNodeType.Helipad))
        && MovementAreaClassification.For(layout).IsMovementArea(edge.TaxiwayName);

    /// <summary>
    /// The route node a free-space alignment arc aims at: walking forward from the to-node of segment
    /// <paramref name="fromSegmentIndex"/> (the current segment, or the leg out of a bend a turn about is re-aimed past), the
    /// first one at least <paramref name="minDistanceFt"/> — the turning circle's diameter — from the aircraft, with the
    /// index of the segment it ends.
    ///
    /// <para>
    /// A node inside the turning circle has no tangent at all (<see cref="PathPrimitiveBuilder.SlowTurnToPoint"/>
    /// returns null for it), and a node just outside one is reached by an arc longer than the leg that runs to
    /// it: the arc rolls out past the node and pure pursuit then re-acquires a line the aircraft has already
    /// left. Aiming at the first node the arc cannot overshoot covers both — the turn rolls out pointing down a
    /// leg the aircraft still has to drive. Null when the route has no such node, leaving the bearing aim.
    /// </para>
    ///
    /// <para>
    /// The walk stops at a BAR whatever the distance: the legs an aimed arc rolls out past are retired by
    /// <see cref="TryRetireLegsTheArcAimedPast"/>, which advances the route's own segment index without running
    /// <c>TaxiingPhase.ArriveAtNode</c> — the AT-ground / AT-taxiway triggers, hold-short insertion and the
    /// pre-cleared-crossing handoff all live there. A hold-short or a runway hold-short node inside the span
    /// would be driven past with none of that having fired, so the walk aims AT the bar instead of past it,
    /// where the arrival still happens normally.
    /// </para>
    /// </summary>
    private static (int SegmentIndex, double Lat, double Lon)? FindAimNode(
        TaxiRoute route,
        PhaseContext ctx,
        int fromSegmentIndex,
        LatLon from,
        double minDistanceFt
    )
    {
        for (int i = fromSegmentIndex; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            GroundNode to = segment.Edge.ToNode;
            double distFt = GeoMath.DistanceNm(from, to.Position) * GeoMath.FeetPerNm;
            if ((distFt >= minDistanceFt) || IsBarNode(route, ctx, segment.ToNodeId))
            {
                return (i, to.Position.Lat, to.Position.Lon);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="nodeId"/> is a bar an aimed alignment arc may never be solved past: a node the
    /// route carries a <see cref="HoldShortPoint"/> at (cleared or not — a cleared runway crossing still hands
    /// off to <c>CrossingRunwayPhase</c> on arrival), or a runway hold-short node of the layout, which is the
    /// boundary of a runway crossing whether or not the route annotated it.
    /// </summary>
    private static bool IsBarNode(TaxiRoute route, PhaseContext ctx, int nodeId) =>
        (route.HoldOfNode(nodeId) is not null) || IsRunwayHoldShortNode(ctx, nodeId);

    /// <summary>
    /// Whether <paramref name="nodeId"/> is a runway holding position of the layout (<see cref="GroundNodeType.RunwayHoldShort"/>).
    /// </summary>
    private static bool IsRunwayHoldShortNode(PhaseContext ctx, int nodeId) =>
        (ctx.GroundLayout is { } layout) && layout.Nodes.TryGetValue(nodeId, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort);

    /// <summary>
    /// The signed turn (deg, right positive) the route makes immediately after the aircraft has aligned with
    /// <paramref name="seg"/>'s first tangent: the segment's own sweep when it is a fillet arc, otherwise the
    /// bend from its arrival bearing onto the next segment's departure bearing. Zero at the end of the route,
    /// where nothing follows the entry to compound with it. Pure.
    /// </summary>
    private static double SignedTurnAfterEntry(TaxiRoute route, TaxiRouteSegment seg)
    {
        if (seg.Edge.Edge is GroundArc)
        {
            return GeoMath.SignedBearingDifference(seg.Edge.DepartureBearing, seg.Edge.ArrivalBearing);
        }

        int nextIndex = route.CurrentSegmentIndex + 1;
        return nextIndex < route.Segments.Count
            ? GeoMath.SignedBearingDifference(seg.Edge.ArrivalBearing, route.Segments[nextIndex].Edge.DepartureBearing)
            : 0.0;
    }

    /// <summary>
    /// Whether an entry turn of <paramref name="dthetaDeg"/> (signed, right positive) should be swept against
    /// its short way because the route's next turn (<paramref name="nextTurnDeg"/>, signed) runs the same way.
    ///
    /// <para>
    /// Three conditions. The entry must be a reversal (<see cref="ReversalEntryThresholdDeg"/>) — only then is
    /// the direction free to choose. The next turn must run the same sense, or there is nothing to compound
    /// with. And the two sweeps taken the short way — <c>|dtheta| + |next|</c> — must exceed what the other way
    /// round costs: turning against the short way sweeps <c>360 - |dtheta|</c> and then unwinds by the next
    /// turn, so the comparison rearranges to <c>2·|dtheta| + |next| &gt; 360</c>. UAL58 off SFO spot 9 scores
    /// 2·180 + 90 = 450 and flips; an ordinary 60° entry into a 90° corner scores 120 + 90 = 210 and does not.
    /// </para>
    /// </summary>
    private static bool ShouldReverseAgainstShortWay(double dthetaDeg, double nextTurnDeg) =>
        (Math.Abs(dthetaDeg) >= ReversalEntryThresholdDeg)
        && (nextTurnDeg != 0.0)
        && (Math.Sign(nextTurnDeg) == Math.Sign(dthetaDeg))
        && (((2.0 * Math.Abs(dthetaDeg)) + Math.Abs(nextTurnDeg)) > 360.0);

    /// <summary>
    /// Which way a reversal from <paramref name="pose"/> onto <paramref name="seg"/> turns, true for right: the way the
    /// anti-loop guard sweeps it (<see cref="ShouldReverseAgainstShortWay"/>) whenever that fires; else, for a reversal back
    /// over the ramp-lane edge it arrived on, toward the side with clearly more room (<see cref="RampLaneReversalTurnsRight"/>);
    /// else the short way.
    /// </summary>
    private static bool ReversalTurnsRight(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, double radiusFt)
    {
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        bool againstShortWay = ShouldReverseAgainstShortWay(dthetaDeg, SignedTurnAfterEntry(route, seg));
        bool? byRoom = againstShortWay ? null : RampLaneReversalTurnsRight(route, seg, ctx, pose, radiusFt);
        return byRoom ?? ((dthetaDeg > 0) != againstShortWay);
    }

    /// <summary>
    /// Which way a reversal back over the ramp-taxilane edge it arrived on (<see cref="RampLaneReversalEdge"/>) turns: toward
    /// the side with more room, the side whose point one turning radius (<paramref name="radiusFt"/>) out from
    /// <paramref name="pose"/> lies further from the nearest centreline of any other taxiway or taxilane
    /// (<see cref="RampLaneReposition.NearestOtherCentrelineFt"/>) — a turn about between two parallel ramp lanes swings away
    /// from the neighbouring lane, not into it (SFO T7A beyond spot 7A, with T7 to the east). Null — the short way
    /// decides — when the entry is not such a reversal, or the two sides' room differs by no more than the aircraft's
    /// half-span.
    /// </summary>
    /// <returns>True to turn right, false to turn left, or null.</returns>
    private static bool? RampLaneReversalTurnsRight(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx, TurnAboutPose pose, double radiusFt)
    {
        double dthetaDeg = GeoMath.SignedBearingDifference(pose.HeadingDeg, seg.Edge.DepartureBearing);
        if ((Math.Abs(dthetaDeg) < ReversalEntryThresholdDeg) || (RampLaneReversalEdge(route, seg, ctx) is not { } reversal))
        {
            return null;
        }

        AirportGroundLayout layout = reversal.Layout;
        double rightRoomFt = SideRoomFt(layout, pose.Position, pose.HeadingDeg + 90.0, radiusFt, seg.TaxiwayName);
        double leftRoomFt = SideRoomFt(layout, pose.Position, pose.HeadingDeg + 270.0, radiusFt, seg.TaxiwayName);
        double halfSpanFt = AircraftFootprint.ResolveWingspanFt(ctx.Aircraft.AircraftType) / 2.0;
        bool decides = Math.Abs(rightRoomFt - leftRoomFt) > halfSpanFt;
        bool right = rightRoomFt > leftRoomFt;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavReversalBackOverRampLane(
                ctx.Aircraft.Callsign,
                seg.TaxiwayName,
                rightRoomFt,
                leftRoomFt,
                radiusFt,
                decides ? $"turns {(right ? "right" : "left")}, the side with more room" : $"within the {halfSpanFt:F0} ft half-span: the short way"
            );
        }
        return decides ? right : null;
    }

    /// <summary>
    /// The ramp-taxilane edge a reversal at <paramref name="seg"/>'s start runs back over, and its layout: the route's
    /// previous segment arrived along that same straight edge (its ends swapped), and the edge is a ramp taxilane. Null for
    /// anything else — a corner onto a ramp lane from another edge, a route's first segment, an arc.
    /// </summary>
    private static (GroundEdge Edge, AirportGroundLayout Layout, TaxiRouteSegment Arrived)? RampLaneReversalEdge(
        TaxiRoute route,
        TaxiRouteSegment seg,
        PhaseContext ctx
    )
    {
        if ((route.CurrentSegmentIndex == 0) || (seg.Edge.Edge is not GroundEdge edge) || (ctx.GroundLayout is not { } layout))
        {
            return null;
        }

        TaxiRouteSegment arrived = route.Segments[route.CurrentSegmentIndex - 1];
        bool backOverIt = (arrived.FromNodeId == seg.ToNodeId) && (arrived.ToNodeId == seg.FromNodeId) && (arrived.Edge.Edge is GroundEdge);
        return (backOverIt && RampLaneReposition.IsRampTaxilane(layout, edge.TaxiwayName)) ? (edge, layout, arrived) : null;
    }

    /// <summary>
    /// Where a mid-route reversal back over a ramp-taxilane edge (<see cref="RampLaneReversalEdge"/>) turns about with the
    /// turn-about solver (<see cref="SolveTurnAboutAt"/>) rather than the comfortable-radius arc, and the brake leg that
    /// carries the aircraft there: the aircraft stands on that edge (within <see cref="AirportGroundLayout.OnTaxiEdgeMaxOffsetFt"/>
    /// of it), and the type's wingtip circle — its turn-about radius (<see cref="TurnAboutFitOf"/>) plus its half-span —
    /// centred on the reversal node clears the nearest centreline of any other taxiway or taxilane
    /// (<see cref="RampLaneReposition.NearestOtherCentrelineFt"/>). A ramp is apron, so the type's design-group half-width
    /// does not bound the turn; the room does. The turn about is solved at the reversal node, facing on along the edge it
    /// arrived on — where a spot line-up from past the spot measured the run back from — and the aircraft brakes
    /// along the edge to its pivot speed by that node first (<see cref="TryRampLaneBrakeLeg"/>). Null — today's arc — otherwise.
    /// </summary>
    private static (TurnAboutSite Site, TurnAboutBrakeLeg? Brake)? RampLaneTurnAboutSite(TaxiRoute route, TaxiRouteSegment seg, PhaseContext ctx)
    {
        if (RampLaneReversalEdge(route, seg, ctx) is not { } reversal)
        {
            return null;
        }

        (GroundEdge edge, AirportGroundLayout layout, TaxiRouteSegment arrived) = reversal;
        LatLon position = ctx.Aircraft.Position;
        GroundNode node = seg.Edge.FromNode;
        double reachFt = TurnAboutFitOf(ctx).RadiusFt + (AircraftFootprint.ResolveWingspanFt(ctx.Aircraft.AircraftType) / 2.0);
        double roomFt = RampLaneReposition.NearestOtherCentrelineFt(layout, node.Position, edge.TaxiwayName);
        bool onEdge =
            GeoMath.DistanceToSegmentFt(position, edge.Nodes[0].Position, edge.Nodes[1].Position) <= AirportGroundLayout.OnTaxiEdgeMaxOffsetFt;
        bool fits = onEdge && (roomFt >= reachFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.NavReversalAtRampLaneNode(
                ctx.Aircraft.Callsign,
                seg.FromNodeId,
                edge.TaxiwayName,
                roomFt,
                reachFt,
                GeoMath.DistanceNm(position, node.Position) * GeoMath.FeetPerNm,
                onEdge ? "on" : "off",
                fits ? "ramp-lane turn about at the node" : "comfortable-radius arc"
            );
        }
        if (!fits || !TryRampLaneBrakeLeg(ctx, node, arrived.Edge.ArrivalBearing, out TurnAboutBrakeLeg? brake))
        {
            return null;
        }

        var site = new TurnAboutSite
        {
            Edge = edge,
            ReturnNodeId = seg.ToNodeId,
            Pose = new TurnAboutPose(node.Position, arrived.Edge.ArrivalBearing),
            Pavement = null,
            MayReAim = false,
            Mirror = false,
        };
        return (site, brake);
    }

    /// <summary>
    /// The brake leg that carries an aircraft on along a ramp lane to the reversal node <paramref name="node"/> at its pivot
    /// speed (<see cref="PivotKts"/>), braking at the gentlest of <see cref="RollingTurnAboutBrakeRates"/> that reaches it by the
    /// node, as a rolling turn about at the node ahead does (<see cref="PlanTurnAboutAtNodeAhead"/>): a null leg when the
    /// aircraft is at the node (within <see cref="BrakeEndToleranceFt"/>, not past it) at its pivot speed. False, logged, when
    /// it has overrun the node, is at the node above its pivot speed, or no rate reaches the pivot speed by the node.
    /// </summary>
    internal static bool TryRampLaneBrakeLeg(PhaseContext ctx, GroundNode node, double forwardDeg, out TurnAboutBrakeLeg? leg)
    {
        leg = null;
        double toNodeFt = ToNodeAheadFt(ctx, node, forwardDeg);
        double pivotKts = PivotKts(ctx);
        if (toNodeFt <= BrakeEndToleranceFt)
        {
            if ((toNodeFt >= -BrakeEndToleranceFt) && IsAtPivotSpeed(ctx))
            {
                return true;
            }

            Log.NavFtFromRampLaneNode(ctx.Aircraft.Callsign, toNodeFt, node.Id, ctx.Aircraft.IndicatedAirspeed, pivotKts);
            return false;
        }

        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double[] byTheNode = [.. RollingTurnAboutBrakeRates(ctx.Category).Where(r => BrakeToPivotFt(speedKts, pivotKts, r) <= toNodeFt)];
        if (byTheNode.Length == 0)
        {
            Log.NavAtKtFtShortOf(ctx.Aircraft.Callsign, speedKts, toNodeFt, node.Id, pivotKts);
            return false;
        }

        leg = new TurnAboutBrakeLeg(node.Position, forwardDeg, pivotKts, byTheNode[0]);
        return true;
    }

    /// <summary>
    /// How far the point <paramref name="radiusFt"/> out from <paramref name="position"/> on <paramref name="sideDeg"/>
    /// lies from the nearest centreline other than <paramref name="lane"/>, feet.
    /// </summary>
    private static double SideRoomFt(AirportGroundLayout layout, LatLon position, double sideDeg, double radiusFt, string lane) =>
        RampLaneReposition.NearestOtherCentrelineFt(
            layout,
            GeoMath.ProjectPoint(position, new TrueHeading(sideDeg % 360.0), radiusFt / GeoMath.FeetPerNm),
            lane
        );
}

internal static partial class GroundNavigatorTurnAboutGeometryLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: stop at node {Node} on the offset line held {Offset:F1} ft inside the turn; re-laid the straight on "
            + "the centreline through it on {Bearing:F1}°"
    )]
    internal static partial void NavStopAtNodeOnThe(this ILogger logger, string callsign, int node, double offset, double bearing);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: stop at node {Node} on the offset line held {Offset:F1} ft inside the turn is not ahead on the "
            + "centreline {Bearing:F1}°; the offset is dropped and the straight left on its line"
    )]
    internal static partial void NavStopAtNodeOnThe2(this ILogger logger, string callsign, int node, double offset, double bearing);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: a taxi-rate stop {Overrun:F0} ft past node {Node} does not end on {Taxiway} edge {A}-{B} beyond it "
            + "({Length:F0} ft) or on the junction's pavement"
    )]
    internal static partial void NavATaxiRateStopFt(
        this ILogger logger,
        string callsign,
        double overrun,
        int node,
        string taxiway,
        int a,
        int b,
        double length
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about at a junction {Stays} within {Bound:F1} ft of its centrelines and corner fillets"
    )]
    internal static partial void NavTurnAboutAtAJunction(this ILogger logger, string callsign, string stays, double bound);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: no turn about on {Taxiway} at r={R:F0}ft (jog {Jog:F0}°): the reversal has no tangent to its aim node"
    )]
    internal static partial void NavNoTurnAboutOnAt(this ILogger logger, string callsign, string taxiway, double r, double jog);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about ends at the bar at node {Node}; it re-centres after its reversal to stop on the centreline"
    )]
    internal static partial void NavTurnAboutEndsAtThe(this ILogger logger, string callsign, int node);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: no FAA main-gear width for {Type}; the turn about re-centres after its reversal"
    )]
    internal static partial void NavNoFAAMainGearWidth(this ILogger logger, string callsign, string type);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: turn about ends {Offset:F0} ft inside the turn at node {Node}, {Straight:F0} ft short of it: "
            + "gear fits {GearFits}, short enough {Short} (hold up to {Max:F0} ft)"
    )]
    internal static partial void NavTurnAboutEndsFtInside(
        this ILogger logger,
        string callsign,
        double offset,
        int node,
        double straight,
        bool gearFits,
        bool @short,
        double max
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: bend at segment {Seg}'s node against the reversal; cut to segment {Aim}'s node {Fits} within {Bound:F1} ft"
    )]
    internal static partial void NavBendAtSegmentSNode(this ILogger logger, string callsign, int seg, int aim, string fits, double bound);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: no re-aim past node {Node}: the route ends there or holds short of it")]
    internal static partial void NavNoReAimPastNode(this ILogger logger, string callsign, int node);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: no re-aim: no FAA main-gear width for {Type}")]
    internal static partial void NavNoReAimNoFAA(this ILogger logger, string callsign, string type);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: no re-aim: no FAA wheelbase for {Type}")]
    internal static partial void NavNoReAimNoFAA2(this ILogger logger, string callsign, string type);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: bend {Bend:F0}° at node {Node} against the reversal; cut bound {Bound:F1} ft"
    )]
    internal static partial void NavBendAtNodeAgainstThe(this ILogger logger, string callsign, double bend, int node, double bound);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Nav] {Callsign}: no re-aim: gear reaches past the type's taxiway half-width")]
    internal static partial void NavNoReAimGearReaches(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign} reversal back over ramp lane {Lane}: {RightRoom:F0} ft to the nearest other centreline on the right, "
            + "{LeftRoom:F0} ft on the left, a {Radius:F0} ft turning radius out; {Verdict}"
    )]
    internal static partial void NavReversalBackOverRampLane(
        this ILogger logger,
        string callsign,
        string lane,
        double rightRoom,
        double leftRoom,
        double radius,
        string verdict
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign} reversal at ramp-lane node {Node} on {Lane}: {Room:F0} ft to the nearest other centreline, wingtip circle "
            + "{Reach:F1} ft, {ToNode:F0} ft from the node, {Where} the edge: {Verdict}"
    )]
    internal static partial void NavReversalAtRampLaneNode(
        this ILogger logger,
        string callsign,
        int node,
        string lane,
        double room,
        double reach,
        double toNode,
        string where,
        string verdict
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: {ToNode:F1} ft from ramp-lane node {Node} at {Speed:F1} kt, pivot {Pivot:F2} kt: "
            + "overrun or above pivot speed at the ramp-lane node: comfortable-radius arc"
    )]
    internal static partial void NavFtFromRampLaneNode(this ILogger logger, string callsign, double toNode, int node, double speed, double pivot);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Nav] {Callsign}: at {Speed:F1} kt, {ToNode:F0} ft short of ramp-lane node {Node}, no brake rate reaches {Pivot:F2} kt by it"
    )]
    internal static partial void NavAtKtFtShortOf(this ILogger logger, string callsign, double speed, double toNode, int node, double pivot);
}

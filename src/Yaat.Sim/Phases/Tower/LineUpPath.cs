using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Tower;

/// <summary>What a line-up is planned from. Two with the same values are planned the same.</summary>
/// <param name="Layout">The airport's ground layout.</param>
/// <param name="Position">Where the line-up starts.</param>
/// <param name="Heading">The aircraft's heading there.</param>
/// <param name="Runway">The runway end it lines up on.</param>
/// <param name="Category">The aircraft's category.</param>
/// <param name="AircraftType">The aircraft's type, for its turn radius off the taxiway graph.</param>
internal sealed record LineUpPathInputs(
    AirportGroundLayout Layout,
    LatLon Position,
    TrueHeading Heading,
    RunwayInfo Runway,
    AircraftCategory Category,
    string AircraftType
);

/// <summary>The way onto the centreline: exactly one of the two is set.</summary>
/// <param name="Graph">Along the taxiway and its fillet onto the runway.</param>
/// <param name="Synthetic">Off the graph; may be a <see cref="LineUpPathKind.Fault"/>, which is no way at all.</param>
internal readonly record struct LineUpPathChoice(LineUpArcFollowPlan? Graph, LineUpPathPlan? Synthetic);

/// <summary>
/// The way an aircraft takes from its bar onto the runway centreline, for <see cref="LineUpPhase"/>, which drives it, and for whoever must know it
/// before or while it is driven. A pure function of <see cref="LineUpPathInputs"/>.
/// </summary>
internal static class LineUpPath
{
    /// <summary>The longest step between two points of a curve, in feet.</summary>
    private const double CurveStepFt = 10;

    /// <summary>Two points nearer than this give no usable bearing, in feet.</summary>
    private const double NoStepFt = 1;

    /// <summary>The taxiway graph's route when one resolves, else the synthetic plan of <see cref="LineUpGeometry.Compute"/>.</summary>
    public static LineUpPathChoice Choose(LineUpPathInputs inputs)
    {
        LineUpArcFollowPlan? graph = LineUpGraphRoute.TryPlan(inputs.Layout, inputs.Position, inputs.Heading, inputs.Runway, inputs.Category);
        return graph is not null
            ? new LineUpPathChoice(graph, null)
            : new LineUpPathChoice(
                null,
                LineUpGeometry.Compute(inputs.Runway, inputs.Position, inputs.Heading, inputs.Category, inputs.AircraftType)
            );
    }

    /// <summary>
    /// The way of <see cref="Choose"/> as a chain of points, from where it is planned to the end of the rollout, curves at steps of at most
    /// <see cref="CurveStepFt"/>; empty when there is none.
    /// </summary>
    public static IReadOnlyList<LatLon> Points(LineUpPathInputs inputs)
    {
        LineUpPathChoice choice = Choose(inputs);
        var points = new List<LatLon> { inputs.Position };
        if (choice.Graph is { } graph)
        {
            graph.Route.Segments.ForEach(segment => AddEdge(points, segment.Edge));
            return points;
        }

        LineUpPathPlan plan = choice.Synthetic!;
        switch (plan.Kind)
        {
            case LineUpPathKind.Aligned:
                points.Add(new LatLon(plan.NoseOutToLat, plan.NoseOutToLon));
                if (plan.InitialArcState is { } arc)
                {
                    AddArc(points, arc);
                }

                break;
            case LineUpPathKind.Pivot:
                AddArc(points, LineUpArcPlayback.Of(plan.PivotTurn1!));
                points.Add(new LatLon(plan.PivotStraightToLat, plan.PivotStraightToLon));
                AddArc(points, LineUpArcPlayback.Of(plan.PivotTurn2!));
                break;
            default:
                return [];
        }

        points.Add(new LatLon(plan.RolloutToLat, plan.RolloutToLon));
        return points;
    }

    /// <summary>What is left of <paramref name="points"/> for an aircraft at <paramref name="position"/>, from there on.</summary>
    public static IReadOnlyList<LatLon> Remaining(IReadOnlyList<LatLon> points, LatLon position)
    {
        int next = 0;
        double nearestFt = double.MaxValue;
        for (int i = 1; i < points.Count; i++)
        {
            double offFt = GeoMath.DistanceToSegmentFt(position, points[i - 1], points[i]);
            if (offFt < nearestFt)
            {
                nearestFt = offFt;
                next = i;
            }
        }

        return points.Count == 0 ? points : [position, .. points.Skip(next)];
    }

    /// <summary>
    /// The places along the chain of <paramref name="points"/>, each with the heading driven there: both ends of every step, and between them at
    /// most <see cref="CurveStepFt"/> apart. A step under <see cref="NoStepFt"/> has no heading of its own and is left out.
    /// </summary>
    public static IEnumerable<(LatLon Position, double HeadingDeg)> Poses(IReadOnlyList<LatLon> points)
    {
        for (int i = 1; i < points.Count; i++)
        {
            double lengthNm = GeoMath.DistanceNm(points[i - 1], points[i]);
            if (lengthNm * GeoMath.FeetPerNm < NoStepFt)
            {
                continue;
            }

            var heading = new TrueHeading(GeoMath.BearingTo(points[i - 1], points[i]));
            int steps = (int)Math.Ceiling(lengthNm * GeoMath.FeetPerNm / CurveStepFt);
            for (int step = 0; step <= steps; step++)
            {
                yield return (GeoMath.ProjectPoint(points[i - 1], heading, lengthNm * step / steps), heading.Degrees);
            }
        }
    }

    /// <summary>Adds the edge as it is driven: a fillet along its curve, any other straight from node to node.</summary>
    private static void AddEdge(List<LatLon> points, DirectionalEdge edge)
    {
        if (edge.Edge is GroundArc arc)
        {
            CubicBezier curve = arc.ToBezier();
            bool forward = arc.Nodes[0].Id == edge.FromNodeId;
            int steps = StepsOf(curve);
            for (int i = 1; i < steps; i++)
            {
                double t = (double)i / steps;
                (double lat, double lon) = curve.Evaluate(forward ? t : 1 - t);
                points.Add(new LatLon(lat, lon));
            }
        }

        points.Add(edge.ToNode.Position);
    }

    /// <summary>
    /// Equal steps of the curve's parameter that are each at most <see cref="CurveStepFt"/>: over the whole parameter it moves at most 3 times its
    /// longest leg.
    /// </summary>
    private static int StepsOf(CubicBezier curve)
    {
        double longestLegNm = Math.Max(
            GeoMath.DistanceNm(curve.P0Lat, curve.P0Lon, curve.P1Lat, curve.P1Lon),
            Math.Max(
                GeoMath.DistanceNm(curve.P1Lat, curve.P1Lon, curve.P2Lat, curve.P2Lon),
                GeoMath.DistanceNm(curve.P2Lat, curve.P2Lon, curve.P3Lat, curve.P3Lon)
            )
        );
        return Math.Max(1, (int)Math.Ceiling(3 * longestLegNm * GeoMath.FeetPerNm / CurveStepFt));
    }

    private static void AddArc(List<LatLon> points, LineUpArcPlayback arc)
    {
        double stepDeg = CurveStepFt / arc.RadiusFt * (180.0 / Math.PI);
        while (!arc.IsComplete)
        {
            arc.Advance(stepDeg);
            (double lat, double lon) = arc.CurrentPosition();
            points.Add(new LatLon(lat, lon));
        }
    }
}

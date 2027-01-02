namespace Yaat.ControllerAi.Picture;

/// <summary>Geometry in a field's flat frame, by arithmetic and square roots alone, so that every machine gets the same numbers.</summary>
public static class FieldMath
{
    /// <summary>
    /// The distance from <paramref name="point"/> to the segment from <paramref name="start"/> to <paramref name="end"/>. A
    /// projection past an end gives the distance to that end itself, so two segments sharing an end tie exactly there.
    /// </summary>
    /// <param name="point">The point.</param>
    /// <param name="start">The segment's start.</param>
    /// <param name="end">The segment's end; equal to the start for a segment of no length.</param>
    /// <returns>Feet.</returns>
    public static double DistanceToSegmentFt(FieldPoint point, FieldPoint start, FieldPoint end)
    {
        double east = end.EastFt - start.EastFt;
        double north = end.NorthFt - start.NorthFt;
        double lengthSquared = (east * east) + (north * north);
        if (lengthSquared == 0)
        {
            return DistanceFt(point, start);
        }

        double along = (((point.EastFt - start.EastFt) * east) + ((point.NorthFt - start.NorthFt) * north)) / lengthSquared;
        if (along <= 0)
        {
            return DistanceFt(point, start);
        }

        return (along >= 1)
            ? DistanceFt(point, end)
            : DistanceFt(point, new FieldPoint(start.EastFt + (along * east), start.NorthFt + (along * north)));
    }

    /// <summary>What is left of a line from its point nearest <paramref name="point"/>: that point, then the line's points after it.</summary>
    /// <param name="point">The point.</param>
    /// <param name="line">The line's points, in order; at least two.</param>
    /// <returns>The rest of the line, at least two points.</returns>
    public static IReadOnlyList<FieldPoint> LineFrom(FieldPoint point, IReadOnlyList<FieldPoint> line)
    {
        int end = Enumerable.Range(1, line.Count - 1).MinBy(i => DistanceToSegmentFt(point, line[i - 1], line[i]));
        FieldPoint start = line[end - 1];
        double east = line[end].EastFt - start.EastFt;
        double north = line[end].NorthFt - start.NorthFt;
        double lengthSquared = (east * east) + (north * north);
        double dot = ((point.EastFt - start.EastFt) * east) + ((point.NorthFt - start.NorthFt) * north);
        double along = (lengthSquared == 0) ? 0 : Math.Clamp(dot / lengthSquared, 0, 1);
        return [new FieldPoint(start.EastFt + (along * east), start.NorthFt + (along * north)), .. line.Skip(end)];
    }

    /// <summary>The distance from <paramref name="point"/> to the nearest chord of <paramref name="line"/>.</summary>
    /// <param name="point">The point.</param>
    /// <param name="line">The line's points, in order; at least two.</param>
    /// <returns>Feet.</returns>
    /// <exception cref="ArgumentException">The line has fewer than two points.</exception>
    public static double DistanceToPolylineFt(FieldPoint point, IReadOnlyList<FieldPoint> line)
    {
        if (line.Count < 2)
        {
            throw new ArgumentException($"A line needs two points, not {line.Count}", nameof(line));
        }

        double best = DistanceToSegmentFt(point, line[0], line[1]);
        for (int i = 2; i < line.Count; i++)
        {
            best = Math.Min(best, DistanceToSegmentFt(point, line[i - 1], line[i]));
        }

        return best;
    }

    /// <summary>The leg whose <see cref="RouteLeg.Shape"/> passes nearest <paramref name="point"/>, the first of equal ones.</summary>
    /// <param name="point">The point.</param>
    /// <param name="legs">The legs, each with its shape; at least one.</param>
    /// <returns>The leg's index.</returns>
    /// <exception cref="ArgumentException">There is no leg, or a leg has no shape.</exception>
    public static int NearestLeg(FieldPoint point, IReadOnlyList<RouteLeg> legs)
    {
        if (legs.Count == 0)
        {
            throw new ArgumentException("A route with no legs has no nearest one", nameof(legs));
        }

        int nearest = 0;
        double best = DistanceToPolylineFt(point, legs[0].Shape);
        for (int i = 1; i < legs.Count; i++)
        {
            double distanceFt = DistanceToPolylineFt(point, legs[i].Shape);
            if (distanceFt < best)
            {
                nearest = i;
                best = distanceFt;
            }
        }

        return nearest;
    }

    /// <summary>The dot product of two directions: the cosine of the angle between them.</summary>
    /// <param name="first">One direction.</param>
    /// <param name="second">The other.</param>
    /// <returns>1 the same way, -1 opposite ways, 0 square to each other.</returns>
    public static double Dot(FieldDirection first, FieldDirection second) => (first.East * second.East) + (first.North * second.North);

    /// <summary>The straight distance between two points.</summary>
    /// <param name="first">One point.</param>
    /// <param name="second">The other.</param>
    /// <returns>Feet.</returns>
    public static double DistanceFt(FieldPoint first, FieldPoint second)
    {
        double east = second.EastFt - first.EastFt;
        double north = second.NorthFt - first.NorthFt;
        return Math.Sqrt((east * east) + (north * north));
    }
}

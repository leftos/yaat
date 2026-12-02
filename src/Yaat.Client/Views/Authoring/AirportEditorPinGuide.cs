using SkiaSharp;

namespace Yaat.Client.Views.Authoring;

/// <summary>
/// The Fillet mode's pin-range guide: the offsets that keep a dotted line one gap to a corner's side of an arm, following
/// the arm's path through each bend instead of crossing to the other side past a sharp one.
/// </summary>
internal static class AirportEditorPinGuide
{
    /// <summary>
    /// Each point of a path moved <paramref name="offset"/> to the guide's side of its own leg, with the unit normal at each
    /// end: an end point along its one leg's normal, an interior vertex along the miter between its two legs' normals, held
    /// to twice the offset.
    /// </summary>
    /// <param name="onPath">The path's points, in order.</param>
    /// <param name="side">A vector to the side the guide is drawn on, used where the path has no leg of any length.</param>
    /// <param name="handedness">Which of a leg's two normals is that side, 1 or -1: the corner's handedness.</param>
    /// <param name="offset">The gap from the path, pixels.</param>
    /// <returns>One point per input point, and the unit normal at the path's first and last leg.</returns>
    internal static (SKPoint[] Guide, SKPoint StartNormal, SKPoint EndNormal) Offset(
        IReadOnlyList<SKPoint> onPath,
        SKPoint side,
        int handedness,
        float offset
    )
    {
        ArgumentNullException.ThrowIfNull(onPath);
        SKPoint?[] normals = LegNormals(onPath, handedness);
        SKPoint fallback = Fallback(side);
        var guide = new SKPoint[onPath.Count];
        for (int i = 0; i < onPath.Count; i++)
        {
            SKPoint step = Step(normals, i, fallback, offset);
            guide[i] = new SKPoint(onPath[i].X + step.X, onPath[i].Y + step.Y);
        }

        return (guide, Nearest(normals, 0, 1) ?? fallback, Nearest(normals, normals.Length - 1, -1) ?? fallback);
    }

    // Per leg of the path, its unit normal on the guide's side: the corner's handedness turns the leg's left normal to it, so
    // a bend before the guide even starts never carries the offset across the path.
    private static SKPoint?[] LegNormals(IReadOnlyList<SKPoint> onPath, int handedness)
    {
        var normals = new SKPoint?[Math.Max(0, onPath.Count - 1)];
        for (int i = 0; i < normals.Length; i++)
        {
            if (Normal(onPath[i], onPath[i + 1]) is { } normal)
            {
                normals[i] = new SKPoint(normal.X * handedness, normal.Y * handedness);
            }
        }

        return normals;
    }

    // One path point's offset: along one leg's normal at an end, along the miter of the two legs' normals at a vertex.
    private static SKPoint Step(SKPoint?[] normals, int index, SKPoint fallback, float offset)
    {
        SKPoint? after = (index < normals.Length) ? Nearest(normals, index, 1) : null;
        SKPoint? before = (index > 0) ? Nearest(normals, index - 1, -1) : null;
        if ((before is { } prev) && (after is { } next))
        {
            return Miter(prev, next, offset);
        }

        return EndStep(before, after, fallback, offset);
    }

    private static SKPoint EndStep(SKPoint? before, SKPoint? after, SKPoint fallback, float offset) => Scale(before ?? after ?? fallback, offset);

    // The miter of two legs' normals: along their bisector, its length the gap over the cosine of half the turn, capped at
    // twice the gap.
    private static SKPoint Miter(SKPoint prev, SKPoint next, float offset)
    {
        SKPoint bisector = Unit(new SKPoint(prev.X + next.X, prev.Y + next.Y)) ?? prev;
        float cosHalf = (bisector.X * next.X) + (bisector.Y * next.Y);
        return Scale(bisector, (cosHalf > 0.5f) ? offset / cosHalf : 2f * offset);
    }

    // The nearest leg normal from an index onward in a direction, skipping every leg of no screen length.
    private static SKPoint? Nearest(SKPoint?[] normals, int from, int step)
    {
        for (int i = from; (i >= 0) && (i < normals.Length); i += step)
        {
            if (normals[i] is { } normal)
            {
                return normal;
            }
        }

        return null;
    }

    // A leg's unit left normal in screen pixels, or null for a leg of no length.
    private static SKPoint? Normal(SKPoint from, SKPoint to)
    {
        var leg = new SKPoint(to.X - from.X, to.Y - from.Y);
        float length = MathF.Sqrt((leg.X * leg.X) + (leg.Y * leg.Y));
        return (length > 0f) ? new SKPoint(-leg.Y / length, leg.X / length) : null;
    }

    // The normal where the path has no leg of any length: the side the guide is drawn on.
    private static SKPoint Fallback(SKPoint side) => Unit(side) ?? new SKPoint(1f, 0f);

    private static SKPoint? Unit(SKPoint v)
    {
        float length = MathF.Sqrt((v.X * v.X) + (v.Y * v.Y));
        return (length > 0f) ? new SKPoint(v.X / length, v.Y / length) : null;
    }

    private static SKPoint Scale(SKPoint v, float length) => new(v.X * length, v.Y * length);
}

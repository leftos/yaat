using Yaat.Sim.Simulation.Strips;

namespace Yaat.Client.Ink;

/// <summary>One raw pen sample in control pixels: where the pen was, and its pressure as the device reports it (0 to 1).</summary>
public readonly record struct StripInkSample(double X, double Y, double Pressure);

/// <summary>
/// The strip space a stroke's samples live in: the full strip's 540x66 space, or a half strip's own 270x66 space (the
/// vNAS format's half-strip overlay, which a right half shifts into the right column).
/// </summary>
public enum StripInkSpace
{
    /// <summary>A full strip, a blank strip or a separator: x spans 0 to 540 strip px.</summary>
    Full,

    /// <summary>A left-half strip: the control's left column is the whole half strip, x spans 0 to 270 strip px.</summary>
    HalfLeft,

    /// <summary>A right-half strip: the control's right column is the whole half strip, x spans 0 to 270 strip px.</summary>
    HalfRight,
}

/// <summary>
/// The vNAS ink palette the format's colour index picks from, in index order: black, red, green and blue. Each entry is
/// 0xAARRGGBB, so this file stays free of any UI framework, and the strip's ink layer turns one into a brush.
/// </summary>
public static class StripInkPalette
{
    /// <summary>The four palette colours, indexed by a stroke's colour index (0 to 3).</summary>
    public static IReadOnlyList<uint> Colours { get; } = [0xFF000000, 0xFFD90000, 0xFF008C00, 0xFF004DE6];
}

/// <summary>
/// Turns raw pen samples over a strip into the <see cref="StripInkStroke"/> the vNAS <c>Annotations</c> format stores
/// (docs/plans/pen-ink/vnas-annotations-format.md). Points map from the strip control's 535x74 space onto the format's
/// 540x66 strip space by ratio, so the stored bytes read the same in any vNAS-format reader; pressure maps linearly to a
/// 1 to 3 px width; and the stroke is simplified before encoding, in strip pixels, to at most
/// <see cref="StripInk.MaxPointsPerStroke"/> points. Pure C# — the renderer maps decoded points back with
/// <see cref="ToControl"/>.
/// </summary>
public static class StripInkStrokeBuilder
{
    /// <summary>The strip control's laid-out width, in control pixels.</summary>
    public const double ControlWidth = 535;

    /// <summary>The strip control's laid-out height, in control pixels.</summary>
    public const double ControlHeight = 74;

    /// <summary>The strip control's half width, in control pixels: the column a half strip's cream side either is or is not.</summary>
    public const double ControlHalfWidth = ControlWidth / 2;

    /// <summary>The width value a stroke starts at: each point's delta is added to it, and a width is base x value / 16.</summary>
    public const int BaseWidthValue = 16;

    private const double StripWidth = 540;
    private const double StripHeight = 66;
    private const double HalfStripWidth = StripWidth / 2;
    private const int GridUnitsPerPixel = 8;
    private const double SimplifyTolerance = 0.5;
    private const double MinWidth = 1;
    private const double MaxWidth = 3;
    private const byte ConstantBaseWidthTenths = 20;
    private const byte VaryingBaseWidthTenths = 30;

    /// <summary>
    /// The stroke <paramref name="samples"/> draw in <paramref name="colourIndex"/> (0 black, 1 red, 2 green, 3 blue).
    /// <paramref name="hasPressure"/> is false when the caller knows the pen reports none; samples whose pressures are
    /// all equal give a constant-width stroke either way. <paramref name="space"/> names the strip's space: a half strip
    /// stores into the format's own 270x66 half space, and a right half (whose cream side is the control's right column)
    /// first has the control half width taken off every x.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="samples"/> is empty, or <paramref name="colourIndex"/> is
    /// outside the palette.</exception>
    public static StripInkStroke Build(IReadOnlyList<StripInkSample> samples, int colourIndex, bool hasPressure, StripInkSpace space)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
        {
            throw new ArgumentException("A stroke needs at least one sample.", nameof(samples));
        }

        if ((colourIndex < 0) || (colourIndex >= StripInkCodec.PaletteSize))
        {
            throw new ArgumentException(
                $"Colour index {colourIndex} is outside the {StripInkCodec.PaletteSize}-colour palette.",
                nameof(colourIndex)
            );
        }

        double xOffset = (space == StripInkSpace.HalfRight) ? ControlHalfWidth : 0;
        MappedSample[] mapped =
        [
            .. samples.Select(s => new MappedSample(
                (((s.X - xOffset) * StripWidth) / ControlWidth),
                (s.Y * StripHeight) / ControlHeight,
                s.Pressure
            )),
        ];
        double maxX = (space == StripInkSpace.Full) ? StripWidth : HalfStripWidth;
        MappedSample[] kept = Simplify(mapped);
        StripInkPoint[] points = [.. kept.Select(sample => ToPoint(sample, maxX))];
        if ((!hasPressure) || AllPressuresEqual(samples))
        {
            return new StripInkStroke(colourIndex, ConstantBaseWidthTenths, false, points, []);
        }

        return new StripInkStroke(colourIndex, VaryingBaseWidthTenths, true, points, WidthDeltas(kept));
    }

    /// <summary>A stored point as the control-space point the strip draws it at: x = X/8 x 535/540, y = Y/8 x 74/66.</summary>
    public static (double X, double Y) ToControl(StripInkPoint point) =>
        ((point.X * ControlWidth) / (GridUnitsPerPixel * StripWidth), (point.Y * ControlHeight) / (GridUnitsPerPixel * StripHeight));

    /// <summary>A width in strip pixels as the same width in control pixels.</summary>
    public static double ToControlLength(double stripLength) => (stripLength * ControlWidth) / StripWidth;

    // Ramer-Douglas-Peucker in strip pixels, doubling the tolerance until the cap holds (two points always remain).
    private static MappedSample[] Simplify(MappedSample[] points)
    {
        double tolerance = SimplifyTolerance;
        while (true)
        {
            int[] kept = SimplifyIndices(points, tolerance);
            if (kept.Length <= StripInk.MaxPointsPerStroke)
            {
                return [.. kept.Select(i => points[i])];
            }

            tolerance *= 2;
        }
    }

    private static int[] SimplifyIndices(MappedSample[] points, double tolerance)
    {
        int count = points.Length;
        if (count <= 2)
        {
            return [.. Enumerable.Range(0, count)];
        }

        bool[] keep = new bool[count];
        keep[0] = true;
        keep[count - 1] = true;
        var ranges = new Stack<(int Start, int End)>();
        ranges.Push((0, count - 1));
        while (ranges.Count > 0)
        {
            (int start, int end) = ranges.Pop();
            int farthest = -1;
            double farthestDistance = tolerance;
            for (int i = start + 1; i < end; i++)
            {
                double distance = DistanceToSegment(points[i], points[start], points[end]);
                if (distance > farthestDistance)
                {
                    farthestDistance = distance;
                    farthest = i;
                }
            }

            if (farthest < 0)
            {
                continue;
            }

            keep[farthest] = true;
            ranges.Push((start, farthest));
            ranges.Push((farthest, end));
        }

        return [.. Enumerable.Range(0, count).Where(i => keep[i])];
    }

    private static double DistanceToSegment(MappedSample point, MappedSample start, MappedSample end)
    {
        double dx = end.X - start.X;
        double dy = end.Y - start.Y;
        double lengthSquared = (dx * dx) + (dy * dy);
        if (lengthSquared <= 0)
        {
            return Math.Sqrt(Square(point.X - start.X) + Square(point.Y - start.Y));
        }

        double along = Math.Clamp((((point.X - start.X) * dx) + ((point.Y - start.Y) * dy)) / lengthSquared, 0, 1);
        double nearestX = start.X + (along * dx);
        double nearestY = start.Y + (along * dy);
        return Math.Sqrt(Square(point.X - nearestX) + Square(point.Y - nearestY));
    }

    // Every point is clamped to the strip's space, so a pen that leaves the strip mid-stroke stores points along the
    // edge; the first point is then never negative, which the format requires because it writes it unsigned.
    private static StripInkPoint ToPoint(MappedSample sample, double maxX) =>
        new(RoundToGrid(Math.Clamp(sample.X, 0, maxX)), RoundToGrid(Math.Clamp(sample.Y, 0, StripHeight)));

    private static int RoundToGrid(double stripPixels) => (int)Math.Round(stripPixels * GridUnitsPerPixel, MidpointRounding.AwayFromZero);

    // One delta per kept point: delta[0] = value[0] - 16, delta[i] = value[i] - value[i - 1].
    private static int[] WidthDeltas(MappedSample[] points)
    {
        int[] deltas = new int[points.Length];
        int previous = BaseWidthValue;
        for (int i = 0; i < points.Length; i++)
        {
            int value = WidthValue(points[i].Pressure);
            deltas[i] = value - previous;
            previous = value;
        }

        return deltas;
    }

    // The pen's width runs 1 to 3 px with pressure; the format's value for a width w is round(16 x w / 3), so 3 px is
    // the base width (value 16) and a lighter point is a smaller value.
    private static int WidthValue(double pressure)
    {
        double width = MinWidth + ((MaxWidth - MinWidth) * Math.Clamp(pressure, 0, 1));
        return (int)Math.Round((BaseWidthValue * width) / MaxWidth, MidpointRounding.AwayFromZero);
    }

    private static bool AllPressuresEqual(IReadOnlyList<StripInkSample> samples)
    {
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i].Pressure != samples[0].Pressure)
            {
                return false;
            }
        }

        return true;
    }

    private static double Square(double value) => value * value;

    /// <summary>A sample in strip pixels, carrying its own pressure so a point kept by simplification keeps its width.</summary>
    private readonly record struct MappedSample(double X, double Y, double Pressure);
}

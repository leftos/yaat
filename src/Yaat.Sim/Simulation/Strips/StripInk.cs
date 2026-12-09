namespace Yaat.Sim.Simulation.Strips;

/// <summary>One point of a pen stroke, in 1/8 strip-pixel units: origin top-left of the 540x66 strip, y down.</summary>
public readonly record struct StripInkPoint(int X, int Y);

/// <summary>
/// One pen stroke as the vNAS <c>Annotations</c> format carries it (docs/plans/pen-ink/vnas-annotations-format.md):
/// a palette colour (0 black, 1 red, 2 green, 3 blue), a base width in tenths of a strip pixel, and the points. A
/// varying-width stroke has one width delta per point; a running value starts at 16 and each delta is added to it, the
/// point's width being base × value / 16. Data only: equality compares the point and delta lists element by element.
/// </summary>
public sealed record StripInkStroke(
    int ColourIndex,
    byte BaseWidthTenths,
    bool VaryingWidth,
    IReadOnlyList<StripInkPoint> Points,
    IReadOnlyList<int> WidthDeltas
)
{
    public IReadOnlyList<StripInkPoint> Points { get; } = [.. Points];
    public IReadOnlyList<int> WidthDeltas { get; } = [.. WidthDeltas];

    public bool Equals(StripInkStroke? other) =>
        (other is not null)
        && (ColourIndex == other.ColourIndex)
        && (BaseWidthTenths == other.BaseWidthTenths)
        && (VaryingWidth == other.VaryingWidth)
        && Points.SequenceEqual(other.Points)
        && WidthDeltas.SequenceEqual(other.WidthDeltas);

    public override int GetHashCode() => HashCode.Combine(ColourIndex, BaseWidthTenths, VaryingWidth, Points.Count, WidthDeltas.Count);
}

/// <summary>
/// The pen ink on one strip: its strokes in the order they were drawn. Immutable — an append builds a new value — so
/// a record can share it (a SCAN copy does) without a later stroke on one strip reaching the other. Equality compares
/// the strokes element by element. The vNAS <c>Annotations</c> bytes exist only at the edges, made and read by
/// <see cref="StripInkCodec"/>.
/// </summary>
public sealed record StripInk(IReadOnlyList<StripInkStroke> Strokes)
{
    /// <summary>The most strokes one strip holds; a stroke past it is refused.</summary>
    public const int MaxStrokes = 64;

    /// <summary>The most points one stroke holds; a longer stroke is refused.</summary>
    public const int MaxPointsPerStroke = 512;

    public IReadOnlyList<StripInkStroke> Strokes { get; } = [.. Strokes];

    /// <summary>This ink with <paramref name="stroke"/> drawn last.</summary>
    public StripInk Append(StripInkStroke stroke) => new([.. Strokes, stroke]);

    public bool Equals(StripInk? other) => (other is not null) && Strokes.SequenceEqual(other.Strokes);

    public override int GetHashCode() => Strokes.Count;
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Yaat.Client.Ink;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Client.Views.VStrips;

/// <summary>
/// Draws a strip's pen ink the vNAS way (docs/vnas-annotations-format.md): quadratic curves through
/// segment midpoints with round caps and joins, a varying-width stroke drawn segment by segment at its own point's
/// width, and a one-point stroke as a dot of its width. Points map from the format's 540x66 strip space back onto the
/// control's 535x74 space. Hidden from hit testing, so the strip's pointer gestures and typed cells still take the pen.
/// </summary>
public sealed class StripInkLayer : Control
{
    /// <summary>Defines the <see cref="Ink"/> property.</summary>
    public static readonly StyledProperty<StripInk?> InkProperty = AvaloniaProperty.Register<StripInkLayer, StripInk?>(nameof(Ink));

    /// <summary>Defines the <see cref="LiveStroke"/> property.</summary>
    public static readonly StyledProperty<StripInkStroke?> LiveStrokeProperty = AvaloniaProperty.Register<StripInkLayer, StripInkStroke?>(
        nameof(LiveStroke)
    );

    /// <summary>Defines the <see cref="HalfStripRight"/> property.</summary>
    public static readonly StyledProperty<bool> HalfStripRightProperty = AvaloniaProperty.Register<StripInkLayer, bool>(nameof(HalfStripRight));

    // The strokes sent and not yet echoed back in Ink, oldest first.
    private readonly List<StripInkStroke> _sentStrokes = [];

    static StripInkLayer()
    {
        AffectsRender<StripInkLayer>(InkProperty, LiveStrokeProperty, HalfStripRightProperty);
    }

    /// <summary>The strip's committed ink, drawn first.</summary>
    public StripInk? Ink
    {
        get => GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    /// <summary>The stroke being written, drawn on top of every other, or null between strokes.</summary>
    public StripInkStroke? LiveStroke
    {
        get => GetValue(LiveStrokeProperty);
        set => SetValue(LiveStrokeProperty, value);
    }

    /// <summary>The strokes sent and awaiting their echo, oldest first, drawn over <see cref="Ink"/> in that order.</summary>
    public IReadOnlyList<StripInkStroke> SentStrokes => _sentStrokes;

    /// <summary>Draws a sent stroke until <see cref="RemoveSentStroke"/> takes it away.</summary>
    public void AddSentStroke(StripInkStroke stroke)
    {
        _sentStrokes.Add(stroke);
        InvalidateVisual();
    }

    /// <summary>Stops drawing this sent stroke (its echo landed, or it was refused); other sent strokes stay.</summary>
    public void RemoveSentStroke(StripInkStroke stroke)
    {
        int index = _sentStrokes.FindIndex(s => ReferenceEquals(s, stroke));
        if (index >= 0)
        {
            _sentStrokes.RemoveAt(index);
            InvalidateVisual();
        }
    }

    /// <summary>
    /// True when the strip is a right-half strip: its cream side is the control's right column, so the ink, stored in the
    /// half strip's own 270x66 space, is drawn the control half width further right.
    /// </summary>
    public bool HalfStripRight
    {
        get => GetValue(HalfStripRightProperty);
        set => SetValue(HalfStripRightProperty, value);
    }

    /// <summary>
    /// The layer never takes pointer input: every press, move and release reaches the strip underneath, which owns the
    /// pen capture.
    /// </summary>
    public StripInkLayer()
    {
        IsHitTestVisible = false;
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Ink is { } ink)
        {
            foreach (StripInkStroke stroke in ink.Strokes)
            {
                DrawStroke(context, stroke);
            }
        }

        foreach (StripInkStroke sent in _sentStrokes)
        {
            DrawStroke(context, sent);
        }

        if (LiveStroke is { } live)
        {
            DrawStroke(context, live);
        }
    }

    private void DrawStroke(DrawingContext context, StripInkStroke stroke)
    {
        if (stroke.Points.Count == 0)
        {
            return;
        }

        double offset = HalfStripRight ? StripInkStrokeBuilder.ControlHalfWidth : 0;
        Point[] points = [.. stroke.Points.Select(point => ToPoint(point, offset))];
        double[] widths = Widths(stroke);
        SolidColorBrush brush = BrushOf(stroke);
        if (points.Length == 1)
        {
            double radius = widths[0] / 2;
            context.DrawEllipse(brush, null, points[0], radius, radius);
            return;
        }

        if (stroke.VaryingWidth)
        {
            DrawVaryingWidth(context, points, widths, brush);
        }
        else
        {
            DrawConstantWidth(context, points, widths[0], brush);
        }
    }

    private static void DrawConstantWidth(DrawingContext context, Point[] points, double width, SolidColorBrush brush)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(points[0], false);
            if (points.Length == 2)
            {
                path.LineTo(points[1]);
            }
            else
            {
                path.LineTo(Midpoint(points[0], points[1]));
                for (int i = 1; i < points.Length - 1; i++)
                {
                    path.QuadraticBezierTo(points[i], Midpoint(points[i], points[i + 1]));
                }

                path.LineTo(points[^1]);
            }

            path.EndFigure(false);
        }

        context.DrawGeometry(null, CreatePen(brush, width), geometry);
    }

    // Each segment carries its start point's width: the first from the first point to the first midpoint, each interior
    // from a midpoint through its point to the next midpoint, and the last from the last midpoint to the last point.
    private static void DrawVaryingWidth(DrawingContext context, Point[] points, double[] widths, SolidColorBrush brush)
    {
        DrawSegment(context, CreatePen(brush, widths[0]), points[0], null, Midpoint(points[0], points[1]));
        for (int i = 1; i < points.Length - 1; i++)
        {
            DrawSegment(context, CreatePen(brush, widths[i]), Midpoint(points[i - 1], points[i]), points[i], Midpoint(points[i], points[i + 1]));
        }

        DrawSegment(context, CreatePen(brush, widths[^1]), Midpoint(points[^2], points[^1]), null, points[^1]);
    }

    private static void DrawSegment(DrawingContext context, Pen pen, Point start, Point? control, Point end)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(start, false);
            if (control is { } controlPoint)
            {
                path.QuadraticBezierTo(controlPoint, end);
            }
            else
            {
                path.LineTo(end);
            }

            path.EndFigure(false);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    // Width of point i = base x value / 16, where the running value starts at 16 and each delta is added in turn; a
    // stroke with no delta per point (only a hand-built one can manage it) falls back to its base width throughout.
    private static double[] Widths(StripInkStroke stroke)
    {
        double[] widths = new double[stroke.Points.Count];
        double baseWidth = stroke.BaseWidthTenths / 10.0;
        if ((!stroke.VaryingWidth) || (stroke.WidthDeltas.Count != widths.Length))
        {
            Array.Fill(widths, StripInkStrokeBuilder.ToControlLength(baseWidth));
            return widths;
        }

        int value = StripInkStrokeBuilder.BaseWidthValue;
        for (int i = 0; i < widths.Length; i++)
        {
            value += stroke.WidthDeltas[i];
            widths[i] = Math.Max(0, StripInkStrokeBuilder.ToControlLength((baseWidth * value) / StripInkStrokeBuilder.BaseWidthValue));
        }

        return widths;
    }

    private static Point ToPoint(StripInkPoint point, double offset)
    {
        (double x, double y) = StripInkStrokeBuilder.ToControl(point);
        return new Point(x + offset, y);
    }

    private static Point Midpoint(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static Pen CreatePen(SolidColorBrush brush, double width) =>
        new(brush, Math.Max(0, width), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private static SolidColorBrush BrushOf(StripInkStroke stroke)
    {
        int index = ((stroke.ColourIndex >= 0) && (stroke.ColourIndex < StripInkPalette.Colours.Count)) ? stroke.ColourIndex : 0;
        return new SolidColorBrush(Color.FromUInt32(StripInkPalette.Colours[index]));
    }
}

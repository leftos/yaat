using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Yaat.Client.Theming;
using Yaat.Sim;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The small north-up drawing of a holding pattern (<see cref="HoldRacetrack"/>): the racetrack with an arrow on each leg, the fix
/// as a triangle with its name, the inbound course beside its leg and a north arrow, on the heading rose's face.
/// </summary>
public sealed class HoldSketch : Control
{
    /// <summary>The least width the drawing takes; a wider panel stretches it.</summary>
    public const double SketchWidth = 306;

    /// <summary>The drawing's height.</summary>
    public const double SketchHeight = 150;

    private const double TextSize = 12;
    private const double EdgeGap = 4;

    private string _name = "";
    private int _course;
    private double? _trueCourse;
    private HoldLeg _leg;
    private HoldTurns _turns;

    /// <summary>A drawing that redraws itself when the theme changes.</summary>
    public HoldSketch()
    {
        MinWidth = SketchWidth;
        Height = SketchHeight;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        AttachedToVisualTree += (_, _) => InvalidateVisual();
    }

    /// <summary>The pattern drawn now, in the control's own coordinates; null while none is drawn.</summary>
    public HoldRacetrack? Racetrack =>
        (_trueCourse is { } trueCourse)
            ? HoldRacetrack.Create(trueCourse, _leg, _turns, new Size(Math.Max(Bounds.Width, SketchWidth), SketchHeight))
            : null;

    /// <summary>
    /// Draws the hold at <paramref name="name"/> on the magnetic inbound <paramref name="course"/>, turned to true by the
    /// <paramref name="declination"/> the sim flies it by, so the drawing lies as the pattern will on a north-up map.
    /// </summary>
    public void Show(string name, int course, double declination, HoldLeg leg, HoldTurns turns)
    {
        _name = name;
        _course = course;
        _trueCourse = new MagneticHeading(course).ToTrue(declination).Degrees;
        _leg = leg;
        _turns = turns;
        AutomationProperties.SetName(this, $"Holding pattern {HoldFlyout.HoldingSide(course)} of {name}");
        InvalidateVisual();
    }

    /// <summary>Draws no pattern, for a hold whose true course is not known.</summary>
    public void Clear()
    {
        _trueCourse = null;
        AutomationProperties.SetName(this, "");
        InvalidateVisual();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        ImmutableSolidColorBrush text = RoseLook.Resolve(this, HeadingRose.CardinalKey, ThemeKeys.Text);
        ImmutableSolidColorBrush quiet = RoseLook.Resolve(this, HeadingRose.LabelKey, ThemeKeys.TextSubtle);
        var border = new ImmutablePen(RoseLook.Resolve(this, ThemeKeys.Border), 1);
        IBrush face = RoseLook.Resolve(this, HeadingRose.FaceKey, ThemeKeys.ChipFill);
        context.DrawRectangle(face, border, new RoundedRect(new Rect(Bounds.Size).Deflate(0.5), 4));

        DrawNorth(context, quiet);
        if (Racetrack is { } track)
        {
            DrawPattern(context, track, text, quiet);
        }
    }

    private void DrawPattern(DrawingContext context, HoldRacetrack track, IBrush text, IBrush quiet)
    {
        DrawTrack(context, track);
        DrawFix(context, track.Fix);

        // Both labels stand off the inbound leg, on the side away from the pattern, the fix's name also ahead of the fix.
        Vector away = -track.HoldingSide;
        Point beyondFix = track.Fix + (track.Inbound * 8) + (away * 11);
        DrawLabel(context, Label(_name, text), beyondFix, away.X + track.Inbound.X);
        Point besideLeg = track.Fix + ((track.InboundStart - track.Fix) / 2) + (away * 17);
        DrawLabel(context, Label($"{HoldFlyout.Three(_course)}°", quiet), besideLeg, away.X);
    }

    private void DrawTrack(DrawingContext context, HoldRacetrack track)
    {
        var pen = new ImmutablePen(RoseLook.Resolve(this, ThemeKeys.GlyphFlight), 2, null, PenLineCap.Round, PenLineJoin.Round);
        double radius = HoldRacetrack.TurnWidthNm * HoldRacetrack.PixelsPerNm / 2;
        SweepDirection sweep = (_turns == HoldTurns.Right) ? SweepDirection.Clockwise : SweepDirection.CounterClockwise;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(track.InboundStart, isFilled: false);
            path.LineTo(track.Fix);
            path.ArcTo(track.OutboundStart, new Size(radius, radius), 0, isLargeArc: false, sweep);
            path.LineTo(track.OutboundEnd);
            path.ArcTo(track.InboundStart, new Size(radius, radius), 0, isLargeArc: false, sweep);
            path.EndFigure(isClosed: true);
        }

        context.DrawGeometry(null, pen, geometry);
        DrawArrow(context, pen, track.InboundStart, track.Fix);
        DrawArrow(context, pen, track.OutboundStart, track.OutboundEnd);
    }

    /// <summary>An arrowhead just past the middle of the leg from <paramref name="from"/> to <paramref name="to"/>.</summary>
    private static void DrawArrow(DrawingContext context, IPen pen, Point from, Point to)
    {
        var along = Vector.Normalize(to - from);
        var across = new Vector(-along.Y, along.X);
        Point tip = from + ((to - from) / 2) + (along * 3);
        context.DrawLine(pen, tip - (along * 5) + (across * 4), tip);
        context.DrawLine(pen, tip - (along * 5) - (across * 4), tip);
    }

    private void DrawFix(DrawingContext context, Point fix)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(new Point(fix.X, fix.Y - 6), isFilled: true);
            path.LineTo(new Point(fix.X + 5.5, fix.Y + 3.5));
            path.LineTo(new Point(fix.X - 5.5, fix.Y + 3.5));
            path.EndFigure(isClosed: true);
        }

        context.DrawGeometry(RoseLook.Resolve(this, ThemeKeys.Warning), null, geometry);
    }

    private static void DrawNorth(DrawingContext context, ImmutableSolidColorBrush brush)
    {
        var pen = new ImmutablePen(brush, 1);
        FormattedText north = Label("N", brush);
        context.DrawText(north, new Point(13.5 - (north.Width / 2), 4));
        double top = 6 + north.Height;
        context.DrawLine(pen, new Point(13.5, top + 12), new Point(13.5, top));
        context.DrawLine(pen, new Point(10.5, top + 3.5), new Point(13.5, top));
        context.DrawLine(pen, new Point(16.5, top + 3.5), new Point(13.5, top));
    }

    /// <summary>
    /// Draws <paramref name="label"/> at <paramref name="at"/>, running right of it, left of it or centred by the sign of
    /// <paramref name="lean"/>, and always whole inside the drawing.
    /// </summary>
    private void DrawLabel(DrawingContext context, FormattedText label, Point at, double lean)
    {
        double x = (Math.Abs(lean) < 0.4) ? at.X - (label.Width / 2) : ((lean > 0) ? at.X : at.X - label.Width);
        double right = Math.Max(EdgeGap, Bounds.Width - label.Width - EdgeGap);
        double bottom = Math.Max(EdgeGap, Bounds.Height - label.Height - EdgeGap);
        context.DrawText(label, new Point(Math.Clamp(x, EdgeGap, right), Math.Clamp(at.Y - (label.Height / 2), EdgeGap, bottom)));
    }

    private static FormattedText Label(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, TextSize, brush);
}

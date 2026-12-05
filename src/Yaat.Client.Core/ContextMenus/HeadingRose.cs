using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Yaat.Client.Theming;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The heading flyout's north-up compass rose, <see cref="Size"/> px square: the rim of radius <see cref="RimRadius"/> with a
/// tick every 5° (longer every 10° and 30°), the 30° labels (N, E, S, W in bold), the needle at the present heading
/// (the present value's edge), and the pick (the heading under the pointer while pointing, else the one picked) in the flight family's
/// color with an inner arc drawing the turn the verb makes (unless <see cref="ShowTurnArc"/> is off), and
/// <see cref="CentreCaption"/> on a disc in the centre when set. Pointing previews; pressing picks, dragging moves the
/// pick and the release sends it (<see cref="Chosen"/>), unless it comes more than <see cref="ReleaseSlack"/> px outside the
/// rim. The panel's keys step the pick (<see cref="StepBy"/>).
/// </summary>
public sealed class HeadingRose : Control
{
    /// <summary>An optional host key for the face, over <see cref="ThemeKeys.ChipFill"/>.</summary>
    public const string FaceKey = RadarPalette.RoseFaceKey;

    /// <summary>An optional host key for the cardinal letters, over <see cref="ThemeKeys.Text"/>.</summary>
    public const string CardinalKey = RadarPalette.RoseCardinalKey;

    /// <summary>An optional host key for the degree labels, over <see cref="ThemeKeys.TextSubtle"/>.</summary>
    public const string LabelKey = RadarPalette.RoseLabelKey;

    /// <summary>An optional host key for the major ticks, over <see cref="ThemeKeys.TextSubtle"/>.</summary>
    public const string MajorTickKey = RadarPalette.RoseMajorTickKey;

    /// <summary>An optional host key for the minor ticks, over <see cref="ThemeKeys.Border"/>.</summary>
    public const string MinorTickKey = RadarPalette.RoseMinorTickKey;

    /// <summary>An optional host key for the knob's outline and the caption disc, over <see cref="ThemeKeys.WindowBackground"/>.</summary>
    public const string KnobKey = RadarPalette.RoseKnobKey;

    /// <summary>The rose's width and height.</summary>
    public const double Size = 256;

    /// <summary>The rose's centre, on both axes.</summary>
    public const double Centre = Size / 2;

    /// <summary>The rim's radius.</summary>
    public const double RimRadius = 116;

    /// <summary>How far outside the rim a drag's release still sends.</summary>
    public const double ReleaseSlack = 30;

    private const double ArcRadius = 46;
    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    private RoseLook? _look;

    private RoseLook Look => _look ??= new RoseLook(this);
    private IBrush FaceBrush => Look.Face;
    private IBrush NeedleBrush => Look.Needle;
    private IBrush PickBrush => Look.Pick;
    private IBrush CardinalBrush => Look.Cardinal;
    private IBrush LabelBrush => Look.Label;
    private IPen RimPen => Look.Rim;
    private IPen MajorTickPen => Look.MajorTick;
    private IPen MinorTickPen => Look.MinorTick;
    private IPen NeedlePen => Look.NeedlePen;
    private IPen ArcPen => Look.Arc;
    private IPen PickPen => Look.PickPen;
    private IPen PointingPen => Look.Pointing;
    private IPen KnobPen => Look.Knob;
    private IPen FocusPen => Look.Focus;
    private IPen CaptionPen => Look.Caption;
    private IBrush CaptionDiscBrush => Look.CaptionDisc;

    private double _present = 360;
    private int? _pick;
    private int? _pointing;
    private HeadingVerb _verb;
    private bool _dragging;
    private bool _showTurnArc = true;
    private string? _centreCaption;

    /// <summary>A rose, focusable, with nothing picked.</summary>
    public HeadingRose()
    {
        Width = Size;
        Height = Size;
        Focusable = true;
        Cursor = CrossCursor;
        AutomationProperties.SetName(this, "Heading rose");
        ActualThemeVariantChanged += (_, _) => Relook();
        AttachedToVisualTree += (_, _) => Relook();
    }

    /// <summary>Drops the brushes resolved for the last theme variant and redraws with the present one.</summary>
    private void Relook()
    {
        _look = null;
        InvalidateVisual();
    }

    /// <summary>The aircraft's magnetic heading, where the needle points.</summary>
    public double PresentHeading
    {
        get => _present;
        set
        {
            _present = value;
            InvalidateVisual();
        }
    }

    /// <summary>The heading picked (by a press, a drag or the keys), or null.</summary>
    public int? Pick
    {
        get => _pick;
        set
        {
            if (_pick == value)
            {
                return;
            }

            _pick = value;
            InvalidateVisual();
            ShownChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The heading the rose shows: the one under the pointer while pointing, else the pick.</summary>
    public int? Shown => _pointing ?? _pick;

    /// <summary>The verb whose turn the arc draws.</summary>
    public HeadingVerb Verb
    {
        get => _verb;
        set
        {
            _verb = value;
            InvalidateVisual();
        }
    }

    /// <summary>Whether the rose draws the inner arc of the verb's turn to the heading shown; the heading flyout's does, the radial's not.</summary>
    public bool ShowTurnArc
    {
        get => _showTurnArc;
        set
        {
            _showTurnArc = value;
            InvalidateVisual();
        }
    }

    /// <summary>What the rose writes on a disc in its centre (the radial flyout's navaid); null for nothing.</summary>
    public string? CentreCaption
    {
        get => _centreCaption;
        set
        {
            _centreCaption = value;
            InvalidateVisual();
        }
    }

    /// <summary>Raised when <see cref="Shown"/> may have changed.</summary>
    public event EventHandler? ShownChanged;

    /// <summary>Raised with the pick when a press or a drag is released on the rose.</summary>
    public event EventHandler<int>? Chosen;

    /// <summary>Moves the pick by <paramref name="degrees"/>, from the present heading rounded to 5 when nothing is picked.</summary>
    public void StepBy(int degrees)
    {
        SetPointing(null);
        Pick = HeadingFlyout.RoundedToFive((Pick ?? HeadingFlyout.RoundedToFive(_present)) + degrees);
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int? heading = HeadingUnder(e.GetPosition(this));
        if (!_dragging)
        {
            SetPointing(heading);
        }
        else if (heading is not null)
        {
            Pick = heading;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_dragging)
        {
            SetPointing(null);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || (HeadingUnder(e.GetPosition(this)) is not { } heading))
        {
            return;
        }

        e.Handled = true;
        e.Pointer.Capture(this);
        _dragging = true;
        SetPointing(null);
        Pick = heading;
        Focus(NavigationMethod.Pointer);
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging)
        {
            return;
        }

        e.Handled = true;
        _dragging = false;
        e.Pointer.Capture(null);
        Point at = e.GetPosition(this);
        double fromCentre = Math.Sqrt(Math.Pow(at.X - Centre, 2) + Math.Pow(at.Y - Centre, 2));
        if ((fromCentre <= RimRadius + ReleaseSlack) && (Pick is { } pick))
        {
            Chosen?.Invoke(this, pick);
        }
    }

    /// <inheritdoc />
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _dragging = false;
    }

    /// <inheritdoc />
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var centre = new Point(Centre, Centre);
        context.DrawEllipse(FaceBrush, RimPen, centre, RimRadius, RimRadius);
        if (IsFocused)
        {
            context.DrawEllipse(null, FocusPen, centre, RimRadius + 4, RimRadius + 4);
        }

        DrawTicks(context);
        DrawLabels(context);
        if (_showTurnArc && (Shown is { } shown))
        {
            DrawTurnArc(context, shown);
        }

        DrawNeedle(context, centre);
        if (Shown is { } pick)
        {
            Point knob = At(pick, RimRadius - 6);
            context.DrawLine((_pointing is null) ? PickPen : PointingPen, centre, knob);
            context.DrawEllipse(PickBrush, KnobPen, knob, 6.5, 6.5);
        }

        if (_centreCaption is { } caption)
        {
            DrawCentreCaption(context, centre, caption);
        }
    }

    /// <summary>The centre disc, edged in the needle's blue, with <paramref name="caption"/> on it in bold.</summary>
    private void DrawCentreCaption(DrawingContext context, Point centre, string caption)
    {
        context.DrawEllipse(CaptionDiscBrush, CaptionPen, centre, 17, 17);
        var text = new FormattedText(
            caption,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(MonoFamily(), FontStyle.Normal, FontWeight.Bold),
            10.5,
            CardinalBrush
        );
        context.DrawText(text, new Point(centre.X - (text.Width / 2), centre.Y - (text.Height / 2)));
    }

    private FontFamily MonoFamily() =>
        (this.TryFindResource(QuickCommandStrip.MonoFontKey, out object? font) && (font is FontFamily mono)) ? mono : FontFamily.Default;

    /// <summary>Forgets the heading under the pointer and any drag under way, as the flyout opens again.</summary>
    internal void ClearPointing()
    {
        _dragging = false;
        SetPointing(null);
    }

    private static int? HeadingUnder(Point point) => HeadingFlyout.HeadingAt(point.X - Centre, point.Y - Centre);

    private void SetPointing(int? heading)
    {
        if (_pointing == heading)
        {
            return;
        }

        _pointing = heading;
        InvalidateVisual();
        ShownChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The point <paramref name="radius"/> from the centre at <paramref name="degrees"/>, north up, clockwise.</summary>
    private static Point At(double degrees, double radius)
    {
        double radians = degrees * Math.PI / 180;
        return new Point(Centre + (radius * Math.Sin(radians)), Centre - (radius * Math.Cos(radians)));
    }

    private void DrawTicks(DrawingContext context)
    {
        for (int heading = HeadingFlyout.Step; heading <= 360; heading += HeadingFlyout.Step)
        {
            bool major = ((heading % 30) == 0);
            double length = major ? 14 : (((heading % 10) == 0) ? 9 : 5);
            context.DrawLine(major ? MajorTickPen : MinorTickPen, At(heading, RimRadius - 1), At(heading, RimRadius - length));
        }
    }

    private void DrawLabels(DrawingContext context)
    {
        FontFamily family = MonoFamily();
        for (int heading = 30; heading <= 360; heading += 30)
        {
            string? cardinal = heading switch
            {
                90 => "E",
                180 => "S",
                270 => "W",
                360 => "N",
                _ => null,
            };
            var text = new FormattedText(
                cardinal ?? heading.ToString("D3", CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface(family, FontStyle.Normal, (cardinal is null) ? FontWeight.Normal : FontWeight.Bold),
                (cardinal is null) ? 10.5 : 12,
                (cardinal is null) ? LabelBrush : CardinalBrush
            );
            Point at = At(heading, RimRadius - 26);
            context.DrawText(text, new Point(at.X - (text.Width / 2), at.Y - (text.Height / 2)));
        }
    }

    /// <summary>The inner arc from the needle round to <paramref name="heading"/> the way the verb turns, with an arrowhead.</summary>
    private void DrawTurnArc(DrawingContext context, int heading)
    {
        (int side, int degrees) = HeadingFlyout.Turn(HeadingFlyout.WholeHeading(_present), _verb, heading);
        if ((side == 0) || (degrees >= 360))
        {
            return;
        }

        var arc = new StreamGeometry();
        using (StreamGeometryContext path = arc.Open())
        {
            path.BeginFigure(At(_present, ArcRadius), false);
            path.ArcTo(
                At(heading, ArcRadius),
                new Avalonia.Size(ArcRadius, ArcRadius),
                0,
                degrees > 180,
                (side > 0) ? SweepDirection.Clockwise : SweepDirection.CounterClockwise
            );
            path.EndFigure(false);
        }

        using (context.PushOpacity(0.85))
        {
            context.DrawGeometry(null, ArcPen, arc);
            context.DrawGeometry(PickBrush, null, Arrowhead(heading, side));
        }
    }

    /// <summary>An arrowhead on the arc's end at <paramref name="degrees"/>, pointing along the turn's way round.</summary>
    private static StreamGeometry Arrowhead(double degrees, int side)
    {
        double radians = degrees * Math.PI / 180;
        var along = new Vector(side * Math.Cos(radians), side * Math.Sin(radians));
        var across = new Vector(-along.Y, along.X);
        Point tip = At(degrees, ArcRadius) + (along * 4);
        Point back = At(degrees, ArcRadius) - (along * 4);
        var head = new StreamGeometry();
        using StreamGeometryContext path = head.Open();
        path.BeginFigure(tip, true);
        path.LineTo(back + (across * 4));
        path.LineTo(back - (across * 4));
        path.EndFigure(true);
        return head;
    }

    private void DrawNeedle(DrawingContext context, Point centre)
    {
        context.DrawLine(NeedlePen, centre, At(_present, RimRadius - 52));
        var tip = new StreamGeometry();
        using (StreamGeometryContext path = tip.Open())
        {
            path.BeginFigure(At(_present, RimRadius - 45), true);
            path.LineTo(At(_present - 8, RimRadius - 60));
            path.LineTo(At(_present + 8, RimRadius - 60));
            path.EndFigure(true);
        }

        context.DrawGeometry(NeedleBrush, null, tip);
        context.DrawEllipse(NeedleBrush, null, centre, 5, 5);
    }
}

/// <summary>
/// The rose's brushes and pens, resolved from the palette (<see cref="ThemeKeys"/>) as <paramref name="rose"/> sees it now: the
/// face on the chip fill, the needle in the present value's edge, the pick in the flight family's color, the labels in the text
/// and the subtle text, the rim and minor ticks in the border. A host can override the face, the cardinals, the labels, the
/// ticks and the knob with the rose's own keys (<see cref="HeadingRose.FaceKey"/> and the rest), which the palette does not define; the
/// radar popups do, to keep their pre-theming rose.
/// </summary>
internal sealed class RoseLook
{
    public RoseLook(StyledElement rose)
    {
        ImmutableSolidColorBrush needle = Resolve(rose, FlyoutPanelParts.NowEdgeKey);
        ImmutableSolidColorBrush pick = Resolve(rose, ThemeKeys.GlyphFlight);
        ImmutableSolidColorBrush knob = Resolve(rose, HeadingRose.KnobKey, ThemeKeys.WindowBackground);
        Face = Resolve(rose, HeadingRose.FaceKey, ThemeKeys.ChipFill);
        Needle = needle;
        Pick = pick;
        Cardinal = Resolve(rose, HeadingRose.CardinalKey, ThemeKeys.Text);
        Label = Resolve(rose, HeadingRose.LabelKey, ThemeKeys.TextSubtle);
        CaptionDisc = knob;
        Rim = new ImmutablePen(Resolve(rose, ThemeKeys.Border), 1);
        MajorTick = new ImmutablePen(Resolve(rose, HeadingRose.MajorTickKey, ThemeKeys.TextSubtle), 1.6);
        MinorTick = new ImmutablePen(Resolve(rose, HeadingRose.MinorTickKey, ThemeKeys.Border), 1);
        Knob = new ImmutablePen(knob, 1.5);
        Focus = new ImmutablePen(Resolve(rose, ThemeKeys.Accent), 2);
        NeedlePen = new ImmutablePen(needle, 3, null, PenLineCap.Round);
        Arc = new ImmutablePen(pick, 2.5, null, PenLineCap.Round);
        PickPen = new ImmutablePen(pick, 2);
        Pointing = new ImmutablePen(pick, 2, new ImmutableDashStyle([2, 1.5], 0));
        Caption = new ImmutablePen(needle, 1.2);
    }

    public IBrush Face { get; }
    public IBrush Needle { get; }
    public IBrush Pick { get; }
    public IBrush Cardinal { get; }
    public IBrush Label { get; }
    public IBrush CaptionDisc { get; }
    public IPen Rim { get; }
    public IPen MajorTick { get; }
    public IPen MinorTick { get; }
    public IPen Knob { get; }
    public IPen Focus { get; }
    public IPen NeedlePen { get; }
    public IPen Arc { get; }
    public IPen PickPen { get; }
    public IPen Pointing { get; }
    public IPen Caption { get; }

    internal static ImmutableSolidColorBrush Resolve(StyledElement rose, string overrideKey, string paletteKey) =>
        (rose.TryFindResource(overrideKey, rose.ActualThemeVariant, out object? value) && (value is ISolidColorBrush brush))
            ? new ImmutableSolidColorBrush(brush.Color)
            : Resolve(rose, paletteKey);

    /// <summary>
    /// The palette brush <paramref name="key"/> as <paramref name="rose"/> resolves it, or as the application does before the
    /// rose is attached; throws when neither has it or what it has is not a solid colour brush.
    /// </summary>
    internal static ImmutableSolidColorBrush Resolve(StyledElement rose, string key)
    {
        object? value = rose.TryFindResource(key, rose.ActualThemeVariant, out object? found) ? found : ThemeResources.Find(key);
        return value switch
        {
            ISolidColorBrush brush => new ImmutableSolidColorBrush(brush.Color),
            null => throw ThemeResources.Missing(key),
            _ => throw ThemeResources.WrongType(key, "solid colour brush"),
        };
    }
}

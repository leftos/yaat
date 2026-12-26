using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Microsoft.Extensions.Logging;
using Yaat.Client.Ink;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Client.Views.VStrips;

/// <summary>
/// Pen ink in the vStrips view: the strip menu's colour row, which picks the colour every new stroke carries
/// (docs/plans/canvases/pen-ink-look, lane C), the notice callout above a strip that refused a stroke
/// (docs/plans/canvases/pen-ink-toast, lane C), and the pen capture that writes a stroke on a strip in the bays and
/// sends it. A pen writes and never drags a strip (a finger drags); it keeps its long-press menu, and Shift or Alt
/// keeps the pen's offset and delete shortcuts. A mouse never inks, and a pen's eraser end writes nothing.
/// </summary>
public partial class VStripsView
{
    /// <summary>
    /// The notice a strip at the stroke cap shows, in the app's own words; a server refusal is shown verbatim instead.
    /// </summary>
    internal static string InkFullNotice => $"Strip full: {StripInk.MaxStrokes} pen strokes is the limit";

    private const double InkSwatchSize = 22;
    private const double InkSwatchRing = 30;
    private const double InkNoticeGap = 8;
    private const double InkNoticeAnchorOffset = 40;
    private const double InkNoticeEdge = 4;
    private const double InkNoticeTailHalfWidth = 5;

    private static readonly TimeSpan InkNoticeHold = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan InkNoticeFade = TimeSpan.FromMilliseconds(150);

    // The pointer states whose themed highlight a plain menu section turns off.
    private static readonly string[] PlainSectionStates = [":pointerover", ":selected"];

    private IDisposable? _inkNoticeHide;
    private int _inkNoticeGeneration;

    // The strip menu the view last showed: a swatch click inside its header closes it through this.
    private MenuFlyout? _shownStripMenu;

    // The pressure Avalonia reports for a pointer that has none (PointerPointProperties.Pressure: "The default value
    // is 0.5").
    private const float NoPressure = 0.5f;

    // The stroke being written: the pen writing it, the strip it lands on, its space and colour, its raw samples, and
    // the last pen point in the strip's own coordinates (where a notice points). No pen between strokes.
    private readonly List<StripInkSample> _inkSamples = [];
    private IPointer? _inkPointer;
    private InkTarget? _inkTarget;
    private StripInkSpace _inkSpace;
    private int _inkColour;
    private Point _inkLastInStrip;

    // The strokes sent on each strip and not yet echoed back, and the send order across strips.
    private readonly Dictionary<StripItemViewModel, SentInkStrip> _sentInk = [];
    private int _sentInkSequence;

    // True once a move of the stroke being written has reported the held pen tip (the left-button flag); reset where a
    // stroke starts and ends. A stroke whose moves never report it keeps writing until the pen lifts.
    private bool _inkHeldFlagSeen;

    /// <summary>The strips with a sent stroke awaiting its echo: each one is watched for its ink changes.</summary>
    internal int PendingInkStripCountForTests => _sentInk.Count;

    // True while a pen stroke is being written: touches are ignored until it ends.
    private bool IsInking => _inkPointer is not null;

    /// <summary>
    /// A pen press on a strip in the bays: true when the pen takes it, so the press never becomes a strip drag. It
    /// arms the long-press, selects the strip and, for the pen tip over the strip's own (cream) area, starts a stroke;
    /// the press is then handled, so an annotation box under the pen does not focus. False for any other press (a
    /// finger, a mouse, Shift or Alt held, the printer queue, the Flight Strip Editor, empty rack space), which goes
    /// on as before. A pen landing while two fingers pan or pinch is taken and ignored.
    /// </summary>
    private bool TryBeginInk(PointerPressedEventArgs e, Visual hit, VStripsViewModel vm, PointerPointProperties props)
    {
        if (!IsPenInkPress(e, props) || !TryGetInkStrip(hit, out FlightStripControl? stripView, out StripItemViewModel? strip))
        {
            return false;
        }
        if (_twoFinger.IsEngaged)
        {
            return true;
        }

        CancelPendingPress();
        ArmLongPress(e, hit, stripView);
        vm.SelectedStrip = strip;
        StartInkStroke(e, strip, stripView, vm.InkColourIndex, props);
        return true;
    }

    /// <summary>
    /// Appends the pen's samples to the stroke it is writing and redraws it, or drops the stroke when the pen has lost
    /// contact without a release reaching the view (see <see cref="InkLiftedElsewhere"/>); false for any other pointer.
    /// </summary>
    private bool TryInkMove(PointerEventArgs e)
    {
        if ((_inkPointer?.Id != e.Pointer.Id) || (_inkTarget is not { } target))
        {
            return false;
        }
        if (InkLiftedElsewhere(e.GetCurrentPoint(this).Properties))
        {
            DropInkStroke();
            return true;
        }

        AppendInkSamples(e, target);
        return true;
    }

    /// <summary>
    /// True when the stroke's earlier moves reported the held pen tip and this one does not: the pen lifted where the
    /// view never saw it. A stroke whose moves never report it (a platform that sends pen moves without buttons) keeps
    /// writing. Latches <see cref="_inkHeldFlagSeen"/> at the first move that reports it.
    /// </summary>
    private bool InkLiftedElsewhere(PointerPointProperties props)
    {
        _inkHeldFlagSeen |= props.IsLeftButtonPressed;
        return (!props.IsLeftButtonPressed) && _inkHeldFlagSeen;
    }

    /// <summary>
    /// The writing pen lifted: the stroke stays drawn while it is sent (or refused with a notice), and the lift is
    /// handled so a box under the pen does not focus; false for any other pointer.
    /// </summary>
    private bool TryInkRelease(PointerReleasedEventArgs e)
    {
        if ((_inkPointer?.Id != e.Pointer.Id) || (_inkTarget is not { } target))
        {
            return false;
        }

        StripInkStroke stroke = BuildInkStroke();
        Point at = _inkLastInStrip;
        EndInkStroke();
        target.Layer.LiveStroke = null;

        // Handled as the press was: a touch-like pointer's lift would otherwise focus an annotation box under the pen.
        e.Handled = true;
        _ = SendInkStrokeAsync(target, stroke, at);
        return true;
    }

    /// <summary>Drops the stroke being written, if <paramref name="pointer"/> is writing it: nothing is sent.</summary>
    private void DropInkStrokeOf(IPointer pointer)
    {
        if (_inkPointer?.Id == pointer.Id)
        {
            DropInkStroke();
        }
    }

    /// <summary>
    /// Drops the stroke being written, if any: its live drawing goes and nothing is sent (capture lost, the view left
    /// the tree, or a long-press opened the menu).
    /// </summary>
    private void DropInkStroke()
    {
        if (_inkTarget is { } target)
        {
            target.Layer.LiveStroke = null;
        }

        EndInkStroke();
    }

    private static bool IsPenInkPress(PointerPressedEventArgs e, PointerPointProperties props) =>
        (e.Pointer.Type == PointerType.Pen)
        && props.IsLeftButtonPressed
        && ((e.KeyModifiers & (KeyModifiers.Shift | KeyModifiers.Alt)) == KeyModifiers.None);

    // The strip under the press, when it is a strip mounted in a bay's rack (not the printer queue or the editor).
    private static bool TryGetInkStrip(
        Visual hit,
        [NotNullWhen(true)] out FlightStripControl? stripView,
        [NotNullWhen(true)] out StripItemViewModel? strip
    )
    {
        stripView = hit.FindAncestorOfType<FlightStripControl>();
        strip = stripView?.Tag as StripItemViewModel;
        return (stripView is not null) && (strip is not null) && (FindRackBorder(stripView) is not null);
    }

    private static StripInkLayer? InkLayerOf(FlightStripControl stripView) => stripView.FindControl<StripInkLayer>("InkLayer");

    // Starts the stroke for the pen tip over the strip's own area; the eraser end, a strip with no ink layer and a half
    // strip's grey drop-zone half write nothing.
    private void StartInkStroke(
        PointerPressedEventArgs e,
        StripItemViewModel strip,
        FlightStripControl stripView,
        int colour,
        PointerPointProperties props
    )
    {
        if (props.IsEraser || (InkLayerOf(stripView) is not { } layer))
        {
            return;
        }

        StripInkSpace space = InkSpaceOf(strip);
        if (!IsOnStripArea(space, e.GetPosition(layer).X))
        {
            return;
        }

        var target = new InkTarget(strip, stripView, layer);

        _inkPointer = e.Pointer;
        HoldRestingTouch();
        _inkHeldFlagSeen = false;
        _inkTarget = target;
        _inkSpace = space;
        _inkColour = colour;
        _inkSamples.Clear();
        AppendInkSamples(e, target);
        e.Handled = true;
    }

    private static StripInkSpace InkSpaceOf(StripItemViewModel strip)
    {
        if (!strip.IsHalfStrip)
        {
            return StripInkSpace.Full;
        }

        return strip.IsHalfStripRight ? StripInkSpace.HalfRight : StripInkSpace.HalfLeft;
    }

    // A half strip's own area is its cream column: the left one for a left half, the right one for a right half.
    private static bool IsOnStripArea(StripInkSpace space, double x) =>
        space switch
        {
            StripInkSpace.HalfLeft => x < StripInkStrokeBuilder.ControlHalfWidth,
            StripInkSpace.HalfRight => x >= StripInkStrokeBuilder.ControlHalfWidth,
            _ => true,
        };

    // Every point the platform coalesced into this event, in the ink layer's coordinates, then the live redraw.
    private void AppendInkSamples(PointerEventArgs e, InkTarget target)
    {
        foreach (PointerPoint point in e.GetIntermediatePoints(target.Layer))
        {
            _inkSamples.Add(new StripInkSample(point.Position.X, point.Position.Y, point.Properties.Pressure));
        }

        _inkLastInStrip = e.GetPosition(target.View);
        target.Layer.LiveStroke = BuildInkStroke();
    }

    // A pen that reports no pressure gives every sample Avalonia's default, so the stroke is drawn at constant width.
    private StripInkStroke BuildInkStroke()
    {
        bool hasPressure = _inkSamples.Exists(s => s.Pressure != NoPressure);
        return StripInkStrokeBuilder.Build(_inkSamples, _inkColour, hasPressure, _inkSpace);
    }

    private void EndInkStroke()
    {
        _inkPointer = null;
        _inkHeldFlagSeen = false;
        _inkTarget = null;
        _inkSamples.Clear();
    }

    /// <summary>
    /// Sends the finished stroke, keeping it drawn until its own echo lands in the strip's ink. A strip already at the
    /// stroke cap sends nothing and shows the full notice; a refused send drops this stroke alone and shows the
    /// server's text verbatim.
    /// </summary>
    private async Task SendInkStrokeAsync(InkTarget target, StripInkStroke stroke, Point at)
    {
        if (DataContext is not VStripsViewModel vm)
        {
            return;
        }
        if (InkCountOf(target.Strip) >= StripInk.MaxStrokes)
        {
            ShowInkNotice(target.View, at, InkFullNotice);
            return;
        }

        // Tracked before the send: the server's echo of the new ink can land before the send's own answer.
        SentInk sent = TrackSentStroke(target, stroke);
        string? refusal = await vm.SendStripInkAsync(target.Strip, StripInkCodec.Encode(new StripInk([stroke])));
        if (refusal is null)
        {
            return;
        }

        DropSentStroke(sent);
        ShowInkNotice(target.View, at, refusal);
    }

    private static int InkCountOf(StripItemViewModel strip) => strip.Ink?.Strokes.Count ?? 0;

    // Draws the sent stroke and records the stroke count its echo brings: the strip's count now, plus one for each
    // stroke on the strip still awaiting its own echo (whose send order it keeps), plus this one. The strip is watched
    // while any stroke awaits.
    private SentInk TrackSentStroke(InkTarget target, StripInkStroke stroke)
    {
        if (!_sentInk.TryGetValue(target.Strip, out SentInkStrip? pending))
        {
            pending = new SentInkStrip(InkCountOf(target.Strip));
            _sentInk[target.Strip] = pending;
            target.Strip.PropertyChanged += OnSentInkStripChanged;
        }

        HashSet<int> ahead = [.. pending.Strokes.Select(s => s.Sequence)];
        var entry = new SentInk(target, stroke, ++_sentInkSequence, ahead) { EchoCount = InkCountOf(target.Strip) + ahead.Count + 1 };
        pending.Strokes.Add(entry);
        target.Layer.AddSentStroke(stroke);
        return entry;
    }

    // Only an update that brings a sent stroke's count is its echo; a field edit or an offset leaves the strokes.
    private void OnSentInkStripChanged(object? sender, PropertyChangedEventArgs args)
    {
        if ((args.PropertyName == nameof(StripItemViewModel.Ink)) && (sender is StripItemViewModel strip))
        {
            ClearEchoedStrokes(strip);
        }
    }

    // Clears each sent stroke whose echo has landed: the strip's ink holds at least the count it was sent against. A
    // count that went down (a snapshot restore or a session clear wiped the strip) brings no echo: every stroke still
    // awaiting one on the strip is dropped.
    private void ClearEchoedStrokes(StripItemViewModel strip)
    {
        if (!_sentInk.TryGetValue(strip, out SentInkStrip? pending))
        {
            return;
        }

        int count = InkCountOf(strip);
        bool wiped = count < pending.Count;
        pending.Count = count;
        foreach (SentInk echoed in pending.Strokes.FindAll(s => wiped || (count >= s.EchoCount)))
        {
            UntrackSentStroke(strip, pending, echoed);
        }
    }

    // A refused stroke never lands: it stops being drawn, and each stroke sent while it awaited its echo on the strip
    // expects one stroke fewer, which an echo already in may meet. A stroke sent after it had cleared never counted it.
    private void DropSentStroke(SentInk refused)
    {
        StripItemViewModel strip = refused.Target.Strip;
        if (!_sentInk.TryGetValue(strip, out SentInkStrip? pending))
        {
            return;
        }

        foreach (SentInk later in pending.Strokes.Where(s => s.Ahead.Contains(refused.Sequence)))
        {
            later.EchoCount--;
        }
        if (pending.Strokes.Contains(refused))
        {
            UntrackSentStroke(strip, pending, refused);
        }

        ClearEchoedStrokes(strip);
    }

    private void UntrackSentStroke(StripItemViewModel strip, SentInkStrip pending, SentInk entry)
    {
        pending.Strokes.Remove(entry);
        entry.Target.Layer.RemoveSentStroke(entry.Stroke);
        if (pending.Strokes.Count == 0)
        {
            _sentInk.Remove(strip);
            strip.PropertyChanged -= OnSentInkStripChanged;
        }
    }

    /// <summary>The view left the tree: every stroke awaiting its echo stops being drawn and no strip is watched.</summary>
    private void DropAllSentInk()
    {
        foreach ((StripItemViewModel strip, SentInkStrip pending) in _sentInk)
        {
            strip.PropertyChanged -= OnSentInkStripChanged;
            foreach (SentInk entry in pending.Strokes)
            {
                entry.Target.Layer.RemoveSentStroke(entry.Stroke);
            }
        }

        _sentInk.Clear();
    }

    /// <summary>A strip's strokes sent and awaiting their echo, oldest first, and the strip's stroke count when last seen.</summary>
    private sealed class SentInkStrip(int count)
    {
        public List<SentInk> Strokes { get; } = [];

        public int Count { get; set; } = count;
    }

    /// <summary>
    /// A stroke sent and awaiting its echo: where it is drawn, the stroke, its send order, the send order of each stroke
    /// on the same strip still awaiting its echo when it was sent, and the strip's stroke count once its echo lands.
    /// </summary>
    private sealed class SentInk(InkTarget target, StripInkStroke stroke, int sequence, IReadOnlySet<int> ahead)
    {
        public InkTarget Target { get; } = target;

        public StripInkStroke Stroke { get; } = stroke;

        public int Sequence { get; } = sequence;

        public IReadOnlySet<int> Ahead { get; } = ahead;

        public int EchoCount { get; set; }
    }

    /// <summary>The strip a stroke is written on: its view model, its control and the control's ink layer.</summary>
    private sealed record InkTarget(StripItemViewModel Strip, FlightStripControl View, StripInkLayer Layer);

    /// <summary>
    /// Builds the strip menu's ink row: a "PEN INK" label over the four vNAS palette colours as round swatches, the
    /// selected one ringed, as the look mock draws it. The row acts as a plain section rather than a menu item (a flyout
    /// wraps any other control in a menu item, so it stays one): the pointer over it highlights nothing, and a click on
    /// the label or between the swatches, or Enter on it, leaves the menu open. Picking a swatch sets
    /// <see cref="VStripsViewModel.InkColourIndex"/> — the colour the next strokes are drawn in — and closes the menu;
    /// the strokes already drawn keep their own colour. The empty-rack menu has no such row.
    /// </summary>
    internal MenuItem BuildInkColourItem(VStripsViewModel vm)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(12, 2, 12, 6),
        };
        var swatches = new List<Button>();
        var rings = new List<Border>();
        var ring = (IBrush)ThemeResources.Require("YaatTextBrush");
        var edge = (IBrush)ThemeResources.Require("YaatBorderBrush");
        for (int i = 0; i < StripInkPalette.Colours.Count; i++)
        {
            int index = i;
            // The selection ring lives on a Border wrapping the swatch, never on the button itself, so a
            // hover state cannot paint over it; the faint edge keeps the black swatch visible on the dark menu.
            var ringBorder = new Border
            {
                Width = InkSwatchRing,
                Height = InkSwatchRing,
                CornerRadius = new CornerRadius(InkSwatchRing / 2),
                BorderThickness = new Thickness(2),
                BorderBrush = (i == vm.InkColourIndex) ? ring : Brushes.Transparent,
                Child = new Border
                {
                    Width = InkSwatchSize,
                    Height = InkSwatchSize,
                    CornerRadius = new CornerRadius(InkSwatchSize / 2),
                    BorderBrush = edge,
                    BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromUInt32(StripInkPalette.Colours[i])),
                },
            };
            var swatch = new Button
            {
                Name = $"InkSwatch{i}",
                Width = InkSwatchRing,
                Height = InkSwatchRing,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(InkSwatchRing / 2),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = ringBorder,
            };
            swatch.Classes.Add("inkSwatch");
            swatch.Click += (_, _) => PickInkColour(vm, rings, index, ring);
            swatches.Add(swatch);
            rings.Add(ringBorder);
            row.Children.Add(swatch);
        }

        var label = new TextBlock
        {
            Text = "PEN INK",
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(12, 2, 12, 0),
        };
        ThemeBind.Bind(label, TextBlock.ForegroundProperty, "YaatAccentBrush");
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(label);
        header.Children.Add(row);
        return PlainMenuSection("InkColourItem", header);
    }

    // A menu item that acts as a plain section: a click or Enter on it leaves the menu open, and its own style keeps the
    // hover and selection highlight of the themed menus (Menus.axaml) off its row.
    private static MenuItem PlainMenuSection(string name, Control content)
    {
        var item = new MenuItem
        {
            Name = name,
            Header = content,
            StaysOpenOnClick = true,
        };
        // Pseudo-class styles, as the themed ones are: an unconditional style ranks below a triggered one.
        foreach (string state in PlainSectionStates)
        {
            item.Styles.Add(
                new Style(x => x.OfType<MenuItem>().Class(state).Template().OfType<Border>().Name("PART_LayoutRoot"))
                {
                    Setters = { new Setter(Border.BackgroundProperty, Brushes.Transparent) },
                }
            );
        }
        return item;
    }

    /// <summary>
    /// Shows the ink notice as a callout just above <paramref name="strip"/>, its tail's tip on
    /// <paramref name="atInStrip"/> (the strip's own coordinates, where the pen touched), for three seconds. A second
    /// notice replaces this one and restarts the hold; the body shifts to stay inside the view, the tail keeps the
    /// point.
    /// </summary>
    internal void ShowInkNotice(Control strip, Point atInStrip, string text)
    {
        string? stripId = (strip.DataContext as StripItemViewModel)?.Id;
        if (this.FindControl<Canvas>("InkNoticeLayer") is not { } layer)
        {
            LogInkNoticeMissed(stripId, "the notice layer is missing");
            return;
        }
        if (this.FindControl<Canvas>("InkNoticeCallout") is not { } callout)
        {
            LogInkNoticeMissed(stripId, "the callout is missing");
            return;
        }
        if (this.FindControl<TextBlock>("InkNoticeText") is not { } label)
        {
            LogInkNoticeMissed(stripId, "the callout text is missing");
            return;
        }
        if ((this.FindControl<Border>("InkNotice") is not { } notice) || (this.FindControl<Polygon>("InkNoticeTail") is not { } tail))
        {
            LogInkNoticeMissed(stripId, "the callout body or tail is missing");
            return;
        }
        if (!TryMapNoticePoint(strip, atInStrip, layer, out Point at, out double stripTop))
        {
            LogInkNoticeMissed(stripId, "the strip has left the visual tree");
            return;
        }

        _inkNoticeHide?.Dispose();
        int generation = ++_inkNoticeGeneration;
        label.Text = text;
        callout.IsVisible = true;
        callout.Opacity = 1;
        notice.Measure(Size.Infinity);
        Size size = notice.DesiredSize;
        double rightmost = Math.Max(InkNoticeEdge, layer.Bounds.Width - size.Width - InkNoticeEdge);
        double left = Math.Clamp(at.X - InkNoticeAnchorOffset, InkNoticeEdge, rightmost);
        double top = stripTop - size.Height - InkNoticeGap;
        Canvas.SetLeft(notice, left);
        Canvas.SetTop(notice, top);
        Canvas.SetLeft(tail, at.X - InkNoticeTailHalfWidth);
        Canvas.SetTop(tail, top + size.Height - 1);
        _inkNoticeHide = _scheduler.Schedule(InkNoticeHold, () => BeginHideInkNotice(generation));
    }

    // The hold ended: fade the callout out, then take it out of the tree once the transition has run. A notice shown
    // in the meantime has a newer generation, so this one's callbacks do nothing.
    private void BeginHideInkNotice(int generation)
    {
        if (generation != _inkNoticeGeneration)
        {
            return;
        }

        if (this.FindControl<Canvas>("InkNoticeCallout") is { } callout)
        {
            callout.Opacity = 0;
        }

        _inkNoticeHide = _scheduler.Schedule(InkNoticeFade, () => FinishHideInkNotice(generation));
    }

    private void FinishHideInkNotice(int generation)
    {
        if (generation != _inkNoticeGeneration)
        {
            return;
        }

        if (this.FindControl<Canvas>("InkNoticeCallout") is { } callout)
        {
            callout.IsVisible = false;
        }
    }

    // The view left the tree: drop the pending hide and take the callout away for good, since the same view can be
    // re-attached with its notice still up. The bumped generation makes any surviving callback a no-op.
    private void CancelInkNotice()
    {
        _inkNoticeHide?.Dispose();
        _inkNoticeGeneration++;
        if (this.FindControl<Canvas>("InkNoticeCallout") is { } callout)
        {
            callout.IsVisible = false;
            callout.Opacity = 0;
        }
    }

    private void PickInkColour(VStripsViewModel vm, List<Border> rings, int index, IBrush ring)
    {
        vm.InkColourIndex = index;
        for (int i = 0; i < rings.Count; i++)
        {
            rings[i].BorderBrush = (i == index) ? ring : Brushes.Transparent;
        }

        // A menu item closes its flyout itself; the ink row is a plain section, so its swatch closes it.
        CloseInkMenu();
    }

    private void CloseInkMenu() => _shownStripMenu?.Hide();

    // An early return from ShowInkNotice leaves a trace naming the strip, so a notice that never shows is diagnosable.
    private static void LogInkNoticeMissed(string? stripId, string reason) => Log.InkNoticeForStripNotShown(stripId, reason);

    // The pen point and the strip's top edge in the notice layer's coordinates; false when the strip has left the tree.
    private static bool TryMapNoticePoint(Control strip, Point atInStrip, Visual layer, out Point at, out double stripTop)
    {
        at = default;
        stripTop = 0;
        if ((strip.TranslatePoint(atInStrip, layer) is not { } point) || (strip.TranslatePoint(new Point(0, 0), layer) is not { } origin))
        {
            return false;
        }

        at = point;
        stripTop = origin.Y;
        return true;
    }
}

internal static partial class VStripsViewInkLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Ink notice for strip {StripId} not shown: {Reason}")]
    internal static partial void InkNoticeForStripNotShown(this ILogger logger, string? stripId, string reason);
}

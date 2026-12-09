using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.Logging;
using Yaat.Client.Ink;
using Yaat.Client.Theming;
using Yaat.Client.ViewModels;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Client.Views.VStrips;

/// <summary>
/// Pen ink in the vStrips view: the strip menu's colour row, which picks the colour every new stroke carries
/// (docs/plans/canvases/pen-ink-look, lane C), and the notice callout above a strip that refused a stroke
/// (docs/plans/canvases/pen-ink-toast, lane C).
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

    private IDisposable? _inkNoticeHide;
    private int _inkNoticeGeneration;

    // The strip menu the view last showed: a swatch click inside its header closes it through this.
    private MenuFlyout? _shownStripMenu;

    /// <summary>
    /// Builds the strip menu's ink row: a "PEN INK" label over the four vNAS palette colours as round swatches, the
    /// selected one ringed, as the look mock draws it. Picking a swatch sets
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
        return new MenuItem { Name = "InkColourItem", Header = header };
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

        // A plain menu item closes its flyout itself; a control inside an item's header does not.
        CloseInkMenu();
    }

    private void CloseInkMenu() => _shownStripMenu?.Hide();

    // An early return from ShowInkNotice leaves a trace naming the strip, so a notice that never shows is diagnosable.
    private static void LogInkNoticeMissed(string? stripId, string reason)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Ink notice for strip {StripId} not shown: {Reason}", stripId, reason);
        }
    }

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

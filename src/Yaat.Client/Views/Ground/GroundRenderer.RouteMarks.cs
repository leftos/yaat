using SkiaSharp;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Views.Ground;

// The marks along a shown taxi route: where it stops, which crossings are approved, the departure clearance at its end.
// Every size is in screen pixels, whatever the zoom.
public sealed partial class GroundRenderer
{
    internal static readonly SKColor RouteStopColor = new(0xFF, 0x8C, 0x1A);
    internal static readonly SKColor RouteApprovedColor = new(0x35, 0xE0, 0x6F);

    private const float RouteBarHalfLengthPx = 13f;
    private const float RouteBarWidthPx = 5f;
    private const float RouteMarkEdgePx = 1.5f;
    private const float RouteTickPx = 7f;
    private const float RouteKeyDotRadiusPx = 3.5f;

    /// <summary>How far apart along the route the bars of several routes at one hold line stand: a bar with its edges, and a pixel.</summary>
    private const float RouteBarPitchPx = 9f;

    private const float RouteTagGapPx = 6f;
    private const float RouteTagPaddingPx = 5f;
    private const float RouteTagKeyWidthPx = 4f;
    private const float RouteTagCornerPx = 3f;

    private readonly SKPaint _routeBarPaint = new() { Style = SKPaintStyle.Stroke, IsAntialias = true };

    private readonly SKPaint _routeTickPaint = new()
    {
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        IsAntialias = true,
    };

    private readonly SKPaint _routeMarkFillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
    private readonly SKPaint _routeTagPaint = new() { IsAntialias = true };
    private readonly SKFont _routeTagFont = PlatformHelper.MonospaceFontBold(12);

    private readonly List<PlacedRouteMark> _placedRouteMarks = [];

    /// <summary>A mark's bar as drawn: its middle and its two ends on screen.</summary>
    private readonly record struct PlacedRouteMark(RouteMark Mark, MarkedRoute Route, SKPoint Middle, SKPoint Left, SKPoint Right);

    /// <summary>The tag beside a bar.</summary>
    /// <param name="Mark">The bar's mark, which gives the text and the colors.</param>
    /// <param name="Key">The color of the tag's route, when more than one route is shown.</param>
    /// <param name="Bars">What the bars at the hold line cover; the tag stands outside it on every side.</param>
    /// <param name="LeftY">The height of the tag's middle when it stands left of the bars.</param>
    /// <param name="RightY">The height of the tag's middle when it stands right of the bars.</param>
    private readonly record struct RouteTag(RouteMark Mark, SKColor? Key, SKRect Bars, float LeftY, float RightY);

    /// <summary>The marks of every route shown, the pointed one first; null for none. Set before each <see cref="Render"/>.</summary>
    internal IReadOnlyList<MarkedRoute>? ShownRouteMarks { get; set; }

    /// <summary>Whether a shown route has a mark at the hold line <paramref name="nodeId"/>.</summary>
    private bool IsMarkedBar(int nodeId)
    {
        for (int r = 0; r < (ShownRouteMarks?.Count ?? 0); r++)
        {
            IReadOnlyList<RouteMark> marks = ShownRouteMarks![r].Marks;
            for (int m = 0; m < marks.Count; m++)
            {
                if (marks[m].NodeId == nodeId)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Places the bar of every mark and hands its tag to the label placement (<see cref="PlaceRouteTag"/>). The bars are drawn after
    /// the labels (<see cref="DrawRouteBars"/>), so none covers them.
    /// </summary>
    private void PlaceRouteMarks(MapViewport vp)
    {
        _placedRouteMarks.Clear();
        if (ShownRouteMarks is not { } routes)
        {
            return;
        }

        _routeTagFont.Size = _nodeLabelFont.Size;
        for (int r = 0; r < routes.Count; r++)
        {
            for (int m = 0; m < routes[r].Marks.Count; m++)
            {
                _placedRouteMarks.Add(PlaceRouteMark(vp, routes[r], routes[r].Marks[m]));
            }
        }

        for (int i = 0; i < _placedRouteMarks.Count; i++)
        {
            if (_placedRouteMarks[i].Mark.Text is not null)
            {
                AddRouteTag(i, KeysRouteMarks);
            }
        }
    }

    private void DrawRouteBars(SKCanvas canvas)
    {
        foreach (PlacedRouteMark placed in _placedRouteMarks)
        {
            DrawRouteBar(canvas, placed, KeysRouteMarks);
        }
    }

    /// <summary>Whether each mark shows its route's color: more than one route is shown.</summary>
    private bool KeysRouteMarks => ShownRouteMarks is { Count: > 1 };

    private PlacedRouteMark PlaceRouteMark(MapViewport vp, MarkedRoute route, RouteMark mark)
    {
        (float x, float y) = vp.LatLonToScreen(mark.Place.Lat, mark.Place.Lon);
        (float sin, float cos) = MathF.SinCos((float)((mark.RouteBearingDeg - vp.RotationDeg) * Math.PI / 180.0));
        var middle = new SKPoint(x, y);

        // Back along the route until clear of the bars other routes already have at this hold line.
        while (IsBarTaken(mark.NodeId, middle))
        {
            middle += new SKPoint(-sin * RouteBarPitchPx, cos * RouteBarPitchPx);
        }

        var across = new SKPoint(cos * RouteBarHalfLengthPx, sin * RouteBarHalfLengthPx);
        (SKPoint a, SKPoint b) = (middle - across, middle + across);

        // An upright bar has no left end: its lower one stands in.
        bool aIsLeft = (MathF.Abs(a.X - b.X) < 0.5f) ? (a.Y > b.Y) : (a.X < b.X);
        return new PlacedRouteMark(mark, route, middle, aIsLeft ? a : b, aIsLeft ? b : a);
    }

    private bool IsBarTaken(int nodeId, SKPoint middle)
    {
        foreach (PlacedRouteMark other in _placedRouteMarks)
        {
            // Half a pixel of slack, so a bar moved one pitch counts as clear.
            if ((other.Mark.NodeId == nodeId) && (SKPoint.Distance(other.Middle, middle) < (RouteBarPitchPx - 0.5f)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The bar, the tick on an approved one, and with several routes shown the dot in its route's color.</summary>
    private void DrawRouteBar(SKCanvas canvas, in PlacedRouteMark placed, bool keyed)
    {
        bool approved = placed.Mark.Kind == RouteMarkKind.Approved;
        var outward = new SKPoint((placed.Left.X - placed.Middle.X) / RouteBarHalfLengthPx, (placed.Left.Y - placed.Middle.Y) / RouteBarHalfLengthPx);
        var edge = new SKPoint(outward.X * RouteMarkEdgePx, outward.Y * RouteMarkEdgePx);
        StrokeRouteLine(canvas, placed.Left + edge, placed.Right - edge, RouteBarWidthPx + (2 * RouteMarkEdgePx), SKColors.Black);
        StrokeRouteLine(canvas, placed.Left, placed.Right, RouteBarWidthPx, BarColor(placed.Mark.Kind));

        if (approved)
        {
            DrawRouteTick(canvas, placed.Left + new SKPoint(outward.X * RouteTickPx, outward.Y * RouteTickPx));
        }

        if (keyed)
        {
            SKPoint at = approved
                ? placed.Right - new SKPoint(outward.X * RouteKeyDotRadiusPx, outward.Y * RouteKeyDotRadiusPx)
                : placed.Left + new SKPoint(outward.X * RouteKeyDotRadiusPx, outward.Y * RouteKeyDotRadiusPx);
            FillRouteDot(canvas, at, RouteKeyDotRadiusPx + RouteMarkEdgePx, SKColors.Black);
            FillRouteDot(canvas, at, RouteKeyDotRadiusPx, placed.Route.Color);
        }
    }

    private static SKColor BarColor(RouteMarkKind kind) => (kind == RouteMarkKind.Stop) ? RouteStopColor : RouteApprovedColor;

    private void StrokeRouteLine(SKCanvas canvas, SKPoint from, SKPoint to, float width, SKColor color)
    {
        _routeBarPaint.Color = color;
        _routeBarPaint.StrokeWidth = width;
        canvas.DrawLine(from, to, _routeBarPaint);
    }

    private void FillRouteDot(SKCanvas canvas, SKPoint at, float radius, SKColor color)
    {
        _routeMarkFillPaint.Color = color;
        canvas.DrawCircle(at, radius, _routeMarkFillPaint);
    }

    private void DrawRouteTick(SKCanvas canvas, SKPoint at)
    {
        const float half = RouteTickPx / 2;
        const float lineWidth = 2.2f;
        SKPoint start = at + new SKPoint(-half, 0);
        SKPoint corner = at + new SKPoint(-half / 3, half);
        SKPoint end = at + new SKPoint(half, -half);

        _routeTickPaint.Color = SKColors.Black;
        _routeTickPaint.StrokeWidth = lineWidth + (2 * RouteMarkEdgePx);
        canvas.DrawLine(start, corner, _routeTickPaint);
        canvas.DrawLine(corner, end, _routeTickPaint);

        _routeTickPaint.Color = RouteApprovedColor;
        _routeTickPaint.StrokeWidth = lineWidth;
        canvas.DrawLine(start, corner, _routeTickPaint);
        canvas.DrawLine(corner, end, _routeTickPaint);
    }

    /// <summary>
    /// Adds the tag of the placed mark <paramref name="index"/> to the frame's labels. The tags at one hold line stack beside all its
    /// bars, the first beside its own bar and the others away from it the way their bars stand off.
    /// </summary>
    private void AddRouteTag(int index, bool keyed)
    {
        PlacedRouteMark placed = _placedRouteMarks[index];
        (SKRect bars, PlacedRouteMark first, int tagsBefore) = AtHoldLineOf(index, keyed);
        float pitch = RouteTagHeight(_routeTagFont.Size) + 2;
        float stack = tagsBefore * ((placed.Middle.Y > first.Middle.Y) ? pitch : -pitch);
        _labelCandidates.Add(
            new LabelCandidate(
                [],
                0,
                0,
                placed.Route.IsPointedAt ? LabelPriority.PointedRouteTag : LabelPriority.RouteTag,
                new TextStyle(_routeTagFont, _routeTagPaint),
                SKTextAlign.Left,
                null
            )
            {
                Tag = new RouteTag(placed.Mark, keyed ? placed.Route.Color : null, bars, first.Left.Y + stack, first.Right.Y + stack),
            }
        );
    }

    /// <summary>
    /// The hold line of the placed mark <paramref name="index"/>: what all its bars cover, the first mark there with a tag, and how
    /// many tags come before this mark's.
    /// </summary>
    private (SKRect Bars, PlacedRouteMark First, int TagsBefore) AtHoldLineOf(int index, bool keyed)
    {
        PlacedRouteMark placed = _placedRouteMarks[index];
        PlacedRouteMark first = placed;
        int tagsBefore = 0;
        SKRect bars = BarBounds(placed, keyed);
        for (int i = 0; i < _placedRouteMarks.Count; i++)
        {
            PlacedRouteMark other = _placedRouteMarks[i];
            if (other.Mark.NodeId != placed.Mark.NodeId)
            {
                continue;
            }

            bars.Union(BarBounds(other, keyed));
            if ((i < index) && (other.Mark.Text is not null))
            {
                first = (tagsBefore == 0) ? other : first;
                tagsBefore++;
            }
        }

        return (bars, first, tagsBefore);
    }

    /// <summary>What a bar covers, with the tick and the dot at its ends.</summary>
    private static SKRect BarBounds(in PlacedRouteMark placed, bool keyed)
    {
        bool approved = placed.Mark.Kind == RouteMarkKind.Approved;
        float dot = keyed ? (2 * RouteKeyDotRadiusPx) + RouteMarkEdgePx : 0;
        float beyondLeft = approved ? 2 * RouteTickPx : dot;
        float beyondRight = approved ? dot : 0;
        float above = MathF.Max(beyondLeft, beyondRight);
        return new SKRect(
            placed.Left.X - beyondLeft,
            MathF.Min(placed.Left.Y, placed.Right.Y) - above,
            MathF.Max(placed.Left.X, placed.Right.X) + beyondRight,
            MathF.Max(placed.Left.Y, placed.Right.Y) + above
        );
    }

    private static float RouteTagHeight(float textSize) => textSize + 6;

    private static bool HasRoom(List<SKRect> placedRects, SKRect rect)
    {
        foreach (SKRect placed in placedRects)
        {
            if (rect.IntersectsWith(placed))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Draws <paramref name="tag"/> at the first side of its bars with room among <paramref name="placedRects"/>: right, left, above,
    /// below. Left out when none has.
    /// </summary>
    private void PlaceRouteTag(SKCanvas canvas, in RouteTag tag, TextStyle style, List<SKRect> placedRects)
    {
        float keyWidth = (tag.Key is null) ? 0 : RouteTagKeyWidthPx + RouteTagPaddingPx;
        float width = style.Measure(tag.Mark.Text!) + (2 * RouteTagPaddingPx) + keyWidth;
        float height = RouteTagHeight(style.Size);
        for (int side = 0; side < 4; side++)
        {
            SKPoint corner = side switch
            {
                0 => new SKPoint(tag.Bars.Right + RouteTagGapPx, tag.RightY - (height / 2)),
                1 => new SKPoint(tag.Bars.Left - RouteTagGapPx - width, tag.LeftY - (height / 2)),
                2 => new SKPoint(tag.Bars.MidX - (width / 2), tag.Bars.Top - RouteTagGapPx - height),
                _ => new SKPoint(tag.Bars.MidX - (width / 2), tag.Bars.Bottom + RouteTagGapPx),
            };
            var rect = SKRect.Create(corner, new SKSize(width, height));
            if (HasRoom(placedRects, rect))
            {
                placedRects.Add(rect);
                DrawRouteTag(canvas, tag, style, rect);
                return;
            }
        }
    }

    private void DrawRouteTag(SKCanvas canvas, in RouteTag tag, TextStyle style, SKRect rect)
    {
        RouteMarkKind kind = tag.Mark.Kind;
        _routeMarkFillPaint.Color = (kind == RouteMarkKind.Takeoff) ? RouteApprovedColor : SKColors.Black;
        canvas.DrawRoundRect(rect, RouteTagCornerPx, RouteTagCornerPx, _routeMarkFillPaint);
        _routeBarPaint.Color = BarColor(kind);
        _routeBarPaint.StrokeWidth = RouteMarkEdgePx;
        canvas.DrawRoundRect(rect, RouteTagCornerPx, RouteTagCornerPx, _routeBarPaint);

        float x = rect.Left + RouteTagPaddingPx;
        if (tag.Key is { } key)
        {
            var bar = new SKRect(x, rect.Top + 3, x + RouteTagKeyWidthPx, rect.Bottom - 3);
            _routeMarkFillPaint.Color = SKColors.Black;
            canvas.DrawRect(SKRect.Inflate(bar, 1, 1), _routeMarkFillPaint);
            _routeMarkFillPaint.Color = key;
            canvas.DrawRect(bar, _routeMarkFillPaint);
            x = bar.Right + RouteTagPaddingPx;
        }

        style.Paint.Color = kind switch
        {
            RouteMarkKind.Stop => RouteStopColor,
            RouteMarkKind.Takeoff => SKColors.Black,
            _ => SKColors.White,
        };
        canvas.DrawText(tag.Mark.Text!, x, rect.MidY + (style.Size * 0.35f), SKTextAlign.Left, style.Font, style.Paint);
    }

    private void DisposeRouteMarks()
    {
        _routeBarPaint.Dispose();
        _routeTickPaint.Dispose();
        _routeMarkFillPaint.Dispose();
        _routeTagPaint.Dispose();
        _routeTagFont.Dispose();
    }
}

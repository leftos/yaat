using System.ComponentModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Yaat.Client.Automation.Handlers;
using Yaat.Client.Models;
using Yaat.Client.Views;
using Yaat.Client.Views.Ground;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Automation.Tools;

/// <summary>
/// The tool that says where a view draws an aircraft, so an agent can point at what it cannot find in the element tree. It reads
/// what the last frame drew and computes no geometry of its own.
/// </summary>
public sealed partial class AutomationTools
{
    private const string ScopeViewName = "scope";

    private const string GroundViewName = "ground";

    // Its own options, not the coaching answers': the reasons and the absent point are written as nulls.
    private static readonly JsonSerializerOptions LocateJsonOptions = new(JsonSerializerDefaults.Web);

    [AutomationTool(
        "locate_aircraft",
        "Says where the primary Radar (view scope) or Ground View (view ground), docked or popped out, draws an aircraft, as one JSON "
            + "object in the window's client coordinates, click_point's unit: the window's title, the canvas box, the symbol's point, "
            + "the aircraft a left click there selects and the data block's box. A null point or box carries its reason: notDrawn, "
            + "altitudeFiltered, offView, covered or hidden. It also says whether the track is coasting or stale. A view that is not "
            + "on screen answers unavailable; it is not switched to.",
        nameof(NoScenario)
    )]
    public Task<AppToolOutcome> LocateAircraft(
        [Description("The aircraft's callsign, matched case-insensitively.")] string callsign,
        [Description("scope for the primary Radar, ground for the primary Ground View.")] string view
    )
    {
        bool ground = IsGroundView(view);
        if (FindAircraft(callsign) is not { } aircraft)
        {
            return Task.FromResult(NoAircraft(callsign));
        }

        return Task.FromResult(ground ? LocateOnGround(aircraft) : LocateOnScope(aircraft));
    }

    private static bool IsGroundView(string view)
    {
        if (string.Equals(view, GroundViewName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(view, ScopeViewName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new AppToolArgumentException("view", $"'view' must be {ScopeViewName} or {GroundViewName}, not '{view}'.");
    }

    private AppToolOutcome LocateOnScope(AircraftModel aircraft)
    {
        if (FindView<ScopeView>(_viewModel.PrimaryScope) is not var (window, view))
        {
            return NotOnScreen(MainWindow.ScopeTabHeader);
        }

        ScopeCanvas canvas = view.Canvas;
        ViewSite site = new(window, canvas, ScopeViewName, canvas.PickedAt, canvas.IsListAt);
        return Describe(site, aircraft, canvas.DrawnOf(aircraft));
    }

    private AppToolOutcome LocateOnGround(AircraftModel aircraft)
    {
        if (FindView<GroundView>(_viewModel.Ground) is not var (window, view))
        {
            return NotOnScreen("Ground");
        }

        GroundCanvas canvas = view.FindControl<GroundCanvas>("Canvas") ?? throw new InvalidOperationException("The Ground View has no canvas.");
        // The Ground view draws no list on its canvas.
        ViewSite site = new(window, canvas, GroundViewName, canvas.PickedAt, _ => false);
        return Describe(site, aircraft, canvas.DrawnOf(aircraft));
    }

    private static AppToolOutcome NotOnScreen(string name) =>
        AppToolOutcome.Unavailable($"The {name} view is not on screen: select its tab or pop it out.");

    // A tab that is not selected has no view in the tree, and a view in a hidden window is not effectively visible.
    private static (Window Window, T View)? FindView<T>(object dataContext)
        where T : Control
    {
        foreach (Window window in OpenWindows())
        {
            T? view = window
                .GetVisualDescendants()
                .OfType<T>()
                .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, dataContext) && candidate.IsEffectivelyVisible);
            if (view is not null)
            {
                return (window, view);
            }
        }

        return null;
    }

    private static AppToolOutcome Describe(ViewSite site, AircraftModel aircraft, DrawnAircraft? drawn)
    {
        if (!site.Window.IsEffectivelyEnabled)
        {
            return AppToolOutcome.Unavailable($"The window '{site.Window.Title}' has a modal dialog open, so it takes no click.");
        }

        Point origin =
            site.Canvas.TranslatePoint(default, site.Window) ?? throw new InvalidOperationException("The view's canvas is not in its window.");
        (PixelAt? target, string? targetReason) = TargetOf(site, origin, drawn);
        (PixelBox? block, string? blockReason) = BlockOf(site, origin, drawn);
        string? picked = target is { } at ? site.Pick(new Point(at.X - origin.X, at.Y - origin.Y))?.Callsign : null;
        DrawnAircraft flags = drawn ?? default;
        LocateAnswer answer = new(
            aircraft.Callsign,
            site.View,
            site.Window.Title,
            site.Window.RenderScaling,
            new PixelBox(Round(origin.X), Round(origin.Y), Round(site.Canvas.Bounds.Width), Round(site.Canvas.Bounds.Height)),
            target,
            targetReason,
            picked,
            block,
            blockReason,
            flags.Coasting,
            flags.Stale
        );
        return AppToolOutcome.Done(JsonSerializer.Serialize(answer, LocateJsonOptions));
    }

    private static (PixelAt? Target, string? Reason) TargetOf(ViewSite site, Point origin, DrawnAircraft? drawn)
    {
        if (drawn is not { } aircraft)
        {
            return (null, "notDrawn");
        }

        if (aircraft.AltitudeFiltered)
        {
            return (null, "altitudeFiltered");
        }

        Point local = new(aircraft.Symbol.X, aircraft.Symbol.Y);
        if (!new Rect(site.Canvas.Bounds.Size).Contains(local))
        {
            return (null, "offView");
        }

        PixelAt at = new(Round(origin.X + local.X), Round(origin.Y + local.Y));
        // The element click_point would send the press to, then a list drawn on the canvas itself: either takes the click instead.
        bool covered = PointerTargets.ReceiverAt(new WindowPoint(site.Window, new Point(at.X, at.Y))) != site.Canvas;
        return (covered || site.IsListAt(local)) ? (null, "covered") : (at, null);
    }

    private static (PixelBox? Block, string? Reason) BlockOf(ViewSite site, Point origin, DrawnAircraft? drawn)
    {
        if (drawn is not { } aircraft)
        {
            return (null, "notDrawn");
        }

        Rect local = new(aircraft.Block.Left, aircraft.Block.Top, aircraft.Block.Width, aircraft.Block.Height);
        if ((local.Width <= 0) || (local.Height <= 0))
        {
            return (null, "hidden");
        }

        if (!new Rect(site.Canvas.Bounds.Size).Intersects(local))
        {
            return (null, "offView");
        }

        Rect inWindow = local.Translate(origin);
        int left = (int)Math.Floor(inWindow.Left);
        int top = (int)Math.Floor(inWindow.Top);
        return (new PixelBox(left, top, (int)Math.Ceiling(inWindow.Right) - left, (int)Math.Ceiling(inWindow.Bottom) - top), null);
    }

    private static int Round(double value) => (int)Math.Round(value);

    /// <summary>A view on screen: its window, its canvas, the name the answer gives it and its own press predicates.</summary>
    private sealed record ViewSite(Window Window, Control Canvas, string View, Func<Point, AircraftModel?> Pick, Func<Point, bool> IsListAt);

    private sealed record PixelAt(int X, int Y);

    private sealed record PixelBox(int X, int Y, int Width, int Height);

    /// <summary>The <c>locate_aircraft</c> object; its property names are the JSON keys, camel-cased, in this order.</summary>
    private sealed record LocateAnswer(
        string Callsign,
        string View,
        string? Window,
        double RenderScaling,
        PixelBox Canvas,
        PixelAt? Target,
        string? TargetReason,
        string? ClickSelects,
        PixelBox? Block,
        string? BlockReason,
        bool Coasting,
        bool Stale
    );
}

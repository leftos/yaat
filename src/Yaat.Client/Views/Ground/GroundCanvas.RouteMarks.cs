using Avalonia;
using SkiaSharp;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Ground;

// The taxi routes the canvas keeps drawn, and the marks along every route it shows.
public sealed partial class GroundCanvas
{
    public static readonly StyledProperty<IReadOnlyList<ShownTaxiRouteEntry>?> ShownTaxiRoutesProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<ShownTaxiRouteEntry>?
    >(nameof(ShownTaxiRoutes));

    public static readonly StyledProperty<IReadOnlyList<MarkedRoute>?> ShownRouteMarksProperty = AvaloniaProperty.Register<
        GroundCanvas,
        IReadOnlyList<MarkedRoute>?
    >(nameof(ShownRouteMarks));

    public IReadOnlyList<ShownTaxiRouteEntry>? ShownTaxiRoutes
    {
        get => GetValue(ShownTaxiRoutesProperty);
        set => SetValue(ShownTaxiRoutesProperty, value);
    }

    /// <summary>The stops, approved crossings and departure clearance of every route shown (<see cref="GroundViewModel.ShownRouteMarks"/>).</summary>
    public IReadOnlyList<MarkedRoute>? ShownRouteMarks
    {
        get => GetValue(ShownRouteMarksProperty);
        set => SetValue(ShownRouteMarksProperty, value);
    }

    /// <summary>Paints the frame the control would show now on <paramref name="canvas"/>: headless drawing leases no Skia canvas.</summary>
    internal void PaintFrame(SKCanvas canvas) => RenderFromSnapshot(canvas, Viewport.Clone(), CreateRenderSnapshot());
}

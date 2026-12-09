using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;
using Yaat.Client.Theming;

namespace Yaat.Client.Views.Map;

/// <summary>
/// Abstract base for map-rendering controls. Provides pan/zoom via mouse,
/// viewport management, and batched invalidation. Subclasses implement
/// <see cref="RenderFromSnapshot"/> to draw with SkiaSharp.
/// </summary>
public abstract class MapCanvasBase : Control
{
    private static readonly TimeSpan InvalidateInterval = TimeSpan.FromMilliseconds(100);

    private readonly MapViewport _viewport = new();
    private bool _isPanning;

    // The button whose press started the pan in progress, so its release ends it even when a subclass pans on a
    // gesture as well.
    private MouseButton? _panButton;
    private Point _lastPanPoint;
    private bool _isPanZoomEnabled = true;

    private readonly DispatcherTimer _invalidateTimer;

    protected MapCanvasBase()
    {
        ClipToBounds = true;
        Focusable = true;
        ThemePin.Dark(this);

        // Not the (interval, priority, handler) overload — that one starts the timer immediately, which
        // is what made the original constructor's Start() call redundant. This canvas must not repaint
        // until it is actually in the visual tree.
        _invalidateTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = InvalidateInterval };
        _invalidateTimer.Tick += OnInvalidateTick;
    }

    /// <summary>Whether the 10 Hz repaint timer is currently running. Test seam.</summary>
    internal bool IsRepaintTimerRunning => _invalidateTimer.IsEnabled;

    /// <summary>
    /// The repaint timer runs only while the canvas is in the visual tree. A running
    /// <see cref="DispatcherTimer"/> is rooted by the dispatcher and its Tick delegate roots this
    /// canvas, so leaving it running past a detach both wastes render-priority work on a control nobody
    /// can see and keeps the canvas — and its renderer's native SkiaSharp objects — alive for the
    /// process lifetime. Pop-out toggles create a fresh canvas each time, so that would compound.
    /// </summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _invalidateTimer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _invalidateTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public MapViewport Viewport => _viewport;

    /// <summary>
    /// When false, mouse pan and scroll-zoom are disabled.
    /// Subclasses can still handle clicks for selection.
    /// </summary>
    public bool IsPanZoomEnabled
    {
        get => _isPanZoomEnabled;
        set => _isPanZoomEnabled = value;
    }

    /// <summary>
    /// Scroll-wheel sensitivity in (0, 1]. 1.0 = one full zoom step per wheel notch (the
    /// historical speed); lower values slow scroll-zoom, taming a Mac trackpad's burst of
    /// small-delta events. See <see cref="Yaat.Client.Services.UserPreferences.ScrollSensitivity"/>.
    /// </summary>
    public double ScrollSensitivity { get; set; } = 1.0;

    /// <summary>Triggers an immediate repaint (before the next timer tick).</summary>
    public void MarkDirty() => InvalidateVisual();

    /// <summary>
    /// Called on the UI thread to capture styled property values into a
    /// snapshot object. The snapshot is then passed to
    /// <see cref="RenderFromSnapshot"/> on the render thread,
    /// avoiding cross-thread access to Avalonia properties.
    /// </summary>
    protected abstract object? CreateRenderSnapshot();

    /// <summary>
    /// Called on the render thread with the snapshot from
    /// <see cref="CreateRenderSnapshot"/>. Do not access StyledProperties here.
    /// </summary>
    protected abstract void RenderFromSnapshot(SKCanvas canvas, MapViewport viewport, object? snapshot);

    /// <summary>
    /// The button the default <see cref="IsPanPress"/> and <see cref="IsPanHeld"/> look for: right by default (the Scope
    /// and the Ground view); a canvas that keeps the right button for its context menus pans on another one. A pan ends
    /// on the release of the button whose press started it.
    /// </summary>
    protected virtual MouseButton PanButton => MouseButton.Right;

    /// <summary>
    /// Whether the press described by <paramref name="props"/> starts a pan: by default the press's own button is
    /// <see cref="PanButton"/>. A canvas that also pans on a gesture overrides this; the press it accepts is the one a
    /// subclass's own press handling must leave alone.
    /// </summary>
    /// <param name="props">The pressed pointer's properties.</param>
    /// <returns>True when the press starts a pan.</returns>
    protected virtual bool IsPanPress(PointerPointProperties props) => props.PointerUpdateKind.GetMouseButton() == PanButton;

    /// <summary>
    /// Whether the pointer still holds a pan in progress: by default the button in <see cref="PanButton"/> is down. A
    /// canvas whose pan starts on a gesture overrides this so the pan lasts while its button is down.
    /// </summary>
    /// <param name="props">The pointer's properties.</param>
    /// <returns>True while the pan's button is down.</returns>
    protected virtual bool IsPanHeld(PointerPointProperties props) => IsPanButtonHeld(props);

    /// <summary>Called when the viewport changes (pan/zoom). Override to react.</summary>
    protected virtual void OnViewportChanged() { }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        // Capture property values on the UI thread
        object? snapshot = CreateRenderSnapshot();
        MapViewport viewportCopy = _viewport.Clone();
        var op = new MapDrawOperation(this, new Rect(0, 0, Bounds.Width, Bounds.Height), snapshot, viewportCopy);
        context.Custom(op);
    }

    protected override Size MeasureOverride(Size availableSize) => availableSize;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _viewport.PixelWidth = (float)Bounds.Width;
        _viewport.PixelHeight = (float)Bounds.Height;
        OnViewportChanged();
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties props = e.GetCurrentPoint(this).Properties;

        if (_isPanning && !IsPanHeld(props))
        {
            // A pan whose release never reached this canvas, seen before any move ended it.
            _isPanning = false;
            _panButton = null;
        }

        // The press's own button, not every button held: a second button pressed mid-drag does not restart the pan.
        if (IsPanPress(props) && _isPanZoomEnabled)
        {
            _isPanning = true;
            _panButton = props.PointerUpdateKind.GetMouseButton();
            _lastPanPoint = e.GetPosition(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_isPanning && !IsPanHeld(e.GetCurrentPoint(this).Properties))
        {
            // The pan button's release never reached this canvas (a subclass handled it, or it happened elsewhere).
            _isPanning = false;
            _panButton = null;
        }

        if (_isPanning)
        {
            Point pos = e.GetPosition(this);
            PanByPixels(pos - _lastPanPoint);
            _lastPanPoint = pos;
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_isPanning && (e.InitialPressMouseButton == _panButton))
        {
            _isPanning = false;
            _panButton = null;
            e.Handled = true;
        }
    }

    /// <summary>
    /// Pans the view by a pointer's travel in this control's pixels: the map moves with the pointer, and the wheel pans
    /// it the same way for its own scroll.
    /// </summary>
    /// <param name="delta">The travel in pixels.</param>
    protected void PanByPixels(Vector delta)
    {
        _viewport.Pan((float)delta.X, (float)delta.Y);
        OnViewportChanged();
        InvalidateVisual();
    }

    private bool IsPanButtonHeld(PointerPointProperties props) =>
        PanButton switch
        {
            MouseButton.Left => props.IsLeftButtonPressed,
            MouseButton.Middle => props.IsMiddleButtonPressed,
            MouseButton.Right => props.IsRightButtonPressed,
            MouseButton.XButton1 => props.IsXButton1Pressed,
            MouseButton.XButton2 => props.IsXButton2Pressed,
            _ => false,
        };

    /// <summary>
    /// The least zoom a wheel-out reaches, or 0 when the wheel is not limited. A canvas whose view has a greatest range
    /// overrides it, so a wheel-out stops at that range instead of zooming about the wheel point past it.
    /// </summary>
    protected virtual double MinWheelZoom => 0;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (!_isPanZoomEnabled)
        {
            return;
        }

        bool fine = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        double? factor = WheelZoomFactor(e.Delta.Y, fine, ScrollSensitivity);
        if (factor is null)
        {
            return;
        }

        if (MinWheelZoom > 0)
        {
            // At the floor the factor is 1, so neither the zoom nor the centre moves.
            factor = Math.Max(factor.Value, MinWheelZoom / _viewport.Zoom);
        }

        Point pos = e.GetPosition(this);
        _viewport.ZoomAt((float)pos.X, (float)pos.Y, factor.Value);
        OnViewportChanged();
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>
    /// The zoom factor a wheel event applies, or null when the event carries no vertical delta (a
    /// horizontal scroll or tilt), which must not zoom.
    /// </summary>
    internal static double? WheelZoomFactor(double deltaY, bool fine, double scrollSensitivity)
    {
        if (deltaY == 0)
        {
            return null;
        }

        double step = fine ? 1.05 : 1.2;
        return Math.Pow(step, Math.Sign(deltaY) * scrollSensitivity);
    }

    private void OnInvalidateTick(object? sender, EventArgs e) =>
        // Always repaint at ~10fps. Aircraft positions change via property
        // updates on items within the bound ObservableCollection, which don't
        // trigger styled-property change notifications on the canvas. Continuous
        // refresh matches real radar/ground display behavior.
        InvalidateVisual();

    private sealed class MapDrawOperation(MapCanvasBase owner, Rect bounds, object? snapshot, MapViewport viewport) : ICustomDrawOperation
    {
        private readonly MapCanvasBase _owner = owner;
        private readonly object? _snapshot = snapshot;
        private readonly MapViewport _viewport = viewport;

        public Rect Bounds { get; } = bounds;

        public void Dispose() { }

        public bool Equals(ICustomDrawOperation? other) => other == this;

        public bool HitTest(Point p) => Bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) is not ISkiaSharpApiLeaseFeature feature)
            {
                return;
            }

            using ISkiaSharpApiLease lease = feature.Lease();
            SKCanvas canvas = lease.SkCanvas;
            _owner.RenderFromSnapshot(canvas, _viewport, _snapshot);
        }
    }
}

// Derived from Zafiro.Avalonia.Mcp (https://github.com/SuperJMN/Zafiro.Avalonia.Mcp), MIT License,
// Copyright (c) 2026 José Manuel Nieto. Modified for YAAT.

using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.Automation.Tree;

namespace Yaat.Client.Automation.Handlers;

/// <summary>
/// <c>screenshot</c>: renders a window (<c>windowNodeId</c> or <c>windowSelector</c>, its client area) or one element
/// (<c>nodeId</c> or <c>selector</c>) to a PNG with <see cref="RenderTargetBitmap"/>, at its window's
/// <see cref="TopLevel.RenderScaling"/>: the pixel size is the DIP size times the scale, rounded up, at 96 × scale DPI.
/// A hidden target is <c>ELEMENT_DISABLED</c>, as for <c>click</c>; one with no area is <c>OUT_OF_BOUNDS</c>.
/// <c>wait_until</c> takes the same target and captures it through <see cref="ParseTarget"/>, <see cref="Capture"/> and
/// <see cref="Encode"/>.
/// </summary>
public sealed class ScreenshotHandler(NodeRegistry registry, TargetResolver targets, Func<TopLevel, PixelPoint> clientOrigin) : IRequestHandler
{
    private const double BaseDpi = 96;

    public string Method => ProtocolMethods.Screenshot;

    public async Task<object> Handle(AutomationRequest request, CancellationToken cancellationToken)
    {
        object parsed = ParseTarget(request.Params);
        if (parsed is not ScreenshotTarget target)
        {
            return parsed;
        }

        object captured = await Dispatcher.UIThread.InvokeAsync(() => Capture(target)).GetTask().ConfigureAwait(false);
        return (captured is RenderedTarget rendered) ? Encode(rendered) : captured;
    }

    /// <summary>Reads the target from a params object: a window or one element, by node id or selector.</summary>
    /// <param name="raw">The params object.</param>
    /// <returns>A <see cref="ScreenshotTarget"/>, or the <see cref="HandlerErrorResult"/> naming the bad param.</returns>
    public static object ParseTarget(JsonElement? raw)
    {
        (JsonElement element, HandlerErrorResult? objectError) = InputParams.RequireObject(raw);
        if (objectError is not null)
        {
            return objectError;
        }

        (ElementTarget window, HandlerErrorResult? windowError) = InputParams.ReadTarget(element, "windowNodeId", "windowSelector");
        (ElementTarget item, HandlerErrorResult? itemError) = InputParams.ReadTarget(element, "nodeId", "selector");
        HandlerErrorResult? error = windowError ?? itemError;
        if (error is not null)
        {
            return error;
        }

        if (window.IsGiven && item.IsGiven)
        {
            return HandlerResult.InvalidParam(
                window.ParamName,
                $"Give either a window ('{window.ParamName}') or one element ('{item.ParamName}'), not both."
            );
        }

        if (!window.IsGiven && !item.IsGiven)
        {
            return HandlerResult.InvalidParam(
                item.SelectorParam,
                "Give the window as 'windowNodeId' or 'windowSelector', or one element as 'nodeId' or 'selector'."
            );
        }

        return window.IsGiven ? new ScreenshotTarget(window, IsWindow: true) : new ScreenshotTarget(item, IsWindow: false);
    }

    /// <summary>Renders <paramref name="target"/>; on the UI thread.</summary>
    /// <param name="target">The target <see cref="ParseTarget"/> read.</param>
    /// <returns>A <see cref="RenderedTarget"/> to <see cref="Encode"/>, or the <see cref="HandlerErrorResult"/> saying why there is none.</returns>
    public object Capture(ScreenshotTarget target)
    {
        if (!targets.TryResolve(target.Target, out Visual? visual, out HandlerErrorResult? error))
        {
            return error;
        }

        if (target.IsWindow && (visual is not TopLevel))
        {
            return HandlerResult.InvalidParam(
                target.Target.ParamName,
                $"'{target.Target.ParamName}' must name a window, not a {visual.GetType().Name}."
            );
        }

        int nodeId = registry.GetOrRegister(visual);
        string elementType = visual.GetType().Name;
        if (!visual.IsEffectivelyVisible)
        {
            return HandlerResult.ElementDisabled(nodeId, elementType, "It is not visible.");
        }

        if (TopLevel.GetTopLevel(visual) is not { } topLevel)
        {
            return HandlerResult.StaleNode(nodeId, $"Node {nodeId} is not in a window. Call get_tree or list_windows for fresh node ids.");
        }

        Size size = (visual is TopLevel window) ? window.ClientSize : visual.Bounds.Size;
        if ((size.Width <= 0) || (size.Height <= 0))
        {
            return HandlerResult.ZeroSize(nodeId, elementType, size.Width, size.Height);
        }

        return RenderTarget(visual, size, topLevel.RenderScaling);
    }

    /// <summary>
    /// Renders a target: an element alone, or a window with every visible window it owns drawn over it (see
    /// <see cref="Compose"/>); a window with none open renders exactly as an element does.
    /// </summary>
    private RenderedTarget RenderTarget(Visual visual, Size size, double scale)
    {
        List<Window> owned = (visual is Window window) ? OwnedWindows(window) : [];
        RenderedTarget shot = Render(visual, size, scale);
        return (owned.Count == 0) ? shot : Compose((Window)visual, shot, owned);
    }

    /// <summary>
    /// The visible windows whose owner chain reaches <paramref name="owner"/>, a dialog's own dialogs included, in
    /// <see cref="NodeRegistry.GetRoots"/> order: depth-first, each window's owned windows right after it.
    /// </summary>
    private List<Window> OwnedWindows(Window owner) =>
        [
            .. registry
                .GetRoots()
                .OfType<Window>()
                .Where(window => window.IsVisible && (window.ClientSize.Width > 0) && (window.ClientSize.Height > 0) && IsOwnedBy(window, owner)),
        ];

    private static bool IsOwnedBy(Window window, Window owner)
    {
        for (WindowBase? next = window.Owner; next is not null; next = (next as Window)?.Owner)
        {
            if (ReferenceEquals(next, owner))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Draws <paramref name="ownerShot"/> and then each of <paramref name="owned"/>, rendered at the owner's scale, onto one canvas
    /// that is the union of their client rectangles, each placed at its client origin's offset from the owner's in physical pixels.
    /// Area outside every window stays transparent. Disposes <paramref name="ownerShot"/> and every intermediate bitmap.
    /// </summary>
    private RenderedTarget Compose(Window owner, RenderedTarget ownerShot, List<Window> owned)
    {
        double scale = ownerShot.Scale;
        List<Layer> layers = [new Layer(ownerShot, default)];
        try
        {
            PixelPoint origin = clientOrigin(owner);
            foreach (Window window in owned)
            {
                PixelPoint windowOrigin = clientOrigin(window);
                var offset = new PixelVector(windowOrigin.X - origin.X, windowOrigin.Y - origin.Y);
                layers.Add(new Layer(Render(window, window.ClientSize, scale), offset));
            }

            return DrawLayers(layers, scale, [.. owned.Select(TitleOf)]);
        }
        finally
        {
            foreach (Layer layer in layers)
            {
                layer.Shot.Bitmap.Dispose();
            }
        }
    }

    private static string TitleOf(Window window) => string.IsNullOrEmpty(window.Title) ? window.GetType().Name : window.Title;

    private static RenderedTarget DrawLayers(List<Layer> layers, double scale, IReadOnlyList<string> titles)
    {
        int left = layers.Min(layer => layer.Offset.X);
        int top = layers.Min(layer => layer.Offset.Y);
        int right = layers.Max(layer => layer.Offset.X + layer.Shot.PixelSize.Width);
        int bottom = layers.Max(layer => layer.Offset.Y + layer.Shot.PixelSize.Height);
        var pixelSize = new PixelSize(right - left, bottom - top);
        var canvas = new RenderTargetBitmap(pixelSize, new Vector(BaseDpi * scale, BaseDpi * scale));
        try
        {
            using (DrawingContext context = canvas.CreateDrawingContext())
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            {
                foreach (Layer layer in layers)
                {
                    // Skia reads the source rectangle in the bitmap's pixels and the destination in the canvas's DIPs.
                    RenderTargetBitmap source = layer.Shot.Bitmap;
                    var at = new Point((layer.Offset.X - left) / scale, (layer.Offset.Y - top) / scale);
                    context.DrawImage(source, new Rect(source.PixelSize.ToSize(1)), new Rect(at, source.Size));
                }
            }

            return new RenderedTarget(canvas, pixelSize, scale, titles);
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    /// <summary>One window's render on a composed canvas, at <paramref name="Offset"/> pixels from the owner's client origin.</summary>
    private sealed record Layer(RenderedTarget Shot, PixelVector Offset);

    private static RenderedTarget Render(Visual visual, Size size, double scale)
    {
        var pixelSize = new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        var bitmap = new RenderTargetBitmap(pixelSize, new Vector(BaseDpi * scale, BaseDpi * scale));
        try
        {
            bitmap.Render(visual);
            return new RenderedTarget(bitmap, pixelSize, scale, []);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Encodes a rendered target off the UI thread. Avalonia's Skia render-target bitmap is a CPU bitmap whose
    /// <c>Save</c> snapshots it under its own lock and encodes with SkiaSharp, with no dispatcher check.
    /// </summary>
    public static ScreenshotResult Encode(RenderedTarget rendered)
    {
        using RenderTargetBitmap bitmap = rendered.Bitmap;
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return new ScreenshotResult(
            rendered.PixelSize.Width,
            rendered.PixelSize.Height,
            rendered.Scale,
            Convert.ToBase64String(stream.ToArray()),
            rendered.ComposedWindows
        );
    }
}

/// <summary>What a screenshot renders: a window (its client area) or one element.</summary>
public sealed record ScreenshotTarget(ElementTarget Target, bool IsWindow);

/// <summary>A target rendered on the UI thread, waiting to be encoded off it; <see cref="ScreenshotHandler.Encode"/> disposes the bitmap.</summary>
/// <param name="ComposedWindows">The titles of the owned windows drawn into a window's shot, in drawing order; empty when none.</param>
public sealed record RenderedTarget(RenderTargetBitmap Bitmap, PixelSize PixelSize, double Scale, IReadOnlyList<string> ComposedWindows);

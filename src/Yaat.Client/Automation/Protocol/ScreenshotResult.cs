namespace Yaat.Client.Automation.Protocol;

/// <summary>
/// The result of <c>screenshot</c>: the PNG's pixel size (the target's DIP size times <paramref name="Scale"/>, rounded up, grown to
/// take in the owned windows drawn with a window), the render scale of the target's window, the PNG itself in base 64, and the
/// titles of the owned windows composited into a window's shot in drawing order (empty for an element, or a window with none open).
/// </summary>
public sealed record ScreenshotResult(int Width, int Height, double Scale, string PngBase64, IReadOnlyList<string> ComposedWindows);

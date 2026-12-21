using SkiaSharp;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// Draws a frame's replay command bubbles: a dark-blue rounded rect with a blue border, the bottom one of a stack with a tail to
/// its datablock, holding a dim RPO or CRC prefix and the command text in the speech bubble's bold monospace face. Owns its paints
/// and fonts; the renderer keeps one instance.
/// </summary>
public sealed class ScopeReplayBubbleRenderer : IDisposable
{
    private const float CornerRadius = 3f;

    private static readonly SKColor FillColor = new(8, 26, 48, 230);
    private static readonly SKColor BorderColor = new(90, 180, 255);
    private static readonly SKColor RpoPrefixColor = new(134, 169, 204);
    private static readonly SKColor CrcPrefixColor = new(179, 148, 204);

    private readonly SKPaint _fillPaint = new()
    {
        Color = FillColor,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private readonly SKPaint _borderPaint = new()
    {
        Color = BorderColor,
        StrokeWidth = 1,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    // Paints over the border where the tail joins the bubble, so the tail reads as part of it.
    private readonly SKPaint _seamPaint = new()
    {
        Color = FillColor,
        StrokeWidth = 1.5f,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private readonly SKPaint _rpoPrefixPaint = new() { Color = RpoPrefixColor, IsAntialias = true };
    private readonly SKPaint _crcPrefixPaint = new() { Color = CrcPrefixColor, IsAntialias = true };
    private readonly SKPaint _textPaint = new() { Color = SKColors.White, IsAntialias = true };
    private readonly SKFont _font = PlatformHelper.MonospaceFontBold(12);
    private readonly SKFont _prefixFont = PlatformHelper.MonospaceFont(10);

    /// <summary>Draws <paramref name="bubbles"/> in order, their text at <paramref name="fontSize"/>.</summary>
    public void Draw(SKCanvas canvas, IReadOnlyList<ScopeReplayBubble>? bubbles, float fontSize)
    {
        if (bubbles is not { Count: > 0 })
        {
            return;
        }

        _font.Size = fontSize;
        _prefixFont.Size = ScopeReplayBubbles.PrefixSize(fontSize);
        foreach (ScopeReplayBubble bubble in bubbles)
        {
            DrawOne(canvas, bubble);
        }
    }

    public void Dispose()
    {
        _fillPaint.Dispose();
        _borderPaint.Dispose();
        _seamPaint.Dispose();
        _rpoPrefixPaint.Dispose();
        _crcPrefixPaint.Dispose();
        _textPaint.Dispose();
        _font.Dispose();
        _prefixFont.Dispose();
    }

    private void DrawOne(SKCanvas canvas, ScopeReplayBubble bubble)
    {
        SKRect rect = bubble.Rect;
        float edge = rect.Bottom - 0.5f;
        float tailLeft = (bubble.TailTip is { } tip) ? ScopeReplayBubbles.TailBaseLeft(rect, tip) : 0f;
        if (bubble.TailTip is { } tailTip)
        {
            using var path = new SKPath();
            path.MoveTo(tailLeft, edge);
            path.LineTo(tailTip);
            path.LineTo(tailLeft + ScopeReplayBubbles.TailBaseWidth, edge);
            path.Close();
            canvas.DrawPath(path, _fillPaint);
            canvas.DrawPath(path, _borderPaint);
        }

        canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, _fillPaint);
        canvas.DrawRoundRect(rect, CornerRadius, CornerRadius, _borderPaint);
        if (bubble.TailTip is not null)
        {
            canvas.DrawLine(tailLeft + 0.5f, edge, tailLeft + ScopeReplayBubbles.TailBaseWidth - 0.5f, edge, _seamPaint);
        }

        float x = rect.Left + ScopeReplayBubbles.Pad;
        float baseline = rect.Top + ScopeReplayBubbles.Pad + _font.Size;
        SKPaint prefixPaint = (bubble.Source == ReplayCommandSource.Crc) ? _crcPrefixPaint : _rpoPrefixPaint;
        canvas.DrawText(bubble.Prefix, x, baseline, SKTextAlign.Left, _prefixFont, prefixPaint);
        canvas.DrawText(bubble.Text, x + bubble.PrefixWidth, baseline, SKTextAlign.Left, _font, _textPaint);
    }
}

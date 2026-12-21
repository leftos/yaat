using SkiaSharp;
using Yaat.Client.Models;

namespace Yaat.Client.Views.Scope;

/// <summary>A replay command bubble placed above-right of one track's datablock.</summary>
/// <param name="Callsign">The aircraft the bubble belongs to.</param>
/// <param name="Rect">The rect the bubble's fill, border and text draw in, in canvas coordinates.</param>
/// <param name="Bubble">The command bubble: its source, which picks the dim prefix and its colour, and its text.</param>
/// <param name="PrefixWidth">How far the text starts past the left padding: the prefix and the space after it.</param>
/// <param name="TailTip">
/// Where the tail from the bubble's bottom edge points, at the block's top-right corner; set on the bottom bubble of a stack
/// only.
/// </param>
public sealed record ScopeReplayBubble(string Callsign, SKRect Rect, ReplayCommandBubble Bubble, float PrefixWidth, SKPoint? TailTip)
{
    /// <summary>Whether the RPO or the student's scope (CRC) issued the command.</summary>
    public ReplayCommandSource Source => Bubble.Source;

    /// <summary>The dim source prefix, "RPO" or "CRC", drawn before the text.</summary>
    public string Prefix => Bubble.Prefix;

    /// <summary>The command text, as the terminal shows it.</summary>
    public string Text => Bubble.Text;
}

/// <summary>
/// Places the Timeline Bar replay's command bubbles a frame draws: for each track whose datablock draws, its bubbles stacked
/// above-right of the block, the oldest at the bottom with the tail to the block and the newest on top. Measured on the UI
/// thread with the frame, in the bold face the speech bubble uses; the prefix draws two sizes smaller.
/// </summary>
public static class ScopeReplayBubbles
{
    /// <summary>The padding between a bubble's rect and its text, on every side.</summary>
    public const float Pad = 4f;

    /// <summary>The vertical gap between two stacked bubbles.</summary>
    public const float StackGap = 3f;

    /// <summary>How far right of the block's right edge the stack starts.</summary>
    public const float OffsetX = 6f;

    /// <summary>How far above the block's top the stack's bottom sits.</summary>
    public const float OffsetY = 10f;

    /// <summary>How much smaller than the text the prefix draws.</summary>
    public const float PrefixSizeDrop = 2f;

    /// <summary>The width of the tail's base on the bubble's bottom edge.</summary>
    public const float TailBaseWidth = 10f;

    // The rect's height past the text size and the padding; where the tail's tip sits from the block's top-right corner; how
    // far the tail's base keeps inside the bubble's left and right ends.
    private const float HeightExtra = 3f;
    private const float TailTipDx = 1f;
    private const float TailTipDy = 2f;
    private const float TailBaseLeftInset = 4f;
    private const float TailBaseRightInset = 14f;
    private const float TailBaseLead = 6f;

    /// <summary>The prefix's text size for bubbles whose text is <paramref name="fontSize"/>.</summary>
    public static float PrefixSize(float fontSize) => fontSize - PrefixSizeDrop;

    /// <summary>
    /// Every replay bubble <paramref name="tracks"/> draw, in draw order (per track the oldest first, so the newest draws on
    /// top); none when <paramref name="bubbles"/> holds none, and none for a track whose datablock draws nothing.
    /// </summary>
    public static IReadOnlyList<ScopeReplayBubble> Place(IReadOnlyList<ScopeTrack> tracks, ReplayCommandBubbles? bubbles, SKFont font)
    {
        if (bubbles is not { HasAny: true })
        {
            return [];
        }

        var placed = new List<ScopeReplayBubble>();
        foreach (ScopeTrack track in tracks)
        {
            if (track.Block.Fields.Count == 0)
            {
                continue;
            }

            IReadOnlyList<ReplayCommandBubble> stack = bubbles.For(track.Aircraft.Callsign);
            if (stack.Count > 0)
            {
                PlaceAt(track.Aircraft.Callsign, track.Block.Bounds, stack, font, placed);
            }
        }

        return placed;
    }

    /// <summary>The left end of the tail's base on <paramref name="rect"/>'s bottom edge, as near the tip as the bubble allows.</summary>
    public static float TailBaseLeft(SKRect rect, SKPoint tip) =>
        Math.Min(Math.Max(tip.X - TailBaseLead, rect.Left + TailBaseLeftInset), rect.Right - TailBaseRightInset);

    /// <summary>
    /// Lays one aircraft's bubbles (<paramref name="stack"/>, newest first) above-right of its datablock's
    /// <paramref name="block"/> rect, from the oldest at the bottom upward, into <paramref name="placed"/>. Canvas-neutral: the
    /// Radar passes its track's block bounds, the Ground view its ground datablock's rect.
    /// </summary>
    public static void PlaceAt(string callsign, SKRect block, IReadOnlyList<ReplayCommandBubble> stack, SKFont font, List<ScopeReplayBubble> placed)
    {
        float left = block.Right + OffsetX;
        float bottom = block.Top - OffsetY;
        float height = font.Size + (2 * Pad) + HeightExtra;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            ReplayCommandBubble bubble = stack[i];
            float prefixWidth = font.MeasureText(bubble.Prefix + " ") * PrefixSize(font.Size) / font.Size;
            float width = prefixWidth + font.MeasureText(bubble.Text) + (2 * Pad);
            var rect = new SKRect(left, bottom - height, left + width, bottom);
            SKPoint? tail = (i == stack.Count - 1) ? new SKPoint(block.Right + TailTipDx, block.Top + TailTipDy) : null;
            placed.Add(new ScopeReplayBubble(callsign, rect, bubble, prefixWidth, tail));
            bottom = rect.Top - StackGap;
        }
    }
}

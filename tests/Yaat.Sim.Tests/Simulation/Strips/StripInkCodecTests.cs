using System.IO.Compression;
using Xunit;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Tests.Simulation.Strips;

/// <summary>
/// <see cref="StripInkCodec"/> reads and writes the vNAS strip <c>Annotations</c> bytes
/// (docs/plans/pen-ink/vnas-annotations-format.md): raw DEFLATE over a version byte, a stroke count and the strokes.
/// Encode then Decode gives back an equal <see cref="StripInk"/>, and a hostile payload decodes to a refusal reason,
/// never an exception.
/// </summary>
public class StripInkCodecTests
{
    private static StripInkStroke Constant(int colour) =>
        new(colour, 20, VaryingWidth: false, [new StripInkPoint(16, 8), new StripInkPoint(40, 12), new StripInkPoint(32, 100)], []);

    private static StripInkStroke Varying(int colour) =>
        new(
            colour,
            15,
            VaryingWidth: true,
            [new StripInkPoint(4000, 500), new StripInkPoint(3990, 520), new StripInkPoint(4100, 0), new StripInkPoint(0, 0)],
            [0, 3, -5, 2]
        );

    /// <summary>The raw payload DEFLATEd with no header, as the format doc says the wire carries it.</summary>
    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw);
        }

        return output.ToArray();
    }

    private static void AssertRefused(byte[]? payload)
    {
        StripInkDecodeResult result = StripInkCodec.Decode(payload);

        Assert.False(result.Success);
        Assert.Null(result.Ink);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    /// <summary>Refused for <paramref name="reason"/> in particular, not merely refused.</summary>
    private static void AssertRefusedBecause(byte[]? payload, string reason)
    {
        StripInkDecodeResult result = StripInkCodec.Decode(payload);

        Assert.Null(result.Ink);
        Assert.Contains(reason, result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RoundTrip_ConstantAndVaryingWidth_InEachColour(int colour)
    {
        var ink = new StripInk([Constant(colour), Varying(colour)]);

        StripInkDecodeResult result = StripInkCodec.Decode(StripInkCodec.Encode(ink));

        Assert.True(result.Success, result.Error);
        Assert.Equal(ink, result.Ink);
    }

    [Fact]
    public void RoundTrip_AFullStripOfLongStrokes_StaysUnderTheInflateCap()
    {
        StripInkPoint[] points =
        [
            .. Enumerable.Range(0, StripInk.MaxPointsPerStroke).Select(i => new StripInkPoint((i * 37) % 4320, (i * 11) % 528)),
        ];
        int[] deltas = [.. Enumerable.Range(0, StripInk.MaxPointsPerStroke).Select(i => (i % 2 == 0) ? 7 : -7)];
        var ink = new StripInk([.. Enumerable.Range(0, StripInk.MaxStrokes).Select(i => new StripInkStroke(i % 4, 25, true, points, deltas))]);

        StripInkDecodeResult result = StripInkCodec.Decode(StripInkCodec.Encode(ink));

        Assert.True(result.Success, result.Error);
        Assert.Equal(ink, result.Ink);
    }

    /// <summary>
    /// Bytes written by hand from the format doc: one varying-width stroke in colour 1 (flags 0b011), width 2.0, two
    /// points — (16, 8) then a zigzag step of (+8, -4) — and width deltas 0 and +2.
    /// </summary>
    [Fact]
    public void Decode_HandEncodedBytesPerTheFormatDoc()
    {
        byte[] raw = [1, 1, 0b011, 20, 2, 16, 8, 16, 7, 0, 4];

        StripInkDecodeResult result = StripInkCodec.Decode(Deflate(raw));

        Assert.True(result.Success, result.Error);
        StripInkStroke stroke = Assert.Single(result.Ink!.Strokes);
        Assert.Equal(new StripInkStroke(1, 20, true, [new StripInkPoint(16, 8), new StripInkPoint(24, 4)], [0, 2]), stroke);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Decode_ColourIndexOutsideThePalette_ReadsAsBlack(int colour)
    {
        byte[] raw = [1, 1, (byte)(colour << 1), 10, 1, 3, 4];

        StripInkDecodeResult result = StripInkCodec.Decode(Deflate(raw));

        Assert.True(result.Success, result.Error);
        Assert.Equal(0, Assert.Single(result.Ink!.Strokes).ColourIndex);
    }

    [Fact]
    public void Decode_NullOrEmpty_IsRefused()
    {
        AssertRefused(null);
        AssertRefused([]);
    }

    [Fact]
    public void Decode_NotDeflate_IsRefused() => AssertRefused([0xFF, 0xFF, 0xFF, 0xFF]);

    [Fact]
    public void Decode_Version2_IsRefused() => AssertRefused(Deflate([2, 0]));

    [Fact]
    public void Decode_Truncated_IsRefused()
    {
        AssertRefused(Deflate([1]));
        AssertRefused(Deflate([1, 1, 0, 10]));
        AssertRefused(Deflate([1, 1, 0, 10, 3, 5, 5]));
        AssertRefused(Deflate([1, 1, 1, 10, 1, 5, 5]));
    }

    [Fact]
    public void Decode_OverlongVarint_IsRefused() => AssertRefused(Deflate([1, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01]));

    [Fact]
    public void Decode_AnInflateBombOverTheCap_IsRefused()
    {
        byte[] raw = new byte[StripInkCodec.MaxInflatedBytes + 1];
        raw[0] = 1;

        AssertRefusedBecause(Deflate(raw), "inflates past");
    }

    [Fact]
    public void Decode_WrongStrokeCount_IsRefused()
    {
        // More strokes than one strip may hold, the largest count a five-byte varint holds, and a count promising a
        // second stroke that is not there.
        AssertRefusedBecause(Deflate([1, StripInk.MaxStrokes + 1]), "bad stroke count");
        AssertRefusedBecause(Deflate([1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F]), "bad stroke count");
        AssertRefused(Deflate([1, 2, 0, 10, 1, 3, 4]));
    }

    [Fact]
    public void Decode_PointCountLyingAboutItsBytes_IsRefused() => AssertRefusedBecause(Deflate([1, 1, 0, 10, 0xFF, 0x7F, 3, 4]), "bad point count");

    [Fact]
    public void Decode_TrailingBytes_AreRefused() => AssertRefused(Deflate([1, 1, 0, 10, 1, 3, 4, 9]));
}

using System.IO.Compression;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Simulation.Strips;

/// <summary>What <see cref="StripInkCodec.Decode"/> read: the ink, or the reason the payload was refused.</summary>
public readonly record struct StripInkDecodeResult(StripInk? Ink, string? Error)
{
    public bool Success => Ink is not null;
}

/// <summary>
/// <see cref="StripInk"/> ⇄ the vNAS strip <c>Annotations</c> bytes (docs/vnas-annotations-format.md): raw
/// DEFLATE (no zlib or gzip header) over <c>byte version (1)</c>, <c>varint strokeCount</c> and, per stroke,
/// <c>byte flags</c> (bit 0 varying width, bits 1-3 colour), <c>byte width</c>, <c>varint pointCount</c>, the first
/// point as varints and every later one as zigzag steps, then one zigzag width delta per point when the width varies.
/// LEB128 varints, protobuf zigzag. Decode never throws on hostile input: the inflated size is capped, a varint is at
/// most five bytes, and a count the data cannot hold, a version other than 1 or trailing bytes refuse the payload.
/// </summary>
public static class StripInkCodec
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripInkCodec");

    /// <summary>The only format version the decoder reads and the encoder writes.</summary>
    public const byte FormatVersion = 1;

    /// <summary>
    /// The most bytes a payload may inflate to. A full strip (64 strokes of 512 points, varying width) needs well under
    /// a quarter of it; anything bigger is a decompression bomb.
    /// </summary>
    public const int MaxInflatedBytes = 1 << 20;

    /// <summary>The palette's colours: black, red, green, blue. A colour index past it reads as black.</summary>
    public const int PaletteSize = 4;
    private const int MaxVarintBytes = 5;

    /// <summary>The DEFLATEd payload for <paramref name="ink"/>.</summary>
    public static byte[] Encode(StripInk ink)
    {
        using var raw = new MemoryStream();
        raw.WriteByte(FormatVersion);
        WriteVarint(raw, (uint)ink.Strokes.Count);
        foreach (StripInkStroke stroke in ink.Strokes)
        {
            WriteStroke(raw, stroke);
        }

        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(raw.GetBuffer(), 0, (int)raw.Length);
        }

        return output.ToArray();
    }

    /// <summary>The ink <paramref name="payload"/> holds, or why it was refused.</summary>
    public static StripInkDecodeResult Decode(byte[]? payload)
    {
        if ((payload is null) || (payload.Length == 0))
        {
            return Refuse("empty payload");
        }

        byte[]? raw = Inflate(payload, out string? inflateError);
        if (raw is null)
        {
            return Refuse(inflateError!);
        }

        return ReadInk(new InkReader(raw));
    }

    private static StripInkDecodeResult Refuse(string reason)
    {
        // Debug, not Warning: the payload comes from a client, which could otherwise flood the log.
        Log.StripInkPayloadRefused(reason);

        return new StripInkDecodeResult(null, reason);
    }

    private static void WriteStroke(Stream raw, StripInkStroke stroke)
    {
        if (stroke.VaryingWidth && (stroke.WidthDeltas.Count != stroke.Points.Count))
        {
            throw new ArgumentException(
                $"A varying-width stroke needs one width delta per point ({stroke.Points.Count}), not {stroke.WidthDeltas.Count}"
            );
        }

        raw.WriteByte((byte)(((stroke.ColourIndex & 0x7) << 1) | (stroke.VaryingWidth ? 1 : 0)));
        raw.WriteByte(stroke.BaseWidthTenths);
        WriteVarint(raw, (uint)stroke.Points.Count);
        WritePoints(raw, stroke.Points);
        if (stroke.VaryingWidth)
        {
            foreach (int delta in stroke.WidthDeltas)
            {
                WriteVarint(raw, ZigZag(delta));
            }
        }
    }

    private static void WritePoints(Stream raw, IReadOnlyList<StripInkPoint> points)
    {
        for (int i = 0; i < points.Count; i++)
        {
            if (i == 0)
            {
                if ((points[0].X < 0) || (points[0].Y < 0))
                {
                    throw new ArgumentException(
                        $"A stroke's first point cannot be negative ({points[0].X}, {points[0].Y}): the format writes it unsigned"
                    );
                }

                WriteVarint(raw, (uint)points[0].X);
                WriteVarint(raw, (uint)points[0].Y);
                continue;
            }

            WriteVarint(raw, ZigZag(points[i].X - points[i - 1].X));
            WriteVarint(raw, ZigZag(points[i].Y - points[i - 1].Y));
        }
    }

    private static void WriteVarint(Stream raw, uint value)
    {
        while (value >= 0x80)
        {
            raw.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }

        raw.WriteByte((byte)value);
    }

    private static uint ZigZag(int value) => (uint)((value << 1) ^ (value >> 31));

    private static int UnZigZag(uint value) => (int)(value >> 1) ^ -(int)(value & 1);

    private static byte[]? Inflate(byte[] payload, out string? error)
    {
        try
        {
            using var input = new MemoryStream(payload);
            using var deflate = new DeflateStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[8192];
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (output.Length + read > MaxInflatedBytes)
                {
                    error = $"inflates past {MaxInflatedBytes} bytes";
                    return null;
                }

                output.Write(buffer, 0, read);
            }

            error = null;
            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            Log.StripInkPayloadIsNotA(ex);

            error = "not a DEFLATE stream";
            return null;
        }
    }

    private static StripInkDecodeResult ReadInk(InkReader reader)
    {
        if (!reader.TryReadByte(out byte version))
        {
            return Refuse("truncated header");
        }

        if (version != FormatVersion)
        {
            return Refuse($"unsupported version {version}");
        }

        if (!reader.TryReadVarint(out uint count) || (count > StripInk.MaxStrokes))
        {
            return Refuse("bad stroke count");
        }

        var strokes = new List<StripInkStroke>((int)count);
        for (int i = 0; i < count; i++)
        {
            if (ReadStroke(reader, out StripInkStroke? stroke) is { } error)
            {
                return Refuse($"stroke {i + 1}: {error}");
            }

            strokes.Add(stroke!);
        }

        return reader.AtEnd ? new StripInkDecodeResult(new StripInk(strokes), null) : Refuse("trailing bytes");
    }

    private static string? ReadStroke(InkReader reader, out StripInkStroke? stroke)
    {
        stroke = null;
        if (!reader.TryReadByte(out byte flags) || !reader.TryReadByte(out byte width))
        {
            return "truncated stroke header";
        }

        // Every point takes at least two bytes, so a count past half of what is left is a lie about the data.
        if (!reader.TryReadVarint(out uint pointCount) || (pointCount > reader.Remaining / 2))
        {
            return "bad point count";
        }

        if (ReadPoints(reader, (int)pointCount, out StripInkPoint[] points) is { } pointError)
        {
            return pointError;
        }

        bool varying = (flags & 1) != 0;
        int[] deltas = [];
        if (varying && (ReadDeltas(reader, (int)pointCount, out deltas) is { } deltaError))
        {
            return deltaError;
        }

        int colour = (flags >> 1) & 0x7;
        stroke = new StripInkStroke((colour < PaletteSize) ? colour : 0, width, varying, points, deltas);
        return null;
    }

    private static string? ReadPoints(InkReader reader, int count, out StripInkPoint[] points)
    {
        points = new StripInkPoint[count];
        long x = 0;
        long y = 0;
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryReadVarint(out uint first) || !reader.TryReadVarint(out uint second))
            {
                return "truncated points";
            }

            x = (i == 0) ? first : x + UnZigZag(first);
            y = (i == 0) ? second : y + UnZigZag(second);
            if ((x is < int.MinValue or > int.MaxValue) || (y is < int.MinValue or > int.MaxValue))
            {
                return "coordinate out of range";
            }

            points[i] = new StripInkPoint((int)x, (int)y);
        }

        return null;
    }

    private static string? ReadDeltas(InkReader reader, int count, out int[] deltas)
    {
        deltas = new int[count];
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryReadVarint(out uint delta))
            {
                return "truncated width deltas";
            }

            deltas[i] = UnZigZag(delta);
        }

        return null;
    }

    /// <summary>A bounds-checked cursor over the inflated payload: every read reports a short buffer instead of throwing.</summary>
    private sealed class InkReader(byte[] data)
    {
        private int _position;

        public int Remaining => data.Length - _position;

        public bool AtEnd => _position == data.Length;

        public bool TryReadByte(out byte value)
        {
            if (_position >= data.Length)
            {
                value = 0;
                return false;
            }

            value = data[_position++];
            return true;
        }

        /// <summary>A LEB128 varint of at most five bytes whose value fits in 32 bits.</summary>
        public bool TryReadVarint(out uint value)
        {
            value = 0;
            for (int i = 0; i < MaxVarintBytes; i++)
            {
                if (!TryReadByte(out byte b))
                {
                    return false;
                }

                if ((i == MaxVarintBytes - 1) && (b > 0x0F))
                {
                    return false;
                }

                value |= (uint)(b & 0x7F) << (7 * i);
                if ((b & 0x80) == 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

internal static partial class StripInkCodecLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Strip ink payload refused: {Reason}")]
    internal static partial void StripInkPayloadRefused(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Strip ink payload is not a DEFLATE stream")]
    internal static partial void StripInkPayloadIsNotA(this ILogger logger, Exception ex);
}

using Microsoft.Extensions.Logging;
using SkiaSharp;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.Views.Scope;

/// <summary>CRC's ERAM precipitation levels (CRC <c>PrecipitationLevel</c>), weakest first; CRC's light colours read as none.</summary>
public enum NexradLevel : byte
{
    /// <summary>No precipitation drawn: a transparent pixel or one of CRC's light colours.</summary>
    None,

    /// <summary>Moderate: drawn solid blue at NEXRAD level 3.</summary>
    Moderate,

    /// <summary>Heavy: drawn as a cyan and black checker from NEXRAD level 2.</summary>
    Heavy,

    /// <summary>Extreme: drawn solid cyan from NEXRAD level 1.</summary>
    Extreme,
}

/// <summary>The lat/lon box a NEXRAD picture covers, in degrees: its top edge is <paramref name="North"/>.</summary>
/// <param name="North">The top edge's latitude.</param>
/// <param name="South">The bottom edge's latitude.</param>
/// <param name="West">The left edge's longitude.</param>
/// <param name="East">The right edge's longitude.</param>
public readonly record struct NexradBounds(double North, double South, double West, double East);

/// <summary>
/// CRC's ERAM classification of a NEXRAD pixel (CRC <c>NexradRepository.GetPrecipitationLevel</c>): a transparent pixel is no
/// precipitation; any other takes the level of the colour in CRC's list nearest it in RGB, the first listed on a tie.
/// </summary>
public static class NexradClassifier
{
    // CRC's mLightColors, mModerateColors, mHeavyColors and mExtremeColors, in its order.
    private static readonly (SKColor Color, NexradLevel Level)[] Colors =
    [
        (new SKColor(0xC8, 0xCB, 0xB4), NexradLevel.None),
        (new SKColor(0x52, 0x80, 0xB1), NexradLevel.None),
        (new SKColor(0x49, 0xC8, 0x94), NexradLevel.None),
        (new SKColor(0x13, 0x98, 0x16), NexradLevel.Moderate),
        (new SKColor(0x80, 0x9D, 0x07), NexradLevel.Moderate),
        (new SKColor(0xEA, 0xC3, 0x03), NexradLevel.Heavy),
        (new SKColor(0xFF, 0x88, 0x00), NexradLevel.Extreme),
        (new SKColor(0xD8, 0x05, 0x01), NexradLevel.Extreme),
        (new SKColor(0xEE, 0xF3, 0xFA), NexradLevel.Extreme),
        (new SKColor(0xFC, 0x6E, 0xF0), NexradLevel.Extreme),
    ];

    /// <summary>The level of <paramref name="pixel"/>, an unpremultiplied colour.</summary>
    public static NexradLevel Classify(SKColor pixel)
    {
        if (pixel.Alpha == 0)
        {
            return NexradLevel.None;
        }

        NexradLevel best = NexradLevel.None;
        int bestDistance = int.MaxValue;
        foreach ((SKColor color, NexradLevel level) in Colors)
        {
            int distance = DistanceSquared(pixel, color);
            if (distance < bestDistance)
            {
                best = level;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static int DistanceSquared(SKColor a, SKColor b)
    {
        int red = a.Red - b.Red;
        int green = a.Green - b.Green;
        int blue = a.Blue - b.Blue;
        return (red * red) + (green * green) + (blue * blue);
    }
}

/// <summary>
/// The room's NEXRAD picture as the Scope draws it: the PNG of a <see cref="NexradChangedDto"/> decoded and classified once, off
/// the UI thread, into one alpha mask per drawn level, and the box it covers. Immutable, so the render thread reads it as is.
/// </summary>
public sealed class NexradPicture
{
    /// <summary>CRC's default NEXRAD levels (<c>EramDisplaySettings.NexradLevels</c>): every level drawn.</summary>
    public const int DefaultLevels = 3;

    /// <summary>The highest NEXRAD levels setting.</summary>
    public const int MaxLevels = 3;

    private static readonly ILogger Log = AppLog.CreateLogger<NexradPicture>();

    private readonly byte[] _levels;

    private NexradPicture(NexradBounds bounds, int width, int height, byte[] levels)
    {
        Bounds = bounds;
        Width = width;
        Height = height;
        _levels = levels;
        Moderate = Mask(NexradLevel.Moderate);
        Heavy = Mask(NexradLevel.Heavy);
        Extreme = Mask(NexradLevel.Extreme);
    }

    /// <summary>The box the picture covers.</summary>
    public NexradBounds Bounds { get; }

    /// <summary>The picture's width in pixels.</summary>
    public int Width { get; }

    /// <summary>The picture's height in pixels.</summary>
    public int Height { get; }

    /// <summary>The moderate cells as an alpha mask the picture's size, or null when there are none.</summary>
    public SKImage? Moderate { get; }

    /// <summary>The heavy cells as an alpha mask the picture's size, or null when there are none.</summary>
    public SKImage? Heavy { get; }

    /// <summary>The extreme cells as an alpha mask the picture's size, or null when there are none.</summary>
    public SKImage? Extreme { get; }

    /// <summary>The level of the pixel at column <paramref name="x"/> and row <paramref name="y"/>.</summary>
    public NexradLevel LevelAt(int x, int y) => (NexradLevel)_levels[(y * Width) + x];

    /// <summary>The picture of a NexradChanged push, or null when it carries no image (the clear) or one that does not decode.</summary>
    public static NexradPicture? FromDto(NexradChangedDto dto) =>
        (dto.Image is { Length: > 0 } image) ? FromPng(image, new NexradBounds(dto.North, dto.South, dto.West, dto.East)) : null;

    /// <summary>The picture of <paramref name="png"/> over <paramref name="bounds"/>, or null, with a warning, when it does not decode.</summary>
    public static NexradPicture? FromPng(byte[] png, NexradBounds bounds)
    {
        // The codec first: it answers null for bytes that are no image, where a bare Decode of them can throw.
        using var data = SKData.CreateCopy(png);
        using var codec = SKCodec.Create(data);
        if (codec is null)
        {
            Log.TheNEXRADPictureBytesIsNo(png.Length);
            return null;
        }

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        SKCodecResult result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            Log.TheNEXRADPictureDidNotDecode(result);
            return null;
        }

        if (result == SKCodecResult.IncompleteInput)
        {
            Log.TheNEXRADPictureIsIncompleteDrawing(result);
        }

        return new NexradPicture(bounds, info.Width, info.Height, Classify(bitmap));
    }

    // Each pixel's level, row by row; a picture holds few colours, so each colour is classified once.
    private static byte[] Classify(SKBitmap bitmap)
    {
        ReadOnlySpan<byte> pixels = bitmap.GetPixelSpan();
        byte[] levels = new byte[bitmap.Width * bitmap.Height];
        var known = new Dictionary<uint, NexradLevel>();
        for (int y = 0; y < bitmap.Height; y++)
        {
            for (int x = 0; x < bitmap.Width; x++)
            {
                int at = (y * bitmap.RowBytes) + (x * 4);
                var color = new SKColor(pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]);
                uint key = (uint)color;
                if (!known.TryGetValue(key, out NexradLevel level))
                {
                    level = NexradClassifier.Classify(color);
                    known[key] = level;
                }

                levels[(y * bitmap.Width) + x] = (byte)level;
            }
        }

        return levels;
    }

    // The cells of one level as an opaque-where-set alpha mask, or null when the picture has none.
    private SKImage? Mask(NexradLevel level)
    {
        byte[] alpha = new byte[_levels.Length];
        bool any = false;
        for (int i = 0; i < _levels.Length; i++)
        {
            if (_levels[i] == (byte)level)
            {
                alpha[i] = 255;
                any = true;
            }
        }

        return any ? SKImage.FromPixelCopy(new SKImageInfo(Width, Height, SKColorType.Alpha8, SKAlphaType.Premul), alpha, Width) : null;
    }
}

internal static partial class NexradPictureLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The NEXRAD picture ({Bytes} bytes) is no image; drawing none")]
    internal static partial void TheNEXRADPictureBytesIsNo(this ILogger logger, int bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The NEXRAD picture did not decode ({Result}); drawing none")]
    internal static partial void TheNEXRADPictureDidNotDecode(this ILogger logger, SKCodecResult result);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The NEXRAD picture is incomplete ({Result}); drawing the rows that decoded")]
    internal static partial void TheNEXRADPictureIsIncompleteDrawing(this ILogger logger, SKCodecResult result);
}

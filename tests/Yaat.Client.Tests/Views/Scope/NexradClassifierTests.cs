using SkiaSharp;
using Xunit;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// CRC's ERAM NEXRAD classification (NexradRepository.GetPrecipitationLevel): a transparent pixel is no precipitation, any
/// other takes the level of the nearest colour in CRC's list, its light colours reading as none; and a decoded PNG keeps
/// each pixel's level at its place.
/// </summary>
public class NexradClassifierTests
{
    [Theory]
    [InlineData(0xC8CBB4u, NexradLevel.None)]
    [InlineData(0x5280B1u, NexradLevel.None)]
    [InlineData(0x49C894u, NexradLevel.None)]
    [InlineData(0x139816u, NexradLevel.Moderate)]
    [InlineData(0x809D07u, NexradLevel.Moderate)]
    [InlineData(0xEAC303u, NexradLevel.Heavy)]
    [InlineData(0xFF8800u, NexradLevel.Extreme)]
    [InlineData(0xD80501u, NexradLevel.Extreme)]
    [InlineData(0xEEF3FAu, NexradLevel.Extreme)]
    [InlineData(0xFC6EF0u, NexradLevel.Extreme)]
    public void CrcColours_ClassifyAsCrcLists(uint rgb, NexradLevel expected) => Assert.Equal(expected, NexradClassifier.Classify(Opaque(rgb)));

    [Theory]
    [InlineData(0xFF8800u)]
    [InlineData(0xEAC303u)]
    [InlineData(0x139816u)]
    public void ATransparentPixel_IsNone_WhateverItsColour(uint rgb) =>
        Assert.Equal(NexradLevel.None, NexradClassifier.Classify(Opaque(rgb).WithAlpha(0)));

    [Theory]
    [InlineData(0xFA8A04u, NexradLevel.Extreme)]
    [InlineData(0xE8C00Au, NexradLevel.Heavy)]
    [InlineData(0x159A18u, NexradLevel.Moderate)]
    [InlineData(0xC5C8B0u, NexradLevel.None)]
    public void AnOffColour_TakesTheNearestListColoursLevel(uint rgb, NexradLevel expected) =>
        Assert.Equal(expected, NexradClassifier.Classify(Opaque(rgb)));

    [Fact]
    public void FromPng_KeepsEachPixelsLevelAtItsPlace_AndTheBounds()
    {
        var bounds = new NexradBounds(North: 38.0, South: 36.0, West: -123.0, East: -121.0);
        byte[] png = NexradTestImages.Png(2, [0xFF8800FFu, 0xEAC303FFu, 0x139816FFu, 0xFF880000u]);

        var picture = NexradPicture.FromPng(png, bounds);

        Assert.NotNull(picture);
        Assert.Equal((2, 2), (picture.Width, picture.Height));
        Assert.Equal(bounds, picture.Bounds);
        Assert.Equal(
            [NexradLevel.Extreme, NexradLevel.Heavy, NexradLevel.Moderate, NexradLevel.None],
            [picture.LevelAt(0, 0), picture.LevelAt(1, 0), picture.LevelAt(0, 1), picture.LevelAt(1, 1)]
        );
    }

    [Fact]
    public void FromPng_BytesThatAreNoImage_GiveNull() =>
        Assert.Null(NexradPicture.FromPng([1, 2, 3, 4], new NexradBounds(38.0, 36.0, -123.0, -121.0)));

    private static SKColor Opaque(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
}

/// <summary>Builds the NEXRAD PNGs the tests decode, from RGBA pixels given row by row.</summary>
internal static class NexradTestImages
{
    /// <summary>A PNG <paramref name="width"/> pixels wide of <paramref name="rgba"/> (0xRRGGBBAA each), unpremultiplied.</summary>
    public static byte[] Png(int width, IReadOnlyList<uint> rgba)
    {
        int height = rgba.Count / width;
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (int i = 0; i < rgba.Count; i++)
        {
            uint p = rgba[i];
            bitmap.SetPixel(i % width, i / width, new SKColor((byte)(p >> 24), (byte)(p >> 16), (byte)(p >> 8), (byte)p));
        }

        using SKData data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}

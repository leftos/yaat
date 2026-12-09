using Xunit;
using Yaat.Client.Ink;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Client.Tests;

/// <summary>
/// The stroke builder: raw pen samples to the vNAS <c>Annotations</c> stroke, pinned by hand-computed values (the width
/// curve, the no-pressure fallback, the strip clamping, the right-half offset, the mapping, the point cap,
/// simplification, the tap and the colour), and every built stroke round-tripped through the codec.
/// </summary>
public class StripInkStrokeBuilderTests
{
    [Fact]
    public void PressureZeroHalfAndFull_WriteTheVaryingWidthDeltas()
    {
        StripInkStroke stroke = Build([Sample(10, 10, 0), Sample(50, 60, 0.5), Sample(90, 10, 1)], 0, true, StripInkSpace.Full);

        Assert.True(stroke.VaryingWidth);
        Assert.Equal(30, stroke.BaseWidthTenths);
        // w = 1, 2, 3 px gives value = round(16 * w / 3) = 5, 11, 16, so the deltas run from 16: -11, +6, +5.
        int[] expectedDeltas = [-11, 6, 5];
        Assert.Equal(expectedDeltas, stroke.WidthDeltas);
    }

    [Fact]
    public void ConstantPressure_GivesAConstantWidthStroke()
    {
        StripInkStroke stroke = Build([Sample(10, 10, 0.5), Sample(50, 60, 0.5), Sample(90, 10, 0.5)], 0, true, StripInkSpace.Full);

        Assert.False(stroke.VaryingWidth);
        Assert.Equal(20, stroke.BaseWidthTenths);
        Assert.Empty(stroke.WidthDeltas);
    }

    [Fact]
    public void WithoutPressure_SameAsAConstantPen()
    {
        StripInkStroke stroke = Build([Sample(10, 10, 0), Sample(50, 60, 0.8), Sample(90, 10, 1)], 0, false, StripInkSpace.Full);

        Assert.False(stroke.VaryingWidth);
        Assert.Equal(20, stroke.BaseWidthTenths);
        Assert.Empty(stroke.WidthDeltas);
    }

    [Fact]
    public void ANegativeFirstSample_ClampsTheFirstPointToTheOrigin()
    {
        StripInkStroke stroke = Build([Sample(-3, -2, 0.5)], 0, true, StripInkSpace.Full);

        Assert.Equal(new StripInkPoint(0, 0), stroke.Points[0]);
    }

    [Fact]
    public void AStrokeLeavingTheStripToTheRight_StoresNoXPastTheStripEdge()
    {
        StripInkStroke stroke = Build([Sample(500, 30, 0.5), Sample(700, 30, 0.5)], 0, true, StripInkSpace.Full);

        Assert.All(stroke.Points, p => Assert.True(p.X <= 540 * 8, $"Point {p} lies past the strip's right edge"));
        Assert.Equal(540 * 8, stroke.Points[^1].X);
    }

    [Fact]
    public void ARightHalfStrip_SamplesTheControlHalfWidthOff()
    {
        StripInkStroke stroke = Build([Sample(400, 30, 0.5)], 0, true, StripInkSpace.HalfRight);

        // x = round((400 - 267.5) * 540 / 535 * 8) = round(1069.9) = 1070; y = round(30 * 66 / 74 * 8) = 214.
        Assert.Equal(new StripInkPoint(1070, 214), stroke.Points[0]);
    }

    [Fact]
    public void ARightHalfStrip_ClampsToTheHalfStripSpace()
    {
        StripInkStroke stroke = Build([Sample(100, 30, 0.5), Sample(400, 30, 0.5), Sample(700, 30, 0.5)], 0, true, StripInkSpace.HalfRight);

        // The left column is behind the half strip's origin, so 100 clamps to 0 and 700 to the half's 270 px edge.
        Assert.Equal(0, stroke.Points[0].X);
        Assert.Equal(270 * 8, stroke.Points[^1].X);
    }

    [Fact]
    public void AHalfLeftStrip_ClampsToTheHalfStripSpace()
    {
        StripInkStroke stroke = Build([Sample(400, 30, 0.5)], 0, true, StripInkSpace.HalfLeft);

        // 400 control px maps past the half strip's 270 px edge, so it clamps there.
        Assert.Equal(270 * 8, stroke.Points[0].X);
    }

    [Fact]
    public void TheControlCorner_MapsOntoTheStripCorner()
    {
        StripInkStroke stroke = Build([Sample(535, 74, 0.5)], 0, true, StripInkSpace.Full);

        // 540 px and 66 px on the codec's 1/8 grid.
        Assert.Equal(new StripInkPoint(4320, 528), stroke.Points[0]);
    }

    [Fact]
    public void TwoThousandZigzagSamples_SimplifyUnderTheCap_AndKeepBothEnds()
    {
        var samples = new List<StripInkSample>(2000);
        for (int i = 0; i < 2000; i++)
        {
            samples.Add(Sample(i * 0.25, (i % 2 == 0) ? 5 : 65, 0.5));
        }

        StripInkStroke stroke = Build(samples, 0, true, StripInkSpace.Full);

        Assert.InRange(stroke.Points.Count, 2, StripInk.MaxPointsPerStroke);
        Assert.Equal(ToPoint(0, 5), stroke.Points[0]);
        Assert.Equal(ToPoint(1999 * 0.25, 65), stroke.Points[^1]);
        Assert.True(StripInkCodec.Decode(StripInkCodec.Encode(new StripInk([stroke]))).Success);
    }

    [Fact]
    public void ACollinearLine_SimplifiesToItsEnds()
    {
        var samples = new List<StripInkSample>(100);
        for (int i = 0; i < 100; i++)
        {
            samples.Add(Sample(i * 5, 30, 0.5));
        }

        Assert.Equal(2, Build(samples, 0, true, StripInkSpace.Full).Points.Count);
    }

    [Fact]
    public void ASingleSample_GivesAOnePointStroke()
    {
        StripInkStroke stroke = Build([Sample(40, 40, 0.5)], 0, true, StripInkSpace.Full);

        Assert.Single(stroke.Points);
    }

    [Fact]
    public void TheColourIsCarried_AndAPaletteIndexTheColourCannotHold_Throws()
    {
        Assert.Equal(2, Build([Sample(40, 40, 0.5)], 2, true, StripInkSpace.Full).ColourIndex);
        Assert.Throws<ArgumentException>(() => Build([Sample(40, 40, 0.5)], StripInkCodec.PaletteSize, true, StripInkSpace.Full));
        Assert.Throws<ArgumentException>(() => Build([], 0, true, StripInkSpace.Full));
    }

    [Fact]
    public void EveryBuiltStroke_RoundTripsThroughTheCodec()
    {
        StripInkStroke varying = Build([Sample(10, 10, 0), Sample(50, 60, 0.5), Sample(90, 10, 1)], 0, true, StripInkSpace.Full);
        StripInkStroke constant = Build([Sample(10, 10, 0.5), Sample(50, 60, 0.5), Sample(90, 10, 0.5)], 0, true, StripInkSpace.Full);
        StripInkStroke tap = Build([Sample(40, 40, 0.7)], 0, true, StripInkSpace.Full);
        StripInkStroke rightHalf = Build([Sample(400, 30, 0.5), Sample(500, 40, 0.5)], 0, true, StripInkSpace.HalfRight);
        StripInkStroke leftHalf = Build([Sample(20, 30, 0.5), Sample(200, 40, 0.5)], 0, true, StripInkSpace.HalfLeft);

        foreach (StripInkStroke stroke in new[] { varying, constant, tap, rightHalf, leftHalf })
        {
            StripInkDecodeResult decoded = StripInkCodec.Decode(StripInkCodec.Encode(new StripInk([stroke])));
            Assert.True(decoded.Success);
            Assert.Equal(stroke, decoded.Ink!.Strokes[0]);
        }
    }

    private static StripInkSample Sample(double x, double y, double pressure) => new(x, y, pressure);

    private static StripInkStroke Build(IReadOnlyList<StripInkSample> samples, int colourIndex, bool hasPressure, StripInkSpace space) =>
        StripInkStrokeBuilder.Build(samples, colourIndex, hasPressure, space);

    private static StripInkPoint ToPoint(double controlX, double controlY) =>
        new(RoundToGrid(controlX * (540.0 / 535)), RoundToGrid(controlY * (66.0 / 74)));

    private static int RoundToGrid(double stripPixels) => (int)Math.Round(stripPixels * 8, MidpointRounding.AwayFromZero);
}

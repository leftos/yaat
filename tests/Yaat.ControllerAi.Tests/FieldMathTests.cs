using Xunit;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Tests;

/// <summary>Distances in a field's flat frame, on points whose answers are plain from the 3-4-5 triangle.</summary>
public class FieldMathTests
{
    /// <summary>East to (100, 0), then north to (100, 100).</summary>
    private static readonly IReadOnlyList<RouteLeg> Legs = [Leg(new(0, 0), new(100, 0)), Leg(new(100, 0), new(100, 100))];

    [Theory]
    [InlineData(40, 30, 30)]
    [InlineData(40, -30, 30)]
    [InlineData(40, 0, 0)]
    [InlineData(-30, 40, 50)]
    [InlineData(130, 40, 50)]
    public void DistanceToSegment_InsideAndPastEachEnd(double eastFt, double northFt, double expectedFt) =>
        Assert.Equal(expectedFt, FieldMath.DistanceToSegmentFt(new(eastFt, northFt), new(0, 0), new(100, 0)), 1e-9);

    [Fact]
    public void DistanceToSegment_OfZeroLength_IsTheDistanceToItsPoint() =>
        Assert.Equal(50, FieldMath.DistanceToSegmentFt(new(33, 44), new(3, 4), new(3, 4)), 1e-9);

    [Theory]
    [InlineData(30, 40)]
    [InlineData(130, 50)]
    [InlineData(100, 130)]
    public void DistanceToPolyline_IsThatOfItsNearestChord(double eastFt, double northFt) =>
        Assert.Equal(
            Math.Min(
                FieldMath.DistanceToSegmentFt(new(eastFt, northFt), new(0, 0), new(100, 0)),
                FieldMath.DistanceToSegmentFt(new(eastFt, northFt), new(100, 0), new(100, 100))
            ),
            FieldMath.DistanceToPolylineFt(new(eastFt, northFt), [new(0, 0), new(100, 0), new(100, 100)])
        );

    [Fact]
    public void DistanceToPolyline_OfOnePoint_IsRefused()
    {
        Assert.Throws<ArgumentException>(() => FieldMath.DistanceToPolylineFt(new(0, 0), [new(1, 1)]));
        Assert.Throws<ArgumentException>(() => FieldMath.DistanceToPolylineFt(new(0, 0), []));
    }

    [Theory]
    [InlineData(40, 10, 0)]
    [InlineData(90, 60, 1)]
    [InlineData(100, 0, 0)]
    [InlineData(130, -40, 0)]
    public void NearestLeg_IsTheNearest_TheFirstOfEqualOnes(double eastFt, double northFt, int expected) =>
        Assert.Equal(expected, FieldMath.NearestLeg(new(eastFt, northFt), Legs));

    [Fact]
    public void LegsSharingANode_TieExactly_PastIt()
    {
        var first = new FieldPoint(0.1, 0.7);
        var node = new FieldPoint(1234.5678, 987.6543);
        var last = new FieldPoint(2000.3, -41.9);
        var beyond = new FieldPoint(1300.9, 1600.2);

        Assert.Equal(FieldMath.DistanceToSegmentFt(beyond, first, node), FieldMath.DistanceToSegmentFt(beyond, node, last));
    }

    [Fact]
    public void NearestLeg_OfNoLegs_IsRefused() => Assert.Throws<ArgumentException>(() => FieldMath.NearestLeg(new(0, 0), []));

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(-1, 0, -1)]
    [InlineData(0, 1, 0)]
    public void Dot_OfTwoDirections(double east, double north, double expected) =>
        Assert.Equal(expected, FieldMath.Dot(new FieldDirection(east, north), new FieldDirection(1, 0)), 1e-12);

    private static RouteLeg Leg(FieldPoint from, FieldPoint to) => new(1, 0) { Shape = [from, to] };
}

using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Soak;

namespace Yaat.Sim.Tests.Soak;

/// <summary>The final-course frame on real SFO navdata: distance to the threshold, cross-track and the parallel relation.</summary>
public class FinalCourseFrameTests
{
    private static RunwayInfo Sfo(string runway) =>
        NavigationDatabase.Instance.GetRunway("SFO", runway) ?? throw new InvalidOperationException($"SFO {runway} is missing from the test navdata");

    private static LatLon Threshold(RunwayInfo runway) => new(runway.ThresholdLatitude, runway.ThresholdLongitude);

    [Fact]
    public void PointFiveNmOutOn28RCenterline_IsFiveNmToThreshold_OnCenterline()
    {
        RunwayInfo runway = Sfo("28R");
        var frame = FinalCourseFrame.From(runway);
        LatLon point = GeoMath.ProjectPoint(Threshold(runway), runway.TrueHeading.ToReciprocal(), 5.0);

        Assert.Equal(5.0, frame.DistanceToThresholdNm(point), 0.01);
        Assert.Equal(0.0, frame.CrossTrackNm(point), 0.01);
    }

    [Fact]
    public void PointPastThresholdOn28R_HasNegativeDistance()
    {
        RunwayInfo runway = Sfo("28R");
        LatLon point = GeoMath.ProjectPoint(Threshold(runway), runway.TrueHeading, 0.5);

        Assert.True(FinalCourseFrame.From(runway).DistanceToThresholdNm(point) < 0);
    }

    [Fact]
    public void Sfo28LAnd28R_AreParallel_About750FtApart()
    {
        RunwayInfo right = Sfo("28R");
        RunwayInfo left = Sfo("28L");

        RunwayRelation? relation = FinalCourseFrame.Relate(right, left);

        Assert.NotNull(relation);
        Assert.InRange(relation.Value.CenterlineSeparationNm, 0.11, 0.14);
        Assert.True(FinalCourseFrame.From(right).CrossTrackNm(Threshold(left)) < 0, "28L lies left of 28R's landing direction");
    }

    [Fact]
    public void Sfo28RAnd01R_AreNotParallel() => Assert.Null(FinalCourseFrame.Relate(Sfo("28R"), Sfo("01R")));
}

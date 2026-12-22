using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests;

/// <summary>
/// The outline floor a tug move is held to against one neighbour, by the pair's design groups: AC 150/5300-13B Table
/// 5-1's parking position clearance read by the more demanding of the two groups, 10 ft for ADG I and II and 25 ft for
/// ADG III to VI, less the 0.5 ft slack.
/// </summary>
public class GroundOutlineSweepFloorTests
{
    /// <summary>A point on the KSFO field the cases stand at.</summary>
    private static readonly LatLon Field = new(37.6155, -122.3830);

    /// <summary>How far east of the mover the neighbour stands, feet: far enough that the outlines start more than 25 ft apart.</summary>
    private const double AbeamFt = 150.0;

    public GroundOutlineSweepFloorTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(AirplaneDesignGroup.I, AirplaneDesignGroup.I, 10.0)]
    [InlineData(AirplaneDesignGroup.I, AirplaneDesignGroup.II, 10.0)]
    [InlineData(AirplaneDesignGroup.II, AirplaneDesignGroup.II, 10.0)]
    [InlineData(AirplaneDesignGroup.II, AirplaneDesignGroup.III, 25.0)]
    [InlineData(AirplaneDesignGroup.III, AirplaneDesignGroup.III, 25.0)]
    [InlineData(AirplaneDesignGroup.VI, AirplaneDesignGroup.I, 25.0)]
    public void PairWingtipBufferFt_IsTenFeetForAnAdgIOrIIPair_ElseTwentyFive(AirplaneDesignGroup a, AirplaneDesignGroup b, double expectedFt) =>
        Assert.Equal(expectedFt, GroundOutlineSweep.PairWingtipBufferFt(a, b));

    [Theory]
    [InlineData(30.0, 10.0, 9.5)]
    [InlineData(5.0, 10.0, 4.5)]
    [InlineData(0.2, 10.0, 0.5)]
    [InlineData(30.0, 25.0, 24.5)]
    [InlineData(5.0, 25.0, 4.5)]
    public void FloorFt_IsTheLeastOfBufferAndAnchorLessTheSlack_NeverUnderTheSlack(double anchorFt, double bufferFt, double expectedFt) =>
        Assert.Equal(expectedFt, GroundOutlineSweep.FloorFt(anchorFt, bufferFt), 9);

    [Theory]
    [InlineData("C172", AirplaneDesignGroup.I)]
    [InlineData("CRJ7", AirplaneDesignGroup.II)]
    [InlineData("B738", AirplaneDesignGroup.III)]
    public void Of_CarriesTheTypesDesignGroup(string type, AirplaneDesignGroup expected) =>
        Assert.Equal(expected, GroundOutlineSize.Of(AircraftFootprint.FromType(type), towedNoseFirst: false).DesignGroup);

    [Fact]
    public void Sweep_SmallPair_FloorIs9Point5_LargePair_24Point5()
    {
        GroundOutlineSweepResult small = SweepAbeam("C172", "CRJ7");
        GroundOutlineSweepResult large = SweepAbeam("B738", "CRJ7");

        Assert.True(small.StartClearanceFt > 25.0, $"test setup: the C172 starts {small.StartClearanceFt:F1} ft from the CRJ7");
        Assert.True(large.StartClearanceFt > 25.0, $"test setup: the B738 starts {large.StartClearanceFt:F1} ft from the CRJ7");
        Assert.Equal(9.5, small.FloorFt, 9);
        Assert.Equal(24.5, large.FloorFt, 9);
    }

    [Fact]
    public void TowStartFloorFt_ForAC172Pair_Is9Point5()
    {
        var startPose = new PushbackPose(Field, 0.0);
        var neighbourPose = new PushbackPose(Abeam(), 0.0);
        var c172 = AircraftFootprint.FromType("C172");

        double floorFt = GroundOutlineSweep.TowStartFloorFt(new TugRowAnchor(startPose, PushbackLegKind.Push), c172, neighbourPose, c172);

        Assert.Equal(9.5, floorFt, 9);
    }

    [Fact]
    public void Sweep_SmallMoverBesideALargeNeighbour_FloorIs24Point5()
    {
        GroundOutlineSweepResult result = SweepAbeam("C172", "B738");

        Assert.True(result.StartClearanceFt > 25.0, $"test setup: the C172 starts {result.StartClearanceFt:F1} ft from the B738");
        Assert.Equal(24.5, result.FloorFt, 9);
    }

    [Fact]
    public void TowStartFloorFt_SmallMoverBesideALargeNeighbour_Is24Point5()
    {
        var startPose = new PushbackPose(Field, 0.0);
        var neighbourPose = new PushbackPose(Abeam(), 0.0);
        double startFt = SweepAbeam("C172", "B738").StartClearanceFt;

        double floorFt = GroundOutlineSweep.TowStartFloorFt(
            new TugRowAnchor(startPose, PushbackLegKind.Push),
            AircraftFootprint.FromType("C172"),
            neighbourPose,
            AircraftFootprint.FromType("B738")
        );

        Assert.True(startFt > 25.0, $"test setup: the C172 starts {startFt:F1} ft from the B738");
        Assert.Equal(24.5, floorFt, 9);
    }

    /// <summary>
    /// YAAT-3906: a chord that turns the nose can dip under the floor between two ends that both read more than its length
    /// above it, since the outline's far points swing up to reach × turn. A B738 pivoting 40° over a 1 ft chord swings its
    /// nearest point across a C172 placed so that the chord's middle reads 1 ft under the floor while both ends clear it
    /// by more than the chord's length.
    /// </summary>
    [Fact]
    public void Sweep_TurningChord_FindsTheDipBetweenTwoClearEnds()
    {
        const double floorFt = 24.5;
        const double chordFt = 1.0;
        const double halfTurnDeg = 20.0;
        var frame = new GroundOutlineFrame(Field);
        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType("B738"), towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(AircraftFootprint.FromType("C172"), towedNoseFirst: false);
        double ClearanceAt(LatLon neighbourAt, double noseDeg) =>
            GroundOutline.Clearance(
                GroundOutline.At(frame.ToLocal(Field), noseDeg, moverSize),
                GroundOutline.At(frame.ToLocal(neighbourAt), 0.0, neighbourSize)
            );
        LatLon EastBy(double feet) => GeoMath.ProjectPoint(Field, new TrueHeading(90.0), feet / GeoMath.FeetPerNm);

        // The nose heading that brings the mover's outline closest to a neighbour due east, then the distance that puts
        // that closest reading 1 ft under the floor.
        double nearestNoseDeg = Enumerable.Range(0, 720).Select(step => step * 0.5).MinBy(nose => ClearanceAt(EastBy(AbeamFt), nose));
        double lowFt = 0.0;
        double highFt = 400.0;
        for (int i = 0; i < 60; i++)
        {
            double midFt = (lowFt + highFt) / 2.0;
            (lowFt, highFt) = ClearanceAt(EastBy(midFt), nearestNoseDeg) < (floorFt - 1.0) ? (midFt, highFt) : (lowFt, midFt);
        }

        LatLon neighbourAt = EastBy(highFt);
        double startNoseDeg = nearestNoseDeg - halfTurnDeg;
        double endNoseDeg = nearestNoseDeg + halfTurnDeg;
        var farStart = new PushbackPose(GeoMath.ProjectPoint(Field, new TrueHeading(270.0), 500.0 / GeoMath.FeetPerNm), 0.0);
        List<(PushbackPose Pose, double AlongFt)> path =
        [
            (new PushbackPose(Field, startNoseDeg), 0.0),
            (new PushbackPose(Field, endNoseDeg), chordFt),
        ];

        GroundOutlineSweepResult swept = GroundOutlineSweep.PathCrossPoses(
            new PathCrossMover(path, moverSize, PathCrossFloor.Anchored(farStart, null), frame),
            [new PushbackPose(neighbourAt, 0.0)],
            neighbourSize
        );

        Assert.Equal(floorFt, swept.FloorFt, 9);
        Assert.True(ClearanceAt(neighbourAt, nearestNoseDeg) < floorFt, "test setup: the chord's middle is not under the floor");
        Assert.True(
            ClearanceAt(neighbourAt, startNoseDeg) - chordFt > floorFt,
            $"test setup: the start reads {ClearanceAt(neighbourAt, startNoseDeg):F2} ft"
        );
        Assert.True(
            ClearanceAt(neighbourAt, endNoseDeg) - chordFt > floorFt,
            $"test setup: the end reads {ClearanceAt(neighbourAt, endNoseDeg):F2} ft"
        );
        Assert.NotNull(swept.Foul);
        Assert.True(swept.Foul.Value.ClearanceFt < floorFt, $"the foul reads {swept.Foul.Value.ClearanceFt:F2} ft");
    }

    /// <summary>
    /// A sample whose along-distance is not finite is a programming error the chord split cannot halve its way out of: the
    /// sweep throws, naming the sample, rather than splitting forever.
    /// </summary>
    [Fact]
    public void Sweep_NonFiniteAlongFt_Throws()
    {
        var pose = new PushbackPose(Field, 0.0);
        var frame = new GroundOutlineFrame(Field);
        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType("B738"), towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(AircraftFootprint.FromType("CRJ7"), towedNoseFirst: false);
        List<(PushbackPose Pose, double AlongFt)> path = [(pose, 0.0), (pose, double.PositiveInfinity)];

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() =>
            GroundOutlineSweep.PathCrossPoses(
                new PathCrossMover(path, moverSize, PathCrossFloor.Anchored(pose, null), frame),
                [new PushbackPose(Abeam(), 0.0)],
                neighbourSize
            )
        );

        Assert.Contains("sample 1", thrown.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A clearance that cannot be read is fouled inside a split chord as it is at a sample. The chord ends at a sample whose
    /// nose heading is not a number, out of reach of the neighbour so the sweep does not measure it, and every pose the split
    /// lays on the chord turns half of that unreadable turn: the chord must be split and its unreadable points reported.
    /// </summary>
    [Fact]
    public void Sweep_UnreadableClearanceInsideAChord_IsAFoul()
    {
        var frame = new GroundOutlineFrame(Field);
        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType("B738"), towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(AircraftFootprint.FromType("CRJ7"), towedNoseFirst: false);
        var start = new PushbackPose(Field, 0.0);
        List<(PushbackPose Pose, double AlongFt)> path = [(start, 0.0), (new PushbackPose(Field, double.NaN), 10.0)];

        GroundOutlineSweepResult swept = GroundOutlineSweep.PathCrossPoses(
            new PathCrossMover(path, moverSize, PathCrossFloor.Anchored(start, null), frame),
            [new PushbackPose(Abeam(), 0.0)],
            neighbourSize
        );

        Assert.NotNull(swept.Foul);
        Assert.Equal(1, swept.Foul.Value.SampleIndex);
    }

    private static LatLon Abeam() => GeoMath.ProjectPoint(Field, new TrueHeading(90.0), AbeamFt / GeoMath.FeetPerNm);

    private static GroundOutlineSweepResult SweepAbeam(string moverType, string neighbourType)
    {
        var startPose = new PushbackPose(Field, 0.0);
        var frame = new GroundOutlineFrame(Field);
        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType(moverType), towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(AircraftFootprint.FromType(neighbourType), towedNoseFirst: false);
        return GroundOutlineSweep.PathCrossPoses(
            new PathCrossMover([(startPose, 0.0)], moverSize, PathCrossFloor.Anchored(startPose, null), frame),
            [new PushbackPose(Abeam(), 0.0)],
            neighbourSize
        );
    }
}

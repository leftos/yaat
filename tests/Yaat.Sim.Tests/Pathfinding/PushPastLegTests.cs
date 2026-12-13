using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Pathfinding;

/// <summary>
/// The line moves of a <c>PUSHP</c> tow (<see cref="GroundCommandHandler.LegsAlong"/>) over push taxiway edges drawn here
/// from a point on SFO's airfield, pure geometry: a straight run is judged by its chord, so a stretch flies the same legs
/// however it is drawn (one edge or ten, a node jittered 1 ft off the line, a near-duplicate node), a gentle curve splits
/// where its sagitta passes 5 ft, and a leg whose turn leads into and out of it overlap is warned about. The stop lies at
/// the end of the last drawn edge, and the last leg flies that edge's line unless it is a stub shorter than the chord
/// bound, when it flies the nearest longer edge's line before it over the whole walk from the join — the chord to the stop
/// when that line misses the stop or a node between them — or the walk's chord when every edge is a stub.
/// </summary>
public class PushPastLegTests(ITestOutputHelper output)
{
    /// <summary>The taxiway the drawn edges carry.</summary>
    private const string Taxiway = "A";

    /// <summary>The turn radius of the drawing tests, feet: the jet fallback radius (any radius would do).</summary>
    private const double DrawingRadiusFt = 50.0;

    /// <summary>How far a node may lie off the leg line that flies it, feet: the chord tolerance.</summary>
    private const double ChordToleranceFt = 5.0;

    /// <summary>The straight stretch the drawing tests draw several ways, feet, heading north.</summary>
    private const double StretchFt = 300.0;

    /// <summary>The bend after the stretch, degrees, and the stretch after it, feet.</summary>
    private const double AfterBendDeg = 45.0;

    private const double AfterBendFt = 250.0;

    /// <summary>The B744's wheelbase in the FAA database, its routine tow radius, feet.</summary>
    private const double B744WheelbaseFt = 87.9;

    /// <summary>How near two legs' points, lengths and bearings must agree to count as the same leg, feet and degrees.</summary>
    private const double SameLegTolerance = 0.01;

    /// <summary>
    /// The short-run drawing: how far each short run's ends zigzag off the line through them and how far its inner nodes bow
    /// off its own chord, feet, and the bends into and out of the three runs, radians.
    /// </summary>
    private const double ShortRunZigzagFt = 3.0;

    private const double ShortRunBowFt = 4.5;

    private const double JoinBendRad = 0.8;

    /// <summary>
    /// The S-shaped last stretch: its length and how far it bows either side of the line through its ends, feet, and how far
    /// its stop edge turns off that line, degrees.
    /// </summary>
    private const double SCurveFt = 400.0;

    private const double SCurveBowFt = 3.5;

    private const double SCurveStopEdgeDeg = 3.0;

    /// <summary>
    /// The stop-computation test: its stretch north from the join, X's point along it and X's half-width, feet, and the
    /// nose's facing along the stretch, degrees true.
    /// </summary>
    private const double StopTestStretchFt = 600.0;

    private const double StopTestPastFt = 100.0;

    private const double StopTestHalfWidthFt = 40.0;

    private const double StopTestNoseDeg = 180.0;

    /// <summary>A point on SFO's airfield the drawings start at.</summary>
    private static readonly LatLon Start = new(37.6150, -122.3850);

    /// <summary>a: the stretch drawn as ten collinear 30 ft edges flies the same legs as drawn as one edge.</summary>
    [Fact]
    public void Stretch_DrawnAsTenCollinearEdges_FliesTheSameLegsAsOneEdge()
    {
        List<LatLon> ten = [Start, .. Enumerable.Range(1, 10).Select(i => North(i * StretchFt / 10.0))];
        AssertSameLegs(Legs(OneEdgeStretch(), DrawingRadiusFt), Legs(AfterTheBend(ten), DrawingRadiusFt));
    }

    /// <summary>b: the ten-edge stretch with its middle node 1 ft off the line, under the 5 ft chord tolerance.</summary>
    [Fact]
    public void Stretch_WithANodeJittered1FtOffTheLine_FliesTheSameLegsAsOneEdge()
    {
        List<LatLon> ten = [Start, .. Enumerable.Range(1, 10).Select(i => North(i * StretchFt / 10.0))];
        ten[5] = GeoMath.ProjectPoint(ten[5], new TrueHeading(90.0), 1.0 / GeoMath.FeetPerNm);
        AssertSameLegs(Legs(OneEdgeStretch(), DrawingRadiusFt), Legs(AfterTheBend(ten), DrawingRadiusFt));
    }

    /// <summary>c: a near-duplicate node mid-stretch, a 0.5 ft edge on any bearing, leaves the legs as they are.</summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(90.0)]
    [InlineData(180.0)]
    [InlineData(270.0)]
    public void Stretch_WithANearDuplicateNode_FliesTheSameLegsAsOneEdge(double duplicateBearingDeg)
    {
        LatLon middle = North(StretchFt / 2.0);
        LatLon duplicate = GeoMath.ProjectPoint(middle, new TrueHeading(duplicateBearingDeg), 0.5 / GeoMath.FeetPerNm);
        AssertSameLegs(Legs(OneEdgeStretch(), DrawingRadiusFt), Legs(AfterTheBend([Start, middle, duplicate, North(StretchFt)]), DrawingRadiusFt));
    }

    /// <summary>
    /// d, e and two long last runs: a curve drawn as a polyline, after an optional straight lead-in and bend, splits into
    /// legs, and every node lies within 5 ft of each leg whose run holds it: a chord leg's segment from its first node to
    /// its bend node, or the last leg's segment on the line through the edge that holds the stop, from abeam its start node
    /// to the stop. Rows: 8° over 600 ft as ten 60 ft edges (0.8° each) or thirty 20 ft edges; 9.6° over 720 ft as twelve
    /// 60 ft edges, whose last chord run starts 12.6 ft off the stop edge's line; F21's shape, 300 ft straight, a 20° bend,
    /// then 5° over 400 ft as ten 40 ft edges, one chord run starting 15.7 ft off the stop edge's line.
    /// </summary>
    [Theory]
    [InlineData(0.0, 0.0, 10, 600.0, 8.0)]
    [InlineData(0.0, 0.0, 30, 600.0, 8.0)]
    [InlineData(0.0, 0.0, 12, 720.0, 9.6)]
    [InlineData(300.0, 20.0, 10, 400.0, 5.0)]
    public void GentleCurve_SplitsWhereItsSagittaPasses5Ft(double leadInFt, double bendDeg, int edgeCount, double curveFt, double curveTurnDeg)
    {
        List<LatLon> drawn = (leadInFt > 0.0) ? [Start, North(leadInFt)] : [Start];
        double turnDeg = curveTurnDeg / edgeCount;
        for (int i = 0; i < edgeCount; i++)
        {
            drawn.Add(GeoMath.ProjectPoint(drawn[^1], new TrueHeading(bendDeg + (i * turnDeg)), curveFt / edgeCount / GeoMath.FeetPerNm));
        }

        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        Assert.True(legs.Count > 1, "the curve flies as one leg");
        Assert.Equal(1, legs[0].StartNode.Id);
        AssertEveryNodeNearItsLeg(drawn, legs);
    }

    /// <summary>
    /// Three short runs between the join's run and the last, each drawn as ten 9 ft edges bowing 4.5 ft off its own chord,
    /// their ends zigzagging 3 ft either side of the line through them: their end nodes all lie within 5 ft of the chord
    /// across the three, but their inner nodes up to 6 ft off it, so they fly as their own legs and every node lies within
    /// 5 ft of the leg that covers it.
    /// </summary>
    [Fact]
    public void ShortBowedRuns_WhoseInnerNodesLeaveTheMergedChord_FlyAsTheirOwnLegs()
    {
        (double NorthFt, double EastFt)[] ends = [(0.0, 0.0), (90.0, ShortRunZigzagFt), (180.0, -ShortRunZigzagFt), (270.0, 0.0)];
        List<LatLon> drawn = [Offset(-300.0 * Math.Cos(JoinBendRad), 300.0 * Math.Sin(JoinBendRad)), Start];
        for (int run = 0; run < 3; run++)
        {
            double bowFt = (run % 2 == 0) ? ShortRunBowFt : -ShortRunBowFt;
            drawn.AddRange(Bowed(ends[run], ends[run + 1], bowFt, 10));
        }

        drawn.Add(Offset(270.0 + (250.0 * Math.Cos(JoinBendRad)), -250.0 * Math.Sin(JoinBendRad)));
        AssertEveryNodeNearItsLeg(drawn, Legs(drawn, DrawingRadiusFt));
    }

    /// <summary>
    /// An S-shaped last stretch, 400 ft drawn as twenty 20 ft edges bowing 3.5 ft either side of the line through its ends,
    /// then a straight 30 ft edge holding the stop, 3° off that line: the run is cut where its nodes leave the stop edge's
    /// line, so the leg before the last starts at the S's first node, and every node lies within 5 ft of the leg that
    /// covers it.
    /// </summary>
    [Fact]
    public void SShapedLastStretch_EveryNodeLiesWithin5FtOfItsLeg()
    {
        List<LatLon> drawn = [Offset(-300.0 * Math.Cos(JoinBendRad), 300.0 * Math.Sin(JoinBendRad)), Start];
        for (int i = 1; i <= 20; i++)
        {
            double northFt = i * SCurveFt / 20.0;
            drawn.Add(Offset(northFt, SCurveBowFt * Math.Sin(2.0 * Math.PI * northFt / SCurveFt)));
        }

        double stopEdgeRad = SCurveStopEdgeDeg * Math.PI / 180.0;
        drawn.Add(Offset(SCurveFt + (30.0 * Math.Cos(stopEdgeRad)), 30.0 * Math.Sin(stopEdgeRad)));
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        Assert.True(legs.Count > 1, "the stretch flies as one leg");
        Assert.Equal(2, legs[^2].StartNode.Id);
        AssertEveryNodeNearItsLeg(drawn, legs);
    }

    /// <summary>
    /// i: the stop sits at the end of a 0.5 ft near-duplicate drawn as the last edge of the straight stretch, on any
    /// bearing the walk allows (it refuses a turn over 60°): the last leg flies the stretch's line, not the duplicate's own
    /// bearing.
    /// </summary>
    [Theory]
    [InlineData(0.0)]
    [InlineData(50.0)]
    public void StopOnANearDuplicateLastEdge_FliesTheStretchsLine(double duplicateBearingDeg)
    {
        LatLon before = North(StretchFt - 0.5);
        LatLon duplicate = GeoMath.ProjectPoint(before, new TrueHeading(duplicateBearingDeg), 0.5 / GeoMath.FeetPerNm);
        List<LatLon> drawn = [Start, North(StretchFt / 2.0), before, duplicate];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        AssertLastLegFollows(drawn, legs, 0.0);
        Assert.Equal(2, legs[^1].LineNode.Id);
    }

    /// <summary>
    /// j: a 0.4 ft stub 2.5° off the line as the last edge, SFO A's shape (its previous edge on 73.0°, the stub on
    /// 70.5°): the last leg flies the previous edge's line.
    /// </summary>
    [Fact]
    public void StopOnAStubAtABend_FliesThePreviousEdgesLine()
    {
        const double lineDeg = 73.0;
        const double stubDeg = 70.5;
        LatLon bend = GeoMath.ProjectPoint(Start, new TrueHeading(lineDeg), 193.0 / GeoMath.FeetPerNm);
        LatLon stubEnd = GeoMath.ProjectPoint(bend, new TrueHeading(stubDeg), 0.4 / GeoMath.FeetPerNm);
        List<LatLon> drawn = [Start, bend, stubEnd];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        AssertLastLegFollows(drawn, legs, lineDeg);
        Assert.Equal(1, legs[^1].LineNode.Id);
    }

    /// <summary>k: every edge back to the join a stub: the last leg flies the walk's chord from the join to the stop.</summary>
    [Fact]
    public void StopWithEveryEdgeAStub_FliesTheWalksChord()
    {
        List<LatLon> drawn = Path((0.0, 1.2), (40.0, 1.2), (0.0, 1.2), (40.0, 1.2));
        AssertLastLegFollows(drawn, Legs(drawn, DrawingRadiusFt), GeoMath.BearingTo(Start, drawn[^1]));
    }

    /// <summary>
    /// p: a curve of five 4 ft stub edges turning 30° each, its bow splitting it into two straight runs: the last leg
    /// still flies the walk's chord from the join to the stop, not the last run's.
    /// </summary>
    [Fact]
    public void StubsAcrossTwoStraightRuns_FliesTheWalksChord()
    {
        List<LatLon> drawn = Path((0.0, 4.0), (30.0, 4.0), (60.0, 4.0), (90.0, 4.0), (120.0, 4.0));
        AssertLastLegFollows(drawn, Legs(drawn, DrawingRadiusFt), GeoMath.BearingTo(Start, drawn[^1]));
    }

    /// <summary>l: a stop edge exactly the chord bound long, 5 ft, flies its own line.</summary>
    [Fact]
    public void StopEdgeOfTheChordTolerance_FliesItsOwnLine()
    {
        LatLon bend = North(StretchFt);
        List<LatLon> drawn = [Start, bend, GeoMath.ProjectPoint(bend, new TrueHeading(30.0), 5.0 / GeoMath.FeetPerNm)];
        double stopEdgeFt = Walk(drawn)[^1].LengthFt;
        Assert.True(stopEdgeFt >= 5.0, $"the drawn stop edge is {stopEdgeFt:F4} ft, under the bound");
        AssertLastLegFollows(drawn, Legs(drawn, DrawingRadiusFt), 30.0);
    }

    /// <summary>
    /// n: a stub chain drifting off the line after a 6 ft kink — 100 ft north, a 6 ft edge 36.9° off it, four 4 ft edges
    /// north and a 0.5 ft stop edge — where the 6 ft edge's own line misses the stop by 9.9 ft: the last leg flies the
    /// chord from that edge's start node to the stop, starting at that node, and covers every node it passes within 5 ft.
    /// </summary>
    [Fact]
    public void StubChainDriftingOffTheKinksLine_FliesTheChordToTheStop()
    {
        List<LatLon> drawn =
        [
            Start,
            Offset(100.0, 0.0),
            Offset(104.8, 3.6),
            Offset(108.8, 3.6),
            Offset(112.8, 3.6),
            Offset(116.8, 3.6),
            Offset(120.8, 3.6),
            Offset(121.3, 3.6),
        ];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        AssertLastLegFollows(drawn, legs, GeoMath.BearingTo(Offset(100.0, 0.0), drawn[^1]));
        Assert.Equal(2, legs[^1].StartNode.Id);
        Assert.Equal(2, legs[^1].LineNode.Id);
    }

    /// <summary>
    /// o: a single gentle bend — 50 ft on 5.5°, 50 ft on 354.5°, then a 0.5 ft stub on 300° — whose last 5 ft+ edge falls in an
    /// earlier straight run: the last leg flies that edge's 354.5° line, never the stub's 300°.
    /// </summary>
    [Fact]
    public void StopOnAStubOfAnEarlierRun_FliesThatRunsLastEdgesLine()
    {
        List<LatLon> drawn = [Start, Offset(50.0, 4.85), Offset(100.0, 0.0), Offset(100.25, -0.433)];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        AssertLastLegFollows(drawn, legs, GeoMath.BearingTo(drawn[1], drawn[2]));
        Assert.Equal(2, legs[^1].LineNode.Id);
    }

    /// <summary>m: a 4.9 ft stop edge under the chord bound, of a straight stretch, flies the stretch's line.</summary>
    [Fact]
    public void StopOnA4Point9FtStubOfAStraightStretch_FliesTheStretch()
    {
        LatLon bend = North(StretchFt);
        List<LatLon> drawn = [Start, bend, GeoMath.ProjectPoint(bend, new TrueHeading(0.0), 4.9 / GeoMath.FeetPerNm)];
        AssertLastLegFollows(drawn, Legs(drawn, DrawingRadiusFt), 0.0);
    }

    /// <summary>
    /// q: a stub chain after a 6 ft kink off a 300 ft stretch, easing back toward the stretch's line so the whole walk is
    /// one straight run: the kink's line misses the stop, and the last leg flies the chord from the kink's start node,
    /// starting there, never back at the join.
    /// </summary>
    [Fact]
    public void StubChainEasingBackOntoTheStretch_StartsTheLastLegAtTheKink()
    {
        List<LatLon> drawn =
        [
            Start,
            Offset(300.0, 0.0),
            Offset(304.8, 3.6),
            Offset(308.8, 3.0),
            Offset(312.8, 2.2),
            Offset(316.8, 1.2),
            Offset(320.8, 0.2),
            Offset(321.3, 0.1),
        ];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        Assert.Equal(2, legs.Count);
        Assert.Equal(2, legs[^1].StartNode.Id);
    }

    /// <summary>
    /// r: a 300 ft stretch, a 6 ft kink and a 4 ft stub on 50°, four 4 ft stubs on 10° and a 0.5 ft stop edge: the kink's
    /// line misses the stop, and every node from the kink's start node to the stop lies within 5 ft of the chord between
    /// them, so the last leg starts at the kink's start node, though the straight run that holds the kink runs on past it.
    /// </summary>
    [Fact]
    public void ChordWithinTheBoundFromTheKink_StartsTheLastLegAtTheKink()
    {
        List<PushPastLeg> legs = Legs(
            Path((0.0, 300.0), (50.0, 6.0), (50.0, 4.0), (10.0, 4.0), (10.0, 4.0), (10.0, 4.0), (10.0, 4.0), (10.0, 0.5)),
            DrawingRadiusFt
        );
        Assert.Equal(2, legs[^1].StartNode.Id);
    }

    /// <summary>
    /// u: a 5.4 ft stretch, then a 5.55 ft kink doubling back at 124° and stubs north to the stop: the kink's line misses
    /// the stop, the kink's end node lies 5.55 ft behind the chord from the kink's start node to the stop, so the last leg
    /// is not started at the kink by the chord rule, though every node, the join's too, lies within 5 ft of the chord's
    /// line and the whole walk is one straight run: the walk back along that line stops at the kink's start node, never
    /// back at the join.
    /// </summary>
    [Fact]
    public void StubChainBowingOffTheChord_NeverStartsTheLastLegBeforeTheChordEdge()
    {
        List<LatLon> drawn = [Start, Offset(5.4, 0.0), Offset(2.3, 4.6), Offset(6.1, 3.1), Offset(7.3, 0.6), Offset(11.9, 0.5)];
        List<PushPastLeg> legs = Legs(drawn, DrawingRadiusFt);
        Assert.Equal(2, legs[^1].StartNode.Id);
    }

    /// <summary>
    /// s: a 0.5 ft near-duplicate edge turned 50° off a straight stretch (the sharpest turn the walk takes), starting
    /// 0.25 ft before the straight stretch's stop (the stop on it) or 2.25 ft before it (a reference point the search
    /// checks on it, not clear judged along the stretch though clear judged along the stub), run through the stop
    /// computation: the airframe is judged on the stop line's facing, the stretch's, both in the search and at the stop,
    /// so the stop is not short of the straight stretch's by more than 0.5 ft nor past it by more than
    /// <paramref name="pastLimitFt"/> (the stub's sideways step costs a little progress along the stretch), faces along
    /// the stretch and is not refused for facing.
    /// </summary>
    [Theory]
    [InlineData(0.25, 3, 0.5)]
    [InlineData(2.25, 4, 1.0)]
    public void StopOnANearDuplicateTurnedOffTheStretch_FacesAlongTheStretch(double stubBeforeStopFt, int stopNodeId, double pastLimitFt)
    {
        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
        var body = AircraftBody.Of("B738");
        var past = new PushPastPoint("node 0", North(StopTestPastFt), null, StopTestHalfWidthFt, false, null);
        PushPastStop straight = ComputeStop([Start, North(StopTestStretchFt)], body, past);
        LatLon stubStart = GeoMath.ProjectPoint(straight.StopAt, new TrueHeading(StopTestNoseDeg), stubBeforeStopFt / GeoMath.FeetPerNm);
        LatLon duplicate = GeoMath.ProjectPoint(stubStart, new TrueHeading(50.0), 0.5 / GeoMath.FeetPerNm);
        PushPastStop stop = ComputeStop([Start, North(StopTestPastFt), stubStart, duplicate, North(StopTestStretchFt)], body, past);
        TrueHeading stretch = new TrueHeading(StopTestNoseDeg).ToReciprocal();
        double movedFt = GeoMath.AlongTrackDistanceNm(stop.StopAt, straight.StopAt, stretch) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"stop {FeetBetween(Start, stop.StopAt):F2} ft along, {movedFt:F2} ft from the straight stop, "
                + $"on the edge from node {stop.LineNode.Id}, nose {stop.NoseTrueDeg:F2}°"
        );
        Assert.Equal(stopNodeId, stop.LineNode.Id);
        Assert.False(stop.BeyondTaxiwayEnd);
        Assert.True((movedFt >= -0.5) && (movedFt <= pastLimitFt), $"the stop lies {movedFt:F2} ft along the stretch from the straight stretch's");
        double offDeg = GeoMath.AbsBearingDifference(stop.NoseTrueDeg, StopTestNoseDeg);
        Assert.True(offDeg <= GroundCommandHandler.PushPastMaxFacingOffDeg, $"the stop's facing is {offDeg:F1}° off: refused");
        Assert.True(offDeg <= 1.0, $"the stop faces {stop.NoseTrueDeg:F2}°, not the stretch's {StopTestNoseDeg:F2}°");
    }

    /// <summary>
    /// t: the stop's stretch, 250 ft after a 45° bend, drawn as ten 25 ft edges, as they are or with the fifth node of the
    /// stretch jittered 1 ft off its line: the same legs as drawn as one edge.
    /// </summary>
    [Theory]
    [InlineData(0.0, SameLegTolerance)]
    [InlineData(1.0, 0.5)]
    public void StopsStretch_DrawnAsTenEdges_FliesTheSameLegsAsOneEdge(double jitterFt, double toleranceFt)
    {
        List<LatLon> ten = [Start, North(StretchFt), .. Enumerable.Range(1, 10).Select(i => AfterBend(i * AfterBendFt / 10.0))];
        ten[6] = GeoMath.ProjectPoint(ten[6], new TrueHeading(AfterBendDeg + 90.0), jitterFt / GeoMath.FeetPerNm);
        AssertSameLegsWithin(Legs(OneEdgeStretch(), DrawingRadiusFt), Legs(ten, DrawingRadiusFt), toleranceFt);
    }

    /// <summary>
    /// h: two 60° bends 90 ft apart, towed on a B744's routine radius (its 87.9 ft wheelbase): each turn leads
    /// R·tan 30° = 50.75 ft, together 101.5 ft, longer than the 90 ft leg between, which is warned about.
    /// </summary>
    [Fact]
    public void TwoSixtyDegreeBends90FtApart_WarnsTheLeadsIntoAndOutOfTheLegBetweenOverlap()
    {
        var capture = WarningLogCapture.Install();
        List<PushPastLeg> legs = Legs(Path((0.0, 300.0), (60.0, 90.0), (0.0, 300.0)), B744RadiusFt());
        Assert.Equal(3, legs.Count);
        Assert.Equal(B744WheelbaseFt * Math.Tan(30.0 * Math.PI / 180.0), legs[0].LeadFt, SameLegTolerance);
        Assert.Equal(
            ["[Pushback] PUSHP on A: the turn leads into and out of the leg from node 2 (51 + 51 ft) are longer than the leg (90 ft)"],
            capture.Warnings
        );
    }

    /// <summary>h: the same two 60° bends 400 ft apart leave room for both leads: no warning.</summary>
    [Fact]
    public void TwoSixtyDegreeBends400FtApart_DoesNotWarn()
    {
        var capture = WarningLogCapture.Install();
        List<PushPastLeg> legs = Legs(Path((0.0, 300.0), (60.0, 400.0), (0.0, 300.0)), B744RadiusFt());
        Assert.Equal(3, legs.Count);
        Assert.Empty(capture.Warnings);
    }

    /// <summary>h: the stop 40 ft past a 60° bend, shorter than the turn's 50.75 ft lead into the last leg: warned about.</summary>
    [Fact]
    public void StopCloserPastABendThanItsLead_WarnsTheLeadIntoTheLastLegIsLonger()
    {
        var capture = WarningLogCapture.Install();
        List<PushPastLeg> legs = Legs(Path((0.0, 300.0), (60.0, 40.0)), B744RadiusFt());
        Assert.Equal(2, legs.Count);
        Assert.Equal(
            ["[Pushback] PUSHP on A: the turn leads into and out of the leg from node 2 (51 + 0 ft) are longer than the leg (40 ft)"],
            capture.Warnings
        );
    }

    /// <summary>The B744's routine tow radius from the FAA database, feet, checked to be its 87.9 ft wheelbase.</summary>
    private static double B744RadiusFt()
    {
        Yaat.Sim.Testing.TestVnasData.EnsureAircraftDataInitialized();
        double radiusFt = TugKinematics.TurnRadiusFt(AircraftFootprint.FromType("B744"), tight: false);
        Assert.Equal(B744WheelbaseFt, radiusFt, SameLegTolerance);
        return radiusFt;
    }

    /// <summary>The point <paramref name="feet"/> past the bend along the stretch after it.</summary>
    private static LatLon AfterBend(double feet) => GeoMath.ProjectPoint(North(StretchFt), new TrueHeading(AfterBendDeg), feet / GeoMath.FeetPerNm);

    /// <summary>
    /// The stop of a push from the first of <paramref name="points"/>, a layout drawn through them, the tail travelling
    /// toward the last.
    /// </summary>
    private static PushPastStop ComputeStop(List<LatLon> points, AircraftBody body, PushPastPoint past)
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        foreach (PushWalkEdge walked in Walk(points))
        {
            layout.Edges.Add(walked.Edge);
            foreach (GroundNode node in walked.Edge.Nodes)
            {
                layout.Nodes.TryAdd(node.Id, node);
                node.Edges.Add(walked.Edge);
            }
        }

        var line = new PushPastLine(layout, MovementAreaClassification.For(layout), layout.Nodes[1], Taxiway, StopTestNoseDeg);
        return GroundCommandHandler.ComputePushPastStop(line, past, body);
    }

    /// <summary>The stretch as one edge, then the bend and the stretch after it.</summary>
    private static List<LatLon> OneEdgeStretch() => AfterTheBend([Start, North(StretchFt)]);

    /// <summary><paramref name="stretch"/>, then a 45° bend at its end and 250 ft on.</summary>
    private static List<LatLon> AfterTheBend(List<LatLon> stretch) =>
        [.. stretch, GeoMath.ProjectPoint(North(StretchFt), new TrueHeading(AfterBendDeg), AfterBendFt / GeoMath.FeetPerNm)];

    /// <summary>The point <paramref name="feet"/> due north of <see cref="Start"/>.</summary>
    private static LatLon North(double feet) => GeoMath.ProjectPoint(Start, new TrueHeading(0.0), feet / GeoMath.FeetPerNm);

    /// <summary>The point <paramref name="northFt"/> north and <paramref name="eastFt"/> east of <see cref="Start"/>.</summary>
    private static LatLon Offset(double northFt, double eastFt) =>
        GeoMath.ProjectPoint(North(northFt), new TrueHeading(90.0), eastFt / GeoMath.FeetPerNm);

    /// <summary>
    /// The nodes after <paramref name="from"/> through <paramref name="to"/> (north and east of <see cref="Start"/>, feet) of a
    /// run drawn as <paramref name="edgeCount"/> edges bowing <paramref name="bowFt"/> to the right of its chord (facing along
    /// it) at its middle (a parabola; negative bows left).
    /// </summary>
    private static IEnumerable<LatLon> Bowed((double NorthFt, double EastFt) from, (double NorthFt, double EastFt) to, double bowFt, int edgeCount)
    {
        double northFt = to.NorthFt - from.NorthFt;
        double eastFt = to.EastFt - from.EastFt;
        double chordFt = Math.Sqrt((northFt * northFt) + (eastFt * eastFt));
        for (int i = 1; i <= edgeCount; i++)
        {
            double t = (double)i / edgeCount;
            double offFt = 4.0 * bowFt * t * (1.0 - t);
            yield return Offset(from.NorthFt + (t * northFt) - (offFt * eastFt / chordFt), from.EastFt + (t * eastFt) + (offFt * northFt / chordFt));
        }
    }

    /// <summary>
    /// Asserts every node of <paramref name="drawn"/> from the first leg's start node on lies within 5 ft of the segment of
    /// the leg that covers it (<see cref="LegSegment"/>): a leg covers the nodes from its start node to the next leg's.
    /// </summary>
    private static void AssertEveryNodeNearItsLeg(List<LatLon> drawn, List<PushPastLeg> legs)
    {
        for (int i = 0; i < legs.Count; i++)
        {
            bool last = (i == (legs.Count - 1));
            int endId = last ? drawn.Count : legs[i + 1].StartNode.Id;
            (LatLon from, LatLon to) = LegSegment(legs[i], last);
            for (int id = legs[i].StartNode.Id; id <= endId; id++)
            {
                double offFt = GeoMath.DistanceToSegmentFt(drawn[id - 1], from, to);
                Assert.True(offFt <= ChordToleranceFt, $"node {id} lies {offFt:F2} ft off the leg from node {legs[i].StartNode.Id}");
            }
        }
    }

    /// <summary>
    /// Asserts the last leg flies <paramref name="bearingDeg"/> within a degree, and every node it covers lies within 5 ft
    /// of its line, the line through its line node.
    /// </summary>
    private static void AssertLastLegFollows(List<LatLon> drawn, List<PushPastLeg> legs, double bearingDeg)
    {
        PushPastLeg last = legs[^1];
        double offDeg = GeoMath.AbsBearingDifference(last.TravelTrueDeg, bearingDeg);
        Assert.True(offDeg <= 1.0, $"the last leg flies {last.TravelTrueDeg:F2}°, not {bearingDeg:F2}°");
        for (int id = last.StartNode.Id; id <= drawn.Count; id++)
        {
            double offFt = OffLegLineFt(drawn[id - 1], last);
            Assert.True(offFt <= ChordToleranceFt, $"node {id} lies {offFt:F2} ft off the last leg's line");
        }
    }

    /// <summary>The polyline from <see cref="Start"/> through each step in turn: a bearing, degrees true, and a length, feet.</summary>
    private static List<LatLon> Path(params (double BearingDeg, double LengthFt)[] steps)
    {
        List<LatLon> points = [Start];
        foreach ((double bearingDeg, double lengthFt) in steps)
        {
            points.Add(GeoMath.ProjectPoint(points[^1], new TrueHeading(bearingDeg), lengthFt / GeoMath.FeetPerNm));
        }

        return points;
    }

    /// <summary>The legs along <paramref name="points"/>, the stop at the last.</summary>
    private List<PushPastLeg> Legs(List<LatLon> points, double radiusFt)
    {
        List<PushPastLeg> legs = GroundCommandHandler.LegsAlong(Walk(points), points[^1], radiusFt, Taxiway);
        foreach (PushPastLeg leg in legs)
        {
            output.WriteLine($"leg from node {leg.LineNode.Id} along {leg.TravelTrueDeg:F2}°: {leg.LengthFt:F1} ft, lead {leg.LeadFt:F1} ft");
        }

        return legs;
    }

    /// <summary>The walked edges along <paramref name="points"/>, their nodes numbered from 1 in order.</summary>
    private static List<PushWalkEdge> Walk(List<LatLon> points)
    {
        List<GroundNode> nodes =
        [
            .. points.Select(
                (point, i) =>
                    new GroundNode
                    {
                        Id = i + 1,
                        Position = point,
                        Type = GroundNodeType.TaxiwayIntersection,
                    }
            ),
        ];
        List<PushWalkEdge> edges = [];
        double startFt = 0.0;
        for (int i = 1; i < nodes.Count; i++)
        {
            double lengthFt = FeetBetween(points[i - 1], points[i]);
            var edge = new GroundEdge
            {
                Nodes = [nodes[i - 1], nodes[i]],
                TaxiwayName = Taxiway,
                DistanceNm = lengthFt / GeoMath.FeetPerNm,
            };
            edges.Add(new PushWalkEdge(edge, nodes[i - 1], GeoMath.BearingTo(points[i - 1], points[i]), startFt, lengthFt));
            startFt += lengthFt;
        }

        return edges;
    }

    /// <summary>
    /// The segment <paramref name="leg"/> flies: from its line node to its bend node, or on the last leg along its line from
    /// abeam its start node to the stop.
    /// </summary>
    private static (LatLon From, LatLon To) LegSegment(PushPastLeg leg, bool last)
    {
        var travel = new TrueHeading(leg.TravelTrueDeg);
        if (last)
        {
            return (GeoMath.ProjectPoint(leg.StopAt, travel.ToReciprocal(), leg.LengthFt / GeoMath.FeetPerNm), leg.StopAt);
        }

        return (leg.LineNode.Position, GeoMath.ProjectPoint(leg.LineNode.Position, travel, leg.LengthFt / GeoMath.FeetPerNm));
    }

    private static void AssertSameLegs(List<PushPastLeg> expected, List<PushPastLeg> actual) =>
        AssertSameLegsWithin(expected, actual, SameLegTolerance);

    /// <summary>
    /// Asserts the legs fly alike within <paramref name="toleranceFt"/>: the same start nodes, lines, lengths, leads and
    /// stops, a line node anywhere on the expected leg's line.
    /// </summary>
    private static void AssertSameLegsWithin(List<PushPastLeg> expected, List<PushPastLeg> actual, double toleranceFt)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach ((PushPastLeg want, PushPastLeg got) in expected.Zip(actual))
        {
            double lineFt = OffLegLineFt(got.LineNode.Position, want);
            Assert.True(
                FeetBetween(want.StartNode.Position, got.StartNode.Position) <= toleranceFt,
                $"leg from node {got.StartNode.Id} starts elsewhere"
            );
            Assert.True(lineFt <= toleranceFt, $"leg from node {got.StartNode.Id} runs {lineFt:F2} ft off the line");
            Assert.Equal(want.TravelTrueDeg, got.TravelTrueDeg, SameLegTolerance);
            Assert.Equal(want.LengthFt, got.LengthFt, toleranceFt);
            Assert.Equal(want.LeadFt, got.LeadFt, toleranceFt);
            Assert.True(FeetBetween(want.StopAt, got.StopAt) <= toleranceFt, $"leg from node {got.StartNode.Id} stops elsewhere");
        }
    }

    /// <summary>A point's distance from the line <paramref name="leg"/> flies, through its line node, feet.</summary>
    private static double OffLegLineFt(LatLon point, PushPastLeg leg) =>
        Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, leg.LineNode.Position, new TrueHeading(leg.TravelTrueDeg))) * GeoMath.FeetPerNm;

    private static double FeetBetween(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
}

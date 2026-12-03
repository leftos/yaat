using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pathfinding;

/// <summary>
/// How a <c>PUSHP</c> resolves X and its stop on the real SFO layout: the clearance is max(H(X), the fillet tangent) + 5 ft
/// whichever term is larger, held by the nose and both wingtips; the side bands of consult ruling 1; a spot X on the push
/// taxiway, a gate X through its lead-in junction, and the projection fallback with its RPO note; and the refusal when the
/// push taxiway ends before the stop.
/// </summary>
public class PushPastStopTests(ITestOutputHelper output)
{
    private const string Narrowbody = "B738";

    /// <summary>The push taxiway of the oblique-junction tests.</summary>
    private const string ObliqueTaxiway = "F";

    /// <summary>The taxiway X of the oblique-junction tests, meeting F at about 21°.</summary>
    private const string ObliqueX = "F1";

    /// <summary>F's bearing from the F/F1 junction toward the east-southeast, the side the tail travels, degrees true.</summary>
    private const double ObliqueTravelDeg = 117.9;

    /// <summary>A's bearing from the A/Q junction toward the west-southwest, the side the tail travels, degrees true.</summary>
    private const double AqTailSideBearingDeg = 253.0;

    /// <summary>A's bearing from the A/Q junction toward the east-northeast, degrees true.</summary>
    private const double AqNoseSideBearingDeg = 70.5;

    /// <summary>The A/RAMP fillet's tangent node on A's west-southwest side of the A/Q junction lies 31.0 + 28.0 ft from it, feet.</summary>
    private const double AqTailSideFilletTangentFt = 59.0;

    private static readonly AircraftBody NarrowbodyBody = AircraftBody.Of(Narrowbody);

    private static readonly double NoseOffsetFt = NarrowbodyBody.LengthFt / 2.0;

    [Fact]
    public void Clearance_HalfTofaLargerThanTheFillet_GovernsAtAG()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        (double halfTofaFt, double tangentFt) = GTerms(layout);
        output.WriteLine($"H(G) {halfTofaFt:F1} ft, A/G fillet tangent {tangentFt:F1} ft");
        Assert.True(halfTofaFt > tangentFt, $"H(G) {halfTofaFt:F1} is not the larger term against {tangentFt:F1}");
        Assert.Equal(halfTofaFt + 5.0, GroundCommandHandler.PushPastClearanceFt(halfTofaFt, tangentFt), 6);
    }

    /// <summary>
    /// The fillet governs where a junction's fillet tangent on the push side is longer than X's half object-free area:
    /// the first such SFO junction (push taxiway, X and node in name and id order) gets a clearance of tangent + 5 ft
    /// through <see cref="GroundCommandHandler.ComputePushPastStop(PushPastLine, PushPastPoint, AircraftBody)"/>.
    /// </summary>
    [Fact]
    public void Clearance_FilletLargerThanHalfTofa_GovernsAtARealJunction()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        var classification = MovementAreaClassification.For(layout);
        PushPastStop? governed = FilletGovernedStops(layout, classification).FirstOrDefault();
        PushPastStop stop = Assert.IsType<PushPastStop>(governed, exactMatch: false);
        output.WriteLine(
            $"{stop.Line.Taxiway}/{stop.Past.Label} node {stop.Line.Join.Id}: H {stop.Past.HalfWidthFt:F1} ft, fillet {stop.FilletTangentFt:F1} ft"
        );
        Assert.True(stop.FilletTangentFt > stop.Past.HalfWidthFt);
        Assert.Equal(stop.FilletTangentFt + 5.0, stop.ClearanceFt, 6);
    }

    /// <summary>
    /// SFO's F/F1 junction (node 278) meets at about 21°, F running straight for some 800 ft on either side: pushed from the
    /// F node west-northwest of it past F1 along F, the stop holds the perpendicular distance from F1's centreline of the
    /// nearest of the nose and both wingtips at the clearance, which puts it well further along F than the clearance itself.
    /// </summary>
    [Fact]
    public void ObliqueJunction_FF1_HoldsThePerpendicularClearance()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        (GroundNode junction, PushPastLine line, double travelDeg) = ObliquePush(layout);
        double xDeg = EdgeBearings(junction, ObliqueX).MinBy(x => AcuteDeg(travelDeg, x));
        PushPastPoint past =
            GroundCommandHandler.ResolvePastPoint(line, Parse($"PUSHP {ObliqueTaxiway} {ObliqueX} W"), out _)
            ?? throw new InvalidOperationException(ObliqueX);
        PushPastStop stop = GroundCommandHandler.ComputePushPastStop(line, past, NarrowbodyBody);
        LatLon nose = GeoMath.ProjectPoint(stop.StopAt, new TrueHeading(stop.NoseTrueDeg), NoseOffsetFt / GeoMath.FeetPerNm);
        double perpFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(nose, junction.Position, new TrueHeading(xDeg))) * GeoMath.FeetPerNm;
        double nearestFt = AircraftBody
            .LeadingParts.Select(part => NarrowbodyBody.PointOf(part, stop.StopAt, stop.NoseTrueDeg))
            .Min(point => Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, junction.Position, new TrueHeading(xDeg))) * GeoMath.FeetPerNm);
        double straightFt = GeoMath.DistanceNm(nose, junction.Position) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"F/F1 node {junction.Id}, theta {AcuteDeg(travelDeg, xDeg):F0}°: clearance {stop.ClearanceFt:F1} ft, "
                + $"fillet {stop.FilletTangentFt:F1} ft, nose {perpFt:F1} ft square off F1, nearest part {nearestFt:F1} ft, "
                + $"{straightFt:F0} ft from the junction"
        );
        Assert.Equal(junction.Id, past.Node?.Id);
        Assert.True(perpFt >= stop.ClearanceFt, $"the nose is {perpFt:F1} ft square off F1, inside the {stop.ClearanceFt:F1} ft clearance");
        bool firstClear = (nearestFt <= stop.ClearanceFt + 3.0) || (straightFt <= stop.FilletTangentFt + 3.0);
        Assert.True(
            firstClear,
            $"the nearest of the nose and wingtips ran on past both the clearance and the {stop.FilletTangentFt:F1} ft fillet tangent"
        );
        Assert.True(straightFt > perpFt + 10.0, $"the nose is {straightFt:F0} ft from the junction for {perpFt:F0} ft square off F1: not oblique");
    }

    /// <summary>
    /// At SFO's F/F1 junction (node 278) F meets F1 at about 21°, under the angle (about 42° for a B738, 48° for an A388)
    /// below which the near wingtip lies nearer F1's clearance line than the nose: pushed from the F node west-northwest of
    /// the junction past F1 along F, which runs straight through the stop, both wingtips stop at least the clearance from
    /// F1's clearance line.
    /// </summary>
    [Theory]
    [InlineData("B738")]
    [InlineData("A388")]
    public void ObliqueJunction_FF1_BothWingtipsHoldTheClearance(string aircraftType)
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        (GroundNode junction, PushPastLine line, double travelDeg) = ObliquePush(layout);
        string command = $"PUSHP {ObliqueTaxiway} {ObliqueX} W";
        PushPastResolution resolved = GroundCommandHandler.ResolvePushPast(layout, Parse(command), line.Join.Position, aircraftType);
        PushPastStop stop = resolved.Stop ?? throw new InvalidOperationException($"refused: {resolved.Refusal}");
        Assert.Equal(line.Join.Id, stop.Line.Join.Id);
        Assert.Equal(junction.Id, stop.Past.Node?.Id);
        double xDeg = EdgeBearings(junction, ObliqueX).MinBy(x => AcuteDeg(travelDeg, x));
        var body = AircraftBody.Of(aircraftType);
        double nearWingtipFt = new[] { AircraftBodyPart.LeftWingtip, AircraftBodyPart.RightWingtip }
            .Select(part => body.PointOf(part, stop.StopAt, stop.NoseTrueDeg))
            .Min(tip => Math.Abs(GeoMath.SignedCrossTrackDistanceNm(tip, junction.Position, new TrueHeading(xDeg))) * GeoMath.FeetPerNm);
        double offLineDeg = GeoMath.AbsBearingDifference(new TrueHeading(stop.NoseTrueDeg).ToReciprocal().Degrees, travelDeg);
        output.WriteLine(
            $"{aircraftType} from node {line.Join.Id} past F1 at node {junction.Id}, theta {AcuteDeg(travelDeg, xDeg):F0}°: "
                + $"clearance {stop.ClearanceFt:F1} ft, near wingtip {nearWingtipFt:F1} ft square off F1, stop edge {offLineDeg:F1}° off the join's"
        );
        Assert.True(offLineDeg < 1.0, $"the stop edge turns {offLineDeg:F1}° from the join's: a bend between join and stop");
        Assert.True(nearWingtipFt >= stop.ClearanceFt, $"the near wingtip is {nearWingtipFt:F1} ft square off F1, inside {stop.ClearanceFt:F1} ft");
    }

    /// <summary>
    /// The A/Q junction (node 40) carries four fillets, two cornering there on A's west-southwest side: the A/Q fillet,
    /// whose tangent node lies 31.0 ft along A, and the A/RAMP fillet, whose tangent node lies 31.0 + 28.0 ft along A.
    /// Another fillet's node splits Q there, so neither arc names the junction as its corner by shape; both name it as
    /// their origin. The fillet tangent is the longer, 59.0 ft.
    /// </summary>
    [Fact]
    public void FilletTangent_AtTheAqJunction_TakesTheLongestFilletCorneringThere()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        GroundNode junction = AqJunction(layout);
        double travelDeg = BearingAlong(junction, AqEdge(junction, AqTailSideBearingDeg));
        double tangentFt = GroundCommandHandler.FilletTangentFt(junction, "A", travelDeg);
        output.WriteLine($"node {junction.Id}, tail travelling {travelDeg:F1}°: fillet tangent {tangentFt:F1} ft");
        Assert.Equal(AqTailSideFilletTangentFt, tangentFt, 1.0);
    }

    /// <summary>
    /// The A/Q fillets name node 40 as their corner on a layout read back through the layout serializer (a recording
    /// archive or a checkpoint), as on the parsed one: the fillet tangent there is still the A/RAMP fillet's 59.0 ft.
    /// </summary>
    [Fact]
    public void FilletTangent_AtTheAqJunction_SurvivesTheLayoutSerializer()
    {
        if (Sfo() is not { } parsed)
        {
            return;
        }

        using var json = new MemoryStream(GroundLayoutSerializer.Serialize(parsed));
        AirportGroundLayout layout = GroundLayoutSerializer.Deserialize(json, "SFO");
        GroundNode junction = AqJunction(layout);
        double travelDeg = BearingAlong(junction, AqEdge(junction, AqTailSideBearingDeg));
        double tangentFt = GroundCommandHandler.FilletTangentFt(junction, "A", travelDeg);
        output.WriteLine($"read back: node {junction.Id}, tail travelling {travelDeg:F1}°: fillet tangent {tangentFt:F1} ft");
        Assert.Equal(AqTailSideFilletTangentFt, tangentFt, 1.0);
    }

    /// <summary>
    /// The A/Q fillets name node 40 as their corner on a layout cloned by <see cref="LayoutCloner"/>, as on the parsed one:
    /// the fillet tangent there is still the A/RAMP fillet's 59.0 ft.
    /// </summary>
    [Fact]
    public void FilletTangent_AtTheAqJunction_SurvivesTheLayoutCloner()
    {
        if (Sfo() is not { } parsed)
        {
            return;
        }

        AirportGroundLayout layout = LayoutCloner.DeepClone(parsed);
        GroundNode junction = AqJunction(layout);
        double travelDeg = BearingAlong(junction, AqEdge(junction, AqTailSideBearingDeg));
        double tangentFt = GroundCommandHandler.FilletTangentFt(junction, "A", travelDeg);
        output.WriteLine($"cloned: node {junction.Id}, tail travelling {travelDeg:F1}°: fillet tangent {tangentFt:F1} ft");
        Assert.Equal(AqTailSideFilletTangentFt, tangentFt, 1.0);
    }

    /// <summary>
    /// A ends at its junction with T9 (node 33), where T9 runs on square across it: from gate G10, whose join is that
    /// node, a push south along A past T9 would have to leave A to clear T9.
    /// </summary>
    [Fact]
    public void PushPastTheEndOfTheTaxiway_IsRefused()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        PushPastResolution resolved = GroundCommandHandler.ResolvePushPast(layout, Parse("PUSHP A T9 N"), Stand(layout, "G10").Position, Narrowbody);
        output.WriteLine($"PUSHP A T9 N off G10: \"{resolved.Refusal}\"");
        Assert.Null(resolved.Stop);
        Assert.Equal("Unable, A ends before we clear T9", resolved.Refusal);
    }

    /// <summary>At the A/Q junction (node 40), a node X takes the same clearance line as the taxiway X: Q's edge nearest A's line.</summary>
    [Fact]
    public void NodeXAtABentJunction_TakesTheSameLineAsTheTaxiway()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        GroundNode junction = AqJunction(layout);
        double noseDeg = BearingAlong(junction, AqEdge(junction, AqNoseSideBearingDeg));
        var line = new PushPastLine(layout, MovementAreaClassification.For(layout), junction, "A", noseDeg);
        PushPastPoint byTaxiway =
            GroundCommandHandler.ResolvePastPoint(line, Parse("PUSHP A Q N"), out _) ?? throw new InvalidOperationException("Q");
        PushPastPoint byNode =
            GroundCommandHandler.ResolvePastPoint(line, Parse($"PUSHP A #{junction.Id} N"), out _) ?? throw new InvalidOperationException("node");
        output.WriteLine($"Q: {byTaxiway.LineTrueDeg:F1}°, node {junction.Id}: {byNode.LineTrueDeg:F1}°");
        Assert.Equal(junction.Id, byTaxiway.Node?.Id);
        Assert.Equal(Assert.NotNull(byTaxiway.LineTrueDeg), Assert.NotNull(byNode.LineTrueDeg), 6);
    }

    /// <summary>
    /// A bends 15-30° at a bare node: a push past that node from the A node just before the bend walks A's edges round
    /// the bend, so the stop lies on A's centreline beyond it, the line the tug flies runs through the bent edge, and the
    /// bare node's H is A's taxiway wingtip clearance, square across A.
    /// </summary>
    [Fact]
    public void BentTaxiway_StopIsWalkedOntoTheCentrelinePastTheBend()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        (GroundNode bend, GroundNode before, GroundNode after) = BareBendOnA(layout);
        double travelDeg = GeoMath.BearingTo(before.Position, bend.Position);
        var line = new PushPastLine(layout, MovementAreaClassification.For(layout), before, "A", new TrueHeading(travelDeg).ToReciprocal().Degrees);
        PushPastPoint past =
            GroundCommandHandler.ResolvePastPoint(line, Parse($"PUSHP A #{bend.Id} N"), out _) ?? throw new InvalidOperationException("node");
        PushPastStop stop = GroundCommandHandler.ComputePushPastStop(line, past, NarrowbodyBody);
        double offCentrelineFt = layout
            .GetNodesOnTaxiway("A")
            .SelectMany(n => n.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway("A")))
            .Min(e => GeoMath.DistanceToSegmentFt(stop.StopAt, e.Nodes[0].Position, e.Nodes[1].Position));
        double offStraightFt =
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(stop.StopAt, before.Position, new TrueHeading(travelDeg))) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"bend node {bend.Id} ({before.Id} -> {after.Id}): stop {offCentrelineFt:F1} ft off A, {offStraightFt:F1} ft off the straight"
        );
        Assert.True(offCentrelineFt <= 5.0, $"the stop lies {offCentrelineFt:F1} ft off A's centreline");
        Assert.True(offStraightFt > 5.0, "the stop never reached past the bend");
        Assert.Equal(bend.Id, stop.LineNode.Id);
        Assert.True(GeoMath.AbsBearingDifference(stop.NoseTrueDeg, GeoMath.BearingTo(after.Position, bend.Position)) < 1.0);
        Assert.Equal(AirplaneDesignGroups.TaxiwayWingtipClearanceFt(line.Group), past.HalfWidthFt);
        Assert.Null(past.LineTrueDeg);
    }

    /// <summary>Node 74's kind of node: A/G junction with a RAMP edge; it is treated as the wider pavement, G's half TOFA, along G.</summary>
    [Fact]
    public void NodeXWithOtherEdges_TakesTheWidestPavement()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        PushPastLine line = LineThrough(layout, Stand(layout, "C11").Position, "A");
        GroundNode junction =
            layout.FindStraightIntersectionNodes("A", "G").MinBy(n => GeoMath.DistanceNm(n.Position, line.Join.Position))
            ?? throw new InvalidOperationException("no A/G junction");
        PushPastPoint past =
            GroundCommandHandler.ResolvePastPoint(line, Parse($"PUSHP A #{junction.Id} N"), out _) ?? throw new InvalidOperationException("node");
        double halfTofaG = AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(AirplaneDesignGroups.ForTaxiway(layout, line.Classification, "G"));
        double expectedFt = Math.Max(halfTofaG, AirplaneDesignGroups.TaxilaneObjectFreeHalfWidthFt(line.Group));
        Assert.Equal(expectedFt, past.HalfWidthFt);
        Assert.Equal(junction.Id, past.Node?.Id);
        double gDeg = EdgeBearings(junction, "G").First();
        Assert.True(AcuteDeg(Assert.NotNull(past.LineTrueDeg), gDeg) < 1.0);
    }

    /// <summary>
    /// Which consecutive straight runs a PUSHP tow flies as one leg, on node positions laid out run after run from a point
    /// at SFO, each run turning the same angle from the one before: three 40 ft runs turning 3° keep every node within 5 ft
    /// of their chord and fly as one; turning 10°, the third would carry the second run's nodes 6.9 ft off the chord, so a
    /// new leg starts there; turning 30°, none merge (10.4 ft off); a run of 100 ft or more is never merged.
    /// </summary>
    [Theory]
    [InlineData(new[] { 40.0, 40.0, 40.0 }, 3.0, "0-2")]
    [InlineData(new[] { 40.0, 40.0, 40.0 }, 10.0, "0-1 2-2")]
    [InlineData(new[] { 40.0, 40.0, 40.0 }, 30.0, "0-0 1-1 2-2")]
    [InlineData(new[] { 40.0, 120.0, 40.0 }, 3.0, "0-0 1-1 2-2")]
    public void MergeShortRuns_MergesWhileEveryNodeHoldsTheChord(double[] lengthsFt, double turnDeg, string expected)
    {
        List<IReadOnlyList<LatLon>> runs = [];
        LatLon at = Stand(Sfo() ?? throw new InvalidOperationException("no SFO layout"), "C11").Position;
        for (int i = 0; i < lengthsFt.Length; i++)
        {
            LatLon next = GeoMath.ProjectPoint(at, new TrueHeading(i * turnDeg), lengthsFt[i] / GeoMath.FeetPerNm);
            runs.Add([at, next]);
            at = next;
        }

        string legs = string.Join(" ", GroundCommandHandler.MergeShortRuns(runs).Select(leg => $"{leg.First}-{leg.Last}"));
        Assert.Equal(expected, legs);
    }

    [Theory]
    [InlineData(153.0, nameof(PushPastSide.Behind))]
    [InlineData(0.0, nameof(PushPastSide.Behind))]
    [InlineData(-60.0, nameof(PushPastSide.JoinPastPoint))]
    [InlineData(-126.5, nameof(PushPastSide.NoseSide))]
    [InlineData(-153.0, nameof(PushPastSide.NoseSide))]
    public void Side_BandsAroundTheJoin(double alongFt, string expected) =>
        Assert.Equal(Enum.Parse<PushPastSide>(expected), GroundCommandHandler.ClassifyPushPastSide(alongFt, clearanceFt: 126.5));

    [Fact]
    public void GateX_IsItsLeadInJunctionWithThePushTaxiway()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        GroundNode c11 = Stand(layout, "C11");
        GroundNode c10 = Stand(layout, "C10");
        PushPastResolution resolved = GroundCommandHandler.ResolvePushPast(layout, Parse("PUSHP A @C10 N"), c11.Position, Narrowbody);
        PushPastStop stop = Assert.IsType<PushPastStop>(resolved.Stop, exactMatch: false);
        GroundNode leadIn = Assert.NotNull(TugPlanBuilder.LeadInJunction("test", c10, "A")).Node;
        output.WriteLine($"@C10: X node {stop.Past.Node?.Id} ({stop.AlongFt:F0} ft from join {stop.Line.Join.Id}), lead-in {leadIn.Id}");
        Assert.Equal(leadIn.Id, stop.Past.Node?.Id);
        Assert.False(stop.Past.Projected);
        Assert.Equal(AirplaneDesignGroups.TaxilaneObjectFreeHalfWidthFt(stop.Line.Group), stop.Past.HalfWidthFt);
        Assert.Equal("gate C10", stop.Past.Label);
        double lineDeg = Assert.NotNull(stop.Past.LineTrueDeg);
        Assert.Contains(
            leadIn.Edges.OfType<GroundEdge>().Where(e => !e.MatchesTaxiway("A")),
            e => GeoMath.AbsBearingDifference(GeoMath.BearingTo(leadIn.Position, e.OtherNode(leadIn).Position), lineDeg) < 1.0
        );
    }

    /// <summary>
    /// Every SFO spot sits on a taxiway or taxilane centreline, none on a ramp lead-in of its own: spot 22 sits on A, so
    /// its point on A is the spot itself, at half the taxilane object-free area of A's group.
    /// </summary>
    [Fact]
    public void SpotX_OnThePushTaxiway_IsTheSpotItself()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        GroundNode spot = layout.FindSpotNodeByName("22") ?? throw new InvalidOperationException("SFO has no spot 22");
        PushPastLine line = LineThrough(layout, spot.Position, "A");
        PushPastPoint past =
            GroundCommandHandler.ResolvePastPoint(line, Parse("PUSHP A $22 N"), out _) ?? throw new InvalidOperationException("X did not resolve");
        output.WriteLine($"$22: X node {past.Node?.Id}, spot node {spot.Id}");
        Assert.Equal(spot.Id, past.Node?.Id);
        Assert.False(past.Projected);
        Assert.Equal(AirplaneDesignGroups.TaxilaneObjectFreeHalfWidthFt(line.Group), past.HalfWidthFt);
        Assert.Equal("spot 22", past.Label);
        Assert.Null(past.LineTrueDeg);
    }

    [Fact]
    public void GateFarFromThePushTaxiway_FallsBackToTheProjection_WithItsNote()
    {
        if (Sfo() is not { } layout)
        {
            return;
        }

        GroundNode f3 = Stand(layout, "F3");
        PushPastLine line = LineThrough(layout, f3.Position, "A");
        PushPastPoint past =
            GroundCommandHandler.ResolvePastPoint(line, Parse("PUSHP A @F3 N"), out _) ?? throw new InvalidOperationException("X did not resolve");
        Assert.True(past.Projected);
        Assert.Null(past.Node);
        Assert.Null(past.LineTrueDeg);
        Assert.True(
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(past.Point, line.Join.Position, new TrueHeading(line.NoseTrueDeg))) * GeoMath.FeetPerNm < 1.0
        );

        PushPastStop stop = GroundCommandHandler.ComputePushPastStop(line, past, NarrowbodyBody);
        string note = GroundCommandHandler.PushPastNote(stop, new PushbackPose(stop.StopAt, stop.NoseTrueDeg));
        output.WriteLine($"@F3: projected {stop.AlongFt:F0} ft from join {line.Join.Id}; note {note}");
        Assert.EndsWith("(past point projected onto A)", note);
        Assert.StartsWith("(nose ", note);
    }

    private static AirportGroundLayout? Sfo() => new TestAirportGroundData().GetLayout("SFO");

    private static GroundNode Stand(AirportGroundLayout layout, string name) =>
        layout.FindParkingByName(name) ?? throw new InvalidOperationException($"SFO has no stand {name}");

    private static PushbackPastCommand Parse(string text) => Assert.IsType<PushbackPastCommand>(CommandParser.Parse(text).Value);

    /// <summary>A's line through its exit nearest <paramref name="from"/>, nose along A nearest north.</summary>
    private static PushPastLine LineThrough(AirportGroundLayout layout, LatLon from, string taxiway)
    {
        GroundNode join = layout.FindExitByTaxiway(from, taxiway) ?? throw new InvalidOperationException($"no {taxiway} exit");
        double noseDeg = AirportGroundLayout.GetEdgeBearingForTaxiway(join, taxiway, 0.0) ?? throw new InvalidOperationException("no edge");
        return new PushPastLine(layout, MovementAreaClassification.For(layout), join, taxiway, noseDeg);
    }

    /// <summary>H(G) and the A/G fillet tangent south of the junction nearest C11's join, feet.</summary>
    private static (double HalfTofaFt, double TangentFt) GTerms(AirportGroundLayout layout)
    {
        PushPastLine line = LineThrough(layout, Stand(layout, "C11").Position, "A");
        GroundNode junction =
            layout.FindStraightIntersectionNodes("A", "G").MinBy(n => GeoMath.DistanceNm(n.Position, line.Join.Position))
            ?? throw new InvalidOperationException("no A/G junction");
        double halfTofaFt = AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(AirplaneDesignGroups.ForTaxiway(layout, line.Classification, "G"));
        return (halfTofaFt, GroundCommandHandler.FilletTangentFt(junction, "A", line.TravelTrueDeg));
    }

    /// <summary>SFO's A/Q junction where they meet at about 45° (node 40), found as the oblique test finds it.</summary>
    private static GroundNode AqJunction(AirportGroundLayout layout) =>
        layout
            .FindStraightIntersectionNodes("A", "Q")
            .Where(n => EdgeBearings(n, "Q").Any(q => EdgeBearings(n, "A").Any(a => AcuteDeg(a, q) < 60.0)))
            .OrderBy(n => n.Id)
            .First();

    /// <summary>The A edge at <paramref name="junction"/> whose bearing from it lies nearest <paramref name="bearingDeg"/>.</summary>
    private static GroundEdge AqEdge(GroundNode junction, double bearingDeg) => EdgeToward(junction, "A", bearingDeg);

    /// <summary>
    /// The <paramref name="taxiway"/> edge at <paramref name="node"/> whose bearing from it lies nearest
    /// <paramref name="bearingDeg"/>.
    /// </summary>
    private static GroundEdge EdgeToward(GroundNode node, string taxiway, double bearingDeg) =>
        node.Edges.OfType<GroundEdge>()
            .Where(e => e.MatchesTaxiway(taxiway))
            .MinBy(e => GeoMath.AbsBearingDifference(BearingAlong(node, e), bearingDeg))
        ?? throw new InvalidOperationException($"no {taxiway} edge");

    /// <summary>
    /// SFO's F/F1 junction where they meet at about 21° (node 278), the push along F from the F node west-northwest of it,
    /// and the tail-travel bearing east-southeast along F.
    /// </summary>
    private static (GroundNode Junction, PushPastLine Line, double TravelDeg) ObliquePush(AirportGroundLayout layout)
    {
        GroundNode junction = layout
            .FindStraightIntersectionNodes(ObliqueTaxiway, ObliqueX)
            .Where(n => EdgeBearings(n, ObliqueX).Any(x => EdgeBearings(n, ObliqueTaxiway).Any(f => AcuteDeg(f, x) < 30.0)))
            .OrderBy(n => n.Id)
            .First();
        double travelDeg = BearingAlong(junction, EdgeToward(junction, ObliqueTaxiway, ObliqueTravelDeg));
        GroundNode join = EdgeToward(junction, ObliqueTaxiway, travelDeg + 180.0).OtherNode(junction);
        var line = new PushPastLine(
            layout,
            MovementAreaClassification.For(layout),
            join,
            ObliqueTaxiway,
            new TrueHeading(travelDeg).ToReciprocal().Degrees
        );
        return (junction, line, travelDeg);
    }

    private static double BearingAlong(GroundNode from, GroundEdge edge) => GeoMath.BearingTo(from.Position, edge.OtherNode(from).Position);

    private static IEnumerable<double> EdgeBearings(GroundNode node, string taxiway) =>
        node
            .Edges.OfType<GroundEdge>()
            .Where(e => e.MatchesTaxiway(taxiway))
            .Select(e => GeoMath.BearingTo(node.Position, e.OtherNode(node).Position));

    private static double AcuteDeg(double a, double b)
    {
        double d = GeoMath.AbsBearingDifference(a, b);
        return Math.Min(d, 180.0 - d);
    }

    /// <summary>A bare node on A (straight A edges only) where A bends 15-30°, the edge past it at least 150 ft long.</summary>
    private static (GroundNode Bend, GroundNode Before, GroundNode After) BareBendOnA(AirportGroundLayout layout) =>
        layout
            .GetNodesOnTaxiway("A")
            .Where(n => (n.Edges.Count == 2) && n.Edges.All(e => (e is GroundEdge) && e.MatchesTaxiway("A")))
            .SelectMany(n =>
                n.Edges.Select(e => (Bend: n, Before: n.Edges.First(o => o != e).OtherNode(n), After: e.OtherNode(n), AfterNm: e.DistanceNm))
            )
            .Where(c => c.AfterNm * GeoMath.FeetPerNm >= 150.0)
            .Where(c =>
            {
                double turnDeg = GeoMath.AbsBearingDifference(
                    GeoMath.BearingTo(c.Before.Position, c.Bend.Position),
                    GeoMath.BearingTo(c.Bend.Position, c.After.Position)
                );
                return (turnDeg >= 15.0) && (turnDeg <= 30.0);
            })
            .OrderBy(c => c.Bend.Id)
            .Select(c => (c.Bend, c.Before, c.After))
            .First();

    /// <summary>
    /// Every stop at an SFO movement-area junction, from the junction itself in each direction along the push taxiway,
    /// whose fillet governs.
    /// </summary>
    private static IEnumerable<PushPastStop> FilletGovernedStops(AirportGroundLayout layout, MovementAreaClassification classification)
    {
        List<string> names =
        [
            .. layout
                .AllTaxiwayNames.Where(classification.IsMovementArea)
                .Where(n => !n.StartsWith("RWY", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal),
        ];
        foreach (string taxiway in names)
        {
            foreach (string x in names.Where(x => x != taxiway))
            {
                foreach (GroundNode junction in layout.FindStraightIntersectionNodes(taxiway, x))
                {
                    foreach (double travelDeg in EdgeBearings(junction, taxiway))
                    {
                        var line = new PushPastLine(layout, classification, junction, taxiway, new TrueHeading(travelDeg).ToReciprocal().Degrees);
                        if (
                            GroundCommandHandler.ResolvePastPoint(line, Parse($"PUSHP {taxiway} {x} N"), out _) is not { Node.Id: var id } past
                            || (id != junction.Id)
                        )
                        {
                            continue;
                        }

                        PushPastStop stop = GroundCommandHandler.ComputePushPastStop(line, past, NarrowbodyBody);
                        if (stop.FilletTangentFt > past.HalfWidthFt)
                        {
                            yield return stop;
                        }
                    }
                }
            }
        }
    }
}

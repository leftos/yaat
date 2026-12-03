using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// <c>PUSHP</c> end to end off SFO gate C11, whose lead-in meets taxiway A 153 ft north of the A/G junction: a push onto
/// A past G ends with the nose clear of G's clearance line by
/// max(H(G), the A/G fillet tangent) + 5 ft; the refusals name what is wrong in the consult's words.
/// </summary>
public class SfoPushPastTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";
    private const string Narrowbody = "B738";
    private const string Gate = "C11";

    /// <summary>A gate whose join on A lies 217 ft short of A's bend at node 36.</summary>
    private const string BentJoinGate = "F21";

    /// <summary>The direction the tail travels along A from that join, nearest, degrees true: north-northeast.</summary>
    private const double BentJoinTravelDeg = 30.0;

    /// <summary>A gate whose join on A lies 240 ft short of A's 47° bend at node 41, where B1 meets A.</summary>
    private const string SharpBendGate = "F15";

    /// <summary>The direction the tail travels along A from that join, nearest, degrees true: west-northwest.</summary>
    private const double SharpBendTravelDeg = 298.0;

    /// <summary>The least bend the owner's ruling has the tow tested round, degrees.</summary>
    private const double RulingBendDeg = 30.0;

    /// <summary>How far short of a bend a join counts as just short of it, feet.</summary>
    private const double JustShortFt = 100.0;

    /// <summary>The least turn of a taxiway from one straight edge to the next that makes the node between them a bend, degrees.</summary>
    private const double BendTurnDeg = 15.0;

    /// <summary>How near the centreline the reference point counts as on the line, feet.</summary>
    private const double LineCaptureFt = 3.0;

    /// <summary>How far off the taxiway's centreline the reference point may stray between line capture and the stop, feet.</summary>
    private const double BendFollowToleranceFt = 5.0;

    /// <summary>A generous budget for the tow to finish, seconds.</summary>
    private const int TowBudgetSeconds = 600;

    /// <summary>How far the nose may stop from the planned clearance past G, feet.</summary>
    private const double StopToleranceFt = 5.0;

    /// <summary>How far the final heading may lie off A's along-line direction, degrees.</summary>
    private const double FacingToleranceDeg = 10.0;

    /// <summary>The A/G fillet's tangent node on A lies 74.7 ft from the A/G junction south of C11's join, feet.</summary>
    private const double AgFilletTangentFt = 74.7;

    /// <summary>
    /// Facing north G lies behind (153 ft down-travel of the join); facing south the join is already past G but inside
    /// its clearance, so the lined-up stop is extended until the nose clears G's clearance line the other way.
    /// </summary>
    [Theory]
    [InlineData("N", 0.0, "past")]
    [InlineData("TAIL S", 0.0, "past")]
    [InlineData("S", 180.0, "clear of")]
    public void PushpAG_EndsOnAWithTheNoseClearOfGsClearance(string facing, double preferredNoseDeg, string relation)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        AirportGroundLayout layout = ground.Layout;
        GroundNode join = layout.FindExitByTaxiway(pusher.Position, "A") ?? throw new InvalidOperationException("no A exit off C11");
        GroundNode junction =
            layout.FindStraightIntersectionNodes("A", "G").MinBy(n => GeoMath.DistanceNm(n.Position, join.Position))
            ?? throw new InvalidOperationException("no A/G junction");
        double alongDeg =
            AirportGroundLayout.GetEdgeBearingForTaxiway(junction, "A", preferredNoseDeg) ?? throw new InvalidOperationException("no A edge");
        double travelDeg = new TrueHeading(alongDeg).ToReciprocal().Degrees;
        string command = $"PUSHP A G {facing}";

        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, $"{command} off {Gate} was refused: {result.Message}");
        Match note = Regex.Match(result.Message ?? string.Empty, $@"\(nose (\d+) ft {relation} G\)");
        Assert.True(note.Success, $"no '(nose N ft {relation} G)' note in \"{result.Message}\"");
        int second = SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, TowBudgetSeconds, null);
        output.WriteLine($"tow done at t={second}s");

        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        double offDeg = GeoMath.AbsBearingDifference(pusher.TrueHeading.Degrees, alongDeg);
        Assert.True(offDeg <= FacingToleranceDeg, $"ended on {pusher.TrueHeading.Degrees:F1}°, {offDeg:F1}° off A's {alongDeg:F1}°");

        var classification = MovementAreaClassification.For(layout);
        double halfTofaFt = AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt(AirplaneDesignGroups.ForTaxiway(layout, classification, "G"));
        double expectedFt = Math.Max(halfTofaFt, AgFilletTangentFt) + 5.0;
        LatLon nose = GeoMath.ProjectPoint(pusher.Position, pusher.TrueHeading, AircraftBody.Of(Narrowbody).LengthFt / 2.0 / GeoMath.FeetPerNm);
        double gDeg = GeoMath.BearingTo(
            junction.Position,
            junction.Edges.OfType<GroundEdge>().First(e => e.MatchesTaxiway("G")).OtherNode(junction).Position
        );
        double clearFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(nose, junction.Position, new TrueHeading(gDeg))) * GeoMath.FeetPerNm;
        double alongFt = GeoMath.AlongTrackDistanceNm(nose, junction.Position, new TrueHeading(travelDeg)) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"G node {junction.Id}: H(G) {halfTofaFt:F1} ft, fillet {AgFilletTangentFt:F1} ft, "
                + $"nose {clearFt:F1} ft square off G ({alongFt:F1} along), want {expectedFt:F1}"
        );
        Assert.True(alongFt > 0.0, $"the nose ended on G's near side ({alongFt:F1} ft)");
        Assert.InRange(clearFt, expectedFt, expectedFt + StopToleranceFt);
        Assert.InRange(int.Parse(note.Groups[1].Value, CultureInfo.InvariantCulture), clearFt - StopToleranceFt, clearFt + StopToleranceFt);
    }

    /// <summary>
    /// AY1 meets A only 467 ft south of C11's join, well beyond its clearance on the nose side of a push facing south (G,
    /// 153 ft south, lies inside its own clearance of G's ADG VI half object-free area, so it is accepted above).
    /// </summary>
    [Fact]
    public void PushpAAy1South_Ay1OnTheNoseSide_IsRefused() => AssertRefused("PUSHP A AY1 S", "Unable, AY1 is not behind us facing south");

    /// <summary>
    /// Pushing north of C11's join and past BC, which meets A about 517 ft south, tows well past 500 ft: the long-push note
    /// names the whole tow.
    /// </summary>
    [Fact]
    public void PushpABcNorth_NotesTheLongTow()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        CommandResult result = ground.Engine.SendCommand(Pusher, "PUSHP A BC N");
        output.WriteLine($"PUSHP A BC N: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.Matches(@"\(tows \d+ ft; long push\)", result.Message);
    }

    /// <summary>
    /// F21 joins A 217 ft short of A's 19° bend at node 36; B2 meets A at node 39, past the further bends at nodes 37 and
    /// 38: the tow follows A round its bends, every reference point from line capture to the stop within 5 ft of A's
    /// centreline, and the stop lies past the bend.
    /// </summary>
    [Fact]
    public void PushpAB2South_FromF21_FollowsARoundItsBends()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, BentJoinGate);
        AirportGroundLayout layout = ground.Layout;
        List<GroundEdge> aEdges =
        [
            .. layout.GetNodesOnTaxiway("A").SelectMany(n => n.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway("A"))).Distinct(),
        ];
        double OffAFt(LatLon point) => aEdges.Min(e => GeoMath.DistanceToSegmentFt(point, e.Nodes[0].Position, e.Nodes[1].Position));
        GroundNode join = layout.FindExitByTaxiway(pusher.Position, "A") ?? throw new InvalidOperationException($"no A exit off {BentJoinGate}");
        double travelDeg =
            AirportGroundLayout.GetEdgeBearingForTaxiway(join, "A", BentJoinTravelDeg) ?? throw new InvalidOperationException("no A edge");
        GroundNode bend = FirstBend(join, "A", travelDeg).Node;
        double joinToBendFt = GeoMath.DistanceNm(join.Position, bend.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"join node {join.Id}, first bend node {bend.Id} {joinToBendFt:F0} ft on along {travelDeg:F1}°");
        Assert.True(joinToBendFt >= 100.0, $"the join lies only {joinToBendFt:F0} ft short of the bend");

        CommandResult result = ground.Engine.SendCommand(Pusher, "PUSHP A B2 S");
        output.WriteLine($"PUSHP A B2 S off {BentJoinGate}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        List<double> offFt = [];
        List<double> offJoinStretchFt = [];
        List<LatLon> track = [];
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                offFt.Add(OffAFt(pusher.Position));
                track.Add(pusher.Position);
                offJoinStretchFt.Add(GeoMath.DistanceToSegmentFt(pusher.Position, join.Position, bend.Position));
                return pusher.Phases?.CurrentPhase is not PushbackPhase;
            },
            TowBudgetSeconds,
            null
        );

        int captured = offJoinStretchFt.FindIndex(ft => ft <= LineCaptureFt);
        Assert.True(captured >= 0, $"the tow never came within {LineCaptureFt} ft of A between the join and the bend");
        double worstFt = offFt.Skip(captured).Max();
        var joinLine = new TrueHeading(GeoMath.BearingTo(join.Position, bend.Position));
        double offJoinLineFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(pusher.Position, join.Position, joinLine)) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"captured at sample {captured} of {offFt.Count}; worst {worstFt:F1} ft off A after; stop {offFt[^1]:F1} ft off A, "
                + $"{offJoinLineFt:F1} ft off the join's line"
        );
        int worst = captured + offFt.Skip(captured).ToList().IndexOf(worstFt);
        output.WriteLine($"worst at sample {worst}, {GeoMath.DistanceNm(track[worst], bend.Position) * GeoMath.FeetPerNm:F0} ft from node {bend.Id}");
        Assert.True(worstFt <= BendFollowToleranceFt, $"the tow strayed {worstFt:F1} ft off A's centreline after capture");
        Assert.True(offJoinLineFt > BendFollowToleranceFt, $"the stop lies {offJoinLineFt:F1} ft off the join's line: not past the bend");
    }

    /// <summary>
    /// F15 joins A 240 ft short of A's 47° bend at node 41 (where B1 meets A); pushed past the bare A node just round the
    /// bend (node 1177, whose clearance is A's wingtip clearance square across the join's line), each line move ends at
    /// its turn's lead point, so the tow's arc is centred on the corner and every reference
    /// point from line capture to the stop lies within 5 ft of A's centreline.
    /// </summary>
    [Fact]
    public void PushpANodeEast_FromF15_RoundsA47DegreeBendOnTheCentreline()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, SharpBendGate);
        GroundNode join =
            ground.Layout.FindExitByTaxiway(pusher.Position, "A") ?? throw new InvalidOperationException($"no A exit off {SharpBendGate}");
        double travelDeg =
            AirportGroundLayout.GetEdgeBearingForTaxiway(join, "A", SharpBendTravelDeg) ?? throw new InvalidOperationException("no A edge");
        (GroundNode bend, double turnDeg) = FirstBend(join, "A", travelDeg);
        double joinToBendFt = GeoMath.DistanceNm(join.Position, bend.Position) * GeoMath.FeetPerNm;
        output.WriteLine($"join node {join.Id}, first bend node {bend.Id} ({turnDeg:F1}°) {joinToBendFt:F0} ft on along {travelDeg:F1}°");
        Assert.True(turnDeg >= RulingBendDeg, $"A turns only {turnDeg:F1}° at node {bend.Id}");
        GroundNode past = NextNodeAlong(bend, join, "A");
        (List<double> offFt, List<double> offJoinStretchFt, _) = Tow(ground, pusher, "A", $"PUSHP A #{past.Id} E", (join, bend));
        int captured = offJoinStretchFt.FindIndex(ft => ft <= LineCaptureFt);
        Assert.True(captured >= 0, $"the tow never came within {LineCaptureFt} ft of A between the join and the bend");
        double worstFt = offFt.Skip(captured).Max();
        var joinLine = new TrueHeading(GeoMath.BearingTo(join.Position, bend.Position));
        double offJoinLineFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(pusher.Position, join.Position, joinLine)) * GeoMath.FeetPerNm;
        output.WriteLine(
            $"captured at sample {captured} of {offFt.Count}; worst {worstFt:F1} ft off A after; stop {offJoinLineFt:F1} ft off the join's line"
        );
        Assert.True(worstFt <= BendFollowToleranceFt, $"the tow strayed {worstFt:F1} ft off A's centreline after capture");
        Assert.True(offJoinLineFt > BendFollowToleranceFt, $"the stop lies {offJoinLineFt:F1} ft off the join's line: not past the bend");
    }

    /// <summary>
    /// A join just short of a bend, closer than the tow's line capture (the roll-out radius, 1.15 × the B738's wheelbase,
    /// about 59 ft): E4 joins T6A at its west end 6 ft short of T6A's 21° bend at node 527; E7 joins T6 36 ft short of T6's
    /// 16° bend at node 523, with a second 16° bend 52 ft on. The join's straight run, shorter than the capture, is skipped
    /// and the tow starts on the first stretch past it: for E4 the join's 6 ft edge and the 30 ft on to node 530 lie within
    /// 1.8 ft of their chord, one run, so the tow starts on node 530's line; for E7 on node 523's. Every reference point
    /// from capture on the taxiway's centreline to the stop past the bare node just round the bend lies within 5 ft of it.
    /// </summary>
    [Theory]
    [InlineData("E4", "T6A", 65.0, "S", 530)]
    [InlineData("E7", "T6", 63.0, "SW", 523)]
    public void PushpPastTheNodeRoundABend_JoinJustShortOfIt_StartsOnTheFirstStretchPastTheJoinsRun(
        string gate,
        string taxiway,
        double travelNearDeg,
        string facing,
        int startNodeId
    )
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, gate);
        GroundNode join =
            ground.Layout.FindExitByTaxiway(pusher.Position, taxiway) ?? throw new InvalidOperationException($"no {taxiway} exit off {gate}");
        double travelDeg =
            AirportGroundLayout.GetEdgeBearingForTaxiway(join, taxiway, travelNearDeg) ?? throw new InvalidOperationException($"no {taxiway} edge");
        (GroundNode bend, double turnDeg) = FirstBend(join, taxiway, travelDeg);
        double joinToBendFt = GeoMath.DistanceNm(join.Position, bend.Position) * GeoMath.FeetPerNm;
        double captureFt = TugKinematics.RolloutMarginRadii * TugKinematics.TurnRadiusFt(AircraftFootprint.FromType(Narrowbody), tight: false);
        output.WriteLine(
            $"join node {join.Id}, first bend node {bend.Id} ({turnDeg:F1}°) {joinToBendFt:F0} ft on along {travelDeg:F1}°; capture {captureFt:F1} ft"
        );
        Assert.True(joinToBendFt < JustShortFt, $"the join lies {joinToBendFt:F0} ft short of the bend");

        GroundNode past = NextNodeAlong(bend, join, taxiway);
        (List<double> offFt, _, List<PushPastLeg> legs) = Tow(ground, pusher, taxiway, $"PUSHP {taxiway} #{past.Id} {facing}", (join, bend));
        int captured = offFt.FindIndex(ft => ft <= LineCaptureFt);
        Assert.True(captured >= 0, $"the tow never came within {LineCaptureFt} ft of {taxiway}");
        double worstFt = offFt.Skip(captured).Max();
        output.WriteLine($"captured at sample {captured} of {offFt.Count}; worst {worstFt:F1} ft off {taxiway} after; stop {offFt[^1]:F1} ft off");
        Assert.True(worstFt <= BendFollowToleranceFt, $"the tow strayed {worstFt:F1} ft off {taxiway}'s centreline after capture");
        Assert.Equal(startNodeId, legs[0].LineNode.Id);
    }

    /// <summary>
    /// The node after <paramref name="node"/> along <paramref name="taxiway"/>'s straight edges, walking away from
    /// <paramref name="from"/>'s side.
    /// </summary>
    private static GroundNode NextNodeAlong(GroundNode node, GroundNode from, string taxiway)
    {
        double awayDeg = GeoMath.BearingTo(from.Position, node.Position);
        return node.Edges.OfType<GroundEdge>()
                .Where(e => e.MatchesTaxiway(taxiway))
                .Select(e => e.OtherNode(node))
                .MinBy(n => GeoMath.AbsBearingDifference(GeoMath.BearingTo(node.Position, n.Position), awayDeg))
            ?? throw new InvalidOperationException($"{taxiway} ends at node {node.Id}");
    }

    /// <summary>
    /// Sends <paramref name="command"/> for the pusher, asserting it is accepted with no leg's turn lead longer than the
    /// leg, and ticks until the tow ends: each second's reference-point distance off <paramref name="taxiway"/>'s
    /// centreline and off the stretch from the join to the bend, feet, and the tow's legs.
    /// </summary>
    private (List<double> OffTaxiwayFt, List<double> OffJoinStretchFt, List<PushPastLeg> Legs) Tow(
        SfoGround ground,
        AircraftState pusher,
        string taxiway,
        string command,
        (GroundNode Join, GroundNode Bend) stretch
    )
    {
        List<GroundEdge> edges =
        [
            .. ground
                .Layout.GetNodesOnTaxiway(taxiway)
                .SelectMany(n => n.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway(taxiway)))
                .Distinct(),
        ];
        List<PushPastLeg> legs = Legs(ground.Layout, pusher, command);
        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        List<double> offFt = [];
        List<double> offStretchFt = [];
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                offFt.Add(edges.Min(e => GeoMath.DistanceToSegmentFt(pusher.Position, e.Nodes[0].Position, e.Nodes[1].Position)));
                offStretchFt.Add(GeoMath.DistanceToSegmentFt(pusher.Position, stretch.Join.Position, stretch.Bend.Position));
                return pusher.Phases?.CurrentPhase is not PushbackPhase;
            },
            TowBudgetSeconds,
            null
        );
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return (offFt, offStretchFt, legs);
    }

    /// <summary>
    /// The legs the handler plans for <paramref name="command"/>, asserting the turn leads into and out of each leg (the
    /// previous leg's and its own) are together no longer than the leg's length (on the last leg, from its start node to
    /// the stop).
    /// </summary>
    private List<PushPastLeg> Legs(AirportGroundLayout layout, AircraftState pusher, string command)
    {
        PushbackPastCommand push = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(command).Value);
        PushPastResolution resolved = GroundCommandHandler.ResolvePushPast(layout, push, pusher.Position, Narrowbody);
        PushPastStop stop = resolved.Stop ?? throw new InvalidOperationException($"{command} refused: {resolved.Refusal}");
        List<PushPastLeg> legs = GroundCommandHandler.PushPastLegs(stop, AircraftFootprint.FromType(Narrowbody));
        foreach (PushPastLeg leg in legs)
        {
            output.WriteLine($"leg from node {leg.LineNode.Id} along {leg.TravelTrueDeg:F1}°: {leg.LengthFt:F0} ft, lead {leg.LeadFt:F1} ft");
        }

        for (int i = 0; i < legs.Count; i++)
        {
            PushPastLeg leg = legs[i];
            double inFt = (i > 0) ? legs[i - 1].LeadFt : 0.0;
            Assert.True((inFt + leg.LeadFt) <= leg.LengthFt, $"the turn leads into and out of the leg from node {leg.LineNode.Id} overlap");
        }

        return legs;
    }

    /// <summary>The A G N stop's tail lands just short of AY1's junction with A, inside AY1's object-free area.</summary>
    [Fact]
    public void PushpAGNorth_NotesTheStopInAy1sClearance()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        CommandResult result = ground.Engine.SendCommand(Pusher, "PUSHP A G N");
        output.WriteLine($"PUSHP A G N: {result.Success} \"{result.Message}\"");
        Assert.Contains("(stops in taxiway AY1's clearance)", result.Message);
    }

    /// <summary>AY4 meets A over 2,000 ft south of C11's join: the tow past it is refused by the sanity guard.</summary>
    [Fact]
    public void PushpPastATaxiwayOver2000FtAway_IsRefused()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        CommandResult result = ground.Engine.SendCommand(Pusher, "PUSHP A AY4 N");
        output.WriteLine($"PUSHP A AY4 N: {result.Success} \"{result.Message}\"");
        Assert.False(result.Success);
        Assert.StartsWith("Unable, ", result.Message);
        Assert.Contains("past the 2000 ft sanity guard on a tug move", result.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>Z, on the west side of the field, never meets A.</summary>
    [Fact]
    public void PushpPastATaxiwayThatNeverMeetsA_IsRefused() => AssertRefused("PUSHP A Z N", "Unable, Z does not meet A");

    [Theory]
    [InlineData("E")]
    [InlineData("W")]
    public void PushpFacingAcrossA_IsRefusedWithSayFacing(string facing) =>
        AssertRefused($"PUSHP A G {facing}", "Unable, A runs north-south, say facing north or south");

    private void AssertRefused(string command, string expected)
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, Narrowbody, Gate);
        CommandResult result = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        Assert.False(result.Success);
        Assert.Equal(expected, result.Message);
        Assert.IsType<AtParkingPhase>(pusher.Phases?.CurrentPhase);
    }

    /// <summary>
    /// The first node, walking <paramref name="taxiway"/>'s straight edges from <paramref name="join"/> along
    /// <paramref name="travelDeg"/>, where the taxiway turns <see cref="BendTurnDeg"/> or more, and that turn, degrees.
    /// </summary>
    private static (GroundNode Node, double TurnDeg) FirstBend(GroundNode join, string taxiway, double travelDeg)
    {
        GroundNode at = join;
        double headingDeg = travelDeg;
        GroundEdge? came = null;
        while (
            at
                .Edges.OfType<GroundEdge>()
                .Where(e => !ReferenceEquals(e, came) && e.MatchesTaxiway(taxiway))
                .MinBy(e => GeoMath.AbsBearingDifference(GeoMath.BearingTo(at.Position, e.OtherNode(at).Position), headingDeg))
                is { } edge
        )
        {
            double bearingDeg = GeoMath.BearingTo(at.Position, edge.OtherNode(at).Position);
            double turnDeg = GeoMath.AbsBearingDifference(bearingDeg, headingDeg);
            if (turnDeg >= BendTurnDeg)
            {
                return (at, turnDeg);
            }

            headingDeg = bearingDeg;
            came = edge;
            at = edge.OtherNode(at);
        }

        throw new InvalidOperationException($"{taxiway} never bends past node {join.Id}");
    }
}

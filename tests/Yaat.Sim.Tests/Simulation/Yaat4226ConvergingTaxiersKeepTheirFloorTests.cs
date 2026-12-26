using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-4226: three taxiers converging on the KSFO junction where F, L and F1 meet, each 150 ft out at 10 kt on its own arm
/// (F from the southeast, F from the west, L from the northeast) and routed through the junction onto F1. A B738 on the
/// southeast arm of F and C172s on the other two. A mutual stop (a crossing hold, a convergence merge hold) holds one of a
/// pair and lets the other go; the aircraft let go must still never bring its outline into contact with the one held, or
/// with anyone else.
/// </summary>
[Collection("GroundConflictDebugSink")]
public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests(ITestOutputHelper output)
{
    private const double StartOutFt = 150.0;
    private const double ExitOutFt = 300.0;
    private const double StartSpeedKts = 10.0;
    private const double ArmBearingToleranceDeg = 15.0;
    private const double ArmBearingSampleFt = 60.0;
    private const int BudgetSeconds = 120;

    /// <summary>How far out on its arm the F@124 taxier at the F/N/P junction starts, feet.</summary>
    private const double FarStartOutFt = 300.0;

    /// <summary>The reasons a mutual stop holds one of its pair with.</summary>
    private static readonly string[] MutualStopReasons = ["crossing hold", "convergence merge hold", "head-on hold"];

    /// <summary>Where on a junction's arm a taxier starts: the arm's taxiway, its bearing out of the junction, and how far out, feet.</summary>
    private readonly record struct ArmSpot(string Taxiway, double BearingDeg, double OutFt);

    /// <summary>Where a staged taxier's route ends: the node, and a taxiway its route must use.</summary>
    private readonly record struct RouteEnd(int NodeId, string Taxiway);

    /// <summary>One arm of the junction: the taxiway's nodes walked out from it, and how far each lies along the arm, feet.</summary>
    private sealed record Arm(List<GroundNode> Nodes, List<double> AlongFt);

    /// <summary>The closest two outlines came to each other against their pair's floor.</summary>
    private sealed record Closest(string Pair, double ClearanceFt, double FloorFt, string At)
    {
        public double MarginFt => ClearanceFt - FloorFt;
    }

    [Fact]
    public void ThreeTaxiersConvergingOnFAtF1_RoutedOntoF1_NoTwoOutlinesTouch()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode junction =
            ground.Layout.FindIntersectionNode("F", "F1") ?? throw new InvalidOperationException("SFO layout has no junction of F and F1");
        List<AircraftState> taxiers = SpawnThreeOnF1(ground, junction);

        AssertNoTwoOutlinesTouch(RunAndTrackLeastClearance(ground.Engine, taxiers));
    }

    /// <summary>
    /// Three C172s converging on the KSFO junction where F, N and P meet, at 10 kt on their own arms (F from the east-southeast
    /// 300 ft out, F from the west and P from the east 150 ft out), each routed through the junction onto N: no two outlines
    /// ever touch.
    /// </summary>
    [Fact]
    public void ThreeTaxiersConvergingOnTheFNPJunction_RoutedOntoN_NoTwoOutlinesTouch()
    {
        if (StageFnp() is not { } fnp)
        {
            return;
        }

        AssertNoTwoOutlinesTouch(RunAndTrackLeastClearance(fnp.Ground.Engine, fnp.Taxiers));
    }

    /// <summary>
    /// The F/N/P junction's three taxiers, the aircraft that the plain run's first goer-foul swap lets go told before the first
    /// mutual stop of the pair to give way to the goer: its GIVEWAY holds it, so no swap ever lets it go and it never reaches the junction
    /// ahead of the goer.
    /// </summary>
    [Fact]
    public void ThreeTaxiersConvergingOnTheFNPJunction_HolderUnderGiveWayForTheGoer_IsNeverSwapped() =>
        AssertCommandedHolderIsNeverSwapped(goer => $"GIVEWAY {goer}");

    /// <summary>
    /// The F/N/P junction's three taxiers, the aircraft that the plain run's first goer-foul swap lets go told to HOLD before the
    /// pair's first mutual stop: no swap ever lets it go and it never reaches the junction ahead of the goer.
    /// </summary>
    [Fact]
    public void ThreeTaxiersConvergingOnTheFNPJunction_HolderUnderHold_IsNeverSwapped() => AssertCommandedHolderIsNeverSwapped(_ => "HOLD");

    /// <summary>How close to the junction node (ft) a taxier's centre comes when it reaches the junction.</summary>
    private const double JunctionReachFt = 10.0;

    /// <summary>The F/N/P junction's three taxiers on a fresh SFO ground.</summary>
    private sealed record FnpStage(SfoGround Ground, GroundNode Junction, List<AircraftState> Taxiers);

    /// <summary>
    /// The plain F/N/P run's first goer-foul swap: the goer it holds, the holder it lets go, and the second the pair's first mutual
    /// stop came in.
    /// </summary>
    private readonly record struct FirstSwap(string Goer, string Holder, int PairFirstStopSecond);

    private FnpStage? StageFnp()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        GroundNode junction = JunctionOf(ground.Layout, "F", "N", "P");
        output.WriteLine($"junction of F, N and P: node {junction.Id}");
        var exit = new RouteEnd(NodeAtOrBeyond(ArmOf(junction, ("N", 118.0)), ExitOutFt).Id, "N");
        List<AircraftState> taxiers =
        [
            SpawnOnArm(ground, junction, ("AAA1", "C172"), new ArmSpot("F", 124.0, FarStartOutFt), exit),
            SpawnOnArm(ground, junction, ("BBB2", "C172"), new ArmSpot("F", 298.0, StartOutFt), exit),
            SpawnOnArm(ground, junction, ("CCC3", "C172"), new ArmSpot("P", 110.0, StartOutFt), exit),
        ];
        return new FnpStage(ground, junction, taxiers);
    }

    /// <summary>
    /// Runs the plain F/N/P stage up to its first goer-foul swap; null when the SFO data is missing. Fails the staging when the
    /// run has no swap.
    /// </summary>
    private FirstSwap? FirstSwapOfFnpRun()
    {
        if (StageFnp() is not { } fnp)
        {
            return null;
        }

        var log = new List<string>();
        GroundConflictDetector.DebugSink = log.Add;
        try
        {
            var pairFirstStop = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int second = 1; second <= BudgetSeconds; second++)
            {
                RunSeconds(fnp.Ground.Engine, (second, second), (_, _) => { });
                foreach (string pair in log.Select(MutualStopHold).OfType<(string Pair, string Held)>().Select(h => h.Pair))
                {
                    pairFirstStop.TryAdd(pair, second);
                }

                if (log.Select(SwapOf).FirstOrDefault(s => s is not null) is { } swap)
                {
                    string key = (string.CompareOrdinal(swap.Goer, swap.Holder) < 0) ? $"{swap.Goer}/{swap.Holder}" : $"{swap.Holder}/{swap.Goer}";
                    int pairStop = pairFirstStop.GetValueOrDefault(key, second);
                    output.WriteLine($"plain run: {key} first held at t={pairStop}, first swap at t={second}: {swap.Goer} holds, {swap.Holder} goes");
                    return new FirstSwap(swap.Goer, swap.Holder, pairStop);
                }
            }
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        Assert.Fail("staging: the plain F/N/P run made no goer-foul swap");
        return null;
    }

    /// <summary>
    /// From the F/N/P stage, issues <paramref name="command"/> (given the goer's callsign) to the aircraft the plain run's first
    /// swap lets go, just before the second of that pair's first mutual stop in that run, then runs out the budget: no swap ever lets it go, and
    /// it never reaches the junction ahead of the goer.
    /// </summary>
    private void AssertCommandedHolderIsNeverSwapped(Func<string, string> command)
    {
        if ((FirstSwapOfFnpRun() is not { } swap) || (StageFnp() is not { } fnp))
        {
            return;
        }

        var log = new List<string>();
        var reachedTick = new Dictionary<string, int>(StringComparer.Ordinal);
        GroundConflictDetector.DebugSink = log.Add;
        try
        {
            RunSeconds(fnp.Ground.Engine, (1, swap.PairFirstStopSecond - 1), (_, _) => { });
            CommandResult result = fnp.Ground.Engine.SendCommand(swap.Holder, command(swap.Goer));
            Assert.True(result.Success, $"staging: {swap.Holder} rejected {command(swap.Goer)}: {result.Message}");
            RunSeconds(
                fnp.Ground.Engine,
                (swap.PairFirstStopSecond, BudgetSeconds),
                (second, sub) => NoteReached(fnp, reachedTick, (second * 100) + sub)
            );
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        log.Where(line => line.Contains("[GoerFoul]", StringComparison.Ordinal)).ToList().ForEach(output.WriteLine);
        Assert.DoesNotContain(log, line => SwapOf(line) is { } s && string.Equals(s.Holder, swap.Holder, StringComparison.Ordinal));
        int heldTick = reachedTick.GetValueOrDefault(swap.Holder, int.MaxValue);
        int goerTick = reachedTick.GetValueOrDefault(swap.Goer, int.MaxValue);
        output.WriteLine($"reached the junction: {swap.Goer} at tick {goerTick}, {swap.Holder} at tick {heldTick}");
        Assert.True(
            (heldTick == int.MaxValue) || (heldTick > goerTick),
            $"{swap.Holder} reached the junction at tick {heldTick}, ahead of {swap.Goer} at tick {goerTick}"
        );
    }

    /// <summary>Notes the first tick each taxier's centre comes within <see cref="JunctionReachFt"/> of the junction node.</summary>
    private static void NoteReached(FnpStage fnp, Dictionary<string, int> reachedTick, int tick)
    {
        foreach (AircraftState taxier in fnp.Taxiers.Where(t => FeetBetween(t.Position, fnp.Junction.Position) <= JunctionReachFt))
        {
            reachedTick.TryAdd(taxier.Callsign, tick);
        }
    }

    /// <summary>The goer and the holder a detector line names when it is a goer-foul swap; else null.</summary>
    private static (string Goer, string Holder)? SwapOf(string line)
    {
        Match match = SwapLine().Match(line);
        return match.Success ? (match.Groups["goer"].Value, match.Groups["holder"].Value) : null;
    }

    [GeneratedRegex(@"\[GoerFoul\] (?<goer>\S+) fouls (?<holder>\S+): swap")]
    private static partial Regex SwapLine();

    /// <summary>Fails when the least clearance any pair's outlines came to is not above 0 ft: they touched or overlapped.</summary>
    private void AssertNoTwoOutlinesTouch(Closest least)
    {
        output.WriteLine($"least clearance: {least.Pair} {least.ClearanceFt:F2} ft at {least.At}");
        Assert.True(least.ClearanceFt > 0.0, $"{least.Pair} outlines touched ({least.ClearanceFt:F2} ft) at {least.At}");
    }

    /// <summary>
    /// The three taxiers converging on the F/F1 junction (the B738 on F from the southeast): a mutual stop between two of them
    /// keeps the one it holds from pass to pass; over the whole run the held aircraft of any pair changes at most once.
    /// </summary>
    [Fact]
    public void ThreeTaxiersConvergingOnFAtF1_RoutedOntoF1_APairsHeldAircraftChangesAtMostOnce()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode junction =
            ground.Layout.FindIntersectionNode("F", "F1") ?? throw new InvalidOperationException("SFO layout has no junction of F and F1");
        List<AircraftState> taxiers = SpawnThreeOnF1(ground, junction);
        var holds = new List<(string Pair, string Held)>();
        GroundConflictDetector.DebugSink = line =>
        {
            if (MutualStopHold(line) is { } hold)
            {
                holds.Add(hold);
            }
        };
        try
        {
            RunAndTrackClosest(ground.Engine, taxiers);
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        Assert.True(holds.Count > 0, "staging: no mutual stop held any of the three");
        foreach (IGrouping<string, (string Pair, string Held)> pair in holds.GroupBy(h => h.Pair))
        {
            List<string> held = [.. pair.Select(h => h.Held)];
            int changes = held.Zip(held.Skip(1)).Count(step => !string.Equals(step.First, step.Second, StringComparison.Ordinal));
            output.WriteLine($"{pair.Key}: {held.Count} holds, {changes} changes: {string.Join(" ", held)}");
            Assert.True(changes <= 1, $"{pair.Key}: the held aircraft changed {changes} times: {string.Join(" ", held)}");
        }
    }

    /// <summary>
    /// A B738 crossing 01L/19R on F, its nose past the near holding-position marking, rolls toward a C172 just past the far bar
    /// that taxies straight at it: the pair takes a mutual stop in one detector pass, the crosser's path ahead fouls the C172's
    /// outline, and the crosser is never stopped between the bars (no 0 kt limit, no outline stop) while the C172 is held.
    /// </summary>
    [Theory]
    [InlineData(90.0, 40.0, 10.0)]
    [InlineData(60.0, 60.0, 10.0)]
    public void RunwayCrosserPastItsNearBar_PathFoulsAHeldTaxier_IsNeverStoppedBetweenTheBars(
        double crosserShortOfFarFt,
        double taxierPastFarFt,
        double gsKts
    )
    {
        if (BuildCrossingStage() is not { } stage)
        {
            return;
        }

        double acrossFt = FeetBetween(stage.Crossing.ApproachBar.Position, stage.Crossing.FarBar.Position);
        AircraftState crosser = PlaceCrosser(stage, ("XNG1", acrossFt - crosserShortOfFarFt), gsKts);
        AircraftState taxier = PlaceOncoming(stage, ("TXR2", acrossFt + taxierPastFarFt), crosser, gsKts);
        CrossingRunwayPhase phase = Assert.IsType<CrossingRunwayPhase>(crosser.Phases!.CurrentPhase);
        Assert.True(phase.NosePastNearMarkingFt(crosser, stage.Layout) is > 0.0, "staging: the crosser's nose is short of the near marking");
        Assert.True(phase.IsNotClearOfFarMarking(crosser, stage.Layout), "staging: the crosser is clear of the far marking");

        List<string> log = OnePass(stage.Layout, crosser, taxier);

        Assert.True(log.Any(line => MutualStopHold(line) is not null), "staging: the pair took no mutual stop");
        Assert.True(taxier.Ground.SpeedLimit is 0.0, $"the taxier is not held: limit {Kts(taxier.Ground.SpeedLimit)}");
        Assert.True(crosser.Ground.SpeedLimit is null or > 0.0, $"the crosser is stopped between the bars: limit {Kts(crosser.Ground.SpeedLimit)}");
        Assert.DoesNotContain(log, line => IsOutlineStopOn(line, crosser.Callsign));
    }

    /// <summary>
    /// The same B738 short of the near holding-position marking, a C172 between the bars taxiing straight at it: when the crosser
    /// is the one the mutual stop releases and its path fouls the C172, both are held, and the crosser's outline stop brings its nose
    /// to rest no later than the near marking.
    /// </summary>
    [Theory]
    [InlineData(10.0, 160.0, 5.0, "AAA1", "ZZZ9")]
    public void RunwayCrosserShortOfItsNearBar_PathFoulsAHeldTaxier_StopsNoLaterThanTheNearMarking(
        double noseShortFt,
        double apartFt,
        double gsKts,
        string crosserCallsign,
        string taxierCallsign
    )
    {
        if (BuildCrossingStage() is not { } stage)
        {
            return;
        }

        double centreAlongFt = -noseShortFt - (AircraftLength.ResolveFt("B738") / 2.0);
        AircraftState crosser = PlaceCrosser(stage, (crosserCallsign, centreAlongFt), gsKts);
        AircraftState taxier = PlaceOncoming(stage, (taxierCallsign, centreAlongFt + apartFt), crosser, gsKts);
        CrossingRunwayPhase phase = Assert.IsType<CrossingRunwayPhase>(crosser.Phases!.CurrentPhase);
        double nosePastFt = phase.NosePastNearMarkingFt(crosser, stage.Layout) ?? double.NaN;
        output.WriteLine($"crosser nose {nosePastFt:F1} ft past the near marking");

        List<string> log = OnePass(stage.Layout, crosser, taxier);

        Assert.True(log.Any(line => IsOutlineStopOn(line, crosser.Callsign)), "staging: the crosser was given no outline stop");
        double limitKts = crosser.Ground.SpeedLimit ?? double.PositiveInfinity;
        double rateKtsPerSec =
            crosser.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(crosser.AircraftType));
        double stopFt = limitKts * (limitKts / rateKtsPerSec) / 2.0 * (GeoMath.FeetPerNm / 3600.0);
        output.WriteLine(
            $"crosser limit {limitKts:F2} kt at {rateKtsPerSec:F2} kt/s stops it in {stopFt:F1} ft; room to the marking {-nosePastFt:F1} ft"
        );
        Assert.True(
            stopFt <= -nosePastFt + StopPointToleranceFt,
            $"the crosser's outline stop lets its nose run {stopFt:F1} ft, past the near marking {-nosePastFt:F1} ft ahead"
        );
    }

    /// <summary>
    /// Two C172s nose to nose on one straight SFO taxiway edge, each routed along it through the other: the same-edge head-on
    /// holds one, and the one it releases, whose path runs into the held one, is stopped short of it too (both held, an
    /// outline stop on the mover that brings it to rest before its nose reaches the held one's).
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_MoverPathTouchesTheHolder_BothStopShortOfContact()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.3 * edge.LengthFt, 0.0), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.7 * edge.LengthFt, 0.0), towardTo: false);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);
        double gapFt = GroundOutline.ClearanceBetween(mover, false, holder);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls {holder.Callsign}: both held", StringComparison.Ordinal));
        Assert.True(holder.Ground.SpeedLimit is 0.0, $"the holder is not held: limit {Kts(holder.Ground.SpeedLimit)}");
        Assert.True(log.Any(line => IsOutlineStopOn(line, mover.Callsign)), "the mover was given no outline stop");
        double stopFt = StopDistanceFt(mover);
        output.WriteLine($"mover stops in {stopFt:F1} ft against a {gapFt:F1} ft gap");
        Assert.True(stopFt < gapFt, $"the mover's stop runs {stopFt:F1} ft, into the holder {gapFt:F1} ft ahead");
    }

    /// <summary>
    /// The same edge, the released aircraft 40 ft off the centreline and routed to the far node, so its path closes onto the
    /// centreline and the held one; the held one, on the centreline, passes the mover's outline clear: the roles swap.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_MoverPathTouchesAHolderWhosePathIsClear_Swaps()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.2 * edge.LengthFt, SameEdgeOffsetFt), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: false);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);
        Assert.True(ReferenceEquals(mover, a), $"staging: the order releases {mover.Callsign}, not the offset {a.Callsign}");

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => SwapOf(line) is { } s && string.Equals(s.Goer, mover.Callsign, StringComparison.Ordinal));
        Assert.True(mover.Ground.SpeedLimit is 0.0, $"the swapped mover is not held: limit {Kts(mover.Ground.SpeedLimit)}");
        Assert.DoesNotContain(log, line => IsSameEdgeHoldOn(line, holder.Callsign));
    }

    /// <summary>
    /// Nose to nose on the edge, outlines already under the contact floor, each routed through the other: the released one's
    /// path from its next sample still touches the held one, so it is held as well (both held, at 0 kt), never driven further in.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_ReleasedOneAlreadyTouchingAndPathTouches_IsHeld()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.4 * edge.LengthFt, 0.0), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: false);
        CloseTo(edge, b, a, TouchingGapFt);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls {holder.Callsign}: both held", StringComparison.Ordinal));
        Assert.True(mover.Ground.SpeedLimit is 0.0, $"the touching mover is let go: limit {Kts(mover.Ground.SpeedLimit)}");
        Assert.True(holder.Ground.SpeedLimit is 0.0, $"the holder is not held: limit {Kts(holder.Ground.SpeedLimit)}");
    }

    /// <summary>
    /// Tail to tail on the edge, outlines under the contact floor, each routed away from the other: the released one's path from
    /// its next sample leads clear of the held one, so it goes (no goer-foul hold on it).
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_ReleasedOneAlreadyTouchingAndPathLeadsAway_Goes()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.4 * edge.LengthFt, 0.0), towardTo: false);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: true);
        CloseTo(edge, b, a, TouchingGapFt);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.True(log.Any(line => IsSameEdgeHoldOn(line, holder.Callsign)), "staging: the same-edge head-on held no one");
        Assert.DoesNotContain(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => IsOutlineStopOn(line, mover.Callsign));
    }

    /// <summary>How far off the edge's centreline (ft) the swap test's mover stands.</summary>
    private const double SameEdgeOffsetFt = 40.0;

    /// <summary>The clearance (ft) the touching pairs are staged at: under the 0.5 ft contact floor.</summary>
    private const double TouchingGapFt = 0.2;

    /// <summary>The shortest and longest edge (ft) the same-edge stage takes.</summary>
    private const double SameEdgeMinFt = 250.0;

    private const double SameEdgeMaxFt = 600.0;

    /// <summary>A straight SFO taxiway edge: the layout, the edge's two nodes, its taxiway and its length, feet.</summary>
    private sealed record StraightEdge(AirportGroundLayout Layout, GroundEdge Edge, GroundNode From, GroundNode To, double LengthFt);

    /// <summary>The first straight taxiway edge of the SFO layout between <see cref="SameEdgeMinFt"/> and <see cref="SameEdgeMaxFt"/> long.</summary>
    private StraightEdge? BuildStraightEdge()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        foreach (GroundEdge edge in ground.Layout.Edges.Where(e => !e.IsRunwayCenterline && !e.IsRunwayCrossingLink && !e.IsRamp))
        {
            double lengthFt = FeetBetween(edge.Nodes[0].Position, edge.Nodes[1].Position);
            var seg = new TaxiRouteSegment { TaxiwayName = edge.TaxiwayName, Edge = edge.Directed(edge.Nodes[0], edge.Nodes[1]) };
            if ((lengthFt >= SameEdgeMinFt) && (lengthFt <= SameEdgeMaxFt) && (PathPrimitiveBuilder.FromSegment(seg) is PathPrimitiveStraight))
            {
                output.WriteLine($"same-edge stage: {edge.TaxiwayName} {edge.Nodes[0].Id}-{edge.Nodes[1].Id}, {lengthFt:F0} ft");
                return new StraightEdge(ground.Layout, edge, edge.Nodes[0], edge.Nodes[1], lengthFt);
            }
        }

        Assert.Fail("staging: SFO has no straight taxiway edge for the same-edge stage");
        return null;
    }

    /// <summary>
    /// A C172 taxiing at 5 kt on the edge <paramref name="at"/>'s distance from its from node and lateral offset (ft, to the
    /// right of the from→to line), nose and route along the edge toward its to node or its from node.
    /// </summary>
    private static AircraftState PlaceOnEdge(StraightEdge edge, (string Callsign, double AlongFt, double OffsetFt) at, bool towardTo)
    {
        double bearing = GeoMath.BearingTo(edge.From.Position, edge.To.Position);
        LatLon onLine = GeoMath.ProjectPoint(edge.From.Position, new TrueHeading(bearing), at.AlongFt / GeoMath.FeetPerNm);
        LatLon position = GeoMath.ProjectPoint(onLine, new TrueHeading(bearing + 90.0), at.OffsetFt / GeoMath.FeetPerNm);
        (GroundNode from, GroundNode to) = towardTo ? (edge.From, edge.To) : (edge.To, edge.From);
        var route = new TaxiRoute
        {
            Segments = [new TaxiRouteSegment { TaxiwayName = edge.Edge.TaxiwayName, Edge = edge.Edge.Directed(from, to) }],
            HoldShortPoints = [],
        };
        AircraftState taxier = Placed(
            edge.Layout,
            (at.Callsign, "C172"),
            (position, new TrueHeading(GeoMath.BearingTo(position, to.Position))),
            route
        );
        taxier.IndicatedAirspeed = 5.0;
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return taxier;
    }

    /// <summary>Slides <paramref name="mover"/> along the edge until its outline is <paramref name="gapFt"/> from <paramref
    /// name="fixedAc"/>'s.</summary>
    private static void CloseTo(StraightEdge edge, AircraftState mover, AircraftState fixedAc, double gapFt)
    {
        double bearing = GeoMath.BearingTo(fixedAc.Position, mover.Position);
        for (int pass = 0; pass < 4; pass++)
        {
            double shortFt = GroundOutline.ClearanceBetween(mover, false, fixedAc) - gapFt;
            mover.Position = GeoMath.ProjectPoint(mover.Position, new TrueHeading(bearing + 180.0), shortFt / GeoMath.FeetPerNm);
        }

        double clearanceFt = GroundOutline.ClearanceBetween(mover, false, fixedAc);
        Assert.True(
            Math.Abs(clearanceFt - gapFt) < 0.05,
            $"staging: {mover.Callsign} on {edge.Edge.TaxiwayName} closed to {clearanceFt:F2} ft of {fixedAc.Callsign}, not {gapFt:F2} ft"
        );
    }

    /// <summary>The same-edge head-on's holder of the pair and the aircraft it releases.</summary>
    private static (AircraftState Holder, AircraftState Mover) SameEdgeRoles(AircraftState a, AircraftState b)
    {
        AircraftState holder = GroundConflictDetector.SameEdgeHeadOnHolder(a, b).Holder;
        return (holder, ReferenceEquals(holder, a) ? b : a);
    }

    /// <summary>How far <paramref name="ac"/>'s speed limit lets it roll before it stops, feet, at its braking rate.</summary>
    private static double StopDistanceFt(AircraftState ac)
    {
        double limitKts = ac.Ground.SpeedLimit ?? double.PositiveInfinity;
        double rateKtsPerSec = ac.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(ac.AircraftType));
        return limitKts * (limitKts / rateKtsPerSec) / 2.0 * (GeoMath.FeetPerNm / 3600.0);
    }

    /// <summary>Whether a detector line holds <paramref name="callsign"/> by the same-edge head-on hold.</summary>
    private static bool IsSameEdgeHoldOn(string line, string callsign)
    {
        Match match = LimitLine().Match(line);
        return match.Success
            && string.Equals(match.Groups["ac"].Value, callsign, StringComparison.Ordinal)
            && string.Equals(match.Groups["reason"].Value, "same-edge head-on hold", StringComparison.Ordinal);
    }

    /// <summary>
    /// The Issue395 SFO recording at t=269: FFT756 taxies into the corner near nodes 88/87 ahead of its standoff with SKW6887, the
    /// corner the first turn ahead of it (so the swept head, which ends on the first straight run, flies through it). Its swept path (the
    /// goer-foul rule's, <see cref="GroundConflictDetector.TaxierTurnAboutSweep"/>) is sampled there, then the
    /// engine ticks on sub-tick by sub-tick: every sampled pose's heading is within <see cref="SweepHeadToleranceDeg"/> of the
    /// heading FFT756 really flew at the same distance along its track, through the corner.
    /// </summary>
    [Fact]
    public void Issue395Fft756_SweptPathThroughTheCorner_FollowsTheTrackFlown()
    {
        if (Issue395EngineAt(Issue395SweepSecond) is not { } engine)
        {
            return;
        }

        AircraftState fft = engine.FindAircraft(Issue395Goer) ?? throw new InvalidOperationException($"no {Issue395Goer} at t={Issue395SweepSecond}");
        TaxiingPhase phase = Assert.IsType<TaxiingPhase>(fft.Phases?.CurrentPhase);
        TaxiRoute route = fft.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException($"{Issue395Goer} has no route");
        List<(PushbackPose Pose, double AlongFt)> sweep = [.. GroundConflictDetector.TaxierTurnAboutSweep(fft, phase, route).Path];
        LogHeadSteps(fft, route);
        List<(double AlongFt, double HeadingDeg)> flown = FlownTrack(engine, fft, Issue395TrackSeconds);
        double flownFt = flown[^1].AlongFt;
        output.WriteLine($"{Issue395Goer}: {sweep.Count} samples to {sweep[^1].AlongFt:F0} ft; flew {flownFt:F0} ft in {Issue395TrackSeconds} s");

        (double AlongFt, double OffDeg) worst = sweep
            .Where(s => s.AlongFt <= flownFt)
            .Select(s => (s.AlongFt, OffDeg: Math.Abs(GeoMath.SignedBearingDifference(FlownHeadingAt(flown, s.AlongFt), s.Pose.NoseTrueDeg))))
            .MaxBy(s => s.OffDeg);
        output.WriteLine($"worst sweep heading off the track flown: {worst.OffDeg:F2}° at {worst.AlongFt:F1} ft along");
        Assert.True(
            worst.OffDeg <= SweepHeadToleranceDeg,
            $"the sweep's pose {worst.AlongFt:F1} ft along is {worst.OffDeg:F1}° off the heading flown there"
        );
    }

    /// <summary>Writes how many sub-ticks the pursuit head takes from <paramref name="ac"/>'s pose at its speed and held at rest.</summary>
    private void LogHeadSteps(AircraftState ac, TaxiRoute route)
    {
        var start = new FirstTurnStart(
            ac.Position,
            ac.TrueHeading.Degrees,
            ac.AircraftType,
            AircraftCategorization.Categorize(ac.AircraftType),
            ac.Ground.Layout!
        );
        GroundNavigator navigator = Assert.IsType<TaxiingPhase>(ac.Phases?.CurrentPhase).Navigator;
        PursuitHead rolling = navigator.PursuitHeadFrom(route, start, ac.GroundSpeed, 800.0);
        PursuitHead resting = navigator.PursuitHeadFrom(route, start, 0.0, 800.0);
        output.WriteLine(
            $"pursuit head: {rolling.Poses.Count} sub-ticks at {ac.GroundSpeed:F1} kt to {rolling.Poses[^1].AlongFt:F0} ft; "
                + $"{resting.Poses.Count} at rest to {resting.Poses[^1].AlongFt:F0} ft"
        );
    }

    private const string Issue395RecordingPath = "TestData/issue395-sfo-hs-taxiway-en-route-recording.zip";
    private const string Issue395Goer = "FFT756";
    private const int Issue395SweepSecond = 269;
    private const int Issue395TrackSeconds = 8;

    /// <summary>How far (deg) a swept pose's heading may sit off the heading flown at the same distance along.</summary>
    private const double SweepHeadToleranceDeg = 2.5;

    /// <summary>The Issue395 recording replayed to <paramref name="second"/>; null when its data is missing.</summary>
    private SimulationEngine? Issue395EngineAt(int second)
    {
        TestVnasData.EnsureInitialized();
        if ((TestVnasData.NavigationDb is null) || (RecordingLoader.Load(Issue395RecordingPath) is not { } recording))
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(RecordingGroundData.Evergreen("the goer's swept head"), PushPlanStore.CreateShipped());
        engine.Replay(recording, second);
        return engine;
    }

    /// <summary>
    /// Ticks the engine <paramref name="seconds"/> on, sub-tick by sub-tick, recording how far along its track
    /// <paramref name="ac"/> has rolled and its heading after each sub-tick, from where it stands now.
    /// </summary>
    private static List<(double AlongFt, double HeadingDeg)> FlownTrack(SimulationEngine engine, AircraftState ac, int seconds)
    {
        var track = new List<(double AlongFt, double HeadingDeg)> { (0.0, ac.TrueHeading.Degrees) };
        LatLon last = ac.Position;
        RunSeconds(
            engine,
            (1, seconds),
            (_, _) =>
            {
                double alongFt = track[^1].AlongFt + FeetBetween(last, ac.Position);
                last = ac.Position;
                track.Add((alongFt, ac.TrueHeading.Degrees));
            }
        );
        return track;
    }

    /// <summary>The heading flown at <paramref name="alongFt"/> along the track, read between the two sub-ticks around it.</summary>
    private static double FlownHeadingAt(List<(double AlongFt, double HeadingDeg)> track, double alongFt)
    {
        int after = track.FindIndex(t => t.AlongFt >= alongFt);
        if (after <= 0)
        {
            return track[Math.Max(after, 0)].HeadingDeg;
        }

        (double fromFt, double fromDeg) = track[after - 1];
        (double toFt, double toDeg) = track[after];
        double fraction = (toFt > fromFt) ? (alongFt - fromFt) / (toFt - fromFt) : 1.0;
        return fromDeg + (GeoMath.SignedBearingDifference(fromDeg, toDeg) * fraction);
    }

    /// <summary>
    /// OAK's departure ground scenario under the AI ground controller: every <see cref="SideEffectSampleSeconds"/> s over its first
    /// <see cref="SideEffectRunSeconds"/> s, both swept paths the detector builds for each taxier (its path ahead and its turn-about
    /// path, the pursuit head included) are built, and the engine's snapshot is byte-identical before and after; a teleport or
    /// orbit the head's throwaway flies throws in a test run, so none is reported either.
    /// </summary>
    [Fact]
    public void OakDepartures_BuildingEveryTaxiersSweeps_LeavesTheEngineUntouched()
    {
        string scenarioPath = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples", OakDeparturesScenarioFile);
        if ((TestArtccConfig.LoadZoa() is not { } zoa) || !File.Exists(scenarioPath))
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(File.ReadAllText(scenarioPath), zoa, 42, [ground], "30", p => new GroundBrain(p));
        engine.Scenario!.AutoClearedToLand = true;
        int built = 0;
        for (int second = 1; second <= SideEffectRunSeconds; second++)
        {
            AiTestFixture.Tick(engine, 1);
            if (second % SideEffectSampleSeconds != 0)
            {
                continue;
            }

            string before = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            built += BuildEveryTaxiersSweeps(engine);
            string after = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            Assert.True(string.Equals(before, after, StringComparison.Ordinal), $"building the taxiers' sweeps at t={second} changed the engine");
        }

        output.WriteLine($"{built} taxier sweeps built");
        Assert.True(built > 0, "staging: no taxier was swept");
    }

    private const string OakDeparturesScenarioFile = "01H08FSWF5NCDXTQMQ3BWB0BND.json";
    private const int SideEffectRunSeconds = 1200;
    private const int SideEffectSampleSeconds = 10;

    /// <summary>Builds both swept paths of every aircraft taxiing a route; returns how many aircraft it swept.</summary>
    private static int BuildEveryTaxiersSweeps(SimulationEngine engine)
    {
        int built = 0;
        foreach (AircraftState ac in engine.World.GetSnapshot())
        {
            if ((ac.Phases?.CurrentPhase is TaxiingPhase phase) && (ac.Ground.AssignedTaxiRoute is { } route))
            {
                GroundConflictDetector.TaxierAheadSweep(ac, phase, route);
                GroundConflictDetector.TaxierTurnAboutSweep(ac, phase, route);
                built++;
            }
        }

        return built;
    }

    /// <summary>How far past the near marking (ft) the crosser's stop point may read, for the speed's rounding.</summary>
    private const double StopPointToleranceFt = 0.5;

    /// <summary>The real SFO layout and its F crossing of 01L/19R.</summary>
    private sealed record CrossingStage(AirportGroundLayout Layout, SfoCrossing Crossing, TaxiRoute Route);

    private CrossingStage? BuildCrossingStage()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        LatLon beyond = Across(crossing, FeetBetween(crossing.ApproachBar.Position, crossing.FarBar.Position) + CrossingRouteBeyondFarFt);
        GroundNode end = ground.Layout.GetNodesOnTaxiway(SfoGroundHarness.CrossingTaxiway).MinBy(n => GeoMath.DistanceNm(n.Position, beyond))!;
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        TaxiRoute route =
            TaxiPathfinder.FindRoute(ground.Layout, crossing.ApproachNode.Id, end.Id, category, WakeTurbulenceData.WakeClassForType("B738", category))
            ?? throw new InvalidOperationException($"no route from node {crossing.ApproachNode.Id} to node {end.Id}");
        output.WriteLine($"crossing route {route.ToSummary()}: {string.Join(" ", route.Segments.Select(s => s.ToNodeId))}");
        return new CrossingStage(ground.Layout, crossing, route);
    }

    /// <summary>How far past the far bar (ft) the crosser's route runs on along F.</summary>
    private const double CrossingRouteBeyondFarFt = 250.0;

    /// <summary>The point <paramref name="alongFt"/> along the crossing's line from its near bar toward its far bar.</summary>
    private static LatLon Across(SfoCrossing crossing, double alongFt)
    {
        double bearing = GeoMath.BearingTo(crossing.ApproachBar.Position, crossing.FarBar.Position);
        return GeoMath.ProjectPoint(
            crossing.ApproachBar.Position,
            new TrueHeading(alongFt >= 0 ? bearing : bearing + 180.0),
            Math.Abs(alongFt) / GeoMath.FeetPerNm
        );
    }

    /// <summary>A B738 in the crossing of 01L/19R at <paramref name="at"/>'s distance along it, nose across, rolling at <paramref name="gsKts"/>.</summary>
    private static AircraftState PlaceCrosser(CrossingStage stage, (string Callsign, double AlongFt) at, double gsKts)
    {
        LatLon position = Across(stage.Crossing, at.AlongFt);
        var heading = new TrueHeading(GeoMath.BearingTo(stage.Crossing.ApproachBar.Position, stage.Crossing.FarBar.Position));
        TaxiRoute route = new() { Segments = [.. stage.Route.Segments], HoldShortPoints = [] };
        int entry = route.Segments.FindIndex(s => s.FromNodeId == stage.Crossing.ApproachBar.Id);
        Assert.True(entry >= 0, $"staging: the crossing route never leaves the near bar (node {stage.Crossing.ApproachBar.Id})");
        route.CurrentSegmentIndex = entry;
        AircraftState crosser = Placed(stage.Layout, (at.Callsign, "B738"), (position, heading), route);
        crosser.IndicatedAirspeed = gsKts;
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(new CrossingRunwayPhase(stage.Crossing.ApproachBar.Id, stage.Crossing.FarBar.Id, SfoGroundHarness.CrossingRunway));
        crosser.Phases.Start(CommandDispatcher.BuildMinimalContext(crosser, ActiveRunways.Empty, stage.Layout));
        crosser.Position = position;
        crosser.TrueHeading = heading;
        return crosser;
    }

    /// <summary>A routeless C172 at <paramref name="at"/>'s distance along the crossing's line, nose at <paramref name="toward"/>, rolling at <paramref name="gsKts"/>.</summary>
    private static AircraftState PlaceOncoming(CrossingStage stage, (string Callsign, double AlongFt) at, AircraftState toward, double gsKts)
    {
        LatLon position = Across(stage.Crossing, at.AlongFt);
        AircraftState taxier = Placed(
            stage.Layout,
            (at.Callsign, "C172"),
            (position, new TrueHeading(GeoMath.BearingTo(position, toward.Position))),
            route: null
        );
        taxier.IndicatedAirspeed = gsKts;
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return taxier;
    }

    private static AircraftState Placed(
        AirportGroundLayout layout,
        (string Callsign, string Type) aircraft,
        (LatLon At, TrueHeading Nose) pose,
        TaxiRoute? route
    )
    {
        var placed = new AircraftState
        {
            Callsign = aircraft.Callsign,
            AircraftType = aircraft.Type,
            Position = pose.At,
            TrueHeading = pose.Nose,
            TrueTrack = pose.Nose,
            Altitude = 0,
            IsOnGround = true,
            AirportId = layout.AirportId,
        };
        placed.Ground.Layout = layout;
        placed.Ground.AssignedTaxiRoute = route;
        return placed;
    }

    /// <summary>One detector pass over <paramref name="aircraft"/>, its diagnostic lines (the limit lines included) written out.</summary>
    private List<string> OnePass(AirportGroundLayout layout, params AircraftState[] aircraft)
    {
        var log = new List<string>();
        GroundConflictDetector.DebugSink = log.Add;
        try
        {
            GroundConflictDetector.ApplySpeedLimits([.. aircraft], layout, 0, null);
        }
        finally
        {
            GroundConflictDetector.DebugSink = null;
        }

        log.ForEach(output.WriteLine);
        return log;
    }

    /// <summary>Whether a detector line sets an outline stop on <paramref name="callsign"/>.</summary>
    private static bool IsOutlineStopOn(string line, string callsign)
    {
        Match match = LimitLine().Match(line);
        return match.Success
            && string.Equals(match.Groups["ac"].Value, callsign, StringComparison.Ordinal)
            && string.Equals(match.Groups["reason"].Value, OutlineStopReason, StringComparison.Ordinal);
    }

    private const string OutlineStopReason = "outline stop";

    /// <summary>The pair (callsigns in ordinal order) and the aircraft held when a detector line is a mutual stop's hold; else null.</summary>
    private static (string Pair, string Held)? MutualStopHold(string line)
    {
        Match match = LimitLine().Match(line);
        if (!match.Success || !MutualStopReasons.Contains(match.Groups["reason"].Value))
        {
            return null;
        }

        string held = match.Groups["ac"].Value;
        string other = match.Groups["other"].Value;
        string pair = (string.CompareOrdinal(held, other) < 0) ? $"{held}/{other}" : $"{other}/{held}";
        return (pair, held);
    }

    [GeneratedRegex(@"\[ApplyMinLimit\] (?<ac>\S+): limit=(?<limit>-?[0-9.]+) \(was [^)]*\) reason=(?<reason>.+?) other=(?<other>\S+) dist=")]
    private static partial Regex LimitLine();

    /// <summary>The one node where edges of every one of <paramref name="taxiways"/> meet.</summary>
    private static GroundNode JunctionOf(AirportGroundLayout layout, params string[] taxiways) =>
        layout.Nodes.Values.Single(node =>
            taxiways.All(t => node.Edges.Any(e => string.Equals(e.TaxiwayName, t, StringComparison.OrdinalIgnoreCase)))
        );

    /// <summary>The B738 and two C172s of the F/F1 junction, each 150 ft out on its arm, routed onto F1.</summary>
    private static List<AircraftState> SpawnThreeOnF1(SfoGround ground, GroundNode junction)
    {
        var exit = new RouteEnd(NodeAtOrBeyond(ArmOf(junction, ("F1", 277.0)), ExitOutFt).Id, "F1");
        return
        [
            SpawnOnArm(ground, junction, ("AAA1", "B738"), new ArmSpot("F", 118.0, StartOutFt), exit),
            SpawnOnArm(ground, junction, ("BBB2", "C172"), new ArmSpot("F", 298.0, StartOutFt), exit),
            SpawnOnArm(ground, junction, ("CCC3", "C172"), new ArmSpot("L", 28.0, StartOutFt), exit),
        ];
    }

    private static string Kts(double? value) => value?.ToString("F1", CultureInfo.InvariantCulture) ?? "-";

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>Ticks the engine through the budget, tracking the least margin to any pair's floor.</summary>
    private static Closest RunAndTrackClosest(SimulationEngine engine, List<AircraftState> taxiers)
    {
        Closest closest = ClosestPair(taxiers, "start");
        RunSeconds(
            engine,
            (1, BudgetSeconds),
            (second, sub) =>
            {
                Closest now = ClosestPair(taxiers, $"t={second}.{sub}");
                closest = (now.MarginFt < closest.MarginFt) ? now : closest;
            }
        );
        return closest;
    }

    /// <summary>Ticks the engine through the budget, tracking the least clearance any pair's outlines come to, feet.</summary>
    private static Closest RunAndTrackLeastClearance(SimulationEngine engine, List<AircraftState> taxiers)
    {
        Closest least = LeastClearancePair(taxiers, "start");
        RunSeconds(
            engine,
            (1, BudgetSeconds),
            (second, sub) =>
            {
                Closest now = LeastClearancePair(taxiers, $"t={second}.{sub}");
                least = (now.ClearanceFt < least.ClearanceFt) ? now : least;
            }
        );
        return least;
    }

    /// <summary>
    /// Ticks the engine sub-tick by sub-tick through its spine over <paramref name="seconds"/> (inclusive), calling
    /// <paramref name="afterSubTick"/> with the second and the sub-tick after each physics sub-tick.
    /// </summary>
    private static void RunSeconds(SimulationEngine engine, (int From, int To) seconds, Action<int, int> afterSubTick)
    {
        double subDelta = 1.0 / SimulationEngine.PhysicsSubTickRate;
        for (int second = seconds.From; second <= seconds.To; second++)
        {
            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(subDelta, sub);
                afterSubTick(second, sub);
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);
        }
    }

    private static Closest LeastClearancePair(List<AircraftState> taxiers, string at) => PairsOf(taxiers, at).MinBy(pair => pair.ClearanceFt)!;

    private static IEnumerable<Closest> PairsOf(List<AircraftState> taxiers, string at)
    {
        for (int i = 0; i < taxiers.Count; i++)
        {
            for (int j = i + 1; j < taxiers.Count; j++)
            {
                AircraftState a = taxiers[i];
                AircraftState b = taxiers[j];
                yield return new Closest($"{a.Callsign}/{b.Callsign}", GroundOutline.ClearanceBetween(a, false, b), PairFloorFt(a, b), at);
            }
        }
    }

    private static Closest ClosestPair(List<AircraftState> taxiers, string at) => PairsOf(taxiers, at).MinBy(pair => pair.MarginFt)!;

    /// <summary>The pair's floor alone, as the taxier rule judges it (<see cref="PathCrossFloor.PairBuffer"/>), feet.</summary>
    private static double PairFloorFt(AircraftState a, AircraftState b)
    {
        var sizeA = GroundOutlineSize.Of(AircraftFootprint.FromType(a.AircraftType), towedNoseFirst: false);
        var sizeB = GroundOutlineSize.Of(AircraftFootprint.FromType(b.AircraftType), towedNoseFirst: false);
        return GroundOutlineSweep.FloorFt(double.MaxValue, GroundOutlineSweep.PairWingtipBufferFt(sizeA.DesignGroup, sizeB.DesignGroup));
    }

    /// <summary>
    /// Spawns a taxier <paramref name="spot"/>'s distance out on the junction's arm, nose toward the junction at
    /// <see cref="StartSpeedKts"/>, on the route from the arm's first node at or beyond that distance through the junction to
    /// <paramref name="exit"/>.
    /// </summary>
    private static AircraftState SpawnOnArm(
        SfoGround ground,
        GroundNode junction,
        (string Callsign, string Type) aircraft,
        ArmSpot spot,
        RouteEnd exit
    )
    {
        Arm arm = ArmOf(junction, (spot.Taxiway, spot.BearingDeg));
        int startIndex = IndexAtOrBeyond(arm, spot.OutFt);
        GroundNode start = arm.Nodes[startIndex];
        GroundNode inner = (startIndex == 0) ? junction : arm.Nodes[startIndex - 1];
        double innerFt = (startIndex == 0) ? 0.0 : arm.AlongFt[startIndex - 1];
        double fraction = (spot.OutFt - innerFt) / (arm.AlongFt[startIndex] - innerFt);
        var position = new LatLon(
            inner.Position.Lat + ((start.Position.Lat - inner.Position.Lat) * fraction),
            inner.Position.Lon + ((start.Position.Lon - inner.Position.Lon) * fraction)
        );

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.Type);
        TaxiRoute route =
            TaxiPathfinder.FindRoute(ground.Layout, start.Id, exit.NodeId, category, WakeTurbulenceData.WakeClassForType(aircraft.Type, category))
            ?? throw new InvalidOperationException($"no route from node {start.Id} to node {exit.NodeId}");
        Assert.Contains(route.Segments, s => string.Equals(s.TaxiwayName, exit.Taxiway, StringComparison.Ordinal));
        return AddTaxiing(ground, aircraft, (position, new TrueHeading(GeoMath.BearingTo(position, inner.Position))), route);
    }

    private static AircraftState AddTaxiing(
        SfoGround ground,
        (string Callsign, string Type) aircraft,
        (LatLon At, TrueHeading Nose) pose,
        TaxiRoute route
    )
    {
        var taxier = new AircraftState
        {
            Callsign = aircraft.Callsign,
            AircraftType = aircraft.Type,
            Position = pose.At,
            TrueHeading = pose.Nose,
            Altitude = 0,
            IndicatedAirspeed = StartSpeedKts,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "SFO",
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        taxier.Ground.Layout = ground.Layout;
        taxier.Ground.AssignedTaxiRoute = route;
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.Start(CommandDispatcher.BuildMinimalContext(taxier, ActiveRunways.Empty, ground.Layout));
        ground.Engine.World.AddAircraft(taxier);
        return taxier;
    }

    /// <summary>
    /// The arm of <paramref name="junction"/> along <paramref name="key"/>'s taxiway whose bearing out of the junction (to its node
    /// <see cref="ArmBearingSampleFt"/> out) lies nearest <paramref name="key"/>'s bearing, within <see cref="ArmBearingToleranceDeg"/>.
    /// </summary>
    private static Arm ArmOf(GroundNode junction, (string Taxiway, double BearingDeg) key)
    {
        Arm? best = null;
        double bestOffDeg = ArmBearingToleranceDeg;
        foreach (IGroundEdge edge in junction.Edges.Where(e => string.Equals(e.TaxiwayName, key.Taxiway, StringComparison.OrdinalIgnoreCase)))
        {
            Arm arm = WalkArm(junction, edge);
            double bearing = GeoMath.BearingTo(junction.Position, NodeAtOrBeyond(arm, ArmBearingSampleFt).Position);
            double offDeg = Math.Abs(((bearing - key.BearingDeg + 540.0) % 360.0) - 180.0);
            if (offDeg <= bestOffDeg)
            {
                (best, bestOffDeg) = (arm, offDeg);
            }
        }

        return best
            ?? throw new InvalidOperationException(
                $"node {junction.Id} has no {key.Taxiway} arm within {ArmBearingToleranceDeg}° of {key.BearingDeg}°"
            );
    }

    /// <summary>The nodes along <paramref name="first"/>'s taxiway out of <paramref name="junction"/>, out to <see cref="ExitOutFt"/>.</summary>
    private static Arm WalkArm(GroundNode junction, IGroundEdge first)
    {
        var arm = new Arm([], []);
        (GroundNode from, IGroundEdge? edge, double alongFt) = (junction, first, 0.0);
        while ((edge is not null) && (alongFt < ExitOutFt))
        {
            GroundNode next = edge.OtherNode(from);
            alongFt += GeoMath.DistanceNm(from.Position, next.Position) * GeoMath.FeetPerNm;
            arm.Nodes.Add(next);
            arm.AlongFt.Add(alongFt);
            IGroundEdge current = edge;
            edge = next.Edges.FirstOrDefault(e =>
                !ReferenceEquals(e, current) && string.Equals(e.TaxiwayName, first.TaxiwayName, StringComparison.OrdinalIgnoreCase)
            );
            from = next;
        }

        return arm;
    }

    private static GroundNode NodeAtOrBeyond(Arm arm, double ft) => arm.Nodes[IndexAtOrBeyond(arm, ft)];

    private static int IndexAtOrBeyond(Arm arm, double ft)
    {
        int index = arm.AlongFt.FindIndex(along => along >= ft);
        return (index >= 0) ? index : arm.Nodes.Count - 1;
    }
}

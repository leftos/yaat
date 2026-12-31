using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Taxi commands on a route that passes 28R's hold line on G twice, on real KOAK: first leaving the runway over it, later coming back
/// to cross it. Each command acts on the later crossing, never on the way out.
/// </summary>
public sealed partial class ExitPassCommandTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const string BackOverTheLine = "TAXI C G RWY 28L";
    private const string BackAtB = "TAXI C B RWY 28L";

    [GeneratedRegex("taxi via [A-Z ]+")]
    private static partial Regex TaxiwaysSaid();

    private static TaxiRoute RouteOf(Run run) => Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);

    private static HoldShortPoint LineOf(TaxiRoute route) => Assert.Single(route.HoldShortPoints, h => h.ExemptFromNodeId is not null);

    private static (int Exit, int Entry) PassesOf(TaxiRoute route, HoldShortPoint line) =>
        (route.Segments.FindIndex(s => s.ToNodeId == line.NodeId), route.Segments.FindLastIndex(s => s.ToNodeId == line.NodeId));

    private static bool OnTheRollout(Run run) =>
        run.Aircraft.IsOnGround && (run.Aircraft.GroundSpeed < 60) && (run.Aircraft.Phases?.CurrentPhase is LandingPhase);

    /// <summary>The pilot's readback of the whole transmission <paramref name="command"/>.</summary>
    private string BlockReadback(Run run, string command)
    {
        CompoundCommand compound = Assert.IsType<CompoundCommand>(CommandParser.ParseCompound(command).Value);

        // Dispatched as parsed here, since the readback covers a command by its instance.
        CommandResult result = CommandDispatcher.DispatchCompound(
            compound,
            run.Aircraft,
            TestDispatch.Context(new SerializableRandom(42), groundLayout: run.Layout)
        );
        Assert.True(result.Success, result.Message);
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            result,
            run.Aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        Assert.NotNull(readback);
        Output.WriteLine($"{command}: message={result.Message} readback={readback.Terminal}");
        return readback.Terminal;
    }

    /// <summary>The pilot's spoken readback of <paramref name="command"/> in a solo-training room.</summary>
    private string SpokenReadback(Run run, string command)
    {
        run.Engine.Scenario!.SoloTrainingMode = true;
        run.Aircraft.PendingPilotTransmissions.Clear();
        Send(run, command);
        PilotTransmission? readback = run.Aircraft.PendingPilotTransmissions.FirstOrDefault(t => t.Kind == PilotTransmissionKind.Readback);
        run.Engine.Scenario.SoloTrainingMode = false;
        string said = Assert.IsType<PilotTransmission>(readback).SpeechText;
        Output.WriteLine($"readback: {said}");
        return said;
    }

    /// <summary>The aircraft taxis over 28R once and on to 28L's line on G, never stopping before it.</summary>
    private void AssertCrossesOnceWithoutStopping(Run run)
    {
        int crossings = 0;
        bool wasCrossing = false;
        TickUntil(
            run,
            () =>
            {
                bool crossing = run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase;
                crossings += (crossing && !wasCrossing) ? 1 : 0;
                wasCrossing = crossing;
                bool holding = run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase;
                Assert.True(holding || (run.Aircraft.GroundSpeed > 0.5), $"stopped in {run.Aircraft.Phases?.CurrentPhase?.Name}");
                return holding;
            }
        );
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28L", "G"));
        Assert.Equal(1, crossings);
    }

    [Fact]
    public void StoredOnTheRollout_GoesOutThenHoldsShortOnTheWayBack()
    {
        if ((Arrive(OnTheRollout) is not { } control) || (Arrive(OnTheRollout) is not { } run))
        {
            return;
        }

        AssertNoCrossingSaid(Send(control, "TAXI G C B RWY 28L"));
        CommandResult result = Send(run, "TAXI G C G RWY 28L");

        AssertNoCrossingSaid(result);
        TaxiRoute stored = Assert.IsType<TaxiRoute>(run.Aircraft.Phases?.TaxiRoute);
        Assert.Contains(stored.HoldShortPoints, h => h.ExemptFromNodeId is not null);
        Assert.All(stored.HoldShortPoints.Where(h => h.ExemptFromNodeId is not null), h => Assert.False(h.IsCleared));
        TickOutOverTheLine(run);
        AssertHoldsShortOnTheWayBack(run);
    }

    /// <summary>
    /// On a forced rollout the stored route starts on the runway; the exit ends at the line, so the way up to it is cut off as the taxi
    /// starts. The aircraft still goes out over the line, and holds short there on the way back.
    /// </summary>
    [Fact]
    public void StoredOnAForcedRollout_GoesOutThenHoldsShortOnTheWayBack()
    {
        if (Arrive(static _ => true) is not { } run)
        {
            return;
        }

        Send(run, "CLANDF");
        TickUntil(run, () => OnTheRollout(run));
        AssertNoCrossingSaid(Send(run, "TAXI G C G RWY 28L"));
        TaxiRoute stored = Assert.IsType<TaxiRoute>(run.Aircraft.Phases?.TaxiRoute);
        Assert.DoesNotContain(stored.Segments[0].FromNodeId, Bars(run, "28R", "G"));

        TickOutOverTheLine(run);
        double farthestFt = 0.0;
        TickUntil(
            run,
            () =>
            {
                farthestFt = Math.Max(farthestFt, OutsideLinesOnGFt(run));
                bool holding = run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase;
                Assert.True(holding || (run.Aircraft.GroundSpeed > 0.5), $"stopped in {run.Aircraft.Phases?.CurrentPhase?.Name}");
                return holding;
            }
        );
        Assert.True(farthestFt > 100.0, $"held short on the way out, never more than {farthestFt:F0} ft past the line");
        AssertHoldsShortOnTheWayBack(run);
    }

    /// <summary>The crossing is read back once, in the form of the same block over a line the aircraft does not leave by.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TaxiWithCross_ReadsTheCrossingBackOnceAndCrossesWithoutStopping(bool afterExit)
    {
        Func<Run, bool> until = afterExit ? Exited : Exiting;
        if ((Arrive(until) is not { } control) || (Arrive(until) is not { } run))
        {
            return;
        }

        string ordinary = BlockReadback(control, BackAtB + ", CROSS 28R");
        string readback = BlockReadback(run, BackOverTheLine + ", CROSS 28R");

        Assert.Equal(2, readback.Split("cross runway 28R", StringSplitOptions.None).Length);
        Assert.Equal(TaxiwaysSaid().Replace(ordinary, "taxi via"), TaxiwaysSaid().Replace(readback, "taxi via"));
        TickUntil(run, () => run.Aircraft.GroundSpeed > 0.5);
        AssertCrossesOnceWithoutStopping(run);
    }

    /// <summary>
    /// HS 28R on the way out, between the passes, and between them after a CROSS: he holds at the line on the way back until a CROSS,
    /// and reads it back as a hold short he can make.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void HoldShortOfTheRunway_BindsTheWayBack(bool betweenPasses, bool crossedBefore)
    {
        if ((Arrive(Exiting) is not { } control) || (Arrive(Exiting) is not { } run))
        {
            return;
        }

        Send(control, BackAtB);
        string ordinary = SpokenReadback(control, "HS 28R");
        Send(run, BackOverTheLine);
        if (crossedBefore)
        {
            Send(run, "CROSS 28R");
        }

        if (betweenPasses)
        {
            TickOutOverTheLine(run);
        }

        Assert.Equal(ordinary, SpokenReadback(run, "HS 28R"));
        Assert.NotNull(LineOf(RouteOf(run)).ExemptFromNodeId);

        TickOutOverTheLine(run);
        AssertHoldsShortOnTheWayBack(run);
        Send(run, "CROSS 28R");
        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28L", "G"));
    }

    /// <summary>
    /// The route goes on along a taxiway past a hold short only when it does so past the pass that binds: C, driven between the two
    /// passes of the line, is no way on past it, and G, driven on across the runway, is.
    /// </summary>
    [Fact]
    public void WayOnPastTheHold_IsJudgedFromThePassThatBinds()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.Contains(staged.OutAndBack, s => s.TaxiwayName == "C");
        Assert.DoesNotContain(staged.Route.Segments.Skip(staged.Entry + 1), s => s.TaxiwayName == "C");

        Assert.False(GroundCommandHandler.ContinuesOnClearedTaxiwayPast(staged.Route, staged.Line, ["C"]), "C is judged from the way out");
        Assert.True(GroundCommandHandler.ContinuesOnClearedTaxiwayPast(staged.Route, staged.Line, ["C", "G"]), "G on past the line is not seen");
    }

    private void AssertRefusedAsNotHoldingShort(Run run)
    {
        CommandResult result = run.Engine.SendCommand(Callsign, "CROSS 28R");
        Output.WriteLine($"CROSS 28R: success={result.Success} message={result.Message}");
        Assert.False(result.Success);
        Assert.Equal("CROSS 28R: not holding short of runway 28R", result.Message);
    }

    [Fact]
    public void CrossAfterTheCrossingIsDone_IsRefused()
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, BackOverTheLine);
        Send(run, "CROSS 28R");
        AssertCrossesOnceWithoutStopping(run);

        AssertRefusedAsNotHoldingShort(run);
    }

    /// <summary>The arrival on the way out with <see cref="BackOverTheLine"/>, its route, the line passed twice and both passes.</summary>
    private sealed record TwicePassed(Run Run, TaxiRoute Route, HoldShortPoint Line, int Exit, int Entry)
    {
        /// <summary>The segments from the line outward to it again, the last one entering the runway.</summary>
        public List<TaxiRouteSegment> OutAndBack => Route.Segments[(Exit + 1)..(Entry + 1)];

        /// <summary>The first segment of the crossing, from the line onto the runway.</summary>
        public TaxiRouteSegment OntoTheRunway => Route.Segments[Entry + 1];
    }

    private TwicePassed? OnTheWayOut()
    {
        if (Arrive(Exiting) is not { } run)
        {
            return null;
        }

        Send(run, BackOverTheLine);
        TaxiRoute route = RouteOf(run);
        HoldShortPoint line = LineOf(route);
        (int exit, int entry) = PassesOf(route, line);
        Assert.True(exit < entry, "the route does not pass the line twice");
        return new TwicePassed(run, route, line, exit, entry);
    }

    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new() { Edge = segment.Edge.Edge.Directed(segment.Edge.ToNode, segment.Edge.FromNode), TaxiwayName = segment.TaxiwayName };

    private static IEnumerable<TaxiRouteSegment> WayBack(IEnumerable<TaxiRouteSegment> segments) => segments.Reverse().Select(Reversed);

    private static HoldShortPoint CrossingAt(int nodeId, string runway) =>
        new()
        {
            NodeId = nodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = runway,
        };

    /// <summary>Puts the aircraft on a route over <paramref name="segments"/>, stamped as a route being built is.</summary>
    private static void Drive(TwicePassed staged, List<TaxiRouteSegment> segments, List<HoldShortPoint> holds)
    {
        TaxiRoute route = staged.Route;
        route.Segments.Clear();
        route.Segments.AddRange(segments);
        route.HoldShortPoints.Clear();
        route.HoldShortPoints.AddRange(holds);
        route.CurrentSegmentIndex = 0;
        route.StampExitPasses(staged.Run.Layout);
    }

    /// <summary>
    /// Over 28R from its south line on G, out over the north one and back over both: a bare CROSS at the south line leaves the later
    /// crossing, entered at the north line, for its own CROSS.
    /// </summary>
    [Fact]
    public void BareCrossAtTheLineBefore_LeavesTheLaterEntryUncleared()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        int south = Assert.Single(Bars(staged.Run, "28R", "G"), id => id != staged.Line.NodeId);
        List<TaxiRouteSegment> across = staged.Route.Segments[(staged.Entry + 1)..(staged.Route.Segments.FindIndex(s => s.ToNodeId == south) + 2)];
        HoldShortPoint first = CrossingAt(south, staged.Line.TargetName!);
        HoldShortPoint later = CrossingAt(staged.Line.NodeId, staged.Line.TargetName!);
        Drive(staged, [.. WayBack(across), .. staged.OutAndBack, .. across], [first, later]);
        Assert.NotNull(later.ExemptFromNodeId);

        Send(staged.Run, "CROSS");

        Assert.True(first.IsCleared, "the bare CROSS did not clear the line ahead");
        Assert.False(later.IsCleared, "the bare CROSS cleared the later crossing");
    }

    /// <summary>In over the line, about on the runway and out over it again: once in, no crossing is left to clear.</summary>
    [Fact]
    public void CrossWithOnlyTheWayOutAhead_IsRefused()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        List<TaxiRouteSegment> inward = staged.OutAndBack[1..];
        HoldShortPoint line = CrossingAt(staged.Line.NodeId, staged.Line.TargetName!);
        Drive(staged, [.. inward, staged.OntoTheRunway, Reversed(staged.OntoTheRunway), staged.OutAndBack[0]], [line]);
        Assert.NotNull(line.ExemptFromNodeId);
        staged.Route.CurrentSegmentIndex = inward.Count + 1;

        AssertRefusedAsNotHoldingShort(staged.Run);
        Assert.False(line.IsCleared);
    }

    /// <summary>The same way in and out, on a route that ends at the line: leaving the runway there, he has no crossing to extend.</summary>
    [Fact]
    public void CrossWithTheRouteEndingOnTheWayOut_IsRefused()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        List<TaxiRouteSegment> inward = staged.OutAndBack[1..];
        HoldShortPoint line = CrossingAt(staged.Line.NodeId, staged.Line.TargetName!);
        line.EndsNoDestinationRoute = true;
        Drive(staged, [.. inward, staged.OntoTheRunway, Reversed(staged.OntoTheRunway)], [line]);
        Assert.NotNull(line.ExemptFromNodeId);
        staged.Route.CurrentSegmentIndex = inward.Count + 1;

        AssertRefusedAsNotHoldingShort(staged.Run);
    }

    /// <summary>
    /// Out over the line, to 28R's line on B, then back to the first: HS 28R arms the line on B, which binds first, and its readback
    /// answers for that one, not for the line he leaves by, which an earlier hold short could not make.
    /// </summary>
    [Fact]
    public void HoldShortOfTheRunway_ReadbackIsOfTheLineThatBindsFirst()
    {
        if (Arrive(Exiting) is not { } run)
        {
            return;
        }

        Send(run, BackAtB);
        TaxiRoute atB = RouteOf(run);
        List<int> barsOnB = Bars(run, "28R", "B");
        int toB = atB.Segments.FindIndex(s => barsOnB.Contains(s.ToNodeId));
        Send(run, BackOverTheLine);
        TaxiRoute route = RouteOf(run);
        HoldShortPoint line = LineOf(route);
        (int exit, int entry) = PassesOf(route, line);
        var staged = new TwicePassed(run, route, line, exit, entry);
        int outOnAtB = atB.Segments.FindIndex(s => s.ToNodeId == line.NodeId) + 1;
        HoldShortPoint nearB = CrossingAt(atB.Segments[toB].ToNodeId, line.TargetName!);
        Drive(staged, [.. route.Segments[..(exit + 1)], .. atB.Segments[outOnAtB..(toB + 1)], .. route.Segments[(exit + 1)..]], [line, nearB]);
        line.Unable = true;

        string readback = SpokenReadback(run, "HS 28R");

        Assert.Equal(HoldShortReason.ExplicitHoldShort, nearB.Reason);
        Assert.Equal(HoldShortReason.RunwayCrossing, line.Reason);
        Assert.DoesNotContain("unable", readback, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A path that ends clear of the runway passes the line once; the way on to the stand comes back over it, so the line then holds on
    /// that pass and is left freely on the first. No typed stand of KOAK or KSFO is known to give such a route.
    /// </summary>
    [Fact]
    public void ParkingExtensionBackOverTheExitLine_BindsTheLaterPass()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        HoldShortPoint line = CrossingAt(staged.Line.NodeId, staged.Line.TargetName!);
        var path = new TaxiRoute { Segments = staged.Route.Segments[..(staged.Exit + 2)], HoldShortPoints = [line] };
        path.StampExitPasses(staged.Run.Layout);
        Assert.Null(line.ExemptFromNodeId);

        TaxiRoute extended = GroundCommandHandler.ExtendedParkingRoute(staged.Run.Layout, path, [.. staged.Route.Segments], [line], []);

        Assert.Null(extended.HoldAtSegmentEnd(staged.Exit));
        Assert.Same(line, extended.HoldAtSegmentEnd(staged.Entry));
    }

    private static TaxiRoute CutBeforeG(TaxiRoute route, AirportGroundLayout layout, int fromSegment) =>
        Assert.IsType<TaxiRoute>(
            GroundCommandHandler.HoldShortBeforeTaxiway(
                route,
                layout,
                fromSegment,
                new GroundCommandHandler.TaxiwayCut("G", Warning: null, EndsNoDestinationRoute: false)
            )
        );

    /// <summary>Cut where it leaves the runway, the route ends at the line, so the line holds there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RouteCutOnTheWayOut_HoldsAtTheLine(bool cleared)
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        staged.Line.IsCleared = cleared;

        TaxiRoute held = CutBeforeG(staged.Route, staged.Run.Layout, staged.Exit + 1);

        Assert.Equal(staged.Exit + 1, held.Segments.Count);
        HoldShortPoint? end = held.HoldAtSegmentEnd(staged.Exit);
        Assert.NotNull(end);
        Assert.NotSame(staged.Line, end);
        Assert.False(end.IsCleared);
        Assert.Null(end.ExemptFromNodeId);
    }

    /// <summary>Cut at the later crossing, cleared, the route holds there again, and still leaves the runway freely.</summary>
    [Fact]
    public void RouteCutAtTheClearedCrossing_HoldsThereAndLeavesFreely()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        staged.Line.IsCleared = true;

        TaxiRoute held = CutBeforeG(staged.Route, staged.Run.Layout, staged.Entry + 1);

        Assert.Equal(staged.Entry + 1, held.Segments.Count);
        Assert.Null(held.HoldAtSegmentEnd(staged.Exit));
        HoldShortPoint? end = held.HoldAtSegmentEnd(staged.Entry);
        Assert.NotNull(end);
        Assert.False(end.IsCleared);
        Assert.True(staged.Line.IsCleared, "the cut uncleared the complete route's own hold");
    }

    /// <summary>With the way out cut off, the hold at the crossing binds from every side.</summary>
    [Fact]
    public void RouteCutBeforeTheWayOut_KeepsNoExemption()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        List<TaxiRouteSegment> inward = staged.OutAndBack[1..];
        HoldShortPoint line = CrossingAt(staged.Line.NodeId, staged.Line.TargetName!);
        Drive(staged, [.. inward, staged.OntoTheRunway, Reversed(staged.OntoTheRunway), staged.OutAndBack[0]], [line]);
        Assert.NotNull(line.ExemptFromNodeId);
        line.IsCleared = true;

        TaxiRoute held = CutBeforeG(staged.Route, staged.Run.Layout, inward.Count);

        HoldShortPoint end = Assert.Single(held.HoldShortPoints);
        Assert.False(end.IsCleared);
        Assert.Null(end.ExemptFromNodeId);
    }

    [Fact]
    public void RouteCutAtTheUnclearedCrossing_SharesTheHold()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        TaxiRoute held = CutBeforeG(staged.Route, staged.Run.Layout, staged.Entry + 1);

        Assert.Same(staged.Line, held.HoldAtSegmentEnd(staged.Entry));
        Assert.Null(held.HoldAtSegmentEnd(staged.Exit));
    }

    private static TaxiRouteSegment Along(IGroundEdge edge, GroundNode from) =>
        new() { Edge = edge.Directed(from, edge.OtherNode(from)), TaxiwayName = edge.TaxiwayName };

    /// <summary>
    /// Out over a bar of <paramref name="crossed"/> on <paramref name="standing"/> and off that runway: the segment that leaves the
    /// crossed runway over the bar first, the first segment that is not on <paramref name="standing"/> last.
    /// </summary>
    private static List<TaxiRouteSegment> OutOverABarAndOff(AirportGroundLayout layout, string standing, string crossed)
    {
        foreach (GroundNode bar in layout.GetRunwayHoldShortNodes(crossed, [RunwayIdentifier.Parse(standing)]))
        {
            IGroundEdge? inside = bar.Edges.FirstOrDefault(e =>
                e.MatchesRunway(standing) && HoldShortAnnotator.IsBarLeavingRunway(layout, Along(e, e.OtherNode(bar)))
            );
            if ((inside is not null) && (WayOff(standing, Along(inside, inside.OtherNode(bar))) is { } way))
            {
                return way;
            }
        }

        throw new InvalidOperationException($"no bar of {crossed} on {standing} with a way off");
    }

    /// <summary>
    /// The shortest way on from <paramref name="first"/>, in segments, that ends with the first one off <paramref name="standing"/>, itself
    /// included; null when there is none.
    /// </summary>
    private static List<TaxiRouteSegment>? WayOff(string standing, TaxiRouteSegment first)
    {
        HashSet<int> seen = [first.FromNodeId, first.ToNodeId];
        Queue<List<TaxiRouteSegment>> ways = new([
            [first],
        ]);
        while (ways.TryDequeue(out List<TaxiRouteSegment>? way))
        {
            if (!way[^1].Edge.Edge.MatchesRunway(standing))
            {
                return way;
            }

            GroundNode at = way[^1].Edge.ToNode;
            foreach (IGroundEdge edge in at.Edges.Where(e => seen.Add(e.OtherNode(at).Id)))
            {
                ways.Enqueue([.. way, Along(edge, at)]);
            }
        }

        return null;
    }

    /// <summary>
    /// Real KSFO, since no KOAK runway crosses 28L or 28R: a route along 28R out over 1L's bar and back later has no crossing the LAHSO
    /// hold protects until it comes back; one going in over that bar has it there.
    /// </summary>
    [Fact]
    public void LahsoCrossing_IsTheBarTheRouteEntersBy()
    {
        TestVnasData.EnsureInitialized();
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        List<TaxiRouteSegment> way = OutOverABarAndOff(layout, "28R", "01L");
        int bar = way[0].ToNodeId;
        Output.WriteLine($"01L's bar #{bar} on 28R, way {string.Join(" ", way.Select(s => $"{s.TaxiwayName}>{s.ToNodeId}"))}");
        var leaves = new TaxiRoute { Segments = [.. way, .. WayBack(way)], HoldShortPoints = [CrossingAt(bar, "01L/19R")] };
        leaves.StampExitPasses(layout);
        var enters = new TaxiRoute { Segments = [.. WayBack(way[..^1])], HoldShortPoints = [CrossingAt(bar, "01L/19R")] };
        enters.StampExitPasses(layout);

        Assert.Equal(way[0].FromNodeId, leaves.HoldShortPoints[0].ExemptFromNodeId);
        Assert.Null(GroundCommandHandler.LahsoBoundCrossing(leaves, "01L", "28R"));
        Assert.Same(enters.HoldShortPoints[0], GroundCommandHandler.LahsoBoundCrossing(enters, "01L", "28R"));
    }
}

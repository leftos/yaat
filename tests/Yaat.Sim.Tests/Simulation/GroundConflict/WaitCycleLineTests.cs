using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// YAAT-3938: the conflict detector's wait-for graph. Every stop the pass sets is an edge from the stopped aircraft to the one it
/// stops for; a cycle of edges among aircraft at rest is a standoff neither can leave, and the RPO gets one amber line for it,
/// carried by the lowest callsign, naming each aircraft and the path it blocks. A one-way wait gets no line. Real SFO stands
/// and taxiways, each stand's real aircraft type.
/// </summary>
public class WaitCycleLineTests(ITestOutputHelper output)
{
    private const string First = "UAL301";
    private const string Second = "UAL302";
    private const string Pusher = "UAL462";
    private const string Late = "AAL301";

    /// <summary>The push parked late at D1 that waits on its stand for the tow held short of it.</summary>
    private const string HeldShortWaiter = "UAL300";
    private const string TaxiA = "TAXI A";

    /// <summary>Both pushes off F6 and F7 reach their hold well inside this.</summary>
    private const int PushBudgetSeconds = 300;

    /// <summary>Slower than this, an aircraft counts as standing still, knots.</summary>
    private const double StillKts = 0.1;

    /// <summary>How far each of F6 and F7 must get once F6 is given the advised TAXI, feet.</summary>
    private const double TaxiedAwayFt = 100.0;

    /// <summary>How long F6 and F7 get to move once F6 is given the advised TAXI, seconds.</summary>
    private const int AdvisedMoveSeconds = 120;

    /// <summary>The words every wait-cycle line carries.</summary>
    private const string CycleWords = "are blocking each other";

    /// <summary>F6 held in its push beside F7, F7 then sent to taxi through it.</summary>
    private const string F6F7Line = $"{First} and {Second} are blocking each other ({First} pushing, {Second} taxiing): give {First} a TAXI";

    /// <summary>The push off C7 unmoved on its stand, the B763 parked late at C9 cleared to taxi and waiting on its stand for it.</summary>
    private const string C7C9Line = $"{Late} and {Pusher} are blocking each other ({Late} taxiing, {Pusher} pushing): give {Pusher} a new PUSH";

    /// <summary>
    /// F6 and F7 pushed in the same second, F7 then cleared to taxi through F6: one line, on F6, said once over the 60 s standoff
    /// though F6's stop flickers pass to pass (the graph carries the last pass's edges), and neither moves. The TAXI the line
    /// advises for F6 then gets both on their way.
    /// </summary>
    [Fact]
    public void F6HeldInItsPush_F7SentToTaxiThroughIt_OneCycleLineOnTheLowestCallsign()
    {
        if (HoldF6ForF7() is not { } run)
        {
            return;
        }

        Send(run.Ground, Second, TaxiA);
        Tick(run.Ground, 60);
        output.WriteLine($"lines [{string.Join(" | ", run.Lines)}]");
        Assert.True(run.First.GroundSpeed < StillKts, FormattableString.Invariant($"{First} moving at {run.First.GroundSpeed:F2} kt"));
        Assert.True(run.Second.GroundSpeed < StillKts, FormattableString.Invariant($"{Second} moving at {run.Second.GroundSpeed:F2} kt"));
        Assert.Equal([(First, F6F7Line)], CycleLines(run.Lines));

        Send(run.Ground, First, TaxiA);
        LatLon firstFrom = run.First.Position;
        LatLon secondFrom = run.Second.Position;
        int both = SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => (FeetFrom(firstFrom, run.First) >= TaxiedAwayFt) && (FeetFrom(secondFrom, run.Second) >= TaxiedAwayFt),
            AdvisedMoveSeconds,
            eachSecond: null
        );
        Assert.True(both > 0, $"the advised TAXI for {First} did not get both {TaxiedAwayFt} ft on within {AdvisedMoveSeconds} s");
    }

    /// <summary>
    /// A push off C7 waiting on its stand for a B763 parked late at C9, which is then cleared to taxi and waits on its own stand for
    /// the push: a cycle, so the late aircraft (the lower callsign) carries one line telling the RPO to give the push a new PUSH,
    /// and the push's own late-park warning stays as it was.
    /// </summary>
    [Fact]
    public void LateParkedAtC9GivenTaxi_PushOffC7Unmoved_OneCycleLine_AndTheLateParkWarningStays()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        List<(string From, string Text)> lines = Listen(ground);
        (AircraftState pusher, AircraftState late) = StageLateParkedTaxi(ground);
        Tick(ground, 60);
        output.WriteLine($"lines [{string.Join(" | ", lines)}]");
        Assert.True(StandPresence.WaitsOnStand(late), $"{Late} no longer waits on its stand: {late.Phases?.CurrentPhase?.Name}");
        Assert.True(StandPresence.PushWaitsOnStand(pusher), $"{Pusher} no longer waits on its stand: {pusher.Phases?.CurrentPhase?.Name}");
        Assert.Equal([(Late, C7C9Line)], CycleLines(lines));
        Assert.Single(lines, l => (l.From == Pusher) && l.Text.StartsWith($"{Pusher} is held at C7 for {Late}", StringComparison.Ordinal));
    }

    /// <summary>The C7/C9 cycle's line is said once over two minutes of standoff, and once more after a snapshot restore.</summary>
    [Fact]
    public void LateParkedCycle_SaidOnceWhileItStands_AndOnceMoreAfterARestore()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        List<(string From, string Text)> lines = Listen(ground);
        StageLateParkedTaxi(ground);
        Tick(ground, 60);
        Assert.Single(CycleLines(lines));
        Tick(ground, 60);
        Assert.Single(CycleLines(lines));

        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ground.Engine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        Tick(ground, 30);
        output.WriteLine($"lines [{string.Join(" | ", lines)}]");
        Assert.Equal([(Late, C7C9Line), (Late, C7C9Line)], CycleLines(lines));
    }

    /// <summary>F6 held in its push for F7, which only holds after its own push: a one-way wait, so no cycle line.</summary>
    [Fact]
    public void F6HeldForF7HoldingAfterItsPush_OneWayWait_NoCycleLine()
    {
        if (HoldF6ForF7() is not { } run)
        {
            return;
        }

        Tick(run.Ground, 60);
        output.WriteLine($"lines [{string.Join(" | ", run.Lines)}]");
        Assert.Empty(CycleLines(run.Lines));
    }

    /// <summary>
    /// A BREAK to the push in the C7/C9 cycle lifts its stop for the break's 15 s, so the cycle is gone and its members forget the
    /// line after two passes without it (<see cref="GroundConflictDetector.WaitCycleClearPasses"/>); once the break runs out the
    /// standoff stands again and the line is said again. Detector passes alone, a second apart,
    /// so nothing moves while the break lasts.
    /// </summary>
    [Fact]
    public void LateParkedCycle_BreakLiftsIt_AndTheLineIsSaidAgainOnceTheBreakRunsOut()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState late) = StageLateParkedTaxi(ground);
        Tick(ground, 10);
        Assert.NotNull(late.Ground.AnnouncedWaitCycle);
        Send(ground, Pusher, "BREAK");
        List<AircraftState> world = [pusher, late];
        late.PendingWarnings.Clear();
        GroundConflictDetector.ApplySpeedLimits(world, ground.Layout, 1.0);
        Assert.NotNull(late.Ground.AnnouncedWaitCycle);
        GroundConflictDetector.ApplySpeedLimits(world, ground.Layout, 1.0);
        Assert.Null(late.Ground.AnnouncedWaitCycle);
        Assert.Null(pusher.Ground.AnnouncedWaitCycle);
        for (int s = 0; s < 20; s++)
        {
            GroundConflictDetector.ApplySpeedLimits(world, ground.Layout, 1.0);
        }

        output.WriteLine($"pending [{string.Join(" | ", late.PendingWarnings)}]; break {pusher.Ground.ConflictBreakRemainingSeconds}");
        Assert.Equal([C7C9Line], late.PendingWarnings);
    }

    /// <summary>
    /// YAAT-3928's order, measured: F6 held in its push for F7 holding after its own, and F6 (not F7) cleared to taxi. F7 has no
    /// stop of its own, so the wait runs one way and no cycle line comes.
    /// </summary>
    [Fact]
    public void Yaat3928_F6TaxiedWhileF7HoldsAfterItsPush_Measured()
    {
        if (HoldF6ForF7() is not { } run)
        {
            return;
        }

        LatLon from = run.First.Position;
        Send(run.Ground, First, TaxiA);
        Tick(run.Ground, 180);
        double movedFt = GeoMath.DistanceNm(from, run.First.Position) * GeoMath.FeetPerNm;
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{First} {run.First.Phases?.CurrentPhase?.Name} moved {movedFt:F1} ft, {run.First.GroundSpeed:F2} kt, limit "
                    + $"{run.First.Ground.SpeedLimit}, yielding to {run.First.Ground.AutoYieldTarget ?? "nobody"}; "
                    + $"{Second} {run.Second.Phases?.CurrentPhase?.Name} limit {run.Second.Ground.SpeedLimit}; "
                    + $"lines [{string.Join(" | ", run.Lines)}]"
            )
        );
        Assert.Empty(CycleLines(run.Lines));
    }

    /// <summary>
    /// The push off C7 in the C7/C9 cycle told to BREAK, measured to decide whether the line may also offer "let AAL301 out
    /// first": the BREAK does not keep the push on its stand, it pushes on (about 56 ft) until it stops again, and the late aircraft
    /// at C9 waits on its stand for it throughout, never moving. So the line keeps "give UAL462 a new PUSH" alone.
    /// </summary>
    [Fact]
    public void LateParkedCycle_PushToldToBreak_PushesOn_AndTheLateAircraftStaysOnItsStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState late) = StageLateParkedTaxi(ground);
        Tick(ground, 10);
        LatLon pusherFrom = pusher.Position;
        LatLon lateFrom = late.Position;
        Send(ground, Pusher, "BREAK");
        for (int s = 1; s <= 30; s++)
        {
            ground.Engine.TickOneSecond();
            output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"t={s}: {Pusher} {pusher.Phases?.CurrentPhase?.Name} moved {FeetFrom(pusherFrom, pusher):F1} ft limit "
                        + $"{pusher.Ground.SpeedLimit}; {Late} {late.Phases?.CurrentPhase?.Name} waits={StandPresence.WaitsOnStand(late)} "
                        + $"moved {FeetFrom(lateFrom, late):F1} ft limit {late.Ground.SpeedLimit} yield {late.Ground.AutoYieldTarget ?? "-"}"
                )
            );
        }

        Assert.True(FeetFrom(pusherFrom, pusher) > 1.0, $"{Pusher} stayed on its stand after the BREAK");
        Assert.True(FeetFrom(lateFrom, late) < 0.1, FormattableString.Invariant($"{Late} moved {FeetFrom(lateFrom, late):F1} ft"));
        Assert.True(StandPresence.WaitsOnStand(late), $"{Late} no longer waits on its stand: {late.Phases?.CurrentPhase?.Name}");
        Assert.Equal(Pusher, late.Ground.AutoYieldTarget);
    }

    /// <summary>
    /// A tow moving off C5 held short of an aircraft parked late at D1 and given a PUSH, which waits on its stand for the tow: a
    /// cycle, but the held-short line already tells the RPO what to do, so no aircraft gets a wait-cycle line.
    /// </summary>
    [Fact]
    public void HeldShortOfALateParkedPush_TheHeldShortLineStands_NoCycleLineForAnyone()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState mover = SfoGroundHarness.SpawnParked(ground, Pusher, "B739", "C5");
        mover.Ground.ParkingSpot = "C5";
        Send(ground, Pusher, "PUSH $5A");
        SfoGroundHarness.TickUntil(ground.Engine, () => mover.Phases?.CurrentPhase is not PushbackPhase { HasMoved: false }, PushBudgetSeconds, null);
        Tick(ground, 30);
        AircraftState waiting = SfoGroundHarness.SpawnParked(ground, HeldShortWaiter, "B38M", "D1");
        waiting.Ground.ParkingSpot = "D1";
        List<(string From, string Text)> lines = Listen(ground);
        Send(ground, HeldShortWaiter, "PUSH");
        Tick(ground, 300);
        output.WriteLine($"lines [{string.Join(" | ", lines)}]");
        Assert.Contains(Pusher, waiting.Ground.TowWaitsFor);
        Assert.Equal(0.0, mover.Ground.SpeedLimit);
        Assert.Equal(HeldShortWaiter, mover.Ground.AutoYieldTarget);
        Assert.Contains(lines, l => l.Text.StartsWith($"{Pusher} is held short of {HeldShortWaiter} at D1", StringComparison.Ordinal));
        Assert.Empty(CycleLines(lines));
    }

    /// <summary>
    /// A pass over a real SFO world whose aircraft were never stopped allocates nothing in the wait-for graph: no stop edges, no
    /// carried edges, no cycle search.
    /// </summary>
    [Fact]
    public void JudgeWaitGraph_NoStops_AllocatesNothing()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        SpawnAtStand(ground, First, "F6");
        SpawnAtStand(ground, Second, "F7");
        SfoGroundHarness.SpawnParked(ground, Pusher, "B739", "C7");
        Tick(ground, 2);
        List<AircraftState> world = [.. ground.Engine.World.GetSnapshot()];
        GroundConflictDetector.JudgeWaitGraph(world, null);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int pass = 0; pass < 100; pass++)
        {
            GroundConflictDetector.JudgeWaitGraph(world, null);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>
    /// Edges in, lines out: a cycle seen in only one pass is not said, and a cycle standing two passes in a row is said once, on the
    /// lowest callsign; aircraft with no phase do nothing the parentheses name.
    /// </summary>
    [Fact]
    public void JudgeWaitGraph_CycleTwoPassesInARow_SaidOnceOnTheLowestCallsign()
    {
        AircraftState a = Synthetic("AAA1");
        AircraftState b = Synthetic("BBB2");
        List<AircraftState> world = [b, a];

        GroundConflictDetector.JudgeWaitGraph(world, [new(a, b, EdgeKind.Hard), new(b, a, EdgeKind.Hard)]);
        Assert.Empty(a.PendingWarnings);
        GroundConflictDetector.JudgeWaitGraph(world, [new(a, b, EdgeKind.Hard), new(b, a, EdgeKind.Hard)]);
        GroundConflictDetector.JudgeWaitGraph(world, [new(a, b, EdgeKind.Hard), new(b, a, EdgeKind.Hard)]);

        Assert.Equal(["AAA1 and BBB2 are blocking each other: move one of them"], a.PendingWarnings);
        Assert.Empty(b.PendingWarnings);
    }

    /// <summary>
    /// Edges in, lines out: a waiter stopped one pass and released the next (a positive limit) leaves no carried edge, so its
    /// blocker's new stop for it forms no cycle and no line comes, however long the blocker waits.
    /// </summary>
    [Fact]
    public void JudgeWaitGraph_ReleasedWaitersCarriedEdge_FormsNoCycleWithItsBlockersNewStop()
    {
        AircraftState a = Synthetic("AAA1");
        AircraftState b = Synthetic("BBB2");
        List<AircraftState> world = [a, b];

        GroundConflictDetector.JudgeWaitGraph(world, [new(a, b, EdgeKind.Hard)]);
        a.Ground.SpeedLimit = 5.0;
        for (int pass = 0; pass < 3; pass++)
        {
            GroundConflictDetector.JudgeWaitGraph(world, [new(b, a, EdgeKind.Hard)]);
        }

        Assert.Empty(a.PendingWarnings);
        Assert.Empty(b.PendingWarnings);
    }

    /// <summary>
    /// The cycle finder alone: a three-aircraft cycle with an aircraft waiting into it, a separate two-aircraft cycle and a chain
    /// give the two cycles, each in ordinal callsign order, the cycles ordered by their first callsign.
    /// </summary>
    [Fact]
    public void FindWaitCycles_ThreeCycleTwoCycleAndChain_GivesEachCycleInCallsignOrder()
    {
        (string, string)[] edges =
        [
            ("UAL3", "UAL1"),
            ("UAL1", "UAL2"),
            ("UAL2", "UAL3"),
            ("DAL9", "UAL1"),
            ("SWA2", "AAL5"),
            ("AAL5", "SWA2"),
            ("N1", "N2"),
            ("N2", "N3"),
        ];

        List<IReadOnlyList<string>> cycles = GroundConflictDetector.FindWaitCycles(edges);

        Assert.Equal(2, cycles.Count);
        Assert.Equal(["AAL5", "SWA2"], cycles[0]);
        Assert.Equal(["UAL1", "UAL2", "UAL3"], cycles[1]);
        Assert.Empty(GroundConflictDetector.FindWaitCycles([("N1", "N2"), ("N2", "N3"), ("N4", "N2")]));
    }

    /// <summary>The F6/F7 pair once F6 is held at rest in its push for F7, with every warning line and who it was given to.</summary>
    private sealed record F6F7Hold(SfoGround Ground, AircraftState First, AircraftState Second, List<(string From, string Text)> Lines);

    /// <summary>F6 and F7 pushed in the same second, ticked until F7 holds after its own push and F6's holding line is said.</summary>
    private F6F7Hold? HoldF6ForF7()
    {
        if (Build() is not { } ground)
        {
            return null;
        }

        AircraftState first = SpawnAtStand(ground, First, "F6");
        AircraftState second = SpawnAtStand(ground, Second, "F7");
        List<(string From, string Text)> lines = Listen(ground);
        Send(ground, First, "PUSH");
        Send(ground, Second, "PUSH");
        int held = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
                (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
                && (first.Phases?.CurrentPhase is PushbackPhase)
                && (first.GroundSpeed <= TugReleasePhase.AtRestKts)
                && (first.Ground.SpeedLimit is <= 0.0)
                && (first.Ground.TowPushHold is { Announced: true }),
            PushBudgetSeconds,
            eachSecond: null
        );
        Assert.True(held > 0, $"{First} never came to rest held in its push while {Second} holds after its own");
        return new F6F7Hold(ground, first, second, lines);
    }

    /// <summary>
    /// The push off C7 given its push, a B763 spawned parked late at C9 in its path, the push seen waiting for it, and the late
    /// aircraft cleared to taxi via A, which waits on its stand for the unmoved push.
    /// </summary>
    private (AircraftState Pusher, AircraftState Late) StageLateParkedTaxi(SfoGround ground)
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B739", "C7");
        pusher.Ground.ParkingSpot = "C7";
        Send(ground, Pusher, "PUSH T5B");
        AircraftState late = SfoGroundHarness.SpawnParked(ground, Late, "B763", "C9");
        late.Ground.ParkingSpot = "C9";
        Tick(ground, 3);
        Assert.Contains(Late, pusher.Ground.TowWaitsFor);
        Send(ground, Late, TaxiA);
        Assert.True(StandPresence.WaitsOnStand(late), $"{Late} does not wait on its stand: {late.Phases?.CurrentPhase?.Name}");
        return (pusher, late);
    }

    /// <summary>What the line tells the RPO to do with two taxiers.</summary>
    private const string TwoTaxiersAdvice = "push one back (PUSHP) or taxi it another way (TAXI)";

    /// <summary>
    /// What the line tells the RPO by what each member of the cycle is doing: two taxiers, FOLLOWG included, are told apart by a
    /// PUSHP or another TAXI; a taxier and a push off its stand by a TAXI for the push; a pull or a third aircraft gets no command.
    /// </summary>
    [Theory]
    [InlineData("taxi,taxi", "AAA1 and BBB2", "AAA1 taxiing, BBB2 taxiing", TwoTaxiersAdvice)]
    [InlineData("taxi,follow", "AAA1 and BBB2", "AAA1 taxiing, BBB2 taxiing", TwoTaxiersAdvice)]
    [InlineData("taxi,pull", "AAA1 and BBB2", "AAA1 taxiing, BBB2 pulling", "move one of them")]
    [InlineData("taxi,push", "AAA1 and BBB2", "AAA1 taxiing, BBB2 pushing", "give BBB2 a TAXI")]
    [InlineData("taxi,taxi,taxi", "AAA1, BBB2 and CCC3", "AAA1 taxiing, BBB2 taxiing, CCC3 taxiing", "move one of them")]
    public void JudgeWaitGraph_TheAdviceFollowsWhatEachMemberIsDoing(string phases, string names, string doing, string advice)
    {
        string[] callsigns = ["AAA1", "BBB2", "CCC3"];
        List<AircraftState> world = [.. phases.Split(',').Zip(callsigns, (activity, callsign) => Doing(callsign, activity))];
        for (int pass = 0; pass < 2; pass++)
        {
            GroundConflictDetector.JudgeWaitGraph(
                world,
                [.. world.Select((waiter, i) => new WaitEdge(waiter, world[(i + 1) % world.Count], EdgeKind.Hard))]
            );
        }

        Assert.Equal([$"{names} are blocking each other ({doing}): {advice}"], world[0].PendingWarnings);
    }

    /// <summary>An aircraft at rest in the phase <paramref name="activity"/> names; a push or pull has left its stand.</summary>
    private static AircraftState Doing(string callsign, string activity)
    {
        AircraftState aircraft = Synthetic(callsign);
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(
            activity switch
            {
                "taxi" => new TaxiingPhase(),
                "follow" => new FollowingPhase("LEAD1"),
                "push" => TowOffStand(aircraft, PushbackLegKind.Push),
                "pull" => TowOffStand(aircraft, PushbackLegKind.Pull),
                _ => throw new ArgumentOutOfRangeException(nameof(activity), activity, "no such activity"),
            }
        );
        return aircraft;
    }

    private static PushbackPhase TowOffStand(AircraftState aircraft, PushbackLegKind kind) =>
        new()
        {
            Move = TugMove.Straight(kind, 100.0),
            PlannedEnd = aircraft.Position,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };

    /// <summary>An aircraft on the ground at rest with no phase, for judging edges by hand.</summary>
    private static AircraftState Synthetic(string callsign) =>
        new()
        {
            Callsign = callsign,
            AircraftType = "B738",
            IsOnGround = true,
            Ground = new AircraftGroundOps(),
        };

    private static double FeetFrom(LatLon from, AircraftState aircraft) => GeoMath.DistanceNm(from, aircraft.Position) * GeoMath.FeetPerNm;

    private static List<(string From, string Text)> CycleLines(List<(string From, string Text)> lines) =>
        [.. lines.Where(l => l.Text.Contains(CycleWords, StringComparison.Ordinal))];

    private static List<(string From, string Text)> Listen(SfoGround ground)
    {
        List<(string From, string Text)> lines = [];
        ground.Engine.WarningEmitted += (from, text) => lines.Add((from, text));
        return lines;
    }

    private SfoGround? Build() => SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);

    private void Send(SfoGround ground, string callsign, string command)
    {
        CommandResult result = ground.Engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
    }

    private static void Tick(SfoGround ground, int seconds)
    {
        for (int t = 0; t < seconds; t++)
        {
            ground.Engine.TickOneSecond();
        }
    }

    /// <summary>An aircraft of the stand's usual type parked at it.</summary>
    private static AircraftState SpawnAtStand(SfoGround ground, string callsign, string stand)
    {
        string type = RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, type, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }
}

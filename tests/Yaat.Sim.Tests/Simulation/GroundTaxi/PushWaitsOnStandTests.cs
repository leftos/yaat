using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A push off a stand that has not moved yet is a parked aircraft to everyone else: traffic passes it as it passes one parked
/// there, another push is planned round it as round one at its stand, an arrival is not given its gate, and the gate stays its
/// own until the tug first moves it. Real SFO stands and taxiways, each stand's real aircraft type.
/// </summary>
public class PushWaitsOnStandTests(ITestOutputHelper output)
{
    private const string Pusher = "UAL462";
    private const string Other = "UAL300";
    private const string Stand = "D2";
    private const string OtherStand = "D3";
    private const string Push = "PUSH $5A";

    /// <summary>Well past the time a push off these stands takes to start moving.</summary>
    private const int BudgetSeconds = 300;

    private const string Third = "UAL301";

    /// <summary>How long UAL301's playback is watched sub-tick by sub-tick after the two TAXI A, seconds.</summary>
    private const int HeldPlaybackSeconds = 30;

    /// <summary>How long UAL300 must stay held after it is first stopped for UAL301, seconds.</summary>
    private const int YielderHeldSeconds = 40;

    /// <summary>How long the two cleared TAXI A beside the waiting push are watched for a standoff, seconds.</summary>
    private const int NoStandoffSeconds = 60;

    /// <summary>How long a push is watched waiting before the aircraft it waits for is moved on, seconds.</summary>
    private const int WaitSeconds = 30;

    /// <summary>The layout node in SFO's D alley where only D2's pull onto spot 5A, after its reversal, reaches an aircraft.</summary>
    private const int AlleyNodeBeyondReversal = 503;

    /// <summary>The layout node in SFO's D alley ahead of where D4's pull onto spot 5A ends, inside only the tug's sweep.</summary>
    private const int AlleyNodeAheadOfPull = 1250;

    /// <summary>The layout node in SFO's D alley from which a taxi on A leaves D2's path and crosses it again.</summary>
    private const int AlleyNodeCrossingBack = 501;

    /// <summary>The layout node on taxiway A a FOLLOWG lead stands at for the follow route to cross D2's path again.</summary>
    private const int FollowLeadNode = 69;

    private const double UsualFloorFt = GroundOutlineSweep.WingtipBufferFt - GroundOutlineSweep.OutlineClearanceSlackFt;

    /// <summary>The stand D2's tow to a stand ends on.</summary>
    private const string TowDestination = "D4";

    /// <summary>The live-traffic shadow standing in D2's push path.</summary>
    private const string ShadowCallsign = "SWA900";

    /// <summary>The layout node and heading where an aircraft being pulled puts only its tug into D2's push path.</summary>
    private const int PullingFoulingNode = 500;

    private const double PullingFoulingHeading = 60.0;

    /// <summary>The layout node of D3's stand, where the tow pushed straight back off it starts.</summary>
    private const int OtherStandNode = 979;

    /// <summary>The nose heading the tow pushed straight back off D3 keeps, true degrees.</summary>
    private const double StraightTowNoseDeg = 330.0;

    /// <summary>
    /// How far the tow off D3 is pushed straight back, feet: the straight's end keeps clear of D2's path, while the same straight
    /// flown <see cref="StraightTowOvershootFt"/> further comes into it.
    /// </summary>
    private const double StraightTowFt = 101.0;

    /// <summary>How far past the end of the tow off D3's straight its outline is inside D2's path, feet.</summary>
    private const double StraightTowOvershootFt = 20.0;

    /// <summary>How long a push whose way has cleared is given to start moving, seconds.</summary>
    private const int SecondsToStart = 3;

    /// <summary>How far ahead of <see cref="PullingFoulingNode"/>, inside D2's push path, the tow pushed out and pulled back starts, feet.</summary>
    private const double PushedOutAheadFt = 40.0;

    /// <summary>How far behind <see cref="PullingFoulingNode"/>, out of D2's push path, that tow is pushed before its reversal, feet.</summary>
    private const double PushedOutBehindFt = 100.0;

    /// <summary>How far past <see cref="PullingFoulingNode"/> a tow pulled out of D2's path along the line from the alley ends, feet.</summary>
    private const double TowOutBeyondFt = 150.0;

    /// <summary>The stand inside D2's path to spot 5A an aircraft parks on after D2's push was accepted.</summary>
    private const string LateStand = "D3";

    /// <summary>The aircraft parked late in D2's path, ordered before <see cref="Other"/> so the push names it first.</summary>
    private const string LateCallsign = "AAL301";

    /// <summary>How far from its stand a taxi off it has gone to count as away, feet.</summary>
    private const double TaxiAwayFt = 200.0;

    /// <summary>A stand outside D2's path to spot 5A.</summary>
    private const string FarStand = "D15";

    /// <summary>The aircraft on D5, pushed into the alley and cleared to taxi, points at D4, which pushes after it.</summary>
    [Fact]
    public void TaxiingAircraftPointingAtAnUnmovedPush_IsLimitedAsBesideTheSameAircraftParked()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState mover) = Stage(ground, "D4", "D5");
        CommandResult first = ground.Engine.SendCommand(Other, "PUSH");
        Assert.True(first.Success, first.Message);
        TickUntil(ground, () => mover.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        CommandResult taxi = ground.Engine.SendCommand(Other, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        for (int t = 0; t < 5; t++)
        {
            ground.Engine.TickOneSecond();
        }

        (double? Limit, string? Target) parked = Limits(ground, mover, pusher);
        Assert.True(parked.Limit is not null, $"parked reading has no limit: {parked}");
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        Assert.True(push.Success, push.Message);
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        (double? Limit, string? Target) unmoved = Limits(ground, mover, pusher);
        output.WriteLine(FormattableString.Invariant($"parked {parked}, unmoved push {unmoved}"));

        Assert.Equal(parked, unmoved);
    }

    /// <summary>
    /// A tow from D2 to another stand waits on D2 for the aircraft in the alley: an arrival's stand pick is given neither its
    /// gate nor the stand it is bound for.
    /// </summary>
    [Fact]
    public void StandToStandTowWaitingOnItsStand_HoldsItsGateAndItsDestination()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, $"PUSH @{TowDestination}");
        Tick(ground, 2, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        HashSet<string> taken = ArrivalParkingPicker.TakenSpots([.. ground.Engine.World.GetSnapshot()], "UAL999");
        Assert.Contains(Stand, taken);
        Assert.Contains(TowDestination, taken);
    }

    /// <summary>
    /// A live-traffic shadow, which has no phases, stands in D2's push path: at rest it is a parked aircraft and the push moves
    /// at once; rolling, the push waits on the stand naming it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShadowInThePushPath_HoldsThePushOnlyWhileItMoves(bool moving)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(Stand), Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        LatLon at = ground.Layout.Nodes[AlleyNodeBeyondReversal].Position;
        double speedKts = moving ? 5.0 : 0.0;
        AircraftState shadow = LiveTrafficKinematics.CreateShadow(
            ShadowCallsign,
            TypeFor(Stand),
            new LiveTrafficSample(0, at.Lat, at.Lon, 13, speedKts, 118.0, 0, LiveTrafficSource.Asdex, 4521),
            new AircraftFlightPlan { HasFlightPlan = true }
        );
        Assert.True(shadow.IsOnGround, "test setup: the shadow is airborne");
        Assert.Null(shadow.Phases?.CurrentPhase);
        Assert.Equal(moving, shadow.GroundSpeed >= GroundConflictDetector.HeldStationarySpeedKts);
        Assert.NotNull(FirstFoulFt(pusher, [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)], shadow));

        GroundConflictDetector.ApplySpeedLimits([pusher, shadow], ground.Layout);
        if (moving)
        {
            Assert.Equal(ShadowCallsign, pusher.Ground.AutoYieldTarget);
            Assert.Equal([ShadowCallsign], pusher.Ground.TowWaitsFor);
            return;
        }

        Assert.Empty(pusher.Ground.TowWaitsFor);
        ground.Engine.World.AddAircraft(shadow);
        var watch = new GapWatch(pusher);
        Tick(ground, 5, watch);
        Assert.True(MovedFt(pusher, watch.Start) > 0.1, "the push waited for the shadow at rest");
    }

    [Fact]
    public void SecondPushPlannedBesideAnUnmovedPush_TreatsItAsParkedAtItsStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState other) = Stage(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        Assert.True(push.Success, push.Message);

        TugParkedNeighbour neighbour = Assert.Single(
            TugParkedNeighbours.Build(NeighbourCandidate.From(other), [NeighbourCandidate.From(other), NeighbourCandidate.From(pusher)]),
            n => n.Callsign == Pusher
        );
        Assert.True(neighbour.AtStand);
        Assert.Equal(Stand, neighbour.StandName);
    }

    [Fact]
    public void ArrivalStandPick_DuringAnUnmovedPush_DoesNotOfferItsGate()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        _ = Stage(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        Assert.True(push.Success, push.Message);

        Assert.Contains(Stand, ArrivalParkingPicker.TakenSpots([.. ground.Engine.World.GetSnapshot()], "UAL999"));
    }

    [Fact]
    public void ParkingSpot_ReadsTheGateUntilTheFirstMovement_ThenTheTerminus()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        Assert.True(push.Success, push.Message);

        AssertGateUntilMovedThenNull(ground, pusher);
    }

    [Fact]
    public void ParkingSpot_RestoredBeforeTheFirstMovement_ReadsTheGateUntilItMoves()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground);
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        Assert.True(push.Success, push.Message);

        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ground.Engine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState restored = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        Assert.NotSame(pusher, restored);

        AssertGateUntilMovedThenNull(ground, restored);
    }

    /// <summary>
    /// The aircraft standing in the alley after its own push is in the way: the push is accepted naming it, waits on the stand,
    /// stays there while it starts to taxi through the path, then pushes by itself and keeps the usual floor from it.
    /// </summary>
    [Theory]
    [InlineData("D2", "D3", "PUSH $5A")]
    [InlineData("D15", "E5", "PUSH $6A")]
    [InlineData("D2", "D4", "PUSH $5A")]
    public void PastAnAircraftInTheAlley_WaitsOnTheStand_ThenPushesOnceItHasTaxiedClear(string stand, string otherStand, string command)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground, stand, otherStand);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher, holder);
        CommandResult push = ground.Engine.SendCommand(Pusher, command);
        output.WriteLine($"{command}: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Assert.Contains(Other, push.Message);

        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, stand, Other);
        Send(ground, Other, "TAXI A");
        Tick(ground, 1, watch);
        AssertWaitsOnStand(pusher, watch.Start, stand, Other);

        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// An aircraft holds in the alley where only D2's pull onto spot 5A, after the push's reversal, reaches it: the push waits on
    /// the stand for it all the same.
    /// </summary>
    [Fact]
    public void AircraftBeyondTheFirstReversal_ThePushWaitsOnTheStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = StageHolding(ground, Stand, AlleyNodeBeyondReversal, 118.0);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        AssertOnlyBeyondTheFirstReversalReaches(pusher, holder);

        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);
        Send(ground, Other, "TAXI A");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>An aircraft holds ahead of where D4's pull onto spot 5A ends, inside only the tug's sweep: the push waits for it.</summary>
    [Fact]
    public void AircraftInsideOnlyTheTugsSweepOnAPull_ThePushWaitsOnTheStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = StageHolding(ground, "D4", AlleyNodeAheadOfPull, 298.0);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        AssertOnlyTheTugReaches(pusher, holder);

        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, "D4", Other);
        Send(ground, Other, "TAXI A");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// An aircraft holding in the alley taxies out of D2's path and its route brings it back across: the push stays on the stand
    /// until the last crossing is behind it.
    /// </summary>
    [Fact]
    public void RouteOfTheAircraftWaitedForCrossesBack_ThePushWaitsUntilTheLastCrossingIsPassed()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = StageHolding(ground, Stand, AlleyNodeCrossingBack, 177.0);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        List<TugMove> moves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        Send(ground, Other, "TAXI A");
        List<bool> fouls = [];
        int firstMoved = -1;
        for (int s = 0; (s < BudgetSeconds) && (pusher.Phases?.CurrentPhase is not HoldingAfterPushbackPhase); s++)
        {
            Tick(ground, 1, watch);
            fouls.Add(FirstFoulFt(pusher, moves, holder) is not null);
            firstMoved = ((firstMoved < 0) && (MovedFt(pusher, watch.Start) > 0.1)) ? s : firstMoved;
        }

        int lastFoul = fouls.LastIndexOf(true);
        int firstClear = fouls.IndexOf(false);
        output.WriteLine($"in the path {string.Concat(fouls.Select(f => f ? '#' : '.'))}, pushed from second {firstMoved}");
        Assert.True((firstClear >= 0) && (firstClear < lastFoul), "test setup: the route does not cross back");
        Assert.True(firstMoved > lastFoul, $"pushed at second {firstMoved}, before the last crossing at second {lastFoul}");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// A snapshot taken once the aircraft waited for has taxied out of D2's path, with its route still to bring it back across,
    /// restores a push that still waits on the stand for it.
    /// </summary>
    [Fact]
    public void RestoredWhileTheRouteOfTheAircraftWaitedForCrossesBack_StillWaitsNamingIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = StageHolding(ground, Stand, AlleyNodeCrossingBack, 177.0);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        List<TugMove> moves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        Send(ground, Other, "TAXI A");
        for (int s = 0; (s < BudgetSeconds) && (FirstFoulFt(pusher, moves, holder) is not null); s++)
        {
            Tick(ground, 1, watch);
        }

        Assert.Null(FirstFoulFt(pusher, moves, holder));
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ground.Engine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState restored = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        AircraftState restoredHolder = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Other);
        ground.Engine.TickOneSecond();

        Assert.Null(FirstFoulFt(restored, moves, restoredHolder));
        AssertWaitsOnStand(restored, watch.Start, Stand, Other);
        Assert.Contains(Other, restored.Ground.TowWaitsFor);
    }

    [Fact]
    public void AircraftWaitedForStopsAgainInThePath_ThePushStillWaits()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, watch);
        Send(ground, Other, "TAXI A");
        Tick(ground, 2, watch);
        Send(ground, Other, "HOLD");
        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        Send(ground, Other, "RES");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// A forced push stops in the path mid-wait, then it and the taxier the push waits for are both cleared TAXI A: the one held
    /// stays held while the other turns about clear, so for 60 s no wait-cycle line is said and their outlines never come under
    /// the contact slack, and the push still finishes.
    /// </summary>
    [Fact]
    public void ThirdAircraftStopsInThePathMidWait_TheYielderHoldsWhileTheOtherTurnsAboutClear()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, Third, TypeFor("D4"), "D4");
        third.Ground.ParkingSpot = "D4";
        var watch = new GapWatch(pusher, holder, third);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        // A forced push, which does not wait for the aircraft in the alley, stops in the path mid-wait.
        Send(ground, Third, "PUSHF");
        TickUntil(ground, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(third.Phases?.CurrentPhase);
        Tick(ground, 1, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);
        Assert.Equal([Other, Third], pusher.Ground.TowWaitsFor.Order(StringComparer.Ordinal));

        Send(ground, Third, "TAXI A");
        Send(ground, Other, "TAXI A");
        for (int second = 1; second <= NoStandoffSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
            Assert.False(
                StandoffBreak.IsAnnounced(ground.Engine, Other, Third),
                $"amber wait-cycle line for {Other}/{Third} {second} s after the TAXI A"
            );
            double clearanceFt = StandoffBreak.ClearanceFt(ground.Engine, Other, Third);
            Assert.True(
                clearanceFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
                FormattableString.Invariant($"{Third} came {clearanceFt:F3} ft from {Other} {second} s after the TAXI A, under the contact slack")
            );
        }

        FlyToTheEnd(ground, pusher, new GapWatch(pusher, holder));
    }

    [Fact]
    public void ThirdAircraftTurningAboutBesideAHeldTaxier_NeverComesUnderTheContactFloor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, AircraftState holder) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        double closestFt = double.MaxValue;
        for (int t = 0; t < 30; t++)
        {
            ground.Engine.TickOneSecond();
            closestFt = Math.Min(closestFt, GroundOutline.ClearanceBetween(third, aTowedNoseFirst: false, holder));
        }

        Assert.True(
            closestFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
            FormattableString.Invariant($"UAL301 came {closestFt:F3} ft from UAL300, under the contact floor")
        );
    }

    /// <summary>
    /// The same three aircraft stepped one physics sub-tick at a time for 30 s after the two TAXI A: UAL301 never moves back along
    /// the heading it had, and a pass that holds it while it plays a slow turn neither turns its nose nor moves it.
    /// </summary>
    [Fact]
    public void ThirdAircraftTurningAboutBesideAHeldTaxier_NeitherTurnsWhileHeldNorRollsBack()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, _) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        var watch = new HeldArcWatch(third, HeldArcWatch.PlaysSlowTurn);
        int sub = 0;
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Third,
            _ => false,
            HeldPlaybackSeconds,
            _ => watch.Sample(FormattableString.Invariant($"t={++sub / (double)SimulationEngine.PhysicsSubTickRate:F2}"))
        );
        Assert.True(watch.HeldArcPasses > 0, $"test setup: {Third} was never held on its slow turn");
    }

    /// <summary>
    /// The same three aircraft stepped one physics sub-tick at a time, watched for 40 s from the first pass that stops UAL300 for
    /// UAL301: on every pass where UAL301's nose, the winner's, points less than 90° off the bearing to UAL300, the pair still
    /// converges and UAL300 stays stopped; on every pass their outlines stay at least the contact slack apart.
    /// </summary>
    [Fact]
    public void TheYielderUAL300_IsHeldOnEveryPassWhileThePairStillConverges()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState third, AircraftState holder) = StageThirdTurningAboutBesideAHeldTaxier(ground);
        int sub = 0;
        int? firstHeldSub = null;
        int heldSubTicks = YielderHeldSeconds * SimulationEngine.PhysicsSubTickRate;
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Other,
            _ => (firstHeldSub is { } first) && (sub >= first + heldSubTicks),
            BudgetSeconds,
            ac =>
            {
                sub++;
                bool stoppedForThird = (ac.Ground.SpeedLimit is <= 0.0) && (ac.Ground.WaitBlockersLastPass?.Contains(Third) == true);
                firstHeldSub ??= stoppedForThird ? sub : null;
                if (firstHeldSub is null)
                {
                    return;
                }

                string at = FormattableString.Invariant($"t={sub / (double)SimulationEngine.PhysicsSubTickRate:F2}");
                Assert.True(
                    !NoseToward(third, ac) || (ac.Ground.SpeedLimit is <= 0.0),
                    $"{Other} was let go at {at} while the pair still converges, "
                        + FormattableString.Invariant($"first held at t={firstHeldSub / (double)SimulationEngine.PhysicsSubTickRate:F2}; ")
                        + PairState(ac, third)
                );
                double clearanceFt = GroundOutline.ClearanceBetween(third, aTowedNoseFirst: false, ac);
                Assert.True(
                    clearanceFt >= GroundOutlineSweep.OutlineClearanceSlackFt,
                    FormattableString.Invariant($"{Third} came {clearanceFt:F3} ft from {Other} at {at}, under the contact floor")
                );
            }
        );
        Assert.True(firstHeldSub is not null, $"test setup: {Other} was never stopped for {Third}");
        Assert.True(sub >= firstHeldSub + heldSubTicks, $"{holder.Callsign} was watched for less than {YielderHeldSeconds} s after its first hold");
    }

    /// <summary>Whether <paramref name="ac"/>'s nose points less than 90° off the bearing to <paramref name="other"/>.</summary>
    private static bool NoseToward(AircraftState ac, AircraftState other) =>
        Math.Abs(GeoMath.SignedBearingDifference(ac.TrueHeading.Degrees, GeoMath.BearingTo(ac.Position, other.Position))) < 90.0;

    /// <summary>
    /// Both aircraft's limit, yield target and last-pass blockers, their centre distance and how far each nose points off the other.
    /// </summary>
    private static string PairState(AircraftState a, AircraftState b)
    {
        double distFt = GeoMath.DistanceNm(a.Position, b.Position) * GeoMath.FeetPerNm;
        return FormattableString.Invariant($"{Side(a, b)}; {Side(b, a)}; centres {distFt:F1} ft apart");

        static string Side(AircraftState ac, AircraftState other)
        {
            double offDeg = GeoMath.SignedBearingDifference(ac.TrueHeading.Degrees, GeoMath.BearingTo(ac.Position, other.Position));
            string blockers = string.Join(",", ac.Ground.WaitBlockersLastPass ?? []);
            string limit = ac.Ground.SpeedLimit?.ToString("F1", CultureInfo.InvariantCulture) ?? "none";
            string phase = ac.Phases?.CurrentPhase?.Name ?? "-";
            return FormattableString.Invariant($"{ac.Callsign} limit={limit} gs={ac.GroundSpeed:F2} hdg={ac.TrueHeading.Degrees:F1} off={offDeg:F2} ")
                + FormattableString.Invariant($"yield={ac.Ground.AutoYieldTarget ?? "-"} blockers=[{blockers}] phase={phase}");
        }
    }

    /// <summary>
    /// UAL300 pushed into the D alley and held there, the push off D2 waiting on its stand, and UAL301 pushed off D4 and held after
    /// its push; then UAL301 and UAL300 are both cleared TAXI A, UAL301 turning about beside the held UAL300.
    /// </summary>
    private (AircraftState Third, AircraftState Holder) StageThirdTurningAboutBesideAHeldTaxier(SfoGround ground)
    {
        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, Third, TypeFor("D4"), "D4");
        third.Ground.ParkingSpot = "D4";
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, new GapWatch(pusher));
        Send(ground, Third, "PUSHF");
        TickUntil(ground, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        ground.Engine.TickOneSecond();
        Send(ground, Third, "TAXI A");
        Send(ground, Other, "TAXI A");
        return (third, holder);
    }

    [Fact]
    public void AircraftWaitedForIsDeleted_ThePushStartsOnTheNextPass()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);

        Send(ground, Other, "DEL");
        Tick(ground, 2, watch);
        Assert.True(MovedFt(pusher, watch.Start) > 0.1, "the push has not started");
    }

    [Fact]
    public void HeldWhileWaiting_StaysOnTheStandAfterTheWayClears_UntilResumed()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher, holder);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, watch);
        Send(ground, Pusher, "HOLD");
        Send(ground, Other, "TAXI A");
        TickUntil(ground, () => FarFrom(holder, pusher));
        Tick(ground, WaitSeconds, watch);
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(MovedFt(pusher, watch.Start) < 0.1, $"moved {MovedFt(pusher, watch.Start):F1} ft under the hold");

        Send(ground, Pusher, "RES");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>A snapshot taken while the push waits restores a push that starts on the same second and ends where the live one does.</summary>
    [Fact]
    public void RestoredMidWait_StartsAndEndsAsTheLiveRunDoes()
    {
        if ((Build() is not { } live) || (Build() is not { } interrupted))
        {
            return;
        }

        (int liveStart, PushbackPose liveEnd) = WaitThenFly(live, restoreMidWait: false);
        (int restoredStart, PushbackPose restoredEnd) = WaitThenFly(interrupted, restoreMidWait: true);
        output.WriteLine($"started {liveStart} s live, {restoredStart} s restored");

        Assert.Equal(liveStart, restoredStart);
        double apartFt = GeoMath.DistanceNm(liveEnd.Position, restoredEnd.Position) * GeoMath.FeetPerNm;
        Assert.True(apartFt <= 0.1, $"the restored push ended {apartFt:F2} ft from where the live one did");
    }

    [Fact]
    public void ForcedPushPastAnAircraftInTheAlley_DoesNotWait()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher);
        Send(ground, Pusher, "PUSHF $5A");
        Tick(ground, 10, watch);

        Assert.True(MovedFt(pusher, watch.Start) > 1.0, "the forced push waited");
        Assert.NotEqual(Other, pusher.Ground.AutoYieldTarget);
    }

    /// <summary>A push accepted from its stand that waits there for an aircraft in the alley reads back that it waits at the gate.</summary>
    [Fact]
    public void PushWaitingOnItsStand_ReadsBackWaitsAtTheGate()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (_, _, _, CommandResult push) = StartWaitingPush(ground);

        Assert.Contains($"(waits at the gate for {Other})", push.Message);
        Assert.DoesNotContain("(holds short of", push.Message);
    }

    /// <summary>The status of a push waiting on its stand reads "waiting to push" until the tug moves it, then "pushing back".</summary>
    [Fact]
    public void PushWaitingOnItsStand_StatusReadsWaitingToPush_ThenPushingBack()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, _, _) = StartWaitingPush(ground);
        Assert.Equal("waiting to push", StatusOf(pusher), ignoreCase: true);

        Send(ground, Other, "TAXI A");
        TickUntil(ground, () => pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true });
        Assert.True(
            pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true },
            $"test setup: the push never moved: {pusher.Phases?.CurrentPhase?.Name}"
        );
        Assert.Equal("pushing back", StatusOf(pusher), ignoreCase: true);
    }

    /// <summary>RES on a push waiting on its stand is refused naming the aircraft it waits for, and the push stays at the gate.</summary>
    [Fact]
    public void ResOnAPushWaitingOnItsStand_IsRefusedNamingTheAircraft()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        CommandResult res = ground.Engine.SendCommand(Pusher, "RES");
        output.WriteLine($"RES: {res.Success} \"{res.Message}\"");

        Assert.Equal((false, $"Unable, waiting for {Other}"), (res.Success, res.Message));
        Tick(ground, 5, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);
    }

    /// <summary>BREAK on a push waiting on its stand starts the push; once it has moved the wait never holds it again.</summary>
    [Fact]
    public void BreakOnAPushWaitingOnItsStand_StartsThePush()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        CommandResult broken = ground.Engine.SendCommand(Pusher, "BREAK");
        output.WriteLine($"BREAK: {broken.Success} \"{broken.Message}\"");
        Assert.Equal((true, "Ignore ground conflicts (15 s)"), (broken.Success, broken.Message));

        Tick(ground, 10, watch);
        Assert.True(MovedFt(pusher, watch.Start) > 1.0, $"the push moved only {MovedFt(pusher, watch.Start):F1} ft after BREAK");
        Tick(ground, WaitSeconds, watch);
        Assert.False(StandPresence.PushWaitsOnStand(pusher), "the push waits on its stand again");
        Assert.Empty(pusher.Ground.TowWaitsFor);
    }

    /// <summary>
    /// A push started by BREAK has moved off its stand: a PUSH FACE amendment re-planned past the aircraft holding after its own
    /// push reads back that it holds short of it, not that it waits at the gate.
    /// </summary>
    [Fact]
    public void PushThatHasMoved_AmendedPastAnAircraftHoldingAfterItsPush_ReadsBackHoldsShort()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, _, _) = StartWaitingPush(ground);
        Send(ground, Pusher, "BREAK");
        TickUntil(ground, () => pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true });
        Assert.True(pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }, "test setup: the push never moved");

        CommandResult amended = ground.Engine.SendCommand(Pusher, "PUSH FACE E");
        output.WriteLine($"PUSH FACE E: {amended.Success} \"{amended.Message}\"");
        Assert.True(amended.Success, amended.Message);
        Assert.Contains($"(holds short of {Other})", amended.Message);
        Assert.DoesNotContain("(waits at the gate", amended.Message);
    }

    /// <summary>PUSHF on a push waiting on its stand replaces it with a forced push that leaves the stand at once.</summary>
    [Fact]
    public void PushfOnAPushWaitingOnItsStand_ReplacesItWithAForcedPush()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        CommandResult forced = ground.Engine.SendCommand(Pusher, "PUSHF $5A");
        output.WriteLine($"PUSHF $5A: {forced.Success} \"{forced.Message}\"");
        Assert.True(forced.Success, forced.Message);
        Assert.DoesNotContain("waits at the gate", forced.Message);
        Assert.True(pusher.Phases?.CurrentPhase is PushbackPhase { StartsAtStand: true }, "the forced push is not planned from the stand");

        Tick(ground, 10, watch);
        Assert.True(MovedFt(pusher, watch.Start) > 1.0, "the forced push waited");
        Assert.NotEqual(Other, pusher.Ground.AutoYieldTarget);
    }

    /// <summary>PUSHM on a push waiting on its stand is planned from the stand, not as a redirect of a tow under way.</summary>
    [Fact]
    public void PushmOnAPushWaitingOnItsStand_IsPlannedFromTheStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        CommandResult move = ground.Engine.SendCommand(Pusher, "PUSHM $5A");
        output.WriteLine($"PUSHM $5A: {move.Success} \"{move.Message}\"");
        Assert.True(move.Success, move.Message);

        PushbackPhase first = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(first.StartsAtStand, "the PUSHM's first move does not start at the stand");
        Assert.Equal(Stand, pusher.Ground.ParkingSpot);
        Assert.True(MovedFt(pusher, watch.Start) < 0.1, "test setup: the push left the stand before the PUSHM");
    }

    /// <summary>
    /// A TAXI given to a push waiting on its stand leaves the stand as the same TAXI does from the parked aircraft.
    /// The ramp check already covers stands within ParkedToleranceFt of their parking node, so this characterises rather than proves the reader.
    /// </summary>
    [Fact]
    public void TaxiReplacingAPushWaitingOnItsStand_LeavesFromTheStand_Characterisation()
    {
        if ((Build() is not { } parkedGround) || (Build() is not { } waitingGround))
        {
            return;
        }

        (AircraftState parked, AircraftState parkedHolder) = Stage(parkedGround);
        PushIntoTheAlley(parkedGround, parkedHolder);
        CommandResult fromParked = parkedGround.Engine.SendCommand(Pusher, "TAXI $5A");
        output.WriteLine($"parked TAXI $5A: {fromParked.Success} \"{fromParked.Message}\"");

        (AircraftState waiting, _, _, _) = StartWaitingPush(waitingGround);
        CommandResult fromWaiting = waitingGround.Engine.SendCommand(Pusher, "TAXI $5A");
        output.WriteLine($"waiting TAXI $5A: {fromWaiting.Success} \"{fromWaiting.Message}\"");

        Assert.True(fromParked.Success && fromWaiting.Success, "test setup: a TAXI was refused");
        Assert.Equal(TaxiRouteOf(parked), TaxiRouteOf(waiting));
        Assert.Equal(StandPresence.IsStillOnStand(parked), StandPresence.IsStillOnStand(waiting));
    }

    /// <summary>
    /// An aircraft that parks on a stand inside the waiting push's path after the push was accepted is waited for too, named
    /// first, and the RPO is warned once to give the push a new PUSH, a snapshot restore included.
    /// </summary>
    [Fact]
    public void AircraftParkedLateInThePushPath_ThePushStaysOnTheStandAndTheRpoIsWarnedOnce()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, LateCallsign, TypeFor(LateStand), LateStand);
        parked.Ground.ParkingSpot = LateStand;
        double? foulFt = FirstFoulFt(pusher, QueuedMoves(pusher), parked);
        output.WriteLine(
            $"{LateCallsign} on {LateStand}: first foul {foulFt?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"} ft along {Pusher}'s path"
        );
        Assert.NotNull(foulFt);

        AssertHeldForLateParked(ground, watch.Start, LateCallsign, LateStand, warnings);
    }

    /// <summary>
    /// The owner's story: the aircraft in the alley the push waits for taxis to a stand inside the push's path and parks there;
    /// the push stays on its stand waiting for it and the RPO is warned once to give it a new PUSH.
    /// </summary>
    [Fact]
    public void AlleyHolderTaxiesToAStandInThePushPath_ThePushStaysOnTheStandAndTheRpoIsWarnedOnce()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder, GapWatch watch, _) = StartWaitingPush(ground);
        IReadOnlyDictionary<string, string?> judged = Assert.IsType<IReadOnlyDictionary<string, string?>>(
            pusher.Ground.TowJudgedNeighbours,
            exactMatch: false
        );
        Assert.Null(Assert.Contains(Other, judged));
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Send(ground, Other, $"TAXI @{LateStand}");
        TickUntil(ground, () => holder.Phases?.CurrentPhase is AtParkingPhase);
        Assert.IsType<AtParkingPhase>(holder.Phases?.CurrentPhase);
        AssertHeldForLateParked(ground, watch.Start, Other, LateStand, warnings);
    }

    /// <summary>
    /// The aircraft that parked late in the waiting push's path is then cleared to taxi: it taxis out first, the push follows
    /// once it is clear, and both finish with the one warning given before.
    /// The SFO D2/D3 pair never puts the taxi into a stand wait, so this pins the no-deadlock outcome rather than the predicate.
    /// </summary>
    [Fact]
    public void LateParkedThenClearedToTaxi_TheTaxiGoesThenThePushFollows_Characterisation()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState holder, GapWatch watch, _) = StartWaitingPush(ground);
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Send(ground, Other, $"TAXI @{LateStand}");
        TickUntil(ground, () => holder.Phases?.CurrentPhase is AtParkingPhase);
        Tick(ground, 2, watch);
        Assert.Equal([LateParkedWarning(Other, LateStand)], warnings);
        LatLon parkedAt = holder.Position;

        Send(ground, Other, "TAXI A");
        TickUntil(ground, () => MovedFt(holder, parkedAt) > TaxiAwayFt);
        Assert.True(MovedFt(holder, parkedAt) > TaxiAwayFt, $"{Other} did not taxi: {holder.Phases?.CurrentPhase?.Name}");
        TickUntil(ground, () => MovedFt(pusher, watch.Start) > 0.1);
        output.WriteLine($"{Pusher} moved {MovedFt(pusher, watch.Start):F1} ft; {Other} {holder.Phases?.CurrentPhase?.Name}");
        Assert.True(MovedFt(pusher, watch.Start) > 0.1, $"{Pusher} still waits for [{string.Join(",", pusher.Ground.TowWaitsFor)}]");
        TickUntil(ground, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Single(warnings);
    }

    /// <summary>
    /// An aircraft parks late at D4 in the path of a push off D3 that has not moved and is cleared to taxi: its turn off the stand
    /// is blocked by the unmoved push, so it waits on its stand naming it, the push keeps waiting for it, neither moves, and the
    /// aircraft still takes a PUSH. That push ends the mutual wait: within 300 seconds the aircraft moves off its stand first, then
    /// the push off D3 moves, both finish their pushes, and the RPO is given no held-short warning for the push off D3.
    /// </summary>
    [Fact]
    public void LateParkedClearedToTaxi_TurnBlockedByTheUnmovedPush_WaitsOnItsStandAndStaysPushable()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState late, GapWatch watch, CommandResult taxi) = StageLateParkedTaxi(ground, ("D3", "PUSH"), "D4");
        Assert.Contains($"the turn is blocked by {Pusher} at D3", taxi.Message);
        AssertBothStayOnTheirStands(ground, pusher, late, watch);

        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        CommandResult push = ground.Engine.SendCommand(LateCallsign, "PUSH");
        output.WriteLine($"{LateCallsign} PUSH: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        LatLon lateStart = late.Position;
        (int lateMovedS, int pusherMovedS) = TickUntilBothHeldAfterPushback(ground, late, pusher, watch);
        output.WriteLine($"first moved: {LateCallsign} at {lateMovedS} s, {Pusher} at {pusherMovedS} s; warnings [{string.Join(" | ", warnings)}]");
        output.WriteLine(FormattableString.Invariant($"{LateCallsign} {late.Phases?.CurrentPhase?.Name} moved {MovedFt(late, lateStart):F0} ft"));
        output.WriteLine(
            FormattableString.Invariant(
                $"{Pusher} {pusher.Phases?.CurrentPhase?.Name} moved {MovedFt(pusher, watch.Start):F0} ft; closest {watch.ClosestFt:F1} ft"
            )
        );
        Assert.True(MovedFt(late, lateStart) > 50.0, FormattableString.Invariant($"{LateCallsign} moved only {MovedFt(late, lateStart):F1} ft"));
        Assert.IsType<HoldingAfterPushbackPhase>(late.Phases?.CurrentPhase);
        Assert.True(MovedFt(pusher, watch.Start) > 50.0, FormattableString.Invariant($"{Pusher} moved only {MovedFt(pusher, watch.Start):F1} ft"));
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.InRange(lateMovedS, 1, pusherMovedS - 1);
        Assert.DoesNotContain(warnings, w => w.StartsWith($"{Pusher} is held short of", StringComparison.Ordinal));
    }

    /// <summary>
    /// The same deadlock off C7 (B739, pushed onto T5B) with a B763 parked late at C9 and cleared to taxi: both stay on their stands,
    /// then a new bare PUSH to the waiting push is planned from C7 round the aircraft at C9, and the push is flown to its end no closer
    /// than the usual floor.
    /// </summary>
    [Fact]
    public void LateParkedAtC9ClearedToTaxi_PushOffC7Unmoved_BothStayUntilANewPushGoesRoundIt()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState late, GapWatch watch, _) = StageLateParkedTaxi(ground, ("C7", "PUSH T5B"), "C9");
        AssertBothStayOnTheirStands(ground, pusher, late, watch);

        Send(ground, Pusher, "PUSH");
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// A push waiting on its stand on D2, with an aircraft parked late at D3 in its path, is given a new PUSH: a bare PUSH, a
    /// taxiway and a spot are each planned anew from the stand round the aircraft at D3 and accepted, the wait for it and its
    /// warning gone; a PUSH FACE or TAIL alone is taken as an amendment of the running push, which the planner refuses for swinging
    /// into the aircraft at D3, leaving the push and its moves as they were. The aircraft still records its stand.
    /// </summary>
    [Theory]
    [InlineData("PUSH", null)]
    [InlineData("PUSH A", null)]
    [InlineData("PUSH $5A", null)]
    [InlineData("PUSH FACE N", "Unable, the move to spot 5A would swing into AAL301 at D3. To force it: PUSHF FACE N")]
    [InlineData("PUSH TAIL S", "Unable, the move to spot 5A would swing into AAL301 at D3. To force it: PUSHF TAIL S")]
    public void PushWaitingOnItsStand_NewPushForAnyForm_IsReplannedFromTheStand(string command, string? refusal)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, LateCallsign, TypeFor(LateStand), LateStand);
        parked.Ground.ParkingSpot = LateStand;
        Tick(ground, 2, watch);
        Assert.Contains(LateCallsign, pusher.Ground.TowWaitsFor);

        if (refusal is null)
        {
            AssertReplannedFromStand(ground, pusher, command, Stand, LateCallsign);
        }
        else
        {
            AssertRefusedByThePlanner(ground, pusher, command, refusal);
        }

        Assert.Equal(Stand, pusher.Ground.ParkingSpot);
    }

    /// <summary>An aircraft that parks late on a stand outside the waiting push's path neither holds the push nor warns.</summary>
    [Fact]
    public void AircraftParkedLateOutsideThePushPath_NeitherHoldsNorWarns()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, _, GapWatch watch, _) = StartWaitingPush(ground);
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Third, TypeFor(FarStand), FarStand);
        parked.Ground.ParkingSpot = FarStand;
        Assert.Null(FirstFoulFt(pusher, QueuedMoves(pusher), parked));

        Tick(ground, WaitSeconds, watch);
        Assert.Equal([Other], pusher.Ground.TowWaitsFor.Order(StringComparer.Ordinal));
        Send(ground, Other, "TAXI A");
        TickUntil(ground, () => MovedFt(pusher, watch.Start) > 0.1);
        Assert.True(MovedFt(pusher, watch.Start) > 0.1, "the push did not start once the alley cleared");
        Assert.Empty(warnings);
    }

    /// <summary>
    /// Stages the pusher on D2 and the other aircraft pushed into the alley, sends the push, and lets it wait on the stand.
    /// </summary>
    private (AircraftState Pusher, AircraftState Holder, GapWatch Watch, CommandResult Push) StartWaitingPush(SfoGround ground)
    {
        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        var watch = new GapWatch(pusher, holder);
        CommandResult push = ground.Engine.SendCommand(Pusher, Push);
        output.WriteLine($"{Push}: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        Tick(ground, WaitSeconds, watch);
        AssertWaitsOnStand(pusher, watch.Start, Stand, Other);
        return (pusher, holder, watch, push);
    }

    /// <summary>
    /// The pusher parked on its stand is given its push; the late aircraft is spawned parked on its own stand before the push has
    /// moved, the push is seen waiting for it, and the late aircraft is cleared to taxi via A, which is accepted.
    /// </summary>
    private (AircraftState Pusher, AircraftState Late, GapWatch Watch, CommandResult Taxi) StageLateParkedTaxi(
        SfoGround ground,
        (string Stand, string Command) push,
        string lateStand
    )
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(push.Stand), push.Stand);
        pusher.Ground.ParkingSpot = push.Stand;
        Send(ground, Pusher, push.Command);
        AircraftState late = SfoGroundHarness.SpawnParked(ground, LateCallsign, TypeFor(lateStand), lateStand);
        late.Ground.ParkingSpot = lateStand;
        var watch = new GapWatch(pusher, late);
        Tick(ground, 3, watch);
        AssertWaitsOnStandFor(pusher, watch.Start, LateCallsign);
        CommandResult taxi = ground.Engine.SendCommand(LateCallsign, "TAXI A");
        output.WriteLine($"{LateCallsign} TAXI A: {taxi.Success} \"{taxi.Message}\"");
        Assert.True(taxi.Success, taxi.Message);
        return (pusher, late, watch, taxi);
    }

    /// <summary>
    /// The late aircraft waits on its stand for the push, and the push on its own for the late aircraft, through 60 seconds: the
    /// push never moves and no outline comes inside the usual floor.
    /// </summary>
    private static void AssertBothStayOnTheirStands(SfoGround ground, AircraftState pusher, AircraftState late, GapWatch watch)
    {
        Assert.True(StandPresence.WaitsOnStand(late), $"{LateCallsign} does not wait on its stand: {late.Phases?.CurrentPhase?.Name}");
        Assert.Equal(Pusher, (late.Phases?.CurrentPhase as TaxiingPhase)?.StandWaitFor);
        Tick(ground, 60, watch);
        Assert.True(MovedFt(pusher, watch.Start) < 0.1, $"{Pusher} moved {MovedFt(pusher, watch.Start):F1} ft");
        Assert.True(StandPresence.WaitsOnStand(late), $"{LateCallsign} no longer waits on its stand: {late.Phases?.CurrentPhase?.Name}");
        AssertWaitsOnStandFor(pusher, watch.Start, LateCallsign);
        Assert.True(watch.ClosestFt >= UsualFloorFt, FormattableString.Invariant($"came {watch.ClosestFt:F1} ft"));
    }

    /// <summary>
    /// The push on D2 still waits on its stand for <paramref name="parked"/>, which parked late at <paramref name="parkedStand"/>,
    /// with exactly one warning naming it, kept through 60 more seconds and through a snapshot restore and 30 seconds after it.
    /// </summary>
    private void AssertHeldForLateParked(SfoGround ground, LatLon start, string parked, string parkedStand, List<string> warnings)
    {
        AircraftState pusher = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        Tick(ground, 2, new GapWatch(pusher));
        output.WriteLine($"waits for [{string.Join(",", pusher.Ground.TowWaitsFor)}]; warnings [{string.Join(" | ", warnings)}]");
        AssertWaitsOnStandFor(pusher, start, parked);
        Assert.Equal([LateParkedWarning(parked, parkedStand)], warnings);

        Tick(ground, 60, new GapWatch(pusher));
        AssertWaitsOnStandFor(pusher, start, parked);
        Assert.Single(warnings);

        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        ground.Engine.RestoreFromSnapshot(
            Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
        );
        AircraftState restored = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        Tick(ground, 30, new GapWatch(restored));
        AssertWaitsOnStandFor(restored, start, parked);
        Assert.Single(warnings);
    }

    /// <summary>The push is still on its stand, unmoved, waiting for <paramref name="parked"/> and naming it as its yield target.</summary>
    private static void AssertWaitsOnStandFor(AircraftState pusher, LatLon start, string parked)
    {
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(MovedFt(pusher, start) < 0.1, $"left the stand by {MovedFt(pusher, start):F1} ft while it waits");
        Assert.Contains(parked, pusher.Ground.TowWaitsFor);
        Assert.Equal(parked, pusher.Ground.AutoYieldTarget);
    }

    /// <summary>The amber warning the waiting push is given once for an aircraft that parked late in its path.</summary>
    private static string LateParkedWarning(string parked, string parkedStand) =>
        $"{Pusher} is held at {Stand} for {parked}, which parked at {parkedStand} in its push path: give {Pusher} a new PUSH";

    /// <summary>The moves of the aircraft's current tug phase and every one queued behind it.</summary>
    private static List<TugMove> QueuedMoves(AircraftState aircraft) => [.. aircraft.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];

    private static string StatusOf(AircraftState aircraft) => AircraftStatusDescriber.Describe(aircraft, AircraftStatusContext.None).Text;

    private static string TaxiRouteOf(AircraftState aircraft) => aircraft.ActiveOrStoredTaxiRoute?.FormatTaxiwaySequence() ?? "(none)";

    /// <summary>
    /// Off its stand the push stops for an aircraft that stops in its path; when that aircraft is cleared and taxies clear the
    /// push finishes, the two never closer than the usual floor.
    /// </summary>
    [Theory]
    [InlineData("E75L")]
    [InlineData("B738")]
    public void OffItsStand_TrafficStopsInThePathThenTaxis_TugStopsThenFinishes(string otherType)
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "E75L", Stand);
        pusher.Ground.ParkingSpot = Stand;
        LatLon start = pusher.Position;
        Send(ground, Pusher, Push);
        TickUntil(ground, () => MovedFt(pusher, start) >= 20.0);
        Assert.True(MovedFt(pusher, start) >= 20.0, $"the push moved only {MovedFt(pusher, start):F1} ft off its stand");

        AircraftState holder = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            otherType,
            (ground.Layout.Nodes[AlleyNodeBeyondReversal], new TrueHeading(118.0)),
            new HoldingInPositionPhase()
        );
        LatLon holderStart = holder.Position;
        var watch = new GapWatch(pusher, holder);
        for (int t = 0; t < BudgetSeconds; t++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
            if ((pusher.GroundSpeed < 0.1) && (pusher.Ground.SpeedLimit == 0.0))
            {
                break;
            }
        }

        Assert.True(
            (pusher.GroundSpeed < 0.1) && (pusher.Ground.SpeedLimit == 0.0),
            $"after {BudgetSeconds}s: {pusher.Callsign} gs={pusher.GroundSpeed:F1} limit={pusher.Ground.SpeedLimit}"
        );
        Assert.Equal(Other, pusher.Ground.AutoYieldTarget);
        Assert.Null(holder.Ground.SpeedLimit);

        Send(ground, Other, "TAXI A");
        int seconds = 0;
        for (
            ;
            (seconds < 600) && ((pusher.Phases?.CurrentPhase is not HoldingAfterPushbackPhase) || (MovedFt(holder, holderStart) <= 400.0));
            seconds++
        )
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
        }

        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(
            MovedFt(holder, holderStart) > 400.0,
            FormattableString.Invariant($"after {seconds}s: {holder.Callsign} moved {MovedFt(holder, holderStart):F1} ft")
        );
        output.WriteLine(FormattableString.Invariant($"{otherType}, closest {watch.ClosestFt:F1} ft"));
        Assert.True(
            watch.ClosestFt >= UsualFloorFt,
            FormattableString.Invariant($"came {watch.ClosestFt:F1} ft from {holder.Callsign}, floor {UsualFloorFt:F1} ft")
        );
    }

    /// <summary>A non-shadow aircraft with no current phase, at rest in the push path, is waited for, not passed as a shadow.</summary>
    [Fact]
    public void PhaselessNonShadowAtRestInThePushPath_IsWaitedFor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        AircraftState holder = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            "B38M",
            (ground.Layout.Nodes[AlleyNodeBeyondReversal], new TrueHeading(118.0)),
            new HoldingInPositionPhase()
        );
        holder.Phases = null;
        Assert.False(holder.IsShadow);
        Assert.Null(holder.Phases?.CurrentPhase);

        GroundConflictDetector.ApplySpeedLimits([pusher, holder], ground.Layout);
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
    }

    /// <summary>
    /// A FOLLOWG follower whose follow route leaves D2's push path and crosses it again keeps D2's push waiting until the last
    /// crossing is behind it.
    /// </summary>
    [Fact]
    public void FollowGroundRouteCrossingBack_ThePushWaitsUntilTheLastCrossingIsPassed()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", Stand);
        pusher.Ground.ParkingSpot = Stand;
        AircraftState holder = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            "B38M",
            (ground.Layout.Nodes[AlleyNodeCrossingBack], new TrueHeading(177.0)),
            new HoldingInPositionPhase()
        );
        GroundNode leadNode = ground.Layout.Nodes[FollowLeadNode];
        SfoGroundHarness.SpawnAt(
            ground,
            Third,
            "B38M",
            (leadNode, TaxiCoverageRunner.TaxiwayDepartureHeading(ground.Layout, leadNode)),
            new HoldingInPositionPhase()
        );
        Send(ground, Other, $"FOLLOWG {Third}");
        Send(ground, Pusher, Push);
        var watch = new GapWatch(pusher, holder);
        List<TugMove> moves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        bool poseWasFoul = false;
        bool poseCleared = false;
        var trace = new System.Text.StringBuilder();
        for (int s = 0; (s < BudgetSeconds) && !poseCleared; s++)
        {
            Tick(ground, 1, watch);
            bool foulsNow = FirstFoulFt(pusher, moves, holder) is not null;
            poseWasFoul |= foulsNow;
            poseCleared = poseWasFoul && !foulsNow;
            trace.Append(foulsNow ? '#' : '.');
        }

        Assert.True(
            poseCleared,
            $"test setup: the holder's pose never left the push path: {trace} holder={holder.Phases?.CurrentPhase?.Name} "
                + $"moved={MovedFt(holder, watch.Start):F0}ft pushed={MovedFt(pusher, watch.Start):F0}ft "
                + $"waits=[{string.Join(",", pusher.Ground.TowWaitsFor)}]"
        );
        Tick(ground, 2, watch);
        string state =
            $"{pusher.Callsign} {pusher.Phases?.CurrentPhase?.Name} moved={MovedFt(pusher, watch.Start):F1}ft "
            + $"waits=[{string.Join(",", pusher.Ground.TowWaitsFor)}]";
        output.WriteLine(state);
        Assert.True(pusher.Ground.TowWaitsFor.Contains(Other), $"push released while the follow route still crosses its path: {state}");
        Assert.True(MovedFt(pusher, watch.Start) < 0.1, $"push moved while the follow route still crosses its path: {state}");
    }

    /// <summary>
    /// A real SFO curved fillet on taxiway A comes into D2's push path where its straight chord does not: a route holding it
    /// keeps the push waiting.
    /// </summary>
    [Fact]
    public void CurvedRouteEdgeComingIntoThePushPath_KeepsThePushWaiting()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        GroundArc? arc = ground.Layout.Arcs.FirstOrDefault(a =>
            a.MatchesTaxiway("A") && a.MatchesTaxiway("T5A") && a.Nodes.Any(n => n.Id == AlleyNodeAheadOfPull)
        );
        Assert.NotNull(arc);
        var edge = new DirectionalEdge
        {
            Edge = arc,
            FromNode = arc.Nodes[0],
            ToNode = arc.Nodes[1],
        };
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        AircraftState holder = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            "B38M",
            (edge.FromNode, new TrueHeading(edge.DepartureBearing)),
            new HoldingInPositionPhase()
        );
        holder.Ground.AssignedTaxiRoute = new TaxiRoute
        {
            Segments = [new TaxiRouteSegment { Edge = edge, TaxiwayName = "A" }],
            HoldShortPoints = [],
            CurrentSegmentIndex = 0,
        };
        pusher.Ground.SetTowWaitsFor([Other]);

        GroundConflictDetector.ApplySpeedLimits([pusher, holder], ground.Layout);
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
    }

    /// <summary>
    /// An aircraft being pulled past D2's stand in only its tug's outline is waited for: the outline of a waited-for aircraft
    /// that is itself being pulled includes its tug.
    /// </summary>
    [Fact]
    public void AircraftBeingPulled_TugOutlineInThePushPath_IsWaitedFor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, "B737", Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        LatLon pullEnd = ground.Layout.Nodes[AlleyNodeBeyondReversal].Position;
        AircraftState pulled = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            "B38M",
            (ground.Layout.Nodes[PullingFoulingNode], new TrueHeading(PullingFoulingHeading)),
            new HoldingInPositionPhase()
        );
        pulled.Phases = new PhaseList();
        pulled.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.ToPoint(PushbackLegKind.Pull, pullEnd),
                PlannedEnd = pullEnd,
                StartsAtStand = false,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pulled.Phases.Start(CommandDispatcher.BuildMinimalContext(pulled, ActiveRunways.Empty, ground.Layout));
        Assert.IsType<PushbackPhase>(pulled.Phases?.CurrentPhase);
        Assert.Equal(PushbackLegKind.Pull, Assert.IsType<PushbackPhase>(pulled.Phases?.CurrentPhase).Move.Kind);

        GroundConflictDetector.ApplySpeedLimits([pusher, pulled], ground.Layout);
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
    }

    /// <summary>
    /// A tow D2's push waits for is pulled out of D2's path, reverses back into it and is pulled out again: the push stays on
    /// the stand on the tick after the tow's pose first clears its path, since the tow's remaining moves come back into it,
    /// and starts only once the tow is on its last move; both finish.
    /// </summary>
    [Fact]
    public void ListedTowLeavesThePathThenComesBack_ThePushWaitsUntilItsLastMoveHasPassed()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(Stand), Stand);
        pusher.Ground.ParkingSpot = Stand;
        AircraftState tow = StageTowOutAndBack(ground);
        var watch = new GapWatch(pusher, tow);
        Send(ground, Pusher, Push);
        List<TugMove> pushMoves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        PushbackPhase lastMove = tow.Phases!.Phases.OfType<PushbackPhase>().Last();
        string state = "";
        void Step(int t)
        {
            Tick(ground, 1, watch);
            string now =
                $"tow {tow.Phases?.CurrentPhase?.Name}#{tow.Phases?.CurrentIndex} clear={TowPoseClearOf(pusher, pushMoves, tow)}; "
                + $"{Pusher} waits=[{string.Join(",", pusher.Ground.TowWaitsFor)}] moving={pusher.GroundSpeed > 0.0}";
            if (now != state)
            {
                output.WriteLine($"t={t}: {now}");
                state = now;
            }
        }

        Step(0);
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);
        int seconds = 1;
        bool cleared = false;
        for (; (seconds < BudgetSeconds) && !cleared && !ReferenceEquals(tow.Phases?.CurrentPhase, lastMove); seconds++)
        {
            cleared = TowPoseClearOf(pusher, pushMoves, tow);
            Step(seconds);
        }

        Assert.True(cleared, "test setup: the tow's pose never left D2's path before its last move");
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);
        Assert.Equal(0.0, pusher.GroundSpeed);
        Assert.True(MovedFt(pusher, watch.Start) < 0.1, $"left the stand by {MovedFt(pusher, watch.Start):F1} ft while the tow comes back");

        for (; (seconds < 3 * BudgetSeconds) && (MovedFt(pusher, watch.Start) <= 0.1); seconds++)
        {
            Step(seconds);
        }

        Assert.True(
            ReferenceEquals(tow.Phases?.CurrentPhase, lastMove) || (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase),
            $"{Pusher} started at t={seconds} with the tow on {tow.Phases?.CurrentPhase?.Name}#{tow.Phases?.CurrentIndex}"
        );
        FlyToTheEnd(ground, pusher, watch);
        TickUntil(ground, () => tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(tow.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A tow D2's push waits for is pushed straight back off D3 and stops short of D2's path. Part-way along the straight its
    /// outline leaves the path and what it still owes of the straight keeps clear of it, so the push starts while the tow is still
    /// moving, although the whole straight flown again from where the tow then is would come back into the path; both finish.
    /// </summary>
    [Fact]
    public void ListedTowPartWayAlongAStraight_IsTracedFromWhatItStillOwes()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(Stand), Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        List<TugMove> pushMoves = QueuedMoves(pusher);
        AircraftState tow = StageStraightTowOffD3(ground);
        AssertStraightEndsShortOfThePath(pusher, pushMoves, tow);
        PushbackPhase straight = Assert.IsType<PushbackPhase>(tow.Phases?.CurrentPhase);
        LatLon towStart = tow.Position;
        var watch = new GapWatch(pusher, tow);
        Tick(ground, 1, watch);
        Assert.Contains(Other, pusher.Ground.TowWaitsFor);

        TickUntil(
            ground,
            () =>
            {
                watch.Sample();
                return !ReferenceEquals(tow.Phases?.CurrentPhase, straight) || !pusher.Ground.TowWaitsFor.Contains(Other);
            }
        );
        string waits = string.Join(",", pusher.Ground.TowWaitsFor);
        string state = FormattableString.Invariant(
            $"tow {MovedFt(tow, towStart):F1} ft along on {tow.Phases?.CurrentPhase?.Name}; {Pusher} waits=[{waits}]"
        );
        output.WriteLine(state);
        Assert.True(ReferenceEquals(tow.Phases?.CurrentPhase, straight), $"{Pusher} waited for the tow until it finished its straight: {state}");
        Assert.True(
            MovedFt(tow, towStart) >= StraightTowOvershootFt,
            $"test setup: {Pusher} dropped the tow before its whole straight flown again would reach D2's path: {state}"
        );
        Tick(ground, SecondsToStart, watch);
        Assert.True(MovedFt(pusher, watch.Start) > 0.1, $"{Pusher} still on its stand {SecondsToStart} s after it dropped the tow: {state}");
        FlyToTheEnd(ground, pusher, watch);
        TickUntil(ground, () => tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(tow.Phases?.CurrentPhase);
    }

    /// <summary>
    /// A tow D2's push waits for is pushed out of D2's path and then, after its reversal, pulled forward to where only its tug and
    /// towbar, ahead of the nose, come into the path. The queued pull is judged with its tug ahead while the tow is still being
    /// pushed, so the push stays on its stand until the pull is done, then starts; both finish.
    /// </summary>
    [Fact]
    public void ListedTowWithAQueuedPull_TheQueuedPullIsJudgedWithItsTugAhead()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(Stand), Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, Push);
        List<TugMove> pushMoves = QueuedMoves(pusher);
        AircraftState tow = StagePushOutThenPullBack(ground);
        AssertOnlyThePullsTugReaches(ground, pusher, pushMoves, tow.AircraftType);
        PushbackPhase pushOut = Assert.IsType<PushbackPhase>(tow.Phases?.CurrentPhase);
        var watch = new GapWatch(pusher, tow);
        bool clearedWhilePushed = false;
        for (int t = 1; (t <= BudgetSeconds) && (tow.Phases?.CurrentPhase is PushbackPhase); t++)
        {
            Tick(ground, 1, watch);
            if (tow.Phases?.CurrentPhase is PushbackPhase current)
            {
                clearedWhilePushed |= ReferenceEquals(current, pushOut) && TowPoseClearOf(pusher, pushMoves, tow);
                string state =
                    $"t={t}: tow on its {current.Kind} #{tow.Phases?.CurrentIndex}, {Pusher} waits=[{string.Join(",", pusher.Ground.TowWaitsFor)}]";
                Assert.True(pusher.Ground.TowWaitsFor.Contains(Other), $"{Pusher} dropped the tow while its pull is still owed: {state}");
                Assert.True(MovedFt(pusher, watch.Start) < 0.1, $"{Pusher} left its stand while the tow's pull is still owed: {state}");
            }
        }

        Assert.True(clearedWhilePushed, "test setup: the tow's pose never left D2's path while it was pushed");
        Assert.IsType<HoldingAfterPushbackPhase>(tow.Phases?.CurrentPhase);
        FlyToTheEnd(ground, pusher, watch);
    }

    /// <summary>
    /// G pushes off C5 to spot 5A while D1 stands empty; an arrival parks at D1 30 s after G first moves, so G's plan never
    /// saw it, and D1's push lists G because G's push path fouls D1's. G's remaining push cannot pass D1 above the usual floor,
    /// so both stay: G is held for D1, D1 waits on its stand for G, and G is warned once to be given a new PUSH.
    /// </summary>
    [Fact]
    public void ArrivalParkingAfterThePushWasAccepted_BothStayAndTheMoverIsWarned()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        LateParked staged = StageLateParked(ground, ("C5", "B739", "PUSH $5A"), ("D1", "B38M"), 30);
        (AircraftState g, AircraftState p) = (staged.Mover, staged.Waiting);
        bool alwaysListed = true;
        for (int s = 0; s < 600; s++)
        {
            ground.Engine.TickOneSecond();
            staged.Watch.Sample();
            alwaysListed &= p.Ground.TowWaitsFor.Contains(Pusher);
        }

        string waited = Describe(staged, "after 600s");
        output.WriteLine(waited);
        Assert.True(alwaysListed, $"D1's push stopped listing C5's: {waited}");
        Assert.Contains(Pusher, p.Ground.TowWaitsFor);
        Assert.True(StandPresence.PushWaitsOnStand(p), waited);
        Assert.IsType<PushbackPhase>(g.Phases?.CurrentPhase);
        Assert.Equal(0.0, g.Ground.SpeedLimit);
        Assert.Equal(Other, g.Ground.AutoYieldTarget);
        Assert.True(staged.Watch.ClosestFt >= UsualFloorFt, waited);
        Assert.Equal([HeldWarning("D1")], staged.Warnings.Where(w => w.StartsWith(Pusher, StringComparison.Ordinal)));

        CommandResult again = ground.Engine.SendCommand(Pusher, "PUSH $5A");
        output.WriteLine($"{Pusher} PUSH $5A while held: {again.Success} \"{again.Message}\"");
        Assert.Equal((false, "Unable, the move to spot 5A would swing into UAL300 at D1. To force it: PUSHF $5A"), (again.Success, again.Message));
    }

    /// <summary>
    /// G pushes off F7 while F8 stands empty; an arrival parks at F8 15 s after G first moves. G's remaining push passes F8 above
    /// the usual floor, so G finishes; F8's push waits on its stand for it while G is in its way, and then pushes; no warning
    /// is given.
    /// </summary>
    [Fact]
    public void ArrivalParkingAfterThePushWasAccepted_ClearOfTheRestOfThePush_MoverFinishesThenTheOtherPushes()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        LateParked staged = StageLateParked(ground, ("F7", "E75L", "PUSH"), ("F8", "E75L"), 15);
        (AircraftState g, AircraftState p) = (staged.Mover, staged.Waiting);
        bool listed = false;
        bool gStoppedForP = false;
        bool pMovedWhileListed = false;
        LatLon pStart = p.Position;
        int? gDoneAt = null;
        for (int s = 0; s < 300; s++)
        {
            ground.Engine.TickOneSecond();
            staged.Watch.Sample();
            listed |= p.Ground.TowWaitsFor.Contains(Pusher);
            gStoppedForP |= (g.Ground.SpeedLimit == 0.0) && (g.Ground.AutoYieldTarget == Other) && (g.Phases?.CurrentPhase is PushbackPhase);
            gDoneAt ??= g.Phases?.CurrentPhase is PushbackPhase ? null : s;
            pMovedWhileListed |= (MovedFt(p, pStart) > 0.1) && p.Ground.TowWaitsFor.Contains(Pusher);
        }

        string done = Describe(staged, $"G done at {gDoneAt}");
        output.WriteLine(done);
        Assert.True(listed, $"F8's push never listed F7's: {done}");
        Assert.False(gStoppedForP, done);
        Assert.True(gDoneAt is not null, done);
        Assert.False(pMovedWhileListed, $"F8's push left its stand while it waited for F7's: {done}");
        Assert.IsNotType<PushbackPhase>(p.Phases?.CurrentPhase);
        Assert.True(staged.Watch.ClosestFt >= UsualFloorFt, done);
        Assert.DoesNotContain(staged.Warnings, w => w.StartsWith(Pusher, StringComparison.Ordinal) && w.Contains(Other, StringComparison.Ordinal));
    }

    /// <summary>
    /// G pushes off E2 onto T7B; an arrival parks at E3K the second G first moves, inside the rest of G's push. G is held
    /// above the usual floor rather than passing E3K's waiting push closer, both stay, and G is warned once.
    /// </summary>
    [Fact]
    public void ArrivalParkingAsThePushMoves_InsideTheRestOfThePush_IsPassedNoCloserThanTheFloor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        LateParked staged = StageLateParked(ground, ("E2", "E75L", "PUSH T7B"), ("E3K", "E75L"), 0);
        (AircraftState g, AircraftState p) = (staged.Mover, staged.Waiting);
        for (int s = 0; s < 600; s++)
        {
            ground.Engine.TickOneSecond();
            staged.Watch.Sample();
        }

        string waited = Describe(staged, "after 600s");
        output.WriteLine(waited);
        Assert.True(staged.Watch.ClosestFt >= UsualFloorFt, waited);
        Assert.IsType<PushbackPhase>(g.Phases?.CurrentPhase);
        Assert.True(StandPresence.PushWaitsOnStand(p), waited);
        Assert.Equal([HeldWarning("E3K")], staged.Warnings.Where(w => w.StartsWith(Pusher, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A new PUSH on a push under way: refused while the tow moves; planned anew when the push waits on its stand for an aircraft
    /// in its path (accepted from the stand, the wait gone), and when a tow that has moved is held at a stop (planned from where
    /// the aircraft stands and answered by the planner, here with its reason for having no plan).
    /// </summary>
    [Fact]
    public void NewPushDuringAPush_RefusedWhileMoving_ReplannedWhenHeldAtAStopOrWaitingOnItsStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState g = SfoGroundHarness.SpawnParked(ground, Pusher, "E75L", "E2");
        g.Ground.ParkingSpot = "E2";
        Send(ground, Pusher, "PUSH T7B");
        TickUntil(ground, () => g.Phases?.CurrentPhase is not PushbackPhase { HasMoved: false });
        ground.Engine.TickOneSecond();
        Assert.True(
            (g.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (g.Ground.SpeedLimit != 0.0),
            $"test setup: the push is not moving: {g.Phases?.CurrentPhase?.Name} limit={g.Ground.SpeedLimit}"
        );
        AssertPushRefused(ground, Pusher, "PUSH T7B");

        AircraftState p = SfoGroundHarness.SpawnParked(ground, Other, "E75L", "E3K");
        p.Ground.ParkingSpot = "E3K";
        Send(ground, Other, "PUSH");
        TickUntil(ground, () => (g.Ground.SpeedLimit == 0.0) && (g.Ground.AutoYieldTarget == Other));
        Assert.True(
            (g.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (g.Ground.SpeedLimit == 0.0),
            $"test setup: the push is not held at a stop: {g.Phases?.CurrentPhase?.Name} limit={g.Ground.SpeedLimit}"
        );
        Assert.True(StandPresence.PushWaitsOnStand(p) && (p.Ground.SpeedLimit == 0.0), "test setup: E3K's push does not wait on its stand");
        AssertReplannedFromStand(ground, p, "PUSH", "E3K", Pusher);

        CommandResult held = ground.Engine.SendCommand(Pusher, "PUSH T7B");
        output.WriteLine($"{Pusher} PUSH T7B while held: {held.Success} \"{held.Message}\"");
        Assert.Equal((false, "Unable, taxiway T7B is not behind the aircraft"), (held.Success, held.Message));
    }

    /// <summary>
    /// D2's push onto spot 5A reverses into a pull: held at rest in the reversal's dwell, before the pull's first foot, a bare
    /// PUSH is taken as a new push from where the aircraft stands, and its first move dwells exactly when it reverses the tow's
    /// last motion.
    /// </summary>
    [Fact]
    public void HeldTowInAReversalDwell_NewPush_IsReplanned()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground);
        Send(ground, Pusher, Push);
        TickUntil(ground, () => pusher.Phases is { CurrentIndex: > 0, CurrentPhase: PushbackPhase { Move.DwellBefore: true, HasMoved: false } });
        PhaseList phases = Assert.IsType<PhaseList>(pusher.Phases);
        Assert.True(
            (phases.CurrentPhase is PushbackPhase { Move.DwellBefore: true, HasMoved: false }) && (phases.CurrentIndex > 0),
            $"test setup: the tow is not in a reversal's dwell: {phases.CurrentPhase?.Name}"
        );
        PushbackLegKind lastKind = Assert.IsType<PushbackPhase>(phases.Phases[phases.CurrentIndex - 1]).Kind;
        pusher.Ground.SpeedLimit = 0.0;
        pusher.IndicatedAirspeed = 0.0;

        Send(ground, Pusher, "PUSH");
        PushbackPhase first = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        output.WriteLine($"last motion {lastKind}; first planned move {first.Kind} {first.Move.Shape}, dwell {first.Move.DwellBefore}");
        Assert.Equal(first.Kind != lastKind, first.Move.DwellBefore);
    }

    /// <summary>A tow told to hold while it still rolls is a moving tow: a new PUSH is refused until it has braked to rest.</summary>
    [Fact]
    public void TowBrakingToAHoldStillRolling_NewPush_IsRefused()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        (AircraftState pusher, AircraftState _) = Stage(ground);
        Send(ground, Pusher, Push);
        TickUntil(
            ground,
            () => (pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (pusher.GroundSpeed > TugReleasePhase.AtRestKts)
        );
        Assert.True(
            (pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (pusher.GroundSpeed > TugReleasePhase.AtRestKts),
            $"test setup: the tow is not rolling: {pusher.Phases?.CurrentPhase?.Name} gs={pusher.GroundSpeed}"
        );
        pusher.Ground.SpeedLimit = 0.0;

        AssertPushRefused(ground, Pusher, "PUSH");
    }

    /// <summary>
    /// G, pushing off C5 to spot 5A, is held and warned for the arrival that parked at D1 after G's push was accepted; given
    /// PUSH $5B at rest it is planned from where it stands round D1's waiting push, and both pushes finish no closer than the
    /// floor, D1's leaving its stand before G's ends.
    /// </summary>
    [Fact]
    public void HeldMoverAtC5_NewPush5B_IsAcceptedAndBothFinishAboveTheFloor()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        LateParked staged = StageLateParked(ground, ("C5", "B739", "PUSH $5A"), ("D1", "B38M"), 30);
        (AircraftState g, AircraftState p) = (staged.Mover, staged.Waiting);
        TickUntil(
            ground,
            () =>
            {
                staged.Watch.Sample();
                return staged.Warnings.Contains(HeldWarning("D1")) && (g.GroundSpeed <= TugReleasePhase.AtRestKts);
            }
        );
        Assert.True(
            staged.Warnings.Contains(HeldWarning("D1")) && (g.Ground.SpeedLimit == 0.0) && (g.GroundSpeed <= TugReleasePhase.AtRestKts),
            Describe(staged, "test setup: G is not held at rest and warned")
        );

        Send(ground, Pusher, "PUSH $5B");
        LatLon pStart = p.Position;
        int? pLeftAt = null;
        int? gDoneAt = null;
        int? pDoneAt = null;
        for (int s = 0; (s < 600) && ((gDoneAt is null) || (pDoneAt is null)); s++)
        {
            ground.Engine.TickOneSecond();
            staged.Watch.Sample();
            pLeftAt ??= MovedFt(p, pStart) > 0.1 ? s : null;
            gDoneAt ??= g.Phases?.CurrentPhase is HoldingAfterPushbackPhase ? s : null;
            pDoneAt ??= p.Phases?.CurrentPhase is HoldingAfterPushbackPhase ? s : null;
        }

        string done = Describe(staged, $"D1 left its stand at {pLeftAt}, G done at {gDoneAt}, D1 done at {pDoneAt}");
        output.WriteLine(done);
        Assert.True((gDoneAt is not null) && (pDoneAt is not null), done);
        Assert.True(staged.Watch.ClosestFt >= UsualFloorFt, done);
        Assert.True(pLeftAt < gDoneAt, done);
    }

    /// <summary>
    /// D2's tow to stand D4, with D3 empty, records D4 once it has moved; held at rest and given PUSH A, it is planned from where it
    /// stands onto the taxiway and records no stand.
    /// </summary>
    [Fact]
    public void HeldStandTowReplannedToATaxiway_RecordsNoStand()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(Stand), Stand);
        pusher.Ground.ParkingSpot = Stand;
        Send(ground, Pusher, $"PUSH @{TowDestination}");
        TickUntil(ground, () => pusher.Ground.ParkingSpot == TowDestination);
        Assert.True(
            (pusher.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (pusher.Ground.ParkingSpot == TowDestination),
            $"test setup: the tow has not moved: {pusher.Phases?.CurrentPhase?.Name} spot={pusher.Ground.ParkingSpot}"
        );
        pusher.Ground.SpeedLimit = 0.0;
        pusher.IndicatedAirspeed = 0.0;

        Send(ground, Pusher, "PUSH A");
        Assert.Null(pusher.Ground.ParkingSpot);
    }

    /// <summary>
    /// As in <see cref="ArrivalParkingAfterThePushWasAccepted_BothStayAndTheMoverIsWarned"/>, but G's plan judged an aircraft of
    /// the arrival's callsign parked at F8, far from G's path; it is deleted and the arrival parks at D1 under that callsign. G's
    /// plan never judged an aircraft at D1, so the arrival is late-parked all the same: both stay and G is warned once.
    /// </summary>
    [Fact]
    public void JudgedAircraftReplacedBySameCallsignAtAStandInThePath_IsLateParked()
    {
        if (Build() is not { } ground)
        {
            return;
        }

        AircraftState far = SfoGroundHarness.SpawnParked(ground, Other, "E75L", "F8");
        far.Ground.ParkingSpot = "F8";
        AircraftState g = SfoGroundHarness.SpawnParked(ground, Pusher, "B739", "C5");
        g.Ground.ParkingSpot = "C5";
        Send(ground, Pusher, "PUSH $5A");
        Assert.Equal(
            "F8",
            Assert.Contains(Other, Assert.IsType<IReadOnlyDictionary<string, string?>>(g.Ground.TowJudgedNeighbours, exactMatch: false))
        );
        TickUntil(ground, () => g.Phases?.CurrentPhase is not PushbackPhase { HasMoved: false });
        for (int s = 0; s < 29; s++)
        {
            ground.Engine.TickOneSecond();
        }

        Send(ground, Other, "DEL");
        ground.Engine.TickOneSecond();
        Assert.IsType<PushbackPhase>(g.Phases?.CurrentPhase);
        AircraftState p = SfoGroundHarness.SpawnParked(ground, Other, "B38M", "D1");
        p.Ground.ParkingSpot = "D1";
        Assert.True(GroundOutline.ClearanceBetween(g, false, p) >= UsualFloorFt, "test setup: the arrival parked inside G's outline floor");
        var watch = new GapWatch(g, p);
        watch.Sample();
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Send(ground, Other, "PUSH");
        for (int s = 0; s < 600; s++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
        }

        string waited = Describe(new LateParked(g, p, watch, warnings), "after 600s");
        output.WriteLine(waited);
        Assert.Contains(Pusher, p.Ground.TowWaitsFor);
        Assert.True(StandPresence.PushWaitsOnStand(p), waited);
        Assert.IsType<PushbackPhase>(g.Phases?.CurrentPhase);
        Assert.Equal(0.0, g.Ground.SpeedLimit);
        Assert.Equal(Other, g.Ground.AutoYieldTarget);
        Assert.True(watch.ClosestFt >= UsualFloorFt, waited);
        Assert.Equal([HeldWarning("D1")], warnings.Where(w => w.StartsWith(Pusher, StringComparison.Ordinal)));
    }

    /// <summary>A G push off one stand, moved, and a P aircraft parked on another a given time after G first moved, then given a bare PUSH.</summary>
    private sealed record LateParked(AircraftState Mover, AircraftState Waiting, GapWatch Watch, List<string> Warnings);

    /// <summary>
    /// G parked at its stand is given its push; once it first moves and a further delay has passed, P is spawned parked at its
    /// stand clear of G's outline floor and given a bare PUSH. Every warning the engine emits from then on is collected.
    /// </summary>
    private LateParked StageLateParked(
        SfoGround ground,
        (string Stand, string Type, string Command) mover,
        (string Stand, string Type) waiting,
        int delaySeconds
    )
    {
        AircraftState g = SfoGroundHarness.SpawnParked(ground, Pusher, mover.Type, mover.Stand);
        g.Ground.ParkingSpot = mover.Stand;
        Send(ground, Pusher, mover.Command);
        TickUntil(ground, () => g.Phases?.CurrentPhase is not PushbackPhase { HasMoved: false });
        for (int s = 0; s < delaySeconds; s++)
        {
            ground.Engine.TickOneSecond();
        }

        Assert.IsType<PushbackPhase>(g.Phases?.CurrentPhase);
        AircraftState p = SfoGroundHarness.SpawnParked(ground, Other, waiting.Type, waiting.Stand);
        p.Ground.ParkingSpot = waiting.Stand;
        Assert.True(GroundOutline.ClearanceBetween(g, false, p) >= UsualFloorFt, "test setup: the arrival parked inside G's outline floor");
        var watch = new GapWatch(g, p);
        watch.Sample();
        List<string> warnings = [];
        ground.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        Send(ground, Other, "PUSH");
        return new LateParked(g, p, watch, warnings);
    }

    /// <summary>The amber warning the held mover is given once, naming the stand the other push waits on.</summary>
    private static string HeldWarning(string waitingStand) =>
        $"{Pusher} is held short of {Other} at {waitingStand}, which waits at its gate: give {Pusher} a new PUSH, BREAK or PUSHF";

    private static string Describe(LateParked staged, string when)
    {
        (AircraftState g, AircraftState p) = (staged.Mover, staged.Waiting);
        return $"{when}: {Pusher} {g.Phases?.CurrentPhase?.Name} limit={g.Ground.SpeedLimit} yield={g.Ground.AutoYieldTarget ?? "none"}; "
            + $"{Other} {p.Phases?.CurrentPhase?.Name} limit={p.Ground.SpeedLimit} waits=[{string.Join(",", p.Ground.TowWaitsFor)}]; "
            + $"closest {staged.Watch.ClosestFt.ToString("F1", CultureInfo.InvariantCulture)} ft; warnings [{string.Join(" | ", staged.Warnings)}]";
    }

    /// <summary>
    /// A new PUSH given to a push waiting on its stand for <paramref name="waitedFor"/> is planned anew from the stand and accepted:
    /// a new push off the stand replaces the running one, it no longer waits for <paramref name="waitedFor"/>, no held warning is
    /// left on it, and the stand stays its own.
    /// </summary>
    private void AssertReplannedFromStand(SfoGround ground, AircraftState aircraft, string command, string stand, string waitedFor)
    {
        PushbackPhase before = Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Contains(waitedFor, aircraft.Ground.TowWaitsFor);
        CommandResult result = ground.Engine.SendCommand(aircraft.Callsign, command);
        output.WriteLine($"{aircraft.Callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.Equal(stand, aircraft.Ground.ParkingSpot);
        PushbackPhase now = Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        Assert.NotSame(before, now);
        Assert.True(now.StartsAtStand, "the new push is not planned from the stand");
        Assert.DoesNotContain(waitedFor, aircraft.Ground.TowWaitsFor);
        Assert.Empty(aircraft.Ground.TowHeldWarnings);
    }

    /// <summary>
    /// A PUSH the planner refuses with exactly <paramref name="refusal"/>: the running push and every move queued behind it are
    /// left as they were.
    /// </summary>
    private void AssertRefusedByThePlanner(SfoGround ground, AircraftState aircraft, string command, string refusal)
    {
        PushbackPhase before = Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        List<TugMove> movesBefore = QueuedMoves(aircraft);
        CommandResult result = ground.Engine.SendCommand(aircraft.Callsign, command);
        output.WriteLine($"{aircraft.Callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.Equal((false, refusal), (result.Success, result.Message));
        Assert.Same(before, aircraft.Phases?.CurrentPhase);
        Assert.Equal(movesBefore, QueuedMoves(aircraft));
    }

    /// <summary>
    /// Ticks up to 300 seconds, until both aircraft hold after their pushes: the second each first moved off where it stood, or
    /// -1 when it never moved.
    /// </summary>
    private static (int FirstMovedS, int SecondMovedS) TickUntilBothHeldAfterPushback(
        SfoGround ground,
        AircraftState first,
        AircraftState second,
        GapWatch watch
    )
    {
        (LatLon firstStart, LatLon secondStart) = (first.Position, second.Position);
        (int firstMoved, int secondMoved) = (-1, -1);
        for (int t = 1; (t <= BudgetSeconds) && !BothHeldAfterPushback(first, second); t++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
            firstMoved = ((firstMoved < 0) && (MovedFt(first, firstStart) > 0.1)) ? t : firstMoved;
            secondMoved = ((secondMoved < 0) && (MovedFt(second, secondStart) > 0.1)) ? t : secondMoved;
        }

        return (firstMoved, secondMoved);
    }

    private static bool BothHeldAfterPushback(AircraftState first, AircraftState second) =>
        (first.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase);

    private void AssertPushRefused(SfoGround ground, string callsign, string command)
    {
        CommandResult result = ground.Engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.False(result.Success, $"{command} was accepted");
        Assert.Equal("Unable, only face/tail amendment accepted during pushback", result.Message);
    }

    /// <summary>
    /// The D2 push waits for D3's aircraft in the alley, optionally restored mid-wait: the second it first moves after D3's
    /// taxi, and its end pose.
    /// </summary>
    private (int StartSecond, PushbackPose End) WaitThenFly(SfoGround ground, bool restoreMidWait)
    {
        (AircraftState pusher, AircraftState holder) = Stage(ground);
        PushIntoTheAlley(ground, holder);
        Send(ground, Pusher, Push);
        Tick(ground, WaitSeconds, new GapWatch(pusher));
        if (restoreMidWait)
        {
            string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
            ground.Engine.RestoreFromSnapshot(
                Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default))
            );
            pusher = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        }

        LatLon start = pusher.Position;
        Send(ground, Other, "TAXI A");
        int seconds = 0;
        while ((seconds < BudgetSeconds) && (MovedFt(pusher, start) <= 0.1))
        {
            ground.Engine.TickOneSecond();
            seconds++;
        }

        TickUntil(ground, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return (seconds, new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees));
    }

    /// <summary>The push's moves up to its first reversal keep the usual floor from the other aircraft; its whole path does not.</summary>
    private static void AssertOnlyBeyondTheFirstReversalReaches(AircraftState pusher, AircraftState other)
    {
        List<TugMove> moves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        int reversal = moves.FindIndex(1, m => m.DwellBefore);
        Assert.True(reversal > 0, "test setup: the push has no reversal");
        Assert.Null(FirstFoulFt(pusher, moves[..reversal], other));
        Assert.NotNull(FirstFoulFt(pusher, moves, other));
    }

    /// <summary>
    /// The push's path, the tug ahead of the nose on its pull included, comes inside the floor of the other aircraft; without
    /// the tug it does not.
    /// </summary>
    private static void AssertOnlyTheTugReaches(AircraftState pusher, AircraftState other)
    {
        List<TugMove> moves = [.. pusher.Phases!.Phases.OfType<PushbackPhase>().Select(p => p.Move)];
        Assert.Contains(moves, m => m.Kind == PushbackLegKind.Pull);
        Assert.NotNull(FirstFoulFt(pusher, moves, other));
        Assert.Null(FirstFoulFt(pusher, moves, other, withTug: false));
    }

    /// <summary>The other aircraft holding in position at a layout node, nose on the given true heading, and the pusher on its stand.</summary>
    private static (AircraftState Pusher, AircraftState Other) StageHolding(SfoGround ground, string stand, int nodeId, double headingDeg)
    {
        string type = TypeFor(stand);
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, type, stand);
        pusher.Ground.ParkingSpot = stand;
        AircraftState other = SfoGroundHarness.SpawnAt(
            ground,
            Other,
            type,
            (ground.Layout.Nodes[nodeId], new TrueHeading(headingDeg)),
            new HoldingInPositionPhase()
        );
        return (pusher, other);
    }

    /// <summary>
    /// A B737 at the D alley node only D2's pull after its reversal reaches, nose on the line out through
    /// <see cref="PullingFoulingNode"/>, given a tow of three moves: a pull out along that line to <see cref="TowOutBeyondFt"/>
    /// past that node, a push back to where it started, and a pull out to the same point again, then a hold.
    /// </summary>
    private static AircraftState StageTowOutAndBack(SfoGround ground)
    {
        GroundNode startNode = ground.Layout.Nodes[AlleyNodeBeyondReversal];
        LatLon start = startNode.Position;
        LatLon via = ground.Layout.Nodes[PullingFoulingNode].Position;
        var outward = new TrueHeading(GeoMath.BearingTo(start, via));
        double outFt = (GeoMath.DistanceNm(start, via) * GeoMath.FeetPerNm) + TowOutBeyondFt;
        LatLon clear = GeoMath.ProjectPoint(start, outward, outFt / GeoMath.FeetPerNm);
        AircraftState tow = SfoGroundHarness.SpawnAt(ground, Other, "B737", (startNode, outward), new HoldingInPositionPhase());
        tow.Phases = new PhaseList();
        tow.Phases.Add(TowPhase(TugMove.ToPoint(PushbackLegKind.Pull, clear), clear, isLast: false));
        tow.Phases.Add(TowPhase(TugMove.ToPoint(PushbackLegKind.Push, start) with { DwellBefore = true }, start, isLast: false));
        tow.Phases.Add(TowPhase(TugMove.ToPoint(PushbackLegKind.Pull, clear) with { DwellBefore = true }, clear, isLast: true));
        tow.Phases.Add(new HoldingAfterPushbackPhase());
        tow.Phases.Start(CommandDispatcher.BuildMinimalContext(tow, ActiveRunways.Empty, ground.Layout));
        return tow;
    }

    /// <summary>One move of a tow staged off a stand, stopping at its end.</summary>
    private static PushbackPhase TowPhase(TugMove move, LatLon end, bool isLast) =>
        new()
        {
            Move = move,
            PlannedEnd = end,
            StartsAtStand = false,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
            IsLastMove = isLast,
        };

    /// <summary>
    /// D3's type at D3's stand, nose on <see cref="StraightTowNoseDeg"/>, given a tow of one move, a push straight back
    /// <see cref="StraightTowFt"/>, then a hold.
    /// </summary>
    private static AircraftState StageStraightTowOffD3(SfoGround ground)
    {
        GroundNode stand = ground.Layout.Nodes[OtherStandNode];
        LatLon end = GeoMath.ProjectPoint(stand.Position, new TrueHeading(StraightTowNoseDeg + 180.0), StraightTowFt / GeoMath.FeetPerNm);
        var start = new PushbackPose(stand.Position, StraightTowNoseDeg);
        return StageTow(ground, TypeFor(OtherStand), stand, start, [(TugMove.Straight(PushbackLegKind.Push, StraightTowFt), end)]);
    }

    /// <summary>
    /// A B737 <see cref="PushedOutAheadFt"/> ahead of <see cref="PullingFoulingNode"/>, nose on <see cref="PullingFoulingHeading"/>,
    /// inside D2's push path, given a tow of two moves: a push back to <see cref="PushedOutBehindFt"/> behind that node, out of the
    /// path, and, after the reversal, a pull forward to the node, where only its tug and towbar reach the path; then a hold.
    /// </summary>
    private static AircraftState StagePushOutThenPullBack(SfoGround ground)
    {
        GroundNode node = ground.Layout.Nodes[PullingFoulingNode];
        LatLon start = GeoMath.ProjectPoint(node.Position, new TrueHeading(PullingFoulingHeading), PushedOutAheadFt / GeoMath.FeetPerNm);
        LatLon back = GeoMath.ProjectPoint(node.Position, new TrueHeading(PullingFoulingHeading + 180.0), PushedOutBehindFt / GeoMath.FeetPerNm);
        TugMove pullBack = TugMove.ToPoint(PushbackLegKind.Pull, node.Position) with { DwellBefore = true };
        var pose = new PushbackPose(start, PullingFoulingHeading);
        return StageTow(ground, "B737", node, pose, [(TugMove.ToPoint(PushbackLegKind.Push, back), back), (pullBack, node.Position)]);
    }

    /// <summary>
    /// An aircraft of <paramref name="type"/> spawned at <paramref name="node"/> and set at <paramref name="start"/>, given a tow of
    /// <paramref name="moves"/>, each stopping at its end, then a hold.
    /// </summary>
    private static AircraftState StageTow(SfoGround ground, string type, GroundNode node, PushbackPose start, List<(TugMove Move, LatLon End)> moves)
    {
        AircraftState tow = SfoGroundHarness.SpawnAt(ground, Other, type, (node, new TrueHeading(start.NoseTrueDeg)), new HoldingInPositionPhase());
        tow.Position = start.Position;
        tow.Phases = new PhaseList();
        for (int i = 0; i < moves.Count; i++)
        {
            tow.Phases.Add(TowPhase(moves[i].Move, moves[i].End, isLast: i == (moves.Count - 1)));
        }

        tow.Phases.Add(new HoldingAfterPushbackPhase());
        tow.Phases.Start(CommandDispatcher.BuildMinimalContext(tow, ActiveRunways.Empty, ground.Layout));
        return tow;
    }

    /// <summary>
    /// The straight of the tow off D3 ends keeping the floor from D2's whole push path, while the same straight flown
    /// <see cref="StraightTowOvershootFt"/> further would come into it.
    /// </summary>
    private static void AssertStraightEndsShortOfThePath(AircraftState pusher, IReadOnlyList<TugMove> pushMoves, AircraftState tow)
    {
        var travel = new TrueHeading(StraightTowNoseDeg + 180.0);
        LatLon end = GeoMath.ProjectPoint(tow.Position, travel, StraightTowFt / GeoMath.FeetPerNm);
        LatLon beyond = GeoMath.ProjectPoint(tow.Position, travel, (StraightTowFt + StraightTowOvershootFt) / GeoMath.FeetPerNm);
        Assert.Null(PoseFirstFoulFt(pusher, pushMoves, tow.AircraftType, new PushbackPose(end, StraightTowNoseDeg), towedNoseFirst: false));
        Assert.NotNull(PoseFirstFoulFt(pusher, pushMoves, tow.AircraftType, new PushbackPose(beyond, StraightTowNoseDeg), towedNoseFirst: false));
    }

    /// <summary>
    /// At <see cref="PullingFoulingNode"/>, nose on <see cref="PullingFoulingHeading"/>, a pull brings only the tug and towbar
    /// ahead of the nose inside the floor of D2's push path, not the airframe.
    /// </summary>
    private static void AssertOnlyThePullsTugReaches(SfoGround ground, AircraftState pusher, IReadOnlyList<TugMove> pushMoves, string type)
    {
        var end = new PushbackPose(ground.Layout.Nodes[PullingFoulingNode].Position, PullingFoulingHeading);
        Assert.NotNull(PoseFirstFoulFt(pusher, pushMoves, type, end, towedNoseFirst: true));
        Assert.Null(PoseFirstFoulFt(pusher, pushMoves, type, end, towedNoseFirst: false));
    }

    /// <summary>
    /// How far along the push's whole path, from where it stands, an aircraft of <paramref name="type"/> at
    /// <paramref name="pose"/> first comes inside its floor, or null when it never does.
    /// </summary>
    private static double? PoseFirstFoulFt(AircraftState pusher, IReadOnlyList<TugMove> moves, string type, PushbackPose pose, bool towedNoseFirst) =>
        SweepFirstFoulFt(pusher, moves, Neighbour(Other, pose, type, towedNoseFirst), withTug: true);

    /// <summary>Whether the tow's outline where it stands, its tug ahead of the nose on a pull, keeps the floor from the push's whole path.</summary>
    private static bool TowPoseClearOf(AircraftState pusher, IReadOnlyList<TugMove> pushMoves, AircraftState tow) =>
        FirstFoulFt(pusher, pushMoves, tow, towedNoseFirst: tow.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull }) is null;

    private static double? FirstFoulFt(
        AircraftState pusher,
        IReadOnlyList<TugMove> moves,
        AircraftState other,
        bool withTug = true,
        bool towedNoseFirst = false
    )
    {
        var pose = new PushbackPose(other.Position, other.TrueHeading.Degrees);
        return SweepFirstFoulFt(pusher, moves, Neighbour(other.Callsign, pose, other.AircraftType, towedNoseFirst), withTug);
    }

    /// <summary>
    /// How far along the push's whole path, from where it stands, <paramref name="neighbour"/> first comes inside its floor, or
    /// null when it never does; without <paramref name="withTug"/> every move is swept as a push, so no tug leads a pull.
    /// </summary>
    private static double? SweepFirstFoulFt(AircraftState pusher, IReadOnlyList<TugMove> moves, TugParkedNeighbour neighbour, bool withTug)
    {
        var footprint = AircraftFootprint.FromType(pusher.AircraftType);
        var start = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        IReadOnlyList<TugMoveTrace> traces = TugKinematics.Simulate(start, moves, footprint, TugMovePlanner.StepFt).Moves;
        if (!withTug)
        {
            traces = [.. traces.Select(t => t with { Move = t.Move with { Kind = PushbackLegKind.Push } })];
        }

        return TugNeighbourSweep.FirstFoulAlongFt(traces, neighbour, start.Position, footprint, rowClearanceFt: null);
    }

    /// <summary>A neighbour off any stand, of <paramref name="type"/> at <paramref name="pose"/>, for the push's sweep.</summary>
    private static TugParkedNeighbour Neighbour(string callsign, PushbackPose pose, string type, bool towedNoseFirst) =>
        new()
        {
            Callsign = callsign,
            Position = pose.Position,
            TrueHeadingDeg = pose.NoseTrueDeg,
            Footprint = AircraftFootprint.FromType(type),
            StandName = null,
            AtStand = false,
            TowedNoseFirst = towedNoseFirst,
        };

    private static void PushIntoTheAlley(SfoGround ground, AircraftState holder)
    {
        CommandResult first = ground.Engine.SendCommand(holder.Callsign, "PUSH");
        Assert.True(first.Success, first.Message);
        TickUntil(ground, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);
    }

    private static void AssertWaitsOnStand(AircraftState pusher, LatLon start, string stand, string waitsFor)
    {
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(MovedFt(pusher, start) < 0.1, $"left the stand by {MovedFt(pusher, start):F1} ft while it waits");
        Assert.Equal(waitsFor, pusher.Ground.AutoYieldTarget);
        Assert.Equal(stand, pusher.Ground.ParkingSpot);
    }

    /// <summary>
    /// Flies the push to its end, which it must reach, and asserts the closest outline gap over the whole run keeps the usual
    /// floor.
    /// </summary>
    private void FlyToTheEnd(SfoGround ground, AircraftState pusher, GapWatch watch)
    {
        TickUntil(
            ground,
            () =>
            {
                watch.Sample();
                return pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
            }
        );
        output.WriteLine(FormattableString.Invariant($"{pusher.Phases?.CurrentPhase?.Name}, closest {watch.ClosestFt:F1} ft"));
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.True(watch.ClosestFt >= UsualFloorFt, FormattableString.Invariant($"came {watch.ClosestFt:F1} ft from another aircraft"));
    }

    private void Send(SfoGround ground, string callsign, string command)
    {
        CommandResult result = ground.Engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
    }

    private static void Tick(SfoGround ground, int seconds, GapWatch watch)
    {
        for (int t = 0; t < seconds; t++)
        {
            ground.Engine.TickOneSecond();
            watch.Sample();
        }
    }

    private static double MovedFt(AircraftState aircraft, LatLon start) => GeoMath.DistanceNm(start, aircraft.Position) * GeoMath.FeetPerNm;

    /// <summary>Whether the aircraft is far enough off that no outline of it can reach the push off a neighbouring stand.</summary>
    private static bool FarFrom(AircraftState aircraft, AircraftState pusher) =>
        (GeoMath.DistanceNm(aircraft.Position, pusher.Position) * GeoMath.FeetPerNm) > 1500.0;

    /// <summary>The closest the push's outline comes to each watched aircraft's, sampled once a second from the push.</summary>
    private sealed class GapWatch(AircraftState pusher, params AircraftState[] others)
    {
        public LatLon Start { get; } = pusher.Position;

        public double ClosestFt { get; private set; } = double.MaxValue;

        public void Sample()
        {
            bool pulled = pusher.Phases?.CurrentPhase is PushbackPhase { Move.Kind: PushbackLegKind.Pull };
            foreach (AircraftState other in others.Where(o => o.IsOnGround))
            {
                ClosestFt = Math.Min(ClosestFt, GroundOutline.ClearanceBetween(pusher, pulled, other));
            }
        }
    }

    private void AssertGateUntilMovedThenNull(SfoGround ground, AircraftState pusher)
    {
        Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Equal(Stand, pusher.Ground.ParkingSpot);
        TickUntil(ground, () => pusher.Phases?.CurrentPhase is not PushbackPhase { StartsAtStand: true, HasMoved: false });
        output.WriteLine($"{pusher.Phases?.CurrentPhase?.Name}, parking spot {pusher.Ground.ParkingSpot ?? "none"}");
        Assert.True(pusher.Phases?.CurrentPhase is PushbackPhase or HoldingAfterPushbackPhase, pusher.Phases?.CurrentPhase?.Name);
        Assert.Null(pusher.Ground.ParkingSpot);
    }

    /// <summary>The limit and yield target one detector pass gives the mover, after a pass to settle what the last one carried.</summary>
    private static (double? Limit, string? Target) Limits(SfoGround ground, AircraftState mover, AircraftState pusher)
    {
        List<AircraftState> pair = [mover, pusher];
        GroundConflictDetector.ApplySpeedLimits(pair, ground.Layout);
        GroundConflictDetector.ApplySpeedLimits(pair, ground.Layout);
        return (mover.Ground.SpeedLimit, mover.Ground.AutoYieldTarget);
    }

    private SfoGround? Build() => SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off);

    /// <summary>The pusher parked on D2 and the other aircraft parked on D3.</summary>
    private static (AircraftState Pusher, AircraftState Other) Stage(SfoGround ground) => Stage(ground, Stand, OtherStand);

    private static (AircraftState Pusher, AircraftState Other) Stage(SfoGround ground, string stand, string otherStand)
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, TypeFor(stand), stand);
        pusher.Ground.ParkingSpot = stand;
        AircraftState other = SfoGroundHarness.SpawnParked(ground, Other, TypeFor(otherStand), otherStand);
        other.Ground.ParkingSpot = otherStand;
        return (pusher, other);
    }

    /// <summary>The aircraft type that really uses <paramref name="stand"/> at SFO.</summary>
    private static string TypeFor(string stand) =>
        stand switch
        {
            "C7" => "B739",
            "C9" => "B763",
            "D2" => "B737",
            "D3" => "B38M",
            "D4" => "B38M",
            "D5" => "A320",
            "D15" => "A319",
            "E5" => "B39M",
            _ => throw new ArgumentOutOfRangeException(nameof(stand), stand, "stand has no staged real aircraft type"),
        };

    private static void TickUntil(SfoGround ground, Func<bool> done)
    {
        for (int t = 0; (t < BudgetSeconds) && !done(); t++)
        {
            ground.Engine.TickOneSecond();
        }
    }
}

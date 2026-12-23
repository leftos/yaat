using System.Globalization;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3914: a push held at rest for an aircraft that finished its own push alongside finishes short only within
/// <see cref="GroundConflictDetector.FinishShortWithinFt"/> of its planned end, and only where its taxi out from that pose is
/// clear; otherwise it keeps holding, the RPO gets one line per hold, and it resumes by itself once the blocker moves. A B738
/// bare PUSH off KOAK gate 25, with an aircraft holding after its own push staged tail to tail with the push's end, 10 ft
/// inside the pair's floor of it, so the push comes to rest about 10 ft short.
/// </summary>
public class Yaat3914PushFinishShortTests(ITestOutputHelper output)
{
    private const string Pusher = "N123AB";
    private const string PusherType = "B738";
    private const string Stand = "25";
    private const string Blocker = "UAL2";
    private const string SecondBlocker = "UAL3";
    private const string BlockerType = "B738";
    private const string StandNeighbour = "SWA2436";

    /// <summary>A push finishes or comes to rest well inside this; a frozen tow never does.</summary>
    private const int PushBudgetSeconds = 300;

    /// <summary>How long a held push is watched, seconds.</summary>
    private const int HeldSeconds = 120;

    /// <summary>How long the push gets to finish once its last blocker is gone, seconds.</summary>
    private const int ResumeBudgetSeconds = 120;

    /// <summary>How far the blocker's outline is staged inside the pair's floor of the push's end pose, feet.</summary>
    private const double InsideTheFloorFt = 10.0;

    /// <summary>Where the blocker's centre is first tried, feet beyond the push's end along its tail.</summary>
    private const double FirstTryFt = 100.0;

    /// <summary>How far the push has come off its stand when the blocker is staged, feet, so no stand wait can plan for it.</summary>
    private const double StagedAfterFt = 30.0;

    /// <summary>The stand neighbour across the push line, as <c>PushReadbackNotesTests</c> stages it, feet.</summary>
    private const double NeighbourBehindFt = 210.0;

    private const double NeighbourRightFt = 120.0;

    /// <summary>
    /// Held within 20 ft of its planned end by an aircraft that finished its own push, with nothing at a stand in the way of its
    /// taxi out: the push finishes short where it rests, outside the floor, and the RPO is told once.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeetOfItsEnd_ByAFinishedPush_WithItsTaxiOutClear_FinishesShort_WithTheNoticeOnce()
    {
        if (StageHeld(withStandNeighbour: false, new HoldingAfterPushbackPhase()) is not { } run)
        {
            return;
        }

        int done = SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => run.Pusher.Phases?.CurrentPhase is not PushbackPhase,
            PushBudgetSeconds,
            eachSecond: null
        );
        double shortFt = FeetBetween(run.Pusher.Position, run.End);
        double clearanceFt = GroundOutline.ClearanceBetween(run.Pusher, false, run.Blocker);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"done at {done}: {Pusher} {run.Pusher.Phases?.CurrentPhase?.Name} {shortFt:F2} ft short of its end, "
                    + $"{clearanceFt:F2} ft from {Blocker} (floor {run.FloorFt:F2} ft); warnings [{string.Join("; ", run.Warnings)}]"
            )
        );

        Assert.True(done > 0, $"{Pusher} was still in its push after {PushBudgetSeconds} s");
        Assert.True(run.Pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.InRange(shortFt, 2.0, GroundConflictDetector.FinishShortWithinFt);
        Assert.True(clearanceFt >= run.FloorFt - GroundOutlineSweep.OutlineClearanceSlackFt);
        Assert.Equal([$"{Pusher} finished its push short, clear of {Blocker}"], run.Warnings);
    }

    /// <summary>
    /// Held within 20 ft of its planned end by an aircraft that finished its own push, with an aircraft at its stand in the way
    /// of its taxi out from there: the push keeps holding, with one line for the hold; a new blocker after the first leaves is
    /// a new hold with its own line; once the last leaves, it completes at its planned end with no finish-short notice.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeet_WithItsTaxiOutBlocked_HoldsWithOneLinePerHold_AndCompletesOnceTheBlockerLeaves()
    {
        if (StageHeld(withStandNeighbour: true, new HoldingAfterPushbackPhase()) is not { } run)
        {
            return;
        }

        AircraftState pusher = run.Pusher;
        SimulationEngine engine = run.Ground.Engine;
        int atRest = SfoGroundHarness.TickUntil(engine, () => HeldAtRestFor(pusher, Blocker), PushBudgetSeconds, eachSecond: null);
        Assert.True(atRest > 0, $"{Pusher} never came to rest held for {Blocker}; {Describe(pusher)}");
        TugParkedNeighbour? taxiOutBlocker = GroundConflictDetector.TaxiOutBlockerAt(
            pusher,
            GroundConflictDetector.TaxiOutNeighbours(pusher, engine.World.GetSnapshot()),
            run.Ground.Layout
        );
        output.WriteLine($"at rest at {atRest}: {Describe(pusher)}; taxi out blocked by {taxiOutBlocker?.Describe() ?? "nobody"}");
        Assert.True(taxiOutBlocker?.Callsign == StandNeighbour, $"test setup: the taxi out is blocked by {taxiOutBlocker?.Describe() ?? "nobody"}");

        int left = SfoGroundHarness.TickUntil(engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, HeldSeconds, eachSecond: null);
        double shortFt = FeetBetween(pusher.Position, run.End);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"held: {shortFt:F2} ft short; {Describe(pusher)}; warnings [{string.Join("; ", run.Warnings)}]"
            )
        );
        Assert.True(left == -1, $"{Pusher} left its push at t={left}s while {Blocker} still holds after its own");
        Assert.True(pusher.Phases?.CurrentPhase is PushbackPhase);
        Assert.True(shortFt <= GroundConflictDetector.FinishShortWithinFt, $"test setup: held {shortFt:F2} ft short");
        Assert.False(pusher.Ground.TowWaitsFor.Contains(Blocker), $"test setup: {Pusher} was planned to wait for {Blocker}");
        Assert.Equal([$"{Pusher} holding its push for {Blocker}"], run.Warnings);

        engine.World.RemoveAircraft(Blocker);
        AircraftState? second = null;
        Assert.True(
            TickToSubTick(
                engine,
                () => pusher.Ground.TowPushHold is null,
                () => second = SpawnFinishedPush(run.Ground, SecondBlocker, run.BlockerPose),
                5
            ),
            $"{Pusher}'s hold for {Blocker} did not end once it left"
        );
        Assert.NotNull(second);

        int heldAgain = SfoGroundHarness.TickUntil(engine, () => HeldAtRestFor(pusher, SecondBlocker), PushBudgetSeconds, eachSecond: null);
        Assert.True(heldAgain > 0, $"{Pusher} never came to rest held for {SecondBlocker}; {Describe(pusher)}");
        int leftAgain = SfoGroundHarness.TickUntil(engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, HeldSeconds, eachSecond: null);
        double secondClearanceFt = GroundOutline.ClearanceBetween(pusher, false, second);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"held again at {heldAgain}: {Describe(pusher)}, {secondClearanceFt:F2} ft from {SecondBlocker} (floor {run.FloorFt:F2} ft); "
                    + $"warnings [{string.Join("; ", run.Warnings)}]"
            )
        );
        Assert.True(leftAgain == -1, $"{Pusher} left its push at t={leftAgain}s while {SecondBlocker} still holds after its own");
        Assert.Equal([$"{Pusher} holding its push for {Blocker}", $"{Pusher} holding its push for {SecondBlocker}"], run.Warnings);
        Assert.True(secondClearanceFt >= run.FloorFt - GroundOutlineSweep.OutlineClearanceSlackFt);

        engine.World.RemoveAircraft(SecondBlocker);
        int done = SfoGroundHarness.TickUntil(
            engine,
            () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            ResumeBudgetSeconds,
            eachSecond: null
        );
        double offEndFt = FeetBetween(pusher.Position, run.End);
        output.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"done at {done}: {offEndFt:F2} ft off its end; warnings [{string.Join("; ", run.Warnings)}]")
        );
        Assert.True(done > 0, $"{Pusher} did not complete its push within {ResumeBudgetSeconds} s of {SecondBlocker} leaving");
        Assert.True(offEndFt <= 1.0, string.Create(CultureInfo.InvariantCulture, $"{Pusher} ended {offEndFt:F2} ft off its planned end"));
        Assert.DoesNotContain(run.Warnings, w => w.Contains("finished its push short", StringComparison.Ordinal));
    }

    /// <summary>
    /// Held within 20 ft of its planned end by an aircraft that finished its own push, with the aircraft at its stand that blocks
    /// its taxi out: once that stand aircraft leaves, while the finished push still holds beside it, the hold is judged again and
    /// the push finishes short where it rests, with the notice once after the holding line.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeet_WithItsTaxiOutBlocked_FinishesShortOnceTheStandAircraftLeaves()
    {
        if (StageHeld(withStandNeighbour: true, new HoldingAfterPushbackPhase()) is not { } run)
        {
            return;
        }

        AircraftState pusher = run.Pusher;
        SimulationEngine engine = run.Ground.Engine;
        int atRest = SfoGroundHarness.TickUntil(engine, () => HeldAtRestFor(pusher, Blocker), PushBudgetSeconds, eachSecond: null);
        Assert.True(atRest > 0, $"{Pusher} never came to rest held for {Blocker}; {Describe(pusher)}");
        int left = SfoGroundHarness.TickUntil(engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, BlockedWatchSeconds, eachSecond: null);
        Assert.True(left == -1, $"{Pusher} left its push at t={left}s while {StandNeighbour} blocks its taxi out");
        PushbackPhase move = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        double remainingFt = move.TowRemainingFt(pusher);
        TugParkedNeighbour? taxiOutBlocker = GroundConflictDetector.TaxiOutBlockerAt(
            pusher,
            GroundConflictDetector.TaxiOutNeighbours(pusher, engine.World.GetSnapshot()),
            run.Ground.Layout
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"held: {remainingFt:F2} ft left along the tow's path; taxi out blocked by {taxiOutBlocker?.Describe() ?? "nobody"}; "
                    + $"warnings [{string.Join("; ", run.Warnings)}]"
            )
        );
        Assert.True(taxiOutBlocker?.Callsign == StandNeighbour, $"test setup: the taxi out is blocked by {taxiOutBlocker?.Describe() ?? "nobody"}");
        Assert.InRange(remainingFt, 0.0, GroundConflictDetector.FinishShortWithinFt);
        Assert.Equal([$"{Pusher} holding its push for {Blocker}"], run.Warnings);

        engine.World.RemoveAircraft(StandNeighbour);
        int done = SfoGroundHarness.TickUntil(engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, BlockedWatchSeconds, eachSecond: null);
        output.WriteLine($"{StandNeighbour} removed; done at {done}: {Describe(pusher)}; warnings [{string.Join("; ", run.Warnings)}]");
        Assert.True(done > 0, $"{Pusher} kept holding after {StandNeighbour} left");
        Assert.True(pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.Equal([$"{Pusher} holding its push for {Blocker}", $"{Pusher} finished its push short, clear of {Blocker}"], run.Warnings);
    }

    /// <summary>
    /// YAAT-4120 (Q5): held within 20 ft of its planned end by an aircraft resting off a stand that is holding in position rather
    /// than after its own push, with its taxi out clear: the push finishes short where it rests, as beside a finished push.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeetOfItsEnd_ByAnAircraftHoldingInPositionOffAStand_WithItsTaxiOutClear_FinishesShort()
    {
        if (StageHeld(withStandNeighbour: false, new HoldingInPositionPhase()) is not { } run)
        {
            return;
        }

        Assert.IsType<HoldingInPositionPhase>(run.Blocker.Phases?.CurrentPhase);
        Assert.True(GroundConflictDetector.Rests(run.Blocker), $"test setup: {Blocker} does not rest; {Describe(run.Blocker)}");
        Assert.False(StandPresence.IsStillOnStand(run.Blocker), $"test setup: {Blocker} is on a stand");
        Assert.False(StandPresence.IsParkedOnStandForOthers(run.Blocker), $"test setup: {Blocker} is parked on a stand to others");

        int done = SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => run.Pusher.Phases?.CurrentPhase is not PushbackPhase,
            PushBudgetSeconds,
            eachSecond: null
        );
        double shortFt = FeetBetween(run.Pusher.Position, run.End);
        double clearanceFt = GroundOutline.ClearanceBetween(run.Pusher, false, run.Blocker);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"done at {done}: {Pusher} {run.Pusher.Phases?.CurrentPhase?.Name} {shortFt:F2} ft short of its end, "
                    + $"{clearanceFt:F2} ft from {Blocker} (floor {run.FloorFt:F2} ft); warnings [{string.Join("; ", run.Warnings)}]"
            )
        );

        Assert.True(done > 0, $"{Pusher} was still in its push after {PushBudgetSeconds} s; {Describe(run.Pusher)}");
        Assert.True(run.Pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.InRange(shortFt, 2.0, GroundConflictDetector.FinishShortWithinFt);
        Assert.True(clearanceFt >= run.FloorFt - GroundOutlineSweep.OutlineClearanceSlackFt);
        Assert.Equal([$"{Pusher} finished its push short, clear of {Blocker}"], run.Warnings);
    }

    /// <summary>
    /// YAAT-4120 (Q5) guard: the same push held within 20 ft of its planned end by an aircraft at parking does not finish short:
    /// a stop for an aircraft on its stand (<see cref="StandPresence.IsStillOnStand"/>) vetoes the finish short, so the push keeps
    /// holding with no hold for it and no holding line.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeetOfItsEnd_ByAnAircraftAtParking_DoesNotFinishShort()
    {
        if (StageHeld(withStandNeighbour: false, new AtParkingPhase()) is not { } run)
        {
            return;
        }

        Assert.IsType<AtParkingPhase>(run.Blocker.Phases?.CurrentPhase);
        Assert.True(GroundConflictDetector.Rests(run.Blocker), $"test setup: {Blocker} does not rest; {Describe(run.Blocker)}");
        Assert.True(StandPresence.IsStillOnStand(run.Blocker), $"test setup: {Blocker} is not on a stand");
        AssertHoldsWithoutFinishingShort(run);
    }

    /// <summary>
    /// YAAT-4120 (Q5) guard: the same push held within 20 ft of its planned end by an aircraft whose own push off its stand has not
    /// moved it yet (<see cref="StandPresence.PushWaitsOnStand"/>, kept still under a controller hold) does not finish short: it is
    /// parked on its stand to others (<see cref="StandPresence.IsParkedOnStandForOthers"/>) though not in
    /// <see cref="StandPresence.IsStillOnStand"/>, and that alone vetoes the finish short.
    /// </summary>
    [Fact]
    public void Push_HeldWithinTwentyFeetOfItsEnd_ByAPushNotYetOffItsStand_DoesNotFinishShort()
    {
        if (StageHeld(withStandNeighbour: false, new AtParkingPhase()) is not { } staged)
        {
            return;
        }

        staged.Ground.Engine.World.RemoveAircraft(Blocker);
        AircraftState pushOff = SpawnResting(staged.Ground, Blocker, staged.BlockerPose, StandPushOff(staged.BlockerPose));
        pushOff.Ground.Hold = HoldDirective.HoldPosition;
        StagedRun run = staged with { Blocker = pushOff };
        Assert.IsType<PushbackPhase>(run.Blocker.Phases?.CurrentPhase);
        Assert.True(
            StandPresence.PushWaitsOnStand(run.Blocker),
            $"test setup: {Blocker}'s push is not waiting on its stand; {Describe(run.Blocker)}"
        );
        Assert.True(GroundConflictDetector.Rests(run.Blocker), $"test setup: {Blocker} does not rest; {Describe(run.Blocker)}");
        Assert.False(StandPresence.IsStillOnStand(run.Blocker), $"test setup: {Blocker} is still on its stand by IsStillOnStand");
        Assert.True(StandPresence.IsParkedOnStandForOthers(run.Blocker), $"test setup: {Blocker} is not parked on its stand to others");
        AssertHoldsWithoutFinishingShort(run);
        Assert.True(StandPresence.PushWaitsOnStand(run.Blocker), $"{Blocker}'s push moved it; {Describe(run.Blocker)}");
    }

    /// <summary>
    /// Runs a staged push to rest held for <see cref="Blocker"/> and watches it: the push holds with no hold for the blocker, no
    /// holding line and no finish short.
    /// </summary>
    private void AssertHoldsWithoutFinishingShort(StagedRun run)
    {
        AircraftState pusher = run.Pusher;
        SimulationEngine engine = run.Ground.Engine;
        int atRest = SfoGroundHarness.TickUntil(engine, () => HeldAtRestFor(pusher, Blocker), PushBudgetSeconds, eachSecond: null);
        Assert.True(atRest > 0, $"{Pusher} never came to rest held for {Blocker}; {Describe(pusher)}");
        Assert.Null(pusher.Ground.TowPushHold);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("holding its push for", StringComparison.Ordinal));
        int left = SfoGroundHarness.TickUntil(engine, () => pusher.Phases?.CurrentPhase is not PushbackPhase, HeldSeconds, eachSecond: null);
        output.WriteLine($"at rest at {atRest}, left at {left}: {Describe(pusher)}; warnings [{string.Join("; ", run.Warnings)}]");
        Assert.True(left == -1, $"{Pusher} left its push at t={left}s while {Blocker} is on its stand");
        Assert.True(pusher.Phases?.CurrentPhase is PushbackPhase);
        Assert.Null(pusher.Ground.TowPushHold);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("holding its push for", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Warnings, w => w.Contains("finished its push short", StringComparison.Ordinal));
    }

    /// <summary>A push off a stand at <paramref name="pose"/> that has not moved yet: 100 ft straight back, starting at the stand.</summary>
    private static PushbackPhase StandPushOff(PushbackPose pose) =>
        new()
        {
            Move = TugMove.Straight(PushbackLegKind.Push, 100.0),
            PlannedEnd = GeoMath.ProjectPoint(pose.Position, new TrueHeading(pose.NoseTrueDeg + 180.0), 100.0 / GeoMath.FeetPerNm),
            StartsAtStand = true,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };

    /// <summary>
    /// A stop at 0 for moving traffic vetoes the pass's offer: a push stopped both by an aircraft that finished its own push and
    /// by traffic free to keep moving (the lateral pushback yield) is not holding for that one aircraft, so the pass
    /// offers it nothing, whichever stop is noted first.
    /// </summary>
    [Fact]
    public void TrafficStop_VetoesTheOfferOfAFinishedPushStop()
    {
        if (StageHeld(withStandNeighbour: false, new HoldingAfterPushbackPhase()) is not { } run)
        {
            return;
        }

        run.Pusher.Ground.SpeedLimit = 0.0;
        GroundConflictDetector.NoteTugOutlineStop(run.Pusher, run.Blocker, 0.0);
        Assert.Equal(Blocker, GroundConflictDetector.TugFinishShortOffer(run.Pusher));
        GroundConflictDetector.NoteTugTrafficStop(run.Pusher, 0.0);
        Assert.Null(GroundConflictDetector.TugFinishShortOffer(run.Pusher));
        GroundConflictDetector.NoteTugOutlineStop(run.Pusher, run.Blocker, 0.0);
        Assert.Null(GroundConflictDetector.TugFinishShortOffer(run.Pusher));
    }

    /// <summary>
    /// A push then a pull-forward onto a spot (SFO F8, E75L, PUSH $7A, no other aircraft): the 20 ft finish-short limit is
    /// measured along the tow's remaining path, the rest of the current push and every move after it, the pull included. At the
    /// tick of the push leg nearest the pull's end in a straight line, the remaining path is the rest of the push and the pull
    /// as flown from there. (On this stand the push leg comes within 20 ft of the end only where the path left is under 20 ft
    /// too, so the test pins the sum of the remaining moves rather than a straight line under 20 ft with a path over it.) The
    /// planner and the runtime fly one grid, so the expectation is the planned tow's length on that grid less the distance
    /// flown so far (YAAT-4083).
    /// </summary>
    [Fact]
    public void PushThenPullToASpot_NearItsEnd_MeasuresTheRemainingPathOfEveryMoveLeft()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, Pusher, PullType, PullStand);
        aircraft.Ground.ParkingSpot = PullStand;
        var start = new PushbackPose(aircraft.Position, aircraft.TrueHeading.Degrees);
        CommandResult push = ground.Engine.SendCommand(Pusher, PullCommand);
        Assert.True(push.Success, push.Message);
        PushbackPhase[] moves = [.. aircraft.Phases!.Phases.OfType<PushbackPhase>()];
        string kinds = string.Join(", ", moves.Select(m => m.Kind));
        output.WriteLine($"{PullCommand} off {PullStand} ({PullType}): {kinds}");
        Assert.True((moves[0].Kind == PushbackLegKind.Push) && (moves[^1].Kind == PushbackLegKind.Pull), $"test setup: {kinds}");

        LatLon end = moves[^1].PlannedEnd;
        double towFt = PlannedTowFt(start, moves, aircraft.AircraftType);
        LatLon last = aircraft.Position;
        double flownFt = 0.0;
        double leastFt = double.PositiveInfinity;
        double remainingFt = double.NaN;
        double movesLeftFt = double.NaN;
        int pushed = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => aircraft.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull } or HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            _ =>
            {
                flownFt += FeetBetween(last, aircraft.Position);
                last = aircraft.Position;
                if (
                    (aircraft.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Push } move)
                    && (FeetBetween(aircraft.Position, end) < leastFt)
                )
                {
                    leastFt = FeetBetween(aircraft.Position, end);
                    remainingFt = move.TowRemainingFt(aircraft);
                    movesLeftFt = towFt - flownFt;
                }
            }
        );
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"push leg done at {pushed}: nearest {leastFt:F2} ft in a straight line; {remainingFt:F2} ft along the path, "
                    + $"the moves left {movesLeftFt:F2} ft"
            )
        );
        Assert.True(pushed > 0, $"the push leg did not end within {PushBudgetSeconds} s");
        Assert.True(leastFt < GroundConflictDetector.FinishShortWithinFt, $"test setup: the push leg came no nearer than {leastFt:F2} ft");
        Assert.Equal(movesLeftFt, remainingFt, 0.5);
    }

    /// <summary>
    /// The whole tow's length on the planner's grid (<see cref="TugMovePlanner.StepFt"/>) from <paramref name="start"/>, every
    /// move of <paramref name="moves"/> summed, feet: the path the runtime flies, grid point for grid point.
    /// </summary>
    private static double PlannedTowFt(PushbackPose start, PushbackPhase[] moves, string aircraftType)
    {
        TugSimulation planned = TugKinematics.Simulate(
            start,
            [.. moves.Select(m => m.Move)],
            AircraftFootprint.FromType(aircraftType),
            TugMovePlanner.StepFt
        );
        return planned.Moves.Sum(m => m.PathLengthFt);
    }

    /// <summary>
    /// The lateral pushback yield to moving traffic vetoes the offer, through a whole detector pass: a repositioning push at rest,
    /// stopped by the outline rule for an aircraft that finished its own push in its path, gets the holding line on its own; with
    /// a taxier also coming up its push line, which it yields to for want of lateral room, it gets neither line nor hold.
    /// </summary>
    [Fact]
    public void LateralYieldToTraffic_VetoesTheOffer_InADetectorPass()
    {
        (AircraftState alone, AircraftState aloneBeside) = StagePassPair();
        GroundConflictDetector.ApplySpeedLimits([alone, aloneBeside], null);
        output.WriteLine($"alone: {Describe(alone)}; warnings [{string.Join("; ", alone.PendingWarnings)}]");
        Assert.Equal(0.0, alone.Ground.SpeedLimit);
        Assert.Equal(PassBlocker, alone.Ground.AutoYieldTarget);
        Assert.Equal([PassHoldingLine], alone.PendingWarnings);

        (AircraftState pusher, AircraftState beside) = StagePassPair();
        AircraftState taxier = PassTaxier();
        GroundConflictDetector.ApplySpeedLimits([pusher, beside, taxier], null);
        output.WriteLine($"with traffic: {Describe(pusher)}; warnings [{string.Join("; ", pusher.PendingWarnings)}]");
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
        Assert.Empty(pusher.PendingWarnings);
        Assert.Null(pusher.Ground.TowPushHold);
    }

    /// <summary>
    /// A pass vetoed by traffic does not end a hold the push is still in: the push held for an aircraft that finished its own
    /// push gets the line, one pass also yields to a taxier, the next does not; the hold runs on and the line is not sent again.
    /// </summary>
    [Fact]
    public void VetoedPass_KeepsTheHold_TheLineIsNotSentAgain()
    {
        (AircraftState pusher, AircraftState beside) = StagePassPair();
        GroundConflictDetector.ApplySpeedLimits([pusher, beside], null);
        Assert.Equal([PassHoldingLine], pusher.PendingWarnings);

        GroundConflictDetector.ApplySpeedLimits([pusher, beside, PassTaxier()], null);
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
        Assert.Equal(PassBlocker, pusher.Ground.TowPushHold?.Blocker);

        GroundConflictDetector.ApplySpeedLimits([pusher, beside], null);
        output.WriteLine($"{Describe(pusher)}; warnings [{string.Join("; ", pusher.PendingWarnings)}]");
        Assert.Equal([PassHoldingLine], pusher.PendingWarnings);
    }

    /// <summary>
    /// A hold is the current tow's: a push held for an aircraft that finished its own push, with its line, is given a new tow from
    /// where it rests, as a re-plan installs one (a fresh phase list). The next pass starts a new hold on the new tow: it measures the
    /// new tow's remaining path, not the first tow's at the same pose, and the RPO gets the line for the new hold. (A PUSH sent to
    /// such a push plans a wait for the aircraft beside it, "holds short of", which no hold follows; so the new tow is installed here
    /// directly.)
    /// </summary>
    [Fact]
    public void NewTowAtTheSamePose_StartsANewHold_MeasuringTheNewTow()
    {
        (AircraftState pusher, AircraftState beside) = StagePassPair();
        GroundConflictDetector.ApplySpeedLimits([pusher, beside], null);
        PushbackPhase firstMove = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        Assert.Equal([PassHoldingLine], pusher.PendingWarnings);
        Assert.Equal(firstMove.TowRemainingFt(pusher), pusher.Ground.TowPushHold?.Remaining?.Ft ?? double.NaN, 0.5);

        AircraftState replanned = PassPusher(PassNewTowFt);
        replanned.Ground.TowPushHold = pusher.Ground.TowPushHold;
        replanned.PendingWarnings.AddRange(pusher.PendingWarnings);
        pusher = replanned;
        PushbackPhase newMove = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        GroundConflictDetector.ApplySpeedLimits([pusher, beside], null);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"first tow {firstMove.TowRemainingFt(pusher):F2} ft, new tow {newMove.TowRemainingFt(pusher):F2} ft, hold measured "
                    + $"{pusher.Ground.TowPushHold?.Remaining?.Ft:F2} ft; {Describe(pusher)}; warnings [{string.Join("; ", pusher.PendingWarnings)}]"
            )
        );
        Assert.Equal(0.0, pusher.Ground.SpeedLimit);
        Assert.Equal(newMove.TowRemainingFt(pusher), pusher.Ground.TowPushHold?.Remaining?.Ft ?? double.NaN, 0.5);
        Assert.Equal([PassHoldingLine, PassHoldingLine], pusher.PendingWarnings);
    }

    /// <summary>The new tow's straight push, feet: longer than the first, so its remaining path differs at the same pose.</summary>
    private const double PassNewTowFt = 300.0;

    /// <summary>
    /// A repositioning push (not the push-off a taxier gives way to) at rest 190 ft up an open apron from its fix point, held by
    /// the outline rule for an aircraft that finished its own push, tail to tail, in its push path.
    /// </summary>
    private static (AircraftState Pusher, AircraftState Beside) StagePassPair()
    {
        AircraftState pusher = PassPusher(TugMovePlanner.SimplePushbackFt(AircraftFootprint.FromType(PusherType)));
        var beside = new AircraftState
        {
            Callsign = PassBlocker,
            AircraftType = BlockerType,
            Position = GeoMath.ProjectPoint(pusher.Position, new TrueHeading(180), PassBesideBehindFt / GeoMath.FeetPerNm),
            TrueHeading = new TrueHeading(180),
            IsOnGround = true,
            Phases = new PhaseList(),
        };
        beside.Phases.Add(new HoldingAfterPushbackPhase());
        beside.Phases.Start(CommandDispatcher.BuildMinimalContext(beside, ActiveRunways.Empty));
        return (pusher, beside);
    }

    /// <summary>
    /// The repositioning push of <see cref="StagePassPair"/>, its straight tow <paramref name="towFt"/> long, started 200 ft up the
    /// apron from where it rests and placed there, as a tow that has come that far.
    /// </summary>
    private static AircraftState PassPusher(double towFt)
    {
        LatLon stand = GeoMath.ProjectPoint(PassOrigin, new TrueHeading(0), (PassPusherNorthFt + 200.0) / GeoMath.FeetPerNm);
        var pusher = new AircraftState
        {
            Callsign = PassPusherCallsign,
            AircraftType = PusherType,
            Position = stand,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            Ground = new AircraftGroundOps { PushbackTrueHeading = new TrueHeading(180) },
            Phases = new PhaseList(),
        };
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, towFt),
                PlannedEnd = GeoMath.ProjectPoint(stand, new TrueHeading(180), towFt / GeoMath.FeetPerNm),
                StartsAtStand = false,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty));
        pusher.Position = GeoMath.ProjectPoint(PassOrigin, new TrueHeading(0), PassPusherNorthFt / GeoMath.FeetPerNm);
        return pusher;
    }

    /// <summary>An E75L taxiing north at 8 kt up the push line, at the fix point, with no route.</summary>
    private static AircraftState PassTaxier() =>
        new()
        {
            Callsign = "ARR",
            AircraftType = "E75L",
            Position = PassOrigin,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            IndicatedAirspeed = 8,
        };

    private const string PassPusherCallsign = "PSH";

    private const string PassBlocker = "FIN";

    private const string PassHoldingLine = $"{PassPusherCallsign} holding its push for {PassBlocker}";

    private static readonly LatLon PassOrigin = new(37.620, -122.380);

    /// <summary>How far up the apron from the fix point the pusher rests, feet.</summary>
    private const double PassPusherNorthFt = 190.0;

    /// <summary>How far behind the pusher, centre to centre, the aircraft that finished its push rests, feet.</summary>
    private const double PassBesideBehindFt = 140.0;

    /// <summary>How long a hold whose taxi out is blocked is watched before and after the stand aircraft leaves, seconds.</summary>
    private const int BlockedWatchSeconds = 20;

    /// <summary>
    /// The real stand whose spot push plans pushes then a pull-forward onto the mark, its usual type, and the push: the push leg
    /// passes about 5 ft from where the pull ends.
    /// </summary>
    private const string PullStand = "F8";

    private const string PullType = "E75L";

    private const string PullCommand = "PUSH $7A";

    /// <summary>The staged run: the pusher in its push, the blocker holding after its own push beyond the push's end.</summary>
    private sealed record StagedRun(
        SfoGround Ground,
        AircraftState Pusher,
        AircraftState Blocker,
        List<string> Warnings,
        LatLon End,
        PushbackPose BlockerPose,
        double FloorFt
    );

    /// <summary>
    /// Pushes off gate 25 once with nothing else about to find where the push ends, then again in a fresh world, staging
    /// <see cref="Blocker"/> once the push is off its stand: tail to tail with the end pose, its outline
    /// <see cref="InsideTheFloorFt"/> inside the pair's floor of it. Null when the layout is missing.
    /// </summary>
    private StagedRun? StageHeld(bool withStandNeighbour, Phase blockerPhase)
    {
        if (PushedEnd(withStandNeighbour) is not (LatLon end, double noseDeg, LatLon firstPlannedEnd))
        {
            return null;
        }

        if (Spawn(withStandNeighbour) is not (SfoGround ground, AircraftState pusher))
        {
            return null;
        }

        List<string> warnings = [];
        ground.Engine.WarningEmitted += (from, text) =>
        {
            if (string.Equals(from, Pusher, StringComparison.Ordinal))
            {
                warnings.Add(text);
            }
        };
        LatLon start = pusher.Position;
        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        Assert.True(push.Success, push.Message);
        double planDriftFt = FeetBetween(LastPlannedEnd(pusher), firstPlannedEnd);
        Assert.True(
            planDriftFt < 0.1,
            string.Create(CultureInfo.InvariantCulture, $"test setup: the push planned an end {planDriftFt:F2} ft off the first run's planned end")
        );

        int off = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => FeetBetween(start, pusher.Position) >= StagedAfterFt,
            PushBudgetSeconds,
            eachSecond: null
        );
        Assert.True(
            (off > 0) && (pusher.Phases?.CurrentPhase is PushbackPhase),
            $"test setup: {Pusher} never came {StagedAfterFt} ft off its stand in its push"
        );

        var pusherFootprint = AircraftFootprint.FromType(PusherType);
        var blockerFootprint = AircraftFootprint.FromType(BlockerType);
        TugRowAnchor anchor = pusher.Ground.TowRowAnchor ?? throw new InvalidOperationException("test setup: the tow has no row anchor");
        var endPose = new PushbackPose(end, noseDeg);
        var tail = new TrueHeading(noseDeg + 180.0);
        PushbackPose BlockerAt(double d) => new(GeoMath.ProjectPoint(end, tail, d / GeoMath.FeetPerNm), tail.Degrees);
        double FloorAt(double d) => GroundOutlineSweep.TowStartFloorFt(anchor, pusherFootprint, BlockerAt(d), blockerFootprint);
        double ClearanceAt(double d) => GroundOutline.ClearanceBetween(endPose, pusherFootprint, false, BlockerAt(d), blockerFootprint);
        double d = FirstTryFt;
        for (int i = 0; i < 10; i++)
        {
            d += (FloorAt(d) - InsideTheFloorFt) - ClearanceAt(d);
        }

        double floorFt = FloorAt(d);
        double stagedFt = ClearanceAt(d);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{Blocker} staged {d:F2} ft beyond the end along {tail.Degrees:F1}: {stagedFt:F2} ft from the end pose, floor {floorFt:F2} ft"
            )
        );
        Assert.True(Math.Abs(stagedFt - (floorFt - InsideTheFloorFt)) < 0.1, "test setup: the blocker did not settle inside the floor");

        AircraftState blocker = SpawnResting(ground, Blocker, BlockerAt(d), blockerPhase);
        return new StagedRun(ground, pusher, blocker, warnings, end, BlockerAt(d), floorFt);
    }

    /// <summary>
    /// Where a bare PUSH off gate 25 ends with no blocker about, its nose there, and the end it planned (the pose it ends at
    /// lies within the move's completion tolerance of that); null when the layout is missing.
    /// </summary>
    private (LatLon End, double NoseDeg, LatLon PlannedEnd)? PushedEnd(bool withStandNeighbour)
    {
        if (Spawn(withStandNeighbour) is not (SfoGround ground, AircraftState pusher))
        {
            return null;
        }

        CommandResult push = ground.Engine.SendCommand(Pusher, "PUSH");
        Assert.True(push.Success, push.Message);
        LatLon plannedEnd = LastPlannedEnd(pusher);
        int done = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            eachSecond: null
        );
        Assert.True(done > 0, $"test setup: the unblocked push did not finish within {PushBudgetSeconds} s");
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"unblocked push ends at {pusher.Position.Lat:F7}/{pusher.Position.Lon:F7}, nose {pusher.TrueHeading.Degrees:F2}"
            )
        );
        return (pusher.Position, pusher.TrueHeading.Degrees, plannedEnd);
    }

    /// <summary>A fresh KOAK world with the pusher parked on gate 25 and, when asked, the stand neighbour across its push line.</summary>
    private (SfoGround Ground, AircraftState Pusher)? Spawn(bool withStandNeighbour)
    {
        if (BuildOak(output) is not { } ground)
        {
            return null;
        }

        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Pusher, PusherType, Stand);
        pusher.Ground.ParkingSpot = Stand;
        if (withStandNeighbour)
        {
            SpawnAcrossThePushLine(ground, pusher);
        }

        return (ground, pusher);
    }

    /// <summary>Whether the pusher is at rest in its push, held at 0, yielding to <paramref name="blocker"/>.</summary>
    private static bool HeldAtRestFor(AircraftState pusher, string blocker) =>
        (pusher.Phases?.CurrentPhase is PushbackPhase)
        && (pusher.GroundSpeed <= TugReleasePhase.AtRestKts)
        && (pusher.Ground.SpeedLimit is <= 0.0)
        && string.Equals(pusher.Ground.AutoYieldTarget, blocker, StringComparison.Ordinal);

    private static string Describe(AircraftState aircraft) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{aircraft.Callsign} {aircraft.Phases?.CurrentPhase?.Name} at {aircraft.GroundSpeed:F2} kt, limit {aircraft.Ground.SpeedLimit}, "
                + $"yielding to {aircraft.Ground.AutoYieldTarget ?? "nobody"}"
        );

    /// <summary>
    /// Runs the engine a physics sub-tick at a time until <paramref name="done"/> holds, runs <paramref name="onDone"/> there,
    /// mid-second, and finishes the second: false when it never holds within <paramref name="maxSeconds"/>.
    /// </summary>
    private static bool TickToSubTick(SimulationEngine engine, Func<bool> done, Action onDone, int maxSeconds)
    {
        double subDelta = 1.0 / SimulationEngine.PhysicsSubTickRate;
        for (int second = 1; second <= maxSeconds; second++)
        {
            engine.BeginSecond();
            engine.OpenSecond(engine.BareHost);
            engine.RunPrePhysics(engine.BareHost);
            bool met = false;
            for (int sub = 0; sub < SimulationEngine.PhysicsSubTickRate; sub++)
            {
                engine.RunPhysicsSubTick(subDelta, sub);
                if (!met && done())
                {
                    met = true;
                    onDone();
                }
            }

            engine.RunPostPhysics(engine.BareHost);
            engine.RunEndOfSecond(engine.BareHost);
            if (met)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Spawns <paramref name="callsign"/> resting in <see cref="HoldingAfterPushbackPhase"/> at <paramref name="pose"/>.</summary>
    private static AircraftState SpawnFinishedPush(SfoGround ground, string callsign, PushbackPose pose) =>
        SpawnResting(ground, callsign, pose, new HoldingAfterPushbackPhase());

    /// <summary>Spawns <paramref name="callsign"/> at rest in <paramref name="phase"/> at <paramref name="pose"/>.</summary>
    private static AircraftState SpawnResting(SfoGround ground, string callsign, PushbackPose pose, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = BlockerType,
            Position = pose.Position,
            TrueHeading = new TrueHeading(pose.NoseTrueDeg),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = ground.Layout.AirportId,
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        aircraft.Ground.Layout = ground.Layout;
        ground.Engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>
    /// Parks <see cref="StandNeighbour"/> crossways on <paramref name="pusher"/>'s push line, as
    /// <c>PushReadbackNotesTests.SpawnAcrossThePushLine</c> does: nose 90° off the push, at its stand.
    /// </summary>
    private static void SpawnAcrossThePushLine(SfoGround ground, AircraftState pusher)
    {
        double pushDeg = new TrueHeading(pusher.TrueHeading.Degrees + 180.0).Degrees;
        LatLon behind = GeoMath.ProjectPoint(pusher.Position, new TrueHeading(pushDeg), NeighbourBehindFt / GeoMath.FeetPerNm);
        var aircraft = new AircraftState
        {
            Callsign = StandNeighbour,
            AircraftType = PusherType,
            Position = GeoMath.ProjectPoint(behind, new TrueHeading(pushDeg + 90.0), NeighbourRightFt / GeoMath.FeetPerNm),
            TrueHeading = new TrueHeading(pushDeg + 90.0),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = ground.Layout.AirportId,
                Destination = "KLAX",
                FlightRules = "IFR",
                Altitude = PlannedAltitude.Ifr(30000),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        aircraft.Ground.Layout = ground.Layout;
        ground.Engine.World.AddAircraft(aircraft);
    }

    /// <summary>An engine over the committed KOAK layout, as <c>PushReadbackNotesTests</c> builds one.</summary>
    private static SfoGround? BuildOak(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-push-finish-short",
                ScenarioName = "OAK Push Finish Short",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        return new SfoGround(engine, layout);
    }

    /// <summary>The planned end of the last tug move installed on the aircraft.</summary>
    private static LatLon LastPlannedEnd(AircraftState aircraft) => ((PushbackPhase)aircraft.Phases!.Phases.Last(p => p is PushbackPhase)).PlannedEnd;

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
}

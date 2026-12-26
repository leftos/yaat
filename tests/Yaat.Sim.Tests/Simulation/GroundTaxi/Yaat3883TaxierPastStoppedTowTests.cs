using System.Globalization;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3883: a taxiing aircraft turning past a tug-moved aircraft that is at rest yields. KSFO, UAL462 on D2 is pulled to
/// spot 5A and UAL300, holding on A at node 1922, is given TAXI A. Against a tow stopped partway the taxier holds before its
/// turn, where its whole swept outline keeps the pair's wingtip floor, the tow finishes and the taxier then goes. Against a
/// tow already at rest at its spot that the turn cannot clear, the taxier holds before its turn and tells the controller once.
/// </summary>
public class Yaat3883TaxierPastStoppedTowTests(ITestOutputHelper output)
{
    private const string Tow = "UAL462";
    private const string Taxier = "UAL300";

    /// <summary>The wait-cycle line for the taxier held inside the pull's floor and the pull stopped for it, on the taxier.</summary>
    private const string CycleLine = $"{Taxier} and {Tow} are blocking each other ({Taxier} taxiing, {Tow} pulling): move one of them";

    /// <summary>D2 has no stand-type flights in the AeroAPI table; the owner ruled a B737 there.</summary>
    private const string TowType = "B737";

    private const string Stand = "D2";
    private const string Spot = "5A";

    /// <summary>The layout node the taxier holds at in the issue, and its true heading there.</summary>
    private const int TaxierNodeId = 1922;

    private const double TaxierHeadingDeg = 298.0;

    /// <summary>How far the pull must have taken the tow from its stand before the taxier is cleared, feet (the issue's 210 ft).</summary>
    private const double TaxiWhenPulledFt = 210.0;

    /// <summary>How far past the alley along A the taxier must get for the run to be over, feet.</summary>
    private const double PastAlleyFt = 300.0;

    /// <summary>The pair's wingtip floor, feet (AC 150/5300-13B Table 5-1 less the outline slack).</summary>
    private const double FloorFt = 24.5;

    /// <summary>A heading change past this, degrees, is the taxier's turn begun.</summary>
    private const double TurnStartDeg = 2.0;

    /// <summary>A ground speed under this, knots, is the taxier stopped.</summary>
    private const double StoppedKts = 0.1;

    /// <summary>The true heading the taxier faces at node 1922 when it already faces down A.</summary>
    private const double OnAHeadingDeg = 118.0;

    /// <summary>The stand pulled to spot 5A past alley node <see cref="AlleyNodeAheadOfPull"/>, and that node.</summary>
    private const string PullStand = "D4";

    private const int AlleyNodeAheadOfPull = 1250;

    /// <summary>Sim seconds the inside-the-floor case runs after TAXI A.</summary>
    private const int InsideFloorTicks = 240;

    /// <summary>The outline slack the floor is judged less (<c>GroundOutlineSweep.OutlineClearanceSlackFt</c>), feet.</summary>
    private const double OutlineSlackFt = 0.5;

    /// <summary>How far apart along the tow's remaining path its poses are read against the held taxier, feet.</summary>
    private const double PullSampleFt = 1.0;

    /// <summary>How far a push must have moved off its stand before the taxier is cleared, feet.</summary>
    private const double PushUnderWayFt = 30.0;

    /// <summary>Sim seconds before a run that should finish counts as hung; both finish in a few minutes.</summary>
    private const int HangTicks = 900;

    /// <summary>Sim seconds the at-spot case runs after TAXI A; the taxier never goes, so this ends the test, not a hang.</summary>
    private const int AtSpotTicks = 600;

    /// <summary>Sim seconds a taxier must hold for a tow before the controller's one-time notice.</summary>
    private const int HoldNoticeTicks = 60;

    /// <summary>Sim seconds the at-rest-with-no-end-spot case runs after TAXI A.</summary>
    private const int EndSpotlessTicks = 240;

    /// <summary>Sim seconds allowed for a hold to lapse and for the same tow to be held again.</summary>
    private const int ReHoldTicks = 30;

    /// <summary>Sim seconds watched after a re-hold for a notice the once-only latch must suppress.</summary>
    private const int ReholdNoticeTicks = 90;

    /// <summary>When the taxier is spawned relative to the push.</summary>
    public enum Staging
    {
        /// <summary>Right after the PUSH is accepted.</summary>
        AfterPushAccepted,

        /// <summary>Before the PUSH is given.</summary>
        BeforePush,
    }

    /// <summary>
    /// The rows where both finish: the tow stopped partway (E75L, both stagings), and the regression rows where the push waits on
    /// its stand for the taxier that appeared after it was accepted.
    /// </summary>
    public static TheoryData<string, Staging> FinishCases() =>
        new()
        {
            { "E75L", Staging.AfterPushAccepted },
            { "E75L", Staging.BeforePush },
            { "B738", Staging.AfterPushAccepted },
            { "B38M", Staging.AfterPushAccepted },
            { "A320", Staging.AfterPushAccepted },
            { "A21N", Staging.AfterPushAccepted },
        };

    /// <summary>The rows where the tow is at rest at 5A before the taxier reaches it, and the turn cannot clear it.</summary>
    public static TheoryData<string> AtSpotCases() => ["B738", "B38M", "A320", "A21N"];

    [Theory]
    [MemberData(nameof(FinishCases))]
    public void TaxierPastStoppedPull_KeepsTheFloorAndHoldsBeforeItsTurn(string taxierType, Staging staging)
    {
        if (Stage(taxierType, staging) is not { } run)
        {
            return;
        }

        LatLon start = run.Taxier.Position;
        int done = SfoGroundHarness.TickUntil(run.Ground.Engine, () => BothDone(run, start), HangTicks, run.Watch.Observe);
        output.WriteLine(run.Watch.Describe());
        Assert.True(done > 0, $"hung: the run did not finish within {HangTicks} ticks after TAXI A; {run.Watch.Describe()}");
        Assert.True(run.Watch.ClosestFt >= FloorFt, $"closest outline gap {run.Watch.ClosestFt:F1} ft < floor {FloorFt} ft; {run.Watch.Describe()}");
        Assert.True(
            run.Watch.StoppedMidTurnSecond is null,
            $"{Taxier} stopped mid-turn at t={run.Watch.StoppedMidTurnSecond}s; {run.Watch.Describe()}"
        );
    }

    [Theory]
    [MemberData(nameof(AtSpotCases))]
    public void TaxierPastTowAtSpot_HoldsBeforeItsTurnAndWarnsOnce(string taxierType)
    {
        if (Stage(taxierType, Staging.BeforePush) is not { } run)
        {
            return;
        }

        SfoGroundHarness.TickUntil(run.Ground.Engine, () => false, AtSpotTicks, run.Watch.Observe);
        output.WriteLine(run.Watch.Describe());
        Assert.True(run.Tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase, $"{Tow} is not resting at {Spot}; {run.Watch.Describe()}");
        Assert.True(run.Watch.ClosestFt >= FloorFt, $"closest outline gap {run.Watch.ClosestFt:F1} ft < floor {FloorFt} ft; {run.Watch.Describe()}");
        Assert.True(run.Watch.TurnSecond is null, $"{Taxier} began its turn at t={run.Watch.TurnSecond}s; {run.Watch.Describe()}");
        Assert.True(run.Taxier.GroundSpeed < StoppedKts, $"{Taxier} is not holding; {run.Watch.Describe()}");
        string expected = $"{Taxier} holding short of A, unable to pass traffic at spot {Spot}";
        Assert.Equal(1, run.Warnings.Count(w => string.Equals(w, expected, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A taxier at node 1922 already facing down A (true heading 118), so the pull onto 5A crosses its straight before any turn:
    /// it holds at the last clear point short of the tow's path, never creeps into the floor, and once the tow rests at 5A tells
    /// the controller once that it holds short of A (it stands on the taxilane it joins A from).
    /// </summary>
    [Fact]
    public void TaxierFacingDownAPastPullToSpot_HoldsOnItsStraightAndWarnsOnce()
    {
        if (
            Stage(new StageSpec(Staging.BeforePush, ("B738", SpawnTaxierOnA, "TAXI A"), (Stand, TowType, $"PUSH ${Spot}"), ReadyToTaxi))
            is not { } run
        )
        {
            return;
        }

        SfoGroundHarness.TickUntil(run.Ground.Engine, () => false, AtSpotTicks, run.Watch.Observe);
        output.WriteLine(run.Watch.Describe());
        Assert.True(run.Tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase, $"{Tow} is not resting at {Spot}; {run.Watch.Describe()}");
        Assert.True(run.Watch.ClosestFt >= FloorFt, $"closest outline gap {run.Watch.ClosestFt:F1} ft < floor {FloorFt} ft; {run.Watch.Describe()}");
        Assert.True(run.Watch.TurnSecond is null, $"{Taxier} turned at t={run.Watch.TurnSecond}s; {run.Watch.Describe()}");
        Assert.True(run.Taxier.GroundSpeed < StoppedKts, $"{Taxier} is not holding; {run.Watch.Describe()}");
        string expected = $"{Taxier} holding short of A, unable to pass traffic at spot {Spot}";
        Assert.Equal(1, run.Warnings.Count(w => string.Equals(w, expected, StringComparison.Ordinal)));
    }

    /// <summary>
    /// YAAT-4252: the taxier of <see cref="TaxierFacingDownAPastPullToSpot_HoldsOnItsStraightAndWarnsOnce"/>, once its hold
    /// for the pull has stopped it, stands clear of the tow's whole remaining pull: at every pose of the tow's remaining path,
    /// sampled every <see cref="PullSampleFt"/> along it, the tow's outline (tug ahead of its nose) keeps the pair's floor
    /// from the held taxier's, not only at the poses the tow's sweep thins its path to.
    /// </summary>
    [Fact]
    public void TaxierHeldForAPull_StandsClearOfTheWholeRemainingPull()
    {
        if (
            Stage(new StageSpec(Staging.BeforePush, ("B738", SpawnTaxierOnA, "TAXI A"), (Stand, TowType, $"PUSH ${Spot}"), ReadyToTaxi))
            is not { } run
        )
        {
            return;
        }

        (double closestFt, string at) = (double.MaxValue, "never held");
        SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => run.Tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            AtSpotTicks,
            second =>
            {
                run.Watch.Observe(second);
                if (!HeldForThePull(run) || (GroundConflictDetector.TowSweep(run.Tow) is not { } pull))
                {
                    return;
                }

                var taxierPose = new PushbackPose(run.Taxier.Position, run.Taxier.TrueHeading.Degrees);
                (double gapFt, double alongFt) = ClosestAlongThePull(pull, run.Tow, run.Taxier, taxierPose);
                if (gapFt < closestFt)
                {
                    (closestFt, at) = (gapFt, FormattableString.Invariant($"held at t={second}s, {alongFt:F1} ft along the remaining pull"));
                }
            }
        );
        output.WriteLine(FormattableString.Invariant($"closest {closestFt:F2} ft, {at}; {run.Watch.Describe()}"));
        Assert.True(closestFt < double.MaxValue, $"{Taxier} was never stopped holding for the pull; {run.Watch.Describe()}");
        Assert.True(
            closestFt >= FloorFt,
            FormattableString.Invariant($"the remaining pull comes {closestFt:F2} ft from the held taxier ({at}), under the {FloorFt} ft floor")
        );
    }

    /// <summary>Whether the taxier has stopped holding for the tow while the tow is still pulling.</summary>
    private static bool HeldForThePull(StagedRun run) =>
        (run.Tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull })
        && run.Taxier.Ground.TaxierHeldFor.Contains(Tow)
        && (run.Taxier.GroundSpeed < StoppedKts);

    /// <summary>
    /// The closest the tow's outline comes to the taxier's at <paramref name="taxierPose"/> over its remaining path, read every
    /// <see cref="PullSampleFt"/> between the path's own poses, and how far along it, feet.
    /// </summary>
    private static (double ClosestFt, double AtFt) ClosestAlongThePull(
        RemainingSweep pull,
        AircraftState tow,
        AircraftState taxier,
        PushbackPose taxierPose
    )
    {
        var towFootprint = AircraftFootprint.FromType(tow.AircraftType);
        var taxierFootprint = AircraftFootprint.FromType(taxier.AircraftType);
        (double closestFt, double atFt) = (double.MaxValue, 0.0);
        for (int i = 1; i < pull.Path.Count; i++)
        {
            ((PushbackPose from, double fromFt), (PushbackPose to, double toFt)) = (pull.Path[i - 1], pull.Path[i]);
            int steps = Math.Max(1, (int)Math.Ceiling((toFt - fromFt) / PullSampleFt));
            for (int step = 0; step <= steps; step++)
            {
                double fraction = (double)step / steps;
                var pose = new PushbackPose(
                    new LatLon(
                        from.Position.Lat + ((to.Position.Lat - from.Position.Lat) * fraction),
                        from.Position.Lon + ((to.Position.Lon - from.Position.Lon) * fraction)
                    ),
                    from.NoseTrueDeg + (GeoMath.SignedBearingDifference(from.NoseTrueDeg, to.NoseTrueDeg) * fraction)
                );
                double gapFt = GroundOutline.ClearanceBetween(pose, towFootprint, pull.TowedNoseFirst, taxierPose, taxierFootprint);
                if (gapFt < closestFt)
                {
                    (closestFt, atFt) = (gapFt, fromFt + ((toFt - fromFt) * fraction));
                }
            }
        }

        return (closestFt, atFt);
    }

    /// <summary>
    /// A taxier turning onto A past a push in progress off a D-alley stand (the stand's real most common type) keeps the floor:
    /// it holds before its turn while the push's remaining path would be fouled, the push finishes, and the taxier goes.
    /// </summary>
    [Theory]
    [InlineData("D1")]
    [InlineData("D4")]
    [InlineData("D5")]
    [InlineData("D6")]
    [InlineData("D7")]
    [InlineData("D8")]
    public void TaxierTurningPastPush_KeepsTheFloorAndHoldsBeforeItsTurn(string pushStand)
    {
        string pushType = RealStandTypes.MostCommon("KSFO", pushStand) ?? TowType;
        var spec = new StageSpec(
            Staging.BeforePush,
            ("B738", SpawnTaxier, "TAXI A"),
            (pushStand, pushType, "PUSH"),
            (g, t) => PushUnderWay(g, t, pushStand)
        );
        if (Stage(spec) is not { } run)
        {
            return;
        }

        LatLon start = run.Taxier.Position;
        int done = SfoGroundHarness.TickUntil(run.Ground.Engine, () => BothDone(run, start), HangTicks, run.Watch.Observe);
        output.WriteLine(run.Watch.Describe());
        Assert.True(done > 0, $"hung: the run did not finish within {HangTicks} ticks after TAXI A; {run.Watch.Describe()}");
        Assert.True(run.Watch.ClosestFt >= FloorFt, $"closest outline gap {run.Watch.ClosestFt:F1} ft < floor {FloorFt} ft; {run.Watch.Describe()}");
        Assert.True(
            run.Watch.StoppedMidTurnSecond is null,
            $"{Taxier} stopped mid-turn at t={run.Watch.StoppedMidTurnSecond}s; {run.Watch.Describe()}"
        );
    }

    /// <summary>
    /// A taxier already inside the floor of a pull's remaining path, cleared to taxi and marked as holding for that tow from the
    /// pass before (the second pass of a hold, staged by hand: D4's real type pulled toward spot 5A, a B738 at alley node
    /// <see cref="AlleyNodeAheadOfPull"/>): it stays held, and the tow keeps its own stop against it, so the tow never comes
    /// closer than it was when the taxier was cleared (less the outline slack) or the floor, whichever is less. Both standing, each
    /// stopped for the other, the RPO gets the wait-cycle line (<see cref="CycleLine"/>) at once and the taxier's notice after a minute.
    /// </summary>
    [Fact]
    public void TaxierInsideThePullsFloor_StaysHeld_AndTheTowKeepsItsStop()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        var warnings = new List<string>();
        ground.Engine.WarningEmitted += (callsign, warning) =>
        {
            if (string.Equals(callsign, Taxier, StringComparison.Ordinal))
            {
                warnings.Add(warning);
            }
        };
        string towType = RealStandTypes.MostCommon("KSFO", PullStand) ?? TowType;
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, towType, PullStand);
        tow.Ground.ParkingSpot = PullStand;
        CommandResult push = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        int underWay = SfoGroundHarness.TickUntil(ground.Engine, () => PullUnderWay(ground, tow), HangTicks, null);
        Assert.True(underWay > 0, $"hung: {Tow} never got {PushUnderWayFt:F0} ft into its pull within {HangTicks} ticks");

        GroundNode node = ground.Layout.Nodes.GetValueOrDefault(AlleyNodeAheadOfPull) ?? throw new InvalidOperationException("no alley node");
        AircraftState taxier = SfoGroundHarness.SpawnAt(
            ground,
            Taxier,
            "B738",
            (node, new TrueHeading(TaxierHeadingDeg)),
            new HoldingInPositionPhase()
        );
        LatLon spawn = taxier.Position;
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        MarkHeldFor(taxier, tow);
        double startFt = GroundOutline.ClearanceBetween(tow, aTowedNoseFirst: true, taxier);
        var watch = new Watch(tow, taxier, output);
        watch.Cleared();
        string expected = $"{Taxier} holding short of A, unable to pass traffic under tow off {PullStand}";
        int warningsBeforeNotice = -1;
        bool noticeAtNoticeSecond = false;
        int towDone = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => tow.Phases?.CurrentPhase is not PushbackPhase,
            InsideFloorTicks,
            second =>
            {
                watch.Observe(second);
                if (second == HoldNoticeTicks - 1)
                {
                    warningsBeforeNotice = warnings.Count;
                }

                if (second == HoldNoticeTicks + 1)
                {
                    noticeAtNoticeSecond = warnings.Count(w => string.Equals(w, expected, StringComparison.Ordinal)) == 1;
                }
            }
        );
        output.WriteLine($"started {startFt:F1} ft; {watch.Describe()}");
        Assert.True(towDone == -1, $"{Tow} ended its pull at t={towDone}s; both stay held until the controller acts; {watch.Describe()}");
        Assert.True(
            tow.Phases?.CurrentPhase is PushbackPhase,
            $"{Tow} is in {tow.Phases?.CurrentPhase?.GetType().Name ?? "no phase"}, not its pull; {watch.Describe()}"
        );
        Assert.True(tow.GroundSpeed < StoppedKts, $"{Tow} moving at {tow.GroundSpeed:F2} kt; {watch.Describe()}");
        Assert.True(taxier.GroundSpeed < StoppedKts, $"{Taxier} moving at {taxier.GroundSpeed:F2} kt; {watch.Describe()}");
        Assert.True(watch.TurnSecond is null, $"{Taxier} began its turn at t={watch.TurnSecond}s; {watch.Describe()}");
        double movedFt = GeoMath.DistanceNm(spawn, taxier.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt <= 1.0, $"{Taxier} moved {movedFt:F1} ft from its spawn; {watch.Describe()}");
        double leastFt = Math.Min(startFt - OutlineSlackFt, FloorFt);
        Assert.True(
            watch.ClosestFt >= leastFt,
            $"{Tow} came within {watch.ClosestFt:F1} ft of {Taxier} (started {startFt:F1} ft); {watch.Describe()}"
        );
        Assert.Equal(1, warningsBeforeNotice);
        Assert.True(noticeAtNoticeSecond, $"the notice was not present at second {HoldNoticeTicks + 1} of the hold; {watch.Describe()}");
        Assert.Equal([CycleLine, expected], warnings);
    }

    /// <summary>
    /// A tow resting at its spot at <see cref="Stand"/> whose end spot is not named holds a taxier cleared on A where its turn
    /// fouls the tow: no notice before a minute of hold, then one warning naming the stand the tow came from, never the at-spot
    /// wording.
    /// </summary>
    [Fact]
    public void TaxierPastTowAtRestWithNoEndSpot_HoldsAndWarnsOnceAfterAMinute()
    {
        if (StageRestingWithNoEndSpot() is not { } run)
        {
            return;
        }

        int heldSeconds = 0;
        int warningHeldSecond = -1;
        SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => false,
            EndSpotlessTicks,
            second =>
            {
                run.Watch.Observe(second);
                if (run.Taxier.GroundSpeed < StoppedKts)
                {
                    heldSeconds++;
                }

                if ((run.Warnings.Count > 0) && (warningHeldSecond < 0))
                {
                    warningHeldSecond = heldSeconds;
                }
            }
        );
        output.WriteLine(run.Watch.Describe());
        Assert.True(run.Tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase, $"{Tow} is no longer resting; {run.Watch.Describe()}");
        Assert.True(run.Taxier.Ground.TaxierHeldFor.Contains(Tow), $"{Taxier} is not held for {Tow}; {run.Watch.Describe()}");
        Assert.True(run.Taxier.GroundSpeed < StoppedKts, $"{Taxier} is not holding; {run.Watch.Describe()}");
        Assert.True(
            warningHeldSecond >= HoldNoticeTicks,
            $"{Taxier} warned after {warningHeldSecond} s held, before {HoldNoticeTicks}; {run.Watch.Describe()}"
        );
        string expected = $"{Taxier} holding short of A, unable to pass traffic under tow off {Stand}";
        Assert.Equal([expected], run.Warnings);
        Assert.DoesNotContain(run.Warnings, w => w.Contains("at spot", StringComparison.Ordinal));
    }

    /// <summary>
    /// A tow that does not start at a stand (a further tow from the alley after a bare PUSH off D2) records no origin stand, so
    /// its taxier's notice says "under tow" rather than naming D2.
    /// </summary>
    [Fact]
    public void TowNotStartingAtAStand_RecordsNoStand_AndWarnsUnderTow()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        var warnings = new List<string>();
        ground.Engine.WarningEmitted += (callsign, warning) =>
        {
            if (string.Equals(callsign, Taxier, StringComparison.Ordinal))
            {
                warnings.Add(warning);
            }
        };
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, TowType, Stand);
        tow.Ground.ParkingSpot = Stand;
        CommandResult barePush = ground.Engine.SendCommand(Tow, "PUSH");
        Assert.True(barePush.Success, barePush.Message);
        int bareRest = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (tow.GroundSpeed < StoppedKts),
            HangTicks,
            null
        );
        Assert.True(bareRest > 0, $"hung: {Tow} never came to rest after its bare PUSH within {HangTicks} ticks");
        Assert.Equal(Stand, tow.Ground.TowedFromStand);

        CommandResult pullPush = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(pullPush.Success, pullPush.Message);
        int spotRest = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (tow.GroundSpeed < StoppedKts),
            HangTicks,
            null
        );
        Assert.True(spotRest > 0, $"hung: {Tow} never came to rest at {Spot} from the alley within {HangTicks} ticks");
        Assert.Null(tow.Ground.TowedFromStand);
        tow.Ground.PushEndSpot = null;

        AircraftState taxier = SpawnTaxier(ground, "B738");
        var watch = new Watch(tow, taxier, output);
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        watch.Cleared();
        SfoGroundHarness.TickUntil(ground.Engine, () => false, EndSpotlessTicks, watch.Observe);
        output.WriteLine(watch.Describe());
        Assert.True(taxier.Ground.TaxierHeldFor.Contains(Tow), $"{Taxier} is not held for {Tow}; {watch.Describe()}");
        Assert.True(taxier.GroundSpeed < StoppedKts, $"{Taxier} is not holding; {watch.Describe()}");
        Assert.Equal([$"{Taxier} holding short of A, unable to pass traffic under tow"], warnings);
    }

    /// <summary>
    /// An aircraft pushed off D2 to D4 records D2, and a second tow off D4 records D4 in its place: the origin stand is the one
    /// each tow left, not the first tow's.
    /// </summary>
    [Fact]
    public void TwoTows_RecordTheStandEachTowCameFrom()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, TowType, Stand);
        tow.Ground.ParkingSpot = Stand;
        CommandResult firstPush = ground.Engine.SendCommand(Tow, $"PUSH @{PullStand}");
        Assert.True(firstPush.Success, firstPush.Message);
        int firstParked = SfoGroundHarness.TickUntil(ground.Engine, () => tow.Phases?.CurrentPhase is AtParkingPhase, HangTicks, null);
        Assert.True(firstParked > 0, $"hung: {Tow} never parked at {PullStand} within {HangTicks} ticks");
        Assert.Equal(Stand, tow.Ground.TowedFromStand);
        Assert.Equal(PullStand, tow.Ground.ParkingSpot);

        CommandResult secondPush = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(secondPush.Success, secondPush.Message);
        int secondRest = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (tow.GroundSpeed < StoppedKts),
            HangTicks,
            null
        );
        Assert.True(secondRest > 0, $"hung: {Tow} never came to rest at {Spot} within {HangTicks} ticks");
        Assert.Equal(PullStand, tow.Ground.TowedFromStand);
    }

    /// <summary>
    /// A PUSH redirect given while the tow is still rolling (a single-point PUSHM onto another spot) is the same physical tow:
    /// it keeps the stand the first tow came from.
    /// </summary>
    [Fact]
    public void RedirectPushWhileRolling_KeepsTheFirstStand()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, TowType, Stand);
        tow.Ground.ParkingSpot = Stand;
        CommandResult push = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        int rolling = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (tow.GroundSpeed > GroundConflictDetector.TaxierRollingKts),
            HangTicks,
            null
        );
        Assert.True(rolling > 0, $"hung: {Tow} was not rolling within {HangTicks} ticks");
        Assert.Equal(Stand, tow.Ground.TowedFromStand);

        CommandResult redirect = ground.Engine.SendCommand(Tow, "PUSHM $5B");
        Assert.True(redirect.Success, redirect.Message);
        int rollingOn = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is PushbackPhase { HasMoved: true }) && (tow.GroundSpeed > GroundConflictDetector.TaxierRollingKts),
            HangTicks,
            null
        );
        Assert.True(rollingOn > 0, $"hung: {Tow} did not roll on after the redirect within {HangTicks} ticks");
        Assert.Equal(Stand, tow.Ground.TowedFromStand);
    }

    /// <summary>
    /// A taxier's hold lapses for a pass (a HOLD directive at rest classifies both aircraft stationary, so the rule does not bind
    /// it), then RES releases it and the rule holds it for the same tow again: the timer restarts, but the once-only latch keeps
    /// the tow while its tow is still under way, so the controller is still told just once.
    /// </summary>
    [Fact]
    public void TaxierHoldLapse_ThenReHold_StillWarnsOnce()
    {
        if (StageRestingWithNoEndSpot() is not { } run)
        {
            return;
        }

        int noticed = SfoGroundHarness.TickUntil(run.Ground.Engine, () => run.Warnings.Count > 0, EndSpotlessTicks, null);
        Assert.True(noticed > 0, $"no notice within {EndSpotlessTicks} ticks after TAXI A");
        string expected = $"{Taxier} holding short of A, unable to pass traffic under tow off {Stand}";
        Assert.Equal([expected], run.Warnings);

        CommandResult hold = run.Ground.Engine.SendCommand(Taxier, "HOLD");
        Assert.True(hold.Success, hold.Message);
        int lapsed = SfoGroundHarness.TickUntil(run.Ground.Engine, () => run.Taxier.Ground.TaxierHeldFor.Count == 0, ReHoldTicks, null);
        Assert.True(lapsed > 0, $"hung: {Taxier}'s hold never lapsed within {ReHoldTicks} ticks");
        Assert.Equal(0.0, run.Taxier.Ground.TowHoldElapsedSeconds);

        CommandResult resume = run.Ground.Engine.SendCommand(Taxier, "RES");
        Assert.True(resume.Success, resume.Message);
        int reheld = SfoGroundHarness.TickUntil(run.Ground.Engine, () => run.Taxier.Ground.TaxierHeldFor.Contains(Tow), ReHoldTicks, null);
        Assert.True(reheld > 0, $"hung: {Taxier} was not held again for {Tow} within {ReHoldTicks} ticks");

        SfoGroundHarness.TickUntil(run.Ground.Engine, () => false, ReholdNoticeTicks, null);
        Assert.Equal([expected], run.Warnings);
    }

    /// <summary>
    /// A taxier held a minute or more for tow A then held at 0 for tow B (A removed and B resting at the same spot 5A between
    /// ticks) gets B's notice only after a minute of holding for B: the elapsed minute from A never carries over to B.
    /// </summary>
    [Fact]
    public void TaxierSwitchToAnotherHeldTow_StartsAFullMinuteForTheNewTowsNotice()
    {
        const string TowB = "UAL463";
        if (StageRestingWithNoEndSpot() is not { } run)
        {
            return;
        }

        int noticedA = SfoGroundHarness.TickUntil(run.Ground.Engine, () => run.Warnings.Count > 0, EndSpotlessTicks, null);
        Assert.True(noticedA > 0, $"no notice for {Tow} within {EndSpotlessTicks} ticks");
        string expectedA = $"{Taxier} holding short of A, unable to pass traffic under tow off {Stand}";
        Assert.Equal([expectedA], run.Warnings);

        LatLon restPosition = run.Tow.Position;
        TrueHeading restHeading = run.Tow.TrueHeading;
        run.Ground.Engine.World.RemoveAircraft(Tow);
        AircraftState towB = SpawnRestingAt(run.Ground, TowB, restPosition, restHeading);
        Assert.Null(towB.Ground.PushEndSpot);
        Assert.Null(towB.Ground.TowedFromStand);

        SfoGroundHarness.TickUntil(run.Ground.Engine, () => false, 1, null);
        Assert.True(run.Taxier.Ground.TaxierHeldFor.Contains(TowB), $"{Taxier} is not held for {TowB}");
        Assert.Equal([expectedA], run.Warnings);

        string expectedB = $"{Taxier} holding short of A, unable to pass traffic under tow";
        int heldSecondsForB = 0;
        int warningHeldSecond = -1;
        SfoGroundHarness.TickUntil(
            run.Ground.Engine,
            () => false,
            HoldNoticeTicks + 10,
            _ =>
            {
                if (run.Taxier.GroundSpeed < StoppedKts)
                {
                    heldSecondsForB++;
                }

                if ((run.Warnings.Count > 1) && (warningHeldSecond < 0))
                {
                    warningHeldSecond = heldSecondsForB;
                }
            }
        );
        Assert.True(warningHeldSecond >= HoldNoticeTicks, $"{TowB}'s notice came after {warningHeldSecond} s held for it, before {HoldNoticeTicks}");
        Assert.Equal([expectedA, expectedB], run.Warnings);
    }

    /// <summary>
    /// The taxier's hold timer and the stand its tow came from round-trip through a snapshot, and an AircraftGroundOps with
    /// neither writes no field for them.
    /// </summary>
    [Fact]
    public void AircraftGroundOps_TowHoldElapsedSecondsAndTowedFromStand_RoundTrip()
    {
        var held = new AircraftGroundOps { TowHoldElapsedSeconds = 42.5, TowedFromStand = PullStand };
        AircraftGroundOpsDto dto = held.ToSnapshot();
        Assert.Equal(42.5, dto.TowHoldElapsedSeconds);
        Assert.Equal(PullStand, dto.TowedFromStand);

        var restored = AircraftGroundOps.FromSnapshot(dto, layout: null);
        Assert.Equal(42.5, restored.TowHoldElapsedSeconds);
        Assert.Equal(PullStand, restored.TowedFromStand);

        string empty = System.Text.Json.JsonSerializer.Serialize(new AircraftGroundOps().ToSnapshot());
        Assert.DoesNotContain(nameof(AircraftGroundOpsDto.TowHoldElapsedSeconds), empty, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(AircraftGroundOpsDto.TowedFromStand), empty, StringComparison.Ordinal);
    }

    /// <summary>Marks the taxier as holding for the tow in the pass before, as this rule's own hold leaves it.</summary>
    private static void MarkHeldFor(AircraftState taxier, AircraftState tow) => taxier.Ground.SetTaxierHeldFor([tow.Callsign]);

    /// <summary>Spawns <paramref name="callsign"/> resting in <see cref="HoldingAfterPushbackPhase"/> at the given pose.</summary>
    private static AircraftState SpawnRestingAt(SfoGround ground, string callsign, LatLon position, TrueHeading heading)
    {
        var aircraft = new AircraftState
        {
            Callsign = callsign,
            AircraftType = TowType,
            Position = position,
            TrueHeading = heading,
            Altitude = 0,
            IndicatedAirspeed = 0,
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
        aircraft.Phases.Add(new HoldingAfterPushbackPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        aircraft.Ground.Layout = ground.Layout;
        ground.Engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>
    /// Stages the at-spot tow at <see cref="Stand"/> resting at <see cref="Spot"/> with no end spot named (<c>PushEndSpot</c>
    /// cleared before the taxier is cleared), then spawns the taxier at node 1922 and gives it TAXI A; null when navdata is
    /// missing.
    /// </summary>
    private StagedRun? StageRestingWithNoEndSpot()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        var warnings = new List<string>();
        ground.Engine.WarningEmitted += (callsign, warning) =>
        {
            if (string.Equals(callsign, Taxier, StringComparison.Ordinal))
            {
                warnings.Add(warning);
            }
        };
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, TowType, Stand);
        tow.Ground.ParkingSpot = Stand;
        CommandResult push = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        int resting = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (tow.GroundSpeed < StoppedKts),
            HangTicks,
            null
        );
        Assert.True(resting > 0, $"hung: {Tow} never came to rest at {Spot} within {HangTicks} ticks");
        tow.Ground.PushEndSpot = null;

        AircraftState taxier = SpawnTaxier(ground, "B738");
        var watch = new Watch(tow, taxier, output);
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        watch.Cleared();
        return new StagedRun(ground, tow, taxier, watch, warnings);
    }

    /// <summary>The pull has left its stand and moved <see cref="PushUnderWayFt"/>.</summary>
    private static bool PullUnderWay(SfoGround ground, AircraftState tow) =>
        (tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull })
        && ((GeoMath.DistanceNm(tow.Position, StandNode(ground, PullStand).Position) * GeoMath.FeetPerNm) >= PushUnderWayFt);

    /// <summary>One staged run: the two aircraft, the watch over them and the warnings the taxier gave.</summary>
    private sealed record StagedRun(SfoGround Ground, AircraftState Tow, AircraftState Taxier, Watch Watch, List<string> Warnings);

    /// <summary>
    /// Stages the case and gives TAXI A once the pull is far enough from the stand, or once the push waits on its stand for the
    /// taxier (the push holds on the stand for an aircraft that appeared after it was accepted); null when navdata is missing.
    /// </summary>
    private StagedRun? Stage(string taxierType, Staging staging) =>
        Stage(new StageSpec(staging, (taxierType, SpawnTaxier, "TAXI A"), (Stand, TowType, $"PUSH ${Spot}"), ReadyToTaxi));

    /// <summary>
    /// What a run stages: when the taxier is spawned, its type, spawn and taxi clearance, the tow's stand, type and command, and
    /// when the taxi clearance is given.
    /// </summary>
    private sealed record StageSpec(
        Staging Staging,
        (string Type, Func<SfoGround, string, AircraftState> Spawn, string Taxi) Taxier,
        (string Stand, string Type, string Command) Tow,
        Func<SfoGround, AircraftState, bool> Ready
    );

    private StagedRun? Stage(StageSpec spec)
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        var warnings = new List<string>();
        ground.Engine.WarningEmitted += (callsign, warning) =>
        {
            if (string.Equals(callsign, Taxier, StringComparison.Ordinal))
            {
                warnings.Add(warning);
            }
        };
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, spec.Tow.Type, spec.Tow.Stand);
        tow.Ground.ParkingSpot = spec.Tow.Stand;
        AircraftState? taxier = (spec.Staging == Staging.BeforePush) ? spec.Taxier.Spawn(ground, spec.Taxier.Type) : null;
        CommandResult push = ground.Engine.SendCommand(Tow, spec.Tow.Command);
        output.WriteLine($"{Tow} {spec.Tow.Command}: {push.Success} \"{push.Message}\"");
        Assert.True(push.Success, push.Message);
        taxier ??= spec.Taxier.Spawn(ground, spec.Taxier.Type);

        var watch = new Watch(tow, taxier, output);
        int ready = SfoGroundHarness.TickUntil(ground.Engine, () => spec.Ready(ground, tow), HangTicks, watch.Observe);
        Assert.True(ready > 0, $"hung: {Tow} neither got {TaxiWhenPulledFt:F0} ft into its pull nor waited on its stand within {HangTicks} ticks");
        CommandResult taxi = ground.Engine.SendCommand(Taxier, spec.Taxier.Taxi);
        Assert.True(taxi.Success, taxi.Message);
        watch.Cleared();
        return new StagedRun(ground, tow, taxier, watch, warnings);
    }

    private static AircraftState SpawnTaxier(SfoGround ground, string type)
    {
        GroundNode node =
            ground.Layout.Nodes.GetValueOrDefault(TaxierNodeId) ?? throw new InvalidOperationException($"SFO layout has no node {TaxierNodeId}");
        return SfoGroundHarness.SpawnAt(ground, Taxier, type, (node, new TrueHeading(TaxierHeadingDeg)), new HoldingInPositionPhase());
    }

    /// <summary>Spawns the taxier at node 1922 facing down A (<see cref="OnAHeadingDeg"/>), in <see cref="HoldingInPositionPhase"/>.</summary>
    private static AircraftState SpawnTaxierOnA(SfoGround ground, string type)
    {
        GroundNode node =
            ground.Layout.Nodes.GetValueOrDefault(TaxierNodeId) ?? throw new InvalidOperationException($"SFO layout has no node {TaxierNodeId}");
        return SfoGroundHarness.SpawnAt(ground, Taxier, type, (node, new TrueHeading(OnAHeadingDeg)), new HoldingInPositionPhase());
    }

    /// <summary>The push has left its stand and moved <see cref="PushUnderWayFt"/>, or waits on its stand for the taxier.</summary>
    private static bool PushUnderWay(SfoGround ground, AircraftState tow, string stand) =>
        StandPresence.PushWaitsOnStand(tow)
        || (
            (tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Push })
            && ((GeoMath.DistanceNm(tow.Position, StandNode(ground, stand).Position) * GeoMath.FeetPerNm) >= PushUnderWayFt)
        );

    private static bool ReadyToTaxi(SfoGround ground, AircraftState tow) =>
        StandPresence.PushWaitsOnStand(tow)
        || (
            (tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull })
            && ((GeoMath.DistanceNm(tow.Position, StandNode(ground).Position) * GeoMath.FeetPerNm) >= TaxiWhenPulledFt)
        );

    private static GroundNode StandNode(SfoGround ground, string stand = Stand) =>
        ground.Layout.FindParkingByName(stand) ?? throw new InvalidOperationException($"SFO layout has no stand {stand}");

    private static bool BothDone(StagedRun run, LatLon start)
    {
        bool towReleased = run.Tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase;
        GroundNode spot = run.Ground.Layout.FindSpotNodeByName(Spot) ?? throw new InvalidOperationException($"SFO layout has no spot {Spot}");
        double startPastFt = GeoMath.DistanceNm(start, spot.Position) * GeoMath.FeetPerNm;
        double nowFt = GeoMath.DistanceNm(run.Taxier.Position, spot.Position) * GeoMath.FeetPerNm;
        bool onA = SfoGroundHarness.DistanceToTaxiwayFt(run.Ground.Layout, "A", run.Taxier.Position) < 30.0;
        return towReleased && onA && (nowFt >= (startPastFt + PastAlleyFt));
    }

    /// <summary>What the pair did, second by second: the closest outline gap and whether the taxier stopped once its turn began.</summary>
    private sealed class Watch(AircraftState tow, AircraftState taxier, ITestOutputHelper output)
    {
        /// <summary>How many seconds after TAXI A the per-second trace covers.</summary>
        private const int TraceSeconds = 240;

        private double? _clearedHeadingDeg;
        private int _seconds;
        private int _clearedSecond;
        private string _atClosest = "";

        internal double ClosestFt { get; private set; } = double.MaxValue;

        internal int? TurnSecond { get; private set; }

        internal int? StoppedMidTurnSecond { get; private set; }

        internal void Cleared()
        {
            _clearedHeadingDeg = taxier.TrueHeading.Degrees;
            _clearedSecond = _seconds;
        }

        internal void Observe(int _)
        {
            _seconds++;
            bool pulled = tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull };
            double gapFt = GroundOutline.ClearanceBetween(tow, pulled, taxier);
            string now = string.Create(
                CultureInfo.InvariantCulture,
                $"t={_seconds} {Tow} {tow.Phases?.CurrentPhase?.Name} gs={tow.GroundSpeed:F1}, {Taxier} gs={taxier.GroundSpeed:F1} "
                    + $"hdg={taxier.TrueHeading.Degrees:F0} gap={gapFt:F1}"
            );
            if (gapFt < ClosestFt)
            {
                ClosestFt = gapFt;
                _atClosest = now;
            }

            if (_clearedHeadingDeg is not { } heading)
            {
                return;
            }

            if ((_seconds - _clearedSecond) <= TraceSeconds)
            {
                output.WriteLine(now);
            }

            double turnedDeg = Math.Abs(GeoMath.SignedBearingDifference(heading, taxier.TrueHeading.Degrees));
            TurnSecond ??= (turnedDeg > TurnStartDeg) ? _seconds : null;
            if ((TurnSecond is not null) && (taxier.GroundSpeed < StoppedKts))
            {
                StoppedMidTurnSecond ??= _seconds;
            }
        }

        internal string Describe() =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"closest {ClosestFt:F1} ft ({_atClosest}), cleared t={_clearedSecond}, "
                    + $"turn began t={TurnSecond?.ToString(CultureInfo.InvariantCulture) ?? "never"}, "
                    + $"{Tow} {tow.Phases?.CurrentPhase?.Name} gs={tow.GroundSpeed:F1}, {Taxier} {taxier.Phases?.CurrentPhase?.Name} "
                    + $"gs={taxier.GroundSpeed:F1} hdg={taxier.TrueHeading.Degrees:F0}"
            );
    }
}

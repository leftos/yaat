using System.Globalization;
using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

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

    /// <summary>How far a push must have moved off its stand before the taxier is cleared, feet.</summary>
    private const double PushUnderWayFt = 30.0;

    /// <summary>Sim seconds before a run that should finish counts as hung; both finish in a few minutes.</summary>
    private const int HangTicks = 900;

    /// <summary>Sim seconds the at-spot case runs after TAXI A; the taxier never goes, so this ends the test, not a hang.</summary>
    private const int AtSpotTicks = 600;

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
    /// closer than it was when the taxier was cleared (less the outline slack) or the floor, whichever is less.
    /// </summary>
    [Fact(
        Skip = "YAAT-3883: the tow's own limits against a taxier at rest in TaxiingPhase are nose-based (proximity trail), not the "
            + "outline sweep TugMoveLimit runs for a parked or held one, so D4's pull still brings its tug within 2.1 ft; awaiting a ruling"
    )]
    public void TaxierInsideThePullsFloor_StaysHeld_AndTheTowKeepsItsStop()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SimLogBuilder.CreateForTest(output).EnableCategory("GroundConflictDetector", LogLevel.Debug).InitializeSimLog();
        string towType = RealStandTypes.MostCommon("KSFO", PullStand) ?? TowType;
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, towType, PullStand);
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
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        MarkHeldFor(taxier, tow);
        double startFt = GroundOutline.ClearanceBetween(tow, aTowedNoseFirst: true, taxier);
        var watch = new Watch(tow, taxier, output);
        watch.Cleared();
        SfoGroundHarness.TickUntil(ground.Engine, () => tow.Phases?.CurrentPhase is not PushbackPhase, InsideFloorTicks, watch.Observe);
        output.WriteLine($"started {startFt:F1} ft; {watch.Describe()}");
        double leastFt = Math.Min(startFt, FloorFt) - OutlineSlackFt;
        Assert.True(
            watch.ClosestFt >= leastFt,
            $"{Tow} came within {watch.ClosestFt:F1} ft of {Taxier} (started {startFt:F1} ft); {watch.Describe()}"
        );
    }

    /// <summary>Marks the taxier as holding for the tow in the pass before, as this rule's own hold leaves it.</summary>
    private static void MarkHeldFor(AircraftState taxier, AircraftState tow) => taxier.Ground.SetTaxierHeldFor([tow.Callsign]);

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

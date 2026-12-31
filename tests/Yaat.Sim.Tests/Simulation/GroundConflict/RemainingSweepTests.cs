using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// YAAT-3936: each adapter that builds an aircraft's <see cref="RemainingSweep"/> for the ground conflict detector hands out the
/// samples its source did before the type existed, on the real SFO layout: a tug move's remaining run, a tow's poses (its live
/// pose, its remaining path thinned to 10 ft and its end pose), the one pose of a tow resting where it ended, a taxier's path
/// ahead (its pose, the rest of its slow turn, its route out to the 800 ft horizon), a turn about's reversal arc, the
/// traces of a push waiting on its stand, and the poses of the turn a taxi waiting on its stand starts with. A pass with no
/// consumer of a tow's path never moves its snapshotted path anchors.
/// </summary>
public partial class RemainingSweepTests(ITestOutputHelper output)
{
    private const string Tow = "UAL462";
    private const string Taxier = "UAL300";

    /// <summary>The stand pulled to spot <see cref="Spot"/> (YAAT-3883's pull), and the type parked there when the table has none.</summary>
    private const string PullStand = "D4";

    private const string Spot = "5A";
    private const string FallbackType = "B737";

    /// <summary>The layout node the taxier is spawned at, and its true heading there (YAAT-3883's taxier, turning onto A).</summary>
    private const int TaxierNodeId = 1922;

    private const double TaxierHeadingDeg = 298.0;

    /// <summary>How far the pull must have taken the tow from its stand, feet, for it to be under way.</summary>
    private const double PullUnderWayFt = 30.0;

    /// <summary>The tow's poses are its remaining path sampled every this many feet, feet.</summary>
    private const double TowPoseStepFt = 10.0;

    /// <summary>The taxier's route is sampled no more than this far apart along it, feet.</summary>
    private const double TaxierStepFt = 5.0;

    /// <summary>How far ahead the taxier's route is swept: no route segment starts past it, feet.</summary>
    private const double LookAheadFt = 800.0;

    /// <summary>A slow turn is sampled no more than this far apart, degrees.</summary>
    private const double TurnSampleDeg = 5.0;

    /// <summary>A margin over one route segment for the path's end past the horizon (a fillet's length against its edge's), feet.</summary>
    private const double SegmentMarginFt = 50.0;

    /// <summary>How far the tow is moved by hand before the pass, past the 2 ft its path is re-simulated after, feet.</summary>
    private const double NudgeFt = 5.0;

    /// <summary>How close to the route's last node a path that stops short of the horizon must end, feet.</summary>
    private const double RouteEndToleranceFt = 1.0;

    private const double StoppedKts = 0.1;
    private const int HangTicks = 900;
    private const int TurnTicks = 120;
    private const int PushBudgetTicks = 600;

    /// <summary>The KOAK turn about: a piston, which a turn about on a taxiway does not refuse, 35% along the C edge.</summary>
    private const string KoakId = "OAK";

    private const string KoakCallsign = "N346G";
    private const string KoakType = "C172";
    private const double KoakAlongFraction = 0.35;

    private const int KoakTurnAboutTicks = 60;

    /// <summary>PushWaitsOnStandTests' third aircraft, forced off D4 and turning about past the aircraft held in the D alley.</summary>
    private const string ThirdCallsign = "UAL301";

    /// <summary>How long D2's pull waits on its stand before D4's forced push, seconds (PushWaitsOnStandTests' wait).</summary>
    private const int WaitOnStandTicks = 30;

    /// <summary>How far a turn-about sweep's slow-turn sample may turn from the nose flown at its distance along, degrees.</summary>
    private const double FlownNoseToleranceDeg = 1.0;

    /// <summary>How close to a slow turn's own speed the live aircraft rolls to count as playing it unbraked, knots.</summary>
    private const double TurnSpeedToleranceKts = 0.05;

    /// <summary>How close a turn-about sweep comes to a slow turn's exit point, feet.</summary>
    private const double ExitToleranceFt = 1.0;

    /// <summary>How close a turn-about sweep's nose comes to a slow turn's exit heading, and to its sweep, degrees.</summary>
    private const double ExitToleranceDeg = 1.0;

    /// <summary>How close a turn-about sweep's completion sample lies to the live aircraft's flown pose at its distance along, feet.</summary>
    private const double CompletionToleranceFt = 0.5;

    /// <summary>The rolling KOAK case: where along the C edge it starts, the clearance ahead it rolls on, the speed it reaches, knots.</summary>
    private const double KoakRollingFraction = 0.85;

    private const string KoakAheadCommand = "TAXI C H";
    private const double KoakRollingKts = 10.0;
    private const int KoakRollUpTicks = 120;

    [Fact]
    public void TugMoveSweep_IsTheTugsRemainingRun()
    {
        if (StagePullUnderWay() is not { } run)
        {
            return;
        }

        RemainingSweep sweep = GroundConflictDetector.TugMoveRemainingSweep(run.Tow, run.Push);
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> expected = run.Push.RemainingPath(run.Tow, PushbackPhase.RunContinuation(run.Tow));
        Assert.Equal<(PushbackPose Pose, double AlongFt)>(expected, sweep.Path);
        Assert.True(sweep.TowedNoseFirst, "a pull's tug leads its nose");
        Assert.Equal(expected[^1].AlongFt, sweep.RemainingFt);
        Assert.Equal(SweepKind.TugMove, sweep.Kind);
    }

    [Fact]
    public void TowSweep_IsItsLivePose_ItsRemainingPathThinnedTo10Ft_AndItsEndPose()
    {
        if (StagePullUnderWay() is not { } run)
        {
            return;
        }

        RemainingSweep sweep = GroundConflictDetector.TowSweep(run.Tow) ?? throw new InvalidOperationException($"{Tow} has no tow sweep");
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> remaining = run.Push.RemainingPath(run.Tow, PushbackPhase.RunContinuation(run.Tow));
        List<PushbackPose> expected = [new PushbackPose(run.Tow.Position, run.Tow.TrueHeading.Degrees)];
        double nextFt = TowPoseStepFt;
        foreach ((PushbackPose pose, double alongFt) in remaining)
        {
            if (alongFt >= nextFt)
            {
                expected.Add(pose);
                nextFt = alongFt + TowPoseStepFt;
            }
        }

        expected.Add(remaining[^1].Pose);
        output.WriteLine($"{remaining.Count} path samples over {remaining[^1].AlongFt:F1} ft, {expected.Count} tow poses");
        Assert.True(expected.Count > 2, $"{Tow} has no path left to thin");
        Assert.Equal<PushbackPose>(expected, sweep.Poses);
        Assert.Equal<(PushbackPose Pose, double AlongFt)>(remaining, sweep.Path);
        Assert.True(sweep.TowedNoseFirst, "a pull's tug leads its nose");
        Assert.Equal(remaining[^1].AlongFt, sweep.RemainingFt);
        Assert.Equal(SweepKind.Tow, sweep.Kind);
    }

    [Fact]
    public void TowSweep_OfATowRestingWhereItEnded_IsItsOnePose()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState tow = SpawnPull(ground);
        int resting = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (tow.GroundSpeed < StoppedKts) && !(tow.Targets.TargetSpeed > 0),
            HangTicks,
            null
        );
        Assert.True(resting > 0, $"hung: {Tow} never came to rest at {Spot} within {HangTicks} ticks");

        RemainingSweep sweep = GroundConflictDetector.TowSweep(tow) ?? throw new InvalidOperationException($"{Tow} at rest has no tow sweep");
        Assert.Equal(new PushbackPose(tow.Position, tow.TrueHeading.Degrees), Assert.Single(sweep.Poses));
        Assert.Empty(sweep.Path);
        Assert.False(sweep.TowedNoseFirst, "a resting aircraft has no tug ahead of its nose");
        Assert.Equal(0.0, sweep.RemainingFt);
        Assert.Equal(SweepKind.Rest, sweep.Kind);
    }

    [Fact]
    public void TaxierAheadSweep_IsItsPose_TheRestOfItsSlowTurn_ThenItsRouteToTheHorizon()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode node =
            ground.Layout.Nodes.GetValueOrDefault(TaxierNodeId) ?? throw new InvalidOperationException($"SFO layout has no node {TaxierNodeId}");
        AircraftState taxier = SfoGroundHarness.SpawnAt(
            ground,
            Taxier,
            "B738",
            (node, new TrueHeading(TaxierHeadingDeg)),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        int turning = SfoGroundHarness.TickUntil(ground.Engine, () => NavigatorOf(taxier)?.CurrentSlowTurn is not null, TurnTicks, null);
        Assert.True(turning > 0, $"{Taxier} never began a slow turn within {TurnTicks} ticks of TAXI A");

        (TaxiingPhase phase, TaxiRoute route) = TaxiOf(taxier);
        PathPrimitiveSlowTurn turn = phase.Navigator.CurrentSlowTurn ?? throw new InvalidOperationException("no slow turn");
        RemainingSweep sweep = GroundConflictDetector.TaxierAheadSweep(taxier, phase, route);
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = sweep.Path;
        Assert.Equal((new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), 0.0), path[0]);
        Assert.Equal(SweepKind.Taxi, sweep.Kind);
        int turnSamples = AssertSlowTurn(path, 1, turn, SweptSoFarDeg(turn, taxier.Position));
        AssertRouteToHorizon(path, 1 + turnSamples, route);
    }

    /// <summary>
    /// A taxier pushed off a stand beside a parked aircraft and cleared TAXI A turns about: its sweep is the turn about its
    /// navigator flies (<see cref="AssertTurnAboutSweep"/>), ending at the reversal's exit point, or, off F6, where the live aircraft
    /// flies it to.
    /// </summary>
    [Theory]
    [InlineData("F6", "F7", false)]
    [InlineData("D3", "D4", true)]
    [InlineData("D4", "D5", true)]
    public void TaxierTurnAboutSweep_OffAStandBesideAParkedAircraft_IsItsPose_ItsReversal_ThenItsRoute(
        string stand,
        string parkedStand,
        bool exitAtGeometry
    )
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = PushOffBeside(ground, stand, parkedStand);
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        (IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int end) = AssertTurnAboutSweep(
            pusher,
            expectBrake: false,
            expectPendingArc: false,
            exitAtGeometry
        );
        if (!exitAtGeometry)
        {
            AssertCompletionAsFlown(ground, pusher, path[end]);
        }
    }

    /// <summary>
    /// A C172 35% of the way along KOAK's long C edge west of H, facing H, cleared TAXI C J behind it (the turn about
    /// <c>GroundNavigatorArcRestoreTests</c> flies): it opens with the jog that centres the reversal, the reversal waiting behind it.
    /// </summary>
    [Fact]
    public void TaxierTurnAboutSweep_OnKoakC_IsItsPose_ItsJog_ThenItsReversalArc_ThenItsRoute()
    {
        if (KoakTurnAbout(rolling: false) is not { } aircraft)
        {
            return;
        }

        AssertTurnAboutSweep(aircraft, expectBrake: false, expectPendingArc: true, exitAtGeometry: true);
    }

    /// <summary>
    /// The same C172 rolling along C toward H at taxi speed (<c>TaxiStartsOnOccupiedTaxiwayTests</c>' rolling turn about), then
    /// cleared TAXI C J behind it: it holds a brake leg straight on to its pivot speed first, and its turn about starts from the
    /// brake leg's end, at 0° of its jog's sweep, the reversal waiting behind the jog.
    /// </summary>
    [Fact]
    public void TaxierTurnAboutSweep_RollingOnKoakC_IsItsPose_ItsBrakeLeg_ThenItsTurnAbout_ThenItsRoute()
    {
        if (KoakTurnAbout(rolling: true) is not { } aircraft)
        {
            return;
        }

        AssertTurnAboutSweep(aircraft, expectBrake: true, expectPendingArc: true, exitAtGeometry: true);
    }

    /// <summary>
    /// YAAT-4251: the turn about off D4 that PushWaitsOnStandTests' third aircraft flies past the aircraft held in the D alley
    /// (D3 pushed into the alley, D4 forced off its stand and cleared TAXI A, D2 waiting to pull to 5A): every slow-turn sample
    /// of its turn-about sweep carries the nose the live aircraft flies at the same distance along, within
    /// <see cref="FlownNoseToleranceDeg"/>. The live heading at a sample's distance is read between the two whole-second
    /// poses that bracket it while the navigator still plays the same slow turn at the turn's own speed, where the nose turns at
    /// a constant rate; where a detector limit brakes the live aircraft (a stop no sweep foresees) no sample is compared.
    /// </summary>
    [Fact]
    public void TurnAboutSweep_SlowTurnCarriesTheFlownNose()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState third = StageThirdTurningAbout(ground);
        (TaxiingPhase phase, TaxiRoute route) = TaxiOf(third);
        GroundNavigator navigator = phase.Navigator;
        output.WriteLine(Pieces(third));
        PathPrimitiveSlowTurn turn = navigator.CurrentSlowTurn ?? throw new InvalidOperationException($"{ThirdCallsign} has no slow turn");
        Assert.Null(navigator.TurnAboutBrake);
        double turnEndFt = turn.RadiusFt * (turn.SweepDeg - SweptSoFarDeg(turn, third.Position)) * Math.PI / 180.0;
        RemainingSweep sweep = GroundConflictDetector.TaxierTurnAboutSweep(third, phase, route);
        List<(PushbackPose Pose, double AlongFt)> turnSamples = [.. sweep.Path.Where(s => (s.AlongFt > 0.0) && (s.AlongFt <= turnEndFt))];
        Assert.NotEmpty(turnSamples);

        List<FlownPose> flown = FlyTheTurn(ground, third, turn);
        output.WriteLine(FormattableString.Invariant($"flew {flown[^1].AlongFt:F1} ft of its {turnEndFt:F1} ft turn; {Pieces(third)}"));

        foreach (FlownPose pose in flown)
        {
            output.WriteLine(
                FormattableString.Invariant(
                    $"flown {pose.AlongFt:F1} ft hdg {pose.HeadingDeg:F2} gs {pose.GroundSpeedKts:F2} limit {pose.SpeedLimitKts} for {pose.YieldsTo}"
                )
            );
        }

        double worstDeg = 0.0;
        int compared = 0;
        foreach ((PushbackPose pose, double alongFt) in turnSamples)
        {
            if (FlownNoseAt(flown, alongFt, turn.MaxSpeedKts) is not { } flownDeg)
            {
                continue;
            }

            compared++;
            double offDeg = GeoMath.SignedBearingDifference(flownDeg, pose.NoseTrueDeg);
            output.WriteLine(
                FormattableString.Invariant($"{alongFt, 7:F1} ft: sample {pose.NoseTrueDeg:F2}, flown {flownDeg:F2}, off {offDeg:+0.00;-0.00}")
            );
            worstDeg = Math.Abs(offDeg) > Math.Abs(worstDeg) ? offDeg : worstDeg;
        }

        Assert.True(compared > 0, "no slow-turn sample fell between two poses flown on the turn");
        Assert.True(
            Math.Abs(worstDeg) <= FlownNoseToleranceDeg,
            FormattableString.Invariant($"a slow-turn sample's nose is {worstDeg:+0.00;-0.00} deg off the flown nose ({compared} compared)")
        );
    }

    /// <summary>One whole-second pose of the live aircraft: how far it has rolled, its nose, and whether it still plays the turn.</summary>
    private sealed record FlownPose(
        double AlongFt,
        double HeadingDeg,
        bool OnTheTurn,
        double GroundSpeedKts,
        double? SpeedLimitKts,
        string? YieldsTo
    );

    /// <summary>
    /// PushWaitsOnStandTests' staging of its third aircraft: D2's B737 waits to pull to 5A while D3's B38M is pushed into the alley,
    /// D4's B38M is forced off its stand, comes to rest, and is cleared TAXI A, as is D3's; returns D4's aircraft.
    /// </summary>
    private static AircraftState StageThirdTurningAbout(SfoGround ground)
    {
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Tow, "B737", "D2");
        pusher.Ground.ParkingSpot = "D2";
        AircraftState holder = SfoGroundHarness.SpawnParked(ground, Taxier, "B38M", "D3");
        holder.Ground.ParkingSpot = "D3";
        SendOk(ground, Taxier, "PUSH");
        SfoGroundHarness.TickUntil(ground.Engine, () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetTicks, null);
        Assert.IsType<HoldingAfterPushbackPhase>(holder.Phases?.CurrentPhase);
        AircraftState third = SfoGroundHarness.SpawnParked(ground, ThirdCallsign, "B38M", "D4");
        third.Ground.ParkingSpot = "D4";
        SendOk(ground, Tow, "PUSH $5A");
        SfoGroundHarness.TickUntil(ground.Engine, () => false, WaitOnStandTicks, null);
        SendOk(ground, ThirdCallsign, "PUSHF");
        SfoGroundHarness.TickUntil(ground.Engine, () => third.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetTicks, null);
        Assert.IsType<HoldingAfterPushbackPhase>(third.Phases?.CurrentPhase);
        ground.Engine.TickOneSecond();
        SendOk(ground, ThirdCallsign, "TAXI A");
        SendOk(ground, Taxier, "TAXI A");
        return third;
    }

    /// <summary>Ticks the live aircraft through <paramref name="turn"/>, a pose each second from where it stands, until it leaves the turn.</summary>
    private static List<FlownPose> FlyTheTurn(SfoGround ground, AircraftState aircraft, PathPrimitiveSlowTurn turn)
    {
        List<FlownPose> flown =
        [
            new FlownPose(
                0.0,
                aircraft.TrueHeading.Degrees,
                OnTheTurn: true,
                aircraft.GroundSpeed,
                aircraft.Ground.SpeedLimit,
                aircraft.Ground.AutoYieldTarget
            ),
        ];
        LatLon last = aircraft.Position;
        for (int t = 0; (t < TurnTicks) && flown[^1].OnTheTurn; t++)
        {
            ground.Engine.TickOneSecond();
            double alongFt = flown[^1].AlongFt + (GeoMath.DistanceNm(last, aircraft.Position) * GeoMath.FeetPerNm);
            last = aircraft.Position;
            bool onTurn = turn.Equals(NavigatorOf(aircraft)?.CurrentSlowTurn);
            flown.Add(
                new FlownPose(
                    alongFt,
                    aircraft.TrueHeading.Degrees,
                    onTurn,
                    aircraft.GroundSpeed,
                    aircraft.Ground.SpeedLimit,
                    aircraft.Ground.AutoYieldTarget
                )
            );
        }

        return flown;
    }

    /// <summary>
    /// The live nose at <paramref name="alongFt"/>, read linearly between the two flown poses that bracket it, both on the turn
    /// and both rolling at the turn's own speed <paramref name="turnKts"/> (where no detector limit has braked the live aircraft,
    /// which no sweep foresees); null where no such pair brackets it.
    /// </summary>
    private static double? FlownNoseAt(List<FlownPose> flown, double alongFt, double turnKts)
    {
        for (int i = 1; i < flown.Count; i++)
        {
            (FlownPose before, FlownPose after) = (flown[i - 1], flown[i]);
            if (RollsTheTurn(before, turnKts) && RollsTheTurn(after, turnKts) && (alongFt >= before.AlongFt) && (alongFt <= after.AlongFt))
            {
                double fraction = (alongFt - before.AlongFt) / (after.AlongFt - before.AlongFt);
                return before.HeadingDeg + (GeoMath.SignedBearingDifference(before.HeadingDeg, after.HeadingDeg) * fraction);
            }
        }

        return null;
    }

    /// <summary>Whether the live aircraft at <paramref name="pose"/> plays the turn at its own speed, <paramref name="turnKts"/>.</summary>
    private static bool RollsTheTurn(FlownPose pose, double turnKts) =>
        pose.OnTheTurn && (Math.Abs(pose.GroundSpeedKts - turnKts) <= TurnSpeedToleranceKts);

    private static void SendOk(SfoGround ground, string callsign, string command)
    {
        CommandResult result = ground.Engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"{callsign} {command}: {result.Message}");
    }

    [Fact]
    public void PushStandWaitSweep_HoldsTheTracesOfEveryMoveLeft_SimulatedFromTheLivePose_AndKeepsThem()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        AircraftState pusher = SpawnPull(ground);
        PushbackPhase push = Assert.IsType<PushbackPhase>(pusher.Phases?.CurrentPhase);
        List<TugMove> moves = [];
        PhaseList phases = pusher.Phases ?? throw new InvalidOperationException("no phases");
        for (int i = Math.Max(0, phases.CurrentIndex); (i < phases.Phases.Count) && (phases.Phases[i] is PushbackPhase queued); i++)
        {
            moves.Add(queued.Move);
        }

        RemainingSweep sweep = GroundConflictDetector.PushStandWaitSweep(pusher, push, moves);
        var pose = new PushbackPose(pusher.Position, pusher.TrueHeading.Degrees);
        IReadOnlyList<TugMoveTrace> expected = TugKinematics
            .Simulate(pose, moves, AircraftFootprint.FromType(pusher.AircraftType), TugMovePlanner.StepFt)
            .Moves;
        Assert.Equal(expected.Count, sweep.Traces.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Move, sweep.Traces[i].Move);
            Assert.Equal<PushbackPose>(expected[i].Samples, sweep.Traces[i].Samples);
        }

        Assert.Same(sweep.Traces, GroundConflictDetector.PushStandWaitSweep(pusher, push, moves).Traces);
        Assert.Equal(SweepKind.PendingTugMove, sweep.Kind);
    }

    /// <summary>
    /// YAAT-4151: the sweep of the turn a taxi starts with, as the stand wait judges it: the turn's poses from its start, every 5°
    /// of sweep and at its end, judged one by one; no path, no traces, not started.
    /// </summary>
    [Fact]
    public void StandTurnSweep_IsTheWholeSlowTurn_FromItsStart_Every5Deg_AndItsEnd()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        GroundNode node =
            ground.Layout.Nodes.GetValueOrDefault(TaxierNodeId) ?? throw new InvalidOperationException($"SFO layout has no node {TaxierNodeId}");
        AircraftState taxier = SfoGroundHarness.SpawnAt(
            ground,
            Taxier,
            "B738",
            (node, new TrueHeading(TaxierHeadingDeg)),
            new HoldingInPositionPhase()
        );
        CommandResult taxi = ground.Engine.SendCommand(Taxier, "TAXI A");
        Assert.True(taxi.Success, taxi.Message);
        int turning = SfoGroundHarness.TickUntil(ground.Engine, () => NavigatorOf(taxier)?.CurrentSlowTurn is not null, TurnTicks, null);
        Assert.True(turning > 0, $"{Taxier} never began a slow turn within {TurnTicks} ticks of TAXI A");

        PathPrimitiveSlowTurn turn = NavigatorOf(taxier)?.CurrentSlowTurn ?? throw new InvalidOperationException("no slow turn");
        RemainingSweep sweep = GroundConflictDetector.StandTurnSweep(taxier, turn);
        int steps = (int)Math.Ceiling(turn.SweepDeg / TurnSampleDeg);
        List<PushbackPose> expected = [];
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, Math.Min(step * TurnSampleDeg, turn.SweepDeg));
            expected.Add(new PushbackPose(position, headingDeg));
        }

        output.WriteLine($"turn of {turn.SweepDeg:F1} deg, {expected.Count} poses");
        Assert.Equal<PushbackPose>(expected, sweep.Poses);
        Assert.Empty(sweep.Path);
        Assert.Empty(sweep.Traces);
        Assert.False(sweep.Started, "a turn the taxi waits to start has not started");
        Assert.False(sweep.Frozen, "no hold is in force on the taxier");
        Assert.Equal(SweepKind.StandTurn, sweep.Kind);
    }

    /// <summary>
    /// YAAT-4147: a B738 with no route rolling at 12 kt on 047: its extrapolated sweep is a straight line along its heading from its
    /// live pose, sampled no more than 5 ft apart, out to the 800 ft a routed taxier's sweep reaches.
    /// </summary>
    [Fact]
    public void ExtrapolatedSweep_OfARoutelessMover_IsAStraightLineAlongItsHeading_ToTheLookAhead()
    {
        AircraftState mover = RoutelessMover(groundKts: ExtrapolatedKts, commandedKts: null);
        RemainingSweep sweep =
            GroundConflictDetector.ExtrapolatedSweep(mover) ?? throw new InvalidOperationException("a rolling mover has no extrapolated sweep");
        AssertExtrapolated(mover, sweep);
    }

    /// <summary>YAAT-4147: the mover of the case above held at 0 kt but still commanded to 12 kt has the same 800 ft line.</summary>
    [Fact]
    public void ExtrapolatedSweep_OfAMoverStoppedButCommandedToRoll_StillHasItsLine()
    {
        AircraftState mover = RoutelessMover(groundKts: 0.0, commandedKts: ExtrapolatedKts);
        RemainingSweep sweep =
            GroundConflictDetector.ExtrapolatedSweep(mover)
            ?? throw new InvalidOperationException("a mover commanded to roll has no extrapolated sweep");
        AssertExtrapolated(mover, sweep);
    }

    /// <summary>YAAT-4147: a mover stopped with no speed commanded, or one of 0 kt, has no extrapolated sweep.</summary>
    [Fact]
    public void ExtrapolatedSweep_OfAMoverStoppedWithNoCommandedSpeed_IsNone()
    {
        Assert.Null(GroundConflictDetector.ExtrapolatedSweep(RoutelessMover(groundKts: 0.0, commandedKts: null)));
        Assert.Null(GroundConflictDetector.ExtrapolatedSweep(RoutelessMover(groundKts: 0.0, commandedKts: 0.0)));
    }

    [Fact]
    public void APassWithNoConsumerOfATowsPath_LeavesItsSnapshotAnchors()
    {
        if (StagePullUnderWay() is not { } run)
        {
            return;
        }

        run.Tow.Position = GeoMath.ProjectPointRaw(run.Tow.Position, run.Tow.TrueHeading.Degrees, NudgeFt / GeoMath.FeetPerNm);
        string before = Anchors(run.Push);
        GroundConflictDetector.ApplySpeedLimits([run.Tow], run.Ground.Layout);
        Assert.Equal(before, Anchors(run.Push));

        _ = GroundConflictDetector.TowSweep(run.Tow);
        Assert.NotEqual(before, Anchors(run.Push));
    }

    /// <summary>
    /// Asserts a turn-about sweep against the navigator's pieces now: the live pose, then the poses its navigator's dry run flies
    /// through the turn about (<see cref="GroundNavigator.TurnAboutHeadFrom"/>), no more than one physics sub-tick of travel apart:
    /// a rolling brake leg's poses closing up as it brakes, the rest of the slow turn now current turning through what is left of
    /// its sweep (reaching its exit pose before the reversal waiting behind a jog turns through the reversal's sweep), ending on
    /// the last piece's exit pose, then the route.
    /// </summary>
    private (IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path, int End) AssertTurnAboutSweep(
        AircraftState aircraft,
        bool expectBrake,
        bool expectPendingArc,
        bool exitAtGeometry
    )
    {
        (TaxiingPhase phase, TaxiRoute route) = TaxiOf(aircraft);
        GroundNavigator navigator = phase.Navigator;
        output.WriteLine(Pieces(aircraft));
        Assert.Equal(expectBrake, navigator.TurnAboutBrake is not null);
        Assert.Equal(expectPendingArc, navigator.PendingTurnAboutArc is not null);
        PathPrimitiveSlowTurn current = navigator.CurrentSlowTurn ?? throw new InvalidOperationException($"{aircraft.Callsign} has no slow turn");
        double leftDeg =
            (navigator.TurnAboutBrake is null) ? (navigator.ToSnapshot().Playback?.ArcRemainingSweepDeg ?? current.SweepDeg) : current.SweepDeg;
        AirportGroundLayout layout = aircraft.Ground.Layout ?? throw new InvalidOperationException($"{aircraft.Callsign} has no layout");
        var start = new FirstTurnStart(
            aircraft.Position,
            aircraft.TrueHeading.Degrees,
            aircraft.AircraftType,
            AircraftCategorization.Categorize(aircraft.AircraftType),
            layout
        );
        IReadOnlyList<PursuitPose> head = navigator.TurnAboutHeadFrom(route, start, aircraft.GroundSpeed, LookAheadFt);
        RemainingSweep sweep = GroundConflictDetector.TaxierTurnAboutSweep(aircraft, phase, route);
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = sweep.Path;
        Assert.Equal((new PushbackPose(aircraft.Position, aircraft.TrueHeading.Degrees), 0.0), path[0]);
        Assert.Equal(SweepKind.TurnAbout, sweep.Kind);
        Assert.NotEmpty(head);
        for (int i = 0; i < head.Count; i++)
        {
            Assert.Equal((new PushbackPose(head[i].Position, head[i].HeadingTrueDeg), head[i].AlongFt), path[i + 1]);
        }

        int end = head.Count;
        PathPrimitiveSlowTurn last = navigator.PendingTurnAboutArc ?? current;
        double endNoseDeg = NudgedExitNoseDeg(aircraft, route, (path, end), last);
        output.WriteLine(Headings(path, end));
        int turnFrom = (navigator.TurnAboutBrake is null) ? 0 : AssertBrakeLegClosesUp(path, end);
        int turnEnd = end;
        if (navigator.PendingTurnAboutArc is { } reversal)
        {
            double jogExitDeg = PathPrimitiveBuilder.ExitPose(current).HeadingDeg;
            turnEnd = AssertReachesExit(path, (turnFrom + 1, end), current, jogExitDeg);
            AssertTurned(path, (turnFrom, turnEnd), TurnedToDeg(current, leftDeg, jogExitDeg));
            AssertTurned(path, (turnEnd, end), TurnedToDeg(reversal, reversal.SweepDeg, endNoseDeg));
        }
        else
        {
            AssertTurned(path, (turnFrom, end), TurnedToDeg(current, leftDeg, endNoseDeg));
        }

        double maxKts = Math.Max(aircraft.GroundSpeed, CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(aircraft.AircraftType)));
        AssertAtMostOneSubTickApart(path, end, maxKts, (turnEnd < end) ? turnEnd + 1 : null);
        if (exitAtGeometry)
        {
            Assert.Equal(end, AssertReachesExit(path, (end, end + 1), last, endNoseDeg));
        }

        AssertRouteToHorizon(path, end + 1, route);
        return (path, end);
    }

    /// <summary>
    /// Asserts the samples of <paramref name="path"/> up to <paramref name="end"/> each lie further along than the one before,
    /// by no more than one physics sub-tick of travel at <paramref name="maxKts"/> (the taxi speed cap), or two at <paramref name="handoff"/>, the tick
    /// a jog hands on to its reversal (the jog's remainder and the reversal's first sub-tick).
    /// </summary>
    private static void AssertAtMostOneSubTickApart(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int end, double maxKts, int? handoff)
    {
        double maxStepFt = maxKts * GeoMath.FeetPerNm / 3600.0 / SimulationEngine.PhysicsSubTickRate;
        for (int i = 1; i <= end; i++)
        {
            double stepFt = path[i].AlongFt - path[i - 1].AlongFt;
            double boundFt = (i == handoff) ? 2.0 * maxStepFt : maxStepFt;
            Assert.True((stepFt > 0.0) && (stepFt <= boundFt), $"sample {i} is {stepFt:F3} ft past the one before (at most {boundFt:F3})");
        }
    }

    /// <summary>
    /// Asserts the brake leg the samples open with: the samples that keep the live nose (within
    /// <see cref="ExitToleranceDeg"/>) close up one after another as it brakes; the index of its last sample.
    /// </summary>
    private static int AssertBrakeLegClosesUp(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int end)
    {
        double noseDeg = path[0].Pose.NoseTrueDeg;
        int last = 0;
        while ((last < end) && (Math.Abs(GeoMath.SignedBearingDifference(noseDeg, path[last + 1].Pose.NoseTrueDeg)) <= ExitToleranceDeg))
        {
            last++;
        }

        Assert.True(last >= 3, $"the brake leg has {last} samples");
        for (int i = 2; i <= last; i++)
        {
            double stepFt = path[i].AlongFt - path[i - 1].AlongFt;
            double before = path[i - 1].AlongFt - path[i - 2].AlongFt;
            Assert.True(stepFt <= before + 1e-9, $"brake sample {i} is {stepFt:F3} ft on, the one before {before:F3} ft");
        }

        double firstFt = path[1].AlongFt - path[0].AlongFt;
        double lastFt = path[last].AlongFt - path[last - 1].AlongFt;
        Assert.True(lastFt < firstFt, $"the brake leg's last step {lastFt:F3} ft is no shorter than its first {firstFt:F3} ft");
        return last;
    }

    /// <summary>
    /// Asserts a sample in <paramref name="range"/> (from, to exclusive) reaches <paramref name="turn"/>'s exit pose: stepped
    /// back along its nose by the sub-tick it rolled after the navigator wrote it, within <see cref="ExitToleranceFt"/> of the
    /// exit point, its nose within <see cref="ExitToleranceDeg"/> of <paramref name="noseDeg"/>, the sample whose nose is nearest
    /// <paramref name="noseDeg"/> judged; its index.
    /// </summary>
    private static int AssertReachesExit(
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        (int From, int To) range,
        PathPrimitiveSlowTurn turn,
        double noseDeg
    )
    {
        LatLon exit = PathPrimitiveBuilder.ExitPose(turn).Position;
        int best = range.From;
        for (int i = range.From; i < range.To; i++)
        {
            double offNowDeg = Math.Abs(GeoMath.SignedBearingDifference(noseDeg, path[i].Pose.NoseTrueDeg));
            if (offNowDeg < Math.Abs(GeoMath.SignedBearingDifference(noseDeg, path[best].Pose.NoseTrueDeg)))
            {
                best = i;
            }
        }

        double bestFt = GeoMath.DistanceNm(SteppedBack(path, best), exit) * GeoMath.FeetPerNm;
        double offDeg = GeoMath.SignedBearingDifference(noseDeg, path[best].Pose.NoseTrueDeg);
        Assert.True(
            bestFt <= ExitToleranceFt,
            $"sample {best}, the one whose nose is nearest {noseDeg:F3}, lies {bestFt:F3} ft from the turn's exit"
        );
        Assert.True(
            Math.Abs(offDeg) <= ExitToleranceDeg,
            $"sample {best} at the turn's exit points {offDeg:F3} deg off the {noseDeg:F3} expected there"
        );
        return best;
    }

    /// <summary>The along distance, step and nose of each sample up to <paramref name="end"/>, one line each.</summary>
    private static string Headings(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int end) =>
        string.Join(
            Environment.NewLine,
            Enumerable
                .Range(0, end + 1)
                .Select(i =>
                    FormattableString.Invariant(
                        $"s{i} {path[i].AlongFt:F2} ft (+{(i == 0 ? 0.0 : path[i].AlongFt - path[i - 1].AlongFt):F3}) nose {path[i].Pose.NoseTrueDeg:F2}"
                    )
                )
        );

    /// <summary>
    /// The nose the navigator leaves a completed turn-about reversal on, at sample <paramref name="end"/>: its exit tangent turned
    /// toward the next route segment's departure bearing by one sub-tick at the yaw the reversal's own radius gives at the speed
    /// it completes at (the end-of-arc nudge, <see cref="CategoryPerformance.GroundYawRateOnRadius"/>); the exit tangent itself
    /// when the route has no next segment.
    /// </summary>
    private static double NudgedExitNoseDeg(
        AircraftState aircraft,
        TaxiRoute route,
        (IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path, int End) head,
        PathPrimitiveSlowTurn reversal
    )
    {
        double exitDeg = PathPrimitiveBuilder.ExitPose(reversal).HeadingDeg;
        int next = route.CurrentSegmentIndex + 1;
        if (next >= route.Segments.Count)
        {
            return exitDeg;
        }

        double dt = 1.0 / SimulationEngine.PhysicsSubTickRate;
        double stepFt = head.Path[head.End - 1].AlongFt - head.Path[head.End - 2].AlongFt;
        double speedKts = stepFt / dt * 3600.0 / GeoMath.FeetPerNm;
        double yawDegPerSec = CategoryPerformance.GroundYawRateOnRadius(
            AircraftCategorization.Categorize(aircraft.AircraftType),
            speedKts,
            reversal.RadiusFt
        );
        return GeoMath.TurnHeadingToward(new TrueHeading(exitDeg), route.Segments[next].Edge.DepartureBearing, yawDegPerSec * dt).Degrees;
    }

    /// <summary>
    /// Asserts the sweep's turn-about completion sample against the live aircraft's flown pose at the same distance along: the
    /// live aircraft ticked a second at a time through its turn about, its pose read between the two seconds that bracket that
    /// distance, within <see cref="CompletionToleranceFt"/> and <see cref="ExitToleranceDeg"/>.
    /// </summary>
    private void AssertCompletionAsFlown(SfoGround ground, AircraftState aircraft, (PushbackPose Pose, double AlongFt) completion)
    {
        (LatLon Position, double HeadingDeg, double AlongFt) before = (aircraft.Position, aircraft.TrueHeading.Degrees, 0.0);
        for (int t = 0; t < TurnTicks; t++)
        {
            ground.Engine.TickOneSecond();
            double alongFt = before.AlongFt + (GeoMath.DistanceNm(before.Position, aircraft.Position) * GeoMath.FeetPerNm);
            (LatLon Position, double HeadingDeg, double AlongFt) after = (aircraft.Position, aircraft.TrueHeading.Degrees, alongFt);
            if ((after.AlongFt >= completion.AlongFt) && (after.AlongFt > before.AlongFt))
            {
                AssertNearFlown(before, after, completion);
                return;
            }

            before = after;
        }

        Assert.Fail(
            FormattableString.Invariant($"{aircraft.Callsign} flew {before.AlongFt:F1} ft of the {completion.AlongFt:F1} ft to its turn about's end")
        );
    }

    /// <summary>Asserts <paramref name="completion"/> against the flown pose read between two whole-second poses at its distance along.</summary>
    private void AssertNearFlown(
        (LatLon Position, double HeadingDeg, double AlongFt) before,
        (LatLon Position, double HeadingDeg, double AlongFt) after,
        (PushbackPose Pose, double AlongFt) completion
    )
    {
        double fraction = (completion.AlongFt - before.AlongFt) / (after.AlongFt - before.AlongFt);
        var flown = new LatLon(
            before.Position.Lat + ((after.Position.Lat - before.Position.Lat) * fraction),
            before.Position.Lon + ((after.Position.Lon - before.Position.Lon) * fraction)
        );
        double flownDeg = before.HeadingDeg + (GeoMath.SignedBearingDifference(before.HeadingDeg, after.HeadingDeg) * fraction);
        double offFt = GeoMath.DistanceNm(flown, completion.Pose.Position) * GeoMath.FeetPerNm;
        double offDeg = GeoMath.SignedBearingDifference(flownDeg, completion.Pose.NoseTrueDeg);
        output.WriteLine(FormattableString.Invariant($"completion at {completion.AlongFt:F1} ft: {offFt:F3} ft, {offDeg:F3} deg off the flown pose"));
        Assert.True(offFt <= CompletionToleranceFt, FormattableString.Invariant($"the completion sample lies {offFt:F3} ft from the flown pose"));
        Assert.True(
            Math.Abs(offDeg) <= ExitToleranceDeg,
            FormattableString.Invariant($"the completion sample's nose is {offDeg:F3} deg off the flown nose")
        );
    }

    /// <summary>Where sample <paramref name="index"/> stood before its last sub-tick: stepped back along its nose by what it rolled.</summary>
    private static LatLon SteppedBack(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int index)
    {
        double stepFt = path[index].AlongFt - path[index - 1].AlongFt;
        return GeoMath.ProjectPointRaw(path[index].Pose.Position, path[index].Pose.NoseTrueDeg + 180.0, stepFt / GeoMath.FeetPerNm);
    }

    /// <summary>
    /// Asserts the nose turns through <paramref name="turnedDeg"/> (signed, right positive) from sample From to sample To, within
    /// <see cref="ExitToleranceDeg"/>.
    /// </summary>
    private static void AssertTurned(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, (int From, int To) range, double turnedDeg)
    {
        double flownDeg = 0.0;
        for (int i = range.From + 1; i <= range.To; i++)
        {
            flownDeg += GeoMath.SignedBearingDifference(path[i - 1].Pose.NoseTrueDeg, path[i].Pose.NoseTrueDeg);
        }

        Assert.True(
            Math.Abs(flownDeg - turnedDeg) <= ExitToleranceDeg,
            $"samples {range.From}-{range.To} turn {flownDeg:F3} deg, expected {turnedDeg:F3} deg"
        );
    }

    /// <summary>
    /// How far, signed (right positive), the nose turns through <paramref name="sweepDeg"/> of <paramref name="turn"/> and on to
    /// <paramref name="endNoseDeg"/> from the turn's exit tangent.
    /// </summary>
    private static double TurnedToDeg(PathPrimitiveSlowTurn turn, double sweepDeg, double endNoseDeg) =>
        (turn.RightTurn ? sweepDeg : -sweepDeg) + GeoMath.SignedBearingDifference(PathPrimitiveBuilder.ExitPose(turn).HeadingDeg, endNoseDeg);

    /// <summary>
    /// The KOAK C turn about, staged at rest 35% along the edge, or <paramref name="rolling"/> from 85% along it toward H until
    /// it reaches <see cref="KoakRollingKts"/>, then cleared TAXI C J behind it and ticked until its navigator plays a jog or
    /// holds a brake leg (or the budget runs out); null without navdata or the KOAK layout.
    /// </summary>
    private AircraftState? KoakTurnAbout(bool rolling)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout(KoakId) is not { } layout))
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-oak-remaining-sweep",
                ScenarioName = "OAK remaining sweep",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = KoakId,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        (GroundNode towardH, GroundNode behind) = KoakTaxiwayC.LongEdgeWestOfH(layout);
        AircraftState aircraft = SpawnOnKoakC(layout, towardH, behind, rolling ? KoakRollingFraction : KoakAlongFraction);
        engine.World.AddAircraft(aircraft);
        if (rolling)
        {
            RollAlongKoakC(engine, aircraft);
        }

        CommandResult taxi = engine.SendCommand(KoakCallsign, "TAXI C J");
        Assert.True(taxi.Success, taxi.Message);
        output.WriteLine($"t=0 {Pieces(aircraft)} at {aircraft.GroundSpeed:F1} kt");
        SfoGroundHarness.TickUntil(
            engine,
            () => (NavigatorOf(aircraft) is { } nav) && ((nav.PendingTurnAboutArc is not null) || (nav.TurnAboutBrake is not null)),
            KoakTurnAboutTicks,
            s => output.WriteLine($"t={s} {Pieces(aircraft)} at {aircraft.GroundSpeed:F1} kt")
        );
        return aircraft;
    }

    /// <summary>Clears the aircraft along C toward H and ticks it until it rolls at <see cref="KoakRollingKts"/>.</summary>
    private void RollAlongKoakC(SimulationEngine engine, AircraftState aircraft)
    {
        CommandResult ahead = engine.SendCommand(KoakCallsign, KoakAheadCommand);
        output.WriteLine($"{KoakAheadCommand}: {ahead.Success} \"{ahead.Message}\"");
        Assert.True(ahead.Success, ahead.Message);
        int rollingAt = SfoGroundHarness.TickUntil(engine, () => aircraft.GroundSpeed >= KoakRollingKts, KoakRollUpTicks, null);
        Assert.True(rollingAt > 0, $"{KoakCallsign} never reached {KoakRollingKts:F0} kt within {KoakRollUpTicks} ticks");
    }

    private static AircraftState SpawnOnKoakC(AirportGroundLayout layout, GroundNode towardH, GroundNode behind, double fraction)
    {
        var aircraft = new AircraftState
        {
            Callsign = KoakCallsign,
            AircraftType = KoakType,
            Position = new LatLon(
                towardH.Position.Lat + ((behind.Position.Lat - towardH.Position.Lat) * fraction),
                towardH.Position.Lon + ((behind.Position.Lon - towardH.Position.Lon) * fraction)
            ),
            TrueHeading = new TrueHeading(GeoMath.BearingTo(behind.Position, towardH.Position)),
            Altitude = 0,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = KoakId,
                Destination = KoakId,
                FlightRules = "VFR",
                Altitude = PlannedAltitude.Vfr(1500),
            },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = "C";
        return aircraft;
    }

    /// <summary>Asserts the slow turn's samples from <paramref name="index"/> on, every 5° or less from its swept part; their count.</summary>
    private static int AssertSlowTurn(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int index, PathPrimitiveSlowTurn turn, double fromDeg)
    {
        double leftDeg = turn.SweepDeg - fromDeg;
        int steps = Math.Max(1, (int)Math.Ceiling(leftDeg / TurnSampleDeg));
        double startFt = path[index - 1].AlongFt;
        for (int step = 1; step <= steps; step++)
        {
            double aheadDeg = leftDeg * step / steps;
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, fromDeg + aheadDeg);
            Assert.Equal((new PushbackPose(position, headingDeg), startFt + (turn.RadiusFt * aheadDeg * Math.PI / 180.0)), path[index + step - 1]);
        }

        return steps;
    }

    /// <summary>
    /// Asserts the route part of a taxier's path from <paramref name="index"/> on: samples never more than 5 ft apart along it,
    /// reaching the 800 ft horizon or the route's end, and ending within one route segment of it (no segment starts past it).
    /// </summary>
    private void AssertRouteToHorizon(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, int index, TaxiRoute route)
    {
        Assert.True(index < path.Count, "the path has no route samples");
        for (int i = index; i < path.Count; i++)
        {
            double stepFt = path[i].AlongFt - path[i - 1].AlongFt;
            Assert.True((stepFt >= 0.0) && (stepFt <= TaxierStepFt + 1e-9), $"sample {i} is {stepFt:F3} ft past the one before it");
        }

        double longestFt = 0.0;
        for (int i = route.CurrentSegmentIndex; i < route.Segments.Count; i++)
        {
            longestFt = Math.Max(longestFt, route.Segments[i].Edge.DistanceNm * GeoMath.FeetPerNm);
        }

        output.WriteLine($"{path.Count} samples to {path[^1].AlongFt:F1} ft; longest route segment {longestFt:F1} ft");
        double toRouteEndFt = GeoMath.DistanceNm(path[^1].Pose.Position, route.Segments[^1].Edge.ToNode.Position) * GeoMath.FeetPerNm;
        Assert.True(
            (path[^1].AlongFt >= LookAheadFt) || (toRouteEndFt < RouteEndToleranceFt),
            $"the path ends at {path[^1].AlongFt:F1} ft, short of the horizon and {toRouteEndFt:F1} ft from the route's end"
        );
        Assert.True(path[^1].AlongFt < LookAheadFt + longestFt + SegmentMarginFt, $"the path runs on to {path[^1].AlongFt:F1} ft");
    }

    /// <summary>How much of <paramref name="turn"/> an aircraft at <paramref name="position"/> has already swept, degrees.</summary>
    private static double SweptSoFarDeg(PathPrimitiveSlowTurn turn, LatLon position)
    {
        double bearingDeg = GeoMath.BearingTo(new LatLon(turn.CenterLat, turn.CenterLon), position);
        double turnedDeg = turn.RightTurn ? (bearingDeg - turn.StartBearingFromCenterDeg) : (turn.StartBearingFromCenterDeg - bearingDeg);
        double sweptDeg = ((turnedDeg % 360.0) + 360.0) % 360.0;
        return (sweptDeg > turn.SweepDeg) ? 0.0 : sweptDeg;
    }

    /// <summary>The speed of the routeless mover of the extrapolated-sweep cases, knots.</summary>
    private const double ExtrapolatedKts = 12.0;

    /// <summary>The true heading of the routeless mover of the extrapolated-sweep cases, degrees.</summary>
    private const double ExtrapolatedHeadingDeg = 47.0;

    /// <summary>How close a sample of an extrapolated sweep lies to the line along the mover's heading, feet.</summary>
    private const double LineToleranceFt = 0.01;

    /// <summary>A B738 on the ground at SFO with no route and no phase, on <see cref="ExtrapolatedHeadingDeg"/>.</summary>
    private static AircraftState RoutelessMover(double groundKts, double? commandedKts)
    {
        var mover = new AircraftState
        {
            Callsign = Taxier,
            AircraftType = FallbackType,
            Position = new LatLon(37.615, -122.385),
            TrueHeading = new TrueHeading(ExtrapolatedHeadingDeg),
            IsOnGround = true,
            IndicatedAirspeed = groundKts,
        };
        mover.Targets.TargetSpeed = commandedKts;
        return mover;
    }

    /// <summary>
    /// Asserts that <paramref name="sweep"/> is <paramref name="mover"/>'s extrapolated sweep: its live pose, then samples along its
    /// heading no more than <see cref="TaxierStepFt"/> apart, out to <see cref="LookAheadFt"/>.
    /// </summary>
    private static void AssertExtrapolated(AircraftState mover, RemainingSweep sweep)
    {
        Assert.Equal(SweepKind.Extrapolated, sweep.Kind);
        Assert.Equal((new PushbackPose(mover.Position, ExtrapolatedHeadingDeg), 0.0), sweep.Path[0]);
        Assert.Equal(LookAheadFt, sweep.Path[^1].AlongFt, 6);
        Assert.Equal(LookAheadFt, sweep.RemainingFt, 6);
        for (int i = 1; i < sweep.Path.Count; i++)
        {
            (PushbackPose pose, double alongFt) = sweep.Path[i];
            double stepFt = alongFt - sweep.Path[i - 1].AlongFt;
            Assert.True(stepFt is > 0.0 and <= TaxierStepFt + 1e-9, $"sample {i} is {stepFt:F3} ft past the one before");
            Assert.Equal(ExtrapolatedHeadingDeg, pose.NoseTrueDeg, 6);
            LatLon onLine = GeoMath.ProjectPointRaw(mover.Position, ExtrapolatedHeadingDeg, alongFt / GeoMath.FeetPerNm);
            double offFt = GeoMath.DistanceNm(onLine, pose.Position) * GeoMath.FeetPerNm;
            Assert.True(offFt < LineToleranceFt, $"sample {i} lies {offFt:F4} ft off the line along the heading");
        }

        Assert.Empty(sweep.Poses);
        Assert.Empty(sweep.Traces);
        Assert.False(sweep.TowedNoseFirst);
        Assert.False(sweep.Started);
    }

    /// <summary>The navigator's turn-about pieces now: the sweep of its current slow turn, a pending reversal arc, a brake leg.</summary>
    private static string Pieces(AircraftState aircraft)
    {
        if (NavigatorOf(aircraft) is not { } nav)
        {
            return $"phase {aircraft.Phases?.CurrentPhase?.Name}";
        }

        string turn = nav.CurrentSlowTurn?.SweepDeg.ToString("F1", CultureInfo.InvariantCulture) ?? "none";
        return $"slow turn {turn}, pending arc {nav.PendingTurnAboutArc is not null}, brake {nav.TurnAboutBrake is not null}";
    }

    private static GroundNavigator? NavigatorOf(AircraftState aircraft) => (aircraft.Phases?.CurrentPhase as TaxiingPhase)?.Navigator;

    private static (TaxiingPhase Phase, TaxiRoute Route) TaxiOf(AircraftState taxier)
    {
        TaxiingPhase phase = Assert.IsType<TaxiingPhase>(taxier.Phases?.CurrentPhase);
        TaxiRoute route = FollowingPhase.DrivenRouteOf(taxier) ?? throw new InvalidOperationException($"{taxier.Callsign} has no route");
        return (phase, route);
    }

    /// <summary>Both cache anchors of the tug phase as its snapshot writes them.</summary>
    private static string Anchors(PushbackPhase push)
    {
        PushbackPhaseDto dto = Assert.IsType<PushbackPhaseDto>(push.ToSnapshot());
        return JsonSerializer.Serialize(new[] { dto.MovePathAnchor, dto.RunPathAnchor });
    }

    /// <summary>The real type at <see cref="PullStand"/> parked there and given PUSH to <see cref="Spot"/>, a pull.</summary>
    private static AircraftState SpawnPull(SfoGround ground)
    {
        string type = RealStandTypes.MostCommon("KSFO", PullStand) ?? FallbackType;
        AircraftState tow = SfoGroundHarness.SpawnParked(ground, Tow, type, PullStand);
        tow.Ground.ParkingSpot = PullStand;
        CommandResult push = ground.Engine.SendCommand(Tow, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        return tow;
    }

    /// <summary>The pull off <see cref="PullStand"/> ticked until it is <see cref="PullUnderWayFt"/> off its stand; null without navdata.</summary>
    private PullRun? StagePullUnderWay()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState tow = SpawnPull(ground);
        GroundNode stand = ground.Layout.FindParkingByName(PullStand) ?? throw new InvalidOperationException($"SFO layout has no stand {PullStand}");
        int underWay = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
                (tow.Phases?.CurrentPhase is PushbackPhase { Kind: PushbackLegKind.Pull })
                && ((GeoMath.DistanceNm(tow.Position, stand.Position) * GeoMath.FeetPerNm) >= PullUnderWayFt),
            HangTicks,
            null
        );
        Assert.True(underWay > 0, $"hung: {Tow} never got {PullUnderWayFt:F0} ft into its pull within {HangTicks} ticks");
        return new PullRun(ground, tow, Assert.IsType<PushbackPhase>(tow.Phases?.CurrentPhase));
    }

    /// <summary>
    /// UAL462 parked on <paramref name="parkedStand"/>, UAL300 on <paramref name="stand"/> given a bare PUSH flown to its end
    /// (YAAT-3898's staging), both the type that really parks there.
    /// </summary>
    private static AircraftState PushOffBeside(SfoGround ground, string stand, string parkedStand)
    {
        AircraftState parked = SfoGroundHarness.SpawnParked(ground, Tow, TypeAt(parkedStand), parkedStand);
        parked.Ground.ParkingSpot = parkedStand;
        AircraftState pusher = SfoGroundHarness.SpawnParked(ground, Taxier, TypeAt(stand), stand);
        pusher.Ground.ParkingSpot = stand;
        CommandResult push = ground.Engine.SendCommand(Taxier, "PUSH");
        Assert.True(push.Success, push.Message);
        SfoGroundHarness.TickUntil(ground.Engine, () => pusher.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushBudgetTicks, null);
        Assert.IsType<HoldingAfterPushbackPhase>(pusher.Phases?.CurrentPhase);
        return pusher;
    }

    private static string TypeAt(string stand) =>
        RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");

    /// <summary>A staged pull: the ground, the towed aircraft and its running tug phase.</summary>
    private sealed record PullRun(SfoGround Ground, AircraftState Tow, PushbackPhase Push);
}

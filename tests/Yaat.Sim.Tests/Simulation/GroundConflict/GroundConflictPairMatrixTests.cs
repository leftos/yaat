using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Authoring;

namespace Yaat.Sim.Tests.Simulation.GroundConflict;

/// <summary>
/// One case per kind of aircraft pair the ground conflict detector resolves, each pinning today's outcome on a real layout. For
/// every aircraft of the pair the outcome reads <c>limit=… yield=… warn=[…]</c>: the speed limit it is left with, rounded to
/// 0.01 kt ("-" for none), the aircraft it is shown yielding to, and its warnings. The taxi pairs on the route an SFO arrival
/// is given up T and A, and the pairs staged off SFO's D3 are one detector pass; the rest are short engine runs, whose
/// outcome is the most restrictive limit seen over the run, the yield target carried the first second it was, and every
/// warning emitted.
/// </summary>
public partial class GroundConflictPairMatrixTests
{
    private const double TaxiKts = 10.0;
    private const double MoverKts = 8.0;

    /// <summary>Where along the arrival's line, from the 28L bar, the first aircraft of a taxi pair stands, feet.</summary>
    private const double FirstAlongFt = 200.0;

    /// <summary>The SFO stand the pushes and the pull are staged off.</summary>
    private const string PushStand = "D3";

    /// <summary>How far the staged push has come off its stand, feet.</summary>
    private const double PushedOffFt = 60.0;

    /// <summary>How far ahead of the push, along its track, the mover stands, feet.</summary>
    private const double MoverAheadFt = 190.0;

    /// <summary>How far to the side of the push track the abeam mover stands, feet: SFO's alley lane spacing.</summary>
    private const double AbeamFt = 139.0;

    private const double PullFt = 200.0;

    /// <summary>How far off its stand, along the push track, the pull of the swept-path cases stands, feet.</summary>
    private const double PullOffFt = 100.0;

    /// <summary>How far along the pull track, from the puller, the crossing taxier of the pull cases crosses it, feet.</summary>
    private const double PullCrossAlongFt = 120.0;

    /// <summary>How far to the side of the pull track the crossing taxier of the pull cases stands, feet.</summary>
    private const double PullCrossAbeamFt = 110.0;

    /// <summary>How much of its push the pusher of the swept-path cases has left, feet.</summary>
    private const double PushLeftFt = 20.0;

    /// <summary>How far along the push track, from the pusher, the crossing taxier crosses it, feet.</summary>
    private const double CrossAlongFt = 130.0;

    /// <summary>How far to the side of the push track the crossing taxier stands, feet.</summary>
    private const double CrossAbeamFt = 145.0;

    /// <summary>How far on along its heading the crossing taxier held for a moved tow stands, feet: close enough that its hold binds.</summary>
    private const double HeldShortFt = 10.0;

    /// <summary>How much of its push the pusher of the multi-pass cases has left, feet.</summary>
    private const double LongPushLeftFt = 400.0;

    /// <summary>How far a staged moved tow has already moved on its push, feet.</summary>
    private const double MovedFt = 5.0;

    /// <summary>How fast a tow of the multi-pass cases goes when nothing limits it, knots.</summary>
    private const double PushKts = 3.0;

    /// <summary>The most passes a multi-pass case runs.</summary>
    private const int ManyPasses = 400;

    /// <summary>One detector pass of a multi-pass case, seconds: the engine's physics sub-tick.</summary>
    private const double PassSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;

    /// <summary>How much a mover of a multi-pass case gains each pass when nothing holds it, knots.</summary>
    private const double GainKtsPerPass = 0.5;

    /// <summary>How far along the push track, from the pusher, the taxier already in the push's path stands, feet.</summary>
    private const double InPathAlongFt = 90.0;

    /// <summary>How far along the push track, from the pusher, the creeping taxier already in the push's path stands, feet.</summary>
    private const double HolderInZoneAlongFt = 140.0;

    /// <summary>How fast the creeping taxier already in the push's path goes, knots.</summary>
    private const double CreepKts = 2.0;

    /// <summary>How fast the slow tow goes, knots: slow enough that its towbar floor stays under its braking curve 5 ft out.</summary>
    private const double SlowTowKts = 2.0;

    /// <summary>
    /// How fast the taxier that cannot stop by its last clear sample goes, knots: its firm-braking stop (about 6.1 ft) is longer
    /// than 5 ft and shorter than 10 ft.
    /// </summary>
    private const double StopsShortOfEntryKts = 6.0;

    /// <summary>How far back onto the runway, from its hold bar, the vacating taxier is staged, feet.</summary>
    private const double OnTheRunwayFt = 60.0;

    /// <summary>How far along T ahead of the vacating taxier the tow it meets is staged, feet.</summary>
    private const double TowAheadFt = 0.0;

    /// <summary>How far to the side of T the tow the vacating taxier meets is staged, feet.</summary>
    private const double TowAbeamFt = 190.0;

    /// <summary>How many passes the vacating case runs on after its swept paths no longer meet.</summary>
    private const int ResumePasses = 8;

    /// <summary>How far to the side of the stopped tow, reference to reference, the aircraft resting alongside it is staged, feet.</summary>
    private const double ObsBesideFt = 120.0;

    /// <summary>How fast the vacating taxier creeps off the runway, knots.</summary>
    private const double VacatingKts = 1.5;

    /// <summary>The crossing taxier's type: a CRJ200, short enough to cross just beyond the tail inside the pushback buffer.</summary>
    private const string CrossingType = "CRJ2";

    /// <summary>The nearest a routed taxier's route node may be, feet.</summary>
    private const double RouteNodeMinFt = 400.0;

    /// <summary>The farthest a routed taxier's route node may be, feet.</summary>
    private const double RouteNodeMaxFt = 1500.0;

    /// <summary>How far off the wanted bearing a routed taxier's route node may lie, degrees.</summary>
    private const double RouteNodeOffDeg = 10.0;

    /// <summary>The least an edge must turn off the arrival's line to be a side taxiway edge, degrees.</summary>
    private const double SideTurnDeg = 45.0;

    /// <summary>The shortest side taxiway edge that counts, feet.</summary>
    private const double SideEdgeMinFt = 60.0;
    private const int PushBudgetSeconds = 300;

    /// <summary>How far along D3's push track the routeless mover and shadow of the YAAT-4147 cases stand, feet.</summary>
    private const double RoutelessAlleyFt = 150.0;

    /// <summary>How far ahead of the routeless mover, along its heading, the tow pushing across its line stands, feet.</summary>
    private const double RoutelessTowAheadFt = 130.0;

    /// <summary>How far to the left of the routeless mover's line the tow pushing across it stands, feet.</summary>
    private const double RoutelessTowAbeamFt = 90.0;

    /// <summary>
    /// How far to the left of the shadow's line the tow pushing across it stands, feet: its live pose clear of the line, its tail
    /// reaching it soon.
    /// </summary>
    private const double ShadowTowAbeamFt = 110.0;

    /// <summary>The SFO node of the 01L/19R entry bar on G the YAAT-4147 runway crosser starts its crossing from.</summary>
    private const int SfoG01LEntryBarNodeId = 878;

    /// <summary>The routeless mover and shadow of the YAAT-4147 cases: a C172 at 10 kt.</summary>
    private const string RoutelessType = "C172";

    private const double RoutelessKts = 10.0;

    /// <summary>How many passes the held routeless mover case runs at most.</summary>
    private const int HeldRunPasses = 3000;

    /// <summary>How far along the pull track, from the puller, the shadow of the pull case crosses it, feet.</summary>
    private const double PullShadowAlongFt = 130.0;

    private const string CrosserType = "C172";
    private const double CrosserKts = 10.0;

    /// <summary>How far ahead of the runway crosser, along its heading, the tow's push crosses its path, feet.</summary>
    private const double CrosserTowAheadFt = 100.0;

    /// <summary>How far to the left of the runway crosser's path the tow pushing across it stands, feet.</summary>
    private const double CrosserTowAbeamFt = 120.0;

    /// <summary>The fixed session start every world in this class is anchored to, so nothing in a pin reads the process day.</summary>
    private static readonly DateTime PinnedSessionStartUtc = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

    /// <summary>The last one-pass case's detector log (<see cref="OnePass"/>).</summary>
    private readonly List<string> _passLog = [];

    public GroundConflictPairMatrixTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>Two B738s on the arrival's line nose to nose, 300 ft apart, both rolling at 10 kt, each routed on toward the other.</summary>
    [Fact]
    public void TaxiTaxi_HeadOnOnOneLine_OneSlowsAndYields()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        AircraftState up = OnTheLine(line, "UP1", FirstAlongFt, TaxiKts);
        AircraftState down = BackDownTheLine(line, "DN1", FirstAlongFt + 300.0);
        Expect(["limit=8.75 yield=DN1 warn=[]", "limit=- yield=- warn=[]"], OnePass(line.Layout, up, down));
    }

    /// <summary>A B738 at 15 kt 200 ft behind another at 5 kt on the arrival's line, both routed on along it.</summary>
    [Fact]
    public void TaxiTaxi_InTrail_TrailerLimited()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        AircraftState trailer = OnTheLine(line, "UP1", FirstAlongFt, 15.0);
        AircraftState leader = OnTheLine(line, "UP2", FirstAlongFt + 200.0, 5.0);
        Expect(["limit=13.12 yield=- warn=[]", "limit=- yield=- warn=[]"], OnePass(line.Layout, trailer, leader));
    }

    /// <summary>
    /// A B738 on the arrival's line 200 ft short of the first junction with a side taxiway edge, and another on that side edge 120 ft
    /// (or half its length) short of the junction, both at 10 kt and both routed on along the line past it.
    /// </summary>
    [Fact]
    public void TaxiTaxi_ConvergingOnAJunction_OnLineSlowsAndYields()
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        (int k, GroundEdge side) = SideJunction(line);
        GroundNode junction = line.Segments[k].Edge.FromNode;
        GroundNode far = side.OtherNode(junction);
        AircraftState onLine = OnTheLine(line, "UP1", LineFt(line, k) - 200.0, TaxiKts);
        double sideFt = FeetBetween(junction.Position, far.Position);
        LatLon from = FollowCornerGeometry.Between(junction.Position, far.Position, Math.Min(120.0, sideFt / 2.0) / sideFt);
        var into = new TaxiRouteSegment
        {
            Edge = new DirectionalEdge
            {
                Edge = side,
                FromNode = far,
                ToNode = junction,
            },
            TaxiwayName = side.TaxiwayName,
        };
        AircraftState joining = Taxier("SD1", from, new TaxiSetup(Bearing(far, junction), TaxiKts, Route([into, line.Segments[k]]), "B738"));
        _output.WriteLine($"junction #{junction.Id}, side {side.TaxiwayName} from #{far.Id} ({sideFt:F0} ft)");
        Expect(["limit=8.75 yield=SD1 warn=[]", "limit=- yield=- warn=[]"], OnePass(line.Layout, onLine, joining));
    }

    /// <summary>
    /// A B738 rolling along the arrival's line at 10 kt with a B738 at rest 250 ft ahead on its route, nose the same way, in
    /// each resting phase.
    /// </summary>
    [Theory]
    [InlineData("parked", "limit=8.75 yield=RST warn=[]", "limit=- yield=- warn=[]")]
    [InlineData("holding after its push", "limit=8.75 yield=RST warn=[]", "limit=- yield=- warn=[]")]
    [InlineData("holding in position", "limit=8.75 yield=RST warn=[]", "limit=- yield=- warn=[]")]
    public void TaxiRest_AheadOnTheTaxiersRoute_TaxierSlowsAndYields(string rest, string taxierOutcome, string restingOutcome)
    {
        if (ArrivalLine() is not { } line)
        {
            return;
        }

        AircraftState taxier = OnTheLine(line, "UP1", FirstAlongFt, TaxiKts);
        (LatLon at, int k) = AlongLine(line, FirstAlongFt + 250.0);
        AircraftState resting = Taxier("RST", at, new TaxiSetup(SegmentBearing(line.Segments[k]), 0.0, null, "B738"));
        resting.Phases = new PhaseList();
        resting.Phases.Add(RestPhase(rest));
        resting.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        Expect([taxierOutcome, restingOutcome], OnePass(line.Layout, taxier, resting));
    }

    /// <summary>
    /// A B738 pushed 60 ft off SFO's D3 onto its push track, and an E75L at 8 kt 190 ft further along that track facing it: a
    /// plain taxier, the same 139 ft to the side, a runway crosser, or a live-traffic shadow.
    /// </summary>
    [Theory]
    [InlineData("taxier head-on", "limit=0.00 yield=ARR warn=[]", "limit=6.75 yield=- warn=[]")]
    [InlineData("taxier abeam", "limit=- yield=- warn=[]", "limit=- yield=- warn=[]")]
    [InlineData("runway crosser head-on", "limit=0.00 yield=ARR warn=[]", "limit=- yield=- warn=[]")]
    [InlineData("shadow head-on", "limit=0.00 yield=ARR warn=[]", "limit=- yield=- warn=[]")]
    public void PushMover_OffSfoD3_PusherStopsUnlessAbeam(string mover, string pusherOutcome, string moverOutcome)
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = PusherOff(stand, push);
        AircraftState other = MoverAhead(layout, pusher.Position, push, mover);
        Expect([pusherOutcome, moverOutcome], OnePass(layout, pusher, other));
    }

    /// <summary>
    /// YAAT-4147: a C172 with no route rolling at 10 kt across the alley off SFO's D3, and a B738 tow under way 90 ft to its left
    /// and 130 ft ahead pushing across its heading: judged by the mover's extrapolated sweep (a straight line along its heading out to
    /// 800 ft) against the tow's swept path, the tow's live pose is already in the zone, so the mover gives way to the pushback at
    /// its last clear sample and the tow is not limited.
    /// </summary>
    [Fact]
    public void PushMover_RoutelessMoverCrossingAMovedTowsPath_ItsExtrapolatedSweepHoldsIt()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (AircraftState mover, AircraftState tow) = RoutelessPairOffSfoD3(layout, RoutelessTowAbeamFt);
        Expect(["limit=- yield=- warn=[]", "limit=8.88 yield=PSH warn=[]"], OnePass(layout, tow, mover));
        Assert.Contains(
            _passLog,
            l =>
                l.Contains("[PushSweep] PSH/ARR: zone entry", StringComparison.Ordinal)
                && l.EndsWith("ARR holds (the other is in the zone)", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// YAAT-4147: the crossing of <see cref="PushTaxier_TaxierCrossingAMovedTowsPath_TaxierHoldsAtItsLastClearSampleThenGoes"/> with the
    /// CRJ200 a FOLLOWG follower driving the same one-edge route: judged by its driven route's swept path, it holds at its last
    /// clear sample as the routed taxier does, and the push is not limited.
    /// </summary>
    [Fact]
    public void PushMover_FollowerCrossingAMovedTowsPath_ItsDrivenRouteHoldsIt()
    {
        if (CrossingStage() is not { } stage)
        {
            return;
        }

        AircraftState follower = FollowerTo(stage.Layout, Project(stage.Across, stage.Push + 120.0, HeldShortFt), stage.Push + 120.0, stage.Beyond);
        Assert.NotNull(FollowingPhase.DrivenRouteOf(follower));
        Expect(["limit=- yield=- warn=[]", "limit=6.12 yield=PSH warn=[]"], OnePass(stage.Layout, stage.Pusher, follower));
        Assert.Contains(
            _passLog,
            l => l.EndsWith("zone entry 7.5ft/10.0ft along, last clear 5.0ft/5.0ft, ARR holds (tow under way)", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// YAAT-4147: a C172 crossing SFO's 01L on G at 10 kt from its entry bar, its crossing slice built, and a B738 tow 120 ft to its
    /// left and 100 ft ahead pushing across its path: judged by the crosser's path ahead against the tow's swept path, the tow
    /// holds (a runway crosser is never held for a tow) and the crosser is not limited.
    /// </summary>
    [Fact]
    public void PushMover_RunwayCrosserWithItsPathAhead_TheTowHoldsForItsSweptPath()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        AircraftState crosser = CrosserOnSfoG(layout);
        double crossDeg = crosser.TrueHeading.Degrees;
        LatLon onItsPath = Project(crosser.Position, crossDeg, CrosserTowAheadFt);
        AircraftState tow = TowAcross(Project(onItsPath, crossDeg - 90.0, CrosserTowAbeamFt), crossDeg + 90.0);
        Expect(["limit=3.51 yield=CROSS warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, tow, crosser));
        Assert.Contains(
            _passLog,
            l =>
                l.Contains("[PushSweep] PSH/CROSS: zone entry", StringComparison.Ordinal)
                && l.EndsWith("PSH holds (never held for a tow)", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// YAAT-4147: the routeless mover of <see cref="PushMover_RoutelessMoverCrossingAMovedTowsPath_ItsExtrapolatedSweepHoldsIt"/> as a
    /// live-traffic shadow, the tow 110 ft to the left of its line: judged by its extrapolated sweep, the tow holds (a shadow never yields) and
    /// no limit is written on the shadow.
    /// </summary>
    [Fact]
    public void PushMover_MovingShadowCrossingAMovedTowsPath_TheTowHoldsAndTheShadowIsNeverLimited()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (AircraftState shadow, AircraftState tow) = RoutelessPairOffSfoD3(layout, ShadowTowAbeamFt);
        shadow.LiveTraffic = new AircraftLiveTraffic();
        Expect(["limit=2.75 yield=ARR warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, tow, shadow));
        Assert.Null(shadow.Ground.SpeedLimit);
        Assert.Contains(
            _passLog,
            l =>
                l.Contains("[PushSweep] PSH/ARR: zone entry", StringComparison.Ordinal)
                && l.EndsWith("PSH holds (never held for a tow)", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// YAAT-4147: the routeless mover and moved tow of <see cref="PushMover_RoutelessMoverCrossingAMovedTowsPath_ItsExtrapolatedSweepHoldsIt"/>
    /// run pass by pass, the mover flown as physics flies it (<see cref="AdvanceAsPhysics"/>): held to a stop short of the tow's
    /// swept path, it comes to rest and its commanded speed is cleared, so nothing speeds it back up. On every pass after, the pair
    /// is still judged by the swept paths, the mover the holder, until the tow clears the zone and the mover is released.
    /// </summary>
    [Fact]
    public void PushMover_RoutelessMoverHeldToAStop_StaysJudgedBySweptPathsUntilTheTowClears()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        (AircraftState mover, AircraftState tow) = RoutelessPairOffSfoD3(layout, RoutelessTowAbeamFt);
        mover.Targets.TargetSpeed = RoutelessKts;
        double pushDeg = tow.Ground.PushbackTrueHeading?.Degrees ?? throw new InvalidOperationException("the tow has no push heading");
        var towRun = new RunMover(tow, PushKts, pushDeg);
        double moverDeg = mover.TrueHeading.Degrees;
        int stoppedPasses = 0;
        string[]? releaseLog = null;
        for (int pass = 0; (pass < HeldRunPasses) && (releaseLog is null); pass++)
        {
            bool stopped = mover.Targets.TargetSpeed is null;
            var log = new List<string>();
            GroundConflictDetector.ApplySpeedLimits([tow, mover], layout, PassSeconds, log.Add);
            Advance(towRun);
            AdvanceAsPhysics(mover, moverDeg);
            if (!stopped)
            {
                continue;
            }

            if (mover.Ground.SpeedLimit is null)
            {
                releaseLog = [.. log];
                break;
            }

            Assert.True(
                log.Any(l =>
                    l.Contains("[PushSweep] PSH/ARR: zone entry", StringComparison.Ordinal) && l.Contains("ARR holds (", StringComparison.Ordinal)
                ),
                $"pass {pass}: the held mover left the swept paths: {string.Join(" | ", log)}"
            );
            stoppedPasses++;
        }

        _output.WriteLine($"stopped passes: {stoppedPasses}");
        Assert.True(stoppedPasses > 0, "the mover was never held to a stop, or was released the first pass it stood stopped");
        Assert.NotNull(releaseLog);
        Assert.True(
            releaseLog.Any(l => l.EndsWith("[PushSweep] PSH/ARR: swept paths share no zone, no limit", StringComparison.Ordinal)),
            $"the stopped mover was released without the swept paths parting: {string.Join(" | ", releaseLog)}"
        );
    }

    /// <summary>
    /// YAAT-4147: a CRJ200 pull under way off D3, and a live-traffic shadow CRJ200 at 8 kt square toward the pull track ahead of
    /// the tug: a crossing pair judged by the swept paths (the shadow's extrapolated sweep against the pull's), not the crossing
    /// rules: the tow holds (a shadow never yields) and no limit is written on the shadow.
    /// </summary>
    [Fact]
    public void PullMover_MovingShadowCrossingAMovedPullsPath_TheTowHoldsAndTheShadowIsNeverLimited()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState puller = MovedPuller(stand, push, PullOffFt, LongPushLeftFt, CrossingType);
        LatLon at = Project(Project(puller.Position, push, PullShadowAlongFt), push - 90.0, PullCrossAbeamFt);
        AircraftState shadow = Taxier("ARR", at, new TaxiSetup(push + 90.0, MoverKts, null, CrossingType));
        shadow.LiveTraffic = new AircraftLiveTraffic();
        Expect(["limit=3.06 yield=ARR warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, puller, shadow));
        Assert.Null(shadow.Ground.SpeedLimit);
        Assert.Contains(
            _passLog,
            l =>
                l.Contains("[PushSweep] TUG/ARR: zone entry", StringComparison.Ordinal)
                && l.EndsWith("TUG holds (never held for a tow)", StringComparison.Ordinal)
        );
        Assert.DoesNotContain(_passLog, l => l.Contains("[Crossing]", StringComparison.Ordinal));
    }

    /// <summary>
    /// A B738 pushed off SFO's D3 with 20 ft of its push left, and an E75L at 8 kt 196 ft further along the push track rolling
    /// away along it on its route: the two swept paths never meet, so the push keeps going and neither is limited.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierAheadRollingAwayOnItsRoute_PushKeepsGoing()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = PusherNearItsEnd(stand, push, PushLeftFt);
        AircraftState taxier = RoutedTaxier(layout, Project(pusher.Position, push, 196.0), push, push, "E75L");
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, pusher, taxier));
    }

    /// <summary>
    /// A B738 pushed off SFO's D3, the tow under way (it has moved), with 400 ft of its push left, and a CRJ200 at 8 kt routed
    /// across the push track just beyond the tail, its nose 30 deg off its route: the swept paths share a zone 7.5 ft along the
    /// push and 10 ft along the taxier's path, and the tow under way goes, so the taxier gives way to the pushback, braking to stop
    /// at its last clear sample 5 ft along (6.12 kt, the stop curve floored at its braking floor) and showing the push as what it
    /// yields to; the push is not limited. Staged again with 20 ft of the push left and the taxier past the track, rolling away
    /// from it, neither is limited.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierCrossingAMovedTowsPath_TaxierHoldsAtItsLastClearSampleThenGoes()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        LatLon across = Project(Project(pusher.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
        GroundNode beyond = RouteNodeToward(layout, across, push + 90.0);
        AircraftState crossing = RoutedTaxierTo(Project(across, push + 120.0, HeldShortFt), push + 120.0, beyond, CrossingType);
        Expect(["limit=- yield=- warn=[]", "limit=6.12 yield=PSH warn=[]"], OnePass(layout, pusher, crossing));
        Assert.Contains(
            _passLog,
            l => l.EndsWith("zone entry 7.5ft/10.0ft along, last clear 5.0ft/5.0ft, ARR holds (tow under way)", StringComparison.Ordinal)
        );
        Assert.Contains(_passLog, l => l.EndsWith("ARR: give way to pushback PSH, stop at 5.0ft along, limit=6.12kt", StringComparison.Ordinal));

        AircraftState resumed = MovedPusher(stand, push, PushLeftFt);
        LatLon past = Project(Project(resumed.Position, push, CrossAlongFt), push + 90.0, CrossAbeamFt);
        AircraftState gone = RoutedTaxierTo(past, GeoMath.BearingTo(past, beyond.Position), beyond, CrossingType);
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, resumed, gone));
    }

    /// <summary>
    /// The crossing of <see cref="PushTaxier_TaxierCrossingAMovedTowsPath_TaxierHoldsAtItsLastClearSampleThenGoes"/> with the tow
    /// slowed to 2 kt and the CRJ200 to 6 kt: the keys would hold the taxier (the tow is under way), and it could stop by its zone
    /// entry 10 ft along (a firm-braking stop of about 6.1 ft), but not by its last clear sample 5 ft along, where its hold would
    /// stop it; the tow can stop by its own. So the taxier goes and the tow holds at its last clear sample.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierCannotStopByItsLastClearSample_ItGoesAndTheTowHolds()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        pusher.IndicatedAirspeed = SlowTowKts;
        LatLon across = Project(Project(pusher.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
        GroundNode beyond = RouteNodeToward(layout, across, push + 90.0);
        AircraftState crossing = RoutedTaxierTo(Project(across, push + 120.0, HeldShortFt), push + 120.0, beyond, CrossingType);
        crossing.IndicatedAirspeed = StopsShortOfEntryKts;
        Assert.Equal((crossing, "tow under way"), GroundConflictDetector.TugMoverHolder(pusher, 7.5, crossing, 10.0));
        string[] outcomes = OnePass(layout, pusher, crossing);
        Assert.Contains(
            _passLog,
            l =>
                l.EndsWith("zone entry 7.5ft/10.0ft along, last clear 5.0ft/5.0ft, PSH holds (cannot stop before the zone)", StringComparison.Ordinal)
        );
        Expect(["limit=1.85 yield=ARR warn=[]", "limit=- yield=- warn=[]"], outcomes);
    }

    /// <summary>
    /// A B738 pushed off SFO's D3, the tow under way, with 400 ft of its push left, and a CRJ200 at 8 kt routed straight across
    /// the push track, its nose 30 deg off its route, run pass by pass: the taxier gives way to the pushback at its last clear
    /// sample, so its own side of the zone never begins at its pose (its entry stays above 0) and the pair is never handed back,
    /// even while the push itself is in the zone; the push goes through, and once the swept paths share no zone the taxier rolls
    /// on and crosses the track behind it (pass 252, the push 320.5 ft along).
    /// </summary>
    [Fact]
    public void PushTaxier_HeldTaxierOverManyPasses_StaysShortUntilThePushIsPastThenCrosses()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        LatLon start = pusher.Position;
        LatLon across = Project(Project(start, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
        GroundNode beyond = RouteNodeToward(layout, across, push + 90.0);
        AircraftState taxier = RoutedTaxierTo(across, push + 120.0, beyond, CrossingType);
        RunMover[] movers = [new RunMover(pusher, PushKts, push), new RunMover(taxier, MoverKts, push + 120.0)];
        int crossedAt = -1;
        double pushAlongWhenCrossed = 0.0;
        for (int pass = 0; (pass < ManyPasses) && (crossedAt < 0); pass++)
        {
            string[] log = RunPass(layout, movers, null);
            Assert.All(ZoneEntries(log), e => Assert.True(e.TaxierFt > 0.0, $"pass {pass}: the taxier's zone entry is {e.TaxierFt:F1} ft"));
            Assert.DoesNotContain(log, l => l.Contains("left to the pushback rules", StringComparison.Ordinal));
            if (CrossTrackFt(start, push, taxier.Position) > 0.0)
            {
                crossedAt = pass;
                pushAlongWhenCrossed = AlongTrackFt(start, push, pusher.Position);
            }
        }

        _output.WriteLine($"crossed at pass {crossedAt}, the push {pushAlongWhenCrossed:F1} ft along");
        Assert.Equal(252, crossedAt);
        Assert.Equal(320.5, Math.Round(pushAlongWhenCrossed, 1));
    }

    /// <summary>
    /// The physics relation of a tug move against a routed taxier: a B738 towed at 3 kt 1 ft short of the zone cannot stop at the
    /// towbar rate (its floor this pass is above the towbar braking curve), so it goes and the E75L, 400 ft out at 8 kt, holds;
    /// and an E75L at 15 kt 5 ft short of the zone cannot stop, so a B738 tow at rest holds for it.
    /// </summary>
    [Fact]
    public void TugMoverHolder_TheOneThatCannotStop_Goes()
    {
        AircraftState tug = Taxier("PSH", new LatLon(37.6, -122.4), new TaxiSetup(0.0, 3.0, null, "B738"));
        AircraftState taxier = Taxier("ARR", new LatLon(37.61, -122.4), new TaxiSetup(0.0, MoverKts, null, "E75L"));
        Assert.Equal((taxier, "cannot stop before the zone"), GroundConflictDetector.TugMoverHolder(tug, 1.0, taxier, 400.0));

        AircraftState resting = Taxier("PSH", new LatLon(37.6, -122.4), new TaxiSetup(0.0, 0.0, null, "B738"));
        AircraftState fast = Taxier("ARR", new LatLon(37.61, -122.4), new TaxiSetup(0.0, 15.0, null, "E75L"));
        Assert.Equal((resting, "cannot stop before the zone"), GroundConflictDetector.TugMoverHolder(resting, 50.0, fast, 5.0));
    }

    /// <summary>
    /// A reversal still in its dwell: the tow's push ran to its end and its pull has not moved the aircraft yet. The tow is still
    /// under way, so against an E75L taxiing at 8 kt it goes and the taxier holds.
    /// </summary>
    [Fact]
    public void TugMoverHolder_ReversalInItsDwell_TheTowIsStillUnderWay()
    {
        var at = new LatLon(37.6, -122.4);
        AircraftState tug = Taxier("PSH", at, new TaxiSetup(0.0, 0.0, null, "B738"));
        tug.Phases = new PhaseList();
        tug.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 50.0),
                PlannedEnd = Project(at, 180.0, 50.0),
                ContinuesIntoNextMove = true,
                ContinuesStandPushOff = false,
            }
        );
        tug.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Pull, 50.0),
                PlannedEnd = at,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(tug, ActiveRunways.Empty);
        tug.Phases.Start(ctx);
        tug.Phases.AdvanceToNext(ctx);
        Assert.False(Assert.IsType<PushbackPhase>(tug.Phases.CurrentPhase).HasMoved);
        AircraftState taxier = Taxier("ARR", Project(at, 90.0, 300.0), new TaxiSetup(270.0, MoverKts, null, "E75L"));
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        Assert.Equal((taxier, "tow under way"), GroundConflictDetector.TugMoverHolder(tug, 100.0, taxier, 200.0));
    }

    /// <summary>
    /// A B738 pushed off SFO's D3, the tow under way, and a CRJ200 routed across the push track right behind its tail, its outline
    /// already over the push's path: the zone begins at both live poses, so the swept paths do not judge
    /// the pair and the pushback rules do, as before.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierAlreadyInThePushPath_LeftToThePushbackRules()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        GroundNode beyond = RouteNodeToward(layout, Project(Project(pusher.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt), push + 90.0);
        LatLon behind = Project(pusher.Position, push, InPathAlongFt);
        AircraftState taxier = RoutedTaxierTo(behind, GeoMath.BearingTo(behind, beyond.Position), beyond, CrossingType);
        Expect(["limit=0.00 yield=ARR warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, pusher, taxier));
        Assert.Contains(
            _passLog,
            l => l.Contains("zone entry 0.0ft/0.0ft along, both live poses are in the zone, left to the pushback rules", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// A B738 pushed off SFO's D3, the tow under way, and a CRJ200 creeping at 2 kt across the push track 140 ft beyond the
    /// pusher, its nose 30 deg off its route and its outline already over the push's path while the push is still short of it:
    /// the keys would hold the taxier (the tow is under way), but its live pose is already in the zone, so it goes and the tow
    /// holds at its last clear sample, braking onto it.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierAlreadyInTheZone_ItGoesAndTheTowHoldsAtItsLastClearSample()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        GroundNode beyond = RouteNodeToward(layout, Project(Project(pusher.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt), push + 90.0);
        LatLon inPath = Project(pusher.Position, push, HolderInZoneAlongFt);
        AircraftState taxier = RoutedTaxierTo(inPath, push + 120.0, beyond, CrossingType);
        taxier.IndicatedAirspeed = CreepKts;
        Expect(["limit=3.91 yield=ARR warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, pusher, taxier));
        Assert.Contains(_passLog, l => l.EndsWith("PSH holds (the other is in the zone)", StringComparison.Ordinal));
        Assert.Contains(_passLog, l => l.Contains("PSH: pushback zone hold for ARR, stop at 15.0ft along, limit=3.91kt", StringComparison.Ordinal));
    }

    /// <summary>
    /// An E75L creeping off SFO's 28L onto T at 1.5 kt, its nose 30 deg off its route, and a B738 towed at 3 kt from 190 ft to the
    /// side of it, pushed obliquely across T ahead of it, run pass by pass until the swept paths no longer share a zone: a
    /// vacating aircraft is never held for a tow, so the tow holds, braking to its last clear sample and stopping there at 0 kt
    /// on a priority edge with the taxier as what it yields to; it stays held while the taxier's own pose is in the zone (the goer
    /// passing through), through the end of the taxier's vacating rank, and is never handed back to the pushback rules; once the
    /// paths no longer meet it resumes.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierVacatingARunway_TheTowHoldsUntilThePathsNoLongerMeetThenResumes()
    {
        if (StageCarveOut() is not { } run)
        {
            return;
        }

        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        int stoppedAt = -1;
        int clearAt = -1;
        int inZonePastVacating = 0;
        for (int pass = 0; (pass < ManyPasses) && (clearAt < 0); pass++)
        {
            bool vacating = RunwayOccupancy.IsVacating(run.Vacating, AircraftBody.Of("E75L"), runway, run.Layout);
            string[] log = RunPass(run.Layout, run.Movers, null);
            Assert.DoesNotContain(log, l => l.Contains("left to the pushback rules", StringComparison.Ordinal));
            string[] zones = [.. log.Where(l => l.Contains("PSH/ARR: zone entry", StringComparison.Ordinal))];
            Assert.All(zones, l => Assert.Contains(", PSH holds (", l, StringComparison.Ordinal));
            if (!vacating && zones.Any(l => l.EndsWith("PSH holds (the other is in the zone)", StringComparison.Ordinal)))
            {
                inZonePastVacating++;
            }

            if ((stoppedAt < 0) && log.Any(IsZoneStop))
            {
                stoppedAt = pass;
            }
            else if ((stoppedAt >= 0) && (zones.Length == 0))
            {
                clearAt = pass;
            }
        }

        for (int pass = 0; pass < ResumePasses; pass++)
        {
            RunPass(run.Layout, run.Movers, null);
        }

        Assert.True(inZonePastVacating > 0, "the tow must stay held (the other is in the zone) after the taxier's vacating rank lapses");
        string resumed = $"stopped {stoppedAt}, clear {clearAt}: {GroundTrace.OutcomeOf(run.Tow)} gs={run.Tow.GroundSpeed:F2}";
        _output.WriteLine(resumed);
        Assert.Equal("stopped 64, clear 182: limit=- yield=- warn=[] gs=1.00", resumed);
    }

    /// <summary>
    /// The tow of the vacating case at rest at its 0 kt zone stop, with a B738 resting off a stand alongside it (holding after its
    /// push) inside the pair's floor of the tow's pose, so the same pass stops the tow beside it too: the zone stop vetoes the
    /// finish short, so the pass ends with no push hold and no finish short; the same pass without the taxier starts the hold
    /// for the resting aircraft.
    /// </summary>
    [Fact]
    public void PushTaxier_TowsZoneStop_VetoesTheFinishShortBesideAnAircraftRestingOffAStand()
    {
        if (StageCarveOut() is not { } run)
        {
            return;
        }

        bool stopped = false;
        for (int pass = 0; (pass < ManyPasses) && !stopped; pass++)
        {
            bool zoneStop = RunPass(run.Layout, run.Movers, null).Any(IsZoneStop);
            stopped = zoneStop && (run.Tow.GroundSpeed <= 0.0);
        }

        Assert.True(run.Tow.GroundSpeed <= 0.0, $"the tow must reach its 0 kt zone stop, gs={run.Tow.GroundSpeed:F2}");

        AircraftState beside = Taxier(
            "OBS",
            Project(run.Tow.Position, run.TravelDeg + 90.0, ObsBesideFt),
            new TaxiSetup(run.Tow.TrueHeading.Degrees, 0.0, null, "B738")
        );
        beside.Phases = new PhaseList();
        beside.Phases.Add(new HoldingAfterPushbackPhase());
        beside.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        var resting = new RunMover(beside, 0.0, 0.0);
        string[] vetoed = RunPass(run.Layout, [.. run.Movers, resting], null);
        Assert.Contains(vetoed, IsZoneStop);
        Assert.Contains(
            vetoed,
            l => l.Contains("PSH→OBS: tug move fouls", StringComparison.Ordinal) && l.EndsWith("limit=0.00kt", StringComparison.Ordinal)
        );
        Assert.Equal("limit=0.00 yield=OBS warn=[]", GroundTrace.OutcomeOf(run.Tow));
        Assert.Null(run.Tow.Ground.TowPushHold);
        Assert.Null(run.Tow.Ground.TowFinishesShortFor);

        RunPass(run.Layout, [run.Movers[0], resting], null);
        Assert.Equal("OBS", run.Tow.Ground.TowPushHold?.Blocker);
    }

    /// <summary>Whether a detector log line is the tow's zone hold for the vacating taxier at a stop (0 kt).</summary>
    private static bool IsZoneStop(string line) =>
        line.Contains("PSH: pushback zone hold for ARR", StringComparison.Ordinal) && line.EndsWith("limit=0.00kt", StringComparison.Ordinal);

    /// <summary>The vacating case: the layout, the tow, the vacating taxier, the two as movers, and the bearing the tow goes on.</summary>
    private sealed record CarveOutRun(AirportGroundLayout Layout, AircraftState Tow, AircraftState Vacating, RunMover[] Movers, double TravelDeg);

    /// <summary>
    /// An E75L "ARR" given TAXI T A T6A @E9 at SFO's 28L bar on T, put back <see cref="OnTheRunwayFt"/> onto the runway creeping at
    /// <see cref="VacatingKts"/> with its nose 30 deg off its route, so it is vacating 28L, and a B738 "PSH" towed from
    /// <see cref="TowAbeamFt"/> to its side, pushed at 45 deg across T ahead of it; null when SFO is missing.
    /// </summary>
    private CarveOutRun? StageCarveOut()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return null;
        }

        AircraftState vacating = SfoGroundHarness.SpawnAtHoldShort(ground, "ARR", "E75L", ("28L", "T", "B"));
        Send(ground.Engine, "ARR", "TAXI T A T6A @E9");
        double headingDeg = vacating.TrueHeading.Degrees;
        vacating.Position = Project(vacating.Position, headingDeg + 180.0, OnTheRunwayFt);
        vacating.IndicatedAirspeed = VacatingKts;
        vacating.TrueHeading = new TrueHeading(headingDeg - 30.0);
        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        Assert.True(RunwayOccupancy.IsVacating(vacating, AircraftBody.Of("E75L"), runway, ground.Layout), "the taxier must be vacating 28L");
        double travelDeg = headingDeg - 45.0;
        AircraftState tow = TowAcross(Project(Project(vacating.Position, headingDeg, TowAheadFt), headingDeg + 90.0, TowAbeamFt), travelDeg);
        RunMover[] movers = [new RunMover(tow, PushKts, travelDeg), new RunMover(vacating, VacatingKts, headingDeg - 30.0)];
        return new CarveOutRun(ground.Layout, tow, vacating, movers, travelDeg);
    }

    /// <summary>
    /// A B738 pushed off SFO's D3 with 20 ft of its push left, and an E75L at 8 kt 160 ft along and 110 ft to the side of the
    /// push track, closing on the push within 90 deg but routed away from the track: it is already past the push's swept area,
    /// so it keeps going, and the push is not held for it either.
    /// </summary>
    [Fact]
    public void PushTaxier_TaxierPastThePushRoutedAway_TaxierKeepsGoing()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = PusherNearItsEnd(stand, push, PushLeftFt);
        LatLon at = Project(Project(pusher.Position, push, 160.0), push + 90.0, 110.0);
        AircraftState taxier = RoutedTaxier(layout, at, push + 135.0, push + 135.0, "E75L");
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, pusher, taxier));
    }

    /// <summary>
    /// A B738 pulled nose first along D3's push track, 100 ft off the stand with 200 ft to go, and an E75L at 8 kt 150 ft
    /// ahead facing it.
    /// </summary>
    [Fact]
    public void PullTaxier_HeadOnOffSfoD3_BothLimited()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        LatLon at = Project(stand.Position, push, 100.0);
        AircraftState puller = Taxier("TUG", at, new TaxiSetup(push, 2.0, null, "B738"));
        puller.Phases = new PhaseList();
        puller.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Pull, PullFt),
                PlannedEnd = Project(at, push, PullFt),
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        puller.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        AircraftState mover = Taxier("ARR", Project(at, push, 150.0), new TaxiSetup(push + 180.0, MoverKts, null, "E75L"));
        Expect(["limit=0.00 yield=- warn=[]", "limit=6.12 yield=- warn=[]"], OnePass(layout, puller, mover));
    }

    /// <summary>
    /// A B738 pulled nose first along D3's push track, its tow under way, 100 ft off the stand with 20 ft of its pull left, and
    /// an E75L at 8 kt 160 ft along and 110 ft to the side of the pull track, closing on the pull within 90 deg but routed away
    /// from the track: the two swept paths never meet, so neither is limited, by the swept call or by any crossing rule.
    /// </summary>
    [Fact]
    public void PullTaxier_TaxierPastThePullRoutedAway_NeitherLimited()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState puller = MovedPuller(stand, push, PullOffFt, PushLeftFt, "B738");
        LatLon at = Project(Project(puller.Position, push, 160.0), push + 90.0, 110.0);
        AircraftState taxier = RoutedTaxier(layout, at, push + 135.0, push + 135.0, "E75L");
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, puller, taxier));
        Assert.Contains(_passLog, l => l.EndsWith("TUG/ARR: swept paths share no zone, no limit", StringComparison.Ordinal));
    }

    /// <summary>
    /// A CRJ200 pulled nose first along D3's push track, the tow under way, with 400 ft of its pull left, and a CRJ200 at 8 kt
    /// routed across the pull track ahead of the tug, 120 ft along and 110 ft to the side, its nose 30 deg off its route (rolling
    /// in its turn, so it has no hold for the tow): the swept paths share a zone 7.5 ft along the pull and 14.9 ft along the
    /// taxier's path, neither live pose in it, and the tow under way goes (<see cref="GroundConflictDetector.TugMoverHolder"/>),
    /// so the taxier gives way at its last clear sample 10 ft along (6.25 kt) and the pull is not limited, where before the
    /// crossing rules' proximity trail limited both.
    /// </summary>
    [Fact]
    public void PullTaxier_TaxierCrossingAMovedPullsPath_HolderStopsAtItsLastClearSample()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);

        AircraftState puller = MovedPuller(stand, push, PullOffFt, LongPushLeftFt, CrossingType);
        LatLon across = Project(Project(puller.Position, push, PullCrossAlongFt), push - 90.0, PullCrossAbeamFt);
        GroundNode beyond = RouteNodeToward(layout, across, push + 90.0);
        AircraftState crossing = RoutedTaxierTo(Project(across, push + 120.0, HeldShortFt), push + 120.0, beyond, CrossingType);
        Expect(["limit=- yield=- warn=[]", "limit=6.25 yield=TUG warn=[]"], OnePass(layout, puller, crossing));
        Assert.Contains(
            _passLog,
            l =>
                l.EndsWith(
                    "[PushSweep] TUG/ARR: zone entry 7.5ft/14.9ft along, last clear 5.0ft/10.0ft, ARR holds (tow under way)",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(_passLog, l => l.EndsWith("ARR: give way to pushback TUG, stop at 10.0ft along, limit=6.25kt", StringComparison.Ordinal));
        Assert.DoesNotContain(_passLog, l => l.Contains("[Crossing]", StringComparison.Ordinal));
    }

    /// <summary>
    /// A CRJ200 whose push ran to its end and whose pull, nose first along D3's push track, is still in its dwell (it has not moved
    /// the aircraft, 0 kt), and a CRJ200 at 8 kt routed across the pull track ahead of the tug, staged as in
    /// <see cref="PullTaxier_TaxierCrossingAMovedPullsPath_HolderStopsAtItsLastClearSample"/>: the dwell is a running tug move,
    /// so the swept paths judge the pair, not the crossing rules: the tow at 0 kt can stop by its last clear sample and the
    /// taxier at 8 kt cannot stop by its own, so the tow holds, stopping 5 ft along (1.85 kt, its towbar floor), and the taxier
    /// goes.
    /// </summary>
    [Fact]
    public void PullTaxier_PullInItsReversalDwell_JudgedBySweptPaths()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);

        AircraftState puller = PullerInItsDwell(Project(stand.Position, push, PullOffFt), push, CrossingType);
        LatLon across = Project(Project(puller.Position, push, PullCrossAlongFt), push - 90.0, PullCrossAbeamFt);
        GroundNode beyond = RouteNodeToward(layout, across, push + 90.0);
        AircraftState crossing = RoutedTaxierTo(Project(across, push + 120.0, HeldShortFt), push + 120.0, beyond, CrossingType);
        Expect(["limit=1.85 yield=ARR warn=[]", "limit=- yield=- warn=[]"], OnePass(layout, puller, crossing));
        Assert.Contains(
            _passLog,
            l =>
                l.EndsWith(
                    "[PushSweep] TUG/ARR: zone entry 7.5ft/14.9ft along, last clear 5.0ft/10.0ft, TUG holds (cannot stop before the zone)",
                    StringComparison.Ordinal
                )
        );
        Assert.Contains(_passLog, l => l.EndsWith("TUG: pushback zone hold for ARR, stop at 5.0ft along, limit=1.85kt", StringComparison.Ordinal));
        Assert.DoesNotContain(_passLog, l => l.Contains("[Crossing]", StringComparison.Ordinal));
    }

    /// <summary>
    /// Bare PUSHes off SFO's F6 and F7 in the same second, each its stand's usual type, run until F7 holds after its push and F6
    /// rests held in its own: push against push, then push against an aircraft holding after its push.
    /// </summary>
    [Fact]
    public void PushPush_F6AndF7InTheSameSecond_F6HoldsForF7()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState first = AtStand(ground, "UAL301", "F6", null);
        AircraftState second = AtStand(ground, "UAL302", "F7", null);
        var trace = new GroundTrace(ground.Engine, "UAL301", "UAL302");
        Send(ground.Engine, "UAL301", "PUSH");
        Send(ground.Engine, "UAL302", "PUSH");
        bool held = trace.Tick(
            PushBudgetSeconds,
            () =>
                (second.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
                && (first.Phases?.CurrentPhase is PushbackPhase)
                && (first.GroundSpeed <= TugReleasePhase.AtRestKts)
                && (first.Ground.SpeedLimit is <= 0.0)
                && (first.Ground.TowPushHold is { Announced: true })
        );
        Assert.True(held, "F6 never came to rest held in its push while F7 holds after its own");
        Expect(
            ["limit=0.00 yield=UAL302 warn=[UAL301 holding its push for UAL302]", "limit=- yield=- warn=[]"],
            [trace.LeastOf("UAL301"), trace.LeastOf("UAL302")]
        );
    }

    /// <summary>A bare PUSH off SFO's F6 with F7 parked on its stand, each its stand's usual type, run until F6 holds after it.</summary>
    [Fact]
    public void PushRest_F6PastF7Parked_NoConflict()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState first = AtStand(ground, "UAL301", "F6", null);
        AtStand(ground, "UAL302", "F7", null);
        var trace = new GroundTrace(ground.Engine, "UAL301", "UAL302");
        Send(ground.Engine, "UAL301", "PUSH");
        bool done = trace.Tick(PushBudgetSeconds, () => first.Phases?.CurrentPhase is HoldingAfterPushbackPhase);
        Assert.True(done, "the push off F6 never finished");
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], [trace.LeastOf("UAL301"), trace.LeastOf("UAL302")]);
    }

    /// <summary>
    /// A B738 off SFO's D3 pushed to spot 5A and an E75L off C9 pushed to 5B in the same second, until both hold after their
    /// pushes.
    /// </summary>
    [Fact]
    public void PushPush_FiveAlleyTailToTail_NoConflict()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AircraftState north = AtStand(ground, "PSH5A", "D3", "B738");
        AircraftState south = AtStand(ground, "PSH5B", "C9", "E75L");
        var trace = new GroundTrace(ground.Engine, "PSH5A", "PSH5B");
        Send(ground.Engine, "PSH5A", "PUSH $5A");
        Send(ground.Engine, "PSH5B", "PUSH $5B");
        bool done = trace.Tick(
            PushBudgetSeconds,
            () => (north.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && (south.Phases?.CurrentPhase is HoldingAfterPushbackPhase)
        );
        Assert.True(done, "the two pushes never both finished");
        Expect(["limit=- yield=- warn=[]", "limit=- yield=- warn=[]"], [trace.LeastOf("PSH5A"), trace.LeastOf("PSH5B")]);
    }

    /// <summary>
    /// SFO's D3 aircraft pushed into the alley and holding there; D2 is then given PUSH $5A and waits on its stand for it 30 s,
    /// and the D3 aircraft is then given TAXI A: the waiting push against the aircraft starting to taxi through its path.
    /// </summary>
    [Fact]
    public void WaitingPush_TaxierStartingThroughItsPath_PushStaysYielding()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return;
        }

        AtStand(ground, "UAL462", "D2", "B737");
        AircraftState holder = AtStand(ground, "UAL300", "D3", "B38M");
        Send(ground.Engine, "UAL300", "PUSH");
        int pushed = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => holder.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
            PushBudgetSeconds,
            null
        );
        Assert.True(pushed > 0, "the D3 aircraft never finished its push into the alley");
        var trace = new GroundTrace(ground.Engine, "UAL462", "UAL300");
        Send(ground.Engine, "UAL462", "PUSH $5A");
        trace.Tick(30, null);
        Send(ground.Engine, "UAL300", "TAXI A");
        trace.Tick(1, null);
        Expect(["limit=0.00 yield=UAL300 warn=[]", "limit=- yield=- warn=[]"], [trace.LeastOf("UAL462"), trace.LeastOf("UAL300")]);
        Assert.Equal("limit=0.00 yield=UAL300 warn=[]", OutcomeAfter(ground.Engine, "UAL462"));
        Assert.Equal("limit=- yield=- warn=[]", OutcomeAfter(ground.Engine, "UAL300"));
    }

    /// <summary>
    /// KOAK's S1-OAK-1 room: SWA5456 on gate 29 cleared to taxi waits on its stand for SWA1905 at 27, which is then given PUSH TE:
    /// the taxi waiting on its stand against the aircraft now under a tug.
    /// </summary>
    [Fact]
    public void WaitingTaxi_BlockerThenPushed_TaxiStaysYielding()
    {
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return;
        }

        SimLogBuilder.CreateForTest(_output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(TrainingFixtures.Read(TrainingFixtures.IdA), 42, PinnedSessionStartUtc);
        var trace = new GroundTrace(engine, "SWA5456", "SWA1905");
        Send(engine, "SWA5456", "TAXI U W RWY 30");
        trace.Tick(5, null);
        Send(engine, "SWA1905", "PUSH TE");
        trace.Tick(10, null);
        Expect(["limit=0.00 yield=SWA1905 warn=[]", "limit=- yield=- warn=[]"], [trace.LeastOf("SWA5456"), trace.LeastOf("SWA1905")]);
        Assert.Equal("limit=0.00 yield=SWA1905 warn=[]", OutcomeAfter(engine, "SWA5456"));
        Assert.Equal("limit=- yield=- warn=[]", OutcomeAfter(engine, "SWA1905"));
    }

    /// <summary>A C560 taxiing on KOAK's B and a C172 behind it told FOLLOWG it, the first 30 s.</summary>
    [Fact]
    public void FollowerLead_OnKoakB_FollowerHoldsShortWithWarning()
    {
        if (FollowCornerGeometry.StartTaxiingLead(_output) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.SessionStartUtc = PinnedSessionStartUtc;
        FollowCornerGeometry.AddTaxiing((run.Engine, run.Layout), "N2FOL", "C172", (run.Chain[5], run.Chain[4]), "TAXI B W 30");
        var trace = new GroundTrace(run.Engine, run.Lead.Callsign, "N2FOL");
        Send(run.Engine, "N2FOL", $"FOLLOWG {run.Lead.Callsign}");
        trace.Tick(30, null);
        Expect(
            ["limit=- yield=- warn=[]", "limit=- yield=- warn=[N2FOL holding short runway 28R/10L at B]"],
            [trace.LeastOf(run.Lead.Callsign), trace.LeastOf("N2FOL")]
        );
    }

    /// <summary>The SFO ground harness with its scenario anchored to <see cref="PinnedSessionStartUtc"/>; null when SFO is missing.</summary>
    private SfoGround? PinnedSfoGround()
    {
        if (SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        ground.Engine.Scenario!.SessionStartUtc = PinnedSessionStartUtc;
        return ground;
    }

    private static string OutcomeAfter(SimulationEngine engine, string callsign) =>
        GroundTrace.OutcomeOf(engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is not in the world"));

    private void Expect(string[] expected, string[] actual)
    {
        for (int i = 0; i < actual.Length; i++)
        {
            _output.WriteLine($"outcome {i}: {actual[i]}");
        }

        Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), $"ACTUAL<<{string.Join(" || ", actual)}>>");
    }

    private string[] OnePass(AirportGroundLayout layout, params AircraftState[] aircraft)
    {
        _passLog.Clear();
        GroundConflictDetector.ApplySpeedLimits([.. aircraft], layout, 0, _passLog.Add);
        _passLog.ForEach(_output.WriteLine);
        return [.. aircraft.Select(GroundTrace.OutcomeOf)];
    }

    /// <summary>
    /// One pass of a multi-pass case: the detector over <paramref name="movers"/>, each line also handed to
    /// <paramref name="onLine"/> as it is logged, then each mover goes for one pass at its limit (<see cref="Advance"/>). Returns
    /// the pass's log.
    /// </summary>
    private static string[] RunPass(AirportGroundLayout layout, RunMover[] movers, Action<string>? onLine)
    {
        var log = new List<string>();
        GroundConflictDetector.ApplySpeedLimits(
            [.. movers.Select(m => m.Aircraft)],
            layout,
            PassSeconds,
            line =>
            {
                log.Add(line);
                onLine?.Invoke(line);
            }
        );
        foreach (RunMover mover in movers)
        {
            Advance(mover);
        }

        return [.. log];
    }

    /// <summary>
    /// Moves <paramref name="mover"/> for one pass along its bearing at its limit, gaining at most <see cref="GainKtsPerPass"/> and
    /// never above its free speed; a tow's phase then flies the feet it covered.
    /// </summary>
    private static void Advance(RunMover mover)
    {
        AircraftState ac = mover.Aircraft;
        double kts = Math.Min(Math.Min(mover.FreeKts, ac.GroundSpeed + GainKtsPerPass), ac.Ground.SpeedLimit ?? double.MaxValue);
        ac.IndicatedAirspeed = Math.Max(kts, 0.0);
        ac.Position = Project(ac.Position, mover.TravelDeg, ac.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0 * PassSeconds);
        if (ac.Phases?.CurrentPhase is PushbackPhase tow)
        {
            tow.OnTick(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        }
    }

    /// <summary>
    /// Moves <paramref name="ac"/> for one pass along <paramref name="travelDeg"/> as physics flies an aircraft with no phase:
    /// toward its commanded speed (<see cref="ControlTargets.TargetSpeed"/>), gaining at most <see cref="GainKtsPerPass"/>, held to
    /// its limit; a limit of 0 kt that brings it to rest clears its commanded speed (physics' arrival at a 0 kt speed limit), and
    /// with none commanded it keeps its speed under the limit, never speeding back up.
    /// </summary>
    private static void AdvanceAsPhysics(AircraftState ac, double travelDeg)
    {
        double limitKts = ac.Ground.SpeedLimit ?? double.MaxValue;
        double kts = ac.Targets.TargetSpeed is { } targetKts ? Math.Min(targetKts, ac.GroundSpeed + GainKtsPerPass) : ac.GroundSpeed;
        ac.IndicatedAirspeed = Math.Max(Math.Min(kts, limitKts), 0.0);
        if ((ac.IndicatedAirspeed <= 0.0) && (limitKts <= 0.0))
        {
            ac.Targets.TargetSpeed = null;
        }

        ac.Position = Project(ac.Position, travelDeg, ac.IndicatedAirspeed * GeoMath.FeetPerNm / 3600.0 * PassSeconds);
    }

    /// <summary>A mover of a multi-pass case: the aircraft, the speed it goes at when nothing limits it, and the bearing it goes on.</summary>
    private sealed record RunMover(AircraftState Aircraft, double FreeKts, double TravelDeg);

    /// <summary>Each swept-path zone a pass's log reports: how far along the tug's path and the taxier's it begins, feet.</summary>
    private static IEnumerable<(double TugFt, double TaxierFt)> ZoneEntries(string[] log) =>
        log.Select(l => ZoneEntryPattern().Match(l))
            .Where(m => m.Success)
            .Select(m =>
                (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))
            );

    [GeneratedRegex(@"\[PushSweep\] \S+: zone entry (\d+\.\d)ft/(\d+\.\d)ft along")]
    private static partial Regex ZoneEntryPattern();

    /// <summary>How far <paramref name="at"/> lies along the track from <paramref name="start"/> on <paramref name="trackDeg"/>, feet.</summary>
    private static double AlongTrackFt(LatLon start, double trackDeg, LatLon at) =>
        FeetBetween(start, at) * Math.Cos((GeoMath.BearingTo(start, at) - trackDeg) * Math.PI / 180.0);

    /// <summary>
    /// How far <paramref name="at"/> lies to the right of the track from <paramref name="start"/> on <paramref name="trackDeg"/>, feet.
    /// </summary>
    private static double CrossTrackFt(LatLon start, double trackDeg, LatLon at) =>
        FeetBetween(start, at) * Math.Sin((GeoMath.BearingTo(start, at) - trackDeg) * Math.PI / 180.0);

    private void Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        _output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
    }

    private static AircraftState AtStand(SfoGround ground, string callsign, string stand, string? type)
    {
        string staged = type ?? RealStandTypes.MostCommon("KSFO", stand) ?? throw new InvalidOperationException($"no stand type for {stand}");
        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, callsign, staged, stand);
        aircraft.Ground.ParkingSpot = stand;
        return aircraft;
    }

    private static Phase RestPhase(string rest) =>
        rest switch
        {
            "parked" => new AtParkingPhase(),
            "holding after its push" => new HoldingAfterPushbackPhase(),
            "holding in position" => new HoldingInPositionPhase(),
            _ => throw new ArgumentOutOfRangeException(nameof(rest), rest, "no such resting phase"),
        };

    /// <summary>A B738 straight push off <paramref name="stand"/> along <paramref name="push"/>, placed <see cref="PushedOffFt"/> along it.</summary>
    private static AircraftState PusherOff(GroundNode stand, double push)
    {
        AircraftState pusher = Taxier("PSH", stand.Position, new TaxiSetup(push + 180.0, 3.0, null, "B738"));
        pusher.Phases = new PhaseList();
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, TugMovePlanner.SimplePushbackFt(AircraftFootprint.FromType(pusher.AircraftType))),
                PlannedEnd = GeoMath.ProjectPoint(
                    stand.Position,
                    new TrueHeading(push),
                    CategoryPerformance.SimplePushbackDistanceNm(pusher.AircraftType)
                ),
                StartsAtStand = true,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty));
        pusher.Position = Project(stand.Position, push, PushedOffFt);
        pusher.Ground.PushbackTrueHeading = new TrueHeading(push);
        return pusher;
    }

    /// <summary>
    /// A B738 on a straight push off <paramref name="stand"/> along <paramref name="push"/>, placed <see cref="PushedOffFt"/> along
    /// it with <paramref name="leftFt"/> of the push still to go.
    /// </summary>
    private static AircraftState PusherNearItsEnd(GroundNode stand, double push, double leftFt)
    {
        LatLon at = Project(stand.Position, push, PushedOffFt);
        AircraftState pusher = Taxier("PSH", at, new TaxiSetup(push + 180.0, 3.0, null, "B738"));
        pusher.Phases = new PhaseList();
        pusher.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, leftFt),
                PlannedEnd = Project(at, push, leftFt),
                StartsAtStand = true,
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        pusher.Phases.Start(CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty));
        pusher.Position = at;
        pusher.Ground.PushbackTrueHeading = new TrueHeading(push);
        return pusher;
    }

    /// <summary>
    /// A B738 on a straight push off <paramref name="stand"/> along <paramref name="push"/>, its tow under way: begun
    /// <see cref="MovedFt"/> short of <see cref="PushedOffFt"/> along it and flown that far on, so the move has moved the aircraft,
    /// with <paramref name="leftFt"/> of the push still to go.
    /// </summary>
    private static AircraftState MovedPusher(GroundNode stand, double push, double leftFt)
    {
        LatLon from = Project(stand.Position, push, PushedOffFt - MovedFt);
        AircraftState pusher = Taxier("PSH", from, new TaxiSetup(push + 180.0, PushKts, null, "B738"));
        var tugMove = new PushbackPhase
        {
            Move = TugMove.Straight(PushbackLegKind.Push, leftFt + MovedFt),
            PlannedEnd = Project(from, push, leftFt + MovedFt),
            StartsAtStand = true,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };
        pusher.Phases = new PhaseList();
        pusher.Phases.Add(tugMove);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(pusher, ActiveRunways.Empty);
        pusher.Phases.Start(ctx);
        pusher.Ground.PushbackTrueHeading = new TrueHeading(push);
        pusher.Position = Project(from, push, MovedFt);
        tugMove.OnTick(ctx);
        return tugMove.HasMoved ? pusher : throw new InvalidOperationException("the staged tow has not moved");
    }

    /// <summary>
    /// An aircraft of <paramref name="type"/> "TUG" on a straight pull nose first along <paramref name="push"/> off
    /// <paramref name="stand"/>, its tow under way: begun <see cref="MovedFt"/> short of <paramref name="alongFt"/> along the push
    /// track and flown that far on, so the move has moved the aircraft, with <paramref name="leftFt"/> of the pull still to go.
    /// </summary>
    private static AircraftState MovedPuller(GroundNode stand, double push, double alongFt, double leftFt, string type)
    {
        LatLon from = Project(stand.Position, push, alongFt - MovedFt);
        AircraftState puller = Taxier("TUG", from, new TaxiSetup(push, PushKts, null, type));
        var tugMove = new PushbackPhase
        {
            Move = TugMove.Straight(PushbackLegKind.Pull, leftFt + MovedFt),
            PlannedEnd = Project(from, push, leftFt + MovedFt),
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };
        puller.Phases = new PhaseList();
        puller.Phases.Add(tugMove);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(puller, ActiveRunways.Empty);
        puller.Phases.Start(ctx);
        puller.Position = Project(from, push, MovedFt);
        tugMove.OnTick(ctx);
        return tugMove.HasMoved ? puller : throw new InvalidOperationException("the staged pull has not moved");
    }

    /// <summary>
    /// An aircraft of <paramref name="type"/> "TUG" at <paramref name="at"/>, nose on <paramref name="pullDeg"/>, whose 50 ft push
    /// back along the reciprocal ran to its end and whose pull of <see cref="LongPushLeftFt"/> along <paramref name="pullDeg"/> is
    /// still in its dwell: it has not moved the aircraft, and the aircraft stands at 0 kt.
    /// </summary>
    private static AircraftState PullerInItsDwell(LatLon at, double pullDeg, string type)
    {
        AircraftState puller = Taxier("TUG", at, new TaxiSetup(pullDeg, 0.0, null, type));
        puller.Phases = new PhaseList();
        puller.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 50.0),
                PlannedEnd = Project(at, pullDeg + 180.0, 50.0),
                ContinuesIntoNextMove = true,
                ContinuesStandPushOff = false,
            }
        );
        puller.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Pull, LongPushLeftFt),
                PlannedEnd = Project(at, pullDeg, LongPushLeftFt),
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(puller, ActiveRunways.Empty);
        puller.Phases.Start(ctx);
        puller.Phases.AdvanceToNext(ctx);
        return Assert.IsType<PushbackPhase>(puller.Phases.CurrentPhase).HasMoved
            ? throw new InvalidOperationException("the staged pull has moved")
            : puller;
    }

    /// <summary>
    /// A B738 "PSH" towed at 3 kt from <paramref name="at"/>, a straight push of 320 ft along <paramref name="push"/> off no stand.
    /// </summary>
    private static AircraftState TowAcross(LatLon at, double push)
    {
        AircraftState tow = Taxier("PSH", at, new TaxiSetup(push + 180.0, PushKts, null, "B738"));
        tow.Phases = new PhaseList();
        tow.Phases.Add(
            new PushbackPhase
            {
                Move = TugMove.Straight(PushbackLegKind.Push, 320.0),
                PlannedEnd = Project(at, push, 320.0),
                ContinuesIntoNextMove = false,
                ContinuesStandPushOff = false,
            }
        );
        tow.Phases.Start(CommandDispatcher.BuildMinimalContext(tow, ActiveRunways.Empty));
        tow.Ground.PushbackTrueHeading = new TrueHeading(push);
        return tow;
    }

    /// <summary>
    /// An aircraft of <paramref name="type"/> "ARR" taxiing at 8 kt at <paramref name="at"/>, nose on <paramref name="headingDeg"/>,
    /// routed along one straight layout edge to the node <see cref="RouteNodeToward"/> finds on <paramref name="routeDeg"/>.
    /// </summary>
    private static AircraftState RoutedTaxier(AirportGroundLayout layout, LatLon at, double headingDeg, double routeDeg, string type) =>
        RoutedTaxierTo(at, headingDeg, RouteNodeToward(layout, at, routeDeg), type);

    /// <summary>
    /// The node a routed taxier at <paramref name="at"/> is routed to: between <see cref="RouteNodeMinFt"/> and
    /// <see cref="RouteNodeMaxFt"/> off, nearest <paramref name="routeDeg"/> and within <see cref="RouteNodeOffDeg"/> of it, with a
    /// straight edge.
    /// </summary>
    private static GroundNode RouteNodeToward(AirportGroundLayout layout, LatLon at, double routeDeg) =>
        layout
            .Nodes.Values.Where(n => FeetBetween(at, n.Position) is >= RouteNodeMinFt and <= RouteNodeMaxFt)
            .Where(n => TurnDeg(routeDeg, GeoMath.BearingTo(at, n.Position)) <= RouteNodeOffDeg)
            .Where(n => n.Edges.OfType<GroundEdge>().Any())
            .MinBy(n => TurnDeg(routeDeg, GeoMath.BearingTo(at, n.Position)))
        ?? throw new InvalidOperationException($"SFO has no node on {routeDeg:F0} deg");

    /// <summary>A taxier as <see cref="RoutedTaxier"/> makes it, routed along one straight layout edge to <paramref name="to"/>.</summary>
    private static AircraftState RoutedTaxierTo(LatLon at, double headingDeg, GroundNode to, string type)
    {
        GroundEdge edge = to.Edges.OfType<GroundEdge>().First();
        var segment = new TaxiRouteSegment
        {
            Edge = new DirectionalEdge
            {
                Edge = edge,
                FromNode = edge.OtherNode(to),
                ToNode = to,
            },
            TaxiwayName = edge.TaxiwayName,
        };
        AircraftState taxier = Taxier("ARR", at, new TaxiSetup(headingDeg, MoverKts, Route([segment]), type));
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return taxier;
    }

    private static AircraftState MoverAhead(AirportGroundLayout layout, LatLon pusher, double push, string kind)
    {
        LatLon ahead = Project(pusher, push, MoverAheadFt);
        LatLon at = string.Equals(kind, "taxier abeam", StringComparison.Ordinal) ? Project(ahead, push + 90.0, AbeamFt) : ahead;
        AircraftState mover = Taxier("ARR", at, new TaxiSetup(push + 180.0, MoverKts, null, "E75L"));
        if (string.Equals(kind, "runway crosser head-on", StringComparison.Ordinal))
        {
            (int approachNodeId, int targetNodeId) = Sfo28LCrossingBars(layout, at);
            mover.Phases = new PhaseList();
            mover.Phases.Add(new CrossingRunwayPhase(approachNodeId, targetNodeId, "28L"));
            mover.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        }
        else if (string.Equals(kind, "shadow head-on", StringComparison.Ordinal))
        {
            mover.LiveTraffic = new AircraftLiveTraffic();
        }

        return mover;
    }

    /// <summary>
    /// The near-side and far-side 28L hold-short bars of the SFO crossing on the taxiway nearest <paramref name="near"/>: the bar
    /// nearest it is the approach node and the bar on the other side of the runway on that taxiway is the target.
    /// </summary>
    private static (int ApproachNodeId, int TargetNodeId) Sfo28LCrossingBars(AirportGroundLayout layout, LatLon near)
    {
        RunwayInfo runway = SfoGroundHarness.Runway("28L");
        GroundNode[] bars = RunwayHoldBars.RunwayBars(layout, runway);
        GroundNode approach =
            bars.MinBy(bar => GeoMath.DistanceNm(bar.Position, near)) ?? throw new InvalidOperationException("SFO has no 28L hold-short bars");
        bool approachRight = RunwayHoldBars.IsRightOfCentreline(runway, approach.Position);
        string[] taxiways = [.. approach.Edges.Where(e => !e.IsRunwayCenterline).Select(e => e.TaxiwayName).Distinct()];
        GroundNode? target = bars.Where(bar =>
                !ReferenceEquals(bar, approach) && (RunwayHoldBars.IsRightOfCentreline(runway, bar.Position) != approachRight)
            )
            .Where(bar => bar.Edges.Any(e => !e.IsRunwayCenterline && taxiways.Contains(e.TaxiwayName, StringComparer.OrdinalIgnoreCase)))
            .MinBy(bar => GeoMath.DistanceNm(bar.Position, approach.Position));
        return target is null
            ? throw new InvalidOperationException("SFO has no far-side 28L hold-short bar paired with the near-side one")
            : (approach.Id, target.Id);
    }

    /// <summary>
    /// The crossing stage of the YAAT-4147 cases: the SFO layout, a B738 tow moved off D3 with 400 ft of its push left, its push
    /// track, the point <see cref="CrossAlongFt"/> along it and <see cref="CrossAbeamFt"/> to its left, and the node beyond the track a
    /// routed crossing goes to; null when SFO is missing.
    /// </summary>
    private static CrossingStageSetup? CrossingStage()
    {
        if (new TestAirportGroundData().GetLayout("SFO") is not { } layout)
        {
            return null;
        }

        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double push = PushDeg(stand);
        AircraftState pusher = MovedPusher(stand, push, LongPushLeftFt);
        LatLon across = Project(Project(pusher.Position, push, CrossAlongFt), push - 90.0, CrossAbeamFt);
        return new CrossingStageSetup(layout, pusher, push, across, RouteNodeToward(layout, across, push + 90.0));
    }

    /// <summary>
    /// A <see cref="RoutelessType"/> "ARR" with no route and no phase at <see cref="RoutelessKts"/> in the alley off SFO's D3,
    /// <see cref="RoutelessAlleyFt"/> along its push track and nose square across it, and a B738 tow under way
    /// <paramref name="abeamFt"/> to its left and <see cref="RoutelessTowAheadFt"/> ahead, pushing across its heading
    /// (<see cref="MovedTowAcross"/>).
    /// </summary>
    private static (AircraftState Mover, AircraftState Tow) RoutelessPairOffSfoD3(AirportGroundLayout layout, double abeamFt)
    {
        GroundNode stand = layout.FindParkingByName(PushStand) ?? throw new InvalidOperationException($"SFO has no stand {PushStand}");
        double headingDeg = PushDeg(stand) + 90.0;
        LatLon at = Project(stand.Position, PushDeg(stand), RoutelessAlleyFt);
        AircraftState mover = Taxier("ARR", at, new TaxiSetup(headingDeg, RoutelessKts, null, RoutelessType));
        LatLon onItsLine = Project(at, headingDeg, RoutelessTowAheadFt);
        return (mover, MovedTowAcross(Project(onItsLine, headingDeg - 90.0, abeamFt), headingDeg + 90.0));
    }

    /// <summary>
    /// A B738 "PSH" on a straight 320 ft push along <paramref name="push"/> from <see cref="MovedFt"/> short of
    /// <paramref name="at"/>, flown that far on so the move has moved the aircraft: a tow under way, at <paramref name="at"/>.
    /// </summary>
    private static AircraftState MovedTowAcross(LatLon at, double push)
    {
        LatLon from = Project(at, push, -MovedFt);
        AircraftState tow = Taxier("PSH", from, new TaxiSetup(push + 180.0, PushKts, null, "B738"));
        var tugMove = new PushbackPhase
        {
            Move = TugMove.Straight(PushbackLegKind.Push, 320.0),
            PlannedEnd = Project(from, push, 320.0),
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };
        tow.Phases = new PhaseList();
        tow.Phases.Add(tugMove);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(tow, ActiveRunways.Empty);
        tow.Phases.Start(ctx);
        tow.Ground.PushbackTrueHeading = new TrueHeading(push);
        tow.Position = at;
        tugMove.OnTick(ctx);
        return tugMove.HasMoved ? tow : throw new InvalidOperationException("the staged tow has not moved");
    }

    private sealed record CrossingStageSetup(AirportGroundLayout Layout, AircraftState Pusher, double Push, LatLon Across, GroundNode Beyond);

    /// <summary>
    /// A <see cref="CrossingType"/> "ARR" at 8 kt at <paramref name="at"/>, nose on <paramref name="headingDeg"/>, told FOLLOWG and
    /// driving a follow route along one straight layout edge to <paramref name="to"/> (restored from a snapshot, as a follow
    /// already planned).
    /// </summary>
    private static AircraftState FollowerTo(AirportGroundLayout layout, LatLon at, double headingDeg, GroundNode to)
    {
        TaxiRoute route =
            RoutedTaxierTo(at, headingDeg, to, CrossingType).Ground.AssignedTaxiRoute ?? throw new InvalidOperationException("no route");
        AircraftState follower = Taxier("ARR", at, new TaxiSetup(headingDeg, MoverKts, null, CrossingType));
        var dto = new FollowingPhaseDto
        {
            TargetCallsign = "LEAD",
            TimeSinceLastLog = 0.0,
            FollowRoute = route.ToSnapshot(),
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 0.0,
        };
        follower.Phases = new PhaseList();
        follower.Phases.Add(FollowingPhase.FromSnapshot(dto, layout));
        follower.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return follower;
    }

    /// <summary>
    /// A C172 "CROSS" at 10 kt on SFO's 01L/19R entry bar on G, taxied G B M1 M5 and crossing 01L with its slice built, nose on the
    /// way to the far bar.
    /// </summary>
    private static AircraftState CrosserOnSfoG(AirportGroundLayout layout)
    {
        GroundNode entry = layout.Nodes[SfoG01LEntryBarNodeId];
        var crosser = new AircraftState
        {
            Callsign = "CROSS",
            AircraftType = CrosserType,
            Position = entry.Position,
            IsOnGround = true,
            IndicatedAirspeed = CrosserKts,
        };
        Assert.True(
            GroundCommandHandler
                .TryTaxi(crosser, new TaxiCommand(Path: ["G", "B", "M1", "M5"], HoldShorts: [], Expedite: false, DestinationParking: "A6S"), layout)
                .Success
        );
        TaxiRoute route = Assert.IsType<TaxiRoute>(crosser.Ground.AssignedTaxiRoute);
        int entryIndex = route.Segments.FindIndex(s => s.FromNodeId == SfoG01LEntryBarNodeId);
        TaxiRouteSegment farBarSegment = route
            .Segments.Skip(entryIndex)
            .First(s =>
                (s.ToNodeId != entry.Id)
                && (s.Edge.ToNode.Type == GroundNodeType.RunwayHoldShort)
                && (s.Edge.ToNode.RunwayId?.Equals(entry.RunwayId) == true)
            );
        foreach (int barId in new[] { entry.Id, farBarSegment.ToNodeId })
        {
            route.GetHoldShortAt(barId)?.IsCleared = true;
        }

        crosser.TrueHeading = new TrueHeading(GeoMath.BearingTo(entry.Position, farBarSegment.Edge.ToNode.Position));
        var crossing = new CrossingRunwayPhase(entry.Id, farBarSegment.ToNodeId, entry.RunwayId?.ToString());
        crossing.OnStart(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = crosser,
                Targets = crosser.Targets,
                Category = AircraftCategory.Piston,
                DeltaSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate,
                GroundLayout = layout,
                Logger = NullLogger.Instance,
            }
        );
        crosser.Phases = new PhaseList();
        crosser.Phases.Add(crossing);
        crosser.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        Assert.NotNull(crossing.PathAhead(crosser));
        return crosser;
    }

    private static double PushDeg(GroundNode stand) => new TrueHeading(stand.TrueHeading?.Degrees ?? 0.0).ToReciprocal().Degrees;

    private static AircraftState Taxier(string callsign, LatLon position, TaxiSetup setup) =>
        new()
        {
            Callsign = callsign,
            AircraftType = setup.Type,
            Position = position,
            TrueHeading = new TrueHeading(setup.HeadingDeg),
            IsOnGround = true,
            IndicatedAirspeed = setup.Kts,
            Ground = new AircraftGroundOps { AssignedTaxiRoute = setup.Route },
        };

    /// <summary>How a staged taxier is placed: its true heading, ground speed, route to taxi and aircraft type.</summary>
    private sealed record TaxiSetup(double HeadingDeg, double Kts, TaxiRoute? Route, string Type);

    /// <summary>The route the arrival from SFO's 28L bar on T is given for TAXI T A T6A @E9, as a line to stage taxi pairs on.</summary>
    private sealed record Line(AirportGroundLayout Layout, List<TaxiRouteSegment> Segments);

    /// <summary>The segments of the route an E75L at SFO's 28L bar on T is given for TAXI T A T6A @E9; null when SFO is missing.</summary>
    private Line? ArrivalLine()
    {
        if (PinnedSfoGround() is not { } ground)
        {
            return null;
        }

        AircraftState arrival = SfoGroundHarness.SpawnAtHoldShort(ground, "ARR1", "E75L", ("28L", "T", "B"));
        Send(ground.Engine, "ARR1", "TAXI T A T6A @E9");
        TaxiRoute route = arrival.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException("the arrival was given no route");
        _output.WriteLine($"line: {route.ToSummary()}, {LineFt(new Line(ground.Layout, route.Segments), route.Segments.Count):F0} ft");
        return new Line(ground.Layout, [.. route.Segments]);
    }

    /// <summary>A B738 <paramref name="alongFt"/> along the line, facing along it, routed five segments on.</summary>
    private static AircraftState OnTheLine(Line line, string callsign, double alongFt, double kts)
    {
        (LatLon at, int k) = AlongLine(line, alongFt);
        List<TaxiRouteSegment> segments = line.Segments.GetRange(k, Math.Min(5, line.Segments.Count - k));
        return Taxier(callsign, at, new TaxiSetup(SegmentBearing(line.Segments[k]), kts, Route(segments), "B738"));
    }

    /// <summary>A B738 <paramref name="alongFt"/> along the line, facing back along it at 10 kt, routed back five segments.</summary>
    private static AircraftState BackDownTheLine(Line line, string callsign, double alongFt)
    {
        (LatLon at, int k) = AlongLine(line, alongFt);
        List<TaxiRouteSegment> back = [.. Enumerable.Range(0, Math.Min(5, k + 1)).Select(i => Reversed(line.Segments[k - i]))];
        return Taxier(callsign, at, new TaxiSetup(SegmentBearing(back[0]), TaxiKts, Route(back), "B738"));
    }

    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new()
        {
            Edge = new DirectionalEdge
            {
                Edge = segment.Edge.Edge,
                FromNode = segment.Edge.ToNode,
                ToNode = segment.Edge.FromNode,
            },
            TaxiwayName = segment.TaxiwayName,
        };

    private static TaxiRoute Route(List<TaxiRouteSegment> segments) => new() { Segments = segments, HoldShortPoints = [] };

    /// <summary>The point <paramref name="alongFt"/> along the line, node to node in straight lines, and the segment it is on.</summary>
    private static (LatLon Position, int Segment) AlongLine(Line line, double alongFt)
    {
        double left = alongFt;
        for (int k = 0; k < line.Segments.Count; k++)
        {
            DirectionalEdge edge = line.Segments[k].Edge;
            double segmentFt = FeetBetween(edge.FromNode.Position, edge.ToNode.Position);
            if (left <= segmentFt)
            {
                return (FollowCornerGeometry.Between(edge.FromNode.Position, edge.ToNode.Position, left / segmentFt), k);
            }

            left -= segmentFt;
        }

        throw new InvalidOperationException($"the arrival's line is shorter than {alongFt:F0} ft");
    }

    /// <summary>How far along the line the start of segment <paramref name="k"/> is, feet.</summary>
    private static double LineFt(Line line, int k)
    {
        double ft = 0.0;
        for (int i = 0; i < k; i++)
        {
            ft += FeetBetween(line.Segments[i].Edge.FromNode.Position, line.Segments[i].Edge.ToNode.Position);
        }

        return ft;
    }

    /// <summary>The first segment start at least 400 ft along the line with a side taxiway edge, and that edge.</summary>
    private static (int Segment, GroundEdge Side) SideJunction(Line line)
    {
        for (int k = 1; k < line.Segments.Count; k++)
        {
            GroundNode node = line.Segments[k].Edge.FromNode;
            GroundEdge? side = node.Edges.OfType<GroundEdge>().FirstOrDefault(e => IsSideEdge(line, k, e));
            if ((side is not null) && (LineFt(line, k) >= 400.0))
            {
                return (k, side);
            }
        }

        throw new InvalidOperationException("the arrival's line has no junction with a side taxiway edge");
    }

    private static bool IsSideEdge(Line line, int k, GroundEdge edge)
    {
        DirectionalEdge inbound = line.Segments[k - 1].Edge;
        DirectionalEdge outbound = line.Segments[k].Edge;
        GroundNode other = edge.OtherNode(outbound.FromNode);
        bool turnsOff = TurnDeg(Bearing(inbound.FromNode, inbound.ToNode), Bearing(outbound.FromNode, other)) >= SideTurnDeg;
        bool offTheLine = turnsOff && !ReferenceEquals(other, inbound.FromNode) && !ReferenceEquals(other, outbound.ToNode);
        return offTheLine && !edge.IsRunwayCenterline && !edge.IsRamp && ((edge.DistanceNm * GeoMath.FeetPerNm) >= SideEdgeMinFt);
    }

    /// <summary>How far, degrees, a turn between two bearings is, 0 to 180.</summary>
    private static double TurnDeg(double fromDeg, double toDeg) => Math.Abs(((toDeg - fromDeg + 540.0) % 360.0) - 180.0);

    private static double SegmentBearing(TaxiRouteSegment segment) => Bearing(segment.Edge.FromNode, segment.Edge.ToNode);

    private static double Bearing(GroundNode from, GroundNode to) => GeoMath.BearingTo(from.Position, to.Position);

    private static LatLon Project(LatLon from, double bearingDeg, double feet) =>
        GeoMath.ProjectPoint(from, new TrueHeading(bearingDeg), feet / GeoMath.FeetPerNm);

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;
}

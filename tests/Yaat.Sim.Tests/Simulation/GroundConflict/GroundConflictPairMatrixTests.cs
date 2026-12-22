using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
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
public class GroundConflictPairMatrixTests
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

    /// <summary>The least an edge must turn off the arrival's line to be a side taxiway edge, degrees.</summary>
    private const double SideTurnDeg = 45.0;

    /// <summary>The shortest side taxiway edge that counts, feet.</summary>
    private const double SideEdgeMinFt = 60.0;
    private const int PushBudgetSeconds = 300;

    /// <summary>The fixed session start every world in this class is anchored to, so nothing in a pin reads the process day.</summary>
    private static readonly DateTime PinnedSessionStartUtc = new(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);

    private readonly ITestOutputHelper _output;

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
        var log = new List<string>();
        GroundConflictDetector.ApplySpeedLimits([.. aircraft], layout, 0, log.Add);
        log.ForEach(_output.WriteLine);
        return [.. aircraft.Select(GroundTrace.OutcomeOf)];
    }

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

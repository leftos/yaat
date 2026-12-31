using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Authoring;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Two aircraft taxied at each other on one taxiway, at SFO and OAK: they stop with room between their noses, and a
/// <c>PUSHP</c> takes one of them back past a crossing taxiway so the other can leave by it. With an aircraft waiting behind the
/// one pushed, at a taxiway hold short, before an arrival's taxi-in call and with a stored departure clearance, the push says
/// or keeps what the controller needs.
/// </summary>
public partial class PushHeadOnStandoffTests(ITestOutputHelper output)
{
    private const string Pushed = "UAL1";
    private const string Partner = "UAL2";
    private const string Follower = "UAL3";

    /// <summary>The tick budget for any one stage, seconds.</summary>
    private const int BudgetSeconds = 600;

    /// <summary>How far apart the two are when the controller stops one of them, feet between reference points.</summary>
    private const double HoldApartFt = 600.0;

    /// <summary>How long both must stand still to be at rest for good, seconds.</summary>
    private const int RestSeconds = 10;

    /// <summary>How far the tug has to move an aircraft to have moved it, feet.</summary>
    private const double MovedFt = 5.0;

    /// <summary>How long the RPO waits to see the tug move the aircraft, seconds.</summary>
    private const int FirstMoveSeconds = 20;

    /// <summary>How far past the crossing taxiway an aircraft with traffic behind it is stopped, feet.</summary>
    private const double PastCrossingFt = 300.0;

    /// <summary>How far ahead of the exit the aircraft to be followed stands, feet.</summary>
    private const double LeaderAheadFt = 600.0;

    /// <summary>How far past the crossing the followed aircraft stands, so the follower is held short on the way, feet.</summary>
    private const double LeaderPastCrossingFt = 600.0;

    /// <summary>How far short of the crossing taxiway the follower is told to HOLD when it is to stop with room left, feet.</summary>
    private const double FollowerShortOfCrossingFt = 350.0;

    /// <summary>A distance between reference points inside the conflict detector's push buffer, feet.</summary>
    private const double InsideBufferFt = 100.0;

    /// <summary>A distance between reference points past the conflict detector's push buffer, feet.</summary>
    private const double PastBufferFt = 260.0;

    /// <summary>How far behind the one to be pushed the aircraft on the parallel taxiway stands abeam, feet.</summary>
    private const double AbeamBehindFt = 200.0;

    /// <summary>How long an accepted push is watched for the tug moving the aircraft, seconds.</summary>
    private const int TugWatchSeconds = 60;

    /// <summary>How long the pilot has to make a call that is due, seconds.</summary>
    private const int CallSeconds = 30;

    /// <summary>
    /// A meeting place: the airport, the taxiway, the junctions each aircraft starts from (the pushed one's first), where each is
    /// cleared to, and the crossing taxiway behind the pushed one with the facing it keeps.
    /// </summary>
    private sealed record Place(
        string Airport,
        string Taxiway,
        (string Pushed, string Partner) From,
        (string Pushed, string Partner) Taxi,
        string Push
    );

    /// <summary>SFO's A between M and G: a departure southbound that leaves A by H meets an arrival northbound.</summary>
    private static readonly Place SfoA = new("SFO", "A", ("M", "G"), ("TAXI A G", "TAXI A H B M1 1L"), "PUSHP A H N");

    /// <summary>OAK's T between U and B: both stay on T, one each way.</summary>
    private static readonly Place OakT = new("OAK", "T", ("U", "B"), ("TAXI T B", "TAXI T TE"), "PUSHP T S NW");

    /// <summary>OAK's D between C and J, on the north field.</summary>
    private static readonly Place OakD = new("OAK", "D", ("C", "J"), ("TAXI D J", "TAXI D C"), "PUSHP D H NW");

    private static Place PlaceNamed(string name) =>
        name switch
        {
            "SFO A" => SfoA,
            "OAK T" => OakT,
            "OAK D" => OakD,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such meeting place"),
        };

    /// <summary>The partner under HOLD stays where it is while the tug takes the other back past the crossing taxiway.</summary>
    [Theory]
    [InlineData("SFO A", "B738", "A320")]
    [InlineData("OAK T", "B738", "B738")]
    [InlineData("OAK T", "C172", "B738")]
    [InlineData("OAK T", "B738", "C172")]
    [InlineData("OAK D", "C172", "C172")]
    public void Pushp_PartnerHeld_MovesAtOnceAndThePartnerStays(string place, string pushedType, string partnerType)
    {
        if (StandOff(PlaceNamed(place), pushedType, partnerType, held: Partner) is not { } meeting)
        {
            return;
        }

        LatLon partnerAt = meeting.Partner.Position;

        PushToRest(meeting, PlaceNamed(place));

        Assert.Equal(partnerAt, meeting.Partner.Position);
    }

    /// <summary>
    /// The partner was never told to hold: it waits for the tow, then leaves the taxiway by the crossing the push cleared, and the
    /// pushed aircraft taxies on to where it was going.
    /// </summary>
    [Theory]
    [InlineData("B738", "A320")]
    [InlineData("CRJ7", "B738")]
    public void Pushp_PartnerTurnsOffAtTheCrossing_BothGoOn(string pushedType, string partnerType)
    {
        if (StandOff(SfoA, pushedType, partnerType, held: Pushed) is not { } meeting)
        {
            return;
        }

        PushToRest(meeting, SfoA);
        TickUntil(
            meeting,
            () => meeting.Partner.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true },
            "the partner never reached its runway"
        );
        Assert.True(Send(meeting, Pushed, SfoA.Taxi.Pushed).Success);
        TickUntil(meeting, () => meeting.Pushed.Phases?.CurrentPhase is HoldingShortPhase, "the pushed aircraft never finished its taxi");
    }

    /// <summary>
    /// The partner's taxi goes straight on past the crossing, the way the tow goes: it never comes nearer than the two stood before
    /// the push, while the tow moves or after it.
    /// </summary>
    [Theory]
    [InlineData("B738", "B738")]
    [InlineData("C172", "B738")]
    [InlineData("B738", "C172")]
    public void Pushp_PartnerGoesStraightOn_KeepsItsRoom(string pushedType, string partnerType)
    {
        if (StandOff(OakT, pushedType, partnerType, held: Pushed) is not { } meeting)
        {
            return;
        }

        double startFt = ClearanceFt(meeting);

        double closestFt = PushToRest(meeting, OakT);
        for (int second = 0; (second < BudgetSeconds) && !BothAtRest(meeting, RestSeconds); second++)
        {
            Tick(meeting);
            closestFt = Math.Min(closestFt, ClearanceFt(meeting));
        }

        output.WriteLine($"started {startFt:F1} ft apart, closest {closestFt:F1} ft; {Describe(meeting)}");
        Assert.True(closestFt >= startFt - GroundOutlineSweep.OutlineClearanceSlackFt);
    }

    /// <summary>
    /// An aircraft in trail has closed up behind the one to be pushed, so the tug cannot move it: the push is refused naming
    /// the aircraft behind, and nothing changes on the aircraft.
    /// </summary>
    [Fact]
    public void Pushp_AircraftClosedUpBehind_TheAnswerNamesIt()
    {
        if (WithAircraftBehind() is not { } meeting)
        {
            return;
        }

        Phase? phase = meeting.Pushed.Phases?.CurrentPhase;
        TaxiRoute? route = meeting.Pushed.Ground.AssignedTaxiRoute;

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
        Assert.Same(phase, meeting.Pushed.Phases?.CurrentPhase);
        Assert.Same(route, meeting.Pushed.Ground.AssignedTaxiRoute);
        Assert.NotNull(meeting.Pushed.Ground.Hold);
    }

    /// <summary>
    /// The aircraft behind stands under HOLD with room for part of the way: the push is accepted, the answer names it, and the tug
    /// moves the aircraft.
    /// </summary>
    [Fact]
    public void Pushp_AircraftHeldWellBehind_AcceptedAndNamed()
    {
        if (WithAircraftHeldBehind() is not { } meeting)
        {
            return;
        }

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.Contains($"(holds short of {Follower})", result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesIt(meeting);
    }

    /// <summary>What the aircraft staged behind is doing when the push is given.</summary>
    public enum Behind
    {
        /// <summary>Cleared to taxi through the one to be pushed, not yet rolling.</summary>
        Routed,

        /// <summary>Told to follow the one to be pushed, not yet rolling.</summary>
        Following,

        /// <summary>Routed, then told to HOLD.</summary>
        Held,

        /// <summary>Stopped at a taxiway's hold short.</summary>
        HoldingShort,
    }

    /// <summary>
    /// An aircraft that waits for the pushed one close behind it, inside the conflict detector's push buffer, leaves the tow no
    /// room: the push is refused and nothing changes on the aircraft.
    /// </summary>
    [Theory]
    [InlineData(Behind.Routed)]
    [InlineData(Behind.Following)]
    public void Pushp_WaitingInsideTheBuffer_IsRefused(Behind behind)
    {
        if (WithAircraftAt(behind, InsideBufferFt) is not { } meeting)
        {
            return;
        }

        Phase? phase = meeting.Pushed.Phases?.CurrentPhase;
        TaxiRoute? route = meeting.Pushed.Ground.AssignedTaxiRoute;
        LatLon position = meeting.Pushed.Position;

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"Unable, {Follower} is close behind", result.Message);
        Assert.Same(phase, meeting.Pushed.Phases?.CurrentPhase);
        Assert.Same(route, meeting.Pushed.Ground.AssignedTaxiRoute);
        Assert.Equal(position, meeting.Pushed.Position);
        Assert.NotNull(meeting.Pushed.Ground.Hold);
    }

    /// <summary>
    /// A waiting aircraft past the buffer, or one at rest inside it, lets the tow move part of the way: the push is accepted, the
    /// answer names it, and the tug moves the aircraft.
    /// </summary>
    [Theory]
    [InlineData(Behind.Routed, PastBufferFt)]
    [InlineData(Behind.Held, InsideBufferFt)]
    [InlineData(Behind.HoldingShort, InsideBufferFt)]
    public void Pushp_RoomForPartOfTheWay_AcceptedAndNamed(Behind behind, double behindFt)
    {
        if (WithAircraftAt(behind, behindFt) is not { } meeting)
        {
            return;
        }

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.Contains($"(holds short of {Follower})", result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesIt(meeting);
    }

    /// <summary>An aircraft stopped abeam on the parallel taxiway is passed, as the planner passes it: nobody is named.</summary>
    [Fact]
    public void Pushp_AircraftAbeamOnTheParallelTaxiway_IsNotNamed()
    {
        if (WithAircraftAbeam("B748", "B748") is not { } meeting)
        {
            return;
        }

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(Follower, result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesIt(meeting);
    }

    /// <summary>The partner stands nose to nose, which the tow draws away from: it is not named.</summary>
    [Fact]
    public void Pushp_PartnerNoseToNoseOnly_IsNotNamed()
    {
        if (StandOff(SfoA, "B738", "A320", held: Pushed) is not { } meeting)
        {
            return;
        }

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(Partner, result.Message ?? "", StringComparison.Ordinal);
        AssertTugMovesIt(meeting);
    }

    /// <summary>A follower still rolling is not judged: the push is accepted and nobody is named.</summary>
    [Fact]
    public void Pushp_FollowerStillRolling_IsAccepted()
    {
        if (PushedStoppedPastCrossing() is not { } meeting)
        {
            return;
        }

        TickUntil(meeting, () => meeting.Pushed.GroundSpeed <= TugReleasePhase.AtRestKts, "the aircraft never stopped");
        Assert.True(meeting.Partner.GroundSpeed > TugReleasePhase.AtRestKts, "the follower already stopped");

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain(Follower, result.Message ?? "", StringComparison.Ordinal);
        double closestFt = ClearanceFt(meeting);
        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
            closestFt = Math.Min(closestFt, ClearanceFt(meeting));
        }

        output.WriteLine($"closest {closestFt:F1} ft; {Describe(meeting)}");
        Assert.True(closestFt > 0.0, "the two touched");
    }

    /// <summary>The bar of a taxiway hold short is no runway's, so a push takes an aircraft back from it as from any taxiway.</summary>
    [Fact]
    public void Pushp_HoldingShortOfATaxiway_IsAcceptedAndDropsTheRoute()
    {
        if (Build("SFO") is not { } ground)
        {
            return;
        }

        AircraftState aircraft = SpawnAlong(ground, Pushed, "B738", ("A", "M", "G"));
        Assert.True(ground.Engine.SendCommand(Pushed, "TAXI A HS BC").Success);
        var meeting = new Meeting(ground, aircraft, aircraft);
        TickUntil(meeting, () => aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: false }, "the taxi never reached BC");

        CommandResult result = Send(meeting, Pushed, SfoA.Push);

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Ground.AssignedTaxiRoute);
        TickUntil(meeting, () => aircraft.Phases?.CurrentPhase is HoldingAfterPushbackPhase, "the tow never came to rest");
    }

    /// <summary>
    /// An arrival still with the tower has not asked for taxi. Sent to ground, it asks, pushed back meanwhile or not.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArrivalSentToGround_AsksForTaxi_PushedOrNot(bool pushed)
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, positions);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, BudgetSeconds);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WARPG T S").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingInPositionPhase, 10);
        Assert.True(aircraft.Ground.AwaitingTaxiInCall);
        if (pushed)
        {
            CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "PUSHP T S1 SE");
            Assert.True(result.Success, result.Message);
            AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase, BudgetSeconds);
            Assert.True(aircraft.Ground.AwaitingTaxiInCall);
        }

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CT OAK_GND").Success);
        for (int second = 0; (second < CallSeconds) && !AsksForTaxi(aircraft); second++)
        {
            engine.TickOneSecond();
        }

        output.WriteLine($"{aircraft.Phases?.CurrentPhase?.Name}, awaiting {aircraft.Ground.AwaitingTaxiInCall}");
        output.WriteLine($"said: {aircraft.PendingPilotRequest?.LastPilotLine}");
        Assert.True(AsksForTaxi(aircraft), "the arrival never asked for taxi");
    }

    /// <summary>A departure pushed off its stand has no arrival's call to make.</summary>
    [Fact]
    public void DeparturePushedOffItsStand_DoesNotAskForTaxiIn()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return;
        }

        const string departure = "SWA5456";
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(TrainingFixtures.Read(TrainingFixtures.IdA), 42, new DateTime(2026, 10, 5, 18, 0, 0, DateTimeKind.Utc));
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(departure));
        Assert.True(engine.SendCommand(departure, "PUSH TE").Success);
        AiTestFixture.TickUntil(engine, departure, ac => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase, BudgetSeconds);

        for (int second = 0; second < CallSeconds; second++)
        {
            engine.TickOneSecond();
        }

        Assert.False(AsksForTaxi(aircraft));
    }

    /// <summary>
    /// An arrival that has landed, followed another aircraft and holds: its landing clearance is used up, so a push off the
    /// taxiway does not name it as dropped.
    /// </summary>
    [Fact]
    public void LandedThenFollowedThenHeld_PushDoesNotNameTheLandingClearance()
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, positions);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase,
            BudgetSeconds
        );
        // Stood on the mid-field junction by hand: every taxi or warp off the exit would end the landing's phase list first.
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("OAK")!;
        GroundNode junction = Junction(layout, "T", "S");
        aircraft.Position = junction.Position;
        var ground = new SfoGround(engine, layout);
        LatLon leaderAt = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, LeaderAheadFt / GeoMath.FeetPerNm);
        GroundNode ahead = layout.GetNodesOnTaxiway("T").MinBy(n => DistanceFt(n.Position, leaderAt))!;
        SfoGroundHarness.SpawnAt(ground, Follower, "C172", (ahead, aircraft.TrueHeading), new HoldingInPositionPhase());
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, $"FOLLOWG {Follower}").Success);
        engine.World.RemoveAircraft(Follower);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingInPositionPhase, BudgetSeconds);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "HOLD").Success);

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "PUSHP T S1 SE");

        output.WriteLine($"PUSHP T S1 SE: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("landing clearance", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>A follow of a landed arrival stopped at a taxiway's hold short has still used its landing clearance.</summary>
    [Fact]
    public void LandedThenFollowedToAHoldShort_PushDoesNotNameTheLandingClearance()
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, positions);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase,
            BudgetSeconds
        );
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("OAK")!;
        GroundNode start = Junction(layout, "T", "S");
        GroundNode crossingNode = Junction(layout, "T", "B");
        var towardCrossing = new TrueHeading(GeoMath.BearingTo(start.Position, crossingNode.Position));
        aircraft.Position = start.Position;
        aircraft.TrueHeading = towardCrossing;
        aircraft.TrueTrack = towardCrossing;
        var ground = new SfoGround(engine, layout);
        LatLon leaderAt = GeoMath.ProjectPoint(crossingNode.Position, towardCrossing, LeaderPastCrossingFt / GeoMath.FeetPerNm);
        GroundNode ahead = layout.GetNodesOnTaxiway("T").MinBy(n => DistanceFt(n.Position, leaderAt))!;
        SfoGroundHarness.SpawnAt(ground, Follower, "C172", (ahead, aircraft.TrueHeading), new HoldingInPositionPhase());
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, $"FOLLOWG {Follower}").Success);
        CommandResult held = engine.SendCommand(AiTestFixture.Callsign, "HS B");
        output.WriteLine($"HS B: {held.Success} \"{held.Message}\"");
        Assert.True(held.Success, held.Message);
        AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: false },
            BudgetSeconds
        );

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "PUSHP T S NW");

        output.WriteLine($"PUSHP T S NW: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("landing clearance", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>A warp away from the approach drops a landing clearance not yet used, and names it.</summary>
    [Fact]
    public void WarpedBeforeLanding_NamesTheLandingClearance()
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, positions);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);

        CommandResult result = engine.SendCommand(AiTestFixture.Callsign, "WARPG T S");

        output.WriteLine($"WARPG T S: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.Contains("(dropped: landing clearance for", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>An arrival warped onto a stand is at its gate: a later push off it makes no taxi-in call.</summary>
    [Fact]
    public void ArrivalWarpedOntoAStand_ThenPushed_DoesNotAskForTaxiIn()
    {
        TestVnasData.EnsureInitialized();
        if (TestArtccConfig.LoadZoa() is not { } zoa)
        {
            return;
        }

        AiPositionConfig[] positions = [TestAiPositions.OakGround(zoa), TestAiPositions.OakTower(zoa)];
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, zoa, 7, positions);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase,
            BudgetSeconds
        );
        Assert.True(aircraft.Ground.AwaitingTaxiInCall);
        CommandResult warped = engine.SendCommand(AiTestFixture.Callsign, "WARPG @30");
        Assert.True(warped.Success, warped.Message);
        Assert.False(aircraft.Ground.AwaitingTaxiInCall);
        CommandResult pushed = engine.SendCommand(AiTestFixture.Callsign, "PUSH TE");
        Assert.True(pushed.Success, pushed.Message);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterPushbackPhase, BudgetSeconds);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CT OAK_GND").Success);
        for (int second = 0; second < CallSeconds; second++)
        {
            engine.TickOneSecond();
        }

        Assert.False(AsksForTaxi(aircraft));
    }

    private static bool AsksForTaxi(AircraftState aircraft) =>
        aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, TaxiIn: true };

    /// <summary>
    /// A taxi waiting on its stand for the aircraft on the next one, with a takeoff clearance stored: a push off the stand or a warp
    /// drops the clearance and names it in the answer, as a push off a taxiway does.
    /// </summary>
    [Theory]
    [InlineData("PUSHP TE @30 NE")]
    [InlineData("PUSH TE")]
    [InlineData("PUSHM @30 @29")]
    [InlineData("WARPG T S")]
    public void StoredTakeoffClearance_DroppedFromTheStand_IsNamed(string command)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return;
        }

        const string waiting = "SWA5456";
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(TrainingFixtures.Read(TrainingFixtures.IdA), 42, new DateTime(2026, 10, 5, 18, 0, 0, DateTimeKind.Utc));
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(waiting));
        Assert.True(engine.SendCommand(waiting, "TAXI U W RWY 30").Success);
        Assert.True(engine.SendCommand(waiting, "CTO").Success);
        engine.TickOneSecond();
        Assert.True(StandPresence.WaitsOnStand(aircraft));
        Assert.NotNull(aircraft.Phases?.DepartureClearance);

        CommandResult result = engine.SendCommand(waiting, command);

        output.WriteLine($"{command}: {result.Success} \"{result.Message}\"");
        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.Phases?.DepartureClearance);
        Assert.Contains("(dropped: takeoff clearance for 30)", result.Message ?? "", StringComparison.Ordinal);
    }

    /// <summary>The two aircraft of a staging; both the same one when a stage needs no second.</summary>
    private sealed record Meeting(SfoGround Ground, AircraftState Pushed, AircraftState Partner)
    {
        /// <summary>How many seconds in a row both have stood still.</summary>
        public int StillSeconds { get; set; }
    }

    private SfoGround? Build(string airport)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout(airport) is not { } layout)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-push-head-on-standoff",
                ScenarioName = "Push head-on standoff",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = airport,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        return new SfoGround(engine, layout);
    }

    /// <summary>Both aircraft taxiing at each other from the place's two junctions.</summary>
    private Meeting? Meet(Place place, string pushedType, string partnerType)
    {
        if (Build(place.Airport) is not { } ground)
        {
            return null;
        }

        AircraftState pushed = SpawnAlong(ground, Pushed, pushedType, (place.Taxiway, place.From.Pushed, place.From.Partner));
        AircraftState partner = SpawnAlong(ground, Partner, partnerType, (place.Taxiway, place.From.Partner, place.From.Pushed));
        var meeting = new Meeting(ground, pushed, partner);
        Assert.True(Send(meeting, Pushed, place.Taxi.Pushed).Success);
        Assert.True(Send(meeting, Partner, place.Taxi.Partner).Success);
        return meeting;
    }

    /// <summary>
    /// The two at rest nose to nose: <paramref name="held"/> told to HOLD as they near each other, the other stopped short of it by
    /// the simulation.
    /// </summary>
    private Meeting? StandOff(Place place, string pushedType, string partnerType, string held)
    {
        if (Meet(place, pushedType, partnerType) is not { } meeting)
        {
            return null;
        }

        TickUntil(meeting, () => DistanceFt(meeting.Pushed.Position, meeting.Partner.Position) < HoldApartFt, "the two never met");
        Assert.True(Send(meeting, held, "HOLD").Success);
        TickUntil(meeting, () => BothAtRest(meeting, RestSeconds), "the two never came to rest");
        double apartFt = ClearanceFt(meeting);
        output.WriteLine($"{apartFt:F1} ft apart; {Describe(meeting)}");
        Assert.True(apartFt > 0.0, "the two touch where they stopped");
        return meeting;
    }

    /// <summary>The one to be pushed, told to HOLD past the crossing taxiway, with another in trail taxiing up behind it.</summary>
    private Meeting? PushedStoppedPastCrossing()
    {
        if (Build("SFO") is not { } ground)
        {
            return null;
        }

        AircraftState pushed = SpawnAlong(ground, Pushed, "B738", ("A", "M", "G"));
        AircraftState behind = SpawnAlong(ground, Follower, "B738", ("A", "M1", "G"));
        var meeting = new Meeting(ground, pushed, behind);
        Assert.True(Send(meeting, Pushed, SfoA.Taxi.Pushed).Success);
        Assert.True(Send(meeting, Follower, SfoA.Taxi.Pushed).Success);
        GroundNode crossing = Junction(ground.Layout, "A", "H");
        TickUntil(
            meeting,
            () => (GeoMath.AlongTrackDistanceNm(pushed.Position, crossing.Position, pushed.TrueHeading) * GeoMath.FeetPerNm) > PastCrossingFt,
            "the aircraft never passed H"
        );
        Assert.True(Send(meeting, Pushed, "HOLD").Success);
        return meeting;
    }

    /// <summary>The one to be pushed, held past the crossing taxiway, with another in trail closed up behind it.</summary>
    private Meeting? WithAircraftBehind()
    {
        if (PushedStoppedPastCrossing() is not { } meeting)
        {
            return null;
        }

        TickUntil(meeting, () => BothAtRest(meeting, RestSeconds), "the two never came to rest");
        output.WriteLine($"{ClearanceFt(meeting):F1} ft behind; {Describe(meeting)}");
        return meeting;
    }

    /// <summary>The one to be pushed, stopped under HOLD past the crossing taxiway and at rest, alone on it.</summary>
    private Meeting? PushedHeldAlone(string type) => PushedHeldAlone(type, PastCrossingFt);

    /// <summary>The one to be pushed, stopped under HOLD <paramref name="pastFt"/> past the crossing taxiway, alone on it.</summary>
    private Meeting? PushedHeldAlone(string type, double pastFt)
    {
        if (Build("SFO") is not { } ground)
        {
            return null;
        }

        AircraftState pushed = SpawnAlong(ground, Pushed, type, ("A", "M", "G"));
        var meeting = new Meeting(ground, pushed, pushed);
        Assert.True(Send(meeting, Pushed, SfoA.Taxi.Pushed).Success);
        GroundNode crossing = Junction(ground.Layout, "A", "H");
        TickUntil(
            meeting,
            () => (GeoMath.AlongTrackDistanceNm(pushed.Position, crossing.Position, pushed.TrueHeading) * GeoMath.FeetPerNm) > pastFt,
            "the aircraft never passed H"
        );
        Assert.True(Send(meeting, Pushed, "HOLD").Success);
        TickUntil(meeting, () => BothAtRest(meeting, RestSeconds), "the aircraft never came to rest");
        return meeting;
    }

    /// <summary>A C172 stood <paramref name="behindFt"/> behind another, doing <paramref name="behind"/>, with no tick since.</summary>
    private Meeting? WithAircraftAt(Behind behind, double behindFt)
    {
        if (PushedHeldAlone("C172") is not { } alone)
        {
            return null;
        }

        AircraftState pushed = alone.Pushed;
        GroundNode crossing = Junction(alone.Ground.Layout, "A", "H");
        Phase phase =
            behind == Behind.HoldingShort
                ? new HoldingShortPhase(
                    new HoldShortPoint
                    {
                        NodeId = crossing.Id,
                        Reason = HoldShortReason.ExplicitHoldShort,
                        TargetName = "H",
                    },
                    HoldShortArrival.HeldShort
                )
                : new HoldingInPositionPhase();
        AircraftState other = SfoGroundHarness.SpawnAt(alone.Ground, Follower, "C172", (crossing, pushed.TrueHeading), phase);
        other.Position = GeoMath.ProjectPoint(pushed.Position, pushed.TrueHeading.ToReciprocal(), behindFt / GeoMath.FeetPerNm);
        var meeting = new Meeting(alone.Ground, pushed, other);
        if (behind is Behind.Routed or Behind.Held)
        {
            Assert.True(Send(meeting, Follower, "TAXI A G").Success);
        }

        if (behind == Behind.Following)
        {
            Assert.True(Send(meeting, Follower, $"FOLLOWG {Pushed}").Success);
        }

        if (behind == Behind.Held)
        {
            Assert.True(Send(meeting, Follower, "HOLD").Success);
        }

        output.WriteLine($"{DistanceFt(pushed.Position, other.Position):F0} ft between; {Describe(meeting)}");
        return meeting;
    }

    /// <summary>Another aircraft stood on taxiway B's centreline, abeam of where the tow takes the first one along A.</summary>
    private Meeting? WithAircraftAbeam(string pushedType, string besideType)
    {
        if (PushedHeldAlone(pushedType) is not { } alone)
        {
            return null;
        }

        AircraftState pushed = alone.Pushed;
        LatLon abeam = GeoMath.ProjectPoint(pushed.Position, pushed.TrueHeading.ToReciprocal(), AbeamBehindFt / GeoMath.FeetPerNm);
        AirportGroundLayout layout = alone.Ground.Layout;
        double apartFt = OffTaxiwayFt(layout, "B", abeam);
        LatLon beside = new[] { 90.0, -90.0 }
            .Select(turnDeg => GeoMath.ProjectPoint(abeam, new TrueHeading(pushed.TrueHeading.Degrees + turnDeg), apartFt / GeoMath.FeetPerNm))
            .MinBy(point => OffTaxiwayFt(layout, "B", point));
        GroundNode near = layout.GetNodesOnTaxiway("B").MinBy(n => DistanceFt(n.Position, beside))!;
        AircraftState other = SfoGroundHarness.SpawnAt(alone.Ground, Follower, besideType, (near, pushed.TrueHeading), new HoldingInPositionPhase());
        other.Position = beside;
        var meeting = new Meeting(alone.Ground, pushed, other);
        output.WriteLine($"B {apartFt:F0} ft from A, {OffTaxiwayFt(layout, "B", beside):F1} ft off B; {Describe(meeting)}");
        return meeting;
    }

    /// <summary>The one behind is told to HOLD while it still has room to the one ahead.</summary>
    private Meeting? WithAircraftHeldBehind()
    {
        if (PushedStoppedPastCrossing() is not { } meeting)
        {
            return null;
        }

        GroundNode crossing = Junction(meeting.Ground.Layout, "A", "H");
        TickUntil(
            meeting,
            () =>
                (GeoMath.AlongTrackDistanceNm(meeting.Partner.Position, crossing.Position, meeting.Partner.TrueHeading) * GeoMath.FeetPerNm)
                > -FollowerShortOfCrossingFt,
            "the follower never came near H"
        );
        Assert.True(Send(meeting, Follower, "HOLD").Success);
        TickUntil(meeting, () => BothAtRest(meeting, RestSeconds), "the two never came to rest");
        output.WriteLine($"{ClearanceFt(meeting):F1} ft behind; {Describe(meeting)}");
        return meeting;
    }

    private static double OffTaxiwayFt(AirportGroundLayout layout, string taxiway, LatLon point) =>
        layout
            .GetNodesOnTaxiway(taxiway)
            .SelectMany(node => node.Edges.OfType<GroundEdge>())
            .Where(edge => string.Equals(edge.TaxiwayName, taxiway, StringComparison.OrdinalIgnoreCase))
            .Min(edge => GeoMath.DistanceToSegmentFt(point, edge.Nodes[0].Position, edge.Nodes[1].Position));

    private void AssertTugMovesIt(Meeting meeting)
    {
        LatLon start = meeting.Pushed.Position;
        for (int second = 0; second < TugWatchSeconds; second++)
        {
            Tick(meeting);
        }

        output.WriteLine($"after {TugWatchSeconds} s moved {DistanceFt(start, meeting.Pushed.Position):F0} ft; {Describe(meeting)}");
        Assert.True(DistanceFt(start, meeting.Pushed.Position) > MovedFt, "the tug never moved the aircraft");
    }

    /// <summary>
    /// Pushes the aircraft and ticks until it holds after the push, the tug having moved it within <see cref="FirstMoveSeconds"/>.
    /// </summary>
    /// <returns>The closest the two came, feet.</returns>
    private double PushToRest(Meeting meeting, Place place)
    {
        LatLon start = meeting.Pushed.Position;
        double closestFt = ClearanceFt(meeting);
        CommandResult result = Send(meeting, Pushed, place.Push);
        Assert.True(result.Success, result.Message);
        int firstMove = -1;
        int seconds = 0;
        while ((meeting.Pushed.Phases?.CurrentPhase is not HoldingAfterPushbackPhase) && (seconds < BudgetSeconds))
        {
            Tick(meeting);
            seconds++;
            closestFt = Math.Min(closestFt, ClearanceFt(meeting));
            if ((firstMove < 0) && (DistanceFt(start, meeting.Pushed.Position) > MovedFt))
            {
                firstMove = seconds;
            }
        }

        output.WriteLine(
            $"moved {MovedFt:F0} ft after {firstMove} s, done after {seconds} s, "
                + $"{DistanceFt(start, meeting.Pushed.Position):F0} ft back; {Describe(meeting)}"
        );
        Assert.InRange(firstMove, 1, FirstMoveSeconds);
        Assert.IsType<HoldingAfterPushbackPhase>(meeting.Pushed.Phases?.CurrentPhase);
        meeting.StillSeconds = 0;
        return closestFt;
    }

    private static void Tick(Meeting meeting)
    {
        meeting.Ground.Engine.TickOneSecond();
        bool still = (meeting.Pushed.GroundSpeed <= TugReleasePhase.AtRestKts) && (meeting.Partner.GroundSpeed <= TugReleasePhase.AtRestKts);
        meeting.StillSeconds = still ? meeting.StillSeconds + 1 : 0;
    }

    private static bool BothAtRest(Meeting meeting, int seconds) => meeting.StillSeconds >= seconds;

    private static void TickUntil(Meeting meeting, Func<bool> done, string otherwise)
    {
        for (int second = 0; (second < BudgetSeconds) && !done(); second++)
        {
            Tick(meeting);
        }

        Assert.True(done(), $"{otherwise}: {Describe(meeting)}");
    }

    private CommandResult Send(Meeting meeting, string callsign, string command)
    {
        CommandResult result = meeting.Ground.Engine.SendCommand(callsign, command);
        output.WriteLine($"{callsign} {command}: {result.Success} \"{result.Message}\"");
        return result;
    }

    /// <summary>Spawns on a taxiway's junction with <c>along.From</c>, facing its junction with <c>along.Toward</c>, holding in position.</summary>
    private static AircraftState SpawnAlong(SfoGround ground, string callsign, string type, (string Taxiway, string From, string Toward) along)
    {
        GroundNode from = Junction(ground.Layout, along.Taxiway, along.From);
        GroundNode toward = Junction(ground.Layout, along.Taxiway, along.Toward);
        GroundNode next = ground
            .Layout.GetNodesOnTaxiway(along.Taxiway)
            .Where(n => (n.Id != from.Id) && (DistanceFt(n.Position, toward.Position) < DistanceFt(from.Position, toward.Position)))
            .MinBy(n => DistanceFt(n.Position, from.Position))!;
        var heading = new TrueHeading(GeoMath.BearingTo(from.Position, next.Position));
        return SfoGroundHarness.SpawnAt(ground, callsign, type, (from, heading), new HoldingInPositionPhase());
    }

    private static GroundNode Junction(AirportGroundLayout layout, string taxiway, string crossing) =>
        layout.FindIntersectionNode(taxiway, crossing)
        ?? throw new InvalidOperationException($"the layout has no junction of taxiways '{taxiway}' and '{crossing}'");

    private static double ClearanceFt(Meeting meeting) => GroundOutline.ClearanceBetween(meeting.Pushed, false, meeting.Partner);

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    private static string Describe(Meeting meeting) => $"{ClearanceFt(meeting):F1} ft: {Describe(meeting.Pushed)}; {Describe(meeting.Partner)}";

    private static string Describe(AircraftState aircraft) =>
        $"{aircraft.Callsign} {aircraft.Phases?.CurrentPhase?.Name} {aircraft.GroundSpeed:F1} kt, "
        + $"yields to {aircraft.Ground.AutoYieldTarget ?? "nobody"}";
}

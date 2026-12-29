using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using LandingGate = Yaat.Sim.ControllerAi.Gates.LandingGate;
using TakeoffGate = Yaat.Sim.ControllerAi.Gates.TakeoffGate;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// Traffic the tower gates must see: the second in which an aircraft leaves the bar, a roll or a go-around from the other end, and a
/// leader turned off the runway heading.
/// </summary>
[Collection("NavDbMutator")]
public class GateBlindSpotTests
{
    private const string DepartureCallsign = "N172SP";
    private const string OtherCallsign = "UAL1";

    public GateBlindSpotTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(true, "28R", GateBlockKind.LineUpOperation, "3-9-6.a")]
    [InlineData(false, "28R", GateBlockKind.LineUpOperation, "3-9-6.a")]
    [InlineData(true, "10L", GateBlockKind.OppositeDirection, "3-9-6.j")]
    [InlineData(false, "10L", GateBlockKind.OppositeDirection, "3-9-6.j")]
    public void LeavingTheBar_ClosesForTheSecondTheClearanceTakesEffect(bool takeoff, string judged, GateBlockKind kind, string rule)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        AircraftState other = AtHoldShort(runway, "B738", OtherCallsign);
        var hold = (HoldingShortPhase)other.Phases!.CurrentPhase!;
        Assert.True(hold.SatisfyClearance(ClearanceType.RunwayCrossing));
        other.Phases.Add(new LineUpPhase());
        other.Phases.Add(new LinedUpAndWaitingPhase());
        if (takeoff)
        {
            other.Phases.Add(new TakeoffPhase());
        }

        RunwayInfo own = Runway("SFO", judged);
        GateResult result = Takeoff(AtHoldShort(own, "B738", DepartureCallsign), own, other);

        Assert.Equal([new GateBlock(kind, OtherCallsign, rule, null)], result.Blocks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollFromTheOtherEnd_IsNoLeader(bool airborne)
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo opposite = Runway("SFO", "10L");
        AircraftState other = Aircraft(OtherCallsign, "B738", opposite, Along(opposite, 2000));
        other.IndicatedAirspeed = airborne ? 155 : 80;
        other.Phases = WithPhase(opposite, new TakeoffPhase());
        if (airborne)
        {
            other.IsOnGround = false;
            other.Altitude = opposite.ElevationFt + 100;
            other.VerticalSpeed = 1500;
            other.LastRunwayUse = Use(opposite, 60, 90);
        }

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, other);

        Assert.Equal([GateBlockKind.OppositeDirection], result.Blocks.Select(block => block.Kind));
    }

    [Fact]
    public void LeaderTurnedOffTheRunwayHeading_MovesAlongItOnlyByTheCosine()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        const double now = 100;
        const double turnedDeg = 29;
        AircraftState leader = Aircraft(OtherCallsign, "B738", runway, Along(runway, 3000));
        leader.IsOnGround = false;
        leader.Altitude = runway.ElevationFt + 100;
        leader.IndicatedAirspeed = 155;
        leader.VerticalSpeed = 1500;
        leader.TrueTrack = new TrueHeading(runway.TrueHeading.Degrees + turnedDeg);
        leader.Phases = WithPhase(runway, new TakeoffPhase());
        AircraftState departure = Aircraft(DepartureCallsign, "B738", runway, Along(runway, 0));
        departure.Phases = WithPhase(runway, new LinedUpAndWaitingPhase());
        double alongFtPerSecond = leader.GroundSpeed * GateTiming.KtSecondsToFt * Math.Cos(turnedDeg * Math.PI / 180);
        double opensAt = now + Math.Ceiling(((6000 - 3000) / alongFtPerSecond) + TakeoffTiming.PrecedingTrafficSpareSeconds);

        GateResult result = Takeoff(departure, runway, leader);

        Assert.Equal([new GateBlock(GateBlockKind.PrecedingDeparture, OtherCallsign, "3-9-6.a", opensAt)], result.Blocks);
    }

    [Theory]
    [InlineData("OAK", "28R", "10L", "go-around", -9114, 0, true)]
    [InlineData("OAK", "28R", "10L", "low approach", -9114, 0, true)]
    [InlineData("OAK", "28R", "10L", "go-around", -9114, 40, false)]
    [InlineData("OAK", "28R", "10R", "go-around", -9114, 0, true)]
    [InlineData("SFO", "28R", "10R", "go-around", -9114, 0, true)]
    [InlineData("LAX", "24L", "07L", "go-around", -9114, 0, false)]
    public void GoingAroundShortOfTheOtherEndsThreshold(
        string airport,
        string inUse,
        string landingRunway,
        string flying,
        double alongFt,
        double turnedDeg,
        bool closes
    )
    {
        RunwayInfo runway = Runway(airport, inUse);
        AircraftState arrival = GoingAround(Runway(airport, landingRunway), flying, alongFt);
        arrival.TrueTrack = new TrueHeading(arrival.TrueTrack.Degrees + turnedDeg);

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, arrival);

        Assert.Equal(closes ? [new GateBlock(GateBlockKind.OppositeDirection, OtherCallsign, "3-9-6.j", null)] : [], result.Blocks);
    }

    [Fact]
    public void GoingAroundPastTheOtherEndsThreshold_WithItsUseRecorded_IsOppositeDirection()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo landing = Runway("OAK", "10L");
        AircraftState arrival = GoingAround(landing, "go-around", 2000);
        arrival.LastRunwayUse = Use(landing, null, 90);

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, arrival);

        Assert.Equal([GateBlockKind.OppositeDirection], result.Blocks.Select(block => block.Kind));
    }

    [Fact]
    public void GoingAroundInTheSameDirection_IsNoOppositeTraffic()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState arrival = GoingAround(runway, "go-around", -9114);

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, arrival);

        Assert.DoesNotContain(result.Blocks, block => block.Kind == GateBlockKind.OppositeDirection);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(-10, false)]
    public void MissedApproachWithItsUseStillComing_IsOppositeDirection(double inSeconds, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo landing = Runway("OAK", "10L");
        AircraftState arrival = GoingAround(landing, "missed approach", -9114);
        LatLon threshold = LandingThreshold.Resolve(landing, new TestAirportGroundData().GetLayout("OAK"));
        arrival.LastRunwayUse = Use(landing, null, 100 + inSeconds) with
        {
            ToCome = inSeconds > 0 ? new RunwayUseToCome(threshold, landing.TrueHeading) : null,
        };

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, arrival);

        Assert.Equal(closes ? [new GateBlock(GateBlockKind.OppositeDirection, OtherCallsign, "3-9-6.j", null)] : [], result.Blocks);
    }

    [Theory]
    [InlineData(-40, 0, true)]
    [InlineData(40, 0, false)]
    [InlineData(-40, 2000, false)]
    public void GoingAroundToACloseParallel_AndTurnedOffIt(double turnedDeg, double leftFt, bool closes)
    {
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo landing = Runway("OAK", "10R");
        AircraftState arrival = GoingAround(landing, "go-around", -GeoMath.FeetPerNm);
        var left = new TrueHeading(landing.TrueHeading.Degrees - 90);
        arrival.Position = GeoMath.ProjectPoint(arrival.Position, left, leftFt / GeoMath.FeetPerNm);
        arrival.TrueTrack = new TrueHeading(arrival.TrueTrack.Degrees + turnedDeg);

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, arrival);

        Assert.Equal(closes ? [new GateBlock(GateBlockKind.OppositeDirection, OtherCallsign, "3-9-6.j", null)] : [], result.Blocks);
    }

    [Fact]
    public void LeavingTheBarWithAnotherPatternRunway_ClosesForTheOtherEnd()
    {
        RunwayInfo runway = Runway("SFO", "28R");
        RunwayInfo departing = Runway("SFO", "10L");
        AircraftState other = AtHoldShort(departing, "C172", OtherCallsign);
        var hold = (HoldingShortPhase)other.Phases!.CurrentPhase!;
        Assert.True(hold.SatisfyClearance(ClearanceType.RunwayCrossing));
        other.Phases.Add(new TakeoffPhase());
        other.Phases.DepartureRunway = departing;
        other.Phases.AssignedRunway = Runway("SFO", "10R");

        GateResult result = Takeoff(AtHoldShort(runway, "B738", DepartureCallsign), runway, other);

        Assert.Equal([new GateBlock(GateBlockKind.OppositeDirection, OtherCallsign, "3-9-6.j", null)], result.Blocks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(90.0)]
    public void PatternGoAroundFromTheOtherEnd_ClosesUntilItIsPastOrTurnedAway(double? turnDeg)
    {
        SimulationEngine engine = Load("OAK", OnFinal("C172", "VFR", "10L", 1.5));
        Send(engine, "GA");
        AiTestFixture.Tick(engine, 3);
        if (turnDeg is { } turn)
        {
            Send(engine, Heading(Arrival(engine), "OAK", "10L", turn));
        }

        FollowUntilPastOrTurnedAway(engine, "OAK", "10L", 0);
    }

    [Theory]
    [InlineData(2.5, "FH 099, CM 3000, SPD 62")]
    [InlineData(1.5, "FH 124")]
    public void PatternGoAroundVectoredAlongTheRunway_ClosesUntilItIsPastTheThreshold(double distanceNm, string vector)
    {
        SimulationEngine engine = Load("OAK", OnFinal("C172", "VFR", "10L", distanceNm));
        RunwayInfo runway = Runway("OAK", "28R");
        RunwayInfo landing = Runway("OAK", "10L");
        LatLon threshold = LandingThreshold.Resolve(landing, new TestAirportGroundData().GetLayout("OAK"));
        Send(engine, "GA");
        AiTestFixture.Tick(engine, 3);
        Send(engine, vector);

        for (int second = 0; second < 400; second++)
        {
            double pastFt = GeoMath.AlongTrackDistanceNm(Arrival(engine).Position, threshold, landing.TrueHeading) * GeoMath.FeetPerNm;
            if (pastFt >= 0)
            {
                return;
            }

            GateResult result = Takeoff(AtHoldShort(runway, "C172", DepartureCallsign), engine, runway);
            Assert.True(
                result.Blocks.Any(block => block.Kind == GateBlockKind.OppositeDirection),
                $"second {second}: open with the arrival {-pastFt:F0} ft short of the threshold"
            );
            AiTestFixture.Tick(engine, 1);
        }

        Assert.Fail("the arrival never reached the threshold");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(90, false)]
    public void LowApproachEndedShortOfTheThreshold_RecordsItsUseAlongTheRunway(double turnedDeg, bool records)
    {
        RunwayInfo landing = Runway("OAK", "10L");
        AircraftState arrival = LowApproachShortOfTheThreshold(landing);
        arrival.TrueTrack = new TrueHeading(landing.TrueHeading.Degrees + turnedDeg);

        arrival.Phases!.Clear(Context(arrival, landing, 0));

        Assert.Equal(records, arrival.LastRunwayUse is { AirborneAtSeconds: > 100 });
        Assert.Equal(0, arrival.RunwayOperationCount);
        RunwayInfo runway = Runway("OAK", "28R");
        GateResult result = Takeoff(AtHoldShort(runway, "C172", DepartureCallsign), runway, arrival);
        Assert.Equal(records, result.Blocks.Any(block => block.Kind == GateBlockKind.OppositeDirection));
    }

    [Fact]
    public void LowApproachEndedByAGoAround_LeavesTheGoAroundsRecord()
    {
        RunwayInfo landing = Runway("OAK", "10L");
        AircraftState arrival = LowApproachShortOfTheThreshold(landing);
        arrival.Phases!.Clear(Context(arrival, landing, 0));
        var goAround = new GoAroundPhase();
        arrival.Phases = WithPhase(landing, goAround);
        goAround.OnStart(Context(arrival, landing, 101));

        arrival.Position = Along(landing, 1000);
        goAround.OnTick(Context(arrival, landing, 130));
        arrival.Phases.Clear(Context(arrival, landing, 0));

        Assert.Equal(130, arrival.LastRunwayUse?.AirborneAtSeconds);
        Assert.Equal(0, arrival.RunwayOperationCount);
    }

    [Fact]
    public void MissedApproachFlownPastTupuc_LeavesTheGateOpen()
    {
        SimulationEngine engine = Load("VGT", OnFinal("C172", "IFR", "12L", 8));
        Send(engine, "CAPP I12L");
        AiTestFixture.TickUntil(engine, OtherCallsign, arrival => AlongFt(arrival, "VGT", "12L") > -1.5 * GeoMath.FeetPerNm, 600);
        Send(engine, "GA");
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition("TUPUC") ?? throw new InvalidOperationException("no TUPUC");
        var tupuc = new LatLon(lat, lon);
        AiTestFixture.TickUntil(engine, OtherCallsign, arrival => GeoMath.DistanceNm(arrival.Position, tupuc) < 1, 900);
        RunwayInfo runway = Runway("VGT", "30R");

        for (int second = 0; second < 180; second++)
        {
            AiTestFixture.Tick(engine, 1);
            GateResult result = Takeoff(AtHoldShort(runway, "C172", DepartureCallsign), engine, runway);
            Assert.DoesNotContain(result.Blocks, block => block.Kind == GateBlockKind.OppositeDirection);
        }
    }

    [Fact]
    public void GoingAroundFromTheOtherEnd_ClosesTheLandingGate()
    {
        RunwayInfo runway = Runway("OAK", "28R");
        AircraftState follower = Aircraft(DepartureCallsign, "C172", runway, Along(runway, -6 * GeoMath.FeetPerNm));
        follower.IsOnGround = false;
        follower.Altitude = runway.ElevationFt + 1900;
        follower.IndicatedAirspeed = 80;
        follower.Phases = WithPhase(runway, new FinalApproachPhase());
        AircraftState arrival = GoingAround(Runway("OAK", "10L"), "go-around", -9114);

        GateResult result = LandingGate.Evaluate(follower, Inputs(follower, runway, arrival));

        Assert.Contains(result.Blocks, block => block.Kind == GateBlockKind.OppositeDirection);
    }

    private static SimulationEngine Load(string airport, string aircraft)
    {
        string json = $$"""
            {
              "id": "gate-blind-spot", "name": "Gate blind spot", "artccId": "ZOA", "primaryAirportId": "{{airport}}",
              "aircraft": [ {{aircraft.Replace("FIELD", airport, StringComparison.Ordinal)}} ]
            }
            """;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(json, 7, MagneticDeclination.EvaluationDateUtc);
        AiTestFixture.Tick(engine, 1);
        return engine;
    }

    private static string OnFinal(string type, string rules, string runway, double distanceNm) =>
        $$"""
            {
              "id": "{{OtherCallsign}}", "aircraftId": "{{OtherCallsign}}", "aircraftType": "{{type}}", "transponderMode": "C",
              "airportId": "FIELD",
              "startingConditions": {
                "type": "OnFinal", "runway": "{{runway}}", "distanceFromRunway": {{distanceNm.ToString(CultureInfo.InvariantCulture)}}
              },
              "flightplan": {
                "rules": "{{rules}}", "departure": "KFIELD", "destination": "KFIELD", "cruiseAltitude": 5000, "cruiseSpeed": 110,
                "route": "", "remarks": "", "aircraftType": "{{type}}"
              },
              "presetCommands": []
            }
            """;

    private static AircraftState Arrival(SimulationEngine engine) =>
        engine.FindAircraft(OtherCallsign) ?? throw new InvalidOperationException($"{OtherCallsign} left the world");

    private static void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(OtherCallsign, command);
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    /// <summary>A heading command for the runway's heading turned by <paramref name="turnDeg"/>.</summary>
    private static string Heading(AircraftState aircraft, string airport, string designator, double turnDeg)
    {
        double trueDeg = Runway(airport, designator).TrueHeading.Degrees + turnDeg;
        double magnetic = new TrueHeading(trueDeg).ToMagnetic(aircraft.Declination).Degrees;
        return string.Create(CultureInfo.InvariantCulture, $"FH {(int)Math.Round(magnetic):000}");
    }

    private static double AlongFt(AircraftState aircraft, string airport, string designator) =>
        GateTraffic.AlongFt(aircraft.Position, Runway(airport, designator));

    /// <summary>
    /// The gate at 28R stays closed while the arrival is short of the far end of <paramref name="designator"/> and along it, and is open
    /// once it has turned away short of the threshold.
    /// </summary>
    private static void FollowUntilPastOrTurnedAway(SimulationEngine engine, string airport, string designator, int second)
    {
        RunwayInfo runway = Runway(airport, "28R");
        RunwayInfo landing = Runway(airport, designator);
        for (; second < 300; second++)
        {
            AircraftState arrival = Arrival(engine);
            double alongFt = GateTraffic.AlongFt(arrival.Position, landing);
            if (alongFt > landing.PavementLengthFt)
            {
                return;
            }

            GateResult result = Takeoff(AtHoldShort(runway, "C172", DepartureCallsign), engine, runway);
            bool turnedAway = GateTraffic.HasTurnedAway(arrival, landing);
            Assert.True(
                turnedAway != result.Blocks.Any(block => block.Kind == GateBlockKind.OppositeDirection),
                $"second {second}: {alongFt:F0} ft along, turned away {turnedAway}, {arrival.Phases?.CurrentPhase?.Name}"
            );
            if (turnedAway)
            {
                return;
            }

            AiTestFixture.Tick(engine, 1);
        }

        Assert.Fail("the arrival neither passed the runway nor turned away");
    }

    private static GateResult Takeoff(AircraftState departure, SimulationEngine engine, RunwayInfo runway) =>
        TakeoffGate.Evaluate(departure, Inputs(departure, runway, Arrival(engine)) with { NowSeconds = engine.Scenario!.ElapsedSeconds });

    /// <summary>A C172 on its low approach half a mile short of <paramref name="landing"/>'s threshold, ticked at 100 s.</summary>
    private static AircraftState LowApproachShortOfTheThreshold(RunwayInfo landing)
    {
        AircraftState arrival = Aircraft(OtherCallsign, "C172", landing, Along(landing, -0.5 * GeoMath.FeetPerNm));
        arrival.IsOnGround = false;
        arrival.Altitude = landing.ElevationFt + 100;
        arrival.IndicatedAirspeed = 70;
        var pass = new LowApproachPhase();
        arrival.Phases = WithPhase(landing, pass);
        pass.OnStart(Context(arrival, landing, 99));
        pass.OnTick(Context(arrival, landing, 100));
        return arrival;
    }

    private static PhaseContext Context(AircraftState aircraft, RunwayInfo runway, double now) =>
        new()
        {
            Aircraft = aircraft,
            ActiveRunways = ActiveRunways.Empty,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1,
            Runway = runway,
            FieldElevation = runway.ElevationFt,
            Logger = NullLogger.Instance,
            ScenarioElapsedSeconds = now,
        };

    private static AircraftState GoingAround(RunwayInfo landing, string flying, double alongFt)
    {
        AircraftState arrival = Aircraft(OtherCallsign, "B738", landing, Along(landing, alongFt));
        arrival.IsOnGround = false;
        arrival.Altitude = landing.ElevationFt + 500;
        arrival.IndicatedAirspeed = 160;
        arrival.VerticalSpeed = 1500;
        Phase phase = flying switch
        {
            "go-around" => new GoAroundPhase(),
            "low approach" => new LowApproachPhase(),
            _ => new ApproachNavigationPhase { Fixes = [], IsMissedApproach = true },
        };
        arrival.Phases = WithPhase(landing, phase);
        return arrival;
    }

    private static GateResult Takeoff(AircraftState departure, RunwayInfo runway, AircraftState other) =>
        TakeoffGate.Evaluate(departure, Inputs(departure, runway, other));

    private static GateInputs Inputs(AircraftState judged, RunwayInfo runway, AircraftState other) =>
        new()
        {
            Runway = runway,
            Layout = new TestAirportGroundData().GetLayout(runway.AirportId),
            Aircraft = [other, judged],
            AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
            NowSeconds = 100,
            LagSeconds = 5,
            Wind = null,
        };

    private static RunwayInfo Runway(string airport, string designator) =>
        NavigationDatabase.Instance.GetRunway(airport, designator) ?? throw new InvalidOperationException($"no runway {airport} {designator}");

    private static LatLon Along(RunwayInfo runway, double feet) =>
        GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, feet / GeoMath.FeetPerNm);

    private static PhaseList WithPhase(RunwayInfo runway, Phase phase)
    {
        var phases = new PhaseList { AssignedRunway = runway };
        phase.Status = PhaseStatus.Active;
        phases.Add(phase);
        return phases;
    }

    private static AircraftState Aircraft(string callsign, string type, RunwayInfo runway, LatLon position) =>
        new()
        {
            Callsign = callsign,
            AircraftType = type,
            AirportId = runway.AirportId,
            Position = position,
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt,
            IsOnGround = true,
        };

    private static AircraftState AtHoldShort(RunwayInfo runway, string type, string callsign)
    {
        var right = new TrueHeading(runway.TrueHeading.Degrees + 90);
        AircraftState aircraft = Aircraft(callsign, type, runway, GeoMath.ProjectPoint(Along(runway, 0), right, 600 / GeoMath.FeetPerNm));
        var bar = new HoldShortPoint
        {
            NodeId = 0,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = runway.Designator,
        };
        aircraft.Phases = WithPhase(runway, new HoldingShortPhase(bar, HoldShortArrival.HeldShort));
        return aircraft;
    }

    private static LastRunwayUse Use(RunwayInfo runway, double? rollStart, double? airborne) =>
        new(runway.AirportId, runway.Designator, rollStart, airborne, null);
}

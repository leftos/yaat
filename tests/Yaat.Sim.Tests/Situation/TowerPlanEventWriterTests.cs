using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Situation;

/// <summary>
/// The tower plan (<see cref="AircraftState.TowerPlan"/>) the sim events write without a command, at KOAK: a go-around keeps VFR
/// traffic, IFR traffic off a visual approach and traffic told to stay in the pattern with the tower, and transfers any other
/// IFR missed approach, at once, due past the landing threshold; a full-stop touchdown ends any plan; a pattern exit's
/// completion makes its transfer due past the runway end, and a live-traffic assume writes what the equivalent
/// clearance writes and hands the plan back with the shadow when its command is refused.
/// </summary>
public class TowerPlanEventWriterTests
{
    private const string Ifr = "SWA1234";
    private const string Vfr = "N152SP";

    private const string IfrOnFinal30 = """
        {
          "id": "tower-plan-ifr-final",
          "name": "IFR on the OAK 30 final",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "30", "distanceFromRunway": 6 },
              "flightplan": {
                "rules": "IFR", "departure": "KSJC", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    private const string VfrOn28R = """
        {
          "id": "tower-plan-vfr-departure",
          "name": "VFR lined up on OAK 28R",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "28R" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
                "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    private const string Heli = "N76SK";

    private const string HelicopterOnFinal28R = """
        {
          "id": "tower-plan-helicopter-final",
          "name": "Helicopter on the OAK 28R final",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N76SK",
              "aircraftType": "S76",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": 2 },
              "flightplan": {
                "rules": "VFR", "departure": "KHWD", "destination": "KOAK", "cruiseAltitude": 1000, "cruiseSpeed": 120,
                "route": "", "remarks": "", "aircraftType": "S76"
              }
            }
          ]
        }
        """;

    private const string Shadowed = "UAL123";

    public TowerPlanEventWriterTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static SimulationEngine Load(string scenarioJson)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(scenarioJson, 7, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        return engine;
    }

    private static AircraftState Send(SimulationEngine engine, string callsign, string command)
    {
        CommandResult result = engine.SendCommand(callsign, command);
        Assert.True(result.Success, $"{command}: {result.Message}");
        return engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");
    }

    private static void AssertPlan(AircraftState aircraft, AfterRunway afterRunway, string runway, int stamp, bool immediate)
    {
        TowerPlan plan = aircraft.TowerPlan ?? throw new Xunit.Sdk.XunitException($"{aircraft.Callsign}: no tower plan");
        Assert.Equal(
            (afterRunway, TransferAt.RunwayEndHalfMile, runway, stamp, immediate),
            (plan.AfterRunway, plan.TransferAt, plan.Runway.Designator, plan.OperationCount, plan.Immediate)
        );
    }

    [Fact]
    public void GoAround_Vfr_KeepsItInThePatternAtOnce()
    {
        SimulationEngine engine = Load(AiTestFixture.OnFinalAtOak);
        Send(engine, Vfr, "CLAND");

        AircraftState aircraft = Send(engine, Vfr, "GA");

        AssertPlan(aircraft, AfterRunway.Keep, "28R", aircraft.RunwayOperationCount, immediate: true);
    }

    [Fact]
    public void GoAround_IfrMissedApproach_TransfersItAtOnce()
    {
        SimulationEngine engine = Load(IfrOnFinal30);
        Send(engine, Ifr, "CAPP I30 OAK");

        AircraftState aircraft = Send(engine, Ifr, "GA");

        TowerPlan plan = aircraft.TowerPlan ?? throw new Xunit.Sdk.XunitException($"{aircraft.Callsign}: no tower plan");
        Assert.Equal(
            (AfterRunway.Transfer, TransferAt.PastThreshold, "30", aircraft.RunwayOperationCount, true),
            (plan.AfterRunway, plan.TransferAt, plan.Runway.Designator, plan.OperationCount, plan.Immediate)
        );
    }

    [Fact]
    public void GoAround_IfrOffAVisualApproach_KeepsItInThePatternAtOnce()
    {
        SimulationEngine engine = Load(IfrOnFinal30);
        Send(engine, Ifr, "RFIS");
        Send(engine, Ifr, "CVA 30");

        AircraftState aircraft = Send(engine, Ifr, "GA");

        AssertPlan(aircraft, AfterRunway.Keep, "30", aircraft.RunwayOperationCount, immediate: true);
    }

    [Fact]
    public void GoAround_WithClosedTraffic_KeepsItInThePatternAtOnce()
    {
        SimulationEngine engine = Load(AiTestFixture.OnFinalAtOak);
        Send(engine, Vfr, "CLAND");

        AircraftState aircraft = Send(engine, Vfr, "GA MRT");

        AssertPlan(aircraft, AfterRunway.Keep, "28R", aircraft.RunwayOperationCount, immediate: true);
    }

    [Fact]
    public void HelicopterFullStopTouchdownOnARunway_ClearsThePlan()
    {
        SimulationEngine engine = Load(HelicopterOnFinal28R);
        AircraftState aircraft = Send(engine, Heli, "CLAND");
        AssertPlan(aircraft, AfterRunway.FullStop, "28R", 0, immediate: false);

        aircraft = AiTestFixture.TickUntil(engine, Heli, ac => ac.IsOnGround, 600);

        Assert.Equal(1, aircraft.RunwayOperationCount);
        Assert.Null(aircraft.TowerPlan);
    }

    [Theory]
    [InlineData(AfterRunway.Keep)]
    [InlineData(AfterRunway.Transfer)]
    [InlineData(AfterRunway.FullStop)]
    public void FullStopTouchdown_ClearsAnyStandingPlan(AfterRunway standing)
    {
        SimulationEngine engine = Load(AiTestFixture.OnFinalAtOak);
        AircraftState aircraft = Send(engine, Vfr, "CLAND");
        // An option flown to a full stop: the landing-type plan stands at the touchdown.
        aircraft.TowerPlan = aircraft.TowerPlan! with
        {
            AfterRunway = standing,
        };

        aircraft = AiTestFixture.TickUntil(engine, Vfr, ac => ac.IsOnGround, 600);

        Assert.Null(aircraft.TowerPlan);
    }

    [Fact]
    public void PatternExitCompletion_TransfersItAtTheRunwayEndHalfMile()
    {
        SimulationEngine engine = Load(VfrOn28R);
        Send(engine, Vfr, "CTO MRC");
        AiTestFixture.TickUntil(engine, Vfr, ac => ac.Phases?.CurrentPhase is PatternExitPhase, 600);

        AircraftState aircraft = AiTestFixture.TickUntil(engine, Vfr, ac => ac.Phases?.CurrentPhase is not PatternExitPhase, 300);

        AssertPlan(aircraft, AfterRunway.Transfer, "28R", stamp: 0, immediate: true);
    }

    private static LiveTrafficSample Sample(
        LatLon position,
        double altitudeFt,
        double groundSpeedKts,
        double trackDeg,
        double verticalSpeedFpm,
        LiveTrafficSource source
    ) => new(0, position.Lat, position.Lon, altitudeFt, groundSpeedKts, trackDeg, verticalSpeedFpm, source, 4521);

    private static AircraftState Shadow(LiveTrafficSample sample, string departure, string destination)
    {
        var plan = new AircraftFlightPlan
        {
            HasFlightPlan = true,
            Departure = departure,
            Destination = destination,
        };
        AircraftState aircraft = LiveTrafficKinematics.CreateShadow(Shadowed, "B738", sample, plan);
        aircraft.ClearToFiledAltitude();
        return aircraft;
    }

    private static DispatchContext Ctx(AircraftState aircraft) =>
        TestDispatch.Context(new Random(1), findAircraft: cs => cs == Shadowed ? aircraft : null, listAircraft: () => [aircraft]);

    private static RunwayInfo Oak28R => NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("OAK 28R");

    /// <summary>A shadow 0.2 NM past the 28R threshold, 30 ft above the runway, descending: the assume seeds a cleared landing.</summary>
    private static AircraftState LandingShadow()
    {
        RunwayInfo runway = Oak28R;
        LatLon position = GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, 0.2);
        return Shadow(Sample(position, runway.ElevationFt + 30, 130, runway.TrueHeading.Degrees, -300, LiveTrafficSource.Stars), "KLAX", "KOAK");
    }

    [Fact]
    public void AssumedLanding_WritesFullStop()
    {
        AircraftState aircraft = LandingShadow();

        CommandResult result = CommandDispatcher.Dispatch(new AssumeCommand(), aircraft, Ctx(aircraft));

        Assert.True(result.Success, result.Message);
        AssertPlan(aircraft, AfterRunway.FullStop, "28R", aircraft.RunwayOperationCount, immediate: false);
    }

    [Fact]
    public void AssumedRollingTakeoff_WritesTheTakeoffClearancesTransfer()
    {
        RunwayInfo runway = Oak28R;
        LatLon position = GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, 0.3);
        AircraftState aircraft = Shadow(
            Sample(position, runway.ElevationFt, 80, runway.TrueHeading.Degrees, 0, LiveTrafficSource.Asdex),
            "KOAK",
            "KLAX"
        );

        CommandResult result = CommandDispatcher.Dispatch(new AssumeCommand(), aircraft, Ctx(aircraft));

        Assert.True(result.Success, result.Message);
        AssertPlan(aircraft, AfterRunway.Transfer, "28R", aircraft.RunwayOperationCount, immediate: true);
    }

    [Fact]
    public void RefusedAutoAssume_HandsThePlanBackWithTheShadow()
    {
        AircraftState aircraft = LandingShadow();
        CompoundCommand taxi = CommandParser.ParseCompound("TAXI A").Value!;

        CommandResult result = CommandDispatcher.DispatchCompound(taxi, aircraft, Ctx(aircraft));

        Assert.False(result.Success, result.Message);
        Assert.True(aircraft.IsShadow);
        Assert.Null(aircraft.TowerPlan);
    }
}

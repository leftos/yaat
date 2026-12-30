using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// One aircraft has pushed out into a ramp alley at KOAK and one arrival is bound for a stand up the same alley, runway 30 in use: AI
/// Ground gets both where they go.
/// </summary>
public class AlleyGridlockTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";

    /// <summary>Simulated seconds after which a run whose aircraft have not both arrived is hung.</summary>
    private const int HangGuardSeconds = 1200;

    /// <summary>From its push's end to the departure's own call for taxi, seconds.</summary>
    private const int CallsForTaxiAfterSeconds = 20;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AlleyGridlockTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("9", "A320", "PUSH S1", "9A")]
    [InlineData("27", "B738", "PUSH TE", "25")]
    public void TaxiIn_IntoTheAlleyAnAircraftHasJustPushedInto_BothGetThere(string stand, string type, string push, string arrivalStand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage(stand, type);
        CommandResult pushed = stage.Engine.SendCommand(Departure, push);
        Assert.True(pushed.Success, pushed.Message);
        AiTestFixture.TickUntil(stage.Engine, Departure, aircraft => aircraft.Phases?.CurrentPhase is HoldingAfterPushbackPhase, HangGuardSeconds);

        AssertBothGetThere(stage, ArrivalOnW5(stage, arrivalStand));
    }

    /// <summary>
    /// Runs the Ground brain over both, the departure asking for its taxi after its push, until it holds short of its runway and the
    /// arrival is on its stand.
    /// </summary>
    private static void AssertBothGetThere(Stage stage, AircraftState arrival)
    {
        AircraftState departure = stage.Departure;
        var run = new GroundBrainRun(stage.Engine, stage.Ground, [departure, arrival], 1);
        double start = stage.Engine.Scenario!.ElapsedSeconds;
        bool taxiAsked = false;
        for (int second = 1; (second <= HangGuardSeconds) && !BothArrived(); second++)
        {
            if (!taxiAsked && (departure.Phases?.CurrentPhase is HoldingAfterPushbackPhase))
            {
                taxiAsked = true;
                AskedAt(departure, PilotPendingRequestKind.Taxi, start + second + CallsForTaxiAfterSeconds);
            }

            run.Tick(start + second);
        }

        Assert.True(BothArrived(), $"hung: {Describe(departure)}; {Describe(arrival)}; {run.Issued}");

        bool BothArrived() =>
            (departure.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true }) && (arrival.Phases?.CurrentPhase is AtParkingPhase);

        static string Describe(AircraftState aircraft) =>
            $"{aircraft.Callsign} {aircraft.Phases?.CurrentPhase?.Name} at {aircraft.GroundSpeed:F0} kt, "
            + $"yielding to {aircraft.Ground.AutoYieldTarget}";
    }

    /// <summary>OAK Ground over a real engine, with the departure parked on its stand.</summary>
    private sealed record Stage(SimulationEngine Engine, AiPositionConfig Ground, AirportGroundLayout Layout, AircraftState Departure);

    private Stage NewStage(string standName, string type)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        // The first second fills the roster of positions that answer pilots; without it a standby never reaches the request.
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        GroundNode stand = GroundNodeOf(layout.FindParkingByName(standName), $"stand {standName}");
        LatLon ahead = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState departure = HoldingOnTheTaxiway(engine, layout, Departure, stand.Position, ahead);
        departure.AircraftType = type;
        SetPhase(departure, new AtParkingPhase(), layout);
        departure.Ground.ParkingSpot = standName;
        return new Stage(engine, ground, layout, departure);
    }

    /// <summary>An arrival stopped on exit W5, clear of runway 30, asking to taxi in: where the soak runs' arrivals stop.</summary>
    private static AircraftState ArrivalOnW5(Stage stage, string standName)
    {
        var at = new LatLon(37.714206, -122.231412);
        LatLon ahead = GeoMath.ProjectPoint(at, new TrueHeading(345), 0.05);
        AircraftState arrival = HoldingOnTheTaxiway(stage.Engine, stage.Layout, Arrival, at, ahead);
        SetPhase(arrival, new HoldingAfterExitPhase(), stage.Layout);
        TaxiInRequested(arrival, standName, stage.Engine.Scenario!.ElapsedSeconds);
        return arrival;
    }

    private static void SetPhase(AircraftState aircraft, Phase phase, AirportGroundLayout layout)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
    }
}

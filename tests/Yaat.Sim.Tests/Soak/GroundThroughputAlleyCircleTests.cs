using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Soak;
using Yaat.Sim.Tests.ControllerAi;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.Soak;

/// <summary>
/// AI Ground works KOAK while an arrival taxis for a stand up the ramp alley a departure has just pushed into: the throughput report
/// names the circle of waits the two end in.
/// </summary>
public class GroundThroughputAlleyCircleTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";
    private const int PushHangGuardSeconds = 1200;
    private const int CallsForTaxiAfterSeconds = 20;
    private const int RunSeconds = 900;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public GroundThroughputAlleyCircleTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AnArrivalBoundUpTheAlleyADepartureHasPushedInto_IsReportedAsAnAlleyCircle()
    {
        if (_zoa is null)
        {
            return;
        }

        GroundBrain? brain = null;
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            _zoa,
            7,
            [TestAiPositions.OakGround(_zoa)],
            "30",
            position => brain = new GroundBrain(position)
        );
        // The first second fills the roster of positions that answer pilots.
        AiTestFixture.Tick(engine, 1);
        AircraftState departure = PushedOffStand27(engine);
        ArrivalOnW5BoundFor25(engine);
        AskedAt(departure, PilotPendingRequestKind.Taxi, engine.Scenario!.ElapsedSeconds + CallsForTaxiAfterSeconds);

        var sampler = new GroundThroughputSampler([]) { AiWaits = brain!.WaitsOf };
        for (int t = 1; t <= RunSeconds; t++)
        {
            AiTestFixture.Tick(engine, 1);
            sampler.Sample(engine.World.GetSnapshot(), engine.Scenario.ElapsedSeconds);
        }

        GroundThroughputReport report = sampler.Build();
        string text = GroundThroughputReportText.Format(report, "KOAK alley");
        Assert.True(report.Circles.Count == 1, text);
        Assert.Equal([Arrival, Departure], report.Circles[0].Members);
        Assert.True(report.Circles[0].Kind == WaitCircleKind.Alley, text);
    }

    private static AircraftState PushedOffStand27(SimulationEngine engine)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        GroundNode stand = GroundNodeOf(layout.FindParkingByName("27"), "stand 27");
        LatLon ahead = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState departure = HoldingOnTheTaxiway(engine, layout, Departure, stand.Position, ahead);
        SetPhase(departure, new AtParkingPhase(), layout);
        departure.Ground.ParkingSpot = "27";
        CommandResult pushed = engine.SendCommand(Departure, "PUSH TE");
        Assert.True(pushed.Success, pushed.Message);
        return AiTestFixture.TickUntil(engine, Departure, a => a.Phases?.CurrentPhase is HoldingAfterPushbackPhase, PushHangGuardSeconds);
    }

    private static void ArrivalOnW5BoundFor25(SimulationEngine engine)
    {
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        var at = new LatLon(37.714206, -122.231412);
        AircraftState arrival = HoldingOnTheTaxiway(engine, layout, Arrival, at, GeoMath.ProjectPoint(at, new TrueHeading(345), 0.05));
        SetPhase(arrival, new HoldingAfterExitPhase(), layout);
        TaxiInRequested(arrival, "25", engine.Scenario!.ElapsedSeconds);
        // Typed as a person does: the report is what is tested, so the way in to the circle is given, not left to AI Ground's choice.
        CommandResult taxi = engine.SendCommand(Arrival, "TAXI W U TE @25");
        Assert.True(taxi.Success, taxi.Message);
    }

    private static void SetPhase(AircraftState aircraft, Phase phase, AirportGroundLayout layout)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
    }
}

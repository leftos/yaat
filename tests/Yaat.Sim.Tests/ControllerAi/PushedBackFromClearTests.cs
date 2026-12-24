using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.Authoring;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// A stand an aircraft takes (entering <see cref="AtParkingPhase"/>) clears the stand it once pushed back from, unless it
/// still owes the after-push call a tow ending on the stand left it, and a stand it leaves by taxi clears it too.
/// </summary>
public sealed class PushedBackFromClearTests : Yaat396StandTestBase
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public PushedBackFromClearTests(ITestOutputHelper output)
        : base(output)
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void EnteringAtParkingPhaseOnAnotherStand_ClearsPushedBackFrom()
    {
        AircraftState aircraft = EnterAtParking("S9", pushedBackFrom: "S5", InitialCallupPlan.None);

        Assert.Null(aircraft.Ground.PushedBackFrom);
        Assert.Equal("S9", aircraft.Ground.ParkingSpot);
    }

    [Fact]
    public void EnteringAtParkingPhaseOwingTheAfterPushCall_KeepsPushedBackFrom()
    {
        AircraftState aircraft = EnterAtParking("S9", pushedBackFrom: "S5", InitialCallupPlan.AfterPush);

        Assert.Equal("S5", aircraft.Ground.PushedBackFrom);
        Assert.Equal("S9", aircraft.Ground.ParkingSpot);
    }

    /// <summary>
    /// An aircraft that pushed back once (origin stand 25) and owes the after-push call, given a taxi that waits on its stand
    /// and then goes once the blocker leaves: the after-push call is dropped, and the stale origin goes with it.
    /// </summary>
    [Fact]
    public void EndingAStandWait_ClearsPushedBackFrom()
    {
        if (Build(TrainingFixtures.IdA) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = Aircraft(engine, "SWA5456");
        aircraft.Ground.PushedBackFrom = "25";
        aircraft.Ground.InitialCallup = InitialCallupPlan.AfterPush;
        aircraft.Ground.InitialCallupDecisionProcessed = false;
        aircraft.Ground.HasAnnouncedReady = true;
        Send(engine, "SWA5456", TaxiOut);
        engine.TickOneSecond();
        Assert.True(aircraft.Phases?.CurrentPhase is TaxiingPhase { WaitsOnStand: true }, "the taxi should wait on its stand for the blocker");
        Assert.Equal(InitialCallupPlan.AfterPush, aircraft.Ground.InitialCallup);
        Assert.Equal("25", aircraft.Ground.PushedBackFrom);

        engine.DeleteAircraft("SWA1905", "DEL");
        engine.TickOneSecond();

        Assert.Null(aircraft.Ground.ParkingSpot);
        Assert.Equal(InitialCallupPlan.None, aircraft.Ground.InitialCallup);
        Assert.Null(aircraft.Ground.PushedBackFrom);
    }

    /// <summary>
    /// A real tow from OAK stand 26 onto stand 25: the terminus stand keeps the origin stand for the after-push call, and
    /// the crew still calls ready to taxi from the stand the tow ended on.
    /// </summary>
    [Fact]
    public void TowingFromOneOakStandOntoAnother_KeepsTheOriginAndStillCallsAfterPush()
    {
        if (_zoa is null)
        {
            return;
        }

        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(TowScenarioJson(), 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        scenario.SetAiStaffedPositions([TestAiPositions.OakGround(_zoa)]);
        var said = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entry => said.Add(entry);

        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft("SWA1360"));
        bool parked = TickUntil(engine, () => (aircraft.Phases?.CurrentPhase is AtParkingPhase) && (aircraft.Ground.ParkingSpot == "25"), 600);
        Assert.True(parked, $"the tow should park the aircraft on 25 (phase {aircraft.Phases?.CurrentPhase?.Name ?? "none"})");
        Assert.Equal("26", aircraft.Ground.PushedBackFrom);
        Assert.Equal(InitialCallupPlan.AfterPush, aircraft.Ground.InitialCallup);
        Assert.False(aircraft.Ground.InitialCallupDecisionProcessed);

        Assert.True(TickUntil(engine, () => aircraft.Ground.InitialCallupDecisionProcessed, 120), "the after-push call should fire");
        Assert.Contains(said, entry => (entry.Callsign == "SWA1360") && entry.Message.Contains("at gate 25", StringComparison.Ordinal));
    }

    private static AircraftState EnterAtParking(string stand, string pushedBackFrom, InitialCallupPlan callup)
    {
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("OAK") ?? throw new InvalidOperationException("OAK layout missing");
        GroundNode node = layout.FindParkingByName(stand) ?? throw new InvalidOperationException($"OAK has no stand {stand}");
        var aircraft = new AircraftState
        {
            Callsign = "N9PSH",
            AircraftType = "B738",
            Position = node.Position,
            TrueHeading = new TrueHeading(0),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        aircraft.Ground.ParkingSpot = stand;
        aircraft.Ground.PushedBackFrom = pushedBackFrom;
        aircraft.Ground.InitialCallup = callup;
        aircraft.Phases.Add(new AtParkingPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        return aircraft;
    }

    private static string TowScenarioJson() =>
        """
            {
              "id": "pushed-back-from-tow",
              "name": "Tow from OAK stand 26 onto stand 25",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "a1",
                  "aircraftId": "SWA1360",
                  "aircraftType": "B737",
                  "transponderMode": "C",
                  "startingConditions": { "type": "Parking", "parking": "26" },
                  "flightplan": {
                    "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                    "route": "", "remarks": "", "aircraftType": "B737"
                  },
                  "presetCommands": [ { "id": "p0", "command": "PUSH @25", "timeOffset": 0 } ]
                }
              ]
            }
            """;

    private static bool TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int second = 0; second < maxSeconds; second++)
        {
            if (done())
            {
                return true;
            }

            engine.TickOneSecond();
        }

        return done();
    }
}

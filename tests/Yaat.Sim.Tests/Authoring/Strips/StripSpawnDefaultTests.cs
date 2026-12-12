using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Authoring.Strips;

/// <summary>
/// The default spawn placement, one test per row of the strip editor's case table, on the real ZOA configuration. Each
/// row that the engine can reach also runs the bare engine over the same aircraft and asserts it put the strip where the
/// pure function says: the engine's print paths and the editor read one function.
/// </summary>
public class StripSpawnDefaultTests
{
    private const string Departure = "SWA1234";
    private const string Arrival = "ASA451";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StripSpawnDefaultTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TowerDeparture_NoEntry_GoesToTheFirstGroundBayRackOne()
    {
        if (_zoa is null)
        {
            return;
        }

        StripSpawnTarget target = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR", "OAK", null);

        Assert.Equal(StripSpawnTargetKind.Bay, target.Kind);
        Assert.Equal("Ground 1", target.Bay!.Bay.Name);
        Assert.Equal(0, target.Rack);
        Assert.Equal("OAK", target.FacilityId);
        Assert.True(target.ShowDestination);
        Assert.False(target.IsConfigured);
        AssertEngineAgreesAtSpawn(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR", null, target);
    }

    [Fact]
    public void ConfiguredEntry_WinsForAnyStudent_AndClampsTheRack()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay local = Own("OAK_TWR", "Local 1");
        var assignment = new ScenarioStripBayAssignment("OAK", local.Bay.Id, 99);

        StripSpawnTarget target = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR", "OAK", assignment);

        Assert.Equal(StripSpawnTargetKind.Bay, target.Kind);
        Assert.Equal(local.Bay.Id, target.Bay!.Bay.Id);
        Assert.Equal(local.Bay.NumberOfRacks - 1, target.Rack);
        Assert.True(target.IsConfigured);
        AssertEngineAgreesAtSpawn(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR", assignment, target);
    }

    [Fact]
    public void GroundDeparture_NoEntry_GoesToTheDeparturePrinter()
    {
        if (_zoa is null)
        {
            return;
        }

        StripSpawnTarget target = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_GND", "GND", "OAK", null);

        Assert.Equal(StripSpawnTargetKind.DeparturePrinter, target.Kind);
        Assert.Equal("OAK", target.FacilityId);
        AssertEngineAgreesAtSpawn(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_GND", "GND", null, target);
    }

    [Fact]
    public void CenterDeparture_NoEntry_PrinterWhenThePositionOwnsABay_ElseNoStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        bool ownsABay = _zoa.GetAllAccessibleStripBays("OAK_36_CTR").Any(b => !b.IsExternal);

        StripSpawnTarget target = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_36_CTR", "CTR", "OAK", null);

        Assert.Equal(ownsABay ? StripSpawnTargetKind.DeparturePrinter : StripSpawnTargetKind.None, target.Kind);
        AssertEngineAgreesAtSpawn(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_36_CTR", "CTR", null, target);
    }

    [Fact]
    public void ApproachDeparture_NoEntry_NothingAtSpawn_ThenThePositionsBayOnTheTakeoffRoll()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = OnGroundAt("FAT", "KFAT", "KLAX");
        StripSpawnTarget target = Resolve(json, "FAT_F_APP", "APP", "FAT", null);

        Assert.Equal(StripSpawnTargetKind.TakeoffRollBay, target.Kind);
        Assert.Equal("FRIANT", target.Bay!.Bay.Name);
        Assert.Equal(0, target.Rack);

        SimulationEngine engine = Engine(json, "FAT_F_APP", "APP");
        AircraftState aircraft = engine.FindAircraft(Departure)!;
        engine.AfterAircraftSpawned(aircraft);
        Assert.Empty(engine.Strips.Items);

        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(new TakeoffPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        engine.TickAutoApproachDepartureStrips();

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal(target.Bay.Bay.Id, strip.BayId);
        Assert.Equal(target.Rack, strip.Rack);
        Assert.Equal(target.FacilityId, strip.FacilityId);
        Assert.Equal(target, StripSpawnDefault.ResolveTakeoffRoll(StripCheckInputs.From(engine.Scenario!)));
    }

    [Fact]
    public void ApproachDeparture_ConfiguredEntry_PlacesAtSpawn()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay other = _zoa.GetAllAccessibleStripBays("FAT_F_APP").First(b => (!b.IsExternal) && (b.Bay.Name != "FRIANT"));
        var assignment = new ScenarioStripBayAssignment(other.Owner.Id, other.Bay.Id, 0);
        string json = OnGroundAt("FAT", "KFAT", "KLAX");

        StripSpawnTarget target = Resolve(json, "FAT_F_APP", "APP", "FAT", assignment);

        Assert.Equal(StripSpawnTargetKind.Bay, target.Kind);
        Assert.Equal(other.Bay.Id, target.Bay!.Bay.Id);
        AssertEngineAgreesAtSpawn(json, "FAT_F_APP", "APP", assignment, target);
    }

    [Fact]
    public void ApproachDeparture_Airborne_NoEntry_NoStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = Airborne(OnGroundAt("FAT", "KFAT", "KLAX"));
        StripSpawnTarget target = Resolve(json, "FAT_F_APP", "APP", "FAT", null);

        Assert.Equal(StripSpawnTarget.None, target);
        AssertEngineAgreesAtSpawn(json, "FAT_F_APP", "APP", null, target);
    }

    [Fact]
    public void ApproachDeparture_Airborne_ConfiguredEntry_StillWins()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay other = _zoa.GetAllAccessibleStripBays("FAT_F_APP").First(b => (!b.IsExternal) && (b.Bay.Name != "FRIANT"));
        var assignment = new ScenarioStripBayAssignment(other.Owner.Id, other.Bay.Id, 0);
        string json = Airborne(OnGroundAt("FAT", "KFAT", "KLAX"));

        StripSpawnTarget target = Resolve(json, "FAT_F_APP", "APP", "FAT", assignment);

        Assert.Equal(StripSpawnTargetKind.Bay, target.Kind);
        Assert.NotNull(target.Bay);
        Assert.Equal(other.Bay.Id, target.Bay.Bay.Id);
        AssertEngineAgreesAtSpawn(json, "FAT_F_APP", "APP", assignment, target);
    }

    [Fact]
    public void Arrival_FacilityWithArrivalStripsOff_PrintsNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        StripSpawnTarget target = Resolve(InboundToOak(), "OAK_TWR", "TWR", "OAK", null);

        Assert.Equal(StripSpawnTargetKind.ArrivalStripsOff, target.Kind);
        SimulationEngine engine = Engine(InboundToOak(), "OAK_TWR", "TWR");
        engine.TickAutoArrivalStrips();
        Assert.Empty(engine.Strips.Items);
    }

    [Fact]
    public void Arrival_FacilityWithArrivalStripsOn_PrintsToTheArrivalPrinter_AndIgnoresAConfiguredBay()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay nct = _zoa.GetAllAccessibleStripBays("OAK_APP").First(b => !b.IsExternal);
        var assignment = new ScenarioStripBayAssignment(nct.Owner.Id, nct.Bay.Id, 0);

        StripSpawnTarget target = Resolve(InboundToOak(), "OAK_APP", "APP", "OAK", null);
        StripSpawnTarget configured = Resolve(InboundToOak(), "OAK_APP", "APP", "OAK", assignment);

        Assert.Equal(StripSpawnTargetKind.ArrivalPrinter, target.Kind);
        Assert.Equal("NCT", target.FacilityId);
        Assert.Equal(target, configured);
        SimulationEngine engine = Engine(InboundToOak(), "OAK_APP", "APP");
        engine.TickAutoArrivalStrips();
        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal(target.FacilityId, strip.FacilityId);
        Assert.Equal([strip.Id], engine.Strips.ArrivalPrinterQueue);
    }

    [Fact]
    public void PatternFlight_DepartureAndDestinationPrimary_TakesTheDepartureRules()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = OnGroundAt("OAK", "KOAK", "KOAK");
        StripSpawnTarget target = Resolve(json, "OAK_TWR", "TWR", "OAK", null);

        Assert.Equal(StripSpawnTargetKind.Bay, target.Kind);
        Assert.Equal("Ground 1", target.Bay!.Bay.Name);
        AssertEngineAgreesAtSpawn(json, "OAK_TWR", "TWR", null, target);
    }

    [Fact]
    public void NeitherAirportPrimary_NoStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        string json = OnGroundAt("OAK", "KSJC", "KSFO");
        StripSpawnTarget target = Resolve(json, "OAK_TWR", "TWR", "OAK", null);

        Assert.Equal(StripSpawnTargetKind.None, target.Kind);
        AssertEngineAgreesAtSpawn(json, "OAK_TWR", "TWR", null, target);
    }

    [Fact]
    public void Shadow_IsNoDepartureStripAircraft()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = Engine(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR");
        AircraftState aircraft = engine.FindAircraft(Departure)!;
        Assert.True(StripSpawnDefault.IsDepartureStripAircraft(aircraft, "OAK"));

        aircraft.LiveTraffic = new AircraftLiveTraffic();
        engine.AfterAircraftSpawned(aircraft);

        Assert.False(StripSpawnDefault.IsDepartureStripAircraft(aircraft, "OAK"));
        Assert.Empty(engine.Strips.Items);
    }

    [Fact]
    public void NoConfig_NoStudentCallsign_OrNoOwnBay_NoStrip()
    {
        if (_zoa is null)
        {
            return;
        }

        ScenarioAircraft aircraft = Aircraft(OnGroundAt("OAK", "KOAK", "KSFO"));

        Assert.Equal(StripSpawnTarget.None, StripSpawnDefault.Resolve(new StripCheckInputs(null, "OAK_TWR", "TWR", "OAK"), aircraft, null));
        Assert.Equal(StripSpawnTarget.None, StripSpawnDefault.Resolve(new StripCheckInputs(_zoa, "", null, "OAK"), aircraft, null));
        Assert.Equal(StripSpawnTarget.None, StripSpawnDefault.Resolve(new StripCheckInputs(_zoa, "ZZZ_TWR", "TWR", "OAK"), aircraft, null));
    }

    [Theory]
    [InlineData(29.9, 1.0, false)]
    [InlineData(30.0, 10.0, true)]
    [InlineData(30.0, 10.05, false)]
    [InlineData(250.0, 40.0, true)]
    public void ArrivalPrintDue_NeedsThirtyKnotsAndTwentyMinutes(double groundSpeedKts, double distanceNm, bool due)
    {
        Assert.Equal(30.0, StripSpawnDefault.ArrivalMinGroundSpeedKts);
        Assert.Equal(due, StripSpawnDefault.IsArrivalPrintDue(distanceNm, groundSpeedKts, out _));
    }

    [Fact]
    public void DefaultText_NamesTheDestination()
    {
        if (_zoa is null)
        {
            return;
        }

        StripSpawnTarget tower = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR", "OAK", null);
        StripSpawnTarget ground = Resolve(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_GND", "GND", "OAK", null);

        Assert.Equal("YAAT default: OAK Ground 1, rack 1. Set a spawn bay to override.", StripSpawnDefault.DefaultText(tower));
        Assert.Equal("YAAT default: the departure printer. Set a spawn bay to override.", StripSpawnDefault.DefaultText(ground));
    }

    [Fact]
    public void DeparturePrintOwner_TowerWithAGroundBay_TakesThatBaysFacilityAndFlag()
    {
        if (_zoa is null)
        {
            return;
        }

        AccessibleBay ground = Own("FAT_TWR", "GROUND");

        (string facilityId, bool showDestination) = StripSpawnDefault.DeparturePrintOwner(new StripCheckInputs(_zoa, "FAT_TWR", "TWR", "FAT"));

        Assert.Equal(ground.Owner.Id, facilityId);
        Assert.Equal(ground.Owner.FlightStripsConfiguration?.DisplayDestinationAirportIds ?? false, showDestination);
    }

    [Fact]
    public void DeparturePrintOwner_TowerWithoutAGroundBay_TakesItsFirstOwnBaysFacilityAndFlag()
    {
        if (_zoa is null)
        {
            return;
        }

        IReadOnlyList<AccessibleBay> bays = _zoa.GetAllAccessibleStripBays("SMF_TWR");
        Assert.DoesNotContain(bays, b => (!b.IsExternal) && b.Bay.Name.StartsWith("Ground", StringComparison.OrdinalIgnoreCase));
        AccessibleBay own = bays.First(b => !b.IsExternal);

        (string facilityId, bool showDestination) = StripSpawnDefault.DeparturePrintOwner(new StripCheckInputs(_zoa, "SMF_TWR", "TWR", "SMF"));

        Assert.Equal(own.Owner.Id, facilityId);
        Assert.Equal(own.Owner.FlightStripsConfiguration?.DisplayDestinationAirportIds ?? false, showDestination);
    }

    [Fact]
    public void DeparturePrintOwner_NoConfigOrNoOwnBay_IsNoFacilityAndNoDestination()
    {
        Assert.Equal(("", false), StripSpawnDefault.DeparturePrintOwner(new StripCheckInputs(null, "OAK_TWR", "TWR", "OAK")));

        if (_zoa is null)
        {
            return;
        }

        Assert.Equal(("", false), StripSpawnDefault.DeparturePrintOwner(new StripCheckInputs(_zoa, "ZZZ_TWR", "TWR", "OAK")));
        Assert.Equal(("", false), StripSpawnDefault.DeparturePrintOwner(new StripCheckInputs(_zoa, "", "TWR", "OAK")));
    }

    /// <summary>
    /// The amendment reprint's printer owner is the shared spawn rule's, not a second copy of it: the strip it puts on
    /// the departure printer carries <see cref="StripSpawnDefault.DeparturePrintOwner"/>'s facility, and that facility's
    /// destination-in-field-8 flag applied to the amended plan.
    /// </summary>
    [Fact]
    public void AmendmentReprint_TakesItsFacilityAndDestinationFlagFromTheSharedPrinterRule()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = Engine(OnGroundAt("OAK", "KOAK", "KSFO"), "OAK_TWR", "TWR");
        AircraftState aircraft = engine.FindAircraft(Departure)!;
        engine.AfterAircraftSpawned(aircraft);
        var host = new AttendanceActionHost();

        ActionOutcome outcome = engine.Actions.Issue(new ActionInput(Departure, "FP B738/L 350 OAK LAX", "conn-1", "XX", Baked: null), host);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        (string facilityId, bool showDestination) = StripSpawnDefault.DeparturePrintOwner(StripCheckInputs.From(engine.Scenario!));
        StripItemRecord reprinted = engine.Strips.Items[Assert.Single(engine.Strips.DeparturePrinterQueue)];

        Assert.Equal("OAK", facilityId);
        Assert.True(showDestination);
        Assert.Equal(facilityId, reprinted.FacilityId);
        string expectedField8 = showDestination
            ? $"{aircraft.FlightPlan.Departure} {aircraft.FlightPlan.Destination}"
            : aircraft.FlightPlan.Departure;
        Assert.Equal(expectedField8, reprinted.FieldValues[StripMutations.FieldIdx8A]);
    }

    [Fact]
    public void Inputs_FromAScenario_ResolveTheStudentPosition()
    {
        if (_zoa is null)
        {
            return;
        }

        Scenario scenario = ScenarioDocument.Read(OnGroundAt("OAK", "KOAK", "KSFO")).Scenario;
        scenario.StudentPositionId = "01GEAMB98RKCPP9HCNPW5AVDA5";

        var inputs = StripCheckInputs.From(scenario, _zoa);

        Assert.Equal(new StripCheckInputs(_zoa, "OAK_TWR", "TWR", "OAK"), inputs);
        Assert.Equal(new StripCheckInputs(null, "", null, "OAK"), StripCheckInputs.From(scenario, null));
    }

    private StripSpawnTarget Resolve(string json, string callsign, string type, string primary, ScenarioStripBayAssignment? assignment) =>
        StripSpawnDefault.Resolve(new StripCheckInputs(_zoa, callsign, type, primary), Aircraft(json), assignment);

    // The on-ground fixture lifted into the air: an airborne Coordinates spawn over the field.
    private static string Airborne(string json) =>
        json.Replace("\"altitude\": 336,", "\"altitude\": 3000,", StringComparison.Ordinal)
            .Replace("\"altitude\": 9,", "\"altitude\": 1500,", StringComparison.Ordinal)
            .Replace("\"speed\": 0", "\"speed\": 180", StringComparison.Ordinal);

    private static ScenarioAircraft Aircraft(string json) => ScenarioDocument.Read(json).Scenario.Aircraft[0];

    private AccessibleBay Own(string positionCallsign, string bayName) =>
        _zoa!.GetAllAccessibleStripBays(positionCallsign).Single(b => b.Bay.Name == bayName);

    private SimulationEngine Engine(string json, string positionCallsign, string positionType)
    {
        SimulationEngine engine = AiTestFixture.Load(json, _zoa!, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars(positionCallsign, positionCallsign[..3], 3, "O");
        scenario.StudentPositionType = positionType;
        engine.InitializeFromArtcc();
        return engine;
    }

    // Spawns the aircraft on the bare engine and asserts the strip sits where the target says, or that there is none.
    private void AssertEngineAgreesAtSpawn(
        string json,
        string positionCallsign,
        string positionType,
        ScenarioStripBayAssignment? assignment,
        StripSpawnTarget target
    )
    {
        SimulationEngine engine = Engine(json, positionCallsign, positionType);
        if (assignment is not null)
        {
            engine.Scenario!.InitialStripBayByCallsign[Departure] = assignment;
        }

        engine.AfterAircraftSpawned(engine.FindAircraft(Departure)!);

        if (target.Kind is not (StripSpawnTargetKind.Bay or StripSpawnTargetKind.DeparturePrinter))
        {
            Assert.Empty(engine.Strips.Items);
            return;
        }

        StripItemRecord strip = Assert.Single(engine.Strips.Items.Values);
        Assert.Equal(target.FacilityId, strip.FacilityId);
        Assert.Equal(target.Kind == StripSpawnTargetKind.Bay ? target.Bay!.Bay.Id : "", strip.BayId);
        Assert.Equal(target.Kind == StripSpawnTargetKind.Bay ? [] : [strip.Id], engine.Strips.DeparturePrinterQueue);
        if (target.Kind == StripSpawnTargetKind.Bay)
        {
            Assert.Equal(target.Rack, strip.Rack);
        }
    }

    private static string OnGroundAt(string primary, string departure, string destination) =>
        $$"""
            {
              "id": "strip-default",
              "name": "Strip default",
              "artccId": "ZOA",
              "primaryAirportId": "{{primary}}",
              "aircraft": [
                {
                  "id": "01KSTRIPDEFAULT00000000001",
                  "aircraftId": "{{Departure}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": {{(primary == "FAT" ? "36.7762" : "37.7213")}}, "lon": {{(
                primary == "FAT" ? "-119.7181" : "-122.2208"
            )}} },
                    "altitude": {{(primary == "FAT" ? "336" : "9")}},
                    "heading": 290,
                    "speed": 0
                  },
                  "flightplan": {
                    "rules": "IFR",
                    "departure": "{{departure}}",
                    "destination": "{{destination}}",
                    "cruiseAltitude": 24000,
                    "cruiseSpeed": 250,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "B738"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "airportId": "{{primary}}",
                  "difficulty": "Easy"
                }
              ]
            }
            """;

    private static string InboundToOak() =>
        $$"""
            {
              "id": "strip-default-arrival",
              "name": "Strip default arrival",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "01KSTRIPDEFAULT00000000002",
                  "aircraftId": "{{Arrival}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": {
                    "type": "Coordinates",
                    "coordinates": { "lat": 37.7213, "lon": -121.37 },
                    "altitude": 8000,
                    "heading": 270,
                    "speed": 250
                  },
                  "flightplan": {
                    "rules": "IFR",
                    "departure": "KSEA",
                    "destination": "KOAK",
                    "cruiseAltitude": 35000,
                    "cruiseSpeed": 250,
                    "route": "",
                    "remarks": "",
                    "aircraftType": "B738"
                  },
                  "presetCommands": [],
                  "spawnDelay": 0,
                  "airportId": "OAK",
                  "difficulty": "Easy"
                }
              ]
            }
            """;
}

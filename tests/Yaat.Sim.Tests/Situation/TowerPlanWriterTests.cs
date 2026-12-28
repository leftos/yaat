using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Situation;

/// <summary>
/// The tower plan (<see cref="AircraftState.TowerPlan"/>) each command writes through the real dispatch path at KOAK: the takeoff
/// clearance by its departure instruction, the landing and option clearances (only an IFR low approach transfers), closed traffic at
/// once unless an option is still to be flown, pattern entries and sequencing unless a landing-type plan stands, approach
/// clearances (in place too) re-deriving an option still to come, a cancelled IFR plan, an on-final spawn, a vector on a
/// pattern exit, WARP, a queued block when it fires, and nothing from a dry run that is refused.
/// </summary>
public class TowerPlanWriterTests
{
    private const string Ifr = "SWA1234";
    private const string Vfr = "N152SP";

    public TowerPlanWriterTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static string Scenario(string callsign, string type, string startingConditions, string flightPlan) =>
        $$"""
            {
              "id": "tower-plan",
              "name": "Tower plan at OAK",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "a1",
                  "aircraftId": "{{callsign}}",
                  "aircraftType": "{{type}}",
              "airportId": "OAK",
                  "transponderMode": "C",
                  "startingConditions": {{startingConditions}},
                  "flightplan": {{flightPlan}}
                }
              ]
            }
            """;

    private const string IfrFromSjc = """
        {
          "rules": "IFR", "departure": "KSJC", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
          "route": "", "remarks": "", "aircraftType": "B738"
        }
        """;

    private static string VfrPlan(string departure) =>
        $$"""
            {
              "rules": "VFR", "departure": "{{departure}}", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100,
              "route": "", "remarks": "", "aircraftType": "C172"
            }
            """;

    /// <summary>An IFR B738 lined up on 30, filed on the NIMI6 radar-vectors SID.</summary>
    private static SimulationEngine IfrDepartureOn30() => Load(LocalRulesTests.RvSidDepartureOn30);

    /// <summary>A VFR C172 lined up on 28R for the local pattern.</summary>
    private static SimulationEngine VfrDepartureOn28R() =>
        Load(Scenario(Vfr, "C172", """{ "type": "OnRunway", "runway": "28R" }""", VfrPlan("KOAK")));

    /// <summary>A VFR C172 4 NM out on the 28R final.</summary>
    private static SimulationEngine VfrOnFinal28R() => Load(AiTestFixture.OnFinalAtOak);

    /// <summary>An IFR B738 from KSJC 6 NM out on the 30 final.</summary>
    private static SimulationEngine IfrOnFinal30() =>
        Load(Scenario(Ifr, "B738", """{ "type": "OnFinal", "runway": "30", "distanceFromRunway": 6 }""", IfrFromSjc));

    /// <summary>A VFR C172 at 1,500 ft about 5 NM north of the field, heading south.</summary>
    private static SimulationEngine VfrNorthOfTheField() =>
        Load(
            Scenario(
                Vfr,
                "C172",
                """{ "type": "Coordinates", "coordinates": { "lat": 37.80, "lon": -122.22 }, "altitude": 1500, "heading": 180, "speed": 100 }""",
                VfrPlan("KHWD")
            )
        );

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

    private static void AssertPlan(AircraftState aircraft, AfterRunway afterRunway, TransferAt transferAt, string runway, bool immediate)
    {
        TowerPlan plan = aircraft.TowerPlan ?? throw new Xunit.Sdk.XunitException($"{aircraft.Callsign}: no tower plan");
        Assert.Equal(
            (afterRunway, transferAt, runway, aircraft.RunwayOperationCount, immediate),
            (plan.AfterRunway, plan.TransferAt, plan.Runway.Designator, plan.OperationCount, plan.Immediate)
        );
    }

    /// <summary>The plan the 28R takeoff clearance wrote before liftoff, in effect at once, stamped before the liftoff counted.</summary>
    private static void AssertTakeoffPlan(AircraftState aircraft, AfterRunway afterRunway, TransferAt transferAt)
    {
        TowerPlan plan = aircraft.TowerPlan ?? throw new Xunit.Sdk.XunitException($"{aircraft.Callsign}: no tower plan");
        Assert.Equal(
            (afterRunway, transferAt, "28R", 0, true),
            (plan.AfterRunway, plan.TransferAt, plan.Runway.Designator, plan.OperationCount, plan.Immediate)
        );
    }

    [Theory]
    [InlineData("CTO", AfterRunway.Transfer, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO H330", AfterRunway.Transfer, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO RH", AfterRunway.Transfer, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO OC", AfterRunway.Transfer, TransferAt.RunwayEndHalfMile)]
    public void CTO_PerDepartureInstruction_WritesPlan(string command, AfterRunway afterRunway, TransferAt transferAt)
    {
        AircraftState aircraft = Send(IfrDepartureOn30(), Ifr, command);

        AssertPlan(aircraft, afterRunway, transferAt, "30", immediate: true);
    }

    [Theory]
    [InlineData("CTO", AfterRunway.Transfer, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO MLT", AfterRunway.Keep, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO MRT", AfterRunway.Keep, TransferAt.RunwayEndHalfMile)]
    [InlineData("CTO MRC", AfterRunway.Transfer, TransferAt.ExitHeading)]
    [InlineData("CTO MLD", AfterRunway.Transfer, TransferAt.ExitHeading)]
    public void CTO_Vfr_PerDepartureInstruction_WritesPlan(string command, AfterRunway afterRunway, TransferAt transferAt)
    {
        AircraftState aircraft = Send(VfrDepartureOn28R(), Vfr, command);

        AssertPlan(aircraft, afterRunway, transferAt, "28R", immediate: true);
    }

    [Fact]
    public void FlyHeading_DuringAPatternExit_TransfersAtTheRunwayEndHalfMile()
    {
        SimulationEngine engine = VfrDepartureOn28R();
        Send(engine, Vfr, "CTO MRC");
        AiTestFixture.TickUntil(engine, Vfr, ac => (!ac.IsOnGround) && (ac.Altitude > 300), 300);

        AircraftState aircraft = Send(engine, Vfr, "FH 330");

        AssertTakeoffPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile);
    }

    [Fact]
    public void FlyHeading_LeavesPlan()
    {
        SimulationEngine engine = VfrDepartureOn28R();
        Send(engine, Vfr, "CTO MRT");
        AiTestFixture.TickUntil(engine, Vfr, ac => (!ac.IsOnGround) && (ac.Altitude > 300), 300);

        AircraftState aircraft = Send(engine, Vfr, "FH 330");

        AssertTakeoffPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile);
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("SG")]
    [InlineData("LA")]
    [InlineData("COPT")]
    public void Option_Vfr_Keeps(string option)
    {
        AircraftState aircraft = Send(VfrOnFinal28R(), Vfr, option);

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("SG")]
    [InlineData("COPT")]
    public void TouchAndGoStopAndGoAndOption_IfrOnAnInstrumentApproach_Keep(string option)
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");

        AircraftState aircraft = Send(engine, Ifr, option);

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void LowApproach_IfrOnAnInstrumentApproach_Transfers()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");

        AircraftState aircraft = Send(engine, Ifr, "LA");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Theory]
    [InlineData("TG")]
    [InlineData("LA")]
    [InlineData("COPT")]
    public void Option_IfrOnAVisualApproach_Keeps(string option)
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "RFIS");
        Send(engine, Ifr, "CVA 30");

        AircraftState aircraft = Send(engine, Ifr, option);

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void LowApproach_IfrOnAnInstrumentApproach_WithATrafficPattern_Keeps()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");

        AircraftState aircraft = Send(engine, Ifr, "LA MRT");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void LowApproach_IfrWithNoActiveApproach_Transfers()
    {
        SimulationEngine engine = IfrOnFinal30();
        Assert.Null(engine.FindAircraft(Ifr)!.Phases?.ActiveApproach);

        AircraftState aircraft = Send(engine, Ifr, "LA");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void ReissuedApproach_InPlace_KeepsThePendingTouchAndGoPlan()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        Send(engine, Ifr, "TG");

        AircraftState aircraft = Send(engine, Ifr, "CAPP I30 OAK");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void ReissuedApproach_InPlace_KeepsThePendingLowApproachTransfer()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        AircraftState aircraft = Send(engine, Ifr, "LA");
        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);

        aircraft = Send(engine, Ifr, "CAPP I30 OAK");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void VisualApproach_AfterAnInstrumentLowApproach_KeepsPending()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        Send(engine, Ifr, "LA");
        Send(engine, Ifr, "RFIS");

        AircraftState aircraft = Send(engine, Ifr, "CVA 30");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void InstrumentApproach_AfterAVisualLowApproach_KeepsUntilTheLowApproachIsClearedAgain_ThenTransfers()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "RFIS");
        Send(engine, Ifr, "CVA 30");
        Send(engine, Ifr, "LA");

        // The new approach's phase list holds no landing-type clearance, so no low approach is stored.
        AircraftState aircraft = Send(engine, Ifr, "CAPP I30 OAK");
        Assert.Null(aircraft.Phases?.LandingClearance);
        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);

        aircraft = Send(engine, Ifr, "LA");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void LowApproach_AmendingATouchAndGo_IfrOnAnInstrumentApproach_Transfers()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        Send(engine, Ifr, "TG");

        AircraftState aircraft = Send(engine, Ifr, "LA");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void LowApproach_IfrInClosedTraffic_Keeps()
    {
        AircraftState aircraft = Send(IfrOnFinal30(), Ifr, "MLT, LA");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void CancelIfr_WithAPendingLowApproachTransfer_KeepsPending()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        Send(engine, Ifr, "LA");

        AircraftState aircraft = Send(engine, Ifr, "CIFR");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void CancelIfr_AfterTheTakeoffClearance_LeavesTheTransfer()
    {
        SimulationEngine engine = IfrDepartureOn30();
        Send(engine, Ifr, "CTO");

        AircraftState aircraft = Send(engine, Ifr, "CIFR");

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "30", immediate: true);
    }

    [Theory]
    [InlineData("CAPP I30 OAK")]
    [InlineData("JFAC, CAPP")]
    public void ApproachClearedInPlace_OverATransferInEffect_WritesFullStop(string transmission)
    {
        SimulationEngine engine = IfrOnFinal30();
        AircraftState aircraft = Send(engine, Ifr, "CAPP I30 OAK");
        aircraft.TowerPlan = aircraft.TowerPlan! with { AfterRunway = AfterRunway.Transfer, Immediate = true };

        aircraft = Send(engine, Ifr, transmission);

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void OnFinalScenarioSpawn_WritesFullStop()
    {
        AircraftState aircraft = IfrOnFinal30().FindAircraft(Ifr) ?? throw new InvalidOperationException($"{Ifr} did not spawn");

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void OnFinalGeneratedSpawn_WritesFullStop()
    {
        var request = new SpawnRequest
        {
            Rules = FlightRulesKind.Ifr,
            Weight = WeightClass.Large,
            Engine = EngineKind.Jet,
            PositionType = SpawnPositionType.OnFinal,
            RunwayId = "30",
            FinalDistanceNm = 6,
        };

        (AircraftState? aircraft, string? error) = AircraftGenerator.Generate(request, "OAK", [], null, new Random(42), new BeaconCodePool());

        Assert.True(aircraft is not null, error);
        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void ClosedTraffic_ToAVfrArrivalWithNoPlan_KeepsAtOnce()
    {
        AircraftState aircraft = Send(VfrNorthOfTheField(), Vfr, "MRT 28R");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: true);
    }

    [Theory]
    [InlineData("TG, MLT")]
    [InlineData("MLT, TG")]
    public void TouchAndGoAndClosedTraffic_OnFinal_EitherOrder_KeepPendingUntilTouchdown(string transmission)
    {
        AircraftState aircraft = Send(VfrOnFinal28R(), Vfr, transmission);

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Fact]
    public void ClosedTraffic_OverAPendingLowApproachTransfer_KeepsPendingUntilTheThreshold()
    {
        SimulationEngine engine = IfrOnFinal30();
        Send(engine, Ifr, "CAPP I30 OAK");
        Send(engine, Ifr, "LA");

        AircraftState aircraft = Send(engine, Ifr, "MLT");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void PatternEntry_BuildingAStandingTouchAndGoEnding_WritesThePendingOptionPlan()
    {
        SimulationEngine engine = VfrNorthOfTheField();
        Send(engine, Vfr, "DCT VPCOL; ELD 28R");
        Send(engine, Vfr, "TG");

        AircraftState aircraft = Send(engine, Vfr, "ELD 28R");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Theory]
    [InlineData("TG", "TG MRT", ClosedTraffic.Assigned, false)]
    [InlineData("LA", "TG MRT", ClosedTraffic.WithClearance, false)]
    [InlineData("LA", "LA MRT", ClosedTraffic.WithClearance, false)]
    [InlineData("LA", "LA MRT", ClosedTraffic.WithClearance, true)]
    public void PreIssuedPatternClearance_OverAPlanInEffect_WaitsForTheEntry(string flown, string preIssued, ClosedTraffic after, bool roundTrip)
    {
        SimulationEngine engine = VfrOnFinal28R();
        Send(engine, Vfr, flown);
        AiTestFixture.TickUntil(engine, Vfr, ac => ac.RunwayOperationCount > 0, 600);
        AiTestFixture.TickUntil(engine, Vfr, ac => ac.Phases?.CurrentPhase is UpwindPhase or CrosswindPhase or DownwindPhase, 600);
        Send(engine, Vfr, "DCT VPCOL; ERD 28R");
        AircraftState aircraft = Aircraft(engine, Vfr);
        TowerPlan? standing = aircraft.TowerPlan;

        aircraft = Send(engine, Vfr, preIssued);

        Assert.Equal(standing, aircraft.TowerPlan);
        Assert.Equal(TowerTrafficRole.Pattern, TowerTrafficRoles.RoleOf(aircraft, engine.Scenario!.StudentPosition));
        if (roundTrip)
        {
            string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
            engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);
        }

        aircraft = AiTestFixture.TickUntil(engine, Vfr, ac => ac.Pattern.PendingLandingClearance is null, 1800);
        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
        Assert.Equal(after, aircraft.TowerPlan?.ClosedTraffic);

        int operations = aircraft.RunwayOperationCount;
        AiTestFixture.TickUntil(engine, Vfr, ac => ac.RunwayOperationCount > operations, 1800);
        aircraft = AiTestFixture.TickUntil(engine, Vfr, ac => ac.Phases?.CurrentPhase is DownwindPhase, 900);
        Assert.Equal(PatternDirection.Right, aircraft.Phases?.TrafficDirection);
    }

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} left the world");

    [Fact]
    public void ClearedApproach_WritesFullStop()
    {
        AircraftState aircraft = Send(IfrOnFinal30(), Ifr, "CAPP I30 OAK");

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "30", immediate: false);
    }

    [Fact]
    public void CLAND_WritesFullStop()
    {
        AircraftState aircraft = Send(VfrOnFinal28R(), Vfr, "CLAND");

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Fact]
    public void EnterRightDownwind_WithNoPlan_WritesFullStop_AndLeavesAStandingKeep()
    {
        SimulationEngine engine = VfrNorthOfTheField();
        AircraftState aircraft = Send(engine, Vfr, "ERD 28R");
        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
        aircraft = Send(engine, Vfr, "MRT");
        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: true);

        aircraft = Send(engine, Vfr, "ERD 28R");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: true);
    }

    [Fact]
    public void EF_WritesFullStop()
    {
        AircraftState aircraft = Send(VfrNorthOfTheField(), Vfr, "EF 28R");

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Fact]
    public void CircleAirport_WithNoPlan_WritesFullStop()
    {
        SimulationEngine engine = VfrNorthOfTheField();
        Send(engine, Vfr, "ERD 28R");
        engine.FindAircraft(Vfr)!.TowerPlan = null;

        AircraftState aircraft = Send(engine, Vfr, "CIRCLE");

        AssertPlan(aircraft, AfterRunway.FullStop, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Fact]
    public void CircleAirport_LeavesAStandingPlan()
    {
        SimulationEngine engine = VfrOnFinal28R();
        AircraftState aircraft = Send(engine, Vfr, "TG");
        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);

        aircraft = Send(engine, Vfr, "CIRCLE");

        AssertPlan(aircraft, AfterRunway.Keep, TransferAt.RunwayEndHalfMile, "28R", immediate: false);
    }

    [Fact]
    public void Warp_ClearsPlan()
    {
        SimulationEngine engine = VfrOnFinal28R();
        Send(engine, Vfr, "CLAND");

        AircraftState aircraft = Send(engine, Vfr, "WARP SJC");

        Assert.Null(aircraft.TowerPlan);
    }

    [Fact]
    public void AtTriggeredCto_WritesThePlanWhenTheBlockFires()
    {
        SimulationEngine engine = Load(AiTestFixture.ParkedAtOak);
        Send(engine, Vfr, "TAXIAUTO 28R");
        AircraftState aircraft = Send(engine, Vfr, "AT B CTO");
        Assert.Null(aircraft.TowerPlan);

        FlightPhysics.NotifyGroundEntityReached(aircraft, arrivedNodeId: null, newTaxiwayName: "B");
        AiTestFixture.Tick(engine, 2);

        AssertPlan(aircraft, AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, "28R", immediate: true);
    }

    [Fact]
    public void RefusedDryRun_WritesNoPlanOnTheAircraft()
    {
        SimulationEngine engine = IfrDepartureOn30();

        CommandResult result = engine.SendCommand(Ifr, "CTO, CAPP I99 OAK");

        Assert.False(result.Success, result.Message);
        Assert.Null(engine.FindAircraft(Ifr)!.TowerPlan);
    }
}

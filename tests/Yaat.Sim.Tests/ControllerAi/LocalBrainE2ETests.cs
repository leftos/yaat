using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The Local brain end to end through the real engine sink: an IFR departure flying the NIMI6 radar-vectors SID off
/// KOAK 30 under an AI tower is handed to the AI approach about half a mile past the runway end (7110.65 §3-9-3.b.1),
/// which retunes the pilot and releases the SID's heading hold.
/// </summary>
public partial class LocalBrainE2ETests
{
    /// <summary>The longest a due transfer waits: the longest think time, then a pacing gap, plus the tick it was seen on.</summary>
    private const double MaxTransferDelaySeconds = AiPacing.ThinkMaxSeconds + AiPacing.MinGapSeconds + AiPacing.GapJitterSeconds + 1;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public LocalBrainE2ETests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void RvSidDeparture_IsHandedToTheAiApproachHalfAMilePastTheRunwayEnd_AndLeavesTheVectorsHold()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            LocalRulesTests.RvSidDepartureOn30,
            _zoa,
            7,
            [tower, approach],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new ObserverBrain(p)
        );
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        string towerId = AiConnectionId.Format(tower.PositionId);

        double? dueAt = null;
        RecordedCommand? transfer = null;
        double pastEndAtTransferNm = 0;
        for (int t = 0; (t < 600) && (transfer is null); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            double pastEndNm = LocalRulesTests.PastEndNm(departure);
            if ((dueAt is null) && !departure.IsOnGround && (pastEndNm >= HandToDepartureRule.HandoffClearOfRunwayNm))
            {
                dueAt = engine.Scenario!.ElapsedSeconds;
            }

            transfer = Transfers(engine, towerId).FirstOrDefault();
            if (transfer is not null)
            {
                pastEndAtTransferNm = pastEndNm;
                // The SID's vectors hold is still on: no route loaded before the transfer.
                Assert.Empty(departure.Targets.NavigationRoute);
            }
        }

        Assert.NotNull(dueAt);
        Assert.NotNull(transfer);
        Assert.Equal($"CT {approach.Callsign}", transfer.Command);
        Assert.True(pastEndAtTransferNm >= HandToDepartureRule.HandoffClearOfRunwayNm, $"transferred {pastEndAtTransferNm:F2} nm past the end");
        double delay = engine.Scenario!.ElapsedSeconds - dueAt.Value;
        Assert.InRange(delay, 0, MaxTransferDelaySeconds);

        AircraftState released = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Targets.NavigationRoute.Count > 0, 60);
        Assert.Equal(approach.Callsign, released.TunedPosition?.Callsign);
        AiTestFixture.Tick(engine, 60);
        Assert.Single(Transfers(engine, towerId));
    }

    [Fact]
    public void HeadingDeparture_WhoseInitialClimbEndsBeforeHalfAMile_IsStillTransferred()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        string noSid = LocalRulesTests
            .RvSidDepartureOn30.Replace("\"cruiseAltitude\": 17000", "\"cruiseAltitude\": 0", StringComparison.Ordinal)
            .Replace("\"route\": \"NIMI6 OAK SAU\"", "\"route\": \"\"", StringComparison.Ordinal);
        SimulationEngine engine = LoadWithLocal(noSid, 7, tower, approach);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO H330").Success);
        string towerId = AiConnectionId.Format(tower.PositionId);

        string? phaseWhenDue = null;
        RecordedCommand? transfer = null;
        for (int t = 0; (t < 600) && (transfer is null); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            RunwayInfo runway = departure.Phases?.DepartureRunway ?? departure.Phases!.AssignedRunway!;
            if (
                (phaseWhenDue is null)
                && !departure.IsOnGround
                && (HandToDepartureRule.ClearOfRunwayNm(departure, runway) >= HandToDepartureRule.HandoffClearOfRunwayNm)
            )
            {
                phaseWhenDue = departure.Phases?.CurrentPhase?.Name ?? "none";
            }

            transfer = Transfers(engine, towerId).FirstOrDefault();
        }

        // The case under test: the initial climb is over before the aircraft is half a mile clear of the runway.
        Assert.NotNull(phaseWhenDue);
        Assert.False(phaseWhenDue is "InitialClimb" or "DepartureProcedure", phaseWhenDue);
        Assert.NotNull(transfer);
        Assert.Equal($"CT {approach.Callsign}", transfer.Command);
    }

    [Fact]
    public void DepartureTunedToTheAiTower_ChecksInWithTheStudentOnlyAfterTheTowersTransfer()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(LocalRulesTests.RvSidDepartureOn30, _zoa, 7, [tower], "30", p => new LocalBrain(p));
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition =
            _zoa.ResolvePosition(_zoa.FindPositionByCallsign("OAK_DEP", facilityHint: null)!.Id) ?? throw new InvalidOperationException("OAK_DEP");
        scenario.StudentPositionType = "APP";
        AircraftState linedUp = engine.FindAircraft(LocalRulesTests.Callsign)!;
        linedUp.TunedPosition = tower.Identity;
        // The tower's takeoff clearance, scripted so it is not the student's contact (an instructor CTO on the ground would be).
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = linedUp, PresetCommands = [new PresetCommand { Command = "CTO", TimeOffset = 0 }] }
        );
        Assert.False(linedUp.HasMadeInitialContact);
        string towerId = AiConnectionId.Format(tower.PositionId);

        bool sawAirborne = false;
        RecordedCommand? transfer = null;
        for (int t = 0; (t < 600) && (transfer is null); t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            transfer = Transfers(engine, towerId).FirstOrDefault();
            if ((transfer is null) && !departure.IsOnGround)
            {
                sawAirborne = true;
                Assert.False(departure.HasMadeInitialContact, $"checked in at t={t}, tuned to {departure.TunedPosition?.Callsign ?? "the student"}");
                Assert.False(departure.AirborneCheckInHeldWarned, $"instructor warned of a held check-in at t={t}");
            }
        }

        Assert.True(sawAirborne);
        Assert.NotNull(transfer);
        Assert.Equal("CT OAK_DEP", transfer.Command);
        AircraftState checkedIn = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.HasMadeInitialContact, 30);
        Assert.Null(checkedIn.TunedPosition);
    }

    [Fact]
    public void DepartureTheAiTowerSendsToAnAiApproach_StaysWithTheApproach_AndDoesNotCheckInWithTheStudent()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        // A Center student whose range leaves out approach: the AI approach is the departure position.
        scenario.StudentPosition =
            _zoa.ResolvePosition(_zoa.FindPositionByCallsign("OAK_14_CTR", facilityHint: null)!.Id)
            ?? throw new InvalidOperationException("OAK_14_CTR");
        scenario.StudentPositionType = "CTR";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Center;
        AircraftState linedUp = engine.FindAircraft(LocalRulesTests.Callsign)!;
        Assert.Null(linedUp.Track.Owner);
        linedUp.TunedPosition = tower.Identity;
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = linedUp, PresetCommands = [new PresetCommand { Command = "CTO", TimeOffset = 0 }] }
        );
        string towerId = AiConnectionId.Format(tower.PositionId);

        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Any(), 600);
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);

        for (int t = 0; t < 30; t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = engine.FindAircraft(LocalRulesTests.Callsign)!;
            Assert.Equal(approach.Callsign, departure.TunedPosition?.Callsign);
            Assert.False(departure.HasMadeInitialContact, $"checked in with the student {t + 1} s after the transfer");
        }
    }

    [Fact]
    public void TowerTunedDeparture_WhosePhaseChainIsClearedJustPastTheRunway_WaitsForTheTowersTransfer()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, string towerId) = TowerTunedDeparture(LocalRulesTests.RvSidDepartureOn30, "CTO");
        RunwayInfo runway = OwnRunway(Departure(engine));
        AircraftState departure = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => !ac.IsOnGround && (HandToDepartureRule.ClearOfRunwayNm(ac, runway) >= 0.05),
            300
        );
        Assert.False(departure.HasMadeInitialContact);

        // What a phase-clearing command (a CFIX on a heading departure with no pending route, a hold) does to the chain.
        CommandDispatcher.ClearPhaseChain(departure, "CFIX");
        Assert.Null(departure.Phases);

        Assert.Equal("CT OAK_DEP", TickToTheTransferWithNoCheckIn(engine, towerId, 600).Command);
        AssertChecksInWithTheStudent(engine);
    }

    [Fact]
    public void TowerTunedHeadingDeparture_WhoseInitialClimbEndsBeforeHalfAMile_WaitsForTheTowersTransfer()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, string towerId) = TowerTunedDeparture(NoSidDeparture("B738", "0"), "CTO H330");
        RunwayInfo runway = OwnRunway(Departure(engine));
        AircraftState climbed = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => !ac.IsOnGround && (ac.Phases?.CurrentPhase is not (TakeoffPhase or InitialClimbPhase)),
            300
        );

        // The case under test: the initial climb is over before the aircraft is half a mile clear of the runway.
        Assert.True(HandToDepartureRule.ClearOfRunwayNm(climbed, runway) < HandToDepartureRule.HandoffClearOfRunwayNm);
        Assert.False(climbed.HasMadeInitialContact);
        Assert.Equal("CT OAK_DEP", TickToTheTransferWithNoCheckIn(engine, towerId, 600).Command);
        AssertChecksInWithTheStudent(engine);
    }

    [Fact]
    public void TowerTunedMilitaryJet_LevelledBelowItsTransferHeight_WaitsUntilTheWatchRadius_ThenChecksIn()
    {
        if (_zoa is null)
        {
            return;
        }

        // An F16 filed at 2,000 ft: the tower never transfers it below 2,500 ft above the runway (7110.65 3-9-3.b.2).
        (SimulationEngine engine, string towerId) = TowerTunedDeparture(NoSidDeparture("F16", "2000"), "CTO H330");
        RunwayInfo runway = OwnRunway(Departure(engine));
        for (int t = 0; HandToDepartureRule.ClearOfRunwayNm(Departure(engine), runway) < HandToDepartureRule.WatchRadiusNm; t++)
        {
            Assert.True(t < 600, "never reached the tower's watch radius");
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = Departure(engine);
            if (HandToDepartureRule.ClearOfRunwayNm(departure, runway) < HandToDepartureRule.WatchRadiusNm)
            {
                AssertNotCheckedIn(departure, t);
            }
        }

        AssertChecksInWithTheStudent(engine);
        AircraftState checkedIn = Departure(engine);
        Assert.True(checkedIn.Altitude - runway.ElevationFt < HandToDepartureRule.MilitaryMinAglFt, $"{checkedIn.Altitude:F0} ft");
        Assert.Empty(Transfers(engine, towerId));
    }

    [Fact]
    public void DepartureTheAiTowerSendsToAnAiApproach_ChecksInWithTheStudentOnceTenMilesFromTheRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        // A Center student whose range leaves out approach: the AI approach is the departure position.
        scenario.StudentPosition = Position("OAK_14_CTR");
        scenario.StudentPositionType = "CTR";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Center;
        AircraftState linedUp = Departure(engine);
        RunwayInfo runway = OwnRunway(linedUp);
        linedUp.TunedPosition = tower.Identity;
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = linedUp, PresetCommands = [new PresetCommand { Command = "CTO", TimeOffset = 0 }] }
        );
        string towerId = AiConnectionId.Format(tower.PositionId);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Any(), 600);
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);

        // The AI approach could still work it within ten miles of the runway (no position's airspace is known): it stays there.
        for (int t = 0; HandToDepartureRule.ClearOfRunwayNm(Departure(engine), runway) < HandToDepartureRule.WatchRadiusNm; t++)
        {
            Assert.True(t < 600, "never reached ten miles from the runway");
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = Departure(engine);
            if (HandToDepartureRule.ClearOfRunwayNm(departure, runway) < HandToDepartureRule.WatchRadiusNm)
            {
                Assert.Equal(approach.Callsign, departure.TunedPosition?.Callsign);
                AssertNotCheckedIn(departure, t);
            }
        }

        AssertChecksInWithTheStudent(engine);
    }

    /// <summary>An IFR B738 from KSJC on a four-mile final to KOAK 30.</summary>
    private const string SjcArrivalOnFinalAtOak30 = """
        {
          "id": "ai-sjc-arrival-on-final",
          "name": "KSJC arrival on final at OAK 30",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "B738",
              "airportId": "OAK",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "30", "distanceFromRunway": 4 },
              "flightplan": {
                "rules": "IFR", "departure": "KSJC", "destination": "KOAK", "cruiseAltitude": 5000, "cruiseSpeed": 250,
                "route": "", "remarks": "", "aircraftType": "B738"
              }
            }
          ]
        }
        """;

    private const string HelicopterOnOak30 = """
        {
          "id": "ai-helicopter-on-oak-30",
          "name": "Helicopter lined up on OAK 30",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "SWA1234",
              "aircraftType": "S76",
              "transponderMode": "C",
              "startingConditions": { "type": "OnRunway", "runway": "30" },
              "flightplan": {
                "rules": "VFR", "departure": "KOAK", "destination": "KSJC", "cruiseAltitude": 1500, "cruiseSpeed": 130,
                "route": "", "remarks": "", "aircraftType": "S76"
              }
            }
          ]
        }
        """;

    [Fact]
    public void StopAndGoAtOakAfterASjcDeparture_RecordsTheOakRunway_AndTheAiTowerTransfersIt()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, tower, approach);
        // The KSJC departure the arrival flew before the scenario starts.
        AircraftState arrival = Departure(engine);
        TowerPlan planned = arrival.TowerPlan ?? throw new InvalidOperationException("no tower plan on the arrival");
        arrival.TowerPlan = planned with
        {
            Runway = NavigationDatabase.Instance.GetRunway("SJC", "30L") ?? throw new InvalidOperationException("SJC 30L"),
        };
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "SG").Success);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => (ac.Phases?.CurrentPhase is StopAndGoPhase) && ac.IsOnGround, 300);
        AircraftState climbing = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);

        RunwayInfo? liftoff = climbing.TowerPlan?.Runway;
        Assert.NotNull(liftoff);
        Assert.Equal("30", liftoff.Designator);
        Assert.True(NavigationDatabase.AirportIdsMatch("OAK", liftoff.AirportId), liftoff.AirportId);

        // Out of the circuit on a heading once the option's climb is done: a departure off OAK 30 the tower transfers.
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.CurrentPhase is not StopAndGoPhase, 120);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "FH 330").Success);
        string towerId = AiConnectionId.Format(tower.PositionId);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Any(), 300);
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);
    }

    [Fact]
    public void TouchAndGoAtOak_PlansTheOakRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));

        RunwayInfo? liftoff = FlyTouchAndGo(engine).TowerPlan?.Runway;

        Assert.NotNull(liftoff);
        Assert.Equal("30", liftoff.Designator);
        Assert.True(NavigationDatabase.AirportIdsMatch("OAK", liftoff.AirportId), liftoff.AirportId);
    }

    [Fact]
    public void TouchAndGoAtOak_CountsItsTouchdownAndItsLiftoff_AsTwoRunwayOperations()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult option = engine.SendCommand(LocalRulesTests.Callsign, "TG");
        Assert.True(option.Success, option.Message);

        AircraftState touchedDown = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => (ac.Phases?.CurrentPhase is TouchAndGoPhase) && ac.IsOnGround,
            600
        );
        Assert.Equal(before + 1, touchedDown.RunwayOperationCount);

        AircraftState climbing = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);
        Assert.Equal(before + 2, climbing.RunwayOperationCount);
    }

    [Fact]
    public void StopAndGoAtOak_CountsTheCompleteStop_NotTheTouchdown()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult option = engine.SendCommand(LocalRulesTests.Callsign, "SG");
        Assert.True(option.Success, option.Message);

        AircraftState touchedDown = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => (ac.Phases?.CurrentPhase is StopAndGoPhase) && ac.IsOnGround,
            600
        );
        Assert.Equal(before, touchedDown.RunwayOperationCount);

        AircraftState stopped = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => ac.Phases?.CurrentPhase is StopAndGoPhase { HasStopped: true },
            300
        );
        Assert.Equal(before + 1, stopped.RunwayOperationCount);

        AircraftState climbing = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);
        Assert.Equal(before + 2, climbing.RunwayOperationCount);
    }

    [Fact]
    public void FullStopLandingAtOak_CountsItsTouchdownOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CLAND");
        Assert.True(cleared.Success, cleared.Message);

        AircraftState touchedDown = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.IsOnGround, 600);
        Assert.Equal(before + 1, touchedDown.RunwayOperationCount);

        AiTestFixture.Tick(engine, 30);
        Assert.Equal(before + 1, Departure(engine).RunwayOperationCount);
    }

    [Fact]
    public void TakeoffOffOak30_CountsItsLiftoff()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(
            LocalRulesTests.RvSidDepartureOn30,
            7,
            TestAiPositions.OakTower(_zoa),
            TestAiPositions.NorCalApproach(_zoa)
        );
        Assert.Equal(0, Departure(engine).RunwayOperationCount);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);

        AircraftState rolling = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.IndicatedAirspeed > 30, 120);
        Assert.Equal(0, rolling.RunwayOperationCount);

        AircraftState airborne = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);
        Assert.Equal(1, airborne.RunwayOperationCount);
    }

    [Fact]
    public void LowApproachAtOak_CountsItsThresholdCrossingOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult low = engine.SendCommand(LocalRulesTests.Callsign, "LA");
        Assert.True(low.Success, low.Message);

        AircraftState shortOfIt = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => PastOak30ThresholdNm(engine, ac) > -0.2, 600);
        Assert.Equal(before, shortOfIt.RunwayOperationCount);

        AircraftState pastIt = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => (ac.Phases?.CurrentPhase is LowApproachPhase) && (PastOak30ThresholdNm(engine, ac) > 0.05),
            120
        );
        Assert.Equal(before + 1, pastIt.RunwayOperationCount);

        AircraftState done = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.CurrentPhase is not LowApproachPhase, 300);
        Assert.Equal(before + 1, done.RunwayOperationCount);
    }

    [Fact]
    public void LowApproachRestoredPastTheThreshold_DoesNotCountItsCrossingAgain()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult low = engine.SendCommand(LocalRulesTests.Callsign, "LA");
        Assert.True(low.Success, low.Message);
        AircraftState pastIt = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => (ac.Phases?.CurrentPhase is LowApproachPhase) && (PastOak30ThresholdNm(engine, ac) > 0.05),
            600
        );
        Assert.Equal(before + 1, pastIt.RunwayOperationCount);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        Assert.Contains("ThresholdCrossed", json, StringComparison.Ordinal);
        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        AircraftState restored = Departure(engine);
        LowApproachPhase restoredLow = Assert.IsType<LowApproachPhase>(restored.Phases?.CurrentPhase);
        Assert.Equal("30", ((LowApproachPhaseDto)restoredLow.ToSnapshot()).Runway?.Designator);
        Assert.Equal(before + 1, restored.RunwayOperationCount);
        AircraftState done = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.CurrentPhase is not LowApproachPhase, 300);
        Assert.Equal(before + 1, done.RunwayOperationCount);
    }

    [Fact]
    public void LowApproachSkippedToPastTheThreshold_CountsItsCrossingOnceOnItsFirstTick()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        int before = Departure(engine).RunwayOperationCount;
        CommandResult low = engine.SendCommand(LocalRulesTests.Callsign, "LA");
        Assert.True(low.Success, low.Message);

        // A late low approach: the aircraft is already past the landing threshold when the low approach becomes current.
        AircraftState aircraft = Departure(engine);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        aircraft.Position = GeoMath.ProjectPoint(LandingThreshold.Resolve(runway, engine.World.GroundLayout), runway.TrueHeading, 0.2);
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.Altitude = runway.ElevationFt + 100;
        aircraft.VerticalSpeed = 0;
        aircraft.Phases!.SkipTo<LowApproachPhase>(
            new PhaseContext
            {
                Aircraft = aircraft,
                Targets = aircraft.Targets,
                Category = AircraftCategorization.Categorize(aircraft.AircraftType),
                DeltaSeconds = 0,
                ActiveRunways = ActiveRunways.Empty,
                Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                Runway = aircraft.Phases.AssignedRunway,
                FieldElevation = runway.ElevationFt,
                GroundLayout = engine.World.GroundLayout,
            }
        );
        Assert.IsType<LowApproachPhase>(aircraft.Phases.CurrentPhase);
        Assert.Equal(before, aircraft.RunwayOperationCount);

        AiTestFixture.Tick(engine, 1);
        Assert.Equal(before + 1, Departure(engine).RunwayOperationCount);
        AiTestFixture.Tick(engine, 5);
        Assert.Equal(before + 1, Departure(engine).RunwayOperationCount);
    }

    [Fact]
    public void LowApproachWithNoRunway_CountsOnceOnItsFirstTick()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N172SP",
            AircraftType = "C172",
            Position = new LatLon(37.72, -122.22),
            TrueHeading = new TrueHeading(300),
            TrueTrack = new TrueHeading(300),
            Altitude = 300,
            IndicatedAirspeed = 70,
            IsOnGround = false,
        };
        var context = new PhaseContext
        {
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategorization.Categorize(aircraft.AircraftType),
            DeltaSeconds = 1,
            ActiveRunways = ActiveRunways.Empty,
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            Runway = null,
            FieldElevation = 9,
        };
        var low = new LowApproachPhase();
        low.OnStart(context);
        Assert.Null(((LowApproachPhaseDto)low.ToSnapshot()).Runway);
        Assert.DoesNotContain("\"Runway\":", JsonSerializer.Serialize((LowApproachPhaseDto)low.ToSnapshot()), StringComparison.Ordinal);

        low.OnTick(context);
        Assert.Equal(1, aircraft.RunwayOperationCount);
        low.OnTick(context);
        Assert.Equal(1, aircraft.RunwayOperationCount);
    }

    [Fact]
    public void HelicopterTakeoffOffOak30_CountsItsLiftoff()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(HelicopterOnOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        Assert.Equal(0, Departure(engine).RunwayOperationCount);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO");
        Assert.True(cleared.Success, cleared.Message);

        AircraftState airborne = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 120);
        Assert.Equal(1, airborne.RunwayOperationCount);
        AiTestFixture.Tick(engine, 10);
        Assert.Equal(1, Departure(engine).RunwayOperationCount);
    }

    [Fact]
    public void HelicopterLandingOnOak30_CountsItsTouchdown()
    {
        if (_zoa is null)
        {
            return;
        }

        string helicopterOnFinal = SjcArrivalOnFinalAtOak30.Replace("\"B738\"", "\"S76\"", StringComparison.Ordinal);
        SimulationEngine engine = LoadWithLocal(helicopterOnFinal, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        Assert.Contains(Departure(engine).Phases!.Phases, p => p is HelicopterLandingPhase);
        int before = Departure(engine).RunwayOperationCount;
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CLAND");
        Assert.True(cleared.Success, cleared.Message);

        AircraftState touchedDown = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.IsOnGround, 900);
        Assert.Equal(before + 1, touchedDown.RunwayOperationCount);
    }

    [Fact]
    public void SecondApproachClearanceAfterATouchAndGo_MakesItAnArrival()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, TestAiPositions.OakTower(_zoa), TestAiPositions.NorCalApproach(_zoa));
        ClearForTheIlsOnFinal(engine);
        FlyTouchAndGo(engine);
        AircraftState climbedOut = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => ac.Phases?.CurrentPhase is not TouchAndGoPhase,
            120
        );

        // The case under test: the option's liftoff is made while the first approach clearance stays.
        Assert.NotNull(climbedOut.Phases?.ActiveApproach);

        ClearForTheIlsOnFinal(engine);

        AircraftState cleared = Departure(engine);
        Assert.Equal(AfterRunway.FullStop, cleared.TowerPlan?.AfterRunway);
        Assert.Equal(TowerTrafficRole.Arrival, TowerTrafficRoles.RoleOf(cleared, engine.Scenario!.StudentPosition));
    }

    [Fact]
    public void OptionClimbOutAfterTheAircraftIsBroughtBack_IsTransferredAgain()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(SjcArrivalOnFinalAtOak30, 7, tower, approach);
        string towerId = AiConnectionId.Format(tower.PositionId);
        ClimbOutOfATouchAndGo(engine);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Any(), 300);
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);

        // Brought back for another option: on the tower's frequency again and cleared for the ILS.
        Departure(engine).TunedPosition = tower.Identity;
        ClearForTheIlsOnFinal(engine);
        ClimbOutOfATouchAndGo(engine);

        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Count() > 1, 300);
        Assert.Equal(2, Transfers(engine, towerId).Count());
        Assert.All(Transfers(engine, towerId), transfer => Assert.Equal($"CT {approach.Callsign}", transfer.Command));
    }

    [Theory]
    [InlineData("MRC", "UpwindPhase PatternExitPhase")]
    [InlineData("MRD", "UpwindPhase CrosswindPhase PatternExitPhase")]
    public void PatternExitDeparture_KeepsItsLiftoffRunwayOnTheExitLegs_AndIsTransferredOnTheExitHeading(string exit, string legs)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, $"CTO {exit}");
        Assert.True(cleared.Success, cleared.Message);
        string towerId = AiConnectionId.Format(tower.PositionId);

        var flown = new List<string>();
        bool exitCompleted = false;
        for (int t = 0; (t < 600) && !(exitCompleted && Transfers(engine, towerId).Any()); t++)
        {
            AiTestFixture.Tick(engine, 1);
            exitCompleted = ObservePatternExitSecond(engine, towerId, exit, t, flown);
        }

        Assert.Equal(legs, string.Join(' ', flown));
        Assert.True(exitCompleted, "the pattern exit never completed");
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);
        AiTestFixture.Tick(engine, 60);
        Assert.Single(Transfers(engine, towerId));
    }

    [Fact]
    public void PatternExitDepartureMakingA360OnTheUpwind_KeepsItsLiftoffRunway_AndIsTransferredOnTheExitHeading()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRC");
        Assert.True(cleared.Success, cleared.Message);
        string towerId = AiConnectionId.Format(tower.PositionId);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround && (ac.Phases?.EffectivePhase is UpwindPhase), 300);
        CommandResult turn = engine.SendCommand(LocalRulesTests.Callsign, "L360");
        Assert.True(turn.Success, turn.Message);

        var flown = new List<string>();
        bool exitCompleted = false;
        for (int t = 0; (t < 600) && !(exitCompleted && Transfers(engine, towerId).Any()); t++)
        {
            AiTestFixture.Tick(engine, 1);
            exitCompleted = ObservePatternExitSecond(engine, towerId, "MRC with a 360", t, flown);
        }

        Assert.Contains("MakeTurnPhase", flown);
        Assert.Equal("PatternExitPhase", flown[^1]);
        Assert.True(exitCompleted, "the pattern exit never completed");
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);
    }

    [Fact]
    public void PatternExitDepartureMakingA360OnTheUpwind_KeepsTheDepartureClimb()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadRvSidPatternExitDeparture();
        AircraftState onUpwind = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => !ac.IsOnGround && (ac.Phases?.EffectivePhase is UpwindPhase),
            300
        );
        UpwindPhase original = Assert.IsType<UpwindPhase>(onUpwind.Phases!.EffectivePhase);
        CommandResult climb = engine.SendCommand(LocalRulesTests.Callsign, "CM 5000");
        Assert.True(climb.Success, climb.Message);
        int climbTargetFt = Assert.NotNull(original.DepartureClimbTargetFt);
        Assert.Equal(5000, climbTargetFt);
        CommandResult turn = engine.SendCommand(LocalRulesTests.Callsign, "L360");
        Assert.True(turn.Success, turn.Message);

        AircraftState resumed = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => ac.Phases?.CurrentPhase is UpwindPhase { Status: PhaseStatus.Active },
            600
        );

        Assert.Equal(climbTargetFt, Assert.IsType<UpwindPhase>(resumed.Phases!.CurrentPhase).DepartureClimbTargetFt);
        // The physics clears the target once it captures the altitude, so a climb finished during the turn reads as the altitude.
        Assert.Equal((double)climbTargetFt, resumed.Targets.TargetAltitude ?? resumed.Altitude);
        Assert.True(climbTargetFt > original.Waypoints!.PatternAltitude, $"{climbTargetFt} ft is not above pattern altitude");
    }

    [Theory]
    [InlineData("L360", "MakeTurnPhase")]
    [InlineData("MLS", "STurnPhase")]
    public void PatternExitDepartureTurningOnTheExitLeg_ResumesTheExitAndRollsOutOnItsHeading(string command, string turnPhase)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRC");
        Assert.True(cleared.Success, cleared.Message);
        string towerId = AiConnectionId.Format(tower.PositionId);
        AircraftState onExit = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.EffectivePhase is PatternExitPhase, 600);
        PatternExitPhase exitLeg = Assert.IsType<PatternExitPhase>(onExit.Phases!.EffectivePhase);
        double altitudeAtTurn = onExit.Altitude;
        CommandResult turn = engine.SendCommand(LocalRulesTests.Callsign, command);
        Assert.True(turn.Success, turn.Message);

        var flown = new List<string>();
        bool resumedExitCompleted = false;
        for (int t = 0; (t < 600) && !resumedExitCompleted; t++)
        {
            AiTestFixture.Tick(engine, 1);
            ObservePatternExitSecond(engine, towerId, $"MRC with {command} on the exit leg", t, flown);
            // The maneuver marks the interrupted exit leg completed, so only the leg that ends the list counts.
            resumedExitCompleted = Departure(engine).Phases?.Phases[^1] is PatternExitPhase { Status: PhaseStatus.Completed };
        }

        Assert.Contains(turnPhase, flown);
        Assert.Equal("PatternExitPhase", flown[^1]);
        Assert.True(resumedExitCompleted, "the pattern exit never completed");
        AircraftState departure = Departure(engine);
        double offExitHeading = departure.TrueHeading.AbsAngleTo(exitLeg.ExitHeading);
        Assert.True(offExitHeading < 5.0, $"rolled out {offExitHeading:F0} degrees off the exit heading");
        Assert.True(departure.Altitude > altitudeAtTurn, $"no climb since the turn: {altitudeAtTurn:F0} ft to {departure.Altitude:F0} ft");
        Assert.Equal(exitLeg.ClimbTargetFt, departure.Targets.TargetAltitude);

        // The tower transfers it once, and only once the resumed exit leg is complete on its heading (the observation asserts
        // no CT before that).
        for (int t = 0; (t < 120) && !Transfers(engine, towerId).Any(); t++)
        {
            AiTestFixture.Tick(engine, 1);
            ObservePatternExitSecond(engine, towerId, $"MRC with {command} on the exit leg", t, flown);
        }

        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);
        AiTestFixture.Tick(engine, 60);
        Assert.Single(Transfers(engine, towerId));
    }

    [Fact]
    public void PatternExitDepartureAssignedASpeedOnTheExitLeg_KeepsItAfterA360()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadRvSidPatternExitDeparture();
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.EffectivePhase is PatternExitPhase, 600);
        CommandResult speed = engine.SendCommand(LocalRulesTests.Callsign, "SPD 230");
        Assert.True(speed.Success, speed.Message);
        CommandResult turn = engine.SendCommand(LocalRulesTests.Callsign, "L360");
        Assert.True(turn.Success, turn.Message);

        AircraftState resumed = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => ac.Phases?.Phases[^1] is PatternExitPhase { Status: not PhaseStatus.Pending },
            600
        );

        Assert.Equal(230, resumed.Targets.TargetSpeed);
        Assert.True(resumed.Targets.HasExplicitSpeedCommand);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => Math.Abs(ac.IndicatedAirspeed - 230) <= 2, 90);
    }

    [Fact]
    public void PatternExitDepartureAssignedASpeedOnTheUpwind_KeepsItOnTheExitLeg()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = LoadRvSidPatternExitDeparture();
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround && (ac.Phases?.EffectivePhase is UpwindPhase), 300);
        CommandResult speed = engine.SendCommand(LocalRulesTests.Callsign, "SPD 230");
        Assert.True(speed.Success, speed.Message);

        AircraftState onExit = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.EffectivePhase is PatternExitPhase, 600);

        Assert.Equal(230, onExit.Targets.TargetSpeed);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => Math.Abs(ac.IndicatedAirspeed - 230) <= 2, 90);
    }

    private SimulationEngine LoadRvSidPatternExitDeparture()
    {
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa!);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRC");
        Assert.True(cleared.Success, cleared.Message);
        return engine;
    }

    [Fact]
    public void PatternExitDepartureOnTheStudentsFrequency_ChecksInOnlyOnceItsPatternExitCompletes()
    {
        if (_zoa is null)
        {
            return;
        }

        // A solo radar session with no AI Tower: the student works OAK_DEP and the pilot is on the student's frequency.
        SimulationEngine engine = AiTestFixture.Load(LocalRulesTests.RvSidDepartureOn30, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_DEP");
        scenario.StudentPositionType = "APP";
        AircraftState linedUp = Departure(engine);
        Assert.Null(linedUp.TunedPosition);
        // The tower's takeoff clearance, scripted so it is not the student's contact (an instructor CTO on the ground would be).
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = linedUp, PresetCommands = [new PresetCommand { Command = "CTO MRD", TimeOffset = 0 }] }
        );

        for (int t = 0; !IsPatternExitCompleted(Departure(engine)); t++)
        {
            Assert.True(t < 600, "the pattern exit never completed");
            AiTestFixture.Tick(engine, 1);
            AircraftState departure = Departure(engine);
            if (!IsPatternExitCompleted(departure))
            {
                AssertNotCheckedIn(departure, t);
            }
        }

        AssertChecksInWithTheStudent(engine);
    }

    [Fact]
    public void ClosedTrafficDeparture_KeepsItsPatternPlanOnTheCircuit_AndIsNotTransferred()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, TestAiPositions.NorCalApproach(_zoa));
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRT");
        Assert.True(cleared.Success, cleared.Message);

        AircraftState upwind = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.EffectivePhase is UpwindPhase, 300);
        Assert.Equal(AfterRunway.Keep, upwind.TowerPlan?.AfterRunway);
        AircraftState downwind = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.EffectivePhase is DownwindPhase, 300);
        Assert.Equal(AfterRunway.Keep, downwind.TowerPlan?.AfterRunway);
        Assert.Empty(Transfers(engine, AiConnectionId.Format(tower.PositionId)));
    }

    [Theory]
    [InlineData("HPPL")]
    [InlineData("HOLDP OAK 280 1M L")]
    public void PatternExitDepartureGivenAHoldOnTheUpwind_IsTransferredOnceClearOfTheRunway(string command)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, approach);
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRC");
        Assert.True(cleared.Success, cleared.Message);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround && (ac.Phases?.EffectivePhase is UpwindPhase), 300);
        CommandResult hold = engine.SendCommand(LocalRulesTests.Callsign, command);
        Assert.True(hold.Success, hold.Message);

        string towerId = AiConnectionId.Format(tower.PositionId);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, _ => Transfers(engine, towerId).Any(), 300);
        Assert.Equal($"CT {approach.Callsign}", Assert.Single(Transfers(engine, towerId)).Command);
    }

    [Fact]
    public void PatternExitDepartureWithAConditionalClimbViaFiredOnItsExitLegs_KeepsTheExitHeadingUntilTheExitCompletes()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = LoadWithLocal(LocalRulesTests.RvSidDepartureOn30, 7, tower, TestAiPositions.NorCalApproach(_zoa));
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CTO MRD");
        Assert.True(cleared.Success, cleared.Message);
        CommandResult conditional = engine.SendCommand(LocalRulesTests.Callsign, "LV 010 CVIA");
        Assert.True(conditional.Success, conditional.Message);

        AircraftState fired = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Queue.Blocks.TrueForAll(b => b.IsApplied), 300);
        Assert.Contains(fired.Phases!.Phases, p => p is PatternExitPhase { Status: PhaseStatus.Pending or PhaseStatus.Active });
        Assert.Equal(TransferAt.ExitHeading, fired.TowerPlan?.TransferAt);

        AircraftState exited = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, IsPatternExitCompleted, 600);
        Assert.Equal(TransferAt.RunwayEndHalfMile, exited.TowerPlan?.TransferAt);
    }

    [Fact]
    public void SameSeed_SameActionsAnomaliesAndSnapshot_WithTheLocalBrain()
    {
        if (_zoa is null)
        {
            return;
        }

        (string Actions, string Anomalies, string Snapshot) first = Run(42);
        (string Actions, string Anomalies, string Snapshot) second = Run(42);

        Assert.Equal(first.Actions, second.Actions);
        Assert.Equal(first.Anomalies, second.Anomalies);
        Assert.Equal(first.Snapshot, second.Snapshot);
        Assert.Contains("CT NCT_APP", first.Actions);
    }

    private (string Actions, string Anomalies, string Snapshot) Run(int seed)
    {
        SimulationEngine engine = LoadWithLocal(
            LocalRulesTests.RvSidDepartureOn30,
            seed,
            TestAiPositions.OakTower(_zoa!),
            TestAiPositions.NorCalApproach(_zoa!)
        );
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        var anomalies = new List<AiAnomalyEvent>();
        for (int t = 0; t < 300; t++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }

        return (
            JsonSerializer.Serialize(engine.Scenario!.ActionLog, RecordingJsonOptions.Default),
            JsonSerializer.Serialize(anomalies, RecordingJsonOptions.Default),
            WithoutVirtualNodeIds(JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default))
        );
    }

    /// <summary>Issues TG and ticks to the option's liftoff: on the runway in the touch-and-go, then airborne again.</summary>
    private static AircraftState FlyTouchAndGo(SimulationEngine engine)
    {
        CommandResult option = engine.SendCommand(LocalRulesTests.Callsign, "TG");
        Assert.True(option.Success, option.Message);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => (ac.Phases?.CurrentPhase is TouchAndGoPhase) && ac.IsOnGround, 600);
        return AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);
    }

    /// <summary>A touch-and-go, then out of the circuit on a heading once the option's climb is done.</summary>
    private static void ClimbOutOfATouchAndGo(SimulationEngine engine)
    {
        FlyTouchAndGo(engine);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.Phases?.CurrentPhase is not TouchAndGoPhase, 120);
        CommandResult heading = engine.SendCommand(LocalRulesTests.Callsign, "FH 330");
        Assert.True(heading.Success, heading.Message);
    }

    /// <summary>
    /// Puts the aircraft on the OAK 30 final approach course 6 nm out, on the glideslope at 1,900 ft and 170 kt, and clears it for
    /// the ILS.
    /// </summary>
    private static void ClearForTheIlsOnFinal(SimulationEngine engine)
    {
        AircraftState aircraft = Departure(engine);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        aircraft.Position = GeoMath.ProjectPoint(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            new TrueHeading(runway.TrueHeading.Degrees + 180),
            6
        );
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.Altitude = 1900;
        aircraft.VerticalSpeed = 0;
        aircraft.Targets.TargetAltitude = 1900;
        aircraft.Targets.AssignedAltitude = 1900;
        aircraft.IndicatedAirspeed = 170;
        aircraft.Targets.TargetSpeed = 170;
        CommandResult cleared = engine.SendCommand(LocalRulesTests.Callsign, "CAPP I30 OAK");
        Assert.True(cleared.Success, cleared.Message);
    }

    /// <summary>
    /// One second of a pattern-exit departure under the AI Tower: records the leg it flies (<paramref name="flown"/>, in order),
    /// asserts its plan still transfers it on that leg and that no CT came before the pattern exit completed. True once the
    /// exit is complete.
    /// </summary>
    private static bool ObservePatternExitSecond(SimulationEngine engine, string towerId, string exit, int t, List<string> flown)
    {
        AircraftState departure = Departure(engine);
        if (PatternExitLegOf(departure) is { } legName)
        {
            RecordLeg(flown, legName);
            Assert.True(departure.TowerPlan is { AfterRunway: AfterRunway.Transfer }, $"no transfer plan on the {legName} at t={t}");
        }

        bool exitCompleted = IsPatternExitCompleted(departure);
        string phase = CurrentPhaseName(departure);
        Assert.True(exitCompleted || !Transfers(engine, towerId).Any(), $"transferred on the {phase} before the pattern exit completed, t={t}");
        if (exitCompleted && Transfers(engine, towerId).Any())
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{exit}: CT at t={t} with phase {phase}, heading {departure.TrueHeading.Degrees:F0}");
        }

        return exitCompleted;
    }

    /// <summary>The pattern-exit leg the aircraft flies (a 360 or S-turns on one included), by phase type name; null on any other phase.</summary>
    private static string? PatternExitLegOf(AircraftState departure) =>
        (departure.Phases?.EffectivePhase is (UpwindPhase or CrosswindPhase or PatternExitPhase or MakeTurnPhase or STurnPhase) and { } leg)
            ? leg.GetType().Name
            : null;

    private static void RecordLeg(List<string> flown, string legName)
    {
        if (flown.LastOrDefault() != legName)
        {
            flown.Add(legName);
        }
    }

    /// <summary>
    /// The pattern exit is complete: the leg that ends the phase list is a completed exit leg (a turn on the exit leg marks the
    /// interrupted one completed, so only the last counts) and the aircraft is within 5 degrees of its exit heading.
    /// </summary>
    private static bool IsPatternExitCompleted(AircraftState departure) =>
        (departure.Phases?.Phases is [.., PatternExitPhase { Status: PhaseStatus.Completed } exit])
        && (departure.TrueHeading.AbsAngleTo(exit.ExitHeading) < 5.0);

    private static string CurrentPhaseName(AircraftState departure) => departure.Phases?.CurrentPhase?.Name ?? "none";

    private SimulationEngine LoadWithLocal(string scenarioJson, int seed, AiPositionConfig tower, AiPositionConfig approach) =>
        AiTestFixture.LoadWith(
            scenarioJson,
            _zoa!,
            seed,
            [tower, approach],
            "30",
            p => p.Role == ControlRole.Local ? new LocalBrain(p) : new ObserverBrain(p)
        );

    /// <summary>
    /// The departure lined up on KOAK 30 under the AI OAK tower alone, an OAK_DEP student in solo training and the pilot tuned to
    /// the tower, cleared for takeoff by a scripted <paramref name="clearance"/> (an instructor's would be the student's contact).
    /// </summary>
    private (SimulationEngine Engine, string TowerId) TowerTunedDeparture(string scenarioJson, string clearance)
    {
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(scenarioJson, _zoa!, 7, [tower], "30", p => new LocalBrain(p));
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_DEP");
        scenario.StudentPositionType = "APP";
        AircraftState linedUp = Departure(engine);
        linedUp.TunedPosition = tower.Identity;
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = linedUp, PresetCommands = [new PresetCommand { Command = clearance, TimeOffset = 0 }] }
        );
        Assert.False(linedUp.HasMadeInitialContact);
        return (engine, AiConnectionId.Format(tower.PositionId));
    }

    /// <summary>
    /// The KOAK 30 departure with no SID or route, as <paramref name="aircraftType"/> filed at
    /// <paramref name="cruiseAltitudeFt"/> (0 for none).
    /// </summary>
    private static string NoSidDeparture(string aircraftType, string cruiseAltitudeFt) =>
        LocalRulesTests
            .RvSidDepartureOn30.Replace("\"cruiseAltitude\": 17000", $"\"cruiseAltitude\": {cruiseAltitudeFt}", StringComparison.Ordinal)
            .Replace("\"route\": \"NIMI6 OAK SAU\"", "\"route\": \"\"", StringComparison.Ordinal)
            .Replace("\"B738\"", $"\"{aircraftType}\"", StringComparison.Ordinal);

    private TrackOwner Position(string callsign) =>
        _zoa!.ResolvePosition(_zoa!.FindPositionByCallsign(callsign, facilityHint: null)!.Id) ?? throw new InvalidOperationException(callsign);

    /// <summary>How far past the OAK 30 landing threshold the aircraft is, along the runway; negative short of it.</summary>
    private static double PastOak30ThresholdNm(SimulationEngine engine, AircraftState aircraft)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        return GeoMath.AlongTrackDistanceNm(aircraft.Position, LandingThreshold.Resolve(runway, engine.World.GroundLayout), runway.TrueHeading);
    }

    private static AircraftState Departure(SimulationEngine engine) => engine.FindAircraft(LocalRulesTests.Callsign)!;

    private static RunwayInfo OwnRunway(AircraftState aircraft) => aircraft.Phases?.DepartureRunway ?? aircraft.Phases!.AssignedRunway!;

    /// <summary>
    /// Ticks to the AI tower's transfer, at most <paramref name="budgetSeconds"/>, asserting the pilot neither checks in with the
    /// student nor has the instructor warned of a held check-in before it.
    /// </summary>
    private static RecordedCommand TickToTheTransferWithNoCheckIn(SimulationEngine engine, string towerId, int budgetSeconds)
    {
        for (int t = 0; t < budgetSeconds; t++)
        {
            AiTestFixture.Tick(engine, 1);
            if (Transfers(engine, towerId).FirstOrDefault() is { } transfer)
            {
                return transfer;
            }

            AssertNotCheckedIn(Departure(engine), t);
        }

        throw new InvalidOperationException($"no transfer in {budgetSeconds} s");
    }

    private static void AssertNotCheckedIn(AircraftState departure, int t)
    {
        Assert.False(departure.HasMadeInitialContact, $"checked in at t={t}, tuned to {departure.TunedPosition?.Callsign ?? "the student"}");
        Assert.False(departure.AirborneCheckInHeldWarned, $"instructor warned of a held check-in at t={t}");
    }

    /// <summary>The pilot checks in with the student within half a minute and is then on the student's frequency.</summary>
    private static void AssertChecksInWithTheStudent(SimulationEngine engine)
    {
        AircraftState checkedIn = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => ac.HasMadeInitialContact, 30);
        Assert.Null(checkedIn.TunedPosition);
        Assert.False(checkedIn.AirborneCheckInHeldWarned);
    }

    /// <summary>Virtual ground node ids come from a process-wide counter, so two runs in one process label them differently.</summary>
    private static string WithoutVirtualNodeIds(string snapshotJson)
    {
        string scalar = NodeIdNumberRegex().Replace(snapshotJson, "$1-V");
        return NodeIdListRegex().Replace(scalar, m => m.Groups[1].Value + NegativeIdSuffixRegex().Replace(m.Groups[2].Value, "-V"));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeId"":)-\d+")]
    private static partial System.Text.RegularExpressions.Regex NodeIdNumberRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"(""[A-Za-z]*NodeIds"":\[)([^\]]*)")]
    private static partial System.Text.RegularExpressions.Regex NodeIdListRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"-\d+")]
    private static partial System.Text.RegularExpressions.Regex NegativeIdSuffixRegex();

    private static IEnumerable<RecordedCommand> Transfers(SimulationEngine engine, string towerId) =>
        engine
            .Scenario!.ActionLog.OfType<RecordedCommand>()
            .Where(a => (a.ConnectionId == towerId) && a.Command.StartsWith("CT ", StringComparison.Ordinal));
}

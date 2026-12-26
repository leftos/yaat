using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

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
        Departure(engine).LiftoffRunway = NavigationDatabase.Instance.GetRunway("SJC", "30L") ?? throw new InvalidOperationException("SJC 30L");
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "SG").Success);
        AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => (ac.Phases?.CurrentPhase is StopAndGoPhase) && ac.IsOnGround, 300);
        AircraftState climbing = AiTestFixture.TickUntil(engine, LocalRulesTests.Callsign, ac => !ac.IsOnGround, 300);

        RunwayInfo? liftoff = climbing.LiftoffRunway;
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

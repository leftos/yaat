using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The silent simulated tower (YAAT-1180) for departures: where the student does not work the tower and no AI tower covers
/// the airport, a departure the student transferred (CT or FCA on the ground) is cleared for takeoff at its runway a short
/// delay after the transfer, once the runway is clear; one that was not transferred holds. SWA1234 (B738) taxis from OAK
/// stand SIG4 to the bar of 28R under a ZOA student on OAK ground.
/// </summary>
[Collection("NavDbMutator")]
public class SimulatedTowerTests
{
    private const string Callsign = "SWA1234";
    private const string SimTowerNote = "[Sim tower]";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public SimulatedTowerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Transferred_AtTheBar_IsClearedAfterItsDelay()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        SimScenarioState scenario = run.Engine.Scenario!;
        double stamp = Transfer(run);
        int delay = SimulationEngine.SimulatedTowerCtoDelaySeconds(Callsign);
        Assert.InRange(delay, 5, 20);
        Assert.Equal(scenario.ElapsedSeconds, stamp);

        while (scenario.ElapsedSeconds < stamp + delay - 1)
        {
            run.Engine.TickOneSecond();
            Assert.False(SimTowerCleared(run), $"cleared at {scenario.ElapsedSeconds}, before stamp {stamp} + delay {delay}");
        }

        Assert.Equal(stamp + delay - 1, scenario.ElapsedSeconds);
        run.Engine.TickOneSecond();
        Assert.Equal(stamp + delay, scenario.ElapsedSeconds);
        Assert.True(SimTowerCleared(run), "not cleared at stamp + delay");
        Assert.Contains(run.Terminal, t => t.Message == "[Sim tower] Cleared for takeoff, runway 28R");
    }

    [Fact]
    public void StudentCtoAfterTheTransfer_IsNotHeard_AndTheSimTowerClearsOnce()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        SimScenarioState scenario = run.Engine.Scenario!;
        double stamp = Transfer(run);
        int delay = SimulationEngine.SimulatedTowerCtoDelaySeconds(Callsign);
        while (scenario.ElapsedSeconds < stamp + delay - 1)
        {
            run.Engine.TickOneSecond();
        }

        // The pilot is on the tower frequency now: the student's CTO is not heard.
        CommandResult cto = run.Engine.IssueAsStudent(Callsign, "CTO");
        Assert.False(cto.Success);
        Assert.Null(cto.Message);
        run.Engine.TickOneSecond();

        Assert.True(SimTowerCleared(run), "the simulated tower did not clear the transferred departure");
        Assert.Single(run.Aircraft.Phases!.Phases, p => p is TakeoffPhase);
    }

    /// <summary>
    /// A CTO the student gives while the pilot is still on the student's frequency is heard, so the departure is cleared
    /// before its transfer and the simulated tower never clears it a second time.
    /// </summary>
    [Fact]
    public void StudentCtoBeforeTheTransfer_IsHeard_AndTheSimTowerDoesNotClear()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        CommandResult cto = run.Engine.IssueAsStudent(Callsign, "CTO");
        Assert.True(cto.Success, cto.Message);
        double stamp = Transfer(run);
        int delay = SimulationEngine.SimulatedTowerCtoDelaySeconds(Callsign);
        while (run.Engine.Scenario!.ElapsedSeconds < stamp + delay + 5)
        {
            run.Engine.TickOneSecond();
        }

        Assert.False(SimTowerCleared(run), "the simulated tower cleared a departure the student had already cleared");
        Assert.Single(run.Aircraft.Phases!.Phases, p => p is TakeoffPhase);
    }

    [Fact]
    public void NotTransferred_Holds()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        Tick(run.Engine, 120);

        Assert.False(SimTowerCleared(run));
        Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases!.CurrentPhase);
        Assert.Null(run.Aircraft.Phases.DepartureClearance);
    }

    [Fact]
    public void TransferredWhileTaxiing_IsClearedOnArrival()
    {
        if (Load("OAK_GND", "GND", AtcPositionLevel.Ground, withRunwayBlocker: false) is not { } run)
        {
            return;
        }

        CommandResult taxi = run.Engine.SendCommand(Callsign, "TAXIAUTO 28R");
        Assert.True(taxi.Success, taxi.Message);
        double stamp = Transfer(run);
        int delay = SimulationEngine.SimulatedTowerCtoDelaySeconds(Callsign);

        Assert.True(TickUntil(run.Engine, () => IsAtTheBar(run.Aircraft), 900) > 0, "never reached the bar of its departure runway");
        Assert.True(run.Engine.Scenario!.ElapsedSeconds >= stamp + delay, "the taxi was shorter than the delay");
        Assert.False(SimTowerCleared(run), "cleared before it reached the bar");

        Assert.Equal(1, TickUntil(run.Engine, () => SimTowerCleared(run), 5));
    }

    [Fact]
    public void AiTower_NothingHappens()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground, zoa => [TestAiPositions.OakTower(zoa)]) is not { } run)
        {
            return;
        }

        Transfer(run);
        Tick(run.Engine, 60);

        Assert.False(SimTowerCleared(run), "the simulated tower cleared a departure an AI tower works");
    }

    [Fact]
    public void TowerStudent_NothingHappens()
    {
        if (LoadAtTheBar("OAK_TWR", "TWR", AtcPositionLevel.Ground) is not { } run)
        {
            return;
        }

        Transfer(run);
        Tick(run.Engine, 60);

        Assert.False(SimTowerCleared(run));
        Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void NullRange_NothingHappens()
    {
        if (LoadAtTheBar("OAK_GND", "GND", null) is not { } run)
        {
            return;
        }

        Transfer(run);
        Tick(run.Engine, 60);

        Assert.False(SimTowerCleared(run));
        Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases!.CurrentPhase);
    }

    [Fact]
    public void HeldForRelease_IsLeftToTheHfrPath()
    {
        if (Load("OAK_GND", "GND", AtcPositionLevel.Ground, withRunwayBlocker: false) is not { } run)
        {
            return;
        }

        SimScenarioState scenario = run.Engine.Scenario!;
        Assert.True(HeldReleaseService.Arm(scenario, run.Engine.World, "KOAK").Success);
        Assert.True(run.Aircraft.Ground.HeldForRelease);
        TaxiToTheBar(run);
        Transfer(run);
        Tick(run.Engine, 60);

        Assert.False(SimTowerCleared(run), "the simulated tower cleared a departure held for release");
        Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases!.CurrentPhase);

        Assert.True(HeldReleaseService.Release(scenario, run.Engine.World, run.Engine.World.Rng, Callsign, null).Success);
        Assert.True(
            TickUntil(run.Engine, () => run.Aircraft.Phases?.CurrentPhase is not HoldingShortPhase, 120) > 0,
            "never departed on its release"
        );

        Assert.False(SimTowerCleared(run), "the simulated tower cleared a departure the hold-for-release path had just cleared");
        Assert.Contains(run.Terminal, t => t.Message.Contains("[HFR] Released", StringComparison.Ordinal));
    }

    [Fact]
    public void RunwayOccupied_Waits()
    {
        if (Load("OAK_GND", "GND", AtcPositionLevel.Ground, withRunwayBlocker: true) is not { } run)
        {
            return;
        }

        AircraftState blocker = run.Engine.FindAircraft("AAL100") ?? throw new InvalidOperationException("AAL100 did not spawn");
        TaxiToTheBar(run);
        Transfer(run);
        Tick(run.Engine, 40);

        Assert.False(SimTowerCleared(run), "cleared with an aircraft lined up on the runway");
        Assert.True(blocker.IsOnGround);

        CommandResult cto = run.Engine.SendCommand("AAL100", "CTO");
        Assert.True(cto.Success, cto.Message);
        Assert.True(TickUntil(run.Engine, () => SimTowerCleared(run), 240) > 0, "never cleared once the runway was clear");
        Assert.False(blocker.IsOnGround, "cleared before the departure ahead had left the runway");
        Assert.NotNull(blocker.LastRunwayUse?.RollStartedAtSeconds);
    }

    /// <summary>
    /// A B77W at the 28L bar and a B738 at the 28R bar wait out the same interval behind a B77W off 28L. The B77W is cleared
    /// first, and in that same second its clearance already holds the B738.
    /// </summary>
    [Fact]
    public void DepartureClearedEarlierInTheSameSecond_HoldsTheOneOnTheParallel()
    {
        var groundData = new TestAirportGroundData();
        if ((_zoa is null) || (groundData.GetLayout("SFO") is not { } layout))
        {
            return;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entry => terminal.Add(entry);
        engine.LoadScenario(SfoScenarioJson, 42, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = _zoa.ResolvePosition(_zoa.FindPositionByCallsign("SFO_GND", facilityHint: null)!.Id);
        scenario.StudentPositionType = "GND";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Ground;
        engine.TickOneSecond();

        RunwayInfo left = SfoRunway("28L");
        AircraftState heavy = HoldShortAt(engine, "UAL900", left, layout, 0);
        AircraftState narrow = HoldShortAt(engine, "SWA200", SfoRunway("28R"), layout, 0);
        heavy.Ground.LeftStudentFrequencyAtSeconds -= 1;
        AircraftState lead = OnFinal(left, "UAL1", -3.0);
        lead.AircraftType = "B77W";
        lead.AirportId = left.AirportId;
        lead.Altitude = left.ElevationFt + 3000;
        lead.VerticalSpeed = 2500;
        GroundFrame.RecordRunwayUse(lead, left, scenario.ElapsedSeconds, scenario.ElapsedSeconds + 40, null);
        engine.World.AddAircraft(lead);

        Assert.True(TickUntil(engine, () => terminal.Any(t => t.Message.StartsWith(SimTowerNote, StringComparison.Ordinal)), 200) > 0);

        TerminalEntry cleared = Assert.Single(terminal, t => t.Message.StartsWith(SimTowerNote, StringComparison.Ordinal));
        Assert.Equal(heavy.Callsign, cleared.Callsign);
        Assert.IsType<HoldingShortPhase>(narrow.Phases!.CurrentPhase);
    }

    /// <summary>Two departures at two bars of 28R, due in the same second: one is cleared, and the other once that one is gone.</summary>
    [Fact]
    public void DeparturesAtTwoBarsOfOneRunway_AreNotClearedTogether()
    {
        if (LoadSfo() is not var (engine, layout))
        {
            return;
        }

        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entry => terminal.Add(entry);
        SimScenarioState scenario = engine.Scenario!;

        RunwayInfo runway = SfoRunway("28R");
        AircraftState one = HoldShortAt(engine, "UAL900", runway, layout, 0);
        AircraftState two = HoldShortAt(engine, "SWA200", runway, layout, 1);
        one.AircraftType = "B738";
        double dueAt = scenario.ElapsedSeconds + 25;
        one.Ground.LeftStudentFrequencyAtSeconds = dueAt - SimulationEngine.SimulatedTowerCtoDelaySeconds(one.Callsign);
        two.Ground.LeftStudentFrequencyAtSeconds = dueAt - SimulationEngine.SimulatedTowerCtoDelaySeconds(two.Callsign);

        Assert.True(TickUntil(engine, () => terminal.Any(IsSimTowerNote), 60) > 0, "neither was cleared");
        TerminalEntry first = Assert.Single(terminal, IsSimTowerNote);
        AircraftState leader = (first.Callsign == one.Callsign) ? one : two;

        Assert.True(TickUntil(engine, () => terminal.Count(IsSimTowerNote) == 2, 400) > 0, "the second was never cleared");
        Assert.False(leader.IsOnGround, "the second was cleared before the first had left the runway");
    }

    /// <summary>
    /// A line-up or takeoff clearance at another bar of 28R, either end, keeps the departure waiting from the moment it is issued:
    /// while the pilot has yet to react, and taken, with the aircraft still in its hold.
    /// </summary>
    [Theory]
    [InlineData("28R", "CTO", false)]
    [InlineData("28R", "CTO", true)]
    [InlineData("28R", "LUAW", false)]
    [InlineData("28R", "LUAW", true)]
    [InlineData("10L", "CTO", false)]
    [InlineData("10L", "CTO", true)]
    [InlineData("10L", "LUAW", false)]
    [InlineData("10L", "LUAW", true)]
    public void ClearedAtAnotherBarOfTheRunway_Waits(string end, string command, bool taken)
    {
        if (LoadSfo() is not var (engine, layout))
        {
            return;
        }

        RunwayInfo runway = SfoRunway("28R");
        AircraftState departure = HoldShortAt(engine, "UAL900", runway, layout, 0);
        AircraftState other = HoldShortAt(engine, "SWA200", SfoRunway(end), layout, end == "28R" ? 1 : 0);
        Assert.Null(SfoReason(engine, departure, runway, layout));

        if (taken)
        {
            CommandResult result = engine.SendCommand(other.Callsign, command);
            Assert.True(result.Success, result.Message);
        }
        else
        {
            ParsedCommand pending = command == "CTO" ? new ClearedForTakeoffCommand(new DefaultDeparture()) : new LineUpAndWaitCommand();
            var deferred = new DeferredDispatch(4, new CompoundCommand([new ParsedBlock(null, [pending])])) { IsReactionDelay = true };
            other.DeferredDispatches.Add(deferred);
        }

        Assert.IsType<HoldingShortPhase>(other.Phases!.CurrentPhase);
        Assert.Equal($"SWA200 cleared for runway {end}", SfoReason(engine, departure, runway, layout));
    }

    /// <summary>
    /// A takeoff clearance stored on a hold nothing has satisfied, as after a hold for release, cannot be used: it keeps nobody waiting
    /// on its runway, nor by its wake on the parallel.
    /// </summary>
    [Theory]
    [InlineData("28R", 1)]
    [InlineData("28L", 0)]
    public void ClearanceStoredOnAnUnsatisfiedHold_HoldsNobody(string otherRunway, int bar)
    {
        if (LoadSfo() is not var (engine, layout))
        {
            return;
        }

        RunwayInfo runway = SfoRunway("28R");
        AircraftState departure = HoldShortAt(engine, "SWA200", runway, layout, 0);
        AircraftState heavy = HoldShortAt(engine, "UAL900", SfoRunway(otherRunway), layout, bar);
        heavy.Ground.HeldForRelease = true;
        heavy.Phases!.DepartureClearance = new DepartureClearanceInfo { Type = ClearanceType.ClearedForTakeoff, Departure = new DefaultDeparture() };

        Assert.Null(SfoReason(engine, departure, runway, layout));
    }

    private static string? SfoReason(SimulationEngine engine, AircraftState departure, RunwayInfo runway, AirportGroundLayout layout) =>
        SimulatedTowerRunwayGuard.ReasonToWait(
            new TowerTakeoff(departure, runway, null),
            engine.World.GetSnapshot(),
            layout,
            engine.Scenario!.ElapsedSeconds
        );

    /// <summary>SFO_GND's solo room with UAL900 and SWA200 spawned; null when the ARTCC config or the layout is missing.</summary>
    private (SimulationEngine Engine, AirportGroundLayout Layout)? LoadSfo()
    {
        var groundData = new TestAirportGroundData();
        if ((_zoa is null) || (groundData.GetLayout("SFO") is not { } layout))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.LoadScenario(SfoScenarioJson, 42, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = _zoa.ResolvePosition(_zoa.FindPositionByCallsign("SFO_GND", facilityHint: null)!.Id);
        scenario.StudentPositionType = "GND";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Ground;
        engine.TickOneSecond();
        return (engine, layout);
    }

    private static bool IsSimTowerNote(TerminalEntry entry) => entry.Message.StartsWith(SimTowerNote, StringComparison.Ordinal);

    private static RunwayInfo SfoRunway(string designator) =>
        NavigationDatabase.Instance.GetRunway("SFO", designator) ?? throw new InvalidOperationException($"no runway SFO {designator}");

    /// <summary>
    /// Puts the spawned departure at the bar of <paramref name="runway"/> that is <paramref name="barFromThreshold"/> places from its
    /// threshold, the nearest being 0, transferred to the tower.
    /// </summary>
    private static AircraftState HoldShortAt(
        SimulationEngine engine,
        string callsign,
        RunwayInfo runway,
        AirportGroundLayout layout,
        int barFromThreshold
    )
    {
        AircraftState aircraft = engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} did not spawn");
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        GroundNode bar = layout
            .Nodes.Values.Where(node => RunwayOccupancy.IsBarOf(layout, node.Id, runway))
            .OrderBy(node => GeoMath.DistanceNm(node.Position, threshold))
            .ElementAt(barFromThreshold);
        aircraft.Position = bar.Position;
        aircraft.TrueHeading = runway.TrueHeading;
        aircraft.Ground.Layout = layout;
        aircraft.Ground.LeftStudentFrequencyAtSeconds = engine.Scenario!.ElapsedSeconds;
        var hold = new HoldShortPoint
        {
            NodeId = bar.Id,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = runway.Designator,
        };
        aircraft.Phases = new PhaseList { AssignedRunway = runway };
        aircraft.Phases.Add(new HoldingShortPhase(hold, HoldShortArrival.HeldShort));
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty));
        return aircraft;
    }

    private const string SfoScenarioJson = """
        {
          "id": "simulated-tower-parallels",
          "name": "Simulated tower parallel departures",
          "artccId": "ZOA",
          "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1", "aircraftId": "UAL900", "aircraftType": "B77W", "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "D3" },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B77W"
              },
              "presetCommands": []
            },
            {
              "id": "a2", "aircraftId": "SWA200", "aircraftType": "B738", "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "D2" },
              "flightplan": {
                "rules": "IFR", "departure": "KSFO", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                "route": "", "remarks": "", "aircraftType": "B738"
              },
              "presetCommands": []
            }
          ]
        }
        """;

    [Fact]
    public void ArrivalInsideTheFinalGate_Waits()
    {
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("OAK", "28R");
        if (runway is null)
        {
            return;
        }

        var departure = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            AirportId = "OAK",
            Position = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            IsOnGround = true,
        };

        AircraftState near = OnFinal(runway, "N152SP", 2.0);
        string? reason = SimulatedTowerRunwayGuard.ReasonToWait(new TowerTakeoff(departure, runway, null), [departure, near], null, 0);
        Assert.NotNull(reason);
        Assert.Contains("N152SP", reason, StringComparison.Ordinal);

        AircraftState far = OnFinal(runway, "N152SP", 6.0);
        Assert.Null(SimulatedTowerRunwayGuard.ReasonToWait(new TowerTakeoff(departure, runway, null), [departure, far], null, 0));
    }

    [Fact]
    public void SnapshotRestoreMidDelay_ClearsAtTheSameSecond()
    {
        if (LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) is not { } straight)
        {
            return;
        }

        Transfer(straight);
        Assert.True(TickUntil(straight.Engine, () => IsCleared(straight.Engine), 60) > 0, "never cleared");
        double straightClearedAt = straight.Engine.Scenario!.ElapsedSeconds;

        Run restored = LoadAtTheBar("OAK_GND", "GND", AtcPositionLevel.Ground) ?? throw new InvalidOperationException("second load failed");
        double stamp = Transfer(restored);
        Tick(restored.Engine, 2);
        Assert.False(IsCleared(restored.Engine), "cleared before the snapshot");

        string json = JsonSerializer.Serialize(restored.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        restored.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState aircraft = restored.Engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} lost in the restore");
        Assert.Equal(stamp, aircraft.Ground.LeftStudentFrequencyAtSeconds);

        Assert.True(TickUntil(restored.Engine, () => IsCleared(restored.Engine), 60) > 0, "never cleared after the restore");
        Assert.Equal(straightClearedAt, restored.Engine.Scenario!.ElapsedSeconds);
        Assert.Equal(stamp + SimulationEngine.SimulatedTowerCtoDelaySeconds(Callsign), straightClearedAt);
    }

    [Fact]
    public void SimulatedTowerCtoDelaySeconds_StaysInRange()
    {
        foreach (string callsign in new[] { "SWA1234", "AAL1828", "N152SP", "UAL1", "SKW5432", "N513SJ", "DAL2011", "A" })
        {
            int delay = SimulationEngine.SimulatedTowerCtoDelaySeconds(callsign);
            Assert.InRange(delay, 5, 20);
            Assert.Equal(delay, SimulationEngine.SimulatedTowerCtoDelaySeconds(callsign));
        }
    }

    private static AircraftState OnFinal(RunwayInfo runway, string callsign, double distanceNm)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            AirportId = "OAK",
            Position = GeoMath.ProjectPoint(threshold, runway.TrueHeading.ToReciprocal(), distanceNm),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + (distanceNm * 318),
            IndicatedAirspeed = 140,
            VerticalSpeed = -700,
            IsOnGround = false,
            Phases = new PhaseList { AssignedRunway = runway },
        };
    }

    private sealed record Run(SimulationEngine Engine, AircraftState Aircraft, List<TerminalEntry> Terminal);

    private static bool SimTowerCleared(Run run) => run.Terminal.Any(t => t.Message.StartsWith(SimTowerNote, StringComparison.Ordinal));

    /// <summary>True once the departure has a takeoff clearance, or has left the bar on one.</summary>
    private static bool IsCleared(SimulationEngine engine) =>
        engine.FindAircraft(Callsign) is { } aircraft
        && ((aircraft.Phases?.DepartureClearance is not null) || (aircraft.Phases?.CurrentPhase is not HoldingShortPhase));

    private static bool IsAtTheBar(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };

    /// <summary>The student's CT to OAK tower through the command path; returns the transfer stamp it left.</summary>
    private static double Transfer(Run run)
    {
        CommandResult ct = run.Engine.SendCommand(Callsign, "CT OAK_TWR");
        Assert.True(ct.Success, ct.Message);
        return run.Aircraft.Ground.LeftStudentFrequencyAtSeconds ?? throw new InvalidOperationException("the CT left no transfer stamp");
    }

    private static void TaxiToTheBar(Run run)
    {
        CommandResult taxi = run.Engine.SendCommand(Callsign, "TAXIAUTO 28R");
        Assert.True(taxi.Success, taxi.Message);
        Assert.True(TickUntil(run.Engine, () => IsAtTheBar(run.Aircraft), 900) > 0, "never reached the bar of its departure runway");
    }

    private Run? LoadAtTheBar(string studentCallsign, string studentType, AtcPositionLevel? lowest) =>
        LoadAtTheBar(studentCallsign, studentType, lowest, _ => []);

    /// <summary>Loads SWA1234 under the student (<see cref="Load"/>, AI staffing from <paramref name="aiStaffed"/>) and taxis it to the bar of 28R.</summary>
    private Run? LoadAtTheBar(
        string studentCallsign,
        string studentType,
        AtcPositionLevel? lowest,
        Func<ArtccConfigRoot, IReadOnlyList<AiPositionConfig>> aiStaffed
    )
    {
        if (Load(studentCallsign, studentType, lowest, withRunwayBlocker: false) is not { } run)
        {
            return null;
        }

        run.Engine.Scenario!.SetAiStaffedPositions(aiStaffed(_zoa!));
        TaxiToTheBar(run);
        return run;
    }

    /// <summary>
    /// Loads SWA1234 on its OAK stand in a solo room whose student works <paramref name="studentCallsign"/> with the lowest
    /// worked level <paramref name="lowest"/>; with <paramref name="withRunwayBlocker"/>, AAL100 also spawns lined up on 28R
    /// with a SAY preset, so it stays there until it is cleared.
    /// </summary>
    private Run? Load(string studentCallsign, string studentType, AtcPositionLevel? lowest, bool withRunwayBlocker)
    {
        var groundData = new TestAirportGroundData();
        if ((_zoa is null) || (groundData.GetLayout("OAK") is null))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        var terminal = new List<TerminalEntry>();
        engine.TerminalEntryEmitted += entry => terminal.Add(entry);
        List<string> warnings = engine.LoadScenario(ScenarioJson(withRunwayBlocker), 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        PositionConfig student = _zoa.FindPositionByCallsign(studentCallsign, facilityHint: null)!;
        scenario.StudentPosition = _zoa.ResolvePosition(student.Id);
        scenario.StudentPositionType = studentType;
        scenario.StudentLowestWorkedLevel = lowest;
        engine.TickOneSecond();
        AircraftState aircraft = engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} did not spawn");
        return new Run(engine, aircraft, terminal);
    }

    private static string ScenarioJson(bool withRunwayBlocker)
    {
        string blocker = withRunwayBlocker
            ? """
                ,
                {
                  "id": "a2",
                  "aircraftId": "AAL100",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": { "type": "OnRunway", "runway": "28R" },
                  "airportId": "OAK",
                  "flightplan": {
                    "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                    "route": "", "remarks": "", "aircraftType": "B738"
                  },
                  "presetCommands": [ { "id": "p0", "command": "SAY HOLDING IN POSITION", "timeOffset": 0 } ]
                }
                """
            : "";
        return $$"""
            {
              "id": "simulated-tower",
              "name": "Simulated tower departures",
              "artccId": "ZOA",
              "primaryAirportId": "OAK",
              "aircraft": [
                {
                  "id": "a1",
                  "aircraftId": "{{Callsign}}",
                  "aircraftType": "B738",
                  "transponderMode": "C",
                  "startingConditions": { "type": "Parking", "parking": "SIG4" },
                  "flightplan": {
                    "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 35000, "cruiseSpeed": 450,
                    "route": "", "remarks": "", "aircraftType": "B738"
                  },
                  "presetCommands": []
                }{{blocker}}
              ]
            }
            """;
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static int TickUntil(SimulationEngine engine, Func<bool> done, int maxSeconds)
    {
        for (int i = 1; i <= maxSeconds; i++)
        {
            engine.TickOneSecond();
            if (done())
            {
                return i;
            }
        }

        return -1;
    }
}

using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// A queued <see cref="CommandBlock"/> fires with the scripted flag of the dispatch that created it
/// (<see cref="DispatchContext.IsScenarioScripted"/>: a preset or an AI position, not the student) —
/// across a snapshot restore as well as live. <c>SimulationEngine.RehydrateRestoredQueueBlocks</c>
/// rebuilds every restored block's <c>ApplyAction</c> from a fresh context, and the flag the block
/// carried decides whether that rebuilt action counts as scripted: a preset queued behind a trigger
/// keeps firing as scripted, so it does not, for example, mark the speed assignment it carries as
/// controller-issued.
/// </summary>
public class QueuedBlockScriptedFlagRestoreTests
{
    private const string Callsign = "SWA100";
    private const string Fix = "SUNOL";

    /// <summary>An <c>AT</c> fix trigger with a trailing <c>WAIT</c>: the speed command is queued, not applied, at dispatch.</summary>
    private const string Command = $"AT {Fix} WAIT 5 SPD 250";

    private const int TickBudgetSeconds = 20;

    /// <summary>ZOA lists SQL_GND under NCT (118.025) and O90 (121.6), so the readback shows the issuing facility's frequency.</summary>
    private const string O90SqlGroundReadback = "San Carlos Ground on 121.6, so long.";

    public QueuedBlockScriptedFlagRestoreTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState AirborneAtFix()
    {
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(Fix)!.Value;
        return new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(280),
            TrueTrack = new TrueHeading(280),
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            Transponder = new AircraftTransponder
            {
                Code = 4521,
                AssignedCode = 4521,
                Mode = "C",
            },
            FlightPlan = new AircraftFlightPlan
            {
                Destination = "OAK",
                FlightRules = "IFR",
                HasFlightPlan = true,
            },
            Track = new AircraftTrack(),
        };
    }

    private static SimulationEngine NewEngine()
    {
        return new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "queued-block-scripted-flag",
                ScenarioName = "Queued block scripted flag",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };
    }

    /// <summary>A solo engine on the ZOA config with the student working <paramref name="student"/>, for the facility-hint cases.</summary>
    private static SimulationEngine NewZoaEngine(ArtccConfigRoot config, TrackOwner student)
    {
        SimulationEngine engine = NewEngine();
        engine.Scenario!.ArtccConfig = config;
        engine.Scenario.SoloTrainingMode = true;
        engine.Scenario.StudentPosition = student;
        engine.Scenario.StudentPositionType = "APP";
        return engine;
    }

    private static CompoundCommand Parse(string command)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        return parsed.Value!;
    }

    /// <summary>Queues <see cref="Command"/> on a fresh engine and hands back the block plus a snapshot of the queue.</summary>
    private static (CommandBlock Block, StateSnapshotDto Snapshot) DispatchQueuedSpeed(bool scripted)
    {
        AircraftState aircraft = AirborneAtFix();
        SimulationEngine engine = NewEngine();
        engine.World.AddAircraft(aircraft);

        CommandResult result = CommandDispatcher.DispatchCompound(
            Parse(Command),
            aircraft,
            engine.BuildDispatchContext(aircraft, scripted, isControllerAi: false, facilityHint: null)
        );
        Assert.True(result.Success, result.Message);

        // Precondition, so neither test can pass vacuously: the block is queued behind its WAIT and the
        // speed it carries has not been applied.
        CommandBlock block = Assert.Single(aircraft.Queue.Blocks);
        Assert.True(block.IsWaitBlock, "test setup: the dispatched block should carry the WAIT");
        Assert.False(aircraft.Targets.HasExplicitSpeedCommand, "test setup: the speed command should still be queued");

        return (block, engine.CaptureSnapshot());
    }

    /// <summary>Restores <paramref name="snapshot"/> into a second engine and ticks until the queued speed block fires.</summary>
    private static AircraftState RestoreAndFire(StateSnapshotDto snapshot)
    {
        SimulationEngine restored = NewEngine();
        restored.RestoreFromSnapshot(snapshot);

        AircraftState aircraft = Assert.IsType<AircraftState>(restored.FindAircraft(Callsign));
        TickUntilSpeedApplied(restored, aircraft);
        return aircraft;
    }

    /// <summary>Ticks an engine — live or restored — until the queued speed block fires.</summary>
    private static void TickUntilSpeedApplied(SimulationEngine engine, AircraftState aircraft)
    {
        for (int second = 0; (second < TickBudgetSeconds) && !aircraft.Targets.HasExplicitSpeedCommand; second++)
        {
            engine.TickOneSecond();
        }

        Assert.True(aircraft.Targets.HasExplicitSpeedCommand, $"the queued speed block never fired (waited {TickBudgetSeconds}s)");
    }

    /// <summary>The student's position is an NCT one, so the fallback hint resolves SQL_GND to NCT's 118.025 entry.</summary>
    private static TrackOwner NctStudent(ArtccConfigRoot config) => config.ResolvePosition(config.FindPositionByCallsign("OAK_GND", "NCT")!.Id)!;

    private static void DispatchAsO90(SimulationEngine engine, AircraftState aircraft, string command)
    {
        CommandResult result = CommandDispatcher.DispatchCompound(
            Parse(command),
            aircraft,
            engine.BuildDispatchContext(aircraft, isScenarioScripted: true, isControllerAi: false, facilityHint: "O90")
        );
        Assert.True(result.Success, result.Message);
    }

    /// <summary>
    /// Ticks <paramref name="engine"/> until the pilot's CT readback reaches the say channel, returning its terminal line: a
    /// solo tick drains <see cref="AircraftState.PendingPilotTransmissions"/> onto the frequency, which echoes it as SayPilot.
    /// </summary>
    private static string TickUntilContactReadback(SimulationEngine engine, string callsign)
    {
        var readbacks = new List<string>();
        engine.TerminalEntryEmitted += entry =>
        {
            if ((entry.Callsign == callsign) && (entry.Kind == "SayPilot") && entry.Message.Contains("San Carlos Ground", StringComparison.Ordinal))
            {
                readbacks.Add(entry.Message);
            }
        };

        for (int second = 0; (second < TickBudgetSeconds) && (readbacks.Count == 0); second++)
        {
            engine.TickOneSecond();
        }

        Assert.True(readbacks.Count > 0, $"the CT readback never reached the say channel (waited {TickBudgetSeconds}s)");
        return Assert.Single(readbacks);
    }

    /// <summary>
    /// A queued block that carries a CT resolves the callsign in the facility that created it (<c>O90</c>, not the student's
    /// <c>NCT</c>) after a snapshot restore, as it did live.
    /// </summary>
    [Fact]
    public void ScriptedQueuedContact_RestoredFromSnapshot_KeepsItsFacilityHint()
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        if (config is null)
        {
            return;
        }

        TrackOwner student = NctStudent(config);
        AircraftState aircraft = AirborneAtFix();
        SimulationEngine live = NewZoaEngine(config, student);
        live.World.AddAircraft(aircraft);

        DispatchAsO90(live, aircraft, $"AT {Fix} WAIT 5 CT SQL_GND");

        CommandBlock block = Assert.Single(aircraft.Queue.Blocks);
        Assert.True(block.IsWaitBlock, "test setup: the dispatched block should carry the WAIT");
        StateSnapshotDto snapshot = live.CaptureSnapshot();

        SimulationEngine restored = NewZoaEngine(config, student);
        restored.RestoreFromSnapshot(snapshot);
        Assert.IsType<AircraftState>(restored.FindAircraft(Callsign));

        Assert.Equal(O90SqlGroundReadback, TickUntilContactReadback(restored, Callsign));
    }

    /// <summary>A leading-WAIT deferral that carries a CT resolves the callsign in the facility that created it when it fires.</summary>
    [Fact]
    public void DeferredContact_Live_KeepsItsFacilityHint()
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        if (config is null)
        {
            return;
        }

        TrackOwner student = NctStudent(config);
        AircraftState aircraft = AirborneAtFix();
        SimulationEngine engine = NewZoaEngine(config, student);
        engine.World.AddAircraft(aircraft);

        DispatchAsO90(engine, aircraft, "WAIT 5 CT SQL_GND");

        DeferredDispatch deferral = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(deferral.RemainingSeconds > 0, "test setup: the WAIT should have deferred the CT");
        Assert.Empty(aircraft.Queue.Blocks);

        Assert.Equal(O90SqlGroundReadback, TickUntilContactReadback(engine, Callsign));
    }

    /// <summary>A ground position in the O90 facility, so an AI dispatch from it resolves SQL_GND to 121.6.</summary>
    private static AiPositionConfig O90Ground(ArtccConfigRoot config)
    {
        PositionConfig position = config.FindPositionByCallsign("SQL_GND", "O90")!;
        return new AiPositionConfig(
            ControlRole.Ground,
            config.ResolvePosition(position.Id)!,
            config.GetTcpForPosition(position.Id),
            position.Id,
            position.Callsign,
            position.RadioName,
            "O90",
            ["SQL"]
        );
    }

    /// <summary>
    /// An AI controller's mixed compound that gets a reaction delay fires under the facility of the position that issued it:
    /// its <c>CT</c> resolves SQL_GND to O90's 121.6, not the student NCT position's 118.025.
    /// </summary>
    [Fact]
    public void ReactionDelayedAiCompound_KeepsItsFacilityHint()
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        if (config is null)
        {
            return;
        }

        AircraftState aircraft = AirborneAtFix();
        SimulationEngine engine = NewZoaEngine(config, NctStudent(config));
        engine.Scenario!.CommandRunDelayMinSeconds = 5;
        engine.Scenario.CommandRunDelayMaxSeconds = 5;
        engine.World.AddAircraft(aircraft);

        CommandResult result = engine.DispatchAiCommand(O90Ground(config), Callsign, "FH 270 CT SQL_GND");
        Assert.True(result.Success, result.Message);

        DeferredDispatch deferral = Assert.Single(aircraft.DeferredDispatches);
        Assert.True(deferral.IsReactionDelay, "test setup: the mixed compound should get a reaction delay");
        Assert.Null(aircraft.Targets.AssignedMagneticHeading);

        Assert.Equal(O90SqlGroundReadback, TickUntilContactReadback(engine, Callsign));
    }

    [Fact]
    public void ScriptedQueuedSpeedBlock_RestoredFromSnapshot_StaysScripted()
    {
        (CommandBlock block, StateSnapshotDto snapshot) = DispatchQueuedSpeed(scripted: true);
        Assert.True(block.IsScenarioScripted, "test setup: a preset dispatch should have marked its queued block scripted");

        AircraftState restored = RestoreAndFire(snapshot);

        Assert.False(
            restored.Targets.SpeedCommandIsControllerIssued,
            "the scripted queued block fired as student-issued after the restore, so its speed command claimed controller ownership"
        );
    }

    [Fact]
    public void ControllerQueuedSpeedBlock_RestoredFromSnapshot_StaysControllerIssued()
    {
        (CommandBlock block, StateSnapshotDto snapshot) = DispatchQueuedSpeed(scripted: false);
        Assert.False(block.IsScenarioScripted, "test setup: a student dispatch should have left its queued block unscripted");

        AircraftState restored = RestoreAndFire(snapshot);

        Assert.True(
            restored.Targets.SpeedCommandIsControllerIssued,
            "the student's queued speed block lost its controller provenance across the restore"
        );
    }

    /// <summary>
    /// A scripted block whose lateral part the student's lateral instruction supersedes is dropped whole, its speed part
    /// included: nothing is split off, so the speed never fires, live or after a restore.
    /// </summary>
    [Fact]
    public void ScriptedBlockSupersededByStudentLateral_IsDroppedWhole()
    {
        AircraftState aircraft = AirborneAtFix();
        SimulationEngine live = NewEngine();
        live.World.AddAircraft(aircraft);

        string scripted = $"AT {Fix} FH 270 SPD 210";
        CommandResult queued = CommandDispatcher.DispatchCompound(
            Parse(scripted),
            aircraft,
            live.BuildDispatchContext(aircraft, true, isControllerAi: false, facilityHint: null)
        );
        Assert.True(queued.Success, queued.Message);
        CommandBlock original = Assert.Single(aircraft.Queue.Blocks);
        Assert.True(original.IsScenarioScripted, "test setup: the scripted dispatch should have marked its queued block scripted");

        CommandResult supersede = CommandDispatcher.DispatchCompound(
            Parse("FH 090"),
            aircraft,
            live.BuildDispatchContext(aircraft, false, isControllerAi: false, facilityHint: null)
        );
        Assert.True(supersede.Success, supersede.Message);

        Assert.DoesNotContain(aircraft.Queue.Blocks, b => b.TransmissionId == original.TransmissionId);
        Assert.DoesNotContain(aircraft.Queue.Blocks, b => b.Trigger is { Type: BlockTriggerType.ReachFix });
        for (int second = 0; second < TickBudgetSeconds; second++)
        {
            live.TickOneSecond();
        }

        Assert.False(aircraft.Targets.HasExplicitSpeedCommand, "the dropped block's SPD 210 fired");
        Assert.Null(aircraft.Targets.AssignedSpeed);
    }

    /// <summary>
    /// A snapshot written before the flags existed has no <c>IsScenarioScripted</c> or <c>FacilityHint</c> key at all, so the DTO
    /// must read them as false and null: the block restores as student-issued under the student position's facility.
    /// </summary>
    [Fact]
    public void CommandBlockDto_WithoutScriptedFlag_ReadsAsNotScripted()
    {
        const string OldSnapshotJson = """
            {
              "Commands": [],
              "IsApplied": false,
              "TriggerMet": false,
              "TriggerClosestApproach": 0,
              "TriggerMissed": false,
              "IsWaitBlock": false,
              "WaitRemainingSeconds": 0,
              "WaitRemainingDistanceNm": 0,
              "Description": "SPD 250",
              "NaturalDescription": "reduce to 250"
            }
            """;

        CommandBlockDto dto = Assert.IsType<CommandBlockDto>(
            JsonSerializer.Deserialize<CommandBlockDto>(OldSnapshotJson, RecordingJsonOptions.Default)
        );

        var block = CommandBlock.FromSnapshot(dto);

        Assert.False(block.IsScenarioScripted);
        Assert.Null(block.FacilityHint);
    }

    /// <summary>A block's facility hint survives ToSnapshot/FromSnapshot.</summary>
    [Fact]
    public void CommandBlock_FacilityHint_RoundTripsSnapshot()
    {
        var block = new CommandBlock { FacilityHint = "O90" };

        CommandBlockDto dto = block.ToSnapshot();

        Assert.Equal("O90", dto.FacilityHint);
        Assert.Equal("O90", CommandBlock.FromSnapshot(dto).FacilityHint);
    }
}

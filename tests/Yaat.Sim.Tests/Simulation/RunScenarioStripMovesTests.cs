using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1444 (YAAT-3735): the "Run scenario strip moves" session setting. Off, a scenario preset's STRIP / HSM move
/// between bays is skipped when it would apply, so the instructor pushes strips by hand; strip printing, annotations,
/// the non-strip half of a compound preset and typed strip moves still run.
/// </summary>
public class RunScenarioStripMovesTests
{
    private const string Callsign = "UAL859";
    private const string Checkmark = "\u2713";
    private const string SkipPrefix = "Scenario strip moves are off";
    private const string RecordingPath = "TestData/issue1439-s2-sfo-1-bare-bay-strip-recording.yaat-bug-report-bundle.zip";

    private static readonly string[] RecordingDepartures = ["UAL859", "DAL2154", "DAL819", "AAL2839", "AAL1766", "SWA7348"];

    /// <summary>An IFR departure filed at KSFO, parked on the field, as S2-SFO-1's departures are.</summary>
    private const string DepartureAtSfo = """
        {
          "id": "strip-departure-sfo",
          "name": "Strip departure at SFO",
          "artccId": "ZOA",
          "primaryAirportId": "SFO",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "UAL859",
              "aircraftType": "B77W",
              "transponderMode": "C",
              "startingConditions": {
                "type": "Coordinates",
                "coordinates": { "lat": 37.6160, "lon": -122.3860 },
                "altitude": 13,
                "heading": 280,
                "speed": 0
              },
              "flightplan": {
                "rules": "IFR",
                "departure": "KSFO",
                "destination": "RJAA",
                "cruiseAltitude": 35000,
                "cruiseSpeed": 480,
                "route": "",
                "remarks": "",
                "aircraftType": "B77W"
              },
              "presetCommands": [],
              "spawnDelay": 0,
              "airportId": "SFO",
              "difficulty": "Easy"
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RunScenarioStripMovesTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>The departure spawned with its strip printed into SFO's Ground bay, the setting as given.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft, string StripId)? Spawned(bool runScenarioStripMoves)
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(DepartureAtSfo, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TrackOwner.CreateStars("SFO_TWR", "SFO", 3, "O");
        scenario.StudentPositionType = "TWR";
        scenario.RunScenarioStripMoves = runScenarioStripMoves;
        engine.InitializeFromArtcc();
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        engine.AfterAircraftSpawned(aircraft);
        string stripId = Assert.Single(engine.Strips.Items.Values).Id;
        Assert.Equal(BayId("Ground"), engine.Strips.Items[stripId].BayId);
        return (engine, aircraft, stripId);
    }

    private string BayId(string bayName) =>
        _zoa!.GetAllAccessibleStripBays("SFO_TWR").Single(b => (b.Owner.Id == "SFO") && (b.Bay.Name == bayName)).Bay.Id;

    private static void Preset(SimulationEngine engine, AircraftState aircraft, string command, int timeOffset) =>
        engine.DispatchPresetCommands(
            new LoadedAircraft { State = aircraft, PresetCommands = [new PresetCommand { Command = command, TimeOffset = timeOffset }] }
        );

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static ActionOutcome Issue(SimulationEngine engine, string callsign, string command) =>
        engine.Actions.Issue(new ActionInput(callsign, command, "conn-1", "XX", Baked: null), new AttendanceActionHost());

    [Fact]
    public void SettingOn_ImmediatePresetStripMove_FilesTheStripIntoTheTargetBay()
    {
        if (Spawned(runScenarioStripMoves: true) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        Preset(engine, aircraft, "STRIP Local", timeOffset: 0);
        Tick(engine, 1);

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.Equal(BayId("Local"), engine.Strips.Items[stripId].BayId);
    }

    [Fact]
    public void SettingOff_ImmediatePresetStripMove_LeavesTheStripWhereItWas()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        Preset(engine, aircraft, "STRIP Local", timeOffset: 0);
        Tick(engine, 1);

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.Equal(BayId("Ground"), engine.Strips.Items[stripId].BayId);
    }

    [Fact]
    public void SettingOff_PresetStripMove_EmitsOneSystemTerminalLine()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, _))
        {
            return;
        }

        List<TerminalEntry> entries = [];
        engine.TerminalEntryEmitted += entries.Add;
        Preset(engine, aircraft, "STRIP Local", timeOffset: 0);
        Tick(engine, 1);

        TerminalEntry skip = Assert.Single(entries, e => e.Message.StartsWith(SkipPrefix, StringComparison.Ordinal));
        Assert.Equal("System", skip.Kind);
        Assert.Equal(Callsign, skip.Callsign);
        Assert.Equal($"Scenario strip moves are off: skipped STRIP Local for {Callsign}", skip.Message);
    }

    [Fact]
    public void SettingOn_PresetStripMove_EmitsNoSkipTerminalLine()
    {
        if (Spawned(runScenarioStripMoves: true) is not (var engine, var aircraft, _))
        {
            return;
        }

        List<TerminalEntry> entries = [];
        engine.TerminalEntryEmitted += entries.Add;
        Preset(engine, aircraft, "STRIP Local", timeOffset: 0);
        Tick(engine, 1);

        Assert.DoesNotContain(entries, e => e.Message.StartsWith(SkipPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void SettingOff_TimedPresetStripMove_IsSkipped()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        Preset(engine, aircraft, "STRIP Local", timeOffset: 2);
        Tick(engine, 5);

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.Equal(BayId("Ground"), engine.Strips.Items[stripId].BayId);
    }

    [Fact]
    public void SettingOff_CompoundPreset_StillAppliesTheNonStripCommand()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        Preset(engine, aircraft, "STRIP Local; SQ 4321", timeOffset: 0);
        Tick(engine, 1);

        Assert.Equal(4321u, aircraft.Transponder.Code);
        Assert.Equal(BayId("Ground"), engine.Strips.Items[stripId].BayId);
    }

    [Fact]
    public void SettingOff_PresetHalfStripMove_IsSkipped_ButAPresetAnnotationApplies()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        ActionOutcome created = Issue(engine, "", @"HSC SFO/Ground/1 a\b");
        Assert.True(created.Result.Success, created.Result.Message);
        string halfStripId = Assert.Single(engine.Strips.Items.Values, i => i.Id.StartsWith("HSTRIP_", StringComparison.Ordinal)).Id;

        Preset(engine, aircraft, $"HSM {halfStripId} Local/1", timeOffset: 0);
        Preset(engine, aircraft, $"ANNOTATE 10 {Checkmark}", timeOffset: 0);
        Tick(engine, 1);

        Assert.Equal(BayId("Ground"), engine.Strips.Items[halfStripId].BayId);
        Assert.Contains(Checkmark, engine.Strips.Items[stripId].FieldValues);
    }

    [Fact]
    public void SettingOff_TypedStripMove_StillMovesTheStrip()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, _, var stripId))
        {
            return;
        }

        ActionOutcome moved = Issue(engine, Callsign, "STRIP Local");

        Assert.True(moved.Result.Success, moved.Result.Message);
        Assert.Equal(BayId("Local"), engine.Strips.Items[stripId].BayId);
    }

    /// <summary>
    /// The skip is decided when the queued move would apply, so a toggle between a preset WAIT's queueing and its firing
    /// takes effect: turned off before it fires, the move is skipped; turned on before it fires, the move runs.
    /// </summary>
    [Theory]
    [InlineData(true, false, "Ground")]
    [InlineData(false, true, "Local")]
    public void SettingTurnedOffBeforeAQueuedPresetMoveFires_SkipsIt(bool whenQueued, bool whenFired, string expectedBay)
    {
        if (Spawned(runScenarioStripMoves: whenQueued) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        Preset(engine, aircraft, "WAIT 5 STRIP Local", timeOffset: 0);
        Tick(engine, 2);
        Assert.Equal(BayId("Ground"), engine.Strips.Items[stripId].BayId);

        // What SimControlService's setter and a replayed RecordedSettingChange both do: set the scenario's flag.
        engine.Scenario!.RunScenarioStripMoves = whenFired;
        Tick(engine, 4);

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.Equal(BayId(expectedBay), engine.Strips.Items[stripId].BayId);
    }

    [Fact]
    public void SettingOff_TypedDeferredStripMove_StillMoves()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, var aircraft, var stripId))
        {
            return;
        }

        ActionOutcome issued = Issue(engine, Callsign, "WAIT 1 STRIP Local");
        Assert.True(issued.Result.Success, issued.Result.Message);
        Tick(engine, 2);

        Assert.Empty(aircraft.PendingStripDispatches);
        Assert.Equal(BayId("Local"), engine.Strips.Items[stripId].BayId);
    }

    /// <summary>
    /// The recorded S2-SFO-1 session's departures each carry the preset <c>WAIT 30 STRIP Local</c>; with the setting
    /// recorded off at t=0, replaying past 0:30 leaves every one of their strips out of the Local bay.
    /// </summary>
    [Fact]
    public void RecordedSettingOffAtZero_SuppressesThePresetMovesOnReplay()
    {
        SessionRecording? recording = RecordingLoader.LoadFresh(RecordingPath);
        if ((recording is null) || (TestVnasData.NavigationDb is null))
        {
            return;
        }

        recording.Actions.Insert(0, new RecordedSettingChange(0, "RunScenarioStripMoves", "False"));
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("strip bay presets do not depend on the airport layout"),
            PushPlanStore.CreateShipped()
        );

        engine.Replay(recording, 0);
        for (int t = 1; t <= 40; t++)
        {
            engine.ReplayOneSecond();
        }

        Assert.False(engine.Scenario!.RunScenarioStripMoves);
        string localBayId = engine
            .Scenario!.ArtccConfig!.GetAllCommandTargetableStripBays(engine.Scenario.StudentPosition!.Callsign)
            .Single(b => (!b.IsExternal) && (b.Owner.Id == "SFO") && (b.Bay.Name == "Local"))
            .Bay.Id;
        foreach (string callsign in RecordingDepartures)
        {
            Assert.Empty(engine.FindAircraft(callsign)!.PendingStripDispatches);
            StripItemRecord? strip = engine.Strips.Items.Values.FirstOrDefault(i => i.AircraftId == callsign);
            Assert.True(strip is not null, $"{callsign}: no strip");
            Assert.NotEqual(localBayId, strip.BayId);
        }

        Assert.DoesNotContain(RecordingLoader.Load(RecordingPath)!.Actions, a => a is RecordedSettingChange { Setting: "RunScenarioStripMoves" });
    }

    [Fact]
    public void Snapshot_TakenWithTheSettingOff_RestoresOff()
    {
        if (Spawned(runScenarioStripMoves: false) is not (var engine, _, _))
        {
            return;
        }

        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        Assert.False(snapshot.Scenario.RunScenarioStripMoves);

        engine.Scenario!.RunScenarioStripMoves = true;
        engine.RestoreFromSnapshot(snapshot);

        Assert.False(engine.Scenario.RunScenarioStripMoves);
    }

    [Fact]
    public void ScenarioSnapshot_WithoutTheField_RestoresOn()
    {
        var state = new SimScenarioState
        {
            ScenarioId = "t",
            ScenarioName = "t",
            RngSeed = 0,
            OriginalScenarioJson = "{}",
            RunScenarioStripMoves = false,
        };
        JsonObject json = JsonSerializer.SerializeToNode(state.ToSnapshot())!.AsObject();
        Assert.True(json.Remove(nameof(ScenarioSnapshotDto.RunScenarioStripMoves)));

        ScenarioSnapshotDto restored = json.Deserialize<ScenarioSnapshotDto>()!;

        Assert.True(restored.RunScenarioStripMoves);
    }
}

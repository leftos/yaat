using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// A say again is held as a flag on the aircraft, never as a queued line, so a rewind restores what is owed and a replay
/// of the recording says the same lines at the same seconds as the live run.
/// </summary>
public sealed class SayAgainReplayTests(ITestOutputHelper output)
{
    private const string Callsign = "N152SP";
    private const string Second = "N738SP";

    [Theory]
    [InlineData("AGAIN", false)]
    [InlineData("AGAIN CS", true)]
    public void Again_RewindWithPendingRepeat_RepeatsAfterRestore(string command, bool callsignOnly)
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = SayAgainTests.NewEngine(soloTrainingMode: true);
        SayAgainTests.AddAirborne(engine, "N123AB");
        Assert.True(engine.SendCommand("N123AB", "FH 270").Success);
        PilotTransmission original = Assert.Single(
            engine.World.DrainReadyPilotTransmissions(10, rngSeed: 1, studentPosition: engine.Scenario?.StudentPosition)
        );
        Assert.True(engine.SendCommand("N123AB", command).Success);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        SimulationEngine restored = SayAgainTests.NewEngine(soloTrainingMode: true);
        restored.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState aircraft = restored.FindAircraft("N123AB")!;

        Assert.Equal(!callsignOnly, aircraft.PendingRepeat);
        Assert.Equal(callsignOnly, aircraft.PendingRepeatCallsignOnly);
        PilotTransmission repeat = Assert.Single(
            restored.World.DrainReadyPilotTransmissions(30, rngSeed: 1, studentPosition: restored.Scenario?.StudentPosition)
        );
        Assert.True(repeat.IsRepeat);
        Assert.Equal(callsignOnly ? "N123AB" : original.Text, repeat.Text);
        Assert.False(aircraft.PendingRepeat || aircraft.PendingRepeatCallsignOnly);
    }

    [Fact]
    public void Rewind_WithARepeatQueued_SpeaksItOnceAndKeepsTheLastTransmission()
    {
        TestVnasData.EnsureInitialized();
        const string Name = "N123AB";
        SimulationEngine engine = SayAgainTests.NewEngine(soloTrainingMode: true);
        AircraftState aircraft = SayAgainTests.AddAirborne(engine, Name);
        Assert.True(engine.SendCommand(Name, "FH 270").Success);
        PilotTransmission original = Assert.Single(
            engine.World.DrainReadyPilotTransmissions(10, rngSeed: 1, studentPosition: engine.Scenario?.StudentPosition)
        );
        Assert.Equal(original.Text, aircraft.LastPilotTransmission!.Text);
        AircraftLastPilotTransmission last = aircraft.LastPilotTransmission!;

        Assert.True(engine.SendCommand(Name, "AGAIN").Success);
        // The read-back holds the frequency until t=11, so the repeat materialises behind it and waits, unaired.
        Assert.Empty(engine.World.DrainReadyPilotTransmissions(10, rngSeed: 1, studentPosition: engine.Scenario?.StudentPosition));
        Assert.Equal(1, engine.World.DefaultFrequency.PendingCount);
        Assert.True(engine.World.DefaultFrequency.HasPendingFrom(Name));
        Assert.True(aircraft.PendingRepeat);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        SimulationEngine restored = SayAgainTests.NewEngine(soloTrainingMode: true);
        restored.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        AircraftState restoredAircraft = restored.FindAircraft(Name)!;
        var host = new SpineCapturingHost(restored.BareHost);
        for (int i = 0; i < 30; i++)
        {
            restored.RunSecond(host);
        }

        List<PilotTransmission> repeats = [.. host.PilotTransmissions.Where(t => (t.Callsign == Name) && (t.Text == last.Text))];
        Assert.Single(repeats);
        Assert.False(restoredAircraft.PendingRepeat);
        Assert.Equal(last.AtSeconds, restoredAircraft.LastPilotTransmission!.AtSeconds);
    }

    [Fact]
    public void Unaddressed_ReplaysToTheSameTarget()
    {
        TestVnasData.EnsureInitialized();
        SimulationEngine engine = SayAgainTests.NewEngine(soloTrainingMode: true);
        AircraftState first = SayAgainTests.AddAirborne(engine, "N123AB");
        AircraftState second = SayAgainTests.AddAirborne(engine, "N456CD");
        SayAgainUnaddressedTests.QueueProactive(second, "tower, november four five six charlie delta, eight miles east, inbound landing.");
        Assert.Single(engine.World.DrainReadyPilotTransmissions(10, rngSeed: 1, studentPosition: engine.Scenario?.StudentPosition));
        // The awaited call and the last to transmit are different aircraft, so a restore that lost the awaited call
        // would pick the other one.
        first.LastPilotTransmission = SayAgainUnaddressedTests.LastLine(first, "fly heading 270", atSeconds: 20);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);

        Assert.True(engine.SendCommand("", "AGAINU").Success);
        PilotTransmission live = Assert.Single(
            engine.World.DrainReadyPilotTransmissions(70, rngSeed: 1, studentPosition: engine.Scenario?.StudentPosition)
        );

        SimulationEngine restored = SayAgainTests.NewEngine(soloTrainingMode: true);
        restored.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        Assert.True(restored.SendCommand("", "AGAINU").Success);
        PilotTransmission replayed = Assert.Single(
            restored.World.DrainReadyPilotTransmissions(70, rngSeed: 1, studentPosition: restored.Scenario?.StudentPosition)
        );

        Assert.Equal("N456CD", live.Callsign);
        Assert.Equal(live.Callsign, replayed.Callsign);
        Assert.Equal(live.Text, replayed.Text);
        Assert.True(replayed.IsRepeat);
    }

    [Fact]
    public void PendingRepeatCallsignOnly_SurvivesASnapshotRoundTrip_AndIsOmittedWhenFalse()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            PendingRepeatCallsignOnly = true,
        };

        string json = JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = AircraftState.FromSnapshot(JsonSerializer.Deserialize<AircraftSnapshotDto>(json, RecordingJsonOptions.Default)!, null);

        Assert.True(restored.PendingRepeatCallsignOnly);
        Assert.False(restored.PendingRepeat);
        aircraft.PendingRepeatCallsignOnly = false;
        Assert.DoesNotContain(
            "PendingRepeatCallsignOnly",
            JsonSerializer.Serialize(aircraft.ToSnapshot(), RecordingJsonOptions.Default),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Again_ReplayOfTheRecording_ProducesTheSameTransmissions()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            output.WriteLine("OAK ground layout unavailable — skipping");
            return;
        }

        var live = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        live.LoadScenario(ScenarioJson, rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        live.Scenario!.SoloTrainingMode = true;
        List<string> liveLines = Collect(live);

        Tick(live, 2);
        Assert.True(live.SendCommand(Callsign, "SQ 4321").Success);
        Tick(live, 10);
        Assert.True(live.SendCommand(Callsign, "AGAIN").Success);
        Tick(live, 15);
        Assert.True(live.SendCommand(Callsign, "AGAIN CS").Success);
        Tick(live, 15);

        foreach (string line in liveLines)
        {
            output.WriteLine($"[live] {line}");
        }

        // The live run repeated its last line word for word (the parked pilot's own ready-to-taxi call, which followed
        // the squawk read-back), then said the callsign alone.
        Assert.Contains(liveLines, l => l.EndsWith(": squawk 4321", StringComparison.Ordinal));
        Assert.Contains(liveLines.Select(TextOf).GroupBy(t => t), g => g.Count() == 2);
        Assert.Contains(liveLines, l => l.EndsWith($" {Callsign}: {Callsign}", StringComparison.Ordinal));

        var recording = new SessionRecording
        {
            ScenarioJson = ScenarioJson,
            RngSeed = 42,
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            Actions = [.. live.Scenario.ActionLog],
            TotalElapsedSeconds = live.Scenario.ElapsedSeconds,
        };
        var replay = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        List<string> replayLines = Collect(replay);
        replay.ReplayWithScenarioOverride(recording, live.Scenario.ElapsedSeconds, scenario => scenario.SoloTrainingMode = true);

        Assert.Equal(liveLines, replayLines);
    }

    /// <summary>
    /// An unaddressed say again recorded in the action log repeats from the same pilot at the same second: replayed
    /// from the scenario at t=0, and on a hybrid run restored from a snapshot taken one second before the command.
    /// The last pilot to transmit is the one picked, with no pilot's call awaiting a controller response.
    /// </summary>
    [Fact]
    public void AgainUnaddressed_ReplayAndHybridReplay_RepeatTheSamePilotAtTheSameSecond()
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is null)
        {
            output.WriteLine("OAK ground layout unavailable — skipping");
            return;
        }

        var live = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        live.LoadScenario(ScenarioJsonTwoPilots, rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        live.Scenario!.SoloTrainingMode = true;
        List<string> liveLines = CollectAll(live);

        // Both parked pilots make their stand calls first, a pacing slot apart. Commanding each after them makes its
        // read-back the log's record of that pilot speaking, and clears the response gate its call left behind.
        Tick(live, 52);
        Assert.True(live.SendCommand(Callsign, "SQ 4321").Success);
        Tick(live, 10);
        Assert.True(live.SendCommand(Second, "SQ 4322").Success);
        Tick(live, 10);
        Assert.Null(live.World.DefaultFrequency.AwaitingControllerResponseTo);

        int snapshotSecond = (int)live.Scenario.ElapsedSeconds;
        string snapshotJson = JsonSerializer.Serialize(live.CaptureSnapshot(), RecordingJsonOptions.Default);

        Tick(live, 1);
        Assert.True(live.SendCommand("", "AGAINU").Success);
        Tick(live, 20);

        var recording = new SessionRecording
        {
            ScenarioJson = ScenarioJsonTwoPilots,
            RngSeed = 42,
            SessionStartUtc = MagneticDeclination.EvaluationDateUtc,
            Actions = [.. live.Scenario.ActionLog],
            TotalElapsedSeconds = live.Scenario.ElapsedSeconds,
        };
        foreach (RecordedCommand action in recording.Actions.OfType<RecordedCommand>())
        {
            output.WriteLine($"[action] t={action.ElapsedSeconds:F0} '{action.Callsign}' {action.Command}");
        }

        Assert.Contains(recording.Actions, action => action is RecordedCommand { Callsign: "", Command: "AGAINU" });

        var replay = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        List<string> replayLines = CollectAll(replay);
        replay.ReplayWithScenarioOverride(recording, recording.TotalElapsedSeconds, scenario => scenario.SoloTrainingMode = true);

        var hybrid = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        hybrid.LoadScenario(ScenarioJsonTwoPilots, rngSeed: 42, sessionStartUtc: MagneticDeclination.EvaluationDateUtc);
        hybrid.Scenario!.SoloTrainingMode = true;
        List<string> hybridLines = CollectAll(hybrid);
        hybrid.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(snapshotJson, RecordingJsonOptions.Default)!);
        hybrid.ReplayRange(snapshotSecond, (int)recording.TotalElapsedSeconds, recording.Actions);

        WriteLines("live", liveLines);
        WriteLines("replay", replayLines);
        WriteLines("hybrid", hybridLines);

        string liveRepeat = TheRepeat(liveLines);
        Assert.Equal(Second, CallsignOf(liveRepeat));
        Assert.Equal(liveRepeat, TheRepeat(replayLines));
        // Restored past the original line, the hybrid says only the repeat.
        Assert.Equal(liveRepeat, Assert.Single(hybridLines));
    }

    /// <summary>Every pilot line the terminal shows, whatever the callsign, as "second kind callsign: text".</summary>
    private static List<string> Collect(SimulationEngine engine)
    {
        var lines = new List<string>();
        engine.TerminalEntryEmitted += entry =>
        {
            if ((entry.Callsign == Callsign) && (entry.Kind is "SayPilot" or "SayReadback"))
            {
                lines.Add($"{engine.Scenario?.ElapsedSeconds:F0} {entry.Kind} {entry.Callsign}: {entry.Message}");
            }
        };
        return lines;
    }

    /// <summary>Every pilot line the terminal shows, whatever the callsign, as "second kind callsign: text".</summary>
    private static List<string> CollectAll(SimulationEngine engine)
    {
        var lines = new List<string>();
        engine.TerminalEntryEmitted += entry =>
        {
            if (entry.Kind is "SayPilot" or "SayReadback")
            {
                lines.Add($"{engine.Scenario?.ElapsedSeconds:F0} {entry.Kind} {entry.Callsign}: {entry.Message}");
            }
        };
        return lines;
    }

    /// <summary>A collected line without its second: "kind callsign: text".</summary>
    private static string TextOf(string line) => line[(line.IndexOf(' ') + 1)..];

    /// <summary>The one line a run says twice, whole: the say again's repeat, as "second kind callsign: text".</summary>
    private static string TheRepeat(List<string> lines) =>
        Assert.Single(lines.GroupBy(TextOf).Where(group => group.Count() == 2).Select(group => group.Last()));

    /// <summary>The callsign of a collected line: "second kind callsign: text" names it between the kind and the colon.</summary>
    private static string CallsignOf(string line)
    {
        string text = TextOf(line);
        return text[(text.IndexOf(' ') + 1)..text.IndexOf(':', StringComparison.Ordinal)];
    }

    private void WriteLines(string tag, List<string> lines)
    {
        foreach (string line in lines)
        {
            output.WriteLine($"[{tag}] {line}");
        }
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private const string ScenarioJson = """
        {
          "id": "say-again-replay",
          "name": "Say again replay",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR",
                "departure": "KOAK",
                "destination": "KSQL",
                "cruiseAltitude": 3500,
                "cruiseSpeed": 100,
                "route": "",
                "remarks": "",
                "aircraftType": "C172"
              },
              "presetCommands": []
            }
          ]
        }
        """;

    private const string ScenarioJsonTwoPilots = """
        {
          "id": "say-again-unaddressed-replay",
          "name": "Say again unaddressed replay",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "VFR",
                "departure": "KOAK",
                "destination": "KSQL",
                "cruiseAltitude": 3500,
                "cruiseSpeed": 100,
                "route": "",
                "remarks": "",
                "aircraftType": "C172"
              },
              "presetCommands": []
            },
            {
              "id": "a2",
              "aircraftId": "N738SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG2" },
              "flightplan": {
                "rules": "VFR",
                "departure": "KOAK",
                "destination": "KSQL",
                "cruiseAltitude": 3500,
                "cruiseSpeed": 100,
                "route": "",
                "remarks": "",
                "aircraftType": "C172"
              },
              "presetCommands": []
            }
          ]
        }
        """;
}

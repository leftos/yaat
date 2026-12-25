using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A replay of a session run with the controller AI tunes every pilot as the live run did: the brains never run in replay, but
/// the replay publishes the positions they staffed from the recording's controller-AI configuration, so a pilot's call to AI
/// Ground tunes it there, and the recorded AI contact then moves it to the tower.
/// </summary>
public class AiContactTuningReplayTests
{
    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AiContactTuningReplayTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ReplayOfAnAiAnsweredCallupAndAnAiContact_TunesThePilotEverySecondAsTheLiveRunDid()
    {
        if (_zoa is null || !File.Exists(ZoaSnapshotPath))
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        string scenarioJson = AiTestFixture.ParkedAtOak.Replace("\"parking\": \"SIG1\"", "\"parking\": \"29\"");
        SimulationEngine live = AiTestFixture.LoadWith(scenarioJson, _zoa, 7, [ground, tower], "30", p => new GroundBrain(p));
        SimScenarioState scenario = live.Scenario!;
        string groundId = AiConnectionId.Format(ground.PositionId);
        var liveTuning = new List<string>();
        int transferAt = -1;
        for (int t = 0; (t < 600) && ((transferAt < 0) || (t < transferAt + 10)); t++)
        {
            AiTestFixture.Tick(live, 1);
            liveTuning.Add(TuningOf(live));
            bool transferred = scenario
                .ActionLog.OfType<RecordedCommand>()
                .Any(a => (a.ConnectionId == groundId) && a.Command.StartsWith("CT ", StringComparison.Ordinal));
            if ((transferAt < 0) && transferred)
            {
                transferAt = t;
            }
        }

        Assert.True(transferAt >= 0, "AI Ground never transferred the departure to the tower");
        Assert.Contains("OAK_GND", liveTuning);
        Assert.Equal("OAK_TWR", liveTuning[^1]);

        var recording = new SessionRecording
        {
            Version = 2,
            ScenarioJson = scenarioJson,
            RngSeed = 7,
            SessionStartUtc = scenario.SessionStartUtc,
            ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
            ToweredAirportIds = scenario.ToweredAirports.Ids,
            Actions = [.. scenario.ActionLog],
            TotalElapsedSeconds = scenario.ElapsedSeconds,
            InitialControllerAi = scenario.ControllerAi!.ToSnapshot(),
        };

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(recording, 0);
        var replayTuning = new List<string>();
        for (int t = 0; t < liveTuning.Count; t++)
        {
            replay.ReplayOneSecond();
            replayTuning.Add(TuningOf(replay));
        }

        Assert.Equal(liveTuning, replayTuning);
    }

    private static string TuningOf(SimulationEngine engine) => engine.FindAircraft(AiTestFixture.Callsign)?.TunedPosition?.Callsign ?? "-";
}

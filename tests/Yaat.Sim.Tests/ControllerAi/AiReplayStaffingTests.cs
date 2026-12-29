using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Whom a run without brains publishes as AI-staffed: the configured positions nobody attended.</summary>
public class AiReplayStaffingTests
{
    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AiReplayStaffingTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Replay_LeavesOutAPosition_WhileThePersonOnTheTapeAttendsIt()
    {
        Assert.SkipWhen(_zoa is null || !File.Exists(ZoaSnapshotPath), "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        SimulationEngine live = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground, tower]);
        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(
            new SessionRecording
            {
                Version = 2,
                ScenarioJson = AiTestFixture.ParkedAtOak,
                RngSeed = 7,
                SessionStartUtc = live.Scenario!.SessionStartUtc,
                ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
                Actions =
                [
                    new RecordedAttendanceChange(5, [ground.PositionId]),
                    new RecordedAttendanceChange(8, []),
                    new RecordedAttendanceChange(10, [ground.PositionId]),
                    new RecordedAttendanceChange(10, []),
                ],
                TotalElapsedSeconds = 12,
                InitialControllerAi = live.Scenario.ControllerAi!.ToSnapshot(),
            },
            0
        );

        var staffed = new List<string>();
        for (int t = 1; t <= 12; t++)
        {
            replay.ReplayOneSecond();
            staffed.Add(StaffedCallsigns(replay));
        }

        const string both = "OAK_GND,OAK_TWR";
        const string tower1 = "OAK_TWR";
        Assert.Equal([both, both, both, both, tower1, tower1, tower1, both, both, both, both, both], staffed);
    }

    [Fact]
    public void RestoreFromSnapshot_PublishesTheUnattendedPositions_BeforeTheFirstSecond()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        SimulationEngine live = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground, tower]);
        AiTestFixture.Tick(live, 1);
        live.Actions.IssueDerived(new RecordedAttendanceChange(1, [ground.PositionId]));

        SimulationEngine restored = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, []);
        Assert.Empty(restored.Scenario!.AiStaffedPositions);
        restored.RestoreFromSnapshot(live.CaptureSnapshot());

        Assert.Equal("OAK_TWR", StaffedCallsigns(restored));
    }

    private static string StaffedCallsigns(SimulationEngine engine) =>
        string.Join(',', engine.Scenario!.AiStaffedPositions.Select(p => p.Callsign).Order(StringComparer.Ordinal));
}

using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3094: the issue-time verdict on a reaction-delayed command follows the immediate dispatch's routing, so a command an
/// immediate dispatch accepts without reaching its dry run — a landing clearance pre-issued behind a queued pattern entry with
/// no phases, a one-block <c>CROSS, CTO</c> at a runway crossing hold, a CAPP for the approach being flown — is accepted at
/// issue and deferred, not refused. Each restores a recorded state on the airport its archive bundles.
/// </summary>
public sealed class IssueTimeRoutingTests
{
    private const int Seed = 42;
    private const int FixedDelay = 5;
    private const string Complying = "Pilot complying in 5s";

    public IssueTimeRoutingTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void DelayedClandBehindQueuedErd_NoPhases_AcceptedAtIssueAndDeferred()
    {
        const string recordingPath = "TestData/8201087a0088.zip";
        const string callsign = "N805FM";
        using RecordingArchive? archive = RecordingLoader.OpenArchive(recordingPath);
        Assert.NotNull(archive);
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("a delayed CLAND pre-armed behind a queued pattern entry"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        TimedSnapshot? snapshot = archive.ReadSnapshotAt(2825);
        Assert.NotNull(snapshot);
        engine.RestoreFromSnapshot(snapshot.State);
        EnableDelay(engine);
        AircraftState ac = engine.FindAircraft(callsign)!;
        Assert.Null(ac.Phases);

        CommandResult cland = engine.SendCommand(callsign, "CLAND");

        Assert.True(cland.Success, cland.Message);
        Assert.Equal(Complying, cland.Message);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CLAND"));
        Tick(engine, FixedDelay + 1);
        Assert.Equal(ClearanceType.ClearedToLand, ac.Pattern.PendingLandingClearance?.Clearance);
        Assert.Contains(ac.Queue.Blocks, b => !b.IsApplied);
    }

    [Fact]
    public void DelayedCrossWithCto_AtCrossingHold_AcceptedAtIssue()
    {
        const string callsign = "N45912";
        SessionRecording? recording = RecordingLoader.Load("TestData/oak-hs-directional-hint-recording.zip");
        Assert.NotNull(recording);
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("a delayed CROSS, CTO at a runway crossing hold"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(recording, 1363);
        Assert.True(engine.SendCommand("N314WN", "DEL").Success);
        Assert.True(engine.SendCommand(callsign, "TAXI D J RWY 28L").Success);
        AircraftState ac = engine.FindAircraft(callsign)!;
        for (int second = 0; (second < 900) && !IsHeldAtCrossing(ac); second++)
        {
            engine.TickOneSecond();
        }

        Assert.True(IsHeldAtCrossing(ac));
        EnableDelay(engine);

        CommandResult cto = engine.SendCommand(callsign, "CROSS 28R, CTO 28L");

        Assert.True(cto.Success, cto.Message);
        Assert.Equal(Complying, cto.Message);
        Assert.Contains(ac.DeferredDispatches, d => d.IsReactionDelay);
    }

    [Fact]
    public void DelayedCapp_ForTheApproachBeingFlown_AcceptedAtIssue()
    {
        const string recordingPath = "TestData/yaat2298-fat-ptac-capp-recording.yaat-bug-report-bundle.zip";
        const string callsign = "N172YY";
        using RecordingArchive? archive = RecordingLoader.OpenArchive(recordingPath);
        Assert.NotNull(archive);
        TimedSnapshot? snapshot = archive.ReadSnapshotAt(725);
        Assert.NotNull(snapshot);
        var engine = new SimulationEngine(
            RecordingGroundData.VersionPinned(recordingPath, "the recorded KFAT approach is replayed on the airport as the archive bundles it"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        engine.RestoreFromSnapshot(snapshot.State);
        EnableDelay(engine);
        AircraftState ac = engine.FindAircraft(callsign)!;
        Assert.NotNull(ac.Phases?.ActiveApproach);

        CommandResult capp = engine.SendCommand(callsign, "CAPP");

        Assert.True(capp.Success, capp.Message);
        Assert.Equal(Complying, capp.Message);
        Assert.Contains(ac.DeferredDispatches, d => (d.IsReactionDelay) && (d.SourceText == "CAPP"));
    }

    private static bool IsHeldAtCrossing(AircraftState ac) =>
        ac.Phases?.CurrentPhase is HoldingShortPhase holding && (holding.HoldShort.Reason == HoldShortReason.RunwayCrossing);

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }

    private static void EnableDelay(SimulationEngine engine)
    {
        engine.Scenario!.CommandRunDelayMinSeconds = FixedDelay;
        engine.Scenario.CommandRunDelayMaxSeconds = FixedDelay;
        engine.World.ReactionDelayRng = new SerializableRandom(Seed);
    }
}

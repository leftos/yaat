using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Simulation.Tdls;

namespace Yaat.Sim.Tests.Simulation.Tdls;

/// <summary>
/// Issue 1469 (reporter's bundle, v0.22.1-beta): deleting an aircraft left its vTDLS item stuck in the list, and TDLSDUMP
/// on that orphan was refused. Restored at t=1450, SKW5564 still has its Pending PDC after the delete; at t=1784 JAL57
/// is gone from the world while its Pending item stands, and TDLSDUMP clears it.
/// </summary>
public sealed class Issue1469VtdlsDeleteTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1469-s1-sfo-2-vtdls-delete-recording.yaat-bug-report-bundle.zip";

    private static SimulationEngine RestoreAt(double seconds)
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive archive =
            RecordingLoader.OpenArchive(RecordingPath) ?? throw new InvalidOperationException($"{RecordingPath} is not present");
        TimedSnapshot snapshot = archive.ReadSnapshotAt(seconds) ?? throw new InvalidOperationException($"no snapshot at t={seconds}");
        var ground = RecordingGroundData.VersionPinned(RecordingPath, "restores mid-taxi SFO departures on the recorded graph");
        var engine = new SimulationEngine(ground, PushPlanStore.CreateShipped());
        SessionRecording recording = archive.ToBaseSessionRecording();
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(snapshot.State);
        engine.ArmReplay(recording.Actions);
        return engine;
    }

    private static IEnumerable<TdlsItemRecord> ItemsOf(SimulationEngine engine, string callsign) =>
        engine.Tdls.Items.Values.Where(i => string.Equals(i.AircraftId, callsign, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Del_OfSkw5564_RemovesItsPendingPdc()
    {
        SimulationEngine engine = RestoreAt(1450);
        Assert.Single(ItemsOf(engine, "SKW5564"));

        CommandResult result = engine.Actions.Issue(new ActionInput("SKW5564", "DEL", "conn-1", "XX", Baked: null)).Result;
        output.WriteLine($"DEL -> {result.Success} {result.Message}");

        Assert.True(result.Success, result.Message);
        Assert.Empty(ItemsOf(engine, "SKW5564"));
    }

    [Fact]
    public void Tdlsdump_OnAnItemWhoseAircraftIsGone_ClearsIt()
    {
        SimulationEngine engine = RestoreAt(1784);
        Assert.Null(engine.FindAircraft("JAL57"));
        Assert.Single(ItemsOf(engine, "JAL57"));

        CommandResult result = engine.Actions.Issue(new ActionInput("JAL57", "TDLSDUMP", "conn-1", "XX", Baked: null)).Result;
        output.WriteLine($"TDLSDUMP -> {result.Success} {result.Message}");

        Assert.True(result.Success, result.Message);
        Assert.Empty(ItemsOf(engine, "JAL57"));
    }
}

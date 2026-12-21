using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-4011: the S3-FAT-7 practical's runway presets name D86, an airport whose identifier is runway-shaped. Restored at
/// the start of the owner's bundle, <c>ARWY D86 13 31</c> sets D86's active runways instead of being refused as
/// "Not a runway: D86".
/// </summary>
public sealed class Yaat4011S3Fat7ArwyPresetTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/s3-fat-7-practical-recording.yaat-bug-report-bundle.zip";

    [Fact]
    public void ArwyAtD86_FromTheBundleStart_SetsD86sRunways()
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive archive =
            RecordingLoader.OpenArchive(RecordingPath) ?? throw new InvalidOperationException($"{RecordingPath} is not present");
        TimedSnapshot snapshot = archive.ReadSnapshotAt(0) ?? throw new InvalidOperationException("no snapshot at t=0");
        var groundData = RecordingGroundData.VersionPinned(RecordingPath, "the preset is sent on the session state as the archive recorded it");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        SessionRecording recording = archive.ToBaseSessionRecording();
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(snapshot.State);
        engine.ArmReplay(recording.Actions);

        CommandResult result = engine.Actions.Issue(new ActionInput("", "ARWY D86 13 31", "conn-1", "XX", Baked: null)).Result;
        output.WriteLine($"ARWY D86 13 31 -> success={result.Success} message={result.Message}");

        Assert.True(result.Success, result.Message);
        Assert.Equal(["13", "31"], engine.Scenario!.ActiveRunways.For("D86").Select(runway => runway.ToToken()));
    }
}

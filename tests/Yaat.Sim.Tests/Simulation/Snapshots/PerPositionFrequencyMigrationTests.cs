using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// A pre-V65 snapshot's single frequency migrates under the default frequency key and restores unchanged, proven on a
/// recorded solo session whose snapshots carry a live frequency.
/// </summary>
public sealed class PerPositionFrequencyMigrationTests
{
    private const string RecordingPath = "TestData/issue1381-everyone-wants-lower-recording.yaat-bug-report-bundle.zip";

    [Fact]
    public void Migrate_PreV65RecordedSnapshot_MovesItsFrequencyUnderTheDefaultKey_AndRestoresItUnchanged()
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        Assert.NotNull(archive);
        StateSnapshotDto snapshot = FirstSnapshotWithAFrequency(archive);
        Assert.True(snapshot.SchemaVersion < 65, $"the fixture snapshot is already at schema {snapshot.SchemaVersion}");
        string legacyState = JsonSerializer.Serialize(snapshot.LegacyFrequency, RecordingJsonOptions.Default);
        string legacyTransmissions = JsonSerializer.Serialize(snapshot.LegacyFrequencyTransmissions, RecordingJsonOptions.Default);

        var groundData = RecordingGroundData.VersionPinned(RecordingPath, "the recorded frequency is restored on the airport the archive bundles");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        engine.RestoreFromSnapshot(snapshot);

        FrequencySnapshotDto migrated = Assert.Single(snapshot.Frequencies!);
        Assert.Equal(SimulationWorld.DefaultFrequencyKey, migrated.Key);
        Assert.Null(snapshot.LegacyFrequency);
        Assert.Null(snapshot.LegacyFrequencyTransmissions);
        FrequencySnapshotDto recaptured = Assert.Single(engine.CaptureSnapshot().Frequencies!);
        Assert.Equal(SimulationWorld.DefaultFrequencyKey, recaptured.Key);
        Assert.Equal(legacyState, JsonSerializer.Serialize(recaptured.State, RecordingJsonOptions.Default));
        Assert.Equal(legacyTransmissions, JsonSerializer.Serialize(recaptured.Transmissions, RecordingJsonOptions.Default));
    }

    private static StateSnapshotDto FirstSnapshotWithAFrequency(RecordingArchive archive)
    {
        for (int index = 0; index < archive.Manifest.Snapshots.Count; index++)
        {
            StateSnapshotDto snapshot = archive.ReadSnapshot(index);
            if (snapshot.LegacyFrequency is { Pending.Count: > 0 } or { NextAvailableAtSeconds: > 0 })
            {
                return snapshot;
            }
        }

        throw new InvalidOperationException($"{RecordingPath} holds no snapshot with a frequency; the test cannot prove the migration");
    }
}

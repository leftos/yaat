using System.Text.Json;
using Xunit;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// Snapshot schema 59: <see cref="GroundNavigatorDto.ReacquireGateArmed"/> carries the establish-straight gate's decision. A
/// pre-V59 snapshot migrates with no data transformation and its navigators read the gate unarmed; a current one round-trips it.
/// </summary>
public class SnapshotSchema59Tests
{
    [Fact]
    public void V58Snapshot_MigratesToV59()
    {
        StateSnapshotDto legacy = Assert.IsType<StateSnapshotDto>(
            JsonSerializer.Deserialize<StateSnapshotDto>("{\"SchemaVersion\":58}", RecordingJsonOptions.Default)
        );

        SnapshotSchemaMigrator.Migrate(legacy);

        // The migration runs to the current schema, whichever it is; a later version's own test belongs in its own class.
        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, legacy.SchemaVersion);
    }

    [Fact]
    public void V58Navigator_WithoutTheField_ReadsTheGateUnarmed()
    {
        GroundNavigatorDto legacy = Assert.IsType<GroundNavigatorDto>(
            JsonSerializer.Deserialize<GroundNavigatorDto>("{\"TargetNodeId\":7,\"MaxSpeedKts\":20}", RecordingJsonOptions.Default)
        );

        Assert.False(legacy.ReacquireGateArmed);
    }

    [Fact]
    public void V59Navigator_ArmedGate_RoundTrips()
    {
        string json = JsonSerializer.Serialize(new GroundNavigatorDto { TargetNodeId = 7, ReacquireGateArmed = true }, RecordingJsonOptions.Default);

        GroundNavigatorDto restored = Assert.IsType<GroundNavigatorDto>(
            JsonSerializer.Deserialize<GroundNavigatorDto>(json, RecordingJsonOptions.Default)
        );

        Assert.True(restored.ReacquireGateArmed);
    }
}

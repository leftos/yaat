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
        string json = JsonSerializer.Serialize(
            new GroundNavigatorDto
            {
                TargetNodeId = 7,
                ReacquireGateArmed = true,
                Playback = PlaybackOwing(2.5),
            },
            RecordingJsonOptions.Default
        );

        GroundNavigatorDto restored = Assert.IsType<GroundNavigatorDto>(
            JsonSerializer.Deserialize<GroundNavigatorDto>(json, RecordingJsonOptions.Default)
        );

        Assert.True(restored.ReacquireGateArmed);
        Assert.Equal(2.5, restored.Playback?.ArcUnplayedFt);
    }

    /// <summary>A straight's playback owing <paramref name="unplayedFt"/> of travel a held pass did not play.</summary>
    private static GroundNavigatorPlaybackDto PlaybackOwing(double unplayedFt) =>
        new()
        {
            Primitive = new StraightPrimitiveDto
            {
                LengthFt = 100.0,
                ToNodeId = 7,
                FromLat = 37.6,
                FromLon = -122.4,
                ToLat = 37.601,
                ToLon = -122.4,
                BearingDeg = 0.0,
            },
            FromNodeId = 6,
            HasPendingSegmentPrimitive = false,
            ArcBearingFromCenterDeg = 0.0,
            ArcRemainingSweepDeg = 0.0,
            BezierT = 0.0,
            BezierTraveledFt = 0.0,
            BezierLeadInRemainingFt = 0.0,
            ArcEntryOffsetLatDeg = 0.0,
            ArcEntryOffsetLonDeg = 0.0,
            ArcEntryTravelledFt = 0.0,
            ArcEntryBlendFt = 0.0,
            ArcEntryPending = false,
            CumulativeTurnSinceAdvanceDeg = 0.0,
            AimedAtRouteNode = false,
            NodeAimSegmentIndex = 0,
            AimedPastThroughSegmentIndex = 0,
            EntryArcAimedAtNodeOffRealLeg = false,
            ArcUnplayedFt = unplayedFt,
        };
}

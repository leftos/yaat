using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// Snapshot schema 62: <see cref="PushbackPhaseDto.MovePathAnchor"/> and <see cref="PushbackPhaseDto.RunPathAnchor"/> carry
/// where each of a tug move's remaining-path caches last simulated, so a restore rebuilds the path a fresh run reuses. A
/// schema 61 snapshot migrates with both null (the restore simulates from the live pose, as before); a schema 62 snapshot
/// restores them and writes them back unchanged.
/// </summary>
public class SnapshotSchema62Tests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";

    [Fact]
    public void V61Snapshot_Migrates_WithTheAnchorsNull()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        StateSnapshotDto legacy = AsSchema61(JsonSerializer.Serialize(TowSnapshot(ground), RecordingJsonOptions.Default));

        SnapshotSchemaMigrator.Migrate(legacy);

        Assert.True(SnapshotSchemaMigrator.CurrentSchemaVersion >= 62, "the schema has not reached 62");
        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, legacy.SchemaVersion);
        PushbackPhaseDto[] moves = [.. TugMoveDtos(legacy)];
        Assert.NotEmpty(moves);
        Assert.All(
            moves,
            move =>
            {
                Assert.Null(move.MovePathAnchor);
                Assert.Null(move.RunPathAnchor);
            }
        );

        // Restored with no anchor, the tow simulates from its live pose on first use and ticks on.
        ground.Engine.RestoreFromSnapshot(legacy);
        ground.Engine.TickOneSecond();
        Assert.Contains(ground.Engine.World.GetSnapshot(), a => a.Callsign == Pusher);
    }

    /// <summary>
    /// A restored run anchor whose continuation the first call does not repeat by value is dropped: the restore simulates
    /// from the live pose, as the run that wrote the snapshot does when handed a continuation other than its cache's.
    /// </summary>
    [Fact]
    public void RestoredRunAnchor_ContinuationChangedByValue_SimulatesFromTheLivePose()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        StraightPush(ground);
        (AircraftState tow, PushbackPhase move) = Tow(ground);
        _ = move.RemainingPath(tow, [TugMove.Straight(PushbackLegKind.Push, 40.0)]);
        LatLon anchoredAt = tow.Position;
        ground.Engine.TickOneSecond();
        (tow, move) = Tow(ground);
        double movedFt = GeoMath.DistanceNm(anchoredAt, tow.Position) * GeoMath.FeetPerNm;
        RemainingPathAnchorDto anchor = Assert.IsType<RemainingPathAnchorDto>(Assert.IsType<PushbackPhaseDto>(move.ToSnapshot()).RunPathAnchor);
        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        string[] fresh = Describe(move.RemainingPath(tow, [TugMove.Straight(PushbackLegKind.Push, 60.0)]));

        ground.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        (tow, move) = Tow(ground);
        string[] restored = Describe(move.RemainingPath(tow, [TugMove.Straight(PushbackLegKind.Push, 60.0)]));

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"moved {movedFt:F3} ft since the anchor"));
        Assert.Equal(40.0, Assert.Single(anchor.Continuation).StraightDistanceFt);
        Assert.InRange(movedFt, 0.001, 2.0);
        Assert.Equal(fresh, restored);
    }

    /// <summary>
    /// The move-alone cache's anchor (an empty continuation) is taken up on the restore's first call: the restored path is
    /// the one the run that wrote the snapshot hands out from its kept simulation.
    /// </summary>
    [Fact]
    public void RestoredMoveAloneAnchor_IsTakenUp()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        StraightPush(ground);
        (AircraftState tow, PushbackPhase move) = Tow(ground);
        RemainingPathAnchorDto anchor = Assert.IsType<RemainingPathAnchorDto>(Assert.IsType<PushbackPhaseDto>(move.ToSnapshot()).MovePathAnchor);
        double anchorFt = GeoMath.DistanceNm(new LatLon(anchor.Latitude, anchor.Longitude), tow.Position) * GeoMath.FeetPerNm;
        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        string[] fresh = Describe(move.RemainingPath(tow, []));

        ground.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        (tow, move) = Tow(ground);
        string[] restored = Describe(move.RemainingPath(tow, []));

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"the anchor sits {anchorFt:F3} ft from the live pose"));
        Assert.Empty(anchor.Continuation);
        Assert.True(anchorFt > 0.0, "test setup: the anchor sits at the live pose, so taking it up changes nothing");
        Assert.Equal(fresh, restored);
    }

    /// <summary>
    /// A bare PUSH off SFO F7 (its usual type), a second in: one straight move with nothing queued behind it, so the passes
    /// keep only the move-alone cache and the run cache holds what a test puts in it.
    /// </summary>
    private static void StraightPush(SfoGround ground)
    {
        string type = RealStandTypes.MostCommon("KSFO", "F7") ?? throw new InvalidOperationException("no stand type for F7");
        SfoGroundHarness.SpawnParked(ground, Pusher, type, "F7").Ground.ParkingSpot = "F7";
        Assert.True(ground.Engine.SendCommand(Pusher, "PUSH").Success);
        ground.Engine.TickOneSecond();
        Assert.Empty(PushbackPhase.RunContinuation(Tow(ground).Tow));
    }

    /// <summary>
    /// A run anchor whose continuation is non-empty and repeated by value on the restore's first call is taken up: a PUSHP tow
    /// off C11 runs on into a queued move, and the restored run path is the one the run that wrote the snapshot hands out.
    /// </summary>
    [Fact]
    public void RestoredRunAnchor_SameContinuationByValue_IsTakenUp()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        TowSnapshot(ground);
        (AircraftState tow, PushbackPhase move) = Tow(ground);
        RemainingPathAnchorDto anchor = Assert.IsType<RemainingPathAnchorDto>(Assert.IsType<PushbackPhaseDto>(move.ToSnapshot()).RunPathAnchor);
        double anchorFt = GeoMath.DistanceNm(new LatLon(anchor.Latitude, anchor.Longitude), tow.Position) * GeoMath.FeetPerNm;
        string json = JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        string[] fresh = Describe(move.RemainingPath(tow, PushbackPhase.RunContinuation(tow)));

        ground.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);
        (tow, move) = Tow(ground);
        string[] restored = Describe(move.RemainingPath(tow, PushbackPhase.RunContinuation(tow)));

        Assert.NotEmpty(anchor.Continuation);
        Assert.True(anchorFt > 0.0, "test setup: the anchor sits at the live pose, so taking it up changes nothing");
        Assert.Equal(fresh, restored);
    }

    /// <summary>The tow and the tug move it is flying.</summary>
    private static (AircraftState Tow, PushbackPhase Move) Tow(SfoGround ground)
    {
        AircraftState tow = ground.Engine.World.GetSnapshot().Single(a => a.Callsign == Pusher);
        return (tow, Assert.IsType<PushbackPhase>(tow.Phases?.CurrentPhase));
    }

    /// <summary>A remaining path, one sample a line, at full precision.</summary>
    private static string[] Describe(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path) =>
        [
            .. path.Select(sample =>
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{sample.AlongFt:R} ft: {sample.Pose.Position.Lat:R},{sample.Pose.Position.Lon:R} nose {sample.Pose.NoseTrueDeg:R}"
                )
            ),
        ];

    [Fact]
    public void V62Snapshot_RoundTrip_KeepsTheAnchors()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        StateSnapshotDto captured = TowSnapshot(ground);
        string[] anchors = Anchors(captured);
        Assert.Contains(anchors, anchor => anchor != "null");

        string json = JsonSerializer.Serialize(captured, RecordingJsonOptions.Default);
        ground.Engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!);

        Assert.Equal(anchors, Anchors(ground.Engine.CaptureSnapshot()));
    }

    /// <summary>A PUSHP tow off SFO C11 a second in, and the snapshot captured then.</summary>
    private static StateSnapshotDto TowSnapshot(SfoGround ground)
    {
        SfoGroundHarness.SpawnParked(ground, Pusher, "B738", "C11");
        Assert.True(ground.Engine.SendCommand(Pusher, "PUSHP A G N").Success);
        ground.Engine.TickOneSecond();
        return ground.Engine.CaptureSnapshot();
    }

    /// <summary>Each tug move's two anchors as JSON, in phase order ("null" where a cache holds none).</summary>
    private static string[] Anchors(StateSnapshotDto snapshot) =>
        [
            .. TugMoveDtos(snapshot)
                .SelectMany(move => new object?[] { move.MovePathAnchor, move.RunPathAnchor })
                .Select(anchor => JsonSerializer.Serialize(anchor, RecordingJsonOptions.Default)),
        ];

    private static IEnumerable<PushbackPhaseDto> TugMoveDtos(StateSnapshotDto snapshot) =>
        snapshot.Aircraft.SelectMany(ac => ac.Phases?.Phases ?? []).OfType<PushbackPhaseDto>();

    /// <summary>The snapshot rewritten to schema 61: no tug move carries an anchor.</summary>
    private static StateSnapshotDto AsSchema61(string json)
    {
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        root["SchemaVersion"] = 61;
        foreach (
            JsonObject move in root["Aircraft"]!
                .AsArray()
                .Select(ac => ac!["Phases"]?["Phases"]?.AsArray())
                .OfType<JsonArray>()
                .SelectMany(phases => phases)
                .OfType<JsonObject>()
                .Where(phase => phase.ContainsKey("PlannedEndLatitude"))
        )
        {
            move.Remove("MovePathAnchor");
            move.Remove("RunPathAnchor");
        }

        return JsonSerializer.Deserialize<StateSnapshotDto>(root.ToJsonString(), RecordingJsonOptions.Default)!;
    }
}

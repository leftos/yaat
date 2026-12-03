using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// Snapshot schema 57: <c>PushbackPhaseDto.KeepsItsPlan</c> became <see cref="PushbackPhaseDto.KeptPlan"/>, the kind of tow
/// that keeps its plan. A pre-V57 move that kept its plan migrates to <see cref="PushPlanKind.FreePose"/> when its own
/// <see cref="PushbackPhaseDto.AmendmentGoalKind"/> names a free pose, else to <see cref="PushPlanKind.Forced"/>; one that
/// did not migrates to <see cref="PushPlanKind.None"/>. The legacy field is dropped from a rewritten snapshot.
/// </summary>
public class SnapshotSchema57Tests(ITestOutputHelper output)
{
    private const string Pusher = "UAL1";

    [Theory]
    [InlineData(true, false, PushPlanKind.Forced)]
    [InlineData(true, true, PushPlanKind.FreePose)]
    [InlineData(false, false, PushPlanKind.None)]
    [InlineData(false, true, PushPlanKind.None)]
    public void V56Snapshot_KeepsItsPlan_MigratesToItsKind(bool keepsItsPlan, bool freePoseAmendment, PushPlanKind expected)
    {
        if (TowSnapshotJson() is not { } json)
        {
            return;
        }

        StateSnapshotDto legacy = AsSchema56(json, keepsItsPlan, freePoseAmendment);

        SnapshotSchemaMigrator.Migrate(legacy);

        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, legacy.SchemaVersion);
        PushbackPhaseDto[] moves = [.. legacy.Aircraft.SelectMany(ac => ac.Phases?.Phases ?? []).OfType<PushbackPhaseDto>()];
        Assert.NotEmpty(moves);
        Assert.All(moves, move => Assert.Equal(expected, move.KeptPlan));
    }

    [Fact]
    public void V56Snapshot_Rewritten_DropsTheLegacyFlag()
    {
        if (TowSnapshotJson() is not { } json)
        {
            return;
        }

        StateSnapshotDto legacy = AsSchema56(json, keepsItsPlan: true, freePoseAmendment: false);

        SnapshotSchemaMigrator.Migrate(legacy);

        string rewritten = JsonSerializer.Serialize(legacy, RecordingJsonOptions.Default);
        Assert.DoesNotContain("\"KeepsItsPlan\"", rewritten, StringComparison.Ordinal);
        Assert.Contains("\"KeptPlan\"", rewritten, StringComparison.Ordinal);
    }

    /// <summary>A snapshot of a PUSHP tow off SFO C11 a few seconds in, as recording JSON; null without the SFO layout.</summary>
    private string? TowSnapshotJson()
    {
        if (SfoGroundHarness.Build(output, autoCrossMode: AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnParked(ground, Pusher, "B738", "C11");
        Assert.True(ground.Engine.SendCommand(Pusher, "PUSHP A G N").Success);
        ground.Engine.TickOneSecond();
        return JsonSerializer.Serialize(ground.Engine.CaptureSnapshot(), RecordingJsonOptions.Default);
    }

    /// <summary>
    /// The snapshot rewritten to schema 56: every tug move carries the legacy <c>KeepsItsPlan</c> flag in place of its kind,
    /// and, when <paramref name="freePoseAmendment"/>, an amendment goal kind naming a free pose.
    /// </summary>
    private static StateSnapshotDto AsSchema56(string json, bool keepsItsPlan, bool freePoseAmendment)
    {
        JsonObject root = JsonNode.Parse(json)!.AsObject();
        root["SchemaVersion"] = 56;
        int moves = 0;
        foreach (JsonObject move in TugMoves(root))
        {
            move.Remove("KeptPlan");
            move["KeepsItsPlan"] = keepsItsPlan;
            if (freePoseAmendment)
            {
                move["AmendmentGoalKind"] = JsonSerializer.SerializeToNode(TugGoalKind.FreePose, RecordingJsonOptions.Default);
            }

            moves++;
        }

        Assert.True(moves > 0, "the snapshot holds no tug move");
        return JsonSerializer.Deserialize<StateSnapshotDto>(root.ToJsonString(), RecordingJsonOptions.Default)!;
    }

    private static IEnumerable<JsonObject> TugMoves(JsonObject root) =>
        root["Aircraft"]!
            .AsArray()
            .Select(ac => ac!["Phases"]?["Phases"]?.AsArray())
            .OfType<JsonArray>()
            .SelectMany(phases => phases)
            .OfType<JsonObject>()
            .Where(phase => phase.ContainsKey("PlannedEndLatitude"));
}

using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Situation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Snapshots;

/// <summary>
/// Snapshot schema 48: AircraftSnapshotDto.HasLeftStudentFrequency became <see cref="AircraftSnapshotDto.TunedPosition"/>. A
/// pre-V48 aircraft that had left the student's frequency restores tuned to <see cref="TrackOwner.Elsewhere"/> (the target
/// was never recorded); one that had not restores with no tuned position.
/// </summary>
public class SnapshotSchema48Tests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public SnapshotSchema48Tests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine Engine()
    {
        if (_zoa is null)
        {
            Assert.Skip("The ZOA ARTCC config is not available");
        }

        return AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
    }

    /// <summary>The engine's snapshot rewritten to schema 47, its aircraft carrying the legacy flag as <paramref name="left"/>.</summary>
    private static StateSnapshotDto AsSchema47(SimulationEngine engine, bool left)
    {
        JsonObject root = JsonNode.Parse(JsonSerializer.Serialize(engine.CaptureSnapshot()))!.AsObject();
        root["SchemaVersion"] = 47;
        foreach (JsonNode? aircraft in root["Aircraft"]!.AsArray())
        {
            JsonObject ac = aircraft!.AsObject();
            ac.Remove("TunedPosition");
            ac["HasLeftStudentFrequency"] = left;
        }

        return JsonSerializer.Deserialize<StateSnapshotDto>(root.ToJsonString())!;
    }

    [Fact]
    public void V47Snapshot_LeftTheStudentsFrequency_RestoresTunedElsewhere()
    {
        SimulationEngine engine = Engine();

        engine.RestoreFromSnapshot(AsSchema47(engine, left: true));

        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Equal(TrackOwner.Elsewhere, aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(null));
    }

    [Fact]
    public void V47Snapshot_Rewritten_DropsTheLegacyFlag()
    {
        SimulationEngine engine = Engine();
        StateSnapshotDto legacy = AsSchema47(engine, left: true);

        SnapshotSchemaMigrator.Migrate(legacy);

        JsonObject rewritten = JsonNode.Parse(JsonSerializer.Serialize(legacy))!.AsObject();
        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, (int)rewritten["SchemaVersion"]!);
        Assert.All(rewritten["Aircraft"]!.AsArray(), ac => Assert.False(ac!.AsObject().ContainsKey("HasLeftStudentFrequency")));
        Assert.All(rewritten["Aircraft"]!.AsArray(), ac => Assert.True(ac!.AsObject().ContainsKey("TunedPosition")));
    }

    [Fact]
    public void V47Snapshot_StillOnTheStudentsFrequency_RestoresUntuned()
    {
        SimulationEngine engine = Engine();

        engine.RestoreFromSnapshot(AsSchema47(engine, left: false));

        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(null));
    }

    [Fact]
    public void TunedPosition_SurvivesASnapshotRoundTrip()
    {
        SimulationEngine engine = Engine();
        ArtccConfigRoot zoa = _zoa!;
        TrackOwner tower = zoa.ResolvePosition(zoa.FindPositionByCallsign("OAK_TWR", null)!.Id)!;
        engine.FindAircraft(AiTestFixture.Callsign)!.TunedPosition = tower;
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        Assert.Equal(tower, engine.FindAircraft(AiTestFixture.Callsign)!.TunedPosition);
    }

    [Fact]
    public void AirborneCheckInHeldWarned_SurvivesASnapshotRoundTrip()
    {
        SimulationEngine engine = Engine();
        engine.FindAircraft(AiTestFixture.Callsign)!.AirborneCheckInHeldWarned = true;
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        Assert.True(engine.FindAircraft(AiTestFixture.Callsign)!.AirborneCheckInHeldWarned);
    }

    [Fact]
    public void TunedByAiTransfer_SurvivesASnapshotRoundTrip_AndIsOmittedWhenUnset()
    {
        SimulationEngine engine = Engine();
        ArtccConfigRoot zoa = _zoa!;
        Assert.DoesNotContain("TunedByAiTransfer", JsonSerializer.Serialize(engine.CaptureSnapshot()), StringComparison.Ordinal);
        TrackOwner approach = zoa.ResolvePosition(zoa.FindPositionByCallsign("NCT_APP", null)!.Id)!;
        engine.FindAircraft(AiTestFixture.Callsign)!.TuneByAiTransfer(approach);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        AircraftState restored = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.True(restored.TunedByAiTransfer);
        Assert.Equal(approach, restored.TunedPosition);

        // The next retune ends the recorded move.
        restored.TunedPosition = null;
        Assert.False(restored.TunedByAiTransfer);
    }

    [Fact]
    public void RunwayOperationCount_SurvivesASnapshotRoundTrip_AndIsOmittedWhenZero()
    {
        SimulationEngine engine = Engine();
        Assert.Equal(0, engine.FindAircraft(AiTestFixture.Callsign)!.RunwayOperationCount);
        Assert.DoesNotContain("RunwayOperationCount", JsonSerializer.Serialize(engine.CaptureSnapshot()), StringComparison.Ordinal);
        engine.FindAircraft(AiTestFixture.Callsign)!.RunwayOperationCount = 3;
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        Assert.Contains("RunwayOperationCount", json, StringComparison.Ordinal);

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        Assert.Equal(3, engine.FindAircraft(AiTestFixture.Callsign)!.RunwayOperationCount);
    }

    [Fact]
    public void TowerPlan_SurvivesASnapshotRoundTrip_AndIsOmittedWhenNull()
    {
        SimulationEngine engine = Engine();
        Assert.Null(engine.FindAircraft(AiTestFixture.Callsign)!.TowerPlan);
        Assert.DoesNotContain("TowerPlan", JsonSerializer.Serialize(engine.CaptureSnapshot()), StringComparison.Ordinal);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        engine.FindAircraft(AiTestFixture.Callsign)!.TowerPlan = new TowerPlan(AfterRunway.Keep, TransferAt.ExitHeading, runway, 2, true);
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());
        Assert.Contains("TowerPlan", json, StringComparison.Ordinal);

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        TowerPlan? restored = engine.FindAircraft(AiTestFixture.Callsign)!.TowerPlan;
        Assert.NotNull(restored);
        Assert.Equal(AfterRunway.Keep, restored.AfterRunway);
        Assert.Equal(TransferAt.ExitHeading, restored.TransferAt);
        Assert.Equal("30", restored.Runway.Designator);
        Assert.True(NavigationDatabase.AirportIdsMatch("OAK", restored.Runway.AirportId), restored.Runway.AirportId);
        Assert.Equal(2, restored.OperationCount);
        Assert.True(restored.Immediate);
    }

    [Theory]
    [InlineData("AfterRunway")]
    [InlineData("TransferAt")]
    public void TowerPlan_WithAnUndefinedEnumValue_IsRejectedOnRestore(string field)
    {
        SimulationEngine engine = Engine();
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "30") ?? throw new InvalidOperationException("OAK 30 not in navdata");
        aircraft.TowerPlan = new TowerPlan(AfterRunway.Transfer, TransferAt.RunwayEndHalfMile, runway, 0, false);
        JsonObject dto = JsonNode.Parse(JsonSerializer.Serialize(aircraft.ToSnapshot()))!.AsObject();
        dto["TowerPlan"]![field] = 9;

        AircraftSnapshotDto corrupt = JsonSerializer.Deserialize<AircraftSnapshotDto>(dto.ToJsonString())!;

        InvalidDataException rejected = Assert.Throws<InvalidDataException>(() => AircraftState.FromSnapshot(corrupt, null));
        Assert.Contains(field, rejected.Message, StringComparison.Ordinal);
    }
}

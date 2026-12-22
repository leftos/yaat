using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Phases.Ground;

/// <summary>
/// Snapshot schema 64 (YAAT-4083): a tug move restored part-way through a grid step, or with the previous move's grid hand-off
/// still pending, writes the same snapshot again and flies on exactly as the move it was taken from; a schema 63 snapshot,
/// which has neither the grid step, the travel nor the hand-off, migrates unchanged and its move begins a grid step on its
/// next tick.
/// </summary>
public class PushbackPhaseSnapshotTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL462";
    private const string Stand = "D4";
    private const string Spot = "5A";
    private const string FallbackType = "B737";
    private const int BudgetSeconds = 600;

    /// <summary>How many sub-ticks both copies are flown on after the capture.</summary>
    private const int TrailSubTicks = 80;

    /// <summary>How close to its end a continuing move is captured for the hand-off case, feet.</summary>
    private const double NearTheEndFt = 3.0;

    /// <summary>How far past the previous move's end the written hand-off carries, feet.</summary>
    private const double HandOffCarryFt = 0.5;

    private static readonly string[] V64Fields = ["ProgressTravelTrueDeg", "ProgressGridStep", "HandOff"];

    [Fact]
    public void PartWayThroughAGridStep_RoundTrips_AndFliesOnAsTheOriginal() => AssertRoundTrip(IsPartWayThroughAGridStep);

    /// <summary>
    /// Between two sub-ticks a hand-off is pending only while a boundary hold keeps the next move from starting: the move that
    /// runs on into it sets it and the next move's start takes it up within one tick. So the hand-off is written into the next
    /// move's snapshot as the continuing move nears its end, and that list, restored, writes the same snapshot again and flies
    /// on as the list it was restored from.
    /// </summary>
    [Fact]
    public void WithAPendingHandOff_RoundTrips_AndFliesOnAsTheOriginal()
    {
        if (FlyOriginal(IsNearTheEndOfAContinuingMove) is not { } original)
        {
            return;
        }

        string withHandOff = WithHandOffOnTheNextMove(original.PhasesJson, original.Layout);
        var restored = PhaseList.FromSnapshot(Read<PhaseListDto>(withHandOff), original.Layout);
        Assert.True(restored.Phases.OfType<PushbackPhase>().Any(p => ((PushbackPhaseDto)p.ToSnapshot()).HandOff is not null), "no hand-off restored");
        string again = JsonSerializer.Serialize(restored.ToSnapshot(), RecordingJsonOptions.Default);
        Assert.Equal(withHandOff, again);
        List<LatLon> fromWritten = FlyRestored(original, (_, layout) => PhaseList.FromSnapshot(Read<PhaseListDto>(withHandOff), layout), null);
        List<LatLon> fromRewritten = FlyRestored(original, (_, layout) => PhaseList.FromSnapshot(Read<PhaseListDto>(again), layout), null);
        Assert.Equal(fromWritten, fromRewritten);
    }

    [Fact]
    public void V63Snapshot_RestoresWithNoGridStep_AndBeginsOneOnItsNextTick()
    {
        if (FlyOriginal(IsPartWayThroughAGridStep) is not { } original)
        {
            return;
        }

        List<TugGridStepDto?> steps = [];
        FlyRestored(original, (_, layout) => MigratedFromV63(original.AircraftJson, layout), a => steps.Add(CurrentMove(a)?.ProgressGridStep));
        Assert.Null(steps[0]);
        Assert.NotNull(steps[1]);
    }

    private void AssertRoundTrip(Func<AircraftState, bool> capture)
    {
        if (FlyOriginal(capture) is not { } original)
        {
            return;
        }

        var restored = PhaseList.FromSnapshot(Read<PhaseListDto>(original.PhasesJson), original.Layout);
        Assert.Equal(original.PhasesJson, JsonSerializer.Serialize(restored.ToSnapshot(), RecordingJsonOptions.Default));
        List<LatLon> trail = FlyRestored(original, (_, layout) => PhaseList.FromSnapshot(Read<PhaseListDto>(original.PhasesJson), layout), null);
        Assert.Equal(original.Trail, trail);
    }

    private static bool IsPartWayThroughAGridStep(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is PushbackPhase { Status: PhaseStatus.Active })
        && (CurrentMove(aircraft)?.ProgressGridStep is { } step)
        && (step.DoneFt > 0.0)
        && (step.DoneFt < step.LengthFt);

    /// <summary>The current move runs on into the next and has under <see cref="NearTheEndFt"/> of itself left.</summary>
    private static bool IsNearTheEndOfAContinuingMove(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is PushbackPhase { Status: PhaseStatus.Active, ContinuesIntoNextMove: true } phase)
        && (phase.RemainingPath(aircraft, [])[^1].AlongFt < NearTheEndFt);

    /// <summary>
    /// The phase list snapshot with a hand-off on the move after the current one: from the current move's planned end, on the
    /// nose the current move's snapshot records, carrying <see cref="HandOffCarryFt"/>.
    /// </summary>
    private static string WithHandOffOnTheNextMove(string phasesJson, AirportGroundLayout layout)
    {
        var phases = PhaseList.FromSnapshot(Read<PhaseListDto>(phasesJson), layout);
        PushbackPhase current = Assert.IsType<PushbackPhase>(phases.CurrentPhase);
        PushbackPhaseDto currentDto = Assert.IsType<PushbackPhaseDto>(current.ToSnapshot());
        var handOff = new TugHandOffDto
        {
            Latitude = current.PlannedEnd.Lat,
            Longitude = current.PlannedEnd.Lon,
            NoseTrueDeg = currentDto.ProgressStartTravelTrueDeg,
            CarryFt = HandOffCarryFt,
        };
        JsonNode list = JsonNode.Parse(phasesJson) ?? throw new InvalidOperationException("empty phase list snapshot");
        JsonArray entries = list.AsObject().First(p => p.Value is JsonArray).Value!.AsArray();
        JsonObject next = entries[phases.CurrentIndex + 1]!.AsObject();
        next[NextKey(next, "HandOff")] = JsonSerializer.SerializeToNode(handOff, RecordingJsonOptions.Default);
        // Written back through the DTO, so the hand-off sits where the snapshot writes it.
        return JsonSerializer.Serialize(Read<PhaseListDto>(list.ToJsonString(RecordingJsonOptions.Default)), RecordingJsonOptions.Default);
    }

    /// <summary>The key the snapshot writes <paramref name="property"/> under: the casing its neighbours use.</summary>
    private static string NextKey(JsonObject entry, string property) =>
        entry.Any(p => p.Key == "TimeSinceLastLog") ? property : char.ToLowerInvariant(property[0]) + property[1..];

    private static PushbackPhaseDto? CurrentMove(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is PushbackPhase phase ? (PushbackPhaseDto)phase.ToSnapshot() : null;

    /// <summary>
    /// The pull flown until <paramref name="capture"/> first holds after a sub-tick, captured there, then on for the trail;
    /// null without navdata.
    /// </summary>
    private Flight? FlyOriginal(Func<AircraftState, bool> capture)
    {
        if (Stage() is not var (ground, aircraft))
        {
            return null;
        }

        int sub = 0;
        int? capturedAt = null;
        string phasesJson = string.Empty;
        string aircraftJson = string.Empty;
        List<LatLon> trail = [];
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Callsign,
            _ => (capturedAt is { } at) && (sub >= at + TrailSubTicks),
            BudgetSeconds,
            a =>
            {
                sub++;
                if (capturedAt is not null)
                {
                    trail.Add(a.Position);
                }
                else if (capture(a))
                {
                    capturedAt = sub;
                    phasesJson = JsonSerializer.Serialize(a.Phases!.ToSnapshot(), RecordingJsonOptions.Default);
                    aircraftJson = JsonSerializer.Serialize(a.ToSnapshot(), RecordingJsonOptions.Default);
                }
            }
        );
        Assert.True(capturedAt is not null, $"{Callsign}'s tow never reached the state to capture within {BudgetSeconds} s");
        output.WriteLine($"captured after sub-tick {capturedAt}: {phasesJson}");
        return new Flight(ground.Layout, capturedAt.Value, phasesJson, aircraftJson, trail);
    }

    /// <summary>
    /// The same pull flown again to the original's capture, its phases replaced there by <paramref name="restore"/>'s, then on
    /// for the trail, with <paramref name="afterRestore"/> shown the aircraft at the capture and after every sub-tick since.
    /// </summary>
    private List<LatLon> FlyRestored(
        Flight original,
        Func<AircraftState, AirportGroundLayout, PhaseList> restore,
        Action<AircraftState>? afterRestore
    )
    {
        (SfoGround ground, AircraftState _) = Stage() ?? throw new InvalidOperationException("navdata went away between the runs");
        int sub = 0;
        List<LatLon> trail = [];
        SubTickDriver.TickSubTicksUntil(
            ground.Engine,
            Callsign,
            _ => sub >= original.CapturedAt + TrailSubTicks,
            BudgetSeconds,
            a =>
            {
                sub++;
                if (sub > original.CapturedAt)
                {
                    trail.Add(a.Position);
                }
                else if (sub == original.CapturedAt)
                {
                    a.Phases = restore(a, ground.Layout);
                }

                if (sub >= original.CapturedAt)
                {
                    afterRestore?.Invoke(a);
                }
            }
        );
        return trail;
    }

    /// <summary>The aircraft snapshot with the schema 64 fields taken out, migrated from schema 63, and its phases restored.</summary>
    private static PhaseList MigratedFromV63(string aircraftJson, AirportGroundLayout layout)
    {
        JsonNode node = JsonNode.Parse(aircraftJson) ?? throw new InvalidOperationException("empty aircraft snapshot");
        Strip(node);
        StateSnapshotDto snapshot = V63Snapshot(node.Deserialize<AircraftSnapshotDto>(RecordingJsonOptions.Default)!);
        SnapshotSchemaMigrator.Migrate(snapshot);
        Assert.Equal(SnapshotSchemaMigrator.CurrentSchemaVersion, snapshot.SchemaVersion);
        return AircraftState.FromSnapshot(snapshot.Aircraft[0], layout).Phases!;
    }

    private static void Strip(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(p => p.Key).Where(k => V64Fields.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                obj.Remove(key);
            }

            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                Strip(property.Value);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? item in array)
            {
                Strip(item);
            }
        }
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, RecordingJsonOptions.Default)!;

    private (SfoGround Ground, AircraftState Aircraft)? Stage()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnParked(ground, Callsign, RealStandTypes.MostCommon("KSFO", Stand) ?? FallbackType, Stand);
        aircraft.Ground.ParkingSpot = Stand;
        CommandResult push = ground.Engine.SendCommand(Callsign, $"PUSH ${Spot}");
        Assert.True(push.Success, push.Message);
        return (ground, aircraft);
    }

    private static StateSnapshotDto V63Snapshot(AircraftSnapshotDto aircraft) =>
        new()
        {
            SchemaVersion = 63,
            ElapsedSeconds = 0,
            Rng = new RngState(1, 2, 3, 4),
            Aircraft = [aircraft],
            Scenario = new ScenarioSnapshotDto
            {
                ScenarioId = "tug-grid",
                ScenarioName = "tug grid migration",
                RngSeed = 42,
                ElapsedSeconds = 0,
                AutoClearedToLand = false,
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
                ValidateDctFixes = false,
                IsPaused = false,
                SimRate = 1.0,
                AutoAcceptDelaySeconds = 0,
                IsStudentTowerPosition = false,
            },
        };

    /// <summary>The original run: its layout, the sub-tick it was captured after, the phases and the aircraft captured, and its trail.</summary>
    private sealed record Flight(AirportGroundLayout Layout, int CapturedAt, string PhasesJson, string AircraftJson, List<LatLon> Trail);
}

using System.Collections.Concurrent;
using System.Text.Json;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Engines standing at a second of a recording that several tests start from. The recording is replayed to that second once per
/// test process, on the first request, and every request restores the state into an engine of its own, so the classes that share
/// a second need no common collection or fixture.
///
/// <para>
/// One state is kept per recording, ground-data choice and second, all of them on the shipped push plans. A restored engine plays
/// the recorded actions after the second as the replayed one does. It does not carry what was raised before it: events, log
/// lines, or the identity of an object from the prefix. A test that reads those replays the recording itself.
/// <see cref="SharedReplayPrefixFidelityTests"/> pins every second served here; a new one adds its own case there.
/// </para>
/// </summary>
internal static class SharedReplayPrefix
{
    /// <summary>The snapshots as JSON: a restore migrates the DTO it is given in place, so each engine deserializes its own.</summary>
    private static readonly ConcurrentDictionary<PrefixKey, Lazy<string>> Snapshots = new();

    private enum LayoutChoice
    {
        Evergreen,
        VersionPinned,
    }

    /// <summary>
    /// A new engine at <paramref name="second"/> of the recording, on today's airport layouts
    /// (<see cref="RecordingGroundData.Evergreen"/>); null when the recording is absent.
    /// </summary>
    /// <param name="recordingPath">The recording archive.</param>
    /// <param name="second">The second the engine stands at.</param>
    /// <param name="why">One line naming what the test pins on the layout.</param>
    public static SimulationEngine? NewEvergreenEngine(string recordingPath, int second, string why) =>
        NewEngine(new PrefixKey(Path.GetFullPath(recordingPath), LayoutChoice.Evergreen, second), why);

    /// <summary>
    /// A new engine at <paramref name="second"/> of the recording, on the layouts it bundles
    /// (<see cref="RecordingGroundData.VersionPinned"/>); null when the recording is absent.
    /// </summary>
    /// <param name="recordingPath">The recording archive.</param>
    /// <param name="second">The second the engine stands at.</param>
    /// <param name="why">One line naming what the test pins on the layout.</param>
    public static SimulationEngine? NewVersionPinnedEngine(string recordingPath, int second, string why) =>
        NewEngine(new PrefixKey(Path.GetFullPath(recordingPath), LayoutChoice.VersionPinned, second), why);

    private static SimulationEngine? NewEngine(PrefixKey key, string why)
    {
        TestVnasData.EnsureInitialized();
        if (RecordingLoader.Load(key.RecordingPath) is not { } recording)
        {
            return null;
        }

        string json = Snapshots.GetOrAdd(key, k => new Lazy<string>(() => ReplayToJson(k, recording, why))).Value;

        // The replay to 0 loads the scenario, whose state a restore fills only when one is loaded, and arms the recorded actions.
        SimulationEngine engine = NewUnloadedEngine(key, why);
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(
            JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)
                ?? throw new InvalidOperationException($"The snapshot of {key} deserialized to null.")
        );
        return engine;
    }

    private static string ReplayToJson(PrefixKey key, SessionRecording recording, string why)
    {
        SimulationEngine engine = NewUnloadedEngine(key, why);
        engine.Replay(recording, key.Second);
        return JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
    }

    private static SimulationEngine NewUnloadedEngine(PrefixKey key, string why)
    {
        RecordingGroundData groundData =
            key.Layout == LayoutChoice.VersionPinned ? RecordingGroundData.VersionPinned(key.RecordingPath, why) : RecordingGroundData.Evergreen(why);
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }

    private readonly record struct PrefixKey(string RecordingPath, LayoutChoice Layout, int Second);
}

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The S1-OAK-P recording replayed once to <see cref="JustBeforeTaxi"/>, the second every Oak hold-short test shares, so a
/// test restores that state instead of replaying the prefix itself. Each test class implements
/// <c>IClassFixture&lt;OakPrefixFixture&gt;</c> through the abstract base and so gets its own instance: three replays for the
/// three classes, never one per test. <see cref="OakPrefixRestoreFidelityTests"/> pins that a restored engine behaves as a
/// fresh replay to the same second does.
/// </summary>
public sealed class OakPrefixFixture
{
    public const string RecordingPath = "TestData/oak-hs-directional-hint-recording.zip";

    public const int JustBeforeTaxi = 1363;

    /// <summary>What the classes pin on today's airport layout.</summary>
    public const string LayoutWhy = "a CTO at a taxiway hold short becoming an intersection departure";

    public OakPrefixFixture()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return;
        }

        Recording = RecordingLoader.Load(RecordingPath);
        if (Recording is null)
        {
            return;
        }

        var engine = new SimulationEngine(RecordingGroundData.Evergreen(LayoutWhy), PushPlanStore.CreateShipped());
        engine.Replay(Recording, JustBeforeTaxi);
        SnapshotJson = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
    }

    /// <summary>
    /// The recording, or null when it is absent, so every test of the class skips. <see cref="RecordingLoader"/> decodes a
    /// recording once per test process and hands every later caller the same instance.
    /// </summary>
    public SessionRecording? Recording { get; }

    /// <summary>The prefix state as JSON; null when the recording or the navigation data is absent.</summary>
    public string? SnapshotJson { get; }

    /// <summary>Whether the fixture has a prefix state to restore.</summary>
    [MemberNotNullWhen(true, nameof(Recording), nameof(SnapshotJson))]
    public bool Available => (Recording is not null) && (SnapshotJson is not null);

    /// <summary>
    /// An engine at <see cref="JustBeforeTaxi"/>: the scenario loaded by a replay to t=0, then the prefix snapshot restored
    /// over it. The scenario exists only once a replay has loaded it, and a restore restores the scenario's own state only
    /// when one is loaded. <see cref="SimulationEngine.RestoreFromSnapshot"/> migrates the DTO it is given in place, so
    /// each test deserializes its own copy.
    /// </summary>
    public SimulationEngine? NewEngine()
    {
        if (!Available)
        {
            return null;
        }

        var engine = new SimulationEngine(RecordingGroundData.Evergreen(LayoutWhy), PushPlanStore.CreateShipped());
        engine.Replay(Recording, 0);
        engine.RestoreFromSnapshot(
            JsonSerializer.Deserialize<StateSnapshotDto>(SnapshotJson, RecordingJsonOptions.Default)
                ?? throw new InvalidOperationException("prefix snapshot JSON deserialized to null")
        );
        return engine;
    }
}

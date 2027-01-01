using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The S1-SFO-3 recording replayed once to the 60-120 degree crossing band every <see cref="SfoGiveWayCrossingTests"/> test
/// starts from, so a test restores that state instead of replaying the shared prefix itself. The one test that needs
/// t=2098 keeps its own replay. <see cref="SfoPrefixRestoreFidelityTests"/> pins that a restored engine behaves as a fresh
/// replay to the same second does.
/// </summary>
public sealed class SfoGiveWayPrefixFixture
{
    public const string BundlePath = "TestData/sfo-gc-28rt-recording.yaat-bug-report-bundle.zip";

    public const int BeforeTaxiClearance = 2080;

    /// <summary>
    /// A second shortly before DAL935 and SKW305 come nose to nose on their taxiway (about t=1980): from here the replay runs on
    /// until their standoff's amber line is said, the instructor deletes DAL935, and the replay goes on.
    /// </summary>
    public const int BeforeTheWedge = 1970;

    /// <summary>How long after <see cref="BeforeTheWedge"/> the DAL935/SKW305 standoff's line must come, seconds.</summary>
    private const int WedgeWithinSeconds = 60;

    /// <summary>
    /// Replays <paramref name="recording"/> on <paramref name="engine"/> to <paramref name="second"/>, breaking the DAL935/SKW305
    /// standoff on the way as the RPO would (<see cref="StandoffBreak.AssertAmberThenDelete"/>): their amber wait-cycle line, then
    /// DAL935 deleted.
    /// </summary>
    public static void ReplayThroughTheWedge(SimulationEngine engine, SessionRecording recording, int second)
    {
        engine.Replay(recording, BeforeTheWedge);
        int stepped = StandoffBreak.AssertAmberThenDelete(engine, ("SKW305", "DAL935"), engine.ReplayOneSecond, WedgeWithinSeconds);
        for (int t = BeforeTheWedge + stepped; t < second; t++)
        {
            engine.ReplayOneSecond();
        }
    }

    /// <summary>
    /// Breaks the recording's second standoff as the RPO would: UAL505 and UAL2385 stand nose to nose with their wait cycle said
    /// from about t=1742, so on a live replay past the DAL935/SKW305 break their amber line is asserted and UAL2385 is deleted
    /// (<see cref="StandoffBreak.AssertAmberThenDelete"/>). A snapshot restore does not carry the line, so this runs on the live
    /// replay.
    /// </summary>
    public static void BreakTheSecondStandoff(SimulationEngine engine) =>
        StandoffBreak.AssertAmberThenDelete(engine, ("UAL505", "UAL2385"), engine.ReplayOneSecond, withinSeconds: 0);

    /// <summary>Replays to <paramref name="second"/> and breaks both standoffs of the recording on the way.</summary>
    public static void ReplayPastBothStandoffs(SimulationEngine engine, SessionRecording recording, int second)
    {
        ReplayThroughTheWedge(engine, recording, second);
        BreakTheSecondStandoff(engine);
    }

    /// <summary>The first second after <see cref="BeforeTaxiClearance"/> the pair is 60-120 degrees apart.</summary>
    public const int FirstBandSecond = 2082;

    /// <summary>What the class pins on the airport as recorded.</summary>
    public const string LayoutWhy = "UAL2237's GIVEWAY to UAL926 crossing toward F";

    private readonly RecordingGroundData _groundData;

    private string? _unbrokenSnapshotJson;

    public SfoGiveWayPrefixFixture()
    {
        TestVnasData.EnsureInitialized();
        _groundData = RecordingGroundData.VersionPinned(BundlePath, LayoutWhy);
        Layout = _groundData.GetLayout("SFO");
        if (Layout is null)
        {
            return;
        }

        RecordingArchive? archive =
            RecordingLoader.OpenArchive(BundlePath) ?? throw new InvalidOperationException($"{BundlePath} is not a readable recording archive.");

        // ToBaseSessionRecording reads the actions, scenario, weather and metadata up front, so the archive need not stay open.
        using (archive)
        {
            Recording = archive.ToBaseSessionRecording();
            SimulationEngine engine = NewFreshEngine();
            SnapshotJson = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        }
    }

    /// <summary>SFO as recorded, or null when neither the archive nor the committed layouts have it (the tests skip).</summary>
    public AirportGroundLayout? Layout { get; }

    /// <summary>The recording, which <see cref="RecordingArchive.ToBaseSessionRecording"/> materializes whole.</summary>
    public SessionRecording? Recording { get; }

    /// <summary>The band state as JSON; null when the airport layout is missing.</summary>
    public string? SnapshotJson { get; }

    /// <summary>Whether the fixture has a band state to restore.</summary>
    [MemberNotNullWhen(true, nameof(Recording), nameof(SnapshotJson))]
    public bool Available => (Recording is not null) && (SnapshotJson is not null);

    /// <summary>
    /// A fresh engine replayed to the band: the recording loaded at <see cref="BeforeTaxiClearance"/> and ticked on to
    /// <see cref="FirstBandSecond"/>, the run a restore of <see cref="SnapshotJson"/> is compared against. The fixture's own
    /// band state comes from it.
    /// </summary>
    public SimulationEngine NewFreshEngine()
    {
        SessionRecording recording = Recording ?? throw new InvalidOperationException($"{BundlePath} is not a readable recording archive.");
        var engine = new SimulationEngine(_groundData, PushPlanStore.CreateShipped());
        ReplayThroughTheWedge(engine, recording, BeforeTaxiClearance);
        BreakTheSecondStandoff(engine);
        for (int t = BeforeTaxiClearance; t < FirstBandSecond; t++)
        {
            engine.TickOneSecond();
        }

        return engine;
    }

    /// <summary>
    /// An engine at <see cref="FirstBandSecond"/>: the scenario loaded by a replay to t=0, then the band snapshot restored
    /// over it. The scenario exists only once a replay has loaded it, and a restore restores the scenario's own state only
    /// when one is loaded. <see cref="SimulationEngine.RestoreFromSnapshot"/> migrates the DTO it is given in place, so
    /// each test deserializes its own copy.
    /// </summary>
    public SimulationEngine? NewEngine() => Available ? Restored(Recording, SnapshotJson) : null;

    /// <summary>
    /// An engine at <see cref="FirstBandSecond"/> with no standoff broken: the recording replayed to
    /// <see cref="BeforeTaxiClearance"/> and ticked on to the band, so DAL935 and SKW305 are both still in the world. Its
    /// state is captured on first use and restored as <see cref="NewEngine"/> restores the band state.
    /// </summary>
    public SimulationEngine? NewUnbrokenEngine()
    {
        if (!Available)
        {
            return null;
        }

        _unbrokenSnapshotJson ??= CaptureUnbroken(Recording);
        return Restored(Recording, _unbrokenSnapshotJson);
    }

    private string CaptureUnbroken(SessionRecording recording)
    {
        var engine = new SimulationEngine(_groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, BeforeTaxiClearance);
        for (int t = BeforeTaxiClearance; t < FirstBandSecond; t++)
        {
            engine.TickOneSecond();
        }

        return JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
    }

    private SimulationEngine Restored(SessionRecording recording, string snapshotJson)
    {
        var engine = new SimulationEngine(_groundData, PushPlanStore.CreateShipped());
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(
            JsonSerializer.Deserialize<StateSnapshotDto>(snapshotJson, RecordingJsonOptions.Default)
                ?? throw new InvalidOperationException("prefix snapshot JSON deserialized to null")
        );
        return engine;
    }
}

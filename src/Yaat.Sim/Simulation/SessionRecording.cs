using System.Text.Json.Serialization;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Simulation;

public sealed class SessionRecording
{
    /// <summary>
    /// Recording format version. Absent or 1 = v1 (commands only). 2 = v2 (commands + snapshots).
    /// </summary>
    public int Version { get; init; } = 1;

    public required string ScenarioJson { get; init; }
    public required int RngSeed { get; init; }
    public string? WeatherJson { get; init; }

    /// <summary>
    /// Whether the recorded session's weather had dynamic METAR re-issuance enabled (file/API
    /// weather). Carried in the archive manifest so a loaded recording can resume dynamic METARs
    /// after Take Control. Defaults false for older bundles.
    /// </summary>
    public bool MetarReissuanceEnabled { get; init; }

    /// <summary>
    /// JSON-serialized ARTCC configuration captured at record time. Bundled into the
    /// archive as <c>artcc-config.json.br</c>; replay deserializes it into
    /// <c>SimScenarioState.ArtccConfig</c> so TCP/ERAM resolution works without a live
    /// ArtccConfigService. Null for older bundles that don't carry the config.
    /// </summary>
    public string? ArtccConfigJson { get; init; }

    /// <summary>
    /// The scenario sidecar text the recorded room ran on when its load carried one (a Test in Room load), bundled as
    /// <c>scenario-sidecar.json.br</c>; a load of the recording runs on it in place of the bundled sidecar. Null for a
    /// recording of a room on the bundled sidecar, and for recordings written before it was stored.
    /// </summary>
    public string? ScenarioSidecarJson { get; init; }

    /// <summary>
    /// The room's towered airport ids at record time (<c>SimScenarioState.ToweredAirports</c>), bundled as
    /// <c>towered-airports.json.br</c>. Null for bundles without it; replay then rebuilds the set from
    /// <see cref="ArtccConfigJson"/>.
    /// </summary>
    public IReadOnlyList<string>? ToweredAirportIds { get; init; }

    /// <summary>
    /// Whether the recorded session had per-aircraft final-approach-speed reduction variety enabled
    /// (read from the initial snapshot's scenario block). Replay restores it into
    /// <c>SimScenarioState.FinalApproachSpeedVarietyEnabled</c> so the re-simulation reproduces the
    /// same varied slow-down distances. Defaults false for pre-feature bundles, which then replay
    /// with the original uniform behavior.
    /// </summary>
    public bool FinalApproachSpeedVarietyEnabled { get; init; }

    /// <summary>
    /// The turn model the recorded session flew (read from the initial snapshot's scenario block). Replay restores it into
    /// <c>SimScenarioState.TurnModel</c>; defaults to <see cref="TurnModel.Instant"/> for recordings made before the ramp.
    /// </summary>
    public TurnModel TurnModel { get; init; }

    /// <summary>
    /// Whether the recorded session let waiting pilots key together and garble (read from the initial snapshot's scenario
    /// block). Replay restores it into <c>SimScenarioState.RadioCollisions</c>; false for recordings made before it.
    /// </summary>
    public bool RadioCollisions { get; init; }

    /// <summary>
    /// How the recorded session gave out beacon codes (read from the initial snapshot's scenario block). Replay restores it into
    /// <c>SimScenarioState.BeaconAllocation</c>; Sequential for recordings made before the switch.
    /// </summary>
    public BeaconAllocation BeaconAllocation { get; init; }

    public required List<RecordedAction> Actions { get; init; }

    /// <summary>
    /// The room's broadcast terminal log (commands, responses, SAY, warnings, chat) with per-line
    /// elapsed times. Bundled as <c>terminal-log.json.br</c> so a loaded recording repopulates the
    /// full terminal and every line can scrub the replay. Empty for pre-feature bundles.
    /// </summary>
    public IReadOnlyList<RecordedTerminalEntry> TerminalLog { get; init; } = [];
    public required double TotalElapsedSeconds { get; init; }

    /// <summary>
    /// State snapshots captured at regular intervals (v2 only).
    /// Null or empty for v1 recordings. Each snapshot pairs an elapsed-seconds
    /// timestamp with a full <see cref="StateSnapshotDto"/>.
    /// </summary>
    public List<TimedSnapshot>? Snapshots { get; init; }

    public string? ScenarioName { get; init; }
    public string? ScenarioId { get; init; }
    public string? ArtccId { get; init; }
    public DateTime? RecordedAtUtc { get; init; }

    /// <summary>
    /// The instant the session clock was anchored to (<see cref="SimScenarioState.SessionStartUtc"/>). Replay loads the
    /// scenario with it so the session clock — and the declinations derived from its day — match the original run. Null
    /// for recordings written before it was captured; <see cref="RecordingArchive"/> then falls back to the manifest's
    /// record date.
    /// </summary>
    public DateTime? SessionStartUtc { get; init; }

    /// <summary>
    /// The pins on the GFS grids the archive carried (<see cref="RecordingArchive.RegisterWindGrids"/>), or null for a
    /// recording not read from an archive. Whoever holds the recording owns them and disposes them when done with it; a
    /// replay takes its own pins on the same grids (<see cref="SimScenarioState.WindGridPins"/>).
    /// </summary>
    [JsonIgnore]
    public WindGridPins? WindGridPins { get; init; }

    /// <summary>
    /// The active runways the recorded session started on (<see cref="SimScenarioState.InitialActiveRunways"/>), airport →
    /// token list. Null for recordings written before it was captured: a load of one works the start value out again.
    /// </summary>
    public Dictionary<string, List<string>?>? InitialActiveRunways { get; init; }

    public string? RecordedBy { get; init; }

    /// <summary>
    /// Runtime student position captured at record time (read from snapshot 0's scenario block).
    /// The scenario JSON does not carry the resolved student position — the server sets it at load
    /// via <c>InitializeTrackPositions</c> — so Sim-side replay restores it from here. Without it,
    /// <c>CanInitiateWithStudent</c>, proactive check-ins, and Class B/C boundary holds diverge from
    /// the live session. Null for recordings without snapshots (legacy v1).
    /// </summary>
    public ReplayStudentPosition? StudentPositionState { get; init; }

    /// <summary>
    /// The resolved ATC roster captured at record time (read from snapshot 0's scenario block). The scenario JSON
    /// carries only unresolved <c>atc</c> entries — the server resolves them at load via
    /// <c>InitializeTrackPositions</c> — so a Sim-side replay restores the roster from here. Without it the deferred
    /// autotrack pass runs over an empty roster and a departure crossing the display floor replays unowned. Null for
    /// recordings without snapshots (legacy v1) and for those written before the roster was captured.
    /// </summary>
    public IReadOnlyList<AtcPositionDto>? InitialAtcPositions { get; init; }

    /// <summary>
    /// The controller-AI configuration captured at record time (read from snapshot 0's scenario block). A replay never runs the AI
    /// brains, but it publishes the positions they staffed from this (<see cref="SimulationEngine.TickControllerAi"/>), so pilots
    /// call, and tune to, the positions they called live. Null when the session ran without the controller AI, for recordings
    /// without snapshots and for those written before it was captured; such a replay publishes no AI staffing.
    /// </summary>
    public ControllerAiConfigDto? InitialControllerAi { get; init; }

    public bool HasSnapshots => (Snapshots?.Count ?? 0) > 0;
}

/// <summary>
/// Resolved student-position state carried alongside a <see cref="SessionRecording"/> so Sim-side
/// replay can restore it the same way a snapshot restore does (<c>SimulationEngine.LoadScenario</c>).
/// </summary>
public sealed record ReplayStudentPosition(TrackOwner? Position, Tcp? Tcp, string? PositionType, bool IsTowerPosition);

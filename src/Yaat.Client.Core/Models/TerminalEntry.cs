namespace Yaat.Client.Models;

/// <summary>
/// Which timestamp the terminal shows on each line. Cycled via the terminal header button and
/// persisted in <c>UserPreferences</c>.
/// </summary>
public enum TerminalTimestampMode
{
    /// <summary>Real-world clock time (HH:mm:ss) — the original display.</summary>
    WallClock,

    /// <summary>Scenario-elapsed time (m:ss) — the value used to scrub the replay.</summary>
    SimElapsed,

    /// <summary>Both, wall-clock followed by scenario-elapsed in brackets.</summary>
    Both,
}

public enum TerminalEntryKind
{
    Command,
    Response,
    System,
    Say,
    Warning,
    Error,
    Chat,

    /// <summary>
    /// Sim-initiated pilot transmission emitted in RPO mode when the user has enabled
    /// <c>RpoShowPilotSpeech</c>. Visually identical to <see cref="Say"/> (green) — the
    /// distinct kind exists so the audible-alert preference can fire only on
    /// sim-initiated speech, not on the controller's own AS-prefix SAY-class verbs.
    /// </summary>
    PilotSpeech,

    /// <summary>
    /// vTDLS PDC delivery. Mirrors the ACARS message format the pilot's client receives so
    /// instructors see exactly what the student sent. Separate from System so it can be
    /// colored, filtered, and (eventually) routed to a dedicated channel toggle.
    /// </summary>
    Tdls,

    /// <summary>
    /// Flight-strip command echo and its feedback (STRIP, HSC, SEP, BLANK, …). Routine strip
    /// traffic is high-volume, so it carries its own kind to get a dedicated channel toggle
    /// that hides both the command echo and the response in one click.
    /// </summary>
    Strip,

    /// <summary>
    /// What an AI controller says with a command it gives. Shown and hidden with <see cref="Say"/>, in a color of its own; it is
    /// no pilot's line, so it raises no speech bubble and no sound.
    /// </summary>
    ControllerSay,

    /// <summary>An AI controller's reason for the command above it, shown under it as its text alone.</summary>
    Why,
}

public sealed class TerminalEntry
{
    private static long s_lastSequence;

    /// <summary>The <see cref="Sequence"/> of the newest entry constructed so far, or 0 before the first.</summary>
    public static long LastSequence => Interlocked.Read(ref s_lastSequence);

    /// <summary>
    /// A number from one process-wide counter, higher for every entry constructed later. A position in the terminal log
    /// that survives the log's trimming and clearing, which an index does not.
    /// </summary>
    public long Sequence { get; } = Interlocked.Increment(ref s_lastSequence);

    public required DateTime Timestamp { get; init; }

    /// <summary>
    /// Scenario-elapsed seconds when this entry occurred, or null when there is no sim-time
    /// (e.g. a system message emitted before a scenario is active). Used to scrub the replay
    /// timeline to the moment the entry happened; null entries are not scrub targets.
    /// </summary>
    public required double? ElapsedSeconds { get; init; }
    public required string Initials { get; init; }
    public required TerminalEntryKind Kind { get; init; }
    public required string Callsign { get; init; }
    public required string Message { get; init; }

    /// <summary>
    /// The server's pilot transmission kind ("Readback", "Proactive", "Report", "SayReadback") on a solo pilot line, telling a
    /// pilot's own call from a readback; null on every other line, on client-local lines and on recorded history.
    /// </summary>
    public required string? PilotKind { get; init; }

    /// <summary>
    /// True when the server also voices this line with a pilot transmission broadcast (see <c>TerminalBroadcastDto.Voiced</c>);
    /// false on client-local lines and on recorded history.
    /// </summary>
    public required bool Voiced { get; init; }

    /// <summary>
    /// The line's frequency key (see <c>TerminalBroadcastDto.Frequency</c>): a position callsign, "" for the student's side.
    /// Set on solo pilot transmissions (garbled ones included) and SAY-verb answers; null on everything else, RPO-mode
    /// read-backs, client-local lines and recorded history included, and read as the student's side.
    /// </summary>
    public string? Frequency { get; init; }

    /// <summary>
    /// True for a line rebuilt from a loaded recording's terminal history rather than added as it happened, so an
    /// automation wait on new terminal lines skips it.
    /// </summary>
    public bool IsHistory { get; init; }
}

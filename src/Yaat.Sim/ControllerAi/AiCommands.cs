using Yaat.ControllerAi;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi;

/// <summary>Why a brain issued a command: the rule that fired and its one-line rationale (for the anomaly log and the soak report).</summary>
public sealed record AiIntent(string Rule, string Rationale);

/// <summary>
/// One command an AI position wants dispatched, in the same canonical text a human would type. Track verbs need no
/// <c>AS</c> prefix: the AI connection id (<c>"AI:{positionId}"</c>) names the acting position, and every identity
/// resolver — the engine's replay applier and the server's track handler — resolves it from the ARTCC config, live and
/// on replay alike.
/// </summary>
/// <param name="Number">The number of the instruction, which its outcome is matched by.</param>
/// <param name="From">The position that issues it.</param>
/// <param name="Callsign">The aircraft it is for.</param>
/// <param name="Canonical">The text to dispatch.</param>
/// <param name="Intent">Why it was issued.</param>
/// <param name="StandbyWords">
/// The words of the reason a <c>STBY</c> carries, made with its coded text (<see cref="SaidReason.Words"/>); null for a bare one and
/// for every other command.
/// </param>
public sealed record AiCommandRequest(
    long Number,
    AiPositionConfig From,
    string Callsign,
    string Canonical,
    AiIntent Intent,
    PilotSpeechText? StandbyWords
);

/// <summary>
/// What became of an issued command. One that waits out the pilot's reaction delay has two outcomes: <see cref="ReportKind.Accepted"/>
/// when the host dispatched it, and then what became of it.
/// </summary>
/// <param name="Request">The command.</param>
/// <param name="Kind">What became of it.</param>
/// <param name="Reason">Why it was refused; null for every other outcome.</param>
public sealed record AiCommandOutcome(AiCommandRequest Request, ReportKind Kind, string? Reason)
{
    /// <summary>Whether it was not refused.</summary>
    public bool Success => Kind != ReportKind.Refused;
}

/// <summary>
/// Where brains send commands. The host owns dispatch (the pure engine dispatches synchronously; a live room queues the
/// request and dispatches it through <c>RoomEngine.SendCommandAsync</c> between ticks) and reports what the dispatch said back
/// through <see cref="DrainOutcomes"/> on the next AI tick; the fate of a command it reports as accepted comes from the engine.
/// </summary>
public interface IAiCommandSink
{
    void Issue(AiCommandRequest request);

    IReadOnlyList<AiCommandOutcome> DrainOutcomes();
}

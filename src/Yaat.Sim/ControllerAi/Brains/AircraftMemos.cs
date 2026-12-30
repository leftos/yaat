using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.Sim.ControllerAi.Host;

namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// One brain's per-aircraft memos and the core's desk over them: they remember what was issued and what is awaited, and last
/// tick's outcomes settle them before any rule runs.
/// </summary>
internal sealed class AircraftMemos(AiPositionConfig position)
{
    private AiPacing? _pacing;
    private Desk? _desk;

    /// <summary>The position's pacing, the same instance for the brain's life; there from the first tick on.</summary>
    public AiPacing Pacing => _pacing ?? throw NoTickYet();

    /// <summary>The position's desk, the same instance for the brain's life; there from the first tick on.</summary>
    public Desk Desk => _desk ?? throw NoTickYet();

    /// <summary>The memos by callsign (ordinal), the same instance for the brain's life.</summary>
    public Dictionary<string, AiAircraftMemo> ByCallsign { get; } = new(StringComparer.Ordinal);

    /// <summary>Drops the memos of aircraft no longer in the snapshot and returns the callsigns present in it.</summary>
    public IReadOnlySet<string> KeepPresent(AiTickContext context)
    {
        var present = new HashSet<string>(context.Snapshot.Select(ac => ac.Callsign), StringComparer.Ordinal);
        foreach (string? callsign in ByCallsign.Keys.Where(c => !present.Contains(c)).ToList())
        {
            ByCallsign.Remove(callsign);
        }

        return present;
    }

    /// <summary>Starts the desk's tick; the first one sets up the desk from the tick's seed and numbering.</summary>
    public void BeginTick(AiTickContext context)
    {
        _pacing ??= new AiPacing(context.Seed, position.PositionId);
        _desk ??= new Desk(position.PositionId, _pacing.Core, context.Numbers, new MemoTable(ByCallsign));
        _desk.BeginTick(context.ElapsedSeconds, context.Scenario.CommandRunDelayMaxSeconds + Desk.EffectGraceSeconds);
    }

    /// <summary>
    /// Starts the desk's tick and reports the host's outcomes to it by number. A refused command's memo forgets what the command
    /// was to bring about, and so does that of an in-flight command whose outcome never arrived by its effect deadline, which
    /// counts as rejected, so the brain never waits on it forever.
    /// </summary>
    public void SettleOutcomes(AiTickContext context)
    {
        BeginTick(context);
        Settlement settled = Desk.Settle([
            .. context
                .Outcomes.Where(outcome => string.Equals(outcome.Request.From.PositionId, position.PositionId, StringComparison.Ordinal))
                .Select(outcome => new InstructionReport(outcome.Request.Number, outcome.Kind, outcome.Reason)),
        ]);

        foreach (SettledInstruction refused in settled.Refused)
        {
            // The outcome names the refused command: a newer one may have been issued during its delay. A delay of no length
            // reports the same number accepted first, so the refusal is picked by its kind.
            AiCommandOutcome outcome = context.Outcomes.First(outcome =>
                (outcome.Request.Number == refused.Number) && (outcome.Kind == ReportKind.Refused)
            );
            AiAircraftMemo memo = ByCallsign[refused.AircraftId];
            memo.ForgetRefused(refused.Number);
            memo.LastRefusal = $"{outcome.Request.Canonical}: {outcome.Reason}";
        }

        foreach (SettledInstruction expired in settled.Expired)
        {
            AiAircraftMemo memo = ByCallsign[expired.AircraftId];
            AiCommandRequest? stale = memo.ForgetRefused(expired.Number);
            memo.LastRefusal = $"{stale?.Canonical}: no outcome by the effect deadline";
            context.Anomalies.Record(
                AiAnomalyKind.CommandRejected,
                position.PositionId,
                expired.AircraftId,
                context.ElapsedSeconds,
                $"{memo.LastRefusal} ({stale?.Intent.Rule})"
            );
        }
    }

    /// <summary>Forgets every aircraft and the pacing.</summary>
    public void Clear()
    {
        ByCallsign.Clear();
        _desk?.Reset();
    }

    private static InvalidOperationException NoTickYet() => new($"Call {nameof(BeginTick)} or {nameof(SettleOutcomes)} first");
}

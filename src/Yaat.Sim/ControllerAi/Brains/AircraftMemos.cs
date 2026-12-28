namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// One brain's per-aircraft memos: they remember what was issued and what is awaited, and last tick's outcomes settle them
/// before any rule runs.
/// </summary>
internal sealed class AircraftMemos(AiPositionConfig position)
{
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

    /// <summary>
    /// Matches the host's outcomes to the in-flight memos; an in-flight command whose outcome never arrived by its
    /// effect deadline counts as rejected, so the brain never waits on it forever.
    /// </summary>
    public void SettleOutcomes(AiTickContext context)
    {
        foreach (AiCommandOutcome outcome in context.Outcomes)
        {
            if (!string.Equals(outcome.Request.From.PositionId, position.PositionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (
                ByCallsign.TryGetValue(outcome.Request.Callsign, out AiAircraftMemo? memo)
                && memo.InFlight is { } inFlight
                && Matches(inFlight, outcome.Request)
            )
            {
                memo.Complete(outcome.Success, context.ElapsedSeconds);
            }
        }

        foreach ((string? callsign, AiAircraftMemo? memo) in ByCallsign.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (memo.InFlight is { } stale && (context.ElapsedSeconds > memo.EffectDeadlineSeconds))
            {
                context.Anomalies.Record(
                    AiAnomalyKind.CommandRejected,
                    position.PositionId,
                    callsign,
                    context.ElapsedSeconds,
                    $"{stale.Canonical}: no outcome by the effect deadline ({stale.Intent.Rule})"
                );
                memo.Complete(success: false, context.ElapsedSeconds);
            }
        }
    }

    public void Clear() => ByCallsign.Clear();

    private static bool Matches(AiCommandRequest inFlight, AiCommandRequest reported) =>
        ReferenceEquals(inFlight, reported)
        || (
            string.Equals(inFlight.Callsign, reported.Callsign, StringComparison.Ordinal)
            && string.Equals(inFlight.Canonical, reported.Canonical, StringComparison.Ordinal)
        );
}

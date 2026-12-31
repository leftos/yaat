namespace Yaat.Sim.Speech;

/// <summary>
/// Non-static adapter that lets the rule-based <see cref="PhraseologyMapper"/> be consumed through
/// the <see cref="ISpeechCommandMapper"/> interface, which the speech pipeline takes so a test can stand in for the rules.
/// The underlying static <see cref="PhraseologyMapper.Map(string, MapContext)"/> call remains the
/// source of truth for rule-based matching — this wrapper just makes it async-compatible.
/// </summary>
public sealed class PhraseologyCommandMapper : ISpeechCommandMapper
{
    public Task<MapResult?> MapAsync(string transcript, MapContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(PhraseologyMapper.Map(transcript, context));
    }

    /// <summary>
    /// Trace-collecting variant. Delegates to <see cref="PhraseologyMapper.MapWithTrace"/> and
    /// returns the result + frozen <see cref="RuleMapperTrace"/> together so the speech debug
    /// pipeline can surface per-stage diagnostics without re-running the matcher.
    /// </summary>
    public static Task<(MapResult? Result, RuleMapperTrace Trace)> MapWithTraceAsync(string transcript, MapContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(PhraseologyMapper.MapWithTrace(transcript, context));
    }
}

namespace Yaat.SpeechSandbox;

/// <summary>
/// The rules that tie a committed baseline to one engine, shared by <c>--corpus-wer</c> and <c>--atc-ouroboros</c>: which
/// run may write a baseline, and which run may be compared with one.
/// </summary>
public static class BaselineRules
{
    /// <summary>
    /// Why a run may not write a baseline, or null when it may. Only <see cref="CorpusSttEngines.Default"/> without
    /// hotwords may, so every machine measures against the same engine.
    /// </summary>
    /// <param name="stt">The run's engine choice.</param>
    /// <param name="hotwords">The run's hotwords as results record them; null for a run without any.</param>
    public static string? UpdateError(SttChoice stt, string? hotwords) =>
        ((stt == CorpusSttEngines.Default) && (hotwords is null))
            ? null
            : "--update-baseline records the default engine and mode only; drop the engine, device, decoding and hotword flags";

    /// <summary>
    /// How the engines of a baseline and a run differ, naming both as <see cref="CorpusSttEngines.RecordedModel"/> records
    /// them, or null when they are the same. Figures of two engines say nothing about a regression.
    /// </summary>
    public static string? EngineDifference(string baselineModel, string runModel) =>
        string.Equals(baselineModel, runModel, StringComparison.Ordinal) ? null : $"SttModel: baseline {baselineModel}, run {runModel}";
}

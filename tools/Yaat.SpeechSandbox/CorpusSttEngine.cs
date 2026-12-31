using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Client.ViewModels;

namespace Yaat.SpeechSandbox;

/// <summary>The STT engine families a <c>--corpus-wer</c> or <c>--eval</c> run can score.</summary>
public enum SttKind
{
    Sherpa,
    SherpaStreaming,
    Gemini,
    OpenAi,
}

/// <summary>Which device a local STT engine runs on: the engine family's own default, the CPU, or the GPU.</summary>
public enum SttDevice
{
    Default,
    Cpu,
    Gpu,
}

/// <summary>
/// One resolved engine choice: the family, its source — a sherpa-onnx model directory or a cloud provider's
/// model id — the device <c>--device</c> asks for, and how a sherpa transducer decodes
/// (<see cref="SherpaDecoding.Greedy"/> for every other family).
/// </summary>
public sealed record SttChoice(SttKind Kind, string Source, SttDevice Device, SherpaDecoding Decoding);

/// <summary>What a transmission's context asks of the recognizer: the hotword phrases its stream is biased toward.</summary>
public sealed record SttBias(IReadOnlyList<string> Hotwords);

/// <summary>One STT engine behind the seam <see cref="CorpusWerRunner"/> scores every arm through.</summary>
public interface ICorpusSttEngine : IDisposable
{
    /// <summary>Why the engine cannot transcribe, or null when it can.</summary>
    string? SetupError();

    /// <summary>
    /// The alternatives for 16 kHz mono Float32 samples; an engine that takes no hotwords ignores the bias.
    /// </summary>
    Task<SttHypotheses> TranscribeAsync(float[] samples16k, SttBias bias, CancellationToken ct);

    /// <summary>Loads the model, so the first timed segment pays no load cost.</summary>
    Task WarmUpAsync(CancellationToken ct);
}

/// <summary>A sherpa-onnx offline transducer export (Parakeet-TDT and its ATC fine-tunes).</summary>
public sealed class SherpaCorpusSttEngine(string modelDir, string provider, SherpaDecoding decoding) : ICorpusSttEngine
{
    private readonly SherpaSttEngine _engine = new(
        modelDir,
        provider,
        decoding,
        SherpaOfflineNativeApi.Instance,
        new SherpaGpuFallbackProbes(() => -1, NativeStderrCapture.Current)
    );

    public string? SetupError()
    {
        if (!_engine.IsConfigured)
        {
            return $"sherpa model dir {modelDir} has no encoder/decoder/joiner .onnx or tokens.txt";
        }
        return ((decoding.Method == SherpaDecodingMethod.Beam) && !_engine.HasBpeVocab)
            ? $"sherpa model dir {modelDir} has no bpe.vocab, which --decoding beam needs"
            : null;
    }

    public Task<SttHypotheses> TranscribeAsync(float[] samples16k, SttBias bias, CancellationToken ct) =>
        Task.Run(
            () => new SttHypotheses(_engine.Transcribe(samples16k, AudioCaptureService.SampleRate, SherpaHotwords.Join(bias.Hotwords)), null, false),
            ct
        );

    /// <summary>Loads the model; a beam run also proves the native can decode it, or throws saying why it cannot.</summary>
    /// <exception cref="InvalidOperationException">The native cannot run this beam search.</exception>
    public Task WarmUpAsync(CancellationToken ct) =>
        (decoding.Method == SherpaDecodingMethod.Beam)
            ? Task.Run(RefuseUnfitNative, ct)
            : Task.Run(() => _engine.Transcribe(new float[AudioCaptureService.SampleRate / 2], AudioCaptureService.SampleRate, string.Empty), ct);

    public void Dispose() => _engine.Dispose();

    private void RefuseUnfitNative()
    {
        string? problem = _engine.NativeProblem();
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
    }
}

/// <summary>A sherpa-onnx streaming transducer export (Nemotron Speech Streaming and its relatives).</summary>
internal sealed class SherpaStreamingCorpusSttEngine(string modelDir, string provider) : ICorpusSttEngine
{
    private readonly SherpaStreamingSttEngine _engine = new(modelDir, provider);

    public string? SetupError() =>
        _engine.IsConfigured ? null : $"sherpa-streaming model dir {modelDir} has no encoder/decoder/joiner .onnx or tokens.txt";

    public Task<SttHypotheses> TranscribeAsync(float[] samples16k, SttBias bias, CancellationToken ct) =>
        Task.Run(
            () =>
            {
                (string? text, double finalizeMs) = _engine.TranscribeTimed(samples16k, AudioCaptureService.SampleRate);
                return SttHypotheses.Single(text, finalizeMs, false);
            },
            ct
        );

    public Task WarmUpAsync(CancellationToken ct) =>
        Task.Run(() => _engine.TranscribeTimed(new float[AudioCaptureService.SampleRate / 2], AudioCaptureService.SampleRate), ct);

    public void Dispose() => _engine.Dispose();
}

/// <summary>
/// Builds the engine a run scores through and names it in results. The factory is a plain switch over
/// the kind, so another engine family is one case and one adapter.
/// </summary>
public static class CorpusSttEngines
{
    private const SttEngine DefaultModel = SttEngine.RasrV2Fp32;

    /// <summary>
    /// The engine a run takes when it names none: YAAT's own default speech model, from the client's model folder,
    /// on the CPU and decoding as accurate mode does. The saved preference is never read, so a baseline measures the same
    /// engine on every machine.
    /// </summary>
    public static SttChoice Default => new(SttKind.Sherpa, DefaultModelDir, SttDevice.Cpu, SttEngineFactory.AccurateDecoding);

    private static string DefaultModelDir =>
        SttModelInstaller.ModelDir(
            SttModelInstaller.InstallRootDefault,
            DefaultModel.ManifestModelId() ?? throw new InvalidOperationException($"{DefaultModel} has no manifest entry")
        );

    /// <summary>
    /// Why <paramref name="engine"/>, built from <paramref name="choice"/>, cannot transcribe, or null when it can. The
    /// default model is checked against the client's download manifest, so a partial download counts as not installed.
    /// </summary>
    internal static string? SetupError(SttChoice choice, ICorpusSttEngine engine)
    {
        bool isDefaultModel = (choice.Kind == SttKind.Sherpa) && (choice.Source == DefaultModelDir);
        if (isDefaultModel && !SttEngineFactory.IsModelReady(DefaultModel, SttModelInstaller.InstallRootDefault, SttDownloads.DefaultManifestPath))
        {
            return $"The speech model {SttModelCardViewModel.TitleOf(DefaultModel)} is not installed. "
                + "Download it in YAAT under Settings › Speech, or name one with --stt sherpa:<model-dir>.";
        }
        return engine.SetupError();
    }

    internal static ICorpusSttEngine Create(SttChoice choice) =>
        choice.Kind switch
        {
            SttKind.Sherpa => new SherpaCorpusSttEngine(choice.Source, Provider(choice.Device), choice.Decoding),
            SttKind.SherpaStreaming => new SherpaStreamingCorpusSttEngine(choice.Source, Provider(choice.Device)),
            SttKind.Gemini or SttKind.OpenAi => new CloudSttEngine(choice.Kind, choice.Source),
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice.Kind, "no corpus STT engine for this kind"),
        };

    /// <summary>
    /// The device a run records for its engine: <c>cpu</c> or <c>gpu</c> for a local engine, and <c>cloud</c> for a remote one.
    /// </summary>
    public static string DeviceText(SttChoice choice) =>
        choice.Kind switch
        {
            SttKind.Sherpa or SttKind.SherpaStreaming => (choice.Device == SttDevice.Gpu) ? "gpu" : "cpu",
            SttKind.Gemini or SttKind.OpenAi => "cloud",
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice.Kind, "no device text for this kind"),
        };

    /// <summary>The sherpa-onnx execution provider: the CUDA build's <c>cuda</c>, or the CPU otherwise.</summary>
    private static string Provider(SttDevice device) => (device == SttDevice.Gpu) ? "cuda" : "cpu";

    /// <summary>
    /// Parses an <c>--stt</c> value, <c>&lt;kind&gt;:&lt;source&gt;</c>, split at the first colon so a
    /// model path keeps every colon after the kind.
    /// </summary>
    /// <param name="value">The flag's value as given.</param>
    /// <param name="choice">The engine choice, when the value parses.</param>
    /// <param name="error">Why the value does not parse, otherwise.</param>
    /// <returns>True when the value names a known kind and a non-empty source.</returns>
    public static bool TryParse(string value, [NotNullWhen(true)] out SttChoice? choice, [NotNullWhen(false)] out string? error)
    {
        choice = null;
        error = null;
        int colon = value.IndexOf(':', StringComparison.Ordinal);
        if ((colon < 0) || (colon == value.Length - 1))
        {
            error = $"--stt needs <kind>:<source>, got '{value}'";
            return false;
        }
        SttKind? kind = KindFromText(value[..colon]);
        if (kind is null)
        {
            error = $"--stt kind must be sherpa, sherpa-streaming, gemini or openai, got '{value[..colon]}'";
            return false;
        }
        choice = new SttChoice(kind.Value, value[(colon + 1)..], SttDevice.Default, SherpaDecoding.Greedy);
        return true;
    }

    /// <summary>The kind as an <c>--stt</c> value spells it: <c>sherpa</c>, <c>sherpa-streaming</c>, <c>openai</c>.</summary>
    public static string KindText(SttKind kind) =>
        kind switch
        {
            SttKind.Sherpa => "sherpa",
            SttKind.SherpaStreaming => "sherpa-streaming",
            SttKind.Gemini => "gemini",
            SttKind.OpenAi => "openai",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no --stt spelling for this kind"),
        };

    private static SttKind? KindFromText(string text)
    {
        foreach (SttKind kind in Enum.GetValues<SttKind>())
        {
            if (KindText(kind) == text)
            {
                return kind;
            }
        }
        return null;
    }

    /// <summary>
    /// How a choice is recorded in results, so that no machine path reaches a committed baseline: a sherpa model directory
    /// as <c>sherpa:&lt;dir name&gt;</c> (with <c>+beam&lt;paths&gt;</c> on a beam run) or
    /// <c>sherpa-streaming:&lt;dir name&gt;</c>, and a cloud model as <c>gemini:&lt;model&gt;</c> or
    /// <c>openai:&lt;model&gt;</c>.
    /// </summary>
    public static string RecordedModel(SttChoice choice) =>
        choice.Kind switch
        {
            SttKind.Sherpa => "sherpa:" + DirectoryName(choice.Source) + BeamSuffix(choice.Decoding),
            SttKind.SherpaStreaming => "sherpa-streaming:" + DirectoryName(choice.Source),
            SttKind.Gemini => "gemini:" + choice.Source,
            SttKind.OpenAi => "openai:" + choice.Source,
            _ => throw new ArgumentOutOfRangeException(nameof(choice), choice.Kind, "no recorded name for this kind"),
        };

    private static string BeamSuffix(SherpaDecoding decoding) =>
        (decoding.Method == SherpaDecodingMethod.Beam) ? $"+beam{decoding.NumPaths.ToString(CultureInfo.InvariantCulture)}" : string.Empty;

    private static string DirectoryName(string source) => Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)));
}

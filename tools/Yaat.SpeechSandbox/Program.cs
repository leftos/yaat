using System.Diagnostics;
using Avalonia;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.Sim.Speech;

namespace Yaat.SpeechSandbox;

/// <summary>
/// Entry point for Yaat.SpeechSandbox. Dispatches on the first command-line argument:
/// <list type="bullet">
///   <item><description><c>--pipeline &lt;wav&gt; [&lt;wav&gt; ...]</c> — runs each WAV through the speech pipeline
///     (<see cref="CorpusSttEngines.Default"/> → AtcNumberParser.NormalizeDigits → rule mapper) and prints each stage's
///     output. Console mode; no GUI window.</description></item>
///   <item><description><c>--sherpa-smoke</c> — loads the sherpa-onnx native library, prints its version and exits 0, or
///     prints why it did not load and exits 1 (<see cref="SherpaSmoke"/>). Needs no model.</description></item>
///   <item><description><c>--ouroboros &lt;corpus.json&gt; [--out-dir &lt;dir&gt;]</c> — round-trip harness:
///     for each canonical command in the corpus, build a pilot readback via
///     <c>PilotResponder.BuildReadback</c>, synthesize it with Piper, run the resulting audio
///     through the STT pipeline (speech to text → rule mapper), and compare the
///     recovered canonical to the input. Writes a markdown report plus per-case WAV and
///     stage-by-stage text dumps to <c>.tmp/ouroboros-{timestamp}/</c>. Used to surface STT
///     coverage gaps deterministically against a curated corpus.</description></item>
///   <item><description><c>--tts-bench [--models a,b] [--download-only] [--corpus &lt;json&gt;]</c> — small-TTS
///     benchmark (<see cref="TtsBenchRunner"/>): renders committed pilot readbacks, times each model in
///     <see cref="TtsBenchModels"/> (load, first audio, RTF) and writes the report, results and listening page. Each sherpa-onnx model runs in a
///     child process (<c>--tts-bench-one &lt;job.json&gt;</c>, internal), so a native abort costs only that model.</description></item>
///   <item><description><c>--corpus-wer uwb-atcc|&lt;name&gt;|&lt;dir&gt; [--subset N | --all] [--seed S] [--stt &lt;kind&gt;:&lt;source&gt;]
///     [--device cpu|gpu] [--decoding greedy|beam] [--num-paths N] [--hotwords-file &lt;path&gt;]
///     [--hotword-score S] [--hotword-case asis|title|lower|upper]
///     [--slots [--resolve] [--acoustic-weight W] [--confident-word-prob P]
///     [--room-hotwords unpadded|padded|oracle [--hotword-cap N] [--two-pass aircraft|aircraft-airport]]]
///     [--update-baseline] [--out &lt;dir&gt;]</c> — an
///     STT engine's (<c>--stt</c>) word error rate on real ATC audio (<see cref="CorpusWerRunner"/>): the pinned
///     UWB-ATCC test split, downloaded into the YAAT cache, or a folder of WAV + transcript pairs; scored per
///     speaker role (sherpa engines decode greedily or by beam search with hotwords and an n-best list), and compared
///     with the corpus's committed baseline.</description></item>
///   <item><description><c>--lexicon-inputs &lt;ICAO&gt; &lt;out.json&gt;</c> — dumps an airport's fixes, SIDs/STARs, lettered
///     gates and spots, ground places and landmarks with their registered spoken forms (<see cref="LexiconInputsRunner"/>), the
///     input of <c>tools/generate-speech-lexicon.py</c>.</description></item>
///   <item><description>(no args) — launches the GUI sandbox window (App.axaml / MainWindow.axaml) for speech
///     synthesis.</description></item>
/// </list>
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            // Console modes log through AppLog, which also wires SimLog, so cache warnings and the
            // sherpa STT engine's diagnostics reach a file instead of the NullLogger default.
            AppLog.Initialize("yaat-speech-sandbox.log");
            try
            {
                switch (args[0])
                {
                    case "--pipeline":
                        return RunPipelineMode(args[1..]).GetAwaiter().GetResult();
                    case "--sherpa-smoke":
                        return SherpaSmoke.Run();
                    case "--ouroboros":
                        return OuroborosRunner.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--eval":
                        return EvalRunner.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--synth-corpus":
                        return SynthCorpusGenerator.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--atc-ouroboros":
                        return AtcOuroborosRunner.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--tts-bench":
                        return TtsBenchRunner.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--tts-bench-one":
                        return TtsBenchSynthesis.RunOneAsync(args[1..]).GetAwaiter().GetResult();
                    case "--corpus-wer":
                        return CorpusWerRunner.RunAsync(args[1..]).GetAwaiter().GetResult();
                    case "--lexicon-inputs":
                        return LexiconInputsRunner.Run(args[1..]);
                }
            }
            finally
            {
                AppLog.Flush();
            }
        }

        // Default: launch the interactive GUI sandbox.
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    /// <summary>
    /// Console pipeline: walks each WAV file through every stage and prints what came out at each step, to show whether the
    /// recognizer or the rule engine mangled a recording.
    /// </summary>
    /// <param name="wavPaths">The WAV files, each 16 kHz mono int16 PCM as AudioCaptureService records.</param>
    private static async Task<int> RunPipelineMode(string[] wavPaths)
    {
        if (wavPaths.Length == 0)
        {
            Console.Error.WriteLine("Usage: Yaat.SpeechSandbox --pipeline <wav-path> [<wav-path> ...]");
            Console.Error.WriteLine();
            Console.Error.WriteLine("Each WAV is fed through STT → NormalizeDigits → rule mapper.");
            return 1;
        }

        using EvalPipeline pipeline = await EvalPipeline.CreateAsync(CorpusSttEngines.Default).ConfigureAwait(false);
        EvalRunner.PrintModel(pipeline);
        if (pipeline.SetupError is not null)
        {
            Console.Error.WriteLine($"FATAL: {pipeline.SetupError}");
            return 2;
        }

        bool anyFailed = false;
        foreach (string path in wavPaths)
        {
            anyFailed |= await RunPipelineWavAsync(path, pipeline).ConfigureAwait(false);
        }

        return anyFailed ? 1 : 0;
    }

    /// <summary>Runs one WAV through every pipeline stage and prints each stage's output; true when a stage failed.</summary>
    private static async Task<bool> RunPipelineWavAsync(string path, EvalPipeline pipeline)
    {
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"=== {path} ===");
            Console.Error.WriteLine("  FILE NOT FOUND");
            Console.Error.WriteLine();
            return true;
        }

        Console.WriteLine($"=== {path} ===");
        float[] samples;
        try
        {
            samples = WavHeader.ReadPcm16(path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"  FAILED to read WAV: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine();
            return true;
        }
        double durationSec = samples.Length / (double)AudioCaptureService.SampleRate;
        Console.WriteLine($"  Duration:  {durationSec:F2}s ({samples.Length:N0} samples @ {AudioCaptureService.SampleRate} Hz)");

        // --- Stage 1: speech to text ---
        var sttSw = Stopwatch.StartNew();
        string? transcript;
        try
        {
            SttHypotheses hypotheses = await pipeline.TranscribeAsync(samples, CancellationToken.None).ConfigureAwait(false);
            transcript = hypotheses.Text;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"  STT FAILED: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine();
            return true;
        }
        sttSw.Stop();
        Console.WriteLine($"  STT ({sttSw.ElapsedMilliseconds, 5} ms): {(transcript is null ? "<null>" : "\"" + transcript + "\"")}");
        if (string.IsNullOrWhiteSpace(transcript))
        {
            Console.WriteLine("  (empty transcript — no further stages)");
            Console.WriteLine();
            return false;
        }

        // --- Stage 2: AtcNumberParser.NormalizeDigits (digit normalization + runway collapse + comma stripping + filler insulation) ---
        string normalized = AtcNumberParser.NormalizeDigits(transcript);
        Console.WriteLine($"  Normalize:        \"{normalized}\"");

        // --- Stage 3: rule engine mapper ---
        var ruleSw = Stopwatch.StartNew();
        MapResult? ruleResult = await pipeline.RuleMapper.MapAsync(normalized, MapContext.Empty, CancellationToken.None).ConfigureAwait(false);
        ruleSw.Stop();
        string ruleCanonical = ruleResult?.CanonicalCommand ?? "<null>";
        string ruleCallsign = ruleResult?.Callsign ?? "<none>";
        Console.WriteLine($"  Rule ({ruleSw.ElapsedMilliseconds, 5} ms): callsign={ruleCallsign} canonical={ruleCanonical}");

        Console.WriteLine($"  Verdict:   {(ruleResult?.CanonicalCommand is { } canonical ? $"RULE → {canonical}" : "FAILED")}");
        Console.WriteLine();
        return false;
    }
}

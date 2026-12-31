using Xunit;
using Yaat.Client.Services;
using Yaat.Client.Services.Speech;
using Yaat.SpeechSandbox;

namespace Yaat.Client.Tests;

/// <summary>
/// An accurate-mode <c>--eval</c> run over a corpus where one case names no airport: accurate mode cannot build that case's
/// room, so the case is skipped with its reason and the rest are scored.
/// </summary>
public sealed class EvalRunnerMissingAirportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("yaat-eval-airport-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_Case_Without_An_Airport_Is_Skipped_And_The_Run_Goes_On()
    {
        string corpus = Path.Combine(_root, "corpus");
        WriteCase(corpus, "a-no-airport", string.Empty);
        WriteCase(corpus, "b-airport", "\"airport\": \"KOAK\",");
        var beam = new SherpaDecoding(SherpaDecodingMethod.Beam, SherpaDecoding.MaxBeamPaths, SherpaDecoding.DefaultHotwordScore);
        var choice = new SttChoice(SttKind.Sherpa, Path.Combine(_root, "model"), SttDevice.Cpu, beam);
        using EvalPipeline pipeline = await EvalPipeline.CreateAsync(choice, _ => new FixedTranscriptEngine());
        Assert.Null(pipeline.SetupError);

        EvalRunResult result = await EvalRunner.ScoreAsync(pipeline, corpus, Path.Combine(_root, "out"), trials: 1);

        EvalCaseResult scored = Assert.Single(result.Cases);
        Assert.Equal(("b-airport", EvalVerdict.Pass), (scored.CaseName, scored.Verdict));
        Assert.Equal(1, result.Skipped);
        string[] report = await File.ReadAllLinesAsync(result.ReportPath, TestContext.Current.CancellationToken);
        string row = Assert.Single(report, line => line.StartsWith("| a-no-airport |", StringComparison.Ordinal));
        Assert.Contains("| SKIP |", row, StringComparison.Ordinal);
        Assert.Contains("airport", row["| a-no-airport |".Length..], StringComparison.Ordinal);
    }

    private static void WriteCase(string corpus, string name, string airportField)
    {
        string dir = Directory.CreateDirectory(Path.Combine(corpus, name)).FullName;
        File.WriteAllText(
            Path.Combine(dir, "expected.json"),
            $$"""{ {{airportField}} "canonical": "FH 270", "callsign": "UAL234", "activeCallsigns": ["UAL234", "SWA1943"] }"""
        );
        using MemoryStream wav = WavHeader.WritePcm16(new float[AudioCaptureService.SampleRate], AudioCaptureService.SampleRate);
        File.WriteAllBytes(Path.Combine(dir, "audio.wav"), wav.ToArray());
    }

    /// <summary>An engine that hears the same words in every clip, so the run needs no model.</summary>
    private sealed class FixedTranscriptEngine : ICorpusSttEngine
    {
        public string? SetupError() => null;

        public Task<SttHypotheses> TranscribeAsync(float[] samples16k, SttBias bias, CancellationToken ct) =>
            Task.FromResult(SttHypotheses.Single("united two thirty four fly heading two seven zero", null, false));

        public Task WarmUpAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() { }
    }
}

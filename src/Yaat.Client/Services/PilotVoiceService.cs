using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NAudio.Dsp;
using PortAudioSharp;
using SherpaOnnx;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

public sealed record PilotVoiceRequest(string Callsign, string Text, int SpeakerId, int Volume, bool RadioFxEnabled, double SpeechRate);

public interface IPilotVoiceSynthesizer
{
    bool IsAvailable { get; }

    /// <summary>Loads the voice if it is not loaded; a missing pack leaves nothing cached, so a later call or a speak tries again.</summary>
    Task WarmAsync(CancellationToken ct);

    Task SpeakAsync(PilotVoiceRequest request, CancellationToken ct);
}

public sealed class PilotVoiceService : IAsyncDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<PilotVoiceService>();

    private readonly Channel<PilotVoiceRequest> _queue = Channel.CreateUnbounded<PilotVoiceRequest>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false }
    );
    private readonly IPilotVoiceSynthesizer _synthesizer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;

    public PilotVoiceService(UserPreferences preferences)
        : this(new SherpaOnnxPilotVoiceSynthesizer(preferences)) { }

    internal PilotVoiceService(IPilotVoiceSynthesizer synthesizer)
    {
        _synthesizer = synthesizer;
        _worker = Task.Run(RunAsync);
    }

    public bool IsAvailable => _synthesizer.IsAvailable;

    /// <summary>
    /// Loads the voice ahead of the first transmission. A failure is logged, not thrown: the first speak retries the load.
    /// </summary>
    public async Task WarmAsync(CancellationToken ct)
    {
        try
        {
            await _synthesizer.WarmAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log.PilotVoiceWarmUpCancelled();
        }
        catch (Exception ex)
        {
            Log.PilotVoiceWarmUpFailedThe(ex);
        }
    }

    public void Enqueue(PilotTransmissionBroadcastDto dto, int volume, bool radioFxEnabled, double speechRate)
    {
        if (!_synthesizer.IsAvailable || string.IsNullOrWhiteSpace(dto.Text))
        {
            return;
        }

        Log.PilotTTSSourceSpeaker(dto.Callsign, dto.SourceKind, dto.SpeakerId, dto.Text);
        _queue.Writer.TryWrite(new PilotVoiceRequest(dto.Callsign, dto.Text, dto.SpeakerId, volume, radioFxEnabled, speechRate));
    }

    private async Task RunAsync()
    {
        try
        {
            await foreach (PilotVoiceRequest request in _queue.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    await _synthesizer.SpeakAsync(request, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    Log.FailedToSpeakPilotTransmissionFor(ex, request.Callsign);
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _queue.Writer.TryComplete();
        try
        {
            await _worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        (_synthesizer as IDisposable)?.Dispose();
        _cts.Dispose();
    }
}

internal sealed class SherpaOnnxPilotVoiceSynthesizer(UserPreferences preferences) : IPilotVoiceSynthesizer, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<SherpaOnnxPilotVoiceSynthesizer>();

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly PortAudioFloatPlayer _player = new(preferences);

    /// <summary>Written once by a load, read by speaks and warms on other threads; publishing one object keeps its two parts together.</summary>
    private volatile LoadedVoice? _voice;

    private bool _disposed;

    public bool IsAvailable => TryFindVoiceDir() is not null && PortAudioFloatPlayer.HasDefaultOutputDevice();

    public Task WarmAsync(CancellationToken ct) => EnsureLoadedAsync(ct);

    public async Task SpeakAsync(PilotVoiceRequest request, CancellationToken ct)
    {
        LoadedVoice? voice = await EnsureLoadedAsync(ct).ConfigureAwait(false);
        if (voice is null)
        {
            return;
        }

        (OfflineTts tts, string espeakDataDir) = voice;
        (float[]? samples, int sampleRate) = await Task.Run(
                () =>
                {
                    int sid = Math.Abs(request.SpeakerId) % 904;
                    var gen = new OfflineTtsGenerationConfig { Sid = sid, Speed = (float)request.SpeechRate };
                    var sw = Stopwatch.StartNew();
                    gen.PhonemeCodepoints = EspeakPhonemizer.Phonemize(request.Text, EspeakPhonemizer.VoiceFor(tts.Lang), espeakDataDir);
                    OfflineTtsGeneratedAudio audio = tts.GenerateWithConfig("", gen, null);
                    sw.Stop();
                    float[] synthesized = EspeakPhonemizer.RequireSpeech(audio.Samples, $"Pilot voice for {request.Callsign}");
                    if (Log.IsEnabled(LogLevel.Debug))
                    {
                        Log.SynthesizedPilotVoiceForSidSpeed(
                            request.Callsign,
                            sid,
                            gen.Speed,
                            synthesized.Length,
                            tts.SampleRate,
                            sw.ElapsedMilliseconds
                        );
                    }
                    return (synthesized, tts.SampleRate);
                },
                ct
            )
            .ConfigureAwait(false);

        if (request.RadioFxEnabled)
        {
            samples = RadioAudioFx.Apply(samples, sampleRate);
        }

        float gain = Math.Clamp(request.Volume, 0, 100) / 100f;
        if (gain < 0.999f)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] *= gain;
            }
        }

        await _player.PlayAsync(samples, sampleRate, ct).ConfigureAwait(false);
    }

    private async Task<LoadedVoice?> EnsureLoadedAsync(CancellationToken ct)
    {
        if (_voice is { } loaded)
        {
            return loaded;
        }

        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_voice is { } loadedWhileWaiting)
            {
                return loadedWhileWaiting;
            }

            string? voiceDir = TryFindVoiceDir();
            if (voiceDir is null)
            {
                Log.PilotVoicePackIsNotInstalled();
                return null;
            }

            var dirInfo = new DirectoryInfo(voiceDir);
            FileInfo? onnxFile = dirInfo.GetFiles("*.onnx").FirstOrDefault();
            string tokensPath = Path.Combine(voiceDir, PilotVoicePack.TokensFileName);
            string dataDir = Path.Combine(voiceDir, PilotVoicePack.EspeakDataDirectoryName);
            if (onnxFile is null || !File.Exists(tokensPath) || !Directory.Exists(dataDir))
            {
                Log.PilotVoicePackAtIsIncomplete(voiceDir);
                return null;
            }

            OfflineTts tts = await Task.Run(() => CreateOfflineTts(onnxFile.FullName, tokensPath), ct).ConfigureAwait(false);

            var voice = new LoadedVoice(tts, dataDir);
            _voice = voice;
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.LoadedPilotVoicePackFromSample(voiceDir, tts.SampleRate);
            }
            _ = Task.Run(() => Prewarm(voice), CancellationToken.None);
            return voice;
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>Loads a Piper VITS voice on the CPU with two threads.</summary>
    internal static OfflineTts CreateOfflineTts(string onnxPath, string tokensPath)
    {
        var config = new OfflineTtsConfig();
        config.Model.Vits.Model = onnxPath;
        config.Model.Vits.Tokens = tokensPath;
        config.Model.Vits.LengthScale = 1.0f;
        config.Model.NumThreads = 2;
        config.Model.Provider = "cpu";
        config.Model.Debug = 0;
        return new OfflineTts(config);
    }

    private static void Prewarm(LoadedVoice voice)
    {
        try
        {
            OfflineTts tts = voice.Tts;
            var gen = new OfflineTtsGenerationConfig
            {
                Sid = 0,
                Speed = 1.0f,
                PhonemeCodepoints = EspeakPhonemizer.Phonemize("warmup", EspeakPhonemizer.VoiceFor(tts.Lang), voice.EspeakDataDir),
            };
            _ = tts.GenerateWithConfig("", gen, null);
        }
        catch (Exception ex)
        {
            Log.PilotVoicePrewarmFailed(ex);
        }
    }

    private static string? TryFindVoiceDir() => PilotVoicePack.FindInstalledDirectory();

    /// <summary>Frees the loaded voice and the load lock; called by the service once its speak loop has drained.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _voice?.Tts.Dispose();
        _voice = null;
        _loadLock.Dispose();
    }

    private sealed record LoadedVoice(OfflineTts Tts, string EspeakDataDir);
}

internal static class RadioAudioFx
{
    public static float[] Apply(float[] input, int sampleRate)
    {
        const float bpCenter = 1450f;
        const float bpQ = 0.9f;
        const float drive = 1.8f;
        const int squelchMs = 120;

        var bp1 = BiQuadFilter.BandPassFilterConstantPeakGain(sampleRate, bpCenter, bpQ);
        var bp2 = BiQuadFilter.BandPassFilterConstantPeakGain(sampleRate, bpCenter, bpQ);
        var hp = BiQuadFilter.HighPassFilter(sampleRate, 200f, 0.7f);

        int squelchTailSamples = (int)(sampleRate * (squelchMs / 1000.0));
        float[] output = new float[input.Length + squelchTailSamples];

        for (int i = 0; i < input.Length; i++)
        {
            float x = input[i];
            x = hp.Transform(x);
            x = bp1.Transform(x);
            x = bp2.Transform(x);
            x *= drive;
            x = (float)Math.Tanh(x);
            output[i] = x * 0.85f;
        }

        if (squelchTailSamples > 0)
        {
            var rng = new Random(42);
            for (int i = 0; i < squelchTailSamples; i++)
            {
                float t = i / (float)squelchTailSamples;
                float envelope = (1f - t) * 0.04f;
                float noise = (float)((rng.NextDouble() * 2.0) - 1.0);
                noise = bp1.Transform(noise);
                output[input.Length + i] = noise * envelope;
            }
        }

        return output;
    }
}

internal sealed class PortAudioFloatPlayer(UserPreferences preferences)
{
    private static readonly ILogger Log = AppLog.CreateLogger<PortAudioFloatPlayer>();
    private static readonly Lock InitLock = new();
    private static bool _initialized;

    private readonly UserPreferences _preferences = preferences;

    public static bool HasDefaultOutputDevice()
    {
        try
        {
            EnsureInitialized();
            return PortAudio.DefaultOutputDevice != PortAudio.NoDevice;
        }
        catch (Exception ex)
        {
            Log.PortAudioOutputDeviceCheckFailed(ex);
            return false;
        }
    }

    public async Task PlayAsync(float[] samples, int sampleRate, CancellationToken ct)
    {
        EnsureInitialized();

        int outDev = ResolveOutputDevice(_preferences.AudioOutputDevice);
        if (outDev == PortAudio.NoDevice)
        {
            return;
        }

        DeviceInfo devInfo = PortAudio.GetDeviceInfo(outDev);
        var outParams = new StreamParameters
        {
            device = outDev,
            channelCount = 1,
            sampleFormat = SampleFormat.Float32,
            suggestedLatency = devInfo.defaultLowOutputLatency,
            hostApiSpecificStreamInfo = IntPtr.Zero,
        };

        int cursor = 0;
        StreamCallbackResult Callback(
            IntPtr input,
            IntPtr output,
            uint frameCount,
            ref StreamCallbackTimeInfo timeInfo,
            StreamCallbackFlags statusFlags,
            IntPtr userData
        )
        {
            if (ct.IsCancellationRequested)
            {
                ZeroFill(output, (int)frameCount);
                return StreamCallbackResult.Complete;
            }

            int remaining = samples.Length - cursor;
            int toCopy = (int)Math.Min(frameCount, remaining);
            if (toCopy > 0)
            {
                Marshal.Copy(samples, cursor, output, toCopy);
                cursor += toCopy;
            }

            if (toCopy < frameCount)
            {
                nint zeroDest = IntPtr.Add(output, toCopy * sizeof(float));
                ZeroFill(zeroDest, (int)frameCount - toCopy);
                return StreamCallbackResult.Complete;
            }

            return StreamCallbackResult.Continue;
        }

        using var stream = new PortAudioSharp.Stream(
            inParams: null,
            outParams: outParams,
            sampleRate: sampleRate,
            framesPerBuffer: 0,
            streamFlags: StreamFlags.ClipOff,
            callback: Callback,
            userData: IntPtr.Zero
        );

        stream.Start();
        try
        {
            var duration = TimeSpan.FromSeconds(samples.Length / (double)sampleRate + 0.3);
            await Task.Delay(duration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            try
            {
                stream.Stop();
            }
            catch
            {
                // Shutdown is best-effort; the stream is disposed immediately after.
            }
        }
    }

    private static void EnsureInitialized()
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                return;
            }

            PortAudio.Initialize();
            _initialized = true;
        }
    }

    private static int ResolveOutputDevice(string preferred)
    {
        if (string.IsNullOrWhiteSpace(preferred))
        {
            return PortAudio.DefaultOutputDevice;
        }

        // Match by exact name first, then fall back to a case-insensitive substring match so users
        // can type "Headset" and get "Realtek USB Audio Headset" without copy-pasting the full name.
        for (int i = 0; i < PortAudio.DeviceCount; i++)
        {
            DeviceInfo info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels > 0 && string.Equals(info.name, preferred, StringComparison.Ordinal))
            {
                return i;
            }
        }

        for (int i = 0; i < PortAudio.DeviceCount; i++)
        {
            DeviceInfo info = PortAudio.GetDeviceInfo(i);
            if (info.maxOutputChannels > 0 && info.name.Contains(preferred, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        Log.PreferredOutputDeviceNotFoundFalling(preferred);
        return PortAudio.DefaultOutputDevice;
    }

    private static void ZeroFill(IntPtr dest, int floatCount)
    {
        float[] zeros = new float[floatCount];
        Marshal.Copy(zeros, 0, dest, floatCount);
    }
}

internal static partial class PilotVoiceServiceLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Pilot voice warm-up cancelled")]
    internal static partial void PilotVoiceWarmUpCancelled(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pilot voice warm-up failed; the first transmission retries the load")]
    internal static partial void PilotVoiceWarmUpFailedThe(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "[Pilot TTS] {Callsign} source={SourceKind} speaker={SpeakerId}: {Text}")]
    internal static partial void PilotTTSSourceSpeaker(this ILogger logger, string callsign, string sourceKind, int speakerId, string text);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to speak pilot transmission for {Callsign}")]
    internal static partial void FailedToSpeakPilotTransmissionFor(this ILogger logger, Exception ex, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Synthesized pilot voice for {Callsign}: sid={Sid}, speed={Speed}, samples={Samples}, "
            + "sampleRate={SampleRate}, latencyMs={LatencyMs}"
    )]
    internal static partial void SynthesizedPilotVoiceForSidSpeed(
        this ILogger logger,
        string callsign,
        int sid,
        float speed,
        int samples,
        int sampleRate,
        long latencyMs
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "Pilot voice pack is not installed; pilot voice remains silent.")]
    internal static partial void PilotVoicePackIsNotInstalled(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pilot voice pack at {VoiceDir} is incomplete.")]
    internal static partial void PilotVoicePackAtIsIncomplete(this ILogger logger, string voiceDir);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded pilot voice pack from {VoiceDir}; sample rate {SampleRate} Hz.")]
    internal static partial void LoadedPilotVoicePackFromSample(this ILogger logger, string voiceDir, int sampleRate);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Pilot voice prewarm failed.")]
    internal static partial void PilotVoicePrewarmFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PortAudio output device check failed.")]
    internal static partial void PortAudioOutputDeviceCheckFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preferred output device '{Preferred}' not found; falling back to default")]
    internal static partial void PreferredOutputDeviceNotFoundFalling(this ILogger logger, string preferred);
}

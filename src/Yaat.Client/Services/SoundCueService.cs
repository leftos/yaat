using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Yaat.Sim;

namespace Yaat.Client.Services;

/// <summary>Where a cue's sound comes from: a shipped sound id, or <see cref="SoundCueCatalog.OwnFileId"/> and a WAV file.</summary>
/// <param name="SoundId">A shipped sound id, or <see cref="SoundCueCatalog.OwnFileId"/>.</param>
/// <param name="FilePath">The user's own WAV file, used when <paramref name="SoundId"/> is <see cref="SoundCueCatalog.OwnFileId"/>.</param>
public readonly record struct SoundCueSource(string SoundId, string? FilePath);

/// <summary>The cue settings the service plays with: each cue's switch and source, and the shared volume (0-100).</summary>
/// <param name="SayEnabled">The SAY cue's switch.</param>
/// <param name="Say">The SAY cue's sound.</param>
/// <param name="WarningEnabled">The WRN cue's switch.</param>
/// <param name="Warning">The WRN cue's sound.</param>
/// <param name="Volume">The shared cue volume, 0-100.</param>
public readonly record struct SoundCuePreferences(bool SayEnabled, SoundCueSource Say, bool WarningEnabled, SoundCueSource Warning, int Volume)
{
    /// <summary>The cue settings saved in <paramref name="preferences"/>.</summary>
    /// <param name="preferences">The user's preferences.</param>
    /// <returns>The settings.</returns>
    public static SoundCuePreferences From(UserPreferences preferences) =>
        new(
            preferences.SoundCueSayEnabled,
            new SoundCueSource(preferences.SoundCueSaySound, preferences.SoundCueSayFile),
            preferences.SoundCueWarningEnabled,
            new SoundCueSource(preferences.SoundCueWarningSound, preferences.SoundCueWarningFile),
            preferences.SoundCueVolume
        );

    /// <summary>Whether <paramref name="cue"/>'s switch is on.</summary>
    /// <param name="cue">The cue.</param>
    /// <returns>True when the cue is on.</returns>
    public bool IsEnabled(SoundCue cue) => cue == SoundCue.Say ? SayEnabled : WarningEnabled;

    /// <summary>The source <paramref name="cue"/> plays.</summary>
    /// <param name="cue">The cue.</param>
    /// <returns>The cue's source.</returns>
    public SoundCueSource SourceFor(SoundCue cue) => cue == SoundCue.Say ? Say : Warning;
}

/// <summary>The audio output a cue's samples go to: mono float samples at the given rate.</summary>
public interface ISoundCueOutput
{
    /// <summary>Plays mono float samples at <paramref name="sampleRate"/>.</summary>
    /// <param name="samples">The mono samples, -1 to 1.</param>
    /// <param name="sampleRate">The samples' rate in Hz.</param>
    /// <returns>A task that ends when playback ends.</returns>
    Task PlayAsync(float[] samples, int sampleRate);
}

/// <summary>The real cue output: the pilot voice's PortAudio player on the configured output device, off the calling thread.</summary>
internal sealed class PortAudioSoundCueOutput(UserPreferences preferences) : ISoundCueOutput
{
    private readonly PortAudioFloatPlayer _player = new(preferences);

    // PlayAsync initializes PortAudio and opens the device before its first await, so it starts on the thread pool.
    public Task PlayAsync(float[] samples, int sampleRate) => Task.Run(() => _player.PlayAsync(samples, sampleRate, CancellationToken.None));
}

/// <summary>
/// Plays the SAY and WRN sound cues. Each cue's source is a shipped sound (embedded WAV) or the user's own WAV file, decoded
/// once per source to mono float samples at the file's own rate, scaled by the cue volume and played fire-and-forget. A cue
/// that started less than <see cref="CoalesceWindow"/> earlier is dropped, each cue timed on its own. An own file that is
/// missing, unreadable, not a WAV or longer than <see cref="MaxDuration"/> falls back to the cue's default sound and logs a
/// Warning once per path; own files are cached by path and last-write time, failures too. An unknown sound id falls back to
/// the default too. Playback is best-effort: every failure is logged at Warning and never thrown.
/// </summary>
public sealed class SoundCueService
{
    /// <summary>A cue repeated within this window of the same cue's last start is dropped.</summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(500);

    /// <summary>The longest WAV a cue plays; a longer own file is rejected like a non-WAV and the cue's default plays.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(5);

    // SimLog rather than AppLog so tests can capture its warnings; AppLog shares the same logger factory.
    private static readonly ILogger Log = SimLog.CreateLogger(nameof(SoundCueService));

    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid IeeeFloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    private readonly Func<SoundCuePreferences> _settings;
    private readonly TimeProvider _time;
    private readonly ISoundCueOutput _output;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DecodedSound> _decoded = new(StringComparer.Ordinal);
    private readonly Dictionary<OwnFileKey, DecodedSound?> _ownFiles = [];
    private readonly HashSet<string> _warnedPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<SoundCue, DateTimeOffset> _lastStart = [];
    private int _ownFileReads;

    /// <summary>Creates a service that plays with the settings saved in <paramref name="preferences"/>, read at each play.</summary>
    /// <param name="preferences">The user's preferences.</param>
    /// <param name="time">The clock the coalescing window is timed on.</param>
    /// <param name="output">Where the samples play.</param>
    public SoundCueService(UserPreferences preferences, TimeProvider time, ISoundCueOutput output)
        : this(() => SoundCuePreferences.From(preferences), time, output) { }

    internal SoundCueService(Func<SoundCuePreferences> settings, TimeProvider time, ISoundCueOutput output)
    {
        _settings = settings;
        _time = time;
        _output = output;
    }

    /// <summary>Creates the app's service: the saved settings, the system clock and the PortAudio output.</summary>
    /// <param name="preferences">The user's preferences.</param>
    /// <returns>The service.</returns>
    public static SoundCueService CreateDefault(UserPreferences preferences) => new(preferences, TimeProvider.System, OutputFactory(preferences));

    /// <summary>
    /// Builds the output <see cref="CreateDefault"/> plays through: the PortAudio output in the app. A test assembly installs
    /// a silent output once at load, so the view models its tests build never open an audio device.
    /// </summary>
    internal static Func<UserPreferences, ISoundCueOutput> OutputFactory { get; set; } = preferences => new PortAudioSoundCueOutput(preferences);

    /// <summary>How many times an own WAV file was opened and decoded; a test seam for the own-file cache.</summary>
    internal int OwnFileReads => Volatile.Read(ref _ownFileReads);

    /// <summary>How many own-file cache entries <paramref name="path"/> has; a test seam for the cache's pruning.</summary>
    internal int CachedOwnFileEntries(string path)
    {
        string fullPath = Path.GetFullPath(path);
        lock (_lock)
        {
            return _ownFiles.Keys.Count(k => string.Equals(k.FullPath, fullPath, StringComparison.Ordinal));
        }
    }

    /// <summary>Plays <paramref name="cue"/> with the saved settings, unless its switch is off or it played moments ago.</summary>
    /// <param name="cue">The cue.</param>
    public void Play(SoundCue cue)
    {
        SoundCuePreferences settings = _settings();
        if (!settings.IsEnabled(cue) || !TryClaimWindow(cue))
        {
            return;
        }

        Start(cue, settings.SourceFor(cue), settings.Volume);
    }

    /// <summary>Plays <paramref name="source"/> as <paramref name="cue"/> would, whatever the switch and the coalescing window say.</summary>
    /// <param name="cue">The cue whose default stands in when the source cannot play.</param>
    /// <param name="source">The sound to play.</param>
    /// <param name="volume">The volume, 0-100.</param>
    public void Preview(SoundCue cue, SoundCueSource source, int volume) => Start(cue, source, volume);

    private bool TryClaimWindow(SoundCue cue)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_lastStart.TryGetValue(cue, out DateTimeOffset last) && ((now - last) < CoalesceWindow))
            {
                return false;
            }

            _lastStart[cue] = now;
            return true;
        }
    }

    private void Start(SoundCue cue, SoundCueSource source, int volume)
    {
        int clamped = Math.Clamp(volume, 0, 100);
        if (clamped == 0)
        {
            return;
        }

        try
        {
            DecodedSound sound = Resolve(cue, source);
            float gain = clamped / 100f;
            float[] scaled = [.. sound.Samples.Select(s => s * gain)];
            _ = PlayObservedAsync(cue, scaled, sound.SampleRate);
        }
        catch (Exception ex)
        {
            Log.FailedToPlayTheSoundCue(ex, cue);
        }
    }

    private async Task PlayObservedAsync(SoundCue cue, float[] samples, int sampleRate)
    {
        try
        {
            await _output.PlayAsync(samples, sampleRate).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.FailedToPlayTheSoundCue(ex, cue);
        }
    }

    private DecodedSound Resolve(SoundCue cue, SoundCueSource source)
    {
        if (string.Equals(source.SoundId, SoundCueCatalog.OwnFileId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(source.FilePath))
        {
            DecodedSound? own = TryLoadOwnFile(source.FilePath);
            if (own is not null)
            {
                return own;
            }
        }

        string id = SoundCueCatalog.IsShipped(cue, source.SoundId) ? source.SoundId : SoundCueCatalog.DefaultId(cue);
        return LoadShipped(id);
    }

    // Own files are cached by full path and last-write time, a failure too (as null): a file that cannot play is not read
    // again on every cue, and a file overwritten in place is.
    private DecodedSound? TryLoadOwnFile(string path)
    {
        OwnFileKey key;
        try
        {
            string fullPath = Path.GetFullPath(path);
            key = new OwnFileKey(fullPath, File.GetLastWriteTimeUtc(fullPath));
        }
        catch (Exception ex)
        {
            WarnOnce(path, ex);
            return null;
        }

        lock (_lock)
        {
            if (_ownFiles.TryGetValue(key, out DecodedSound? cached))
            {
                return cached;
            }
        }

        DecodedSound? sound = ReadOwnFile(path, key.FullPath);
        lock (_lock)
        {
            // A file overwritten in place leaves its older (path, last-write) entries behind; drop them so the cache stays one per path.
            foreach (OwnFileKey stale in _ownFiles.Keys.Where(k => string.Equals(k.FullPath, key.FullPath, StringComparison.Ordinal)).ToList())
            {
                _ownFiles.Remove(stale);
            }

            _ownFiles[key] = sound;
        }

        return sound;
    }

    private DecodedSound? ReadOwnFile(string path, string fullPath)
    {
        try
        {
            Interlocked.Increment(ref _ownFileReads);
            using FileStream stream = File.OpenRead(fullPath);
            return Decode(stream);
        }
        catch (Exception ex)
        {
            WarnOnce(path, ex);
            return null;
        }
    }

    private void WarnOnce(string path, Exception ex)
    {
        bool first;
        lock (_lock)
        {
            first = _warnedPaths.Add(path);
        }

        if (first)
        {
            Log.SoundCueFileCouldNotBe(ex, path);
        }
    }

    private DecodedSound LoadShipped(string id)
    {
        string key = "res:" + id;
        if (TryGetCached(key, out DecodedSound? cached))
        {
            return cached;
        }

        using Stream stream =
            typeof(SoundCueService).Assembly.GetManifestResourceStream(SoundCueCatalog.ResourceName(id))
            ?? throw new InvalidOperationException($"The shipped sound '{id}' is not embedded.");
        return Cache(key, Decode(stream));
    }

    private bool TryGetCached(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DecodedSound? sound)
    {
        lock (_lock)
        {
            return _decoded.TryGetValue(key, out sound);
        }
    }

    private DecodedSound Cache(string key, DecodedSound sound)
    {
        lock (_lock)
        {
            _decoded[key] = sound;
        }

        return sound;
    }

    /// <summary>
    /// Decodes a PCM or IEEE-float WAV, plain or WAVE_FORMAT_EXTENSIBLE, to mono float samples (channels averaged) at the
    /// file's own rate. Reads at most <see cref="MaxDuration"/> plus one frame, and rejects a longer file.
    /// </summary>
    internal static DecodedSound Decode(Stream stream)
    {
        using var reader = new WaveFileReader(stream);
        int maxFrames = (int)(reader.WaveFormat.SampleRate * MaxDuration.TotalSeconds);
        List<float> mono = ReadMono(ToSampleProvider(reader), reader.WaveFormat.Channels, maxFrames);
        if (mono.Count > maxFrames)
        {
            throw new InvalidDataException($"The WAV file is longer than {MaxDuration.TotalSeconds:0} seconds.");
        }

        if (mono.Count == 0)
        {
            throw new InvalidDataException("The WAV file holds no samples.");
        }

        return new DecodedSound([.. mono], reader.WaveFormat.SampleRate);
    }

    // At most maxFrames + 1 frames, so a file one frame too long is told apart without reading the rest of it.
    private static List<float> ReadMono(ISampleProvider provider, int channels, int maxFrames)
    {
        var mono = new List<float>();
        float[] buffer = new float[channels * 4096];
        while (mono.Count <= maxFrames)
        {
            int read = provider.Read(buffer, 0, Math.Min(buffer.Length, (maxFrames + 1 - mono.Count) * channels));
            if (read <= 0)
            {
                break;
            }

            for (int frame = 0; (frame + channels) <= read; frame += channels)
            {
                mono.Add(Average(buffer, frame, channels));
            }
        }

        return mono;
    }

    // NAudio's ToSampleProvider rejects WAVE_FORMAT_EXTENSIBLE, so an extensible PCM or 32-bit IEEE-float file is read as the
    // plain format of the same rate, bit depth and channel count; any other sub-format or float depth is not a WAV a cue plays.
    private static ISampleProvider ToSampleProvider(WaveFileReader reader)
    {
        WaveFormat format = reader.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Extensible)
        {
            return reader.ToSampleProvider();
        }

        Guid subFormat = SubFormatOf(format);
        WaveFormat plain =
            subFormat == PcmSubFormat ? new WaveFormat(format.SampleRate, format.BitsPerSample, format.Channels)
            : (subFormat == IeeeFloatSubFormat) && (format.BitsPerSample == 32)
                ? WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, format.Channels)
            : throw new InvalidDataException(
                $"The WAV file's extensible sub-format {subFormat} at {format.BitsPerSample} bits is neither PCM nor 32-bit IEEE float."
            );
        return new RawSourceWaveStream(reader, plain).ToSampleProvider();
    }

    // The sub-format GUID is bytes 6-21 of an extensible format's extra data, after the valid bits and the channel mask.
    private static Guid SubFormatOf(WaveFormat format) =>
        format switch
        {
            WaveFormatExtensible extensible => extensible.SubFormat,
            WaveFormatExtraData { ExtraData.Length: >= 22 } extra => new Guid(extra.ExtraData.AsSpan(6, 16)),
            _ => Guid.Empty,
        };

    private static float Average(float[] buffer, int start, int count)
    {
        float sum = 0f;
        for (int i = 0; i < count; i++)
        {
            sum += buffer[start + i];
        }

        return sum / count;
    }

    internal sealed record DecodedSound(float[] Samples, int SampleRate);

    private readonly record struct OwnFileKey(string FullPath, DateTime LastWriteUtc);
}

internal static partial class SoundCueServiceLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to play the {Cue} sound cue")]
    internal static partial void FailedToPlayTheSoundCue(this ILogger logger, Exception ex, SoundCue cue);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sound cue file {Path} could not be played; the cue's default sound plays instead")]
    internal static partial void SoundCueFileCouldNotBe(this ILogger logger, Exception ex, string path);
}

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NAudio.Wave;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Tests;

/// <summary>
/// The sound cue service against a fake output and a fake clock: the shipped sounds decode, a cue repeated inside the
/// coalescing window is dropped, an own file that cannot be read falls back to the cue's default and logs, and Preview
/// plays whatever the switches and the window say.
/// </summary>
public sealed class SoundCueServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "yaat-sound-cue-" + Guid.NewGuid().ToString("N"));

    private static readonly SoundCueSource SayDefault = new(UserPreferences.SoundCueSayDefault, null);
    private static readonly SoundCueSource WarningDefault = new(UserPreferences.SoundCueWarningDefault, null);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeOutput _output = new();

    [Fact]
    public void Play_DefaultSay_PlaysTheShippedSound()
    {
        Service(Settings()).Play(SoundCue.Say);

        (float[] samples, int rate) = Assert.Single(_output.Plays);
        Assert.NotEmpty(samples);
        Assert.Equal(44100, rate);
    }

    [Fact]
    public void Play_DefaultWarning_PlaysTheShippedSound()
    {
        Service(Settings()).Play(SoundCue.Warning);

        (float[] samples, int rate) = Assert.Single(_output.Plays);
        Assert.NotEmpty(samples);
        Assert.Equal(44100, rate);
    }

    [Fact]
    public void Play_SameCue499MsApart_PlaysOnce()
    {
        SoundCueService service = Service(Settings());

        service.Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromMilliseconds(499));
        service.Play(SoundCue.Say);

        Assert.Single(_output.Plays);
    }

    [Fact]
    public void Play_SameCue500MsApart_PlaysTwice()
    {
        SoundCueService service = Service(Settings());

        service.Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromMilliseconds(500));
        service.Play(SoundCue.Say);

        Assert.Equal(2, _output.Plays.Count);
    }

    [Fact]
    public void Play_SayAndWarningAtTheSameInstant_PlaysBoth()
    {
        SoundCueService service = Service(Settings());

        service.Play(SoundCue.Say);
        service.Play(SoundCue.Warning);

        Assert.Equal(2, _output.Plays.Count);
    }

    [Fact]
    public void Play_VolumeZero_DoesNotPlay()
    {
        Service(Settings() with { Volume = 0 }).Play(SoundCue.Say);

        Assert.Empty(_output.Plays);
    }

    [Fact]
    public void Play_ScalesSamplesByVolume()
    {
        Service(Settings() with { Volume = 100 }).Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings() with { Volume = 50 }).Play(SoundCue.Say);

        float[] full = _output.Plays[0].Samples;
        float[] half = _output.Plays[1].Samples;
        Assert.Equal(full.Length, half.Length);
        Assert.Equal(full.Max(Math.Abs) * 0.5f, half.Max(Math.Abs), 4);
    }

    [Fact]
    public void Play_Disabled_DoesNotPlay()
    {
        Service(Settings() with { SayEnabled = false }).Play(SoundCue.Say);

        Assert.Empty(_output.Plays);
    }

    [Fact]
    public void Play_MissingOwnFile_PlaysTheDefaultAndLogs()
    {
        string missing = Path.Combine(Path.GetTempPath(), "yaat-sound-cue-" + Guid.NewGuid().ToString("N") + ".wav");
        using var capture = new CapturingLoggerFactory();
        SimLog.InitializeForTest(capture);

        Service(Settings() with { Say = new SoundCueSource(SoundCueCatalog.OwnFileId, missing) }).Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings()).Play(SoundCue.Say);

        Assert.Equal(2, _output.Plays.Count);
        Assert.Equal(_output.Plays[1].Samples, _output.Plays[0].Samples);
        Assert.Contains(capture.Warnings, w => w.Contains(missing, StringComparison.Ordinal));
    }

    [Fact]
    public void Play_OwnFileThatIsNotAWav_PlaysTheDefault()
    {
        string notWav = Path.Combine(Path.GetTempPath(), "yaat-sound-cue-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllText(notWav, "not a wav file");
        try
        {
            Service(Settings() with { Warning = new SoundCueSource(SoundCueCatalog.OwnFileId, notWav) }).Play(SoundCue.Warning);
            _time.Advance(TimeSpan.FromSeconds(1));
            Service(Settings()).Play(SoundCue.Warning);

            Assert.Equal(_output.Plays[1].Samples, _output.Plays[0].Samples);
        }
        finally
        {
            File.Delete(notWav);
        }
    }

    [Fact]
    public void Play_UnknownSoundId_PlaysTheDefault()
    {
        Service(Settings() with { Say = new SoundCueSource("no-such-sound", null) }).Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings()).Play(SoundCue.Say);

        Assert.Equal(2, _output.Plays.Count);
        Assert.Equal(_output.Plays[1].Samples, _output.Plays[0].Samples);
    }

    [Fact]
    public void Play_AnotherShippedSound_PlaysThatSound()
    {
        Service(Settings() with { Say = new SoundCueSource("say-glass-tick", null) }).Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings()).Play(SoundCue.Say);

        Assert.NotEqual(_output.Plays[1].Samples.Length, _output.Plays[0].Samples.Length);
    }

    [Fact]
    public void Preview_IgnoresTheEnabledSwitchAndTheCoalescingWindow()
    {
        SoundCueService service = Service(Settings() with { SayEnabled = false });

        service.Preview(SoundCue.Say, SayDefault, 60);
        service.Preview(SoundCue.Say, SayDefault, 60);

        Assert.Equal(2, _output.Plays.Count);
    }

    [Fact]
    public void Catalog_ListsThreeShippedSoundsPerCue_EachEmbedded()
    {
        foreach (SoundCue cue in Enum.GetValues<SoundCue>())
        {
            IReadOnlyList<SoundCueSound> sounds = SoundCueCatalog.For(cue);
            Assert.Equal(3, sounds.Count);
            Assert.Equal(SoundCueCatalog.DefaultId(cue), sounds[0].Id);
            Assert.All(sounds, s => Assert.NotNull(typeof(SoundCueService).Assembly.GetManifestResourceStream(SoundCueCatalog.ResourceName(s.Id))));
        }
    }

    [Fact]
    public void Decode_StereoFloat48k_DownmixesToMonoAtTheFileRate()
    {
        string path = WriteWav(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), 4800, (_, channel) => channel == 0 ? 1f : 0f);

        SoundCueService.DecodedSound sound = DecodeFile(path);

        Assert.Equal(48000, sound.SampleRate);
        Assert.Equal(4800, sound.Samples.Length);
        Assert.All(sound.Samples, s => Assert.Equal(0.5f, s, 4));
    }

    [Fact]
    public void Decode_Pcm24BitMono_Decodes()
    {
        string path = WriteWav(new WaveFormat(44100, 24, 1), 4410, (_, _) => 0.5f);

        SoundCueService.DecodedSound sound = DecodeFile(path);

        Assert.Equal(4410, sound.Samples.Length);
        Assert.All(sound.Samples, s => Assert.Equal(0.5f, s, 3));
    }

    [Fact]
    public void Decode_Extensible24BitStereo_Decodes()
    {
        string path = WriteWav(new WaveFormatExtensible(44100, 24, 2), 4410, (_, _) => 0.5f);

        SoundCueService.DecodedSound sound = DecodeFile(path);

        Assert.Equal(44100, sound.SampleRate);
        Assert.Equal(4410, sound.Samples.Length);
        Assert.All(sound.Samples, s => Assert.Equal(0.5f, s, 3));
    }

    [Fact]
    public void Play_TwoOwnFilesInARow_PlaysEachFilesSamples()
    {
        string quiet = WriteWav(WaveFormat.CreateIeeeFloatWaveFormat(44100, 1), 441, (_, _) => 0.25f);
        string loud = WriteWav(WaveFormat.CreateIeeeFloatWaveFormat(44100, 1), 441, (_, _) => 0.75f);
        SoundCuePreferences current = OwnSay(quiet);
        var service = new SoundCueService(() => current, _time, _output);

        service.Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        current = OwnSay(loud);
        service.Play(SoundCue.Say);

        Assert.All(_output.Plays[0].Samples, s => Assert.Equal(0.25f, s, 4));
        Assert.All(_output.Plays[1].Samples, s => Assert.Equal(0.75f, s, 4));
    }

    [Fact]
    public void Play_OwnFileLongerThanFiveSeconds_PlaysTheDefault_WarnsOnceAndReadsOnce()
    {
        string path = WriteWav(new WaveFormat(8000, 16, 1), 8000 * 6, (_, _) => 0.25f);
        using var capture = new CapturingLoggerFactory();
        SimLog.InitializeForTest(capture);
        SoundCueService service = Service(OwnSay(path));

        service.Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        service.Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings() with { Volume = 100 }).Play(SoundCue.Say);

        Assert.Equal(3, _output.Plays.Count);
        Assert.Equal(_output.Plays[2].Samples, _output.Plays[0].Samples);
        Assert.Equal(_output.Plays[2].Samples, _output.Plays[1].Samples);
        Assert.Single(capture.Warnings, w => w.Contains(path, StringComparison.Ordinal));
        Assert.Equal(1, service.OwnFileReads);
    }

    [Fact]
    public void Play_OwnFileOverwrittenInPlace_PlaysTheNewSamples()
    {
        string path = WriteWav(WaveFormat.CreateIeeeFloatWaveFormat(44100, 1), 441, (_, _) => 0.25f);
        SoundCueService service = Service(OwnSay(path));
        service.Play(SoundCue.Say);

        DateTime written = File.GetLastWriteTimeUtc(path);
        WriteWavTo(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 1), 441, (_, _) => 0.75f);
        File.SetLastWriteTimeUtc(path, written.AddSeconds(10));
        _time.Advance(TimeSpan.FromSeconds(1));
        service.Play(SoundCue.Say);

        Assert.All(_output.Plays[0].Samples, s => Assert.Equal(0.25f, s, 4));
        Assert.All(_output.Plays[1].Samples, s => Assert.Equal(0.75f, s, 4));
        Assert.Equal(1, service.CachedOwnFileEntries(path));
    }

    [Fact]
    public void Decode_ExtensibleFloat32Stereo_Decodes()
    {
        string path = WriteExtensibleFloat(48000, 2, 32, 4800, channel => channel == 0 ? 1.0 : 0.0);

        SoundCueService.DecodedSound sound = DecodeFile(path);

        Assert.Equal(48000, sound.SampleRate);
        Assert.Equal(4800, sound.Samples.Length);
        Assert.All(sound.Samples, s => Assert.Equal(0.5f, s, 4));
    }

    [Fact]
    public void Play_ExtensibleFloat64OwnFile_PlaysTheDefaultAndWarns()
    {
        string path = WriteExtensibleFloat(44100, 1, 64, 441, _ => 0.25);
        using var capture = new CapturingLoggerFactory();
        SimLog.InitializeForTest(capture);

        Service(OwnSay(path)).Play(SoundCue.Say);
        _time.Advance(TimeSpan.FromSeconds(1));
        Service(Settings() with { Volume = 100 }).Play(SoundCue.Say);

        Assert.Equal(2, _output.Plays.Count);
        Assert.Equal(_output.Plays[1].Samples, _output.Plays[0].Samples);
        Assert.Single(capture.Warnings, w => w.Contains(path, StringComparison.Ordinal));
    }

    // A WAVE_FORMAT_EXTENSIBLE file with the IEEE-float sub-format, written by hand: NAudio's writer cannot write 64-bit float.
    private string WriteExtensibleFloat(int sampleRate, int channels, int bits, int frames, Func<int, double> sample)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".wav");
        int blockAlign = channels * bits / 8;
        int dataBytes = frames * blockAlign;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8);
        writer.Write(4 + (8 + 40) + (8 + dataBytes));
        writer.Write("WAVEfmt "u8);
        writer.Write(40);
        writer.Write((ushort)0xFFFE);
        writer.Write((ushort)channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * blockAlign);
        writer.Write((ushort)blockAlign);
        writer.Write((ushort)bits);
        writer.Write((ushort)22);
        writer.Write((ushort)bits);
        writer.Write((1 << channels) - 1);
        writer.Write(new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray());
        writer.Write("data"u8);
        writer.Write(dataBytes);
        for (int frame = 0; frame < frames; frame++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                WriteFloatSample(writer, bits, sample(channel));
            }
        }

        return path;
    }

    private static void WriteFloatSample(BinaryWriter writer, int bits, double value)
    {
        if (bits == 64)
        {
            writer.Write(value);
        }
        else
        {
            writer.Write((float)value);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static SoundCuePreferences OwnSay(string path) =>
        Settings() with
        {
            Say = new SoundCueSource(SoundCueCatalog.OwnFileId, path),
            Volume = 100,
        };

    private static SoundCueService.DecodedSound DecodeFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return SoundCueService.Decode(stream);
    }

    private string WriteWav(WaveFormat format, int frames, Func<int, int, float> sample)
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".wav");
        WriteWavTo(path, format, frames, sample);
        return path;
    }

    private static void WriteWavTo(string path, WaveFormat format, int frames, Func<int, int, float> sample)
    {
        using var writer = new WaveFileWriter(path, format);
        for (int frame = 0; frame < frames; frame++)
        {
            for (int channel = 0; channel < format.Channels; channel++)
            {
                writer.WriteSample(sample(frame, channel));
            }
        }
    }

    private static SoundCuePreferences Settings() =>
        new(SayEnabled: true, Say: SayDefault, WarningEnabled: true, Warning: WarningDefault, Volume: UserPreferences.SoundCueVolumeDefault);

    private SoundCueService Service(SoundCuePreferences settings) => new(() => settings, _time, _output);

    private sealed class FakeOutput : ISoundCueOutput
    {
        public List<(float[] Samples, int SampleRate)> Plays { get; } = [];

        public Task PlayAsync(float[] samples, int sampleRate)
        {
            Plays.Add((samples, sampleRate));
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public List<string> Warnings { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Warnings);

        public void AddProvider(ILoggerProvider provider) { }

        public void Dispose() { }

        private sealed class CapturingLogger(List<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            )
            {
                if (logLevel >= LogLevel.Warning)
                {
                    sink.Add(formatter(state, exception));
                }
            }
        }
    }
}

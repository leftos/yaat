using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;
using Yaat.Client.Services;
using Yaat.Sim.Speech;
using Yaat.Sim.Speech.Context;

namespace Yaat.Client.Tests;

/// <summary>
/// Tests for <see cref="SpeechSampleStore"/> — the disk-backed ring buffer that holds opt-in
/// speech samples. Covers basic CRUD, FIFO eviction when the MB cap is breached, rescan
/// idempotency, and round-trip integrity of an exported <c>.yaat-speech-sample.zip</c>.
/// Uses an explicit temp directory rather than YaatPaths so tests don't depend on global env.
/// </summary>
public sealed class SpeechSampleStoreTests : IDisposable
{
    private static readonly JsonSerializerOptions CamelCaseEnumStringJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "yaat-sst-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException) { }
        }
    }

    private static SpeechSession MakeSession(DateTime ts, string transcript = "test transcript", string? canonical = "FH 270")
    {
        var trace = new SpeechSessionTrace(
            RawTranscript: transcript,
            CallsignStrippedTranscript: transcript,
            CallsignExtracted: null,
            Rule: new RuleMapperTrace("fly heading 270", null, ["fly heading {hdg}"], canonical, null),
            ActiveCallsigns: ["N123AB"],
            ProgrammedFixes: ["KOAK"],
            AvailableRunwaysByAirport: new Dictionary<string, IReadOnlyList<string>> { ["KOAK"] = ["28R", "28L"] },
            TaxiwayNames: ["A", "B"],
            AircraftDestinations: new Dictionary<string, string> { ["N123AB"] = "KOAK" },
            Mode: null,
            NBest: null,
            DecodeState: null,
            BestGuess: null,
            DecodeMs: null,
            DecodeError: null
        );
        return new SpeechSession(
            TimestampUtc: ts,
            SampleCount: 16000,
            AudioDurationSeconds: 1.0,
            Transcript: transcript,
            CanonicalCommand: canonical,
            TranscribeElapsedMs: 200,
            MapElapsedMs: 5,
            TotalElapsedMs: 210,
            Outcome: canonical is null ? SpeechSessionOutcome.NoMappingFound : SpeechSessionOutcome.CommandAccepted,
            ErrorMessage: null
        )
        {
            Trace = trace,
        };
    }

    /// <summary>Synthesize N seconds of silence at 16 kHz to size-tune the on-disk WAV per test.</summary>
    private static float[] MakeAudio(double seconds) => new float[(int)(seconds * 16000)];

    private static UserPreferences MakePrefs(int capMb)
    {
        var prefs = new UserPreferences();
        prefs.SetSpeechSampleSettings(enabled: true, maxMb: capMb);
        return prefs;
    }

    [Fact]
    public void Add_Persists_Audio_And_Session_Json()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id = store.Add(MakeSession(DateTime.UtcNow), MakeAudio(0.5), queueForUpload: false);
        Assert.NotNull(id);
        Assert.Single(store.Entries);

        string folder = Path.Combine(_root, id!);
        Assert.True(File.Exists(Path.Combine(folder, "audio.wav")), "audio.wav should be written");
        Assert.True(File.Exists(Path.Combine(folder, "session.json")), "session.json should be written");

        SpeechSampleEntry entry = store.Entries[0];
        Assert.Equal(id, entry.Id);
        Assert.Equal(id, entry.Session.SampleId);
        Assert.True(entry.TotalBytes > 0);
    }

    [Fact]
    public void Stored_Session_With_A_Retired_Trace_Key_Loads_And_A_New_Session_Has_No_Such_Key()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string id = store.Add(MakeSession(DateTime.UtcNow), MakeAudio(0.2), queueForUpload: false)!;
        string sessionPath = Path.Combine(_root, id, "session.json");
        JsonNode session = JsonNode.Parse(File.ReadAllText(sessionPath))!;
        JsonObject trace = session["trace"]!.AsObject();
        Assert.False(trace.ContainsKey("whisperBiasingPrompt"), "a session written now must not carry the retired key");

        trace["whisperBiasingPrompt"] = "callsigns: N123AB";
        File.WriteAllText(sessionPath, session.ToJsonString());
        var rescanned = new SpeechSampleStore(MakePrefs(50), _root, a => a());

        Assert.Equal("test transcript", Assert.Single(rescanned.Entries).Session.Trace!.RawTranscript);
    }

    [Fact]
    public void Add_Rejects_Empty_Audio_Buffer()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id = store.Add(MakeSession(DateTime.UtcNow), audioSamples: [], queueForUpload: false);
        Assert.Null(id);
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void Eviction_Drops_Oldest_Folders_When_Cap_Exceeded()
    {
        // 1 MB cap is the floor we can hit reliably with short WAVs. Each 5-second WAV at 16 kHz
        // mono int16 is ~160 KB → headroom for ~6 entries before eviction kicks in. We add 10 with
        // monotonically increasing timestamps and expect the oldest to be evicted first.
        var store = new SpeechSampleStore(MakePrefs(capMb: 1), _root, a => a());
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 10; i++)
        {
            store.Add(MakeSession(baseTime.AddSeconds(i)), MakeAudio(5), queueForUpload: false);
        }

        Assert.True(store.Entries.Count < 10, "Some entries should have been evicted under the 1 MB cap.");
        Assert.True(store.TotalBytes <= store.MaxBytes, $"Total bytes {store.TotalBytes} must stay under cap {store.MaxBytes}.");

        // Surviving entries should be the newest contiguous suffix — verify by timestamp ordering.
        var survivors = store.Entries.Select(e => e.Session.TimestampUtc).ToList();
        Assert.Equal([.. survivors.OrderByDescending(t => t)], survivors);
        Assert.Equal(baseTime.AddSeconds(9), survivors[0]);
    }

    [Fact]
    public void Delete_Removes_Single_Entry_And_Folder()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id1 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.5), queueForUpload: false);
        string? id2 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc)), MakeAudio(0.5), queueForUpload: false);
        Assert.Equal(2, store.Entries.Count);

        store.Delete(id1!);
        Assert.Single(store.Entries);
        Assert.False(Directory.Exists(Path.Combine(_root, id1!)));
        Assert.True(Directory.Exists(Path.Combine(_root, id2!)));
    }

    [Fact]
    public void DeleteAll_Removes_Every_Entry()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        for (int i = 0; i < 3; i++)
        {
            store.Add(MakeSession(DateTime.UtcNow.AddSeconds(i)), MakeAudio(0.2), queueForUpload: false);
        }
        Assert.Equal(3, store.Entries.Count);
        store.DeleteAll();
        Assert.Empty(store.Entries);
        // Root may still exist as an empty dir; per-sample folders should all be gone.
        if (Directory.Exists(_root))
        {
            Assert.Empty(Directory.EnumerateDirectories(_root));
        }
    }

    /// <summary>A session.json saved while a language model could map a command carries fields the session no longer has.</summary>
    [Fact]
    public void Rescan_Loads_A_Session_Saved_With_The_Language_Model_Fields()
    {
        UserPreferences prefs = MakePrefs(50);
        var writer = new SpeechSampleStore(prefs, _root, a => a());
        string? id = writer.Add(MakeSession(DateTime.UtcNow), MakeAudio(0.3), queueForUpload: false);
        Assert.NotNull(id);
        string path = Path.Combine(_root, id, "session.json");
        JsonObject session = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path)));
        session["usedLlmFallback"] = true;
        JsonObject trace = Assert.IsType<JsonObject>(session["trace"]);
        trace["llm"] = new JsonObject
        {
            ["systemPrompt"] = "system",
            ["userPrompt"] = "user",
            ["rawOutput"] = "FH 270",
            ["normalizedOutput"] = "FH 270",
            ["failureReason"] = null,
        };
        File.WriteAllText(path, session.ToJsonString());

        var reader = new SpeechSampleStore(prefs, _root, a => a());

        SpeechSampleEntry entry = Assert.Single(reader.Entries);
        Assert.Equal("FH 270", entry.Session.CanonicalCommand);
        Assert.Equal("fly heading 270", entry.Session.Trace?.Rule.NormalizedTokens);
    }

    [Fact]
    public void Rescan_Repopulates_From_Disk()
    {
        UserPreferences prefs = MakePrefs(50);
        var first = new SpeechSampleStore(prefs, _root, a => a());
        first.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: false);
        first.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: false);

        var second = new SpeechSampleStore(prefs, _root, a => a());
        Assert.Equal(2, second.Entries.Count);
        // Newest first.
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc), second.Entries[0].Session.TimestampUtc);
    }

    [Fact]
    public void SessionTrace_WithAccurateFields_RoundTrips()
    {
        var ts = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        SpeechSession session = MakeSession(ts);
        SpeechSessionTrace accurateTrace = session.Trace! with
        {
            Mode = TranscriptionMode.Accurate,
            NBest =
            [
                new SpeechTraceHypothesis("southwest two four nine five cleared to land", 0.75),
                new SpeechTraceHypothesis("south west two four nine five cleared to land", 0.5),
            ],
            DecodeState = DecodeState.Resolved,
            BestGuess = "SWA2495",
            DecodeMs = 12.5,
            DecodeError = null,
        };

        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id = store.Add(session with { Trace = accurateTrace }, MakeAudio(0.5), queueForUpload: false);
        Assert.NotNull(id);

        // The persisted JSON spells the enums out and keeps every accurate-mode field.
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, id!, "session.json")));
        JsonElement traceJson = doc.RootElement.GetProperty("trace");
        Assert.Equal("Accurate", traceJson.GetProperty("mode").GetString());
        Assert.Equal("Resolved", traceJson.GetProperty("decodeState").GetString());
        Assert.Equal("SWA2495", traceJson.GetProperty("bestGuess").GetString());
        Assert.Equal(12.5, traceJson.GetProperty("decodeMs").GetDouble());
        Assert.Equal(2, traceJson.GetProperty("nBest").GetArrayLength());
        Assert.False(traceJson.TryGetProperty("decodeError", out _), "a null decode error must not be persisted");

        // A fresh store reads the sample back from disk.
        var reloaded = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        SpeechSessionTrace loaded = reloaded.Entries.Single().Session.Trace!;
        Assert.Equal(TranscriptionMode.Accurate, loaded.Mode);
        Assert.Equal(DecodeState.Resolved, loaded.DecodeState);
        Assert.Equal("SWA2495", loaded.BestGuess);
        Assert.Equal(12.5, loaded.DecodeMs);
        Assert.Null(loaded.DecodeError);
        Assert.NotNull(loaded.NBest);
        Assert.Equal(2, loaded.NBest!.Count);
        Assert.Equal("southwest two four nine five cleared to land", loaded.NBest[0].Text);
        Assert.Equal(0.75, loaded.NBest[0].Score);
        Assert.Equal("south west two four nine five cleared to land", loaded.NBest[1].Text);
        Assert.Equal(0.5, loaded.NBest[1].Score);
    }

    [Fact]
    public void SessionTrace_SavedBeforeTheAccurateFields_LoadsThemAsNull()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.5), queueForUpload: false);
        Assert.NotNull(id);

        // A trace captured with no accurate-mode decode writes none of the six keys.
        string[] accurateKeys = ["mode", "nBest", "decodeState", "bestGuess", "decodeMs", "decodeError"];
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, id!, "session.json")));
        JsonElement traceJson = doc.RootElement.GetProperty("trace");
        foreach (string key in accurateKeys)
        {
            Assert.False(traceJson.TryGetProperty(key, out _), $"a trace without an accurate decode must not persist {key}");
        }

        var reloaded = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        SpeechSessionTrace loaded = reloaded.Entries.Single().Session.Trace!;
        Assert.Null(loaded.Mode);
        Assert.Null(loaded.NBest);
        Assert.Null(loaded.DecodeState);
        Assert.Null(loaded.BestGuess);
        Assert.Null(loaded.DecodeMs);
        Assert.Null(loaded.DecodeError);
    }

    [Fact]
    public void ExportBundle_Single_Sample_Produces_Zip_With_Subfolder_Layout()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? id = store.Add(MakeSession(DateTime.UtcNow), MakeAudio(0.5), queueForUpload: false);
        Assert.NotNull(id);

        string zipPath = Path.Combine(_root, "export.zip");
        int written = store.ExportBundle([id!], zipPath);
        Assert.Equal(1, written);
        Assert.True(File.Exists(zipPath));

        using FileStream fs = File.OpenRead(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        Assert.Contains("manifest.json", names);
        Assert.Contains($"samples/{id}/audio.wav", names);
        Assert.Contains($"samples/{id}/session.json", names);

        ZipArchiveEntry manifestEntry = zip.GetEntry("manifest.json")!;
        using Stream manifestStream = manifestEntry.Open();
        JsonDocument? manifest = JsonSerializer.Deserialize<JsonDocument>(manifestStream);
        Assert.NotNull(manifest);
        Assert.Equal(2, manifest.RootElement.GetProperty("schemaVersion").GetInt32());
        var samples = manifest.RootElement.GetProperty("samples").EnumerateArray().ToList();
        Assert.Single(samples);
        Assert.Equal(id, samples[0].GetProperty("id").GetString());
        Assert.Equal("CommandAccepted", samples[0].GetProperty("outcome").GetString());

        ZipArchiveEntry sessionEntry = zip.GetEntry($"samples/{id}/session.json")!;
        using Stream sessionStream = sessionEntry.Open();
        SpeechSession? sessionRoundTrip = JsonSerializer.Deserialize<SpeechSession>(sessionStream, CamelCaseEnumStringJson);
        Assert.NotNull(sessionRoundTrip);
        Assert.Equal(id, sessionRoundTrip!.SampleId);
        Assert.Equal("FH 270", sessionRoundTrip.CanonicalCommand);
        Assert.NotNull(sessionRoundTrip.Trace);
    }

    [Fact]
    public void ExportBundle_Multiple_Samples_Contains_All_Subfolders()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string id1 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: false)!;
        string id2 = store.Add(
            MakeSession(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc), canonical: null),
            MakeAudio(0.3),
            queueForUpload: false
        )!;
        string id3 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 2, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: false)!;

        string zipPath = Path.Combine(_root, "bundle.zip");
        // Pick two of three; the third must not appear in the zip.
        int written = store.ExportBundle([id1, id3], zipPath);
        Assert.Equal(2, written);

        using FileStream fs = File.OpenRead(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        Assert.Contains($"samples/{id1}/audio.wav", names);
        Assert.Contains($"samples/{id3}/audio.wav", names);
        Assert.DoesNotContain($"samples/{id2}/audio.wav", names);

        JsonDocument manifest = JsonSerializer.Deserialize<JsonDocument>(zip.GetEntry("manifest.json")!.Open())!;
        var sampleIds = manifest.RootElement.GetProperty("samples").EnumerateArray().Select(s => s.GetProperty("id").GetString()).ToList();
        Assert.Equal(new[] { id1, id3 }, sampleIds);
    }

    [Fact]
    public void ExportBundle_Skips_Unknown_Ids_Without_Writing_File()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string zipPath = Path.Combine(_root, "noop.zip");
        int written = store.ExportBundle(["does-not-exist", "also-missing"], zipPath);
        Assert.Equal(0, written);
        Assert.False(File.Exists(zipPath));
    }

    [Fact]
    public void Add_QueueForUpload_Writes_Marker_And_Lists_Pending()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string? queued = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: true);
        string? local = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc)), MakeAudio(0.3), queueForUpload: false);

        Assert.NotNull(queued);
        Assert.NotNull(local);
        Assert.True(File.Exists(Path.Combine(_root, queued!, "upload-pending")), "queued sample should carry the marker");
        Assert.False(File.Exists(Path.Combine(_root, local!, "upload-pending")), "local-only sample must not carry the marker");
        Assert.Equal([queued], store.PendingUploadIds());
    }

    [Fact]
    public void PendingUploadIds_Orders_Oldest_First()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string newest = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 2, DateTimeKind.Utc)), MakeAudio(0.2), queueForUpload: true)!;
        string oldest = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.2), queueForUpload: true)!;

        Assert.Equal([oldest, newest], store.PendingUploadIds());
    }

    [Fact]
    public void MarkUploaded_And_ClearPendingUploads_Drain_The_Queue()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string id1 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)), MakeAudio(0.2), queueForUpload: true)!;
        string id2 = store.Add(MakeSession(new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc)), MakeAudio(0.2), queueForUpload: true)!;

        store.MarkUploaded(id1);
        Assert.Equal([id2], store.PendingUploadIds());
        Assert.True(File.Exists(Path.Combine(_root, id2, "audio.wav")), "marking uploaded must keep the sample on disk");

        // Unknown ids are a no-op rather than an error.
        store.MarkUploaded("does-not-exist");
        Assert.Equal([id2], store.PendingUploadIds());

        store.ClearPendingUploads();
        Assert.Empty(store.PendingUploadIds());
        Assert.True(File.Exists(Path.Combine(_root, id1, "audio.wav")), "clearing markers must keep the samples on disk");
    }

    [Fact]
    public void WriteBundle_Writes_Zip_To_Stream_And_Leaves_It_Open()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        string id = store.Add(MakeSession(DateTime.UtcNow), MakeAudio(0.5), queueForUpload: true)!;

        using var stream = new MemoryStream();
        Assert.Equal(1, store.WriteBundle([id], stream));
        Assert.True(stream.CanWrite, "WriteBundle must leave the destination stream open");

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        Assert.Contains("manifest.json", names);
        Assert.Contains($"samples/{id}/audio.wav", names);
        Assert.Contains($"samples/{id}/session.json", names);
    }

    [Fact]
    public async Task Concurrent_Adds_While_The_Uploader_Reads_Stay_Consistent()
    {
        var store = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        var added = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        CancellationToken ct = stop.Token;
        DateTime baseTs = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Task[] adders =
        [
            .. Enumerable
                .Range(0, 4)
                .Select(worker =>
                    Task.Run(
                        () =>
                        {
                            for (int i = 0; !ct.IsCancellationRequested && (i < 150); i++)
                            {
                                string? id = store.Add(MakeSession(baseTs.AddSeconds((worker * 1000) + i)), MakeAudio(0.05), queueForUpload: true);
                                Assert.NotNull(id);
                                added.Add(id);
                            }
                        },
                        TestContext.Current.CancellationToken
                    )
                ),
        ];

        var reader = Task.Run(
            () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    foreach (string id in store.PendingUploadIds().Take(3))
                    {
                        using var buffer = new MemoryStream();
                        Assert.Equal(1, store.WriteBundle([id], buffer));
                        Assert.True(store.IsPendingUpload(id));
                        store.MarkUploaded(id);
                        Assert.False(store.IsPendingUpload(id));
                    }

                    Assert.True(store.TotalBytes >= 0);
                }
            },
            TestContext.Current.CancellationToken
        );

        await Task.WhenAll([.. adders, reader]);

        HashSet<string> expected = [.. added];
        HashSet<string> loaded = [.. store.Entries.Select(e => e.Id)];
        Assert.Equal(expected, loaded);
        Assert.Equal(expected.Count, store.Entries.Count);
        Assert.Equal(store.Entries.Sum(e => e.TotalBytes), store.TotalBytes);
        var rescanned = new SpeechSampleStore(MakePrefs(50), _root, a => a());
        HashSet<string> reloaded = [.. rescanned.Entries.Select(e => e.Id)];
        Assert.Equal(expected, reloaded);
    }
}

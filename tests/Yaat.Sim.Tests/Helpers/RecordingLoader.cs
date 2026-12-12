using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Yaat.Sim.Simulation;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Tests.Helpers;

public static class RecordingLoader
{
    // One decode per recording file per test process. SessionRecording is init-only and the engine
    // never mutates Actions (AircraftState.FromSnapshot copies the spawn DTOs), so parallel test
    // classes can share an instance. Test classes that use the same recording (typically 5-10 [Fact]s
    // each) otherwise re-decode every Brotli snapshot per test. A test that edits a recording (inserts an action, say) takes its
    // own copy from LoadFresh: an edit to a cached one reaches every later test of that file.
    private static readonly ConcurrentDictionary<string, SessionRecording?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The recording at <paramref name="path"/>, decoded once per process. A recording that pins wind grids is refused inside
    /// <see cref="WindGridRegistry.IsolateForTests"/>: its pins would live in the test's isolated store while the cache hands the
    /// recording to every later test.
    /// </summary>
    /// <exception cref="InvalidOperationException">The recording pins wind grids and an isolated scope is open.</exception>
    public static SessionRecording? Load(string path) =>
        RefuseWindGridsInIsolation(Cache.GetOrAdd(Path.GetFullPath(path), static p => RefuseWindGridsInIsolation(LoadUncached(p))));

    /// <summary>
    /// A copy of the recording at <paramref name="path"/> that no other test shares, decoded afresh, for a test that edits it.
    /// </summary>
    public static SessionRecording? LoadFresh(string path) => LoadUncached(Path.GetFullPath(path));

    private static SessionRecording? RefuseWindGridsInIsolation(SessionRecording? recording)
    {
        if (!WindGridRegistry.IsIsolated || (recording?.WindGridPins is not { Hashes.Count: > 0 }))
        {
            return recording;
        }

        throw new InvalidOperationException(
            "RecordingLoader caches recordings for the whole process: "
                + "do not load a recording that pins wind grids inside WindGridRegistry.IsolateForTests()."
        );
    }

    private static SessionRecording? LoadUncached(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return LoadFromZip(path);
        }

        // Non-ZIP: Brotli / gzip / plain JSON (v1/v2 legacy)
        byte[] bytes = File.ReadAllBytes(path);

        // Could be a v3 ZIP without .zip extension
        if (RecordingCompression.IsZipArchive(bytes))
        {
            using var ms = new MemoryStream(bytes);
            return LoadFromZipStream(ms);
        }

        string json = RecordingCompression.Decompress(bytes);
        return JsonSerializer.Deserialize<SessionRecording>(json, RecordingJsonOptions.Default);
    }

    /// <summary>
    /// Open a v3 archive without materializing all snapshots. Returns a disposable reader
    /// that loads snapshots on demand. Returns null if the file is missing or not a v3 archive.
    /// </summary>
    public static RecordingArchive? OpenArchive(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return RecordingArchive.Open(path);
        }
        catch (InvalidOperationException)
        {
            // Not a v3 archive (missing manifest.json)
            return null;
        }
    }

    private static SessionRecording? LoadFromZip(string path)
    {
        // Peek at the ZIP to check for v3 manifest
        using ZipArchive zip = ZipFile.OpenRead(path);

        if (zip.GetEntry("manifest.json") is not null)
        {
            // v4 archive — load base only (no snapshots) for replay
            zip.Dispose();
            using var archive = RecordingArchive.Open(path);
            return archive.ToBaseSessionRecording();
        }

        // Legacy bug-report bundle
        ZipArchiveEntry? nestedV3 = zip.GetEntry("recording.yaat-recording.zip");
        if (nestedV3 is not null)
        {
            using Stream entryStream = nestedV3.Open();
            using var ms = new MemoryStream();
            entryStream.CopyTo(ms);
            ms.Position = 0;
            using var archive = RecordingArchive.Open(ms);
            return archive.ToSessionRecording();
        }

        ZipArchiveEntry? entry =
            zip.GetEntry("recording.yaat-recording.br")
            ?? zip.GetEntry("recording.yaat-recording.json.gz")
            ?? zip.GetEntry("recording.yaat-recording.json");
        if (entry is null)
        {
            return null;
        }

        string json = RecordingCompression.Decompress(entry.Open());
        return JsonSerializer.Deserialize<SessionRecording>(json, RecordingJsonOptions.Default);
    }

    private static SessionRecording? LoadFromZipStream(MemoryStream ms)
    {
        using var archive = RecordingArchive.Open(ms);
        return archive.ToBaseSessionRecording();
    }
}

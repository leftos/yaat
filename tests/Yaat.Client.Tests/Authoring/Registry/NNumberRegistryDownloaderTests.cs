using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Yaat.Client.Services.Registry;
using Yaat.Sim;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring.Registry;

/// <summary>
/// The registry downloader and the store cache, served by a stub HTTP handler whose zips are built from the committed
/// registry extract (TestData/Registry), so no test reaches the network; each test keeps its store in its own folder
/// under the test process's YAAT_APPDATA_DIR.
/// </summary>
public sealed class NNumberRegistryDownloaderTests : IDisposable
{
    /// <summary>Oakland (KOAK) aerodrome reference point.</summary>
    private static readonly LatLon Oakland = new(37.721278, -122.220722);

    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly string RegistryDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TestData", "Registry");

    private readonly string _dir = YaatPaths.Combine("nnumber-download-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _clock = new(Now);
    private readonly StubRegistryHandler _handler = new(RegistryZip(includeMaster: true), PostalCodeZip());
    private readonly List<NNumberStoreCache> _caches = [];

    public NNumberRegistryDownloaderTests() => TestVnasData.EnsureAircraftDataInitialized();

    private string StorePath => Path.Combine(_dir, "nnumber.sqlite");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (NNumberStoreCache cache in _caches)
        {
            cache.Dispose();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public async Task Rebuild_YieldsAStoreWhoseNearEqualsTheIndex()
    {
        NNumberStore store = await NewCache().RebuildAsync(null, Ct);

        Assert.Equal(FixtureIndex().Near(Oakland, 25, 400, null, false), store.Near(Oakland, 25, 400, null, false));
        Assert.NotEmpty(store.Near(Oakland, 25, 400, null, false));
    }

    [Fact]
    public async Task EveryRequest_CarriesAYaatUserAgent()
    {
        NNumberStoreCache cache = NewCache();
        await cache.RebuildAsync(null, Ct);
        await cache.GetDownloadSizeAsync(Ct);

        Assert.Equal(4, _handler.UserAgents.Count);
        Assert.All(_handler.UserAgents, ua => Assert.StartsWith("YAAT", ua, StringComparison.Ordinal));
    }

    [Fact]
    public async Task DownloadSize_IsTheServersContentLength()
    {
        long? size = await NewCache().GetDownloadSizeAsync(Ct);

        Assert.Equal(_handler.Registry.Length + _handler.PostalCodes.Length, size);
    }

    [Fact]
    public async Task Progress_ReportsEachStage_AndEndsAtTheContentLength()
    {
        var progress = new ListProgress();
        await NewCache().RebuildAsync(progress, Ct);

        NNumberBuildProgress[] reports = progress.Snapshot();
        Assert.Equal(
            [NNumberBuildStage.DownloadingRegistry, NNumberBuildStage.DownloadingPostalCodes, NNumberBuildStage.Building],
            reports.Select(r => r.Stage).Distinct()
        );
        NNumberBuildProgress registry = reports.Last(r => r.Stage == NNumberBuildStage.DownloadingRegistry);
        NNumberBuildProgress postal = reports.Last(r => r.Stage == NNumberBuildStage.DownloadingPostalCodes);
        Assert.Equal(new NNumberBuildProgress(NNumberBuildStage.DownloadingRegistry, _handler.Registry.Length, _handler.Registry.Length), registry);
        Assert.Equal(
            new NNumberBuildProgress(NNumberBuildStage.DownloadingPostalCodes, _handler.PostalCodes.Length, _handler.PostalCodes.Length),
            postal
        );
        NNumberBuildProgress built = reports[^1];
        Assert.Equal(NNumberBuildStage.Building, built.Stage);
        Assert.Equal(built.BytesTotal, built.BytesDone);
    }

    [Fact]
    public async Task CancelDuringTheDownload_LeavesNoDatabaseAndNoTempFile()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new ListProgress(r =>
        {
            if (r.Stage == NNumberBuildStage.DownloadingRegistry)
            {
                cts.Cancel();
            }
        });
        NNumberStoreCache cache = NewCache();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RebuildAsync(progress, cts.Token));

        Assert.Equal(NNumberStoreStatus.Missing, cache.GetState().Status);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public async Task OpenAfterARebuild_MakesNoHttpCall()
    {
        NNumberStoreCache cache = NewCache();
        NNumberStore rebuilt = await cache.RebuildAsync(null, Ct);
        int requests = _handler.RequestCount;

        Assert.Same(rebuilt, await cache.OpenAsync(Ct));
        NNumberStore reopened = await NewCache().OpenAsync(Ct);

        Assert.Equal(requests, _handler.RequestCount);
        Assert.Equal(rebuilt.Info, reopened.Info);
    }

    [Fact]
    public async Task BuiltThirtyOneDaysAgo_IsStale_AndThirtyIsFresh()
    {
        NNumberStoreCache cache = NewCache();
        await cache.RebuildAsync(null, Ct);
        Assert.Equal(new NNumberStoreState(NNumberStoreStatus.Fresh, Now, TimeSpan.Zero), cache.GetState());

        _clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(new NNumberStoreState(NNumberStoreStatus.Fresh, Now, TimeSpan.FromDays(30)), cache.GetState());

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(new NNumberStoreState(NNumberStoreStatus.Stale, Now, TimeSpan.FromDays(31)), cache.GetState());
    }

    [Fact]
    public async Task ServerErrorDuringARebuild_KeepsTheOldStoreReadable_AndThrows()
    {
        NNumberStoreCache cache = NewCache();
        NNumberStore old = await cache.RebuildAsync(null, Ct);
        IReadOnlyList<NNumberEntry> before = old.Near(Oakland, 25, 400, null, false);
        _clock.Advance(TimeSpan.FromDays(40));
        _handler.Status = HttpStatusCode.InternalServerError;

        await Assert.ThrowsAsync<HttpRequestException>(() => cache.RebuildAsync(null, Ct));

        Assert.Equal(before, old.Near(Oakland, 25, 400, null, false));
        Assert.Equal(before, (await cache.OpenAsync(Ct)).Near(Oakland, 25, 400, null, false));
        Assert.Equal(NNumberStoreStatus.Stale, cache.GetState().Status);
        Assert.Equal(["nnumber.sqlite"], Directory.EnumerateFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CorruptStoreFile_CountsAsMissing()
    {
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(StorePath, "not a SQLite database, just text where the store should be", Ct);
        NNumberStoreCache cache = NewCache();

        Assert.Equal(new NNumberStoreState(NNumberStoreStatus.Missing, null, null), cache.GetState());
        await Assert.ThrowsAsync<FileNotFoundException>(() => cache.OpenAsync(Ct));
        Assert.Equal(0, _handler.RequestCount);
    }

    [Fact]
    public async Task EntryOverItsCap_ThrowsNamingIt()
    {
        NNumberDownloadLimits limits = NNumberDownloadLimits.Default with { MasterBytes = 1024 };
        NNumberStoreCache cache = NewCache(limits);

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => cache.RebuildAsync(null, Ct));

        Assert.Contains("MASTER.txt", ex.Message, StringComparison.Ordinal);
        Assert.Equal(NNumberStoreStatus.Missing, cache.GetState().Status);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public async Task ZipWithoutMaster_ThrowsNamingIt()
    {
        _handler.Registry = RegistryZip(includeMaster: false);
        NNumberStoreCache cache = NewCache();

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => cache.RebuildAsync(null, Ct));

        Assert.Contains("MASTER.txt", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public async Task TwoConcurrentRebuilds_MakeOneSetOfDownloads()
    {
        _handler.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NNumberStoreCache cache = NewCache();

        Task<NNumberStore> first = cache.RebuildAsync(null, Ct);
        await _handler.FirstRequest.Task.WaitAsync(Ct);
        Task<NNumberStore> second = cache.RebuildAsync(null, Ct);
        _handler.Hold.SetResult();

        Assert.Same(await first, await second);
        Assert.Equal(2, _handler.RequestCount);
    }

    [Fact]
    public async Task OpenAndStateDuringTheWrite_WaitForTheNewStore_AndReportTheOld()
    {
        NNumberStoreCache cache = NewCache();
        await cache.RebuildAsync(null, Ct);
        _clock.Advance(TimeSpan.FromDays(1));
        Task<NNumberStore>? opening = null;
        NNumberStoreState? during = null;
        var progress = new ListProgress(r =>
        {
            if ((r.Stage == NNumberBuildStage.Building) && (opening is null))
            {
                opening = cache.OpenAsync(Ct);
                during = cache.GetState();
            }
        });

        NNumberStore rebuilt = await cache.RebuildAsync(progress, Ct);

        Assert.Equal(Now, during?.BuiltUtc);
        Assert.NotNull(opening);
        NNumberStore opened = await opening;
        Assert.Same(rebuilt, opened);
        Assert.Equal(Now.AddDays(1), opened.Info.BuiltUtc);
    }

    [Fact]
    public async Task MissingTypeData_FailsBeforeAnyDownload()
    {
        using IDisposable noSpecs = AircraftTypeCatalog.ScopedOverride([]);
        NNumberStoreCache cache = NewCache();

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.RebuildAsync(null, Ct));

        Assert.Equal(0, _handler.RequestCount);
    }

    [Fact]
    public async Task DisposeDuringTheDownload_CancelsTheRebuild_AndLeavesNoFile()
    {
        NNumberStoreCache cache = NewCache();
        var progress = new ListProgress(r =>
        {
            if (r.Stage == NNumberBuildStage.DownloadingRegistry)
            {
                cache.Dispose();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RebuildAsync(progress, Ct));

        Assert.Empty(Directory.EnumerateFiles(_dir));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => cache.OpenAsync(Ct));
    }

    [Fact]
    public async Task RebuildOverAnOpenStore_Succeeds_AndDisposesTheOldStore()
    {
        NNumberStoreCache cache = NewCache();
        NNumberStore old = await cache.RebuildAsync(null, Ct);
        _clock.Advance(TimeSpan.FromDays(2));

        NNumberStore rebuilt = await cache.RebuildAsync(null, Ct);

        Assert.NotSame(old, rebuilt);
        Assert.Equal(Now.AddDays(2), rebuilt.Info.BuiltUtc);
        Assert.ThrowsAny<InvalidOperationException>(() => old.Near(Oakland, 25, 400, null, false));
        Assert.NotEmpty(rebuilt.Near(Oakland, 25, 400, null, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadOverItsCap_ThrowsNamingIt(bool serverSaysTheLength)
    {
        _handler.UnknownLength = !serverSaysTheLength;
        NNumberStoreCache cache = NewCache(NNumberDownloadLimits.Default with { DownloadBytes = 1024 });

        InvalidDataException ex = await Assert.ThrowsAsync<InvalidDataException>(() => cache.RebuildAsync(null, Ct));

        Assert.Contains("ReleasableAircraft.zip", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public async Task BuildFailureOverAnExistingStore_KeepsTheOldStore()
    {
        NNumberStoreCache cache = NewCache();
        IReadOnlyList<NNumberEntry> before = (await cache.RebuildAsync(null, Ct)).Near(Oakland, 25, 400, null, false);
        _clock.Advance(TimeSpan.FromDays(3));
        _handler.Registry = RegistryZip(includeMaster: false);

        await Assert.ThrowsAsync<InvalidDataException>(() => cache.RebuildAsync(null, Ct));

        NNumberStore reopened = await cache.OpenAsync(Ct);
        Assert.Equal(before, reopened.Near(Oakland, 25, 400, null, false));
        Assert.Equal(Now, reopened.Info.BuiltUtc);
        Assert.Equal(Now, cache.GetState().BuiltUtc);
        Assert.Equal(["nnumber.sqlite"], Directory.EnumerateFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CancelDuringTheBuild_LeavesNoTempDatabase()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var progress = new ListProgress(r =>
        {
            if (r.Stage == NNumberBuildStage.Building)
            {
                cts.Cancel();
            }
        });
        NNumberStoreCache cache = NewCache();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.RebuildAsync(progress, cts.Token));

        Assert.False(File.Exists(StorePath + ".tmp"));
        Assert.Empty(Directory.EnumerateFiles(_dir));
        Assert.Equal(NNumberStoreStatus.Missing, cache.GetState().Status);
    }

    [Fact]
    public async Task BodyThatStallsAfterTheHeaders_TimesOut_AndLeavesNoDownload()
    {
        _handler.StallBody = true;
        NNumberStoreCache cache = NewCache(NNumberDownloadLimits.Default with { IdleRead = TimeSpan.FromMilliseconds(200) });

        TimeoutException ex = await Assert.ThrowsAsync<TimeoutException>(() => cache.RebuildAsync(null, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));

        Assert.Contains("ReleasableAircraft.zip", ex.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFiles(_dir));
    }

    private NNumberStoreCache NewCache() => NewCache(NNumberDownloadLimits.Default);

    private NNumberStoreCache NewCache(NNumberDownloadLimits limits)
    {
        var downloader = new NNumberRegistryDownloader(new SharedHandler(_handler), limits, NNumberRegistryDownloader.AppTypeMatch);
        var cache = new NNumberStoreCache(StorePath, _clock, downloader);
        _caches.Add(cache);
        return cache;
    }

    private static NNumberIndex FixtureIndex()
    {
        string specsPath = Path.Combine(AppContext.BaseDirectory, "TestData", "AircraftSpecs.json");
        List<AircraftSpecEntry> specs =
            JsonSerializer.Deserialize<List<AircraftSpecEntry>>(File.ReadAllText(specsPath))
            ?? throw new InvalidOperationException($"{specsPath} holds no aircraft specs.");
        var typeMatch = new RegistryTypeMatch(FaaAircraftDatabase.Records.Values, specs);
        using var master = new StreamReader(Path.Combine(RegistryDir, "MASTER.txt"));
        using var aircraftReference = new StreamReader(Path.Combine(RegistryDir, "ACFTREF.txt"));
        using var zipCentroids = new StreamReader(Path.Combine(RegistryDir, "US.txt"));
        return NNumberIndex.Build(master, aircraftReference, zipCentroids, typeMatch);
    }

    private static byte[] RegistryZip(bool includeMaster) => Zip(includeMaster ? ["MASTER.txt", "ACFTREF.txt"] : ["ACFTREF.txt"]);

    private static byte[] PostalCodeZip() => Zip(["US.txt"]);

    private static byte[] Zip(string[] fileNames)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (string name in fileNames)
            {
                zip.CreateEntryFromFile(Path.Combine(RegistryDir, name), name);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>Serves the two zips by URL, counts the requests and keeps their User-Agents; can answer an error or hold.</summary>
    private sealed class StubRegistryHandler(byte[] registry, byte[] postalCodes)
    {
        private readonly Lock _gate = new();
        private readonly List<string> _userAgents = [];

        public byte[] Registry { get; set; } = registry;

        public byte[] PostalCodes { get; } = postalCodes;

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public bool UnknownLength { get; set; }

        public bool StallBody { get; set; }

        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource FirstRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int RequestCount
        {
            get
            {
                lock (_gate)
                {
                    return _userAgents.Count;
                }
            }
        }

        public IReadOnlyList<string> UserAgents
        {
            get
            {
                lock (_gate)
                {
                    return [.. _userAgents];
                }
            }
        }

        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (_gate)
            {
                _userAgents.Add(request.Headers.UserAgent.ToString());
            }

            FirstRequest.TrySetResult();
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(ct);
            }

            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status);
            }

            byte[] body = request.RequestUri!.AbsoluteUri switch
            {
                NNumberRegistryDownloader.RegistryUrl => Registry,
                NNumberRegistryDownloader.PostalCodeUrl => PostalCodes,
                _ => throw new InvalidOperationException($"No stub body for {request.RequestUri}."),
            };
            HttpContent content =
                StallBody ? new StreamContent(new StallingStream())
                : UnknownLength ? new StreamContent(new NonSeekableStream(body))
                : new ByteArrayContent(body);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
    }

    /// <summary>One downloader's handler over the test's shared stub, so several caches count into one stub.</summary>
    private sealed class SharedHandler(StubRegistryHandler stub) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            stub.RespondAsync(request, cancellationToken);
    }

    /// <summary>Collects reports as they are made, on the reporting thread, and can act on each.</summary>
    private sealed class ListProgress : IProgress<NNumberBuildProgress>
    {
        private readonly Action<NNumberBuildProgress>? _onReport;

        public ListProgress() { }

        public ListProgress(Action<NNumberBuildProgress> onReport) => _onReport = onReport;

        private readonly Lock _gate = new();
        private readonly List<NNumberBuildProgress> _reports = [];

        public void Report(NNumberBuildProgress value)
        {
            lock (_gate)
            {
                _reports.Add(value);
            }

            _onReport?.Invoke(value);
        }

        public NNumberBuildProgress[] Snapshot()
        {
            lock (_gate)
            {
                return [.. _reports];
            }
        }
    }

    /// <summary>A body whose length the client cannot read ahead, as a server that sends no Content-Length gives.</summary>
    private sealed class NonSeekableStream(byte[] body) : Stream
    {
        private readonly MemoryStream _inner = new(body);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A body that sends no byte after the headers until the read is cancelled, as a stalled server does.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

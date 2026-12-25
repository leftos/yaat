using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Services.Registry;

/// <summary>The part of an N-number store build a progress report is about.</summary>
public enum NNumberBuildStage
{
    /// <summary>Downloading the FAA releasable aircraft registry (ReleasableAircraft.zip).</summary>
    DownloadingRegistry,

    /// <summary>Downloading the GeoNames US postal codes (US.zip).</summary>
    DownloadingPostalCodes,

    /// <summary>Reading the downloaded registry into the store.</summary>
    Building,
}

/// <summary>How far an N-number store build has gone in its current stage.</summary>
/// <param name="Stage">The stage the build is in.</param>
/// <param name="BytesDone">Bytes the stage has handled: downloaded, or read from the registry's MASTER.txt while building.</param>
/// <param name="BytesTotal">The bytes the stage will handle, or null when the server did not say.</param>
public sealed record NNumberBuildProgress(NNumberBuildStage Stage, long BytesDone, long? BytesTotal);

/// <summary>The ceilings a registry download and its zip entries are held to; a file past one is refused.</summary>
/// <param name="DownloadBytes">The most bytes one downloaded zip may hold.</param>
/// <param name="MasterBytes">The most bytes MASTER.txt may unpack to.</param>
/// <param name="AircraftReferenceBytes">The most bytes ACFTREF.txt may unpack to.</param>
/// <param name="PostalCodeBytes">The most bytes US.txt may unpack to.</param>
/// <param name="IdleRead">How long one read of a download body may wait for bytes before the download fails.</param>
internal sealed record NNumberDownloadLimits(
    long DownloadBytes,
    long MasterBytes,
    long AircraftReferenceBytes,
    long PostalCodeBytes,
    TimeSpan IdleRead
)
{
    private const long MiB = 1024 * 1024;

    /// <summary>
    /// The production ceilings, with margin over the files the servers serve (ReleasableAircraft.zip about 70 MiB holding a
    /// MASTER.txt of about 190 MiB and an ACFTREF.txt of about 14 MiB; US.zip under 1 MiB holding a US.txt under 3 MiB).
    /// </summary>
    public static NNumberDownloadLimits Default { get; } = new(256 * MiB, 512 * MiB, 64 * MiB, 16 * MiB, TimeSpan.FromSeconds(60));
}

/// <summary>Where a build writes its store, what it types registrations by, and the build time it records.</summary>
/// <param name="StorePath">The store file to create or replace.</param>
/// <param name="TypeMatch">The type match over the FAA aircraft data and the aircraft specs.</param>
/// <param name="BuiltUtc">The build time kept as built_utc.</param>
internal sealed record NNumberBuildTarget(string StorePath, RegistryTypeMatch TypeMatch, DateTimeOffset BuiltUtc);

/// <summary>
/// The two downloaded zips of one build, as temp files in the store's folder; disposing deletes them, so they never
/// outlive the build that downloaded them.
/// </summary>
internal sealed class NNumberRegistryArchives : IDisposable
{
    internal NNumberRegistryArchives(string registryZipPath, string postalCodeZipPath)
    {
        RegistryZipPath = registryZipPath;
        PostalCodeZipPath = postalCodeZipPath;
    }

    /// <summary>Gets the downloaded ReleasableAircraft.zip.</summary>
    public string RegistryZipPath { get; }

    /// <summary>Gets the downloaded US.zip.</summary>
    public string PostalCodeZipPath { get; }

    /// <summary>Delete both temp files.</summary>
    public void Dispose()
    {
        NNumberRegistryDownloader.DeleteQuietly(RegistryZipPath);
        NNumberRegistryDownloader.DeleteQuietly(PostalCodeZipPath);
    }
}

/// <summary>
/// Downloads the FAA releasable aircraft registry and the GeoNames US postal codes and builds an N-number store from them:
/// each zip streams to a temp file beside the store, its entries are read as streams straight into the index builder
/// under a size ceiling, and every request names YAAT as its User-Agent (the FAA server refuses an anonymous client).
/// </summary>
public sealed class NNumberRegistryDownloader : IDisposable
{
    /// <summary>Where the FAA serves its releasable aircraft registry (MASTER.txt, ACFTREF.txt).</summary>
    public const string RegistryUrl = "https://registry.faa.gov/database/ReleasableAircraft.zip";

    /// <summary>Where GeoNames serves the US postal codes and their centroids (US.txt).</summary>
    public const string PostalCodeUrl = "https://download.geonames.org/export/zip/US.zip";

    internal const string MasterEntry = "MASTER.txt";
    internal const string AircraftReferenceEntry = "ACFTREF.txt";
    internal const string PostalCodeEntry = "US.txt";

    private const string TempSuffix = ".download";
    private const string RegistryZipName = "ReleasableAircraft.zip";
    private const string PostalCodeZipName = "US.zip";
    private const int ChunkBytes = 128 * 1024;

    /// <summary>
    /// How long a request may wait for its response headers, as the voice installer allows; under ResponseHeadersRead the
    /// body is not covered, and each body read has <see cref="NNumberDownloadLimits.IdleRead"/> instead.
    /// </summary>
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(20);

    private static readonly ILogger Log = AppLog.CreateLogger<NNumberRegistryDownloader>();

    private readonly HttpClient _http;
    private readonly NNumberDownloadLimits _limits;
    private readonly Func<RegistryTypeMatch> _typeMatch;

    /// <summary>A downloader over its own HTTP stack.</summary>
    public NNumberRegistryDownloader()
        : this(new HttpClientHandler()) { }

    /// <summary>A downloader that sends its requests through <paramref name="handler"/>, which it then owns.</summary>
    public NNumberRegistryDownloader(HttpMessageHandler handler)
        : this(handler, NNumberDownloadLimits.Default, AppTypeMatch) { }

    /// <summary>A downloader with its own ceilings and type data, for tests.</summary>
    internal NNumberRegistryDownloader(HttpMessageHandler handler, NNumberDownloadLimits limits, Func<RegistryTypeMatch> typeMatch)
    {
        _http = new HttpClient(handler) { Timeout = DownloadTimeout };
        if (!_http.DefaultRequestHeaders.UserAgent.TryParseAdd($"YAAT/{BuildInfo.Version}"))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("YAAT");
        }

        _limits = limits;
        _typeMatch = typeMatch;
    }

    /// <summary>
    /// The bytes a build downloads, the two zips' Content-Length added, or null when a server does not report one; read from
    /// the response headers only, so no body is downloaded.
    /// </summary>
    /// <exception cref="HttpRequestException">A server answered with an error status, or could not be reached.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<long?> GetDownloadSizeAsync(CancellationToken ct)
    {
        long? registry = await ContentLengthAsync(RegistryUrl, ct).ConfigureAwait(false);
        long? postalCodes = await ContentLengthAsync(PostalCodeUrl, ct).ConfigureAwait(false);
        return (registry.HasValue && postalCodes.HasValue) ? registry + postalCodes : null;
    }

    /// <summary>
    /// Download both zips to temp files in <paramref name="folder"/>, reporting each as it streams. A failure or a cancel
    /// deletes what was downloaded and rethrows.
    /// </summary>
    /// <exception cref="HttpRequestException">A server answered with an error status.</exception>
    /// <exception cref="InvalidDataException">A zip is larger than its ceiling.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    internal async Task<NNumberRegistryArchives> DownloadAsync(string folder, IProgress<NNumberBuildProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        foreach (string stale in Directory.EnumerateFiles(folder, "*" + TempSuffix))
        {
            // A download a crash or a kill left behind.
            DeleteQuietly(stale);
        }

        string registry = TempPath(folder, RegistryZipName);
        string postalCodes = TempPath(folder, PostalCodeZipName);
        var archives = new NNumberRegistryArchives(registry, postalCodes);
        try
        {
            await DownloadFileAsync(new Download(RegistryUrl, RegistryZipName, NNumberBuildStage.DownloadingRegistry), registry, progress, ct)
                .ConfigureAwait(false);
            await DownloadFileAsync(
                    new Download(PostalCodeUrl, PostalCodeZipName, NNumberBuildStage.DownloadingPostalCodes),
                    postalCodes,
                    progress,
                    ct
                )
                .ConfigureAwait(false);
            return archives;
        }
        catch
        {
            archives.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Build the store at the target's path from downloaded zips (see <see cref="NNumberStore.Write"/>, so every store open
    /// on the path must be disposed first), typing registrations by the target's type match.
    /// </summary>
    /// <exception cref="InvalidDataException">A zip lacks an entry the build reads, or an entry is larger than its ceiling.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled; the store at the path is untouched.</exception>
    internal void Build(NNumberRegistryArchives archives, NNumberBuildTarget target, IProgress<NNumberBuildProgress>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(archives);
        ArgumentNullException.ThrowIfNull(target);
        using ZipArchive registry = ZipFile.OpenRead(archives.RegistryZipPath);
        using ZipArchive postalCodes = ZipFile.OpenRead(archives.PostalCodeZipPath);
        ZipArchiveEntry masterEntry = Entry(registry, RegistryZipName, MasterEntry);
        ZipArchiveEntry referenceEntry = Entry(registry, RegistryZipName, AircraftReferenceEntry);
        ZipArchiveEntry postalEntry = Entry(postalCodes, PostalCodeZipName, PostalCodeEntry);
        var report = new Reporter(progress, NNumberBuildStage.Building, masterEntry.Length);
        using var master = new StreamReader(OpenCapped(masterEntry, _limits.MasterBytes, report));
        using var reference = new StreamReader(OpenCapped(referenceEntry, _limits.AircraftReferenceBytes, null));
        using var postal = new StreamReader(OpenCapped(postalEntry, _limits.PostalCodeBytes, null));
        report.Start();
        var tally = new NNumberBuildTally();
        IEnumerable<NNumberEntry> entries = NNumberIndex.Enumerate(master, reference, postal, target.TypeMatch, tally);
        NNumberStore.Write(target.StorePath, Cancellable(entries, ct), tally, target.BuiltUtc);
        report.Finish();
    }

    /// <summary>
    /// The type match a build types registrations by, resolved before anything is downloaded so missing type data fails
    /// first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The FAA aircraft data or the aircraft specs are not loaded.</exception>
    internal RegistryTypeMatch ResolveTypeMatch() => _typeMatch();

    /// <summary>Release the HTTP client and its handler.</summary>
    public void Dispose() => _http.Dispose();

    internal static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CouldNotDeleteTheRegistryDownload(ex, path);
        }
    }

    /// <summary>The type match over the loaded FAA aircraft data and aircraft specs, the one a production build uses.</summary>
    internal static RegistryTypeMatch AppTypeMatch()
    {
        if ((!FaaAircraftDatabase.IsInitialized) || (AircraftTypeCatalog.Specs.Count == 0))
        {
            throw new InvalidOperationException("The FAA aircraft data and the aircraft specs must be loaded before the N-number store is built.");
        }

        return new RegistryTypeMatch(FaaAircraftDatabase.Records.Values, AircraftTypeCatalog.Specs);
    }

    private static string TempPath(string folder, string name) => Path.Combine(folder, $"{name}.{Guid.NewGuid():N}{TempSuffix}");

    private async Task<long?> ContentLengthAsync(string url, CancellationToken ct)
    {
        using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return response.Content.Headers.ContentLength;
    }

    private async Task DownloadFileAsync(Download download, string path, IProgress<NNumberBuildProgress>? progress, CancellationToken ct)
    {
        Log.DownloadingFrom(download.FileName, download.Url);

        using HttpResponseMessage response = await _http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        if (total > _limits.DownloadBytes)
        {
            throw TooLargeDownload(download.FileName);
        }

        var report = new Reporter(progress, download.Stage, total);
        report.Start();
        using Stream body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using FileStream file = File.Create(path);
        await CopyBodyAsync(body, file, download.FileName, report, ct).ConfigureAwait(false);
        report.Finish();
    }

    // HttpClient.Timeout ends at the headers under ResponseHeadersRead, so each body read gets its own idle timeout,
    // restarted per chunk (VerifiedFileDownloader's pattern): a body that stalls fails instead of hanging the rebuild.
    private async Task CopyBodyAsync(Stream body, FileStream file, string fileName, Reporter report, CancellationToken ct)
    {
        using var idle = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, idle.Token);
        byte[] buffer = new byte[ChunkBytes];
        while (true)
        {
            idle.CancelAfter(_limits.IdleRead);
            int read;
            try
            {
                read = await body.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (idle.IsCancellationRequested && (!ct.IsCancellationRequested))
            {
                throw new TimeoutException($"The download {fileName} stalled: no bytes for {_limits.IdleRead.TotalSeconds:0.#} s.", ex);
            }

            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0)
            {
                return;
            }

            ct.ThrowIfCancellationRequested();
            if (report.Done + read > _limits.DownloadBytes)
            {
                throw TooLargeDownload(fileName);
            }

            await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            report.Add(read);
        }
    }

    private InvalidDataException TooLargeDownload(string fileName) =>
        new($"The download {fileName} is larger than its ceiling of {_limits.DownloadBytes} bytes.");

    private static ZipArchiveEntry Entry(ZipArchive zip, string zipName, string entryName) =>
        zip.Entries.FirstOrDefault(e => e.FullName.Equals(entryName, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException($"The download {zipName} has no {entryName}.");

    // The cap is enforced while reading, not from the entry header, which can lie.
    private static CappedStream OpenCapped(ZipArchiveEntry entry, long cap, Reporter? report) => new(entry.Open(), entry.FullName, cap, report);

    private static IEnumerable<NNumberEntry> Cancellable(IEnumerable<NNumberEntry> entries, CancellationToken ct)
    {
        foreach (NNumberEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            yield return entry;
        }

        ct.ThrowIfCancellationRequested();
    }

    private sealed record Download(string Url, string FileName, NNumberBuildStage Stage);

    /// <summary>Reports one stage's bytes: at its start, at most once per 128 KB chunk, and at its end.</summary>
    private sealed class Reporter(IProgress<NNumberBuildProgress>? progress, NNumberBuildStage stage, long? total)
    {
        private long _lastReported;

        public long Done { get; private set; }

        public void Start() => progress?.Report(new NNumberBuildProgress(stage, 0, total));

        public void Add(int bytes)
        {
            Done += bytes;
            if (Done - _lastReported >= ChunkBytes)
            {
                _lastReported = Done;
                progress?.Report(new NNumberBuildProgress(stage, Done, total));
            }
        }

        public void Finish()
        {
            if ((Done != _lastReported) || (Done == 0))
            {
                _lastReported = Done;
                progress?.Report(new NNumberBuildProgress(stage, Done, total));
            }
        }
    }

    /// <summary>
    /// A zip entry read as a stream that fails once it passes its ceiling, whatever the entry's header claimed (a header
    /// can lie), and counts what it reads for a progress report.
    /// </summary>
    private sealed class CappedStream(Stream inner, string name, long cap, Reporter? report) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public static InvalidDataException TooLarge(string entryName, long cap) =>
            new($"The registry file {entryName} is larger than its ceiling of {cap} bytes.");

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Count(inner.Read(buffer));

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Count(int read)
        {
            _read += read;
            if (_read > cap)
            {
                throw TooLarge(name, cap);
            }

            report?.Add(read);
            return read;
        }
    }
}

internal static partial class NNumberRegistryDownloaderLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not delete the registry download {Path}")]
    internal static partial void CouldNotDeleteTheRegistryDownload(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading {File} from {Url}")]
    internal static partial void DownloadingFrom(this ILogger logger, string file, string url);
}

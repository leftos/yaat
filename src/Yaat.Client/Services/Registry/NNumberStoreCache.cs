using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services.Registry;

/// <summary>Whether the finder has a store it can use.</summary>
public enum NNumberStoreStatus
{
    /// <summary>No store, or one that cannot be read (damaged, or of another schema): a build is needed.</summary>
    Missing,

    /// <summary>A readable store built longer ago than <see cref="NNumberStoreCache.MaxAge"/>: a rebuild is due.</summary>
    Stale,

    /// <summary>A readable store built within <see cref="NNumberStoreCache.MaxAge"/>.</summary>
    Fresh,
}

/// <summary>What the finder's store is now, and for a store that exists, when it was built and how old it is.</summary>
/// <param name="Status">Missing, stale or fresh.</param>
/// <param name="BuiltUtc">When the store was built; null when it is missing.</param>
/// <param name="Age">How long ago the store was built by the cache's clock; null when it is missing.</param>
public sealed record NNumberStoreState(NNumberStoreStatus Status, DateTimeOffset? BuiltUtc, TimeSpan? Age);

/// <summary>
/// The finder's N-number store on disk: says whether it is missing, stale or fresh, opens it without any network call, and
/// rebuilds it from a fresh registry download. One rebuild runs at a time; a second request awaits the one running. The
/// cache holds the store it opened and disposes it when it rebuilds or is disposed, so a caller takes the store again
/// from <see cref="OpenAsync"/> or <see cref="RebuildAsync"/> after a rebuild.
/// </summary>
public sealed class NNumberStoreCache : IDisposable
{
    /// <summary>The age past which a store is stale; a store exactly this old is still fresh.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    private static readonly ILogger Log = AppLog.CreateLogger<NNumberStoreCache>();

    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly NNumberRegistryDownloader _downloader;
    private readonly Lock _gate = new();

    private NNumberStore? _store;
    private Task<NNumberStore>? _rebuild;
    private bool _writing;
    private NNumberStoreInfo? _writingOver;
    private bool _disposed;
    private readonly CancellationTokenSource _disposing = new();

    /// <summary>The app's cache: the store at <see cref="NNumberStore.DefaultPath"/>, the system clock and its own downloader.</summary>
    public NNumberStoreCache()
        : this(NNumberStore.DefaultPath, TimeProvider.System, new NNumberRegistryDownloader()) { }

    /// <summary>A cache over the store at <paramref name="path"/>; it owns and disposes <paramref name="downloader"/>.</summary>
    /// <param name="path">The store file.</param>
    /// <param name="time">The clock that ages the store and stamps a rebuild.</param>
    /// <param name="downloader">The downloader a rebuild uses.</param>
    public NNumberStoreCache(string path, TimeProvider time, NNumberRegistryDownloader downloader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(downloader);
        _path = System.IO.Path.GetFullPath(path);
        _time = time;
        _downloader = downloader;
    }

    /// <summary>Gets the store file this cache keeps.</summary>
    public string StorePath => _path;

    /// <summary>Whether the store is missing (or unreadable), stale or fresh, read from disk with no network call.</summary>
    public NNumberStoreState GetState()
    {
        lock (_gate)
        {
            // While a rebuild writes, the old store is closed but still on disk: it answers by the info read before.
            NNumberStoreInfo? info = _writing ? _writingOver : HeldLocked()?.Info;
            if (info is null)
            {
                return new NNumberStoreState(NNumberStoreStatus.Missing, null, null);
            }

            DateTimeOffset built = info.BuiltUtc;
            TimeSpan age = _time.GetUtcNow() - built;
            NNumberStoreStatus status = (age > MaxAge) ? NNumberStoreStatus.Stale : NNumberStoreStatus.Fresh;
            return new NNumberStoreState(status, built, age);
        }
    }

    /// <summary>
    /// Gets the rebuild running now, or null when none is; awaiting it never starts one, so a caller whose own wait on a
    /// shared rebuild was cancelled can wait for the rebuild another caller started.
    /// </summary>
    public Task<NNumberStore>? RunningRebuild
    {
        get
        {
            lock (_gate)
            {
                return (_rebuild is { IsCompleted: false } running) ? running : null;
            }
        }
    }

    /// <summary>
    /// The bytes a rebuild downloads as the servers report them (each zip's Content-Length), or null when a server does not
    /// say; for the download prompt.
    /// </summary>
    /// <exception cref="HttpRequestException">A server answered with an error status, or could not be reached.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public Task<long?> GetDownloadSizeAsync(CancellationToken ct) => _downloader.GetDownloadSizeAsync(ct);

    /// <summary>
    /// The store on disk, fresh or stale, opened with no network call; while a rebuild is writing, the store it produces
    /// (or the old one, should it fail).
    /// </summary>
    /// <exception cref="FileNotFoundException">No readable store is on disk (<see cref="NNumberStoreStatus.Missing"/>).</exception>
    /// <exception cref="ObjectDisposedException">The cache is disposed.</exception>
    public async Task<NNumberStore> OpenAsync(CancellationToken ct)
    {
        while (true)
        {
            Task<NNumberStore> writing;
            lock (_gate)
            {
                // Decided in one lock: a rebuild that is not writing now cannot start its write before this open returns.
                ObjectDisposedException.ThrowIf(_disposed, this);
                if ((!_writing) || (_rebuild is null))
                {
                    return HeldLocked() ?? throw new FileNotFoundException("No readable N-number store; build one first.", _path);
                }

                writing = _rebuild;
            }

            await Task.WhenAny(writing).WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Download the registry and the postal codes and build a new store over the old one, off the calling thread; the new
    /// store, opened. A rebuild already running is awaited instead of starting another. A failed or cancelled rebuild leaves
    /// the old store on disk, readable through <see cref="OpenAsync"/>, and rethrows. A caller that joins a running rebuild
    /// gets no progress reports: the first caller's <paramref name="progress"/> drives the shared rebuild. The store an
    /// earlier <see cref="OpenAsync"/> or rebuild returned is disposed once the download is in, before the new one is written.
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled, or the cache was disposed.</exception>
    /// <exception cref="HttpRequestException">A server answered with an error status, or could not be reached.</exception>
    /// <exception cref="InvalidDataException">A download or a zip entry is larger than its ceiling, or a zip lacks a file.</exception>
    /// <exception cref="InvalidOperationException">The FAA aircraft data or the aircraft specs are not loaded.</exception>
    /// <exception cref="IOException">The store file could not be replaced.</exception>
    /// <exception cref="ObjectDisposedException">The cache was disposed while the rebuild ran or before it began.</exception>
    /// <exception cref="TimeoutException">A download body sent no bytes for the idle timeout.</exception>
    public Task<NNumberStore> RebuildAsync(IProgress<NNumberBuildProgress>? progress, CancellationToken ct)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_rebuild is { IsCompleted: false } running)
            {
                return running.WaitAsync(ct);
            }

            var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposing.Token);
            _rebuild = Task.Run(() => RunRebuildAsync(progress, linked));
            return _rebuild;
        }
    }

    /// <summary>Cancel a running rebuild, and dispose the store the cache holds open and the downloader.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _disposing.Cancel();
            _store?.Dispose();
            _store = null;
        }

        _disposing.Dispose();
        _downloader.Dispose();
    }

    private async Task<NNumberStore> RunRebuildAsync(IProgress<NNumberBuildProgress>? progress, CancellationTokenSource linked)
    {
        using CancellationTokenSource owned = linked;
        CancellationToken ct = owned.Token;
        string folder =
            System.IO.Path.GetDirectoryName(_path) ?? throw new InvalidOperationException($"The N-number store path {_path} has no folder.");
        RegistryTypeMatch typeMatch = _downloader.ResolveTypeMatch();
        using NNumberRegistryArchives archives = await _downloader.DownloadAsync(folder, progress, ct).ConfigureAwait(false);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            // Write replaces the file, which Windows refuses while a connection holds it.
            _writing = true;
            _writingOver = _store?.Info ?? TryOpenInfo(_path);
            _store?.Dispose();
            _store = null;
        }

        try
        {
            _downloader.Build(archives, new NNumberBuildTarget(_path, typeMatch, _time.GetUtcNow()), progress, ct);
        }
        catch
        {
            lock (_gate)
            {
                _writing = false;
            }

            throw;
        }

        lock (_gate)
        {
            _writing = false;
            ObjectDisposedException.ThrowIf(_disposed, this);
            return HeldLocked() ?? throw new InvalidDataException($"The rebuilt N-number store at {_path} cannot be read.");
        }
    }

    // Never opens while a rebuild writes: the open would hold the file the write is replacing.
    private NNumberStore? HeldLocked()
    {
        if ((_store is null) && (!_disposed) && (!_writing))
        {
            _store = TryOpen(_path);
        }

        return _store;
    }

    private static NNumberStoreInfo? TryOpenInfo(string path)
    {
        using NNumberStore? store = TryOpen(path);
        return store?.Info;
    }

    private static NNumberStore? TryOpen(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        NNumberStore? store = null;
        try
        {
            store = NNumberStore.Open(path);
            if (store.Info.SchemaVersion == NNumberStore.SchemaVersion)
            {
                return store;
            }

            LogUnreadable(path, $"schema {store.Info.SchemaVersion}, not {NNumberStore.SchemaVersion}", null);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidDataException)
        {
            LogUnreadable(path, ex.Message, ex);
        }

        store?.Dispose();
        return null;
    }

    private static void LogUnreadable(string path, string reason, Exception? ex) => Log.TheNNumberStoreAtIs(ex, path, reason);
}

internal static partial class NNumberStoreCacheLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The N-number store at {Path} is unreadable ({Reason}); it counts as missing")]
    internal static partial void TheNNumberStoreAtIs(this ILogger logger, Exception? ex, string path, string reason);
}

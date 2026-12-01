namespace Yaat.Client.Services;

/// <summary>
/// The vNAS tower-cab image, high-res, through the app's shared <see cref="TowerCabImageService"/> (one HTTP client, one
/// disk cache) from the base URL the vNAS config gives; null while the config has no base URL.
/// </summary>
/// <remarks>
/// One request per (ARTCC, airport) runs at a time: a second caller for the same airport waits on the first one's task
/// with its own token, so reopening a map or toggling imagery never starts a second download or decode, and every waiter
/// hears the download's progress. The entry goes once its request has finished; a later call starts a new one. A request
/// whose last waiter leaves before the decode skips it under its own lock and closes itself, so a caller arriving after
/// that decision starts a fresh request instead of joining a request nothing will serve, and an image that finished after
/// every waiter left is disposed: no snapshot ever held it. The two most recently used airports also keep their decoded
/// image for the app's lifetime, so reopening one decodes nothing; an evicted image is left to its finalizer, as the
/// Ground View does, because a render snapshot queued when it was replaced may still draw it.
/// </remarks>
public sealed class TowerCabAirportImagerySource : IAirportImagerySource
{
    // Reopening a map of an airport it showed a moment ago decodes nothing: the two most recently used airports keep
    // their decoded image. More than that would pin tens of megabytes of native pixels each for the app's lifetime.
    private const int CachedAirports = 2;

    private readonly Func<string?> _baseUrl;
    private readonly Func<string, string, string, IProgress<TowerCabDownloadProgress>, Task<TowerCabImage?>> _fetch;
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Artcc, string Airport), SharedRequest> _inFlight = [];
    private readonly List<((string Artcc, string Airport) Key, TowerCabImage Image)> _decoded = [];

    /// <summary>Initializes a new instance of the <see cref="TowerCabAirportImagerySource"/> class.</summary>
    /// <param name="images">The app's tower-cab image service.</param>
    /// <param name="config">The app's vNAS config, read at each request.</param>
    public TowerCabAirportImagerySource(TowerCabImageService images, VnasConfigService config)
        : this(
            () => ((config.IsInitialized) && (!string.IsNullOrEmpty(config.TowerCabImagesBaseUrl))) ? config.TowerCabImagesBaseUrl : null,
            (baseUrl, artccId, airportId, progress) => images.GetImageAsync(baseUrl, artccId, airportId, highRes: true, progress)
        )
    {
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(config);
    }

    /// <summary>Creates a source over a base-URL reader and a fetch (base URL, ARTCC, airport, progress). Test seam.</summary>
    internal TowerCabAirportImagerySource(
        Func<string?> baseUrl,
        Func<string, string, string, IProgress<TowerCabDownloadProgress>, Task<TowerCabImage?>> fetch
    )
    {
        _baseUrl = baseUrl;
        _fetch = fetch;
    }

    /// <inheritdoc />
    public async Task<TowerCabImage?> GetAsync(string artccId, string airportId, IProgress<TowerCabDownloadProgress>? progress, CancellationToken ct)
    {
        if (_baseUrl() is not { } baseUrl)
        {
            return null;
        }

        (string Artcc, string Airport) key = (artccId, airportId);
        SharedRequest shared;
        lock (_lock)
        {
            if (Recall(key) is { } cached)
            {
                return cached;
            }

            shared = Join(key, baseUrl, progress);
        }

        try
        {
            return await shared.Completion.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            shared.Leave(progress);
        }
    }

    // The decoded image of a recently opened airport, marked as the most recently used; null on a miss. The caller holds
    // the lock, so a key is never cached and in flight at once.
    private TowerCabImage? Recall((string Artcc, string Airport) key)
    {
        int found = _decoded.FindIndex(entry => entry.Key == key);
        if (found < 0)
        {
            return null;
        }

        ((string Artcc, string Airport) Key, TowerCabImage Image) entry = _decoded[found];
        _decoded.RemoveAt(found);
        _decoded.Add(entry);
        return entry.Image;
    }

    // Puts a freshly decoded image in as the most recently used and evicts the least recently used beyond the bound; the
    // evicted image is left to its finalizer. The caller holds the lock.
    private void Remember((string Artcc, string Airport) key, TowerCabImage image)
    {
        _decoded.Add((key, image));
        if (_decoded.Count > CachedAirports)
        {
            _decoded.RemoveAt(0);
        }
    }

    // The request in flight for the key, or a new one started off the UI thread (the decode of a high-res image is
    // synchronous and slow); the caller's progress joins it. A request whose decode was skipped is closed, so it is
    // replaced by a fresh one instead of joined. The caller holds the lock.
    private SharedRequest Join((string Artcc, string Airport) key, string baseUrl, IProgress<TowerCabDownloadProgress>? progress)
    {
        if ((_inFlight.TryGetValue(key, out SharedRequest? shared)) && (shared.TryJoin(progress)))
        {
            return shared;
        }

        _inFlight.Remove(key);
        shared = new SharedRequest();
        _inFlight[key] = shared;
        shared.TryJoin(progress);
        SharedRequest started = shared;
        _ = Task.Run(() => RunAsync(key, baseUrl, started));
        return shared;
    }

    // Runs the fetch and completes the shared task with its outcome, once the entry is gone (a caller that sees the task
    // done and asks again starts a new request).
    private async Task RunAsync((string Artcc, string Airport) key, string baseUrl, SharedRequest shared)
    {
        TowerCabImage? image = null;
        Exception? failure = null;
        try
        {
            image = await _fetch(baseUrl, key.Artcc, key.Airport, shared).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        shared.Complete(Publish(key, shared, image), failure);
    }

    // Removes the request from the in-flight map and keeps its image in the cache while a caller still waits on it; an
    // image that finished after every caller left is disposed, since no snapshot ever held it. Returns the image the
    // request completes with.
    private TowerCabImage? Publish((string Artcc, string Airport) key, SharedRequest shared, TowerCabImage? image)
    {
        TowerCabImage? delivered = null;
        lock (_lock)
        {
            if ((_inFlight.TryGetValue(key, out SharedRequest? current)) && (ReferenceEquals(current, shared)))
            {
                _inFlight.Remove(key);
            }

            if ((image is not null) && (!shared.HasNoWaiters))
            {
                Remember(key, image);
                delivered = image;
            }
        }

        if ((image is not null) && (delivered is null))
        {
            image.Image.Dispose();
        }

        return delivered;
    }

    // One download and its waiters' progress sinks; a report goes to every sink waiting when it is made. A request with
    // no waiter left can be closed by the decoder (TrySkipDecode): no caller joins a closed one, so the source starts a
    // fresh request in its place.
    private sealed class SharedRequest : IProgress<TowerCabDownloadProgress>, ITowerCabRequest
    {
        private readonly Lock _lock = new();
        private readonly List<IProgress<TowerCabDownloadProgress>> _waiters = [];
        private int _waiting;
        private bool _closed;

        private readonly TaskCompletionSource<TowerCabImage?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<TowerCabImage?> Completion => _done.Task;

        public bool HasNoWaiters
        {
            get
            {
                lock (_lock)
                {
                    return _waiting <= 0;
                }
            }
        }

        public bool TrySkipDecode()
        {
            lock (_lock)
            {
                if (_closed || (_waiting > 0))
                {
                    return false;
                }

                _closed = true;
                return true;
            }
        }

        public void Complete(TowerCabImage? image, Exception? failure)
        {
            if (failure is null)
            {
                _done.TrySetResult(image);
            }
            else
            {
                _done.TrySetException(failure);
            }
        }

        public bool TryJoin(IProgress<TowerCabDownloadProgress>? progress)
        {
            lock (_lock)
            {
                if (_closed)
                {
                    return false;
                }

                _waiting++;
                if (progress is not null)
                {
                    _waiters.Add(progress);
                }

                return true;
            }
        }

        public void Leave(IProgress<TowerCabDownloadProgress>? progress)
        {
            lock (_lock)
            {
                _waiting--;
                if (progress is not null)
                {
                    _waiters.Remove(progress);
                }
            }
        }

        public void Report(TowerCabDownloadProgress value)
        {
            IProgress<TowerCabDownloadProgress>[] waiters;
            lock (_lock)
            {
                waiters = [.. _waiters];
            }

            foreach (IProgress<TowerCabDownloadProgress> waiter in waiters)
            {
                waiter.Report(value);
            }
        }
    }
}

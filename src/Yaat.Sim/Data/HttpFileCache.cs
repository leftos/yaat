using System.Net;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data;

/// <summary>
/// How <see cref="HttpFileCache"/> decides whether the cached file on disk is stale
/// relative to the origin.
/// </summary>
public enum HttpCacheFreshness
{
    /// <summary>
    /// GET the resource on every refresh and overwrite the cache only when the body changed. For
    /// origins with no usable conditional-request support: the vNAS data-api <c>/api/…</c> endpoints
    /// 405 on HEAD and send no <c>Last-Modified</c>/<c>ETag</c> (and ignore <c>If-Modified-Since</c>),
    /// so a conditional probe can never detect an update — a full GET is the only reliable refresh.
    /// Bound the fetch rate with a <c>diskTtl</c> or caller-side memoization.
    /// </summary>
    AlwaysRefetch,

    /// <summary>
    /// HEAD the resource and compare its <c>Last-Modified</c> against the cached file's mtime, GETting
    /// only when the origin copy is newer (and stamping the downloaded file's mtime with the server's
    /// <c>Last-Modified</c>). For origins that serve <c>Last-Modified</c> but ignore
    /// <c>If-Modified-Since</c>: the vNAS <c>/Files/…</c> static maps.
    /// </summary>
    HeadLastModified,
}

/// <summary>
/// Outcome of a <see cref="HttpFileCache.GetOrRefreshAsync"/> call. <see cref="Content"/> is the
/// served text (from the refresh or the on-disk fallback), or null when nothing is available.
/// <see cref="NotFound"/> is true when the origin answered this refresh with HTTP 404 — the one
/// signal callers can safely negative-cache; a network failure or timeout never sets it.
/// <see cref="RefreshFailed"/> is true when the refresh failed on the network or timed out, so any
/// <see cref="Content"/> is the on-disk copy and may be stale (null when nothing was cached); it is
/// false on a 404, a completed GET or HEAD check, and a disk-TTL hit.
/// </summary>
public readonly record struct HttpCacheResult(string? Content, bool NotFound, bool RefreshFailed);

/// <summary>
/// Downloads a text resource to a disk cache and serves it, sharing the freshness/refresh/fallback
/// logic that several vNAS-backed caches would otherwise each reimplement (the airport ground map,
/// ARTCC config, video maps, tower-cab maps). Owns only the network↔disk step: callers layer their
/// own in-memory memoization, TTL policy, and parsing on top.
/// </summary>
public static class HttpFileCache
{
    private const int MaxMoveAttempts = 8;

    private const int MoveRetryStepMs = 25;

    /// <summary>
    /// Ensures <paramref name="cachePath"/> holds a reasonably fresh copy of <paramref name="url"/>
    /// and returns its text, or a null <see cref="HttpCacheResult.Content"/> when the resource is
    /// unavailable and nothing is cached.
    ///
    /// When <paramref name="diskTtl"/> is set and the cached file is younger than it, the network is
    /// skipped entirely. Otherwise <paramref name="freshness"/> decides whether to re-download. A
    /// network failure or timeout is logged, the existing on-disk copy is served and
    /// <see cref="HttpCacheResult.RefreshFailed"/> is set; an HTTP 404
    /// leaves the cache untouched and is reported via <see cref="HttpCacheResult.NotFound"/> (GET
    /// freshness only — the HEAD path treats a failed probe as "keep the cache").
    /// </summary>
    public static async Task<HttpCacheResult> GetOrRefreshAsync(
        HttpClient http,
        string url,
        string cachePath,
        HttpCacheFreshness freshness,
        TimeSpan? diskTtl,
        ILogger log,
        CancellationToken cancellationToken = default
    )
    {
        string? dir = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if ((diskTtl is { } ttl) && File.Exists(cachePath) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < ttl))
        {
            return new HttpCacheResult(await File.ReadAllTextAsync(cachePath, cancellationToken), NotFound: false, RefreshFailed: false);
        }

        bool notFound = false;
        bool refreshFailed = false;
        try
        {
            if (freshness == HttpCacheFreshness.HeadLastModified)
            {
                await RefreshViaHeadAsync(http, url, cachePath, log, cancellationToken);
            }
            else
            {
                notFound = await RefreshViaGetAsync(http, url, cachePath, resetTtlClock: diskTtl is not null, log, cancellationToken);
            }
        }
        catch (HttpRequestException ex)
        {
            log.FailedToRefreshCachedFileFrom(ex, url);
            refreshFailed = true;
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            log.TimedOutRefreshingCachedFileFrom(ex, url);
            refreshFailed = true;
        }

        string? content = File.Exists(cachePath) ? await File.ReadAllTextAsync(cachePath, cancellationToken) : null;
        return new HttpCacheResult(content, notFound, refreshFailed);
    }

    /// <summary>
    /// Unconditional GET with write-if-changed; returns true when the origin answered 404. A 404
    /// leaves the cache untouched. When <paramref name="resetTtlClock"/> is set and the body is
    /// unchanged, the file's mtime is touched so a caller's disk-TTL window restarts (an unchanged
    /// refresh still counts as fresh); without a TTL the file is left alone to avoid churn.
    /// </summary>
    private static async Task<bool> RefreshViaGetAsync(
        HttpClient http,
        string url,
        string cachePath,
        bool resetTtlClock,
        ILogger log,
        CancellationToken cancellationToken
    )
    {
        using HttpResponseMessage resp = await http.GetAsync(url, cancellationToken);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            log.NoResourceAvailableAtHTTP404(url);
            return true;
        }

        resp.EnsureSuccessStatusCode();
        string body = await resp.Content.ReadAsStringAsync(cancellationToken);

        if (File.Exists(cachePath) && string.Equals(await File.ReadAllTextAsync(cachePath, cancellationToken), body, StringComparison.Ordinal))
        {
            if (resetTtlClock)
            {
                File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow);
            }

            return false;
        }

        await WriteAtomicallyAsync(cachePath, body, log, cancellationToken);
        log.RefreshedCachedFileFrom(url);
        return false;
    }

    /// <summary>
    /// HEAD → compare <c>Last-Modified</c> to the cached mtime → GET only when the origin is newer or
    /// nothing is cached. A HEAD that fails (or omits <c>Last-Modified</c> on a live cache) keeps the
    /// cached copy rather than blindly re-downloading. The downloaded file's mtime is stamped with the
    /// server's <c>Last-Modified</c> so the next check is consistent.
    /// </summary>
    private static async Task RefreshViaHeadAsync(HttpClient http, string url, string cachePath, ILogger log, CancellationToken cancellationToken)
    {
        if (File.Exists(cachePath))
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, url);
            using HttpResponseMessage headResp = await http.SendAsync(headReq, cancellationToken);
            if (!headResp.IsSuccessStatusCode)
            {
                log.HEADReturnedUsingCachedCopy(url, headResp.StatusCode);
                return;
            }

            DateTime? serverLastModified = headResp.Content.Headers.LastModified?.UtcDateTime;
            if ((serverLastModified is { } sm) && (sm <= File.GetLastWriteTimeUtc(cachePath)))
            {
                return;
            }
        }

        using HttpResponseMessage getResp = await http.GetAsync(url, cancellationToken);
        getResp.EnsureSuccessStatusCode();
        string body = await getResp.Content.ReadAsStringAsync(cancellationToken);
        await WriteAtomicallyAsync(cachePath, body, log, cancellationToken);

        if (getResp.Content.Headers.LastModified?.UtcDateTime is { } stamp)
        {
            File.SetLastWriteTimeUtc(cachePath, stamp);
        }

        log.DownloadedCachedFileFrom(url);
    }

    /// <summary>
    /// Replaces <paramref name="cachePath"/> with <paramref name="body"/> so a concurrent reader sees the old copy or the
    /// new one, never a half-written file: the body goes to a uniquely named temporary sibling that then replaces the
    /// target. The replacing move is denied while another reader or an antivirus scan holds the target open without
    /// delete sharing, so it is retried with a growing wait (about 0.7 s in all) before the last failure is thrown; the
    /// temporary file is removed when the move never lands.
    /// </summary>
    private static async Task WriteAtomicallyAsync(string cachePath, string body, ILogger log, CancellationToken cancellationToken)
    {
        string tmpPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tmpPath, body, cancellationToken);
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmpPath, cachePath, overwrite: true);
                    return;
                }
                catch (Exception ex) when ((ex is UnauthorizedAccessException or IOException) && (attempt < MaxMoveAttempts))
                {
                    log.ReplacingFailedOnAttemptRetrying(ex, cachePath, attempt);
                    await Task.Delay(MoveRetryStepMs * attempt, cancellationToken);
                }
            }
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
        }
    }
}

internal static partial class HttpFileCacheLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh cached file from {Url}; using cached copy if present")]
    internal static partial void FailedToRefreshCachedFileFrom(this ILogger logger, Exception ex, string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Timed out refreshing cached file from {Url}; using cached copy if present")]
    internal static partial void TimedOutRefreshingCachedFileFrom(this ILogger logger, Exception ex, string url);

    [LoggerMessage(Level = LogLevel.Information, Message = "No resource available at {Url} (HTTP 404); leaving cache untouched")]
    internal static partial void NoResourceAvailableAtHTTP404(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Refreshed cached file from {Url}")]
    internal static partial void RefreshedCachedFileFrom(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "HEAD {Url} returned {Status}; using cached copy")]
    internal static partial void HEADReturnedUsingCachedCopy(this ILogger logger, string url, HttpStatusCode status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Downloaded cached file from {Url}")]
    internal static partial void DownloadedCachedFileFrom(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Replacing {Path} failed on attempt {Attempt}; retrying")]
    internal static partial void ReplacingFailedOnAttemptRetrying(this ILogger logger, Exception ex, string path, int attempt);
}

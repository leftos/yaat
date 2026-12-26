using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;

namespace Yaat.Client.Services;

/// <summary>The authenticated VATSIM identity resolved by the server from a YAAT session token.</summary>
public sealed record VatsimIdentity(string Cid, string Name, string Rating, string? Subdivision, bool IsTrainingStaff, string? Artcc);

/// <summary>
/// Client side of the server-mediated VATSIM Connect flow. Drives the system-browser + loopback
/// handoff against a server's <c>/auth/vatsim/start</c>, falls back to the dev token issuer when a
/// server doesn't require auth, refreshes the short-lived access token, and persists per-server
/// sessions so the controller doesn't re-login every launch. Tokens are server-scoped because each
/// deployed server is its own VATSIM client with its own signing key.
/// </summary>
public sealed class VatsimAuthClient
{
    private readonly ILogger _log = AppLog.CreateLogger<VatsimAuthClient>();
    private readonly HttpClient _http;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, StoredSession> _sessions;
    private readonly Dictionary<string, Task<StoredSession?>> _refreshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _sessionFilePath = YaatPaths.Combine("auth-sessions.json");

    public VatsimAuthClient()
        : this(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }) { }

    /// <summary>Sends every server call through <paramref name="http"/>; tests pass one over a stub handler.</summary>
    public VatsimAuthClient(HttpClient http)
    {
        _http = http;
        _sessions = LoadSessions();
    }

    /// <summary>
    /// Signs in to <paramref name="serverUrl"/>, reusing a stored session when its refresh token still works.
    /// <paramref name="devArtcc"/> only matters for a server with VATSIM auth disabled: the dev token issuer
    /// mints whatever ARTCC it is told, so the client passes its stored one — otherwise the dev identity has
    /// no home ARTCC and the server's ARTCC gate refuses to open a room.
    /// </summary>
    public async Task<VatsimIdentity?> EnsureSignedInAsync(string serverUrl, string? devArtcc, CancellationToken ct)
    {
        string key = NormalizeServer(serverUrl);

        // Reuse a stored session if its refresh token still mints an access token.
        if (TryGetSession(key, out _) && await RefreshSharedAsync(key, ct) is { } refreshed)
        {
            return ToIdentity(refreshed);
        }

        bool required = await IsAuthRequiredAsync(key, ct);
        StoredSession? session = required ? await BrowserLoginAsync(key, ct) : await DevLoginAsync(key, devArtcc, ct);
        if (session is null)
        {
            return null;
        }

        Store(key, session);
        return ToIdentity(session);
    }

    /// <summary>
    /// Returns a valid access token for the server, refreshing it when close to expiry, or null when
    /// there is no usable session (the caller should re-run <see cref="EnsureSignedInAsync"/>).
    /// </summary>
    public async Task<string?> GetValidAccessTokenAsync(string serverUrl)
    {
        string key = NormalizeServer(serverUrl);
        if (!TryGetSession(key, out StoredSession? session))
        {
            return null;
        }

        if (DateTime.UtcNow < session.AccessExpiresUtc - TimeSpan.FromMinutes(2))
        {
            return session.AccessToken;
        }

        StoredSession? refreshed = await RefreshSharedAsync(key, CancellationToken.None);
        return refreshed?.AccessToken;
    }

    // The server rotates the refresh token on every refresh and revokes the one just used, so concurrent
    // callers for one server share a single refresh: a second would present a revoked token and get null.
    // The shared call runs uncancelled (the HttpClient timeout bounds it); each caller's token only
    // abandons its own wait.
    private async Task<StoredSession?> RefreshSharedAsync(string key, CancellationToken ct)
    {
        Task<StoredSession?>? inFlight;
        TaskCompletionSource<StoredSession?>? owned = null;
        string refreshToken = "";
        lock (_gate)
        {
            if (!_refreshes.TryGetValue(key, out inFlight))
            {
                if (!_sessions.TryGetValue(key, out StoredSession? session))
                {
                    return null;
                }

                refreshToken = session.RefreshToken;
                owned = new TaskCompletionSource<StoredSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
                inFlight = owned.Task;
                _refreshes[key] = inFlight;
            }
        }

        if (owned is not null)
        {
            _ = RunSharedRefreshAsync(key, refreshToken, owned);
        }

        return await inFlight.WaitAsync(ct);
    }

    private async Task RunSharedRefreshAsync(string key, string refreshToken, TaskCompletionSource<StoredSession?> completion)
    {
        try
        {
            completion.SetResult(await RefreshAsync(key, refreshToken, CancellationToken.None));
        }
        catch (Exception ex)
        {
            _log.TokenRefreshFailedUnexpectedlyFor(ex, key);
            completion.SetResult(null);
        }
        finally
        {
            lock (_gate)
            {
                if (_refreshes.TryGetValue(key, out Task<StoredSession?>? current) && ReferenceEquals(current, completion.Task))
                {
                    _refreshes.Remove(key);
                }
            }
        }
    }

    public VatsimIdentity? GetIdentity(string serverUrl) =>
        TryGetSession(NormalizeServer(serverUrl), out StoredSession? session) ? ToIdentity(session) : null;

    /// <summary>
    /// The ARTCCs the server last said this session may edit scenarios for, kept with the stored session across restarts and
    /// token refreshes; null when there is no session or the server has not been asked yet.
    /// </summary>
    public IReadOnlyList<string>? GetEditableArtccs(string serverUrl) =>
        TryGetSession(NormalizeServer(serverUrl), out StoredSession? session) ? session.EditableArtccs : null;

    /// <summary>
    /// Stores the server's editable-ARTCC list with the session, only while that session is still <paramref name="expectedCid"/>'s
    /// (the CID signed in when the list was asked for); does nothing when there is no session or another CID signed in since.
    /// </summary>
    public void SetEditableArtccs(string serverUrl, string expectedCid, IReadOnlyList<string> artccs)
    {
        string key = NormalizeServer(serverUrl);
        lock (_gate)
        {
            if (_sessions.TryGetValue(key, out StoredSession? session) && string.Equals(session.Cid, expectedCid, StringComparison.Ordinal))
            {
                _sessions[key] = session with { EditableArtccs = [.. artccs] };
                SaveSessions();
            }
        }
    }

    public void SignOut(string serverUrl)
    {
        string key = NormalizeServer(serverUrl);
        string? refreshToken = null;
        lock (_gate)
        {
            if (_sessions.TryGetValue(key, out StoredSession? session))
            {
                refreshToken = session.RefreshToken;
            }

            _sessions.Remove(key);
            SaveSessions();
        }

        if (!string.IsNullOrEmpty(refreshToken))
        {
            _ = RevokeRefreshTokenAsync(key, refreshToken);
        }
    }

    // Best-effort server-side revocation so a sign-out invalidates the refresh token network-side, not
    // just locally. Failures are swallowed — the local session has already been cleared.
    private async Task RevokeRefreshTokenAsync(string serverUrl, string refreshToken)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["refreshToken"] = refreshToken });
            using HttpResponseMessage response = await _http.PostAsync($"{serverUrl}/auth/logout", content, CancellationToken.None);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.ServerSideLogoutFailedFor(ex, serverUrl);
        }
    }

    private async Task<bool> IsAuthRequiredAsync(string serverUrl, CancellationToken ct)
    {
        try
        {
            using JsonDocument? doc = await GetJsonAsync($"{serverUrl}/auth/required", ct);
            return doc is not null && doc.RootElement.TryGetProperty("required", out JsonElement r) && r.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Default to requiring auth — fail secure if the probe fails.
            _log.AuthRequiredProbeFailedForAssuming(ex, serverUrl);
            return true;
        }
    }

    private async Task<StoredSession?> BrowserLoginAsync(string serverUrl, CancellationToken ct)
    {
        int port = PickFreeLoopbackPort();
        string returnUrl = $"http://127.0.0.1:{port}/cb";

        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        string startUrl = $"{serverUrl}/auth/vatsim/start?return={Uri.EscapeDataString(returnUrl)}";
        _log.OpeningVATSIMLoginFor(serverUrl);

        Process.Start(new ProcessStartInfo { FileName = startUrl, UseShellExecute = true });

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(5));

            Task<HttpListenerContext> contextTask = listener.GetContextAsync();
            Task completed = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, timeoutCts.Token));
            if (completed != contextTask)
            {
                _log.VATSIMLoginTimedOutOrWas(serverUrl);
                return null;
            }

            HttpListenerContext context = await contextTask;
            NameValueCollection query = context.Request.QueryString;
            string? code = query["code"];
            await RespondAndCloseAsync(context, !string.IsNullOrEmpty(code));

            if (query["error"] is { } error)
            {
                _log.VATSIMLoginReturnedErrorFor(error, serverUrl);
                return null;
            }

            if (string.IsNullOrEmpty(code))
            {
                _log.VATSIMLoginReturnedNoExchangeCode(serverUrl);
                return null;
            }

            return await ExchangeCodeAsync(serverUrl, code, ct);
        }
        finally
        {
            listener.Stop();
        }
    }

    // Trades the single-use loopback exchange code for the actual session tokens over a POST, so the
    // access/refresh tokens never travel in the loopback redirect URL.
    private async Task<StoredSession?> ExchangeCodeAsync(string serverUrl, string code, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["code"] = code });
            using HttpResponseMessage response = await _http.PostAsync($"{serverUrl}/auth/exchange", content, ct);
            if (!response.IsSuccessStatusCode)
            {
                _log.TokenExchangeFailedWithStatusFor((int)response.StatusCode, serverUrl);
                return null;
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return SessionFromJson(doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.TokenExchangeFailedFor(ex, serverUrl);
            return null;
        }
    }

    private async Task<StoredSession?> DevLoginAsync(string serverUrl, string? devArtcc, CancellationToken ct)
    {
        try
        {
            string url = $"{serverUrl}/auth/dev";
            if (!string.IsNullOrWhiteSpace(devArtcc))
            {
                url += $"?artcc={Uri.EscapeDataString(devArtcc)}";
            }

            using var content = new StringContent("");
            using HttpResponseMessage response = await _http.PostAsync(url, content, ct);
            if (!response.IsSuccessStatusCode)
            {
                _log.DevTokenRequestFailedWithStatus((int)response.StatusCode, serverUrl);
                return null;
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return SessionFromJson(doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.DevLoginFailedFor(ex, serverUrl);
            return null;
        }
    }

    private async Task<StoredSession?> RefreshAsync(string serverUrl, string refreshToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(refreshToken))
        {
            return null;
        }

        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["refreshToken"] = refreshToken });
            using HttpResponseMessage response = await _http.PostAsync($"{serverUrl}/auth/refresh", content, ct);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("accessToken", out JsonElement at) || at.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            string accessToken = at.GetString()!;

            // The server rotates the refresh token on each refresh and revokes the one just used, so we must
            // store the new refresh token or the next refresh will be rejected.
            string newRefreshToken =
                doc.RootElement.TryGetProperty("refreshToken", out JsonElement rt) && rt.ValueKind == JsonValueKind.String
                    ? rt.GetString()!
                    : refreshToken;

            StoredSession? updated = null;
            lock (_gate)
            {
                if (_sessions.TryGetValue(serverUrl, out StoredSession? session))
                {
                    (DateTime expiresUtc, bool isTrainingStaff) = ReadAccessClaims(accessToken);
                    updated = session with
                    {
                        AccessToken = accessToken,
                        AccessExpiresUtc = expiresUtc,
                        IsTrainingStaff = isTrainingStaff,
                        RefreshToken = newRefreshToken,
                    };
                    _sessions[serverUrl] = updated;
                    SaveSessions();
                }
            }

            return updated;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _log.TokenRefreshFailedFor(ex, serverUrl);
            return null;
        }
    }

    private StoredSession? SessionFromJson(JsonElement root)
    {
        string? accessToken = ReadString(root, "accessToken");
        string? refreshToken = ReadString(root, "refreshToken");
        string? cid = ReadString(root, "cid");
        if (accessToken is null || refreshToken is null || cid is null)
        {
            return null;
        }

        return new StoredSession(
            accessToken,
            refreshToken,
            ReadAccessClaims(accessToken).ExpiresUtc,
            cid,
            ReadString(root, "name") ?? "",
            ReadString(root, "rating") ?? "",
            ReadString(root, "subdivision"),
            root.TryGetProperty("isTrainingStaff", out JsonElement staff) && (staff.ValueKind == JsonValueKind.True),
            ReadString(root, "artcc"),
            EditableArtccs: null
        );
    }

    private static async Task RespondAndCloseAsync(HttpListenerContext context, bool success)
    {
        const string Open = "<html><body style='font-family:sans-serif;background:#252529;color:#ddd'>";
        string body = success
            ? Open + "<h2>YAAT sign-in complete</h2><p>You can close this tab and return to YAAT.</p></body></html>"
            : Open + "<h2>YAAT sign-in failed</h2><p>Return to YAAT and try again.</p></body></html>";
        byte[] bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentType = "text/html";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        using HttpResponseMessage response = await _http.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    // Decodes the JWT payload without validating the signature: 'exp' (unix seconds), so the client knows when to
    // refresh, and 'is_training_staff' (true only for the JSON boolean true), so a role change shows on the next
    // refresh. The server is authoritative on validity and on the tier it enforces.
    private (DateTime ExpiresUtc, bool IsTrainingStaff) ReadAccessClaims(string jwt)
    {
        try
        {
            string[] parts = jwt.Split('.');
            if (parts.Length < 2)
            {
                return (DateTime.UtcNow, false);
            }

            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = (payload.Length % 4) switch
            {
                2 => payload + "==",
                3 => payload + "=",
                _ => payload,
            };

            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            JsonElement root = doc.RootElement;
            bool isTrainingStaff = root.TryGetProperty("is_training_staff", out JsonElement staff) && (staff.ValueKind == JsonValueKind.True);
            DateTime expiresUtc =
                (root.TryGetProperty("exp", out JsonElement exp) && exp.TryGetInt64(out long seconds))
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime
                    : DateTime.UtcNow;
            return (expiresUtc, isTrainingStaff);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            // Unparseable token — treat as already expired so the next call refreshes.
            _log.CouldNotDecodeTheAccessToken(ex);
        }

        return (DateTime.UtcNow, false);
    }

    private static int PickFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static string NormalizeServer(string serverUrl) => serverUrl.TrimEnd('/');

    private static VatsimIdentity ToIdentity(StoredSession s) => new(s.Cid, s.Name, s.Rating, s.Subdivision, s.IsTrainingStaff, s.Artcc);

    private bool TryGetSession(string key, out StoredSession session)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(key, out session!);
        }
    }

    private void Store(string key, StoredSession session)
    {
        lock (_gate)
        {
            _sessions[key] = session;
            SaveSessions();
        }
    }

    private Dictionary<string, StoredSession> LoadSessions()
    {
        try
        {
            if (File.Exists(_sessionFilePath))
            {
                string json = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(_sessionFilePath)));
                Dictionary<string, StoredSession>? loaded = JsonSerializer.Deserialize<Dictionary<string, StoredSession>>(json);
                if (loaded is not null)
                {
                    return new Dictionary<string, StoredSession>(loaded, StringComparer.OrdinalIgnoreCase);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
        {
            _log.FailedToLoadSavedAuthSessions(ex);
        }

        return new Dictionary<string, StoredSession>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveSessions()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_sessionFilePath)!);
            File.WriteAllBytes(_sessionFilePath, Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_sessions))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            _log.FailedToPersistAuthSessions(ex);
        }
    }

    // Session tokens are encrypted at rest with Windows DPAPI (per-user scope). DPAPI is unavailable on
    // non-Windows platforms, so there the file is written as-is — it still lives under the user's profile
    // directory, readable only by that user.
    private static byte[] Protect(byte[] plaintext) =>
        OperatingSystem.IsWindows() ? ProtectedData.Protect(plaintext, optionalEntropy: null, DataProtectionScope.CurrentUser) : plaintext;

    private static byte[] Unprotect(byte[] stored) =>
        OperatingSystem.IsWindows() ? ProtectedData.Unprotect(stored, optionalEntropy: null, DataProtectionScope.CurrentUser) : stored;

    private static string? ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record StoredSession(
        string AccessToken,
        string RefreshToken,
        DateTime AccessExpiresUtc,
        string Cid,
        string Name,
        string Rating,
        string? Subdivision,
        bool IsTrainingStaff,
        string? Artcc,
        IReadOnlyList<string>? EditableArtccs
    );
}

internal static partial class VatsimAuthClientLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Token refresh failed unexpectedly for {Server}")]
    internal static partial void TokenRefreshFailedUnexpectedlyFor(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Server-side logout failed for {Server}")]
    internal static partial void ServerSideLogoutFailedFor(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "auth/required probe failed for {Server}; assuming auth is required")]
    internal static partial void AuthRequiredProbeFailedForAssuming(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Information, Message = "Opening VATSIM login for {Server}")]
    internal static partial void OpeningVATSIMLoginFor(this ILogger logger, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "VATSIM login timed out or was cancelled for {Server}")]
    internal static partial void VATSIMLoginTimedOutOrWas(this ILogger logger, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "VATSIM login returned error '{Error}' for {Server}")]
    internal static partial void VATSIMLoginReturnedErrorFor(this ILogger logger, string error, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "VATSIM login returned no exchange code for {Server}")]
    internal static partial void VATSIMLoginReturnedNoExchangeCode(this ILogger logger, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Token exchange failed with status {Status} for {Server}")]
    internal static partial void TokenExchangeFailedWithStatusFor(this ILogger logger, int status, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Token exchange failed for {Server}")]
    internal static partial void TokenExchangeFailedFor(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dev token request failed with status {Status} for {Server}")]
    internal static partial void DevTokenRequestFailedWithStatus(this ILogger logger, int status, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dev login failed for {Server}")]
    internal static partial void DevLoginFailedFor(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Token refresh failed for {Server}")]
    internal static partial void TokenRefreshFailedFor(this ILogger logger, Exception ex, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not decode the access token's claims; treating it as expired and not training staff")]
    internal static partial void CouldNotDecodeTheAccessToken(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load saved auth sessions; starting fresh")]
    internal static partial void FailedToLoadSavedAuthSessions(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to persist auth sessions")]
    internal static partial void FailedToPersistAuthSessions(this ILogger logger, Exception ex);
}

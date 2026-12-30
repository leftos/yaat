using System.Runtime.InteropServices.JavaScript;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Client.Tdls.Services;
using Yaat.Client.Tdls.ViewModels;
using Yaat.Sim;

namespace Yaat.VTdls.Web;

/// <summary>Browser interop for the tab title — the JS side lives in wwwroot/main.js.</summary>
internal static partial class BrowserTitleInterop
{
    [JSImport("globalThis.yaatSetTitle")]
    internal static partial void SetTitle(string title);
}

/// <summary>Browser interop for the session cookie — the JS side lives in wwwroot/main.js.</summary>
internal static partial class BrowserSessionInterop
{
    /// <summary>
    /// Calls <c>/auth/token</c>, which re-mints the yaat_session access cookie; returns the HTTP status, or 0 when the
    /// request got no answer (network down).
    /// </summary>
    [JSImport("globalThis.yaatRefreshSession")]
    [return: JSMarshalAs<JSType.Promise<JSType.Number>>]
    internal static partial Task<int> RefreshSessionAsync();
}

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Lives as long as the browser tab."
)]
public partial class MainView : UserControl
{
    private static readonly ILogger Log = SimLog.CreateLogger("Yaat.VTdls.Web.MainView");

    /// <summary>localStorage key used to persist the vTDLS dark-mode preference across reloads.</summary>
    private const string DarkModeStorageKey = "yaat-vtdls-dark-mode";

    private readonly BrowserTdlsTransport _connection = new();
    private readonly Dictionary<string, string> _queryParams;

    // The access token in the session cookie lives 60 minutes; refreshed every 45 it is always valid for a reconnect.
    private readonly DispatcherTimer _sessionRefreshTimer = new() { Interval = TimeSpan.FromMinutes(45) };

    /// <summary>
    /// The arguments of the last room join started (forgotten when the server answers null), so a reconnect can join the
    /// same room again.
    /// </summary>
    private (string RoomId, string Initials, string Artcc)? _lastJoin;

    /// <summary>The wait for a room to become available, while no room has been joined yet.</summary>
    private Action<string>? _roomAvailableHandler;

    // While the connection is down, a failed session refresh is retried this often until one succeeds or the connection
    // is back; after the automatic reconnect gives up, the connect itself is retried as often.
    private static readonly TimeSpan ConnectionRetryInterval = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _sessionRetryTimer = new() { Interval = ConnectionRetryInterval };

    /// <summary>True while the page reconnects after the automatic reconnect gave up, so a second Closed starts no second loop.</summary>
    private bool _restartingAfterClose;

    /// <summary>True while a session refresh of the down-connection path runs, so a retry tick starts no second one.</summary>
    private bool _refreshInFlight;

    /// <summary>The server refused the session (HTTP 401): retries stop until a reconnect proves otherwise.</summary>
    private bool _sessionExpired;

    /// <summary>A failure to reach the server on refresh was logged in this outage.</summary>
    private bool _refreshFailureLogged;

    /// <summary>A failed connect of the restart loop was logged in this outage.</summary>
    private bool _connectFailureLogged;

    public MainView()
    {
        InitializeComponent();

        _queryParams = ParseQuery(App.LocationSearch);

        // Restore the dark-mode preference before the view-model reaches the VTdlsView:
        // the view applies its palette from IsDarkMode when its DataContext is set (its
        // constructor starts it light), so the editor opens in the right palette on the
        // very first render rather than flashing light-then-dark.
        bool savedDarkMode = LoadSavedDarkMode();

        var vm = new VTdlsViewModel(_connection, sendCommand: SendCommandAsync, getUserInitials: () => _queryParams.GetValueOrDefault("initials", ""))
        {
            IsDarkMode = savedDarkMode,
        };

        // Flip the Application-wide theme variant with the controller's dark-mode
        // preference so the page chrome outside the VTdlsView (the status bar's
        // themed brushes in App.axaml) matches it. The VTdlsView pins its own
        // theme variant and colours its controls itself.
        ApplyApplicationTheme(savedDarkMode);

        // Persist + propagate any subsequent toggle from the Facility Menu.
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VTdlsViewModel.IsDarkMode))
            {
                SaveDarkMode(vm.IsDarkMode);
                ApplyApplicationTheme(vm.IsDarkMode);
            }
            if (e.PropertyName == nameof(VTdlsViewModel.FacilityId))
            {
                RefreshPageTitle(vm);
            }
        };

        // Reflect the pending-DCL count and facility in the browser tab title
        // ("(2) OAK - vTDLS (YAAT)") so a controller working another window sees
        // new clearance requests land.
        vm.DclItems.CollectionChanged += (_, _) => RefreshPageTitle(vm);

        // A reconnect puts the new connection in the lobby only, so the room is joined again; a scenario load or
        // unload changes the facility page and its items, so the page is fetched again.
        _connection.Reconnected += _ => Dispatcher.UIThread.Post(() => OnReconnected(vm));
        // The session cookie is refreshed on a timer and when the connection drops; a refresh that fails while the
        // connection is down is retried every few seconds until one succeeds, so the reconnect attempts after it carry
        // a valid cookie even when the access token's hour has passed. When the automatic reconnect gives up (Closed),
        // the page refreshes the cookie, connects again and rejoins the room itself.
        _connection.Reconnecting += _ => Dispatcher.UIThread.Post(StartSessionRefreshOnDrop);
        _connection.Closed += _ => Dispatcher.UIThread.Post(() => StartRestartAfterClose(vm));
        _sessionRefreshTimer.Tick += (_, _) => _ = RefreshSessionAsync("timer");
        _sessionRefreshTimer.Start();
        _sessionRetryTimer.Tick += (_, _) => _ = RefreshSessionWhileDownAsync("retry");
        _connection.ScenarioLoaded += () => Dispatcher.UIThread.Post(() => _ = BootstrapFacilityAsync(vm, "Scenario loaded"));
        _connection.ScenarioUnloaded += () => Dispatcher.UIThread.Post(() => _ = BootstrapFacilityAsync(vm, "Scenario unloaded"));

        UserControl? tdlsView = this.FindControl<UserControl>("TdlsView");
        tdlsView?.DataContext = vm;

        if (HasIdentity())
        {
            SetStatus("Initializing…");
            _ = ConnectAndAutoJoinAsync(vm);
        }
        else
        {
            // The static sign-in page in wwwroot/index.html authenticates with VATSIM and fills in the
            // initials/ARTCC params before loading the WASM, so this branch should never run via the
            // normal flow. Recovery hint for the URL-mangled case.
            SetStatus("No initials or ARTCC in the page address. Open /vtdls/ again to sign in and set them.");
        }
    }

    private static bool LoadSavedDarkMode()
    {
        try
        {
            return string.Equals(BrowserStorage.GetItem(DarkModeStorageKey), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            // localStorage can throw under private-browsing modes or strict
            // cookie policies. Fall back to the default (light) and continue;
            // the toggle still works in-session, it just won't persist.
            Log.ReadingFromLocalStorageFailedDefaultingTo(ex, DarkModeStorageKey);
            return false;
        }
    }

    private static void SaveDarkMode(bool value)
    {
        try
        {
            BrowserStorage.SetItem(DarkModeStorageKey, value ? "true" : "false");
        }
        catch (Exception ex)
        {
            Log.WritingToLocalStorageFailed(ex, DarkModeStorageKey);
        }
    }

    private static void ApplyApplicationTheme(bool dark) =>
        Application.Current?.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;

    private static void RefreshPageTitle(VTdlsViewModel vm)
    {
        try
        {
            BrowserTitleInterop.SetTitle(ClientProductTitle.Build(vm.DclItems.Count, vm.FacilityId, "vTDLS", includeYaatSuffix: true));
        }
        catch (Exception ex)
        {
            // A missing/renamed JS hook must never take the TDLS UI down with it.
            Log.SettingDocumentTitleFailed(ex);
        }
    }

    /// <summary>Starts a session refresh when the connection drops; a failed one is retried while it stays down.</summary>
    private void StartSessionRefreshOnDrop() => _ = RefreshSessionWhileDownAsync("reconnecting");

    /// <summary>
    /// Refreshes the session cookie while the connection is down. One refresh runs at a time (a retry tick during one
    /// does nothing). A refusal means the session has expired and ends the retries; another failure starts (or keeps)
    /// the retry timer unless the restart loop owns the refresh; a success or a connection that is back stops it.
    /// Null when no refresh ran.
    /// </summary>
    private async Task<SessionRefresh?> RefreshSessionWhileDownAsync(string reason)
    {
        if (_connection.IsConnected || _sessionExpired)
        {
            _sessionRetryTimer.Stop();
            return null;
        }
        if (_refreshInFlight)
        {
            return null;
        }
        _refreshInFlight = true;
        SessionRefresh result;
        try
        {
            result = await RefreshSessionAsync(reason);
        }
        finally
        {
            _refreshInFlight = false;
        }
        UpdateRetryTimer(result);
        return result;
    }

    private void UpdateRetryTimer(SessionRefresh result)
    {
        if (result == SessionRefresh.Refused)
        {
            OnSessionExpired();
        }
        else if ((result == SessionRefresh.Refreshed) || _connection.IsConnected || _restartingAfterClose)
        {
            _sessionRetryTimer.Stop();
        }
        else
        {
            _sessionRetryTimer.Start();
        }
    }

    /// <summary>The server refused the session cookie: no retry can succeed, so they stop and the user is told to sign in.</summary>
    private void OnSessionExpired()
    {
        _sessionExpired = true;
        _sessionRetryTimer.Stop();
        SetStatus("Sign-in expired — reload this page and sign in");
    }

    /// <summary>
    /// Refreshes the session cookie the hub connection authenticates with: its access token lives an hour, so a page kept
    /// open longer would have every reconnect refused. A refusal is always logged; a failure to reach the server is
    /// logged once per outage (until a refresh succeeds again).
    /// </summary>
    private async Task<SessionRefresh> RefreshSessionAsync(string reason)
    {
        try
        {
            int status = await BrowserSessionInterop.RefreshSessionAsync();
            SessionRefresh result = ClassifyRefresh(status);
            LogRefresh(result, reason, status, null);
            return result;
        }
        catch (Exception ex)
        {
            LogRefresh(SessionRefresh.Unreachable, reason, 0, ex);
            return SessionRefresh.Unreachable;
        }
    }

    /// <summary>
    /// A 2xx refreshed the cookie; a 401 is the server refusing the session; anything else (0: no answer) is a failure
    /// to reach it.
    /// </summary>
    private static SessionRefresh ClassifyRefresh(int status) =>
        status switch
        {
            >= 200 and < 300 => SessionRefresh.Refreshed,
            401 => SessionRefresh.Refused,
            _ => SessionRefresh.Unreachable,
        };

    private void LogRefresh(SessionRefresh result, string reason, int status, Exception? ex)
    {
        if (result == SessionRefresh.Refreshed)
        {
            _refreshFailureLogged = false;
        }
        else if (result == SessionRefresh.Refused)
        {
            Log.SessionRefreshWasRefusedHTTP401(reason);
        }
        else if (!_refreshFailureLogged)
        {
            _refreshFailureLogged = true;
            Log.SessionRefreshFailedHTTP0Is(ex, reason, status);
        }
    }

    /// <summary>
    /// The automatic reconnect gave up (Closed): the page refreshes the session cookie, connects again (retried every
    /// few seconds until it succeeds or the session is refused) and rejoins the last room, or looks the room up again
    /// when none was joined. A Closed while this runs, or one raised once the page is connected again (the new connect
    /// disposes the old connection), starts nothing.
    /// </summary>
    private void StartRestartAfterClose(VTdlsViewModel vm) => _ = RestartAfterCloseAsync(vm);

    private async Task RestartAfterCloseAsync(VTdlsViewModel vm)
    {
        if (_restartingAfterClose || _connection.IsConnected || _sessionExpired)
        {
            return;
        }
        _restartingAfterClose = true;
        bool connected;
        try
        {
            connected = await ReconnectUntilConnectedAsync();
        }
        finally
        {
            _restartingAfterClose = false;
        }
        if (!connected)
        {
            return;
        }
        _sessionRetryTimer.Stop();
        OnConnectionRestored();
        if (_lastJoin is null)
        {
            await FindAndJoinRoomAsync(vm, _queryParams.GetValueOrDefault("initials", ""), _queryParams.GetValueOrDefault("artcc", ""));
        }
        else
        {
            RejoinLastRoom(vm);
        }
    }

    /// <summary>Owns the session refresh while it runs (the retry timer stays off); false when the session was refused.</summary>
    private async Task<bool> ReconnectUntilConnectedAsync()
    {
        string serverUrl = ServerUrl();
        _sessionRetryTimer.Stop();
        while (!_sessionExpired)
        {
            SetStatus("Connection lost — reconnecting…");
            await RefreshSessionWhileDownAsync("closed");
            if (_sessionExpired)
            {
                break;
            }
            if (await TryConnectAsync(serverUrl))
            {
                return true;
            }
            await Task.Delay(ConnectionRetryInterval);
        }
        return false;
    }

    /// <summary>One connect attempt of the restart loop; a failure is logged once per outage.</summary>
    private async Task<bool> TryConnectAsync(string serverUrl)
    {
        try
        {
            await _connection.ConnectAsync(serverUrl);
            _connectFailureLogged = false;
            Log.ConnectedAgainAfterTheConnectionClosed();
            return true;
        }
        catch (Exception ex)
        {
            if (!_connectFailureLogged)
            {
                _connectFailureLogged = true;
                Log.ReconnectingAfterTheConnectionClosedFailed(ex, ConnectionRetryInterval.TotalSeconds);
            }
            return false;
        }
    }

    /// <summary>How a session refresh ended: refreshed, refused by the server (HTTP 401), or the server not reached.</summary>
    private enum SessionRefresh
    {
        Refreshed,
        Refused,
        Unreachable,
    }

    private string ServerUrl() => _queryParams.GetValueOrDefault("server", App.LocationOrigin);

    /// <summary>
    /// Waits for the server to say a room is available for this CID, then joins it. The wait is dropped when it starts a
    /// join, so a second push or a rejoin cannot run a join beside it, and taken up again only if the server answers null.
    /// </summary>
    private void WaitForRoom(VTdlsViewModel vm, string initials, string artcc)
    {
        StopWaitingForRoom();
        _roomAvailableHandler = roomId => Dispatcher.UIThread.Post(() => _ = JoinAvailableRoomAsync(vm, roomId, initials, artcc));
        _connection.RoomAvailableForCid += _roomAvailableHandler;
    }

    private async Task JoinAvailableRoomAsync(VTdlsViewModel vm, string roomId, string initials, string artcc)
    {
        if (!vm.IsConnected || (_roomAvailableHandler is null))
        {
            return;
        }
        StopWaitingForRoom();
        JoinOutcome outcome = await JoinRoomAsync(vm, roomId, initials, artcc);
        if (outcome == JoinOutcome.AnsweredNull)
        {
            WaitForRoom(vm, initials, artcc);
        }
    }

    /// <summary>How a room join ended: joined, the server answered null (no such room), or the call failed.</summary>
    private enum JoinOutcome
    {
        Joined,
        AnsweredNull,
        Failed,
    }

    private void SetStatus(string text)
    {
        TextBlock? bar = this.FindControl<TextBlock>("StatusBar");
        bar?.Text = text;
    }

    private static Dictionary<string, string> ParseQuery(string search)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(search))
        {
            return dict;
        }
        string trimmed = search.StartsWith('?') ? search[1..] : search;
        foreach (string pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                continue;
            }
            string key = Uri.UnescapeDataString(pair[..eq]);
            string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            dict[key] = val;
        }
        return dict;
    }

    private bool HasIdentity() =>
        !string.IsNullOrWhiteSpace(_queryParams.GetValueOrDefault("initials")) && !string.IsNullOrWhiteSpace(_queryParams.GetValueOrDefault("artcc"));

    /// <summary>Sends a command and returns the server's result, or null when not connected or the send threw.</summary>
    private async Task<CommandResultDto?> SendCommandAsync(string callsign, string command, string initials)
    {
        if (!_connection.IsConnected)
        {
            return null;
        }
        string resolvedInitials = !string.IsNullOrWhiteSpace(initials) ? initials : _queryParams.GetValueOrDefault("initials", "");
        try
        {
            return await _connection.SendCommandAsync(callsign, command, resolvedInitials);
        }
        catch (Exception ex)
        {
            Log.SendCommandFailed(ex, command);
            return null;
        }
    }

    /// <summary>
    /// Live connect path. Server URL defaults to the current origin (yaat-server hosts /vtdls/).
    /// Override via <c>?server=...</c> for cross-origin cases (mostly dev). The VATSIM identity comes
    /// from the same-origin session cookie established by the sign-in page, so the server resolves the
    /// CID itself; we auto-join the room bound to that CID.
    /// </summary>
    private async Task ConnectAndAutoJoinAsync(VTdlsViewModel vm)
    {
        string serverUrl = ServerUrl();
        string initials = _queryParams.GetValueOrDefault("initials", "");
        string artcc = _queryParams.GetValueOrDefault("artcc", "");
        string explicitRoomId = _queryParams.GetValueOrDefault("room", "");

        try
        {
            string what = string.IsNullOrEmpty(serverUrl) ? "the YAAT server" : serverUrl;
            LogConnecting(what);
            SetStatus($"Connecting to {what}…");
            await _connection.ConnectAsync(serverUrl);
            SetStatus($"Connected to {what} — looking for your room…");
        }
        catch (Exception ex)
        {
            Log.ConnectFailed(ex);
            SetStatus($"Could not connect: {ex.Message.TrimEnd('.')}. Reload this page to try again.");
            return;
        }

        if (!string.IsNullOrEmpty(explicitRoomId))
        {
            SetStatus($"Joining room {explicitRoomId}…");
            await JoinRoomAsync(vm, explicitRoomId, initials, artcc);
            return;
        }

        await FindAndJoinRoomAsync(vm, initials, artcc);
    }

    /// <summary>
    /// Looks up the room bound to this CID and joins it, or waits for one to become available (the status bar says so);
    /// run at start and after a restart that had no room joined.
    /// </summary>
    private async Task FindAndJoinRoomAsync(VTdlsViewModel vm, string initials, string artcc)
    {
        StopWaitingForRoom();
        try
        {
            BrowserTdlsRoomInfoDto? room = await _connection.FindRoomForMyCidAsync();
            if (room is null)
            {
                Log.NoActiveRoomFoundYetWill();
                SetStatus("Connected — waiting for a room to open…");
                WaitForRoom(vm, initials, artcc);
                return;
            }
            SetStatus($"Connected — joining room {room.RoomId} ({room.CreatorInitials})…");
            await JoinRoomAsync(vm, room.RoomId, initials, artcc);
        }
        catch (Exception ex)
        {
            Log.AutoJoinLookupFailed(ex);
            SetStatus($"Could not look for your room: {ex.Message.TrimEnd('.')}. Reload this page to try again.");
        }
    }

    private static void LogConnecting(string what) => Log.ConnectingTo(what);

    /// <summary>Joins the room and bootstraps its facility page; returns how the join ended.</summary>
    private async Task<JoinOutcome> JoinRoomAsync(VTdlsViewModel vm, string roomId, string initials, string artcc)
    {
        // Remembered from the start, so a connection dropped during this very join still rejoins on reconnect.
        _lastJoin = (roomId, initials, artcc);
        try
        {
            BrowserTdlsJoinRoomResultDto? state = await _connection.JoinRoomAsync(roomId, initials, artcc, ClientKind.VTdls);
            if (state is null)
            {
                _lastJoin = null;
                Log.JoinRoomReturnedNullState(roomId);
                SetStatus($"Could not join room {roomId}: it may have ended.");
                return JoinOutcome.AnsweredNull;
            }
            StopWaitingForRoom();
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.JoinedAsScenario(roomId, initials, state.ScenarioName ?? "(none)");
            }
            string joined = $"Joined {roomId} ({state.ScenarioName ?? "no scenario"})";
            SetStatus($"{joined} — loading vTDLS…");
            await BootstrapFacilityAsync(vm, joined);
            return JoinOutcome.Joined;
        }
        catch (Exception ex)
        {
            Log.JoinRoomFailed(ex, roomId);
            SetStatus($"Could not join room {roomId}: {ex.Message.TrimEnd('.')}.");
            return JoinOutcome.Failed;
        }
    }

    /// <summary>
    /// Puts the page on the facility the position can open now, after a join, a rejoin or a scenario change: the
    /// accessible list is refetched (a scenario change can change it), the page already shown is reloaded so a
    /// configuration changed meanwhile is picked up, another choice is switched to, and with nothing accessible the
    /// page is emptied. <paramref name="statusPrefix"/> leads the status line that reports the outcome.
    /// </summary>
    private async Task BootstrapFacilityAsync(VTdlsViewModel vm, string statusPrefix)
    {
        // The page and status always reflect the latest bootstrap started: after each await, one that a newer
        // bootstrap overtook leaves both alone. A page fetch already under way is dropped by the view-model itself.
        int generation = ++_bootstrapGeneration;
        await vm.RefreshAccessibleFacilitiesAsync();
        if (generation != _bootstrapGeneration)
        {
            return;
        }
        AccessibleFacilityDto? facility = ChooseFacility(vm);
        if (facility is null)
        {
            vm.Clear();
            SetStatus($"{statusPrefix} — no TDLS facility to show");
            return;
        }
        if (string.Equals(facility.FacilityId, vm.FacilityId, StringComparison.Ordinal))
        {
            await vm.ReloadFacilityAsync();
        }
        else
        {
            await vm.SwitchFacilityAsync(facility.FacilityId);
        }
        if (generation != _bootstrapGeneration)
        {
            return;
        }
        SetStatus($"{statusPrefix} — TDLS facility {facility.FacilityName}");
    }

    /// <summary>Counts facility bootstraps started, so an older one can tell a newer one has overtaken it.</summary>
    private int _bootstrapGeneration;

    /// <summary>The automatic reconnect succeeded: the session retry stops and the room is rejoined, or looked up when none was joined.</summary>
    private void OnReconnected(VTdlsViewModel vm)
    {
        _sessionRetryTimer.Stop();
        OnConnectionRestored();
        if (_lastJoin is null)
        {
            _ = FindAndJoinRoomAsync(vm, _queryParams.GetValueOrDefault("initials", ""), _queryParams.GetValueOrDefault("artcc", ""));
        }
        else
        {
            RejoinLastRoom(vm);
        }
    }

    /// <summary>Clears the outage flags once a connect succeeded, on the automatic reconnect and the restart alike.</summary>
    private void OnConnectionRestored()
    {
        _sessionExpired = false;
        _refreshFailureLogged = false;
        _connectFailureLogged = false;
    }

    /// <summary>Drops the wait for a room to become available, so it cannot start a second join beside a rejoin.</summary>
    private void StopWaitingForRoom()
    {
        if (_roomAvailableHandler is null)
        {
            return;
        }
        _connection.RoomAvailableForCid -= _roomAvailableHandler;
        _roomAvailableHandler = null;
    }

    /// <summary>
    /// The facility a join opens: the one already shown while the position can still open it (a rejoin keeps the
    /// controller's page), else the first leaf facility. A consolidated parent is never the default — its merged
    /// page is an explicit choice, same as on the desktop.
    /// </summary>
    private static AccessibleFacilityDto? ChooseFacility(VTdlsViewModel vm) =>
        vm.AccessibleFacilities.FirstOrDefault(f => string.Equals(f.FacilityId, vm.FacilityId, StringComparison.Ordinal))
        ?? vm.AccessibleFacilities.FirstOrDefault(f => !f.IsConsolidated)
        ?? vm.AccessibleFacilities.FirstOrDefault();

    /// <summary>
    /// Joins the last room again after a reconnect (the join then bootstraps the facility page); nothing to do before a
    /// join has started.
    /// </summary>
    private void RejoinLastRoom(VTdlsViewModel vm)
    {
        if (_lastJoin is not { } last)
        {
            return;
        }
        Log.ReconnectedRejoining(last.RoomId);
        SetStatus($"Reconnected — rejoining room {last.RoomId}…");
        _ = JoinRoomAsync(vm, last.RoomId, last.Initials, last.Artcc);
    }
}

internal static partial class MainViewLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading {Key} from localStorage failed; defaulting to light")]
    internal static partial void ReadingFromLocalStorageFailedDefaultingTo(this ILogger logger, Exception ex, string key);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Writing {Key} to localStorage failed")]
    internal static partial void WritingToLocalStorageFailed(this ILogger logger, Exception ex, string key);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting document.title failed")]
    internal static partial void SettingDocumentTitleFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Session refresh ({Reason}) was refused (HTTP 401): the session has expired")]
    internal static partial void SessionRefreshWasRefusedHTTP401(this ILogger logger, string reason);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Session refresh ({Reason}) failed (HTTP {Status}; 0 is no answer); not logged again until one succeeds"
    )]
    internal static partial void SessionRefreshFailedHTTP0Is(this ILogger logger, Exception? ex, string reason, int status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected again after the connection closed")]
    internal static partial void ConnectedAgainAfterTheConnectionClosed(this ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Reconnecting after the connection closed failed; retrying every {Seconds} s, not logged again until it succeeds"
    )]
    internal static partial void ReconnectingAfterTheConnectionClosedFailed(this ILogger logger, Exception ex, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "SendCommand failed: {Command}")]
    internal static partial void SendCommandFailed(this ILogger logger, Exception ex, string command);

    [LoggerMessage(Level = LogLevel.Error, Message = "Connect failed")]
    internal static partial void ConnectFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "No active room found yet; will auto-join when one becomes available")]
    internal static partial void NoActiveRoomFoundYetWill(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auto-join lookup failed")]
    internal static partial void AutoJoinLookupFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Connecting to {Server}")]
    internal static partial void ConnectingTo(this ILogger logger, string server);

    [LoggerMessage(Level = LogLevel.Warning, Message = "JoinRoom {RoomId} returned null state")]
    internal static partial void JoinRoomReturnedNullState(this ILogger logger, string roomId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Joined {RoomId} as {Initials}; scenario={Scenario}")]
    internal static partial void JoinedAsScenario(this ILogger logger, string roomId, string initials, string scenario);

    [LoggerMessage(Level = LogLevel.Warning, Message = "JoinRoom {RoomId} failed")]
    internal static partial void JoinRoomFailed(this ILogger logger, Exception ex, string roomId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconnected; rejoining {RoomId}")]
    internal static partial void ReconnectedRejoining(this ILogger logger, string roomId);
}

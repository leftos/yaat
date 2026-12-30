using System.Globalization;
using System.Runtime.InteropServices.JavaScript;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim;

namespace Yaat.VStrips.Web;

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
    private static readonly ILogger Log = SimLog.CreateLogger("Yaat.VStrips.Web.MainView");

    // The bay zoom as an integer percent, the unit the desktop saves it in.
    private const string ZoomStorageKey = "yaat.vstrips.zoomPercent";

    // The selected bay, one key per facility (the key ends in the facility id).
    private const string BayStorageKeyPrefix = "yaat.vstrips.bay.";

    private static bool s_zoomSaveFailureLogged;

    private static bool s_baySaveFailureLogged;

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

    private readonly BrowserStripsTransport _connection = new();
    private readonly Dictionary<string, string> _queryParams;

    public MainView()
    {
        InitializeComponent();

        _queryParams = ParseQuery(App.LocationSearch);

        var vm = new VStripsViewModel(
            _connection,
            sendCommand: SendCommandAsync,
            getUserInitials: () => _queryParams.GetValueOrDefault("initials", ""),
            autoBootstrapFromScenarioLoaded: true
        );

        // Reflect the pending-strip count and facility in the browser tab title
        // ("(3) OAK - vStrips (YAAT)") so a controller working another window sees
        // new strips land and can tell facility tabs apart.
        vm.Printer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StripPrinterViewModel.PendingCount))
            {
                RefreshPageTitle(vm);
            }
        };
        // The bay zoom (zoom buttons and two-finger pinch) is saved in the
        // browser's localStorage and restored at start, as the desktop saves it
        // in its preferences.
        RestoreZoom(vm);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VStripsViewModel.FacilityId))
            {
                RefreshPageTitle(vm);
            }
            else if ((e.PropertyName == nameof(VStripsViewModel.ZoomScale)) && !vm.IsZoomGestureActive)
            {
                SaveZoom(vm.ZoomScale);
            }
            else if ((e.PropertyName == nameof(VStripsViewModel.IsZoomGestureActive)) && !vm.IsZoomGestureActive)
            {
                // A pinch changes the zoom on every finger move: saved once, when it ends.
                SaveZoom(vm.ZoomScale);
            }
        };

        // The selected bay is saved per facility and restored when that facility's bays next arrive (a reload).
        vm.SavedBayIdForFacility = LoadSavedBay;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(VStripsViewModel.SelectedBay))
            {
                SaveBay(vm.FacilityId, vm.SelectedBay?.BayId);
            }
        };

        // A reconnect puts the new connection in the lobby only, so the room is joined again (the join's bay config
        // keeps the selected bay and the server resends the strips).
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

        UserControl? stripsView = this.FindControl<UserControl>("StripsView");
        stripsView?.DataContext = vm;

        if (HasIdentity())
        {
            SetStatus("Initializing…");
            _ = ConnectAndAutoJoinAsync(vm);
        }
        else
        {
            // The static sign-in page in wwwroot/index.html authenticates with VATSIM and fills in the
            // initials/ARTCC params before loading the WASM, so this branch should never run via the
            // normal flow. Show a recovery hint for the URL-mangled case.
            SetStatus("No initials or ARTCC in the page address. Open /vstrips/ again to sign in and set them.");
        }
    }

    private static void RefreshPageTitle(VStripsViewModel vm)
    {
        try
        {
            BrowserTitleInterop.SetTitle(ClientProductTitle.Build(vm.Printer.PendingCount, vm.FacilityId, "vStrips", includeYaatSuffix: true));
        }
        catch (Exception ex)
        {
            // A missing/renamed JS hook must never take the strips UI down with it.
            Log.SettingDocumentTitleFailed(ex);
        }
    }

    /// <summary>Sets the zoom from the saved percent, clamped to the zoom range; a missing or unreadable value leaves the default.</summary>
    private static void RestoreZoom(VStripsViewModel vm)
    {
        try
        {
            if (int.TryParse(BrowserStorage.GetItem(ZoomStorageKey), NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent))
            {
                vm.ZoomScale = Math.Clamp(percent / 100.0, VStripsViewModel.MinZoomScale, VStripsViewModel.MaxZoomScale);
            }
        }
        catch (Exception ex)
        {
            // Storage disabled (private mode, quota) must never take the strips UI down.
            Log.ReadingTheSavedZoomFailed(ex);
        }
    }

    private static void SaveZoom(double zoomScale)
    {
        try
        {
            BrowserStorage.SetItem(ZoomStorageKey, ((int)Math.Round(zoomScale * 100)).ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex)
        {
            // Logged once: storage that refuses one write refuses them all.
            if (!s_zoomSaveFailureLogged)
            {
                s_zoomSaveFailureLogged = true;
                Log.SavingTheZoomFailed(ex);
            }
        }
    }

    /// <summary>The bay saved for the facility, or null when none is saved or storage cannot be read.</summary>
    private static string? LoadSavedBay(string facilityId)
    {
        try
        {
            return BrowserStorage.GetItem(BayStorageKeyPrefix + facilityId);
        }
        catch (Exception ex)
        {
            Log.ReadingTheSavedBayFailed(ex);
            return null;
        }
    }

    /// <summary>Saves the selected bay for the facility; a clear selection (a config being applied) saves nothing.</summary>
    private static void SaveBay(string? facilityId, string? bayId)
    {
        if ((facilityId is null) || (bayId is null))
        {
            return;
        }
        try
        {
            BrowserStorage.SetItem(BayStorageKeyPrefix + facilityId, bayId);
        }
        catch (Exception ex)
        {
            // Logged once: storage that refuses one write refuses them all.
            if (!s_baySaveFailureLogged)
            {
                s_baySaveFailureLogged = true;
                Log.SavingTheSelectedBayFailed(ex);
            }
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
    private void StartRestartAfterClose(VStripsViewModel vm) => _ = RestartAfterCloseAsync(vm);

    private async Task RestartAfterCloseAsync(VStripsViewModel vm)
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
    private void WaitForRoom(VStripsViewModel vm, string initials, string artcc)
    {
        StopWaitingForRoom();
        _roomAvailableHandler = roomId => Dispatcher.UIThread.Post(() => _ = JoinAvailableRoomAsync(vm, roomId, initials, artcc));
        _connection.RoomAvailableForCid += _roomAvailableHandler;
    }

    private async Task JoinAvailableRoomAsync(VStripsViewModel vm, string roomId, string initials, string artcc)
    {
        if (!vm.IsConnected || (_roomAvailableHandler is null))
        {
            return;
        }
        StopWaitingForRoom();
        (JoinOutcome outcome, _) = await JoinRoomAsync(vm, roomId, initials, artcc);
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

    private async Task SendCommandAsync(string callsign, string command, string initials)
    {
        if (!_connection.IsConnected)
        {
            return;
        }
        // VStripsViewModel pulls initials from its UserPreferences argument,
        // which we pass null in WASM (no filesystem). Fall back to whatever
        // the URL query string carried so the server log doesn't show a
        // bare "(from )" on every command. Same identity that's sent on
        // JoinRoom — keeps the controller's two-letter initials consistent
        // across the join + every subsequent action.
        string resolvedInitials = !string.IsNullOrWhiteSpace(initials) ? initials : _queryParams.GetValueOrDefault("initials", "");
        try
        {
            await _connection.SendCommandAsync(callsign, command, resolvedInitials);
        }
        catch (Exception ex)
        {
            Log.SendCommandFailed(ex, command);
        }
    }

    /// <summary>
    /// Live connect path. Server URL defaults to the current origin (yaat-server hosts /vstrips/).
    /// Override via <c>?server=...</c> for cross-origin cases (mostly dev). The VATSIM identity comes
    /// from the same-origin session cookie established by the sign-in page, so the server resolves the
    /// CID itself; we auto-join the room bound to that CID.
    /// </summary>
    private async Task ConnectAndAutoJoinAsync(VStripsViewModel vm)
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
    private async Task FindAndJoinRoomAsync(VStripsViewModel vm, string initials, string artcc)
    {
        StopWaitingForRoom();
        try
        {
            BrowserRoomInfoDto? room = await _connection.FindRoomForMyCidAsync();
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

    /// <summary>Joins the room and applies its bay config; returns how it ended and the facility the join applied.</summary>
    private async Task<(JoinOutcome Outcome, string? FacilityId)> JoinRoomAsync(VStripsViewModel vm, string roomId, string initials, string artcc)
    {
        // Remembered from the start, so a connection dropped during this very join still rejoins on reconnect.
        _lastJoin = (roomId, initials, artcc);
        try
        {
            BrowserJoinRoomResultDto? state = await _connection.JoinRoomAsync(roomId, initials, artcc, ClientKind.VStrips);
            if (state is null)
            {
                _lastJoin = null;
                Log.JoinRoomReturnedNullState(roomId);
                SetStatus($"Could not join room {roomId}: it may have ended.");
                return (JoinOutcome.AnsweredNull, null);
            }
            StopWaitingForRoom();
            int bayCount = state.FlightStripsConfig?.Bays?.Length ?? 0;
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.JoinedAsScenarioFacilityBays(
                    roomId,
                    initials,
                    state.ScenarioName ?? "(none)",
                    state.FlightStripsConfig?.FacilityName ?? "(none)",
                    bayCount
                );
            }
            SetStatus(JoinedStatus(roomId, state, bayCount));
            vm.ApplyBayConfig(state.FlightStripsConfig);
            _ = vm.RefreshAccessibleFacilitiesAsync();
            return (JoinOutcome.Joined, state.FlightStripsConfig?.FacilityId);
        }
        catch (Exception ex)
        {
            Log.JoinRoomFailed(ex, roomId);
            SetStatus($"Could not join room {roomId}: {ex.Message.TrimEnd('.')}.");
            return (JoinOutcome.Failed, null);
        }
    }

    private static string JoinedStatus(string roomId, BrowserJoinRoomResultDto state, int bayCount) =>
        state.FlightStripsConfig is null
            ? $"Joined {roomId} ({state.ScenarioName ?? "no scenario"}) — {NoStripsText(NoStrips.ReasonFor(state.ScenarioName))}"
            : $"Joined {roomId} ({state.ScenarioName ?? "no scenario"}) — facility {state.FlightStripsConfig.FacilityName}, {Bays(bayCount)}";

    private static string NoStripsText(NoStripsReason reason) =>
        (reason == NoStripsReason.NoScenario) ? "no flight strips; load a scenario to get them" : "this position has no flight strips";

    private static string Bays(int count) => (count == 1) ? "1 bay" : $"{count} bays";

    /// <summary>The automatic reconnect succeeded: the session retry stops and the room is rejoined, or looked up when none was joined.</summary>
    private void OnReconnected(VStripsViewModel vm)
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
    /// Joins the last room again after a reconnect (the join then applies the bay config and the server resends the
    /// strips); nothing to do before a join has started.
    /// </summary>
    private void RejoinLastRoom(VStripsViewModel vm)
    {
        if (_lastJoin is not { } last)
        {
            return;
        }
        Log.ReconnectedRejoining(last.RoomId);
        SetStatus($"Reconnected — rejoining room {last.RoomId}…");
        _ = RejoinAsync(vm, last.RoomId, last.Initials, last.Artcc);
    }

    /// <summary>
    /// Joins the room again and puts back the facility the user had switched to: the join applies the room's default
    /// facility, so when that differs from the one shown before and the position can still open it, the page switches
    /// back (as vTDLS keeps the facility already shown).
    /// </summary>
    private async Task RejoinAsync(VStripsViewModel vm, string roomId, string initials, string artcc)
    {
        string? shownFacilityId = vm.FacilityId;
        (JoinOutcome outcome, string? joinedFacilityId) = await JoinRoomAsync(vm, roomId, initials, artcc);
        if (
            (outcome != JoinOutcome.Joined)
            || (shownFacilityId is null)
            || string.Equals(shownFacilityId, joinedFacilityId, StringComparison.Ordinal)
        )
        {
            return;
        }
        try
        {
            // Asked of the server here: the view-model's AccessibleFacilities list is refreshed by a posted update.
            List<AccessibleFacilityDto> accessible = await _connection.GetAccessibleFacilitiesAsync();
            if (accessible.Exists(f => string.Equals(f.FacilityId, shownFacilityId, StringComparison.Ordinal)))
            {
                Log.RejoinedSwitchingBackToFacility(roomId, shownFacilityId);
                await vm.SwitchFacilityAsync(shownFacilityId);
            }
        }
        catch (Exception ex)
        {
            Log.SwitchingBackToFacilityAfterThe(ex, shownFacilityId);
        }
    }
}

internal static partial class MainViewLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting document.title failed")]
    internal static partial void SettingDocumentTitleFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the saved zoom failed")]
    internal static partial void ReadingTheSavedZoomFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving the zoom failed")]
    internal static partial void SavingTheZoomFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the saved bay failed")]
    internal static partial void ReadingTheSavedBayFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving the selected bay failed")]
    internal static partial void SavingTheSelectedBayFailed(this ILogger logger, Exception ex);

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

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Joined {RoomId} as {Initials}; scenario={Scenario}; facility={Facility}; bays={BayCount}"
    )]
    internal static partial void JoinedAsScenarioFacilityBays(
        this ILogger logger,
        string roomId,
        string initials,
        string scenario,
        string facility,
        int bayCount
    );

    [LoggerMessage(Level = LogLevel.Warning, Message = "JoinRoom {RoomId} failed")]
    internal static partial void JoinRoomFailed(this ILogger logger, Exception ex, string roomId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Reconnected; rejoining {RoomId}")]
    internal static partial void ReconnectedRejoining(this ILogger logger, string roomId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rejoined {RoomId}; switching back to facility {FacilityId}")]
    internal static partial void RejoinedSwitchingBackToFacility(this ILogger logger, string roomId, string facilityId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Switching back to facility {FacilityId} after the rejoin failed")]
    internal static partial void SwitchingBackToFacilityAfterThe(this ILogger logger, Exception ex, string facilityId);
}

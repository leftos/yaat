using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Connection lifecycle, room management, and CRC client management.
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// Attempts to connect to the given server URL, once.
    /// Its answer says what to tell the user and whether the same attempt may succeed later.
    /// </summary>
    internal async Task<ConnectAttempt> AttemptConnectAsync(string url, CancellationToken ct)
    {
        try
        {
            IsConnecting = true;

            // Ahead of sign-in: a client the server won't accept shouldn't spend an OAuth round
            // trip to find out, and the answer has to come from plain HTTP because the hub payloads
            // are exactly what an outdated client fails to read.
            StatusText = "Checking server requirements…";
            ClientVersionVerdict verdict = await _versionGate.EvaluateAsync(url, Yaat.Client.Services.BuildInfo.Version, ct);
            if (verdict.IsBlocked)
            {
                IsConnecting = false;
                StatusText = verdict.Message!;
                return ConnectAttempt.Refused(verdict.Message!);
            }

            ServerUpdateNotice = verdict.IsUpdateRecommended ? verdict.Message : null;

            StatusText = "Signing in with VATSIM…";
            VatsimIdentity? identity = await _auth.EnsureSignedInAsync(url, _preferences.ArtccId, ct);
            if (identity is null)
            {
                IsConnecting = false;
                return ConnectAttempt.Refused("Could not sign in with VATSIM: the sign-in was cancelled or failed.");
            }

            _identity = identity;

            // Non-mentors get limited access: they can be pulled into a room but can't create rooms
            // or load/unload scenarios (the server enforces this too).
            IsNonMentor = !(identity.IsTrainingStaff || Yaat.Sim.Scenarios.ScenarioRatingClassifier.IsInstructorOrAbove(identity.Rating));

            // ARTCC is resolved authoritatively from VATUSA (home facility) with a VATSIM-subdivision
            // fallback, so the apps no longer prompt for it. It becomes the ARTCC in effect each sign-in.
            SetActiveArtcc(identity.Artcc);

            if (_preferences.UserInitials.Length != 2)
            {
                string derived = DeriveInitials(identity.Name);
                if (derived.Length == 2)
                {
                    _preferences.SetUserInitials(derived);
                }
            }

            if (_preferences.UserInitials.Length != 2)
            {
                IsConnecting = false;
                return ConnectAttempt.Refused("Set your 2-letter initials in Settings before connecting");
            }

            StatusText = "Connecting…";
            await _connection.ConnectAsync(url, () => _auth.GetValidAccessTokenAsync(url), ct);

            // The ARTCCs this controller may work are only known server-side (home from the token plus
            // operator grants), so a controller with no resolvable home ARTCC is refused here, after
            // connecting, rather than before — a grant alone is enough to get in.
            await RefreshPermittedArtccsAsync();
            if (string.IsNullOrWhiteSpace(_preferences.ArtccId))
            {
                SetActiveArtcc(PermittedArtccs.FirstOrDefault());
            }

            if (string.IsNullOrWhiteSpace(_preferences.ArtccId))
            {
                await _connection.DisconnectAsync();
                IsConnecting = false;
                return ConnectAttempt.Refused(ConnectAttempt.NoArtccError);
            }

            ConnectedServerUrl = url;
            // Now that a server URL and a valid token exist, drain anything captured while offline.
            _ = UploadSpeechTelemetryAsync();
            IsConnected = true;
            IsConnecting = false;
            AddSystemEntry($"Connected to {url}");
            if (IsNonMentor)
            {
                // Non-mentors don't pick rooms — they wait for an instructor to pull them in.
                StatusText = "Connected — waiting for an instructor to add you to a room";
                ShowRoomList = false;
            }
            else
            {
                StatusText = "Connected — select or create a room";
                await RefreshRoomListAsync();
                ShowRoomList = true;
            }

            return ConnectAttempt.Connected;
        }
        catch (OperationCanceledException)
        {
            IsConnecting = false;
            StatusText = "Connection cancelled";
            return ConnectAttempt.Refused(StatusText);
        }
        catch (Exception ex)
        {
            _log.ConnectionFailed(ex);
            IsConnecting = false;
            IsConnected = false;
            StatusText = FailureText.CouldNot("connect", ex);
            return ConnectAttempt.Failed(StatusText);
        }
    }

    /// <summary>
    /// The ARTCCs whose scenario catalogs this controller may open a room for — the token's home ARTCC
    /// first, then any operator grants — as the server reports them on connect. Session state, not a
    /// preference: the home ARTCC can change on a token refresh and grants change per deployment.
    /// </summary>
    public ObservableCollection<string> PermittedArtccs { get; } = [];

    /// <summary>
    /// The ARTCC the next Create Room uses, chosen from <see cref="PermittedArtccs"/>: the last-used one when
    /// it is permitted, else home.
    /// </summary>
    [ObservableProperty]
    private string? _selectedCreateArtccId;

    /// <summary>Whether the room list shows the Create Room ARTCC picker (more than one permitted ARTCC).</summary>
    public bool HasMultiplePermittedArtccs => PermittedArtccs.Count > 1;

    private string? HomeArtccId => _identity?.Artcc;

    /// <summary>
    /// Makes <paramref name="artccId"/> the ARTCC in effect — the value every ARTCC-scoped consumer reads
    /// (scenario picker, live-session picker, weather, CRC alias pairing, web-client URLs). Home at sign-in,
    /// the room's ARTCC while in a room. Blank is ignored; a change re-pairs the CRC alias file.
    /// </summary>
    private void SetActiveArtcc(string? artccId)
    {
        if (string.IsNullOrWhiteSpace(artccId) || string.Equals(_preferences.ArtccId, artccId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _preferences.SetArtccId(artccId);
        // The ARTCC picks which CRC alias file pairs with the personal one, so reload them.
        CrcAliasLoad = LoadCrcAliasesAsync();
    }

    /// <summary>
    /// The ARTCC the Create Room box shows: <paramref name="saved"/> when the controller may work it, else
    /// <paramref name="home"/>, else the first permitted one; null when nothing is permitted. Returns the
    /// permitted list's own spelling, so the bound combo box finds its selected item.
    /// </summary>
    internal static string? PickCreateArtcc(IReadOnlyList<string> permitted, string? saved, string? home) =>
        PermittedOrNull(permitted, saved) ?? PermittedOrNull(permitted, home) ?? (permitted.Count > 0 ? permitted[0] : null);

    /// <summary>The permitted list's spelling of <paramref name="artccId"/>, or null when it is not permitted.</summary>
    private static string? PermittedOrNull(IReadOnlyList<string> permitted, string? artccId)
    {
        if (string.IsNullOrWhiteSpace(artccId))
        {
            return null;
        }

        foreach (string candidate in permitted)
        {
            if (string.Equals(candidate, artccId, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        return null;
    }

    private async Task RefreshPermittedArtccsAsync()
    {
        List<string> permitted;
        try
        {
            permitted = await _connection.GetMyPermittedArtccsAsync();
        }
        catch (Exception ex)
        {
            _log.FailedToFetchThePermittedARTCCs(ex);
            permitted = string.IsNullOrWhiteSpace(_preferences.ArtccId) ? [] : [_preferences.ArtccId];
        }

        PermittedArtccs.Clear();
        foreach (string artcc in permitted)
        {
            PermittedArtccs.Add(artcc);
        }

        OnPropertyChanged(nameof(HasMultiplePermittedArtccs));
        SelectedCreateArtccId = PickCreateArtcc(PermittedArtccs, _preferences.ArtccId, HomeArtccId);
    }

    private static string DeriveInitials(string name)
    {
        string[] parts = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "";
        }

        if (parts.Length == 1)
        {
            return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : "";
        }

        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        if (IsConnecting)
        {
            IsConnecting = false;
            StatusText = "Disconnect requested";
            return;
        }

        if (ActiveRoomId is not null)
        {
            try
            {
                await _connection.LeaveRoomAsync();
            }
            catch (Exception ex)
            {
                _log.LeaveRoomOnDisconnectFailed(ex);
            }
        }

        string url = _connectedServerUrl;
        await _connection.DisconnectAsync();
        IsConnected = false;
        StatusText = "Disconnected";
        AddSystemEntry($"Disconnected from {url}");
        ConnectedServerUrl = "";
        ClearRoomState();

        // The permitted ARTCCs were this server's answer; the next connect asks again.
        PermittedArtccs.Clear();
        OnPropertyChanged(nameof(HasMultiplePermittedArtccs));
        SelectedCreateArtccId = null;
    }

    private bool CanDisconnect() => IsConnected || IsConnecting;

    /// <summary>
    /// Tools → Open Strips in Browser. Builds <c>{server}/vstrips/?cid=&amp;
    /// initials=&amp;artcc=&amp;room=</c> from the live connection state and
    /// shells out to the user's default browser via
    /// <see cref="ProcessStartInfo.UseShellExecute"/>. Lets the instructor pop
    /// the WASM strips client into a CRC tab without juggling extra processes.
    /// Gated on <see cref="IsConnected"/> because the URL only points at a real
    /// server while we're connected.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenWebClientInBrowser))]
    private Task OpenStripsInBrowserAsync()
    {
        if (string.IsNullOrEmpty(_connectedServerUrl))
        {
            return Task.CompletedTask;
        }

        string baseUrl = _connectedServerUrl.TrimEnd('/');
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(_preferences.UserInitials))
        {
            qs.Add($"initials={Uri.EscapeDataString(_preferences.UserInitials)}");
        }
        if (!string.IsNullOrWhiteSpace(_preferences.ArtccId))
        {
            qs.Add($"artcc={Uri.EscapeDataString(_preferences.ArtccId)}");
        }
        if (!string.IsNullOrWhiteSpace(ActiveRoomId))
        {
            qs.Add($"room={Uri.EscapeDataString(ActiveRoomId)}");
        }
        string query = qs.Count > 0 ? "?" + string.Join("&", qs) : "";
        string url = $"{baseUrl}/vstrips/{query}";

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.OpenStripsInBrowserFailedFor(ex, url);
            StatusText = FailureText.CouldNot("open the browser", ex);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Tools → Open vTDLS in Browser. Builds <c>{server}/vtdls/?cid=&amp;
    /// initials=&amp;artcc=&amp;room=</c> from the live connection state and
    /// shells out to the user's default browser, exactly like
    /// <see cref="OpenStripsInBrowserAsync"/> but targeting the vTDLS WASM client.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenWebClientInBrowser))]
    private Task OpenTdlsInBrowserAsync()
    {
        if (string.IsNullOrEmpty(_connectedServerUrl))
        {
            return Task.CompletedTask;
        }

        string baseUrl = _connectedServerUrl.TrimEnd('/');
        var qs = new List<string>();
        if (!string.IsNullOrWhiteSpace(_preferences.UserInitials))
        {
            qs.Add($"initials={Uri.EscapeDataString(_preferences.UserInitials)}");
        }
        if (!string.IsNullOrWhiteSpace(_preferences.ArtccId))
        {
            qs.Add($"artcc={Uri.EscapeDataString(_preferences.ArtccId)}");
        }
        if (!string.IsNullOrWhiteSpace(ActiveRoomId))
        {
            qs.Add($"room={Uri.EscapeDataString(ActiveRoomId)}");
        }
        string query = qs.Count > 0 ? "?" + string.Join("&", qs) : "";
        string url = $"{baseUrl}/vtdls/{query}";

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.OpenTdlsInBrowserFailedFor(ex, url);
            StatusText = FailureText.CouldNot("open the browser", ex);
        }
        return Task.CompletedTask;
    }

    private bool CanOpenWebClientInBrowser() => IsConnected && !string.IsNullOrEmpty(_connectedServerUrl);

    /// <summary>
    /// Puts text on the system clipboard. Set by the main window, which owns the clipboard; null until it does.
    /// </summary>
    public Func<string, Task>? ClipboardWriter { get; set; }

    /// <summary>
    /// The URL of a room's traffic feed on a server: <c>{server}/feed/{roomId}/v3/vatsim-data.json</c>, the room's
    /// aircraft in the VATSIM v3 datafeed shape. A trailing slash on the server URL is dropped first.
    /// </summary>
    public static string BuildTrafficFeedUrl(string serverBaseUrl, string roomId) =>
        $"{serverBaseUrl.TrimEnd('/')}/feed/{Uri.EscapeDataString(roomId)}/v3/vatsim-data.json";

    /// <summary>
    /// Tools → Copy traffic feed URL. Copies the active room's feed URL on the connected server
    /// (<see cref="BuildTrafficFeedUrl"/>) to the clipboard, for a tool that reads a VATSIM-shaped datafeed.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCopyTrafficFeedUrl))]
    private async Task CopyTrafficFeedUrlAsync()
    {
        if ((ActiveRoomId is not { } roomId) || string.IsNullOrEmpty(_connectedServerUrl) || (ClipboardWriter is null))
        {
            _log.CopyTrafficFeedUrlSkippedRoomServerURLSet(ActiveRoomId, !string.IsNullOrEmpty(_connectedServerUrl), ClipboardWriter is not null);
            return;
        }

        string url = BuildTrafficFeedUrl(_connectedServerUrl, roomId);
        try
        {
            await ClipboardWriter(url);
            StatusText = "Traffic feed URL copied";
        }
        catch (Exception ex)
        {
            _log.CopyTrafficFeedUrlFailedFor(ex, url);
            StatusText = FailureText.CouldNot("copy the traffic feed URL", ex);
        }
    }

    private bool CanCopyTrafficFeedUrl() => CanOpenWebClientInBrowser() && IsInRoom;

    [RelayCommand(CanExecute = nameof(CanCreateRoom))]
    private async Task CreateRoomAsync()
    {
        // The room's ARTCC selects its scenario catalog (the server validates it against the home ARTCC plus
        // operator grants); the member row keeps the home ARTCC so Room Members shows where a visiting
        // mentor is from.
        string roomArtccId = SelectedCreateArtccId ?? _preferences.ArtccId;
        string memberArtccId = HomeArtccId ?? roomArtccId;
        try
        {
            string roomId = await _connection.CreateRoomAsync(_preferences.UserInitials, roomArtccId, Yaat.Sim.ClientKind.Main);

            RoomStateDto? state = await JoinCreatedRoomAsync(roomId, memberArtccId);

            if (state is null)
            {
                StatusText = "Could not join the new room: it closed first. Create it again.";
                return;
            }

            ApplyRoomState(state);
            ShowRoomList = false;
            StatusText = $"Room {roomId} created";
            AddSystemEntry("Created and joined room");
        }
        catch (Exception ex)
        {
            _log.CreateRoomFailed(ex);
            StatusText = FailureText.CouldNot("create the room", ex);
            // A server refusal (e.g. an ARTCC the caller may not work) must not be only gray status-bar text.
            AddWarningEntry(StatusText);
        }
    }

    /// <summary>
    /// Joins the room this client just created. When the join throws, the room would be left on the server with no one
    /// using it, so it is closed first; the join's own failure still reaches the caller. A null join means the room is
    /// already gone, so there is nothing to close.
    /// </summary>
    private async Task<RoomStateDto?> JoinCreatedRoomAsync(string roomId, string memberArtccId)
    {
        try
        {
            return await _connection.JoinRoomAsync(roomId, _preferences.UserInitials, memberArtccId, Yaat.Sim.ClientKind.Main);
        }
        catch (Exception)
        {
            await CloseUnjoinedRoomAsync(roomId);
            throw;
        }
    }

    private async Task CloseUnjoinedRoomAsync(string roomId)
    {
        try
        {
            await _connection.CloseRoomAsync(roomId);
            _log.ClosedRoomAfterJoiningItFailed(roomId);
        }
        catch (Exception ex)
        {
            _log.CloseRoomFailedAfterJoiningItFailed(ex, roomId);
            AddWarningEntry(FailureText.CouldNot($"close the empty room {roomId}", ex));
        }
    }

    private bool CanCreateRoom() => IsConnected && !IsInRoom && !IsNonMentor;

    [RelayCommand]
    private async Task JoinRoomAsync(string roomId)
    {
        try
        {
            RoomStateDto? state = await _connection.JoinRoomAsync(roomId, _preferences.UserInitials, _preferences.ArtccId, Yaat.Sim.ClientKind.Main);

            if (state is null)
            {
                StatusText = "Room no longer exists";
                await RefreshRoomListAsync();
                return;
            }

            ApplyRoomState(state);
            ShowRoomList = false;
            SetStatusUnlessRoomLoading($"Joined room {roomId}");
        }
        catch (Exception ex)
        {
            _log.JoinRoomFailed(ex);
            StatusText = FailureText.CouldNot("join the room", ex);
        }
    }

    [RelayCommand(CanExecute = nameof(IsInRoom))]
    private async Task LeaveRoomAsync()
    {
        if (ActiveRoomId is null)
        {
            return;
        }

        try
        {
            await _connection.LeaveRoomAsync();
        }
        catch (Exception ex)
        {
            _log.LeaveRoomFailed(ex);
        }

        ClearRoomState();
        StatusText = "Left room";
        await RefreshRoomListAsync();
        ShowRoomList = true;
    }

    [RelayCommand]
    private async Task RefreshRoomListAsync()
    {
        try
        {
            List<TrainingRoomInfoDto> rooms = await _connection.GetActiveRoomsAsync();
            ActiveRooms.Clear();
            foreach (TrainingRoomInfoDto r in rooms)
            {
                ActiveRooms.Add(r);
            }
        }
        catch (Exception ex)
        {
            _log.FailedToRefreshRoomList(ex);
        }
    }

    [RelayCommand]
    private void DismissRoomList() => ShowRoomList = false;

    [RelayCommand(CanExecute = nameof(CanShowRooms))]
    private async Task ShowRoomsAsync()
    {
        await RefreshRoomListAsync();
        ShowRoomList = true;
    }

    private bool CanShowRooms() => IsConnected && !IsInRoom && !IsNonMentor;

    // --- Room members panel ---

    [RelayCommand]
    private void ToggleRoomMembersPanel()
    {
        ShowRoomMembersPanel = !ShowRoomMembersPanel;
        if (ShowRoomMembersPanel)
        {
            _ = RefreshRoomMembersAsync();
        }
    }

    [RelayCommand]
    private void DismissRoomMembersPanel() => ShowRoomMembersPanel = false;

    // Refreshes both pull lobbies (CRC clients + waiting RPOs) plus the in-room CRC list for the unified
    // Room Members modal.
    [RelayCommand]
    private async Task RefreshRoomMembersAsync()
    {
        await RefreshCrcLobbyAsync();
        await RefreshRpoLobbyAsync();
    }

    /// <summary>
    /// Kicks the CID a Room Members row names, whatever kind the row is: the server removes every connection of that CID
    /// from the room and bans it until an instructor pulls it back in.
    /// </summary>
    [RelayCommand]
    private async Task KickMemberAsync(string cid)
    {
        if (cid == _identity?.Cid)
        {
            return;
        }

        try
        {
            bool ok = await _connection.KickMemberAsync(cid);
            if (!ok)
            {
                StatusText = "Could not kick this person: they left, they created the room, or they are you.";
            }
        }
        catch (Exception ex)
        {
            _log.KickMemberFailed(ex);
            StatusText = FailureText.CouldNot("kick this person", ex);
        }
    }

    // --- CRC client management ---

    [RelayCommand]
    private async Task RefreshCrcLobbyAsync()
    {
        try
        {
            List<CrcLobbyClientDto> lobby = await _connection.GetCrcLobbyClientsAsync();
            if (_log.IsEnabled(LogLevel.Information))
            {
                _log.CrcLobbyPullReturnedClients(lobby.Count, string.Join(", ", lobby.Select(c => $"{c.ClientId}({c.DisplayName ?? "no-name"})")));
            }

            CrcLobbyClients.Clear();
            foreach (CrcLobbyClientDto c in lobby)
            {
                CrcLobbyClients.Add(c);
            }

            List<CrcRoomMemberDto> members = await _connection.GetCrcRoomMembersAsync();
            CrcRoomMembers.Clear();
            foreach (CrcRoomMemberDto c in members)
            {
                CrcRoomMembers.Add(c);
            }
        }
        catch (Exception ex)
        {
            _log.FailedToRefreshCRCLists(ex);
        }
    }

    [RelayCommand]
    private async Task PullCrcClientAsync(string clientId)
    {
        try
        {
            bool ok = await _connection.PullCrcClientAsync(clientId);
            if (!ok)
            {
                StatusText = "Could not pull the CRC client: it may already be in a room.";
            }
        }
        catch (Exception ex)
        {
            _log.PullCrcClientFailed(ex);
            StatusText = FailureText.CouldNot("pull the CRC client", ex);
        }
    }

    [RelayCommand]
    private async Task RefreshRpoLobbyAsync()
    {
        // GetRpoLobbyClients is mentor-only; a non-mentor has no lobby to manage.
        if (IsNonMentor)
        {
            return;
        }

        try
        {
            List<RpoLobbyClientDto> lobby = await _connection.GetRpoLobbyClientsAsync();
            RpoLobbyClients.Clear();
            foreach (RpoLobbyClientDto c in lobby)
            {
                RpoLobbyClients.Add(c);
            }
        }
        catch (Exception ex)
        {
            _log.FailedToRefreshRPOLobby(ex);
        }
    }

    [RelayCommand]
    private async Task PullRpoAsync(string connectionId)
    {
        try
        {
            // Read before the call: the lobby broadcast that comes with a refusal can drop the target before the reply.
            string name = RpoLobbyNameOf(connectionId);
            PullRpoResultDto result = await _connection.PullRpoAsync(connectionId);
            if (result.Error is { } reason)
            {
                StatusText = $"Could not pull {name}: {reason}";
            }
        }
        catch (Exception ex)
        {
            _log.PullRpoFailed(ex);
            StatusText = FailureText.CouldNot("pull this person into the room", ex);
        }
    }

    /// <summary>The lobby name of the client on <paramref name="connectionId"/>, else its CID, for the pull's status line.</summary>
    private string RpoLobbyNameOf(string connectionId)
    {
        RpoLobbyClientDto? client = RpoLobbyClients.FirstOrDefault(c => c.ConnectionId == connectionId);
        if (client is null)
        {
            return "them";
        }

        return string.IsNullOrWhiteSpace(client.Name) ? client.Cid : client.Name;
    }

    [RelayCommand]
    private async Task KickCrcClientAsync(string clientId)
    {
        try
        {
            bool ok = await _connection.KickCrcClientAsync(clientId);
            if (!ok)
            {
                StatusText = "Could not kick the CRC client: it left, or it belongs to you or to the person who created the room.";
            }
        }
        catch (Exception ex)
        {
            _log.KickCrcClientFailed(ex);
            StatusText = FailureText.CouldNot("kick the CRC client", ex);
        }
    }

    // --- Reconnection handlers ---

    private void OnReconnecting(Exception? error)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            StatusText = IsServerRestarting ? "Server restarting — reconnecting when it is back…" : "Connection lost — reconnecting…";
            if (!IsServerRestarting)
            {
                AddSystemEntry($"Connection lost to {_connectedServerUrl}, attempting to reconnect");
            }
        });
    }

    private void OnReconnected(string? connectionId)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            await TryRejoinRoomAfterReconnectAsync();
        });
    }

    private async Task TryRejoinRoomAfterReconnectAsync()
    {
        string? roomId = ActiveRoomId ?? _preferences.LastActiveRoomId;
        if (string.IsNullOrWhiteSpace(roomId) && _identity is not null)
        {
            try
            {
                TrainingRoomInfoDto? found = await _connection.FindRoomForMyCidAsync();
                roomId = found?.RoomId;
            }
            catch (Exception ex)
            {
                _log.FindRoomForMyCidAfterReconnectFailed(ex);
            }
        }

        if (string.IsNullOrWhiteSpace(roomId))
        {
            if (IsServerRestarting)
            {
                StatusText = "Server restarted — waiting for your session to become available";
            }

            return;
        }

        try
        {
            RoomStateDto? state = await _connection.JoinRoomAsync(roomId, _preferences.UserInitials, _preferences.ArtccId, Yaat.Sim.ClientKind.Main);

            if (state is not null)
            {
                bool wasRestart = IsServerRestarting;
                ApplyRoomState(state);
                IsServerRestarting = false;
                SetStatusUnlessRoomLoading("Reconnected to room");
                AddSystemEntry($"Reconnected to {_connectedServerUrl}");
                if (wasRestart)
                {
                    int elapsed = (int)Math.Round(state.ElapsedSeconds);
                    ShowRestartBannerThenAutoDismiss(
                        RestartBanner.Restored,
                        $"Reconnected to your room — session resumed at {elapsed / 60}:{elapsed % 60:00}",
                        TimeSpan.FromSeconds(5)
                    );
                }
            }
            else
            {
                IsServerRestarting = false;
                StatusText = "Room no longer active";
                ClearRoomState();
                await RefreshRoomListAsync();
                ShowRoomList = !IsNonMentor;
                HideRestartBanner();
            }
        }
        catch (Exception ex)
        {
            _log.RejoinRoomAfterReconnectFailed(ex);
        }
    }

    private void OnConnectionClosed(Exception? error)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (IsServerRestarting)
            {
                StatusText = $"Server restarting — session resumes when it's back (usually within {RestartDowntimeEstimate})";
                ShowRestartBanner(
                    RestartBanner.Disconnected,
                    $"Server restarting — usually back within {RestartDowntimeEstimate}, waiting for it to come back…"
                );
                return;
            }

            string reason = error is not null
                ? $"Connection to {_connectedServerUrl} lost — {error.Message}"
                : $"Connection to {_connectedServerUrl} closed";
            _log.ConnectionClosedPermanently(error);
            IsConnected = false;
            StatusText = reason;
            AddSystemEntry(reason);
            ConnectedServerUrl = "";
            ClearRoomState();
        });
    }

    private void OnServerRestarting(DateTime restartAt, string reason, int drainSeconds)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ActiveRoomId is not null)
            {
                _preferences.LastActiveRoomId = ActiveRoomId;
            }

            IsServerRestarting = true;
            StatusText = $"Server restarting for maintenance — usually back within {RestartDowntimeEstimate}";
            AddSystemEntry($"Server restart scheduled ({reason}). Your session will be preserved.");
            StartRestartBannerCountdown(restartAt, drainSeconds);
        });
    }

    private void OnServerRestartReady()
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            StatusText = "Server restart ready — reconnecting…";
            // Drain finished; switch the banner to "waiting for server".
            ShowRestartBanner(
                RestartBanner.Disconnected,
                $"Server restarting — usually back within {RestartDowntimeEstimate}, waiting for it to come back…"
            );
        });
    }

    private void OnServerRestartComplete(List<RestoredRoomInfoDto> rooms)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (!IsConnected)
            {
                return;
            }

            await TryRejoinRoomAfterReconnectAsync();
        });
    }

    private void OnRoomAvailableForCid(string roomId, string? pulledBy)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (!IsConnected || ActiveRoomId is not null)
            {
                return;
            }

            try
            {
                RoomStateDto? state = await _connection.JoinRoomAsync(
                    roomId,
                    _preferences.UserInitials,
                    _preferences.ArtccId,
                    Yaat.Sim.ClientKind.Main
                );

                if (state is not null)
                {
                    ApplyRoomState(state);
                    IsServerRestarting = false;
                    SetStatusUnlessRoomLoading(AutoJoinStatusText(ActiveRoomName ?? roomId, pulledBy));
                    ShowRoomList = false;
                }
            }
            catch (Exception ex)
            {
                _log.AutoJoinOnRoomAvailableForCidFailed(ex);
            }
        });
    }

    /// <summary>
    /// The status line of an auto-join on a <c>RoomAvailableForCid</c> push: a pull names the instructor who pulled the user
    /// in; any other auto-join (a restored room, a room another connection of the user's CID joined) names the room alone.
    /// </summary>
    internal static string AutoJoinStatusText(string roomName, string? pulledBy) =>
        string.IsNullOrWhiteSpace(pulledBy) ? $"Joined {roomName}" : $"Pulled into {roomName} by {pulledBy}";

    // --- Room state helpers ---

    /// <summary>The initials of the room's creator, which the room title carries; null outside a room.</summary>
    private string? _roomCreatorInitials;

    /// <summary>The room title: the room's ARTCC label, as in the room list, and its creator's initials.</summary>
    private string RoomTitle(string? artccLabel) => $"({artccLabel}) {_roomCreatorInitials}'s Room";

    /// <summary>
    /// Rebuilds the room title from the ARTCC label a scenario load, recording load or unload gave the room. A null or
    /// blank label leaves the title as it is.
    /// </summary>
    private void RelabelRoomTitle(string? artccLabel)
    {
        if ((ActiveRoomId is null) || string.IsNullOrWhiteSpace(artccLabel))
        {
            return;
        }

        ActiveRoomName = RoomTitle(artccLabel);
    }

    public void ApplyRoomState(RoomStateDto state)
    {
        // The room's ARTCC is the one in effect for the session — before the scenario bootstrap below,
        // which reads it for the radar/ground views.
        SetActiveArtcc(state.CreatorArtccId);

        ActiveRoomId = state.RoomId;
        _preferences.LastActiveRoomId = state.RoomId;
        _roomCreatorInitials = state.CreatorInitials;
        ActiveRoomName = RoomTitle(state.ArtccId);

        // Seed from the join response rather than waiting for a RoomMemberChanged push: the server
        // broadcasts that to the room group from inside JoinRoom, so it can land before ActiveRoomId
        // is assigned above and get dropped by OnRoomMemberChanged's room guard. Nothing re-fetches
        // afterwards, which left the Room Members panel empty until some *other* member joined or left.
        RoomMembers.Clear();
        foreach (RoomMemberDto member in state.Members)
        {
            RoomMembers.Add(member);
        }

        // Seed the generator editor's sources for every room, scenario or not: the server sends four empty
        // lists for a scenario-less room, and stashing those clears whatever the previously joined room left
        // behind. Inside the scenario branch this would leave the editor holding the earlier room's
        // generators — which its Apply would then post into a room that never had them.
        StashScenarioGeneratorsAndPositions(state.AircraftGenerators, state.VfrArrivalGenerators, state.OverflightGenerators, state.Positions);

        if (state.ScenarioId is not null)
        {
            // Before the bootstrap, so a Scope seeded by the load it starts takes this student's MVA-tint default. MVA tint is
            // a user-local display default (unlike room-shared auto-cleared-to-land, which arrives as its own field): a
            // joining RPO seeds it from their own per-position-type default.
            ScopeMaps.ShowMvaHintsDefault = _preferences.GetMvaHintDefault(state.StudentPositionType);
            ApplyScenarioBootstrap(
                new ScenarioBootstrap
                {
                    ScenarioId = state.ScenarioId,
                    ScenarioName = state.ScenarioName,
                    PrimaryAirportId = state.PrimaryAirportId,
                    PositionDisplayConfig = state.PositionDisplayConfig,
                    StudentPositionCallsign = state.StudentPositionCallsign,
                    FlightStripsConfig = state.FlightStripsConfig,
                    Aircraft = state.AllAircraft,
                    ElapsedSeconds = state.ElapsedSeconds,
                    SessionStartUtc = state.SessionStartUtc,
                }
            );
            IsLiveSession = state.IsLiveSession;
            ApplySimState(state.IsPaused, (int)state.SimRate, state.ElapsedSeconds, state.IsPlayback, state.TapeEnd);
            SetStudentPositionType(state.StudentPositionType);
        }
        else
        {
            // Room with no scenario loaded: still reset the aircraft list from
            // whatever the server says (normally empty) so we don't carry
            // stale aircraft from a prior room.
            IsLiveSession = false;
            ResetRangeBearingEntries();
            ClearAircraftList();
            ClearBookmarks();
            foreach (AircraftDto dto in state.AllAircraft)
            {
                AircraftModel model = CreateAircraftModel(dto);
                ApplyAutoClearedToLand(model);
                Aircraft.Add(model);
            }
        }

        // Apply the room's session settings from the server.
        // Do NOT send our preferences — use the session settings flyout to change them.
        ApplySessionSettingsFromRoom(state);

        // Seed the hold-for-release rundown so a joining/reconnecting client shows existing holds.
        ApplyRundown(state.Rundown);

        // The room's active runways replace whatever the previous room left; a joiner is never asked for them.
        ApplyActiveRunways(state.ActiveRunways);
        ApplyToweredAirports(state.ToweredAirports);

        // Seed active timers so a joining/reconnecting client shows the existing timers panel.
        ApplyTimers(state.Timers);

        // Seed shared timeline bookmarks so a joining/reconnecting client shows the existing bookmarks.
        ApplyBookmarks(state.Bookmarks);
        ApplyConflictAlerts(state.ConflictAlerts);
        ApplyCrrGroups(state.EramCrrGroups);
        ApplyCoordinationLists(state.CoordinationLists);
        ApplyAtpaResults(state.AtpaResults);

        // A member's load may be running: the server refuses load, unload, restart and rewind until it finishes.
        SetRoomLoadingBy(state.LoadingBy);

        // Another member's rewind whose final notice was lost (a reconnect mid-jump) no longer keeps the timeline disabled.
        RewindOverlay.ApplyRoomState();

        _ = RefreshCrcLobbyAsync();
        _ = RefreshRpoLobbyAsync();
        _ = FetchAssignmentsAsync();
    }

    /// <summary>Sets a room status line, unless it would hide the status of another member's running load.</summary>
    private void SetStatusUnlessRoomLoading(string text)
    {
        if (RoomLoadingBy is null)
        {
            StatusText = text;
        }
    }

    internal void ClearRoomState()
    {
        // Out of a room the last-used ARTCC stays in effect — joining the room made it so — and the next
        // Create Room keeps it while it is permitted. Leaving never rewrites the preference.
        SelectedCreateArtccId = PickCreateArtcc(PermittedArtccs, _preferences.ArtccId, HomeArtccId);

        ActiveRoomId = null;
        ActiveRoomName = null;
        _roomCreatorInitials = null;
        RoomLoadingBy = null;
        CrcLobbyClients.Clear();
        CrcRoomMembers.Clear();
        RpoLobbyClients.Clear();
        RoomMembers.Clear();
        ShowRoomMembersPanel = false;
        LiveTrafficStatus = null;
        _aircraftAssignments = [];
        AssignableMembers.Clear();
        OnPropertyChanged(nameof(HasAnyAssignments));
        ClearScenarioState();

        // Weather is the room's, not the client's: every room exit drops it, and the next join's WeatherChanged
        // re-seeds it. It comes after ClearScenarioState so the default-METAR fallback finds no scenario airports
        // and settles on an empty list.
        ApplyWeatherChanged(NoRoomWeather);

        // The NEXRAD picture is the room's too; the next join's NexradChanged re-seeds it.
        ApplyNexrad(null);

        // Out of the room the strip views lose their facility scope too, not just their content: the bays came
        // from the room's ARTCC config, and the next room re-bootstraps them from its own. ApplyBayConfig(null)
        // is the drop — it takes the bays, the printer layout and the facility with it.
        foreach (VStripsDockEntryViewModel entry in StripsEntries)
        {
            entry.Vm.ApplyBayConfig(null);
            entry.SecondaryVm?.ApplyBayConfig(null);
        }
    }

    /// <summary>Internal so a test can drive the late-arriving scenario name without a live hub.</summary>
    internal void OnRoomMemberChanged(RoomMemberChangedDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (dto.RoomId != ActiveRoomId)
            {
                return;
            }

            if ((dto.ScenarioName is not null) && (dto.ScenarioName != ActiveScenarioName))
            {
                ActiveScenarioName = dto.ScenarioName;
                // A bootstrap that arrived without a name left the raw scenario id on Discord; now
                // that the real name is here, republish under it.
                RefreshRichPresence();
            }

            RoomMembers.Clear();
            foreach (RoomMemberDto m in dto.Members)
            {
                RoomMembers.Add(m);
            }
        });
    }

    private void OnKickedFromRoom(string reason)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            AddSystemEntry(reason);
            ClearRoomState();
            StatusText = reason;
            await RefreshRoomListAsync();
            ShowRoomList = !IsNonMentor;
        });
    }

    private void OnRoomRetired(string reason)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            AddSystemEntry(reason);
            ClearRoomState();
            StatusText = reason;
            await RefreshRoomListAsync();
            ShowRoomList = !IsNonMentor;
        });
    }

    private void OnCrcLobbyChanged(CrcLobbyChangedDto dto)
    {
        if (_log.IsEnabled(LogLevel.Information))
        {
            _log.CrcLobbyPushReceivedClients(
                dto.Clients.Count,
                string.Join(", ", dto.Clients.Select(c => $"{c.ClientId}({c.DisplayName ?? "no-name"})"))
            );
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            CrcLobbyClients.Clear();
            foreach (CrcLobbyClientDto c in dto.Clients)
            {
                CrcLobbyClients.Add(c);
            }
        });
    }

    private void OnRpoLobbyChanged(RpoLobbyChangedDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // The lobby is broadcast to everyone; only a mentor manages it.
            if (IsNonMentor)
            {
                return;
            }

            RpoLobbyClients.Clear();
            foreach (RpoLobbyClientDto c in dto.Clients)
            {
                RpoLobbyClients.Add(c);
            }
        });
    }

    private void OnCrcRoomMembersChanged(CrcRoomMembersChangedDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (dto.RoomId != ActiveRoomId)
            {
                return;
            }

            CrcRoomMembers.Clear();
            foreach (CrcRoomMemberDto c in dto.Members)
            {
                CrcRoomMembers.Add(c);
            }

            _ = RefreshOnlineControllersAsync();
        });
    }

    internal void OnPositionDisplayChanged(PositionDisplayConfigDto config)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            // Fires only on a standalone AS [TCP] (not a one-shot AS [TCP] [command]), so the
            // active-position indicator follows persistent position changes but not per-command ones.
            SetActivePositionFromServer(config);
            // An ERAM position's or a no-TCP student's config names the position only; the scope keeps the maps it has.
            if (!config.NoStarsDisplay)
            {
                ScopeMaps.ApplyPositionDisplayConfig(config);
            }

            RefreshWeatherForPositionFilter();
        });
    }

    // --- Aircraft assignments ---

    public ObservableCollection<AssignableMemberDto> AssignableMembers { get; } = [];

    /// <summary>callsign → initials for display.</summary>
    private Dictionary<string, string> _aircraftAssignments = [];

    public bool HasAnyAssignments => _aircraftAssignments.Count > 0;

    public string? GetAssignedInitials(string callsign) => _aircraftAssignments.GetValueOrDefault(callsign);

    private void OnAircraftAssignmentsChanged(AircraftAssignmentsDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _aircraftAssignments = dto.Assignments;
            OnPropertyChanged(nameof(HasAnyAssignments));

            AssignableMembers.Clear();
            foreach (AssignableMemberDto m in dto.Members)
            {
                AssignableMembers.Add(m);
            }

            foreach (AircraftModel ac in Aircraft)
            {
                ac.AssignedTo = _aircraftAssignments.GetValueOrDefault(ac.Callsign);
            }
        });
    }

    public Task AssignAircraftAsync(List<string> callsigns, string targetConnectionId) =>
        AssignAircraftAsync(callsigns, targetConnectionId, new CommandLineSink(this));

    private async Task AssignAircraftAsync(List<string> callsigns, string targetConnectionId, ICommandTextSink sink)
    {
        try
        {
            await _connection.AssignAircraftAsync(callsigns, targetConnectionId);
        }
        catch (Exception ex)
        {
            _log.AssignAircraftFailed(ex);
            sink.ReportError(FailureText.CouldNot("assign the RPO", ex));
        }
    }

    public Task UnassignAircraftAsync(List<string> callsigns) => UnassignAircraftAsync(callsigns, new CommandLineSink(this));

    private async Task UnassignAircraftAsync(List<string> callsigns, ICommandTextSink sink)
    {
        try
        {
            await _connection.UnassignAircraftAsync(callsigns);
        }
        catch (Exception ex)
        {
            _log.UnassignAircraftFailed(ex);
            sink.ReportError(FailureText.CouldNot("unassign the RPO", ex));
        }
    }

    private async Task FetchAssignmentsAsync()
    {
        try
        {
            AircraftAssignmentsDto? dto = await _connection.GetAircraftAssignmentsAsync();
            if (dto is not null)
            {
                OnAircraftAssignmentsChanged(dto);
            }
        }
        catch (Exception ex)
        {
            _log.FailedToFetchAssignments(ex);
        }
    }

    internal const string NoRoomForRpo = "Could not assign you as RPO: you are not in a room.";

    public string? SelfConnectionId => AssignableMembers.FirstOrDefault(m => m.Initials == _preferences.UserInitials)?.ConnectionId;

    public Task TakeControlAsync(string callsign) => TakeControlAsync(callsign, new CommandLineSink(this));

    private async Task TakeControlAsync(string callsign, ICommandTextSink sink)
    {
        if (SelfConnectionId is not { } selfId)
        {
            sink.ReportError(NoRoomForRpo);
            return;
        }

        await AssignAircraftAsync([callsign], selfId, sink);
    }

    public Task GiveControlAsync(string callsign, string targetInitials) => GiveControlAsync(callsign, targetInitials, new CommandLineSink(this));

    private async Task GiveControlAsync(string callsign, string targetInitials, ICommandTextSink sink)
    {
        AssignableMemberDto? member = AssignableMembers.FirstOrDefault(m =>
            string.Equals(m.Initials, targetInitials, StringComparison.OrdinalIgnoreCase)
        );
        if (member is null)
        {
            sink.ReportError($"Could not assign the RPO: nobody in the room has the initials {targetInitials}.");
            return;
        }

        await AssignAircraftAsync([callsign], member.ConnectionId, sink);
    }

    public Task ReleaseControlAsync(string callsign) => UnassignAircraftAsync([callsign], new CommandLineSink(this));

    private Task ReleaseControlAsync(string callsign, ICommandTextSink sink) => UnassignAircraftAsync([callsign], sink);

    public void BuildRpoMenuItems(ItemsControl menu, List<string> callsigns)
    {
        if (AssignableMembers.Count == 0 || callsigns.Count == 0)
        {
            return;
        }

        menu.Items.Add(new Separator());

        string selfInitials = _preferences.UserInitials;
        string? singleCallsign = callsigns.Count == 1 ? callsigns[0] : null;

        // Determine assignment state for contextual display
        bool assignedToSelf = singleCallsign is not null && GetAssignedInitials(singleCallsign) == selfInitials;
        string? selfId = SelfConnectionId;

        // Assign to self (shown unless already assigned to self)
        if (!assignedToSelf && selfId is not null)
        {
            var takeItem = new MenuItem { Header = callsigns.Count > 1 ? $"Assign self as RPO ({callsigns.Count})" : "Assign self as RPO" };
            takeItem.Click += async (_, _) => await AssignAircraftAsync(callsigns, selfId);
            menu.Items.Add(takeItem);
        }

        // Shown when assigned to self
        if (assignedToSelf)
        {
            var releaseItem = new MenuItem { Header = "Unassign self as RPO" };
            releaseItem.Click += async (_, _) => await UnassignAircraftAsync(callsigns);
            menu.Items.Add(releaseItem);
        }

        // Lists the other members (not self)
        var otherMembers = AssignableMembers.Where(m => m.Initials != selfInitials).ToList();
        if (otherMembers.Count > 0)
        {
            var giveSubmenu = new MenuItem { Header = callsigns.Count > 1 ? $"Assign RPO ({callsigns.Count})" : "Assign RPO" };
            foreach (AssignableMemberDto? member in otherMembers)
            {
                var memberItem = new MenuItem { Header = member.Initials };
                string connId = member.ConnectionId;
                memberItem.Click += async (_, _) => await AssignAircraftAsync(callsigns, connId);
                giveSubmenu.Items.Add(memberItem);
            }
            menu.Items.Add(giveSubmenu);
        }

        // Always available for multi-select or when assigned to someone else
        if (!assignedToSelf)
        {
            var unassignItem = new MenuItem { Header = callsigns.Count > 1 ? $"Unassign RPO ({callsigns.Count})" : "Unassign RPO" };
            unassignItem.Click += async (_, _) => await UnassignAircraftAsync(callsigns);
            menu.Items.Add(unassignItem);
        }
    }

    // --- Restart banner helpers ---

    // Operator deploys (deploy-to-droplet.ps1) take ~7-10 minutes end to end while the server
    // container rebuilds. Surface that realistic window so users don't read the short connection-
    // drain timer as the whole outage.
    private const string RestartDowntimeEstimate = "10 minutes";

    private void StartRestartBannerCountdown(DateTime restartAtUtc, int drainSeconds)
    {
        _restartTargetUtc = restartAtUtc;
        ShowRestartBanner(RestartBanner.Draining, FormatDrainText(drainSeconds));
        EnsureRestartBannerTimer();
    }

    private void ShowRestartBanner(RestartBanner kind, string text)
    {
        RestartBannerKind = kind;
        RestartBannerText = text;
    }

    private void ShowRestartBannerThenAutoDismiss(RestartBanner kind, string text, TimeSpan after)
    {
        ShowRestartBanner(kind, text);
        _restartBannerHideAtUtc = DateTime.UtcNow.Add(after);
        EnsureRestartBannerTimer();
    }

    private void HideRestartBanner()
    {
        RestartBannerKind = RestartBanner.Hidden;
        RestartBannerText = "";
        _restartBannerTimer?.Stop();
    }

    private void EnsureRestartBannerTimer()
    {
        if (_restartBannerTimer is not null)
        {
            _restartBannerTimer.Start();
            return;
        }

        _restartBannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _restartBannerTimer.Tick += (_, _) => TickRestartBanner();
        _restartBannerTimer.Start();
    }

    private void TickRestartBanner()
    {
        if (RestartBannerKind == RestartBanner.Draining)
        {
            int remaining = (int)Math.Max(0, Math.Ceiling((_restartTargetUtc - DateTime.UtcNow).TotalSeconds));
            RestartBannerText = FormatDrainText(remaining);
            return;
        }

        if (RestartBannerKind == RestartBanner.Restored && DateTime.UtcNow >= _restartBannerHideAtUtc)
        {
            HideRestartBanner();
        }
    }

    private static string FormatDrainText(int remainingSeconds) =>
        remainingSeconds > 0
            ? $"Server going down for planned maintenance in ~{remainingSeconds}s — usually back within {RestartDowntimeEstimate}. Commands disabled."
            : $"Server restarting now — usually back within {RestartDowntimeEstimate}. Commands disabled.";
}

internal static partial class MainViewModelRoomsLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Connection failed")]
    internal static partial void ConnectionFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch the permitted ARTCCs; assuming the home ARTCC only")]
    internal static partial void FailedToFetchThePermittedARTCCs(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "LeaveRoom on disconnect failed")]
    internal static partial void LeaveRoomOnDisconnectFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenStripsInBrowser failed for {Url}")]
    internal static partial void OpenStripsInBrowserFailedFor(this ILogger logger, Exception ex, string url);

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenTdlsInBrowser failed for {Url}")]
    internal static partial void OpenTdlsInBrowserFailedFor(this ILogger logger, Exception ex, string url);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "CopyTrafficFeedUrl skipped: room {RoomId}, server URL set {HasUrl}, clipboard set {HasClipboard}"
    )]
    internal static partial void CopyTrafficFeedUrlSkippedRoomServerURLSet(this ILogger logger, string? roomId, bool hasUrl, bool hasClipboard);

    [LoggerMessage(Level = LogLevel.Warning, Message = "CopyTrafficFeedUrl failed for {Url}")]
    internal static partial void CopyTrafficFeedUrlFailedFor(this ILogger logger, Exception ex, string url);

    [LoggerMessage(Level = LogLevel.Error, Message = "CreateRoom failed")]
    internal static partial void CreateRoomFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Closed room {RoomId} after joining it failed")]
    internal static partial void ClosedRoomAfterJoiningItFailed(this ILogger logger, string roomId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "CloseRoom {RoomId} failed after joining it failed")]
    internal static partial void CloseRoomFailedAfterJoiningItFailed(this ILogger logger, Exception ex, string roomId);

    [LoggerMessage(Level = LogLevel.Error, Message = "JoinRoom failed")]
    internal static partial void JoinRoomFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "LeaveRoom failed")]
    internal static partial void LeaveRoomFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh room list")]
    internal static partial void FailedToRefreshRoomList(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "KickMember failed")]
    internal static partial void KickMemberFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CrcLobby] Pull returned: {Count} clients ({Details})")]
    internal static partial void CrcLobbyPullReturnedClients(this ILogger logger, int count, string details);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh CRC lists")]
    internal static partial void FailedToRefreshCRCLists(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "PullCrcClient failed")]
    internal static partial void PullCrcClientFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh RPO lobby")]
    internal static partial void FailedToRefreshRPOLobby(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "PullRpo failed")]
    internal static partial void PullRpoFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "KickCrcClient failed")]
    internal static partial void KickCrcClientFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "FindRoomForMyCid after reconnect failed")]
    internal static partial void FindRoomForMyCidAfterReconnectFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Rejoin room after reconnect failed")]
    internal static partial void RejoinRoomAfterReconnectFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Connection closed permanently")]
    internal static partial void ConnectionClosedPermanently(this ILogger logger, Exception? ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auto-join on RoomAvailableForCid failed")]
    internal static partial void AutoJoinOnRoomAvailableForCidFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "[CrcLobby] Push received: {Count} clients ({Details})")]
    internal static partial void CrcLobbyPushReceivedClients(this ILogger logger, int count, string details);

    [LoggerMessage(Level = LogLevel.Error, Message = "AssignAircraft failed")]
    internal static partial void AssignAircraftFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "UnassignAircraft failed")]
    internal static partial void UnassignAircraftFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch assignments")]
    internal static partial void FailedToFetchAssignments(this ILogger logger, Exception ex);
}

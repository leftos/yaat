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

public partial class MainView : UserControl
{
    private static readonly ILogger Log = SimLog.CreateLogger("Yaat.VStrips.Web.MainView");

    // The bay zoom as an integer percent, the unit the desktop saves it in.
    private const string ZoomStorageKey = "yaat.vstrips.zoomPercent";

    private static bool s_zoomSaveFailureLogged;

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

        UserControl? stripsView = this.FindControl<UserControl>("StripsView");
        stripsView?.DataContext = vm;

        if (HasIdentity())
        {
            SetStatus("Initializing...");
            _ = ConnectAndAutoJoinAsync(vm);
        }
        else
        {
            // The static sign-in page in wwwroot/index.html authenticates with VATSIM and fills in the
            // initials/ARTCC params before loading the WASM, so this branch should never run via the
            // normal flow. Show a recovery hint for the URL-mangled case.
            SetStatus("Missing initials/ARTCC — reload /vstrips/ to sign in and set them.");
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
            Log.LogWarning(ex, "Setting document.title failed");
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
            Log.LogWarning(ex, "Reading the saved zoom failed");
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
                Log.LogWarning(ex, "Saving the zoom failed");
            }
        }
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
            Log.LogWarning(ex, "SendCommand failed: {Command}", command);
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
        string serverUrl = _queryParams.GetValueOrDefault("server", App.LocationOrigin);
        string initials = _queryParams.GetValueOrDefault("initials", "");
        string artcc = _queryParams.GetValueOrDefault("artcc", "");
        string explicitRoomId = _queryParams.GetValueOrDefault("room", "");

        try
        {
            string what = string.IsNullOrEmpty(serverUrl) ? "(same-origin)" : serverUrl;
            LogConnecting(what);
            SetStatus($"Connecting to {what}...");
            await _connection.ConnectAsync(serverUrl);
            SetStatus($"Connected to {what} — looking up room...");
        }
        catch (Exception ex)
        {
            Log.LogError(ex, "Connect failed");
            SetStatus($"Connect failed: {ex.Message}");
            return;
        }

        if (!string.IsNullOrEmpty(explicitRoomId))
        {
            SetStatus($"Joining room {explicitRoomId}...");
            await JoinRoomAsync(vm, explicitRoomId, initials, artcc);
            return;
        }

        try
        {
            BrowserRoomInfoDto? room = await _connection.FindRoomForMyCidAsync();
            if (room is null)
            {
                Log.LogInformation("No active room found yet; will auto-join when one becomes available");
                SetStatus("Connected — no active room yet. Waiting for one to become available...");
                _connection.RoomAvailableForCid += async roomId =>
                {
                    if (vm.IsConnected)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => JoinRoomAsync(vm, roomId, initials, artcc));
                    }
                };
                return;
            }
            SetStatus($"Connected, found room {room.RoomId} ({room.CreatorInitials}) — joining...");
            await JoinRoomAsync(vm, room.RoomId, initials, artcc);
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "Auto-join lookup failed");
            SetStatus($"Auto-join lookup failed: {ex.Message}");
        }
    }

    private static void LogConnecting(string what)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.LogInformation("Connecting to {Server}", what);
        }
    }

    private async Task JoinRoomAsync(VStripsViewModel vm, string roomId, string initials, string artcc)
    {
        try
        {
            BrowserJoinRoomResultDto? state = await _connection.JoinRoomAsync(roomId, initials, artcc, ClientKind.VStrips);
            if (state is null)
            {
                Log.LogWarning("JoinRoom {RoomId} returned null state", roomId);
                SetStatus($"JoinRoom {roomId} returned null — room may have ended");
                return;
            }
            int bayCount = state.FlightStripsConfig?.Bays?.Length ?? 0;
            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.LogInformation(
                    "Joined {RoomId} as {Initials}; scenario={Scenario}; facility={Facility}; bays={BayCount}",
                    roomId,
                    initials,
                    state.ScenarioName ?? "(none)",
                    state.FlightStripsConfig?.FacilityName ?? "(none)",
                    bayCount
                );
            }
            SetStatus(
                state.FlightStripsConfig is null
                    ? $"Joined {roomId} ({state.ScenarioName ?? "no scenario"}) — server returned no flight-strips config (no scenario loaded?)"
                    : $"Joined {roomId} ({state.ScenarioName ?? "no scenario"}) — facility {state.FlightStripsConfig.FacilityName}, {bayCount} bay(s)"
            );
            vm.ApplyBayConfig(state.FlightStripsConfig);
            _ = vm.RefreshAccessibleFacilitiesAsync();
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "JoinRoom {RoomId} failed", roomId);
            SetStatus($"JoinRoom {roomId} failed: {ex.Message}");
        }
    }
}

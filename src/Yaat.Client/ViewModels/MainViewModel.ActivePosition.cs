using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The controller's current operating TCP (the server's persistent "active position"), shown as a
/// dropdown in the terminal input bar. Selecting a TCP runs <c>AS [TCP]</c>. The selection mirrors
/// the server: it follows a standalone <c>AS [TCP]</c> (delivered by the <c>PositionDisplayChanged</c>
/// broadcast) but NOT a one-shot <c>AS [TCP] [command]</c>, which never changes the active position.
/// The option list is the online controllers' TCPs plus the current one. The default is the scenario's
/// student position, delivered in the scenario bootstrap's <c>PositionDisplayConfig.TcpCode</c>.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Lives for the process; MainWindow.OnClosing does not dispose it, given the close path's freeze history."
)]
public partial class MainViewModel
{
    /// <summary>The TCP the controller is currently operating as (e.g. "3Y"); null before a scenario loads.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActiveTcpSelector))]
    private string? _activeTcp;

    /// <summary>TCP codes selectable in the active-position dropdown: online controllers + the current TCP.</summary>
    public ObservableCollection<string> ActiveTcpOptions { get; } = [];

    /// <summary>Suppresses the AS command when <see cref="ActiveTcp"/> is updated from the server, not the user.</summary>
    private bool _suppressActiveTcpCommand;

    /// <summary>Whether the active-position dropdown is shown (only once a scenario has supplied a TCP).</summary>
    public bool ShowActiveTcpSelector => !string.IsNullOrEmpty(ActiveTcp);

    /// <summary>
    /// The position the controller operates as (name, frequency, facility, handoff code), as the server last sent it with the
    /// active TCP; null before a scenario loads, when the server did not find the position, and from a dropdown pick until the
    /// server's next update.
    /// </summary>
    public ActivePositionDto? ActivePosition { get; private set; }

    /// <summary>
    /// The callsign of the position the controller acts as, for the quick list's handoff and pointout rows: the server's
    /// last <see cref="ActivePosition"/>'s, and null from a dropdown pick until the server's next update, since the old
    /// callsign names the old position.
    /// </summary>
    public string? ActingCallsign { get; private set; }

    /// <summary>
    /// The facility the acting position's tracks are owned under (<see cref="ActivePositionDto.TrackFacilityId"/>), for the
    /// quick list's handoff and pointout rows. A dropdown pick keeps it until the server's next update replaces it, so a
    /// position in the same facility still matches while the server has not answered (it never does while replaying).
    /// </summary>
    public string? ActingTrackFacilityId { get; private set; }

    /// <summary>
    /// The most characters the room's STARS scratchpads hold, as the server last sent it with the active position (3 for a position
    /// whose facility has no STARS configuration, such as an ERAM sector, and for a student position with no TCP); 0 before a scenario loads, when the server sent no
    /// display config, and from a room restored from an older checkpoint.
    /// </summary>
    public int ScratchpadMaxLength { get; private set; }

    /// <summary>The student position's callsign as the server sent it, which track owners and online controllers carry.</summary>
    private string? _studentCallsign;

    /// <summary>
    /// The facility the student position's tracks are owned under, kept from the last time the server described it as the
    /// acting position; null until then.
    /// </summary>
    private string? _studentTrackFacilityId;

    /// <summary>Records the student position of the scenario, room or recording just loaded; null with none.</summary>
    internal void SetStudentPosition(string? callsign)
    {
        if (!string.Equals(callsign, _studentCallsign, StringComparison.Ordinal))
        {
            _studentTrackFacilityId = null;
        }

        _studentCallsign = callsign;
        ActiveStudentPositionKey = RadarSettingsKey.NormalizePosition(callsign);
    }

    /// <summary>
    /// The student position as a menu offers a handoff to it; null without one. It is named by its online controller's TCP or
    /// handoff code, else by the acting TCP while the client acts as it, else by its callsign.
    /// </summary>
    internal MenuStudent? MenuStudentPosition()
    {
        if (string.IsNullOrEmpty(_studentCallsign))
        {
            return null;
        }

        OnlineControllerDto? online = OnlineControllers.FirstOrDefault(c => string.Equals(c.Callsign, _studentCallsign, StringComparison.Ordinal));
        bool actingAsStudent = string.Equals(ActingCallsign, _studentCallsign, StringComparison.Ordinal);
        string?[] codes = [online?.Tcp, online?.HandoffCode, actingAsStudent ? ActiveTcp : null];
        string code = codes.FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? _studentCallsign;
        return new MenuStudent(_studentCallsign, _studentTrackFacilityId, code);
    }

    /// <summary>
    /// Sets the active position, its TCP and the scratchpad length limit from the server's <paramref name="config"/> (bootstrap
    /// seed or <c>PositionDisplayChanged</c>); null clears them.
    /// </summary>
    internal void SetActivePositionFromServer(PositionDisplayConfigDto? config)
    {
        ActivePosition = config?.ActivePosition;
        ActingCallsign = config?.ActivePosition?.Callsign;
        ActingTrackFacilityId = config?.ActivePosition?.TrackFacilityId;
        ScratchpadMaxLength = config?.ScratchpadMaxLength ?? 0;
        SetActiveTcpFromServer(config?.TcpCode);
        if ((ActingCallsign is not null) && string.Equals(ActingCallsign, _studentCallsign, StringComparison.Ordinal))
        {
            _studentTrackFacilityId = ActingTrackFacilityId;
        }

        OnPropertyChanged(nameof(ActivePosition));
        OnPropertyChanged(nameof(ActingCallsign));
        OnPropertyChanged(nameof(ActingTrackFacilityId));
        OnActivePositionForScopeProfile(config is null);
    }

    /// <summary>
    /// Sets the current operating TCP from the server (bootstrap seed or <c>PositionDisplayChanged</c>)
    /// without issuing an <c>AS</c> command, then refreshes the option list so the value is selectable.
    /// </summary>
    internal void SetActiveTcpFromServer(string? tcp)
    {
        string? normalized = string.IsNullOrEmpty(tcp) ? null : tcp;
        _suppressActiveTcpCommand = true;
        try
        {
            // Populate the options before assigning ActiveTcp: a ComboBox whose SelectedItem is set to
            // a value its ItemsSource doesn't yet contain renders blank, and re-adding the item later
            // does not re-sync the selection (re-seeding the same value fires no PropertyChanged).
            RebuildActiveTcpOptions(normalized);
            ActiveTcp = normalized;
        }
        finally
        {
            _suppressActiveTcpCommand = false;
        }
    }

    /// <summary>
    /// Reconciles <see cref="ActiveTcpOptions"/> with the online controllers' TCPs plus
    /// <paramref name="activeTcp"/>. Updates incrementally (the active TCP is always retained), so the
    /// ComboBox selection is never transiently cleared by a list reset.
    /// </summary>
    private void RebuildActiveTcpOptions(string? activeTcp)
    {
        var desired = new List<string>();
        if (!string.IsNullOrEmpty(activeTcp))
        {
            desired.Add(activeTcp);
        }

        IOrderedEnumerable<string> others = OnlineControllers
            .Select(c => c.Tcp)
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(t => t!)
            .Where(t => !string.Equals(t, activeTcp, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase);
        desired.AddRange(others);

        for (int i = ActiveTcpOptions.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(ActiveTcpOptions[i], StringComparer.OrdinalIgnoreCase))
            {
                ActiveTcpOptions.RemoveAt(i);
            }
        }

        foreach (string tcp in desired)
        {
            if (!ActiveTcpOptions.Contains(tcp, StringComparer.OrdinalIgnoreCase))
            {
                ActiveTcpOptions.Add(tcp);
            }
        }
    }

    partial void OnActiveTcpChanged(string? value)
    {
        // A user pick from the dropdown switches the active position. Server-originated updates set
        // _suppressActiveTcpCommand first so they don't echo an AS back to the server.
        if (_suppressActiveTcpCommand || string.IsNullOrEmpty(value))
        {
            return;
        }

        // The position the server last described is the old TCP's; drop it so readers fall back to the TCP until the server's
        // PositionDisplayChanged names the new one (it may never come: the server skips it while replaying).
        // The acting track facility is kept (ActingTrackFacilityId), the old callsign is not: it would match the old position.
        ActivePosition = null;
        ActingCallsign = null;
        OnPropertyChanged(nameof(ActivePosition));
        OnPropertyChanged(nameof(ActingCallsign));
        _ = SetActivePositionFromDropdownAsync(value);
    }

    private async Task SetActivePositionFromDropdownAsync(string tcp)
    {
        try
        {
            await _connection.SendCommandAsync("", $"AS {tcp}", _preferences.UserInitials);
        }
        catch (Exception ex)
        {
            _log.ActivePositionChangeFailed(ex);
            StatusText = FailureText.CouldNot("switch position", ex);
        }
    }
}

internal static partial class MainViewModelActivePositionLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Active position change failed")]
    internal static partial void ActivePositionChangeFailed(this ILogger logger, Exception ex);
}

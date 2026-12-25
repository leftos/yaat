using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// One facility group in the CRC-style controller list: a header (id + name) and its controllers.
/// Collapse state is backed by a shared set so it survives list rebuilds on refresh.
/// </summary>
public sealed partial class ControllerGroupVm(
    string facilityId,
    string? facilityName,
    IReadOnlyList<OnlineControllerDto> controllers,
    HashSet<string> collapsedFacilities
) : ObservableObject
{
    private readonly HashSet<string> _collapsedFacilities = collapsedFacilities;

    public string FacilityId { get; } = facilityId;
    public string? FacilityName { get; } = facilityName;
    public string Header => string.IsNullOrEmpty(FacilityName) ? FacilityId : $"{FacilityId} - {FacilityName}";
    public IReadOnlyList<OnlineControllerDto> Controllers { get; } = controllers;

    [ObservableProperty]
    private bool _isExpanded = !collapsedFacilities.Contains(facilityId);

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            _collapsedFacilities.Remove(FacilityId);
        }
        else
        {
            _collapsedFacilities.Add(FacilityId);
        }
    }

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;
}

/// <summary>
/// Online-controller list shown in the Controllers tab: the controllers present in the current
/// room (live CRC clients plus the scenario's auto-connect ATC positions), grouped by facility in
/// CRC style. Refreshed on demand and whenever CRC membership or the loaded scenario changes.
/// </summary>
public partial class MainViewModel
{
    public ObservableCollection<OnlineControllerDto> OnlineControllers { get; } = [];

    /// <summary>CRC-style facility groups, derived from <see cref="OnlineControllers"/>.</summary>
    public ObservableCollection<ControllerGroupVm> ControllerGroups { get; } = [];

    /// <summary>Facility ids the user has collapsed in the controller list; persists across refreshes.</summary>
    private readonly HashSet<string> _collapsedControllerFacilities = new(StringComparer.OrdinalIgnoreCase);

    [RelayCommand]
    private async Task RefreshOnlineControllersAsync()
    {
        if (!IsConnected || ActiveRoomId is null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                OnlineControllers.Clear();
                RebuildControllerGroups();
                RebuildActiveTcpOptions(ActiveTcp);
            });
            return;
        }

        try
        {
            List<OnlineControllerDto> controllers = await _connection.GetOnlineControllersAsync();
            Dispatcher.UIThread.Post(() =>
            {
                OnlineControllers.Clear();
                foreach (OnlineControllerDto c in controllers)
                {
                    OnlineControllers.Add(c);
                }

                RebuildControllerGroups();
                RebuildActiveTcpOptions(ActiveTcp);
            });
        }
        catch (Exception ex)
        {
            _log.FailedToRefreshOnlineControllers(ex);
        }
    }

    private void RebuildControllerGroups()
    {
        ControllerGroups.Clear();
        foreach (
            IGrouping<string, OnlineControllerDto>? group in OnlineControllers
                .GroupBy(c => c.FacilityId ?? "")
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        )
        {
            var ordered = group.OrderBy(c => c.Tcp ?? c.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            ControllerGroups.Add(new ControllerGroupVm(group.Key, group.First().FacilityName, ordered, _collapsedControllerFacilities));
        }
    }
}

internal static partial class MainViewModelControllersLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to refresh online controllers")]
    internal static partial void FailedToRefreshOnlineControllers(this ILogger logger, Exception ex);
}

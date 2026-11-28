using CommunityToolkit.Mvvm.ComponentModel;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// One aircraft in Refresh callsigns and routes' tick list: its callsign and route now and after the refresh, whether it is
/// ticked (by default when it can be), why it is left unchanged when it cannot be ticked, and the warnings the refresh raised.
/// </summary>
/// <param name="aircraftId">The aircraft's document id.</param>
/// <param name="callsign">The callsign now.</param>
/// <param name="callsignAfter">The callsign after the refresh.</param>
/// <param name="route">The filed route now and after the refresh.</param>
/// <param name="reason">Why the aircraft is left unchanged; null when the refresh changes it.</param>
public sealed partial class ApplyRouteRefreshRow(
    string aircraftId,
    string callsign,
    string callsignAfter,
    (string Now, string After) route,
    string? reason
) : ObservableObject
{
    [ObservableProperty]
    private bool _isTicked = reason is null;

    /// <summary>Gets the aircraft's document id.</summary>
    public string AircraftId { get; } = aircraftId;

    /// <summary>Gets the callsign now.</summary>
    public string Callsign { get; } = callsign;

    /// <summary>Gets the callsign after the refresh.</summary>
    public string CallsignAfter { get; } = callsignAfter;

    /// <summary>Gets the filed route now; empty without a flight plan.</summary>
    public string Route { get; } = route.Now;

    /// <summary>Gets the filed route after the refresh.</summary>
    public string RouteAfter { get; } = route.After;

    /// <summary>Gets why the aircraft is left unchanged; null when the refresh changes it.</summary>
    public string? Reason { get; } = reason;

    /// <summary>Gets the refresh's warnings about the aircraft, in the stamp's order; empty on a greyed row, whose reason says why it is left unchanged.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Gets a value indicating whether the row lists any warnings.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Gets a value indicating whether the row can be ticked: only an aircraft the refresh changes.</summary>
    public bool CanTick => Reason is null;

    /// <summary>Gets the callsign line: "{now} → {after}" when the refresh changes it, else the callsign.</summary>
    public string CallsignText =>
        (CanTick && !string.Equals(Callsign, CallsignAfter, StringComparison.Ordinal)) ? $"{Callsign} → {CallsignAfter}" : Callsign;

    /// <summary>Gets the route line: "{now} → {after}" when the refresh changes it, else the route.</summary>
    public string RouteText => (CanTick && !string.Equals(Route, RouteAfter, StringComparison.Ordinal)) ? $"{Route} → {RouteAfter}" : Route;

    partial void OnIsTickedChanged(bool value)
    {
        if (value && !CanTick)
        {
            IsTicked = false;
        }
    }
}

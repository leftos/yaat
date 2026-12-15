using System.ComponentModel;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's draw-route mode: its own <see cref="DrawRouteState"/>, started from the aircraft menu's Draw route or a EuroScope
/// Destination field, left by Esc, by a selection that leaves the drawn aircraft and with the per-track state.
/// </summary>
public sealed partial class ScopeViewModel
{
    private DrawRouteState? _drawRoute;

    // The aircraft a heading was asked for while no view has taken the request yet.
    private string? _drawHeadingRequest;

    /// <summary>This scope's draw-route mode, made on first use.</summary>
    public DrawRouteState DrawRoute => _drawRoute ??= CreateDrawRoute();

    /// <summary>
    /// Sends a pilot command for a callsign with the user's initials: (callsign, command, initials). Null sends through
    /// <see cref="MainViewModel.SendCommandForViewAsync"/>. Test seam.
    /// </summary>
    internal Func<string, string, string, Task>? SendPilotCommand { get; set; }

    /// <summary>
    /// Asked by Esc before it cancels the route: closes the open waypoint-condition popup or waypoint menu and answers whether
    /// either was open, so that Esc closes only that. Set by the view.
    /// </summary>
    internal Func<bool>? CloseRouteOverlays { get; set; }

    /// <summary>Raised by <see cref="EnterDrawHeading"/>; the view on screen takes the request and starts the vector on its canvas.</summary>
    internal event Action? DrawHeadingRequested;

    /// <summary>
    /// Starts drawing a route for <paramref name="callsign"/>: selects the aircraft and disarms the Rings tool, so the next left
    /// clicks place waypoints.
    /// </summary>
    public void EnterDrawRoute(string callsign)
    {
        SelectAircraft(callsign);
        DisarmRingTool();
        DrawRoute.Enter(callsign);
    }

    /// <summary>
    /// Asks the view to start a heading vector for <paramref name="callsign"/>, whose state lives on the canvas. The request
    /// waits (<see cref="TakeDrawHeadingRequest"/>) until a view of this Scope is on screen, so a Radar tab just picked takes it
    /// as it shows.
    /// </summary>
    public void EnterDrawHeading(string callsign)
    {
        _drawHeadingRequest = callsign;
        DrawHeadingRequested?.Invoke();
    }

    /// <summary>The callsign <see cref="EnterDrawHeading"/> asked a heading for, handed out once; null with none waiting.</summary>
    internal string? TakeDrawHeadingRequest()
    {
        string? callsign = _drawHeadingRequest;
        _drawHeadingRequest = null;
        return callsign;
    }

    /// <summary>Sends the drawn route with the user's initials and leaves the mode.</summary>
    public Task ConfirmDrawRouteAsync() => DrawRoute.ConfirmAsync(Main.Preferences.UserInitials);

    private DrawRouteState CreateDrawRoute()
    {
        var route = new DrawRouteState(() => Main.ScopeMaps.Fixes, SendRouteCommand);
        PropertyChanged += CancelDrawRouteOnSelection;
        return route;
    }

    /// <summary>Sends "FH {heading}" for <paramref name="callsign"/> with the user's initials.</summary>
    public Task FlyHeadingAsync(string callsign, int heading) => SendRouteCommand(callsign, $"FH {heading}", Main.Preferences.UserInitials);

    private Task SendRouteCommand(string callsign, string command, string initials) =>
        (SendPilotCommand ?? Main.SendCommandForViewAsync)(callsign, command, initials);

    // A selection that leaves the aircraft the route is drawn for cancels the route.
    private void CancelDrawRouteOnSelection(object? sender, PropertyChangedEventArgs e)
    {
        if (
            (e.PropertyName == nameof(SelectedAircraft))
            && (_drawRoute is { IsDrawing: true } route)
            && (SelectedAircraft?.Callsign != route.Callsign)
        )
        {
            route.Cancel();
        }
    }

    partial void EscapeDrawRoute(ref bool handled)
    {
        if (handled || (_drawRoute is not { IsDrawing: true } route))
        {
            return;
        }

        if (CloseRouteOverlays?.Invoke() != true)
        {
            route.Cancel();
        }

        handled = true;
    }

    partial void ClearDrawRouteTrackState() => _drawRoute?.Cancel();
}

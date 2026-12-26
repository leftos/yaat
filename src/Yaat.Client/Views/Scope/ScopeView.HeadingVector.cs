using Avalonia;
using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The Scope view's elastic heading vector: the EuroScope AHDG field press starts it for its aircraft, and the aircraft menu's
/// Draw heading… starts it armed through <see cref="ScopeViewModel.EnterDrawHeading"/>; a confirmed vector
/// sends "FH {heading}" through the view model's pilot-command seam, and starting a route takes an armed vector with it, so only
/// one mode is up at a time.
/// </summary>
public partial class ScopeView
{
    private ScopeViewModel? _headingVectorVm;

    partial void WireHeadingVector()
    {
        Canvas.HeadingVectorConfirmed += OnHeadingVectorConfirmed;
        // A Radar tab picked for a heading asked of it takes the request once its canvas is in the window.
        Canvas.AttachedToVisualTree += (_, _) => OnDrawHeadingRequested();
    }

    partial void AttachHeadingVector(ScopeViewModel vm)
    {
        _headingVectorVm = vm;
        vm.DrawRoute.Changed += OnDrawRouteStarted;
        vm.DrawHeadingRequested += OnDrawHeadingRequested;
    }

    partial void DetachHeadingVector(ScopeViewModel vm)
    {
        vm.DrawRoute.Changed -= OnDrawRouteStarted;
        vm.DrawHeadingRequested -= OnDrawHeadingRequested;
        _headingVectorVm = null;
        Canvas.CancelHeadingVector();
    }

    // The EuroScope AHDG field: leaves a route being drawn, then starts the vector from the field's press point, inert for an
    // aircraft that may not be commanded.
    private void StartFieldHeadingVector(ScopeViewModel vm, AircraftModel ac, Point pos)
    {
        if (!AcceptsFlightCommands(ac))
        {
            return;
        }

        CancelRouteForHeadingVector(vm);
        Canvas.EnterHeadingVector(ac.Callsign, pos);
    }

    // Takes the heading the menu asked of this Scope, only in the view on screen, since the docked tab and the pop-out share one
    // view model: brings its window forward and starts the vector armed. The view's pan and zoom stay as they are.
    private void OnDrawHeadingRequested()
    {
        if (
            (_headingVectorVm is not { } vm)
            || (TopLevel.GetTopLevel(Canvas) is not { } topLevel)
            || (!Canvas.IsEffectivelyVisible)
            || (vm.TakeDrawHeadingRequest() is not { } callsign)
        )
        {
            return;
        }

        AircraftModel? ac = vm.Main.Aircraft.FirstOrDefault(a => string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
        if ((ac is null) || !AcceptsFlightCommands(ac))
        {
            Log.DrawHeadingLeftTheTrafficOr(callsign);
            return;
        }

        (topLevel as Window)?.RestoreAndActivate();
        CancelRouteForHeadingVector(vm);
        Canvas.ArmHeadingVector(ac);
    }

    private static void CancelRouteForHeadingVector(ScopeViewModel vm)
    {
        if (vm.DrawRoute.IsDrawing)
        {
            vm.DrawRoute.Cancel();
        }
    }

    // A route starting, from the menu or the Destination field, takes an armed heading vector with it.
    private void OnDrawRouteStarted()
    {
        if (_headingVectorVm is { DrawRoute.IsDrawing: true })
        {
            Canvas.CancelHeadingVector();
        }
    }

    private async void OnHeadingVectorConfirmed(string callsign, int heading)
    {
        if (_headingVectorVm is not { } vm)
        {
            return;
        }

        await vm.FlyHeadingAsync(callsign, heading);
    }
}

internal static partial class ScopeViewHeadingVectorLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Draw heading: {Callsign} left the traffic or takes no flight commands now; no heading started"
    )]
    internal static partial void DrawHeadingLeftTheTrafficOr(this ILogger logger, string callsign);
}

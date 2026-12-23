using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Yaat.Client.Models;
using Yaat.Client.ViewModels;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The view's map-tools wiring: Control for the MVA readout, the hold keys' readouts (let go with the key, the focus, the window,
/// a detach, a DataContext change or the profile), the view model's LOCK on the canvas's pan and zoom, its range
/// ring and PLACE RR's click, its FIX overlay and pinned markers, its datablock deconfliction mode, and its weather lines under
/// the clock line, set above the ERAM entry boxes while they show; WX off hides both, and ERAM's declutter level 3 hides the
/// clock line and the boxes, the weather lines then sitting at the bottom margin.
/// </summary>
public partial class ScopeView
{
    // The window whose deactivation lets go of Control, while the canvas is in its visual tree.
    private WindowBase? _mapToolsWindow;

    partial void WireMapTools()
    {
        // Seen even when the entry takes the key, so a Control press or release always reaches the readout.
        Canvas.AddHandler(KeyDownEvent, (_, e) => Canvas.TrackMvaKey(e, isDown: true), RoutingStrategies.Bubble, handledEventsToo: true);
        Canvas.AddHandler(KeyUpEvent, (_, e) => Canvas.TrackMvaKey(e, isDown: false), RoutingStrategies.Bubble, handledEventsToo: true);
        Canvas.AddHandler(KeyUpEvent, (_, e) => Canvas.ReleaseReadoutKey(e.Key), RoutingStrategies.Bubble, handledEventsToo: true);
        Canvas.AddHandler(KeyUpEvent, OnCanvasKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
        Canvas.LostFocus += (_, _) => ReleaseHeldKeys();
        Canvas.AttachedToVisualTree += OnMapToolsCanvasAttached;
        Canvas.DetachedFromVisualTree += OnMapToolsCanvasDetached;
        Canvas.RangeRingPlaced += OnRangeRingPlaced;
        EntryLayer.EramBoxes.PropertyChanged += OnEramBoxesPropertyChanged;
    }

    // A Control or hold-key release while another window has the keyboard never reaches the canvas, so a deactivation lets go of
    // Control and of every held readout.
    private void OnMapToolsCanvasAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _mapToolsWindow = TopLevel.GetTopLevel(Canvas) as WindowBase;
        _mapToolsWindow?.Deactivated += OnMapToolsWindowDeactivated;
    }

    private void OnMapToolsCanvasDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _mapToolsWindow?.Deactivated -= OnMapToolsWindowDeactivated;
        _mapToolsWindow = null;
        Canvas.ReleaseReadouts();
    }

    private void OnMapToolsWindowDeactivated(object? sender, EventArgs e) => ReleaseHeldKeys();

    // A key release while the canvas lacks the keyboard never reaches it, so losing the keyboard lets go of every held key.
    private void ReleaseHeldKeys()
    {
        Canvas.ReleaseMvaKey();
        Canvas.ReleaseReadouts();
    }

    // A held readout belongs to the dialect of the profile it was pressed on, so a profile change lets go of it.
    private void OnHoldKeysPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScopeViewModel.ProfileKind))
        {
            Canvas.ReleaseReadouts();
        }
    }

    private void OnRangeRingPlaced(object? sender, LatLon at) => (DataContext as ScopeViewModel)?.PlaceRangeRing(at);

    // The ERAM entry boxes grow with their feedback lines, and the weather sits above them.
    private void OnEramBoxesPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == BoundsProperty) && (DataContext is ScopeViewModel vm))
        {
            SyncWeather(vm);
        }
    }

    partial void AttachMapTools(ScopeViewModel vm)
    {
        vm.PropertyChanged += OnMapToolsPropertyChanged;
        vm.PropertyChanged += OnFixesAndMarkersPropertyChanged;
        vm.PropertyChanged += OnDeconflictPropertyChanged;
        vm.PropertyChanged += OnHoldKeysPropertyChanged;
        vm.Main.PropertyChanged += OnNexradMainPropertyChanged;
        SyncNexrad(vm);
        SyncEramFrameSettings(vm);
        Canvas.DeconflictMode = vm.DeconflictMode;
        SyncPanZoomLock(vm);
        SyncRangeRing(vm);
        Canvas.IsPlacingRangeRing = vm.IsPlacingRangeRing;
        SyncWeather(vm);
        Canvas.ShownFixes = vm.ShownFixes;
        Canvas.PinnedMarkers = vm.Markers;
    }

    partial void DetachMapTools(ScopeViewModel vm)
    {
        vm.PropertyChanged -= OnMapToolsPropertyChanged;
        vm.PropertyChanged -= OnFixesAndMarkersPropertyChanged;
        vm.PropertyChanged -= OnDeconflictPropertyChanged;
        vm.PropertyChanged -= OnHoldKeysPropertyChanged;
        vm.Main.PropertyChanged -= OnNexradMainPropertyChanged;
        Canvas.Nexrad = null;
        Canvas.ReleaseReadouts();
        Canvas.DeconflictMode = DatablockDeconflictMode.Off;
        Canvas.IsPanZoomEnabled = true;
        Canvas.RangeRing = null;
        Canvas.IsPlacingRangeRing = false;
        Canvas.Weather = null;
        Canvas.ClockSource = null;
        Canvas.ShownFixes = null;
        Canvas.PinnedMarkers = [];
    }

    private void OnDeconflictPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((sender is ScopeViewModel vm) && (e.PropertyName == nameof(ScopeViewModel.DeconflictMode)))
        {
            Canvas.DeconflictMode = vm.DeconflictMode;
        }
    }

    private void OnFixesAndMarkersPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ScopeViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(ScopeViewModel.ShownFixes))
        {
            Canvas.ShownFixes = vm.ShownFixes;
        }
        else if (e.PropertyName == nameof(ScopeViewModel.Markers))
        {
            Canvas.PinnedMarkers = vm.Markers;
        }
    }

    private void OnMapToolsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ScopeViewModel vm)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(ScopeViewModel.NexradLevels):
                SyncNexrad(vm);
                break;
            case nameof(ScopeViewModel.EramFontSizes)
            or nameof(ScopeViewModel.EramTargetAltitudeLimits)
            or nameof(ScopeViewModel.EramLdbAltitudeLimits)
            or nameof(ScopeViewModel.EramCursorSize)
            or nameof(ScopeViewModel.EramRadarFilters)
            or nameof(ScopeViewModel.EramBeaconCodes):
                SyncEramFrameSettings(vm);
                break;
            case nameof(ScopeViewModel.IsPanZoomLocked):
                SyncPanZoomLock(vm);
                break;
            case nameof(ScopeViewModel.ShowRangeRing)
            or nameof(ScopeViewModel.RangeRingSizeNm)
            or nameof(ScopeViewModel.RangeRingCenterShown)
            or nameof(ScopeViewModel.ShowsRangeRings):
                SyncRangeRing(vm);
                break;
            case nameof(ScopeViewModel.IsPlacingRangeRing):
                Canvas.IsPlacingRangeRing = vm.IsPlacingRangeRing;
                break;
            case nameof(ScopeViewModel.ShowWeather)
            or nameof(ScopeViewModel.WeatherLines)
            or nameof(ScopeViewModel.ProfileKind)
            or nameof(ScopeViewModel.DeclutterLevel):
                SyncWeather(vm);
                break;
        }
    }

    // The room's NEXRAD picture lives on the main view model, shared by every Scope window.
    private void OnNexradMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if ((e.PropertyName == nameof(MainViewModel.Nexrad)) && (DataContext is ScopeViewModel vm))
        {
            SyncNexrad(vm);
        }
    }

    private void SyncNexrad(ScopeViewModel vm)
    {
        Canvas.Nexrad = vm.Main.Nexrad;
        Canvas.NexradLevels = vm.NexradLevels;
    }

    // ERAM's FONT sizes and altitude limits, which the frame lays out by.
    private void SyncEramFrameSettings(ScopeViewModel vm)
    {
        Canvas.EramFontSizes = vm.EramFontSizes;
        Canvas.EramTargetAltitudeLimits = vm.EramTargetAltitudeLimits;
        Canvas.EramLdbAltitudeLimits = vm.EramLdbAltitudeLimits;
        Canvas.EramCursorSize = vm.EramCursorSize;
        Canvas.EramRadarFilters = vm.EramRadarFilters;
        Canvas.EramBeaconCodes = vm.EramBeaconCodes;
    }

    private void SyncPanZoomLock(ScopeViewModel vm) => Canvas.IsPanZoomEnabled = !vm.IsPanZoomLocked;

    private void SyncRangeRing(ScopeViewModel vm) =>
        Canvas.RangeRing =
            (vm.ShowsRangeRings && vm.ShowRangeRing && (vm.RangeRingCenterShown is { } center))
                ? new ScopeRangeRing(center, vm.RangeRingSizeNm)
                : null;

    // With WX on the overlay always draws: the clock line alone while no weather is loaded. ERAM's declutter level 3 takes the
    // clock line (CRC's time view) off it, leaving the weather lines.
    private void SyncWeather(ScopeViewModel vm)
    {
        Canvas.ClockSource = vm.HidesEntryBoxesAndClock ? null : vm.CurrentClockLine;
        Canvas.Weather = vm.ShowWeather ? new ScopeWeatherText(vm.WeatherLines, WeatherBottomInset(vm), Clock: null) : null;
    }

    /// <summary>
    /// How far above the canvas's bottom edge the weather ends: the margin on a STARS profile or while the declutter level hides
    /// the Response Area and the MCA, else the margin above them.
    /// </summary>
    private float WeatherBottomInset(ScopeViewModel vm)
    {
        if ((!vm.IsEramEntryLayout) || vm.HidesEntryBoxesAndClock)
        {
            return ScopeMapToolsRenderer.WeatherMargin;
        }

        StackPanel boxes = EntryLayer.EramBoxes;
        return (float)(boxes.Bounds.Height + boxes.Margin.Bottom) + ScopeMapToolsRenderer.WeatherMargin;
    }
}

using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Sim;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// Update callsigns and routes: the window's other mode, over the Aircraft tab's selection with the chosen profile and route.
/// Callsigns re-rolls each aircraft's type and callsign from the profile's pools, Routes writes the rest of the stamp, each on
/// its own. Preview lists every selected aircraft with its callsign and route now and after, ticked when the refresh changes
/// it, greyed with the reason when it does not; Refresh writes the ticked ones as one undo step, re-stamped from the kept
/// seeds against the document as it is then, so it writes what Preview showed. No two refreshed aircraft share a callsign.
/// </summary>
public sealed partial class ApplyRouteViewModel
{
    /// <summary>The reason on an aircraft the callsign re-roll found no free callsign for.</summary>
    public const string NoFreeCallsignText = "Left unchanged: no free callsign from the profile's pools (100 tries).";

    private const string NothingToChangeText = "Left unchanged: nothing to change.";

    private const string GoneText = "Left unchanged: the aircraft is no longer in the scenario.";

    private const string NoRouteText = "Left unchanged: no route is chosen.";

    // The route a callsigns-only refresh passes; the stamp never reads it without routes in scope.
    private static readonly StampRoute NoRoute = new("", "", []);

    // The seeds each refresh row was previewed with, in row order; empty when there is no preview Refresh may write.
    private readonly List<StampSeeds> _refreshSeeds = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainButtonText), nameof(MainButtonNeeds))]
    private bool _isRefreshMode;

    [ObservableProperty]
    private bool _refreshCallsigns = true;

    [ObservableProperty]
    private bool _refreshRoutes = true;

    [ObservableProperty]
    private string? _refreshStatus;

    /// <summary>Gets the selected aircraft, one row each in document order, as the last refresh Preview stamped them.</summary>
    public ObservableCollection<ApplyRouteRefreshRow> RefreshRows { get; } = [];

    /// <summary>Gets the number of aircraft selected in the Aircraft tab.</summary>
    public int SelectionCount => _aircraft.SelectedIds.Count;

    /// <summary>Gets the mode switch's Refresh label, "Update the selection ({n})".</summary>
    public string RefreshModeText => $"Update the selection ({SelectionCount})";

    /// <summary>Gets the Refresh mode's heading, "Update {n} aircraft".</summary>
    public string RefreshHeading => $"Update {SelectionCount} aircraft";

    /// <summary>Gets the main button's text: "Update" in Refresh mode, else "Apply".</summary>
    public string MainButtonText => IsRefreshMode ? "Update" : "Apply";

    /// <summary>Gets what the main button needs, shown while it is grayed: a preview to apply, or a ticked aircraft to update.</summary>
    public string MainButtonNeeds =>
        IsRefreshMode
            ? "Preview the update first, then tick an aircraft it changes."
            : "Preview a route and a profile that change this aircraft first.";

    // Previews the refresh of every selected aircraft: draws each one's pool and id seeds, in document order, and one time.
    private void PreviewSelection()
    {
        ClearRefresh();
        if ((SelectedProfile is not { } profile) || (!RefreshCallsigns && !RefreshRoutes))
        {
            return;
        }

        DateTimeOffset now = _services.Clock.GetUtcNow();
        foreach (string id in _aircraft.SelectedIds)
        {
            _refreshSeeds.Add(new StampSeeds(id, _services.Seeds.Next(), _services.Seeds.Next(), now));
        }

        foreach (RefreshStamp stamp in StampBatch(profile))
        {
            ApplyRouteRefreshRow row = RowFor(stamp);
            row.PropertyChanged += OnRefreshRowChanged;
            RefreshRows.Add(row);
        }

        RefreshCommand.NotifyCanExecuteChanged();
    }

    // Writes the ticked aircraft of the last refresh Preview, each re-stamped from its kept seeds as the document holds it now.
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private void Refresh()
    {
        if (!CanRefresh() || (SelectedProfile is not { } profile))
        {
            return;
        }

        var ticked = new HashSet<string>(RefreshRows.Where(r => r.IsTicked).Select(r => r.AircraftId), StringComparer.Ordinal);
        var writes = new List<(int Index, ScenarioAircraft Stamped)>();
        foreach (RefreshStamp stamp in StampBatch(profile))
        {
            if ((stamp is { Reason: null, Result: { } result }) && ticked.Contains(stamp.AircraftId))
            {
                writes.Add((stamp.Index, result.Aircraft));
            }
        }

        int total = RefreshRows.Count;
        _refreshSeeds.Clear();
        RefreshCommand.NotifyCanExecuteChanged();
        int written = _aircraft.ApplyStamps(writes);
        RefreshStatus = $"{written} updated, {total - written} left unchanged.";
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.RefreshCallsignsAndRoutesUpdatedLeft(written, total - written);
        }
    }

    private bool CanRefresh() => IsRefreshMode && (_refreshSeeds.Count > 0) && (SelectedProfile is not null) && RefreshRows.Any(r => r.IsTicked);

    private StampScope RefreshScope() =>
        (RefreshCallsigns ? (StampScope.Callsigns | StampScope.RequireFreeCallsign) : StampScope.None)
        | (RefreshRoutes ? StampScope.Routes : StampScope.None);

    // Every kept aircraft stamped in row order, each one's callsign then taken for the ones after it, ignoring case.
    private List<RefreshStamp> StampBatch(StampProfile profile)
    {
        var batchTaken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stamps = new List<RefreshStamp>();
        foreach (StampSeeds seeds in _refreshSeeds)
        {
            int index = _aircraft.DocumentIndexOf(seeds.AircraftId);
            RefreshStamp stamp =
                (index < 0) ? new RefreshStamp(seeds.AircraftId, -1, null, null, GoneText) : StampOne(index, profile, seeds, batchTaken);
            if ((stamp.Result?.Aircraft ?? stamp.Before) is { } after)
            {
                batchTaken.Add(after.AircraftId);
            }

            stamps.Add(stamp);
        }

        return stamps;
    }

    private RefreshStamp StampOne(int index, StampProfile profile, StampSeeds seeds, HashSet<string> batchTaken)
    {
        ScenarioAircraft aircraft = _aircraft.AircraftAt(index);
        (StampRoute? route, string? problem) = RefreshRoutes ? RouteFor(aircraft) : (NoRoute, null);
        if (route is null)
        {
            return new RefreshStamp(seeds.AircraftId, index, aircraft, null, problem ?? NoRouteText);
        }

        var taken = new HashSet<string>(_aircraft.CallsignsExcept(index), StringComparer.OrdinalIgnoreCase);
        taken.UnionWith(batchTaken);
        var context = new StampContext(seeds.Now, new Random(seeds.PoolSeed), new Random(seeds.IdSeed), taken, MagneticDeclination.EvaluationDateUtc);
        StampResult result = RouteStamp.Apply(aircraft, route, profile, context, RefreshScope());
        return new RefreshStamp(seeds.AircraftId, index, aircraft, result, ReasonFor(result));
    }

    // Why a refresh leaves the stamped aircraft unchanged: a skip, an Error: warning, or no change; null when it changes it.
    private static string? ReasonFor(StampResult result)
    {
        if (result.Skip == StampSkip.NoFreeCallsign)
        {
            return NoFreeCallsignText;
        }

        if (result.SkipReason is { } reason)
        {
            return $"Left unchanged: {reason.TrimEnd('.')}.";
        }

        if (result.Warnings.FirstOrDefault(w => w.StartsWith(ErrorPrefix, StringComparison.Ordinal)) is { } error)
        {
            return error;
        }

        return (result.Changes.Count == 0) ? NothingToChangeText : null;
    }

    private static ApplyRouteRefreshRow RowFor(RefreshStamp stamp)
    {
        ScenarioAircraft? before = stamp.Before;
        ScenarioAircraft? after = stamp.Result?.Aircraft ?? before;
        return new ApplyRouteRefreshRow(
            stamp.AircraftId,
            before?.AircraftId ?? stamp.AircraftId,
            after?.AircraftId ?? stamp.AircraftId,
            (before?.FlightPlan?.Route ?? "", after?.FlightPlan?.Route ?? ""),
            stamp.Reason
        )
        {
            Warnings = WarningsFor(stamp),
        };
    }

    // The row's warnings: its stamp's when the refresh changes the aircraft; none on a greyed row, whose reason says why not.
    private static IReadOnlyList<string> WarningsFor(RefreshStamp stamp) =>
        ((stamp.Reason is null) && (stamp.Result is { } result)) ? [.. result.Warnings] : [];

    private void ClearRefresh()
    {
        foreach (ApplyRouteRefreshRow row in RefreshRows)
        {
            row.PropertyChanged -= OnRefreshRowChanged;
        }

        RefreshRows.Clear();
        _refreshSeeds.Clear();
        RefreshStatus = null;
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void OnRefreshRowChanged(object? sender, PropertyChangedEventArgs e) => RefreshCommand.NotifyCanExecuteChanged();

    // The Aircraft tab's selection changed: the counts follow it; a refresh preview stays (Refresh re-finds each aircraft by id).
    private void OnSelectionCountChanged()
    {
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(RefreshModeText));
        OnPropertyChanged(nameof(RefreshHeading));
    }

    partial void OnIsRefreshModeChanged(bool value)
    {
        ClearPreview();
        ClearRefresh();
    }

    partial void OnRefreshCallsignsChanged(bool value) => ClearRefresh();

    partial void OnRefreshRoutesChanged(bool value) => ClearRefresh();

    // One aircraft of a refresh: its id, its index and aircraft as the document held them, its stamp, and why it is left unchanged.
    private sealed record RefreshStamp(string AircraftId, int Index, ScenarioAircraft? Before, StampResult? Result, string? Reason);
}

internal static partial class ApplyRouteViewModelRefreshLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh callsigns and routes: {Written} updated, {Unchanged} left unchanged")]
    internal static partial void RefreshCallsignsAndRoutesUpdatedLeft(this ILogger logger, int written, int unchanged);
}

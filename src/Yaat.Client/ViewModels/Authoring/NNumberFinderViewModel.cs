using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.Services.Registry;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What the N-number finder's registry store is doing, as the window shows it.</summary>
public enum NNumberFinderStatus
{
    /// <summary>The store is being opened.</summary>
    Loading,

    /// <summary>No store exists; the window offers the download.</summary>
    NeedsDownload,

    /// <summary>A store is open and the rows come from it.</summary>
    Ready,

    /// <summary>The store is being downloaded and built.</summary>
    Building,

    /// <summary>The last download or build failed; a store that existed stays in use.</summary>
    Failed,
}

/// <summary>What the N-number finder works on: the open copy, its edit path and the Aircraft tab's selection.</summary>
/// <param name="Session">The open copy.</param>
/// <param name="Apply">Writes one change to the copy as one undo step with its description.</param>
/// <param name="Selected">The selected aircraft as the document holds it, with its index; null with none selected.</param>
/// <param name="CallsignsExcept">Every callsign in the copy but the one at an index (-1 for none), ignoring case.</param>
/// <param name="SelectionSource">Raises a change of its Selected property, so the taken rows and Pick follow it; may be null.</param>
public sealed record NNumberFinderTarget(
    ScenarioEditSession Session,
    Action<string, Action<Scenario>> Apply,
    Func<(int Index, ScenarioAircraft Aircraft)?> Selected,
    Func<int, IReadOnlySet<string>> CallsignsExcept,
    INotifyPropertyChanged? SelectionSource
);

/// <summary>
/// The N-number finder over one open copy: the US-registered aircraft whose owner's ZIP code centroid is within a radius
/// of the copy's primary airport, from the registry store, which it downloads and builds only when asked, with progress and
/// cancel. Picking a row sets the selected aircraft's callsign and type as one undo step; a callsign another aircraft of the
/// copy already uses is greyed and refused. Every store read and build runs off the UI thread, and its result is posted
/// back. The radius, the row limit and the helicopter filter are kept in the preferences.
/// </summary>
public sealed partial class NNumberFinderViewModel : ObservableObject, IDisposable
{
    /// <summary>The undo description of a pick.</summary>
    public const string PickStep = "Set N-number";

    /// <summary>The text shown when no store has been downloaded.</summary>
    public const string NoStoreText = "The FAA aircraft registry has not been downloaded yet.";

    /// <summary>The data credits the window's footer shows.</summary>
    public const string AttributionText = "Aircraft registry data: FAA. ZIP code centroids: GeoNames (CC BY 4.0).";

    /// <summary>The text the window shows when the copy has no primary airport.</summary>
    public const string NoPrimaryAirportText = "The scenario has no primary airport. Set one on the General tab.";

    private const double BytesPerMegabyte = 1_048_576.0;

    private static readonly ILogger Log = AppLog.CreateLogger<NNumberFinderViewModel>();

    private readonly NNumberFinderTarget _target;
    private readonly NNumberStoreCache _cache;
    private readonly UserPreferences _preferences;
    private readonly Action<Action> _post;
    private readonly CancellationTokenSource _life = new();

    private CancellationTokenSource? _build;
    private LatLon? _airport;
    private string? _airportId;
    private bool _hasStore;
    private int _query;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDownload), nameof(ShowsStale), nameof(ShowsBuilding), nameof(ShowsFailure))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(CancelCommand))]
    private NNumberFinderStatus _status = NNumberFinderStatus.Loading;

    [ObservableProperty]
    private IReadOnlyList<NNumberFinderRow> _rows = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PickCommand))]
    private NNumberFinderRow? _selectedRow;

    [ObservableProperty]
    private int _radiusNm;

    [ObservableProperty]
    private int _maxRows;

    [ObservableProperty]
    private bool _excludeHelicopters;

    [ObservableProperty]
    private string _typeFilter = "";

    [ObservableProperty]
    private string _downloadText = "Download";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsStale))]
    private string? _staleText;

    [ObservableProperty]
    private string? _failureText;

    [ObservableProperty]
    private string _stageText = "";

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isProgressIndeterminate = true;

    [ObservableProperty]
    private string? _airportMessage;

    /// <summary>Creates the finder over the copy and opens the store, off the UI thread; nothing is downloaded until asked.</summary>
    /// <param name="target">The copy, its edit path and the Aircraft tab's selection.</param>
    /// <param name="cache">The registry store cache; the finder never disposes it.</param>
    /// <param name="preferences">Keeps the radius, the row limit and the helicopter filter.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public NNumberFinderViewModel(NNumberFinderTarget target, NNumberStoreCache cache, UserPreferences preferences, Action<Action> post)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _post = post ?? throw new ArgumentNullException(nameof(post));
        _radiusNm = preferences.NNumberFinderRadiusNm;
        _maxRows = preferences.NNumberFinderMaxRows;
        _excludeHelicopters = preferences.NNumberFinderExcludeHelicopters;
        ResolveAirport();
        if (target.SelectionSource is { } source)
        {
            source.PropertyChanged += OnSelectionSourceChanged;
        }

        Load();
    }

    /// <summary>Gets the latest store read, query, size request or build; a test runs the posted results until it ends.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Gets whether the window offers the download: no store exists and none is being built.</summary>
    public bool ShowsDownload => Status == NNumberFinderStatus.NeedsDownload;

    /// <summary>Gets whether the window shows the stale banner and Rebuild: an open store older than its maximum age.</summary>
    public bool ShowsStale => (Status == NNumberFinderStatus.Ready) && (StaleText is not null);

    /// <summary>Gets whether the finder is disposed: its window closed, and nothing it started lands any more.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Gets whether a download or build is running: the progress bar, the stage and Cancel.</summary>
    public bool ShowsBuilding => Status == NNumberFinderStatus.Building;

    /// <summary>Gets whether the last download or build failed: its message and Try again.</summary>
    public bool ShowsFailure => Status == NNumberFinderStatus.Failed;

    /// <summary>Re-reads the primary airport and the callsigns the copy uses, after an edit or an undo.</summary>
    public void Refresh()
    {
        string? before = _airportId;
        ResolveAirport();
        if (!string.Equals(before, _airportId, StringComparison.OrdinalIgnoreCase))
        {
            Query();
            return;
        }

        MarkTaken();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_target.SelectionSource is { } source)
        {
            source.PropertyChanged -= OnSelectionSourceChanged;
        }

        // A rebuild this window started is cancelled with it, as the shared rebuild follows its first caller's token.
        _life.Cancel();
        _build?.Dispose();
        _life.Dispose();
    }

    /// <summary>The download button's text: the download size in whole megabytes, or none when the servers do not say.</summary>
    /// <param name="bytes">The bytes a rebuild downloads, or null when unknown.</param>
    /// <returns>The button text.</returns>
    public static string DownloadLabel(long? bytes) =>
        bytes is { } size ? $"Download (about {Math.Round(size / BytesPerMegabyte, MidpointRounding.AwayFromZero):0} MB)" : "Download";

    /// <summary>The name of a build stage the window shows beside the progress bar.</summary>
    /// <param name="stage">The stage.</param>
    /// <returns>The stage name.</returns>
    public static string StageName(NNumberBuildStage stage) =>
        stage switch
        {
            NNumberBuildStage.DownloadingRegistry => "Downloading the FAA aircraft registry",
            NNumberBuildStage.DownloadingPostalCodes => "Downloading ZIP code centroids",
            _ => "Building the registry index",
        };

    partial void OnRadiusNmChanged(int value)
    {
        int clamped = Math.Clamp(value, UserPreferences.NNumberFinderMinRadiusNm, UserPreferences.NNumberFinderMaxRadiusNm);
        if (clamped != value)
        {
            RadiusNm = clamped;
            return;
        }

        _preferences.SetNNumberFinderRadiusNm(clamped);
        Query();
    }

    partial void OnMaxRowsChanged(int value)
    {
        int clamped = Math.Clamp(value, UserPreferences.NNumberFinderMinRows, UserPreferences.NNumberFinderMaxRowsLimit);
        if (clamped != value)
        {
            MaxRows = clamped;
            return;
        }

        _preferences.SetNNumberFinderMaxRows(clamped);
        Query();
    }

    partial void OnExcludeHelicoptersChanged(bool value)
    {
        _preferences.SetNNumberFinderExcludeHelicopters(value);
        Query();
    }

    partial void OnTypeFilterChanged(string value) => Query();

    private bool CanDownload() => Status is not (NNumberFinderStatus.Building or NNumberFinderStatus.Loading);

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private void Download()
    {
        _build?.Dispose();
        _build = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        CancellationToken ct = _build.Token;
        FailureText = null;
        StageText = StageName(NNumberBuildStage.DownloadingRegistry);
        ProgressPercent = 0;
        IsProgressIndeterminate = true;
        Status = NNumberFinderStatus.Building;
        var progress = new PostedProgress(this);
        Run(
            async _ =>
            {
                await _cache.RebuildAsync(progress, ct).ConfigureAwait(false);
                return _cache.GetState();
            },
            OnStoreOpened,
            OnBuildFailed
        );
    }

    /// <summary>A filed aircraft type with its type designator replaced.</summary>
    /// <param name="filed">The filed aircraft type.</param>
    /// <param name="type">The new type designator.</param>
    /// <returns>The filed type with the new designator.</returns>
    public static string WithType(string? filed, string type)
    {
        if (FlightPlanNormalization.SplitTypeAndSuffix(filed) is not { } parts)
        {
            return type;
        }

        // The weight indicator (H, J) belongs to the old type; no flight-plan helper derives one for a type, so it is dropped.
        string head = parts.Count is { } count ? $"{count.ToString(CultureInfo.InvariantCulture)}/{type}" : type;
        return parts.Suffix is { } suffix ? $"{head}/{suffix}" : head;
    }

    private bool CanCancel() => Status == NNumberFinderStatus.Building;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _build?.Cancel();

    private bool CanPick() => (SelectedRow is { IsTaken: false }) && (_target.Selected() is not null);

    [RelayCommand(CanExecute = nameof(CanPick))]
    private void Pick()
    {
        if ((SelectedRow is not { } row) || (_target.Selected() is not { } selected))
        {
            return;
        }

        // Re-checked at the click: another aircraft may have taken the callsign since the rows were marked.
        if (_target.CallsignsExcept(selected.Index).Contains(row.NNumber))
        {
            row.IsTaken = true;
            PickCommand.NotifyCanExecuteChanged();
            return;
        }

        int index = selected.Index;
        string callsign = row.NNumber;
        string type = row.Type;
        _target.Apply(
            PickStep,
            scenario =>
            {
                ScenarioAircraft aircraft = scenario.Aircraft[index];
                string oldCallsign = aircraft.AircraftId;
                aircraft.AircraftId = callsign;
                aircraft.AircraftType = type;
                if (aircraft.FlightPlan is { } plan)
                {
                    // Only the designator changes: the filed count, heavy indicator and equipment suffix stay.
                    plan.AircraftType = WithType(plan.AircraftType, type);
                }

                StripCallsignRename.Rename(scenario, oldCallsign, callsign);
            }
        );
    }

    private void Load()
    {
        Status = NNumberFinderStatus.Loading;
        Run(
            async ct =>
            {
                await _cache.OpenAsync(ct).ConfigureAwait(false);
                return _cache.GetState();
            },
            OnStoreOpened,
            OnOpenFailed
        );
    }

    private void OnStoreOpened(NNumberStoreState state)
    {
        _hasStore = true;
        StaleText =
            ((state.Status == NNumberStoreStatus.Stale) && (state.Age is { } age)) ? $"Registry data is {(int)age.TotalDays} days old." : null;
        Status = NNumberFinderStatus.Ready;
        Query();
    }

    private void OnOpenFailed(Exception ex)
    {
        if (ex is not FileNotFoundException)
        {
            LogFailure(ex, "open");
        }

        _hasStore = false;
        Rows = [];
        Status = NNumberFinderStatus.NeedsDownload;
        DownloadText = DownloadLabel(null);
        Run(ct => _cache.GetDownloadSizeAsync(ct), size => DownloadText = DownloadLabel(size), OnSizeFailed);
    }

    private void OnSizeFailed(Exception ex)
    {
        LogFailure(ex, "size request");
        DownloadText = DownloadLabel(null);
    }

    private void OnBuildFailed(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            Status = _hasStore ? NNumberFinderStatus.Ready : NNumberFinderStatus.NeedsDownload;
            AwaitOtherRebuild();
            return;
        }

        LogFailure(ex, "build");
        FailureText = $"Download failed: {ex.Message}";
        Status = NNumberFinderStatus.Failed;
    }

    // A cancel stops only this window's wait when another window started the rebuild, which runs on: this window waits for
    // it without starting one, and shows the store once it lands. A rebuild this window owned ends cancelled, quietly.
    private void AwaitOtherRebuild()
    {
        if (_cache.RunningRebuild is not { } running)
        {
            // The other window's rebuild may have landed before this cancel was handled: open its store if one is there.
            if (!_hasStore)
            {
                Run(
                    _ => Task.FromResult(_cache.GetState()),
                    state =>
                    {
                        if (state.Status != NNumberStoreStatus.Missing)
                        {
                            OnStoreOpened(state);
                        }
                    },
                    ex => LogFailure(ex, "state")
                );
            }

            return;
        }

        Run(
            async ct =>
            {
                await running.WaitAsync(ct).ConfigureAwait(false);
                return _cache.GetState();
            },
            OnStoreOpened,
            ex =>
            {
                if (ex is not OperationCanceledException)
                {
                    LogFailure(ex, "rebuild another window started");
                }
            }
        );
    }

    private void OnProgress(NNumberBuildProgress report)
    {
        if (_disposed || (Status != NNumberFinderStatus.Building))
        {
            return;
        }

        StageText = StageName(report.Stage);
        if (report.BytesTotal is { } total and > 0)
        {
            IsProgressIndeterminate = false;
            ProgressPercent = Math.Min(100, report.BytesDone * 100.0 / total);
        }
        else
        {
            IsProgressIndeterminate = true;
            ProgressPercent = 0;
        }
    }

    // The rows for the current airport and filters; a query that a later one overtook is dropped when it lands.
    private void Query()
    {
        int query = ++_query;
        if ((!_hasStore) || (_airport is not { } airport))
        {
            Rows = [];
            return;
        }

        (double radius, int maxRows, string? type, bool excludeHelicopters) = (RadiusNm, MaxRows, TypeFilter, ExcludeHelicopters);
        Run(
            async ct =>
            {
                NNumberStore store = await _cache.OpenAsync(ct).ConfigureAwait(false);
                return store.Near(airport, radius, maxRows, type, excludeHelicopters);
            },
            entries =>
            {
                if (query == _query)
                {
                    Rows = BuildRows(entries, airport);
                }
            },
            ex => LogFailure(ex, "query")
        );
    }

    private List<NNumberFinderRow> BuildRows(IReadOnlyList<NNumberEntry> entries, LatLon airport)
    {
        IReadOnlySet<string> taken = Taken();
        return [.. entries.Select(entry => new NNumberFinderRow(entry, GeoMath.DistanceNm(airport, entry.Centroid), taken.Contains(entry.NNumber)))];
    }

    private IReadOnlySet<string> Taken() => _target.CallsignsExcept(_target.Selected()?.Index ?? -1);

    private void MarkTaken()
    {
        IReadOnlySet<string> taken = Taken();
        foreach (NNumberFinderRow row in Rows)
        {
            row.IsTaken = taken.Contains(row.NNumber);
        }

        PickCommand.NotifyCanExecuteChanged();
    }

    private void ResolveAirport()
    {
        string? id = _target.Session.Document.Scenario.PrimaryAirportId?.Trim();
        _airportId = id;
        if (string.IsNullOrEmpty(id))
        {
            _airport = null;
            AirportMessage = NoPrimaryAirportText;
        }
        else if (NavigationDatabase.InstanceOrNull?.GetAirportPosition(id) is { } position)
        {
            _airport = new LatLon(position.Lat, position.Lon);
            AirportMessage = null;
        }
        else
        {
            _airport = null;
            AirportMessage = $"YAAT doesn't know where airport {id} is. Check the primary airport on the General tab.";
        }
    }

    private void OnSelectionSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ScenarioAircraftViewModel.Selected))
        {
            MarkTaken();
        }
    }

    // Runs the work off the UI thread and posts its result or its failure back; nothing lands once the finder is disposed.
    private void Run<T>(Func<CancellationToken, Task<T>> work, Action<T> apply, Action<Exception> fail)
    {
        if (_disposed)
        {
            return;
        }

        Pending = RunAsync(work, apply, fail, _life.Token);
    }

    private async Task RunAsync<T>(Func<CancellationToken, Task<T>> work, Action<T> apply, Action<Exception> fail, CancellationToken ct)
    {
        Action land;
        try
        {
            T value = await Task.Run(() => work(ct), ct).ConfigureAwait(false);
            land = () => apply(value);
        }
        catch (Exception ex)
        {
            land = () => fail(ex);
        }

        var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _post(() =>
        {
            try
            {
                if (!_disposed)
                {
                    land();
                }
            }
            finally
            {
                landed.TrySetResult();
            }
        });
        await landed.Task.ConfigureAwait(false);
    }

    private static void LogFailure(Exception ex, string what) => Log.NNumberFinderTheRegistryFailed(ex, what);

    /// <summary>Posts each build report to the UI thread; a report made after the finder is disposed is dropped.</summary>
    private sealed class PostedProgress(NNumberFinderViewModel finder) : IProgress<NNumberBuildProgress>
    {
        public void Report(NNumberBuildProgress value)
        {
            if (!finder._disposed)
            {
                finder._post(() => finder.OnProgress(value));
            }
        }
    }
}

/// <summary>One registered aircraft the N-number finder lists, and whether another aircraft of the copy uses its callsign.</summary>
public sealed partial class NNumberFinderRow : ObservableObject
{
    /// <summary>The tooltip of a row whose callsign another aircraft of the copy uses.</summary>
    public const string TakenToolTipText = "Already used in this scenario";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TakenToolTip), nameof(RowOpacity))]
    private bool _isTaken;

    /// <summary>Creates a row over a registry entry.</summary>
    /// <param name="entry">The registry entry.</param>
    /// <param name="distanceNm">The distance from the primary airport to the entry's ZIP code centroid, NM.</param>
    /// <param name="isTaken">Whether another aircraft of the copy uses its callsign.</param>
    public NNumberFinderRow(NNumberEntry entry, double distanceNm, bool isTaken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Entry = entry;
        DistanceNm = distanceNm;
        _isTaken = isTaken;
    }

    /// <summary>Gets the registry entry.</summary>
    public NNumberEntry Entry { get; }

    /// <summary>Gets the callsign, N and the registration.</summary>
    public string NNumber => Entry.NNumber;

    /// <summary>Gets the ICAO type designator.</summary>
    public string Type => Entry.IcaoType;

    /// <summary>Gets the registry make and model.</summary>
    public string MakeAndModel => $"{Entry.Manufacturer} {Entry.Model}".Trim();

    /// <summary>Gets where the owner is: city and state.</summary>
    public string RegisteredNear => (Entry.State.Length > 0) ? $"{Entry.City}, {Entry.State}" : Entry.City;

    /// <summary>Gets the distance from the primary airport, NM.</summary>
    public double DistanceNm { get; }

    /// <summary>Gets the distance as the window shows it, to a tenth of a mile.</summary>
    public string DistanceText => DistanceNm.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Gets the tooltip of a taken row; null for a free one.</summary>
    public string? TakenToolTip => IsTaken ? TakenToolTipText : null;

    /// <summary>Gets the row's opacity: greyed when taken.</summary>
    public double RowOpacity => IsTaken ? 0.45 : 1.0;
}

internal static partial class NNumberFinderViewModelLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "N-number finder: the registry {What} failed")]
    internal static partial void NNumberFinderTheRegistryFailed(this ILogger logger, Exception ex, string what);
}

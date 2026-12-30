using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Views;

/// <summary>
/// Dialog result: either a local file path (string) or an API scenario ID to fetch. A downloaded (mirrored) scenario
/// picked offline is a file path: its mirror file. Either way it carries the layout overrides the load applies.
/// </summary>
public sealed record ScenarioLoadResult(string? FilePath, string? ApiScenarioId, string? ApiScenarioName = null)
{
    /// <summary>The local airport layout override files the load applies, each with its airport; empty for none.</summary>
    public IReadOnlyList<LayoutOverrideFile> LayoutOverrides { get; init; } = [];
}

public sealed partial class LoadScenarioWindow : Window, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<LoadScenarioWindow>();

    private readonly UserPreferences _preferences;
    private readonly ArtccTabSources _sources;
    private readonly string _artccId;
    private readonly IFilePickerService _filePicker;

    // ARTCC tab state
    private readonly ComboBox _artccFacilityFilter;
    private readonly TextBlock _artccStatusText;
    private readonly TextBlock _artccGateText;
    private readonly ListBox _artccScenarioList;
    private readonly Button _downloadButton;
    private readonly CancellationTokenSource _closing = new();
    private bool _disposed;
    private List<ArtccScenarioItem> _allArtccItems = [];

    // True when the ARTCC tab lists the downloaded mirror (no connection, or the hub call failed).
    private bool _artccOffline;
    private bool _downloading;

    // True once a finished download has shown its summary: the status line and the notices then stay as the download
    // left them until the user starts another download.
    private bool _downloadSummaryShown;
    private bool _closed;

    // Local tab state
    private readonly TextBox _folderPathBox;
    private readonly ComboBox _facilityFilter;
    private readonly ComboBox _ratingFilter;
    private readonly TextBlock _localStatusText;
    private readonly ListBox _localScenarioList;
    private readonly ListBox _recentScenarioList;
    private readonly Button _removeRecentButton;
    private List<LocalScenarioItem> _allLocalItems = [];

    private readonly Button _loadButton;
    private readonly TabControl _sourceTabs;

    // Layout overrides section
    private readonly ObservableCollection<LayoutOverrideRow> _overrideRows = [];
    private readonly Button _loadFileButton;
    private readonly Button _clearOverridesButton;

    /// <summary>The layout override rows the section lists, in order.</summary>
    internal IReadOnlyList<LayoutOverrideRow> LayoutOverrideRows => _overrideRows;

    /// <summary>Completes once every listed override file has been checked (and its airport inferred). Tests await it.</summary>
    internal Task LayoutOverridesReady { get; private set; } = Task.CompletedTask;

    /// <summary>Completes once the recent-scenario file checks finish and the list is populated. Tests await it.</summary>
    internal Task RecentListReady { get; private set; } = Task.CompletedTask;

    /// <summary>Completes once the ARTCC tab's list (the hub's or the downloaded mirror) is shown. Tests await it.</summary>
    internal Task ArtccListReady { get; private set; } = Task.CompletedTask;

    /// <summary>Completes once the last "Download for offline use" run has ended and its summary is shown.</summary>
    internal Task DownloadDone { get; private set; } = Task.CompletedTask;

    // Parameterless ctor for the Avalonia designer / XamlLoader and for GuideCapture's offscreen render. It builds the
    // real picker rather than taking one, because a picker cannot be created before `this` exists.
    public LoadScenarioWindow()
        : this(new UserPreferences(), null, FilePickerFactory.Create) { }

    public LoadScenarioWindow(UserPreferences preferences, ServerConnection? connection, Func<TopLevel, IFilePickerService> filePickerFactory)
        : this(preferences, filePickerFactory, ArtccTabSources.For(connection)) { }

    // Tests give the ARTCC tab's sources (connection state, hub catalog, download) directly.
    internal LoadScenarioWindow(UserPreferences preferences, Func<TopLevel, IFilePickerService> filePickerFactory, ArtccTabSources sources)
    {
        _preferences = preferences;
        _sources = sources;
        _artccId = preferences.ArtccId;
        InitializeComponent();
        _filePicker = filePickerFactory(this);
        new WindowGeometryHelper(this, preferences, "LoadScenario", 600, 500).Restore();

        _sourceTabs = this.FindControl<TabControl>("SourceTabs")!;
        _loadButton = this.FindControl<Button>("LoadButton")!;

        // ARTCC tab controls
        _artccFacilityFilter = this.FindControl<ComboBox>("ArtccFacilityFilter")!;
        _artccStatusText = this.FindControl<TextBlock>("ArtccStatusText")!;
        _artccGateText = this.FindControl<TextBlock>("ArtccGateText")!;
        _artccScenarioList = this.FindControl<ListBox>("ArtccScenarioList")!;
        _downloadButton = this.FindControl<Button>("DownloadButton")!;

        // Local tab controls
        _folderPathBox = this.FindControl<TextBox>("FolderPathBox")!;
        _facilityFilter = this.FindControl<ComboBox>("FacilityFilter")!;
        _ratingFilter = this.FindControl<ComboBox>("RatingFilter")!;
        _localStatusText = this.FindControl<TextBlock>("LocalStatusText")!;
        _localScenarioList = this.FindControl<ListBox>("LocalScenarioList")!;
        _recentScenarioList = this.FindControl<ListBox>("RecentScenarioList")!;
        _removeRecentButton = this.FindControl<Button>("RemoveRecentButton")!;

        // Wire events
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => DialogPresenter.Close(this, null);
        this.FindControl<Button>("BrowseButton")!.Click += OnBrowseClick;
        _loadFileButton = this.FindControl<Button>("LoadFileButton")!;
        _loadFileButton.Click += OnLoadFileClick;
        _clearOverridesButton = this.FindControl<Button>("ClearLayoutOverridesButton")!;
        _clearOverridesButton.Click += (_, _) => ClearOverrides();
        this.FindControl<Button>("AddLayoutOverrideButton")!.Click += OnAddLayoutOverrideClick;
        this.FindControl<ItemsControl>("LayoutOverrideList")!.ItemsSource = _overrideRows;
        _removeRecentButton.Click += OnRemoveRecentClick;
        _loadButton.Click += OnLoadClick;

        _artccScenarioList.SelectionChanged += OnArtccSelectionChanged;
        _artccScenarioList.DoubleTapped += OnArtccDoubleTapped;
        _artccFacilityFilter.SelectionChanged += (_, _) => ApplyArtccFilter();

        _localScenarioList.SelectionChanged += OnLocalSelectionChanged;
        _localScenarioList.DoubleTapped += OnLocalDoubleTapped;
        _recentScenarioList.SelectionChanged += OnRecentSelectionChanged;
        _recentScenarioList.DoubleTapped += OnRecentDoubleTapped;
        _facilityFilter.SelectionChanged += (_, _) => ApplyLocalFilter();
        _ratingFilter.SelectionChanged += (_, _) => ApplyLocalFilter();

        _sourceTabs.SelectionChanged += OnTabChanged;
        _downloadButton.Click += (_, _) => StartDownload();
        _downloadButton.IsEnabled = !string.IsNullOrWhiteSpace(_artccId);
        Closed += (_, _) =>
        {
            _closed = true;
            Dispose();
        };

        RebuildRecentList();

        // Connected: the hub's list, which applies the rating gate. Otherwise the downloaded mirror of the ARTCC.
        if (string.IsNullOrWhiteSpace(_artccId))
        {
            _artccStatusText.Text = "ARTCC not set — create or join a room first.";
        }
        else if (!_sources.IsConnected())
        {
            ArtccListReady = LoadMirrorScenariosAsync();
        }
        else
        {
            ArtccListReady = LoadArtccScenariosAsync();
        }

        PreFillOverrides(preferences.LayoutOverrideFiles);

        // Pre-populate local folder if previously used
        string? lastFolder = preferences.LastScenarioFolder;
        if (lastFolder is not null && Directory.Exists(lastFolder))
        {
            ScanFolder(lastFolder);
        }
    }

    /// <summary>Cancels the window's loads; called when the window closes. Harmless when called again.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _closing.Cancel();
        _closing.Dispose();
    }

    private async Task LoadArtccScenariosAsync()
    {
        ShowListStatus("Loading…");
        ScenarioCatalogResponseDto response;
        try
        {
            response = await _sources.GetScenarios();
        }
        catch (Exception ex)
        {
            Log.FailedToFetchScenariosFromServer(ex, _artccId);

            await LoadMirrorScenariosAsync();
            return;
        }

        ScenarioSummaryDto[] visible = response.Visible;
        int hidden = response.HiddenByGateCount;

        if (visible.Length == 0 && hidden == 0)
        {
            ShowListStatus("No scenarios found.");
            return;
        }

        _allArtccItems = [.. visible.Select(s => new ArtccScenarioItem(s.Id, s.Name, ScenarioFacility.Of(s.Name), null))];

        _allArtccItems.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        RebuildArtccFilters();
        ApplyArtccFilter();

        if (hidden > 0)
        {
            string noun = hidden == 1 ? "scenario" : "scenarios";
            _artccGateText.Text = $"{hidden} {noun} hidden — requires a higher VATSIM rating.";
            _artccGateText.IsVisible = true;
        }
        else
        {
            _artccGateText.IsVisible = false;
        }
    }

    private void RebuildArtccFilters()
    {
        _suppressFilterEvents = true;
        var facilities = _allArtccItems.Select(i => i.Facility).Distinct().OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        _artccFacilityFilter.ItemsSource = facilities.Prepend("All").ToList();
        _artccFacilityFilter.SelectedIndex = 0;
        _suppressFilterEvents = false;
    }

    private void ApplyArtccFilter()
    {
        if (_suppressFilterEvents)
        {
            return;
        }

        string? facilitySel = _artccFacilityFilter.SelectedItem as string;
        var filtered = _allArtccItems.Where(i => facilitySel is null or "All" || i.Facility == facilitySel).ToList();

        _artccScenarioList.ItemsSource = filtered;
        _artccScenarioList.SelectedItem = null;
        UpdateLoadButton();

        ShowListStatus((_allArtccItems.Count > 0 && filtered.Count == 0) ? "No scenarios match the filter." : ArtccCountText());
    }

    // A running download, and the summary of a finished one, own the status line: a list load or a filter change leaves
    // it alone.
    private void ShowListStatus(string text)
    {
        if (!_downloading && !_downloadSummaryShown)
        {
            _artccStatusText.Text = text;
        }
    }

    private string ArtccCountText() =>
        (_artccOffline, _allArtccItems.Count) switch
        {
            (true, 0) => $"Offline: no downloaded scenarios for {_artccId}",
            (true, 1) => "Offline: 1 downloaded scenario",
            (true, int n) => $"Offline: {n} downloaded scenarios",
            (false, 0) => "No scenarios found.",
            (false, 1) => "1 scenario",
            (false, int n) => $"{n} scenarios",
        };

    // --- ARTCC tab, offline: the downloaded mirror ---

    // Lists the mirror of the preference ARTCC from the local store, read off the UI thread. A picked entry loads as a
    // file. Each unreadable store file is listed by name on the notice line.
    // A finished download's notices stay until another download starts, so the mirror's lines give way to them.
    private async Task LoadMirrorScenariosAsync()
    {
        List<string> notices = await ListMirrorAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (!_downloadSummaryShown)
            {
                ShowNotices(notices);
            }
        });
    }

    // Lists the mirror and returns its notices. Any failure is logged and shown on the status line; during a download,
    // which owns the status line, it is returned as a notice instead.
    private async Task<List<string>> ListMirrorAsync()
    {
        string artcc = _artccId;
        try
        {
            ShowListStatus("Loading downloaded scenarios…");
            (List<ArtccScenarioItem> items, List<string> notices) = await Task.Run(() => ReadMirror(artcc));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _artccOffline = true;
                _allArtccItems = [.. items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
                RebuildArtccFilters();
                ApplyArtccFilter();
            });
            return notices;
        }
        catch (Exception ex)
        {
            Log.ListingTheDownloadedScenariosOfFailed(ex, artcc);

            string text = "The downloaded scenarios could not be read: " + ex.Message;
            await Dispatcher.UIThread.InvokeAsync(() => ShowListStatus(text));
            return _downloading ? [text] : [];
        }
    }

    private static (List<ArtccScenarioItem> Items, List<string> Notices) ReadMirror(string artcc)
    {
        try
        {
            var store = new LocalScenarioStore();
            ArtccStoreListing listing = store.Load(artcc);
            List<ArtccScenarioItem> items =
            [
                .. listing
                    .Mirrors.Where(m => !m.Corrupt)
                    .Select(m => m.Mirror)
                    .Select(m => new ArtccScenarioItem(m.Id, m.Name, ScenarioFacility.Of(m.Name), store.GetMirrorPath(artcc, m.Id))),
            ];
            return (items, [.. listing.Problems.Select(p => $"{p.FileName}: {p.Reason}")]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Log.CouldNotReadTheDownloadedScenarios(ex, artcc);

            return ([], ["The downloaded scenarios could not be read: " + ex.Message]);
        }
    }

    private void ShowNotices(List<string> lines)
    {
        _artccGateText.Text = string.Join("\n", lines);
        _artccGateText.IsVisible = lines.Count > 0;
    }

    // --- ARTCC tab: Download for offline use ---

    private void StartDownload()
    {
        if (_downloading || _closed || string.IsNullOrWhiteSpace(_artccId))
        {
            return;
        }

        DownloadDone = DownloadAsync();
    }

    // Downloads every scenario of the preference ARTCC into the local store off the UI thread; one run at a time, the
    // button disabled until it ends, however it ends. Progress and the summary go to the status text; offline, the
    // mirror is listed again and its notices are shown before the download's failures and store problems, with a line
    // both name shown once.
    private async Task DownloadAsync()
    {
        string artcc = _artccId;
        CancellationToken ct = _closing.Token;
        _downloading = true;
        _downloadSummaryShown = false;
        _downloadButton.IsEnabled = false;
        _artccStatusText.Text = "Downloading…";
        var progress = new UiThreadProgress(p =>
        {
            if (_downloading)
            {
                _artccStatusText.Text = $"Downloading {p.Completed}/{p.Total}…";
            }
        });

        string status = "Download failed.";
        List<string> notices = [];
        try
        {
            (status, notices) = await Task.Run(() => RunDownloadAsync(_sources.Download, artcc, progress, ct));
            if (_artccOffline && !_closed)
            {
                notices = DedupeLines([.. await ListMirrorAsync(), .. notices]);
            }
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _downloading = false;
                _downloadButton.IsEnabled = true;
                _artccStatusText.Text = status;
                ShowNotices(notices);
                _downloadSummaryShown = true;
            });
        }
    }

    // Drops exact duplicate lines, keeping each line where it first appeared: the mirror's lines lead the download's.
    private static List<string> DedupeLines(List<string> lines)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        List<string> unique = [];
        foreach (string line in lines)
        {
            if (seen.Add(line))
            {
                unique.Add(line);
            }
        }

        return unique;
    }

    private static async Task<(string Status, List<string> Notices)> RunDownloadAsync(
        Func<string, IProgress<DownloadProgress>, CancellationToken, Task<DownloadReport>> download,
        string artcc,
        IProgress<DownloadProgress> progress,
        CancellationToken ct
    )
    {
        try
        {
            return Summarize(await download(artcc, progress, ct));
        }
        catch (OperationCanceledException)
        {
            return ("Download cancelled.", []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.DownloadingTheScenariosOfFailed(ex, artcc);

            return ("Download failed: " + ex.Message, []);
        }
        catch (Exception ex)
        {
            Log.DownloadingTheScenariosOfFailedUnexpectedly(ex, artcc);

            return ("Download failed: " + ex.Message, []);
        }
    }

    /// <summary>The status line and the notice lines for a finished download.</summary>
    internal static (string Status, List<string> Notices) Summarize(DownloadReport report)
    {
        if (report.Offline)
        {
            return ($"Download failed: {report.ListFailure}", []);
        }

        int updated = report.Updated.Count + report.ServerChanged.Count;
        string status = $"{report.Downloaded.Count} downloaded, {updated} updated, {report.Failed.Count} failed";
        return (
            status,
            [
                .. report.Failed.Select(f => $"{(string.IsNullOrEmpty(f.Name) ? f.Id : f.Name)}: {f.Reason}"),
                .. report.Problems.Select(p => $"{p.FileName}: {p.Reason}"),
            ]
        );
    }

    private static ScenarioLoadResult ArtccResult(ArtccScenarioItem item) =>
        item.MirrorPath is not null ? new ScenarioLoadResult(item.MirrorPath, null) : new ScenarioLoadResult(null, item.Id, item.Name);

    // Shows each progress report on the UI thread.
    private sealed class UiThreadProgress(Action<DownloadProgress> show) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => Dispatcher.UIThread.Post(() => show(value));
    }

    // --- Local tab ---

    private async void OnBrowseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        string? path = await _filePicker.OpenFolderAsync(new OpenFolderOptions("Select Scenario Folder"));
        if (path is not null)
        {
            ScanFolder(path);
        }
    }

    private void ScanFolder(string folder)
    {
        _folderPathBox.Text = folder;
        _preferences.SetLastScenarioFolder(folder);

        var items = new List<LocalScenarioItem>();
        foreach (string filePath in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string json = File.ReadAllText(filePath);
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                string? name = root.TryGetProperty("name", out JsonElement nameProp) ? nameProp.GetString() : null;
                name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(filePath) : name;

                string facility = ScenarioFacility.Of(name);
                string rating = ScenarioFacility.RatingOf(name);

                items.Add(new LocalScenarioItem(filePath, name, facility, rating));
            }
            catch (Exception ex)
            {
                Log.SkippedUnreadableScenarioFile(ex, filePath);
            }
        }

        items.Sort(
            (a, b) =>
            {
                int cmp = string.Compare(RatingSortKey(a.Rating), RatingSortKey(b.Rating), StringComparison.Ordinal);
                return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            }
        );
        _allLocalItems = items;

        RebuildLocalFilters();
        _localStatusText.Text = _allLocalItems.Count > 0 ? CountText.Of(_allLocalItems.Count, "scenario", "scenarios") : "No scenarios found.";
        ApplyLocalFilter();
    }

    private void RebuildLocalFilters() => InitFilters(_facilityFilter, _ratingFilter, _allLocalItems, i => i.Facility, i => i.Rating);

    private void ApplyLocalFilter() =>
        ApplyFilter(_facilityFilter, _ratingFilter, _localScenarioList, _localStatusText, _allLocalItems, i => i.Facility, i => i.Rating);

    // --- Recent scenarios ---

    private void RebuildRecentList() => RecentListReady = RebuildRecentListAsync();

    // File.Exists can block for tens of seconds on an unreachable network share, so the checks run off the UI
    // thread; the list is empty until they finish. A failed check leaves the list empty and logs, never throws.
    private async Task RebuildRecentListAsync()
    {
        List<RecentScenario> recents = [.. _preferences.RecentScenarios.Where(r => !r.IsApi)];
        List<RecentScenarioItem> items;
        try
        {
            items = await Task.Run(() => BuildRecentItems(recents));
        }
        catch (Exception ex)
        {
            Log.FailedToCheckRecentScenarioFiles(ex);
            items = [];
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _recentScenarioList.ItemsSource = items;
            _recentScenarioList.SelectedItem = null;
            UpdateRecentRemoveButton();
            UpdateLoadButton();
        });
    }

    private static List<RecentScenarioItem> BuildRecentItems(List<RecentScenario> recents) =>
        [
            .. recents.Select(r =>
            {
                bool missing = !File.Exists(r.FilePath);
                string displayName = missing ? $"{r.Name} (missing)" : r.Name;
                return new RecentScenarioItem(r.Key, displayName, r.FilePath, missing);
            }),
        ];

    private async void OnLoadFileClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (!OverridesValid)
        {
            return;
        }

        string? path = await _filePicker.OpenFileAsync(
            new OpenFileOptions("Load Scenario File", [new FilePickerFilter("Scenario files", ["*.json"])])
        );
        if (path is not null)
        {
            CloseWithLoad(new ScenarioLoadResult(path, null));
        }
    }

    private void OnRemoveRecentClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_recentScenarioList.SelectedItem is RecentScenarioItem item)
        {
            _preferences.RemoveRecentScenario(item.Key);
            RebuildRecentList();
        }
    }

    private void OnRecentSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_recentScenarioList.SelectedItem is RecentScenarioItem)
        {
            _localScenarioList.SelectedItem = null;
        }

        UpdateRecentRemoveButton();
        UpdateLoadButton();
    }

    private void OnRecentDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_recentScenarioList.SelectedItem is RecentScenarioItem { IsMissing: false } item)
        {
            CloseWithLoad(new ScenarioLoadResult(item.FilePath, null));
        }
    }

    private void UpdateRecentRemoveButton() => _removeRecentButton.IsEnabled = _recentScenarioList.SelectedItem is RecentScenarioItem;

    // --- Selection / load ---

    private bool IsArtccTabActive => _sourceTabs.SelectedIndex == 0;

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e) => UpdateLoadButton();

    private void OnArtccSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateLoadButton();

    private void OnLocalSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_localScenarioList.SelectedItem is LocalScenarioItem)
        {
            _recentScenarioList.SelectedItem = null;
        }

        UpdateLoadButton();
    }

    private void UpdateLoadButton()
    {
        bool picked = IsArtccTabActive
            ? _artccScenarioList.SelectedItem is ArtccScenarioItem
            : (_recentScenarioList.SelectedItem is RecentScenarioItem { IsMissing: false }) || (_localScenarioList.SelectedItem is LocalScenarioItem);
        _loadButton.IsEnabled = picked && OverridesValid;
    }

    // Every exit that loads closes here: not while an override row has a problem (the double-tap and Load File exits
    // bypass the disabled Load button), and with the section's overrides, which are remembered for the next load.
    private void CloseWithLoad(ScenarioLoadResult result)
    {
        if (!OverridesValid)
        {
            return;
        }

        List<LayoutOverrideFile> overrides = [.. _overrideRows.Select(r => new LayoutOverrideFile(r.NormalizedAirportId, r.FilePath))];
        _preferences.SetLayoutOverrideFiles(overrides);
        DialogPresenter.Close(this, result with { LayoutOverrides = overrides });
    }

    // --- Layout overrides ---

    private bool OverridesValid => _overrideRows.All(r => r.Problem is null);

    private void PreFillOverrides(IReadOnlyList<LayoutOverrideFile> remembered)
    {
        List<LayoutOverrideRow> rows = [.. remembered.Select(f => AddOverrideRow(f.FilePath, f.AirportId))];
        LayoutOverridesReady = CheckOverridesAsync(rows, inferAirport: false);
    }

    private async void OnAddLayoutOverrideClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        IReadOnlyList<string> paths = await _filePicker.OpenFilesAsync(
            new OpenFileOptions("Add Layout Override", [new FilePickerFilter("GeoJSON files", ["*.geojson", "*.json"])])
        );
        List<LayoutOverrideRow> rows = [.. paths.Select(p => AddOverrideRow(p, ""))];
        LayoutOverridesReady = Task.WhenAll(LayoutOverridesReady, CheckOverridesAsync(rows, inferAirport: true));
        await LayoutOverridesReady;
    }

    private LayoutOverrideRow AddOverrideRow(string filePath, string airportId)
    {
        var row = new LayoutOverrideRow(filePath, airportId, RemoveOverrideRow);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LayoutOverrideRow.AirportId))
            {
                RevalidateOverrides();
            }
        };
        _overrideRows.Add(row);
        RevalidateOverrides();
        return row;
    }

    private void RemoveOverrideRow(LayoutOverrideRow row)
    {
        _overrideRows.Remove(row);
        RevalidateOverrides();
    }

    private void ClearOverrides()
    {
        _overrideRows.Clear();
        RevalidateOverrides();
    }

    // Reads each file as an upload will (missing, unreadable, over the size cap) and, for a newly added one, infers its
    // airport from the file stem; the file is read again when the load uploads it.
    private async Task CheckOverridesAsync(List<LayoutOverrideRow> rows, bool inferAirport)
    {
        foreach (LayoutOverrideRow row in rows)
        {
            (string? geoJson, string? problem) = await LayoutOverrideFileReader.ReadAsync(row.FilePath);
            string? inferred = (inferAirport && (geoJson is not null)) ? await Task.Run(() => InferAirport(row.FilePath, geoJson)) : null;
            row.FileProblem = problem;
            if ((inferred is not null) && string.IsNullOrWhiteSpace(row.AirportId))
            {
                row.AirportId = inferred;
            }

            RevalidateOverrides();
        }
    }

    private static string? InferAirport(string path, string geoJson) =>
        AirportEditorAirportId.Infer(null, path, LayoutOverrideFileReader.Centre(geoJson));

    // A row's problem: its file's, else a missing airport, else an airport another row also names.
    private void RevalidateOverrides()
    {
        var perAirport = _overrideRows
            .Where(r => r.NormalizedAirportId.Length > 0)
            .GroupBy(r => r.NormalizedAirportId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (LayoutOverrideRow row in _overrideRows)
        {
            row.Problem = row.FileProblem ?? AirportProblem(row.NormalizedAirportId, perAirport);
        }

        _clearOverridesButton.IsEnabled = _overrideRows.Count > 0;
        _loadFileButton.IsEnabled = OverridesValid;
        UpdateLoadButton();
    }

    private static string? AirportProblem(string airportId, Dictionary<string, int> perAirport)
    {
        if (airportId.Length == 0)
        {
            return "Type the airport this map is of.";
        }

        return perAirport[airportId] > 1 ? $"Another override is also for {airportId}: remove one." : null;
    }

    private void OnArtccDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_artccScenarioList.SelectedItem is ArtccScenarioItem item)
        {
            CloseWithLoad(ArtccResult(item));
        }
    }

    private void OnLocalDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_localScenarioList.SelectedItem is LocalScenarioItem item)
        {
            CloseWithLoad(new ScenarioLoadResult(item.FilePath, null));
        }
    }

    private void OnLoadClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsArtccTabActive && _artccScenarioList.SelectedItem is ArtccScenarioItem artcc)
        {
            CloseWithLoad(ArtccResult(artcc));
        }
        else if (!IsArtccTabActive && _recentScenarioList.SelectedItem is RecentScenarioItem { IsMissing: false } recent)
        {
            CloseWithLoad(new ScenarioLoadResult(recent.FilePath, null));
        }
        else if (!IsArtccTabActive && _localScenarioList.SelectedItem is LocalScenarioItem local)
        {
            CloseWithLoad(new ScenarioLoadResult(local.FilePath, null));
        }
    }

    // --- Shared cross-filtering logic ---

    private bool _suppressFilterEvents;

    private void InitFilters<T>(ComboBox facilityBox, ComboBox ratingBox, List<T> allItems, Func<T, string> getFacility, Func<T, string> getRating)
    {
        _suppressFilterEvents = true;

        var facilities = allItems.Select(getFacility).Distinct().OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
        var ratings = allItems.Select(getRating).Distinct().OrderBy(RatingSortKey).ThenBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();

        facilityBox.ItemsSource = facilities.Prepend("All").ToList();
        facilityBox.SelectedIndex = 0;

        ratingBox.ItemsSource = ratings.Prepend("All").ToList();
        ratingBox.SelectedIndex = 0;

        _suppressFilterEvents = false;
    }

    private void ApplyFilter<T>(
        ComboBox facilityBox,
        ComboBox ratingBox,
        ListBox listBox,
        TextBlock statusText,
        List<T> allItems,
        Func<T, string> getFacility,
        Func<T, string> getRating
    )
    {
        if (_suppressFilterEvents)
        {
            return;
        }

        string? facilitySel = facilityBox.SelectedItem as string;
        string? ratingSel = ratingBox.SelectedItem as string;

        var filtered = allItems
            .Where(i => facilitySel is null or "All" || getFacility(i) == facilitySel)
            .Where(i => ratingSel is null or "All" || getRating(i) == ratingSel)
            .ToList();

        listBox.ItemsSource = filtered;
        listBox.SelectedItem = null;
        UpdateLoadButton();

        // Cross-filter: update the other dropdown's options based on items matching the current selection
        _suppressFilterEvents = true;

        var itemsMatchingFacility = allItems.Where(i => facilitySel is null or "All" || getFacility(i) == facilitySel).ToList();
        var availableRatings = itemsMatchingFacility
            .Select(getRating)
            .Distinct()
            .OrderBy(RatingSortKey)
            .ThenBy(r => r, StringComparer.OrdinalIgnoreCase)
            .ToList();
        UpdateDropdown(ratingBox, availableRatings, ratingSel);

        var itemsMatchingRating = allItems.Where(i => ratingSel is null or "All" || getRating(i) == ratingSel).ToList();
        var availableFacilities = itemsMatchingRating.Select(getFacility).Distinct().OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
        UpdateDropdown(facilityBox, availableFacilities, facilitySel);

        _suppressFilterEvents = false;

        if (allItems.Count > 0 && filtered.Count == 0)
        {
            statusText.Text = "No scenarios match the filter.";
        }
        else
        {
            statusText.Text = allItems.Count > 0 ? CountText.Of(allItems.Count, "scenario", "scenarios") : "No scenarios found.";
        }
    }

    private static void UpdateDropdown(ComboBox box, List<string> available, string? currentSelection)
    {
        var newItems = available.Prepend("All").ToList();
        box.ItemsSource = newItems;

        if (currentSelection is not null && newItems.Contains(currentSelection))
        {
            box.SelectedItem = currentSelection;
        }
        else
        {
            box.SelectedIndex = 0;
        }
    }

    private static string RatingSortKey(string rating)
    {
        char prefix = rating.Length > 0 ? rating[0] : 'Z';
        int order = prefix switch
        {
            'S' => 0,
            'C' => 1,
            _ => 2,
        };
        return $"{order}{rating}";
    }
}

/// <summary>An ARTCC-tab row: a hub scenario (loaded by id) or, offline, a downloaded one (loaded from its mirror file).</summary>
internal sealed record ArtccScenarioItem(string Id, string Name, string Facility, string? MirrorPath);

/// <summary>Where the ARTCC tab gets its data: whether the hub is connected, the hub's catalog, and the offline download.</summary>
/// <param name="IsConnected">Whether the hub connection is up now.</param>
/// <param name="GetScenarios">Reads the hub's scenario catalog for the room's ARTCC.</param>
/// <param name="Download">Downloads an ARTCC's scenarios into the local store.</param>
internal sealed record ArtccTabSources(
    Func<bool> IsConnected,
    Func<Task<ScenarioCatalogResponseDto>> GetScenarios,
    Func<string, IProgress<DownloadProgress>, CancellationToken, Task<DownloadReport>> Download
)
{
    /// <summary>The sources over a hub connection, or none, and the vNAS data-api.</summary>
    public static ArtccTabSources For(ServerConnection? connection) =>
        new(
            () => connection is { IsConnected: true },
            () =>
                connection is not null
                    ? connection.GetScenariosAsync()
                    : Task.FromException<ScenarioCatalogResponseDto>(new InvalidOperationException("No server connection.")),
            DownloadFromVnasAsync
        );

    private static async Task<DownloadReport> DownloadFromVnasAsync(string artcc, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        using var client = new VnasTrainingClient();
        return await new ScenarioDownloader(client, new LocalScenarioStore()).DownloadArtccAsync(artcc, progress, ct);
    }
}

internal sealed record LocalScenarioItem(string FilePath, string Name, string Facility, string Rating);

internal sealed record RecentScenarioItem(string Key, string DisplayName, string FilePath, bool IsMissing)
{
    /// <summary>Dim a missing entry so it reads as unavailable; loadable entries are fully opaque.</summary>
    public double Opacity => IsMissing ? 0.5 : 1.0;
}

/// <summary>
/// A row of the Load Scenario window's layout overrides section: an override file, the airport it is of (inferred from
/// the file stem, or typed), and the problem that keeps the load from using it, if any.
/// </summary>
internal sealed class LayoutOverrideRow : ObservableObject
{
    private string _airportId;
    private string? _problem;

    public LayoutOverrideRow(string filePath, string airportId, Action<LayoutOverrideRow> remove)
    {
        FilePath = filePath;
        _airportId = airportId;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public string FilePath { get; }

    public string FileName => Path.GetFileName(FilePath);

    /// <summary>The airport as shown and typed in the row.</summary>
    public string AirportId
    {
        get => _airportId;
        set => SetProperty(ref _airportId, value ?? "");
    }

    /// <summary>The airport as the load names it: the typed id, upper-cased, as an FAA code; empty when none is typed.</summary>
    public string NormalizedAirportId =>
        string.IsNullOrWhiteSpace(AirportId) ? "" : AirportLayoutDownloader.ToFaaCode(AirportId.Trim().ToUpperInvariant());

    /// <summary>Why the file cannot be uploaded (missing, unreadable, over the cap), or null; "checking" until it is read.</summary>
    public string? FileProblem { get; set; } = "Checking the file…";

    /// <summary>What keeps the load from using this row, shown under it; null when it is usable.</summary>
    public string? Problem
    {
        get => _problem;
        set => SetProperty(ref _problem, value);
    }

    public IRelayCommand RemoveCommand { get; }
}

internal static partial class LoadScenarioWindowLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch scenarios from server for {Artcc}; listing the downloaded ones")]
    internal static partial void FailedToFetchScenariosFromServer(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Listing the downloaded scenarios of {Artcc} failed")]
    internal static partial void ListingTheDownloadedScenariosOfFailed(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the downloaded scenarios of {Artcc}")]
    internal static partial void CouldNotReadTheDownloadedScenarios(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Downloading the scenarios of {Artcc} failed")]
    internal static partial void DownloadingTheScenariosOfFailed(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Downloading the scenarios of {Artcc} failed unexpectedly")]
    internal static partial void DownloadingTheScenariosOfFailedUnexpectedly(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped unreadable scenario file: {File}")]
    internal static partial void SkippedUnreadableScenarioFile(this ILogger logger, Exception ex, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to check recent scenario files for missing files.")]
    internal static partial void FailedToCheckRecentScenarioFiles(this ILogger logger, Exception ex);
}

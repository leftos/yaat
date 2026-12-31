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
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Scenarios;

namespace Yaat.Client.Views;

/// <summary>
/// Dialog result: either a local file path (string) or an API scenario ID to fetch. Either way it carries the layout
/// overrides the load applies.
/// </summary>
public sealed record ScenarioLoadResult(string? FilePath, string? ApiScenarioId, string? ApiScenarioName = null)
{
    /// <summary>The local airport layout override files the load applies, each with its airport; empty for none.</summary>
    public IReadOnlyList<LayoutOverrideFile> LayoutOverrides { get; init; } = [];
}

public sealed partial class LoadScenarioWindow : Window
{
    private static readonly ILogger Log = AppLog.CreateLogger<LoadScenarioWindow>();

    private readonly UserPreferences _preferences;
    private readonly ArtccTabSources _sources;
    private readonly IFilePickerService _filePicker;

    // ARTCC tab state
    private readonly ComboBox _artccFacilityFilter;
    private readonly TextBlock _artccStatusText;
    private readonly TextBlock _artccGateText;
    private readonly ListBox _artccScenarioList;
    private readonly ArtccSelection _artcc;
    private readonly Button _retryListButton;
    private List<ArtccScenarioItem> _allArtccItems = [];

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

    /// <summary>Completes once the ARTCC tab shows its list, or why it could not be read. Tests await it.</summary>
    internal Task ArtccListReady { get; private set; } = Task.CompletedTask;

    // Parameterless ctor for the Avalonia designer / XamlLoader and for GuideCapture's offscreen render. It builds the
    // real picker rather than taking one, because a picker cannot be created before `this` exists.
    public LoadScenarioWindow()
        : this(new UserPreferences(), FilePickerFactory.Create, ArtccTabSources.For(null, [])) { }

    internal LoadScenarioWindow(UserPreferences preferences, Func<TopLevel, IFilePickerService> filePickerFactory, ArtccTabSources sources)
    {
        _preferences = preferences;
        _sources = sources;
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
        _artcc = new ArtccSelection(this, sources.PermittedArtccs, preferences.LoadScenarioLastArtcc, preferences.ArtccId);
        _retryListButton = this.FindControl<Button>("RetryListButton")!;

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
        _artcc.Picked += OnArtccPicked;
        _retryListButton.Click += (_, _) => ArtccListReady = LoadArtccScenariosAsync();

        _localScenarioList.SelectionChanged += OnLocalSelectionChanged;
        _localScenarioList.DoubleTapped += OnLocalDoubleTapped;
        _recentScenarioList.SelectionChanged += OnRecentSelectionChanged;
        _recentScenarioList.DoubleTapped += OnRecentDoubleTapped;
        _facilityFilter.SelectionChanged += (_, _) => ApplyLocalFilter();
        _ratingFilter.SelectionChanged += (_, _) => ApplyLocalFilter();

        _sourceTabs.SelectionChanged += OnTabChanged;

        RebuildRecentList();
        ArtccListReady = LoadArtccScenariosAsync();

        PreFillOverrides(preferences.LayoutOverrideFiles);

        // Pre-populate local folder if previously used
        string? lastFolder = preferences.LastScenarioFolder;
        if (lastFolder is not null && Directory.Exists(lastFolder))
        {
            ScanFolder(lastFolder);
        }
    }

    private void OnArtccPicked()
    {
        _preferences.SetLoadScenarioLastArtcc(_artcc.ArtccId);
        ArtccListReady = LoadArtccScenariosAsync();
    }

    // Lists the scenarios of the picked ARTCC, which the server filters by the caller's rating.
    private async Task LoadArtccScenariosAsync()
    {
        int read = _artcc.BeginRead();
        string artcc = _artcc.ArtccId;
        ShowArtccList([], hidden: 0);
        _artccStatusText.Text = "Loading…";
        try
        {
            ScenarioCatalogResponseDto response = await _sources.GetScenarios(artcc);
            if (_artcc.IsLatest(read))
            {
                ShowArtccList(response.Visible, response.HiddenByGateCount);
            }
        }
        catch (Exception ex)
        {
            Log.FailedToFetchScenariosFromServer(ex, artcc);
            if (_artcc.IsLatest(read))
            {
                _artccStatusText.Text = "";
                ShowArtccNotice(FailureText.CouldNot("read the scenario list", ex));
                _retryListButton.IsVisible = true;
            }
        }
    }

    private void ShowArtccList(IEnumerable<ScenarioSummaryDto> visible, int hidden)
    {
        _retryListButton.IsVisible = false;
        _allArtccItems =
        [
            .. visible
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => new ArtccScenarioItem(s.Id, s.Name, ScenarioFacility.Of(s.Name))),
        ];
        RebuildArtccFilters();
        ApplyArtccFilter();
        ShowArtccNotice(hidden > 0 ? $"{CountText.Of(hidden, "scenario", "scenarios")} hidden — requires a higher VATSIM rating." : "");
    }

    private void ShowArtccNotice(string text)
    {
        _artccGateText.Text = text;
        _artccGateText.IsVisible = text.Length > 0;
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

        _artccStatusText.Text = _allArtccItems.Count switch
        {
            0 => "No scenarios found.",
            _ when filtered.Count == 0 => "No scenarios match the filter.",
            int n => CountText.Of(n, "scenario", "scenarios"),
        };
    }

    private static ScenarioLoadResult ArtccResult(ArtccScenarioItem item) => new(null, item.Id, item.Name);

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

/// <summary>An ARTCC-tab row: a scenario of the server's list, loaded by id.</summary>
internal sealed record ArtccScenarioItem(string Id, string Name, string Facility);

/// <summary>Where the ARTCC tab gets its data.</summary>
/// <param name="PermittedArtccs">The ARTCCs the server lets the person load scenarios of; empty when it has not said.</param>
/// <param name="GetScenarios">Reads the server's scenario list for one of them.</param>
internal sealed record ArtccTabSources(IReadOnlyList<string> PermittedArtccs, Func<string, Task<ScenarioCatalogResponseDto>> GetScenarios)
{
    /// <summary>The sources over a hub connection, or none.</summary>
    public static ArtccTabSources For(ServerConnection? connection, IReadOnlyList<string> permittedArtccs) =>
        new(
            permittedArtccs,
            artccId =>
                connection is { IsConnected: true }
                    ? connection.GetScenariosAsync(artccId)
                    : Task.FromException<ScenarioCatalogResponseDto>(new InvalidOperationException("there is no connection to a server"))
        );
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
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch scenarios from server for {Artcc}")]
    internal static partial void FailedToFetchScenariosFromServer(this ILogger logger, Exception ex, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped unreadable scenario file: {File}")]
    internal static partial void SkippedUnreadableScenarioFile(this ILogger logger, Exception ex, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to check recent scenario files for missing files.")]
    internal static partial void FailedToCheckRecentScenarioFiles(this ILogger logger, Exception ex);
}

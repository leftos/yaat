using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.Views;

/// <summary>
/// Dialog result: either a local file path (string) or an API weather ID to fetch.
/// </summary>
public sealed record WeatherLoadResult(string? FilePath, string? ApiWeatherId, string? ApiWeatherName = null);

public partial class LoadWeatherWindow : Window
{
    private static readonly ILogger Log = AppLog.CreateLogger<LoadWeatherWindow>();

    private readonly UserPreferences _preferences;
    private readonly string _artccId;
    private readonly IFilePickerService _filePicker;

    // ARTCC tab state
    private readonly TextBlock _artccStatusText;
    private readonly ListBox _artccWeatherList;
    private List<ArtccWeatherItem> _allArtccItems = [];

    // Local tab state
    private readonly TextBox _folderPathBox;
    private readonly TextBlock _localStatusText;
    private readonly ListBox _localWeatherList;
    private List<LocalWeatherItem> _allLocalItems = [];

    private readonly Button _loadButton;
    private readonly TabControl _sourceTabs;

    public LoadWeatherWindow()
        : this(new UserPreferences()) { }

    private LoadWeatherWindow(UserPreferences preferences)
        : this(preferences, preferences.ArtccId) { }

    /// <summary>The window listing the weather of <paramref name="artccId"/>, the ARTCC in effect in the room.</summary>
    public LoadWeatherWindow(UserPreferences preferences, string artccId)
    {
        _preferences = preferences;
        _artccId = artccId;
        InitializeComponent();
        _filePicker = FilePickerFactory.Create(this);
        new WindowGeometryHelper(this, preferences, "LoadWeather", 550, 450).Restore();

        _sourceTabs = this.FindControl<TabControl>("SourceTabs")!;
        _loadButton = this.FindControl<Button>("LoadButton")!;

        // ARTCC tab controls
        _artccStatusText = this.FindControl<TextBlock>("ArtccStatusText")!;
        _artccWeatherList = this.FindControl<ListBox>("ArtccWeatherList")!;

        // Local tab controls
        _folderPathBox = this.FindControl<TextBox>("FolderPathBox")!;
        _localStatusText = this.FindControl<TextBlock>("LocalStatusText")!;
        _localWeatherList = this.FindControl<ListBox>("LocalWeatherList")!;

        // Wire events
        this.FindControl<Button>("CancelButton")!.Click += (_, _) => DialogPresenter.Close(this, null);
        this.FindControl<Button>("BrowseButton")!.Click += OnBrowseClick;
        _loadButton.Click += OnLoadClick;

        _artccWeatherList.SelectionChanged += OnArtccSelectionChanged;
        _artccWeatherList.DoubleTapped += OnArtccDoubleTapped;

        _localWeatherList.SelectionChanged += OnLocalSelectionChanged;
        _localWeatherList.DoubleTapped += OnLocalDoubleTapped;

        _sourceTabs.SelectionChanged += OnTabChanged;

        if (!string.IsNullOrWhiteSpace(_artccId))
        {
            _ = LoadArtccWeatherAsync();
        }
        else
        {
            _artccStatusText.Text = "ARTCC not set — create or join a room first.";
        }

        string? lastFolder = preferences.LastWeatherFolder;
        if (lastFolder is not null && Directory.Exists(lastFolder))
        {
            ScanFolder(lastFolder);
        }
    }

    private async Task LoadArtccWeatherAsync()
    {
        _artccStatusText.Text = "Loading…";
        List<WeatherProfileDto> profiles = await TrainingDataService.GetWeatherProfilesAsync(_artccId);

        if (profiles.Count == 0)
        {
            _artccStatusText.Text = "No weather profiles found.";
            return;
        }

        _allArtccItems =
        [
            .. profiles.Select(p => new ArtccWeatherItem(p.Id, p.Name, p.WindLayers.Count)).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
        ];

        _artccWeatherList.ItemsSource = _allArtccItems;
        _artccStatusText.Text = CountText.Of(_allArtccItems.Count, "weather profile", "weather profiles");
    }

    // --- Local tab ---

    private async void OnBrowseClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        string? path = await _filePicker.OpenFolderAsync(new OpenFolderOptions("Select Weather Folder"));
        if (path is not null)
        {
            ScanFolder(path);
        }
    }

    private void ScanFolder(string folder)
    {
        _folderPathBox.Text = folder;
        _preferences.SetLastWeatherFolder(folder);

        var items = new List<LocalWeatherItem>();
        foreach (string filePath in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string json = File.ReadAllText(filePath);
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                bool isV2 = root.TryGetProperty("periods", out JsonElement periodsProp) && periodsProp.ValueKind == JsonValueKind.Array;
                bool isV1 = root.TryGetProperty("windLayers", out JsonElement layersProp) && layersProp.ValueKind == JsonValueKind.Array;

                if (!isV1 && !isV2)
                {
                    continue;
                }

                string? name = root.TryGetProperty("name", out JsonElement nameProp) ? nameProp.GetString() : null;
                name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(filePath) : name;

                int layerCount = isV2 ? periodsProp.GetArrayLength() : layersProp.GetArrayLength();
                string suffix = isV2 ? "periods" : "layers";
                items.Add(new LocalWeatherItem(filePath, name, layerCount, suffix));
            }
            catch (Exception ex)
            {
                Log.SkippedUnreadableWeatherFile(ex, filePath);
            }
        }

        items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        _allLocalItems = items;

        _localWeatherList.ItemsSource = _allLocalItems;
        _localWeatherList.SelectedItem = null;
        UpdateLoadButton();

        _localStatusText.Text =
            _allLocalItems.Count > 0 ? CountText.Of(_allLocalItems.Count, "weather profile", "weather profiles") : "No weather profiles found.";
    }

    // --- Selection / load ---

    private bool IsArtccTabActive => _sourceTabs.SelectedIndex == 0;

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e) => UpdateLoadButton();

    private void OnArtccSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateLoadButton();

    private void OnLocalSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateLoadButton();

    private void UpdateLoadButton()
    {
        _loadButton.IsEnabled = IsArtccTabActive
            ? _artccWeatherList.SelectedItem is ArtccWeatherItem
            : _localWeatherList.SelectedItem is LocalWeatherItem;
    }

    private void OnArtccDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_artccWeatherList.SelectedItem is ArtccWeatherItem item)
        {
            DialogPresenter.Close(this, new WeatherLoadResult(null, item.Id, item.Name));
        }
    }

    private void OnLocalDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_localWeatherList.SelectedItem is LocalWeatherItem item)
        {
            DialogPresenter.Close(this, new WeatherLoadResult(item.FilePath, null));
        }
    }

    private void OnLoadClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsArtccTabActive && _artccWeatherList.SelectedItem is ArtccWeatherItem artcc)
        {
            DialogPresenter.Close(this, new WeatherLoadResult(null, artcc.Id, artcc.Name));
        }
        else if (!IsArtccTabActive && _localWeatherList.SelectedItem is LocalWeatherItem local)
        {
            DialogPresenter.Close(this, new WeatherLoadResult(local.FilePath, null));
        }
    }
}

internal sealed record ArtccWeatherItem(string Id, string Name, int LayerCount)
{
    public string LayerCountText => LayerCount == 1 ? "(1 layer)" : $"({LayerCount} layers)";
}

internal sealed record LocalWeatherItem(string FilePath, string Name, int Count, string Suffix)
{
    public string LayerCountText => Count == 1 ? $"(1 {Suffix.TrimEnd('s')})" : $"({Count} {Suffix})";
}

internal static partial class LoadWeatherWindowLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped unreadable weather file: {File}")]
    internal static partial void SkippedUnreadableWeatherFile(this ILogger logger, Exception ex, string file);
}

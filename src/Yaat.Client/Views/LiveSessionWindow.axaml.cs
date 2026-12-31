using Avalonia.Controls;
using Avalonia.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.Views;

/// <summary>
/// Picker for a live-traffic session: the ARTCC when the person may work several, its facility tree on the left, the
/// selected facility's positions on the right, the ground-view airport (defaulted from the position's facility) and the
/// altitude ceiling below. Returns a <see cref="LiveSessionChoice"/> or null; the last choice is pre-selected.
/// </summary>
public partial class LiveSessionWindow : Window
{
    private static readonly ILogger Log = AppLog.CreateLogger<LiveSessionWindow>();

    private readonly UserPreferences _preferences;
    private readonly LiveSessionSources _sources;
    private readonly ArtccSelection _artcc;
    private readonly TreeView _facilityTree;
    private readonly ListBox _positionList;
    private readonly ComboBox _airportBox;
    private readonly NumericUpDown _ceilingBox;
    private readonly LiveTrafficFilterEditor _filterEditor;
    private readonly TextBox _startAtBox;
    private readonly TextBlock _startAtHint;
    private readonly Button _startButton;
    private FacilityTreeDto? _root;

    public LiveSessionWindow()
        : this(new UserPreferences(), LiveSessionSources.For(null, [])) { }

    internal LiveSessionWindow(UserPreferences preferences, LiveSessionSources sources)
    {
        _preferences = preferences;
        _sources = sources;
        InitializeComponent();
        new WindowGeometryHelper(this, preferences, "LiveSession", 620, 520).Restore();

        _artcc = new ArtccSelection(this, sources.PermittedArtccs, preferences.LastLiveSession?.ArtccId, preferences.ArtccId);
        _artcc.Picked += () => TreeReady = LoadTreeAsync();
        _facilityTree = this.FindControl<TreeView>("FacilityTree")!;
        _positionList = this.FindControl<ListBox>("PositionList")!;
        _airportBox = this.FindControl<ComboBox>("AirportBox")!;
        _ceilingBox = this.FindControl<NumericUpDown>("CeilingBox")!;
        _filterEditor = this.FindControl<LiveTrafficFilterEditor>("FilterEditor")!;
        _startAtBox = this.FindControl<TextBox>("StartAtBox")!;
        _startAtHint = this.FindControl<TextBlock>("StartAtHint")!;
        _startButton = this.FindControl<Button>("StartButton")!;
        _startAtBox.TextChanged += (_, _) => UpdateStartEnabled();
        _filterEditor.Changed += (_, _) => UpdateStartEnabled();

        this.FindControl<Button>("CancelButton")!.Click += (_, _) => DialogPresenter.Close(this, null);
        _startButton.Click += (_, _) => Finish();
        _facilityTree.SelectionChanged += (_, _) => OnFacilitySelected();
        _positionList.SelectionChanged += (_, _) => OnPositionSelected();
        _positionList.DoubleTapped += (_, _) => Finish();
        _airportBox.SelectionChanged += (_, _) => UpdateStartEnabled();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                DialogPresenter.Close(this, null);
            }
        };

        _ceilingBox.Value = preferences.LastLiveSession?.CeilingFt ?? 0;
        _filterEditor.SetFilterText(preferences.LastLiveSession?.Filter);
        TreeReady = LoadTreeAsync();
    }

    /// <summary>Completes once the tree shows the ARTCC's facilities, or why it cannot. Tests await it.</summary>
    internal Task TreeReady { get; private set; }

    // Reads the picked ARTCC's tree. The one shown goes first, so no position of an ARTCC the user has left can be started.
    private async Task LoadTreeAsync()
    {
        int read = _artcc.BeginRead();
        string artccId = _artcc.ArtccId;
        _root = null;
        if (_sources.GetFacilityTree is null || string.IsNullOrWhiteSpace(artccId))
        {
            ShowNote("Not connected.");
            return;
        }

        ShowNote("Loading…");
        FacilityTreeDto? root = null;
        try
        {
            root = await _sources.GetFacilityTree(artccId);
        }
        catch (Exception ex)
        {
            Log.FailedToFetchTheFacilityTree(ex, artccId);
        }

        if (!_artcc.IsLatest(read))
        {
            return;
        }

        if (root is null)
        {
            ShowNote($"No facility data for {artccId}.");
            return;
        }

        _root = root;
        TreeViewItem rootItem = BuildItem(root);
        _facilityTree.ItemsSource = new[] { rootItem };
        rootItem.IsExpanded = true;
        PreselectLastChoice(rootItem);
    }

    // Shows a line in place of the tree, with nothing left to start.
    private void ShowNote(string text)
    {
        _facilityTree.SelectedItem = null;
        _facilityTree.ItemsSource = new[]
        {
            new TreeViewItem { Header = text, IsEnabled = false },
        };
        OnFacilitySelected();
    }

    private static TreeViewItem BuildItem(FacilityTreeDto facility)
    {
        var item = new TreeViewItem { Header = $"{facility.Id} — {facility.Name}", Tag = facility };
        foreach (FacilityTreeDto child in facility.Children)
        {
            item.Items.Add(BuildItem(child));
        }

        return item;
    }

    private void PreselectLastChoice(TreeViewItem rootItem)
    {
        LiveSessionChoice? last = _preferences.LastLiveSession;
        if (last is null || _root is null)
        {
            _facilityTree.SelectedItem = rootItem;
            return;
        }

        FacilityTreeDto? facility = LiveSessionAirportDefaults.FindFacilityOfPosition(_root, last.PositionId);
        if (facility is null || FindItem(rootItem, facility) is not { } item)
        {
            _facilityTree.SelectedItem = rootItem;
            return;
        }

        ExpandTo(rootItem, item);
        _facilityTree.SelectedItem = item;
        _positionList.SelectedItem = _positionList.Items.OfType<PositionEntry>().FirstOrDefault(p => p.Position.Id == last.PositionId);
        if (_airportBox.Items.Contains(last.AirportId))
        {
            _airportBox.SelectedItem = last.AirportId;
        }
    }

    private static TreeViewItem? FindItem(TreeViewItem item, FacilityTreeDto facility)
    {
        if (ReferenceEquals(item.Tag, facility))
        {
            return item;
        }

        foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
        {
            if (FindItem(child, facility) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool ExpandTo(TreeViewItem item, TreeViewItem target)
    {
        if (ReferenceEquals(item, target))
        {
            return true;
        }

        foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
        {
            if (ExpandTo(child, target))
            {
                item.IsExpanded = true;
                return true;
            }
        }

        return false;
    }

    private void OnFacilitySelected()
    {
        var facility = (_facilityTree.SelectedItem as TreeViewItem)?.Tag as FacilityTreeDto;
        _positionList.ItemsSource = facility
            ?.Positions.OrderByDescending(p => p.Starred)
            .ThenBy(p => p.Callsign)
            .Select(p => new PositionEntry(p))
            .ToList();
        _positionList.SelectedItem = null;
        _airportBox.ItemsSource = null;
        UpdateStartEnabled();
    }

    private void OnPositionSelected()
    {
        if (_root is null || _positionList.SelectedItem is not PositionEntry entry)
        {
            _airportBox.ItemsSource = null;
            UpdateStartEnabled();
            return;
        }

        LiveSessionAirportDefaults.Choice choice = LiveSessionAirportDefaults.Resolve(_root, entry.Position.Id);
        _airportBox.ItemsSource = choice.Airports;
        _airportBox.SelectedItem = choice.Default;
        UpdateStartEnabled();
    }

    private void UpdateStartEnabled()
    {
        DateTimeOffset? startAt = ParseStartAt(_startAtBox.Text, DateTimeOffset.UtcNow, out string? error);
        _startAtHint.Text = error ?? (startAt is { } t ? $"= {t:yyyy-MM-dd HH:mm}Z" : "");
        bool filterOk = _filterEditor.TryGetFilterText(out _, out _);
        bool picked = (_positionList.SelectedItem is PositionEntry) && (_airportBox.SelectedItem is string);
        _startButton.IsEnabled = picked && (error is null) && filterOk;
        ToolTip.SetTip(_startButton, picked ? null : "Pick a position and a primary airport first.");
    }

    /// <summary>
    /// "HH:mm" (or "HH:mm:ss") as the most recent such UTC instant not after now — yesterday's when the time of day has not
    /// come yet today. Blank means now (null); anything else is an error.
    /// </summary>
    public static DateTimeOffset? ParseStartAt(string? text, DateTimeOffset now, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (
            !TimeSpan.TryParseExact(
                text.Trim(),
                [@"h\:mm", @"hh\:mm", @"h\:mm\:ss", @"hh\:mm\:ss"],
                System.Globalization.CultureInfo.InvariantCulture,
                out TimeSpan timeOfDay
            )
        )
        {
            error = "Use HH:mm (UTC)";
            return null;
        }

        DateTimeOffset candidate = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero) + timeOfDay;
        if (candidate > now)
        {
            candidate = candidate.AddDays(-1);
        }

        return candidate;
    }

    private void Finish()
    {
        if (_positionList.SelectedItem is not PositionEntry entry || _airportBox.SelectedItem is not string airport)
        {
            return;
        }

        if (!_filterEditor.TryGetFilterText(out string? filter, out _))
        {
            return;
        }

        DialogPresenter.Close(
            this,
            new LiveSessionChoice
            {
                ArtccId = _artcc.ArtccId,
                PositionId = entry.Position.Id,
                PositionLabel = entry.Position.Callsign,
                AirportId = airport,
                CeilingFt = (int)(_ceilingBox.Value ?? 0),
                Filter = filter,
                StartUtc = ParseStartAt(_startAtBox.Text, DateTimeOffset.UtcNow, out _),
            }
        );
    }

    private sealed record PositionEntry(PositionSummaryDto Position)
    {
        public override string ToString() => $"{(Position.Starred ? "★ " : "")}{Position.Callsign} — {Position.Name}";
    }
}

/// <summary>Where the live-session picker gets its data.</summary>
/// <param name="PermittedArtccs">The ARTCCs the server lets the person start a session for; empty when it has not said.</param>
/// <param name="GetFacilityTree">Reads one ARTCC's facilities and positions; null with no server.</param>
internal sealed record LiveSessionSources(IReadOnlyList<string> PermittedArtccs, Func<string, Task<FacilityTreeDto?>>? GetFacilityTree)
{
    /// <summary>The sources over a hub connection, or none.</summary>
    public static LiveSessionSources For(ServerConnection? connection, IReadOnlyList<string> permittedArtccs) =>
        new(permittedArtccs, connection is null ? null : connection.GetArtccFacilityTreeAsync);
}

internal static partial class LiveSessionWindowLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch the facility tree for {Artcc}")]
    internal static partial void FailedToFetchTheFacilityTree(this ILogger logger, Exception ex, string artcc);
}

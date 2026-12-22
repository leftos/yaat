using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Scope's video-map search: the popup the STARS DCB's MAP LIST tile and the classic MAPS tray's SEARCH open, one
/// checkbox list of every map with a search box over it. The rows list the maps that are on first, then the rest, each part
/// favourites first, then by STARS id; they are ordered when the popup opens and when the search changes, so a map turned on
/// or off while it is open keeps its row.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>Whether the map search popup is open; it opens only through <see cref="OpenMapSearch"/>.</summary>
    [ObservableProperty]
    private bool _isMapSearchOpen;

    /// <summary>
    /// The search box's text: empty lists every map, otherwise a map is listed when its <c>{StarsId} {ShortName}</c> label
    /// or its full name contains the text, ignoring case.
    /// </summary>
    [ObservableProperty]
    private string _mapSearchText = "";

    /// <summary>What the last Enter could not do, as <c>No map 9999</c>; null once the text changes.</summary>
    [ObservableProperty]
    private string? _mapSearchError;

    /// <summary>The rows the popup lists, in their order.</summary>
    [ObservableProperty]
    private IReadOnlyList<ScopeMapSearchRow> _mapSearchRows = [];

    /// <summary>How many maps the rows list of all the Scope's maps, as <c>6 of 14 maps</c>.</summary>
    [ObservableProperty]
    private string _mapSearchCount = "";

    /// <summary>The answer of a STARS map command while the Scope shows an ERAM GeoMap (<see cref="ShowsEramGeoMap"/>).</summary>
    internal const string EramGeoMapRefusal = "ERAM shows GeoMaps: use MR";

    /// <summary>
    /// Whether the Scope draws an ERAM GeoMap rather than its STARS maps: the ERAM profile with a current GeoMap. The STARS
    /// map commands (<c>.scope map</c>, the map search's Enter, the MAPS entry) then refuse with <see cref="EramGeoMapRefusal"/>.
    /// </summary>
    internal bool ShowsEramGeoMap => (ProfileKind == ScopeProfileKind.Eram) && (CurrentEramGeoMap is not null);

    /// <summary>Whether the Scope has any map to search: with no catalogue loaded the popup does not open.</summary>
    public bool HasMapCatalogue => MapToggles.Count > 0;

    /// <summary>
    /// Turns the map with STARS id <paramref name="starsId"/> on when it is off and off when it is on, and redraws.
    /// </summary>
    /// <returns>False when the Scope has no map with that id.</returns>
    public bool ToggleMapByStarsId(int starsId) =>
        (MapToggles.FirstOrDefault(t => t.StarsId == starsId) is { } toggle) && SetMapOn(starsId, !toggle.IsOn);

    /// <summary>Opens the popup with an empty search box and the rows ordered afresh; with no catalogue it stays closed.</summary>
    public void OpenMapSearch()
    {
        if (!HasMapCatalogue)
        {
            return;
        }

        MapSearchText = "";
        MapSearchError = null;
        RefreshMapSearchRows();
        IsMapSearchOpen = true;
    }

    /// <summary>
    /// Acts on Enter in the search box: a whole number toggles that map (<see cref="ToggleMapByStarsId"/>) and clears the box,
    /// or, when no map has that id, leaves the box and sets <see cref="MapSearchError"/>; any other text does nothing. While
    /// the Scope shows an ERAM GeoMap, every Enter sets <see cref="MapSearchError"/> to <see cref="EramGeoMapRefusal"/> instead.
    /// </summary>
    public void SubmitMapSearch()
    {
        if (ShowsEramGeoMap)
        {
            MapSearchError = EramGeoMapRefusal;
            return;
        }

        string text = MapSearchText.Trim();
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int starsId))
        {
            return;
        }

        if (ToggleMapByStarsId(starsId))
        {
            MapSearchText = "";
        }
        else
        {
            MapSearchError = $"No map {starsId.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>A row's checkbox click: turns its map on or off through <c>.scope map</c>, as the MAPS tray's toggles do.</summary>
    public void ToggleMapRow(ScopeMapToggle toggle) => RunCommand(ScopeToolbarButtons.MapCommand(toggle.StarsId, !toggle.IsOn));

    /// <summary>The press of the MAPS tray's SEARCH or the DCB's MAP LIST: closes the tray and opens the popup. False for any other button.</summary>
    private bool TryPressMapSearch(ScopeButton button)
    {
        if (button.Id != ScopeButtonId.MapSearch)
        {
            return false;
        }

        OpenMenu = null;
        OpenMapSearch();
        return true;
    }

    partial void OnMapSearchTextChanged(string value)
    {
        MapSearchError = null;
        RefreshMapSearchRows();
    }

    partial void OnIsMapSearchOpenChanged(bool value)
    {
        // A catalogue reseeded while the popup is open replaces every toggle, so the rows follow it.
        if (value)
        {
            MapToggles.CollectionChanged += OnMapTogglesReseeded;
        }
        else
        {
            MapToggles.CollectionChanged -= OnMapTogglesReseeded;
        }
    }

    /// <summary>Follows a reseeded catalogue while the popup is open: the rows follow it, and a catalogue left empty closes the popup.</summary>
    private void OnMapTogglesReseeded(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (HasMapCatalogue)
        {
            RefreshMapSearchRows();
        }
        else
        {
            IsMapSearchOpen = false;
        }
    }

    /// <summary>Lists the maps the search matches: the ones that are on first, then the rest, each part favourites first, then by STARS id.</summary>
    private void RefreshMapSearchRows()
    {
        string filter = MapSearchText.Trim();
        HashSet<string> favourites = FavouriteMapIds();
        MapSearchRows =
        [
            .. MapToggles
                .Where(t => MatchesMapSearch(t, filter))
                .OrderBy(t => t.IsOn ? 0 : 1)
                .ThenBy(t => favourites.Contains(t.MapId) ? 0 : 1)
                .ThenBy(t => t.StarsId)
                .Select(t => new ScopeMapSearchRow(t, favourites.Contains(t.MapId))),
        ];
        string shown = MapSearchRows.Count.ToString(CultureInfo.InvariantCulture);
        string all = MapToggles.Count.ToString(CultureInfo.InvariantCulture);
        MapSearchCount = $"{shown} of {all} maps";
    }

    private static bool MatchesMapSearch(ScopeMapToggle toggle, string filter) =>
        (filter.Length == 0)
        || ScopeMapSearchRow.LabelOf(toggle).Contains(filter, StringComparison.OrdinalIgnoreCase)
        || toggle.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>The map ids the map source marks a favourite for its ARTCC, airport or position.</summary>
    private HashSet<string> FavouriteMapIds()
    {
        IEnumerable<ScopeMapInfo> favourites = Main.ScopeMaps.Maps.Where(m => m.IsFavoriteArtcc || m.IsFavoriteAirport || m.IsFavoritePosition);
        return favourites.Select(m => m.MapId).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>One row of the map search popup: a Scope map toggle and whether the map is a favourite (drawn with a star).</summary>
/// <param name="Toggle">The Scope's toggle for the map.</param>
/// <param name="IsFavorite">Whether the map is a favourite for the loaded ARTCC, airport or position.</param>
public sealed record ScopeMapSearchRow(ScopeMapToggle Toggle, bool IsFavorite)
{
    /// <summary>The row's label, <c>{StarsId} {ShortName}</c>.</summary>
    public string Label => LabelOf(Toggle);

    /// <summary>The label of <paramref name="toggle"/>'s row, <c>{StarsId} {ShortName}</c>.</summary>
    public static string LabelOf(ScopeMapToggle toggle) => $"{toggle.StarsId.ToString(CultureInfo.InvariantCulture)} {toggle.ShortName}";
}

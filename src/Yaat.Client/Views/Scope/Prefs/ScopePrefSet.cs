using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Views.Scope.Prefs;

/// <summary>
/// One YAAT Scope display state as the pref-set files store it: range and centre, the BRITE groups, the DB
/// settings, the maps that are on, the open views with their places, the classic bar's button names
/// (empty when the Scope showed the STARS or ERAM bar) and the views array, the pinned band values, the vector lines' OWN
/// or ALL, the range data blocks' RDB offset, top-down mode, whether the bar is hidden and the pilot lens's switches. Every
/// field holds text names or plain numbers rather than types from the app, so a rename in code leaves the file readable.
/// </summary>
public sealed record ScopePrefSet : IJsonOnDeserialized
{
    /// <summary>The key of the button tear-offs older files hold; dropped on load, so a resave does not write it.</summary>
    private const string RetiredTearoffsKey = "tearoffs";

    /// <summary>
    /// The key of the template id older files hold, read only by <see cref="IsOldEuroScopeSet"/>, which
    /// <see cref="ProfileKindToApply"/> and <see cref="DatablockToApply"/> both call: it lands in <see cref="Extra"/>, and a set
    /// saved again from the Scope carries none.
    /// </summary>
    private const string RetiredTemplateIdKey = "templateId";

    /// <summary>The retired EuroScope profile's name and look's template id, which older files hold as their kind or template.</summary>
    private const string RetiredEuroScopeName = "euroscope";

    /// <summary>
    /// The serializer options every pref-set file is written and read with: camelCase names, indented, enums as text, an
    /// explicit null in a non-nullable field rejected so that entry is a bad entry, and a positional record entry missing
    /// one of its constructor fields rejected the same way.
    /// </summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    /// <summary>The set's uppercase name, or null for the Scope's saved current state.</summary>
    public string? Name { get; init; }

    /// <summary>The Scope's range in nautical miles.</summary>
    public double RangeNm { get; init; }

    /// <summary>The centre latitude in degrees.</summary>
    public double CenterLat { get; init; }

    /// <summary>The centre longitude in degrees.</summary>
    public double CenterLon { get; init; }

    /// <summary>
    /// The BRITE groups, keyed by group name: <c>mapa</c>, <c>mapb</c>, <c>targets</c>, <c>fdb</c>, <c>line4</c>,
    /// <c>alerts</c>, <c>dwell</c>, <c>hist</c>, <c>vector</c>, <c>rings</c> and <c>lens</c>.
    /// </summary>
    public IReadOnlyDictionary<string, int> Brightness { get; init; } = new Dictionary<string, int>();

    /// <summary>The DB toggles and the datablock character size.</summary>
    public required ScopePrefDb Db { get; init; }

    /// <summary>The STARS ids of the maps that are on.</summary>
    public IReadOnlyList<int> Maps { get; init; } = [];

    /// <summary>The open view names, in dock order.</summary>
    public IReadOnlyList<string> OpenViews { get; init; } = [];

    /// <summary>Every view's place, docked or floating.</summary>
    public IReadOnlyList<ScopePrefView> ViewPlaces { get; init; } = [];

    /// <summary>
    /// The top-left of the RUNDOWN list's title line in canvas points, or null while the list sits at its default place;
    /// a null origin is left out of the file, and a file without one restores the default.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ScopePrefPoint? RundownOrigin { get; init; }

    /// <summary>
    /// The id of the ERAM GeoMap the Scope drew, or null when the loaded maps had none; a null id is left out of the file,
    /// and a file without one, or naming a GeoMap the loaded maps lack, draws the first GeoMap.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EramGeoMap { get; init; }

    /// <summary>
    /// The ERAM GeoMap filters that were on (1 to 40, ascending), or null when none was; a null list is left out of the file,
    /// and a file without one turns every filter off. Numbers outside 1 to 40 are ignored on load.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? EramMapFilters { get; init; }

    /// <summary>
    /// The brightness of each ERAM GeoMap BCG, index 0 holding BCG 1, or null while every BCG was at its default of 12; a
    /// null list is left out of the file, and a file without one sets every BCG to 12. On load each value is clamped to 0 to
    /// 100, BCGs the list does not reach take 12, and entries past the 40th are ignored.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? EramBcgBrightness { get; init; }

    /// <summary>
    /// The ERAM display brightness (<see cref="EramBrightness.ToSaved"/>), keyed by camelCase BCG name, or null while every
    /// value was CRC's default; a null map is left out of the file, and a file without one, as one saved before these values,
    /// loads CRC's defaults (<see cref="EramBrightness.FromSaved"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, int>? EramDisplayBrightness { get; init; }

    /// <summary>
    /// The stations ERAM's WX REPORT view lists (<c>WR</c>), oldest first, or null while it lists none; a null list is left out of
    /// the file, and a file without one lists none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? EramWeatherReports { get; init; }

    /// <summary>
    /// The stations ERAM's ALTIM SET view lists (<c>AR</c>), oldest first, or null while it lists none; a null list is left out of
    /// the file, and a file without one lists none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? EramAltimeters { get; init; }

    /// <summary>
    /// The beacon codes ERAM's CODE view selects (<c>QB</c>), four octal digits each, at most nine, or null while it selects none;
    /// a null list is left out of the file, and a file without one selects none. Other entries are ignored on load.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? EramBeaconCodes { get; init; }

    /// <summary>The classic bar's button names; empty when the Scope showed the STARS or ERAM bar.</summary>
    public IReadOnlyList<string> Toolbar { get; init; } = [];

    /// <summary>The profile's views array: the view names.</summary>
    public IReadOnlyList<string> Views { get; init; } = [];

    /// <summary>
    /// The name of the profile the Scope showed (<c>stars</c>, <c>eram</c> or <c>mixed</c>; an older file's <c>euroscope</c>).
    /// <c>.scope pref load</c> switches to <see cref="ProfileKindToApply"/>; the saved-state restore leaves the profile alone.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// The name of the datablock setting the Scope drew with (<c>default</c> or <c>euroscope</c>); a file without it loads as
    /// <c>default</c>. <c>.scope pref load</c> switches to <see cref="DatablockToApply"/>; the saved-state restore leaves it alone.
    /// </summary>
    public string Datablock { get; init; } = ScopeProfilePicker.NameOf(ScopeDatablockKind.Default);

    /// <summary>The pinned block level of others' tracks (<c>full</c> or <c>partial</c>), or null when it follows the band.</summary>
    public string? PinOthersLevel { get; init; }

    /// <summary>The pinned vector length in minutes, or null when it follows the band.</summary>
    public double? PinVectorMin { get; init; }

    /// <summary>The pinned history dot count, or null when it follows the band.</summary>
    public int? PinHistory { get; init; }

    /// <summary>The pinned ring kind (<c>jring</c> or <c>dri</c>), or null when it follows the band.</summary>
    public string? PinRings { get; init; }

    /// <summary>
    /// The tracks vector lines draw on: <c>own</c> (the default) or <c>all</c>. A setting, not a pin: it is neither banded
    /// nor cleared by AUTO.
    /// </summary>
    public string VectorOwnership { get; init; } = ScopeVectorOwnerships.OwnName;

    /// <summary>
    /// The range data blocks' offset in degrees, 45 to 315 in steps of 45 (<c>.scope rdb</c>); a file without it loads as 180,
    /// CRC's default.
    /// </summary>
    public int RdbOffset { get; init; } = ScopeCrrReadout.DegreesOf(ScopeCrrReadout.DefaultOffset);

    /// <summary>
    /// ERAM's declutter level, 0 to 3 (Ctrl+Shift+D, <c>.scope declutter</c>); a file without it loads as 0, nothing hidden.
    /// </summary>
    public int DeclutterLevel { get; init; }

    /// <summary>
    /// ERAM's NEXRAD levels, 0 to 3 (<c>ScopeViewModel.NexradLevels</c>), or null while at CRC's default 3; a null value is left
    /// out of the file, and a file without one loads 3.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NexradLevels { get; init; }

    /// <summary>
    /// ERAM's target altitude limits as CRC prints them (<c>ScopeViewModel.EramTargetAltitudeLimits</c>, <c>100B230</c>), or
    /// null while at CRC's default <c>000B999</c>; a null value is left out of the file, and a file without one loads the default.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EramTargetAltitudeLimits { get; init; }

    /// <summary>
    /// ERAM's LDB altitude limits as CRC prints them (<c>ScopeViewModel.EramLdbAltitudeLimits</c>), or null while at CRC's
    /// default <c>000B999</c>; a null value is left out of the file, and a file without one loads the default.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EramLdbAltitudeLimits { get; init; }

    /// <summary>
    /// ERAM's RADAR FILTER toggles (<c>ScopeViewModel.EramRadarFilters</c>), or null while none is set; a null value is left out
    /// of the file, and a file without one loads none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EramRadarFilters? EramRadarFilters { get; init; }

    /// <summary>
    /// ERAM's CURSOR SIZE, 1 to 5 (<c>ScopeViewModel.EramCursorSize</c>), or null while at CRC's default 1; a null value is left
    /// out of the file, and a file without one loads 1.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? EramCursorSize { get; init; }

    /// <summary>
    /// ERAM's FONT sizes (<c>ScopeViewModel.EramFontSizes</c>), or null while at CRC's defaults; a null value is left out of the
    /// file, and a file without one loads the defaults.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EramFontSizes? EramFontSizes { get; init; }

    /// <summary>Whether top-down mode shows ground targets.</summary>
    public bool Tdm { get; init; }

    /// <summary>Whether the Scope's bar is hidden to its SHOW tile; a file without it loads with the bar shown.</summary>
    public bool BarHidden { get; init; }

    /// <summary>The pilot lens's switches. The tracks whose intent path is toggled on are never saved.</summary>
    public required ScopePrefLens Lens { get; init; }

    /// <summary>The map tools' settings.</summary>
    public required ScopePrefMapTools MapTools { get; init; }

    /// <summary>Fields this build does not know, kept so a resave does not lose them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    /// <inheritdoc/>
    void IJsonOnDeserialized.OnDeserialized() => Extra?.Remove(RetiredTearoffsKey);

    /// <summary>
    /// The profile name <c>.scope pref load</c> applies: <c>stars</c> for an older EuroScope set (<see cref="IsOldEuroScopeSet"/>),
    /// whose look is now the STARS profile with the EuroScope datablock, else <see cref="Kind"/>.
    /// </summary>
    public string ProfileKindToApply() => IsOldEuroScopeSet() ? ScopeProfilePicker.NameOf(ScopeProfileKind.Stars) : Kind;

    /// <summary>
    /// The datablock setting name <c>.scope pref load</c> applies: <c>euroscope</c> for an older EuroScope set
    /// (<see cref="IsOldEuroScopeSet"/>), else <see cref="Datablock"/>.
    /// </summary>
    public string DatablockToApply() => IsOldEuroScopeSet() ? ScopeProfilePicker.NameOf(ScopeDatablockKind.EuroScope) : Datablock;

    /// <summary>
    /// Whether an older file holds the retired EuroScope look: its kind is <c>euroscope</c>, or its retired template id is
    /// (either in any case).
    /// </summary>
    private bool IsOldEuroScopeSet()
    {
        bool euroScopeTemplate =
            (Extra is { } extra)
            && extra.TryGetValue(RetiredTemplateIdKey, out JsonElement templateId)
            && (templateId.ValueKind == JsonValueKind.String)
            && string.Equals(templateId.GetString(), RetiredEuroScopeName, StringComparison.OrdinalIgnoreCase);
        return euroScopeTemplate || string.Equals(Kind, RetiredEuroScopeName, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            Converters = { new JsonStringEnumConverter() },
        };
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>The Scope's DB toggles and datablock character size.</summary>
/// <param name="Line4">Whether the datablock draws its fourth line.</param>
/// <param name="HoverDwell">Whether hovering a target dwells it.</param>
/// <param name="Atpa">Whether blocks show the ATPA in-trail distance (ATPA DIST).</param>
/// <param name="AtpaAlertCones">Whether an ATPA pair in the Warning or Alert state draws its cone (ALERT CONES).</param>
/// <param name="AtpaMonitorCones">Whether an ATPA pair in the Monitor state draws its cone (MONITOR CONES).</param>
/// <param name="EramCaRing">Whether an ERAM conflict pair draws its ring (CA RING).</param>
/// <param name="CharSize">The datablock character size.</param>
/// <param name="SatComm">Whether ERAM blocks draw the SatComm star (SAT COMM); a pref set saved without it reads off.</param>
public sealed record ScopePrefDb(
    bool Line4,
    bool HoverDwell,
    bool Atpa,
    bool AtpaAlertCones,
    bool AtpaMonitorCones,
    bool EramCaRing,
    int CharSize,
    bool SatComm = false
);

/// <summary>The pilot lens's switches.</summary>
/// <param name="Enabled">Whether the lens is on.</param>
/// <param name="Path">Whether its intent path overlay is on.</param>
/// <param name="Queue">Whether its queued-commands badge overlay is on.</param>
/// <param name="CheckIn">Whether its check-in tag overlay is on.</param>
public sealed record ScopePrefLens(bool Enabled, bool Path, bool Queue, bool CheckIn);

/// <summary>One view's place: docked, or floating at a corner with a pixel offset.</summary>
/// <param name="Name">The view name, such as <c>ssa</c> or <c>ca</c>.</param>
/// <param name="Corner">Null when the view is docked, else <c>tl</c>, <c>tr</c>, <c>bl</c> or <c>br</c>.</param>
/// <param name="Dx">The horizontal offset in pixels.</param>
/// <param name="Dy">The vertical offset in pixels.</param>
public sealed record ScopePrefView(string Name, string? Corner, int Dx, int Dy);

/// <summary>A point on the Scope's canvas, in canvas points.</summary>
/// <param name="X">The distance from the canvas's left edge.</param>
/// <param name="Y">The distance from the canvas's top edge.</param>
public sealed record ScopePrefPoint(double X, double Y);

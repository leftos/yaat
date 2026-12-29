using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Views;
using Yaat.Sim;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Situation;

namespace Yaat.Client.Services;

public sealed partial class SavedServer : ObservableObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _url = string.Empty;

    public SavedServer() { }

    public SavedServer(string name, string url)
    {
        _name = name;
        _url = url;
    }
}

/// <summary>
/// The user-configurable absolute font sizes (points) applied as true font sizes.
/// Bundled into one record so <see cref="UserPreferences.SetFontSizes"/> stays a
/// single-parameter call rather than a long positional list.
/// </summary>
public readonly record struct FontSizePrefs(
    int RadarDatablock,
    int RadarFlyout,
    int GroundDatablock,
    int GroundLabel,
    int DataGrid,
    int Terminal,
    int Interface
);

/// <summary>
/// The three Scope bar scales in percent, one per bar kind: the STARS DCB, the ERAM Master Toolbar and the classic YAAT
/// Scope bar. Bundled into one record so <see cref="UserPreferences.SetScopeBarScales"/> takes a single parameter.
/// </summary>
/// <param name="StarsDcb">The STARS DCB's scale, percent.</param>
/// <param name="EramToolbar">The ERAM Master Toolbar's scale, percent.</param>
/// <param name="ScopeBar">The classic YAAT Scope bar's scale, percent.</param>
public readonly record struct ScopeBarScales(int StarsDcb, int EramToolbar, int ScopeBar);

public sealed partial class UserPreferences
{
    /// <summary>The largest Airport Editor snap distance in feet that Settings offers.</summary>
    public const int AirportEditorSnapThresholdMaxFt = 100;

    /// <summary>The Airport Editor's snap distance in feet before the user changes it.</summary>
    public const int DefaultAirportEditorSnapThresholdFt = 10;

    private static readonly ILogger Log = AppLog.CreateLogger<UserPreferences>();

    private static string _currentFilePath = YaatPaths.Combine("preferences.json");

    /// <summary>The preferences file a new instance reads and writes; an instance keeps the file it was created on.</summary>
    public static string FilePath => Volatile.Read(ref _currentFilePath);

    /// <summary>Points every instance created from now on at <paramref name="path"/>; existing instances keep their own file.</summary>
    public static void UseFile(string path) => Volatile.Write(ref _currentFilePath, Path.GetFullPath(path));

    // Process-wide lock to serialize preferences file IO. Instances usually
    // share one file, so concurrent reads (Load in the ctor) and writes (Save)
    // would otherwise race on File.Move and fail with
    // UnauthorizedAccessException (Windows) or trample each other's
    // intermediate .tmp files (Linux).
    private static readonly Lock FileLock = new();

    /// <summary>The preferences file this instance was created on, the only file it reads or writes.</summary>
    private readonly string _filePath;

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly SavedPrefs _data;
    private CommandScheme _commandScheme;
    private List<MacroDefinition> _macros;
    private readonly Dictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>> _quickCommandLists;

    /// <summary>True for an instance from <see cref="CreateDefaults"/>, which never reads or writes the preferences file.</summary>
    private readonly bool _isDefaults;

    public UserPreferences()
    {
        _filePath = FilePath;
        _data = Load(_filePath);
        NormalizeBarScales(_data);
        MigrateLegacyWindowProfiles(_data);
        _commandScheme = _data.CommandScheme is not null ? FromSaved(_data.CommandScheme) ?? CommandScheme.Default() : CommandScheme.Default();
        _macros = [.. _data.Macros.Select(m => new MacroDefinition { Name = m.Name, Expansion = m.Expansion })];
        _quickCommandLists = LoadQuickCommandLists(_data.QuickCommandLists);
        HiddenTerminalKinds =
        [
            .. _data.HiddenTerminalKinds.Where(s => Enum.TryParse<TerminalEntryKind>(s, out _)).Select(s => Enum.Parse<TerminalEntryKind>(s)),
        ];
        MigratePreferences();
        DropLegacyRadarWindowFields(_data);
    }

    private UserPreferences(SavedPrefs defaults)
    {
        _filePath = FilePath;
        _data = defaults;
        _commandScheme = CommandScheme.Default();
        _macros = [];
        _quickCommandLists = [];
        _isDefaults = true;
    }

    /// <summary>
    /// The built-in defaults a preferences file starts from, read through the same getters as the user's own preferences.
    /// The instance never reads or writes the preferences file: every setter throws instead of saving.
    /// </summary>
    /// <returns>A read-only instance holding the defaults of a fresh preferences file.</returns>
    public static UserPreferences CreateDefaults() => new(new SavedPrefs());

    private const int ScenarioBackupsKeptDefault = LocalScenarioStore.DefaultBackupsKept;
    private const int ScenarioBackupsKeptMax = LocalScenarioStore.MaxBackupsKept;

    /// <summary>
    /// Version of the preferences file this build writes. It gates one-time preference migrations: a file below it is
    /// migrated once when loaded and saved back at this version, so a migrated value the user changes afterwards is
    /// kept. A file written before the field existed (≤ 0.13.1) reads as 0.
    /// </summary>
    internal const int CurrentPreferencesVersion = 8;

    /// <summary>
    /// The <see cref="SavedPrefs.ScopeProfileByPositionType"/> key of rooms with no student position type: a scenario without one, or a
    /// callsign suffix <see cref="Yaat.Sim.AtcPositionTypeClassifier"/> does not classify. No real type can be "*".
    /// </summary>
    private const string NoPositionTypeKey = "*";

    /// <summary>
    /// The keys the v6 migration gives the EuroScope profile: every type <see cref="Yaat.Sim.AtcPositionTypeClassifier"/> returns,
    /// and <see cref="NoPositionTypeKey"/>.
    /// </summary>
    private static readonly string[] EuroScopeModePositionTypes = ["GND", "TWR", "APP", "CTR", NoPositionTypeKey];

    /// <summary>The retired EuroScope profile's name, as the Scope's profile picker wrote it; the v6 step writes it, the v7 step reads it.</summary>
    private const string EuroScopeProfileName = "euroscope";

    /// <summary>The STARS profile's name, which the v7 step gives each retired EuroScope profile pick.</summary>
    private const string StarsProfileName = "stars";

    /// <summary>The EuroScope datablock setting's name, which the v7 step gives each retired EuroScope profile pick.</summary>
    private const string EuroScopeDatablockName = "euroscope";

    /// <summary>The old Radar view's primary window key and extra-window key prefix, read only by the v4 migration.</summary>
    private const string RadarViewKey = "RadarView";
    private const string RadarExtraPrefix = "RadarView#";

    /// <summary>The primary Scope window's key and the extra Scope windows' key prefix ("ScopeView#2").</summary>
    private const string ScopeViewKey = "ScopeView";
    private const string ScopeExtraPrefix = "ScopeView#";

    /// <summary>The situations whose default list carries Altitude… with no Maintain altitude: it goes before Land.</summary>
    private static readonly AircraftSituation[] AltitudeBeforeLandSituations =
    [
        AircraftSituation.Pattern,
        AircraftSituation.Final,
        AircraftSituation.VfrArrivalInbound,
    ];

    /// <summary>The Track and coordination quick commands the v2 migration inserts into stored lists, in list order.</summary>
    private static readonly string[] TrackCoordinationQuickIds =
    [
        MenuIds.TrackAcceptHandoff,
        MenuIds.TrackCancelHandoff,
        MenuIds.TrackAcknowledgePointout,
    ];

    /// <summary>
    /// The rows the v8 migration brings each VFR situation's stored list, in list order: the rows its default gained with the
    /// Radar's Draw route.
    /// </summary>
    private static readonly Dictionary<AircraftSituation, string[]> DrawRouteRowsBySituation = new()
    {
        [AircraftSituation.VfrFlightFollowing] = [MenuIds.RouteDraw],
        [AircraftSituation.VfrDeparting] = [MenuIds.HeadingDraw, MenuIds.RouteDraw],
        [AircraftSituation.VfrArrivalInbound] = [MenuIds.HeadingDraw, MenuIds.RouteDraw],
        [AircraftSituation.Pattern] = [MenuIds.HeadingDraw, MenuIds.RouteDraw],
        [AircraftSituation.Final] = [MenuIds.HeadingDraw, MenuIds.RouteDraw],
    };

    /// <summary>
    /// Where the v8 migration puts each row it brings, as the defaults have it: right after the first of its After rows the
    /// stored list holds, else right before the first of its Before rows (Draw heading after Fly heading, else before Draw route,
    /// Altitude… or Land; Draw route after Draw heading or Fly heading, else before Altitude… or Land), else last.
    /// </summary>
    private static readonly Dictionary<string, (string[] After, string[] Before)> DrawRouteRowAnchors = new(StringComparer.Ordinal)
    {
        [MenuIds.HeadingDraw] = ([MenuIds.HeadingFly], [MenuIds.RouteDraw, MenuIds.AltitudeVfr, MenuIds.GroundLandHelicopter]),
        [MenuIds.RouteDraw] = ([MenuIds.HeadingDraw, MenuIds.HeadingFly], [MenuIds.AltitudeVfr, MenuIds.GroundLandHelicopter]),
    };

    /// <summary>The situations whose default quick list carries Ident: every airborne one, so no ground or Live traffic list gains it.</summary>
    private static readonly AircraftSituation[] IdentSituations =
    [
        AircraftSituation.Departing,
        AircraftSituation.IfrEnroute,
        AircraftSituation.IfrArrival,
        AircraftSituation.VfrFlightFollowing,
        AircraftSituation.Approach,
        AircraftSituation.Holding,
        AircraftSituation.Pattern,
        AircraftSituation.Final,
        AircraftSituation.GoAround,
        AircraftSituation.VfrArrivalInbound,
        AircraftSituation.VfrDeparting,
    ];

    /// <summary>
    /// Renames saved window profiles to layouts: every entry under the old <c>windowProfiles</c> key moves into
    /// <see cref="SavedPrefs.Layouts"/> unchanged (name, timestamps and every field), and the old key is nulled so the
    /// next save drops it. A legacy entry whose name a layout already uses is dropped: the layout is the newer save.
    /// The merged list is sorted by name, as <see cref="SaveLayout"/> keeps it.
    /// </summary>
    private static void MigrateLegacyWindowProfiles(SavedPrefs data)
    {
        if (data.LegacyWindowProfiles is not { } legacy)
        {
            return;
        }

        int moved = 0;
        foreach (SavedLayout profile in legacy)
        {
            if (data.Layouts.Any(l => string.Equals(l.Name, profile.Name, StringComparison.OrdinalIgnoreCase)))
            {
                Log.DroppedSavedWindowProfileALayout(profile.Name);
                continue;
            }

            data.Layouts.Add(profile);
            moved++;
        }

        data.Layouts.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        data.LegacyWindowProfiles = null;
        Log.RenamedSavedWindowProfileSTo(moved);
    }

    /// <summary>
    /// Nulls the old Radar window's values, top-level and in every saved layout, once the v4 migration has had its chance
    /// to read them, so the next save drops them: a file already at v4 still carries the "isRadarViewPoppedOut": false
    /// and "extraRadarViews": [] the build that migrated it wrote, and those are past their migration.
    /// </summary>
    private static void DropLegacyRadarWindowFields(SavedPrefs data)
    {
        data.RadarViewWindowGeometry = null;
        data.IsRadarViewPoppedOut = null;
        data.ExtraRadarViews = null;
        foreach (SavedLayout layout in data.Layouts)
        {
            layout.IsRadarViewPoppedOut = null;
            layout.ExtraRadarViews = null;
        }
    }

    /// <summary>
    /// Runs the one-time migrations a file below <see cref="CurrentPreferencesVersion"/> needs, then saves it at that
    /// version. v0 → v1: auto arrival spacing on occupied runway now defaults off for a TWR student, and 0.13.1 saved
    /// its earlier default (on) to disk, so the TWR flag is reset to off once. v1 → v2: every stored quick-command list but
    /// Live traffic's gains the Track and coordination rows the defaults gained (<see cref="InsertTrackCoordinationRows"/>).
    /// v2 → v3: every stored quick-command list but Live traffic's gains Altitude… for VFR aircraft
    /// (<see cref="InsertVfrAltitudeRows"/>). v3 → v4: every saved layout's Radar window rows become Scope window rows
    /// (<see cref="MigrateRadarWindows"/>), and so do the window-geometry store's (<see cref="MigrateTopLevelRadarWindows"/>).
    /// v4 → v5: every stored quick-command list of an airborne situation gains Ident after its squawk rows
    /// (<see cref="InsertIdentRow"/>). v5 → v6: the retired EuroScope-mode preference, when it was on, becomes the EuroScope
    /// profile of every position type and of rooms with none, over any hand pick (<see cref="MigrateEuroScopeMode"/>). v6 → v7:
    /// every EuroScope profile pick becomes the STARS profile with the EuroScope datablock setting
    /// (<see cref="MigrateEuroScopeProfile"/>). v7 → v8: every stored quick-command list of a VFR situation gains the Draw heading
    /// and Draw route rows its default gained (<see cref="InsertDrawRouteRows"/>).
    /// </summary>
    private void MigratePreferences()
    {
        int fromVersion = _data.PreferencesVersion;
        if (fromVersion >= CurrentPreferencesVersion)
        {
            return;
        }

        foreach ((int version, Action<int> step) in MigrationSteps())
        {
            if (fromVersion < version)
            {
                step(fromVersion);
            }
        }

        _data.PreferencesVersion = CurrentPreferencesVersion;

        // Runs from the constructor, so a failed write must not throw out of it: the migrated values stay in memory
        // for this session and the file stays below the current version, so the next launch migrates and retries.
        try
        {
            Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CouldNotSaveMigratedPreferencesTo(ex, _filePath);
        }
    }

    /// <summary>
    /// The migration steps in version order, each the version it brings the file to and its step, which takes the version the
    /// file was at for its log line. <see cref="MigratePreferences"/> runs every step above the file's version.
    /// </summary>
    private (int Version, Action<int> Step)[] MigrationSteps() =>
        [
            (1, MigrateToV1),
            (2, from => LogMigratedToV2(from, InsertTrackCoordinationRows())),
            (3, from => LogMigratedToV3(from, InsertVfrAltitudeRows())),
            (4, MigrateToV4),
            (5, from => LogMigratedToV5(from, InsertIdentRow())),
            (6, from => LogMigratedToV6(from, MigrateEuroScopeMode())),
            (7, from => LogMigratedToV7(from, MigrateEuroScopeProfile())),
            (8, from => LogMigratedToV8(from, InsertDrawRouteRows())),
        ];

    /// <summary>The v1 step: auto arrival spacing on an occupied runway (TWR) reset to off.</summary>
    private void MigrateToV1(int fromVersion)
    {
        _data.AutoArrivalSpacingOnOccupiedRunwayTwr = false;
        LogMigratedToV1(fromVersion);
    }

    /// <summary>The v4 step: the layouts' Radar window rows and the window-geometry store's become Scope window rows.</summary>
    private void MigrateToV4(int fromVersion)
    {
        int changed = _data.Layouts.Count(MigrateRadarWindows);
        bool storeChanged = MigrateTopLevelRadarWindows();
        LogMigratedToV4(fromVersion, changed, storeChanged);
    }

    /// <summary>Logs at Information the v1 migration: auto arrival spacing on an occupied runway (TWR) reset to off.</summary>
    private static void LogMigratedToV1(int fromVersion) => Log.PreferencesVV1AutoArrivalSpacing(fromVersion);

    /// <summary>Logs at Information the v2 migration and how many stored lists gained the Track and coordination rows.</summary>
    private static void LogMigratedToV2(int fromVersion, int changed) => Log.PreferencesVV2TrackAndCoordination(fromVersion, changed);

    /// <summary>Logs at Information the v3 migration and how many stored lists gained the Altitude… row.</summary>
    private static void LogMigratedToV3(int fromVersion, int changed) => Log.PreferencesVV3AltitudeQuickCommand(fromVersion, changed);

    /// <summary>Logs at Information the v4 migration: how many layouts' Radar windows became Scope windows, and whether the store changed.</summary>
    private static void LogMigratedToV4(int fromVersion, int changed, bool storeChanged) =>
        Log.PreferencesVV4RadarWindowsMade(fromVersion, changed, storeChanged);

    /// <summary>Logs at Information the v5 migration and how many stored lists gained the Ident row.</summary>
    private static void LogMigratedToV5(int fromVersion, int changed) => Log.PreferencesVV5IdentQuickCommand(fromVersion, changed);

    /// <summary>Logs at Information the v6 migration and how many position types it gave the EuroScope profile.</summary>
    private static void LogMigratedToV6(int fromVersion, int set) => Log.PreferencesVV6EuroScopeModeMade(fromVersion, set);

    /// <summary>
    /// The v6 step: when the retired EuroScope-mode preference was on, each of <see cref="EuroScopeModePositionTypes"/> (every
    /// position type and the no-type key) gets the EuroScope profile, overwriting a hand pick: EuroScope mode applied to every
    /// room. The preference is then dropped.
    /// </summary>
    /// <returns>The number of keys given the EuroScope profile.</returns>
    private int MigrateEuroScopeMode()
    {
        bool wasOn = _data.LegacyEuroScopeMode == true;
        _data.LegacyEuroScopeMode = null;
        if (!wasOn)
        {
            return 0;
        }

        foreach (string type in EuroScopeModePositionTypes)
        {
            _data.ScopeProfileByPositionType[type] = EuroScopeProfileName;
        }

        return EuroScopeModePositionTypes.Length;
    }

    /// <summary>Logs at Information the v7 migration and how many EuroScope profile picks it made STARS with the EuroScope datablock.</summary>
    private static void LogMigratedToV7(int fromVersion, int moved) => Log.PreferencesVV7EuroScopeProfileMade(fromVersion, moved);

    /// <summary>Logs at Information the v8 migration and how many stored lists gained the Draw heading or Draw route row.</summary>
    private static void LogMigratedToV8(int fromVersion, int changed) => Log.PreferencesVV8DrawRouteQuick(fromVersion, changed);

    /// <summary>
    /// The v7 step: each position type (and the no-type key) whose profile pick is the retired EuroScope profile (any case)
    /// gets the STARS profile and, under the same key, the EuroScope datablock setting. Other picks are left alone.
    /// </summary>
    /// <returns>The number of keys moved.</returns>
    private int MigrateEuroScopeProfile()
    {
        string[] keys =
        [
            .. _data
                .ScopeProfileByPositionType.Where(pick => string.Equals(pick.Value, EuroScopeProfileName, StringComparison.OrdinalIgnoreCase))
                .Select(pick => pick.Key),
        ];
        foreach (string key in keys)
        {
            _data.ScopeProfileByPositionType[key] = StarsProfileName;
            _data.ScopeDatablockByPositionType[key] = EuroScopeDatablockName;
        }

        return keys.Length;
    }

    /// <summary>
    /// Rewrites a saved layout's old Radar window rows into Scope window rows at the same position and size, then drops the
    /// Radar rows: the "RadarView" geometry becomes "ScopeView" (an existing Scope row wins), a popped-out Radar pops the
    /// Scope out (a docked one leaves the Scope's flag as it was), and each extra Radar window #n becomes an extra Scope
    /// window, keeping n unless a Scope window already holds it (then the lowest free ordinal ≥ 2), its "RadarView#n"
    /// geometry following it to "ScopeView#m". Runs on every layout of a file below v4 and on every layout a settings
    /// bundle imports; a layout with no Radar rows is left as it is, so a second run changes nothing.
    /// </summary>
    /// <returns>Whether the layout held a Radar row.</returns>
    internal static bool MigrateRadarWindows(SavedLayout layout)
    {
        bool changed = MigrateRadarPopOut(layout);
        Dictionary<int, int> assigned = MigrateRadarExtras(layout);
        changed |= (assigned.Count > 0);

        // A hand-edited file can hold a null geometry map: there is nothing to move then.
        if (layout.WindowGeometries is { } geometries)
        {
            changed |= MigrateRadarPrimaryGeometry(geometries);
            changed |= MigrateRadarExtraGeometries(geometries, assigned);
        }

        return changed;
    }

    /// <summary>Moves the "RadarView" geometry to "ScopeView" unless that key exists; removes "RadarView" either way.</summary>
    private static bool MigrateRadarPrimaryGeometry(Dictionary<string, SavedWindowGeometry> geometries)
    {
        if (!geometries.Remove(RadarViewKey, out SavedWindowGeometry? radar))
        {
            return false;
        }

        geometries.TryAdd(ScopeViewKey, radar);
        return true;
    }

    /// <summary>A popped-out Radar pops the Scope out; a docked Radar leaves the Scope's flag (null stays null).</summary>
    private static bool MigrateRadarPopOut(SavedLayout layout)
    {
        bool poppedOut = layout.IsRadarViewPoppedOut == true;
        layout.IsRadarViewPoppedOut = null;
        if (!poppedOut)
        {
            return false;
        }

        layout.IsScopePoppedOut = true;
        return true;
    }

    /// <summary>
    /// Appends an extra Scope window for each distinct extra Radar ordinal n, ascending: n itself when no Scope window holds
    /// it yet, else the lowest free ordinal ≥ 2. The airport is dropped (a Scope window has none) and the Radar list nulled.
    /// </summary>
    /// <returns>Each migrated Radar ordinal mapped to the Scope ordinal it was given.</returns>
    private static Dictionary<int, int> MigrateRadarExtras(SavedLayout layout)
    {
        // A hand-edited file can hold a null list or null entries: they name no window, so they are skipped.
        var assigned = new Dictionary<int, int>();
        List<int> radarOrdinals = [.. (layout.ExtraRadarViews ?? []).OfType<SavedExtraView>().Select(v => v.Ordinal).Distinct().Order()];
        layout.ExtraRadarViews = null;
        if (radarOrdinals.Count == 0)
        {
            return assigned;
        }

        List<SavedExtraView> scope = layout.ExtraScopeViews ??= [];
        var taken = new HashSet<int>(scope.OfType<SavedExtraView>().Select(v => v.Ordinal));
        foreach (int ordinal in radarOrdinals)
        {
            int given = taken.Contains(ordinal) ? NextFreeOrdinal(taken) : ordinal;
            taken.Add(given);
            scope.Add(new SavedExtraView(given, ""));
            assigned[ordinal] = given;
        }

        return assigned;
    }

    /// <summary>The lowest ordinal ≥ 2 not in <paramref name="taken"/>, the rule extra view windows are numbered by.</summary>
    private static int NextFreeOrdinal(HashSet<int> taken)
    {
        int ordinal = 2;
        while (taken.Contains(ordinal))
        {
            ordinal++;
        }

        return ordinal;
    }

    /// <summary>
    /// Moves every "RadarView#n" geometry to the Scope key of the ordinal n was given in <paramref name="assigned"/>, else to
    /// "ScopeView#n"; a migrated window's row is placed before an unlisted one, and an existing Scope row is never
    /// overwritten (the Radar row is then dropped). Every "RadarView#..." key is removed.
    /// </summary>
    private static bool MigrateRadarExtraGeometries(Dictionary<string, SavedWindowGeometry> geometries, IReadOnlyDictionary<int, int> assigned)
    {
        List<(string Key, string Target, bool Listed)> moves =
        [
            .. geometries
                .Keys.Where(k => k.StartsWith(RadarExtraPrefix, StringComparison.Ordinal))
                .Select(k => ScopeTargetFor(k, assigned))
                .OrderBy(m => m.Listed ? 0 : 1),
        ];
        foreach ((string key, string target, _) in moves)
        {
            geometries.TryAdd(target, geometries[key]);
            geometries.Remove(key);
        }

        return moves.Count > 0;
    }

    private static (string Key, string Target, bool Listed) ScopeTargetFor(string radarKey, IReadOnlyDictionary<int, int> assigned)
    {
        string suffix = radarKey[RadarExtraPrefix.Length..];
        if (
            (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out int ordinal)) && (assigned.TryGetValue(ordinal, out int given))
        )
        {
            return (radarKey, ScopeExtraPrefix + given.ToString(CultureInfo.InvariantCulture), true);
        }

        return (radarKey, ScopeExtraPrefix + suffix, false);
    }

    /// <summary>
    /// The window-geometry store's part of the v4 migration: the Radar geometry becomes the "ScopeView" row unless one
    /// exists, each "RadarView#n" row moves to "ScopeView#n" unless that key exists, a popped-out Radar pops the Scope out,
    /// and the extra Radar windows list is cleared (the Scope keeps no list of extra windows to reopen).
    /// </summary>
    /// <returns>Whether the store held a Radar row.</returns>
    private bool MigrateTopLevelRadarWindows()
    {
        bool changed = false;
        if (_data.RadarViewWindowGeometry is { } radar)
        {
            _data.WindowGeometries.TryAdd(ScopeViewKey, radar);
            _data.RadarViewWindowGeometry = null;
            changed = true;
        }

        changed |= MigrateRadarExtraGeometries(_data.WindowGeometries, new Dictionary<int, int>());
        if (_data.IsRadarViewPoppedOut == true)
        {
            _data.IsScopePoppedOut = true;
            changed = true;
        }

        if (_data.ExtraRadarViews is { Count: > 0 })
        {
            changed = true;
        }

        _data.IsRadarViewPoppedOut = null;
        _data.ExtraRadarViews = null;
        return changed;
    }

    /// <summary>
    /// Inserts each of <see cref="TrackCoordinationQuickIds"/> a stored list does not already hold (under any flight-rules
    /// override), in order, after its Squawk assigned code entry, else after Squawk normal, else first. Live traffic's list is
    /// left alone, as its default takes no command. A list that then equals its default stops being stored, as
    /// <see cref="SetQuickCommandList"/> does.
    /// </summary>
    /// <returns>How many stored lists gained a row.</returns>
    private int InsertTrackCoordinationRows() => RewriteStoredLists((_, stored) => WithTrackCoordinationRows(stored));

    /// <summary>
    /// Brings Altitude… (VFR only) to each stored list but Live traffic's that does not hold it yet: a Maintain altitude entry
    /// with no flight-rules override becomes IFR only with Altitude… right after it; else the Pattern, Final and VFR arrival
    /// inbound lists gain it before Land, or at the end without Land. A list already holding Altitude… is left alone. A list
    /// that then equals its default stops being stored.
    /// </summary>
    /// <returns>How many stored lists gained the row.</returns>
    private int InsertVfrAltitudeRows() => RewriteStoredLists(WithVfrAltitudeRow);

    /// <summary>
    /// Replaces each stored list but Live traffic's with what <paramref name="rewrite"/> makes of it, dropping a list that then
    /// equals its default, as <see cref="SetQuickCommandList"/> does.
    /// </summary>
    /// <returns>How many stored lists gained an entry.</returns>
    private int RewriteStoredLists(Func<AircraftSituation, IReadOnlyList<QuickCommandEntry>, List<QuickCommandEntry>> rewrite)
    {
        int changed = 0;
        foreach (AircraftSituation situation in _quickCommandLists.Keys.Where(s => s != AircraftSituation.LiveTraffic).ToList())
        {
            IReadOnlyList<QuickCommandEntry> stored = _quickCommandLists[situation];
            List<QuickCommandEntry> entries = rewrite(situation, stored);
            changed += (entries.Count > stored.Count) ? 1 : 0;
            if (QuickCommandDefaults.IsDefault(situation, entries))
            {
                _quickCommandLists.Remove(situation);
            }
            else
            {
                _quickCommandLists[situation] = entries.AsReadOnly();
            }
        }

        return changed;
    }

    private static List<QuickCommandEntry> WithVfrAltitudeRow(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if (IndexOfCatalogEntry(entries, MenuIds.AltitudeVfr) >= 0)
        {
            return entries;
        }

        var altitude = new CatalogQuickCommandEntry(MenuIds.AltitudeVfr, MenuFlightRules.VfrOnly);
        int maintain = entries.IndexOf(new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, null));
        if (maintain >= 0)
        {
            entries[maintain] = new CatalogQuickCommandEntry(MenuIds.AltitudeMaintain, MenuFlightRules.IfrOnly);
            entries.Insert(maintain + 1, altitude);
        }
        else if (AltitudeBeforeLandSituations.Contains(situation))
        {
            int land = IndexOfCatalogEntry(entries, MenuIds.GroundLandHelicopter);
            entries.Insert((land >= 0) ? land : entries.Count, altitude);
        }

        return entries;
    }

    private static List<QuickCommandEntry> WithTrackCoordinationRows(IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        int anchor = IndexOfCatalogEntry(entries, MenuIds.SquawkAssigned);
        int at = ((anchor >= 0) ? anchor : IndexOfCatalogEntry(entries, MenuIds.SquawkNormal)) + 1;
        string[] missing = [.. TrackCoordinationQuickIds.Where(id => IndexOfCatalogEntry(entries, id) < 0)];
        foreach (string id in missing)
        {
            entries.Insert(at++, new CatalogQuickCommandEntry(id, null));
        }

        return entries;
    }

    /// <summary>
    /// Brings Ident to each stored list of an airborne situation that does not hold it yet, after the list's last squawk
    /// entry (Squawk assigned code or Squawk normal), else last. A ground or Live traffic list, and one already holding
    /// Ident, is left alone. A list that then equals its default stops being stored.
    /// </summary>
    /// <returns>How many stored lists gained the row.</returns>
    private int InsertIdentRow() => RewriteStoredLists(WithIdentRow);

    private static List<QuickCommandEntry> WithIdentRow(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if ((!IdentSituations.Contains(situation)) || (IndexOfCatalogEntry(entries, MenuIds.SquawkIdent) >= 0))
        {
            return entries;
        }

        int lastSquawk = Math.Max(IndexOfCatalogEntry(entries, MenuIds.SquawkAssigned), IndexOfCatalogEntry(entries, MenuIds.SquawkNormal));
        entries.Insert((lastSquawk >= 0) ? lastSquawk + 1 : entries.Count, new CatalogQuickCommandEntry(MenuIds.SquawkIdent, null));
        return entries;
    }

    /// <summary>
    /// Brings each stored VFR list (<see cref="DrawRouteRowsBySituation"/>) the Draw heading and Draw route rows its default
    /// gained and it does not hold yet, each under the flight rules its default gives it, where its anchors in the list place
    /// it (<see cref="DrawRouteRowAnchors"/>), else last. Another list is left alone. A list that then equals its default
    /// stops being stored.
    /// </summary>
    /// <returns>How many stored lists gained a row.</returns>
    private int InsertDrawRouteRows() => RewriteStoredLists(WithDrawRouteRows);

    private static List<QuickCommandEntry> WithDrawRouteRows(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if (!DrawRouteRowsBySituation.TryGetValue(situation, out string[]? rows))
        {
            return entries;
        }

        foreach (string id in rows.Where(id => IndexOfCatalogEntry(entries, id) < 0))
        {
            entries.Insert(DrawRouteRowIndex(entries, id), new CatalogQuickCommandEntry(id, DefaultFlightRules(situation, id)));
        }

        return entries;
    }

    /// <summary>
    /// The flight-rules override the default list of <paramref name="situation"/> gives <paramref name="catalogId"/>; null
    /// when the entry takes the catalog default.
    /// </summary>
    private static MenuFlightRules? DefaultFlightRules(AircraftSituation situation, string catalogId) =>
        QuickCommandDefaults
            .For(situation)
            .OfType<CatalogQuickCommandEntry>()
            .FirstOrDefault(entry => string.Equals(entry.CatalogId, catalogId, StringComparison.Ordinal))
            ?.FlightRules;

    /// <summary>
    /// Where <paramref name="id"/> goes in <paramref name="entries"/>: right after the first of its After anchors held, else
    /// right before the first of its Before anchors held, else last.
    /// </summary>
    private static int DrawRouteRowIndex(List<QuickCommandEntry> entries, string id)
    {
        (string[] after, string[] before) = DrawRouteRowAnchors[id];
        int afterAt = FirstHeldIndex(entries, after);
        if (afterAt >= 0)
        {
            return afterAt + 1;
        }

        int beforeAt = FirstHeldIndex(entries, before);
        return (beforeAt >= 0) ? beforeAt : entries.Count;
    }

    /// <summary>The index in <paramref name="entries"/> of the first of <paramref name="catalogIds"/> it holds; -1 when it holds none.</summary>
    private static int FirstHeldIndex(List<QuickCommandEntry> entries, string[] catalogIds) =>
        catalogIds.Select(id => IndexOfCatalogEntry(entries, id)).FirstOrDefault(at => at >= 0, -1);

    private static int IndexOfCatalogEntry(List<QuickCommandEntry> entries, string catalogId) =>
        entries.FindIndex(entry =>
            (entry is CatalogQuickCommandEntry catalog) && string.Equals(catalog.CatalogId, catalogId, StringComparison.Ordinal)
        );

    public CommandScheme CommandScheme => _commandScheme;
    public IReadOnlyList<SavedServer> SavedServers => _data.SavedServers;
    public string LastUsedServerUrl => _data.LastUsedServerUrl;
    public string UserInitials => _data.UserInitials;
    public string ArtccId => _data.ArtccId;

    public string? LastActiveRoomId
    {
        get => _data.LastActiveRoomId;
        set
        {
            _data.LastActiveRoomId = value;
            Save();
        }
    }
    public bool IsAdminMode => _data.IsAdminMode;
    public string AdminPassword => _data.AdminPassword;
    public SavedWindowGeometry? MainWindowGeometry => _data.MainWindowGeometry;
    public SavedWindowGeometry? SettingsWindowGeometry => _data.SettingsWindowGeometry;
    public SavedWindowGeometry? TerminalWindowGeometry => _data.TerminalWindowGeometry;
    public SavedWindowGeometry? GroundViewWindowGeometry => _data.GroundViewWindowGeometry;
    public SavedWindowGeometry? DataGridWindowGeometry => _data.DataGridWindowGeometry;

    /// <summary>
    /// Raised when <see cref="SetWindowTopmost"/> is called (e.g. from the Settings Save button).
    /// WindowGeometryHelper subscribes so that already-open windows update their Topmost state
    /// immediately, instead of waiting until the next time the window is opened.
    /// </summary>
    public event Action<string, bool>? WindowTopmostChanged;

    public SavedWindowGeometry? GetWindowGeometry(string windowName)
    {
        return windowName switch
        {
            "Main" => _data.MainWindowGeometry,
            "Settings" => _data.SettingsWindowGeometry,
            "Terminal" => _data.TerminalWindowGeometry,
            "GroundView" => _data.GroundViewWindowGeometry,
            "DataGrid" => _data.DataGridWindowGeometry,
            _ => _data.WindowGeometries.GetValueOrDefault(windowName),
        };
    }

    /// <summary>
    /// Returns all dictionary-stored window-geometry keys whose names start
    /// with the given prefix. Used to apply a single Settings toggle to
    /// every multi-instance window of one kind (e.g. all popped-out Flight
    /// Strips windows, which use keys "VStripsView" and "VStripsView:{facility}").
    /// </summary>
    public IEnumerable<string> GetWindowGeometryKeysStartingWith(string prefix)
    {
        foreach (string key in _data.WindowGeometries.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                yield return key;
            }
        }
    }

    public SavedGridLayout? GridLayout => _data.GridLayout;
    public bool AutoAcceptEnabled => _data.AutoAcceptEnabled;
    public int AutoAcceptDelaySeconds => _data.AutoAcceptDelaySeconds;

    /// <summary>How many backups of a working copy the scenario store keeps per scenario, 0 to 100; 0 keeps none.</summary>
    public int ScenarioBackupsKept => Math.Clamp(_data.ScenarioBackupsKept, 0, ScenarioBackupsKeptMax);
    public int CommandRunDelayMinSeconds => _data.CommandRunDelayMinSeconds;
    public int CommandRunDelayMaxSeconds => _data.CommandRunDelayMaxSeconds;
    public string AutoDeleteOverride => _data.AutoDeleteOverride;

    /// <summary>The user's default departure auto-delete distance in nm, sent when a scenario loads; null keeps departures.</summary>
    public double? DepartureAutoDeleteDistanceNm => _data.DepartureAutoDeleteDistanceNm;
    public bool IsDataGridPoppedOut => _data.IsDataGridPoppedOut;
    public bool IsGroundViewPoppedOut => _data.IsGroundViewPoppedOut;
    public bool IsScopePoppedOut => _data.IsScopePoppedOut;
    public bool IsControllersPoppedOut => _data.IsControllersPoppedOut;
    public bool IsMetarPoppedOut => _data.IsMetarPoppedOut;

    /// <summary>
    /// The extra Ground View windows that were open at shutdown (ordinals always ≥ 2 — the docked view is the implicit
    /// #1). Each ordinal keys its own window geometry ("GroundView#2") and its own per-scenario view settings
    /// ("{scenarioId}#2"); the airport is the base the window was opened on.
    /// </summary>
    public IReadOnlyList<SavedExtraView> ExtraGroundViews => _data.ExtraGroundViews;

    /// <summary>Persists which extra Ground View windows are open; a no-op when the set is unchanged.</summary>
    public void SetExtraGroundViews(IReadOnlyList<SavedExtraView> views)
    {
        if (_data.ExtraGroundViews.SequenceEqual(views))
        {
            return;
        }

        _data.ExtraGroundViews = [.. views];
        Save();
    }

    public bool IsVStripsPoppedOut => _data.IsVStripsPoppedOut;
    public bool IsVTdlsPoppedOut => _data.IsVTdlsPoppedOut;

    /// <summary>
    /// The vTDLS theme: follow the app theme, or a fixed Light or Dark set in Settings or by the Facility Menu's Dark Mode
    /// toggle. An unknown stored value reads as <see cref="TdlsThemeMode.FollowApp"/>.
    /// </summary>
    public TdlsThemeMode TdlsTheme => Enum.TryParse(_data.TdlsTheme, ignoreCase: true, out TdlsThemeMode mode) ? mode : TdlsThemeMode.FollowApp;

    public void SetTdlsTheme(TdlsThemeMode mode)
    {
        if (TdlsTheme == mode)
        {
            return;
        }
        _data.TdlsTheme = mode.ToString();
        Save();
    }

    public bool IsTerminalPoppedOut => _data.IsTerminalPoppedOut;
    public bool ShowOnlyActiveAircraft => _data.ShowOnlyActiveAircraft;
    public bool ShowTimelineBar => _data.ShowTimelineBar;

    /// <summary>Whether the Timeline Bar's replay shows a bubble at each aircraft a replayed command goes to.</summary>
    public bool ShowReplayCommandBubbles => _data.ShowReplayCommandBubbles;
    public bool DataGridAlternatingRowColor => _data.DataGridAlternatingRowColor;
    public string? LastScenarioFolder => _data.LastScenarioFolder;

    /// <summary>
    /// The layout override files the Load Scenario window last loaded with, each with the airport it overrides; the window
    /// pre-fills its picker with them. Empty until a load with the window remembers some.
    /// </summary>
    public IReadOnlyList<LayoutOverrideFile> LayoutOverrideFiles => _data.LayoutOverrideFiles;

    /// <summary>The ARTCC last picked in the Scenario Editor's selector; never the room ARTCC (<see cref="ArtccId"/>).</summary>
    public string? ScenarioEditorLastArtcc => _data.ScenarioEditorLastArtcc;

    /// <summary>The folder the spawn planner last loaded or saved a plan in; null until it has.</summary>
    public string? SpawnPlannerLastFolder => _data.SpawnPlannerLastFolder;

    /// <summary>The Scenario Metrics window's rate-per-interval bucket width in minutes; 5 until the window changes it.</summary>
    public int ScenarioMetricsIntervalMinutes => _data.ScenarioMetricsIntervalMinutes;

    /// <summary>The Scenario Metrics cards the window hides, by card title; empty until the window hides one.</summary>
    public IReadOnlyList<string> ScenarioMetricsHiddenCards => _data.ScenarioMetricsHiddenCards;

    /// <summary>The N-number finder's radius around the primary airport until the window or Settings changes it, NM.</summary>
    public const int NNumberFinderDefaultRadiusNm = 25;

    /// <summary>The smallest N-number finder radius kept, NM.</summary>
    public const int NNumberFinderMinRadiusNm = 1;

    /// <summary>The largest N-number finder radius kept, NM.</summary>
    public const int NNumberFinderMaxRadiusNm = 250;

    /// <summary>The N-number finder's row limit until the window or Settings changes it.</summary>
    public const int NNumberFinderDefaultMaxRows = 400;

    /// <summary>The smallest N-number finder row limit kept.</summary>
    public const int NNumberFinderMinRows = 1;

    /// <summary>The largest N-number finder row limit kept.</summary>
    public const int NNumberFinderMaxRowsLimit = 2000;

    /// <summary>
    /// The N-number finder's radius around the primary airport, NM; 25 until the window or Settings changes it. Read clamped to
    /// 1 to 250, as a file read whole is not clamped as it loads.
    /// </summary>
    public int NNumberFinderRadiusNm => Math.Clamp(_data.NNumberFinderRadiusNm, NNumberFinderMinRadiusNm, NNumberFinderMaxRadiusNm);

    /// <summary>The most rows the N-number finder lists; 400 until the window or Settings changes it. Read clamped to 1 to 2000.</summary>
    public int NNumberFinderMaxRows => Math.Clamp(_data.NNumberFinderMaxRows, NNumberFinderMinRows, NNumberFinderMaxRowsLimit);

    /// <summary>Whether the N-number finder hides helicopters; true until the window or Settings changes it.</summary>
    public bool NNumberFinderExcludeHelicopters => _data.NNumberFinderExcludeHelicopters;

    /// <summary>The Scenario Editor aircraft grid's column order, widths and sort; null until the grid saved one.</summary>
    public SavedGridLayout? ScenarioEditorAircraftGrid => _data.ScenarioEditorAircraftGrid;

    /// <summary>The position/airport the last live session was opened at; the picker pre-selects it.</summary>
    public LiveSessionChoice? LastLiveSession => _data.LastLiveSession;
    public string? LastWeatherFolder => _data.LastWeatherFolder;
    public IReadOnlyList<MacroDefinition> Macros => _macros;

    /// <summary>
    /// Overrides where CRC alias files are read from. Null auto-detects the installed CRC's
    /// <c>Aliases</c> folder — see <see cref="CrcAliasStore.ResolveDirectory" />.
    /// </summary>
    public string? CrcAliasDirectory => _data.CrcAliasDirectory;

    /// <summary>
    /// The YAAT source checkout the Airport Editor's Write sidecar writes airport sidecars into, or null when none is
    /// chosen (see <see cref="Yaat.Sim.Authoring.YaatCheckout"/>). A path on this machine, never in a settings bundle.
    /// </summary>
    public string? SidecarCheckoutFolder => _data.SidecarCheckoutFolder;

    public bool ValidateDctFixes => _data.ValidateDctFixes;

    /// <summary>The surface an ERAM block's altitude, heading or speed click opens. Default <see cref="ScopeFieldMenuStyle.Tabbed"/>.</summary>
    public ScopeFieldMenuStyle ScopeFieldMenuStyle =>
        (Enum.TryParse<ScopeFieldMenuStyle>(_data.ScopeFieldMenuStyle, out ScopeFieldMenuStyle style) && Enum.IsDefined(style))
            ? style
            : ScopeFieldMenuStyle.Tabbed;

    /// <summary>
    /// Whether a click on a STARS block's altitude, speed, beacon or line-3 field opens a pick menu, in the
    /// <see cref="ScopeFieldMenuStyle"/>; off, as in CRC's STARS, it only selects the track. Default off.
    /// </summary>
    public bool ScopeStarsFieldMenus => _data.ScopeStarsFieldMenus;

    /// <summary>The highest CRC STARS text size (the ladder runs 0 to this).</summary>
    public const int MaxStarsScopeTextSize = 6;

    /// <summary>The highest CRC ERAM text size (the ladder runs 0 to this).</summary>
    public const int MaxEramScopeTextSize = 4;

    /// <summary>CRC's default STARS text size.</summary>
    public const int DefaultStarsScopeTextSize = 2;

    /// <summary>CRC's default ERAM text size.</summary>
    public const int DefaultEramScopeTextSize = 1;

    /// <summary>How a Scope draws STARS datablock text. Default <see cref="ScopeTextStyle.Compact"/>.</summary>
    public ScopeTextStyle StarsScopeTextStyle => ParseScopeTextStyle(_data.StarsScopeTextStyle);

    /// <summary>The CRC STARS text size (0-6) realistic STARS text draws at. Default 2.</summary>
    public int StarsScopeTextSize => Math.Clamp(_data.StarsScopeTextSize, 0, MaxStarsScopeTextSize);

    /// <summary>How a Scope draws ERAM datablock text. Default <see cref="ScopeTextStyle.Compact"/>.</summary>
    public ScopeTextStyle EramScopeTextStyle => ParseScopeTextStyle(_data.EramScopeTextStyle);

    /// <summary>The CRC ERAM text size (0-4) realistic ERAM text draws at. Default 1.</summary>
    public int EramScopeTextSize => Math.Clamp(_data.EramScopeTextSize, 0, MaxEramScopeTextSize);

    private static ScopeTextStyle ParseScopeTextStyle(string stored) =>
        (Enum.TryParse<ScopeTextStyle>(stored, out ScopeTextStyle style) && Enum.IsDefined(style)) ? style : ScopeTextStyle.Compact;

    /// <summary>
    /// The column the last command sent or staged from an ERAM field menu came from, which a tabbed menu opens on. Default
    /// <see cref="ScopeFieldMenuMode.Eram"/>.
    /// </summary>
    public ScopeFieldMenuMode ScopeFieldMenuLastMode =>
        (Enum.TryParse<ScopeFieldMenuMode>(_data.ScopeFieldMenuLastMode, out ScopeFieldMenuMode mode) && Enum.IsDefined(mode))
            ? mode
            : ScopeFieldMenuMode.Eram;

    public bool FlashNoLandingClearance => _data.FlashNoLandingClearance;
    public bool ShowConflictAlerts => _data.ShowConflictAlerts;

    /// <summary>
    /// Instructor-only hint marking aircraft whose physical type differs from the filed flight-plan
    /// type: the radar datablock tints the type token amber. Default on — the student's scope shows the
    /// filed type either way, so nothing else reveals it. The Aircraft List's Filed column is independent
    /// of this flag; hide it through the column chooser like any other column.
    /// </summary>
    public bool ShowTypeMismatchHints => _data.ShowTypeMismatchHints;

    /// <summary>
    /// Whether the context menus draw their quick commands as icon strips (the aircraft menu's, the radar point menu's and
    /// a delayed spawn's release strip). Off lists them as text rows instead. Default on.
    /// </summary>
    public bool ShowQuickCommandIcons => _data.ShowQuickCommandIcons;

    /// <summary>The interface theme; an unknown stored value reads as <see cref="AppThemeMode.Dark"/>.</summary>
    public AppThemeMode AppTheme => Enum.TryParse(_data.AppTheme, ignoreCase: true, out AppThemeMode mode) ? mode : AppThemeMode.Dark;

    public bool ShowAtpa => _data.ShowAtpa;
    public bool ShowSpeechBubbles => _data.ShowSpeechBubbles;
    public double SpeechBubbleDurationMultiplier => Math.Clamp(_data.SpeechBubbleDurationMultiplier, 0.25, 4.0);
    public bool ShowWarningSpeechBubbles => _data.ShowWarningSpeechBubbles;
    public bool SpeechBubblesStayUntilClicked => _data.SpeechBubblesStayUntilClicked;
    public bool AlwaysShowGroundBubblesOnRadar => _data.AlwaysShowGroundBubblesOnRadar;
    public bool SyncStudentDatablockColors => _data.SyncStudentDatablockColors;
    public bool MarkStudentLimitedDatablocks => _data.MarkStudentLimitedDatablocks;
    public bool SyncStudentLeaderDirection => _data.SyncStudentLeaderDirection;
    public double TpaConeHalfAngleDegrees => _data.TpaConeHalfAngleDegrees;
    public double ScrollSensitivity => Math.Clamp(_data.ScrollSensitivity, ScrollSensitivityMin, ScrollSensitivityMax);
    public bool AutoClearedToLandGnd => _data.AutoClearedToLandGnd;
    public bool AutoClearedToLandTwr => _data.AutoClearedToLandTwr;
    public bool AutoClearedToLandApp => _data.AutoClearedToLandApp;
    public bool AutoClearedToLandCtr => _data.AutoClearedToLandCtr;

    /// <summary>Which runway crossings a new session pre-clears: the Scenario defaults choice the session flyout starts from.</summary>
    public AutoCrossRunwayMode AutoCrossRunwayMode =>
        (Enum.TryParse<AutoCrossRunwayMode>(_data.AutoCrossRunwayMode, out AutoCrossRunwayMode mode) && Enum.IsDefined(mode))
            ? mode
            : AutoCrossRunwayMode.Off;
    public bool AutoPullUpToParallel => _data.AutoPullUpToParallel;

    /// <summary>The automatic go-arounds a new session lets pilots fly: the Scenario defaults choice the session flyout starts from.</summary>
    public AutoGoAroundReasons AutoGoArounds =>
        AutoGoAroundReasonsExtensions.TryParse(_data.AutoGoArounds, out AutoGoAroundReasons reasons) ? reasons : AutoGoAroundReasonsExtensions.All;
    public bool RunScenarioStripMoves => _data.RunScenarioStripMoves;
    public bool AutoRejectTakeoffOnOccupiedRunway => _data.AutoRejectTakeoffOnOccupiedRunway;
    public bool AutoArrivalSpacingOnOccupiedRunwayGnd => _data.AutoArrivalSpacingOnOccupiedRunwayGnd;
    public bool AutoArrivalSpacingOnOccupiedRunwayTwr => _data.AutoArrivalSpacingOnOccupiedRunwayTwr;
    public bool SoloTrainingMode => _data.SoloTrainingMode;
    public int SoloParkingInitialCallupRatePercent => Math.Clamp(_data.SoloParkingInitialCallupRatePercent, 0, 200);
    public int SoloArrivalGeneratorRatePercent => Math.Clamp(_data.SoloArrivalGeneratorRatePercent, 0, 100);
    public int SoloGoAroundProbabilityPercent => Math.Clamp(_data.SoloGoAroundProbabilityPercent, 0, 100);

    /// <summary>Whether a new solo session's traffic advisories start with the true values or leave them for the student.</summary>
    public SoloAdvisoryPrefill SoloAdvisoryPrefill =>
        (Enum.TryParse<SoloAdvisoryPrefill>(_data.SoloAdvisoryPrefill, out SoloAdvisoryPrefill prefill) && Enum.IsDefined(prefill))
            ? prefill
            : SoloAdvisoryPrefill.TrueValues;

    /// <summary>Whether a new solo session grades a traffic advisory part by part as the student types it.</summary>
    public bool SoloAdvisoryLiveCheck => _data.SoloAdvisoryLiveCheck;
    public bool RpoShowPilotSpeech => _data.RpoShowPilotSpeech;

    /// <summary>The shipped sound the SAY cue plays out of the box.</summary>
    public const string SoundCueSayDefault = "say-soft-tap";

    /// <summary>The shipped sound the WRN cue plays out of the box.</summary>
    public const string SoundCueWarningDefault = "wrn-low-chime";

    /// <summary>The shared cue volume out of the box, 0-100.</summary>
    public const int SoundCueVolumeDefault = 60;

    /// <summary>Whether a SAY or pilot-speech entry that is not spoken aloud plays a sound.</summary>
    public bool SoundCueSayEnabled => _data.SoundCueSayEnabled;

    /// <summary>The SAY cue's sound: a shipped sound id, or "custom" for <see cref="SoundCueSayFile"/>.</summary>
    public string SoundCueSaySound => string.IsNullOrEmpty(_data.SoundCueSaySound) ? SoundCueSayDefault : _data.SoundCueSaySound;

    /// <summary>The user's own WAV file for the SAY cue, or null.</summary>
    public string? SoundCueSayFile => _data.SoundCueSayFile;

    /// <summary>Whether a WRN entry plays a sound.</summary>
    public bool SoundCueWarningEnabled => _data.SoundCueWarningEnabled;

    /// <summary>The WRN cue's sound: a shipped sound id, or "custom" for <see cref="SoundCueWarningFile"/>.</summary>
    public string SoundCueWarningSound => string.IsNullOrEmpty(_data.SoundCueWarningSound) ? SoundCueWarningDefault : _data.SoundCueWarningSound;

    /// <summary>The user's own WAV file for the WRN cue, or null.</summary>
    public string? SoundCueWarningFile => _data.SoundCueWarningFile;

    /// <summary>The shared volume of both cues, 0-100.</summary>
    public int SoundCueVolume => Math.Clamp(_data.SoundCueVolume, 0, 100);

    public bool PilotVoiceEnabled => _data.PilotVoiceEnabled;
    public int PilotVoiceVolume => Math.Clamp(_data.PilotVoiceVolume, 0, 100);
    public bool PilotVoiceRadioFxEnabled => _data.PilotVoiceRadioFxEnabled;
    public double PilotVoiceSpeechRate => Math.Clamp(_data.PilotVoiceSpeechRate, PilotVoiceSpeechRateMin, PilotVoiceSpeechRateMax);

    /// <summary>Lowest selectable solo pilot voice speaking rate.</summary>
    public const double PilotVoiceSpeechRateMin = 0.75;

    /// <summary>Highest selectable solo pilot voice speaking rate.</summary>
    public const double PilotVoiceSpeechRateMax = 1.5;

    /// <summary>Shipped default solo pilot voice speaking rate; 1.0 is the voice's natural pace.</summary>
    public const double PilotVoiceSpeechRateDefault = 1.1;

    public bool GetAutoClearedToLand(string? positionType)
    {
        return positionType?.ToUpperInvariant() switch
        {
            "GND" => AutoClearedToLandGnd,
            "TWR" => AutoClearedToLandTwr,
            "APP" => AutoClearedToLandApp,
            "CTR" => AutoClearedToLandCtr,
            _ => true,
        };
    }

    /// <summary>
    /// Auto arrival spacing per student position type. The simulated approach controller doing the spacing only
    /// exists while the student works a position below it, so APP and CTR read false — a student on either is the
    /// approach controller. An unrecognized type, or none at all (an RPO-only room), reads the tower value.
    /// </summary>
    public bool GetAutoArrivalSpacingOnOccupiedRunway(string? positionType)
    {
        return positionType?.ToUpperInvariant() switch
        {
            "GND" => AutoArrivalSpacingOnOccupiedRunwayGnd,
            "TWR" => AutoArrivalSpacingOnOccupiedRunwayTwr,
            "APP" or "CTR" => false,
            _ => AutoArrivalSpacingOnOccupiedRunwayTwr,
        };
    }

    // MVA altitude-hint default per student position type: each scenario load seeds the live Radar toggle
    // from the matching value. Approach/Center vector aircraft against the MVA, so default on; Ground/Tower
    // do not, so default off. An unrecognized position type defaults off (no hint until toggled).
    public bool MvaHintDefaultGnd => _data.MvaHintDefaultGnd;
    public bool MvaHintDefaultTwr => _data.MvaHintDefaultTwr;
    public bool MvaHintDefaultApp => _data.MvaHintDefaultApp;
    public bool MvaHintDefaultCtr => _data.MvaHintDefaultCtr;

    public bool GetMvaHintDefault(string? positionType)
    {
        return positionType?.ToUpperInvariant() switch
        {
            "GND" => MvaHintDefaultGnd,
            "TWR" => MvaHintDefaultTwr,
            "APP" => MvaHintDefaultApp,
            "CTR" => MvaHintDefaultCtr,
            _ => false,
        };
    }

    /// <summary>
    /// User-managed saved window layouts. Restored on demand via the
    /// View → Layout menu; the list is not auto-applied at startup.
    /// Ordered as the user last sorted them (by-name for now; insertion order otherwise).
    /// </summary>
    public IReadOnlyList<SavedLayout> Layouts => _data.Layouts;

    /// <summary>
    /// Adds a new layout, or replaces an existing one with the same name (case-insensitive).
    /// Sorts by name afterwards so the menu order is stable.
    /// </summary>
    public void SaveLayout(SavedLayout layout)
    {
        string name = layout.Name.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        layout.Name = name;
        int existingIndex = _data.Layouts.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            // Preserve CreatedUtc across overwrites; only bump ModifiedUtc.
            layout.CreatedUtc = _data.Layouts[existingIndex].CreatedUtc;
            layout.ModifiedUtc = DateTime.UtcNow;
            _data.Layouts[existingIndex] = layout;
        }
        else
        {
            if (layout.CreatedUtc == default)
            {
                layout.CreatedUtc = DateTime.UtcNow;
            }
            layout.ModifiedUtc = DateTime.UtcNow;
            _data.Layouts.Add(layout);
        }

        _data.Layouts.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Save();
        RaiseLayoutsChanged();
    }

    public void DeleteLayout(string name)
    {
        int removed = _data.Layouts.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            if (string.Equals(_data.LoadedLayoutName, name, StringComparison.OrdinalIgnoreCase))
            {
                _data.LoadedLayoutName = null;
            }

            Save();
            RaiseLayoutsChanged();
        }
    }

    /// <summary>Returns true on rename, false when oldName not found or newName collides with another layout.</summary>
    public bool RenameLayout(string oldName, string newName)
    {
        string trimmed = newName.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        SavedLayout? existing = _data.Layouts.FirstOrDefault(p => string.Equals(p.Name, oldName, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return false;
        }

        if (!string.Equals(oldName, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            // Collision: a different layout already uses the target name.
            bool collision = _data.Layouts.Any(p => p != existing && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (collision)
            {
                return false;
            }
        }

        if (string.Equals(_data.LoadedLayoutName, oldName, StringComparison.OrdinalIgnoreCase))
        {
            _data.LoadedLayoutName = trimmed;
        }

        existing.Name = trimmed;
        existing.ModifiedUtc = DateTime.UtcNow;
        _data.Layouts.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        Save();
        RaiseLayoutsChanged();
        return true;
    }

    public SavedLayout? GetLayout(string name) => _data.Layouts.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The layout last applied by name, saved or updated from the current arrangement, while a saved layout has that
    /// name; null when none is loaded or it is gone. Kept on this machine only: it never travels in a settings bundle.
    /// </summary>
    public string? LoadedLayoutName => (_data.LoadedLayoutName is { } name) ? GetLayout(name)?.Name : null;

    /// <summary>
    /// Records the loaded layout, saves, and raises <see cref="LayoutsChanged"/>; does nothing when it is already the
    /// stored name, so re-applying the same layout writes nothing.
    /// </summary>
    public void SetLoadedLayout(string name)
    {
        if (string.Equals(_data.LoadedLayoutName, name, StringComparison.Ordinal))
        {
            return;
        }

        _data.LoadedLayoutName = name;
        Save();
        RaiseLayoutsChanged();
    }

    /// <summary>Raised after the Layouts collection changes (add/delete/rename) so the View menu can re-populate.</summary>
    public event Action? LayoutsChanged;

    /// <summary>Called by the public mutators above after Save(). Lets MainWindow refresh its menu.</summary>
    private void RaiseLayoutsChanged() => LayoutsChanged?.Invoke();

    /// <summary>
    /// Ids of the currently loaded named favorite sets, in load order; their place on the bar comes from
    /// <see cref="FavoriteSetOrder"/>.
    /// </summary>
    public IReadOnlyList<string> LoadedFavoriteSetIds => _data.LoadedFavoriteSetIds;

    /// <summary>
    /// The bar order of the favorite sets as stored: slot tokens of <see cref="FavoriteSetOrdering"/> and named-set
    /// ids, loaded or not. Read through <see cref="FavoriteSetOrdering.Normalize"/>, never trusted as is.
    /// </summary>
    public IReadOnlyList<string> FavoriteSetOrder => _data.FavoriteSetOrder;

    /// <summary>
    /// Whether the Global favorite set shows on the bar; off hides it as an unloaded named set is hidden. On by default,
    /// and a preferences file written before the switch existed reads as on.
    /// </summary>
    public bool ShowGlobalFavoriteSet => _data.ShowGlobalFavoriteSet;
    public int FavoritePanelColumns => Math.Clamp(_data.FavoritePanelColumns, 1, 20);
    public IReadOnlyList<RecentScenario> RecentScenarios => _data.RecentScenarios;
    public IReadOnlyList<RecentWeather> RecentWeatherFiles => _data.RecentWeatherFiles;
    public string AircraftSelectKey => _data.AircraftSelectKey;
    public string FocusInputKey => _data.FocusInputKey;
    public string TakeControlKey => _data.TakeControlKey;
    public string QuickBookmarkKey => _data.QuickBookmarkKey;

    /// <summary>The Radar dialect key as stored: empty while the user has not set it, when <see cref="DialectKey"/> computes it.</summary>
    public string DialectKeySetting => _data.RadarDialectKey;

    /// <summary>
    /// The Radar dialect key in effect, which types the STARS delta or the ERAM clear-weather marker: the key the user set, else
    /// the bare backtick unless another YAAT key holds the bare backtick, when it is Ctrl+backtick.
    /// </summary>
    public string DialectKey => EffectiveDialectKey(_data.RadarDialectKey, DialectKeyOthers);

    /// <summary>Every other configurable key, which the dialect key's default steps aside for.</summary>
    internal IReadOnlyList<string> DialectKeyOthers =>
        [
            AircraftSelectKey,
            FocusInputKey,
            TakeControlKey,
            QuickBookmarkKey,
            PopOutAircraftListKey,
            PopOutGroundViewKey,
            PopOutRadarViewKey,
            PopOutTerminalKey,
            PopOutControllersKey,
            PopOutMetarKey,
            FavoritesBarKey,
            OpenSettingsKey,
            PttKey,
        ];

    /// <summary>
    /// The dialect key a stored <paramref name="setting"/> gives beside <paramref name="otherKeys"/>, the other YAAT keys:
    /// the setting when set, else the bare backtick, or Ctrl+backtick while one of the other keys is the bare backtick.
    /// </summary>
    /// <param name="setting">The stored dialect key, empty while unset.</param>
    /// <param name="otherKeys">Every other configurable key.</param>
    /// <returns>The key in <see cref="UserPreferences"/> form, e.g. <c>"Ctrl+OemTilde"</c>.</returns>
    public static string EffectiveDialectKey(string setting, IEnumerable<string> otherKeys) =>
        (setting.Length > 0) ? setting
        : otherKeys.Any(HoldsBareBacktick) ? "Ctrl+OemTilde"
        : "OemTilde";

    private static bool HoldsBareBacktick(string keybind) =>
        KeybindHelper.ParseKeybind(keybind, out Key key, out KeyModifiers modifiers) && (key == Key.OemTilde) && (modifiers == KeyModifiers.None);

    public string PopOutAircraftListKey => _data.PopOutAircraftListKey;
    public string PopOutGroundViewKey => _data.PopOutGroundViewKey;
    public string PopOutRadarViewKey => _data.PopOutRadarViewKey;
    public string PopOutTerminalKey => _data.PopOutTerminalKey;
    public string PopOutControllersKey => _data.PopOutControllersKey;
    public string PopOutMetarKey => _data.PopOutMetarKey;
    public string FavoritesBarKey => _data.FavoritesBarKey;
    public string OpenSettingsKey => _data.OpenSettingsKey;

    /// <summary>When true, activating any YAAT window raises all YAAT windows above other apps (CRC-style group raise).</summary>
    public bool RaiseWindowsTogether => _data.RaiseWindowsTogether;

    /// <summary>When true, the Import / Export hub saves every setting to a backup before each import.</summary>
    public bool BackUpSettingsBeforeImport => _data.BackUpSettingsBeforeImport;

    /// <summary>When true, the scenario being run is published to Discord as the user's rich-presence status.</summary>
    public bool DiscordRichPresenceEnabled => _data.DiscordRichPresenceEnabled;

    /// <summary>When true, the terminal pane is emptied when a scenario load starts in the room and when the scenario restarts.</summary>
    public bool ClearTerminalOnScenarioLoad => _data.ClearTerminalOnScenarioLoad;

    /// <summary>
    /// When true, the favorites bar is shown (in the main window when the Terminal is docked, in the Terminal window when it
    /// is popped out).
    /// </summary>
    public bool ShowFavoritesBar => _data.ShowFavoritesBar;

    /// <summary>When true, the pop-out Favorites Panel window was open at last shutdown and is reopened on the next launch.</summary>
    public bool IsFavoritesPanelOpen => _data.IsFavoritesPanelOpen;

    /// <summary>When true, the Rundowns window was open at last shutdown and is reopened on the next launch.</summary>
    public bool IsRundownsWindowOpen => _data.IsRundownsWindowOpen;
    public bool SpeechEnabled => _data.SpeechEnabled;
    public string WhisperModelSize => _data.WhisperModelSize;
    public string LlmModelPath => _data.LlmModelPath;
    public int LlmGpuLayers => _data.LlmGpuLayers;
    public string PttKey => _data.PttKey;
    public string AudioInputDevice => _data.AudioInputDevice;
    public string AudioOutputDevice => _data.AudioOutputDevice;
    public bool AutoFocusInputAfterSpeech => _data.AutoFocusInputAfterSpeech;
    public HashSet<TerminalEntryKind> HiddenTerminalKinds { get; private set; } = [];
    public bool GroundShowRunwayLabels => _data.GroundShowRunwayLabels;
    public bool GroundShowTaxiwayLabels => _data.GroundShowTaxiwayLabels;
    public GroundFilterMode GroundShowHoldShort => (GroundFilterMode)_data.GroundShowHoldShort;
    public GroundFilterMode GroundShowParking => (GroundFilterMode)_data.GroundShowParking;
    public GroundFilterMode GroundShowSpot => (GroundFilterMode)_data.GroundShowSpot;
    public bool GroundShowAdwMarkings => _data.GroundShowAdwMarkings;
    public bool GroundShowTaxiRouteOnHover => _data.GroundShowTaxiRouteOnHover;
    public bool GroundShowAllTaxiRoutes => _data.GroundShowAllTaxiRoutes;
    public DatablockDeconflictMode GroundDeconflictMode => (DatablockDeconflictMode)_data.GroundDeconflictMode;
    public DatablockDeconflictMode RadarDeconflictMode => (DatablockDeconflictMode)_data.RadarDeconflictMode;
    public bool GroundPanZoomLocked => _data.GroundPanZoomLocked;
    public bool GroundHideDataBlocksByDefault => _data.GroundHideDataBlocksByDefault;
    public bool GroundShowSatelliteImage => _data.GroundShowSatelliteImage;
    public int GroundSatelliteImageBrightness => _data.GroundSatelliteImageBrightness;
    public bool AirportEditorShowImagery => _data.AirportEditorShowImagery;
    public int AirportEditorImageryBrightness => _data.AirportEditorImageryBrightness;

    /// <summary>Gets the Airport Editor's snap distance in feet, 0 to <see cref="AirportEditorSnapThresholdMaxFt"/>; 0 turns snapping off.</summary>
    public int AirportEditorSnapThresholdFt => _data.AirportEditorSnapThresholdFt;

    /// <summary>Gets whether the Airport Editor snaps to taxiway vertices.</summary>
    public bool AirportEditorSnapTaxiwayVertices => _data.AirportEditorSnapTaxiwayVertices;

    /// <summary>Gets whether the Airport Editor snaps to runway vertices.</summary>
    public bool AirportEditorSnapRunwayVertices => _data.AirportEditorSnapRunwayVertices;

    /// <summary>Gets whether the Airport Editor snaps to parking positions.</summary>
    public bool AirportEditorSnapParking => _data.AirportEditorSnapParking;

    /// <summary>Gets whether the Airport Editor snaps to spots.</summary>
    public bool AirportEditorSnapSpot => _data.AirportEditorSnapSpot;

    /// <summary>Gets whether the Airport Editor snaps to helipads.</summary>
    public bool AirportEditorSnapHelipad => _data.AirportEditorSnapHelipad;

    /// <summary>Gets the Airport Editor's snap distance and target kinds as the snap engine takes them.</summary>
    public SnapOptions AirportEditorSnapOptions =>
        new(
            _data.AirportEditorSnapThresholdFt,
            _data.AirportEditorSnapTaxiwayVertices,
            _data.AirportEditorSnapRunwayVertices,
            _data.AirportEditorSnapParking,
            _data.AirportEditorSnapSpot,
            _data.AirportEditorSnapHelipad
        );
    public bool GroundShowVideoMapOverlay => _data.GroundShowVideoMapOverlay;
    public int GroundVideoMapOverlayBrightness => _data.GroundVideoMapOverlayBrightness;
    public bool GroundShowYaatLayout => _data.GroundShowYaatLayout;
    public int GroundYaatLayoutBrightness => _data.GroundYaatLayoutBrightness;
    public bool AssignmentTintEnabled => _data.AssignmentTintEnabled;
    public string AssignmentTintColor => _data.AssignmentTintColor;
    public bool UnassignedTintEnabled => _data.UnassignedTintEnabled;
    public string UnassignedTintColor => _data.UnassignedTintColor;
    public bool OtherRpoTintEnabled => _data.OtherRpoTintEnabled;
    public string OtherRpoTintColor => _data.OtherRpoTintColor;
    public string SelectedColor => _data.SelectedColor;

    public GroundColorScheme GroundColors =>
        new(
            _data.GroundBackgroundColor,
            _data.GroundTaxiwayColor,
            _data.GroundTaxiLabelColor,
            _data.GroundRampEdgeColor,
            _data.GroundHoldShortColor,
            _data.GroundRunwayFillColor,
            _data.GroundRunwayOutlineColor,
            _data.GroundAircraftColor,
            _data.GroundDatablockTextColor,
            _data.GroundBrightness
        );

    public TerminalColorScheme TerminalColors =>
        new(
            _data.TerminalCommandColor,
            _data.TerminalResponseColor,
            _data.TerminalSystemColor,
            _data.TerminalSayColor,
            _data.TerminalPilotSpeechColor,
            _data.TerminalWarningColor,
            _data.TerminalErrorColor,
            _data.TerminalChatColor,
            _data.TerminalTdlsColor,
            _data.TerminalStripColor,
            _data.TerminalControllerSayColor,
            _data.TerminalWhyColor
        );

    /// <summary>Raised after <see cref="SetTerminalColors"/> persists; subscribers refresh terminal styling.</summary>
    public event Action? TerminalColorsChanged;

    public string SignatureHelpPlacement => _data.SignatureHelpPlacement;
    public bool AutoExpandSuggestionOnEnter => _data.AutoExpandSuggestionOnEnter;
    public int DataGridFontSize => _data.DataGridFontSize;
    public int RadarDatablockFontSize => _data.RadarDatablockFontSize;
    public int RadarFlyoutFontSize => _data.RadarFlyoutFontSize;
    public int GroundDatablockFontSize => _data.GroundDatablockFontSize;
    public int GroundLabelFontSize => _data.GroundLabelFontSize;
    public int TerminalFontSize => _data.TerminalFontSize;

    /// <summary>Which timestamp the terminal shows per line. Defaults to wall-clock for legacy data.</summary>
    public TerminalTimestampMode TerminalTimestampMode =>
        Enum.TryParse<TerminalTimestampMode>(_data.TerminalTimestampMode, out TerminalTimestampMode mode) ? mode : TerminalTimestampMode.WallClock;

    /// <summary>How the Aircraft List treats live-traffic shadows. Defaults to listing them.</summary>
    public LiveTrafficListFilter LiveTrafficListFilter =>
        Enum.TryParse<LiveTrafficListFilter>(_data.LiveTrafficListFilter, out LiveTrafficListFilter filter) ? filter : LiveTrafficListFilter.All;

    /// <summary>GPU rendering backend override (macOS only). Defaults to <see cref="RendererMode.Auto"/>.</summary>
    public RendererMode RendererMode => Enum.TryParse<RendererMode>(_data.RendererMode, out RendererMode renderer) ? renderer : RendererMode.Auto;

    /// <summary>Where speech recognition runs. Defaults to <see cref="SttDevice.Cpu"/>, as does an unrecognised stored value.</summary>
    public SttDevice SttDevice => Enum.TryParse<SttDevice>(_data.SttDevice, out SttDevice device) ? device : SttDevice.Cpu;

    /// <summary>
    /// Which speech-recognition model transcribes. Defaults to <see cref="SttEngine.RasrV2Fp32"/>, as does a missing or
    /// unrecognised stored value.
    /// </summary>
    public SttEngine SttEngine => Enum.TryParse<SttEngine>(_data.SttEngine, out SttEngine engine) ? engine : SttEngine.RasrV2Fp32;

    /// <summary>
    /// How speech recognition trades accuracy against latency. Defaults to <see cref="SttMode.Accurate"/>, as does a missing or
    /// unrecognised stored value.
    /// </summary>
    public SttMode SttMode => Enum.TryParse<SttMode>(_data.SttMode, out SttMode mode) ? mode : SttMode.Accurate;

    /// <summary>
    /// How far the VFR-only command set opens up for IFR aircraft. Defaults to
    /// <see cref="Sim.Commands.VfrCommandsForIfr.EnterFinalOnly"/> so <c>EF</c> works on an IFR
    /// arrival flying a visual without cancelling IFR first.
    /// </summary>
    public VfrCommandsForIfr VfrCommandsForIfr =>
        Enum.TryParse<VfrCommandsForIfr>(_data.VfrCommandsForIfr, out VfrCommandsForIfr mode) ? mode : VfrCommandsForIfr.EnterFinalOnly;

    public int InterfaceFontSize => _data.InterfaceFontSize;
    public int StripsZoomPercent => _data.StripsZoomPercent;
    public int TdlsZoomPercent => _data.TdlsZoomPercent;

    /// <summary>The STARS DCB's scale in percent, 50-300 in 10 % steps; 100 draws it at its own size.</summary>
    public int StarsDcbScalePercent => _data.StarsDcbScalePercent;

    /// <summary>The ERAM Master Toolbar's scale in percent, 50-300 in 10 % steps; 100 draws it at its own size.</summary>
    public int EramToolbarScalePercent => _data.EramToolbarScalePercent;

    /// <summary>The classic YAAT Scope bar's scale in percent, 50-300 in 10 % steps; 100 draws it at its own size.</summary>
    public int ScopeBarScalePercent => _data.ScopeBarScalePercent;

    /// <summary>The three Scope bar scales together.</summary>
    public ScopeBarScales BarScales => new(_data.StarsDcbScalePercent, _data.EramToolbarScalePercent, _data.ScopeBarScalePercent);

    /// <summary>
    /// Split layout of the student strips tab ("None" / "SideBySide" / "Stacked"); the enum lives in Yaat.Client so this
    /// stays a string.
    /// </summary>
    public string VStripsSplitMode => _data.VStripsSplitMode;

    /// <summary>Fraction of the split axis the first strips pane occupies.</summary>
    public double VStripsSplitRatio => _data.VStripsSplitRatio;

    /// <summary>The docked terminal's share of the main window's tabs + terminal height.</summary>
    public double TerminalSplitRatio => _data.TerminalSplitRatio;

    /// <summary>Raised when any font-size preference changes (debounced via the single Save call).</summary>
    public event Action? FontSizesChanged;

    /// <summary>Raised when the Scope's STARS or ERAM datablock text style or realistic size changes.</summary>
    public event Action? ScopeTextChanged;

    /// <summary>Raised when any of the three Scope bar scales changes, by a setter or a bundle import.</summary>
    public event Action? BarScalesChanged;

    public void SetSavedServers(IEnumerable<SavedServer> servers, string lastUsedUrl)
    {
        _data.SavedServers = [.. servers];
        _data.LastUsedServerUrl = lastUsedUrl.Trim();
        Save();
    }

    /// <summary>Sets how many backups of a working copy the scenario store keeps per scenario, clamped to 0 to 100.</summary>
    public void SetScenarioBackupsKept(int kept)
    {
        _data.ScenarioBackupsKept = Math.Clamp(kept, 0, ScenarioBackupsKeptMax);
        Save();
    }

    public void SetAutoAcceptSettings(bool enabled, int delaySeconds)
    {
        _data.AutoAcceptEnabled = enabled;
        _data.AutoAcceptDelaySeconds = Math.Clamp(delaySeconds, 0, 60);
        Save();
    }

    public void SetCommandRunDelay(int minSeconds, int maxSeconds)
    {
        int max = Math.Clamp(maxSeconds, 0, 60);
        _data.CommandRunDelayMaxSeconds = max;
        _data.CommandRunDelayMinSeconds = Math.Clamp(minSeconds, 0, max);
        Save();
    }

    public void SetAutoDeleteOverride(string value)
    {
        _data.AutoDeleteOverride = value;
        Save();
    }

    public void SetDepartureAutoDeleteDistanceNm(double? distanceNm)
    {
        _data.DepartureAutoDeleteDistanceNm = distanceNm;
        Save();
    }

    public void SetCommandScheme(CommandScheme scheme)
    {
        _commandScheme = scheme;
        _data.CommandScheme = ToSaved(scheme);
        Save();
    }

    public void SetUserInitials(string initials)
    {
        _data.UserInitials = initials.ToUpperInvariant();
        Save();
    }

    public void SetArtccId(string artccId)
    {
        _data.ArtccId = artccId.ToUpperInvariant().Trim();
        Save();
    }

    public void SetAdminSettings(bool isAdmin, string password)
    {
        _data.IsAdminMode = isAdmin;
        _data.AdminPassword = password;
        Save();
    }

    public void SetWindowGeometry(string windowName, SavedWindowGeometry geometry)
    {
        switch (windowName)
        {
            case "Main":
                _data.MainWindowGeometry = geometry;
                break;
            case "Settings":
                _data.SettingsWindowGeometry = geometry;
                break;
            case "Terminal":
                _data.TerminalWindowGeometry = geometry;
                break;
            case "GroundView":
                _data.GroundViewWindowGeometry = geometry;
                break;
            case "DataGrid":
                _data.DataGridWindowGeometry = geometry;
                break;
            default:
                _data.WindowGeometries[windowName] = geometry;
                break;
        }
        Save();
    }

    public void SetPoppedOut(string tabName, bool poppedOut)
    {
        bool current = tabName switch
        {
            "DataGrid" => _data.IsDataGridPoppedOut,
            "GroundView" => _data.IsGroundViewPoppedOut,
            "ScopeView" => _data.IsScopePoppedOut,
            "Controllers" => _data.IsControllersPoppedOut,
            "Metar" => _data.IsMetarPoppedOut,
            "VStrips" => _data.IsVStripsPoppedOut,
            "VTdls" => _data.IsVTdlsPoppedOut,
            "Terminal" => _data.IsTerminalPoppedOut,
            _ => poppedOut,
        };
        if (current == poppedOut)
        {
            return;
        }

        switch (tabName)
        {
            case "DataGrid":
                _data.IsDataGridPoppedOut = poppedOut;
                break;
            case "GroundView":
                _data.IsGroundViewPoppedOut = poppedOut;
                break;
            case "ScopeView":
                _data.IsScopePoppedOut = poppedOut;
                break;
            case "Controllers":
                _data.IsControllersPoppedOut = poppedOut;
                break;
            case "Metar":
                _data.IsMetarPoppedOut = poppedOut;
                break;
            case "VStrips":
                _data.IsVStripsPoppedOut = poppedOut;
                break;
            case "VTdls":
                _data.IsVTdlsPoppedOut = poppedOut;
                break;
            case "Terminal":
                _data.IsTerminalPoppedOut = poppedOut;
                break;
        }
        Save();
    }

    public void SetGridLayout(SavedGridLayout layout)
    {
        _data.GridLayout = layout;
        Save();
    }

    public void SetShowOnlyActiveAircraft(bool value)
    {
        _data.ShowOnlyActiveAircraft = value;
        Save();
    }

    public void SetDataGridAlternatingRowColor(bool value)
    {
        _data.DataGridAlternatingRowColor = value;
        Save();
    }

    public void SetShowTimelineBar(bool value)
    {
        _data.ShowTimelineBar = value;
        Save();
    }

    public void SetShowReplayCommandBubbles(bool value)
    {
        _data.ShowReplayCommandBubbles = value;
        Save();
    }

    public void SetLastLiveSession(LiveSessionChoice choice)
    {
        _data.LastLiveSession = choice;
        Save();
    }

    public void SetLastScenarioFolder(string? folder)
    {
        _data.LastScenarioFolder = folder;
        Save();
    }

    /// <summary>Remembers the layout override files a load from the Load Scenario window used.</summary>
    /// <param name="files">The files and their airports; an empty list forgets them.</param>
    public void SetLayoutOverrideFiles(IReadOnlyList<LayoutOverrideFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        _data.LayoutOverrideFiles = [.. files];
        Save();
    }

    /// <summary>Remembers the ARTCC picked in the Scenario Editor's selector.</summary>
    /// <param name="artccId">The ARTCC id, or null to forget it.</param>
    public void SetScenarioEditorLastArtcc(string? artccId)
    {
        _data.ScenarioEditorLastArtcc = artccId;
        Save();
    }

    /// <summary>Remembers the folder the spawn planner last loaded or saved a plan in.</summary>
    /// <param name="folder">The folder, or null to forget it.</param>
    public void SetSpawnPlannerLastFolder(string? folder)
    {
        _data.SpawnPlannerLastFolder = folder;
        Save();
    }

    /// <summary>Remembers the Scenario Metrics window's interval minutes, clamped to 1 to 120.</summary>
    /// <param name="minutes">The rate-per-interval bucket width, minutes.</param>
    public void SetScenarioMetricsIntervalMinutes(int minutes)
    {
        _data.ScenarioMetricsIntervalMinutes = Math.Clamp(minutes, ScenarioMetrics.MinimumIntervalMinutes, ScenarioMetrics.MaximumIntervalMinutes);
        Save();
    }

    /// <summary>Remembers the N-number finder's radius, clamped to 1 to 250 NM.</summary>
    /// <param name="radiusNm">The radius around the primary airport, NM.</param>
    public void SetNNumberFinderRadiusNm(int radiusNm)
    {
        _data.NNumberFinderRadiusNm = Math.Clamp(radiusNm, NNumberFinderMinRadiusNm, NNumberFinderMaxRadiusNm);
        Save();
    }

    /// <summary>Remembers the N-number finder's row limit, clamped to 1 to 2000.</summary>
    /// <param name="maxRows">The most rows the finder lists.</param>
    public void SetNNumberFinderMaxRows(int maxRows)
    {
        _data.NNumberFinderMaxRows = Math.Clamp(maxRows, NNumberFinderMinRows, NNumberFinderMaxRowsLimit);
        Save();
    }

    /// <summary>Remembers whether the N-number finder hides helicopters.</summary>
    /// <param name="exclude">True to hide them.</param>
    public void SetNNumberFinderExcludeHelicopters(bool exclude)
    {
        _data.NNumberFinderExcludeHelicopters = exclude;
        Save();
    }

    /// <summary>Remembers the Scenario Metrics cards the window hides.</summary>
    /// <param name="cards">The hidden cards' titles; an empty list shows every card.</param>
    public void SetScenarioMetricsHiddenCards(IReadOnlyList<string> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        _data.ScenarioMetricsHiddenCards = [.. cards];
        Save();
    }

    /// <summary>Remembers the Scenario Editor aircraft grid's layout: its column order, widths and sort.</summary>
    /// <param name="layout">The layout, or null to forget it.</param>
    public void SetScenarioEditorAircraftGrid(SavedGridLayout? layout)
    {
        _data.ScenarioEditorAircraftGrid = layout;
        Save();
    }

    public void SetLastWeatherFolder(string? folder)
    {
        _data.LastWeatherFolder = folder;
        Save();
    }

    public void SetValidateDctFixes(bool validate)
    {
        _data.ValidateDctFixes = validate;
        Save();
    }

    public void SetRpoShowPilotSpeech(bool enabled)
    {
        _data.RpoShowPilotSpeech = enabled;
        Save();
    }

    public void SetSoloTrainingMode(bool enabled)
    {
        _data.SoloTrainingMode = enabled;
        Save();
    }

    public void SetSoloAdvisorySettings(SoloAdvisoryPrefill prefill, bool liveCheck)
    {
        _data.SoloAdvisoryPrefill = prefill.ToString();
        _data.SoloAdvisoryLiveCheck = liveCheck;
        Save();
    }

    public void SetSoloPacingRates(int parkingInitialCallupRatePercent, int arrivalGeneratorRatePercent)
    {
        _data.SoloParkingInitialCallupRatePercent = Math.Clamp(parkingInitialCallupRatePercent, 0, 200);
        _data.SoloArrivalGeneratorRatePercent = Math.Clamp(arrivalGeneratorRatePercent, 0, 100);
        Save();
    }

    /// <summary>
    /// Returns the global default per-approach pilot-go-around probability (0–100).
    /// Used as the seed for the Scenario Setup dialog when no per-scenario override
    /// has been saved for the loading scenario id. Same value also pushed mid-session
    /// via <c>ServerConnection.SetSoloPacingRatesAsync</c> when the operator drags
    /// the runtime slider.
    /// </summary>
    public int GetSoloGoAroundProbability(string? scenarioId)
    {
        if (!string.IsNullOrEmpty(scenarioId) && _data.SoloGoAroundProbabilityByScenario.TryGetValue(scenarioId, out int perScenario))
        {
            return Math.Clamp(perScenario, 0, 100);
        }
        return SoloGoAroundProbabilityPercent;
    }

    public void SetSoloGoAroundProbabilityGlobal(int percent)
    {
        _data.SoloGoAroundProbabilityPercent = Math.Clamp(percent, 0, 100);
        Save();
    }

    public void SetSoloGoAroundProbabilityForScenario(string scenarioId, int percent)
    {
        if (string.IsNullOrEmpty(scenarioId))
        {
            return;
        }
        _data.SoloGoAroundProbabilityByScenario[scenarioId] = Math.Clamp(percent, 0, 100);
        Save();
    }

    /// <summary>
    /// The YAAT Scope profile name (<c>stars</c>, <c>eram</c> or <c>mixed</c>) picked by hand for rooms whose student
    /// position type is <paramref name="positionType"/>, or null when none was picked. A null or empty type reads the pick of
    /// rooms with no student position type.
    /// </summary>
    public string? GetScopeProfileOverride(string? positionType) =>
        _data.ScopeProfileByPositionType.TryGetValue(ScopeProfileKey(positionType), out string? profile) ? profile : null;

    /// <summary>
    /// Saves <paramref name="profile"/> as the hand-picked Scope profile for <paramref name="positionType"/>; a null or empty
    /// type saves it as the pick of rooms with no student position type.
    /// </summary>
    public void SetScopeProfileOverride(string? positionType, string profile)
    {
        _data.ScopeProfileByPositionType[ScopeProfileKey(positionType)] = profile;
        Save();
    }

    /// <summary>
    /// Drops the hand-picked Scope profile for <paramref name="positionType"/> (a null or empty type: the no-type pick); a type
    /// without a pick changes nothing.
    /// </summary>
    public void ClearScopeProfileOverride(string? positionType)
    {
        bool removed = _data.ScopeProfileByPositionType.Remove(ScopeProfileKey(positionType));
        if (!removed)
        {
            return;
        }

        Save();
    }

    /// <summary>
    /// The YAAT Scope datablock setting name (<c>default</c> or <c>euroscope</c>) picked by hand for rooms whose student position
    /// type is <paramref name="positionType"/>, or null when none was picked. A null or empty type reads the pick of rooms with
    /// no student position type.
    /// </summary>
    public string? GetScopeDatablockOverride(string? positionType) =>
        _data.ScopeDatablockByPositionType.TryGetValue(ScopeProfileKey(positionType), out string? datablock) ? datablock : null;

    /// <summary>
    /// Saves <paramref name="datablock"/> as the hand-picked Scope datablock setting for <paramref name="positionType"/>; a null
    /// or empty type saves it as the pick of rooms with no student position type.
    /// </summary>
    public void SetScopeDatablockOverride(string? positionType, string datablock)
    {
        _data.ScopeDatablockByPositionType[ScopeProfileKey(positionType)] = datablock;
        Save();
    }

    /// <summary>
    /// Drops the hand-picked Scope datablock setting for <paramref name="positionType"/> (a null or empty type: the no-type
    /// pick); a type without a pick changes nothing.
    /// </summary>
    public void ClearScopeDatablockOverride(string? positionType)
    {
        bool removed = _data.ScopeDatablockByPositionType.Remove(ScopeProfileKey(positionType));
        if (!removed)
        {
            return;
        }

        Save();
    }

    /// <summary>
    /// The <see cref="SavedPrefs.ScopeProfileByPositionType"/> and <see cref="SavedPrefs.ScopeDatablockByPositionType"/> key of
    /// <paramref name="positionType"/>: the type, or <see cref="NoPositionTypeKey"/>.
    /// </summary>
    private static string ScopeProfileKey(string? positionType) => string.IsNullOrEmpty(positionType) ? NoPositionTypeKey : positionType;

    public void SetSoundCueSay(bool enabled, string sound, string? file)
    {
        _data.SoundCueSayEnabled = enabled;
        _data.SoundCueSaySound = sound;
        _data.SoundCueSayFile = file;
        Save();
    }

    public void SetSoundCueWarning(bool enabled, string sound, string? file)
    {
        _data.SoundCueWarningEnabled = enabled;
        _data.SoundCueWarningSound = sound;
        _data.SoundCueWarningFile = file;
        Save();
    }

    public void SetSoundCueVolume(int volume)
    {
        _data.SoundCueVolume = Math.Clamp(volume, 0, 100);
        Save();
    }

    public void SetPilotVoiceSettings(bool enabled, int volume, bool radioFxEnabled, double speechRate)
    {
        _data.PilotVoiceEnabled = enabled;
        _data.PilotVoiceVolume = Math.Clamp(volume, 0, 100);
        _data.PilotVoiceRadioFxEnabled = radioFxEnabled;
        _data.PilotVoiceSpeechRate = RoundSpeechRateToTick(speechRate);
        Save();
    }

    private static double RoundSpeechRateToTick(double speechRate)
    {
        double clamped = Math.Clamp(speechRate, PilotVoiceSpeechRateMin, PilotVoiceSpeechRateMax);
        return Math.Round(clamped * 20.0, MidpointRounding.AwayFromZero) / 20.0;
    }

    public void SetScopeFieldMenuStyle(ScopeFieldMenuStyle style)
    {
        _data.ScopeFieldMenuStyle = style.ToString();
        Save();
    }

    /// <summary>
    /// Sets the Scope's STARS and ERAM datablock text styles and realistic sizes, clamping each size to its CRC ladder
    /// (STARS 0-6, ERAM 0-4), and raises <see cref="ScopeTextChanged"/> when any of the four changed.
    /// </summary>
    public void SetScopeText(ScopeTextStyle starsStyle, int starsSize, ScopeTextStyle eramStyle, int eramSize)
    {
        (string, int, string, int) before = (_data.StarsScopeTextStyle, _data.StarsScopeTextSize, _data.EramScopeTextStyle, _data.EramScopeTextSize);
        _data.StarsScopeTextStyle = starsStyle.ToString();
        _data.StarsScopeTextSize = Math.Clamp(starsSize, 0, MaxStarsScopeTextSize);
        _data.EramScopeTextStyle = eramStyle.ToString();
        _data.EramScopeTextSize = Math.Clamp(eramSize, 0, MaxEramScopeTextSize);
        Save();
        if (before != (_data.StarsScopeTextStyle, _data.StarsScopeTextSize, _data.EramScopeTextStyle, _data.EramScopeTextSize))
        {
            ScopeTextChanged?.Invoke();
        }
    }

    public void SetScopeStarsFieldMenus(bool enabled)
    {
        _data.ScopeStarsFieldMenus = enabled;
        Save();
    }

    public void SetScopeFieldMenuLastMode(ScopeFieldMenuMode mode)
    {
        if (_data.ScopeFieldMenuLastMode == mode.ToString())
        {
            return;
        }

        _data.ScopeFieldMenuLastMode = mode.ToString();
        Save();
    }

    public void SetFlashNoLandingClearance(bool enabled)
    {
        _data.FlashNoLandingClearance = enabled;
        Save();
    }

    public void SetShowConflictAlerts(bool enabled)
    {
        _data.ShowConflictAlerts = enabled;
        Save();
    }

    public void SetShowTypeMismatchHints(bool enabled)
    {
        _data.ShowTypeMismatchHints = enabled;
        Save();
    }

    public void SetShowQuickCommandIcons(bool enabled)
    {
        _data.ShowQuickCommandIcons = enabled;
        Save();
    }

    public void SetAppTheme(AppThemeMode mode)
    {
        _data.AppTheme = mode.ToString();
        Save();
    }

    public void SetShowAtpa(bool enabled)
    {
        _data.ShowAtpa = enabled;
        Save();
    }

    public void SetShowSpeechBubbles(bool enabled)
    {
        _data.ShowSpeechBubbles = enabled;
        Save();
    }

    public void SetMvaHintDefaults(bool app, bool ctr, bool gnd, bool twr)
    {
        _data.MvaHintDefaultApp = app;
        _data.MvaHintDefaultCtr = ctr;
        _data.MvaHintDefaultGnd = gnd;
        _data.MvaHintDefaultTwr = twr;
        Save();
    }

    public void SetSpeechBubbleDurationMultiplier(double multiplier)
    {
        _data.SpeechBubbleDurationMultiplier = Math.Clamp(multiplier, 0.25, 4.0);
        Save();
    }

    public void SetShowWarningSpeechBubbles(bool enabled)
    {
        _data.ShowWarningSpeechBubbles = enabled;
        Save();
    }

    public void SetSpeechBubblesStayUntilClicked(bool enabled)
    {
        _data.SpeechBubblesStayUntilClicked = enabled;
        Save();
    }

    public void SetAlwaysShowGroundBubblesOnRadar(bool enabled)
    {
        _data.AlwaysShowGroundBubblesOnRadar = enabled;
        Save();
    }

    public void SetSyncStudentDatablockColors(bool enabled)
    {
        _data.SyncStudentDatablockColors = enabled;
        Save();
    }

    public void SetMarkStudentLimitedDatablocks(bool enabled)
    {
        _data.MarkStudentLimitedDatablocks = enabled;
        Save();
    }

    public void SetSyncStudentLeaderDirection(bool enabled)
    {
        _data.SyncStudentLeaderDirection = enabled;
        Save();
    }

    /// <summary>Min/max instructor TPA Cone half-angle in degrees (CRC-exact 2° up to a legible wedge).</summary>
    public const double TpaConeHalfAngleMin = 1.0;
    public const double TpaConeHalfAngleMax = 30.0;

    public void SetTpaConeHalfAngleDegrees(double degrees)
    {
        _data.TpaConeHalfAngleDegrees = Math.Clamp(degrees, TpaConeHalfAngleMin, TpaConeHalfAngleMax);
        Save();
    }

    /// <summary>Min/max scroll-wheel sensitivity (1.0 = current speed, lower = slower — tames Mac trackpad zoom).</summary>
    public const double ScrollSensitivityMin = 0.1;
    public const double ScrollSensitivityMax = 1.0;

    public void SetScrollSensitivity(double sensitivity)
    {
        _data.ScrollSensitivity = Math.Clamp(sensitivity, ScrollSensitivityMin, ScrollSensitivityMax);
        Save();
    }

    public void SetSimulationShortcuts(
        bool autoClearedToLandGnd,
        bool autoClearedToLandTwr,
        bool autoClearedToLandApp,
        bool autoClearedToLandCtr,
        AutoCrossRunwayMode autoCrossRunwayMode,
        bool autoPullUpToParallel,
        AutoGoAroundReasons autoGoArounds,
        bool autoRejectTakeoffOnOccupiedRunway,
        bool autoArrivalSpacingOnOccupiedRunwayGnd,
        bool autoArrivalSpacingOnOccupiedRunwayTwr
    )
    {
        _data.AutoClearedToLandGnd = autoClearedToLandGnd;
        _data.AutoClearedToLandTwr = autoClearedToLandTwr;
        _data.AutoClearedToLandApp = autoClearedToLandApp;
        _data.AutoClearedToLandCtr = autoClearedToLandCtr;
        _data.AutoCrossRunwayMode = autoCrossRunwayMode.ToString();
        _data.AutoPullUpToParallel = autoPullUpToParallel;
        _data.AutoGoArounds = autoGoArounds.ToString();
        _data.AutoRejectTakeoffOnOccupiedRunway = autoRejectTakeoffOnOccupiedRunway;
        _data.AutoArrivalSpacingOnOccupiedRunwayGnd = autoArrivalSpacingOnOccupiedRunwayGnd;
        _data.AutoArrivalSpacingOnOccupiedRunwayTwr = autoArrivalSpacingOnOccupiedRunwayTwr;
        Save();
    }

    public void SetRunScenarioStripMoves(bool enabled)
    {
        _data.RunScenarioStripMoves = enabled;
        Save();
    }

    public void SetMacros(List<MacroDefinition> macros)
    {
        _macros = macros;
        _data.Macros = [.. macros.Select(m => new SavedMacro { Name = m.Name, Expansion = m.Expansion })];
        Save();
    }

    public void SetCrcAliasDirectory(string? directory)
    {
        _data.CrcAliasDirectory = string.IsNullOrWhiteSpace(directory) ? null : directory.Trim();
        Save();
    }

    /// <summary>Sets <see cref="SidecarCheckoutFolder"/>; null or blank clears it.</summary>
    public void SetSidecarCheckoutFolder(string? folder)
    {
        _data.SidecarCheckoutFolder = string.IsNullOrWhiteSpace(folder) ? null : folder.Trim();
        Save();
    }

    public void SetAircraftSelectKey(string key)
    {
        _data.AircraftSelectKey = key;
        Save();
    }

    public void SetFocusInputKey(string key)
    {
        _data.FocusInputKey = key;
        Save();
    }

    public void SetTakeControlKey(string key)
    {
        _data.TakeControlKey = key;
        Save();
    }

    /// <summary>Stores the Radar dialect key; an empty key leaves it unset, so <see cref="DialectKey"/> computes it.</summary>
    public void SetDialectKey(string key)
    {
        _data.RadarDialectKey = key;
        Save();
    }

    public void SetQuickBookmarkKey(string key)
    {
        _data.QuickBookmarkKey = key;
        Save();
    }

    public void SetPopOutAircraftListKey(string key)
    {
        _data.PopOutAircraftListKey = key;
        Save();
    }

    public void SetPopOutGroundViewKey(string key)
    {
        _data.PopOutGroundViewKey = key;
        Save();
    }

    public void SetPopOutRadarViewKey(string key)
    {
        _data.PopOutRadarViewKey = key;
        Save();
    }

    public void SetPopOutTerminalKey(string key)
    {
        _data.PopOutTerminalKey = key;
        Save();
    }

    public void SetPopOutControllersKey(string key)
    {
        _data.PopOutControllersKey = key;
        Save();
    }

    public void SetPopOutMetarKey(string key)
    {
        _data.PopOutMetarKey = key;
        Save();
    }

    public void SetFavoritesBarKey(string key)
    {
        _data.FavoritesBarKey = key;
        Save();
    }

    public void SetOpenSettingsKey(string key)
    {
        _data.OpenSettingsKey = key;
        Save();
    }

    public void SetPttKey(string key)
    {
        _data.PttKey = key;
        Save();
    }

    public void SetSpeechSettings(
        bool enabled,
        string whisperModelSize,
        string llmModelPath,
        int llmGpuLayers,
        bool autoFocusInputAfterSpeech,
        SttEngine sttEngine,
        SttMode sttMode,
        SttDevice sttDevice
    )
    {
        _data.SpeechEnabled = enabled;
        _data.WhisperModelSize = whisperModelSize;
        _data.LlmModelPath = llmModelPath;
        _data.LlmGpuLayers = llmGpuLayers;
        _data.AutoFocusInputAfterSpeech = autoFocusInputAfterSpeech;
        _data.SttEngine = sttEngine.ToString();
        _data.SttMode = sttMode.ToString();
        _data.SttDevice = sttDevice.ToString();
        Save();
    }

    public bool SpeechSampleCaptureEnabled => _data.SpeechSampleCaptureEnabled;
    public int SpeechSampleCacheMaxMb => _data.SpeechSampleCacheMaxMb;
    public bool SpeechTelemetryEnabled => _data.SpeechTelemetryEnabled;
    public bool SpeechTelemetryPromptShown => _data.SpeechTelemetryPromptShown;

    /// <summary>
    /// The quick-command lists the controller changed, by situation; a situation absent here takes its
    /// <see cref="QuickCommandDefaults"/> list.
    /// </summary>
    public IReadOnlyDictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>> QuickCommandOverrides => _quickCommandLists.AsReadOnly();

    /// <summary>The effective quick-command list for <paramref name="situation"/>: the controller's stored list, else the default.</summary>
    public IReadOnlyList<QuickCommandEntry> GetQuickCommandList(AircraftSituation situation) =>
        _quickCommandLists.TryGetValue(situation, out IReadOnlyList<QuickCommandEntry>? list) ? list : QuickCommandDefaults.For(situation);

    /// <summary>
    /// Stores <paramref name="entries"/> as <paramref name="situation"/>'s quick-command list and saves; a list equal to
    /// the default removes the stored one, so the situation follows future defaults.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="situation"/> is <see cref="AircraftSituation.Unknown"/>, which has no list.</exception>
    public void SetQuickCommandList(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> entries)
    {
        if (situation == AircraftSituation.Unknown)
        {
            throw new ArgumentException("The Unknown situation has no quick-command list to store.", nameof(situation));
        }

        if (QuickCommandDefaults.IsDefault(situation, entries))
        {
            _quickCommandLists.Remove(situation);
        }
        else
        {
            _quickCommandLists[situation] = entries.ToList().AsReadOnly();
        }

        Save();
    }

    /// <summary>
    /// Persists the opt-in speech-sample capture toggle and its on-disk size cap (in MB). When
    /// capture is on, the speech pipeline writes every push-to-talk recording + pipeline trace
    /// under <c>%LOCALAPPDATA%/yaat/speech-samples/</c>; <see cref="SpeechSampleCacheMaxMb"/>
    /// bounds total disk use via FIFO eviction. Samples are uploaded automatically only while
    /// <see cref="SpeechTelemetryEnabled"/> is on; otherwise users export individual samples from
    /// the Speech Debug window and attach them to GitHub issues by hand. Capture cannot be turned
    /// off while telemetry is on — this setter keeps <see cref="SpeechSampleCaptureEnabled"/> true
    /// in that case, since telemetry has nothing to upload without local capture.
    /// </summary>
    public void SetSpeechSampleSettings(bool enabled, int maxMb)
    {
        _data.SpeechSampleCaptureEnabled = enabled || _data.SpeechTelemetryEnabled;
        _data.SpeechSampleCacheMaxMb = Math.Max(1, maxMb);
        Save();
    }

    /// <summary>
    /// Persists the opt-in speech-telemetry toggle. Enabling it also forces local sample capture
    /// on (telemetry uploads what capture writes). Idempotent: a call that doesn't change the
    /// stored value is a no-op.
    /// </summary>
    public void SetSpeechTelemetryEnabled(bool enabled)
    {
        if (_data.SpeechTelemetryEnabled == enabled)
        {
            return;
        }

        _data.SpeechTelemetryEnabled = enabled;
        if (enabled)
        {
            _data.SpeechSampleCaptureEnabled = true;
        }

        Save();
    }

    /// <summary>
    /// Persists whether the speech-telemetry consent dialog has been shown. Idempotent: a call that
    /// doesn't change the stored value is a no-op.
    /// </summary>
    public void SetSpeechTelemetryPromptShown(bool shown)
    {
        if (_data.SpeechTelemetryPromptShown == shown)
        {
            return;
        }

        _data.SpeechTelemetryPromptShown = shown;
        Save();
    }

    /// <summary>
    /// Persists the audio device selection used by both microphone capture (input) and pilot
    /// TTS / notification chime playback (output). Empty string means "use the OS default
    /// device". Both arguments are required so the compiler enforces wiring at every call site.
    /// </summary>
    public void SetAudioSettings(string audioInputDevice, string audioOutputDevice)
    {
        _data.AudioInputDevice = audioInputDevice;
        _data.AudioOutputDevice = audioOutputDevice;
        Save();
    }

    /// <summary>
    /// Targeted setter for the speech-enable toggle. Used by the mic status-bar context menu so
    /// the user can enable/disable without opening the full Settings dialog.
    /// </summary>
    public void SetSpeechEnabled(bool enabled)
    {
        if (_data.SpeechEnabled == enabled)
        {
            return;
        }

        _data.SpeechEnabled = enabled;
        Save();
    }

    public void SetRaiseWindowsTogether(bool enabled)
    {
        if (_data.RaiseWindowsTogether == enabled)
        {
            return;
        }

        _data.RaiseWindowsTogether = enabled;
        Save();
    }

    public void SetBackUpSettingsBeforeImport(bool enabled)
    {
        if (_data.BackUpSettingsBeforeImport == enabled)
        {
            return;
        }

        _data.BackUpSettingsBeforeImport = enabled;
        Save();
    }

    public void SetDiscordRichPresenceEnabled(bool enabled)
    {
        if (_data.DiscordRichPresenceEnabled == enabled)
        {
            return;
        }

        _data.DiscordRichPresenceEnabled = enabled;
        Save();
    }

    public void SetClearTerminalOnScenarioLoad(bool enabled)
    {
        if (_data.ClearTerminalOnScenarioLoad == enabled)
        {
            return;
        }

        _data.ClearTerminalOnScenarioLoad = enabled;
        Save();
    }

    public void SetShowFavoritesBar(bool shown)
    {
        if (_data.ShowFavoritesBar == shown)
        {
            return;
        }

        _data.ShowFavoritesBar = shown;
        Save();
    }

    public void SetFavoritesPanelOpen(bool isOpen)
    {
        if (_data.IsFavoritesPanelOpen == isOpen)
        {
            return;
        }

        _data.IsFavoritesPanelOpen = isOpen;
        Save();
    }

    /// <summary>Records whether the Rundowns window is open, so the next launch reopens it.</summary>
    public void SetRundownsWindowOpen(bool isOpen)
    {
        if (_data.IsRundownsWindowOpen == isOpen)
        {
            return;
        }

        _data.IsRundownsWindowOpen = isOpen;
        Save();
    }

    public void SetWindowTopmost(string windowName, bool isTopmost)
    {
        SavedWindowGeometry geo = GetWindowGeometry(windowName) ?? new SavedWindowGeometry();
        geo.IsTopmost = isTopmost;
        SetWindowGeometry(windowName, geo);
        WindowTopmostChanged?.Invoke(windowName, isTopmost);
    }

    public void SetAssignmentTint(bool enabled, string color)
    {
        _data.AssignmentTintEnabled = enabled;
        _data.AssignmentTintColor = color;
        Save();
    }

    public void SetUnassignedTint(bool enabled, string color)
    {
        _data.UnassignedTintEnabled = enabled;
        _data.UnassignedTintColor = color;
        Save();
    }

    public void SetOtherRpoTint(bool enabled, string color)
    {
        _data.OtherRpoTintEnabled = enabled;
        _data.OtherRpoTintColor = color;
        Save();
    }

    public void SetSelectedColor(string color)
    {
        _data.SelectedColor = color;
        Save();
    }

    public void SetGroundColors(GroundColorScheme scheme)
    {
        _data.GroundBackgroundColor = scheme.Background;
        _data.GroundTaxiwayColor = scheme.Taxiway;
        _data.GroundTaxiLabelColor = scheme.TaxiLabel;
        _data.GroundRampEdgeColor = scheme.RampEdge;
        _data.GroundHoldShortColor = scheme.HoldShort;
        _data.GroundRunwayFillColor = scheme.RunwayFill;
        _data.GroundRunwayOutlineColor = scheme.RunwayOutline;
        _data.GroundAircraftColor = scheme.Aircraft;
        _data.GroundDatablockTextColor = scheme.DatablockText;
        _data.GroundBrightness = Math.Clamp(scheme.Brightness, 10, 100);
        Save();
    }

    public void SetTerminalColors(TerminalColorScheme scheme)
    {
        _data.TerminalCommandColor = scheme.Command;
        _data.TerminalResponseColor = scheme.Response;
        _data.TerminalSystemColor = scheme.System;
        _data.TerminalSayColor = scheme.Say;
        _data.TerminalPilotSpeechColor = scheme.PilotSpeech;
        _data.TerminalWarningColor = scheme.Warning;
        _data.TerminalErrorColor = scheme.Error;
        _data.TerminalChatColor = scheme.Chat;
        _data.TerminalTdlsColor = scheme.Tdls;
        _data.TerminalStripColor = scheme.Strip;
        _data.TerminalControllerSayColor = scheme.ControllerSay;
        _data.TerminalWhyColor = scheme.Why;
        Save();
        TerminalColorsChanged?.Invoke();
    }

    public void SetTerminalTimestampMode(TerminalTimestampMode mode)
    {
        _data.TerminalTimestampMode = mode.ToString();
        Save();
    }

    public void SetLiveTrafficListFilter(LiveTrafficListFilter filter)
    {
        _data.LiveTrafficListFilter = filter.ToString();
        Save();
    }

    public void SetRendererMode(RendererMode mode)
    {
        _data.RendererMode = mode.ToString();
        Save();
    }

    public void SetVfrCommandsForIfr(VfrCommandsForIfr mode)
    {
        _data.VfrCommandsForIfr = mode.ToString();
        Save();
    }

    public void SetSignatureHelpPlacement(string placement)
    {
        _data.SignatureHelpPlacement = placement;
        Save();
    }

    public void SetAutoExpandSuggestionOnEnter(bool value)
    {
        _data.AutoExpandSuggestionOnEnter = value;
        Save();
    }

    public void SetDataGridFontSize(int size)
    {
        _data.DataGridFontSize = Math.Clamp(size, 8, 24);
        Save();
        FontSizesChanged?.Invoke();
    }

    public void SetFontSizes(FontSizePrefs sizes)
    {
        _data.RadarDatablockFontSize = Math.Clamp(sizes.RadarDatablock, 8, 24);
        _data.RadarFlyoutFontSize = Math.Clamp(sizes.RadarFlyout, 8, 24);
        _data.GroundDatablockFontSize = Math.Clamp(sizes.GroundDatablock, 8, 24);
        _data.GroundLabelFontSize = Math.Clamp(sizes.GroundLabel, 8, 24);
        _data.DataGridFontSize = Math.Clamp(sizes.DataGrid, 8, 24);
        _data.TerminalFontSize = Math.Clamp(sizes.Terminal, 8, 24);
        _data.InterfaceFontSize = Math.Clamp(sizes.Interface, 8, 24);
        Save();
        FontSizesChanged?.Invoke();
    }

    /// <summary>
    /// Persists the strips panel page-zoom (percent). Written both from Settings
    /// and from the strips view's on-panel zoom buttons; no <see cref="FontSizesChanged"/>
    /// fan-out since the zoom is applied straight to the strips view-models.
    /// </summary>
    public void SetStripsZoomPercent(int percent)
    {
        _data.StripsZoomPercent = Math.Clamp(percent, 50, 200);
        Save();
    }

    /// <summary>Persists the vTDLS panel page-zoom (percent). Written from Settings.</summary>
    public void SetTdlsZoomPercent(int percent)
    {
        _data.TdlsZoomPercent = Math.Clamp(percent, 50, 200);
        Save();
    }

    /// <summary>The smallest Scope bar scale, percent.</summary>
    public const int MinBarScalePercent = 50;

    /// <summary>The largest Scope bar scale, percent.</summary>
    public const int MaxBarScalePercent = 300;

    /// <summary>The step a Scope bar scale moves in, percent.</summary>
    public const int BarScaleStepPercent = 10;

    /// <summary>
    /// Persists the three Scope bar scales, each brought into range by <see cref="SnapBarScalePercent"/>, and raises
    /// <see cref="BarScalesChanged"/> when any of them changed. A set that changes none of them writes nothing.
    /// </summary>
    /// <param name="scales">The scales to store, percent.</param>
    public void SetScopeBarScales(ScopeBarScales scales)
    {
        ScopeBarScales before = BarScales;
        _data.StarsDcbScalePercent = scales.StarsDcb;
        _data.EramToolbarScalePercent = scales.EramToolbar;
        _data.ScopeBarScalePercent = scales.ScopeBar;
        NormalizeBarScales(_data);
        if (BarScales == before)
        {
            return;
        }

        Save();
        BarScalesChanged?.Invoke();
    }

    /// <summary>
    /// A Scope bar scale clamped to <see cref="MinBarScalePercent"/>-<see cref="MaxBarScalePercent"/> and rounded to the
    /// nearest <see cref="BarScaleStepPercent"/> step, a half step rounding up (155 is 160).
    /// </summary>
    /// <param name="percent">The scale asked for, percent.</param>
    /// <returns>The scale stored, percent.</returns>
    public static int SnapBarScalePercent(int percent) =>
        (int)(
            Math.Round(Math.Clamp(percent, MinBarScalePercent, MaxBarScalePercent) / (double)BarScaleStepPercent, MidpointRounding.AwayFromZero)
            * BarScaleStepPercent
        );

    // Brings each stored Scope bar scale into range and onto a step: after a load, a set and a bundle import.
    private static void NormalizeBarScales(SavedPrefs data)
    {
        data.StarsDcbScalePercent = SnapBarScalePercent(data.StarsDcbScalePercent);
        data.EramToolbarScalePercent = SnapBarScalePercent(data.EramToolbarScalePercent);
        data.ScopeBarScalePercent = SnapBarScalePercent(data.ScopeBarScalePercent);
    }

    /// <summary>Persists the student strips tab's split layout ("None" / "SideBySide" / "Stacked").</summary>
    public void SetVStripsSplitMode(string mode)
    {
        _data.VStripsSplitMode = mode;
        Save();
    }

    /// <summary>Persists the student strips tab's splitter position (first-pane fraction).</summary>
    public void SetVStripsSplitRatio(double ratio)
    {
        _data.VStripsSplitRatio = Math.Clamp(ratio, 0.15, 0.85);
        Save();
    }

    /// <summary>Clamps a docked-terminal share of the tabs + terminal height to the range the splitter may hold.</summary>
    public static double ClampTerminalSplitRatio(double ratio) => Math.Clamp(ratio, 0.15, 0.85);

    /// <summary>Persists the docked terminal's share of the tabs + terminal height, clamped to 0.15–0.85.</summary>
    public void SetTerminalSplitRatio(double ratio)
    {
        _data.TerminalSplitRatio = ClampTerminalSplitRatio(ratio);
        Save();
    }

    public void SetGroundLabelFilters(
        bool runways,
        bool taxiways,
        GroundFilterMode holdShort,
        GroundFilterMode parking,
        GroundFilterMode spot,
        bool adwMarkings
    )
    {
        _data.GroundShowRunwayLabels = runways;
        _data.GroundShowTaxiwayLabels = taxiways;
        _data.GroundShowHoldShort = (int)holdShort;
        _data.GroundShowParking = (int)parking;
        _data.GroundShowSpot = (int)spot;
        _data.GroundShowAdwMarkings = adwMarkings;
        Save();
    }

    /// <summary>Persists the ground-view taxi-route display options. Written from the Settings window.</summary>
    public void SetGroundTaxiRouteDisplay(bool onHover, bool showAll)
    {
        _data.GroundShowTaxiRouteOnHover = onHover;
        _data.GroundShowAllTaxiRoutes = showAll;
        Save();
    }

    public void SetGroundPanZoomLocked(bool locked)
    {
        _data.GroundPanZoomLocked = locked;
        Save();
    }

    /// <summary>Persists the ground-view datablock deconfliction mode. Written from the ground view's DCNF button.</summary>
    public void SetGroundDeconflictMode(DatablockDeconflictMode mode)
    {
        _data.GroundDeconflictMode = (int)mode;
        Save();
    }

    public void SetGroundHideDataBlocksByDefault(bool hide)
    {
        _data.GroundHideDataBlocksByDefault = hide;
        Save();
    }

    public void SetGroundLayerSettings(
        bool showSatellite,
        int satelliteBrightness,
        bool showVideoMap,
        int videoMapBrightness,
        bool showYaatLayout,
        int yaatLayoutBrightness
    )
    {
        _data.GroundShowSatelliteImage = showSatellite;
        _data.GroundSatelliteImageBrightness = Math.Clamp(satelliteBrightness, 10, 100);
        _data.GroundShowVideoMapOverlay = showVideoMap;
        _data.GroundVideoMapOverlayBrightness = Math.Clamp(videoMapBrightness, 10, 100);
        _data.GroundShowYaatLayout = showYaatLayout;
        _data.GroundYaatLayoutBrightness = Math.Clamp(yaatLayoutBrightness, 10, 100);
        Save();
    }

    /// <summary>Remembers whether the Airport Editor draws imagery under its map.</summary>
    /// <param name="show">True to draw it.</param>
    public void SetAirportEditorShowImagery(bool show)
    {
        _data.AirportEditorShowImagery = show;
        Save();
    }

    /// <summary>Remembers the Airport Editor imagery's opacity, clamped to 0 to 100.</summary>
    /// <param name="brightness">The opacity in percent.</param>
    public void SetAirportEditorImageryBrightness(int brightness)
    {
        _data.AirportEditorImageryBrightness = Math.Clamp(brightness, 0, 100);
        Save();
    }

    /// <summary>
    /// Remembers the Airport Editor's snap distance, rounded to whole feet and clamped to 0 to
    /// <see cref="AirportEditorSnapThresholdMaxFt"/>, and which target kinds it snaps to.
    /// </summary>
    /// <param name="options">The snap distance and target kinds.</param>
    public void SetAirportEditorSnap(SnapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _data.AirportEditorSnapThresholdFt = ClampSnapThreshold(options.ThresholdFt);
        _data.AirportEditorSnapTaxiwayVertices = options.TaxiwayVertices;
        _data.AirportEditorSnapRunwayVertices = options.RunwayVertices;
        _data.AirportEditorSnapParking = options.Parking;
        _data.AirportEditorSnapSpot = options.Spot;
        _data.AirportEditorSnapHelipad = options.Helipad;
        Save();
    }

    private static int ClampSnapThreshold(double feet) =>
        (int)Math.Clamp(Math.Round(feet, MidpointRounding.AwayFromZero), 0, AirportEditorSnapThresholdMaxFt);

    public void SetHiddenTerminalKinds(HashSet<TerminalEntryKind> hidden)
    {
        HiddenTerminalKinds = hidden;
        _data.HiddenTerminalKinds = [.. hidden.Select(k => k.ToString())];
        Save();
    }

    /// <summary>
    /// Raised after the loaded-set list changes, so the bar/panel refresh even when the mutation
    /// came from the Favorites Editor rather than through MainViewModel. Favorite/set content
    /// changes are signaled by <see cref="FavoriteStore.Changed"/> instead.
    /// </summary>
    public event Action? FavoriteSetsChanged;

    private void RaiseFavoriteSetsChanged() => FavoriteSetsChanged?.Invoke();

    /// <summary>
    /// Pre-identity-model favorites still sitting in preferences.json, if any. Read once by the
    /// one-time migration into <see cref="FavoriteStore"/>; null when there is nothing to migrate.
    /// </summary>
    internal LegacyFavoritesPayload? PeekLegacyFavorites()
    {
        if ((_data.LegacyFavoriteCommands is not { Count: > 0 }) && (_data.LegacyFavoriteCommandSets is not { Count: > 0 }))
        {
            return null;
        }

        return new LegacyFavoritesPayload(
            _data.LegacyFavoriteCommands ?? [],
            _data.LegacyFavoriteCommandSets ?? [],
            _data.LegacyLoadedFavoriteSetNames ?? []
        );
    }

    /// <summary>Drops the migrated legacy favorites fields from preferences.json.</summary>
    internal void ClearLegacyFavorites()
    {
        _data.LegacyFavoriteCommands = null;
        _data.LegacyFavoriteCommandSets = null;
        _data.LegacyLoadedFavoriteSetNames = null;
        Save();
    }

    /// <summary>Rewrites every layout's legacy loaded-set-names list into set ids (unknown names dropped).</summary>
    internal void MigrateLayoutLoadedSetNames(Func<string, string?> nameToId)
    {
        bool migrated = false;
        foreach (SavedLayout layout in _data.Layouts)
        {
            if (layout.LoadedFavoriteSetNames is not { } names)
            {
                continue;
            }

            layout.LoadedFavoriteSetIds = [.. names.Select(nameToId).Where(id => id is not null).Cast<string>()];
            layout.LoadedFavoriteSetNames = null;
            migrated = true;
        }

        if (migrated)
        {
            Save();
        }
    }

    /// <summary>
    /// Loads (appends to the loaded list) or unloads one named set by id; no-op when already in the requested state.
    /// The set's place on the bar comes from <see cref="FavoriteSetOrder"/>, not from this list.
    /// </summary>
    public void SetFavoriteSetLoaded(string setId, bool loaded)
    {
        var ids = _data.LoadedFavoriteSetIds.ToList();
        if (loaded)
        {
            if (ids.Any(id => string.Equals(id, setId, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
            ids.Add(setId);
        }
        else if (ids.RemoveAll(id => string.Equals(id, setId, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            return;
        }

        SetLoadedFavoriteSets(ids);
    }

    /// <summary>
    /// Replaces the loaded named-set id list (its order is load order, which places only sets missing from
    /// <see cref="FavoriteSetOrder"/>). Ids without a matching set are skipped at compose time.
    /// </summary>
    public void SetLoadedFavoriteSets(List<string> setIds)
    {
        _data.LoadedFavoriteSetIds = setIds;
        Save();
        RaiseFavoriteSetsChanged();
    }

    /// <summary>Shows or hides the Global favorite set on the bar; no-op when already in the requested state.</summary>
    public void SetShowGlobalFavoriteSet(bool shown)
    {
        if (_data.ShowGlobalFavoriteSet == shown)
        {
            return;
        }

        _data.ShowGlobalFavoriteSet = shown;
        Save();
        RaiseFavoriteSetsChanged();
    }

    /// <summary>
    /// Turns Global back on when a button is being added to the Global set (<paramref name="globalSetId"/> among
    /// <paramref name="setIds"/>), so the new button shows. Every path that adds a button to Global goes through here.
    /// </summary>
    public void ShowGlobalFavoriteSetIfAddedTo(string globalSetId, IEnumerable<string> setIds)
    {
        if (setIds.Contains(globalSetId, StringComparer.OrdinalIgnoreCase))
        {
            SetShowGlobalFavoriteSet(true);
        }
    }

    /// <summary>Replaces the bar order of the favorite sets (slot tokens and named-set ids).</summary>
    public void SetFavoriteSetOrder(List<string> order)
    {
        _data.FavoriteSetOrder = order;
        Save();
        RaiseFavoriteSetsChanged();
    }

    /// <summary>Drops a deleted named set's id from both the loaded list and the bar order; no-op when neither holds it.</summary>
    public void RemoveFavoriteSet(string setId)
    {
        int removed =
            _data.LoadedFavoriteSetIds.RemoveAll(id => string.Equals(id, setId, StringComparison.OrdinalIgnoreCase))
            + _data.FavoriteSetOrder.RemoveAll(id => string.Equals(id, setId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return;
        }

        Save();
        RaiseFavoriteSetsChanged();
    }

    public void SetFavoritePanelColumns(int columns)
    {
        _data.FavoritePanelColumns = Math.Clamp(columns, 1, 20);
        Save();
    }

    public void AddRecentScenario(string filePath, string name, string? apiId = null)
    {
        string key = apiId ?? filePath;
        _data.RecentScenarios.RemoveAll(r => r.Key == key);
        _data.RecentScenarios.Insert(
            0,
            new RecentScenario
            {
                FilePath = filePath,
                Name = name,
                ApiId = apiId,
            }
        );
        if (_data.RecentScenarios.Count > 10)
        {
            _data.RecentScenarios.RemoveRange(10, _data.RecentScenarios.Count - 10);
        }
        Save();
    }

    public void RemoveRecentScenario(string key)
    {
        _data.RecentScenarios.RemoveAll(r => r.Key == key);
        Save();
    }

    public void AddRecentWeather(string filePath, string name, string? apiId = null)
    {
        string key = apiId ?? filePath;
        _data.RecentWeatherFiles.RemoveAll(r => r.Key == key);
        _data.RecentWeatherFiles.Insert(
            0,
            new RecentWeather
            {
                FilePath = filePath,
                Name = name,
                ApiId = apiId,
            }
        );
        if (_data.RecentWeatherFiles.Count > 10)
        {
            _data.RecentWeatherFiles.RemoveRange(10, _data.RecentWeatherFiles.Count - 10);
        }
        Save();
    }

    public void ResetGridLayout()
    {
        _data.GridLayout = null;
        Save();
    }

    private Dictionary<string, List<string>> FavoriteVideoMapStore(FavoriteMapScope scope) =>
        scope switch
        {
            FavoriteMapScope.Artcc => _data.FavoriteVideoMapsByArtcc,
            FavoriteMapScope.Airport => _data.FavoriteVideoMapsByAirport,
            FavoriteMapScope.Position => _data.FavoriteVideoMapsByPosition,
            FavoriteMapScope.Scenario => _data.FavoriteVideoMapsByScenario,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown favorite-map scope"),
        };

    /// <summary>
    /// Returns the favorited video-map ids saved under the given scope key (ARTCC id, airport id, student position key, or
    /// the id of a scenario with no student position). Empty when nothing has been favorited for that key.
    /// </summary>
    public IReadOnlyList<string> GetFavoriteVideoMaps(FavoriteMapScope scope, string key) =>
        FavoriteVideoMapStore(scope).TryGetValue(key, out List<string>? maps) ? maps : [];

    /// <summary>
    /// True when <paramref name="mapId"/> is favorited under the given scope key.
    /// </summary>
    public bool IsFavoriteVideoMap(FavoriteMapScope scope, string key, string mapId) =>
        FavoriteVideoMapStore(scope).TryGetValue(key, out List<string>? maps) && maps.Contains(mapId);

    /// <summary>
    /// Adds or removes <paramref name="mapId"/> from the favorites saved under the given scope key,
    /// dropping the key entirely when its last favorite is removed, then persists.
    /// </summary>
    public void SetFavoriteVideoMap(FavoriteMapScope scope, string key, string mapId, bool isFavorite)
    {
        Dictionary<string, List<string>> store = FavoriteVideoMapStore(scope);
        if (isFavorite)
        {
            if (!store.TryGetValue(key, out List<string>? maps))
            {
                maps = [];
                store[key] = maps;
            }

            if (!maps.Contains(mapId))
            {
                maps.Add(mapId);
            }
        }
        else if (store.TryGetValue(key, out List<string>? maps))
        {
            maps.Remove(mapId);
            if (maps.Count == 0)
            {
                store.Remove(key);
            }
        }

        Save();
    }

    private Dictionary<string, List<string>> FavoriteMetarStore(FavoriteMetarScope scope) =>
        scope switch
        {
            FavoriteMetarScope.Position => _data.FavoriteMetarStationsByPosition,
            FavoriteMetarScope.Scenario => _data.FavoriteMetarStationsByScenario,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown favorite-METAR scope"),
        };

    /// <summary>
    /// True when the METAR station (display id, e.g. "OAK") is favorited under the given scope key: a student position key,
    /// or the id of a scenario with no student position.
    /// </summary>
    public bool IsFavoriteMetarStation(FavoriteMetarScope scope, string key, string stationId) =>
        FavoriteMetarStore(scope).TryGetValue(key, out List<string>? stations) && stations.Contains(stationId);

    /// <summary>
    /// Adds or removes <paramref name="stationId"/> from the METAR stations favorited under the given scope key, dropping the
    /// key entirely when its last favorite is removed, then persists.
    /// </summary>
    public void SetFavoriteMetarStation(FavoriteMetarScope scope, string key, string stationId, bool isFavorite)
    {
        Dictionary<string, List<string>> store = FavoriteMetarStore(scope);
        if (isFavorite)
        {
            if (!store.TryGetValue(key, out List<string>? stations))
            {
                stations = [];
                store[key] = stations;
            }

            if (!stations.Contains(stationId))
            {
                stations.Add(stationId);
            }
        }
        else if (store.TryGetValue(key, out List<string>? stations))
        {
            stations.Remove(stationId);
            if (stations.Count == 0)
            {
                store.Remove(key);
            }
        }

        Save();
    }

    public SavedGroundSettings? GetGroundSettings(string scenarioId)
    {
        _data.GroundSettings.TryGetValue(scenarioId, out SavedGroundSettings? settings);
        return settings;
    }

    public void SetGroundSettings(string scenarioId, SavedGroundSettings settings)
    {
        _data.GroundSettings[scenarioId] = settings;
        Save();
    }

    public double? GetGroundRotation(string airportId) => _data.GroundRotationByAirport.TryGetValue(airportId, out double r) ? r : null;

    public void SetGroundRotation(string airportId, double rotation)
    {
        _data.GroundRotationByAirport[airportId] = rotation;
        Save();
    }

    /// <summary>
    /// Returns the persisted up-arrow command history for a scenario, newest first.
    /// Empty list when no history has been saved for the given scenario.
    /// </summary>
    public IReadOnlyList<CommandHistoryEntry> GetCommandHistory(string scenarioId)
    {
        return _data.ScenarioCommandHistory.TryGetValue(scenarioId, out List<CommandHistoryEntry>? history)
            ? NormalizeCommandHistoryEntries(history)
            : [];
    }

    /// <summary>
    /// Replaces the persisted up-arrow command history for a scenario with the given
    /// snapshot. Caller is responsible for ordering (newest first) and trimming
    /// (MainViewModel caps at 50 entries before calling).
    /// </summary>
    public void SetCommandHistory(string scenarioId, IEnumerable<CommandHistoryEntry> entries)
    {
        _data.ScenarioCommandHistory[scenarioId] = NormalizeCommandHistoryEntries(entries);
        Save();
    }

    private static List<CommandHistoryEntry> NormalizeCommandHistoryEntries(IEnumerable<CommandHistoryEntry> entries)
    {
        var normalized = new List<CommandHistoryEntry>();
        foreach (CommandHistoryEntry entry in entries)
        {
            var value = new CommandHistoryEntry(entry.Callsign.ToUpperInvariant(), entry.Command.ToUpperInvariant());
            if (
                normalized.Any(e =>
                    string.Equals(e.Callsign, value.Callsign, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(e.Command, value.Command, StringComparison.OrdinalIgnoreCase)
                )
            )
            {
                continue;
            }

            normalized.Add(value);
        }

        return normalized;
    }

    public List<(string ScenarioId, string DisplayName)> GetSavedViewScenarioIds()
    {
        var ids = new HashSet<string>();
        foreach (string key in _data.GroundSettings.Keys)
        {
            ids.Add(key);
        }

        var nameMap = new Dictionary<string, string>(_data.ScenarioNames);
        foreach (RecentScenario recent in _data.RecentScenarios)
        {
            nameMap[recent.Key] = recent.Name;
        }

        var result = new List<(string, string)>();
        foreach (string id in ids)
        {
            string display = nameMap.TryGetValue(id, out string? name) ? name : id;
            result.Add((id, display));
        }

        result.Sort((a, b) => string.Compare(a.Item2, b.Item2, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public void SetScenarioName(string scenarioId, string name)
    {
        _data.ScenarioNames[scenarioId] = name;
        Save();
    }

    public string? GetScenarioAirport(string scenarioId) => _data.ScenarioAirports.TryGetValue(scenarioId, out string? airport) ? airport : null;

    public void SetScenarioAirport(string scenarioId, string airportId)
    {
        if (string.IsNullOrEmpty(scenarioId) || string.IsNullOrEmpty(airportId))
        {
            return;
        }

        if (_data.ScenarioAirports.TryGetValue(scenarioId, out string? existing) && existing == airportId)
        {
            return;
        }

        _data.ScenarioAirports[scenarioId] = airportId;
        Save();
    }

    private static SavedPrefs Load(string path)
    {
        string json;
        lock (FileLock)
        {
            if (!File.Exists(path))
            {
                return ApplyDefaultServers(new SavedPrefs());
            }

            try
            {
                json = File.ReadAllText(path);
            }
            catch (IOException ex)
            {
                Log.CouldNotReadPreferencesFrom(ex, path);
                return ApplyDefaultServers(new SavedPrefs());
            }
        }

        // Fast path: full deserialization
        try
        {
            SavedPrefs? saved = JsonSerializer.Deserialize<SavedPrefs>(json, JsonOptions);
            if (saved is not null)
            {
                // Full deserialization leaves a missing property at its initializer (the current version), so the
                // version is read from the raw file: one written before the field existed has to read as 0.
                using var doc = JsonDocument.Parse(json);
                saved.PreferencesVersion =
                    (doc.RootElement.TryGetProperty("preferencesVersion", out JsonElement version) && version.TryGetInt32(out int number))
                        ? number
                        : 0;
                JsonObject raw = JsonNode.Parse(json)!.AsObject();
                saved.AutoCrossRunwayMode = LoadAutoCrossRunwayMode(raw);
                saved.AutoGoArounds = LoadAutoGoArounds(raw);

                return ApplyDefaultServers(saved);
            }
        }
        catch (JsonException)
        {
            // Fall through to field-by-field recovery
        }

        // Slow path: recover individual fields so one bad field doesn't wipe everything
        Log.FullPreferencesDeserializationFailedRecoveringIndividual(path);
        BackupFile(path);
        return RecoverFields(json);
    }

    private static SavedPrefs RecoverFields(string json)
    {
        JsonObject? obj;
        try
        {
            obj = JsonNode.Parse(json)?.AsObject();
        }
        catch (Exception ex)
        {
            Log.PreferencesJSONIsCompletelyUnparseable(ex);
            return new SavedPrefs();
        }

        if (obj is null)
        {
            return new SavedPrefs();
        }

        var result = new SavedPrefs
        {
            CommandScheme = GetFieldOr<SavedCommandScheme?>(obj, "commandScheme", null),
            SavedServers = GetFieldOr<List<SavedServer>>(obj, "savedServers", []),
            LastUsedServerUrl = GetFieldOr(obj, "lastUsedServerUrl", "http://localhost:5000"),
            UserInitials = GetFieldOr(obj, "userInitials", ""),
            ArtccId = GetFieldOr(obj, "artccId", ""),
            IsAdminMode = GetFieldOr(obj, "isAdminMode", false),
            AdminPassword = GetFieldOr(obj, "adminPassword", ""),
            MainWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "mainWindowGeometry", null),
            SettingsWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "settingsWindowGeometry", null),
            TerminalWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "terminalWindowGeometry", null),
            GroundViewWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "groundViewWindowGeometry", null),
            RadarViewWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "radarViewWindowGeometry", null),
            DataGridWindowGeometry = GetFieldOr<SavedWindowGeometry?>(obj, "dataGridWindowGeometry", null),
            GridLayout = GetFieldOr<SavedGridLayout?>(obj, "gridLayout", null),
            AutoAcceptEnabled = GetFieldOr(obj, "autoAcceptEnabled", true),
            AutoAcceptDelaySeconds = GetFieldOr(obj, "autoAcceptDelaySeconds", 5),
            ScenarioBackupsKept = GetFieldOr(obj, "scenarioBackupsKept", ScenarioBackupsKeptDefault),
            CommandRunDelayMinSeconds = GetFieldOr(obj, "commandRunDelayMinSeconds", 0),
            CommandRunDelayMaxSeconds = GetFieldOr(obj, "commandRunDelayMaxSeconds", 0),
            AutoDeleteOverride = GetFieldOr(obj, "autoDeleteOverride", ""),
            DepartureAutoDeleteDistanceNm = GetFieldOr<double?>(obj, "departureAutoDeleteDistanceNm", null),
            IsDataGridPoppedOut = GetFieldOr(obj, "isDataGridPoppedOut", false),
            IsGroundViewPoppedOut = GetFieldOr(obj, "isGroundViewPoppedOut", false),
            IsRadarViewPoppedOut = GetFieldOr<bool?>(obj, "isRadarViewPoppedOut", null),
            IsScopePoppedOut = GetFieldOr(obj, "isScopePoppedOut", false),
            ExtraRadarViews = GetFieldOr<List<SavedExtraView>?>(obj, "extraRadarViews", null),
            ExtraGroundViews = GetFieldOr<List<SavedExtraView>>(obj, "extraGroundViews", []),
            IsControllersPoppedOut = GetFieldOr(obj, "isControllersPoppedOut", false),
            IsMetarPoppedOut = GetFieldOr(obj, "isMetarPoppedOut", false),
            IsVStripsPoppedOut = GetFieldOr(obj, "isVStripsPoppedOut", false),
            IsVTdlsPoppedOut = GetFieldOr(obj, "isVTdlsPoppedOut", false),
            IsTerminalPoppedOut = GetFieldOr(obj, "isTerminalPoppedOut", false),
            TerminalSplitRatio = GetFieldOr(obj, "terminalSplitRatio", 0.25),
            GroundSettings = GetFieldOr<Dictionary<string, SavedGroundSettings>>(obj, "groundSettings", []),
            FavoriteVideoMapsByArtcc = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteVideoMapsByArtcc", []),
            FavoriteVideoMapsByAirport = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteVideoMapsByAirport", []),
            FavoriteVideoMapsByScenario = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteVideoMapsByScenario", []),
            FavoriteMetarStationsByScenario = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteMetarStationsByScenario", []),
            FavoriteVideoMapsByPosition = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteVideoMapsByPosition", []),
            FavoriteMetarStationsByPosition = GetFieldOr<Dictionary<string, List<string>>>(obj, "favoriteMetarStationsByPosition", []),
            WindowGeometries = GetFieldOr<Dictionary<string, SavedWindowGeometry>>(obj, "windowGeometries", []),
            Layouts = GetFieldOr<List<SavedLayout>>(obj, "layouts", []),
            LegacyWindowProfiles = GetFieldOr<List<SavedLayout>?>(obj, "windowProfiles", null),
            ShowOnlyActiveAircraft = GetFieldOr(obj, "showOnlyActiveAircraft", false),
            LiveTrafficListFilter = GetFieldOr(obj, "liveTrafficListFilter", nameof(Models.LiveTrafficListFilter.All)),
            TerminalTimestampMode = GetFieldOr(obj, "terminalTimestampMode", nameof(Models.TerminalTimestampMode.WallClock)),
            RendererMode = GetFieldOr(obj, "rendererMode", nameof(Models.RendererMode.Auto)),
            SttDevice = GetFieldOr(obj, "sttDevice", nameof(Models.SttDevice.Cpu)),
            SttEngine = GetFieldOr(obj, "sttEngine", nameof(Models.SttEngine.RasrV2Fp32)),
            SttMode = GetFieldOr(obj, "sttMode", nameof(Models.SttMode.Accurate)),
            ShowTimelineBar = GetFieldOr(obj, "showTimelineBar", false),
            ShowReplayCommandBubbles = GetFieldOr(obj, "showReplayCommandBubbles", true),
            DataGridAlternatingRowColor = GetFieldOr(obj, "dataGridAlternatingRowColor", true),
            LastScenarioFolder = GetFieldOr<string?>(obj, "lastScenarioFolder", null),
            LayoutOverrideFiles = GetFieldOr<List<LayoutOverrideFile>>(obj, "layoutOverrideFiles", []),
            ScenarioEditorLastArtcc = GetFieldOr<string?>(obj, "scenarioEditorLastArtcc", null),
            SpawnPlannerLastFolder = GetFieldOr<string?>(obj, "spawnPlannerLastFolder", null),
            ScenarioMetricsIntervalMinutes = Math.Clamp(
                GetFieldOr(obj, "scenarioMetricsIntervalMinutes", ScenarioMetrics.DefaultIntervalMinutes),
                ScenarioMetrics.MinimumIntervalMinutes,
                ScenarioMetrics.MaximumIntervalMinutes
            ),
            ScenarioMetricsHiddenCards = GetFieldOr<List<string>>(obj, "scenarioMetricsHiddenCards", []),
            NNumberFinderRadiusNm = Math.Clamp(
                GetFieldOr(obj, "nNumberFinderRadiusNm", NNumberFinderDefaultRadiusNm),
                NNumberFinderMinRadiusNm,
                NNumberFinderMaxRadiusNm
            ),
            NNumberFinderMaxRows = Math.Clamp(
                GetFieldOr(obj, "nNumberFinderMaxRows", NNumberFinderDefaultMaxRows),
                NNumberFinderMinRows,
                NNumberFinderMaxRowsLimit
            ),
            NNumberFinderExcludeHelicopters = GetFieldOr(obj, "nNumberFinderExcludeHelicopters", true),
            ScenarioEditorAircraftGrid = GetFieldOr<SavedGridLayout?>(obj, "scenarioEditorAircraftGrid", null),
            LastLiveSession = GetFieldOr<LiveSessionChoice?>(obj, "lastLiveSession", null),
            LastWeatherFolder = GetFieldOr<string?>(obj, "lastWeatherFolder", null),
            Macros = GetFieldOr<List<SavedMacro>>(obj, "macros", []),
            CrcAliasDirectory = GetFieldOr<string?>(obj, "crcAliasDirectory", null),
            SidecarCheckoutFolder = GetFieldOr<string?>(obj, "sidecarCheckoutFolder", null),
            ValidateDctFixes = GetFieldOr(obj, "validateDctFixes", false),
            LegacyEuroScopeMode = GetFieldOr<bool?>(obj, "euroScopeMode", null),
            ScopeFieldMenuStyle = GetFieldOr(obj, "scopeFieldMenuStyle", nameof(Services.ScopeFieldMenuStyle.Tabbed)),
            ScopeFieldMenuLastMode = GetFieldOr(obj, "scopeFieldMenuLastMode", nameof(ScopeFieldMenuMode.Eram)),
            ScopeStarsFieldMenus = GetFieldOr(obj, "scopeStarsFieldMenus", false),
            StarsScopeTextStyle = GetFieldOr(obj, "starsScopeTextStyle", nameof(Services.ScopeTextStyle.Compact)),
            StarsScopeTextSize = GetFieldOr(obj, "starsScopeTextSize", DefaultStarsScopeTextSize),
            EramScopeTextStyle = GetFieldOr(obj, "eramScopeTextStyle", nameof(Services.ScopeTextStyle.Compact)),
            EramScopeTextSize = GetFieldOr(obj, "eramScopeTextSize", DefaultEramScopeTextSize),
            FlashNoLandingClearance = GetFieldOr(obj, "flashNoLandingClearance", true),
            ShowConflictAlerts = GetFieldOr(obj, "showConflictAlerts", true),
            ShowTypeMismatchHints = GetFieldOr(obj, "showTypeMismatchHints", true),
            ShowQuickCommandIcons = GetFieldOr(obj, "showQuickCommandIcons", true),
            AppTheme = GetFieldOr(obj, "appTheme", nameof(AppThemeMode.Dark)),
            TdlsTheme = GetFieldOr(obj, "tdlsTheme", nameof(TdlsThemeMode.FollowApp)),
            ShowAtpa = GetFieldOr(obj, "showAtpa", false),
            SyncStudentDatablockColors = GetFieldOr(obj, "syncStudentDatablockColors", true),
            MarkStudentLimitedDatablocks = GetFieldOr(obj, "markStudentLimitedDatablocks", true),
            SyncStudentLeaderDirection = GetFieldOr(obj, "syncStudentLeaderDirection", false),
            TpaConeHalfAngleDegrees = GetFieldOr(obj, "tpaConeHalfAngleDegrees", 2.0),
            ScrollSensitivity = GetFieldOr(obj, "scrollSensitivity", 1.0),
            AutoClearedToLandGnd = GetFieldOr(obj, "autoClearedToLandGnd", true),
            AutoClearedToLandTwr = GetFieldOr(obj, "autoClearedToLandTwr", false),
            AutoClearedToLandApp = GetFieldOr(obj, "autoClearedToLandApp", true),
            AutoClearedToLandCtr = GetFieldOr(obj, "autoClearedToLandCtr", true),
            MvaHintDefaultGnd = GetFieldOr(obj, "mvaHintDefaultGnd", false),
            MvaHintDefaultTwr = GetFieldOr(obj, "mvaHintDefaultTwr", false),
            MvaHintDefaultApp = GetFieldOr(obj, "mvaHintDefaultApp", true),
            MvaHintDefaultCtr = GetFieldOr(obj, "mvaHintDefaultCtr", true),
            AutoCrossRunwayMode = LoadAutoCrossRunwayMode(obj),
            AutoPullUpToParallel = GetFieldOr(obj, "autoPullUpToParallel", true),
            AutoGoArounds = LoadAutoGoArounds(obj),
            RunScenarioStripMoves = GetFieldOr(obj, "runScenarioStripMoves", true),
            AutoRejectTakeoffOnOccupiedRunway = GetFieldOr(obj, "autoRejectTakeoffOnOccupiedRunway", true),
            AutoArrivalSpacingOnOccupiedRunwayGnd = GetFieldOr(obj, "autoArrivalSpacingOnOccupiedRunwayGnd", true),
            AutoArrivalSpacingOnOccupiedRunwayTwr = GetFieldOr(obj, "autoArrivalSpacingOnOccupiedRunwayTwr", false),
            PreferencesVersion = GetFieldOr(obj, "preferencesVersion", 0),
            SoloTrainingMode = GetFieldOr(obj, "soloTrainingMode", false),
            SoloParkingInitialCallupRatePercent = GetFieldOr(obj, "soloParkingInitialCallupRatePercent", 100),
            SoloArrivalGeneratorRatePercent = GetFieldOr(obj, "soloArrivalGeneratorRatePercent", 100),
            SoloAdvisoryPrefill = GetFieldOr(obj, "soloAdvisoryPrefill", nameof(Services.SoloAdvisoryPrefill.TrueValues)),
            SoloAdvisoryLiveCheck = GetFieldOr(obj, "soloAdvisoryLiveCheck", false),
            RpoShowPilotSpeech = GetFieldOr(obj, "rpoShowPilotSpeech", false),
            SoundCueSayEnabled = GetFieldOr(obj, "soundCueSayEnabled", true),
            SoundCueSaySound = GetFieldOr(obj, "soundCueSaySound", SoundCueSayDefault),
            SoundCueSayFile = GetFieldOr<string?>(obj, "soundCueSayFile", null),
            SoundCueWarningEnabled = GetFieldOr(obj, "soundCueWarningEnabled", true),
            SoundCueWarningSound = GetFieldOr(obj, "soundCueWarningSound", SoundCueWarningDefault),
            SoundCueWarningFile = GetFieldOr<string?>(obj, "soundCueWarningFile", null),
            SoundCueVolume = GetFieldOr(obj, "soundCueVolume", SoundCueVolumeDefault),
            PilotVoiceEnabled = GetFieldOr(obj, "pilotVoiceEnabled", false),
            PilotVoiceVolume = GetFieldOr(obj, "pilotVoiceVolume", 80),
            PilotVoiceRadioFxEnabled = GetFieldOr(obj, "pilotVoiceRadioFxEnabled", true),
            PilotVoiceSpeechRate = GetFieldOr(obj, "pilotVoiceSpeechRate", PilotVoiceSpeechRateDefault),
            LoadedFavoriteSetIds = GetFieldOr<List<string>>(obj, "loadedFavoriteSetIds", []),
            FavoriteSetOrder = GetFieldOr<List<string>>(obj, "favoriteSetOrder", []),
            ShowGlobalFavoriteSet = GetFieldOr(obj, "showGlobalFavoriteSet", true),
            LegacyFavoriteCommands = GetFieldOr<List<LegacyFavoriteCommand>?>(obj, "favoriteCommands", null),
            LegacyFavoriteCommandSets = GetFieldOr<List<LegacyFavoriteCommandSet>?>(obj, "favoriteCommandSets", null),
            LegacyLoadedFavoriteSetNames = GetFieldOr<List<string>?>(obj, "loadedFavoriteSetNames", null),
            FavoritePanelColumns = GetFieldOr(obj, "favoritePanelColumns", 6),
            RecentScenarios = GetFieldOr<List<RecentScenario>>(obj, "recentScenarios", []),
            RecentWeatherFiles = GetFieldOr<List<RecentWeather>>(obj, "recentWeatherFiles", []),
            AircraftSelectKey = GetFieldOr(obj, "aircraftSelectKey", "Add"),
            FocusInputKey = GetFieldOr(obj, "focusInputKey", "OemTilde"),
            TakeControlKey = GetFieldOr(obj, "takeControlKey", "Ctrl+T"),
            RadarDialectKey = GetFieldOr(obj, "radarDialectKey", ""),
            QuickBookmarkKey = GetFieldOr(obj, "quickBookmarkKey", "Ctrl+B"),
            PopOutAircraftListKey = GetFieldOr(obj, "popOutAircraftListKey", "Ctrl+Shift+L"),
            PopOutGroundViewKey = GetFieldOr(obj, "popOutGroundViewKey", "Ctrl+Shift+G"),
            PopOutRadarViewKey = GetFieldOr(obj, "popOutRadarViewKey", "Ctrl+Shift+R"),
            PopOutTerminalKey = GetFieldOr(obj, "popOutTerminalKey", "Ctrl+Shift+E"),
            PopOutControllersKey = GetFieldOr(obj, "popOutControllersKey", "Ctrl+Shift+C"),
            PopOutMetarKey = GetFieldOr(obj, "popOutMetarKey", "Ctrl+Shift+M"),
            FavoritesBarKey = GetFieldOr(obj, "favoritesBarKey", "Ctrl+Shift+F"),
            OpenSettingsKey = GetFieldOr(obj, "openSettingsKey", "Ctrl+OemComma"),
            RaiseWindowsTogether = GetFieldOr(obj, "raiseWindowsTogether", true),
            BackUpSettingsBeforeImport = GetFieldOr(obj, "backUpSettingsBeforeImport", true),
            DiscordRichPresenceEnabled = GetFieldOr(obj, "discordRichPresenceEnabled", true),
            ClearTerminalOnScenarioLoad = GetFieldOr(obj, "clearTerminalOnScenarioLoad", false),
            ShowFavoritesBar = GetFieldOr(obj, "showFavoritesBar", true),
            IsFavoritesPanelOpen = GetFieldOr(obj, "isFavoritesPanelOpen", false),
            IsRundownsWindowOpen = GetFieldOr(obj, "isRundownsWindowOpen", false),
            HiddenTerminalKinds = GetFieldOr<List<string>>(obj, "hiddenTerminalKinds", []),
            GroundShowRunwayLabels = GetFieldOr(obj, "groundShowRunwayLabels", true),
            GroundShowTaxiwayLabels = GetFieldOr(obj, "groundShowTaxiwayLabels", true),
            GroundShowHoldShort = GetFieldOr(obj, "groundShowHoldShort", 0),
            GroundShowParking = GetFieldOr(obj, "groundShowParking", 0),
            GroundShowSpot = GetFieldOr(obj, "groundShowSpot", 0),
            GroundShowAdwMarkings = GetFieldOr(obj, "groundShowAdwMarkings", true),
            GroundShowTaxiRouteOnHover = GetFieldOr(obj, "groundShowTaxiRouteOnHover", true),
            GroundShowAllTaxiRoutes = GetFieldOr(obj, "groundShowAllTaxiRoutes", false),
            GroundDeconflictMode = GetFieldOr(obj, "groundDeconflictMode", 0),
            RadarDeconflictMode = GetFieldOr(obj, "radarDeconflictMode", 0),
            GroundPanZoomLocked = GetFieldOr(obj, "groundPanZoomLocked", false),
            GroundHideDataBlocksByDefault = GetFieldOr(obj, "groundHideDataBlocksByDefault", false),
            GroundShowSatelliteImage = GetFieldOr(obj, "groundShowSatelliteImage", false),
            GroundSatelliteImageBrightness = GetFieldOr(obj, "groundSatelliteImageBrightness", 50),
            AirportEditorShowImagery = GetFieldOr(obj, "airportEditorShowImagery", true),
            AirportEditorImageryBrightness = Math.Clamp(GetFieldOr(obj, "airportEditorImageryBrightness", 50), 0, 100),
            AirportEditorSnapThresholdFt = Math.Clamp(
                GetFieldOr(obj, "airportEditorSnapThresholdFt", DefaultAirportEditorSnapThresholdFt),
                0,
                AirportEditorSnapThresholdMaxFt
            ),
            AirportEditorSnapTaxiwayVertices = GetFieldOr(obj, "airportEditorSnapTaxiwayVertices", true),
            AirportEditorSnapRunwayVertices = GetFieldOr(obj, "airportEditorSnapRunwayVertices", true),
            AirportEditorSnapParking = GetFieldOr(obj, "airportEditorSnapParking", true),
            AirportEditorSnapSpot = GetFieldOr(obj, "airportEditorSnapSpot", true),
            AirportEditorSnapHelipad = GetFieldOr(obj, "airportEditorSnapHelipad", true),
            GroundShowVideoMapOverlay = GetFieldOr(obj, "groundShowVideoMapOverlay", false),
            GroundVideoMapOverlayBrightness = GetFieldOr(obj, "groundVideoMapOverlayBrightness", 70),
            GroundShowYaatLayout = GetFieldOr(obj, "groundShowYaatLayout", true),
            GroundYaatLayoutBrightness = GetFieldOr(obj, "groundYaatLayoutBrightness", 100),
            AssignmentTintEnabled = GetFieldOr(obj, "assignmentTintEnabled", false),
            AssignmentTintColor = GetFieldOr(obj, "assignmentTintColor", "#00FF00"),
            UnassignedTintEnabled = GetFieldOr(obj, "unassignedTintEnabled", false),
            UnassignedTintColor = GetFieldOr(obj, "unassignedTintColor", "#888888"),
            OtherRpoTintEnabled = GetFieldOr(obj, "otherRpoTintEnabled", false),
            OtherRpoTintColor = GetFieldOr(obj, "otherRpoTintColor", "#FFA500"),
            SelectedColor = GetFieldOr(obj, "selectedColor", "#FFFFFF"),
            GroundBackgroundColor = GetFieldOr(obj, "groundBackgroundColor", GroundColorScheme.DefaultBackground),
            GroundTaxiwayColor = GetFieldOr(obj, "groundTaxiwayColor", GroundColorScheme.DefaultTaxiway),
            GroundTaxiLabelColor = GetFieldOr(obj, "groundTaxiLabelColor", GroundColorScheme.DefaultTaxiLabel),
            GroundRampEdgeColor = GetFieldOr(obj, "groundRampEdgeColor", GroundColorScheme.DefaultRampEdge),
            GroundHoldShortColor = GetFieldOr(obj, "groundHoldShortColor", GroundColorScheme.DefaultHoldShort),
            GroundRunwayFillColor = GetFieldOr(obj, "groundRunwayFillColor", GroundColorScheme.DefaultRunwayFill),
            GroundRunwayOutlineColor = GetFieldOr(obj, "groundRunwayOutlineColor", GroundColorScheme.DefaultRunwayOutline),
            GroundAircraftColor = GetFieldOr(obj, "groundAircraftColor", GroundColorScheme.DefaultAircraft),
            GroundDatablockTextColor = GetFieldOr(obj, "groundDatablockTextColor", GroundColorScheme.DefaultDatablockText),
            GroundBrightness = GetFieldOr(obj, "groundBrightness", GroundColorScheme.DefaultBrightness),
            TerminalCommandColor = GetFieldOr(obj, "terminalCommandColor", TerminalColorScheme.DefaultCommand),
            TerminalResponseColor = GetFieldOr(obj, "terminalResponseColor", TerminalColorScheme.DefaultResponse),
            TerminalSystemColor = GetFieldOr(obj, "terminalSystemColor", TerminalColorScheme.DefaultSystem),
            TerminalSayColor = GetFieldOr(obj, "terminalSayColor", TerminalColorScheme.DefaultSay),
            TerminalPilotSpeechColor = GetFieldOr(obj, "terminalPilotSpeechColor", TerminalColorScheme.DefaultPilotSpeech),
            TerminalWarningColor = GetFieldOr(obj, "terminalWarningColor", TerminalColorScheme.DefaultWarning),
            TerminalErrorColor = GetFieldOr(obj, "terminalErrorColor", TerminalColorScheme.DefaultError),
            TerminalChatColor = GetFieldOr(obj, "terminalChatColor", TerminalColorScheme.DefaultChat),
            TerminalTdlsColor = GetFieldOr(obj, "terminalTdlsColor", TerminalColorScheme.DefaultTdls),
            TerminalStripColor = GetFieldOr(obj, "terminalStripColor", TerminalColorScheme.DefaultStrip),
            TerminalControllerSayColor = GetFieldOr(obj, "terminalControllerSayColor", TerminalColorScheme.DefaultControllerSay),
            TerminalWhyColor = GetFieldOr(obj, "terminalWhyColor", TerminalColorScheme.DefaultWhy),
            SignatureHelpPlacement = GetFieldOr(obj, "signatureHelpPlacement", "Above"),
            AutoExpandSuggestionOnEnter = GetFieldOr(obj, "autoExpandSuggestionOnEnter", true),
            DataGridFontSize = GetFieldOr(obj, "dataGridFontSize", 12),
            RadarDatablockFontSize = GetFieldOr(obj, "radarDatablockFontSize", 12),
            RadarFlyoutFontSize = GetFieldOr(obj, "radarFlyoutFontSize", 12),
            StarsDcbScalePercent = GetFieldOr(obj, "starsDcbScalePercent", 100),
            EramToolbarScalePercent = GetFieldOr(obj, "eramToolbarScalePercent", 100),
            ScopeBarScalePercent = GetFieldOr(obj, "scopeBarScalePercent", 100),
            GroundDatablockFontSize = GetFieldOr(obj, "groundDatablockFontSize", 12),
            GroundLabelFontSize = GetFieldOr(obj, "groundLabelFontSize", 13),
            ScenarioNames = GetFieldOr<Dictionary<string, string>>(obj, "scenarioNames", []),
            ScenarioCommandHistory = GetFieldOr<Dictionary<string, List<CommandHistoryEntry>>>(obj, "scenarioCommandHistory", []),
            SoloGoAroundProbabilityPercent = GetFieldOr(obj, "soloGoAroundProbabilityPercent", 0),
            SoloGoAroundProbabilityByScenario = GetFieldOr<Dictionary<string, int>>(obj, "soloGoAroundProbabilityByScenario", []),
            ScopeProfileByPositionType = GetFieldOr<Dictionary<string, string>>(obj, "scopeProfileByPositionType", []),
            ScopeDatablockByPositionType = GetFieldOr<Dictionary<string, string>>(obj, "scopeDatablockByPositionType", []),
            SpeechTelemetryEnabled = GetFieldOr(obj, "speechTelemetryEnabled", false),
            SpeechTelemetryPromptShown = GetFieldOr(obj, "speechTelemetryPromptShown", false),
            QuickCommandLists = (obj["quickCommandLists"] as JsonObject)?.DeepClone().AsObject(),
        };

        return ApplyDefaultServers(result);
    }

    /// <summary>
    /// The stored quick-command lists, leaving out with a warning every situation and entry this build cannot read (an
    /// unknown situation name, a catalog id the catalog no longer has).
    /// </summary>
    private static Dictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>> LoadQuickCommandLists(JsonObject? saved)
    {
        List<QuickCommandListDrop> dropped = [];
        Dictionary<AircraftSituation, IReadOnlyList<QuickCommandEntry>> lists = QuickCommandListsFile.FromSaved(saved, dropped);
        foreach (QuickCommandListDrop drop in dropped)
        {
            if (drop.Entry is null)
            {
                Log.DroppedTheStoredQuickCommandList(drop.Situation, drop.Reason);
            }
            else
            {
                Log.DroppedStoredQuickCommandFromSituation(drop.Entry, drop.Situation, drop.Reason);
            }
        }

        return lists;
    }

    /// <summary>
    /// Canonical default server list. Used (a) to populate the saved-servers list on
    /// first launch when no preferences file exists, and (b) by the Connect dialog's
    /// "Restore defaults" button so a user who accidentally edits or deletes one of
    /// these can put them back without resetting unrelated preferences.
    /// Only the hosted server is a default; anyone running a server locally adds their
    /// own entry via the Connect dialog's "Add" button.
    /// </summary>
    public static IReadOnlyList<SavedServer> DefaultServers { get; } = [new SavedServer("YAAT1", OfficialServerUrl)];

    /// <summary>The hosted YAAT server: the default connection, and the only server speech telemetry is sent to.</summary>
    public const string OfficialServerUrl = "https://yaat1.leftos.dev";

    private static SavedPrefs ApplyDefaultServers(SavedPrefs prefs)
    {
        if (prefs.SavedServers is null or { Count: 0 })
        {
            prefs.SavedServers = [.. DefaultServers.Select(s => new SavedServer(s.Name, s.Url))];
        }

        return prefs;
    }

    /// <summary>
    /// The saved auto-cross mode: <c>autoCrossRunwayMode</c> when the file has it, else the on/off <c>autoCrossRunway</c> an
    /// older file saved, on as <see cref="Yaat.Sim.Data.Airport.AutoCrossRunwayMode.All"/> (what it pre-cleared) and off as
    /// <see cref="Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off"/>. Only the new key is written back.
    /// </summary>
    private static string LoadAutoCrossRunwayMode(JsonObject obj)
    {
        if (obj.ContainsKey("autoCrossRunwayMode"))
        {
            return GetFieldOr(obj, "autoCrossRunwayMode", nameof(Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off));
        }

        return GetFieldOr(obj, "autoCrossRunway", false)
            ? nameof(Yaat.Sim.Data.Airport.AutoCrossRunwayMode.All)
            : nameof(Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off);
    }

    /// <summary>
    /// The saved automatic go-arounds: <c>autoGoArounds</c> (the reason names) when the file has it, else the on/off
    /// <c>autoGoAroundOnOccupiedRunway</c> an older file saved (<see cref="LegacyAutoGoArounds"/>). Only the new key is written back.
    /// </summary>
    private static string LoadAutoGoArounds(JsonObject obj)
    {
        if (obj.ContainsKey("autoGoArounds"))
        {
            string saved = GetFieldOr(obj, "autoGoArounds", AutoGoAroundReasonsExtensions.All.ToString());
            return AutoGoAroundReasonsExtensions.TryParse(saved, out AutoGoAroundReasons reasons)
                ? reasons.ToString()
                : AutoGoAroundReasonsExtensions.All.ToString();
        }

        return LegacyAutoGoArounds(GetFieldOr(obj, "autoGoAroundOnOccupiedRunway", true));
    }

    /// <summary>
    /// The automatic go-arounds the old occupied-runway switch stood for: on, every reason; off, the rest, which it never gated
    /// (traffic spacing and approach quality).
    /// </summary>
    internal static string LegacyAutoGoArounds(bool occupiedRunwayOn) =>
        (occupiedRunwayOn ? AutoGoAroundReasonsExtensions.All : AutoGoAroundReasonsExtensions.SimDefault).ToString();

    private static T GetFieldOr<T>(JsonObject obj, string name, T fallback)
    {
        if (!obj.TryGetPropertyValue(name, out JsonNode? node) || node is null)
        {
            return fallback;
        }

        try
        {
            return node.Deserialize<T>(JsonOptions) ?? fallback;
        }
        catch (JsonException)
        {
            Log.SkippedUnreadablePreferenceField(name);
            return fallback;
        }
    }

    private static void BackupFile(string path)
    {
        lock (FileLock)
        {
            try
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            catch (IOException ex)
            {
                Log.CouldNotBackUpPreferencesFile(ex);
            }
        }
    }

    /// <summary>
    /// Holds every save until the returned scope is disposed, then writes the file once if anything changed, so a
    /// caller that sets many preferences in a row (the Settings window's Apply) writes the file once.
    /// </summary>
    public IDisposable DeferSave()
    {
        _saveDeferrals++;
        return new SaveDeferral(this);
    }

    private int _saveDeferrals;
    private bool _savePending;

    private void EndSaveDeferral()
    {
        _saveDeferrals--;
        if ((_saveDeferrals == 0) && _savePending)
        {
            _savePending = false;
            Save();
        }
    }

    private sealed class SaveDeferral(UserPreferences preferences) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            preferences.EndSaveDeferral();
        }
    }

    private void Save()
    {
        if (_isDefaults)
        {
            throw new InvalidOperationException("UserPreferences: a defaults instance is read-only; change the user's own preferences instead.");
        }

        if (_saveDeferrals > 0)
        {
            _savePending = true;
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);

        // Sync cached conversions back to _data before serializing
        _data.CommandScheme = ToSaved(_commandScheme);
        _data.Macros = [.. _macros.Select(m => new SavedMacro { Name = m.Name, Expansion = m.Expansion })];
        _data.QuickCommandLists = QuickCommandListsFile.ToSaved(_quickCommandLists);

        string json = JsonSerializer.Serialize(_data, JsonOptions);

        lock (FileLock)
        {
            // The lock serializes against concurrent Save and Load calls from other instances.
            AtomicFile.WriteAllText(_filePath, json);
        }
    }

    private static CommandScheme? FromSaved(SavedCommandScheme s)
    {
        var lists = new Dictionary<CanonicalCommandType, List<string>>();

        var defaults = CommandScheme.Default();
        foreach ((CanonicalCommandType type, CommandPattern? pattern) in defaults.Patterns)
        {
            lists[type] = [.. pattern.Aliases];
        }

        foreach ((string? key, SavedPattern? sp) in s.Patterns)
        {
            if (!Enum.TryParse<CanonicalCommandType>(key, out CanonicalCommandType type))
            {
                continue;
            }

            List<string>? aliases = sp.Aliases is { Count: > 0 } ? sp.Aliases : null;

            if (aliases is null)
            {
                continue;
            }

            if (lists.ContainsKey(type))
            {
                lists[type] = aliases;
            }
        }

        CommandSchemeFile.MigrateRetiredAliases(lists);
        return new CommandScheme { Patterns = lists.ToDictionary(kvp => kvp.Key, kvp => new CommandPattern { Aliases = kvp.Value }) };
    }

    private static SavedCommandScheme ToSaved(CommandScheme scheme)
    {
        var defaults = CommandScheme.Default();
        var patterns = new Dictionary<string, SavedPattern>();
        foreach ((CanonicalCommandType type, CommandPattern? pattern) in scheme.Patterns)
        {
            // Only persist aliases that differ from defaults — unmodified commands
            // always pick up the latest default aliases on next load.
            if (defaults.Patterns.TryGetValue(type, out CommandPattern? defaultPattern) && pattern.Aliases.SequenceEqual(defaultPattern.Aliases))
            {
                continue;
            }

            patterns[type.ToString()] = new SavedPattern { Aliases = pattern.Aliases };
        }

        return new SavedCommandScheme { Patterns = patterns };
    }

    private sealed class SavedPrefs
    {
        public SavedCommandScheme? CommandScheme { get; set; }
        public List<SavedServer> SavedServers { get; set; } = [];
        public string LastUsedServerUrl { get; set; } = OfficialServerUrl;
        public string UserInitials { get; set; } = "";
        public string ArtccId { get; set; } = "";
        public bool IsAdminMode { get; set; }
        public string AdminPassword { get; set; } = "";
        public SavedWindowGeometry? MainWindowGeometry { get; set; }
        public SavedWindowGeometry? SettingsWindowGeometry { get; set; }
        public SavedWindowGeometry? TerminalWindowGeometry { get; set; }
        public SavedWindowGeometry? GroundViewWindowGeometry { get; set; }

        /// <summary>The old Radar window's geometry, read only by the v4 migration; null afterwards, so a save drops it.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SavedWindowGeometry? RadarViewWindowGeometry { get; set; }
        public SavedWindowGeometry? DataGridWindowGeometry { get; set; }
        public SavedGridLayout? GridLayout { get; set; }
        public bool AutoAcceptEnabled { get; set; } = true;
        public int AutoAcceptDelaySeconds { get; set; } = 5;
        public int ScenarioBackupsKept { get; set; } = ScenarioBackupsKeptDefault;
        public int CommandRunDelayMinSeconds { get; set; }
        public int CommandRunDelayMaxSeconds { get; set; }
        public string AutoDeleteOverride { get; set; } = "";
        public double? DepartureAutoDeleteDistanceNm { get; set; }
        public bool IsDataGridPoppedOut { get; set; }
        public bool IsGroundViewPoppedOut { get; set; }

        /// <summary>The old Radar window's pop-out state, read only by the v4 migration; null afterwards, so a save drops it.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsRadarViewPoppedOut { get; set; }
        public bool IsScopePoppedOut { get; set; }
        public bool IsControllersPoppedOut { get; set; }
        public bool IsMetarPoppedOut { get; set; }

        /// <summary>The old Radar view's extra windows, read only by the v4 migration; null afterwards, so a save drops them.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SavedExtraView>? ExtraRadarViews { get; set; }
        public List<SavedExtraView> ExtraGroundViews { get; set; } = [];
        public bool IsVStripsPoppedOut { get; set; }
        public bool IsVTdlsPoppedOut { get; set; }
        public bool IsTerminalPoppedOut { get; set; }

        public Dictionary<string, SavedGroundSettings> GroundSettings { get; set; } = [];
        public Dictionary<string, List<string>> FavoriteVideoMapsByArtcc { get; set; } = [];
        public Dictionary<string, List<string>> FavoriteVideoMapsByAirport { get; set; } = [];

        // The favourites of a scenario with no student position, keyed by its file-safe scenario id.
        public Dictionary<string, List<string>> FavoriteVideoMapsByScenario { get; set; } = [];
        public Dictionary<string, List<string>> FavoriteMetarStationsByScenario { get; set; } = [];

        // The favourites kept per student position (callsign uppercased). The old Radar view's per-scenario settings
        // (radarSettings) are dropped deliberately, not migrated: this type no longer names them, so the next save leaves
        // them out.
        public Dictionary<string, List<string>> FavoriteVideoMapsByPosition { get; set; } = [];
        public Dictionary<string, List<string>> FavoriteMetarStationsByPosition { get; set; } = [];
        public Dictionary<string, double> GroundRotationByAirport { get; set; } = [];
        public Dictionary<string, SavedWindowGeometry> WindowGeometries { get; set; } = [];
        public List<SavedLayout> Layouts { get; set; } = [];

        // The layout the View > Layout named save writes over; see LoadedLayoutName.
        public string? LoadedLayoutName { get; set; }

        // Layouts were saved as window profiles under this key; kept deserializable only so the load-time rename
        // (MigrateLegacyWindowProfiles) can move them into Layouts, nulled (and thus dropped from the file) afterwards.
        [JsonPropertyName("windowProfiles")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SavedLayout>? LegacyWindowProfiles { get; set; }
        public bool ShowOnlyActiveAircraft { get; set; }
        public bool ShowTimelineBar { get; set; }
        public bool ShowReplayCommandBubbles { get; set; } = true;
        public bool DataGridAlternatingRowColor { get; set; } = true;
        public string? LastActiveRoomId { get; set; }
        public string? LastScenarioFolder { get; set; }
        public List<LayoutOverrideFile> LayoutOverrideFiles { get; set; } = [];
        public string? ScenarioEditorLastArtcc { get; set; }
        public string? SpawnPlannerLastFolder { get; set; }
        public int ScenarioMetricsIntervalMinutes { get; set; } = ScenarioMetrics.DefaultIntervalMinutes;
        public List<string> ScenarioMetricsHiddenCards { get; set; } = [];
        public int NNumberFinderRadiusNm { get; set; } = NNumberFinderDefaultRadiusNm;
        public int NNumberFinderMaxRows { get; set; } = NNumberFinderDefaultMaxRows;
        public bool NNumberFinderExcludeHelicopters { get; set; } = true;
        public SavedGridLayout? ScenarioEditorAircraftGrid { get; set; }
        public LiveSessionChoice? LastLiveSession { get; set; }
        public string? LastWeatherFolder { get; set; }
        public List<SavedMacro> Macros { get; set; } = [];
        public string? CrcAliasDirectory { get; set; }
        public string? SidecarCheckoutFolder { get; set; }
        public bool ValidateDctFixes { get; set; }

        // The EuroScope-mode preference the EuroScope profile replaced, kept deserializable only so the v6 migration
        // (MigrateEuroScopeMode) can read it; nulled (and thus dropped from the file) afterwards.
        [JsonPropertyName("euroScopeMode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? LegacyEuroScopeMode { get; set; }

        // ScopeFieldMenuStyle and ScopeFieldMenuMode names, stored as strings so enum reordering can't misassign them.
        public string ScopeFieldMenuStyle { get; set; } = nameof(Services.ScopeFieldMenuStyle.Tabbed);
        public string ScopeFieldMenuLastMode { get; set; } = nameof(ScopeFieldMenuMode.Eram);
        public bool ScopeStarsFieldMenus { get; set; }

        // ScopeTextStyle names, stored as strings so enum reordering can't misassign them; sizes are CRC's ladder indices.
        public string StarsScopeTextStyle { get; set; } = nameof(Services.ScopeTextStyle.Compact);
        public int StarsScopeTextSize { get; set; } = DefaultStarsScopeTextSize;
        public string EramScopeTextStyle { get; set; } = nameof(Services.ScopeTextStyle.Compact);
        public int EramScopeTextSize { get; set; } = DefaultEramScopeTextSize;

        public bool FlashNoLandingClearance { get; set; } = true;
        public bool ShowConflictAlerts { get; set; } = true;
        public bool ShowTypeMismatchHints { get; set; } = true;
        public bool ShowQuickCommandIcons { get; set; } = true;
        public string AppTheme { get; set; } = nameof(AppThemeMode.Dark);
        public string TdlsTheme { get; set; } = nameof(TdlsThemeMode.FollowApp);
        public bool ShowAtpa { get; set; }
        public bool ShowSpeechBubbles { get; set; }
        public double SpeechBubbleDurationMultiplier { get; set; } = 1.0;
        public bool ShowWarningSpeechBubbles { get; set; }
        public bool SpeechBubblesStayUntilClicked { get; set; }
        public bool AlwaysShowGroundBubblesOnRadar { get; set; }
        public bool SyncStudentDatablockColors { get; set; } = true;
        public bool MarkStudentLimitedDatablocks { get; set; } = true;
        public bool SyncStudentLeaderDirection { get; set; }
        public double TpaConeHalfAngleDegrees { get; set; } = 2.0;
        public double ScrollSensitivity { get; set; } = 1.0;
        public bool AutoClearedToLandGnd { get; set; } = true;
        public bool AutoClearedToLandTwr { get; set; }
        public bool AutoClearedToLandApp { get; set; } = true;
        public bool AutoClearedToLandCtr { get; set; } = true;
        public bool MvaHintDefaultGnd { get; set; }
        public bool MvaHintDefaultTwr { get; set; }
        public bool MvaHintDefaultApp { get; set; } = true;
        public bool MvaHintDefaultCtr { get; set; } = true;

        // An AutoCrossRunwayMode name, stored as a string (like SoloAdvisoryPrefill) so enum reordering can't misassign it.
        public string AutoCrossRunwayMode { get; set; } = nameof(Yaat.Sim.Data.Airport.AutoCrossRunwayMode.Off);
        public bool AutoPullUpToParallel { get; set; } = true;
        public string AutoGoArounds { get; set; } = AutoGoAroundReasonsExtensions.All.ToString();
        public bool RunScenarioStripMoves { get; set; } = true;
        public bool AutoRejectTakeoffOnOccupiedRunway { get; set; } = true;
        public bool AutoArrivalSpacingOnOccupiedRunwayGnd { get; set; } = true;
        public bool AutoArrivalSpacingOnOccupiedRunwayTwr { get; set; }

        // A fresh install writes the current version; a file from before the field existed reads as 0 (see Load).
        public int PreferencesVersion { get; set; } = CurrentPreferencesVersion;

        // How far the VFR-only command set opens up for IFR aircraft: "None", "EnterFinalOnly",
        // or "All". Stored as a string (like RendererMode) so enum reordering can't misassign it.
        // Default lets EF through, which is what an IFR arrival flying a visual needs (issue #317).
        public string VfrCommandsForIfr { get; set; } = nameof(Sim.Commands.VfrCommandsForIfr.EnterFinalOnly);
        public bool SoloTrainingMode { get; set; }
        public int SoloParkingInitialCallupRatePercent { get; set; } = 100;
        public int SoloArrivalGeneratorRatePercent { get; set; } = 100;

        // A SoloAdvisoryPrefill name, stored as a string (like VfrCommandsForIfr) so enum reordering can't misassign it.
        public string SoloAdvisoryPrefill { get; set; } = nameof(Services.SoloAdvisoryPrefill.TrueValues);
        public bool SoloAdvisoryLiveCheck { get; set; }

        // Global default per-approach pilot-go-around probability (0–100). Seeds the
        // Scenario Setup dialog when no per-scenario override is present. Default 0 =
        // no random GAs (existing behavior preserved).
        public int SoloGoAroundProbabilityPercent { get; set; }

        // Per-scenario override of the pilot-go-around probability, keyed by ScenarioId
        // (same key used by ScenarioCommandHistory). Missing key falls back to the
        // global default above.
        public Dictionary<string, int> SoloGoAroundProbabilityByScenario { get; set; } = [];

        // The YAAT Scope profile picked by hand, keyed by the room's student position type (GND, TWR, APP, CTR), or "*" for rooms
        // with none (UserPreferences.NoPositionTypeKey).
        public Dictionary<string, string> ScopeProfileByPositionType { get; set; } = [];

        // The YAAT Scope datablock setting picked by hand, keyed as ScopeProfileByPositionType is.
        public Dictionary<string, string> ScopeDatablockByPositionType { get; set; } = [];
        public bool RpoShowPilotSpeech { get; set; }
        public bool SoundCueSayEnabled { get; set; } = true;
        public string SoundCueSaySound { get; set; } = SoundCueSayDefault;
        public string? SoundCueSayFile { get; set; }
        public bool SoundCueWarningEnabled { get; set; } = true;
        public string SoundCueWarningSound { get; set; } = SoundCueWarningDefault;
        public string? SoundCueWarningFile { get; set; }
        public int SoundCueVolume { get; set; } = SoundCueVolumeDefault;
        public bool PilotVoiceEnabled { get; set; }
        public int PilotVoiceVolume { get; set; } = 80;
        public bool PilotVoiceRadioFxEnabled { get; set; } = true;
        public double PilotVoiceSpeechRate { get; set; } = PilotVoiceSpeechRateDefault;
        public List<string> LoadedFavoriteSetIds { get; set; } = [];
        public List<string> FavoriteSetOrder { get; set; } = [];
        public bool ShowGlobalFavoriteSet { get; set; } = true;

        // Pre-identity-model favorites storage, kept deserializable only so the one-time
        // FavoriteLegacyMigration can read it; nulled (and thus dropped from the file) afterwards.
        [JsonPropertyName("favoriteCommands")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<LegacyFavoriteCommand>? LegacyFavoriteCommands { get; set; }

        [JsonPropertyName("favoriteCommandSets")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<LegacyFavoriteCommandSet>? LegacyFavoriteCommandSets { get; set; }

        [JsonPropertyName("loadedFavoriteSetNames")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? LegacyLoadedFavoriteSetNames { get; set; }
        public int FavoritePanelColumns { get; set; } = 6;
        public List<RecentScenario> RecentScenarios { get; set; } = [];
        public List<RecentWeather> RecentWeatherFiles { get; set; } = [];
        public string AircraftSelectKey { get; set; } = "Add";
        public string FocusInputKey { get; set; } = "OemTilde";
        public string TakeControlKey { get; set; } = "Ctrl+T";
        public string RadarDialectKey { get; set; } = "";
        public string QuickBookmarkKey { get; set; } = "Ctrl+B";
        public string PopOutAircraftListKey { get; set; } = "Ctrl+Shift+L";
        public string PopOutGroundViewKey { get; set; } = "Ctrl+Shift+G";
        public string PopOutRadarViewKey { get; set; } = "Ctrl+Shift+R";
        public string PopOutTerminalKey { get; set; } = "Ctrl+Shift+E";
        public string PopOutControllersKey { get; set; } = "Ctrl+Shift+C";
        public string PopOutMetarKey { get; set; } = "Ctrl+Shift+M";
        public string FavoritesBarKey { get; set; } = "Ctrl+Shift+F";
        public string OpenSettingsKey { get; set; } = "Ctrl+OemComma";
        public bool RaiseWindowsTogether { get; set; } = true;
        public bool BackUpSettingsBeforeImport { get; set; } = true;
        public bool DiscordRichPresenceEnabled { get; set; } = true;
        public bool ClearTerminalOnScenarioLoad { get; set; }
        public bool ShowFavoritesBar { get; set; } = true;
        public bool IsFavoritesPanelOpen { get; set; }
        public bool IsRundownsWindowOpen { get; set; }
        public List<string> HiddenTerminalKinds { get; set; } = [];
        public bool GroundShowRunwayLabels { get; set; } = true;
        public bool GroundShowTaxiwayLabels { get; set; } = true;
        public int GroundShowHoldShort { get; set; }
        public int GroundShowParking { get; set; }
        public int GroundShowSpot { get; set; }
        public bool GroundShowAdwMarkings { get; set; } = true;
        public bool GroundShowTaxiRouteOnHover { get; set; } = true;
        public bool GroundShowAllTaxiRoutes { get; set; }
        public int GroundDeconflictMode { get; set; }
        public int RadarDeconflictMode { get; set; }
        public bool GroundPanZoomLocked { get; set; }
        public bool GroundHideDataBlocksByDefault { get; set; }
        public bool GroundShowSatelliteImage { get; set; }
        public int GroundSatelliteImageBrightness { get; set; } = 50;
        public bool AirportEditorShowImagery { get; set; } = true;
        public int AirportEditorImageryBrightness { get; set; } = 50;
        public int AirportEditorSnapThresholdFt { get; set; } = DefaultAirportEditorSnapThresholdFt;
        public bool AirportEditorSnapTaxiwayVertices { get; set; } = true;
        public bool AirportEditorSnapRunwayVertices { get; set; } = true;
        public bool AirportEditorSnapParking { get; set; } = true;
        public bool AirportEditorSnapSpot { get; set; } = true;
        public bool AirportEditorSnapHelipad { get; set; } = true;
        public bool GroundShowVideoMapOverlay { get; set; }
        public int GroundVideoMapOverlayBrightness { get; set; } = 70;
        public bool GroundShowYaatLayout { get; set; } = true;
        public int GroundYaatLayoutBrightness { get; set; } = 100;
        public bool AssignmentTintEnabled { get; set; }
        public string AssignmentTintColor { get; set; } = "#00FF00";
        public bool UnassignedTintEnabled { get; set; }
        public string UnassignedTintColor { get; set; } = "#888888";
        public bool OtherRpoTintEnabled { get; set; }
        public string OtherRpoTintColor { get; set; } = "#FFA500";
        public string SelectedColor { get; set; } = "#FFFFFF";
        public string GroundBackgroundColor { get; set; } = GroundColorScheme.DefaultBackground;
        public string GroundTaxiwayColor { get; set; } = GroundColorScheme.DefaultTaxiway;
        public string GroundTaxiLabelColor { get; set; } = GroundColorScheme.DefaultTaxiLabel;
        public string GroundRampEdgeColor { get; set; } = GroundColorScheme.DefaultRampEdge;
        public string GroundHoldShortColor { get; set; } = GroundColorScheme.DefaultHoldShort;
        public string GroundRunwayFillColor { get; set; } = GroundColorScheme.DefaultRunwayFill;
        public string GroundRunwayOutlineColor { get; set; } = GroundColorScheme.DefaultRunwayOutline;
        public string GroundAircraftColor { get; set; } = GroundColorScheme.DefaultAircraft;
        public string GroundDatablockTextColor { get; set; } = GroundColorScheme.DefaultDatablockText;
        public int GroundBrightness { get; set; } = GroundColorScheme.DefaultBrightness;
        public string TerminalCommandColor { get; set; } = TerminalColorScheme.DefaultCommand;
        public string TerminalResponseColor { get; set; } = TerminalColorScheme.DefaultResponse;
        public string TerminalSystemColor { get; set; } = TerminalColorScheme.DefaultSystem;
        public string TerminalSayColor { get; set; } = TerminalColorScheme.DefaultSay;
        public string TerminalPilotSpeechColor { get; set; } = TerminalColorScheme.DefaultPilotSpeech;
        public string TerminalWarningColor { get; set; } = TerminalColorScheme.DefaultWarning;
        public string TerminalErrorColor { get; set; } = TerminalColorScheme.DefaultError;
        public string TerminalChatColor { get; set; } = TerminalColorScheme.DefaultChat;
        public string TerminalTdlsColor { get; set; } = TerminalColorScheme.DefaultTdls;
        public string TerminalStripColor { get; set; } = TerminalColorScheme.DefaultStrip;
        public string TerminalControllerSayColor { get; set; } = TerminalColorScheme.DefaultControllerSay;
        public string TerminalWhyColor { get; set; } = TerminalColorScheme.DefaultWhy;
        public string SignatureHelpPlacement { get; set; } = "Above";
        public bool AutoExpandSuggestionOnEnter { get; set; } = true;
        public int DataGridFontSize { get; set; } = 12;
        public int RadarDatablockFontSize { get; set; } = 12;
        public int RadarFlyoutFontSize { get; set; } = 12;
        public int GroundDatablockFontSize { get; set; } = 12;
        public int GroundLabelFontSize { get; set; } = 13;
        public int TerminalFontSize { get; set; } = 12;

        // Which timestamp the terminal shows per line: "WallClock", "SimElapsed", or "Both".
        // Stored as a string (like HiddenTerminalKinds) so enum reordering can't misassign it.
        public string TerminalTimestampMode { get; set; } = nameof(Models.TerminalTimestampMode.WallClock);

        // Aircraft List treatment of live-traffic shadows: "All", "HideLive", or "OnlyLive" (string for the same reason).
        public string LiveTrafficListFilter { get; set; } = nameof(Models.LiveTrafficListFilter.All);

        // GPU rendering backend override, applied on macOS only. Stored as a string so enum
        // reordering can't misassign it. "Auto" lets the platform pick (Metal on macOS).
        public string RendererMode { get; set; } = nameof(Models.RendererMode.Auto);

        // Where speech recognition runs: "Cpu" or "Gpu". Stored as a string so enum reordering can't misassign it.
        public string SttDevice { get; set; } = nameof(Models.SttDevice.Cpu);

        // Which speech-recognition model transcribes: "RasrV2Fp32", "RasrV2Int8" or "Whisper" (string for the same reason).
        public string SttEngine { get; set; } = nameof(Models.SttEngine.RasrV2Fp32);

        // How speech recognition trades accuracy against latency: "Accurate" or "Fast" (string for the same reason).
        public string SttMode { get; set; } = nameof(Models.SttMode.Accurate);
        public int InterfaceFontSize { get; set; } = 12;
        public int StripsZoomPercent { get; set; } = 80;
        public int TdlsZoomPercent { get; set; } = 100;

        // The Scope bar scales (percent), one per bar kind; read back through NormalizeBarScales.
        public int StarsDcbScalePercent { get; set; } = 100;
        public int EramToolbarScalePercent { get; set; } = 100;
        public int ScopeBarScalePercent { get; set; } = 100;

        // Student strips tab split layout — StripsSplitMode enum name string
        // (the enum lives in Yaat.Client) plus the first-pane fraction.
        public string VStripsSplitMode { get; set; } = "None";
        public double VStripsSplitRatio { get; set; } = 0.5;

        // The docked terminal's share of the main window's tabs + terminal height.
        public double TerminalSplitRatio { get; set; } = 0.25;

        public Dictionary<string, string> ScenarioNames { get; set; } = [];

        // Per-scenario primary airport id (e.g. "KOAK"), keyed by ScenarioId. Recorded
        // whenever a scenario is active so the Copy View Settings dialog can label map
        // positions by airport and warn when copying view position across airports.
        public Dictionary<string, string> ScenarioAirports { get; set; } = [];

        // Per-scenario up-arrow recall history. Keyed by ActiveScenarioId; values are
        // ordered newest-first, capped at 50 entries by MainViewModel before save.
        // Discarded for commands typed while no scenario is active.
        public Dictionary<string, List<CommandHistoryEntry>> ScenarioCommandHistory { get; set; } = [];

        // Speech recognition. With the LM-Kit engine swap, WhisperModelSize and LlmModelPath
        // hold LM-Kit model sources — curated IDs (e.g. "whisper-medium", "gemma4:e4b"),
        // absolute file paths, or http(s) URIs. The previous values like "base.en" (Whisper.net
        // ggml suffix) and explicit GGUF paths still resolve correctly through the same
        // dispatch logic in WhisperSttEngine.EnsureLoaded / LocalLlmService.EnsureLoaded.
        // LlmGpuLayers: -1 = auto, 0 = CPU only, N = offload N layers.
        //
        // The model defaults must stay equal to LmKitModelCatalog.RecommendedWhisperId /
        // RecommendedLlmId (literals here because Yaat.Client.Core cannot reference the catalog;
        // SpeechModelDefaultsTests enforces the equality). The Whisper default is jacktol's
        // ATC-domain medium fine-tune (ggml conversion, loaded via the engine's URI path) —
        // it beat whisper-large-turbo3 on both accuracy and warm latency in the real-mic eval
        // corpus. gemma4:e4b is the model the grammar-constrained fallback was validated
        // against — qwen3.5:4b emitted end-of-generation for every input under the
        // canonical-command grammar.
        public bool SpeechEnabled { get; set; }
        public string WhisperModelSize { get; set; } =
            "https://huggingface.co/borisdiakur/whisper-finetuned-for-ATC-ggml/resolve/main/whisper-medium-v3-finetuned-for-ATC-ggml.bin";
        public string LlmModelPath { get; set; } = "gemma4:e4b";
        public int LlmGpuLayers { get; set; } = -1;

        // Opt-in speech-sample capture. When true, every push-to-talk session is persisted as
        // {audio.wav + session.json} under %LOCALAPPDATA%/yaat/speech-samples/, FIFO-evicted to
        // stay within SpeechSampleCacheMaxMb. Users review and export samples from the Speech
        // Debug window, and — when SpeechTelemetryEnabled is also on — the sample is marked for
        // automatic upload to the connected server instead of being exported by hand.
        public bool SpeechSampleCaptureEnabled { get; set; }
        public int SpeechSampleCacheMaxMb { get; set; } = 50;

        // Opt-in speech telemetry. When true, samples captured locally are queued for upload to
        // the connected yaat-server, which implies capture (SpeechSampleCaptureEnabled is forced
        // on). SpeechTelemetryPromptShown records that the consent dialog has been shown once so
        // it isn't re-raised on every launch.
        public bool SpeechTelemetryEnabled { get; set; }
        public bool SpeechTelemetryPromptShown { get; set; }

        // Only the situations whose quick-command list the controller changed, by situation name; an absent situation
        // takes QuickCommandDefaults, so improved defaults reach everyone who never customised it.
        public JsonObject? QuickCommandLists { get; set; }
        public string PttKey { get; set; } = "RightCtrl";
        public string AudioInputDevice { get; set; } = "";
        public string AudioOutputDevice { get; set; } = "";

        // Auto-focus the command input box after a successful PTT/STT transcription so the user
        // can press Enter to send the recognized command without having to mouse to the input.
        // Defaults to true because that's what the Settings checkbox starts at — the default is
        // also the recommended workflow per the user's request.
        public bool AutoFocusInputAfterSpeech { get; set; } = true;
    }

    private sealed class SavedCommandScheme
    {
        public Dictionary<string, SavedPattern> Patterns { get; set; } = [];
    }

    private sealed class SavedPattern
    {
        public List<string>? Aliases { get; set; }
    }
}

public sealed class SavedWindowGeometry
{
    public int X { get; set; }
    public int Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool IsMaximized { get; set; }
    public bool IsMinimized { get; set; }
    public int ScreenIndex { get; set; }
    public bool IsTopmost { get; set; }
}

public sealed class SavedGridLayout
{
    public List<string>? ColumnOrder { get; set; }
    public string? SortColumn { get; set; }
    public ListSortDirection? SortDirection { get; set; }
    public Dictionary<string, double>? ColumnWidths { get; set; }
    public List<string>? HiddenColumns { get; set; }
}

/// <summary>
/// One extra Ground View or Scope window: its instance number (always ≥ 2 — the docked or primary view is the
/// implicit #1) and the base airport it was opened on. The ordinal keys the window geometry
/// ("GroundView#2", "ScopeView#2") and, for a Ground View, its per-scenario view settings ("{scenarioId}#2"); the
/// airport decides the layout of a Ground View, and is "" for a Scope window, which has none.
/// </summary>
public sealed record SavedExtraView(int Ordinal, string AirportId);

/// <summary>
/// A named snapshot of the entire window arrangement (positions, sizes,
/// pop-out / dock state, and DataGrid columns). Restored on demand from the
/// View → Layout menu so the user can switch quickly between layouts
/// tuned for different roles (e.g. GC vs LC).
/// </summary>
public sealed class SavedLayout
{
    public string Name { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime ModifiedUtc { get; set; }

    /// <summary>
    /// Per-window outer geometry keyed by the same name <see cref="WindowGeometryHelper"/>
    /// uses (e.g. "Main", "GroundView", "VStripsView:KSFO_TWR"). Keys whose windows are
    /// not open at apply time get written into the per-window preferences so the next
    /// time that window opens it picks up the layout's geometry.
    /// </summary>
    public Dictionary<string, SavedWindowGeometry> WindowGeometries { get; set; } = [];

    /// <summary>True when the Terminal is in its own window rather than docked, at capture time.</summary>
    public bool IsTerminalPoppedOut { get; set; }
    public bool IsDataGridPoppedOut { get; set; }
    public bool IsGroundViewPoppedOut { get; set; }

    /// <summary>
    /// The old Radar view's pop-out state, read only by the v4 migration (<see cref="UserPreferences.MigrateRadarWindows"/>),
    /// which nulls it so a save drops it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsRadarViewPoppedOut { get; set; }
    public bool IsControllersPoppedOut { get; set; }
    public bool IsMetarPoppedOut { get; set; }

    /// <summary>
    /// Whether the primary Scope was popped out into its own window at capture time. Null on layouts captured before the
    /// Scope was a layout part — applying such a layout leaves the Scope as it is (same convention as
    /// <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public bool? IsScopePoppedOut { get; set; }

    /// <summary>
    /// The extra Scope windows open at capture time (ordinals ≥ 2; the primary Scope is #1), each with
    /// <see cref="SavedExtraView.AirportId"/> "" since a Scope window has no airport; their geometries ride in
    /// <see cref="WindowGeometries"/> under the matching "ScopeView#n" keys. Null on layouts captured before the Scope was
    /// a layout part — applying such a layout leaves the extra Scope windows as they are.
    /// </summary>
    public List<SavedExtraView>? ExtraScopeViews { get; set; }

    /// <summary>
    /// The docked terminal's share of the main window's tabs + terminal height at capture time. Applied only when the
    /// layout leaves the terminal docked. Null on layouts captured before the size was saved — applying such a layout
    /// leaves the current split as it is (same convention as <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public double? TerminalSplitRatio { get; set; }

    /// <summary>
    /// The old Radar view's extra windows, read only by the v4 migration (<see cref="UserPreferences.MigrateRadarWindows"/>),
    /// which nulls them so a save drops them.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<SavedExtraView>? ExtraRadarViews { get; set; }

    /// <summary>
    /// The extra Ground View windows open at capture time (ordinals ≥ 2; the docked view is #1), each with the airport it
    /// was opened on; their geometries ride in <see cref="WindowGeometries"/> under the matching "GroundView#n" keys. A
    /// layout captured before extra windows existed deserializes as empty, and applying it closes any extras — a layout is
    /// the whole arrangement, not a partial overlay.
    /// </summary>
    public List<SavedExtraView> ExtraGroundViews { get; set; } = [];

    /// <summary>DataGrid column order / widths / sort / hidden columns at capture time.</summary>
    public SavedGridLayout? DataGridLayout { get; set; }

    /// <summary>
    /// Ids of the named favorite sets loaded at capture time, in load order. Applying the layout
    /// loads exactly these sets (ids without a matching set are skipped). Null on layouts captured
    /// before favorite sets existed — applying such a layout leaves the loaded sets untouched.
    /// </summary>
    public List<string>? LoadedFavoriteSetIds { get; set; }

    /// <summary>
    /// The bar order of the favorite sets at capture time (<see cref="UserPreferences.FavoriteSetOrder"/>: slot tokens and
    /// named-set ids). Applying the layout restores exactly this order. Null on layouts captured before the order was
    /// saved — applying such a layout leaves the current order untouched (same convention as
    /// <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public List<string>? FavoriteSetOrder { get; set; }

    /// <summary>
    /// Whether the Global favorite set was shown at capture time (<see cref="UserPreferences.ShowGlobalFavoriteSet"/>).
    /// Null on layouts captured before Global could be turned off — applying such a layout leaves it as it is (same
    /// convention as <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public bool? ShowGlobalFavoriteSet { get; set; }

    /// <summary>
    /// Whether the favorites bar was shown at capture time. Null on layouts captured before the
    /// bar became independently toggleable — applying such a layout leaves the current state
    /// untouched (same convention as <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public bool? ShowFavoritesBar { get; set; }

    /// <summary>
    /// Whether the pop-out Favorites Panel window was open at capture time. Null on layouts
    /// captured before the panel's open state was captured — applying such a layout leaves the
    /// panel as it is (same convention as <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public bool? IsFavoritesPanelOpen { get; set; }

    /// <summary>
    /// Whether the Rundowns window was open at capture time. Null on layouts captured before the window's open state was
    /// captured; applying such a layout leaves the window as it is.
    /// </summary>
    public bool? IsRundownsWindowOpen { get; set; }

    /// <summary>
    /// The Strips and vTDLS tabs open at capture time beside the student's own. Null on layouts captured before
    /// open tabs were saved — applying such a layout leaves the open tabs as they are (same convention as
    /// <see cref="LoadedFavoriteSetIds"/>).
    /// </summary>
    public SavedOpenTabs? OpenTabs { get; set; }

    /// <summary>Pre-identity-model loaded-set names; converted to ids and nulled by the one-time migration.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? LoadedFavoriteSetNames { get; set; }
}

/// <summary>
/// The extra Strips and vTDLS tabs a layout opens, as facility ids in tab order. The student's own tab is always open
/// and never listed; a facility listed twice under <see cref="Strips"/> is two views of it.
/// </summary>
public sealed class SavedOpenTabs
{
    public List<string> Strips { get; set; } = [];
    public List<string> Tdls { get; set; } = [];
}

/// <summary>A live-session pick: the position to stand at, its display label, the airport to show, the ceiling and the traffic filter.</summary>
public sealed class LiveSessionChoice
{
    public string PositionId { get; set; } = "";
    public string PositionLabel { get; set; } = "";
    public string AirportId { get; set; } = "";
    public int CeilingFt { get; set; }

    /// <summary>Traffic filter in <see cref="Yaat.Sim.LiveTraffic.LiveTrafficFilter"/> canonical form; empty = everything in scope.</summary>
    public string Filter { get; set; } = "";

    /// <summary>A past feed instant to open the session at (DVR); never remembered — a fresh session starts at now.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTimeOffset? StartUtc { get; set; }
}

public sealed class RecentScenario
{
    public string FilePath { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ApiId { get; set; }

    public bool IsApi => ApiId is not null;
    public string Key => ApiId ?? FilePath;
}

/// <summary>A local airport layout override file the Load Scenario window loads with, and the airport it overrides.</summary>
/// <param name="AirportId">The airport the file's map is of, as the picker shows it.</param>
/// <param name="FilePath">The GeoJSON file's path on this machine.</param>
public sealed record LayoutOverrideFile(string AirportId, string FilePath);

public sealed class RecentWeather
{
    public string FilePath { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ApiId { get; set; }

    public bool IsApi => ApiId is not null;
    public string Key => ApiId ?? FilePath;
}

public sealed class SavedMacro
{
    public string Name { get; set; } = "";
    public string Expansion { get; set; } = "";
}

/// <summary>
/// Scope a favorited video map is saved under: the whole ARTCC, the scenario's primary airport, the scenario's student
/// position callsign, or, for a scenario with none, the scenario itself.
/// </summary>
public enum FavoriteMapScope
{
    Artcc,
    Airport,
    Position,
    Scenario,
}

/// <summary>
/// Scope a favorited METAR station is saved under: the scenario's student position, or, for a scenario with no student
/// position, the scenario itself.
/// </summary>
public enum FavoriteMetarScope
{
    Position,
    Scenario,
}

/// <summary>
/// Which surface a click on an ERAM block's altitude, heading or speed opens: CRC's simple menu, the detailed popup with an
/// ERAM | PILOT tab strip, or the detailed popup with both columns side by side. Stored by name; the Settings choice follows
/// this order (<see cref="ScopeFieldMenuStyleLabels"/>).
/// </summary>
public enum ScopeFieldMenuStyle
{
    Simple,
    Tabbed,
    SideBySide,
}

/// <summary>The words the "ERAM field menus" choice shows for each <see cref="ScopeFieldMenuStyle"/>.</summary>
public static class ScopeFieldMenuStyleLabels
{
    /// <summary>One label per <see cref="ScopeFieldMenuStyle"/> value, indexed by the value.</summary>
    public static IReadOnlyList<string> Options { get; } = ["Simple (CRC)", "Tabbed", "Side by side"];
}

/// <summary>
/// How a Scope draws STARS or ERAM datablock text: compact (the monospace system font at the CHAR size) or realistic
/// (Terminus Bold from its bitmap strikes at CRC's size ladder). Stored by name; the Settings choice follows this order
/// (<see cref="ScopeTextStyleLabels"/>).
/// </summary>
public enum ScopeTextStyle
{
    Compact,
    Realistic,
}

/// <summary>The words the "STARS text" and "ERAM text" choices show for each <see cref="ScopeTextStyle"/>.</summary>
public static class ScopeTextStyleLabels
{
    /// <summary>One label per <see cref="ScopeTextStyle"/> value, indexed by the value.</summary>
    public static IReadOnlyList<string> Options { get; } = ["Compact", "Realistic"];
}

/// <summary>Which column of an ERAM field menu a command came from: the ERAM scope-data entry or the pilot command.</summary>
public enum ScopeFieldMenuMode
{
    Eram,
    Pilot,
}

public sealed class SavedGroundSettings
{
    public double CenterLat { get; set; }
    public double CenterLon { get; set; }
    public double Zoom { get; set; } = 1.0;
    public double Rotation { get; set; }
    public bool IsPanZoomLocked { get; set; }
    public bool ShowRunwayLabels { get; set; } = true;
    public bool ShowTaxiwayLabels { get; set; } = true;
    public GroundFilterMode ShowHoldShort { get; set; }
    public GroundFilterMode ShowParking { get; set; }
    public GroundFilterMode ShowSpot { get; set; }
    public bool ShowAdwMarkings { get; set; } = true;

    public SavedGroundSettings Clone() =>
        new()
        {
            CenterLat = CenterLat,
            CenterLon = CenterLon,
            Zoom = Zoom,
            Rotation = Rotation,
            IsPanZoomLocked = IsPanZoomLocked,
            ShowRunwayLabels = ShowRunwayLabels,
            ShowTaxiwayLabels = ShowTaxiwayLabels,
            ShowHoldShort = ShowHoldShort,
            ShowParking = ShowParking,
            ShowSpot = ShowSpot,
            ShowAdwMarkings = ShowAdwMarkings,
        };
}

internal static partial class UserPreferencesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped saved window profile '{Name}': a layout with that name already exists")]
    internal static partial void DroppedSavedWindowProfileALayout(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Renamed {Count} saved window profile(s) to layouts")]
    internal static partial void RenamedSavedWindowProfileSTo(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save migrated preferences to {Path}; the migration is retried on the next launch")]
    internal static partial void CouldNotSaveMigratedPreferencesTo(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v1: auto arrival spacing on occupied runway (TWR) reset to off")]
    internal static partial void PreferencesVV1AutoArrivalSpacing(this ILogger logger, int from);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Preferences v{From} → v2: Track and coordination quick commands added to {Count} stored list(s)"
    )]
    internal static partial void PreferencesVV2TrackAndCoordination(this ILogger logger, int from, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v3: Altitude… quick command added to {Count} stored list(s)")]
    internal static partial void PreferencesVV3AltitudeQuickCommand(this ILogger logger, int from, int count);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Preferences v{From} → v4: Radar windows made Scope windows in {Count} layout(s); geometry store changed: {StoreChanged}"
    )]
    internal static partial void PreferencesVV4RadarWindowsMade(this ILogger logger, int from, int count, bool storeChanged);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v5: Ident quick command added to {Count} stored list(s)")]
    internal static partial void PreferencesVV5IdentQuickCommand(this ILogger logger, int from, int count);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Preferences v{From} → v6: EuroScope mode made the EuroScope profile for {Count} position type(s)"
    )]
    internal static partial void PreferencesVV6EuroScopeModeMade(this ILogger logger, int from, int count);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Preferences v{From} → v7: EuroScope profile made the STARS profile with the EuroScope datablock for {Count} position type(s)"
    )]
    internal static partial void PreferencesVV7EuroScopeProfileMade(this ILogger logger, int from, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v8: Draw route quick command added to {Count} stored list(s)")]
    internal static partial void PreferencesVV8DrawRouteQuick(this ILogger logger, int from, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read preferences from {Path}")]
    internal static partial void CouldNotReadPreferencesFrom(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Full preferences deserialization failed — recovering individual fields from {Path}")]
    internal static partial void FullPreferencesDeserializationFailedRecoveringIndividual(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preferences JSON is completely unparseable")]
    internal static partial void PreferencesJSONIsCompletelyUnparseable(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped the stored quick-command list for situation '{Situation}': {Reason}")]
    internal static partial void DroppedTheStoredQuickCommandList(this ILogger logger, string situation, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropped stored quick command '{Entry}' from situation '{Situation}': {Reason}")]
    internal static partial void DroppedStoredQuickCommandFromSituation(this ILogger logger, string entry, string situation, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped unreadable preference field '{Field}'")]
    internal static partial void SkippedUnreadablePreferenceField(this ILogger logger, string field);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not back up preferences file")]
    internal static partial void CouldNotBackUpPreferencesFile(this ILogger logger, Exception ex);
}

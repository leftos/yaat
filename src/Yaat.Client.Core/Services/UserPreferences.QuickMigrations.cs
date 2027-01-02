using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Sim.Situation;

namespace Yaat.Client.Services;

/// <summary>
/// The preferences version with its migration steps, and the v8 to v12 migrations: the quick commands a stored list gains, or
/// loses, when its situation's default did.
/// </summary>
public sealed partial class UserPreferences
{
    /// <summary>
    /// Version of the preferences file this build writes. It gates one-time preference migrations: a file below it is
    /// migrated once when loaded and saved back at this version, so a migrated value the user changes afterwards is
    /// kept. A file written before the field existed (≤ 0.13.1) reads as 0.
    /// </summary>
    internal const int CurrentPreferencesVersion = 12;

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
            (9, from => LogMigratedToV9(from, InsertPushBackPastRow())),
            (10, from => LogMigratedToV10(from, ReplaceExpectApproachWithPatternEntries())),
            (11, from => LogMigratedToV11(from, InsertHandoffToStudentRow())),
            (12, from => LogMigratedToV12(from, InsertTaxiingLineUpRow())),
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

    /// <summary>The situations an aircraft stands on a taxiway in, whose default lists carry Push back past….</summary>
    private static readonly AircraftSituation[] PushBackPastSituations =
    [
        AircraftSituation.HoldingOnGround,
        AircraftSituation.Taxiing,
        AircraftSituation.HoldingShort,
    ];

    /// <summary>The pattern entries the v10 migration brings a stored VFR flight following list, in list order.</summary>
    private static readonly string[] PatternEntryRows =
    [
        MenuIds.PatternEnterLeftDownwind,
        MenuIds.PatternEnterRightDownwind,
        MenuIds.PatternEnterLeftBase,
        MenuIds.PatternEnterRightBase,
        MenuIds.PatternEnterFinal,
    ];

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

    /// <summary>
    /// Brings Push back past… to each stored list of <see cref="PushBackPastSituations"/> that does not hold it yet, after the
    /// list's last taxi entry (Land, which closes a list, aside), else last. A list that then equals its default stops being
    /// stored.
    /// </summary>
    /// <returns>How many stored lists gained the row.</returns>
    private int InsertPushBackPastRow() => RewriteStoredLists(WithPushBackPastRow);

    /// <summary>Logs at Information the v9 migration and how many stored lists gained the Push back past row.</summary>
    private static void LogMigratedToV9(int fromVersion, int changed) => Log.PreferencesVV9PushBackPastQuick(fromVersion, changed);

    private static List<QuickCommandEntry> WithPushBackPastRow(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if ((!PushBackPastSituations.Contains(situation)) || (IndexOfCatalogEntry(entries, MenuIds.GroundPushPast) >= 0))
        {
            return entries;
        }

        int lastTaxi = entries.FindLastIndex(entry =>
            (entry is CatalogQuickCommandEntry { CatalogId: not MenuIds.GroundLandHelicopter and var id })
            && (MenuCategories.Of(id) == MenuCategory.Taxi)
        );
        entries.Insert((lastTaxi >= 0) ? lastTaxi + 1 : entries.Count, new CatalogQuickCommandEntry(MenuIds.GroundPushPast, null));
        return entries;
    }

    /// <summary>
    /// Takes Expect approach out of a stored VFR flight following list, in the form the default wrote it (no flight rules; a row
    /// the user set flight rules on is their own and stays), and brings the list the five pattern entries after Direct to…, else
    /// before Land, else last, unless it holds one of them already. A list that then equals its default stops being stored.
    /// </summary>
    /// <returns>How many stored lists changed.</returns>
    private int ReplaceExpectApproachWithPatternEntries() => RewriteStoredLists(WithPatternEntriesForExpectApproach);

    /// <summary>Logs at Information the v10 migration and how many stored lists changed.</summary>
    private static void LogMigratedToV10(int fromVersion, int changed) => Log.PreferencesVV10PatternEntries(fromVersion, changed);

    private static List<QuickCommandEntry> WithPatternEntriesForExpectApproach(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if (situation != AircraftSituation.VfrFlightFollowing)
        {
            return entries;
        }

        var expectApproach = new CatalogQuickCommandEntry(MenuIds.ApproachExpect, null);
        entries.RemoveAll(entry => entry == expectApproach);
        if (FirstHeldIndex(entries, PatternEntryRows) >= 0)
        {
            return entries;
        }

        int directTo = IndexOfCatalogEntry(entries, MenuIds.NavigationDirectTo);
        int land = IndexOfCatalogEntry(entries, MenuIds.GroundLandHelicopter);
        int withoutDirectTo = (land >= 0) ? land : entries.Count;
        entries.InsertRange(
            (directTo >= 0) ? directTo + 1 : withoutDirectTo,
            PatternEntryRows.Select(id => new CatalogQuickCommandEntry(id, DefaultFlightRules(situation, id)))
        );
        return entries;
    }

    /// <summary>The rows Hand off to the student goes after, the last of them a stored list holds.</summary>
    private static readonly string[] TrackRowAnchors = [MenuIds.TrackAcceptHandoff, MenuIds.TrackCancelHandoff, MenuIds.TrackAcknowledgePointout];

    /// <summary>The rows it goes after in a list that holds none of <see cref="TrackRowAnchors"/>.</summary>
    private static readonly string[] SquawkRowAnchors = [MenuIds.SquawkNormal, MenuIds.SquawkAssigned, MenuIds.SquawkIdent];

    /// <summary>
    /// Brings Hand off to the student to each stored list of a situation whose default carries it and that does not hold it
    /// yet: after the list's last Track row, else after its last squawk or Ident row, else last. A list that then equals its
    /// default stops being stored.
    /// </summary>
    /// <returns>How many stored lists gained the row.</returns>
    private int InsertHandoffToStudentRow() => RewriteStoredLists(WithHandoffToStudentRow);

    /// <summary>Logs at Information the v11 migration and how many stored lists gained the row.</summary>
    private static void LogMigratedToV11(int fromVersion, int changed) => Log.PreferencesVV11HandoffToStudent(fromVersion, changed);

    private static List<QuickCommandEntry> WithHandoffToStudentRow(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        var row = new CatalogQuickCommandEntry(MenuIds.TrackHandoffToStudent, null);
        if ((!QuickCommandDefaults.For(situation).Contains(row)) || (IndexOfCatalogEntry(entries, row.CatalogId) >= 0))
        {
            return entries;
        }

        int track = LastHeldIndex(entries, TrackRowAnchors);
        int anchor = (track >= 0) ? track : LastHeldIndex(entries, SquawkRowAnchors);
        entries.Insert((anchor >= 0) ? anchor + 1 : entries.Count, row);
        return entries;
    }

    /// <summary>
    /// Brings Line up and wait to a stored Taxiing list that does not hold it yet: right after Cleared for takeoff, else last. A list
    /// that then equals its default stops being stored.
    /// </summary>
    /// <returns>How many stored lists gained the row.</returns>
    private int InsertTaxiingLineUpRow() => RewriteStoredLists(WithTaxiingLineUpRow);

    /// <summary>Logs at Information the v12 migration and how many stored lists gained the row.</summary>
    private static void LogMigratedToV12(int fromVersion, int changed) => Log.PreferencesVV12TaxiingLineUp(fromVersion, changed);

    private static List<QuickCommandEntry> WithTaxiingLineUpRow(AircraftSituation situation, IReadOnlyList<QuickCommandEntry> stored)
    {
        List<QuickCommandEntry> entries = [.. stored];
        if ((situation != AircraftSituation.Taxiing) || (IndexOfCatalogEntry(entries, MenuIds.TowerLineUpAndWait) >= 0))
        {
            return entries;
        }

        int takeoff = IndexOfCatalogEntry(entries, MenuIds.TowerClearedForTakeoff);
        entries.Insert((takeoff >= 0) ? takeoff + 1 : entries.Count, new CatalogQuickCommandEntry(MenuIds.TowerLineUpAndWait, null));
        return entries;
    }

    /// <summary>The index in <paramref name="entries"/> of the last entry naming one of <paramref name="catalogIds"/>; -1 with none.</summary>
    private static int LastHeldIndex(List<QuickCommandEntry> entries, string[] catalogIds) =>
        entries.FindLastIndex(entry => (entry is CatalogQuickCommandEntry catalog) && catalogIds.Contains(catalog.CatalogId));
}

internal static partial class UserPreferencesLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v9: Push back past… quick command added to {Count} stored list(s)")]
    internal static partial void PreferencesVV9PushBackPastQuick(this ILogger logger, int from, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v11: Hand off to the student added to {Count} stored list(s)")]
    internal static partial void PreferencesVV11HandoffToStudent(this ILogger logger, int from, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preferences v{From} → v12: Line up and wait added to {Count} stored Taxiing list(s)")]
    internal static partial void PreferencesVV12TaxiingLineUp(this ILogger logger, int from, int count);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Preferences v{From} → v10: pattern entries in place of Expect approach in {Count} stored VFR flight following list(s)"
    )]
    internal static partial void PreferencesVV10PatternEntries(this ILogger logger, int from, int count);
}

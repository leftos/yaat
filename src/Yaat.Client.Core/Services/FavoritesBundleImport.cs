using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>What a favorites import did.</summary>
/// <param name="Result">The store's report; null when the file held nothing to import.</param>
/// <param name="SetIdMap">For every named set in the file, keyed by its id there, its id in the store; null when it was not imported.</param>
/// <param name="Overwritten">Clashing sets that overwrote an existing set.</param>
/// <param name="Renamed">Clashing sets imported under a new name.</param>
/// <param name="Skipped">Clashing sets left out.</param>
internal sealed record FavoritesImportOutcome(
    FavoriteImportResult? Result,
    IReadOnlyDictionary<string, string?> SetIdMap,
    int Overwritten,
    int Renamed,
    int Skipped
);

/// <summary>
/// The favorites entry of a bundle, parsed into its json entities so a merge can resolve set clashes before the file goes
/// through <see cref="FavoriteExport.ImportFile"/>: a skipped set is dropped with the favorites only it references, an
/// overwriting set takes the existing set's id, and a renamed set takes its new name (and a new id when its own id is
/// already in the store).
/// </summary>
internal sealed class FavoritesBundleImport
{
    private const string LibraryManifestName = "library.json";

    private static readonly ILogger Log = AppLog.CreateLogger("FavoritesBundleImport");

    private FavoritesBundleImport(List<(string Name, JsonObject Root)> entities, bool isZip)
    {
        Entities = entities;
        IsZip = isZip;
    }

    /// <summary>Every json entity of the file in order, with its zip entry name (or the file's name for a lone json).</summary>
    public List<(string Name, JsonObject Root)> Entities { get; }

    public bool IsZip { get; }

    /// <summary>The sets in the file, each with its entity index.</summary>
    public IEnumerable<(int Index, FavoriteSet Set)> Sets =>
        Entities
            .Select((entity, index) => (Index: index, Set: IsSet(entity.Name, entity.Root) ? Deserialize<FavoriteSet>(entity.Root) : null))
            .Where(s => s.Set is not null)
            .Select(s => (s.Index, s.Set!));

    public static FavoritesBundleImport Parse(SettingsBundleEntry entry)
    {
        try
        {
            return (entry.Format == SettingsBundleFormats.FavoritesJson) ? ParseJson(entry) : ParseZip(entry);
        }
        catch (JsonException ex)
        {
            throw SettingsBundleItems.Unreadable(entry, ex.Message, ex);
        }
    }

    /// <summary>
    /// Imports the file into the target's store, applying the clash choices first when merging. Every id the store would
    /// otherwise generate is written into the file first (<see cref="PinGeneratedIds"/>), so a target that stages the
    /// import and replays the same file later gets the same ids.
    /// </summary>
    public FavoritesImportOutcome Import(IReadOnlyList<ImportClash> clashes, ISettingsImportTarget target, SettingsImportMode mode)
    {
        FavoriteStore store = target.Favorites;
        List<string> incomingIds = [.. Sets.Where(s => s.Set.Kind == FavoriteSetKind.Named).Select(s => s.Set.Id)];
        ClashOutcome applied = (mode == SettingsImportMode.Merge) ? ApplyClashChoices(clashes, store) : new ClashOutcome();
        PinGeneratedIds(store, mode, applied.IdChanges);
        FavoriteImportMode importMode = (mode == SettingsImportMode.Replace) ? FavoriteImportMode.Replace : FavoriteImportMode.Merge;

        // Skipping the only set of a lone set json leaves nothing to import.
        FavoriteImportResult? result = null;
        if (Entities.Count > 0)
        {
            result = target.ImportFavoritesFile(IsZip ? "favorites.zip" : "favorites.json", Serialize(), importMode);
        }

        Dictionary<string, string?> setIdMap = FinalSetIds(incomingIds, applied.IdChanges, result);
        return (result is null)
            ? new FavoritesImportOutcome(null, setIdMap, 0, 0, applied.Skipped)
            : new FavoritesImportOutcome(result, setIdMap, applied.Overwritten, applied.Renamed, applied.Skipped);
    }

    private static Dictionary<string, string?> FinalSetIds(
        List<string> incomingIds,
        Dictionary<string, string?> idChanges,
        FavoriteImportResult? result
    )
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in incomingIds.Where(id => id is not null))
        {
            string? afterClash = idChanges.TryGetValue(id, out string? changed) ? changed : id;
            map[id] = ((afterClash is not null) && (result is not null) && result.SetIdMap.TryGetValue(afterClash, out string? final)) ? final : null;
        }

        return map;
    }

    private static FavoritesBundleImport ParseJson(SettingsBundleEntry entry)
    {
        using var stream = new MemoryStream(entry.Content);
        JsonObject root = JsonNode.Parse(stream) as JsonObject ?? throw new JsonException("it is not a JSON object");
        return new FavoritesBundleImport([(entry.FileName, root)], isZip: false);
    }

    private static FavoritesBundleImport ParseZip(SettingsBundleEntry entry)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(entry.Content), ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            throw SettingsBundleItems.Unreadable(entry, "it is not a zip file", ex);
        }

        using (zip)
        {
            var reader = new BoundedZipReader(entry.FileName);
            var entities = new List<(string Name, JsonObject Root)>();
            foreach (ZipArchiveEntry zipEntry in zip.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = new MemoryStream(reader.Read(zipEntry));
                try
                {
                    if (JsonNode.Parse(stream) is JsonObject root)
                    {
                        entities.Add((zipEntry.FullName, root));
                    }
                }
                catch (JsonException ex)
                {
                    // FavoriteExport.ImportFile skips an unreadable entity the same way; the rest of the file still imports.
                    Log.SkippingUnreadableFavoritesEntryIn(ex, zipEntry.FullName, entry.FileName);
                }
            }

            return new FavoritesBundleImport(entities, isZip: true);
        }
    }

    private ClashOutcome ApplyClashChoices(IReadOnlyList<ImportClash> clashes, FavoriteStore store)
    {
        var outcome = new ClashOutcome();
        var skippedIndexes = new HashSet<int>();
        foreach (ImportClash clash in clashes)
        {
            JsonObject root = Entities[clash.IncomingIndex].Root;
            string incomingId = StringValue(root, "id") ?? "";
            switch (clash.Choice)
            {
                case ClashChoice.Skip:
                    skippedIndexes.Add(clash.IncomingIndex);
                    outcome.IdChanges[incomingId] = null;
                    outcome.Skipped++;
                    break;
                case ClashChoice.Overwrite:
                    Overwrite(root, incomingId, clash, store, outcome);
                    break;
                case ClashChoice.Rename:
                    Rename(root, incomingId, clash, store, outcome);
                    break;
            }
        }

        DropSkippedSets(skippedIndexes);
        RemapLoadedSetIds(outcome.IdChanges);
        return outcome;
    }

    private static void Overwrite(JsonObject root, string incomingId, ImportClash clash, FavoriteStore store, ClashOutcome outcome)
    {
        if (store.FindNamedSet(clash.ExistingName) is not { } existing)
        {
            Log.SetToOverwriteWithNoLonger(clash.ExistingName, clash.IncomingName);
            return;
        }

        root["id"] = existing.Id;
        outcome.IdChanges[incomingId] = existing.Id;
        outcome.Overwritten++;
    }

    private static void Rename(JsonObject root, string incomingId, ImportClash clash, FavoriteStore store, ClashOutcome outcome)
    {
        root["name"] = clash.RenameTo.Trim();
        if (store.GetSet(incomingId) is not null)
        {
            string newId = store.NewSetId();
            root["id"] = newId;
            outcome.IdChanges[incomingId] = newId;
        }

        outcome.Renamed++;
    }

    // The store numbers at random a favorite with a blank id, and a set taking the named-set path whose id is blank or,
    // when merging, already belongs to a set of another kind (FavoriteStore.UpsertImportedNamedSet). Each gets its new id
    // here, in the file, so every import of the bytes gives the same ids.
    private void PinGeneratedIds(FavoriteStore store, SettingsImportMode mode, Dictionary<string, string?> idChanges)
    {
        var pinnedSetIds = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, JsonObject root) in Entities.Where(e => !IsLibraryManifest(e.Name)))
        {
            string id = StringValue(root, "id") ?? "";
            if (!IsSet(name, root))
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    root["id"] = store.NewFavoriteId();
                }

                continue;
            }

            bool takenByAnotherKind = (mode == SettingsImportMode.Merge) && (store.GetSet(id) is { Kind: not FavoriteSetKind.Named });
            if ((Deserialize<FavoriteSet>(root) is { } set) && ImportsAsNamedSet(set) && (string.IsNullOrWhiteSpace(id) || takenByAnotherKind))
            {
                string pinned = store.NewSetId();
                root["id"] = pinned;
                pinnedSetIds[id] = pinned;
            }
        }

        RemapLoadedSetIds(pinnedSetIds);
        foreach ((string id, string? pinned) in pinnedSetIds)
        {
            idChanges[id] = pinned;
        }
    }

    // The sets FavoriteExport's merge sends through FavoriteStore.UpsertImportedNamedSet: named sets, and airport or scenario
    // sets without a key.
    private static bool ImportsAsNamedSet(FavoriteSet set) =>
        set.Kind switch
        {
            FavoriteSetKind.Global => false,
            FavoriteSetKind.Airport => FavoriteStore.NormalizeAirportId(set.Key) is null,
            FavoriteSetKind.Scenario => string.IsNullOrWhiteSpace(set.Key),
            _ => true,
        };

    // A skipped set takes the favorites only it references with it; one a kept set also lists still imports.
    private void DropSkippedSets(HashSet<int> skippedIndexes)
    {
        if (skippedIndexes.Count == 0)
        {
            return;
        }

        List<(int Index, FavoriteSet Set)> sets = [.. Sets];
        var keptReferences = new HashSet<string>(
            sets.Where(s => !skippedIndexes.Contains(s.Index)).SelectMany(s => s.Set.FavoriteIds),
            StringComparer.OrdinalIgnoreCase
        );
        var dropped = new HashSet<string>(
            sets.Where(s => skippedIndexes.Contains(s.Index)).SelectMany(s => s.Set.FavoriteIds).Where(id => !keptReferences.Contains(id)),
            StringComparer.OrdinalIgnoreCase
        );

        List<(string Name, JsonObject Root)> kept = [];
        for (int i = 0; i < Entities.Count; i++)
        {
            (string name, JsonObject root) = Entities[i];
            bool isFavorite = !IsSet(name, root) && !IsLibraryManifest(name);
            bool isDroppedFavorite = isFavorite && dropped.Contains(StringValue(root, "id") ?? "");
            if (!skippedIndexes.Contains(i) && !isDroppedFavorite)
            {
                kept.Add((name, root));
            }
        }

        Entities.Clear();
        Entities.AddRange(kept);
    }

    // Rewrites the manifest's loaded-set ids and set order to the sets' new ids; the order's slot tokens stay as they are.
    private void RemapLoadedSetIds(Dictionary<string, string?> idChanges)
    {
        foreach ((string name, JsonObject root) in Entities.Where(e => IsLibraryManifest(e.Name)))
        {
            bool loadedChanged = RemapIdArray(root, "loadedSetIds", idChanges);
            bool orderChanged = RemapIdArray(root, "setOrder", idChanges);
            if (loadedChanged || orderChanged)
            {
                Log.RemappedLoadedFavoriteSetIdsAnd(name);
            }
        }
    }

    // Returns whether the array's ids changed.
    private static bool RemapIdArray(JsonObject root, string key, Dictionary<string, string?> idChanges)
    {
        if (root[key] is not JsonArray ids)
        {
            return false;
        }

        List<string> remapped = [];
        bool changed = false;
        foreach (JsonNode? node in ids)
        {
            string? id = ((node is JsonValue value) && value.TryGetValue(out string? text)) ? text : null;
            string? mapped = id is null ? null : ((!FavoriteSetOrdering.IsSlot(id) && idChanges.TryGetValue(id, out string? newId)) ? newId : id);
            changed |= !string.Equals(mapped, id, StringComparison.Ordinal);
            if (mapped is not null)
            {
                remapped.Add(mapped);
            }
        }

        root[key] = new JsonArray([.. remapped.Select(id => (JsonNode)JsonValue.Create(id))]);
        return changed;
    }

    private byte[] Serialize()
    {
        if (!IsZip)
        {
            return JsonSerializer.SerializeToUtf8Bytes(Entities[0].Root, UserPreferences.JsonOptions);
        }

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, JsonObject root) in Entities)
            {
                using Stream stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                JsonSerializer.Serialize(stream, root, UserPreferences.JsonOptions);
            }
        }

        return buffer.ToArray();
    }

    private static bool IsLibraryManifest(string name) =>
        string.Equals(Path.GetFileName(name), LibraryManifestName, StringComparison.OrdinalIgnoreCase);

    // The same test FavoriteExport.ImportFile uses to tell a set from a favorite.
    private static bool IsSet(string name, JsonObject root) =>
        !IsLibraryManifest(name) && (root.ContainsKey("favoriteIds") || root.ContainsKey("kind"));

    private static string? StringValue(JsonObject root, string key) =>
        ((root[key] is JsonValue value) && value.TryGetValue(out string? text)) ? text : null;

    private static T? Deserialize<T>(JsonObject root)
        where T : class
    {
        try
        {
            return root.Deserialize<T>(UserPreferences.JsonOptions);
        }
        catch (JsonException ex)
        {
            Log.SkippingMalformedFavoritesEntityWhilePlanning(ex);
            return null;
        }
    }

    private sealed class ClashOutcome
    {
        public Dictionary<string, string?> IdChanges { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Overwritten { get; set; }
        public int Renamed { get; set; }
        public int Skipped { get; set; }
    }
}

internal static partial class FavoritesBundleImportLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping unreadable favorites entry {Entry} in {File}")]
    internal static partial void SkippingUnreadableFavoritesEntryIn(this ILogger logger, Exception ex, string entry, string file);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Set '{Existing}' to overwrite with '{Incoming}' no longer exists; the incoming set imports as is"
    )]
    internal static partial void SetToOverwriteWithNoLonger(this ILogger logger, string existing, string incoming);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Remapped loaded favorite set ids and set order in {Entry}")]
    internal static partial void RemappedLoadedFavoriteSetIdsAnd(this ILogger logger, string entry);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping malformed favorites entity while planning an import")]
    internal static partial void SkippingMalformedFavoritesEntityWhilePlanning(this ILogger logger, Exception ex);
}

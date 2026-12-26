using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim.Authoring;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>
/// The documents Search and replace searches in one ARTCC, read from the store: every readable working copy, the open
/// copy's unsaved document in place of its file, and every readable mirror that has no working copy (a mirror with one is
/// searched through the copy, which a write would be refused over). A file that cannot be read is logged, counted and left
/// out.
/// </summary>
/// <param name="Sources">The documents, working copies first, each in the store's order.</param>
/// <param name="Names">Each document's scenario name.</param>
/// <param name="Unreadable">The number of scenarios whose files could not be read, so were not searched.</param>
internal sealed record ScenarioSearchSources(
    IReadOnlyList<ScenarioSearchSource> Sources,
    IReadOnlyDictionary<ScenarioCopyRef, string> Names,
    int Unreadable
)
{
    private static readonly ILogger Log = AppLog.CreateLogger<ScenarioSearchSources>();

    /// <summary>Reads the ARTCC's documents.</summary>
    /// <param name="store">The store.</param>
    /// <param name="artccId">The ARTCC.</param>
    /// <param name="openCopy">The open copy's source over its unsaved document; null when no copy of the ARTCC is open.</param>
    /// <returns>The documents, their names and the count of unreadable ones.</returns>
    public static ScenarioSearchSources Read(LocalScenarioStore store, string artccId, ScenarioSearchSource? openCopy)
    {
        ArtccStoreListing listing = store.Load(artccId);
        var sources = new List<ScenarioSearchSource>();
        int unreadable = 0;
        var copyIds = new HashSet<string>(listing.WorkingCopies.Select(w => w.Id), StringComparer.Ordinal);
        foreach (WorkingCopyEntry entry in listing.WorkingCopies)
        {
            bool open = (openCopy is not null) && string.Equals(entry.Id, openCopy.Copy.Id, StringComparison.Ordinal);
            var copy = new ScenarioCopyRef(ScenarioSourceKind.WorkingCopy, entry.Id);
            unreadable += Add(sources, open ? openCopy : TryRead(store, artccId, copy, entry.Corrupt));
        }

        if ((openCopy is not null) && (!copyIds.Contains(openCopy.Copy.Id)))
        {
            sources.Add(openCopy);
        }

        foreach (MirrorListing mirror in listing.Mirrors.Where(m => !copyIds.Contains(m.Mirror.Id)))
        {
            var copy = new ScenarioCopyRef(ScenarioSourceKind.Mirror, mirror.Mirror.Id);
            unreadable += Add(sources, TryRead(store, artccId, copy, mirror.Corrupt));
        }

        return new ScenarioSearchSources(sources, sources.ToDictionary(s => s.Copy, s => s.Document.Scenario.Name), unreadable);
    }

    // Adds a read source; returns 1 for one that could not be read.
    private static int Add(List<ScenarioSearchSource> sources, ScenarioSearchSource? source)
    {
        if (source is null)
        {
            return 1;
        }

        sources.Add(source);
        return 0;
    }

    private static ScenarioSearchSource? TryRead(LocalScenarioStore store, string artccId, ScenarioCopyRef copy, bool corrupt)
    {
        if (corrupt)
        {
            Log.SearchAndReplaceSkippedTheStore(copy.Kind, artccId, copy.Id);
            return null;
        }

        try
        {
            string text =
                (copy.Kind == ScenarioSourceKind.Mirror) ? store.ReadMirrorText(artccId, copy.Id) : store.ReadWorkingCopyText(artccId, copy.Id);
            return new ScenarioSearchSource(copy, ScenarioDocument.Read(text));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.SearchAndReplaceCouldNotRead(ex, copy.Kind, artccId, copy.Id);
            return null;
        }
    }
}

internal static partial class ScenarioSearchSourcesLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Search and replace skipped {Kind} {ArtccId}/{Id}: the store lists it as corrupt")]
    internal static partial void SearchAndReplaceSkippedTheStore(this ILogger logger, ScenarioSourceKind kind, string artccId, string id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Search and replace could not read {Kind} {ArtccId}/{Id}")]
    internal static partial void SearchAndReplaceCouldNotRead(this ILogger logger, Exception ex, ScenarioSourceKind kind, string artccId, string id);
}

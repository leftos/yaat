using Yaat.Sim.Commands;

namespace Yaat.Sim.Simulation;

// The timeline-bookmark half of the engine: the four mutating bodies, and the dirty flag the drain turns into the
// host's one broadcast. The verb bodies live in Simulation/Bookmarks/BookmarkCommandHandler.cs; the room's bookmark
// RPCs — the client's bookmark buttons, which place a bookmark at a time of their choosing rather than at the current
// second — call the bodies here directly. Bookmarks are timeline-global metadata rather than per-tick simulation
// state, deliberately outside the snapshot (see SimScenarioState.Bookmarks), and the BM and FLAG verbs are never
// recorded: a rewind carries the list over verbatim instead of replaying the adds.
public sealed partial class SimulationEngine
{
    /// <summary>Cap on the number of shared timeline bookmarks per scenario.</summary>
    private const int MaxBookmarks = 500;

    /// <summary>
    /// True when a bookmark body has changed the set since the last drain. Payload-less like the coordination flag:
    /// the host re-sends the whole list, which is what the wire carries anyway.
    /// </summary>
    internal bool BookmarksChanged { get; private set; }

    /// <summary>Marks the bookmark set dirty; the next drain hands the host one <c>OnBookmarksChanged</c>.</summary>
    internal void MarkBookmarksChanged() => BookmarksChanged = true;

    /// <summary>
    /// Takes the flag and clears it, for the paths that mutate the set outside both the action router's drain and the
    /// post-physics one: the room's bookmark RPCs.
    /// </summary>
    internal bool DrainBookmarksChanged()
    {
        bool changed = BookmarksChanged;
        BookmarksChanged = false;
        return changed;
    }

    /// <summary>
    /// Adds a shared timeline bookmark. The id is minted here; <paramref name="initials"/> records who created it.
    /// The message carries the new id.
    /// </summary>
    public CommandResult AddBookmark(double timeSeconds, string? name, string? initials) =>
        AppendBookmark(id => new TimelineBookmark(id, timeSeconds, NormalizeBookmarkText(name), NormalizeBookmarkText(initials)));

    /// <summary>
    /// Adds a bookmark named by <paramref name="note"/> at <paramref name="timeSeconds"/>, about the aircraft
    /// <paramref name="callsign"/> names (null for none), kept as given since that aircraft may have left. Refused without a
    /// note, or at a time before the scenario's start or after its current second. It carries the AI controller's last reason for
    /// that aircraft by then (<see cref="TimelineBookmark.Reason"/>). It counts against the same cap; the message carries the new id.
    /// </summary>
    public CommandResult AddFlag(double timeSeconds, string note, string? callsign, string? initials)
    {
        if (Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        if (string.IsNullOrWhiteSpace(note))
        {
            return new CommandResult(false, "A flag needs a note");
        }

        bool isReached = (timeSeconds >= 0) && (timeSeconds <= scenario.ElapsedSeconds);
        if (!isReached)
        {
            return new CommandResult(false, "A flag's time must be between the scenario's start and its current second");
        }

        return AppendBookmark(id => new TimelineBookmark(id, timeSeconds, NormalizeBookmarkText(note), NormalizeBookmarkText(initials))
        {
            Callsign = callsign,
            Reason = LastReasonFor(scenario, callsign, timeSeconds),
        });
    }

    /// <summary>
    /// The reason an AI controller gave for its last command to <paramref name="callsign"/> at or before
    /// <paramref name="timeSeconds"/>, as the terminal showed it; null when there is none.
    /// </summary>
    /// <remarks>
    /// The terminal log is in the order its lines were appended, and keeps those of a run a rewind and take-over dropped. Read
    /// from the end, a line later than one appended after it belongs to such a run and is passed over.
    /// </remarks>
    private static string? LastReasonFor(SimScenarioState scenario, string? callsign, double timeSeconds)
    {
        if (callsign is null)
        {
            return null;
        }

        double earliestSeen = double.PositiveInfinity;
        for (int i = scenario.TerminalLog.Count - 1; i >= 0; i--)
        {
            RecordedTerminalEntry line = scenario.TerminalLog[i];
            if (line.ElapsedSeconds > earliestSeen)
            {
                continue;
            }

            earliestSeen = line.ElapsedSeconds;
            if (
                (line.Kind == RecordedTerminalEntry.WhyKind)
                && (line.ElapsedSeconds <= timeSeconds)
                && string.Equals(line.Callsign, callsign, StringComparison.OrdinalIgnoreCase)
            )
            {
                return line.Message;
            }
        }

        return null;
    }

    private CommandResult AppendBookmark(Func<string, TimelineBookmark> create)
    {
        if (Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        if (scenario.Bookmarks.Count >= MaxBookmarks)
        {
            return new CommandResult(false, $"Bookmark limit reached ({MaxBookmarks})");
        }

        string id = $"bm-{scenario.NextBookmarkId++}";
        scenario.Bookmarks.Add(create(id));
        MarkBookmarksChanged();
        return new CommandResult(true, id);
    }

    /// <summary>Renames a shared timeline bookmark (any RPO may rename any bookmark).</summary>
    public CommandResult RenameBookmark(string id, string? name)
    {
        if (Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        int index = scenario.Bookmarks.FindIndex(b => b.Id == id);
        if (index < 0)
        {
            return new CommandResult(false, $"No bookmark {id}");
        }

        scenario.Bookmarks[index] = scenario.Bookmarks[index] with { Name = NormalizeBookmarkText(name) };
        MarkBookmarksChanged();
        return new CommandResult(true, id);
    }

    /// <summary>Deletes a shared timeline bookmark (any RPO may delete any bookmark).</summary>
    public CommandResult DeleteBookmark(string id)
    {
        if (Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        if (scenario.Bookmarks.RemoveAll(b => b.Id == id) == 0)
        {
            return new CommandResult(false, $"No bookmark {id}");
        }

        MarkBookmarksChanged();
        return new CommandResult(true, id);
    }

    /// <summary>Deletes every shared timeline bookmark. Returns how many were removed.</summary>
    public int DeleteAllBookmarks()
    {
        if ((Scenario is not { } scenario) || (scenario.Bookmarks.Count == 0))
        {
            return 0;
        }

        int removed = scenario.Bookmarks.Count;
        scenario.Bookmarks.Clear();
        MarkBookmarksChanged();
        return removed;
    }

    private static string? NormalizeBookmarkText(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

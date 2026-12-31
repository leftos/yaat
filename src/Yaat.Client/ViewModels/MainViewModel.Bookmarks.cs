using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;
using Yaat.Client.Views;
using Yaat.Sim.Commands;
using Yaat.Sim.Simulation;
using TerminalEntry = Yaat.Client.Models.TerminalEntry;

namespace Yaat.Client.ViewModels;

/// <summary>
/// A request for the view to prompt the user for a bookmark name. <see cref="OnSave"/> commits the
/// typed name; <see cref="OnCancel"/> runs when the prompt is dismissed without saving (for a new
/// bookmark that means "create it unnamed", for a rename it is a no-op).
/// </summary>
public sealed record BookmarkNamePrompt(string? InitialName, Action<string?> OnSave, Action OnCancel);

public partial class MainViewModel
{
    private const int MaxBookmarks = 500;

    /// <summary>
    /// Client mirror of the room's shared timeline bookmarks (<see cref="ServerConnection.BookmarksChanged"/>
    /// and the <c>RoomStateDto.Bookmarks</c> join seed), kept sorted by
    /// <see cref="TimelineBookmarkVm.TimeSeconds"/>. Server-authoritative: add/rename/delete go out as hub
    /// RPCs and the collection is only ever rebuilt from a broadcast, so no local echo guard is needed.
    /// </summary>
    public ObservableCollection<TimelineBookmarkVm> Bookmarks { get; } = [];

    public bool HasBookmarks => Bookmarks.Count > 0;

    /// <summary>
    /// Raised when the view should prompt the user for a bookmark name (on deliberate Add, or Rename).
    /// Quick-add does not raise this.
    /// </summary>
    public event Action<BookmarkNamePrompt>? BookmarkNamePromptRequested;

    [RelayCommand]
    private void AddBookmark()
    {
        double timeSeconds = ScenarioElapsedSeconds;
        BookmarkNamePromptRequested?.Invoke(
            new BookmarkNamePrompt(
                InitialName: null,
                OnSave: name => _ = SendAddBookmarkAsync(timeSeconds, name),
                OnCancel: () => _ = SendAddBookmarkAsync(timeSeconds, null)
            )
        );
    }

    [RelayCommand]
    private Task QuickAddBookmark() => SendAddBookmarkAsync(ScenarioElapsedSeconds, null);

    /// <summary>
    /// Deadband around the current position so a step never re-selects the bookmark we sit on. A bookmark is compared by its
    /// whole second, which is where a seek to it leaves the clock.
    /// </summary>
    private const double BookmarkStepEpsilonSeconds = 0.5;

    [RelayCommand]
    private Task NextBookmark() => SeekNextBookmarkAsync();

    [RelayCommand]
    private Task PrevBookmark() => SeekPrevBookmarkAsync();

    /// <summary>The first bookmark after the current position, or null when there is none.</summary>
    public TimelineBookmarkVm? FindNextBookmark() =>
        Bookmarks.FirstOrDefault(b => Math.Floor(b.TimeSeconds) > ScenarioElapsedSeconds + BookmarkStepEpsilonSeconds);

    /// <summary>The last bookmark before the current position, or null when there is none.</summary>
    public TimelineBookmarkVm? FindPrevBookmark() =>
        Bookmarks.LastOrDefault(b => Math.Floor(b.TimeSeconds) < ScenarioElapsedSeconds - BookmarkStepEpsilonSeconds);

    /// <summary>Seeks to the first bookmark after the current position; no-op when there is none.</summary>
    public Task SeekNextBookmarkAsync() => SeekNextBookmarkAsync(new CommandLineSink(this));

    /// <summary>Seeks to the first bookmark after the current position, the rewind's statuses written to <paramref name="sink"/>.</summary>
    private async Task SeekNextBookmarkAsync(ICommandTextSink sink)
    {
        if (FindNextBookmark() is { } next)
        {
            await RewindToSeconds(next.TimeSeconds, sink);
        }
    }

    /// <summary>Seeks to the last bookmark before the current position; no-op when there is none.</summary>
    public Task SeekPrevBookmarkAsync() => SeekPrevBookmarkAsync(new CommandLineSink(this));

    /// <summary>Seeks to the last bookmark before the current position, the rewind's statuses written to <paramref name="sink"/>.</summary>
    private async Task SeekPrevBookmarkAsync(ICommandTextSink sink)
    {
        if (FindPrevBookmark() is { } prev)
        {
            await RewindToSeconds(prev.TimeSeconds, sink);
        }
    }

    /// <summary>
    /// Handles the client-side half of the <c>BM</c> verb — the read-only <c>LIST</c> query and the
    /// <c>GO</c>/<c>NEXT</c>/<c>PREV</c> seeks, which need <see cref="RewindToSeconds(double)"/> and so have no
    /// server-side form. Returns false for the mutating actions, which the caller forwards to the server.
    /// </summary>
    private async Task<bool> TryHandleBookmarkLocallyAsync(BookmarkCommand bookmark, ICommandTextSink sink)
    {
        switch (bookmark.Action)
        {
            case BookmarkAction.List:
                ListBookmarks();
                return true;
            case BookmarkAction.Next:
                await SeekNextBookmarkAsync(sink);
                return true;
            case BookmarkAction.Prev:
                await SeekPrevBookmarkAsync(sink);
                return true;
            case BookmarkAction.Goto:
                TimelineBookmarkVm? target = Bookmarks.FirstOrDefault(b => b.Id == bookmark.Id);
                if (target is null)
                {
                    sink.ReportError($"No bookmark {bookmark.Id}");
                    return true;
                }

                await RewindToSeconds(target.TimeSeconds, sink);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Prints the bookmark list into this client's terminal only. It is a query over the local mirror,
    /// so broadcasting it would put one RPO's lookup on everyone else's terminal.
    /// </summary>
    private void ListBookmarks()
    {
        if (Bookmarks.Count == 0)
        {
            AddSystemEntry("No bookmarks");
            return;
        }

        foreach (TimelineBookmarkVm b in Bookmarks)
        {
            string name = b.Label ?? "(unnamed)";
            string creator = string.IsNullOrWhiteSpace(b.CreatorInitials) ? "" : $" — {b.CreatorInitials}";
            AddSystemEntry($"{b.Id}  {b.TimeText}  {name}{creator}");
        }
    }

    /// <summary>Snapshot the current bookmarks for embedding into a recording archive on save.</summary>
    public IReadOnlyList<TimelineBookmark> SnapshotBookmarks() =>
        [.. Bookmarks.Select(b => new TimelineBookmark(b.Id, b.TimeSeconds, b.Name, b.CreatorInitials) { Callsign = b.Callsign, Reason = b.Reason })];

    private void OnBookmarksChanged(BookmarksChangedDto dto) => Dispatcher.UIThread.Post(() => ApplyBookmarks(dto.Bookmarks));

    /// <summary>Replace the bookmark list from a server broadcast or the join-time room-state seed.</summary>
    public void ApplyBookmarks(List<TimelineBookmarkDto>? bookmarks)
    {
        Bookmarks.Clear();
        if (bookmarks is not null)
        {
            List<TimelineBookmarkVm> rows = [.. bookmarks.OrderBy(b => b.TimeSeconds).Take(MaxBookmarks).Select(NewBookmarkVm)];
            ShareToolTipsWithinASecond(rows);
            foreach (TimelineBookmarkVm row in rows)
            {
                Bookmarks.Add(row);
            }
        }
        OnPropertyChanged(nameof(HasBookmarks));
    }

    private static void ShareToolTipsWithinASecond(List<TimelineBookmarkVm> rows)
    {
        foreach (IGrouping<double, TimelineBookmarkVm> second in rows.GroupBy(row => Math.Floor(row.TimeSeconds)).Where(group => group.Count() > 1))
        {
            string shared = string.Join('\n', second.Select(row => row.OwnToolTipText));
            foreach (TimelineBookmarkVm row in second)
            {
                row.SecondToolTipText = shared;
            }
        }
    }

    /// <summary>Clear all bookmarks locally at a session boundary (scenario load/unload, room join).</summary>
    public void ClearBookmarks()
    {
        if (Bookmarks.Count == 0)
        {
            return;
        }
        Bookmarks.Clear();
        OnPropertyChanged(nameof(HasBookmarks));
    }

    private async Task SendAddBookmarkAsync(double timeSeconds, string? name)
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            CommandResultDto result = await _connection.AddBookmarkAsync(timeSeconds, name, _preferences.UserInitials);
            StatusText = result.Success
                ? $"Bookmark added at {FormatTime(timeSeconds)}"
                : (result.Message ?? FailureText.CouldNot("add the bookmark", reason: null));
        }
        catch (Exception ex)
        {
            _log.AddBookmarkFailed(ex);
            StatusText = FailureText.CouldNot("add the bookmark", ex);
        }
    }

    /// <summary>
    /// The <see cref="TerminalEntry.LastSequence"/> as it stood when the present run began (a scenario loaded or restarted,
    /// a recording loaded, a room joined or left): a line at or below it is of an earlier run. A rewind keeps it.
    /// </summary>
    internal long RunStartSequence { get; private set; }

    /// <summary>
    /// A number of the present run, new at every run start: two runs with no terminal line between them still differ.
    /// </summary>
    internal long RunNumber { get; private set; }

    // The position at which the room's running load began, ahead of the lines the load itself says.
    private long? _loadStartSequence;

    private void StartRun(long sequence)
    {
        RunStartSequence = sequence;
        RunNumber++;
        _loadStartSequence = null;
    }

    /// <summary>Begins the run of a scenario load, from before the load's own lines when its start was seen.</summary>
    private void StartLoadedRun() => StartRun(_loadStartSequence ?? TerminalEntry.LastSequence);

    /// <summary>
    /// Begins a run for a joined room, unless this is a reconnect into the run already shown: the same room, scenario and
    /// session start. A load the state reports and this client was not tracking begins here for it. Called before the state is
    /// applied.
    /// </summary>
    private void StartRunForRoomState(RoomStateDto state)
    {
        bool sameRun = (ActiveRoomId == state.RoomId) && (ActiveScenarioId == state.ScenarioId) && (SessionStartUtc == state.SessionStartUtc);
        if (!sameRun)
        {
            StartRun(TerminalEntry.LastSequence);
        }

        if (state.LoadingBy is null)
        {
            _loadStartSequence = null;
        }
        else if (RoomLoadingBy is null)
        {
            _loadStartSequence = TerminalEntry.LastSequence;
        }
    }

    /// <summary>Whether <paramref name="entry"/>'s moment can be flagged: a second of the present run that has come.</summary>
    internal bool CanFlagLine(TerminalEntry entry) =>
        (entry.ElapsedSeconds is { } seconds) && (seconds <= ScenarioElapsedSeconds) && (entry.Sequence > RunStartSequence);

    /// <summary>The status line of a flag whose note was sent after the run it was clicked in had ended.</summary>
    internal const string FlagRunChangedStatus = "The scenario changed: flag not added";

    /// <summary>
    /// Test seam: when set, <see cref="SendFlagAsync"/> hands it the flag's second, note and callsign in place of the hub
    /// call; null in production.
    /// </summary>
    internal Func<double, string, string?, Task<CommandResultDto>>? FlagSubmitter { get; set; }

    /// <summary>
    /// Flags <paramref name="timeSeconds"/> with <paramref name="note"/>, about <paramref name="callsign"/> (null for no
    /// aircraft). <paramref name="runNumber"/> is <see cref="RunNumber"/> as it stood at the click: nothing is sent once
    /// that run has ended. The outcome, a refusal or a failed send included, is shown in the status line.
    /// </summary>
    internal async Task SendFlagAsync(double timeSeconds, string note, string? callsign, long runNumber)
    {
        if (runNumber != RunNumber)
        {
            StatusText = FlagRunChangedStatus;
            return;
        }

        try
        {
            CommandResultDto result = await (
                FlagSubmitter?.Invoke(timeSeconds, note, callsign) ?? _connection.AddFlagAsync(timeSeconds, note, callsign, _preferences.UserInitials)
            );
            string subject = callsign is null ? "" : $" {callsign}";
            StatusText = result.Success
                ? $"Flagged{subject} at {TerminalPanelView.FormatElapsed(timeSeconds)}"
                : (result.Message ?? "Add flag failed");
        }
        catch (Exception ex)
        {
            _log.AddFlagFailed(ex);
            StatusText = $"Add flag error: {ex.Message}";
        }
    }

    private async Task SendRenameBookmarkAsync(string id, string? name)
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            await _connection.RenameBookmarkAsync(id, name);
        }
        catch (Exception ex)
        {
            _log.RenameBookmarkFailed(ex);
            StatusText = FailureText.CouldNot("rename the bookmark", ex);
        }
    }

    private async Task SendDeleteBookmarkAsync(string id)
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            CommandResultDto result = await _connection.DeleteBookmarkAsync(id);
            if (result.Success)
            {
                StatusText = "Bookmark deleted";
            }
        }
        catch (Exception ex)
        {
            _log.DeleteBookmarkFailed(ex);
            StatusText = FailureText.CouldNot("delete the bookmark", ex);
        }
    }

    private TimelineBookmarkVm NewBookmarkVm(TimelineBookmarkDto bookmark)
    {
        return new TimelineBookmarkVm
        {
            Id = bookmark.Id,
            TimeSeconds = bookmark.TimeSeconds,
            Name = bookmark.Name,
            CreatorInitials = bookmark.CreatorInitials,
            Callsign = bookmark.Callsign,
            Reason = bookmark.Reason,
            RenameRequested = RequestRenameBookmark,
            DeleteRequested = bm => _ = SendDeleteBookmarkAsync(bm.Id),
            JumpRequested = bm => RewindToSeconds(bm.TimeSeconds),
        };
    }

    private void RequestRenameBookmark(TimelineBookmarkVm bookmark)
    {
        BookmarkNamePromptRequested?.Invoke(
            new BookmarkNamePrompt(
                InitialName: bookmark.Name,
                OnSave: name => _ = SendRenameBookmarkAsync(bookmark.Id, name),
                OnCancel: static () => { }
            )
        );
    }
}

internal static partial class MainViewModelBookmarksLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Add bookmark failed")]
    internal static partial void AddBookmarkFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Add flag failed")]
    internal static partial void AddFlagFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Rename bookmark failed")]
    internal static partial void RenameBookmarkFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Delete bookmark failed")]
    internal static partial void DeleteBookmarkFailed(this ILogger logger, Exception ex);
}

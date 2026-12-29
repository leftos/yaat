using Yaat.Sim.Commands;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Simulation.Bookmarks;

/// <summary>
/// The mutating <c>BM</c> verbs over the engine: <c>ADD</c> (authored by the issuing controller's initials and stamped
/// at the scenario's current second), <c>REN</c>, <c>DEL</c> and <c>DEL ALL</c>, through the same
/// <see cref="SimulationEngine.AddBookmark"/> / <see cref="SimulationEngine.RenameBookmark"/> /
/// <see cref="SimulationEngine.DeleteBookmark"/> / <see cref="SimulationEngine.DeleteAllBookmarks"/> bodies the room's
/// bookmark RPCs call, so both paths mark the set dirty alike and the host broadcasts once. The message is the
/// terminal response. The remaining actions (<c>LIST</c>, <c>GO</c>, <c>NEXT</c>, <c>PREV</c>) are the client's.
/// <c>FLAG</c> adds through <see cref="SimulationEngine.AddFlag"/>, a bookmark that names the addressed aircraft.
///
/// <para>
/// What the bodies touched reaches the host as <see cref="Spine.IStateChangeConsumer.OnBookmarksChanged"/>.
/// </para>
/// </summary>
public static class BookmarkCommandHandler
{
    public static CommandResult Handle(SimulationEngine engine, BookmarkCommand command, string initials)
    {
        if (engine.Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        return command.Action switch
        {
            BookmarkAction.Add => HandleAdd(engine, scenario, command, initials),
            BookmarkAction.Rename => HandleRename(engine, command),
            BookmarkAction.Delete => HandleDelete(engine, command),
            BookmarkAction.DeleteAll => HandleDeleteAll(engine),
            _ => new CommandResult(false, $"BM {command.Action} is handled by the client, not the server"),
        };
    }

    private static CommandResult HandleAdd(SimulationEngine engine, SimScenarioState scenario, BookmarkCommand command, string initials)
    {
        CommandResult added = engine.AddBookmark(scenario.ElapsedSeconds, command.Name, initials);
        return new CommandResult(
            added.Success,
            added.Success
                ? $"Bookmark {added.Message} added at {FormatBookmarkTime(scenario.ElapsedSeconds)}"
                : added.Message ?? "Add bookmark failed"
        );
    }

    /// <summary>
    /// <c>FLAG</c>: bookmarks the current second with the note, about the aircraft the command was addressed to. A callsign
    /// that names no aircraft is refused as an aircraft command is; an empty one flags the moment alone.
    /// </summary>
    public static CommandResult HandleFlag(SimulationEngine engine, FlagCommand command, ActionInput input)
    {
        if (engine.Scenario is not { } scenario)
        {
            return new CommandResult(false, "No active scenario");
        }

        string? callsign = null;
        if (input.Callsign.Length > 0)
        {
            callsign = engine.FindAircraft(input.Callsign)?.Callsign;
            if (callsign is null)
            {
                return ActionRefusals.AircraftNotFound(input.Callsign);
            }
        }

        CommandResult added = engine.AddFlag(scenario.ElapsedSeconds, command.Note, callsign, input.Initials);
        if (!added.Success)
        {
            return added;
        }

        string subject = callsign is null ? "" : $" {callsign}";
        return new CommandResult(true, $"Flagged{subject} at {FormatBookmarkTime(scenario.ElapsedSeconds)}: {command.Note}");
    }

    private static CommandResult HandleRename(SimulationEngine engine, BookmarkCommand command)
    {
        CommandResult renamed = engine.RenameBookmark(command.Id!, command.Name);
        string message = renamed.Success
            ? (command.Name is null ? $"Bookmark {command.Id} name cleared" : $"Bookmark {command.Id} renamed to \"{command.Name}\"")
            : renamed.Message ?? "Rename bookmark failed";
        return new CommandResult(renamed.Success, message);
    }

    private static CommandResult HandleDelete(SimulationEngine engine, BookmarkCommand command)
    {
        CommandResult deleted = engine.DeleteBookmark(command.Id!);
        return new CommandResult(deleted.Success, deleted.Success ? $"Bookmark {command.Id} deleted" : deleted.Message ?? "Delete bookmark failed");
    }

    private static CommandResult HandleDeleteAll(SimulationEngine engine)
    {
        int removed = engine.DeleteAllBookmarks();
        return new CommandResult(removed > 0, removed > 0 ? $"Deleted {removed} bookmark(s)" : "No bookmarks");
    }

    private static string FormatBookmarkTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(seconds);
        return $"{(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
    }
}

using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Commands;

/// <summary>Warns of the parts of a command dropped because an alias in them names nothing.</summary>
public static partial class CommandDispatcher
{
    /// <summary>A part dropped because an alias in it names nothing.</summary>
    /// <param name="Warning">The terminal's line.</param>
    /// <param name="Reason">Why, without the part's text.</param>
    internal readonly record struct DroppedPart(string Warning, string Reason);

    /// <summary>
    /// Shows each of <paramref name="parts"/> on the terminal and logs it in the same words, its reason beside it. Only for a part the live
    /// <paramref name="aircraft"/> loses: a dry run drops parts of a clone and must say nothing.
    /// </summary>
    internal static void WarnOfDroppedParts(AircraftState aircraft, IReadOnlyList<DroppedPart> parts)
    {
        foreach ((string warning, string reason) in parts)
        {
            aircraft.PendingWarnings.Add(warning);
            Log.CommandPartDropped(aircraft.Callsign, warning, reason);
        }
    }
}

internal static partial class CommandDispatcherDroppedPartsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "[Dropped] {Callsign}: {Message}, because {Reason}")]
    internal static partial void CommandPartDropped(this ILogger logger, string callsign, string message, string reason);
}

using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Commands;

/// <summary>Warns of the parts of a command dropped because an alias in them names nothing.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Shows each of <paramref name="warnings"/> on the terminal and logs it in the same words. Only for a part the live
    /// <paramref name="aircraft"/> loses: a dry run drops parts of a clone and must say nothing.
    /// </summary>
    internal static void WarnOfDroppedParts(AircraftState aircraft, IReadOnlyList<string> warnings)
    {
        foreach (string warning in warnings)
        {
            aircraft.PendingWarnings.Add(warning);
            Log.CommandPartDropped(aircraft.Callsign, warning);
        }
    }
}

internal static partial class CommandDispatcherDroppedPartsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "[Dropped] {Callsign}: {Message}")]
    internal static partial void CommandPartDropped(this ILogger logger, string callsign, string message);
}

using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// The strip verbs' preconditions as pure functions over the facts they read: whether a strip sits in a bay, which bay
/// a STRIP or HSC names from the student's position, whether a rack exists and how many lines a half-strip carries. The
/// strip command handler and the Scenario Editor's strip checks both call them, so a check fails exactly when the
/// handler would, with the handler's own message.
/// </summary>
public static class StripPreconditions
{
    /// <summary>The most lines a half-strip holds, the callsign line an aircraft-scoped HSC adds included.</summary>
    public const int HalfStripMaxLines = 6;

    private const string NoAccessibleBays = "No accessible strip bays for current position";

    private static readonly ILogger Log = SimLog.CreateLogger("StripPreconditions");

    /// <summary>True when a leading token is an explicit full-strip id (<c>STRIP_…</c> or <c>ARRIVAL_…</c>) rather than a bay name.</summary>
    /// <param name="token">The token.</param>
    /// <returns>Whether it is a full-strip id.</returns>
    public static bool IsFullStripId(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.StartsWith(StripMutations.DepartureStripIdPrefix, StringComparison.OrdinalIgnoreCase)
            || token.StartsWith(StripMutations.ArrivalStripIdPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The refusal of a verb that needs the strip filed into a bay (AN, STRIPO): no strip, or one still in the printer;
    /// null when it is in a bay. The label follows the id form or the callsign form the command was typed in.
    /// </summary>
    /// <param name="bayId">The strip's bay id: null when there is no strip, empty while it is in a printer.</param>
    /// <param name="stripId">The strip's id.</param>
    /// <param name="callsign">The aircraft's callsign.</param>
    /// <param name="isIdForm">True when the command named the strip by its id.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? MustBeInBay(string? bayId, string stripId, string callsign, bool isIdForm)
    {
        if (bayId is null)
        {
            return isIdForm ? $"No flight strip {stripId}" : $"No flight strip for {callsign}";
        }

        if (bayId.Length == 0)
        {
            return isIdForm
                ? $"Flight strip {stripId} is still in the printer — move it to a bay first"
                : $"Flight strip for {callsign} is still in the printer — move it to a bay first";
        }

        return null;
    }

    /// <summary>The refusal of a 0-based rack the bay does not have; null when it has it.</summary>
    /// <param name="bay">The bay.</param>
    /// <param name="rack">The 0-based rack.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? RackOutOfRange(StripBayConfig bay, int rack)
    {
        ArgumentNullException.ThrowIfNull(bay);
        return ((rack < 0) || (rack >= bay.NumberOfRacks)) ? $"Rack {rack + 1} out of range (bay {bay.Name} has {bay.NumberOfRacks} racks)" : null;
    }

    /// <summary>The lines a half-strip holds: the user lines, plus the callsign line when the command is aircraft-scoped.</summary>
    /// <param name="callsign">The selected aircraft's callsign; empty for a global command.</param>
    /// <param name="userLineCount">The user lines the command carries.</param>
    /// <returns>The line count.</returns>
    public static int HalfStripLineCount(string? callsign, int userLineCount) => string.IsNullOrEmpty(callsign) ? userLineCount : userLineCount + 1;

    /// <summary>The refusal of a half-strip with more than <see cref="HalfStripMaxLines"/> lines; null otherwise.</summary>
    /// <param name="verb">The verb named in the refusal (HSC, HSA).</param>
    /// <param name="totalLines">The half-strip's lines.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? LineCapError(string verb, int totalLines) =>
        (totalLines > HalfStripMaxLines) ? $"{verb} supports at most {HalfStripMaxLines} lines (got {totalLines})" : null;

    /// <summary>
    /// The bays a command from the student's position may target: command-targetable, not only the position's display
    /// set; empty without a configuration or a student callsign.
    /// </summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="studentCallsign">The student position's callsign.</param>
    /// <returns>The bays.</returns>
    public static IReadOnlyList<AccessibleBay> CommandTargetableBays(ArtccConfigRoot? config, string? studentCallsign) =>
        ((config is null) || string.IsNullOrEmpty(studentCallsign)) ? [] : config.GetAllCommandTargetableStripBays(studentCallsign);

    /// <summary>The bay an HSC (or a bay-scoped half-strip verb) names, as the student's position resolves it, or the refusal.</summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="studentCallsign">The student position's callsign.</param>
    /// <param name="facilityId">The facility the command names.</param>
    /// <param name="bayName">The bay the command names.</param>
    /// <returns>The bay, or the refusal.</returns>
    public static (AccessibleBay? Bay, string? Error) ResolveBay(ArtccConfigRoot? config, string? studentCallsign, string facilityId, string bayName)
    {
        if ((config is null) || string.IsNullOrEmpty(studentCallsign))
        {
            return (null, "No active position");
        }

        AccessibleBay? bay = config.GetAccessibleStripBay(studentCallsign, facilityId, bayName);
        return (bay is null) ? (null, $"Unknown strip bay '{facilityId}/{bayName}'") : (bay, null);
    }

    /// <summary>
    /// The destination of a STRIP move's tokens (the strip-id token already removed) among the command-targetable bays,
    /// with its rack checked, or the refusal.
    /// </summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="studentCallsign">The student position's callsign.</param>
    /// <param name="tokens">The destination tokens.</param>
    /// <returns>The bay, its owner, the 0-based rack and the optional index, or the refusal.</returns>
    public static (StripBayConfig? Bay, string? FacilityId, int Rack, int? Index, string? Error) ResolveMoveDestination(
        ArtccConfigRoot? config,
        string? studentCallsign,
        IReadOnlyList<string> tokens
    )
    {
        ArgumentNullException.ThrowIfNull(tokens);
        IReadOnlyList<AccessibleBay> accessible = CommandTargetableBays(config, studentCallsign);
        if (accessible.Count == 0)
        {
            return RefuseMove(NoAccessibleBays);
        }

        if (StripMutations.ResolveStripDest(tokens, accessible) is not { } resolved)
        {
            return RefuseMove($"Unknown strip bay or invalid rack/index: {string.Join(' ', tokens)}");
        }

        return (RackOutOfRange(resolved.Bay, resolved.Rack) is { } rackError)
            ? RefuseMove(rackError)
            : (resolved.Bay, resolved.FacilityId, resolved.Rack, resolved.Index, null);
    }

    private static (StripBayConfig? Bay, string? FacilityId, int Rack, int? Index, string? Error) RefuseMove(string error)
    {
        Log.STRIPDestinationRefused(error);

        return (null, null, 0, null, error);
    }
}

internal static partial class StripPreconditionsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "STRIP destination refused: {Error}")]
    internal static partial void STRIPDestinationRefused(this ILogger logger, string error);
}

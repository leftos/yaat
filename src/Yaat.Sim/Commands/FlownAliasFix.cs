using Yaat.Sim.Data;

namespace Yaat.Sim.Commands;

/// <summary>
/// The fix lookup of a command argument that may be a flown-route alias still to be picked. Where the parse accepts one
/// (<see cref="FixResolutionContext.AcceptsFlownAliases"/>) it stands in with a position that means nothing: the command is parsed
/// again, with a real fix, before anything flies, draws or measures it.
/// </summary>
internal static class FlownAliasFix
{
    /// <summary>The position of the one fix <paramref name="name"/> names; <c>&amp;nav</c> alone names a whole route, so it finds none.</summary>
    internal static (double Lat, double Lon)? Position(NavigationDatabase navDb, string name, FixResolutionContext ctx) =>
        (Accepted(name, ctx) is { Position: > 0 }) ? (0, 0) : navDb.GetFixPosition(name, ctx);

    /// <summary>The position of <paramref name="name"/> in a list of fixes, where <c>&amp;nav</c> may stand for the whole route.</summary>
    internal static (double Lat, double Lon)? PositionInList(NavigationDatabase navDb, string name, FixResolutionContext ctx) =>
        (Accepted(name, ctx) is { Position: null or > 0 }) ? (0, 0) : navDb.GetFixPosition(name, ctx);

    /// <summary>Why a takeoff clearance cannot hold <paramref name="name"/>; null when it is no flown-route alias this parse accepts.</summary>
    internal static string? TakeoffRefusal(string name, FixResolutionContext ctx) =>
        (Accepted(name, ctx) is null) ? null : TakeoffRefusal(name.ToUpperInvariant());

    /// <summary>Why a block cannot hold a takeoff clearance and the alias one of its commands carries; null when it does not.</summary>
    internal static string? TakeoffRefusal(IReadOnlyList<ParsedCommand> commands)
    {
        if (!commands.Any(command => command is ClearedForTakeoffCommand or ClearedTakeoffPresentCommand))
        {
            return null;
        }

        string? text = commands.Select(command => command.AliasText).FirstOrDefault(aliasText => aliasText is not null);
        return (text is not null) && (RouteFixAliasText.FirstFlownAlias(text) is { } alias) ? TakeoffRefusal(alias) : null;
    }

    private static string TakeoffRefusal(string alias) =>
        $"a takeoff clearance cannot take {alias}: no route is flown before takeoff, so name the fix or use &rte";

    private static RouteFixAlias? Accepted(string name, FixResolutionContext ctx) =>
        (ctx.AcceptsFlownAliases && RouteFixAliasNames.IsFlown(name)) ? RouteFixAliasNames.Parse(name[1..]) : null;
}

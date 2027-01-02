using Yaat.Sim.Commands;
using Yaat.Sim.Commands.Arguments;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The taxi route a pointed or focused menu row previews (<see cref="IMenuHost.SetRoutePreview"/>), with what the row's command says
/// of the runways on it. The route itself is shared between rows and never carries them.
/// </summary>
/// <param name="Route">The route the surface draws.</param>
/// <param name="CrossedRunways">The runways the row's command clears the aircraft across.</param>
/// <param name="HoldShortRunways">The runways the row's command has it hold short of.</param>
public sealed record RoutePreview(TaxiRoute Route, IReadOnlyList<RunwayIdentifier> CrossedRunways, IReadOnlyList<RunwayIdentifier> HoldShortRunways)
{
    /// <summary>
    /// <paramref name="route"/> as the row sending <paramref name="command"/> previews it, the command read as the simulation reads it;
    /// null without a route.
    /// </summary>
    public static RoutePreview? Of(TaxiRoute? route, string command)
    {
        if (route is null)
        {
            return null;
        }

        List<ParsedCommand> parts = [.. (CommandParser.ParseCompound(command).Value?.Blocks ?? []).SelectMany(block => block.Commands)];
        return new RoutePreview(route, Runways(parts.SelectMany(Crossed)), Runways(parts.SelectMany(HeldShortOf)));
    }

    private static IEnumerable<string> Crossed(ParsedCommand part) =>
        part switch
        {
            TaxiCommand taxi => taxi.CrossRunways ?? [],
            CrossRunwayCommand cross => cross.RunwayIds,
            _ => [],
        };

    private static IEnumerable<string> HeldShortOf(ParsedCommand part) =>
        part switch
        {
            TaxiCommand taxi => taxi.HoldShorts.Select(hold => hold.MatchKey),
            CrossRunwayCommand cross => cross.HoldShorts.Select(hold => hold.MatchKey),
            HoldShortCommand hold => [hold.Target.MatchKey],
            _ => [],
        };

    private static List<RunwayIdentifier> Runways(IEnumerable<string> names) =>
        [.. names.Where(name => RunwayArgument.TryParse(name) is not null).Select(RunwayIdentifier.Parse)];
}

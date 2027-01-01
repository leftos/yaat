using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ViewModels.Authoring;

/// <summary>What the issue list calls the things a ground-graph edge name stands for: taxiways, runways and the apron.</summary>
internal static class AirportEditorIssueNames
{
    private const string Taxiway = "taxiway";
    private const string Runway = "runway";
    private const string Apron = "apron";

    /// <summary>What one edge is: "taxiway B7", "runways 10L/28R and 01L/19R", "the apron and taxiway A".</summary>
    /// <param name="edgeName">The edge's name, or null.</param>
    /// <returns>The words as they stand inside a sentence, or null for no name.</returns>
    public static string? OfEdge(string? edgeName)
    {
        List<(string Kind, string Name)> things = [.. TaxiRouteFormatter.NameMembers(edgeName ?? "").Select(Thing)];
        if (things.Count == 0)
        {
            return null;
        }

        string kind = things[0].Kind;
        bool plural = (things.Count > 1) && (kind != Apron) && things.TrueForAll(thing => thing.Kind == kind);
        return plural ? $"{kind}s {Join([.. things.Select(thing => thing.Name)])}" : Join([.. things.Select(Single)]);
    }

    /// <summary>The names of a group of edges as a list, each once, a taxiway by its name alone and no crossing link.</summary>
    /// <param name="edgeNames">The edges' names.</param>
    /// <returns>The list, capitalised to open a sentence; empty when there is nothing to name.</returns>
    public static string List(IReadOnlyList<string> edgeNames)
    {
        IEnumerable<string> members = edgeNames.SelectMany(TaxiRouteFormatter.NameMembers);
        List<(string Kind, string Name)> things = [.. members.Where(name => !GroundEdge.IsRunwayCrossingLinkName(name)).Select(Thing).Distinct()];
        string list = string.Join(", ", things.Select(thing => thing.Kind == Taxiway ? thing.Name : Single(thing)));

        // A taxiway's name keeps the case the map gives it.
        return (things.Count == 0) || (things[0].Kind == Taxiway) ? list : Capitalised(list);
    }

    /// <summary>The text with its first letter in upper case.</summary>
    /// <param name="text">A text that is not empty.</param>
    /// <returns>The text.</returns>
    public static string Capitalised(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    private static (string Kind, string Name) Thing(string name)
    {
        string designators = TaxiRouteFormatter.RunwayDesignators(name);
        if (designators != name)
        {
            return (Runway, designators);
        }

        return name.Equals("RAMP", StringComparison.OrdinalIgnoreCase) ? (Apron, "") : (Taxiway, name);
    }

    private static string Single((string Kind, string Name) thing) => thing.Kind == Apron ? "the apron" : $"{thing.Kind} {thing.Name}";

    private static string Join(IReadOnlyList<string> words) =>
        words.Count == 1 ? words[0] : $"{string.Join(", ", words.Take(words.Count - 1))} and {words[^1]}";
}

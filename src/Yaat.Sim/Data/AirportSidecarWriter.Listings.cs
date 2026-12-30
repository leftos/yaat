namespace Yaat.Sim.Data;

// What the airport's other sidecars list: the catalog merges every file, so those entries apply whatever the target says.
public static partial class AirportSidecarWriter
{
    /// <summary>
    /// The airport's sidecars in the checkout other than the one <see cref="WriteMovementMarks"/> writes, by each name
    /// they list in either movement key: the catalog merges every file, so those entries apply whatever the target says.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>Each listed name and the files (relative to the checkout) listing it; empty when none or unreadable.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadOtherListings(string? checkoutFolder, string? airportId, string? artccId) =>
        ReadOtherNames(checkoutFolder, airportId, artccId, sidecar => sidecar.MovementAreaTaxiways.Concat(sidecar.NonMovementTaxilanes));

    /// <summary>
    /// The airport's sidecars in the checkout other than the one <see cref="WriteSidecar"/> writes, by each name they list
    /// under <c>helipads</c>.
    /// </summary>
    /// <param name="checkoutFolder">The YAAT source checkout's root.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null when unknown.</param>
    /// <param name="artccId">The airport's ARTCC, or null when unknown.</param>
    /// <returns>Each listed name and the files (relative to the checkout) listing it; empty when none or unreadable.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadOtherHelipadListings(
        string? checkoutFolder,
        string? airportId,
        string? artccId
    ) => ReadOtherNames(checkoutFolder, airportId, artccId, sidecar => sidecar.Helipads.Select(name => name.Trim()));

    private static Dictionary<string, IReadOnlyList<string>> ReadOtherNames(
        string? checkoutFolder,
        string? airportId,
        string? artccId,
        Func<AirportSidecar, IEnumerable<string>> names
    )
    {
        var listings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Resolve(checkoutFolder?.Trim(), airportId, artccId).Target is { } target)
            {
                foreach (string other in target.OtherHolders)
                {
                    AddListings(listings, target.Root, other, names);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.ReadingSOtherSidecarsInFailed(ex, airportId, checkoutFolder);
        }

        return listings.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    private static void AddListings(
        Dictionary<string, List<string>> listings,
        string root,
        string file,
        Func<AirportSidecar, IEnumerable<string>> names
    )
    {
        if (AirportSidecarLoader.LoadFiles([file]).Airports is not [AirportSidecar sidecar])
        {
            return;
        }

        string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        foreach (string name in names(sidecar).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!listings.TryGetValue(name, out List<string>? files))
            {
                files = [];
                listings[name] = files;
            }

            files.Add(relative);
        }
    }

    // One line per unlisted stand another sidecar of the airport still lists: that entry still makes it a helipad.
    private static IEnumerable<string> AlsoListedHelipads(SidecarTarget target, IReadOnlyDictionary<string, bool> flags)
    {
        var listings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string other in target.OtherHolders)
        {
            AddListings(listings, target.Root, other, sidecar => sidecar.Helipads.Select(name => name.Trim()));
        }

        return flags
            .Where(flag => !flag.Value)
            .Select(flag => flag.Key.Trim().ToUpperInvariant())
            .Order(StringComparer.Ordinal)
            .SelectMany(name => listings.GetValueOrDefault(name, []).Select(file => AlsoListedLine(name, file)));
    }
}

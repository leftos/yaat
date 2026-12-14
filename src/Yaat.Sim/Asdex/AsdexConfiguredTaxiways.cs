namespace Yaat.Sim.Asdex;

/// <summary>
/// The airport's sidecar <c>asdexLandingTaxiways</c> list applied to the ground layout's taxiway segments: a null set is no list
/// authored, so every taxiway alerts; an empty set is a list naming none, so no segment is left to alert on.
/// </summary>
public static class AsdexConfiguredTaxiways
{
    /// <summary>
    /// <paramref name="segments"/> limited to the taxiways <paramref name="configured"/> names, or uncopied and unfiltered when it
    /// is null. The set is expected to compare case-insensitively, which is what the loader and the catalog build.
    /// </summary>
    public static IReadOnlyList<AsdexTaxiwaySegment> Filter(IReadOnlyList<AsdexTaxiwaySegment> segments, IReadOnlySet<string>? configured)
    {
        if (configured is null)
        {
            return segments;
        }

        return [.. segments.Where(segment => configured.Contains(segment.Name))];
    }

    /// <summary>
    /// The names in <paramref name="names"/> that no segment in <paramref name="segments"/> carries, in list order, matched as
    /// <see cref="Filter"/> matches them: a name the layout spells in another case is known. Empty when every name is one of
    /// the layout's taxiways.
    /// </summary>
    public static IReadOnlyList<string> UnknownNames(IReadOnlyList<AsdexTaxiwaySegment> segments, IReadOnlyCollection<string> names)
    {
        HashSet<string> carried = new(segments.Select(segment => segment.Name), StringComparer.OrdinalIgnoreCase);
        return [.. names.Where(name => !carried.Contains(name))];
    }
}

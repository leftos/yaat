namespace Yaat.Sim.Data.Vnas;

/// <summary>Which facility's beacon code banks a session draws from.</summary>
public static class BeaconBankSource
{
    /// <summary>
    /// The banks of the first facility that has any, from <paramref name="studentFacilityId"/> up through its parents: a center's
    /// ERAM banks, a TRACON's STARS banks. A tower has none, so it takes its TRACON's. With no student facility, the ARTCC's own.
    /// Null when no facility on the way has a bank, and for a facility the config does not hold.
    /// </summary>
    public static BeaconBankSet? For(ArtccConfigRoot config, string? studentFacilityId)
    {
        string facilityId = string.IsNullOrEmpty(studentFacilityId) ? config.Facility.Id : studentFacilityId;
        return UpFrom(config.Facility, facilityId).Select(facility => BanksOf(facility, config.Facility)).FirstOrDefault(banks => banks is not null);
    }

    /// <summary>The facility <paramref name="id"/> and its parents, the top one last; empty when it is not in the tree.</summary>
    private static List<FacilityConfig> UpFrom(FacilityConfig root, string id)
    {
        if (root.Id == id)
        {
            return [root];
        }

        List<FacilityConfig>? below = root.ChildFacilities.Select(child => UpFrom(child, id)).FirstOrDefault(path => path.Count > 0);
        return below is null ? [] : [.. below, root];
    }

    private static BeaconBankSet? BanksOf(FacilityConfig facility, FacilityConfig artcc)
    {
        if (facility.EramConfiguration is { BeaconCodeBanks.Count: > 0 } eram)
        {
            return BeaconBankSet.FromEram(eram.BeaconCodeBanks, [.. AirportsIn(artcc), .. eram.InternalAirports]);
        }

        return facility.StarsConfiguration is { BeaconCodeBanks.Count: > 0 } stars ? BeaconBankSet.FromStars(stars.BeaconCodeBanks) : null;
    }

    /// <summary>
    /// The airports of a facility tree: its facility ids, since a tower's facility is named for its airport, and the internal
    /// airports of its STARS configurations, which name the fields with no facility of their own.
    /// </summary>
    private static IEnumerable<string> AirportsIn(FacilityConfig facility) =>
        [facility.Id, .. facility.StarsConfiguration?.InternalAirports ?? [], .. facility.ChildFacilities.SelectMany(AirportsIn)];
}

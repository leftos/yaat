using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Data.Vnas;

/// <summary>
/// For whom a frequency several positions share is looked up. A pilot sent to the frequency the student works reaches the
/// student, whichever position on it the configuration lists first.
/// </summary>
/// <param name="Student">The student's position; null when there is none.</param>
/// <param name="AirportId">The aircraft's airport; null when none is known.</param>
public sealed record FrequencyListener(TrackOwner? Student, string? AirportId);

/// <summary>The lookups that end in a radio frequency: the position on one, and the departure frequency a SID's clearance carries.</summary>
public static partial class ArtccConfigResolver
{
    /// <summary>
    /// Looks up a position by its assigned radio frequency, in MHz: the first of <see cref="FindPositionsByFrequency"/>, null
    /// when no position is on it.
    /// </summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="frequencyMhz">The frequency in MHz.</param>
    /// <param name="facilityHint">The facility preferred after the student's position (the issuer's or the student's); null prefers none.</param>
    /// <param name="listener">The student's position, preferred first, and the aircraft's airport; null prefers neither.</param>
    /// <returns>The position, or null.</returns>
    public static PositionConfig? FindPositionByFrequency(
        this ArtccConfigRoot config,
        double frequencyMhz,
        string? facilityHint,
        FrequencyListener? listener
    ) => config.FindPositionsByFrequency(frequencyMhz, facilityHint, listener) is [var first, ..] ? first : null;

    /// <summary>
    /// Every position on a frequency. Fields far apart share one (Fresno and San Jose Ground are both 121.7), so the order is
    /// the preference: the student's own position, then the positions of <paramref name="facilityHint"/>, then those of the
    /// airport's cab facility, then those of the facility above it, then load order.
    /// </summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="frequencyMhz">The frequency in MHz.</param>
    /// <param name="facilityHint">The facility preferred after the student's position; null prefers none.</param>
    /// <param name="listener">The student's position and the aircraft's airport; null prefers neither.</param>
    /// <returns>The positions, the preferred first.</returns>
    public static IReadOnlyList<PositionConfig> FindPositionsByFrequency(
        this ArtccConfigRoot config,
        double frequencyMhz,
        string? facilityHint,
        FrequencyListener? listener
    )
    {
        var matches = new List<(string FacilityId, PositionConfig Position)>();
        CollectPositionsByFrequency(config.Facility, (long)Math.Round(frequencyMhz * 1_000_000.0), matches);
        IReadOnlyList<string> nearest = CabThenParent(config, listener?.AirportId);
        return
        [
            .. matches
                .OrderBy(m => IsStudents(config, m.Position, listener?.Student) ? 0 : 1)
                .ThenBy(m => (facilityHint is not null) && IsInFacility(config, m.Position, facilityHint) ? 0 : 1)
                .ThenBy(m => RankIn(nearest, m.FacilityId))
                .Select(m => m.Position),
        ];
    }

    private static void CollectPositionsByFrequency(
        FacilityConfig facility,
        long frequencyHz,
        List<(string FacilityId, PositionConfig Position)> matches
    )
    {
        const long ToleranceHz = 5_000; // ±5 kHz covers 8.33 kHz spacing rounded to 25 kHz typing.
        foreach (PositionConfig position in facility.Positions)
        {
            if (Math.Abs(position.Frequency - frequencyHz) <= ToleranceHz)
            {
                matches.Add((facility.Id, position));
            }
        }

        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectPositionsByFrequency(child, frequencyHz, matches);
        }
    }

    private static bool IsStudents(ArtccConfigRoot config, PositionConfig position, TrackOwner? student) =>
        (student is not null) && (config.ResolvePosition(position.Id) == student);

    private static bool IsInFacility(ArtccConfigRoot config, PositionConfig position, string facilityId) =>
        string.Equals(config.ResolvePosition(position.Id)?.FacilityId, facilityId, StringComparison.OrdinalIgnoreCase);

    private static int RankIn(IReadOnlyList<string> facilityIds, string facilityId)
    {
        for (int i = 0; i < facilityIds.Count; i++)
        {
            if (string.Equals(facilityIds[i], facilityId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return facilityIds.Count;
    }

    /// <summary>The airport's cab facility and the one above it; empty for no airport or one with no cab in the config.</summary>
    private static IReadOnlyList<string> CabThenParent(ArtccConfigRoot config, string? airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId) || (AiPositionResolver.FindCabFacility(config.Facility, airportId) is not { } cab))
        {
            return [];
        }

        var path = new List<FacilityConfig>();
        FindFacilityPath(config.Facility, cab.Id, path);
        return [.. path.AsEnumerable().Reverse().Take(2).Select(f => f.Id)];
    }

    /// <summary>
    /// The departure frequency the airport's TDLS configuration gives a clearance on <paramref name="sidId"/>. The SID's entry
    /// and its transition are chosen as <see cref="GetSidTdlsTopAltitude"/> chooses them: the exact name, else the same SID under
    /// another version; the transition, else the "- - - -" entry, else the first one that carries a frequency.
    /// </summary>
    /// <param name="config">The ARTCC configuration.</param>
    /// <param name="departureAirportId">The departure airport.</param>
    /// <param name="sidId">The SID's id.</param>
    /// <param name="transitionId">The transition; null when none is known.</param>
    /// <returns>The frequency as the configuration writes it ("120.900"), or null when it gives none.</returns>
    public static string? GetSidTdlsDepartureFrequency(this ArtccConfigRoot config, string departureAirportId, string sidId, string? transitionId)
    {
        if (FindTdlsConfigForAirport(config.Facility, NormalizeFaaAirport(departureAirportId)) is not { } tdls)
        {
            return null;
        }

        List<TdlsSidConfig> sids = [.. tdls.Sids, .. tdls.OpConfigs.SelectMany(c => c.Sids)];
        List<TdlsSidConfig> named = sids.FindAll(s => s.Name.Equals(sidId, StringComparison.OrdinalIgnoreCase));
        if (named.Count == 0)
        {
            string baseName = NavigationDatabase.StripTrailingDigits(sidId);
            named = sids.FindAll(s => NavigationDatabase.StripTrailingDigits(s.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase));
        }

        return named.Select(s => TransitionDepartureFrequency(s, transitionId)).FirstOrDefault(f => f is not null);
    }

    private static string? TransitionDepartureFrequency(TdlsSidConfig sid, string? transitionId)
    {
        List<TdlsSidTransitionConfig> carrying = sid.Transitions.FindAll(t => !string.IsNullOrWhiteSpace(t.DefaultDepFreq));
        TdlsSidTransitionConfig? chosen =
            carrying.Find(t => t.Name.Trim().Equals(transitionId, StringComparison.OrdinalIgnoreCase))
            ?? carrying.Find(t => t.Name.Trim() == TdlsNoTransitionName)
            ?? carrying.FirstOrDefault();
        return chosen?.DefaultDepFreq;
    }
}

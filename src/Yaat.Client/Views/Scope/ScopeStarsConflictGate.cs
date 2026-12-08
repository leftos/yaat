using Yaat.Client.Services;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The Scope's half of the STARS conflict display rule: a STARS conflict alert shows only in a facility the server shows it to
/// (an owner or an owner's child STARS facility), and an alert whose aircraft no STARS facility owns shows nowhere. The
/// training hub broadcasts to the whole room, so it lists on each STARS pair the facilities shown it
/// (<see cref="ConflictAlertDto.ShownFacilities"/>, from yaat-server's visibility helper, the same one CRC's STARS topic is
/// gated by); this gate only tests membership. A viewer with no STARS facility (<see cref="ScopeViewer.StarsFacilityId"/>: no
/// position yet, or an ERAM position) is shown every owned pair. A suppressed pair passes, since the Scope draws it dimmed.
/// </summary>
internal static class ScopeStarsConflictGate
{
    private static readonly IReadOnlyDictionary<string, ConflictAlertDto> NoPairs = new Dictionary<string, ConflictAlertDto>();

    /// <summary>Whether <paramref name="pair"/> is a STARS pair the ownership rule shows <paramref name="viewer"/>.</summary>
    public static bool IsShown(ConflictAlertDto pair, ScopeViewer viewer) =>
        (pair.Kind == ConflictAlertKind.Stars)
        && (pair.ShownFacilities.Count > 0)
        && ((viewer.StarsFacilityId is not { } facility) || pair.ShownFacilities.Contains(facility, StringComparer.Ordinal));

    /// <summary>
    /// The STARS pair of <paramref name="pairs"/> that <paramref name="callsign"/> shows when it is in several: the first, in
    /// broadcast order, that is unsuppressed and unacknowledged, else unsuppressed and acknowledged, else the first suppressed
    /// one; null when it is in none.
    /// </summary>
    public static ConflictAlertDto? PairFor(string callsign, IEnumerable<ConflictAlertDto> pairs)
    {
        List<ConflictAlertDto> own =
        [
            .. pairs.Where(c =>
                (c.Kind == ConflictAlertKind.Stars)
                && (string.Equals(c.CallsignA, callsign, StringComparison.Ordinal) || string.Equals(c.CallsignB, callsign, StringComparison.Ordinal))
            ),
        ];
        return own.FirstOrDefault(c => (!c.Suppressed) && (!c.Acknowledged)) ?? own.FirstOrDefault(c => !c.Suppressed) ?? own.FirstOrDefault();
    }

    /// <summary>The member of <paramref name="pair"/> that is not <paramref name="callsign"/>.</summary>
    public static string PeerOf(ConflictAlertDto pair, string callsign) =>
        string.Equals(pair.CallsignA, callsign, StringComparison.Ordinal) ? pair.CallsignB : pair.CallsignA;

    /// <summary>
    /// The STARS pair each callsign shows <paramref name="viewer"/>: <see cref="PairFor"/> applied to the pairs
    /// <see cref="IsShown"/> passes only, so a member of a pair the viewer is not shown draws no conflict for it.
    /// </summary>
    public static IReadOnlyDictionary<string, ConflictAlertDto> ShownPairs(IReadOnlyList<ConflictAlertDto>? pairs, ScopeViewer viewer)
    {
        if ((pairs is null) || (pairs.Count == 0))
        {
            return NoPairs;
        }

        List<ConflictAlertDto> shown = [.. pairs.Where(p => IsShown(p, viewer))];
        var byCallsign = new Dictionary<string, ConflictAlertDto>(StringComparer.Ordinal);
        foreach (ConflictAlertDto pair in shown)
        {
            AddRanked(byCallsign, pair.CallsignA, shown);
            AddRanked(byCallsign, pair.CallsignB, shown);
        }
        return byCallsign;
    }

    private static void AddRanked(Dictionary<string, ConflictAlertDto> byCallsign, string callsign, List<ConflictAlertDto> shown)
    {
        if (!byCallsign.ContainsKey(callsign) && (PairFor(callsign, shown) is { } pair))
        {
            byCallsign[callsign] = pair;
        }
    }
}

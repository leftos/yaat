using Yaat.Client.Models;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// What the ERAM altitude limit and RADAR FILTER rules read of one track: its Mode C altitude in hundreds of feet (null with no
/// Mode C, in standby or coasting), whether it has a full data block, whether it is in a conflict, whether its target draws a
/// primary symbol, whether it is paired, and whether the QB code list (SELECT BEACON's) holds its beacon code.
/// </summary>
internal readonly record struct EramFilterSubject(int? Altitude, bool HasFdb, bool InConflict, bool IsPrimary, bool IsPaired, bool BeaconSelected);

/// <summary>The viewer's ERAM filter settings: its target and LDB altitude limits (ALT LIM) and its RADAR FILTER toggles.</summary>
internal readonly record struct EramFilterSettings(EramAltitudeLimits Targets, EramAltitudeLimits Ldbs, EramRadarFilters Filters);

/// <summary>What ERAM's altitude limits hide of one track: its target, its history, its limited data block.</summary>
internal readonly record struct EramAltitudeVerdict(bool TargetHidden, bool HistoryHidden, bool LdbHidden);

/// <summary>
/// CRC's ERAM altitude limit filter (<c>ViewRadarTargets</c>, <c>ViewRadarTargetHistories</c>, <c>BaseLdbRenderObject</c>):
/// which of a track's target, history and limited data block the Radar draws under its target and LDB altitude limits and
/// its RADAR FILTER toggles. A full data block is never filtered, and a target with no Mode C is hidden with its history
/// unless something keeps it. Each rule is an OR of the clauses that keep the item; RADAR FILTER's re-admits are clauses
/// among them, so switching one on never hides anything.
/// </summary>
internal static class EramAltitudeFilter
{
    /// <summary>
    /// What <paramref name="settings"/> hide of <paramref name="subject"/>: its target and history under the target limits and
    /// RADAR FILTER when it draws the ERAM symbol (<paramref name="eramSymbol"/>), a hidden target taking its history with it,
    /// and its LDB under the LDB limits and RADAR FILTER when it draws an ERAM block (<paramref name="eramBlock"/>) that is not a
    /// full data block.
    /// </summary>
    internal static EramAltitudeVerdict Verdict(EramFilterSubject subject, bool eramSymbol, bool eramBlock, EramFilterSettings settings)
    {
        bool targetHidden = (eramSymbol) && (!ShowsTarget(subject, settings.Targets, settings.Filters));
        bool historyHidden = (targetHidden) || ((eramSymbol) && (!ShowsHistory(subject, settings.Targets, settings.Filters)));
        bool ldbHidden = (eramBlock) && (!subject.HasFdb) && (!ShowsLdb(subject, settings.Ldbs, settings.Filters));
        return new EramAltitudeVerdict(targetHidden, historyHidden, ldbHidden);
    }

    /// <summary>Whether <paramref name="glyph"/> is a primary symbol (CRC's <c>IsPrimary</c>): either primary or the weak one.</summary>
    internal static bool IsPrimary(EramTargetGlyph glyph) =>
        glyph is EramTargetGlyph.CorrelatedPrimary or EramTargetGlyph.UncorrelatedPrimary or EramTargetGlyph.UncorrelatedPrimaryWeak;

    /// <summary>
    /// Whether <paramref name="ac"/> draws a full data block for <paramref name="viewer"/> where the Scope's own level does not
    /// (the server's ERAM data block rule): a handoff inbound to the viewer, or a live point-out from or to the viewer's sector.
    /// </summary>
    internal static bool IsCoordinatedWithViewer(AircraftModel ac, ScopeViewer viewer) =>
        (IsHandoffToViewer(ac, viewer)) || (HasLivePointoutWithViewer(ac, viewer));

    // A handoff to the viewer's acting position (or redirected by it), or to its ERAM sector's C-prefixed sector code.
    private static bool IsHandoffToViewer(AircraftModel ac, ScopeViewer viewer)
    {
        TrackPositionIdentity peer = new(ac.HandoffPeer, ac.HandoffPeerFacilityId, ac.HandoffPeerSectorCode);
        TrackPositionIdentity redirectedBy = new(ac.HandoffRedirectedByCallsign, ac.HandoffRedirectedByFacilityId, ac.HandoffRedirectedBySectorCode);
        if ((viewer.Acting is { } acting) && (TrackCoordinationView.IsHandoffToActing(peer, redirectedBy, acting)))
        {
            return true;
        }

        (string? sectorId, string? facilityId) = EramStatusLine.ViewerSector(viewer);
        return (sectorId is not null)
            && (string.Equals(ac.HandoffPeerFacilityId, facilityId, StringComparison.Ordinal))
            && (string.Equals(ac.HandoffPeerSectorCode, "C" + sectorId, StringComparison.Ordinal));
    }

    // A point-out not R-side cleared, from or to the viewer's ERAM sector.
    private static bool HasLivePointoutWithViewer(AircraftModel ac, ScopeViewer viewer)
    {
        (string? sectorId, string? facilityId) = EramStatusLine.ViewerSector(viewer);
        return (sectorId is not null)
            && (facilityId is not null)
            && ac.EramPointouts.Any(p => (!p.RSideCleared) && (p.From.Is(facilityId, sectorId) || p.To.Is(facilityId, sectorId)));
    }

    /// <summary>
    /// Whether the target symbol shows, as CRC's <c>ViewRadarTargets</c>: a full data block or a conflict keeps it, a RADAR
    /// FILTER re-admit (<see cref="ReAdmitsTarget"/>) brings it back, else its altitude inside <paramref name="limits"/>; a
    /// target with no altitude (no Mode C) is hidden unless one of the others keeps it.
    /// </summary>
    internal static bool ShowsTarget(EramFilterSubject subject, EramAltitudeLimits limits, EramRadarFilters filters) =>
        (subject.HasFdb) || (subject.InConflict) || (ReAdmitsTarget(subject, filters)) || (Inside(subject.Altitude, limits));

    /// <summary>
    /// Whether the target's history shows, as CRC's <c>ViewRadarTargetHistories</c>: as the target, but a conflict does not
    /// keep it.
    /// </summary>
    internal static bool ShowsHistory(EramFilterSubject subject, EramAltitudeLimits limits, EramRadarFilters filters) =>
        (subject.HasFdb) || (ReAdmitsTarget(subject, filters)) || (Inside(subject.Altitude, limits));

    /// <summary>
    /// Whether the limited data block shows, as CRC's <c>BaseLdbRenderObject</c>: ALL LDBS, PR LDB or UNP LDB for a track whose
    /// code the QB list holds (by its pairing), no altitude, or its altitude inside <paramref name="limits"/>.
    /// </summary>
    internal static bool ShowsLdb(EramFilterSubject subject, EramAltitudeLimits limits, EramRadarFilters filters) =>
        (filters.HasFlag(EramRadarFilters.AllLdbs))
        || (ReAdmitsSelectedLdb(subject, filters))
        || (subject.Altitude is not { } a)
        || (limits.Contains(a));

    // ALL PRIM re-admits a primary target, SELECT BEACON one whose code the QB list holds.
    private static bool ReAdmitsTarget(EramFilterSubject subject, EramRadarFilters filters) =>
        ((filters.HasFlag(EramRadarFilters.AllPrimary)) && (subject.IsPrimary))
        || ((filters.HasFlag(EramRadarFilters.SelectBeacon)) && (subject.BeaconSelected));

    // PR LDB re-admits a listed paired track's LDB, UNP LDB a listed unpaired one's.
    private static bool ReAdmitsSelectedLdb(EramFilterSubject subject, EramRadarFilters filters) =>
        (subject.BeaconSelected) && (filters.HasFlag(subject.IsPaired ? EramRadarFilters.PairedLdbs : EramRadarFilters.UnpairedLdbs));

    private static bool Inside(int? altitude, EramAltitudeLimits limits) => (altitude is { } a) && (limits.Contains(a));
}

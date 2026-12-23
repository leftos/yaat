using Yaat.Client.Models;
using Yaat.Sim;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// What the ERAM altitude limit filter reads of one track: its Mode C altitude in hundreds of feet (null with no Mode C, in
/// standby or coasting), whether it has a full data block, and whether it is in a conflict.
/// </summary>
internal readonly record struct EramFilterSubject(int? Altitude, bool HasFdb, bool InConflict);

/// <summary>What ERAM's altitude limits hide of one track: its target, its history, its limited data block.</summary>
internal readonly record struct EramAltitudeVerdict(bool TargetHidden, bool HistoryHidden, bool LdbHidden);

/// <summary>
/// CRC's ERAM altitude limit filter (<c>ViewRadarTargets</c>, <c>ViewRadarTargetHistories</c>, <c>BaseLdbRenderObject</c>):
/// which of a track's target, history and limited data block the Radar draws under its target and LDB altitude limits. A
/// full data block is never filtered. Each rule is an OR of the clauses that keep the item; RADAR FILTER's re-admits join
/// as further clauses.
/// </summary>
internal static class EramAltitudeFilter
{
    /// <summary>
    /// What the limits hide of <paramref name="subject"/>: its target and history under <paramref name="targets"/> when it
    /// draws the ERAM symbol (<paramref name="eramSymbol"/>), a hidden target taking its history with it, and its LDB under
    /// <paramref name="ldbs"/> when it draws an ERAM block (<paramref name="eramBlock"/>) that is not a full data block.
    /// </summary>
    internal static EramAltitudeVerdict Verdict(
        EramFilterSubject subject,
        bool eramSymbol,
        bool eramBlock,
        EramAltitudeLimits targets,
        EramAltitudeLimits ldbs
    )
    {
        bool targetHidden = (eramSymbol) && (!ShowsTarget(subject, targets));
        bool historyHidden = (targetHidden) || ((eramSymbol) && (!ShowsHistory(subject, targets)));
        bool ldbHidden = (eramBlock) && (!subject.HasFdb) && (!ShowsLdb(subject, ldbs));
        return new EramAltitudeVerdict(targetHidden, historyHidden, ldbHidden);
    }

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
    /// Whether the target symbol shows: a full data block or a conflict keeps it, else its altitude inside
    /// <paramref name="limits"/>. A target with no altitude stays shown (CRC hides it until RADAR FILTER re-admits it).
    /// </summary>
    internal static bool ShowsTarget(EramFilterSubject subject, EramAltitudeLimits limits) =>
        (subject.HasFdb) || (subject.InConflict) || (InsideOrUnknown(subject.Altitude, limits));

    /// <summary>
    /// Whether the target's history shows: a full data block keeps it, a conflict does not, else its altitude inside
    /// <paramref name="limits"/>; with no altitude it stays shown, as the target does.
    /// </summary>
    internal static bool ShowsHistory(EramFilterSubject subject, EramAltitudeLimits limits) =>
        (subject.HasFdb) || (InsideOrUnknown(subject.Altitude, limits));

    /// <summary>Whether the limited data block shows: with no altitude, or its altitude inside <paramref name="limits"/>.</summary>
    internal static bool ShowsLdb(EramFilterSubject subject, EramAltitudeLimits limits) => InsideOrUnknown(subject.Altitude, limits);

    private static bool InsideOrUnknown(int? altitude, EramAltitudeLimits limits) => (altitude is not { } a) || (limits.Contains(a));
}

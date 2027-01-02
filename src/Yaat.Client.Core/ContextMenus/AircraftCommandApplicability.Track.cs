using Yaat.Sim;

namespace Yaat.Client.ContextMenus;

/// <summary>Which track-coordination quick commands an aircraft's handoff and pointout state calls for.</summary>
public static partial class AircraftCommandApplicability
{
    /// <summary>
    /// True for a handoff in progress to the position the client acts as (the peer, or the position that redirected it:
    /// <see cref="TrackCoordinationView.IsHandoffToActing"/>); never while that position is unknown. The Scope's handoff
    /// field click uses it to open Accept, and <see cref="ShowsCancelHandoff"/> to leave Cancel out of the quick list.
    /// </summary>
    public static bool IsHandoffToActing(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsHandoffToActing(HandoffPeerOf(ac), RedirectedByOf(ac), acting);

    /// <summary>
    /// True for a handoff in progress from the position the client acts as (it owns the track:
    /// <see cref="TrackCoordinationView.IsHandoffFromActing"/>); never while that position is unknown. The Scope's handoff
    /// field click alone uses it to open Cancel; the quick list uses <see cref="ShowsCancelHandoff"/>.
    /// </summary>
    public static bool IsHandoffFromActing(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsHandoffFromActing(OwnerOf(ac), HandoffPeerOf(ac), acting);

    /// <summary>
    /// Cancel handoff shows in the quick list for a pending handoff to any position but the one the client acts as, which
    /// Accept serves; never while that position is unknown. The command goes in the track owner's name.
    /// </summary>
    public static bool ShowsCancelHandoff(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is not null) && HasHandoffInProgress(ac) && (!IsHandoffToActing(ac, context));

    /// <summary>
    /// Hand off to the student shows in the quick list for a track another position than the student's owns, with no handoff
    /// pending, in a room with a student position; never for a live-traffic shadow.
    /// </summary>
    public static bool ShowsHandoffToStudent(IMenuAircraft? ac, MenuContext context) =>
        (ac is { IsLiveTraffic: false })
        && (context.Session.Student is { } student)
        && IsOwned(ac)
        && (!HasHandoffInProgress(ac))
        && (!TrackCoordinationView.MatchesActing(ac.Owner, ac.OwnerFacilityId, ac.OwnerSectorCode, student.Position));

    /// <summary>
    /// Acknowledge pointout shows in the quick list for a pointout pending to the position the client acts as
    /// (<see cref="TrackCoordinationView.IsPointoutToActing"/>); never while that position is unknown.
    /// </summary>
    public static bool ShowsAcknowledgePointout(IMenuAircraft? ac, MenuContext context) =>
        (ac is not null) && (context.Acting is { } acting) && TrackCoordinationView.IsPointoutToActing(ac.PointoutRecipientCode, acting);

    private static TrackPositionIdentity OwnerOf(IMenuAircraft ac) => new(ac.Owner, ac.OwnerFacilityId, ac.OwnerSectorCode);

    private static TrackPositionIdentity HandoffPeerOf(IMenuAircraft ac) => new(ac.HandoffPeer, ac.HandoffPeerFacilityId, ac.HandoffPeerSectorCode);

    private static TrackPositionIdentity RedirectedByOf(IMenuAircraft ac) =>
        new(ac.HandoffRedirectedByCallsign, ac.HandoffRedirectedByFacilityId, ac.HandoffRedirectedBySectorCode);
}

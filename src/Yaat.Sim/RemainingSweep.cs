using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

/// <summary>
/// What is left of an aircraft's swept path for one <see cref="GroundConflictDetector"/> pass, built by the detector's adapters
/// (<c>GroundConflictDetector.Sweeps.cs</c>) only where it reads that path, sampled as its source samples it.
/// Each sweep reuses its source's lists, apart from a tow's thinned poses and a resting sweep's one-pose list, which the adapter builds.
/// </summary>
/// <param name="Path">
/// The poses along the path from the live pose, each with how far along it sits, feet: a taxier's path ahead (a FOLLOWG
/// follower's driven route, a runway crosser's path ahead), a tug move's remaining run (a tow's too) or a mover's straight line
/// along its heading; empty for a resting pose, for a push waiting on its stand and for a turn off a stand.
/// </param>
/// <param name="Poses">
/// The poses the aircraft is judged at one by one: a tow's live pose, its remaining path thinned and its end pose, the one pose
/// of an aircraft at rest, or the poses of the turn a taxi waiting on its stand starts with; empty otherwise.
/// </param>
/// <param name="Traces">The tug moves a push waiting on its stand has left, as simulated from its live pose; empty otherwise.</param>
/// <param name="TowedNoseFirst">
/// Whether a tug leads the aircraft's nose along <paramref name="Path"/> and <paramref name="Poses"/> (a pull); each trace's move
/// says it for <paramref name="Traces"/>.
/// </param>
/// <param name="RemainingFt">
/// The length of path left, feet: the last sample's distance along; 0 for a resting pose, traces or a turn off a stand.
/// </param>
/// <param name="Kind">Which adapter built the sweep, so which source its path was read from.</param>
/// <param name="Started">
/// Whether the aircraft has moved since its current clearance, read from the state its adapter already has (a tug move's
/// progress); false where the adapter has no such state (a taxier, a resting pose).
/// </param>
/// <param name="Frozen">Whether a controller hold is in force on the aircraft (<see cref="AircraftGroundOps.IsImmobile"/>).</param>
internal readonly record struct RemainingSweep(
    IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path,
    IReadOnlyList<PushbackPose> Poses,
    IReadOnlyList<TugMoveTrace> Traces,
    bool TowedNoseFirst,
    double RemainingFt,
    SweepKind Kind,
    bool Started,
    bool Frozen
);

/// <summary>Which adapter built a <see cref="RemainingSweep"/>, one member per adapter of <c>GroundConflictDetector.Sweeps.cs</c>.</summary>
internal enum SweepKind
{
    /// <summary>
    /// A route's path ahead: a taxier's (<c>TaxierAheadSweep</c>), a FOLLOWG follower's driven route (<c>FollowerRouteSweep</c>) or
    /// a runway crosser's path ahead (<c>CrossingPathSweep</c>).
    /// </summary>
    Taxi,

    /// <summary>A taxier turning about (<c>TaxierTurnAboutSweep</c>).</summary>
    TurnAbout,

    /// <summary>A running tug move's remaining run (<c>TugMoveRemainingSweep</c>).</summary>
    TugMove,

    /// <summary>A tow a taxier is judged against, under way (<c>TowSweep</c>).</summary>
    Tow,

    /// <summary>An aircraft at rest, its one pose (<c>RestingSweep</c>).</summary>
    Rest,

    /// <summary>
    /// A tug move judged by its simulated traces: a push waiting on its stand, or the tow a push waits for, which may have
    /// started (<c>PushStandWaitSweep</c>).
    /// </summary>
    PendingTugMove,

    /// <summary>The turn a taxi waiting on its stand starts with, its poses (<c>StandTurnSweep</c>).</summary>
    StandTurn,

    /// <summary>
    /// A mover with no route to read, a routeless taxier or a moving live-traffic shadow: a straight line along its heading for
    /// the look-ahead a routed taxier's sweep reaches (<c>ExtrapolatedSweep</c>).
    /// </summary>
    Extrapolated,
}

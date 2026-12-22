using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

/// <summary>
/// What is left of an aircraft's swept path for one <see cref="GroundConflictDetector"/> pass, built by the detector's adapters
/// (<c>GroundConflictDetector.Sweeps.cs</c>) only where it reads that path, sampled as its source samples it.
/// Each sweep reuses its source's lists, apart from a tow's thinned poses and a resting sweep's one-pose list, which the adapter builds.
/// </summary>
/// <param name="Path">
/// The poses along the path from the live pose, each with how far along it sits, feet: a taxier's path ahead or a tug move's
/// remaining run (a tow's too); empty for a resting pose and for a push waiting on its stand.
/// </param>
/// <param name="Poses">
/// The poses the aircraft is judged at one by one: a tow's live pose, its remaining path thinned and its end pose, or the one pose
/// of an aircraft at rest; empty otherwise.
/// </param>
/// <param name="Traces">The tug moves a push waiting on its stand has left, as simulated from its live pose; empty otherwise.</param>
/// <param name="TowedNoseFirst">
/// Whether a tug leads the aircraft's nose along <paramref name="Path"/> and <paramref name="Poses"/> (a pull); each trace's move
/// says it for <paramref name="Traces"/>.
/// </param>
/// <param name="RemainingFt">The length of path left, feet: the last sample's distance along; 0 for a resting pose or traces.</param>
internal readonly record struct RemainingSweep(
    IReadOnlyList<(PushbackPose Pose, double AlongFt)> Path,
    IReadOnlyList<PushbackPose> Poses,
    IReadOnlyList<TugMoveTrace> Traces,
    bool TowedNoseFirst,
    double RemainingFt
);

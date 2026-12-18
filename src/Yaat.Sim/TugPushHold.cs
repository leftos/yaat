using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// The hold a push is in, at rest at a stop, for an aircraft that finished its own push alongside: who it holds for, whether
/// the RPO has had the line, and the last taxi-out judgement. Lives on <see cref="AircraftGroundOps.TowPushHold"/>; not
/// snapshotted.
/// </summary>
/// <param name="blocker">The callsign of the aircraft the push holds for.</param>
/// <param name="move">The tug move the hold is on; a new tow, even at the same pose, starts a hold of its own.</param>
internal sealed class TugPushHold(string blocker, PushbackPhase? move)
{
    /// <summary>The callsign of the aircraft the push holds for.</summary>
    internal string Blocker { get; } = blocker;

    /// <summary>The tug move the hold is on, whose remaining path and taxi out its judgements are for.</summary>
    internal PushbackPhase? Move { get; } = move;

    /// <summary>Whether the RPO has had the holding line for this hold.</summary>
    internal bool Announced { get; set; }

    /// <summary>How far the tow had left along its path at the pose it was last measured at, or null before the first.</summary>
    internal (PushbackPose At, double Ft)? Remaining { get; set; }

    /// <summary>The last taxi-out judgement from the rest pose, or null before the first.</summary>
    internal TugTaxiOutJudgement? TaxiOut { get; set; }
}

/// <summary>A taxi-out judgement from a rest pose: the pose and neighbours it was judged with, and what blocked it, if anything.</summary>
/// <param name="At">The pose judged.</param>
/// <param name="Neighbours">The neighbours it was judged against.</param>
/// <param name="Blocker">The aircraft at its stand that blocks the taxi out, or null when it is clear.</param>
internal sealed record TugTaxiOutJudgement(PushbackPose At, IReadOnlyList<TugParkedNeighbour> Neighbours, TugParkedNeighbour? Blocker);

using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// Where a taxier may be made to wait for a tow. It is held only where the tow can finish its whole remaining run past it;
/// where there is no such place it goes and the tow waits, so a pair in which one can go never has both stopped. The taxier's
/// own hold (<see cref="HoldShortOfTow"/>) and the tow's judgement of the shared zone (<see cref="SweptHolder"/>) both ask
/// <see cref="StandClearOfTow"/>, so the two never disagree on who waits.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// Each tow's sweep as a taxier's hold judges it (<see cref="WholeTowSweep"/>; null for no tow) for the pass in flight, built
    /// once and shared by every taxier: a tow does not move during a pass. Opened and dropped with
    /// <see cref="_tugRunContinuations"/>; outside a pass each call builds afresh.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, RemainingSweep?>? _wholeTowSweeps;

    /// <summary>
    /// <see cref="TowSweep"/> with the tow judged at every pose of its remaining path (where it stands, then each pose
    /// <see cref="PushbackPhase.RemainingPath"/> samples), not only those the sweep thins it to: a taxier's hold must keep the
    /// floor from the tow's outline between those poses too. A tow at rest keeps its one pose.
    /// </summary>
    private static RemainingSweep? WholeTowSweep(AircraftState tow)
    {
        if (_wholeTowSweeps is not { } cache)
        {
            return BuildWholeTowSweep(tow);
        }

        if (!cache.TryGetValue(tow, out RemainingSweep? sweep))
        {
            sweep = BuildWholeTowSweep(tow);
            cache[tow] = sweep;
        }

        return sweep;
    }

    /// <summary>Builds <see cref="WholeTowSweep"/>.</summary>
    private static RemainingSweep? BuildWholeTowSweep(AircraftState tow)
    {
        RemainingSweep? sweep = TowSweep(tow);
        return (sweep is { Path.Count: > 0 } run)
            ? run with
            {
                Poses = [new PushbackPose(tow.Position, tow.TrueHeading.Degrees), .. run.Path.Select(sample => sample.Pose)],
            }
            : sweep;
    }

    /// <summary>
    /// The room over the pair's floor a place to wait must leave the tow's run before a hold is given there, feet. The run is
    /// simulated again as the tow moves and its poses shift by inches, so a place clear by less could come inside the floor
    /// while the taxier stands there, and then neither could go. A taxier already held is judged by the floor alone.
    /// </summary>
    internal const double NewHoldMarginFt = 2.0;

    /// <summary>
    /// The index of the sample of <paramref name="path"/> at which <paramref name="taxier"/> holds for <paramref name="tow"/>, no
    /// further than <paramref name="furthest"/>: the last one that leaves the tow's run clear with room to spare
    /// (<see cref="NewHoldMarginFt"/>), or, once held for this tow, clear of the floor alone, where it stands when it is at rest;
    /// while the taxier can still stop there (<see cref="CannotStopBeforeZone"/>). With no such sample it is not held (null) when it
    /// can go on past the waiting tow (<see cref="CanGoPastWaitingTow"/>); when it cannot, it holds at the furthest, as neither can go.
    /// </summary>
    private static int? HoldSampleFor(
        AircraftState taxier,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        int furthest,
        AircraftState tow,
        RemainingSweep towSweep
    )
    {
        if (towSweep.Path.Count == 0)
        {
            return furthest;
        }

        var run = new PathCrossSide(towSweep, GroundOutlineSize.Of(AircraftFootprint.FromType(tow.AircraftType), towSweep.TowedNoseFirst));
        int? stand = StandClearOfTow(taxier, path, furthest, run, NewHoldMarginFt);
        if ((stand is null) && taxier.Ground.TaxierHeldFor.Contains(tow.Callsign))
        {
            stand = StandClearOfTow(taxier, path, (taxier.GroundSpeed <= TaxierRollingKts) ? 0 : furthest, run, marginFt: 0.0);
        }

        if ((stand is { } clear) && !CannotStopBeforeZone(taxier, path[clear].AlongFt))
        {
            return clear;
        }

        return CanGoPastWaitingTow(taxier, path, tow, towSweep) ? null : (stand ?? furthest);
    }

    /// <summary>
    /// The index of the last sample of <paramref name="path"/>, no further than <paramref name="furthest"/>, where the mover standing
    /// there leaves the tow's whole remaining run clear: at every sample of <paramref name="run"/> the tow's outline, its tug
    /// included, keeps the pair's floor and <paramref name="marginFt"/> from it, measured as the tow measures a mover's path
    /// (<see cref="GroundOutlineSweep.PathCrossPath"/>). Null when there is none.
    /// </summary>
    private static int? StandClearOfTow(
        AircraftState mover,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        int furthest,
        PathCrossSide run,
        double marginFt
    )
    {
        var moverSize = GroundOutlineSize.Of(AircraftFootprint.FromType(mover.AircraftType), towedNoseFirst: false);
        for (int index = furthest; index >= 0; index--)
        {
            if (GroundOutlineSweep.RunKeepsClearOf(run, path[index].Pose, moverSize, marginFt))
            {
                return index;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="taxier"/> can go on past <paramref name="tow"/> while the tow waits: the tow has some of its run
    /// left, and the taxier's path ahead keeps the pair's floor from the tow where it is now. A taxier whose path meets the tow
    /// itself cannot go, whoever waits.
    /// </summary>
    private static bool CanGoPastWaitingTow(
        AircraftState taxier,
        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path,
        AircraftState tow,
        RemainingSweep towSweep
    )
    {
        if (towSweep.Path.Count == 0)
        {
            return false;
        }

        RemainingSweep here = RestingSweep(new PushbackPose(tow.Position, tow.TrueHeading.Degrees)) with { TowedNoseFirst = towSweep.TowedNoseFirst };
        return FirstTaxierFoul(taxier, path, tow, here, PathCrossFloor.PairBuffer) is null;
    }

    /// <summary>The index of the first sample of <paramref name="path"/> at least <paramref name="alongFt"/> along it, or its last.</summary>
    private static int SampleAt(IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, double alongFt)
    {
        int index = 0;
        while ((index + 1 < path.Count) && (path[index].AlongFt < alongFt))
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// The holder of a swept pair (<see cref="SweptHolder"/>) and where a holding mover stops, feet along its path: its last clear
    /// sample before the zone, or the nearest one before it that leaves the tow's whole run clear
    /// (<see cref="StandClearOfTow"/>), with <see cref="NewHoldMarginFt"/> to spare unless the pair held it last pass. A mover with no
    /// such place goes and the tow holds, unless the tow is in the zone already
    /// or cannot stop before it.
    /// </summary>
    private static (AircraftState Holder, string Reason, double MoverStopFt) SweptHolderAndStop(
        SweptTugPair pair,
        RemainingSweep tugSweep,
        PathCrossZone shared
    )
    {
        (AircraftState holder, string reason) = SweptHolder(pair, shared);
        bool towMustGo = (shared.EntryAFt <= 0.0) || (reason == CannotStopBeforeZoneReason);
        if (ReferenceEquals(holder, pair.Tug) || towMustGo)
        {
            return (holder, reason, shared.LastClearBFt);
        }

        IReadOnlyList<(PushbackPose Pose, double AlongFt)> path = pair.MoverSweep.Path;
        int furthest = SampleAt(path, shared.LastClearBFt);
        var run = new PathCrossSide(
            tugSweep,
            GroundOutlineSize.Of(AircraftFootprint.FromType(pair.Tug.AircraftType), towedNoseFirst: tugSweep.TowedNoseFirst)
        );
        bool isHeld = (_heldBySweptPairLastPass?.Contains(pair.Mover) == true) || pair.Mover.Ground.TaxierHeldFor.Contains(pair.Tug.Callsign);
        int? clear =
            StandClearOfTow(pair.Mover, path, furthest, run, NewHoldMarginFt)
            ?? (isHeld ? StandClearOfTow(pair.Mover, path, furthest, run, marginFt: 0.0) : null);
        return (clear is { } stand) ? (holder, reason, path[stand].AlongFt) : (pair.Tug, NoStandClearOfTowReason, shared.LastClearBFt);
    }

    /// <summary>
    /// Whether the pair's tow stands still partway through its move. It then waits until the two paths no longer meet: a new stop
    /// curve each pass toward a zone that moves on with the mover would have it creep along beside the mover, and the paths would
    /// never part. A move that has not begun is not one that waits.
    /// </summary>
    private static bool StoppedPartway(SweptTugPair pair) => pair.TugMove.HasMoved && (pair.Tug.GroundSpeed <= TugReleasePhase.AtRestKts);

    /// <summary>The reason a tow holds for a mover that has nowhere to wait clear of the tow's run.</summary>
    private const string NoStandClearOfTowReason = "the other cannot wait clear of the tow";
}

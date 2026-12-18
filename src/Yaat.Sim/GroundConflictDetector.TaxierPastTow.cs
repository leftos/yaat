using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim;

/// <summary>
/// A taxiing aircraft yields to a tug move: a pull or a push under way or stopped partway, judged along its remaining path to
/// its end (end pose included), and an aircraft resting where its tow ended. When the taxier's outline, swept along its path
/// ahead, would come within the pair's wingtip floor of any of those poses, it holds at the last clear point before it moves
/// into its turn, and the tug's own stop or yield against it lifts, so the tow finishes first and the wait runs one way only.
/// Against a tow already resting at its spot the taxier holds and tells the controller once.
/// </summary>
public static partial class GroundConflictDetector
{
    /// <summary>How far apart the taxier's path is sampled, feet.</summary>
    private const double TaxierSweepStepFt = 5.0;

    /// <summary>How far ahead along its route the taxier's path is swept, feet.</summary>
    private const double TaxierSweepLookAheadFt = 800.0;

    /// <summary>How far apart a turn (an arc, or a pivot where the route leaves the taxier's heading) is sampled, degrees.</summary>
    private const double TaxierTurnSampleDeg = 5.0;

    /// <summary>A heading change past this, degrees, along the taxier's path is the start of its turn.</summary>
    private const double TaxierTurnStartDeg = 2.0;

    /// <summary>How far apart the tow's remaining path is sampled, feet; its end pose is always included.</summary>
    private const double TowPoseStepFt = 10.0;

    /// <summary>A taxier faster than this, knots, is rolling: one rolling inside its turn is never braked by this rule.</summary>
    internal const double TaxierRollingKts = 0.5;

    /// <summary>
    /// How long a taxier must have been held for a tug move before the controller is told once that it cannot pass the tow, seconds.
    /// A judgement call (aviation re-check: a real crew calls within a minute or so; no published figure).
    /// </summary>
    private const double TowHoldNoticeSeconds = 60.0;

    /// <summary>A margin over both reaches for the widest pair's floor, feet, in the pair's reach test.</summary>
    private const double TaxierReachMarginFt = 50.0;

    /// <summary>How many points along the current fillet are tried for the one nearest the aircraft.</summary>
    private const int FilletNearestSteps = 40;

    /// <summary>
    /// The hold each taxier takes for each tug move in the <see cref="ApplySpeedLimits"/> pass in flight (null: none), keyed by
    /// (taxier, tow), so the reverse check of the same pair reuses it. Thread-static, opened by the pass and dropped when it
    /// ends, like <see cref="_tugRunContinuations"/>.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<(AircraftState Taxier, AircraftState Tow), TaxierHold?>? _taxierHolds;

    /// <summary>The (taxier, tow) holds the pass in flight applied, which keep the taxier's warning for that tow.</summary>
    [ThreadStatic]
    private static HashSet<(AircraftState Taxier, AircraftState Tow)>? _taxierHoldsApplied;

    /// <summary>The taxiers the pass in flight bound at a stop for a tow (<see cref="AircraftGroundOps.TowHoldStopped"/>).</summary>
    [ThreadStatic]
    private static HashSet<AircraftState>? _taxierStopped;

    /// <summary>
    /// What the taxier-past-tow rule decided for a pair: the mover's limit (null when it lifts the mover's stop), or no
    /// verdict at all (null from <see cref="JudgeTaxierPastTow"/>) when the rule does not apply and the usual closing check does.
    /// </summary>
    private readonly record struct TaxierPastTowVerdict((double Limit, string Reason, double? RoomFt, StopClosure Closure)? Limit);

    /// <summary>
    /// A taxier's hold for a tow, and whether it lifts the tow's own stop against the taxier: only a hold whose stop point is
    /// clear of the tow's path does; a taxier kept held inside the floor leaves the tow its normal limits against it.
    /// </summary>
    private readonly record struct TaxierHold((double Limit, string Reason, double? RoomFt, StopClosure Closure) Limit, bool LiftsTow);

    /// <summary>The tow's poses the taxier is judged against, whether a tug leads its nose there, and the length of path left, feet.</summary>
    private readonly record struct TowPoses(IReadOnlyList<PushbackPose> Poses, bool TowedNoseFirst, double RemainingFt);

    /// <summary>Opens the pass's taxier-past-tow state.</summary>
    private static void OpenTaxierPastTowPass()
    {
        _taxierHolds = [];
        _taxierHoldsApplied = [];
        _taxierStopped = [];
    }

    /// <summary>
    /// Closes the pass's taxier-past-tow state: each aircraft carries the tows it held for this pass to the next
    /// (<see cref="AircraftGroundOps.TaxierHeldFor"/>), resetting the hold timer when that set is cleared or names a different
    /// tow; <see cref="AircraftGroundOps.TowHoldStopped"/> records whether a tow hold bound it at a stop this pass; and a
    /// taxier's warning of a tow stays in its latch while that tow's own tow is still under way (<see cref="PruneTowHeldWarnings"/>).
    /// </summary>
    private static void CloseTaxierPastTowPass(List<AircraftState> aircraft)
    {
        HashSet<(AircraftState Taxier, AircraftState Tow)> applied = _taxierHoldsApplied ?? [];
        HashSet<AircraftState> stopped = _taxierStopped ?? [];
        foreach (AircraftState ac in aircraft)
        {
            CarryTaxierHeldFor(ac, applied);
            ac.Ground.TowHoldStopped = stopped.Contains(ac);
            PruneTowHeldWarnings(ac, aircraft);
        }

        _taxierHolds = null;
        _taxierHoldsApplied = null;
        _taxierStopped = null;
    }

    /// <summary>
    /// Carries the tows <paramref name="ac"/> held for this pass to the next (<see cref="AircraftGroundOps.TaxierHeldFor"/>),
    /// resetting its hold timer when that set is cleared or names a different tow.
    /// </summary>
    private static void CarryTaxierHeldFor(AircraftState ac, HashSet<(AircraftState Taxier, AircraftState Tow)> applied)
    {
        List<string> heldFor = [.. applied.Where(p => ReferenceEquals(p.Taxier, ac)).Select(p => p.Tow.Callsign)];
        if ((heldFor.Count == 0) && (ac.Ground.TaxierHeldFor.Count == 0))
        {
            return;
        }

        if (!SameHeldTows(ac.Ground.TaxierHeldFor, heldFor))
        {
            ac.Ground.TowHoldElapsedSeconds = 0;
        }

        ac.Ground.SetTaxierHeldFor(heldFor);
    }

    /// <summary>
    /// Keeps a taxier's warning of a tow in <see cref="AircraftGroundOps.TowHeldWarnings"/> while that tow is still in a
    /// <see cref="PushbackPhase"/>, <see cref="TugReleasePhase"/> or <see cref="HoldingAfterPushbackPhase"/> (its tow is not
    /// over), however the taxier's hold lapsed; prunes it once the tow leaves all three or the taxier leaves
    /// <see cref="TaxiingPhase"/>. A tow's own latch of waiting aircraft (its phase under way) is left to the tow's end.
    /// </summary>
    private static void PruneTowHeldWarnings(AircraftState ac, List<AircraftState> aircraft)
    {
        if ((ac.Ground.TowHeldWarnings.Count == 0) || (ac.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase))
        {
            return;
        }

        if (ac.Phases?.CurrentPhase is not TaxiingPhase)
        {
            ac.Ground.SetTowHeldWarnings([]);
            return;
        }

        List<string> kept = [.. ac.Ground.TowHeldWarnings.Where(c => TowStillUnderWay(aircraft, c))];
        if (kept.Count != ac.Ground.TowHeldWarnings.Count)
        {
            ac.Ground.SetTowHeldWarnings(kept);
        }
    }

    /// <summary>Whether the aircraft named <paramref name="callsign"/> is still in a tug move or resting where its tow ended.</summary>
    private static bool TowStillUnderWay(List<AircraftState> aircraft, string callsign)
    {
        AircraftState? tow = aircraft.FirstOrDefault(a => string.Equals(a.Callsign, callsign, StringComparison.OrdinalIgnoreCase));
        return tow?.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase or HoldingAfterPushbackPhase;
    }

    /// <summary>Whether <paramref name="held"/> names exactly the tows in <paramref name="next"/>, ignoring case.</summary>
    private static bool SameHeldTows(IReadOnlySet<string> held, List<string> next) => (held.Count == next.Count) && next.All(held.Contains);

    /// <summary>
    /// The taxier-past-tow verdict for <paramref name="mover"/> against <paramref name="obstacle"/>: a taxier holding for a tug
    /// move gets its hold (<see cref="TaxierHoldFor"/>), and a tug move whose taxier holds for it gets no limit from that
    /// taxier, so the tug never waits on an aircraft waiting on it. Null when neither applies. Pure: the warning and the yield
    /// label come where the limit is applied (<see cref="NoteTaxierPastTowHold"/>).
    /// </summary>
    private static TaxierPastTowVerdict? JudgeTaxierPastTow(AircraftState mover, AircraftState obstacle, Action<string>? diagnosticLog)
    {
        if (TaxierHoldFor(mover, obstacle, diagnosticLog) is { } hold)
        {
            return new TaxierPastTowVerdict(hold.Limit);
        }

        if (!TaxierHoldsForTow(obstacle, mover))
        {
            return null;
        }

        diagnosticLog?.Invoke($"    [TaxierPastTow] {mover.Callsign}→{obstacle.Callsign}: the taxier holds for this tug move, no limit");
        return new TaxierPastTowVerdict(null);
    }

    /// <summary>
    /// Whether <paramref name="taxier"/> holds for <paramref name="tow"/> this pass at a stop point clear of the tow's path
    /// (<see cref="TaxierHoldFor"/>), the hold that lifts the tow's own stop against it.
    /// </summary>
    private static bool TaxierHoldsForTow(AircraftState taxier, AircraftState tow) =>
        TaxierHoldFor(taxier, tow, diagnosticLog: null) is { LiftsTow: true };

    /// <summary>
    /// Whether <paramref name="taxier"/> is at rest (<see cref="TaxierRollingKts"/> or slower) and held for
    /// <paramref name="tow"/> inside the floor of the tow's path (<see cref="TaxierHoldFor"/> with no lift for the tow): the
    /// tow judges such a taxier by its tug's swept outline, as it does a parked or held aircraft, so the tow stops before its
    /// tug comes inside the floor.
    /// </summary>
    /// <param name="taxier">The taxiing aircraft that may be held for the tow.</param>
    /// <param name="tow">The tug move or push the taxier may be held for.</param>
    /// <returns>True when the taxier is at rest and its hold for the tow leaves the tow's own stop in place.</returns>
    private static bool TaxierHeldInsideTowFloor(AircraftState taxier, AircraftState tow) =>
        (taxier.GroundSpeed <= TaxierRollingKts) && (TaxierHoldFor(taxier, tow, diagnosticLog: null) is { LiftsTow: false });

    /// <summary>
    /// Resolves a pushback pair in which one aircraft is a taxier holding for the other's push (<see cref="TaxierHoldFor"/>):
    /// the taxier takes its hold, and when its stop point is clear of the push's path the push owes it nothing, so the push's
    /// own yield for it never runs (true). False when neither side is such a taxier, or the taxier is kept held inside the
    /// floor, leaving the pair to the pushback rules too.
    /// </summary>
    private static bool TryHoldTaxierForPush(AircraftState a, AircraftState b, double distFt, Action<string>? diagnosticLog)
    {
        foreach ((AircraftState taxier, AircraftState tow) in new[] { (a, b), (b, a) })
        {
            if (TaxierHoldFor(taxier, tow, diagnosticLog) is not { } hold)
            {
                continue;
            }

            string push = hold.LiftsTow ? "the push goes on" : "the push keeps its own yield";
            diagnosticLog?.Invoke($"    [TaxierPastTow] {taxier.Callsign} holds for push {tow.Callsign}; {push}");
            ApplyHolderLimit(taxier, hold.Limit, tow, distFt);
            return hold.LiftsTow;
        }

        return false;
    }

    /// <summary>
    /// The hold of <paramref name="taxier"/> for <paramref name="tow"/>, once per pair per pass (<see cref="_taxierHolds"/>);
    /// see <see cref="ComputeTaxierHold"/>.
    /// </summary>
    private static TaxierHold? TaxierHoldFor(AircraftState taxier, AircraftState tow, Action<string>? diagnosticLog)
    {
        if (_taxierHolds is not { } cache)
        {
            return ComputeTaxierHold(taxier, tow, diagnosticLog);
        }

        if (!cache.TryGetValue((taxier, tow), out TaxierHold? hold))
        {
            hold = ComputeTaxierHold(taxier, tow, diagnosticLog);
            cache[(taxier, tow)] = hold;
        }

        return hold;
    }

    /// <summary>
    /// The hold of <paramref name="taxier"/>, taxiing on a route, for <paramref name="tow"/>, a tug move or an aircraft resting
    /// where its tow ended: null when the taxier's swept outline keeps the floor from every pose of the tow, when it is rolling
    /// inside its turn (never braked mid-turn), or when it already sits inside the floor of a tow it was not holding for (no hold
    /// point clears the tow's path). Otherwise a limit that stops it at the last clear sample, or before its turn when that comes
    /// first; a taxier at rest already holding for this tow stays held while its own pose still fouls it.
    /// </summary>
    private static TaxierHold? ComputeTaxierHold(AircraftState taxier, AircraftState tow, Action<string>? diagnosticLog)
    {
        if ((TaxierRouteOf(taxier) is not { } taxi) || (TowPosesOf(tow) is not { } towPoses) || IsOutOfTaxierReach(taxier, tow, towPoses))
        {
            return null;
        }

        List<(PushbackPose Pose, double AlongFt)> path = TaxierPathAhead(taxier, taxi.Phase, taxi.Route);
        if (FirstTaxierFoul(taxier, path, tow, towPoses) is not { } foulIndex)
        {
            return null;
        }

        double turnFt = TurnStartAlongFt(taxier, path);
        if (foulIndex == 0)
        {
            return KeepsHoldingInsideFloor(taxier, tow) ? new TaxierHold((0.0, "outline stop", 0.0, StopClosure.None), LiftsTow: false) : null;
        }

        if ((turnFt <= 0.0) && (taxier.GroundSpeed > TaxierRollingKts))
        {
            LogTaxierPastTow(taxier, tow, foulIndex, turnFt, "no hold: rolling in its turn");
            return null;
        }

        double holdFt = Math.Min(path[foulIndex - 1].AlongFt, turnFt);
        double limitKts = StopCurveKts(taxier.GroundSpeed, StopClosure.None, TaxierDecelRate(taxier), holdFt);
        diagnosticLog?.Invoke(
            $"    [TaxierPastTow] {taxier.Callsign}→{tow.Callsign}: path fouls {path[foulIndex].AlongFt:F1}ft along, turn at {turnFt:F1}ft, "
                + $"hold {holdFt:F1}ft ahead → limit={limitKts:F2}kt"
        );
        LogTaxierPastTow(taxier, tow, foulIndex, turnFt, $"holds {holdFt:F1} ft ahead at {limitKts:F2} kt");
        return new TaxierHold((limitKts, "outline stop", holdFt, StopClosure.None), LiftsTow: true);
    }

    /// <summary>
    /// Whether <paramref name="taxier"/>, held by the closing check for <paramref name="parked"/>, an aircraft parked or held at
    /// rest, turns about past it clear of its floor (YAAT-3898): its nose closes on the parked aircraft but its route leads away
    /// (<see cref="IsTurnAboutPastParked"/>), and its outline swept along its path ahead keeps the pair's floor from the parked
    /// aircraft's pose. Only ever releases: a turn about that fouls the floor anywhere keeps the closing check's hold.
    /// </summary>
    private static bool TaxierTurnAboutClearsParked(AircraftState taxier, AircraftState parked, Action<string>? diagnosticLog)
    {
        if ((TaxierRouteOf(taxier) is not { } taxi) || !IsTurnAboutPastParked(taxier, parked))
        {
            return false;
        }

        List<(PushbackPose Pose, double AlongFt)> path = TaxierTurnAboutPathAhead(taxier, taxi.Phase, taxi.Route);
        var parkedPose = new TowPoses([new PushbackPose(parked.Position, parked.TrueHeading.Degrees)], TowedNoseFirst: false, 0.0);
        if (FirstTaxierFoul(taxier, path, parked, parkedPose) is not null)
        {
            diagnosticLog?.Invoke($"    [TurnAbout] {taxier.Callsign}→{parked.Callsign}: its turn fouls, keeping the closing hold");
            return false;
        }

        diagnosticLog?.Invoke($"    [TurnAbout] {taxier.Callsign}→{parked.Callsign}: its turn about keeps the floor, no limit");
        return true;
    }

    /// <summary>
    /// Whether <paramref name="taxier"/> turns about past <paramref name="parked"/>: the obstacle is parked or held at rest and no
    /// tow the taxier-past-tow rule judges (<see cref="TowPosesOf"/>), and it lies under 90° off the taxier's heading but 90° or
    /// more off the direction its route leads (<see cref="ClosingDirectionDeg"/>).
    /// </summary>
    private static bool IsTurnAboutPastParked(AircraftState taxier, AircraftState parked)
    {
        if (!IsParkedOrHeld(parked) || (TowPosesOf(parked) is not null) || (ClosingDirectionDeg(taxier) is not { } routeDeg))
        {
            return false;
        }

        double bearingDeg = GeoMath.BearingTo(taxier.Position, parked.Position);
        return (HeadingDifference(taxier.TrueHeading.Degrees, bearingDeg) < 90.0) && (HeadingDifference(routeDeg, bearingDeg) >= 90.0);
    }

    /// <summary>
    /// The taxier's phase and route when it is a taxier for this rule: taxiing on a route not yet complete, and not still
    /// waiting on its stand (a parked aircraft to everyone else, the tow included).
    /// </summary>
    private static (TaxiingPhase Phase, TaxiRoute Route)? TaxierRouteOf(AircraftState taxier)
    {
        if ((taxier.Phases?.CurrentPhase is not TaxiingPhase phase) || StandPresence.IsParkedOnStandForOthers(taxier))
        {
            return null;
        }

        return FollowingPhase.DrivenRouteOf(taxier) is { IsComplete: false } route ? (phase, route) : null;
    }

    /// <summary>
    /// Whether the pair is too far apart for the taxier's sweep to reach any of the tow's poses: farther than the look-ahead,
    /// the tow's remaining path, both outlines' reach and the floor together.
    /// </summary>
    private static bool IsOutOfTaxierReach(AircraftState taxier, AircraftState tow, TowPoses towPoses)
    {
        double reachFt =
            TaxierSweepLookAheadFt
            + towPoses.RemainingFt
            + GroundOutlineSize.Of(AircraftFootprint.FromType(taxier.AircraftType), towedNoseFirst: false).ReachFt
            + GroundOutlineSize.Of(AircraftFootprint.FromType(tow.AircraftType), towPoses.TowedNoseFirst).ReachFt
            + TaxierReachMarginFt;
        return (GeoMath.DistanceNm(taxier.Position, tow.Position) * FtPerNm) > reachFt;
    }

    /// <summary>A taxier at rest that was holding for <paramref name="tow"/> last pass stays held while its own pose fouls it.</summary>
    private static bool KeepsHoldingInsideFloor(AircraftState taxier, AircraftState tow)
    {
        bool keeps = (taxier.GroundSpeed <= TaxierRollingKts) && taxier.Ground.TaxierHeldFor.Contains(tow.Callsign);
        LogTaxierPastTow(taxier, tow, 0, 0.0, keeps ? "stays held: its pose fouls the tow it holds for" : "no hold: already inside the floor");
        return keeps;
    }

    /// <summary>The taxier's braking rate on the ground, knots per second.</summary>
    private static double TaxierDecelRate(AircraftState taxier) =>
        taxier.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(taxier.AircraftType));

    /// <summary>
    /// The poses of <paramref name="tow"/> a taxier is judged against: where it stands and the rest of its path to its end,
    /// end pose included, while its tug move is active (a pull or a push, moving or stopped partway); where it rests once a
    /// completed tow has left it at rest; null for any other aircraft, a push still waiting on its stand included.
    /// </summary>
    private static TowPoses? TowPosesOf(AircraftState tow)
    {
        // A push still waiting on its stand is a parked aircraft to everyone else, judged as one.
        if (StandPresence.IsParkedOnStandForOthers(tow))
        {
            return null;
        }

        var here = new PushbackPose(tow.Position, tow.TrueHeading.Degrees);
        if (tow.Phases?.CurrentPhase is PushbackPhase { Status: PhaseStatus.Active } tugMove)
        {
            IReadOnlyList<(PushbackPose Pose, double AlongFt)> remaining = tugMove.RemainingPath(tow, TugRunContinuation(tow));
            List<PushbackPose> poses = [here];
            double nextFt = TowPoseStepFt;
            foreach ((PushbackPose pose, double alongFt) in remaining)
            {
                if (alongFt >= nextFt)
                {
                    poses.Add(pose);
                    nextFt = alongFt + TowPoseStepFt;
                }
            }

            if (remaining.Count > 0)
            {
                poses.Add(remaining[^1].Pose);
            }

            double remainingFt = remaining.Count > 0 ? remaining[^1].AlongFt : 0.0;
            return new TowPoses(poses, tugMove.Kind == PushbackLegKind.Pull, remainingFt);
        }

        return ((tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) && IsAtRest(tow)) ? new TowPoses([here], TowedNoseFirst: false, 0.0) : null;
    }

    /// <summary>
    /// The index of the first sample of <paramref name="path"/> where the taxier's outline comes within the pair's floor
    /// (<see cref="GroundOutlineSweep.FloorFt"/> at the full buffer, not anchored to where the taxier stands) of any of the
    /// tow's poses; null when the whole path keeps it.
    /// </summary>
    private static int? FirstTaxierFoul(AircraftState taxier, List<(PushbackPose Pose, double AlongFt)> path, AircraftState tow, TowPoses towPoses)
    {
        var taxierFootprint = AircraftFootprint.FromType(taxier.AircraftType);
        var towFootprint = AircraftFootprint.FromType(tow.AircraftType);
        var taxierSize = GroundOutlineSize.Of(taxierFootprint, towedNoseFirst: false);
        var towSize = GroundOutlineSize.Of(towFootprint, towPoses.TowedNoseFirst);
        double bufferFt = GroundOutlineSweep.PairWingtipBufferFt(taxierSize.DesignGroup, towSize.DesignGroup);
        double floorFt = GroundOutlineSweep.FloorFt(double.MaxValue, bufferFt);
        double reachFt = taxierSize.ReachFt + towSize.ReachFt + floorFt;
        for (int i = 0; i < path.Count; i++)
        {
            foreach (PushbackPose towPose in towPoses.Poses)
            {
                if ((GeoMath.DistanceNm(path[i].Pose.Position, towPose.Position) * FtPerNm) >= reachFt)
                {
                    continue;
                }

                double clearanceFt = GroundOutline.ClearanceBetween(towPose, towFootprint, towPoses.TowedNoseFirst, path[i].Pose, taxierFootprint);
                if (clearanceFt < floorFt)
                {
                    return i;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// How far along <paramref name="path"/> the taxier's heading first changes by more than <see cref="TaxierTurnStartDeg"/>,
    /// feet.
    /// </summary>
    private static double TurnStartAlongFt(AircraftState taxier, List<(PushbackPose Pose, double AlongFt)> path)
    {
        double headingDeg = taxier.TrueHeading.Degrees;
        double previousFt = 0.0;
        foreach ((PushbackPose pose, double alongFt) in path)
        {
            if (Math.Abs(GeoMath.SignedBearingDifference(headingDeg, pose.NoseTrueDeg)) > TaxierTurnStartDeg)
            {
                return previousFt;
            }

            previousFt = alongFt;
        }

        return double.MaxValue;
    }

    /// <summary>
    /// The taxier's poses ahead, each with how far along it sits, feet, out to <see cref="TaxierSweepLookAheadFt"/>: where it
    /// stands, the rest of the slow turn its navigator plays (from the sweep already reached), or a turn in place onto the route
    /// where the route leaves its heading, then its route's segments, straights and fillets, from the current one on (the
    /// current fillet from its point nearest the aircraft), so no pose behind the aircraft counts.
    /// </summary>
    private static List<(PushbackPose Pose, double AlongFt)> TaxierPathAhead(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        var path = new List<(PushbackPose Pose, double AlongFt)> { (new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), 0.0) };
        if (phase.Navigator.CurrentSlowTurn is { } turn)
        {
            AddSlowTurn(path, turn, SweptSoFarDeg(turn, taxier.Position));
        }

        for (int index = route.CurrentSegmentIndex; (index < route.Segments.Count) && (path[^1].AlongFt < TaxierSweepLookAheadFt); index++)
        {
            AddSegment(path, PathPrimitiveBuilder.FromSegment(route.Segments[index]), fromNearest: index == route.CurrentSegmentIndex);
        }

        return path;
    }

    /// <summary>
    /// The poses the turn-about release (<see cref="TaxierTurnAboutClearsParked"/>) judges, each with how far along it sits,
    /// feet: the path the navigator will fly, in the order it flies it. Where the taxier stands; the brake leg a rolling
    /// taxier holds straight before its turn about (<see cref="GroundNavigator.TurnAboutBrake"/>); the rest of the slow turn
    /// now current (a turn about's jog, or its reversal alone), from its start when the brake leg plays first; the reversal
    /// arc waiting behind the jog (<see cref="GroundNavigator.PendingTurnAboutArc"/>); then the route's segments as
    /// <see cref="TaxierPathAhead"/> lays them, out to <see cref="TaxierSweepLookAheadFt"/>.
    /// </summary>
    private static List<(PushbackPose Pose, double AlongFt)> TaxierTurnAboutPathAhead(AircraftState taxier, TaxiingPhase phase, TaxiRoute route)
    {
        GroundNavigator navigator = phase.Navigator;
        var path = new List<(PushbackPose Pose, double AlongFt)> { (new PushbackPose(taxier.Position, taxier.TrueHeading.Degrees), 0.0) };
        if (navigator.TurnAboutBrake is { } brake)
        {
            AddStraightTo(path, brake.EndPoint);
        }

        if (navigator.CurrentSlowTurn is { } turn)
        {
            AddSlowTurn(path, turn, (navigator.TurnAboutBrake is null) ? SweptSoFarDeg(turn, taxier.Position) : 0.0);
        }

        if (navigator.PendingTurnAboutArc is { } reversal)
        {
            AddSlowTurn(path, reversal, 0.0);
        }

        for (int index = route.CurrentSegmentIndex; (index < route.Segments.Count) && (path[^1].AlongFt < TaxierSweepLookAheadFt); index++)
        {
            AddSegment(path, PathPrimitiveBuilder.FromSegment(route.Segments[index]), fromNearest: index == route.CurrentSegmentIndex);
        }

        return path;
    }

    /// <summary>How much of <paramref name="turn"/> the aircraft at <paramref name="position"/> has already swept, degrees.</summary>
    private static double SweptSoFarDeg(PathPrimitiveSlowTurn turn, LatLon position)
    {
        double bearingDeg = GeoMath.BearingTo(new LatLon(turn.CenterLat, turn.CenterLon), position);
        double turnedDeg = turn.RightTurn ? (bearingDeg - turn.StartBearingFromCenterDeg) : (turn.StartBearingFromCenterDeg - bearingDeg);
        double sweptDeg = ((turnedDeg % 360.0) + 360.0) % 360.0;
        return (sweptDeg > turn.SweepDeg) ? 0.0 : sweptDeg;
    }

    /// <summary>
    /// Appends the rest of a slow turn's poses, from <paramref name="fromDeg"/> of sweep on, every
    /// <see cref="TaxierTurnSampleDeg"/>.
    /// </summary>
    private static void AddSlowTurn(List<(PushbackPose Pose, double AlongFt)> path, PathPrimitiveSlowTurn turn, double fromDeg)
    {
        double leftDeg = turn.SweepDeg - fromDeg;
        int steps = Math.Max(1, (int)Math.Ceiling(leftDeg / TaxierTurnSampleDeg));
        double startFt = path[^1].AlongFt;
        for (int step = 1; step <= steps; step++)
        {
            double aheadDeg = leftDeg * step / steps;
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, fromDeg + aheadDeg);
            path.Add((new PushbackPose(position, headingDeg), startFt + (turn.RadiusFt * aheadDeg * Math.PI / 180.0)));
        }
    }

    /// <summary>
    /// Appends one route segment's poses from where the path has got to: a fillet along its curve (from its point nearest the
    /// last pose when <paramref name="fromNearest"/>), a straight from the last pose to its end node, turning in place first when
    /// the straight leaves the last pose's heading.
    /// </summary>
    private static void AddSegment(List<(PushbackPose Pose, double AlongFt)> path, PathPrimitive primitive, bool fromNearest)
    {
        if (primitive is PathPrimitiveBezier bezier)
        {
            double fromT = fromNearest ? NearestT(bezier.Curve, path[^1].Pose.Position) : 0.0;
            double lengthFt = bezier.LengthFt * (1.0 - fromT);
            int steps = Math.Max(1, (int)Math.Ceiling(lengthFt / TaxierSweepStepFt));
            double startFt = path[^1].AlongFt;
            for (int step = 1; step <= steps; step++)
            {
                double t = fromT + ((1.0 - fromT) * step / steps);
                (double lat, double lon) = bezier.Curve.Evaluate(t);
                path.Add((new PushbackPose(new LatLon(lat, lon), bezier.Curve.TangentBearing(t)), startFt + (lengthFt * step / steps)));
            }

            return;
        }

        if (primitive is PathPrimitiveStraight straight)
        {
            AddStraightTo(path, new LatLon(straight.ToLat, straight.ToLon));
        }
    }

    /// <summary>
    /// The curve parameter of the point of <paramref name="curve"/> nearest <paramref name="position"/>, to
    /// 1/<see cref="FilletNearestSteps"/>.
    /// </summary>
    private static double NearestT(CubicBezier curve, LatLon position)
    {
        double bestT = 0.0;
        double bestNm = double.MaxValue;
        for (int step = 0; step <= FilletNearestSteps; step++)
        {
            double t = (double)step / FilletNearestSteps;
            (double lat, double lon) = curve.Evaluate(t);
            double distNm = GeoMath.DistanceNm(position, new LatLon(lat, lon));
            if (distNm < bestNm)
            {
                bestNm = distNm;
                bestT = t;
            }
        }

        return bestT;
    }

    /// <summary>Appends a straight from the last pose to <paramref name="end"/>, with a turn in place first onto its bearing.</summary>
    private static void AddStraightTo(List<(PushbackPose Pose, double AlongFt)> path, LatLon end)
    {
        (PushbackPose from, double startFt) = path[^1];
        double lengthFt = GeoMath.DistanceNm(from.Position, end) * FtPerNm;
        if (lengthFt < TaxierSweepStepFt)
        {
            return;
        }

        double bearingDeg = GeoMath.BearingTo(from.Position, end);
        double offDeg = GeoMath.SignedBearingDifference(from.NoseTrueDeg, bearingDeg);
        int pivotSteps = (int)Math.Ceiling(Math.Abs(offDeg) / TaxierTurnSampleDeg);
        for (int step = 1; step <= pivotSteps; step++)
        {
            path.Add((new PushbackPose(from.Position, from.NoseTrueDeg + (offDeg * step / pivotSteps)), startFt));
        }

        int steps = (int)Math.Ceiling(lengthFt / TaxierSweepStepFt);
        for (int step = 1; step <= steps; step++)
        {
            double fraction = (double)step / steps;
            LatLon position = GeoMath.ProjectPointRaw(from.Position, bearingDeg, lengthFt * fraction / FtPerNm);
            path.Add((new PushbackPose(position, bearingDeg), startFt + (lengthFt * fraction)));
        }
    }

    /// <summary>
    /// Where a limit is applied (<see cref="ApplyHolderLimit"/>): when it is a taxier's hold for a tug move this pass, records it
    /// (it keeps the taxier's warning for that tow) and names the tow as what the taxier yields to while the hold binds. When the
    /// limit stops the taxier, it tells the controller once per (taxier, tow) through <see cref="AircraftGroundOps.TowHeldWarnings"/>
    /// (<see cref="WarnTaxierHeldForTow"/>).
    /// </summary>
    private static void NoteTaxierPastTowHold(AircraftState taxier, AircraftState tow, double limitKts)
    {
        if ((_taxierHolds is not { } cache) || !cache.TryGetValue((taxier, tow), out TaxierHold? hold) || (hold is null))
        {
            return;
        }

        _taxierHoldsApplied?.Add((taxier, tow));
        if (limitKts <= (taxier.Ground.SpeedLimit ?? double.MaxValue))
        {
            taxier.Ground.AutoYieldTarget = tow.Callsign;
            taxier.Ground.AutoYieldIsFollowing = false;
        }

        if (limitKts > 0.0)
        {
            return;
        }

        _taxierStopped?.Add(taxier);
        WarnTaxierHeldForTow(taxier, tow);
    }

    /// <summary>
    /// Tells the controller once per (taxier, tow) that the taxier cannot pass the tow, naming where it holds
    /// (<see cref="HoldingWhere"/>): at once "at spot 5A" when the tow rests at the named spot its tow ended on, otherwise after
    /// <see cref="TowHoldNoticeSeconds"/> held for this same tow (it was already held for it on the previous pass)
    /// "under tow off D4", or "under tow" when the stand the tow came from is unknown.
    /// </summary>
    private static void WarnTaxierHeldForTow(AircraftState taxier, AircraftState tow)
    {
        if (taxier.Ground.TowHeldWarnings.Contains(tow.Callsign) || (FollowingPhase.DrivenRouteOf(taxier) is not { } route))
        {
            return;
        }

        if (RestingPushEndSpot(tow) is { } spot)
        {
            EmitTowHeldWarning(taxier, tow, $"{taxier.Callsign} {HoldingWhere(route)}, unable to pass traffic at spot {spot}");
            return;
        }

        if ((taxier.Ground.TowHoldElapsedSeconds >= TowHoldNoticeSeconds) && taxier.Ground.TaxierHeldFor.Contains(tow.Callsign))
        {
            EmitTowHeldWarning(taxier, tow, TowHoldNotice(taxier, tow, route));
        }
    }

    /// <summary>The spot the tow rests on after its tow, while it rests there (<see cref="HoldingAfterPushbackPhase"/>), else null.</summary>
    private static string? RestingPushEndSpot(AircraftState tow) =>
        (tow.Phases?.CurrentPhase is HoldingAfterPushbackPhase) ? tow.Ground.PushEndSpot : null;

    /// <summary>The one-time notice that the taxier cannot pass a tow still under way or stopped partway.</summary>
    private static string TowHoldNotice(AircraftState taxier, AircraftState tow, TaxiRoute route)
    {
        string underTow = tow.Ground.TowedFromStand is { } stand ? $"under tow off {stand}" : "under tow";
        return $"{taxier.Callsign} {HoldingWhere(route)}, unable to pass traffic {underTow}";
    }

    /// <summary>Records the notice in the shared once-only latch and queues it for the controller.</summary>
    private static void EmitTowHeldWarning(AircraftState taxier, AircraftState tow, string warning)
    {
        taxier.Ground.SetTowHeldWarnings([.. taxier.Ground.TowHeldWarnings, tow.Callsign]);
        taxier.PendingWarnings.Add(warning);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[TaxierPastTow] {Callsign}: warned \"{Warning}\" for {Tow}", taxier.Callsign, warning, tow.Callsign);
        }
    }

    /// <summary>
    /// Where the taxier holds, for its warning: "holding on A" once it is on the first taxiway its clearance names, "holding
    /// short of A" while it has still to join it (as from the taxilane TAXI A leaves); its current taxiway when the route
    /// carries no clearance.
    /// </summary>
    private static string HoldingWhere(TaxiRoute route)
    {
        string? current = route.CurrentSegment?.TaxiwayName;
        if (route.ClearanceTaxiways?.FirstOrDefault() is not { } cleared)
        {
            return $"holding on {current ?? "the taxiway"}";
        }

        return string.Equals(current, cleared, StringComparison.OrdinalIgnoreCase) ? $"holding on {cleared}" : $"holding short of {cleared}";
    }

    private static void LogTaxierPastTow(AircraftState taxier, AircraftState tow, int foulIndex, double turnFt, string outcome)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[TaxierPastTow] {Callsign}: path fouls {Tow} at sample {Sample}, turn begins {TurnFt:F1} ft ahead, gs {Gs:F1} kt: {Outcome}",
                taxier.Callsign,
                tow.Callsign,
                foulIndex,
                turnFt,
                taxier.GroundSpeed,
                outcome
            );
        }
    }
}

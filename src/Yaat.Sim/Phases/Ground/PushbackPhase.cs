using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Ground;

/// <summary>
/// A tug moves the aircraft through one <see cref="TugMove"/> — one continuous push or pull that
/// <see cref="TugMovePlanner"/> planned. Every <c>PUSH</c> form and <c>PUSHM</c> install one of these per planned
/// move, followed by the phase the move ends in.
///
/// <para><b>Motion.</b> Each tick <see cref="TugKinematics"/> supplies the direction of travel, turned by at most
/// the distance the aircraft is about to move divided by the type's turn radius, so a stopped aircraft never
/// rotates. A push leads with the tail: <see cref="AircraftGroundOps.PushbackTrueHeading"/> is the direction of
/// travel for the whole move, dwell included, and the nose is its reciprocal. A pull leads with the nose: that
/// field stays null and the nose is the direction of travel. <see cref="AircraftGroundOps.TowbarTrueHeading"/>
/// carries the tug itself: the direction from the nose gear out along the towbar, taken from the nose-gear steer
/// angle each step implies (<see cref="SteerTowbar"/>), set as the move starts and dropped as it ends unless the
/// tow flows into the next move. <see cref="FlightPhysics"/> moves the aircraft.</para>
///
/// <para><b>Speed.</b> The tug holds <see cref="CategoryPerformance.PushbackSpeed"/> through straights and turns alike,
/// or <see cref="CategoryPerformance.PushbackAlignSpeed"/> over the last <see cref="AlignCreepFt"/> of a creep move;
/// through a turn the main gear runs slower than the tug by the cosine of the nose-gear steer angle. The
/// tug picks the speed up at <see cref="CategoryPerformance.TugAccelRate"/> and sheds it at
/// <see cref="CategoryPerformance.TugDecelRate"/>, both published as
/// <see cref="ControlTargets.DesiredAccelRate"/> / <see cref="ControlTargets.DesiredDecelRate"/> for physics to
/// integrate, so nothing on a towbar starts or stops at the aircraft's own taxi rates. Every slowdown is a braking
/// curve onto its end speed: onto the alignment creep ahead of a creep move's last stretch, and — on a move that ends
/// at a genuine stop, the plan's last move or the one before a reversal's dwell — onto
/// <see cref="FinalApproachKts"/> for the last <see cref="FinalApproachFt"/>, so the final step lands inside the
/// 1 ft stop tolerance before the move stops dead. A move that continues into the next one
/// (<see cref="ContinuesIntoNextMove"/>) takes no end-of-move curve: it holds its speed to the boundary and hands
/// it to the next move, so a plan is one continuous tow rather than a queue of standing starts.</para>
///
/// <para><b>Dwell.</b> A move that reverses the previous one (<see cref="TugMove.DwellBefore"/>) waits
/// <see cref="DwellSeconds"/> at a standstill before it starts, counted only while the aircraft is stopped.</para>
/// </summary>
public sealed class PushbackPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("PushbackPhase");

    /// <summary>
    /// How long a reversal waits stopped before the tug moves the other way, seconds. A judgement call: AC 00-65A
    /// §11.17 says towing "should not start and stop suddenly" and gives no duration.
    /// </summary>
    public const double DwellSeconds = 5.0;

    private const double LogIntervalSeconds = 3.0;

    private const double RadToDeg = 180.0 / Math.PI;

    /// <summary>Within this distance of the planned end the tug is down to <see cref="FinalApproachKts"/>.</summary>
    public const double FinalApproachFt = 10.0;

    /// <summary>The last-stretch speed: a quarter-second step at 1 kt is 0.42 ft, inside the 1 ft stop tolerance.</summary>
    public const double FinalApproachKts = 1.0;

    /// <summary>
    /// How far before its end a creep move slows to <see cref="CategoryPerformance.PushbackAlignSpeed"/>, feet; a
    /// judgement call: the alignment creep is the last stretch onto the mark, not the whole pull-forward.
    /// </summary>
    public const double AlignCreepFt = 30.0;

    /// <summary>Feet per second per knot: how fast a knot is, for the braking curve's unit conversion.</summary>
    private const double FtPerSecPerKt = GeoMath.FeetPerNm / 3600.0;

    /// <summary>
    /// Nautical miles to a degree of latitude on the flat earth <c>FlightPhysics.UpdatePosition</c> moves a ground aircraft on,
    /// and <see cref="GeoMath.ProjectPoint(LatLon, TrueHeading, double)"/> projects the planner's steps on (<see cref="TravelledFt"/>).
    /// </summary>
    private const double FlatNmPerDegLat = 60.0;

    /// <summary>
    /// The most a sub-tick of physics can have moved the aircraft since the move last recorded it, feet (5 kt for a quarter
    /// second is about 2.1 ft): a larger jump is a position set from outside the tow (a test staging a pose, a reposition),
    /// which <see cref="CaughtUp"/> does not fly along the grid.
    /// </summary>
    private const double CatchUpLimitFt = 5.0;

    /// <summary>
    /// How close a sub-tick's target may be and still be flown on the direction of travel rather than aimed at, feet
    /// (<see cref="AimAt"/>).
    /// </summary>
    private const double AimSlackFt = 1e-6;

    /// <summary>How far the aircraft moves before <see cref="RemainingPath"/> simulates the move again, feet.</summary>
    private const double RemainingPathRebuildFt = 2.0;

    /// <summary>The steer angle from which a planned step counts as turning, degrees (<see cref="TurnEntryLimitKts(PhaseContext)"/>).</summary>
    private const double TurnEntrySteerDeg = 1.0;

    private TugMove _move = null!;
    private LatLon _plannedEnd;
    private TugMoveProgress _progress;
    private LatLon _lastPosition;
    private double _dwellElapsedSeconds;
    private bool _progressPending;
    private LatLon? _pendingPushedFrom;
    private double _timeSinceLastLog;

    /// <summary>
    /// Where the move before this one ended on its grid and how far its last sub-tick carried past that end, when it ran on
    /// into this one at speed (<see cref="HandOnTheGrid"/>): <see cref="OnStart"/> begins this move's grid there. Null otherwise.
    /// </summary>
    private TugHandOff? _handOff;

    /// <summary>The grid hand-off between two tug moves (<see cref="HandOnTheGrid"/>).</summary>
    private readonly record struct TugHandOff(PushbackPose Start, double CarryFt);

    /// <summary>The move finished short (<see cref="FinishShort"/>): it ends at a stop and hands nothing on at speed.</summary>
    private bool _endsShort;

    /// <summary>Whether a completed move hands its speed on to the next move: it continues into one and did not finish short.</summary>
    private bool HandsOnAtSpeed => ContinuesIntoNextMove && !_endsShort;

    // One cache per continuation shape: a call for this move alone and one for the continuing run can alternate
    // sub-tick by sub-tick, so a single cache would invalidate each one on the other's call and simulate both chains
    // every sub-tick. Each one's anchor (where it last simulated, at what progress, for which continuation) is snapshotted.
    private readonly PathCache _movePathCache = new();
    private readonly PathCache _runPathCache = new();

    /// <summary>The move this phase flies.</summary>
    public required TugMove Move
    {
        get => _move;
        init => _move = value;
    }

    /// <summary>
    /// Where the planner's simulation ended this move. A snapshot written before tug moves existed may restore a
    /// provisional value that the first tick replaces with a simulation from the live pose.
    /// </summary>
    public required LatLon PlannedEnd
    {
        get => _plannedEnd;
        init => _plannedEnd = value;
    }

    /// <summary>This move is the push-off from a stand, the first move of a plan that started parked.</summary>
    public bool StartsAtStand { get; init; }

    /// <summary>
    /// The tug goes straight on into another move when this one completes: the plan has a next move and it does not
    /// dwell. False for the plan's last move and for one followed by a reversal, both of which end at a standstill —
    /// so the boundary between two moves of the same kind is flown through at speed, while a tug that is about to
    /// reverse still stops first (AC 00-65A §11.17).
    /// </summary>
    public required bool ContinuesIntoNextMove { get; init; }

    /// <summary>
    /// This move is flown through from the stand push-off with no reversal between it and the push-off: leg 1 of a
    /// push off a stand, after the push-off itself. False on the push-off (which has
    /// <see cref="StartsAtStand"/> instead), on every move the plan reverses into, and on every move of a tow that
    /// did not start on a stand. <see cref="HasRampPriority"/> is what reads it.
    /// </summary>
    public required bool ContinuesStandPushOff { get; init; }

    /// <summary>
    /// On the stand push-off of a single-goal <c>PUSH</c> only: what a mid-push facing change needs to re-plan the
    /// push (issue #167). Null on every other move.
    /// </summary>
    public TugAmendment? Amendment { get; init; }

    /// <summary>
    /// Which kind of tow this move belongs to when the tow keeps its plan: a forced leg kind (<c>/PUSH</c>, <c>/PULL</c>),
    /// a marked-point goal, or a push past a point (<c>PUSHP</c>). A mid-push facing change is refused in words naming
    /// the kind, since re-planning it would drop what the controller asked for. <see cref="PushPlanKind.None"/> on every
    /// other tow, whose plan a facing change may amend.
    /// </summary>
    public PushPlanKind KeptPlan { get; init; }

    /// <summary>
    /// This move is the plan's last: its completion ends the tow, and <see cref="OnEnd"/> then records
    /// <see cref="EndTaxiway"/> as the taxiway the aircraft is on. False on every earlier move, and on a move restored
    /// from a snapshot written before the field existed, which leaves the aircraft's taxiway as it was.
    /// A mid-push facing amendment re-marks the running move when its re-plan leaves no other.
    /// </summary>
    public bool IsLastMove { get; set; }

    /// <summary>
    /// The taxiway the tow's final goal names — a <c>PUSH &lt;taxiway&gt;</c> ends on it — or null for a tow ending on a
    /// stand, a spot, a node or wherever a bare push or a facing leaves it. Read only when <see cref="IsLastMove"/>
    /// completes, so a following <c>TAXI</c> starts from the taxiway the push put the aircraft on.
    /// </summary>
    public string? EndTaxiway { get; set; }

    /// <summary>
    /// On a stand push-off only: the stand the aircraft is recorded at (<see cref="AircraftGroundOps.ParkingSpot"/>) once this move
    /// first moves it, the tow's terminus stand or none. Until then the gate stays its own. Null once applied, and on every
    /// other move.
    /// </summary>
    public ParkingSpotChange? ParkingSpotOnFirstMove { get; set; }

    /// <summary>Push (tail-first) or pull (nose-first).</summary>
    public PushbackLegKind Kind => Move.Kind;

    /// <summary>
    /// Whether this move has moved the aircraft yet. A reversal still waiting out its dwell has not, so the aircraft's
    /// last motion is still the previous move's, of the other kind.
    /// </summary>
    public bool HasMoved => _progress.DistanceFt > 0.0;

    /// <summary>
    /// Whether the tow that <paramref name="running"/> is a move of has moved the aircraft: this move has
    /// (<see cref="HasMoved"/>), or the phase straight before it in <paramref name="phases"/> is a move of the same tow, which ran to
    /// its end — a reversal still in its dwell, or a later move before its first foot. Ended phases stay in the list below
    /// <see cref="PhaseList.CurrentIndex"/>, and each tow is installed as a list of its own.
    /// </summary>
    internal static bool TowHasMoved(PhaseList phases, PushbackPhase running) =>
        running.HasMoved || ((phases.CurrentIndex > 0) && (phases.Phases[phases.CurrentIndex - 1] is PushbackPhase));

    /// <summary>The rest of this move from where the aircraft now is: a straight for the distance it still owes, any other shape as it is.</summary>
    public TugMove RemainingMove => RemainingMoveAt(_progress.DistanceFt);

    public override string Name => "Pushback";

    /// <summary>
    /// Whether a mid-push facing change may still re-plan this push: the phase is a stand push-off that carries an
    /// <see cref="Amendment"/> and has not finished, so no turn has begun.
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>True when the push can be amended.</returns>
    public bool CanAmend(AircraftState aircraft) =>
        (Amendment is not null) && (Status != PhaseStatus.Completed) && !TugKinematics.IsComplete(PoseOf(aircraft), Move, _progress);

    /// <summary>
    /// Whether this move may finish short beside an aircraft that finished its own push alongside: a push (not a pull) of a
    /// plan that is not a push past a point, not waiting on its stand, whose tow ends off a stand, on a phase list with no
    /// boundary hold standing. <see cref="GroundConflictDetector"/> offers the finish only to such a move.
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>True when the move may finish short.</returns>
    internal bool CanFinishShort(AircraftState aircraft) =>
        (Kind == PushbackLegKind.Push) && (KeptPlan != PushPlanKind.PushPast) && !StandPresence.PushWaitsOnStand(aircraft) && EndsOffStand(aircraft);

    /// <summary>
    /// Whether the tow ends off a stand: the first phase after the current one that is not a tug move is not
    /// <see cref="AtParkingPhase"/>. The guard against a standing boundary hold is defensive: a boundary hold makes its own
    /// phase current, so this move never ticks while one stands.
    /// </summary>
    private static bool EndsOffStand(AircraftState aircraft) =>
        (aircraft.Phases is { HeldPhase: null } phases)
        && (phases.Phases.Skip(phases.CurrentIndex + 1).FirstOrDefault(p => p is not PushbackPhase) is not AtParkingPhase);

    /// <summary>
    /// How far the tow has left to go, feet, along its path: the rest of this move flown from where the aircraft stands, then each
    /// later tug move as flown on from there.
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>The tow's remaining path length, feet.</returns>
    internal double TowRemainingFt(AircraftState aircraft)
    {
        PhaseList phases = aircraft.Phases!;
        TugMove[] later = [.. phases.Phases.Skip(phases.CurrentIndex + 1).OfType<PushbackPhase>().Select(p => p.Move)];
        (PushbackPose cursor, TugMoveProgress progress) = CaughtUp(aircraft);
        (PushbackPose gridPose, TugMoveProgress gridProgress, double aheadFt) = TugKinematics.ToGridPoint(cursor, Move, progress);
        return aheadFt
            + TugKinematics
                .Simulate(
                    gridPose,
                    RestOfTow(gridPose, gridProgress, later),
                    AircraftFootprint.FromType(aircraft.AircraftType),
                    TugMovePlanner.StepFt
                )
                .Moves.Sum(m => m.PathLengthFt);
    }

    /// <summary>
    /// The move's grid brought up to where the aircraft now stands: the progress records physics' last move only on the next
    /// sub-tick (<see cref="OnTick"/>), so a reader between the two — the conflict detector after physics — flies the
    /// distance moved since on along the grid first. The live pose and progress unchanged when the move is not running.
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>Where the grid has the aircraft, and the progress there.</returns>
    private (PushbackPose Cursor, TugMoveProgress Progress) CaughtUp(AircraftState aircraft)
    {
        PushbackPose pose = PoseOf(aircraft);
        double travelledFt = TravelledFt(_lastPosition, aircraft.Position);
        if ((Status != PhaseStatus.Active) || _progressPending || IsUnset(_lastPosition) || (travelledFt <= 0.0) || (travelledFt > CatchUpLimitFt))
        {
            return (pose, _progress);
        }

        double gridTravelDeg = _progress.TravelTrueDeg ?? pose.TravelTrueDeg(Move.Kind);
        var flownFrom = new PushbackPose(_lastPosition, PushbackPose.FlipForKind(gridTravelDeg, Move.Kind));
        double radiusFt = TugKinematics.TurnRadiusFt(AircraftFootprint.FromType(aircraft.AircraftType), Move.Tight);
        (PushbackPose flown, TugMoveProgress progress, _) = TugKinematics.Fly(flownFrom, Move, _progress, radiusFt, travelledFt);
        return (flown, progress);
    }

    /// <summary>
    /// The moves left from a grid point of this move (<see cref="TugKinematics.ToGridPoint"/>): the rest of this move — a
    /// straight for the distance it then owes, any other shape as it is — unless the move completes on that point, then
    /// <paramref name="continuation"/>.
    /// </summary>
    private TugMove[] RestOfTow(PushbackPose gridPose, TugMoveProgress gridProgress, IReadOnlyList<TugMove> continuation) =>
        TugKinematics.IsComplete(gridPose, Move, gridProgress) ? [.. continuation] : [RemainingMoveAt(gridProgress.DistanceFt), .. continuation];

    /// <summary>The last tug move on <paramref name="phases"/>, from the current phase on.</summary>
    private static PushbackPhase LastTugMove(PhaseList phases) => phases.Phases.Skip(phases.CurrentIndex).OfType<PushbackPhase>().Last();

    /// <summary>
    /// The aircraft the detector offered this aircraft's push to finish short beside this pass
    /// (<see cref="AircraftGroundOps.TowFinishesShortFor"/>), once the tow is at rest; null otherwise.
    /// </summary>
    private static string? FinishShortBlocker(AircraftState aircraft) =>
        (aircraft.GroundSpeed <= TugReleasePhase.AtRestKts) ? aircraft.Ground.TowFinishesShortFor : null;

    /// <summary>
    /// Ends the push where it stands, as a completed push a little short of its planned end: this move becomes the last, keeping
    /// the tow's end taxiway; the later tug moves are dropped, so the tow's terminus follows; the end spot is cleared, since the
    /// aircraft is not on it; and the RPO is told once.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="blocker">The aircraft the push finishes short beside.</param>
    private void FinishShort(PhaseContext ctx, string blocker)
    {
        AircraftState aircraft = ctx.Aircraft;
        PhaseList phases = aircraft.Phases!;
        _endsShort = true;
        EndTaxiway = LastTugMove(phases).EndTaxiway;
        IsLastMove = true;
        phases.ReplaceUpcoming([.. phases.Phases.Skip(phases.CurrentIndex + 1).Where(p => p is not PushbackPhase)]);
        aircraft.Ground.PushEndSpot = null;
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} finished its push short, clear of {blocker}");
        HandOver(ctx, PoseOf(aircraft));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushFinishedShortBesideAfterFt(
                aircraft.Callsign,
                Move.Kind,
                Move.Shape,
                blocker,
                _progress.DistanceFt,
                FeetBetween(aircraft.Position, PlannedEnd)
            );
        }
    }

    /// <summary>
    /// Whether this move is the committed push off a stand, which outranks taxiing traffic in the alley. That is leg
    /// 1 of a push off a stand and nothing else: the push-off (<see cref="StartsAtStand"/>) once the aircraft has
    /// moved more than half its fuselage length from where the move began — recomputed from the recorded start each
    /// time, so a snapshot restore reproduces it — and the moves flown through from it before the first reversal
    /// (<see cref="ContinuesStandPushOff"/>).
    ///
    /// <para><see cref="GroundConflictDetector"/> uses this to decide whether a pushback outranks taxiing traffic. A
    /// push that has committed the alley is not worth holding — stopping it frees nothing, it blocks the lane for
    /// longer, and the tug crew faces the aircraft and cannot see behind the tail. One still on its stand can wait
    /// for the traffic to go by, which is what a ramp controller means by "hold your push, traffic in the alley",
    /// and a tow already repositioning — the second leg of a <c>PUSHM</c>, or the push half of a three-point turn
    /// after a reversal — is ordinary ramp traffic that yields like anything else. 7110.65 §3-7-2 NOTE 2 leaves
    /// movement on a nonmovement area to the pilot, the operator and airport management, so this is the ramp
    /// convention modelled rather than an ATC instruction.</para>
    ///
    /// <para>A pull never gets here with priority: it never classifies as a push to the detector.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>True when the move is the committed push off a stand.</returns>
    public bool HasRampPriority(AircraftState aircraft)
    {
        if (!StartsAtStand)
        {
            return ContinuesStandPushOff;
        }

        LatLon start = _progress.Start;
        if ((start.Lat == 0.0) && (start.Lon == 0.0))
        {
            return false;
        }

        double halfFuselageFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        return FeetBetween(start, aircraft.Position) > halfFuselageFt;
    }

    /// <summary>
    /// Where the move the tug is running ends: <see cref="PlannedEnd"/>. Returns false only once the move is
    /// complete.
    ///
    /// <para><see cref="GroundConflictDetector"/> measures traffic against the segment from the aircraft to
    /// this point, which is how a push whose remaining track stays clear of an aircraft holding for it is
    /// allowed to finish instead of stopping nose-to-nose with it.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <param name="end">The move's end point when it has not finished.</param>
    /// <returns>True when <paramref name="end"/> was set.</returns>
    public bool TryGetPushLegEnd(AircraftState aircraft, out LatLon end)
    {
        end = default;
        if ((Status == PhaseStatus.Completed) || TugKinematics.IsComplete(PoseOf(aircraft), Move, _progress))
        {
            return false;
        }

        end = PlannedEnd;
        return true;
    }

    /// <summary>
    /// The pose this move began at: where <see cref="OnStart"/> found the aircraft, with the nose it had there. It comes
    /// from the move's progress, so it survives a snapshot round trip with the rest of the leg.
    ///
    /// <para><see cref="GroundConflictDetector"/> measures the outline clearance a parked neighbour started with from
    /// this pose. The rule it enforces is that a move may not bring the pair closer than it found them, and a floor
    /// taken from the live pose instead would follow the mover down and ratchet it into contact a foot at a time.</para>
    ///
    /// <para>A phase that was never started has no recorded start (the same unset <c>(0, 0)</c>
    /// <see cref="HasRampPriority"/> guards against); it answers the live pose, so the floor is anchored to where the
    /// aircraft is rather than to the Gulf of Guinea.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>The pose the move began at, or the live pose when the move recorded no start.</returns>
    public PushbackPose StartPose(AircraftState aircraft)
    {
        LatLon start = _progress.Start;
        return (start.Lat == 0.0) && (start.Lon == 0.0)
            ? PoseOf(aircraft)
            : new PushbackPose(start, PushbackPose.FlipForKind(_progress.StartTravelTrueDeg, Move.Kind));
    }

    /// <summary>
    /// Where the rest of this move, and the moves in <paramref name="continuation"/> the tug runs straight on into, take
    /// the aircraft: poses with how far along the remaining path each one sits — the live pose first at zero feet, then
    /// the moves simulated from it as one chain (this move a straight for the distance it still owes, any other shape as
    /// it is), no more than <see cref="TugPathSamples.SpacingFt"/> and <see cref="TugPathSamples.TurnDeg"/> apart, with the
    /// along-distance running on through every move. Only the live pose once this move is marked complete, or is complete
    /// with nothing to continue into.
    ///
    /// <para><see cref="GroundConflictDetector"/> sweeps the aircraft's outline along this path to decide whether a
    /// parked or held neighbour is in the way, and the along-path distance at which it first fouls one is how far the
    /// mover has left before it has to be stopped. It passes the rest of the tug's run, so a neighbour the next move
    /// walks into is found while there is still room to brake for it rather than at the boundary, at speed. This phase's
    /// turn-entry brake (<see cref="TurnEntryLimitKts(PhaseContext)"/>) reads the same path every sub-tick it drives:
    /// the run when the tug goes on into another move, this move alone (an empty continuation) when it does not.</para>
    ///
    /// <para>There are two caches, one for this move alone and one for the continuing run, so a call for one shape never
    /// invalidates the other's chain; the brake and the detector, asking for the same shape with the same moves, share
    /// one and do not rebuild each other's simulation. Within a cache the simulation is kept and redone only once the aircraft has moved more than
    /// <see cref="RemainingPathRebuildFt"/> from where it ran, or the continuation changed; in between, the samples
    /// already passed are dropped and the rest are charged the distance already covered. The snapshot carries each cache's
    /// anchor, and a restored phase's first call simulates from it again when it passes the same continuation, so it hands out
    /// the path a fresh run would; a continuation changed in between simulates from the live pose, as a fresh run does.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <param name="continuation">The moves the tug runs on into after this one, in order; empty for this move alone.</param>
    /// <returns>The remaining path, starting at the live pose at zero feet.</returns>
    public IReadOnlyList<(PushbackPose Pose, double AlongFt)> RemainingPath(AircraftState aircraft, IReadOnlyList<TugMove> continuation)
    {
        PathCache cache = continuation.Count == 0 ? _movePathCache : _runPathCache;
        PushbackPose pose = PoseOf(aircraft);
        (PushbackPose Cursor, TugMoveProgress Progress) caught = CaughtUp(aircraft);
        AdoptPendingAnchor(cache, aircraft, continuation, caught.Progress);
        if (CachedPath(cache, pose, caught.Progress.DistanceFt, SameMoves(cache.Continuation, continuation)) is { } cached)
        {
            return cached;
        }

        cache.PathFromHerePose = pose;
        cache.PathFromHereProgressFt = caught.Progress.DistanceFt;
        cache.PathFromHere = HasNothingLeft(caught, continuation) ? [(pose, 0.0)] : PathFromSimulation(cache, aircraft, caught, continuation);
        return cache.PathFromHere;
    }

    /// <summary>
    /// The path <paramref name="cache"/> last handed out, when it was built at <paramref name="pose"/> and
    /// <paramref name="progressFt"/> for the same continuation; null otherwise.
    /// </summary>
    private static IReadOnlyList<(PushbackPose Pose, double AlongFt)>? CachedPath(
        PathCache cache,
        PushbackPose pose,
        double progressFt,
        bool sameContinuation
    ) =>
        (cache.PathFromHere is { } cached) && (cache.PathFromHerePose == pose) && (cache.PathFromHereProgressFt == progressFt) && sameContinuation
            ? cached
            : null;

    /// <summary>
    /// Whether the remaining path is the live pose alone: the move is marked complete, or it is complete on its caught-up
    /// progress with nothing to continue into. A move complete on its caught-up progress but not yet marked so (physics carried
    /// it across its end since the last tick) still hands out the run it continues into, from that grid point
    /// (<see cref="RestOfTow"/>).
    /// </summary>
    private bool HasNothingLeft((PushbackPose Cursor, TugMoveProgress Progress) caught, IReadOnlyList<TugMove> continuation) =>
        (Status == PhaseStatus.Completed) || ((continuation.Count == 0) && TugKinematics.IsComplete(caught.Cursor, Move, caught.Progress));

    /// <summary>The live pose at zero feet, then the simulated chain's samples not yet passed, charged the distance already covered.</summary>
    private List<(PushbackPose Pose, double AlongFt)> PathFromSimulation(
        PathCache cache,
        AircraftState aircraft,
        (PushbackPose Cursor, TugMoveProgress Progress) caught,
        IReadOnlyList<TugMove> continuation
    )
    {
        (List<(PushbackPose Pose, double AlongFt)> simulated, double movedFt) = Simulated(cache, aircraft, caught, continuation);
        var path = new List<(PushbackPose Pose, double AlongFt)>(simulated.Count) { (PoseOf(aircraft), 0.0) };
        foreach ((PushbackPose sample, double alongFt) in simulated)
        {
            if (alongFt > movedFt)
            {
                path.Add((sample, alongFt - movedFt));
            }
        }

        return path;
    }

    /// <summary>
    /// The cache's simulated chain and how far the aircraft has moved past its start, feet: kept while the aircraft is within
    /// <see cref="RemainingPathRebuildFt"/> of where it ran and the continuation is the same, else simulated again. The chain is
    /// simulated from the grid point the move passes next (<see cref="TugKinematics.ToGridPoint"/>), so it follows the grid the
    /// aircraft flies; a sample's distance is counted from there, and the move's progress says how far the aircraft is past it
    /// (negative while it is still short of it).
    /// </summary>
    private (List<(PushbackPose Pose, double AlongFt)> Simulated, double MovedFt) Simulated(
        PathCache cache,
        AircraftState aircraft,
        (PushbackPose Cursor, TugMoveProgress Progress) caught,
        IReadOnlyList<TugMove> continuation
    )
    {
        TugMoveProgress progress = caught.Progress;
        List<(PushbackPose Pose, double AlongFt)>? simulated = cache.SimulatedPath;
        double movedFt = simulated is null ? 0.0 : progress.DistanceFt - cache.SimulatedProgressFt;
        if ((simulated is not null) && (movedFt <= RemainingPathRebuildFt) && SameMoves(cache.Continuation, continuation))
        {
            return (simulated, movedFt);
        }

        (PushbackPose gridPose, TugMoveProgress gridProgress, _) = TugKinematics.ToGridPoint(caught.Cursor, Move, progress);
        simulated = SimulateRemaining(aircraft.AircraftType, gridPose, gridProgress, continuation);
        cache.SimulatedPath = simulated;
        cache.SimulatedFrom = gridPose;
        cache.SimulatedProgressFt = gridProgress.DistanceFt;
        cache.Continuation = continuation;
        return (simulated, progress.DistanceFt - gridProgress.DistanceFt);
    }

    /// <summary>
    /// Takes up a restored cache's anchor on its first call: when <paramref name="continuation"/> is the anchor's by value, the
    /// remaining move is simulated from the anchor at its progress, exactly as the run that wrote the snapshot had it, and the
    /// cache is set as that run's was. A continuation that differs drops the anchor, so the call simulates from the live pose.
    ///
    /// <para>An accepted gap: the restore compares the continuation by value, while a live run re-simulates whenever the
    /// continuation differs by reference (<see cref="SameMoves"/>). A re-plan into moves equal by value between the capture
    /// and the first call therefore re-simulates in the live run but adopts the anchor on the restore.</para>
    /// </summary>
    private void AdoptPendingAnchor(PathCache cache, AircraftState aircraft, IReadOnlyList<TugMove> continuation, TugMoveProgress progress)
    {
        if (cache.PendingAnchor is not { } anchor)
        {
            return;
        }

        cache.PendingAnchor = null;
        if (!anchor.Continuation.SequenceEqual(continuation))
        {
            Log.PushRestoredPathAnchorDroppedContinuation(aircraft.Callsign, anchor.Continuation.Count, continuation.Count);

            return;
        }

        TugMoveProgress anchorProgress = progress with { DistanceFt = anchor.ProgressFt, Step = null };
        cache.SimulatedPath = SimulateRemaining(aircraft.AircraftType, anchor.Pose, anchorProgress, continuation);
        cache.SimulatedFrom = anchor.Pose;
        cache.SimulatedProgressFt = anchor.ProgressFt;
        cache.Continuation = continuation;
    }

    /// <summary>
    /// One caller's <see cref="RemainingPath"/> working set: the chain as last simulated, the pose and progress it was
    /// simulated from, and the path last handed out with the pose and the continuation it was built for; on a restored
    /// phase, the snapshot's anchor until the first call takes it up.
    /// </summary>
    private sealed class PathCache
    {
        public List<(PushbackPose Pose, double AlongFt)>? SimulatedPath { get; set; }

        public PushbackPose SimulatedFrom { get; set; }

        public double SimulatedProgressFt { get; set; }

        public PathAnchor? PendingAnchor { get; set; }

        public IReadOnlyList<(PushbackPose Pose, double AlongFt)>? PathFromHere { get; set; }

        public PushbackPose PathFromHerePose { get; set; }

        /// <summary>The move's progress the path last handed out was built at: its distances along are counted from it.</summary>
        public double PathFromHereProgressFt { get; set; }

        public IReadOnlyList<TugMove>? Continuation { get; set; }

        /// <summary>Drops the simulation, the path built from it and any restored anchor, so the next call simulates from the live pose.</summary>
        public void Invalidate()
        {
            SimulatedPath = null;
            PathFromHere = null;
            PendingAnchor = null;
        }

        /// <summary>The cache's anchor for a snapshot: a restored one not yet taken up, else the live simulation's; null when it has none.</summary>
        public RemainingPathAnchorDto? ToSnapshot()
        {
            if (PendingAnchor is { } pending)
            {
                return AnchorDto(pending.Pose, pending.ProgressFt, pending.Continuation);
            }

            return SimulatedPath is null
                ? null
                : AnchorDto(
                    SimulatedFrom,
                    SimulatedProgressFt,
                    Continuation ?? throw new InvalidOperationException("Pushback path cache was simulated without a continuation")
                );
        }

        private static RemainingPathAnchorDto AnchorDto(PushbackPose pose, double progressFt, IReadOnlyList<TugMove> continuation) =>
            new()
            {
                Latitude = pose.Position.Lat,
                Longitude = pose.Position.Lon,
                NoseTrueDeg = pose.NoseTrueDeg,
                ProgressFt = progressFt,
                Continuation = [.. continuation.Select(MoveDto)],
            };
    }

    /// <summary>A restored cache's anchor: where its simulation ran from, at what progress, for which continuation.</summary>
    private sealed record PathAnchor(PushbackPose Pose, double ProgressFt, IReadOnlyList<TugMove> Continuation);

    /// <summary>
    /// This move from where it stood at <paramref name="progressFt"/>: a straight for the distance it then owed, any other
    /// shape as it is.
    /// </summary>
    private TugMove RemainingMoveAt(double progressFt) =>
        Move.Shape == TugMoveShape.Straight ? Move with { StraightDistanceFt = Math.Max(0.0, Move.StraightDistanceFt - progressFt) } : Move;

    /// <summary>
    /// The rest of this move (<see cref="RestOfTow"/>) and then <paramref name="continuation"/> flown from the grid point
    /// <paramref name="pose"/> as one chain,
    /// with each sample's distance along the whole path; the simulation's 5 ft samples are subdivided wherever the nose
    /// turns more than <see cref="TugPathSamples.TurnDeg"/> between two of them (over 5 ft the chord and the arc differ by
    /// well under a tenth of a foot). Every move after the first opens on the previous one's end pose, which is dropped
    /// so the chain carries each pose once.
    /// </summary>
    private List<(PushbackPose Pose, double AlongFt)> SimulateRemaining(
        string aircraftType,
        PushbackPose pose,
        TugMoveProgress progress,
        IReadOnlyList<TugMove> continuation
    )
    {
        IReadOnlyList<TugMoveTrace> traces = TugKinematics
            .Simulate(pose, RestOfTow(pose, progress, continuation), AircraftFootprint.FromType(aircraftType), TugMovePlanner.StepFt)
            .Moves;
        var samples = new List<PushbackPose> { pose };
        foreach (TugMoveTrace trace in traces)
        {
            for (int i = 1; i < trace.Samples.Count; i++)
            {
                samples.Add(trace.Samples[i]);
            }
        }

        return TugPathSamples.Subdivide(samples);
    }

    /// <summary>
    /// Whether two continuations are the same moves in the same order, by identity: the planner mints one
    /// <see cref="TugMove"/> per move and every caller hands out those, so a re-planned run is a different list even
    /// where it flies the same shapes. An identical-but-rebuilt list only costs one more simulation.
    /// </summary>
    private static bool SameMoves(IReadOnlyList<TugMove>? a, IReadOnlyList<TugMove> b)
    {
        if ((a is null) || (a.Count != b.Count))
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override void OnStart(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        BeginGrid(aircraft);
        PushbackPose pose = PoseOf(aircraft);
        ctx.Targets.TargetTrueHeading = null;
        aircraft.IsOnGround = true;
        aircraft.Ground.PushbackTrueHeading = Move.Kind == PushbackLegKind.Push ? new TrueHeading(pose.TravelTrueDeg(Move.Kind)) : null;

        // The tug hitches up on the fuselage axis. A move flown through from the one before finds the towbar already
        // set and keeps it, so a continuous tow does not snap the tug straight at the boundary.
        aircraft.Ground.TowbarTrueHeading ??= aircraft.TrueHeading;
        PublishTugRates(ctx);
        ctx.Targets.TargetSpeed = Move.DwellBefore ? 0 : CategoryPerformance.PushbackSpeed(ctx.Category);

        // The move steers on its first sub-tick, which physics moves before the next OnTick runs.
        if (
            !Move.DwellBefore
            && CanSteer(ctx)
            && (aircraft.IndicatedAirspeed > TugReleasePhase.AtRestKts)
            && !TugKinematics.IsComplete(pose, Move, _progress)
        )
        {
            Drive(ctx, pose);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushStartedTightCreepDwellStand(
                aircraft.Callsign,
                Move.Kind,
                Move.Shape,
                Move.Tight,
                Move.Creep,
                Move.DwellBefore,
                StartsAtStand,
                pose.NoseTrueDeg,
                PlannedEnd.Lat,
                PlannedEnd.Lon,
                pose.Position.Lat,
                pose.Position.Lon
            );
        }
    }

    /// <summary>
    /// Lines the aircraft up with where its grid has it after physics moved it: the nose on the grid's tangent (a pull's
    /// reciprocal-free), so a sub-tick that physics flew short of the target — a hold or a conflict limit braking it — leaves
    /// no nose turned for travel it did not make. <see cref="Drive"/> sets the next sub-tick's headings after this.
    /// </summary>
    private void AlignToGrid(AircraftState aircraft, PushbackPose flown)
    {
        if (_progress.Step is not null)
        {
            aircraft.TrueHeading = new TrueHeading(flown.NoseTrueDeg);
        }
    }

    /// <summary>
    /// Begins the move's progress: from the previous move's end on its grid, flying on the travel it carried past it, when
    /// it handed the grid on (<see cref="HandOnTheGrid"/>); else from the live pose.
    /// </summary>
    private void BeginGrid(AircraftState aircraft)
    {
        _lastPosition = aircraft.Position;
        if (_handOff is not { } handOff)
        {
            _progress = TugMoveProgress.Begin(PoseOf(aircraft), Move);
            return;
        }

        _handOff = null;
        _progress = TugMoveProgress.Begin(handOff.Start, Move);
        double radiusFt = TugKinematics.TurnRadiusFt(AircraftFootprint.FromType(aircraft.AircraftType), Move.Tight);
        (_, _progress, _) = TugKinematics.Fly(handOff.Start, Move, _progress, radiusFt, handOff.CarryFt);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        PushbackPose pose = PoseOf(aircraft);
        if (_progressPending)
        {
            ResolvePending(aircraft, pose);
        }

        double radiusFt = TugKinematics.TurnRadiusFt(AircraftFootprint.FromType(aircraft.AircraftType), Move.Tight);
        // A move with no grid step yet begins its grid where the aircraft stood before this sub-tick moved it.
        double gridTravelDeg = _progress.TravelTrueDeg ?? pose.TravelTrueDeg(Move.Kind);
        var flownFrom = new PushbackPose(_lastPosition, PushbackPose.FlipForKind(gridTravelDeg, Move.Kind));
        (PushbackPose flown, _progress, double unflownFt) = TugKinematics.Fly(
            flownFrom,
            Move,
            _progress,
            radiusFt,
            TravelledFt(_lastPosition, aircraft.Position)
        );
        _lastPosition = aircraft.Position;
        AlignToGrid(aircraft, flown);
        pose = PoseOf(aircraft);
        ApplyParkingSpotOnFirstMove(aircraft);

        // Completion is judged before the hold: the feet a braking tow covers still belong to the move, so a hold
        // that lands inside the braking distance can carry the move through its end, and a finished move hands over
        // then rather than sitting on a covered distance until the hold is lifted.
        if (TugKinematics.IsComplete(flown, Move, _progress))
        {
            HandOnTheGrid(aircraft, flown, unflownFt);
            HandOver(ctx, pose);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.PushCompleteAfterFtFtOff(
                    aircraft.Callsign,
                    Move.Kind,
                    Move.Shape,
                    _progress.DistanceFt,
                    FeetBetween(pose.Position, PlannedEnd),
                    pose.NoseTrueDeg
                );
            }
            return true;
        }

        // A push the detector lets finish short beside an aircraft that finished its own push ends here, at rest: judged
        // before the hold, like the completion above.
        if (FinishShortBlocker(aircraft) is { } blocker)
        {
            FinishShort(ctx, blocker);
            return true;
        }

        // A controller hold brakes the tug rather than freezing it: physics sheds the speed at the towbar rate along
        // the headings the last driven tick left set, and the feet that takes are recorded above as the move's own.
        // Nothing else runs while the hold is in force.
        if (!CanSteer(ctx))
        {
            PublishTugRates(ctx);
            ctx.Targets.TargetSpeed = 0;
            return false;
        }

        if (IsDwelling(ctx))
        {
            return false;
        }

        Drive(ctx, pose);
        TraceProgress(ctx);
        return false;
    }

    public override void OnEnd(PhaseContext ctx, PhaseStatus endStatus)
    {
        Log.PushOnEndMovedFtHdg(ctx.Aircraft.Callsign, endStatus, _progress.DistanceFt, ctx.Aircraft.TrueHeading.Degrees);

        // Only a move that ran to completion hands its speed to the move behind it. Every other end is a command clearing
        // the move — a TAXI, TAXIAUTO, AIRTAXI, LAND, DEL or PUSHM — or an abort. One that finds the aircraft still moving
        // leaves the tug on, the headings and the towbar rates as they are, so the chain installed behind it brakes the
        // tow to rest first (TugReleasePhase, put there by PhaseList.Start); a DEL, which installs nothing, stops it dead
        // (CommandDispatcher.ClearPhaseChain). One that finds it at rest lets the tug go here.
        bool completed = endStatus == PhaseStatus.Completed;
        bool braking = !completed && (ctx.Aircraft.GroundSpeed > TugReleasePhase.AtRestKts);

        // A pull flies each step along its arc's chord with the nose on that chord (Drive); the move ends with the nose on the
        // tangent its path has reached, which is where the next move, a release brake or a taxi picks it up.
        if ((Move.Kind == PushbackLegKind.Pull) && (_progress.TravelTrueDeg is { } travelDeg))
        {
            ctx.Aircraft.TrueHeading = new TrueHeading(travelDeg);
        }
        if (completed)
        {
            HandOver(ctx, PoseOf(ctx.Aircraft));
            if (IsLastMove)
            {
                ctx.Aircraft.Ground.CurrentTaxiway = EndTaxiway;
            }
        }
        else
        {
            ctx.Targets.TargetSpeed = 0;
        }

        // A forced tow ignores parked aircraft, every move of a tow is judged against the row it began in, and a push off a
        // stand waits for the aircraft in its way, until it ends: its last move completes, or anything else ends a move — a
        // command clearing the tow, which a new tow's install sets them all again behind.
        if (!completed || IsLastMove)
        {
            ctx.Aircraft.Ground.ForcedTowIgnoresParked = false;
            ctx.Aircraft.Ground.TowRowAnchor = null;
            ctx.Aircraft.Ground.SetTowTightPasses([]);
            ctx.Aircraft.Ground.SetTowJudgedNeighbours(null);
            ctx.Aircraft.Ground.SetTowWaitsFor([]);
            ctx.Aircraft.Ground.SetTowHeldWarnings([]);
        }

        if (!braking)
        {
            LetGo(ctx, completed);
        }
    }

    /// <summary>Records the stand the tow ends on (<see cref="ParkingSpotOnFirstMove"/>) once this move has moved the aircraft.</summary>
    private void ApplyParkingSpotOnFirstMove(AircraftState aircraft)
    {
        if (HasMoved && (ParkingSpotOnFirstMove is { } change))
        {
            aircraft.Ground.ParkingSpot = change.StandName;
            ParkingSpotOnFirstMove = null;
        }
    }

    /// <summary>
    /// The tug lets go as the move ends with the aircraft at rest or handed on: a cleared move at rest is stopped dead,
    /// the push heading goes, the towbar goes unless the tow flows on into the next move — that move's start picks it up
    /// where this one left it, so a flown-through boundary does not snap the tug straight, while a move the plan
    /// reverses after ends at a standstill and the next hitches up on the axis over its dwell — and the towbar rates go,
    /// since they belong to the tug, not to the aircraft.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="completed">The move ran to completion rather than being cleared.</param>
    private void LetGo(PhaseContext ctx, bool completed)
    {
        if (!completed)
        {
            ctx.Aircraft.IndicatedAirspeed = 0;
        }

        ctx.Aircraft.Ground.PushbackTrueHeading = null;
        if (!(completed && HandsOnAtSpeed))
        {
            ctx.Aircraft.Ground.TowbarTrueHeading = null;
        }

        ctx.Targets.DesiredAccelRate = null;
        ctx.Targets.DesiredDecelRate = null;
    }

    /// <summary>
    /// Publishes the rates physics integrates the tow at — <see cref="CategoryPerformance.TugAccelRate"/> and
    /// <see cref="CategoryPerformance.TugDecelRate"/>. Re-published every tick, the way the ground phases publish
    /// their targets, so nothing a command or another phase left behind survives into a tug move.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    private static void PublishTugRates(PhaseContext ctx)
    {
        ctx.Targets.DesiredAccelRate = CategoryPerformance.TugAccelRate(ctx.Category);
        ctx.Targets.DesiredDecelRate = CategoryPerformance.TugDecelRate(ctx.Category);
    }

    /// <summary>
    /// Hands the aircraft on when a move <em>completes</em>. One that continues into the next move keeps the speed it
    /// is carrying and publishes the move's speed as the target, so physics holds the tow at pace over the boundary
    /// until the next move's <see cref="OnStart"/> takes the targets over in the same tick. One that ends at a
    /// genuine stop — the plan's last, or the one before a reversal's dwell — stops the aircraft dead. A move ended
    /// any other way never gets here: <see cref="OnEnd"/> leaves a cleared or aborted move still moving to the
    /// <see cref="TugReleasePhase"/> behind it, and stops one at rest itself.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="pose">The pose the move ended at.</param>
    private void HandOver(PhaseContext ctx, PushbackPose pose)
    {
        if (!HandsOnAtSpeed)
        {
            ctx.Aircraft.IndicatedAirspeed = 0;
            ctx.Targets.TargetSpeed = 0;
            return;
        }

        ctx.Targets.TargetSpeed = MoveSpeedKts(ctx, pose, steerDeg: 0.0, TurnEntryLimitKts(ctx));
    }

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        return cmd switch
        {
            CanonicalCommandType.Taxi or CanonicalCommandType.TaxiAuto or CanonicalCommandType.ReRouteTaxi => CommandAcceptance.ClearsPhase,
            CanonicalCommandType.AirTaxi => CommandAcceptance.ClearsPhase,
            CanonicalCommandType.Land => CommandAcceptance.ClearsPhase,
            CanonicalCommandType.HoldPosition => CommandAcceptance.Allowed,
            CanonicalCommandType.Resume => CommandAcceptance.Allowed,
            // BREAK starts a push that waits on its stand for an aircraft in its path, and lifts conflict detection mid-push.
            CanonicalCommandType.BreakConflict => CommandAcceptance.Allowed,
            // A new PUSHP is let through for its handler to refuse in its own words: a push past a point is no amendment.
            // A scripted PUSHP is held behind a running tow when a scripted clearing command is already held behind it, like a
            // refused command; a lone scripted PUSHP still fires and is refused mid-tow, so this answer stays ALLOWED.
            CanonicalCommandType.Pushback or CanonicalCommandType.ForcedPushback or CanonicalCommandType.PushbackPast => CommandAcceptance.Allowed,
            // Redirecting an attached tug is ordinary: the new move replaces this leg and every leg still queued
            // behind it, the same way a taxi clearance mid-move takes the whole move with it.
            CanonicalCommandType.PushbackMulti or CanonicalCommandType.ForcedPushbackMulti => CommandAcceptance.ClearsPhase,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.Rejected("aircraft is being pushed back; only HOLD/RES are accepted until pushback completes"),
        };
    }

    /// <summary>
    /// Whether the aircraft is free to be steered: no controller hold has the tug braking and no snapshot restore is
    /// still owed. <see cref="OnTick"/> adds the dwell to this, which counts time as it is asked; <see cref="OnStart"/>
    /// adds the move's own dwell instead, so a reversal is not steered before it starts.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <returns>True when nothing stops this tick from driving the tug.</returns>
    private bool CanSteer(PhaseContext ctx) => !_progressPending && !ctx.Aircraft.Ground.IsImmobile;

    /// <summary>
    /// Waits out a reversal: holds the aircraft stopped and counts the time it has been stopped. False once the
    /// dwell is over, or when the move has none.
    /// </summary>
    private bool IsDwelling(PhaseContext ctx)
    {
        if (!Move.DwellBefore || (_dwellElapsedSeconds >= DwellSeconds))
        {
            return false;
        }

        PublishTugRates(ctx);
        ctx.Targets.TargetSpeed = 0;
        if (ctx.Aircraft.GroundSpeed <= TugReleasePhase.AtRestKts)
        {
            _dwellElapsedSeconds += ctx.DeltaSeconds;
        }

        return true;
    }

    /// <summary>
    /// Sets this tick's speed and steers the direction of travel by the distance physics is about to move the
    /// aircraft. That distance is <see cref="StepFt"/>'s prediction of the airspeed physics integrates this sub-tick, so
    /// the turn matches the radius over the step actually flown, speeding up or braking.
    ///
    /// <para>The speed depends on the steer angle the step implies (<see cref="MoveSpeedKts"/>), and the step on the
    /// speed, so the step is first probed at the straight-ahead speed: its turn gives the steer angle, the steer angle
    /// the main gear's speed, and the step at that speed is the one steered and flown.</para>
    ///
    /// <para>The sub-tick follows the move's fixed grid (<see cref="TugKinematics.Fly"/>): the point the grid's arcs reach
    /// after this sub-tick's travel is the target, and physics is aimed straight at it from where the aircraft stands — the
    /// push heading on a push, the nose on a pull — so the aircraft flies the planner's path whatever its sub-ticks are. The
    /// nose takes the target's tangent on a push; on a pull the move's progress keeps it. A sub-tick that would carry the
    /// move past the grid point it completes on is flown at the speed that lands it there (<see cref="LandOnEnd"/>).</para>
    /// </summary>
    private void Drive(PhaseContext ctx, PushbackPose pose)
    {
        AircraftState aircraft = ctx.Aircraft;
        PublishTugRates(ctx);
        var footprint = AircraftFootprint.FromType(aircraft.AircraftType);
        double radiusFt = TugKinematics.TurnRadiusFt(footprint, Move.Tight);
        double turnLimitKts = TurnEntryLimitKts(ctx);
        double probeStepFt = StepFt(ctx, MoveSpeedKts(ctx, pose, steerDeg: 0.0, turnLimitKts));
        double probeTurnDeg = TravelTurnDeg(pose, TugKinematics.Fly(pose, Move, _progress, radiusFt, probeStepFt).Pose.TravelTrueDeg(Move.Kind));
        double speedKts = MoveSpeedKts(ctx, pose, SteerDeg(footprint, probeTurnDeg, probeStepFt), turnLimitKts);
        double stepFt = StepFt(ctx, speedKts);
        if (!HandsOnAtSpeed && (stepFt > 0.0) && (TugKinematics.DistanceToCompletionFt(pose, Move, _progress, radiusFt, stepFt) is { } leftFt))
        {
            speedKts = LandOnEnd(ctx, leftFt);
            stepFt = leftFt;
        }

        (PushbackPose target, _, _) = TugKinematics.Fly(pose, Move, _progress, radiusFt, stepFt);
        double travelDeg = target.TravelTrueDeg(Move.Kind);
        ctx.Targets.TargetSpeed = speedKts;
        TrueHeading aim = AimAt(aircraft.Position, target.Position, travelDeg);
        double travelTurnDeg = TravelTurnDeg(pose, travelDeg);
        if (Move.Kind == PushbackLegKind.Push)
        {
            aircraft.Ground.PushbackTrueHeading = aim;
            aircraft.TrueHeading = new TrueHeading(target.NoseTrueDeg);
        }
        else
        {
            aircraft.Ground.PushbackTrueHeading = null;
            aircraft.TrueHeading = aim;
        }

        SteerTowbar(aircraft, footprint, travelTurnDeg, stepFt);
    }

    /// <summary>
    /// The heading physics moves the aircraft on to reach <paramref name="target"/>: the bearing to it, or the direction of
    /// travel when the target is no more than floating-point slack away.
    /// </summary>
    private static TrueHeading AimAt(LatLon from, LatLon target, double travelDeg) =>
        (FeetBetween(from, target) > AimSlackFt) ? new TrueHeading(GeoMath.BearingTo(from, target)) : new TrueHeading(travelDeg);

    /// <summary>
    /// Sets the speed that lands this sub-tick's step exactly on the grid point the move completes on,
    /// <paramref name="leftFt"/> away, and returns it: physics moves the aircraft at the airspeed it finds, so the airspeed is
    /// set to it as well as the target. Only a move that ends at a standstill lands (one that runs on carries the rest of
    /// its sub-tick into the next move, <see cref="HandOnTheGrid"/>), and it reaches its end at the final-approach crawl, so
    /// the landing sub-tick costs no visible change of pace and no position snap.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="leftFt">How far the move has left to its end, feet; no more than the step physics would fly.</param>
    /// <returns>The landing speed, knots.</returns>
    private static double LandOnEnd(PhaseContext ctx, double leftFt)
    {
        double landingKts = leftFt / (FtPerSecPerKt * ctx.DeltaSeconds);
        ctx.Aircraft.IndicatedAirspeed = landingKts;
        return landingKts;
    }

    /// <summary>
    /// Hands the grid on to the next tug move when this one runs on into it at speed: the next move begins its grid on this
    /// one's end — the grid point the planner ends it on — and flies the part of this sub-tick's travel that went past it
    /// (<paramref name="carryFt"/>) on its own grid, so the tow runs through the boundary at speed with no position snap.
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <param name="end">This move's end on its grid.</param>
    /// <param name="carryFt">This sub-tick's travel past the end, feet.</param>
    private void HandOnTheGrid(AircraftState aircraft, PushbackPose end, double carryFt)
    {
        if (HandsOnAtSpeed && (aircraft.Phases is { } phases) && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) is PushbackPhase next))
        {
            next._handOff = new TugHandOff(end, carryFt);
        }
    }

    /// <summary>
    /// Points the towbar for the step just flown — <see cref="AircraftGroundOps.TowbarTrueHeading"/>, the direction
    /// from the nose gear out along the towbar to the tug — off the nose heading this tick was driven to.
    ///
    /// <para>The tow is a bicycle on the wheelbase <c>L</c>: the type's FAA figure, or the same fallback
    /// <see cref="TugKinematics.TurnRadiusFt"/> uses for a type that has none. The step turned the direction of travel
    /// by <c>Δψ</c> over its length, and the nose turns with it the same way on both kinds, so the path's curvature is
    /// <c>κ = Δψ / step</c> and the nose gear stands <c>δ = atan(L·κ)</c> off the fuselage axis.</para>
    ///
    /// <para>Which side of the axis the tug is on is the kinds' difference. On a pull, turning right steers the nose
    /// gear right and the tug sits ahead and to the right: <c>nose + δ</c>. On a push the nose gear is travelling
    /// backwards — its velocity in the fuselage frame is <c>(−v, ωL)</c> — so its wheel line lies
    /// <c>−atan(ωL / v)</c> off the axis: a nose yawing right means the tug has swung to the aircraft's <em>left</em>,
    /// at <c>nose − δ</c>.</para>
    ///
    /// <para>A step of no length leaves the towbar where it stood: a dwell, a controller hold and a standstill neither
    /// move the aircraft nor straighten the tug.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft under tow, with this tick's nose heading already set.</param>
    /// <param name="footprint">The towed aircraft's dimensions, for its wheelbase.</param>
    /// <param name="travelTurnDeg">How far the step turned the direction of travel, degrees, positive clockwise.</param>
    /// <param name="stepFt">The step's length, feet.</param>
    private void SteerTowbar(AircraftState aircraft, AircraftFootprint footprint, double travelTurnDeg, double stepFt)
    {
        if (stepFt <= 0.0)
        {
            return;
        }

        double steerDeg = SteerDeg(footprint, travelTurnDeg, stepFt);
        double towbarSide = Move.Kind == PushbackLegKind.Push ? -1.0 : 1.0;
        aircraft.Ground.TowbarTrueHeading = new TrueHeading(aircraft.TrueHeading.Degrees + (towbarSide * steerDeg));
    }

    /// <summary>
    /// The nose-gear steer angle a step implies, degrees off the fuselage axis, positive when the travel turns
    /// clockwise: <c>δ = atan(L·κ)</c> on the bicycle model <see cref="SteerTowbar"/> describes. Zero for a step of no
    /// length.
    /// </summary>
    /// <param name="footprint">The towed aircraft's dimensions, for its wheelbase.</param>
    /// <param name="travelTurnDeg">How far the step turns the direction of travel, degrees, positive clockwise.</param>
    /// <param name="stepFt">The step's length, feet.</param>
    /// <returns>The steer angle, degrees.</returns>
    private static double SteerDeg(AircraftFootprint footprint, double travelTurnDeg, double stepFt)
    {
        if (stepFt <= 0.0)
        {
            return 0.0;
        }

        double wheelbaseFt =
            (footprint.WheelbaseFt is { } recorded && (recorded > 0.0)) ? recorded : TugKinematics.TurnRadiusFt(footprint, tight: false);
        double curvaturePerFt = (travelTurnDeg / RadToDeg) / stepFt;
        return Math.Atan(wheelbaseFt * curvaturePerFt) * RadToDeg;
    }

    /// <summary>
    /// How far a step onto <paramref name="travelDeg"/> turns the move's direction of travel from where its grid has it
    /// (<see cref="TugMoveProgress.TravelTrueDeg"/>, else the pose's), degrees, positive clockwise.
    /// </summary>
    private double TravelTurnDeg(PushbackPose pose, double travelDeg) =>
        new TrueHeading(_progress.TravelTrueDeg ?? pose.TravelTrueDeg(Move.Kind)).SignedAngleTo(new TrueHeading(travelDeg));

    /// <summary>
    /// The distance physics will move the aircraft this sub-tick: the airspeed after this sub-tick's tow acceleration
    /// or braking toward the target, clamped to the speed limit; zero at rest.
    ///
    /// <para>Physics moves the airspeed toward the target before it moves the aircraft (<c>FlightPhysics.UpdateSpeed</c>
    /// then <c>UpdatePosition</c>), at <see cref="CategoryPerformance.TugAccelRate"/> or
    /// <see cref="CategoryPerformance.TugDecelRate"/> as <see cref="PublishTugRates"/> published them. A step taken at any
    /// other speed misjudges the turn: too short and the aircraft drifts wide of its plan (the old
    /// <c>min(current, target)</c> on every braking step), too long and it turns tighter than the radius.</para>
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="targetKts">The speed this step is aimed at, knots.</param>
    /// <returns>The step's length, feet.</returns>
    private static double StepFt(PhaseContext ctx, double targetKts) => StepSpeedKts(ctx, targetKts) * FtPerSecPerKt * ctx.DeltaSeconds;

    /// <summary>
    /// The airspeed physics will move the aircraft at this sub-tick, knots: the airspeed after this sub-tick's tow
    /// acceleration or braking toward the target, clamped to the speed limit; zero at rest (<see cref="StepFt"/>).
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="targetKts">The speed this step is aimed at, knots.</param>
    /// <returns>The sub-tick's airspeed, knots.</returns>
    private static double StepSpeedKts(PhaseContext ctx, double targetKts)
    {
        AircraftState aircraft = ctx.Aircraft;
        double limitKts = aircraft.Ground.SpeedLimit ?? double.PositiveInfinity;
        double goalKts = Math.Min(targetKts, limitKts);
        double speedKts = aircraft.IndicatedAirspeed;
        double accelKts = CategoryPerformance.TugAccelRate(ctx.Category) * ctx.DeltaSeconds;
        double decelKts = CategoryPerformance.TugDecelRate(ctx.Category) * ctx.DeltaSeconds;
        if (goalKts > speedKts)
        {
            speedKts = Math.Min(goalKts, speedKts + accelKts);
        }
        else
        {
            speedKts = Math.Max(goalKts, speedKts - decelKts);
        }

        speedKts = Math.Min(speedKts, limitKts);
        return Math.Max(0.0, speedKts);
    }

    /// <summary>
    /// The main gear's speed this tick. The tug holds the push speed through straights and turns alike, or the
    /// alignment creep once a creep move is within <see cref="AlignCreepFt"/> of its end; the main gear — the point the
    /// move steers and physics moves — runs at that times <c>cos δ</c>, <c>δ</c> the nose-gear steer angle
    /// (<see cref="SteerDeg"/>): on the bicycle model the nose gear, and the tug on its towbar, travel faster than the
    /// main gear by <c>1 / cos δ</c>, so a B738 on a routine turn (δ = 45°) moves its main gear at 3.5 kt and on a tight
    /// one (δ = 67.5°) at 1.9 kt while the tug keeps 5 kt. The gear speed is braked onto the alignment creep ahead of
    /// that stretch and, on a move that ends at a standstill, onto <see cref="FinalApproachKts"/> for the last
    /// <see cref="FinalApproachFt"/> before the planned end; both curves bound the gear speed from above, unscaled.
    /// Both approaches are <see cref="BrakeCurveKts"/>, so the tug arrives at the speed it needs instead of dropping
    /// onto it at the boundary. A move that continues into the next one takes no end-of-move curve: it is not stopping
    /// there, and the crawl would restart the whole tow from walking pace at every boundary.
    ///
    /// <para>The gear is also braked ahead of the next turn onto that turn's own gear speed
    /// (<paramref name="turnLimitKts"/>, <see cref="TurnEntryLimitKts(PhaseContext)"/>), since a turn takes its full
    /// steer angle on its first step while the towbar sheds speed only at
    /// <see cref="CategoryPerformance.TugDecelRate"/>.</para>
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="pose">The live pose.</param>
    /// <param name="steerDeg">The nose-gear steer angle this tick's step implies, degrees; zero straight ahead.</param>
    /// <param name="turnLimitKts">This step's turn-entry braking limit on the main gear, knots, computed once per step.</param>
    private double MoveSpeedKts(PhaseContext ctx, PushbackPose pose, double steerDeg, double turnLimitKts)
    {
        double remainingFt = FeetBetween(pose.Position, PlannedEnd);
        double speedKts = Math.Min(GearSpeedKts(BaseSpeedKts(ctx.Category, remainingFt), steerDeg), turnLimitKts);
        double decelKtPerSec = CategoryPerformance.TugDecelRate(ctx.Category);
        if (Move.Creep)
        {
            speedKts = Math.Min(
                speedKts,
                BrakeCurveKts(remainingFt - AlignCreepFt, CategoryPerformance.PushbackAlignSpeed(ctx.Category), decelKtPerSec)
            );
        }

        return ContinuesIntoNextMove ? speedKts : Math.Min(speedKts, BrakeCurveKts(remainingFt - FinalApproachFt, FinalApproachKts, decelKtPerSec));
    }

    /// <summary>
    /// The highest main-gear speed from which the tug still brakes, at <see cref="CategoryPerformance.TugDecelRate"/>,
    /// onto the gear speed of every planned turning step ahead (<c>PushbackSpeed · cos δ</c>, <c>δ</c> that step's
    /// steer angle, at least <see cref="TurnEntrySteerDeg"/>) by the time it reaches it: the lowest
    /// <see cref="BrakeCurveKts"/> to each such step less one sub-tick of travel at the present speed, since the speed
    /// commanded now holds for the whole sub-tick. Taking every turning step, not only the first, also brakes for a
    /// steer angle that rises inside a turn. The path is the rest of this move and, when the tug runs on, the moves it
    /// runs on into (the same span the conflict detector sweeps), so a turn just past the boundary is braked for in
    /// time. Unbounded when no turn lies ahead.
    ///
    /// <para>The deceleration is never raised to meet a turn found late: the tug enters it a little fast instead.</para>
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <returns>The turn-entry braking limit on the main gear, knots.</returns>
    private double TurnEntryLimitKts(PhaseContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft;
        IReadOnlyList<TugMove> continuation = ContinuesIntoNextMove ? RunContinuation(aircraft) : [];
        return TurnEntryLimitKts(ctx, RemainingPath(aircraft, continuation), AircraftFootprint.FromType(aircraft.AircraftType));
    }

    /// <summary>
    /// <see cref="TurnEntryLimitKts(PhaseContext)"/> over <paramref name="path"/>. The step from the live pose onto the
    /// first simulated sample is skipped: that sample can lie a fraction of a foot ahead with a nose off by the flown
    /// path's own deviation, which reads as a steep steer angle that is not on the plan.
    /// </summary>
    /// <param name="ctx">The phase context.</param>
    /// <param name="path">A <see cref="RemainingPath"/>, the live pose first.</param>
    /// <param name="footprint">The towed aircraft's dimensions, for its wheelbase.</param>
    /// <returns>The turn-entry braking limit on the main gear, knots.</returns>
    private static double TurnEntryLimitKts(PhaseContext ctx, IReadOnlyList<(PushbackPose Pose, double AlongFt)> path, AircraftFootprint footprint)
    {
        double speedKts = ctx.Aircraft.IndicatedAirspeed;
        double decelKtPerSec = CategoryPerformance.TugDecelRate(ctx.Category);
        double paceKts = CategoryPerformance.PushbackSpeed(ctx.Category);
        double leadFt = speedKts * FtPerSecPerKt * ctx.DeltaSeconds;

        // Past the distance the tug needs to brake from its present speed to rest, no turning step can bind this sub-tick.
        double scanFt = (speedKts * speedKts * FtPerSecPerKt / (2.0 * decelKtPerSec)) + leadFt;
        double limitKts = double.PositiveInfinity;
        for (int i = 2; (i < path.Count) && (path[i - 1].AlongFt <= scanFt); i++)
        {
            (PushbackPose fromPose, double fromFt) = path[i - 1];
            double turnDeg = new TrueHeading(fromPose.NoseTrueDeg).SignedAngleTo(new TrueHeading(path[i].Pose.NoseTrueDeg));
            double steerDeg = Math.Abs(SteerDeg(footprint, turnDeg, path[i].AlongFt - fromFt));
            if (steerDeg >= TurnEntrySteerDeg)
            {
                limitKts = Math.Min(limitKts, BrakeCurveKts(fromFt - leadFt, GearSpeedKts(paceKts, steerDeg), decelKtPerSec));
            }
        }

        return limitKts;
    }

    /// <summary>
    /// The rest of the run the tug goes straight on into after the move it is flying: the moves of the
    /// <see cref="PushbackPhase"/>s queued behind the current one, up to but not including the first that dwells. Both
    /// this phase's turn-entry brake (<see cref="TurnEntryLimitKts(PhaseContext)"/>) and
    /// <see cref="GroundConflictDetector"/>'s outline sweep read the run from here.
    ///
    /// <para>A dwell is a full stop — the plan reverses there (AC 00-65A §11.17) — so nothing past it needs braking for
    /// yet. The run also ends at the terminus phase, which is not a tug move.</para>
    ///
    /// <para>Nothing queued behind the current phase is ever complete — <c>PhaseList</c> marks a phase Completed as it
    /// leaves it and only then advances, so everything past <c>CurrentIndex</c> is still pending — and skipping such an
    /// entry would step the walk over the dwell that ends the run rather than stopping at it.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft whose current phase is a tug move.</param>
    /// <returns>The continuing moves, in order; empty when the run ends with the current move.</returns>
    internal static IReadOnlyList<TugMove> RunContinuation(AircraftState aircraft)
    {
        if (aircraft.Phases is not { } phases)
        {
            return [];
        }

        var moves = new List<TugMove>();
        for (int i = phases.CurrentIndex + 1; i < phases.Phases.Count; i++)
        {
            if ((phases.Phases[i] is not PushbackPhase queued) || queued.Move.DwellBefore)
            {
                break;
            }

            moves.Add(queued.Move);
        }

        return moves;
    }

    /// <summary>
    /// The speed this move commands from where the aircraft stands, knots: <see cref="CategoryPerformance.PushbackSpeed"/>,
    /// or <see cref="CategoryPerformance.PushbackAlignSpeed"/> once a creep move is inside <see cref="AlignCreepFt"/> of
    /// its end. The stop curves <see cref="MoveSpeedKts"/> lays over it only ever lower it, so this is the pace the move
    /// is asking for right now.
    ///
    /// <para><see cref="GroundConflictDetector"/> reads it, as the gear speed <see cref="CommandedGearSpeedKts"/> derives from
    /// it, to tell a tow that is slowing for a neighbour from one running
    /// at its commanded pace: a limit at or above this is not slowing the move at all, and a creep move's last stretch is
    /// commanded well under the push speed.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>The speed the move commands from the live pose, knots.</returns>
    public double CommandedSpeedKts(AircraftState aircraft) =>
        BaseSpeedKts(AircraftCategorization.Categorize(aircraft.AircraftType), FeetBetween(aircraft.Position, PlannedEnd));

    /// <summary>
    /// The main-gear speed this move commands from where the aircraft stands, knots: the tug's pace
    /// (<see cref="CommandedSpeedKts"/>) times <c>cos δ</c>, <c>δ</c> the nose-gear steer angle, which the towbar shows as
    /// its angle off the nose (<see cref="AircraftGroundOps.TowbarTrueHeading"/>; straight ahead, <c>δ = 0</c>, when no
    /// towbar direction is set yet). Mid-turn the gear runs slower than the tug.
    ///
    /// <para><see cref="GroundConflictDetector"/> compares an outline limit, which caps the main gear, with this: a limit
    /// at or above it is not slowing the tow.</para>
    /// </summary>
    /// <param name="aircraft">The aircraft this phase is driving.</param>
    /// <returns>The main-gear speed the move commands from the live pose, knots.</returns>
    public double CommandedGearSpeedKts(AircraftState aircraft)
    {
        double steerDeg = aircraft.Ground.TowbarTrueHeading is { } towbar ? aircraft.TrueHeading.AbsAngleTo(towbar) : 0.0;
        return GearSpeedKts(CommandedSpeedKts(aircraft), steerDeg);
    }

    /// <summary>
    /// The main gear's speed for a tug pace and a nose-gear steer angle, knots: <c>pace · cos δ</c>. On the bicycle model
    /// the nose gear, and the tug on its towbar, run faster than the main gear by <c>1 / cos δ</c>.
    /// </summary>
    /// <param name="tugPaceKts">The tug's speed, knots.</param>
    /// <param name="steerDeg">The nose-gear steer angle off the fuselage axis, degrees.</param>
    /// <returns>The main-gear speed, knots.</returns>
    private static double GearSpeedKts(double tugPaceKts, double steerDeg) => tugPaceKts * Math.Cos(steerDeg / RadToDeg);

    /// <summary>The push speed, or a creep move's alignment speed once it is within <see cref="AlignCreepFt"/> of its end.</summary>
    private double BaseSpeedKts(AircraftCategory category, double remainingFt) =>
        (Move.Creep && (remainingFt <= AlignCreepFt))
            ? CategoryPerformance.PushbackAlignSpeed(category)
            : CategoryPerformance.PushbackSpeed(category);

    /// <summary>
    /// The speed a tug braking at <paramref name="decelKtPerSec"/> may hold <paramref name="distanceFt"/> before a
    /// point it has to be down to <paramref name="endSpeedKts"/> at: v = sqrt(v_end² + 2·a·d), the distance
    /// converted from feet to knot-seconds. At or past the point it is the end speed itself.
    /// </summary>
    /// <param name="distanceFt">Distance still to run before the point, feet; at or below zero gives the end speed.</param>
    /// <param name="endSpeedKts">The speed to arrive at, knots.</param>
    /// <param name="decelKtPerSec">The braking rate, knots per second.</param>
    /// <returns>The highest speed that still arrives at <paramref name="endSpeedKts"/>, knots.</returns>
    private static double BrakeCurveKts(double distanceFt, double endSpeedKts, double decelKtPerSec) =>
        Math.Sqrt((endSpeedKts * endSpeedKts) + (2.0 * decelKtPerSec * Math.Max(0.0, distanceFt) / FtPerSecPerKt));

    /// <summary>
    /// Finishes a restore from a snapshot written before tug moves existed, now that the live pose is known:
    /// restarts the move from here, works out how much of a simple push is still owed, and replaces a provisional
    /// planned end with a simulation of the move from here.
    /// </summary>
    private void ResolvePending(AircraftState aircraft, PushbackPose pose)
    {
        var footprint = AircraftFootprint.FromType(aircraft.AircraftType);
        if (_pendingPushedFrom is { } pushedFrom)
        {
            double pushedFt = IsUnset(pushedFrom) ? 0.0 : FeetBetween(pushedFrom, pose.Position);
            _move = TugMove.Straight(Move.Kind, Math.Max(0.0, TugMovePlanner.SimplePushbackFt(footprint) - pushedFt));
            _pendingPushedFrom = null;
        }

        _progress = TugMoveProgress.Begin(pose, Move);
        _lastPosition = pose.Position;
        _movePathCache.Invalidate();
        _runPathCache.Invalidate();
        if (Move.Shape is TugMoveShape.Straight or TugMoveShape.TurnTo)
        {
            _plannedEnd = TugKinematics.Simulate(pose, [Move], footprint, TugMovePlanner.StepFt).End.Position;
        }

        _progressPending = false;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PushResumedAPreTugMove(aircraft.Callsign, Move.Kind, Move.Shape, Move.StraightDistanceFt, PlannedEnd.Lat, PlannedEnd.Lon);
        }
    }

    private void TraceProgress(PhaseContext ctx)
    {
        _timeSinceLastLog += ctx.DeltaSeconds;
        if (_timeSinceLastLog < LogIntervalSeconds)
        {
            return;
        }

        _timeSinceLastLog = 0;
        AircraftState aircraft = ctx.Aircraft;
        if (Log.IsEnabled(LogLevel.Trace))
        {
            Log.PushMovedFtGsKtsPushHdg(
                aircraft.Callsign,
                Move.Kind,
                Move.Shape,
                _progress.DistanceFt,
                aircraft.GroundSpeed,
                aircraft.Ground.PushbackTrueHeading?.Degrees ?? 0,
                aircraft.TrueHeading.Degrees,
                FeetBetween(aircraft.Position, PlannedEnd)
            );
        }
    }

    /// <summary>
    /// The live pose: the aircraft's position and nose, except that a pull that has begun turns on the direction of travel
    /// its grid has reached (<see cref="TugMoveProgress.TravelTrueDeg"/>), since its nose is aimed along the sub-tick's chord.
    /// </summary>
    private PushbackPose PoseOf(AircraftState aircraft) =>
        (Move.Kind == PushbackLegKind.Pull) && (_progress.TravelTrueDeg is { } travelDeg)
            ? new(aircraft.Position, travelDeg)
            : new(aircraft.Position, aircraft.TrueHeading.Degrees);

    private static double FeetBetween(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>
    /// How far physics moved the aircraft between two sub-ticks, feet, measured on the flat earth it moves on
    /// (<see cref="FlatNmPerDegLat"/>, east-west scaled by the cosine of the start's latitude) — the measure the planner's steps
    /// are counted in, so a move's progress, a straight's distance and the step that lands on the end agree with the plan.
    /// A great-circle distance (<see cref="FeetBetween"/>) reads the same move about 0.07% longer.
    /// </summary>
    private static double TravelledFt(LatLon from, LatLon to)
    {
        double northNm = (to.Lat - from.Lat) * FlatNmPerDegLat;
        double eastNm = (to.Lon - from.Lon) * FlatNmPerDegLat * Math.Cos(from.Lat * Math.PI / 180.0);
        return Math.Sqrt((northNm * northNm) + (eastNm * eastNm)) * GeoMath.FeetPerNm;
    }

    /// <summary>A pre-tug-move snapshot recorded a start of (0, 0) for a pushback that had not started.</summary>
    private static bool IsUnset(LatLon position) => (position.Lat == 0.0) && (position.Lon == 0.0);

    public override PhaseDto ToSnapshot() =>
        new PushbackPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = SnapshotRequirements(),
            Kind = Move.Kind,
            Shape = Move.Shape,
            StraightDistanceFt = Move.StraightDistanceFt,
            PointLatitude = Move.Point.Lat,
            PointLongitude = Move.Point.Lon,
            LineTravelTrueDeg = Move.LineTravelTrueDeg,
            StopAtLatitude = Move.StopAt?.Lat,
            StopAtLongitude = Move.StopAt?.Lon,
            FacingTrueDeg = Move.FacingTrueDeg,
            Tight = Move.Tight,
            Creep = Move.Creep,
            DwellBefore = Move.DwellBefore,
            StartsAtStand = StartsAtStand,
            ContinuesIntoNextMove = ContinuesIntoNextMove,
            ContinuesStandPushOff = ContinuesStandPushOff,
            IsLastMove = IsLastMove,
            EndTaxiway = EndTaxiway,
            KeptPlan = KeptPlan,
            PlannedEndLatitude = PlannedEnd.Lat,
            PlannedEndLongitude = PlannedEnd.Lon,
            AmendmentGoalKind = Amendment?.GoalKind,
            AmendmentNodeId = Amendment?.NodeId,
            AmendmentTaxiway = Amendment?.TaxiwayName,
            AmendmentStandLatitude = Amendment?.StandStart.Position.Lat,
            AmendmentStandLongitude = Amendment?.StandStart.Position.Lon,
            AmendmentStandNoseTrueDeg = Amendment?.StandStart.NoseTrueDeg,
            ProgressStartLatitude = _progress.Start.Lat,
            ProgressStartLongitude = _progress.Start.Lon,
            ProgressStartTravelTrueDeg = _progress.StartTravelTrueDeg,
            ProgressDistanceFt = _progress.DistanceFt,
            ProgressCaptured = _progress.Captured,
            ProgressMaxTravelDeviationDeg = _progress.MaxTravelDeviationDeg,
            ProgressTravelTrueDeg = _progress.TravelTrueDeg,
            HandOff = _handOff is { } handOff
                ? new TugHandOffDto
                {
                    Latitude = handOff.Start.Position.Lat,
                    Longitude = handOff.Start.Position.Lon,
                    NoseTrueDeg = handOff.Start.NoseTrueDeg,
                    CarryFt = handOff.CarryFt,
                }
                : null,
            ProgressGridStep = _progress.Step is { } step ? GridStepDto(step) : null,
            LastLatitude = _lastPosition.Lat,
            LastLongitude = _lastPosition.Lon,
            DwellElapsedSeconds = _dwellElapsedSeconds,
            TimeSinceLastLog = _timeSinceLastLog,
            ProgressPending = _progressPending,
            PendingPushedFromLatitude = _pendingPushedFrom?.Lat,
            PendingPushedFromLongitude = _pendingPushedFrom?.Lon,
            ParkingSpotOnFirstMove = ParkingSpotOnFirstMove is { } change ? new ParkingSpotChangeDto { StandName = change.StandName } : null,
            MovePathAnchor = _movePathCache.ToSnapshot(),
            RunPathAnchor = _runPathCache.ToSnapshot(),
        };

    public static PushbackPhase FromSnapshot(PushbackPhaseDto dto)
    {
        PushbackPhase phase = dto.Shape is { } shape ? FromMoveSnapshot(dto, shape) : FromLegacySnapshot(dto);
        phase._timeSinceLastLog = dto.TimeSinceLastLog;
        phase.Status = (PhaseStatus)dto.Status;
        phase.ElapsedSeconds = dto.ElapsedSeconds;
        phase.RestoreRequirements(dto.Requirements);
        return phase;
    }

    private static PushbackPhase FromMoveSnapshot(PushbackPhaseDto dto, TugMoveShape shape)
    {
        TugMove move = MoveFromSnapshot(
            new TugMoveDto
            {
                Kind = dto.Kind,
                Shape = shape,
                StraightDistanceFt = dto.StraightDistanceFt,
                PointLatitude = dto.PointLatitude,
                PointLongitude = dto.PointLongitude,
                LineTravelTrueDeg = dto.LineTravelTrueDeg,
                StopAtLatitude = dto.StopAtLatitude,
                StopAtLongitude = dto.StopAtLongitude,
                FacingTrueDeg = dto.FacingTrueDeg,
                Tight = dto.Tight,
                Creep = dto.Creep,
                DwellBefore = dto.DwellBefore,
            }
        );

        var phase = new PushbackPhase
        {
            Move = move,
            PlannedEnd = new LatLon(dto.PlannedEndLatitude, dto.PlannedEndLongitude),
            StartsAtStand = dto.StartsAtStand,
            ContinuesIntoNextMove = dto.ContinuesIntoNextMove,
            ContinuesStandPushOff = dto.ContinuesStandPushOff,
            IsLastMove = dto.IsLastMove,
            EndTaxiway = dto.EndTaxiway,
            KeptPlan = dto.KeptPlan,
            Amendment = AmendmentFromSnapshot(dto),
            ParkingSpotOnFirstMove = dto.ParkingSpotOnFirstMove is { } spot ? new ParkingSpotChange(spot.StandName) : null,
            _progress = new TugMoveProgress(
                new LatLon(dto.ProgressStartLatitude, dto.ProgressStartLongitude),
                dto.ProgressStartTravelTrueDeg,
                dto.ProgressDistanceFt,
                dto.ProgressCaptured,
                dto.ProgressMaxTravelDeviationDeg,
                dto.ProgressTravelTrueDeg,
                dto.ProgressGridStep is { } step ? GridStepFromSnapshot(step) : null
            ),
            _handOff = dto.HandOff is { } handOff
                ? new TugHandOff(new PushbackPose(new LatLon(handOff.Latitude, handOff.Longitude), handOff.NoseTrueDeg), handOff.CarryFt)
                : null,
            _lastPosition = new LatLon(dto.LastLatitude, dto.LastLongitude),
            _dwellElapsedSeconds = dto.DwellElapsedSeconds,
            _progressPending = dto.ProgressPending,
            _pendingPushedFrom = (dto.PendingPushedFromLatitude, dto.PendingPushedFromLongitude) is ({ } fromLat, { } fromLon)
                ? new LatLon(fromLat, fromLon)
                : null,
        };
        phase._movePathCache.PendingAnchor = AnchorFromSnapshot(dto.MovePathAnchor);
        phase._runPathCache.PendingAnchor = AnchorFromSnapshot(dto.RunPathAnchor);
        return phase;
    }

    private static TugGridStepDto GridStepDto(TugGridStep step) =>
        new()
        {
            FromLatitude = step.From.Position.Lat,
            FromLongitude = step.From.Position.Lon,
            FromNoseTrueDeg = step.From.NoseTrueDeg,
            ToTravelTrueDeg = step.ToTravelTrueDeg,
            LengthFt = step.LengthFt,
            DoneFt = step.DoneFt,
            StartDistanceFt = step.StartDistanceFt,
        };

    private static TugGridStep GridStepFromSnapshot(TugGridStepDto dto) =>
        new(
            new PushbackPose(new LatLon(dto.FromLatitude, dto.FromLongitude), dto.FromNoseTrueDeg),
            dto.ToTravelTrueDeg,
            dto.LengthFt,
            dto.DoneFt,
            dto.StartDistanceFt
        );

    private static PathAnchor? AnchorFromSnapshot(RemainingPathAnchorDto? dto) =>
        dto is null
            ? null
            : new PathAnchor(
                new PushbackPose(new LatLon(dto.Latitude, dto.Longitude), dto.NoseTrueDeg),
                dto.ProgressFt,
                [.. dto.Continuation.Select(MoveFromSnapshot)]
            );

    private static TugMoveDto MoveDto(TugMove move) =>
        new()
        {
            Kind = move.Kind,
            Shape = move.Shape,
            StraightDistanceFt = move.StraightDistanceFt,
            PointLatitude = move.Point.Lat,
            PointLongitude = move.Point.Lon,
            LineTravelTrueDeg = move.LineTravelTrueDeg,
            StopAtLatitude = move.StopAt?.Lat,
            StopAtLongitude = move.StopAt?.Lon,
            FacingTrueDeg = move.FacingTrueDeg,
            Tight = move.Tight,
            Creep = move.Creep,
            DwellBefore = move.DwellBefore,
        };

    /// <summary>
    /// A snapshotted move through its shape factory, its flags set with <c>with</c>: the one builder for a restored phase's move
    /// and for its path anchors' continuation moves, so the anchor's by-value comparison sees both built alike.
    /// </summary>
    private static TugMove MoveFromSnapshot(TugMoveDto dto)
    {
        var point = new LatLon(dto.PointLatitude, dto.PointLongitude);
        LatLon? stopAt = (dto.StopAtLatitude, dto.StopAtLongitude) is ({ } stopLat, { } stopLon) ? new LatLon(stopLat, stopLon) : null;
        TugMove move = dto.Shape switch
        {
            TugMoveShape.Straight => TugMove.Straight(dto.Kind, dto.StraightDistanceFt),
            TugMoveShape.ToPoint => TugMove.ToPoint(dto.Kind, point),
            TugMoveShape.ViaLine => TugMove.ViaLine(dto.Kind, point, dto.LineTravelTrueDeg, stopAt),
            TugMoveShape.TurnTo => TugMove.TurnTo(dto.Kind, dto.FacingTrueDeg),
            _ => throw new InvalidOperationException($"Unknown tug move shape {dto.Shape} in a pushback snapshot"),
        };
        return move with { Tight = dto.Tight, Creep = dto.Creep, DwellBefore = dto.DwellBefore };
    }

    private static TugAmendment? AmendmentFromSnapshot(PushbackPhaseDto dto)
    {
        if (
            (dto.AmendmentGoalKind is not { } kind)
            || (dto.AmendmentStandLatitude is not { } lat)
            || (dto.AmendmentStandLongitude is not { } lon)
            || (dto.AmendmentStandNoseTrueDeg is not { } nose)
        )
        {
            return null;
        }

        return new TugAmendment(kind, dto.AmendmentNodeId, dto.AmendmentTaxiway, new PushbackPose(new LatLon(lat, lon), nose));
    }

    /// <summary>
    /// Restores a pushback written before tug moves existed as the equivalent move, finished on the first tick from
    /// the live pose. A push with a target is a move onto it (<see cref="LegacyTargetedMove"/>); a facing alone is a
    /// turn; neither is a straight push for the clearance still owed. The planned end of the last two is provisional
    /// until the first tick simulates the move from where the aircraft is.
    /// </summary>
    private static PushbackPhase FromLegacySnapshot(PushbackPhaseDto dto)
    {
        var start = new LatLon(dto.LegacyStartLat ?? 0.0, dto.LegacyStartLon ?? 0.0);
        LatLon? target = LegacyPoint(dto.LegacyTargetLatitude, dto.LegacyTargetLongitude);
        bool owesClearance = (target is null) && (dto.LegacyTargetHeading is null);
        (TugMove? move, LatLon plannedEnd) = target is { } point
            ? LegacyTargetedMove(dto, point)
            : (LegacyUntargetedMove(dto.LegacyTargetHeading), start);

        // A pre-tug-move snapshot carries a single pushback, never a chain, so it always ends at a standstill and
        // nothing was ever flown through from a push-off.
        var phase = new PushbackPhase
        {
            Move = move,
            PlannedEnd = plannedEnd,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
            _progressPending = true,
            _pendingPushedFrom = owesClearance ? start : null,
        };
        return phase;
    }

    /// <summary>
    /// A pre-tug-move pushback with a target: one that had reached it completes on its first tick; one pulling
    /// forward onto a spot creeps along the spot's line onto the rest point; otherwise a line capture along the
    /// facing ending on the target, or a to-point with no facing. A pull-forward still pending behind the target is
    /// dropped, so the aircraft stops at the staging point.
    /// </summary>
    private static (TugMove Move, LatLon PlannedEnd) LegacyTargetedMove(PushbackPhaseDto dto, LatLon target)
    {
        PushbackLegKind kind = dto.Kind;
        LatLon? pullForward = LegacyPoint(dto.LegacyPullForwardLatitude, dto.LegacyPullForwardLongitude);
        if (dto.LegacyReachedTarget == true)
        {
            return (TugMove.Straight(kind, 0.0), target);
        }

        if ((dto.LegacyPullingForward == true) && (pullForward is { } rest))
        {
            return (LegacyMoveOnto(PushbackLegKind.Pull, rest, dto.LegacyTargetHeading) with { Creep = true }, rest);
        }

        if (pullForward is not null)
        {
            Log.PushRestoringAPreTugMove(target.Lat, target.Lon);
        }

        return (LegacyMoveOnto(kind, target, dto.LegacyTargetHeading), target);
    }

    /// <summary>A capture of the line through the point along the nose heading, stopping on it; a to-point without one.</summary>
    private static TugMove LegacyMoveOnto(PushbackLegKind kind, LatLon point, double? noseTrueDeg) =>
        noseTrueDeg is { } nose ? TugMove.ViaLine(kind, point, PushbackPose.FlipForKind(nose, kind), point) : TugMove.ToPoint(kind, point);

    /// <summary>
    /// A pre-tug-move pushback with no target: a push turning onto its facing, or a straight push whose distance the
    /// first tick works out from how far the push had already gone.
    /// </summary>
    private static TugMove LegacyUntargetedMove(double? facingTrueDeg) =>
        facingTrueDeg is { } facing ? TugMove.TurnTo(PushbackLegKind.Push, facing) : TugMove.Straight(PushbackLegKind.Push, 0.0);

    private static LatLon? LegacyPoint(double? lat, double? lon) => (lat, lon) is ({ } a, { } b) ? new LatLon(a, b) : null;
}

/// <summary>
/// Why a tow keeps its plan against a mid-push facing change (<see cref="PushbackPhase.KeptPlan"/>), so the refusal
/// can name it; <see cref="None"/> when the plan may be amended.
/// </summary>
public enum PushPlanKind
{
    /// <summary>The plan may be amended.</summary>
    None,

    /// <summary>A leg forced to <c>/PUSH</c> or <c>/PULL</c>.</summary>
    Forced,

    /// <summary>A push to a marked point (a free pose).</summary>
    FreePose,

    /// <summary>A push past a point (<c>PUSHP</c>).</summary>
    PushPast,
}

/// <summary>
/// The stand a tow off a stand records the aircraft at once it first moves (<see cref="PushbackPhase.ParkingSpotOnFirstMove"/>):
/// the terminus stand's name, or null when the tow ends anywhere but a stand.
/// </summary>
/// <param name="StandName">The stand's name, or null for none.</param>
public sealed record ParkingSpotChange(string? StandName);

internal static partial class PushbackPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Push] {Callsign}: {Kind} {Shape} finished short beside {Blocker} after {DistanceFt:F1} ft, {OffEndFt:F2} ft off the planned end"
    )]
    internal static partial void PushFinishedShortBesideAfterFt(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        TugMoveShape shape,
        string blocker,
        double distanceFt,
        double offEndFt
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Push] {Callsign}: restored path anchor dropped, continuation changed ({Stored} vs {Live} moves)"
    )]
    internal static partial void PushRestoredPathAnchorDroppedContinuation(this ILogger logger, string callsign, int stored, int live);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Push] {Callsign}: started {Kind} {Shape} (tight={Tight}, creep={Creep}, dwell={Dwell}, stand={Stand}), nose={Nose:F1}, "
            + "plannedEnd=({EndLat:F6},{EndLon:F6}), pos=({Lat:F6},{Lon:F6})"
    )]
    internal static partial void PushStartedTightCreepDwellStand(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        TugMoveShape shape,
        bool tight,
        bool creep,
        bool dwell,
        bool stand,
        double nose,
        double endLat,
        double endLon,
        double lat,
        double lon
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Push] {Callsign}: {Kind} {Shape} complete after {DistanceFt:F1} ft, {OffEndFt:F2} ft off the planned end, nose={Nose:F1}"
    )]
    internal static partial void PushCompleteAfterFtFtOff(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        TugMoveShape shape,
        double distanceFt,
        double offEndFt,
        double nose
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Push] {Callsign}: OnEnd ({Status}), moved {DistanceFt:F1} ft, hdg={Hdg:F0}")]
    internal static partial void PushOnEndMovedFtHdg(this ILogger logger, string callsign, PhaseStatus status, double distanceFt, double hdg);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Push] {Callsign}: resumed a pre-tug-move pushback as {Kind} {Shape} (straight {DistanceFt:F1} ft), "
            + "plannedEnd=({EndLat:F6},{EndLon:F6})"
    )]
    internal static partial void PushResumedAPreTugMove(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        TugMoveShape shape,
        double distanceFt,
        double endLat,
        double endLon
    );

    [LoggerMessage(
        Level = LogLevel.Trace,
        Message = "[Push] {Callsign}: {Kind} {Shape} moved={Moved:F1}ft, gs={Gs:F1}kts, "
            + "pushHdg={PushHdg:F0}, noseHdg={NoseHdg:F0}, toEnd={ToEnd:F1}ft"
    )]
    internal static partial void PushMovedFtGsKtsPushHdg(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        TugMoveShape shape,
        double moved,
        double gs,
        double pushHdg,
        double noseHdg,
        double toEnd
    );

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Push] Restoring a pre-tug-move spot pushback that had not reached its staging point: the pull forward onto the "
            + "spot is dropped, and the aircraft stops at the staging point ({Lat:F6},{Lon:F6})"
    )]
    internal static partial void PushRestoringAPreTugMove(this ILogger logger, double lat, double lon);
}

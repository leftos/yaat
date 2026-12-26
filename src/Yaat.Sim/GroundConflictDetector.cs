// =============================================================================
// GroundConflictDetector
//
// Per-tick airport ground conflict detector. Classifies each pair of ground
// aircraft into exactly ONE pair kind, runs one handler, writes SpeedLimit on
// the affected aircraft. Phases and physics honor that limit.
//
// Pair classification:
//
//   • Stationary        — both aircraft parked / holding; skip.
//   • Pushback          — at least one pushing back; runs the tug move's outline
//     sweeps, give-way, the push tie-breaks and the taxier holds for a tow. A
//     tug move against a mover with a swept path (a routed taxier, a FOLLOWG
//     follower, a runway crosser with its slice built, a routeless mover or a
//     moving live-traffic shadow, the last two by a straight line along their
//     heading out to the routed look-ahead) is judged by the two swept paths
//     (ResolveSweptTugPair): where they share a zone, the one the priority
//     order holds stops short of its entry (never a shadow or a crosser);
//     where they share none, neither is limited.
//   • SameEdgeTrailing  — both on same edge, same direction. Trailer slows to
//     leader's speed (or stops if too close).
//   • SameEdgeHeadOn    — same edge, opposite direction. Pick a deterministic
//     holder by the ground priority order (Priority.cs: runway rank and the
//     other global keys, then the callsign; the higher callsign holds). One
//     aircraft proceeds, one holds — avoids the mutual-stop deadlock that the
//     earlier "both stop" rule produced once two routes resolve to a single
//     single-lane segment.
//   • Converging        — routes share an upcoming node from different edges.
//     Yielder by the ground priority order (Priority.cs): the lead-chain
//     relation, the physics relation (an aircraft that cannot stop short of
//     the shared node goes), runway rank and the other global keys, then the
//     later ETA to the shared node. Closing proximity still runs as the
//     physical-overlap safety net (the wingspan-lateral-clearance bypass
//     handles the merge geometry); head-on is suppressed for this pair this
//     tick.
//   • Crossing          — close in space, no shared route node, not same-edge.
//     A pull leg against such a mover with no hold for it, within the
//     pushback buffer, is judged by the swept paths first, as a push is
//     (TryResolveSweptPullPair); otherwise, or when that hands the pair back,
//     resolved to one-holds-one-goes (ResolveCrossing): an aircraft on the
//     runway surface has priority; a yielder keeps its route-based closing
//     pin even when stopped (no self-pin crawl); if both would stop,
//     ChooseMutualStopHolder picks the holder, except a taxier held inside the
//     floor of the other's tow (NeedsSingleHolder), where both stay held until
//     the controller acts. The holder: a live-traffic shadow is never
//     held; the aircraft with the other clearly more dead ahead holds;
//     otherwise a FOLLOWG follower facing an aircraft that is not following
//     keeps its place and the other holds; else the aircraft with the other on
//     its right holds (ICAO Annex 2 3.2.2.7.1), a near head-on pair keeping the
//     callsign tie-break. Head-on fallback (both stop) applies only to near-anti-parallel
//     approaches (>= HeadOnMinHeadingDiffDeg); oblique crossings use the holder
//     arbitration.
//
// Hold classification: a routed aircraft with Ground.Hold set (HOLDPOSITION or
// GIVEWAY) classifies as Stationary. It won't move until the resume condition
// fires (FlightPhysics.UpdateGiveWayResume for GIVEWAY, operator RES for either),
// so other aircraft can pass laterally with wingspan clearance. The diagnostic
// log distinguishes the kind of hold so DebugSink consumers can tell whether the
// stop is intent-bearing ("Yielding to SWA123") or unconditional ("HoldPosition").
//
// FOLLOWG followers: a follower classifies on the route it drives (FollowingPhase.DrivenRouteOf, its follow or clearing route):
// Taxiing while it has one, else through the same rest gates as any aircraft with no route — Stationary at rest, an Untracked
// mover on its heading when rolling. A follower is never limited against an aircraft in its lead chain (its lead by
// FollowingPhase.TargetCallsign, that lead's lead, and so on), since the follows keep their own gaps along the chain; a lead in
// that chain is exempt from its follower only while it is not closing on it. A lead closes on its follower when its push track
// points within 90° of it, or when it re-enters its own TaxiEdgeTrail with the follower on a trail edge: the edge it is on is a
// trail edge older than the newest (retracing; the one just before the newest only when the two share no node); it is coming
// back over the fillet arc between the node it entered its newest edge from and an older trail edge; or, on its newest edge
// itself and not rounding an arc, its track points within 90° of the node it entered that edge from (turned about). A closing
// lead is limited as in any other pair; when the pair's resolution limits only the follower, which cannot yield, the lead takes
// that limit instead, fitted to its own brakes. A sibling follower of the same lead is an ordinary pair. A follower stopped at a bar (a
// HoldingShortPhase with its FollowingPhase queued behind) is not following here — the chain walk reads only the current
// phase — whereas RunwayDepartureQueue still ranks it as following its lead.
//
// Public API:
//   - ApplySpeedLimits(List<AircraftState>, AirportGroundLayout?, double, Action<string>?)
//   - IsClearOf(AircraftState, AircraftState, AirportGroundLayout?)
//   - DebugSink, WingspanLateralCheckEnabled, WingspanLateralCheckRequireStationary
// =============================================================================

using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim;

public static partial class GroundConflictDetector
{
    private static readonly ILogger Log = SimLog.CreateLogger("GroundConflictDetector");

    private const double DefaultTrailDistanceFt = 200.0;

    /// <summary>Floor on the stop distance <see cref="GetSeparation"/> returns, for pairs too short to earn a larger one.</summary>
    public const double DefaultStopDistanceFt = 100.0;

    /// <summary>Gap left between the two fuselage ends at a stop, on top of the pair's half-lengths (<see cref="GetSeparation"/>).</summary>
    public const double StopBufferFt = 25.0;

    /// <summary>
    /// How often <see cref="ApplySpeedLimits"/> runs, seconds: once per physics sub-tick
    /// (<see cref="SimulationEngine.PhysicsSubTickRate"/> of them per simulated second), which is the next chance the
    /// outline sweep has to re-measure a tug move's braking limit (<see cref="TugMoveStopMarginFt"/>,
    /// <see cref="TugMoveBrakingLimitKts"/>) — so one interval of travel is unbraked in both.
    /// </summary>
    private const double DetectorIntervalSeconds = 1.0 / SimulationEngine.PhysicsSubTickRate;
    private const double OppositeStopDistanceFt = 300.0;
    private const double PushbackBufferFt = 200.0;
    internal const double SlowTaxiSpeedKts = 5.0;

    /// <summary>How far past the current separation <see cref="RouteLateralClearanceFt"/> looks along the route.</summary>
    private const double RouteClearanceBoundFactor = 1.5;

    /// <summary>Chords per fillet arc when measuring route clearance; 8 keeps the sampling error well under a foot.</summary>
    private const int ArcClearanceSamples = 8;

    /// <summary>Step (ft) along the held aircraft's route when searching for its give-way stop (<see cref="GiveWayStop"/>).</summary>
    private const double GiveWayStopStepFt = 5.0;

    /// <summary>How finely (ft) the give-way stop is resolved inside the step that reaches the clearance.</summary>
    private const double GiveWayStopResolutionFt = 0.1;
    internal const double HeldStationarySpeedKts = 3.0;
    private const double FtPerNm = 6076.12;
    private const double ConvergenceLookaheadFt = 1500.0;
    private const double ConvergenceSlowdownFt = 400.0;

    // Convergence ETA gate: skip the slowdown when the nearer aircraft will clear the shared node at
    // least this many seconds before the farther aircraft reaches it — the crossing is already clear,
    // so braking the farther aircraft achieves nothing.
    private const double ConvergenceClearanceBufferSec = 10.0;

    // The nearer aircraft must be moving faster than this for the ETA gate to trust that it clears
    // first; below it, keep the slowdown (a near-stopped "winner" might not clear in time).
    private const double ConvergenceMinWinnerSpeedKts = 3.0;

    // Unrestricted taxi speed assumed for the farther aircraft's arrival ETA, so an aircraft already
    // capped by this rule does not feed its reduced speed back in and oscillate.
    private const double ConvergenceNominalTaxiSpeedKts = 12.0;
    internal const double SearchRangeNm = 0.3;

    // A head-on requires near-anti-parallel headings. Oblique crossings (e.g. an
    // aircraft exiting a runway toward its hold-short passing one taxiing to the
    // apron, ~130° apart) are NOT head-ons — stopping both there is the symmetric
    // mutual-stop that real ground control never does. They resolve via the
    // closing/arbitration rules (one holds, one goes) instead.
    private const double HeadOnMinHeadingDiffDeg = 150.0;

    // How far two tracks may differ from parallel (0°) or anti-parallel (180°) and still count as
    // neighbouring lanes for HasParallelTrackLateralRoom. Two aircraft on adjacent taxiways pass each
    // other; they are not closing on one another, whatever the straight-line distance says. Measured at
    // SFO, taxiways A and B: the centrelines are ~160 ft apart and opposite-direction passes bottom out
    // at 238 ft, inside both the two-B738 trail ring (254 ft) and the 300 ft head-on ring — so without
    // this bypass a B738 crawled at 5 kt for 65 s and stopped for 20 s while three aircraft passed on
    // the neighbouring lane. The tolerance covers a lane's own curvature and the wander of a nose
    // heading within it, while a genuine crossing (more than 20° off) keeps the distance rule. The 20°
    // has no FAA basis — a judgement call. Two tracks converging inside the tolerance still keep the bypass while
    // their lateral offset exceeds the requirement, but not on the current offset alone: the offsets are also
    // projected ParallelTrackLookAheadCapSeconds ahead, so a pair that would close through the requirement inside its
    // own stopping time loses the bypass while it still has the room to brake. The projection follows the aircraft's
    // current taxi-route segment where it has one and that segment runs within this tolerance of its travel direction,
    // so a nose wandered a few degrees inside its lane does not spend the lane's margin on the wander; the travel
    // direction is the fallback (no route, a finished route, a pushback running against its own segment). The offsets
    // are signed, so a pair that crosses a track line anywhere inside the look-ahead loses the bypass whatever the two
    // ends of the projection measure. Exactly parallel or anti-parallel tracks keep their offset under it and pass as
    // before. A jet survives the instantaneous test alone (a B738 stops from 20 kt in ~68 ft against a 142 ft
    // requirement); the known edge it missed is two pistons on twin lanes (61 ft requirement vs ~95 ft to stop at
    // 2 kt/s).
    private const double ParallelTrackToleranceDeg = 20.0;

    /// <summary>How far ahead, seconds, the parallel-track bypass projects the two tracks before granting it: the
    /// longer of the pair's own stopping times, capped here so a slow-category aircraft's stopping time at speed
    /// cannot project the pair far down the taxiway. Public because the detector's tests build their geometry — a
    /// crossing that has to fall inside it — from the same figure.</summary>
    public const double ParallelTrackLookAheadCapSeconds = 12.0;

    // When two same-priority movers would each stop for the other, hold the "follower" (the one
    // with the other nearer dead-ahead — a small off-nose angle) and release the "lead" (the one
    // with the other more abeam), which increases separation as it proceeds. This is the auto
    // equivalent of FOLLOW/BEHIND sequencing (7110.65 3-7-2.a). Only trust it when the two
    // off-nose angles differ by at least this margin; below it the geometry is effectively
    // symmetric (a true perpendicular crossing / near head-on) with no follow relationship, so the
    // right-hand tie-break stands. Purely a function of positions+directions+callsigns,
    // so it is deterministic and cannot oscillate.
    private const double FollowerLeadOffNoseMarginDeg = 30.0;

    /// <summary>Near head-on for the crossing holder tie-break: within this many degrees of reciprocal, the right-hand rule gives
    /// way to the callsign order, since ICAO's head-on rule names no single holder.</summary>
    private const double HeadOnTieBreakDeg = 15.0;

    /// <summary>Floor on the closing direction's look-ahead along a route: half the aircraft's length, but never less than this,
    /// so a short aircraft still reads past a stub or fillet arc.</summary>
    private const double ClosingLookAheadFloorFt = 50.0;

    public static Action<string>? DebugSink { get; set; }
    public static bool WingspanLateralCheckEnabled { get; set; } = true;
    public static bool WingspanLateralCheckRequireStationary { get; set; } = true;

    /// <summary>
    /// The tug run behind each towed mover's current move for the <see cref="ApplySpeedLimits"/> pass in flight
    /// (<see cref="TugRunContinuation"/>), keyed by mover. Thread-static, opened by the pass and dropped when it ends,
    /// so two threads running the detector never share one and nothing outlives the pass that built it.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, IReadOnlyList<TugMove>>? _tugRunContinuations;

    /// <summary>
    /// Each aircraft's <see cref="RunwayRank"/> for the <see cref="ApplySpeedLimits"/> pass in flight, computed by
    /// <see cref="BuildEntries"/> for every entry before any pair is resolved, from state a snapshot restores. Thread-static,
    /// opened by the pass and dropped when it ends, like <see cref="_tugRunContinuations"/>; outside a pass every aircraft takes
    /// its phase-only rank (<see cref="FloorRank"/>).
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, RunwayRank>? _runwayRanks;

    /// <summary>
    /// The aircraft the crossing stop curve limited in the pass before the <see cref="ApplySpeedLimits"/> pass in flight
    /// (<see cref="AircraftGroundOps.CrossingStopCurveCarry"/>, read and cleared by <see cref="ResetGroundState"/>), which keep
    /// the curve this pass (<see cref="HasCrossingStopCurve"/>). Thread-static, opened by the pass and dropped when it ends, like
    /// <see cref="_tugRunContinuations"/>; outside a pass none is carried.
    /// </summary>
    [ThreadStatic]
    private static HashSet<AircraftState>? _crossingStopCurveCarried;

    /// <summary>
    /// The closure travel (ft) each aircraft in <see cref="_crossingStopCurveCarried"/> carried into the pass in flight
    /// (<see cref="AircraftGroundOps.CrossingStopCurveBoundClosureTravelFt"/>, read by <see cref="ResetGroundState"/>): the
    /// largest travel of traffic toward it the crossing stop curve counted since its carry began, which
    /// <see cref="CrossingStopCurveReleases"/> reads as the pass started rather than as the pass's own limits raise it, whichever
    /// pair the pass resolves first. Thread-static, opened and dropped with <see cref="_crossingStopCurveCarried"/>; outside a
    /// pass none is known.
    /// </summary>
    [ThreadStatic]
    private static Dictionary<AircraftState, double>? _crossingStopCurveBoundTravel;

    /// <summary>
    /// The aircraft the pass before the <see cref="ApplySpeedLimits"/> pass in flight braked
    /// (<see cref="AircraftGroundOps.BrakedByDetectorLastPass"/>, read and cleared by <see cref="ResetGroundState"/>), so
    /// <see cref="ClosureOf"/> judges whether traffic is braking from its state at the start of the pass, whichever pair the
    /// pass resolves first. Thread-static, opened by the pass and dropped when it ends, like <see cref="_tugRunContinuations"/>;
    /// outside a pass none is known.
    /// </summary>
    [ThreadStatic]
    private static HashSet<AircraftState>? _brakedLastPass;

    /// <summary>
    /// The aircraft the pass before the <see cref="ApplySpeedLimits"/> pass in flight held short of a tug move's swept path
    /// (<see cref="AircraftGroundOps.HeldBySweptPairLastPass"/>, read and cleared by <see cref="ResetGroundState"/>), so a routeless
    /// mover that hold brought to rest keeps its swept path (<see cref="ExtrapolatedSweep"/>). Thread-static, opened lazily by the
    /// pass for the first such aircraft and dropped when it ends; outside a pass none is known.
    /// </summary>
    [ThreadStatic]
    private static HashSet<AircraftState>? _heldBySweptPairLastPass;

    /// <summary>
    /// The limit reason of the crossing stop curve (<see cref="CrossingStopCurveKts"/>) on a closing or trailing pair, which
    /// carries the curve on to the next pass.
    /// </summary>
    private const string CrossingStopCurveReason = "crossing stop curve";

    /// <summary>
    /// The limit reason of the crossing stop curve (<see cref="CrossingStopCurveKts"/>) on a yielder at a converging pair's
    /// shared node, which carries the curve on to the next pass.
    /// </summary>
    internal const string ConvergenceCrossingStopCurveReason = "convergence crossing stop curve";

    /// <summary>
    /// Who gives way to whom across a runway (7110.65 3-1-3; AIM 4-3-21.a): a runway user first, an aircraft still vacating a
    /// runway next, everyone else last. The rank decides only who yields (<see cref="ResolveCrossing"/>'s Rule 1,
    /// <see cref="WouldDeadlock"/>); it never takes away a ranked aircraft's own closing check against what lies in its path.
    /// </summary>
    private enum RunwayRank
    {
        /// <summary>Neither using nor vacating a runway.</summary>
        Rest,

        /// <summary>
        /// Leaving a runway with its tail still over the pavement or inside the hold line (<see cref="RunwayOccupancy.IsVacating"/>).
        /// </summary>
        Vacating,

        /// <summary>
        /// Taking off, landing, rolling out, lined up or lining up on the pavement (<see cref="RunwayOccupancy.OccupiesSurface"/>).
        /// </summary>
        RunwayUser,
    }

    private enum MovementState
    {
        Stationary,
        Taxiing,
        Pushing,
        Untracked,

        /// <summary>A live-traffic shadow: moves as the real aircraft did; an obstacle to everyone, never a subject.</summary>
        External,
    }

    private enum PairKind
    {
        Stationary,
        Pushback,
        SameEdgeTrailing,
        SameEdgeHeadOn,
        Converging,
        Crossing,
    }

    /// <summary>
    /// Detect ground conflicts and set GroundSpeedLimit on affected aircraft.
    /// Clears all limits first, then classifies each pair into exactly one
    /// <see cref="PairKind"/> and runs the corresponding resolution.
    /// </summary>
    public static void ApplySpeedLimits(
        List<AircraftState> aircraft,
        AirportGroundLayout? layout,
        double deltaSeconds = 0,
        Action<string>? diagnosticLog = null
    )
    {
        _tugRunContinuations = new Dictionary<AircraftState, IReadOnlyList<TugMove>>(ReferenceEqualityComparer.Instance);
        _runwayRanks = new Dictionary<AircraftState, RunwayRank>(ReferenceEqualityComparer.Instance);
        _crossingStopCurveCarried = new HashSet<AircraftState>(ReferenceEqualityComparer.Instance);
        _crossingStopCurveBoundTravel = new Dictionary<AircraftState, double>(ReferenceEqualityComparer.Instance);
        _brakedLastPass = new HashSet<AircraftState>(ReferenceEqualityComparer.Instance);
        _heldBySweptPairLastPass = null;
        OpenTaxierPastTowPass();
        OpenWaitGraphPass();
        _tugFinishShortNotes = null;
        diagnosticLog = BuildDiagnosticSink(diagnosticLog);
        ResetGroundState(aircraft, deltaSeconds);
        JudgeThenApplyStandWaits(aircraft);

        var byCallsign = new Dictionary<string, AircraftState>(StringComparer.OrdinalIgnoreCase);
        foreach (AircraftState ac in aircraft)
        {
            byCallsign.TryAdd(ac.Callsign, ac);
        }

        List<(AircraftState Ac, MovementState State, double? MoveDir)> entries = BuildEntries(aircraft, layout, diagnosticLog);
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Ac.Ground.ConflictBreakRemainingSeconds > 0)
            {
                continue;
            }

            for (int j = i + 1; j < entries.Count; j++)
            {
                if (IsBeyondSearchRange(entries[i].Ac.Position.Lat, entries[j].Ac.Position.Lat))
                {
                    continue;
                }

                ResolvePair(entries[i], entries[j], byCallsign, layout, diagnosticLog);
            }
        }

        RecordDetectorBraking(aircraft);
        ZeroLapsedBoundClosureTravel(aircraft);
        CloseTaxierPastTowPass(aircraft);
        CloseTugFinishShortPass(aircraft, layout);
        CloseWaitGraphPass(aircraft);
        _tugFinishShortNotes = null;
        _tugRunContinuations = null;
        _runwayRanks = null;
        _crossingStopCurveCarried = null;
        _crossingStopCurveBoundTravel = null;
        _brakedLastPass = null;
        _heldBySweptPairLastPass = null;
    }

    /// <summary>
    /// True when two aircraft at latitudes <paramref name="latA"/> and <paramref name="latB"/> (degrees) are provably farther
    /// apart than <see cref="SearchRangeNm"/>, so <see cref="ResolvePair"/> would return at its range gate: a great circle is
    /// never shorter than the Earth radius times the latitude difference (radians). The <see cref="PrefilterMarginFactor"/>
    /// margin keeps rounding on the side of resolving the pair.
    /// </summary>
    internal static bool IsBeyondSearchRange(double latA, double latB) =>
        (Math.Abs(latA - latB) * (Math.PI / 180.0) * GeoMath.EarthRadiusNm) > (SearchRangeNm * PrefilterMarginFactor);

    /// <summary>How far past <see cref="SearchRangeNm"/> (0.1%) the latitude bound must reach before a pair is skipped unresolved.</summary>
    private const double PrefilterMarginFactor = 1.001;

    /// <summary>
    /// The pass's diagnostic sink: <paramref name="explicitLog"/> alone when no <see cref="DebugSink"/> is installed, the
    /// sink alone when there is no explicit log, and both otherwise (the explicit log first).
    /// </summary>
    private static Action<string>? BuildDiagnosticSink(Action<string>? explicitLog)
    {
        Action<string>? sink = DebugSink;
        if (sink is null)
        {
            return explicitLog;
        }

        return explicitLog is null
            ? sink
            : line =>
            {
                explicitLog(line);
                sink(line);
            };
    }

    /// <summary>
    /// Clears every aircraft's pass-scoped ground state and ages its conflict break, at the top of the pass. A crossing stop
    /// curve carried from the last pass (<see cref="AircraftGroundOps.CrossingStopCurveCarry"/>) moves into the pass's
    /// <see cref="_crossingStopCurveCarried"/>, so only a curve applied again this pass carries it on. The closure travel it
    /// carried (<see cref="AircraftGroundOps.CrossingStopCurveBoundClosureTravelFt"/>) is recorded with it in
    /// <see cref="_crossingStopCurveBoundTravel"/> and stays on the aircraft, for a curve applied again to raise; an aircraft
    /// with no curve carried has it zeroed, as the pass its carry lapsed in already did (<see cref="ZeroLapsedBoundClosureTravel"/>).
    /// The last pass's record that it held the aircraft short of a tug move's swept path moves the same way into
    /// <see cref="_heldBySweptPairLastPass"/>.
    /// The last pass's record that it braked the aircraft
    /// (<see cref="AircraftGroundOps.BrakedByDetectorLastPass"/>) moves the same way into the pass's <see cref="_brakedLastPass"/>,
    /// and <see cref="RecordDetectorBraking"/> writes it again at the end of the pass.
    /// </summary>
    private static void ResetGroundState(List<AircraftState> aircraft, double deltaSeconds)
    {
        for (int i = 0; i < aircraft.Count; i++)
        {
            aircraft[i].Ground.SpeedLimit = null;
            if (aircraft[i].Ground.HeldBySweptPairLastPass)
            {
                (_heldBySweptPairLastPass ??= new HashSet<AircraftState>(ReferenceEqualityComparer.Instance)).Add(aircraft[i]);
                aircraft[i].Ground.HeldBySweptPairLastPass = false;
            }

            aircraft[i].Ground.AutoYieldTarget = null;
            aircraft[i].Ground.AutoYieldIsFollowing = false;
            if (aircraft[i].Ground.CrossingStopCurveCarry)
            {
                _crossingStopCurveCarried?.Add(aircraft[i]);
                _crossingStopCurveBoundTravel?.TryAdd(aircraft[i], aircraft[i].Ground.CrossingStopCurveBoundClosureTravelFt);
                aircraft[i].Ground.CrossingStopCurveCarry = false;
            }
            else
            {
                aircraft[i].Ground.CrossingStopCurveBoundClosureTravelFt = 0.0;
            }

            if (aircraft[i].Ground.BrakedByDetectorLastPass)
            {
                _brakedLastPass?.Add(aircraft[i]);
                aircraft[i].Ground.BrakedByDetectorLastPass = false;
            }

            if (aircraft[i].Ground.ConflictBreakRemainingSeconds > 0)
            {
                aircraft[i].Ground.ConflictBreakRemainingSeconds = Math.Max(0, aircraft[i].Ground.ConflictBreakRemainingSeconds - deltaSeconds);
            }
        }
    }

    /// <summary>
    /// Records, at the end of the pass, whether it braked each aircraft (<see cref="AircraftGroundOps.BrakedByDetectorLastPass"/>):
    /// the speed limit it set is below the aircraft's ground speed, still the one it had at the start of the pass, since the
    /// pass only sets limits and physics flies them after it. The next pass reads it (<see cref="_brakedLastPass"/>), when the
    /// limit alone no longer shows it: physics clamps the speed to the limit at once.
    /// </summary>
    private static void RecordDetectorBraking(List<AircraftState> aircraft)
    {
        foreach (AircraftState ac in aircraft)
        {
            ac.Ground.BrakedByDetectorLastPass = (ac.Ground.SpeedLimit is { } limitKts) && (limitKts < ac.GroundSpeed);
        }
    }

    /// <summary>
    /// Zeroes, at the end of the pass, the closure travel (<see cref="AircraftGroundOps.CrossingStopCurveBoundClosureTravelFt"/>)
    /// of each aircraft whose crossing stop curve the pass did not carry on (<see cref="AircraftGroundOps.CrossingStopCurveCarry"/>
    /// not set again), so no snapshot taken between passes remembers a travel for a carry that has lapsed.
    /// </summary>
    private static void ZeroLapsedBoundClosureTravel(List<AircraftState> aircraft)
    {
        foreach (AircraftState ac in aircraft)
        {
            if (!ac.Ground.CrossingStopCurveCarry)
            {
                ac.Ground.CrossingStopCurveBoundClosureTravelFt = 0.0;
            }
        }
    }

    /// <summary>
    /// Classifies every aircraft of the pass into its <see cref="MovementState"/> for pair resolution, skipping shadows
    /// that have coasted past the grace period and stamping the external-on-runway flag on the rest.
    /// </summary>
    private static List<(AircraftState Ac, MovementState State, double? MoveDir)> BuildEntries(
        List<AircraftState> aircraft,
        AirportGroundLayout? layout,
        Action<string>? diagnosticLog
    )
    {
        IReadOnlyList<RunwayInfo> runways = layout is not null ? RunwayOccupancy.AirportRunways(layout.AirportId) : [];
        var entries = new List<(AircraftState Ac, MovementState State, double? MoveDir)>();
        for (int i = 0; i < aircraft.Count; i++)
        {
            AircraftState ac = aircraft[i];
            if (!ac.IsOnGround)
            {
                continue;
            }

            if (ac.IsShadow)
            {
                // A coasting surface track past the grace period is a ghost: it must not sweep stops through the movement area.
                AircraftLiveTraffic live = ac.LiveTraffic!;
                if (LiveTraffic.LiveTrafficKinematics.IsPastCoastGrace(live))
                {
                    continue;
                }

                ac.Ground.ExternalOnRunway =
                    RunwayOccupancy.ClassifyBest(ac, runways, layout) is { } use && RunwayOccupancy.OccupiesSurface(use.Kind);
            }

            if (_runwayRanks is { } ranks)
            {
                ranks[ac] = ComputeRank(ac, layout, runways);
            }

            (MovementState state, double? dir) = Classify(ac);
            entries.Add((ac, state, dir));
            LogClassification(ac, state, dir, diagnosticLog);
        }

        return entries;
    }

    /// <summary>Logs one aircraft's <see cref="MovementState"/>, its hold reason and its current follow lead.</summary>
    private static void LogClassification(AircraftState ac, MovementState state, double? dir, Action<string>? diagnosticLog)
    {
        if (diagnosticLog is null)
        {
            return;
        }

        string holdReason = ac.Ground.Hold switch
        {
            { Kind: HoldKind.GiveWay, YieldTarget: { } t } => $" hold=GiveWay→{t}",
            { Kind: HoldKind.HoldPosition } => " hold=HoldPosition",
            _ => string.Empty,
        };
        TaxiRoute? driven = FollowingPhase.DrivenRouteOf(ac);
        string lead = ac.Phases?.CurrentPhase is FollowingPhase follow ? $", lead={follow.TargetCallsign}" : string.Empty;
        diagnosticLog(
            $"[Classify] {ac.Callsign}: {state}{holdReason}, dir={dir?.ToString("F0", CultureInfo.InvariantCulture) ?? "null"}, "
                + $"gs={ac.GroundSpeed:F1}, "
                + $"phase={ac.Phases?.CurrentPhase?.Name ?? "null"}, "
                + $"route={(driven is null ? "null/null" : $"{driven.CurrentSegmentIndex}/{driven.Segments.Count}")}{lead}"
        );
    }

    /// <summary>The pair as its resolution sees it: both aircraft's entries, their distance (ft) and their <see cref="PairKind"/>.</summary>
    private readonly record struct PairView(
        (AircraftState Ac, MovementState State, double? MoveDir) A,
        (AircraftState Ac, MovementState State, double? MoveDir) B,
        double DistFt,
        PairKind Kind
    );

    /// <summary>
    /// Resolves one pair of the pass: skips it when the second aircraft is breaking out, when the pair is beyond
    /// <see cref="SearchRangeNm"/>, or when both sides are in the other's follow lead chain
    /// (<see cref="LeadChainExemptionOf"/>); otherwise classifies it, logs it, and runs its handler.
    /// </summary>
    private static void ResolvePair(
        (AircraftState Ac, MovementState State, double? MoveDir) a,
        (AircraftState Ac, MovementState State, double? MoveDir) b,
        Dictionary<string, AircraftState> byCallsign,
        AirportGroundLayout? layout,
        Action<string>? diagnosticLog
    )
    {
        if (b.Ac.Ground.ConflictBreakRemainingSeconds > 0)
        {
            return;
        }

        double distNm = GeoMath.DistanceNm(a.Ac.Position, b.Ac.Position);
        if (distNm > SearchRangeNm)
        {
            return;
        }

        (LeadChainExemption exemption, string? closing) = LeadChainExemptionOf(a.Ac, a.State, b.Ac, b.State, byCallsign);
        if (exemption == LeadChainExemption.Both)
        {
            return;
        }

        double distFt = distNm * FtPerNm;
        PairKind kind = ClassifyPair(a.Ac, a.State, b.Ac, b.State, layout);
        var pair = new PairView(a, b, distFt, kind);

        LogPairVisibility(pair, diagnosticLog);
        OneSidedPair? oneSided = BuildOneSidedPair(exemption, closing, a, b, diagnosticLog);

        AircraftState? releasedPusher = ApplyPairResolution(pair, layout, diagnosticLog);
        oneSided?.Finish(distFt, releasedPusher, diagnosticLog);
    }

    /// <summary>
    /// Makes the pair visible to the sink: the controller-supplied GIVEWAY relationship first, then the classification
    /// line. The pair resolution is still Stationary-driven (one aircraft is held, so it already classifies as
    /// Stationary), but the operator sees who is yielding to whom rather than an anonymous "Stationary" pair.
    /// </summary>
    private static void LogPairVisibility(PairView pair, Action<string>? diagnosticLog)
    {
        AircraftState acA = pair.A.Ac;
        AircraftState acB = pair.B.Ac;
        if (acA.Ground.Hold is { } ha && ha.IsGiveWayFor(acB.Callsign))
        {
            diagnosticLog?.Invoke($"[Pair] ControllerGiveWay {acA.Callsign}→{acB.Callsign}");
        }
        else if (acB.Ground.Hold is { } hb && hb.IsGiveWayFor(acA.Callsign))
        {
            diagnosticLog?.Invoke($"[Pair] ControllerGiveWay {acB.Callsign}→{acA.Callsign}");
        }

        diagnosticLog?.Invoke($"[Pair] {acA.Callsign}({pair.A.State})+{acB.Callsign}({pair.B.State}): dist={pair.DistFt:F0}ft → {pair.Kind}");
    }

    /// <summary>
    /// The pair's one-sided view when the lead-chain exemption limits only one side (<see cref="OneSidedPair"/>): a lead
    /// closing on its follower is limited as in any other pair, and the follower keeps what it had before it. Null for
    /// every other exemption.
    /// </summary>
    private static OneSidedPair? BuildOneSidedPair(
        LeadChainExemption exemption,
        string? closing,
        (AircraftState Ac, MovementState State, double? MoveDir) a,
        (AircraftState Ac, MovementState State, double? MoveDir) b,
        Action<string>? diagnosticLog
    )
    {
        OneSidedPair? oneSided = exemption switch
        {
            LeadChainExemption.A => OneSidedPair.Before(a.Ac, b.Ac),
            LeadChainExemption.B => OneSidedPair.Before(b.Ac, a.Ac),
            _ => null,
        };
        if (oneSided is { } closingPair)
        {
            diagnosticLog?.Invoke(
                $"  [LeadChain] {closingPair.Lead.Callsign} closing on its follower {closingPair.Follower.Callsign} ({closing}): "
                    + $"only {closingPair.Lead.Callsign} is limited"
            );
        }

        return oneSided;
    }

    /// <summary>Runs the handler of the pair's <see cref="PairKind"/>, returning the pusher it released, if any.</summary>
    private static AircraftState? ApplyPairResolution(PairView pair, AirportGroundLayout? layout, Action<string>? diagnosticLog)
    {
        AircraftState? releasedPusher = null;
        switch (pair.Kind)
        {
            case PairKind.Stationary:
                break;

            case PairKind.Pushback:
                // Pushback is its own world — the dedicated buffer logic is
                // sufficient; we don't run closing/head-on on top.
                releasedPusher = ResolvePushbackYield(
                    pair.A.Ac,
                    pair.A.State,
                    pair.A.MoveDir,
                    pair.B.Ac,
                    pair.B.State,
                    pair.B.MoveDir,
                    pair.DistFt,
                    diagnosticLog
                );
                break;

            case PairKind.SameEdgeTrailing:
                ResolveSameEdgeTrailing(pair.A.Ac, pair.B.Ac, pair.DistFt, diagnosticLog);
                break;

            case PairKind.SameEdgeHeadOn:
                ResolveSameEdgeHeadOn(pair.A.Ac, pair.B.Ac, pair.DistFt, diagnosticLog);
                break;

            case PairKind.Converging:
            {
                ConvergenceCall? convWinner = ResolveConvergence(pair.A.Ac, pair.B.Ac, layout!, diagnosticLog);
                // Closing-proximity is the physical-overlap safety net, but at a true
                // merge (both routes onto the shared node's lane) there is no lateral
                // room for the wingspan bypass to open — applied symmetrically it pins
                // BOTH aircraft to zero (a deadlock). When convergence has chosen a
                // winner and both would stop, hold only the yielder so the winner (the
                // aircraft the priority order picks) proceeds — mirroring
                // ResolveCrossing's one-holds-one-goes. Head-on is skipped: convergence
                // already made the pair-level decision.
                ApplyConvergenceClosing(
                    pair.A.Ac,
                    pair.A.State,
                    pair.A.MoveDir,
                    pair.B.Ac,
                    pair.B.State,
                    pair.B.MoveDir,
                    pair.DistFt,
                    convWinner,
                    diagnosticLog
                );
                break;
            }

            case PairKind.Crossing:
                ResolveCrossingPair(pair, layout, diagnosticLog);
                break;
        }

        return releasedPusher;
    }

    /// <summary>
    /// A crossing pair: a pull leg against a mover the swept paths take (<see cref="TryResolveSweptPullPair"/>), else
    /// <see cref="ResolveCrossing"/>.
    /// </summary>
    private static void ResolveCrossingPair(PairView pair, AirportGroundLayout? layout, Action<string>? diagnosticLog)
    {
        if (TryResolveSweptPullPair(pair, diagnosticLog))
        {
            return;
        }

        ResolveCrossing(pair.A.Ac, pair.A.State, pair.B.Ac, pair.B.State, pair.DistFt, layout is not null, diagnosticLog);
    }

    /// <summary>
    /// Judges a crossing pair by the two swept paths (<see cref="ResolveSweptTugPair"/>) when one side is a running tug move (a
    /// pull leg: a push classifies as pushing and never reaches a crossing) and the other a mover with a swept path
    /// (<see cref="SweptTugPairOf"/>, either way round), within <see cref="PushbackBufferFt"/> of each other, and the taxier has no
    /// hold for the tow (<see cref="TaxierHoldFor"/>): the one-way taxier-waits-for-tow rule stays first, as it does for a push
    /// (<see cref="TryHoldTaxierForPush"/>), and a taxier held inside the tow's floor stays with the crossing rules, both held.
    /// Returns whether it took the pair; any other pair, and one the swept call hands back (a pose foul), goes to
    /// <see cref="ResolveCrossing"/>.
    /// </summary>
    private static bool TryResolveSweptPullPair(PairView pair, Action<string>? diagnosticLog)
    {
        var partyA = new PushbackParty(pair.A.Ac, pair.A.State, pair.A.MoveDir);
        var partyB = new PushbackParty(pair.B.Ac, pair.B.State, pair.B.MoveDir);
        return (pair.DistFt <= PushbackBufferFt)
            && ((SweptTugPairOf(partyA, partyB) ?? SweptTugPairOf(partyB, partyA)) is { } swept)
            && (TaxierHoldFor(swept.Mover, swept.Tug, diagnosticLog) is null)
            && ResolveSweptTugPair(swept, pair.DistFt, CrossingRules, diagnosticLog);
    }

    /// <summary>
    /// Returns true if <paramref name="subject"/> can proceed without conflicting
    /// with <paramref name="reference"/>.
    /// </summary>
    public static bool IsClearOf(AircraftState subject, AircraftState reference, AirportGroundLayout? layout)
    {
        double distNm = GeoMath.DistanceNm(subject.Position, reference.Position);
        double distFt = distNm * FtPerNm;

        (MovementState refState, double? _) = Classify(reference);

        if (refState == MovementState.Pushing)
        {
            return distFt > PushbackBufferFt;
        }

        (MovementState subState, double? _) = Classify(subject);
        if (layout is not null && subState == MovementState.Taxiing && refState == MovementState.Taxiing)
        {
            return !ShareUpcomingNode(subject, reference);
        }

        if (refState == MovementState.Stationary)
        {
            (MovementState _, double? subDir) = Classify(subject);
            if (subDir is null || subject.GroundSpeed <= 0)
            {
                return true;
            }

            (double _, double refTrailDist) = GetSeparation(reference, subject);
            if (distFt > refTrailDist)
            {
                return true;
            }

            double bearing = GeoMath.BearingTo(subject.Position, reference.Position);
            return HeadingDifference(subDir.Value, bearing) >= 90;
        }

        return distFt > OppositeStopDistanceFt;
    }

    // --- Classification ---

    /// <summary>
    /// True when the aircraft is genuinely at rest: near-stopped AND not commanding forward speed. A phase
    /// that is commanding speed is a mover however slowly it happens to be rolling — <c>LineUpPhase</c>
    /// drives at a 2 kt lineup speed, below <see cref="HeldStationarySpeedKts"/>, so judging it by
    /// instantaneous speed alone made a lining-up aircraft a parked obstacle every time a conflict pin had
    /// just zeroed its speed, and it crept through the aircraft ahead one sub-tick at a time (#409).
    /// A held or lined-up-and-waiting aircraft pins <c>TargetSpeed</c> to 0, so it still reads as at rest.
    /// </summary>
    private static bool IsAtRest(AircraftState ac) => IsAtRest(ac.GroundSpeed, ac.Targets.TargetSpeed);

    private static bool IsAtRest(double groundSpeedKts, double? targetSpeedKts) => (groundSpeedKts < HeldStationarySpeedKts) && !(targetSpeedKts > 0);

    private static (MovementState State, double? MoveDirection) Classify(AircraftState ac)
    {
        if (ac.IsShadow)
        {
            // A stopped shadow is a passable obstacle (wingtip clearance applies); a moving one is External.
            return ac.GroundSpeed > 0 ? (MovementState.External, ac.TrueHeading.Degrees) : (MovementState.Stationary, null);
        }

        // Cleared to taxi, or pushed, but still on its stand, it is a parked aircraft to everyone else.
        if (StandPresence.IsParkedOnStandForOthers(ac))
        {
            return (MovementState.Stationary, null);
        }

        bool underTug = IsUnderTug(ac);

        if (RestsForClassify(ac, underTug))
        {
            return (MovementState.Stationary, null);
        }

        if (ac.Ground.PushbackTrueHeading is { } pushHdg)
        {
            return (MovementState.Pushing, pushHdg.Degrees);
        }

        if (FollowingPhase.DrivenRouteOf(ac)?.CurrentSegment is not null)
        {
            return (MovementState.Taxiing, ac.TrueHeading.Degrees);
        }

        if (RestsWithNoRoute(ac, underTug))
        {
            return (MovementState.Stationary, null);
        }

        return (MovementState.Untracked, ac.TrueHeading.Degrees);
    }

    /// <summary>
    /// An aircraft on a tug (push or pull) is never Stationary, at whatever speed: the move is running and only
    /// a limit is holding it. Physics nulls Targets.TargetSpeed the moment IAS reaches a zero limit, so
    /// Classify's rest gates (RestsForClassify, RestsWithNoRoute) would call a tug move stopped by the outline rule Stationary on the very next
    /// pass; the pair then drops out of resolution, no limit is issued, the tug accelerates for one sub-tick,
    /// and the aircraft inches into whatever it was stopped for at about 0.2 ft/s. A push never hit this —
    /// Classify's Ground.PushbackTrueHeading check calls it Pushing whatever its speed — but a pull clears that
    /// heading and so fell through to the rest gates. Same shape as #407 and #409 in RestsForClassify: a phase that is
    /// actively driving the aircraft is a mover, not an obstacle. A controller hold (IsImmobile) is different
    /// and still counts: PushbackPhase.OnTick brakes the tow to a stop at the towbar rate and returns while it
    /// is in force, so a held tug move is a mover until it is at rest and a passable obstacle after that.
    /// </summary>
    private static bool IsUnderTug(AircraftState ac) => ac.Phases?.CurrentPhase is PushbackPhase { Status: Phases.PhaseStatus.Active };

    /// <summary>
    /// The first two rest gates of <see cref="Classify"/>, in its order: a resting-named phase at rest, then a controller hold
    /// at rest. The no-route stopped gate (<see cref="RestsWithNoRoute"/>) stays after the Pushing and Taxiing checks.
    /// </summary>
    private static bool RestsForClassify(AircraftState ac, bool underTug)
    {
        // A stationary-named phase only counts as Stationary while the aircraft is
        // actually at rest. LineUpPhase ("LiningUp") in particular actively drives the
        // aircraft from the hold-short onto the runway centerline — classifying it as
        // parked put a lining-up/LUAW pair into the no-op Stationary bucket, and the
        // lining-up aircraft drove straight through the one holding in position
        // (issue #409). Same shape as the held-but-moving gate below (#407).
        if (!underTug && IsRestingPhaseName(ac.Phases?.CurrentPhase?.Name) && IsAtRest(ac))
        {
            return true;
        }

        // Controller-held aircraft (HOLDPOSITION or GIVEWAY) are functionally parked
        // until released — they won't move until the resume condition fires
        // (FlightPhysics.UpdateGiveWayResume for GIVEWAY geometry, or operator RES
        // for either). Treat them as Stationary so other aircraft can pass laterally
        // beside them when wingspan clearance allows. Without this, a held aircraft
        // on a taxiway would block every passing aircraft via closing-proximity.
        // Only while actually near-stationary, though: during the deceleration window
        // (or any state that leaves a held aircraft rolling) it must keep participating
        // as a mover, or a held head-on pair drops out of resolution entirely and the
        // aircraft drive through each other (issue #407).
        return (ac.Ground.IsImmobile) && IsAtRest(ac);
    }

    // A stopped aircraft with no route is an obstacle — unless it is commanding forward speed, or is on a
    // tug, in which case it is a mover that a conflict pin is holding at zero this instant, and it keeps its
    // heading-based closing direction so the pin survives the next sub-tick.
    private static bool RestsWithNoRoute(AircraftState ac, bool underTug) => !underTug && (ac.GroundSpeed <= 0) && !(ac.Targets.TargetSpeed > 0);

    /// <summary>
    /// Whether <paramref name="other"/> is in <paramref name="follower"/>'s <c>FOLLOWG</c> lead chain: its lead (the aircraft its
    /// <see cref="FollowingPhase.TargetCallsign"/> names), that lead's lead while it is following too, and so on, looked up in
    /// <paramref name="byCallsign"/>. The walk takes at most one step per aircraft in <paramref name="byCallsign"/>, so a chain
    /// that comes back on itself ends. A sibling follower of the same lead is not in the chain. What the detector does with such a
    /// pair is <see cref="LeadChainExemptionOf"/>.
    /// </summary>
    private static bool IsInLeadChainOf(AircraftState follower, AircraftState other, Dictionary<string, AircraftState> byCallsign)
    {
        AircraftState? current = follower;
        for (int step = 0; (step < byCallsign.Count) && (current?.Phases?.CurrentPhase is FollowingPhase follow); step++)
        {
            if (string.Equals(follow.TargetCallsign, other.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            current = byCallsign.GetValueOrDefault(follow.TargetCallsign);
        }

        return false;
    }

    /// <summary>Which side of a pair the lead-chain exemption leaves unlimited (<see cref="LeadChainExemptionOf"/>).</summary>
    private enum LeadChainExemption
    {
        None,
        A,
        B,
        Both,
    }

    /// <summary>
    /// Which of <paramref name="a"/> and <paramref name="b"/> the detector leaves unlimited against the other because one is in the
    /// other's <c>FOLLOWG</c> lead chain (<see cref="IsInLeadChainOf"/>). A follower is exempt toward every aircraft in its lead
    /// chain; a lead in that chain is exempt from its follower only while it is not closing on it
    /// (<see cref="ClosingOnFollower"/>, returned as the closing clause for the log). Both when neither is limited, so the pair is
    /// not resolved at all; None when neither is in the other's chain.
    /// </summary>
    private static (LeadChainExemption Exemption, string? Closing) LeadChainExemptionOf(
        AircraftState a,
        MovementState stateA,
        AircraftState b,
        MovementState stateB,
        Dictionary<string, AircraftState> byCallsign
    )
    {
        bool aFollowsB = IsInLeadChainOf(a, b, byCallsign);
        bool bFollowsA = IsInLeadChainOf(b, a, byCallsign);
        string? aClosing = bFollowsA ? ClosingOnFollower(a, stateA, b) : null;
        string? bClosing = aFollowsB ? ClosingOnFollower(b, stateB, a) : null;
        bool aExempt = aFollowsB || (bFollowsA && (aClosing is null));
        bool bExempt = bFollowsA || (aFollowsB && (bClosing is null));
        LeadChainExemption exemption = (aExempt, bExempt) switch
        {
            (true, true) => LeadChainExemption.Both,
            (true, false) => LeadChainExemption.A,
            (false, true) => LeadChainExemption.B,
            _ => LeadChainExemption.None,
        };
        return (exemption, aClosing ?? bClosing);
    }

    /// <summary>
    /// How <paramref name="lead"/> is closing on <paramref name="follower"/>, for the log, or null when it is not: pushing with
    /// its push track toward it (<see cref="FollowingPhase.LeadTracksTowardFollower"/>), or coming back along its own trail
    /// toward it (<see cref="ReEnteringTrailToward"/>). A push away from the follower is not closing on it.
    /// </summary>
    private static string? ClosingOnFollower(AircraftState lead, MovementState leadState, AircraftState follower)
    {
        if (leadState == MovementState.Pushing)
        {
            return FollowingPhase.LeadTracksTowardFollower(follower, lead) ? "pushing toward it" : null;
        }

        return ReEnteringTrailToward(lead, follower);
    }

    /// <summary>
    /// How <paramref name="lead"/> is re-entering its own <see cref="AircraftGroundOps.TaxiEdgeTrail"/> with
    /// <paramref name="follower"/> standing on a trail edge, for the log, or null when it is not. It is retracing its trail when
    /// the edge it is on (<see cref="TaxiEdgeLocator.DrivenEdgeUnder"/>) is a trail edge older than the newest
    /// (<see cref="IsRetracing"/>); it is coming back over the fillet arc it came round onto its newest trail edge
    /// (<see cref="IsReturningOverArc"/>); or, on that newest edge itself (<see cref="IsOnNewestEdge"/>), it has turned about when
    /// its track points back toward the node it entered the edge from (<see cref="IsTurnedAboutOnNewestEdge"/>). A lead on an edge
    /// its trail does not hold yet is on new ground; it, one rounding a fillet arc outbound, and one whose follower waits on a
    /// taxiway the lead never used are not re-entering.
    /// </summary>
    private static string? ReEnteringTrailToward(AircraftState lead, AircraftState follower)
    {
        TaxiEdgeTrail trail = lead.Ground.TaxiEdgeTrail;
        if ((lead.Ground.Layout is not { } layout) || (trail.Newest is not { } newest) || !IsOnTrail(layout, follower, trail))
        {
            return null;
        }

        GroundEdge? leadEdge = TaxiEdgeLocator.DrivenEdgeUnder(layout, lead.Position, (newest.NodeA, newest.NodeB));
        if (IsRetracing(trail, leadEdge))
        {
            return "retracing its trail";
        }

        if (IsReturningOverArc(layout, lead, newest, trail))
        {
            return "coming back over the fillet arc it came round";
        }

        bool onNewest = IsOnNewestEdge(layout, lead, newest, leadEdge);
        return (onNewest && IsTurnedAboutOnNewestEdge(layout, lead, newest)) ? "turned about on its newest trail edge" : null;
    }

    /// <summary>
    /// Whether <paramref name="lead"/> stands on <paramref name="newest"/>, its newest trail edge. With a driven route whose
    /// current segment is a straight edge, it is on that edge: just past a fillet arc whose radius shrank, the locator still
    /// finds the edge before the arc under it. With none, or while that route turns it about on the newest edge
    /// (<see cref="IsTurningAboutOn"/>), the edge found under it, <paramref name="leadEdge"/>, is the newest edge, or it is no
    /// farther from the newest edge than from the one found — at the node the two share it stands on both. On an edge its
    /// trail does not hold yet, it is on new ground.
    /// </summary>
    private static bool IsOnNewestEdge(AirportGroundLayout layout, AircraftState lead, TaxiTrailEdge newest, GroundEdge? leadEdge)
    {
        TaxiRoute? route = FollowingPhase.DrivenRouteOf(lead);
        if (!IsTurningAboutOn(route, newest) && (route?.CurrentSegment?.Edge.Edge is GroundEdge driving))
        {
            return newest.Is(driving);
        }

        if (leadEdge is null)
        {
            return false;
        }

        return newest.Is(leadEdge)
            || (
                (newest.Resolve(layout) is { } newestEdge)
                && (
                    GeoMath.DistanceToSegmentFt(lead.Position, newestEdge.Nodes[0].Position, newestEdge.Nodes[1].Position)
                    <= GeoMath.DistanceToSegmentFt(lead.Position, leadEdge.Nodes[0].Position, leadEdge.Nodes[1].Position)
                )
            );
    }

    /// <summary>
    /// Whether <paramref name="route"/> is still turning its aircraft about from the far end of the edge it stood mid-way along
    /// (<see cref="TaxiTurnAboutShape.FromFarEnd"/>) toward a node of <paramref name="newest"/>: its current segment is then the
    /// drive back along that edge, or the edge on from the target beyond it, never the edge the aircraft is driving.
    /// </summary>
    private static bool IsTurningAboutOn(TaxiRoute? route, TaxiTrailEdge newest) =>
        (route is { PendingTurnAboutShape: TaxiTurnAboutShape.FromFarEnd, TurnAboutTargetNodeId: int target }) && newest.Touches(target);

    /// <summary>
    /// Whether <paramref name="follower"/> stands on an edge of <paramref name="trail"/> (<see cref="TaxiEdgeLocator.DrivenEdgeUnder"/>).
    /// </summary>
    private static bool IsOnTrail(AirportGroundLayout layout, AircraftState follower, TaxiEdgeTrail trail)
    {
        (int NodeA, int NodeB)? lastEdge = follower.Ground.TaxiEdgeTrail.Newest is { } newest ? (newest.NodeA, newest.NodeB) : null;
        if (TaxiEdgeLocator.DrivenEdgeUnder(layout, follower.Position, lastEdge) is not { } followerEdge)
        {
            return false;
        }

        foreach (TaxiTrailEdge driven in trail.Edges)
        {
            if (driven.Is(followerEdge))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="leadEdge"/>, the edge the lead is on, is an edge of <paramref name="trail"/> older than its newest:
    /// driven earlier and come back to. The edge just before the newest counts only when the two share no node, a fillet arc or
    /// an edge driven between two records lying between them: where they meet at a junction node, a lead at that node can read
    /// as on either, and one that has driven back past it is on the older edge for at most the second until the next record,
    /// which puts that edge further back in the trail. False when the lead is on no edge.
    /// </summary>
    private static bool IsRetracing(TaxiEdgeTrail trail, GroundEdge? leadEdge)
    {
        if (leadEdge is null)
        {
            return false;
        }

        IReadOnlyList<TaxiTrailEdge> edges = trail.Edges;
        int beforeNewest = edges.Count - 2;
        for (int i = 0; i < beforeNewest; i++)
        {
            if (edges[i].Is(leadEdge))
            {
                return true;
            }
        }

        return (beforeNewest >= 0) && edges[beforeNewest].Is(leadEdge) && !SharesANode(edges[beforeNewest], edges[^1]);
    }

    private static bool SharesANode(TaxiTrailEdge a, TaxiTrailEdge b) => b.Touches(a.NodeA) || b.Touches(a.NodeB);

    /// <summary>
    /// Whether <paramref name="lead"/> is coming back over the fillet arc it came round onto <paramref name="newest"/>, its
    /// newest trail edge: it is on an arc ending at the node it entered that edge from (<see cref="ArcFromEntryUnder"/>) and, at
    /// its other end, at a node of an older edge of <paramref name="trail"/>, its track (its pushback track on a tug, else its
    /// heading) within 90° of the arc's direction toward that other end. An arc rounded outbound meets the newest edge at its far
    /// end, and one onto new ground ends at no older trail node, so neither is coming back.
    /// </summary>
    private static bool IsReturningOverArc(AirportGroundLayout layout, AircraftState lead, TaxiTrailEdge newest, TaxiEdgeTrail trail)
    {
        if (!layout.Nodes.TryGetValue(newest.EntryNodeId, out GroundNode? entry) || (ArcFromEntryUnder(layout, lead, entry, newest) is not { } onArc))
        {
            return false;
        }

        GroundNode far = onArc.Arc.OtherNode(entry);
        if (!IsNodeOfAnOlderEdge(trail, far.Id))
        {
            return false;
        }

        double alongDeg = onArc.Arc.ToBezier().TangentBearing(onArc.T);
        double towardFarDeg = (far.Id == onArc.Arc.Nodes[0].Id) ? (alongDeg + 180.0) % 360.0 : alongDeg;
        return TaxiEdgeTrail.TracksWithin90Of(lead, towardFarDeg);
    }

    /// <summary>
    /// The fillet arc ending at <paramref name="entry"/>, the node <paramref name="lead"/> entered <paramref name="newest"/> from,
    /// that the lead is on, with the parameter of the arc's curve nearest it: its driven route's current segment when that is such
    /// an arc (close to the arc's end a straight edge there can be nearer than the curve), else the arc
    /// <see cref="TaxiEdgeLocator.FilletArcEndingAt"/> finds under it. Null when it is on none.
    /// </summary>
    private static (GroundArc Arc, double T)? ArcFromEntryUnder(
        AirportGroundLayout layout,
        AircraftState lead,
        GroundNode entry,
        TaxiTrailEdge newest
    )
    {
        if (
            (FollowingPhase.DrivenRouteOf(lead)?.CurrentSegment?.Edge.Edge is GroundArc { IsRunwayCenterline: false } driving)
            && ((driving.Nodes[0].Id == entry.Id) || (driving.Nodes[1].Id == entry.Id))
        )
        {
            return (driving, TaxiEdgeLocator.ClosestT(driving, lead.Position));
        }

        return TaxiEdgeLocator.FilletArcEndingAt(layout, lead.Position, entry, (newest.NodeA, newest.NodeB));
    }

    /// <summary>Whether <paramref name="nodeId"/> is an end node of an edge of <paramref name="trail"/> older than its newest.</summary>
    private static bool IsNodeOfAnOlderEdge(TaxiEdgeTrail trail, int nodeId)
    {
        IReadOnlyList<TaxiTrailEdge> edges = trail.Edges;
        for (int i = 0; i < (edges.Count - 1); i++)
        {
            if (edges[i].Touches(nodeId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="lead"/>, on <paramref name="newest"/>, its newest trail edge, has its track (its pushback track on
    /// a tug, else its heading) within 90° of the bearing to the node it entered that edge from
    /// (<see cref="TaxiTrailEdge.EntryNodeId"/>). Never while it rounds a fillet arc (<see cref="IsRoundingArc"/>), where the
    /// turn swings its heading back past that node before it reaches new ground.
    /// </summary>
    private static bool IsTurnedAboutOnNewestEdge(AirportGroundLayout layout, AircraftState lead, TaxiTrailEdge newest)
    {
        if (!layout.Nodes.TryGetValue(newest.EntryNodeId, out GroundNode? entry) || IsRoundingArc(layout, lead, newest))
        {
            return false;
        }

        return TaxiEdgeTrail.TracksWithin90Of(lead, GeoMath.BearingTo(lead.Position, entry.Position));
    }

    /// <summary>
    /// Whether <paramref name="lead"/> is on a fillet arc: its driven route's current segment is a <see cref="GroundArc"/>, or it
    /// stands on an arc meeting <paramref name="newest"/> (<see cref="TaxiEdgeLocator.FilletArcRounding"/>).
    /// </summary>
    private static bool IsRoundingArc(AirportGroundLayout layout, AircraftState lead, TaxiTrailEdge newest) =>
        (FollowingPhase.DrivenRouteOf(lead)?.CurrentSegment?.Edge.Edge is GroundArc)
        || (TaxiEdgeLocator.FilletArcRounding(layout, lead.Position, (newest.NodeA, newest.NodeB)) is not null);

    /// <summary>
    /// A pair in which only the lead is limited (<see cref="LeadChainExemptionOf"/>): both aircraft's limits as they stood before
    /// the pair was resolved, and how many wait-for edges the pass had noted then (<see cref="WaitEdgeMark"/>).
    /// <see cref="Before"/> clears both, so what the pair's resolution writes to each is read on its own in <see cref="Finish"/>,
    /// whatever earlier pairs in the pass had already set.
    /// </summary>
    private readonly record struct OneSidedPair(
        AircraftState Follower,
        AircraftState Lead,
        GroundLimits FollowerBefore,
        GroundLimits LeadBefore,
        int WaitEdgeMark
    )
    {
        internal static OneSidedPair Before(AircraftState follower, AircraftState lead)
        {
            var pair = new OneSidedPair(follower, lead, GroundLimits.Of(follower), GroundLimits.Of(lead), WaitEdgeCount);
            GroundLimits.None.RestoreTo(follower);
            GroundLimits.None.RestoreTo(lead);
            return pair;
        }

        /// <summary>
        /// Puts the follower's limits back as they were, since it is exempt toward its lead chain, with the wait-for edges the pair
        /// gave it dropped (<see cref="DropWaitEdgesSince"/>), and merges what the pair's
        /// resolution wrote to the lead into the lead's earlier limits (<see cref="GroundLimits.Merge"/>). When the resolution
        /// limited the follower and not the lead, the lead yields to its follower instead (<see cref="TransferredLimitKts"/>), so
        /// a follower that cannot yield never lets its closing lead drive into it — unless the resolution released the lead,
        /// <paramref name="releasedPusher"/> being a push it let continue past the follower holding for it
        /// (<see cref="TryResolveGiveWayToPushback"/>).
        /// </summary>
        internal void Finish(double distFt, AircraftState? releasedPusher, Action<string>? diagnosticLog)
        {
            var followerWritten = GroundLimits.Of(Follower);
            FollowerBefore.RestoreTo(Follower);
            DropWaitEdgesSince(Follower, WaitEdgeMark);
            if (
                (Lead.Ground.SpeedLimit is null)
                && (followerWritten.SpeedLimit is { } movedKts)
                && !ReferenceEquals(releasedPusher, Lead)
                && (TransferredLimitKts(movedKts, distFt) is { } leadKts)
            )
            {
                diagnosticLog?.Invoke($"  [LeadChain] {Lead.Callsign} yields to its follower {Follower.Callsign}: limit={leadKts:F1}");
                ApplyMinLimit(
                    Lead,
                    leadKts,
                    new LimitCause("closing on its follower", Follower, distFt, distFt - DefaultStopDistanceFt, StopClosure.None),
                    EdgeKind.Hard
                );
                Lead.Ground.AutoYieldTarget = Follower.Callsign;
                Lead.Ground.AutoYieldIsFollowing = false;
            }

            GroundLimits.Merge(LeadBefore, GroundLimits.Of(Lead)).RestoreTo(Lead);
        }

        /// <summary>
        /// The limit (kt) the lead takes for the <paramref name="movedKts"/> the resolution gave its follower: a stop stays a stop;
        /// any other limit carries over, and <see cref="ApplyMinLimit"/> raises it to the speed the lead can still brake down from
        /// over the next detector pass (<see cref="FlooredLimitKts"/>). Null for a trail match (<see cref="TrailMatchKts"/>: the
        /// lead's own ground speed, floored for the follower), which only holds the follower behind the lead and asks nothing of
        /// the lead.
        /// </summary>
        private double? TransferredLimitKts(double movedKts, double distFt)
        {
            if (movedKts <= 0.0)
            {
                return 0.0;
            }

            if (movedKts == TrailMatchKts(Follower, Lead, distFt))
            {
                return null;
            }

            return movedKts;
        }
    }

    /// <summary>The limit and yield target an aircraft carries, put back on it after a pair it is exempt from.</summary>
    private readonly record struct GroundLimits(double? SpeedLimit, string? AutoYieldTarget, bool AutoYieldIsFollowing)
    {
        /// <summary>No limit and no yield target, as every aircraft starts a detector pass.</summary>
        internal static readonly GroundLimits None = new(null, null, false);

        internal static GroundLimits Of(AircraftState ac) => new(ac.Ground.SpeedLimit, ac.Ground.AutoYieldTarget, ac.Ground.AutoYieldIsFollowing);

        /// <summary>
        /// The lower of the two limits (no limit being the highest), with the yield target that goes with it — or, when that side
        /// names none, the other side's; <paramref name="earlier"/> wins a tie.
        /// </summary>
        internal static GroundLimits Merge(GroundLimits earlier, GroundLimits pair)
        {
            bool pairWins = (pair.SpeedLimit is { } pairKts) && ((earlier.SpeedLimit is not { } earlierKts) || (pairKts < earlierKts));
            (GroundLimits winner, GroundLimits other) = pairWins ? (pair, earlier) : (earlier, pair);
            GroundLimits yieldSide = winner.AutoYieldTarget is not null ? winner : other;
            return new GroundLimits(winner.SpeedLimit, yieldSide.AutoYieldTarget, yieldSide.AutoYieldIsFollowing);
        }

        internal void RestoreTo(AircraftState ac)
        {
            ac.Ground.SpeedLimit = SpeedLimit;
            ac.Ground.AutoYieldTarget = AutoYieldTarget;
            ac.Ground.AutoYieldIsFollowing = AutoYieldIsFollowing;
        }
    }

    /// <summary>
    /// The pair's kind, in order: both stationary, then either pushing (<see cref="PairKind.Pushback"/>), then a taxiing pair on a
    /// layout (<see cref="ClassifyTaxiingPair"/>), else <see cref="PairKind.Crossing"/>.
    /// </summary>
    private static PairKind ClassifyPair(AircraftState a, MovementState stateA, AircraftState b, MovementState stateB, AirportGroundLayout? layout)
    {
        if ((stateA == MovementState.Stationary) && (stateB == MovementState.Stationary))
        {
            return PairKind.Stationary;
        }

        if ((stateA == MovementState.Pushing) || (stateB == MovementState.Pushing))
        {
            return PairKind.Pushback;
        }

        return IsTaxiingPairOnLayout(stateA, stateB, layout) ? ClassifyTaxiingPair(a, b) : PairKind.Crossing;
    }

    /// <summary>Whether both aircraft are taxiing and there is a layout to judge their routes on.</summary>
    private static bool IsTaxiingPairOnLayout(MovementState stateA, MovementState stateB, AirportGroundLayout? layout) =>
        (layout is not null) && (stateA == MovementState.Taxiing) && (stateB == MovementState.Taxiing);

    /// <summary>
    /// A taxiing pair's kind: on the same edge, trailing or head-on (<see cref="SameEdgeKind"/>); else converging when their
    /// driven routes share an upcoming node; else <see cref="PairKind.Crossing"/>.
    /// </summary>
    private static PairKind ClassifyTaxiingPair(AircraftState a, AircraftState b)
    {
        if (SameEdgeKind(a, b) is { } sameEdge)
        {
            return sameEdge;
        }

        TaxiRoute? routeA = FollowingPhase.DrivenRouteOf(a);
        TaxiRoute? routeB = FollowingPhase.DrivenRouteOf(b);
        return (routeA is not null) && (routeB is not null) && (FindSharedUpcomingNode(routeA, routeB) is not null)
            ? PairKind.Converging
            : PairKind.Crossing;
    }

    /// <summary>
    /// <see cref="PairKind.SameEdgeTrailing"/> or <see cref="PairKind.SameEdgeHeadOn"/> when both aircraft's current segments lie
    /// on the same edge (heading to the same node, or to each other's); null when either has no current segment or they differ.
    /// </summary>
    private static PairKind? SameEdgeKind(AircraftState a, AircraftState b)
    {
        TaxiRouteSegment? segA = FollowingPhase.DrivenRouteOf(a)?.CurrentSegment;
        TaxiRouteSegment? segB = FollowingPhase.DrivenRouteOf(b)?.CurrentSegment;
        if ((segA is null) || (segB is null) || !IsSameEdge(segA, segB))
        {
            return null;
        }

        return segA.ToNodeId == segB.ToNodeId ? PairKind.SameEdgeTrailing : PairKind.SameEdgeHeadOn;
    }

    /// <summary>Whether two segments join the same two nodes, either way round.</summary>
    private static bool IsSameEdge(TaxiRouteSegment segA, TaxiRouteSegment segB) =>
        ((segA.FromNodeId == segB.FromNodeId) && (segA.ToNodeId == segB.ToNodeId))
        || ((segA.FromNodeId == segB.ToNodeId) && (segA.ToNodeId == segB.FromNodeId));

    // --- Conflict resolution ---

    private static void ResolveSameEdgeTrailing(AircraftState a, AircraftState b, double distFt, Action<string>? diagnosticLog)
    {
        if ((FollowingPhase.DrivenRouteOf(a)?.CurrentSegment is not { } segA) || (FollowingPhase.DrivenRouteOf(b)?.CurrentSegment is not { } segB))
        {
            return;
        }

        // The two are nose-to-tail on one edge, so the one to cap is whichever has less progress along it
        // (AlongEdgeNm); ordering them any other way caps the aircraft in front.
        double alongA = AlongEdgeNm(a, segA);
        double alongB = AlongEdgeNm(b, segB);

        diagnosticLog?.Invoke(
            $"  [SameEdgeTrailing] edge={segA.FromNodeId}→{segA.ToNodeId}: {a.Callsign} along={alongA:F4}nm, {b.Callsign} along={alongB:F4}nm"
        );

        if (alongA < alongB)
        {
            ApplyTrailLimit(a, b, distFt);
            a.Ground.AutoYieldTarget = b.Callsign;
            a.Ground.AutoYieldIsFollowing = true;
        }
        else
        {
            ApplyTrailLimit(b, a, distFt);
            b.Ground.AutoYieldTarget = a.Callsign;
            b.Ground.AutoYieldIsFollowing = true;
        }
    }

    private static void ResolveSameEdgeHeadOn(AircraftState a, AircraftState b, double distFt, Action<string>? diagnosticLog)
    {
        if (distFt > OppositeStopDistanceFt)
        {
            diagnosticLog?.Invoke($"  [SameEdgeHeadOn] {distFt:F0}ft > {OppositeStopDistanceFt:F0}ft, no action yet");
            return;
        }

        // Pick the holder deterministically so the pair doesn't deadlock. Real
        // ATC would re-route here, but the sim's job is at least to leave one
        // aircraft able to proceed instead of pinning both indefinitely. The
        // ground priority order picks it (SameEdgeHeadOnCall).
        PriorityCall call = SameEdgeHeadOnCall(a, b);
        AircraftState holder = call.Holder;
        AircraftState mover = ReferenceEquals(holder, a) ? b : a;

        diagnosticLog?.Invoke($"  [SameEdgeHeadOn] dist={distFt:F0}ft, by={call.Reason}, holder={holder.Callsign}, mover={mover.Callsign}");

        // The mover is released as every mutual stop releases its goer: it never drives its outline into the holder's.
        HoldOneReleaseOther(new MutualStop(holder, mover, call.Reason, "same-edge head-on hold", distFt), diagnosticLog);
    }

    /// <summary>
    /// Resolves a Converging pair (routes share an upcoming node from different edges). Slows the
    /// yielder (the aircraft the ground priority order holds) and annotates it with the winner as
    /// its auto-yield target. Returns the chosen <b>winner</b> (the aircraft the priority order
    /// picks: the lead-chain relation, physics, runway rank and the other global keys, then the
    /// nearer aircraft) so the caller's closing-proximity safety net can let it proceed instead of
    /// pinning both; returns <c>null</c> when no decision was made (no shared node, or the ETA gate
    /// cleared the crossing).
    /// </summary>
    private static ConvergenceCall? ResolveConvergence(AircraftState a, AircraftState b, AirportGroundLayout layout, Action<string>? diagnosticLog)
    {
        if ((FollowingPhase.DrivenRouteOf(a) is not { } routeA) || (FollowingPhase.DrivenRouteOf(b) is not { } routeB))
        {
            return null;
        }

        int? sharedNodeId = FindSharedUpcomingNode(routeA, routeB);
        if (sharedNodeId is null || !layout.Nodes.TryGetValue(sharedNodeId.Value, out GroundNode? node))
        {
            return null;
        }

        double distA = GeoMath.DistanceNm(a.Position, node.Position);
        double distB = GeoMath.DistanceNm(b.Position, node.Position);
        double distAFt = distA * FtPerNm;
        double distBFt = distB * FtPerNm;
        double conflictDistFt = GeoMath.DistanceNm(a.Position, b.Position) * FtPerNm;

        (AircraftState yielder, string yielderReason) = ConvergenceHolder(a, distAFt, b, distBFt, sharedNodeId);
        AircraftState winner = ReferenceEquals(yielder, a) ? b : a;
        double yielderDistFt = ReferenceEquals(yielder, a) ? distAFt : distBFt;
        double winnerDistFt = ReferenceEquals(yielder, a) ? distBFt : distAFt;

        // ETA gate: if the winner will clear the shared node well before the yielder reaches it, there
        // is no real conflict at the node — braking the yielder only slows it for a crossing that is
        // already clear. Estimate the winner's time to fully clear the node (it must be genuinely
        // moving for this to be trustworthy) and the yielder's time to arrive at an unrestricted taxi
        // speed (so a yielder already capped by this rule does not oscillate).
        if (winner.IndicatedAirspeed > ConvergenceMinWinnerSpeedKts)
        {
            double winnerLengthFt = AircraftLength.ResolveFt(winner.AircraftType);
            double winnerClearSec = (winnerDistFt + winnerLengthFt) / (winner.IndicatedAirspeed * FtPerNm / 3600.0);
            double yielderSpeedKts = Math.Max(yielder.IndicatedAirspeed, ConvergenceNominalTaxiSpeedKts);
            double yielderArriveSec = yielderDistFt / (yielderSpeedKts * FtPerNm / 3600.0);
            if (yielderArriveSec > winnerClearSec + ConvergenceClearanceBufferSec)
            {
                diagnosticLog?.Invoke(
                    $"  [Convergence] shared node={sharedNodeId.Value}: {winner.Callsign} clears in {winnerClearSec:F0}s, "
                        + $"{yielder.Callsign} arrives in {yielderArriveSec:F0}s — no slowdown (clears first)"
                );
                return null;
            }
        }

        double limitSpeed;
        if (conflictDistFt <= DefaultStopDistanceFt)
        {
            limitSpeed = 0;
        }
        else if (conflictDistFt <= ConvergenceSlowdownFt)
        {
            limitSpeed = SlowTaxiSpeedKts;
        }
        else
        {
            double t = Math.Clamp((yielderDistFt - ConvergenceSlowdownFt) / (ConvergenceLookaheadFt - ConvergenceSlowdownFt), 0, 1);
            limitSpeed = SlowTaxiSpeedKts + t * (15.0 - SlowTaxiSpeedKts);
        }

        // A yielder crossing a runway takes no slowdown, only the braking onto the stop once that is inside its own stopping
        // distance, or its ground speed held once that braking has bound (HasCrossingStopCurve, CrossingStopCurveKts), which
        // carries the curve on. The winner is still returned, so the closing safety net holds the yielder alone when both would
        // stop.
        if ((limitSpeed > 0) && HasCrossingStopCurve(yielder))
        {
            double roomFt = conflictDistFt - DefaultStopDistanceFt;
            StopClosure closure = ClosureOf(winner, yielder);
            double? curveKts = CrossingStopCurveKts(yielder, closure, roomFt);
            diagnosticLog?.Invoke(
                $"  [Convergence] shared node={sharedNodeId.Value}: {yielder.Callsign} yields to {winner.Callsign} crossing a runway, "
                    + $"stop curve={curveKts?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"}"
            );
            if (curveKts is { } crossingKts)
            {
                ApplyMinLimit(
                    yielder,
                    crossingKts,
                    new LimitCause(ConvergenceCrossingStopCurveReason, winner, conflictDistFt, roomFt, closure),
                    EdgeKind.Priority
                );
            }

            return new ConvergenceCall(winner, yielderReason);
        }

        // ApplyMinLimit floors the slowdown at the speed the yielder can still brake from over the next pass, with the room
        // left before DefaultStopDistanceFt; the stop branch (conflict inside it) is a genuine stop and stays at zero.
        diagnosticLog?.Invoke(
            $"  [Convergence] shared node={sharedNodeId.Value}: {a.Callsign} {distAFt:F0}ft away, {b.Callsign} {distBFt:F0}ft away "
                + $"→ {yielder.Callsign} yields to {winner.Callsign}, pairDist={conflictDistFt:F0}ft, limit={limitSpeed:F1}"
        );

        ApplyMinLimit(
            yielder,
            limitSpeed,
            new LimitCause("convergence", winner, conflictDistFt, conflictDistFt - DefaultStopDistanceFt, StopClosure.None),
            EdgeKind.Priority
        );
        yielder.Ground.AutoYieldTarget = winner.Callsign;
        return new ConvergenceCall(winner, yielderReason);
    }

    /// <summary>
    /// The speed (kt) <paramref name="aircraft"/> can still brake down from over the next detector pass
    /// (<see cref="DetectorIntervalSeconds"/>), at the rate it is braking at or its category's taxi rate: physics clamps the
    /// speed to <see cref="AircraftGroundOps.SpeedLimit"/> at once, so a limit below this would brake it harder than its brakes
    /// allow. When even that rate's stopping distance no longer fits in the <paramref name="roomFt"/> left before the stop ring,
    /// a floor at it lets the aircraft arrive at the ring still carrying speed it cannot shed there (the ring is an instant
    /// stop), so the floor is taken at the category's max-effort rate instead. For a crossing stop curve the stop counts the
    /// other aircraft's travel toward it while it stops (<paramref name="closure"/>, as <see cref="CrossingStopCurveKts"/> counts
    /// it); for every other limit <paramref name="closure"/> is <see cref="StopClosure.None"/>.
    /// </summary>
    private static double BrakingFloorKts(AircraftState aircraft, double roomFt, StopClosure closure)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double decelRate = aircraft.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(category);
        if (ClosingStopOverrunsRoom(aircraft.GroundSpeed, decelRate, closure, roomFt))
        {
            decelRate = CategoryPerformance.ExpediteExitDecelRate(category);
        }

        return aircraft.GroundSpeed - (decelRate * DetectorIntervalSeconds);
    }

    /// <summary>
    /// Closing-proximity safety net for a Converging pair. Runs <see cref="ComputeClosingLimit"/>
    /// both ways, exactly like <see cref="ApplyCrossingChecks"/> (head-on skipped), EXCEPT that
    /// when convergence has chosen a <paramref name="winner"/> and BOTH aircraft would be stopped
    /// (a merge mutual-stop) only the yielder is held, so the winner proceeds through the shared
    /// node instead of both deadlocking at zero. When <paramref name="winner"/> is null (the ETA
    /// gate cleared the crossing, or there is no shared node) it preserves the original symmetric
    /// behavior.
    /// </summary>
    private static void ApplyConvergenceClosing(
        AircraftState a,
        MovementState stateA,
        double? dirA,
        AircraftState b,
        MovementState stateB,
        double? dirB,
        double distFt,
        ConvergenceCall? convergence,
        Action<string>? diagnosticLog
    )
    {
        if (convergence is not { } call)
        {
            ApplyCrossingChecks(a, stateA, dirA, b, stateB, dirB, distFt, skipHeadOn: true, diagnosticLog);
            return;
        }

        AircraftState winner = call.Winner;
        bool winnerIsA = ReferenceEquals(winner, a);
        AircraftState yielder = winnerIsA ? b : a;
        double? winnerDir = winnerIsA ? dirA : dirB;
        MovementState winnerState = winnerIsA ? stateA : stateB;
        double? yielderDir = winnerIsA ? dirB : dirA;
        MovementState yielderState = winnerIsA ? stateB : stateA;

        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? winnerLimit = winnerDir is { } wd
            ? ComputeClosingLimit(winner, wd, yielder, yielderState, distFt, diagnosticLog)
            : null;
        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? yielderLimit = yielderDir is { } yd
            ? ComputeClosingLimit(yielder, yd, winner, winnerState, distFt, diagnosticLog)
            : null;

        if (winnerLimit is { Limit: <= 0 } && yielderLimit is { Limit: <= 0 })
        {
            diagnosticLog?.Invoke($"  [Convergence] merge mutual-stop: {yielder.Callsign} holds, {winner.Callsign} proceeds");
            HoldOneReleaseOther(new MutualStop(yielder, winner, call.Reason, "convergence merge hold", distFt), diagnosticLog);
            return;
        }

        if (winnerLimit is { } rw)
        {
            ApplyHolderLimit(winner, rw, yielder, distFt, ClosingEdgeKind(rw.Reason, yielderState));
        }
        if (yielderLimit is { } ry)
        {
            ApplyHolderLimit(yielder, ry, winner, distFt, ClosingEdgeKind(ry.Reason, winnerState));
        }
    }

    /// <summary>
    /// One aircraft's side of a pushback pair: the aircraft, the movement classification
    /// <see cref="Classify"/> gave it, and its direction of travel (null when it has none —
    /// a pusher's is the reciprocal of its nose heading). Bundled so the resolution helpers carry
    /// one argument per party instead of three.
    /// </summary>
    private readonly record struct PushbackParty(AircraftState Aircraft, MovementState State, double? Direction);

    /// <summary>
    /// Resolves a pair in which at least one aircraft is pushing back, within
    /// <see cref="PushbackBufferFt"/>. Each side is resolved independently — the two orders are
    /// equivalent (neither reads the other's cap) — except for the pusher-versus-mover case the
    /// independent sides cannot resolve, where <see cref="TryResolveGiveWayToPushback"/> takes the
    /// whole pair (both orderings are offered, and a pair with two pushers or two movers falls
    /// through to the symmetric calls unchanged). Returns the pusher when that give-way took the pair, since the
    /// give-way then settled the pusher's limit itself (no limit when it lets the push continue); else null.
    /// A push still waiting on its stand for the other pusher rests, so the pusher is held against it by
    /// <see cref="PushbackYieldForTraffic"/> as against any resting aircraft, and warned of one that parked late
    /// (<see cref="WarnHeldForLateParkedWaiter"/>); the waiting push stays held by its stand wait either way.
    /// </summary>
    private static AircraftState? ResolvePushbackYield(
        AircraftState a,
        MovementState stateA,
        double? dirA,
        AircraftState b,
        MovementState stateB,
        double? dirB,
        double distFt,
        Action<string>? diagnosticLog
    )
    {
        // A taxier holding before its turn for this push takes its hold, and the push owes it nothing.
        if (TryHoldTaxierForPush(a, b, distFt, diagnosticLog) || (distFt > PushbackBufferFt))
        {
            return null;
        }

        var partyA = new PushbackParty(a, stateA, dirA);
        var partyB = new PushbackParty(b, stateB, dirB);
        if (TryResolveSweptTugPair(partyA, partyB, distFt, diagnosticLog))
        {
            return null;
        }

        if (GiveWayToPushbackEitherWay(partyA, partyB, distFt, diagnosticLog) is { } releasedPusher)
        {
            return releasedPusher;
        }

        if (AreMutuallyYieldingPushers(partyA, partyB))
        {
            (AircraftState winner, string reason) = ChoosePushbackPairWinner(a, b);
            (PushbackParty loser, PushbackParty goes) = ReferenceEquals(winner, a) ? (partyB, partyA) : (partyA, partyB);
            diagnosticLog?.Invoke(
                $"    [Pushback] {loser.Aircraft.Callsign} holds for pushback {goes.Aircraft.Callsign} (mutual yield, {reason}): dist={distFt:F0}ft"
            );
            ResolvePushbackSide(loser, goes, distFt, EdgeKind.Priority, diagnosticLog);
            LetTieBreakWinnerGo(goes, loser, distFt, diagnosticLog);
            return null;
        }

        ResolvePushbackSide(partyA, partyB, distFt, EdgeKind.Hard, diagnosticLog);
        ResolvePushbackSide(partyB, partyA, distFt, EdgeKind.Hard, diagnosticLog);
        return null;
    }

    /// <summary>The give-way to a pushback (<see cref="TryResolveGiveWayToPushback"/>) with either aircraft as the pusher, or null.</summary>
    private static AircraftState? GiveWayToPushbackEitherWay(PushbackParty a, PushbackParty b, double distFt, Action<string>? diagnosticLog) =>
        TryResolveGiveWayToPushback(a, b, distFt, diagnosticLog) ?? TryResolveGiveWayToPushback(b, a, distFt, diagnosticLog);

    /// <summary>The reason a tug move stopped short of a zone it shares with a mover gives (<see cref="HoldTugShortOfZone"/>).</summary>
    private const string PushZoneHoldReason = "pushback zone hold";

    /// <summary>
    /// The reason a taxier held for a push gives: the zone hold short of a tug move's swept path (<see cref="HoldTaxierShortOfZone"/>)
    /// and the give-way to a pushback (<see cref="TryResolveGiveWayToPushback"/>).
    /// </summary>
    private const string GiveWayToPushbackReason = "give way to pushback";

    /// <summary>
    /// A tug move and a mover, the pair <see cref="ResolveSweptTugPair"/> judges by their swept paths: the towed aircraft and its
    /// running tug move, the mover (a routed taxier, a FOLLOWG follower, a runway crosser, a routeless mover or a moving
    /// live-traffic shadow) and its swept path (<see cref="MoverSweepOf"/>).
    /// </summary>
    private readonly record struct SweptTugPair(AircraftState Tug, PushbackPhase TugMove, AircraftState Mover, RemainingSweep MoverSweep);

    /// <summary>
    /// Judges a pushback pair by the two swept paths when one side is a running tug move and the other a mover with a swept path
    /// (<see cref="SweptTugPairOf"/>, either way round); returns whether it took the pair. Any other pushback pair (two tows, an
    /// aircraft at rest, a stopped mover with no speed commanded, a runway crosser whose slice is not built, any other phase) is
    /// left to the pushback rules. A pull leg against such a mover reaches the same call from the crossing pairs
    /// (<see cref="TryResolveSweptPullPair"/>).
    /// </summary>
    private static bool TryResolveSweptTugPair(PushbackParty a, PushbackParty b, double distFt, Action<string>? diagnosticLog) =>
        ((SweptTugPairOf(a, b) ?? SweptTugPairOf(b, a)) is { } pair) && ResolveSweptTugPair(pair, distFt, PushbackRules, diagnosticLog);

    /// <summary>
    /// The pair as a tug move and a mover: <paramref name="tug"/> in a running tug move (<see cref="RunningTugMove"/>, a push or a
    /// pull, moving or in its reversal dwell), and <paramref name="mover"/> on no tow by its phase (<see cref="IsOnATow"/>, whatever
    /// its movement state) with a swept path (<see cref="MoverSweepOf"/>). Null otherwise.
    /// </summary>
    private static SweptTugPair? SweptTugPairOf(PushbackParty tug, PushbackParty mover)
    {
        if ((RunningTugMove(tug.Aircraft) is not { } tugMove) || IsOnATow(mover.Aircraft))
        {
            return null;
        }

        return MoverSweepOf(mover) is { } sweep ? new SweptTugPair(tug.Aircraft, tugMove, mover.Aircraft, sweep) : null;
    }

    /// <summary>
    /// The swept path a tug move judges <paramref name="mover"/> by: a moving live-traffic shadow's straight line along its track
    /// (<see cref="ExtrapolatedSweep"/>; a stopped one has none); a routeless mover the detector held last pass, its straight line
    /// (<see cref="IsHeldRoutelessMover"/>); for an aircraft not at rest (<see cref="Rests(AircraftState)"/>), a
    /// routed taxier's path ahead (<see cref="TaxierRouteOf"/>, <see cref="TaxierTurnAboutSweep"/>), a FOLLOWG follower's driven route
    /// (<see cref="FollowerRouteSweep"/>), a runway crosser's path ahead (<see cref="CrossingPathSweep"/>), or, for a taxier with no
    /// route or an aircraft with no phase moving untracked, its straight line along its heading (<see cref="ExtrapolatedSweep"/>).
    /// Null for any other aircraft, and where its source has no path (no driven route, no slice built, no speed): the pair stays
    /// with the old rules.
    /// </summary>
    private static RemainingSweep? MoverSweepOf(PushbackParty mover)
    {
        AircraftState ac = mover.Aircraft;
        if (ac.IsShadow)
        {
            return (mover.State == MovementState.External) ? ExtrapolatedSweep(ac) : null;
        }

        if (IsHeldRoutelessMover(ac))
        {
            return ExtrapolatedSweep(ac);
        }

        if (Rests(ac))
        {
            return null;
        }

        return (TaxierRouteOf(ac) is { } taxi) ? TaxierTurnAboutSweep(ac, taxi.Phase, taxi.Route) : RoutelessSweepOf(mover);
    }

    /// <summary>
    /// Whether <paramref name="ac"/> is a routeless mover a swept pair held last pass (<see cref="_heldBySweptPairLastPass"/>): no phase or a
    /// taxi phase with no route it drives (<see cref="TaxierRouteOf"/>), under no controller hold and not parked on its stand. Stopped
    /// by that hold with no speed commanded, it would otherwise rest, and the pair would leave the swept paths while it is held.
    /// </summary>
    private static bool IsHeldRoutelessMover(AircraftState ac) =>
        (_heldBySweptPairLastPass?.Contains(ac) == true)
        && (ac.Phases?.CurrentPhase is null or TaxiingPhase)
        && !ac.Ground.IsImmobile
        && !StandPresence.IsParkedOnStandForOthers(ac)
        && (TaxierRouteOf(ac) is null);

    /// <summary>
    /// The swept path of <paramref name="mover"/>, not at rest and taxiing no route of its own (<see cref="MoverSweepOf"/>), by its
    /// phase: a FOLLOWG follower's driven route, a runway crosser's path ahead, the straight line of a taxier with no route or an
    /// aircraft with no phase moving untracked; null for any other phase.
    /// </summary>
    private static RemainingSweep? RoutelessSweepOf(PushbackParty mover) =>
        mover.Aircraft.Phases?.CurrentPhase switch
        {
            FollowingPhase => FollowerRouteSweep(mover.Aircraft),
            CrossingRunwayPhase crossing => CrossingPathSweep(mover.Aircraft, crossing),
            null or TaxiingPhase when mover.State == MovementState.Untracked => ExtrapolatedSweep(mover.Aircraft),
            _ => null,
        };

    /// <summary>
    /// The tug move <paramref name="ac"/> is running: its active <see cref="PushbackPhase"/>, a push or a pull, moving or in its
    /// reversal dwell, while it does not rest (<see cref="Rests(AircraftState)"/>: a tow the controller holds at rest mid-leg is a
    /// passable obstacle, not a running move). Null otherwise.
    /// </summary>
    private static PushbackPhase? RunningTugMove(AircraftState ac) =>
        ((ac.Phases?.CurrentPhase is PushbackPhase { Status: PhaseStatus.Active } tugMove) && !Rests(ac)) ? tugMove : null;

    /// <summary>
    /// Whether <paramref name="ac"/> is on a tow by its phase: a tug move (<see cref="PushbackPhase"/>) or a cleared tow braking to
    /// rest (<see cref="TugReleasePhase"/>), so two tows never make a swept tug pair.
    /// </summary>
    private static bool IsOnATow(AircraftState ac) => ac.Phases?.CurrentPhase is PushbackPhase or TugReleasePhase;

    /// <summary>
    /// Push or pull against a mover: the tug move's remaining run (<see cref="TugMoveRemainingSweep"/>) and the mover's swept path
    /// (<see cref="MoverSweepOf"/>: a routed taxier's path ahead, <see cref="TaxierTurnAboutSweep"/>, which is its plain path ahead
    /// when it is not turning about; a follower's or a crosser's route; a straight line for a routeless mover or a shadow) are crossed
    /// (<see cref="GroundOutlineSweep.PathCrossPath"/>). With no shared zone
    /// neither is limited, so a push goes on past traffic whose path never meets its own and a taxier already past the push's swept
    /// area keeps going. With one, the holder (<see cref="SweptHolder"/>: a side whose live pose is already in the zone goes,
    /// else <see cref="TugMoverHolder"/> decides) stops at its last clear sample before the zone
    /// (<see cref="PathCrossZone.LastClearAFt"/>, <see cref="PathCrossZone.LastClearBFt"/>), outside it, on a priority edge; the
    /// other is not limited by this pair. Decided again every pass, so the holder resumes once the paths no longer meet. A zone that
    /// begins at both live poses (its entry 0 ft along both paths) is a pose foul, a hard edge rather than a crossing of paths: the pair
    /// is handed back (false) to the caller's rules, <paramref name="handBackTo"/> (the pushback rules for a push,
    /// <see cref="PushbackRules"/>; <see cref="ResolveCrossing"/> for a pull, <see cref="CrossingRules"/>), which judge it as
    /// before, and so is a zone the tug is already in against a mover that never yields (<see cref="HandsSweptPairBack"/>);
    /// otherwise returns true.
    /// </summary>
    private static bool ResolveSweptTugPair(SweptTugPair pair, double distFt, string handBackTo, Action<string>? diagnosticLog)
    {
        RemainingSweep tugSweep = TugMoveRemainingSweep(pair.Tug, pair.TugMove);
        PathCrossZone? zone = GroundOutlineSweep.PathCrossPath(
            new PathCrossSide(
                tugSweep,
                GroundOutlineSize.Of(AircraftFootprint.FromType(pair.Tug.AircraftType), towedNoseFirst: tugSweep.TowedNoseFirst)
            ),
            new PathCrossSide(pair.MoverSweep, GroundOutlineSize.Of(AircraftFootprint.FromType(pair.Mover.AircraftType), towedNoseFirst: false))
        );
        if (zone is not { } shared)
        {
            diagnosticLog?.Invoke($"    [PushSweep] {pair.Tug.Callsign}/{pair.Mover.Callsign}: swept paths share no zone, no limit");
            return true;
        }

        if (HandsSweptPairBack(pair, shared, handBackTo, diagnosticLog))
        {
            return false;
        }

        (AircraftState holder, string reason) = SweptHolder(pair, shared);
        bool tugHolds = ReferenceEquals(holder, pair.Tug);

        diagnosticLog?.Invoke(
            $"    [PushSweep] {pair.Tug.Callsign}/{pair.Mover.Callsign}: zone entry {shared.EntryAFt:F1}ft/{shared.EntryBFt:F1}ft along, "
                + $"last clear {shared.LastClearAFt:F1}ft/{shared.LastClearBFt:F1}ft, {holder.Callsign} holds ({reason})"
        );
        if (tugHolds)
        {
            HoldTugShortOfZone(pair, shared.LastClearAFt, distFt, diagnosticLog);
        }
        else
        {
            HoldTaxierShortOfZone(pair, shared.LastClearBFt, distFt, diagnosticLog);
        }

        return true;
    }

    /// <summary>
    /// Whether the swept pair goes back to the caller's rules, <paramref name="handBackTo"/>: a zone that begins at both live poses
    /// (its entry 0 ft along both paths) is a pose foul, and a zone the tug's live pose is already in against a mover that never
    /// yields to a tow (<see cref="NeverYieldsToATow"/>: a live-traffic shadow, a runway crosser) would hold that mover, which is
    /// never held. Logs why.
    /// </summary>
    private static bool HandsSweptPairBack(SweptTugPair pair, PathCrossZone shared, string handBackTo, Action<string>? diagnosticLog)
    {
        if (shared.EntryAFt > 0.0)
        {
            return false;
        }

        if (shared.EntryBFt <= 0.0)
        {
            diagnosticLog?.Invoke(
                $"    [PushSweep] {pair.Tug.Callsign}/{pair.Mover.Callsign}: zone entry 0.0ft/0.0ft along, both live poses are in the zone, "
                    + $"left to {handBackTo}"
            );
            return true;
        }

        if (!NeverYieldsToATow(pair.Mover))
        {
            return false;
        }

        diagnosticLog?.Invoke(
            $"    [PushSweep] {pair.Tug.Callsign}/{pair.Mover.Callsign}: zone entry 0.0ft/{shared.EntryBFt:F1}ft along, the tow is in the zone "
                + $"of one that never yields, left to {handBackTo}"
        );
        return true;
    }

    /// <summary>
    /// The holder of a swept pair whose zone begins at no more than one live pose, and why: when exactly one side's zone entry is
    /// 0 ft (its live pose already in the zone, the goer passing through), that side goes and the other holds, whatever the keys
    /// say, so a hold that began on facts that lapse while the goer is in the zone (a vacating rank, a speed above the stationary
    /// threshold) never flips onto the side already in the zone; with neither in it, <see cref="TugMoverHolder"/> decides, each
    /// side judged over its last clear distance, where its hold would stop it.
    /// </summary>
    private static (AircraftState Holder, string Reason) SweptHolder(SweptTugPair pair, PathCrossZone shared)
    {
        if (shared.EntryAFt <= 0.0)
        {
            return (pair.Mover, OtherInTheZoneReason);
        }

        return (shared.EntryBFt <= 0.0)
            ? (pair.Tug, OtherInTheZoneReason)
            : TugMoverHolder(pair.Tug, shared.LastClearAFt, pair.Mover, shared.LastClearBFt);
    }

    /// <summary>What a swept push pair's pose foul is handed back to (<see cref="ResolveSweptTugPair"/>): the pushback rules.</summary>
    private const string PushbackRules = "the pushback rules";

    /// <summary>What a swept pull pair's pose foul is handed back to (<see cref="ResolveSweptTugPair"/>): <see cref="ResolveCrossing"/>.</summary>
    private const string CrossingRules = "the crossing rules";

    /// <summary>The reason a swept pair's holder gives when the other side's live pose is already in the zone (<see cref="SweptHolder"/>).</summary>
    private const string OtherInTheZoneReason = "the other is in the zone";

    /// <summary>
    /// Stops the pair's tug at its last clear sample before the zone it shares with the taxier, <paramref name="lastClearFt"/> along
    /// its remaining run, as <see cref="TugMoveLimit"/> stops it short of a parked aircraft: no limit further out than
    /// <see cref="TugMoveStopMarginFt"/>, else the towbar braking curve (<see cref="TugMoveBrakingLimitKts"/>), floored at the towbar
    /// rate (<see cref="TowbarBrakingFloorKts"/>) while that sample is still ahead, and a stop once it stands on it. A stop vetoes
    /// the finish short (<see cref="NoteTugTrafficStop"/>).
    /// </summary>
    private static void HoldTugShortOfZone(SweptTugPair pair, double lastClearFt, double distFt, Action<string>? diagnosticLog)
    {
        AircraftState tug = pair.Tug;
        double marginFt = TugMoveStopMarginFt(tug);
        if (lastClearFt > marginFt)
        {
            diagnosticLog?.Invoke($"    [PushSweep] {tug.Callsign}: last clear {lastClearFt:F1}ft along > margin({marginFt:F1}ft), no limit");
            return;
        }

        double curveKts = TugMoveBrakingLimitKts(tug, lastClearFt);
        double limitKts = lastClearFt > 0.0 ? Math.Max(curveKts, TowbarBrakingFloorKts(tug)) : curveKts;
        ApplyMinLimit(tug, limitKts, new LimitCause(PushZoneHoldReason, pair.Mover, distFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
        NoteTugTrafficStop(tug, limitKts);
        ShowZoneYield(tug, pair.Mover, limitKts, pair.TugMove.CommandedGearSpeedKts(tug));
        diagnosticLog?.Invoke(
            $"    [PushSweep] {tug.Callsign}: {PushZoneHoldReason} for {pair.Mover.Callsign}, stop at {lastClearFt:F1}ft along, "
                + $"limit={limitKts:F2}kt"
        );
    }

    /// <summary>
    /// Stops the pair's taxier at its last clear sample before the zone it shares with the tug, <paramref name="lastClearFt"/> along
    /// its path, on the stop curve at its taxi brake rate, as the taxier's hold for a tow is (<see cref="ComputeTaxierHold"/>), and
    /// records the hold for the next pass (<see cref="AircraftGroundOps.HeldBySweptPairLastPass"/>).
    /// </summary>
    private static void HoldTaxierShortOfZone(SweptTugPair pair, double lastClearFt, double distFt, Action<string>? diagnosticLog)
    {
        AircraftState taxier = pair.Mover;
        taxier.Ground.HeldBySweptPairLastPass = true;
        double limitKts = StopCurveKts(taxier.GroundSpeed, StopClosure.None, TaxierDecelRate(taxier), lastClearFt);
        var cause = new LimitCause(GiveWayToPushbackReason, pair.Tug, distFt, lastClearFt, StopClosure.None);
        ApplyMinLimit(taxier, limitKts, cause, EdgeKind.Priority);
        double appliedKts = FlooredLimitKts(taxier, limitKts, cause.RoomFt, cause.Closure);
        ShowZoneYield(taxier, pair.Tug, appliedKts, taxier.GroundSpeed);
        diagnosticLog?.Invoke(
            $"    [PushSweep] {taxier.Callsign}: {GiveWayToPushbackReason} {pair.Tug.Callsign}, stop at {lastClearFt:F1}ft along, "
                + $"limit={appliedKts:F2}kt"
        );
    }

    /// <summary>
    /// Names <paramref name="other"/> as <paramref name="holder"/>'s yield target (not following) when the zone hold, applied as
    /// <paramref name="limitKts"/>, binds it: no stricter limit holds it already (the limit is at or below its
    /// <see cref="AircraftGroundOps.SpeedLimit"/>), and the hold stops it or is below <paramref name="speedKts"/>, the speed it is
    /// going (a taxier's ground speed, a tug move's commanded gear speed, <see cref="PushbackPhase.CommandedGearSpeedKts"/>).
    /// </summary>
    private static void ShowZoneYield(AircraftState holder, AircraftState other, double limitKts, double speedKts)
    {
        if ((limitKts > (holder.Ground.SpeedLimit ?? double.MaxValue)) || ((limitKts > 0.0) && (limitKts >= speedKts)))
        {
            return;
        }

        holder.Ground.AutoYieldTarget = other.Callsign;
        holder.Ground.AutoYieldIsFollowing = false;
    }

    /// <summary>
    /// Whether <paramref name="other"/> parked at its stand after <paramref name="mover"/>'s tow was accepted: the tow was planned
    /// (<see cref="AircraftGroundOps.TowJudgedNeighbours"/> is set), the other aircraft is on its stand
    /// (<see cref="StandPresence.IsParkedOnStandForOthers"/>, or parked), and the plan did not judge it there: its callsign is not
    /// among the judged aircraft with the stand it is recorded at now (<see cref="AircraftGroundOps.ParkingSpot"/>), ignoring
    /// case, so an aircraft that took a judged callsign at another stand was not judged. False for a tow the planner did not build.
    /// </summary>
    private static bool IsLateParked(AircraftState mover, AircraftState other) =>
        (mover.Ground.TowJudgedNeighbours is { } judged)
        && (StandPresence.IsParkedOnStandForOthers(other) || (other.Phases?.CurrentPhase is AtParkingPhase))
        && !(
            judged.TryGetValue(other.Callsign, out string? stand)
            && string.Equals(stand, other.Ground.ParkingSpot, StringComparison.OrdinalIgnoreCase)
        );

    /// <summary>
    /// Warns the RPO, once per tow (<see cref="AircraftGroundOps.TowHeldWarnings"/>), that a mover is held at a stop for a push
    /// that parked after the mover's tow was accepted (<see cref="IsLateParked"/>) and waits on its stand for it: neither moves
    /// until the mover is given a new PUSH, which is planned from where it stands round the waiting aircraft, a BREAK or a PUSHF.
    /// </summary>
    private static void WarnHeldForLateParked(AircraftState mover, AircraftState waiting, double limitKts)
    {
        if ((limitKts > 0.0) || !IsLateParked(mover, waiting) || mover.Ground.TowHeldWarnings.Contains(waiting.Callsign))
        {
            return;
        }

        mover.Ground.SetTowHeldWarnings([.. mover.Ground.TowHeldWarnings, waiting.Callsign]);
        string heldShortOf = waiting.Ground.ParkingSpot is { } waitingStand ? $"{waiting.Callsign} at {waitingStand}" : waiting.Callsign;
        mover.PendingWarnings.Add(
            $"{mover.Callsign} is held short of {heldShortOf}, which waits at its gate: give {mover.Callsign} a new PUSH, BREAK or PUSHF"
        );
    }

    /// <summary>
    /// Warns of a late-parked waiter (<see cref="WarnHeldForLateParked"/>) when <paramref name="pushing"/> is pushing and
    /// <paramref name="other"/> is a push waiting on its stand for it (<see cref="StandPresence.PushWaitsOnStand"/>,
    /// <see cref="AircraftGroundOps.TowWaitsFor"/>); does nothing otherwise.
    /// </summary>
    private static void WarnHeldForLateParkedWaiter(PushbackParty pushing, AircraftState other, double limitKts)
    {
        if (
            (pushing.State == MovementState.Pushing)
            && StandPresence.PushWaitsOnStand(other)
            && other.Ground.TowWaitsFor.Contains(pushing.Aircraft.Callsign)
        )
        {
            WarnHeldForLateParked(pushing.Aircraft, other, limitKts);
        }
    }

    /// <summary>
    /// True when two pushers would each take <see cref="PushbackYieldForTraffic"/>'s hard stop for the other: both
    /// are pushing, neither is a parked or held obstacle, and neither has the lateral room to pass the other along its
    /// own push direction. Resolved independently, both would stop and neither would move again.
    /// </summary>
    private static bool AreMutuallyYieldingPushers(PushbackParty a, PushbackParty b) =>
        (a.State == MovementState.Pushing)
        && (b.State == MovementState.Pushing)
        && (a.Direction is { } dirA)
        && (b.Direction is { } dirB)
        && !Rests(a.Aircraft)
        && !Rests(b.Aircraft)
        && !HasWingspanLateralClearance(a.Aircraft, dirA, b.Aircraft)
        && !HasWingspanLateralClearance(b.Aircraft, dirB, a.Aircraft);

    /// <summary>
    /// The tie-break winner's side of a mutually yielding pusher pair: it takes no pushback yield for the pusher holding
    /// for it, but — the pair kind being exclusive, so nothing else stops it — it does not push through that pusher either.
    /// It continues when the rest of its push leg clears the holder laterally (<see cref="PushLegClearanceFt"/>). Otherwise a
    /// parked or held holder holds it by the outline stop (<see cref="TugMoveLimit"/>,
    /// through <see cref="ApplyClosingLimit"/>), and any other holder brakes it to the stop ring as a stationary aircraft would,
    /// the same treatment <see cref="TryResolveGiveWayToPushback"/> gives a pusher a mover holds for. A holder that parked at its stand after the
    /// winner's tow was accepted (<see cref="IsLateParked"/>) is judged by the outline floor alone, as the planner judges a
    /// parked neighbour, however far its leg passes. Returns the closing limit it applied, or null when the winner continues
    /// unheld.
    /// </summary>
    private static double? LetTieBreakWinnerGo(PushbackParty winner, PushbackParty holder, double distFt, Action<string>? diagnosticLog)
    {
        if (winner.Direction is not { } pushDir)
        {
            return null;
        }

        var clearance = PushLegClearance.Of(winner.Aircraft, holder.Aircraft);
        if (clearance.Clears && (clearance.LegFt is { } legFt) && !IsLateParked(winner.Aircraft, holder.Aircraft))
        {
            diagnosticLog?.Invoke(
                $"    [Pushback] {winner.Aircraft.Callsign} push path clears {holder.Aircraft.Callsign} by {legFt:F0}ft, continues"
            );
            return null;
        }

        LogTieBreakWinnerHeld(winner.Aircraft, holder.Aircraft, clearance, diagnosticLog);
        return ApplyClosingLimit(winner.Aircraft, pushDir, holder.Aircraft, MovementState.Stationary, distFt, diagnosticLog);
    }

    /// <summary>
    /// Logs why the tie-break winner is not let past the holder (<see cref="LetTieBreakWinnerGo"/>): a leg that clears a holder
    /// that parked after the winner's tow was accepted (<see cref="IsLateParked"/>), judged by the outline floor instead, or a leg
    /// that passes inside the clearance the pair needs.
    /// </summary>
    private static void LogTieBreakWinnerHeld(AircraftState winner, AircraftState holder, PushLegClearance clearance, Action<string>? diagnosticLog)
    {
        if (clearance.Clears && (clearance.LegFt is { } legFt))
        {
            diagnosticLog?.Invoke(
                $"    [Pushback] {winner.Callsign} push path clears {holder.Callsign} by {legFt:F0}ft, but {holder.Callsign} parked after the "
                    + "tow was accepted: judged by the outline floor"
            );
        }
        else if ((clearance.LegFt is { } pushPathClearanceFt) && (clearance.RequiredFt is { } requiredLateralFt))
        {
            diagnosticLog?.Invoke(
                $"    [Pushback] {winner.Callsign} push path passes {holder.Callsign} at {pushPathClearanceFt:F0}ft < clear({requiredLateralFt:F0}ft)"
            );
        }
    }

    /// <summary>
    /// The tie-break winner's test of the rest of its push leg against the holder: the lateral clearance of its leg
    /// (<see cref="PushLegClearanceFt"/>) and the clearance the pair needs (<see cref="RequiredLateralClearanceFt"/>), each
    /// null when unknown. It clears (<see cref="Clears"/>) when both are known and the leg's clearance is the greater; the
    /// winner then continues past the holder and otherwise brakes at the stop ring (<see cref="LetTieBreakWinnerGo"/>).
    /// </summary>
    private readonly record struct PushLegClearance(double? LegFt, double? RequiredFt)
    {
        /// <summary>True when the leg passes the holder with room to spare, so the winner continues unheld.</summary>
        public bool Clears => (LegFt is { } legFt) && (RequiredFt is { } requiredFt) && (legFt > requiredFt);

        /// <summary>The test of <paramref name="pusher"/>'s rest of push leg against <paramref name="holder"/>.</summary>
        public static PushLegClearance Of(AircraftState pusher, AircraftState holder) =>
            new(PushLegClearanceFt(pusher, holder), RequiredLateralClearanceFt(pusher, holder));
    }

    /// <summary>
    /// Picks which of two mutually yielding pushers (<see cref="AreMutuallyYieldingPushers"/>) keeps going; the other
    /// holds for it. The relations first (<see cref="PushRank.Relations"/>), then the ground priority order
    /// (<see cref="PushbackPairCall"/>), so the order is total: of any two pushers exactly one holds, and two pushers never
    /// each wait for the other:
    /// <list type="number">
    /// <item>A live-traffic shadow is never the one held: the simulated aircraft is (the rule
    /// <see cref="ChooseMutualStopHolder"/> follows).</item>
    /// <item>When the rest of exactly one side's push leg clears the other laterally (<see cref="PushLegClearanceFt"/> over
    /// <see cref="RequiredLateralClearanceFt"/>), that side goes: it can finish its push past the holder, where the other,
    /// its leg running into the holder, could only brake to the stop ring and hold both.</item>
    /// <item>Then the global keys of the order: runway rank; a committed push off a stand
    /// (<see cref="PushbackPhase.HasRampPriority"/>) beats one still on its stand; a push off a stand beats a tow from a
    /// non-stand origin; the one that has moved further from where its move began goes, compared exactly.</item>
    /// <item>The lower callsign goes (<see cref="ChooseMutualStopHolder"/>'s convention: the higher callsign holds).</item>
    /// </list>
    /// Stateless: recomputed on every pass from the phases' recorded starts, so a snapshot restore reproduces it. The
    /// winner still yields to third aircraft in their own pairs. 7110.65 §3-7-2 NOTE 2 leaves the nonmovement area to
    /// the pilots and the ramp operator, so this models the ramp convention rather than an ATC instruction.
    /// </summary>
    internal static (AircraftState Winner, string Reason) ChoosePushbackPairWinner(AircraftState a, AircraftState b)
    {
        var rankA = PushRank.Of(a, b);
        var rankB = PushRank.Of(b, a);
        foreach ((string reason, Func<PushRank, PushRank, int> compare) in PushRank.Relations)
        {
            int order = compare(rankA, rankB);
            if (order != 0)
            {
                return (order > 0 ? a : b, reason);
            }
        }

        PriorityCall call = PushbackPairCall(a, b);
        return (ReferenceEquals(call.Holder, a) ? b : a, call.Reason);
    }

    /// <summary>
    /// The relations <see cref="ChoosePushbackPairWinner"/> checks a pusher by against the other pusher of its pair before the
    /// ground priority order: whether it is a live-traffic shadow and whether the rest of its push leg clears the other.
    /// </summary>
    private readonly record struct PushRank(bool IsShadow, bool LegClears)
    {
        /// <summary>
        /// The relations in the order they decide, each with the reason the log gives; a positive comparison means the first
        /// pusher goes.
        /// </summary>
        public static readonly (string Reason, Func<PushRank, PushRank, int> Compare)[] Relations =
        [
            ("shadow", (x, y) => x.IsShadow.CompareTo(y.IsShadow)),
            ("push leg clears", (x, y) => x.LegClears.CompareTo(y.LegClears)),
        ];

        public static PushRank Of(AircraftState aircraft, AircraftState other)
        {
            bool legClears =
                (PushLegClearanceFt(aircraft, other) is { } legFt)
                && (RequiredLateralClearanceFt(aircraft, other) is { } requiredFt)
                && (legFt > requiredFt);
            return new PushRank(aircraft.IsShadow, legClears);
        }
    }

    /// <summary>
    /// True when <paramref name="pusher"/> and <paramref name="mover"/> would hold each other up: the mover
    /// lies ahead of the push direction with no lateral room (so the pusher yields for it) while the pusher
    /// lies within 90° of the mover's own direction (so the mover trails it). The mover's side is a trail
    /// limit rather than an outright stop — it pins to zero only inside <see cref="GetSeparation"/>'s stop
    /// distance and otherwise matches the pusher's speed — but against a pusher held at zero, matching its
    /// speed is a stop, so the pair still wedges.
    ///
    /// <para>Three carve-outs, each a case where the mover must not be the one to give way:</para>
    /// <list type="bullet">
    /// <item>An aircraft on the runway surface or in <see cref="CrossingRunwayPhase"/> is never held for a
    /// ramp push — it has to clear the runway it is on, into the ramp if that is where it is going
    /// (AIM 4-3-21.b), whatever lies in its path (<see cref="PusherOutranksMover"/>).</item>
    /// <item>A live-traffic shadow cannot be held at all (nothing of ours drives it), so the pusher keeps its
    /// hard stop — the same rule <see cref="ChooseMutualStopHolder"/> follows.</item>
    /// <item>Only the committed push off a stand has priority (<see cref="PushbackPhase.HasRampPriority"/>):
    /// leg 1 of a push off a stand, once its tail is in the lane. A push still on its stand can wait for the
    /// traffic to pass, and a tow already repositioning — a later leg of a tug move, or the push half of a
    /// three-point turn after a reversal — is ordinary ramp traffic.</item>
    /// </list>
    /// </summary>
    private static bool WouldDeadlock(PushbackParty pusher, PushbackParty mover)
    {
        if ((pusher.State != MovementState.Pushing) || (pusher.Direction is not { } pushDir))
        {
            return false;
        }

        if (
            (mover.Direction is not { } moveDir)
            || (mover.State is MovementState.Pushing or MovementState.Stationary or MovementState.External)
            || Rests(mover.Aircraft)
        )
        {
            return false;
        }

        if (!PusherOutranksMover(pusher.Aircraft, mover.Aircraft))
        {
            return false;
        }

        if (HasWingspanLateralClearance(pusher.Aircraft, pushDir, mover.Aircraft))
        {
            return false;
        }

        return HeadingDifference(moveDir, GeoMath.BearingTo(mover.Aircraft.Position, pusher.Aircraft.Position)) < 90;
    }

    /// <summary>
    /// Breaks the pusher-versus-mover wedge (<see cref="WouldDeadlock"/>) in favour of the pushback: the
    /// taxiing aircraft gives way and holds — annotated with <see cref="AircraftGroundOps.AutoYieldTarget"/>
    /// so the operator sees who it is waiting for — and the pusher runs through the graduated closing logic
    /// instead. The holder is handed to that logic as <see cref="MovementState.Stationary"/>, which it is:
    /// that re-opens the wingspan bypass, so the pusher clears an aircraft holding a lane away and stops only
    /// for one it would actually hit. Returns the pusher, whose limit this has settled — none when the push
    /// continues — or null (leaving the pair to the independent sides) when the two would not wedge.
    ///
    /// <para>Priority goes to the push off a stand — leg 1 of it, and nothing else — because of what each
    /// aircraft occupies: a pusher mid-lane blocks it whether it is moving or stopped, so holding it frees
    /// nothing and keeps the lane blocked longer, while the taxiing aircraft can wait where it is. The tug crew
    /// also faces the aircraft and cannot see traffic behind the tail, so it is the worse party to ask for a
    /// judgement. A tow that has already repositioned — a later leg of a tug move, or the push half of a
    /// three-point turn after a reversal — has stopped once and can stop again, so it yields like any other
    /// ramp traffic. 7110.65 §3-7-2 NOTE 2 leaves separation in the nonmovement area to the pilots and the ramp
    /// operator, so this models the ramp convention rather than an ATC instruction.</para>
    ///
    /// <para>The closing logic is skipped outright when the rest of the push clears the holder laterally, and
    /// this is the mirror of <see cref="RouteLateralClearanceFt"/>: a mover's remaining route says where it
    /// will drive, and a pusher's remaining push leg (<see cref="PushbackPhase.TryGetPushLegEnd"/>) says where
    /// its tail will go. Without it a pusher whose tail is already swinging away down the alley still stops
    /// inside its own stop ring against the aircraft holding for it — the instantaneous geometry says "dead
    /// ahead" while the leg says "past and gone" — and neither moves again before the tick budget runs out.
    /// The holder is stationary by then, so the wingspan bypass cannot release the pusher either: at that
    /// range the two are closer than two half-spans however the push is aimed.</para>
    /// </summary>
    private static AircraftState? TryResolveGiveWayToPushback(PushbackParty pusher, PushbackParty mover, double distFt, Action<string>? diagnosticLog)
    {
        if ((pusher.Direction is not { } pushDir) || !WouldDeadlock(pusher, mover))
        {
            return null;
        }

        diagnosticLog?.Invoke($"    [Pushback] {mover.Aircraft.Callsign} gives way to pushback {pusher.Aircraft.Callsign}: dist={distFt:F0}ft");
        ApplyMinLimit(
            mover.Aircraft,
            0,
            new LimitCause(GiveWayToPushbackReason, pusher.Aircraft, distFt, RoomFt: null, StopClosure.None),
            EdgeKind.Priority
        );
        mover.Aircraft.Ground.AutoYieldTarget = pusher.Aircraft.Callsign;
        mover.Aircraft.Ground.AutoYieldIsFollowing = false;

        if (
            (PushLegClearanceFt(pusher.Aircraft, mover.Aircraft) is { } pushPathClearanceFt)
            && (RequiredLateralClearanceFt(pusher.Aircraft, mover.Aircraft) is { } requiredLateralFt)
        )
        {
            if (pushPathClearanceFt > requiredLateralFt)
            {
                diagnosticLog?.Invoke(
                    $"    [Pushback] {pusher.Aircraft.Callsign} push path clears {mover.Aircraft.Callsign} by {pushPathClearanceFt:F0}ft, continues"
                );
                return pusher.Aircraft;
            }

            diagnosticLog?.Invoke(
                $"    [Pushback] {pusher.Aircraft.Callsign} push path passes {mover.Aircraft.Callsign} at "
                    + $"{pushPathClearanceFt:F0}ft < clear({requiredLateralFt:F0}ft)"
            );
        }

        if (ApplyClosingLimit(pusher.Aircraft, pushDir, mover.Aircraft, MovementState.Stationary, distFt, diagnosticLog) is { } limitKts)
        {
            NoteTugOutlineStop(pusher.Aircraft, mover.Aircraft, limitKts);
        }

        return pusher.Aircraft;
    }

    /// <summary>
    /// How close the rest of <paramref name="pusher"/>'s push leg comes to <paramref name="mover"/>, in feet,
    /// or null when the pusher is not in a pushback whose leg end is known. The track measured is the straight
    /// segment from where the pusher is now to where the leg ends
    /// (<see cref="PushbackPhase.TryGetPushLegEnd"/>); a targeted push arcs onto that point rather than sliding
    /// along the chord, and the chord is the pessimistic side of that arc (it cuts the corner the tail swings
    /// around).
    /// </summary>
    private static double? PushLegClearanceFt(AircraftState pusher, AircraftState mover)
    {
        if (pusher.Phases?.CurrentPhase is not PushbackPhase pushbackPhase)
        {
            return null;
        }

        if (!pushbackPhase.TryGetPushLegEnd(pusher, out LatLon legEnd))
        {
            return null;
        }

        return GeoMath.DistanceToSegmentFt(mover.Position, pusher.Position, legEnd);
    }

    /// <summary>
    /// One aircraft's obligation within a pushback pair: a pusher yields to
    /// <paramref name="other"/> (<see cref="PushbackYieldForTraffic"/>), any other mover trails it,
    /// and a stationary aircraft owes nothing. A pusher's stop for traffic is an edge of <paramref name="yieldKind"/>: a
    /// priority edge for the loser of a mutually yielding pusher pair, whose holder an order chose, else a hard one.
    /// </summary>
    private static void ResolvePushbackSide(
        PushbackParty subject,
        PushbackParty other,
        double distFt,
        EdgeKind yieldKind,
        Action<string>? diagnosticLog
    )
    {
        if (subject.Direction is not { } dir)
        {
            return;
        }

        if (subject.State == MovementState.Pushing)
        {
            PushbackYieldForTraffic(subject, other, distFt, yieldKind, diagnosticLog);
            return;
        }

        if (subject.State == MovementState.Stationary)
        {
            return;
        }

        if (HeadingDifference(dir, GeoMath.BearingTo(subject.Aircraft.Position, other.Aircraft.Position)) < 90)
        {
            ApplyTrailLimit(subject.Aircraft, other.Aircraft, distFt);
        }
    }

    /// <summary>
    /// The yield a pushing aircraft owes another aircraft inside the pushback buffer.
    ///
    /// <para>A genuinely parked/held neighbor at a gate is a passable obstacle, not a hard stop — a
    /// gate pushback clears an aircraft parked at the adjacent gate as a matter of course. The pusher carries on
    /// when the rest of its move keeps its outline clear of the neighbour's (<see cref="TugMoveFoulsParkedAt"/>);
    /// otherwise it is braked at the towbar rate to a stop where the two outlines would meet
    /// (<see cref="TugMoveLimit"/>), showing the neighbour as what it waits for, and is not slowed at all further out
    /// than that rather than being held off by the nose-to-nose distances. That
    /// still leaves one wedge the controller has to break by hand: a move that runs into a parked aircraft stops short
    /// of it, and neither moves again without a new clearance or a BREAK.</para>
    ///
    /// <para>Against a mover, the pusher stops only for traffic ahead of its push direction that it
    /// cannot clear laterally: two tugs in adjacent alley lanes pass wingtip-to-wingtip and must not
    /// freeze each other (SFO ATCT SOP 3-5.c.i uses spots 5A/5B — and 6A/6B — simultaneously for
    /// aircraft smaller than a B757). A pusher aimed at the other's fuselage still stops. The lateral
    /// room is measured along the push direction (<paramref name="pushing"/>'s), not the nose: a pusher moves tail-first, so
    /// its heading points the opposite way.</para>
    ///
    /// <para>The lateral test is re-evaluated on every detector pass rather than latched, so a mover
    /// converging into the push corridor re-pins the pusher the instant the clearance is lost. The
    /// Pushback pair kind is exclusive — no closing or head-on check runs on top of it — so this is
    /// the pair's only guard, which is why it has to be instantaneous rather than one-shot.</para>
    ///
    /// <para>The yield does not run when it would hold both aircraft: a mover that owes the pusher a trail
    /// limit gives way instead (<see cref="TryResolveGiveWayToPushback"/>), because a push already out in the
    /// lane has priority. This path therefore stops a pusher only for an aircraft that is itself free to keep
    /// moving, or for one of that method's carve-outs (a runway crosser, a live-traffic shadow, a push still
    /// on its stand). A pusher pinned here carries <see cref="AircraftGroundOps.AutoYieldTarget"/> so the
    /// operator can see what a stalled PUSH is waiting for.</para>
    ///
    /// <para>The <see cref="WingspanLateralCheckEnabled"/> / <see cref="WingspanLateralCheckRequireStationary"/>
    /// toggles that gate the same geometry inside <see cref="ComputeClosingLimit"/> deliberately do not
    /// gate this path. The pushback yield exists only against movers, so a stationary-only gate would
    /// disable it outright; the toggles are A/B capture instrumentation for the taxi closing check
    /// (<c>Skw3078FixComparisonCapture</c>), not a switch for pushback geometry.</para>
    /// </summary>
    private static void PushbackYieldForTraffic(
        PushbackParty pushing,
        PushbackParty other,
        double distFt,
        EdgeKind yieldKind,
        Action<string>? diagnosticLog
    )
    {
        if (pushing.Direction is not { } pushDir)
        {
            return;
        }

        AircraftState pusher = pushing.Aircraft;

        // A taxier holding for this push is never yielded to: the push goes on and the taxier waits (one-way wait).
        if (TaxierHoldsForTow(other.Aircraft, pusher))
        {
            return;
        }

        if (Rests(other.Aircraft) || TaxierHeldInsideTowFloor(other.Aircraft, pusher))
        {
            if (ComputeClosingLimit(pusher, pushDir, other.Aircraft, other.State, distFt, diagnosticLog) is { } closing)
            {
                ApplyMinLimit(
                    pusher,
                    closing.Limit,
                    new LimitCause(closing.Reason, other.Aircraft, distFt, closing.RoomFt, closing.Closure),
                    ClosingEdgeKind(closing.Reason, other.State)
                );
                ShowTugMoveYield(pusher, other.Aircraft, closing.Limit);
                NoteTugOutlineStop(pusher, other.Aircraft, closing.Limit);
                WarnHeldForLateParkedWaiter(pushing, other.Aircraft, closing.Limit);
            }

            return;
        }

        if (!HasWingspanLateralClearance(pusher, pushDir, other.Aircraft))
        {
            ApplyMinLimit(pusher, 0, new LimitCause("pushback yield", other.Aircraft, distFt, RoomFt: null, StopClosure.None), yieldKind);
            NoteTugTrafficStop(pusher, 0);
            pusher.Ground.AutoYieldTarget = other.Aircraft.Callsign;
            pusher.Ground.AutoYieldIsFollowing = false;
        }
    }

    /// <summary>
    /// Runs <see cref="ApplyClosingLimit"/> in both directions and (optionally)
    /// <see cref="ResolveHeadOn"/>. Used by the Crossing kind and as the safety
    /// net for Converging.
    /// </summary>
    private static void ApplyCrossingChecks(
        AircraftState a,
        MovementState stateA,
        double? dirA,
        AircraftState b,
        MovementState stateB,
        double? dirB,
        double distFt,
        bool skipHeadOn,
        Action<string>? diagnosticLog
    )
    {
        if ((dirA is { } moveDirA) && (ComputeClosingLimit(a, moveDirA, b, stateB, distFt, diagnosticLog) is { } limitA))
        {
            ApplyHolderLimit(a, limitA, b, distFt, ClosingEdgeKind(limitA.Reason, stateB));
        }
        if ((dirB is { } moveDirB) && (ComputeClosingLimit(b, moveDirB, a, stateA, distFt, diagnosticLog) is { } limitB))
        {
            ApplyHolderLimit(b, limitB, a, distFt, ClosingEdgeKind(limitB.Reason, stateA));
        }
        if (!skipHeadOn && dirA is not null && dirB is not null && a.GroundSpeed > 0 && b.GroundSpeed > 0)
        {
            ResolveHeadOn(a, dirA.Value, b, dirB.Value, distFt, arbitrate: true);
        }
    }

    /// <summary>
    /// Computes the closing-proximity speed limit <paramref name="mover"/> should
    /// receive for <paramref name="obstacle"/>, or null when no limit applies (not
    /// closing, can pass laterally, or the on-runway exemption). Pure — does not
    /// mutate state — so a caller can arbitrate between the two directions before
    /// committing a limit (see <see cref="ResolveCrossing"/>).
    ///
    /// <para>There are two lateral tests, and either one passing clears the obstacle. The first measures
    /// the room along the mover's current direction. The second — only against a genuinely parked or held
    /// obstacle, which will still be there when the mover arrives — measures it along the mover's remaining
    /// route (<see cref="RouteLateralClearanceFt"/>). A mover that has braked mid-turn points somewhere
    /// between the two lanes, so its nose says nothing about the lane it is going to follow; the route does,
    /// and the route is what it will actually drive. Without this, an aircraft stopped inside a parked
    /// neighbour's stop ring can never leave: the geometry that would release it only appears once it moves
    /// (SFO's ramp alley lanes are ~140 ft apart and a B738 beside an E75L needs ~131 ft, so the pass is
    /// legitimate, but the nose-based test never sees it).</para>
    ///
    /// <para>A tug-moved mover (<see cref="PushbackPhase"/>, push or pull) against a parked or held obstacle takes
    /// neither lateral test, no bearing test, and none of the nose-based distances below: <see cref="TugMoveLimit"/> decides
    /// that pair on its own, whatever bearing the obstacle lies on from the direction of travel, by sweeping both outlines
    /// along the rest of the move and stopping the mover where the outlines would meet rather than where the two noses
    /// would. A push backing past a neighbour abeam or behind its travel swings its outline through it all the same
    /// (YAAT-3906).</para>
    /// </summary>
    private static (double Limit, string Reason, double? RoomFt, StopClosure Closure)? ComputeClosingLimit(
        AircraftState mover,
        double moveDir,
        AircraftState obstacle,
        MovementState obstacleState,
        double distFt,
        Action<string>? diagnosticLog
    )
    {
        // A taxier against a tug move is judged by its swept outline first: the obstacle may lie behind or abeam it.
        if (JudgeTaxierPastTow(mover, obstacle, diagnosticLog) is { } verdict)
        {
            return verdict.Limit;
        }

        // A tug move against a parked or held neighbour sweeps its outline whatever the bearing: a push can swing or back into
        // a neighbour lying abeam or behind its direction of travel (YAAT-3906).
        if (TugMoveAgainstParked(mover, obstacle) is { } tugMove)
        {
            return TugMoveLimit(mover, tugMove, obstacle, distFt, diagnosticLog);
        }

        var pair = new ClosingPair(mover, mover.Position, moveDir, obstacle, obstacleState, distFt);
        if (!IsClosing(pair, diagnosticLog))
        {
            return null;
        }

        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? closing = ClosingSeparation(pair, diagnosticLog) is { } separation
            ? TrailBandLimit(pair, separation, diagnosticLog)
            : null;

        // A hold for a parked aircraft lifts when the taxier's swept path keeps the floor: its turn about clears it (YAAT-3898),
        // or it starts inside the floor and its path ahead opens the gap within one mover length or wingspan (YAAT-4243).
        return ((closing is not null) && ReleasedForParked(mover, obstacle, diagnosticLog)) ? null : closing;
    }

    /// <summary>
    /// The pair the closing check judges: the mover, where it is judged (where it stands now, or a point of the path ahead of it,
    /// <see cref="WouldStopForParked"/>), the direction it moves in there, the obstacle, how the obstacle moves, and how far
    /// apart the two are (ft).
    /// </summary>
    private readonly record struct ClosingPair(
        AircraftState Mover,
        LatLon MoverPosition,
        double MoveDir,
        AircraftState Obstacle,
        MovementState ObstacleState,
        double DistFt
    );

    /// <summary>
    /// Whether the mover is in conflict with the obstacle it closes on: the closing check's own test (<see cref="ComputeClosingLimit"/>)
    /// puts the pair inside its trail band, or a tug move's sweep stops it — whether or not a limit comes of it. A crosser takes no
    /// limit until its braking onto the stop ring binds (<see cref="CrossingStopCurveKts"/>), which may be inside the band or not
    /// yet, yet the two are in conflict across the whole band.
    /// </summary>
    private static bool IsClosingConflict(ClosingPair pair)
    {
        // Whatever the bearing, as in ComputeClosingLimit.
        if (TugMoveAgainstParked(pair.Mover, pair.Obstacle) is { } tugMove)
        {
            return TugMoveLimit(pair.Mover, tugMove, pair.Obstacle, pair.DistFt, diagnosticLog: null) is not null;
        }

        if (!IsClosing(pair, diagnosticLog: null))
        {
            return false;
        }

        return (ClosingSeparation(pair, diagnosticLog: null) is { } separation) && (pair.DistFt <= separation.TrailFt);
    }

    /// <summary>
    /// Whether the closing check (<see cref="ComputeClosingLimit"/>) would stop <paramref name="mover"/> for
    /// <paramref name="parked"/>, an aircraft at rest at its stand, once the mover is at <paramref name="position"/> heading
    /// <paramref name="headingDeg"/> on its assigned route.
    /// </summary>
    internal static bool WouldStopForParked(AircraftState mover, LatLon position, double headingDeg, AircraftState parked)
    {
        double distFt = GeoMath.DistanceNm(position, parked.Position) * FtPerNm;
        var pair = new ClosingPair(mover, position, headingDeg, parked, MovementState.Stationary, distFt);
        return IsClosing(pair, diagnosticLog: null)
            && (ClosingSeparation(pair, diagnosticLog: null) is { } separation)
            && (TrailBandLimit(pair, separation, diagnosticLog: null) is { Limit: <= 0.0 });
    }

    /// <summary>Whether the mover is moving toward the obstacle: the obstacle lies less than 90° off its direction of travel.</summary>
    private static bool IsClosing(ClosingPair pair, Action<string>? diagnosticLog)
    {
        double angleDiff = ClosingAngleDeg(pair);
        if (angleDiff < 90)
        {
            return true;
        }

        diagnosticLog?.Invoke($"    [Closing] {pair.Mover.Callsign}→{pair.Obstacle.Callsign}: diff={angleDiff:F0}° ≥90, not closing");
        return false;
    }

    /// <summary>How far (deg) the bearing to the obstacle lies off the mover's direction of travel.</summary>
    private static double ClosingAngleDeg(ClosingPair pair) =>
        HeadingDifference(pair.MoveDir, GeoMath.BearingTo(pair.MoverPosition, pair.Obstacle.Position));

    /// <summary>
    /// The pair's stop ring and trail band (<see cref="GetSeparation"/>) for a mover closing on the obstacle that cannot pass it
    /// laterally (<see cref="CanPassLaterally"/>) and is not on the runway closing on an off-runway obstacle at rest; null
    /// otherwise.
    /// </summary>
    private static (double StopFt, double TrailFt)? ClosingSeparation(ClosingPair pair, Action<string>? diagnosticLog)
    {
        if (CanPassLaterally(pair, diagnosticLog))
        {
            return null;
        }

        // Only a runway user's path is the runway itself: an obstacle at rest off it is not in that path. A vacating aircraft's
        // path leads off the runway, so it keeps its closing check; and an obstacle on the runway by its phase stays one.
        if (
            (RankOf(pair.Mover) == RunwayRank.RunwayUser)
            && (RankOf(pair.Obstacle) != RunwayRank.RunwayUser)
            && !IsOnRunwayByPhase(pair.Obstacle)
            && (pair.Obstacle.GroundSpeed <= 0)
        )
        {
            diagnosticLog?.Invoke($"    [Closing] {pair.Mover.Callsign}→{pair.Obstacle.Callsign}: mover on runway, obstacle off-runway, skip");
            return null;
        }

        return GetSeparation(pair.Obstacle, pair.Mover);
    }

    /// <summary>
    /// Whether the mover passes the obstacle with its wingspan clear: along its current direction, or — against an obstacle that
    /// stays put — along its remaining route (<see cref="PassesAlongRoute"/>). Judged only where the lateral test applies
    /// (<see cref="LateralTestApplies"/>).
    /// </summary>
    private static bool CanPassLaterally(ClosingPair pair, Action<string>? diagnosticLog)
    {
        if (
            !WingspanLateralCheckEnabled
            || !LateralTestApplies(pair)
            || (RequiredLateralClearanceFt(pair.Mover, pair.Obstacle) is not { } requiredLateralFt)
        )
        {
            return false;
        }

        double lateralFt = pair.DistFt * Math.Sin(ClosingAngleDeg(pair) * Math.PI / 180.0);
        if (lateralFt > requiredLateralFt)
        {
            diagnosticLog?.Invoke(
                $"    [Closing] {pair.Mover.Callsign}→{pair.Obstacle.Callsign}: "
                    + $"lateral={lateralFt:F0}ft > clearance({requiredLateralFt:F0}ft), can pass"
            );
            return true;
        }

        return PassesAlongRoute(pair, requiredLateralFt, diagnosticLog);
    }

    /// <summary>
    /// Whether the lateral test applies to the pair: against a stationary obstacle (or any, when the test does not require one),
    /// and against a moving obstacle on a neighbouring, near-parallel lane, which is passing rather than closing — as safe to pass
    /// as a parked one, and without this the straight-line distance rule crawls or stops an aircraft for traffic on the taxiway
    /// alongside it.
    /// </summary>
    private static bool LateralTestApplies(ClosingPair pair)
    {
        bool isStationary = pair.ObstacleState == MovementState.Stationary;
        if (!WingspanLateralCheckRequireStationary || isStationary)
        {
            return true;
        }

        double obstacleDir = pair.Obstacle.Ground.PushbackTrueHeading?.Degrees ?? pair.Obstacle.TrueHeading.Degrees;
        return HasParallelTrackLateralRoom(pair.Mover, pair.MoveDir, pair.Obstacle, obstacleDir);
    }

    /// <summary>
    /// Whether the mover's remaining route (<see cref="RouteLateralClearanceFt"/>) passes an obstacle that stays put — parked or
    /// held, or a live-traffic shadow standing still, as fixed as a parked aircraft since nothing we do moves it — at least
    /// <paramref name="requiredLateralFt"/> off.
    /// </summary>
    private static bool PassesAlongRoute(ClosingPair pair, double requiredLateralFt, Action<string>? diagnosticLog)
    {
        bool staysPut = Rests(pair.Obstacle) || (pair.Obstacle.IsShadow && (pair.ObstacleState == MovementState.Stationary));
        if (!staysPut || (RouteLateralClearanceFt(pair) is not { } routeLateralFt) || (routeLateralFt <= requiredLateralFt))
        {
            return false;
        }

        diagnosticLog?.Invoke(
            $"    [Closing] {pair.Mover.Callsign}→{pair.Obstacle.Callsign}: route lateral={routeLateralFt:F0}ft "
                + $"≥ clear({requiredLateralFt:F0}ft), can pass"
        );
        return true;
    }

    /// <summary>
    /// The closing limit for the pair's <paramref name="separation"/>: a stop inside the stop ring. Outside it, a crosser is
    /// decided by its braking onto the ring alone (<see cref="CrossingStopCurveKts"/>, none until the ring is inside its own
    /// stopping distance), whether or not the pair is inside the trail band: the band (the ring plus 100 ft) can be shorter than a
    /// crosser's taxi-rate stopping distance, and waiting for it would leave only the firm rate. Any other mover takes the
    /// proximity trail (the obstacle's speed, at least <see cref="SlowTaxiSpeedKts"/>) inside the trail band and nothing beyond
    /// it. Both carry the room left before the ring.
    /// </summary>
    private static (double Limit, string Reason, double? RoomFt, StopClosure Closure)? TrailBandLimit(
        ClosingPair pair,
        (double StopFt, double TrailFt) separation,
        Action<string>? diagnosticLog
    )
    {
        string route = $"{pair.Mover.Callsign}→{pair.Obstacle.Callsign}";
        if (pair.DistFt <= separation.StopFt)
        {
            diagnosticLog?.Invoke($"    [Closing] {route}: {pair.DistFt:F0}ft ≤ stop({separation.StopFt:F0}ft) → limit=0");
            return (0, "proximity stop", null, StopClosure.None);
        }

        double roomFt = pair.DistFt - separation.StopFt;
        if (HasCrossingStopCurve(pair.Mover))
        {
            StopClosure closure = ClosureOf(pair.Obstacle, pair.Mover);
            double? curveKts = CrossingStopCurveKts(pair.Mover, closure, roomFt);
            diagnosticLog?.Invoke(
                $"    [Closing] {route}: {pair.DistFt:F0}ft, {roomFt:F0}ft to the stop ring, crossing a runway, "
                    + $"stop curve={curveKts?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"}"
            );
            return curveKts is { } crossingKts ? (crossingKts, CrossingStopCurveReason, roomFt, closure) : null;
        }

        if (pair.DistFt > separation.TrailFt)
        {
            return null;
        }

        double limitSpeed = Math.Max(pair.Obstacle.GroundSpeed, SlowTaxiSpeedKts);
        diagnosticLog?.Invoke($"    [Closing] {route}: {pair.DistFt:F0}ft ≤ trail({separation.TrailFt:F0}ft) → limit={limitSpeed:F1}");
        return (limitSpeed, "proximity trail", roomFt, StopClosure.None);
    }

    /// <summary>
    /// The closest the mover's remaining taxi route passes the obstacle of <paramref name="pair"/>, in
    /// feet, or null when it has no route left to drive. Each segment is measured against the pavement it
    /// actually follows (<see cref="EdgeClearanceFt"/>), not the chord between its nodes.
    ///
    /// <para>The walk is charged only what is left to drive — the remainder of the current segment, then
    /// whole segments — and stops at 1.5 × the distance between the two plus the obstacle's length. A
    /// closing limit only ever applies inside the trail distance (~356 ft for the largest pair), so a pass
    /// point further along the route than that cannot matter this tick, and the 1.5 factor covers the route
    /// reaching the obstacle around an L rather than straight at it. The uncovered case is a route that
    /// doubles back past the same obstacle a second time, beyond the bound: the first pass governs, and the
    /// second is re-measured on its own approach.</para>
    ///
    /// <para>The segment measured is always the whole current segment, including the part already behind the
    /// mover — that costs nothing and can only lower the answer, which is the safe direction.</para>
    /// </summary>
    private static double? RouteLateralClearanceFt(ClosingPair pair)
    {
        AircraftState mover = pair.Mover;
        AircraftState obstacle = pair.Obstacle;
        // A crossing aircraft's route stays on the crossing's entry segment until the crossing ends (docs/ground/navigator.md), so
        // its path ahead is read from the crossing phase instead: measured from the stale entry segment, a held aircraft just past
        // the far bar reads hundreds of feet off the path and the crosser drives into it.
        double boundFt = (pair.DistFt * RouteClearanceBoundFactor) + AircraftLength.ResolveFt(obstacle.AircraftType);
        var walk = new RouteClearanceWalk(pair.MoverPosition, obstacle.Position, boundFt);
        if ((mover.Phases?.CurrentPhase is CrossingRunwayPhase crossing) && (crossing.PathAhead(mover) is { } pathAhead))
        {
            if (WalkSegments(ref walk, pathAhead.Slice, pathAhead.SliceStart) && (pathAhead.Onward is { } onward))
            {
                WalkSegments(ref walk, onward, pathAhead.OnwardStart);
            }
        }
        else if (FollowingPhase.DrivenRouteOf(mover) is { } route)
        {
            WalkSegments(ref walk, route, Math.Max(route.CurrentSegmentIndex, 0));
        }

        return walk.ClosestFt;
    }

    /// <summary>
    /// Takes <paramref name="route"/>'s segments from <paramref name="start"/> on into <paramref name="walk"/>; false once the
    /// walk has walked its bound.
    /// </summary>
    private static bool WalkSegments(ref RouteClearanceWalk walk, TaxiRoute route, int start)
    {
        for (int i = start; i < route.Segments.Count; i++)
        {
            if (!walk.Add(route.Segments[i].Edge))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The walk <see cref="RouteLateralClearanceFt"/> takes along a mover's path ahead: the closest any edge passes the
    /// obstacle, each edge counted until <paramref name="boundFt"/> of path has been walked, the first from the mover's position.
    /// </summary>
    private struct RouteClearanceWalk(LatLon moverPosition, LatLon obstaclePosition, double boundFt)
    {
        private double _walkedFt;
        private bool _started;

        /// <summary>The closest (ft) an edge walked so far passes the obstacle; null before the first.</summary>
        public double? ClosestFt { get; private set; }

        /// <summary>Takes <paramref name="edge"/> into the walk; false, taking nothing, once the bound has been walked.</summary>
        public bool Add(DirectionalEdge edge)
        {
            if (_walkedFt >= boundFt)
            {
                return false;
            }

            double segmentFt = EdgeClearanceFt(edge, obstaclePosition);
            ClosestFt = ClosestFt is { } best ? Math.Min(best, segmentFt) : segmentFt;
            _walkedFt += _started ? edge.DistanceNm * FtPerNm : GeoMath.DistanceNm(moverPosition, edge.ToNode.Position) * FtPerNm;
            _started = true;
            return true;
        }
    }

    /// <summary>
    /// Closest approach of one route edge to <paramref name="point"/>, in feet, following the pavement: a
    /// fillet arc is sampled off its Bézier and a straight edge is walked through its
    /// <see cref="GroundEdge.IntermediatePoints"/>. The chord would be optimistic by the segment's sagitta —
    /// 22 ft on a 75 ft / 90° gate fillet and 46 ft on a 600 ft / 45° high-speed turnoff, both past the 25 ft
    /// <see cref="GroundOutlineSweep.WingtipBufferFt"/> the caller adds, so a mover could be cleared to pass a wingtip it would
    /// actually swing into.
    /// </summary>
    private static double EdgeClearanceFt(DirectionalEdge edge, LatLon point)
    {
        if (edge.Edge is GroundArc arc)
        {
            CubicBezier curve = arc.ToBezier();
            (double Lat, double Lon) previous = curve.Evaluate(0.0);
            double best = double.MaxValue;
            for (int i = 1; i <= ArcClearanceSamples; i++)
            {
                (double Lat, double Lon) next = curve.Evaluate((double)i / ArcClearanceSamples);
                best = Math.Min(best, GeoMath.DistanceToSegmentFt(point.Lat, point.Lon, previous.Lat, previous.Lon, next.Lat, next.Lon));
                previous = next;
            }

            return best;
        }

        if (edge.Edge is not GroundEdge { IntermediatePoints.Count: > 0 } straight)
        {
            return GeoMath.DistanceToSegmentFt(point, edge.FromNode.Position, edge.ToNode.Position);
        }

        // Walked in the edge's own node order, not the traversal's: a closest approach does not care which
        // way the aircraft drives it, and the intermediate points are stored against Nodes[0] → Nodes[1].
        LatLon from = straight.Nodes[0].Position;
        LatLon to = straight.Nodes[1].Position;
        double closest = double.MaxValue;
        (double Lat, double Lon) previousPoint = (from.Lat, from.Lon);
        foreach ((double lat, double lon) in straight.IntermediatePoints)
        {
            closest = Math.Min(closest, GeoMath.DistanceToSegmentFt(point.Lat, point.Lon, previousPoint.Lat, previousPoint.Lon, lat, lon));
            previousPoint = (lat, lon);
        }

        return Math.Min(closest, GeoMath.DistanceToSegmentFt(point.Lat, point.Lon, previousPoint.Lat, previousPoint.Lon, to.Lat, to.Lon));
    }

    /// <summary>
    /// The tug move <paramref name="mover"/> is flying, when <paramref name="obstacle"/> is a parked or held aircraft, or a
    /// taxier at rest held for this tow inside the floor of its path (<see cref="TaxierHeldInsideTowFloor"/>), that the outline
    /// rule (<see cref="TugMoveFoulsParkedAt"/>) judges it against; null otherwise.
    /// </summary>
    private static PushbackPhase? TugMoveAgainstParked(AircraftState mover, AircraftState obstacle) =>
        (mover.Phases?.CurrentPhase is PushbackPhase tugMove) && (Rests(obstacle) || TaxierHeldInsideTowFloor(obstacle, mover)) ? tugMove : null;

    /// <summary>
    /// An aircraft a forced tow does not stop for: on its stand (<see cref="StandPresence.IsStillOnStand"/>), pushed but not yet moved
    /// off it (<see cref="StandPresence.PushWaitsOnStand"/>), or resting after a push
    /// (<see cref="HoldingAfterPushbackPhase"/>). The parked cases of <see cref="Rests(AircraftState)"/> without the
    /// held ones: an aircraft stopped on the pavement under a controller hold, or holding in position, is not parked.
    /// </summary>
    private static bool IsParkedAtStandOrAfterPush(AircraftState aircraft) =>
        StandPresence.IsStillOnStand(aircraft)
        || StandPresence.PushWaitsOnStand(aircraft)
        || (aircraft.Phases?.CurrentPhase is HoldingAfterPushbackPhase);

    /// <summary>
    /// The whole of what a tug move owes a parked or held neighbour: null while it may carry on, otherwise the speed the
    /// tug can still brake to a stop from — at the towbar rate (<see cref="CategoryPerformance.TugDecelRate"/>) — before
    /// the two outlines meet, once the outline sweep (<see cref="TugMoveFoulsParkedAt"/>) says the move fouls the
    /// neighbour within <see cref="TugMoveStopMarginFt"/> of where it is.
    ///
    /// <para>The limit is a braking curve, not a hard stop: at the margin it equals the move's commanded speed
    /// (<see cref="CategoryPerformance.PushbackSpeed"/>), so a move coming into range takes no step down, and it falls
    /// to zero within one detector interval (<see cref="DetectorIntervalSeconds"/>) of the fouled sample. Re-measured
    /// every pass as the mover closes, it walks the tug down at the towbar rate — the hard clamp physics applies to
    /// <see cref="AircraftGroundOps.SpeedLimit"/> follows the curve instead of halting the tow from 5 kt in one
    /// sub-tick, which a towbar cannot do.</para>
    ///
    /// <para>The stop is where the two <em>outlines</em> would meet, not where the two noses would. The nose-based stop
    /// distance (<see cref="GetSeparation"/>) leaves <see cref="StopBufferFt"/> between fuselage ends, which is inside
    /// the <see cref="GroundOutline.TugLeadFt"/> a pull carries ahead of its nose — a tow stopped by it has the tug
    /// already through the parked aircraft — and says nothing at all about where a push's tail or a turn's wingtip
    /// arrives. A move that is still further out than the margin takes no limit at all: it keeps its speed and the sweep
    /// re-measures on the next pass, which is what lets a push creep past a neighbour it will clear.</para>
    /// </summary>
    private static (double Limit, string Reason, double? RoomFt, StopClosure Closure)? TugMoveLimit(
        AircraftState mover,
        PushbackPhase tugMove,
        AircraftState obstacle,
        double distFt,
        Action<string>? diagnosticLog
    )
    {
        // A forced tow (PUSHF / PUSHMF) does not stop for an aircraft at a stand or resting after a push; one held or
        // holding on the pavement still stops it here, and moving traffic still limits it elsewhere.
        if (mover.Ground.ForcedTowIgnoresParked && IsParkedAtStandOrAfterPush(obstacle))
        {
            diagnosticLog?.Invoke($"    [Closing] {mover.Callsign}→{obstacle.Callsign}: forced tow, parked aircraft ignored");
            return null;
        }

        if (distFt > GetSeparation(obstacle, mover).TrailFt)
        {
            diagnosticLog?.Invoke($"    [Closing] {mover.Callsign}→{obstacle.Callsign}: tug move, {distFt:F0}ft beyond trail, no limit");
            return null;
        }

        if (TugMoveFoulsParkedAt(mover, tugMove, obstacle, diagnosticLog) is not { } failAlongFt)
        {
            return null;
        }

        double marginFt = TugMoveStopMarginFt(mover);
        if (failAlongFt > marginFt)
        {
            diagnosticLog?.Invoke(
                $"    [Closing] {mover.Callsign}→{obstacle.Callsign}: tug move fouls {failAlongFt:F1}ft along > margin({marginFt:F1}ft), no limit"
            );
            return null;
        }

        double curveKts = TugMoveBrakingLimitKts(mover, failAlongFt);
        double limitKts = failAlongFt > 0.0 ? Math.Max(curveKts, TowbarBrakingFloorKts(mover)) : curveKts;
        diagnosticLog?.Invoke(
            $"    [Closing] {mover.Callsign}→{obstacle.Callsign}: tug move fouls {failAlongFt:F1}ft along ≤ margin({marginFt:F1}ft) → "
                + $"curve={curveKts:F2}kt, limit={limitKts:F2}kt"
        );
        return (limitKts, OutlineStopReason, null, StopClosure.None);
    }

    /// <summary>
    /// The lowest speed a tow may be limited to on this detector pass, knots: its speed now less what the tug sheds at
    /// the towbar rate (<see cref="CategoryPerformance.TugDecelRate"/>) over one detector interval
    /// (<see cref="DetectorIntervalSeconds"/>). Physics clamps the speed to <see cref="AircraftGroundOps.SpeedLimit"/> at
    /// once, so a limit under this would brake the tow harder than a towbar can.
    ///
    /// <para>The braking curve (<see cref="TugMoveBrakingLimitKts"/>) already falls at the towbar rate while the
    /// fouled point holds still, but that point is the floor crossing interpolated between two path samples, and it
    /// jitters by a foot or two as the samples move with the mover — enough, from a curve the tug is riding, to ask
    /// for more than the towbar rate in one pass. Floored here, the tug sheds the jitter over the next passes instead.
    /// A live pose already under the floor (the fouled point at zero along) is the runtime contact backstop and is
    /// held at zero, not floored.</para>
    ///
    /// <para>The speed is <see cref="AircraftState.GroundSpeed"/>, the one the rest of the tug-move code reads. The floor
    /// relies on the braking curve having already slowed the tug before the fouled point: it only stops a jitter from
    /// asking for more than the towbar rate, so a tow that arrived at the margin still at speed would be floored above
    /// the stop the curve asks for and run on into the neighbour until the contact backstop holds it.</para>
    /// </summary>
    private static double TowbarBrakingFloorKts(AircraftState mover)
    {
        AircraftCategory category = AircraftCategorization.Categorize(mover.AircraftType);
        return Math.Max(0.0, mover.GroundSpeed - (CategoryPerformance.TugDecelRate(category) * DetectorIntervalSeconds));
    }

    /// <summary>
    /// How fast a tug move may be going with <paramref name="failAlongFt"/> feet left to the sample where its outline
    /// fouls the neighbour, knots: the speed it can still brake to a stop from at the towbar rate
    /// (<see cref="CategoryPerformance.TugDecelRate"/>) over what is left after the distance it covers before the next
    /// detector pass (<see cref="DetectorIntervalSeconds"/>) — zero inside that last interval.
    ///
    /// <para>Capped at the move's commanded speed (<see cref="CategoryPerformance.PushbackSpeed"/>), which the curve
    /// reaches exactly at <see cref="TugMoveStopMarginFt"/>: a move that comes into range takes no step down, and the
    /// hard clamp on <see cref="AircraftGroundOps.SpeedLimit"/> then walks it down at the towbar rate as the sweep
    /// re-measures the distance left on every pass.</para>
    /// </summary>
    private static double TugMoveBrakingLimitKts(AircraftState mover, double failAlongFt)
    {
        AircraftCategory category = AircraftCategorization.Categorize(mover.AircraftType);
        double speedKts = CategoryPerformance.PushbackSpeed(category);
        double ftPerSecPerKt = FtPerNm / 3600.0;
        double brakingFt = failAlongFt - (speedKts * DetectorIntervalSeconds * ftPerSecPerKt);
        if (brakingFt <= 0.0)
        {
            return 0.0;
        }

        return Math.Min(speedKts, Math.Sqrt(2.0 * CategoryPerformance.TugDecelRate(category) * brakingFt / ftPerSecPerKt));
    }

    /// <summary>
    /// How far short of the point its outline fouls a neighbour a tug move has to start braking, feet: the distance the
    /// tug needs to brake to a stop at the towbar rate (<see cref="CategoryPerformance.TugDecelRate"/>) from the speed
    /// it would otherwise be moving at, plus the distance it covers at that speed between this detector pass and the
    /// next (<see cref="DetectorIntervalSeconds"/>, the last moment the sweep can still act on it).
    ///
    /// <para>The speed is the move's commanded speed (<see cref="CategoryPerformance.PushbackSpeed"/>), not the live
    /// one, which makes the margin a constant of the pair for the whole move. Measured at the live speed it is zero at
    /// rest: a mover stopped by this rule is released on the very next pass, rolls again, and creeps into the neighbour
    /// a foot at a time. A creep move drops to <see cref="CategoryPerformance.PushbackAlignSpeed"/> only over its last
    /// stretch, and the larger figure is the safe one to brake for.</para>
    ///
    /// <para>The rate is the towbar's, not the aircraft's own brakes
    /// (<see cref="CategoryPerformance.TaxiDecelRate"/>): a tug stops the tow it is connected to, and it is
    /// <see cref="TugMoveBrakingLimitKts"/> at this margin that the limit curve starts from.</para>
    /// </summary>
    private static double TugMoveStopMarginFt(AircraftState mover)
    {
        AircraftCategory category = AircraftCategorization.Categorize(mover.AircraftType);
        double speedKts = CategoryPerformance.PushbackSpeed(category);
        double brakingKtSeconds = (speedKts * speedKts) / (2 * CategoryPerformance.TugDecelRate(category));
        return (brakingKtSeconds + (speedKts * DetectorIntervalSeconds)) * FtPerNm / 3600.0;
    }

    /// <summary>
    /// The tug move's remaining path swept against one parked or held neighbour (<see cref="GroundOutlineSweep.PathCrossPoses"/>),
    /// with the floor anchored to the move's start and to the row the tow began in. The row clearance is read from the
    /// tow's own measurements (<see cref="AircraftGroundOps.TowRowClearances"/>), measured once per neighbour for the tow
    /// rather than on every physics sub-tick. A neighbour the tow was accepted past at the smaller margin
    /// (<see cref="AircraftGroundOps.TowTightPasses"/>) is held to that margin while it is still at its stand.
    /// </summary>
    /// <param name="mover">The towed aircraft.</param>
    /// <param name="tugMove">Its running tug move.</param>
    /// <param name="obstacle">The neighbour.</param>
    /// <returns>What the sweep found.</returns>
    internal static GroundOutlineSweepResult TugMoveSweep(AircraftState mover, PushbackPhase tugMove, AircraftState obstacle)
    {
        var moverFootprint = AircraftFootprint.FromType(mover.AircraftType);
        var obstacleFootprint = AircraftFootprint.FromType(obstacle.AircraftType);
        RemainingSweep sweep = TugMoveRemainingSweep(mover, tugMove);
        double? rowFt = mover.Ground.TowRowAnchor is { } anchor
            ? mover.Ground.TowRowClearances.RowClearanceFt(
                anchor,
                moverFootprint,
                obstacle.Callsign,
                new PushbackPose(obstacle.Position, obstacle.TrueHeading.Degrees),
                obstacleFootprint
            )
            : null;
        bool tightPass = mover.Ground.TowTightPasses.Contains(obstacle.Callsign) && TugParkedNeighbours.IsAtStand(NeighbourCandidate.From(obstacle));
        return GroundOutlineSweep.PathCrossPoses(
            new PathCrossMover(
                sweep.Path,
                GroundOutlineSize.Of(moverFootprint, towedNoseFirst: sweep.TowedNoseFirst),
                PathCrossFloor.Anchored(tugMove.StartPose(mover), TugNeighbourSweep.AnchorFt(rowFt, tightPass)),
                new GroundOutlineFrame(mover.Position)
            ),
            [new PushbackPose(obstacle.Position, obstacle.TrueHeading.Degrees)],
            GroundOutlineSize.Of(obstacleFootprint, towedNoseFirst: false)
        );
    }

    /// <summary>The row clearance as the outline diagnostic shows it; empty when it does not count.</summary>
    private static string RowText(GroundOutlineSweepResult swept) => swept.RowClearanceFt is { } rowFt ? $", row {rowFt:F1}ft" : "";

    /// <summary>
    /// Where a tug move fouls a parked or held neighbour: its <see cref="GroundOutline"/>, swept along the rest of its
    /// move (<see cref="PushbackPhase.RemainingPath"/>), may not come within the pair's buffer
    /// (<see cref="GroundOutlineSweep.PairWingtipBufferFt"/>) of the neighbour's — or, for a neighbour the move already
    /// started closer to than that, as the aircraft on the next stand usually is, no closer than it was when the move began
    /// (or than the row the tow began in lets the wings pass, <see cref="AircraftGroundOps.TowRowAnchor"/>) — less
    /// <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>. Null when the
    /// whole move clears; otherwise how far along the remaining path the first fouled sample sits, which is what
    /// <see cref="ComputeClosingLimit"/> stops the move by.
    ///
    /// <para>The floor is anchored to the move's start pose (<see cref="PushbackPhase.StartPose"/>), not the live one. A
    /// floor read off the live pose follows the mover down: each pass allows the slack again, so a move stopped for a
    /// neighbour ratchets itself into contact a foot at a time. Anchored to the start, "no closer than it was" is a
    /// fixed line for the whole move, and the live pose is judged against it like every other sample.</para>
    ///
    /// <para>The floor never drops below <see cref="GroundOutlineSweep.OutlineClearanceSlackFt"/>, so contact is never passable: a mover
    /// whose outline already touches the neighbour's is held rather than released by a floor that has gone to zero. That
    /// is the runtime backstop for the command-time refusal of a move that starts inside a neighbour — a move that
    /// should never have been accepted must still not be driven any further by the tug.</para>
    ///
    /// <para>This replaces the half-wingspan lateral test for these pairs. That test compares the room along a straight
    /// line against two half-spans, so it held a straight push off a stand whose neighbour sits beside the tail although
    /// no part of either aircraft ever gets closer; and it cannot see a turn that swings the tail into the neighbour
    /// further along. A sample whose reference point is far enough away that no part of either outline can be under
    /// the floor is not measured.</para>
    /// </summary>
    private static double? TugMoveFoulsParkedAt(AircraftState mover, PushbackPhase tugMove, AircraftState obstacle, Action<string>? diagnosticLog)
    {
        GroundOutlineSweepResult swept = TugMoveSweep(mover, tugMove, obstacle);
        if (swept.Foul is not { } foul)
        {
            string closestText = swept.ClosestFt is { } closestFt ? $"{closestFt:F1}ft" : "nothing in reach";
            diagnosticLog?.Invoke(
                $"    [Outline] {mover.Callsign}→{obstacle.Callsign}: {tugMove.Kind} started {swept.StartClearanceFt:F1}ft off{RowText(swept)}, "
                    + $"closest {closestText} over {swept.SampleCount} samples ≥ floor({swept.FloorFt:F1}ft), passable"
            );
            return null;
        }

        diagnosticLog?.Invoke(
            $"    [Outline] {mover.Callsign}→{obstacle.Callsign}: {tugMove.Kind} started {swept.StartClearanceFt:F1}ft off{RowText(swept)}, sample "
                + $"{foul.SampleIndex}/{swept.SampleCount} {foul.AlongFt:F1}ft along {foul.ClearanceFt:F1}ft < floor({swept.FloorFt:F1}ft), "
                + $"crossing {foul.CrossingAlongFt:F1}ft along, in the way"
        );
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.OutlineMoveComesWithinFtOf(
                mover.Callsign,
                tugMove.Kind,
                foul.ClearanceFt,
                obstacle.Callsign,
                swept.StartClearanceFt,
                swept.FloorFt,
                foul.SampleIndex,
                swept.SampleCount,
                foul.AlongFt,
                foul.CrossingAlongFt
            );
        }
        return foul.CrossingAlongFt;
    }

    /// <summary>
    /// A tug-moved aircraft giving way to a parked or held neighbour shows who it is yielding to
    /// (<see cref="AircraftGroundOps.AutoYieldTarget"/>), as a pusher stopped for traffic does — whether it is still
    /// braking for the neighbour or already stopped at it. Any outline limit under the speed the move is commanding from
    /// where it stands (<see cref="PushbackPhase.CommandedSpeedKts"/>) counts, not only the zero at the end of the curve:
    /// the tug is already slowing for the neighbour, and the operator sees what for from the first foot of it.
    ///
    /// <para>The commanded speed is the move's own, not <see cref="CategoryPerformance.PushbackSpeed"/>: a creep move
    /// runs its last stretch at <see cref="CategoryPerformance.PushbackAlignSpeed"/>, and a limit between the two is not
    /// slowing that move at all — annotating it would name a yield target for a tow going exactly as fast as it asked
    /// to.</para>
    ///
    /// <para>The limit caps the main gear, so it is compared with the gear speed the move commands
    /// (<see cref="PushbackPhase.CommandedGearSpeedKts"/>), not the tug's: mid-turn the gear runs slower than the tug, and a
    /// limit between the two is not slowing the tow either.</para>
    /// </summary>
    public static void ShowTugMoveYield(AircraftState mover, AircraftState obstacle, double limitKts)
    {
        if (TugMoveAgainstParked(mover, obstacle) is not { } tugMove)
        {
            return;
        }

        if (limitKts >= tugMove.CommandedGearSpeedKts(mover))
        {
            return;
        }

        mover.Ground.AutoYieldTarget = obstacle.Callsign;
        mover.Ground.AutoYieldIsFollowing = false;
    }

    /// <summary>
    /// How far under the speed the mover asks for a parked or held neighbour's limit must hold it before the yield label names
    /// that neighbour, knots: a marginal shave is not a hold anyone needs explaining. A limit of 0 needs no margin: it stops a
    /// mover however slowly it asks to go.
    /// </summary>
    public const double ParkedHolderYieldMarginKts = 2.0;

    /// <summary>
    /// Caps <paramref name="mover"/> at a closing limit <paramref name="obstacle"/> imposes, naming the obstacle as the
    /// mover's yield target first when it is the parked or held aircraft holding it (<see cref="ShowParkedHolderYield"/>). The
    /// stop is an edge of <paramref name="kind"/> (<see cref="ClosingEdgeKind"/> for a closing result).
    /// </summary>
    private static void ApplyHolderLimit(
        AircraftState mover,
        (double Limit, string Reason, double? RoomFt, StopClosure Closure) result,
        AircraftState obstacle,
        double distFt,
        EdgeKind kind
    )
    {
        ShowParkedHolderYield(mover, obstacle, result.Limit);
        NoteTaxierPastTowHold(mover, obstacle, result.Limit);
        ApplyMinLimit(mover, result.Limit, new LimitCause(result.Reason, obstacle, distFt, result.RoomFt, result.Closure), kind);
    }

    /// <summary>
    /// Names a parked or held <paramref name="obstacle"/> as <paramref name="mover"/>'s yield target (<c>AutoYieldTarget</c>,
    /// not following) when the closing limit it imposes, <paramref name="limitKts"/>, is what holds the mover: a taxiing
    /// aircraft stopped or slowed beside a parked one shows what for, as a pusher's yield already does. Called before the
    /// limit is applied, so <see cref="AircraftGroundOps.SpeedLimit"/> is the binding limit of the pairs resolved so far.
    /// <list type="bullet">
    /// <item>The limit must hold the mover more than <see cref="ParkedHolderYieldMarginKts"/> under the speed it asks for now
    /// (<see cref="LiveRequestedSpeedKts"/>, a corner's speed in a corner), or stop a mover that asks to move at all.</item>
    /// <item>A stricter limit already binding the mover keeps its label: the label names the binding holder only.</item>
    /// <item>A yield another pair already named this pass (a moving lead, a convergence) stays unless this limit is
    /// stricter than the binding one.</item>
    /// </list>
    /// A tug-moved mover keeps the outline rule's own test (<see cref="ShowTugMoveYield"/>); a moving obstacle and a
    /// live-traffic shadow mover name nothing.
    /// </summary>
    /// <param name="mover">The aircraft the limit holds.</param>
    /// <param name="obstacle">The aircraft the limit is for.</param>
    /// <param name="limitKts">The closing limit, knots.</param>
    public static void ShowParkedHolderYield(AircraftState mover, AircraftState obstacle, double limitKts)
    {
        if (TugMoveAgainstParked(mover, obstacle) is not null)
        {
            ShowTugMoveYield(mover, obstacle, limitKts);
            return;
        }

        if (mover.IsShadow || !Rests(obstacle) || !HoldsUnderRequest(mover, limitKts) || !BindsAheadOfEarlierPairs(mover, limitKts))
        {
            return;
        }

        mover.Ground.AutoYieldTarget = obstacle.Callsign;
        mover.Ground.AutoYieldIsFollowing = false;
    }

    /// <summary>
    /// Whether <paramref name="limitKts"/> holds <paramref name="mover"/> far enough under the speed it asks for to name the holder
    /// (<see cref="ShowParkedHolderYield"/>): a stop holds any mover that asks to move, since a tight turn off a stand is asked for
    /// at under <see cref="ParkedHolderYieldMarginKts"/>; any other limit holds it by more than that margin.
    /// </summary>
    private static bool HoldsUnderRequest(AircraftState mover, double limitKts)
    {
        double requestedKts = LiveRequestedSpeedKts(mover);
        return (limitKts <= 0.0) ? (requestedKts > 0.0) : (limitKts < requestedKts - ParkedHolderYieldMarginKts);
    }

    /// <summary>
    /// Whether <paramref name="limitKts"/>, not yet applied, binds <paramref name="mover"/> ahead of the pairs resolved so far
    /// this pass: no limit yet, or one no stricter than it — strictly looser when an earlier pair already named a yield, so
    /// that pair keeps its label on a tie.
    /// </summary>
    private static bool BindsAheadOfEarlierPairs(AircraftState mover, double limitKts)
    {
        if (mover.Ground.SpeedLimit is not { } bound)
        {
            return true;
        }

        return (limitKts < bound) || ((limitKts <= bound) && (mover.Ground.AutoYieldTarget is null));
    }

    /// <summary>
    /// The speed <paramref name="mover"/> asks for now: its navigator's request before the ground speed limit
    /// (<see cref="GroundNavigator.RequestedSpeedKts"/>) while taxiing or following; else, and before the navigator first
    /// publishes one, the controller's taxi speed, else its category's default.
    /// </summary>
    private static double LiveRequestedSpeedKts(AircraftState mover)
    {
        double? navigator = mover.Phases?.CurrentPhase switch
        {
            TaxiingPhase taxiing => taxiing.NavRequestedSpeedKts,
            FollowingPhase following => following.NavRequestedSpeedKts,
            _ => null,
        };
        return navigator
            ?? mover.Ground.CommandedTaxiSpeedKts
            ?? CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(mover.AircraftType));
    }

    private static double? ApplyClosingLimit(
        AircraftState mover,
        double moveDir,
        AircraftState obstacle,
        MovementState obstacleState,
        double distFt,
        Action<string>? diagnosticLog
    )
    {
        if (ComputeClosingLimit(mover, moveDir, obstacle, obstacleState, distFt, diagnosticLog) is { } result)
        {
            ApplyMinLimit(
                mover,
                result.Limit,
                new LimitCause(result.Reason, obstacle, distFt, result.RoomFt, result.Closure),
                ClosingEdgeKind(result.Reason, obstacleState)
            );
            return result.Limit;
        }

        return null;
    }

    /// <summary>
    /// Resolve a Crossing pair (close in space, paths not on a shared edge or node).
    /// Real ground ops resolve a path conflict to "one holds, one goes" — never a
    /// symmetric mutual crawl, and never an indefinite creep (7110.65 3-7-2 HOLD/
    /// FOLLOW phraseology; AIM 4-3-18.b pilot give-way = a definite stop, not a
    /// crawl). Three rules:
    /// <list type="number">
    /// <item>An aircraft on the runway surface has priority — a plain ground crosser
    /// yields. Never strand an aircraft clearing the runway — it continues until the whole aircraft is past
    /// the hold line, into a ramp area if that is where it is going (AIM 4-3-21.b).</item>
    /// <item>Closing direction comes from the path the aircraft will drive (the heading against a parked or held obstacle
    /// and for the head-on fallback), not its heading
    /// (<see cref="ClosingDirectionDeg"/>), and holds even when it is momentarily stopped (a
    /// taxiing/exiting aircraft that has braked for the conflict), so its hold stays latched
    /// instead of clearing and re-pinning each tick. Genuinely parked/held aircraft contribute no
    /// closing direction — they remain passable obstacles.</item>
    /// <item>If both would have to stop for each other (a crossing collision course),
    /// pick ONE holder (<see cref="ChooseMutualStopHolder"/>) and let the other proceed,
    /// instead of stopping both into a slow-motion gridlock, except a taxier held inside the floor of the other's tow
    /// (<see cref="NeedsSingleHolder"/>), where both stay held until the controller acts.</item>
    /// </list>
    /// </summary>
    private static void ResolveCrossing(
        AircraftState a,
        MovementState stateA,
        AircraftState b,
        MovementState stateB,
        double distFt,
        bool routesKnown,
        Action<string>? diagnosticLog
    )
    {
        // Route-based closing direction: a non-parked aircraft keeps a direction
        // even at gs=0 so a yielder that has braked for the conflict stays pinned.
        double? closeDirA = ClosingDirectionDeg(a);
        double? closeDirB = ClosingDirectionDeg(b);

        // Rule 1: the higher-ranked aircraft (a runway user, else one vacating a runway) proceeds; the other yields.
        var sideA = new CrossingSide(a, stateA, closeDirA, RankOf(a));
        var sideB = new CrossingSide(b, stateB, closeDirB, RankOf(b));
        if (TryYieldByRank(sideA, sideB, distFt, diagnosticLog))
        {
            return;
        }

        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? limitForA = ClosingLimitFor(sideA, sideB, distFt, diagnosticLog);
        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? limitForB = ClosingLimitFor(sideB, sideA, distFt, diagnosticLog);

        diagnosticLog?.Invoke(
            $"  [Crossing] {a.Callsign}(dir={closeDirA?.ToString("F0", CultureInfo.InvariantCulture) ?? "none"},gs={a.GroundSpeed:F1})"
                + $"→limit={limitForA?.Limit.ToString("F1", CultureInfo.InvariantCulture) ?? "null"} "
                + $"{b.Callsign}(dir={closeDirB?.ToString("F0", CultureInfo.InvariantCulture) ?? "none"},gs={b.GroundSpeed:F1})"
                + $"→limit={limitForB?.Limit.ToString("F1", CultureInfo.InvariantCulture) ?? "null"} dist={distFt:F0}ft"
        );

        if (NeedsSingleHolder(a, limitForA, b, limitForB, diagnosticLog))
        {
            // Hold one so the other proceeds instead of a mutual deadlock; ChooseMutualStopHolder picks
            // which. closeDirA/closeDirB are non-null here (a <= 0 limit was computed from each).
            PriorityCall call = MutualStopCall(a, closeDirA!.Value, b, closeDirB!.Value);
            AircraftState mover = ReferenceEquals(call.Holder, a) ? b : a;
            diagnosticLog?.Invoke($"  [Crossing] mutual stop: {call.Holder.Callsign} holds, {mover.Callsign} proceeds");
            HoldOneReleaseOther(new MutualStop(call.Holder, mover, call.Reason, "crossing hold", distFt), diagnosticLog);
        }
        else
        {
            if (limitForA is { } resultA)
            {
                diagnosticLog?.Invoke($"  [Crossing] one-sided: {a.Callsign} limited {resultA.Limit:F1} ({resultA.Reason}) for {b.Callsign}");
                ApplyHolderLimit(a, resultA, b, distFt, ClosingEdgeKind(resultA.Reason, stateB));
            }
            if (limitForB is { } resultB)
            {
                diagnosticLog?.Invoke($"  [Crossing] one-sided: {b.Callsign} limited {resultB.Limit:F1} ({resultB.Reason}) for {a.Callsign}");
                ApplyHolderLimit(b, resultB, a, distFt, ClosingEdgeKind(resultB.Reason, stateA));
            }
        }

        // Head-on fallback: two aircraft actually moving toward each other, so current motion — the headings give it, not the route.
        if ((closeDirA is not null) && (closeDirB is not null) && (a.GroundSpeed > 0) && (b.GroundSpeed > 0))
        {
            ResolveHeadOn(a, a.TrueHeading.Degrees, b, b.TrueHeading.Degrees, distFt, arbitrate: routesKnown);
        }
    }

    /// <summary>
    /// Whether a crossing pair that stops both sides (each limit at or under 0 kt) needs
    /// <see cref="ChooseMutualStopHolder"/> to pick one holder and release the other. Not when one side is a taxier held
    /// inside the floor of the other's tow (<see cref="TaxierHeldInsideTowFloor"/>): both stay held, each by its own limit,
    /// until the controller acts, so the floor is never broken.
    /// </summary>
    /// <param name="a">One aircraft of the pair.</param>
    /// <param name="limitForA">The closing limit for <paramref name="a"/>, if any.</param>
    /// <param name="b">The other aircraft of the pair.</param>
    /// <param name="limitForB">The closing limit for <paramref name="b"/>, if any.</param>
    /// <param name="diagnosticLog">Receives the both-held line, when given.</param>
    /// <returns>True when both limits stop their aircraft and neither is a taxier held inside the other's tow floor.</returns>
    private static bool NeedsSingleHolder(
        AircraftState a,
        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? limitForA,
        AircraftState b,
        (double Limit, string Reason, double? RoomFt, StopClosure Closure)? limitForB,
        Action<string>? diagnosticLog
    )
    {
        if ((limitForA is not { Limit: <= 0 }) || (limitForB is not { Limit: <= 0 }))
        {
            return false;
        }

        (AircraftState Taxier, AircraftState Tow)? held =
            TaxierHeldInsideTowFloor(a, b) ? (a, b)
            : TaxierHeldInsideTowFloor(b, a) ? (b, a)
            : null;
        if (held is not { } pair)
        {
            return true;
        }

        diagnosticLog?.Invoke($"  [Crossing] both held: {pair.Taxier.Callsign} inside {pair.Tow.Callsign}'s floor");
        return false;
    }

    /// <summary>
    /// The closing limit for <paramref name="mover"/> against <paramref name="other"/>: against a parked or held obstacle the
    /// mover's heading decides, since the route look-ahead already reads its route, and against a routed one the mover's own
    /// closing direction stands.
    /// </summary>
    private static (double Limit, string Reason, double? RoomFt, StopClosure Closure)? ClosingLimitFor(
        CrossingSide mover,
        CrossingSide other,
        double distFt,
        Action<string>? log
    ) =>
        (mover.Dir is { } dir)
            ? ComputeClosingLimit(mover.Ac, (other.Dir is null) ? mover.Ac.TrueHeading.Degrees : dir, other.Ac, other.State, distFt, log)
            : null;

    /// <summary>One aircraft of a crossing pair: its movement state, closing direction (null when parked or held) and rank.</summary>
    private readonly record struct CrossingSide(AircraftState Ac, MovementState State, double? Dir, RunwayRank Rank);

    /// <summary>
    /// Rule 1 of <see cref="ResolveCrossing"/>: of two aircraft of different <see cref="RunwayRank"/>, the higher proceeds and the
    /// other, when a mover closing on it, yields at 0. True when the rule decided the pair (limit or none); false hands the pair
    /// to the normal closing treatment: equal ranks, a yielder with no direction (a parked obstacle keeps the normal treatment so
    /// the priority aircraft still stops rather than driving through it), a pair <see cref="RuleOneBinds"/> leaves alone, or a
    /// conflict whose yielder's own swept path keeps the contact floor from the other (<see cref="YielderPathKeepsContactFloor"/>).
    /// </summary>
    private static bool TryYieldByRank(CrossingSide a, CrossingSide b, double distFt, Action<string>? diagnosticLog)
    {
        if (a.Rank == b.Rank)
        {
            return false;
        }

        (CrossingSide priority, CrossingSide yielder) = (a.Rank > b.Rank) ? (a, b) : (b, a);
        if ((yielder.Dir is not { } yielderDir) || !RuleOneBinds(priority, yielder, distFt))
        {
            return false;
        }

        bool conflict = IsRankYieldConflict(priority, yielder, yielderDir, distFt);
        if (conflict && YielderPathKeepsContactFloor(priority, yielder, diagnosticLog))
        {
            return false;
        }

        if (conflict)
        {
            ApplyRankYield(priority, yielder, distFt, diagnosticLog);
        }

        return true;
    }

    /// <summary>Whether either aircraft of a Rule 1 pair closes on the other into conflict (<see cref="IsClosingConflict"/>).</summary>
    private static bool IsRankYieldConflict(CrossingSide priority, CrossingSide yielder, double yielderDir, double distFt) =>
        (
            (priority.Dir is { } priorityDir)
            && IsClosingConflict(new ClosingPair(priority.Ac, priority.Ac.Position, priorityDir, yielder.Ac, yielder.State, distFt))
        ) || IsClosingConflict(new ClosingPair(yielder.Ac, yielder.Ac.Position, yielderDir, priority.Ac, priority.State, distFt));

    /// <summary>
    /// Whether <paramref name="yielder"/>'s own swept path (<see cref="FirstFoulOnto"/>) keeps the contact floor
    /// (<see cref="PathCrossFloor.Contact"/>) from <paramref name="priority"/>'s outline all the way: the rank yield then does not
    /// hold it, and the pair takes the normal closing treatment. A yielder with no swept path is not shown clear.
    /// </summary>
    private static bool YielderPathKeepsContactFloor(CrossingSide priority, CrossingSide yielder, Action<string>? diagnosticLog)
    {
        if (FirstFoulOnto(yielder.Ac, priority.Ac, PathCrossFloor.Contact) is not { Index: null })
        {
            return false;
        }

        diagnosticLog?.Invoke($"  [Crossing] {yielder.Ac.Callsign}'s path keeps clear of {priority.Ac.Callsign}: no rank yield");
        return true;
    }

    /// <summary>Holds <paramref name="yielder"/> at 0 for <paramref name="priority"/>, a runway user or an aircraft vacating the runway.</summary>
    private static void ApplyRankYield(CrossingSide priority, CrossingSide yielder, double distFt, Action<string>? diagnosticLog)
    {
        bool onRunway = priority.Rank == RunwayRank.RunwayUser;
        diagnosticLog?.Invoke($"  [Crossing] {priority.Ac.Callsign} {(onRunway ? "on runway" : "vacating runway")} → {yielder.Ac.Callsign} yields");
        string reason = onRunway ? "yield to runway aircraft" : "yield to aircraft vacating the runway";
        ApplyMinLimit(yielder.Ac, 0, new LimitCause(reason, priority.Ac, distFt, RoomFt: null, StopClosure.None), EdgeKind.Priority);
    }

    /// <summary>
    /// Whether Rule 1 binds <paramref name="yielder"/> to <paramref name="priority"/>. Always for a runway user. For a vacating
    /// aircraft its way out leads off the runway: moving, it gets priority unless the yielder lies ahead in its path or the
    /// crossing stop curve braked it in the last pass (<see cref="_crossingStopCurveCarried"/>), where the pair takes the normal
    /// treatment so the vacating aircraft keeps its own closing check (AIM 4-3-21.b lets it protrude, not collide). The carry
    /// is per aircraft: while the curve brakes a vacater it loses Rule 1 priority against every other aircraft, not only the
    /// traffic it is braking for, so it is never given the right of way and then loses the curve it was braking on; held
    /// (no direction), it gets priority only against traffic coming head-on into its way out — ahead along its heading inside the
    /// in-path corridor (<see cref="LiesInPath"/>), and closing, which Rule 1's own closing test then checks.
    /// Every other aircraft passing a held vacating one takes the normal closing check: it passes when clear, brakes to the stop
    /// ring, or stops at its own bar.
    /// </summary>
    private static bool RuleOneBinds(CrossingSide priority, CrossingSide yielder, double distFt) =>
        (priority.Rank != RunwayRank.Vacating) || VacaterKeepsPriority(priority.Ac, priority.Dir, yielder.Ac, distFt);

    private static void ResolveHeadOn(AircraftState a, double dirA, AircraftState b, double dirB, double distFt, bool arbitrate)
    {
        double headingDiff = HeadingDifference(dirA, dirB);
        if (headingDiff < HeadOnMinHeadingDiffDeg)
        {
            return;
        }

        if (distFt > OppositeStopDistanceFt)
        {
            return;
        }

        double bearingAtoB = GeoMath.BearingTo(a.Position, b.Position);
        if (HeadingDifference(dirA, bearingAtoB) >= 90)
        {
            return;
        }

        // Anti-parallel on two lanes far enough apart to pass abeam is a pass, not a head-on: neither
        // aircraft is on the other's track. A same-corridor head-on has ~no lateral offset and still holds.
        if (HasParallelTrackLateralRoom(a, dirA, b, dirB))
        {
            return;
        }

        if (arbitrate)
        {
            // The pair is a Crossing on the ground graph — i.e. they are on different, non-converging
            // edges, so their routes diverge past this point (a true same-corridor head-on would have
            // classified as SameEdgeHeadOn). Stopping BOTH gridlocks them — and a turning aircraft is
            // momentarily anti-parallel to a neighbour it will turn away from. Hold one and let the
            // other proceed (ChooseMutualStopHolder).
            PriorityCall call = MutualStopCall(a, dirA, b, dirB);
            AircraftState mover = ReferenceEquals(call.Holder, a) ? b : a;
            HoldOneReleaseOther(new MutualStop(call.Holder, mover, call.Reason, "head-on hold", distFt), DebugSink);
            return;
        }

        // No ground graph to confirm diverging routes (e.g. off-graph): treat as a genuine collision
        // course and stop both.
        ApplyMinLimit(a, 0, new LimitCause("head-on", b, distFt, RoomFt: null, StopClosure.None), EdgeKind.Hard);
        ApplyMinLimit(b, 0, new LimitCause("head-on", a, distFt, RoomFt: null, StopClosure.None), EdgeKind.Hard);
    }

    // --- Helpers ---

    /// <summary>
    /// On the runway by phase evidence alone: landing, taking off, lining up, or rolling out on the centerline (a shadow: by
    /// the geometry stamped on it this pass). A generic holding-in-position aircraft is not.
    /// </summary>
    private static bool IsOnRunwayByPhase(AircraftState ac) =>
        ac.IsShadow ? ac.Ground.ExternalOnRunway : RunwayOccupancy.OccupiesSurface(RunwayOccupancy.ClassifyByPhase(ac, runway: null));

    /// <summary>
    /// The rank the phase alone gives: a runway user when on the runway by phase (<see cref="IsOnRunwayByPhase"/>), else the rest.
    /// </summary>
    private static RunwayRank FloorRank(AircraftState ac) => IsOnRunwayByPhase(ac) ? RunwayRank.RunwayUser : RunwayRank.Rest;

    /// <summary>The aircraft's rank in the pass in flight (<see cref="_runwayRanks"/>), else its phase-only rank.</summary>
    private static RunwayRank RankOf(AircraftState ac) =>
        ((_runwayRanks is { } ranks) && ranks.TryGetValue(ac, out RunwayRank rank)) ? rank : FloorRank(ac);

    /// <summary>
    /// The aircraft's <see cref="RunwayRank"/> against the pass layout's runways. With no layout or no runways, and for a shadow,
    /// the phase alone decides (<see cref="FloorRank"/>), as it does for an aircraft whose own runway is another airport's. At the
    /// pass airport: a LAHSO hold (<see cref="RunwayHoldingPhase"/>) and a stop inside the holding distance after an exit are
    /// vacating, never runway users; a line-up is a runway user only once its main gear is over its runway's strict pavement; a
    /// generic hold in position over any runway's strict pavement is vacating; and an aircraft not on a runway by its phase is
    /// vacating while <see cref="RunwayOccupancy.IsVacating"/> holds for any of the runways.
    /// </summary>
    private static RunwayRank ComputeRank(AircraftState ac, AirportGroundLayout? layout, IReadOnlyList<RunwayInfo> runways)
    {
        RunwayRank floor = FloorRank(ac);
        if (ac.IsShadow || (layout is null) || (runways.Count == 0))
        {
            return floor;
        }

        return PassAirportRank(ac, floor, layout, runways);
    }

    /// <summary>
    /// <see cref="ComputeRank"/> at the pass airport, by phase: a LAHSO hold, a stop inside the holding distance or a <c>CLRWY</c>
    /// hold with its tail inside the runway (<see cref="HoldingInPositionPhase.TailInsideRunway"/>) is vacating when
    /// the aircraft's own runway is here (else the floor); a line-up before its own runway's strict pavement is vacating or the
    /// rest; a generic hold in position over any runway's strict pavement is vacating; a runway user by phase stays one; anyone
    /// else is vacating or the rest (<see cref="VacatingOrRest"/>).
    /// </summary>
    private static RunwayRank PassAirportRank(AircraftState ac, RunwayRank floor, AirportGroundLayout layout, IReadOnlyList<RunwayInfo> runways)
    {
        RunwayInfo? own = ac.Phases?.CurrentPhaseRunway;
        RunwayInfo? ownHere = ((own is not null) && RunwayOccupancy.IsLayoutOf(layout, own)) ? own : null;
        return ac.Phases?.CurrentPhase switch
        {
            RunwayHoldingPhase
            or HoldingAfterExitPhase { StoppedInsideHoldingDistance: true }
            or HoldingInPositionPhase { TailInsideRunway: not null } => (ownHere is not null) ? RunwayRank.Vacating : floor,
            LineUpPhase when (ownHere is { } lineUpRunway) && !RunwayOccupancy.IsOverStrictPavement(ac.Position, lineUpRunway) => VacatingOrRest(
                ac,
                layout,
                runways
            ),
            HoldingInPositionPhase when IsOverAnyStrictPavement(ac, runways) => RunwayRank.Vacating,
            _ => (floor == RunwayRank.RunwayUser) ? floor : VacatingOrRest(ac, layout, runways),
        };
    }

    private static bool IsOverAnyStrictPavement(AircraftState ac, IReadOnlyList<RunwayInfo> runways) =>
        runways.Any(runway => RunwayOccupancy.IsOverStrictPavement(ac.Position, runway));

    private static RunwayRank VacatingOrRest(AircraftState ac, AirportGroundLayout layout, IReadOnlyList<RunwayInfo> runways)
    {
        var body = AircraftBody.Of(ac.AircraftType);
        return runways.Any(runway => RunwayOccupancy.IsVacating(ac, body, runway, layout)) ? RunwayRank.Vacating : RunwayRank.Rest;
    }

    /// <summary>
    /// Whether <paramref name="other"/> lies ahead in <paramref name="ac"/>'s path: less than 90° off its direction of travel and
    /// no farther to the side of its track than the two wingspans need to pass (<see cref="RequiredLateralClearanceFt"/>; with no
    /// wingspan on record for either, any aircraft ahead). Never for an aircraft with no direction (parked or held).
    /// </summary>
    private static bool LiesInPath(AircraftState ac, double? dir, AircraftState other, double distFt)
    {
        if (dir is not { } moveDir)
        {
            return false;
        }

        double offDeg = HeadingDifference(moveDir, GeoMath.BearingTo(ac.Position, other.Position));
        if (offDeg >= 90)
        {
            return false;
        }

        double lateralFt = distFt * Math.Sin(offDeg * Math.PI / 180.0);
        return (RequiredLateralClearanceFt(ac, other) is not { } requiredFt) || (lateralFt <= requiredFt);
    }

    /// <summary>
    /// True when the aircraft rests by phase — parked, holding, or lining up.
    /// These aircraft are passable obstacles, not active movers, so they
    /// contribute no closing direction in crossing resolution.
    /// </summary>
    private static bool IsRestingPhaseName(string? phaseName) =>
        phaseName is "At Parking" or "Holding After Pushback" or "Holding After Exit" or "Holding In Position" or "LinedUpAndWaiting" or "LiningUp"
        || (phaseName is not null && phaseName.StartsWith("Holding Short", StringComparison.Ordinal));

    /// <summary>
    /// True when the aircraft rests: on its stand to others (parked, or cleared but not yet off it), or in a resting-named
    /// phase (parked, holding, lining up) or under any controller hold, and genuinely at rest — a passable obstacle. A taxiing or runway-exiting
    /// aircraft momentarily stopped for a conflict is NOT — it is yielding and keeps
    /// its closing direction. Conversely, a stationary-named phase that
    /// is actually rolling (a lining-up aircraft, a held aircraft still decelerating)
    /// is a mover, not an obstacle (#407, #409).
    /// </summary>
    internal static bool Rests(AircraftState ac) =>
        StandPresence.IsParkedOnStandForOthers(ac)
        || Rests(ac.Ground.IsImmobile, ac.Phases?.CurrentPhase?.Name, ac.GroundSpeed, ac.Targets.TargetSpeed);

    /// <summary>
    /// The same classification from the plain facts it reads, for a caller that holds no <see cref="AircraftState"/> —
    /// the client, which sees the other aircraft only as they arrive on the wire.
    /// </summary>
    /// <param name="isImmobile">The aircraft is under a controller hold.</param>
    /// <param name="phaseName">Its current phase's name, or null when it has none.</param>
    /// <param name="groundSpeedKts">Its ground speed, knots.</param>
    /// <param name="targetSpeedKts">The speed it is commanding, knots, or null when it commands none.</param>
    /// <returns>True when the aircraft is a passable obstacle at rest.</returns>
    public static bool Rests(bool isImmobile, string? phaseName, double groundSpeedKts, double? targetSpeedKts) =>
        (isImmobile || IsRestingPhaseName(phaseName)) && IsAtRest(groundSpeedKts, targetSpeedKts);

    private static (double StopFt, double TrailFt) GetSeparation(AircraftState leader, AircraftState trailer)
    {
        double stopDist = StopDistanceFt(AircraftLength.ResolveFt(leader.AircraftType), AircraftLength.ResolveFt(trailer.AircraftType));
        double trailDist = Math.Max(DefaultTrailDistanceFt, stopDist + 100.0);
        return (stopDist, trailDist);
    }

    /// <summary>
    /// The centre-to-centre distance (ft) of the stop ring between two aircraft <paramref name="lengthAFt"/> and
    /// <paramref name="lengthBFt"/> long: their half-lengths and <see cref="StopBufferFt"/>, never under
    /// <see cref="DefaultStopDistanceFt"/>.
    /// </summary>
    private static double StopDistanceFt(double lengthAFt, double lengthBFt) =>
        Math.Max(DefaultStopDistanceFt, ((lengthAFt + lengthBFt) / 2) + StopBufferFt);

    /// <summary>
    /// The gap (ft) the stop ring leaves between the facing ends of two aircraft <paramref name="lengthAFt"/> and
    /// <paramref name="lengthBFt"/> long (<see cref="StopDistanceFt"/> less their half-lengths): <see cref="StopBufferFt"/>, or
    /// more for a short pair the <see cref="DefaultStopDistanceFt"/> floor sets the ring of.
    /// </summary>
    public static double StopGapFt(double lengthAFt, double lengthBFt) => StopDistanceFt(lengthAFt, lengthBFt) - ((lengthAFt + lengthBFt) / 2);

    /// <summary>
    /// Limits <paramref name="trailer"/> behind <paramref name="leader"/> <paramref name="distFt"/> ahead: a stop inside the
    /// pair's stop ring. Outside it, a crosser (<see cref="HasCrossingStopCurve"/>) brakes along its crossing stop curve
    /// whenever that binds or holds its speed (<see cref="CrossingStopCurveKts"/>), inside the trail band or beyond it; any other
    /// trailer inside the band, and a crosser carried past its crossing whose curve neither binds nor holds, takes the trail match
    /// (the leader's ground speed). A crosser still in its crossing takes no trail match.
    /// </summary>
    private static void ApplyTrailLimit(AircraftState trailer, AircraftState leader, double distFt)
    {
        (double stopDist, double trailDist) = GetSeparation(leader, trailer);
        if (distFt <= stopDist)
        {
            ApplyMinLimit(trailer, 0, new LimitCause("trail stop", leader, distFt, RoomFt: null, StopClosure.None), EdgeKind.Trail);
            return;
        }

        double roomFt = distFt - stopDist;
        if (HasCrossingStopCurve(trailer))
        {
            StopClosure closure = ClosureOf(leader, trailer);
            if (CrossingStopCurveKts(trailer, closure, roomFt) is { } curveKts)
            {
                ApplyMinLimit(trailer, curveKts, new LimitCause(CrossingStopCurveReason, leader, distFt, roomFt, closure), EdgeKind.Trail);
                return;
            }
        }

        if ((distFt <= trailDist) && !IsCrossingRunway(trailer))
        {
            ApplyMinLimit(trailer, leader.GroundSpeed, new LimitCause("trail match", leader, distFt, roomFt, StopClosure.None), EdgeKind.Trail);
        }
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/> brakes onto a stop ahead by the crossing stop curve (<see cref="CrossingStopCurveKts"/>):
    /// it is crossing a runway (<see cref="IsCrossingRunway"/>), or the curve limited it in the last pass
    /// (<see cref="_crossingStopCurveCarried"/>), so a crossing that ends behind traffic keeps braking along the curve rather than
    /// handing off to the proximity trail or a one-pass stop.
    /// </summary>
    private static bool HasCrossingStopCurve(AircraftState aircraft) =>
        IsCrossingRunway(aircraft) || (_crossingStopCurveCarried?.Contains(aircraft) == true);

    /// <summary>
    /// Whether <paramref name="aircraft"/> is crossing a runway: in a <see cref="CrossingRunwayPhase"/>, not merely
    /// taxiing toward a cleared crossing's near bar. A crossing takes no slowdown behind traffic on the runway, where it should not linger — by
    /// analogy with AIM 4-3-21.a, which says a pilot "should not stop or reverse course on the runway without first obtaining ATC
    /// approval": the trail match, the proximity trail and the convergence slowdown give it instead the braking onto the stop
    /// (<see cref="CrossingStopCurveKts"/>), and the detector's stops (the stop ring, a hold) still apply.
    /// </summary>
    private static bool IsCrossingRunway(AircraftState aircraft) => aircraft.Phases?.CurrentPhase is CrossingRunwayPhase;

    /// <summary>
    /// The limit (kt) a crosser (<see cref="HasCrossingStopCurve"/>) takes with <paramref name="roomFt"/> left before the stop
    /// ahead of it, with <paramref name="closure"/> the traffic's travel toward it while it stops (<see cref="ClosureOf"/>),
    /// whether or not the pair is inside the trail band (the closing check and the trail match consult it for any crosser
    /// outside the stop ring): the braking curve onto the stop (<see cref="StopCurveKts"/>) at the rate its stop needs over the
    /// whole room (<see cref="NeededStopRate"/>), no softer than its taxi brake rate and no harder than its firm rate
    /// (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>). That curve is at or above its ground speed only while a
    /// taxi-rate stop still fits, the stop beyond its own stopping distance: a crosser the curve did not bind in the last pass
    /// then keeps the speed the crossing is flying (null), and one it bound (<see cref="_crossingStopCurveCarried"/>) holds its
    /// ground speed, which carries the curve on, until it is released (<see cref="CrossingStopCurveReleases"/>): the traffic
    /// opening and the taxi-rate curve with <paramref name="closure"/> no longer binding, or the room exceeding its taxi-rate
    /// stop plus the traffic's travel the curve counted when it bound plus one pass's travel.
    ///
    /// <para>The rate is the one the stop needs rather than a switch between the taxi and the firm rate: the room shrinks by a
    /// pass's travel each pass, and switching to the firm rate on the pass the taxi-rate stop stops fitting would lift the curve
    /// above the ground speed and release a crosser the curve was holding. The caller passes the same room and closure to
    /// <see cref="ApplyMinLimit"/>, so the curve is floored at what the crosser's brakes shed in one pass
    /// (<see cref="FlooredLimitKts"/>).</para>
    ///
    /// <para>A crosser is clear of the runway only once its tail is past the far holding-position marking: AIM 4-3-21.b,
    /// "An aircraft is considered clear of the runway when all parts of the aircraft are past the runway edge and there are no
    /// restrictions to its continued movement beyond the runway holding position markings". So while it is still in its
    /// crossing with that point ahead (<see cref="CrossingRunwayPhase.TailClearRemainingFt"/>) and the obstacle closing on it
    /// (an obstacle not closing leaves the curve ending at the ring, which a floor would only move to the firm rate), a binding
    /// curve is held no lower than the stop curve onto that point (<see cref="TailClearFloorKts"/>) unless even the firm-rate
    /// closing curve is lower, in which case it stops on the runway along that one; and never above its ground speed, so a
    /// crosser the curve binds never speeds up. A stop (zero) is never raised.</para>
    /// </summary>
    private static double? CrossingStopCurveKts(AircraftState crosser, StopClosure closure, double roomFt)
    {
        AircraftCategory category = AircraftCategorization.Categorize(crosser.AircraftType);
        double rate = NeededStopRate(crosser.GroundSpeed, closure, roomFt, category);
        double curveKts = StopCurveKts(crosser.GroundSpeed, closure, rate, roomFt);
        if (curveKts >= crosser.GroundSpeed)
        {
            bool boundLastPass = _crossingStopCurveCarried?.Contains(crosser) == true;
            return (boundLastPass && !CrossingStopCurveReleases(crosser, closure, roomFt, category)) ? crosser.GroundSpeed : null;
        }

        return (curveKts > 0.0) && (closure.ClosingKts > 0.0) && (TailClearFloorKts(crosser, closure, roomFt) is { } floorKts)
            ? Math.Min(crosser.GroundSpeed, Math.Max(curveKts, floorKts))
            : curveKts;
    }

    /// <summary>
    /// Whether <paramref name="crosser"/>, held at its ground speed because the crossing stop curve bound it in an earlier pass
    /// and is now at or above that speed (<see cref="CrossingStopCurveKts"/>), is released. It is released when either holds:
    /// the traffic is opening (<see cref="StopClosure.Opening"/>) and the stop curve at its taxi brake rate over
    /// <paramref name="roomFt"/> with <paramref name="closure"/> (<see cref="StopCurveKts"/>, which takes one pass's travel of
    /// both aircraft off the room) no longer binds, at or above its ground speed; or <paramref name="roomFt"/> exceeds its
    /// taxi-rate stop from its ground speed, plus the traffic's travel toward it the curve counted when it bound, capped as it
    /// was then (<see cref="_crossingStopCurveBoundTravel"/>, as the pass started; zero for a crosser with none recorded), plus
    /// one pass's travel of both aircraft with <paramref name="closure"/>. Otherwise it stays held.
    /// </summary>
    private static bool CrossingStopCurveReleases(AircraftState crosser, StopClosure closure, double roomFt, AircraftCategory category)
    {
        double taxiRate = CategoryPerformance.TaxiDecelRate(category);
        if (closure.Opening && (StopCurveKts(crosser.GroundSpeed, closure, taxiRate, roomFt) >= crosser.GroundSpeed))
        {
            return true;
        }

        double boundTravelFt = _crossingStopCurveBoundTravel?.GetValueOrDefault(crosser) ?? 0.0;
        double passTravelFt = (crosser.GroundSpeed + closure.ClosingKts) * GroundStopBraking.FeetPerSecondPerKt * DetectorIntervalSeconds;
        return roomFt > GroundStopBraking.StoppingDistanceFt(crosser.GroundSpeed, taxiRate) + boundTravelFt + passTravelFt;
    }

    /// <summary>
    /// The floor (kt) under a binding crossing stop curve for <paramref name="crosser"/> still in its crossing with its tail
    /// short of the far holding-position marking (<see cref="CrossingRunwayPhase.TailClearRemainingFt"/>), else null: the plain
    /// stop curve (no closure) onto that point, at the taxi rate when a taxi-rate stop from its ground speed fits there and at
    /// the firm rate otherwise, but no higher than the closing curve at the firm rate over <paramref name="roomFt"/>, with
    /// <paramref name="closure"/> counted.
    /// </summary>
    private static double? TailClearFloorKts(AircraftState crosser, StopClosure closure, double roomFt)
    {
        if (
            (crosser.Phases?.CurrentPhase is not CrossingRunwayPhase crossing)
            || (crossing.TailClearRemainingFt(crosser.Position) is not { } tailClearFt)
            || (tailClearFt <= 0.0)
        )
        {
            return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(crosser.AircraftType);
        double firmRate = CategoryPerformance.ExpediteExitDecelRate(category);
        double taxiRate = CategoryPerformance.TaxiDecelRate(category);
        double tailClearRate = GroundStopBraking.StoppingDistanceFt(crosser.GroundSpeed, taxiRate) <= tailClearFt ? taxiRate : firmRate;
        double tailClearKts = StopCurveKts(crosser.GroundSpeed, StopClosure.None, tailClearRate, tailClearFt);
        double firmClosingKts = StopCurveKts(crosser.GroundSpeed, closure, firmRate, roomFt);
        return Math.Min(tailClearKts, firmClosingKts);
    }

    /// <summary>
    /// The speed (kt) whose stop at <paramref name="rate"/>, plus <paramref name="closure"/>'s travel toward the crosser while
    /// it stops, fits the room left once this pass's travel of both aircraft is taken off <paramref name="roomFt"/> (physics
    /// flies the limit until the next pass: read where the crosser stands, the limit trails it by a pass and it reaches the stop
    /// still rolling). An obstacle closing at c the whole stop: v²/(2·a) + c·v/a = room, so v = k / (c + √(c² + k)) with
    /// k = 2·a·room, which is √(2·a·room) for an obstacle not closing. A braking obstacle travels no further than its own stop
    /// (<see cref="StopClosure.StopFt"/>): once that caps its travel, v = √(2·a·(room − its stop)).
    /// </summary>
    private static double StopCurveKts(double groundSpeedKts, StopClosure closure, double rate, double roomFt)
    {
        double passTravelFt = (groundSpeedKts + closure.ClosingKts) * GroundStopBraking.FeetPerSecondPerKt * DetectorIntervalSeconds;
        double aheadFt = Math.Max(roomFt - passTravelFt, 0.0);
        if (closure.StopFt is { } obstacleStopFt)
        {
            double cappedKts = Math.Sqrt(2.0 * rate * Math.Max(aheadFt - obstacleStopFt, 0.0) / GroundStopBraking.FeetPerSecondPerKt);
            if (closure.TravelFt(cappedKts / rate) >= obstacleStopFt)
            {
                return cappedKts;
            }
        }

        double k = 2.0 * rate * aheadFt / GroundStopBraking.FeetPerSecondPerKt;
        return k > 0.0 ? k / (closure.ClosingKts + Math.Sqrt((closure.ClosingKts * closure.ClosingKts) + k)) : 0.0;
    }

    /// <summary>
    /// The rate (kt/s) a stop from <paramref name="groundSpeedKts"/> needs to fit <paramref name="roomFt"/> with
    /// <paramref name="closure"/>'s travel toward the stopping aircraft counted: a* = (GS²/2 + c·GS)·F / R, with F feet per
    /// second per knot; once the traffic's own stop S (<see cref="StopClosure.StopFt"/>) caps its travel, a* = GS²·F / (2·(R − S)),
    /// and the firm rate when R ≤ S. Taken over the whole room, never the room less a pass, and held between
    /// <paramref name="category"/>'s taxi brake rate and its firm rate (<see cref="CategoryPerformance.ExpediteExitDecelRate"/>):
    /// a stop that fits at the taxi rate brakes no softer than that, and one that needs more than the firm rate brakes at it.
    /// </summary>
    private static double NeededStopRate(double groundSpeedKts, StopClosure closure, double roomFt, AircraftCategory category)
    {
        double taxiRate = CategoryPerformance.TaxiDecelRate(category);
        double firmRate = CategoryPerformance.ExpediteExitDecelRate(category);
        if (roomFt <= 0.0)
        {
            return firmRate;
        }

        double stopTermFt = groundSpeedKts * groundSpeedKts / 2.0 * GroundStopBraking.FeetPerSecondPerKt;
        double closingTermFt = closure.ClosingKts * groundSpeedKts * GroundStopBraking.FeetPerSecondPerKt;
        double neededRate = (stopTermFt + closingTermFt) / roomFt;
        if ((neededRate > 0.0) && (closure.StopFt is { } obstacleStopFt) && (closingTermFt / neededRate > obstacleStopFt))
        {
            neededRate = roomFt > obstacleStopFt ? stopTermFt / (roomFt - obstacleStopFt) : firmRate;
        }

        return Math.Clamp(neededRate, taxiRate, firmRate);
    }

    /// <summary>
    /// Whether a stop from <paramref name="groundSpeedKts"/> at <paramref name="rate"/>, plus <paramref name="closure"/>'s
    /// travel toward the stopping aircraft while it stops, takes more than <paramref name="roomFt"/>.
    /// </summary>
    private static bool ClosingStopOverrunsRoom(double groundSpeedKts, double rate, StopClosure closure, double roomFt) =>
        GroundStopBraking.StoppingDistanceFt(groundSpeedKts, rate) + closure.TravelFt(groundSpeedKts / rate) > roomFt;

    /// <summary>
    /// How <paramref name="obstacle"/> closes on <paramref name="stopper"/> while it stops (<see cref="StopClosure"/>): its
    /// ground-speed component along the bearing from it to the stopper, in the direction physics moves it (its pushback heading
    /// under a push, else its heading), zero when it moves across or away; whether it is opening, that component pointing away
    /// from the stopper; and, when it is braking to a stop at the start of the pass, its projected stop, which caps its
    /// travel: it brakes along its move heading, so its travel toward the stopper before it stops is its own stopping
    /// distance from its ground speed times the cosine of that heading's angle off the bearing, never below zero. It brakes
    /// at the rate <see cref="StoppingRateOf"/> gives. An aircraft slowing to a positive target keeps moving, so its travel
    /// is not capped. Read from the state at the start of the pass, it is the same whichever pair the pass resolves first.
    /// </summary>
    public static StopClosure ClosureOf(AircraftState obstacle, AircraftState stopper)
    {
        double moveDeg = (obstacle.Ground.PushbackTrueHeading ?? obstacle.TrueHeading).Degrees;
        double offDeg = HeadingDifference(moveDeg, GeoMath.BearingTo(obstacle.Position, stopper.Position));
        double cosOff = Math.Cos(offDeg * Math.PI / 180.0);
        double towardKts = obstacle.GroundSpeed * cosOff;
        double closingKts = Math.Max(towardKts, 0.0);
        bool opening = towardKts < 0.0;
        if (StoppingRateOf(obstacle) is not { } obstacleRate)
        {
            return new StopClosure(closingKts, StopFt: null, Opening: opening);
        }

        double projectedStopFt = Math.Max(0.0, GroundStopBraking.StoppingDistanceFt(obstacle.GroundSpeed, obstacleRate) * cosOff);
        return new StopClosure(closingKts, projectedStopFt, Opening: opening);
    }

    /// <summary>
    /// The rate (kt/s) <paramref name="obstacle"/> brakes to a stop at, as <see cref="ClosureOf"/> reads it: its published
    /// decel rate when it publishes one toward a speed target of zero or below; else, when the detector braked it in its last
    /// pass (<see cref="_brakedLastPass"/>), the rate physics stops it at, its published decel rate or else its category's
    /// taxi brake rate; null when it is not braking to a stop.
    /// </summary>
    private static double? StoppingRateOf(AircraftState obstacle)
    {
        ControlTargets targets = obstacle.Targets;
        if ((targets.DesiredDecelRate is { } publishedRate) && (targets.TargetSpeed is { } targetKts) && (targetKts <= 0))
        {
            return publishedRate;
        }

        return (_brakedLastPass?.Contains(obstacle) == true)
            ? (targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(obstacle.AircraftType)))
            : null;
    }

    /// <summary>
    /// Traffic closing on an aircraft that is stopping: its closing speed (kt), never below zero; for traffic braking to a
    /// stop, its projected stop (ft), its stopping distance along its move heading projected onto the line to the stopping
    /// aircraft, which caps how far it closes, null for traffic not braking to a stop; and whether it is opening, its
    /// ground-speed component along the bearing from it to the stopping aircraft pointing away (<see cref="ClosureOf"/>).
    /// </summary>
    public readonly record struct StopClosure(double ClosingKts, double? StopFt, bool Opening)
    {
        /// <summary>No traffic closing.</summary>
        public static StopClosure None => new(0.0, StopFt: null, Opening: false);

        /// <summary>How far (ft) the traffic closes over <paramref name="seconds"/>, no further than its own stop.</summary>
        public double TravelFt(double seconds) =>
            Math.Min(ClosingKts * seconds * GroundStopBraking.FeetPerSecondPerKt, StopFt ?? double.PositiveInfinity);
    }

    /// <summary>
    /// The limit (kt) a trail match (<see cref="ApplyTrailLimit"/>) sets on <paramref name="trailer"/> behind
    /// <paramref name="leader"/>: the leader's ground speed, floored as <see cref="ApplyMinLimit"/> floors it.
    /// </summary>
    private static double TrailMatchKts(AircraftState trailer, AircraftState leader, double distFt) =>
        FlooredLimitKts(trailer, leader.GroundSpeed, distFt - GetSeparation(leader, trailer).StopFt, StopClosure.None);

    /// <summary>
    /// Why a limit is set: the reason the log names, the aircraft it is set for, how far apart the two are (ft), the room (ft)
    /// left before the pair's stop ring when the limit's producer knows it (<see cref="FlooredLimitKts"/>), else null, and the
    /// other aircraft's travel toward this one while it stops that the limit counted: a crossing stop curve's closure
    /// (<see cref="CrossingStopCurveKts"/>), which its floor counts too, and <see cref="StopClosure.None"/> for every other limit.
    /// </summary>
    private readonly record struct LimitCause(string Reason, AircraftState Other, double DistFt, double? RoomFt, StopClosure Closure);

    /// <summary>
    /// Lowers <paramref name="aircraft"/>'s ground speed limit to <paramref name="maxSpeed"/>, keeping the lowest limit the
    /// pairs resolved so far this pass set. A non-zero limit is first floored (<see cref="FlooredLimitKts"/>) when its producer
    /// knows the room (<see cref="LimitCause.RoomFt"/>) left before the pair's stop ring; a stop (zero) stays instant. A crossing
    /// stop curve carries on to the next pass with the travel it counted (<see cref="CarryCrossingStopCurve"/>), and its floor
    /// chooses its rate with the closure the curve counted (<see cref="LimitCause.Closure"/>). A stop is noted in the pass's
    /// wait-for graph as an edge of <paramref name="kind"/> (<see cref="NoteWaitEdge"/>).
    /// </summary>
    private static void ApplyMinLimit(AircraftState aircraft, double maxSpeed, LimitCause cause, EdgeKind kind)
    {
        if (aircraft.IsShadow)
        {
            return;
        }

        maxSpeed = FlooredLimitKts(aircraft, maxSpeed, cause.RoomFt, cause.Closure);
        if (cause.Reason is CrossingStopCurveReason or ConvergenceCrossingStopCurveReason)
        {
            CarryCrossingStopCurve(aircraft, maxSpeed, cause.Closure);
        }

        NoteWaitEdge(aircraft, maxSpeed, cause.Other, kind);
        double? existing = aircraft.Ground.SpeedLimit;
        if (existing is { } ex)
        {
            aircraft.Ground.SpeedLimit = Math.Min(ex, maxSpeed);
        }
        else
        {
            aircraft.Ground.SpeedLimit = maxSpeed;
        }

        if (existing is null || maxSpeed < existing)
        {
            Log.ConflictLimitKtsReasonOtherDist(aircraft.Callsign, maxSpeed, cause.Reason, cause.Other.Callsign, cause.DistFt);
            DebugSink?.Invoke(
                $"    [ApplyMinLimit] {aircraft.Callsign}: limit={maxSpeed:F1} "
                    + $"(was {existing?.ToString("F1", CultureInfo.InvariantCulture) ?? "none"}) "
                    + $"reason={cause.Reason} other={cause.Other.Callsign} dist={cause.DistFt:F0}ft"
            );
        }
    }

    /// <summary>
    /// Carries the crossing stop curve that limits <paramref name="aircraft"/> to <paramref name="limitKts"/> on to the next
    /// pass (<see cref="AircraftGroundOps.CrossingStopCurveCarry"/>), raising the closure travel it carries
    /// (<see cref="AircraftGroundOps.CrossingStopCurveBoundClosureTravelFt"/>) to the travel the curve counted:
    /// <paramref name="closure"/>'s travel toward it while it stops at its taxi brake rate from that limit, no further than the
    /// traffic's own stop (<see cref="StopClosure.TravelFt"/>).
    /// </summary>
    private static void CarryCrossingStopCurve(AircraftState aircraft, double limitKts, StopClosure closure)
    {
        double taxiRate = CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(aircraft.AircraftType));
        double travelFt = closure.TravelFt(limitKts / taxiRate);
        aircraft.Ground.CrossingStopCurveCarry = true;
        aircraft.Ground.CrossingStopCurveBoundClosureTravelFt = Math.Max(aircraft.Ground.CrossingStopCurveBoundClosureTravelFt, travelFt);
    }

    /// <summary>
    /// <paramref name="limitKts"/> raised to the speed <paramref name="aircraft"/> can still brake down from over the next
    /// detector pass (<see cref="BrakingFloorKts"/>, with <paramref name="roomFt"/> the room left before the pair's stop ring):
    /// physics clamps the speed to <see cref="AircraftGroundOps.SpeedLimit"/> at once, so a lower limit would brake the aircraft
    /// harder than its brakes allow. A stop (zero), and a limit whose producer knows no room (a tug move, floored at the towbar
    /// rate by <see cref="TugMoveLimit"/>), are returned as they are.
    /// </summary>
    private static double FlooredLimitKts(AircraftState aircraft, double limitKts, double? roomFt, StopClosure closure) =>
        (limitKts > 0.0) && (roomFt is { } room) ? Math.Max(limitKts, BrakingFloorKts(aircraft, room, closure)) : limitKts;

    private static double HeadingDifference(double h1, double h2)
    {
        double diff = Math.Abs(h1 - h2);
        if (diff > 180)
        {
            diff = 360 - diff;
        }
        return diff;
    }

    /// <summary>
    /// The direction a crossing pair is resolved on: the path the aircraft will drive, not its nose. A push reads the reverse of
    /// the heading (a pull the heading); a routed aircraft reads the bearing to a point half its length (floored at
    /// <see cref="ClosingLookAheadFloorFt"/>) ahead along the route it drives, so a nose turned across the taxiway it is leaving
    /// does not count as closing. Null when it is a passable obstacle (parked or held, the just-pushed aircraft awaiting TAXI
    /// included by its Holding After Pushback phase); a routeless mover — one stopped for a conflict too — keeps its heading, so
    /// its pin stays latched.
    /// </summary>
    internal static double? ClosingDirectionDeg(AircraftState ac)
    {
        if (Rests(ac))
        {
            return null;
        }

        if (ac.Phases?.CurrentPhase is PushbackPhase push)
        {
            return PushbackPose.FlipForKind(ac.TrueHeading.Degrees, push.Kind);
        }

        // A cleared tow braking to rest moves along the push heading the last driven tick left (the nose on a pull).
        if (ac.Phases?.CurrentPhase is TugReleasePhase)
        {
            return (ac.Ground.PushbackTrueHeading ?? ac.TrueHeading).Degrees;
        }

        return (FollowingPhase.DrivenRouteOf(ac) is { IsComplete: false } route) && (LookAheadPoint(ac, route) is { } point)
            ? GeoMath.BearingTo(ac.Position, point)
            : ac.TrueHeading.Degrees;
    }

    /// <summary>The point <c>max(half the aircraft's length, ClosingLookAheadFloorFt)</c> ahead along the route it drives, or null
    /// when that point is within a foot of the aircraft and so names no direction.</summary>
    private static LatLon? LookAheadPoint(AircraftState ac, TaxiRoute route)
    {
        if (AheadAlongRoute(ac, route) is not { } point)
        {
            return null;
        }

        return (GeoMath.DistanceNm(ac.Position, point) * GeoMath.FeetPerNm > 1.0) ? point : null;
    }

    /// <summary>The point <c>max(half the aircraft's length, ClosingLookAheadFloorFt)</c> ahead along the route's polyline from its
    /// position, interpolated on the leg where the distance is reached, and the route's last node once the polyline runs out first.
    /// Read off the node positions, so a short stub or a fillet arc does not turn the first leg's own chord into the direction.</summary>
    private static LatLon? AheadAlongRoute(AircraftState ac, TaxiRoute route)
    {
        if ((route.CurrentSegment is not { } segment) || !RunsAheadOf(ac, segment.Edge))
        {
            return null;
        }

        double remainingFt = Math.Max(AircraftLength.ResolveFt(ac.AircraftType) / 2.0, ClosingLookAheadFloorFt);
        LatLon from = ac.Position;
        for (int i = route.CurrentSegmentIndex; i < route.Segments.Count; i++)
        {
            LatLon to = route.Segments[i].Edge.ToNode.Position;
            double legFt = GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;
            if (legFt >= remainingFt)
            {
                return GeoMath.ProjectPoint(from, new TrueHeading(GeoMath.BearingTo(from, to)), remainingFt / GeoMath.FeetPerNm);
            }

            remainingFt -= legFt;
            from = to;
        }

        return route.Segments[^1].Edge.ToNode.Position;
    }

    /// <summary>Whether the route's current leg describes where the aircraft is and runs ahead of it. A degenerate leg, or one whose
    /// far node lies behind the aircraft, is a route index that has not caught up with the pose: it names no direction to read.</summary>
    private static bool RunsAheadOf(AircraftState ac, DirectionalEdge leg)
    {
        LatLon from = leg.FromNode.Position;
        LatLon to = leg.ToNode.Position;
        if (GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm < 1.0)
        {
            return false;
        }

        return HeadingDifference(GeoMath.BearingTo(ac.Position, to), GeoMath.BearingTo(from, to)) <= 90.0;
    }

    /// <summary>
    /// Picks which aircraft to HOLD when two same-priority movers would each stop for the other, in this order:
    /// <list type="number">
    /// <item>A live-traffic shadow is never the holder: the simulated aircraft is.</item>
    /// <item>The aircraft with the other clearly more dead ahead holds, its off-nose angle to the other smaller by at least
    /// <see cref="FollowerLeadOffNoseMarginDeg"/>, letting the other — which has it more abeam and moves away as it proceeds —
    /// go first (auto FOLLOW/BEHIND, 7110.65 3-7-2.a). It is the aircraft that must stop for the one in front of it, which
    /// includes a <c>FOLLOWG</c> follower with an aircraft nearly on its nose: the taxi clearance never relieves a pilot of
    /// collision avoidance (AIM 4-3-18.b).</item>
    /// <item>Otherwise the ground priority order (<see cref="PriorityHolder"/>): between a <c>FOLLOWG</c> follower and the aircraft
    /// it follows, the follower holds (the lead-chain relation, above every key); then runway rank (<see cref="RunwayRankHolder"/>),
    /// then, with exactly one of the pair in <see cref="FollowingPhase"/>, the follower keeps its place in its chain and the other
    /// aircraft holds.</item>
    /// <item>Otherwise the aircraft reaching the point where the two closing tracks meet later by ETA holds
    /// (<see cref="MutualStopParties"/>), and with equal ETAs the aircraft with the other on its right holds, the other keeping clear
    /// of it (ICAO Annex 2 3.2.2.7.1: when two aircraft converge, the one that has the other on its right gives way). A near head-on
    /// pair — closing directions within <see cref="HeadOnTieBreakDeg"/> of reciprocal — keeps the callsign order, since ICAO's
    /// head-on rule ("each shall stop") names no single holder.</item>
    /// </list>
    /// <paramref name="dirA"/>/<paramref name="dirB"/> are the movement (closing) directions the caller already resolved.
    /// Deterministic; no oscillation.
    /// </summary>
    internal static AircraftState ChooseMutualStopHolder(AircraftState a, double dirA, AircraftState b, double dirB) =>
        MutualStopCall(a, dirA, b, dirB).Holder;

    /// <summary>
    /// The holder <see cref="ChooseMutualStopHolder"/> picks, with the key that picked it (<see cref="ShadowReason"/> for the shadow
    /// relation, <see cref="OffNoseReason"/> for the one with the other on its nose, else the reason the order gives).
    /// </summary>
    private static PriorityCall MutualStopCall(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        // A shadow cannot be held (it moves as the real aircraft did): the simulated aircraft is always the holder.
        if (a.IsShadow != b.IsShadow)
        {
            return new PriorityCall(a.IsShadow ? b : a, ShadowReason);
        }

        double offNoseA = HeadingDifference(dirA, GeoMath.BearingTo(a.Position, b.Position));
        double offNoseB = HeadingDifference(dirB, GeoMath.BearingTo(b.Position, a.Position));

        if (Math.Abs(offNoseA - offNoseB) >= FollowerLeadOffNoseMarginDeg)
        {
            return new PriorityCall(offNoseA < offNoseB ? a : b, OffNoseReason);
        }

        // Below the relations, the ground priority order: the global keys (runway rank, the follower keeping its place, ...),
        // then nearer where the two tracks meet by ETA, the right-hand rule and the callsign.
        (PriorityParty partyA, PriorityParty partyB) = MutualStopParties(a, dirA, b, dirB);
        return PriorityHolder(partyA, partyB, PriorityRules.MutualStop);
    }

    /// <summary>The reason of the mutual stop's nose relation: the holder has the other aircraft nearer its nose.</summary>
    private const string OffNoseReason = "other on its nose";

    /// <summary>Whether <paramref name="other"/> lies to the right of <paramref name="self"/> along its closing direction, rather
    /// than dead ahead of it or behind it.</summary>
    private static bool OnItsRight(AircraftState self, double dirDeg, AircraftState other)
    {
        double relativeDeg = (GeoMath.BearingTo(self.Position, other.Position) - dirDeg + 360.0) % 360.0;
        return (relativeDeg > 0.0) && (relativeDeg < 180.0);
    }

    private static AircraftState CallsignHolder(AircraftState a, AircraftState b) => (string.CompareOrdinal(a.Callsign, b.Callsign) >= 0) ? a : b;

    /// <summary>Whether <paramref name="ac"/> is driving a <c>FOLLOWG</c> follow.</summary>
    private static bool IsFollowing(AircraftState ac) => ac.Phases?.CurrentPhase is FollowingPhase;

    /// <summary>
    /// Signed distance (nm) of <paramref name="ac"/> along <paramref name="seg"/> from its from-node — negative
    /// behind that node, positive past it, so farther along the shared edge is always a larger value, however far past
    /// the edge's end node the aircraft has gone.
    ///
    /// <para>Measured along the <b>chord</b> from the segment's from-node to its to-node, not along the edge's
    /// <see cref="DirectionalEdge.DepartureBearing"/>: on a fillet arc that bearing is the tangent at the from-node,
    /// so a projection onto it stops growing once the arc has turned 90° and falls away after — a leader 110° round a
    /// 118° fillet reads 0.94 R against a follower 80° round it at 0.985 R, the very inversion this ordering exists to
    /// fix. Signed progress along the chord rises monotonically all the way round a circular arc of under 180° of
    /// sweep, which is the property that orders an in-trail pair on a fillet.</para>
    ///
    /// <para>There is no degenerate-chord fallback because a segment's two nodes cannot coincide on a real layout:
    /// the parser drops a connector that lands on a taxiway vertex and the fillet generator clamps a cut arm clear of
    /// the 5 ft coincidence threshold, so no segment is ever shorter than that.</para>
    /// </summary>
    private static double AlongEdgeNm(AircraftState ac, TaxiRouteSegment seg)
    {
        LatLon from = seg.Edge.FromNode.Position;
        LatLon to = seg.Edge.ToNode.Position;
        return GeoMath.AlongTrackDistanceNm(ac.Position, from, new TrueHeading(GeoMath.BearingTo(from, to)));
    }

    internal static int? FindSharedUpcomingNode(TaxiRoute routeA, TaxiRoute routeB) =>
        FindSharedUpcomingNode(UpcomingNodes(routeA, ConvergenceLookaheadFt), routeB);

    /// <summary>
    /// The nodes <paramref name="route"/> reaches within <paramref name="lookaheadFt"/> of its current segment's from-node (the
    /// convergence look-ahead, or infinity for the whole route), each by the node it first enters it from.
    /// </summary>
    private static Dictionary<int, int> UpcomingNodes(TaxiRoute route, double lookaheadFt)
    {
        double lookaheadNm = lookaheadFt / FtPerNm;
        var nodes = new Dictionary<int, int>();
        double cumulative = 0;
        for (int i = route.CurrentSegmentIndex; i < route.Segments.Count; i++)
        {
            TaxiRouteSegment seg = route.Segments[i];
            cumulative += seg.Edge.DistanceNm;
            if (cumulative > lookaheadNm)
            {
                break;
            }
            nodes.TryAdd(seg.ToNodeId, seg.FromNodeId);
        }

        return nodes;
    }

    /// <summary>
    /// The first node <paramref name="routeB"/> reaches within the look-ahead that is also in <paramref name="nodesA"/>
    /// (<see cref="UpcomingNodes"/>) and that the two enter from different nodes; null when there is none.
    /// </summary>
    private static int? FindSharedUpcomingNode(Dictionary<int, int> nodesA, TaxiRoute routeB)
    {
        double lookaheadNm = ConvergenceLookaheadFt / FtPerNm;
        double cumulativeB = 0;
        for (int i = routeB.CurrentSegmentIndex; i < routeB.Segments.Count; i++)
        {
            TaxiRouteSegment seg = routeB.Segments[i];
            cumulativeB += seg.Edge.DistanceNm;
            if (cumulativeB > lookaheadNm)
            {
                break;
            }

            if (nodesA.TryGetValue(seg.ToNodeId, out int fromA) && fromA != seg.FromNodeId)
            {
                return seg.ToNodeId;
            }
        }

        return null;
    }

    /// <summary>
    /// The aircraft in <paramref name="traffic"/> that can meet another on the taxiways, in its order: on the ground, driving a
    /// route (<see cref="FollowingPhase.DrivenRouteOf"/>; not parked, nor a follower waiting on its lead) with a current segment
    /// left, on a ground layout. Built once a step, for <see cref="MeetPointsOf"/> to pair.
    /// </summary>
    public static List<GroundMeetCandidate> MeetCandidates(IReadOnlyList<AircraftState> traffic)
    {
        var candidates = new List<GroundMeetCandidate>();
        foreach (AircraftState ac in traffic)
        {
            if (
                ac.IsOnGround
                && (FollowingPhase.DrivenRouteOf(ac) is { CurrentSegment: { } segment } route)
                && (ac.Ground.Layout?.AirportId is { } airportId)
            )
            {
                candidates.Add(new GroundMeetCandidate(ac, route, segment.Edge.FromNode.Position, airportId));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Where <paramref name="own"/>'s driven route meets the others' in <paramref name="candidates"/>: one row per aircraft whose
    /// route shares a junction with its own within the convergence look-ahead (<see cref="FindSharedUpcomingNode(TaxiRoute, TaxiRoute)"/>),
    /// at that junction, in <paramref name="candidates"/>' order. An aircraft that is not a
    /// candidate (parked, airborne) is no one's partner. Null when there is no row. It predicts where the routes meet, not who
    /// gives way or whether either has to slow.
    /// </summary>
    public static IReadOnlyList<GroundMeetPointDto>? MeetPointsOf(GroundMeetCandidate own, IReadOnlyList<GroundMeetCandidate> candidates)
    {
        Dictionary<int, int>? ownNodes = null;
        List<GroundMeetPointDto>? rows = null;
        foreach (GroundMeetCandidate other in candidates)
        {
            if (!CanMeet(own, other))
            {
                continue;
            }

            ownNodes ??= UpcomingNodes(own.Route, ConvergenceLookaheadFt);
            if (FindSharedUpcomingNode(ownNodes, other.Route) is { } nodeId)
            {
                rows ??= [];
                rows.Add(new GroundMeetPointDto(other.Aircraft.Callsign, nodeId, JunctionPosition(own, other, nodeId)));
            }
        }

        return rows;
    }

    /// <summary>
    /// Whether the pair is worth walking: two different aircraft on the same airport's layout (node ids are per layout) whose route
    /// starts lie within <see cref="MeetPairRangeFt"/>. Each route's look-ahead counts from its current segment's from-node, which a
    /// fresh taxi route can place well ahead of the aircraft, so a junction both reach within it lies within the look-ahead of both
    /// from-nodes, and from-nodes farther apart than twice it cannot share one.
    /// </summary>
    private static bool CanMeet(GroundMeetCandidate own, GroundMeetCandidate other) =>
        (!ReferenceEquals(own.Aircraft, other.Aircraft))
        && (own.AirportId == other.AirportId)
        && (GeoMath.DistanceNm(own.RouteStart, other.RouteStart) * FtPerNm <= MeetPairRangeFt);

    /// <summary>The position of the junction <paramref name="nodeId"/> ahead on <paramref name="own"/>'s route.</summary>
    private static LatLon JunctionPosition(GroundMeetCandidate own, GroundMeetCandidate other, int nodeId)
    {
        int index = own.Route.SegmentIndexAhead(nodeId);
        if (index == int.MaxValue)
        {
            throw new InvalidOperationException(
                $"{own.Aircraft.Callsign}: shared node {nodeId} with {other.Aircraft.Callsign} is not on its route ahead"
            );
        }

        return own.Route.Segments[index].Edge.ToNode.Position;
    }

    /// <summary>The farthest apart (ft) two route starts can lie and still have routes meeting within the look-ahead.</summary>
    private const double MeetPairRangeFt = 2.0 * ConvergenceLookaheadFt;

    /// <summary>
    /// Where <paramref name="held"/> stops giving way to <paramref name="target"/>: how far (ft) it still has to taxi along its
    /// route before its centre comes within the pair's lateral clearance of the target's track through the junction, or its
    /// nose comes within the target's half of it, whichever comes first, with the junction node. The junctions are the nodes
    /// where the routes meet across each other that the target has still to clear (<see cref="UnclearedCrossings"/>, judged as
    /// <see cref="GiveWayJunctionOf"/> judges the GIVEWAY release), however far along either route, and the stop is the one
    /// the held aircraft comes to first along its route; each junction's track is the target's route edges into and out of
    /// that node; the centre's clearance is both half-spans plus
    /// <see cref="GroundOutlineSweep.WingtipBufferFt"/> (<see cref="RequiredLateralClearanceFt"/>, the room
    /// <see cref="ComputeClosingLimit"/> lets the target pass a held aircraft with); the nose — the centre projected half the
    /// held aircraft's length ahead (<see cref="AircraftLength.ResolveFt"/>) — keeps the target's half-span plus the buffer,
    /// so a long type stops farther back than its centre alone needs. Spans are the category spans of
    /// <see cref="AircraftFootprint.ResolveWingspanFt"/> when the FAA database lacks either aircraft's. Zero when the centre or the
    /// nose is already that close.
    ///
    /// <para>
    /// Null with no stop point, <paramref name="noStopReason"/> saying which: the held aircraft has no route; the target has
    /// no route; or the routes share no node the target has still to clear. Null reason with a stop point.
    /// </para>
    /// </summary>
    internal static (int NodeId, double ToStopFt)? GiveWayStop(AircraftState held, AircraftState target, out string? noStopReason)
    {
        if (FollowingPhase.DrivenRouteOf(held) is not { } heldRoute)
        {
            noStopReason = "no route of its own";
            return null;
        }

        if (FollowingPhase.DrivenRouteOf(target) is not { } targetRoute)
        {
            noStopReason = "the traffic has no route";
            return null;
        }

        (int NodeId, double ToStopFt)? first = null;
        foreach (GiveWayJunction junction in UnclearedCrossings(held, target))
        {
            List<DirectionalEdge> track = TrackThroughRouteNode(targetRoute, junction.TrafficNodeIndex);
            if (StopShortOfTrackFt(held, heldRoute, junction.NodeId, track, target, double.PositiveInfinity) is not { } toStopFt)
            {
                throw new InvalidOperationException(
                    $"{held.Callsign}: shared node {junction.NodeId} with {target.Callsign} is not on what is left of its route"
                );
            }

            if ((first is not { } nearest) || (toStopFt < nearest.ToStopFt))
            {
                first = (junction.NodeId, toStopFt);
            }
        }

        noStopReason = (first is null) ? "no node shared with the traffic's route that the traffic has still to clear" : null;
        return first;
    }

    /// <summary>
    /// Where a <c>FOLLOWG</c> follower <paramref name="held"/> stops giving way to its <paramref name="lead"/> short of the
    /// merge, placed as the GIVEWAY overload above places its stop: how far (ft) it still has to taxi along
    /// <paramref name="heldRoute"/>, its route to the merge, before its centre or nose comes inside the pair's clearance of
    /// <paramref name="leadTrack"/>, the lead's path edges into and out of the merge node; with the merge node, where the
    /// route ends. Zero when the centre or the nose is already that close.
    ///
    /// <para>
    /// Null with no stop point, <paramref name="noStopReason"/> saying which: the route has no segment left to the merge; or
    /// the merge lies beyond <see cref="ConvergenceLookaheadFt"/> along it. Null reason with a stop point.
    /// </para>
    /// </summary>
    internal static (int NodeId, double ToStopFt)? GiveWayStop(
        AircraftState held,
        TaxiRoute heldRoute,
        IReadOnlyList<DirectionalEdge> leadTrack,
        AircraftState lead,
        out string? noStopReason
    )
    {
        if (heldRoute.IsComplete)
        {
            noStopReason = "no route left to the merge";
            return null;
        }

        int mergeNodeId = heldRoute.Segments[^1].ToNodeId;
        if (StopShortOfTrackFt(held, heldRoute, mergeNodeId, leadTrack, lead, ConvergenceLookaheadFt) is not { } toStopFt)
        {
            noStopReason = "the merge is beyond the 1,500 ft look-ahead along its route";
            return null;
        }

        noStopReason = null;
        return (mergeNodeId, toStopFt);
    }

    /// <summary>
    /// How far (ft) <paramref name="held"/> taxis along <paramref name="heldRoute"/>, no further than
    /// <paramref name="nodeId"/>, before it comes inside the room it leaves <paramref name="target"/>'s
    /// <paramref name="track"/> (<see cref="GiveWayClearance"/>, sized from both aircraft); null when the walk ends on
    /// <paramref name="lookaheadFt"/> short of the node, or the node is not on the route ahead
    /// (<see cref="DistanceToTrackClearanceFt"/>).
    /// </summary>
    private static double? StopShortOfTrackFt(
        AircraftState held,
        TaxiRoute heldRoute,
        int nodeId,
        IReadOnlyList<DirectionalEdge> track,
        AircraftState target,
        double lookaheadFt
    )
    {
        bool faaSpans = RequiredLateralClearanceFt(held, target) is not null;
        double heldHalfSpanFt = HalfSpanFt(held.AircraftType, faaSpans);
        double targetHalfSpanFt = HalfSpanFt(target.AircraftType, faaSpans);
        var clearance = new GiveWayClearance(
            track,
            heldHalfSpanFt + targetHalfSpanFt + GroundOutlineSweep.WingtipBufferFt,
            targetHalfSpanFt + GroundOutlineSweep.WingtipBufferFt,
            AircraftLength.ResolveFt(held.AircraftType) / 2.0
        );
        return DistanceToTrackClearanceFt(held, heldRoute, nodeId, clearance, lookaheadFt);
    }

    /// <summary>The route's edges into and out of its node <paramref name="nodeIndex"/> (<see cref="RouteNodeId"/>), whichever it has.</summary>
    private static List<DirectionalEdge> TrackThroughRouteNode(TaxiRoute route, int nodeIndex)
    {
        var track = new List<DirectionalEdge>(2);
        if (nodeIndex > 0)
        {
            track.Add(route.Segments[nodeIndex - 1].Edge);
        }

        if (nodeIndex < route.Segments.Count)
        {
            track.Add(route.Segments[nodeIndex].Edge);
        }

        return track;
    }

    /// <summary>
    /// Where a GIVEWAY's two routes meet: the node the traffic's route shares with what is left of the held aircraft's
    /// (<see cref="GiveWayJunctionOf"/>, or the node that decides a head-on pair,
    /// <see cref="GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>), its index on the traffic's route
    /// (<see cref="RouteNodeId"/>), how far (ft) the traffic's tail is past it along its route (negative while short of it), and
    /// how far past it the tail must be to clear the held aircraft (its half-span plus <see cref="GroundOutlineSweep.WingtipBufferFt"/>).
    /// </summary>
    internal readonly record struct GiveWayJunction(int NodeId, int TrafficNodeIndex, double TailPastFt, double RequiredPastFt)
    {
        /// <summary>Whether the traffic's tail has cleared the node: the give-way is met.</summary>
        internal bool TrafficPast => TailPastFt >= RequiredPastFt;
    }

    /// <summary>
    /// What a GIVEWAY's routes decide (<see cref="GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>): whether it is
    /// met, and the node that decides it.
    /// </summary>
    internal readonly record struct GiveWayRouteVerdict(bool Clear, GiveWayJunction Junction);

    /// <summary>
    /// The one judgement of where <paramref name="held"/>, giving way to <paramref name="traffic"/>, waits for it: the node both
    /// driven routes pass that the traffic meets across the held aircraft's path (<see cref="CrossesHeldRoute"/>), over the
    /// whole of both routes rather than the convergence look-ahead. Traffic ahead on the held aircraft's taxiway (which
    /// in-trail spacing handles) or head-on along it (which the head-on half of
    /// <see cref="GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/> decides) meets it at no such node.
    ///
    /// <para>
    /// The node returned is the first one the traffic has still to clear: the nearest it has passed, when its tail has not yet
    /// made the clearance there, else the first ahead on its route. With none left to clear, the nearest it has cleared
    /// (<see cref="GiveWayJunction.TrafficPast"/>, the give-way met). Null when either aircraft drives no route
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>: parked, pushing, a follower waiting on its lead) or the routes share no
    /// such node.
    /// </para>
    /// </summary>
    internal static GiveWayJunction? GiveWayJunctionOf(AircraftState held, AircraftState traffic) =>
        (GiveWayRoutes.Of(held, traffic) is { } routes) ? FirstJunction(routes) : null;

    /// <summary>
    /// <see cref="GiveWayJunctionOf(AircraftState, AircraftState)"/> with <paramref name="heldRoute"/> as the held aircraft's route, driven
    /// or not: the route a deferred TAXI would build. The route is read for its nodes left; the held aircraft's position decides only
    /// whether it still occupies the route's start node and whether it is abeam the corner of an arc it is driving
    /// (<see cref="HeldRouteNodes"/>).
    /// </summary>
    internal static GiveWayJunction? GiveWayJunctionOf(AircraftState held, AircraftState traffic, TaxiRoute heldRoute) =>
        (GiveWayRoutes.Of(held, traffic, heldRoute) is { } routes) ? FirstJunction(routes) : null;

    /// <summary>
    /// What a GIVEWAY's routes decide, final either way: false while the traffic has still to clear a node where it meets the held
    /// route across it (<see cref="GiveWayJunctionOf(AircraftState, AircraftState, TaxiRoute)"/>); where the traffic's route runs
    /// head-on along the held route anywhere, ahead of it or behind, whether its tail has cleared the node that decides the head-on
    /// (<see cref="GiveWayRoutes.HeadOnJunction"/>): the from-node of the edge the held aircraft is on, where the traffic comes down
    /// that edge toward it, else the first node along the held route, its start node included while the held aircraft occupies
    /// it, that the traffic's route shares; else true at a cleared crossing. Null when the routes decide nothing, which
    /// leaves the pass geometry of <see cref="FlightPhysics.IsGiveWayMet"/>.
    /// A shared node the traffic has cleared farther along the held route releases nothing while it is short of that first one.
    /// </summary>
    internal static GiveWayRouteVerdict? GiveWayRouteVerdictOf(AircraftState held, AircraftState traffic, TaxiRoute heldRoute)
    {
        if (GiveWayRoutes.Of(held, traffic, heldRoute) is not { } routes)
        {
            return null;
        }

        GiveWayJunction? crossing = FirstJunction(routes);
        if (crossing is { TrafficPast: false } uncleared)
        {
            return new GiveWayRouteVerdict(false, uncleared);
        }

        if (routes.HeadOnJunction() is { } headOn)
        {
            return new GiveWayRouteVerdict(headOn.TrafficPast, headOn);
        }

        return (crossing is { } cleared) ? new GiveWayRouteVerdict(true, cleared) : null;
    }

    /// <summary>
    /// <see cref="GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/> on the route <paramref name="held"/> is driving
    /// (<see cref="FollowingPhase.DrivenRouteOf"/>); null when it drives none.
    /// </summary>
    internal static GiveWayRouteVerdict? GiveWayRouteVerdictOf(AircraftState held, AircraftState traffic) =>
        (FollowingPhase.DrivenRouteOf(held) is { } heldRoute) ? GiveWayRouteVerdictOf(held, traffic, heldRoute) : null;

    /// <summary>
    /// The nodes of what is left of <paramref name="heldRoute"/>, driven by <paramref name="held"/>, each by the node it enters it
    /// from (<see cref="HeldPath.Nodes"/>, in the order of <see cref="HeldRouteOrder"/>): the first wins where a node comes twice.
    /// </summary>
    internal static Dictionary<int, int> HeldRouteNodes(AircraftState held, TaxiRoute heldRoute) => HeldPath.Of(held, heldRoute).Nodes;

    /// <summary>The corner node <paramref name="segment"/>'s fillet arc cuts; null for a straight edge or an arc without one.</summary>
    private static GroundNode? CutCorner(TaxiRouteSegment segment) => (segment.Edge.Edge is GroundArc arc) ? arc.Corner()?.Node : null;

    /// <summary>The node a route's first segment is entered from: none.</summary>
    private const int NoNode = int.MinValue;

    /// <summary>
    /// The index of the segment whose from-node <paramref name="held"/> still occupies on <paramref name="route"/>: its first, while
    /// the route has not begun and the aircraft's tail is not yet past that node (its centre less than half its length past it
    /// along the segment, <see cref="AircraftLength.ResolveFt"/>); null otherwise, the node then behind it.
    /// </summary>
    private static int? StartSegmentIndex(AircraftState held, TaxiRoute route)
    {
        if ((route.CurrentSegmentIndex != 0) || (route.Segments.Count == 0))
        {
            return null;
        }

        double centrePastFt = AlongEdgeNm(held, route.Segments[0]) * FtPerNm;
        return (centrePastFt < AircraftLength.ResolveFt(held.AircraftType) / 2.0) ? 0 : null;
    }

    /// <summary>
    /// Whether <paramref name="held"/>, on <paramref name="segment"/>, is abeam <paramref name="corner"/>, the corner node its fillet
    /// arc cuts, or past it: its centre at or past the corner along the arc's chord.
    /// </summary>
    private static bool IsAbeamCorner(AircraftState held, TaxiRouteSegment segment, GroundNode corner)
    {
        LatLon from = segment.Edge.FromNode.Position;
        LatLon to = segment.Edge.ToNode.Position;
        return GeoMath.AlongTrackDistanceNm(held.Position, corner.Position, new TrueHeading(GeoMath.BearingTo(from, to))) >= 0;
    }

    /// <summary>
    /// The corner node cut by the fillet arc <paramref name="held"/> is driving on <paramref name="route"/>, once the aircraft is
    /// abeam it or past (<see cref="IsAbeamCorner"/>); null short of it, on a segment that cuts no corner, or with no segment left.
    /// </summary>
    private static int? AbeamCornerId(AircraftState held, TaxiRoute route)
    {
        int current = Math.Max(route.CurrentSegmentIndex, 0);
        if (current >= route.Segments.Count)
        {
            return null;
        }

        TaxiRouteSegment segment = route.Segments[current];
        return ((CutCorner(segment) is { } corner) && IsAbeamCorner(held, segment, corner)) ? corner.Id : null;
    }

    /// <summary>
    /// The nodes of what is left of <paramref name="heldRoute"/>, in the order the held aircraft reaches them, each with the node it
    /// enters it from: the start node while the aircraft still occupies it (<paramref name="startIndex"/>,
    /// <see cref="StartSegmentIndex"/>, entered from <see cref="NoNode"/>), then every node its segments run to, each fillet arc
    /// preceded by the corner node the arc cuts (<see cref="GroundArc.Corner"/>: the intersection of the two taxiways it joins, which
    /// traffic through that intersection passes in front of the held aircraft), entered from the arc's from-node; the arc it is
    /// driving keeps its corner only until the aircraft is abeam it (<paramref name="droppedCornerId"/>, <see cref="AbeamCornerId"/>).
    /// </summary>
    private static IEnumerable<(int NodeId, int EnteredFrom)> HeldRouteOrder(TaxiRoute heldRoute, int? startIndex, int? droppedCornerId)
    {
        if (startIndex is { } start)
        {
            yield return (heldRoute.Segments[start].FromNodeId, NoNode);
        }

        int current = Math.Max(heldRoute.CurrentSegmentIndex, 0);
        for (int i = current; i < heldRoute.Segments.Count; i++)
        {
            TaxiRouteSegment segment = heldRoute.Segments[i];
            if ((CutCorner(segment) is { } corner) && ((i != current) || (corner.Id != droppedCornerId)))
            {
                yield return (corner.Id, segment.FromNodeId);
            }

            yield return (segment.ToNodeId, segment.FromNodeId);
        }
    }

    private static GiveWayJunction? FirstJunction(GiveWayRoutes routes)
    {
        GiveWayJunction? cleared = null;
        for (int k = routes.Current; k >= 0; k--)
        {
            if (routes.JunctionAt(k) is { } junction)
            {
                if (!junction.TrafficPast)
                {
                    return junction;
                }

                cleared = junction;
                break;
            }
        }

        for (int k = routes.Current + 1; k <= routes.TrafficRoute.Segments.Count; k++)
        {
            if (routes.JunctionAt(k) is { } junction)
            {
                return junction;
            }
        }

        return cleared;
    }

    /// <summary>
    /// Every node where <paramref name="traffic"/>'s route meets <paramref name="held"/>'s across it that the traffic has still to
    /// clear, in its route's order from behind it: those it has passed whose clearance its tail has not yet made, back to the
    /// nearest it has cleared, then every one ahead. Empty when <see cref="GiveWayJunctionOf"/> finds none to clear.
    /// </summary>
    private static List<GiveWayJunction> UnclearedCrossings(AircraftState held, AircraftState traffic)
    {
        var uncleared = new List<GiveWayJunction>();
        if (GiveWayRoutes.Of(held, traffic) is not { } routes)
        {
            return uncleared;
        }

        for (int k = routes.Current; k >= 0; k--)
        {
            if (routes.JunctionAt(k) is { } junction)
            {
                if (junction.TrafficPast)
                {
                    break;
                }

                uncleared.Insert(0, junction);
            }
        }

        for (int k = routes.Current + 1; k <= routes.TrafficRoute.Segments.Count; k++)
        {
            if (routes.JunctionAt(k) is { } junction)
            {
                uncleared.Add(junction);
            }
        }

        return uncleared;
    }

    /// <summary>
    /// The two driven routes of a GIVEWAY as <see cref="GiveWayJunctionOf"/> judges them: the held route's nodes left, each by
    /// the node it enters it from (<see cref="HeldPath"/>, walked once per judgement), the traffic's route and its current
    /// segment, and how far past a node the traffic's tail must be to clear the held aircraft.
    /// </summary>
    private sealed class GiveWayRoutes(AircraftState held, AircraftState traffic, TaxiRoute heldRoute, TaxiRoute trafficRoute, double requiredPastFt)
    {
        private readonly HeldPath _held = HeldPath.Of(held, heldRoute);
        private readonly double _halfLengthFt = AircraftLength.ResolveFt(traffic.AircraftType) / 2.0;

        /// <summary>The traffic's driven route.</summary>
        internal TaxiRoute TrafficRoute { get; } = trafficRoute;

        /// <summary>The traffic's current segment, clamped to its route: node <c>Current</c> is the last it passed.</summary>
        internal int Current { get; } = Math.Clamp(trafficRoute.CurrentSegmentIndex, 0, trafficRoute.Segments.Count);

        /// <summary>
        /// The junction that decides a head-on, where the traffic's whole route, passed segments included, runs head-on along the
        /// held route; else null. Where it runs the held aircraft's current segment in reverse, down the edge the aircraft is on
        /// toward it, the junction at that segment's from-node, whether or not the aircraft still occupies it
        /// (<see cref="DownTheHeldEdge"/>); elsewhere (<see cref="RunsHeadOnAlongHeldRoute"/>), the junction at the first node
        /// along the held route (<see cref="HeldPath.Order"/>) that the traffic's route shares.
        /// </summary>
        internal GiveWayJunction? HeadOnJunction()
        {
            if (DownTheHeldEdge() is { } fromNodeIndex)
            {
                return JunctionOf(fromNodeIndex);
            }

            if (!RunsHeadOnAlongHeldRoute(_held, TrafficRoute))
            {
                return null;
            }

            foreach ((int nodeId, _) in _held.Order)
            {
                for (int k = 0; k <= TrafficRoute.Segments.Count; k++)
                {
                    if (RouteNodeId(TrafficRoute, k) == nodeId)
                    {
                        return JunctionOf(k);
                    }
                }
            }

            return null;
        }

        /// <summary>The pair's routes; null when either aircraft drives no route, or the traffic's has no segment.</summary>
        internal static GiveWayRoutes? Of(AircraftState held, AircraftState traffic) =>
            (FollowingPhase.DrivenRouteOf(held) is { } heldRoute) ? Of(held, traffic, heldRoute) : null;

        /// <summary>
        /// The pair's routes with <paramref name="heldRoute"/> as the held aircraft's; null when the traffic drives no route with a
        /// segment.
        /// </summary>
        internal static GiveWayRoutes? Of(AircraftState held, AircraftState traffic, TaxiRoute heldRoute)
        {
            if (FollowingPhase.DrivenRouteOf(traffic) is not { Segments.Count: > 0 } route)
            {
                return null;
            }

            bool faaSpans = RequiredLateralClearanceFt(held, traffic) is not null;
            double requiredPastFt = HalfSpanFt(held.AircraftType, faaSpans) + GroundOutlineSweep.WingtipBufferFt;
            return new GiveWayRoutes(held, traffic, heldRoute, route, requiredPastFt);
        }

        /// <summary>
        /// The junction at the traffic route's node <paramref name="nodeIndex"/>; null when the routes do not meet across each other
        /// there.
        /// </summary>
        internal GiveWayJunction? JunctionAt(int nodeIndex) => CrossesHeldRoute(_held, TrafficRoute, nodeIndex) ? JunctionOf(nodeIndex) : null;

        /// <summary>
        /// The index on the traffic's route of the from-node of the held aircraft's current segment, where the traffic's route,
        /// passed segments included, first runs that segment in reverse: down the edge the held aircraft is on, toward it. Null
        /// where it never does, or the held route has no segment left.
        /// </summary>
        private int? DownTheHeldEdge()
        {
            int current = Math.Max(_held.Route.CurrentSegmentIndex, 0);
            if (current >= _held.Route.Segments.Count)
            {
                return null;
            }

            TaxiRouteSegment heldEdge = _held.Route.Segments[current];
            for (int k = 0; k < TrafficRoute.Segments.Count; k++)
            {
                TaxiRouteSegment segment = TrafficRoute.Segments[k];
                if ((segment.FromNodeId == heldEdge.ToNodeId) && (segment.ToNodeId == heldEdge.FromNodeId))
                {
                    return k + 1;
                }
            }

            return null;
        }

        private GiveWayJunction JunctionOf(int nodeIndex) =>
            new(
                RouteNodeId(TrafficRoute, nodeIndex),
                nodeIndex,
                CentrePastRouteNodeFt(traffic, TrafficRoute, nodeIndex) - _halfLengthFt,
                requiredPastFt
            );
    }

    /// <summary>
    /// The held side of a GIVEWAY: the route the aircraft drives or would drive; the segment whose from-node it still occupies
    /// (<see cref="StartSegmentIndex"/>), judged once from where it stands; and the route's nodes left, in the order it reaches
    /// them (<see cref="HeldRouteOrder"/>, without the corner it is abeam on the arc it is driving, <see cref="AbeamCornerId"/>)
    /// and by node, the first entry winning where a node comes twice, each with the node it enters it from.
    /// </summary>
    private sealed record HeldPath(TaxiRoute Route, int? StartIndex, List<(int NodeId, int EnteredFrom)> Order, Dictionary<int, int> Nodes)
    {
        /// <summary>The held side of <paramref name="aircraft"/> on <paramref name="route"/>.</summary>
        internal static HeldPath Of(AircraftState aircraft, TaxiRoute route)
        {
            int? startIndex = StartSegmentIndex(aircraft, route);
            List<(int NodeId, int EnteredFrom)> order = [.. HeldRouteOrder(route, startIndex, AbeamCornerId(aircraft, route))];
            var nodes = new Dictionary<int, int>();
            foreach ((int nodeId, int enteredFrom) in order)
            {
                nodes.TryAdd(nodeId, enteredFrom);
            }

            return new HeldPath(route, startIndex, order, nodes);
        }
    }

    /// <summary>
    /// Whether the traffic, on <paramref name="route"/>, meets the held route across it at its node <paramref name="nodeIndex"/>:
    /// the node is one of the held route's nodes left (<see cref="HeldPath.Nodes"/>: its start node while the held aircraft occupies
    /// it, a cut corner it is not yet abeam, every node ahead) and the traffic's other node there — the one it enters from, or, at
    /// the route's first node, which it starts on, the one it leaves for — is neither the node the held aircraft enters it from nor
    /// the one the held route leaves it for.
    ///
    /// <para>
    /// A rejoin is no crossing (<see cref="RejoinsHeldRouteInTrail"/>): where the traffic, in trail on the held route, takes a
    /// different way between two of its nodes (a square corner against the held route's fillet) and comes back onto it at the
    /// node leaving it the way the held route does, the two are still in trail there.
    /// </para>
    /// </summary>
    private static bool CrossesHeldRoute(HeldPath held, TaxiRoute route, int nodeIndex)
    {
        int nodeId = RouteNodeId(route, nodeIndex);
        if (!held.Nodes.TryGetValue(nodeId, out int heldFrom))
        {
            return false;
        }

        int trafficOther = (nodeIndex == 0) ? route.Segments[0].ToNodeId : route.Segments[nodeIndex - 1].FromNodeId;
        if ((trafficOther == heldFrom) || (trafficOther == HeldNextNode(held, nodeId)))
        {
            return false;
        }

        return !RejoinsHeldRouteInTrail(held, route, nodeIndex);
    }

    /// <summary>
    /// Whether the traffic, on <paramref name="route"/>, comes back onto the held route at its node <paramref name="nodeIndex"/>
    /// in trail: it leaves the node for the one the held route leaves it for, and the last node before it that it shares with
    /// the held route (<see cref="HeldPath.Nodes"/>) is one the held route reaches first (an earlier <see cref="HeldIndexOf"/>)
    /// and that the traffic enters from the node the held route enters it from. A route that starts there has no such entry.
    /// </summary>
    private static bool RejoinsHeldRouteInTrail(HeldPath held, TaxiRoute route, int nodeIndex)
    {
        int nodeId = RouteNodeId(route, nodeIndex);
        bool leavesTheHeldWay = (nodeIndex < route.Segments.Count) && (route.Segments[nodeIndex].ToNodeId == HeldNextNode(held, nodeId));
        if (!leavesTheHeldWay)
        {
            return false;
        }

        for (int k = nodeIndex - 1; k >= 0; k--)
        {
            int previousId = RouteNodeId(route, k);
            if (held.Nodes.TryGetValue(previousId, out int heldFrom))
            {
                bool heldReachesItFirst = HeldIndexOf(held, previousId) < HeldIndexOf(held, nodeId);
                bool entersItTheHeldWay = (k > 0) && (route.Segments[k - 1].FromNodeId == heldFrom);
                return heldReachesItFirst && entersItTheHeldWay;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="route"/>, passed segments included, runs head-on along the held route toward the held aircraft
    /// anywhere: it enters a node of the held route (<see cref="HeldPath.Nodes"/>) from the node the held route leaves it for, or
    /// leaves such a node for the one the held aircraft enters it from.
    /// </summary>
    private static bool RunsHeadOnAlongHeldRoute(HeldPath held, TaxiRoute route)
    {
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            bool entersFromHeldNext = held.Nodes.ContainsKey(segment.ToNodeId) && (HeldNextNode(held, segment.ToNodeId) == segment.FromNodeId);
            bool leavesTowardHeldPrevious = held.Nodes.TryGetValue(segment.FromNodeId, out int heldFrom) && (heldFrom == segment.ToNodeId);
            if (entersFromHeldNext || leavesTowardHeldPrevious)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The node the held route goes to after <paramref name="nodeId"/>, one of its nodes left; null where it ends there.</summary>
    private static int? HeldNextNode(HeldPath held, int nodeId)
    {
        int heldIndex = HeldIndexOf(held, nodeId);
        int count = held.Route.Segments.Count;
        return ((heldIndex != int.MaxValue) && (heldIndex < count - 1)) ? held.Route.Segments[heldIndex + 1].ToNodeId : null;
    }

    /// <summary>
    /// Where <paramref name="nodeId"/> falls along the held route: <see cref="int.MaxValue"/> unless it is one of the route's nodes
    /// left (<see cref="HeldPath.Nodes"/>); the index of the first segment ahead that ends there
    /// (<see cref="TaxiRoute.SegmentIndexAhead"/>); else, for the start node the aircraft occupies or an arc's cut corner, the index
    /// of the segment before the one leaving it.
    /// </summary>
    private static int HeldIndexOf(HeldPath held, int nodeId)
    {
        TaxiRoute heldRoute = held.Route;
        if (!held.Nodes.ContainsKey(nodeId))
        {
            return int.MaxValue;
        }

        int heldIndex = heldRoute.SegmentIndexAhead(nodeId);
        if (heldIndex != int.MaxValue)
        {
            return heldIndex;
        }

        if ((held.StartIndex is { } start) && (heldRoute.Segments[start].FromNodeId == nodeId))
        {
            return start - 1;
        }

        for (int i = Math.Max(heldRoute.CurrentSegmentIndex, 0); i < heldRoute.Segments.Count; i++)
        {
            if (CutCorner(heldRoute.Segments[i])?.Id == nodeId)
            {
                return i - 1;
            }
        }

        return int.MaxValue;
    }

    /// <summary>The route's node <paramref name="nodeIndex"/>: 0 the first segment's from-node, k the k-th segment's to-node.</summary>
    private static int RouteNodeId(TaxiRoute route, int nodeIndex) =>
        (nodeIndex == 0) ? route.Segments[0].FromNodeId : route.Segments[nodeIndex - 1].ToNodeId;

    /// <summary>
    /// How far (ft) <paramref name="aircraft"/>'s centre is past its route's node <paramref name="nodeIndex"/>
    /// (<see cref="RouteNodeId"/>), negative while short of it. A node at or behind the node it last passed (its current
    /// segment's from-node, or the route's last node once the route is complete): the signed along-track distance from that
    /// node along the segment's chord (<see cref="AlongEdgeNm"/>, negative while the aircraft is still short of it), plus the
    /// edges from this node to that one. A node ahead: straight from the aircraft to its current segment's end node, plus the
    /// edges from there to this one.
    /// </summary>
    private static double CentrePastRouteNodeFt(AircraftState aircraft, TaxiRoute route, int nodeIndex)
    {
        int count = route.Segments.Count;
        int current = Math.Clamp(route.CurrentSegmentIndex, 0, count);
        if (nodeIndex > current)
        {
            double toNodeFt = GeoMath.DistanceNm(aircraft.Position, route.Segments[current].Edge.ToNode.Position) * FtPerNm;
            for (int i = current + 1; i < nodeIndex; i++)
            {
                toNodeFt += route.Segments[i].Edge.DistanceNm * FtPerNm;
            }

            return -toNodeFt;
        }

        double pastFt =
            (current < count) ? AlongEdgeNm(aircraft, route.Segments[current]) * FtPerNm : PastRouteEndFt(aircraft, route.Segments[count - 1]);
        for (int i = nodeIndex; i < current; i++)
        {
            pastFt += route.Segments[i].Edge.DistanceNm * FtPerNm;
        }

        return pastFt;
    }

    /// <summary>
    /// How far (ft) <paramref name="aircraft"/> is past <paramref name="last"/>'s end node along its chord, negative while short of it.
    /// </summary>
    private static double PastRouteEndFt(AircraftState aircraft, TaxiRouteSegment last)
    {
        LatLon from = last.Edge.FromNode.Position;
        LatLon to = last.Edge.ToNode.Position;
        return GeoMath.AlongTrackDistanceNm(aircraft.Position, to, new TrueHeading(GeoMath.BearingTo(from, to))) * FtPerNm;
    }

    /// <summary>
    /// The closest <paramref name="point"/> comes to any of <paramref name="track"/>'s edges, feet, following the pavement
    /// (<see cref="EdgeClearanceFt"/>).
    /// </summary>
    internal static double TrackClearanceFt(IReadOnlyList<DirectionalEdge> track, LatLon point) => track.Min(edge => EdgeClearanceFt(edge, point));

    /// <summary>
    /// The room a held aircraft leaves the target's <see cref="Track"/> through the junction: its centre at least
    /// <see cref="CentreRequiredFt"/> off it (both half-spans plus the wingtip buffer), and its nose — the centre projected
    /// <see cref="HalfLengthFt"/> ahead, as <see cref="FollowingPhase"/> projects a nose — at least
    /// <see cref="NoseRequiredFt"/> off it (the target's half-span plus the buffer).
    /// </summary>
    private readonly record struct GiveWayClearance(
        IReadOnlyList<DirectionalEdge> Track,
        double CentreRequiredFt,
        double NoseRequiredFt,
        double HalfLengthFt
    )
    {
        /// <summary>The farthest (ft) a centre can lie from the track with the centre or the nose inside the room.</summary>
        internal double ReachFt => Math.Max(CentreRequiredFt, NoseRequiredFt + HalfLengthFt);

        /// <summary>Whether an aircraft centred at <paramref name="centre"/>, heading <paramref name="headingDeg"/>, is inside the room.</summary>
        internal bool IsInside(LatLon centre, double headingDeg) =>
            (TrackClearanceFt(Track, centre) <= CentreRequiredFt)
            || (TrackClearanceFt(Track, GeoMath.ProjectPoint(centre, new TrueHeading(headingDeg), HalfLengthFt / FtPerNm)) <= NoseRequiredFt);
    }

    /// <summary>
    /// Half the wingspan (ft) of <paramref name="aircraftType"/>: the FAA database's when it carries both aircraft's spans
    /// (<paramref name="faaSpans"/>, as <see cref="RequiredLateralClearanceFt"/> requires), the category span of
    /// <see cref="AircraftFootprint.ResolveWingspanFt"/> otherwise.
    /// </summary>
    private static double HalfSpanFt(string aircraftType, bool faaSpans) =>
        (faaSpans ? FaaAircraftDatabase.Get(aircraftType)!.WingspanFt!.Value : AircraftFootprint.ResolveWingspanFt(aircraftType)) / 2;

    /// <summary>
    /// How far (ft) <paramref name="aircraft"/>'s centre taxis along <paramref name="route"/> before its centre or its nose
    /// first comes inside <paramref name="clearance"/>: the current segment from the aircraft straight to its end node, then
    /// each later edge along its pavement, searched no further than
    /// <paramref name="nodeId"/>, where the track itself starts (for a corner a fillet arc cuts, the end of that arc; for the
    /// route's start node, the node itself, <see cref="ToStartNodeClearanceFt"/>), nor beyond <paramref name="lookaheadFt"/> (the convergence
    /// look-ahead for a FOLLOWG merge, infinity for a GIVEWAY). The nose points along the aircraft's heading where it stands
    /// and along each piece of the route ahead. Zero when the aircraft is already inside; null when the walk ends on the
    /// look-ahead, or the route's end, short of the node.
    /// </summary>
    private static double? DistanceToTrackClearanceFt(
        AircraftState aircraft,
        TaxiRoute route,
        int nodeId,
        GiveWayClearance clearance,
        double lookaheadFt
    )
    {
        LatLon previous = aircraft.Position;
        if (clearance.IsInside(previous, aircraft.TrueHeading.Degrees))
        {
            return 0.0;
        }

        int start = Math.Max(route.CurrentSegmentIndex, 0);
        if ((start == 0) && (route.Segments.Count > 0) && (route.Segments[0].FromNodeId == nodeId))
        {
            return ToStartNodeClearanceFt(aircraft, route.Segments[0], clearance);
        }

        double walkedFt = 0;
        for (int i = start; (i < route.Segments.Count) && (walkedFt <= lookaheadFt); i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            foreach (LatLon next in i == start ? [edge.ToNode.Position] : PavementPoints(edge))
            {
                double pieceFt = GeoMath.DistanceNm(previous, next) * FtPerNm;
                if (CanComeInside(previous, pieceFt, clearance) && (FirstInsideClearanceFt(previous, next, pieceFt, clearance) is { } alongFt))
                {
                    return walkedFt + alongFt;
                }

                walkedFt += pieceFt;
                previous = next;
            }

            if ((route.Segments[i].ToNodeId == nodeId) || (CutCorner(route.Segments[i])?.Id == nodeId))
            {
                return walkedFt;
            }
        }

        return null;
    }

    /// <summary>
    /// The walk of <see cref="DistanceToTrackClearanceFt"/> to its route's start node, the from-node of <paramref name="first"/>:
    /// zero once the aircraft's centre is at or past it, else how far it taxis straight to it before coming inside
    /// <paramref name="clearance"/>, or the whole way to it.
    /// </summary>
    private static double ToStartNodeClearanceFt(AircraftState aircraft, TaxiRouteSegment first, GiveWayClearance clearance)
    {
        double toNodeFt = -AlongEdgeNm(aircraft, first) * FtPerNm;
        if (toNodeFt <= 0)
        {
            return 0.0;
        }

        LatLon node = first.Edge.FromNode.Position;
        double pieceFt = GeoMath.DistanceNm(aircraft.Position, node) * FtPerNm;
        return FirstInsideClearanceFt(aircraft.Position, node, pieceFt, clearance) ?? pieceFt;
    }

    /// <summary>
    /// Whether an aircraft on a straight piece of <paramref name="pieceFt"/> starting at <paramref name="from"/> can come inside
    /// <paramref name="clearance"/> anywhere along it: false when the start lies farther from the track than the piece's length
    /// plus <see cref="GiveWayClearance.ReachFt"/>, since no point of the piece, nor a nose half a length ahead of it, is then
    /// close enough. Lets the walk skip the far pieces of a long route without stepping them.
    /// </summary>
    private static bool CanComeInside(LatLon from, double pieceFt, GiveWayClearance clearance) =>
        TrackClearanceFt(clearance.Track, from) <= pieceFt + clearance.ReachFt;

    /// <summary>
    /// How far (ft) along the straight piece <paramref name="from"/> → <paramref name="to"/> an aircraft centred on it, nose
    /// along it, first comes inside <paramref name="clearance"/>: stepped every <see cref="GiveWayStopStepFt"/>, then the
    /// crossing step halved down to a tenth of a foot. Null when the whole piece stays clear.
    /// </summary>
    private static double? FirstInsideClearanceFt(LatLon from, LatLon to, double pieceFt, GiveWayClearance clearance)
    {
        double headingDeg = GeoMath.BearingTo(from, to);
        int steps = Math.Max(1, (int)Math.Ceiling(pieceFt / GiveWayStopStepFt));
        for (int k = 1; k <= steps; k++)
        {
            double hi = (double)k / steps;
            if (!clearance.IsInside(LatLon.Lerp(from, to, hi), headingDeg))
            {
                continue;
            }

            double lo = (double)(k - 1) / steps;
            while ((hi - lo) * pieceFt > GiveWayStopResolutionFt)
            {
                double mid = (lo + hi) / 2;
                if (!clearance.IsInside(LatLon.Lerp(from, to, mid), headingDeg))
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            return lo * pieceFt;
        }

        return null;
    }

    /// <summary>
    /// An edge's pavement as points in the direction it is driven, its start node left out: a fillet arc sampled off its
    /// Bézier, a straight edge through its <see cref="GroundEdge.IntermediatePoints"/>.
    /// </summary>
    private static IEnumerable<LatLon> PavementPoints(DirectionalEdge edge)
    {
        if (edge.Edge is GroundArc arc)
        {
            CubicBezier curve = arc.ToBezier();
            bool forward = arc.Nodes[0].Id == edge.FromNodeId;
            return Enumerable
                .Range(1, ArcClearanceSamples)
                .Select(i => (double)i / ArcClearanceSamples)
                .Select(t => curve.Evaluate(forward ? t : 1.0 - t))
                .Select(p => new LatLon(p.Lat, p.Lon));
        }

        return edge.Edge is GroundEdge straight ? EdgeGeometry.PointsFrom(straight, edge.FromNode).Skip(1) : [edge.ToNode.Position];
    }

    internal static bool ShareUpcomingNode(AircraftState subject, AircraftState reference)
    {
        TaxiRoute? routeA = FollowingPhase.DrivenRouteOf(subject);
        TaxiRoute? routeB = FollowingPhase.DrivenRouteOf(reference);
        if (routeA is null || routeB is null)
        {
            return false;
        }

        return FindSharedUpcomingNode(routeA, routeB) is not null;
    }

    /// <summary>
    /// True when <paramref name="mover"/> could pass <paramref name="obstacle"/> with at least
    /// half-wingspans plus <see cref="GroundOutlineSweep.WingtipBufferFt"/> of lateral room, given the mover's
    /// current heading. Mirrors the wingspan-bypass geometry in <see cref="ComputeClosingLimit"/>
    /// (an obstacle abeam or behind the heading is never blocking). Used by
    /// <see cref="FlightPhysics.UpdateGiveWayResume"/>'s stalemate-bypass fallback.
    /// </summary>
    internal static bool HasWingspanLateralClearance(AircraftState mover, AircraftState obstacle) =>
        HasWingspanLateralClearance(mover, mover.TrueHeading.Degrees, obstacle);

    /// <summary>
    /// True when <paramref name="mover"/> could pass <paramref name="obstacle"/> with at least
    /// half-wingspans plus <see cref="GroundOutlineSweep.WingtipBufferFt"/> of lateral room while travelling along
    /// <paramref name="moverDirectionDeg"/> (an obstacle abeam or behind that direction is never
    /// blocking). The direction is explicit because a pusher moves tail-first: its motion runs along
    /// <c>Ground.PushbackTrueHeading</c>, the reciprocal of the nose heading.
    ///
    /// <para>The obstacle contributes half its wingspan whatever its orientation: a neighbour sitting
    /// perpendicular to the mover's track actually presents half its length instead (a B738's 64.8 ft
    /// half-length against the 58.8 ft half-span used here), a 6–15 ft understatement for common types
    /// that the 25 ft <see cref="GroundOutlineSweep.WingtipBufferFt"/> absorbs.</para>
    /// </summary>
    internal static bool HasWingspanLateralClearance(AircraftState mover, double moverDirectionDeg, AircraftState obstacle)
    {
        double bearing = GeoMath.BearingTo(mover.Position, obstacle.Position);
        double angleDiff = HeadingDifference(moverDirectionDeg, bearing);
        if (angleDiff >= 90)
        {
            return true;
        }

        if (RequiredLateralClearanceFt(mover, obstacle) is not { } requiredLateralFt)
        {
            return false;
        }

        double distFt = GeoMath.DistanceNm(mover.Position, obstacle.Position) * FtPerNm;
        double lateralFt = distFt * Math.Sin(angleDiff * Math.PI / 180.0);
        return lateralFt > requiredLateralFt;
    }

    /// <summary>
    /// True when the two aircraft are travelling on near-parallel tracks — within
    /// <see cref="ParallelTrackToleranceDeg"/> of parallel or of anti-parallel — that are far enough apart for
    /// them to pass: each aircraft's lateral offset from the other's track exceeds the pair's
    /// <see cref="RequiredLateralClearanceFt"/>. Traffic on the taxiway alongside is passing, not closing,
    /// however small the straight-line distance between the two gets, so neither the closing distance rule in
    /// <see cref="ComputeClosingLimit"/> nor the head-on rule in <see cref="ResolveHeadOn"/> applies to it.
    ///
    /// <para>Both offsets are measured because the tolerance lets the two tracks differ, so the offset of B from
    /// A's track and the offset of A from B's are not the same number. A crossing pair — more than the tolerance
    /// off parallel — is never covered here and keeps the distance rule.</para>
    ///
    /// <para>The offsets are measured twice: where the two are now, and where they will be at the end of the
    /// look-ahead, both against the same track line — the bearing the aircraft is projected along, chosen by
    /// <see cref="ProjectionBearingDeg"/>: its current taxi-route segment where that segment runs within
    /// <see cref="ParallelTrackToleranceDeg"/> of its travel direction (<paramref name="dirA"/>/<paramref name="dirB"/>, so
    /// a push projects backwards along the way its tail is going), the travel direction itself otherwise. The route
    /// segment is preferred because it is the line the aircraft will actually drive: a nose wandered a few degrees
    /// inside its lane would project off the lane and spend the pair's margin on the wander. Each aircraft runs its
    /// bearing for its own speed times the longer of the pair's stopping times (<see cref="StopTimeSeconds"/>), capped at
    /// <see cref="ParallelTrackLookAheadCapSeconds"/>: the moment by which a bypass granted now would have to be paid
    /// for out of the stopping margin. Both offsets are signed and have to keep to the same side of the other's track
    /// line as well as clear their requirements, so a pair that crosses a track line anywhere inside the look-ahead
    /// loses the bypass — at that crossing the offset is zero, whatever either end of the projection measures — and the
    /// distance rule takes over while there is still room to brake. Exactly parallel or anti-parallel tracks keep both
    /// their side and their offset under the projection, so the neighbouring-lane pass the bypass exists for is
    /// untouched.</para>
    /// </summary>
    private static bool HasParallelTrackLateralRoom(AircraftState a, double dirA, AircraftState b, double dirB)
    {
        double trackDiff = HeadingDifference(dirA, dirB);
        if ((trackDiff > ParallelTrackToleranceDeg) && (trackDiff < 180.0 - ParallelTrackToleranceDeg))
        {
            return false;
        }

        if ((RequiredLateralClearanceFt(a, b) is not { } requiredForA) || (RequiredLateralClearanceFt(b, a) is not { } requiredForB))
        {
            return false;
        }

        double bearingA = ProjectionBearingDeg(a, dirA);
        double bearingB = ProjectionBearingDeg(b, dirB);
        (double FromA, double FromB) current = LateralOffsetsFt(a.Position, bearingA, b.Position, bearingB);
        if ((Math.Abs(current.FromA) <= requiredForA) || (Math.Abs(current.FromB) <= requiredForB))
        {
            return false;
        }

        double horizonSeconds = Math.Min(Math.Max(StopTimeSeconds(a), StopTimeSeconds(b)), ParallelTrackLookAheadCapSeconds);
        LatLon projectedA = GeoMath.ProjectPointRaw(a.Position, bearingA, a.GroundSpeed * horizonSeconds / 3600.0);
        LatLon projectedB = GeoMath.ProjectPointRaw(b.Position, bearingB, b.GroundSpeed * horizonSeconds / 3600.0);

        (double FromA, double FromB) projected = LateralOffsetsFt(projectedA, bearingA, projectedB, bearingB);
        return ClearsTrackLine(current.FromA, projected.FromA, requiredForA) && ClearsTrackLine(current.FromB, projected.FromB, requiredForB);
    }

    /// <summary>
    /// The bearing to project <paramref name="ac"/> along, and to measure the other aircraft's signed offset against:
    /// the bearing of its current taxi-route segment — read as the chord from the segment's departure node to its
    /// arrival node, the way the route-lateral test reads an arc — when that segment runs within
    /// <see cref="ParallelTrackToleranceDeg"/> of its travel direction <paramref name="travelDirDeg"/>, otherwise the
    /// travel direction itself. No route, a route with no segment left to drive, and a segment set off the direction of
    /// travel (a pushback running against its own segment, a lane's fillet) all fall back to the travel direction.
    /// </summary>
    private static double ProjectionBearingDeg(AircraftState ac, double travelDirDeg)
    {
        if (FollowingPhase.DrivenRouteOf(ac)?.CurrentSegment is not { } segment)
        {
            return travelDirDeg;
        }

        double segmentBearing = GeoMath.BearingTo(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);
        return HeadingDifference(travelDirDeg, segmentBearing) > ParallelTrackToleranceDeg ? travelDirDeg : segmentBearing;
    }

    /// <summary>
    /// How long <paramref name="ac"/> takes to brake to a stop from its current ground speed at its category's taxi
    /// deceleration rate (<see cref="CategoryPerformance.TaxiDecelRate"/>), seconds: the window the parallel-track
    /// bypass has to stay good for.
    /// </summary>
    private static double StopTimeSeconds(AircraftState ac) =>
        ac.GroundSpeed / CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(ac.AircraftType));

    /// <summary>
    /// True when one aircraft's signed offset from the other's track line clears <paramref name="requiredFt"/> at both
    /// ends of the look-ahead — <paramref name="currentFt"/> where it is now, <paramref name="projectedFt"/> where the
    /// projection leaves it — and stays on the same side of that line. The offset is linear over a straight-line
    /// projection (the line belongs to the other aircraft, which runs along it), so equal signs at the two ends mean
    /// it never reaches zero in between and its smallest magnitude over the horizon is at one of the ends. A sign
    /// change is this pair crossing that track line inside the look-ahead, where the offset is zero: no room measured
    /// either side of the crossing is worth anything.
    /// </summary>
    private static bool ClearsTrackLine(double currentFt, double projectedFt, double requiredFt) =>
        (Math.Sign(currentFt) == Math.Sign(projectedFt)) && (Math.Abs(currentFt) > requiredFt) && (Math.Abs(projectedFt) > requiredFt);

    /// <summary>
    /// The signed lateral offset of each aircraft from the other's track line, feet, when the two sit at
    /// <paramref name="posA"/>/<paramref name="posB"/> and travel along <paramref name="dirA"/>/<paramref name="dirB"/>:
    /// positive to the right of that direction. One formula measures the offsets where they are now and where the
    /// projection leaves them, and a sign change between the two is the pair crossing that track line.
    /// </summary>
    private static (double FromA, double FromB) LateralOffsetsFt(LatLon posA, double dirA, LatLon posB, double dirB) =>
        (GeoMath.SignedCrossTrackDistanceNmRaw(posB, posA, dirA) * FtPerNm, GeoMath.SignedCrossTrackDistanceNmRaw(posA, posB, dirB) * FtPerNm);

    /// <summary>
    /// The side-by-side room two aircraft need to pass each other: half of each wingspan plus
    /// <see cref="GroundOutlineSweep.WingtipBufferFt"/>. Null when the FAA database carries no wingspan for either type, which
    /// every caller treats as "cannot show the pass is safe" rather than as a clearance.
    /// </summary>
    private static double? RequiredLateralClearanceFt(AircraftState mover, AircraftState obstacle)
    {
        double? moverWing = FaaAircraftDatabase.Get(mover.AircraftType)?.WingspanFt;
        double? obstacleWing = FaaAircraftDatabase.Get(obstacle.AircraftType)?.WingspanFt;
        if ((moverWing is not { } moverSpanFt) || (obstacleWing is not { } obstacleSpanFt))
        {
            return null;
        }

        return (moverSpanFt / 2) + (obstacleSpanFt / 2) + GroundOutlineSweep.WingtipBufferFt;
    }
}

internal static partial class GroundConflictDetectorLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Outline] {Callsign}: {Kind} move comes within {ClearanceFt:F1} ft of {Other} (started {StartFt:F1} ft off, "
            + "floor {FloorFt:F1} ft) at sample {Sample} of {Samples}, {AlongFt:F1} ft along, crossing the floor "
            + "{CrossingFt:F1} ft along"
    )]
    internal static partial void OutlineMoveComesWithinFtOf(
        this ILogger logger,
        string callsign,
        PushbackLegKind kind,
        double clearanceFt,
        string other,
        double startFt,
        double floorFt,
        int sample,
        int samples,
        double alongFt,
        double crossingFt
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[Conflict] {Callsign}: limit={Limit:F0}kts, reason={Reason}, other={Other}, dist={Dist:F0}ft")]
    internal static partial void ConflictLimitKtsReasonOtherDist(
        this ILogger logger,
        string callsign,
        double limit,
        string reason,
        string other,
        double dist
    );
}

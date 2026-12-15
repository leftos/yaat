using System.Text.Json.Serialization;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

public enum TurnDirection
{
    Left,
    Right,
}

public class ControlTargets
{
    /// <summary>Target heading in degrees true. Physics steers toward this value.</summary>
    public TrueHeading? TargetTrueHeading { get; set; }

    /// <summary>
    /// Left/Right override; null means shortest path.
    /// </summary>
    public TurnDirection? PreferredTurnDirection { get; set; }

    /// <summary>
    /// Turn rate override in deg/sec. Null means use category default.
    /// Set by pattern phases to use the tighter pattern turn rate.
    /// </summary>
    public double? TurnRateOverride { get; set; }

    /// <summary>Target altitude in feet MSL.</summary>
    public double? TargetAltitude { get; set; }

    /// <summary>Minimum altitude in feet MSL. Used for "maintain VFR at or above" restrictions.</summary>
    public double? AltitudeFloor { get; set; }

    /// <summary>Maximum altitude in feet MSL. Used for "maintain VFR at or below" restrictions.</summary>
    public double? AltitudeCeiling { get; set; }

    /// <summary>
    /// Vertical rate override in fpm (positive = climb).
    /// Null means use category default.
    /// </summary>
    public double? DesiredVerticalRate { get; set; }

    /// <summary>
    /// The fpm the step-descent/step-climb planners computed this tick to meet the next route
    /// altitude constraint at its fix (positive = climb, negative = descent). Owned by
    /// <see cref="FlightPhysics"/>: reset to null at the top of every <c>Update</c> before the
    /// planners run, so it only holds a value while a constrained fix is still in the route — a
    /// vector that drops the route releases the rate on the very next tick.
    /// <see cref="DesiredVerticalRate"/> (a phase or the instructor) wins when both are set.
    /// Deliberately absent from <c>ControlTargetsDto</c>: it is re-derived on the first tick
    /// after a restore.
    /// </summary>
    public double? PlannedVerticalRate { get; set; }

    /// <summary>
    /// Target indicated airspeed in knots.
    /// Null means maintain current speed.
    /// </summary>
    public double? TargetSpeed { get; set; }

    /// <summary>
    /// Deceleration rate override in knots/sec (positive = decel). Null means use
    /// the category default from <see cref="AircraftPerformance.DecelRate"/>. Set by
    /// LandingPhase / RunwayExitPhase during ground rollout when kinematic
    /// firm-braking is required. <see cref="FlightPhysics.UpdateSpeed"/> reads this
    /// when decelerating toward <see cref="TargetSpeed"/>; it is ignored on the
    /// acceleration branch. Cleared on phase transition.
    /// </summary>
    public double? DesiredDecelRate { get; set; }

    /// <summary>
    /// Acceleration rate override in knots/sec (positive). Null means use the category
    /// default from <see cref="CategoryPerformance.TaxiAccelRate"/> on the ground and
    /// <see cref="AircraftPerformance.AccelRate"/> airborne. Set by
    /// <see cref="Phases.Ground.PushbackPhase"/> while a tug has the aircraft, so a tow
    /// picks up speed at the towbar rate rather than the aircraft's own breakaway rate.
    /// <see cref="FlightPhysics.UpdateSpeed"/> reads this when accelerating toward
    /// <see cref="TargetSpeed"/>; it is ignored on the deceleration branch. Cleared on
    /// phase transition by the phase that set it.
    /// </summary>
    public double? DesiredAccelRate { get; set; }

    /// <summary>Minimum IAS in knots (speed floor, "maintain X or greater"). Enforced continuously.</summary>
    public double? SpeedFloor { get; set; }

    /// <summary>Maximum IAS in knots (speed ceiling, "do not exceed X"). Enforced continuously.</summary>
    public double? SpeedCeiling { get; set; }

    /// <summary>
    /// Controller-assigned heading in magnetic degrees, set by the heading commands; cleared when the aircraft
    /// leaves the vector (direct, route and procedure joins, approach clearances, holds). Null when not on a vector.
    /// </summary>
    public MagneticHeading? AssignedMagneticHeading { get; set; }

    /// <summary>
    /// The controller-assigned altitude (for a VFR at-or-above/at-or-below restriction, its bound).
    /// Null when not explicitly assigned.
    /// </summary>
    public double? AssignedAltitude { get; set; }

    /// <summary>
    /// Controller-assigned speed (SPD/SLOW/RFAS). Null when not explicitly assigned. Every write clears
    /// <see cref="AssignedSpeedFromMach"/>; the two Mach handovers set it again after theirs.
    /// </summary>
    public double? AssignedSpeed
    {
        get => _assignedSpeed;
        set
        {
            _assignedSpeed = value;
            AssignedSpeedFromMach = false;
        }
    }

    private double? _assignedSpeed;

    /// <summary>
    /// True when <see cref="AssignedSpeed"/> is a Mach assignment handed over to an IAS on a descent or past a fix
    /// (<see cref="FlightPhysics"/>), not a speed in knots ATC gave: it is not 14 CFR 91.117(b) approval above 200 kt.
    /// </summary>
    public bool AssignedSpeedFromMach { get; set; }

    /// <summary>
    /// True while an ATC speed assignment stands. Prevents altitude-based auto speed scheduling
    /// from overriding it. Cleared when ATC ends the assignment (RNS, RPS, DSR, DVIA/CVIA, an
    /// approach clearance; AIM 4-4-12.f, 7110.65 §5-7-1.d) and by <see cref="FlightPhysics"/>'s
    /// §5-7-1.b.4 auto-cancel; a new speed replaces it; an altitude clearance keeps it.
    /// </summary>
    public bool HasExplicitSpeedCommand { get; set; }

    /// <summary>
    /// True when a human controller — not a scenario preset and not an AI position — owns this
    /// aircraft's speed. Set alongside <see cref="HasExplicitSpeedCommand"/> only for a dispatch
    /// whose <see cref="Commands.DispatchContext.IsScenarioScripted"/> is false.
    ///
    /// <para>Cleared wherever a <em>command</em> clears <see cref="HasExplicitSpeedCommand"/> — resume-normal-speed,
    /// resume-published-speed, delete-speed-restrictions, a descend or climb via, an approach clearance, and
    /// <see cref="FlightPhysics"/>'s §5-7-1.b.4 auto-cancel at the final gate — but
    /// deliberately <em>not</em> where a phase does. <see cref="Phases.Tower.ManeuverSpeedController"/> borrows speed
    /// authority for the length of a 360/270/S-turn and hands it back, which neither grants nor revokes a
    /// controller's ownership: the controller's assignment outlives the borrow (§5-7-4 retains an assignment until it
    /// is deleted). A new clearing site added on the phase side must leave this alone for the same reason; one added
    /// on the command side must clear it, or the stale <see langword="true"/> disables every consumer that reads it —
    /// the same-runway arrival protection among them — for the rest of that aircraft's life.</para>
    /// </summary>
    public bool SpeedCommandIsControllerIssued { get; set; }

    /// <summary>
    /// True when a forced speed assignment (SPEEDF, or the SPDN teleport) has
    /// deliberately overridden the §5-7-1.b.4 "no speed inside 5nm final" rule.
    /// Exempts the assignment from <see cref="FlightPhysics"/>'s auto-cancel at the
    /// final gate so the controller's forced speed persists. Cleared by any plain
    /// SPD/RNS/RFAS/DSR/Mach command.
    /// </summary>
    public bool SpeedOverridesFinalGate { get; set; }

    /// <summary>
    /// True when SPDN or SPDN RFAS set the speed. While set, <see cref="FlightPhysics"/> flies the assigned speed past
    /// 14 CFR 91.117 and the type's Vmo/Mmo: SPDN is a debug and forced-RPO command, so neither cap applies to it. SPEEDF
    /// does not set it. Cleared by every other controller speed act (SPD, SPEEDF, MACH, RFAS, DSR, CFIX or a constrained DCTF with a speed,
    /// WARP, and every act that cancels the assigned speed); an altitude clearance, a phase change and a refused speed
    /// keep it. It is only ever set together with <see cref="SpeedOverridesFinalGate"/>, which
    /// <see cref="FlightPhysics"/>'s auto-cancel at the final gate (<c>AutoCancelSpeedAtFinal</c>) relies on to exempt it.
    /// </summary>
    public bool SpeedLimitsLifted { get; set; }

    /// <summary>
    /// True while SMAX ("maintain maximum forward speed") is in force. <see cref="FlightPhysics"/> then holds the type's
    /// Vmo below its IAS/Mach crossover (<see cref="AssignedSpeed"/>) and its Mmo above it (<see cref="TargetMach"/>),
    /// switching at the crossover, and skips 14 CFR 91.117 while still holding the type's own Vmo/Mmo. Cleared by every
    /// act that ends or replaces the assigned speed (SPD, SPEEDF, MACH, SPDN, RFAS, DSR, CFIX or a constrained DCTF with
    /// a speed, WARP, the final-gate auto-cancel, and every act that cancels the assigned speed).
    /// </summary>
    public bool SpeedMaxHeld { get; set; }

    /// <summary>
    /// The transmission (<see cref="Commands.DispatchContext.TransmissionId"/>) in which the speed assignment in force was
    /// accepted: stamped when a SPD, SPDN, SPEEDF, MACH, SMAX or RFAS applies, never by a refused one, and cleared with the
    /// assignment. A via or approach clearance cancels a speed assigned before it was issued and leaves one restated with it
    /// standing (7110.65 5-7-1.c, d): a stamp at or after the clearance's own transmission stands; an earlier one or null
    /// is cancelled. Judged when the clearance fires, so a speed of its transmission that has not fired yet, never fires or
    /// is refused restates nothing.
    /// </summary>
    public int? AssignedSpeedTransmissionId { get; set; }

    /// <summary>
    /// True when the user has issued an explicit TRATE command.
    /// Prevents pattern phases from overwriting TurnRateOverride.
    /// Cleared on TRATE (no arg), Warp, WarpGround, and phase-clear.
    /// </summary>
    public bool HasExplicitTurnRate { get; set; }

    /// <summary>
    /// Target Mach number. When set, UpdateSpeed recomputes equivalent IAS each tick
    /// so the aircraft maintains constant Mach as altitude changes.
    /// </summary>
    public double? TargetMach { get; set; }

    /// <summary>
    /// Waypoint queue for DCT (direct-to) navigation.
    /// The aircraft steers toward the first waypoint; when reached,
    /// it advances to the next. Cleared when all waypoints are visited.
    /// </summary>
    public List<NavigationTarget> NavigationRoute { get; } = [];

    /// <summary>
    /// Whether the route holds a target the aircraft was cleared to fly: any but the clearance-limit direct
    /// (<see cref="NavigationTarget.IsClearanceLimitDirect"/>). False when the cleared navigation is done.
    /// </summary>
    [JsonIgnore]
    public bool HasRouteToFly => NavigationRoute.Exists(t => !t.IsClearanceLimitDirect);

    /// <summary>
    /// Removes the clearance-limit direct from the route, so that fixes appended next are flown at once rather than after
    /// the airport.
    /// </summary>
    public void StripClearanceLimitDirect() => NavigationRoute.RemoveAll(t => t.IsClearanceLimitDirect);

    private List<string>? _sequencedFixes = [];

    private List<string>? _droppedFixes = [];

    /// <summary>
    /// The fixes the aircraft has sequenced on its current route, in the order it sequenced them: popped off
    /// <see cref="NavigationRoute"/> by <see cref="FlightPhysics"/>, flown as a SID's coded legs as each leg sequences, or a
    /// holding fix the aircraft has left behind (<see cref="Phases.Approach.HoldingPatternPhase.RecordFixPassed"/>: the hold
    /// ended on its own, or a DCT, a vector or a CFIX at another fix ended it). A CFIX naming one that is no longer on the
    /// route is refused as already past. A new route keeps the list, since the on-route check comes first: a fix on the new
    /// route is stamped in place and one behind the aircraft stays behind. WARP, the live-traffic assume, a go-around's start
    /// and the start of a missed approach's first leg (no missed navigation or missed hold directly before it) begin it again
    /// (<see cref="ClearSequencedFixes"/>); a later missed leg (a lead-in, the rest, a re-fly) forgets only its own fixes, a
    /// missed navigation records each fix it sequences, and a hold forgets its own fix when it starts (<see cref="ForgetFix"/>).
    /// Null after restoring a snapshot that held none, an older one included; null and
    /// empty refuse nothing alike. The clearance-limit direct and synthetic arc vertices are never recorded.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? SequencedFixes => _sequencedFixes;

    /// <summary>
    /// The fixes a direct dropped from the route without flying them: on the old route strictly before the direct's anchor
    /// (its first fix that was on the old route), in the order dropped. A fix after the anchor is never here, even when the
    /// direct's new route lacks it. A CFIX naming one that is not on the route is refused as no longer on the route. A fix
    /// later flown, or on the route when a direct next drops fixes, is no longer dropped. Null after restoring a snapshot
    /// that held none, an older one included; null and empty refuse nothing alike.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string>? DroppedFixes => _droppedFixes;

    /// <summary>Records <paramref name="fix"/> as sequenced, unless it is the clearance-limit direct (no fix the controller cleared).</summary>
    public void RecordSequencedFix(NavigationTarget fix)
    {
        if (!fix.IsClearanceLimitDirect)
        {
            RecordSequencedFix(fix.Name);
        }
    }

    /// <summary>Records the fix <paramref name="name"/> as sequenced, once, and no longer dropped; a synthetic arc vertex is not recorded.</summary>
    public void RecordSequencedFix(string name)
    {
        if (NavigationTarget.IsSyntheticArcName(name))
        {
            return;
        }

        _droppedFixes?.RemoveAll(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (!HasSequenced(name))
        {
            (_sequencedFixes ??= []).Add(name);
        }
    }

    /// <summary>Whether the fix <paramref name="name"/> has been sequenced on the current route (names compared ignoring case).</summary>
    public bool HasSequenced(string name) => _sequencedFixes?.Exists(f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? false;

    /// <summary>
    /// Forgets the fix <paramref name="name"/> in both lists: an aircraft holding at a fix crosses it every lap, so the fix
    /// is never behind it there and a CFIX at it is never refused.
    /// </summary>
    public void ForgetFix(string name)
    {
        _sequencedFixes?.RemoveAll(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
        _droppedFixes?.RemoveAll(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Records the fixes a direct drops from the route without flying them, from the route it replaced
    /// (<paramref name="oldRoute"/>) and the direct's own fixes in command order (<paramref name="directFixNames"/>): the
    /// old-route fixes strictly before its anchor, the first of the direct's fixes that is on the old route, when the route
    /// now in place (<see cref="NavigationRoute"/>) lacks them. A fix after the anchor is never recorded, even when the new
    /// route lacks it. With no fix of the direct on the old route, every old-route fix the new route lacks is dropped. A fix
    /// still on the route, or an earlier dropped one the route holds again, is not dropped; the clearance-limit direct and
    /// synthetic arc vertices are never recorded.
    /// </summary>
    public void RecordDroppedFixes(IReadOnlyList<NavigationTarget> oldRoute, IEnumerable<string> directFixNames)
    {
        _droppedFixes?.RemoveAll(OnRoute);
        int anchor = AnchorIndex(oldRoute, directFixNames);
        int count = (anchor >= 0) ? anchor : oldRoute.Count;
        for (int i = 0; i < count; i++)
        {
            NavigationTarget fix = oldRoute[i];
            if ((fix.IsClearanceLimitDirect) || (NavigationTarget.IsSyntheticArcName(fix.Name)) || (OnRoute(fix.Name)) || (HasDropped(fix.Name)))
            {
                continue;
            }

            (_droppedFixes ??= []).Add(fix.Name);
        }
    }

    /// <summary>The index on <paramref name="oldRoute"/> of the first of <paramref name="directFixNames"/> it carries, or -1.</summary>
    private static int AnchorIndex(IReadOnlyList<NavigationTarget> oldRoute, IEnumerable<string> directFixNames)
    {
        foreach (string name in directFixNames)
        {
            for (int i = 0; i < oldRoute.Count; i++)
            {
                if (oldRoute[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    /// <summary>Whether a direct dropped the fix <paramref name="name"/> from the route without flying it (names compared ignoring case).</summary>
    public bool HasDropped(string name) => _droppedFixes?.Exists(f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? false;

    private bool OnRoute(string name) => NavigationRoute.Exists(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Starts the sequenced and dropped lists again, so no fix is behind the aircraft: WARP puts it somewhere new, the
    /// live-traffic assume takes over a track whose history the sim never flew, and a go-around's start
    /// (<see cref="Phases.Tower.GoAroundPhase"/>) and the start of a missed approach's first leg
    /// (<see cref="Phases.Approach.ApproachNavigationPhase"/>) begin a new route. A hold touches only its own fix: it forgets
    /// it when it starts (<see cref="ForgetFix"/>) and records
    /// it as passed when it ends on its own or a DCT, a vector or a CFIX at another fix ends it
    /// (<see cref="Phases.Approach.HoldingPatternPhase.RecordFixPassed"/>).
    /// </summary>
    public void ClearSequencedFixes()
    {
        _sequencedFixes = [];
        _droppedFixes = [];
    }

    public ControlTargetsDto ToSnapshot() =>
        new()
        {
            TargetTrueHeadingDeg = TargetTrueHeading?.Degrees,
            PreferredTurnDirection = PreferredTurnDirection.HasValue ? (int)PreferredTurnDirection.Value : null,
            TurnRateOverride = TurnRateOverride,
            TargetAltitude = TargetAltitude,
            AltitudeFloor = AltitudeFloor,
            AltitudeCeiling = AltitudeCeiling,
            DesiredVerticalRate = DesiredVerticalRate,
            TargetSpeed = TargetSpeed,
            DesiredDecelRate = DesiredDecelRate,
            DesiredAccelRate = DesiredAccelRate,
            SpeedFloor = SpeedFloor,
            SpeedCeiling = SpeedCeiling,
            AssignedMagneticHeadingDeg = AssignedMagneticHeading?.Degrees,
            AssignedAltitude = AssignedAltitude,
            AssignedSpeed = AssignedSpeed,
            HasExplicitSpeedCommand = HasExplicitSpeedCommand,
            SpeedCommandIsControllerIssued = SpeedCommandIsControllerIssued,
            SpeedOverridesFinalGate = SpeedOverridesFinalGate,
            SpeedLimitsLifted = SpeedLimitsLifted,
            SpeedMaxHeld = SpeedMaxHeld,
            AssignedSpeedTransmissionId = AssignedSpeedTransmissionId,
            AssignedSpeedFromMach = AssignedSpeedFromMach,
            HasExplicitTurnRate = HasExplicitTurnRate,
            TargetMach = TargetMach,
            NavigationRoute = NavigationRoute.Count > 0 ? [.. NavigationRoute.Select(n => n.ToSnapshot())] : null,
            SequencedFixes = _sequencedFixes is { Count: > 0 } sequenced ? [.. sequenced] : null,
            DroppedFixes = _droppedFixes is { Count: > 0 } dropped ? [.. dropped] : null,
        };

    public static void RestoreFrom(ControlTargetsDto dto, ControlTargets targets)
    {
        targets.TargetTrueHeading = dto.TargetTrueHeadingDeg.HasValue ? TrueHeading.FromSnapshot(dto.TargetTrueHeadingDeg.Value) : null;
        targets.PreferredTurnDirection = dto.PreferredTurnDirection.HasValue ? (TurnDirection)dto.PreferredTurnDirection.Value : null;
        targets.TurnRateOverride = dto.TurnRateOverride;
        targets.TargetAltitude = dto.TargetAltitude;
        targets.AltitudeFloor = dto.AltitudeFloor;
        targets.AltitudeCeiling = dto.AltitudeCeiling;
        targets.DesiredVerticalRate = dto.DesiredVerticalRate;
        targets.TargetSpeed = dto.TargetSpeed;
        targets.DesiredDecelRate = dto.DesiredDecelRate;
        targets.DesiredAccelRate = dto.DesiredAccelRate;
        targets.SpeedFloor = dto.SpeedFloor;
        targets.SpeedCeiling = dto.SpeedCeiling;
        targets.AssignedMagneticHeading = dto.AssignedMagneticHeadingDeg.HasValue ? new MagneticHeading(dto.AssignedMagneticHeadingDeg.Value) : null;
        targets.AssignedAltitude = dto.AssignedAltitude;
        targets.AssignedSpeed = dto.AssignedSpeed;
        targets.HasExplicitSpeedCommand = dto.HasExplicitSpeedCommand;
        targets.SpeedCommandIsControllerIssued = dto.SpeedCommandIsControllerIssued;
        targets.SpeedOverridesFinalGate = dto.SpeedOverridesFinalGate;
        targets.SpeedLimitsLifted = dto.SpeedLimitsLifted;
        targets.SpeedMaxHeld = dto.SpeedMaxHeld;
        targets.AssignedSpeedTransmissionId = dto.AssignedSpeedTransmissionId;
        targets.AssignedSpeedFromMach = dto.AssignedSpeedFromMach;
        targets.HasExplicitTurnRate = dto.HasExplicitTurnRate;
        targets.TargetMach = dto.TargetMach;
        targets.NavigationRoute.Clear();
        if (dto.NavigationRoute is not null)
        {
            foreach (NavigationTargetDto nav in dto.NavigationRoute)
            {
                targets.NavigationRoute.Add(NavigationTarget.FromSnapshot(nav));
            }
        }

        targets._sequencedFixes = dto.SequencedFixes is { } sequenced ? [.. sequenced] : null;
        targets._droppedFixes = dto.DroppedFixes is { } dropped ? [.. dropped] : null;
    }
}

/// <summary>
/// The speed instruction a crossing's fix resumes past it (<see cref="NavigationTarget.RevertResume"/>), when one that
/// leaves no speed to fly was given in the crossing's own transmission: "cross X at 250, then resume normal speed".
/// </summary>
public enum SpeedResumeKind
{
    /// <summary>RNS: the assignment ends and the default schedule, with the procedure's published speeds, takes over.</summary>
    Normal,

    /// <summary>RPS: as <see cref="Normal"/>, and a DSR in force is undone.</summary>
    Published,

    /// <summary>DSR: the assignment ends and the procedure's published speeds are deleted.</summary>
    Deleted,

    /// <summary>
    /// DVXM's end, on the named fix: the assigned speed ends and the next published speed beyond the
    /// fix governs, with no published speed crossed during the exception held as the ceiling.
    /// </summary>
    ExceptSpeed,
}

public class NavigationTarget
{
    public required string Name { get; init; }

    /// <summary>
    /// True when <paramref name="name"/> is a synthetic arc-densification vertex (<c>ARC01</c>,
    /// <c>ARC02</c>, …) emitted when an RF/AF (DME arc) leg is expanded into a polyline by the arc
    /// expanders in <c>DepartureClearanceHandler</c>/<c>ApproachCommandHandler</c>. These vertices
    /// are not real fixes — route projections skip them for name display and the radar overlay draws
    /// them as bare path points (no diamond, label, or restriction).
    /// </summary>
    public static bool IsSyntheticArcName(string name) =>
        name.Length == 5
        && (name[0] == 'A' || name[0] == 'a')
        && (name[1] == 'R' || name[1] == 'r')
        && (name[2] == 'C' || name[2] == 'c')
        && char.IsAsciiDigit(name[3])
        && char.IsAsciiDigit(name[4]);

    /// <summary>
    /// True when <paramref name="name"/> is one of the synthetic pattern-entry or teardrop-reentry navigation targets
    /// (<c>PTN-LEADIN</c>, <c>PTN-ENTRY</c>, <c>TDROP-OUT</c>, <c>TDROP-LI</c>, <c>TDROP-ABM</c>), which no aircraft can be
    /// sent direct to.
    /// </summary>
    public static bool IsPatternPointName(string name) =>
        string.Equals(name, PatternEntryPhase.LeadInTargetName, StringComparison.Ordinal)
        || string.Equals(name, PatternEntryPhase.PatternEntryTargetName, StringComparison.Ordinal)
        || string.Equals(name, TeardropReentryPhase.TeardropOutboundTargetName, StringComparison.Ordinal)
        || string.Equals(name, TeardropReentryPhase.TeardropLeadInTargetName, StringComparison.Ordinal)
        || string.Equals(name, TeardropReentryPhase.AbeamTargetName, StringComparison.Ordinal);

    /// <summary>Geographic position of the navigation fix.</summary>
    public required LatLon Position { get; init; }

    public CifpAltitudeRestriction? AltitudeRestriction { get; set; }
    public CifpSpeedRestriction? SpeedRestriction { get; set; }
    public bool IsFlyOver { get; init; }

    /// <summary>
    /// True when the fix is sequenced as a fly-by whatever its course change. A phase's own synthetic lead-in point
    /// shapes a turn the aircraft is meant to fly continuously rather than a fix a pilot flies over, so the
    /// fly-over limit on the course change (<see cref="FlightPhysics.SequencingThreshold"/>) does not apply to it.
    /// </summary>
    public bool ForceFlyBy { get; init; }

    /// <summary>
    /// The direct to the cleared destination a pilot flies when its route ran out (<see cref="AircraftState.ClearedDestination"/>).
    /// Readers that ask whether the cleared navigation is done treat a route holding only this target as empty
    /// (<see cref="ControlTargets.HasRouteToFly"/>), and a fix appended to the route goes in its place
    /// (<see cref="ControlTargets.StripClearanceLimitDirect"/>).
    /// </summary>
    public bool IsClearanceLimitDirect { get; init; }

    /// <summary>
    /// The true course, in degrees, of the clearance-limit direct's leg at the airport: from where the direct was created
    /// to the airport, measured at the airport. The inbound course of the hold the pilot enters there (AIM 5-3-8.a.3).
    /// Null on any other target, and on a direct restored from a snapshot that predates it.
    /// </summary>
    public double? ArrivalTrueCourse { get; init; }

    /// <summary>
    /// The true course a course-to-fix leg tracks into this fix (the ARINC 424 HM leg's inbound; a hold's inbound leg):
    /// the physics steers onto the course line with the wind corrected (<see cref="FlightPhysics.CourseToFixHeading"/>) and
    /// sequences the fix at passage along the course (<see cref="FlightPhysics.PassedFixAlongCourse"/>), not
    /// <see cref="FlightPhysics.SequencingThreshold"/> short of it. Null on every other target: a direct to the fix.
    /// </summary>
    public double? InboundCourseTrueDeg { get; init; }

    /// <summary>
    /// Published outbound course (magnetic) to fly after sequencing this terminating fix when the
    /// route is then empty — the ARINC-424 FM "fly course, expect vectors" leg that ends most US
    /// STARs. Null for ordinary fixes (the aircraft holds its arrival heading at route end).
    /// </summary>
    public double? TerminalCourseMagnetic { get; set; }

    /// <summary>TargetAltitude to restore after sequencing past this fix (CFIX/drawn-route revert).</summary>
    public double? RevertAltitude { get; set; }

    /// <summary>AssignedAltitude to restore after sequencing past this fix.</summary>
    public double? RevertAssignedAltitude { get; set; }

    /// <summary>TargetSpeed to restore after sequencing past this fix.</summary>
    public double? RevertSpeed { get; set; }

    /// <summary>AssignedSpeed to restore after sequencing past this fix.</summary>
    public double? RevertAssignedSpeed { get; set; }

    /// <summary>
    /// True when <see cref="RevertAssignedSpeed"/> is a Mach handed over to an IAS (<see cref="ControlTargets.AssignedSpeedFromMach"/>):
    /// restored past the fix it is marked so again, and so is still no 14 CFR 91.117(b) approval above 200 kt. False beside a
    /// null <see cref="RevertAssignedSpeed"/>.
    /// </summary>
    public bool RevertAssignedSpeedFromMach { get; set; }

    /// <summary>
    /// True when this fix's crossing speed was issued while SMAX was in force (<see cref="ControlTargets.SpeedMaxHeld"/>):
    /// past the fix SMAX is armed again in place of <see cref="RevertSpeed"/> and <see cref="RevertAssignedSpeed"/>, which
    /// stay null.
    /// </summary>
    public bool RevertSpeedMax { get; set; }

    /// <summary>
    /// The "maintain n knots or greater" floor restored with <see cref="RevertSpeed"/> past this fix, from the same
    /// capture; null when none was in force.
    /// </summary>
    public double? RevertSpeedFloor { get; set; }

    /// <summary>
    /// The "do not exceed n knots" ceiling restored with <see cref="RevertSpeed"/> past this fix, from the same capture;
    /// null when none was in force.
    /// </summary>
    public double? RevertSpeedCeiling { get; set; }

    /// <summary>
    /// The RNS, RPS or DSR given in this fix's crossing transmission after the crossing speed: past the fix the aircraft
    /// does what that instruction does, in place of a speed revert. Null when none was.
    /// </summary>
    public SpeedResumeKind? RevertResume { get; set; }

    /// <summary>
    /// The Mach a fix's speed reverts to past it, when the CFIX speed replaced a Mach hold: past the fix the Mach is held
    /// again in place of <see cref="RevertSpeed"/> and <see cref="RevertAssignedSpeed"/>, which stay null.
    /// </summary>
    public double? RevertMach { get; set; }

    /// <summary>
    /// Whether the Mach hold <see cref="RevertMach"/> restores was an explicit speed command when the fix's speed replaced
    /// it: a Mach nobody assigned (live traffic seeds one) restores with no assigned speed. Null beside a null
    /// <see cref="RevertMach"/>, and a snapshot that predates the flag restores as explicit.
    /// </summary>
    public bool? RevertMachExplicit { get; set; }

    /// <summary>
    /// The transmission (<see cref="Commands.DispatchContext.TransmissionId"/>) whose CFIX or constrained DCTF stamped a
    /// crossing restriction on this fix, or null when neither did. It answers for the crossing altitude: a DVIA or CVIA in
    /// the same transmission keeps the fix's altitude restriction, a later one gives it the published restriction back.
    /// Which transmission set the fix's speed is <see cref="SpeedTransmissionId"/>.
    /// </summary>
    public int? CrossingTransmissionId { get; set; }

    /// <summary>
    /// The transmission (<see cref="Commands.DispatchContext.TransmissionId"/>) that set this fix's speed restriction: a
    /// CFIX carrying a speed, a constrained DCTF's speed constraint or a "DVIA SPD n FIX". Null when the speed is the
    /// procedure's or there is none, an altitude-only CFIX included. A via or approach clearance in the same transmission
    /// keeps that speed; a later one gives the fix its published speed back, and crossing it is not remembered as a
    /// published speed.
    /// </summary>
    public int? SpeedTransmissionId { get; set; }

    public NavigationTargetDto ToSnapshot() =>
        new()
        {
            Name = Name,
            Position = Position,
            AltitudeRestriction = AltitudeRestriction is not null
                ? new AltitudeRestrictionDto
                {
                    Type = (int)AltitudeRestriction.Type,
                    Altitude1 = AltitudeRestriction.Altitude1Ft,
                    Altitude2 = AltitudeRestriction.Altitude2Ft,
                    Source = (int)AltitudeRestriction.Source,
                }
                : null,
            SpeedRestriction = SpeedRestriction is not null
                ? new SpeedRestrictionDto { Type = SpeedRestrictionDto.ToTypeCode(SpeedRestriction.Type), Speed = SpeedRestriction.SpeedKts }
                : null,
            IsFlyOver = IsFlyOver,
            ForceFlyBy = ForceFlyBy,
            IsClearanceLimitDirect = IsClearanceLimitDirect,
            ArrivalTrueCourse = ArrivalTrueCourse,
            InboundCourseTrueDeg = InboundCourseTrueDeg,
            RevertAltitude = RevertAltitude,
            RevertAssignedAltitude = RevertAssignedAltitude,
            RevertSpeed = RevertSpeed,
            RevertAssignedSpeed = RevertAssignedSpeed,
            RevertAssignedSpeedFromMach = RevertAssignedSpeedFromMach,
            RevertSpeedMax = RevertSpeedMax,
            RevertSpeedFloor = RevertSpeedFloor,
            RevertSpeedCeiling = RevertSpeedCeiling,
            RevertResume = (int?)RevertResume,
            RevertMach = RevertMach,
            RevertMachExplicit = RevertMachExplicit,
            TerminalCourseMagnetic = TerminalCourseMagnetic,
            CrossingTransmissionId = CrossingTransmissionId,
            SpeedTransmissionId = SpeedTransmissionId,
        };

    public static NavigationTarget FromSnapshot(NavigationTargetDto dto) =>
        new()
        {
            Name = dto.Name,
            Position = dto.Position,
            AltitudeRestriction = dto.AltitudeRestriction is not null
                ? new CifpAltitudeRestriction(
                    (CifpAltitudeRestrictionType)dto.AltitudeRestriction.Type,
                    dto.AltitudeRestriction.Altitude1,
                    dto.AltitudeRestriction.Altitude2
                )
                {
                    Source = (CifpAltitudeRestrictionSource)dto.AltitudeRestriction.Source,
                }
                : null,
            SpeedRestriction = dto.SpeedRestriction is not null
                ? new CifpSpeedRestriction(dto.SpeedRestriction.Speed, SpeedRestrictionDto.FromTypeCode(dto.SpeedRestriction.Type))
                : null,
            IsFlyOver = dto.IsFlyOver,
            ForceFlyBy = dto.ForceFlyBy,
            IsClearanceLimitDirect = dto.IsClearanceLimitDirect,
            ArrivalTrueCourse = dto.ArrivalTrueCourse,
            InboundCourseTrueDeg = dto.InboundCourseTrueDeg,
            RevertAltitude = dto.RevertAltitude,
            RevertAssignedAltitude = dto.RevertAssignedAltitude,
            RevertSpeed = dto.RevertSpeed,
            RevertAssignedSpeed = dto.RevertAssignedSpeed,
            RevertAssignedSpeedFromMach = dto.RevertAssignedSpeedFromMach,
            RevertSpeedMax = dto.RevertSpeedMax,
            RevertSpeedFloor = dto.RevertSpeedFloor,
            RevertSpeedCeiling = dto.RevertSpeedCeiling,
            RevertResume = (SpeedResumeKind?)dto.RevertResume,
            RevertMach = dto.RevertMach,
            RevertMachExplicit = dto.RevertMachExplicit,
            TerminalCourseMagnetic = dto.TerminalCourseMagnetic,
            CrossingTransmissionId = dto.CrossingTransmissionId,
            SpeedTransmissionId = dto.SpeedTransmissionId,
        };
}

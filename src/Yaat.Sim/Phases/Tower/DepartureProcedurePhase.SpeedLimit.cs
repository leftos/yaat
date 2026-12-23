using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The obstacle departure leg speed limits (<see cref="ProcedureLeg.SpeedLimit"/>), which ATC cannot cancel or amend
/// (AIM 5-2-9.h.11): this phase holds each as <see cref="ControlTargets.SpeedCeiling"/> while it is in force
/// (<see cref="OdpSpeedCeiling"/>), slows early for a later leg's limit (AIM 5-3-8.d's three-minute reduction as the model), and
/// puts back the ceiling it found when the limit ends, a lateral instruction takes the aircraft off the procedure, or the phase
/// ends. A VCOA's climb over the airport holds its fit ceiling (<see cref="VcoaOrbitFit.CeilingKias"/>) the same way, the lower of
/// it and the leg's limit, until the leg ends. A forced speed (SPDN, SPEEDF) is flown over it.
/// </summary>
public sealed partial class DepartureProcedurePhase
{
    /// <summary>How far, in nautical miles, from a course-to-fix leg's course line the aircraft is established on it.</summary>
    private const double OnCourseCrossTrackNm = 0.5;

    /// <summary>The longest, in seconds, the aircraft slows before a later leg's limit: AIM 5-3-8.d's three minutes.</summary>
    private const double MaxSlowingSeconds = 180.0;

    /// <summary>How far, in knots, above a limit the aircraft may be when it is first held before the overshoot is logged.</summary>
    private const double OvershootLogKts = 5.0;

    /// <summary>
    /// The leg whose "established" limit has ended (<see cref="ProcedureSpeedLimitEnd.Established"/>); null before any has.
    /// </summary>
    private int? _speedLimitEndedOnLeg;

    /// <summary>
    /// Whether the aircraft has reached an altitude limit's altitude (<see cref="ProcedureSpeedLimitEnd.Altitude"/>), on any leg.
    /// </summary>
    private bool _speedLimitAltitudeReached;

    /// <summary>
    /// The limit this phase holds as the speed ceiling, the ceiling it found and whether the ceiling is its own; handed over by the
    /// initial climb, which holds the first leg's limit from liftoff.
    /// </summary>
    internal OdpSpeedCeiling SpeedCeilingHold { get; init; } = new();

    /// <summary>The obstacle departure speed limit in force on this phase, knots; null when none is.</summary>
    public double? SpeedLimitKts => SpeedCeilingHold.LimitKts;

    /// <summary>
    /// The obstacle departure speed limit hold that flies <paramref name="aircraft"/>: its departure procedure's, else, from the
    /// takeoff to the procedure's start, the initial climb's (<see cref="InitialClimbPhase.QueuedSpeedCeiling"/>); null otherwise.
    /// </summary>
    internal static OdpSpeedCeiling? SpeedCeilingHoldOf(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase switch
        {
            DepartureProcedurePhase procedure => procedure.SpeedCeilingHold,
            TakeoffPhase or InitialClimbPhase => InitialClimbPhase.QueuedSpeedCeiling(aircraft.Phases),
            _ => null,
        };

    /// <summary>The obstacle departure speed limit in force for <paramref name="aircraft"/>, knots; null when none is.</summary>
    internal static int? OdpSpeedLimitInForce(AircraftState aircraft) => (int?)SpeedCeilingHoldOf(aircraft)?.LimitKts;

    /// <summary>
    /// The obstacle departure speed limit a crossing at <paramref name="fixName"/> must meet for <paramref name="aircraft"/>,
    /// knots; null when none binds. A crossing that would clear the phase chain holding the limit (airborne in the takeoff, or in
    /// the initial climb with no departure route pending: either phase clears for a crossing) meets the limit in force at any
    /// fix. Otherwise a fix ending a procedure leg meets the lowest limit still in force from the active leg (the first, before
    /// the procedure starts) up to and including that leg, and the leg after the fix counts too when its lower limit is in force
    /// on arrival (the phase slows to it before the fix), as the procedure would hold it, and a fix on the route after the
    /// procedure meets none: the limit held as the ceiling caps the speed until it releases (AIM 5-2-9.h.11 forbids amending the
    /// limit, not a restriction beyond it).
    /// </summary>
    internal static int? OdpLimitForCrossingAt(AircraftState aircraft, string fixName) =>
        aircraft.Phases?.CurrentPhase switch
        {
            DepartureProcedurePhase procedure => procedure.LowestLimitUpTo(aircraft, fixName),
            InitialClimbPhase { PendingRoute: not null } => LowestLimitUpTo(
                InitialClimbPhase.QueuedProcedureLegs(aircraft.Phases),
                0,
                fixName,
                (_, _) => true
            ),
            TakeoffPhase or InitialClimbPhase => OdpSpeedLimitInForce(aircraft),
            _ => null,
        };

    /// <summary>
    /// The lowest limit from the active leg up to the leg ending at <paramref name="fixName"/>, and on the leg after it when its
    /// lower limit is in force on arrival, that this phase would hold before the fix (<see cref="HeldBeforeTheFix"/>); none once
    /// a lateral instruction took the aircraft off the procedure or the procedure handed over, which released every limit.
    /// </summary>
    private int? LowestLimitUpTo(AircraftState aircraft, string fixName)
    {
        if ((_overridden) || (_handedOver))
        {
            return null;
        }

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        return LowestLimitUpTo(Legs, _legIndex, fixName, (index, limit) => HeldBeforeTheFix(ctx, index, limit));
    }

    /// <summary>
    /// Whether this phase would hold <paramref name="limit"/>, on the leg at <paramref name="index"/>, before that leg ends: the
    /// active leg's while it has not ended (<see cref="ActiveLimitEnded"/>), a later leg's when it is in force on arrival
    /// (<see cref="InForceOnArrival"/>).
    /// </summary>
    private bool HeldBeforeTheFix(PhaseContext ctx, int index, ProcedureSpeedLimit limit) =>
        (index == _legIndex) ? (!ActiveLimitEnded(ctx, Legs[index], limit)) : InForceOnArrival(ctx, Legs[index], limit);

    /// <summary>
    /// The lowest limit from <paramref name="from"/> up to the leg ending at <paramref name="fixName"/> for which
    /// <paramref name="inForce"/> holds, and the limit of the leg after the fix when it is lower and
    /// <paramref name="inForce"/> holds for it too; null when none binds or the fix is not on <paramref name="legs"/>.
    /// </summary>
    private static int? LowestLimitUpTo(List<ProcedureLeg>? legs, int from, string fixName, Func<int, ProcedureSpeedLimit, bool> inForce)
    {
        if ((legs is null) || (from >= legs.Count))
        {
            return null;
        }

        int to = legs.FindIndex(from, l => string.Equals(l.FixName, fixName, StringComparison.OrdinalIgnoreCase));
        int? lowest = null;
        for (int i = from; i <= to; i++)
        {
            if ((legs[i].SpeedLimit is { } limit) && inForce(i, limit))
            {
                lowest = Math.Min(lowest ?? int.MaxValue, limit.MaxKias);
            }
        }

        return NextLegLimitAfter(legs, to, lowest, inForce);
    }

    /// <summary>
    /// <paramref name="lowest"/> lowered to the limit of the leg after <paramref name="to"/> when that limit is lower and
    /// <paramref name="inForce"/> holds for it (the phase slows to it before the fix ending leg <paramref name="to"/>); unchanged
    /// when the fix is not on <paramref name="legs"/> or no later leg qualifies.
    /// </summary>
    private static int? NextLegLimitAfter(List<ProcedureLeg> legs, int to, int? lowest, Func<int, ProcedureSpeedLimit, bool> inForce)
    {
        if ((to < 0) || ((to + 1) >= legs.Count) || (legs[to + 1].SpeedLimit is not { } next))
        {
            return lowest;
        }

        return ((next.MaxKias < (lowest ?? int.MaxValue)) && inForce(to + 1, next)) ? next.MaxKias : lowest;
    }

    /// <summary>
    /// The speed ceiling <paramref name="aircraft"/> flies under apart from the obstacle departure limit: the one the limit's hold
    /// found while the ceiling is the hold's own, else the ceiling itself. What a crossing speed issued now reverts to.
    /// </summary>
    internal static double? CeilingUnderOdpLimit(AircraftState aircraft) =>
        (SpeedCeilingHoldOf(aircraft) is { } hold) ? hold.CeilingUnderTheLimit(aircraft.Targets.SpeedCeiling) : aircraft.Targets.SpeedCeiling;

    /// <summary>
    /// Holds the active leg's limit while it is in force, or a climb over the airport's fit ceiling
    /// (<see cref="VcoaOrbitFit.CeilingKias"/>), the lower of the two when both are, else a later leg's limit the aircraft slows for
    /// now (<see cref="UpcomingSpeedLimit"/>), and releases the ceiling otherwise.
    /// </summary>
    private void ApplyLegSpeedLimit(PhaseContext ctx)
    {
        ProcedureLeg leg = Legs[_legIndex];
        double? current = Lower(
            ((leg.SpeedLimit is { } limit) && (!SpeedLimitEnded(ctx, leg, limit))) ? limit.MaxKias : null,
            VcoaOrbitFit.CeilingKias(ctx, leg)
        );
        if ((UpcomingSpeedLimit(ctx, current) ?? current) is { } kts)
        {
            HoldSpeedLimit(ctx, kts);
        }
        else
        {
            ReleaseSpeedLimit(ctx);
        }
    }

    /// <summary>
    /// Whether the active leg's limit has ended (<see cref="ActiveLimitEnded"/>), latching an established end for the leg and an
    /// altitude end across legs.
    /// </summary>
    private bool SpeedLimitEnded(PhaseContext ctx, ProcedureLeg leg, ProcedureSpeedLimit limit)
    {
        bool ended = ActiveLimitEnded(ctx, leg, limit);
        if ((ended) && (limit.End == ProcedureSpeedLimitEnd.Established))
        {
            _speedLimitEndedOnLeg = _legIndex;
        }

        _speedLimitAltitudeReached |= (ended) && (limit.End == ProcedureSpeedLimitEnd.Altitude);
        return ended;
    }

    /// <summary>
    /// Whether the active leg's limit has ended, latching nothing: never inside the leg for a leg-end limit; once established on
    /// the leg, or latched so for it; at or above an altitude limit's altitude, or latched so on any leg; at or above the climb
    /// hold's exit altitude for an in-hold limit.
    /// </summary>
    private bool ActiveLimitEnded(PhaseContext ctx, ProcedureLeg leg, ProcedureSpeedLimit limit) =>
        limit.End switch
        {
            ProcedureSpeedLimitEnd.Established => (_speedLimitEndedOnLeg == _legIndex) || EstablishedOnLeg(ctx, leg),
            ProcedureSpeedLimitEnd.Altitude => (_speedLimitAltitudeReached) || (ctx.Aircraft.Altitude >= limit.AltitudeFt),
            ProcedureSpeedLimitEnd.InHold => ctx.Aircraft.Altitude >= leg.TargetAltitudeFt,
            _ => false,
        };

    /// <summary>
    /// Whether the aircraft is established on <paramref name="leg"/>: on a direct-to-fix leg, or a leg with a fix and no coded
    /// course, heading within <see cref="HeadingEstablishedDeg"/> of the bearing to the fix; never on a leg with neither; on any
    /// other, heading within it of the leg's course and, on a course or track to a fix, within <see cref="OnCourseCrossTrackNm"/> of
    /// the course line through the fix.
    /// </summary>
    private bool EstablishedOnLeg(PhaseContext ctx, ProcedureLeg leg)
    {
        if ((leg.Type == ProcedureLegType.DirectToFix) || (leg.CourseMagnetic is null))
        {
            return (leg.FixPosition is { } target) && HeadingTowards(ctx, target);
        }

        return HeadingEstablished(ctx, leg) && OnCourseLine(ctx, leg);
    }

    /// <summary>Whether the heading is within <see cref="HeadingEstablishedDeg"/> of the bearing to <paramref name="fix"/>.</summary>
    private static bool HeadingTowards(PhaseContext ctx, LatLon fix) =>
        ctx.Aircraft.TrueHeading.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, fix))) < HeadingEstablishedDeg;

    /// <summary>
    /// Whether a course or track to a fix, or a navaid-anchored CA/CI leg (<see cref="NavaidAnchored"/>, its line the navaid's radial
    /// as <see cref="CourseLineTrue"/> converts it), has the aircraft within <see cref="OnCourseCrossTrackNm"/> of its course line;
    /// true for any other leg.
    /// </summary>
    private bool OnCourseLine(PhaseContext ctx, ProcedureLeg leg)
    {
        bool radialLeg = NavaidAnchored(leg);
        if (
            ((leg.Type is not (ProcedureLegType.CourseToFix or ProcedureLegType.TrackToFix)) && (!radialLeg))
            || (leg.FixPosition is not { } fix)
            || (leg.CourseMagnetic is not { } course)
        )
        {
            return true;
        }

        TrueHeading courseTrue = CourseLineTrue(ctx, leg, course, asTrack: radialLeg);
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(ctx.Aircraft.Position, fix, courseTrue)) <= OnCourseCrossTrackNm;
    }

    /// <summary>
    /// The next leg's limit when the aircraft slows for it now: lower than <paramref name="current"/> (or none in force), in force on
    /// arrival, the active leg ending at a fix, and the aircraft at the point slowing starts (<see cref="SlowsNow"/>); once slowing
    /// has begun it holds until the leg sequences. Null otherwise.
    /// </summary>
    private double? UpcomingSpeedLimit(PhaseContext ctx, double? current)
    {
        if ((NextLegLimit(ctx, current) is not { } next) || (Legs[_legIndex].FixPosition is not { } fix))
        {
            return null;
        }

        bool slowing = (SpeedCeilingHold.LimitKts == next.MaxKias) || SlowsNow(ctx, next, fix);
        return slowing ? next.MaxKias : null;
    }

    /// <summary>
    /// Whether slowing for the next leg's <paramref name="next"/> limit starts now: for a limit in its hold,
    /// <see cref="MaxSlowingSeconds"/> or less from the hold fix (AIM 5-3-8.d: "When an aircraft is 3 minutes or less from a clearance
    /// limit ... start a speed reduction"); for any other, no more time to where the active leg sequences than slowing to it takes.
    /// </summary>
    private bool SlowsNow(PhaseContext ctx, ProcedureSpeedLimit next, LatLon fix) =>
        (next.End == ProcedureSpeedLimitEnd.InHold)
            ? (SecondsToFix(ctx, Legs[_legIndex + 1].FixPosition ?? fix) <= MaxSlowingSeconds)
            : (SecondsToSequence(ctx, fix) <= SecondsToSlow(ctx, next.MaxKias));

    /// <summary>
    /// The next leg's limit when it is below <paramref name="current"/> (or none is in force) and in force on arrival; null otherwise.
    /// </summary>
    private ProcedureSpeedLimit? NextLegLimit(PhaseContext ctx, double? current)
    {
        if (((_legIndex + 1) >= Legs.Count) || (Legs[_legIndex + 1].SpeedLimit is not { } next))
        {
            return null;
        }

        return ((next.MaxKias < (current ?? double.MaxValue)) && InForceOnArrival(ctx, Legs[_legIndex + 1], next)) ? next : null;
    }

    /// <summary>
    /// Whether <paramref name="limit"/> on <paramref name="leg"/> will be in force when the aircraft arrives there: an in-hold limit
    /// only below the hold's exit altitude, an altitude limit only below its altitude, never reached; any other always.
    /// </summary>
    private bool InForceOnArrival(PhaseContext ctx, ProcedureLeg leg, ProcedureSpeedLimit limit) =>
        limit.End switch
        {
            ProcedureSpeedLimitEnd.InHold => ctx.Aircraft.Altitude < leg.TargetAltitudeFt,
            ProcedureSpeedLimitEnd.Altitude => (!_speedLimitAltitudeReached) && (ctx.Aircraft.Altitude < limit.AltitudeFt),
            _ => true,
        };

    /// <summary>Seconds at the present ground speed to where the active leg sequences, <see cref="FixArrivalNm"/> before its fix.</summary>
    private static double SecondsToSequence(PhaseContext ctx, LatLon fix) =>
        Math.Max(0, GeoMath.DistanceNm(ctx.Aircraft.Position, fix) - FixArrivalNm) / Math.Max(ctx.Aircraft.GroundSpeed, 1) * 3600;

    /// <summary>Seconds at the present ground speed to <paramref name="fix"/>.</summary>
    private static double SecondsToFix(PhaseContext ctx, LatLon fix) =>
        GeoMath.DistanceNm(ctx.Aircraft.Position, fix) / Math.Max(ctx.Aircraft.GroundSpeed, 1) * 3600;

    /// <summary>Seconds slowing to <paramref name="kts"/> takes at the type's deceleration, at most <see cref="MaxSlowingSeconds"/>.</summary>
    private static double SecondsToSlow(PhaseContext ctx, double kts) =>
        Math.Min((ctx.Aircraft.IndicatedAirspeed - kts) / AircraftPerformance.DecelRate(ctx.AircraftType, ctx.Category), MaxSlowingSeconds);

    /// <summary>
    /// Holds <paramref name="kts"/> (<see cref="OdpSpeedCeiling.Hold"/>). An aircraft more than <see cref="OvershootLogKts"/> over
    /// the limit when the first limit is held is only logged.
    /// </summary>
    private void HoldSpeedLimit(PhaseContext ctx, double kts)
    {
        if (SpeedCeilingHold.LimitKts is null)
        {
            LogOvershoot(ctx, kts);
        }

        SpeedCeilingHold.Hold(ctx, kts);
    }

    private static void LogOvershoot(PhaseContext ctx, double kts)
    {
        if ((ctx.Aircraft.IndicatedAirspeed > (kts + OvershootLogKts)) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.DepartureProcedureAtKIASEnteringTheKIAS(ctx.Aircraft.Callsign, ctx.Aircraft.IndicatedAirspeed, kts);
        }
    }

    /// <summary>Releases the limit held (<see cref="OdpSpeedCeiling.Release"/>).</summary>
    private void ReleaseSpeedLimit(PhaseContext ctx) => SpeedCeilingHold.Release(ctx);

    /// <summary>The lower of two speed limits in knots, either of which may be none; null when both are.</summary>
    internal static int? Lower(int? a, int? b) => ((a is { } x) && (b is { } y)) ? Math.Min(x, y) : (a ?? b);

    /// <summary>True as itself, false as null, for a snapshot field written only when true.</summary>
    private static bool? TrueOrNull(bool value) => value ? true : null;

    /// <summary>
    /// An obstacle departure speed limit held as <see cref="ControlTargets.SpeedCeiling"/>, read by the takeoff, the initial climb
    /// and the departure procedure in turn: the limit in force, the ceiling found when the hold took the ceiling over, and the
    /// ceiling it wrote while that ceiling is its own. A ceiling at or below the limit already meets it and is left alone, not
    /// owned; so is an exact speed at or below it, which carries no ceiling. Any speed command, or any other hand writing the
    /// ceiling, ends the ownership, so only a ceiling this hold wrote is ever raised for a later limit or put back.
    /// </summary>
    internal sealed class OdpSpeedCeiling
    {
        /// <summary>The limit in force, knots; null when none is.</summary>
        public double? LimitKts { get; private set; }

        /// <summary>The ceiling found when the hold took the ceiling over, put back when the limit ends; null when there was none.</summary>
        public double? PriorCeiling { get; private set; }

        /// <summary>The ceiling the hold wrote while it is its own; null when the ceiling is not the hold's.</summary>
        public double? OwnedCeiling { get; private set; }

        /// <summary>Whether a lateral instruction took the aircraft off the procedure before it started: no limit is held again.</summary>
        public bool Cancelled { get; private set; }

        /// <summary>Restores the hold from a snapshot.</summary>
        public void Restore(double? limitKts, double? priorCeiling, double? ownedCeiling, bool cancelled)
        {
            LimitKts = limitKts;
            PriorCeiling = priorCeiling;
            OwnedCeiling = ownedCeiling;
            Cancelled = cancelled;
        }

        /// <summary>The ceiling under the limit: the one found while <paramref name="ceiling"/> is the hold's own, else itself.</summary>
        public double? CeilingUnderTheLimit(double? ceiling) => Owns(ceiling) ? PriorCeiling : ceiling;

        /// <summary>
        /// Holds <paramref name="kts"/>: while the ceiling is the hold's own it becomes the limit; a ceiling of another hand above the
        /// limit, or none, is saved and replaced, and the ceiling is then the hold's. Nothing is written while a forced speed needs
        /// more (<see cref="ProcedureTurnPhase.ForcedSpeedOverridesCap"/>) or an exact speed at or below the limit is in force.
        /// </summary>
        public void Hold(PhaseContext ctx, double kts)
        {
            if (Cancelled)
            {
                return;
            }

            ControlTargets targets = ctx.Targets;
            if (!Owns(targets.SpeedCeiling))
            {
                Disown();
            }

            LimitKts = kts;
            if (ExactSpeedWithin(targets, kts))
            {
                StandAside(targets);
                return;
            }

            if (ProcedureTurnPhase.ForcedSpeedOverridesCap(targets, kts) || (!TakesOver(targets, kts)))
            {
                return;
            }

            targets.SpeedCeiling = kts;
            OwnedCeiling = kts;
        }

        /// <summary>
        /// Whether the hold writes <paramref name="kts"/>: the ceiling is its own, or none or a higher one stands, which is then saved
        /// to put back.
        /// </summary>
        private bool TakesOver(ControlTargets targets, double kts)
        {
            if (OwnedCeiling is not null)
            {
                return true;
            }

            if ((targets.SpeedCeiling is { } ceiling) && (ceiling <= kts))
            {
                return false;
            }

            PriorCeiling = targets.SpeedCeiling;
            return true;
        }

        /// <summary>
        /// Releases the limit: the ceiling found is put back while the ceiling is the hold's own, and the speed resumes
        /// (<see cref="ResumeScheduledSpeed"/>); a ceiling of another hand stands.
        /// </summary>
        public void Release(PhaseContext ctx)
        {
            if (Owns(ctx.Targets.SpeedCeiling))
            {
                ctx.Targets.SpeedCeiling = PriorCeiling;
                ResumeScheduledSpeed(ctx);
            }

            LimitKts = null;
            Disown();
        }

        /// <summary>Releases the limit and holds none again: a lateral instruction took the aircraft off the procedure.</summary>
        public void Cancel(PhaseContext ctx)
        {
            Release(ctx);
            Cancelled = true;
        }

        /// <summary>A speed command writes the ceiling, which is then the controller's (or the instructor's), not the hold's.</summary>
        public void OnCommandAccepted(CanonicalCommandType cmd)
        {
            if (Phase.IsSpeedFamilyCommand(cmd))
            {
                Disown();
            }
        }

        /// <summary>
        /// An exact speed at or below the limit carries no ceiling: one the hold owns is put back to the ceiling it found, so the
        /// ceiling never equals the assignment by the hold's hand; the limit is held again once the exact speed ends.
        /// </summary>
        private void StandAside(ControlTargets targets)
        {
            if (Owns(targets.SpeedCeiling))
            {
                targets.SpeedCeiling = PriorCeiling;
            }

            Disown();
        }

        private bool Owns(double? ceiling) => (OwnedCeiling is not null) && (ceiling == OwnedCeiling);

        private void Disown()
        {
            OwnedCeiling = null;
            PriorCeiling = null;
        }

        /// <summary>
        /// An exact speed at or below <paramref name="kts"/> in force: an assignment that is neither bound, a ceiling equal to it
        /// being the hold's own not making it one.
        /// </summary>
        private bool ExactSpeedWithin(ControlTargets targets, double kts) =>
            (targets.AssignedSpeed is { } assigned)
            && (assigned <= kts)
            && (targets.SpeedFloor != assigned)
            && ((targets.SpeedCeiling != assigned) || Owns(targets.SpeedCeiling));

        /// <summary>
        /// Once the limit no longer holds it back, an aircraft with no controller speed and no speed target goes back to its normal
        /// speed for the altitude (<see cref="AircraftPerformance.DefaultSpeed"/>), level or climbing: the auto schedule does not
        /// run on a level aircraft, which would otherwise keep the limit's speed.
        /// </summary>
        private static void ResumeScheduledSpeed(PhaseContext ctx)
        {
            if ((ctx.Targets.HasExplicitSpeedCommand) || (ctx.Targets.TargetSpeed is not null))
            {
                return;
            }

            ctx.Targets.TargetSpeed = AircraftPerformance.DefaultSpeed(
                ctx.AircraftType,
                ctx.Category,
                ctx.Aircraft.Altitude,
                ctx.Targets.TargetAltitude
            );
        }
    }
}

internal static partial class DepartureProcedurePhaseSpeedLimitLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: at {Ias:F0} KIAS entering the {Limit:F0} KIAS obstacle departure speed limit"
    )]
    internal static partial void DepartureProcedureAtKIASEnteringTheKIAS(this ILogger logger, string callsign, double ias, double limit);
}

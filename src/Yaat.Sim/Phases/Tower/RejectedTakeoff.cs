using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Pilot-initiated rejected takeoff for a departure whose runway is blocked ahead, plus the
/// shared install used by the controller's CTOC mid-roll abort — one construction site for both
/// entry points (the go-around's two-site divergence, issue #283, is the cautionary precedent).
///
/// The decision follows the FAA/industry Takeoff Safety Training Aid (the basis of AC 120-62):
/// below <see cref="CategoryPerformance.LowSpeedRejectThresholdKts"/> the crew rejects for any
/// blocking occupant ahead — stopping is cheap; at or above it a reject is reserved for an
/// airplane unable to fly, which a runway blocked inside the liftoff-plus-climb margin
/// (<see cref="CanOverfly"/>) is. V1 (14 CFR 25.107(a)(2)) bounds the controller's CTOC, not
/// this trigger: past V1 the roll continues over an overflyable occupant, but when collision is
/// otherwise certain the pilot rejects anyway (AIM 4-4-1.a — a clearance never authorizes
/// unsafe operation; 14 CFR 91.3(a) — the pilot in command is the final authority as to the
/// operation of the aircraft). Before the roll is underway at all the pilot simply declines the
/// clearance — §3-9-6.a constrains beginning the takeoff roll, and P/CG ABORT terminates a
/// maneuver that has begun — so a blocker at a standstill, or at taxi speed on the first tick of
/// the takeoff phase, draws "unable" and a hold, not an abort.
///
/// Blocking occupants come from <see cref="RunwayOccupancy.Classify"/>: anything OnSurface or
/// Landing always blocks; a Crossing blocks unless projected past the runway holding-position
/// standoff (P/CG CLEAR OF THE RUNWAY) by the time the departure arrives; a preceding Departing
/// aircraft blocks per <see cref="PrecedingDepartureBlock"/> — §3-9-6.a's landmark distances
/// before the roll starts, and once it is underway a projected rendezvous with a leader still
/// on the ground (an opposite-direction roller always); an aircraft past a hold line off the pavement (Fouling) blocks
/// only with some part of it over the pavement; airborne approach traffic
/// (ShortFinal/OnFinal) is the go-around logic's problem. The pilot acts only on an occupant he
/// notices (<see cref="RunwayTrafficNotice"/>), and accepts one turning off that will be clear when
/// he gets there and a departure ahead that already flies away from him; the controller's CTOC and
/// the warning at the start of the roll count every one.
/// Stated simplification: occupants on intersecting runways (§3-9-8) are not considered.
/// <see cref="StopMarginFt"/> stands in for the unmodeled aircraft length: every distance test
/// measures to the occupant's reference point minus that margin, so
/// the roll is judged against its tail, not its GPS antenna.
/// </summary>
internal static class RejectedTakeoff
{
    private static readonly ILogger Log = SimLog.CreateLogger("RejectedTakeoff");

    /// <summary>
    /// Delay between the reject decision and the first braking action, during which the roll
    /// keeps accelerating. Sized from 14 CFR 25.109(a)(2)(iii)'s all-engines accelerate-stop
    /// element — the reg adds a *distance* equivalent to 2 seconds at V1 rather than modeling a
    /// delay; integrating 2 s of continued acceleration instead yields slightly more distance,
    /// i.e. errs conservative. Used in both the prediction and the execution.
    /// </summary>
    public const double ReactionSeconds = 2.0;

    /// <summary>Stop margin (ft) short of the occupant's reference point — a widebody length; the sim has no per-type length model.</summary>
    public const double StopMarginFt = 500.0;

    /// <summary>
    /// Groundspeed (kts) below which the takeoff roll has not meaningfully begun: a blocker found
    /// here is declined ("unable"), not aborted — there is no maneuver to terminate yet.
    /// </summary>
    public const double RollUnderwayMinKts = 5.0;

    /// <summary>
    /// Lateral standoff (ft) from the runway centerline a crossing aircraft must be projected past
    /// to count as clear: the runway holding-position marking datum (P/CG CLEAR OF THE RUNWAY;
    /// hold lines sit roughly this far out at transport airports), not merely the pavement edge —
    /// a fuselage just off the asphalt is not separation.
    /// </summary>
    public const double ClearOfRunwayStandoffFt = 250.0;

    /// <summary>kt·s → ft (a kt²/(kt/s) speed-squared-over-decel quotient is in kt·s).</summary>
    private const double KtSecondsToFt = GeoMath.FeetPerNm / 3600.0;

    /// <summary>
    /// Whether the roll is at or past V1 (<see cref="AircraftPerformance.DecisionSpeed"/>, 14 CFR 25.107(a)(2)), compared in
    /// indicated: the on-ground airspeed field carries groundspeed, so a headwind moves the gate. Past it the aircraft is
    /// committed to the takeoff and a controller's cancellation draws "unable" (7110.65 §3-9-11).
    /// </summary>
    public static bool IsAtOrPastV1(AircraftState aircraft)
    {
        double v1 = AircraftPerformance.DecisionSpeed(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        return GroundFrame.IasForGroundSpeed(aircraft, aircraft.IndicatedAirspeed) >= v1;
    }

    /// <summary>
    /// Before the roll is under way, declines the takeoff when the pilot notices a blocking occupant on the runway ahead; once it is,
    /// rejects it when doctrine says stop. Called from
    /// <see cref="TakeoffPhase"/> each ground-roll tick with the roll clock it has flown so far, and
    /// whether this tick begins the roll; gated by the session setting. Helicopters never auto-reject
    /// (no rolling takeoff, Vr = 0 degenerates the whole decision) and live-traffic shadows are
    /// feed-driven. Returns true when the takeoff phase is over (reject installed or clearance
    /// declined).
    /// </summary>
    public static bool TryTrigger(PhaseContext ctx, double rollElapsedSeconds, bool beginsRoll)
    {
        AircraftState dep = ctx.Aircraft;
        if ((!ctx.AutoRejectTakeoffOnOccupiedRunway) || (ctx.Category == AircraftCategory.Helicopter) || (dep.IsShadow))
        {
            return false;
        }

        bool isBeforeTheRoll = IsBeforeTheRoll(dep, beginsRoll);
        if ((RunwayOf(ctx) is not { } runway) || (NearestNoticed(ctx, runway, isBeforeTheRoll) is not { } blocker))
        {
            return false;
        }

        // The low-speed limit is an indicated airspeed, which taxi speed and a headwind reach with no roll to continue: ask it of a roll only.
        if (!isBeforeTheRoll && !ShouldReject(dep, ctx.Category, blocker.DistanceFt - StopMarginFt))
        {
            return false;
        }

        if (isBeforeTheRoll)
        {
            Decline(ctx, runway, blocker, rollElapsedSeconds);
        }
        else
        {
            Reject(ctx, runway, blocker, rollElapsedSeconds);
        }

        return true;
    }

    private static RunwayInfo? RunwayOf(PhaseContext ctx) => ctx.Aircraft.Phases?.DepartureRunway ?? ctx.Runway;

    /// <summary>
    /// Whether there is no maneuver to abort yet: at a standstill, or on the tick that begins the roll at a speed a rolling line-up taxis at.
    /// A takeoff phase that begins faster than any taxi took over a roll already under way.
    /// </summary>
    private static bool IsBeforeTheRoll(AircraftState dep, bool beginsRoll) =>
        dep.GroundSpeed < (beginsRoll ? RunwayOccupancy.DepartingMinGroundSpeedKts : RollUnderwayMinKts);

    /// <summary>
    /// The pilot declines the clearance and stops where he is lined up (§3-9-6.a is a "does not begin takeoff roll" rule), braking at once. The
    /// clearance is undone as one refused at the bar is, but for the runway: he departs from the one he stands on, whatever his taxi was for.
    /// </summary>
    private static void Decline(PhaseContext ctx, RunwayInfo runway, Blocker blocker, double rollElapsedSeconds)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.RejectedTakeoffDecliningTakeoffClearanceOnRunway(
                ctx.Aircraft.Callsign,
                blocker.Aircraft.Callsign,
                runway.Designator,
                blocker.DistanceFt
            );
        }

        Route(ctx, Pilot.PilotResponder.BuildUnable(ctx.Aircraft, "traffic on the runway"));
        RefusedTakeoff refused = DepartureBarRefusal.WhatItSaid(ctx);
        StopForThePilot(ctx, blocker, RejectedTakeoffPhase.Declining(rollElapsedSeconds));
        DepartureBarRefusal.Undo(ctx, refused, Pilot.RunwaySpawnCall.RunwayOf(ctx.Aircraft) ?? runway);
    }

    /// <summary>
    /// Whether the pilot declined his takeoff clearance lined up (<see cref="Decline"/>) and now stands on the runway he departs from until he is
    /// cleared again. One who gave up a roll has no refusal, and does not wait for a clearance there.
    /// </summary>
    public static bool AwaitsAnotherClearance(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingInPositionPhase)
        && (aircraft.Ground.RefusedTakeoff is not null)
        && GroundWaitChain.StandsStill(aircraft)
        && (Pilot.RunwaySpawnCall.RunwayOf(aircraft) is { } runway)
        && RunwayOccupancy.IsOnPavement(aircraft, runway);

    private static void Reject(PhaseContext ctx, RunwayInfo runway, Blocker blocker, double rollElapsedSeconds)
    {
        AircraftState dep = ctx.Aircraft;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.RejectedTakeoffRejectingTakeoffOnRunwayFt(
                dep.Callsign,
                blocker.Aircraft.Callsign,
                runway.Designator,
                blocker.DistanceFt,
                dep.GroundSpeed
            );
        }

        Route(ctx, Pilot.PilotResponder.BuildRejectingTakeoffTrafficOnRunway(dep));
        StopForThePilot(ctx, blocker, RejectedTakeoffPhase.GivingUp(rollElapsedSeconds, DepartureBarRefusal.WhatItSaid(ctx)));
    }

    private static void StopForThePilot(PhaseContext ctx, Blocker blocker, RejectedTakeoffPhase braking)
    {
        if (Install(ctx, braking) is { } phase)
        {
            phase.AutoTriggered = true;
            WarnIfCannotStopShort(ctx.Aircraft, ctx.Category, blocker.Aircraft, blocker.DistanceFt - StopMarginFt, phase);
        }
    }

    /// <summary>
    /// Tells the controller that the roll begins now with another aircraft on the runway (7110.65 §3-1-3) or without the same runway separation
    /// of §3-9-6, whether or not the pilot notices the other one and whatever the session setting for rejects. The caller asks once, on the
    /// tick the roll begins.
    /// </summary>
    public static void WarnIfRollBeginsUnseparated(PhaseContext ctx)
    {
        AircraftState dep = ctx.Aircraft;
        if (dep.IsShadow || (ctx.ListAircraft is null) || (RunwayOf(ctx) is not { } runway))
        {
            return;
        }

        IReadOnlyList<AircraftState> aircraft = ctx.ListAircraft();
        var roll = new Roll(dep, runway, ctx.GroundLayout, IsBeginning: true);
        if (Nearest(Blockers(aircraft, roll).Concat(NotYetGone(aircraft, roll, ctx.ScenarioElapsedSeconds))) is not { } blocker)
        {
            return;
        }

        string other = blocker.Aircraft.Callsign;
        dep.PendingWarnings.Add($"{dep.Callsign} begins its takeoff roll on runway {runway.Designator} with {other} {WhatIsNotMet(blocker, runway)}");
        Log.RollBeginsUnseparated(dep.Callsign, other, runway.Designator, blocker.DistanceFt);
    }

    private static string WhatIsNotMet(Blocker blocker, RunwayInfo runway)
    {
        const string SeparationNotMet = "same runway separation is not met (7110.65 3-9-6)";
        if (HasLiftedOff(blocker))
        {
            return $"not far enough ahead: {SeparationNotMet}";
        }

        if (blocker.Kind == RunwayUseKind.Landing)
        {
            return $"landing on it: {SeparationNotMet}";
        }

        return LandsOrDepartsOn(blocker, runway) ? $"still on it: {SeparationNotMet}" : "on the runway (7110.65 3-1-3)";
    }

    /// <summary>
    /// An aircraft on the ground that uses <paramref name="runway"/> to take off or has landed on it, rather than to cross or stand on.
    /// </summary>
    private static bool LandsOrDepartsOn(Blocker blocker, RunwayInfo runway)
    {
        AircraftState other = blocker.Aircraft;
        if ((blocker.Kind == RunwayUseKind.Departing) || IsLeavingAsALander(other, runway))
        {
            return true;
        }

        if (other.Phases is not { } phases)
        {
            return (blocker.Kind == RunwayUseKind.OnSurface) && (other.LiveTraffic is { LandedOnRunway: true });
        }

        return phases.RunsOn(runway) && IsTakeoffOrLanding(phases.CurrentPhase);
    }

    /// <summary>A crossing that came to rest with its tail inside the runway's line is leaving it too, but no landing brought it there.</summary>
    private static bool IsLeavingAsALander(AircraftState other, RunwayInfo runway) =>
        RunwayTrafficNotice.IsLeaving(other, runway) && (other.Phases?.CurrentPhase is not HoldingInPositionPhase { EndsBrokenOffFollow: true });

    private static bool IsTakeoffOrLanding(Phase? phase) =>
        phase
            is LineUpPhase
                or LinedUpAndWaitingPhase
                or TakeoffPhase
                or HelicopterTakeoffPhase
                or RejectedTakeoffPhase
                or LandingPhase
                or HelicopterLandingPhase
                or TouchAndGoPhase
                or StopAndGoPhase;

    /// <summary>
    /// Those that keep the roll from beginning though they no longer use the runway by <see cref="RunwayOccupancy.Classify"/>: one that landed
    /// here and is not clear of it (§3-9-6.b), and one that departed here and climbs too close ahead (§3-9-6.a).
    /// </summary>
    private static IEnumerable<Blocker> NotYetGone(IReadOnlyList<AircraftState> aircraft, Roll roll, double nowSeconds)
    {
        foreach (AircraftState other in aircraft.Where(other => !ReferenceEquals(other, roll.Departure)))
        {
            double aheadFt = AheadFt(other, roll);
            if (aheadFt <= 0)
            {
                continue;
            }

            if (HasYetToClear(other, roll))
            {
                yield return new Blocker(other, aheadFt, RunwayUseKind.OnSurface);
            }
            else if (ClimbsTooClose(other, roll, aheadFt, nowSeconds))
            {
                yield return new Blocker(other, aheadFt, RunwayUseKind.Departing);
            }
        }
    }

    /// <summary>
    /// Leaving the runway with its middle on the pavement or, by the layout's hold lines, a part of it past the line, however soon it will be
    /// gone.
    /// </summary>
    private static bool HasYetToClear(AircraftState other, Roll roll) =>
        RunwayTrafficNotice.IsLeaving(other, roll.Runway)
        && (
            RunwayOccupancy.IsOnPavement(other, roll.Runway)
            || (
                (roll.Layout is { } layout)
                && RunwayOccupancy.IsLayoutOf(layout, roll.Runway)
                && RunwayOccupancy.AnyPartPastTheHoldLine(other, roll.Runway, layout)
            )
        );

    /// <summary>
    /// Took off here, is over the runway still and not turned away, and lacks the distance of §3-9-6.a, judged where it will be one reaction
    /// window from now as <see cref="PrecedingDepartureBlock"/> judges a leader.
    /// </summary>
    private static bool ClimbsTooClose(AircraftState other, Roll roll, double aheadFt, double nowSeconds)
    {
        if (!HasDepartedFrom(other, roll.Runway, nowSeconds) || GateTraffic.HasTurnedAway(other, roll.Runway))
        {
            return false;
        }

        double runFt = PrecedingDepartureBlock.ProjectedGroundRunFt(other, ReactionSeconds);
        return !SameRunwaySeparation.DepartureBehindDepartureSatisfied(
            precedingCrossedRunwayEnd: GateTraffic.AlongFt(other.Position, roll.Runway) + runFt >= roll.Runway.PavementLengthFt,
            precedingAirborne: true,
            aheadFt + runFt,
            SameRunwaySeparation.ResolveSrsCategory(other),
            SameRunwaySeparation.ResolveSrsCategory(roll.Departure)
        );
    }

    /// <summary>Its last use of a runway was a takeoff from this end, recently enough that it still climbs out from it.</summary>
    private static bool HasDepartedFrom(AircraftState other, RunwayInfo runway, double nowSeconds) =>
        !other.IsOnGround
        && (other.Phases?.CurrentPhase is not (GoAroundPhase or LowApproachPhase))
        && (other.LastRunwayUse is { AirborneAtSeconds: { } airborneAt, ToCome: null } use)
        && (nowSeconds - airborneAt <= LastRunwayUse.LongestWakeSeconds)
        && NavigationDatabase.AirportIdsMatch(use.AirportId, runway.AirportId)
        && runway.IsActiveEnd(use.Designator);

    private static void Route(PhaseContext ctx, Pilot.PilotSpeechText speech) =>
        Pilot.PilotResponder.RouteByTunedPosition(ctx.Aircraft, Pilot.PilotReportRouting.From(ctx), speech);

    /// <summary>
    /// The nearest aircraft ahead on <paramref name="runway"/> the departure may not roll toward,
    /// with its along-runway distance (ft) from the departure's position. Occupants behind the
    /// departure point (an intersection departure's full-length queue) fall out on the
    /// along-track sign; an opposite-direction aircraft lined up on the far end of the same
    /// pavement correctly blocks.
    /// </summary>
    public static AircraftState? FindBlockingOccupant(
        IReadOnlyList<AircraftState> aircraft,
        AircraftState departure,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        out double distanceFt
    )
    {
        Blocker? nearest = Nearest(Blockers(aircraft, new Roll(departure, runway, layout, IsBeginning: false)));
        distanceFt = nearest?.DistanceFt ?? double.MaxValue;
        return nearest?.Aircraft;
    }

    /// <summary>A departure judged against its runway.</summary>
    /// <param name="Departure">The departure.</param>
    /// <param name="Runway">The runway end it departs from.</param>
    /// <param name="Layout">The airport's ground layout; may be null.</param>
    /// <param name="IsBeginning">Judged for the start of the roll (§3-9-6), whatever its speed, rather than for where it is in the roll.</param>
    private readonly record struct Roll(AircraftState Departure, RunwayInfo Runway, AirportGroundLayout? Layout, bool IsBeginning);

    /// <summary>An aircraft the departure may not roll toward, and its along-runway distance (ft) ahead when the decision bites.</summary>
    private sealed record Blocker(AircraftState Aircraft, double DistanceFt, RunwayUseKind Kind);

    private static Blocker? Nearest(IEnumerable<Blocker> blockers) => blockers.MinBy(blocker => blocker.DistanceFt);

    /// <summary>
    /// The nearest aircraft that blocks and that the pilot notices, less those turning off in time and those that fly away from him.
    /// <paramref name="isBeforeTheRoll"/> judges a leader on the ground for the start of the roll, however fast he taxis out of the line-up.
    /// </summary>
    private static Blocker? NearestNoticed(PhaseContext ctx, RunwayInfo runway, bool isBeforeTheRoll)
    {
        if (ctx.ListAircraft is null)
        {
            return null;
        }

        AircraftState dep = ctx.Aircraft;
        var lookout = new RunwayLookout(dep, dep.Position, runway, ctx.GroundLayout, ctx.Weather);
        return Nearest(
            Blockers(ctx.ListAircraft(), new Roll(dep, runway, ctx.GroundLayout, isBeforeTheRoll))
                .Where(blocker =>
                    !FliesAway(blocker, runway) && !WillHaveTurnedOff(blocker, dep, runway) && RunwayTrafficNotice.Notices(lookout, blocker.Aircraft)
                )
        );
    }

    /// <summary>A departure ahead already in the air, going his way: he goes, and the distance to it is the controller's.</summary>
    private static bool FliesAway(Blocker blocker, RunwayInfo runway) =>
        HasLiftedOff(blocker) && (GeoMath.AbsBearingDifference(blocker.Aircraft.TrueTrack.Degrees, runway.TrueHeading.Degrees) < 90);

    private static bool HasLiftedOff(Blocker blocker) =>
        !blocker.Aircraft.IsOnGround && ((blocker.Kind == RunwayUseKind.Departing) || IsClimbingOut(blocker.Aircraft));

    /// <summary>Live traffic that climbs over the runway, which has no phase to tell its takeoff from a landing.</summary>
    private static bool IsClimbingOut(AircraftState aircraft) =>
        (aircraft.Phases is null) && !aircraft.IsOnGround && (aircraft.VerticalSpeed > RunwayOccupancy.NotClimbingMaxFpm);

    /// <summary>
    /// Turning off the runway, moving, and projected clear of it when the departure gets there: the pilot accepts it. One whose stop keeps its
    /// tail inside the runway's line never is.
    /// </summary>
    private static bool WillHaveTurnedOff(Blocker blocker, AircraftState departure, RunwayInfo runway) =>
        RunwayTrafficNotice.IsTurningOff(blocker.Aircraft, runway)
        && (blocker.Aircraft.Phases?.CurrentPhase is not RunwayExitPhase { StopsTailInsideRunwayLine: true })
        && !GroundWaitChain.StandsStill(blocker.Aircraft)
        && ProjectedClearOfRunway(blocker.Aircraft, runway, ArrivalTimeSeconds(departure, blocker.DistanceFt));

    private static IEnumerable<Blocker> Blockers(IReadOnlyList<AircraftState> aircraft, Roll roll) =>
        aircraft.Where(other => !ReferenceEquals(other, roll.Departure)).Select(other => BlockerOf(other, roll)).OfType<Blocker>();

    private static Blocker? BlockerOf(AircraftState other, Roll roll)
    {
        if (RunwayOccupancy.Classify(other, roll.Runway, roll.Layout) is not { } use)
        {
            return null;
        }

        double aheadFt = AheadFt(other, roll);
        if (aheadFt <= 0)
        {
            return null;
        }

        return Blocks(other, use.Kind, roll, aheadFt, out double distanceFt) ? new Blocker(other, distanceFt, use.Kind) : null;
    }

    private static double AheadFt(AircraftState other, Roll roll) =>
        GeoMath.AlongTrackDistanceNm(other.Position, roll.Departure.Position, roll.Runway.TrueHeading) * GeoMath.FeetPerNm;

    private static bool Blocks(AircraftState other, RunwayUseKind kind, Roll roll, double aheadFt, out double distanceFt)
    {
        // A preceding departure is judged where it will be, not where it is, so it reports the
        // projected distance the reject chain must measure against; every other kind is judged
        // where it sits.
        distanceFt = aheadFt;
        return kind switch
        {
            RunwayUseKind.OnSurface => true,
            RunwayUseKind.Landing when roll.IsBeginning && IsClimbingOut(other) => LeaderBlocks(other, roll, aheadFt, out distanceFt),
            RunwayUseKind.Landing => true,
            RunwayUseKind.Crossing => !ProjectedClearOfRunway(other, roll.Runway, ArrivalTimeSeconds(roll.Departure, aheadFt)),
            RunwayUseKind.Departing => LeaderBlocks(other, roll, aheadFt, out distanceFt),
            // Past the hold line off the pavement: in the departure's path only with a part over the pavement.
            RunwayUseKind.Fouling => RunwayOccupancy.AnyPartOverStrictPavement(
                AircraftBody.Of(other.AircraftType),
                AircraftBody.AllParts,
                (other.Position, other.TrueHeading.Degrees),
                roll.Runway
            ),
            _ => false,
        };
    }

    private static bool LeaderBlocks(AircraftState leader, Roll roll, double aheadFt, out double distanceFt) =>
        roll.IsBeginning
            ? PrecedingDepartureBlock.BlocksTheRollStart(roll.Departure, leader, roll.Runway, aheadFt, out distanceFt)
            : PrecedingDepartureBlock.Blocks(roll.Departure, leader, roll.Runway, aheadFt, out distanceFt);

    /// <summary>
    /// Whether a rolling departure with a blocking occupant <paramref name="effectiveDistanceFt"/>
    /// ahead rejects: always in the low-speed regime; in the high-speed regime (V1 included) only
    /// when the occupant cannot be overflown.
    /// </summary>
    public static bool ShouldReject(AircraftState departure, AircraftCategory cat, double effectiveDistanceFt)
    {
        double ias = GroundFrame.IasForGroundSpeed(departure, departure.IndicatedAirspeed);
        if (ias < CategoryPerformance.LowSpeedRejectThresholdKts(cat))
        {
            return true;
        }

        return !CanOverfly(departure, cat, effectiveDistanceFt);
    }

    /// <summary>
    /// The departure will be past its liftoff point by more than the category's climb margin
    /// before reaching the occupant: the remaining distance to reach Vr (ground frame, along the
    /// roll's spool ramp) plus <see cref="CategoryPerformance.RejectedTakeoffOverflyMarginFt"/>
    /// fits inside <paramref name="effectiveDistanceFt"/>.
    /// </summary>
    public static bool CanOverfly(AircraftState departure, AircraftCategory cat, double effectiveDistanceFt)
    {
        double vr = AircraftPerformance.RotationSpeed(departure.AircraftType, cat);
        var profile = GroundRollProfile.For(departure.AircraftType, cat);
        if ((profile.SteadyRateKtPerSec <= 0) || (vr <= 0))
        {
            return false;
        }

        // Liftoff happens at Vr indicated; the roll integrates groundspeed, so convert the Vr
        // endpoint into the ground frame (TAS at field altitude minus headwind). Both endpoints
        // are placed on the ramp by the speed they represent.
        double gs = departure.GroundSpeed;
        double gsAtVr = Math.Max(gs, WindInterpolator.IasToTas(vr, departure.Altitude) - departure.HeadwindKts);
        double rollElapsed = GroundRollProfile.RollClockSeconds(departure, profile);
        double liftKtSeconds = profile.DistanceKtSecondsAt(profile.TimeAtSpeed(gsAtVr)) - profile.DistanceKtSecondsAt(rollElapsed);
        return ((liftKtSeconds * KtSecondsToFt) + CategoryPerformance.RejectedTakeoffOverflyMarginFt(cat)) <= effectiveDistanceFt;
    }

    /// <summary>
    /// Whether a reject started now stops inside <paramref name="effectiveDistanceFt"/>: the
    /// reaction window's continued acceleration (along the roll's spool ramp) plus the max-effort
    /// braking run (v²/2a).
    /// </summary>
    public static bool CanStopShort(AircraftState departure, AircraftCategory cat, double effectiveDistanceFt) =>
        StoppingDistanceFt(departure, cat, ReactionSeconds) <= effectiveDistanceFt;

    private static double StoppingDistanceFt(AircraftState departure, AircraftCategory cat, double reactionSeconds)
    {
        var profile = GroundRollProfile.For(departure.AircraftType, cat);
        double rollElapsed = GroundRollProfile.RollClockSeconds(departure, profile);
        double gsAfterReaction = profile.SpeedAt(rollElapsed + reactionSeconds);
        double reactionFt = (profile.DistanceKtSecondsAt(rollElapsed + reactionSeconds) - profile.DistanceKtSecondsAt(rollElapsed)) * KtSecondsToFt;
        double decel = Math.Max(CategoryPerformance.RejectedTakeoffDecelRate(cat), 1.0);
        double brakeFt = (gsAfterReaction * gsAfterReaction) / (2.0 * decel) * KtSecondsToFt;
        return reactionFt + brakeFt;
    }

    /// <summary>
    /// Surfaces the outcome the feature exists to prevent: a reject whose predicted stop point
    /// runs past the blocking occupant. Non-blocking — the physics stays honest and the braking
    /// proceeds — but the instructor gets an amber line now and the solo evaluator a Safety
    /// finding (§3-9-6.a) via <see cref="RejectedTakeoffPhase.CannotStopShortOf"/>. A clearance declined before
    /// the roll brakes without a reaction window, and is measured so.
    /// </summary>
    public static void WarnIfCannotStopShort(
        AircraftState departure,
        AircraftCategory cat,
        AircraftState occupant,
        double effectiveDistanceFt,
        RejectedTakeoffPhase phase
    )
    {
        double reactionSeconds = phase.DeclinedBeforeTheRoll ? 0 : ReactionSeconds;
        if (StoppingDistanceFt(departure, cat, reactionSeconds) <= effectiveDistanceFt)
        {
            return;
        }

        phase.CannotStopShortOf = occupant.Callsign;
        string what = phase.DeclinedBeforeTheRoll ? "refuses the takeoff clearance" : "is rejecting the takeoff";
        departure.PendingWarnings.Add($"{departure.Callsign} {what} but cannot stop short of {occupant.Callsign} on the runway (7110.65 3-9-6.a)");
        Log.RejectedTakeoffCannotStopShortOf(departure.Callsign, occupant.Callsign);
    }

    /// <summary>
    /// CTOC support: the blocking occupant ahead that cannot be overflown — the one condition
    /// under which a cancellation at or past V1 is accepted rather than refused with "unable".
    /// Without a world list or a runway there is no occupant to weigh, so the normal past-V1
    /// refusal stands. Outputs the occupant and the margin-adjusted distance so the caller can
    /// run the same cannot-stop-short check the automatic path does.
    /// </summary>
    public static bool TryFindBlockedBeyondOverfly(
        AircraftState departure,
        AircraftCategory cat,
        Commands.DispatchContext ctx,
        out AircraftState? occupant,
        out double effectiveDistanceFt
    )
    {
        occupant = null;
        effectiveDistanceFt = double.MaxValue;
        if (ctx.ListAircraft is null)
        {
            return false;
        }

        RunwayInfo? runway = departure.Phases?.DepartureRunway ?? departure.Phases?.AssignedRunway;
        if (runway is null)
        {
            return false;
        }

        occupant = FindBlockingOccupant(ctx.ListAircraft(), departure, runway, ctx.GroundLayout, out double distanceFt);
        effectiveDistanceFt = distanceFt - StopMarginFt;
        return (occupant is not null) && !CanOverfly(departure, cat, effectiveDistanceFt);
    }

    /// <summary>
    /// Replaces the upcoming phases with the rejected-takeoff braking phase and its terminal
    /// hold: brake on the centerline to a stop, then <see cref="HoldingInPositionPhase"/>
    /// awaiting an ATC instruction (movement on the movement area needs ATC approval,
    /// AIM 4-3-18.a / §3-7-2 — the sim's crew always waits rather than self-vacating). A
    /// standstill (below <see cref="RollUnderwayMinKts"/>) skips the braking phase and holds
    /// where it is. The takeoff clearance is spent either way: a fresh CTO (or LUAW, then CTO)
    /// is required for another attempt. Shared by the automatic trigger and the CTOC handler;
    /// returns the braking phase, or null for the standstill hold. <paramref name="rollElapsedSeconds"/>
    /// is the roll clock of the <see cref="TakeoffPhase"/> being interrupted, carried into the braking
    /// phase so its reaction window keeps accelerating on the same spool ramp the roll was flying.
    /// </summary>
    public static RejectedTakeoffPhase? Install(PhaseContext ctx, double rollElapsedSeconds) =>
        Install(ctx, RejectedTakeoffPhase.GivingUp(rollElapsedSeconds, DepartureBarRefusal.WhatItSaid(ctx)));

    private static RejectedTakeoffPhase? Install(PhaseContext ctx, RejectedTakeoffPhase reject)
    {
        AircraftState dep = ctx.Aircraft;
        if (dep.Phases is null)
        {
            return null;
        }

        dep.Targets.AssignedAltitude = null;
        dep.Targets.TargetSpeed = null;

        if (dep.GroundSpeed < RollUnderwayMinKts)
        {
            dep.IndicatedAirspeed = 0;
            dep.LastRunwayUse = null;
            dep.Phases.ReplaceUpcoming([new HoldingInPositionPhase()]);
            dep.Phases.AdvanceToNext(ctx);
            FlightPhysics.NotifyPhaseAdvanced(dep);
            return null;
        }

        dep.Phases.ReplaceUpcoming([reject, new HoldingInPositionPhase()]);
        dep.Phases.AdvanceToNext(ctx);
        FlightPhysics.NotifyPhaseAdvanced(dep);
        return reject;
    }

    /// <summary>
    /// Seconds for the departure to cover <paramref name="dFt"/> while it keeps accelerating along
    /// the roll's spool ramp: its present groundspeed places it on the ramp, and the ramp's own
    /// distance integral says when the remaining feet are behind it.
    /// </summary>
    private static double ArrivalTimeSeconds(AircraftState departure, double dFt)
    {
        var profile = GroundRollProfile.For(departure.AircraftType, AircraftCategorization.Categorize(departure.AircraftType));
        return profile.TimeToCoverKtSeconds(GroundRollProfile.RollClockSeconds(departure, profile), dFt / KtSecondsToFt);
    }

    /// <summary>
    /// A crossing aircraft projected at its present speed and heading is past the runway
    /// holding-position standoff (<see cref="ClearOfRunwayStandoffFt"/>) by the time the
    /// departure arrives — clear of the runway in the P/CG sense, not merely off the asphalt.
    /// </summary>
    private static bool ProjectedClearOfRunway(AircraftState occupant, RunwayInfo runway, double arrivalSeconds)
    {
        if (double.IsInfinity(arrivalSeconds))
        {
            return false;
        }

        (double Lat, double Lon) projected = GeoMath.ProjectPoint(
            occupant.Position.Lat,
            occupant.Position.Lon,
            occupant.TrueHeading,
            occupant.GroundSpeed * arrivalSeconds / 3600.0
        );
        double lateralFt = GeoMath.DistanceToSegmentFt(
            new LatLon(projected.Lat, projected.Lon),
            new LatLon(runway.Lat1, runway.Lon1),
            new LatLon(runway.Lat2, runway.Lon2)
        );
        return lateralFt > ClearOfRunwayStandoffFt;
    }
}

internal static partial class RejectedTakeoffLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[RejectedTakeoff] {Callsign}: declining takeoff clearance, {Occupant} on runway {Runway} {Distance:F0} ft ahead"
    )]
    internal static partial void RejectedTakeoffDecliningTakeoffClearanceOnRunway(
        this ILogger logger,
        string callsign,
        string occupant,
        string runway,
        double distance
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[RejectedTakeoff] {Callsign}: rejecting takeoff, {Occupant} on runway {Runway} {Distance:F0} ft ahead (gs={Gs:F0} kt)"
    )]
    internal static partial void RejectedTakeoffRejectingTakeoffOnRunwayFt(
        this ILogger logger,
        string callsign,
        string occupant,
        string runway,
        double distance,
        double gs
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[RejectedTakeoff] {Callsign}: roll begins unseparated from {Occupant} on runway {Runway}, {Distance:F0} ft ahead"
    )]
    internal static partial void RollBeginsUnseparated(this ILogger logger, string callsign, string occupant, string runway, double distance);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[RejectedTakeoff] {Callsign}: cannot stop short of {Occupant}")]
    internal static partial void RejectedTakeoffCannotStopShortOf(this ILogger logger, string callsign, string occupant);
}

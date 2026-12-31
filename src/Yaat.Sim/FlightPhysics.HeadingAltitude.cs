using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim;

/// <summary>Turns the aircraft toward its target heading, airborne and on the ground, and flies it to its altitude goal.</summary>
public static partial class FlightPhysics
{
    /// <summary>Constant for bank angle formula: (π/180) × 1.6878 / 32.174 ≈ 0.0009156.</summary>
    private const double BankAngleCoeff = Math.PI / 180.0 * 1.6878 / 32.174;

    /// <summary>
    /// Ground-speed threshold below which a ground aircraft is considered
    /// stationary and cannot rotate. Nosewheel steering requires forward
    /// motion; differential-brake or tiller turns need some thrust overcoming
    /// rolling friction. Helicopters on the ground must be rolling as well —
    /// hover turns only happen in the air. A tight threshold (0.1 kt) avoids
    /// forbidding rotation in the last sliver of a taxi deceleration while
    /// still catching the fully-stopped case that causes stale
    /// <see cref="ControlTargets.TargetTrueHeading"/> values to drift a parked
    /// aircraft's heading.
    /// </summary>
    public const double StationaryGroundSpeedKts = 0.1;

    private static void UpdateHeading(AircraftState aircraft, AircraftCategory cat, double deltaSeconds, TurnModel turnModel)
    {
        bool removingCrab = IsRemovingCrab(aircraft);
        TrueHeading? target = aircraft.Targets.TargetTrueHeading;
        if (target is null)
        {
            aircraft.BankAngle = 0;
            aircraft.AppliedTurnRateDegPerSec = null;
            return;
        }

        if (removingCrab)
        {
            SwingNoseOutOfCrab(aircraft, deltaSeconds, target.Value);
            return;
        }

        if (IsStationaryOnGround(aircraft))
        {
            aircraft.BankAngle = 0;
            aircraft.AppliedTurnRateDegPerSec = null;
            return;
        }

        double goal = target.Value.Degrees;
        if (SteersOnGround(aircraft, cat, turnModel))
        {
            UpdateGroundSteering(aircraft, cat, deltaSeconds, goal);
            return;
        }

        bool ramp = (turnModel == TurnModel.Ramp) && UsesTurnRamp(aircraft, cat);
        TurnToward(aircraft, deltaSeconds, goal, ramp, DefaultTurnLimits(aircraft, cat));
    }

    /// <summary>
    /// Whether the aircraft is on the ground at zero ground speed, where it cannot physically pivot in place: rotation is
    /// rejected even if an upstream phase left a stale target heading — the physics contract is the last line of defence
    /// against "aircraft pirouettes while parked" artifacts. Airborne helicopters at zero ground speed (hover) are
    /// unaffected because IsOnGround is false.
    /// </summary>
    private static bool IsStationaryOnGround(AircraftState aircraft) => aircraft.IsOnGround && (aircraft.GroundSpeed < StationaryGroundSpeedKts);

    /// <summary>
    /// Whether the heading change is nose-wheel steering (<see cref="UpdateGroundSteering"/>): under
    /// <see cref="TurnModel.Ramp"/>, on the ground, and not a helicopter (which pedal-turns instantly on its wheels).
    /// </summary>
    private static bool SteersOnGround(AircraftState aircraft, AircraftCategory cat, TurnModel turnModel) =>
        (turnModel == TurnModel.Ramp) && aircraft.IsOnGround && (cat != AircraftCategory.Helicopter);

    /// <summary>
    /// The full rate (degrees per second) an airborne turn of <paramref name="aircraft"/> flies now: the controller's or the
    /// phase's override (<see cref="ControlTargets.TurnRateOverride"/>), else its type's standard rate.
    /// </summary>
    internal static double TurnRateFor(AircraftState aircraft, AircraftCategory cat) =>
        aircraft.Targets.TurnRateOverride ?? AircraftPerformance.TurnRate(aircraft.AircraftType, cat);

    /// <summary>
    /// The turn limits of every turn but a ramped ground steer: the full rate is the phase's override or the type's
    /// standard rate, and the roll acceleration reaches it in the category's roll-in time.
    /// </summary>
    private static TurnLimits DefaultTurnLimits(AircraftState aircraft, AircraftCategory cat)
    {
        double turnRate = TurnRateFor(aircraft, cat);
        return new TurnLimits(turnRate, turnRate / CategoryPerformance.RollInSeconds(cat));
    }

    /// <summary>Within this many degrees a ground heading counts as written onto its target (floating-point equality).</summary>
    private const double GroundSteerOnTargetDeg = 1e-9;

    /// <summary>
    /// Ground steering under <see cref="TurnModel.Ramp"/> for a non-helicopter rolling on its wheels. At or above
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/> the nose swings through the ramp (<see cref="GroundSteerLimits"/>):
    /// the yaw rate builds, holds and eases out, and passes through zero before it reverses. Below it (a creep) the turn
    /// stays the instant one, at the same ceiling the ramp steers at, and the rate it turned at, signed heading change over
    /// the tick, is written as the applied rate, capped at the rate the ramp can still brake to a stop from in the turn left
    /// after the step (<see cref="BrakableRateDegPerSec"/>), so the ramp takes over from a rate it can stop within the
    /// remaining turn once the aircraft speeds up rather than carrying the nose past the target. A heading already on the
    /// target (within <see cref="GroundSteerOnTargetDeg"/>, a pose written onto it) while more than one tick's rate step is
    /// still on is finished as it stands: the heading is not moved, so a pose a ground navigator wrote this tick is never
    /// pushed past its target, and the rate bleeds toward zero by one rate step a tick (never past it), so a stale rate
    /// never seeds the next turn. The tolerance is far inside <see cref="RampFinishDeg"/> on purpose: the ramp's own
    /// roll-out comes within that with more than a step still on, and must keep easing out rather than freeze there.
    /// </summary>
    private static void UpdateGroundSteering(AircraftState aircraft, AircraftCategory cat, double deltaSeconds, double goal)
    {
        TurnLimits limits = GroundSteerLimits(aircraft, cat);
        if (aircraft.GroundSpeed < CategoryPerformance.SlowTurnSpeedKts)
        {
            double before = aircraft.TrueHeading.Degrees;
            TurnToward(aircraft, deltaSeconds, goal, ramp: false, limits);
            double step = NormalizeAngle(aircraft.TrueHeading.Degrees - before);
            aircraft.AppliedTurnRateDegPerSec = CreepAppliedRateDegPerSec(step, goal - aircraft.TrueHeading.Degrees, deltaSeconds, limits);
            return;
        }

        bool onTarget = Math.Abs(NormalizeAngle(goal - aircraft.TrueHeading.Degrees)) < GroundSteerOnTargetDeg;
        double carried = aircraft.AppliedTurnRateDegPerSec ?? 0;
        double rateStep = limits.RollAccelDegPerSec2 * deltaSeconds;
        if (onTarget && (Math.Abs(carried) > rateStep))
        {
            aircraft.AppliedTurnRateDegPerSec = carried - (Math.Sign(carried) * rateStep);
            return;
        }

        TurnToward(aircraft, deltaSeconds, goal, ramp: true, limits);
    }

    /// <summary>
    /// The rate a creep turn records: the signed heading change over the tick (<paramref name="stepDeg"/>), capped at the
    /// ramp's discrete braking rate for the turn still left after the step, so the ramp that takes over above
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/> can brake to a stop within the turn instead of swinging past it.
    /// The turn still left is measured along the step's direction, so a turn ordered the long way round (a preferred turn
    /// direction) is not capped by the short way's smaller remainder.
    /// </summary>
    /// <param name="stepDeg">The signed heading change the creep turn made this tick.</param>
    /// <param name="remainingDeg">The signed remaining heading change after the step.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <param name="limits">The ground steer's rate limits.</param>
    /// <returns>The signed rate written as the applied rate, deg/s.</returns>
    private static double CreepAppliedRateDegPerSec(double stepDeg, double remainingDeg, double deltaSeconds, TurnLimits limits)
    {
        double signedRemaining = NormalizeAngle(remainingDeg);
        double remaining = ((stepDeg * signedRemaining) < 0) ? (360.0 - Math.Abs(signedRemaining)) : Math.Abs(signedRemaining);
        double brakable = Math.Max(0, BrakableRateDegPerSec(remaining, limits.RollAccelDegPerSec2, deltaSeconds));
        return Math.Sign(stepDeg) * Math.Min(Math.Abs(stepDeg) / deltaSeconds, brakable);
    }

    /// <summary>
    /// A ground steer's limits: the full rate is <see cref="CategoryPerformance.GroundSteerRateCeilingDegPerSec"/> (the
    /// phase's override or the category ceiling, capped by lateral acceleration and by v/R at the ground speed), and the yaw
    /// acceleration reaches the category's <see cref="CategoryPerformance.GroundTurnRate"/> in
    /// <see cref="CategoryPerformance.GroundSteerRampSeconds"/>.
    /// </summary>
    private static TurnLimits GroundSteerLimits(AircraftState aircraft, AircraftCategory cat)
    {
        double maxRate = CategoryPerformance.GroundSteerRateCeilingDegPerSec(
            cat,
            aircraft.AircraftType,
            aircraft.GroundSpeed,
            aircraft.Targets.TurnRateOverride
        );
        return new TurnLimits(maxRate, CategoryPerformance.GroundTurnRate(cat) / CategoryPerformance.GroundSteerRampSeconds(cat));
    }

    /// <summary>
    /// One tick of a turn toward <paramref name="goal"/>: the snap when the turn is finished, otherwise a ramped or an
    /// instant step within <paramref name="limits"/>.
    /// </summary>
    private static void TurnToward(AircraftState aircraft, double deltaSeconds, double goal, bool ramp, TurnLimits limits)
    {
        double diff = NormalizeAngle(goal - aircraft.TrueHeading.Degrees);
        if (IsTurnFinished(aircraft, diff, ramp, limits.RollAccelDegPerSec2 * deltaSeconds))
        {
            SnapToTarget(aircraft, goal, ramp);
            return;
        }

        if (ramp)
        {
            ApplyRampedTurn(aircraft, deltaSeconds, RampErrorDeg(aircraft, diff), goal, limits);
            return;
        }

        ApplyInstantTurn(aircraft, deltaSeconds, diff, limits.MaxRateDegPerSec);
    }

    /// <summary>
    /// A turn's rate limits: the full rate (the type's standard rate or the phase's override) and, under the ramp, the roll
    /// acceleration that reaches it in the category's roll-in time.
    /// </summary>
    private readonly record struct TurnLimits(double MaxRateDegPerSec, double RollAccelDegPerSec2);

    /// <summary>
    /// Heading reached: on the target, no turn direction bias (the assigned heading stays, so it persists in the UI and the
    /// autopilot until the controller issues a new instruction), wings level, and under the ramp a zero applied rate.
    /// </summary>
    private static void SnapToTarget(AircraftState aircraft, double goal, bool ramp)
    {
        aircraft.TrueHeading = new TrueHeading(goal);
        aircraft.Targets.PreferredTurnDirection = null;
        aircraft.BankAngle = 0;
        aircraft.AppliedTurnRateDegPerSec = ramp ? 0 : null;
    }

    /// <summary>
    /// One tick of an instant-rate turn: the full rate from the first tick, the last step clipped to the remaining
    /// difference, and the bank of the full rate.
    /// </summary>
    private static void ApplyInstantTurn(AircraftState aircraft, double deltaSeconds, double diff, double turnRate)
    {
        aircraft.AppliedTurnRateDegPerSec = null;
        double maxTurn = turnRate * deltaSeconds;

        double direction = ResolveDirection(diff, aircraft.Targets.PreferredTurnDirection);

        double turnAmount = Math.Min(Math.Abs(diff), maxTurn) * direction;

        aircraft.TrueHeading = new TrueHeading(aircraft.TrueHeading.Degrees + turnAmount);

        // Compute bank angle: atan(TAS_kts × turnRate_deg/s × coeff)
        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double bankMag = Math.Atan(tasKts * turnRate * BankAngleCoeff) * (180.0 / Math.PI);
        aircraft.BankAngle = bankMag * direction;
    }

    /// <summary>Within this many degrees of the target, a ramped turn whose rate has eased out snaps onto the target.</summary>
    private const double RampFinishDeg = 0.1;

    /// <summary>
    /// Whether the turn ends this tick with a snap onto the target. The instant model snaps within
    /// <see cref="HeadingSnapDeg"/>; a ramped turn keeps rolling out until it is within <see cref="RampFinishDeg"/> and its
    /// applied rate is at most one tick's roll step (<paramref name="maxRateStep"/>), so the wings are level at the target.
    /// </summary>
    private static bool IsTurnFinished(AircraftState aircraft, double diff, bool ramp, double maxRateStep)
    {
        if (!ramp)
        {
            return Math.Abs(diff) < HeadingSnapDeg;
        }

        return (Math.Abs(diff) < RampFinishDeg) && (Math.Abs(aircraft.AppliedTurnRateDegPerSec ?? 0) <= maxRateStep);
    }

    /// <summary>
    /// The signed remaining heading change a ramped turn steers by: the long way round when the resolved direction says so
    /// (a preferred turn direction), otherwise the short difference itself. Within <see cref="HeadingSnapDeg"/> the
    /// preferred direction is spent and cleared, so a rolling-out turn settling onto its target, or a target moving back
    /// across the heading, never sets off round the circle.
    /// </summary>
    private static double RampErrorDeg(AircraftState aircraft, double diff)
    {
        if (Math.Abs(diff) < HeadingSnapDeg)
        {
            aircraft.Targets.PreferredTurnDirection = null;
        }

        double direction = ResolveDirection(diff, aircraft.Targets.PreferredTurnDirection);
        bool longWay = (direction * diff) < 0;
        return longWay ? direction * (360.0 - Math.Abs(diff)) : diff;
    }

    /// <summary>
    /// Whether an airborne aircraft's heading change rolls in and out under <see cref="TurnModel.Ramp"/>: not a helicopter
    /// below <see cref="CategoryPerformance.HelicopterInstantTurnBelowIndicatedAirspeedKts"/> (hovering, air-taxiing or
    /// slow, where the turn is a yaw rather than a banked turn). On the ground it is false: a non-helicopter's nose-wheel
    /// steering ramps in <see cref="UpdateGroundSteering"/>, and a helicopter on its wheels pedal-turns instantly.
    /// </summary>
    private static bool UsesTurnRamp(AircraftState aircraft, AircraftCategory cat)
    {
        if (aircraft.IsOnGround)
        {
            return false;
        }

        return (cat != AircraftCategory.Helicopter)
            || (aircraft.IndicatedAirspeed >= CategoryPerformance.HelicopterInstantTurnBelowIndicatedAirspeedKts);
    }

    /// <summary>
    /// One tick of a ramped turn. The commanded rate is the full rate, or less near the target on the discrete braking law
    /// sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2, which accounts for the heading the aircraft moves
    /// within the tick, so it arrives with at most one roll step (alpha * dt) of rate left. The applied rate steps toward the
    /// command by at most alpha * dt, so a reversal passes through zero rate, and the bank follows the applied rate. A step
    /// that would pass the target lands exactly on it once the rate is down to one roll step; with more rate on (a target
    /// inside the braking distance), the aircraft rolls out past the target and the law brings it back, never holding the
    /// heading while banked.
    /// </summary>
    /// <param name="errDeg">The signed remaining heading change, positive right, on the side the turn is going.</param>
    private static void ApplyRampedTurn(AircraftState aircraft, double deltaSeconds, double errDeg, double goal, TurnLimits limits)
    {
        double remaining = Math.Abs(errDeg);
        double sign = Math.Sign(errDeg);
        double maxStep = limits.RollAccelDegPerSec2 * deltaSeconds;
        double applied = StepRampedRate(
            aircraft.AppliedTurnRateDegPerSec ?? 0,
            errDeg,
            limits.MaxRateDegPerSec,
            limits.RollAccelDegPerSec2,
            deltaSeconds
        );

        double turn = applied * deltaSeconds;
        bool reachesTarget = (Math.Abs(turn) >= remaining) && ((turn * sign) >= 0);
        aircraft.TrueHeading =
            (reachesTarget && (Math.Abs(applied) <= maxStep)) ? new TrueHeading(goal) : new TrueHeading(aircraft.TrueHeading.Degrees + turn);
        aircraft.AppliedTurnRateDegPerSec = applied;

        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        aircraft.BankAngle = Math.Atan(tasKts * applied * BankAngleCoeff) * (180.0 / Math.PI);
    }

    /// <summary>
    /// The ramp's rate law, shared by the airborne roll-in and ground steering: the commanded rate is
    /// <paramref name="maxRateDegPerSec"/>, or less near the target on the discrete braking law
    /// sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2, and the applied rate steps from
    /// <paramref name="appliedDegPerSec"/> toward it by at most alpha * dt, so a reversal passes through zero.
    /// </summary>
    /// <param name="appliedDegPerSec">The signed rate on now, deg/s.</param>
    /// <param name="errDeg">The signed remaining heading change, positive right.</param>
    /// <param name="maxRateDegPerSec">The full rate the turn may reach.</param>
    /// <param name="accelDegPerSec2">The rate acceleration alpha.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <returns>The signed rate applied this tick, deg/s.</returns>
    internal static double StepRampedRate(
        double appliedDegPerSec,
        double errDeg,
        double maxRateDegPerSec,
        double accelDegPerSec2,
        double deltaSeconds
    )
    {
        double remaining = Math.Abs(errDeg);
        double sign = Math.Sign(errDeg);
        double maxStep = accelDegPerSec2 * deltaSeconds;
        double brakingRate = BrakableRateDegPerSec(remaining, accelDegPerSec2, deltaSeconds);
        double commanded = sign * Math.Min(maxRateDegPerSec, brakingRate);

        double step = commanded - appliedDegPerSec;
        return Math.Abs(step) <= maxStep ? commanded : appliedDegPerSec + (Math.Sign(step) * maxStep);
    }

    /// <summary>
    /// The fastest rate the ramp can still brake to a stop from within <paramref name="remainingDeg"/>, on the discrete law
    /// it commands by: sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2.
    /// </summary>
    /// <param name="remainingDeg">The remaining heading change, deg.</param>
    /// <param name="accelDegPerSec2">The rate acceleration alpha, deg/s^2.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <returns>The brakable rate, deg/s, zero at a remaining turn of zero.</returns>
    private static double BrakableRateDegPerSec(double remainingDeg, double accelDegPerSec2, double deltaSeconds)
    {
        double maxStep = accelDegPerSec2 * deltaSeconds;
        return Math.Sqrt((2.0 * accelDegPerSec2 * remainingDeg) + (maxStep * maxStep / 4.0)) - (maxStep / 2.0);
    }

    private static void UpdateAltitude(AircraftState aircraft, AircraftCategory cat, double deltaSeconds)
    {
        if (aircraft.IsOnGround)
        {
            aircraft.VerticalSpeed = 0;
            return;
        }

        double? target = ResolveAltitudeGoal(aircraft);
        if (target is null)
        {
            aircraft.VerticalSpeed = 0;
            return;
        }

        double current = aircraft.Altitude;
        double clearedGoal = target.Value;
        (double rate, bool profileRate) = BaseVerticalRate(aircraft, cat, climbing: clearedGoal > current);

        // 14 CFR 91.117(a) backstop: an aircraft too fast to slow to 250 by 10,000 ft levels there until it has. The
        // hold is derived every tick and changes no stored target, so the cleared descent resumes on its own.
        bool heldForSpeed = HoldsAtTenThousandForSpeed(aircraft, cat, clearedGoal, rate);
        LogSpeedHoldRelease(aircraft, clearedGoal, heldForSpeed);
        double goal = CeilingClimbGoal(aircraft, heldForSpeed ? Math.Max(clearedGoal, TenThousandFt) : clearedGoal, out bool clamped);
        double diff = goal - current;

        if (Math.Abs(diff) < AltitudeSnapFt)
        {
            LevelAtGoal(aircraft, goal, heldForSpeed, clamped);
            return;
        }

        bool climbing = diff > 0;

        // AIM 4-4-10.d: fly the optimum rate to 1,000 ft above/below the assigned altitude,
        // "and then attempt to descend or climb at a rate of between 500 and 1,500 fpm until
        // the assigned altitude is reached." Taper proportionally to the remaining altitude
        // (1,500 fpm entering the band, floored at 500) so the Mode C readout winds down
        // instead of cutting from full rate to level in one tick. Scoped to free flight
        // leveling at an assigned altitude: never raises an already gentle rate, and never
        // reinterprets a phase's vertical path — approach/landing phases fly segments in the
        // last 1,000 ft AGL that must not be flattened (a tapered short final floats the
        // touchdown hundreds of feet long).
        if (profileRate && (aircraft.Phases?.CurrentPhase is null) && Math.Abs(diff) < LevelOffBandFt)
        {
            rate = Math.Min(rate, Math.Max(LevelOffMinFpm, Math.Abs(diff) * (LevelOffMaxFpm / LevelOffBandFt)));
        }

        double feetPerSec = rate / 60.0;
        double maxChange = feetPerSec * deltaSeconds;
        double change = Math.Min(Math.Abs(diff), maxChange);

        if (climbing)
        {
            aircraft.Altitude += change;
            aircraft.VerticalSpeed = rate;
        }
        else
        {
            // A planner's level hold flies a zero rate toward a lower target: it reads 0, never -0
            aircraft.Altitude -= change;
            aircraft.VerticalSpeed = (rate > 0) ? -rate : 0;
        }
    }

    /// <summary>
    /// The climb goal a decaying type (<see cref="AircraftPerformance.DecaysToCeiling(string)"/>) can reach: a goal above its service
    /// ceiling is clamped to the ceiling (or to the present altitude when already above it), the stored targets left as they
    /// are. <paramref name="clamped"/> is true when the goal was clamped.
    /// </summary>
    private static double CeilingClimbGoal(AircraftState aircraft, double goal, out bool clamped)
    {
        clamped = false;
        if ((goal <= aircraft.Altitude) || (AircraftPerformance.DecayingCeilingFt(aircraft.AircraftType) is not { } ceilingFt))
        {
            return goal;
        }

        double cap = Math.Max(ceilingFt, aircraft.Altitude);
        clamped = goal > cap;
        return clamped ? cap : goal;
    }

    /// <summary>
    /// Levels the aircraft at <paramref name="goal"/>. Reaching a cleared altitude ends the altitude change (the target, the
    /// commanded rate and expedite are cleared); a 10,000 ft speed hold or a goal clamped at the type's ceiling keeps them, so
    /// the clearance the aircraft could not yet reach still stands.
    /// </summary>
    private static void LevelAtGoal(AircraftState aircraft, double goal, bool heldForSpeed, bool clamped)
    {
        if (heldForSpeed)
        {
            LevelAtTenThousandForSpeed(aircraft, goal);
            return;
        }

        aircraft.Altitude = goal;
        aircraft.VerticalSpeed = 0;
        if (clamped)
        {
            return;
        }

        aircraft.Targets.TargetAltitude = null;
        aircraft.Targets.DesiredVerticalRate = null;
        aircraft.Procedure.IsExpediting = false;
    }

    /// <summary>
    /// The vertical rate (fpm, unsigned) <see cref="UpdateAltitude"/> flies before the level-off taper, and whether it is
    /// the type's profile rate. A phase (or the instructor) owns DesiredVerticalRate; the step climb/descent planners own
    /// PlannedVerticalRate, which is recomputed every tick and only exists while a constrained fix is still in the route.
    /// A phase's rate wins when both are set.
    /// </summary>
    private static (double Rate, bool ProfileRate) BaseVerticalRate(AircraftState aircraft, AircraftCategory cat, bool climbing)
    {
        double? commanded = aircraft.Targets.DesiredVerticalRate ?? aircraft.Targets.PlannedVerticalRate;
        if (commanded is { } desired)
        {
            // 7110.65 §4-5-7 NOTE 4: "'Expedite' is not to be used in lieu of appropriate
            // restrictions." A phase-commanded rate (a glidepath) and a planner-commanded rate (a
            // computed crossing-restriction rate) ARE the appropriate restriction — both are flown
            // verbatim and expedite never scales either, though a decaying type climbs no faster than it can.
            return (CommandedRate(aircraft, cat, desired, climbing), false);
        }

        double rate = climbing
            ? AircraftPerformance.ClimbRate(aircraft.AircraftType, cat, aircraft.Altitude)
            : AircraftPerformance.DescentRate(aircraft.AircraftType, cat, aircraft.Altitude);

        if (aircraft.Procedure.IsExpediting)
        {
            rate = CategoryPerformance.ExpediteVerticalRate(cat, rate, climbing);
        }
        else if (!climbing && (aircraft.Phases?.CurrentPhase is not (FinalApproachPhase or LandingPhase)))
        {
            // A profile-rate descent flies no steeper than the normal descent angle; expedite scales the uncapped rate, and
            // the final approach and landing phases' profile-rate segments (the glidepath and flare) are their own
            rate = Math.Min(rate, DescentAngleCapFpm(aircraft, cat, maxAngle: false));
        }

        return (rate, true);
    }

    /// <summary>
    /// The commanded rate's magnitude; climbing, a decaying type (<see cref="AircraftPerformance.DecaysToCeiling(string)"/>) flies no
    /// faster than its profile rate at its present altitude times <see cref="AircraftPerformance.DecayingClimbRateHeadroom"/>.
    /// </summary>
    private static double CommandedRate(AircraftState aircraft, AircraftCategory cat, double desired, bool climbing)
    {
        double rate = Math.Abs(desired);
        if (!climbing || !AircraftPerformance.DecaysToCeiling(aircraft.AircraftType))
        {
            return rate;
        }

        double ableFpm = AircraftPerformance.ClimbRate(aircraft.AircraftType, cat, aircraft.Altitude) * AircraftPerformance.DecayingClimbRateHeadroom;
        return Math.Min(rate, ableFpm);
    }

    /// <summary>
    /// True when the aircraft levels at 10,000 ft this tick to slow to 250 KIAS before descending through it (14 CFR
    /// 91.117(a)): it is at or above 10,000 ft, cleared below it, the descent band applies
    /// (<see cref="DescentSpeedLimitBandApplies"/>), it is faster than its release speed (<see cref="SpeedHoldReleaseKts"/>),
    /// and even full deceleration at <paramref name="rateFpm"/> cannot reach the cap by 10,000 ft. An aircraft already level
    /// at 10,000 ft stays held until it has slowed. <paramref name="rateFpm"/> is the rate flown toward the cleared goal
    /// before any taper (<see cref="BaseVerticalRate"/>), the same rate the cap's lead judges by, so the hold's own level-off
    /// does not feed back into either.
    /// </summary>
    private static bool HoldsAtTenThousandForSpeed(AircraftState aircraft, AircraftCategory cat, double clearedGoal, double rateFpm)
    {
        if (
            (aircraft.Altitude < TenThousandFt)
            || (clearedGoal >= TenThousandFt)
            || (aircraft.IndicatedAirspeed <= SpeedHoldReleaseKts(aircraft))
            || !DescentSpeedLimitBandApplies(aircraft)
        )
        {
            return false;
        }

        double aboveFt = aircraft.Altitude - TenThousandFt;
        if (aboveFt <= AltitudeSnapFt)
        {
            return true;
        }

        double fullDecelSeconds =
            (aircraft.IndicatedAirspeed - DescentBandCapKts(aircraft)) / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
        return (rateFpm > 0) && (aboveFt / (rateFpm / 60.0) < fullDecelSeconds);
    }

    /// <summary>Levels the aircraft at 10,000 ft for <see cref="HoldsAtTenThousandForSpeed"/>, keeping every cleared target.</summary>
    private static void LevelAtTenThousandForSpeed(AircraftState aircraft, double goal)
    {
        if (aircraft.VerticalSpeed != 0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LevellingAtFtUntilSlowedTo(
                    aircraft.Callsign,
                    goal,
                    SpeedHoldReleaseKts(aircraft),
                    aircraft.IndicatedAirspeed,
                    aircraft.VerticalSpeed
                );
            }
        }

        aircraft.Altitude = goal;
        aircraft.VerticalSpeed = 0;
    }

    /// <summary>Logs the tick an aircraft level at 10,000 ft and cleared below it continues its descent.</summary>
    private static void LogSpeedHoldRelease(AircraftState aircraft, double clearedGoal, bool heldForSpeed)
    {
        if (
            !heldForSpeed
            && (clearedGoal < TenThousandFt)
            && (aircraft.VerticalSpeed == 0)
            && (Math.Abs(aircraft.Altitude - TenThousandFt) < AltitudeSnapFt)
        )
        {
            Log.DescendingBelowFtToFtAt(aircraft.Callsign, aircraft.Altitude, clearedGoal, aircraft.IndicatedAirspeed);
        }
    }

    /// <summary>
    /// The altitude <see cref="UpdateAltitude"/> is currently flying toward, folding the VFR
    /// floor/ceiling band and the circuit's "at or above" floor (<see cref="Phases.PhaseList.PatternAltitudeFloorFt"/>) into
    /// <see cref="ControlTargets.TargetAltitude"/>. Null means the
    /// aircraft is level and has nowhere to go — which is why command handlers gate on this
    /// rather than on <c>TargetAltitude</c> alone.
    /// </summary>
    internal static double? ResolveAltitudeGoal(AircraftState aircraft)
    {
        double? goal = aircraft.Targets.TargetAltitude;
        if (aircraft.Targets.AltitudeFloor is { } floor)
        {
            goal = goal is null ? (aircraft.Altitude < floor - AltitudeSnapFt ? floor : null) : Math.Max(goal.Value, floor);
        }

        goal = Phases.Pattern.PatternAltitudeFloor.FoldIntoGoal(goal, aircraft.Altitude, aircraft.Phases, AltitudeSnapFt);

        if (aircraft.Targets.AltitudeCeiling is { } ceiling)
        {
            goal = goal is null ? (aircraft.Altitude > ceiling + AltitudeSnapFt ? ceiling : null) : Math.Min(goal.Value, ceiling);
        }

        return goal;
    }
}

internal static partial class FlightPhysicsHeadingAltitudeLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: levelling at {Altitude:F0} ft until slowed to {Release} KIAS (IAS {Ias:F1}, was {Rate:F0} fpm)"
    )]
    internal static partial void LevellingAtFtUntilSlowedTo(
        this ILogger logger,
        string callsign,
        double altitude,
        double release,
        double ias,
        double rate
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: descending below {Altitude:F0} ft to {Goal:F0} ft at IAS {Ias:F1}")]
    internal static partial void DescendingBelowFtToFtAt(this ILogger logger, string callsign, double altitude, double goal, double ias);
}

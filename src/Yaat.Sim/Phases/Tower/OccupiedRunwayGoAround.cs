using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Pilot-initiated go-around for an arrival on short final whose runway is occupied. AIM 5-2-5.i: "never land on a
/// runway that is occupied by another aircraft, even if a landing clearance was issued"; AIM 5-5-5.a.1(b)/a.2: the
/// pilot goes around when a safe landing is not possible and says why. The trigger is the tower's own unit —
/// seconds to the landing threshold (§3-9-6, §3-9-7 are written in time) — so a 70-kt trainer and a 140-kt jet get
/// the same decision window (about 235 ft AGL for the trainer, 420 ft for the jet on a 3° path).
///
/// §3-10-3 is a "does not cross the landing threshold until" rule, so the occupant is judged where it will be when the
/// arrival reaches the threshold (present ground speed held), and the exception that applies depends on what the
/// occupant did on this runway: landed here → a.1 (landmark distance, none when either aircraft is Category III);
/// departed here → a.2 (airborne, or still rolling and projected past the landmark); a crossing under way → judged by the
/// go-around band, below; anything else on the pavement (lined up,
/// holding in position, parked) has no exception at any distance. An aircraft past a hold line off the pavement
/// (<see cref="RunwayUseKind.Fouling"/>) counts only with a part inside <see cref="GoAroundEdgeBandFt"/> of the centreline,
/// where a pilot on short final sees it in the landing corridor; a smaller overrun is the controller's advisory to give.
/// A crossing of this runway under way (<see cref="CrossingRunwayPhase"/>, on the pavement or a fouler past the far marking) is
/// judged the same way, by what the pilot sees: it blocks until its tail is projected out of that band before the threshold
/// (<see cref="SecondsToClearAcross"/>), whatever its taxi route's stop beyond the band; the controller-side runway safety advisor
/// still flags such a stop as not clear of the runway. A crossing that is held, yielding, stopped, routed to stop inside the
/// band, or commanded to a stop, blocks from <see cref="DecisionWindowSeconds"/>; one that is moving but projected clear only after
/// the threshold is watched until <see cref="MovingOccupantCommitSeconds"/> before the go-around is committed. The same late commit
/// covers every moving occupant that blocks only by its projection (<see cref="BlocksOnlyByProjection"/>): a landing leader rolling
/// out or still in its flare over the runway, and a departure rolling or airborne. Lined-up, holding, stopped, held, yielding or
/// commanded-to-stop occupants, a landed aircraft past its hold line (<see cref="RunwayUseKind.Fouling"/>), a rejected takeoff and a
/// rotorcraft still block from <see cref="DecisionWindowSeconds"/>.
/// Simplifications, stated: a.1's exception is a daytime rule and the sim has no clock; of intersecting runways (§3-10-4)
/// only a departure rolling across is judged (a.1, <see cref="CrossingDepartureBlocker"/>); a rollout is projected at constant
/// speed; an altitude-restricted low approach (§3-10-10) is not exempted because the sim's low approach is flown well below the
/// 500 ft that paragraph requires; there is no balked landing from the flare (the window closes at threshold-crossing height).
/// The solo evaluator's runway-user finding uses the pavement-edge crossing projection (<see cref="CrossingFarBar"/>,
/// <see cref="SecondsToCrossingClear"/>) and shares the occupant wording (<see cref="DescribeUse"/>).
/// </summary>
public static class OccupiedRunwayGoAround
{
    private static readonly ILogger Log = SimLog.CreateLogger("OccupiedRunwayGoAround");

    /// <summary>Decision window: the pilot commits to going around inside this many seconds from the threshold.</summary>
    public const double DecisionWindowSeconds = 30.0;

    /// <summary>
    /// Commit point (s to the threshold) for every moving occupant that blocks only by its projection — a crosser projected out of
    /// the runway's go-around band only after the threshold, a landed leader rolling out, a departure rolling or airborne
    /// (<see cref="BlocksOnlyByProjection"/>): the pilot keeps watching it from <see cref="DecisionWindowSeconds"/> and goes around only when the
    /// prediction still fails this close in (or the arrival is about to pass <see cref="MinimumAglFt"/>). A judgement call by the
    /// owner (YAAT-3335): the FAA publications give no decision point, and the FAA's runway separation tests are judged at the
    /// landing threshold (7110.65 3-10-3.a, the landing-threshold test for a.1 and a.2; 3-7-2.g.2(a), crossings). A departure ahead
    /// is the traffic 3-10-6.a's "Traffic will depart prior to your arrival" anticipates, and 3-10-5.e.1 has it start its takeoff
    /// roll toward that separation, so a moving one is watched the same way.
    /// </summary>
    public const double MovingOccupantCommitSeconds = 15.0;

    /// <summary>Below threshold-crossing height the aircraft is landing; it no longer goes around for traffic.</summary>
    public const double MinimumAglFt = RunwayOccupancy.LandingAglCeilingFt;

    /// <summary>
    /// Go-around edge band (ft from the centreline) of a runway under 75 ft wide: the runway safety area half-width of a small
    /// A/B-I runway (AC 150/5300-13B; not in the local FAA files, owner to confirm against AC 150/5300-13B).
    /// </summary>
    public const double SmallRunwayEdgeBandFt = 60.0;

    /// <summary>
    /// Go-around edge band (ft from the centreline) of a runway 75–99 ft wide: the runway safety area half-width of a B-II runway
    /// (AC 150/5300-13B; not in the local FAA files, owner to confirm against AC 150/5300-13B).
    /// </summary>
    public const double MediumRunwayEdgeBandFt = 75.0;

    /// <summary>
    /// Go-around edge band (ft from the centreline) of a runway 100 ft wide or more: the A/B-III runway safety area half-width,
    /// used for every runway that wide as a band a crew on short final can see, because a C/D runway safety area (250 ft
    /// half-width) reaches the standard hold line (AC 150/5300-13B; not in the local FAA files, owner to confirm against
    /// AC 150/5300-13B).
    /// </summary>
    public const double LargeRunwayEdgeBandFt = 150.0;

    /// <summary>
    /// How far (ft) inside the runway's authored hold line the edge band stops at most, so a runway whose hold line is closer than
    /// its safety area still leaves an advisory-only band past the line.
    /// </summary>
    public const double EdgeBandHoldLineMarginFt = 25.0;

    /// <summary>
    /// Measured ground acceleration (kt/s) at or below which a departure on the ground is rejecting its takeoff: braking, not a
    /// roll to project. Margin enough that sample noise or a coasting shadow is not read as a rejection.
    /// </summary>
    private const double RejectingTakeoffDecelKtPerSec = -1.0;

    /// <summary>How far ahead (ft) a crosser's heading is probed for the rate it closes on the far pavement edge.</summary>
    private const double CrossingHeadingProbeFt = 10.0;

    /// <summary>
    /// What an occupant's §3-10-3 judgement is made against: the landing threshold, the runway's end beyond it (ft), the ground layout
    /// of the runway's airport (null for none), the arrival's SRS category and its seconds to the threshold.
    /// </summary>
    private readonly record struct LandingJudgement(
        LatLon Threshold,
        double EndFt,
        AirportGroundLayout? Layout,
        SrsCategory ArrivalCategory,
        double SecondsToThreshold
    );

    /// <summary>
    /// The occupant that refuses the arrival its threshold crossing, with the §3-10-3 branch that refused it —
    /// "landing rollout, 4,700 ft down, not clear in 30 s" — for the terminal line. The pilot's transmission stays
    /// the generic "going around, traffic on the runway" (a pilot does not read out the blocker's callsign), so this
    /// is the only place the instructor is told which aircraft it was.
    /// </summary>
    public sealed record BlockingOccupant(AircraftState Aircraft, string Reason)
    {
        /// <summary>
        /// The occupant is moving and only its projection fails: the go-around is committed at
        /// <see cref="MovingOccupantCommitSeconds"/>, not from <see cref="DecisionWindowSeconds"/>.
        /// </summary>
        public bool IsProjected { get; init; }
    }

    /// <summary>
    /// Goes around when the session setting is on, the arrival is fixed-wing (§3-10-3.a.3 lets visual separation
    /// replace the distance minima for a helicopter or powered-lift aircraft; the sim has no powered-lift category, so only a
    /// helicopter is exempted, a stated simplification), not under a forced landing, inside the decision window, above
    /// <see cref="MinimumAglFt"/>, and a blocking occupant is on its runway. Returns true when a go-around was installed.
    /// </summary>
    public static bool TryTrigger(PhaseContext ctx)
    {
        if ((ctx.Runway is not { } runway) || (ctx.ListAircraft is not { } listAircraft) || (!IsApplicable(ctx)))
        {
            return false;
        }

        return TryTriggerOn(ctx, runway, listAircraft);
    }

    /// <summary>
    /// The session setting, the arrival's type (§3-10-3.a.3 lets visual separation replace the distance minima for a
    /// helicopter or powered-lift aircraft; only a helicopter is exempted, the sim having no powered-lift category) and a forced
    /// landing: false when the go-around does not apply at all.
    /// </summary>
    private static bool IsApplicable(PhaseContext ctx) =>
        ctx.AutoGoAroundOnOccupiedRunway && (ctx.Aircraft.Phases?.ForceLanding != true) && (ctx.Category != AircraftCategory.Helicopter);

    /// <summary>
    /// Inside the decision window and above <see cref="MinimumAglFt"/>, goes around when the runway has a blocking occupant the
    /// arrival is committed to: the installation, with the log line and the instructor's warning. Returns true when it fired.
    /// </summary>
    private static bool TryTriggerOn(PhaseContext ctx, RunwayInfo runway, Func<IReadOnlyList<AircraftState>> listAircraft)
    {
        AircraftState arrival = ctx.Aircraft;
        double agl = arrival.Altitude - runway.ElevationFt;
        double seconds = RunwayOccupancy.SecondsToLandingThreshold(arrival, runway, ctx.GroundLayout);
        if ((agl < MinimumAglFt) || (seconds <= 0) || (seconds > DecisionWindowSeconds))
        {
            return false;
        }

        BlockingOccupant? blocker = FindBlockingOccupant(listAircraft(), arrival, runway, ctx.GroundLayout, seconds);
        if ((blocker is null) || !IsCommitted(blocker, arrival, (seconds, agl), ctx.DeltaSeconds))
        {
            return false;
        }

        InstallGoAround(ctx, runway, blocker, seconds, agl);
        return true;
    }

    /// <summary>
    /// The debug line naming <paramref name="blocker"/>, the pilot's call and the instructor's warning.
    /// </summary>
    private static void InstallGoAround(PhaseContext ctx, RunwayInfo runway, BlockingOccupant blocker, double seconds, double agl)
    {
        AircraftState arrival = ctx.Aircraft;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign}: going around, {Occupant} on runway {Runway} — {Reason} "
                    + "({Seconds:F0}s from threshold, {Agl:F0} ft AGL)",
                arrival.Callsign,
                blocker.Aircraft.Callsign,
                runway.Designator,
                blocker.Reason,
                seconds,
                agl
            );
        }

        GoAroundHelper.Trigger(ctx, Pilot.PilotResponder.BuildGoingAroundTrafficOnRunway(arrival));
        arrival.PendingWarnings.Add($"{arrival.Callsign} go-around: {blocker.Aircraft.Callsign} on {runway.Designator} ({blocker.Reason})");
    }

    /// <summary>
    /// Whether the arrival goes around for <paramref name="blocker"/> now: at once for an occupant that is not
    /// <see cref="BlockingOccupant.IsProjected"/>; for one that is, only at <see cref="MovingOccupantCommitSeconds"/> or less
    /// to the threshold, or when the arrival will be below <see cref="MinimumAglFt"/> by the next tick at its present vertical speed.
    /// </summary>
    private static bool IsCommitted(BlockingOccupant blocker, AircraftState arrival, (double Seconds, double Agl) now, double deltaSeconds)
    {
        if (!blocker.IsProjected)
        {
            return true;
        }

        double nextAgl = now.Agl + (arrival.VerticalSpeed / 60.0 * deltaSeconds);
        bool committed = (now.Seconds <= MovingOccupantCommitSeconds) || (nextAgl < MinimumAglFt);
        if ((!committed) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign}: watching {Occupant} ({Reason}), {Seconds:F1}s from threshold, commit at {Commit:F0}s",
                arrival.Callsign,
                blocker.Aircraft.Callsign,
                blocker.Reason,
                now.Seconds,
                MovingOccupantCommitSeconds
            );
        }

        return committed;
    }

    /// <summary>
    /// The first aircraft on <paramref name="runway"/> the arrival may not cross the landing threshold behind,
    /// judged <paramref name="secondsToThreshold"/> from now with the occupant's present ground speed held. An occupant that
    /// blocks only by its projection (<see cref="BlockingOccupant.IsProjected"/>) is returned only when no other occupant
    /// blocks outright.
    /// </summary>
    public static BlockingOccupant? FindBlockingOccupant(
        IReadOnlyList<AircraftState> aircraft,
        AircraftState arrival,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        double secondsToThreshold
    )
    {
        LatLon landingThreshold = LandingThreshold.Resolve(runway, layout);
        double runwayEndFt = runway.PavementLengthFt - LandingThreshold.DisplacementFt(runway, layout);
        SrsCategory arrivalCategory = SameRunwaySeparation.ResolveSrsCategory(arrival);
        BlockingOccupant? projected = null;

        foreach (AircraftState other in aircraft)
        {
            if (JudgedUse(other, arrival, runway, layout) is not { } use)
            {
                continue;
            }

            BlockingOccupant? blocker =
                (AcrossTheRunway(other, use.Kind, runway, layout, secondsToThreshold) is (true, var across))
                    ? across
                    : Blocker(
                        other,
                        BlockingReason(
                            other,
                            use.Kind,
                            runway,
                            new LandingJudgement(landingThreshold, runwayEndFt, layout, arrivalCategory, secondsToThreshold)
                        ),
                        BlocksOnlyByProjection(other, use.Kind, runway)
                    );
            if (blocker is { IsProjected: false })
            {
                return blocker;
            }

            projected ??= blocker;
        }

        return projected;
    }

    /// <summary>
    /// The judgement of an occupant moving across <paramref name="runway"/> rather than along it: a crossing under way
    /// (<see cref="CrossingBlocker"/>) or a departure rolling on an intersecting runway (<see cref="CrossingDepartureBlocker"/>).
    /// <c>Judged</c> is false for any other occupant, which <see cref="BlockingReason"/> judges instead.
    /// </summary>
    private static (bool Judged, BlockingOccupant? Blocker) AcrossTheRunway(
        AircraftState other,
        RunwayUseKind kind,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        double secondsToThreshold
    )
    {
        if (IsCrossingRunwayDeparture(other, kind, runway))
        {
            return (true, CrossingDepartureBlocker(other, runway, layout, secondsToThreshold));
        }

        if ((layout is not null) && (CrosserFarBar(other, kind, runway, layout) is { } farBar))
        {
            return (true, CrossingBlocker(other, runway, layout, farBar, secondsToThreshold));
        }

        return (false, null);
    }

    /// <summary>
    /// A departure (<see cref="SameRunwaySeparation.IsDepartureFamilyOccupant"/>) whose phase runs on another runway than
    /// <paramref name="runway"/>: one rolling or climbing out through the intersection, judged under §3-10-4.a.1; never a rotorcraft.
    /// A phase-less occupant (a live shadow) stays with <see cref="DepartedHere"/>; a departure whose phase names no runway is refused
    /// outright, as any other occupant with no §3-10-3 exception.
    /// </summary>
    private static bool IsCrossingRunwayDeparture(AircraftState other, RunwayUseKind kind, RunwayInfo runway) =>
        (other.Phases is { CurrentPhaseRunway: not null } phases)
        && !RunwayOccupancy.IsRotorcraft(other)
        && SameRunwaySeparation.IsDepartureFamilyOccupant(phases.CurrentPhase, kind)
        && !UsesThisRunway(other, runway);

    /// <summary>
    /// §3-10-4.a.1: an arrival behind a departure on an intersecting runway does not cross the landing threshold until the
    /// departure "has passed the intersection" — judged, like a crossing, by what the arriving pilot sees: the departure is
    /// airborne on the far side of the runway from where it came (<see cref="AcrossItsMotion"/>) with no part inside the go-around
    /// band (<see cref="GoAroundEdgeBandFt"/>), or its tail is projected out of the far side of the band before the threshold at its
    /// present ground speed along its heading (conservative for a roll that is still accelerating). Null then; otherwise a moving
    /// departure (<see cref="IsMovingOnTheSurfaceOrAirborne"/>) blocks as <see cref="BlockingOccupant.IsProjected"/>, watched to
    /// <see cref="MovingOccupantCommitSeconds"/>, and a stopped, held, yielding or commanded-to-stop one blocks outright. A rejected
    /// takeoff (<see cref="RejectedTakeoffPhase"/>) is not a departure here, nor is a rotorcraft (refused at any distance by
    /// <see cref="BlockingReason"/>); both still block outright.
    /// </summary>
    private static BlockingOccupant? CrossingDepartureBlocker(
        AircraftState departure,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        double secondsToThreshold
    )
    {
        double bandFt = GoAroundEdgeBandFt(runway, layout, judgedBar: null);
        (double NowFt, double AcrossPerFt) across = AcrossItsMotion(departure, runway);
        bool airbornePast =
            !departure.IsOnGround && (across.AcrossPerFt > 0.0) && (across.NowFt > 0.0) && !HasPartInsideBand(departure, runway, bandFt);
        double clearSeconds = airbornePast ? 0.0 : SecondsToLeaveTheBand(departure, across, bandFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign} departing across {Runway}: airborne past the {Band:F0} ft band {Airborne}, "
                    + "tail out of it in {Clear:F1} s, threshold in {Threshold:F1} s (gs {Gs:F1} kt)",
                departure.Callsign,
                runway.Designator,
                bandFt,
                airbornePast,
                clearSeconds,
                secondsToThreshold,
                departure.GroundSpeed
            );
        }

        if (clearSeconds <= secondsToThreshold)
        {
            return null;
        }

        string reason = $"{DescribeUse(RunwayUseKind.Departing)} across the runway, not clear in {secondsToThreshold:F0} s";
        return new BlockingOccupant(departure, reason) { IsProjected = IsMovingOnTheSurfaceOrAirborne(departure) };
    }

    /// <summary>
    /// Some part of <paramref name="occupant"/> (<see cref="AircraftBody"/>) lies within <paramref name="bandFt"/> of the centreline.
    /// </summary>
    private static bool HasPartInsideBand(AircraftState occupant, RunwayInfo runway, double bandFt)
    {
        var body = AircraftBody.Of(occupant.AircraftType);
        double headingDeg = occupant.TrueHeading.Degrees;
        return AircraftBody.AllParts.Any(part => RunwayHoldBars.CentrelineFt(runway, body.PointOf(part, occupant.Position, headingDeg)) <= bandFt);
    }

    /// <summary>
    /// <paramref name="aircraft"/>'s motion across <paramref name="runway"/>, signed toward the side its heading closes on (the far
    /// side of its motion): <c>NowFt</c>, how far it is from the centreline toward that side (negative while still on the near
    /// side), and <c>AcrossPerFt</c>, how many feet it closes on that side per foot along its heading (zero when it runs parallel).
    /// </summary>
    private static (double NowFt, double AcrossPerFt) AcrossItsMotion(AircraftState aircraft, RunwayInfo runway)
    {
        (double NowFt, double AcrossPerFt) toRight = TowardFarSide(aircraft, runway, farRight: true);
        return (toRight.AcrossPerFt >= 0.0) ? toRight : (-toRight.NowFt, -toRight.AcrossPerFt);
    }

    /// <summary>
    /// Seconds until <paramref name="departure"/>'s tail is <paramref name="bandFt"/> from the centreline on the far side of its
    /// motion (<paramref name="across"/>, <see cref="AcrossItsMotion"/>), at its present ground speed held. Infinite when it is not
    /// moving or runs parallel to the runway.
    /// </summary>
    private static double SecondsToLeaveTheBand(AircraftState departure, (double NowFt, double AcrossPerFt) across, double bandFt)
    {
        double pathFt = PathToTailOutFt(departure, across, bandFt);
        double ftPerSecond = departure.GroundSpeed * GeoMath.FeetPerNm / 3600.0;
        return (departure.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts) ? pathFt / ftPerSecond : double.PositiveInfinity;
    }

    /// <summary>
    /// The runway use the arrival judges <paramref name="other"/> by, or null when it is not an occupant it must judge: the arrival
    /// itself, one <see cref="RunwayOccupancy.Classify"/> gives no use, another arrival on short final, or a fouler with no part
    /// inside the go-around band (<see cref="IsInsideEdgeBand"/>).
    /// </summary>
    private static RunwayUse? JudgedUse(AircraftState other, AircraftState arrival, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (ReferenceEquals(other, arrival) || (RunwayOccupancy.Classify(other, runway, layout) is not { } use))
        {
            return null;
        }

        bool skips = (use.Kind == RunwayUseKind.ShortFinal) || ((use.Kind == RunwayUseKind.Fouling) && !IsInsideEdgeBand(other, runway, layout));
        return skips ? null : use;
    }

    /// <summary>
    /// The occupant blocking for <paramref name="reason"/>, or null when there is none; <paramref name="projected"/> marks it
    /// <see cref="BlockingOccupant.IsProjected"/>, watched to <see cref="MovingOccupantCommitSeconds"/>.
    /// </summary>
    private static BlockingOccupant? Blocker(AircraftState occupant, string? reason, bool projected) =>
        reason is null ? null : new BlockingOccupant(occupant, reason) { IsProjected = projected };

    /// <summary>
    /// A landed leader or a departure whose go-around reason can come only from its projection to the threshold crossing: it is
    /// moving (<see cref="IsMovingOnTheSurfaceOrAirborne"/>), not a rotorcraft (refused at any distance), and either landing here —
    /// rolling out, or still in its flare over the runway — short of its hold line (not <see cref="RunwayUseKind.Fouling"/>, never
    /// projected clear) or departed here and not rejecting its takeoff (<see cref="IsRejectingTakeoff"/>).
    /// </summary>
    private static bool BlocksOnlyByProjection(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway) =>
        IsMovingOnTheSurfaceOrAirborne(occupant)
        && !RunwayOccupancy.IsRotorcraft(occupant)
        && (
            (LandedHere(occupant, kind, runway) && (kind != RunwayUseKind.Fouling))
            || (DepartedHere(occupant, kind, runway) && !IsRejectingTakeoff(occupant))
        );

    /// <summary>
    /// Moving faster than <see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>, not held or yielding
    /// (<see cref="RunwayOccupancy.IsHeldOrYielding"/>) and not commanded to a stop (<see cref="IsCommandedToStop"/>): an occupant the
    /// pilot keeps watching rather than one standing, or braking to a standstill, on the runway.
    /// </summary>
    private static bool IsMovingOnTheSurfaceOrAirborne(AircraftState occupant) =>
        (occupant.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts) && !RunwayOccupancy.IsHeldOrYielding(occupant) && !IsCommandedToStop(occupant);

    /// <summary>
    /// A departure decelerating on the ground by its measured ground acceleration (<see cref="RunwayOccupancy.GroundAccelerationKtPerSec"/>,
    /// a live shadow's sample history): a rejected takeoff stopping on the runway, not a roll to project. A simulated rejected takeoff
    /// flies <see cref="RejectedTakeoffPhase"/>, which is not a departure here and blocks outright anyway. A live shadow coasting
    /// (decelerating more gently than <see cref="RejectingTakeoffDecelKtPerSec"/>) or with no sample history yet (acceleration null)
    /// is not detected as rejecting. A phase-less live landing rollout also reads as a departure here, so a braking one is caught
    /// by this test rather than the landed rule (YAAT-3343).
    /// </summary>
    private static bool IsRejectingTakeoff(AircraftState occupant) =>
        occupant.IsOnGround && (RunwayOccupancy.GroundAccelerationKtPerSec(occupant) is <= RejectingTakeoffDecelKtPerSec);

    /// <summary>
    /// Half-width (ft from the centreline) of the band beside <paramref name="runway"/> inside which a fouler makes the arrival go
    /// around: the runway safety area's half-width for its width class (<see cref="SmallRunwayEdgeBandFt"/>,
    /// <see cref="MediumRunwayEdgeBandFt"/>, <see cref="LargeRunwayEdgeBandFt"/>; the width classes
    /// <see cref="RunwayCrossingDetector.HoldShortDistanceForWidth"/> reads as design groups), never nearer than
    /// <see cref="EdgeBandHoldLineMarginFt"/> to the runway's hold line where <paramref name="layout"/> knows it: the base
    /// separation its bars were seated at (<see cref="GroundRunway.HoldShortStandoffFt"/>), else the authored
    /// <c>holdShortDistance</c> of a layout built before the standoff was stored. With <paramref name="judgedBar"/>, the bar the
    /// occupant was judged fouling against, the hold line is the nearer of that and the bar's own marking
    /// (<see cref="RunwayHoldBars.MarkingNearestFt"/>), so a bar painted nearer than S narrows the band and a farther one never
    /// widens it (AIM 2-3-5.a.1, 4-3-21.b). A bar that is not one of <paramref name="runway"/>'s own is ignored: the band is
    /// judged on S alone.
    /// </summary>
    /// <param name="runway">The runway.</param>
    /// <param name="layout">The ground layout of the runway's airport; null, or another airport's, for none.</param>
    /// <param name="judgedBar">The bar the occupant was judged fouling against; null for none.</param>
    /// <returns>The band's half-width (ft from the centreline).</returns>
    public static double GoAroundEdgeBandFt(RunwayInfo runway, AirportGroundLayout? layout, GroundNode? judgedBar)
    {
        double bandFt = runway.WidthFt switch
        {
            < 75.0 => SmallRunwayEdgeBandFt,
            < 100.0 => MediumRunwayEdgeBandFt,
            _ => LargeRunwayEdgeBandFt,
        };
        AirportGroundLayout? ownLayout = ((layout is not null) && RunwayOccupancy.IsLayoutOf(layout, runway)) ? layout : null;
        GroundRunway? groundRunway = ownLayout?.Runways.FirstOrDefault(r => r.Id.Overlaps(runway.Id));
        double? holdLineFt = groundRunway?.HoldShortStandoffFt ?? groundRunway?.HoldShortDistanceFt;
        if ((ownLayout is not null) && (judgedBar is not null))
        {
            if (RunwayOccupancy.IsBarOf(ownLayout, judgedBar.Id, runway))
            {
                double barLineFt = RunwayHoldBars.MarkingNearestFt(ownLayout, runway, judgedBar);
                holdLineFt = (holdLineFt is { } standoffFt) ? Math.Min(standoffFt, barLineFt) : barLineFt;
            }
            else if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[OccupiedRunwayGoAround] ignoring bar {Id}: not a bar of {Runway}", judgedBar.Id, runway.Designator);
            }
        }

        return holdLineFt is { } lineFt ? Math.Min(bandFt, lineFt - EdgeBandHoldLineMarginFt) : bandFt;
    }

    /// <summary>
    /// Some part of <paramref name="occupant"/> (<see cref="AircraftBody"/>) lies inside <see cref="GoAroundEdgeBandFt"/>, judged
    /// against the bar the occupant was judged <see cref="RunwayUseKind.Fouling"/> against (<see cref="RunwayOccupancy.FoulingBarOf"/>:
    /// a far-side crosser's target bar, else the nearest bar on its main gear's side of the centreline), none with no layout of
    /// the runway's airport.
    /// </summary>
    private static bool IsInsideEdgeBand(AircraftState occupant, RunwayInfo runway, AirportGroundLayout? layout)
    {
        GroundNode? judgedBar =
            ((layout is not null) && RunwayOccupancy.IsLayoutOf(layout, runway)) ? RunwayOccupancy.FoulingBarOf(occupant, runway, layout) : null;
        double bandFt = GoAroundEdgeBandFt(runway, layout, judgedBar);
        return HasPartInsideBand(occupant, runway, bandFt);
    }

    /// <summary>
    /// The far-side bar of a fixed-wing crossing of <paramref name="runway"/> under way on its pavement
    /// (<see cref="CrossingRunwayPhase"/>, classified <see cref="RunwayUseKind.Crossing"/>), or null for any other occupant.
    /// </summary>
    public static GroundNode? CrossingFarBar(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway, AirportGroundLayout layout)
    {
        if (
            (kind != RunwayUseKind.Crossing)
            || RunwayOccupancy.IsRotorcraft(occupant)
            || (occupant.Phases?.CurrentPhase is not CrossingRunwayPhase crossing)
        )
        {
            return null;
        }

        bool farBarOfRunway = RunwayOccupancy.IsLayoutOf(layout, runway) && RunwayOccupancy.IsBarOf(layout, crossing.TargetNodeId, runway);
        return farBarOfRunway ? layout.Nodes[crossing.TargetNodeId] : null;
    }

    /// <summary>
    /// The far-side bar of a fixed-wing crossing of <paramref name="runway"/> under way (<see cref="CrossingRunwayPhase"/>),
    /// classified <see cref="RunwayUseKind.Crossing"/> on the pavement or <see cref="RunwayUseKind.Fouling"/> past a marking,
    /// or null for any other occupant. The go-around's reading only: <see cref="CrossingFarBar"/> keeps the pavement-only one.
    /// </summary>
    private static GroundNode? CrosserFarBar(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway, AirportGroundLayout layout) =>
        (kind == RunwayUseKind.Fouling)
            ? CrossingFarBar(occupant, RunwayUseKind.Crossing, runway, layout)
            : CrossingFarBar(occupant, kind, runway, layout);

    /// <summary>
    /// §3-7-2.g.2(a): a crossing satisfies the arrival when it "has completed crossing prior to an arriving aircraft crossing the
    /// landing threshold" (REFERENCE P/CG Clear of the Runway), judged by what the arriving pilot sees: the crosser's tail out of
    /// the go-around band (<see cref="GoAroundEdgeBandFt"/>, against the far bar) before the threshold
    /// (<see cref="SecondsToClearAcross"/>). Its taxi route's stop counts only where it would leave a part inside the band
    /// (<see cref="WillStopInsideTheBand"/>), which, like a hold, a yield or a standstill, means it never clears. Null when it is
    /// projected clear in time. A crosser still moving with nothing stopping it — even one whose heading does not close on the far
    /// side, so its projection is infinite — blocks only as <see cref="BlockingOccupant.IsProjected"/>, watched to
    /// <see cref="MovingOccupantCommitSeconds"/>; one that is stopped, held, yielding, routed to stop inside the band, or commanded
    /// to a stop (<see cref="IsCommandedToStop"/>) blocks outright.
    /// </summary>
    private static BlockingOccupant? CrossingBlocker(
        AircraftState crosser,
        RunwayInfo runway,
        AirportGroundLayout layout,
        GroundNode farBar,
        double secondsToThreshold
    )
    {
        double bandFt = GoAroundEdgeBandFt(runway, layout, farBar);
        bool stopping = WillStopInsideTheBand(crosser, runway, layout, bandFt);
        double clearSeconds = stopping ? double.PositiveInfinity : SecondsToClearAcross(crosser, runway, farBar, bandFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign} crossing {Runway}: tail out of the {Band:F0} ft band in {Clear:F1} s, "
                    + "threshold in {Threshold:F1} s (stopping inside {Stopping}, gs {Gs:F1} kt, target {Target} kt, "
                    + "{Lateral:F0} ft from the centreline, heading {Heading:F0})",
                crosser.Callsign,
                runway.Designator,
                bandFt,
                clearSeconds,
                secondsToThreshold,
                stopping,
                crosser.GroundSpeed,
                crosser.Targets.TargetSpeed,
                RunwayHoldBars.CentrelineFt(runway, crosser.Position),
                crosser.TrueHeading.Degrees
            );
        }

        if (clearSeconds <= secondsToThreshold)
        {
            return null;
        }

        string reason = $"{DescribeUse(RunwayUseKind.Crossing)}, not clear in {secondsToThreshold:F0} s";
        return new BlockingOccupant(crosser, reason) { IsProjected = !stopping && !IsCommandedToStop(crosser) };
    }

    /// <summary>
    /// The occupant is commanded to a stop — a target speed at or below <see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>, for a
    /// crosser <see cref="SecondsToClearAcross"/>'s infinite case — whether or not it is moving now: it is braking to a standstill on
    /// the runway, not a projection the pilot keeps watching.
    /// </summary>
    private static bool IsCommandedToStop(AircraftState occupant) =>
        (occupant.Targets.TargetSpeed is { } targetKts) && (targetKts <= RunwayOccupancy.StoppedGroundSpeedKts);

    /// <summary>
    /// The occupant (a crosser, or a leader turning off) will stand with a part inside the go-around band: standing still now
    /// (<see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>),
    /// held or yielding to traffic (<see cref="RunwayOccupancy.IsHeldOrYielding"/>: a HOLD in effect, not the GIVEWAY a crossing runs
    /// through, or a ground-conflict yield), or with its taxi route's next stop leaving a part inside <paramref name="bandFt"/>
    /// (<see cref="RouteStopsInsideTheBand"/>).
    /// </summary>
    private static bool WillStopInsideTheBand(AircraftState occupant, RunwayInfo runway, AirportGroundLayout layout, double bandFt)
    {
        bool stopped = occupant.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts;
        bool heldOrYielding = RunwayOccupancy.IsHeldOrYielding(occupant);
        bool routeStop = RouteStopsInsideTheBand(occupant, runway, layout, bandFt);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign} judged across {Runway}: stopped {Stopped}, held or yielding {Held}, "
                    + "route stop inside the band {RouteStop}",
                occupant.Callsign,
                runway.Designator,
                stopped,
                heldOrYielding,
                routeStop
            );
        }

        return stopped || heldOrYielding || routeStop;
    }

    /// <summary>
    /// Whether the crosser's taxi route stops it with a part (<see cref="AircraftBody.AllParts"/>) within <paramref name="bandFt"/>
    /// of the centreline, at the first stop ahead (<see cref="RouteStopPose"/>), measured against the band instead of the marking
    /// <see cref="RunwayOccupancy.IsRestrictedShortOfTheMarking"/> reads. A route that ends on one of this runway's own bars does not
    /// count: the navigator stops it there tail-clear of the marking, which is outside the band.
    /// </summary>
    private static bool RouteStopsInsideTheBand(AircraftState crosser, RunwayInfo runway, AirportGroundLayout layout, double bandFt)
    {
        if ((crosser.Ground.AssignedTaxiRoute is not { } route) || (RouteStopPose(route, runway, layout) is not { } stop))
        {
            return false;
        }

        var body = AircraftBody.Of(crosser.AircraftType);
        LatLon gear = stop.NoseAtStop
            ? GeoMath.ProjectPoint(stop.Position, new TrueHeading(stop.HeadingDeg).ToReciprocal(), body.LengthFt / 2.0 / GeoMath.FeetPerNm)
            : stop.Position;
        double nearestFt = AircraftBody.AllParts.Min(part => RunwayHoldBars.CentrelineFt(runway, body.PointOf(part, gear, stop.HeadingDeg)));
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[OccupiedRunwayGoAround] {Callsign}: route stop {Lat:F6},{Lon:F6} heading {Heading:F0} (nose at it {Nose}), "
                    + "nearest part {Nearest:F0} ft from the centreline",
                crosser.Callsign,
                stop.Position.Lat,
                stop.Position.Lon,
                stop.HeadingDeg,
                stop.NoseAtStop,
                nearestFt
            );
        }

        return nearestFt <= bandFt;
    }

    /// <summary>
    /// The first stop ahead on <paramref name="route"/>, where the navigator brings the main gear to rest: an uncleared hold-short's
    /// computed position (<see cref="HoldShortPoint.Latitude"/>, already set back from the node so the nose stops at it), else, for a
    /// hold-short with none (a legacy snapshot), half a length short of its node (<c>NoseAtStop</c>); or the route's end, on its node.
    /// The heading is along the segment ending there. Null when the route has no stop ahead, or ends on one of
    /// <paramref name="runway"/>'s own bars. Unlike <see cref="RunwayOccupancy.IsRestrictedShortOfTheMarking"/>, which puts the nose
    /// at the computed position, this is the pose the aircraft comes to rest in (TaxiingPhase: "the painted stop already sits half a
    /// length before the bar node").
    /// </summary>
    private static (LatLon Position, double HeadingDeg, bool NoseAtStop)? RouteStopPose(
        TaxiRoute route,
        RunwayInfo runway,
        AirportGroundLayout layout
    )
    {
        for (int i = Math.Max(0, route.CurrentSegmentIndex); i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            bool uncleared = route.GetHoldShortAt(segment.ToNodeId) is { IsCleared: false };
            if ((!uncleared) && (i < (route.Segments.Count - 1)))
            {
                continue;
            }

            if ((!uncleared) && RunwayOccupancy.IsBarOf(layout, segment.ToNodeId, runway))
            {
                return null;
            }

            double headingDeg = GeoMath.BearingTo(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);
            if (uncleared && (route.GetHoldShortAt(segment.ToNodeId) is { Latitude: { } lat, Longitude: { } lon }))
            {
                return (new LatLon(lat, lon), headingDeg, false);
            }

            return (segment.Edge.ToNode.Position, headingDeg, uncleared);
        }

        return null;
    }

    /// <summary>
    /// Seconds until the crosser's tail is <paramref name="edgeFt"/> from the centreline on the far side — the distance from the
    /// centreline at which the caller calls it clear — on its present heading, from its present ground speed to its commanded taxi
    /// speed (<see cref="TaxiSecondsToCover"/>: accelerating at the taxi rate, <see cref="CategoryPerformance.TaxiAccelRate"/>, or
    /// braking at <see cref="CategoryPerformance.TaxiDecelRate"/>). Infinite when it is not heading toward the far side, or when
    /// <see cref="TaxiSecondsToCover"/> refuses a commanded stop; <see cref="CrossingBlocker"/> reads an infinite value from the
    /// heading alone as a projection the arrival keeps watching (<see cref="BlockingOccupant.IsProjected"/>), and one from a
    /// commanded stop as blocking outright.
    /// </summary>
    private static double SecondsToClearAcross(AircraftState crosser, RunwayInfo runway, GroundNode farBar, double edgeFt)
    {
        double pathFt = PathToTailOutFt(crosser, TowardFarSide(crosser, runway, RunwayHoldBars.IsRightOfCentreline(runway, farBar.Position)), edgeFt);
        if (double.IsPositiveInfinity(pathFt))
        {
            return double.PositiveInfinity;
        }

        AircraftCategory category = AircraftCategorization.Categorize(crosser.AircraftType);
        double commandedKts = crosser.Targets.TargetSpeed ?? CategoryPerformance.TaxiSpeed(category);
        return TaxiSecondsToCover(
            pathFt,
            crosser.GroundSpeed,
            commandedKts,
            CategoryPerformance.TaxiAccelRate(category),
            CategoryPerformance.TaxiDecelRate(category)
        );
    }

    /// <summary>
    /// <paramref name="aircraft"/>'s position and motion relative to the far side of <paramref name="runway"/>
    /// (<paramref name="farRight"/>: right of the centreline): <c>NowFt</c>, how far it is from the centreline toward that side
    /// (negative on the near side), and <c>AcrossPerFt</c>, the feet it closes on that side per foot along its present heading,
    /// probed <see cref="CrossingHeadingProbeFt"/> ahead.
    /// </summary>
    private static (double NowFt, double AcrossPerFt) TowardFarSide(AircraftState aircraft, RunwayInfo runway, bool farRight)
    {
        double TowardFarSideFt(LatLon point) =>
            ((RunwayHoldBars.IsRightOfCentreline(runway, point) == farRight) ? 1.0 : -1.0) * RunwayHoldBars.CentrelineFt(runway, point);

        double nowFt = TowardFarSideFt(aircraft.Position);
        LatLon ahead = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, CrossingHeadingProbeFt / GeoMath.FeetPerNm);
        return (nowFt, (TowardFarSideFt(ahead) - nowFt) / CrossingHeadingProbeFt);
    }

    /// <summary>
    /// The distance (ft along its present heading) <paramref name="aircraft"/> covers until its tail is <paramref name="edgeFt"/> from
    /// the centreline on the far side (<paramref name="across"/>, <see cref="TowardFarSide"/>); zero once it already is. Infinite when
    /// its heading does not close on the far side.
    /// </summary>
    private static double PathToTailOutFt(AircraftState aircraft, (double NowFt, double AcrossPerFt) across, double edgeFt)
    {
        if (across.AcrossPerFt <= 0.0)
        {
            return double.PositiveInfinity;
        }

        double tailOffsetFt = AircraftBody.Of(aircraft.AircraftType).LengthFt / 2.0 * across.AcrossPerFt;
        return Math.Max(0.0, edgeFt + tailOffsetFt - across.NowFt) / across.AcrossPerFt;
    }

    /// <summary>
    /// Seconds until the crosser's tail is past <paramref name="runway"/>'s far-side pavement edge — the
    /// <see cref="RunwayOccupancy.IsWithinPavement"/> boundary (P/CG "Clear of the Runway" b; AIM 4-3-21.b) — on its present
    /// heading, from its present ground speed to its commanded taxi speed (<see cref="SecondsToClearAcross"/>). Infinite — never
    /// clear — when it is restricted short of the far marking (<see cref="RunwayOccupancy.IsRestrictedShortOfTheMarking"/>: a hold,
    /// a give-way in effect, a ground-conflict yield, or a route stop that leaves part of it inside), commanded to a stop, or not
    /// heading toward the far side.
    /// </summary>
    public static double SecondsToCrossingClear(AircraftState crosser, RunwayInfo runway, AirportGroundLayout layout, GroundNode farBar)
    {
        if (RunwayOccupancy.IsRestrictedShortOfTheMarking(crosser, runway, layout))
        {
            return double.PositiveInfinity;
        }

        return SecondsToClearAcross(crosser, runway, farBar, (runway.WidthFt / 2.0) + RunwayOccupancy.LateralSlackFt);
    }

    /// <summary>
    /// Seconds to cover <paramref name="distanceFt"/> from <paramref name="fromKts"/> at the commanded speed
    /// <paramref name="commandedKts"/>: accelerating up to it at <paramref name="accelKtsPerSecond"/>, or braking down to it at
    /// <paramref name="decelKtsPerSecond"/>, then holding it — never a speed above the commanded one for longer than braking to it
    /// takes. Infinite when the commanded speed is at or below <see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>: the aircraft is
    /// being brought to a stop.
    /// </summary>
    internal static double TaxiSecondsToCover(
        double distanceFt,
        double fromKts,
        double commandedKts,
        double accelKtsPerSecond,
        double decelKtsPerSecond
    )
    {
        const double FtPerSecondPerKt = GeoMath.FeetPerNm / 3600.0;
        if (commandedKts <= RunwayOccupancy.StoppedGroundSpeedKts)
        {
            return double.PositiveInfinity;
        }

        double startKts = Math.Max(0.0, fromKts);
        double rateKtsPerSecond = (startKts < commandedKts) ? accelKtsPerSecond : -decelKtsPerSecond;
        double changeSeconds = (commandedKts - startKts) / rateKtsPerSecond;
        double changeFt = (startKts + commandedKts) / 2.0 * changeSeconds * FtPerSecondPerKt;
        if (changeFt >= distanceFt)
        {
            // The path ends before the commanded speed is reached: the smaller root of v0·t + a·t²/2 = d.
            double v0 = startKts * FtPerSecondPerKt;
            double a = rateKtsPerSecond * FtPerSecondPerKt;
            return (Math.Sqrt((v0 * v0) + (2.0 * a * distanceFt)) - v0) / a;
        }

        return changeSeconds + ((distanceFt - changeFt) / (commandedKts * FtPerSecondPerKt));
    }

    /// <summary>
    /// Why <paramref name="occupant"/> refuses the arrival its threshold crossing, or null when §3-10-3 is satisfied
    /// and it may land behind it, judged against <paramref name="landing"/>.
    /// </summary>
    private static string? BlockingReason(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway, LandingJudgement landing)
    {
        (SrsCategory arrivalCategory, double secondsToThreshold) = (landing.ArrivalCategory, landing.SecondsToThreshold);

        // §3-10-3.a.1/a.2's exceptions are written in SRS Categories I–III — fixed-wing classes — and a.3's helicopter
        // relief is for the succeeding aircraft only. A preceding rotorcraft (hovering, descending, air-taxiing) has no
        // codified exception at any distance: the runway must be clear.
        if (RunwayOccupancy.IsRotorcraft(occupant))
        {
            return "rotorcraft on the runway";
        }

        SrsCategory occupantCategory = SameRunwaySeparation.ResolveSrsCategory(occupant);
        double downfieldNowFt = GeoMath.AlongTrackDistanceNm(occupant.Position, landing.Threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
        double projectedFt = downfieldNowFt + ((occupant.GroundSpeed * GeoMath.FeetPerNm / 3600.0) * secondsToThreshold);
        bool DepartureSatisfied() =>
            SameRunwaySeparation.ArrivalBehindDepartureSatisfied(
                departureCrossedRunwayEnd: projectedFt >= landing.EndFt,
                SameRunwaySeparation.WillBeFlying(occupant, secondsToThreshold),
                projectedFt,
                occupantCategory,
                arrivalCategory
            );

        // The occupant is judged where it will be when the arrival crosses the threshold: still on the pavement then
        // (the classifier already said so now) and, for a departure, flying by then if it is airborne or rolling now. A
        // landed aircraft past its hold line is stopped or restricted short of the marking, so it is never projected clear;
        // the landmark distance still applies to it.
        if (LandedHere(occupant, kind, runway))
        {
            Phase? phase = occupant.Phases?.CurrentPhase;
            if (SameRunwaySeparation.IsOptionOnTheGround(phase))
            {
                return OptionOnTheGroundReason(phase, kind, DepartureSatisfied, RoundedFeet(downfieldNowFt));
            }

            bool clearOfRunway = (kind != RunwayUseKind.Fouling) && WillBeClearOfRunway(occupant, runway, landing.Layout, secondsToThreshold);
            bool satisfied = SameRunwaySeparation.ArrivalBehindLandingSatisfied(
                clearOfRunway,
                occupant.IsOnGround,
                projectedFt,
                occupantCategory,
                arrivalCategory
            );
            return satisfied ? null : $"landing rollout, {RoundedFeet(downfieldNowFt)} ft down, not clear in {secondsToThreshold:F0} s";
        }

        if (DepartedHere(occupant, kind, runway))
        {
            return DepartureSatisfied() ? null : $"departing, {RoundedFeet(downfieldNowFt)} ft down";
        }

        // Everything else on the pavement — lined up, holding in position, parked, a crossing with no crossing phase — or past
        // its hold line has no §3-10-3 exception at any distance, and is refused without projecting where it will be. That is
        // also what keeps the §3-10-6.b carve-out satisfied: anticipating separation must not be applied to LUAW operations,
        // and a lined-up occupant classifies OnSurface and reaches this branch instead of WillBeClearOfRunway. Extending
        // the projection here would break that.
        return $"{DescribeUse(kind)}, {RoundedFeet(downfieldNowFt)} ft down";
    }

    /// <summary>
    /// Will the occupant be clear of the runway by the time the arrival crosses the threshold? §3-10-3.a.1 is a
    /// threshold-crossing rule — "the arriving aircraft does not cross the landing threshold until … the other
    /// aircraft has landed and is clear of the runway" — so the question is asked about the moment of the crossing,
    /// not about now, <see cref="DecisionWindowSeconds"/> earlier. §3-10-6.a is what authorises <em>anticipating</em>
    /// that separation rather than waiting to observe it — a paragraph that binds the controller, used here by analogy for the
    /// pilot's decision: "landing clearance to succeeding aircraft in a landing
    /// sequence need not be withheld if you observe the positions of the aircraft and determine that prescribed
    /// runway separation will exist when the aircraft crosses the landing threshold". Requiring the leader to be
    /// physically clear at the decision point is stricter than both and than tower practice, where the arrival is
    /// told to continue and the landing clearance comes late.
    ///
    /// <para>The estimate comes from <see cref="SameRunwayArrivalProtection.TryBuildRollout"/> — the same arithmetic
    /// the simulated-TRACON spacing pass uses to decide when a leader is off the runway, so the two cannot disagree.
    /// Fail closed: an occupant with no resolved exit, no ground layout to resolve one from, or no ground speed to
    /// cover the distance is <em>not</em> clear, and the go-around fires exactly as it did before. An occupant stopped
    /// (<see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>) is never projected clear, whatever its exit plan says: the
    /// vacate arithmetic already returns "never" for an aircraft with distance left and no speed, and this closes the one
    /// case it cannot — an aircraft standing still past its exit's branch point, where only the exit leg is left and that
    /// leg is flown at the exit's planned turn-off speed.</para>
    ///
    /// <para>A leader already turning off onto its exit (<see cref="UnrestrictedTurnOff"/>) is judged instead by what the arriving
    /// pilot sees, as a crossing is: its tail out of the go-around band (<see cref="GoAroundEdgeBandFt"/>, against the exit's bar)
    /// before the threshold (<see cref="SecondsToClearAcross"/>). It is clear when either that or the spacing pass's rollout to the
    /// bar says so: a leader only a few degrees into its turn-off closes slowly on the band edge, but reaches the bar on its exit
    /// path.</para>
    /// </summary>
    private static bool WillBeClearOfRunway(AircraftState occupant, RunwayInfo runway, AirportGroundLayout? layout, double secondsToThreshold)
    {
        if (UnrestrictedTurnOff(occupant, runway, layout) is { } exit)
        {
            double clearSeconds = SecondsToClearAcross(occupant, runway, exit.Bar, exit.BandFt);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[OccupiedRunwayGoAround] {Callsign} turning off {Runway}: tail out of the {Band:F0} ft band in {Clear:F1} s, "
                        + "threshold in {Threshold:F1} s",
                    occupant.Callsign,
                    runway.Designator,
                    exit.BandFt,
                    clearSeconds,
                    secondsToThreshold
                );
            }

            return (clearSeconds <= secondsToThreshold) || RolloutClearInTime(occupant, secondsToThreshold);
        }

        return RolloutClearInTime(occupant, secondsToThreshold);
    }

    /// <summary>
    /// The exit's bar and the go-around band judged against it for a leader turning off <paramref name="runway"/> onto its exit
    /// (<see cref="RunwayExitPhase"/> off the centreline, with a hold-short bar and no plan to stop its tail inside the runway line)
    /// that will not stop inside the band (<see cref="WillStopInsideTheBand"/>) and is not commanded to a stop
    /// (<see cref="IsCommandedToStop"/>); null for any other occupant, or with no layout of the runway's airport.
    /// </summary>
    private static (GroundNode Bar, double BandFt)? UnrestrictedTurnOff(AircraftState occupant, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (
            (layout is null)
            || !RunwayOccupancy.IsLayoutOf(layout, runway)
            || (
                occupant.Phases?.CurrentPhase
                is not RunwayExitPhase { IsOnCenterline: false, StopsTailInsideRunwayLine: false, TargetHoldShortNode: { } bar }
            )
        )
        {
            return null;
        }

        double bandFt = GoAroundEdgeBandFt(runway, layout, bar);
        bool restricted = WillStopInsideTheBand(occupant, runway, layout, bandFt) || IsCommandedToStop(occupant);
        return restricted ? null : (bar, bandFt);
    }

    /// <summary>
    /// The spacing pass's rollout (<see cref="SameRunwayArrivalProtection.TryBuildRollout"/>) has a moving
    /// <paramref name="occupant"/> clear of the runway within <paramref name="secondsToThreshold"/>.
    /// </summary>
    private static bool RolloutClearInTime(AircraftState occupant, double secondsToThreshold) =>
        (occupant.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts)
        && (SameRunwayArrivalProtection.TryBuildRollout(occupant, elapsedSinceThresholdSeconds: 0.0) is { } rollout)
        && (SameRunwayArrivalProtection.SecondsToRunwayClear(rollout) <= secondsToThreshold);

    /// <summary>
    /// The occupant's runway use in the instructor's words, for an occupant with no §3-10-3 exception at all; the solo
    /// evaluator's runway-user finding uses the same words.
    /// </summary>
    internal static string DescribeUse(RunwayUseKind kind) =>
        kind switch
        {
            RunwayUseKind.Departing => "departure roll",
            RunwayUseKind.Landing => "over the runway",
            RunwayUseKind.Crossing => "crossing the runway",
            RunwayUseKind.Fouling => "past the hold line",
            _ => "on the runway",
        };

    /// <summary>
    /// Why a touch-and-go on the ground or a stopped stop-and-go (<see cref="SameRunwaySeparation.IsOptionOnTheGround"/>)
    /// refuses the arrival, or null. 7110.65 3-8-2 makes it a departure from touchdown (touch-and-go) or its complete stop
    /// (stop-and-go); YAAT classifies it at liftoff as a simplification and judges this ground interval by §3-10-3.a.2: a
    /// touch-and-go on the ground or a stop-and-go on its second roll as a departure (<paramref name="departureSatisfied"/>,
    /// evaluated only then), and a stop-and-go stopped before its second roll as blocking, since a.2 is not met. Never a
    /// §3-10-3.a.1 landed credit; a stop-and-go still braking is not here but a landed aircraft.
    /// </summary>
    private static string? OptionOnTheGroundReason(Phase? phase, RunwayUseKind kind, Func<bool> departureSatisfied, string downfieldFeet)
    {
        if (!SameRunwaySeparation.IsOptionDepartingOnTheGround(phase))
        {
            return $"{DescribeUse(kind)}, {downfieldFeet} ft down";
        }

        return departureSatisfied() ? null : $"departing, {downfieldFeet} ft down";
    }

    /// <summary>Distance down the runway to the nearest 100 ft — the terminal line carries no false precision.</summary>
    internal static string RoundedFeet(double feet) =>
        (Math.Round(feet / 100.0) * 100.0).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// §3-10-3.a.1 applies: the occupant landed on this runway and is rolling out, exiting, stopped after landing, or held after
    /// its exit (<see cref="HoldingAfterExitPhase"/>, here only: the solo evaluator's pair rules read "not landing family" as
    /// clear, and its runway-user finding scores such an aircraft as an ordinary runway user, sharing <see cref="DescribeUse"/>).
    /// </summary>
    private static bool LandedHere(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway) =>
        (
            SameRunwaySeparation.IsLandingFamilyOccupant(occupant.Phases?.CurrentPhase, kind)
            || (occupant.Phases?.CurrentPhase is HoldingAfterExitPhase)
        ) && ((occupant.Phases is null) || UsesThisRunway(occupant, runway));

    /// <summary>§3-10-3.a.2 applies: the occupant is departing from this runway.</summary>
    private static bool DepartedHere(AircraftState occupant, RunwayUseKind kind, RunwayInfo runway) =>
        SameRunwaySeparation.IsDepartureFamilyOccupant(occupant.Phases?.CurrentPhase, kind)
        && ((occupant.Phases is null) || UsesThisRunway(occupant, runway));

    /// <summary>
    /// The runway the occupant's current phase runs on is this pavement — an exit from a crossing runway earns no credit
    /// here.
    /// </summary>
    private static bool UsesThisRunway(AircraftState occupant, RunwayInfo runway)
    {
        RunwayInfo? own = occupant.Phases?.CurrentPhaseRunway;
        return (own is not null) && Data.NavigationDatabase.AirportIdsMatch(own.AirportId, runway.AirportId) && own.Id.Overlaps(runway.Id);
    }
}

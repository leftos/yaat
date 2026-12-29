using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Commands;

/// <summary>
/// Outcome of the base-entry altitude budget (<see cref="PatternCommandHandler.EvaluateBaseDescent"/>):
/// flyable at the category's maximum pattern descent rate, flyable only with an S-turn or a
/// go-around caveat, or not flyable at all.
/// </summary>
internal enum BaseDescentFeasibility
{
    Feasible,
    Marginal,
    Infeasible,
}

/// <summary>
/// The <c>MLT</c>/<c>MRT</c> pattern modifier an option clearance carries — the pattern the aircraft
/// climbs out into after the clearance it is being given (<c>COPT MLT 28L</c> on the 28R final = the
/// option on 28R, then left traffic for 28L). All three fields are independently optional: a bare
/// <c>MLT</c> names neither runway nor altitude, and <see cref="Direction"/> null means the clearance
/// carried no modifier at all.
/// </summary>
internal readonly record struct OptionPatternModifier(PatternDirection? Direction, string? RunwayId, int? AltitudeFt)
{
    /// <summary>No modifier — the bare verb.</summary>
    public static OptionPatternModifier None => new(null, null, null);
}

/// <summary>
/// The controller's instructions for a pattern entry: the leg and runway to join, and the context the entry is
/// resolved against.
/// </summary>
internal sealed record EnterPatternRequest
{
    /// <summary>The controller-requested traffic direction; null falls back to the runway's inferred default (then left).</summary>
    public required PatternDirection? RequestedDirection { get; init; }

    /// <summary>The leg the entry starts from.</summary>
    public required PatternEntryLeg EntryLeg { get; init; }

    /// <summary>The runway designator the entry is for; null keeps the aircraft's assigned runway.</summary>
    public required string? RunwayId { get; init; }

    /// <summary>How far along final (nm) the entry starts; null for the entry's own default.</summary>
    public required double? FinalDistanceNm { get; init; }

    /// <summary>
    /// The ELD/ERD downwind width (nm off the runway centreline) for this entry's circuit only; null flies the PS, authored or
    /// category size.
    /// </summary>
    public double? DownwindWidthNm { get; init; }

    /// <summary>
    /// The entry's "at or above" altitude (ft MSL, <see cref="PhaseList.PatternAltitudeFloorFt"/>); null keeps the floor the
    /// aircraft already flies, if any.
    /// </summary>
    public required double? AtOrAboveFt { get; init; }

    /// <summary>The room's active runways; an airport that names none counts every runway.</summary>
    public required ActiveRunways ActiveRunways { get; init; }

    /// <summary>False for a circuit the controller did not clear (a follower returning to the pattern), where the warning is noise.</summary>
    public required bool WarnRunwayCrossing { get; init; }

    /// <summary>
    /// Resolved ground layout for authored pattern size/altitude. Production dispatch passes ctx.GroundLayout (which
    /// resolves the authored TPA even when the per-aircraft Ground.Layout is unset, issue #210); null falls back to
    /// aircraft.Ground.Layout.
    /// </summary>
    public required AirportGroundLayout? GroundLayout { get; init; }
}

internal static class PatternCommandHandler
{
    /// <summary>The refusal of a pattern instruction inside the entry point on final, where the aircraft is committed to land.</summary>
    internal const string ShortFinalRefusal = "Unable, short final";

    private static readonly ILogger Log = SimLog.CreateLogger("PatternCommandHandler");

    // Falls back through assigned runway → filed destination → spawn-time airport
    // context. The last fallback covers VFR cold-call aircraft that have neither
    // a flight plan filed nor a runway assignment yet.
    internal static string ResolveAirportContext(AircraftState aircraft) =>
        ResolveAirportContext(aircraft.Phases?.AssignedRunway, aircraft.FlightPlan.Destination, aircraft.AirportId);

    /// <summary>
    /// <see cref="ResolveAirportContext(AircraftState)"/> from its three inputs, for a reader that tracks its own
    /// assigned runway and destination (a scenario load reading its presets in order) instead of writing the aircraft.
    /// </summary>
    internal static string ResolveAirportContext(RunwayInfo? assignedRunway, string? destination, string airportId)
    {
        string? assigned = assignedRunway?.AirportId;
        if (!string.IsNullOrEmpty(assigned))
        {
            return assigned;
        }

        if (!string.IsNullOrEmpty(destination))
        {
            return destination;
        }

        return airportId;
    }

    internal static CommandResult TryEnterPattern(AircraftState aircraft, EnterPatternRequest request)
    {
        // Pattern entry only makes sense airborne — on the ground it would
        // clobber the taxi/takeoff sequence. Closed-traffic departures should
        // come via CTO MLT/MRT (ApplyClosedTraffic), not via ERD/ELD.
        if (aircraft.IsOnGround)
        {
            return new CommandResult(false, "Pattern entry requires the aircraft to be airborne");
        }

        if (RefuseTightDownwindWidth(aircraft, request.DownwindWidthNm) is { } tooTight)
        {
            return tooTight;
        }

        // An ELD/ERD downwind width sizes this entry's circuit only, as an explicit PS would, and is never written to the
        // aircraft's PS: the next circuit and a go-around are built from aircraft.Pattern again.
        double? entrySizeNm = SizeWithWidth(aircraft, request.DownwindWidthNm);
        PatternCommanded entryCommanded = CommandedWithWidth(aircraft, request.DownwindWidthNm);

        // Capture the state this entry is compared against before CommitEntryRunway replaces it, so the
        // parallel-runway sidestep detection below can compare current vs target.
        RunwayInfo? previousAssignedRunway = aircraft.Phases?.AssignedRunway;
        Phase? previousActivePhase = aircraft.Phases?.CurrentPhase;
        string? previousClearedRunwayId = aircraft.Phases?.ClearedRunwayId;

        // Resolve the runway into a local only. The assignment, with the destination runway and STAR transition that follow
        // it, is written by CommitEntryRunway once every reject below has passed, so a refused entry leaves the aircraft
        // exactly as it was.
        if (!TryResolveEntryRunway(aircraft, request.RunwayId, out RunwayInfo? runway, out CommandResult? unresolved))
        {
            return unresolved;
        }

        PhaseList entryPhases = aircraft.Phases ?? new PhaseList();
        bool runwayNamed = request.RunwayId is not null;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);

        // An ERB/ELB whose explicit distance is below the category floor is refused here, before anything on the aircraft
        // changes, so the aircraft keeps what it was doing.
        if (RejectShortExplicitBase(request, category, runway) is { } shortBase)
        {
            return shortBase;
        }

        // A landing clearance names a runway (7110.65 §3-10-5), so a pattern entry that reassigns
        // the aircraft to a different runway voids it — the controller must clear it again for the
        // new runway ("CHANGE TO RUNWAY (n), RUNWAY (n) CLEARED TO LAND", §3-10-5.c). Re-entering
        // the pattern for the SAME runway keeps the standing clearance. Mirrors the equivalent
        // guard in TryChangePatternDirection (MRT/MLT). The instrument sidestep branch below is
        // exempt and returns before the rebuild: there the approach clearance itself authorizes
        // the landing on the parallel (§4-8-7, AIM §5-4-19).
        bool voidsLandingClearance =
            runwayNamed
            && previousClearedRunwayId is not null
            && !string.Equals(previousClearedRunwayId, runway.Designator, StringComparison.OrdinalIgnoreCase);

        ClearanceType? standingClearance = voidsLandingClearance ? null : entryPhases.LandingClearance;
        string? standingClearedRunwayId = voidsLandingClearance ? null : entryPhases.ClearedRunwayId;

        // A clearance pre-issued while this entry was still queued (CLAND/TG/SG/LA/COPT behind
        // "DCT VPCOL; ERD 28R") is the standing clearance for the circuit this entry builds. Resolved
        // here, before `touchAndGo` below, which picks the circuit's terminal phase from it. Peek only —
        // the slot is consumed at the build site, past every reject path, so an entry rejected with
        // "unable, too close for base" doesn't silently eat the controller's clearance. A live
        // clearance still wins: this only fills a gap, it never overrides.
        PendingLandingClearance? prearmedClearance = standingClearance is null ? PeekPendingLandingClearance(aircraft, runway) : null;
        if (prearmedClearance is not null)
        {
            standingClearance = prearmedClearance.Clearance;
            standingClearedRunwayId = runway.Designator;
        }

        // An option clearance's transition armed for this very runway (COPT MLT 28L 20, then ERD 28L): entering that
        // pattern directly satisfies the arming, so the altitude it deferred belongs to this circuit. Read off the list
        // this entry replaces, before the rebuild drops it.
        DeferredPatternAltitude? satisfiedTransitionAltitude = SatisfiedTransitionPatternAltitude(entryPhases, runway);

        // The pattern altitude this circuit is built at, read before the consume that installs it so every resolve
        // below (the wrong-side crossing's waypoints, the entry's, the circuit's) agrees with what the phases fly.
        // A standing override given for another runway is not this runway's altitude; CommitEntryRunway drops it.
        double? standingAltitudeFt = runwayNamed ? aircraft.Pattern.AltitudeOverrideFor(runway) : aircraft.Pattern.AltitudeOverrideFt;
        double? circuitAltitudeOverrideFt = CircuitPatternAltitudeOverride(aircraft, runway, satisfiedTransitionAltitude, standingAltitudeFt);

        // Standing clearance first, then closed-traffic intent (see PatternTerminalIsTouchAndGo).
        bool touchAndGo = PatternTerminalIsTouchAndGo(standingClearance, aircraft);

        // A full-stop final entry with no standing clearance ends closed traffic (see CommitEntryRunway, which applies it
        // once the entry can no longer be refused).
        bool endsClosedTraffic = (request.EntryLeg == PatternEntryLeg.Final) && !touchAndGo && (standingClearance is null);

        // EF (Enter Final) doesn't carry an L/R in its verb, so the dispatcher passes
        // null. Defer to the runway's natural pattern direction: 28R with 28L present
        // → Right; 28L with 28R present → Left; single runway → FAA default Left
        // (AIM 4-3-3). Without this, EF on a close parallel like OAK 28R would stamp
        // the wrong side and any subsequent COPT/TouchAndGo or GoAround circuit would
        // fly the downwind over the parallel runway. ELD/ERD/ELB/ERB/ELC/ERC pass an
        // explicit L/R that reflects the controller's verb and bypasses the inference.
        PatternDirection direction = request.RequestedDirection ?? PatternGeometry.InferDefaultPatternDirection(runway) ?? PatternDirection.Left;

        // Parallel-runway sidestep (7110.65 §4-8-7, AIM §5-4-19). When EF targets a
        // runway parallel to the one the aircraft is currently flying FinalApproach on,
        // retarget the active phase chain instead of rebuilding from a far-away
        // PatternEntry. The aircraft is already established on the parallel localizer
        // + glideslope; the sidestep just shifts the centerline/threshold a few
        // hundred feet laterally.
        if (
            request.EntryLeg == PatternEntryLeg.Final
            && previousAssignedRunway is not null
            && previousActivePhase is FinalApproachPhase finalApproach
            && !string.Equals(previousAssignedRunway.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase)
            && RunwayGeometry.AreCloseParallels(previousAssignedRunway, runway)
        )
        {
            // AGL gate: below the stabilized-approach floor (FAA AC 120-71) the aircraft
            // doesn't have enough lateral distance left to capture the new centerline
            // before flare. Real ATC would reject ("unable, go around if needed") and
            // we mirror that.
            double aglFt = aircraft.Altitude - runway.ElevationFt;
            if (aglFt < MinSidestepAglFt)
            {
                return new CommandResult(false, "Unable, too low for sidestep");
            }
            CommitEntryRunway(aircraft, entryPhases, runway, runwayNamed, endsClosedTraffic);
            return ApplySidestep(aircraft, finalApproach, runway, request.GroundLayout ?? aircraft.Ground.Layout, previousAssignedRunway.Designator);
        }

        // EF to the runway the aircraft is already established on final for, when it is
        // inside the standard entry point (short final), is redundant — it is already
        // in the commanded state (7110.65 §3-8-1). Tearing down the live FinalApproach
        // to rebuild an entry from there places the fixed entry point behind the
        // aircraft and routes it on a bogus outbound re-entry (#228); real pilots just
        // continue (AIM §4-4-1). Continue the approach instead, preserving the live
        // final / glideslope / clearance state. An aircraft still outside the entry
        // point takes the normal (inbound) re-sequence below.
        if (
            request.EntryLeg == PatternEntryLeg.Final
            && previousActivePhase is FinalApproachPhase
            && previousAssignedRunway is not null
            && string.Equals(previousAssignedRunway.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase)
        )
        {
            var thresholdLl = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
            double angleOffFinal = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);
            double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, thresholdLl, runway.TrueHeading));
            double alongTrackOutbound = GeoMath.AlongTrackDistanceNm(aircraft.Position, thresholdLl, runway.TrueHeading.ToReciprocal());
            double standardEntryDistNm =
                CategoryPerformance.PatternAltitudeAgl(category) / GlideSlopeGeometry.FeetPerNm(GlideSlopeGeometry.AngleForCategory(category));
            if (
                angleOffFinal <= EstablishedFinalAngleOffDeg
                && crossTrackNm <= EstablishedFinalCrossTrackNm
                && alongTrackOutbound > 0
                && alongTrackOutbound < standardEntryDistNm
            )
            {
                CommitEntryRunway(aircraft, entryPhases, runway, runwayNamed, endsClosedTraffic);
                return CommandDispatcher.Ok(
                    $"Make straight in{RunwayClause(aircraft.Phases?.AssignedRunway, request.RunwayId is not null)} (continuing final)"
                );
            }
        }

        // Detect if the aircraft is on the wrong side of the runway
        bool isOnWrongSide = false;
        PatternWaypoints? waypoints = null;

        if (request.EntryLeg is PatternEntryLeg.Downwind or PatternEntryLeg.Base)
        {
            // Crosswind heading points toward the pattern side
            TrueHeading crosswindHdg = direction == PatternDirection.Right ? runway.TrueHeading + 90.0 : runway.TrueHeading - 90.0;

            // Positive = pattern side, negative = wrong side
            double patternSideOffset = GeoMath.AlongTrackDistanceNm(
                aircraft.Position,
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                crosswindHdg
            );

            isOnWrongSide = patternSideOffset < 0;

            if (isOnWrongSide)
            {
                IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
                (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
                    runway,
                    (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                    category,
                    entrySizeNm,
                    circuitAltitudeOverrideFt
                );
                waypoints = PatternGeometry.Compute(
                    new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                    {
                        SizeOverrideNm = sizeOv,
                        AltitudeOverrideFt = altOv,
                        AirportRunways = airportRunways,
                        AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                        ActiveRunways = request.ActiveRunways,
                        Commanded = entryCommanded,
                    }
                );
            }
        }

        // For Final entry: detect "close-in aligned" — the aircraft is already
        // inside the standard glideslope-TPA intercept distance and reasonably
        // aligned with the new FAC. The standard entry point would be behind
        // the aircraft, forcing a teardrop / 360. Instead, anchor the entry at
        // the aircraft's current along-track on the new centerline (mirrors the
        // ERB-no-distance precedent below for Base entry). When this engages,
        // the loop check below is irrelevant — it validates maneuverability for
        // the standard far entry, not the close-in override.
        bool isCloseInFinal = false;
        double closeInAlongTrack = 0.0;
        if (!aircraft.IsOnGround && request.EntryLeg == PatternEntryLeg.Final && request.FinalDistanceNm is null)
        {
            IReadOnlyList<RunwayInfo> airportRunwaysCi = NavigationDatabase.Instance.GetRunways(runway.AirportId);
            (double? sizeOvCi, double? altOvCi) = PatternGeometry.ResolveAuthoredOverrides(
                runway,
                (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                category,
                entrySizeNm,
                standingAltitudeFt
            );
            waypoints ??= PatternGeometry.Compute(
                new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = sizeOvCi,
                    AltitudeOverrideFt = altOvCi,
                    AirportRunways = airportRunwaysCi,
                    AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                    ActiveRunways = request.ActiveRunways,
                    Commanded = entryCommanded,
                }
            );

            TrueHeading reciprocalCi = waypoints.FinalHeading.ToReciprocal();
            double alongTrackOutboundCi = GeoMath.AlongTrackDistanceNm(
                aircraft.Position,
                new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                reciprocalCi
            );
            double standardEntryDistNm =
                CategoryPerformance.PatternAltitudeAgl(category) / GlideSlopeGeometry.FeetPerNm(GlideSlopeGeometry.AngleForCategory(category));
            double angleOffDeg = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);

            // Engage only in the "sweet spot": aircraft is on the approach side,
            // inside the standard intercept, and roughly aligned. Outside that
            // window the standard far-entry / loop-check path is what we want.
            //
            // Inside the window we still need two safety gates:
            //   - alongTrack ≥ MinimumPerpendicularBaseFinalDistanceNm: below this
            //     a stable final segment can't be established from the override.
            //   - altitude must be feasible to descend over the path (mirrors the
            //     ERB altitude check below; uses approach speed because this is a
            //     final-leg path, not a base-leg path).
            //
            // When either safety gate fails we deliberately FALL THROUGH to the
            // existing loop check rather than rejecting from here. The loop check
            // and downstream FinalApproachPhase already handle these geometries
            // (either by rejecting "short final" or by routing the aircraft via
            // a far entry point that the FinalApproachPhase auto-go-around can
            // recover). Rejecting here would leave the aircraft with no phases,
            // since the phase-clear (the teardown past every reject) happens after our early returns.
            if (
                alongTrackOutboundCi > 0
                && alongTrackOutboundCi < standardEntryDistNm
                && angleOffDeg <= MaxCloseInFinalAngleOffDeg(alongTrackOutboundCi, category)
                && alongTrackOutboundCi >= MinimumPerpendicularBaseFinalDistanceNm(category)
            )
            {
                double crossTrackAbsNmCi = Math.Abs(
                    GeoMath.SignedCrossTrackDistanceNm(
                        aircraft.Position,
                        new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                        waypoints.FinalHeading
                    )
                );
                double totalPathNmCi = crossTrackAbsNmCi + alongTrackOutboundCi;
                double approachSpeedKt = AircraftPerformance.ApproachSpeed(aircraft.AircraftType, category);
                double pathMinutesCi = totalPathNmCi / (approachSpeedKt / 60.0);
                double maxDescentFtCi = CategoryPerformance.PatternDescentRate(category) * pathMinutesCi;
                double altitudeToLoseFtCi = aircraft.Altitude - runway.ElevationFt;
                if (altitudeToLoseFtCi <= maxDescentFtCi)
                {
                    isCloseInFinal = true;
                    closeInAlongTrack = alongTrackOutboundCi;
                }
            }
        }

        // For a Final entry with no explicit distance on a DIAGONAL (misaligned) join
        // that isn't the close-in case: "make straight-in". The aircraft descends
        // immediately on the diagonal cut-in toward the runway and joins final as CLOSE
        // to the threshold as it can while still reaching the glideslope by the join — a
        // shortcut, not a fixed base. A low aircraft shortcuts to the minimum final; a
        // higher one (which needs more descent room) joins farther out. Capped at the
        // aircraft's along-track so EF never routes it outbound / farther from the field.
        // Aligned aircraft (within the close-in angle envelope) keep the existing
        // fixed-distance / close-in behavior — they already cut in at a shallow angle. When
        // the aircraft is too high to lose its altitude on the diagonal even at the capped
        // join, a controller-facing warning is raised below (the command still succeeds).
        double? finalEntryDistanceNm = null;
        bool straightInTooHigh = false;
        if (!aircraft.IsOnGround && request.EntryLeg == PatternEntryLeg.Final && request.FinalDistanceNm is null && !isCloseInFinal)
        {
            IReadOnlyList<RunwayInfo> airportRunwaysAa = NavigationDatabase.Instance.GetRunways(runway.AirportId);
            (double? sizeOvAa, double? altOvAa) = PatternGeometry.ResolveAuthoredOverrides(
                runway,
                (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                category,
                entrySizeNm,
                standingAltitudeFt
            );
            waypoints ??= PatternGeometry.Compute(
                new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = sizeOvAa,
                    AltitudeOverrideFt = altOvAa,
                    AirportRunways = airportRunwaysAa,
                    AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                    ActiveRunways = request.ActiveRunways,
                    Commanded = entryCommanded,
                }
            );

            double alongTrackOutboundAa = GeoMath.AlongTrackDistanceNm(
                aircraft.Position,
                new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                waypoints.FinalHeading.ToReciprocal()
            );
            double angleOffDegAa = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);
            if (alongTrackOutboundAa > 0 && angleOffDegAa > MaxCloseInFinalAngleOffDeg(alongTrackOutboundAa, category))
            {
                // Returns null when the capped join is inside the category minimum final.
                // finalEntryDistanceNm then stays null and the loop check below handles the
                // geometry as before — this path only changes a diagonal join the aircraft
                // has room for. (An explicit reject for the inside-minimum case diverged
                // several recordings where an aircraft gets EF close-in/diagonal — e.g. a
                // re-clearance on short final — that the fixed fallback already absorbs.)
                finalEntryDistanceNm = ComputeAltitudeAwareFinalEntryDistanceNm(
                    aircraft,
                    runway,
                    category,
                    waypoints,
                    alongTrackOutboundAa,
                    out straightInTooHigh
                );
            }
        }

        // For Final entry inside the category straight-in floor: an aircraft with an inbound
        // component (a base leg, or a diagonal cut-in) is not flying a straight-in at all — it
        // is flying a pattern. The straight-in machinery has nothing to offer it: the diagonal
        // join above already bailed (its along-track cap is inside the minimum final), and the
        // fixed entry point is farther from the threshold than the aircraft, so navigating to it
        // means turning away from the field (#284). What such an aircraft actually does is
        // continue its base and roll onto the target runway's centerline — a runway change in
        // the pattern (7110.65 §3-10-5.c "CHANGE TO RUNWAY (n)"), not a straight-in and not the
        // instrument "sidestep" of the FinalApproachPhase branch above.
        //
        // Retarget the pattern instead: BasePhase from the aircraft's present position onto the
        // new centerline, reusing the ERB-no-distance machinery below. The straight-in floor is
        // deliberately NOT applied — AIM FIG 4-3-2 note 3 only requires the turn to final be
        // complete 1/4 mile out (MinPatternRetargetFinalNm), which jets and turboprops cannot
        // fly, so their retarget window is empty and they fall through to the reject below.
        //
        // An aircraft already flying FinalApproachPhase for the requested runway is excluded: it
        // is doing what EF asks, and mid base-to-final roll-out its heading is transiently far off
        // the final course, which would otherwise read as a "crossing" aircraft and re-insert a
        // base leg it has already flown. The same-runway continue / short-final guards own it.
        bool alreadyOnFinalForRequestedRunway =
            previousActivePhase is FinalApproachPhase
            && previousAssignedRunway is not null
            && string.Equals(previousAssignedRunway.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase);

        bool isPatternRetarget = false;
        double retargetAlongTrackNm = 0.0;
        if (
            !aircraft.IsOnGround
            && request.EntryLeg == PatternEntryLeg.Final
            && request.FinalDistanceNm is null
            && !isCloseInFinal
            && finalEntryDistanceNm is null
            && !alreadyOnFinalForRequestedRunway
        )
        {
            PatternRetargetGate gate = EvaluatePatternRetarget(
                aircraft,
                runway,
                category,
                direction,
                request.GroundLayout,
                ref waypoints,
                activeRunways: request.ActiveRunways
            );
            if (gate.IsRetarget)
            {
                isPatternRetarget = true;
                retargetAlongTrackNm = gate.AlongTrackNm;
                direction = gate.Side;
                waypoints = gate.Waypoints;
            }
        }

        // For Final entry: reject if the maneuver would create a 360° loop. Skipped when
        // the altitude-aware join is in play (finalEntryDistanceNm) — that entry is, by
        // construction, never placed beyond the aircraft's along-track, so the reverse-to-
        // a-far-entry loop this guards against cannot form. Also skipped for a pattern
        // retarget, which never leaves the aircraft's present position.
        // Compute the two heading changes: (1) turn from current heading to the
        // bearing toward the entry point, (2) turn from arrival bearing at the
        // entry point to the runway (approach) heading. If BOTH exceed 90°, the
        // total turn approaches 360° — the aircraft must reverse to the entry
        // point and then reverse again to align with final. That's a loop.
        if (
            !aircraft.IsOnGround
            && request.EntryLeg == PatternEntryLeg.Final
            && !isCloseInFinal
            && finalEntryDistanceNm is null
            && !isPatternRetarget
        )
        {
            IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
            (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
                runway,
                (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                category,
                entrySizeNm,
                standingAltitudeFt
            );
            waypoints ??= PatternGeometry.Compute(
                new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = sizeOv,
                    AltitudeOverrideFt = altOv,
                    AirportRunways = airportRunways,
                    AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                    ActiveRunways = request.ActiveRunways,
                    Commanded = entryCommanded,
                }
            );
            (double eLat, double eLon) = GetEntryPoint(waypoints, PatternEntryLeg.Final, request.FinalDistanceNm, category);

            double bearingToEntry = GeoMath.BearingTo(aircraft.Position, new LatLon(eLat, eLon));
            double turnToEntry = aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingToEntry));
            double turnAtEntry = new TrueHeading(bearingToEntry).AbsAngleTo(runway.TrueHeading);

            // The aircraft can only execute high-angle turns if it has enough
            // room. Compute the minimum distance needed for the combined turn
            // using standard-rate geometry: arc length = turn_angle × turn_radius.
            // With standard 3°/s turns at the aircraft's current speed, the
            // turn radius is V²/(g·tan(bank)) ≈ V/ω where ω = 3°/s.
            // Simplification: use the distance to the entry point vs the arc
            // distance required. If the straight-line distance is less than
            // the arc needed, the maneuver is infeasible (loop).
            double distToEntry = GeoMath.DistanceNm(aircraft.Position, new LatLon(eLat, eLon));

            // Turn radius model depends on flight rules. IFR keeps the
            // conservative standard-rate envelope (3°/s on IAS); VFR uses a
            // pattern-rate envelope on groundspeed so light/slow VFR traffic
            // can accept the tighter turns it actually flies in the pattern.
            // Precedent for IsVfr branching: FinalApproachPhase.cs:367.
            double turnRateDegs;
            double speedKts;
            if (aircraft.FlightPlan.IsVfr)
            {
                // 12°/s ≈ 25° bank at 90 kt — AIM medium-bank ceiling for
                // traffic-pattern maneuvering (AIM 4-3-2/3 + FAA Airplane
                // Flying Handbook pattern-turn guidance). Groundspeed is
                // wind-corrected, floored at 60 kt so a light single on a
                // strong headwind isn't granted an unrealistically tight
                // radius.
                turnRateDegs = 12.0;
                speedKts = Math.Max(aircraft.GroundSpeed, 60);
            }
            else
            {
                turnRateDegs = 3.0;
                speedKts = Math.Max(aircraft.IndicatedAirspeed, 80);
            }
            double radiusNm = (speedKts / 3600.0) / (turnRateDegs * Math.PI / 180.0);

            // Arc distance for both turns combined
            double totalTurnDeg = turnToEntry + turnAtEntry;
            double arcNm = (totalTurnDeg * Math.PI / 180.0) * radiusNm;

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.EFLoopCheckVfrHdgBrgEntry(
                    aircraft.Callsign,
                    aircraft.FlightPlan.IsVfr,
                    aircraft.TrueHeading.Degrees,
                    bearingToEntry,
                    turnToEntry,
                    turnAtEntry,
                    speedKts,
                    turnRateDegs,
                    radiusNm,
                    distToEntry,
                    arcNm
                );
            }

            // EF must never route the aircraft outbound / farther from the field
            // (COMMANDS.md contract). Only an aircraft ALREADY tracking outbound — the downwind
            // leg, which parallels the runway in the departure direction (AIM 4-3-2.c.4) — may
            // legitimately be sent ahead to an entry point farther from the threshold and then
            // turned onto final; that is just the pattern. (Upwind and crosswind traffic is on
            // the departure side of the threshold, so its along-track-outbound is negative and
            // the `acAlongOutbound > 0` term below excludes it without needing the cone.)
            // An aircraft with any inbound component (final, base, or a diagonal cut-in) on the
            // approach side would have to turn AWAY from the runway to reach an entry point
            // behind it: the #228 "tour of the airspace" for an aligned aircraft, and the #284
            // outbound run down the final for a base leg. Reject and leave it on its current
            // approach. (A base leg that CAN fly the join was already retargeted above.)
            double acAlongOutbound = GeoMath.AlongTrackDistanceNm(
                aircraft.Position,
                new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                waypoints.FinalHeading.ToReciprocal()
            );
            double entryAlongOutbound = GeoMath.DistanceNm(eLat, eLon, waypoints.ThresholdLat, waypoints.ThresholdLon);
            double angleOffFinal = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);
            double crossTrackAbsNm = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(
                    aircraft.Position,
                    new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                    waypoints.FinalHeading
                )
            );
            bool trackingOutbound = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading.ToReciprocal()) <= OutboundTrackToleranceDeg;
            bool insideCategoryFloor = acAlongOutbound > 0 && acAlongOutbound < MinimumPerpendicularBaseFinalDistanceNm(category);
            bool entryLiesBehindAircraft = entryAlongOutbound > acAlongOutbound + OutboundFinalEntryMarginNm;

            // (1) Aligned, on the final approach course, genuine short final: the fixed entry point
            // sits behind the aircraft and flying there reverses it away from the runway — the #228
            // "tour of the airspace". An aligned aircraft merely OFFSET from the centerline (beyond
            // EstablishedFinalCrossTrackNm) is not on short final; it re-intercepts via the far
            // entry, which is the normal way back onto a final it is parallelling.
            bool onShortFinalInsideEntry =
                angleOffFinal <= MaxCloseInFinalAngleOffDeg(acAlongOutbound, category)
                && insideCategoryFloor
                && crossTrackAbsNm <= EstablishedFinalCrossTrackNm
                && entryLiesBehindAircraft;

            // (2) CROSSING the final approach course (a base leg, or a diagonal cut-in) inside the
            // category floor: it cannot fly a stabilized straight-in, and the retarget above already
            // declined it (too steep for its category, too high to descend, or the centerline is
            // behind it). The fixed entry point is behind it too, so routing there flies it outbound
            // down the final — issue #284. Reject; the controller re-vectors or goes around.
            //
            // Aircraft already tracking outbound (the downwind, AIM 4-3-2.c.4) are excluded: for
            // them the entry point ahead is simply the rest of the pattern, not a reversal.
            bool crossingFinalInsideFloor =
                angleOffFinal > MaxCloseInFinalAngleOffDeg(acAlongOutbound, category)
                && !trackingOutbound
                && insideCategoryFloor
                && entryLiesBehindAircraft;

            // Reject if the required arc exceeds what the aircraft can fly in
            // the available straight-line distance. The aircraft physically
            // cannot complete the turns before reaching the entry point.
            bool cannotCompleteTurns = (totalTurnDeg > 180) && (arcNm > distToEntry);

            if (onShortFinalInsideEntry || crossingFinalInsideFloor || cannotCompleteTurns)
            {
                Log.EFRejectShortFinalCrossingInsideFloorCannotCompleteTurnsAcAlong(
                    aircraft.Callsign,
                    onShortFinalInsideEntry,
                    crossingFinalInsideFloor,
                    cannotCompleteTurns,
                    acAlongOutbound,
                    entryAlongOutbound,
                    crossTrackAbsNm,
                    angleOffFinal,
                    trackingOutbound
                );
                return new CommandResult(false, ShortFinalRefusal);
            }
        }

        // For wrong-side entry: midfield crossing then downwind entry.
        // For a pattern retarget: a base leg from the aircraft's present position onto the new
        // centerline (the ERB-no-distance shape), never a Final entry to a far waypoint.
        PatternEntryLeg effectiveEntryLeg =
            isOnWrongSide ? PatternEntryLeg.Downwind
            : isPatternRetarget ? PatternEntryLeg.Base
            : request.EntryLeg;
        double? effectiveFinalDistanceNm =
            isPatternRetarget ? retargetAlongTrackNm
            : isCloseInFinal ? closeInAlongTrack
            : isOnWrongSide ? null
            : request.FinalDistanceNm;

        // If the aircraft is airborne, heading roughly aligned with the runway,
        // near the runway (within 3nm of departure end), and NOT already close to
        // the downwind entry, override to upwind entry. This handles the go-around
        // case where the pilot should fly upwind→crosswind→downwind instead of
        // navigating directly to the downwind abeam point at the wrong heading.
        if (!aircraft.IsOnGround && !isOnWrongSide && effectiveEntryLeg == PatternEntryLeg.Downwind && waypoints is not null)
        {
            double hdgDiff = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);
            double distToDepEnd = GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.EndLatitude, runway.EndLongitude));
            double distToDownwindEntry = GeoMath.DistanceNm(aircraft.Position, new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon));
            if (hdgDiff < 30 && distToDepEnd < 3.0 && distToDownwindEntry > 1.0)
            {
                effectiveEntryLeg = PatternEntryLeg.Upwind;
            }
        }

        // Compute waypoints for the entry point check
        {
            IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
            (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
                runway,
                (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                category,
                entrySizeNm,
                circuitAltitudeOverrideFt
            );
            waypoints ??= PatternGeometry.Compute(
                new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = sizeOv,
                    AltitudeOverrideFt = altOv,
                    AirportRunways = airportRunways,
                    AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                    ActiveRunways = request.ActiveRunways,
                    Commanded = entryCommanded,
                }
            );
        }

        // ERB/ELB without a distance argument: derive FinalDistanceNm from the
        // aircraft's current along-track projection onto the extended centerline.
        // This makes BasePhase turn onto final at the aircraft's present position
        // along centerline, yielding a perpendicular base leg whose length equals
        // the current cross-track. "Enter base from present distance" — rather
        // than aiming for the standard pattern base turn point (which would force
        // a diagonal leg). Setting useAircraftPositionAsEntry skips PatternEntryPhase
        // below so BasePhase starts immediately from the aircraft's current position.
        bool useAircraftPositionAsEntry = isCloseInFinal || isPatternRetarget;
        BaseDescentFeasibility baseDescentFeasibility = BaseDescentFeasibility.Feasible;
        if (!aircraft.IsOnGround && !isOnWrongSide && effectiveEntryLeg == PatternEntryLeg.Base && effectiveFinalDistanceNm is null)
        {
            TrueHeading reciprocal = waypoints.FinalHeading.ToReciprocal();
            double alongTrackOutbound = GeoMath.AlongTrackDistanceNm(
                aircraft.Position,
                new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                reciprocal
            );
            if (alongTrackOutbound < MinimumPerpendicularBaseFinalDistanceNm(category))
            {
                return new CommandResult(false, TooCloseForBaseMessage(alongTrackOutbound, category, direction, runway));
            }

            // Altitude feasibility: can the aircraft get down to the glideslope by the
            // base-to-final rollout, descending over the base leg at its maximum pattern
            // rate? A marginal entry (up to 1.5× that rate) is still taken — the pilot's
            // remedy is to ask for S-turns or a 360, or to go around (AIM 4-4-1.b), so the
            // RPO gets a warning up front; only the physically impossible rejects.
            double crossTrackAbsNm = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(
                    aircraft.Position,
                    new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon),
                    waypoints.FinalHeading
                )
            );
            baseDescentFeasibility = EvaluateBaseDescent(aircraft, runway, category, crossTrackAbsNm, alongTrackOutbound, waypoints);
            if (baseDescentFeasibility == BaseDescentFeasibility.Infeasible)
            {
                return new CommandResult(false, "Unable, too high for base");
            }

            effectiveFinalDistanceNm = alongTrackOutbound;
            useAircraftPositionAsEntry = true;
        }

        // Only now, past every reject, tear down the running phases. Clearing earlier left a
        // rejected entry (e.g. ERB "too close for base") with a skipped, dead phase chain and an
        // aircraft flying straight ahead with no phase at all — the command must be a no-op when
        // it fails. The same reasoning is why the close-in and retarget gates above fall through
        // rather than rejecting from inside their own blocks.
        // No route to the room's active runways: this handler is not given the dispatch context.
        CommitEntryRunway(aircraft, entryPhases, runway, runwayNamed, endsClosedTraffic);
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        entryPhases.Clear(ctx);

        (double? circuitSizeOv, double? circuitAltOv) = PatternGeometry.ResolveAuthoredOverrides(
            runway,
            (request.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
            category,
            entrySizeNm,
            circuitAltitudeOverrideFt
        );
        List<Phase> circuitPhases = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = category,
                AircraftType = aircraft.AircraftType,
                WindSpeedKt = aircraft.WindSpeedKts,
                Direction = direction,
                EntryLeg = effectiveEntryLeg,
                TouchAndGo = touchAndGo,
                FinalDistanceNm = effectiveFinalDistanceNm,
                PatternSizeNm = circuitSizeOv,
                AltitudeOverrideFt = circuitAltOv,
                AirportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId),
                AuthoredRunway = AuthoredRunway(aircraft, request.GroundLayout, runway),
                ActiveRunways = request.ActiveRunways,
                Commanded = entryCommanded,
            }
        );

        var phases = new PhaseList
        {
            AssignedRunway = runway,
            ActiveApproach = BuildVisualClearanceForIfr(aircraft, runway),
            CircuitDownwindWidthNm = request.DownwindWidthNm,
            PatternAltitudeFloorFt = PatternAltitudeFloor.Carry(request.AtOrAboveFt, aircraft.Phases),
            PatternAltitudeFloorAskedLower = PatternAltitudeFloor.CarryAskedLower(request.AtOrAboveFt, aircraft.Phases),
        };
        NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runway.Designator);
        phases.LandingClearance = standingClearance;
        phases.ClearedRunwayId = standingClearedRunwayId;
        // Stamp the commanded pattern direction so a subsequent go-around preserves
        // it (GoAroundHelper otherwise defaults VFR to Left, regardless of the
        // ERD/ELB/ERB/ELD intent). Applies to wrong-side entries too — the
        // controller's clearance still names the side the pilot must rejoin on.
        phases.TrafficDirection = direction;

        // If the aircraft is airborne and far from the pattern, insert a PatternEntryPhase
        // to navigate to the entry point with descent/climb to pattern altitude.
        // For downwind entry, add a lead-in waypoint so the aircraft aligns with the
        // downwind heading before reaching the abeam point.
        if (!aircraft.IsOnGround && !isOnWrongSide)
        {
            (double entryLat, double entryLon) = useAircraftPositionAsEntry
                ? (aircraft.Position.Lat, aircraft.Position.Lon)
                : GetEntryPoint(waypoints, effectiveEntryLeg, effectiveFinalDistanceNm ?? finalEntryDistanceNm, category);
            double distToEntry = GeoMath.DistanceNm(aircraft.Position, new LatLon(entryLat, entryLon));

            // Downwind entry for an aircraft already at/past the fixed entry point: every entry
            // route targets the abeam point, and both lead-in candidates project BEHIND it
            // (ChooseDownwindLeadIn), so installing a PatternEntryPhase from here commands a
            // U-turn back up the downwind — the "about-face onto a parallel offset track" of
            // issue #352. A pilot told "enter the downwind" from alongside it just joins from
            // present position (AIM 4-3-3 pattern entries describe how to REACH the downwind,
            // not a mandatory backtrack). Skip the entry and let DownwindPhase re-intercept the
            // computed track instead.
            if (
                effectiveEntryLeg == PatternEntryLeg.Downwind
                && !useAircraftPositionAsEntry
                && IsAtOrPastDownwindEntry(aircraft, waypoints, category, entryLat, entryLon)
            )
            {
                if (circuitPhases.OfType<DownwindPhase>().FirstOrDefault() is { } presentPositionDownwind)
                {
                    presentPositionDownwind.RejoinTrack = true;
                }
            }
            else if (distToEntry > 1.0)
            {
                double? leadInLat = null;
                double? leadInLon = null;

                // For downwind entry: choose between a 45° midfield intercept (AIM 4-3-3)
                // and a straight-in join to the extended downwind leg. Score each by the
                // total heading change required along aircraft → lead-in → abeam → downwind,
                // with a penalty on any single turn >120° (discourages U-turns / looping past
                // the field).
                if (effectiveEntryLeg == PatternEntryLeg.Downwind)
                {
                    (double Lat, double Lon) leadIn = ChooseDownwindLeadIn(aircraft, runway, direction, category, waypoints, entryLat, entryLon);
                    leadInLat = leadIn.Lat;
                    leadInLon = leadIn.Lon;
                }

                // For final entry, target the glideslope altitude at the entry point
                // (not TPA). FinalApproachPhase handles glideslope tracking from there.
                double entryAltitude = waypoints.PatternAltitude;
                if (effectiveEntryLeg == PatternEntryLeg.Final)
                {
                    double entryDist = GeoMath.DistanceNm(entryLat, entryLon, waypoints.ThresholdLat, waypoints.ThresholdLon);
                    entryAltitude = GlideSlopeGeometry.AltitudeAtDistance(entryDist, runway.ElevationFt, category);
                }

                PatternEntryKind kind = ClassifyEntryKind(aircraft, runway, direction, effectiveEntryLeg);
                phases.Add(
                    new PatternEntryPhase
                    {
                        EntryLat = entryLat,
                        EntryLon = entryLon,
                        PatternAltitude = entryAltitude,
                        Kind = kind,
                        LeadInLat = leadInLat,
                        LeadInLon = leadInLon,
                    }
                );
            }
        }

        CarryLapLatches(previousActivePhase as DownwindPhase, circuitPhases, runway);
        if (request.WarnRunwayCrossing)
        {
            aircraft.Pattern.NoteRunwayCrossing(circuitPhases);
        }
        foreach (Phase phase in circuitPhases)
        {
            phases.Add(phase);
        }

        aircraft.Phases = phases;

        // The satisfied transition's altitude becomes the standing override ahead of the consume, so a pre-issued
        // clearance's own pattern altitude, the more recent assignment, still wins.
        if (satisfiedTransitionAltitude is { } satisfied)
        {
            aircraft.Pattern.SetAltitudeOverride(satisfied.AltitudeFt, phases, category, runway);
        }

        // Consume the single-shot clearance pre-issued before this entry built its circuit. It has
        // already been folded into standingClearance above; this clears the slot, warns when it named a
        // different runway than the circuit that just built, and installs the exact SG/LA terminal.
        ConsumePendingLandingClearance(aircraft, runway, request.GroundLayout);

        // The wrong-side join is built only now, from the override as the consume left it: the crossing and
        // the teardrop read that override live when they start, so the teardrop decision must see it too. The
        // wrong-side path adds no PatternEntryPhase and nothing has started, so the join heads the list.
        if (isOnWrongSide)
        {
            phases.Phases.InsertRange(
                0,
                PatternBuilder.BuildFieldCrossingPrefix(
                    new MidfieldCrossingPhase { Waypoints = waypoints },
                    waypoints,
                    category,
                    aircraft.Pattern.AltitudeOverrideFt,
                    runway.AirportElevationFt,
                    circuitPhases
                )
            );
        }

        // Consume any EXT/SA/MNA pre-arm issued before this entry built its circuit — against a queued
        // entry (e.g. EXT DOWNWIND while ERD 28R sat behind DCT VPCOL) or the next circuit of a cycle in
        // progress (EXT DOWNWIND during the touch-and-go climb-out, then a direct ERD).
        ApplyPendingEntryModifier(aircraft, circuitPhases, expectedForNextCircuit: null);

        // Marginal base entry: flyable, but only above the category's maximum pattern
        // descent rate. AIM 4-4-1.b has the pilot request an amendment (S-turns, a 360)
        // rather than press on in silence; the too-high-at-MAP go-around is the fallback.
        // Warn the RPO up front. The entry still stands.
        if (baseDescentFeasibility == BaseDescentFeasibility.Marginal)
        {
            aircraft.PendingWarnings.Add(
                $"{aircraft.Callsign} high for base to {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} — may need S-turns or a go-around"
            );
        }

        // EF capped the straight-in join at the aircraft's along-track (it can't be
        // sent outbound), but the aircraft is too high to descend over the remaining
        // cut-in + final path. Surface a controller-facing warning so the RPO can
        // call it out / pick a different approach; the clearance still stands.
        if (straightInTooHigh)
        {
            aircraft.PendingWarnings.Add(
                $"{aircraft.Callsign} unable to descend for straight-in {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} — too high"
            );
        }

        string verb =
            request.EntryLeg == PatternEntryLeg.Final
                ? "Make straight in"
                : $"Enter {(direction == PatternDirection.Left ? "left" : "right")} {request.EntryLeg.ToString().ToLowerInvariant()}";
        string distStr = request.FinalDistanceNm is not null ? $" ({request.FinalDistanceNm:G}nm final)" : "";
        string sideStr = isOnWrongSide ? " (crossing midfield)" : "";
        string widthStr = request.DownwindWidthNm is { } widthNm ? $", {widthNm.ToString("0.##", CultureInfo.InvariantCulture)} mile downwind" : "";
        return CommandDispatcher.Ok(
            $"{verb}{RunwayClause(aircraft.Phases?.AssignedRunway, request.RunwayId is not null)}{distStr}{widthStr}{FloorClause(request)}{sideStr}"
        );
    }

    /// <summary>The entry's "at or above" altitude as its result reads it (", at or above 2500"); empty without one.</summary>
    private static string FloorClause(EnterPatternRequest request) =>
        request.AtOrAboveFt is { } floorFt ? $", at or above {PhraseologyVerbalizer.CompactAltitude((int)floorFt)}" : "";

    /// <summary>
    /// Whether the aircraft holds a takeoff clearance: one stored during taxi (<see cref="PhaseList.DepartureClearance"/> of
    /// takeoff type), or a takeoff phase ahead of it (or running) with no line-up-and-wait still waiting on the clearance before
    /// it. A line-up-and-wait clearance, stored or built, is not one (7110.65 3-9-4).
    /// </summary>
    private static bool HasTakeoffClearance(AircraftState aircraft)
    {
        PhaseList? phases = aircraft.Phases;
        if (phases is null)
        {
            return false;
        }

        if (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
        {
            return true;
        }

        for (int i = Math.Max(phases.CurrentIndex, 0); i < phases.Phases.Count; i++)
        {
            switch (phases.Phases[i])
            {
                case LinedUpAndWaitingPhase { HasTakeoffClearance: false }:
                    return false;
                case TakeoffPhase or HelicopterTakeoffPhase:
                    return true;
            }
        }

        return false;
    }

    private static bool IsOnRunwayInLandingOrOption(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase
            is LandingPhase
                or HelicopterLandingPhase
                or TouchAndGoPhase
                or StopAndGoPhase
                or LowApproachPhase
                or GoAroundPhase;

    /// <summary>
    /// A traffic pattern given to a departure still on the ground before its takeoff clearance is refused, with or without a
    /// runway: a named runway would move the runway it lines up on. The takeoff clearance carries the pattern instead
    /// (<c>CTO MLT</c> / <c>CTO MLT 28L</c>). An aircraft on the runway in a landing or option (a touch-and-go roll) is flying
    /// the pattern, not departing, and keeps taking it.
    /// </summary>
    private static CommandResult? RefuseBeforeTakeoffClearance(AircraftState aircraft, PatternDirection newDirection, string? runwayId)
    {
        if (!aircraft.IsOnGround || IsOnRunwayInLandingOrOption(aircraft) || HasTakeoffClearance(aircraft))
        {
            return null;
        }

        string verb = newDirection == PatternDirection.Left ? "MLT" : "MRT";
        string runwaySuffix = runwayId is null ? "" : $" {RunwayIdentifier.ToDisplayDesignator(runwayId)}";
        return new CommandResult(false, $"Can't assign a traffic pattern before takeoff clearance; use CTO {verb}{runwaySuffix}");
    }

    /// <summary>
    /// MLT/MRT to a departure on the ground that already holds its takeoff clearance re-states that clearance's departure as
    /// closed traffic, exactly as if it had been <c>CTO MLT 28L</c>: the aircraft departs the runway it was cleared for and flies
    /// the named runway's circuit after it. A clearance stored for the end of the taxi has its departure replaced (the taxi
    /// builds the circuit from it); one already built into phases has its circuit (or initial climb) rebuilt after the takeoff.
    /// Traffic direction and runway in use are separate items (7110.65 3-10-1.a/b), so a bare MLT/MRT keeps the pattern runway
    /// the clearance already names, and on that runway its pattern altitude; naming another runway drops the altitude given
    /// for the old one. Null when the aircraft is airborne, on the runway in a landing or option, or a helicopter (its takeoff
    /// keeps the plain pattern-direction path).
    /// </summary>
    private static CommandResult? TryRestateTakeoffClearanceCircuit(
        AircraftState aircraft,
        PatternDirection newDirection,
        string? runwayId,
        int? altitudeOverride,
        ActiveRunways activeRunways
    )
    {
        if (
            !aircraft.IsOnGround
            || IsOnRunwayInLandingOrOption(aircraft)
            || (AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter)
            || aircraft.Phases is not { } phases
        )
        {
            return null;
        }

        RunwayInfo? namedRunway = null;
        if ((runwayId is not null) && !TryResolvePatternRunway(aircraft, runwayId, out namedRunway, out CommandResult? unresolved))
        {
            return unresolved;
        }

        return phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff } stored
            ? RestateStoredClearance(aircraft, phases, stored, newDirection, namedRunway, altitudeOverride)
            : RebuildTakeoffClearanceCircuit(aircraft, phases, newDirection, namedRunway, altitudeOverride, activeRunways);
    }

    /// <summary>
    /// The stored half of <see cref="TryRestateTakeoffClearanceCircuit"/>: the takeoff clearance stored for the end of the taxi
    /// has its departure replaced by the re-stated closed traffic, which the taxi builds into phases when it reaches the runway.
    /// </summary>
    private static CommandResult RestateStoredClearance(
        AircraftState aircraft,
        PhaseList phases,
        DepartureClearanceInfo stored,
        PatternDirection direction,
        RunwayInfo? namedRunway,
        int? altitudeOverride
    )
    {
        var previous = stored.Departure as ClosedTrafficDeparture;
        bool runwayChanged = ClearAltitudeOverrideOnRunwayChange(aircraft, phases, namedRunway, stored.PatternRunway ?? phases.AssignedRunway);
        int? altitude = RestatedPatternAltitude(altitudeOverride, runwayChanged, previous?.PatternAltitude);
        RunwayInfo? patternRunway = namedRunway ?? stored.PatternRunway;
        phases.DepartureClearance = new DepartureClearanceInfo
        {
            Type = stored.Type,
            Departure = new ClosedTrafficDeparture(direction, patternRunway?.Designator, altitude)
            {
                PatternAltitudeText = RestatedPatternAltitudeText(altitudeOverride, runwayChanged, previous),
            },
            AssignedAltitude = stored.AssignedAltitude,
            PatternRunway = patternRunway,
            PreClearedHoldShortNodeIds = stored.PreClearedHoldShortNodeIds,
        };
        return CommandDispatcher.Ok(
            $"Make {DirectionWord(direction)} traffic{RunwayClause(patternRunway ?? phases.AssignedRunway, namedRunway is not null)}"
        );
    }

    /// <summary>
    /// The built half of <see cref="TryRestateTakeoffClearanceCircuit"/>: everything after the takeoff phase (the initial climb or
    /// an earlier circuit) is replaced by the re-stated closed traffic's circuit from the runway the clearance departs. With no
    /// altitude given on the same pattern runway, the pattern altitude override already set is kept. A takeoff with no runway to
    /// roll on is refused: the plain pattern-direction path would write the pattern runway into the runway the takeoff reads.
    /// Null when no takeoff is ahead.
    /// </summary>
    private static CommandResult? RebuildTakeoffClearanceCircuit(
        AircraftState aircraft,
        PhaseList phases,
        PatternDirection direction,
        RunwayInfo? namedRunway,
        int? altitudeOverride,
        ActiveRunways activeRunways
    )
    {
        int takeoffIdx = phases.Phases.FindIndex(Math.Max(phases.CurrentIndex, 0), p => p is TakeoffPhase);
        if (takeoffIdx < 0)
        {
            return null;
        }

        if ((phases.DepartureRunway ?? phases.AssignedRunway) is not { } takeoffRunway)
        {
            return new CommandResult(false, "Can't change the traffic pattern: no takeoff runway for the cleared departure");
        }

        var previous = ((TakeoffPhase)phases.Phases[takeoffIdx]).Departure as ClosedTrafficDeparture;
        bool runwayChanged = ClearAltitudeOverrideOnRunwayChange(aircraft, phases, namedRunway, phases.PatternRunway ?? takeoffRunway);
        var departure = new ClosedTrafficDeparture(direction, (namedRunway ?? phases.PatternRunway)?.Designator, altitudeOverride)
        {
            PatternAltitudeText = RestatedPatternAltitudeText(altitudeOverride, runwayChanged, previous),
        };
        phases.Phases.RemoveRange(takeoffIdx + 1, phases.Phases.Count - takeoffIdx - 1);
        SetRestatedDeparture(phases, takeoffIdx, departure);

        DepartureClearanceHandler.ApplyCircuitDeparture(
            aircraft,
            phases,
            new ApplyCircuitDepartureRequest
            {
                Departure = departure,
                FallbackRunway = takeoffRunway,
                AssignedAltitude = null,
                RemoveInitialClimb = true,
                ActiveRunways = activeRunways,
            }
        );
        return CommandDispatcher.Ok(
            $"Make {DirectionWord(direction)} traffic{RunwayClause(aircraft.Phases?.AssignedRunway, namedRunway is not null)}"
        );
    }

    /// <summary>Hands the re-stated departure to the line-up-and-wait and takeoff phases from the current one to the takeoff.</summary>
    private static void SetRestatedDeparture(PhaseList phases, int takeoffIdx, ClosedTrafficDeparture departure)
    {
        for (int i = Math.Max(phases.CurrentIndex, 0); i <= takeoffIdx; i++)
        {
            switch (phases.Phases[i])
            {
                case LinedUpAndWaitingPhase luaw:
                    luaw.Departure = departure;
                    break;
                case TakeoffPhase takeoff:
                    takeoff.SetAssignedDeparture(departure);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="namedRunway"/> moves the pattern off <paramref name="previousPatternRunway"/>; when it does, the
    /// pattern altitude override is cleared (different runway, different pattern altitude), as the airborne path does.
    /// </summary>
    private static bool ClearAltitudeOverrideOnRunwayChange(
        AircraftState aircraft,
        PhaseList phases,
        RunwayInfo? namedRunway,
        RunwayInfo? previousPatternRunway
    )
    {
        bool changed =
            (namedRunway is not null)
            && !string.Equals(namedRunway.Designator, previousPatternRunway?.Designator, StringComparison.OrdinalIgnoreCase);
        if (changed)
        {
            aircraft.Pattern.SetAltitudeOverride(null, phases, AircraftCategorization.Categorize(aircraft.AircraftType), namedRunway);
        }

        return changed;
    }

    /// <summary>The altitude given, else the previous pattern altitude when the pattern stays on its runway.</summary>
    private static int? RestatedPatternAltitude(int? given, bool runwayChanged, int? previous) => runwayChanged ? given : given ?? previous;

    /// <summary>
    /// The typed pattern-altitude token the re-stated departure carries: the previous departure's when its altitude is inherited
    /// (none given, same pattern runway). A given altitude arrives as feet only, so it carries none and is described from them.
    /// </summary>
    private static string? RestatedPatternAltitudeText(int? given, bool runwayChanged, ClosedTrafficDeparture? previous) =>
        (given is null) && !runwayChanged ? previous?.PatternAltitudeText : null;

    private static string DirectionWord(PatternDirection direction) => direction == PatternDirection.Left ? "left" : "right";

    /// <summary>
    /// Resolves a pattern runway named on MLT/MRT at the aircraft's airport: true with <paramref name="runway"/> set, false with
    /// <paramref name="refusal"/> set when there is no airport context or no such runway.
    /// </summary>
    private static bool TryResolvePatternRunway(
        AircraftState aircraft,
        string runwayId,
        [NotNullWhen(true)] out RunwayInfo? runway,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        runway = null;
        refusal = null;
        string airportId = ResolveAirportContext(aircraft);
        if (string.IsNullOrEmpty(airportId))
        {
            refusal = new CommandResult(false, "No airport context to resolve runway");
            return false;
        }

        runway = NavigationDatabase.Instance.GetRunway(airportId, runwayId);
        if (runway is null)
        {
            refusal = new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} not found at {airportId}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The runway a pattern entry flies: the one <paramref name="runwayId"/> names, else the aircraft's assigned runway.
    /// Resolves only; nothing on the aircraft changes (see <see cref="CommitEntryRunway"/>).
    /// </summary>
    private static bool TryResolveEntryRunway(
        AircraftState aircraft,
        string? runwayId,
        [NotNullWhen(true)] out RunwayInfo? runway,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        if (runwayId is not null)
        {
            return TryResolvePatternRunway(aircraft, runwayId, out runway, out refusal);
        }

        runway = aircraft.Phases?.AssignedRunway;
        if (runway is null)
        {
            refusal = new CommandResult(false, "No assigned runway for pattern entry");
            return false;
        }

        refusal = null;
        return true;
    }

    /// <summary>
    /// Writes a pattern entry onto the aircraft once it can no longer be refused: installs <paramref name="phases"/>, ends
    /// closed traffic when <paramref name="endsClosedTraffic"/>, and, when the entry named its runway, assigns it and syncs
    /// the destination runway and the active STAR's runway transition with it.
    /// </summary>
    private static void CommitEntryRunway(AircraftState aircraft, PhaseList phases, RunwayInfo runway, bool runwayNamed, bool endsClosedTraffic)
    {
        aircraft.Phases = phases;

        // A full-stop final entry with no standing clearance ends closed traffic: the aircraft has left the pattern (or
        // never entered it), so its persistent direction must not make the next entry a touch-and-go. Go-around geometry
        // still reads the transient Phases.TrafficDirection.
        if (endsClosedTraffic)
        {
            aircraft.Pattern.TrafficDirection = null;
        }

        if (!runwayNamed)
        {
            return;
        }

        phases.AssignedRunway = runway;
        NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runway.Designator);

        // Changing runway clears an altitude override given for another one, as MLT and MRT do.
        if ((aircraft.Pattern.AltitudeOverrideFt is not null) && (aircraft.Pattern.AltitudeOverrideFor(runway) is null))
        {
            aircraft.Pattern.SetAltitudeOverride(null, phases, AircraftCategorization.Categorize(aircraft.AircraftType), runway);
        }
    }

    internal static CommandResult TryChangePatternDirection(
        AircraftState aircraft,
        PatternDirection newDirection,
        string? runwayId,
        int? altitudeOverride,
        ActiveRunways activeRunways,
        AirportGroundLayout? groundLayout
    )
    {
        // Captured before the resolution below overwrites them: the runway and direction the aircraft
        // was flying decide whether this is a runway switch and, for a crossover, where its current
        // leg runs.
        RunwayInfo? previousAssignedRunway = aircraft.Phases?.AssignedRunway;
        PatternDirection? previousDirection =
            aircraft.Phases?.TrafficDirection
            ?? CurrentLegWaypoints(aircraft.Phases?.CurrentPhase)?.Direction
            ?? FirstPendingDownwindDirection(aircraft.Phases);
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);

        if (RefuseBeforeTakeoffClearance(aircraft, newDirection, runwayId) is { } refusal)
        {
            return refusal;
        }

        if (TryRestateTakeoffClearanceCircuit(aircraft, newDirection, runwayId, altitudeOverride, activeRunways) is { } restated)
        {
            return restated;
        }

        // Resolve runway from argument if provided
        if (runwayId is not null)
        {
            if (!TryResolvePatternRunway(aircraft, runwayId, out RunwayInfo? resolved, out CommandResult? unresolved))
            {
                return unresolved;
            }

            aircraft.Phases ??= new PhaseList();
            bool runwayChanged = !string.Equals(aircraft.Phases.ClearedRunwayId, resolved.Designator, StringComparison.OrdinalIgnoreCase);
            aircraft.Phases.AssignedRunway = resolved;
            // The pattern runway moves with the assignment. Leaving the old one behind let the
            // auto-cycle (PatternRunway ?? AssignedRunway) build the next circuit on the runway the
            // aircraft was told to leave.
            aircraft.Phases.PatternRunway = resolved;
            // This instruction replaces any option-clearance transition armed before it, and the altitude that
            // transition deferred with it.
            aircraft.Phases.TransitionPatternAltitude = null;
            NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, resolved.Designator);
            // Changing runway clears altitude override — different runway, different TPA
            aircraft.Pattern.SetAltitudeOverride(null, aircraft.Phases, category, resolved);
            ClearCircuitAltitudeOnRunwayChange(aircraft.Phases, previousAssignedRunway, resolved);

            // A landing clearance names a runway (7110.65 §3-10-5), so sending the aircraft around a
            // pattern for a different one voids it — the controller has to clear it again. Without this
            // the aircraft keeps the clearance all the way to a touchdown it was never cleared for:
            // FinalApproachPhase.HasLandingClearance reads only the clearance type, never the runway.
            if (runwayChanged && aircraft.Phases.ClearedRunwayId is not null)
            {
                aircraft.Phases.LandingClearance = null;
                aircraft.Phases.ClearedRunwayId = null;
            }
        }

        // Set explicit altitude override if provided. The most recent assignment (AIM 4-4-10.a) also replaces
        // an altitude an option clearance deferred to an armed transition; without an altitude the deferral is
        // left alone, and a named runway disarmed it above.
        if (altitudeOverride is not null)
        {
            aircraft.Pattern.SetAltitudeOverride(altitudeOverride, aircraft.Phases, category, aircraft.Phases?.AssignedRunway);
            aircraft.Phases?.TransitionPatternAltitude = null;
        }

        if (aircraft.Phases?.AssignedRunway is null)
        {
            return new CommandResult(false, "No assigned runway");
        }

        RunwayInfo runway = aircraft.Phases.AssignedRunway;
        // An ELD/ERD width stays for this circuit only while it keeps its runway and side; the leg being flown keeps it either way.
        double? flownWidthNm = aircraft.Phases.CircuitDownwindWidthNm;
        if (!KeepsCircuitWidth(previousAssignedRunway, previousDirection, runway, newDirection))
        {
            aircraft.Phases.CircuitDownwindWidthNm = null;
        }

        IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
        (double? sizeOv, double? altOv) = ResolvePatternOverrides(aircraft, runway, groundLayout);
        PatternWaypoints waypoints = ComputePatternWaypoints(aircraft, runway, newDirection, groundLayout, activeRunways: activeRunways);

        // Set traffic direction — aircraft is now in pattern mode. Stamp both the
        // transient PhaseList field (current circuit) and the persistent
        // AircraftPattern field (survives FH/TR/TL phase clearing and ERB/ELB
        // single-approach overrides) so future auto-cycles honor the controller
        // intent without requiring a re-issue.
        aircraft.Phases.TrafficDirection = newDirection;
        aircraft.Pattern.TrafficDirection = newDirection;

        // MLT/MRT during a go-around converts the climb-out into a pattern go-around: the aircraft
        // levels 300ft below pattern altitude (AIM 4-3-2) instead of running out to the 2000ft-AGL
        // self-clear. Clearing the upcoming phases leaves the go-around last, which is what arms
        // PhaseRunner's auto-cycle to append the circuit once the climb-out completes — that path
        // carries the pre-go-around landing intent, resolves the authored pattern altitude, and
        // clears the stale landing clearance, none of which a circuit spliced in here would do.
        if (!aircraft.IsOnGround && aircraft.Phases.CurrentPhase is GoAroundPhase activeGoAround)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext goAroundCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout ?? aircraft.Ground.Layout);
            activeGoAround.RetargetForPatternClimbOut(goAroundCtx, (int)(waypoints.PatternAltitude - UpwindPhase.PatternHandoffMarginFt));
            aircraft.Phases.ReplaceUpcoming([]);

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.ChangePatternDirectionRetargetedActiveGoAroundAs(aircraft.Callsign, newDirection, runway.Designator);
            }

            string dirStrGoAround = DirectionWord(newDirection);
            return CommandDispatcher.Ok($"Make {dirStrGoAround} traffic{RunwayClause(aircraft.Phases?.AssignedRunway, runwayId is not null)}");
        }

        // When the aircraft has an Active standard pattern leg, rebuild the
        // chain so the active phase gets a fresh OnStart with the new
        // waypoints. PatternBuilder.UpdateWaypoints only swaps the
        // Waypoints reference on each phase — Crosswind/Upwind/Downwind/Base
        // cache target lat/lon/heading at OnStart and write
        // Targets.TargetTrueHeading once, so an active phase keeps flying to
        // the old target if we don't rebuild. Skips ground / non-pattern-leg
        // phases (Takeoff / FinalApproach / Landing / TouchAndGo /
        // PatternEntry / MidfieldCrossing) — those keep the existing
        // UpdateWaypoints path so a later still-Pending leg picks up the new
        // waypoints in its own OnStart.
        PatternEntryLeg? currentLeg = GetCurrentPatternLeg(aircraft.Phases.CurrentPhase);
        if (!aircraft.IsOnGround && currentLeg is { } activeLeg)
        {
            // The runway the aircraft is really flying comes from the active leg's own geometry, not
            // from the PhaseList metadata: an auto-cycle can leave AssignedRunway naming one runway
            // while the circuit it built belongs to another.
            RunwayInfo? previousRunway =
                ResolveFlownRunway(CurrentLegWaypoints(aircraft.Phases.CurrentPhase), airportRunways) ?? previousAssignedRunway;
            var legSwitch = new PatternLegSwitch(
                activeLeg,
                previousRunway,
                previousDirection ?? newDirection,
                (previousRunway is not null) && !string.Equals(previousRunway.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase),
                IsOnWrongSideForPattern(aircraft.Position, runway, newDirection)
            )
            {
                FlownWidthNm = flownWidthNm,
            };

            List<Phase> rebuiltChain = BuildActiveLegChain(
                aircraft,
                groundLayout,
                legSwitch,
                runway,
                newDirection,
                waypoints,
                category,
                sizeOv,
                altOv,
                airportRunways,
                activeRunways: activeRunways
            );

            CarryLapLatches(aircraft.Phases.CurrentPhase as DownwindPhase, rebuiltChain, runway);
            aircraft.Pattern.NoteRunwayCrossing(rebuiltChain);
            ApplyRebuiltPatternChain(aircraft, runway, newDirection, rebuiltChain);

            Log.ChangePatternDirectionRebuiltChainFromForFlown(
                aircraft.Callsign,
                activeLeg,
                newDirection,
                runway.Designator,
                previousRunway?.Designator ?? "?",
                legSwitch.RunwaySwitch,
                legSwitch.WrongSide
            );

            string dirStrRebuild = DirectionWord(newDirection);
            string rebuildRunway = RunwayClause(aircraft.Phases?.AssignedRunway, runwayId is not null);
            return CommandDispatcher.Ok($"Make {dirStrRebuild} traffic{rebuildRunway}{MidfieldCrossingLabel(rebuiltChain)}");
        }

        // Update waypoints on existing pattern phases. A queued field crossing then holds the refreshed pattern altitude,
        // so its teardrop decision is taken again on it (the override was set before these waypoints existed).
        bool hasPatternPhases = PatternBuilder.UpdateWaypoints(aircraft.Phases, waypoints);
        PatternBuilder.ReconcileFieldCrossingPrefix(aircraft.Phases, category, aircraft.Pattern.AltitudeOverrideFt);

        // An on-ground aircraft with no pattern phases (taxiing, holding short, crossing a runway,
        // lined up and waiting) only pre-arms the direction — stamped on Pattern/Phases.TrafficDirection
        // above. Splicing a circuit here makes an airborne leg the next phase after the current ground
        // phase completes, and the aircraft "flies" the upwind leg on the pavement: it accelerates with
        // no TakeoffPhase to rotate it and runs off the runway end. The departure-clearance path builds
        // the circuit in the right place (after TakeoffPhase) when the aircraft actually departs.
        if (!hasPatternPhases && aircraft.IsOnGround)
        {
            string dirStrGround = DirectionWord(newDirection);
            return CommandDispatcher.Ok($"Make {dirStrGround} traffic{RunwayClause(aircraft.Phases?.AssignedRunway, runwayId is not null)}");
        }

        // If no pattern phases exist yet (a departure told to stay in closed traffic), append a full
        // circuit after the current phase. A go-around never lands here — it returns above, letting
        // PhaseRunner's auto-cycle build the circuit once the climb-out completes.
        if (!hasPatternPhases)
        {
            List<Phase> circuit = PatternBuilder.BuildCircuit(
                new PatternCircuitRequest
                {
                    Runway = runway,
                    Category = category,
                    AircraftType = aircraft.AircraftType,
                    WindSpeedKt = aircraft.WindSpeedKts,
                    Direction = newDirection,
                    EntryLeg = PatternEntryLeg.Upwind,
                    TouchAndGo = true,
                    FinalDistanceNm = null,
                    PatternSizeNm = sizeOv,
                    AltitudeOverrideFt = altOv,
                    AirportRunways = airportRunways,
                    AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                    ActiveRunways = activeRunways,
                    Commanded = CircuitCommanded(aircraft),
                }
            );
            aircraft.Pattern.NoteRunwayCrossing(circuit);
            aircraft.Phases.InsertAfterCurrent(circuit);

            // A modifier queued for the circuit the climb-out would auto-append belongs to this one now,
            // as does a bare EXT's one-shot upwind extension, exactly as PhaseRunner's auto-cycle applies both.
            ConsumeExtendNextUpwind(aircraft, circuit);
            ApplyPendingEntryModifier(aircraft, circuit, expectedForNextCircuit: true);

            // On a completed chain the insert lands at the current index with nothing to start it
            // (an active chain's current phase is Active and takes the normal advance path).
            // Activate it in place so the circuit flies this tick — never PhaseList.Start, which
            // rewinds to index 0 and re-runs the completed prefix.
            if (aircraft.Phases.CurrentPhase is { Status: PhaseStatus.Pending } spliced)
            {
                // No route to the room's active runways: this handler is not given the dispatch context.
                PhaseContext splicedCtx = CommandDispatcher.BuildMinimalContext(
                    aircraft,
                    ActiveRunways.Empty,
                    groundLayout ?? aircraft.Ground.Layout
                );
                spliced.Status = PhaseStatus.Active;
                spliced.OnStart(splicedCtx);
            }
        }
        else
        {
            // Replace any pending LandingPhase with TouchAndGoPhase
            // since the aircraft is now in pattern mode.
            // Don't override specific approach instructions (SG/LA).
            for (int i = 0; i < aircraft.Phases.Phases.Count; i++)
            {
                if (aircraft.Phases.Phases[i] is LandingPhase { Status: PhaseStatus.Pending })
                {
                    aircraft.Phases.Phases[i] = new TouchAndGoPhase();
                    break;
                }
            }
        }

        string dirStr = DirectionWord(newDirection);
        string runwayClause = RunwayClause(aircraft.Phases.AssignedRunway, runwayId is not null);
        return CommandDispatcher.Ok($"Make {dirStr} traffic{runwayClause}{MidfieldCrossingLabel(aircraft.Phases.Phases)}");
    }

    /// <summary>
    /// The runway clause of a pattern RSP: inline (", Runway 28R") when the pilot's readback names it, which it does when the
    /// controller typed it; otherwise the assigned runway as an RPO-only parenthetical (" (Runway 28R)"); empty with none.
    /// </summary>
    private static string RunwayClause(RunwayInfo? runway, bool readbackNamesRunway)
    {
        if (readbackNamesRunway || (runway is null))
        {
            return CommandDispatcher.RunwayLabel(runway);
        }

        return $" (Runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)})";
    }

    /// <summary>
    /// The " (crossing midfield)" suffix <see cref="TryEnterPattern"/> appends, for a pattern-direction
    /// change whose chain crosses the field. Flying an aircraft across the runway is exactly the
    /// "unexpected maneuver" AIM 4-3-5 has the controller informed of, and the RPO only ever sees the
    /// command's own result text — a crossing that goes unannounced there is a surprise on the radar.
    /// Completed crossings are ignored: the suffix describes what the aircraft is about to fly.
    /// </summary>
    private static string MidfieldCrossingLabel(IEnumerable<Phase> chain) =>
        chain.Any(p => p is MidfieldCrossingPhase { Status: PhaseStatus.Pending or PhaseStatus.Active }) ? MidfieldCrossingSuffix : "";

    /// <summary>
    /// A chain that re-creates this lap's downwind keeps the lap's latches: the chain's first downwind takes those of
    /// <paramref name="replaced"/> when both are on <paramref name="runway"/> and on the same side. Its <c>REPORT MIDFIELD</c>
    /// latch, so the lap is not reported twice; and, unless the new downwind is extended (an <c>EXT DOWNWIND</c> on base, which
    /// never counts a follow give-up), the follow give-up's restart mark. Another runway, or the other side of the same runway,
    /// is a new downwind: it starts clear, may report once with its own designator and side, and counts from its base point.
    /// </summary>
    private static void CarryLapLatches(DownwindPhase? replaced, List<Phase> chain, RunwayInfo runway)
    {
        if (
            (replaced is not { Waypoints: { } replacedWaypoints })
            || (chain.OfType<DownwindPhase>().FirstOrDefault() is not { Waypoints: { } newWaypoints } newDownwind)
            || (replacedWaypoints.Direction != newWaypoints.Direction)
            || !string.Equals(
                ResolveFlownRunway(replacedWaypoints, NavigationDatabase.Instance.GetRunways(runway.AirportId))?.Designator,
                runway.Designator,
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return;
        }

        newDownwind.MidfieldReportIssued |= replaced.MidfieldReportIssued;
        if (!newDownwind.IsExtended)
        {
            newDownwind.CarryExtendedLeadMark(replaced);
        }
    }

    /// <summary>Result-text suffix for a chain that crosses the field, shared by every clearance that can build one.</summary>
    private const string MidfieldCrossingSuffix = " (crossing midfield)";

    // Aircraft is on the "wrong side" of the runway for the requested pattern
    // direction when its along-track projection onto the crosswind-heading
    // (the bearing perpendicular to the runway pointing toward the pattern
    // side) is negative — i.e. it is on the opposite side of the threshold
    // axis from where the pattern lives. The signed offset keeps this
    // side-aware: an aircraft displaced toward the pattern side (positive) is
    // never wrong-side. A WrongSidePatternDeadbandNm deadband treats an
    // aircraft essentially on the extended centerline (e.g. climbing out on
    // the upwind leg, offset ≈ 0) as NOT wrong-side, so a same-runway direction
    // change there flies standard closed traffic instead of an immediate
    // midfield crossing. The side decides which pattern an aircraft joins; a
    // command that also switches runways picks its transition from the leg it
    // is flying (see PatternLegSwitch / BuildActiveLegChain) rather than from
    // the side alone.
    private static bool IsOnWrongSideForPattern(LatLon position, RunwayInfo runway, PatternDirection direction)
    {
        TrueHeading crosswindHdg = direction == PatternDirection.Right ? runway.TrueHeading + 90.0 : runway.TrueHeading - 90.0;
        double patternSideOffset = GeoMath.AlongTrackDistanceNm(
            position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            crosswindHdg
        );
        return patternSideOffset < -WrongSidePatternDeadbandNm;
    }

    /// <summary>
    /// What the aircraft is flying when an MLT/MRT lands on an active pattern leg: the leg itself,
    /// the runway and direction that leg belongs to, whether the command names a different runway,
    /// and whether the aircraft is on the wrong side for the new pattern.
    /// </summary>
    private readonly record struct PatternLegSwitch(
        PatternEntryLeg ActiveLeg,
        RunwayInfo? PreviousRunway,
        PatternDirection PreviousDirection,
        bool RunwaySwitch,
        bool WrongSide
    )
    {
        /// <summary>The ELD/ERD downwind width of the leg being flown, before the switch; null for none.</summary>
        public double? FlownWidthNm { get; init; }
    }

    /// <summary>
    /// The replacement chain for an MLT/MRT issued on an active pattern leg.
    ///
    /// <para>A runway switch from a leg transitions leg to leg rather than re-entering the pattern
    /// from outside it: from the upwind the aircraft continues its climb-out and turns crosswind
    /// beyond both departure ends (AIM 4-3-2), and from the downwind it crosses over at midfield or
    /// rejoins the parallel's offset downwind. Everything else — a same-runway direction change, a
    /// crosswind or base leg — keeps the established wrong-side crossing / same-side rebuild.</para>
    /// </summary>
    private static List<Phase> BuildActiveLegChain(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        PatternLegSwitch legSwitch,
        RunwayInfo runway,
        PatternDirection newDirection,
        PatternWaypoints newWaypoints,
        AircraftCategory category,
        double? sizeOv,
        double? altOv,
        IReadOnlyList<RunwayInfo>? airportRunways,
        ActiveRunways activeRunways
    )
    {
        if (legSwitch.RunwaySwitch && (legSwitch.PreviousRunway is { } flownRunway))
        {
            if (legSwitch.ActiveLeg == PatternEntryLeg.Upwind)
            {
                return PatternBuilder.BuildRunwayTransitionCircuit(
                    new RunwayTransitionCircuitRequest
                    {
                        FlownRunway = flownRunway,
                        PatternRunway = runway,
                        Category = category,
                        AircraftType = aircraft.AircraftType,
                        WindSpeedKt = aircraft.WindSpeedKts,
                        Direction = newDirection,
                        TouchAndGo = true,
                        PatternSizeNm = sizeOv,
                        AltitudeOverrideFt = altOv,
                        AirportRunways = airportRunways,
                        FlownAuthoredRunway = AuthoredRunway(aircraft, groundLayout, flownRunway),
                        PatternAuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                        ActiveRunways = activeRunways,
                        Commanded = CircuitCommanded(aircraft),
                    }
                );
            }

            if (legSwitch.ActiveLeg == PatternEntryLeg.Downwind)
            {
                return BuildDownwindSwitchChain(
                    aircraft,
                    groundLayout,
                    legSwitch,
                    runway,
                    newDirection,
                    newWaypoints,
                    category,
                    sizeOv,
                    altOv,
                    airportRunways,
                    activeRunways
                );
            }
        }

        return legSwitch.WrongSide
            ? BuildWrongSideJoin(
                aircraft,
                groundLayout,
                runway,
                newDirection,
                newWaypoints,
                category,
                sizeOv,
                altOv,
                airportRunways,
                crossing: null,
                activeRunways: activeRunways
            )
            : BuildSameSideRebuild(
                aircraft,
                groundLayout,
                legSwitch.ActiveLeg,
                runway,
                newDirection,
                category,
                sizeOv,
                altOv,
                airportRunways,
                rejoinTrack: false,
                activeRunways: activeRunways
            );
    }

    /// <summary>
    /// Runway switch off an active downwind. Same side: the parallel's downwind is laterally offset,
    /// so the rebuilt leg re-intercepts its track. Opposite side, two parallel runways: the aircraft flies
    /// its current downwind out to midfield and crosses the field there at pattern altitude, turning
    /// toward the field (AIM 4-3-3 — the +500 ft crossing height is an entry rule for aircraft
    /// arriving from outside the pattern, and this one is already in it). Past midfield there is no
    /// downwind left to fly, so the crossing starts immediately. A pair that is not parallel keeps the
    /// established wrong-side crossing.
    /// </summary>
    private static List<Phase> BuildDownwindSwitchChain(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        PatternLegSwitch legSwitch,
        RunwayInfo runway,
        PatternDirection newDirection,
        PatternWaypoints newWaypoints,
        AircraftCategory category,
        double? sizeOv,
        double? altOv,
        IReadOnlyList<RunwayInfo>? airportRunways,
        ActiveRunways activeRunways
    )
    {
        RunwayInfo flownRunway = legSwitch.PreviousRunway!;
        if (!legSwitch.WrongSide)
        {
            return BuildSameSideRebuild(
                aircraft,
                groundLayout,
                PatternEntryLeg.Downwind,
                runway,
                newDirection,
                category,
                sizeOv,
                altOv,
                airportRunways,
                rejoinTrack: true,
                activeRunways: activeRunways
            );
        }

        if (!RunwayGeometry.AreParallelRunways(flownRunway, runway))
        {
            return BuildWrongSideJoin(
                aircraft,
                groundLayout,
                runway,
                newDirection,
                newWaypoints,
                category,
                sizeOv,
                altOv,
                airportRunways,
                crossing: null,
                activeRunways: activeRunways
            );
        }

        var crossing = new MidfieldCrossingPhase
        {
            Waypoints = newWaypoints,
            CrossAtPatternAltitude = true,
            InitialTurn = legSwitch.PreviousDirection == PatternDirection.Left ? TurnDirection.Left : TurnDirection.Right,
        };
        List<Phase> chain = BuildWrongSideJoin(
            aircraft,
            groundLayout,
            runway,
            newDirection,
            newWaypoints,
            category,
            sizeOv,
            altOv,
            airportRunways,
            crossing,
            activeRunways: activeRunways
        );

        PatternWaypoints flownWaypoints = ComputeFlownWaypoints(
            aircraft,
            groundLayout,
            flownRunway,
            legSwitch,
            category,
            airportRunways,
            activeRunways: activeRunways
        );
        double aircraftAlongTrack = GeoMath.AlongTrackDistanceNm(
            aircraft.Position,
            new LatLon(flownWaypoints.ThresholdLat, flownWaypoints.ThresholdLon),
            flownWaypoints.DownwindHeading
        );
        if (aircraftAlongTrack < PatternGeometry.MidfieldAlongTrackNm(flownWaypoints) - DownwindPhase.MidfieldLeadNm)
        {
            chain.Insert(0, new DownwindPhase { Waypoints = flownWaypoints, ExitAtMidfield = true });
        }

        return chain;
    }

    /// <summary>
    /// Cross the field and join the downwind on the correct (new) pattern side — the established
    /// wrong-side path, shared with <see cref="TryEnterPattern"/>'s. <paramref name="crossing"/>
    /// carries a pre-built crossing when the caller needs one with its own altitude / turn rules.
    /// </summary>
    private static List<Phase> BuildWrongSideJoin(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        RunwayInfo runway,
        PatternDirection newDirection,
        PatternWaypoints newWaypoints,
        AircraftCategory category,
        double? sizeOv,
        double? altOv,
        IReadOnlyList<RunwayInfo>? airportRunways,
        MidfieldCrossingPhase? crossing,
        ActiveRunways activeRunways
    )
    {
        List<Phase> circuit = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = category,
                AircraftType = aircraft.AircraftType,
                WindSpeedKt = aircraft.WindSpeedKts,
                Direction = newDirection,
                EntryLeg = PatternEntryLeg.Downwind,
                TouchAndGo = true,
                FinalDistanceNm = null,
                PatternSizeNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = airportRunways,
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = CircuitCommanded(aircraft),
            }
        );

        List<Phase> chain = PatternBuilder.BuildFieldCrossingPrefix(
            crossing ?? new MidfieldCrossingPhase { Waypoints = newWaypoints },
            newWaypoints,
            category,
            aircraft.Pattern.AltitudeOverrideFt,
            runway.AirportElevationFt,
            circuit
        );
        chain.AddRange(circuit);
        return chain;
    }

    /// <summary>
    /// Rebuild from the leg the aircraft is currently flying. The new active-phase instance's OnStart
    /// rewrites Targets.TargetTrueHeading from the new waypoints. <paramref name="rejoinTrack"/> is
    /// set when the rebuilt downwind sits on a different centerline than the one being flown.
    /// </summary>
    private static List<Phase> BuildSameSideRebuild(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        PatternEntryLeg entryLeg,
        RunwayInfo runway,
        PatternDirection newDirection,
        AircraftCategory category,
        double? sizeOv,
        double? altOv,
        IReadOnlyList<RunwayInfo>? airportRunways,
        bool rejoinTrack,
        ActiveRunways activeRunways
    )
    {
        List<Phase> chain = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = category,
                AircraftType = aircraft.AircraftType,
                WindSpeedKt = aircraft.WindSpeedKts,
                Direction = newDirection,
                EntryLeg = entryLeg,
                TouchAndGo = true,
                FinalDistanceNm = null,
                PatternSizeNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = airportRunways,
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = CircuitCommanded(aircraft),
            }
        );

        if (rejoinTrack && (chain.OfType<DownwindPhase>().FirstOrDefault() is { } downwind))
        {
            downwind.RejoinTrack = true;
        }

        return chain;
    }

    /// <summary>
    /// Pattern geometry of the leg the aircraft is flying now, on its own runway and direction, at its ELD/ERD downwind width when
    /// it has one (<see cref="PatternLegSwitch.FlownWidthNm"/>).
    /// </summary>
    private static PatternWaypoints ComputeFlownWaypoints(
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        RunwayInfo flownRunway,
        PatternLegSwitch legSwitch,
        AircraftCategory category,
        IReadOnlyList<RunwayInfo>? airportRunways,
        ActiveRunways activeRunways
    )
    {
        GroundRunway? authored = AuthoredRunway(aircraft, groundLayout, flownRunway);
        (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
            flownRunway,
            authored,
            category,
            SizeWithWidth(aircraft, legSwitch.FlownWidthNm),
            CircuitAltitudeOverrideFt(aircraft)
        );
        return PatternGeometry.Compute(
            new PatternGeometryRequest(flownRunway, category, aircraft.AircraftType, aircraft.WindSpeedKts, legSwitch.PreviousDirection)
            {
                SizeOverrideNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = airportRunways,
                AuthoredRunway = authored,
                ActiveRunways = activeRunways,
                Commanded = CommandedWithWidth(aircraft, legSwitch.FlownWidthNm),
            }
        );
    }

    /// <summary>The side of the first downwind at or after the current phase (an entry leading into it), or null for none.</summary>
    private static PatternDirection? FirstPendingDownwindDirection(PhaseList? phases) =>
        phases?.Phases.Skip(Math.Max(phases.CurrentIndex, 0)).OfType<DownwindPhase>().FirstOrDefault()?.Waypoints?.Direction;

    /// <summary>The waypoints of an active pattern leg, or null when the phase is not one.</summary>
    private static PatternWaypoints? CurrentLegWaypoints(Phase? phase) =>
        phase switch
        {
            UpwindPhase up => up.Waypoints,
            CrosswindPhase cw => cw.Waypoints,
            DownwindPhase dw => dw.Waypoints,
            BasePhase bp => bp.Waypoints,
            _ => null,
        };

    /// <summary>
    /// The runway a pattern leg was built for, identified by its own threshold waypoint rather than by
    /// the PhaseList metadata (which an auto-cycle can leave naming a runway the circuit was not built
    /// for). Returns null when there are no waypoints or no runway end matches.
    ///
    /// <para>Both ends of every candidate are tested. <see cref="NavigationDatabase.GetRunways"/> hands
    /// back one <see cref="RunwayInfo"/> per physical runway anchored at one end, so a leg built for the
    /// 28 end of a runway stored as 10L/10R matches nothing at all against
    /// <see cref="RunwayInfo.ThresholdLatitude"/> — the helper silently fell back to the metadata it
    /// exists to distrust. The leg's threshold names an end when it sits on that end's centerline and
    /// within a landing threshold's worth of pavement downfield of it.</para>
    ///
    /// <para>The <em>nearest</em> qualifying end wins, and the downfield window is capped at half the
    /// pavement. On a short strip the opposite threshold sits inside a fixed window — a 2,400 ft runway
    /// is 0.4 nm end to end — and the first-match-wins order would name the reciprocal, turning a
    /// same-runway direction change into a runway switch (or the reverse).</para>
    /// </summary>
    internal static RunwayInfo? ResolveFlownRunway(PatternWaypoints? waypoints, IReadOnlyList<RunwayInfo>? airportRunways)
    {
        if (waypoints is null || airportRunways is null)
        {
            return null;
        }

        var thresholdWaypoint = new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon);
        RunwayInfo? nearest = null;
        double nearestDistanceNm = double.MaxValue;

        foreach (RunwayInfo candidate in airportRunways)
        {
            double halfPavementNm = candidate.PavementLengthFt / GeoMath.FeetPerNm / 2.0;
            double downfieldToleranceNm = Math.Min(FlownRunwayDisplacementToleranceNm, halfPavementNm);

            foreach ((string? designator, double lat, double lon, TrueHeading heading) in RunwayEnds(candidate))
            {
                var end = new LatLon(lat, lon);
                double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(thresholdWaypoint, end, heading));
                if (crossTrackNm > FlownRunwayCenterlineToleranceNm)
                {
                    continue;
                }

                double alongTrackNm = GeoMath.AlongTrackDistanceNm(thresholdWaypoint, end, heading);
                if ((alongTrackNm < -FlownRunwayBeforeEndToleranceNm) || (alongTrackNm > downfieldToleranceNm))
                {
                    continue;
                }

                if (Math.Abs(alongTrackNm) < nearestDistanceNm)
                {
                    nearestDistanceNm = Math.Abs(alongTrackNm);
                    nearest = candidate.ForApproach(designator);
                }
            }
        }

        return nearest;
    }

    /// <summary>Both ends of a runway as (designator, latitude, longitude, heading toward the other end).</summary>
    private static IEnumerable<(string Designator, double Lat, double Lon, TrueHeading Heading)> RunwayEnds(RunwayInfo runway)
    {
        yield return (runway.Id.End1, runway.Lat1, runway.Lon1, runway.TrueHeading1);
        yield return (runway.Id.End2, runway.Lat2, runway.Lon2, runway.TrueHeading2);
    }

    /// <summary>
    /// How far off a runway end's centerline a pattern leg's threshold waypoint may sit and still name
    /// that end (nm). The waypoint is on the centerline by construction; the next-nearest candidate is
    /// the parallel's, hundreds of feet abeam (OAK 28R/28L: 0.165 nm), so the match needs no more room.
    /// </summary>
    private const double FlownRunwayCenterlineToleranceNm = 0.05;

    /// <summary>
    /// How far short of the pavement end (nm) a pattern leg's threshold waypoint may sit and still name
    /// that end — slop for a hand-built or snapshot-restored fixture, not a real geometry.
    /// </summary>
    private const double FlownRunwayBeforeEndToleranceNm = 0.3;

    /// <summary>
    /// How far downfield of the pavement end (nm) a pattern leg's threshold waypoint may sit and still
    /// name that end, before the per-runway half-pavement cap. A displaced landing threshold (the point
    /// <c>LandingThreshold.Resolve</c> hands <c>PatternGeometry</c>) sits downfield of the pavement end,
    /// and 0.5 nm covers the published displacements; on a runway shorter than 1 nm the cap takes over,
    /// because past the midpoint the nearer end is the opposite one.
    /// </summary>
    private const double FlownRunwayDisplacementToleranceNm = 0.5;

    // Replace the aircraft's phase list with a freshly-built chain, preserving
    // LandingClearance / ClearedRunwayId metadata. Sets DestinationRunway and
    // starts the first phase. Shared by RebuildPatternFromLeg and the MLT/MRT
    // mid-flight rebuild path.
    private static void ApplyRebuiltPatternChain(AircraftState aircraft, RunwayInfo runway, PatternDirection direction, List<Phase> chain)
    {
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases!.Clear(ctx);

        var phases = new PhaseList
        {
            AssignedRunway = runway,
            // The rebuilt circuit belongs to this runway; the auto-cycle reads PatternRunway first,
            // so leaving a stale one behind would build the next circuit on the old runway.
            PatternRunway = runway,
            LandingClearance = aircraft.Phases.LandingClearance,
            ClearedRunwayId = aircraft.Phases.ClearedRunwayId,
            TrafficDirection = direction,
            // A same-runway, same-side rebuild keeps this circuit's ELD/ERD width; a side or runway change cleared it already.
            CircuitDownwindWidthNm = aircraft.Phases.CircuitDownwindWidthNm,
            // A rebuild of a CVA circuit keeps its IFR pattern altitude; a runway change cleared it already.
            CircuitPatternAltitudeFt = aircraft.Phases.CircuitPatternAltitudeFt,
            // The controller's "at or above" altitude survives every rebuild, a runway or side change included.
            PatternAltitudeFloorFt = aircraft.Phases.PatternAltitudeFloorFt,
            PatternAltitudeFloorAskedLower = aircraft.Phases.PatternAltitudeFloorAskedLower,
        };
        foreach (Phase phase in chain)
        {
            phases.Add(phase);
        }

        aircraft.Phases = phases;
        NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runway.Designator);
        aircraft.Phases.Start(ctx);
    }

    /// <summary>
    /// Advance to the next phase when the current phase is of type T.
    /// Used for TC (skip upwind to crosswind) and TD (skip crosswind to downwind).
    /// </summary>
    internal static CommandResult TryPatternTurnTo<T>(AircraftState aircraft, string legName)
        where T : Phase
    {
        if (aircraft.Phases?.CurrentPhase is T)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.AdvanceToNext(ctx);
            return CommandDispatcher.Ok($"Turn {legName}");
        }

        // Early crosswind turn (issue #208): TC issued before the aircraft reached the upwind
        // leg — i.e. during the takeoff roll / initial climb (TakeoffPhase, which only ends at
        // 400 ft AGL). Arm the pending UpwindPhase so it turns crosswind the instant the leg
        // activates (~400 ft AGL, the safe-turn floor) rather than rejecting. Scoped to TC
        // (UpwindPhase); TD keeps its current rejection. No pending Upwind (plain IFR/SID
        // departure) falls through to the rejection below.
        if (
            typeof(T) == typeof(UpwindPhase)
            && aircraft.Phases?.CurrentPhase is TakeoffPhase
            && TryFindNextPendingPhase<UpwindPhase>(aircraft) is { } pendingUpwind
        )
        {
            pendingUpwind.TurnCrosswindArmed = true;
            Log.PatternTurnArmedEarlyCrosswindTurnOn(aircraft.Callsign);
            return CommandDispatcher.Ok($"Turn {legName}");
        }

        return new CommandResult(false, $"Not on the leg before {legName}");
    }

    internal static CommandResult TryPatternTurnBase(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is DownwindPhase)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.AdvanceToNext(ctx);
            return CommandDispatcher.Ok("Turn base");
        }

        return new CommandResult(false, "Not on downwind");
    }

    // Bare EXT on downwind models 7110.65 §3-8-1 "EXTEND DOWNWIND" — the only
    // codified extend-leg phraseology. EXT UPWIND / EXT CROSSWIND have no
    // standard FAA phrase; AIM §4-3-3 ¶3.2 authorizes upwind for sequencing,
    // and in real ops the equivalent instructions are "continue runway heading,
    // I'll call your crosswind" or a vector. The leg-arg form maps the
    // training-tool shorthand onto those underlying maneuvers.
    internal static CommandResult TryExtendPattern(
        AircraftState aircraft,
        PatternEntryLeg? requestedLeg,
        ActiveRunways activeRunways,
        AirportGroundLayout? groundLayout
    )
    {
        if (requestedLeg is not { } leg)
        {
            return TryExtendCurrentLeg(aircraft);
        }

        // Defensive guard — parser already filters Base/Final tokens, but the leg
        // arg is a typed enum that can carry any value.
        if (leg is PatternEntryLeg.Base or PatternEntryLeg.Final)
        {
            return new CommandResult(false, $"Extend not allowed on {leg.ToString().ToLowerInvariant()} leg");
        }

        PatternEntryLeg? currentLeg = GetCurrentPatternLeg(aircraft.Phases?.CurrentPhase);
        if (currentLeg is not { } current)
        {
            // Not on a numbered leg yet (PatternEntry after ERD/ERC/ELD/ELC, HoldingShort,
            // LineUp, Takeoff, InitialClimb, FinalApproach pre-T/G, TouchAndGo). Pre-arm the
            // requested upcoming leg if it's queued so the extension fires automatically when
            // the aircraft reaches it. Upwind arms either the pending UpwindPhase or, if the
            // next circuit hasn't been appended yet, the AircraftPattern.ExtendNextUpwind
            // one-shot flag; Crosswind/Downwind arm the matching pending phase in the queue
            // (e.g. EXT DOWNWIND right after ERD 28R, before the aircraft flies onto downwind).
            if (leg == PatternEntryLeg.Upwind && TryArmNextUpwind(aircraft) is { } armed)
            {
                return armed;
            }
            if (leg is PatternEntryLeg.Crosswind or PatternEntryLeg.Downwind)
            {
                return TryArmFutureLeg(aircraft, leg);
            }
            return new CommandResult(false, "Extend applies on upwind, crosswind, or downwind");
        }

        if (leg == current)
        {
            return TryExtendCurrentLeg(aircraft);
        }

        int requestedOrder = LegOrder(leg);
        int currentOrder = LegOrder(current);

        if (requestedOrder > currentOrder)
        {
            return TryArmFutureLeg(aircraft, leg);
        }

        if (currentOrder - requestedOrder > 1)
        {
            return new CommandResult(
                false,
                $"Cannot roll back to {leg.ToString().ToLowerInvariant()} from {current.ToString().ToLowerInvariant()} — "
                    + "use bare EXT or L360/R360 for spacing"
            );
        }

        return RebuildPatternFromLeg(aircraft, leg, activeRunways, groundLayout);
    }

    private static CommandResult TryExtendCurrentLeg(AircraftState aircraft)
    {
        switch (aircraft.Phases?.CurrentPhase)
        {
            case DownwindPhase dw:
                dw.IsExtended = true;
                return CommandDispatcher.Ok("Extend downwind");
            case UpwindPhase uw:
                uw.IsExtended = true;
                return CommandDispatcher.Ok("Extend upwind");
            case CrosswindPhase cw:
                cw.IsExtended = true;
                return CommandDispatcher.Ok("Extend crosswind");
            case BasePhase:
                return new CommandResult(false, "Extend not allowed on base leg");
            default:
                // Bare EXT from a non-numbered-leg phase. During pattern entry (after
                // ERD/ERC/ELD/ELC) extend the leg the entry is leading into — the first
                // pending Upwind/Crosswind/Downwind in the queue. During a touch-and-go ground
                // roll, extend the next lap's upwind (queued, or via the ExtendNextUpwind
                // one-shot when the next circuit isn't appended yet).
                if (TryArmFirstPendingPatternLeg(aircraft) is { } armedEntry)
                {
                    return armedEntry;
                }
                if (TryArmNextUpwind(aircraft) is { } armed)
                {
                    return armed;
                }
                return new CommandResult(false, "Extend applies on upwind, crosswind, or downwind");
        }
    }

    /// <summary>
    /// Pre-arm extension on the upcoming Upwind for an aircraft not currently on a pattern
    /// leg. Two layers:
    ///   1. Pending UpwindPhase already in the queue (initial circuit after CTO MRT, or
    ///      already-appended next circuit) → set IsExtended directly.
    ///   2. No pending UpwindPhase but a touch-and-go cycle is in progress (the auto-cycle
    ///      block in PhaseRunner.Tick will append the next circuit when the current cycle
    ///      terminator completes) → set the one-shot AircraftPattern.ExtendNextUpwind flag.
    /// Returns null when no pre-arm is possible (caller falls back to its rejection text).
    /// </summary>
    private static CommandResult? TryArmNextUpwind(AircraftState aircraft)
    {
        if (TryFindNextPendingPhase<UpwindPhase>(aircraft) is { } pendingUpwind)
        {
            pendingUpwind.IsExtended = true;
            Log.ExtendPatternArmedIsExtendedOnPendingUpwindPhase(aircraft.Callsign);
            return CommandDispatcher.Ok("Extend upwind");
        }

        if (WillAppendNextCircuit(aircraft))
        {
            aircraft.Pattern.ExtendNextUpwind = true;
            Log.ExtendPatternSetExtendNextUpwindFlagNextCircuit(aircraft.Callsign);
            return CommandDispatcher.Ok("Extend upwind (queued for next circuit)");
        }

        return null;
    }

    /// <summary>
    /// Arm IsExtended on the first pending Upwind/Crosswind/Downwind in the queue — the leg a
    /// PatternEntryPhase is leading into. Used by bare EXT from a non-numbered-leg phase so that,
    /// right after an entry clearance, EXT extends the entry leg (ERD/ELD → downwind, ERC/ELC →
    /// crosswind, near-DER upwind override → upwind). Stops at and returns null on a leading
    /// Base/Final (ERB/EF entry — nothing extendable) or when no numbered leg is queued (a
    /// touch-and-go whose next circuit isn't appended yet), so the caller falls back to
    /// TryArmNextUpwind's append path or the rejection.
    /// </summary>
    private static CommandResult? TryArmFirstPendingPatternLeg(AircraftState aircraft)
    {
        PhaseList? phases = aircraft.Phases;
        if (phases is null)
        {
            return null;
        }

        for (int i = phases.CurrentIndex + 1; i < phases.Phases.Count; i++)
        {
            Phase p = phases.Phases[i];
            if (p.Status != PhaseStatus.Pending)
            {
                continue;
            }

            switch (p)
            {
                case UpwindPhase up:
                    up.IsExtended = true;
                    Log.ExtendPatternArmedIsExtendedOnPendingEntry(aircraft.Callsign);
                    return CommandDispatcher.Ok("Extend upwind");
                case CrosswindPhase cw:
                    cw.IsExtended = true;
                    Log.ExtendPatternArmedIsExtendedOnPendingEntry2(aircraft.Callsign);
                    return CommandDispatcher.Ok("Extend crosswind");
                case DownwindPhase dw:
                    dw.IsExtended = true;
                    Log.ExtendPatternArmedIsExtendedOnPendingEntry3(aircraft.Callsign);
                    return CommandDispatcher.Ok("Extend downwind");
                case BasePhase or FinalApproachPhase:
                    return null; // entry leads onto base/final — nothing extendable
            }
        }

        return null;
    }

    /// <summary>
    /// Pre-arm an extension on a leg the aircraft has not reached yet but that is already
    /// queued in the current circuit (e.g. EXT DOWNWIND while on upwind). The pending leg's
    /// IsExtended flag is set directly — the same one OnTick already honors when the aircraft
    /// reaches the leg — so the extension fires automatically without a second command. Only
    /// Crosswind and Downwind can be a future leg here: Upwind is the first leg, and Base/Final
    /// are rejected by both the parser and the caller. When no leg is pending, the extension is
    /// deferred by <see cref="TryDeferModifier"/> onto a still-queued pattern entry or the circuit a
    /// cycle terminator in progress will append. MNA cancels a pending pre-arm.
    /// </summary>
    private static CommandResult TryArmFutureLeg(AircraftState aircraft, PatternEntryLeg leg)
    {
        switch (leg)
        {
            case PatternEntryLeg.Crosswind when TryFindNextPendingPhase<CrosswindPhase>(aircraft) is { } pendingCrosswind:
                pendingCrosswind.IsExtended = true;
                Log.ExtendPatternPreArmedIsExtendedOnPending(aircraft.Callsign);
                return CommandDispatcher.Ok("Extend crosswind");
            case PatternEntryLeg.Downwind when TryFindNextPendingPhase<DownwindPhase>(aircraft) is { } pendingDownwind:
                pendingDownwind.IsExtended = true;
                Log.ExtendPatternPreArmedIsExtendedOnPending2(aircraft.Callsign);
                return CommandDispatcher.Ok("Extend downwind");
        }

        if (TryDeferModifier(aircraft, new PendingEntryModifier(PendingEntryModifierKind.ExtendLeg, leg, ForNextCircuit: false)) is { } deferred)
        {
            return deferred;
        }

        return new CommandResult(false, $"No upcoming {leg.ToString().ToLowerInvariant()} leg to extend");
    }

    /// <summary>
    /// True when PhaseRunner's auto-cycle will append a new circuit once the current or pending cycle terminator completes: a
    /// runway is assigned and that terminator has a next circuit (<see cref="PhaseRunner.NextCircuitDirection"/>). A go-around
    /// cycles only when it re-enters the pattern.
    /// </summary>
    private static bool WillAppendNextCircuit(AircraftState aircraft)
    {
        if (aircraft.Phases is not { AssignedRunway: not null } phases)
        {
            return false;
        }

        Phase? terminator = phases
            .Phases.Skip(phases.CurrentIndex)
            .FirstOrDefault(phase => phase is TouchAndGoPhase or StopAndGoPhase or LowApproachPhase or GoAroundPhase { ReenterPattern: true });
        return (terminator is not null) && (PhaseRunner.NextCircuitDirection(aircraft, terminator) is not null);
    }

    private static PatternEntryLeg? GetCurrentPatternLeg(Phase? phase)
    {
        return phase switch
        {
            UpwindPhase => PatternEntryLeg.Upwind,
            CrosswindPhase => PatternEntryLeg.Crosswind,
            DownwindPhase => PatternEntryLeg.Downwind,
            BasePhase => PatternEntryLeg.Base,
            _ => null,
        };
    }

    private static int LegOrder(PatternEntryLeg leg) =>
        leg switch
        {
            PatternEntryLeg.Upwind => 0,
            PatternEntryLeg.Crosswind => 1,
            PatternEntryLeg.Downwind => 2,
            PatternEntryLeg.Base => 3,
            PatternEntryLeg.Final => 4,
            _ => -1,
        };

    /// <summary>
    /// The terminal phase a rebuilt circuit ends in. The controller's standing landing clearance decides
    /// when there is one — <c>CLAND</c> full-stops, an option clearance cycles — and without one only an
    /// aircraft staying in the pattern touch-and-goes. Staying in the pattern needs both the persistent
    /// <see cref="AircraftPattern.TrafficDirection"/> (MRT/MLT/CTO MLT, which survives an FH vector) and
    /// this circuit's <see cref="PhaseList.TrafficDirection"/>: every pattern entry stamps the transient
    /// one for go-around geometry, so it alone is not pattern-work intent. Shared by the entry rebuild
    /// and <see cref="RebuildPatternFromLeg"/> so both pick the terminal the same way.
    /// </summary>
    private static bool PatternTerminalIsTouchAndGo(ClearanceType? standingClearance, AircraftState aircraft)
    {
        return standingClearance switch
        {
            ClearanceType.ClearedToLand => false,
            ClearanceType.ClearedForOption or ClearanceType.ClearedTouchAndGo or ClearanceType.ClearedStopAndGo or ClearanceType.ClearedLowApproach =>
                true,
            _ => (aircraft.Pattern.TrafficDirection is not null) && (aircraft.Phases?.TrafficDirection is not null),
        };
    }

    private static PatternDirection? CurrentPatternDirection(AircraftState aircraft)
    {
        return aircraft.Phases?.CurrentPhase switch
        {
            UpwindPhase up => up.Waypoints?.Direction,
            CrosswindPhase cw => cw.Waypoints?.Direction,
            DownwindPhase dw => dw.Waypoints?.Direction,
            BasePhase bp => bp.Waypoints?.Direction,
            _ => null,
        };
    }

    /// <summary>
    /// Classifies an aircraft's current position within a traffic pattern for the given runway, from its
    /// active phase: which leg it's flying, which side that leg sits on (null on final — a straight-in has
    /// no left/right base), and its distance to the threshold. Returns null when the aircraft is not flying
    /// a pattern or final-approach phase. Used by VFR pattern-leg traffic advisories to match a call like
    /// "two-mile right base for 28R" to the aircraft it describes.
    /// </summary>
    internal static PatternPosition? ClassifyPatternPosition(AircraftState aircraft, RunwayInfo runway)
    {
        Phase? phase = aircraft.Phases?.CurrentPhase;
        PatternEntryLeg? leg = phase switch
        {
            UpwindPhase => PatternEntryLeg.Upwind,
            CrosswindPhase => PatternEntryLeg.Crosswind,
            DownwindPhase => PatternEntryLeg.Downwind,
            BasePhase => PatternEntryLeg.Base,
            FinalApproachPhase => PatternEntryLeg.Final,
            _ => null,
        };
        if (leg is null)
        {
            return null;
        }

        PatternDirection? side = phase switch
        {
            UpwindPhase up => up.Waypoints?.Direction,
            CrosswindPhase cw => cw.Waypoints?.Direction,
            DownwindPhase dw => dw.Waypoints?.Direction,
            BasePhase bp => bp.Waypoints?.Direction,
            _ => null,
        };

        double distanceNm =
            phase is FinalApproachPhase { DistanceToThresholdNm: var finalDist } && finalDist < double.MaxValue
                ? finalDist
                : GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));

        return new PatternPosition(leg.Value, side, distanceNm);
    }

    private static CommandResult RebuildPatternFromLeg(
        AircraftState aircraft,
        PatternEntryLeg leg,
        ActiveRunways activeRunways,
        AirportGroundLayout? groundLayout
    )
    {
        if (aircraft.Phases?.AssignedRunway is null)
        {
            return new CommandResult(false, "No assigned runway for pattern rebuild");
        }

        RunwayInfo runway = aircraft.Phases.AssignedRunway;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        PatternDirection direction = CurrentPatternDirection(aircraft) ?? aircraft.Phases.TrafficDirection ?? PatternDirection.Left;

        (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
            runway,
            (groundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
            category,
            CircuitSizeOverrideNm(aircraft),
            CircuitAltitudeOverrideFt(aircraft)
        );

        // Same terminal rule as the entry rebuild: a standing landing clearance decides, then the
        // persistent-plus-transient pattern-work intent (see PatternTerminalIsTouchAndGo).
        bool touchAndGo = PatternTerminalIsTouchAndGo(aircraft.Phases.LandingClearance, aircraft);
        List<Phase> circuitPhases = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runway,
                Category = category,
                AircraftType = aircraft.AircraftType,
                WindSpeedKt = aircraft.WindSpeedKts,
                Direction = direction,
                EntryLeg = leg,
                TouchAndGo = touchAndGo,
                FinalDistanceNm = null,
                PatternSizeNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId),
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = CircuitCommanded(aircraft),
            }
        );

        // Mark the first phase of the new circuit as extended so the aircraft holds
        // the requested leg's heading until the next turn command is issued.
        if (circuitPhases.Count > 0)
        {
            switch (circuitPhases[0])
            {
                case UpwindPhase up:
                    up.IsExtended = true;
                    break;
                case CrosswindPhase cw:
                    cw.IsExtended = true;
                    break;
                case DownwindPhase dw:
                    dw.IsExtended = true;
                    break;
            }
        }

        // Rolled back onto the downwind from base: the downwind this lap flew is the most recent one in the list.
        if (leg == PatternEntryLeg.Downwind)
        {
            DownwindPhase? flownDownwind = aircraft.Phases.Phases.Take(aircraft.Phases.CurrentIndex).OfType<DownwindPhase>().LastOrDefault();
            CarryLapLatches(flownDownwind, circuitPhases, runway);
        }

        ApplyRebuiltPatternChain(aircraft, runway, direction, circuitPhases);

        Log.ExtendPatternRolledBackToIsExtendedTrue(aircraft.Callsign, leg);
        return CommandDispatcher.Ok($"Extend {leg.ToString().ToLowerInvariant()}");
    }

    internal static CommandResult TryMakeShortApproach(AircraftState aircraft)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);

        if (aircraft.Phases?.CurrentPhase is DownwindPhase liveDownwind)
        {
            // Compress the base-turn target so the aircraft turns base immediately
            // from its current position. Physics handles the bank — no teleport.
            // Also arm the upcoming Base with the category-floored short final so
            // the descent profile through Base targets the GS intercept altitude.
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            liveDownwind.ApplyShortApproach(ctx);
            if (TryFindNextPendingPhase<BasePhase>(aircraft) is { } pendingBaseLive)
            {
                pendingBaseLive.FinalDistanceNm = CategoryPerformance.MinShortApproachFinalNm(category);
            }
            return CommandDispatcher.Ok("Make short approach");
        }

        if (aircraft.Phases?.CurrentPhase is BasePhase liveBase)
        {
            liveBase.FinalDistanceNm = CategoryPerformance.MinShortApproachFinalNm(category);
            return CommandDispatcher.Ok("Make short approach");
        }

        // Queued modifier: aircraft hasn't reached downwind/base yet (e.g. still on
        // PatternEntry, Upwind, or Crosswind). Arm the next pending pattern leg so
        // the short approach takes effect when the aircraft actually gets there.
        // Both the upcoming Downwind (compress base extension + early descent) AND
        // the following Base (set FinalDistanceNm to the category-floored short final)
        // must be armed together — otherwise the descent profile would target the
        // normal-pattern altitude on Base and the aircraft arrives high to Final.
        bool armed = false;
        if (TryFindNextPendingPhase<DownwindPhase>(aircraft) is { } pendingDownwind)
        {
            pendingDownwind.ShortApproachArmed = true;
            armed = true;
        }
        if (TryFindNextPendingPhase<BasePhase>(aircraft) is { } pendingBase)
        {
            pendingBase.FinalDistanceNm = CategoryPerformance.MinShortApproachFinalNm(category);
            armed = true;
        }
        if (armed)
        {
            return CommandDispatcher.Ok("Make short approach");
        }

        if (
            TryDeferModifier(
                aircraft,
                new PendingEntryModifier(PendingEntryModifierKind.ShortApproach, PatternEntryLeg.Downwind, ForNextCircuit: false)
            ) is
            { } deferred
        )
        {
            return deferred;
        }

        return new CommandResult(false, "Make short approach requires downwind or base leg in the pattern");
    }

    internal static CommandResult TryMakeNormalApproach(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is DownwindPhase liveDownwind)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            liveDownwind.RemoveShortApproach(ctx);
            if (TryFindNextPendingPhase<BasePhase>(aircraft) is { } pendingBaseLive)
            {
                pendingBaseLive.FinalDistanceNm = null;
            }
            return CommandDispatcher.Ok("Make normal approach");
        }

        if (aircraft.Phases?.CurrentPhase is BasePhase liveBase)
        {
            liveBase.FinalDistanceNm = null;
            return CommandDispatcher.Ok("Make normal approach");
        }

        // Queued modifier: clear SA arm on the upcoming Downwind, the following Base's
        // short-approach final distance, and any pre-armed leg extension (EXT CW/DW issued
        // before the aircraft reached that leg) — symmetric to TryMakeShortApproach / EXT.
        if (ClearPendingApproachArms(aircraft))
        {
            return CommandDispatcher.Ok("Make normal approach");
        }

        if (
            TryDeferModifier(
                aircraft,
                new PendingEntryModifier(PendingEntryModifierKind.NormalApproach, PatternEntryLeg.Downwind, ForNextCircuit: false)
            ) is
            { } deferred
        )
        {
            return deferred;
        }

        return new CommandResult(false, "Make normal approach requires downwind or base leg in the pattern");
    }

    /// <summary>
    /// Clears the pre-armed flags on the installed circuit's upcoming legs — the SA arm and short final on
    /// Downwind/Base, and a leg extension (EXT CW/DW) issued before the aircraft reached that leg. Returns
    /// true when there was at least one pending leg to clear.
    /// </summary>
    private static bool ClearPendingApproachArms(AircraftState aircraft)
    {
        bool cleared = false;
        if (TryFindNextPendingPhase<CrosswindPhase>(aircraft) is { IsExtended: true } pendingCrosswind)
        {
            pendingCrosswind.IsExtended = false;
            cleared = true;
        }
        if (TryFindNextPendingPhase<DownwindPhase>(aircraft) is { } pendingDownwind)
        {
            pendingDownwind.ShortApproachArmed = false;
            pendingDownwind.IsExtended = false;
            cleared = true;
        }
        if (TryFindNextPendingPhase<BasePhase>(aircraft) is { } pendingBase)
        {
            pendingBase.FinalDistanceNm = null;
            cleared = true;
        }

        return cleared;
    }

    /// <summary>
    /// Returns the first pending phase of the given type after the current index,
    /// or null if none is pending. Used by SA/MNA to arm or clear short-approach
    /// behavior on an upcoming Downwind/Base before the aircraft reaches it.
    /// </summary>
    private static T? TryFindNextPendingPhase<T>(AircraftState aircraft)
        where T : Phase
    {
        PhaseList? phases = aircraft.Phases;
        if (phases is null)
        {
            return null;
        }

        for (int i = phases.CurrentIndex + 1; i < phases.Phases.Count; i++)
        {
            Phase p = phases.Phases[i];
            if (p.Status != PhaseStatus.Pending)
            {
                continue;
            }

            if (p is T match)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// Layer-2 pre-arm for a modifier (EXT leg / SA / MNA) whose target pattern leg does not exist
    /// yet because the pattern-entry command that would build it is still queued (unfired) — e.g.
    /// EXT DOWNWIND while <c>ERD 28R</c> sits behind <c>DCT VPCOL</c>. Scans the command queue for an
    /// unfired entry whose circuit will contain the target leg and stashes the modifier on the
    /// aircraft for <see cref="TryEnterPattern"/> to consume. Returns Ok when armed, or null so the
    /// caller falls back to its rejection (nothing queued to attach to).
    /// </summary>
    private static CommandResult? TryArmPendingEntryModifier(AircraftState aircraft, PendingEntryModifier modifier)
    {
        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (block.IsApplied)
            {
                continue;
            }

            foreach (ParsedCommand parsed in BlockParsedCommands(block, aircraft))
            {
                // An entry at leg E builds the legs E..Final, so the target is reachable when it is
                // at or after the entry leg.
                if (PatternEntryLegOf(parsed) is { } entryLeg && LegOrder(modifier.TargetLeg) >= LegOrder(entryLeg))
                {
                    aircraft.Pattern.PendingEntryModifier = modifier;
                    if (Log.IsEnabled(LogLevel.Debug))
                    {
                        Log.PatternModifierPreArmedAgainstQueued(aircraft.Callsign, modifier.Kind, modifier.TargetLeg, parsed.GetType().Name);
                    }
                    return CommandDispatcher.Ok(PendingModifierMessage(modifier));
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The parsed commands that produced a queued block. Prefers the live
    /// <see cref="CommandBlock.ParsedCommands"/>; after a snapshot restore that list is null, so
    /// recover the commands by re-parsing the serialized <see cref="CommandBlock.SourceCommandText"/>
    /// (the same recovery SimulationEngine uses for restored track blocks).
    /// </summary>
    private static List<ParsedCommand> BlockParsedCommands(CommandBlock block, AircraftState aircraft)
    {
        if (block.ParsedCommands is { } live)
        {
            return live;
        }

        if (string.IsNullOrEmpty(block.SourceCommandText))
        {
            return [];
        }

        ParseResult<CompoundCommand> reparsed = CommandParser.ParseCompound(
            block.SourceCommandText,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.ForKeptText(aircraft.FlightPlan)
        );
        if (!reparsed.IsSuccess || reparsed.Value is null)
        {
            return [];
        }

        return [.. reparsed.Value.Blocks.SelectMany(b => b.Commands)];
    }

    /// <summary>The entry leg a pattern-entry command flies onto, or null if the command is not a pattern entry.</summary>
    private static PatternEntryLeg? PatternEntryLegOf(ParsedCommand command) =>
        command switch
        {
            EnterLeftDownwindCommand or EnterRightDownwindCommand => PatternEntryLeg.Downwind,
            EnterLeftCrosswindCommand or EnterRightCrosswindCommand => PatternEntryLeg.Crosswind,
            EnterLeftBaseCommand or EnterRightBaseCommand => PatternEntryLeg.Base,
            EnterFinalCommand => PatternEntryLeg.Final,
            _ => null,
        };

    private static string PendingModifierMessage(PendingEntryModifier modifier) =>
        modifier.Kind switch
        {
            PendingEntryModifierKind.ExtendLeg => $"Extend {modifier.TargetLeg.ToString().ToLowerInvariant()}",
            PendingEntryModifierKind.ShortApproach => "Make short approach",
            PendingEntryModifierKind.NormalApproach => "Make normal approach",
            _ => "Roger",
        };

    /// <summary>True when a parsed command is a pattern entry (ERD/ELD/ERC/ELC/ERB/ELB/EF).</summary>
    internal static bool IsPatternEntryCommand(ParsedCommand command) => PatternEntryLegOf(command) is not null;

    /// <summary>The runway a pattern-entry command names, or null for a bare entry (or a non-entry command).</summary>
    internal static string? PatternEntryRunwayOf(ParsedCommand command) =>
        command switch
        {
            EnterLeftDownwindCommand c => c.RunwayId,
            EnterRightDownwindCommand c => c.RunwayId,
            EnterLeftCrosswindCommand c => c.RunwayId,
            EnterRightCrosswindCommand c => c.RunwayId,
            EnterLeftBaseCommand c => c.RunwayId,
            EnterRightBaseCommand c => c.RunwayId,
            EnterFinalCommand c => c.RunwayId,
            _ => null,
        };

    /// <summary>
    /// The first unfired pattern entry sitting in the command queue, or null when nothing is queued.
    /// This is what a pre-issued landing clearance attaches to.
    /// </summary>
    private static ParsedCommand? FindQueuedPatternEntry(AircraftState aircraft)
    {
        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (block.IsApplied)
            {
                continue;
            }

            foreach (ParsedCommand parsed in BlockParsedCommands(block, aircraft))
            {
                if (PatternEntryLegOf(parsed) is not null)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// True when an unfired pattern entry is queued. The dispatcher uses this to scope its no-phase
    /// clearance reroute to the case that actually has something to pre-arm; the server broadcasts it so
    /// the client can offer the clearance verbs in the same window.
    /// </summary>
    public static bool HasQueuedPatternEntry(AircraftState aircraft) => FindQueuedPatternEntry(aircraft) is not null;

    /// <summary>
    /// The runway (normalized designator) and circuit direction of the first unfired pattern entry in the
    /// command queue — <c>ERB 28R</c> behind <c>DCT VPCBT</c> gives ("28R", Right); <c>EF 28R</c> gives
    /// ("28R", null). Null when nothing is queued, or when the queued entry names no runway (a bare ERB),
    /// since then the runway is not known until the entry fires. Recovers the commands of a block restored
    /// from a snapshot by re-parsing its source text.
    /// </summary>
    public static (string RunwayId, PatternDirection? Direction)? QueuedPatternEntry(AircraftState aircraft)
    {
        ParsedCommand? entry = FindQueuedPatternEntry(aircraft);
        if ((entry is null) || (PatternEntryRunwayOf(entry) is not { } rawRunwayId))
        {
            return null;
        }

        return (RunwayIdentifier.NormalizeDesignator(rawRunwayId), PatternEntryDirectionOf(entry));
    }

    /// <summary>The circuit direction a pattern-entry command names: Right for ERx, Left for ELx, null for EF or a non-entry.</summary>
    private static PatternDirection? PatternEntryDirectionOf(ParsedCommand command) =>
        command switch
        {
            EnterLeftDownwindCommand or EnterLeftCrosswindCommand or EnterLeftBaseCommand => PatternDirection.Left,
            EnterRightDownwindCommand or EnterRightCrosswindCommand or EnterRightBaseCommand => PatternDirection.Right,
            _ => null,
        };

    /// <summary>
    /// Layer-2 pre-arm for a landing/option clearance (CLAND/TG/SG/LA/COPT) whose approach does not exist
    /// yet because the pattern entry that would build it is still queued — e.g. CLAND while <c>ERD 28R</c>
    /// sits behind <c>DCT VPCOL</c>.
    ///
    /// Returns Ok when armed; a hard reject when the named runway contradicts the entry's, or when
    /// neither names one (7110.65 §3-10-5.a — a clearance states the runway; without one the pilot's
    /// readback would drop it too, per AIM §4-4-7.b.4, and no later runway change could void it); or null
    /// so the caller falls back to its own rejection.
    /// </summary>
    private static CommandResult? TryArmPendingLandingClearance(
        AircraftState aircraft,
        ArmedClearance armed,
        string? requestedRunwayId,
        OptionPatternModifier modifier,
        DispatchContext ctx
    )
    {
        ClearanceType clearance = armed.Clearance;
        ParsedCommand? entry = FindQueuedPatternEntry(aircraft);
        if (entry is null)
        {
            return null;
        }

        string? entryRunwayId = PatternEntryRunwayOf(entry) is { } raw ? RunwayIdentifier.NormalizeDesignator(raw) : null;
        string? requested = requestedRunwayId is not null ? RunwayIdentifier.NormalizeDesignator(requestedRunwayId) : null;

        if ((requested is not null) && (entryRunwayId is not null) && !string.Equals(requested, entryRunwayId, StringComparison.OrdinalIgnoreCase))
        {
            return RunwayMismatchRefusal(aircraft, requested, entryRunwayId);
        }

        string? resolvedRunwayId = requested ?? entryRunwayId;
        if (resolvedRunwayId is null)
        {
            return new CommandResult(false, $"Cannot clear {aircraft.Callsign} — neither the clearance nor the queued pattern entry names a runway");
        }

        // A restricted low approach is judged against the airport of the runway the clearance resolves to; a runway the
        // airport does not have leaves nothing to judge it against, so it is refused rather than armed unchecked.
        if (armed.AtOrAboveFt is not null)
        {
            string airportId = ResolveAirportContext(aircraft);
            if (NavigationDatabase.Instance.GetRunway(airportId, resolvedRunwayId) is not { } restrictedRunway)
            {
                return new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(resolvedRunwayId)} not found at {airportId}");
            }

            if (LowApproachRestrictionTooLow(restrictedRunway, armed) is { } tooLow)
            {
                return tooLow;
            }
        }

        // The pattern modifier's runway and altitude ride in the record: with no PhaseList there is
        // nothing to stamp them on yet, so they are applied to the circuit the queued entry builds.
        aircraft.Pattern.PendingLandingClearance = new PendingLandingClearance(
            clearance,
            resolvedRunwayId,
            modifier.RunwayId is { } armedRunwayId ? RunwayIdentifier.NormalizeDesignator(armedRunwayId) : null,
            modifier.AltitudeFt,
            armed.AtOrAboveFt,
            modifier.Direction is not null
        );

        // Side effects that live outside the PhaseList are applied now rather than carried in the record:
        // the persistent pattern direction an option clearance names, and the full-stop intent CLAND
        // signals (which drops any standing MLT/MRT so the circuit doesn't auto-cycle after touchdown).
        if (modifier.Direction is { } dir)
        {
            aircraft.Pattern.TrafficDirection = dir;
        }
        else if (clearance is ClearanceType.ClearedToLand)
        {
            aircraft.Pattern.TrafficDirection = null;
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.PatternClearancePreIssuedRwyAgainstQueued(aircraft.Callsign, clearance, resolvedRunwayId, entry.GetType().Name);
        }

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, resolvedRunwayId, ctx);
        return CommandDispatcher.Ok(PendingClearanceMessage(clearance, resolvedRunwayId, modifier));
    }

    /// <summary>
    /// Controller-facing text for a pre-issued clearance. Deliberately NOT phrased as a condition on the
    /// clearance ("…on entering the pattern"): 7110.65 has no conditional landing clearance and bans
    /// conditional phrasing in the analogous runway contexts (§3-7-1.a, §3-9-4.a), and it would read as
    /// the §3-10-1.a "expect landing clearance two mile final" case — a clearance that was *not* issued.
    /// "Armed" states the sim outcome instead, matching the FOLLOW branch's ", will land behind …".
    /// </summary>
    private static string PendingClearanceMessage(ClearanceType clearance, string runwayId, OptionPatternModifier modifier)
    {
        string verb = ClearanceVerb(clearance);
        string pattern = $"{TrafficLabel(modifier.Direction)}{PatternRunwayLabel(modifier.Direction, modifier.RunwayId)}";
        return $"{verb} runway {RunwayIdentifier.ToDisplayDesignator(runwayId)}{pattern}, armed for the queued pattern entry";
    }

    /// <summary>
    /// The pre-issued clearance that applies to a circuit being built for <paramref name="runway"/>, or
    /// null when there is none or it names a different runway. Pure — the slot is only cleared by
    /// <see cref="ConsumePendingLandingClearance"/>, after every reject path in
    /// <see cref="TryEnterPattern"/>, so a rejected entry never eats the controller's clearance.
    /// </summary>
    private static PendingLandingClearance? PeekPendingLandingClearance(AircraftState aircraft, RunwayInfo runway)
    {
        if (aircraft.Pattern.PendingLandingClearance is not { } pending)
        {
            return null;
        }

        return MatchesRunway(pending.RunwayId, runway) ? pending : null;
    }

    /// <summary>
    /// The pattern altitude override the circuit being built for <paramref name="runway"/> is flown at. A
    /// pre-issued clearance's pattern altitude with no pattern runway, or with <paramref name="runway"/> itself as
    /// its pattern runway, is assigned to this circuit (AIM 4-4-10.a: an assigned altitude holds until amended), and
    /// <see cref="ConsumePendingLandingClearance"/> installs it as the standing override. One naming another pattern
    /// runway describes the pattern after this approach, and one that names a different runway is voided by the
    /// consume, so both fall through. Next comes <paramref name="satisfiedTransitionAltitude"/>, the altitude an option
    /// clearance deferred to this runway's pattern, then <paramref name="standingAltitudeFt"/>, the standing override. Pure, like
    /// <see cref="PeekPendingLandingClearance"/>.
    /// </summary>
    private static double? CircuitPatternAltitudeOverride(
        AircraftState aircraft,
        RunwayInfo runway,
        DeferredPatternAltitude? satisfiedTransitionAltitude,
        double? standingAltitudeFt
    )
    {
        if (
            (PeekPendingLandingClearance(aircraft, runway) is { PatternAltitudeFt: { } pendingAltitude } pending)
            && ((pending.PatternRunwayId is null) || MatchesRunway(pending.PatternRunwayId, runway))
        )
        {
            return pendingAltitude;
        }

        return satisfiedTransitionAltitude is { } satisfied ? satisfied.AltitudeFt : standingAltitudeFt;
    }

    /// <summary>
    /// The pattern altitude an option clearance deferred to <paramref name="runway"/>'s pattern
    /// (<see cref="PhaseList.TransitionPatternAltitude"/> with <see cref="PhaseList.PatternRunway"/> naming it), which an
    /// entry to that runway's pattern satisfies; null when none is armed or it is armed for another runway.
    /// </summary>
    internal static DeferredPatternAltitude? SatisfiedTransitionPatternAltitude(PhaseList phases, RunwayInfo runway) =>
        (
            phases is { PatternRunway: { } armedRunway, TransitionPatternAltitude: { } deferred }
            && AirborneFollowHelper.IsSameRunway(armedRunway, runway)
        )
            ? deferred
            : null;

    /// <summary>
    /// Clears the single-shot pre-issued clearance now that an entry has built its circuit. A clearance
    /// that named a different runway than the circuit is voided with an RPO warning (7110.65 §3-10-5)
    /// rather than silently landing the aircraft on a runway nobody cleared — which is also what keeps an
    /// orphaned pre-arm safe when a vector drops the queued entry it was attached to. Stop-and-go and low
    /// approach need their exact terminal installed: PatternBuilder only knows landing-vs-touch-and-go.
    /// </summary>
    private static void ConsumePendingLandingClearance(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? groundLayout)
    {
        if (aircraft.Pattern.PendingLandingClearance is not { } pending)
        {
            return;
        }

        aircraft.Pattern.PendingLandingClearance = null;

        if (!MatchesRunway(pending.RunwayId, runway))
        {
            aircraft.PendingWarnings.Add(
                $"{aircraft.Callsign} pre-issued clearance for runway {RunwayIdentifier.ToDisplayDesignator(pending.RunwayId)} "
                    + $"does not apply to runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} — re-clear"
            );
            return;
        }

        // The pre-issued clearance takes effect now, on the circuit the entry just built.
        PatternAltitudeFloor.CancelForLandingClearance(aircraft.Phases, pending.Clearance);

        Phase? exactTerminal = pending.Clearance switch
        {
            ClearanceType.ClearedStopAndGo => new StopAndGoPhase(),
            ClearanceType.ClearedLowApproach => new LowApproachPhase { AtOrAboveFt = pending.AtOrAboveFt },
            _ => null,
        };
        if ((exactTerminal is not null) && (aircraft.Phases is not null))
        {
            CommandDispatcher.ReplaceApproachEnding(aircraft.Phases, exactTerminal);
        }

        if (pending.HasTrafficPattern)
        {
            TowerPlanWriter.ApplyPreIssuedTrafficPattern(aircraft);
        }

        // The clearance's pattern modifier applies to the circuit that just built: the aircraft flies
        // this approach on the runway it was cleared for, then climbs out into the named runway's
        // pattern. Resolved now rather than at arming time — arming happens with no PhaseList at all.
        if (pending.PatternRunwayId is not null)
        {
            var armedModifier = new OptionPatternModifier(null, pending.PatternRunwayId, pending.PatternAltitudeFt);
            ResolveOptionClearancePattern(aircraft, armedModifier, out RunwayInfo? pendingPatternRunway);
            if (pendingPatternRunway is null)
            {
                aircraft.PendingWarnings.Add(
                    $"{aircraft.Callsign} pre-issued clearance names pattern runway {RunwayIdentifier.ToDisplayDesignator(pending.PatternRunwayId)}, "
                        + "which does not exist at this airport — pattern unchanged"
                );
            }
            else
            {
                // Direction only ever comes from the arm-time stamp on Pattern.TrafficDirection: the
                // entry that just built this circuit owns the side it is being flown on, and the
                // modifier's side belongs to the circuits after it.
                ApplyOptionClearancePattern(aircraft, armedModifier, pendingPatternRunway, groundLayout);
                WarnIfArmedTransitionCrossesField(aircraft, runway, pendingPatternRunway, aircraft.Pattern.TrafficDirection ?? PatternDirection.Left);
            }
        }
        else if (pending.PatternAltitudeFt is { } pendingPatternAltitude)
        {
            // The most recent assignment (AIM 4-4-10.a): it also replaces an altitude deferred to a transition.
            // The clear guards a list this consume did not rebuild — the consume runs on the fresh list
            // TryEnterPattern built, so an armed deferral stands on the list that entry replaced, never here.
            aircraft.Pattern.SetAltitudeOverride(
                pendingPatternAltitude,
                aircraft.Phases,
                AircraftCategorization.Categorize(aircraft.AircraftType),
                runway
            );
            aircraft.Phases?.TransitionPatternAltitude = null;
        }

        Log.PatternClearanceConsumedPreIssuedOntoThe(aircraft.Callsign, pending.Clearance, runway.Designator, pending.PatternRunwayId ?? "same");
    }

    /// <summary>
    /// The runway the clearance pre-issued against a queued pattern entry names, at the airport it was given for; null with none
    /// pre-issued, or when the airport has no such runway.
    /// </summary>
    internal static RunwayInfo? PreIssuedClearanceRunway(AircraftState aircraft) =>
        (aircraft.Pattern.PendingLandingClearance is { } pending)
            ? NavigationDatabase.Instance.GetRunway(ResolveAirportContext(aircraft), pending.RunwayId)
            : null;

    /// <summary>A pre-issued clearance applies only to the runway it names (7110.65 §3-10-5).</summary>
    private static bool MatchesRunway(string pendingRunwayId, RunwayInfo runway) =>
        string.Equals(pendingRunwayId, runway.Designator, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Warns the RPO when a pattern modifier armed on a pre-issued clearance will fly the aircraft across
    /// the field. A live clearance says so in its own result text
    /// (<see cref="ArmedTransitionCrossesField"/>), but a pre-issued one was answered before the circuit
    /// existed — the runway it will transition to is only known to be a crossing pair now — so the notice
    /// goes out on the warning channel instead. Silence would leave the AIM 4-3-5 unexpected maneuver
    /// unannounced.
    /// </summary>
    internal static void WarnIfArmedTransitionCrossesField(
        AircraftState aircraft,
        RunwayInfo flownRunway,
        RunwayInfo patternRunway,
        PatternDirection direction
    )
    {
        if (RunwayGeometry.AreParallelRunways(flownRunway, patternRunway))
        {
            return;
        }

        string directionWord = direction == PatternDirection.Right ? "right" : "left";
        aircraft.PendingWarnings.Add(
            $"{aircraft.Callsign}: {directionWord} traffic runway {RunwayIdentifier.ToDisplayDesignator(patternRunway.Designator)} "
                + "will cross midfield"
        );
    }

    /// <summary>
    /// Defers a modifier whose target leg does not exist yet: first onto a still-queued pattern entry
    /// (e.g. EXT DOWNWIND while ERD 28R sits queued behind DCT VPCOL), then onto the circuit the cycle
    /// terminator in progress will append. Returns null when neither exists, so the caller falls back to
    /// its rejection. A <see cref="PendingEntryModifierKind.NormalApproach"/> queued for the appended
    /// circuit also cancels a queued upwind extension.
    /// </summary>
    private static CommandResult? TryDeferModifier(AircraftState aircraft, PendingEntryModifier modifier)
    {
        if (TryArmPendingEntryModifier(aircraft, modifier) is { } queued)
        {
            return queued;
        }

        if (!WillAppendNextCircuit(aircraft))
        {
            return null;
        }

        PendingEntryModifier nextCircuit = modifier with { ForNextCircuit = true };
        aircraft.Pattern.PendingEntryModifier = nextCircuit;
        if (nextCircuit.Kind == PendingEntryModifierKind.NormalApproach)
        {
            aircraft.Pattern.ExtendNextUpwind = false;
        }

        Log.PatternModifierQueuedForTheNextCircuit(aircraft.Callsign, nextCircuit.Kind, nextCircuit.TargetLeg);
        return CommandDispatcher.Ok($"{PendingModifierMessage(nextCircuit)} (queued for next circuit)");
    }

    /// <summary>
    /// Applies a pending EXT/SA/MNA pre-arm onto the circuit just built, then clears it (single-shot).
    /// Mirrors the live SA/MNA/EXT arming, but targets the fresh circuit's phases rather than an
    /// already-installed pattern. A pattern entry builds the next circuit whichever way it is reached, so
    /// it passes <c>null</c> and takes whichever side of the partition is pending; the circuit appended or
    /// spliced for a cycle terminator in progress passes <c>true</c> and leaves a queued entry's modifier alone.
    /// </summary>
    internal static void ApplyPendingEntryModifier(AircraftState aircraft, IReadOnlyList<Phase> circuit, bool? expectedForNextCircuit)
    {
        if (
            aircraft.Pattern.PendingEntryModifier is { } modifier
            && (expectedForNextCircuit is not { } expected || (modifier.ForNextCircuit == expected))
        )
        {
            aircraft.Pattern.PendingEntryModifier = null;
            ApplyModifier(aircraft, circuit, modifier);
        }
    }

    private static void ApplyModifier(AircraftState aircraft, IReadOnlyList<Phase> circuit, PendingEntryModifier modifier)
    {
        switch (modifier.Kind)
        {
            case PendingEntryModifierKind.ExtendLeg:
                ExtendCircuitLeg(circuit, modifier.TargetLeg);
                break;
            case PendingEntryModifierKind.ShortApproach:
                ArmShortApproach(circuit, AircraftCategorization.Categorize(aircraft.AircraftType));
                break;
            case PendingEntryModifierKind.NormalApproach:
                ClearApproachArms(circuit);
                break;
        }

        Log.PatternModifierConsumedPendingOntoNewCircuit(aircraft.Callsign, modifier.Kind, modifier.TargetLeg);
    }

    private static void ArmShortApproach(IReadOnlyList<Phase> circuit, AircraftCategory category)
    {
        if (circuit.OfType<DownwindPhase>().FirstOrDefault() is { } downwind)
        {
            downwind.ShortApproachArmed = true;
        }
        if (circuit.OfType<BasePhase>().FirstOrDefault() is { } baseLeg)
        {
            baseLeg.FinalDistanceNm = CategoryPerformance.MinShortApproachFinalNm(category);
        }
    }

    private static void ClearApproachArms(IEnumerable<Phase> circuit)
    {
        if (circuit.OfType<CrosswindPhase>().FirstOrDefault() is { IsExtended: true } crosswind)
        {
            crosswind.IsExtended = false;
        }
        if (circuit.OfType<DownwindPhase>().FirstOrDefault() is { } downwind)
        {
            downwind.ShortApproachArmed = false;
            downwind.IsExtended = false;
        }
        if (circuit.OfType<BasePhase>().FirstOrDefault() is { } baseLeg)
        {
            baseLeg.FinalDistanceNm = null;
        }
    }

    /// <summary>
    /// Consumes the one-shot EXT pre-arm a bare <c>EXT</c> / <c>EXT UPWIND</c> sets: the first upwind of
    /// <paramref name="circuit"/> flies extended and the flag clears. Used by the auto-cycle and by the
    /// MRT/MLT splice that builds the next circuit early.
    /// </summary>
    internal static void ConsumeExtendNextUpwind(AircraftState aircraft, IReadOnlyList<Phase> circuit)
    {
        if (!aircraft.Pattern.ExtendNextUpwind)
        {
            return;
        }

        circuit.OfType<UpwindPhase>().FirstOrDefault()?.IsExtended = true;
        aircraft.Pattern.ExtendNextUpwind = false;
    }

    private static void ExtendCircuitLeg(IReadOnlyList<Phase> circuit, PatternEntryLeg leg)
    {
        switch (leg)
        {
            case PatternEntryLeg.Upwind:
                if (circuit.OfType<UpwindPhase>().FirstOrDefault() is { } upwind)
                {
                    upwind.IsExtended = true;
                }
                break;
            case PatternEntryLeg.Crosswind:
                if (circuit.OfType<CrosswindPhase>().FirstOrDefault() is { } crosswind)
                {
                    crosswind.IsExtended = true;
                }
                break;
            case PatternEntryLeg.Downwind:
                if (circuit.OfType<DownwindPhase>().FirstOrDefault() is { } downwind)
                {
                    downwind.IsExtended = true;
                }
                break;
        }
    }

    internal static CommandResult TryCancel270(AircraftState aircraft)
    {
        // NO270 cancels a planned (pending) 270 from P270. An in-progress 270
        // is cancelled by issuing any other command (FH, FPH, TB, etc.) since
        // MakeTurnPhase.CanAcceptCommand returns ClearsPhase for all commands.
        if (aircraft.Phases is not null)
        {
            int nextIdx = aircraft.Phases.CurrentIndex + 1;
            if (
                nextIdx < aircraft.Phases.Phases.Count
                && aircraft.Phases.Phases[nextIdx] is MakeTurnPhase { TargetDegrees: >= 269 and <= 271, Status: PhaseStatus.Pending }
            )
            {
                aircraft.Phases.Phases.RemoveAt(nextIdx);
                return CommandDispatcher.Ok("Cancel the 270");
            }
        }

        return new CommandResult(false, "No planned 270 to cancel");
    }

    /// <summary>
    /// CNCLALT: cancels the "at or above" altitude of a pattern entry or CVA (<see cref="PhaseList.PatternAltitudeFloorFt"/>) and
    /// the pilot's request under it; refused when none stands.
    /// </summary>
    internal static CommandResult TryCancelAltitudeRestriction(AircraftState aircraft)
    {
        if (aircraft.Phases?.PatternAltitudeFloorFt is null)
        {
            return new CommandResult(false, "No altitude restriction to cancel");
        }

        aircraft.Phases.PatternAltitudeFloorFt = null;
        aircraft.Phases.PatternAltitudeFloorAskedLower = false;
        return CommandDispatcher.Ok("Altitude restriction canceled");
    }

    internal static CommandResult TryPlan270(AircraftState aircraft)
    {
        if (aircraft.Phases is null || aircraft.Phases.IsComplete)
        {
            return new CommandResult(false, "No active pattern phase");
        }

        Phase? current = aircraft.Phases.CurrentPhase;
        if (current is not (DownwindPhase or BasePhase or CrosswindPhase or UpwindPhase))
        {
            return new CommandResult(false, "Plan 270 requires an active pattern leg");
        }

        PatternDirection? patternDir = aircraft.Phases.TrafficDirection;
        if (patternDir is null)
        {
            return new CommandResult(false, "Plan 270 requires an active traffic pattern");
        }

        // Check if there's already a planned 270 in the next phase
        int nextIdx = aircraft.Phases.CurrentIndex + 1;
        if (nextIdx < aircraft.Phases.Phases.Count && aircraft.Phases.Phases[nextIdx] is MakeTurnPhase { TargetDegrees: >= 269 and <= 271 })
        {
            return new CommandResult(false, "270 already planned for next turn");
        }

        // A 270 for spacing is flown the LONG way round — opposite the pattern's normal turn — so
        // the aircraft turns away from the runway, sweeps ~270°, and rolls out on the same course a
        // normal 90° pattern turn would have reached. Turning the pattern's own way instead ends
        // 180° off (on the next leg's reciprocal), which is the wrong-way bug this fixes.
        TurnDirection turnDir = patternDir == PatternDirection.Left ? TurnDirection.Right : TurnDirection.Left;
        var turnPhase = new MakeTurnPhase { Direction = turnDir, TargetDegrees = 270 };
        aircraft.Phases.InsertAfterCurrent(turnPhase);

        string dirStr = turnDir == TurnDirection.Left ? "left" : "right";
        return CommandDispatcher.Ok($"Plan {dirStr} 270 at next turn");
    }

    /// <summary>
    /// Re-applies the speed and turn rate a pattern leg sets when it starts, so a PSIZE that compresses or decompresses the
    /// circuit takes effect on the leg being flown as well as the legs to come. A controller speed and turn rate win.
    /// </summary>
    private static void ApplyActiveLegSpeedAndTurnRate(AircraftState aircraft, PatternWaypoints waypoints, AircraftCategory category)
    {
        Phase? leg = aircraft.Phases?.CurrentPhase;
        if (leg is not (UpwindPhase or CrosswindPhase or DownwindPhase or BasePhase))
        {
            return;
        }

        if (!aircraft.Targets.HasExplicitTurnRate)
        {
            aircraft.Targets.TurnRateOverride = PatternCompression.TurnRate(waypoints, category);
        }

        if (!aircraft.Targets.HasExplicitSpeedCommand)
        {
            // A downwind past the abeam point has already slowed to its base speed (DownwindPhase).
            var abeam = new LatLon(waypoints.DownwindAbeamLat, waypoints.DownwindAbeamLon);
            bool pastAbeam = (leg is DownwindPhase) && (GeoMath.AlongTrackDistanceNm(aircraft.Position, abeam, waypoints.DownwindHeading) > 0);
            aircraft.Targets.TargetSpeed =
                (leg is BasePhase) || pastAbeam
                    ? PatternCompression.BaseSpeed(waypoints, aircraft.AircraftType, category)
                    : PatternCompression.DownwindSpeed(waypoints, aircraft.AircraftType, category);
        }
    }

    /// <summary>
    /// The refusal of an ELD/ERD downwind width below the type's commanded floor (the PS floor,
    /// <see cref="PatternCompression.CommandedFloorNm"/>): the pilot cannot turn a circuit that tight. Null when no width was
    /// given or it is flyable.
    /// </summary>
    private static CommandResult? RefuseTightDownwindWidth(AircraftState aircraft, double? widthNm)
    {
        if (widthNm is not { } width)
        {
            return null;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        double floorNm = PatternCompression.CommandedFloorNm(
            aircraft.AircraftType,
            category,
            aircraft.WindSpeedKts,
            PatternCommanded.Of(aircraft).SpeedKts
        );
        if (width >= floorNm)
        {
            return null;
        }

        string widthText = width.ToString("0.##", CultureInfo.InvariantCulture);
        string floorText = floorNm.ToString("0.0", CultureInfo.InvariantCulture);
        return new CommandResult(false, $"Unable, can't turn it that tight: {widthText} NM downwind is under the {floorText} NM minimum")
        {
            PilotUnable = PilotResponder.BuildUnableDownwindWidth(aircraft, width, floorNm),
        };
    }

    internal static CommandResult TrySetPatternSize(
        AircraftState aircraft,
        double sizeNm,
        ActiveRunways activeRunways,
        bool soloTrainingMode,
        bool rpoShowPilotSpeech,
        AirportGroundLayout? groundLayout
    )
    {
        if (sizeNm is < 0.25 or > 10.0)
        {
            return new CommandResult(false, "Pattern size must be between 0.25 and 10.0 NM");
        }

        aircraft.Pattern.SizeOverrideNm = sizeNm;
        // A PS is the newer instruction: it replaces an ELD/ERD downwind width for the rest of this circuit.
        aircraft.Phases?.CircuitDownwindWidthNm = null;
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);

        // A commanded size below the turn-radius flyability floor cannot roll out on final
        // (PatternGeometry.MinFlyablePatternSizeNm) — the pattern is built at the floor
        // instead, and the pilot says so rather than silently ignoring the instruction
        // (AIM 4-4-1.b; AIM 4-3-5).
        double floorNm = PatternCompression.CommandedFloorNm(
            aircraft.AircraftType,
            category,
            aircraft.WindSpeedKts,
            PatternCommanded.Of(aircraft).SpeedKts
        );
        bool unableTooTight = sizeNm < floorNm;

        // Update waypoints on active pattern phases if in a pattern
        if (aircraft.Phases?.AssignedRunway is { } runway)
        {
            PatternDirection direction = aircraft.Phases.TrafficDirection ?? PatternDirection.Left;
            IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
            (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
                runway,
                (groundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
                category,
                sizeNm,
                CircuitAltitudeOverrideFt(aircraft)
            );
            PatternWaypoints waypoints = PatternGeometry.Compute(
                new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
                {
                    SizeOverrideNm = sizeOv,
                    AltitudeOverrideFt = altOv,
                    AirportRunways = airportRunways,
                    AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                    ActiveRunways = activeRunways,
                    Commanded = PatternCommanded.Of(aircraft),
                }
            );
            PatternBuilder.UpdateWaypoints(aircraft.Phases, waypoints);
            ApplyActiveLegSpeedAndTurnRate(aircraft, waypoints, category);
        }

        if (unableTooTight)
        {
            PilotSpeechText speech = PilotResponder.BuildUnablePatternSize(aircraft, sizeNm, floorNm);
            if (soloTrainingMode)
            {
                PilotResponder.QueueSoloPilotTransmission(aircraft, speech, PilotTransmissionKind.Readback, initialContact: false);
            }
            else
            {
                PilotResponder.RouteRpoTransmission(aircraft, soloTrainingMode, rpoShowPilotSpeech, speech);
            }
            return CommandDispatcher.Ok($"Pattern size {sizeNm:G} NM (below the {floorNm:F1} NM turn-radius minimum — flown at the minimum)");
        }

        return CommandDispatcher.Ok($"Pattern size {sizeNm:G} NM");
    }

    internal static CommandResult TryMakeSTurns(AircraftState aircraft, TurnDirection initialDirection, int count)
    {
        if (aircraft.Phases is null || aircraft.Phases.IsComplete)
        {
            return new CommandResult(false, "No active phase for S-turns");
        }

        // S-turns are inserted before FinalApproachPhase, on a pattern exit's exit leg (resumed after them), or during downwind/base.
        // Before the FAF on the approach navigation the approach speed stays (no slowing to holding speed).
        ApproachNavigationPhase? approachNav = aircraft.Phases.CurrentPhase is ApproachNavigationPhase { IsMissedApproach: false } nav ? nav : null;
        var sturnPhase = new STurnPhase
        {
            InitialDirection = initialDirection,
            Count = count,
            KeepApproachSpeed = approachNav is not null,
        };

        // When S-turns are issued while already on final, resume the approach after them so
        // the aircraft re-captures the glideslope instead of advancing straight to Landing
        // far out and touching down short of the runway (same failure as a 360 on final).
        if (aircraft.Phases.CurrentPhase is FinalApproachPhase fa)
        {
            aircraft.Phases.InsertAfterCurrent([sturnPhase, fa.CloneForResume()]);
        }
        else if (aircraft.Phases.CurrentPhase is PatternExitPhase pe)
        {
            aircraft.Phases.InsertAfterCurrent([sturnPhase, pe.CloneForResume()]);
        }
        else if (approachNav is not null)
        {
            // Before the FAF: suspend the approach navigation, fly the S-turns, then resume it at the fix it was flying to
            // or a later one the aircraft has passed meanwhile.
            // The route to the fix would steer the aircraft back over the S-turn headings; the resume lays it again.
            aircraft.Targets.NavigationRoute.Clear();
            aircraft.Phases.InsertAfterCurrent([sturnPhase, approachNav.CloneForSTurnResume()]);
        }
        else
        {
            aircraft.Phases.InsertAfterCurrent(sturnPhase);
        }

        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.AdvanceToNext(ctx);

        string dirStr = initialDirection == TurnDirection.Left ? "left" : "right";
        return CommandDispatcher.Ok($"S-turns, initial {dirStr}, {count} turns");
    }

    /// <summary>
    /// OFL/OFR: dogleg perpendicular to current pattern heading, acquire a parallel
    /// track offset <paramref name="offsetNm"/> NM to the left or right, then hold
    /// parallel. State lives on the active phase; discarded on phase completion.
    /// Allowed on upwind/crosswind/downwind/base. Rejected on final (use MLS/MRS
    /// for final-leg spacing) and when no pattern leg is active.
    /// </summary>
    internal static CommandResult TryOffsetPattern(AircraftState aircraft, TurnDirection direction, double? offsetNm)
    {
        const double DefaultOffsetNm = 0.5;
        const double MinOffsetNm = 0.1;
        const double MaxOffsetNm = 1.5;

        double resolved = offsetNm ?? DefaultOffsetNm;
        if (resolved < MinOffsetNm || resolved > MaxOffsetNm)
        {
            return new CommandResult(false, $"Pattern offset must be between {MinOffsetNm:G} and {MaxOffsetNm:G} NM");
        }

        if (aircraft.Phases is null || aircraft.Phases.IsComplete)
        {
            return new CommandResult(false, "Pattern offset applies on upwind, crosswind, downwind, or base");
        }

        var state = new PatternLateralOffsetState { TargetNm = resolved, Direction = direction };

        switch (aircraft.Phases.CurrentPhase)
        {
            case DownwindPhase dw:
                dw.LateralOffset = state;
                break;
            case UpwindPhase up:
                up.LateralOffset = state;
                break;
            case CrosswindPhase cw:
                cw.LateralOffset = state;
                break;
            case BasePhase bp:
                bp.LateralOffset = state;
                break;
            default:
                return new CommandResult(false, "Pattern offset applies on upwind, crosswind, downwind, or base");
        }

        string dirStr = direction == TurnDirection.Left ? "left" : "right";
        return CommandDispatcher.Ok($"Offset {dirStr} {resolved:G} NM");
    }

    internal static CommandResult TryMakeTurn(AircraftState aircraft, TurnDirection direction, double degrees)
    {
        string dirStr = direction == TurnDirection.Left ? "left" : "right";

        // On the ground the turn phase would be inserted ahead of the takeoff chain and never complete — a stationary
        // aircraft cannot pivot (FlightPhysics.UpdateHeading) — stranding every phase behind it. The departure turn
        // the controller usually means is a CTO modifier.
        if (aircraft.IsOnGround)
        {
            string hint = CompoundPolicy.DepartureTurnHint((int)degrees);
            return new CommandResult(false, $"Make {dirStr} {degrees:F0} requires the aircraft to be airborne — {hint}");
        }

        // Standalone turn: no active phases — create a minimal phase list with
        // just the turn so R360/L360/R270/L270 work on airborne aircraft that
        // haven't been given a pattern entry (e.g. VFR traffic handed off to tower).
        if (aircraft.Phases is null || aircraft.Phases.IsComplete)
        {
            var standalone = new MakeTurnPhase { Direction = direction, TargetDegrees = degrees };
            PhaseList? finished = aircraft.Phases;
            aircraft.Phases = new PhaseList();
            // The controller's "at or above" altitude stands through the turn until it is cancelled.
            PatternAltitudeFloor.CarryOnto(finished, aircraft.Phases);
            aircraft.Phases.Add(standalone);
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.Start(startCtx);
            return CommandDispatcher.Ok($"Make {dirStr} {degrees:F0}");
        }

        var turnPhase = new MakeTurnPhase { Direction = direction, TargetDegrees = degrees };

        // For 360s on pattern legs: re-insert a fresh copy of the current phase
        // after the turn so the aircraft resumes the same leg instead of
        // incorrectly skipping to the next one.
        bool is360 = Math.Abs(degrees - 360) < 1;
        Phase? resumePhase = is360 ? ClonePatternPhase(aircraft.Phases.CurrentPhase) : null;

        if (resumePhase is not null)
        {
            aircraft.Phases.InsertAfterCurrent([turnPhase, resumePhase]);
        }
        else
        {
            aircraft.Phases.InsertAfterCurrent(turnPhase);
        }

        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.AdvanceToNext(ctx);

        return CommandDispatcher.Ok($"Make {dirStr} {degrees:F0}");
    }

    /// <summary>
    /// Create a fresh copy of a pattern phase with the same configuration,
    /// so the aircraft can resume the same leg after a 360° turn.
    /// Copies the pattern legs, the pattern exit's terminal leg and the final approach; returns null for any other phase.
    /// </summary>
    private static Phase? ClonePatternPhase(Phase? phase)
    {
        return phase switch
        {
            DownwindPhase dw => dw.CloneForResume(),
            BasePhase bp => new BasePhase { Waypoints = bp.Waypoints, FinalDistanceNm = bp.FinalDistanceNm },
            CrosswindPhase cw => cw.CloneForResume(),
            UpwindPhase up => up.CloneForResume(),
            PatternExitPhase pe => pe.CloneForResume(),
            // A 360 on final must resume the approach (re-capture the glideslope) before
            // landing, otherwise the chain advances straight to LandingPhase far out and the
            // aircraft descends at the category rate to the ground, touching down short of the
            // threshold. CloneForResume realigns with the final course and consumes the
            // go-around roll — mirrors the S-turn-for-spacing resume.
            FinalApproachPhase fa => fa.CloneForResume(),
            _ => null,
        };
    }

    /// <summary>
    /// Resolves the pattern runway named by an option clearance's MLT/MRT modifier (<c>COPT MLT 28L</c>)
    /// at the aircraft's airport, exactly as <see cref="TryChangePatternDirection"/> resolves an MLT's
    /// own runway argument. Returns a rejection when the airport or the runway cannot be resolved —
    /// checked before the clearance itself is applied, so a typo leaves the aircraft untouched — and
    /// null (with <paramref name="patternRunway"/> null) when the clearance names no pattern runway.
    /// </summary>
    private static CommandResult? ResolveOptionClearancePattern(AircraftState aircraft, OptionPatternModifier modifier, out RunwayInfo? patternRunway)
    {
        patternRunway = null;
        if (modifier.RunwayId is not { } patternRunwayId)
        {
            return null;
        }

        string airportId = ResolveAirportContext(aircraft);
        if (string.IsNullOrEmpty(airportId))
        {
            return new CommandResult(false, "No airport context to resolve runway");
        }

        patternRunway = NavigationDatabase.Instance.GetRunway(airportId, patternRunwayId);
        if (patternRunway is null)
        {
            return new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(patternRunwayId)} not found at {airportId}");
        }

        return null;
    }

    /// <summary>
    /// Applies an option clearance's pattern modifier and returns its readback clause. The clearance is
    /// flown on the runway the aircraft is already assigned — only <see cref="PhaseList.PatternRunway"/>
    /// moves, so the auto-cycle builds the next circuit for the new runway once the clearance has been
    /// flown (<c>COPT MLT 28L</c> on the 28R final = the option on 28R, then left traffic for 28L).
    /// A pattern runway other than the one being flown changes the pattern altitude the way a
    /// runway-changing MLT does — different runway, different TPA: the modifier's altitude, or a clear of
    /// the standing override when it names none. That belongs to the pattern after this approach, so it is
    /// deferred to the runway-transition circuit (<see cref="PhaseList.TransitionPatternAltitude"/>) and
    /// this circuit keeps its altitude. A modifier on the runway being flown, or naming no runway, takes
    /// effect at once; with an altitude it is the most recent assignment (AIM 4-4-10.a), so it also
    /// replaces an altitude deferred to an armed transition, which then carries into that circuit.
    /// </summary>
    private static string ApplyOptionClearancePattern(
        AircraftState aircraft,
        OptionPatternModifier modifier,
        RunwayInfo? patternRunway,
        AirportGroundLayout? groundLayout
    )
    {
        PhaseList? phases = aircraft.Phases;
        bool deferredToTransition = false;
        if ((phases is not null) && (patternRunway is not null))
        {
            deferredToTransition = ArmOptionPatternRunway(aircraft, phases, patternRunway, modifier.AltitudeFt, groundLayout);
        }

        if (modifier.Direction is { } dir)
        {
            phases?.TrafficDirection = dir;

            aircraft.Pattern.TrafficDirection = dir;
        }

        if ((modifier.AltitudeFt is { } altitude) && !deferredToTransition)
        {
            aircraft.Pattern.SetAltitudeOverride(
                altitude,
                phases,
                AircraftCategorization.Categorize(aircraft.AircraftType),
                patternRunway ?? phases?.AssignedRunway
            );
            RefreshPatternWaypointsForAltitude(aircraft, groundLayout);
            phases?.TransitionPatternAltitude = null;
        }

        return $"{TrafficLabel(modifier.Direction)}{PatternRunwayLabel(modifier.Direction, patternRunway?.Designator)}"
            + ArmedTransitionCrossesField(phases?.AssignedRunway, patternRunway);
    }

    /// <summary>
    /// Arms <paramref name="patternRunway"/> as the next circuit's runway and returns whether the modifier's
    /// altitude change (<paramref name="modifierAltitudeFt"/>, or the runway change's clear) waits for the
    /// runway-transition circuit: true when it names a runway other than the one being flown. Re-issued for
    /// the runway already armed with no altitude, it is no altitude assignment and the armed deferral stands.
    /// Naming the runway being flown disarms any deferral and keeps this circuit's override; only with no
    /// runway assigned at all does a change of pattern runway clear the standing override at once.
    /// </summary>
    private static bool ArmOptionPatternRunway(
        AircraftState aircraft,
        PhaseList phases,
        RunwayInfo patternRunway,
        int? modifierAltitudeFt,
        AirportGroundLayout? groundLayout
    )
    {
        bool runwayChanged = !string.Equals(
            phases.PatternRunway?.Designator ?? phases.AssignedRunway?.Designator,
            patternRunway.Designator,
            StringComparison.OrdinalIgnoreCase
        );
        bool deferredToTransition =
            (phases.AssignedRunway is { } flownRunway)
            && !string.Equals(flownRunway.Designator, patternRunway.Designator, StringComparison.OrdinalIgnoreCase);
        bool reissuedWithoutAltitude = deferredToTransition && !runwayChanged && (modifierAltitudeFt is null);

        phases.PatternRunway = patternRunway;
        if (!reissuedWithoutAltitude)
        {
            phases.TransitionPatternAltitude = deferredToTransition ? new DeferredPatternAltitude(modifierAltitudeFt) : null;
        }

        if (runwayChanged && (phases.AssignedRunway is null))
        {
            aircraft.Pattern.SetAltitudeOverride(null, phases, AircraftCategorization.Categorize(aircraft.AircraftType), patternRunway);
            RefreshPatternWaypointsForAltitude(aircraft, groundLayout);
        }

        return deferredToTransition;
    }

    /// <summary>
    /// The pattern runway clause of an option clearance's readback — "…, make left traffic Runway 28L".
    /// Named only when the modifier named it; a bare MLT/MRT keeps today's runway-less clause, which
    /// means the runway the clearance was issued for.
    /// </summary>
    private static string PatternRunwayLabel(PatternDirection? trafficPattern, string? patternRunwayId) =>
        (trafficPattern is not null) && (patternRunwayId is not null) ? $" Runway {RunwayIdentifier.ToDisplayDesignator(patternRunwayId)}" : "";

    /// <summary>
    /// The crossing-midfield suffix for an armed pattern-runway transition. The circuit is not built yet
    /// — the auto-cycle builds it after the clearance is flown — so the shape is read off the geometry
    /// the builder will use: parallel runways continue the upwind past both departure ends, and every
    /// other pair joins through a <see cref="MidfieldCrossingPhase"/>. Flying an aircraft across the
    /// field is the AIM 4-3-5 "unexpected maneuver" the RPO has to be told about, and the clearance's
    /// result text is the only place they are told.
    /// </summary>
    private static string ArmedTransitionCrossesField(RunwayInfo? flownRunway, RunwayInfo? patternRunway) =>
        (flownRunway is not null) && (patternRunway is not null) && !RunwayGeometry.AreParallelRunways(flownRunway, patternRunway)
            ? MidfieldCrossingSuffix
            : "";

    internal static CommandResult TrySetupTouchAndGo(
        AircraftState aircraft,
        string? landingRunwayId,
        OptionPatternModifier modifier,
        DispatchContext ctx
    ) => TrySetupOptionClearance(aircraft, new ArmedClearance(ClearanceType.ClearedTouchAndGo, null, null), landingRunwayId, modifier, ctx);

    internal static CommandResult TrySetupStopAndGo(AircraftState aircraft, OptionPatternModifier modifier, DispatchContext ctx) =>
        TrySetupOptionClearance(aircraft, new ArmedClearance(ClearanceType.ClearedStopAndGo, null, null), null, modifier, ctx);

    /// <summary>
    /// <c>LA [alt] [MLT|MRT [rwy] [alt]]</c>: <paramref name="atOrAboveFt"/> is the altitude (feet MSL) a restricted low
    /// approach is flown at or above (7110.65 3-10-10) and <paramref name="atOrAboveText"/> the token as typed, both null
    /// for an unrestricted one. A restriction above the type's ceiling is refused first
    /// (<see cref="FlightCommandHandler.RefuseAboveCeiling(AircraftState, int?)"/>), as CM's is.
    /// </summary>
    internal static CommandResult TrySetupLowApproach(
        AircraftState aircraft,
        OptionPatternModifier modifier,
        DispatchContext ctx,
        int? atOrAboveFt,
        string? atOrAboveText
    ) =>
        FlightCommandHandler.RefuseAboveCeiling(aircraft, atOrAboveFt)
        ?? TrySetupOptionClearance(aircraft, new ArmedClearance(ClearanceType.ClearedLowApproach, atOrAboveFt, atOrAboveText), null, modifier, ctx);

    internal static CommandResult TrySetupClearedForOption(AircraftState aircraft, OptionPatternModifier modifier, DispatchContext ctx) =>
        TrySetupOptionClearance(aircraft, new ArmedClearance(ClearanceType.ClearedForOption, null, null), null, modifier, ctx);

    /// <summary>
    /// Issues one of the four option clearances (TG / SG / LA / COPT). They differ only in the terminal
    /// phase they install, the verb they read back, and whether they name a landing runway (only TG does,
    /// in <paramref name="requestedRunwayId"/>). The sequence is shared: validate the pattern modifier's
    /// runway before anything is applied, refuse a landing runway other than the assigned one, pre-issue
    /// against a queued pattern entry when there is no PhaseList yet, replace the approach's ending with
    /// this clearance's terminal, then stamp the clearance and the modifier.
    /// </summary>
    private static CommandResult TrySetupOptionClearance(
        AircraftState aircraft,
        ArmedClearance armed,
        string? requestedRunwayId,
        OptionPatternModifier modifier,
        DispatchContext ctx
    )
    {
        if (ResolveOptionClearancePattern(aircraft, modifier, out RunwayInfo? patternRunway) is { } rejection)
        {
            return rejection;
        }

        ClearanceType clearance = armed.Clearance;
        string verb = ClearanceVerb(clearance);
        if (aircraft.Phases is null)
        {
            return TryArmPendingLandingClearance(aircraft, armed, requestedRunwayId, modifier, ctx)
                ?? new CommandResult(false, "Aircraft has no active phase sequence");
        }

        if (OptionRunwayMismatch(aircraft, requestedRunwayId) is { } runwayMismatch)
        {
            return runwayMismatch;
        }

        if ((aircraft.Phases.AssignedRunway is { } restrictedRunway) && (LowApproachRestrictionTooLow(restrictedRunway, armed) is { } tooLow))
        {
            return tooLow;
        }

        // TG, SG and COPT can end in a touchdown, which a low approach level near the threshold cannot fly.
        if (
            (clearance != ClearanceType.ClearedLowApproach)
            && (aircraft.Phases.AssignedRunway is { } optionRunway)
            && IsTooHighToLandFromLowApproach(aircraft, optionRunway, ctx.GroundLayout)
        )
        {
            return TooHighToLandFromLowApproach(aircraft);
        }

        if (!CommandDispatcher.ReplaceApproachEnding(aircraft.Phases, OptionClearanceTerminal(clearance, armed.AtOrAboveFt)))
        {
            return new CommandResult(false, $"{verb} requires a pending approach (no landing phase to replace)");
        }

        aircraft.Phases.LandingClearance = clearance;
        PatternAltitudeFloor.CancelForLandingClearance(aircraft.Phases, clearance);
        aircraft.Phases.ClearedRunwayId = aircraft.Phases.AssignedRunway?.Designator;

        // An option clearance amends an accepted LAHSO clearance (AIM 4-3-11.b.5): the landing terminator it
        // just replaced was the hold, and a touch-and-go, stop-and-go or low approach holds short of nothing.
        // Only a re-issued landing clearance leaves the target standing — that is the same clearance restated.
        aircraft.Phases.LahsoHoldShort = null;

        string patternLabel = ApplyOptionClearancePattern(aircraft, modifier, patternRunway, ctx.GroundLayout);
        EnterPatternModeUnlessClimbingOut(aircraft, clearance, modifier);

        if (aircraft.Phases.AssignedRunway is { } clearedRunway)
        {
            RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, clearedRunway, ctx);
        }

        return CommandDispatcher.Ok($"{verb}{CommandDispatcher.RunwayLabel(aircraft)}{patternLabel}");
    }

    /// <summary>
    /// The phase an option clearance ends its approach with. A touch-and-go and the option both roll and
    /// go (the option's other outcomes — full stop, stop-and-go, low approach — are the pilot's choice
    /// per P/CG OPTION APPROACH, and the sim flies the touch-and-go); stop-and-go and low approach each
    /// have their own terminal. A low approach carries <paramref name="atOrAboveFt"/>, its restriction (7110.65 3-10-10); every
    /// other clearance ignores it.
    /// </summary>
    internal static Phase OptionClearanceTerminal(ClearanceType clearance, int? atOrAboveFt) =>
        clearance switch
        {
            ClearanceType.ClearedTouchAndGo or ClearanceType.ClearedForOption => new TouchAndGoPhase(),
            ClearanceType.ClearedStopAndGo => new StopAndGoPhase(),
            ClearanceType.ClearedLowApproach => new LowApproachPhase { AtOrAboveFt = atOrAboveFt },
            _ => throw new ArgumentOutOfRangeException(nameof(clearance), clearance, "Not an option clearance"),
        };

    /// <summary>
    /// The refusal of a restricted low approach (<c>LA {alt}</c>) below 500 ft above <paramref name="runway"/>'s airport
    /// (7110.65 3-10-10: "above the airport", so the airport elevation, not the runway's), naming the lowest restriction
    /// exactly (the airport elevation plus 500 ft, as whole feet) and quoting the altitude as typed; null when there is no
    /// restriction or it is high enough.
    /// </summary>
    private static CommandResult? LowApproachRestrictionTooLow(RunwayInfo runway, ArmedClearance armed)
    {
        if ((armed.AtOrAboveFt is not { } restriction) || (restriction >= runway.AirportElevationFt + MinimumAltitudeAboveAirportFt))
        {
            return null;
        }

        // The lowest whole-foot restriction the check above accepts: 509 at OAK (field 9 ft).
        int min = (int)Math.Ceiling(runway.AirportElevationFt + MinimumAltitudeAboveAirportFt);
        string typed = armed.AtOrAboveText ?? restriction.ToString(CultureInfo.InvariantCulture);
        return new CommandResult(
            false,
            $"LA {typed}: a restricted low approach must be at least {MinimumAboveAirportWords} ft above the airport ({min} or higher)"
                + " — 7110.65 3-10-10"
        );
    }

    /// <summary>Controller-facing verb for a landing/option clearance, shared by the live and pre-issued messages.</summary>
    private static string ClearanceVerb(ClearanceType clearance) =>
        clearance switch
        {
            ClearanceType.ClearedToLand => "Cleared to land",
            ClearanceType.ClearedTouchAndGo => "Cleared touch and go",
            ClearanceType.ClearedStopAndGo => "Cleared stop and go",
            ClearanceType.ClearedLowApproach => "Cleared low approach",
            ClearanceType.ClearedForOption => "Cleared for the option",
            _ => "Cleared",
        };

    private static string TrafficLabel(PatternDirection? dir)
    {
        return dir switch
        {
            PatternDirection.Left => ", make left traffic",
            PatternDirection.Right => ", make right traffic",
            _ => "",
        };
    }

    private static bool IsHelicopter(AircraftState aircraft) =>
        AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;

    internal static CommandResult TryHoldPresentPosition(AircraftState aircraft, TurnDirection? orbitDirection)
    {
        if (orbitDirection is null && !IsHelicopter(aircraft))
        {
            return CommandDispatcher.OperatorGuidanceRefusal("HPP (hover) requires a helicopter — use HPPL or HPPR for 360s");
        }

        var phase = new VfrHoldPhase { OrbitDirection = orbitDirection };

        PhaseList? previous = aircraft.Phases;
        if (aircraft.Phases is not null)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.Clear(ctx);
            aircraft.Phases = new PhaseList { AssignedRunway = aircraft.Phases.AssignedRunway };
        }
        else
        {
            aircraft.Phases = new PhaseList();
        }

        // The controller's "at or above" altitude stands through the hold until it is cancelled.
        PatternAltitudeFloor.CarryOnto(previous, aircraft.Phases);
        aircraft.Phases.Add(phase);
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        string dirStr = orbitDirection switch
        {
            TurnDirection.Left => ", left turns",
            TurnDirection.Right => ", right turns",
            _ => " (hover)",
        };
        return CommandDispatcher.Ok($"Hold present position{dirStr}");
    }

    internal static CommandResult TryHoldAtFix(AircraftState aircraft, string fixName, double lat, double lon, TurnDirection? orbitDirection)
    {
        if (orbitDirection is null && !IsHelicopter(aircraft))
        {
            return CommandDispatcher.OperatorGuidanceRefusal("HFIX (hover) requires a helicopter — use HFIXL or HFIXR for holding turns");
        }

        var phase = new VfrHoldPhase
        {
            FixName = fixName,
            FixLat = lat,
            FixLon = lon,
            OrbitDirection = orbitDirection,
        };

        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        if (aircraft.Phases is not null)
        {
            // No route to the room's active runways: this handler is not given the dispatch context.
            PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
            aircraft.Phases.Clear(ctx);
        }

        var held = new PhaseList { AssignedRunway = runway };
        // The controller's "at or above" altitude stands through the hold until it is cancelled.
        PatternAltitudeFloor.CarryOnto(aircraft.Phases, held);
        aircraft.Phases = held;
        if (runway is not null)
        {
            NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runway.Designator);
        }

        aircraft.Phases.Add(phase);
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext startCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty);
        aircraft.Phases.Start(startCtx);

        string dirStr = orbitDirection switch
        {
            TurnDirection.Left => ", left turns",
            TurnDirection.Right => ", right turns",
            _ => " (hover)",
        };
        return CommandDispatcher.Ok($"Hold at {PhraseologyVerbalizer.FixDisplayTextUpper(fixName)}{dirStr}");
    }

    /// <summary>
    /// Choose the lead-in waypoint for a downwind entry. Evaluates two candidates
    /// — a 45° midfield intercept (AIM 4-3-3) and a straight-in join to the
    /// extended downwind leg — and picks whichever requires less total maneuvering
    /// from the aircraft's current position and heading. A penalty on any single
    /// turn exceeding 120° discourages near-U-turn (loop) paths.
    ///
    /// 45° entry heading: downwind ± 45° (+ for right pattern, − for left).
    /// 45° lead-in distance: 50% of runway length, with per-category floors so
    /// turboprops and jets get enough room to stabilize on the entry leg:
    ///   Piston/Helicopter: 0.5 × runway length (no floor — tight patterns)
    ///   Turboprop:         max(0.5 × runway length, 1.5 nm)
    ///   Jet:               max(0.5 × runway length, 2.0 nm)
    /// Extended-downwind lead-in distance: 1.5 nm (legacy default).
    /// </summary>
    private static (double Lat, double Lon) ChooseDownwindLeadIn(
        AircraftState aircraft,
        RunwayInfo runway,
        PatternDirection direction,
        AircraftCategory category,
        PatternWaypoints waypoints,
        double abeamLat,
        double abeamLon
    )
    {
        const double UTurnPenaltyThresholdDeg = 120.0;
        const double ExtendedDownwindLeadInNm = 1.5;

        double downwindDeg = waypoints.DownwindHeading.Degrees;
        double entry45Deg = direction == PatternDirection.Right ? downwindDeg + 45.0 : downwindDeg - 45.0;
        var entry45Hdg = new TrueHeading(entry45Deg);
        TrueHeading reverseEntry45 = entry45Hdg.ToReciprocal();
        TrueHeading reverseDownwind = waypoints.DownwindHeading.ToReciprocal();

        double runwayHalfNm = runway.PavementLengthFt * 0.5 / 6076.12;
        double categoryFloorNm = category switch
        {
            AircraftCategory.Jet => 2.0,
            AircraftCategory.Turboprop => 1.5,
            _ => 0.0,
        };
        double leadIn45Nm = Math.Max(runwayHalfNm, categoryFloorNm);
        (double Lat, double Lon) lead45 = GeoMath.ProjectPoint(abeamLat, abeamLon, reverseEntry45, leadIn45Nm);
        (double Lat, double Lon) leadXtdDownwind = GeoMath.ProjectPoint(abeamLat, abeamLon, reverseDownwind, ExtendedDownwindLeadInNm);

        double score45 = ScoreLeadInPath(aircraft, lead45.Lat, lead45.Lon, entry45Deg, downwindDeg, UTurnPenaltyThresholdDeg);
        double scoreXtdDownwind = ScoreLeadInPath(
            aircraft,
            leadXtdDownwind.Lat,
            leadXtdDownwind.Lon,
            downwindDeg,
            downwindDeg,
            UTurnPenaltyThresholdDeg
        );

        Log.PatternEntryLeadIn45ScoreXDWScore(aircraft.Callsign, score45, scoreXtdDownwind, score45 <= scoreXtdDownwind ? "45°" : "XDW");

        return score45 <= scoreXtdDownwind ? (lead45.Lat, lead45.Lon) : (leadXtdDownwind.Lat, leadXtdDownwind.Lon);
    }

    /// <summary>
    /// Sum of absolute heading changes along the path aircraft → lead-in → abeam → downwind,
    /// plus a penalty for any single turn exceeding <paramref name="uTurnThresholdDeg"/>.
    /// The penalty is linear past the threshold so a 160° turn scores far worse than a 119°
    /// one, which is what distinguishes a clean 45° intercept from a loop-around.
    /// </summary>
    private static double ScoreLeadInPath(
        AircraftState aircraft,
        double leadInLat,
        double leadInLon,
        double entryHeadingDeg,
        double downwindHeadingDeg,
        double uTurnThresholdDeg
    )
    {
        double bearingToLeadIn = GeoMath.BearingTo(aircraft.Position, new LatLon(leadInLat, leadInLon));
        double turnInit = GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, bearingToLeadIn);
        double turnMid = GeoMath.AbsBearingDifference(bearingToLeadIn, entryHeadingDeg);
        double turnAbeam = GeoMath.AbsBearingDifference(entryHeadingDeg, downwindHeadingDeg);

        double total = turnInit + turnMid + turnAbeam;
        total += Math.Max(0.0, turnInit - uTurnThresholdDeg);
        total += Math.Max(0.0, turnMid - uTurnThresholdDeg);
        total += Math.Max(0.0, turnAbeam - uTurnThresholdDeg);
        return total;
    }

    /// <summary>
    /// Along-track slack behind the downwind entry point within which an aircraft still counts
    /// as "at" it. Anything less than one lead-in length (1.5 nm extended-downwind / ~0.5-2 nm
    /// 45°) behind the entry point has a lead-in genuinely ahead of it and takes the normal
    /// entry; at/past the point every lead-in is behind and the entry would command a U-turn.
    /// </summary>
    private const double PresentPositionJoinAlongTrackToleranceNm = 0.25;

    /// <summary>
    /// Maximum lateral displacement from the computed downwind track, as a multiple of the
    /// pattern width, for a present-position downwind join. Within it the aircraft is
    /// "alongside the downwind" and DownwindPhase's bounded-intercept rejoin captures the track
    /// as a normal maneuver; beyond it the aircraft is far enough out that flying a proper
    /// (re-)entry — even one that turns it around — is the sane reading of the clearance.
    /// </summary>
    private const double PresentPositionJoinLateralWidthFactor = 1.5;

    /// <summary>
    /// Along-track slack past the base-turn point within which an aircraft still counts as
    /// "inside the circuit" for a present-position join. Beyond it the aircraft is out on the
    /// arrival side (the extended downwind), where flying a normal entry to the pattern —
    /// lead-in and all — is the correct reading of the clearance.
    /// </summary>
    private const double PresentPositionJoinBeyondBaseTurnNm = 1.0;

    /// <summary>
    /// True when the aircraft is already alongside the downwind between the entry point and
    /// (just past) the base turn, laterally close to the computed downwind track, and low
    /// enough to land from what remains of the circuit — the geometry where every entry
    /// lead-in projects behind the aircraft, so a <see cref="PatternEntryPhase"/> would route
    /// it on a U-turn (issue #352). Such an aircraft joins the downwind from present position
    /// instead. Aircraft further out along the extended downwind are arrivals, not pattern
    /// members, and take the normal entry — as does an aircraft too high to shed its excess
    /// above TPA over the short remaining downwind + base at its maximum pattern descent rate
    /// (AIM 4-3-3: pattern entry at TPA), for which the longer entry maneuver is the descent room.
    /// </summary>
    internal static bool IsAtOrPastDownwindEntry(
        AircraftState aircraft,
        PatternWaypoints waypoints,
        AircraftCategory category,
        double entryLat,
        double entryLon
    )
    {
        var entry = new LatLon(entryLat, entryLon);
        var threshold = new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon);
        double alongPastEntryNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, entry, waypoints.DownwindHeading);
        double baseTurnBeyondEntryNm = GeoMath.AlongTrackDistanceNm(
            new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon),
            entry,
            waypoints.DownwindHeading
        );
        double lateralOffTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, entry, waypoints.DownwindHeading));
        double patternWidthNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(entry, threshold, waypoints.FinalHeading));
        bool alongside =
            (alongPastEntryNm > -PresentPositionJoinAlongTrackToleranceNm)
            && (alongPastEntryNm <= baseTurnBeyondEntryNm + PresentPositionJoinBeyondBaseTurnNm)
            && (lateralOffTrackNm <= patternWidthNm * PresentPositionJoinLateralWidthFactor);
        if (!alongside)
        {
            return false;
        }

        // Altitude feasibility: the join only needs to absorb the EXCESS above pattern
        // altitude (AIM 4-3-3 — entries are flown at TPA; the TPA-to-ground descent is the
        // normal circuit profile that the downwind/final phases already own). An aircraft
        // at/below TPA always qualifies; one above it must be able to shed the excess over
        // the remaining circuit (downwind remainder + base — final rides the glideslope) at
        // its maximum pattern descent rate and its own (or assigned) base speed — otherwise
        // the longer entry maneuver IS the descent room.
        double excessAboveTpaFt = aircraft.Altitude - waypoints.PatternAltitude;
        if (excessAboveTpaFt <= 0)
        {
            return true;
        }
        double totalPathNm = Math.Max(0.0, baseTurnBeyondEntryNm - alongPastEntryNm) + patternWidthNm;
        double speedKt = BasePhase.PlannedSpeedKt(aircraft, category, waypoints);
        double pathMinutes = totalPathNm / (speedKt / 60.0);
        double maxDescentFt = BasePhase.MaxDescentRateFpm(speedKt, category) * pathMinutes;
        return excessAboveTpaFt <= maxDescentFt;
    }

    /// <summary>
    /// Altitude-aware Final entry distance for a diagonal EF join (no explicit distance).
    /// The aircraft descends immediately on the diagonal cut-in toward the runway, so it
    /// joins final as CLOSE to the threshold as it can while still reaching the glideslope
    /// altitude by the join — a "make straight-in" shortcut. The closest stabilized final
    /// (<see cref="MinimumPerpendicularBaseFinalDistanceNm"/>) is the floor; an aircraft
    /// too high to lose its altitude on the diagonal at the pattern descent rate joins
    /// farther out (longer final = more descent room); capped at
    /// <paramref name="alongTrackOutboundNm"/> so EF never routes the aircraft outbound.
    /// Returns <c>null</c> when even the minimum final exceeds the along-track cap (no room
    /// for a stable final from this position) — defer to the fixed-distance fallback + loop
    /// check. <paramref name="tooHighToDescend"/> is set when, even at the capped join, the
    /// diagonal can't absorb the descent at the category rate — a controller-facing warning,
    /// not a rejection.
    /// </summary>
    private static double? ComputeAltitudeAwareFinalEntryDistanceNm(
        AircraftState aircraft,
        RunwayInfo runway,
        AircraftCategory category,
        PatternWaypoints waypoints,
        double alongTrackOutboundNm,
        out bool tooHighToDescend
    )
    {
        tooHighToDescend = false;

        double minFinalNm = MinimumPerpendicularBaseFinalDistanceNm(category);
        if (alongTrackOutboundNm < minFinalNm)
        {
            // The along-track cap is inside the minimum final — no room to establish a
            // stable final from here. Defer to the fixed-distance fallback + loop check.
            return null;
        }

        double feetPerNm = GlideSlopeGeometry.FeetPerNm(GlideSlopeGeometry.AngleForCategory(category));
        double altitudeToLoseFt = aircraft.Altitude - runway.ElevationFt;
        double crossTrackAbsNm = Math.Abs(
            GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon), waypoints.FinalHeading)
        );
        double descentRateFpm = CategoryPerformance.PatternDescentRate(category);
        double approachSpeedKt = AircraftPerformance.ApproachSpeed(aircraft.AircraftType, category);

        // Walk candidate join distances from the closest stabilized final outward to the
        // along-track cap. Take the FIRST (closest) where the aircraft, descending at the
        // pattern rate over the diagonal cut-in, can reach the glideslope altitude at the
        // join. A low aircraft satisfies this at the minimum final (closest shortcut); a
        // higher one needs a longer final; capped at along-track (never outbound).
        const double stepNm = 0.05;
        for (double joinNm = minFinalNm; joinNm <= alongTrackOutboundNm + 1e-9; joinNm += stepNm)
        {
            double candidateNm = Math.Min(joinNm, alongTrackOutboundNm);
            double alongGapNm = alongTrackOutboundNm - candidateNm;
            double diagonalNm = Math.Sqrt((alongGapNm * alongGapNm) + (crossTrackAbsNm * crossTrackAbsNm));
            double descentNeededOnDiagonalFt = altitudeToLoseFt - (candidateNm * feetPerNm);
            double diagonalMinutes = diagonalNm / (approachSpeedKt / 60.0);
            double descentAvailableFt = descentRateFpm * diagonalMinutes;
            if (descentAvailableFt >= descentNeededOnDiagonalFt)
            {
                return candidateNm;
            }
        }

        // Even at the along-track cap the aircraft can't lose its altitude on the diagonal
        // at the pattern descent rate. Join at the cap and flag a controller-facing warning.
        tooHighToDescend = true;
        return alongTrackOutboundNm;
    }

    /// <summary>
    /// Get the entry point coordinates for a given pattern entry leg.
    /// For base with a custom final distance, computes the point on the
    /// extended centerline offset laterally by pattern size.
    /// For final entry, computes the glideslope-TPA intercept point on
    /// the extended centerline (or uses the custom final distance).
    /// </summary>
    private static (double Lat, double Lon) GetEntryPoint(
        PatternWaypoints wp,
        PatternEntryLeg leg,
        double? finalDistanceNm,
        AircraftCategory category
    )
    {
        if (leg == PatternEntryLeg.Base && finalDistanceNm is not null)
        {
            // Place the entry on the base leg perpendicular to the extended
            // centerline at finalDistanceNm out, at pattern width on the
            // pattern side. BasePhase fires the final turn when cross-track
            // ≤ turn radius, so the entry's along-track is what determines
            // where the aircraft rolls onto centerline. A diagonal offset
            // would carry pattern-length into the along-track and shift the
            // rollout outbound past the requested distance.
            TrueHeading reciprocal = wp.FinalHeading.ToReciprocal();
            (double Lat, double Lon) finalPoint = GeoMath.ProjectPoint(wp.ThresholdLat, wp.ThresholdLon, reciprocal, finalDistanceNm.Value);
            double patternWidth = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(
                    new LatLon(wp.BaseTurnLat, wp.BaseTurnLon),
                    new LatLon(wp.ThresholdLat, wp.ThresholdLon),
                    wp.FinalHeading
                )
            );
            TrueHeading perpBearing = wp.BaseHeading.ToReciprocal();
            (double Lat, double Lon) entryPoint = GeoMath.ProjectPoint(finalPoint.Lat, finalPoint.Lon, perpBearing, patternWidth);
            return (entryPoint.Lat, entryPoint.Lon);
        }

        if (leg == PatternEntryLeg.Final)
        {
            // Entry point on extended centerline at the glideslope-TPA intercept distance.
            // If finalDistanceNm is specified, use that distance instead.
            double gsAngle = GlideSlopeGeometry.AngleForCategory(category);
            double entryDist = finalDistanceNm ?? (CategoryPerformance.PatternAltitudeAgl(category) / GlideSlopeGeometry.FeetPerNm(gsAngle));
            TrueHeading reciprocal = wp.FinalHeading.ToReciprocal();
            (double Lat, double Lon) point = GeoMath.ProjectPoint(wp.ThresholdLat, wp.ThresholdLon, reciprocal, entryDist);
            return (point.Lat, point.Lon);
        }

        return leg switch
        {
            // AIM 4-3-3: enter downwind at midfield (abeam the threshold), not at the departure end.
            // The standard 45° entry joins the downwind leg abeam the runway midpoint.
            PatternEntryLeg.Downwind => (wp.DownwindAbeamLat, wp.DownwindAbeamLon),
            PatternEntryLeg.Crosswind => (wp.CrosswindTurnLat, wp.CrosswindTurnLon),
            PatternEntryLeg.Base => (wp.BaseTurnLat, wp.BaseTurnLon),
            PatternEntryLeg.Upwind => (wp.DepartureEndLat, wp.DepartureEndLon),
            _ => (wp.DownwindAbeamLat, wp.DownwindAbeamLon),
        };
    }

    /// <summary>
    /// Minimum AGL (ft) at which a sidestep retarget is still safe. Below the
    /// stabilized-approach floor (FAA AC 120-71 / InFO 11009 — 500 ft VMC) the
    /// aircraft is committed to the original runway and doesn't have enough lateral
    /// distance left to capture the parallel centerline before flare.
    /// </summary>
    private const double MinSidestepAglFt = 500.0;

    /// <summary>
    /// Tolerances for treating an aircraft as "already established on final" for the
    /// requested runway, so a redundant same-runway EF is a graceful no-op (continue
    /// the approach) rather than a phase rebuild. Keyed off the aircraft actually being
    /// in FinalApproachPhase for that runway; these guard against a nonsensically
    /// off-course "final" phase.
    ///
    /// The angle tolerance spans the whole base-to-final roll-out (a pattern base is
    /// perpendicular, so the transient heading reaches ~90° off the final course before the
    /// turn completes). An aircraft rolling onto the centerline it was asked to join is already
    /// complying; the cross-track bound is what actually establishes it is on that final.
    /// </summary>
    private const double EstablishedFinalAngleOffDeg = 90.0;
    private const double EstablishedFinalCrossTrackNm = 0.5;

    /// <summary>
    /// Slack (NM) allowed before an EF Final entry point is considered to lie farther
    /// outbound than the aircraft. Beyond this the reposition would route the aircraft
    /// away from the field, which EF must never do (COMMANDS.md contract) — reject
    /// "Unable, short final" instead and leave the aircraft on its current approach.
    /// </summary>
    private const double OutboundFinalEntryMarginNm = 0.1;

    /// <summary>
    /// Angular tolerance (degrees) between the aircraft's track and the runway's outbound
    /// (reciprocal) axis for it to count as "already tracking outbound". AIM 4-3-2.c defines the
    /// traffic-pattern legs by track: the downwind parallels the runway in the departure direction,
    /// base is perpendicular, final is along the landing direction. Only a downwind aircraft may be
    /// routed to a Final entry point farther from the threshold than its present position — for it
    /// that is simply the rest of the pattern. Anything with an inbound component would have to turn
    /// away from the field. 60° leaves a 30° margin against a textbook 90° base leg, and admits the
    /// 45° downwind entry of AIM 4-3-3. Upwind and crosswind traffic sits on the departure side of
    /// the threshold and is excluded by its negative along-track-outbound, not by this cone.
    /// </summary>
    private const double OutboundTrackToleranceDeg = 60.0;

    /// <summary>
    /// Minimum along-track (NM) at which a pattern retarget can still complete its turn to final.
    /// AIM FIG 4-3-2 note 3 requires only that the turn to final be complete at least 1/4 mile
    /// from the runway. This is light-aircraft pattern geometry.
    /// </summary>
    private const double MinPatternTurnToFinalNm = 0.25;

    /// <summary>
    /// Along-track floor (NM) for an EF pattern retarget. Pistons and helicopters fly the AIM
    /// 1/4-mile turn-to-final; jets and turboprops cannot fly a stabilized final that short, so
    /// they keep the straight-in floor. That makes their retarget window
    /// (<see cref="MinPatternRetargetFinalNm"/>, <see cref="MinimumPerpendicularBaseFinalDistanceNm"/>)
    /// empty by construction: a jet inside its straight-in floor rejects "Unable, short final"
    /// rather than being retargeted onto a final it cannot stabilize on.
    /// </summary>
    private static double MinPatternRetargetFinalNm(AircraftCategory category) =>
        category switch
        {
            AircraftCategory.Piston or AircraftCategory.Helicopter => MinPatternTurnToFinalNm,
            _ => MinimumPerpendicularBaseFinalDistanceNm(category),
        };

    /// <summary>
    /// Outcome of the EF pattern-retarget gate. <see cref="IsRetarget"/> false means the aircraft
    /// keeps the straight-in machinery (and, inside the category floor, the never-outbound reject).
    /// </summary>
    /// <param name="IsRetarget">True when EF should degrade to a base entry from the present position.</param>
    /// <param name="AlongTrackNm">Along-track distance from the threshold: the final segment the base rolls out onto.</param>
    /// <param name="Side">Base-leg side, derived from which side of the centerline the aircraft is on.</param>
    /// <param name="Waypoints">Pattern geometry recomputed for <paramref name="Side"/>.</param>
    private readonly record struct PatternRetargetGate(bool IsRetarget, double AlongTrackNm, PatternDirection Side, PatternWaypoints Waypoints);

    /// <summary>
    /// Decides whether an <c>EF</c> should degrade into a base entry (see the call site in
    /// <c>TryEnterPattern</c>). Engages only for an aircraft crossing the final approach course,
    /// not already tracking outbound, inside the category straight-in floor but outside the AIM
    /// FIG 4-3-2 note 3 turn-to-final minimum, still closing on the target centerline, and able to
    /// descend over the remaining base + final. Purely a decision — mutates nothing.
    /// </summary>
    /// <param name="waypoints">
    /// Lazily computed pattern geometry, shared with the caller so it isn't recomputed. Replaced
    /// with geometry for the retargeted side when the gate engages.
    /// </param>
    private static PatternRetargetGate EvaluatePatternRetarget(
        AircraftState aircraft,
        RunwayInfo runway,
        AircraftCategory category,
        PatternDirection direction,
        AirportGroundLayout? groundLayout,
        ref PatternWaypoints? waypoints,
        ActiveRunways activeRunways
    )
    {
        IReadOnlyList<RunwayInfo> airportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId);
        (double? sizeOv, double? altOv) = PatternGeometry.ResolveAuthoredOverrides(
            runway,
            (groundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator),
            category,
            aircraft.Pattern.SizeOverrideNm,
            aircraft.Pattern.AltitudeOverrideFt
        );
        waypoints ??= PatternGeometry.Compute(
            new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, direction)
            {
                SizeOverrideNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = airportRunways,
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = PatternCommanded.Of(aircraft),
            }
        );

        var threshold = new LatLon(waypoints.ThresholdLat, waypoints.ThresholdLon);
        double alongTrackNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, waypoints.FinalHeading.ToReciprocal());
        double angleOffFinal = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading);
        double angleOffOutbound = aircraft.TrueHeading.AbsAngleTo(runway.TrueHeading.ToReciprocal());

        // Which side of the target centerline is the aircraft on, and is it still flying toward it?
        // Positive right-offset ⇒ a right base. An aircraft that has already crossed the centerline
        // (or is diverging from it) cannot fly a normal base-to-final onto it — it would need an
        // S-turn back across a final it has already passed (AIM 4-3-3 FIG 4-3-3 note 7).
        double rightOffsetNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading + 90.0);
        TrueHeading towardCenterline = rightOffsetNm >= 0 ? runway.TrueHeading - 90.0 : runway.TrueHeading + 90.0;
        bool closingOnCenterline = aircraft.TrueHeading.AbsAngleTo(towardCenterline) < 90.0;

        bool engages =
            (angleOffFinal > MaxCloseInFinalAngleOffDeg(alongTrackNm, category))
            && (angleOffOutbound > OutboundTrackToleranceDeg)
            && (alongTrackNm > MinPatternRetargetFinalNm(category))
            && (alongTrackNm < MinimumPerpendicularBaseFinalDistanceNm(category))
            && closingOnCenterline
            && EvaluateBaseDescent(aircraft, runway, category, Math.Abs(rightOffsetNm), alongTrackNm, waypoints) != BaseDescentFeasibility.Infeasible;

        if (!engages)
        {
            return new PatternRetargetGate(false, 0.0, direction, waypoints);
        }

        // The base leg's side is a fact about where the aircraft is, not about the runway's default
        // pattern side. EF infers direction from the runway (28L with 28R present → Left), but an
        // aircraft north of the 28L centerline is on a RIGHT base for 28L; building a left base
        // there would be a wrong-side base.
        PatternDirection side = rightOffsetNm >= 0 ? PatternDirection.Right : PatternDirection.Left;
        PatternWaypoints retargetWaypoints = PatternGeometry.Compute(
            new PatternGeometryRequest(runway, category, aircraft.AircraftType, aircraft.WindSpeedKts, side)
            {
                SizeOverrideNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = airportRunways,
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = PatternCommanded.Of(aircraft),
            }
        );

        Log.EFRetargetAlongTrackNmRightOffsetNm(aircraft.Callsign, alongTrackNm, rightOffsetNm, angleOffFinal, angleOffOutbound, side);

        return new PatternRetargetGate(true, alongTrackNm, side, retargetWaypoints);
    }

    /// <summary>
    /// A base entry needs more than <see cref="BasePhase.MaxDescentRateFpm"/> but no more than
    /// this multiple of it: still flyable with an S-turn or a go-around, which the pilot requests
    /// rather than refusing the leg (AIM 4-4-1.b). Beyond it the entry is refused.
    /// </summary>
    private const double MarginalBaseDescentFactor = 1.5;

    /// <summary>
    /// Can the aircraft get from its present altitude down to the glideslope by the base-to-final
    /// rollout? The predicate of the descent <see cref="BasePhase"/> actually flies, from the same
    /// helpers: planned speed (<see cref="BasePhase.PlannedSpeedKt"/>), rollout at
    /// <paramref name="alongTrackNm"/> plus <see cref="BasePhase.TurnRadiusNm"/> from the threshold,
    /// the glideslope altitude there as the target, and the altitude above it shed over the
    /// <paramref name="baseLenNm"/> base leg. Only the base leg is descent room — final rides the
    /// glideslope. Feasible up to <see cref="BasePhase.MaxDescentRateFpm"/>, marginal up to
    /// <see cref="MarginalBaseDescentFactor"/> times it, infeasible beyond.
    /// </summary>
    internal static BaseDescentFeasibility EvaluateBaseDescent(
        AircraftState aircraft,
        RunwayInfo runway,
        AircraftCategory category,
        double baseLenNm,
        double alongTrackNm,
        PatternWaypoints? waypoints
    )
    {
        double speedKt = BasePhase.PlannedSpeedKt(aircraft, category, waypoints);
        double turnRadiusNm = BasePhase.TurnRadiusNm(speedKt, category, waypoints);
        double rolloutNm = alongTrackNm + turnRadiusNm;
        double gsAltAtRolloutFt = GlideSlopeGeometry.AltitudeAtDistance(rolloutNm, runway.ElevationFt, category);
        double altitudeToLoseOnBaseFt = aircraft.Altitude - gsAltAtRolloutFt;
        if (altitudeToLoseOnBaseFt <= 0)
        {
            return BaseDescentFeasibility.Feasible;
        }

        double baseMinutes = Math.Max(baseLenNm, turnRadiusNm) / (speedKt / 60.0);
        double requiredFpm = altitudeToLoseOnBaseFt / baseMinutes;
        double maxFpm = BasePhase.MaxDescentRateFpm(speedKt, category);
        if (requiredFpm <= maxFpm)
        {
            return BaseDescentFeasibility.Feasible;
        }

        return requiredFpm <= maxFpm * MarginalBaseDescentFactor ? BaseDescentFeasibility.Marginal : BaseDescentFeasibility.Infeasible;
    }

    /// <summary>
    /// Cross-track deadband (NM) for the MLT/MRT wrong-side test on a <em>same-runway</em>
    /// direction change. An aircraft within this distance of the runway's extended centerline
    /// is treated as essentially ON the centerline (e.g. climbing out on the upwind leg), NOT
    /// on the wrong side — the rebuilt closed traffic (upwind → crosswind → downwind) carries
    /// it to the correct side on the crosswind turn, so no midfield crossing is needed. Only a
    /// displacement to the non-pattern side beyond this deadband is a genuine wrong-side that
    /// warrants crossing midfield. ~0.1 NM ≈ 600 ft (runway is 150 ft wide).
    ///
    /// A command that also switches runways does not turn on this number: the aircraft is on a
    /// leg of the runway it is leaving, and <see cref="BuildActiveLegChain"/> picks the
    /// transition from that leg (the side only chooses between the crossover and the same-side
    /// rebuild on the downwind).
    /// </summary>
    private const double WrongSidePatternDeadbandNm = 0.1;

    /// <summary>
    /// Maximum heading delta (degrees) from runway heading for EF to engage the
    /// "close-in aligned final" path that uses the aircraft's current along-track as
    /// the entry point. Anchored to 7110.65 §5-9-2 / TBL 5-9-1:
    ///   - 30° general intercept envelope (≥ 2 NM from approach gate),
    ///   - 20° tightened envelope inside 2 NM,
    ///   - 45° helicopters.
    /// Beyond these limits an aircraft is meaningfully misaligned and should be
    /// vectored before EF; we leave the standard far-entry / loop-check path to
    /// handle it (likely rejecting with "Unable, short final").
    /// </summary>
    private static double MaxCloseInFinalAngleOffDeg(double alongTrackNm, AircraftCategory category)
    {
        if (category == AircraftCategory.Helicopter)
        {
            return 45.0;
        }
        return alongTrackNm < 2.0 ? 20.0 : 30.0;
    }

    /// <summary>
    /// A visual approach clearance for <paramref name="runway"/>, or null for a VFR aircraft (which
    /// needs no approach clearance at all).
    ///
    /// <para>An IFR aircraft is on an IFR flight plan until it lands or cancels (7110.65 §7-4-1), so
    /// a pattern entry that retargets it to another runway must leave it holding a clearance for that
    /// runway — the instrument approach it held does not authorize a different one. Pattern entry is
    /// the controller putting the aircraft on a visual, so the clearance is granted the way
    /// <c>CVAF</c> grants one: the field-in-sight report of §7-4-3.a is assumed rather than required,
    /// because the controller has committed to the maneuver by issuing the entry.</para>
    /// </summary>
    private static ApproachClearance? BuildVisualClearanceForIfr(AircraftState aircraft, RunwayInfo runway)
    {
        if (aircraft.FlightPlan.IsVfr)
        {
            return null;
        }

        aircraft.Approach.HasReportedFieldInSight = true;
        aircraft.PendingObservations.RemoveAll(o => o is FieldAcquisitionObservation);

        return new ApproachClearance
        {
            TransitionName = null,
            ApproachId = $"VIS{runway.Designator}",
            AirportCode = runway.AirportId,
            RunwayId = runway.Designator,
            FinalApproachCourse = runway.TrueHeading,
            Procedure = null,
        };
    }

    /// <summary>
    /// The airport map's entry for <paramref name="runway"/>, carrying its authored pattern size /
    /// altitude and threshold displacement. Production dispatch passes <c>ctx.GroundLayout</c>; the
    /// per-aircraft layout is the fallback for direct callers (issue #210).
    /// </summary>
    private static GroundRunway? AuthoredRunway(AircraftState aircraft, AirportGroundLayout? groundLayout, RunwayInfo runway) =>
        (groundLayout ?? aircraft.Ground.Layout)?.FindRunway(runway.Designator);

    /// <summary>
    /// The pattern geometry of <paramref name="aircraft"/>'s circuit to <paramref name="runway"/> on <paramref name="side"/>:
    /// its category and type, the wind at the aircraft, the authored and commanded size and altitude overrides
    /// (<see cref="PatternGeometry.ResolveAuthoredOverrides"/>) and the authored runway's threshold displacement, the ground
    /// layout falling back to the aircraft's own.
    /// </summary>
    internal static PatternWaypoints ComputePatternWaypoints(
        AircraftState aircraft,
        RunwayInfo runway,
        PatternDirection side,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    )
    {
        (double? sizeOv, double? altOv) = ResolvePatternOverrides(aircraft, runway, groundLayout);
        return PatternGeometry.Compute(
            new PatternGeometryRequest(
                runway,
                AircraftCategorization.Categorize(aircraft.AircraftType),
                aircraft.AircraftType,
                aircraft.WindSpeedKts,
                side
            )
            {
                SizeOverrideNm = sizeOv,
                AltitudeOverrideFt = altOv,
                AirportRunways = NavigationDatabase.Instance.GetRunways(runway.AirportId),
                AuthoredRunway = AuthoredRunway(aircraft, groundLayout, runway),
                ActiveRunways = activeRunways,
                Commanded = CircuitCommanded(aircraft),
            }
        );
    }

    /// <summary>
    /// Brings the queued legs of <paramref name="aircraft"/>'s circuit onto the pattern altitude now standing
    /// (<see cref="AircraftPattern.AltitudeOverrideFt"/>), after a write that did not rebuild them. The altitude is resolved
    /// once, for the runway and side the last pending pattern phase was built for (the downwind and base always belong to the
    /// circuit's pattern runway, which a follower or transition circuit can name differently from the PhaseList metadata).
    /// Each pending phase keeps its own geometry and takes only the new altitude (an active leg flies the new altitude
    /// through its targets), and the queued field crossing's teardrop is decided again on them.
    /// </summary>
    /// <param name="aircraft">The aircraft whose pattern altitude changed.</param>
    /// <param name="groundLayout">The dispatch's airport layout carrying the authored pattern.</param>
    internal static void RefreshPatternWaypointsForAltitude(AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        if (aircraft.Phases is not { } phases)
        {
            return;
        }

        PatternWaypoints? circuit = phases
            .Phases.Where(p => p.Status == PhaseStatus.Pending)
            .Select(AirborneFollowHelper.PatternWaypointsOf)
            .LastOrDefault(w => w is not null);
        if (circuit is null)
        {
            Log.PatternAltitudeNoQueuedPatternLegTo(aircraft.Callsign);
            return;
        }

        if ((phases.AssignedRunway?.AirportId ?? phases.PatternRunway?.AirportId) is not { } airportId)
        {
            Log.PatternAltitudeNoAirportToResolveThe(aircraft.Callsign);
            return;
        }

        if (ResolveFlownRunway(circuit, NavigationDatabase.Instance.GetRunways(airportId)) is not { } runway)
        {
            Log.PatternAltitudeQueuedPatternLegsMatchNo(aircraft.Callsign, airportId);
            return;
        }

        double patternAltitudeFt = ComputePatternWaypoints(
            aircraft,
            runway,
            circuit.Direction,
            groundLayout,
            activeRunways: ActiveRunways.Empty
        ).PatternAltitude;
        PatternBuilder.SetPendingPatternAltitude(phases, patternAltitudeFt);
        PatternBuilder.ReconcileFieldCrossingPrefix(
            phases,
            AircraftCategorization.Categorize(aircraft.AircraftType),
            aircraft.Pattern.AltitudeOverrideFt
        );
    }

    /// <summary>
    /// The pattern size and altitude overrides of <paramref name="aircraft"/>'s circuit to <paramref name="runway"/>: the
    /// authored runway's, else the aircraft's commanded ones (<see cref="PatternGeometry.ResolveAuthoredOverrides"/>).
    /// </summary>
    private static (double? SizeNm, double? AltitudeFt) ResolvePatternOverrides(
        AircraftState aircraft,
        RunwayInfo runway,
        AirportGroundLayout? groundLayout
    ) =>
        PatternGeometry.ResolveAuthoredOverrides(
            runway,
            AuthoredRunway(aircraft, groundLayout, runway),
            AircraftCategorization.Categorize(aircraft.AircraftType),
            CircuitSizeOverrideNm(aircraft),
            CircuitAltitudeOverrideFt(aircraft)
        );

    /// <summary>The size this circuit is built at: its ELD/ERD downwind width, else the PS.</summary>
    private static double? CircuitSizeOverrideNm(AircraftState aircraft) => SizeWithWidth(aircraft, aircraft.Phases?.CircuitDownwindWidthNm);

    /// <summary>
    /// The altitude this circuit is built at: the controller's pattern altitude, else the IFR visual approach's
    /// (<see cref="PhaseList.CircuitPatternAltitudeFt"/>).
    /// </summary>
    private static double? CircuitAltitudeOverrideFt(AircraftState aircraft) =>
        aircraft.Pattern.AltitudeOverrideFt ?? aircraft.Phases?.CircuitPatternAltitudeFt;

    /// <summary>
    /// An IFR visual approach's pattern altitude belongs to the circuit on the runway it entered: a pattern instruction naming a
    /// different runway drops it, one naming the runway being flown keeps it.
    /// </summary>
    private static void ClearCircuitAltitudeOnRunwayChange(PhaseList phases, RunwayInfo? previousRunway, RunwayInfo runway)
    {
        if (!string.Equals(previousRunway?.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase))
        {
            phases.CircuitPatternAltitudeFt = null;
        }
    }

    /// <summary>The controller's pattern instructions for this circuit: an ELD/ERD downwind width counts as an explicit size.</summary>
    private static PatternCommanded CircuitCommanded(AircraftState aircraft) => CommandedWithWidth(aircraft, aircraft.Phases?.CircuitDownwindWidthNm);

    /// <summary>A circuit's size: <paramref name="widthNm"/> (an ELD/ERD downwind width) when given, else the PS.</summary>
    private static double? SizeWithWidth(AircraftState aircraft, double? widthNm) => widthNm ?? aircraft.Pattern.SizeOverrideNm;

    /// <summary>The standing pattern instructions, with <paramref name="widthNm"/> (an ELD/ERD downwind width) as an explicit size.</summary>
    private static PatternCommanded CommandedWithWidth(AircraftState aircraft, double? widthNm) =>
        widthNm is null ? PatternCommanded.Of(aircraft) : PatternCommanded.Of(aircraft) with { SizeIsExplicit = true };

    /// <summary>Whether a pattern direction change keeps the circuit's ELD/ERD width: the same runway, on the same side.</summary>
    private static bool KeepsCircuitWidth(
        RunwayInfo? previousRunway,
        PatternDirection? previousDirection,
        RunwayInfo runway,
        PatternDirection newDirection
    ) =>
        (previousDirection == newDirection)
        && (previousRunway is not null)
        && string.Equals(previousRunway.Designator, runway.Designator, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Apply a parallel-runway sidestep on an active FinalApproachPhase: retarget the
    /// running phase to the new runway, transfer any landing clearance, and replace any
    /// active instrument approach (it doesn't apply to the parallel runway) with a visual
    /// clearance for the new one. The FinalApproachPhase keeps its established/intercept/
    /// glideslope state — the aircraft is still flying a 3° slope, just on the parallel
    /// centerline.
    /// </summary>
    private static CommandResult ApplySidestep(
        AircraftState aircraft,
        FinalApproachPhase finalApproach,
        RunwayInfo newRunway,
        AirportGroundLayout? groundLayout,
        string previousRunwayId
    )
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        PhaseList phases = aircraft.Phases!;
        phases.ActiveApproach = BuildVisualClearanceForIfr(aircraft, newRunway);
        if (phases.ClearedRunwayId is not null)
        {
            phases.ClearedRunwayId = newRunway.Designator;
        }
        finalApproach.RetargetRunway(
            newRunway,
            groundLayout,
            GlideSlopeGeometry.AngleForCategory(category),
            aircraft.ActiveApproachScore,
            previousRunwayId
        );
        return CommandDispatcher.Ok($"Make straight in{CommandDispatcher.RunwayLabel(newRunway)} (sidestep)");
    }

    /// <summary>
    /// Minimum along-track distance (nm) for an ERB/ELB-no-distance turn to base —
    /// below this, the aircraft cannot establish a stable final approach segment
    /// after the base-to-final turn. Tuned per category so the turn radius still
    /// leaves useful final: jets need ~2 nm, pistons ~1 nm, helicopters ~0.5 nm.
    /// </summary>
    private static double MinimumPerpendicularBaseFinalDistanceNm(AircraftCategory category) =>
        category switch
        {
            AircraftCategory.Jet => 2.0,
            AircraftCategory.Turboprop => 2.0,
            AircraftCategory.Piston => 1.0,
            AircraftCategory.Helicopter => 0.5,
            _ => 2.0,
        };

    /// <summary>
    /// The terminal reject for an ERB/ELB with no distance from too close in: the aircraft's present final distance (along
    /// track, floored at zero), the category minimum, and the same command with that minimum as its distance.
    /// </summary>
    private static string TooCloseForBaseMessage(double alongTrackNm, AircraftCategory category, PatternDirection direction, RunwayInfo runway)
    {
        string minText = MinimumPerpendicularBaseFinalDistanceNm(category).ToString("0.#", CultureInfo.InvariantCulture);
        string where =
            alongTrackNm <= 0.0
                ? "past the threshold"
                : $"{alongTrackNm.ToString("0.0", CultureInfo.InvariantCulture)} NM final from present position";
        return $"Unable, too close for base ({where}, minimum {minText} NM); "
            + $"add a distance, e.g. {BaseVerb(direction)} {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} {minText}";
    }

    /// <summary>
    /// The refusal of an ERB/ELB whose explicit distance is below the category floor
    /// (<see cref="MinimumPerpendicularBaseFinalDistanceNm"/>): the distance requested, the minimum, and the same command at
    /// the minimum. Null for every other request, an explicit distance at or above the floor included.
    /// </summary>
    private static CommandResult? RejectShortExplicitBase(EnterPatternRequest request, AircraftCategory category, RunwayInfo runway)
    {
        double min = MinimumPerpendicularBaseFinalDistanceNm(category);
        if ((request.EntryLeg != PatternEntryLeg.Base) || (request.FinalDistanceNm is not { } requested) || (requested >= min))
        {
            return null;
        }

        PatternDirection direction = request.RequestedDirection ?? PatternGeometry.InferDefaultPatternDirection(runway) ?? PatternDirection.Left;
        string requestedText = requested.ToString("0.0#", CultureInfo.InvariantCulture);
        string minText = min.ToString("0.#", CultureInfo.InvariantCulture);
        string runwayText = RunwayIdentifier.ToDisplayDesignator(runway.Designator);
        return new CommandResult(
            false,
            $"Unable, too close for base ({requestedText} NM final requested, minimum {minText} NM); "
                + $"e.g. {BaseVerb(direction)} {runwayText} {minText}"
        );
    }

    private static string BaseVerb(PatternDirection direction) => direction == PatternDirection.Right ? "ERB" : "ELB";

    /// <summary>
    /// Ensure the aircraft is in pattern mode, inferring the side the same way a go-around does
    /// (<see cref="GoAroundHelper.ResolvePatternIntent"/>): the controller's stated intent, then the
    /// pattern legs the aircraft has flown, then the runway's L/R side. The left-traffic fallback is for an
    /// IFR aircraft with no side stored: the simulation applies an option clearance whatever the flight
    /// rules, and only the client gates it (<see cref="VfrCommandPolicy"/>).
    /// </summary>
    private static void EnsurePatternMode(AircraftState aircraft) =>
        aircraft.Phases!.TrafficDirection = GoAroundHelper.ResolvePatternIntent(aircraft) ?? PatternDirection.Left;

    /// <summary>
    /// An option clearance puts the aircraft in the pattern (<see cref="EnsurePatternMode"/>), except a low approach by IFR
    /// traffic on an instrument approach given with no traffic pattern: that one flies its climb-out
    /// (<see cref="LowApproachClimbOut"/>), and drops a side an earlier TG, COPT or LA MLT left, so a go-around flies the published
    /// missed approach. An aircraft in closed traffic (<see cref="TowerPlanWriter.IsInClosedTraffic"/>) keeps the side it was
    /// given: it still cycles.
    /// </summary>
    private static void EnterPatternModeUnlessClimbingOut(AircraftState aircraft, ClearanceType clearance, OptionPatternModifier modifier)
    {
        bool inClosedTraffic = TowerPlanWriter.IsInClosedTraffic(aircraft);
        bool climbsOut =
            (clearance == ClearanceType.ClearedLowApproach)
            && (modifier.Direction is null)
            && !inClosedTraffic
            && TowerPlanWriter.IsOnAnInstrumentApproach(aircraft);
        if (climbsOut)
        {
            aircraft.Phases!.TrafficDirection = null;
            return;
        }

        if (inClosedTraffic)
        {
            aircraft.Phases!.TrafficDirection ??= aircraft.Pattern.TrafficDirection;
        }

        EnsurePatternMode(aircraft);
    }

    /// <summary>
    /// The least height above the airport a restricted low approach (7110.65 3-10-10) or a go-around altitude may be: below it
    /// either is refused.
    /// </summary>
    internal const double MinimumAltitudeAboveAirportFt = 500.0;

    /// <summary><see cref="MinimumAltitudeAboveAirportFt"/> as the refusals print it (whole feet).</summary>
    internal static readonly string MinimumAboveAirportWords = MinimumAltitudeAboveAirportFt.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>The least height above the field a go-around with an instruction and no altitude climbs to on an approach.</summary>
    internal const double InstructedGoAroundMinimumAglFt = 2000.0;

    /// <summary>
    /// The altitude a go-around with a heading or runway heading and no altitude climbs to on an approach (read while the
    /// approach clearance is still in force): the highest of the aircraft's altitude, the published missed-approach altitude,
    /// when there is an approach that has one, and <see cref="InstructedGoAroundMinimumAglFt"/> above the field. A go-around
    /// never descends unless told to.
    /// </summary>
    internal static int InstructedGoAroundFloorFt(AircraftState aircraft, ApproachClearance? clearance, double fieldElevationFt)
    {
        double missedApproachFt = ApproachCommandHandler.GetMissedApproachAltitude(clearance?.MissedApproachFixes ?? []) ?? 0;
        double floorFt = Math.Max(Math.Max(aircraft.Altitude, missedApproachFt), fieldElevationFt + InstructedGoAroundMinimumAglFt);
        return (int)Math.Ceiling(floorFt);
    }

    /// <summary>
    /// The climb-out altitude of a go-around the controller gave no altitude for. With an instruction on an approach it never
    /// descends: on an instrument approach <see cref="InstructedGoAroundFloorFt"/>, on a visual approach (no published missed
    /// approach) <see cref="VisualGoAroundFloorFt"/>. Otherwise <see cref="GoAroundHelper.ResolveClimbOutAltitude"/>.
    /// </summary>
    private static int? ResolveGoAroundAltitude(
        AircraftState aircraft,
        PhaseContext gaCtx,
        bool hasAtcOverride,
        bool isGaPattern,
        IReadOnlyList<Phase> missedApproachPhases
    )
    {
        int? climbOut = GoAroundHelper.ResolveClimbOutAltitude(gaCtx, isGaPattern, missedApproachPhases);
        if (!hasAtcOverride || (aircraft.Phases?.ActiveApproach is not { } clearance))
        {
            return climbOut;
        }

        return VisualApproachHelper.IsOnVisualApproach(aircraft)
            ? VisualGoAroundFloorFt(aircraft, climbOut, gaCtx.FieldElevation)
            : InstructedGoAroundFloorFt(aircraft, clearance, gaCtx.FieldElevation);
    }

    /// <summary>
    /// The altitude a go-around with a heading or runway heading and no altitude climbs to on a visual approach: the higher of
    /// the aircraft's altitude and the base climb-out (<paramref name="climbOut"/>, or
    /// <see cref="InstructedGoAroundMinimumAglFt"/> above the field when there is none).
    /// </summary>
    private static int VisualGoAroundFloorFt(AircraftState aircraft, int? climbOut, double fieldElevationFt)
    {
        double baseFt = climbOut ?? (fieldElevationFt + InstructedGoAroundMinimumAglFt);
        return (int)Math.Ceiling(Math.Max(aircraft.Altitude, baseFt));
    }

    /// <summary>
    /// The assigned altitude of a go-around that keeps the published missed approach: one with an altitude and no heading,
    /// runway heading or traffic pattern, on an approach with a published missed approach to fly (missed fixes or a closing VM or FM
    /// leg, <see cref="ApproachCommandHandler.HasMissedApproachToFly"/>). The go-around flies the final approach
    /// course to the missed approach point, levelling at the assigned altitude throughout (<see cref="LevelAtAssignedAltitude"/>).
    /// When the missed approach turns at its first leg's altitude (<see cref="ApproachClearance.MissedApproachTurnTriggerFt"/>)
    /// it then flies the leg's course to that altitude and turns there; assigned below it, it never turns until climbed
    /// through it. With no turn altitude it hands over to the missed navigation at the MAP. Null for any other go-around: any
    /// other override replaces the published missed approach, and so does this one when no missed phases can be built.
    /// </summary>
    private static int? KeptPublishedMissed(GoAroundCommand ga, ApproachClearance? clearance) =>
        (ga.TargetAltitude is { } assignedFt)
        && (ga.AssignedMagneticHeading is null)
        && !ga.RunwayHeading
        && (ga.TrafficPattern is null)
        && (clearance is not null)
        && ApproachCommandHandler.HasMissedApproachToFly(clearance)
            ? assignedFt
            : null;

    /// <summary>
    /// The altitude given with the go-around is the one assigned for the missed approach (AIM 4-4-10.g): it is set after the
    /// go-around installs (which clears one assigned before it), and the climb targets it in place of the go-around phase's own
    /// target (the turn altitude, or the missed-approach altitude when it hands over at the missed approach point), so the
    /// missed approach levels there.
    /// </summary>
    private static void LevelAtAssignedAltitude(AircraftState aircraft, int assignedFt)
    {
        aircraft.Targets.AssignedAltitude = assignedFt;
        aircraft.Targets.TargetAltitude = assignedFt;
    }

    internal static CommandResult TryGoAround(GoAroundCommand ga, AircraftState aircraft, AirportGroundLayout? groundLayout, int givenIn)
    {
        if ((aircraft.Phases is null) || aircraft.Phases.IsComplete)
        {
            return new CommandResult(false, "Go around not applicable");
        }

        // Judged before anything applies, so a refused go-around leaves the aircraft, and the block carrying it, untouched.
        if (GoAroundAltitudeTooLow(ga, aircraft) is { } tooLow)
        {
            return tooLow;
        }

        // A controller-commanded go-around always overrides a CLANDF forced landing, and with it the forced
        // landing's firm airborne deceleration.
        ForcedLandingProfile.EndForcedLanding(aircraft);

        // Read back as the controller said it; flown as the pilot must fly it from where the aircraft is.
        string readback = GoAroundReadback(ga);
        AirportGroundLayout? layout = groundLayout ?? aircraft.Ground.Layout;
        if (TrafficPatternRefusal(ga, aircraft) is { } patternRefusal)
        {
            return patternRefusal;
        }

        if (CommandDispatcher.MergeGoAround(ga, aircraft, layout, givenIn) is { } merged)
        {
            MergedGoAround flown = merged with { Command = AsFlownOutsideTheFaf(merged.Command, aircraft, layout) };
            SetGoAroundTrafficPattern(flown.Command, aircraft);
            EndInstructedAssignments(aircraft);
            FlyGoAround(flown, aircraft, groundLayout);
        }

        return CommandDispatcher.Ok(readback);
    }

    /// <summary>Ends the heading and altitude a running go-around was assigned by an on-the-go instruction.</summary>
    private static void EndInstructedAssignments(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is GoAroundPhase { FliesOnTheGo: true })
        {
            aircraft.Targets.AssignedAltitude = null;
            aircraft.Targets.AssignedMagneticHeading = null;
        }
    }

    /// <summary>Starts the go-around as flown (<see cref="AsFlownOutsideTheFaf"/>), its traffic pattern already set.</summary>
    private static void FlyGoAround(MergedGoAround merged, AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        GoAroundCommand ga = merged.Command;
        bool hasAtcOverride = (ga.AssignedMagneticHeading is not null) || ga.RunwayHeading || (ga.TargetAltitude is not null);

        // Apply the same pattern default the automatic go-around uses (GoAroundHelper.Trigger), so a
        // controller-issued GA behaves identically to one the simulation triggers itself. A VFR
        // aircraft cleared to land has had both direction fields dropped by CLAND; the side it was
        // flying is recovered from its own pattern legs. An assigned heading or altitude means the
        // controller is flying the climb-out themselves, so no pattern is inferred — an aircraft
        // already established in one keeps its direction regardless.
        if (!hasAtcOverride)
        {
            aircraft.Phases!.TrafficDirection = GoAroundHelper.ResolvePatternIntent(aircraft);
        }

        InstallGoAround(merged, aircraft, groundLayout, hasAtcOverride);
    }

    /// <summary>
    /// The go-around as flown outside the final approach fix (<see cref="OutsideTheFinalApproachFixRunway"/>), where the published
    /// missed approach does not start from where the aircraft is: never refused, it ends the approach, flying the given heading
    /// (or runway heading), else the present heading, to the given altitude, else the higher of the present altitude and
    /// <see cref="InstructedGoAroundMinimumAglFt"/> above the airport. A go-around with a traffic-pattern direction, or one
    /// anywhere else, is returned as given.
    /// </summary>
    private static GoAroundCommand AsFlownOutsideTheFaf(GoAroundCommand ga, AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        if ((ga.TrafficPattern is not null) || (OutsideTheFinalApproachFixRunway(aircraft, groundLayout) is not { } runway))
        {
            return ga;
        }

        double floorFt = Math.Max(aircraft.Altitude, runway.AirportElevationFt + InstructedGoAroundMinimumAglFt);
        return ga with
        {
            AssignedMagneticHeading = ga.AssignedMagneticHeading ?? (ga.RunwayHeading ? null : aircraft.MagneticHeading),
            TargetAltitude = ga.TargetAltitude ?? (int)Math.Ceiling(floorFt),
        };
    }

    /// <summary>
    /// The assigned runway of an aircraft cleared for an instrument approach and flying one of its legs (an approach phase)
    /// outside the published final approach fix: in the procedure turn or the hold-in-lieu, which fly away from or around the
    /// fix, or on any other approach leg further out along the final approach course than the cleared procedure's FAF
    /// (<see cref="FinalApproachFix.IsWithinFafDistanceOnCourse"/>, however far off the course). Null inside that distance (the
    /// go-around joins the course to the MAP), on a visual approach (no final approach fix), with no approach clearance, another
    /// phase, or no assigned runway to measure from.
    /// </summary>
    internal static RunwayInfo? OutsideTheFinalApproachFixRunway(AircraftState aircraft, AirportGroundLayout? groundLayout)
    {
        if (aircraft.Phases is not { ActiveApproach: { } clearance, CurrentPhase: { } current, AssignedRunway: { } runway })
        {
            return null;
        }

        bool outside =
            ApproachAltitudeHold.IsApproachPhase(current)
            && !VisualApproachHelper.IsOnVisualApproach(aircraft)
            && (
                (current is ProcedureTurnPhase or HoldingPatternPhase)
                || !FinalApproachFix.IsWithinFafDistanceOnCourse(aircraft, runway, groundLayout, clearance)
            );
        return outside ? runway : null;
    }

    /// <summary>
    /// The refusal of a go-around's traffic-pattern direction when the aircraft is IFR on an instrument approach and not already in
    /// a pattern: it only applies to VFR, visual approach, or already-in-pattern aircraft. Null with no direction.
    /// </summary>
    private static CommandResult? TrafficPatternRefusal(GoAroundCommand ga, AircraftState aircraft) =>
        (
            (ga.TrafficPattern is null)
            || aircraft.FlightPlan.IsVfr
            || (aircraft.Phases!.TrafficDirection is not null)
            || (aircraft.Phases.ActiveApproach?.ApproachId.StartsWith("VIS", StringComparison.Ordinal) == true)
        )
            ? null
            : new CommandResult(false, "Traffic pattern direction not applicable for IFR aircraft");

    /// <summary>Sets a go-around's traffic-pattern direction, and the pattern altitude given with it (GA MLT 15), on the aircraft.</summary>
    private static void SetGoAroundTrafficPattern(GoAroundCommand ga, AircraftState aircraft)
    {
        if (ga.TrafficPattern is not { } patDir)
        {
            return;
        }

        PhaseList phases = aircraft.Phases!;
        phases.TrafficDirection = patDir;
        aircraft.Pattern.TrafficDirection = patDir;
        if (ga.TargetAltitude is not null)
        {
            aircraft.Pattern.SetAltitudeOverride(
                ga.TargetAltitude,
                phases,
                AircraftCategorization.Categorize(aircraft.AircraftType),
                phases.PatternRunway ?? phases.AssignedRunway
            );
        }
    }

    /// <summary>
    /// Builds and installs the go-around phase, with the published missed approach behind it when it is flown, and ends the
    /// approach clearance when the controller's instruction replaces the approach.
    /// </summary>
    private static void InstallGoAround(MergedGoAround merged, AircraftState aircraft, AirportGroundLayout? groundLayout, bool hasAtcOverride)
    {
        GoAroundCommand ga = merged.Command;
        PhaseList phases = aircraft.Phases!;
        bool isGaPattern = phases.TrafficDirection is not null;
        // No route to the room's active runways: this handler is not given the dispatch context.
        PhaseContext gaCtx = CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout ?? aircraft.Ground.Layout);
        (List<Phase> missedApproachPhases, int? keptMissedFt) = MissedApproachPhasesFor(ga, aircraft, isGaPattern, hasAtcOverride);

        (int? climbOutFt, int? climbBeyondTriggerFt, bool handsOver) = GoAroundHelper.ResolveMissedApproachClimbOut(
            gaCtx,
            isGaPattern,
            missedApproachPhases,
            keptMissedFt
        );
        var goAround = new GoAroundPhase
        {
            AssignedMagneticHeading = ga.AssignedMagneticHeading,
            HeadingGivenIn = merged.ClimbOut.Path?.GivenIn,
            FliesOnTheGo = merged.OnTheGoAltitude,
            TargetAltitude =
                (keptMissedFt is not null)
                    ? climbOutFt
                    : (ga.TargetAltitude ?? ResolveGoAroundAltitude(aircraft, gaCtx, hasAtcOverride, isGaPattern, missedApproachPhases)),
            AltitudeGivenIn = merged.ClimbOut.AltitudeFt?.GivenIn,
            ClimbBeyondTriggerFt = climbBeyondTriggerFt,
            HandsOverAtMissedApproachPoint = handsOver,
            ReenterPattern = isGaPattern,
            NextLandingFullStop = GoAroundHelper.CaptureLandingFullStopIntent(phases),
        };

        GoAroundHelper.InstallGoAroundPhases(gaCtx, goAround, missedApproachPhases);
        if (GoAroundHelper.LevelOffAltitudeFt(merged, keptMissedFt) is { } levelFt)
        {
            LevelAtAssignedAltitude(aircraft, levelFt);
        }

        // The controller's heading, altitude or traffic-pattern direction replaces the approach, so its clearance ends here; a
        // bare go-around keeps it for the missed-approach phases that fly its published procedure.
        if ((hasAtcOverride && (keptMissedFt is null)) || (ga.TrafficPattern is not null))
        {
            phases.ActiveApproach = null;
        }
    }

    /// <summary>
    /// The published missed approach phases the go-around flies, with the altitude it keeps them at: built for an instrument
    /// approach without an ATC override — an assigned heading or altitude replaces the published missed approach, except an
    /// altitude alone (<see cref="KeptPublishedMissed"/>) — and none in a pattern. The kept altitude is null when no missed
    /// phases could be built.
    /// </summary>
    private static (List<Phase> Phases, int? KeptMissedFt) MissedApproachPhasesFor(
        GoAroundCommand ga,
        AircraftState aircraft,
        bool isGaPattern,
        bool hasAtcOverride
    )
    {
        int? keptMissedFt = isGaPattern ? null : KeptPublishedMissed(ga, aircraft.Phases!.ActiveApproach);
        List<Phase> missedApproachPhases =
            (!isGaPattern && (!hasAtcOverride || (keptMissedFt is not null))) ? ApproachCommandHandler.BuildMissedApproachPhases(aircraft) : [];
        return (missedApproachPhases, (missedApproachPhases.Count > 0) ? keptMissedFt : null);
    }

    /// <summary>
    /// The refusal of a go-around whose altitude is below <see cref="MinimumAltitudeAboveAirportFt"/> above the assigned
    /// runway's airport (the restricted low approach minimum, 7110.65 3-10-10, applied to the go-around altitude): the
    /// instructor's line names the lowest altitude accepted (the airport elevation plus 500 ft, as whole feet), and the pilot
    /// asks for higher. Null with no altitude, no assigned runway to measure from, or an altitude high enough.
    /// </summary>
    private static CommandResult? GoAroundAltitudeTooLow(GoAroundCommand ga, AircraftState aircraft)
    {
        if ((ga.TargetAltitude is not { } altitudeFt) || (MinimumGoAroundAltitudeFt(aircraft) is not { } min) || (altitudeFt >= min))
        {
            return null;
        }

        PilotSpeechText unable = PilotResponder.BuildUnableGoAroundTooLow(aircraft, altitudeFt);
        return new CommandResult(
            false,
            $"GA {altitudeFt}: a go-around altitude must be at least {MinimumAboveAirportWords} ft above the airport ({min} or higher)"
        )
        {
            PilotUnable = unable,
        };
    }

    /// <summary>
    /// The lowest whole-foot altitude a go-around may be given: <see cref="MinimumAltitudeAboveAirportFt"/> above the assigned
    /// runway's airport; null with no assigned runway to measure from.
    /// </summary>
    internal static int? MinimumGoAroundAltitudeFt(AircraftState aircraft) =>
        (aircraft.Phases?.AssignedRunway is { } runway) ? (int)Math.Ceiling(runway.AirportElevationFt + MinimumAltitudeAboveAirportFt) : null;

    /// <summary>The go-around's readback: the instruction with its traffic pattern, heading and altitude.</summary>
    private static string GoAroundReadback(GoAroundCommand ga)
    {
        string gaMsg = "Go around";
        if (ga.TrafficPattern is PatternDirection.Left)
        {
            gaMsg += ", make left traffic";
        }
        else if (ga.TrafficPattern is PatternDirection.Right)
        {
            gaMsg += ", make right traffic";
        }
        if (ga.AssignedMagneticHeading is not null)
        {
            gaMsg += $", fly heading {ga.AssignedMagneticHeading.Value.ToDisplayInt():000}";
        }
        else if (ga.RunwayHeading)
        {
            gaMsg += ", fly runway heading";
        }
        if (ga.TargetAltitude is not null)
        {
            gaMsg += $", climb and maintain {ga.TargetAltitude:N0}";
        }
        return gaMsg;
    }

    internal static CommandResult TryClearedToLand(ClearedToLandCommand ctl, AircraftState aircraft, DispatchContext ctx)
    {
        if (aircraft.IsOnGround)
        {
            return new CommandResult(false, "Cannot clear to land — aircraft is on the ground");
        }

        if (aircraft.Phases is null)
        {
            // An approach cleared while its STAR route still delivers to the connecting fix is held as a pending
            // clearance and builds no phase sequence until the route empties. The landing clearance rides it.
            if (aircraft.Approach.PendingClearance is { } heldApproach)
            {
                return TryClearHeldApproachToLand(ctl, aircraft, heldApproach, ctx);
            }

            // No phase sequence at all, but the entry that will build one may be queued behind another
            // instruction (CLAND while ERD 28R sits behind DCT VPCOL). Pre-issue against that entry.
            if (
                TryArmPendingLandingClearance(
                    aircraft,
                    new ArmedClearance(ClearanceType.ClearedToLand, null, null),
                    ctl.RunwayId,
                    OptionPatternModifier.None,
                    ctx
                ) is
                { } armed
            )
            {
                if (armed.Success && ctl.NoDelete)
                {
                    aircraft.Ground.AutoDeleteExempt = true;
                    aircraft.Ground.NoDeleteRequested = true;
                }
                return armed;
            }

            return new CommandResult(false, "Aircraft has no active phase sequence");
        }

        bool following = aircraft.Approach.FollowingCallsign is not null;

        // A held approach can sit beside a phase sequence with no approach ending to replace: an arrival runway
        // assignment builds an empty PhaseList and keeps a same-runway pending clearance (GroundCommandHandler's
        // TryAssignRunway). Clear the held approach rather than refuse the clearance for want of a live ending.
        if ((!following) && (aircraft.Approach.PendingClearance is { } pendingHeld) && !HasApproachEndingToReplace(aircraft.Phases))
        {
            return TryClearHeldApproachToLand(ctl, aircraft, pendingHeld, ctx);
        }

        // Immediate clearance: the aircraft is already established on an approach or
        // pattern with an assigned runway. Replace the approach ending with a landing.
        if (aircraft.Phases.AssignedRunway is { } assignedRunway)
        {
            if (
                (ctl.RunwayId is { } requestedRunwayId)
                && !string.Equals(
                    RunwayIdentifier.NormalizeDesignator(requestedRunwayId),
                    assignedRunway.Designator,
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                // Low approach on runway A, then cleared to land on a different, diverging runway B
                // (7110.65 §3-10-5 "change to runway", issue #292). Fly the low pass, then a sharp
                // turn onto B's final and land. Only when the aircraft is on/set up for a low approach;
                // any other runway mismatch keeps the strict reject below.
                if (IsOnLowApproach(aircraft))
                {
                    return TryRetargetLowApproachToRunway(ctl, aircraft, assignedRunway, ctx);
                }

                return EstablishedRunwayMismatchRefusal(aircraft, requestedRunwayId, assignedRunway);
            }

            if (IsTooHighToLandFromLowApproach(aircraft, assignedRunway, ctx.GroundLayout))
            {
                return TooHighToLandFromLowApproach(aircraft);
            }

            bool isHeliCtl = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
            Phase landingCtl = isHeliCtl ? new HelicopterLandingPhase() : new LandingPhase();
            if (CommandDispatcher.ReplaceApproachEnding(aircraft.Phases, landingCtl))
            {
                aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;
                PatternAltitudeFloor.CancelForLandingClearance(aircraft.Phases, ClearanceType.ClearedToLand);
                aircraft.Phases.ClearedRunwayId = assignedRunway.Designator;
                aircraft.Phases.TrafficDirection = null;
                // CLAND signals full-stop intent — drop persistent pattern direction so
                // PhaseRunner.cs:70 takes the post-landing exit branch instead of auto-
                // cycling another circuit from a stale MLT/MRT.
                aircraft.Pattern.TrafficDirection = null;
                if (ctl.NoDelete)
                {
                    aircraft.Ground.AutoDeleteExempt = true;
                    aircraft.Ground.NoDeleteRequested = true;
                }
                RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, assignedRunway, ctx);
                return CommandDispatcher.Ok($"Cleared to land{CommandDispatcher.RunwayLabel(aircraft)}");
            }

            if (!following)
            {
                return new CommandResult(false, "Cannot clear to land — no pending approach (assign an approach or pattern entry first)");
            }
            // A following aircraft with a runway but no pending approach falls through to
            // the deferred (armed) clearance below.
        }

        // Deferred (armed) clearance: a following aircraft has no runway/approach yet
        // because it is still pursuing its lead. Remember the clearance — VfrFollowPhase
        // applies it when the follower joins the pattern. A named runway is matched
        // against the lead's runway at join; a bare CLAND inherits the lead's runway.
        if (following)
        {
            aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;
            PatternAltitudeFloor.CancelForLandingClearance(aircraft.Phases, ClearanceType.ClearedToLand);
            aircraft.Phases.ClearedRunwayId = ctl.RunwayId is null ? null : RunwayIdentifier.NormalizeDesignator(ctl.RunwayId);
            if (ctl.NoDelete)
            {
                aircraft.Ground.AutoDeleteExempt = true;
                aircraft.Ground.NoDeleteRequested = true;
            }
            if (aircraft.Phases.ClearedRunwayId is { } armedRunwayId)
            {
                RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, armedRunwayId, ctx);
            }
            string rwyClause = ctl.RunwayId is not null ? $" runway {RunwayIdentifier.ToDisplayDesignator(ctl.RunwayId)}" : "";
            return CommandDispatcher.Ok($"Cleared to land{rwyClause}, will land behind {aircraft.Approach.FollowingCallsign}");
        }

        if (ctl.RunwayId is not null)
        {
            return new CommandResult(
                false,
                $"Cannot clear for runway {RunwayIdentifier.ToDisplayDesignator(ctl.RunwayId)} — {aircraft.Callsign} has no approach; "
                    + $"use EF {RunwayIdentifier.ToDisplayDesignator(ctl.RunwayId)} or have it follow traffic first"
            );
        }

        return new CommandResult(false, "Cannot clear to land — no runway assigned");
    }

    /// <summary>
    /// Clears to land an aircraft whose approach is held as a pending clearance: the landing clearance is stamped on
    /// that pending approach and <see cref="ApproachCommandHandler.ActivatePendingApproach"/> moves it onto the phase
    /// sequence when the route empties. The approach is never activated here — doing so would change the lateral
    /// guidance the STAR is already flying. A named runway contradicting the held approach's is refused rather than
    /// landing the aircraft on a runway nobody cleared (7110.65 §3-10-5.a).
    /// </summary>
    private static CommandResult TryClearHeldApproachToLand(
        ClearedToLandCommand ctl,
        AircraftState aircraft,
        PendingApproachInfo pending,
        DispatchContext ctx
    )
    {
        string runwayId = pending.AssignedRunway.Designator;
        if (
            (ctl.RunwayId is { } requestedRunwayId)
            && !string.Equals(RunwayIdentifier.NormalizeDesignator(requestedRunwayId), runwayId, StringComparison.OrdinalIgnoreCase)
        )
        {
            return new CommandResult(
                false,
                $"Cannot clear for runway {RunwayIdentifier.ToDisplayDesignator(requestedRunwayId)} — {aircraft.Callsign} is cleared for "
                    + $"the {pending.Clearance.ApproachId} approach to runway {RunwayIdentifier.ToDisplayDesignator(runwayId)}; "
                    + $"re-issue the approach for runway {RunwayIdentifier.ToDisplayDesignator(requestedRunwayId)} first"
            );
        }

        aircraft.Approach.PendingClearance = new PendingApproachInfo
        {
            Clearance = pending.Clearance,
            AssignedRunway = pending.AssignedRunway,
            ConnectingFix = pending.ConnectingFix,
            LandingClearance = ClearanceType.ClearedToLand,
        };
        PatternAltitudeFloor.CancelForLandingClearance(aircraft.Phases, ClearanceType.ClearedToLand);

        // Same side effects as a clearance on a live phase sequence: NODEL rides the clearance, the full-stop intent
        // drops any standing MLT/MRT so the circuit does not auto-cycle after touchdown, and a runway another aircraft
        // holds is warned about now rather than when the approach activates.
        if (ctl.NoDelete)
        {
            aircraft.Ground.AutoDeleteExempt = true;
            aircraft.Ground.NoDeleteRequested = true;
        }
        aircraft.Pattern.TrafficDirection = null;
        RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, runwayId, ctx);
        return CommandDispatcher.Ok($"Cleared to land{CommandDispatcher.RunwayLabel(pending.AssignedRunway)}");
    }

    /// <summary>
    /// Whether the live phase sequence still holds an approach ending for a landing clearance to replace — a not yet
    /// started landing, touch-and-go, stop-and-go or low-approach phase, the set
    /// <see cref="CommandDispatcher.ReplaceApproachEnding"/> swaps out.
    /// </summary>
    private static bool HasApproachEndingToReplace(PhaseList phases) =>
        phases.Phases.Any(p =>
            (p.Status == PhaseStatus.Pending)
            && (p is LandingPhase or HelicopterLandingPhase or TouchAndGoPhase or StopAndGoPhase or LowApproachPhase)
        );

    /// <summary>
    /// The refusal for a clearance naming a runway that contradicts the one the aircraft is already given — by a
    /// queued pattern entry or by a held approach clearance. 7110.65 §3-10-5.a: a new runway needs its own
    /// clearance, so the aircraft is not cleared for the one asked for.
    /// </summary>
    private static CommandResult RunwayMismatchRefusal(AircraftState aircraft, string requestedRunwayId, string assignedRunwayId) =>
        new(
            false,
            $"Cannot clear for runway {RunwayIdentifier.ToDisplayDesignator(requestedRunwayId)} — {aircraft.Callsign} is queued to enter "
                + $"the pattern for runway {RunwayIdentifier.ToDisplayDesignator(assignedRunwayId)} — re-issue the entry for runway "
                + $"{RunwayIdentifier.ToDisplayDesignator(requestedRunwayId)}, or CLC first"
        );

    /// <summary>
    /// The refusal for a landing or option clearance naming a runway other than the one the aircraft is established
    /// on. YAAT refuses a clearance naming a runway other than the one the aircraft is established for rather than
    /// retargeting it; the RPO changes runway with MLT/MRT first. Shared so CLAND and TG cannot drift apart.
    /// </summary>
    private static CommandResult EstablishedRunwayMismatchRefusal(AircraftState aircraft, string requestedRunwayId, RunwayInfo assignedRunway) =>
        new(
            false,
            $"Cannot clear for runway {RunwayIdentifier.ToDisplayDesignator(requestedRunwayId)} — {aircraft.Callsign} is established "
                + $"for runway {RunwayIdentifier.ToDisplayDesignator(assignedRunway.Designator)}"
        );

    /// <summary>
    /// The refusal for an option clearance naming a landing runway other than the aircraft's assigned one, or null
    /// when it names none or the same one. CLAND's low-approach retarget is deliberately not extended here: a
    /// touch-and-go is flown on the assigned runway, so a mismatch is refused in every phase.
    /// </summary>
    private static CommandResult? OptionRunwayMismatch(AircraftState aircraft, string? requestedRunwayId)
    {
        if ((requestedRunwayId is null) || (aircraft.Phases?.AssignedRunway is not { } assignedRunway))
        {
            return null;
        }

        if (string.Equals(RunwayIdentifier.NormalizeDesignator(requestedRunwayId), assignedRunway.Designator, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return EstablishedRunwayMismatchRefusal(aircraft, requestedRunwayId, assignedRunway);
    }

    // --- Low approach on runway A, then cleared to land on a diverging runway B (issue #292) ---
    // 7110.65 §3-10-5 subpara 3 "change to runway"; AIM §4-3-12.1 authorizes the low-approach turn
    // ("Unless otherwise authorized by ATC, the low approach should be made straight ahead...").

    // Divergence band for the low-approach runway change. Below the minimum the runways are near-parallel — a side-step,
    // which is classified by the side-step spacing (RunwayGeometry.AreCloseParallels/ApplySidestep), not this maneuver.
    // Above the maximum the heading change exceeds a single continuous base-leg turn (>90° puts the new final behind the
    // abeam line) and needs a downwind/base re-entry, so the pilot declines. 90° is the clean textbook base-to-final edge
    // (aviation review).
    private const double MinRetargetDivergenceDeg = 15.0;
    private const double MaxRetargetDivergenceDeg = 90.0;

    // Roll-out distance on the new runway's final that the turn is aimed at. This is a SHORT final by
    // design: for diverging runways that share a corner (KOAK 28R/33) the aircraft on runway A's final
    // is always well left of runway B's final, so B's final is only ever a tight, curved intercept —
    // never a 1 nm straight-in. A small gate lets the aircraft fly the low approach down A and make a
    // genuinely late, sharp turn onto B's short final, rather than peeling off a mile out.
    private const double RetargetFinalGateNm = 0.5;

    private static bool IsOnLowApproach(AircraftState aircraft)
    {
        PhaseList? phases = aircraft.Phases;
        if (phases is null)
        {
            return false;
        }

        if (phases.LandingClearance == ClearanceType.ClearedLowApproach)
        {
            return true;
        }

        return HasLowApproachPhase(phases);
    }

    // Steepest path (degrees) from the aircraft to the runway aim point at which a low approach can still be
    // turned into a landing. A judgement call by the aviation review: the publications are silent on it. A low
    // approach flies level at 100-150 ft AGL near the threshold, so a landing clearance there needs a dive.
    internal const double MaxLandingFromLowApproachPathDeg = 4.0;

    // Distance (feet) past the landing threshold of the aim point the landing path is judged against.
    private const double LandingAimPointFt = 1000.0;

    /// <summary>
    /// True when the low-approach floor is holding the aircraft level (its <see cref="LowApproachPhase"/> is
    /// current, or it is on <see cref="FinalApproachPhase"/> at or below
    /// its pending low approach's <see cref="LowApproachPhase.FloorMsl"/>, restriction included) and it is past the
    /// runway aim point (the landing threshold plus
    /// <see cref="LandingAimPointFt"/>) or above a <see cref="MaxLandingFromLowApproachPathDeg"/> path to it, so
    /// a landing (CLAND, TG, SG, COPT, LAHSO) is no longer flyable. False anywhere else: with no low approach in
    /// progress, on any pattern leg, and on final above the floor, where the aircraft flies the same glidepath a
    /// landing would.
    /// </summary>
    internal static bool IsTooHighToLandFromLowApproach(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout)
    {
        if (!IsOnLowApproach(aircraft))
        {
            return false;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        Phase? current = aircraft.Phases?.CurrentPhase;

        // The floor of the low approach on final (FinalApproachPhase's pending one), restriction included.
        double finalFloor =
            (current is FinalApproachPhase) && (FinalApproachPhase.PendingLowApproach(aircraft.Phases) is { } pendingLowApproach)
                ? pendingLowApproach.FloorMsl(runway.ElevationFt, category)
                : LowApproachPhase.FloorMslFt(runway.ElevationFt, category);
        bool heldAtTheFloor =
            (current is LowApproachPhase) || ((current is FinalApproachPhase) && (aircraft.Altitude <= finalFloor + FlightPhysics.AltitudeSnapFt));
        if (!heldAtTheFloor)
        {
            return false;
        }

        LatLon aimPoint = GeoMath.ProjectPoint(LandingThreshold.Resolve(runway, layout), runway.TrueHeading, LandingAimPointFt / GeoMath.FeetPerNm);
        double alongNm = GeoMath.AlongTrackDistanceNm(aircraft.Position, aimPoint, runway.TrueHeading.ToReciprocal());
        double heightFt = aircraft.Altitude - runway.ElevationFt;
        double angleDeg = (alongNm > 0) ? Math.Atan2(heightFt, alongNm * GeoMath.FeetPerNm) * (180.0 / Math.PI) : double.NaN;
        bool tooHigh = (alongNm <= 0) || (angleDeg > MaxLandingFromLowApproachPathDeg);

        Log.LowApproachLandingNmToTheAimPoint(aircraft.Callsign, alongNm, heightFt, angleDeg, tooHigh);
        return tooHigh;
    }

    private static CommandResult TooHighToLandFromLowApproach(AircraftState aircraft) =>
        new(false, $"Unable, too high to land, continuing low approach{CommandDispatcher.RunwayLabel(aircraft)}");

    private static bool HasLowApproachPhase(PhaseList phases) =>
        phases.CurrentPhase is LowApproachPhase
        || phases.Phases.Any(p => p is LowApproachPhase && p.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>
    /// Feasibility of turning a low approach on runway <paramref name="a"/> onto a landing on the
    /// diverging runway <paramref name="b"/> (issue #292). Returns the gate point on B's final (the
    /// roll-out target) when feasible. Reuses the EF turn-radius model so the maneuverability check is
    /// consistent with pattern entry. Evaluated at the command instant; the actual turn follows the
    /// low pass, so the along-track gate check (the aircraft must still be outbound of the gate) is the
    /// load-bearing one — the low pass then carries the aircraft down to that gate.
    /// </summary>
    internal static (bool Feasible, string Reason, double GateLat, double GateLon) EvaluateLowApproachRetargetFeasibility(
        AircraftState aircraft,
        RunwayInfo a,
        RunwayInfo b
    )
    {
        string bLabel = RunwayIdentifier.ToDisplayDesignator(b.Designator);

        // Gate point on B's final approach course, RetargetFinalGateNm out from B's threshold.
        TrueHeading bFinalOutbound = b.TrueHeading.ToReciprocal();
        (double Lat, double Lon) gate = GeoMath.ProjectPoint(b.ThresholdLatitude, b.ThresholdLongitude, bFinalOutbound, RetargetFinalGateNm);

        // (1) Divergence band.
        double divergence = a.TrueHeading.AbsAngleTo(b.TrueHeading);
        if (divergence < MinRetargetDivergenceDeg)
        {
            return (false, $"Unable, runway {bLabel} is too close to sidestep from a low approach", gate.Lat, gate.Lon);
        }
        if (divergence > MaxRetargetDivergenceDeg)
        {
            return (false, $"Unable, will re-enter the pattern for runway {bLabel}", gate.Lat, gate.Lon);
        }

        // (2) Intersecting runways: a diverging turn across a physical crossing at low altitude is
        //     unsafe. Non-intersecting pairs (e.g. KOAK 28R/33) pass.
        if (
            SegmentsIntersect(
                new LatLon(a.ThresholdLatitude, a.ThresholdLongitude),
                new LatLon(a.EndLatitude, a.EndLongitude),
                new LatLon(b.ThresholdLatitude, b.ThresholdLongitude),
                new LatLon(b.EndLatitude, b.EndLongitude)
            )
        )
        {
            return (false, $"Unable, runway {bLabel} intersects the low-approach runway", gate.Lat, gate.Lon);
        }

        // (3) Converging the wrong way / already past B's final: the aircraft must still be on the
        //     approach side of the gate so it can turn onto B's final without turning away from the field.
        double alongPastGate = GeoMath.AlongTrackDistanceNm(aircraft.Position, new LatLon(gate.Lat, gate.Lon), bFinalOutbound);
        if (alongPastGate <= 0)
        {
            return (false, $"Unable, past the final for runway {bLabel}", gate.Lat, gate.Lon);
        }

        // (4) Turn feasibility: can the aircraft roll out on B's final at the gate given its turn radius
        //     and the distance available? Use the rate the maneuver actually flies — the appended
        //     PatternEntry/FinalApproach turn at the airframe-default standard rate (3°/s), not the
        //     tighter 12°/s pattern envelope the EF loop-check uses — so the gate only approves turns
        //     the aircraft can really complete (conservative bias, aviation review).
        const double turnRateDegs = 3.0;
        double speedKts = Math.Max(aircraft.GroundSpeed, 60);
        double radiusNm = (speedKts / 3600.0) / (turnRateDegs * Math.PI / 180.0);

        double bearingToGate = GeoMath.BearingTo(aircraft.Position, new LatLon(gate.Lat, gate.Lon));
        double turnToGate = aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearingToGate));
        double turnAtGate = new TrueHeading(bearingToGate).AbsAngleTo(b.TrueHeading);
        double distToGate = GeoMath.DistanceNm(aircraft.Position, new LatLon(gate.Lat, gate.Lon));
        double arcNm = (turnToGate + turnAtGate) * Math.PI / 180.0 * radiusNm;
        if ((turnToGate + turnAtGate) > 180 && arcNm > distToGate)
        {
            return (false, $"Unable, can't make the turn to runway {bLabel}", gate.Lat, gate.Lon);
        }

        return (true, "", gate.Lat, gate.Lon);
    }

    /// <summary>
    /// Straddle test: do segments p1-p2 and p3-p4 cross? Treats lat/lon as planar, adequate at
    /// runway scale. Ignores collinear/touching edge cases (runways that merely share an endpoint
    /// are not treated as intersecting).
    /// </summary>
    private static bool SegmentsIntersect(LatLon p1, LatLon p2, LatLon p3, LatLon p4)
    {
        static double Cross(LatLon o, LatLon a, LatLon b) => ((a.Lat - o.Lat) * (b.Lon - o.Lon)) - ((a.Lon - o.Lon) * (b.Lat - o.Lat));

        double d1 = Cross(p3, p4, p1);
        double d2 = Cross(p3, p4, p2);
        double d3 = Cross(p1, p2, p3);
        double d4 = Cross(p1, p2, p4);

        return ((d1 > 0) != (d2 > 0)) && ((d3 > 0) != (d4 > 0));
    }

    /// <summary>
    /// CLAND &lt;B&gt; issued during a low approach on runway A, where B is a different diverging runway
    /// (issue #292). Flies the low pass, then a sharp turn onto B's final and a landing on B. Reassigns
    /// the runway and re-issues the landing clearance for B (7110.65 §3-10-5 change-to-runway). Rejects
    /// with a pilot "unable" when the geometry is infeasible, leaving the low approach intact.
    /// </summary>
    private static CommandResult TryRetargetLowApproachToRunway(
        ClearedToLandCommand ctl,
        AircraftState aircraft,
        RunwayInfo assignedRunway,
        DispatchContext ctx
    )
    {
        string airportId = ResolveAirportContext(aircraft);
        if (string.IsNullOrEmpty(airportId))
        {
            return new CommandResult(false, "No airport context to resolve runway");
        }

        RunwayInfo? runwayB = NavigationDatabase.Instance.GetRunway(airportId, ctl.RunwayId!);
        if (runwayB is null)
        {
            return new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(ctl.RunwayId!)} not found at {airportId}");
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);

        // A low approach then a tight turn onto a diverging runway's short final is a light-aircraft
        // VFR-pattern maneuver flown low and slow. A jet or turboprop can't fly it (aviation review),
        // so restrict it to pistons and helicopters.
        if (category is not (AircraftCategory.Piston or AircraftCategory.Helicopter))
        {
            return new CommandResult(false, "Unable, low-approach runway change is a light-aircraft maneuver");
        }

        (bool Feasible, string Reason, double GateLat, double GateLon) feasibility = EvaluateLowApproachRetargetFeasibility(
            aircraft,
            assignedRunway,
            runwayB
        );
        if (!feasibility.Feasible)
        {
            return new CommandResult(false, feasibility.Reason);
        }

        PhaseList phases = aircraft.Phases!;
        if (!HasLowApproachPhase(phases))
        {
            return new CommandResult(false, "Cannot change landing runway — not on a low approach");
        }

        // Make the low approach on A the current phase. It caches A's threshold/heading on OnStart, so
        // this must run while AssignedRunway is still A. If already current this is a no-op.
        if (phases.CurrentPhase is not LowApproachPhase)
        {
            phases.SkipTo<LowApproachPhase>(CommandDispatcher.BuildMinimalContext(aircraft, ctx.ActiveRunways));
        }
        if (phases.CurrentPhase is not LowApproachPhase lowApproach)
        {
            return new CommandResult(false, "Cannot change landing runway — not on a low approach");
        }

        lowApproach.EnableRetargetToDifferentRunway(feasibility.GateLat, feasibility.GateLon, runwayB.TrueHeading, RetargetFinalGateNm);

        // Build the runway-B tail: pattern entry onto B's final at the gate, then final + landing.
        PatternDirection directionB = PatternGeometry.InferDefaultPatternDirection(runwayB) ?? PatternDirection.Left;
        IReadOnlyList<RunwayInfo> airportRunwaysB = NavigationDatabase.Instance.GetRunways(runwayB.AirportId);
        (double? sizeOvB, double? altOvB) = PatternGeometry.ResolveAuthoredOverrides(
            runwayB,
            (ctx.GroundLayout ?? aircraft.Ground.Layout)?.FindRunway(runwayB.Designator),
            category,
            aircraft.Pattern.SizeOverrideNm,
            aircraft.Pattern.AltitudeOverrideFt
        );

        double entryAltB = GlideSlopeGeometry.AltitudeAtDistance(RetargetFinalGateNm, runwayB.ElevationFt, category);
        var patternEntryB = new PatternEntryPhase
        {
            EntryLat = feasibility.GateLat,
            EntryLon = feasibility.GateLon,
            PatternAltitude = entryAltB,
            Kind = PatternEntryKind.Final,
        };

        List<Phase> circuitB = PatternBuilder.BuildCircuit(
            new PatternCircuitRequest
            {
                Runway = runwayB,
                Category = category,
                AircraftType = aircraft.AircraftType,
                WindSpeedKt = aircraft.WindSpeedKts,
                Direction = directionB,
                EntryLeg = PatternEntryLeg.Final,
                TouchAndGo = false,
                FinalDistanceNm = RetargetFinalGateNm,
                PatternSizeNm = sizeOvB,
                AltitudeOverrideFt = altOvB,
                AirportRunways = airportRunwaysB,
                AuthoredRunway = AuthoredRunway(aircraft, ctx.GroundLayout, runwayB),
                ActiveRunways = ctx.ActiveRunways,
                Commanded = PatternCommanded.Of(aircraft),
            }
        );

        // The sharp turn onto B's short final starts far off B's centerline by design —
        // hold the lateral-alignment go-around off while the commanded join establishes.
        // Only the first final belongs to this join; any later circuit judges normally.
        if (circuitB.OfType<FinalApproachPhase>().FirstOrDefault() is { } joinFinal)
        {
            joinFinal.StartWithLateralGateGrace = true;
        }

        var bTail = new List<Phase> { patternEntryB };
        bTail.AddRange(circuitB);
        phases.ReplaceUpcoming(bTail);

        // Retarget runway + re-issue the landing clearance for B (7110.65 §3-10-5). AssignedRunway
        // flips to B only now, after the low approach cached A's geometry above.
        phases.AssignedRunway = runwayB;
        NavigationCommandHandler.SyncDestinationRunwayWithActiveStar(aircraft, runwayB.Designator);
        phases.LandingClearance = ClearanceType.ClearedToLand;
        PatternAltitudeFloor.CancelForLandingClearance(phases, ClearanceType.ClearedToLand);
        phases.ClearedRunwayId = runwayB.Designator;
        phases.LandingRunwayChangedFromLowApproach = true;
        phases.TrafficDirection = null;
        aircraft.Pattern.TrafficDirection = null;
        if (ctl.NoDelete)
        {
            aircraft.Ground.AutoDeleteExempt = true;
            aircraft.Ground.NoDeleteRequested = true;
        }

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, runwayB, ctx);

        // The controller's 7110.65 §3-10-5 form restates the runway ("CHANGE TO RUNWAY (n), RUNWAY (n) CLEARED TO LAND");
        // the response mirrors the pilot's readback, "change to runway (n), cleared to land" (PilotResponder).
        string bDisplay = RunwayIdentifier.ToDisplayDesignator(runwayB.Designator);
        return CommandDispatcher.Ok($"Change to runway {bDisplay}, cleared to land");
    }

    /// <summary>
    /// CLANDF — instructor/RPO forced landing. Grants landing clearance, commits a full-stop
    /// landing, and raises <see cref="PhaseList.ForceLanding"/> so FinalApproachPhase and
    /// LandingPhase suppress every automatic go-around and drive the aircraft to a touchdown
    /// regardless of energy state. Refused ("unable, past the end of runway") for an aircraft that
    /// has already overflown its runway on the approach. The override is lifted by a go-around, by
    /// cancelling the landing clearance (CLC/CTLC), by touchdown, and by the approach ending without
    /// completing — vectored off it, or its phase chain cleared. RPO-only (rejected in solo training
    /// unless the scenario's SoloRpoCommandsAllowed development flag is set).
    /// </summary>
    internal static CommandResult TryForceLanding(AircraftState aircraft, DispatchContext ctx)
    {
        if (ctx.RefusesRpoOnly)
        {
            return CommandDispatcher.OperatorGuidanceRefusal("CLANDF is RPO-only; clear the aircraft to land with CLAND in solo training");
        }

        if (aircraft.Phases is null)
        {
            return new CommandResult(false, "Aircraft has no active phase sequence");
        }

        if (aircraft.IsOnGround)
        {
            return new CommandResult(false, "Cannot force landing — aircraft is on the ground");
        }

        if (aircraft.Phases.AssignedRunway is not { } assignedRunway)
        {
            return new CommandResult(false, "Cannot force landing — no runway assigned");
        }

        // Past the runway's far end there is no pavement left to aim at: the forced profile would aim behind the
        // aircraft and roll it off the end. Only an aircraft that has overflown the runway on its approach reads that
        // way — its final approach, landing or go-around phase actually under way (the go-around branch below puts a
        // reversed aircraft straight onto a final behind it). An aircraft elsewhere — a pattern leg, vectors — is not
        // refused. HelicopterLandingPhase is deliberately outside this gate. Refuse before anything changes.
        bool onApproach =
            (aircraft.Phases.CurrentPhase is { Status: PhaseStatus.Active } approachPhase)
            && ((approachPhase is FinalApproachPhase) || (approachPhase is LandingPhase) || (approachPhase is GoAroundPhase));
        if (onApproach && IsPastRunwayEnd(aircraft, assignedRunway, ctx.GroundLayout))
        {
            return new CommandResult(false, $"Unable, past the end of runway {RunwayIdentifier.ToDisplayDesignator(assignedRunway.Designator)}");
        }

        // Commit a full-stop LandingPhase ending (replacing any pending TG/SAG/low-approach so
        // CLANDF always lands), mirroring CLAND. When the aircraft is already on final or in the
        // landing phase there is no pending ending to replace — the active phase reads the
        // ForceLanding flag next tick, so a failed replace there is not an error.
        bool alreadyLandingOrFinal = aircraft.Phases.CurrentPhase is FinalApproachPhase or LandingPhase or HelicopterLandingPhase;
        bool isHeli = AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter;
        Phase landing = isHeli ? new HelicopterLandingPhase() : new LandingPhase();

        if (aircraft.Phases.CurrentPhase is GoAroundPhase)
        {
            // CLANDF overrides an in-progress go-around: cancel the climb-out and re-establish the
            // aircraft on final for the assigned runway. A go-around wipes every pending landing
            // phase (GoAroundHelper.InstallGoAroundPhases → ReplaceUpcoming), so there is nothing
            // for ReplaceApproachEnding to swap; install a fresh final + full-stop landing and
            // advance to it. ForceLanding (set below) suppresses the auto-go-around
            // FinalApproachPhase would otherwise re-trigger, driving a touchdown from any energy state.
            PhaseContext reversalCtx = CommandDispatcher.BuildMinimalContext(aircraft, ctx.ActiveRunways);
            aircraft.Phases.ReplaceUpcoming([new FinalApproachPhase { SkipInterceptCheck = true }, landing]);
            aircraft.Phases.AdvanceToNext(reversalCtx);
            FlightPhysics.NotifyPhaseAdvanced(aircraft);
        }
        else if (!CommandDispatcher.ReplaceApproachEnding(aircraft.Phases, landing) && !alreadyLandingOrFinal)
        {
            return new CommandResult(false, "Cannot force landing — no approach or pattern to land from (assign an approach or pattern entry first)");
        }

        aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;
        aircraft.Phases.ClearedRunwayId = assignedRunway.Designator;
        aircraft.Phases.ForceLanding = true;
        aircraft.Phases.TrafficDirection = null;
        aircraft.Pattern.TrafficDirection = null;

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, assignedRunway, ctx);
        return CommandDispatcher.Ok($"Forcing landing{CommandDispatcher.RunwayLabel(aircraft)}");
    }

    /// <summary>
    /// True when <paramref name="aircraft"/> is at or past the landing runway's far end: its along-track distance from
    /// the landing threshold has reached the runway's landing distance.
    /// </summary>
    private static bool IsPastRunwayEnd(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? groundLayout)
    {
        LatLon landingThreshold = LandingThreshold.Resolve(runway, groundLayout);
        return ForcedLandingProfile.AlongTrackFt(aircraft.Position, landingThreshold, runway.TrueHeading)
            >= ForcedLandingProfile.LandingDistanceFt(runway, groundLayout);
    }

    internal static CommandResult TryLandAndHoldShort(
        LandAndHoldShortCommand lahso,
        AircraftState aircraft,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    )
    {
        if (aircraft.Phases is null)
        {
            return new CommandResult(false, "Aircraft has no active phase sequence");
        }

        if (aircraft.Phases.AssignedRunway is null)
        {
            return new CommandResult(false, "No assigned runway");
        }

        if (groundLayout is null)
        {
            return new CommandResult(false, "No ground layout available for LAHSO intersection calculation");
        }

        RunwayInfo runway = aircraft.Phases.AssignedRunway;

        // Find the landing runway in the ground layout
        GroundRunway? landingGround = groundLayout.FindGroundRunway(runway.Designator);
        if (landingGround is null)
        {
            return new CommandResult(false, $"Landing runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} not found in ground layout");
        }

        // Find the crossing runway in the ground layout
        GroundRunway? crossingGround = groundLayout.FindGroundRunway(lahso.CrossingRunwayId);
        if (crossingGround is null)
        {
            return new CommandResult(
                false,
                $"Crossing runway {RunwayIdentifier.ToDisplayDesignator(lahso.CrossingRunwayId)} not found in ground layout"
            );
        }

        // Compute the intersection point
        (double Lat, double Lon, double DistFromStartNm)? intersection = RunwayIntersectionCalculator.FindIntersection(landingGround, crossingGround);
        if (intersection is null)
        {
            return new CommandResult(
                false,
                $"Runway {RunwayIdentifier.ToDisplayDesignator(runway.Designator)} does not intersect "
                    + $"runway {RunwayIdentifier.ToDisplayDesignator(lahso.CrossingRunwayId)}"
            );
        }

        // Compute hold-short distance from threshold
        double holdShortDistNm = RunwayIntersectionCalculator.ComputeHoldShortDistanceNm(
            intersection.Value.DistFromStartNm,
            runway.Designator,
            landingGround,
            crossingGround.WidthFt
        );

        if (holdShortDistNm < 0.1)
        {
            return new CommandResult(
                false,
                $"Hold-short point too close to threshold for runway {RunwayIdentifier.ToDisplayDesignator(lahso.CrossingRunwayId)}"
            );
        }

        if (IsTooHighToLandFromLowApproach(aircraft, runway, groundLayout))
        {
            return TooHighToLandFromLowApproach(aircraft);
        }

        if (!CommandDispatcher.ReplaceApproachEnding(aircraft.Phases, new LandingPhase()))
        {
            return new CommandResult(false, "Cannot clear LAHSO — no pending approach (assign an approach or pattern entry first)");
        }

        LahsoEligibility eligibility = JudgeLahso(aircraft.AircraftType, runway, holdShortDistNm);
        // A decline also clears the target an earlier accepted LAHSO set: the crew now holds short of nothing.
        aircraft.Phases.LahsoHoldShort = null;
        if (eligibility.Eligible)
        {
            SetLahsoTarget(aircraft.Phases, lahso, runway, groundLayout, holdShortDistNm);
        }

        // LAHSO includes landing clearance per 7110.65 §3-10-5.b; a declined hold-short keeps it as a plain landing clearance
        // (AIM 4-3-11.b.3: the pilot in command may decline).
        aircraft.Phases.LandingClearance = ClearanceType.ClearedToLand;
        aircraft.Phases.ClearedRunwayId = runway.Designator;
        aircraft.Phases.TrafficDirection = null;
        // LAHSO is always full-stop — drop persistent pattern direction.
        aircraft.Pattern.TrafficDirection = null;

        RunwaySafetyAdvisor.WarnIfRunwayOccupied(aircraft, runway, ctx);
        if (!eligibility.Eligible)
        {
            return DeclinedLahsoResult(lahso, aircraft, runway, eligibility.Reason);
        }

        return CommandDispatcher.Ok(
            $"Cleared to land{CommandDispatcher.RunwayLabel(aircraft)}, "
                + $"hold short runway {RunwayIdentifier.ToDisplayDesignator(lahso.CrossingRunwayId)}"
        );
    }

    /// <summary>
    /// Whether <paramref name="aircraftType"/> can accept a hold-short <paramref name="holdShortDistNm"/> from the landing threshold
    /// of <paramref name="runway"/> (<see cref="LahsoGroupMinima.Judge"/>). The available landing distance is that distance capped at
    /// the runway's landing distance available (JO 7110.118C para 10.b).
    /// </summary>
    private static LahsoEligibility JudgeLahso(string aircraftType, RunwayInfo runway, double holdShortDistNm)
    {
        double availableLandingDistanceFt = Math.Min(
            holdShortDistNm * GeoMath.FeetPerNm,
            RunwayLandability.LandingDistanceAvailableFt(NavigationDatabase.Instance, runway)
        );
        return LahsoGroupMinima.Judge(aircraftType, availableLandingDistanceFt, runway.AirportElevationFt);
    }

    /// <summary>
    /// Sets <see cref="PhaseList.LahsoHoldShort"/> at <paramref name="holdShortDistNm"/> from the landing threshold — the datum
    /// <see cref="RunwayIntersectionCalculator.ComputeHoldShortDistanceNm"/> measured from.
    /// </summary>
    private static void SetLahsoTarget(
        PhaseList phases,
        LandAndHoldShortCommand lahso,
        RunwayInfo runway,
        AirportGroundLayout groundLayout,
        double holdShortDistNm
    )
    {
        LatLon holdShortPoint = GeoMath.ProjectPoint(LandingThreshold.Resolve(runway, groundLayout), runway.TrueHeading, holdShortDistNm);
        phases.LahsoHoldShort = new LahsoTarget
        {
            Lat = holdShortPoint.Lat,
            Lon = holdShortPoint.Lon,
            DistFromThresholdNm = holdShortDistNm,
            CrossingRunwayId = lahso.CrossingRunwayId,
        };
    }

    /// <summary>
    /// The result of a hold-short the crew declined: a successful command, since the landing clearance stands, with the pilot's
    /// "cleared to land runway {rwy}, unable to hold short of runway {X}" as its readback (the callsign is appended as for any
    /// readback) and the reason on the instructor line.
    /// </summary>
    private static CommandResult DeclinedLahsoResult(LandAndHoldShortCommand lahso, AircraftState aircraft, RunwayInfo runway, string? reason)
    {
        string crossing = lahso.CrossingRunwayId;
        var speech = new PilotSpeechText(
            $"cleared to land runway {PhraseologyVerbalizer.CompactRunway(runway.Designator)}, "
                + $"unable to hold short of runway {PhraseologyVerbalizer.CompactRunway(crossing)}",
            $"cleared to land runway {PhraseologyVerbalizer.SpellRunway(runway.Designator)}, "
                + $"unable to hold short of runway {PhraseologyVerbalizer.SpellRunway(crossing)}"
        );
        return new CommandResult(
            true,
            $"Cleared to land{CommandDispatcher.RunwayLabel(aircraft)}; "
                + $"unable to hold short runway {RunwayIdentifier.ToDisplayDesignator(crossing)}: {reason}"
        )
        {
            PilotReadback = new HandlerReadback(CanonicalCommandType.LandAndHoldShort, speech),
        };
    }

    internal static CommandResult TryCancelLandingClearance(AircraftState aircraft)
    {
        // A clearance pre-issued against a still-queued pattern entry has no PhaseList to cancel from
        // yet; retracting it is still a cancel.
        bool cancelledPrearm = aircraft.Pattern.PendingLandingClearance is not null;
        aircraft.Pattern.PendingLandingClearance = null;

        if (aircraft.Phases is null || aircraft.Phases.LandingClearance is null)
        {
            return cancelledPrearm ? CommandDispatcher.Ok("Cancel landing clearance") : new CommandResult(false, "No landing clearance to cancel");
        }

        aircraft.Phases.LandingClearance = null;
        aircraft.Phases.ClearedRunwayId = null;
        // Cancelling the (CLANDF-granted) landing clearance also lifts the forced-landing override.
        ForcedLandingProfile.EndForcedLanding(aircraft);
        // The hold-short instruction is part of the landing clearance LAHSO grants (7110.65 §3-10-5.b), so it
        // is cancelled with it — the amended-clearance case of AIM 4-3-11.b.5. Otherwise the aircraft would
        // still brake to a point it no longer holds a clearance for.
        aircraft.Phases.LahsoHoldShort = null;
        return CommandDispatcher.Ok($"Cancel landing clearance{RunwayClause(aircraft.Phases.AssignedRunway, readbackNamesRunway: false)}");
    }

    /// <summary>
    /// Determines the entry kind for a PatternEntryPhase. Non-downwind legs map
    /// directly; a downwind entry is classified by the angular delta between the
    /// aircraft's current track and the downwind course.
    /// </summary>
    internal static PatternEntryKind ClassifyEntryKind(
        AircraftState aircraft,
        RunwayInfo runway,
        PatternDirection direction,
        PatternEntryLeg entryLeg
    )
    {
        return entryLeg switch
        {
            PatternEntryLeg.Upwind => PatternEntryKind.Upwind,
            PatternEntryLeg.Base => PatternEntryKind.Base,
            PatternEntryLeg.Final => PatternEntryKind.Final,
            _ => PatternEntryPhase.ClassifyDownwindEntry(
                aircraft.Position,
                aircraft.TrueTrack,
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
                runway.TrueHeading,
                runway.TrueHeading.ToReciprocal(),
                direction
            ),
        };
    }
}

internal static partial class PatternCommandHandlerLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[EF-LoopCheck] {Callsign}: vfr={IsVfr}, hdg={Hdg:F0}, brg→entry={Brg:F0}, turnToEntry={T1:F0}°, turnAtEntry={T2:F0}°, "
            + "spd={Spd:F0}kt, rate={Rate:F0}°/s, r={R:F2}nm, dist={Dist:F1}nm, arc={Arc:F1}nm"
    )]
    internal static partial void EFLoopCheckVfrHdgBrgEntry(
        this ILogger logger,
        string callsign,
        bool isVfr,
        double hdg,
        double brg,
        double t1,
        double t2,
        double spd,
        double rate,
        double r,
        double dist,
        double arc
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[EF-Reject] {Callsign}: shortFinal={ShortFinal} crossingInsideFloor={Crossing} cannotCompleteTurns={CannotTurn} — "
            + "acAlong={AcAlong:F2}nm entryAlong={EntryAlong:F2}nm crossTrack={Cross:F2}nm angleOffFinal={AngleF:F0}° "
            + "trackingOutbound={Tracking}"
    )]
    internal static partial void EFRejectShortFinalCrossingInsideFloorCannotCompleteTurnsAcAlong(
        this ILogger logger,
        string callsign,
        bool shortFinal,
        bool crossing,
        bool cannotTurn,
        double acAlong,
        double entryAlong,
        double cross,
        double angleF,
        bool tracking
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ChangePatternDirection] {Callsign}: retargeted active go-around as {Dir} pattern climb-out for {Rwy}"
    )]
    internal static partial void ChangePatternDirectionRetargetedActiveGoAroundAs(
        this ILogger logger,
        string callsign,
        PatternDirection dir,
        string rwy
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[ChangePatternDirection] {Callsign}: rebuilt chain from {Leg} for {Dir} {Rwy} (flown {Flown}), "
            + "runwaySwitch={Switch}, wrongSide={WrongSide}"
    )]
    internal static partial void ChangePatternDirectionRebuiltChainFromForFlown(
        this ILogger logger,
        string callsign,
        PatternEntryLeg leg,
        PatternDirection dir,
        string rwy,
        string flown,
        bool @switch,
        bool wrongSide
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternTurn] {Callsign}: armed early crosswind turn on pending Upwind (TC during takeoff)")]
    internal static partial void PatternTurnArmedEarlyCrosswindTurnOn(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: armed IsExtended on pending UpwindPhase already in queue")]
    internal static partial void ExtendPatternArmedIsExtendedOnPendingUpwindPhase(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: set ExtendNextUpwind flag — next circuit not yet queued")]
    internal static partial void ExtendPatternSetExtendNextUpwindFlagNextCircuit(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: armed IsExtended on pending entry UpwindPhase")]
    internal static partial void ExtendPatternArmedIsExtendedOnPendingEntry(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: armed IsExtended on pending entry CrosswindPhase")]
    internal static partial void ExtendPatternArmedIsExtendedOnPendingEntry2(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: armed IsExtended on pending entry DownwindPhase")]
    internal static partial void ExtendPatternArmedIsExtendedOnPendingEntry3(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: pre-armed IsExtended on pending CrosswindPhase")]
    internal static partial void ExtendPatternPreArmedIsExtendedOnPending(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: pre-armed IsExtended on pending DownwindPhase")]
    internal static partial void ExtendPatternPreArmedIsExtendedOnPending2(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ExtendPattern] {Callsign}: rolled back to {Leg}, IsExtended=true on first phase")]
    internal static partial void ExtendPatternRolledBackToIsExtendedTrue(this ILogger logger, string callsign, PatternEntryLeg leg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternModifier] {Callsign}: pre-armed {Kind} {Leg} against queued {Entry}")]
    internal static partial void PatternModifierPreArmedAgainstQueued(
        this ILogger logger,
        string callsign,
        PendingEntryModifierKind kind,
        PatternEntryLeg leg,
        string entry
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternClearance] {Callsign}: pre-issued {Clearance} rwy {Runway} against queued {Entry}")]
    internal static partial void PatternClearancePreIssuedRwyAgainstQueued(
        this ILogger logger,
        string callsign,
        ClearanceType clearance,
        string runway,
        string entry
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[PatternClearance] {Callsign}: consumed pre-issued {Clearance} onto the new {Runway} circuit (pattern runway {PatternRunway})"
    )]
    internal static partial void PatternClearanceConsumedPreIssuedOntoThe(
        this ILogger logger,
        string callsign,
        ClearanceType clearance,
        string runway,
        string patternRunway
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternModifier] {Callsign}: queued {Kind} {Leg} for the next circuit")]
    internal static partial void PatternModifierQueuedForTheNextCircuit(
        this ILogger logger,
        string callsign,
        PendingEntryModifierKind kind,
        PatternEntryLeg leg
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternModifier] {Callsign}: consumed pending {Kind} {Leg} onto new circuit")]
    internal static partial void PatternModifierConsumedPendingOntoNewCircuit(
        this ILogger logger,
        string callsign,
        PendingEntryModifierKind kind,
        PatternEntryLeg leg
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternEntry.LeadIn] {Callsign}: 45° score={Score45:F1} XDW score={ScoreXDW:F1} → {Chosen}")]
    internal static partial void PatternEntryLeadIn45ScoreXDWScore(
        this ILogger logger,
        string callsign,
        double score45,
        double scoreXDW,
        string chosen
    );

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[EF-Retarget] {Callsign}: alongTrack={Along:F2}nm rightOffset={Cross:F2}nm angleOffFinal={AngleFinal:F0}° "
            + "angleOffOutbound={AngleOut:F0}° side={Side}"
    )]
    internal static partial void EFRetargetAlongTrackNmRightOffsetNm(
        this ILogger logger,
        string callsign,
        double along,
        double cross,
        double angleFinal,
        double angleOut,
        PatternDirection side
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternAltitude] {Callsign}: no queued pattern leg to refresh")]
    internal static partial void PatternAltitudeNoQueuedPatternLegTo(this ILogger logger, string callsign);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[PatternAltitude] {Callsign}: no airport to resolve the queued pattern legs' runway, not refreshed"
    )]
    internal static partial void PatternAltitudeNoAirportToResolveThe(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PatternAltitude] {Callsign}: queued pattern legs match no runway at {Airport}, not refreshed")]
    internal static partial void PatternAltitudeQueuedPatternLegsMatchNo(this ILogger logger, string callsign, string airport);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[LowApproachLanding] {Callsign}: {Along:F3}nm to the aim point, {Height:F0}ft above the runway, path {Angle:F2}°, "
            + "tooHigh={TooHigh}"
    )]
    internal static partial void LowApproachLandingNmToTheAimPoint(
        this ILogger logger,
        string callsign,
        double along,
        double height,
        double angle,
        bool tooHigh
    );
}

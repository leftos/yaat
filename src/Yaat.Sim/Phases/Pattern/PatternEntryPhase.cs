using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases.Pattern;

/// <summary>
/// Classifies how a pattern entry is joining the traffic pattern, so the client
/// can render informative status text (e.g. "direct left downwind 28R" vs
/// "45 to left downwind 28R"). Computed at phase construction by the caller.
/// </summary>
public enum PatternEntryKind
{
    /// <summary>Joining downwind from roughly along the downwind course (≤20° angular delta).</summary>
    Direct,

    /// <summary>
    /// Classic 45° intercept to downwind (AIM 4-3-3 / AC 90-66C §11.3): 20°–60° angular
    /// delta from the pattern side of the runway.
    /// </summary>
    FortyFive,

    /// <summary>
    /// True crosswind→downwind transition (>60° angular delta) from the upwind /
    /// non-pattern side of the runway, where the join turn matches pattern direction.
    /// Aircraft on the pattern side at a perpendicular angle are classified as
    /// <see cref="Midfield"/> instead.
    /// </summary>
    Crosswind,

    /// <summary>Joining on the upwind leg (parallel to departure end), used for go-around re-entry and wrong-side corrections.</summary>
    Upwind,

    /// <summary>Joining directly onto base.</summary>
    Base,

    /// <summary>Joining directly onto final (straight-in).</summary>
    Final,

    /// <summary>
    /// Joining downwind from the pattern side at a misaligned angle — neither
    /// a clean AIM 4-3-3 45° entry (which arrives on the pattern side at
    /// roughly 45° to the downwind course) nor a true crosswind→downwind turn
    /// (which crosses from the upwind/non-pattern side). Covers midfield-cross
    /// and teardrop-family entries where the join turn opposes pattern direction.
    /// </summary>
    Midfield,
}

/// <summary>
/// Navigates an airborne aircraft to a pattern entry point, descending to pattern
/// altitude and decelerating to pattern speed. Inserted before the first pattern
/// leg phase (downwind, base, etc.) when the aircraft is far from the pattern.
/// Completes when the entry point is reached (NavigationRoute drained by FlightPhysics).
/// </summary>
public sealed class PatternEntryPhase : Phase
{
    private static readonly ILogger Log = SimLog.CreateLogger("PatternEntryPhase");

    public required double EntryLat { get; init; }
    public required double EntryLon { get; init; }

    /// <summary>
    /// The level the entry is flown at (ft MSL). An altitude given beside the entry moves it before the phase starts
    /// (<see cref="PatternBuilder.SetPendingPatternAltitude"/>); <see cref="OnStart"/> reads it once.
    /// </summary>
    public required double PatternAltitude { get; set; }

    /// <summary>
    /// How the aircraft is joining the pattern. Set by the caller at construction
    /// based on aircraft track vs downwind course and the target entry leg.
    /// </summary>
    public required PatternEntryKind Kind { get; init; }

    /// <summary>
    /// Optional lead-in waypoint placed before the entry point so the aircraft
    /// aligns with the leg heading before reaching the entry point.
    /// </summary>
    public double? LeadInLat { get; init; }
    public double? LeadInLon { get; init; }

    /// <summary>Name of the lead-in's navigation target; it stays in the route until the lead-in is passed.</summary>
    internal const string LeadInTargetName = "PTN-LEADIN";

    /// <summary>Name of the entry point's navigation target, the fix the entry is made to.</summary>
    internal const string PatternEntryTargetName = "PTN-ENTRY";

    private bool _hasAnnouncedInitialCall;

    public override string Name => "Pattern Entry";
    public override bool ManagesSpeed => true;

    /// <inheritdoc/>
    public override bool CanSuspendForBoundaryHold(PhaseContext ctx) => true;

    /// <summary>
    /// In place: the entry flies to fixed points, so it carries on from wherever the orbit left the aircraft. A second
    /// <see cref="OnStart"/> would rebuild the route and repeat the initial call.
    /// </summary>
    public override HoldResume ResumeAfterBoundaryHold(PhaseContext ctx) => HoldResume.InPlace;

    public override void OnStart(PhaseContext ctx)
    {
        ctx.Targets.NavigationRoute.Clear();
        // The controller's "at or above" altitude raises the entry's level, the PTN-ENTRY restriction with it, so the descent
        // planner stops at the floor too.
        double entryAltitudeFt = PatternAltitudeFloor.Clamp(ctx.Aircraft.Phases, PatternAltitude);

        if (LeadInLat is not null && LeadInLon is not null)
        {
            // The lead-in shapes the turn onto the leg being joined, so it is always flown fly-by, however sharp the
            // heading change it asks for.
            ctx.Targets.NavigationRoute.Add(
                new NavigationTarget
                {
                    Position = new LatLon(LeadInLat.Value, LeadInLon.Value),
                    Name = LeadInTargetName,
                    ForceFlyBy = true,
                }
            );
        }

        ctx.Targets.NavigationRoute.Add(
            new NavigationTarget
            {
                Position = new LatLon(EntryLat, EntryLon),
                Name = PatternEntryTargetName,
                AltitudeRestriction = new CifpAltitudeRestriction(CifpAltitudeRestrictionType.At, (int)entryAltitudeFt)
                {
                    Source = CifpAltitudeRestrictionSource.System,
                },
            }
        );
        ctx.Targets.TargetTrueHeading = null;
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = null;
        }
        ctx.Targets.PreferredTurnDirection = null;

        // Set target altitude; UpdateDescentPlanning in FlightPhysics computes
        // the required descent rate from the AltitudeRestriction on PTN-ENTRY.
        ctx.Targets.TargetAltitude = entryAltitudeFt;
        if (ctx.Aircraft.Altitude < entryAltitudeFt - 100)
        {
            ctx.Targets.DesiredVerticalRate = AircraftPerformance.InitialClimbRate(ctx.AircraftType, ctx.Category);
        }

        // Decelerate toward the speed of the leg being joined, not to pattern speed regardless of it.
        // A Final entry hands straight to FinalApproachPhase and a Base entry to BasePhase, both of
        // which immediately command a lower speed; commanding downwind speed here would accelerate the
        // aircraft on short final and leave no distance to bleed it off again. The #292 low-approach
        // runway retarget builds a Final entry half a mile from the threshold.
        // A controller speed assignment outranks the leg baseline (7110.65 §5-7-4).
        if (!ctx.Targets.HasExplicitSpeedCommand)
        {
            ctx.Targets.TargetSpeed = SelectEntrySpeed(ctx);
        }

        double dist = GeoMath.DistanceNm(ctx.Aircraft.Position, new LatLon(EntryLat, EntryLon));
        Log.PatternEntryNavigatingToEntryDistNm(ctx.Aircraft.Callsign, dist, ctx.Aircraft.Altitude, PatternAltitude);

        // Initial-contact closed-traffic request for VFR pattern aircraft. Anchors distance/bearing
        // to the runway threshold (closest stable airport reference available to the phase).
        if (
            ctx.Aircraft.FlightPlan.IsVfr
            && !_hasAnnouncedInitialCall
            && ctx.Runway is not null
            && ctx.PilotContacts.ResolveFor(ctx.Aircraft, "TWR", ctx.Runway.AirportId, ctx.ToEligibilityContext(), true) is { } answering
            && !answering.HasInitialContact(ctx.Aircraft)
        )
        {
            var airportPos = new LatLon(ctx.Runway.ThresholdLatitude, ctx.Runway.ThresholdLongitude);
            int altitudeFt = (int)Math.Round(ctx.Aircraft.Altitude);
            string facilityCallName = PilotResponder.ResolveAnsweringCallName(answering, "TWR", "tower");
            PilotSpeechText line = PilotResponder.BuildClosedTrafficRequest(ctx.Aircraft, airportPos, altitudeFt, facilityCallName, ctx.AtisLetter);
            PilotResponder.QueueSoloPilotTransmission(ctx.Aircraft, line, PilotTransmissionKind.Proactive, initialContact: true);
            PilotRequestTracker.RecordRequest(
                ctx.Aircraft,
                PilotPendingRequestKind.Landing,
                ctx.ScenarioElapsedSeconds,
                line,
                PilotRequestContext.Runway(ctx.Runway.Designator, facilityCallName)
            );
            _hasAnnouncedInitialCall = true;
            answering.MarkInitialContact(ctx.Aircraft);
        }
    }

    /// <summary>
    /// How close to the threshold a Final entry has to join before the entry itself commands approach
    /// speed. Beyond it, <see cref="Phases.Tower.FinalApproachPhase"/>'s staged 1.3·Vref → Vref profile
    /// owns the deceleration, and commanding Vref early would fly the whole run-in slow — well outside
    /// the 170/210 kt floors of 7110.65 §5-7-3.c.1(b) for an arriving turbojet. The default Final entry
    /// point is the glideslope/TPA intercept (about 4.7 nm for a jet), so only a deliberately close-in
    /// join qualifies — chiefly the #292 low-approach runway retarget, which builds its entry 0.5 nm out.
    /// </summary>
    private const double CloseInFinalEntryNm = 2.0;

    /// <summary>
    /// The speed of the leg being joined. A Final entry hands straight to FinalApproachPhase and a Base
    /// entry to BasePhase, both of which immediately command that speed; commanding pattern speed
    /// regardless of entry kind would accelerate a close-in join with no room to bleed it off again.
    /// </summary>
    private double SelectEntrySpeed(PhaseContext ctx)
    {
        if (Kind == PatternEntryKind.Base)
        {
            return PatternCompression.BaseSpeed(PatternCompression.UpcomingCircuit(ctx.Aircraft.Phases), ctx.AircraftType, ctx.Category);
        }

        if (Kind == PatternEntryKind.Final && ctx.Runway is { } runway)
        {
            double entryToThresholdNm = GeoMath.DistanceNm(
                new LatLon(EntryLat, EntryLon),
                new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude)
            );
            if (entryToThresholdNm <= CloseInFinalEntryNm)
            {
                return AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
            }
        }

        return PatternCompression.DownwindSpeed(PatternCompression.UpcomingCircuit(ctx.Aircraft.Phases), ctx.AircraftType, ctx.Category);
    }

    public override bool OnTick(PhaseContext ctx)
    {
        // Lead-not-found / lead-on-ground / runaway-distance watchdog. See
        // DownwindPhase.OnTick for the full rationale. A cancel can replace or
        // clear this phase list mid-tick — bail out when it fires.
        if (AirborneFollowHelper.CheckLeadLifecycle(ctx))
        {
            return false;
        }

        // If the aircraft is following, close the gap during entry rather
        // than waiting until DownwindPhase to engage spacing control. Use
        // free-flight desired spacing (wider than pattern-tight) because the
        // aircraft isn't on a pattern leg yet — real pilots don't tighten to
        // pattern rhythm until they're actually on the downwind. DownwindSpeed
        // is the fixed baseline each tick; feeding the previous TargetSpeed
        // back in would compound the ±20 kt clamp over ticks. Gate on the follow
        // target, NOT on TargetSpeed: physics snaps TargetSpeed to null once the leg
        // speed is reached, which would silently stop spacing for a settled follower.
        if (ctx.Aircraft.Approach.FollowingCallsign is not null)
        {
            double normalSpeed = PatternCompression.DownwindSpeed(
                PatternCompression.UpcomingCircuit(ctx.Aircraft.Phases),
                ctx.AircraftType,
                ctx.Category
            );
            double minSpeed = AircraftPerformance.ApproachSpeed(ctx.AircraftType, ctx.Category);
            double? adjusted = AirborneFollowHelper.GetAdjustedSpeedFreeFlight(ctx, normalSpeed, minSpeed);
            if (adjusted is not null)
            {
                // Spacing only ever SLOWS the follower below the entry baseline; never speeds
                // it up to chase a far lead.
                ctx.Targets.TargetSpeed = Math.Min(adjusted.Value, normalSpeed);
            }
        }

        // FlightPhysics drains NavigationRoute as waypoints are reached
        return ctx.Targets.NavigationRoute.Count == 0;
    }

    public override PhaseDto ToSnapshot() =>
        new PatternEntryPhaseDto
        {
            Status = (int)Status,
            ElapsedSeconds = ElapsedSeconds,
            Requirements = Requirements.Count > 0 ? [.. Requirements.Select(r => r.ToSnapshot())] : null,
            EntryLat = EntryLat,
            EntryLon = EntryLon,
            PatternAltitude = PatternAltitude,
            Kind = (int)Kind,
            LeadInLat = LeadInLat,
            LeadInLon = LeadInLon,
            HasAnnouncedInitialCall = _hasAnnouncedInitialCall,
        };

    public static PatternEntryPhase FromSnapshot(PatternEntryPhaseDto dto)
    {
        var phase = new PatternEntryPhase
        {
            EntryLat = dto.EntryLat,
            EntryLon = dto.EntryLon,
            PatternAltitude = dto.PatternAltitude,
            Kind = (PatternEntryKind)dto.Kind,
            LeadInLat = dto.LeadInLat,
            LeadInLon = dto.LeadInLon,
            _hasAnnouncedInitialCall = dto.HasAnnouncedInitialCall,
            Status = (PhaseStatus)dto.Status,
            ElapsedSeconds = dto.ElapsedSeconds,
        };
        return phase;
    }

    /// <summary>
    /// Classifies a downwind entry by the angular delta between the aircraft's
    /// current track and the downwind course, combined with which side of the
    /// runway centerline the aircraft is on. AIM 4-3-3's 45° entry arrives on
    /// the pattern side at roughly 45° off-course; a real crosswind→downwind
    /// turn crosses from the upwind (non-pattern) side. Aircraft that are
    /// angularly perpendicular *but* already on the pattern side, or aircraft
    /// approaching at 45° from the wrong side, are classified as
    /// <see cref="PatternEntryKind.Midfield"/> — the join turn opposes the
    /// pattern's natural turn direction. Aircraft straddling the centerline
    /// (within <c>CenterlineEpsilonNm</c>) are treated as on-pattern-side so
    /// classification doesn't whipsaw tick-to-tick. For non-downwind target
    /// legs, callers should pass the leg directly (Upwind/Base/Final).
    /// </summary>
    public static PatternEntryKind ClassifyDownwindEntry(
        LatLon aircraftPosition,
        TrueHeading aircraftTrack,
        LatLon runwayThreshold,
        TrueHeading runwayHeading,
        TrueHeading downwindCourse,
        PatternDirection patternDirection
    )
    {
        double delta = aircraftTrack.AbsAngleTo(downwindCourse);

        if (delta <= 20.0)
        {
            return PatternEntryKind.Direct;
        }

        // Signed pattern-side distance: positive = on pattern side, negative = on
        // upwind/non-pattern side. Aircraft within CenterlineEpsilonNm of the
        // axis are ambiguous; bias them toward the friendly label for the angle
        // bucket (FortyFive for 45°-ish, Crosswind for perpendicular).
        double crossTrack = GeoMath.SignedCrossTrackDistanceNm(aircraftPosition, runwayThreshold, runwayHeading);
        double patternSign = patternDirection == PatternDirection.Right ? 1.0 : -1.0;
        double patternSideDist = crossTrack * patternSign;

        if (delta <= 60.0)
        {
            // 45° bucket: anything that isn't clearly on the wrong side counts as 45°.
            return patternSideDist >= -CenterlineEpsilonNm ? PatternEntryKind.FortyFive : PatternEntryKind.Midfield;
        }
        // Perpendicular bucket: anything that isn't clearly on the pattern side counts as crosswind.
        return patternSideDist > CenterlineEpsilonNm ? PatternEntryKind.Midfield : PatternEntryKind.Crosswind;
    }

    /// <summary>
    /// Cross-track tolerance around the extended centerline. Aircraft within
    /// this band are treated as on the pattern side so the classification
    /// doesn't flip while the aircraft is roughly over the runway axis.
    /// </summary>
    private const double CenterlineEpsilonNm = 0.25;

    public override CommandAcceptance CanAcceptCommand(CanonicalCommandType cmd)
    {
        // Speed adjustments are additive. Altitude (CM/DM) deliberately clears the
        // pattern entry and warns the RPO (see PhaseClearWarningTests): a climb/descend
        // during the entry maneuver usually means the aircraft is no longer being
        // sequenced into this pattern, and the RPO must know the entry was cancelled.
        if (IsSpeedFamilyCommand(cmd))
        {
            return CommandAcceptance.Allowed;
        }

        return cmd switch
        {
            CanonicalCommandType.ClearedToLand => CommandAcceptance.Allowed,
            CanonicalCommandType.ForceLanding => CommandAcceptance.Allowed,
            CanonicalCommandType.LandAndHoldShort => CommandAcceptance.Allowed,
            CanonicalCommandType.ClearedForOption => CommandAcceptance.Allowed,
            CanonicalCommandType.GoAround => CommandAcceptance.Allowed,
            CanonicalCommandType.Follow => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeShortApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.MakeNormalApproach => CommandAcceptance.Allowed,
            CanonicalCommandType.Delete => CommandAcceptance.ClearsPhase,
            _ => CommandAcceptance.ClearsPhase,
        };
    }
}

internal static partial class PatternEntryPhaseLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[PatternEntry] {Callsign}: navigating to entry, dist={Dist:F1}nm, alt={Alt:F0}ft, tgtAlt={TgtAlt:F0}ft"
    )]
    internal static partial void PatternEntryNavigatingToEntryDistNm(this ILogger logger, string callsign, double dist, double alt, double tgtAlt);
}

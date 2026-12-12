using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Consequence engine for the AIM §5-5-11.a.3 disjunction: a pilot on a visual approach must
/// at all times have EITHER the airport OR the preceding aircraft in sight. The detectors —
/// <c>SimulationEngine.TickVisualDetection</c> (per-second maintain checks) and
/// <see cref="AirborneFollowHelper.CheckLeadLifecycle"/> (physics sub-tick follow lifecycle) —
/// flip the two in-sight flags and route their loss events here; this class owns what happens
/// next:
/// <list type="bullet">
/// <item><description><b>Lost the lead, field held</b> — a separation-responsibility handback,
/// not an approach termination: the follow clears (no leg freeze — §7-4-3.c.3 authorizes
/// proceeding to the airport), the pilot reports it, and the instructor is warned that radar
/// separation must be reassumed.</description></item>
/// <item><description><b>Lost the field, lead held</b> — legal steady state (§7-4-3.c.2 NOTE:
/// a follower never needed the field report); silent on frequency.</description></item>
/// <item><description><b>Lost everything</b> — the visual is no longer legal. Committed
/// (short final at/below <see cref="CommittedAglFt"/>) → go-around with the reason spoken
/// (AIM §5-5-5.a.2). Otherwise → level off, hold present heading, request vectors — AIM
/// §5-5-11.a.5 has the pilot advise ATC immediately and ask when they need to climb (the
/// controller decides), and pilots do not know the MVA, so no self-initiated climb. Either
/// way the clearance is VOIDED so a weather flicker cannot
/// silently resurrect an approach the controller believes is dead (§7-4-1: handled as any
/// go-around; a new clearance must be issued).</description></item>
/// </list>
/// </summary>
internal static class VisualApproachHelper
{
    /// <summary>
    /// Commit gate for the go-around-vs-level-off split: at/below 1000 ft AGL on an
    /// approach-terminal phase, a level-off is no longer a normal maneuver and the aircraft
    /// executes a go-around instead. 1000 ft AGL is standard pattern altitude (AIM §4-3-3)
    /// and the minimum ceiling on which a visual approach may be predicated at all
    /// (7110.65 §7-4-3.b via AIM §5-5-11.b.1).
    /// </summary>
    internal const double CommittedAglFt = 1000.0;

    public static bool IsOnVisualApproach(AircraftState aircraft) =>
        aircraft.Phases?.ActiveApproach?.ApproachId.StartsWith("VIS", StringComparison.Ordinal) == true;

    /// <summary>
    /// Shared handler for a follower losing sight of (or losing) its lead, called by both
    /// detectors so the same loss event gets the same consequence regardless of which
    /// cadence saw it first. Clears the follow; then per the disjunction: field held →
    /// handback (report + instructor warning, visual continues); nothing held on a visual →
    /// the visual ends. Non-visual follows (a pattern FOLLOW, a kept approach) keep the historical freeze
    /// behavior: the follower's only outstanding instruction was to follow, so it holds its
    /// present leg awaiting a controller turn, and an approach continues; an IFR follower also
    /// tells the instructor that visual separation ended.
    /// <paramref name="fieldAlsoLostThisTick"/> names the field in the end-of-visual
    /// transmission when both references were lost in the same evaluation.
    /// </summary>
    public static void HandleTrafficContactLost(PhaseContext ctx, string targetCallsign, bool fieldAlsoLostThisTick)
    {
        AircraftState follower = ctx.Aircraft;
        bool wasFollowing = follower.Approach.FollowingCallsign is not null;

        // The pilot just reported losing sight — the in-sight report is consumed with
        // the loss, unlike a command-driven follow cancel (where the pilot still sees
        // the traffic). LastReportedTrafficCallsign survives for a later bare FOLLOW.
        follower.Approach.HasReportedTrafficInSight = false;

        if (!IsOnVisualApproach(follower))
        {
            AirborneFollowHelper.CancelFollowHoldingLeg(follower);
            Pilot.PilotResponder.RouteByTunedPosition(
                follower,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildLostSightOfTraffic(follower, targetCallsign)
            );

            // An IFR follow is pilot-applied visual separation: with sight lost, the controller is back to radar separation
            // (7110.65 §7-2-1, §4-8-11.c). A VFR follower's own call is all there is (AIM §5-5-12.a.2); an aircraft with
            // no flight plan counts as VFR.
            if (wasFollowing && AirborneFollowHelper.IsIfrFollower(follower))
            {
                follower.PendingWarnings.Add(VisualSeparationTerminatedWarning(follower.Callsign));
            }

            return;
        }

        AirborneFollowHelper.ClearFollowState(follower);

        if (follower.Approach.HasReportedFieldInSight)
        {
            Pilot.PilotResponder.RouteByTunedPosition(
                follower,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildLostSightOfTrafficFieldInSight(follower, targetCallsign)
            );
            follower.PendingWarnings.Add(VisualSeparationTerminatedWarning(follower.Callsign));
            return;
        }

        EndVisualLostReference(ctx, fieldAlsoLostThisTick, true, targetCallsign);
    }

    /// <summary>
    /// The committed loss of visual reference: a go-around (spoken reason) when the room's automatic go-arounds include its
    /// reason (<see cref="VisualLossReason"/>). Otherwise the aircraft keeps its approach and clearance and continues to land,
    /// the pilot still reporting the loss (<see cref="ReportKeptLoss"/>), and the reason is latched so the nothing-in-sight
    /// backstop answers to it on later ticks.
    /// </summary>
    private static void GoAroundUnlessKept(PhaseContext ctx, bool lostField, bool lostTraffic, string? leadCallsign)
    {
        AircraftState aircraft = ctx.Aircraft;
        AutoGoAroundReasons reason = VisualLossReason(aircraft, lostField, lostTraffic);
        if (!ctx.AllowsAutoGoAround(reason))
        {
            // The backstop's first entry (no loss kept yet, none this tick) makes its own call, once.
            bool backstopCall = !lostField && !lostTraffic && (aircraft.Approach.SuppressedVisualLoss == AutoGoAroundReasons.None);
            aircraft.Approach.SuppressedVisualLoss = reason;
            ReportKeptLoss(ctx, lostField, lostTraffic ? leadCallsign : null, backstopCall);
            return;
        }

        aircraft.Approach.SuppressedVisualLoss = AutoGoAroundReasons.None;
        // Trigger routes the transmission and installs the go-around;
        // InstallGoAroundPhases voids the visual clearance.
        GoAroundHelper.Trigger(ctx, Pilot.PilotResponder.BuildGoingAroundLostVisualReference(aircraft, lostField, lostTraffic));
    }

    /// <summary>
    /// A kept loss is still reported, as a loss with the field in sight is: the traffic lost from sight
    /// (<paramref name="lostTrafficCallsign"/>) with, for an IFR follower, the instructor's warning that visual separation ended,
    /// and the field lost from sight. The backstop (neither lost this tick) makes its "don't have the field in sight" call on
    /// its first entry only (<paramref name="backstopCall"/>); after a loss already reported it says nothing new.
    /// </summary>
    private static void ReportKeptLoss(PhaseContext ctx, bool lostField, string? lostTrafficCallsign, bool backstopCall)
    {
        if (backstopCall)
        {
            Pilot.PilotResponder.RouteByTunedPosition(
                ctx.Aircraft,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildNoVisualReference(ctx.Aircraft)
            );
        }

        AircraftState aircraft = ctx.Aircraft;
        if (lostTrafficCallsign is not null)
        {
            Pilot.PilotResponder.RouteByTunedPosition(
                aircraft,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildLostSightOfTraffic(aircraft, lostTrafficCallsign)
            );
            if (AirborneFollowHelper.IsIfrFollower(aircraft))
            {
                aircraft.PendingWarnings.Add(VisualSeparationTerminatedWarning(aircraft.Callsign));
            }
        }

        if (lostField)
        {
            Pilot.PilotResponder.RouteByTunedPosition(
                aircraft,
                Pilot.PilotReportRouting.From(ctx),
                Pilot.PilotResponder.BuildLostSightOfField(aircraft)
            );
        }
    }

    /// <summary>
    /// The automatic-go-around reasons a committed loss answers to (either one on sends the aircraft around): traffic spacing
    /// for the traffic to follow lost from sight, approach quality for the field, both when both were lost the same tick. The
    /// backstop (neither lost this tick) answers to a loss kept earlier, when there is one.
    /// </summary>
    private static AutoGoAroundReasons VisualLossReason(AircraftState aircraft, bool lostField, bool lostTraffic)
    {
        if (lostTraffic)
        {
            return AutoGoAroundReasons.TrafficSpacing | (lostField ? AutoGoAroundReasons.ApproachQuality : AutoGoAroundReasons.None);
        }

        bool backstopAfterAKeptLoss = !lostField && (aircraft.Approach.SuppressedVisualLoss != AutoGoAroundReasons.None);
        return backstopAfterAKeptLoss ? aircraft.Approach.SuppressedVisualLoss : AutoGoAroundReasons.ApproachQuality;
    }

    /// <summary>
    /// Whether a committed loss of visual reference was kept from going around for reasons the room's automatic go-arounds
    /// (<paramref name="autoGoArounds"/>) still leave out, and the aircraft is still committed: the backstop then stays quiet
    /// instead of re-entering every tick. Once it climbs out of the committed band (a touch-and-go, a low approach) the backstop
    /// runs again and ends the visual with a level-off and a request for vectors.
    /// </summary>
    internal static bool IsKeptLossStillOff(AircraftState aircraft, AutoGoAroundReasons autoGoArounds, double fieldElevation) =>
        (aircraft.Approach.SuppressedVisualLoss != AutoGoAroundReasons.None)
        && ((autoGoArounds & aircraft.Approach.SuppressedVisualLoss) == 0)
        && IsCommitted(aircraft, fieldElevation);

    /// <summary>
    /// Committed to the landing: on base, final, landing or a low approach at or below <see cref="CommittedAglFt"/> above
    /// <paramref name="fieldElevation"/>. BasePhase counts: at/below TPA on base the level-off heading points across the
    /// extended centerline into the final approach course, so the go-around is the only safe self-initiated maneuver.
    /// </summary>
    internal static bool IsCommitted(AircraftState aircraft, double fieldElevation) =>
        (aircraft.Phases?.CurrentPhase is FinalApproachPhase or LandingPhase or HelicopterLandingPhase or LowApproachPhase or BasePhase)
        && ((aircraft.Altitude - fieldElevation) <= CommittedAglFt);

    /// <summary>The instructor warning that a follower's visual separation from its lead has ended and radar separation applies.</summary>
    internal static string VisualSeparationTerminatedWarning(string callsign) =>
        $"{callsign} visual separation terminated — radar separation required";

    /// <summary>
    /// End a visual approach whose pilot no longer has any visual reference. Committed →
    /// go-around (spoken reason); otherwise level off on present heading and request vectors.
    /// Both paths void the clearance. <paramref name="lostField"/>/<paramref name="lostTraffic"/>
    /// select the transmission wording (both false = the backstop "don't have the field in
    /// sight" for an aircraft that never held the reference it needed).
    /// </summary>
    public static void EndVisualLostReference(PhaseContext ctx, bool lostField, bool lostTraffic, string? leadCallsign)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (aircraft.Phases is not { } phases || aircraft.IsOnGround || phases.CurrentPhase is GoAroundPhase)
        {
            return;
        }

        if (IsCommitted(aircraft, ctx.FieldElevation))
        {
            GoAroundUnlessKept(ctx, lostField, lostTraffic, leadCallsign);
            return;
        }

        aircraft.Approach.SuppressedVisualLoss = AutoGoAroundReasons.None;

        PilotSpeechText request = Pilot.PilotResponder.BuildUnableVisualRequestVectors(aircraft, lostField, lostTraffic, leadCallsign);
        Pilot.PilotResponder.RouteByTunedPosition(aircraft, Pilot.PilotReportRouting.From(ctx), request);
        // The transmission IS an approach request — register it so the proactive
        // "request approach assignment" nag (PilotProactive.TickArrivalApproachRequest)
        // doesn't re-ask seconds later, and so the standard unanswered-request follow-up
        // machinery covers a controller who never responds.
        string? voidedRunwayId = phases.AssignedRunway?.Designator;
        Pilot.PilotRequestTracker.RecordRequest(
            aircraft,
            Pilot.PilotPendingRequestKind.Approach,
            ctx.ScenarioElapsedSeconds,
            request,
            Pilot.PilotRequestContext.Runway(voidedRunwayId, null)
        );

        VoidVisualApproach(aircraft);
        phases.Clear(ctx);

        // Level off at the nearest 100 ft and hold present heading and speed — a plain
        // vectored IFR target awaiting a clearance. Heading mirrors the FPH idiom
        // (FlightCommandHandler); speed is pinned to the current IAS rather than released
        // to the auto schedule, which would accelerate a jet back toward 250 KIAS in the
        // terminal area the moment the approach state cleared.
        aircraft.Targets.TargetAltitude = Math.Round(aircraft.Altitude / 100.0) * 100.0;
        aircraft.Targets.TargetTrueHeading = aircraft.TrueHeading;
        aircraft.Targets.AssignedMagneticHeading = aircraft.MagneticHeading;
        aircraft.Targets.PreferredTurnDirection = null;
        aircraft.Targets.NavigationRoute.Clear();
        aircraft.Targets.TargetSpeed = Math.Round(aircraft.IndicatedAirspeed);
    }

    /// <summary>
    /// Void a visual approach clearance: the aircraft is back on a bare IFR clearance with no
    /// approach authorization (7110.65 §7-4-1), so the acquisition/maintain machinery keyed on
    /// the VIS clearance disarms and a fresh CVA is required to resume. The runway identity
    /// (phase-list AssignedRunway AND Procedure.DestinationRunway — the same fact, and the one
    /// strips/datablocks display) is deliberately kept: the controller usually re-clears the
    /// same runway. A landing clearance — issued or pre-armed — cannot outlive the approach
    /// clearance it rode on.
    /// </summary>
    public static void VoidVisualApproach(AircraftState aircraft)
    {
        if (aircraft.Phases is { } phases)
        {
            phases.ActiveApproach = null;
            phases.LandingClearance = null;
            phases.ClearedRunwayId = null;
        }

        aircraft.Approach.HasReportedFieldInSight = false;
        aircraft.Approach.HasReportedTrafficInSight = false;
        aircraft.Approach.SuppressedVisualLoss = AutoGoAroundReasons.None;
        AirborneFollowHelper.ClearFollowState(aircraft);
        aircraft.PendingObservations.RemoveAll(o => o is FieldAcquisitionObservation or TrafficAcquisitionObservation);
        aircraft.Pattern.PendingLandingClearance = null;
    }
}

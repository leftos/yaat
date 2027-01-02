using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Commands;

/// <summary>Installs airborne follow: refusals, sequencing geometry and following a lead on a pattern leg.</summary>
public static partial class CommandDispatcher
{
    private static CommandResult TryAirborneFollow(AircraftState aircraft, FollowCommand follow, DispatchContext ctx)
    {
        if (aircraft.IsOnGround)
        {
            return new CommandResult(false, "FOLLOW requires the aircraft to be airborne");
        }

        if (FollowGateRefusal(aircraft, follow, ctx) is { } gateRefusal)
        {
            return gateRefusal;
        }

        // Message mirrors the "Unable, no traffic specified" wording used by RTIS.
        string? target = ResolveFollowTarget(aircraft, follow);
        if (string.IsNullOrEmpty(target))
        {
            return new CommandResult(false, SayTrafficCallsign);
        }

        if (FollowTargetRefusal(aircraft, follow, target) is { } targetRefusal)
        {
            return targetRefusal;
        }

        AircraftState? leadAircraft = ctx.FindAircraft?.Invoke(target);
        CommandResult result = SuperLeadRefusal(leadAircraft, target) ?? RouteFollow(aircraft, leadAircraft, target, ctx);

        // Only an accepted FOLLOWF marks the traffic in sight: a refused one (a departing, ground, behind-in-sequence
        // or super lead) leaves the follower's traffic-in-sight state exactly as the command found it, pending RTIS
        // observation included.
        if (follow.Force && result.Success)
        {
            MarkForcedFollowInSight(aircraft, follow);
        }
        return result;
    }

    /// <summary>The refusal of a command that names no traffic, with none reported before.</summary>
    private const string SayTrafficCallsign = "Unable, say traffic callsign";

    /// <summary>True when a traffic callsign names <paramref name="aircraft"/> itself, ignoring case.</summary>
    internal static bool NamesItself(AircraftState aircraft, string? callsign) =>
        string.Equals(callsign, aircraft.Callsign, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// RTIS gate: a pilot cannot follow traffic they haven't visually acquired. Matches CVA FOLLOW behavior —
    /// controllers can force this with RTISF (or FOLLOWF), which folds the traffic-in-sight report into the
    /// clearance. A forced follow is checked by <see cref="ForcedFollowRefusal"/> instead.
    /// The refusal, or null when the command may proceed.
    /// </summary>
    private static CommandResult? FollowGateRefusal(AircraftState aircraft, FollowCommand follow, DispatchContext ctx) =>
        follow.Force ? ForcedFollowRefusal(ctx) : TrafficNotInSightRefusal(aircraft);

    /// <summary>The refusal of a command about traffic the pilot has not reported in sight; null once it is reported.</summary>
    private static CommandResult? TrafficNotInSightRefusal(AircraftState aircraft) =>
        aircraft.Approach.HasReportedTrafficInSight ? null : NotInSightRefusal();

    private static CommandResult NotInSightRefusal() => OperatorGuidanceRefusal("Traffic not in sight — issue RTIS first");

    /// <summary>
    /// The refusal of a command that names traffic the pilot has not reported, with other traffic reported: the report must be
    /// about this one. Null once it is reported, and for a report that names none.
    /// </summary>
    private static CommandResult? OtherTrafficReportedRefusal(AircraftState aircraft, string target) =>
        aircraft.Approach.HasReportedInSight(target)
            ? null
            : OperatorGuidanceRefusal(
                $"Traffic in sight was reported for {aircraft.Approach.LastReportedTrafficCallsign} — issue RTIS {target} first"
            );

    /// <summary>The refusal of a FOLLOW over the traffic it takes: the aircraft itself, or, unless forced, one not reported in sight.</summary>
    private static CommandResult? FollowTargetRefusal(AircraftState aircraft, FollowCommand follow, string target) =>
        NamesItself(aircraft, target) ? new CommandResult(false, "Aircraft cannot follow itself")
        : follow.Force ? null
        : OtherTrafficReportedRefusal(aircraft, target);

    /// <summary>
    /// Forced FOLLOW (FOLLOWF): the RPO folds the RTISF into the follow clearance so traffic-in-sight need not be
    /// reported first. RPO-only, like RTISF — a solo student must acquire the traffic with RTIS before following.
    /// The refusal, or null when the command may proceed.
    /// </summary>
    private static CommandResult? ForcedFollowRefusal(DispatchContext ctx) =>
        ctx.RefusesRpoOnly ? OperatorGuidanceRefusal("FOLLOWF is RPO-only; use RTIS/RTISF in solo training") : null;

    /// <summary>
    /// The traffic a FOLLOW names: its explicit callsign always wins; a bare FOLLOWF then folds in the still-pending RTIS
    /// look-for-traffic (<see cref="PendingTrafficCallsign"/>); a bare FOLLOW defaults to the most recently reported
    /// traffic. Null or empty when none is available.
    /// </summary>
    private static string? ResolveFollowTarget(AircraftState aircraft, FollowCommand follow) =>
        follow.TargetCallsign ?? (follow.Force ? PendingTrafficCallsign(aircraft) : null) ?? aircraft.Approach.LastReportedTrafficCallsign;

    /// <summary>
    /// The traffic of the still-pending RTIS look-for-traffic observation, upper-cased: that traffic lives only in
    /// PendingObservations, since LastReportedTrafficCallsign isn't set until acquisition succeeds. Null when none is pending.
    /// </summary>
    private static string? PendingTrafficCallsign(AircraftState aircraft) =>
        aircraft.PendingObservations.OfType<TrafficAcquisitionObservation>().FirstOrDefault()?.TargetCallsign.ToUpperInvariant();

    /// <summary>
    /// Records the accepted FOLLOWF: the traffic is in sight and is the last reported traffic. A pending RTIS
    /// observation for it is consumed — FOLLOWF supersedes that look-for-traffic.
    /// </summary>
    private static void MarkForcedFollowInSight(AircraftState aircraft, FollowCommand follow)
    {
        if (!string.IsNullOrWhiteSpace(follow.TargetCallsign))
        {
            aircraft.Approach.ReportTrafficInSight(follow.TargetCallsign);
            return;
        }

        string? pending = PendingTrafficCallsign(aircraft);
        aircraft.Approach.ReportTrafficInSight(pending);
        if (pending is not null)
        {
            aircraft.PendingObservations.RemoveAll(o => o is TrafficAcquisitionObservation);
        }
    }

    /// <summary>
    /// Visual separation — and therefore FOLLOW — is not authorized behind a super (7110.65 §7-2-1;
    /// AIM §5-5-11.b.5). The refusal when the lead resolves to a super, otherwise null.
    /// </summary>
    private static CommandResult? SuperLeadRefusal(AircraftState? lead, string target)
    {
        bool isSuper =
            (lead is not null)
            && (
                WakeTurbulenceData.WakeClassForType(lead.AircraftType, AircraftCategorization.Categorize(lead.AircraftType))
                == WakeTurbulenceData.WakeClass.Super
            );
        return isSuper ? new CommandResult(false, $"Unable, visual separation not authorized behind super {target}") : null;
    }

    /// <summary>
    /// Route an accepted FOLLOW by where the follower is and what the lead is doing: the refusals and the routes that answer
    /// without an install (<see cref="FollowRefusalOrRoute"/>), then the same-runway retarget on a pattern leg, and otherwise
    /// the install (<see cref="InstallFollow"/>).
    /// </summary>
    private static CommandResult RouteFollow(AircraftState aircraft, AircraftState? leadAircraft, string target, DispatchContext ctx)
    {
        Phase? current = aircraft.Phases?.CurrentPhase;
        if (FollowRefusalOrRoute(aircraft, current, leadAircraft, target, ctx) is { } routed)
        {
            return routed;
        }

        // A follower on a pattern leg to the SAME runway the lead is using that passes every refusal
        // keeps its phases and only takes the new target — AirborneFollowHelper handles spacing on
        // every pattern leg. Rebuilding through VfrFollowPhase here would route the follower back through
        // PatternEntry for the same runway it's already flying — wasteful and confusing.
        //
        // When the lead is landing a DIFFERENT runway, in-trail sequencing against the
        // follower's own pattern is meaningless — fall through to the VfrFollowPhase install
        // below, whose auto-join (TryJoinLeadPattern / TryJoinLeadFinal) re-sequences the
        // follower onto the lead's runway with proper in-trail spacing and intercept gates.
        // A climb that counts as the upwind (a re-entering go-around, a closed-traffic climb) is kept the same way.
        if (IsSequencedLeg(aircraft, current) && !IsLeadOnDifferentRunway(aircraft, leadAircraft))
        {
            return RetargetFollowOnPatternLeg(aircraft, current, target);
        }

        return InstallFollow(aircraft, leadAircraft, current, target, ctx);
    }

    /// <summary>
    /// The FOLLOW refusals and the routes that answer without an install, in order: the departing-lead refusal
    /// (<see cref="DepartingLeadRefusal"/>), the IFR follower's own missed-approach refusal
    /// (<see cref="MissedApproachFollowerRefusal"/>, whoever the lead is), the going-around refusal
    /// (<see cref="LeadGoingAroundRefusal"/>), the runwayless-lead guards on a pattern leg or climb
    /// (<see cref="TryRouteRunwaylessLead"/>), the routing of a follower with no pattern leg (<see cref="RouteOffPatternFollow"/>),
    /// the cross-runway refusals (<see cref="CrossRunwayRefusal"/>), the sequence refusal (<see cref="FollowSequenceRefusal"/>)
    /// and the kept approach (<see cref="KeepApproachFollow"/>). Null when none answers.
    /// </summary>
    private static CommandResult? FollowRefusalOrRoute(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) =>
        DepartingLeadRefusal(lead, target)
        ?? MissedApproachFollowerRefusal(aircraft, current)
        ?? LeadGoingAroundRefusal(aircraft, current, lead, target)
        ?? TryRouteRunwaylessLead(aircraft, lead, target, ctx)
        ?? RouteOffPatternFollow(aircraft, current, lead, target, ctx)
        ?? CrossRunwayRefusal(aircraft, current, lead, target, ctx)
        ?? FollowSequenceRefusal(aircraft, lead, current, target)
        ?? KeepApproachFollow(aircraft, current, lead, target);

    /// <summary>
    /// The cross-runway refusals for a lead landing another runway: from an instrument approach
    /// (<see cref="ApproachCrossRunwayRefusal"/>) and from base or final (<see cref="CrossRunwayFromLegRefusal"/>). Null when
    /// neither applies.
    /// </summary>
    private static CommandResult? CrossRunwayRefusal(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) => ApproachCrossRunwayRefusal(aircraft, current, lead, target, ctx) ?? CrossRunwayFromLegRefusal(aircraft, current, lead, target);

    /// <summary>
    /// Keep the approach: a follower on an instrument approach before final (<see cref="IsOnInstrumentApproach"/>) told to
    /// follow a lead that passed every refusal and lands its runway, or has no runway (inside the cone), stays on the approach
    /// it was cleared for (<see cref="IsKeptApproachLead"/>). An IFR follow is pilot-applied visual separation and never leaves
    /// that approach, and it is not a visual approach (7110.65 §7-2-1.a.2, §7-4-3; AIM §5-5-12.a.1). Only the lead is
    /// recorded: the phase list, the landing clearance, the turn and speed overrides, the altitude and speed targets and the
    /// traffic-in-sight report all stay as they are. Null for any other follower or lead (a lead landing another runway
    /// re-sequences through <see cref="InstallFollow"/>).
    /// </summary>
    private static CommandResult? KeepApproachFollow(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (!IsKeptApproachLead(aircraft, current, lead))
        {
            return null;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// True when a follower on an instrument approach before final (<see cref="IsOnInstrumentApproach"/>) keeps that approach
    /// to follow <paramref name="lead"/>: the lead lands its runway or has none (<see cref="IsSameRunwayOrRunwaylessLead"/>).
    /// </summary>
    private static bool IsKeptApproachLead(AircraftState aircraft, Phase? current, AircraftState? lead) =>
        IsOnInstrumentApproach(current) && (lead is not null) && IsSameRunwayOrRunwaylessLead(aircraft, lead);

    /// <summary>
    /// True when <paramref name="lead"/> has no assigned runway, or lands <paramref name="aircraft"/>'s assigned runway
    /// (<see cref="IsSameRunwayLead"/>). False when the follower has no runway to compare a runway-bearing lead with.
    /// </summary>
    private static bool IsSameRunwayOrRunwaylessLead(AircraftState aircraft, AircraftState lead) =>
        (lead.Phases?.AssignedRunway is null) || ((aircraft.Phases?.AssignedRunway is { } runway) && IsSameRunwayLead(lead, runway));

    /// <summary>
    /// The cross-runway refusal for a follower on an instrument approach told to follow a lead landing a different
    /// runway at the same airport: FOLLOW sequences arrivals onto one runway (7110.65 §7-4-3.c.2), and in-trail has no
    /// meaning on the parallel. An IFR follower — filed as such (<see cref="AircraftFlightPlan.HasFlightPlan"/> and not
    /// VFR), so its approach is not a practice one — is refused wherever it is, the controller vectoring the
    /// re-sequence. A VFR follower (or one with no flight plan) is refused only inside the final approach fix
    /// (<see cref="FinalApproachFix.IsInside"/>); outside it the follow falls through and re-sequences the follower onto
    /// the lead's runway as before. Null when the follower is not on an approach, either aircraft has no assigned
    /// runway, the runways match, or a non-IFR follower is outside the FAF.
    /// </summary>
    private static CommandResult? ApproachCrossRunwayRefusal(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    )
    {
        if (
            !IsOnInstrumentApproach(current)
            || (aircraft.Phases?.AssignedRunway is not { } followerRunway)
            || (lead?.Phases?.AssignedRunway is not { } leadRunway)
            || AirborneFollowHelper.IsSameRunway(followerRunway, leadRunway)
        )
        {
            return null;
        }

        if (AirborneFollowHelper.IsIfrFollower(aircraft) || FinalApproachFix.IsInside(aircraft, followerRunway, ctx.GroundLayout))
        {
            return new CommandResult(
                false,
                $"Unable, on approach for runway {followerRunway.Designator}, {target} is landing runway {leadRunway.Designator}, request vectors"
            );
        }

        return null;
    }

    /// <summary>
    /// A cross-runway re-sequence needs room to maneuver. From base or final the follower is already low and close in, and
    /// swinging it onto a (typically closely spaced) parallel from there flies a low crossing of the original runway's final
    /// approach course: AIM §4-3-3 FIG 4-3-3 note 7 (do not continue on a track that penetrates the parallel runway's final)
    /// and §4-3-5 (no unexpected pattern maneuvers). The refusal from base or final; the controller re-sequences explicitly
    /// (ERB/ELB), vectors, or sends it around. Null otherwise: re-sequencing from upwind, crosswind, downwind or an entry is
    /// fine.
    /// </summary>
    private static CommandResult? CrossRunwayFromLegRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target) =>
        ((current is BasePhase or FinalApproachPhase) && IsLeadOnDifferentRunway(aircraft, lead))
            ? FollowFromLegRefusal(current is BasePhase, aircraft.Phases!.AssignedRunway!, target)
            : null;

    /// <summary>
    /// The departing-lead refusal, the first check on an airborne FOLLOW, from any follower: a lead departing (see
    /// <see cref="IsDepartingLead"/>) any runway or airport is not in the landing sequence (7110.65 §3-8-1 sequences arrivals
    /// behind arrivals). Null when the lead is not departing.
    /// </summary>
    private static CommandResult? DepartingLeadRefusal(AircraftState? lead, string target) =>
        ((lead is not null) && IsDepartingLead(lead)) ? new CommandResult(false, $"Unable, {target} is departing, request vectors") : null;

    /// <summary>
    /// The sequence refusal for an airborne FOLLOW, run after the departing-lead, runwayless-lead and cross-runway guards and
    /// before the same-runway retarget or the install (so a refusal leaves the phase list, its clearance and the follow
    /// untouched): a lead landing the follower's runway that is behind it in sequence (<see cref="IsLeadBehindInSequence"/>),
    /// from upwind, crosswind, downwind, base, final, an instrument approach or a climb that counts as the upwind
    /// (<see cref="ClimbPosition"/>). Following it would take a 360 or other major maneuver (AIM §4-3-5), and the pilot says it
    /// cannot accept the follow (AIM §5-5-12.a.2). A follower on a pattern entry (a crossing-runway transition's climb and upwind
    /// included) is not refused. Null when that does not apply.
    /// </summary>
    private static CommandResult? FollowSequenceRefusal(AircraftState aircraft, AircraftState? lead, Phase? current, string target)
    {
        string? position = SequenceRefusalPosition(aircraft, current);
        if ((lead is null) || (position is null) || (aircraft.Phases?.AssignedRunway is not { } runway))
        {
            return null;
        }

        if (!IsSameRunwayLead(lead, runway) || !IsLeadBehindInSequence(aircraft, lead, current))
        {
            return null;
        }

        return NotAheadOnLegRefusal(position, runway, target);
    }

    /// <summary>The refusal of a lead that is not ahead of a follower at <paramref name="position"/> for <paramref name="runway"/>.</summary>
    private static CommandResult NotAheadOnLegRefusal(string position, RunwayInfo runway, string target) =>
        new(false, $"Unable, on {position} for runway {runway.Designator}, {target} is not ahead of us, request vectors");

    /// <summary>
    /// True when <paramref name="current"/> is a climb FOLLOW keeps in place, setting only the lead: a go-around that re-enters
    /// the pattern, or an airborne closed-traffic takeoff climb off its pattern runway or a close parallel of it at the same
    /// airport (<see cref="AirborneFollowHelper.IsClosedTrafficClimb"/>), each counting as the circuit's upwind
    /// (AIM §4-3-2.c.2); or an airborne closed-traffic climb off a runway crossing its pattern runway at the same airport
    /// (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>), which counts as a pattern entry.
    /// </summary>
    private static bool IsClimbLeg(AircraftState aircraft, Phase? current) =>
        (current is GoAroundPhase { ReenterPattern: true })
        || (
            (current is TakeoffPhase)
            && (AirborneFollowHelper.IsClosedTrafficClimb(aircraft) || AirborneFollowHelper.IsCrossingTransitionClimb(aircraft))
        );

    /// <summary>
    /// True when the follower flies a leg of the landing sequence FOLLOW keeps in place: a pattern leg
    /// (<see cref="IsPatternLeg"/>) or a climb that counts as the upwind (<see cref="IsClimbLeg"/>).
    /// </summary>
    private static bool IsSequencedLeg(AircraftState aircraft, Phase? current) => IsPatternLeg(current) || IsClimbLeg(aircraft, current);

    /// <summary>
    /// The follower's position as a refusal from a climb names it (<see cref="IsClimbLeg"/>, <see cref="ClimbPositionName"/>).
    /// Null for any other phase.
    /// </summary>
    private static string? ClimbPosition(AircraftState aircraft, Phase? current)
    {
        if (!IsClimbLeg(aircraft, current))
        {
            return null;
        }

        return ClimbPositionName(aircraft, current);
    }

    /// <summary>The position an entrant's refusal names: a pattern entry, crossing or teardrop, or a crossing-runway transition.</summary>
    private const string PatternEntryPosition = "pattern entry";

    /// <summary>
    /// The name of a climb FOLLOW keeps (<see cref="IsClimbLeg"/>): "the go-around"; <see cref="PatternEntryPosition"/> for a
    /// crossing-runway transition (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>); else "upwind".
    /// </summary>
    private static string ClimbPositionName(AircraftState aircraft, Phase? climb)
    {
        if (climb is GoAroundPhase)
        {
            return "the go-around";
        }

        return AirborneFollowHelper.IsCrossingTransitionClimb(aircraft) ? PatternEntryPosition : "upwind";
    }

    /// <summary>True when <paramref name="lead"/> lands <paramref name="runway"/> (<see cref="AirborneFollowHelper.IsSameRunway"/>).</summary>
    private static bool IsSameRunwayLead(AircraftState lead, RunwayInfo runway) =>
        (lead.Phases?.AssignedRunway is { } leadRunway) && AirborneFollowHelper.IsSameRunway(runway, leadRunway);

    /// <summary>
    /// True when a lead landing <paramref name="follower"/>'s runway is behind it in the landing sequence, by the lead's leg
    /// (<see cref="AirborneFollowHelper.PatternLegIndex"/>):
    /// <list type="bullet">
    /// <item>no leg in the sequence (a missed approach, a hold): not ahead;</item>
    /// <item>a pattern entry: from an instrument approach, by remaining path to the threshold, the entrant's measured through
    /// its entry route (the running follow's test, <see cref="AirborneFollowHelper.IsLeadPatternFlowBehind"/>), since a
    /// follower 8–10 nm out can fall in behind an entrant close to its join; from base or final, a straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>) by the same path test, since it joins the same final
    /// (AIM §4-3-3 NOTE 1), and any other entrant behind (getting behind a 45° entrant from there would take a 360,
    /// AIM §4-3-5); from a downwind, behind once the follower is past the point where the entrant joins that downwind by more
    /// than the tolerance (<see cref="AirborneFollowHelper.IsFollowerPastEntrantJoin"/>), else accepted; and accepted from
    /// upwind or crosswind, since the entrant may join the downwind ahead and falling in behind it is the follow's job;</item>
    /// <item>any other leg: the same test the running follow uses (<see cref="AirborneFollowHelper.IsLeadPatternFlowBehind"/>),
    /// by remaining path to the threshold from base, final or an approach, by leg order from the outbound legs, and by
    /// position on a shared leg.</item>
    /// </list>
    /// A follower in a climb that counts as the upwind (<see cref="IsClimbLeg"/>) is ordered as the upwind
    /// (<see cref="IsLeadBehindUpwindFollower"/>).
    /// </summary>
    private static bool IsLeadBehindInSequence(AircraftState follower, AircraftState lead, Phase? current)
    {
        if (IsClimbLeg(follower, current))
        {
            return IsLeadBehindUpwindFollower(follower, lead);
        }

        return AirborneFollowHelper.PatternLegIndex(lead) switch
        {
            null => true,
            AirborneFollowHelper.EntryLegIndex => IsEntryLeadBehind(follower, lead, current),
            _ => AirborneFollowHelper.IsLeadPatternFlowBehind(follower, lead),
        };
    }

    /// <summary>
    /// <see cref="IsLeadBehindInSequence"/> for a lead on a pattern entry: by path where <see cref="IsEntryLeadMeasuredByPath"/>
    /// says so; from a downwind, behind only once the follower is past the point where the entrant joins that downwind
    /// (<see cref="AirborneFollowHelper.IsFollowerPastEntrantJoin"/>); accepted from upwind or crosswind; refused otherwise.
    /// </summary>
    private static bool IsEntryLeadBehind(AircraftState follower, AircraftState lead, Phase? current)
    {
        if (IsEntryLeadMeasuredByPath(lead, current))
        {
            return AirborneFollowHelper.IsLeadPatternFlowBehind(follower, lead);
        }

        return (current is DownwindPhase)
            ? AirborneFollowHelper.IsFollowerPastEntrantJoin(follower, lead)
            : (current is not (UpwindPhase or CrosswindPhase));
    }

    /// <summary>
    /// True when a lead on a pattern entry is ordered by remaining path to the threshold rather than refused by leg: from an
    /// instrument approach, and from base or final when the lead is a straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>), which joins the final the follower lands on (AIM §4-3-3 NOTE 1).
    /// The running follow orders the same pair the same way (<c>AirborneFollowHelper.IsLeadAheadAcrossLegs</c>).
    /// </summary>
    private static bool IsEntryLeadMeasuredByPath(AircraftState lead, Phase? current) =>
        IsOnInstrumentApproach(current) || ((current is BasePhase or FinalApproachPhase) && AirborneFollowHelper.IsStraightInEntry(lead));

    /// <summary>
    /// True when a lead landing the follower's runway is behind a follower counted as on the upwind (leg 1), as the running
    /// follow orders them (<see cref="AirborneFollowHelper.IsLeadPatternFlowBehindOnUpwind"/>): a lead with no leg in the
    /// sequence is behind; a lead on a pattern entry is accepted, as from the outbound legs (AIM FIG 4-3-3), and stays
    /// flow-behind until it joins; a lead on a later leg is ahead; and on the shared upwind the order is by position.
    /// </summary>
    private static bool IsLeadBehindUpwindFollower(AircraftState follower, AircraftState lead) =>
        AirborneFollowHelper.PatternLegIndex(lead) switch
        {
            null => true,
            AirborneFollowHelper.EntryLegIndex => false,
            _ => AirborneFollowHelper.IsLeadPatternFlowBehindOnUpwind(follower, lead),
        };

    /// <summary>
    /// The follower's position as its sequence refusal names it: the pattern leg (lower-case) for upwind, crosswind,
    /// downwind, base and final, "approach" on an instrument approach, and a climb FOLLOW keeps as <see cref="ClimbPosition"/>
    /// names it. Null on any other phase, a pattern entry included — and so for a crossing-runway transition's climb or upwind
    /// (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>), which is one.
    /// </summary>
    private static string? SequenceRefusalPosition(AircraftState aircraft, Phase? phase) =>
        AirborneFollowHelper.IsCrossingTransitionClimb(aircraft)
            ? null
            : phase switch
            {
                UpwindPhase => "upwind",
                CrosswindPhase => "crosswind",
                DownwindPhase => "downwind",
                BasePhase => "base",
                FinalApproachPhase => "final",
                _ when IsOnInstrumentApproach(phase) => "approach",
                _ => ClimbPosition(aircraft, phase),
            };

    /// <summary>
    /// The follower's position as the runwayless-lead lead-ahead cone refusal names it: the pattern leg (lower-case) for
    /// upwind, crosswind, downwind and base, <see cref="PatternEntryPosition"/> for a pattern-entry phase (entry, crossing,
    /// teardrop) and for a crossing-runway transition's upwind (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>).
    /// Null on any other phase. Unlike <see cref="SequenceRefusalPosition"/>, a pattern entry names a position here: that
    /// refusal is for a same-runway lead and accepts an entry follower, while the cone is for a lead with no runway to
    /// sequence against, from which a follower on its own entry can still be told to look for traffic ahead.
    /// </summary>
    private static string? ConeRefusalPosition(AircraftState aircraft, Phase? phase) =>
        phase switch
        {
            PatternEntryPhase or MidfieldCrossingPhase or TeardropReentryPhase => PatternEntryPosition,
            UpwindPhase when AirborneFollowHelper.IsCrossingTransitionClimb(aircraft) => PatternEntryPosition,
            UpwindPhase => "upwind",
            CrosswindPhase => "crosswind",
            DownwindPhase => "downwind",
            BasePhase => "base",
            _ => null,
        };

    /// <summary>
    /// True when <paramref name="lead"/> counts as ahead of a follower on a pattern leg (<see cref="ConeRefusalPosition"/>):
    /// within ±60° of the follower's own track (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>), or — from upwind
    /// or crosswind, whose next turn is onto the downwind — inside the downwind box
    /// (<see cref="IsLeadInDownwindBox"/>), a lead the follower falls in behind by flying its own circuit, with no
    /// unexpected maneuver (AIM §4-3-5). Every other pattern leg keeps the track test alone.
    /// </summary>
    private static bool IsLeadAheadOnPatternLeg(AircraftState aircraft, AircraftState lead, Phase? current, RunwayInfo runway) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || (
            (current is UpwindPhase or CrosswindPhase)
            && (PhaseWaypoints(aircraft, current) is { } waypoints)
            && IsLeadInDownwindBox(lead, waypoints, runway)
        );

    /// <summary>
    /// The circuit waypoints the downwind box of <paramref name="aircraft"/> on <paramref name="phase"/> is measured on: a
    /// crossing-runway transition's queued crossing (<see cref="AirborneFollowHelper.CrossingTransitionWaypoints"/>, the
    /// pattern runway's circuit), else those the phase carries; null when it carries none.
    /// </summary>
    private static PatternWaypoints? PhaseWaypoints(AircraftState aircraft, Phase? phase) =>
        AirborneFollowHelper.CrossingTransitionWaypoints(aircraft.Phases)
        ?? phase switch
        {
            UpwindPhase upwind => upwind.Waypoints,
            CrosswindPhase crosswind => crosswind.Waypoints,
            _ => null,
        };

    /// <summary>How far past the base turn a lead still on the downwind line counts as ahead — a judgement figure
    /// (AIM §4-3-3 / §4-3-5), not a published value.</summary>
    private const double DownwindBoxExtensionNm = 3.0;

    /// <summary>Fraction of the downwind offset below which a lead is inside the follower's circuit rather than on the
    /// downwind line — a judgement figure (AIM §4-3-3 / §4-3-5), not a published value.</summary>
    private const double DownwindBoxInnerFraction = 0.5;

    /// <summary>How far outside the downwind line a lead still counts as on it — a judgement figure (AIM §4-3-3 / §4-3-5),
    /// not a published value.</summary>
    private const double DownwindBoxOuterMarginNm = 1.5;

    /// <summary>
    /// True when <paramref name="lead"/> is inside the follower's downwind box, measured from the follower's circuit
    /// waypoints: between <see cref="DownwindBoxInnerFraction"/> of the downwind offset and that offset plus
    /// <see cref="DownwindBoxOuterMarginNm"/> from the extended runway centerline on the circuit side (a lead nearer the
    /// centerline is traffic between the follower and the runway, not on the downwind line), no further back than the
    /// downwind turn point (the crosswind turn point moved out to the downwind line, where the follower's first turn puts
    /// it) and no further along than the base turn plus <see cref="DownwindBoxExtensionNm"/>, tracking within ±90° of the
    /// downwind heading so it is flying the circuit rather than against it. A lead there is one the follower joins behind
    /// by flying its own circuit, with no unexpected maneuver (AIM §4-3-5).
    /// </summary>
    private static bool IsLeadInDownwindBox(AircraftState lead, PatternWaypoints waypoints, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        var downwindTurn = new LatLon(waypoints.DownwindStartLat, waypoints.DownwindStartLon);
        double s = GeoMath.AlongTrackDistanceNm(lead.Position, downwindTurn, waypoints.DownwindHeading);
        double baseTurnS = GeoMath.AlongTrackDistanceNm(
            new LatLon(waypoints.BaseTurnLat, waypoints.BaseTurnLon),
            downwindTurn,
            waypoints.DownwindHeading
        );
        double d = GeoMath.SignedCrossTrackDistanceNm(lead.Position, threshold, runway.TrueHeading);
        if (waypoints.Direction == PatternDirection.Left)
        {
            d = -d;
        }

        return (s >= 0.0)
            && (s <= baseTurnS + DownwindBoxExtensionNm)
            && (d >= (waypoints.PatternSizeNm * DownwindBoxInnerFraction))
            && (d <= (waypoints.PatternSizeNm + DownwindBoxOuterMarginNm))
            && (waypoints.DownwindHeading.AbsAngleTo(lead.TrueTrack) <= 90.0);
    }

    /// <summary>
    /// True when <paramref name="phase"/> flies an instrument approach before its final: a course intercept, an approach's
    /// fixes, a procedure turn or the approach's hold-in-lieu of one (<see cref="AirborneFollowHelper.IsOnApproachBeforeFinal"/>).
    /// </summary>
    private static bool IsOnInstrumentApproach(Phase? phase) => AirborneFollowHelper.IsOnApproachBeforeFinal(phase);

    /// <summary>
    /// True when <paramref name="lead"/> is departing: airborne with a runway, in <see cref="TakeoffPhase"/>,
    /// <see cref="InitialClimbPhase"/> or <see cref="DepartureProcedurePhase"/>, and not climbing out in closed traffic at its
    /// own airport: off its pattern runway or a close parallel of it (<see cref="AirborneFollowHelper.IsClosedTrafficClimb"/>,
    /// which counts as the circuit's upwind), or off a runway crossing it (<see cref="AirborneFollowHelper.IsCrossingTransitionClimb"/>,
    /// a pattern entry). A closed-traffic climb toward a pattern runway at another airport is departing.
    /// </summary>
    private static bool IsDepartingLead(AircraftState lead) =>
        !lead.IsOnGround
        && (lead.Phases?.AssignedRunway is not null)
        && (lead.Phases.CurrentPhase is TakeoffPhase or InitialClimbPhase or DepartureProcedurePhase)
        && !AirborneFollowHelper.IsClosedTrafficClimb(lead)
        && !AirborneFollowHelper.IsCrossingTransitionClimb(lead);

    /// <summary>
    /// Same-runway FOLLOW on a pattern leg: set the target in place and clear any prior EXT (extended leg) on
    /// Upwind/Crosswind/Downwind — FOLLOW supersedes the controller's hold-and-call-the-next-leg instruction
    /// since the pilot now has explicit traffic to sequence behind. A climb that counts as the upwind is retargeted the same
    /// way, and its pending pursuit of an earlier runwayless lead is disarmed.
    /// </summary>
    private static CommandResult RetargetFollowOnPatternLeg(AircraftState aircraft, Phase? current, string target)
    {
        // The lead now flies a runway, so the climb it is set on sequences in-trail rather than pursuing it after the
        // hand-over: disarm any pursuit left pending for the earlier runwayless lead.
        DisarmPendingPursuit(current);
        switch (current)
        {
            case UpwindPhase uw when uw.IsExtended:
                uw.IsExtended = false;
                break;
            case CrosswindPhase cw when cw.IsExtended:
                cw.IsExtended = false;
                break;
            case DownwindPhase dw when dw.IsExtended:
                dw.IsExtended = false;
                break;
        }
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>Disarm the pursuit a climb holds off for a lead with no runway (<see cref="IPendingPursuitClimb"/>).</summary>
    private static void DisarmPendingPursuit(Phase? climb)
    {
        if (climb is IPendingPursuitClimb pending)
        {
            pending.PursuesRunwaylessLeadAfterClimb = false;
        }
    }

    /// <summary>
    /// Install the follow for a follower not retargeted in place: the pattern entry behind a lead established toward a
    /// runway (<see cref="TryFollowIntoLeadPattern"/>), otherwise free pursuit — retargeting a
    /// <see cref="VfrFollowPhase"/> already flying, or installing a fresh one.
    /// </summary>
    private static CommandResult InstallFollow(
        AircraftState aircraft,
        AircraftState? leadAircraft,
        Phase? current,
        string target,
        DispatchContext ctx
    )
    {
        // The departure leg a pursuit installed here owes, read before the teardown discards the climb it is read from: a
        // follower on its upwind, or climbing out of the pattern with no circuit to read (a go-around flown as the published
        // missed), holds it before it steers at this lead.
        FollowClimbOutGate? climbOutGate = VfrFollowPhase.ClimbOutGateFor(aircraft, ctx.GroundLayout);

        if (TearDownUnkeptChainForFollow(aircraft, current, leadAircraft))
        {
            current = null;
        }

        if (
            (leadAircraft is { IsOnGround: false } establishedLead)
            && IsEstablishedTowardRunway(establishedLead)
            && (TryFollowIntoLeadPattern(aircraft, establishedLead, target, ctx) is { } joined)
        )
        {
            return joined;
        }

        // If the follower is already in VfrFollowPhase, retarget in place. Reached only for
        // free-flight leads — a lead established toward a runway re-sequences via the
        // pattern install above. A pursuit whose circuit compares leads (one that left its
        // circuit from base, or one turning out) has been answered earlier by PursuitNewLeadRoute.
        // A pursuit with a circuit cannot follow a lead landing another runway, exactly as
        // PursuitNewLeadRoute refuses one: the per-tick check would end it on the next tick.
        if (current is VfrFollowPhase vfp)
        {
            if (PursuitCrossRunwayRetargetRefusal(aircraft, leadAircraft, target) is { } refused)
            {
                return refused;
            }

            vfp.UpdateTarget(target);
            aircraft.Approach.FollowingCallsign = target;
            return Ok($"Follow {target}");
        }

        InstallVfrFollowPhase(aircraft, target, patternReturn: null, climbOutGate);
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The refusal for retargeting a running pursuit that keeps a circuit onto a lead landing another runway
    /// (<see cref="AirborneFollowHelper.FollowerOwnRunway"/> against the lead's assigned runway): the per-tick check would end
    /// the follow on its next tick. Null when the pursuit has no runway of its own or the lead lands the same one, where the
    /// retarget stands.
    /// </summary>
    private static CommandResult? PursuitCrossRunwayRetargetRefusal(AircraftState aircraft, AircraftState? lead, string target)
    {
        if (
            (AirborneFollowHelper.FollowerOwnRunway(aircraft) is not { } ownRunway)
            || (lead?.Phases?.AssignedRunway is not { } leadRunway)
            || AirborneFollowHelper.IsSameRunway(ownRunway, leadRunway)
        )
        {
            return null;
        }

        return new CommandResult(false, LandingOtherRunwayRefusal(target, leadRunway));
    }

    /// <summary>The pilot's refusal to follow a lead landing another runway (<see cref="PursuitNewLeadRoute"/>).</summary>
    private static string LandingOtherRunwayRefusal(string target, RunwayInfo leadRunway) =>
        $"Unable, {target} is landing runway {leadRunway.Designator}, request vectors";

    /// <summary>
    /// Tear down the chain of a follower whose phase FOLLOW does not keep, before the install builds a new one; true when it
    /// was torn down. An approach that is not kept, or a VFR follower's own published missed approach, goes as a phase-clearing
    /// command would take it (<see cref="ClearApproachForFollow"/>): the landing clearance goes with it when the lead lands
    /// another runway, and is never carried off a missed approach. A go-around or takeoff climb that reaches the install (a
    /// lead landing another runway, a missed-approach lead flying no circuit, a closed-traffic climb toward another airport's runway) is cleared
    /// whole (<see cref="ClearPhaseChain"/>), with a warning that FOLLOW cancelled it.
    /// </summary>
    private static bool TearDownUnkeptChainForFollow(AircraftState aircraft, Phase? current, AircraftState? lead)
    {
        if (IsOnInstrumentApproach(current) || AirborneFollowHelper.IsOnMissedApproach(current))
        {
            ClearApproachForFollow(aircraft, current, lead);
            return true;
        }

        if (current is GoAroundPhase or TakeoffPhase)
        {
            ClearPhaseChain(aircraft, "FOLLOW");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Tear down an approach FOLLOW does not keep (<see cref="KeepApproachFollow"/>), or a VFR follower's own missed approach.
    /// The missed approach carries no landing clearance onward (the go-around used it up) and its warning names none. A VFR
    /// follower re-sequenced onto a lead landing another runway loses its landing clearance (7110.65 §3-10-5.a/c) and the
    /// warning names it (<see cref="ClearPhaseChainDroppingClearance"/>); a clearance with no cleared runway id counts as one
    /// for the assigned runway. Otherwise the clearance is kept (<see cref="ClearPhaseChainKeepingClearance"/>).
    /// </summary>
    private static void ClearApproachForFollow(AircraftState aircraft, Phase? current, AircraftState? lead)
    {
        if (AirborneFollowHelper.IsOnMissedApproach(current))
        {
            string clearedSummary = ReplacePhaseChain(aircraft, new PhaseList());
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} {clearedSummary} cancelled by FOLLOW");
            return;
        }

        if (IsLeadOnDifferentRunway(aircraft, lead) && (HeldLandingClearanceRunway(aircraft) is { } oldRunway))
        {
            ClearPhaseChainDroppingClearance(aircraft, oldRunway);
            return;
        }

        ClearPhaseChainKeepingClearance(aircraft, "FOLLOW");
    }

    /// <summary>
    /// The runway a held landing clearance is for: the cleared runway id, else the assigned runway. Null with no landing
    /// clearance, or when neither names a runway.
    /// </summary>
    private static string? HeldLandingClearanceRunway(AircraftState aircraft) =>
        aircraft.Phases is { LandingClearance: not null } phases ? (phases.ClearedRunwayId ?? phases.AssignedRunway?.Designator) : null;

    /// <summary>
    /// Pattern-aware install (issue #352): when the lead is established toward a known
    /// runway (entry, pattern leg, final, landing), FOLLOW is a runway-sequencing
    /// instruction — the correct maneuver is to fly that runway's pattern behind the
    /// lead (continue the downwind, extend, turn base behind), which free pursuit cannot
    /// express: ComputeFreePursuitHeading immediately parallels the lead's track, and
    /// from a downwind-shaped geometry that is an about-face onto a parallel offset
    /// track. Build the pattern entry to the lead's runway instead — on the runway's
    /// established circuit side (ChooseFollowJoinDirection), with the published
    /// midfield-crossing entry when the follower is on the wrong side — and let the
    /// Downwind/AirborneFollowHelper sequencing holds do the spacing. Free pursuit
    /// remains for genuinely free-flight leads (no runway to sequence onto).
    /// For a lead landing a DIFFERENT runway this models an implied runway change:
    /// 7110.65 §3-8-1's codified phraseology for traffic on another runway is a
    /// traffic advisory ("TRAFFIC ... LANDING RUNWAY (number)"), not FOLLOW — the
    /// re-sequence is a deliberate trainer affordance (the controller's intent is the
    /// lead's runway), kept per maintainer decision.
    /// Null when the follower should pursue instead: it can join the lead's final directly, or the entry could
    /// not be built.
    /// </summary>
    private static CommandResult? TryFollowIntoLeadPattern(AircraftState aircraft, AircraftState establishedLead, string target, DispatchContext ctx)
    {
        RunwayInfo leadRunway = establishedLead.Phases!.AssignedRunway!;

        // Exception: the lead is on final and the follower is already positioned to join
        // that final directly — inbound at a workable angle, near the approach course,
        // with no parallel runway's final in between. There the in-trail join
        // (VfrFollowPhase → TryJoinLeadFinal) is the right shape; a full downwind
        // circuit would loop an aircraft that is effectively number two on the approach.
        bool leadOnFinal = establishedLead.Phases.EffectivePhase is FinalApproachPhase or LandingPhase;
        if (leadOnFinal && CanJoinLeadFinalDirectly(aircraft, leadRunway))
        {
            return null;
        }

        PatternDirection joinDirection = ChooseFollowJoinDirection(aircraft, establishedLead.Phases.TrafficDirection, leadRunway);
        CommandResult entryResult = EnterPatternForFollow(
            aircraft,
            leadRunway,
            new EnterPatternRequest
            {
                RequestedDirection = joinDirection,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = leadRunway.Designator,
                FinalDistanceNm = null,
                AtOrAboveFt = null,
                ActiveRunways = ctx.ActiveRunways,
                WarnRunwayCrossing = true,
                GroundLayout = ctx.GroundLayout,
            }
        );
        if (entryResult.Success)
        {
            aircraft.Approach.FollowingCallsign = target;
            return Ok($"Follow {target}");
        }

        // The entry could not be built (no airport context / runway lookup failure) —
        // fall through to the free-pursuit install rather than dropping the follow.
        // Invariant this relies on: with (Downwind, finalDistanceNm: null) every
        // TryEnterPattern reject path returns BEFORE mutating the phase chain, so
        // the caller's `current` is still valid. The reject paths that DO
        // leave AssignedRunway repointed without a rebuilt chain are all gated on
        // Final/Base entries, which this call site never requests.
        return null;
    }

    /// <summary>
    /// FOLLOW from a pattern leg when the lead has no current runway:
    /// <list type="bullet">
    /// <item>lead queued to enter the pattern for a different runway — from base or final, refuse (the
    /// same low, close-in re-sequence the cross-runway refusal covers); from any other leg, build a
    /// pattern entry to the queued runway, as the cross-runway re-sequence does;</item>
    /// <item>otherwise (nothing queued, or an entry for the follower's own runway) — trail the lead in free
    /// pursuit with a pattern return to the follower's circuit; from final, refuse (nothing to trail onto
    /// that close in); from every other pattern leg (entry, crossing, teardrop, upwind, crosswind,
    /// downwind, base), only when the lead is ahead within ±60° of the follower's track, or — from upwind
    /// or crosswind — inside the downwind box (see <see cref="IsLeadAheadOnPatternLeg"/>), refused as
    /// <see cref="ConeRefusalPosition"/> names the leg.</item>
    /// </list>
    /// </summary>
    private static CommandResult TryFollowFromPatternLeg(
        AircraftState aircraft,
        AircraftState lead,
        string target,
        RunwayInfo followerRunway,
        DispatchContext ctx
    )
    {
        Phase? current = aircraft.Phases?.CurrentPhase;

        if (QueuedEntryForOtherRunway(lead, followerRunway) is { } queued)
        {
            if (current is BasePhase or FinalApproachPhase)
            {
                return FollowFromLegRefusal(current is BasePhase, followerRunway, target);
            }

            // The queued entry's own side wins; the lead's phase direction is left over from an earlier circuit
            // and only decides an entry that names no side (EF).
            return FollowOntoQueuedRunway(aircraft, target, queued.RunwayId, queued.Direction ?? lead.Phases?.TrafficDirection, ctx);
        }

        if (current is FinalApproachPhase)
        {
            return FollowFromLegRefusal(onBase: false, followerRunway, target);
        }

        if ((ConeRefusalPosition(aircraft, current) is { } position) && !IsLeadAheadOnPatternLeg(aircraft, lead, current, followerRunway))
        {
            return new CommandResult(
                false,
                $"Unable, on {position} for runway {followerRunway.Designator}, {target} is not ahead of us, request vectors"
            );
        }

        InstallVfrFollowPhase(
            aircraft,
            target,
            VfrFollowPhase.BuildFollowPatternReturn(aircraft, followerRunway, ctx.GroundLayout),
            VfrFollowPhase.ClimbOutGateFor(aircraft, ctx.GroundLayout)
        );
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The pattern entry <paramref name="lead"/> has queued (<see cref="PatternCommandHandler.QueuedPatternEntry"/>) when it
    /// names a runway other than <paramref name="followerRunway"/>; null when nothing is queued or the entry is for that runway.
    /// </summary>
    private static (string RunwayId, PatternDirection? Direction)? QueuedEntryForOtherRunway(AircraftState lead, RunwayInfo followerRunway)
    {
        string ownRunwayId = RunwayIdentifier.NormalizeDesignator(followerRunway.Designator);
        return
            (PatternCommandHandler.QueuedPatternEntry(lead) is { } queued)
            && !string.Equals(queued.RunwayId, ownRunwayId, StringComparison.OrdinalIgnoreCase)
            ? queued
            : null;
    }

    /// <summary>
    /// The refusal for a FOLLOW the follower cannot fly from its base or final (the re-sequence would be a low,
    /// close-in maneuver): reason first, then the request, per the pilot-phraseology conventions.
    /// </summary>
    private static CommandResult FollowFromLegRefusal(bool onBase, RunwayInfo ownRunway, string target)
    {
        string leg = onBase ? "base" : "final";
        return new CommandResult(false, $"Unable, on {leg} for runway {ownRunway.Designator}, request vectors to follow {target}");
    }

    private static bool IsPatternLeg(Phase? phase) =>
        phase
            is PatternEntryPhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or FinalApproachPhase;
}

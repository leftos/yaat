using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Routes a follower to a runwayless lead, resequences after a missed approach or go-around, and chooses the join direction.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// The lead guards for a FOLLOW issued on a pattern leg, run before the same-runway retarget:
    /// <list type="bullet">
    /// <item>a lead on the ground (parked, taxiing, holding short for another runway, whatever its assigned
    /// runway) is refused, unless it is rolling out on the follower's own runway;</item>
    /// <item>a lead bound for another airport is refused (<see cref="LeadBoundElsewhereRefusal"/>);</item>
    /// <item>a lead with no current runway (free flight, perhaps with a pattern entry queued behind a DCT) gives
    /// the in-place retarget nothing to sequence against, so it goes through <see cref="TryFollowFromPatternLeg"/>,
    /// where the ±60° lead-ahead cone applies on every pattern leg; from a climb that counts as the upwind
    /// (<see cref="IsClimbLeg"/>), through <see cref="ClimbRunwaylessLeadRoute"/>, which keeps the climb.</item>
    /// </list>
    /// Null when none applies (or the follower is not on a pattern leg or climb with a runway) and dispatch continues.
    /// </summary>
    private static CommandResult? TryRouteRunwaylessLead(AircraftState aircraft, AircraftState? lead, string target, DispatchContext ctx)
    {
        Phase? current = aircraft.Phases?.CurrentPhase;
        if (!IsSequencedLeg(aircraft, current) || (lead is null) || (aircraft.Phases?.AssignedRunway is not { } followerRunway))
        {
            return null;
        }

        if (lead.IsOnGround)
        {
            return IsRollingOutOnRunway(lead, followerRunway) ? null : GroundLeadRefusal(lead, target);
        }

        if (LeadBoundElsewhereRefusal(lead, followerRunway.AirportId, target) is { } elsewhere)
        {
            return elsewhere;
        }

        if (lead.Phases?.AssignedRunway is not null)
        {
            return null;
        }

        return IsClimbLeg(aircraft, current)
            ? ClimbRunwaylessLeadRoute(aircraft, lead, target, followerRunway, ctx)
            : TryFollowFromPatternLeg(aircraft, lead, target, followerRunway, ctx);
    }

    /// <summary>
    /// FOLLOW of a lead with no runway from a climb that counts as the upwind (<see cref="IsClimbLeg"/>), answering as the
    /// upwind it hands over to does (<see cref="TryFollowFromPatternLeg"/>): a lead queued to enter the pattern for another
    /// runway (<see cref="QueuedEntryForOtherRunway"/>) re-sequences the follower onto that runway
    /// (<see cref="FollowOntoQueuedRunway"/>); any other lead is accepted when it is ahead
    /// (<see cref="IsRunwaylessLeadAheadOfClimb"/>), keeping the climb and setting only the lead and leaving the pursuit that
    /// starts at the hand-over pending (<see cref="ArmPendingPursuit"/>) — no pursuit from a few hundred feet — and otherwise
    /// refused as not ahead, as <see cref="ClimbPositionName"/> names the climb.
    /// </summary>
    private static CommandResult ClimbRunwaylessLeadRoute(
        AircraftState aircraft,
        AircraftState lead,
        string target,
        RunwayInfo runway,
        DispatchContext ctx
    )
    {
        if (QueuedEntryForOtherRunway(lead, runway) is { } queued)
        {
            return FollowOntoQueuedRunway(aircraft, target, queued.RunwayId, queued.Direction ?? lead.Phases?.TrafficDirection, ctx);
        }

        if (!IsRunwaylessLeadAheadOfClimb(aircraft, lead, runway, ctx))
        {
            return NotAheadOnLegRefusal(ClimbPositionName(aircraft, aircraft.Phases?.CurrentPhase), runway, target);
        }

        aircraft.Approach.FollowingCallsign = target;
        ArmPendingPursuit(aircraft.Phases?.CurrentPhase);
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// Leave the free pursuit this climb starts once it hands over to its circuit's upwind pending on it
    /// (<see cref="TakeoffPhase.PursuesRunwaylessLeadAfterClimb"/>): the lead has no runway to sequence onto, and no pursuit
    /// starts from a few hundred feet.
    /// </summary>
    private static void ArmPendingPursuit(Phase? climb)
    {
        if (climb is IPendingPursuitClimb pending)
        {
            pending.PursuesRunwaylessLeadAfterClimb = true;
        }
    }

    /// <summary>
    /// True when a runwayless lead is ahead of a climb that counts as the upwind: inside the ±60° cone of its track
    /// (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>), or — when the climb's traffic side is known — inside the
    /// downwind box of the circuit it climbs into (<see cref="ClimbCircuitWaypoints"/>, <see cref="IsLeadInDownwindBox"/>), the
    /// same test the upwind it hands over to applies (<see cref="IsLeadAheadOnPatternLeg"/>).
    /// </summary>
    private static bool IsRunwaylessLeadAheadOfClimb(AircraftState aircraft, AircraftState lead, RunwayInfo runway, DispatchContext ctx) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || ((ClimbCircuitWaypoints(aircraft, runway, ctx) is { } waypoints) && IsLeadInDownwindBox(lead, waypoints, runway));

    /// <summary>
    /// The circuit a climb that counts as the upwind joins: a closed-traffic climb's queued circuit; for a go-around, the
    /// circuit the auto-cycle will build on <paramref name="runway"/> on the side it will use (the persistent MLT/MRT side,
    /// else the phase list's), computed as MLT/MRT computes it (<see cref="PatternCommandHandler.ComputePatternWaypoints"/>).
    /// Null when the side is not known.
    /// </summary>
    private static PatternWaypoints? ClimbCircuitWaypoints(AircraftState aircraft, RunwayInfo runway, DispatchContext ctx)
    {
        if (aircraft.Phases?.CurrentPhase is TakeoffPhase)
        {
            return AirborneFollowHelper.FirstPatternWaypoints(aircraft.Phases);
        }

        return (aircraft.Pattern.TrafficDirection ?? aircraft.Phases?.TrafficDirection) is { } side
            ? PatternCommandHandler.ComputePatternWaypoints(aircraft, runway, side, ctx.GroundLayout, activeRunways: ctx.ActiveRunways)
            : null;
    }

    /// <summary>
    /// The refusal of a lead on the ground: "has landed" for a lead in its landing, touched down on a landing terminal
    /// (rollout, a touch-and-go's or stop-and-go's roll included) or leaving the runway on the <see cref="RunwayExitPhase"/>
    /// that follows a landing, since its sequence is complete (AIM §4-4-14.a.2 NOTE); "is on the ground" for any other ground
    /// lead (parked, taxiing, holding short, on a takeoff roll).
    /// </summary>
    private static CommandResult GroundLeadRefusal(AircraftState lead, string target) =>
        (lead.Phases?.CurrentPhase is LandingPhase or TouchAndGoPhase or StopAndGoPhase or HelicopterLandingPhase or RunwayExitPhase)
            ? new CommandResult(false, $"Unable, {target} has landed")
            : new CommandResult(false, $"Unable, {target} is on the ground");

    /// <summary>True when <paramref name="lead"/> is on the landing terminal of <paramref name="runway"/> itself.</summary>
    private static bool IsRollingOutOnRunway(AircraftState lead, RunwayInfo runway) =>
        (lead.Phases?.CurrentPhase is LandingPhase or TouchAndGoPhase or StopAndGoPhase)
        && (lead.Phases.AssignedRunway is { } leadRunway)
        && AirborneFollowHelper.IsSameRunway(leadRunway, runway);

    /// <summary>
    /// Route FOLLOW for a follower that is not on a pattern leg — an approach, a missed approach, a pursuit or an aircraft
    /// outside the pattern, after the IFR missed-approach refusal (<see cref="MissedApproachFollowerRefusal"/>): the ground and
    /// elsewhere refusals (<see cref="GroundOrElsewhereLeadRefusal"/>), the VFR re-sequence of a go-around that does not re-enter
    /// the pattern (<see cref="MissedGoAroundResequence"/>), then the re-FOLLOW of the lead already being followed
    /// (<see cref="SameLeadReFollow"/>), then a new lead during a pursuit that compares leads (<see cref="PursuitNewLeadRoute"/>),
    /// then the runwayless-lead cone (<see cref="RunwaylessLeadConeRefusal"/>). Null when none applies, or for a follower on a
    /// pattern leg or a climb that counts as the upwind.
    /// </summary>
    private static CommandResult? RouteOffPatternFollow(
        AircraftState aircraft,
        Phase? current,
        AircraftState? lead,
        string target,
        DispatchContext ctx
    ) =>
        IsSequencedLeg(aircraft, current)
            ? null
            : GroundOrElsewhereLeadRefusal(aircraft, current, lead, target)
                ?? MissedGoAroundResequence(aircraft, lead, target, ctx)
                ?? SameLeadReFollow(aircraft, current, lead, target)
                ?? PursuitNewLeadRoute(aircraft, current, lead, target)
                ?? RunwaylessLeadConeRefusal(aircraft, current, lead, target);

    /// <summary>
    /// A new lead chosen during a pursuit that compares leads on a circuit (<see cref="VfrFollowPhase.NewLeadCircuit"/>: a
    /// pursuit that left its circuit from base, or one turning out). A lead landing another runway is refused first; then a
    /// lead on a pattern entry other than a straight-in (<see cref="IsNonStraightInEntryLead"/>), or one whose remaining path
    /// (<see cref="AirborneFollowHelper.SequenceRemainingPathNm(AircraftState, RunwayInfo)"/>) is longer than the follower's
    /// shortest path to the threshold (<see cref="VfrFollowPhase.FollowerPathToThresholdNm"/>, no tolerance), is refused as
    /// not ahead. A lead ahead is followed in place: the pursuit keeps its pattern return and flies no downwind entry, and a
    /// turn-out under way ends. Null for any other follower, a runwayless lead (the cone, <see cref="RunwaylessLeadConeRefusal"/>)
    /// and a lead on the ground (<see cref="GroundOrElsewhereLeadRefusal"/> has already ruled on it). The lead already being
    /// followed never reaches here: <see cref="SameLeadReFollow"/> answers it first.
    /// </summary>
    private static CommandResult? PursuitNewLeadRoute(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (
            (current is not VfrFollowPhase pursuit)
            || (pursuit.NewLeadCircuit is not { } circuit)
            || (lead is not { IsOnGround: false, Phases.AssignedRunway: { } leadRunway })
        )
        {
            return null;
        }

        if (!AirborneFollowHelper.IsSameRunway(leadRunway, circuit.Runway))
        {
            return new CommandResult(false, LandingOtherRunwayRefusal(target, leadRunway));
        }

        if (!IsNewLeadAheadOfPursuit(aircraft, lead, circuit))
        {
            return NotAheadOfUsRefusal(target);
        }

        pursuit.UpdateTarget(target);
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// True when <paramref name="lead"/> is ahead of a pursuit on <paramref name="circuit"/>: not on a pattern entry other than
    /// a straight-in, and its remaining path to the runway no longer than the follower's (an infinite path, a lead with no
    /// sequence leg, is behind).
    /// </summary>
    private static bool IsNewLeadAheadOfPursuit(AircraftState aircraft, AircraftState lead, FollowPatternReturn circuit) =>
        !IsNonStraightInEntryLead(lead)
        && (AirborneFollowHelper.SequenceRemainingPathNm(lead, circuit.Runway) <= VfrFollowPhase.FollowerPathToThresholdNm(aircraft, circuit));

    /// <summary>
    /// True when <paramref name="lead"/> is on a pattern entry (<see cref="AirborneFollowHelper.EntryLegIndex"/>) that does not
    /// join the final: getting behind it from base or final would need a 360 (AIM §4-3-5). A straight-in entrant
    /// (<see cref="AirborneFollowHelper.IsStraightInEntry"/>) converges on the same final and is measured by path instead
    /// (AIM §4-3-3 NOTE 1; 7110.65 §3-8-1).
    /// </summary>
    private static bool IsNonStraightInEntryLead(AircraftState lead) =>
        (AirborneFollowHelper.PatternLegIndex(lead) == AirborneFollowHelper.EntryLegIndex) && !AirborneFollowHelper.IsStraightInEntry(lead);

    /// <summary>
    /// The refusal for an IFR follower (<see cref="AirborneFollowHelper.IsIfrFollower"/>) flying its own missed approach
    /// (<see cref="IsOnOwnMissedApproach"/>): it flies the missed it was cleared for, not an approach, and its re-sequence is
    /// the controller's, by vectors (7110.65 §4-8-9.a, §4-8-11.e.1), whatever heading or altitude ATC gave the go-around. A VFR
    /// follower there is re-sequenced behind the lead (<see cref="MissedGoAroundResequence"/>, else the install,
    /// <see cref="InstallFollow"/>). Null otherwise.
    /// </summary>
    private static CommandResult? MissedApproachFollowerRefusal(AircraftState aircraft, Phase? current) =>
        (IsOnOwnMissedApproach(current) && AirborneFollowHelper.IsIfrFollower(aircraft))
            ? new CommandResult(false, "Unable, on the missed approach, request vectors")
            : null;

    /// <summary>
    /// True when <paramref name="current"/> flies the follower's own missed approach: a go-around that does not re-enter the
    /// pattern, or the published missed approach after it — its fixes or the hold they end in
    /// (<see cref="AirborneFollowHelper.IsOnMissedApproach"/>).
    /// </summary>
    private static bool IsOnOwnMissedApproach(Phase? current) =>
        (current is GoAroundPhase { ReenterPattern: false }) || AirborneFollowHelper.IsOnMissedApproach(current);

    /// <summary>
    /// The VFR follower on a go-around that does not re-enter the pattern (the IFR one is refused first by
    /// <see cref="MissedApproachFollowerRefusal"/>), told to follow a lead flying a circuit on its runway
    /// (<see cref="LeadCircuitSide"/>): re-sequenced with no landing clearance (7110.65 §4-8-11.e.2, §3-10-5) by converting the
    /// go-around in place to a pattern climb-out on the lead's side, the MLT/MRT path
    /// (<see cref="PatternCommandHandler.TryChangePatternDirection"/>), after which it counts as the upwind. The lead is first
    /// judged as from that upwind (<see cref="IsLeadBehindUpwindFollower"/>), so a lead behind is refused before anything is
    /// converted. Null for any other follower, or a lead flying no circuit on that runway (the install,
    /// <see cref="InstallFollow"/>, then clears the chain as before).
    /// </summary>
    private static CommandResult? MissedGoAroundResequence(AircraftState aircraft, AircraftState? lead, string target, DispatchContext ctx)
    {
        if (
            (aircraft.Phases is not { CurrentPhase: GoAroundPhase { ReenterPattern: false }, AssignedRunway: { } runway } phases)
            || AirborneFollowHelper.IsIfrFollower(aircraft)
            || (lead is null)
            || (LeadCircuitSide(lead, runway) is not { } side)
        )
        {
            return null;
        }

        if (IsLeadBehindUpwindFollower(aircraft, lead))
        {
            return NotAheadOnLegRefusal("the go-around", runway, target);
        }

        CommandResult converted = PatternCommandHandler.TryChangePatternDirection(
            aircraft,
            side,
            runwayId: null,
            altitudeOverride: null,
            activeRunways: ctx.ActiveRunways,
            ctx.GroundLayout
        );
        if (!converted.Success)
        {
            return converted;
        }

        phases.LandingClearance = null;
        phases.ClearedRunwayId = null;
        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The side of the circuit <paramref name="lead"/> flies on <paramref name="runway"/>: the side of the first pattern leg in
    /// its phase list, else its phase list's traffic direction. Null when it lands another runway, or flies no circuit.
    /// </summary>
    private static PatternDirection? LeadCircuitSide(AircraftState lead, RunwayInfo runway) =>
        IsSameRunwayLead(lead, runway) ? (AirborneFollowHelper.FirstPatternWaypoints(lead.Phases)?.Direction ?? lead.Phases?.TrafficDirection) : null;

    /// <summary>
    /// The refusal for a lead that is going around, checked beside the departing-lead refusal: from a follower on an instrument
    /// approach before final (<see cref="IsOnInstrumentApproach"/>), any go-around, re-entering the pattern or not, or the
    /// published missed approach's fixes (<see cref="AirborneFollowHelper.IsGoingAround"/>), a repeat FOLLOW of that lead
    /// included; from a follower on a pattern leg or a climb that counts as the upwind (<see cref="IsSequencedLeg"/>), or on
    /// its own missed approach (<see cref="IsOnOwnMissedApproach"/>), a lead leaving the sequence
    /// (<see cref="IsLeavingSequence"/>), since a re-entering go-around keeps the upwind's place in it (AIM §4-4-14.a.2 NOTE,
    /// §5-5-12.a.1). Null otherwise.
    /// </summary>
    private static CommandResult? LeadGoingAroundRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target) =>
        ((lead is not null) && IsLeadGoingAroundFor(aircraft, current, lead))
            ? new CommandResult(false, OutOfSequenceLeadRefusalText(lead, target))
            : null;

    /// <summary>
    /// The refusal text for a lead out of the landing sequence (<see cref="LeadGoingAroundRefusal"/>): a lead that has reached
    /// its published missed-approach hold has flown the missed approach and is holding, not going around
    /// (<see cref="HoldingPatternPhase.IsMissedApproachHold"/>); a go-around or the missed-approach fixes name the go-around.
    /// </summary>
    private static string OutOfSequenceLeadRefusalText(AircraftState lead, string target) =>
        lead.Phases?.EffectivePhase is HoldingPatternPhase { IsMissedApproachHold: true }
            ? $"Unable, {target} is holding, request vectors"
            : $"Unable, {target} is going around, request vectors";

    /// <summary>
    /// True when <paramref name="lead"/> counts as going around for a follower flying <paramref name="current"/>
    /// (<see cref="LeadGoingAroundRefusal"/>).
    /// </summary>
    private static bool IsLeadGoingAroundFor(AircraftState aircraft, Phase? current, AircraftState lead)
    {
        if (IsOnInstrumentApproach(current))
        {
            return AirborneFollowHelper.IsGoingAround(lead);
        }

        return (IsSequencedLeg(aircraft, current) || IsOnOwnMissedApproach(current)) && IsLeavingSequence(lead);
    }

    /// <summary>
    /// True when <paramref name="lead"/> is leaving the landing sequence: a go-around that does not re-enter the pattern, or the
    /// published missed approach — its fixes or the hold they end in (<see cref="AirborneFollowHelper.IsOnMissedApproach"/>).
    /// The refusal names a lead in that hold as holding (<see cref="OutOfSequenceLeadRefusalText"/>).
    /// </summary>
    private static bool IsLeavingSequence(AircraftState lead) => IsOnOwnMissedApproach(lead.Phases?.EffectivePhase);

    /// <summary>
    /// The ground and elsewhere lead guards for a follower that is not on a pattern leg: a lead on the ground is refused
    /// (unless the follower is pursuing and the lead is rolling out on the runway the pursuit returns to, whose follow the
    /// lead lifecycle ends the next tick), and so is a lead bound for another airport
    /// (<see cref="LeadBoundElsewhereRefusal"/>). There is no circuit here to sequence either into, and following traffic
    /// to another field is not a sequencing instruction (7110.65 §3-8-1).
    /// </summary>
    private static CommandResult? GroundOrElsewhereLeadRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if (lead is null)
        {
            return null;
        }

        if (lead.IsOnGround)
        {
            // A lead rolling out on the runway a pursuit returns to is accepted (the lead lifecycle ends the follow on the
            // next tick). From an approach or outside the pattern every ground lead is refused: it is no longer traffic
            // to follow, and accepting it would keep the approach, or install a pursuit, only for the follow to end on the next tick.
            return ((PursuitRunway(aircraft, current) is { } runway) && IsRollingOutOnRunway(lead, runway)) ? null : GroundLeadRefusal(lead, target);
        }

        return LeadBoundElsewhereRefusal(lead, FollowerAirport(aircraft, current), target);
    }

    /// <summary>
    /// Re-FOLLOW of the lead already being followed, in a pursuit or on a kept approach: the pilot is doing what it was told,
    /// so it is acknowledged and nothing changes — a pursuit keeps its phase instance, path, pattern return and a turn-out
    /// under way, even when that lead is no longer inside the ±60° cone (it overtook, or the follower S-turned); an approach
    /// keeps its phases, clearance, traffic-in-sight report and speed and turn state, even when that lead has dropped behind,
    /// but only while the lead still lands its runway or has none (<see cref="IsKeptApproachLead"/>): once the lead lands
    /// another runway, the cross-runway rules run (<see cref="CrossRunwayRefusal"/>). Rebuilding a pursuit (a downwind entry
    /// to an established lead's runway) would discard all of that. Null for any other follower or lead.
    /// </summary>
    private static CommandResult? SameLeadReFollow(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        string? followed = current switch
        {
            VfrFollowPhase pursuit => pursuit.TargetCallsign,
            _ when IsKeptApproachLead(aircraft, current, lead) => aircraft.Approach.FollowingCallsign,
            _ => null,
        };
        if (!string.Equals(followed, target, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// The lead-ahead check for an approach or pursuit follower told to follow a lead with no assigned runway
    /// (<see cref="IsRunwaylessLeadAhead"/>): a lead behind cannot be followed without a 360 (AIM §4-3-5), so the pilot
    /// declines the follow (AIM §5-5-12.a.2). A lead with a runway is sequenced onto it instead (the pattern install).
    /// Null when the check does not apply or the lead is ahead.
    /// </summary>
    private static CommandResult? RunwaylessLeadConeRefusal(AircraftState aircraft, Phase? current, AircraftState? lead, string target)
    {
        if ((lead is null) || (lead.Phases?.AssignedRunway is not null) || !IsConeFollower(current) || IsRunwaylessLeadAhead(aircraft, current, lead))
        {
            return null;
        }

        return (current is VfrFollowPhase) ? NotAheadOfUsRefusal(target) : ApproachNotAheadRefusal(aircraft, target);
    }

    /// <summary>
    /// True when a runwayless lead is ahead of a pursuit or approach follower: inside the ±60° cone of its track
    /// (<see cref="AirborneFollowHelper.IsLeadAheadOfTrack"/>, the predicate the pattern legs apply), or — for an approach
    /// follower with an assigned runway — closer to that runway's threshold in a straight line than the follower's
    /// remaining path to it (<see cref="AirborneFollowHelper.FollowerRemainingPathNm"/>, no tolerance). During a procedure
    /// turn or other course reversal on the approach, traffic ahead in sequence sits behind the follower's track.
    /// </summary>
    private static bool IsRunwaylessLeadAhead(AircraftState aircraft, Phase? current, AircraftState lead) =>
        AirborneFollowHelper.IsLeadAheadOfTrack(aircraft, lead)
        || (IsOnInstrumentApproach(current) && (aircraft.Phases?.AssignedRunway is { } runway) && IsLeadCloserToThreshold(aircraft, lead, runway));

    /// <summary>
    /// True when <paramref name="lead"/>'s straight-line distance to <paramref name="runway"/>'s threshold is shorter than
    /// <paramref name="follower"/>'s remaining path to it. False when the follower's path cannot be measured.
    /// </summary>
    private static bool IsLeadCloserToThreshold(AircraftState follower, AircraftState lead, RunwayInfo runway)
    {
        double followerPathNm = AirborneFollowHelper.FollowerRemainingPathNm(follower, runway);
        double leadDistanceNm = GeoMath.DistanceNm(lead.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
        return double.IsFinite(followerPathNm) && (leadDistanceNm < followerPathNm);
    }

    /// <summary>True when <paramref name="phase"/> takes the runwayless-lead cone: an approach or a pursuit.</summary>
    private static bool IsConeFollower(Phase? phase) => (phase is VfrFollowPhase) || IsOnInstrumentApproach(phase);

    /// <summary>The pursuit follower's cone refusal, and an approach follower's with no runway to name.</summary>
    private static CommandResult NotAheadOfUsRefusal(string target) => new(false, $"Unable, {target} is not ahead of us, request vectors");

    /// <summary>
    /// The approach follower's cone refusal, naming the runway it is on approach for (<see cref="SequenceRefusalPosition"/>'s
    /// wording); with no assigned runway, the pursuit wording (<see cref="NotAheadOfUsRefusal"/>).
    /// </summary>
    private static CommandResult ApproachNotAheadRefusal(AircraftState aircraft, string target) =>
        aircraft.Phases?.AssignedRunway is { } runway
            ? new CommandResult(false, $"Unable, on approach for runway {runway.Designator}, {target} is not ahead of us, request vectors")
            : NotAheadOfUsRefusal(target);

    /// <summary>
    /// The runway a pursuit returns to, for the rolling-out exception: its return circuit
    /// (<see cref="VfrFollowPhase.PatternReturn"/>), else whatever runway its phase list carries. Null for any other
    /// follower: from an approach or outside the pattern every ground lead is refused.
    /// </summary>
    private static RunwayInfo? PursuitRunway(AircraftState aircraft, Phase? current) =>
        (current is VfrFollowPhase pursuit) ? (pursuit.PatternReturn?.Runway ?? aircraft.Phases?.AssignedRunway) : null;

    /// <summary>
    /// The airport the follower is actually working: a pursuit's return-circuit runway's airport
    /// (<see cref="PursuitRunway"/>), else its assigned runway's, else its filed destination. A practice approach or pattern
    /// is flown at the field the follower works, not the one it filed for. Null when none is known.
    /// </summary>
    private static string? FollowerAirport(AircraftState aircraft, Phase? current)
    {
        if ((PursuitRunway(aircraft, current) ?? aircraft.Phases?.AssignedRunway)?.AirportId is { Length: > 0 } runwayAirport)
        {
            return runwayAirport;
        }

        return string.IsNullOrEmpty(aircraft.FlightPlan.Destination) ? null : aircraft.FlightPlan.Destination;
    }

    /// <summary>
    /// The refusal for a lead flying at another airport than the follower's own: its runway's airport, or with
    /// no runway, its filed destination. A lead there cannot be sequenced
    /// behind at this field, whatever its runway designator (OAK and HWD both have 28L/28R). Null when the lead
    /// is at the follower's airport, or its airport, or the follower's, is unknown.
    /// </summary>
    private static CommandResult? LeadBoundElsewhereRefusal(AircraftState lead, string? followerAirport, string target)
    {
        // Only a runway or a filed destination says where the lead is bound; its spawn-time AirportId says where it
        // started, not where it is going, so with neither the airport is unknown and nothing is refused.
        string? leadAirport = lead.Phases?.AssignedRunway?.AirportId;
        if (string.IsNullOrEmpty(leadAirport))
        {
            leadAirport = lead.FlightPlan.Destination;
        }

        if (
            string.IsNullOrEmpty(leadAirport)
            || string.IsNullOrEmpty(followerAirport)
            || NavigationDatabase.AirportIdsMatch(leadAirport, followerAirport)
        )
        {
            return null;
        }

        return new CommandResult(false, $"Unable, {target} is inbound to {NavigationDatabase.NormalizeAirport(leadAirport)}, request vectors");
    }

    /// <summary>
    /// Re-sequence a follower onto the runway its runwayless lead is queued to enter: a downwind entry to that
    /// runway on <paramref name="preferredDirection"/> — the side the queued entry names (ERx right, ELx left);
    /// for an entry with no side (EF), the lead's circuit direction; then
    /// <see cref="ChooseFollowJoinDirection(AircraftState, PatternDirection?, RunwayInfo)"/>'s defaults.
    /// </summary>
    private static CommandResult FollowOntoQueuedRunway(
        AircraftState aircraft,
        string target,
        string queuedRunwayId,
        PatternDirection? preferredDirection,
        DispatchContext ctx
    )
    {
        string airportId = aircraft.Phases!.AssignedRunway!.AirportId;
        RunwayInfo? queuedRunway = NavigationDatabase.Instance.GetRunway(airportId, queuedRunwayId);
        if (queuedRunway is null)
        {
            return new CommandResult(false, $"Runway {RunwayIdentifier.ToDisplayDesignator(queuedRunwayId)} not found at {airportId}");
        }

        PatternDirection joinDirection = ChooseFollowJoinDirection(aircraft, preferredDirection, queuedRunway);
        CommandResult entryResult = EnterPatternForFollow(
            aircraft,
            new EnterPatternRequest
            {
                RequestedDirection = joinDirection,
                EntryLeg = PatternEntryLeg.Downwind,
                RunwayId = queuedRunway.Designator,
                FinalDistanceNm = null,
                AtOrAboveFt = null,
                ActiveRunways = ctx.ActiveRunways,
                WarnRunwayCrossing = true,
                GroundLayout = ctx.GroundLayout,
            }
        );
        if (!entryResult.Success)
        {
            return entryResult;
        }

        aircraft.Approach.FollowingCallsign = target;
        return Ok($"Follow {target}");
    }

    /// <summary>
    /// Replace the follower's phases with a fresh <see cref="VfrFollowPhase"/> pursuing <paramref name="target"/>.
    /// A new PhaseList (mirrors ApproachCommandHandler.TryClearedVisualApproach) so no stale phase index is
    /// inherited; the standing landing-family clearance and its runway are carried onto it, so a follower
    /// cleared before FOLLOW keeps its clearance through the pursuit, and the armed pattern state
    /// (<see cref="PhaseList.AssignedRunway"/>, <see cref="PhaseList.PatternRunway"/>,
    /// <see cref="PhaseList.TransitionPatternAltitude"/>) rides on too, so an option modifier's armed runway survives the
    /// install. Returns the installed phase.
    /// <paramref name="climbOutGate"/> is the departure leg the pursuit holds first when it starts on the upwind
    /// (<see cref="VfrFollowPhase.ClimbOutGateFor"/>), null for a pursuit that may steer at its lead at once.
    /// </summary>
    internal static VfrFollowPhase InstallVfrFollowPhase(
        AircraftState aircraft,
        string target,
        FollowPatternReturn? patternReturn,
        FollowClimbOutGate? climbOutGate
    )
    {
        // The standing clearance rides on, and so does the armed pattern state, read before the old list is cleared: the runway
        // being flown, a pattern runway an option modifier armed ahead of it (COPT MRT 28L on the 28R circuit) and the
        // altitude it deferred to that runway.
        PhaseList? previous = aircraft.Phases;
        var carried = new PhaseList
        {
            LandingClearance = previous?.LandingClearance,
            ClearedRunwayId = previous?.ClearedRunwayId,
            AssignedRunway = previous?.AssignedRunway,
            PatternRunway = previous?.PatternRunway,
            TransitionPatternAltitude = previous?.TransitionPatternAltitude,
        };
        // The controller's "at or above" altitude stands through the pursuit until it is cancelled.
        PatternAltitudeFloor.CarryOnto(previous, carried);

        // A restricted low approach (LA 600) keeps its altitude through the pursuit: the join rebuilds the terminal from the
        // clearance type alone, so the restriction rides on the pursuit phase.
        int? standingLowApproachAtOrAboveFt = previous
            ?.Phases.OfType<LowApproachPhase>()
            .FirstOrDefault(p => p.Status is PhaseStatus.Pending or PhaseStatus.Active)
            ?.AtOrAboveFt;
        // No route to the room's active runways: this handler is not given the dispatch context.
        previous?.Clear(BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout: null));

        var pursuit = new VfrFollowPhase(target, patternReturn)
        {
            ClimbOutGate = climbOutGate,
            LowApproachAtOrAboveFt = standingLowApproachAtOrAboveFt,
        };
        aircraft.Phases = carried;
        aircraft.Phases.Phases.Add(pursuit);
        // No route to the room's active runways: this handler is not given the dispatch context.
        aircraft.Phases.Start(BuildMinimalContext(aircraft, ActiveRunways.Empty, groundLayout: null));
        aircraft.Approach.FollowingCallsign = target;
        return pursuit;
    }

    /// <summary>
    /// True when both the follower and the lead have a known runway — the follower's own
    /// (<see cref="AirborneFollowHelper.FollowerOwnRunway"/>: its pursuit's circuit, else its assigned runway) and the lead's
    /// assigned runway — and those runways differ. FOLLOW is an in-trail sequencing instruction, and in-trail only has
    /// meaning on a shared runway — a follower told to follow traffic landing the parallel
    /// must be re-sequenced onto that runway (the controller's intent) rather than left on
    /// its own pattern, where none of the spacing or leg-hold logic engages (all of it is
    /// gated on a matching runway). Returns false whenever either runway is unknown, so the
    /// cheap in-place retarget stays the default.
    /// </summary>
    private static bool IsLeadOnDifferentRunway(AircraftState follower, AircraftState? lead)
    {
        RunwayInfo? followerRunway = AirborneFollowHelper.FollowerOwnRunway(follower);
        RunwayInfo? leadRunway = lead?.Phases?.AssignedRunway;
        if ((followerRunway is null) || (leadRunway is null))
        {
            return false;
        }

        // The airport counts too: HWD 28R is not OAK 28R.
        return !AirborneFollowHelper.IsSameRunway(followerRunway, leadRunway);
    }

    /// <summary>
    /// True when the lead has an assigned runway and is on a phase that flows toward it —
    /// a pattern entry/leg, final, or the landing itself. A FOLLOW on such a lead is a
    /// sequencing instruction for that runway, so the follower joins its pattern rather
    /// than free-pursuing the lead's present track.
    /// </summary>
    private static bool IsEstablishedTowardRunway(AircraftState lead) =>
        (lead.Phases?.AssignedRunway is not null)
        && lead.Phases.EffectivePhase
            is PatternEntryPhase
                or MidfieldCrossingPhase
                or TeardropReentryPhase
                or UpwindPhase
                or CrosswindPhase
                or DownwindPhase
                or BasePhase
                or FinalApproachPhase
                or LandingPhase
                or TouchAndGoPhase;

    /// <summary>
    /// Maximum cross-track from the lead's final approach course at which a follower still
    /// counts as positioned for a direct in-trail final join (rather than a pattern join).
    /// Deliberately wider than <see cref="VfrFollowPhase.MaxFinalJoinCrossTrackNm"/> — the
    /// follower converges under free pursuit before the join gates commit the turn.
    /// </summary>
    private const double FollowDirectFinalJoinMaxCrossTrackNm = 2.5;

    /// <summary>
    /// Minimum distance up the final approach course for a direct in-trail join. Below it
    /// the follower is abeam the field (a downwind-shaped position, issue #352) — even if it
    /// is laterally near the extended centerline band, "beside the runway" is pattern
    /// territory, not approach-corridor territory.
    /// </summary>
    private const double FollowDirectFinalJoinMinAlongFinalNm = 1.5;

    /// <summary>
    /// True when the follower is positioned in <paramref name="runway"/>'s final approach
    /// corridor — genuinely out on the arrival side, laterally near the course (within a 45°
    /// cone), and not separated from it by a parallel runway's final. The test is position
    /// only: the instantaneous track is unreliable (the follower may be mid-turn when the
    /// FOLLOW arrives), and free pursuit turns a corridor-positioned follower into trail
    /// without a pattern-shaped maneuver.
    /// </summary>
    private static bool CanJoinLeadFinalDirectly(AircraftState follower, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double alongFinalNm = GeoMath.AlongTrackDistanceNm(follower.Position, threshold, runway.TrueHeading.ToReciprocal());
        double crossTrackNm = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(follower.Position, threshold, runway.TrueHeading));
        return (alongFinalNm >= FollowDirectFinalJoinMinAlongFinalNm)
            && (crossTrackNm <= FollowDirectFinalJoinMaxCrossTrackNm)
            && (crossTrackNm <= alongFinalNm)
            && !VfrFollowPhase.JoinCapturePathCrossesParallelFinal(follower.Position, runway);
    }

    /// <summary>
    /// Cross-track band around the extended centerline within which the follower has no
    /// meaningful "own side" for the last-resort side fallback.
    /// </summary>
    private const double FollowJoinSideEpsilonNm = 0.25;

    /// <summary>
    /// Pattern side for a follow-driven pattern join: <paramref name="leadDirection"/> first — the side the
    /// caller resolved (the lead's circuit direction, or for a lead queued to enter, the side its queued entry
    /// names, ERx right and ELx left, then for an entry with no side (EF) the lead's circuit direction); null
    /// when there is none. Then the runway's natural direction (parallel-runway inference — 28R with
    /// 28L present flies right traffic), then the side the follower happens to occupy,
    /// then the FAA default Left (AIM §4-3-3). The runway's established circuit must win:
    /// joining on whatever side the follower momentarily occupies can build an opposing
    /// circuit for the same runway, and on close parallels it descends a base leg across
    /// the neighboring runway's final approach course (AIM §4-3-3 FIG 4-3-3 note 7). A
    /// follower left on the wrong side for the chosen circuit takes the published
    /// midfield-crossing entry at pattern altitude (AIM §4-3-3.a.2) via
    /// <see cref="PatternCommandHandler.TryEnterPattern"/>'s wrong-side path — crossing
    /// the field at TPA is the maneuver the AIM prescribes for exactly this geometry.
    /// </summary>
    internal static PatternDirection ChooseFollowJoinDirection(AircraftState follower, PatternDirection? leadDirection, RunwayInfo runway)
    {
        if (leadDirection is { } direction)
        {
            return direction;
        }
        if (PatternGeometry.InferDefaultPatternDirection(runway) is { } naturalDirection)
        {
            return naturalDirection;
        }
        TrueHeading rightSideHeading = runway.TrueHeading + 90.0;
        double sideOffsetNm = GeoMath.AlongTrackDistanceNm(
            follower.Position,
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            rightSideHeading
        );
        if (sideOffsetNm > FollowJoinSideEpsilonNm)
        {
            return PatternDirection.Right;
        }
        if (sideOffsetNm < -FollowJoinSideEpsilonNm)
        {
            return PatternDirection.Left;
        }
        return PatternDirection.Left;
    }
}

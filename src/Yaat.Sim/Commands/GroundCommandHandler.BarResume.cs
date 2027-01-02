using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// <c>RES</c> and <c>HS</c> at a runway bar the aircraft is held at: the HS of that runway wins over the RES, which otherwise starts the
/// crossing, and the pilot names the runway it is about to enter.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// Whether a <c>RES</c> is refused with nothing changed: there is no route or follow to resume (<see cref="HasNothingToResume"/>), or
    /// the controller told the aircraft to hold short of the runway it is held at and no HOLD stands for the RES to end
    /// (<see cref="TryResumeToldToHoldShort"/>). The server publishes it, so that the client offers no RES there.
    /// </summary>
    public static bool RefusesResumeTaxi(AircraftState aircraft) =>
        HasNothingToResume(aircraft)
        || ((OwnBarHeldAt(aircraft) is { IsToldToHoldShort: true }) && (aircraft.Ground.Hold is not { Kind: HoldKind.HoldPosition }));

    /// <summary>
    /// Whether a <c>HOLD</c> broke off a <c>FOLLOWG</c> follow and nothing comes after the hold it ends in: holding in that hold with no
    /// phase after it, or held short with that hold the only phase after the hold short. Cleared across a runway, the aircraft has its
    /// crossing to resume (<see cref="BuildEndedFollowsCrossing"/>); cleared past a taxiway it has nothing. A hold short of a departure
    /// runway or at the end of a route keeps its own refusal of <c>RES</c>.
    /// </summary>
    internal static bool HasNothingToResume(AircraftState aircraft)
    {
        if (aircraft.Phases is not { } phases)
        {
            return false;
        }

        int remaining = phases.Phases.Count - phases.CurrentIndex;
        return phases.CurrentPhase switch
        {
            HoldingInPositionPhase { EndsBrokenOffFollow: true } => remaining == 1,
            HoldingShortPhase
            {
                HoldShort: { Reason: not (HoldShortReason.DestinationRunway or HoldShortReason.RouteIncomplete), EndsNoDestinationRoute: false },
            } hold => !(hold.ProtectsARunway && hold.IsCrossingCleared) && (remaining == 2) && HasEndedFollow(aircraft),
            _ => false,
        };
    }

    /// <summary>The refusal of a <c>RES</c> where <see cref="HasNothingToResume"/> holds: no route or follow is left to resume.</summary>
    internal static CommandResult RefuseResumeAfterBreakOff(AircraftState aircraft)
    {
        const string reason = "request taxi instructions";
        return new CommandResult(false, $"unable, {reason}") { PilotUnable = PilotResponder.BuildUnable(aircraft, reason) };
    }

    /// <summary>
    /// Whether the aircraft's hold shorts are a follow's alone (<see cref="KeepForTheNextFollow"/>): its way is a follow's
    /// (<see cref="AircraftGroundOps.IsOnFollowWay"/>) and it is not back on a taxi of its own, which takes an unfinished taxi route, no
    /// follow under way or queued, and none a HOLD ended. Back on that taxi, its lead gone, it is at a bar as any taxier is.
    /// </summary>
    private static bool IsHeldOnAFollow(AircraftState aircraft) =>
        aircraft.Ground.IsOnFollowWay
        && ((FollowOf(aircraft) is not null) || HasEndedFollow(aircraft) || (aircraft.Ground.AssignedTaxiRoute is not { IsComplete: false }));

    /// <summary>
    /// The runway bar the aircraft is held at on a way of its own, one a <c>RES</c> releases. Null on a follow
    /// (<see cref="IsHeldOnAFollow"/>), and at a bar with a refusal of <c>RES</c> of its own.
    /// </summary>
    private static HoldingShortPhase? OwnBarHeldAt(AircraftState aircraft) =>
        !IsHeldOnAFollow(aircraft)
        && (
            aircraft.Phases?.CurrentPhase is HoldingShortPhase
            {
                ProtectsARunway: true,
                HoldShort: { Reason: HoldShortReason.ExplicitHoldShort or HoldShortReason.RunwayCrossing, EndsNoDestinationRoute: false },
            } hold
        )
            ? hold
            : null;

    /// <summary>
    /// A <c>RES</c> at a runway bar the controller told the aircraft to hold short of there, or that carries that <c>HS</c> itself: it ends
    /// a HOLD and applies what else it carries, and the aircraft stays at the bar until a <c>CROSS</c>. With none of these to do it is
    /// refused. Null anywhere else, and for a RES that clears the aircraft across that runway.
    /// </summary>
    internal static CommandResult? TryResumeToldToHoldShort(
        AircraftState aircraft,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (OwnBarHeldAt(aircraft) is not { } hold)
        {
            return null;
        }

        bool carriesIt = resume.HoldShorts.Any(target => IsOfBar(aircraft, hold, target));
        bool clearsIt = Names(resume.CrossRunways, hold.HoldShort.TargetName!);
        if (!carriesIt && (clearsIt || !hold.IsToldToHoldShort))
        {
            return null;
        }

        string end = hold.RunwayEndFacing(aircraft, activeRunways);
        ResumeCommand heldShort = carriesIt ? resume : resume with { HoldShorts = [.. resume.HoldShorts, HoldShortTarget.Parse(end)] };
        if (!IsBare(resume))
        {
            return ResumeStayingAtTheBar(aircraft, resume, heldShort, layout, activeRunways);
        }

        string answer = $"holding short of runway {end}, RES does not apply (issue CROSS)";
        return aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition }
            ? ResumeStayingAtTheBar(aircraft, resume, heldShort, layout, activeRunways) with
            {
                Message = answer,
            }
            : new CommandResult(false, answer);
    }

    /// <summary>
    /// A bare <c>RES</c> at the departure bar after a line-up or takeoff clearance was taken back: it ends a HOLD, and is the word without which the
    /// aircraft gets no automatic clearance (<see cref="AircraftGroundOps.AwaitsWordAfterTakeBack"/>). The aircraft stays at the bar. Null anywhere
    /// else, where the bar refuses the RES.
    /// </summary>
    internal static CommandResult? TryResumeAfterTakeBack(
        AircraftState aircraft,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (
            !aircraft.Ground.AwaitsWordAfterTakeBack
            || !IsBare(resume)
            || (aircraft.Phases?.CurrentPhase is not HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway } hold)
        )
        {
            return null;
        }

        string end = hold.RunwayEndFacing(aircraft, activeRunways);
        CommandResult stays = ResumeStayingAtTheBar(
            aircraft,
            resume,
            resume with
            {
                HoldShorts = [HoldShortTarget.Parse(end)],
            },
            layout,
            activeRunways
        );
        return stays.Success ? stays with { Message = $"Resume, holding short of runway {end}" } : stays;
    }

    /// <summary>
    /// <paramref name="resume"/> carrying each hold short <paramref name="behind"/> it in its block that is of the bar the aircraft is held
    /// at. An HS given after a RES that waits is put behind it so, and the RES then stays at the bar with nothing to refuse.
    /// </summary>
    internal static ResumeCommand CarryingHoldShortOfHeldBar(AircraftState aircraft, ResumeCommand resume, IReadOnlyList<HoldShortTarget> behind) =>
        (behind.Count > 0) && (OwnBarHeldAt(aircraft) is { } hold)
            ? resume with
            {
                HoldShorts = [.. resume.HoldShorts, .. behind.Where(target => IsOfBar(aircraft, hold, target))],
            }
            : resume;

    private static bool IsBare(ResumeCommand resume) => (resume.CrossRunways.Count == 0) && (resume.HoldShorts.Count == 0);

    /// <summary>
    /// Applies what <paramref name="resume"/> carries and ends a HOLD, the aircraft staying at its bar, and answers and reads back as
    /// <paramref name="heldShort"/>, the same RES with the hold short of that bar in it. What it carries refused, nothing changes.
    /// </summary>
    private static CommandResult ResumeStayingAtTheBar(
        AircraftState aircraft,
        ResumeCommand resume,
        ResumeCommand heldShort,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        CommandResult applied = TryApplyRouteCrossingsAndHoldShorts(aircraft, layout, resume.CrossRunways, resume.HoldShorts, activeRunways);
        if (!applied.Success)
        {
            return applied;
        }

        ApplyFollowerHoldShorts(aircraft, layout, resume.HoldShorts, activeRunways);
        ReleaseHoldPosition(aircraft);
        EndRouteExpedite(aircraft);
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(heldShort)) with { PilotReadback = ReadbackAs(heldShort) };
    }

    /// <summary>
    /// <c>RES</c> of a HOLD at a runway bar already cleared across, where a RES is no clearance of its own: at the bar a taxi ended at and
    /// at the departure bar. The crossing given before starts. Null anywhere else, and for a RES naming more.
    /// </summary>
    internal static CommandResult? TryResumeAtBarCleared(
        AircraftState aircraft,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        bool isAtSuchABar =
            aircraft.Phases?.CurrentPhase is HoldingShortPhase
            {
                HoldShort: { Reason: HoldShortReason.DestinationRunway } or { EndsNoDestinationRoute: true }
            };
        if (!isAtSuchABar || (CrossingReadbackOnResume(aircraft, resume, layout, activeRunways) is not { } readback))
        {
            return null;
        }

        ReleaseHoldPosition(aircraft);
        EndRouteExpedite(aircraft);
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(resume)) with { PilotReadback = readback };
    }

    /// <summary>
    /// <c>RES</c> at a hold short a RES releases: what it carries is applied (<see cref="TryApplyResumeAtHoldShort"/>), the hold is released
    /// with any HOLD given there, which would keep the crossing at rest, and a route expedite ends, since a RES never carries EXP. A
    /// GIVEWAY carries across the release, as it does across CROSS.
    /// </summary>
    internal static CommandResult ResumeAtHoldShort(
        AircraftState aircraft,
        HoldingShortPhase hold,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        DispatchContext ctx
    )
    {
        // A release onto a follow queued at a controller taxiway point reads back only what was said, as CROSS there does: the follow
        // drives, so the assigned route is not the route ahead.
        bool releasesIntoQueuedFollow = TaxiwayPointFollow(aircraft) is not null;
        HandlerReadback? crossing = CrossingReadbackOnResume(aircraft, resume, layout, ctx.ActiveRunways);
        CommandResult applied = TryApplyResumeAtHoldShort(aircraft, layout, resume, ctx.FindAircraft, ctx.ActiveRunways);
        if (!applied.Success)
        {
            return applied;
        }

        if (BuildEndedFollowsCrossing(aircraft, hold, layout, ctx.ActiveRunways) is { Success: false } noWayAcross)
        {
            return noWayAcross;
        }

        hold.SatisfyClearance(ClearanceType.RunwayCrossing);
        ApplyFollowerHoldShorts(aircraft, layout, resume.HoldShorts, ctx.ActiveRunways);
        ReleaseHoldPosition(aircraft);
        EndRouteExpedite(aircraft);
        var clearance = new ContinuationClearance(
            CanonicalCommandType.Resume,
            RunwaysNamed(resume.CrossRunways, resume.HoldShorts),
            false,
            ctx.ActiveRunways
        );
        return CommandDispatcher.Ok(CommandDescriber.DescribeNatural(resume)) with
        {
            PilotReadback = releasesIntoQueuedFollow
                ? null
                : RouteContinuationReadback(aircraft, aircraft.Ground.AssignedTaxiRoute, hold.HoldShort, clearance, layout) ?? crossing,
        };
    }

    /// <summary>
    /// The crossing of an aircraft whose follow reached <paramref name="hold"/>'s bar already cleared across it and was then ended by a
    /// HOLD: the follow would have built it on leaving, so nothing has (<see cref="PrepareOnwardAfterCrossingRelease"/>). Null where no
    /// crossing is wanting.
    /// </summary>
    private static CommandResult? BuildEndedFollowsCrossing(
        AircraftState aircraft,
        HoldingShortPhase hold,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    ) =>
        hold is { ProtectsARunway: true, IsCrossingCleared: true } && HasEndedFollow(aircraft)
            ? PrepareOnwardAfterCrossingRelease(aircraft, hold, [], layout, activeRunways)
            : null;

    /// <summary>
    /// The readback of a bare <c>RES</c> that ends a HOLD and with it starts the crossing the aircraft was cleared for before, at the bar or
    /// in the crossing already begun: "resume taxi, cross runway one left" (AIM 4-3-18.a.9). Null for a RES that starts none, and one that
    /// names more, which reads back what it names.
    /// </summary>
    internal static HandlerReadback? CrossingReadbackOnResume(
        AircraftState aircraft,
        ResumeCommand resume,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if ((aircraft.Ground.Hold is not { Kind: HoldKind.HoldPosition }) || !IsBare(resume))
        {
            return null;
        }

        string? runway = aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase { ProtectsARunway: true, IsCrossingCleared: true } hold => hold.HoldShort.TargetName,
            CrossingRunwayPhase crossing => crossing.RunwayId,
            _ => null,
        };
        return runway is null ? null : ReadbackAs(resume with { CrossRunways = [RunwayEndAhead(aircraft, runway, layout, activeRunways)] });
    }

    /// <summary>
    /// The readback of a bare <c>CROSS</c> at <paramref name="hold"/>'s runway bar with no taxi route ahead to read on from: no
    /// <paramref name="route"/>, a finished one, or the one a follow a HOLD ended left behind. Null anywhere else.
    /// </summary>
    private static HandlerReadback? BareCrossReadback(
        AircraftState aircraft,
        HoldingShortPhase hold,
        CrossRunwayCommand cross,
        TaxiRoute? route,
        ActiveRunways activeRunways
    ) =>
        hold.ProtectsARunway && (route is null or { IsComplete: true } || HasEndedFollow(aircraft))
            ? ReadbackAs(cross with { RunwayIds = [hold.RunwayEndFacing(aircraft, activeRunways)] })
            : null;

    /// <summary>The one end the pilot names <paramref name="runway"/> by, which may be a pair (<c>01L/19R</c>).</summary>
    private static string RunwayEndAhead(AircraftState aircraft, string runway, AirportGroundLayout? layout, ActiveRunways activeRunways) =>
        runway.Contains('/')
            ? RunwayCrossingEnd.EndFacing(aircraft.Position, runway, ResolvedLayout(aircraft, layout), activeRunways, aircraft.Phases?.AssignedRunway)
            : runway;

    /// <summary>The pilot's readback of <paramref name="command"/>, which says in full what the controller's shorter form meant.</summary>
    private static HandlerReadback? ReadbackAs(ParsedCommand command) =>
        (PhraseologyVerbalizer.VerbalizeTerminal(command) is { } terminal) && (PhraseologyVerbalizer.Verbalize(command) is { } spoken)
            ? new HandlerReadback(CommandDescriber.ToCanonicalType(command), new PilotSpeechText(terminal, spoken))
            : null;

    /// <summary>Whether <paramref name="target"/> is the runway <paramref name="hold"/> holds short of, on the taxiway it holds on.</summary>
    private static bool IsOfBar(AircraftState aircraft, HoldingShortPhase hold, HoldShortTarget target) =>
        IsRunwayTarget(target)
        && HoldShortAnnotator.TargetMatches(hold.HoldShort.TargetName, target.MatchKey)
        && ((target.OnTaxiway is null) || string.Equals(target.OnTaxiway, aircraft.Ground.CurrentTaxiway, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The runway bar the aircraft is held at when one of <paramref name="holdShorts"/> is that runway, its crossing not begun: the HS is
    /// for this bar, whatever the taxi route has ahead. Null on a follow (<see cref="IsHeldOnAFollow"/>), and at a departure bar, which an
    /// HS leaves as it is.
    /// </summary>
    private static HoldingShortPhase? HeldBarAmong(AircraftState aircraft, IReadOnlyList<HoldShortTarget> holdShorts) =>
        !IsHeldOnAFollow(aircraft)
        && (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true } hold)
        && (hold.HoldShort.Reason != HoldShortReason.DestinationRunway)
        && holdShorts.Any(target => IsOfBar(aircraft, hold, target))
            ? hold
            : null;

    /// <summary>
    /// <c>HS</c> of the runway whose bar the aircraft is held at (<see cref="HeldBarAmong"/>): a crossing not begun is taken back. Where
    /// any runway is kept for the next follow (<see cref="KeepsRunwaysForTheNextFollow"/>), this one is too. Null for every other.
    /// </summary>
    private static CommandResult? TryHoldShortAtHeldBar(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (HeldBarAmong(aircraft, [target]) is not { } hold)
        {
            return null;
        }

        if (KeepsRunwaysForTheNextFollow(aircraft))
        {
            aircraft.Ground.HoldShortOfRunway(RunwayIdentifier.Parse(target.Target), lead: null);
        }

        HoldShortAtBar(aircraft, hold, target, layout, activeRunways);
        EndRouteExpedite(aircraft);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>
    /// Makes <paramref name="hold"/> the controller's own hold short, its crossing taken back (<see cref="HoldingShortPhase.HoldShortHere"/>),
    /// and re-arms its bar on the taxi route, unless the route's cursor is past that bar already.
    /// </summary>
    private static void HoldShortAtBar(
        AircraftState aircraft,
        HoldingShortPhase hold,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (aircraft.ActiveOrStoredTaxiRoute is { } route)
        {
            ExplicitHoldShortPlan plan = HoldShortAnnotator.PlanExplicitHoldShort(ResolvedLayout(aircraft, layout), route, target);
            if (plan is { Outcome: ExplicitHoldShortOutcome.ReArm, Existing: { } bar } && (bar.NodeId == hold.HoldShort.NodeId))
            {
                HoldShortAnnotator.ApplyExplicitHoldShort(route, plan, target);
                RecomputeHoldShortPositions(aircraft, ResolvedLayout(aircraft, layout), route, activeRunways);
            }
        }

        hold.HoldShortHere();
    }

    /// <summary>
    /// Applies a combined set of runway-crossing clearances and hold-short targets, the shared core behind both RES and CROSS: those of the
    /// taxi route (<see cref="TryApplyPastTheHeldBar"/>) and, once they are taken, a hold short of the runway whose bar the aircraft is held
    /// at (<see cref="HeldBarAmong"/>), which asks nothing of the route. A refusal changes nothing.
    /// </summary>
    internal static CommandResult TryApplyRouteCrossingsAndHoldShorts(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<string> crossRunways,
        IReadOnlyList<HoldShortTarget> holdShorts,
        ActiveRunways activeRunways
    )
    {
        if (HeldBarAmong(aircraft, holdShorts) is not { } hold)
        {
            return TryApplyPastTheHeldBar(aircraft, layout, crossRunways, holdShorts, activeRunways);
        }

        ILookup<bool, HoldShortTarget> ofTheBar = holdShorts.ToLookup(target => IsOfBar(aircraft, hold, target));
        CommandResult applied = TryApplyPastTheHeldBar(aircraft, layout, crossRunways, [.. ofTheBar[false]], activeRunways);
        if (applied.Success)
        {
            HoldShortAtBar(aircraft, hold, ofTheBar[true].First(), layout, activeRunways);
        }

        return applied;
    }
}

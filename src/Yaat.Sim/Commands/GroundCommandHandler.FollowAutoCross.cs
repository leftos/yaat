using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>What the ground commands to a <c>FOLLOWG</c> follower do with the room's auto-cross and the runways it holds short of.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// <c>FOLLOWG</c> (<see cref="TryFollow"/>), its answer without a hold short auto-cross takes the follow across
    /// (<see cref="WithoutCoveredHoldShort"/>) and naming each hold short given under another lead, which it ends
    /// (<see cref="HandRunwayHoldShortsTo"/>).
    /// </summary>
    internal static CommandResult FollowGround(
        AircraftState aircraft,
        FollowGroundCommand follow,
        AirportGroundLayout? groundLayout,
        DispatchContext ctx
    )
    {
        List<RunwayHoldShort> ended = aircraft.Ground.RunwayHoldShortsOfAnotherLead(follow.TargetCallsign);
        CommandResult followed = WithoutCoveredHoldShort(
            TryFollow(aircraft, follow, groundLayout, ctx.FindAircraft, ctx.ListAircraft, ctx.ActiveRunways),
            aircraft,
            follow,
            ctx
        );
        if (!followed.Success)
        {
            return followed;
        }

        ReleaseHoldAheadOfFollow(aircraft);
        if (ended.Count == 0)
        {
            return followed;
        }

        List<string> names = [.. ended.Select(static held => RunwayIdentifier.ToDisplayDesignator(held.Runway.End1))];
        string runways = names.Count == 1 ? $"runway {names[0]}" : $"runways {string.Join(", ", names.SkipLast(1))} and {names[^1]}";
        return followed with { Message = $"{followed.Message}, hold short of {runways} ended", EndedRunwayHoldShorts = true };
    }

    /// <summary>
    /// A <c>HOLD</c> given at a runway bar a crossing clearance has since released ends with the <c>FOLLOWG</c>, as it does anywhere else:
    /// the bar hands straight over to the follow, which would otherwise stay at rest there.
    /// </summary>
    private static void ReleaseHoldAheadOfFollow(AircraftState aircraft)
    {
        if ((RunwayHoldWithArmedFollow(aircraft) is { IsCrossingCleared: true }) || (FollowBehindCrossingNotBegun(aircraft) is not null))
        {
            ReleaseHoldPosition(aircraft);
        }
    }

    /// <summary>
    /// Ahead of the follow a <c>FOLLOWG</c> of <paramref name="lead"/> starts or arms: the hold shorts given under another lead end, those
    /// of the taxi route and the exit join the list (<see cref="TakeInRunwayHoldShorts"/>), every one left is given under
    /// <paramref name="lead"/> from now on, and the aircraft's way is that follow's (<see cref="AircraftGroundOps.StartFollowWay"/>).
    /// </summary>
    private static void HandRunwayHoldShortsTo(AircraftState aircraft, string lead)
    {
        foreach (RunwayHoldShort ended in aircraft.Ground.RunwayHoldShortsOfAnotherLead(lead))
        {
            EndRunwayHoldShort(aircraft, ended.Runway);
        }

        TakeInRunwayHoldShorts(aircraft);
        aircraft.Ground.StartFollowWay(lead);
    }

    /// <summary>
    /// Ends the hold short of <paramref name="runway"/> with no crossing clearance: it leaves the list, and so that no later
    /// <c>FOLLOWG</c> reads it back, the exit's copy goes and the bar on the taxi route, and the one held at, is an ordinary crossing
    /// bar again, still to be cleared.
    /// </summary>
    private static void EndRunwayHoldShort(AircraftState aircraft, RunwayIdentifier runway)
    {
        aircraft.Ground.LiftRunwayHoldShort(runway);
        aircraft.Phases?.LiftExitHoldShort(runway);
        IEnumerable<HoldShortPoint> bars = RunwayHoldShortsOnRoute(aircraft);
        if (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { } held } && IsControllersRunwayHoldShort(held))
        {
            bars = bars.Append(held);
        }

        foreach (HoldShortPoint bar in bars.Where(bar => !bar.IsCleared && runway.Overlaps(RunwayIdentifier.Parse(bar.TargetName!))).ToList())
        {
            bar.Reason = HoldShortReason.RunwayCrossing;
        }
    }

    /// <summary>A line-up or takeoff clearance ends the follow's way and every runway hold short as it is applied.</summary>
    internal static void EndRunwayHoldShortsForDeparture(ParsedCommand command, AircraftState aircraft, CommandResult? result)
    {
        if ((result is { Success: true }) && (command is LineUpAndWaitCommand or ClearedForTakeoffCommand or ClearedTakeoffPresentCommand))
        {
            aircraft.Ground.EndFollowWay();
        }
    }

    /// <summary>
    /// Ahead of the follow a <c>FOLLOWG</c> starts or arms: the runways the controller told the aircraft to hold short of on its taxi
    /// route, and on its runway exit (<see cref="ExitPreference.HoldShortRunway"/>), join those it holds short of already
    /// (<see cref="AircraftGroundOps.RunwayHoldShorts"/>), since the follow drives neither route. A crossing clearance took off every
    /// copy it lifted (<see cref="LiftCrossedRunwayHoldShorts"/>); one still waiting for the exit to use it outranks the exit's hold.
    /// </summary>
    private static void TakeInRunwayHoldShorts(AircraftState aircraft)
    {
        foreach (HoldShortPoint bar in RunwayHoldShortsOnRoute(aircraft).Where(static bar => !bar.IsCleared))
        {
            aircraft.Ground.HoldShortOfRunway(RunwayIdentifier.Parse(bar.TargetName!), lead: null);
        }

        if (aircraft.Phases is not { RequestedExit.HoldShortRunway: { } held } phases)
        {
            return;
        }

        var runway = RunwayIdentifier.Parse(held);
        if ((phases.PreClearedCrossing is not { } cleared) || !runway.Overlaps(RunwayIdentifier.Parse(cleared)))
        {
            aircraft.Ground.HoldShortOfRunway(runway, lead: null);
        }
    }

    /// <summary>The controller's own runway hold shorts on the aircraft's taxi route, cleared or not.</summary>
    private static IEnumerable<HoldShortPoint> RunwayHoldShortsOnRoute(AircraftState aircraft) =>
        (aircraft.ActiveOrStoredTaxiRoute?.HoldShortPoints ?? []).Where(IsControllersRunwayHoldShort);

    private static bool IsControllersRunwayHoldShort(HoldShortPoint bar) =>
        (bar.Reason == HoldShortReason.ExplicitHoldShort) && HoldingShortPhase.ProtectsRunway(bar);

    /// <summary>
    /// Once a <c>CROSS</c> or a <c>RES</c> was accepted, every copy of the hold short of each runway it cleared goes, so no later
    /// <c>FOLLOWG</c> reads one back: the aircraft's (<see cref="AircraftGroundOps.RunwayHoldShorts"/>), the one on the taxi route a
    /// follower leaves stale, and the runway exit's once the exit is done. A runway the same command holds short of keeps its hold.
    /// </summary>
    internal static void LiftCrossedRunwayHoldShorts(ParsedCommand command, AircraftState aircraft, CommandResult? result)
    {
        if (result is not { Success: true })
        {
            return;
        }

        IReadOnlyList<string> crossed = command switch
        {
            CrossRunwayCommand => result.RunwaysClearedToCross,
            ResumeCommand resume => resume.CrossRunways,
            _ => [],
        };
        List<RunwayIdentifier> held = [.. HoldShortsOf(command).Where(IsRunwayTarget).Select(static target => RunwayIdentifier.Parse(target.Target))];
        foreach (RunwayIdentifier runway in crossed.Where(IsRunwayName).Select(RunwayIdentifier.Parse))
        {
            if (!held.Exists(runway.Overlaps))
            {
                LiftRunwayHoldShort(aircraft, runway);
            }
        }
    }

    private static void LiftRunwayHoldShort(AircraftState aircraft, RunwayIdentifier runway)
    {
        aircraft.Ground.LiftRunwayHoldShort(runway);

        // The command clears the bars of a route the aircraft drives; on a follow's way, its follow ended by a HOLD or not, the route
        // is a stale one the command left alone.
        if (aircraft.Ground.IsOnFollowWay)
        {
            foreach (HoldShortPoint bar in RunwayHoldShortsOnRoute(aircraft).Where(bar => runway.Overlaps(RunwayIdentifier.Parse(bar.TargetName!))))
            {
                bar.IsCleared = true;
            }
        }

        // The exit still needs its hold short to find its way to that runway; it goes as the crossing is used (PhaseList).
        if (aircraft.Phases is { CurrentPhase: not (LandingPhase or RunwayExitPhase) } phases)
        {
            phases.LiftExitHoldShort(runway);
        }
    }

    /// <summary>
    /// The one rule for an <c>HS</c> of a runway to a follower, given alone, chained or carried in another command: taken for any runway
    /// of the airport, whether or not the way known now meets it, since the lead decides the way. Refused only for a runway the airport
    /// has not, and one the aircraft has entered. Null when it is taken.
    /// </summary>
    private static CommandResult? RunwayHoldShortRefusal(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout layout)
    {
        var runway = RunwayIdentifier.Parse(target.Target);
        if (!HasRunway(layout, runway))
        {
            return NoMatchOnEitherRoute(target);
        }

        bool entered =
            (FollowOf(aircraft) is { } follow) && !WaitsToCross(aircraft, runway)
                ? follow.HasEnteredRunway(aircraft, layout, runway)
                : (HasBegunCrossing(aircraft, runway) || FollowingPhase.IsInsideRunway(aircraft, layout, runway));
        return entered ? AlreadyEnteredFailure(target) : null;
    }

    /// <summary>
    /// Whether the aircraft is still in the hold at a bar of <paramref name="runway"/> with its crossing queued and not begun: the
    /// follow behind that crossing has the runway down as driven already (<see cref="FollowBehindCrossing"/>), so where the aircraft
    /// stands says whether it has entered.
    /// </summary>
    private static bool WaitsToCross(AircraftState aircraft, RunwayIdentifier runway) =>
        (HoldAtBarOf(aircraft, runway) is not null)
        && (aircraft.Phases is { } phases)
        && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) is CrossingRunwayPhase);

    private static HoldingShortPhase? HoldAtBarOf(AircraftState aircraft, RunwayIdentifier runway) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true, HoldShort.TargetName: { } held } hold)
        && runway.Overlaps(RunwayIdentifier.Parse(held))
            ? hold
            : null;

    /// <summary>
    /// An <c>HS</c> of <paramref name="runway"/> taken for the follow <paramref name="follow"/>, its current one or the one queued
    /// (<see cref="FollowingPhase.HoldShortOfRunway"/>). Held at that runway's bar, the aircraft loses a crossing of it not used yet:
    /// the hold waits for a new clearance and the follow is right behind it again, no crossing between them.
    /// </summary>
    internal static void HoldFollowShortOf(AircraftState aircraft, FollowingPhase follow, RunwayIdentifier runway)
    {
        if (WaitsToCross(aircraft, runway))
        {
            aircraft.Phases!.ReplaceUpcoming([follow]);
        }

        HoldAtBarOf(aircraft, runway)?.WithdrawCrossing();
        follow.HoldShortOfRunway(aircraft, runway);
    }

    private static bool HasRunway(AirportGroundLayout layout, RunwayIdentifier runway) =>
        RunwayOccupancy.AirportRunways(layout.AirportId).Any(info => info.Id.Overlaps(runway))
        || layout.Nodes.Values.Any(node => (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } id) && id.Overlaps(runway));

    /// <summary>Whether a starting follow can take an <c>HS</c> of <paramref name="target"/> (<see cref="RunwayHoldShortRefusal"/>).</summary>
    internal static bool CanHoldFollowShortOf(AircraftState aircraft, HoldShortTarget target, DispatchContext ctx) =>
        IsRunwayTarget(target)
        && (ResolvedLayout(aircraft, ctx.GroundLayout) is { } layout)
        && (RunwayHoldShortRefusal(aircraft, target, layout) is null);

    /// <summary>
    /// Why a follower's runway hold shorts carried in RES or CROSS are refused, by the rule a plain HS is judged by
    /// (<see cref="RunwayHoldShortRefusal"/>): the first refused answers for all. Null when none is, and for any aircraft whose way is
    /// not a follow's (<see cref="AircraftGroundOps.IsOnFollowWay"/>).
    /// </summary>
    private static CommandResult? FollowerRunwayHoldShortRefusal(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<HoldShortTarget> holdShorts
    ) =>
        aircraft.Ground.IsOnFollowWay && (ResolvedLayout(aircraft, layout) is { } resolved)
            ? holdShorts
                .Where(IsRunwayTarget)
                .Select(target => RunwayHoldShortRefusal(aircraft, target, resolved))
                .FirstOrDefault(static refusal => refusal is not null)
            : null;

    /// <summary>
    /// Why a plain HS to a follower is refused, judged with nothing applied (<see cref="TryFollowerHoldShort"/>): a runway by
    /// <see cref="RunwayHoldShortRefusal"/>; a taxiway or spot neither its follow route nor its assigned route reaches. With no follow
    /// route planned yet and no assigned route the follow keeps such a target for the route it plans, as it keeps one carried in CROSS
    /// or RES. Null when the HS is accepted.
    /// </summary>
    private static CommandResult? PlainHoldShortRefusal(
        AircraftState aircraft,
        FollowingPhase follow,
        HoldShortTarget target,
        AirportGroundLayout layout
    )
    {
        if (IsRunwayTarget(target))
        {
            return RunwayHoldShortRefusal(aircraft, target, layout);
        }

        TaxiRoute? assigned = aircraft.ActiveOrStoredTaxiRoute;
        bool noRoute = (follow.FollowRoute is null) && (assigned is null);
        return (noRoute || Reaches(layout, follow.FollowRoute, target) || Reaches(layout, assigned, target)) ? null : NoMatchOnEitherRoute(target);
    }

    /// <summary>
    /// <c>HS</c> to an aircraft that follows nobody now and is not answered on a taxi route: on its way off the runway
    /// (<see cref="TryHoldShortWithExit"/>), or kept for the next follow (<see cref="TryHoldShortForTheNextFollow"/>). Null for every
    /// other.
    /// </summary>
    private static CommandResult? TryHoldShortOffRoute(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    ) => TryHoldShortWithExit(aircraft, target, groundLayout) ?? TryHoldShortForTheNextFollow(aircraft, target, groundLayout, activeRunways);

    /// <summary>
    /// <c>HS</c> to an aircraft that follows nobody now. A runway, given while the aircraft's way is still a follow's or at rest with no
    /// taxi route (<see cref="KeepsRunwaysForTheNextFollow"/>), is kept for the next <c>FOLLOWG</c>, by the rule a follower's is taken
    /// by (<see cref="RunwayHoldShortRefusal"/>). A taxiway or spot with no taxi route is read back in the stationary holds alone, the
    /// aircraft staying put. Null for every other, which its taxi route answers, or the want of one.
    /// </summary>
    private static CommandResult? TryHoldShortForTheNextFollow(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    )
    {
        if (!IsRunwayTarget(target))
        {
            return (aircraft.ActiveOrStoredTaxiRoute is null) && StationaryHolds.IsHolding(aircraft.Phases?.CurrentPhase)
                ? HoldShortReadback(target, unable: false)
                : null;
        }

        if (!KeepsRunwaysForTheNextFollow(aircraft))
        {
            return null;
        }

        AirportGroundLayout? layout = ResolvedLayout(aircraft, groundLayout);
        if ((layout is not null) && (RunwayHoldShortRefusal(aircraft, target, layout) is { } refused))
        {
            return refused;
        }

        bool unable = KeepForTheNextFollow(aircraft, target, layout, activeRunways);
        EndRouteExpedite(aircraft);
        return HoldShortReadback(target, unable);
    }

    /// <summary>
    /// Whether an <c>HS</c> of a runway is for the next <c>FOLLOWG</c>: the aircraft's way is a follow's
    /// (<see cref="AircraftGroundOps.IsOnFollowWay"/>), whatever its phase and whatever route it has, or it is at rest with no taxi
    /// route.
    /// </summary>
    private static bool KeepsRunwaysForTheNextFollow(AircraftState aircraft)
    {
        Phase? phase = aircraft.Phases?.CurrentPhase;
        return aircraft.Ground.IsOnFollowWay
            || ((aircraft.ActiveOrStoredTaxiRoute is null) && (StationaryHolds.IsHolding(phase) || (phase is HoldingShortPhase)));
    }

    /// <summary>
    /// Keeps the runway <paramref name="target"/> names on the aircraft (<see cref="AircraftGroundOps.RunwayHoldShorts"/>), and arms its
    /// bar on the taxi route where that reaches it: the aircraft may be driving the route, its lead gone, and the bar is then the
    /// controller's, which no change of the auto-cross mode releases. Held at that runway's bar it loses a crossing not used yet
    /// (<see cref="TakeBackCrossing"/>). Whether it can no longer brake for the bar.
    /// </summary>
    private static bool KeepForTheNextFollow(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? layout, ActiveRunways activeRunways)
    {
        HoldShortArming arming = layout is null ? default : ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        NotifyTaxiHoldShortsChanged(aircraft);
        var runway = RunwayIdentifier.Parse(target.Target);
        TakeBackCrossing(aircraft, runway);
        aircraft.Ground.HoldShortOfRunway(runway, lead: null);
        return arming.Unable;
    }

    /// <summary>
    /// The runways a CROSS or RES that succeeded told an aircraft to hold short of, when its way is a follow's but no follow is left
    /// to hand them to: each is kept as a plain HS of it is (<see cref="KeepForTheNextFollow"/>). Nothing for any other aircraft,
    /// whose taxi route has them.
    /// </summary>
    private static void KeepCarriedForTheNextFollow(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<HoldShortTarget> holdShorts,
        ActiveRunways activeRunways
    )
    {
        if (!aircraft.Ground.IsOnFollowWay)
        {
            return;
        }

        foreach (HoldShortTarget target in holdShorts.Where(IsRunwayTarget))
        {
            KeepForTheNextFollow(aircraft, target, ResolvedLayout(aircraft, layout), activeRunways);
        }
    }

    /// <summary>
    /// The answer to a <c>FOLLOWG</c>: at a runway bar auto-cross takes the follow across, <paramref name="followed"/> without its hold
    /// short, the bar marked as auto-cross's so the pilot reads none back either; anywhere else as it is.
    /// </summary>
    private static CommandResult WithoutCoveredHoldShort(
        CommandResult followed,
        AircraftState aircraft,
        FollowGroundCommand follow,
        DispatchContext ctx
    )
    {
        if (
            !followed.Success
            || (RunwayHoldWithArmedFollow(aircraft) is not { } hold)
            || (HoldingShortPhase.CrossingBarRunway(hold.HoldShort) is not { } runway)
            || !IsFollowCoveredAcross(aircraft, runway, ctx)
        )
        {
            return followed;
        }

        hold.MarkClearedByAutoCross();
        return followed with { Message = $"Follow {follow.TargetCallsign}" };
    }

    /// <summary>
    /// The runway hold a <c>FOLLOWG</c> just armed its follow behind (<see cref="RunwayHoldWithArmedFollow"/>), when the pilot reads the
    /// hold short back with it; null too at a bar auto-cross takes the follow across.
    /// </summary>
    internal static HoldingShortPhase? UncoveredArmedFollowHold(AircraftState aircraft) =>
        RunwayHoldWithArmedFollow(aircraft) is { HoldShort.ClearedByAutoCross: false } hold ? hold : null;

    /// <summary>Whether the room's auto-cross takes the aircraft's follow, current or queued, across <paramref name="runway"/>.</summary>
    internal static bool IsFollowCoveredAcross(AircraftState aircraft, RunwayIdentifier runway, DispatchContext ctx) =>
        (FollowOf(aircraft) is not null)
        && (ResolvedLayout(aircraft, ctx.GroundLayout) is { } layout)
        && FollowingPhase.IsCoveredByAutoCross(aircraft.Ground, runway, ctx.AutoCrossRunwayMode, ctx.ActiveRunways.For(layout.AirportId));

    /// <summary>
    /// Whether <paramref name="bar"/> holds an aircraft on a follow's way, its follow ended by a <c>HOLD</c> or not, short of a runway its
    /// controller gave an <c>HS</c> of: only the controller lifts it.
    /// </summary>
    internal static bool IsHeldByHoldShortOnFollow(AircraftState aircraft, HoldShortPoint bar) =>
        aircraft.Ground.IsOnFollowWay && (HoldingShortPhase.CrossingBarRunway(bar) is { } runway) && aircraft.Ground.IsToldToHoldShortOf(runway);

    /// <summary>
    /// Ahead of a command carrying hold shorts to a rolling follower: a runway auto-cross covers whose bar the follower can no longer
    /// brake for is one it is committed across, so it joins the crossing clearance, and the hold short of it is answered as one given
    /// too late after a <c>CROSS</c> is (<see cref="ContinuesAcross"/>).
    /// </summary>
    internal static void CommitUnmakeableCoveredRunways(ParsedCommand command, AircraftState aircraft, DispatchContext ctx)
    {
        if ((aircraft.Phases?.CurrentPhase is not FollowingPhase follow) || (ResolvedLayout(aircraft, ctx.GroundLayout) is not { } layout))
        {
            return;
        }

        foreach (HoldShortTarget target in HoldShortsOf(command).Where(IsRunwayTarget))
        {
            var runway = RunwayIdentifier.Parse(target.Target);
            if (
                IsFollowCoveredAcross(aircraft, runway, ctx)
                && !FollowingPhase.IsOwnDepartureRunway(CommandDispatcher.BuildMinimalContext(aircraft, ctx.ActiveRunways, layout), runway)
                && ArmOnRoute(aircraft, follow.FollowRoute, target, layout, ctx.ActiveRunways).Unable
            )
            {
                follow.ClearToCross(runway);
            }
        }
    }

    private static IReadOnlyList<HoldShortTarget> HoldShortsOf(ParsedCommand command) =>
        command switch
        {
            HoldShortCommand holdShort => [holdShort.Target],
            CrossRunwayCommand cross => cross.HoldShorts,
            ResumeCommand resume => resume.HoldShorts,
            _ => [],
        };
}

/// <summary>What a <c>FOLLOWG</c>'s result says of the runway hold shorts it ended.</summary>
public partial record CommandResult
{
    /// <summary>
    /// It ended a hold short given under another lead, which <see cref="Message"/> names: news the controller is told even where the
    /// command's own answer is not shown.
    /// </summary>
    internal bool EndedRunwayHoldShorts { get; init; }
}

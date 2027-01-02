using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>
/// A <c>HOLD</c> at a runway bar against the <c>CROSS</c>, <c>RES</c> and <c>HS</c> given there: the newest instruction counts.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// <c>HOLD</c> (<see cref="TryHoldPosition"/>). It takes back the line-up and takeoff clearances given before it that the aircraft has
    /// not begun to use (<see cref="CommandDispatcher.TakeBackForHold"/>). Once it holds the aircraft, what still waits to apply and was given
    /// before it is marked so (<see cref="MarkGivenBeforeHold"/>).
    /// </summary>
    internal static CommandResult HoldPosition(AircraftState aircraft, DispatchContext ctx)
    {
        CommandResult result = TryHoldPosition(aircraft, ctx.ActiveRunways);
        if (result.Success)
        {
            CommandDispatcher.TakeBackForHold(aircraft, ctx);
        }

        if (result.Success && (aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition }))
        {
            MarkGivenBeforeHold(aircraft, ctx);
        }

        return result;
    }

    /// <summary>
    /// Marks every deferral and every queued block given before the <c>HOLD</c> just applied, so a <c>CROSS</c> among them does not end
    /// it as it comes due. The blocks of the HOLD's own transmission, and of a later one, are newer than it. A HOLD that waited itself
    /// finds those set aside while it fires in <see cref="DispatchContext.DeferralsSetAside"/>, and marks the ones given before it.
    /// </summary>
    private static void MarkGivenBeforeHold(AircraftState aircraft, DispatchContext ctx)
    {
        IEnumerable<DeferredDispatch> setAside = ctx.DeferralsSetAside.SelectMany(pool => pool);
        foreach (DeferredDispatch waiting in aircraft.DeferredDispatches.Concat(setAside.Where(waiting => IsSetAsideBeforeHold(waiting, ctx))))
        {
            waiting.GivenBeforeHold = true;
        }

        foreach (CommandBlock queued in aircraft.Queue.Blocks.Where(block => !block.IsApplied && IsQueuedBeforeHold(block, ctx)))
        {
            queued.GivenBeforeHold = true;
        }
    }

    /// <summary>
    /// Whether a deferral set aside while the <c>HOLD</c> fires was given before it; every other one of the aircraft was.
    /// </summary>
    internal static bool IsSetAsideBeforeHold(DeferredDispatch waiting, DispatchContext ctx) =>
        (waiting.GivenInTransmission ?? 0) < ctx.GivenTransmissionId;

    internal static bool IsQueuedBeforeHold(CommandBlock block, DispatchContext ctx) => block.TransmissionId < ctx.TransmissionId;

    /// <summary>The <c>HOLD</c> standing that was given after what <paramref name="ctx"/> dispatches; null when none was.</summary>
    internal static HoldDirective? HoldNewerThan(AircraftState aircraft, DispatchContext ctx) =>
        ctx.GivenBeforeHold && (aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition } hold) ? hold : null;

    /// <summary>
    /// A RES that releases a runway hold short clears a HOLD held at it, as <see cref="TryResumeTaxi"/> clears one for an immobile
    /// aircraft, and so does a CROSS newer than the HOLD (<see cref="TryCrossRunway"/>): without it the released crossing never
    /// starts. A line-up or takeoff clearance clears one wherever it is given, or the aircraft would obey it after the flight.
    /// Only a <see cref="HoldKind.HoldPosition"/> goes; a GIVEWAY carries across the release, and no directive is left alone.
    /// </summary>
    internal static void ReleaseHoldPosition(AircraftState aircraft)
    {
        if (aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition })
        {
            aircraft.Ground.Hold = null;
        }
    }

    /// <summary>
    /// A <c>CROSS</c> newer than any <c>HOLD</c> standing (<see cref="TryCrossKeepingHold"/>): one that releases the runway bar the
    /// aircraft is held at, is for the runway whose crossing it has begun, or starts the crossing from where it stands ends that HOLD.
    /// A CROSS of another runway, or of a taxiway, leaves it.
    /// </summary>
    internal static CommandResult TryCrossRunway(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        bool isForTheRunwayHeldAt = IsForTheRunwayHeldAt(aircraft, cross);
        bool stands = aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingInPositionPhase;
        CommandResult result = TryCrossKeepingHold(aircraft, cross, layout, findAircraft, activeRunways);
        // Farther from the bar than its length it taxis there first (StartTaxiToCrossing).
        bool startedFromStand = stands && (aircraft.Phases?.CurrentPhase is CrossingRunwayPhase or TaxiingPhase);
        if (result.Success && (isForTheRunwayHeldAt || startedFromStand))
        {
            ReleaseHoldPosition(aircraft);
        }

        return result;
    }

    /// <summary>
    /// A <c>CROSS</c> with any <c>HOLD</c> left standing, as one given before that HOLD is taken. With the follow ended by a HOLD a
    /// second runway is refused (<see cref="SecondRunwayRefusal"/>), and a crossing stopped by a HOLD takes the CROSS that is for it
    /// (<see cref="TryCrossTheCrossingBegun"/>).
    /// </summary>
    internal static CommandResult TryCrossKeepingHold(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        if (SecondRunwayRefusal(aircraft, cross.RunwayIds) is { } refusal)
        {
            return refusal;
        }

        CrossingRunwayPhase? waiting = IsForTheRunwayHeldAt(aircraft, cross) ? CrossingNotUsed(aircraft) : null;
        CommandResult result =
            TryCrossTheCrossingBegun(aircraft, cross, layout, activeRunways)
            ?? TryCrossMarkingExpedites(aircraft, cross, layout, findAircraft, activeRunways);
        if (result.Success && cross.Expedite)
        {
            // Built before this CROSS, the crossing does not read the mark the CROSS left on its bar.
            waiting?.SetExpedited(true);
        }

        return result;
    }

    private static bool IsBare(CrossRunwayCommand cross) => (cross.RunwayIds.Count == 0) && (cross.HoldShorts.Count == 0);

    /// <summary>
    /// Whether <paramref name="cross"/> is for the runway the aircraft is held at: it releases the runway bar it holds at, or names, or
    /// being bare means, the runway whose crossing it is in.
    /// </summary>
    private static bool IsForTheRunwayHeldAt(AircraftState aircraft, CrossRunwayCommand cross) =>
        aircraft.Phases?.CurrentPhase switch
        {
            HoldingShortPhase { ProtectsARunway: true } hold => CrossReleasesHold(hold, cross),
            CrossingRunwayPhase { RunwayId: { } runway } => IsBare(cross) || Names(cross.RunwayIds, runway),
            _ => false,
        };

    private static bool Names(IReadOnlyList<string> named, string runway) => named.Any(name => HoldShortAnnotator.TargetMatches(runway, name));

    /// <summary>
    /// Whether <paramref name="cross"/> releases the hold <paramref name="holdPhase"/> holds the aircraft at: a bare CROSS, or
    /// one naming the held bar's runway. False when the aircraft is not holding short.
    /// </summary>
    private static bool CrossReleasesHold(HoldingShortPhase? holdPhase, CrossRunwayCommand cross) =>
        (holdPhase is not null) && (IsBare(cross) || cross.RunwayIds.Any(r => HoldShortAnnotator.TargetMatches(holdPhase.HoldShort.TargetName, r)));

    /// <summary>The crossing a HOLD stopped once it had begun; null when the aircraft is in none, or in one no HOLD stands in.</summary>
    private static CrossingRunwayPhase? CrossingStopped(AircraftState aircraft) =>
        aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition } ? aircraft.Phases?.CurrentPhase as CrossingRunwayPhase : null;

    /// <summary>The crossing a CROSS finds built already: queued right behind the hold the aircraft is in, or stopped by a HOLD.</summary>
    private static CrossingRunwayPhase? CrossingNotUsed(AircraftState aircraft) =>
        aircraft.Phases is { CurrentPhase: HoldingShortPhase } phases
            ? phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) as CrossingRunwayPhase
            : CrossingStopped(aircraft);

    /// <summary>The runway whose crossing a HOLD stopped, which a bare <c>CROSS</c> there is for; null for every other aircraft.</summary>
    internal static string? RunwayOfCrossingStopped(AircraftState aircraft) => CrossingStopped(aircraft)?.RunwayId;

    /// <summary>
    /// A <c>CROSS</c> for the crossing a HOLD stopped (<see cref="CrossingStopped"/>), bare or naming that runway alone: it has its way
    /// already, and a bare one is never for the next bar. Null for any other, and for one naming the runway to an aircraft whose own
    /// taxi route has a bar of it, which the route answers.
    /// </summary>
    private static CommandResult? TryCrossTheCrossingBegun(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (RunwayOfCrossingStopped(aircraft) is not { } runway)
        {
            return null;
        }

        if (IsBare(cross))
        {
            string echo = DescribeHoldShortRelease(aircraft, runway, ResolvedLayout(aircraft, layout), activeRunways);
            string end = RunwayEndAhead(aircraft, runway, layout, activeRunways);
            return CommandDispatcher.Ok(cross.Expedite ? echo + CommandDescriber.WithoutDelaySuffix : echo) with
            {
                PilotReadback = ReadbackAs(cross with { RunwayIds = [end] }),
            };
        }

        bool namesItAlone = (cross.HoldShorts.Count == 0) && (cross.RunwayIds.Count == 1) && Names(cross.RunwayIds, runway);
        if (!namesItAlone || RouteOfItsOwnCrosses(aircraft, runway))
        {
            return null;
        }

        return WithExpediteEcho(cross, CommandDispatcher.Ok(CrossEcho(cross.RunwayIds[0])));
    }

    private static bool RouteOfItsOwnCrosses(AircraftState aircraft, string runway) =>
        !HasEndedFollow(aircraft)
        && (aircraft.ActiveOrStoredTaxiRoute is { IsComplete: false } route)
        && route.HoldShortPoints.Exists(bar => (bar.TargetName is { } name) && RunwayIdentifier.Parse(name).Overlaps(RunwayIdentifier.Parse(runway)));

    /// <summary>
    /// Whether a <c>HOLD</c> ended the aircraft's follow (<see cref="BreakOffGroundFollow"/>) and nothing else comes after what it is in
    /// now: it has no way of its own, whatever taxi route the follow left behind.
    /// </summary>
    private static bool HasEndedFollow(AircraftState aircraft) =>
        aircraft.Phases is { CurrentPhase: not null } phases && (phases.Phases[^1] is HoldingInPositionPhase { EndsBrokenOffFollow: true });

    /// <summary>
    /// The runway an aircraft whose follow a HOLD ended (<see cref="HasEndedFollow"/>) is held at or crossing, the one it may still be
    /// told to cross; null for any other aircraft, and for one at rest elsewhere.
    /// </summary>
    private static string? OnlyRunwayAhead(AircraftState aircraft) =>
        !HasEndedFollow(aircraft)
            ? null
            : aircraft.Phases?.CurrentPhase switch
            {
                HoldingShortPhase { ProtectsARunway: true } hold => hold.HoldShort.TargetName,
                CrossingRunwayPhase crossing => crossing.RunwayId,
                _ => null,
            };

    /// <summary>
    /// A <c>FOLLOWG</c> at a runway bar cleared across under a <c>HOLD</c>, its follow <paramref name="armed"/> just queued behind
    /// <paramref name="hold"/>: the clearance not used yet stands, so its crossing goes in front of the follow, which would otherwise
    /// stop at that bar again. False, with nothing changed, at a bar not cleared, under no HOLD, or with no way across.
    /// </summary>
    private static bool TryKeepCrossingUnderHold(
        AircraftState aircraft,
        HoldingShortPhase hold,
        FollowingPhase armed,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    ) =>
        hold.IsCrossingCleared
        && (aircraft.Ground.Hold is { Kind: HoldKind.HoldPosition })
        && (ResolvedLayout(aircraft, layout) is { } resolved)
        && TryPrepareCrossingIntoArmedFollow(aircraft, hold, armed, [], resolved, activeRunways).Success;

    /// <summary>
    /// The refusal of a CROSS or RES naming a runway beyond the one the aircraft is held at or crossing, once a HOLD has ended its
    /// follow: it has no route to reach another by. Null when no such runway is among <paramref name="runways"/>, and for any other
    /// aircraft.
    /// </summary>
    private static CommandResult? SecondRunwayRefusal(AircraftState aircraft, IReadOnlyList<string> runways) =>
        (OnlyRunwayAhead(aircraft) is { } only) && runways.Any(runway => IsRunwayName(runway) && !HoldShortAnnotator.TargetMatches(only, runway))
            ? RefuseResumeAfterBreakOff(aircraft)
            : null;

    /// <summary>
    /// What a CROSS or RES carrying <paramref name="crossRunways"/> and <paramref name="holdShorts"/> finds on the way of an aircraft
    /// whose follow a HOLD ended (<see cref="OnlyRunwayAhead"/>): a second runway is refused (<see cref="SecondRunwayRefusal"/>), and
    /// its own runway with runway hold shorts it can honour asks nothing of the taxi route the follow left. Null for the rest, which the route
    /// answers.
    /// </summary>
    private static CommandResult? TryApplyToEndedFollow(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        IReadOnlyList<string> crossRunways,
        IReadOnlyList<HoldShortTarget> holdShorts
    )
    {
        if (OnlyRunwayAhead(aircraft) is null)
        {
            return null;
        }

        return SecondRunwayRefusal(aircraft, crossRunways)
            ?? FollowerRunwayHoldShortRefusal(aircraft, layout, holdShorts)
            ?? (crossRunways.All(IsRunwayName) && holdShorts.All(IsRunwayTarget) ? CommandDispatcher.Ok("") : null);
    }

    /// <summary>
    /// Whether the crossing a clearance releases comes without one being built: a taxi route in progress that is the aircraft's own has
    /// it, or it is queued already. The route a follow left behind is no way of an aircraft whose follow a HOLD ended
    /// (<see cref="HasEndedFollow"/>), whose crossing went with the follow.
    /// </summary>
    private static bool HasItsCrossingAhead(AircraftState aircraft, PhaseList phases) =>
        ((aircraft.Ground.AssignedTaxiRoute is { IsComplete: false }) && !HasEndedFollow(aircraft))
        || phases.Phases.Skip(phases.CurrentIndex + 1).Any(static p => p is CrossingRunwayPhase);

    /// <summary>A CROSS on the way it is for: the follow's behind a crossing not begun, else as <see cref="TryCrossRunwayCore"/> finds it.</summary>
    private static CommandResult TryCrossForTheWay(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    ) =>
        TryCrossWaitingForTheLead(aircraft, cross, layout, findAircraft, activeRunways)
        ?? TryCrossRunwayCore(aircraft, cross, layout, findAircraft, activeRunways);

    /// <summary>
    /// The phases across a runway in place of a taxi route: <paramref name="crossing"/>, then holding in position, which stays the end
    /// of the follow a HOLD broke off where it was that before, so a later RES there is refused as ever.
    /// </summary>
    private static List<Phase> CrossingThenHold(AircraftState aircraft, CrossingRunwayPhase crossing) =>
        [crossing, HasEndedFollow(aircraft) ? HoldingInPositionPhase.AfterFollowBreakOff() : new HoldingInPositionPhase()];

    /// <summary>
    /// A runway <c>HS</c> kept for the next follow, given at that runway's bar with a crossing of it not used: the hold waits for a new
    /// clearance, and the crossing built for an aircraft whose follow a HOLD ended goes, its end in position staying.
    /// </summary>
    private static void TakeBackCrossing(AircraftState aircraft, RunwayIdentifier runway)
    {
        if (HoldAtBarOf(aircraft, runway) is not { IsCrossingCleared: true } hold)
        {
            return;
        }

        if (WaitsToCross(aircraft, runway) && HasEndedFollow(aircraft))
        {
            PhaseList phases = aircraft.Phases!;
            phases.ReplaceUpcoming([.. phases.Phases.Skip(phases.CurrentIndex + 2)]);
        }

        hold.WithdrawCrossing();
    }

    /// <summary>Whether the aircraft is in its crossing of <paramref name="runway"/>, its nose over the line yet or not.</summary>
    private static bool HasBegunCrossing(AircraftState aircraft, RunwayIdentifier runway) =>
        (aircraft.Phases?.CurrentPhase is CrossingRunwayPhase { RunwayId: { } crossed }) && runway.Overlaps(RunwayIdentifier.Parse(crossed));

    /// <summary>
    /// The follow behind a crossing cleared and not begun, of an aircraft still in the hold at the bar: another runway it is cleared
    /// across is that follow's. Null for any other.
    /// </summary>
    private static FollowingPhase? FollowBehindCrossingNotBegun(AircraftState aircraft) =>
        aircraft.Phases is { CurrentPhase: HoldingShortPhase { ProtectsARunway: true } } phases
        && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) is CrossingRunwayPhase)
            ? phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 2) as FollowingPhase
            : null;

    /// <summary>
    /// A <c>CROSS</c> to a follower waiting at a bar it is cleared across (<see cref="FollowBehindCrossingNotBegun"/>): the other runways
    /// named join its follow's clearance (<see cref="JudgeBehindCrossing"/>), the crossing built already stays the only one, and the
    /// hold shorts are the follow's. Null for any other aircraft, a bare CROSS and one naming a taxiway.
    /// </summary>
    private static CommandResult? TryCrossWaitingForTheLead(
        AircraftState aircraft,
        CrossRunwayCommand cross,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft,
        ActiveRunways activeRunways
    )
    {
        if (JudgeBehindCrossing(aircraft, cross.RunwayIds, layout, findAircraft) is not { } judged)
        {
            return null;
        }

        if ((judged.Refusal ?? FollowerRunwayHoldShortRefusal(aircraft, layout, cross.HoldShorts)) is { } refused)
        {
            return refused;
        }

        PreClearOnFollow(judged.Follow, RunwaysBeyondTheBar(aircraft, cross.RunwayIds));
        ApplyFollowerHoldShorts(aircraft, layout, cross.HoldShorts, activeRunways);
        return CommandDispatcher.Ok(FollowerCrossEcho(cross));
    }

    /// <summary>
    /// <c>RES CROSS</c> at a bar to the follower <see cref="TryCrossWaitingForTheLead"/> serves, judged and pre-cleared the same. Null for
    /// any other.
    /// </summary>
    private static CommandResult? TryResumeWaitingForTheLead(
        AircraftState aircraft,
        AirportGroundLayout? layout,
        ResumeCommand resume,
        Func<string, AircraftState?>? findAircraft
    )
    {
        if (JudgeBehindCrossing(aircraft, resume.CrossRunways, layout, findAircraft) is not { } judged)
        {
            return null;
        }

        return judged.Refusal
            ?? FollowerRunwayHoldShortRefusal(aircraft, layout, resume.HoldShorts)
            ?? PreClearOnFollow(judged.Follow, RunwaysBeyondTheBar(aircraft, resume.CrossRunways));
    }

    /// <summary>
    /// Judges the runways a CROSS or RES names to a follower with a crossing not begun, nothing applied: one beyond the bar that its way
    /// (<see cref="WayBehind"/>) does not cross refuses them all; with no way to read they are taken. The follow they are for, and the
    /// refusal or none; null when it is no such follower, or the command names no runway, or a taxiway.
    /// </summary>
    private static (FollowingPhase Follow, CommandResult? Refusal)? JudgeBehindCrossing(
        AircraftState aircraft,
        IReadOnlyList<string> runways,
        AirportGroundLayout? layout,
        Func<string, AircraftState?>? findAircraft
    )
    {
        if ((runways.Count == 0) || !runways.All(IsRunwayName) || (FollowBehindCrossingNotBegun(aircraft) is not { } follow))
        {
            return null;
        }

        IReadOnlyList<DirectionalEdge>? way =
            (ResolvedLayout(aircraft, layout) is { } resolved) && (findAircraft?.Invoke(follow.TargetCallsign) is { } lead)
                ? WayBehind(aircraft, lead, resolved, static () => [])
                : null;
        string? offRoute = way is null
            ? null
            : RunwaysBeyondTheBar(aircraft, runways)
                .FirstOrDefault(runway => !FollowRoutePlanner.PathCrossesRunway(way, RunwayIdentifier.Parse(runway)));
        return (follow, offRoute is null ? null : RunwayNotOnRoute(aircraft, offRoute, follow));
    }

    /// <summary>The <paramref name="runways"/> other than the one whose bar the aircraft holds at.</summary>
    private static List<string> RunwaysBeyondTheBar(AircraftState aircraft, IReadOnlyList<string> runways)
    {
        string? held = (aircraft.Phases?.CurrentPhase as HoldingShortPhase)?.HoldShort.TargetName;
        return [.. runways.Where(runway => !HoldShortAnnotator.TargetMatches(held, runway))];
    }
}

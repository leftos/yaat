using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;

namespace Yaat.Sim.Pilot;

/// <summary>
/// Who an accepted instruction came from, for <see cref="MonitoringCall.ClearWhenAddressed"/>: the issuing position (null when
/// the connection has none), whether a human issued it, the student's position, and the roster and SOP inputs that say which
/// position answers the pilot's calls.
/// </summary>
public readonly record struct MonitorAddress(
    TrackOwner? Issuer,
    bool IsHuman,
    TrackOwner? StudentPosition,
    PilotContactRoster Roster,
    InitialContactEligibilityContext Eligibility
)
{
    /// <summary>The address of an instruction issued as <paramref name="identity"/> in <paramref name="scenario"/>.</summary>
    public static MonitorAddress From(SimScenarioState? scenario, TrackOwner? identity, bool isHuman) =>
        new(
            identity,
            isHuman,
            scenario?.StudentPosition,
            scenario?.PilotContacts ?? PilotContactRoster.Empty,
            new InitialContactEligibilityContext(
                scenario?.StudentPosition,
                scenario?.StudentPositionType,
                scenario?.ArtccId,
                scenario?.PrimaryAirportId,
                scenario?.InitialContactTransfers ?? InitialContactTransferCatalog.Empty
            )
        );
}

/// <summary>
/// The ground calls a pilot withholds while it monitors a position after a MON (<see cref="AircraftState.MonitoringUntilAddressed"/>,
/// FAA 7110.65 §2-1-17.e): the initial call-up, the ready-for-departure call at the hold line, the lined-up call and an
/// arrival's taxi-in request. Read-backs are never withheld. A withheld call is made once the mark clears, whatever clears it.
/// A call to the student on a position other than the monitored one is made aloud as usual: a pilot monitoring an AI ground still
/// asks the delivery student for its clearance. Any other call whose answering position, or whose monitored position, is
/// AI-staffed is made without a word, so its request is still recorded and the AI still serves the aircraft. A pilot left
/// unaddressed at the hold line or clear of the runway makes that one call after <see cref="UnpromptedCallDelaySeconds"/>;
/// the mark stays, so it says nothing more. The mark is cleared by the
/// next CT, FCA or MON, whenever the aircraft leaves the ground (but for a helicopter's air taxi), and by any instruction to
/// the pilot accepted from the monitored position or from the position that answers for it (<see cref="ClearWhenAddressed"/>).
/// </summary>
public static class MonitoringCall
{
    /// <summary>How long a monitoring pilot waits unaddressed, from the moment its call was first withheld, before it calls.</summary>
    public const double UnpromptedCallDelaySeconds = 180.0;

    /// <summary>
    /// Makes the site's call through <paramref name="makeCall"/> unless the monitoring mark withholds it, and returns whether it was
    /// made. Not monitoring: the call is made. <paramref name="answering"/> (the position the site calls) is the student on a
    /// position other than the monitored one: the call is made aloud as usual. Else <paramref name="answering"/> or the monitored position
    /// AI-staffed: the call is made and its transmissions dropped, keeping the request it records. Otherwise withheld, unless
    /// <paramref name="makesUnpromptedCall"/> and the pilot has waited <see cref="UnpromptedCallDelaySeconds"/> since this call was
    /// first withheld (the wait starts now when it was not).
    /// </summary>
    public static bool Make(PhaseContext ctx, PilotAnsweringPosition? answering, bool makesUnpromptedCall, Func<bool> makeCall)
    {
        AircraftState aircraft = ctx.Aircraft;
        if (aircraft.MonitoringUntilAddressed is not { } monitored)
        {
            return MakeOnceUnmarked(aircraft, makeCall);
        }

        if (CallsTheStudentElsewhere(ctx, monitored, answering))
        {
            return makeCall();
        }

        if ((answering?.Agent == PilotAnsweringAgent.ControllerAi) || IsAiStaffed(ctx.PilotContacts, monitored))
        {
            return MakeSilently(aircraft, makeCall);
        }

        aircraft.MonitorWithheldCallAtSeconds ??= ctx.ScenarioElapsedSeconds;
        return makesUnpromptedCall && UnpromptedCallIsDue(aircraft, ctx.ScenarioElapsedSeconds) && makeCall();
    }

    /// <summary>
    /// The call with no mark set. A call withheld under a mark that has since cleared waits while an accepted instruction is still
    /// inside its reaction delay (a deferral with <see cref="DeferredDispatch.IsReactionDelay"/>): the instruction that cleared the
    /// mark has not applied yet and may answer the call (a takeoff clearance, a line up and wait). Once made, nothing is withheld.
    /// </summary>
    private static bool MakeOnceUnmarked(AircraftState aircraft, Func<bool> makeCall)
    {
        if (aircraft.MonitorWithheldCallAtSeconds is null)
        {
            return makeCall();
        }

        if (aircraft.DeferredDispatches.Exists(deferred => deferred.IsReactionDelay))
        {
            return false;
        }

        bool made = makeCall();
        if (made)
        {
            aircraft.MonitorWithheldCallAtSeconds = null;
        }

        return made;
    }

    /// <summary>
    /// Clears the monitoring mark when an accepted compound that speaks to the pilot comes from the monitored position or from the
    /// position that answers the pilot's calls for it: that position has addressed the pilot. An instructor action (WARP, DEL, a
    /// forced heading, ...) is no transmission and clears nothing, and a compound carrying a MON leaves the mark to the MON. A
    /// human instruction with no issuing position is the student's position's, and with no student position it clears any mark.
    /// </summary>
    public static void ClearWhenAddressed(AircraftState aircraft, CompoundCommand compound, MonitorAddress from)
    {
        if ((aircraft.MonitoringUntilAddressed is { } monitored) && SpeaksToThePilot(compound) && IsAddressedBy(aircraft, monitored, from))
        {
            aircraft.StopMonitoring();
        }
    }

    private static bool IsAddressedBy(AircraftState aircraft, TrackOwner monitored, MonitorAddress from)
    {
        TrackOwner? issuer = from.Issuer ?? (from.IsHuman ? from.StudentPosition : null);
        if (issuer is null)
        {
            return from.IsHuman;
        }

        return issuer.IsSamePositionByCallsign(monitored) || AnswersFor(aircraft, monitored, issuer, from);
    }

    /// <summary>Whether <paramref name="issuer"/> is the position that answers the pilot's calls of the monitored position's type.</summary>
    private static bool AnswersFor(AircraftState aircraft, TrackOwner monitored, TrackOwner issuer, MonitorAddress from) =>
        (AnsweringFor(aircraft, monitored, from.Roster, from.Eligibility)?.Owner is { } owner) && owner.IsSamePositionByCallsign(issuer);

    /// <summary>The position that answers the pilot's calls of the monitored position's type; null when none does or the type is unknown.</summary>
    private static PilotAnsweringPosition? AnsweringFor(
        AircraftState aircraft,
        TrackOwner monitored,
        PilotContactRoster roster,
        InitialContactEligibilityContext eligibility
    ) =>
        (AtcPositionTypeClassifier.Classify(monitored.Callsign) is { } positionType)
            ? roster.ResolveFor(aircraft, positionType, PilotContactRoster.SurfaceAirportOf(aircraft), eligibility, false)
            : null;

    /// <summary>
    /// Whether the site calls the student on a position other than the one the pilot monitors (a pilot monitoring an AI ground asks
    /// the delivery student for its clearance), a call made aloud as usual. The student holding the monitored position, or answering
    /// the pilot's calls for it, is that position.
    /// </summary>
    private static bool CallsTheStudentElsewhere(PhaseContext ctx, TrackOwner monitored, PilotAnsweringPosition? answering) =>
        (answering is { Agent: PilotAnsweringAgent.Student } student)
        && !((student.Owner is { } owner) && owner.IsSamePositionByCallsign(monitored))
        && (AnsweringFor(ctx.Aircraft, monitored, ctx.PilotContacts, ctx.ToEligibilityContext())?.Agent != PilotAnsweringAgent.Student);

    /// <summary>
    /// Whether the compound carries an instruction to the pilot: a command other than a MON, a timing gate or an instructor action
    /// (<see cref="ReactionDelayPolicy.IsInstructorAction"/>). A MON anywhere in it leaves the mark to the MON.
    /// </summary>
    private static bool SpeaksToThePilot(CompoundCommand compound)
    {
        List<ParsedCommand> commands = [.. compound.Blocks.SelectMany(block => block.Commands)];
        return !commands.Exists(command => command is MonitorCommand)
            && commands.Exists(command =>
                (command is not (WaitCommand or WaitDistanceCommand or UnsupportedCommand)) && !ReactionDelayPolicy.IsInstructorAction(command)
            );
    }

    private static bool IsAiStaffed(PilotContactRoster roster, TrackOwner monitored) =>
        roster.Positions.Any(position =>
            (position.Agent == PilotAnsweringAgent.ControllerAi) && (position.Owner is { } owner) && owner.IsSamePositionByCallsign(monitored)
        );

    /// <summary>Whether the withheld call is due: the pilot has waited since the first call was withheld.</summary>
    private static bool UnpromptedCallIsDue(AircraftState aircraft, double nowSeconds) =>
        (aircraft.MonitorWithheldCallAtSeconds is double withheldAt) && (nowSeconds >= withheldAt + UnpromptedCallDelaySeconds);

    /// <summary>
    /// Makes the call and drops its transmissions. The request it records waits for no airing, so it counts as heard at once, also
    /// in place of one still waiting for an earlier line; a call that records none leaves the request as it was.
    /// </summary>
    private static bool MakeSilently(AircraftState aircraft, Func<bool> makeCall)
    {
        int queuedBefore = aircraft.PendingPilotTransmissions.Count;
        PilotPendingRequest? before = aircraft.PendingPilotRequest;
        bool made = makeCall();
        aircraft.PendingPilotTransmissions.RemoveRange(queuedBefore, aircraft.PendingPilotTransmissions.Count - queuedBefore);
        if ((aircraft.PendingPilotRequest is { } recorded) && !ReferenceEquals(recorded, before))
        {
            recorded.AwaitingAir = false;
        }

        return made;
    }
}

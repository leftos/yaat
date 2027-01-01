using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation.Actions;

/// <summary>
/// The Sim bodies of the <see cref="ArmTable"/> rows. Each takes the resolved <see cref="ArmContext"/>, mutates
/// engine state, notifies the host's consumers, and returns the controller-facing result. Nothing here reads
/// <see cref="RunProfile"/>: what differs between run kinds is the host a body notifies and the draws it finds baked.
/// </summary>
internal static class ActionArms
{
    private static readonly ILogger Log = SimLog.CreateLogger("ActionArms");

    /// <summary>
    /// An aircraft an arm put into the world: the engine's spawn hooks first (what a spawn queues — its PDC — is
    /// engine state every run kind carries), then the host's tail, which broadcasts the callsign before it.
    /// </summary>
    private static void HandOverSpawn(ArmContext ctx, AircraftState aircraft)
    {
        ctx.Engine.AfterAircraftSpawned(aircraft);
        ctx.Host.OnAircraftSpawned(aircraft);
    }

    /// <summary>
    /// The aviation arm: every instruction to an aircraft that <see cref="CommandDispatcher"/> owns, plus the
    /// <c>SAY</c> queries. Reaction-delayed when the policy says so (a baked delay always wins), else dispatched;
    /// either way followed by <see cref="SimulationEngine.ApplyPostDispatch"/>, so read-backs, the "unable" response,
    /// the frequency gates, contact registration and evaluator scoring are sim state on every run kind. A landing
    /// clearance caches the arrival airport's ground layout for the rollout, and a destination change (<c>APT</c>) is
    /// a flight-plan amendment the host reprints the strip for.
    /// </summary>
    public static CommandResult Aviation(ArmContext ctx)
    {
        SimulationEngine engine = ctx.Engine;
        AircraftState aircraft = ctx.Aircraft!;
        if (!TryReadLine(ctx, aircraft, out CompoundCommand? compound, out CommandResult? unread))
        {
            return unread;
        }

        if (TryRefuseNotOnFrequency(ctx, compound, out CommandResult refused))
        {
            return refused;
        }

        DispatchOrigin origin = ctx.Origin;
        bool aiOrigin = origin == DispatchOrigin.ControllerAi;
        SimScenarioState? scenario = engine.Scenario;
        double? delay = scenario is null
            ? null
            : ReactionDelayPolicy.Decide(scenario, engine.World, aircraft, compound, ctx.Input.Baked?.ReactionDelaySeconds);

        // Before the dispatch: a pattern entry or approach clearance replaces the boundary hold this reads, and the
        // read-backs the aircraft already has pending are what the post-dispatch step compares against to arm the
        // frequency's read-back gate for this instruction's read-back alone.
        PreDispatchCapture capture = PreDispatchCapture.BeforeDispatch(aircraft, ctx.IssuedByStudent) with
        {
            AiPositionId = AiConnectionId.TryParse(ctx.Input.ConnectionId, out string positionId) ? positionId : null,
        };
        List<DeferredDispatch> pendingAiPushes = PendingAiPushesOf(aircraft);
        CommandResult result;
        if (delay is double seconds)
        {
            // Baked whether the command is refused below or deferred, so a replay reads the same delay and reaches the
            // same issue-time verdict.
            ctx.ReactionDelaySeconds = seconds;
            result = IssueDelayed(ctx, compound, seconds);
        }
        else
        {
            result = CommandDispatcher.DispatchCompound(
                compound,
                aircraft,
                // The issuer's identity rides a deferral this line creates (WAIT 30; TRACK), so its payload acts as the issuer.
                engine.BuildDispatchContext(
                    aircraft,
                    isScenarioScripted: aiOrigin,
                    isControllerAi: aiOrigin,
                    facilityHint: ctx.Identity?.FacilityId
                ) with
                {
                    ActingAs = ctx.Identity,
                }
            );
        }

        if (result.Success)
        {
            AfterAcceptedCommand(ctx, compound, delay, pendingAiPushes);
        }

        engine.ApplyPostDispatch(aircraft, compound, result, origin, capture);
        return result;
    }

    /// <summary>
    /// The post-success side of <see cref="Aviation"/>: the layout a landing clearance caches, the strip a destination change
    /// reprints, the surface membership a warp or set-down moves, the overtakes an instructor verb takes, the monitoring a MON
    /// left that the monitored position's instruction ends, and the pending AI pushbacks a newer pushback replaces or an AI hold
    /// position withdraws.
    /// </summary>
    private static void AfterAcceptedCommand(ArmContext ctx, CompoundCommand compound, double? delay, IReadOnlyList<DeferredDispatch> pendingAiPushes)
    {
        AircraftState aircraft = ctx.Aircraft!;
        SimulationEngine engine = ctx.Engine;
        // After CTL: the arrival airport's ground layout for the runway exit after landing. ResolveGroundLayout
        // falls back to the assigned runway / airport context, so a VFR aircraft with no filed destination still
        // gets a layout.
        if ((aircraft.Phases?.LandingClearance is not null) || (aircraft.Pattern.PendingLandingClearance is not null))
        {
            SimulationEngine.DropLayoutOfAnotherField(aircraft);
            aircraft.Ground.Layout ??= engine.ResolveGroundLayout(aircraft);
        }

        if (compound.Blocks.Any(block => block.Commands.Any(command => command is ChangeDestinationCommand)))
        {
            // The reprint draws an id; the router bakes what it reports onto the record, so a replay reprints
            // under it instead of minting a second copy.
            ctx.StripId = ctx.Engine.ReprintDepartureStripAfterAmendment(aircraft.Callsign, ctx.Input.Baked?.StripId);
            engine.MarkTdlsItemsChanged(aircraft.Callsign);
        }

        // A warp (WARP, WARPG), a forced altitude (FA) or a set-down moves the aircraft at once, paused or not, and the
        // CRC displays read the membership while paused. On every run kind, so a replay holds what the live run did.
        engine.EvaluateSurfaceMembership(aircraft);
        OvertakePendingReactions(aircraft, compound, delay);
        // An accepted instruction from the position the pilot monitors after a MON is that position addressing the pilot.
        bool isHuman = ctx.Origin != DispatchOrigin.ControllerAi;
        MonitoringCall.ClearWhenAddressed(aircraft, compound, MonitorAddress.From(engine.Scenario, ctx.Identity, isHuman));
        RemoveSupersededAiPushes(ctx, compound, pendingAiPushes);
    }

    /// <summary>
    /// The pending AI pushback deferrals an accepted command supersedes: an accepted pushback from any origin replaces them,
    /// and an accepted AI hold position withdraws them; RPO-issued deferrals are never touched. A refused command never
    /// reaches here, and the caller's snapshot predates this dispatch so the deferral it just added is never among them.
    /// </summary>
    private static void RemoveSupersededAiPushes(ArmContext ctx, CompoundCommand compound, IReadOnlyList<DeferredDispatch> pendingAiPushes)
    {
        if (pendingAiPushes.Count == 0)
        {
            return;
        }

        if (HoldsPush(compound))
        {
            ReplacePendingAiPushes(ctx.Aircraft!, pendingAiPushes, compound.SourceText ?? "");
        }
        else if ((ctx.Origin == DispatchOrigin.ControllerAi) && HoldsHoldPosition(compound))
        {
            WithdrawPendingAiPushes(ctx, pendingAiPushes);
        }
    }

    private static void ReplacePendingAiPushes(AircraftState aircraft, IReadOnlyList<DeferredDispatch> pendingAiPushes, string newPush)
    {
        foreach (DeferredDispatch old in pendingAiPushes)
        {
            if (aircraft.DeferredDispatches.Remove(old))
            {
                Log.PendingAiPushReplaced(aircraft.Callsign, old.SourceText ?? "", newPush);
            }
        }
    }

    private static void WithdrawPendingAiPushes(ArmContext ctx, IReadOnlyList<DeferredDispatch> pendingAiPushes)
    {
        AircraftState aircraft = ctx.Aircraft!;
        bool removed = false;
        foreach (DeferredDispatch old in pendingAiPushes)
        {
            if (aircraft.DeferredDispatches.Remove(old))
            {
                Log.PendingAiPushWithdrawn(aircraft.Callsign, old.SourceText ?? "");
                removed = true;
            }
        }

        // The pushback request the withdrawn push satisfied goes back to asking and gets the STBY response's standby state and
        // follow-up through the same path; only an AI's hold position withdraws, an RPO's typed HP leaves the request as it was.
        if (
            removed
            && (
                aircraft.PendingPilotRequest is
                { Kind: PilotPendingRequestKind.Pushback, ResponseState: PilotPendingRequestResponseState.Satisfied } request
            )
        )
        {
            request.ResponseState = PilotPendingRequestResponseState.None;
            PilotRequestTracker.ApplyControllerResponse(
                aircraft,
                new CompoundCommand([new ParsedBlock(null, [new AcknowledgePilotContactCommand()])]),
                ctx.Engine.Scenario?.ElapsedSeconds ?? 0
            );
        }
    }

    private static List<DeferredDispatch> PendingAiPushesOf(AircraftState aircraft) => [.. aircraft.DeferredDispatches.Where(IsPendingAiPush)];

    /// <summary>Whether <paramref name="deferred"/> is an AI-issued reaction-delayed pushback still waiting to fire.</summary>
    internal static bool IsPendingAiPush(DeferredDispatch deferred) =>
        deferred.IsReactionDelay && deferred.IsScenarioScripted && HoldsPush(deferred.Payload);

    /// <summary>Whether <paramref name="compound"/> carries a pushback (<c>PUSH</c>, <c>PUSHM</c> or <c>PUSHP</c>).</summary>
    internal static bool HoldsPush(CompoundCommand compound) => compound.Blocks.Exists(block => block.Commands.Exists(IsPushCommand));

    private static bool IsPushCommand(ParsedCommand command) => command is PushbackCommand or PushbackMultiCommand or PushbackPastCommand;

    private static bool HoldsHoldPosition(CompoundCommand compound) =>
        compound.Blocks.Exists(block => block.Commands.Exists(command => command is HoldPositionCommand));

    /// <summary>
    /// Parses an aviation line, whose flown-route aliases that are picked on sending the router has picked; those of a part that
    /// waits are kept for it, and a filed-route alias, which has no reader here, is refused.
    /// </summary>
    private static bool TryReadLine(
        ArmContext ctx,
        AircraftState aircraft,
        [NotNullWhen(true)] out CompoundCommand? compound,
        [NotNullWhen(false)] out CommandResult? refusal
    )
    {
        compound = null;
        refusal = null;
        ParseResult<CompoundCommand> parse = CommandParser.ParseCompound(
            ctx.Remainder,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.ForKeptText(aircraft.FlightPlan) with
            {
                ChecksNavaidCapability = ctx.ChecksNavaidCapability,
            }
        );
        compound = parse.Value;
        if (compound is null)
        {
            refusal = new CommandResult(false, $"Failed to parse command: {ctx.Remainder} — {parse.Reason}");
            return false;
        }

        return true;
    }

    /// <summary>
    /// After an accepted compound an instructor verb kept undelayed: it has taken effect ahead of the commands still inside their
    /// reaction delay, so those lose their part on its axes when they fire (<see cref="CommandDispatcher.OvertakeAtOnce"/>).
    /// </summary>
    private static void OvertakePendingReactions(AircraftState aircraft, CompoundCommand compound, double? delay)
    {
        if ((delay is null) && ReactionDelayPolicy.ContainsInstructorAction(compound))
        {
            CommandDispatcher.OvertakeAtOnce(aircraft, compound);
        }
    }

    /// <summary>
    /// Issues a reaction-delayed compound: judged now (<see cref="CommandDispatcher.JudgeAtIssue"/>, which follows the immediate
    /// dispatch's routing and context), so a command its checks would refuse is refused when it is issued, with the immediate
    /// refusal's result, rather than acknowledged and then reported as "[Deferred] could not apply"; an accepted one supersedes
    /// what its undelayed dispatch would (<see cref="CommandDispatcher.SupersedeAtIssue"/>) and is then deferred. The go-around
    /// fold's refusal alone qualifies besides the dry run's, being a pure function of the typed block; every other refusal (the
    /// takeoff-clearance fold, a carried crossing, which read aircraft state such as the held-short taxiway) is judged when the
    /// deferral fires. That deferral fires under the deferred context against the state the delay leaves, so its fire-time check
    /// stays the backstop. Nothing is refused while an earlier reaction deferral pending on the aircraft carries a command that
    /// sets state the new command's dry run reads: an in-sight report (RFIS, RFISF, RTIS, RTISF), the forced follow or visual
    /// clearance that asserts one (FOLLOWF, CVAF), an IFR pattern entry (which grants the field in sight), an expected approach or
    /// a new destination. Their effect is not on the aircraft yet, so the new command is deferred behind them and judged when it
    /// fires.
    /// </summary>
    private static CommandResult IssueDelayed(ArmContext ctx, CompoundCommand compound, double seconds)
    {
        AircraftState aircraft = ctx.Aircraft!;
        bool aiOrigin = ctx.Origin == DispatchOrigin.ControllerAi;
        DispatchContext dispatchContext = ctx.Engine.BuildDispatchContext(
            aircraft,
            isScenarioScripted: aiOrigin,
            isControllerAi: aiOrigin,
            facilityHint: ctx.Identity?.FacilityId
        );
        bool earlierPrerequisitePends = aircraft.DeferredDispatches.Exists(PendsADryRunPrecondition);
        IssueJudgement judgement = CommandDispatcher.JudgeAtIssue(compound, aircraft, dispatchContext, earlierPrerequisitePends);
        if (judgement.Refusal is { } refusal)
        {
            return refusal;
        }

        CommandDispatcher.SupersedeAtIssue(aircraft, compound, judgement.Superseded, dispatchContext with { ActingAs = ctx.Identity });
        CommandResult accepted = DeferAccepted(ctx, compound, seconds, dispatchContext.FacilityHint);
        return ControllerAi.Host.DelayedRelease.WithReadback(accepted, compound, aircraft, dispatchContext);
    }

    /// <summary>
    /// A pending reaction deferral that will still dispatch a command that sets a dry run's precondition, after what an instructor
    /// verb has cut from it (<see cref="CommandDispatcher.CutOvertaken"/>).
    /// </summary>
    private static bool PendsADryRunPrecondition(DeferredDispatch deferred) =>
        (deferred.IsReactionDelay)
        && CommandDispatcher.CutOvertaken(deferred).Payload.Blocks.Exists(block => block.Commands.Exists(SetsADryRunPrecondition));

    /// <summary>
    /// The commands whose effect a later command's dry run reads before the effect reaches the aircraft: an in-sight report
    /// field or traffic, plain or forced; the forced follow or visual clearance that asserts one; an IFR pattern entry, which
    /// grants the field in sight; and an expected approach or a new destination.
    /// </summary>
    private static bool SetsADryRunPrecondition(ParsedCommand command) =>
        CommandDescriber.ToCanonicalType(command)
            is CanonicalCommandType.ReportFieldInSight
                or CanonicalCommandType.ReportFieldInSightForced
                or CanonicalCommandType.ReportTrafficInSight
                or CanonicalCommandType.ReportTrafficInSightForced
                or CanonicalCommandType.FollowForce
                or CanonicalCommandType.ClearedVisualApproachForce
                or CanonicalCommandType.EnterLeftDownwind
                or CanonicalCommandType.EnterRightDownwind
                or CanonicalCommandType.EnterLeftCrosswind
                or CanonicalCommandType.EnterRightCrosswind
                or CanonicalCommandType.EnterLeftBase
                or CanonicalCommandType.EnterRightBase
                or CanonicalCommandType.EnterFinal
                or CanonicalCommandType.ExpectApproach
                or CanonicalCommandType.ChangeDestination;

    /// <summary>Defers an accepted compound for the pilot's reaction delay, with its facility hint, and answers "Pilot complying in Ns".</summary>
    private static CommandResult DeferAccepted(ArmContext ctx, CompoundCommand compound, double seconds, string? facilityHint)
    {
        SimulationEngine.DeferForReaction(ctx.Aircraft!, compound, seconds, ctx.Origin, facilityHint);
        // In solo training mode the student is the pilot's only audience: showing the exact sampled delay would
        // reveal how long the aircraft will take to comply. The pilot's read-back is the acknowledgement.
        return (ctx.Engine.Scenario?.SoloTrainingMode == true)
            ? new CommandResult(true, null)
            : new CommandResult(true, $"Pilot complying in {(int)Math.Round(seconds)}s");
    }

    /// <summary>
    /// In solo training, a student instruction to a pilot tuned to another position is not heard: when any command in
    /// the compound is one the pilot must hear (<see cref="CompoundPolicy.IsRadioInstruction"/>), nothing applies, no
    /// read-back or "unable" is queued, and the instructor gets a warning naming the position the pilot is on. The
    /// refusal carries no message, so the host prints no error line of its own. "The student" is the host's issue-time
    /// verdict (<see cref="ArmContext.IssuedByStudent"/>, replayed from the record): a null or false verdict, an RPO room
    /// and a solo room with no student position are untouched; a student instruction never retunes the pilot.
    /// </summary>
    private static bool TryRefuseNotOnFrequency(ArmContext ctx, CompoundCommand compound, out CommandResult refused)
    {
        refused = new CommandResult(false, null);
        AircraftState aircraft = ctx.Aircraft!;
        if (
            (ctx.IssuedByStudent != true)
            || (ctx.Engine.Scenario is not { SoloTrainingMode: true, StudentPosition: { } student })
            || (!aircraft.IsTunedAwayFrom(student))
            || (!compound.Blocks.Any(block => block.Commands.Any(CompoundPolicy.IsRadioInstruction)))
        )
        {
            return false;
        }

        WarnNotOnFrequency(ctx, aircraft);
        return true;
    }

    /// <summary>
    /// The refusal's warning, queued as a terminal entry so it follows the refused command: the host flushes terminal
    /// entries after the command's echo, paused or not, rather than at the next tick's drain.
    /// </summary>
    private static void WarnNotOnFrequency(ArmContext ctx, AircraftState aircraft) =>
        ctx.Engine.EmitTerminal("Warning", aircraft.Callsign, PilotRepeat.NotOnFrequencyMessage(aircraft));

    /// <summary>
    /// <c>SHOWAT</c> / <c>SHOWCOND</c>: the aircraft's pending conditionals with live countdowns, handed to the host
    /// for the issuing connection alone. A query — never recorded, no state effect.
    /// </summary>
    public static CommandResult ShowQueued(ArmContext ctx)
    {
        List<string> lines = ConditionalList.ToLines(ctx.Aircraft!, ctx.Engine.Scenario?.ElapsedSeconds ?? 0);
        if (lines.Count == 0)
        {
            lines.Add("No pending commands");
        }

        ctx.Host.OnQueuedCommandsShown(ctx.Input.ConnectionId, ctx.Input.Callsign, lines);
        return new CommandResult(true, null);
    }

    /// <summary>
    /// <c>FP</c> / <c>VP</c> / <c>DA</c> / <c>REMARKS</c>. A fresh action normalises the typed fields into a flight-plan
    /// amendment (the same normalization the CRC editor uses), applies it through the engine and records the
    /// <see cref="RecordedAmendFlightPlan"/> the state travels in; <c>DA</c> is create-only (<c>DUP NEW ID</c> on an
    /// aircraft that already has a plan). <c>FP</c> and <c>VP</c> are the same
    /// <see cref="CreateFlightPlanCommand"/> under two spellings, told apart by the rules they file, and the
    /// duplicate check keys on those rules: a <em>VFR</em> filing (<c>VP</c>) creates a plan or amends a VFR one but
    /// answers <c>DUP NEW ID</c> over an IFR plan, so a filed IFR clearance is not overwritten by a VFR refile
    /// (VFR-on-top files as IFR rules, so an OTP plan rejects too), while an IFR or OTP filing (<c>FP</c>) creates a
    /// plan or amends whatever is on file — it is the only typed way to edit an IFR plan wholesale. The filing
    /// position becomes the plan's creator, which the STARS auto-track acquires when the aircraft squawks its
    /// assigned code. An action from a recording applies nothing but the creator tag — the amendment recorded
    /// beside it carries the plan, and a re-derivation would put a flight-plan edit through today's
    /// normalization rather than the one live used.
    /// </summary>
    public static CommandResult FlightPlan(ArmContext ctx)
    {
        string callsign = ctx.Input.Callsign;
        SimulationEngine engine = ctx.Engine;
        if (ctx.IsRecorded)
        {
            TagCreator(engine.FindAircraft(callsign), ctx.Identity);
            return new CommandResult(true, null);
        }

        if (!Callsign.IsValid(callsign))
        {
            return new CommandResult(false, "INVALID CALLSIGN");
        }

        AircraftState? aircraft = engine.FindAircraft(callsign);
        if (aircraft is null)
        {
            return ActionRefusals.AircraftNotFound(callsign);
        }

        FlightPlanAmendment amendment;
        switch (ctx.Parsed)
        {
            case SetRemarksCommand remarks:
                amendment = new FlightPlanAmendment(ClearBeaconCode: false, Remarks: remarks.Text);
                break;
            case CreateAbbreviatedFlightPlanCommand abbreviated:
                if (aircraft.FlightPlan.HasFlightPlan)
                {
                    return new CommandResult(false, "DUP NEW ID");
                }

                amendment = FlightPlanNormalization.FromCreateAbbreviatedCommand(abbreviated);
                break;
            case CreateFlightPlanCommand create:
                if (
                    string.Equals(create.FlightRules, "VFR", StringComparison.OrdinalIgnoreCase)
                    && aircraft.FlightPlan.HasFlightPlan
                    && !aircraft.FlightPlan.IsVfr
                )
                {
                    return new CommandResult(false, "DUP NEW ID");
                }

                amendment = FlightPlanNormalization.FromCreateCommand(create);
                break;
            default:
                return ActionRefusals.HostOnly(ctx.Parsed!);
        }

        CommandResult amended = engine.AmendFlightPlan(callsign, amendment);
        if (!amended.Success)
        {
            return amended;
        }

        // The reprint runs before the amendment record is appended so that record carries the id it printed under.
        // That record is the only replay path for this verb: a recorded FP returns at the ctx.IsRecorded guard above,
        // so the arm never reprints again and the id baked onto the command record is never read back. It is baked
        // anyway, through the same channel every creating strip verb uses, so the id the run drew is on the command
        // as well as on the amendment it wrote.
        ctx.StripId = ReprintOrQueueDepartureStrip(ctx, aircraft);
        // The scripted route records nothing: the preset applies again on replay, and the record would apply it twice.
        if (!ctx.IsScripted && (engine.Scenario is { } scenario))
        {
            engine.RecordAction(new RecordedAmendFlightPlan(scenario.ElapsedSeconds, callsign, amendment, ctx.StripId, null));
        }

        string response;
        if (ctx.Parsed is SetRemarksCommand)
        {
            response = "Remarks updated";
        }
        else
        {
            TagCreator(aircraft, ctx.Identity);
            (string? line1, string? line2) = FlightPlanEcho.Build(aircraft, FlightPlanEcho.HasRoute(ctx.Parsed));
            response = $"{line1} {line2}";
        }

        return new CommandResult(true, response);
    }

    /// <summary>
    /// The departure-strip reprint after an amendment: inline for a routed command, under the recorded id on a recording; queued
    /// for the strip-dispatch step on the scripted route (<see cref="ArmContext.IsScripted"/>), which prints it under a derived id
    /// on every run kind, so no id is baked.
    /// </summary>
    private static string? ReprintOrQueueDepartureStrip(ArmContext ctx, AircraftState aircraft)
    {
        if (!ctx.IsScripted)
        {
            return ctx.Engine.ReprintDepartureStripAfterAmendment(aircraft.Callsign, ctx.Input.Baked?.StripId);
        }

        ctx.Engine.QueueDepartureStripReprint(aircraft);
        return null;
    }

    private static void TagCreator(AircraftState? aircraft, TrackOwner? identity)
    {
        if (aircraft is null)
        {
            return;
        }

        // A filed plan arms a new departure, whose airport auto-track an earlier drop did not use up.
        aircraft.Track.AirportAutoTrackConsumed = false;
        if (identity is not null)
        {
            aircraft.FlightPlan.CreatedByOwner = identity;
        }
    }

    /// <summary>
    /// <c>DEL</c>. A live-traffic shadow is hidden rather than deleted (<see cref="SimulationEngine.HideLiveTraffic"/>):
    /// the feed stops spawning it, and the live run records the <see cref="RecordedLiveTrafficRemoval"/> that removes and
    /// hides it on replay. The host tears the shadow down from the room like any other deleted aircraft.
    /// </summary>
    public static CommandResult Delete(ArmContext ctx)
    {
        SimulationEngine engine = ctx.Engine;
        string callsign = ctx.Input.Callsign;
        AircraftState? existing = engine.World.FindAircraft(callsign);
        if (existing is { IsShadow: true })
        {
            engine.HideLiveTraffic(callsign);
            ctx.Host.OnAircraftDeleted(callsign, existing);
            return new CommandResult(true, $"Hid live traffic {callsign}");
        }

        bool queued = engine.Scenario?.DelayedQueue.Any(e => e.Aircraft.State.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)) ?? false;
        if (existing is null && !queued)
        {
            return ActionRefusals.AircraftNotFound(callsign);
        }

        engine.DeleteAircraft(callsign, "DEL");
        ctx.Host.OnAircraftDeleted(callsign, existing);
        return new CommandResult(true, $"Deleted {callsign}");
    }

    /// <summary>
    /// <c>UNASSUME</c>: an aircraft assumed from live traffic goes back to the feed. The same teardown as <c>DEL</c>
    /// minus the two things that would stop the feed re-supplying it — no <see cref="SimScenarioState.SuppressedLiveTraffic"/> entry
    /// and no <see cref="RecordedLiveTrafficRemoval"/> — so the next
    /// <c>ShadowTrafficSync.Sync</c> re-spawns the shadow <b>if the store still tracks the callsign</b>. Whether it
    /// does is deliberately not checked: the store is the live host's, so a guard on it would make the verb succeed
    /// live and fail on replay. The removal is therefore unconditional and the message says what was promised —
    /// released, not restored. Refused for an aircraft that is still a shadow (nothing was assumed) or was never
    /// live traffic.
    /// </summary>
    public static CommandResult Unassume(ArmContext ctx)
    {
        SimulationEngine engine = ctx.Engine;
        string callsign = ctx.Input.Callsign;
        AircraftState? existing = engine.World.FindAircraft(callsign);
        if (existing is null)
        {
            return ActionRefusals.AircraftNotFound(callsign);
        }

        if (existing.IsShadow)
        {
            return new CommandResult(false, $"{callsign} is live traffic already");
        }

        if (!existing.AssumedFromLiveTraffic)
        {
            return new CommandResult(false, $"{callsign} was not assumed from live traffic");
        }

        engine.DeleteAircraft(callsign, "UNASSUME");
        ctx.Host.OnAircraftDeleted(callsign, existing);
        return new CommandResult(true, $"{callsign} released to the live feed — the shadow returns on the next update if the feed still tracks it");
    }

    /// <summary><c>DELAT</c> / <c>DELCOND</c>: one numbered conditional, or every deletable one.</summary>
    public static CommandResult DeleteQueued(ArmContext ctx)
    {
        int? number = ((DeleteQueuedCommand)ctx.Parsed!).BlockNumber;
        ConditionalList.DeleteResult outcome = ConditionalList.Delete(ctx.Aircraft!, number);
        if (!outcome.Success)
        {
            return number is { } outOfRange && outcome.DeletableCount > 0
                ? new CommandResult(false, $"Conditional {outOfRange} out of range (1-{outcome.DeletableCount})")
                : new CommandResult(false, "No pending commands");
        }

        if (number is { } index)
        {
            string description = string.IsNullOrEmpty(outcome.Description) ? $"conditional {index}" : outcome.Description;
            return new CommandResult(true, $"Deleted [{index}] {description}");
        }

        return new CommandResult(true, $"Deleted all {outcome.DeletedCount} conditional(s)");
    }

    /// <summary>An instructor note on the aircraft — never projected to CRC; the next tick's change tracker carries it.</summary>
    public static CommandResult Note(ArmContext ctx)
    {
        AircraftState aircraft = ctx.Aircraft!;
        aircraft.Note = AircraftState.TruncateNote(((NoteCommand)ctx.Parsed!).Text);
        return new CommandResult(true, string.IsNullOrEmpty(aircraft.Note) ? "Note cleared" : "Note updated");
    }

    /// <summary><c>SPAWN</c>: pulls a still-queued delayed spawn into the world now.</summary>
    public static CommandResult SpawnNow(ArmContext ctx)
    {
        string callsign = ctx.Input.Callsign;
        AircraftState? spawned = ctx.Engine.SpawnNow(callsign);
        if (spawned is null)
        {
            return new CommandResult(false, $"No queued spawn for {callsign}");
        }

        HandOverSpawn(ctx, spawned);
        return new CommandResult(true, $"Spawned {callsign}");
    }

    /// <summary><c>SPAWNDELAY</c>: re-times a still-queued delayed spawn.</summary>
    public static CommandResult SpawnDelay(ArmContext ctx)
    {
        string callsign = ctx.Input.Callsign;
        int seconds = ((SpawnDelayCommand)ctx.Parsed!).Seconds;
        return ctx.Engine.SpawnDelay(callsign, seconds)
            ? new CommandResult(true, $"{callsign} spawns in {seconds}s")
            : new CommandResult(false, $"No queued spawn for {callsign}");
    }

    /// <summary>A bare <c>AS {tcp}</c>: the issuing connection acts as that position from now on.</summary>
    public static CommandResult SetActivePosition(ArmContext ctx)
    {
        string connectionId = ctx.Input.ConnectionId;
        if (connectionId.Length == 0)
        {
            return new CommandResult(false, "AS needs an issuing connection to select a position for");
        }

        string tcpCode = ((SetActivePositionCommand)ctx.Parsed!).TcpCode;
        CommandResult result = ctx.Engine.SelectPosition(connectionId, tcpCode);
        if (result.Success && ctx.Engine.PositionSelections.TryGet(connectionId, out TrackOwner? owner))
        {
            // The host keys the position's display config on its real TCP code, which the argument need not be — a
            // position can be named by its callsign (OAK_GND) or callsign@tcp (NCT_APP@1M).
            ctx.Host.OnPositionSelected(connectionId, owner, TrackResolver.AsPrefixCode(owner));
        }

        return result;
    }

    /// <summary>
    /// A STARS track verb under the resolved identity — the one track table (<see cref="TrackEngine.Dispatch"/>), which
    /// is handed the engine's conflict-alert set for its <c>CAACK</c> arm. A handoff or point-out
    /// to an unattended TCP lands on its attended consolidation owner; attendance is the host's answer. The tails a
    /// track verb has beyond the track itself run here on every run kind: a <c>TRACK</c> applies the facility's
    /// scratchpad rules and voids the aircraft's coordination items; an <c>INHCA</c> drops its active conflicts; a
    /// <c>DROP</c> of a ghost lifts the overlay off a real aircraft or deletes a pure phantom.
    /// </summary>
    public static CommandResult Track(ArmContext ctx)
    {
        SimulationEngine engine = ctx.Engine;
        if (engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        AircraftState aircraft = ctx.Aircraft!;
        var redirect = new ConsolidationRedirect(scenario, engine.ConsolidationState, engine.Attendance.IsTcpAttended);
        var track = new TrackDispatchContext(ctx.Identity, scenario, redirect, engine.ConflictAlerts);
        CommandResult result = TrackEngine.Dispatch(ctx.Parsed!, aircraft, track) ?? ActionRefusals.HostOnly(ctx.Parsed!);
        if (!result.Success)
        {
            return result;
        }

        engine.AfterTrackDispatch(ctx.Parsed!, aircraft, scenario);

        switch (ctx.Parsed)
        {
            case TrackAircraftCommand:
                ScratchpadRuleEngine.Apply(aircraft, scenario.ArtccConfig?.GetStarsConfigForFacility(scenario.StudentPosition?.FacilityId ?? ""));
                engine.RemoveCoordinationOnRadarAcquisition(aircraft.Callsign);
                break;
            case CruiseCommand:
                // The filed altitude is a vTDLS header field, and this verb rewrites it without going through
                // AmendFlightPlan — so the PDC is marked here instead.
                engine.MarkTdlsItemsChanged(aircraft.Callsign);
                break;
            case AsdexVerbCommand { Verb: AsdexVerb.Terminate }:
                ctx.Host.OnAsdexTrackTerminated(aircraft.Callsign);
                break;
            case DropTrackCommand when aircraft.Ghost.IsUnsupported:
                DropGhost(ctx, aircraft);
                break;
        }

        return result;
    }

    /// <summary>
    /// The ghost half of a <c>DROP</c>: an overlay on a real aircraft comes off (the aircraft stays, visible to the
    /// tower and surface displays as itself); a pure phantom leaves the world outright — nothing coasts.
    /// </summary>
    private static void DropGhost(ArmContext ctx, AircraftState aircraft)
    {
        if (aircraft.Ghost.Latitude is not null)
        {
            aircraft.Ghost.IsUnsupported = false;
            aircraft.Ghost.IsOverlay = false;
            aircraft.Ghost.Latitude = null;
            aircraft.Ghost.Longitude = null;
            ctx.Host.OnGhostOverlayRemoved(aircraft.Callsign);
            return;
        }

        ctx.Engine.RemoveFromWorld(aircraft.Callsign);
        ctx.Host.OnAircraftDeleted(aircraft.Callsign, lastState: null);
    }

    /// <summary><c>ACCEPTALL</c> / <c>HOALL</c> under the resolved identity.</summary>
    public static CommandResult GlobalTrack(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        return TrackEngine.DispatchGlobal(ctx.Parsed!, ctx.Engine.World, scenario, ctx.Identity);
    }

    /// <summary><c>GHOST</c>: a phantom aircraft (handed to the host as a spawn) or an overlay on an existing one.</summary>
    public static CommandResult GhostTrack(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        if (ctx.Identity is not { } identity)
        {
            return ActionRefusals.NoActivePosition();
        }

        GhostTrackOutcome outcome = TrackEngine.CreateGhostTrack((GhostTrackCommand)ctx.Parsed!, ctx.Engine.World, scenario, identity);
        if (outcome.Created is { } created)
        {
            HandOverSpawn(ctx, created);
        }

        return outcome.Result;
    }

    /// <summary><c>RPOSLOC</c> / <c>RPOSMOVE</c>: park or re-associate the aircraft's datablock under the resolved identity.</summary>
    public static CommandResult Reposition(ArmContext ctx)
    {
        if (ctx.Identity is not { } identity)
        {
            return ActionRefusals.NoActivePosition();
        }

        return ctx.Parsed switch
        {
            RepositionToLocationCommand toLocation => TrackEngine.RepositionToLocation(toLocation, ctx.Engine.World, identity),
            RepositionMoveCommand move => TrackEngine.RepositionMove(move, ctx.Engine.World, identity),
            _ => ActionRefusals.HostOnly(ctx.Parsed!),
        };
    }

    public static CommandResult SquawkAll(ArmContext ctx) => ctx.Engine.SquawkAll(ctx.Parsed!);

    public static CommandResult TaxiAll(ArmContext ctx) => ctx.Engine.TaxiAll((TaxiAllCommand)ctx.Parsed!);

    /// <summary>
    /// <c>AGAINU</c> / <c>AGAINU CS</c>: the pilot is chosen now, from snapshotted state
    /// (<see cref="PilotRepeat.PickUnaddressedTarget"/>), so a replay of the callsign-free record chooses the same one;
    /// the request then takes the addressed say again's dispatch and post-dispatch path (refusals, the controller's airtime
    /// on the frequency), and the result names the pilot.
    /// </summary>
    public static CommandResult SayAgainUnaddressed(ArmContext ctx)
    {
        var command = (SayAgainUnaddressedCommand)ctx.Parsed!;
        SimulationEngine engine = ctx.Engine;
        if (engine.Scenario is not { SoloTrainingMode: true } scenario)
        {
            return PilotRepeat.SoloTrainingOnlyRefusal();
        }

        if (AnswerBlockedPilots(engine, scenario, BlockedCallAnswer.SayAgain) is { } released)
        {
            return released;
        }

        if (PilotRepeat.PickUnaddressedTarget(engine.World, scenario.StudentPosition) is not { } target)
        {
            return new CommandResult(false, "Say again: no pilot has called");
        }

        // The addressed verb, as the aviation arm would dispatch it to the target.
        string addressed = CommandDescriber.DescribeCommand(new SayAgainCommand(command.CallsignOnly));
        CompoundCommand compound = CommandParser
            .ParseCompound(addressed, target.FlightPlan.Route, ctx: FixResolutionContext.From(target.FlightPlan))
            .Value!;
        bool alreadyRequested = target.PendingRepeat || target.PendingRepeatCallsignOnly;
        DispatchOrigin origin = ctx.Origin;
        bool aiOrigin = origin == DispatchOrigin.ControllerAi;
        var capture = PreDispatchCapture.BeforeDispatch(target, ctx.IssuedByStudent);
        CommandResult result = CommandDispatcher.DispatchCompound(
            compound,
            target,
            engine.BuildDispatchContext(target, isScenarioScripted: aiOrigin, isControllerAi: aiOrigin, facilityHint: ctx.Identity?.FacilityId)
        );
        engine.ApplyPostDispatch(target, compound, result, origin, capture);
        if (!result.Success)
        {
            return result;
        }

        // A request already pending keeps the no-op's own text, so the student sees nothing new was asked.
        string message =
            alreadyRequested ? $"{result.Message} ({target.Callsign})"
            : command.CallsignOnly ? $"Say again callsign → {target.Callsign}"
            : $"Say again → {target.Callsign}";
        return result with { Message = message };
    }

    /// <summary>
    /// <c>STBYU</c>: the unaddressed stand by. With blocked calls waiting on the student's frequency every blocked pilot is
    /// held 20-30 s; otherwise the pilot who called (<see cref="PickStandByTarget"/>) is told to stand by
    /// (<see cref="SimulationEngine.StandByUnaddressedCaller"/>), and with no caller it is refused. It never takes the addressed STBY's
    /// dispatch, which establishes communications: a reply without a callsign does not (AIM 3-2-4).
    /// </summary>
    public static CommandResult SayStandByUnaddressed(ArmContext ctx)
    {
        SimulationEngine engine = ctx.Engine;
        if (engine.Scenario is not { SoloTrainingMode: true } scenario)
        {
            return CommandDispatcher.OperatorGuidanceRefusal("STBYU is solo-training only; pilots speak on the frequency only in solo training");
        }

        if (AnswerBlockedPilots(engine, scenario, BlockedCallAnswer.StandBy) is { } held)
        {
            return held;
        }

        if (PickStandByTarget(engine.World, scenario.StudentPosition) is not { } target)
        {
            return new CommandResult(false, "Stand by: no pilot has called");
        }

        return engine.StandByUnaddressedCaller(target, scenario);
    }

    /// <summary>
    /// The pilot an unaddressed stand by answers, among the aircraft still on the student's frequency: the one whose call
    /// awaits a controller response, else the one whose own call (a call-up, request or report, never a read-back) went
    /// out latest, ties to the ordinal-lower callsign, else none. A stand by answers a call (P/CG STAND BY, 7110.65
    /// 2-1-18.d), so a pilot that only read back has not called. Reads snapshotted state only.
    /// </summary>
    private static AircraftState? PickStandByTarget(SimulationWorld world, TrackOwner? studentPosition)
    {
        List<AircraftState> candidates = [.. world.GetSnapshot().Where(a => !a.IsTunedAwayFrom(studentPosition))];
        if (
            (world.DefaultFrequency.AwaitingControllerResponseTo is { } awaited)
            && (candidates.Find(a => string.Equals(a.Callsign, awaited, StringComparison.Ordinal)) is { } awaitedAircraft)
        )
        {
            return awaitedAircraft;
        }

        return candidates
            .Where(a => a.LastPilotTransmission is { Kind: PilotTransmissionKind.Proactive or PilotTransmissionKind.Report })
            .OrderByDescending(a => a.LastPilotTransmission!.AtSeconds)
            .ThenBy(a => a.Callsign, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>
    /// The unaddressed answer to a garble on the student's frequency: with re-calls waiting there, the controller's words
    /// count on the frequency, every blocked pilot is answered (<see cref="SimulationEngine.AnswerBlockedCalls"/>) and the
    /// result names them; null while nothing is blocked. No pilot is asked to repeat: each re-call says its line.
    /// </summary>
    private static CommandResult? AnswerBlockedPilots(SimulationEngine engine, SimScenarioState scenario, BlockedCallAnswer answer)
    {
        if (!engine.World.DefaultFrequency.HasRecalls)
        {
            return null;
        }

        double now = scenario.ElapsedSeconds;
        (string spoken, string label) =
            (answer == BlockedCallAnswer.StandBy) ? ("aircraft calling, stand by", "Stand by") : ("aircraft calling, say again", "Say again");
        engine.World.RecordControllerTransmission(SimulationWorld.DefaultFrequencyKey, now, FrequencyState.EstimateAirtimeSeconds(spoken));
        IReadOnlyList<string> answered = engine.AnswerBlockedCalls(SimulationWorld.DefaultFrequencyKey, null, answer, now);
        return CommandDispatcher.Ok($"{label} → {string.Join(", ", answered)}");
    }

    /// <summary>
    /// <c>ADD</c>. Derived on every run kind from the shared RNG and beacon pool; a recorded action's baked aircraft
    /// is the authority when the derivation disagrees (<see cref="SimulationEngine.AddAircraft"/>). The aircraft that
    /// ended up in the world is baked onto a fresh action's record.
    /// </summary>
    public static CommandResult AddAircraft(ArmContext ctx)
    {
        AddAircraftOutcome outcome = ctx.Engine.AddAircraft(
            ((AddAircraftCommand)ctx.Parsed!).Args,
            ctx.Input.Baked?.SpawnedAircraft,
            ctx.ChecksNavaidCapability
        );
        if (outcome.Aircraft is null)
        {
            return new CommandResult(false, outcome.Error);
        }

        ctx.SpawnedAircraft = outcome.Spawned;
        HandOverSpawn(ctx, outcome.Aircraft);
        return new CommandResult(true, $"Spawned {outcome.Aircraft.Callsign} ({outcome.Aircraft.AircraftType})");
    }

    public static CommandResult HoldForRelease(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        HeldReleaseResult armed = HeldReleaseService.Arm(scenario, ctx.Engine.World, ((HoldForReleaseCommand)ctx.Parsed!).Airport);
        return HeldDeparturesChanged(ctx, armed);
    }

    public static CommandResult DisarmHoldForRelease(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        var command = (DisarmHoldForReleaseCommand)ctx.Parsed!;
        HeldReleaseResult disarmed = HeldReleaseService.Disarm(scenario, ctx.Engine.World, command.Airport, command.IntervalSeconds);
        return HeldDeparturesChanged(ctx, disarmed);
    }

    /// <summary>
    /// <c>ARWY</c>. Replaces one airport's active-runway list whole (<c>NONE</c> clears it), or with no runways only
    /// answers it. The airport is the one named, else the scenario's primary; the runways are checked against the
    /// navigation data here, at fire time, and any refusal leaves the room's runways as they were.
    /// </summary>
    public static CommandResult ActiveRunways(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        var arwy = (ActiveRunwaysCommand)ctx.Parsed!;
        if ((arwy.AirportId is null) && (arwy.RunwayText.Length == 0))
        {
            return new CommandResult(false, "ARWY requires an airport or runways");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        if (!TryResolveActiveRunwayAirport(arwy.AirportId ?? scenario.PrimaryAirportId, navDb, out string? airport, out string? airportError))
        {
            return new CommandResult(false, airportError);
        }

        if (arwy.RunwayText.Length > 0)
        {
            ActiveRunwayParseResult parsed = ActiveRunwayListParser.ParseWithNone(airport, arwy.RunwayText, navDb);
            if (!parsed.IsSuccess)
            {
                return new CommandResult(false, parsed.Error);
            }

            Simulation.ActiveRunways before = scenario.ActiveRunways;
            SetActiveRunways(scenario, airport, parsed.Runways, ctx.IsScripted);
            ctx.Engine.RepickAsdexRunwayConfigurations(before);
            if (scenario.AutoCrossRunwayMode == AutoCrossRunwayMode.InactiveOnly)
            {
                // A runway that became active re-arms its own auto-cleared crossings; one that went inactive is pre-cleared.
                ctx.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(scenario.AutoCrossRunwayMode, scenario.ActiveRunways);
            }

            ctx.Host.OnActiveRunwaysChanged();
        }

        return new CommandResult(true, DescribeActiveRunways(airport, scenario.ActiveRunways.For(airport)));
    }

    // A scenario's timed trigger (scripted) changes the runways in use only; a typed ARWY also changes the list a restart
    // starts on.
    private static void SetActiveRunways(SimScenarioState scenario, string airport, IReadOnlyList<ActiveRunway> runways, bool isScripted)
    {
        scenario.ActiveRunways = scenario.ActiveRunways.With(airport, runways);
        if (!isScripted)
        {
            scenario.ActiveRunwaysWithoutTriggers = scenario.ActiveRunwaysWithoutTriggers.With(airport, runways);
        }
    }

    /// <summary>
    /// The FAA id an <c>ARWY</c> acts on — the airport named, else the scenario's primary — or the refusal: no airport
    /// to fall back on, a token that is not an airport id at all, or one the navigation data does not know.
    /// </summary>
    internal static bool TryResolveActiveRunwayAirport(
        string? named,
        NavigationDatabase navDb,
        [NotNullWhen(true)] out string? airport,
        [NotNullWhen(false)] out string? error
    )
    {
        airport = null;
        error = null;
        if (string.IsNullOrWhiteSpace(named))
        {
            error = "No primary airport; name one: ARWY {airport} {runways}";
            return false;
        }

        string typed = named.Trim().ToUpperInvariant();
        if (!typed.All(char.IsAsciiLetterOrDigit))
        {
            error = $"Not an airport: {typed}";
            return false;
        }

        string normalized = NavigationDatabase.NormalizeAirport(typed);
        if (navDb.GetAirportElevation(normalized) is null)
        {
            error = $"Unknown airport {typed}";
            return false;
        }

        airport = normalized;
        return true;
    }

    private static string DescribeActiveRunways(string airport, IReadOnlyList<ActiveRunway> runways) =>
        runways.Count == 0
            ? $"No active runways at {airport}"
            : $"Active runways at {airport}: {string.Join(' ', runways.Select(runway => runway.ToToken()))}";

    /// <summary>
    /// <c>REL</c>. A fresh release draws its airborne spawn jitter from the live-only jitter RNG and bakes it; a
    /// recorded one reproduces the baked jitter (or the legacy fixed minimum) and draws nothing.
    /// </summary>
    public static CommandResult ReleaseDeparture(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        var release = (ReleaseDepartureCommand)ctx.Parsed!;
        SimulationWorld world = ctx.Engine.World;
        HeldReleaseResult released;
        if (ctx.IsRecorded)
        {
            released = HeldReleaseService.ReplayRelease(
                scenario,
                world,
                release.Target,
                release.IntervalSeconds,
                ctx.Input.Baked!.SpawnJitterSeconds
            );
        }
        else
        {
            released = HeldReleaseService.Release(scenario, world, world.ReleaseJitterRng, release.Target, release.IntervalSeconds);
            ctx.SpawnJitterSeconds = released.SpawnJitterSeconds;
        }

        return HeldDeparturesChanged(ctx, released);
    }

    /// <summary>
    /// <c>CFR</c>. The window is anchored to a wall clock the live run read once and bakes onto the record, so a
    /// replay anchors to the same instant; the window never affects the simulation (issue #230).
    /// </summary>
    public static CommandResult Cfr(ArmContext ctx)
    {
        var cfr = (CfrDepartureCommand)ctx.Parsed!;
        AircraftState aircraft = ctx.Aircraft!;
        if (cfr.Action == CfrAction.Check)
        {
            return new CommandResult(true, CfrDepartureService.DescribeStatus(aircraft, DateTime.UtcNow));
        }

        if (cfr.Action == CfrAction.Set && !aircraft.IsOnGround)
        {
            return new CommandResult(false, $"{aircraft.Callsign} is already airborne — nothing to release");
        }

        DateTime issuedAtUtc = ctx.Input.Baked?.IssuedAtUtc ?? DateTime.UtcNow;
        ctx.IssuedAtUtc = issuedAtUtc;
        return new CommandResult(true, CfrDepartureService.Apply(aircraft, cfr, issuedAtUtc));
    }

    public static CommandResult Timer(ArmContext ctx)
    {
        if (ctx.Engine.Scenario is not { } scenario)
        {
            return ActionRefusals.NoScenario();
        }

        CommandResult result = TimerCommandApplier.Apply((TimerCommand)ctx.Parsed!, scenario, ctx.Engine.World, ctx.Input.Callsign);
        if (result.Success)
        {
            ctx.Host.OnTimersChanged();
        }

        return result;
    }

    /// <summary>
    /// <see cref="RecordedCommandKind.MalformedGlobal"/>: answers the parser's reason for rejecting the verb's arguments.
    /// The classifier chose this kind because the same text failed to parse, so a reason is always there.
    /// </summary>
    public static CommandResult MalformedGlobal(ArmContext ctx)
    {
        string reason =
            CommandParser.Parse(ctx.Remainder).Reason
            ?? throw new InvalidOperationException($"'{ctx.Remainder}' was classified as a malformed global verb but parses");
        return new CommandResult(false, reason);
    }

    /// <summary>
    /// <c>CONS</c> / <c>CONS+</c>. Which of the sender's descendants move with a full consolidation depends on CRC
    /// attendance, which the engine carries on every run kind (<see cref="SimulationEngine.Attendance"/>).
    /// </summary>
    public static CommandResult Consolidate(ArmContext ctx) => ConsolidationChanged(ctx, ctx.Engine.Consolidate((ConsolidateCommand)ctx.Parsed!));

    public static CommandResult Deconsolidate(ArmContext ctx) =>
        ConsolidationChanged(ctx, ctx.Engine.Deconsolidate((DeconsolidateCommand)ctx.Parsed!));

    private static CommandResult ConsolidationChanged(ArmContext ctx, CommandResult result)
    {
        if (result.Success)
        {
            ctx.Host.OnConsolidationChanged();
        }

        return result;
    }

    private static CommandResult HeldDeparturesChanged(ArmContext ctx, HeldReleaseResult result)
    {
        if (result.Success)
        {
            ctx.Host.OnHeldDeparturesChanged();
        }

        return new CommandResult(result.Success, result.Message);
    }
}

internal static partial class ActionArmsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[AiPush] {Callsign}: pending AI push '{Old}' replaced by '{New}'")]
    internal static partial void PendingAiPushReplaced(this ILogger logger, string callsign, string old, string @new);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[AiPush] {Callsign}: pending AI push '{Old}' withdrawn by HP")]
    internal static partial void PendingAiPushWithdrawn(this ILogger logger, string callsign, string old);
}

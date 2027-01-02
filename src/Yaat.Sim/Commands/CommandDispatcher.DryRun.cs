using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>Validates a compound on a cloned aircraft before anything is applied to the real one.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Validates the immediately-applied commands in a compound by running them
    /// on a snapshot clone of the aircraft. Only the first block is dry-run,
    /// and only when it has no condition — every other block is deferred:
    /// either it has an explicit AT/LV/etc. trigger, or it sits in the queue
    /// behind the previous block's tracked commands and only fires once the
    /// aircraft sequences past them. By that time the aircraft is in a
    /// different state, so dry-running deferred handlers against current
    /// state produces false rejections (e.g. <c>DCT VPCBT; ERB 28R</c> would
    /// reject "too close for base" at present position even though ERB would
    /// fire at VPCBT well outside the base-entry floor).
    ///
    /// Syntax/parse-level errors still bubble up — the parser rejects unknown
    /// verbs and malformed args before <see cref="DispatchCompound"/> is
    /// called. Handler-level failures on deferred blocks surface as
    /// <see cref="AircraftState.PendingWarnings"/> entries at the trigger
    /// fire moment (see <see cref="FlightPhysics.ApplyBlock"/>).
    /// </summary>
    private static CommandResult? DryRunValidate(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool clearsPhaseChain)
    {
        if (HoldShortAheadOfRouteRefusal(compound, aircraft) is { } holdShortRefusal)
        {
            return holdShortRefusal;
        }

        if (compound.Blocks.Count == 0 || compound.Blocks[0].Condition is not null)
        {
            // First block is conditional → entire compound is deferred behind a
            // trigger. Cannot meaningfully evaluate handler feasibility against
            // current state; fire-time evaluation owns this.
            return null;
        }

        AircraftState clone = CloneForDryRun(aircraft, ctx);
        DispatchContext dryCtx = DryRunContext(ctx);
        ParsedBlock firstBlock = compound.Blocks[0];
        if (clearsPhaseChain && KeepsBesideAMove(firstBlock.Commands))
        {
            dryCtx = ClearCopyForKeep(clone, firstBlock.Commands, dryCtx);
        }

        // Model the real dispatch path's pre-application queue clear on the clone so a block whose
        // application reads the queue (a pattern modifier scanning for a queued entry) is validated
        // against the same post-clear queue it will actually see. Without this, a modifier-led compound
        // (e.g. "EXT DOWNWIND; CLAND") passes dry-run against the intact clone queue but fails on the
        // real aircraft after ClearConflictingBlocks wipes the queued entry — a silent-wipe-then-fail.
        // A conditional first block already returned above, so the real path always clears here
        // (non-conditional-incoming); mirror its dims and preserve flag. ClearConflictingBlocks is a
        // partition — it removes every pending block and returns the survivors — so the clone has to model
        // the caller's re-append too, or a handler that reads the queue to accept sees a queue the real
        // aircraft will never have.
        List<CommandBlock> clonePreserved = ClearForIncoming(compound, clone, ctx, out _);
        clone.Queue.Blocks.AddRange(clonePreserved);

        // The real path clears the phase chain for a first block the phase gate lets clear it, before anything applies, so
        // the block's later commands meet no phase gate there; the clone keeps its chain (the driver is validated against it
        // as before), except beside a KEEP, and judges no later command at the gate.
        return DryRunFirstBlock(firstBlock, clone, dryCtx, judgeLaterAtGate: !clearsPhaseChain);
    }

    /// <summary>
    /// The refusal of the first command, in any block, that climbs the aircraft above its type's ceiling
    /// (<see cref="FlightCommandHandler.RefuseAboveCeiling(AircraftState, int)"/>), judged by the same rule as its handler: a
    /// conditional, queued or deferred block is judged when it is issued, as the first block is, so the whole transmission is
    /// refused and nothing is queued. <see cref="PlanDispatchRoute"/> asks here before it routes anything. Null when every
    /// altitude is within the ceiling.
    /// </summary>
    internal static CommandResult? AboveCeilingAtIssue(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        foreach (ParsedCommand cmd in compound.Blocks.SelectMany(b => b.Commands))
        {
            if (AboveCeilingRefusalOf(cmd, aircraft, ctx) is { } refused)
            {
                return WithRejectedCommand(refused, cmd);
            }
        }

        return null;
    }

    /// <summary>
    /// One command's ceiling refusal, as its handler gives it: a climb via by <see cref="NavigationCommandHandler.RefuseClimbViaAboveCeiling"/>,
    /// every other command by the altitude it clears the aircraft to.
    /// </summary>
    private static CommandResult? AboveCeilingRefusalOf(ParsedCommand cmd, AircraftState aircraft, DispatchContext ctx) =>
        (cmd is ClimbViaCommand via)
            ? NavigationCommandHandler.RefuseClimbViaAboveCeiling(via, aircraft, ctx)
            : FlightCommandHandler.RefuseAboveCeiling(aircraft, AltitudeCommandClimbFt(cmd) ?? ClearanceClimbFt(cmd));

    /// <summary>The altitude an altitude, expedite or crossing command clears the aircraft to; null for none, or a bound at or below.</summary>
    private static int? AltitudeCommandClimbFt(ParsedCommand cmd) =>
        cmd switch
        {
            ClimbMaintainCommand { Modifier: not AltitudeAssignmentModifier.AtOrBelow } cm => cm.Altitude,
            DescendMaintainCommand dm => dm.Altitude,
            ExpediteCommand exp => exp.Altitude,
            CrossFixCommand { AltType: not CrossFixAltitudeType.AtOrBelow } cfix => cfix.Altitude,
            ConstrainedForceDirectToCommand dctf => FlightCommandHandler.HighestClimbConstraintFt(dctf),
            _ => null,
        };

    /// <summary>
    /// The altitude a takeoff, approach, route or restricted low approach clearance clears the aircraft to; null for none, or a
    /// bound at or below.
    /// </summary>
    private static int? ClearanceClimbFt(ParsedCommand cmd) =>
        cmd switch
        {
            ClearedForTakeoffCommand cto => cto.AssignedAltitude,
            ClearedTakeoffPresentCommand ctopp => ctopp.AssignedAltitude,
            PositionTurnAltitudeClearanceCommand ptac => ptac.Altitude,
            ClearedApproachCommand { CrossFixAltType: not CrossFixAltitudeType.AtOrBelow } capp => capp.CrossFixAltitude,
            ClearedIntoMilitaryRouteCommand { AtOrBelow: false } cmtr => cmtr.AltitudeFt,
            ClearedOutOfMilitaryRouteCommand xmtr => xmtr.AltitudeFt,
            LowApproachCommand { AtOrAboveAltitude: { } atOrAbove } => atOrAbove,
            _ => null,
        };

    /// <summary>
    /// Applies <paramref name="firstBlock"/> to the dry-run <paramref name="clone"/> in order, returning the first refusal or
    /// null. With <paramref name="judgeLaterAtGate"/>, every command but the block's phase-gate driver
    /// (<see cref="FindPhaseGateDriverIndex(ParsedBlock)"/>, which <see cref="DispatchWithPhase"/> has already judged) is judged at
    /// the then-current phase's gate as a fired block judges its later commands (<see cref="FiredGateRefusal"/>). Each accepted
    /// command then notifies the then-current phase of the clone (<see cref="NotifyPhaseCommandAccepted"/>), as a fired block does,
    /// so a heading that releases a procedure's limit releases it for the block's later commands.
    /// </summary>
    private static CommandResult? DryRunFirstBlock(ParsedBlock firstBlock, AircraftState clone, DispatchContext dryCtx, bool judgeLaterAtGate)
    {
        // A CFIX in a block that keeps the approach is applied with the direct, on the chain (ApproachDirectCrossings).
        bool keepsApproach = ApproachDirectTo.KeepsApproach(clone, firstBlock.Commands);
        int driverIdx = FindPhaseGateDriverIndex(firstBlock);
        int dryPresentAltitudeFt = ApproachCommandHandler.PresentAltitudeRoundedToTravel(clone);
        for (int index = 0; index < firstBlock.Commands.Count; index++)
        {
            ParsedCommand cmd = firstBlock.Commands[index];
            if (keepsApproach && ApproachDirectCrossings.IsCarriedCrossing(cmd))
            {
                continue;
            }

            DispatchContext cmdCtx = ForBlockCommand(dryCtx, firstBlock.Commands, index, dryPresentAltitudeFt);
            CommandResult result = DryRunApplyCommand(cmd, clone, cmdCtx, judgeAtGate: judgeLaterAtGate && (index != driverIdx));
            if (!result.Success)
            {
                return WithRejectedCommand(result, cmd);
            }

            dryCtx = AfterCrossing(dryCtx, result);
            if (clone.Phases?.CurrentPhase is { } phaseForNotify)
            {
                NotifyPhaseCommandAccepted(clone, cmd, phaseForNotify, cmdCtx);
            }
        }

        return null;
    }

    /// <summary>
    /// A snapshot clone of <paramref name="aircraft"/> for a dry run, discarded afterwards. Internal so a test can pin
    /// its fidelity to the real aircraft, block for block.
    /// </summary>
    internal static AircraftState CloneForDryRun(AircraftState aircraft, DispatchContext ctx)
    {
        var clone = AircraftState.FromSnapshot(aircraft.ToSnapshot(), ctx.GroundLayout);

        // A snapshot carries no block ParsedCommands, and the engine's rehydration never runs on a clone, so a queued block
        // a conflicting incoming command only partly overlaps would be dropped whole here while the real aircraft splits it
        // and keeps the rest. Copy the live parse across, block for block: a copy is exact, where a re-parse could diverge.
        CopyParsedCommandsOntoClone(aircraft, clone);

        // PendingObservations is ephemeral runtime state that no snapshot carries, so the clone comes back with an empty
        // list — and a bare FOLLOWF or RTISF that folds in a still-pending traffic acquisition would be rejected here
        // for a reason the real aircraft does not have. The clone is discarded, so sharing the entries is safe.
        clone.PendingObservations.AddRange(aircraft.PendingObservations);

        // The boundary hold a dispatch lifts off the list for its whole span (BeginHoldLift) is runtime state no snapshot
        // carries; without it the clone would judge a block against an aircraft that never held at the boundary.
        clone.LiftedBoundaryHold = aircraft.LiftedBoundaryHold;
        return clone;
    }

    /// <summary>
    /// Gives each of the clone's queue blocks the real block's parsed commands at the same index, so a conflict splits the
    /// clone exactly as it splits the real aircraft. A count mismatch (the clone's queue must mirror the real one's order)
    /// copies nothing and warns; a block whose transmission id differs from the real block at its index is skipped and
    /// counted in the warning, leaving it unsplittable as it was.
    /// </summary>
    private static void CopyParsedCommandsOntoClone(AircraftState aircraft, AircraftState clone)
    {
        if (clone.Queue.Blocks.Count != aircraft.Queue.Blocks.Count)
        {
            Log.DryRunCloneQueueHoldsBlocks(aircraft.Callsign, clone.Queue.Blocks.Count, aircraft.Queue.Blocks.Count);
            return;
        }

        int mismatched = 0;
        for (int i = 0; i < clone.Queue.Blocks.Count; i++)
        {
            CommandBlock real = aircraft.Queue.Blocks[i];
            CommandBlock cloned = clone.Queue.Blocks[i];
            if (real.TransmissionId != cloned.TransmissionId)
            {
                mismatched++;
                continue;
            }

            if ((real.ParsedCommands is { } parsed) && (parsed.Count == cloned.Commands.Count))
            {
                cloned.ParsedCommands = [.. parsed];
            }
        }

        if (mismatched > 0)
        {
            Log.OfDryRunCloneQueueBlocks(aircraft.Callsign, mismatched, clone.Queue.Blocks.Count);
        }
    }

    /// <summary>The context a dry run applies its commands under.</summary>
    private static DispatchContext DryRunContext(DispatchContext ctx)
    {
        // Dry-run uses a deterministic RNG and suppresses auto-cross-runway side effects and terminal emission.
        // The clone is discarded; emitting SAY broadcasts here would surface phantom pilot transmissions before the
        // trigger actually fires. DCT-fix validation stays ENABLED: the real path clears conflicting queue blocks and
        // every deferred dispatch before applying the first block, so a rejection that reaches ApplyBlock destroys
        // unrelated pending work on its way out. Catching it here keeps the contract that a rejected command leaves
        // state unchanged.
        return ctx with
        {
            Rng = new Random(0),
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            TerminalEmitter = null,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ScriptedArm = ctx.ScriptedArm is null ? null : static (_, _) => new CommandResult(true, ""),
            // These are the aircraft's own, not the clone's: a HOLD judged on the clone would mark them.
            DeferralsGivenBefore = [],
        };
    }

    /// <summary>
    /// The issue-time judgement of a reaction-delayed compound. <see cref="IssueJudgement.Refusal"/> is the refusal an immediate
    /// dispatch of it would return from <see cref="DryRunValidate"/>, or null. It follows the immediate dispatch's routing
    /// (<see cref="PlanDispatchRoute"/>, then the phase gate on a clone) and its context — the transmission id handed back
    /// afterwards, the boundary hold lifted as <see cref="DispatchCompoundCore"/> lifts it — so a compound an immediate dispatch
    /// applies without the dry run (a phase-transparent or in-place route, a tower command the phase gate handles) gets no refusal
    /// here and is judged when its deferral fires, and so does every pre-gate refusal but the two that stand at issue
    /// (<see cref="DispatchRoutePlan.StandsAtIssue"/>): the go-around fold's, which depends only on the typed block, and the
    /// above-ceiling refusal, which also reads the aircraft's type, altitude and active SID, and is judged on every route. The
    /// others (the takeoff-clearance fold, a carried crossing) read aircraft state such as the held-short taxiway and are judged
    /// when the deferral fires. That fire-time dispatch runs
    /// under the deferred context (<c>PreserveConditionals</c> set), so it can still differ: state changes during the delay, and
    /// the fire-time "[Deferred] could not apply" warning stays the backstop.
    /// <para>
    /// <see cref="IssueJudgement.Superseded"/> is what the immediate dispatch would clear on that same route, for
    /// <see cref="SupersedeAtIssue"/>; none when the command is refused or the aircraft has nothing pending. It is judged on the
    /// state the commands still inside their own delay will leave (<see cref="CloneAfterPendingReactions"/>), since the immediate
    /// dispatch would have met it; the refusal is judged on the aircraft as it stands, and with
    /// <paramref name="earlierPrerequisitePends"/> (an earlier delayed command will set state this one's dry run reads) there is
    /// none. Everything is judged on dry-run clones: the aircraft is left as it was.
    /// </para>
    /// </summary>
    public static IssueJudgement JudgeAtIssue(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool earlierPrerequisitePends)
    {
        if (EndsBeforeRouting(compound, ctx))
        {
            return default;
        }

        bool reactionPends = aircraft.DeferredDispatches.Exists(d => d.IsReactionDelay);
        bool workPends = (aircraft.DeferredDispatches.Count > 0) || aircraft.Queue.Blocks.Exists(b => !b.IsApplied);
        IssueJudgement asItStands = earlierPrerequisitePends
            ? default
            : JudgeTransmission(compound, aircraft, ctx, judgesSupersede: workPends && !reactionPends);
        if ((asItStands.Refusal is not null) || !reactionPends)
        {
            return asItStands;
        }

        return new IssueJudgement(null, SupersededAfterPendingReactions(compound, aircraft, ctx));
    }

    /// <summary>
    /// Whether the dispatch answers <paramref name="compound"/> before it plans a route: nothing to run, a lone ASSUME, a scripted
    /// verb with no route, or a chained verb that must stand alone. Such a compound is not judged at issue.
    /// </summary>
    private static bool EndsBeforeRouting(CompoundCommand compound, DispatchContext ctx) =>
        (compound.Blocks.Count == 0)
        || IsLoneAssume(compound)
        || (RefuseUnroutedScriptedVerb(compound, ctx) is not null)
        || (FindChainedNonCompoundable(compound) is not null);

    /// <summary>
    /// What <paramref name="compound"/> supersedes when the commands still inside their own reaction delay have applied first
    /// (<see cref="CloneAfterPendingReactions"/>), on the ground layout they leave.
    /// </summary>
    private static SupersededAxes SupersededAfterPendingReactions(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        AircraftState ahead = CloneAfterPendingReactions(aircraft, ctx);
        DispatchContext aheadCtx = DryRunContext(ctx) with { GroundLayout = ahead.Ground.Layout ?? ctx.GroundLayout };
        return JudgeTransmission(compound, ahead, aheadCtx, judgesSupersede: true).Superseded;
    }

    /// <summary>
    /// A dry-run clone of <paramref name="aircraft"/> as the commands still inside their own reaction delay will leave it: each
    /// one's payload, less what an instructor verb has cut from it (<see cref="CutOvertaken"/>), dispatched on the clone, in issue
    /// order, as an immediate command. One refused there is skipped, as its undelayed refusal would have been.
    /// </summary>
    private static AircraftState CloneAfterPendingReactions(AircraftState aircraft, DispatchContext ctx)
    {
        AircraftState clone = CloneForDryRun(aircraft, ctx);
        clone.DeferredDispatches.RemoveAll(d => d.IsReactionDelay);
        foreach (DeferredDispatch pending in aircraft.DeferredDispatches.Where(d => d.IsReactionDelay))
        {
            DispatchContext payloadCtx = DryRunContext(ctx) with
            {
                GroundLayout = clone.Ground.Layout ?? ctx.GroundLayout,
                PreserveConditionals = false,
                IsScenarioScripted = pending.IsScenarioScripted,
                IsControllerAi = pending.IsControllerAi,
                FacilityHint = pending.FacilityHint,
                ActingAs = pending.ActingAs,
                GivenBeforeHold = pending.GivenBeforeHold,
                DestinationNamed = pending.DestinationNamed,
            };
            // A part with nothing to name is left out in silence here: the live aircraft is warned of it when the command fires.
            CompoundCommand payload = PickFixes(CutOvertaken(pending).Payload, clone).Compound;
            if (payload.Blocks.Count == 0)
            {
                continue;
            }

            CommandResult result = DispatchPicked(payload, clone, payloadCtx);
            if (!result.Success && Log.IsEnabled(LogLevel.Debug))
            {
                Log.PendingIsRefusedAheadOfThe(aircraft.Callsign, pending.SourceText, result.Message);
            }
        }

        return clone;
    }

    /// <summary>
    /// Judges <paramref name="compound"/> as the next transmission to <paramref name="aircraft"/>, handing its id back and
    /// lifting the boundary hold for the span, so the aircraft is left as it was. Its flown-route aliases are judged as they name
    /// fixes now; they are picked again, and a dropped part is warned of, when it dispatches.
    /// </summary>
    private static IssueJudgement JudgeTransmission(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool judgesSupersede)
    {
        compound = PickFixes(compound, aircraft).Compound;
        if (compound.Blocks.Count == 0)
        {
            return new IssueJudgement(null, SupersededAxes.None);
        }

        int lastTransmissionId = aircraft.Queue.LastTransmissionId;
        DispatchContext transmissionCtx = ForTransmission(compound, aircraft, ctx);
        HoldLift? lift = BeginHoldLift(aircraft);
        try
        {
            return JudgeOnRoute(compound, aircraft, transmissionCtx, judgesSupersede);
        }
        finally
        {
            EndHoldLift(aircraft, lift);
            RewindTransmission(aircraft, lastTransmissionId);
        }
    }

    /// <summary>
    /// Judges <paramref name="compound"/> on the route the dispatch would send it down. A refusal that stands at issue
    /// (<see cref="DispatchRoutePlan.StandsAtIssue"/>) is returned as it is: the go-around fold's, which depends only on the
    /// typed block, and the above-ceiling refusal, which also reads the aircraft's type, altitude and active SID. Every other
    /// pre-gate refusal reads aircraft state a deferral can change and is judged when the deferral fires. A conditional
    /// compound is additive and supersedes nothing on any route.
    /// </summary>
    private static IssueJudgement JudgeOnRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool judgesSupersede)
    {
        DispatchRoutePlan plan = PlanDispatchRoute(compound, aircraft, ctx);
        if (IsConditionalIncoming(plan.Compound))
        {
            judgesSupersede = false;
        }

        return plan.Route switch
        {
            DispatchRoute.Refused => new IssueJudgement(plan.StandsAtIssue ? plan.Refusal : null, SupersededAxes.None),
            DispatchRoute.DryRun or DispatchRoute.PhaseGate => JudgePastTheGate(plan, aircraft, judgesSupersede),
            _ => new IssueJudgement(null, judgesSupersede ? SupersededOnBypassRoute(plan, aircraft) : SupersededAxes.None),
        };
    }

    /// <summary>
    /// Judges a compound that reaches the phase gate or the dry run. One the gate handles is never refused here and supersedes as
    /// <see cref="SupersededByPhase"/> says; one that reaches the dry run supersedes on its own axes when it passes.
    /// </summary>
    private static IssueJudgement JudgePastTheGate(DispatchRoutePlan plan, AircraftState aircraft, bool judgesSupersede)
    {
        (PhaseGateOnClone gate, bool applied) =
            (plan.Route == DispatchRoute.DryRun)
                ? (PhaseGateOnClone.ReachesDryRun, false)
                : PhaseGateReachesDryRun(plan.Compound, aircraft, plan.Ctx);
        if (gate == PhaseGateOnClone.Handled)
        {
            return new IssueJudgement(null, (judgesSupersede && applied) ? SupersededByPhase(plan, aircraft) : SupersededAxes.None);
        }

        SupersededAxes taken = judgesSupersede ? AxesTakenBy(plan.Compound, aircraft) : SupersededAxes.None;
        bool clearsPhaseChain = ClearsPhaseChainFor(plan.Compound, aircraft, gate == PhaseGateOnClone.ClearsThePhase);
        CommandResult? refusal = DryRunValidate(plan.Compound, aircraft, plan.Ctx, clearsPhaseChain);
        bool accepted = (refusal is null) && (ValidateTrailingClearanceRunway(plan.Compound, aircraft) is null);
        return new IssueJudgement(refusal, accepted ? taken : SupersededAxes.None);
    }

    private static CommandDimension UnconditionalAxesOf(DispatchRoutePlan plan) => CommandDescriber.GetUnconditionalDimensions(plan.Compound);

    /// <summary>
    /// What a compound the phase took supersedes, as <see cref="SupersedeForPhase"/> and <see cref="CancelSupersededDeferrals"/>
    /// do: its axes when it has more than one block; for a single fresh taxi or pushback clearance its axes on the queue and the
    /// surface work among the WAITs; nothing for any other single block, an amendment to the phase in progress.
    /// </summary>
    private static SupersededAxes SupersededByPhase(DispatchRoutePlan plan, AircraftState aircraft)
    {
        if (HoldShortAheadOfRouteRefusal(plan.Compound, aircraft) is not null)
        {
            return SupersededAxes.None;
        }

        if (plan.Compound.Blocks.Count > 1)
        {
            return AxesTakenBy(plan.Compound, aircraft);
        }

        return IsFreshGroundMovementClearance(plan.Compound, plan.PhaseBefore)
            ? new SupersededAxes(UnconditionalAxesOf(plan), CommandDimension.Ground)
            : SupersededAxes.None;
    }

    /// <summary>
    /// What a compound that ends before the phase gate supersedes; nothing on the routes not named, the same visual clearance
    /// again among them.
    /// </summary>
    private static SupersededAxes SupersededOnBypassRoute(DispatchRoutePlan plan, AircraftState aircraft) =>
        plan.Route switch
        {
            DispatchRoute.AllTransparent => SupersededByTransparent(plan, aircraft),
            DispatchRoute.TransparentHead or DispatchRoute.DestinationHead => SupersededByHeadThenRest(plan, aircraft),
            DispatchRoute.ClearInPlace or DispatchRoute.JoinThenClearInPlace => SupersededInPlace(plan, aircraft),
            _ => SupersededAxes.None,
        };

    /// <summary>
    /// The axes phase-transparent blocks take: for an altitude expedite the vertical one, on the queued blocks and the WAITs alike
    /// (<see cref="ApplyTransparentCommand"/>); nothing otherwise.
    /// </summary>
    private static SupersededAxes TransparentAxes(CompoundCommand compound) =>
        compound.Blocks.Exists(block => block.Commands.Exists(NeedsVerticalSupersede))
            ? SupersededAxes.Both(CommandDimension.Vertical)
            : SupersededAxes.None;

    private static SupersededAxes SupersededByTransparent(DispatchRoutePlan plan, AircraftState aircraft)
    {
        SupersededAxes axes = TransparentAxes(plan.Compound);
        if (axes == SupersededAxes.None)
        {
            return axes;
        }

        AircraftState clone = CloneForDryRun(aircraft, plan.Ctx);
        return ApplyTransparentCompound(plan.Compound, clone, DryRunContext(plan.Ctx)).Success ? axes : SupersededAxes.None;
    }

    /// <summary>
    /// A peeled head and the rest of its compound, as <see cref="PeelTransparentHead"/> runs them: the head applied on a clone,
    /// then the rest judged on that clone. A head that fails ends the transmission, so nothing is superseded.
    /// </summary>
    private static SupersededAxes SupersededByHeadThenRest(DispatchRoutePlan plan, AircraftState aircraft)
    {
        CompoundCommand compound = plan.Compound;
        ParsedBlock headBlock = plan.DestinationSplit?.Head ?? compound.Blocks[0];
        List<ParsedBlock> rest = [.. compound.Blocks.Skip(1)];
        if (plan.DestinationSplit is { } split)
        {
            rest.Insert(0, split.Tail);
        }

        var head = new CompoundCommand([headBlock]) { SourceText = compound.SourceText };
        var remainder = new CompoundCommand(rest) { SourceText = compound.SourceText };
        AircraftState clone = CloneForDryRun(aircraft, plan.Ctx);
        DispatchContext dryCtx = DryRunContext(plan.Ctx);
        if (!ApplyTransparentCompound(head, clone, dryCtx).Success)
        {
            return SupersededAxes.None;
        }

        return TransparentAxes(head)
            | JudgeOnRoute(remainder, clone, AfterDestinationChange(headBlock, clone, dryCtx), judgesSupersede: true).Superseded;
    }

    /// <summary>
    /// An approach clearance in place supersedes on its axes when it applies. The plan's clearance is the aircraft's own, which the
    /// apply writes to, so the clone's stands in for it.
    /// </summary>
    private static SupersededAxes SupersededInPlace(DispatchRoutePlan plan, AircraftState aircraft)
    {
        AircraftState clone = CloneForDryRun(aircraft, plan.Ctx);
        if (clone.Phases?.ActiveApproach is not { } clearance)
        {
            return SupersededAxes.None;
        }

        DispatchRoutePlan onClone = plan with { Ctx = DryRunContext(plan.Ctx), Clearance = clearance };
        return ApplyBypassRoute(onClone, clone).Success ? SupersededAxes.Both(UnconditionalAxesOf(plan)) : SupersededAxes.None;
    }

    /// <summary>
    /// Whether <see cref="DispatchWithPhase"/> lets <paramref name="compound"/> through to the dry run (no result, or the
    /// clear-the-phases sentinel), judged on a dry-run clone since a tower command it handles applies as it goes; and, when the
    /// gate handled it, whether it succeeded.
    /// </summary>
    private static (PhaseGateOnClone Gate, bool Applied) PhaseGateReachesDryRun(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        AircraftState clone = CloneForDryRun(aircraft, ctx);
        if (clone.Phases?.CurrentPhase is not { } clonePhase)
        {
            return (PhaseGateOnClone.Handled, false);
        }

        CommandResult? gate = DispatchWithPhase(compound, clone, clonePhase, DryRunContext(ctx));
        if (gate is null)
        {
            return (PhaseGateOnClone.ReachesDryRun, false);
        }

        return ReferenceEquals(gate, PhaseShouldBeCleared) ? (PhaseGateOnClone.ClearsThePhase, false) : (PhaseGateOnClone.Handled, gate.Success);
    }

    /// <summary>What <see cref="PhaseGateReachesDryRun"/> saw the phase gate do on a clone.</summary>
    private enum PhaseGateOnClone
    {
        /// <summary>The gate handled or refused the compound itself: no dry run follows.</summary>
        Handled,

        /// <summary>The gate let the compound through with the phase standing.</summary>
        ReachesDryRun,

        /// <summary>The gate let the compound through to clear the phase once it validates.</summary>
        ClearsThePhase,
    }

    /// <summary>
    /// Whether the dispatch clears the phase chain before the first block applies: the phase gate asked for it and the block
    /// does not keep the cleared approach (a direct to a fix on it re-points the chain instead, <see cref="ApproachDirectTo"/>).
    /// </summary>
    private static bool ClearsPhaseChainFor(CompoundCommand compound, AircraftState aircraft, bool shouldClearPhases) =>
        shouldClearPhases && !ApproachDirectTo.KeepsApproach(aircraft, compound.Blocks[0].Commands);

    /// <summary>
    /// The rejection a ground verb earns when the aircraft is airborne. Shared by the dispatcher's no-arm fallback
    /// and the dry-run ground guard so the user reads the same sentence whichever one rejects the command.
    /// </summary>
    private static string GroundCommandRequiresGroundMessage(ParsedCommand cmd) =>
        $"{CommandDescriber.DescribeInstruction(cmd)} requires the aircraft to be on the ground";

    /// <summary>
    /// Applies a single command during dry-run validation. Handles both normal
    /// commands (via ApplyCommand) and tower-only commands that are normally
    /// dispatched through TryApplyTowerCommand.
    /// </summary>
    private static CommandResult DryRunApplyCommand(ParsedCommand cmd, AircraftState clone, DispatchContext ctx, bool judgeAtGate)
    {
        // Try the tower-command path first if phases are active — it handles
        // CTO, CLAND, LUAW, go-around, pattern turns, etc.
        if ((clone.Phases?.CurrentPhase is { } currentPhase) && (DryRunAtPhase(cmd, clone, currentPhase, ctx, judgeAtGate) is { } phaseResult))
        {
            return phaseResult;
        }

        // Then try ApplyCommand — handles flight, nav, pattern entry, etc.
        CommandResult result = ApplyCommand(cmd, clone, ctx);
        return result.NoDispatcherArm ? DryRunNoArm(cmd, clone) : result;
    }

    /// <summary>
    /// A dry-run command with a phase active: a tower handler's result when one claims it; else, for a later command of the
    /// block (<paramref name="judgeAtGate"/>) that no approach-altitude rule takes (<see cref="ApproachAltitudeVerdict"/>), the
    /// then-current phase's refusal (<see cref="SiblingGateRefusal"/>). Null otherwise: the command applies phase-less.
    /// </summary>
    private static CommandResult? DryRunAtPhase(ParsedCommand cmd, AircraftState clone, Phase currentPhase, DispatchContext ctx, bool judgeAtGate)
    {
        if (TryApplyTowerCommand(cmd, clone, currentPhase, ctx, firedFromQueue: false) is { } towerResult)
        {
            return towerResult;
        }

        if ((!judgeAtGate) || (ApproachAltitudeVerdict(cmd, clone, currentPhase, ctx) is not null))
        {
            return null;
        }

        return SiblingGateRefusal(cmd, currentPhase);
    }

    /// <summary>A dry-run command no phase-less dispatcher arm handles.</summary>
    private static CommandResult DryRunNoArm(ParsedCommand cmd, AircraftState clone)
    {
        // Tower command without phases — give a descriptive error.
        if (CommandDescriber.IsTowerCommand(cmd))
        {
            return new CommandResult(false, $"{CommandDescriber.DescribeNatural(cmd)} requires an active runway assignment");
        }

        // A ground command with no phase-less arm reaches here for an airborne aircraft. The real path would reject
        // it in ApplyBlock — after the queue was already cleared — so reject it here, with the message the real
        // path uses, and leave the queue untouched. NoDispatcherArm is carried through with it: the flag is what
        // tells WithRejectedCommand not to stamp a RejectedCommandType, which would otherwise make the solo pilot
        // answer a taxi-to-an-airborne-aircraft with a spoken "unable".
        if (CommandDescriber.IsGroundCommand(cmd) && !clone.IsOnGround)
        {
            return new CommandResult(false, GroundCommandRequiresGroundMessage(cmd), NoDispatcherArm: true);
        }

        // Commands not handled at the Sim level (e.g. DEL, server-side commands)
        // cannot be validated here — assume valid.
        return new CommandResult(true, "");
    }
}

internal static partial class CommandDispatcherDryRunLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: dry-run clone queue holds {CloneCount} blocks against the real queue's "
            + "{RealCount}, so its queued blocks keep no parsed commands"
    )]
    internal static partial void DryRunCloneQueueHoldsBlocks(this ILogger logger, string callsign, int cloneCount, int realCount);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "{Callsign}: {Mismatched} of {Total} dry-run clone queue blocks carry another transmission id "
            + "than the real block at their index, so they keep no parsed commands"
    )]
    internal static partial void OfDryRunCloneQueueBlocks(this ILogger logger, string callsign, int mismatched, int total);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: pending {Command} is refused ahead of the issue-time supersede ({Message})")]
    internal static partial void PendingIsRefusedAheadOfThe(this ILogger logger, string callsign, string? command, string? message);
}

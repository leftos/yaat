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
        // as before) and judges no later command at the gate.
        return DryRunFirstBlock(firstBlock, clone, dryCtx, judgeLaterAtGate: !clearsPhaseChain);
    }

    /// <summary>
    /// Applies <paramref name="firstBlock"/> to the dry-run <paramref name="clone"/> in order, returning the first refusal or
    /// null. With <paramref name="judgeLaterAtGate"/>, every command but the block's phase-gate driver
    /// (<see cref="FindPhaseGateDriverIndex(ParsedBlock)"/>, which <see cref="DispatchWithPhase"/> has already judged) is judged at
    /// the then-current phase's gate as a fired block judges its later commands (<see cref="FiredGateRefusal"/>).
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
            Log.LogWarning(
                "{Callsign}: dry-run clone queue holds {CloneCount} blocks against the real queue's "
                    + "{RealCount}, so its queued blocks keep no parsed commands",
                aircraft.Callsign,
                clone.Queue.Blocks.Count,
                aircraft.Queue.Blocks.Count
            );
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
            Log.LogWarning(
                "{Callsign}: {Mismatched} of {Total} dry-run clone queue blocks carry another transmission id "
                    + "than the real block at their index, so they keep no parsed commands",
                aircraft.Callsign,
                mismatched,
                clone.Queue.Blocks.Count
            );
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
            ScriptedArm = ctx.ScriptedArm is null ? null : static (_, _) => new CommandResult(true, ""),
        };
    }

    /// <summary>
    /// The issue-time verdict on a reaction-delayed compound: the refusal an immediate dispatch of it would return from
    /// <see cref="DryRunValidate"/>, or null. It follows the immediate dispatch's routing (<see cref="PlanDispatchRoute"/>, then
    /// the phase gate on a clone) and its context — the transmission id handed back afterwards, the boundary hold lifted as
    /// <see cref="DispatchCompoundCore"/> lifts it — so a compound an immediate dispatch applies without the dry run (a
    /// phase-transparent or in-place route, a tower command the phase gate handles) gets no verdict here and is judged when its
    /// deferral fires, and so does every pre-gate refusal but the go-around fold's. That refusal alone is a pure function of the
    /// typed block and is returned at issue; the others (the takeoff-clearance fold, a carried crossing) read aircraft state
    /// such as the held-short taxiway and are judged when the deferral fires. That fire-time dispatch runs under the deferred
    /// context (<c>PreserveConditionals</c> set), so it can still differ: state changes during the delay, and the fire-time
    /// "[Deferred] could not apply" warning stays the backstop.
    /// </summary>
    internal static CommandResult? ValidateAtIssue(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        if (
            (compound.Blocks.Count == 0)
            || IsLoneAssume(compound)
            || (RefuseUnroutedScriptedVerb(compound, ctx) is not null)
            || (FindChainedNonCompoundable(compound) is not null)
        )
        {
            return null;
        }

        int lastTransmissionId = aircraft.Queue.LastTransmissionId;
        DispatchContext transmissionCtx = ForTransmission(compound, aircraft, ctx);
        HoldLift? lift = BeginHoldLift(aircraft);
        try
        {
            return DryRunVerdictOnRoute(compound, aircraft, transmissionCtx);
        }
        finally
        {
            EndHoldLift(aircraft, lift);
            RewindTransmission(aircraft, lastTransmissionId);
        }
    }

    /// <summary>
    /// The dry run's refusal when the dispatch would route <paramref name="compound"/> to it; null otherwise. The go-around
    /// fold's refusal alone is returned as it stands, being a pure function of the typed block; every other pre-gate refusal
    /// reads aircraft state and is judged when the deferral fires.
    /// </summary>
    private static CommandResult? DryRunVerdictOnRoute(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        DispatchRoutePlan plan = PlanDispatchRoute(compound, aircraft, ctx);
        if ((plan.Route == DispatchRoute.Refused) && plan.FoldRefusal)
        {
            return plan.Refusal;
        }

        PhaseGateOnClone gate = plan.Route switch
        {
            DispatchRoute.DryRun => PhaseGateOnClone.ReachesDryRun,
            DispatchRoute.PhaseGate => PhaseGateReachesDryRun(plan.Compound, aircraft, plan.Ctx),
            _ => PhaseGateOnClone.Handled,
        };
        if (gate == PhaseGateOnClone.Handled)
        {
            return null;
        }

        bool clearsPhaseChain = ClearsPhaseChainFor(plan.Compound, aircraft, gate == PhaseGateOnClone.ClearsThePhase);
        return DryRunValidate(plan.Compound, aircraft, plan.Ctx, clearsPhaseChain);
    }

    /// <summary>
    /// Whether <see cref="DispatchWithPhase"/> lets <paramref name="compound"/> through to the dry run (no result, or the
    /// clear-the-phases sentinel), judged on a dry-run clone since a tower command it handles applies as it goes.
    /// </summary>
    private static PhaseGateOnClone PhaseGateReachesDryRun(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        AircraftState clone = CloneForDryRun(aircraft, ctx);
        if (clone.Phases?.CurrentPhase is not { } clonePhase)
        {
            return PhaseGateOnClone.Handled;
        }

        CommandResult? gate = DispatchWithPhase(compound, clone, clonePhase, DryRunContext(ctx));
        if (gate is null)
        {
            return PhaseGateOnClone.ReachesDryRun;
        }

        return ReferenceEquals(gate, PhaseShouldBeCleared) ? PhaseGateOnClone.ClearsThePhase : PhaseGateOnClone.Handled;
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

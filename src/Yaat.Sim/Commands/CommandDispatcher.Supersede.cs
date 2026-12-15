using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>Supersedes the queued and pending work a new transmission overtakes, and applies phase-transparent commands in place.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Whether an unconditional compound's first block carries a fresh taxi or pushback clearance (<c>TAXI</c>,
    /// <c>TAXIAUTO</c>, <c>PUSH</c>, <c>PUSHM</c> and their forced forms). Such a clearance replaces the one any
    /// queued surface chain was issued with, so it supersedes that chain even as a single block; an amendment to the
    /// movement in progress (<c>HOLD</c>, <c>RES</c>, <c>HS</c>, <c>CROSS</c>) does not. A <c>PUSH</c> issued during a
    /// pushback is such an amendment (a mid-push <c>PUSH FACE</c> / <c>PUSH TAIL</c>), so it is fresh only from another
    /// phase. A conditional compound is purely additive and never qualifies. <c>AIRTAXI</c> and <c>FOLLOWG</c> are
    /// deliberately outside the fresh set (owner scope).
    /// </summary>
    private static bool IsFreshGroundMovementClearance(CompoundCommand compound, Phase? phaseBeforeDispatch) =>
        (compound.Blocks.Count > 0)
        && !IsConditionalIncoming(compound)
        && compound.Blocks[0].Commands.Any(c => IsFreshTaxiOrPushbackClearance(CommandDescriber.ToCanonicalType(c), phaseBeforeDispatch));

    private static bool IsFreshTaxiOrPushbackClearance(CanonicalCommandType type, Phase? phaseBeforeDispatch) =>
        type switch
        {
            CanonicalCommandType.Taxi
            or CanonicalCommandType.TaxiAuto
            or CanonicalCommandType.ReRouteTaxi
            or CanonicalCommandType.PushbackMulti
            or CanonicalCommandType.ForcedPushbackMulti => true,
            CanonicalCommandType.Pushback or CanonicalCommandType.ForcedPushback or CanonicalCommandType.PushbackPast => phaseBeforeDispatch
                is not (PushbackPhase or TugReleasePhase),
            _ => false,
        };

    /// <summary>
    /// The supersede for a compound the active phase took. When it clears the queue (a compound of more than one block, or a
    /// fresh taxi or pushback clearance), the queue is partitioned by axis and the deferrals it supersedes cancelled
    /// (<see cref="CancelSupersededDeferrals"/>), and the non-conflicting blocks are returned for the caller to put back;
    /// otherwise the queue stays as it is and nothing is returned. Either way an approach clearance or pattern entry drops the
    /// expected approaches it overtakes (<see cref="DropExpectedApproaches"/>), and the queue-clear warning names everything lost.
    /// </summary>
    private static List<CommandBlock> SupersedeForPhase(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx, bool clearsQueue)
    {
        List<CommandBlock> dropped = [];
        List<CommandBlock> preserved = clearsQueue ? ClearForIncoming(compound, aircraft, ctx, out dropped) : [];
        List<DeferredDispatch> cancelled = clearsQueue ? CancelSupersededDeferrals(aircraft, compound, ctx) : [];
        cancelled.AddRange(DropExpectedApproaches(compound, aircraft, clearsQueue ? preserved : aircraft.Queue.Blocks, ctx, dropped));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);
        return preserved;
    }

    /// <summary>
    /// Cancels the deferred dispatches a compound handled by the active phase supersedes, and returns the ones the lost
    /// warning names. A compound of more than one block cancels the deferrals on its axes (<see cref="CancelDeferralsOnAxes"/>),
    /// each named. A single fresh taxi or pushback clearance cancels only the <c>WAIT</c> / <c>GIVEWAY</c> payloads that
    /// carry surface work (their dimensions overlap <see cref="CommandDimension.Ground"/>), whether still pending or already
    /// expired and held, so none can fire over the new clearance; a deferred frequency change, squawk, altitude or speed is
    /// kept, and a pilot-reaction delay is never cancelled, so commands issued in a row still fire in order. A firing
    /// deferral (<see cref="DispatchContext.PreserveConditionals"/>) cancels nothing.
    /// </summary>
    private static List<DeferredDispatch> CancelSupersededDeferrals(AircraftState aircraft, CompoundCommand compound, DispatchContext ctx)
    {
        if (ctx.PreserveConditionals)
        {
            return [];
        }

        if (compound.Blocks.Count > 1)
        {
            return CancelDeferralsOnAxes(aircraft, compound);
        }

        return TakeDeferrals(aircraft.DeferredDispatches, d => IsWaitHolding(d, CommandDimension.Ground));
    }

    /// <summary>
    /// The supersede a fresh, unconditional transmission runs in <see cref="DispatchCompoundCore"/> before it enqueues: queued
    /// blocks conflicting with the axes <paramref name="compound"/> takes now are dropped and the non-conflicting ones
    /// returned for the caller to put back, and the pending WAITs on those axes are cancelled unless a firing deferral is
    /// dispatching (<see cref="CancelDeferralsOnAxes"/>). An approach clearance or pattern entry, fired from a deferral too,
    /// also drops the expected approaches it overtakes (<see cref="DropExpectedApproaches"/>). The queue-clear warning names
    /// all of them. A compound that claims no axis (a bare WAIT) drops nothing and cancels nothing.
    /// </summary>
    private static List<CommandBlock> SupersedeForTransmission(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        List<CommandBlock> preserved = ClearForIncoming(compound, aircraft, ctx, out List<CommandBlock> dropped);
        List<DeferredDispatch> cancelled = ctx.PreserveConditionals ? [] : CancelDeferralsOnAxes(aircraft, compound);
        cancelled.AddRange(DropExpectedApproaches(compound, aircraft, preserved, ctx, dropped));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);
        return preserved;
    }

    /// <summary>
    /// Cancels the controller's pending WAIT / BEHIND deferrals whose payload holds an axis an unconditional
    /// <paramref name="compound"/> takes now, and returns them for the queue-clear warning. A payload's axes are the ones it
    /// would hold queued (<see cref="CommandDescriber.GetQueuedCompoundDimensions"/>), so a deferred squawk, frequency or
    /// destination change, or one on another axis, is kept. A pilot-reaction delay is kept too, so commands issued in a row
    /// still fire in order. A reset (WARP, WARPG, DEL) cancels every one, reaction delays included.
    /// </summary>
    internal static List<DeferredDispatch> CancelDeferralsOnAxes(AircraftState aircraft, CompoundCommand compound)
    {
        bool isReset = CommandDescriber.IsResetCompound(compound);
        CommandDimension incomingDims = CommandDescriber.GetUnconditionalDimensions(compound);
        return TakeDeferrals(aircraft.DeferredDispatches, d => isReset || IsWaitHolding(d, incomingDims));
    }

    /// <summary>A controller WAIT / BEHIND, never a reaction delay, whose payload would hold one of <paramref name="axes"/> queued.</summary>
    private static bool IsWaitHolding(DeferredDispatch deferral, CommandDimension axes) =>
        !deferral.IsReactionDelay && ((CommandDescriber.GetQueuedCompoundDimensions(deferral.Payload) & axes) != CommandDimension.None);

    /// <summary>Removes the deferrals of <paramref name="pool"/> that match and returns them, in order.</summary>
    private static List<DeferredDispatch> TakeDeferrals(List<DeferredDispatch> pool, Predicate<DeferredDispatch> matches)
    {
        List<DeferredDispatch> taken = pool.FindAll(matches);
        pool.RemoveAll(matches);
        return taken;
    }

    /// <summary>
    /// The supersede of a reaction-delayed <paramref name="compound"/> the moment it is issued, on the axes
    /// <see cref="JudgeAtIssue"/> found the undelayed dispatch would take: the controller's WAIT / BEHIND deferrals on them are
    /// cancelled and the queue's unapplied blocks partitioned (<see cref="PartitionPendingInPlace"/>), with one queue-clear warning
    /// naming both. An applied block is left exactly as it is, so the leg being flown ends only when the delay fires. A command
    /// still inside its own delay has queued nothing yet: it is stamped (<see cref="Overtake"/>) and loses its part when it fires
    /// (<see cref="ApplyOvertakes"/>). Expected approaches are dropped when the delay fires.
    /// </summary>
    public static void SupersedeAtIssue(AircraftState aircraft, CompoundCommand compound, SupersededAxes superseded, DispatchContext ctx)
    {
        if (superseded == SupersededAxes.None)
        {
            return;
        }

        List<DeferredDispatch> cancelled = TakeDeferrals(aircraft.DeferredDispatches, d => IsWaitHolding(d, superseded.Waits));
        List<CommandBlock> dropped = PartitionPendingInPlace(aircraft.Queue, superseded.Queue, ctx, _ => true);
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);

        var overtake = new Overtake(superseded.Queue, superseded.Waits, SupersederOf(compound));
        foreach (DeferredDispatch pending in aircraft.DeferredDispatches.Where(d => d.IsReactionDelay))
        {
            pending.OvertakenBy.Add(overtake);
        }
    }

    /// <summary>
    /// For the engine, once <paramref name="fired"/> applied: each command issued during its delay
    /// (<see cref="DeferredDispatch.OvertakenBy"/>), in issue order, takes its axes from the unapplied blocks and the WAIT / BEHIND
    /// deferrals that fire itself created (those not in <paramref name="before"/>), with a warning naming what went and was not
    /// re-issued. Every other
    /// transmission's work is untouched.
    /// </summary>
    internal static void ApplyOvertakes(AircraftState aircraft, DeferredDispatch fired, PendingBeforeFire before, DispatchContext ctx)
    {
        foreach (Overtake overtake in fired.OvertakenBy)
        {
            List<DeferredDispatch> cancelled = TakeDeferrals(
                aircraft.DeferredDispatches,
                d => !before.Deferrals.Contains(d) && IsWaitHolding(d, overtake.WaitAxes)
            );
            List<CommandBlock> dropped = PartitionPendingInPlace(
                aircraft.Queue,
                overtake.QueueAxes,
                ctx,
                block => block.TransmissionId > before.LastTransmissionId
            );
            WarnQueueCleared(aircraft, dropped, cancelled, overtake.By);
        }
    }

    /// <summary>
    /// The queue clear for an unconditional <paramref name="compound"/>: a reset (WARP, WARPG, DEL) drops every unapplied
    /// block, unless a firing deferral is dispatching it; anything else goes through <see cref="ClearConflictingBlocks"/> on
    /// the axes its unconditional blocks take (<see cref="CommandDescriber.GetUnconditionalDimensions"/>), so a queued block
    /// that occupies no axis (a squawk, an ident, a frequency change) survives even an instruction on every axis.
    /// </summary>
    internal static List<CommandBlock> ClearForIncoming(
        CompoundCommand compound,
        AircraftState aircraft,
        DispatchContext ctx,
        out List<CommandBlock> droppedBlocks
    )
    {
        if (!ctx.PreserveConditionals && CommandDescriber.IsResetCompound(compound))
        {
            droppedBlocks = WipeQueue(aircraft.Queue);
            return [];
        }

        CommandDimension incomingDims = CommandDescriber.GetUnconditionalDimensions(compound);
        return ClearConflictingBlocks(aircraft, incomingDims, ctx, ctx.PreserveConditionals, out droppedBlocks);
    }

    /// <summary>True when an unconditional block of <paramref name="compound"/> clears an approach or enters the pattern.</summary>
    private static bool ClearsForApproachOrPattern(CompoundCommand compound) =>
        compound
            .Blocks.Where(b => b.Condition is null)
            .SelectMany(b => b.Commands)
            .Any(c => CommandDescriber.IsApproachCommand(c) || CommandDescriber.IsPatternEntryCommand(c));

    /// <summary>
    /// An expected approach is advisory, and an approach clearance or pattern entry has precedence over it (AIM 4-4-10.g,
    /// the last clearance has precedence). When an unconditional block of <paramref name="compound"/> is one, every unapplied
    /// EAPP among <paramref name="blocks"/> is dropped (a block holding only EAPP whole, a mixed block split around it) into
    /// <paramref name="dropped"/>, and every pending controller WAIT / BEHIND whose payload holds an EAPP is cancelled and
    /// returned, both for the queue-clear warning. A pilot-reaction deferral is kept: it fires in issue order. EAPP's own
    /// dimensions stay None, so nothing else cancels it. The one EAPP drop, on every path that applies such a clearance:
    /// the dispatcher's supersede (firing deferrals included), the phase path's multi-block and single-block branches.
    /// </summary>
    private static List<DeferredDispatch> DropExpectedApproaches(
        CompoundCommand compound,
        AircraftState aircraft,
        List<CommandBlock> blocks,
        DispatchContext ctx,
        List<CommandBlock> dropped
    )
    {
        if (!ClearsForApproachOrPattern(compound))
        {
            return [];
        }

        DropExpectedApproachBlocks(blocks, ctx, dropped);
        return TakeExpectedApproachDeferrals(compound, aircraft.DeferredDispatches);
    }

    /// <summary>
    /// The deferral half of <see cref="DropExpectedApproaches"/>: removes from <paramref name="pool"/> and returns every
    /// controller WAIT / BEHIND whose payload holds an EAPP, when <paramref name="compound"/> clears for an approach or enters
    /// the pattern. The pool is the aircraft's pending deferrals at issue, or the ones the engine set aside while a deferral
    /// fires (<see cref="CancelExpectedApproachDeferralsAndWarn"/>).
    /// </summary>
    private static List<DeferredDispatch> TakeExpectedApproachDeferrals(CompoundCommand compound, List<DeferredDispatch> pool)
    {
        if (!ClearsForApproachOrPattern(compound))
        {
            return [];
        }

        List<DeferredDispatch> cancelled = pool.FindAll(HoldsExpectedApproach);
        pool.RemoveAll(HoldsExpectedApproach);
        return cancelled;

        static bool HoldsExpectedApproach(DeferredDispatch d) =>
            !d.IsReactionDelay && d.Payload.Blocks.SelectMany(b => b.Commands).Any(c => c is ExpectApproachCommand);
    }

    /// <summary>
    /// For the engine firing a deferred <paramref name="compound"/>: the expected-approach WAITs among the deferrals it set
    /// aside for the fire (<paramref name="pool"/>) are cancelled by the same rule as at issue, and named in the queue-clear
    /// warning.
    /// </summary>
    internal static void CancelExpectedApproachDeferralsAndWarn(AircraftState aircraft, CompoundCommand compound, List<DeferredDispatch> pool)
    {
        List<DeferredDispatch> cancelled = TakeExpectedApproachDeferrals(compound, pool);
        EmitQueueClearWarning(aircraft, [], cancelled, compound);
    }

    /// <summary>
    /// The queue half of <see cref="DropExpectedApproaches"/>: an applied block already fired and is left alone. A block that
    /// cannot be split (its parsed commands missing or out of line with its tracked ones) is dropped whole when it describes
    /// an EAPP, as <see cref="SplitBlockNonConflicting"/> drops an unsplittable conflicting block.
    /// </summary>
    private static void DropExpectedApproachBlocks(List<CommandBlock> blocks, DispatchContext ctx, List<CommandBlock> dropped)
    {
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            CommandBlock block = blocks[i];
            if (block.IsApplied)
            {
                continue;
            }

            if ((block.ParsedCommands is { } commands) && (commands.Count == block.Commands.Count))
            {
                SplitOutExpectedApproach(blocks, i, commands, ctx, dropped);
            }
            else if (DescribesExpectedApproach(block))
            {
                Log.LogWarning("Dropping unsplittable queued block '{Block}' whole: it holds an expected approach", block.Description);
                dropped.Add(block);
                blocks.RemoveAt(i);
            }
        }
    }

    private static bool DescribesExpectedApproach(CommandBlock block) =>
        (block.ParsedCommands?.Any(c => c is ExpectApproachCommand) == true)
        || block.Description.Contains("EAPP ", StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops the EAPP of <paramref name="blocks"/>[<paramref name="index"/>]: the block whole, or split around it.</summary>
    private static void SplitOutExpectedApproach(
        List<CommandBlock> blocks,
        int index,
        List<ParsedCommand> commands,
        DispatchContext ctx,
        List<CommandBlock> dropped
    )
    {
        List<int> eapp = IndicesWhere(commands, c => c is ExpectApproachCommand);
        if (eapp.Count == 0)
        {
            return;
        }

        CommandBlock block = blocks[index];
        List<int> rest = IndicesWhere(commands, c => c is not ExpectApproachCommand);
        if (rest.Count == 0)
        {
            dropped.Add(block);
            blocks.RemoveAt(index);
            return;
        }

        dropped.Add(RebuildKeeping(block, eapp, ctx));
        blocks[index] = RebuildKeeping(block, rest, ctx);
    }

    private static List<int> IndicesWhere(List<ParsedCommand> commands, Func<ParsedCommand, bool> predicate) =>
        [.. Enumerable.Range(0, commands.Count).Where(i => predicate(commands[i]))];

    /// <summary>Empties <paramref name="queue"/> and returns its unapplied blocks, the ones a reset loses.</summary>
    private static List<CommandBlock> WipeQueue(CommandQueue queue)
    {
        // Every passed block was applied, so scanning from the start reports exactly the unapplied blocks.
        List<CommandBlock> dropped = queue.Blocks.FindAll(b => !b.IsApplied);
        queue.Blocks.Clear();
        return dropped;
    }

    /// <summary>
    /// True for the one phase-transparent command that still owns a control axis: <c>EXP &lt;alt&gt;</c>
    /// assigns an altitude, so it has to supersede conflicting queued vertical blocks rather than
    /// take the queue-preserving fast path. Everything else on the transparent list is either
    /// genuinely dimensionless (squawk, RFIS, bare EXP) or a pattern modifier — and those classify
    /// as <see cref="CommandDimension.All"/>, so clearing on their behalf would wipe the queued
    /// pattern entry they exist to modify.
    /// </summary>
    private static bool NeedsVerticalSupersede(ParsedCommand cmd) => cmd is ExpediteCommand { Altitude: not null };

    /// <summary>
    /// A condition-free block whose every command is phase-transparent (broad
    /// <see cref="CommandDescriber.IsPhaseTransparent"/> list). Such a block leading a
    /// `;`-sequenced compound peels off and applies immediately in
    /// <see cref="DispatchCompoundCore"/> instead of driving the phase gate.
    /// </summary>
    private static bool IsFullyTransparentBlock(ParsedBlock block) =>
        block.Condition is null && block.Commands.Count > 0 && block.Commands.All(IsTransparentCommand);

    /// <summary>
    /// Splits a parallel block that opens with one or more <c>APT</c>s into that leading run and the rest
    /// (<c>APT OAK, ELB 28L 4, CLAND</c> → head <c>APT OAK</c>, tail <c>ELB 28L 4, CLAND</c>), so the
    /// destination is in force before the siblings that read it resolve their runway. Null — no split —
    /// when the block is conditional, holds a single command, opens with anything but <c>APT</c>, or is
    /// <c>APT</c> all through: the tail is never empty, and an all-transparent block belongs to the
    /// <c>;</c>-head peel and the all-transparent fast path instead. Only <c>APT</c> is taken; the rest of
    /// the phase-transparent list is not order-free and keeps its place among its siblings.
    /// </summary>
    private static (ParsedBlock Head, ParsedBlock Tail)? TakeLeadingDestinationChanges(ParsedBlock block)
    {
        if (block.Condition is not null || block.Commands.Count <= 1)
        {
            return null;
        }

        List<ParsedCommand> leading = [.. block.Commands.TakeWhile(cmd => cmd is ChangeDestinationCommand)];
        if (leading.Count == 0 || leading.Count == block.Commands.Count)
        {
            return null;
        }

        return (new ParsedBlock(null, leading), new ParsedBlock(null, [.. block.Commands.Skip(leading.Count)]));
    }

    /// <summary>
    /// Applies a transparent head block immediately and dispatches the rest of the compound fresh, joining
    /// the two responses with <paramref name="successSeparator"/> — <c>" ; then "</c> for a sequential head,
    /// <c>", "</c> for commands peeled off the front of one parallel block, which the RPO typed as one
    /// instant. The head is applied through <see cref="ApplyTransparentCompound"/>, which stops at its first
    /// failing command: a head that fails returns alone, but a multi-command head may already have applied
    /// the commands ahead of the failure. A head that applied is named in the failure of whatever follows it,
    /// so the RPO reads which half of the transmission took effect.
    /// </summary>
    private static CommandResult PeelTransparentHead(
        ParsedBlock head,
        CompoundCommand remainder,
        string successSeparator,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        CommandResult headResult = ApplyTransparentCompound(new CompoundCommand([head]) { SourceText = remainder.SourceText }, aircraft, ctx);
        if (!headResult.Success)
        {
            return headResult;
        }

        CommandResult tailResult = DispatchCompoundCore(remainder, aircraft, AfterDestinationChange(head, aircraft, ctx));
        string headMsg = headResult.Message ?? "";
        if (string.IsNullOrEmpty(headMsg))
        {
            return tailResult;
        }

        return tailResult.Success
            ? tailResult with
            {
                Message = string.IsNullOrEmpty(tailResult.Message) ? headMsg : $"{headMsg}{successSeparator}{tailResult.Message}",
            }
            : tailResult with
            {
                Message = $"{headMsg}; but {tailResult.Message}",
            };
    }

    /// <summary>
    /// <c>APT</c>: the destination change, and for an airborne aircraft the new destination's own ground layout
    /// (<see cref="DispatchContext.LayoutForAirport"/>, by airport, never the nearer of departure and destination), so a
    /// name a following <c>LAND @HELI1</c> resolves is looked up at the airport the aircraft is now bound for. An aircraft
    /// on the ground, or airborne low over the field its layout covers (<see cref="GroundCommandHandler.IsOnFieldForAirTaxi"/>),
    /// keeps that layout: its ground phases run on the field under it.
    /// </summary>
    private static CommandResult ChangeDestination(AircraftState aircraft, ChangeDestinationCommand dest, DispatchContext ctx)
    {
        CommandResult result = FlightPlanCommandHandler.TryChangeDestination(aircraft, dest.Airport);
        if (
            result.Success
            && !aircraft.IsOnGround
            && !IsLowOverItsField(aircraft)
            && (ctx.LayoutForAirport?.Invoke(aircraft.FlightPlan.Destination) is { } layout)
        )
        {
            aircraft.Ground.Layout = layout;
        }

        return result;
    }

    // Only the field elevation is read; the room's active runways are not used.
    /// <summary>Whether <paramref name="aircraft"/> is low over the field its current ground layout covers.</summary>
    private static bool IsLowOverItsField(AircraftState aircraft) =>
        (aircraft.Ground.Layout is { } current)
        && GroundCommandHandler.IsOnFieldForAirTaxi(aircraft, current, BuildMinimalContext(aircraft, ActiveRunways.Empty, current).FieldElevation);

    /// <summary>
    /// The context the rest of a compound runs in after <paramref name="head"/> applied: when the head changed an airborne
    /// aircraft's destination, the ground layout <see cref="ChangeDestination"/> switched it to; otherwise unchanged.
    /// </summary>
    private static DispatchContext AfterDestinationChange(ParsedBlock head, AircraftState aircraft, DispatchContext ctx) =>
        (!aircraft.IsOnGround && head.Commands.Any(cmd => cmd is ChangeDestinationCommand) && (aircraft.Ground.Layout is { } layout))
            ? ctx with
            {
                GroundLayout = layout,
            }
            : ctx;

    private static bool IsAllTransparent(CompoundCommand compound)
    {
        foreach (ParsedBlock block in compound.Blocks)
        {
            if (block.Condition is not null)
            {
                return false;
            }

            foreach (ParsedCommand cmd in block.Commands)
            {
                if (cmd is UnsupportedCommand)
                {
                    return false;
                }

                if (!CommandDescriber.IsPhaseTransparent(CommandDescriber.ToCanonicalType(cmd)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static CommandResult ApplyTransparentCompound(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        // Transparent commands intentionally bypass DCT-fix validation — preserve that
        // by overriding the flag on a per-call basis.
        DispatchContext transparentCtx = ctx with
        {
            ValidateDctFixes = false,
        };
        var messages = new List<string>();
        foreach (ParsedBlock block in compound.Blocks)
        {
            foreach (ParsedCommand cmd in block.Commands)
            {
                CommandResult result = ApplyTransparentCommand(cmd, compound, aircraft, ctx, transparentCtx);
                if (!result.Success)
                {
                    return WithRejectedCommand(result, cmd);
                }

                if (!string.IsNullOrEmpty(result.Message))
                {
                    messages.Add(result.Message);
                }
            }
        }

        return new CommandResult(true, string.Join(", ", messages));
    }

    /// <summary>
    /// Applies one phase-transparent command. An expedite with an altitude is an altitude assignment: on an approach leg it
    /// follows <see cref="ApproachAltitudeVerdict"/> here too, since this fast path never reaches the phase gate or
    /// <see cref="BuildApplyAction"/>. A cancel happens only once the command is known to succeed: it is first validated on a
    /// clone (<see cref="DryRunValidate"/>), and a refusal returns with the approach, its phases and the queue untouched.
    /// </summary>
    private static CommandResult ApplyTransparentCommand(
        ParsedCommand cmd,
        CompoundCommand compound,
        AircraftState aircraft,
        DispatchContext ctx,
        DispatchContext transparentCtx
    )
    {
        ApproachAltitudeOutcome? altitudeVerdict = aircraft.Phases?.CurrentPhase is { } phase
            ? ApproachAltitudeVerdict(cmd, aircraft, phase, ctx)
            : null;
        if ((altitudeVerdict == ApproachAltitudeOutcome.CancelApproach) && (RefusedApproachCancel(cmd, aircraft, transparentCtx) is { } refused))
        {
            return refused;
        }

        if (NeedsVerticalSupersede(cmd))
        {
            List<CommandBlock> preserved = ClearConflictingBlocks(
                aircraft,
                CommandDimension.Vertical,
                ctx,
                preserveTriggeredBlocks: false,
                out List<CommandBlock>? dropped
            );
            EmitQueueClearWarning(aircraft, dropped, [], compound);
            aircraft.Queue.Blocks.AddRange(preserved);
        }

        if (altitudeVerdict == ApproachAltitudeOutcome.KeepAndHold)
        {
            return ApplyAndHoldApproachAltitude(cmd, aircraft, transparentCtx);
        }

        if (altitudeVerdict == ApproachAltitudeOutcome.CancelApproach)
        {
            ClearPhaseChain(aircraft, CommandDescriber.DescribeNatural(cmd));
        }

        return ApplyCommand(cmd, aircraft, transparentCtx);
    }
}

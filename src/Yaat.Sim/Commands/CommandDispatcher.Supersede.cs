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
    /// (<see cref="ApplyOvertakes"/>). Expected approaches are dropped when the delay fires. A compound with a go-around leaves the
    /// waiting on-the-go blocks: that go-around flies them, or replaces them when it takes effect.
    /// </summary>
    public static void SupersedeAtIssue(AircraftState aircraft, CompoundCommand compound, SupersededAxes superseded, DispatchContext ctx)
    {
        if (superseded == SupersededAxes.None)
        {
            return;
        }

        List<DeferredDispatch> cancelled = TakeDeferrals(aircraft.DeferredDispatches, d => IsWaitHolding(d, superseded.Waits));
        bool goesAround = compound.Blocks.Exists(block => (block.Condition is null) && block.Commands.Exists(c => c is GoAroundCommand));
        List<CommandBlock> dropped = PartitionPendingInPlace(aircraft.Queue, superseded, ctx, block => !goesAround || !IsWaitingOnTheGo(block));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);

        var overtake = new Overtake(superseded.Queue, superseded.Waits, SupersederOf(compound))
        {
            KeptLegAxes = superseded.KeptLegAxes,
            KeepsOnTheGo = goesAround,
        };
        StampPendingReactions(aircraft, overtake);
    }

    /// <summary>
    /// The supersede of the commands still inside their reaction delay by a <paramref name="compound"/> that has just dispatched
    /// without one: each is stamped with the axes the compound took at once, its immediate part included
    /// (<see cref="Overtake.CutsImmediatePart"/>). What the compound holds behind a WAIT or a condition has not happened yet and
    /// takes nothing.
    /// </summary>
    internal static void OvertakeAtOnce(AircraftState aircraft, CompoundCommand compound)
    {
        CommandDimension axes = CommandDescriber.GetUnconditionalDimensions(new CompoundCommand(compound.Blocks[..ImmediateBlockCount(compound)]));
        if (axes != CommandDimension.None)
        {
            StampPendingReactions(aircraft, new Overtake(axes, axes, SupersederOf(compound)) { CutsImmediatePart = true });
        }
    }

    private static void StampPendingReactions(AircraftState aircraft, Overtake overtake)
    {
        foreach (DeferredDispatch pending in aircraft.DeferredDispatches.Where(d => d.IsReactionDelay))
        {
            pending.OvertakenBy.Add(overtake);
        }
    }

    /// <summary>How many blocks of <paramref name="compound"/> stand ahead of its first condition or WAIT.</summary>
    private static int ImmediateBlockCount(CompoundCommand compound) =>
        compound.Blocks.TakeWhile(b => (b.Condition is null) && !b.Commands.Exists(c => c is WaitCommand or WaitDistanceCommand)).Count();

    /// <summary>
    /// What <paramref name="pending"/> still dispatches once its overtakes have, in issue order, cut their axes from the part ahead
    /// of the first condition or WAIT. One that had already taken effect (<see cref="Overtake.CutsImmediatePart"/>) cuts from all of
    /// that part. A delayed one leaves the first block, which applies and is then replaced, and what stands behind it, which
    /// <see cref="ApplyOvertakes"/> judges once queued; but when the first block is cut whole, the next one would apply in its
    /// place, so the delayed one's axes go from the blocks behind it here. The rest waits in the queue or as a deferral after the
    /// dispatch, judged there too. The stored payload is left as it is. The first block is the first the dispatcher does not peel
    /// (<see cref="PeeledBlockCount"/>).
    /// </summary>
    internal static OvertakenPayload CutOvertaken(DeferredDispatch pending)
    {
        CompoundCommand payload = pending.Payload;
        int immediate = ImmediateBlockCount(payload);
        int first = PeeledBlockCount(payload, immediate);
        bool losesFirstBlock = (first < immediate) && LosesBlock(pending, payload.Blocks[first]);
        ParsedBlock?[] left = [.. payload.Blocks];
        var cuts = new List<List<ParsedBlock>>(pending.OvertakenBy.Count);
        foreach (Overtake overtake in pending.OvertakenBy)
        {
            if (overtake.CutsImmediatePart)
            {
                cuts.Add(CutBlocks(left, 0, immediate, overtake.QueueAxes, wholeWhenLateral: false));
            }
            else
            {
                cuts.Add(
                    losesFirstBlock ? CutBlocks(left, first + 1, immediate, AxesBehindFirstBlock(overtake, left[first]), wholeWhenLateral: true) : []
                );
            }
        }

        return cuts.TrueForAll(cut => cut.Count == 0)
            ? new OvertakenPayload(payload, cuts)
            : new OvertakenPayload(
                new CompoundCommand([.. left.OfType<ParsedBlock>()]) { SourceText = KeptSourceText(payload, left, immediate) },
                cuts
            );
    }

    /// <summary>
    /// How many of the leading <paramref name="immediate"/> blocks of <paramref name="payload"/> the dispatcher peels off and applies
    /// ahead of the first one that drives it (<see cref="PeelTransparentHead"/>).
    /// </summary>
    internal static int PeeledBlockCount(CompoundCommand payload, int immediate) =>
        payload.Blocks.Take(immediate).TakeWhile(IsFullyTransparentBlock).Count();

    /// <summary>
    /// Whether the overtakes that cut the immediate part leave nothing of <paramref name="block"/>, or only phase-transparent
    /// commands, which the dispatcher peels off: either way the next block applies in its place.
    /// </summary>
    private static bool LosesBlock(DeferredDispatch pending, ParsedBlock block) =>
        block.Commands.TrueForAll(c => IsTransparentCommand(c) || pending.OvertakenBy.Exists(o => o.CutsImmediatePart && Holds(c, o.QueueAxes)));

    /// <summary>
    /// The axes a delayed overtake takes from the blocks behind a lost first block (<see cref="LosesBlock"/>), of which
    /// <paramref name="firstLeft"/> is left so far. One that flies the running leg on (<see cref="Overtake.KeptLegAxes"/>), issued
    /// after that loss, was judged with the next block already first in line: that block may be the leg, so it takes nothing
    /// lateral here and the queue judges the rest.
    /// </summary>
    private static CommandDimension AxesBehindFirstBlock(Overtake overtake, ParsedBlock? firstLeft) =>
        ((overtake.KeptLegAxes is { } keptLegAxes) && ((firstLeft is null) || IsFullyTransparentBlock(firstLeft)))
            ? keptLegAxes & ~CommandDimension.Lateral
            : overtake.QueueAxes;

    private static bool Holds(ParsedCommand command, CommandDimension axes) =>
        (CommandDescriber.GetQueuedCommandDimension(command) & axes) != CommandDimension.None;

    /// <summary>
    /// Takes from the blocks of <paramref name="left"/> between <paramref name="start"/> and <paramref name="end"/> the commands that
    /// would hold one of <paramref name="axes"/> queued, and returns them; a block left with none becomes null. A cut lateral
    /// command takes every later block with it, as a superseded leg does (<see cref="SupersedeScan"/>), and with
    /// <paramref name="wholeWhenLateral"/> the rest of its own block too, as that scan does.
    /// </summary>
    private static List<ParsedBlock> CutBlocks(ParsedBlock?[] left, int start, int end, CommandDimension axes, bool wholeWhenLateral)
    {
        var cut = new List<ParsedBlock>();
        for (int i = start; i < end; i++)
        {
            if (left[i] is not { } block)
            {
                continue;
            }

            bool losesLateral = block.Commands.Exists(c => Holds(c, axes & CommandDimension.Lateral));
            List<ParsedCommand> taken = block.Commands.FindAll(c => (wholeWhenLateral && losesLateral) || Holds(c, axes));
            if (taken.Count == 0)
            {
                continue;
            }

            cut.Add(block with { Commands = taken });
            left[i] = (taken.Count == block.Commands.Count) ? null : block with { Commands = block.Commands.FindAll(c => !Holds(c, axes)) };
            if (losesLateral)
            {
                cut.AddRange(left.Skip(i + 1).OfType<ParsedBlock>());
                Array.Clear(left, i + 1, left.Length - i - 1);
                break;
            }
        }

        return cut;
    }

    /// <summary>
    /// The source text of <paramref name="payload"/> for what is <paramref name="left"/> of its blocks, null where one was cut whole:
    /// what the dispatch queues or defers is recovered from this text after a snapshot restore, which must not bring a cut command
    /// back. The leading <paramref name="immediate"/> blocks are aligned with the text piece by piece; the text of the later ones,
    /// which go all together or not at all, stays as it stands. The whole text when a block cut in part does not line up with it.
    /// </summary>
    private static string? KeptSourceText(CompoundCommand payload, ParsedBlock?[] left, int immediate)
    {
        string[] blockTexts = payload.SourceText?.Split(';') ?? [];
        if (blockTexts.Length < immediate)
        {
            return payload.SourceText;
        }

        var texts = new List<string>();
        for (int i = 0; i < immediate; i++)
        {
            if (left[i] is not { } kept)
            {
                continue;
            }

            if (KeptBlockText(payload.Blocks[i], kept, blockTexts[i]) is not { } text)
            {
                return payload.SourceText;
            }

            texts.Add(text);
        }

        if (left.Skip(immediate).Any(block => block is not null))
        {
            texts.AddRange(blockTexts.Skip(immediate).Select(text => text.Trim()));
        }

        return string.Join("; ", texts);
    }

    /// <summary>
    /// The part of <paramref name="text"/> for what is <paramref name="kept"/> of its block; null when its commands do not line up.
    /// </summary>
    private static string? KeptBlockText(ParsedBlock whole, ParsedBlock kept, string text)
    {
        if (kept.Commands.Count == whole.Commands.Count)
        {
            return text.Trim();
        }

        // Commands typed with only spaces between them are separated as the parse separates them.
        string[] commandTexts =
        [
            .. text.Split(',').SelectMany(t => CommandSchemeParser.ExpandMultiCommand(t.Trim(), FixResolutionContext.ForKeptText(null)).Split(',')),
        ];
        return (commandTexts.Length == whole.Commands.Count)
            ? string.Join(", ", commandTexts.Where((_, c) => kept.Commands.Contains(whole.Commands[c])).Select(t => t.Trim()))
            : null;
    }

    /// <summary>
    /// For the engine, once <paramref name="fired"/> applied: each command issued during its delay
    /// (<see cref="DeferredDispatch.OvertakenBy"/>), in issue order, takes its axes from the unapplied blocks and the WAIT / BEHIND
    /// deferrals that fire itself created (those not in <paramref name="before"/>), with a warning naming what went and was not
    /// re-issued, what it <paramref name="cuts"/> ahead of the dispatch first. Every other transmission's work is untouched.
    /// </summary>
    internal static void ApplyOvertakes(
        AircraftState aircraft,
        DeferredDispatch fired,
        IReadOnlyList<List<ParsedBlock>> cuts,
        PendingBeforeFire before,
        DispatchContext ctx
    )
    {
        foreach ((Overtake overtake, List<ParsedBlock> cut) in fired.OvertakenBy.Zip(cuts))
        {
            List<DeferredDispatch> cancelled = TakeDeferrals(
                aircraft.DeferredDispatches,
                d => !before.Deferrals.Contains(d) && IsWaitHolding(d, overtake.WaitAxes)
            );
            List<CommandBlock> dropped = PartitionPendingInPlace(
                aircraft.Queue,
                overtake.Axes,
                ctx,
                block => (block.TransmissionId > before.LastTransmissionId) && !(overtake.KeepsOnTheGo && IsWaitingOnTheGo(block))
            );
            WarnQueueCleared(aircraft, cut, dropped, cancelled, overtake.By);
        }
    }

    /// <summary>
    /// The warnings of <see cref="ApplyOvertakes"/> for an overtaken deferral that dispatched nothing, its payload cut whole or
    /// refused: what each overtake cut from it is still named.
    /// </summary>
    internal static void WarnOvertakenCuts(AircraftState aircraft, DeferredDispatch fired, IReadOnlyList<List<ParsedBlock>> cuts)
    {
        foreach ((Overtake overtake, List<ParsedBlock> cut) in fired.OvertakenBy.Zip(cuts))
        {
            WarnQueueCleared(aircraft, cut, dropped: [], cancelledDeferrals: [], overtake.By);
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

        return ClearConflictingBlocks(aircraft, AxesTakenBy(compound, aircraft), ctx, ctx.PreserveConditionals, out droppedBlocks);
    }

    /// <summary>
    /// The axes the unconditional blocks of <paramref name="compound"/> take when it is issued to <paramref name="aircraft"/>, with
    /// those it takes from behind the running leg when it flies that leg on, or the route it takes the aircraft off. A runway
    /// assigned in flight leaves the leg and the route as they are (<see cref="OnlyAssignsARunway"/>), so it takes nothing lateral
    /// behind a direct; a lateral plan queued on its own is still replaced.
    /// </summary>
    private static SupersededAxes AxesTakenBy(CompoundCommand compound, AircraftState aircraft)
    {
        CommandDimension axes = CommandDescriber.GetUnconditionalDimensions(compound);
        List<ParsedCommand> commands = [.. compound.Blocks.Where(b => b.Condition is null).SelectMany(b => b.Commands)];
        if (OnlyAssignsARunway(commands, aircraft))
        {
            return SupersededAxes.Both(axes) with { KeptLegAxes = axes & ~CommandDimension.Lateral };
        }

        // An instruction that flies the leg on takes the same axes everywhere: the altitude axis a DEPART claims is for the route
        // it would take the aircraft off, so an altitude waiting on its own stays, as it does behind the leg.
        CommandDimension? keptLegAxes = KeptLegAxesOf(compound, aircraft);
        return new SupersededAxes(keptLegAxes ?? axes, axes)
        {
            KeptLegAxes = keptLegAxes,
            LeftRoute = LeavesRoute(commands, aircraft) ? NavigationCommandHandler.RouteToResume(aircraft) : null,
        };
    }

    /// <summary>
    /// Whether the lateral part of <paramref name="commands"/> is a runway assignment to an airborne aircraft and nothing else. What
    /// a new runway cuts from an active STAR's route is judged where it is cut (<see cref="DropBehindCutFixes"/>).
    /// </summary>
    private static bool OnlyAssignsARunway(List<ParsedCommand> commands, AircraftState aircraft) =>
        !aircraft.IsOnGround
        && commands.Exists(c => c is AssignRunwayCommand)
        && commands.TrueForAll(c => (c is AssignRunwayCommand) || ((CommandDescriber.GetCommandDimension(c) & CommandDimension.Lateral) == 0));

    /// <summary>
    /// Whether one of <paramref name="commands"/> is meant to take the aircraft off the route it flies: a lateral instruction that
    /// does not fly that route on (<see cref="FliesRunningLegOn"/>). An approach clearance is not one, since the route may lead to
    /// the approach, nor is a climb via or descend via, which is flown along the route, nor a runway assigned in flight: what that
    /// cuts is judged where it is cut (<see cref="DropBehindCutFixes"/>).
    /// </summary>
    internal static bool LeavesRoute(IEnumerable<ParsedCommand> commands, AircraftState aircraft) =>
        commands.Any(c =>
            ((CommandDescriber.GetCommandDimension(c) & CommandDimension.Lateral) != 0)
            && !CommandDescriber.IsApproachCommand(c)
            && (c is not (ClimbViaCommand or DescendViaCommand or DescendViaExceptSpeedCommand))
            && !((c is AssignRunwayCommand) && !aircraft.IsOnGround)
            && !FliesRunningLegOn(c, aircraft)
        );

    /// <summary>
    /// For an instruction that has just cut fixes from the route without leaving it (a DEPART from an earlier fix, another runway's
    /// transition): drops what waited behind the cut (<see cref="CommandQueue.TakeBehindCutFixes"/>), with the queue-clear warning
    /// naming <paramref name="cutBy"/>. A name of <paramref name="before"/> still on the route is not cut.
    /// </summary>
    internal static void DropBehindCutFixes(AircraftState aircraft, IReadOnlyList<NavigationTarget> before, string cutBy)
    {
        List<NavigationTarget> cut = [.. before.Where(t => !CommandQueue.HoldsFix(aircraft.Targets.NavigationRoute, t.Name))];
        if (cut.Count > 0)
        {
            WarnLost(aircraft, aircraft.Queue.TakeBehindCutFixes(cut).Select(DescribeQueueBlock), cutBy);
        }
    }

    /// <summary>
    /// <paramref name="via"/>, the result of a climb via or descend via <paramref name="command"/>, once it has cancelled the speeds
    /// still waiting for a fix of the route, as it cancels the one in force (7110.65 5-7-1): each goes with the queue-clear warning,
    /// and what else waited for that fix stays (<see cref="CancelSpeedsAt"/>). What stands behind the clearance in its own line is a
    /// later instruction and stays too.
    /// </summary>
    private static CommandResult CancellingWaitingSpeeds(CommandResult via, ParsedCommand command, AircraftState aircraft, DispatchContext ctx)
    {
        if (!via.Success)
        {
            return via;
        }

        CommandQueue queue = aircraft.Queue;
        List<NavigationTarget> route = NavigationCommandHandler.RouteToResume(aircraft);
        var lost = new List<string>();
        foreach (CommandBlock gate in queue.Blocks.FindAll(b => CommandQueue.WaitsForFixOf(b, route)))
        {
            lost.AddRange(CancelSpeedsAt(gate, queue, ctx));
        }

        WarnLost(aircraft, lost, CommandDescriber.DescribeCommand(command));
        return via;
    }

    /// <summary>
    /// Cancels the speeds that wait for the condition of <paramref name="gate"/> and returns them described. The rest of a block that
    /// holds more than a speed stays; when a speed was all it held, its condition passes to the part behind it
    /// (<see cref="CommandQueue.RemovePassingItsCondition"/>), which is judged the same way, unless it stands behind the instruction
    /// being carried out (<see cref="CommandQueue.IsBehindApplying"/>).
    /// </summary>
    private static List<string> CancelSpeedsAt(CommandBlock gate, CommandQueue queue, DispatchContext ctx)
    {
        var lost = new List<string>();
        CommandBlock? block = gate;
        while ((block is not null) && !queue.IsBehindApplying(block))
        {
            (CommandBlock? speeds, CommandBlock? rest) = SplitSpeeds(block, ctx);
            if (speeds is not null)
            {
                lost.Add(DescribeQueueBlock(speeds));
            }

            if (rest is not null)
            {
                queue.Blocks[queue.Blocks.IndexOf(block)] = rest;
                break;
            }

            block = queue.RemovePassingItsCondition(block);
        }

        return lost;
    }

    /// <summary>
    /// <paramref name="block"/> in two: its commands that are a speed and nothing else, and the others; either is null when it has
    /// none. A restored block not yet parsed again goes whole, when a speed is all it holds.
    /// </summary>
    private static (CommandBlock? Speeds, CommandBlock? Others) SplitSpeeds(CommandBlock block, DispatchContext ctx)
    {
        if ((block.ParsedCommands is not { } parsed) || (parsed.Count != block.Commands.Count))
        {
            return (block.Dimensions == CommandDimension.Speed) ? (block, null) : (null, block);
        }

        List<int> speeds = IndicesWhere(parsed, c => CommandDescriber.GetQueuedCommandDimension(c) == CommandDimension.Speed);
        if (speeds.Count == 0)
        {
            return (null, block);
        }

        List<int> rest = [.. Enumerable.Range(0, parsed.Count).Except(speeds)];
        return (rest.Count == 0) ? (block, null) : (RebuildKeeping(block, speeds, ctx), RebuildKeeping(block, rest, ctx));
    }

    private static void WarnLost(AircraftState aircraft, IEnumerable<string> lost, string by)
    {
        string names = string.Join(", ", lost);
        if (names.Length > 0)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {by} (lost: {names})");
        }
    }

    /// <summary>
    /// <see cref="SupersededAxes.KeptLegAxes"/> for <paramref name="compound"/>: null when it holds no lateral command, or one that
    /// replaces the leg. A command that flies the leg on takes the pending lateral work behind it and nothing else, whatever other
    /// axis it claims, so a DEPART leaves the altitude waiting for its fix.
    /// </summary>
    private static CommandDimension? KeptLegAxesOf(CompoundCommand compound, AircraftState aircraft)
    {
        ILookup<bool, ParsedCommand> commands = compound
            .Blocks.Where(b => b.Condition is null)
            .SelectMany(b => b.Commands)
            .ToLookup(c => (CommandDescriber.GetCommandDimension(c) & CommandDimension.Lateral) != 0);
        return (commands[true].Any() && commands[true].All(c => FliesRunningLegOn(c, aircraft)))
            ? commands[false].Aggregate(CommandDimension.Lateral, (axes, c) => axes | CommandDescriber.GetCommandDimension(c))
            : null;
    }

    /// <summary>
    /// Whether <paramref name="command"/> leaves the aircraft flying the route it is on: a direct appended to it (ADCT, ADCTF), or a
    /// DEPART from a fix ahead on it, which a flown-route alias still to be picked always names. With no route to fly the same
    /// commands replace the leg.
    /// </summary>
    private static bool FliesRunningLegOn(ParsedCommand command, AircraftState aircraft) =>
        aircraft.Targets.HasRouteToFly
        && command switch
        {
            AppendDirectToCommand or AppendForceDirectToCommand or DepartFixCommand { AliasText: not null } => true,
            DepartFixCommand depart => CommandQueue.HoldsFix(aircraft.Targets.NavigationRoute, depart.FixName),
            _ => false,
        };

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
                Log.DroppingUnsplittableQueuedBlockWholeIt(block.Description);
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
    /// assigns an altitude, so it has to supersede conflicting queued vertical blocks and WAITs rather than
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
    /// Applies one phase-transparent command. An expedite with an altitude is an altitude assignment: it drops the queued altitude
    /// work and the pending WAIT / BEHIND deferrals that hold one (<see cref="SupersedeForExpedite"/>). On an approach leg it
    /// follows <see cref="ApproachAltitudeVerdict"/> here too, since this fast path never reaches the phase gate or
    /// <see cref="BuildApplyAction"/>. Nothing is cancelled or dropped until the command is known to succeed
    /// (<see cref="RefusedTransparentAltitude"/>): a refusal returns with the approach, its phases, the queue and the WAITs untouched.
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
        if (RefusedTransparentAltitude(cmd, altitudeVerdict, aircraft, transparentCtx) is { } refused)
        {
            return refused;
        }

        if (NeedsVerticalSupersede(cmd))
        {
            SupersedeForExpedite(compound, aircraft, ctx);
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

    /// <summary>
    /// The refusal of a transparent command that would supersede altitude work or cancel the approach, found on a clone before either
    /// happens (<see cref="RefusedApproachCancel"/> for the approach); null when it would succeed, and for any other command.
    /// </summary>
    private static CommandResult? RefusedTransparentAltitude(
        ParsedCommand cmd,
        ApproachAltitudeOutcome? verdict,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        if (verdict == ApproachAltitudeOutcome.CancelApproach)
        {
            return RefusedApproachCancel(cmd, aircraft, ctx);
        }

        if (!NeedsVerticalSupersede(cmd))
        {
            return null;
        }

        CommandResult result = ApplyCommand(cmd, CloneForDryRun(aircraft, ctx), DryRunContext(ctx));
        return result.Success ? null : result;
    }

    /// <summary>
    /// The supersede of an altitude expedite: the queued altitude work and the WAIT / BEHIND deferrals that hold one go, with one
    /// warning. Fired from a deferral, it keeps the queued conditionals and those deferrals, as any other altitude does.
    /// </summary>
    private static void SupersedeForExpedite(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        List<CommandBlock> preserved = ClearConflictingBlocks(
            aircraft,
            SupersededAxes.Both(CommandDimension.Vertical),
            ctx,
            ctx.PreserveConditionals,
            out List<CommandBlock> dropped
        );
        List<DeferredDispatch> cancelled = ctx.PreserveConditionals
            ? []
            : TakeDeferrals(aircraft.DeferredDispatches, d => IsWaitHolding(d, CommandDimension.Vertical));
        EmitQueueClearWarning(aircraft, dropped, cancelled, compound);
        aircraft.Queue.Blocks.AddRange(preserved);
    }
}

internal static partial class CommandDispatcherSupersedeLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping unsplittable queued block '{Block}' whole: it holds an expected approach")]
    internal static partial void DroppingUnsplittableQueuedBlockWholeIt(this ILogger logger, string block);
}

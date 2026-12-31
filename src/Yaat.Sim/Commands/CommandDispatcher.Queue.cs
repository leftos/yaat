using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

/// <summary>Applies, enqueues and partitions command blocks on the aircraft command queue.</summary>
public static partial class CommandDispatcher
{
    private static CommandResult ApplyBlock(CommandBlock block, AircraftState aircraft)
    {
        block.IsApplied = true;
        CommandBlock? previous = aircraft.Queue.Applying;
        aircraft.Queue.Applying = block;
        CommandResult? result;
        try
        {
            result = block.ApplyAction?.Invoke(aircraft, false);
        }
        finally
        {
            aircraft.Queue.Applying = previous;
        }

        if (result is not null && !result.Success)
        {
            return result;
        }

        if (result?.Message is not null)
        {
            block.NaturalDescription = result.Message;
        }

        TrackApplied(aircraft, block);

        return result ?? new CommandResult(true);
    }

    /// <summary>
    /// Starts the tracking of a block that just applied: its immediate commands are done, and each direct or CFIX takes the fix it is
    /// finished at (<see cref="TrackedCommand.CompletesAtFix"/>). Both apply paths, the dispatch and the queue, go through here.
    /// </summary>
    internal static void TrackApplied(AircraftState aircraft, CommandBlock block)
    {
        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.Type == TrackedCommandType.Immediate)
            {
                cmd.IsComplete = true;
            }
        }

        StampCompletionFixes(block);
        List<NavigationTarget> route = NavigationCommandHandler.EffectiveRoute(aircraft);
        foreach (TrackedCommand cmd in block.Commands)
        {
            // The apply put nothing there to fly to, so no sequencing will ever note it.
            cmd.HasReachedFix = (cmd.CompletesAtFix is { } fix) && !CommandQueue.HoldsFix(route, fix);
        }
    }

    /// <summary>Writes the fix each command of <paramref name="block"/> is finished at, when its parsed commands line up with them.</summary>
    private static void StampCompletionFixes(CommandBlock block)
    {
        if ((block.ParsedCommands is not { } parsed) || (parsed.Count != block.Commands.Count))
        {
            return;
        }

        for (int i = 0; i < parsed.Count; i++)
        {
            block.Commands[i].CompletesAtFix = CommandDescriber.CompletionFixOf(parsed[i]);
        }
    }

    /// <summary>
    /// Builds CommandBlocks from parsed blocks starting at <paramref name="startIndex"/>
    /// and appends them to the aircraft's command queue. Returns natural-language messages
    /// for each enqueued block.
    /// </summary>
    /// <summary>
    /// Removes pending queue blocks whose dimensions conflict with the incoming command,
    /// preserving non-conflicting blocks. For each transmission's applied frontier, marks conflicting
    /// tracked commands as complete (superseded). Returns the preserved blocks (removed
    /// from the queue) so the caller can re-append them after enqueueing new blocks.
    /// <paramref name="droppedBlocks"/> receives every pending block that was lost outright
    /// (full conflict), so callers can warn the RPO. Partial splits — where
    /// some commands in a block were preserved — are NOT reported, since the queued
    /// instruction survived in modified form. Already-applied
    /// blocks are likewise NOT reported: their effect already took hold (e.g. a chain of
    /// CFIX crossing restrictions stamped on the route, or an earlier DM/SPEED), so
    /// superseding them is not a loss the RPO needs to re-issue.
    /// </summary>
    private static List<CommandBlock> ClearConflictingBlocks(
        AircraftState aircraft,
        SupersededAxes incoming,
        DispatchContext ctx,
        bool preserveTriggeredBlocks,
        out List<CommandBlock> droppedBlocks
    )
    {
        CommandQueue queue = aircraft.Queue;
        droppedBlocks = [];

        if (preserveTriggeredBlocks)
        {
            return PartitionQueue(queue, incoming, ctx, preserveTriggeredBlocks, droppedBlocks);
        }

        // A compound that claims no axis (a bare WAIT or WAITD, SQ; WAIT n) instructs nothing, so it conflicts with nothing
        // queued: the queue stays as it is.
        if (incoming.Queue == CommandDimension.None)
        {
            return [];
        }

        // An instruction on every axis still goes command by command: only a reset clears everything, and that is decided
        // before this is called (ClearForIncoming).
        return PartitionQueue(queue, incoming, ctx, preserveTriggeredBlocks: false, droppedBlocks);
    }

    /// <summary>
    /// The per-block half of <see cref="ClearConflictingBlocks"/>. Passed blocks stay in place. Each transmission's applied
    /// frontier stays in place too, with its conflicting tracked commands marked complete (superseded): partitioning it
    /// would split it and re-queue it as a block that holds its chain until the rest of it finishes. Every other block is
    /// removed and returned when it survives (whole or split), or reported in <paramref name="droppedBlocks"/> when it is an
    /// unapplied block lost outright. A frontier still flying a lateral leg the incoming instruction replaces takes the rest of
    /// its chain with it, and one the instruction flies on keeps it (<see cref="SupersedeScan"/>).
    /// </summary>
    private static List<CommandBlock> PartitionQueue(
        CommandQueue queue,
        SupersededAxes incoming,
        DispatchContext ctx,
        bool preserveTriggeredBlocks,
        List<CommandBlock> droppedBlocks
    )
    {
        var kept = new List<CommandBlock>();
        var preserved = new List<CommandBlock>();
        var scan = new SupersedeScan(incoming, ctx, preserveTriggeredBlocks);
        foreach (CommandBlock block in queue.Blocks)
        {
            if (IsKeptInPlace(queue, block))
            {
                scan.NoteRunningLeg(queue, block);
                MarkSupersededCommands(block, scan.AxesOfFrontier(block));
                kept.Add(block);
                continue;
            }

            if (scan.Judge(block) is { } survivor)
            {
                preserved.Add(survivor);
            }
            else if (!block.IsApplied)
            {
                // Already-applied blocks have delivered their effect; superseding them is not a
                // loss (e.g. a chain of CFIX restrictions already stamped on the route), so drop
                // them silently. Only not-yet-applied queued work is reported as lost.
                droppedBlocks.Add(block);
            }
        }

        queue.Blocks.Clear();
        queue.Blocks.AddRange(kept);
        return preserved;
    }

    /// <summary>
    /// The partition of a supersede at issue, where the incoming instruction has not taken effect yet: only the unapplied blocks
    /// <paramref name="isInScope"/> admits are judged, as <see cref="PartitionQueue"/> judges them with no conditional preserved, and
    /// each survivor keeps its place. Every other block stays exactly as it is, its tracked commands unmarked: a running leg the
    /// incoming instruction will replace is flown on, but what waits behind it is lost now. Returns the blocks lost outright.
    /// </summary>
    private static List<CommandBlock> PartitionPendingInPlace(
        CommandQueue queue,
        SupersededAxes incoming,
        DispatchContext ctx,
        Predicate<CommandBlock> isInScope
    )
    {
        var dropped = new List<CommandBlock>();
        if (incoming.Queue == CommandDimension.None)
        {
            return dropped;
        }

        var left = new List<CommandBlock>(queue.Blocks.Count);
        var scan = new SupersedeScan(incoming, ctx, preserveTriggeredBlocks: false);
        foreach (CommandBlock block in queue.Blocks)
        {
            if (block.IsApplied || !isInScope(block))
            {
                scan.NoteRunningLeg(queue, block);
                left.Add(block);
            }
            else if (scan.Judge(block) is { } survivor)
            {
                left.Add(survivor);
            }
            else
            {
                dropped.Add(block);
            }
        }

        queue.Blocks.Clear();
        queue.Blocks.AddRange(left);
        return dropped;
    }

    /// <summary>
    /// One supersede's pass over the queue, block by block in queue order (which is chain order). A chain whose pending lateral part
    /// the incoming instruction supersedes loses that block whole and every unapplied block after it, their altitude and speed
    /// parts included: none is split off. A chain whose lateral leg is running loses every unapplied block behind that leg the
    /// same way, so none starts because the leg was replaced. A firing deferral still keeps the conditionals among them
    /// (<see cref="IsPreservedWhole"/>). An instruction that flies the running leg on (<see cref="SupersededAxes.KeptLegAxes"/>)
    /// leaves that leg as it is and takes only those axes from what waits behind it. A chain whose direct has finished loses, when
    /// the instruction takes the aircraft off the route (<see cref="SupersededAxes.LeftRoute"/>), its first block still waiting for a
    /// fix of that route and every unapplied block after it.
    /// </summary>
    private sealed class SupersedeScan(SupersededAxes incoming, DispatchContext ctx, bool preserveTriggeredBlocks)
    {
        private readonly HashSet<int> _supersededChains = [];
        private readonly HashSet<int> _keptLegChains = [];

        /// <summary>
        /// Notes the chain of <paramref name="block"/> when it is a running leg (<see cref="IsRunningLeg"/>) an incoming lateral
        /// instruction replaces or flies on. Asked before the leg's commands are marked complete.
        /// </summary>
        public void NoteRunningLeg(CommandQueue queue, CommandBlock block)
        {
            NoteFinishedDirect(block);
            if (((incoming.Queue & CommandDimension.Lateral) != 0) && IsRunningLeg(queue, block))
            {
                HashSet<int> chains = (incoming.KeptLegAxes is null) ? _supersededChains : _keptLegChains;
                chains.Add(block.TransmissionId);
            }
        }

        /// <summary>
        /// Notes the chain of <paramref name="block"/> when its direct has finished and the instruction flies on the route that direct
        /// gave: what is left of the chain is judged as it was behind the running leg.
        /// </summary>
        private void NoteFinishedDirect(CommandBlock block)
        {
            if ((incoming.KeptLegAxes is not null) && block.FollowsFinishedDirect)
            {
                _keptLegChains.Add(block.TransmissionId);
            }
        }

        /// <summary>The axes taken from the commands of an applied frontier: never the lateral one of a leg flown on.</summary>
        public CommandDimension AxesOfFrontier(CommandBlock frontier) =>
            _keptLegChains.Contains(frontier.TransmissionId) ? AxesOn(frontier) & ~CommandDimension.Lateral : incoming.Queue;

        private CommandDimension AxesOn(CommandBlock block) =>
            ((incoming.KeptLegAxes is { } keptLegAxes) && _keptLegChains.Contains(block.TransmissionId)) ? keptLegAxes : incoming.Queue;

        private bool IsLostWithRoute(CommandBlock block) =>
            (incoming.LeftRoute is { } route)
            && block.FollowsFinishedDirect
            && CommandQueue.WaitsForFixOf(block, route)
            && !IsPreservedWhole(block, preserveTriggeredBlocks);

        /// <summary>What is left of <paramref name="block"/>, or null when it is lost.</summary>
        public CommandBlock? Judge(CommandBlock block)
        {
            NoteFinishedDirect(block);
            CommandDimension axes = AxesOn(block);
            if (IsLaterallySuperseded(block, axes, preserveTriggeredBlocks) || IsLostWithRoute(block))
            {
                _supersededChains.Add(block.TransmissionId);
            }

            return (!block.IsApplied && _supersededChains.Contains(block.TransmissionId) && !IsPreservedWhole(block, preserveTriggeredBlocks))
                ? null
                : SurvivorOf(block, axes, ctx, preserveTriggeredBlocks);
        }
    }

    /// <summary>A passed block, or a transmission's applied frontier: both stay where they are in the queue.</summary>
    private static bool IsKeptInPlace(CommandQueue queue, CommandBlock block) => block.IsPassed || (block.IsApplied && queue.IsFrontier(block));

    /// <summary>
    /// What is left of <paramref name="block"/> once the incoming dimensions take theirs: the block whole, when a firing
    /// deferral preserves it as a pending conditional, else its non-conflicting split, or null. A JRADO, JRADI, JAWY or DEPART
    /// follow-on, and the direct queued for the departure turn gate, are part of an immediate instruction rather than a
    /// conditional, so they are split like any other block.
    /// </summary>
    private static CommandBlock? SurvivorOf(
        CommandBlock block,
        CommandDimension incomingDimensions,
        DispatchContext ctx,
        bool preserveTriggeredBlocks
    ) => IsPreservedWhole(block, preserveTriggeredBlocks) ? block : SplitBlockNonConflicting(block, incomingDimensions, ctx);

    /// <summary>
    /// A pending conditional a firing deferral keeps verbatim; never a JRADO, JRADI, JAWY or DEPART follow-on, nor the direct the
    /// takeoff-clearance fold queues for the departure turn gate (<c>CTO, DCTF SUNOL</c>): both are part of an immediate
    /// instruction rather than a conditional the controller typed.
    /// </summary>
    private static bool IsPreservedWhole(CommandBlock block, bool preserveTriggeredBlocks) =>
        preserveTriggeredBlocks && (block.Trigger is { Type: not BlockTriggerType.AfterDepartureTurnGate }) && !block.IsNavigationFollowUp;

    /// <summary>
    /// An unapplied block whose lateral part an incoming lateral instruction supersedes. Blocks with no transmission id
    /// (hand-built, or restored from before ids) form no chain whose rest could be dropped.
    /// </summary>
    private static bool IsLaterallySuperseded(CommandBlock block, CommandDimension incomingDimensions, bool preserveTriggeredBlocks) =>
        ((incomingDimensions & CommandDimension.Lateral) != 0)
        && !block.IsApplied
        && (block.TransmissionId != 0)
        && ((block.Dimensions & CommandDimension.Lateral) != 0)
        && !IsPreservedWhole(block, preserveTriggeredBlocks);

    /// <summary>
    /// A transmission's applied frontier still flying a lateral command. Blocks with no transmission id form no chain, as in
    /// <see cref="IsLaterallySuperseded"/>.
    /// </summary>
    private static bool IsRunningLeg(CommandQueue queue, CommandBlock block) =>
        block.IsApplied
        && !block.IsPassed
        && (block.TransmissionId != 0)
        && queue.IsFrontier(block)
        && block.Commands.Exists(c => !c.IsComplete && ((CommandDescriber.GetDimension(c.Type) & CommandDimension.Lateral) != 0));

    /// <summary>
    /// Marks an applied frontier's tracked commands the incoming dimensions take over as complete (superseded); a passed
    /// block's commands are already complete or past caring. GetDimension(TrackedCommandType) can never yield Ground — no
    /// tracked type is a surface command — so an incoming Ground marks nothing here by design; the surface half of a
    /// supersede is decided per command in SplitBlockNonConflicting, against the queued dimension.
    /// </summary>
    private static void MarkSupersededCommands(CommandBlock block, CommandDimension incomingDimensions)
    {
        if (block.IsPassed)
        {
            return;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (!cmd.IsComplete && (CommandDescriber.GetDimension(cmd.Type) & incomingDimensions) != 0)
            {
                cmd.IsComplete = true;
            }
        }
    }

    /// <summary>
    /// Hands back the id a refused transmission took, and forgets that transmission as the source of a DVIA or CVIA or a
    /// speed it applied before the refusal: the next transmission takes the same id, and a CFIX in it must not read the
    /// earlier via clearance as its own, nor a via or approach clearance in it read the earlier speed as restated with it.
    /// The speed half is defensive: no current dispatch shape applies a speed and then refuses the transmission (a
    /// phase-less dispatch dry-runs its first block before applying anything, and a tower driver's block is applied on a
    /// dry-run copy first, so a sibling refused there refuses the transmission before anything applies); only a copy that
    /// diverges from the aircraft lets a speed sibling apply ahead of a later sibling's failure.
    /// </summary>
    private static void RewindTransmission(AircraftState aircraft, int lastTransmissionId)
    {
        aircraft.Queue.RewindTransmissionId(lastTransmissionId);
        if (aircraft.Targets.AssignedSpeedTransmissionId > lastTransmissionId)
        {
            aircraft.Targets.AssignedSpeedTransmissionId = lastTransmissionId;
        }

        if (aircraft.Procedure.StarViaTransmissionId > lastTransmissionId)
        {
            aircraft.Procedure.StarViaTransmissionId = null;
        }

        if (aircraft.Procedure.ClimbViaTransmissionId > lastTransmissionId)
        {
            aircraft.Procedure.ClimbViaTransmissionId = null;
        }
    }

    private static string DescribeQueueBlock(CommandBlock block) =>
        !string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription;

    /// <summary>A cancelled deferral as the controller typed it, gate included (<c>WAIT 30 TAXI M4 M1</c>), else its payload.</summary>
    private static string DescribeDeferral(DeferredDispatch deferral) =>
        !string.IsNullOrEmpty(deferral.SourceText)
            ? deferral.SourceText
            : string.Join("; ", deferral.Payload.Blocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeCommand))));

    /// <summary>
    /// Append a "queue cleared" warning to <paramref name="aircraft"/>'s PendingWarnings
    /// when the dispatcher silently dropped one or more queued blocks. The warning lists
    /// what was lost so an RPO can re-issue any instructions that mattered.
    ///
    /// Suppresses dropped blocks the incoming compound re-issues: one whose description equals
    /// one of the incoming blocks, or an unconditional one each of whose commands appears among
    /// the incoming compound's unconditional commands (<c>HS B</c> queued, <c>TAXIAUTO 30, HS B</c>
    /// sent; a conditional <c>AT B HS C</c> does not re-issue a queued <c>HS C</c>). This makes
    /// re-sending an instruction silent rather than emitting a spurious "lost: …" warning that
    /// names exactly what the user just re-issued. Every cancelled deferral in
    /// <paramref name="cancelledDeferrals"/> is named, after the dropped blocks.
    /// </summary>
    private static void EmitQueueClearWarning(
        AircraftState aircraft,
        List<CommandBlock> dropped,
        List<DeferredDispatch> cancelledDeferrals,
        CompoundCommand compound
    )
    {
        if ((dropped.Count == 0) && (cancelledDeferrals.Count == 0))
        {
            return;
        }

        WarnQueueCleared(aircraft, cut: [], dropped, cancelledDeferrals, SupersederOf(compound));
    }

    /// <summary>
    /// What the queue-clear warning needs of the superseding command: its name (as typed, else its first command described), and
    /// the blocks and unconditional commands it re-issues.
    /// </summary>
    private static Superseder SupersederOf(CompoundCommand compound) =>
        new(
            compound.SourceText ?? CommandDescriber.DescribeNatural(compound.Blocks[0].Commands[0]),
            [.. ComputeIncomingBlockDescriptions(compound)],
            [.. compound.Blocks.Where(b => b.Condition is null).SelectMany(b => b.Commands).Select(CommandDescriber.DescribeCommand)]
        );

    /// <summary>
    /// The warning of <see cref="EmitQueueClearWarning"/> for a superseding command known by its <see cref="Superseder"/>: none
    /// when everything lost was re-issued by it. What it <paramref name="cut"/> from a command before that dispatched comes first.
    /// </summary>
    private static void WarnQueueCleared(
        AircraftState aircraft,
        List<ParsedBlock> cut,
        List<CommandBlock> dropped,
        List<DeferredDispatch> cancelledDeferrals,
        Superseder by
    )
    {
        List<string> lost =
        [
            .. cut.Where(b => !IsReissued(b, by)).Select(DescribeParsedBlock),
            .. dropped
                .Where(b =>
                    !by.Blocks.Contains(DescribeQueueBlock(b), StringComparer.OrdinalIgnoreCase) && !IsReissuedByIncomingCommands(b, by.Commands)
                )
                .Select(DescribeQueueBlock),
            .. cancelledDeferrals.Select(DescribeDeferral),
        ];
        if (lost.Count > 0)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {by.Name} (lost: {string.Join(", ", lost)})");
        }
    }

    /// <summary>A parsed block as <see cref="CreateBlock"/> would describe it queued.</summary>
    private static string DescribeParsedBlock(ParsedBlock block) =>
        BuildConditionLabels(block.Condition).DescriptionPrefix + string.Join(", ", block.Commands.Select(CommandDescriber.DescribeCommand));

    /// <summary>Whether <paramref name="by"/> re-issues a block cut before it was queued, by the rule for a dropped queued one.</summary>
    private static bool IsReissued(ParsedBlock block, Superseder by) =>
        by.Blocks.Contains(DescribeParsedBlock(block), StringComparer.OrdinalIgnoreCase)
        || (
            (block.Condition is null)
            && block.Commands.TrueForAll(c => by.Commands.Contains(CommandDescriber.DescribeCommand(c), StringComparer.OrdinalIgnoreCase))
        );

    /// <summary>
    /// Whether every command of an unconditional dropped block is among <paramref name="incomingCommands"/>. A triggered
    /// block is re-issued only with its condition, which the whole-block description match covers; a block restored
    /// from a snapshot before rehydration has no parsed commands and is matched by description alone.
    /// </summary>
    private static bool IsReissuedByIncomingCommands(CommandBlock block, IReadOnlyList<string> incomingCommands) =>
        (block.Trigger is null)
        && block.ParsedCommands is { Count: > 0 } commands
        && commands.All(c => incomingCommands.Contains(CommandDescriber.DescribeCommand(c), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Mirrors the block-description format produced by <see cref="EnqueueBlocks"/> so the
    /// "queue cleared" warning can suppress entries that the same dispatch is about to
    /// re-enqueue. Keep this in sync with the <c>blockDesc</c> construction there.
    /// </summary>
    private static HashSet<string> ComputeIncomingBlockDescriptions(CompoundCommand compound)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ParsedBlock pb in compound.Blocks)
        {
            string blockDesc = string.Join(", ", pb.Commands.Select(CommandDescriber.DescribeCommand));
            blockDesc = pb.Condition switch
            {
                LevelCondition lv => $"at {lv.Altitude}ft: {blockDesc}",
                AtFixCondition at => $"at {FormatAtLabel(at)}: {blockDesc}",
                AtGroundEntityCondition ge => $"at {FormatGroundLabel(ge)}: {blockDesc}",
                GiveWayCondition gw => $"giveway {gw.TargetCallsign}: {blockDesc}",
                DistanceFinalCondition df => $"at {df.DistanceNm}nm final: {blockDesc}",
                _ => blockDesc,
            };
            set.Add(blockDesc);
        }
        return set;
    }

    /// <summary>
    /// Returns a version of the block with only the non-conflicting commands, or null
    /// if all commands conflict. If no commands conflict, returns the original block.
    /// For partial conflicts, rebuilds the block from the remaining ParsedCommands.
    /// </summary>
    /// <summary>
    /// The condition label a queued block's descriptions are prefixed with — <c>("at OAK: ", "At OAK: ")</c> for
    /// <c>AT OAK …</c>, both empty for an unconditional block. Carried as one value so <see cref="CreateBlock"/> stays
    /// inside the positional-parameter budget.
    /// </summary>
    private readonly record struct BlockLabels(string DescriptionPrefix, string NaturalPrefix);

    /// <summary>
    /// Maps a block's parsed condition to the label its descriptions are prefixed with. The sole source of those
    /// prefixes: <see cref="CreateBlock"/> stores them on the block so a supersede-split can re-apply them verbatim
    /// rather than re-deriving them from the (lossy) <see cref="BlockTrigger"/>.
    /// </summary>
    private static BlockLabels BuildConditionLabels(BlockCondition? condition)
    {
        switch (condition)
        {
            case LevelCondition lv:
                return new BlockLabels($"at {lv.Altitude}ft: ", $"At {lv.Altitude:N0} ft: ");
            case AtFixCondition at:
            {
                string atLabel = FormatAtLabel(at);
                return new BlockLabels($"at {atLabel}: ", $"At {atLabel}: ");
            }
            case AtGroundEntityCondition ge:
            {
                string geLabel = FormatGroundLabel(ge);
                return new BlockLabels($"at {geLabel}: ", $"At {geLabel}: ");
            }
            case GiveWayCondition gw:
                return new BlockLabels($"giveway {gw.TargetCallsign}: ", $"After {gw.TargetCallsign} passes: ");
            case DistanceFinalCondition df:
                return new BlockLabels($"at {df.DistanceNm}nm final: ", $"At {df.DistanceNm}nm final: ");
            case OnHoldShortCondition:
                return new BlockLabels("on hold-short: ", "Once holding short: ");
            case OnTheGoCondition:
                return new BlockLabels("on the go: ", "On the go: ");
            case OnHandoffCondition:
                return new BlockLabels("on handoff: ", "On handoff: ");
            case AtDepartureTurnGateCondition:
                return new BlockLabels("after the departure turn: ", "After the departure turn: ");
            default:
                return new BlockLabels("", "");
        }
    }

    /// <summary>
    /// The single construction point for queued <see cref="CommandBlock"/>s. Everything derivable from the block's
    /// parsed commands — <see cref="CommandBlock.Commands"/>, <see cref="CommandBlock.Dimensions"/>,
    /// <see cref="CommandBlock.HasTrackCommand"/>, <see cref="CommandBlock.IsWaitBlock"/>, and the command list behind
    /// <see cref="CommandBlock.ApplyAction"/> — is derived here, so the enqueue path and the supersede-split path
    /// cannot drift apart.
    /// </summary>
    /// <remarks>
    /// Track commands (HO/TRACK/DROP/…) have no arm in <see cref="ApplyCommand"/>. They stay in
    /// <see cref="CommandBlock.ParsedCommands"/>, where <c>SimulationEngine.ProcessTriggeredTrackBlocks</c> reads them
    /// at trigger-fire time, but are kept out of the <see cref="CommandBlock.ApplyAction"/> so a triggered block never
    /// reaches <see cref="ApplyCommand"/>'s no-dispatcher-arm default.
    ///
    /// A caller rebuilding an existing block must copy that block's live wait countdown and
    /// <see cref="CommandBlock.TrackApplied"/> guard across afterwards: both are per-block runtime state and cannot be
    /// derived from the commands.
    /// </remarks>
    private static CommandBlock CreateBlock(
        List<ParsedCommand> parsedCommands,
        BlockTrigger? trigger,
        BlockLabels labels,
        string? sourceCommandText,
        DispatchContext ctx
    )
    {
        bool hasTrackCommand = parsedCommands.Exists(TrackEngine.IsTrackCommand);
        List<ParsedCommand> applyCommands = hasTrackCommand ? [.. parsedCommands.Where(c => !TrackEngine.IsTrackCommand(c))] : parsedCommands;

        var tracked = new List<TrackedCommand>(parsedCommands.Count);
        foreach (ParsedCommand cmd in parsedCommands)
        {
            tracked.Add(new TrackedCommand { Type = CommandDescriber.ClassifyCommand(cmd) });
        }

        CommandDimension dimensions = AggregateDimensions(parsedCommands);

        // Sum all leading waits — `AT A WAIT 5 WAIT 10 <cmd>` merges two WaitCommands into one block.
        double waitSeconds = parsedCommands.OfType<WaitCommand>().Sum(w => w.Seconds);
        double waitDistanceNm = parsedCommands.OfType<WaitDistanceCommand>().Sum(w => w.DistanceNm);
        bool hasWait = parsedCommands.Exists(c => c is WaitCommand or WaitDistanceCommand);

        string description = labels.DescriptionPrefix + string.Join(", ", parsedCommands.Select(CommandDescriber.DescribeCommand));
        string naturalDescription = labels.NaturalPrefix + string.Join(", ", parsedCommands.Select(CommandDescriber.DescribeNatural));

        var block = new CommandBlock
        {
            Trigger = trigger,
            ParsedCommands = [.. parsedCommands],
            Commands = tracked,
            Dimensions = dimensions,
            Description = description,
            NaturalDescription = naturalDescription,
            DescriptionPrefix = labels.DescriptionPrefix,
            NaturalDescriptionPrefix = labels.NaturalPrefix,
            IsWaitBlock = hasWait,
            WaitRemainingSeconds = waitSeconds,
            WaitRemainingDistanceNm = waitDistanceNm,
            SourceCommandText = sourceCommandText,
            HasTrackCommand = hasTrackCommand,
            HasDeleteCommand = parsedCommands.Exists(c => c is DeleteCommand),
            IsScenarioScripted = ctx.IsScenarioScripted,
            IsControllerAi = ctx.IsControllerAi,
            FacilityHint = ctx.FacilityHint,
            TransmissionId = ctx.TransmissionId,
            GivenInTransmission = ctx.GivenInTransmission,
            CrossingsClearedInTransmission = ctx.CrossingsClearedInTransmission,
            CrossFeedsFollowingClearance = ctx.CrossFeedsFollowingClearance,
            RunwaysCrossedInTransmission = ctx.RunwaysCrossedInTransmission,
        };
        block.ApplyAction = BuildApplyAction(applyCommands, ctx, block);
        return block;
    }

    /// <summary>
    /// Rebuilds the non-serialized halves of a queued block after a snapshot restore:
    /// <see cref="CommandBlock.ParsedCommands"/> and <see cref="CommandBlock.ApplyAction"/>. Both are
    /// closures/objects that only exist in the dispatch that created the block, so a restored block used
    /// to reach its turn, mark itself applied, and silently do nothing — the queued instruction vanished
    /// across every rewind and bug-bundle replay.
    ///
    /// Recovery re-parses <see cref="CommandBlock.SourceCommandText"/> (the same durable text the track
    /// path and the pattern pre-arm already recover from) and picks this block's sub-block by matching
    /// the serialized <see cref="CommandBlock.Description"/> against each candidate's regenerated
    /// description — longest match wins, so a candidate that is a suffix of another can't shadow it.
    ///
    /// A block may hold fewer commands than the candidate it came from: a leading <c>APT</c> is peeled off
    /// the front of its block before the rest is dispatched, and the remainder keeps the whole original
    /// source text. So each candidate is matched on its last <see cref="CommandBlock.Commands"/><c>.Count</c>
    /// commands — that list of <see cref="TrackedCommand"/>s is serialized (<c>CommandBlockDto.Commands</c>),
    /// one entry per parsed command, so it survives the restore and says how many commands this block holds.
    /// Returns false when the text no longer parses or no candidate matches (the caller warns).
    /// </summary>
    internal static bool RehydrateRestoredBlock(CommandBlock block, AircraftState aircraft, DispatchContext ctx)
    {
        if (ParseKeptText(block.SourceCommandText, aircraft) is not { } compound)
        {
            return false;
        }

        // The navigation verbs that queue a *follow-up* block (JRADO/JRADI/JAWY intercept, DEPART reach-fix)
        // rehydrate from their own factory instead: their dispatch arm sets the immediate half and enqueues
        // the follow-up, so applying the re-parsed instruction would queue a second block rather than rebuild
        // this one. The trigger is the serialized one and is left alone.
        if (TryRebuildQueuedNavigationBlock(block, compound))
        {
            return true;
        }

        if (MatchFoldedOrUnfolded(block, compound) is not { } matched)
        {
            return false;
        }

        // Mirror CreateBlock: track commands stay out of the ApplyAction (they have no ApplyCommand arm
        // and are dispatched by SimulationEngine.ProcessTriggeredTrackBlocks) but stay in ParsedCommands.
        // The crossings cleared in the transmission are the block's own serialized facts, as CreateBlock wrote them.
        var applyCommands = matched.Where(c => !TrackEngine.IsTrackCommand(c)).ToList();
        block.ParsedCommands = matched;
        DispatchContext blockCtx = ctx with
        {
            CrossingsClearedInTransmission = block.CrossingsClearedInTransmission,
            CrossFeedsFollowingClearance = block.CrossFeedsFollowingClearance,
            FacilityHint = block.FacilityHint ?? ctx.FacilityHint,
        };
        block.ApplyAction = BuildApplyAction(applyCommands, blockCtx, block);

        // Dimensions is a coarse pre-filter derived from the commands, not durable state, so the live table
        // wins over the value the writing build serialized: a snapshot taken before surface clearances
        // narrowed from All to Ground would otherwise restore a taxi block that still wipes airborne work.
        block.Dimensions = AggregateDimensions(matched);
        return true;
    }

    /// <summary>A queued block's source text parsed again; null when there is none or it no longer parses.</summary>
    private static CompoundCommand? ParseKeptText(string? text, AircraftState aircraft)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(
            text,
            aircraft.FlightPlan.Route,
            ctx: FixResolutionContext.ForKeptText(aircraft.FlightPlan)
        );
        return parsed.IsSuccess ? parsed.Value : null;
    }

    /// <summary>The commands of a restored <paramref name="block"/> not yet built again, from its source text; null when it names none.</summary>
    private static List<ParsedCommand>? CommandsFromSource(CommandBlock block, AircraftState aircraft) =>
        (ParseKeptText(block.SourceCommandText, aircraft) is { } compound) ? MatchFoldedOrUnfolded(block, compound) : null;

    /// <summary>
    /// The commands <paramref name="block"/> holds, matched in the folded <paramref name="compound"/> first (the block was
    /// queued from the folded transmission: unfolded, a queued "CTO, DCT SUNOL" would match its bare DCT), then in the unfolded
    /// one, which is how a build before the takeoff-clearance fold queued it ([CTO, FH 270]). A fold that refuses leaves only
    /// the unfolded parse. Null when neither matches.
    /// </summary>
    private static List<ParsedCommand>? MatchFoldedOrUnfolded(CommandBlock block, CompoundCommand compound)
    {
        CompoundCommand folded = compound;
        List<ParsedCommand>? matched = (RewriteTypedBlocks(ref folded) is null) ? MatchSourceBlock(block, folded) : null;
        return matched ?? MatchSourceBlock(block, compound);
    }

    /// <summary>
    /// The commands <paramref name="block"/> holds, from the block of <paramref name="compound"/> (re-parsed from its source
    /// text) it came from: each candidate is matched on its last <see cref="CommandBlock.Commands"/><c>.Count</c> commands
    /// against the block's description, longest match winning and, between equal matches (a transmission that repeats a
    /// block), the earliest, whose commands are the same. So the match cannot place a block in its transmission, and
    /// nothing reads that from it. Null when none matches.
    /// </summary>
    private static List<ParsedCommand>? MatchSourceBlock(CommandBlock block, CompoundCommand compound)
    {
        int commandCount = block.Commands.Count;
        List<ParsedCommand>? matched = null;
        int matchedLength = -1;
        foreach (ParsedBlock candidate in compound.Blocks)
        {
            if (commandCount == 0 || candidate.Commands.Count < commandCount)
            {
                continue;
            }

            List<ParsedCommand> suffix = [.. candidate.Commands.Skip(candidate.Commands.Count - commandCount)];
            string candidateDescription = string.Join(", ", suffix.Select(CommandDescriber.DescribeCommand));
            if (candidateDescription.Length > matchedLength && block.Description.EndsWith(candidateDescription, StringComparison.Ordinal))
            {
                matched = suffix;
                matchedLength = candidateDescription.Length;
            }
        }

        return matched;
    }

    /// <summary>
    /// Rebuilds a restored follow-up block queued by <see cref="NavigationCommandHandler"/> (JRADO/JRADI/JAWY
    /// intercept, DEPART reach-fix) from the same factory that built it live. The source text is the
    /// instruction's own canonical text, so the re-parsed command is the *instruction*, not the block's
    /// follow-on action — applying it would set the immediate half and queue a second block.
    ///
    /// The block's <see cref="CommandBlock.Description"/> identifies the follow-up, since the four factories
    /// render it from the instruction alone: a block carrying the same instruction behind a condition
    /// (e.g. <c>AT FIXIE JRADO OAK090</c>) or as an unconditional instruction block has a different
    /// description and keeps the ordinary rebuilt-ApplyAction path. A JAWY block's description names the fix
    /// sequence, which is rebuilt from the block's saved trigger and matched against that same saved
    /// description.
    /// </summary>
    private static bool TryRebuildQueuedNavigationBlock(CommandBlock block, CompoundCommand compound)
    {
        if (compound.Blocks.Count != 1 || compound.Blocks[0].Commands.Count != 1)
        {
            return false;
        }

        ParsedCommand command = compound.Blocks[0].Commands[0];

        // A JAWY block's fix sequence is rebuilt from its trigger, and the saved description picks which of the
        // candidate sequences it was. When nothing matches — a conditional JAWY block, say — this method returns
        // false and the ordinary text-match path in the caller runs instead.
        if (command is JoinAirwayCommand jawy && RebuildRestoredAirwayBlock(jawy, block) is { } airway)
        {
            CopyRebuiltNavigationBlock(block, airway);
            return true;
        }

        CommandBlock? rebuilt = command switch
        {
            JoinRadialOutboundCommand jrado => NavigationCommandHandler.BuildJradoInterceptBlock(jrado, block.TransmissionId),
            JoinRadialInboundCommand jradi => NavigationCommandHandler.BuildJradiInterceptBlock(jradi, block.TransmissionId),
            DepartFixCommand depart => NavigationCommandHandler.BuildDepartBlock(depart, block.TransmissionId),
            _ => null,
        };

        if (rebuilt is null || !string.Equals(rebuilt.Description, block.Description, StringComparison.Ordinal))
        {
            return false;
        }

        CopyRebuiltNavigationBlock(block, rebuilt);
        return true;
    }

    /// <summary>Takes the rebuilt candidate's runtime halves onto the restored block; the trigger stays as serialized.</summary>
    private static void CopyRebuiltNavigationBlock(CommandBlock block, CommandBlock rebuilt)
    {
        block.ParsedCommands = rebuilt.ParsedCommands;
        block.ApplyAction = rebuilt.ApplyAction;
        block.Dimensions = rebuilt.Dimensions;
    }

    private static CommandBlock? RebuildRestoredAirwayBlock(JoinAirwayCommand jawy, CommandBlock block)
    {
        if (block.Trigger is not { } trigger)
        {
            return null;
        }

        foreach (NavigationCommandHandler.AirwayInterceptPlan plan in NavigationCommandHandler.PlanAirwayInterceptsFromTrigger(jawy, trigger))
        {
            CommandBlock candidate = NavigationCommandHandler.BuildAirwayInterceptBlock(jawy, plan, block.TransmissionId);
            if (string.Equals(candidate.Description, block.Description, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// The union of what a block's commands seize when they fire — <see cref="CommandBlock.Dimensions"/>. A coarse
    /// pre-filter only: once it reports an overlap, <see cref="SplitBlockNonConflicting"/> re-tests command by
    /// command. Derived here for both writers (<see cref="CreateBlock"/> and <see cref="RehydrateRestoredBlock"/>)
    /// so the rule has one definition.
    /// </summary>
    private static CommandDimension AggregateDimensions(List<ParsedCommand> parsedCommands)
    {
        CommandDimension dimensions = CommandDimension.None;
        foreach (ParsedCommand cmd in parsedCommands)
        {
            dimensions |= CommandDescriber.GetCommandDimension(cmd);
        }

        return dimensions;
    }

    private static CommandBlock? SplitBlockNonConflicting(CommandBlock block, CommandDimension conflictingDims, DispatchContext ctx)
    {
        // If the block has no dimensional overlap at all, keep it entirely
        if ((block.Dimensions & conflictingDims) == 0)
        {
            return block;
        }

        // If we can't split (no ParsedCommands stored), the whole block conflicts
        if (block.ParsedCommands is null || block.ParsedCommands.Count != block.Commands.Count)
        {
            return null;
        }

        // Find which command indices to keep. This reads GetQueuedCommandDimension — what the command occupies while
        // it waits — not GetDimension(TrackedCommandType), which reports None for every verb that classifies as
        // Immediate. A block whose aggregate Dimensions say "conflict" must not then keep every one of its commands:
        // that is how a queued pattern entry used to survive the vector that replaced its lateral plan, and fire the
        // moment the superseded DCT ahead of it was marked complete.
        var keepIndices = new List<int>();
        for (int i = 0; i < block.Commands.Count; i++)
        {
            if ((CommandDescriber.GetQueuedCommandDimension(block.ParsedCommands[i]) & conflictingDims) == 0)
            {
                keepIndices.Add(i);
            }
        }

        if (keepIndices.Count == 0)
        {
            return null;
        }

        if (keepIndices.Count == block.Commands.Count)
        {
            return block;
        }

        return RebuildKeeping(block, keepIndices, ctx);
    }

    /// <summary>
    /// <paramref name="block"/> rebuilt with only the commands at <paramref name="keepIndices"/>, its runtime state carried
    /// over. <paramref name="block"/>'s ParsedCommands must line up with its Commands.
    /// </summary>
    private static CommandBlock RebuildKeeping(CommandBlock block, List<int> keepIndices, DispatchContext ctx)
    {
        // Rebuild a new block with only the kept commands, keeping the condition label ("at OAK: ") that
        // tells the controller when the survivors will fire.
        List<ParsedCommand> parsed =
            block.ParsedCommands ?? throw new InvalidOperationException($"{block.Description}: a block without parsed commands cannot be split");
        var keptParsed = keepIndices.Select(i => parsed[i]).ToList();
        var labels = new BlockLabels(block.DescriptionPrefix, block.NaturalDescriptionPrefix);

        // The kept commands still belong to the transmission that queued them, not to the superseding one.
        CommandBlock rebuilt = CreateBlock(
            keptParsed,
            block.Trigger,
            labels,
            block.SourceCommandText,
            ctx with
            {
                TransmissionId = block.TransmissionId,
                GivenInTransmission = block.GivenInTransmission,
                CrossingsClearedInTransmission = block.CrossingsClearedInTransmission,
                CrossFeedsFollowingClearance = block.CrossFeedsFollowingClearance,
                RunwaysCrossedInTransmission = block.RunwaysCrossedInTransmission,
                FacilityHint = block.FacilityHint,
            }
        );

        // Runtime state the surviving commands cannot describe, which CreateBlock returns defaulted: a partially-elapsed wait, the
        // guard that stops an already-dispatched track command from firing twice, and how far the block's trigger has progressed.
        //
        // The trigger flags matter most: TriggerMet is a latch because IsTriggerMet goes false again once the aircraft flies past the
        // fix, so a rebuilt block that forgets it re-arms against a condition that has already happened: it never completes and pins
        // the queue behind it, or re-applies its commands if the trigger can still evaluate true.
        rebuilt.WaitRemainingSeconds = block.WaitRemainingSeconds;
        rebuilt.WaitRemainingDistanceNm = block.WaitRemainingDistanceNm;
        rebuilt.TrackApplied = block.TrackApplied;
        rebuilt.WaitingForRelease = block.WaitingForRelease;
        rebuilt.IsWaitCounting = block.IsWaitCounting;
        rebuilt.IsApplied = block.IsApplied;
        rebuilt.IsPassed = block.IsPassed;
        rebuilt.FollowsFinishedDirect = block.FollowsFinishedDirect;
        rebuilt.TriggerMet = block.TriggerMet;
        rebuilt.TriggerCrossingObserved = block.TriggerCrossingObserved;
        rebuilt.TriggerTerminatorObserved = block.TriggerTerminatorObserved;
        rebuilt.TriggerClimbObserved = block.TriggerClimbObserved;
        rebuilt.TriggerDepartureEnd = block.TriggerDepartureEnd;
        rebuilt.TriggerPatternExitObserved = block.TriggerPatternExitObserved;
        rebuilt.TriggerMissed = block.TriggerMissed;
        rebuilt.TriggerClosestApproach = block.TriggerClosestApproach;
        if (rebuilt.IsApplied)
        {
            StampCompletionFixes(rebuilt);
            foreach (string fix in block.Commands.Where(c => c.HasReachedFix).Select(c => c.CompletesAtFix).OfType<string>())
            {
                rebuilt.Commands.ForEach(c => c.MarkReached(fix));
            }
        }

        return rebuilt;
    }

    /// <summary>
    /// Enqueues the blocks of <paramref name="compound"/> from <paramref name="startIndex"/>. With
    /// <paramref name="firstBlockChainCleared"/> the chain was cleared for the first enqueued block after its dry run passed,
    /// so that block alone applies without DCT-fix validation (its typed fixes were judged on the pre-clear state); later
    /// blocks of the transmission keep validation on.
    /// </summary>
    private static List<string> EnqueueBlocks(
        CompoundCommand compound,
        int startIndex,
        AircraftState aircraft,
        DispatchContext ctx,
        bool firstBlockChainCleared
    )
    {
        var messages = new List<string>();

        for (int i = startIndex; i < compound.Blocks.Count; i++)
        {
            ParsedBlock parsedBlock = compound.Blocks[i];

            BlockTrigger? trigger = ConvertCondition(parsedBlock.Condition, aircraft, ctx);
            if (trigger is null && parsedBlock.Condition is AtGroundEntityCondition unresolved)
            {
                aircraft.PendingWarnings.Add($"AT ground entity not found: {FormatGroundLabel(unresolved)}");
                continue;
            }

            BlockLabels labels = BuildConditionLabels(parsedBlock.Condition);
            DispatchContext blockCtx = ForTransmissionBlock(ctx, compound.Blocks, i);
            if (firstBlockChainCleared && (i == startIndex))
            {
                blockCtx = blockCtx with { ValidateDctFixes = false };
            }

            CommandBlock commandBlock = CreateBlock([.. parsedBlock.Commands], trigger, labels, compound.SourceText, blockCtx);

            aircraft.Queue.Blocks.Add(commandBlock);
            messages.Add(commandBlock.NaturalDescription);
        }

        return messages;
    }

    private static BlockTrigger? ConvertCondition(BlockCondition? condition, AircraftState aircraft, DispatchContext ctx)
    {
        return condition switch
        {
            LevelCondition lv => new BlockTrigger { Type = BlockTriggerType.ReachAltitude, Altitude = lv.Altitude },
            AtFixCondition { Radial: { } radial, Distance: { } dist } at => ConvertFrdCondition(at, radial, dist),
            AtFixCondition { Radial: { } radial } at => new BlockTrigger
            {
                Type = BlockTriggerType.InterceptRadial,
                FixName = at.FixName,
                FixLat = at.Lat,
                FixLon = at.Lon,
                TrueRadial = NavigationCommandHandler.RadialToTrue(at.FixName, at.Lat, at.Lon, radial),
                IssuedRadial = radial,
            },
            AtFixCondition at => new BlockTrigger
            {
                Type = BlockTriggerType.ReachFix,
                FixName = at.FixName,
                FixLat = at.Lat,
                FixLon = at.Lon,
            },
            AtGroundEntityCondition ge => ConvertGroundEntityCondition(ge, aircraft, ctx),
            GiveWayCondition gw => new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = gw.TargetCallsign },
            DistanceFinalCondition df => new BlockTrigger { Type = BlockTriggerType.DistanceFinal, DistanceFinalNm = df.DistanceNm },
            OnHandoffCondition => new BlockTrigger { Type = BlockTriggerType.OnHandoff },
            OnHoldShortCondition => new BlockTrigger { Type = BlockTriggerType.EnteringHoldingAfterExit },
            OnTheGoCondition => new BlockTrigger { Type = BlockTriggerType.AfterCycleTerminator },
            AtDepartureTurnGateCondition => new BlockTrigger { Type = BlockTriggerType.AfterDepartureTurnGate },
            _ => null,
        };
    }

    private static BlockTrigger? ConvertGroundEntityCondition(AtGroundEntityCondition ge, AircraftState aircraft, DispatchContext ctx)
    {
        AirportGroundLayout? layout = aircraft.Ground.Layout ?? ctx.GroundLayout;
        if (layout is null)
        {
            return null;
        }

        switch (ge.Kind)
        {
            case GroundEntityKind.Spot:
            {
                GroundNode? node = layout.FindSpotNodeByName(ge.Token) ?? layout.FindSpotByName(ge.Token);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundEntityToken = ge.Token,
                };
            }
            case GroundEntityKind.Parking:
            {
                GroundNode? node = layout.FindParkingByName(ge.Token);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundEntityToken = ge.Token,
                };
            }
            case GroundEntityKind.Intersection:
            {
                if (ge.SecondTaxiway is null)
                {
                    return null;
                }
                GroundNode? node = layout.FindIntersectionNode(ge.Token, ge.SecondTaxiway, aircraft.Position);
                if (node is null)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundNodeId = node.Id,
                    FixLat = node.Position.Lat,
                    FixLon = node.Position.Lon,
                    GroundTaxiwayName = ge.Token,
                    GroundEntityToken = $"{ge.Token}/{ge.SecondTaxiway}",
                };
            }
            case GroundEntityKind.Taxiway:
            {
                if (layout.GetNodesOnTaxiway(ge.Token).Count == 0)
                {
                    return null;
                }
                return new BlockTrigger
                {
                    Type = BlockTriggerType.AtGroundEntity,
                    GroundKind = ge.Kind,
                    GroundTaxiwayName = ge.Token,
                    GroundEntityToken = ge.Token,
                };
            }
            default:
                return null;
        }
    }

    private static BlockTrigger ConvertFrdCondition(AtFixCondition at, int radial, int dist)
    {
        TrueHeading trueBearing = NavigationCommandHandler.RadialToTrueBearing(at.FixName, at.Lat, at.Lon, radial);
        (double targetLat, double targetLon) = GeoMath.ProjectPointRaw(at.Lat, at.Lon, trueBearing.Degrees, dist);
        return new BlockTrigger
        {
            Type = BlockTriggerType.ReachFrdPoint,
            FixName = at.FixName,
            FixLat = at.Lat,
            FixLon = at.Lon,
            TrueRadial = NavigationCommandHandler.ToWholeTrueRadial(trueBearing),
            IssuedRadial = radial,
            DistanceNm = dist,
            TargetLat = targetLat,
            TargetLon = targetLon,
        };
    }

    private static string FormatAtLabel(AtFixCondition at)
    {
        if (at.Radial is { } radial && at.Distance is { } dist)
        {
            return $"{at.FixName} R{radial:D3} D{dist:D3}";
        }

        if (at.Radial is { } r)
        {
            return $"{at.FixName} R{r:D3}";
        }

        return at.FixName;
    }

    private static string FormatGroundLabel(AtGroundEntityCondition ge) =>
        ge.Kind switch
        {
            GroundEntityKind.Taxiway => $"taxi {ge.Token}",
            GroundEntityKind.Spot => $"spot {ge.Token}",
            GroundEntityKind.Parking => $"parking {ge.Token}",
            GroundEntityKind.Intersection => $"intersection {ge.Token}/{ge.SecondTaxiway}",
            _ => ge.Token,
        };
}

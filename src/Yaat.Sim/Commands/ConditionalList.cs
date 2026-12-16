using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>
/// What an entry in the unified conditional list refers to.
/// </summary>
public enum ConditionalEntryKind
{
    /// <summary>A transmission's applied-but-incomplete frontier block. Shown as [Active], not deletable.</summary>
    ActiveBlock,

    /// <summary>A pending precondition-gated queue block (AT / ONHO / ATFN / LV / …).</summary>
    QueueBlock,

    /// <summary>A pending deferred dispatch (WAIT / WAITD / BEHIND).</summary>
    Deferred,
}

/// <summary>
/// One entry in an aircraft's unified conditional list.
/// </summary>
/// <param name="Kind">Whether this is the active block, a pending queue block, or a deferred dispatch.</param>
/// <param name="Number">1-based delete index; 0 for the (non-deletable) active block.</param>
/// <param name="Description">Human-readable description, condition included; DELAT's reply quotes it.</param>
/// <param name="QueueBlockIndex">Absolute index into <c>aircraft.Queue.Blocks</c> when this is a queue/active entry; otherwise null.</param>
/// <param name="DeferredIndex">Index into <c>aircraft.DeferredDispatches</c> when this is a deferred entry; otherwise null.</param>
public readonly record struct ConditionalEntry(ConditionalEntryKind Kind, int Number, string Description, int? QueueBlockIndex, int? DeferredIndex);

/// <summary>
/// Single source of truth for an aircraft's "conditional list" — the pending,
/// precondition-gated work it will execute later. This unifies two storage mechanisms:
/// precondition-gated <see cref="CommandQueue"/> blocks (AT / ONHO / ATFN / LV / …) and
/// <see cref="DeferredDispatch"/>es (WAIT / WAITD / BEHIND). It feeds the SHOWAT/SHOWCOND
/// listing, the "Pending Cmds" client column, and DELAT/DELCOND deletion so all three
/// agree on numbering and contents.
///
/// Numbering: the active blocks (one per transmission running one) are shown but not numbered; pending queue blocks are
/// numbered 1..k in queue order; deferred dispatches continue k+1..m in insertion order.
/// Automatic pilot-reaction-delay deferrals (<see cref="DeferredDispatch.IsReactionDelay"/>)
/// are internal timers, not controller-authored conditionals, and are omitted.
/// </summary>
public static class ConditionalList
{
    /// <summary>
    /// Enumerate the aircraft's conditional list: which entries there are, in order, with their numbers.
    /// <see cref="Items"/> says what each one waits on.
    /// </summary>
    public static List<ConditionalEntry> Enumerate(AircraftState aircraft)
    {
        var entries = new List<ConditionalEntry>();
        CommandQueue queue = aircraft.Queue;

        int number = 1;
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsPassed || (block.IsApplied && block.AllComplete))
            {
                continue; // finished — nothing pending
            }

            string desc = Describe(block);
            if (string.IsNullOrEmpty(desc))
            {
                continue;
            }

            // A transmission's applied-but-incomplete frontier is executing now: shown as [Active],
            // not deletable. Everything else (an unapplied trigger at a chain's head, or any block
            // behind it) is a pending conditional, numbered and deletable.
            if (block.IsApplied && queue.IsFrontier(block))
            {
                entries.Add(new ConditionalEntry(ConditionalEntryKind.ActiveBlock, 0, desc, i, null));
            }
            else
            {
                entries.Add(new ConditionalEntry(ConditionalEntryKind.QueueBlock, number, desc, i, null));
                number++;
            }
        }

        AddDeferredEntries(aircraft, entries, number);
        return entries;
    }

    private static void AddDeferredEntries(AircraftState aircraft, List<ConditionalEntry> entries, int firstNumber)
    {
        int number = firstNumber;
        for (int j = 0; j < aircraft.DeferredDispatches.Count; j++)
        {
            DeferredDispatch d = aircraft.DeferredDispatches[j];
            if (d.IsReactionDelay)
            {
                continue;
            }

            entries.Add(new ConditionalEntry(ConditionalEntryKind.Deferred, number, DescribeDeferred(d), null, j));
            number++;
        }
    }

    /// <summary>
    /// The conditional list with what each entry waits on, in <see cref="Enumerate"/>'s order and numbering.
    /// <paramref name="nowSeconds"/> is the scenario clock: a running timer is given as the scenario second it ends, which
    /// stays the same while it counts down.
    /// </summary>
    public static List<PendingCommandItem> Items(AircraftState aircraft, double nowSeconds)
    {
        List<ConditionalEntry> entries = Enumerate(aircraft);
        var items = new List<PendingCommandItem>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            items.Add(
                entries[i].DeferredIndex is { } deferredIndex
                    ? DeferredItem(aircraft, aircraft.DeferredDispatches[deferredIndex], entries[i].Number, nowSeconds)
                    : BlockItem(aircraft, entries, i, nowSeconds)
            );
        }

        return items;
    }

    /// <summary>
    /// Render the conditional list as display lines: "[Active] …" for each active block and
    /// "[n] reason: …" for each numbered entry. Empty when there is nothing pending.
    /// </summary>
    public static List<string> ToLines(AircraftState aircraft, double nowSeconds) =>
        Items(aircraft, nowSeconds).ConvertAll(item => PendingCommandText.Line(item, nowSeconds));

    /// <summary>
    /// Outcome of a <see cref="Delete"/> call. <see cref="DeletableCount"/> is the number of
    /// deletable entries that were present (for range/empty messaging by callers).
    /// </summary>
    public readonly record struct DeleteResult(bool Success, int DeletedCount, string? Description, int DeletableCount);

    /// <summary>
    /// Delete a conditional by its 1-based <paramref name="number"/>, or all deletable
    /// conditionals when null. Spans both pending queue blocks and deferred dispatches so
    /// "delete conditional #" reaches either kind. Reaction-delay deferrals are never deleted.
    /// Shared by the live handler and the replay applier so both stay deterministic.
    /// </summary>
    public static DeleteResult Delete(AircraftState aircraft, int? number)
    {
        var deletable = Enumerate(aircraft).Where(e => e.Kind != ConditionalEntryKind.ActiveBlock).ToList();
        if (deletable.Count == 0)
        {
            return new DeleteResult(false, 0, null, 0);
        }

        if (number is null)
        {
            return DeleteAll(aircraft, deletable);
        }

        ConditionalEntry? match = null;
        foreach (ConditionalEntry e in deletable)
        {
            if (e.Number == number.Value)
            {
                match = e;
                break;
            }
        }

        if ((match is not { } entry) || !RemoveEntry(aircraft, entry))
        {
            return new DeleteResult(false, 0, null, deletable.Count);
        }

        return new DeleteResult(true, 1, entry.Description, deletable.Count);
    }

    private static DeleteResult DeleteAll(AircraftState aircraft, List<ConditionalEntry> deletable)
    {
        // Remove every deletable queue block (descending index so earlier removals don't
        // shift later ones) plus all controller-authored deferrals. The executing [Active]
        // block is excluded from `deletable`, so it is preserved.
        var queueIndices = deletable.Where(e => e.QueueBlockIndex is int).Select(e => e.QueueBlockIndex!.Value).OrderByDescending(x => x).ToList();
        foreach (int qi in queueIndices)
        {
            aircraft.Queue.Blocks.RemoveAt(qi);
        }

        int beforeDeferred = aircraft.DeferredDispatches.Count;
        aircraft.DeferredDispatches.RemoveAll(d => !d.IsReactionDelay);
        int removedDeferred = beforeDeferred - aircraft.DeferredDispatches.Count;

        return new DeleteResult(true, queueIndices.Count + removedDeferred, null, deletable.Count);
    }

    /// <summary>Removes the deferral or queue block the entry stands for; false when it has neither.</summary>
    private static bool RemoveEntry(AircraftState aircraft, ConditionalEntry entry)
    {
        if ((entry.Kind == ConditionalEntryKind.Deferred) && (entry.DeferredIndex is int di))
        {
            aircraft.DeferredDispatches.RemoveAt(di);
            return true;
        }

        if (entry.QueueBlockIndex is int qi)
        {
            aircraft.Queue.Blocks.RemoveAt(qi);
            return true;
        }

        return false;
    }

    private static string Describe(CommandBlock block) =>
        RunwayIdentifier.ToDisplayDesignator(!string.IsNullOrEmpty(block.NaturalDescription) ? block.NaturalDescription : block.Description);

    private static string DescribeDeferred(DeferredDispatch d) =>
        d.GiveWayTarget is not null ? $"behind {d.GiveWayTarget}: {DescribePayload(d)}" : $"waiting: {DescribePayload(d)}";

    private static string DescribePayload(DeferredDispatch d) =>
        string.Join(
            "; then ",
            CommandDispatcher
                .DeferredPayloadAsFired(d.Payload)
                .Blocks.Select(b => string.Join(", ", b.Commands.Select(CommandDescriber.DescribeNatural)))
        );

    private static PendingCommandItem DeferredItem(AircraftState aircraft, DeferredDispatch d, int number, double nowSeconds)
    {
        bool isTimed = (d.GiveWayTarget is null) && !d.IsDistanceBased && (d.RemainingSeconds > 0);
        return isTimed
            ? new PendingCommandItem(number, "", DescribePayload(d), FiresAt(nowSeconds, d.RemainingSeconds))
            : new PendingCommandItem(number, UntimedDeferredReason(aircraft, d), DescribePayload(d), null);
    }

    private static string UntimedDeferredReason(AircraftState aircraft, DeferredDispatch d)
    {
        if (d.GiveWayTarget is not null)
        {
            return $"after {d.GiveWayTarget} passes";
        }

        if (d.IsDistanceBased)
        {
            return PendingCommandText.DistanceReason(d.RemainingDistanceNm);
        }

        // An expired command still listed waits on the tug: the engine holds a scripted one until the pushback ends.
        return aircraft.Phases?.CurrentPhase is PushbackPhase ? "after pushback" : PendingCommandText.NextReason;
    }

    private static double FiresAt(double nowSeconds, double remainingSeconds) => Math.Round(nowSeconds + remainingSeconds, 2);

    private static PendingCommandItem BlockItem(AircraftState aircraft, List<ConditionalEntry> entries, int position, double nowSeconds)
    {
        ConditionalEntry entry = entries[position];
        CommandBlock block = BlockOf(aircraft, entry);
        (string? condition, string command) = SplitCondition(block, entry.Description);

        // CheckWaitComplete counts the seconds before the distance, so a block with both shows its seconds first.
        if (block.IsWaitCounting && (block.WaitRemainingSeconds > 0))
        {
            string timed = block.IsApplied ? PendingCommandText.ActiveReason : "";
            return new PendingCommandItem(entry.Number, timed, command, FiresAt(nowSeconds, block.WaitRemainingSeconds));
        }

        string reason =
            block.IsWaitCounting ? CountingDistanceReason(block)
            : block.IsApplied ? PendingCommandText.ActiveReason
            : WaitingReason(aircraft, entries, position, condition);
        return new PendingCommandItem(entry.Number, reason, command, null);
    }

    private static string CountingDistanceReason(CommandBlock block) =>
        block.IsApplied
            ? PendingCommandText.ActiveDistanceReason(block.WaitRemainingDistanceNm)
            : PendingCommandText.DistanceReason(block.WaitRemainingDistanceNm);

    /// <summary>What an unapplied block with no countdown running waits on.</summary>
    private static string WaitingReason(AircraftState aircraft, List<ConditionalEntry> entries, int position, string? condition)
    {
        CommandBlock block = BlockOf(aircraft, entries[position]);
        if (block.WaitingForRelease)
        {
            return "for release";
        }

        return block.Trigger?.Type switch
        {
            null => UntriggeredReason(aircraft, entries, position),
            BlockTriggerType.AfterRunwayCrossing => "after crossing",
            _ => TriggeredReason(aircraft, entries, position, condition ?? "on its condition"),
        };
    }

    private static string TriggeredReason(AircraftState aircraft, List<ConditionalEntry> entries, int position, string condition)
    {
        bool isMet = BlockOf(aircraft, entries[position]).TriggerMet;
        ConditionalEntry? heldBy = FiresOnItsEvent(aircraft, entries, position) ? null : HolderOf(aircraft, entries, position);
        if (heldBy is { } holder)
        {
            return isMet ? AfterEntry(holder) : $"{AfterEntry(holder)}, {condition}";
        }

        return isMet ? PendingCommandText.NextReason : condition;
    }

    /// <summary>
    /// Whether the aircraft's own progress fires the block at <paramref name="position"/>, past whatever its chain still has
    /// pending: sequencing a fix or reaching a ground entity fires its blocks directly
    /// (<c>FlightPhysics.NotifyFixSequenced</c>, <c>NotifyGroundEntityReached</c>). The event only latches a WAIT, and what
    /// follows that WAIT in its chain on the same event is held with it.
    /// </summary>
    private static bool FiresOnItsEvent(AircraftState aircraft, List<ConditionalEntry> entries, int position)
    {
        CommandBlock block = BlockOf(aircraft, entries[position]);
        return !block.IsWaitBlock
            && (EventAheadMatcher(aircraft, block.Trigger) is not null)
            && (EarlierWaitOnItsEvent(aircraft, entries, position) is null);
    }

    /// <summary>
    /// The nearest earlier unapplied WAIT of its chain on the event that fires the block at <paramref name="position"/>, or null
    /// when there is none or no such event is ahead.
    /// </summary>
    private static ConditionalEntry? EarlierWaitOnItsEvent(AircraftState aircraft, List<ConditionalEntry> entries, int position)
    {
        CommandBlock current = BlockOf(aircraft, entries[position]);
        if (EventAheadMatcher(aircraft, current.Trigger) is not { } firesOnEvent)
        {
            return null;
        }

        for (int i = position - 1; i >= 0; i--)
        {
            CommandBlock earlier = BlockOf(aircraft, entries[i]);
            if (earlier.IsWaitBlock && !earlier.IsApplied && (earlier.TransmissionId == current.TransmissionId) && firesOnEvent(earlier.Trigger))
            {
                return entries[i];
            }
        }

        return null;
    }

    /// <summary>
    /// Tells whether another trigger fires on the event ahead that fires <paramref name="trigger"/>: the fix it names, or the
    /// first ground event that matches it. Null when no such event is ahead.
    /// </summary>
    private static Func<BlockTrigger?, bool>? EventAheadMatcher(AircraftState aircraft, BlockTrigger? trigger)
    {
        if ((trigger is { Type: BlockTriggerType.ReachFix }) && IsFixAhead(aircraft, trigger.FixName))
        {
            return other => (other is { Type: BlockTriggerType.ReachFix }) && IsSameName(other.FixName, trigger.FixName);
        }

        if ((trigger is { Type: BlockTriggerType.AtGroundEntity }) && (FirstMatchingGroundEvent(aircraft, trigger) is { } groundEvent))
        {
            return other => FlightPhysics.GroundEntityTriggerMatches(other, groundEvent.NodeId, groundEvent.Taxiway);
        }

        return null;
    }

    /// <summary>
    /// The events the aircraft still reports on its taxi route, in order: entering a differently named taxiway as
    /// <c>(null, name)</c>, then arriving at each segment's end node as <c>(ToNodeId, name)</c>. Empty while no taxiing phase
    /// is the current phase or still ahead (only the taxi-phase system reports ground events; a crossing or a hold at the bar
    /// keeps its onward taxiing phase).
    /// </summary>
    private static IEnumerable<(int? NodeId, string? Taxiway)> GroundEventsAhead(AircraftState aircraft)
    {
        if (!HasTaxiingPhaseCurrentOrAhead(aircraft) || (aircraft.Ground.AssignedTaxiRoute is not { } route))
        {
            yield break;
        }

        string? previous = aircraft.Ground.CurrentTaxiway;
        for (int i = Math.Max(0, route.CurrentSegmentIndex); i < route.Segments.Count; i++)
        {
            TaxiRouteSegment segment = route.Segments[i];
            if (!string.Equals(segment.TaxiwayName, previous, StringComparison.OrdinalIgnoreCase))
            {
                yield return (null, segment.TaxiwayName);
            }

            previous = segment.TaxiwayName;
            yield return (segment.ToNodeId, segment.TaxiwayName);
        }
    }

    private static bool HasTaxiingPhaseCurrentOrAhead(AircraftState aircraft)
    {
        if (aircraft.Phases is not { } phases)
        {
            return false;
        }

        for (int i = Math.Max(0, phases.CurrentIndex); i < phases.Phases.Count; i++)
        {
            if (phases.Phases[i] is TaxiingPhase)
            {
                return true;
            }
        }

        return false;
    }

    private static (int? NodeId, string? Taxiway)? FirstMatchingGroundEvent(AircraftState aircraft, BlockTrigger trigger)
    {
        foreach ((int? NodeId, string? Taxiway) groundEvent in GroundEventsAhead(aircraft))
        {
            if (FlightPhysics.GroundEntityTriggerMatches(trigger, groundEvent.NodeId, groundEvent.Taxiway))
            {
                return groundEvent;
            }
        }

        return null;
    }

    /// <summary>The direct to a clearance limit is not a fix the controller cleared, so sequencing it fires nothing.</summary>
    private static bool IsFixAhead(AircraftState aircraft, string? fixName) =>
        aircraft.Targets.NavigationRoute.Exists(t => !t.IsClearanceLimitDirect && IsSameName(t.Name, fixName))
        || (
            (aircraft.Phases?.CurrentPhase is ApproachNavigationPhase approach)
            && approach.Fixes.Skip(approach.CurrentFixIndex).Any(f => IsSameName(f.Name, fixName))
        );

    private static bool IsSameName(string? a, string? b) => !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string UntriggeredReason(AircraftState aircraft, List<ConditionalEntry> entries, int position)
    {
        int transmissionId = BlockOf(aircraft, entries[position]).TransmissionId;
        bool hasPhase = aircraft.Phases?.CurrentPhase is not null;
        for (int i = position - 1; i >= 0; i--)
        {
            CommandBlock earlier = BlockOf(aircraft, entries[i]);
            if ((earlier.TransmissionId != transmissionId) || (hasPhase && earlier.IsApplied))
            {
                continue;
            }

            return AfterEntry(entries[i]);
        }

        return aircraft.Phases?.CurrentPhase is { IsIdleAwaitingCommands: false } phase ? $"after {phase.Name}" : PendingCommandText.NextReason;
    }

    /// <summary>
    /// The earlier entry of its chain that keeps the triggered block at <paramref name="position"/> from firing when its
    /// condition is met, or null. Mirrors the per-tick queue scan (<c>FlightPhysics.UpdateCommandQueue</c>): an untriggered block not
    /// yet applied ends its chain's scan, an unapplied WAIT on the block's event holds what follows it, and with no phase active
    /// an unapplied frontier holds the whole chain, unless it is behind a finished direct whose route is still flown. A block
    /// already applied holds nothing.
    /// </summary>
    private static ConditionalEntry? HolderOf(AircraftState aircraft, List<ConditionalEntry> entries, int position)
    {
        int transmissionId = BlockOf(aircraft, entries[position]).TransmissionId;
        CommandBlock? holdingFrontier = HoldingFrontierOf(aircraft, transmissionId);
        for (int i = position - 1; i >= 0; i--)
        {
            CommandBlock earlier = BlockOf(aircraft, entries[i]);
            if ((earlier.TransmissionId != transmissionId) || earlier.IsApplied)
            {
                continue;
            }

            if ((earlier.Trigger is null) || earlier.IsWaitCounting || ReferenceEquals(earlier, holdingFrontier))
            {
                return entries[i];
            }
        }

        return EarlierWaitOnItsEvent(aircraft, entries, position);
    }

    /// <summary>The chain's frontier when it lets nothing behind it fire before it, or null.</summary>
    private static CommandBlock? HoldingFrontierOf(AircraftState aircraft, int transmissionId) =>
        (aircraft.Phases?.CurrentPhase is null)
        && (aircraft.Queue.FrontierOf(transmissionId) is { } frontier)
        && !CommandQueue.KeepsLookaheadOpen(frontier, aircraft.Targets)
            ? frontier
            : null;

    private static string AfterEntry(ConditionalEntry entry) =>
        entry.Number == 0 ? $"after {PendingCommandText.ActiveReason}" : $"after [{entry.Number}]";

    private static CommandBlock BlockOf(AircraftState aircraft, ConditionalEntry entry) =>
        aircraft.Queue.Blocks[entry.QueueBlockIndex ?? throw new InvalidOperationException($"[{entry.Number}] is not a queue block")];

    /// <summary>
    /// Splits a waiting block's description into its condition, first letter lowered, and its command. The label is read from
    /// the text because <see cref="CommandBlock.NaturalDescriptionPrefix"/> is empty after a snapshot restore. The condition
    /// is null, and the command the whole text, for a block that has none to show.
    /// </summary>
    private static (string? Condition, string Command) SplitCondition(CommandBlock block, string description)
    {
        const string separator = ": ";
        bool hasLabel = !block.IsApplied && (block.Trigger is { Type: not BlockTriggerType.AfterRunwayCrossing });
        int end = hasLabel ? description.IndexOf(separator, StringComparison.Ordinal) : -1;
        return end > 0 ? (char.ToLowerInvariant(description[0]) + description[1..end], description[(end + separator.Length)..]) : (null, description);
    }
}

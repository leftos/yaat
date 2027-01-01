using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim;

/// <summary>Runs the command queue: scans the chains, applies blocks, and fires event-triggered blocks.</summary>
public static partial class FlightPhysics
{
    /// <summary>
    /// How many transmissions a queue scan tracks on the stack; a queue with more unpassed blocks than this
    /// (<see cref="ChainScanCapacity"/>) tracks them in a heap array for that call.
    /// </summary>
    internal const int MaxStackChains = 32;

    /// <summary>
    /// The size of a queue scan's per-transmission state: the queue's unpassed blocks, which bound its live transmissions.
    /// The queue trims its passed leading blocks each tick (<see cref="CommandQueue.TrimPassedPrefix"/>), and a passed block
    /// behind an unpassed one belongs to no live chain either, so neither pushes a scan onto the heap.
    /// </summary>
    internal static int ChainScanCapacity(CommandQueue queue)
    {
        int count = 0;
        foreach (CommandBlock block in queue.Blocks)
        {
            if (!block.IsPassed)
            {
                count++;
            }
        }

        return count;
    }

    private static void UpdateCommandQueue(
        AircraftState aircraft,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        CommandQueue queue = aircraft.Queue;
        foreach (CommandBlock block in queue.Blocks)
        {
            block.IsWaitCounting = false;
        }

        // Drop the blocks the queue advanced past on an earlier tick, before the completeness test (a queue whose every
        // block has passed still trims), so a long chain's applied prefix does not accumulate in every snapshot.
        queue.TrimPassedPrefix();
        if (queue.IsComplete)
        {
            return;
        }

        DiscardMissedTriggerBlocks(aircraft);

        // Each transmission's blocks (a chain) advance on their own. The scan state is per call and lives on the stack:
        // a block's apply can re-enter and change the queue, so it is never shared between calls.
        int capacity = ChainScanCapacity(queue);
        Span<int> keys = capacity <= MaxStackChains ? stackalloc int[MaxStackChains] : new int[capacity];
        Span<byte> states = capacity <= MaxStackChains ? stackalloc byte[MaxStackChains] : new byte[capacity];
        var scan = new ChainScan(keys, states, queue.FrontierKeys(keys));

        // During active phases, the phase system owns control targets. The full
        // command queue logic (block advancement, untriggered block application) is
        // skipped, but triggered blocks still need to be watched. This lets commands
        // such as "SPD 210 UNTIL 10" fire their ATFN/RNS block during approach
        // phases, while fix and ground triggers can still fire via their event
        // callbacks. Exception: while the aircraft idles in a terminal command-waiting
        // phase (Phase.IsIdleAwaitingCommands), untriggered blocks advance too — the
        // phase never completes on its own, so the queue is the only source of progress.
        if (aircraft.Phases?.CurrentPhase is { } activePhase)
        {
            CompleteGroundedAltitudeCommands(aircraft);
            if (activePhase.IsIdleAwaitingCommands)
            {
                AdvanceQueueWhileIdle(aircraft, scan, deltaSeconds, aircraftLookup);
            }
            else
            {
                ScanTriggeredBlocks(aircraft, scan, deltaSeconds, aircraftLookup, skipFrontiers: false);
            }
            return;
        }

        // No phase: step each chain's frontier, then one triggered-block scan in queue order that skips the frontiers
        // (each block is visited at most once per call, so a counting WAIT is never counted twice).
        if (StepFrontiers(aircraft, scan, deltaSeconds, aircraftLookup, cylinders))
        {
            ScanTriggeredBlocks(aircraft, scan, deltaSeconds, aircraftLookup, skipFrontiers: true);
        }
    }

    /// <summary>
    /// The first pass with no phase active: steps each chain's frontier, in frontier order, and seeds the chain's scan state
    /// from the result. Returns false when the tick's queue work ends here: an apply failed (the queue changed under the
    /// scan) or a block installed a phase.
    /// </summary>
    private static bool StepFrontiers(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        for (int k = 0; k < scan.Count; k++)
        {
            int key = scan.KeyAt(k);
            FrontierStep step = StepChainFrontier(aircraft, key, deltaSeconds, aircraftLookup, cylinders);
            if ((step == FrontierStep.StopTick) || (aircraft.Phases?.CurrentPhase is not null))
            {
                return false;
            }

            scan.Set(key, SeedState(step));
        }

        return true;
    }

    private static ChainState SeedState(FrontierStep step) =>
        step switch
        {
            FrontierStep.Lookahead => ChainState.Open,
            FrontierStep.Latch => ChainState.Holding,
            _ => ChainState.Blocked,
        };

    /// <summary>
    /// One chain's frontier step: the chain's first block not passed is checked for completion (and passed when ready to
    /// advance) or, when unapplied, for its trigger and applied. At most one block is passed per call.
    /// </summary>
    private static FrontierStep StepChainFrontier(
        AircraftState aircraft,
        int key,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        CommandQueue queue = aircraft.Queue;
        CommandBlock? block = queue.FrontierOf(key);
        if (block is null)
        {
            return FrontierStep.Done;
        }

        if (block.IsApplied)
        {
            UpdateBlockCompletion(aircraft, block, deltaSeconds, cylinders);
            if (!block.ReadyToAdvance)
            {
                // Lookahead: the chain's following conditional blocks may fire while this block is still running. This
                // allows "DCT A B C; AT B CM 014", "CM 100; LV 050 FH 270", and "SPD 210; ATFN 10 RNS" to fire on their
                // trigger without waiting for the current lateral, altitude, or speed target to complete.
                return FrontierStep.Lookahead;
            }

            queue.Pass(block);
            block = queue.FrontierOf(key);
            if (block is null || block.IsApplied)
            {
                return FrontierStep.Done;
            }
        }

        return StepUnappliedFrontier(aircraft, block, deltaSeconds, aircraftLookup);
    }

    /// <summary>
    /// An unapplied frontier: an unmet trigger holds the chain, with no lookahead unless it is behind a finished direct whose
    /// route is still flown (<see cref="CommandQueue.KeepsLookaheadOpen"/>); otherwise the block applies. A triggered
    /// WAIT holds its payload until its countdown elapses, and the chain's following triggered blocks latch meanwhile so a
    /// ReachFix trigger survives the aircraft flying past the fix during the countdown. A Failed apply has already
    /// discarded the chain remainder and stops the tick; a Deferred one waits for its departure's release, unapplied.
    /// </summary>
    private static FrontierStep StepUnappliedFrontier(
        AircraftState aircraft,
        CommandBlock block,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        if ((block.Trigger is not null) && !LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup))
        {
            return CommandQueue.KeepsLookaheadOpen(block, aircraft.Targets) ? FrontierStep.Lookahead : FrontierStep.Done;
        }

        return ApplyOrCountdownWait(aircraft, block, deltaSeconds) switch
        {
            BlockApplyOutcome.WaitCounting => FrontierStep.Latch,
            BlockApplyOutcome.Failed => FrontierStep.StopTick,
            _ => FrontierStep.Done,
        };
    }

    /// <summary>
    /// Latches a triggered block's trigger: once met it stays met, so a post-trigger WAIT (and any later block held behind
    /// it) survives the aircraft flying past the fix (a ReachFix check would otherwise flip back to false and orphan the
    /// block). Returns true when the trigger is met.
    /// </summary>
    private static bool LatchTrigger(AircraftState aircraft, CommandBlock block, double deltaSeconds, Func<string, AircraftState?>? aircraftLookup)
    {
        if (block.TriggerMet)
        {
            return true;
        }

        block.TriggerMet = IsTriggerMet(aircraft, block, deltaSeconds, aircraftLookup);
        if (!block.TriggerMet)
        {
            TrackFrdMiss(aircraft, block);
            return false;
        }

        if (block.Trigger?.Type is BlockTriggerType.OnHandoff)
        {
            aircraft.Track.HandoffAccepted = false;
        }

        return true;
    }

    /// <summary>
    /// Applies ready conditional blocks, in queue order, per chain: each chain's contiguous triggered run fires, and the
    /// chain stops at its first unapplied untriggered block so ordinary semicolon sequencing is preserved; other chains
    /// carry on. With <paramref name="skipFrontiers"/> each chain's frontier is left to the frontier step that already
    /// visited it this call.
    /// </summary>
    private static void ScanTriggeredBlocks(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        bool skipFrontiers
    )
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            CommandBlock block = blocks[i];
            if (!scan.Visits(block, skipFrontiers))
            {
                continue;
            }

            if (ScanTriggeredBlock(aircraft, block, scan, deltaSeconds, aircraftLookup) == BlockApplyOutcome.Failed)
            {
                // Chain remainder already discarded; the queue list mutated under this loop — stop scanning for the tick
                // (latched triggers re-fire next sub-tick).
                return;
            }

            i = IndexOfVisited(blocks, block, i);
        }
    }

    /// <summary>
    /// Where a scan of <paramref name="blocks"/> stands after it visited <paramref name="block"/> at <paramref name="index"/>: a block
    /// that fires can remove blocks ahead of it, and going on from the old index would pass over others unvisited.
    /// </summary>
    private static int IndexOfVisited(List<CommandBlock> blocks, CommandBlock block, int index)
    {
        int at = blocks.IndexOf(block);
        return (at < 0) ? index - 1 : at;
    }

    /// <summary>
    /// One block of <see cref="ScanTriggeredBlocks"/>. An untriggered block ends its chain's scan. Once a preceding
    /// triggered WAIT of the chain is still counting down, the chain's following blocks are held too (a semicolon
    /// sequences them after the wait's payload); their trigger stays latched so they apply once the wait clears. A Deferred
    /// block waits for its departure's release, trigger latched, and is skipped like an unmet trigger. Null when nothing
    /// was applied.
    /// </summary>
    private static BlockApplyOutcome? ScanTriggeredBlock(
        AircraftState aircraft,
        CommandBlock block,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        int key = block.TransmissionId;
        if (block.Trigger is null)
        {
            scan.Set(key, ChainState.Blocked);
            return null;
        }

        if (!LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup) || (scan.Get(key) == ChainState.Holding))
        {
            return null;
        }

        BlockApplyOutcome outcome = ApplyOrCountdownWait(aircraft, block, deltaSeconds);
        if (outcome == BlockApplyOutcome.WaitCounting)
        {
            scan.Set(key, ChainState.Holding);
        }

        return outcome;
    }

    /// <summary>
    /// Queue advancement while the aircraft sits in a terminal command-waiting phase
    /// (<see cref="Phase.IsIdleAwaitingCommands"/>), per chain. Triggered blocks are handled like
    /// <see cref="ScanTriggeredBlocks"/>; additionally, untriggered blocks are applied in strict semicolon order — an
    /// idle phase never completes on its own, so without this the blocks queued behind PUSH / TAXI-to-hold-short strand
    /// forever (issue #407). An untriggered block never leapfrogs an earlier unfired block of its chain, is held while a
    /// non-transparent command before its first phase-clearing command is Rejected by the idle phase (it stays queued and
    /// visible; the pre-check stops at the first phase-clearing command), counts a WAIT down before firing its payload, and
    /// stops the scan the moment an applied block leaves the idle phase. A chain that waits never holds another chain.
    /// </summary>
    private static void AdvanceQueueWhileIdle(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            CommandBlock block = blocks[i];
            if (!scan.Visits(block, skipFrontier: false))
            {
                continue;
            }

            IdleApply outcome = block.Trigger is not null
                ? AdvanceIdleTriggeredBlock(aircraft, block, scan, deltaSeconds, aircraftLookup)
                : AdvanceIdleUntriggeredBlock(aircraft, block, scan, deltaSeconds);
            if (outcome == IdleApply.StopScan)
            {
                return;
            }

            i = IndexOfVisited(blocks, block, i);
        }
    }

    /// <summary>
    /// A triggered block of the idle scan: an unmet trigger is skipped (later triggered blocks of its chain may still fire
    /// out of order) but pins the chain's frontier so no untriggered block behind it jumps the sequence; a block waiting
    /// for its departure's release does the same. A Failed apply has already discarded the chain remainder and stops the
    /// scan of the mutated queue.
    /// </summary>
    private static IdleApply AdvanceIdleTriggeredBlock(
        AircraftState aircraft,
        CommandBlock block,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        int key = block.TransmissionId;
        if (!LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup))
        {
            scan.Break(key);
            return IdleApply.ChainWaits;
        }

        if (scan.Get(key) == ChainState.Holding)
        {
            return IdleApply.ChainWaits;
        }

        switch (ApplyOrCountdownWait(aircraft, block, deltaSeconds))
        {
            case BlockApplyOutcome.Failed:
                return IdleApply.StopScan;
            case BlockApplyOutcome.Deferred:
                scan.Break(key);
                return IdleApply.ChainWaits;
            case BlockApplyOutcome.WaitCounting:
                scan.Set(key, ChainState.Holding);
                return IdleApply.ChainWaits;
            default:
                return IdleApply.Applied;
        }
    }

    /// <summary>
    /// An untriggered block of the idle scan: applied unless its chain's frontier is pinned or held, or the idle phase
    /// does not take it; a block that cannot apply ends its chain's scan.
    /// </summary>
    private static IdleApply AdvanceIdleUntriggeredBlock(AircraftState aircraft, CommandBlock block, ChainScan scan, double deltaSeconds)
    {
        int key = block.TransmissionId;
        IdleApply outcome = scan.Get(key) is ChainState.Open ? TryApplyIdleUntriggeredBlock(aircraft, block, deltaSeconds) : IdleApply.ChainWaits;
        if (outcome == IdleApply.ChainWaits)
        {
            scan.Set(key, ChainState.Blocked);
        }

        return outcome;
    }

    /// <summary>
    /// Applies one untriggered block while the aircraft idles. Returns <see cref="IdleApply.StopScan"/> when the aircraft
    /// left its idle phase (an earlier applied block installed a new one) or the apply failed (the chain remainder is
    /// already discarded), and <see cref="IdleApply.ChainWaits"/> when the idle phase rejects a command in a block that
    /// never clears it (it stays queued and visible), an untriggered WAIT is still counting down, or the
    /// block waits for its departure's release. Consecutive applies deliberately do NOT wait for the previous block's
    /// tracked commands to complete — completion tracking does not run while a phase is active, so gating on it would
    /// re-strand pre-arm chains like <c>PUSH; CM 5000; TAXI ...</c> whose altitude target cannot complete on the ground.
    /// </summary>
    private static IdleApply TryApplyIdleUntriggeredBlock(AircraftState aircraft, CommandBlock block, double deltaSeconds)
    {
        // An applied block may have installed a new phase (TAXI → TaxiingPhase) or cleared the
        // chain; only keep advancing while the aircraft is still idling.
        if (aircraft.Phases?.CurrentPhase is not { IsIdleAwaitingCommands: true } idlePhase)
        {
            return IdleApply.StopScan;
        }

        if ((block.ParsedCommands is not { Count: > 0 } parsed) || !IdlePhaseAcceptsBlock(idlePhase, parsed))
        {
            return IdleApply.ChainWaits;
        }

        // An untriggered WAIT holds its payload until the countdown elapses (a triggered WAIT
        // is handled by ApplyOrCountdownWait on the triggered path).
        if (block.IsWaitBlock && !CheckWaitComplete(block, aircraft, deltaSeconds))
        {
            return IdleApply.ChainWaits;
        }

        return ApplyBlock(aircraft, block) switch
        {
            BlockApplyOutcome.Applied => IdleApply.Applied,
            BlockApplyOutcome.Failed => IdleApply.StopScan,
            _ => IdleApply.ChainWaits,
        };
    }

    /// <summary>One chain's state in a queue scan.</summary>
    private enum ChainState : byte
    {
        /// <summary>Triggered blocks fire; the next untriggered block applies (idle scan) or ends the chain's scan.</summary>
        Open,

        /// <summary>Idle scan: an unmet or deferred triggered block pins the chain's order; later triggered blocks still fire.</summary>
        Broken,

        /// <summary>A triggered WAIT of the chain is counting down: later triggered blocks latch without applying.</summary>
        Holding,

        /// <summary>Nothing more of the chain is looked at in this scan.</summary>
        Blocked,
    }

    /// <summary>What a chain's frontier step leaves for the triggered-block scan.</summary>
    private enum FrontierStep
    {
        /// <summary>Nothing more of the chain this tick.</summary>
        Done,

        /// <summary>The frontier is applied and still running: the chain's following triggered blocks may fire.</summary>
        Lookahead,

        /// <summary>The frontier is a counting WAIT: the chain's following triggered blocks latch without applying.</summary>
        Latch,

        /// <summary>An apply failed and changed the queue: no more queue work this tick.</summary>
        StopTick,
    }

    /// <summary>What one block of the idle scan leaves for the rest of the scan.</summary>
    private enum IdleApply
    {
        Applied,
        ChainWaits,
        StopScan,
    }

    /// <summary>
    /// Per-chain state of one queue scan, keyed by <see cref="CommandBlock.TransmissionId"/> over caller-owned storage.
    /// It also tracks which chains the scan has met an unpassed block of, so the first one met is the chain's frontier.
    /// </summary>
    private readonly ref struct ChainScan
    {
        private const byte SeenBit = 0x80;
        private readonly Span<int> _keys;
        private readonly Span<byte> _states;

        public ChainScan(Span<int> keys, Span<byte> states, int count)
        {
            _keys = keys[..count];
            _states = states[..count];
            _states.Clear();
        }

        public int Count => _keys.Length;

        public int KeyAt(int index) => _keys[index];

        /// <summary>The chain's state; a chain the scan does not track (queued mid-scan) reads as blocked.</summary>
        public ChainState Get(int key)
        {
            int index = _keys.IndexOf(key);
            return index < 0 ? ChainState.Blocked : (ChainState)(_states[index] & ~SeenBit);
        }

        public void Set(int key, ChainState state)
        {
            int index = _keys.IndexOf(key);
            if (index >= 0)
            {
                _states[index] = (byte)((_states[index] & SeenBit) | (byte)state);
            }
        }

        /// <summary>Pins an open chain's order; a holding or blocked chain keeps its state.</summary>
        public void Break(int key)
        {
            if (Get(key) == ChainState.Open)
            {
                Set(key, ChainState.Broken);
            }
        }

        /// <summary>
        /// Whether the scan looks at <paramref name="block"/>: not passed, not applied, of a tracked chain that is not
        /// blocked, and, with <paramref name="skipFrontier"/>, not its chain's frontier.
        /// </summary>
        public bool Visits(CommandBlock block, bool skipFrontier)
        {
            int index = block.IsPassed ? -1 : _keys.IndexOf(block.TransmissionId);
            if (index < 0)
            {
                return false;
            }

            bool frontier = (_states[index] & SeenBit) == 0;
            _states[index] |= SeenBit;
            return !block.IsApplied && !(frontier && skipFrontier) && (Get(block.TransmissionId) != ChainState.Blocked);
        }
    }

    /// <summary>
    /// Acceptance pre-check of an idle block against the idle phase. It judges exactly what the dispatcher's phase gate
    /// judges — it skips every command <see cref="CommandDispatcher.ReachesPhaseGate"/> says never reaches the gate (the
    /// phase-transparent squawk/say/strip family, the report/advisory/NODEL family, the sim-control bypass and
    /// unsupported verbs),
    /// because a direct dispatch applies or refuses those without consulting the phase. A WAIT is queue mechanics, not
    /// a phase-interactive instruction — no phase accepts CanonicalCommandType.Wait. The check stops at the first
    /// command that clears the idle phase: the commands after it are judged at apply time by the phase it installs
    /// (BuildApplyAction re-reads the current phase per command), so <c>TAXI ..., HS B</c> fires while holding after
    /// pushback, the <c>HS</c> then arming on the route the TAXI built. A command the phase rejects ahead of the clearing one
    /// does not hold the block (<c>FH 270, TAXI B3</c>): no wait could make it apply, so it fires and its own gate
    /// (<c>CommandDispatcher.FiredGateRefusal</c>) refuses it whole, as the same line typed now is. A block with a rejected
    /// command and none that clears the phase stays queued.
    /// </summary>
    private static bool IdlePhaseAcceptsBlock(Phase idlePhase, IReadOnlyList<ParsedCommand> parsed)
    {
        bool rejected = false;
        foreach (ParsedCommand cmd in parsed)
        {
            if ((cmd is WaitCommand) || !CommandDispatcher.ReachesPhaseGate(cmd))
            {
                continue;
            }

            CanonicalCommandType canonical = CommandDispatcher.PhaseGateType(CommandDescriber.ToCanonicalType(cmd));
            CommandAcceptance acceptance = idlePhase.CanAcceptCommand(canonical);
            if (acceptance.ClearsThePhase)
            {
                return true;
            }

            rejected |= acceptance.IsRejected;
        }

        return !rejected;
    }

    /// <summary>
    /// Fires a queued block whose turn has come (<see cref="FireBlock"/>), its flown-route aliases picked first
    /// (<see cref="CommandDispatcher.PickHeldFixes"/>). One that names nothing then is dropped alone (<see cref="DropBlock"/>).
    /// Returns <see cref="BlockApplyOutcome.Deferred"/>, leaving the block unapplied and its chain intact, while the
    /// block waits for its departure's release (<see cref="WaitsForRelease"/>); the next scan retries it.
    /// </summary>
    private static BlockApplyOutcome ApplyBlock(AircraftState aircraft, CommandBlock block)
    {
        if (WaitsForRelease(aircraft, block))
        {
            return BlockApplyOutcome.Deferred;
        }

        return (CommandDispatcher.PickHeldFixes(aircraft, block) is { } refusal) ? DropBlock(aircraft, block, refusal) : FireBlock(aircraft, block);
    }

    /// <summary>
    /// Drops a block whose flown-route alias names nothing, for <paramref name="refusal"/>: it counts as applied and done, its
    /// track commands included, so its chain goes on with the block behind it, and a warning names what was lost.
    /// </summary>
    private static BlockApplyOutcome DropBlock(AircraftState aircraft, CommandBlock block, string refusal)
    {
        block.IsApplied = true;
        block.IsPassed = true;
        block.TrackApplied = true;
        foreach (TrackedCommand cmd in block.Commands)
        {
            cmd.IsComplete = true;
        }

        CommandDispatcher.WarnOfDroppedParts(aircraft, [CommandDispatcher.DroppedPartWarning(aircraft, block.Description, refusal)]);
        return BlockApplyOutcome.Applied;
    }

    /// <summary>
    /// Runs a queued block's <see cref="CommandBlock.ApplyAction"/>. Returns <see cref="BlockApplyOutcome.Applied"/> on success. On failure
    /// (<see cref="BlockApplyOutcome.Failed"/>) the remainder of the block's own chain is discarded
    /// (<see cref="CommandQueue.DiscardChainRemainder"/>) — the follow-on instructions were premised on the failed one — and one warning names
    /// both the failure and the discarded blocks. Every fire-time apply path funnels through here so the abort covers all of them; callers must
    /// stop scanning the (now mutated) queue for the rest of the tick on a failure.
    /// </summary>
    private static BlockApplyOutcome FireBlock(AircraftState aircraft, CommandBlock block)
    {
        FlownBefore? before = RouteItMayLeave(aircraft, block);
        block.IsApplied = true;
        CommandBlock? previous = aircraft.Queue.Applying;
        aircraft.Queue.Applying = block;
        CommandResult? result;
        try
        {
            result = block.ApplyAction?.Invoke(aircraft, true);
        }
        finally
        {
            aircraft.Queue.Applying = previous;
        }

        if (result is not null && !result.Success)
        {
            AbortChain(aircraft, block, result);
            return BlockApplyOutcome.Failed;
        }

        if (result is { Success: true, Message: not null })
        {
            block.NaturalDescription = result.Message;
        }

        List<CommandBlock> lostWithRoute = LoseTheRouteLeft(aircraft, block, before);
        CommandDispatcher.TrackApplied(aircraft, block);

        if (block.Trigger is not null)
        {
            aircraft.PendingNotifications.Add($"[Executing] {ExecutingLine(block)}");
        }
        else if (result?.CarriedCrossingLine("Deferred") is { } crossingLine)
        {
            aircraft.PendingNotifications.Add(crossingLine);
        }

        DiscardSupersededByFiring(aircraft, block, lostWithRoute);

        // A Ground block whose commands are all Immediate has handed its effect to the running phase at apply and is
        // done, so the passed-prefix trim drops it on the next tick. A no-phase queue passes it through its chain
        // frontier instead.
        block.IsPassed |= PassesAtApply(aircraft, block);

        return BlockApplyOutcome.Applied;
    }

    /// <summary>Discards what stood behind a block whose apply failed with <paramref name="result"/>, and warns of both.</summary>
    private static void AbortChain(AircraftState aircraft, CommandBlock block, CommandResult result)
    {
        Log.TriggeredBlockFailedDuringApply(result.Message);

        // CommandDispatcher.DryRunValidate only validates the first immediately-applied block — deferred blocks reach their handler at trigger
        // fire time. Surface failures so the RPO sees them in the terminal log rather than having them swallowed. The source text is quoted
        // verbatim: the runway de-padder strips the leading zero from every 0-led token, and in an argument slot where a runway and an altitude
        // compete a de-padded "015" reads back as runway 15.
        string src = !string.IsNullOrEmpty(block.SourceCommandText)
            ? block.SourceCommandText
            : (!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
        string reason = !string.IsNullOrEmpty(result.Message) ? result.Message : "command failed";
        List<string> discarded = aircraft.Queue.DiscardChainRemainder(block);
        string warning = $"{aircraft.Callsign} {src}: {reason}";
        if (discarded.Count > 0)
        {
            warning += $" — rest of transmission discarded: {string.Join("; ", discarded)}";
        }

        aircraft.PendingWarnings.Add(warning);
    }

    /// <summary>
    /// Whether an applied block is done the moment it applies: a purely <see cref="CommandDimension.Ground"/> block, every
    /// command of which is <see cref="TrackedCommandType.Immediate"/>, carrying no track command, with a phase active once
    /// it has applied. Such a block hands its effect to that phase and has nothing left to complete — under a phase the
    /// queue never steps its chains, so <see cref="StepChainFrontier"/> would otherwise never pass it. A track-bearing block
    /// is left for the trigger scan that dispatches its track commands, which only visits blocks still in the queue. A tower
    /// clearance carrying a departure heading or altitude (Lateral or Vertical axes) completes through its own phase, and a
    /// block holding a WAIT counts down after apply.
    /// </summary>
    internal static bool PassesAtApply(AircraftState aircraft, CommandBlock block)
    {
        if ((block.Dimensions != CommandDimension.Ground) || block.HasTrackCommand || (aircraft.Phases?.CurrentPhase is null))
        {
            return false;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.Type != TrackedCommandType.Immediate)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The "[Executing]" line of a block that just applied. A block held behind a WAIT or WAITD has already done its wait
    /// by the time it fires, so the line names each wait as done and then the payload ("Wait 30 seconds done; executing
    /// Descend and maintain 11000") rather than restating the handler message ("Wait 30 seconds") as the wait starting.
    /// A block with no wait keeps its plain line.
    /// </summary>
    private static string ExecutingLine(CommandBlock block)
    {
        string raw = block.NaturalDescription.Length > 0 ? block.NaturalDescription : block.Description;
        List<string> messages = [.. raw.Split(", ").Where(s => s.Length > 0)];
        List<string> waits = TakeCompletedWaits(block, messages);
        string rest = RunwayIdentifier.ToDisplayDesignator(string.Join(", ", messages));
        if (waits.Count == 0)
        {
            return rest;
        }

        string wait = string.Join(", ", waits);
        return rest.Length > 0 ? $"{wait}; executing {rest}" : wait;
    }

    /// <summary>
    /// Takes each of <paramref name="block"/>'s wait commands out of the joined description
    /// (<paramref name="messages"/>) and returns it as a completed-wait clause ("Wait 30 seconds done"), in command
    /// order. The clause is built from the command's own value, not matched off arbitrary text, so a payload message
    /// that merely happens to contain a wait is left alone.
    /// </summary>
    private static List<string> TakeCompletedWaits(CommandBlock block, List<string> messages)
    {
        List<string> waits = [];
        foreach (ParsedCommand cmd in block.ParsedCommands ?? [])
        {
            if (cmd is not (WaitCommand or WaitDistanceCommand))
            {
                continue;
            }

            string message = CommandDescriber.DescribeNatural(cmd);
            int at = messages.IndexOf(message);
            if (at < 0)
            {
                // The wait goes unnamed only on a block whose description was already rewritten (a restore, or a
                // handler that replaced the message): worth a trace, since the line then reads like the plain case.
                Log.WaitMessageNotFoundInThe(message, block.Description);

                continue;
            }

            messages.RemoveAt(at);
            waits.Add($"{message} done");
        }

        return waits;
    }

    /// <summary>
    /// The route <paramref name="block"/>, about to fire, is meant to take the aircraft off (<see cref="CommandDispatcher.LeavesRoute"/>),
    /// copied before it applies; null for any other block, a navigation follow-on included.
    /// </summary>
    private static FlownBefore? RouteItMayLeave(AircraftState aircraft, CommandBlock block) =>
        !block.IsNavigationFollowUp && (block.ParsedCommands is { } commands) && CommandDispatcher.LeavesRoute(commands, aircraft)
            ? new FlownBefore([.. NavigationCommandHandler.RouteToResume(aircraft)], aircraft.Phases?.CurrentPhase)
            : null;

    /// <summary>
    /// The route an aircraft had (<see cref="NavigationCommandHandler.RouteToResume"/>) and the phase it was in before a block applied.
    /// </summary>
    private readonly record struct FlownBefore(List<NavigationTarget> Route, Phase? Phase)
    {
        /// <summary>
        /// Whether the aircraft has left the route: it flies to another target now, or a phase was installed, which takes the route
        /// over when it starts.
        /// </summary>
        public bool IsLeftBy(AircraftState aircraft) =>
            (Route.Count > 0)
            && (
                !ReferenceEquals(Route[0], NavigationCommandHandler.RouteToResume(aircraft).FirstOrDefault())
                || ((aircraft.Phases?.CurrentPhase is { } phase) && !ReferenceEquals(phase, Phase))
            );
    }

    /// <summary>
    /// What <paramref name="block"/>, which just applied, cost the queue by taking the aircraft off its route, and ends
    /// the legs it replaced. Judged by what it did: one that still flies to the target the aircraft was flying to (a landing
    /// clearance, a pattern modifier, a runway assigned) left nothing, whatever it changed further on.
    /// </summary>
    private static List<CommandBlock> LoseTheRouteLeft(AircraftState aircraft, CommandBlock block, FlownBefore? before)
    {
        if ((before is not { } flown) || !flown.IsLeftBy(aircraft))
        {
            return [];
        }

        List<CommandBlock> lost = aircraft.Queue.LostWithRoute(block, flown.Route);
        aircraft.Queue.CompleteReplacedLegs(block);
        return lost;
    }

    /// <summary>
    /// What an instruction that takes effect from the queue supersedes there, as the typed one does, at the moment it fires: a
    /// heading that waited for a condition the other transmissions' pending JRADO, JRADI, JAWY and DEPART follow-ons, and one that
    /// took the aircraft off its route <paramref name="lostWithRoute"/>. One warning names what was dropped.
    /// </summary>
    private static void DiscardSupersededByFiring(AircraftState aircraft, CommandBlock block, List<CommandBlock> lostWithRoute)
    {
        bool isHeading =
            (block.Trigger is not null) && !block.IsNavigationFollowUp && block.Commands.Exists(c => c.Type == TrackedCommandType.Heading);
        if (!isHeading && (lostWithRoute.Count == 0))
        {
            return;
        }

        List<string> discarded = aircraft.Queue.DiscardFollowUpsSupersededBy(block, lostWithRoute, supersedesFollowUps: isHeading);
        if (discarded.Count == 0)
        {
            return;
        }

        string src = !string.IsNullOrEmpty(block.SourceCommandText) ? block.SourceCommandText : block.Description;
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {src} (lost: {string.Join(", ", discarded)})");
    }

    /// <summary>
    /// A queued block that enters the runway (<see cref="HeldReleaseService.IsRunwayEntryCommand"/>) for a departure held
    /// for release waits in the queue, unapplied, until the release (REL or HFROFF) clears the hold, rather than meeting the
    /// dispatcher's hold-for-release refusal and being dropped with its chain. A takeoff clearance the controller chained or
    /// scheduled is delayed by the hold, never lost. A directly typed CTO is answered by the dispatcher's gate instead, since
    /// it never reaches the queue. The first time a block waits, the RPO is told once.
    /// </summary>
    private static bool WaitsForRelease(AircraftState aircraft, CommandBlock block)
    {
        if ((block.ParsedCommands is not { } parsed) || !parsed.Exists(HeldReleaseService.IsRunwayEntryCommand))
        {
            return false;
        }

        if (aircraft.Ground.HeldForRelease)
        {
            if (!block.WaitingForRelease)
            {
                block.WaitingForRelease = true;
                string desc = RunwayIdentifier.ToDisplayDesignator(block.Description);
                aircraft.PendingNotifications.Add($"{aircraft.Callsign} {desc} waits for the release");
                Log.QueuedWaitsForTheRelease(aircraft.Callsign, block.Description);
            }

            return true;
        }

        if (block.WaitingForRelease)
        {
            block.WaitingForRelease = false;
            Log.ReleasedQueuedResumes(aircraft.Callsign, block.Description);
        }

        return false;
    }

    /// <summary>
    /// Outcome of one <see cref="ApplyBlock"/> or <see cref="ApplyOrCountdownWait"/> attempt. <see cref="Failed"/> means
    /// the block fired and its handler failed — the chain remainder is already discarded and the caller must stop
    /// scanning the mutated queue for the rest of the tick. <see cref="Deferred"/> means the block did not fire because it
    /// waits for its departure's release (<see cref="WaitsForRelease"/>): the queue is untouched, the caller treats it as
    /// an unmet trigger, and a later scan retries it.
    /// </summary>
    private enum BlockApplyOutcome
    {
        WaitCounting,
        Applied,
        Failed,
        Deferred,
    }

    /// <summary>
    /// Applies a triggered block, but first counts down a post-trigger WAIT so the payload fires the
    /// wait's duration <em>after</em> the trigger fires — not on the trigger itself (issue #286).
    /// Returns <see cref="BlockApplyOutcome.WaitCounting"/> while the wait is still counting down. Only
    /// engages for a block that is both triggered and a wait block; a standalone (untriggered) WAIT
    /// keeps applying immediately and counting down as the current block.
    /// </summary>
    private static BlockApplyOutcome ApplyOrCountdownWait(AircraftState aircraft, CommandBlock block, double deltaSeconds)
    {
        if (block.Trigger is not null && block.IsWaitBlock && !CheckWaitComplete(block, aircraft, deltaSeconds))
        {
            return BlockApplyOutcome.WaitCounting;
        }

        return ApplyBlock(aircraft, block);
    }

    /// <summary>
    /// Called when a fix is sequenced from the navigation route or an approach phase.
    /// Scans the command queue for any pending block with a ReachFix trigger matching
    /// the given fix name and fires it immediately. This ensures AT fix triggers work
    /// even when phases are active (where UpdateCommandQueue is normally skipped) and
    /// when turn anticipation sequences the fix at a distance greater than NavArrivalNm.
    /// </summary>
    public static void NotifyFixSequenced(AircraftState aircraft, string fixName)
    {
        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        var held = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (
                block.IsApplied
                || (block.Trigger is not { Type: BlockTriggerType.ReachFix } trigger)
                || !string.Equals(trigger.FixName, fixName, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            Log.AtFixFixSequencedFromRouteFiring(aircraft.Callsign, fixName, i);

            if (FireEventTriggeredBlock(aircraft, block, ref held))
            {
                return;
            }

            i = IndexOfVisited(queue.Blocks, block, i);
        }
    }

    /// <summary>
    /// Fires a block whose event trigger (a fix sequenced, a ground entity reached) just happened. A triggered WAIT latches
    /// its trigger here but is applied only once its countdown elapses, driven by the per-tick queue update — so the payload
    /// fires n seconds after the event, not on it (issue #286). The blocks of its transmission sequenced after it (`;`)
    /// latch too but must not fire ahead of the wait's payload, so they are held for the per-tick update as well; other
    /// transmissions are not held. Returns true when the apply failed: the chain remainder is already discarded and the
    /// caller stops scanning the mutated queue. A block deferred for its departure's release keeps its latched trigger and
    /// the scan goes on, so a later block on the same event still latches and fires.
    /// </summary>
    private static bool FireEventTriggeredBlock(AircraftState aircraft, CommandBlock block, ref TransmissionSet held)
    {
        block.TriggerMet = true;
        if (block.IsWaitBlock)
        {
            held.Add(block.TransmissionId);
            return false;
        }

        return !held.Contains(block.TransmissionId) && (ApplyBlock(aircraft, block) == BlockApplyOutcome.Failed);
    }

    /// <summary>
    /// Called by <see cref="Phases.Ground.TaxiingPhase"/> on segment transitions and node
    /// arrivals. Scans the command queue for any pending AT ground-entity block whose
    /// node id matches <paramref name="arrivedNodeId"/> or whose taxiway name matches
    /// <paramref name="newTaxiwayName"/> and fires it immediately. Mirrors
    /// <see cref="NotifyFixSequenced"/> — required because <see cref="UpdateCommandQueue"/>
    /// is skipped while a phase is active, and ground aircraft are essentially always in
    /// a phase. Idempotent: already-applied blocks are skipped, so double-calls are safe.
    /// </summary>
    public static void NotifyGroundEntityReached(AircraftState aircraft, int? arrivedNodeId, string? newTaxiwayName)
    {
        if (arrivedNodeId is null && string.IsNullOrEmpty(newTaxiwayName))
        {
            return;
        }

        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        var held = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || !GroundEntityTriggerMatches(block.Trigger, arrivedNodeId, newTaxiwayName))
            {
                continue;
            }

            Log.AtGroundGroundEntityReachedKindNode(aircraft.Callsign, block.Trigger?.GroundKind, arrivedNodeId, newTaxiwayName, i);

            if (FireEventTriggeredBlock(aircraft, block, ref held))
            {
                return;
            }

            i = IndexOfVisited(queue.Blocks, block, i);
        }
    }

    /// <summary>True when an AT ground-entity trigger names the node arrived at or the taxiway just entered.</summary>
    internal static bool GroundEntityTriggerMatches(BlockTrigger? trigger, int? arrivedNodeId, string? newTaxiwayName)
    {
        if (trigger is not { Type: BlockTriggerType.AtGroundEntity })
        {
            return false;
        }

        bool nodeMatch = arrivedNodeId.HasValue && (trigger.GroundNodeId == arrivedNodeId.Value);
        return nodeMatch
            || (
                !string.IsNullOrEmpty(newTaxiwayName)
                && !string.IsNullOrEmpty(trigger.GroundTaxiwayName)
                && string.Equals(trigger.GroundTaxiwayName, newTaxiwayName, StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Called by <see cref="Phases.PhaseRunner"/> after a phase advances to a new
    /// current phase. If the new phase is a "wait" phase (has at least one
    /// unsatisfied clearance requirement, e.g. HoldingShortPhase waiting on
    /// RunwayCrossing) and the head of a transmission's chain is an untriggered,
    /// unapplied block whose commands the new phase accepts, fire it now. This
    /// lets sequential compounds like <c>TAXI ... ; CTO MRT</c> auto-fire the
    /// second block when the aircraft reaches the hold-short —
    /// <see cref="UpdateCommandQueue"/> early-returns while a phase is active,
    /// and <see cref="ScanTriggeredBlocks"/> stops each chain at its first
    /// untriggered block, so without this hook the queued block would sit
    /// untouched until the next user dispatch.
    ///
    /// We gate on unsatisfied requirements so transient phases (InitialClimb,
    /// pattern legs) don't prematurely fire a queued block intended for after
    /// the phase chain settles into its natural endpoint. Example: in
    /// <c>CTO MR270 014; DCT OAK30NUM</c>, InitialClimbPhase accepts DCT (as
    /// ClearsPhase), but the user means "DCT after the MR270 pattern" — not
    /// "DCT now." InitialClimbPhase has no clearance requirement, so it skips.
    /// HoldingShortPhase has a RunwayCrossing requirement, so TAXI;CTO does fire.
    ///
    /// Idempotent: applied blocks are skipped, so double-calls are safe.
    /// </summary>
    public static void NotifyPhaseAdvanced(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        if (aircraft.Phases?.CurrentPhase is not { } currentPhase)
        {
            return;
        }

        // Fire when the aircraft reaches a phase that waits for input (an unsatisfied clearance
        // requirement). Additionally, fire a queued runway-crossing clearance as soon as the
        // aircraft is taxiing again (see the CROSS guard in PhaseAdvanceAccepts): a CROSS block
        // pre-clears an upcoming crossing and is idempotent, so applying it while moving lets
        // "RES; CROSS 28L" clear 28L before arrival instead of installing a transient
        // HoldingShortPhase — and its spurious "holding short" warning — at the runway crossed.
        bool isWaitPhase = false;
        foreach (ClearanceRequirement req in currentPhase.Requirements)
        {
            if (!req.IsSatisfied)
            {
                isWaitPhase = true;
                break;
            }
        }

        bool movingGroundPhase = currentPhase is Phases.Ground.TaxiingPhase or Phases.Ground.CrossingRunwayPhase;
        if (!isWaitPhase && !movingGroundPhase)
        {
            return;
        }

        FireFirstAcceptedChainHead(aircraft, currentPhase, isWaitPhase);
    }

    /// <summary>
    /// Fires the first chain head (a transmission's first unapplied block) the new phase accepts, in queue order; a head it
    /// does not accept leaves its chain queued and the scan moves on to the next chain. Fires at most one block.
    /// </summary>
    private static void FireFirstAcceptedChainHead(AircraftState aircraft, Phase currentPhase, bool isWaitPhase)
    {
        CommandQueue queue = aircraft.Queue;
        var seen = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || seen.Contains(block.TransmissionId))
            {
                continue;
            }

            seen.Add(block.TransmissionId);
            if (!PhaseAdvanceAccepts(currentPhase, block, isWaitPhase))
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.PhaseAdvancedPhaseAcceptsQueuedBlockFiring(aircraft.Callsign, currentPhase.GetType().Name, i, block.Description);
            }

            // A failed apply discards the chain remainder inside ApplyBlock, and a block deferred for its departure's
            // release stays queued for the idle scan to retry; this path fires at most one block and returns either
            // way, so no further scan needs guarding here.
            _ = ApplyBlock(aircraft, block);
            return;
        }
    }

    /// <summary>
    /// Whether the new phase takes a chain head: an untriggered block (a triggered one is handled by its own trigger
    /// pathway) whose every command the phase accepts. On a moving (non-wait) ground phase only a runway-crossing
    /// clearance is eagerly applied; other queued blocks (e.g. HOLD) keep waiting for the next hold-short phase so the
    /// aircraft doesn't stop prematurely.
    /// </summary>
    private static bool PhaseAdvanceAccepts(Phase currentPhase, CommandBlock block, bool isWaitPhase)
    {
        if ((block.Trigger is not null) || (block.ParsedCommands is not { Count: > 0 } parsed))
        {
            return false;
        }

        if (!isWaitPhase && !parsed.Exists(c => c is CrossRunwayCommand))
        {
            return false;
        }

        foreach (ParsedCommand cmd in parsed)
        {
            if (currentPhase.CanAcceptCommand(CommandDescriber.ToCanonicalType(cmd)).IsRejected)
            {
                return false;
            }
        }

        return true;
    }
}

internal static partial class FlightPhysicsCommandQueueLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Triggered block failed during apply: {Message}")]
    internal static partial void TriggeredBlockFailedDuringApply(this ILogger logger, string? message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Wait message '{WaitMessage}' not found in the applied block's description '{Description}'")]
    internal static partial void WaitMessageNotFoundInThe(this ILogger logger, string waitMessage, string description);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: queued {Block} waits for the release")]
    internal static partial void QueuedWaitsForTheRelease(this ILogger logger, string callsign, string block);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: released, queued {Block} resumes")]
    internal static partial void ReleasedQueuedResumes(this ILogger logger, string callsign, string block);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[AtFix] {Callsign}: fix {Fix} sequenced from route, firing block {Idx}")]
    internal static partial void AtFixFixSequencedFromRouteFiring(this ILogger logger, string callsign, string fix, int idx);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[AtGround] {Callsign}: ground entity reached (kind={Kind}, node={Node}, taxiway={Taxi}), firing block {Idx}"
    )]
    internal static partial void AtGroundGroundEntityReachedKindNode(
        this ILogger logger,
        string callsign,
        GroundEntityKind? kind,
        int? node,
        string? taxi,
        int idx
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[PhaseAdvanced] {Callsign}: phase {Phase} accepts queued block {Idx} ({Desc}); firing")]
    internal static partial void PhaseAdvancedPhaseAcceptsQueuedBlockFiring(this ILogger logger, string callsign, string phase, int idx, string desc);
}

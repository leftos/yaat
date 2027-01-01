using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>The crossings and runway hold shorts chained right behind a <c>FOLLOWG</c> that are the follow's as it starts.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// What a transmission whose first block started a <c>FOLLOWG</c> still has to queue: its blocks behind the first, less those the
    /// follow took (<see cref="TakeChained"/>); all of them behind any other first block.
    /// </summary>
    private static FollowTake<ParsedBlock> TakeBehindFollow(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx) =>
        TakeChained(
            compound.Blocks[0].Commands,
            [.. compound.Blocks.Skip(1).Select(static block => new ChainedBlock<ParsedBlock>(block, block.Condition is not null, block.Commands))],
            aircraft,
            ctx
        );

    /// <summary>
    /// Once <paramref name="fired"/>, a queued block with a <c>FOLLOWG</c>, has applied: what is queued right behind it in its
    /// transmission is taken by the follow as that of a transmission given at once is (<see cref="TakeChained"/>), and the steps behind
    /// a crossing taken wait for the follow to be across. A wait for a crossing ahead of the <c>FOLLOWG</c> is no condition of the
    /// user's: that crossing is over, so the steps left behind it wait for what the same chain given now would. The answers to
    /// what was taken.
    /// </summary>
    private static List<string> TakeQueuedBehindFollow(CommandBlock fired, List<ParsedCommand> applied, AircraftState aircraft, DispatchContext ctx)
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        List<ChainedBlock<CommandBlock>> behind =
        [
            .. blocks
                .Skip(blocks.IndexOf(fired) + 1)
                .Where(block => (block.TransmissionId == fired.TransmissionId) && !block.IsApplied)
                .Select(static block => new ChainedBlock<CommandBlock>(block, HasTypedCondition(block), block.ParsedCommands ?? [])),
        ];
        FollowTake<CommandBlock> take = TakeChained(applied, behind, aircraft, ctx);
        foreach (ChainedBlock<CommandBlock> taken in behind.Where(chained => !take.Remaining.Contains(chained.Block)))
        {
            blocks.Remove(taken.Block);
        }

        if (take.Judged)
        {
            RenewCrossingWaits(take.Remaining, take.AfterCrossing);
        }

        return take.Said;
    }

    /// <summary>Whether <paramref name="block"/> waits for a condition the user typed, not one the dispatcher put behind a crossing.</summary>
    private static bool HasTypedCondition(CommandBlock block) => block.Trigger is { Type: not BlockTriggerType.AfterRunwayCrossing };

    /// <summary>
    /// Has every block of <paramref name="blocks"/> with no condition typed wait for <paramref name="trigger"/> alone, or with none for
    /// its turn, whatever crossing it waited for before.
    /// </summary>
    private static void RenewCrossingWaits(IEnumerable<CommandBlock> blocks, BlockTrigger? trigger)
    {
        foreach (CommandBlock waiting in blocks.Where(static block => !HasTypedCondition(block)))
        {
            waiting.Trigger = trigger;
            waiting.TriggerMet = false;
            waiting.TriggerCrossingObserved = false;
        }
    }

    /// <summary>
    /// Has every block of <paramref name="blocks"/> with no condition of its own wait for <paramref name="trigger"/>; nothing with none.
    /// </summary>
    private static void AttachFollowCrossingTrigger(IEnumerable<CommandBlock> blocks, BlockTrigger? trigger)
    {
        if (trigger is null)
        {
            return;
        }

        foreach (CommandBlock waiting in blocks.Where(static block => block.Trigger is null))
        {
            waiting.Trigger = trigger;
        }
    }

    /// <summary>A block behind a <c>FOLLOWG</c> in its transmission, still in the compound or queued already.</summary>
    /// <param name="Block">The block itself.</param>
    /// <param name="IsConditional">It waits for a condition of its own.</param>
    /// <param name="Commands">Its commands.</param>
    private readonly record struct ChainedBlock<T>(T Block, bool IsConditional, IReadOnlyList<ParsedCommand> Commands);

    /// <summary>What a starting follow made of the blocks behind it.</summary>
    /// <param name="Remaining">The blocks it did not take, in order.</param>
    /// <param name="Said">The answer to each instruction it took that is not redundant.</param>
    /// <param name="AfterCrossing">What the remaining blocks wait for: the follow being done with every runway taken; null with none.</param>
    /// <param name="Judged">It took a block, or left one that is the follow's to wait for; false when the chain ended at the first.</param>
    private sealed record FollowTake<T>(List<T> Remaining, List<string> Said, BlockTrigger? AfterCrossing, bool Judged);

    /// <summary>
    /// Hands the blocks right behind <paramref name="applied"/>, the commands of a block that started a <c>FOLLOWG</c>, to the follow, in
    /// order, up to the first that is not its to take (<see cref="FollowChain"/>). A follow under auto-cross never stops at a bar the
    /// mode covers, so a block left behind it would wait on and apply where nobody meant it.
    /// </summary>
    private static FollowTake<T> TakeChained<T>(
        List<ParsedCommand> applied,
        IReadOnlyList<ChainedBlock<T>> behind,
        AircraftState aircraft,
        DispatchContext ctx
    )
    {
        if ((applied.OfType<FollowGroundCommand>().LastOrDefault() is not { } followG) || (GroundCommandHandler.FollowOf(aircraft) is not { } follow))
        {
            return new FollowTake<T>([.. behind.Select(static chained => chained.Block)], [], null, Judged: false);
        }

        var chain = new FollowChain(aircraft, follow, followG, ctx);
        List<T> remaining = [];
        bool ended = false;
        bool judged = false;
        foreach (ChainedBlock<T> chained in behind)
        {
            ChainVerdict verdict = ended ? ChainVerdict.Ends : chain.Judge(chained.IsConditional, chained.Commands);
            ended = verdict == ChainVerdict.Ends;
            judged |= !ended;
            if (verdict != ChainVerdict.Taken)
            {
                remaining.Add(chained.Block);
            }
        }

        return new FollowTake<T>(remaining, chain.Said, remaining.Count == 0 ? null : chain.ClearForStepsBehind(), judged);
    }

    private enum ChainVerdict
    {
        /// <summary>The follow took it: nothing of it is left to queue.</summary>
        Taken,

        /// <summary>It stays queued, and the blocks behind it are judged on.</summary>
        Stays,

        /// <summary>It stays queued, and so does everything behind it.</summary>
        Ends,
    }

    /// <summary>The instructions behind a <c>FOLLOWG</c> judged and applied one by one, each as the ones before it left the follow.</summary>
    private sealed class FollowChain(AircraftState aircraft, FollowingPhase follow, FollowGroundCommand followG, DispatchContext ctx)
    {
        private readonly List<RunwayIdentifier> _crossed = [];
        private readonly List<RunwayIdentifier> _waitingToCross = [];
        private bool _crossWaits;

        /// <summary>The answer to each instruction taken that is not redundant.</summary>
        public List<string> Said { get; } = [];

        /// <summary>
        /// Takes one block: runway hold shorts alone, or a plain <c>CROSS</c> alone. Any other, and one with a condition, ends the chain.
        /// </summary>
        public ChainVerdict Judge(bool isConditional, IReadOnlyList<ParsedCommand> commands)
        {
            if (isConditional)
            {
                return ChainVerdict.Ends;
            }

            if ((commands.Count > 0) && commands.All(static command => command is HoldShortCommand))
            {
                return TakeHoldShorts([.. commands.Cast<HoldShortCommand>()]);
            }

            return commands is [CrossRunwayCommand { Expedite: false, HoldShorts.Count: 0 } cross] ? JudgeCross(cross) : ChainVerdict.Ends;
        }

        /// <summary>
        /// The trigger of the steps behind the crossings taken, the runways joining the follow's crossing clearance, which those steps
        /// wait on; a runway a later <c>HS</c> of the chain holds short of is not one of them. Null with none.
        /// </summary>
        public BlockTrigger? ClearForStepsBehind()
        {
            List<RunwayIdentifier> runways = [.. _crossed.Where(runway => !aircraft.Ground.IsToldToHoldShortOf(runway))];
            runways.ForEach(follow.ClearToCross);
            return runways.Count == 0 ? null : new BlockTrigger { Type = BlockTriggerType.AfterRunwayCrossing, FollowCrossingRunways = runways };
        }

        /// <summary>
        /// Hold shorts of runways go into the aircraft's list, whatever the mode. One of a taxiway or a spot, of a runway the aircraft
        /// has entered or the airport has not, or of one a <c>CROSS</c> ahead of it still waits to clear, ends the chain.
        /// </summary>
        private ChainVerdict TakeHoldShorts(List<HoldShortCommand> holdShorts)
        {
            if (!holdShorts.TrueForAll(holdShort => GroundCommandHandler.CanHoldFollowShortOf(aircraft, holdShort.Target, ctx)))
            {
                return ChainVerdict.Ends;
            }

            List<RunwayIdentifier> runways = [.. holdShorts.Select(static holdShort => RunwayIdentifier.Parse(holdShort.Target.Target))];
            if (runways.Exists(runway => _waitingToCross.Exists(runway.Overlaps)))
            {
                return ChainVerdict.Ends;
            }

            runways.ForEach(runway => GroundCommandHandler.HoldFollowShortOf(aircraft, follow, runway));
            Said.AddRange(holdShorts.Select(CommandDescriber.DescribeNatural));
            return ChainVerdict.Taken;
        }

        /// <summary>
        /// A <c>CROSS</c> whose every runway auto-cross covers is redundant and goes. A bare one that is not covered clears the one runway
        /// it is for; one naming runways stays for their bars, as does any at a bar that waits for it, at a departure runway, and behind
        /// one that stays. A bare one with no runway to be for, and one naming a taxiway, ends the chain.
        /// </summary>
        private ChainVerdict JudgeCross(CrossRunwayCommand cross)
        {
            bool stays = _crossWaits || IsHeldAtUncoveredBar(aircraft);
            if (RunwaysOf(cross, stays) is not { } runways)
            {
                return ChainVerdict.Ends;
            }

            if (!stays && runways.TrueForAll(runway => !IsDeparture(runway) && GroundCommandHandler.IsFollowCoveredAcross(aircraft, runway, ctx)))
            {
                _crossed.AddRange(runways);
                return ChainVerdict.Taken;
            }

            if (!stays && (cross.RunwayIds.Count == 0) && !runways.Exists(IsDeparture))
            {
                Said.AddRange(runways.Select(runway => GroundCommandHandler.ClearFollowAcross(aircraft, follow, runway, ctx)));
                _crossed.AddRange(runways);
                return ChainVerdict.Taken;
            }

            _crossWaits = true;
            _waitingToCross.AddRange(runways);
            return ChainVerdict.Stays;
        }

        /// <summary>
        /// The runways <paramref name="cross"/> is for: those it names, or for a bare one the runway whose bar the follower stands at,
        /// else the next on its way past those crossed already. Null for a taxiway, and when no runway can be told.
        /// </summary>
        private List<RunwayIdentifier>? RunwaysOf(CrossRunwayCommand cross, bool stays)
        {
            if (cross.RunwayIds.Count > 0)
            {
                return cross.RunwayIds.All(static name => (name.Length > 0) && char.IsAsciiDigit(name[0]))
                    ? [.. cross.RunwayIds.Select(RunwayIdentifier.Parse)]
                    : null;
            }

            if (stays)
            {
                return !_crossWaits && (aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) ? HeldRunway(hold.HoldShort) : null;
            }

            return GroundCommandHandler.NextRunwayOnFollow(aircraft, follow, _crossed, ctx) is { } next ? [next] : null;
        }

        /// <summary>The runway of the bar held at, which a bare <c>CROSS</c> releases at once; none at a taxiway or a spot.</summary>
        private static List<RunwayIdentifier> HeldRunway(HoldShortPoint bar) =>
            HoldingShortPhase.ProtectsRunway(bar) && (bar.TargetName is { } name) ? [RunwayIdentifier.Parse(name)] : [];

        /// <summary>
        /// Whether the follower or its lead departs from <paramref name="runway"/>: at that bar the follower stops under any mode, and the
        /// <c>CROSS</c> is what takes it across.
        /// </summary>
        private bool IsDeparture(RunwayIdentifier runway) =>
            FollowingPhase.IsOwnDepartureRunway(BuildMinimalContext(aircraft, ctx.ActiveRunways, aircraft.Ground.Layout ?? ctx.GroundLayout), runway)
            || DepartsFrom(ctx.FindAircraft?.Invoke(followG.TargetCallsign), runway);
    }

    /// <summary>
    /// A follower held at a bar that waits for a crossing clearance: a <c>CROSS</c> behind its <c>FOLLOWG</c> applies there at once.
    /// </summary>
    private static bool IsHeldAtUncoveredBar(AircraftState aircraft) =>
        aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.ClearedByAutoCross: false };

    private static bool DepartsFrom(AircraftState? lead, RunwayIdentifier runway) =>
        lead?.Ground.AssignedTaxiRoute?.HoldShortPoints.Exists(bar =>
            (bar is { Reason: HoldShortReason.DestinationRunway, TargetName: { } target }) && runway.Overlaps(RunwayIdentifier.Parse(target))
        ) == true;
}

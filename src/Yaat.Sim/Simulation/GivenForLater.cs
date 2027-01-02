using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.Simulation;

/// <summary>
/// A command an aircraft has been given and has not carried out, with the rest of its transmission that it has not carried out either.
/// </summary>
/// <param name="Blocks">The commands of each block of the transmission still to come, in order.</param>
/// <param name="BlockIndex">Which block it is in.</param>
/// <param name="Index">Which command of that block it is.</param>
/// <param name="IsImmediate">Whether it takes effect as soon as the pilot reacts, with no condition, time or distance to wait for.</param>
/// <param name="IsControllerAi">Whether an AI controller gave it.</param>
/// <param name="AnotherTaxiWaits">Whether a taxi of another transmission, given before it or after it, has not been carried out either.</param>
/// <param name="CarriedCrossings">
/// The runways its queued block carries from a CROSS before it (<see cref="CommandBlock.CrossingsClearedInTransmission"/>); empty in a deferral,
/// whose transmission still holds that CROSS.
/// </param>
internal readonly record struct GivenForLater(
    IReadOnlyList<IReadOnlyList<ParsedCommand>> Blocks,
    int BlockIndex,
    int Index,
    bool IsImmediate,
    bool IsControllerAi,
    bool AnotherTaxiWaits,
    IReadOnlyList<string> CarriedCrossings
)
{
    public IReadOnlyList<ParsedCommand> Block => Blocks[BlockIndex];

    public ParsedCommand Command => Block[Index];

    /// <summary>The commands of the transmission before it, those of the earlier blocks included.</summary>
    public IEnumerable<ParsedCommand> Before => Blocks.Take(BlockIndex).SelectMany(block => block).Concat(Block.Take(Index));

    /// <summary>Every command of its block, this one included.</summary>
    public IEnumerable<GivenForLater> InItsBlock
    {
        get
        {
            GivenForLater given = this;
            return Enumerable.Range(0, Block.Count).Select(index => given with { Index = index });
        }
    }

    /// <summary>
    /// The transmissions whose taxi has not been carried out, whether it waits in <paramref name="deferrals"/>, a reaction delay included, or in
    /// the queue. When each is due is not looked at, since nobody knows when a place or another aircraft's passing comes.
    /// </summary>
    public static IReadOnlySet<int> WaitingTaxis(
        IEnumerable<DeferredDispatch> deferrals,
        IEnumerable<CommandBlock> waiting,
        Func<CommandBlock, IReadOnlyList<ParsedCommand>> commandsOf
    ) =>
        deferrals
            .Where(deferral => deferral.Payload.Blocks.Exists(block => block.Commands.Exists(RunwayEntryHomes.IsNewRoute)))
            .Select(deferral => deferral.GivenInTransmission ?? 0)
            .Concat(waiting.Where(block => commandsOf(block).Any(RunwayEntryHomes.IsNewRoute)).Select(block => block.GivenTransmissionId))
            .ToHashSet();

    /// <summary>The start of each block of a deferred transmission.</summary>
    public static IEnumerable<GivenForLater> StartsOfBlocks(DeferredDispatch deferral, IReadOnlySet<int> waitingTaxis)
    {
        bool anotherTaxiWaits = waitingTaxis.Any(given => given != (deferral.GivenInTransmission ?? 0));
        List<IReadOnlyList<ParsedCommand>> blocks = [.. deferral.Payload.Blocks.Select(block => block.Commands)];
        int immediate = deferral.IsReactionDelay ? deferral.Payload.Blocks.TakeWhile(ReactionDelayed.IsImmediate).Count() : 0;
        return blocks.Select((_, i) => new GivenForLater(blocks, i, 0, i < immediate, deferral.IsControllerAi, anotherTaxiWaits, []));
    }

    /// <summary>The start of each of the blocks <paramref name="waiting"/> in the queue, with those of its transmission that wait with it.</summary>
    public static IEnumerable<(CommandBlock Block, GivenForLater Start)> StartsOfBlocks(
        IReadOnlyList<CommandBlock> waiting,
        Func<CommandBlock, IReadOnlyList<ParsedCommand>> commandsOf,
        IReadOnlySet<int> waitingTaxis
    )
    {
        List<(CommandBlock Block, IReadOnlyList<ParsedCommand> Commands)> all = [.. waiting.Select(block => (block, commandsOf(block)))];
        foreach ((CommandBlock block, IReadOnlyList<ParsedCommand> commands) in all)
        {
            // Zero is no transmission: a block without one stands alone.
            List<(CommandBlock Block, IReadOnlyList<ParsedCommand> Commands)> transmission =
                block.TransmissionId == 0 ? [(block, commands)] : all.FindAll(other => other.Block.TransmissionId == block.TransmissionId);
            int blockIndex = transmission.FindIndex(other => ReferenceEquals(other.Block, block));
            bool anotherTaxiWaits = waitingTaxis.Any(given => given != block.GivenTransmissionId);
            List<IReadOnlyList<ParsedCommand>> blocks = [.. transmission.Select(other => other.Commands)];
            IReadOnlyList<string> carried = block.CrossingsClearedInTransmission ?? [];
            yield return (block, new GivenForLater(blocks, blockIndex, 0, IsImmediate: false, block.IsControllerAi, anotherTaxiWaits, carried));
        }
    }
}

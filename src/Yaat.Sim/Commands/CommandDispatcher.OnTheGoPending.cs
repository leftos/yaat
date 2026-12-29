namespace Yaat.Sim.Commands;

/// <summary>Takes on-the-go instructions out of transmissions that have not been dispatched yet: a reaction delay, a WAIT, WAITD or BEHIND.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Cuts the on-the-go instructions out of the deferrals given before the command being carried out
    /// (<see cref="DeferredDispatch.GivenInTransmission"/>), and returns what went, described. <paramref name="keptOf"/> says for each
    /// block from the first on-the-go one on which of its commands stay, null for a block that goes whole. A deferral left with
    /// nothing goes too. One restored without its number is judged when it fires.
    /// </summary>
    private static List<string> CutPendingOnTheGo(
        AircraftState aircraft,
        DispatchContext ctx,
        Func<List<List<ParsedCommand>>, List<List<int>?>> keptOf
    )
    {
        var lost = new List<string>();
        List<List<DeferredDispatch>> pools = [aircraft.DeferredDispatches, .. ctx.DeferralsSetAside];
        foreach (List<DeferredDispatch> pool in pools)
        {
            foreach (DeferredDispatch pending in pool.FindAll(d => d.GivenInTransmission < ctx.GivenTransmissionId))
            {
                lost.AddRange(CutOnTheGoOf(pending, keptOf));
                if (pending.Payload.Blocks.Count == 0)
                {
                    pool.Remove(pending);
                }
            }
        }

        return lost;
    }

    private static List<string> CutOnTheGoOf(DeferredDispatch pending, Func<List<List<ParsedCommand>>, List<List<int>?>> keptOf)
    {
        List<ParsedBlock> blocks = pending.Payload.Blocks;
        int first = blocks.FindIndex(block => block.Condition is OnTheGoCondition);
        if (first < 0)
        {
            return [];
        }

        List<List<int>?> kept =
        [
            .. blocks[..first].Select(block => IndicesWhere(block.Commands, _ => true)),
            .. keptOf(blocks[first..].ConvertAll(block => block.Commands)),
        ];
        List<string> lost = [.. blocks.Select((block, i) => LostOf(block, kept[i])).OfType<ParsedBlock>().Select(DescribeParsedBlock)];
        if (lost.Count > 0)
        {
            DropGatesWithNothingBehind(blocks, kept);
            pending.CutTo(kept);
        }

        return lost;
    }

    /// <summary>What a cut takes of <paramref name="block"/>; null when it stays as it is.</summary>
    private static ParsedBlock? LostOf(ParsedBlock block, List<int>? kept)
    {
        if (kept is null)
        {
            return block;
        }

        return (kept.Count < block.Commands.Count) ? block with { Commands = [.. block.Commands.Where((_, c) => !kept.Contains(c))] } : null;
    }

    /// <summary>
    /// Drops each block with no commands of its own, a condition only, that has nothing left behind it once what it held back has gone.
    /// </summary>
    private static void DropGatesWithNothingBehind(List<ParsedBlock> blocks, List<List<int>?> kept)
    {
        bool holdsBack = false;
        bool lostBehind = false;
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            if (kept[i] is null)
            {
                lostBehind = true;
            }
            else if ((blocks[i].Commands.Count == 0) && !holdsBack && lostBehind)
            {
                kept[i] = null;
            }
            else
            {
                holdsBack = true;
            }
        }
    }

    /// <summary>
    /// Gives the blocks a fired deferral has queued a source text of their own where its whole text, which a cut leaves as it was
    /// typed, does not name them: a snapshot restore finds a block's commands in its text. Does nothing for a transmission that
    /// dispatched everything its text says.
    /// </summary>
    private static void NameWhatACutLeft(CompoundCommand fired, AircraftState aircraft, DispatchContext ctx)
    {
        if ((ctx.GivenInTransmission is null) || (fired.SourceText is null))
        {
            return;
        }

        List<CommandBlock> queued = aircraft.Queue.Blocks.FindAll(block => !block.IsApplied && (block.TransmissionId == ctx.TransmissionId));
        if ((queued.Count > 0) && (ParseKeptText(fired.SourceText, aircraft) is { } whole) && (CommandCount(whole) != CommandCount(fired)))
        {
            queued.ForEach(block => block.SourceCommandText = OwnTextOf(block, aircraft) ?? block.SourceCommandText);
        }
    }

    private static int CommandCount(CompoundCommand compound) => compound.Blocks.Sum(block => block.Commands.Count);

    /// <summary>The canonical text of a queued block's commands; null when its source text names them, or when that does not read back.</summary>
    private static string? OwnTextOf(CommandBlock block, AircraftState aircraft)
    {
        if ((block.ParsedCommands is not { } commands) || (CommandsFromSource(block, aircraft) is not null))
        {
            return null;
        }

        string text = CanonicalText(commands);
        return ReadsBackAs(aircraft, text, commands) ? text : null;
    }
}

namespace Yaat.Sim.Commands;

/// <summary>Picks the fixes of the flown-route aliases a part that waited still holds, when the part runs.</summary>
public static partial class CommandDispatcher
{
    /// <summary>A compound with the aliases of its acting blocks picked, and one warning for each block dropped with nothing to name.</summary>
    internal readonly record struct PickedCompound(CompoundCommand Compound, IReadOnlyList<DroppedPart> Warnings);

    /// <summary>The commands of a block with their aliases picked, or why the block names nothing.</summary>
    private readonly record struct PickedCommands(List<ParsedCommand> Commands, string? Refusal);

    /// <summary>
    /// <paramref name="compound"/> as it acts on <paramref name="aircraft"/> now: each flown-route alias in a block that applies at
    /// once names its fix off the route being flown, and a block with nothing to name is left out with a warning. The blocks that
    /// apply at once are the leading phase-transparent ones and the first other one, up to the first block behind a condition or
    /// a WAIT. Everything later keeps its aliases. Changes nothing on the aircraft.
    /// </summary>
    internal static PickedCompound PickFixes(CompoundCommand compound, AircraftState aircraft)
    {
        if (!compound.Blocks.Exists(block => HoldsAlias(block.Commands)))
        {
            return new PickedCompound(compound, []);
        }

        List<string> fixes = FlownRouteFixes.NamesOf(aircraft.Targets);
        ParsedBlock?[] left = [.. compound.Blocks];
        var warnings = new List<DroppedPart>();
        int next = 0;
        bool acts = true;
        while (acts && (next < compound.Blocks.Count) && !IsHeldBlock(compound.Blocks[next]))
        {
            int index = next++;
            ParsedBlock block = compound.Blocks[index];
            PickedCommands picked = PickCommands(block.Commands, fixes, aircraft);
            if (picked.Refusal is { } refusal)
            {
                // What stands behind a dropped block acts in its place.
                warnings.Add(DroppedPartWarning(aircraft, DescribeParsedBlock(block), refusal));
                left[index] = null;
                continue;
            }

            left[index] = block with { Commands = picked.Commands };
            acts = IsFullyTransparentBlock(block);
        }

        // A restore parses this text again, so a dropped block leaves it too.
        string? kept = (warnings.Count == 0) ? compound.SourceText : KeptSourceText(compound, left, next);
        string? source = SourceWithPicks(kept, compound.Blocks.Take(next).Where((_, i) => left[i] is not null), fixes, aircraft.Callsign);
        return new PickedCompound(compound with { Blocks = [.. left.OfType<ParsedBlock>()], SourceText = source }, warnings);
    }

    /// <summary>
    /// Picks the aliases of a queued <paramref name="block"/> that is about to fire, in its
    /// <see cref="CommandBlock.ParsedCommands"/>. A block that waited for a fix never names that fix, which may still head the route
    /// when the trigger is met.
    /// </summary>
    /// <returns>Why the block names nothing, its commands left as they were; null when it may fire.</returns>
    internal static string? PickHeldFixes(AircraftState aircraft, CommandBlock block)
    {
        if ((block.ParsedCommands is not { } commands) || !HoldsAlias(commands))
        {
            return null;
        }

        List<string> fixes = FlownRouteFixes.NamesOf(aircraft.Targets);
        if (
            (fixes.Count > 0)
            && (block.Trigger is { Type: BlockTriggerType.ReachFix, FixName: { } reached })
            && fixes[0].Equals(reached, StringComparison.OrdinalIgnoreCase)
        )
        {
            fixes.RemoveAt(0);
        }

        PickedCommands picked = PickCommands(commands, fixes, aircraft);
        if (picked.Refusal is null)
        {
            block.ParsedCommands = picked.Commands;
        }

        return picked.Refusal;
    }

    /// <summary>The warning for a part dropped because an alias in it names nothing.</summary>
    internal static DroppedPart DroppedPartWarning(AircraftState aircraft, string part, string refusal) =>
        new($"{aircraft.Callsign} dropped {part} ({refusal})", refusal);

    private static bool HoldsAlias(List<ParsedCommand> commands) => commands.Exists(static command => command.AliasText is not null);

    /// <summary>Whether a block waits for a condition or a WAIT of its own, so it does not act as the dispatch runs.</summary>
    private static bool IsHeldBlock(ParsedBlock block) =>
        (block.Condition is not null) || block.Commands.Exists(static command => command is WaitCommand or WaitDistanceCommand);

    /// <summary>Parses each command holding an alias again with the fixes it names; the first that names nothing refuses them all.</summary>
    private static PickedCommands PickCommands(List<ParsedCommand> commands, List<string> fixes, AircraftState aircraft)
    {
        var picked = new List<ParsedCommand>(commands.Count);
        foreach (ParsedCommand command in commands)
        {
            if (command.AliasText is not { } text)
            {
                picked.Add(command);
                continue;
            }

            AliasPick pick = RouteFixAliasText.PickFlown(text, fixes, aircraft.Callsign);
            if (pick.Refusal is not null)
            {
                return new PickedCommands([], pick.Refusal);
            }

            ParseResult<ParsedCommand> parsed = CommandParser.Parse(
                pick.Fixes,
                aircraft.FlightPlan.Route,
                FixResolutionContext.From(aircraft.FlightPlan)
            );
            if (parsed.Value is not { } named)
            {
                return new PickedCommands([], $"{RouteFixAliasText.FirstFlownAlias(text)}: {parsed.Reason}");
            }

            picked.Add(named with { PickedText = pick.Fixes });
        }

        return new PickedCommands(picked, null);
    }

    /// <summary>
    /// <paramref name="source"/> with the text of each picked command as it was picked, so the text a block is recovered from
    /// after a snapshot restore describes it. Commands are found in order.
    /// </summary>
    private static string? SourceWithPicks(string? source, IEnumerable<ParsedBlock> acting, List<string> fixes, string callsign)
    {
        int from = 0;
        foreach (string text in acting.SelectMany(block => block.Commands).Select(command => command.AliasText).OfType<string>())
        {
            int at = source?.IndexOf(text, from, StringComparison.Ordinal) ?? -1;
            if (at < 0)
            {
                continue;
            }

            AliasPick pick = RouteFixAliasText.PickFlown(text, fixes, callsign);
            string picked = (pick.Refusal is null) ? pick.Fixes : text;
            source = string.Concat(source.AsSpan(0, at), picked, source.AsSpan(at + text.Length));
            from = at + picked.Length;
        }

        return source;
    }
}

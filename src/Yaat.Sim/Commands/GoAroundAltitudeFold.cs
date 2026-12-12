namespace Yaat.Sim.Commands;

/// <summary>
/// A go-around and an altitude in one block are one go-around carrying that altitude: <c>CM 050, GA</c> and <c>GA, CM 050</c>
/// both fly a go-around climbing and maintaining 5,000 (7110.65 3-8-1's "additional instructions" form, "go around, climb
/// and maintain 5000"), instead of the climb-and-maintain clearing the approach before the go-around runs. The fold runs
/// before the phase gate judges a typed block and again when a queued block fires, so both judges see the one command. A block
/// whose go-around cannot take the altitude — it already carries one or a traffic pattern, or a descend, a maintain-present,
/// a forced or expedited altitude, or a second climb sits beside it — is refused whole with nothing of it applied.
/// </summary>
internal static class GoAroundAltitudeFold
{
    /// <summary>
    /// <paramref name="compound"/> with its leading block folded, or the refusal that block earns. Any later block, and a
    /// leading block behind a condition (which fires later, <see cref="FoldBlock"/> judging it then), is left as typed.
    /// </summary>
    internal static (CompoundCommand Compound, CommandResult? Refusal) FoldTransmission(CompoundCommand compound, int presentAltitudeFt)
    {
        if ((compound.Blocks.Count == 0) || (compound.Blocks[0].Condition is not null))
        {
            return (compound, null);
        }

        List<ParsedCommand> typed = compound.Blocks[0].Commands;
        (List<ParsedCommand> commands, CommandResult? refusal) = FoldBlock(typed, presentAltitudeFt);
        if ((refusal is not null) || ReferenceEquals(commands, typed))
        {
            return (compound, refusal);
        }

        return (compound with { Blocks = [compound.Blocks[0] with { Commands = commands }, .. compound.Blocks.Skip(1)] }, null);
    }

    /// <summary>
    /// <paramref name="commands"/> with a bare go-around and exactly one climb-and-maintain folded into one go-around carrying
    /// that altitude; the block's refusal when it holds a go-around and an altitude command that cannot fold; else the same
    /// list, untouched and unallocated.
    /// </summary>
    internal static (List<ParsedCommand> Commands, CommandResult? Refusal) FoldBlock(List<ParsedCommand> commands, int presentAltitudeFt)
    {
        int goAroundIndex = commands.FindIndex(static cmd => cmd is GoAroundCommand);
        if (goAroundIndex < 0)
        {
            return (commands, null);
        }

        List<int> altitudeIndices = [.. Enumerable.Range(0, commands.Count).Where(index => AssignsAltitude(commands[index]))];
        if (altitudeIndices.Count == 0)
        {
            return (commands, null);
        }

        var goAround = (GoAroundCommand)commands[goAroundIndex];
        bool folds =
            (commands.Count(static cmd => cmd is GoAroundCommand) == 1)
            && (altitudeIndices.Count == 1)
            && (commands[altitudeIndices[0]] is ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None })
            && (goAround.TargetAltitude is null)
            && (goAround.TrafficPattern is null);
        if (folds)
        {
            var climb = (ClimbMaintainCommand)commands[altitudeIndices[0]];
            List<ParsedCommand> folded = [.. commands];
            folded[goAroundIndex] = goAround with { TargetAltitude = climb.Altitude };
            folded.RemoveAt(altitudeIndices[0]);
            return (folded, null);
        }

        ParsedCommand other = commands[altitudeIndices[0]];
        int altitudeFt = AltitudeFor(other, goAround, presentAltitudeFt);
        string otherText = CommandDescriber.DescribeCommand(other);
        return (commands, new CommandResult(false, $"GA with {otherText}: give one altitude, as GA {altitudeFt} or CM {altitudeFt}, GA"));
    }

    /// <summary>
    /// Whether the command assigns an altitude in any form: <see cref="CommandDispatcher.AssignedAltitudeOf"/>'s set (a CM, a
    /// DM, a forced altitude, an expedite that carries one), a maintain-present, or a climb-and-maintain at-or-above /
    /// at-or-below that <see cref="CommandDispatcher.AssignedAltitudeOf"/> leaves out.
    /// </summary>
    private static bool AssignsAltitude(ParsedCommand cmd) =>
        (CommandDispatcher.AssignedAltitudeOf(cmd) is not null) || (cmd is MaintainPresentAltitudeCommand) || (cmd is ClimbMaintainCommand);

    /// <summary>
    /// The altitude the refusal's example forms show: the altitude command's own in whatever form it carries one, else the
    /// go-around's, else the aircraft's present altitude (a maintain-present names no number of its own).
    /// </summary>
    private static int AltitudeFor(ParsedCommand other, GoAroundCommand goAround, int presentAltitudeFt) =>
        other switch
        {
            ClimbMaintainCommand climb => climb.Altitude,
            DescendMaintainCommand descend => descend.Altitude,
            ForceAltitudeCommand forced => forced.Altitude,
            ExpediteCommand { Altitude: { } expedite } => expedite,
            _ => goAround.TargetAltitude ?? presentAltitudeFt,
        };
}

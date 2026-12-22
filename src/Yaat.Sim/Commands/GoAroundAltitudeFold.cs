using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>
/// A go-around and an altitude in one block are one go-around carrying that altitude: <c>CM 050, GA</c> and <c>GA, CM 050</c>
/// both fly a go-around climbing and maintaining 5,000, instead of the climb-and-maintain clearing the approach before the
/// go-around runs. The altitude is an additional instruction to the go-around, which 7110.65 3-8-1's "GO AROUND (additional
/// instructions as necessary)" allows. The fold runs before the phase gate judges a typed block and again when a queued block
/// fires, so both judges see the one command. A block whose go-around cannot take the altitude — it already carries one or a
/// traffic pattern, or a descend, a maintain-present, a forced or expedited altitude, or a second climb sits beside it — is
/// refused whole with nothing of it applied, and is refused when the transmission is issued rather than when it fires.
/// </summary>
internal static class GoAroundAltitudeFold
{
    /// <summary>
    /// <paramref name="compound"/> with its unconditioned leading block folded, or the refusal a block of it earns. Every
    /// block is judged as a fired block is, so a block that can never fold is refused when it is issued rather than when its
    /// condition fires: the first block whose <see cref="FoldBlock"/> returns a refusal refuses the whole transmission. Only an
    /// unconditioned leading block is rewritten; a later or conditioned block keeps its typed commands and folds when it fires,
    /// <see cref="FoldBlock"/> judging it then.
    /// </summary>
    internal static (CompoundCommand Compound, CommandResult? Refusal) FoldTransmission(CompoundCommand compound)
    {
        List<ParsedCommand>? leadingFolded = null;
        for (int index = 0; index < compound.Blocks.Count; index++)
        {
            ParsedBlock block = compound.Blocks[index];
            (List<ParsedCommand> commands, CommandResult? refusal) = FoldBlock(block.Commands);
            if (refusal is not null)
            {
                return (compound, refusal);
            }

            if ((index == 0) && (block.Condition is null) && !ReferenceEquals(commands, block.Commands))
            {
                leadingFolded = commands;
            }
        }

        if (leadingFolded is null)
        {
            return (compound, null);
        }

        return (compound with { Blocks = [compound.Blocks[0] with { Commands = leadingFolded }, .. compound.Blocks.Skip(1)] }, null);
    }

    /// <summary>
    /// <paramref name="commands"/> with a bare go-around and exactly one climb-and-maintain folded into one go-around carrying
    /// that altitude; the block's refusal when it holds a go-around and an altitude command that cannot fold; else the same
    /// list, untouched and unallocated.
    /// </summary>
    internal static (List<ParsedCommand> Commands, CommandResult? Refusal) FoldBlock(List<ParsedCommand> commands)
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

        return (commands, RefusalBeside(goAround, commands[altitudeIndices[0]]));
    }

    /// <summary>
    /// The refusal for a go-around with an altitude command that cannot fold. Only a plain climb-and-maintain beside it has an
    /// altitude the example can name, since the go-around's own form with that altitude (<see cref="HintedGoAround"/>) and
    /// <c>CM {ft}</c> are that form and nothing else; any other altitude command's own altitude, a descend's or an expedite's
    /// included, may sit below the aircraft, so the refusal names none and asks for a climb instead.
    /// </summary>
    private static CommandResult RefusalBeside(GoAroundCommand goAround, ParsedCommand other)
    {
        string otherText = CommandDescriber.DescribeCommand(other);
        if (other is ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None } climb)
        {
            string altitude = AltitudeResolver.FormatFeetToken(climb.Altitude);
            string forms = HintedGoAround(goAround, altitude) is { } hinted ? $"{hinted} or CM {altitude}, GA" : $"CM {altitude}, GA";
            return new CommandResult(false, $"GA with {otherText}: give one altitude, as {forms}");
        }

        return new CommandResult(false, $"GA with {otherText}: give the go-around one climb altitude, as CM then GA");
    }

    /// <summary>
    /// The go-around as the user gave it, its heading or traffic pattern kept, carrying <paramref name="altitude"/>:
    /// <c>GA 270 005</c>, <c>GA MRT 005</c> or <c>GA RH 005</c>. Null for a bare go-around: an altitude alone after GA reads
    /// as a heading, and <c>GA RH</c> would replace the published missed approach a bare go-around keeps, so only the
    /// climb-then-go-around form is offered.
    /// </summary>
    private static string? HintedGoAround(GoAroundCommand goAround, string altitude) =>
        goAround switch
        {
            { TrafficPattern: PatternDirection.Left } => $"GA MLT {altitude}",
            { TrafficPattern: PatternDirection.Right } => $"GA MRT {altitude}",
            { AssignedMagneticHeading: { } heading } => $"GA {heading.ToDisplayString()} {altitude}",
            { RunwayHeading: true } => $"GA RH {altitude}",
            _ => null,
        };

    /// <summary>
    /// Whether the command assigns an altitude in any form: <see cref="CommandDispatcher.AssignedAltitudeOf"/>'s set (a CM, a
    /// DM, a forced altitude, an expedite that carries one), a maintain-present, or a climb-and-maintain at-or-above /
    /// at-or-below that <see cref="CommandDispatcher.AssignedAltitudeOf"/> leaves out.
    /// </summary>
    private static bool AssignsAltitude(ParsedCommand cmd) =>
        (CommandDispatcher.AssignedAltitudeOf(cmd) is not null) || (cmd is MaintainPresentAltitudeCommand) || (cmd is ClimbMaintainCommand);
}

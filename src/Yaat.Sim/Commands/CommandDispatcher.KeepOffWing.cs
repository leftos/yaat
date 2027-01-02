using Yaat.Sim.Phases;

namespace Yaat.Sim.Commands;

/// <summary>Takes <c>KEEP</c> to its handler (<see cref="TrafficSidePassHandler"/>).</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Whether <paramref name="cmd"/> skips every phase gate because its handler judges the phase itself and clears it only once
    /// it accepts: a refusal then leaves the phase as it is and gives the pilot's own reason, never a gate's text.
    /// </summary>
    private static bool IsPhaseJudgedByHandler(ParsedCommand cmd) => cmd is KeepTrafficOffWingCommand;

    /// <summary>
    /// Puts a <c>KEEP</c> last in a block that also moves the aircraft (<see cref="MovesTheAircraft"/>), and the moving command
    /// first, so it drives the phase gate: the aircraft is given its heading, route or phase, and the pass is then judged and
    /// flown from there, whichever was typed first. Any other block stays as typed.
    /// </summary>
    private static CompoundCommand OrderKeepOffWing(CompoundCommand compound) =>
        compound.Blocks.Exists(block => KeepsBesideAMove(block.Commands))
            ? compound with
            {
                Blocks = [.. compound.Blocks.Select(block => KeepsBesideAMove(block.Commands) ? KeepLast(block) : block)],
            }
            : compound;

    private static ParsedBlock KeepLast(ParsedBlock block) =>
        block with
        {
            Commands =
            [
                .. block.Commands.OrderBy(cmd =>
                    IsPhaseJudgedByHandler(cmd) ? 2
                    : MovesTheAircraft(cmd) ? 0
                    : 1
                ),
            ],
        };

    private static bool KeepsBesideAMove(IReadOnlyList<ParsedCommand> commands) =>
        commands.Any(IsPhaseJudgedByHandler) && commands.Any(cmd => !IsPhaseJudgedByHandler(cmd) && MovesTheAircraft(cmd));

    /// <summary>
    /// Whether <paramref name="cmd"/> gives the aircraft somewhere else to go: it ends a pass and takes an axis. A crossing is one,
    /// whose axes are vertical and speed, since it puts its fix on the route. An altitude or a speed stands beside a pass; a
    /// command that takes no axis moves nothing.
    /// </summary>
    private static bool MovesTheAircraft(ParsedCommand cmd) =>
        (CommandDescriber.GetCommandDimension(cmd) != CommandDimension.None)
        && !TrafficSidePassPhase.StandsBeside(PhaseGateType(CommandDescriber.ToCanonicalType(cmd)));

    /// <summary>
    /// Clears the phase chain of a dry-run copy where the dispatch will clear the aircraft's, so a <c>KEEP</c> beside a moving
    /// command is judged on the state it will meet. Returns the context the block then applies under: a direct to fixes the
    /// cleared chain had programmed is not judged again without it.
    /// </summary>
    private static DispatchContext ClearCopyForKeep(AircraftState clone, List<ParsedCommand> commands, DispatchContext dryCtx)
    {
        bool programmed = commands.Exists(cmd => FlightCommandHandler.DirectTypedFixesAreProgrammed(cmd, clone));
        ClearPhaseChainForBlock(clone, commands, "KEEP");
        return programmed ? dryCtx with { ValidateDctFixes = false } : dryCtx;
    }

    /// <summary>
    /// Whether the moving command of a fired block clears the phase chain before it applies because a <c>KEEP</c> beside it is
    /// judged next, as the dispatch of a typed block does. Without a <c>KEEP</c> a fired heading leaves the phase untouched.
    /// </summary>
    private static bool FiredMoveClearsForKeep(ParsedCommand cmd, Phase currentPhase, FiredBlock block) =>
        block.IsDriver
        && (block.Kept is null)
        && KeepsBesideAMove(block.Commands)
        && currentPhase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(cmd))).ClearsThePhase;

    /// <summary>
    /// <c>KEEP L|R [callsign]</c>, with the traffic FOLLOW would take: reported in sight, and the named one or else the one last
    /// reported.
    /// </summary>
    private static CommandResult TryKeepTrafficOffWing(AircraftState aircraft, KeepTrafficOffWingCommand keep, DispatchContext ctx)
    {
        if (TrafficNotInSightRefusal(aircraft) is { } notInSight)
        {
            return notInSight;
        }

        string? target = keep.TargetCallsign ?? aircraft.Approach.LastReportedTrafficCallsign;
        if (string.IsNullOrEmpty(target))
        {
            return new CommandResult(false, SayTrafficCallsign);
        }

        return (NamesItself(aircraft, target) ? null : OtherTrafficReportedRefusal(aircraft, target))
            ?? TrafficSidePassHandler.TryKeepOffWing(aircraft, target, keep.Side, callsign => ctx.FindAircraft?.Invoke(callsign));
    }
}

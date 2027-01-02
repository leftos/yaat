using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;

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
    /// judged next, as the dispatch of a typed block does.
    /// </summary>
    private static bool FiredMoveClearsForKeep(ParsedCommand cmd, Phase currentPhase, FiredBlock block) =>
        block.IsDriver
        && (block.Kept is null)
        && KeepsBesideAMove(block.Commands)
        && currentPhase.CanAcceptCommand(PhaseGateType(CommandDescriber.ToCanonicalType(cmd))).ClearsThePhase;

    /// <summary>
    /// Whether a fired command ends the pass under way, as a typed one does: a heading, a direct or a route, wherever it stands in
    /// its block. A <c>KEEP</c> does not: its handler replaces the pass and takes over its course.
    /// </summary>
    private static bool FiredMoveEndsAPass(ParsedCommand cmd, Phase currentPhase) =>
        (currentPhase is TrafficSidePassPhase) && !IsPhaseJudgedByHandler(cmd) && MovesTheAircraft(cmd);

    /// <summary>
    /// The refusal of a command that would end the pass under way, judged on a copy of the aircraft so that the pass goes on. Null
    /// for a command that applies or leaves the pass, and for one of several in a block, which is judged whole before any of it
    /// applies (<see cref="FiredBlockRefusal"/>).
    /// </summary>
    private static CommandResult? RefusedEndOfAPass(ParsedCommand cmd, AircraftState ac, Phase currentPhase, DispatchContext ctx, FiredBlock block) =>
        (block.Commands.Count == 1) && FiredMoveEndsAPass(cmd, currentPhase)
            ? DryRunValidate(new CompoundCommand([new ParsedBlock(null, [cmd])]), ac, ctx, clearsPhaseChain: false)
            : null;

    /// <summary>
    /// A move fired from a condition that ended the pass takes the lateral axis from what other transmissions queued, as the typed
    /// one does; its own later blocks stay.
    /// </summary>
    private static void DropLateralQueuedByOthers(ParsedCommand cmd, AircraftState ac, Phase currentPhase)
    {
        if (FiredMoveEndsAPass(cmd, currentPhase) && (ac.Queue.Applying is { } firing))
        {
            string source = !string.IsNullOrEmpty(firing.SourceCommandText) ? firing.SourceCommandText : firing.Description;
            DropQueuedLateralBlocks(ac, firing.TransmissionId, source);
        }
    }

    /// <summary>
    /// Drops the lateral part of each block still to be applied (<see cref="HoldsTheLateralBehindAPass"/>), those of
    /// <paramref name="keptTransmissionId"/> aside, and warns of what <paramref name="clearedBy"/> cost. Altitudes and speeds stay.
    /// </summary>
    internal static void DropQueuedLateralBlocks(AircraftState aircraft, int keptTransmissionId, string clearedBy)
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        var lost = new List<string>();
        foreach (CommandBlock block in blocks.ToList())
        {
            if ((block.TransmissionId == keptTransmissionId) || !HoldsTheLateralBehindAPass(block))
            {
                continue;
            }

            CommandBlock? survivor = WithoutLateralPart(block);
            if (ReferenceEquals(survivor, block))
            {
                continue;
            }

            if (survivor is null)
            {
                lost.Add(DescribeQueueBlock(block));
                blocks.Remove(block);
            }
            else
            {
                lost.Add(LateralPartOf(block));
                blocks[blocks.IndexOf(block)] = survivor;
            }
        }

        if (lost.Count > 0)
        {
            aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {clearedBy} (lost: {string.Join(", ", lost)})");
        }
    }

    /// <summary>
    /// Whether a block still to be applied would move the aircraft sideways: a lateral one (<see cref="IsLaterallySuperseded"/>),
    /// or one with a crossing, which puts its fix on the route.
    /// </summary>
    private static bool HoldsTheLateralBehindAPass(CommandBlock block) =>
        IsLaterallySuperseded(block, CommandDimension.Lateral, false)
        || (!block.IsApplied && (block.TransmissionId != 0) && (block.ParsedCommands?.Exists(ApproachDirectCrossings.IsCarriedCrossing) ?? false));

    private static bool TakesTheLateralBehindAPass(ParsedCommand cmd) =>
        ((CommandDescriber.GetQueuedCommandDimension(cmd) & CommandDimension.Lateral) != 0) || ApproachDirectCrossings.IsCarriedCrossing(cmd);

    /// <summary>
    /// What is left of <paramref name="block"/> without its lateral commands. Null when nothing is, or when it cannot be rebuilt
    /// from part of itself: no commands to read, a navigation follow-on, or no context, which a follow-on restored from a
    /// snapshot that does not mark it one has.
    /// </summary>
    private static CommandBlock? WithoutLateralPart(CommandBlock block)
    {
        if ((block.ParsedCommands is not { } commands) || (commands.Count != block.Commands.Count) || block.IsNavigationFollowUp)
        {
            return null;
        }

        List<int> kept = [.. Enumerable.Range(0, commands.Count).Where(i => !TakesTheLateralBehindAPass(commands[i]))];
        if (kept.Count == commands.Count)
        {
            return block;
        }

        return ((kept.Count > 0) && (block.QueuedContext is { } ctx)) ? RebuildKeeping(block, kept, ctx) : null;
    }

    /// <summary>The commands of a split <paramref name="block"/> that are lost with its lateral part, as the warning names them.</summary>
    private static string LateralPartOf(CommandBlock block) =>
        string.Join(", ", (block.ParsedCommands ?? []).Where(TakesTheLateralBehindAPass).Select(CommandDescriber.DescribeCommand));

    /// <summary>
    /// <c>KEEP L|R [callsign]</c>, with the traffic FOLLOW would take: reported in sight, and the named one or else the one last
    /// reported. In solo training the pilot himself answers that he does not have it in sight.
    /// </summary>
    private static CommandResult TryKeepTrafficOffWing(AircraftState aircraft, KeepTrafficOffWingCommand keep, DispatchContext ctx)
    {
        string? target = keep.TargetCallsign ?? aircraft.Approach.LastReportedTrafficCallsign;
        if (TrafficUnseenRefusal(aircraft, target, ctx) is { } unseen)
        {
            return ctx.SoloTrainingMode
                ? new CommandResult(false, "Unable, negative contact") { PilotUnable = PilotResponder.BuildNegativeContact(aircraft) }
                : unseen;
        }

        if (string.IsNullOrEmpty(target))
        {
            return new CommandResult(false, SayTrafficCallsign);
        }

        return TrafficSidePassHandler.TryKeepOffWing(aircraft, target, keep.Side, callsign => ctx.FindAircraft?.Invoke(callsign));
    }

    /// <summary>
    /// The refusal of a <c>KEEP</c> with no traffic reported in sight, other traffic than <paramref name="target"/> reported, or
    /// <paramref name="target"/> hidden since its report.
    /// </summary>
    private static CommandResult? TrafficUnseenRefusal(AircraftState aircraft, string? target, DispatchContext ctx) =>
        TrafficNotInSightRefusal(aircraft)
        ?? (
            (string.IsNullOrEmpty(target) || NamesItself(aircraft, target))
                ? null
                : OtherTrafficReportedRefusal(aircraft, target) ?? HiddenTrafficRefusal(aircraft, target, ctx)
        );

    /// <summary>The refusal over airborne traffic that cloud or visibility now hides; one gone from the session is the handler's.</summary>
    private static CommandResult? HiddenTrafficRefusal(AircraftState aircraft, string target, DispatchContext ctx) =>
        (ctx.FindAircraft?.Invoke(target) is { IsOnGround: false } traffic)
        && !VisualAcquisition.TryMaintainTrafficContact(aircraft, traffic, ctx.Weather).Acquired
            ? NotInSightRefusal()
            : null;
}

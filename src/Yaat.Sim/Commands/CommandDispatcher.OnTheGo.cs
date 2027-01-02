using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

/// <summary>One value of a climb-out and the transmission the controller gave it in, null for a published or default one.</summary>
internal readonly record struct GivenValue<T>(T Value, int? GivenIn)
    where T : struct;

/// <summary>
/// The lateral part of a climb-out: a traffic pattern, else the heading with the side to turn to it when one was said, else, with
/// neither, the runway heading.
/// </summary>
internal readonly record struct ClimbOutPath(MagneticHeading? Heading, TurnDirection? Turn, PatternDirection? Pattern);

/// <summary>
/// What a go-around is told to fly, on the go (<c>OTG FH 270, CM 30</c>) or with the go-around itself (<c>GA 270 30</c>): its path
/// and its altitude, each null when nothing names it, which leaves the published or default one.
/// </summary>
internal readonly record struct ClimbOut(GivenValue<ClimbOutPath>? Path, GivenValue<int>? AltitudeFt)
{
    internal static ClimbOut Given(ClimbOutPath? path, int? altitudeFt, int givenIn) =>
        new(
            (path is { } flown) ? new GivenValue<ClimbOutPath>(flown, givenIn) : null,
            (altitudeFt is { } ft) ? new GivenValue<int>(ft, givenIn) : null
        );

    /// <summary>What <paramref name="ga"/>, given in <paramref name="givenIn"/>, names; the default climb-out for a bare one.</summary>
    internal static ClimbOut CommandedBy(GoAroundCommand ga, int givenIn)
    {
        bool namesPath = (ga.AssignedMagneticHeading is not null) || ga.RunwayHeading || (ga.TrafficPattern is not null);
        return Given(namesPath ? new ClimbOutPath(ga.AssignedMagneticHeading, null, ga.TrafficPattern) : null, ga.TargetAltitude, givenIn);
    }

    /// <summary>Whether the path is the one the controller gave in <paramref name="given"/>.</summary>
    internal bool HasPathOf(ClimbOut given) => (given.Path is { GivenIn: not null }) && (Path == given.Path);

    /// <summary>Whether the altitude is the one the controller gave in <paramref name="given"/>.</summary>
    internal bool HasAltitudeOf(ClimbOut given) => (given.AltitudeFt is { GivenIn: not null }) && (AltitudeFt == given.AltitudeFt);

    /// <summary>This climb-out with <paramref name="next"/>, applied after it: of the path and of the altitude the one given later.</summary>
    internal ClimbOut With(ClimbOut next) => new(Later(Path, next.Path), Later(AltitudeFt, next.AltitudeFt));

    /// <summary>
    /// The later given of two values, whichever applies first. Given in one transmission, <paramref name="next"/>, the one applied
    /// second, wins; a published or default value yields to any the controller gave.
    /// </summary>
    private static GivenValue<T>? Later<T>(GivenValue<T>? applied, GivenValue<T>? next)
        where T : struct
    {
        if ((applied is not { } first) || (next is not { } second))
        {
            return next ?? applied;
        }

        return ((second.GivenIn ?? int.MinValue) >= (first.GivenIn ?? int.MinValue)) ? second : first;
    }
}

/// <summary>
/// The climb-out flown once what was given is merged (<see cref="GoAroundHelper.Merge"/>), whether its path is an on-the-go one just
/// taken, and whether its altitude is one, or the instructed one a go-around that flies on-the-go instructions keeps.
/// </summary>
internal readonly record struct MergedClimbOut(ClimbOut ClimbOut, bool OnTheGoPath, bool OnTheGoAltitude);

/// <summary>
/// A commanded go-around to start as the merge leaves it: the command with the path and altitude to fly, the climb-out with the
/// transmissions they were given in, and whether the altitude is an on-the-go one.
/// </summary>
internal readonly record struct MergedGoAround(GoAroundCommand Command, ClimbOut ClimbOut, bool OnTheGoAltitude);

/// <summary>Takes the climb-out of a waiting on-the-go instruction out of the queue, for the go-around that flies or replaces it.</summary>
public static partial class CommandDispatcher
{
    /// <summary>
    /// Whether the aircraft's go-around flies an on-the-go heading or altitude itself: IFR traffic that is not in a traffic pattern.
    /// Any other keeps the instruction waiting for the climb-out after it.
    /// </summary>
    internal static bool FliesOnTheGoClimbOut(AircraftState aircraft) =>
        !aircraft.FlightPlan.IsVfr && (aircraft.Phases is { TrafficDirection: null });

    /// <summary>
    /// What a go-around flies of the waiting on-the-go instructions <paramref name="takes"/> picks, the later one winning for the
    /// path and for the altitude, taken out of the queue in the same call. An altitude too low for a go-around is not used. Nothing
    /// for traffic that does not fly one (<see cref="FliesOnTheGoClimbOut"/>).
    /// </summary>
    internal static ClimbOut TakeOnTheGoClimbOut(AircraftState aircraft, Predicate<CommandBlock> takes)
    {
        if (!FliesOnTheGoClimbOut(aircraft))
        {
            return default;
        }

        ClimbOut instructed = TakeClimbOutCommands(aircraft, takes);
        return instructed with { AltitudeFt = UsableOnTheGoAltitude(aircraft, instructed.AltitudeFt) };
    }

    /// <summary>
    /// Dispatches a transmission (<see cref="DispatchCompoundCore"/>), then lets a go-around that is running once it has applied fly
    /// the on-the-go heading and altitude the transmission gave: with the go-around itself or during it.
    /// </summary>
    private static CommandResult DispatchWithOnTheGo(CompoundCommand compound, AircraftState aircraft, DispatchContext ctx)
    {
        CommandResult result = DispatchCompoundCore(compound, aircraft, ctx);
        if (result.Success)
        {
            NameWhatACutLeft(compound, aircraft, ctx);
            FlyInTheRunningGoAround(aircraft, ctx.GroundLayout, block => block.TransmissionId == ctx.TransmissionId);
        }

        return result;
    }

    /// <summary>
    /// A go-around command. One that names a path drops the on-the-go instructions given before it. One that fires from the queue
    /// also flies the on-the-go heading and altitude queued behind it in its own transmission.
    /// </summary>
    private static CommandResult GoAround(GoAroundCommand goAround, AircraftState aircraft, DispatchContext ctx)
    {
        // Read before a traffic pattern given with the go-around puts the aircraft in one.
        bool replaces = (ClimbOut.CommandedBy(goAround, ctx.GivenTransmissionId).Path is not null) && FliesOnTheGoClimbOut(aircraft);
        CommandResult result = PatternCommandHandler.TryGoAround(goAround, aircraft, ctx.GroundLayout, ctx.GivenTransmissionId);
        if (!result.Success)
        {
            return result;
        }

        if (replaces)
        {
            DropOnTheGoGivenBefore(goAround, aircraft, ctx);
        }

        CommandQueue queue = aircraft.Queue;
        FlyInTheRunningGoAround(aircraft, ctx.GroundLayout, block => queue.IsBehindApplying(block) && !ReferenceEquals(block, queue.Applying));
        return result;
    }

    /// <summary>
    /// Merges a commanded go-around with the climb-out a running one flies and with the on-the-go instructions waiting, those given
    /// before one that names a path excepted, which it drops. An on-the-go climb-out is started here and a running go-around whose
    /// path stands is amended here; null then. Else the go-around to start.
    /// </summary>
    internal static MergedGoAround? MergeGoAround(GoAroundCommand ga, AircraftState aircraft, AirportGroundLayout? layout, int givenIn)
    {
        // No route to the room's active runways: the go-around command is not given them.
        PhaseContext ctx = BuildMinimalContext(aircraft, ActiveRunways.Empty, layout);
        var running = aircraft.Phases!.CurrentPhase as GoAroundPhase;
        ClimbOut flown = (running is null) ? default : GoAroundHelper.ClimbOutFlown(ctx, running);
        var commanded = ClimbOut.CommandedBy(ga, givenIn);
        bool dropsEarlier = commanded.Path is not null;
        bool Takes(CommandBlock block) => !aircraft.Queue.IsBehindApplying(block) && !(dropsEarlier && IsGivenBefore(block, aircraft, givenIn));
        if (ga.TrafficPattern is not null)
        {
            if (flown.With(commanded).HasPathOf(commanded) && !IsOnTheGoPathWaiting(aircraft, Takes))
            {
                return new MergedGoAround(ga, commanded, false);
            }

            // A traffic pattern that yields goes whole, its altitude with it.
            commanded = default;
        }

        ClimbOut instructed = TakeOnTheGoClimbOut(aircraft, Takes);
        MergedClimbOut merged = GoAroundHelper.Merge(aircraft, running?.FliesOnTheGo == true, flown, commanded, instructed);
        if (FliesOn(ga, aircraft, running, flown, merged))
        {
            StartOrAmend(ctx, running, merged);
            return null;
        }

        return new MergedGoAround(CommandToStart(ga, commanded, merged.ClimbOut), merged.ClimbOut, merged.OnTheGoAltitude);
    }

    /// <summary>
    /// Whether a commanded go-around starts none of its own: an on-the-go path is flown, or its altitude on the published missed
    /// approach; or a running go-around keeps its path, one that flies an instruction or one the command changes nothing of. A bare
    /// go-around puts VFR traffic in its traffic pattern, so that one always starts.
    /// </summary>
    private static bool FliesOn(GoAroundCommand ga, AircraftState aircraft, GoAroundPhase? running, ClimbOut flown, MergedClimbOut merged) =>
        merged.OnTheGoPath
        || (
            (running is null)
                ? ((merged.ClimbOut.Path is null) && merged.OnTheGoAltitude)
                : ((merged.ClimbOut.Path == flown.Path) && GoesOn(ga, aircraft, running, flown, merged.ClimbOut))
        );

    private static bool GoesOn(GoAroundCommand ga, AircraftState aircraft, GoAroundPhase running, ClimbOut flown, ClimbOut merged) =>
        (ClimbOut.CommandedBy(ga, 0) == default)
            ? ((IsInstructed(running, flown) || (GoAroundHelper.AssignedAltitudeClimbedToFt(aircraft) is not null)) && FliesOnTheGoClimbOut(aircraft))
            : ((merged == flown) || (IsInstructed(running, flown) && (aircraft.Phases is { TrafficDirection: null })));

    /// <summary>Whether a running go-around flies a path or an altitude the controller gave it.</summary>
    private static bool IsInstructed(GoAroundPhase running, ClimbOut flown) =>
        running.FliesOnTheGo || (flown.Path is { GivenIn: not null }) || (flown.AltitudeFt is { GivenIn: not null });

    private static void StartOrAmend(PhaseContext ctx, GoAroundPhase? running, MergedClimbOut merged)
    {
        if (running is null)
        {
            GoAroundHelper.InstallOnTheGoGoAround(ctx, merged.ClimbOut);
        }
        else
        {
            GoAroundHelper.AmendWithOnTheGo(ctx, running, merged);
        }
    }

    /// <summary>
    /// <paramref name="ga"/> as it starts: with its own path at the altitude of <paramref name="merged"/>, or, when its path yields,
    /// with its altitude alone.
    /// </summary>
    private static GoAroundCommand CommandToStart(GoAroundCommand ga, ClimbOut commanded, ClimbOut merged) =>
        merged.HasPathOf(commanded)
            ? ga with
            {
                TargetAltitude = merged.AltitudeFt?.Value,
            }
            : ga with
            {
                AssignedMagneticHeading = null,
                RunwayHeading = false,
            };

    /// <summary>
    /// Gives a running go-around the heading and altitude of the waiting on-the-go blocks <paramref name="takes"/> picks, taken out
    /// of the queue, as far as neither was given to it later. With no go-around running, or for traffic that does not fly one, they
    /// wait for the next climb-out.
    /// </summary>
    private static void FlyInTheRunningGoAround(AircraftState aircraft, AirportGroundLayout? layout, Predicate<CommandBlock> takes)
    {
        if (aircraft.Phases?.CurrentPhase is not GoAroundPhase running)
        {
            return;
        }

        ClimbOut instructed = TakeOnTheGoClimbOut(aircraft, takes);
        if (instructed == default)
        {
            return;
        }

        // No active runways: the climb-out reads none, as for a go-around the controller commands.
        PhaseContext ctx = BuildMinimalContext(aircraft, ActiveRunways.Empty, layout ?? aircraft.Ground.Layout);
        ClimbOut flown = GoAroundHelper.ClimbOutFlown(ctx, running);
        GoAroundHelper.AmendWithOnTheGo(ctx, running, GoAroundHelper.Merge(aircraft, running.FliesOnTheGo, flown, default, instructed));
    }

    /// <summary>
    /// Drops the on-the-go headings and altitudes given before <paramref name="by"/>, an approach clearance or a go-around with a
    /// climb-out of its own that has taken effect, with one warning naming them: those waiting in the queue
    /// (<see cref="CancelClimbOutCommands"/>) and those whose transmission is still deferred (<see cref="CutPendingOnTheGo"/>).
    /// </summary>
    private static void DropOnTheGoGivenBefore(ParsedCommand by, AircraftState aircraft, DispatchContext ctx)
    {
        List<string> lost = CancelClimbOutCommands(aircraft, block => IsGivenBefore(block, aircraft, ctx.GivenTransmissionId));
        lost.AddRange(CutPendingOnTheGo(aircraft, ctx, KeptWithoutClimbOut));
        WarnLost(aircraft, lost, CommandDescriber.DescribeCommand(by));
    }

    /// <summary>
    /// Whether a waiting block was given before the command being carried out, which was given in <paramref name="givenIn"/>: judged
    /// by when the controller gave each (<see cref="CommandBlock.GivenTransmissionId"/>,
    /// <see cref="DispatchContext.GivenTransmissionId"/>), not by when it was queued or takes effect.
    /// </summary>
    private static bool IsGivenBefore(CommandBlock block, AircraftState aircraft, int givenIn) =>
        (block.GivenTransmissionId < givenIn) && !aircraft.Queue.IsBehindApplying(block);

    /// <summary>Whether a waiting on-the-go block <paramref name="takes"/> picks gives a path that the go-around would fly.</summary>
    private static bool IsOnTheGoPathWaiting(AircraftState aircraft, Predicate<CommandBlock> takes) =>
        FliesOnTheGoClimbOut(aircraft)
        && WaitingOnTheGoBlocks(aircraft.Queue, takes)
            .Exists(block =>
            {
                (List<ParsedCommand> commands, List<int> flown) = FlownCommandsOf(block, aircraft);
                return flown.Exists(i => ClimbOutOf(commands[i], aircraft, block.GivenTransmissionId)?.Path is not null);
            });

    /// <summary>
    /// <paramref name="result"/>, the result of the landing clearance <paramref name="clearance"/> (CLAND, CLANDF or LAHSO). One
    /// that applies ends the on-the-go instructions given before it, waiting in the queue or in a transmission still deferred, each
    /// with the rest of its transmission, with one warning naming them; one given in the clearance's own transmission or a later one stays.
    /// </summary>
    private static CommandResult EndingOnTheGo(CommandResult result, ParsedCommand clearance, AircraftState aircraft, DispatchContext ctx)
    {
        if (!result.Success)
        {
            return result;
        }

        CommandQueue queue = aircraft.Queue;
        var lost = new List<string>();
        foreach (CommandBlock block in WaitingOnTheGoBlocks(queue, block => IsGivenBefore(block, aircraft, ctx.GivenTransmissionId)))
        {
            // One chained behind another of them has already gone with it.
            if (!queue.Blocks.Contains(block))
            {
                continue;
            }

            lost.Add(DescribeQueueBlock(block));
            lost.AddRange(queue.DiscardChainRemainder(block));
            queue.Blocks.Remove(block);
        }

        lost.AddRange(CutPendingOnTheGo(aircraft, ctx, chain => chain.ConvertAll<List<int>?>(_ => null)));
        WarnLost(aircraft, lost, CommandDescriber.DescribeCommand(clearance));
        return result;
    }

    /// <summary>The blocks that wait for the climb-out and that <paramref name="takes"/> picks, in queue order.</summary>
    private static List<CommandBlock> WaitingOnTheGoBlocks(CommandQueue queue, Predicate<CommandBlock> takes) =>
        queue.Blocks.FindAll(block => IsWaitingOnTheGo(block) && takes(block));

    private static bool IsWaitingOnTheGo(CommandBlock block) =>
        !block.IsApplied && !block.TriggerMissed && (block.Trigger?.Type == BlockTriggerType.AfterCycleTerminator);

    /// <summary>
    /// Takes the headings and altitudes a go-around flies (<see cref="FlownCommandsOf"/>) out of the waiting on-the-go blocks
    /// <paramref name="takes"/> picks, and returns what they add up to, the later given winning.
    /// <see cref="CancelClimbOutCommands"/> is the wider filter over the same blocks.
    /// </summary>
    private static ClimbOut TakeClimbOutCommands(AircraftState aircraft, Predicate<CommandBlock> takes)
    {
        ClimbOut climbOut = default;
        foreach (CommandBlock block in WaitingOnTheGoBlocks(aircraft.Queue, takes))
        {
            (List<ParsedCommand> commands, List<int> flown) = FlownCommandsOf(block, aircraft);
            if (flown.Count == 0)
            {
                continue;
            }

            climbOut = flown.Aggregate(climbOut, (sum, i) => sum.With(ClimbOutOf(commands[i], aircraft, block.GivenTransmissionId) ?? default));
            LeaveQueued(aircraft, block, commands, [.. Enumerable.Range(0, commands.Count).Except(flown)]);
        }

        return climbOut;
    }

    /// <summary>
    /// The commands of a waiting on-the-go block and the indices of those the climb-out itself can fly
    /// (<see cref="ClimbOutOf"/>): a direct, what is chained behind the block, and a block that counts a WAIT down first stay queued
    /// for after the climb-out.
    /// </summary>
    private static (List<ParsedCommand> Commands, List<int> Flown) FlownCommandsOf(CommandBlock block, AircraftState aircraft)
    {
        List<ParsedCommand> commands = QueuedCommandsOf(block, aircraft);
        return commands.Exists(command => command is WaitCommand or WaitDistanceCommand)
            ? (commands, [])
            : (commands, IndicesWhere(commands, command => ClimbOutOf(command, aircraft, block.GivenTransmissionId) is not null));
    }

    /// <summary>A waiting block's commands, read from its source text after a restore; empty when that no longer names them.</summary>
    private static List<ParsedCommand> QueuedCommandsOf(CommandBlock block, AircraftState aircraft) =>
        block.ParsedCommands ?? CommandsFromSource(block, aircraft) ?? [];

    /// <summary>
    /// Cancels the climb-out of the waiting on-the-go blocks <paramref name="takes"/> picks and returns it described: every lateral
    /// and altitude command of each block and of what is chained behind it, those the go-around cannot fly itself
    /// (<see cref="TakeClimbOutCommands"/>) included. Speeds, frequency changes, squawks and the like stay queued; a WAIT with
    /// nothing left behind it goes too.
    /// </summary>
    private static List<string> CancelClimbOutCommands(AircraftState aircraft, Predicate<CommandBlock> takes)
    {
        CommandQueue queue = aircraft.Queue;
        var lost = new List<string>();
        foreach (CommandBlock gate in WaitingOnTheGoBlocks(queue, takes))
        {
            // One chained behind another of them has already been judged with it.
            int index = queue.Blocks.IndexOf(gate);
            if (index < 0)
            {
                continue;
            }

            List<CommandBlock> chain =
            [
                gate,
                .. queue.Blocks.Skip(index + 1).Where(b => !b.IsApplied && (gate.TransmissionId != 0) && (b.TransmissionId == gate.TransmissionId)),
            ];
            foreach (ClimbOutCut cut in CutsOf(chain, aircraft))
            {
                lost.Add(DescribeCut(cut));
                LeaveQueued(aircraft, cut.Block, cut.Commands, cut.Kept);
            }
        }

        return lost;
    }

    /// <summary>A queued block that loses its climb-out: its commands and the indices of those that stay.</summary>
    private readonly record struct ClimbOutCut(CommandBlock Block, List<ParsedCommand> Commands, List<int> Kept);

    /// <summary>
    /// The blocks of <paramref name="chain"/> that lose a command to <see cref="KeptWithoutClimbOut"/>, in order. A block whose
    /// commands cannot be read stays whole.
    /// </summary>
    private static List<ClimbOutCut> CutsOf(List<CommandBlock> chain, AircraftState aircraft)
    {
        List<List<ParsedCommand>> commands = chain.ConvertAll(block => QueuedCommandsOf(block, aircraft));
        List<ClimbOutCut> parts = [.. KeptWithoutClimbOut(commands).Select((kept, i) => new ClimbOutCut(chain[i], commands[i], kept ?? []))];
        return parts.FindAll(part => part.Kept.Count < part.Commands.Count);
    }

    /// <summary>
    /// The indices of the commands each block of <paramref name="chain"/> keeps once its headings and altitudes are taken: null for
    /// a block left with none, all of them when the chain holds neither. Read from the end, so a WAIT is kept only for what is left
    /// behind it. A block with no commands stays.
    /// </summary>
    private static List<List<int>?> KeptWithoutClimbOut(List<List<ParsedCommand>> chain)
    {
        List<List<int>?> kept = chain.ConvertAll<List<int>?>(commands => IndicesWhere(commands, command => !IsLateralOrAltitude(command)));
        if (chain.TrueForAll(commands => !commands.Exists(IsLateralOrAltitude)))
        {
            return kept;
        }

        return WithoutIdleWaits(chain, kept);
    }

    /// <summary>
    /// <paramref name="kept"/>, the indices of the commands each block of <paramref name="chain"/> keeps, with null for a block left with none and
    /// for a WAIT with nothing left behind it. Read from the end. A block with no commands of its own stays.
    /// </summary>
    private static List<List<int>?> WithoutIdleWaits(List<List<ParsedCommand>> chain, List<List<int>?> kept)
    {
        bool holdsBack = false;
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            List<ParsedCommand> commands = chain[i];
            holdsBack |= (commands.Count == 0) || kept[i]!.Exists(k => commands[k] is not (WaitCommand or WaitDistanceCommand));
            if (!holdsBack)
            {
                kept[i] = null;
            }
        }

        // Behind what holds back, a block can still have lost everything.
        return [.. kept.Select((indices, i) => ((indices is { Count: 0 }) && (chain[i].Count > 0)) ? null : indices)];
    }

    private static bool IsLateralOrAltitude(ParsedCommand command) =>
        (CommandDescriber.GetQueuedCommandDimension(command) & (CommandDimension.Lateral | CommandDimension.Vertical)) != CommandDimension.None;

    /// <summary>What <paramref name="cut"/> takes out of the queue, behind its block's condition label.</summary>
    private static string DescribeCut(ClimbOutCut cut) =>
        (cut.Kept.Count == 0)
            ? DescribeQueueBlock(cut.Block)
            : cut.Block.ConditionLabels().Description
                + string.Join(", ", cut.Commands.Where((_, i) => !cut.Kept.Contains(i)).Select(CommandDescriber.DescribeCommand));

    /// <summary>
    /// The heading or altitude <paramref name="command"/> gives, given in <paramref name="givenIn"/>; null for a command that gives
    /// neither, which stays queued. A turn by degrees is taken from the runway heading, the course the climb-out turns from, and
    /// the present heading is the one the aircraft has as it goes around.
    /// </summary>
    private static ClimbOut? ClimbOutOf(ParsedCommand command, AircraftState aircraft, int givenIn) =>
        command switch
        {
            FlyHeadingCommand fly => HeadingOf(fly.MagneticHeading, null, givenIn),
            FlyPresentHeadingCommand => HeadingOf(aircraft.MagneticHeading, null, givenIn),
            TurnLeftCommand left => HeadingOf(left.MagneticHeading, TurnDirection.Left, givenIn),
            TurnRightCommand right => HeadingOf(right.MagneticHeading, TurnDirection.Right, givenIn),
            LeftTurnCommand left => HeadingOf(ClimbOutCourse(aircraft) - left.Degrees, TurnDirection.Left, givenIn),
            RightTurnCommand right => HeadingOf(ClimbOutCourse(aircraft) + right.Degrees, TurnDirection.Right, givenIn),
            ClimbMaintainCommand { Modifier: AltitudeAssignmentModifier.None } climb => ClimbOut.Given(null, climb.Altitude, givenIn),
            DescendMaintainCommand descend => ClimbOut.Given(null, descend.Altitude, givenIn),
            _ => null,
        };

    private static ClimbOut HeadingOf(MagneticHeading heading, TurnDirection? turn, int givenIn) =>
        ClimbOut.Given(new ClimbOutPath(heading, turn, null), null, givenIn);

    /// <summary>The runway heading, magnetic; the present heading with no runway assigned.</summary>
    private static MagneticHeading ClimbOutCourse(AircraftState aircraft) =>
        aircraft.Phases?.AssignedRunway?.TrueHeading.ToMagnetic(aircraft.Declination) ?? aircraft.MagneticHeading;

    /// <summary>
    /// <paramref name="instructed"/>; null, with a warning, when it is too low for a go-around
    /// (<see cref="PatternCommandHandler.MinimumGoAroundAltitudeFt"/>).
    /// </summary>
    private static GivenValue<int>? UsableOnTheGoAltitude(AircraftState aircraft, GivenValue<int>? instructed)
    {
        if (
            (instructed is not { Value: var altitudeFt })
            || (PatternCommandHandler.MinimumGoAroundAltitudeFt(aircraft) is not { } minimumFt)
            || (altitudeFt >= minimumFt)
        )
        {
            return instructed;
        }

        aircraft.PendingWarnings.Add(
            $"{aircraft.Callsign} OTG {altitudeFt}: not used, a go-around altitude must be at least "
                + $"{PatternCommandHandler.MinimumAboveAirportWords} ft above the airport ({minimumFt} or higher)"
        );
        return null;
    }

    /// <summary>
    /// Leaves in the queue what is left of <paramref name="block"/>: its commands at <paramref name="kept"/>, to be built again from
    /// their source text on the next physics tick as a restored block is, or nothing, its condition then passing to the block
    /// chained behind it (<see cref="CommandQueue.RemovePassingItsCondition"/>).
    /// </summary>
    private static void LeaveQueued(AircraftState aircraft, CommandBlock block, List<ParsedCommand> commands, List<int> kept)
    {
        CommandQueue queue = aircraft.Queue;
        if (kept.Count == 0)
        {
            queue.RemovePassingItsCondition(block);
            return;
        }

        List<ParsedCommand> left = [.. kept.Select(i => commands[i])];
        (string label, string naturalLabel) = block.ConditionLabels();
        queue.Blocks[queue.Blocks.IndexOf(block)] = block.WithOnly(
            kept,
            left,
            new CommandBlockText(
                label + string.Join(", ", left.Select(CommandDescriber.DescribeCommand)),
                naturalLabel + string.Join(", ", left.Select(CommandDescriber.DescribeNatural)),
                SourceOfWhatIsLeft(aircraft, block, commands, left)
            ),
            AggregateDimensions(left)
        );
    }

    /// <summary>
    /// The on-the-go source text of <paramref name="left"/>, the commands of <paramref name="block"/> not taken: the block's part of
    /// its transmission's text without the taken ones, else their canonical text (<see cref="CanonicalText"/>), since a WAIT
    /// typed ahead of its commands does not split. The whole text when neither reads back as those commands.
    /// </summary>
    private static string? SourceOfWhatIsLeft(AircraftState aircraft, CommandBlock block, List<ParsedCommand> commands, List<ParsedCommand> left)
    {
        string[] pieces = block.SourceCommandText?.Split(';', StringSplitOptions.TrimEntries) ?? [];
        return pieces.Select(piece => PieceWithout(aircraft, piece, commands, left)).FirstOrDefault(text => text is not null)
            ?? OnTheGoTextOf(aircraft, CanonicalText(left), left)
            ?? block.SourceCommandText;
    }

    /// <summary>
    /// <paramref name="piece"/> of a transmission's text with only <paramref name="left"/>; null when it does not read back as them.
    /// </summary>
    private static string? PieceWithout(AircraftState aircraft, string piece, List<ParsedCommand> commands, List<ParsedCommand> left)
    {
        string typed = piece.StartsWith(OnTheGoPrefix, StringComparison.OrdinalIgnoreCase) ? piece[OnTheGoPrefix.Length..] : piece;
        return OnTheGoTextOf(aircraft, KeptBlockText(new ParsedBlock(null, commands), new ParsedBlock(null, left), typed), left);
    }

    /// <summary>The canonical text of <paramref name="commands"/>, one block's: a WAIT takes no comma before what it holds back.</summary>
    private static string CanonicalText(List<ParsedCommand> commands) =>
        string.Concat(
                commands.Select(command => CommandDescriber.DescribeCommand(command) + ((command is WaitCommand or WaitDistanceCommand) ? " " : ", "))
            )
            .TrimEnd(' ', ',');

    private const string OnTheGoPrefix = "OTG ";

    /// <summary><paramref name="commandText"/> behind the on-the-go condition; null when it does not read back as <paramref name="left"/>.</summary>
    private static string? OnTheGoTextOf(AircraftState aircraft, string? commandText, List<ParsedCommand> left) =>
        ReadsBackAs(aircraft, OnTheGoPrefix + commandText, left) ? OnTheGoPrefix + commandText : null;

    /// <summary>Whether <paramref name="text"/> parses to one block of <paramref name="commands"/>.</summary>
    private static bool ReadsBackAs(AircraftState aircraft, string text, List<ParsedCommand> commands) =>
        (ParseKeptText(text, aircraft)?.Blocks is [{ } only])
        && only.Commands.Select(CommandDescriber.DescribeCommand).SequenceEqual(commands.Select(CommandDescriber.DescribeCommand));
}

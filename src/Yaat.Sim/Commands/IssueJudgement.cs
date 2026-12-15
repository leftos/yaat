using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Commands;

/// <summary>
/// The axes a command supersedes when it is issued: <see cref="Queue"/> on the pending queue blocks, <see cref="Waits"/> on the
/// controller's pending WAIT / BEHIND deferrals.
/// </summary>
public readonly record struct SupersededAxes(CommandDimension Queue, CommandDimension Waits)
{
    /// <summary>Supersedes nothing.</summary>
    public static SupersededAxes None => default;

    /// <summary>Supersedes blocks and WAITs alike on <paramref name="axes"/>.</summary>
    public static SupersededAxes Both(CommandDimension axes) => new(axes, axes);

    public static SupersededAxes operator |(SupersededAxes a, SupersededAxes b) => new(a.Queue | b.Queue, a.Waits | b.Waits);
}

/// <summary>
/// The issue-time judgement of a reaction-delayed command (<see cref="CommandDispatcher.JudgeAtIssue"/>): the refusal it gets now,
/// or null, and what an undelayed dispatch of it would supersede.
/// </summary>
public readonly record struct IssueJudgement(CommandResult? Refusal, SupersededAxes Superseded);

/// <summary>
/// The superseding command as the queue-clear warning knows it: the <see cref="Name"/> it is given, and the descriptions of its
/// <see cref="Blocks"/> and of its unconditional <see cref="Commands"/>, since what it re-issues is not reported lost.
/// </summary>
public sealed record Superseder(string Name, IReadOnlyList<string> Blocks, IReadOnlyList<string> Commands);

/// <summary>
/// A later command's supersede of a command still inside its own reaction delay: the axes the later one (<see cref="By"/>)
/// takes, applied to what the earlier one queues and defers once it fires.
/// </summary>
public sealed record Overtake(CommandDimension QueueAxes, CommandDimension WaitAxes, Superseder By)
{
    public OvertakeDto ToSnapshot() =>
        new()
        {
            QueueAxes = QueueAxes,
            WaitAxes = WaitAxes,
            By = By.Name,
            ByBlocks = [.. By.Blocks],
            ByCommands = [.. By.Commands],
        };

    public static Overtake FromSnapshot(OvertakeDto dto) => new(dto.QueueAxes, dto.WaitAxes, new Superseder(dto.By, dto.ByBlocks, dto.ByCommands));
}

/// <summary>
/// The transmission counter and deferrals of an aircraft just before a deferral fires, so what the fire itself queued or
/// deferred can be told from what was there.
/// </summary>
internal readonly record struct PendingBeforeFire(int LastTransmissionId, IReadOnlyList<DeferredDispatch> Deferrals)
{
    internal static PendingBeforeFire Of(AircraftState aircraft) => new(aircraft.Queue.LastTransmissionId, [.. aircraft.DeferredDispatches]);
}

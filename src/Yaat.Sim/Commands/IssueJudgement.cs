using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Commands;

/// <summary>
/// The axes a command supersedes when it is issued: <see cref="Queue"/> on the pending queue blocks, <see cref="Waits"/> on the
/// controller's pending WAIT / BEHIND deferrals.
/// </summary>
public readonly record struct SupersededAxes(CommandDimension Queue, CommandDimension Waits)
{
    /// <summary>
    /// For a command that flies the running leg on (a direct appended to the route, a DEPART from a fix ahead on it): the axes it
    /// takes from what waits behind that leg, in place of <see cref="Queue"/>. Null for one that replaces the leg, or has no lateral
    /// part.
    /// </summary>
    public CommandDimension? KeptLegAxes { get; init; }

    /// <summary>
    /// For a command that takes the aircraft off the route it flies: that route, read before the command applies. What waits behind
    /// a finished direct for a fix of it is lost. Null for a command that keeps the route.
    /// </summary>
    public IReadOnlyList<NavigationTarget>? LeftRoute { get; init; }

    /// <summary>Supersedes nothing.</summary>
    public static SupersededAxes None => default;

    /// <summary>Supersedes blocks and WAITs alike on <paramref name="axes"/>.</summary>
    public static SupersededAxes Both(CommandDimension axes) => new(axes, axes);

    public static SupersededAxes operator |(SupersededAxes a, SupersededAxes b) =>
        new(a.Queue | b.Queue, a.Waits | b.Waits) { KeptLegAxes = JoinKeptLeg(a, b), LeftRoute = a.LeftRoute ?? b.LeftRoute };

    /// <summary>The leg is flown on when one of the two flies it on and neither replaces it.</summary>
    private static CommandDimension? JoinKeptLeg(SupersededAxes a, SupersededAxes b) =>
        ((a.KeptLegAxes ?? b.KeptLegAxes) is null) || a.ReplacesLeg || b.ReplacesLeg ? null : (a.KeptLegAxes ?? a.Queue) | (b.KeptLegAxes ?? b.Queue);

    private bool ReplacesLeg => (KeptLegAxes is null) && ((Queue & CommandDimension.Lateral) != 0);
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
    /// <summary>
    /// Whether the later command has already taken effect (an instructor verb, which no delay holds back), so the earlier one also
    /// loses, before it dispatches, what it would apply at once on <see cref="QueueAxes"/>
    /// (<see cref="CommandDispatcher.CutOvertaken"/>). False for a delayed command: it fires later and replaces that part itself.
    /// </summary>
    public bool CutsImmediatePart { get; init; }

    /// <summary>The later command's <see cref="SupersededAxes.KeptLegAxes"/>, judged with the earlier one applied.</summary>
    public CommandDimension? KeptLegAxes { get; init; }

    /// <summary>
    /// Whether the later command goes around (<see cref="CommandDispatcher.SupersedeAtIssue"/>), so the on-the-go blocks the earlier
    /// one queues are left for that go-around.
    /// </summary>
    public bool KeepsOnTheGo { get; init; }

    /// <summary>What the later command takes from the earlier one's queued blocks and deferrals.</summary>
    internal SupersededAxes Axes => new(QueueAxes, WaitAxes) { KeptLegAxes = KeptLegAxes };

    public OvertakeDto ToSnapshot() =>
        new()
        {
            QueueAxes = QueueAxes,
            WaitAxes = WaitAxes,
            By = By.Name,
            ByBlocks = [.. By.Blocks],
            ByCommands = [.. By.Commands],
            CutsImmediatePart = CutsImmediatePart,
            KeptLegAxes = KeptLegAxes,
            KeepsOnTheGo = KeepsOnTheGo,
        };

    public static Overtake FromSnapshot(OvertakeDto dto) =>
        new(dto.QueueAxes, dto.WaitAxes, new Superseder(dto.By, dto.ByBlocks, dto.ByCommands))
        {
            CutsImmediatePart = dto.CutsImmediatePart,
            KeptLegAxes = dto.KeptLegAxes,
            KeepsOnTheGo = dto.KeepsOnTheGo,
        };
}

/// <summary>
/// What an overtaken deferral still dispatches when it fires (<see cref="CommandDispatcher.CutOvertaken"/>): its payload without
/// what its overtakes cut, with no block left when they cut everything, and what each of them cut, in the order of
/// <see cref="DeferredDispatch.OvertakenBy"/>. Derived at each fire, never stored.
/// </summary>
internal readonly record struct OvertakenPayload(CompoundCommand Payload, IReadOnlyList<List<ParsedBlock>> Cuts);

/// <summary>
/// The transmission counter and deferrals of an aircraft just before a deferral fires, so what the fire itself queued or
/// deferred can be told from what was there.
/// </summary>
internal readonly record struct PendingBeforeFire(int LastTransmissionId, IReadOnlyList<DeferredDispatch> Deferrals)
{
    internal static PendingBeforeFire Of(AircraftState aircraft) => new(aircraft.Queue.LastTransmissionId, [.. aircraft.DeferredDispatches]);
}

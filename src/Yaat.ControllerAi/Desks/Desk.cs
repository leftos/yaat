namespace Yaat.ControllerAi.Desks;

/// <summary>An instruction whose number was settled, and the aircraft it was for.</summary>
/// <param name="Number">The instruction's number.</param>
/// <param name="AircraftId">The aircraft's id.</param>
internal readonly record struct SettledInstruction(long Number, string AircraftId);

/// <summary>The instructions one settling counted as refused.</summary>
/// <param name="Refused">Those reported refused, in the order of the reports.</param>
/// <param name="Expired">Those with no report by their deadline, by aircraft id, ordinal.</param>
internal sealed record Settlement(IReadOnlyList<SettledInstruction> Refused, IReadOnlyList<SettledInstruction> Expired);

/// <summary>
/// One controller's desk, for the position's life: the clock, the pacing of its frequency, what it remembers of each aircraft
/// and the numbering of what it says. The rules of the position keep none of that.
/// </summary>
/// <param name="positionId">The position's id.</param>
/// <param name="pacing">The position's pacing.</param>
/// <param name="numbers">The counter the positions of the run share.</param>
/// <param name="memories">Where the position's memories are kept.</param>
internal sealed class Desk(string positionId, Pacing pacing, InstructionNumbers numbers, IAircraftMemories memories)
{
    /// <summary>How long past the longest delay before a pilot acts an instruction may still go without a report.</summary>
    public const double EffectGraceSeconds = 15;

    private readonly List<IssuedInstruction> _issued = [];
    private double _nowSeconds;
    private double _effectWindowSeconds;

    /// <summary>What <see cref="TryIssue"/>, <see cref="TryGive"/> and an instruction's answer gave out this tick, in order.</summary>
    public IReadOnlyList<IssuedInstruction> IssuedThisTick => _issued;

    /// <summary>The position's id.</summary>
    public string PositionId => positionId;

    /// <summary>The time of the tick.</summary>
    public double NowSeconds => _nowSeconds;

    /// <summary>Starts a tick.</summary>
    /// <param name="nowSeconds">The time of the tick.</param>
    /// <param name="effectWindowSeconds">
    /// How long an instruction given in this tick may go without a report: the longest delay before a pilot acts, and
    /// <see cref="EffectGraceSeconds"/>.
    /// </param>
    public void BeginTick(double nowSeconds, double effectWindowSeconds)
    {
        _nowSeconds = nowSeconds;
        _effectWindowSeconds = effectWindowSeconds;
        _issued.Clear();
        pacing.BeginTick();
    }

    /// <summary>
    /// Takes in the host's reports, in their order, then counts every instruction past its deadline as refused. A report on a
    /// number the desk does not wait for changes nothing.
    /// </summary>
    /// <param name="reports">The reports since the last tick.</param>
    /// <returns>What was refused and what expired.</returns>
    public Settlement Settle(IReadOnlyList<InstructionReport> reports)
    {
        var refused = new List<SettledInstruction>();
        foreach (InstructionReport report in reports)
        {
            if ((TakeIn(report) is { } aircraftId) && (report.Kind == ReportKind.Refused))
            {
                refused.Add(new SettledInstruction(report.Number, aircraftId));
            }
        }

        var expired = new List<SettledInstruction>();
        foreach ((string aircraftId, AircraftMemory memory) in memories.All.OrderBy(entry => entry.AircraftId, StringComparer.Ordinal))
        {
            if ((memory.InFlight is { } number) && (_nowSeconds > memory.DeadlineSeconds))
            {
                memory.Settle(new InstructionReport(number, ReportKind.Refused, "no report by the deadline"), _nowSeconds);
                expired.Add(new SettledInstruction(number, aircraftId));
            }
        }

        return new Settlement(refused, expired);
    }

    /// <summary>What the position remembers of the aircraft, a new memory when there is none.</summary>
    public AircraftMemory MemoryOf(string aircraftId) => memories.For(aircraftId);

    /// <summary>
    /// Whether the rule may act for the aircraft now: no instruction of its stands, nothing is in flight, no refusal is backing
    /// off and the controller has not given up.
    /// </summary>
    public bool CanAct(string rule, string aircraftId) =>
        (memories.Find(aircraftId) is not { } memory) || (!memory.IsStanding(rule) && memory.CanAct(_nowSeconds));

    /// <summary>Whether an instruction the rule gave the aircraft stands.</summary>
    public bool IsStanding(string rule, string aircraftId) => memories.Find(aircraftId)?.IsStanding(rule) ?? false;

    /// <summary>Notes that a pass of the rule has seen the aircraft.</summary>
    /// <returns>True when an earlier pass had seen it already.</returns>
    public bool MarkSeen(string rule, string aircraftId) => memories.For(aircraftId).MarkSeen(rule);

    /// <summary>The rule applies to the aircraft: its think time starts, or goes on.</summary>
    public void Notice(string rule, string aircraftId) => memories.For(aircraftId).StartThinking(rule, _nowSeconds);

    /// <summary>The rule applies to the aircraft and needs no more thought: a think time that starts now is over already.</summary>
    public void NoticeThoughtOver(string rule, string aircraftId) =>
        memories.For(aircraftId).StartThinking(rule, _nowSeconds - Pacing.ThinkSeconds(aircraftId, rule));

    /// <summary>The rule does not apply to the aircraft: a think time it started is forgotten.</summary>
    public void Forget(string rule, string aircraftId) => memories.Find(aircraftId)?.StopThinking(rule);

    /// <summary>
    /// Gives the instruction once the think time of <see cref="Reason.Rule"/> is over and the frequency is free. It then stands:
    /// the rule may not act for the aircraft again until it is refused, dropped or cleared.
    /// </summary>
    /// <returns>False when the rule must try again on a later tick.</returns>
    public bool TryIssue(string aircraftId, Instruction instruction, Reason why)
    {
        if (TryGive(aircraftId, instruction, why) is not { } issued)
        {
            return false;
        }

        memories.For(aircraftId).MarkStanding(why.Rule, issued.Number);
        return true;
    }

    /// <summary>
    /// <see cref="TryIssue"/> for an instruction that does not stand: once it is settled the rule may act for the aircraft again, so
    /// one that was refused or lost is given anew.
    /// </summary>
    /// <returns>The instruction; null when the rule must try again on a later tick.</returns>
    public IssuedInstruction? TryGive(string aircraftId, Instruction instruction, Reason why) =>
        (TryNumber(memories.For(aircraftId), aircraftId, why.Rule, instruction is Instruction.Standby) is { } number)
            ? Record(number, aircraftId, instruction, why)
            : null;

    /// <summary>
    /// The number of an instruction the host words itself, once the rule's think time is over and the frequency is free. The
    /// instruction is then in flight.
    /// </summary>
    /// <param name="memory">The aircraft's memory.</param>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <param name="rule">The rule's name.</param>
    /// <returns>Null when the rule must try again on a later tick.</returns>
    public long? TryInstruct(AircraftMemory memory, string aircraftId, string rule) => TryNumber(memory, aircraftId, rule, false);

    /// <summary>
    /// <see cref="TryInstruct"/> for the answer to a pilot's request: the think time runs from when the call was heard, so a later caller
    /// never goes ahead only because another's think time started again. It never ends on the tick the rule notices the
    /// request, so the controller has seen every request of that tick before it answers one.
    /// </summary>
    /// <param name="memory">The aircraft's memory.</param>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <param name="rule">The rule's name.</param>
    /// <param name="heardAtSeconds">When the pilot's call was heard.</param>
    /// <param name="isStandby">Whether the answer is a standby.</param>
    /// <returns>Null when the rule must try again on a later tick.</returns>
    public long? TryAnswer(AircraftMemory memory, string aircraftId, string rule, double heardAtSeconds, bool isStandby)
    {
        memory.StartThinking(rule, _nowSeconds);
        bool noticedEarlier = _nowSeconds > memory.ThinkingSinceSeconds;
        return (noticedEarlier && TryTransmitAfter(heardAtSeconds, aircraftId, rule)) ? MarkIssued(memory, isStandby) : null;
    }

    /// <summary>
    /// <see cref="TryAnswer(AircraftMemory, string, string, double, bool)"/> for an answer the core words as an instruction. It does not
    /// stand: once it is settled the rule may act for the aircraft again.
    /// </summary>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <param name="instruction">The answer.</param>
    /// <param name="why">Why, and the rule whose think time it is.</param>
    /// <param name="heardAtSeconds">When the pilot's call was heard.</param>
    /// <returns>The instruction; null when the rule must try again on a later tick.</returns>
    public IssuedInstruction? TryAnswer(string aircraftId, Instruction instruction, Reason why, double heardAtSeconds) =>
        (TryAnswer(memories.For(aircraftId), aircraftId, why.Rule, heardAtSeconds, instruction is Instruction.Standby) is { } number)
            ? Record(number, aircraftId, instruction, why)
            : null;

    /// <summary>
    /// Takes the frequency for something that is no instruction to the aircraft, a call to another position about it, once the
    /// rule's think time is over and the frequency is free.
    /// </summary>
    /// <param name="memory">The aircraft's memory.</param>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <param name="rule">The rule's name.</param>
    /// <returns>False when the rule must try again on a later tick.</returns>
    public bool TryTransmit(AircraftMemory memory, string aircraftId, string rule)
    {
        memory.StartThinking(rule, _nowSeconds);
        return TryTransmitAfter(memory.ThinkingSinceSeconds, aircraftId, rule);
    }

    /// <summary>Forgets every aircraft and every transmission. The numbering goes on.</summary>
    public void Reset()
    {
        memories.Clear();
        pacing.Reset();
        _issued.Clear();
    }

    private bool TryTransmitAfter(double thinkFromSeconds, string aircraftId, string rule)
    {
        if ((_nowSeconds < thinkFromSeconds + Pacing.ThinkSeconds(aircraftId, rule)) || !pacing.CanTransmit(_nowSeconds))
        {
            return false;
        }

        pacing.MarkTransmitted(_nowSeconds);
        return true;
    }

    private long? TryNumber(AircraftMemory memory, string aircraftId, string rule, bool isStandby) =>
        TryTransmit(memory, aircraftId, rule) ? MarkIssued(memory, isStandby) : null;

    private IssuedInstruction Record(long number, string aircraftId, Instruction instruction, Reason why)
    {
        var issued = new IssuedInstruction(number, positionId, aircraftId, instruction, why);
        _issued.Add(issued);
        return issued;
    }

    private long MarkIssued(AircraftMemory memory, bool isStandby)
    {
        long number = numbers.Next();
        memory.MarkIssued(number, _nowSeconds, _effectWindowSeconds, isStandby);
        return number;
    }

    /// <summary>Takes in one report.</summary>
    /// <returns>The aircraft it is about; null when the desk does not wait for that number.</returns>
    private string? TakeIn(InstructionReport report)
    {
        foreach ((string aircraftId, AircraftMemory memory) in memories.All)
        {
            if (memory.Settle(report, _nowSeconds))
            {
                return aircraftId;
            }
        }

        return null;
    }
}

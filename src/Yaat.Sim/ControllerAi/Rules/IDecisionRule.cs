using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// What one rule evaluation sees: the tick, the position it runs for, that position's jurisdiction, and the brain's per-aircraft
/// memos.
/// </summary>
public sealed class AiRuleScope
{
    private GroundRequestQueue? _queue;
    private Desk? _desk;
    private TrafficPicture? _picture;

    public required AiTickContext Tick { get; init; }

    public required AiPositionConfig Position { get; init; }

    public required IReadOnlyList<AircraftState> Jurisdiction { get; init; }

    public required Dictionary<string, AiAircraftMemo> Memos { get; init; }

    /// <summary>The position's transmission pacing (one per brain).</summary>
    public required AiPacing Pacing { get; init; }

    /// <summary>Grace past the pilot-reaction delay after which an issued command whose effect never showed counts as rejected.</summary>
    public const double EffectGraceSeconds = Desk.EffectGraceSeconds;

    public double Now => Tick.ElapsedSeconds;

    /// <summary>
    /// The position's desk in the core. A brain hands every scope its one desk; a scope made without one, for a rule run alone,
    /// sets one up over its own memos and pacing.
    /// </summary>
    internal Desk Desk
    {
        get => _desk ??= DeskOfItsOwn();
        init => _desk = value;
    }

    /// <summary>
    /// Finds who works a departure next, for <see cref="Picture"/>. It remembers its catalog lookups, so the Ground brain hands every
    /// scope its one; any other scope starts with a fresh one.
    /// </summary>
    internal DeparturePosition NextPositions { get; init; } = new();

    /// <summary>The tick's traffic as the core sees it, built on first use for the core rules the request queue serves.</summary>
    internal TrafficPicture Picture => _picture ??= PictureBuilder.Build(this, NextPositions);

    /// <summary>
    /// Ground's pending requests for this tick in the order it serves them, ranked on first use
    /// (<see cref="GroundRequestQueue.ForGround"/>).
    /// </summary>
    public GroundRequestQueue GroundQueue => _queue ??= GroundRequestQueue.ForGround(this);

    /// <summary>
    /// What the held pushback entries of <see cref="GroundQueue"/> reserve this tick, decided before the walk serves any entry: a
    /// held push's ramp area and stand alley, which a later pushback entry and any taxi request the hold check can hold, wherever it
    /// is queued, must not take (<see cref="GroundReservations"/>).
    /// </summary>
    public GroundReservations Reservations { get; } = new();

    /// <summary>
    /// The position's wait graph (<see cref="GroundWaitGraph"/>), carried tick to tick: the Ground brain hands every scope its one
    /// graph; a position with no queue keeps the fresh one each scope starts with.
    /// </summary>
    public GroundWaitGraph Waits { get; init; } = new();

    /// <summary>
    /// The single way a decision rule outside the core acts: starts (or continues) the aircraft's think-time clock for the rule,
    /// and once the think time has elapsed and the position may transmit, issues the command under the number the desk gives
    /// it. Returns false when the rule must try again on a later tick.
    /// </summary>
    public bool TryIssue(AircraftState aircraft, AiAircraftMemo memo, string canonical, AiIntent intent) =>
        Send(aircraft.Callsign, memo, new Wording(canonical, null), intent, Desk.TryInstruct(memo.Memory, aircraft.Callsign, intent.Rule));

    /// <summary>
    /// <see cref="TryIssue"/> for the answer to a pilot request: the think time runs from when the request was heard, so a
    /// later caller never jumps one heard first only because its clock restarted; it never ends on the tick the rule
    /// first notices the request, so the position has seen every other request of that tick before it answers one.
    /// </summary>
    public bool TryAnswer(AircraftState aircraft, AiAircraftMemo memo, string canonical, AiIntent intent, PilotPendingRequest request) =>
        Answer(aircraft, memo, new Wording(canonical, null), intent, request);

    /// <summary>
    /// <see cref="TryAnswer"/> with a standby: <c>STBY</c>, then <paramref name="reason"/>'s coded text when there is one. The reason's
    /// words go with the request (<see cref="AiCommandRequest.StandbyWords"/>), so what is said is what the command carries.
    /// </summary>
    internal bool TryStandBy(AircraftState aircraft, AiAircraftMemo memo, SaidReason? reason, AiIntent intent, PilotPendingRequest request) =>
        Answer(aircraft, memo, (reason is null) ? new Wording("STBY", null) : WordingOf(InstructionWords.ForReason(reason)), intent, request);

    /// <summary>
    /// <see cref="TryAnswer"/> with a core instruction: <see cref="Desk"/> gives it, and its words are sent.
    /// </summary>
    /// <param name="ask">The request answered.</param>
    /// <param name="instruction">The answer.</param>
    /// <param name="detail">The rationale.</param>
    /// <param name="standbySaid">The reason the crew hears of a standby; null for every other instruction.</param>
    /// <returns>False when the rule must try again on a later tick.</returns>
    internal bool TryAnswer(TaxiAsk ask, Instruction instruction, string detail, SaidReason? standbySaid)
    {
        var why = new Reason(ask.Rule, detail);
        if (Desk.TryAnswer(ask.Aircraft.Callsign, instruction, why, ask.Request.ControllerHeardAtSeconds) is not { } issued)
        {
            return false;
        }

        Wording wording = WordingOf(instruction, standbySaid);
        return Send(issued.AircraftId, ask.Memo, wording, new AiIntent(why.Rule, why.Detail), issued.Number);
    }

    /// <summary>Words an instruction a core rule gave at <see cref="Desk"/> and issues it.</summary>
    internal void Send(IssuedInstruction issued) =>
        Send(
            issued.AircraftId,
            new MemoTable(Memos).MemoFor(issued.AircraftId),
            new Wording(InstructionWords.For(issued.Instruction), null),
            new AiIntent(issued.Why.Rule, issued.Why.Detail),
            issued.Number
        );

    /// <summary>The aircraft's memo, a new one when there is none, with the ground layout the aircraft is on now.</summary>
    public AiAircraftMemo MemoFor(AircraftState aircraft)
    {
        AiAircraftMemo memo = new MemoTable(Memos).MemoFor(aircraft.Callsign);
        memo.GroundLayout = Tick.LayoutFor(aircraft);
        return memo;
    }

    /// <summary>A command's text, with the words of the reason a standby carries.</summary>
    private readonly record struct Wording(string Canonical, PilotSpeechText? StandbyWords);

    private static Wording WordingOf(Instruction instruction, SaidReason? standbySaid)
    {
        if (instruction is not Instruction.Standby standby)
        {
            return new Wording(InstructionWords.For(instruction), null);
        }

        SaidReason said = standbySaid ?? throw new ArgumentNullException(nameof(standbySaid), "A standby is sent with its reason");
        return WordingOf(InstructionWords.ForStandby(standby, said));
    }

    private static Wording WordingOf((string Canonical, PilotSpeechText Words) standby) => new(standby.Canonical, standby.Words);

    private bool Answer(AircraftState aircraft, AiAircraftMemo memo, Wording wording, AiIntent intent, PilotPendingRequest request) =>
        Send(aircraft.Callsign, memo, wording, intent, Desk.TryAnswer(memo.Memory, aircraft.Callsign, intent.Rule, request.ControllerHeardAtSeconds));

    private bool Send(string callsign, AiAircraftMemo memo, Wording wording, AiIntent intent, long? number)
    {
        if (number is not { } issued)
        {
            return false;
        }

        var request = new AiCommandRequest(issued, Position, callsign, wording.Canonical, intent, wording.StandbyWords);
        Tick.Sink.Issue(request);
        memo.RememberRequest(request);
        return true;
    }

    private Desk DeskOfItsOwn()
    {
        var desk = new Desk(Position.PositionId, Pacing.Core, Tick.Numbers, new MemoTable(Memos));
        desk.BeginTick(Now, Tick.Scenario.CommandRunDelayMaxSeconds + EffectGraceSeconds);
        return desk;
    }

    /// <summary>
    /// Closes every open episode of <paramref name="kind"/> for this position whose subject is not in
    /// <paramref name="stillPresent"/>.
    /// </summary>
    public void CloseVanished(AiAnomalyKind kind, IReadOnlySet<string> stillPresent)
    {
        foreach (string subject in Tick.Anomalies.OpenSubjects(kind, Position.PositionId))
        {
            if (!stillPresent.Contains(subject))
            {
                Tick.Anomalies.Close(kind, Position.PositionId, subject, Now);
            }
        }
    }
}

/// <summary>One decision or watchdog rule of a brain. Rules run in the brain's fixed order and must iterate deterministically.</summary>
public interface IDecisionRule
{
    string Name { get; }

    void Evaluate(AiRuleScope scope);
}

/// <summary>
/// A decision rule that serves entries of the position's request queue (<see cref="AiRuleScope.GroundQueue"/>). The brain lets every
/// such rule do its per-tick work outside the queue, walks the queue asking each entry's owning rule to serve it, then lets
/// every rule finish its pass.
/// </summary>
public interface IQueueServingRule : IDecisionRule
{
    /// <summary>Whether this rule owns entries of <paramref name="kind"/>.</summary>
    bool Serves(QueuedRequestKind kind);

    /// <summary>The pass's work for aircraft that are not this rule's entries (forgetting a think time, re-checking an issued command).</summary>
    void BeginPass(AiRuleScope scope);

    /// <summary>Answers one of this rule's entries, or leaves it for a later tick.</summary>
    void Serve(AiRuleScope scope, QueuedRequest entry);

    /// <summary>Closes the pass: forgets what no longer applies and closes vanished anomalies.</summary>
    void EndPass(AiRuleScope scope);
}

/// <summary>How a queue-serving rule runs on its own.</summary>
public static class QueueServing
{
    /// <summary>
    /// One rule's whole pass, as its <see cref="IDecisionRule.Evaluate"/>: its own entries in queue order between its begin and
    /// its end.
    /// </summary>
    public static void EvaluateAlone(IQueueServingRule rule, AiRuleScope scope)
    {
        rule.BeginPass(scope);
        foreach (QueuedRequest entry in scope.GroundQueue.Entries)
        {
            if (rule.Serves(entry.Kind))
            {
                rule.Serve(scope, entry);
            }
        }

        rule.EndPass(scope);
    }
}

using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Rules;

/// <summary>The taxiway stretches the tower owns, as its conductor answers for them.</summary>
/// <param name="Ledger">The requests; the answers are written into it.</param>
/// <param name="Checks">The traffic, as the requests ask about it.</param>
/// <param name="Say">Told each line the position says about them, in order.</param>
internal sealed record LocalStretches(StretchLedger Ledger, IStretchChecks Checks, Action<StretchSaid> Say);

/// <summary>What the tower's conductor reads in one tick.</summary>
/// <param name="PositionId">The tower position.</param>
/// <param name="FieldIds">The fields it answers for, in the order it takes them.</param>
/// <param name="NowSeconds">The time.</param>
/// <param name="Ledger">The crossing requests; the answers are written into it.</param>
/// <param name="Checks">The traffic, as the crossings ask about it.</param>
/// <param name="Stretches">The stretches it owns; null when the host lends none, and then that rule is not run.</param>
/// <param name="Picture">The traffic the other rules read; asked for once, after the crossings are answered.</param>
/// <param name="RuleStarting">Told the name of each rule before the rule, and what it reads, is run.</param>
internal sealed record LocalTick(
    string PositionId,
    IReadOnlyList<string> FieldIds,
    double NowSeconds,
    CrossingLedger Ledger,
    ICrossingChecks Checks,
    LocalStretches? Stretches,
    Func<TrafficPicture> Picture,
    Action<string> RuleStarting
);

/// <summary>The tower's rules in the order they run: the crossings and the stretches asked of it, then the departures it hands over.</summary>
internal sealed class LocalConductor
{
    private readonly HandToDeparture _handToDeparture = new();

    /// <summary>Runs the rules for one tick. The instructions are left on the desk.</summary>
    /// <param name="tick">What the rules read.</param>
    /// <param name="desk">The position's desk.</param>
    /// <returns>What the position says to other controllers about crossings, in order.</returns>
    public IReadOnlyList<CoordinationSaid> Evaluate(LocalTick tick, Desk desk)
    {
        tick.RuleStarting(ApproveCrossing.RuleName);
        IReadOnlyList<CoordinationSaid> said = ApproveCrossing.Evaluate(tick.PositionId, tick.FieldIds, tick.NowSeconds, tick.Ledger, tick.Checks);

        AnswerStretches(tick);

        tick.RuleStarting(_handToDeparture.Name);
        _handToDeparture.Evaluate(tick.Picture(), tick.PositionId, desk);
        return said;
    }

    private static void AnswerStretches(LocalTick tick)
    {
        if (tick.Stretches is not { } stretches)
        {
            return;
        }

        tick.RuleStarting(ApproveStretch.RuleName);
        foreach (StretchSaid line in ApproveStretch.Evaluate(tick.PositionId, tick.FieldIds, tick.NowSeconds, stretches.Ledger, stretches.Checks))
        {
            stretches.Say(line);
        }
    }
}

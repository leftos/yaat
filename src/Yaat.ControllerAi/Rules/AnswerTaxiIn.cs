using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Ground rule: an arrival that asks to taxi in is sent to the stand it asked for, or to another when that one is taken. When no other
/// fits, a person has to find one, and it hears nothing but the plain standby it may be owed.
/// </summary>
internal sealed class AnswerTaxiIn() : TaxiRequestRule(RuleName, AircraftIntent.TaxiInIssued)
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "answer-taxi-in";

    protected override TaxiPlan PlanFor(ITaxiAnswerHost host, string aircraftId)
    {
        ArrivalStand found = host.ArrivalStandOf(aircraftId);
        return new TaxiPlan((found.Stand is { } stand) ? new TaxiGoal(null, stand) : null, found.Why);
    }
}

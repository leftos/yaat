using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Ground rule: a departure that asks to taxi is sent to the runway in use (7110.65 §3-7-2). While its field has none, it hears
/// nothing but the plain standby it may be owed.
/// </summary>
internal sealed class AnswerTaxiOut() : TaxiRequestRule(RuleName, AircraftIntent.TaxiIssued)
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "answer-taxi-out";

    protected override TaxiPlan PlanFor(ITaxiAnswerHost host, string aircraftId) =>
        (host.DepartureRunwayOf(aircraftId) is { } runway)
            ? new TaxiPlan(new TaxiGoal(runway.RunwayEnd, null), $"ready to taxi answered with runway {runway.RunwayEnd} ({runway.Why})")
            : new TaxiPlan(null, "no runway in use resolved");
}

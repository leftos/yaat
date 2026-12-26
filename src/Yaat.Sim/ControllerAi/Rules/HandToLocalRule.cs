using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 5: a departure taxiing up to its runway, with every crossing behind it, is transferred to the tower
/// (<c>CT OAK_TWR</c>) shortly before the hold-short bar (7110.65 §2-1-17.a), so the pilot's "holding short, ready"
/// call goes to Local. Only while someone — an AI position or a human — holds Local at the airport: a combined cab
/// transfers nothing. The transfer is served from the position's request queue (<see cref="QueuedRequestKind.Transfer"/>).
/// </summary>
public sealed class HandToLocalRule : IQueueServingRule
{
    /// <summary>Along-route distance to the departure-runway bar at which the transfer is made (about forty seconds of taxi).</summary>
    public const double HandoffDistanceFt = 1200;

    /// <summary>
    /// How far before <see cref="HandoffDistanceFt"/> the think time starts (about 8 s of taxi at 30 kt, the longest think
    /// time), so the transfer is ready when it comes due.
    /// </summary>
    public const double TransferNoticeLeadFt = 400;

    private readonly Dictionary<string, string?> _localByAirport = new(StringComparer.OrdinalIgnoreCase);

    private const string RuleName = "hand-to-local";

    public string Name => RuleName;

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Transfer;

    /// <summary>
    /// For every aircraft in the jurisdiction: starts its think time when it is within
    /// <see cref="TransferNoticeLeadFt"/> of coming due, and forgets it otherwise. A transfer already due, with no think
    /// time running for it, of an aircraft an earlier pass has seen is ready at once.
    /// </summary>
    public void BeginPass(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            AiAircraftMemo memo = scope.MemoFor(aircraft);
            bool seenBefore = memo.SeenByHandToLocal;
            memo.SeenByHandToLocal = true;
            if (TransferDistanceFt(scope, aircraft, HandoffDistanceFt + TransferNoticeLeadFt) is { } distanceFt)
            {
                memo.Observe(RuleName, ObservedAt(scope.Now, aircraft.Callsign, seenBefore && (distanceFt <= HandoffDistanceFt)));
            }
            else
            {
                memo.ForgetObservation(Name);
            }
        }
    }

    /// <summary>
    /// When the think time counts from: backdated by the think time for a transfer already due to an aircraft an earlier pass saw,
    /// so it is ready at once; otherwise now.
    /// </summary>
    private static double ObservedAt(double now, string callsign, bool dueAndKnown) =>
        dueAndKnown ? now - AiPacing.ThinkTimeSeconds(callsign, RuleName) : now;

    /// <summary>
    /// The along-route distance to the departure-runway bar of an aircraft owed a transfer to Local once it is that close: not
    /// yet transferred, within <paramref name="withinFt"/> of its destination bar with no crossing ahead, while someone holds
    /// Local at its airport; else null.
    /// </summary>
    internal static double? TransferDistanceFt(AiRuleScope scope, AircraftState aircraft, double withinFt)
    {
        AirportGroundLayout? layout = scope.Tick.LayoutFor(aircraft);
        if (
            (scope.MemoFor(aircraft).Intent == GroundIntent.HandedToLocal)
            || (TaxiRouteProgress.DistanceToDestinationBarFt(aircraft, layout) is not { } distanceFt)
        )
        {
            return null;
        }

        if ((distanceFt > withinFt) || (TaxiRouteProgress.NextUnclearedCrossing(aircraft, layout) is not null))
        {
            return null;
        }

        string? airport = PilotContactRoster.SurfaceAirportOf(aircraft);
        return ((!string.IsNullOrWhiteSpace(airport)) && CabStaffing.LocalIsStaffed(scope, airport)) ? distanceFt : null;
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        AircraftState aircraft = entry.Aircraft;
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (!memo.CanAct(scope.Now) || (LocalCallsign(scope, PilotContactRoster.SurfaceAirportOf(aircraft)) is not { } local))
        {
            return;
        }

        var intent = new AiIntent(Name, $"{entry.BarDistanceFt:F0} ft from the departure-runway bar, no crossing ahead: transferred to {local}");
        if (scope.TryIssue(aircraft, memo, $"CT {local}", intent))
        {
            memo.Intent = GroundIntent.HandedToLocal;
        }
    }

    public void EndPass(AiRuleScope scope) { }

    /// <summary>The Local position to transfer to, or null while nobody holds one — a combined cab transfers nothing (§2-1-17.a).</summary>
    private string? LocalCallsign(AiRuleScope scope, string? airport)
    {
        if (string.IsNullOrWhiteSpace(airport) || !CabStaffing.LocalIsStaffed(scope, airport))
        {
            return null;
        }

        if (_localByAirport.TryGetValue(airport, out string? cached))
        {
            return cached;
        }

        string? callsign = CabStaffing.LocalCatalog(scope, airport) is [var local, ..] ? local.Callsign : null;
        _localByAirport[airport] = callsign;
        return callsign;
    }

    /// <summary>Forgets the per-airport Local lookup (after a scenario reload the ARTCC config may differ).</summary>
    public void Reset() => _localByAirport.Clear();
}

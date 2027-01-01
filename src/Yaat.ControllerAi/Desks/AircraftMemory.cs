using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Desks;

/// <summary>A taxi the controller issued, kept until the aircraft has been assigned a route since.</summary>
/// <param name="Route">The route issued, none of it driven; each leg with its shape.</param>
/// <param name="RouteNumberBefore">The number of the route the aircraft was assigned when it was issued; 0 when it had none.</param>
/// <param name="IssuedAtSeconds">When it was issued, on the host's clock.</param>
/// <param name="WaitsFor">The id of the aircraft it says has to pass first; null for a plain taxi.</param>
internal sealed record RememberedTaxi(FieldRoute Route, int RouteNumberBefore, double IssuedAtSeconds, string? WaitsFor)
{
    /// <summary>Whether the aircraft has been assigned a route since, this taxi's or a newer one's.</summary>
    /// <param name="routeNumber">The number of the route it is assigned now (<see cref="AircraftPicture.RouteNumber"/>).</param>
    /// <returns>False while it has no route, or still the one from before.</returns>
    public bool IsInstalled(int routeNumber) => (routeNumber != 0) && (routeNumber != RouteNumberBefore);
}

/// <summary>A taxi request judged to wait, and what it was judged for: another first ask or goal is another request.</summary>
/// <param name="FirstAskedAtSeconds">When the request was first made, on the host's clock.</param>
/// <param name="Goal">Where the aircraft was to taxi.</param>
/// <param name="JudgedAtSeconds">When its routes were compared with the traffic.</param>
/// <param name="Standby">The standby decided.</param>
internal sealed record RememberedStandby(double FirstAskedAtSeconds, TaxiGoal Goal, double JudgedAtSeconds, TaxiChoice.Standby Standby);

/// <summary>
/// What one controller remembers of one aircraft: which rule is thinking about it, the instruction in flight, the refusals, the
/// rule whose instruction stands, the rules that have seen it, what was last done for it, the crossing that was about, the hold
/// short of a borrowed stretch it was released at, the taxi issued that it does not drive yet, the taxi request that waits and the one
/// whose wait never ends.
/// </summary>
internal sealed class AircraftMemory
{
    /// <summary>How many times an instruction is tried again after its first refusal; then the controller gives up.</summary>
    public const int MaxRetries = 2;

    /// <summary>How long each refusal so far puts off the next attempt.</summary>
    public const double RetryBackoffSeconds = 10;

    private readonly HashSet<long> _awaited = [];
    private readonly HashSet<long> _standbys = [];
    private readonly HashSet<string> _seenBy = new(StringComparer.Ordinal);
    private (string Rule, long Number)? _standing;
    private AircraftIntent _intent;
    private long? _lastIssued;

    /// <summary>The rule that is thinking about the aircraft; null when none is.</summary>
    public string? ThinkingRule { get; private set; }

    /// <summary>Since when <see cref="ThinkingRule"/>, or the last rule that did, has been thinking.</summary>
    public double ThinkingSinceSeconds { get; private set; }

    /// <summary>The number of the instruction nothing has been reported on yet; null when there is none.</summary>
    public long? InFlight { get; private set; }

    /// <summary>The last instruction was accepted or in flight and came to nothing, refused by nobody.</summary>
    public bool IsLastDropped { get; private set; }

    /// <summary>When the last instruction was given; kept once it is settled.</summary>
    public double IssuedAtSeconds { get; private set; }

    /// <summary>When the last instruction counts as refused for want of a report; kept once it is settled.</summary>
    public double DeadlineSeconds { get; private set; }

    /// <summary>Refusals since the last instruction, other than a standby, that was carried out.</summary>
    public int Refusals { get; private set; }

    /// <summary>When a refused aircraft may be told something again; null before any refusal.</summary>
    public double? NextAttemptAtSeconds { get; private set; }

    /// <summary>The retries are spent: the controller tells the aircraft nothing more.</summary>
    public bool GaveUp { get; private set; }

    /// <summary>
    /// What was last done for the aircraft. A transfer to the tower counts for as long as it stands. Once the last
    /// instruction is refused, at once or after it was accepted, it is nothing, whatever that instruction was, and a transfer that
    /// stood may be made again.
    /// </summary>
    public AircraftIntent Intent => IsStanding(HandToLocal.RuleName) ? AircraftIntent.HandedToLocal : _intent;

    /// <summary>The bar of the crossing last cleared or asked for; null before one, and once none is.</summary>
    public int? CrossingBarNode { get; set; }

    /// <summary>When a crossing was last asked for; kept once it is settled.</summary>
    public double CrossingAskedAtSeconds { get; set; }

    /// <summary>The hold short of a borrowed stretch the aircraft was last released at; null before one, and once it waits at none.</summary>
    public int? ReleasedHoldNode { get; set; }

    /// <summary>The taxi last issued that the aircraft has not been assigned yet; null when there is none.</summary>
    public RememberedTaxi? IssuedTaxi { get; set; }

    /// <summary>The last judgement that left its taxi request waiting (<see cref="TaxiChoice.ForRequest"/>); null when none stands.</summary>
    public RememberedStandby? HeldTaxi { get; set; }

    /// <summary>
    /// When the taxi request was first made whose wait nothing the controller does ends (<see cref="TaxiChoice.Standby.NeverEnds"/>), on
    /// the host's clock; null when there is none.
    /// </summary>
    public double? EndlessWaitAskedAtSeconds { get; set; }

    /// <summary>
    /// <see cref="IssuedTaxi"/> as the route check asks for it: in flight while nothing has been reported on the instruction given at
    /// that very time.
    /// </summary>
    public IssuedRoute? IssuedRoute =>
        (IssuedTaxi is { } issued)
            ? new IssuedRoute(
                issued.Route,
                issued.IssuedAtSeconds,
                (InFlight is not null) && (IssuedAtSeconds == issued.IssuedAtSeconds),
                issued.WaitsFor
            )
            : null;

    /// <summary>Notes what was just done for the aircraft. A transfer to the tower that stood may then be made again.</summary>
    /// <param name="intent">What was done.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// It is <see cref="AircraftIntent.HandedToLocal"/>, which the desk notes when it gives that instruction.
    /// </exception>
    public void SetIntent(AircraftIntent intent)
    {
        if (intent == AircraftIntent.HandedToLocal)
        {
            throw new ArgumentOutOfRangeException(nameof(intent), intent, "The desk marks a transfer to the tower when it gives the instruction");
        }

        ClearStanding(HandToLocal.RuleName);
        _intent = intent;
    }

    /// <summary>Whether the aircraft may be told something now.</summary>
    /// <param name="nowSeconds">The time.</param>
    /// <returns>True with nothing in flight, no refusal backing off and the controller not given up.</returns>
    public bool CanAct(double nowSeconds) => (InFlight is null) && !GaveUp && ((NextAttemptAtSeconds is not { } next) || (nowSeconds >= next));

    /// <summary>Notes that a pass of the rule has seen the aircraft.</summary>
    /// <param name="rule">The rule's name.</param>
    /// <returns>True when an earlier pass had seen it already.</returns>
    public bool MarkSeen(string rule) => !_seenBy.Add(rule);

    /// <summary>Starts the think time for the rule, unless it is running for it already.</summary>
    /// <param name="rule">The rule's name.</param>
    /// <param name="sinceSeconds">When it starts.</param>
    public void StartThinking(string rule, double sinceSeconds)
    {
        if (!string.Equals(ThinkingRule, rule, StringComparison.Ordinal))
        {
            ThinkingRule = rule;
            ThinkingSinceSeconds = sinceSeconds;
        }
    }

    /// <summary>Ends the think time if it is the rule's.</summary>
    /// <param name="rule">The rule's name.</param>
    public void StopThinking(string rule)
    {
        if (string.Equals(ThinkingRule, rule, StringComparison.Ordinal))
        {
            ThinkingRule = null;
        }
    }

    /// <summary>Notes an instruction as in flight; one still in flight is superseded.</summary>
    /// <param name="number">Its number.</param>
    /// <param name="nowSeconds">The time.</param>
    /// <param name="effectWindowSeconds">How long it may go without a report.</param>
    /// <param name="isStandby">Whether it is a standby, which carried out does not end a run of refusals.</param>
    public void MarkIssued(long number, double nowSeconds, double effectWindowSeconds, bool isStandby)
    {
        InFlight = number;
        _lastIssued = number;
        IsLastDropped = false;
        if (isStandby)
        {
            _standbys.Add(number);
        }

        IssuedAtSeconds = nowSeconds;
        DeadlineSeconds = nowSeconds + effectWindowSeconds;
    }

    /// <summary>Notes that the rule's instruction stands, so the rule does not act again.</summary>
    /// <param name="rule">The rule's name.</param>
    /// <param name="number">The instruction's number.</param>
    public void MarkStanding(string rule, long number) => _standing = (rule, number);

    /// <summary>Whether an instruction of the rule stands.</summary>
    /// <param name="rule">The rule's name.</param>
    /// <returns>True until it is refused, dropped or cleared.</returns>
    public bool IsStanding(string rule) => (_standing is { } standing) && string.Equals(standing.Rule, rule, StringComparison.Ordinal);

    /// <summary>Lets the rule act again after an instruction of its that stood.</summary>
    /// <param name="rule">The rule's name.</param>
    public void ClearStanding(string rule)
    {
        if (IsStanding(rule))
        {
            _standing = null;
        }
    }

    /// <summary>Takes in a report on an instruction that is in flight, or accepted and awaited; any other number changes nothing.</summary>
    /// <param name="report">The report.</param>
    /// <param name="nowSeconds">The time.</param>
    /// <returns>True when the number was in flight or awaited.</returns>
    public bool Settle(InstructionReport report, double nowSeconds)
    {
        bool wasInFlight = InFlight == report.Number;
        if (!_awaited.Remove(report.Number) && !wasInFlight)
        {
            return false;
        }

        if (wasInFlight)
        {
            InFlight = null;
        }

        switch (report.Kind)
        {
            case ReportKind.Accepted:
                _awaited.Add(report.Number);
                break;
            case ReportKind.Carried:
                // A standby says only that the request waits: it is no sign that what was refused would be followed now.
                if (!_standbys.Contains(report.Number))
                {
                    Refusals = 0;
                }

                break;
            case ReportKind.Refused:
                StopStanding(report.Number);
                // An instruction the pilot had accepted is no longer in flight, and what was last done is still its doing.
                if (report.Number == _lastIssued)
                {
                    SetIntent(AircraftIntent.None);
                }

                CountRefusal(nowSeconds);
                break;
            case ReportKind.Dropped:
                IsLastDropped |= report.Number == _lastIssued;
                StopStanding(report.Number);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(report), report.Kind, "Not a kind of report");
        }

        return true;
    }

    private void StopStanding(long number)
    {
        if (_standing?.Number == number)
        {
            _standing = null;
        }
    }

    private void CountRefusal(double nowSeconds)
    {
        Refusals++;
        NextAttemptAtSeconds = nowSeconds + (RetryBackoffSeconds * Refusals);
        GaveUp |= Refusals > MaxRetries;
    }
}

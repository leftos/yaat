using Yaat.ControllerAi;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi;

/// <summary>What a tower-cab brain (Ground or Local) last did for an aircraft, and what it is waiting on.</summary>
public enum GroundIntent
{
    None,
    PushIssued,
    TaxiIssued,
    CrossingRequested,
    CrossingIssued,
    HandedToLocal,
    TaxiInIssued,
}

/// <summary>
/// A taxi clearance the Ground brain issued: the route its text resolves to and where it goes. Read only until the aircraft
/// drives a route of its own (<see cref="AircraftMemory.IssuedRoute"/>).
/// </summary>
/// <param name="Route">The route the issued text resolves to from where the aircraft stood.</param>
/// <param name="Destination">Where the clearance goes.</param>
/// <param name="IssuedAtSeconds">When it was issued, scenario seconds.</param>
/// <param name="AssignedBefore">The route the aircraft had assigned when it was issued: any other one since is a newer taxi's.</param>
/// <param name="WaitsFor">The callsign of the aircraft the clearance says has to pass first; null for a plain one.</param>
public sealed record IssuedTaxi(TaxiRoute Route, TaxiDestination Destination, double IssuedAtSeconds, TaxiRoute? AssignedBefore, string? WaitsFor);

/// <summary>A hold short of a borrowed taxiway stretch that is Ground's to release, whether or not the stretch is borrowed still.</summary>
/// <param name="Node">The node of the hold.</param>
/// <param name="On">The taxi route it is on; null until the taxi that gave it is the aircraft's route.</param>
internal sealed record StretchHold(int Node, TaxiRoute? On);

/// <summary>
/// What a brain remembers about one aircraft between ticks. The core's <see cref="AircraftMemory"/> holds the think time, the
/// instruction in flight, the bounded-retry ledger, the mark of an instruction that stands, the last intent, the crossing asked
/// for, the issued taxi as data, the held taxi and the wait that never ends; this class adds what only the rules outside the core
/// read: the watchdog's movement anchor, the issued taxi's own route, the words of the held taxi, and the text of the last command.
/// Never snapshotted; every field is re-derivable from world state or safe to reset — a reset costs timing (a think time restarts, a
/// transfer may be repeated), never correctness.
/// </summary>
public sealed class AiAircraftMemo
{
    /// <summary>The bounded-retry budget: an attempt plus this many retries, then the brain leaves the aircraft alone.</summary>
    public const int MaxRetries = AircraftMemory.MaxRetries;

    /// <summary>Backoff per accumulated rejection before the next attempt.</summary>
    public const double RetryBackoffSeconds = AircraftMemory.RetryBackoffSeconds;

    private AiCommandRequest? _lastRequest;
    private IssuedTaxi? _issuedTaxi;

    /// <summary>The number of the command <see cref="_issuedTaxi"/> was issued with; null when none is held or no command was noted.</summary>
    private long? _issuedTaxiNumber;

    /// <summary>What the crew hears of the core's held taxi, with the very standby the words were made for.</summary>
    private (RememberedStandby Standby, SaidReason Said)? _heldWords;

    /// <summary>The core's memory of the aircraft.</summary>
    internal AircraftMemory Memory { get; } = new();

    /// <summary>
    /// The hold short of a borrowed stretch Ground last gave the aircraft or asked about; null when it did neither, and once the hold is
    /// cleared or the aircraft has another route.
    /// </summary>
    internal StretchHold? StretchHold { get; set; }

    /// <summary>
    /// The node of the hold the aircraft was reported to stand at although Ground does not know it as its own
    /// (<see cref="ForgottenHolds"/>); null when it was not, and once it has moved on.
    /// </summary>
    internal int? ReportedHoldNode { get; set; }

    /// <summary>When the aircraft was last seen at a hold short held or stalled, so not free to be released; null when it never was.</summary>
    internal double? HeldAtBarAtSeconds { get; set; }

    /// <summary>
    /// Notes the route <see cref="StretchHold"/> is on once the taxi that gave it is installed, and forgets the hold when it is cleared,
    /// passed or on a route the aircraft no longer has.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    internal void KeepStretchHold(AircraftState aircraft)
    {
        if ((StretchHold is not { } hold) || ((hold.On is null) && (IssuedTaxi is not null)))
        {
            return;
        }

        TaxiRoute? driven = aircraft.Ground.AssignedTaxiRoute;
        bool stands =
            (driven is not null)
            && ((hold.On is null) || ReferenceEquals(hold.On, driven))
            && (AiCoordinationBus.UnclearedTaxiwayHold(aircraft, hold.Node) is not null);
        StretchHold = stands ? hold with { On = driven } : null;
    }

    /// <summary>The ground layout the aircraft is on, whose frame <see cref="IssuedTaxi"/>'s route is told to the core in.</summary>
    internal AirportGroundLayout? GroundLayout { get; set; }

    /// <summary>Where the aircraft last made net progress, and when — the stuck-aircraft watchdog's anchor.</summary>
    public LatLon? MovementAnchor { get; set; }

    public double MovementAnchorAtSeconds { get; set; }

    /// <summary>The ground-conflict detector held the aircraft at some point during the current stall (a queue, not a stuck aircraft).</summary>
    public bool YieldedDuringStall { get; set; }

    /// <summary>
    /// What was last done for the aircraft, as the core remembers it. <see cref="GroundIntent.HandedToLocal"/> is read while the transfer
    /// stands (<see cref="HandToLocal"/>) and cannot be set; setting any other lets the transfer be made again.
    /// </summary>
    public GroundIntent Intent
    {
        get => IntentOf(Memory.Intent);
        set => Memory.SetIntent(CoreIntentOf(value));
    }

    /// <summary>The command issued for this aircraft whose outcome the host has not reported yet.</summary>
    public AiCommandRequest? InFlight => (Memory.InFlight == _lastRequest?.Number) ? _lastRequest : null;

    public double IssuedAtSeconds => Memory.IssuedAtSeconds;

    /// <summary>Past this time an in-flight command whose effect never showed up counts as rejected.</summary>
    public double EffectDeadlineSeconds => Memory.DeadlineSeconds;

    public int Rejections => Memory.Refusals;

    /// <summary>
    /// The retry budget is spent: the brain stops instructing this aircraft. Its pilot's open requests are still stood by
    /// (<see cref="GivenUpRule"/>), and the watchdogs still watch it.
    /// </summary>
    public bool GaveUp => Memory.GaveUp;

    /// <summary>The last command refused and why, <c>{command}: {reason}</c>; null before any refusal.</summary>
    public string? LastRefusal { get; set; }

    public double NextAttemptAtSeconds => Memory.NextAttemptAtSeconds ?? double.NegativeInfinity;

    /// <summary>The rule whose guard currently applies to the aircraft, and since when.</summary>
    public string? ObservedRule => Memory.ThinkingRule;

    public double ObservedAtSeconds => Memory.ThinkingSinceSeconds;

    /// <summary>
    /// The taxi clearance the brain issued the aircraft that it does not drive yet; null before one, after one the host rejected,
    /// and once the aircraft has a newer route (<see cref="ForgetInstalledTaxi"/>). Setting it is the one way the core's copy
    /// (<see cref="AircraftMemory.IssuedTaxi"/>) changes. It is set once its command has been noted, and goes with that one's number.
    /// </summary>
    /// <exception cref="InvalidOperationException">A taxi is set and <see cref="GroundLayout"/> is not.</exception>
    public IssuedTaxi? IssuedTaxi
    {
        get => _issuedTaxi;
        set
        {
            Memory.IssuedTaxi = (value is null) ? null : RememberedOf(value);
            _issuedTaxi = value;
            _issuedTaxiNumber = (value is null) ? null : _lastRequest?.Number;
        }
    }

    /// <summary>
    /// The first ask of the taxi request whose wait never ends by itself (<see cref="TaxiDecision.Hold"/>): held in a circle of waits
    /// nothing breaks, or with no route that can be put into words; null when none is.
    /// </summary>
    public double? EndlessWaitAskedAtSeconds => Memory.EndlessWaitAskedAtSeconds;

    /// <summary>Forgets the issued taxi once <paramref name="aircraft"/> has been assigned its route or another's.</summary>
    public void ForgetInstalledTaxi(AircraftState aircraft)
    {
        if ((Memory.IssuedTaxi is { } issued) && issued.IsInstalled(RouteRows.NumberOf(aircraft)))
        {
            IssuedTaxi = null;
        }
    }

    /// <summary>
    /// The last judgement that left the aircraft's taxi request waiting, as the core remembers it (<see cref="AircraftMemory.HeldTaxi"/>),
    /// with the words it was given then (<see cref="KeepHeldWords"/>); null when none stands. It is not made again before
    /// <see cref="TaxiChoice.HeldRecheckSeconds"/> are over.
    /// </summary>
    /// <exception cref="InvalidOperationException">The core holds a standby that was given no words.</exception>
    internal HeldTaxi? HeldTaxi
    {
        get
        {
            if (Memory.HeldTaxi is not { } held)
            {
                return null;
            }

            if ((_heldWords is not { } words) || !ReferenceEquals(words.Standby, held))
            {
                throw new InvalidOperationException("The held taxi has no words; give them with KeepHeldWords when the core judges it");
            }

            var to = new TaxiDestination(held.Goal.RunwayEnd, held.Goal.Stand);
            return new HeldTaxi(held.FirstAskedAtSeconds, to, held.JudgedAtSeconds, TaxiDecision.Hold.Of(held.Standby, words.Said));
        }
    }

    /// <summary>
    /// Keeps the words of the standby the core has just remembered, or drops them when it has forgotten its last one. Words are made when
    /// a standby is judged and never again for it, so the crew hears of the traffic as it was then.
    /// </summary>
    /// <param name="said">The words; null exactly when the core holds no standby.</param>
    internal void KeepHeldWords(SaidReason? said) =>
        _heldWords = (Memory.HeldTaxi, said) switch
        {
            (null, null) => null,
            ({ } held, { } words) => (held, words),
            _ => throw new ArgumentException("Words go with a held taxi, and a held taxi with words", nameof(said)),
        };

    public bool CanAct(double now) => Memory.CanAct(now);

    /// <summary>Starts the think-time clock for <paramref name="rule"/> unless it is already running for it.</summary>
    public void Observe(string rule, double now) => Memory.StartThinking(rule, now);

    /// <summary>Stops the think-time clock when the rule's guard no longer applies.</summary>
    public void ForgetObservation(string rule) => Memory.StopThinking(rule);

    /// <summary>Marks a command as in flight, as the desk does when a rule issues one.</summary>
    public void MarkIssued(AiCommandRequest request, double now, double effectWindowSeconds)
    {
        Memory.MarkIssued(request.Number, now, effectWindowSeconds, false);
        RememberRequest(request);
    }

    /// <summary>
    /// Settles the in-flight command on the host's verdict, as its report does through the desk: a success clears the ledger, a
    /// rejection backs off and eventually gives up. With nothing in flight it changes nothing.
    /// </summary>
    public void Complete(bool success, double now)
    {
        if (Memory.InFlight is not { } number)
        {
            return;
        }

        Memory.Settle(new InstructionReport(number, success ? ReportKind.Carried : ReportKind.Refused, null), now);
        if (!success)
        {
            ForgetRefused(number);
        }
    }

    /// <summary>Keeps the text of the command the desk has just numbered.</summary>
    internal void RememberRequest(AiCommandRequest request) => _lastRequest = request;

    /// <summary>
    /// Forgets the taxi the refused command was to bring about; the core has settled the intent. The taxi of another command stays: a
    /// refusal at the end of a delay may come after a newer taxi, or after a standby that followed the taxi.
    /// </summary>
    /// <param name="number">The number of the refused command.</param>
    /// <returns>The last command issued for the aircraft; null when there was none.</returns>
    internal AiCommandRequest? ForgetRefused(long number)
    {
        if (_issuedTaxiNumber == number)
        {
            IssuedTaxi = null;
        }

        return _lastRequest;
    }

    private RememberedTaxi RememberedOf(IssuedTaxi issued)
    {
        AirportGroundLayout layout =
            GroundLayout ?? throw new InvalidOperationException("An issued taxi needs its ground layout; take the memo from AiRuleScope.MemoFor");
        return new RememberedTaxi(
            RouteRows.NotDriven(issued.Route, layout),
            RouteRows.NumberOf(issued.AssignedBefore),
            issued.IssuedAtSeconds,
            issued.WaitsFor
        );
    }

    private static GroundIntent IntentOf(AircraftIntent intent) =>
        intent switch
        {
            AircraftIntent.None => GroundIntent.None,
            AircraftIntent.PushIssued => GroundIntent.PushIssued,
            AircraftIntent.TaxiIssued => GroundIntent.TaxiIssued,
            AircraftIntent.CrossingRequested => GroundIntent.CrossingRequested,
            AircraftIntent.CrossingIssued => GroundIntent.CrossingIssued,
            AircraftIntent.HandedToLocal => GroundIntent.HandedToLocal,
            AircraftIntent.TaxiInIssued => GroundIntent.TaxiInIssued,
            _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, "Not a defined AircraftIntent value"),
        };

    private static AircraftIntent CoreIntentOf(GroundIntent intent) =>
        intent switch
        {
            GroundIntent.None => AircraftIntent.None,
            GroundIntent.PushIssued => AircraftIntent.PushIssued,
            GroundIntent.TaxiIssued => AircraftIntent.TaxiIssued,
            GroundIntent.CrossingRequested => AircraftIntent.CrossingRequested,
            GroundIntent.CrossingIssued => AircraftIntent.CrossingIssued,
            GroundIntent.HandedToLocal => AircraftIntent.HandedToLocal,
            GroundIntent.TaxiInIssued => AircraftIntent.TaxiInIssued,
            _ => throw new ArgumentOutOfRangeException(nameof(intent), intent, "Not a defined GroundIntent value"),
        };
}

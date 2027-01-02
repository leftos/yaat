using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi;

/// <summary>What a queued entry asks the position to do, and so which rule serves it.</summary>
public enum QueuedRequestKind
{
    Pushback,
    TaxiOut,
    TaxiIn,
    Crossing,
    Transfer,

    /// <summary>A hold short of a borrowed taxiway stretch.</summary>
    Stretch,

    /// <summary>A pilot who gives way to traffic that has stopped asks for instructions.</summary>
    StoppedGiveWay,
}

/// <summary>
/// One aircraft's claim on the queue before it is ranked: what it asks for, when the pilot's call was heard (null for a claim
/// with no pilot request, such as a runway crossing or a transfer to Local), and the distance to the bar for a crossing or a
/// transfer or to the hold for a borrowed stretch (zero otherwise).
/// </summary>
public readonly record struct QueueCandidate(QueuedRequestKind Kind, double? HeardAtSeconds, double BarDistanceFt);

/// <summary>
/// One ranked entry: the aircraft, what it asks for, the urgency tier it ranks at after the age promotion (1 is the most
/// urgent), when the pilot's call was heard (null for a crossing, a borrowed stretch or a transfer), and the distance to the bar or the
/// hold for those.
/// </summary>
public sealed record QueuedRequest(AircraftState Aircraft, QueuedRequestKind Kind, int EffectiveTier, double? HeardAtSeconds, double BarDistanceFt);

/// <summary>
/// The position's pending requests in the order it serves them, derived afresh each tick from the jurisdiction (never
/// stored, so a snapshot restore or a brain reset keeps it). Ranked by effective tier, then — within a tier — claims with no
/// request time (crossings, stretches and transfers) before pilot requests, the former by distance, requests by when their call was heard;
/// the callsign's ordinal order breaks any tie. An entry whose call was heard more than
/// <see cref="AgePromotionSeconds"/> ago ranks one tier higher, once. The role filter (which claims an aircraft makes) and
/// the urgency function (which tier a claim gets) are the caller's, so another position can rank its own requests the
/// same way; <see cref="ForGround"/> gives Ground's.
/// </summary>
public sealed class GroundRequestQueue
{
    /// <summary>How long an entry waits after its call was heard before it ranks one tier higher.</summary>
    public const double AgePromotionSeconds = 300;

    /// <summary>Ground speed above which an aircraft counts as moving, knots.</summary>
    public const double MovingGroundSpeedKts = 1;

    private readonly List<QueuedRequest> _entries;

    private GroundRequestQueue(List<QueuedRequest> entries)
    {
        _entries = entries;
    }

    /// <summary>The entries in the order the position serves them.</summary>
    public IReadOnlyList<QueuedRequest> Entries => _entries;

    /// <summary>Whether the queue holds an entry of <paramref name="kind"/> for <paramref name="aircraft"/>.</summary>
    public bool Holds(AircraftState aircraft, QueuedRequestKind kind)
    {
        foreach (QueuedRequest entry in _entries)
        {
            if ((entry.Kind == kind) && ReferenceEquals(entry.Aircraft, aircraft))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Ranks every claim the <paramref name="roleFilter"/> functions make over <paramref name="jurisdiction"/>: each function
    /// gives at most one claim per aircraft, <paramref name="urgency"/> gives each claim its tier, and the age promotion is
    /// applied at <paramref name="now"/>.
    /// </summary>
    public static GroundRequestQueue Build(
        IReadOnlyList<AircraftState> jurisdiction,
        IReadOnlyList<Func<AircraftState, QueueCandidate?>> roleFilter,
        Func<AircraftState, QueueCandidate, int> urgency,
        double now
    )
    {
        var entries = new List<QueuedRequest>();
        foreach (AircraftState aircraft in jurisdiction)
        {
            foreach (Func<AircraftState, QueueCandidate?> claim in roleFilter)
            {
                if (claim(aircraft) is not { } candidate)
                {
                    continue;
                }

                int tier = urgency(aircraft, candidate);
                int effective = Promoted(tier, candidate.HeardAtSeconds, now);
                entries.Add(new QueuedRequest(aircraft, candidate.Kind, effective, candidate.HeardAtSeconds, candidate.BarDistanceFt));
            }
        }

        entries.Sort(Compare);
        return new GroundRequestQueue(entries);
    }

    /// <summary>
    /// Ground's queue for the scope: every open pilot request Ground has heard and answers, every crossing it would clear, every hold short
    /// of a borrowed stretch it would release and every transfer to Local it owes. An aircraft has a crossing or a stretch, never both: the
    /// one its route meets first.
    /// </summary>
    public static GroundRequestQueue ForGround(AiRuleScope scope) =>
        Build(
            scope.Jurisdiction,
            [
                aircraft => GroundRequestOf(scope, aircraft),
                aircraft => CrossingOf(scope, aircraft),
                aircraft => StretchOf(scope, aircraft),
                aircraft => TransferOf(scope, aircraft),
            ],
            (aircraft, candidate) => GroundTier(aircraft, candidate, scope.Tick.LayoutFor(aircraft)),
            scope.Now
        );

    /// <summary>
    /// Ground's urgency, highest first; a hold short of a borrowed stretch ranks as a crossing bar does. Tier 1: a crossing for an aircraft
    /// moving toward its bar, and a taxi request from an
    /// aircraft whose tail is still inside a runway (an exit, a hold after one, a <c>CLRWY</c> hold or a taxiway hold short).
    /// Tier 2: a crossing at the bar (stopped), and a taxi request from an aircraft holding after its runway exit or after a
    /// runway clearing (<c>CLRWY</c>). Tier 3: a transfer to Local. Tier 4: a taxi request from an aircraft holding after its
    /// push, or holding in position or short of a taxiway bar on a movement-area taxiway, and a pilot who gives way to stopped traffic.
    /// Tier 5: any other taxi request (at a stand, a spot or on the ramp). Tier 6: a pushback request.
    /// </summary>
    public static int GroundTier(AircraftState aircraft, QueueCandidate candidate, AirportGroundLayout? layout) =>
        candidate.Kind switch
        {
            QueuedRequestKind.Crossing or QueuedRequestKind.Stretch => aircraft.GroundSpeed > MovingGroundSpeedKts ? 1 : 2,
            QueuedRequestKind.TaxiOut or QueuedRequestKind.TaxiIn => TaxiTier(aircraft, layout),
            QueuedRequestKind.Transfer => 3,
            QueuedRequestKind.StoppedGiveWay => 4,
            QueuedRequestKind.Pushback => 6,
            _ => throw new InvalidOperationException($"Ground has no urgency tier for {candidate.Kind} entries"),
        };

    /// <summary>
    /// A taxi request's base tier (<see cref="GroundTier"/>), before any age promotion: 1 for a tail still inside a runway, 2 for
    /// an arrival held on its runway exit (after the exit or a runway clearing), 4 for any other aircraft stopped on the
    /// movement area, 5 for any other.
    /// </summary>
    public static int TaxiTier(AircraftState aircraft, AirportGroundLayout? layout) =>
        aircraft.Phases?.CurrentPhase switch
        {
            _ when TailInsideARunway(aircraft) => 1,
            HoldingAfterExitPhase => 2,
            HoldingInPositionPhase when AfterRunwayClearing(aircraft) => 2,
            HoldingAfterPushbackPhase => 4,
            HoldingInPositionPhase or HoldingShortPhase => StoppedOnMovementArea(aircraft, layout) ? 4 : 5,
            _ => 5,
        };

    /// <summary>
    /// The aircraft's tail is still inside a runway: a state <see cref="RunwayOccupancy.IsTailInsideRunwayState"/> names (an
    /// exit or a hold after one, or a <c>CLRWY</c> hold, that leaves the tail inside the runway's marking), or a hold short of
    /// a taxiway with its tail over the runway behind it (<see cref="HoldShortPoint.TailOverRunwayNodeId"/>).
    /// </summary>
    private static bool TailInsideARunway(AircraftState aircraft) =>
        RunwayOccupancy.IsTailInsideRunwayState(aircraft)
        || (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.TailOverRunwayNodeId: not null });

    /// <summary>
    /// An arrival stopped on its runway exit: holding after the exit (<see cref="HoldingAfterExitPhase"/>), or holding in
    /// position after a runway clearing (the <c>CLRWY</c> hold).
    /// </summary>
    public static bool HeldOnTheRunwayExit(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase)
        || ((aircraft.Phases?.CurrentPhase is HoldingInPositionPhase) && AfterRunwayClearing(aircraft));

    /// <summary>The phase flown just before the current one was a runway clearing (<see cref="ClearRunwayPhase"/>).</summary>
    private static bool AfterRunwayClearing(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentIndex: > 0 } phases) && (phases.Phases[phases.CurrentIndex - 1] is ClearRunwayPhase);

    /// <summary>
    /// The aircraft stands on the movement area: not at a parking node, and not on apron or a ramp taxilane with no
    /// movement-area taxiway under its wing (<see cref="RampLaneReposition.StartsOffMovementArea"/>). False with no layout.
    /// </summary>
    private static bool StoppedOnMovementArea(AircraftState aircraft, AirportGroundLayout? layout) =>
        (layout is not null) && !RampLaneReposition.StartsOffMovementArea(layout, aircraft.Position, atParking: false, aircraft.AircraftType);

    private static int Promoted(int tier, double? heardAtSeconds, double now) =>
        (heardAtSeconds is { } heard) && ((now - heard) > AgePromotionSeconds) ? Math.Max(1, tier - 1) : tier;

    private static int Compare(QueuedRequest a, QueuedRequest b)
    {
        int byKey = SortKey(a).CompareTo(SortKey(b));
        if (byKey != 0)
        {
            return byKey;
        }

        int byCallsign = string.CompareOrdinal(a.Aircraft.Callsign, b.Aircraft.Callsign);
        return byCallsign != 0 ? byCallsign : a.Kind.CompareTo(b.Kind);
    }

    /// <summary>
    /// The ranking before the callsign: effective tier, claims with no pilot request (crossings, transfers) before requests, when
    /// the call was heard, distance to the bar.
    /// </summary>
    private static (int Tier, int Claim, double HeardAt, double BarDistanceFt) SortKey(QueuedRequest entry) =>
        (entry.EffectiveTier, entry.HeardAtSeconds is null ? 0 : 1, entry.HeardAtSeconds ?? 0, entry.BarDistanceFt);

    /// <summary>The aircraft's open pilot request when Ground answers its kind and the rule that owns it acts on it.</summary>
    private static QueueCandidate? GroundRequestOf(AiRuleScope scope, AircraftState aircraft)
    {
        if ((aircraft.PendingPilotRequest is not { IsOpen: true } request) || !UnansweredPilotRequestRule.Answers(scope.Position.Role, request.Kind))
        {
            return null;
        }

        QueuedRequestKind? kind = RequestKindOf(scope, aircraft);
        return kind is { } owned ? new QueueCandidate(owned, request.ControllerHeardAtSeconds, 0) : null;
    }

    private static QueuedRequestKind? RequestKindOf(AiRuleScope scope, AircraftState aircraft)
    {
        if (AnswerTaxiOutRule.Applies(aircraft, scope.Now))
        {
            return QueuedRequestKind.TaxiOut;
        }

        if (AnswerTaxiInRule.Applies(aircraft, scope.Now))
        {
            return QueuedRequestKind.TaxiIn;
        }

        if (AnswerStoppedGiveWayRule.Applies(aircraft, scope.Now))
        {
            return QueuedRequestKind.StoppedGiveWay;
        }

        return (scope.Tick.LayoutFor(aircraft) is { } layout) && PushOffStandRule.Applies(aircraft, layout, scope.Now)
            ? QueuedRequestKind.Pushback
            : null;
    }

    /// <summary>The next uncleared runway crossing bar the aircraft is holding at or within the crossing rule's pre-clear distance of.</summary>
    private static QueueCandidate? CrossingOf(AiRuleScope scope, AircraftState aircraft)
    {
        PendingHoldShort? pending = TaxiRouteProgress.NextUnclearedCrossing(aircraft, scope.Tick.LayoutFor(aircraft));
        return (pending is null) || (pending.DistanceFt > RunwayCrossingRule.PreClearDistanceFt)
            ? null
            : new QueueCandidate(QueuedRequestKind.Crossing, null, pending.DistanceFt);
    }

    /// <summary>The hold short of a borrowed stretch the aircraft stands at or is within the pre-clear distance of.</summary>
    private static QueueCandidate? StretchOf(AiRuleScope scope, AircraftState aircraft) =>
        (StretchRows.AskOf(scope, aircraft) is { DistanceFt: <= RunwayCrossingRule.PreClearDistanceFt } ask)
            ? new QueueCandidate(QueuedRequestKind.Stretch, null, ask.DistanceFt)
            : null;

    /// <summary>The transfer to Local a departure is due: <see cref="HandToLocalRule.TransferDistanceFt"/>.</summary>
    private static QueueCandidate? TransferOf(AiRuleScope scope, AircraftState aircraft) =>
        HandToLocalRule.TransferDistanceFt(scope, aircraft) is { } distanceFt
            ? new QueueCandidate(QueuedRequestKind.Transfer, null, distanceFt)
            : null;
}

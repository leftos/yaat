using Yaat.ControllerAi.Coordination;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// One runway crossing one AI position has asked another for (7110.65 §3-1-3.a), and its approval once given. An aircraft has
/// one per crossing bar.
/// </summary>
public sealed record CoordinatedCrossing
{
    public required string Callsign { get; init; }

    /// <summary>The hold-short node of the crossing bar.</summary>
    public required int BarNodeId { get; init; }

    /// <summary>The airport the crossing is at.</summary>
    public required string Airport { get; init; }

    /// <summary>The runway end the request names.</summary>
    public required string RunwayEnd { get; init; }

    /// <summary>The point of crossing the request names: a taxiway.</summary>
    public required string PointName { get; init; }

    /// <summary>The position that asked.</summary>
    public required string RequestedByPositionId { get; init; }

    public required double RequestedAtSeconds { get; init; }

    /// <summary>The position whose approval stands; null while the request is open.</summary>
    public string? ApprovedByPositionId { get; init; }

    public double? ApprovedAtSeconds { get; init; }

    /// <summary>The approval has been used: the crossing clearance is issued and not yet seen on the bar.</summary>
    public bool IsUsed { get; init; }

    public bool IsApproved => ApprovedByPositionId is not null;
}

/// <summary>
/// Owns the core's ledger (<see cref="CrossingLedger"/>) of what the AI positions have asked of and approved for each other: the runway
/// crossings Ground requests and Local approves; and beside it the one of the taxiway stretches Ground borrows
/// (<see cref="StretchLedger"/>). The core's rules read and write <see cref="Ledger"/> and <see cref="Stretches"/> themselves; the host
/// drops from them what the traffic shows is over (<see cref="Prune"/>) and empties them on a reset (<see cref="Clear"/>). The members
/// that take or give a <see cref="CoordinatedCrossing"/>, and those that look one up, serve the tests: they normalise the ids of
/// the airport and the runway end, so either may be written in any usual form. It is brain memory, never recorded or snapshotted: the
/// commands an approval leads to are recorded, and a request lost to a rewind is made again.
/// </summary>
public sealed class AiCoordinationBus
{
    /// <summary>The crossings themselves, for the core's rules.</summary>
    internal CrossingLedger Ledger { get; } = new();

    /// <summary>The borrowed stretches, for the core's rules.</summary>
    internal StretchLedger Stretches { get; } = new();

    /// <inheritdoc cref="CrossingLedger.Request"/>
    public void Request(CoordinatedCrossing crossing) =>
        Ledger.Request(
            new CrossingRequest
            {
                AircraftId = crossing.Callsign,
                BarNode = crossing.BarNodeId,
                FieldId = NavigationDatabase.NormalizeAirport(crossing.Airport),
                RunwayEndId = CrossingRows.EndIdOf(crossing.RunwayEnd),
                RunwayEnd = crossing.RunwayEnd,
                At = crossing.PointName,
                RequestedBy = crossing.RequestedByPositionId,
                RequestedAtSeconds = crossing.RequestedAtSeconds,
                ApprovedBy = crossing.ApprovedByPositionId,
                ApprovedAtSeconds = crossing.ApprovedAtSeconds,
                IsUsed = crossing.IsUsed,
            }
        );

    /// <summary>Whether the crossing has been asked for and the request, approved or not, still stands.</summary>
    public bool IsRequested(string callsign, int barNodeId) => Ledger.IsRequested(callsign, barNodeId);

    /// <summary>Approves an open request.</summary>
    public void Approve(CoordinatedCrossing open, string positionId, double now) => Ledger.Approve(open.Callsign, open.BarNodeId, positionId, now);

    /// <summary>The approval that lets the aircraft cross at the bar; null when there is none or it has been used.</summary>
    public CoordinatedCrossing? ApprovalFor(string callsign, int barNodeId) =>
        Ledger.ApprovalFor(callsign, barNodeId) is { } approval ? CrossingOf(approval) : null;

    /// <summary>The requests at an airport nobody has approved, in (time, callsign) order.</summary>
    public IReadOnlyList<CoordinatedCrossing> OpenRequests(string airport) =>
        CrossingsOf(Ledger.OpenRequests(NavigationDatabase.NormalizeAirport(airport)));

    /// <summary>Every approval at an airport, used ones included, in (time, callsign) order.</summary>
    public IReadOnlyList<CoordinatedCrossing> Approvals(string airport) =>
        CrossingsOf(Ledger.Approvals(NavigationDatabase.NormalizeAirport(airport)));

    /// <summary>Withdraws every request of a position, approved or not, for an aircraft not in <paramref name="stillAsking"/>.</summary>
    public void KeepRequests(string positionId, IReadOnlySet<string> stillAsking) => Ledger.KeepRequests(positionId, stillAsking);

    /// <summary>
    /// Drops what no longer stands: a crossing or a stretch whose aircraft is gone, whose bar or hold is cleared or behind the aircraft, or
    /// whose asker is not active; and the unused approvals of a position that is not active, whose requests are open again.
    /// </summary>
    public void Prune(IReadOnlyList<AircraftState> aircraft, IReadOnlyList<AiPositionConfig> active)
    {
        if (Ledger.IsEmpty && Stretches.IsEmpty)
        {
            return;
        }

        var activeIds = active.Select(position => position.PositionId).ToHashSet(StringComparer.Ordinal);
        Ledger.Prune(crossing => IsOver(crossing, aircraft), activeIds);
        Stretches.Prune(stretch => IsOver(stretch, aircraft), activeIds);
    }

    public void Clear()
    {
        Ledger.Clear();
        Stretches.Clear();
    }

    /// <summary>
    /// The uncleared crossing bar at a node that the aircraft holds short at or still has ahead on its taxi route; null when none
    /// is.
    /// </summary>
    internal static HoldShortPoint? UnclearedBar(AircraftState aircraft, int barNodeId) =>
        Uncleared(aircraft, barNodeId, HoldShortReason.RunwayCrossing);

    /// <summary>
    /// The controller's uncleared hold short at a node that the aircraft stands at or still has ahead on its taxi route; null when none is.
    /// </summary>
    internal static HoldShortPoint? UnclearedTaxiwayHold(AircraftState aircraft, int nodeId) =>
        Uncleared(aircraft, nodeId, HoldShortReason.ExplicitHoldShort);

    private static HoldShortPoint? Uncleared(AircraftState aircraft, int nodeId, HoldShortReason reason)
    {
        bool IsIt(HoldShortPoint bar) => (bar.NodeId == nodeId) && (bar.Reason == reason) && !bar.IsCleared;
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: var held }) && IsIt(held))
        {
            return held;
        }

        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        return ((route is not null) && (route.SegmentIndexAhead(nodeId) != int.MaxValue)) ? route.HoldShortPoints.Find(IsIt) : null;
    }

    private static bool IsOver(CrossingRequest crossing, IReadOnlyList<AircraftState> aircraft) =>
        (Find(aircraft, crossing.AircraftId) is not { } crosser) || (UnclearedBar(crosser, crossing.BarNode) is null);

    private static bool IsOver(StretchRequest stretch, IReadOnlyList<AircraftState> aircraft) =>
        (Find(aircraft, stretch.AircraftId) is not { } holder) || (UnclearedTaxiwayHold(holder, stretch.HoldNode) is null);

    private static AircraftState? Find(IReadOnlyList<AircraftState> aircraft, string callsign) =>
        aircraft.FirstOrDefault(ac => string.Equals(ac.Callsign, callsign, StringComparison.Ordinal));

    private static List<CoordinatedCrossing> CrossingsOf(IReadOnlyList<CrossingRequest> requests) => [.. requests.Select(CrossingOf)];

    private static CoordinatedCrossing CrossingOf(CrossingRequest request) =>
        new()
        {
            Callsign = request.AircraftId,
            BarNodeId = request.BarNode,
            Airport = request.FieldId,
            RunwayEnd = request.RunwayEnd,
            PointName = request.At,
            RequestedByPositionId = request.RequestedBy,
            RequestedAtSeconds = request.RequestedAtSeconds,
            ApprovedByPositionId = request.ApprovedBy,
            ApprovedAtSeconds = request.ApprovedAtSeconds,
            IsUsed = request.IsUsed,
        };
}

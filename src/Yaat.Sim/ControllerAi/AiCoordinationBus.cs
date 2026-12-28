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
/// What the AI positions have asked of and approved for each other: the runway crossings Ground requests and Local approves.
/// The asking rule keeps its own retry and timeout record; this is all the approving position reads. It is brain memory, never
/// recorded or snapshotted: the commands an approval leads to are recorded, and a request lost to a rewind is made again.
/// </summary>
public sealed class AiCoordinationBus
{
    private readonly Dictionary<(string Callsign, int BarNodeId), CoordinatedCrossing> _crossings = [];

    /// <summary>
    /// Posts a request. A repeat of one that still stands keeps the first one's time and place in line; one whose approval was
    /// used starts over.
    /// </summary>
    public void Request(CoordinatedCrossing crossing)
    {
        (string Callsign, int BarNodeId) key = (crossing.Callsign, crossing.BarNodeId);
        if (!_crossings.TryGetValue(key, out CoordinatedCrossing? standing) || standing.IsUsed)
        {
            _crossings[key] = crossing;
        }
    }

    /// <summary>Whether the crossing has been asked for and the request, approved or not, still stands.</summary>
    public bool IsRequested(string callsign, int barNodeId) => _crossings.ContainsKey((callsign, barNodeId));

    /// <summary>Approves an open request.</summary>
    public void Approve(CoordinatedCrossing open, string positionId, double now) =>
        Replace(open, standing => standing with { ApprovedByPositionId = positionId, ApprovedAtSeconds = now });

    /// <summary>Takes back an approval not used yet; the request is open again.</summary>
    public void WithdrawApproval(CoordinatedCrossing approved) =>
        Replace(approved, standing => standing.IsUsed ? standing : standing with { ApprovedByPositionId = null, ApprovedAtSeconds = null });

    /// <summary>The approval that lets the aircraft cross at the bar; null when there is none or it has been used.</summary>
    public CoordinatedCrossing? ApprovalFor(string callsign, int barNodeId) =>
        _crossings.TryGetValue((callsign, barNodeId), out CoordinatedCrossing? crossing) && crossing is { IsApproved: true, IsUsed: false }
            ? crossing
            : null;

    /// <summary>
    /// Uses the approval up. It goes on claiming the runway until the clearance shows on the bar (<see cref="Prune"/>) or is refused.
    /// </summary>
    public void Use(CoordinatedCrossing approved) => Replace(approved, standing => standing with { IsUsed = true });

    /// <summary>The requests at an airport nobody has approved, in (time, callsign) order.</summary>
    public IReadOnlyList<CoordinatedCrossing> OpenRequests(string airport) => InOrder(crossing => !crossing.IsApproved && IsAt(crossing, airport));

    /// <summary>The approvals a position has given that have not been used, in (time, callsign) order.</summary>
    public IReadOnlyList<CoordinatedCrossing> UnusedApprovalsBy(string positionId) =>
        InOrder(crossing => !crossing.IsUsed && string.Equals(crossing.ApprovedByPositionId, positionId, StringComparison.Ordinal));

    /// <summary>Every approval at an airport, used ones included, in (time, callsign) order.</summary>
    public IReadOnlyList<CoordinatedCrossing> Approvals(string airport) => InOrder(crossing => crossing.IsApproved && IsAt(crossing, airport));

    /// <summary>Withdraws every request of a position, approved or not, for an aircraft not in <paramref name="stillAsking"/>.</summary>
    public void KeepRequests(string positionId, IReadOnlySet<string> stillAsking) =>
        RemoveWhere(crossing =>
            string.Equals(crossing.RequestedByPositionId, positionId, StringComparison.Ordinal) && !stillAsking.Contains(crossing.Callsign)
        );

    /// <summary>
    /// Drops what no longer stands: a crossing whose aircraft is gone, whose bar is cleared or behind the aircraft, or whose asker
    /// is not active; and the unused approvals of a position that is not active, whose requests are open again.
    /// </summary>
    public void Prune(IReadOnlyList<AircraftState> aircraft, IReadOnlyList<AiPositionConfig> active)
    {
        if (_crossings.Count == 0)
        {
            return;
        }

        var activeIds = active.Select(position => position.PositionId).ToHashSet(StringComparer.Ordinal);
        RemoveWhere(crossing =>
            !activeIds.Contains(crossing.RequestedByPositionId)
            || (aircraft.FirstOrDefault(ac => string.Equals(ac.Callsign, crossing.Callsign, StringComparison.Ordinal)) is not { } crosser)
            || (UnclearedBar(crosser, crossing.BarNodeId) is null)
        );
        foreach (CoordinatedCrossing crossing in InOrder(c => c.ApprovedByPositionId is { } approver && !activeIds.Contains(approver)))
        {
            WithdrawApproval(crossing);
        }
    }

    public void Clear() => _crossings.Clear();

    /// <summary>
    /// The uncleared crossing bar at a node that the aircraft holds short at or still has ahead on its taxi route; null when none
    /// is.
    /// </summary>
    internal static HoldShortPoint? UnclearedBar(AircraftState aircraft, int barNodeId)
    {
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: var held }) && IsUnclearedCrossing(held, barNodeId))
        {
            return held;
        }

        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        return (route is not null) && (route.SegmentIndexAhead(barNodeId) != int.MaxValue)
            ? route.HoldShortPoints.Find(bar => IsUnclearedCrossing(bar, barNodeId))
            : null;
    }

    private static bool IsUnclearedCrossing(HoldShortPoint bar, int nodeId) =>
        (bar.NodeId == nodeId) && (bar.Reason == HoldShortReason.RunwayCrossing) && !bar.IsCleared;

    private static bool IsAt(CoordinatedCrossing crossing, string airport) => NavigationDatabase.AirportIdsMatch(crossing.Airport, airport);

    private void Replace(CoordinatedCrossing crossing, Func<CoordinatedCrossing, CoordinatedCrossing> change)
    {
        (string Callsign, int BarNodeId) key = (crossing.Callsign, crossing.BarNodeId);
        if (_crossings.TryGetValue(key, out CoordinatedCrossing? standing))
        {
            _crossings[key] = change(standing);
        }
    }

    private void RemoveWhere(Func<CoordinatedCrossing, bool> gone)
    {
        foreach (CoordinatedCrossing crossing in _crossings.Values.Where(gone).ToList())
        {
            _crossings.Remove((crossing.Callsign, crossing.BarNodeId));
        }
    }

    private List<CoordinatedCrossing> InOrder(Func<CoordinatedCrossing, bool> wanted) =>
        [
            .. _crossings
                .Values.Where(wanted)
                .OrderBy(crossing => crossing.RequestedAtSeconds)
                .ThenBy(crossing => crossing.Callsign, StringComparer.Ordinal)
                .ThenBy(crossing => crossing.BarNodeId),
        ];
}

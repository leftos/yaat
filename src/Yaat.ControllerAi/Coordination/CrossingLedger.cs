namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// The runway crossings the positions of one run have asked of each other and approved. Every list is read by the time of the request,
/// then the aircraft's id, ordinal, then the bar. A request lost to a rewind is made again.
/// </summary>
public sealed class CrossingLedger
{
    private readonly Dictionary<(string AircraftId, int BarNode), CrossingRequest> _crossings = [];

    /// <summary>Nothing has been asked that still stands.</summary>
    public bool IsEmpty => _crossings.Count == 0;

    /// <summary>
    /// Posts a request. A repeat of one that still stands keeps the first one's time and place in line; one whose approval was used
    /// starts over.
    /// </summary>
    /// <param name="request">The request.</param>
    public void Request(CrossingRequest request)
    {
        (string AircraftId, int BarNode) key = (request.AircraftId, request.BarNode);
        if (!_crossings.TryGetValue(key, out CrossingRequest? standing) || standing.IsUsed)
        {
            _crossings[key] = request;
        }
    }

    /// <summary>Whether the crossing has been asked for and the request, approved or not, still stands.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    /// <returns>True while it stands.</returns>
    public bool IsRequested(string aircraftId, int barNode) => _crossings.ContainsKey((aircraftId, barNode));

    /// <summary>Approves a request that stands, which ends the time of its hold on newer ones; nothing happens when none does.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    /// <param name="positionId">The position that approves.</param>
    /// <param name="nowSeconds">The time.</param>
    public void Approve(string aircraftId, int barNode, string positionId, double nowSeconds) =>
        Replace(
            aircraftId,
            barNode,
            standing => standing with { ApprovedBy = positionId, ApprovedAtSeconds = nowSeconds, HoldingBackSinceSeconds = null }
        );

    /// <summary>
    /// Records since when an open request has had newer ones to hold back; nothing happens when no open request stands.
    /// </summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    /// <param name="sinceSeconds">The time it started; null when it has none to hold back.</param>
    public void HoldBackSince(string aircraftId, int barNode, double? sinceSeconds) =>
        Replace(aircraftId, barNode, standing => standing.IsApproved ? standing : standing with { HoldingBackSinceSeconds = sinceSeconds });

    /// <summary>Takes back an approval not used yet; the request is open again.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    public void WithdrawApproval(string aircraftId, int barNode) =>
        Replace(aircraftId, barNode, standing => standing.IsUsed ? standing : standing with { ApprovedBy = null, ApprovedAtSeconds = null });

    /// <summary>The approval that lets the aircraft cross at the bar.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    /// <returns>Null when there is none or it has been used.</returns>
    public CrossingRequest? ApprovalFor(string aircraftId, int barNode) =>
        _crossings.TryGetValue((aircraftId, barNode), out CrossingRequest? crossing) && crossing is { IsApproved: true, IsUsed: false }
            ? crossing
            : null;

    /// <summary>
    /// Uses the approval up. It goes on claiming the runway until the clearance shows on the bar (<see cref="Prune"/>) or is refused.
    /// </summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="barNode">The node of the crossing's bar.</param>
    public void Use(string aircraftId, int barNode) => Replace(aircraftId, barNode, standing => standing with { IsUsed = true });

    /// <summary>The requests at a field nobody has approved.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <returns>The requests, in the ledger's order.</returns>
    public IReadOnlyList<CrossingRequest> OpenRequests(string fieldId) => InOrder(crossing => !crossing.IsApproved && IsAt(crossing, fieldId));

    /// <summary>The requests at a field still waiting for their crossing clearance, approved or not.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <returns>The requests, in the ledger's order.</returns>
    public IReadOnlyList<CrossingRequest> UnusedRequests(string fieldId) => InOrder(crossing => !crossing.IsUsed && IsAt(crossing, fieldId));

    /// <summary>The approvals a position has given that have not been used.</summary>
    /// <param name="positionId">The position.</param>
    /// <returns>The approved requests, in the ledger's order.</returns>
    public IReadOnlyList<CrossingRequest> UnusedApprovalsBy(string positionId) =>
        InOrder(crossing => !crossing.IsUsed && string.Equals(crossing.ApprovedBy, positionId, StringComparison.Ordinal));

    /// <summary>Every approval at a field, used ones included.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <returns>The approved requests, in the ledger's order.</returns>
    public IReadOnlyList<CrossingRequest> Approvals(string fieldId) => InOrder(crossing => crossing.IsApproved && IsAt(crossing, fieldId));

    /// <summary>Drops every request of a position, approved or not, for an aircraft it no longer asks for.</summary>
    /// <param name="positionId">The position.</param>
    /// <param name="stillAsking">The aircraft it still asks for.</param>
    public void KeepRequests(string positionId, IReadOnlySet<string> stillAsking) =>
        RemoveWhere(crossing =>
            string.Equals(crossing.RequestedBy, positionId, StringComparison.Ordinal) && !stillAsking.Contains(crossing.AircraftId)
        );

    /// <summary>
    /// Drops what no longer stands: a crossing the host says is over, or whose asker is not active. An unused approval of a position
    /// that is not active is taken back.
    /// </summary>
    /// <param name="isOver">Whether the aircraft is gone, or the bar is no longer an uncleared one ahead of it.</param>
    /// <param name="activePositionIds">The positions at work.</param>
    public void Prune(Func<CrossingRequest, bool> isOver, IReadOnlySet<string> activePositionIds)
    {
        RemoveWhere(crossing => !activePositionIds.Contains(crossing.RequestedBy) || isOver(crossing));
        foreach (CrossingRequest crossing in InOrder(c => (c.ApprovedBy is { } approver) && !activePositionIds.Contains(approver)))
        {
            WithdrawApproval(crossing.AircraftId, crossing.BarNode);
        }
    }

    /// <summary>Drops everything.</summary>
    public void Clear() => _crossings.Clear();

    private static bool IsAt(CrossingRequest crossing, string fieldId) => string.Equals(crossing.FieldId, fieldId, StringComparison.Ordinal);

    private void Replace(string aircraftId, int barNode, Func<CrossingRequest, CrossingRequest> change)
    {
        if (_crossings.TryGetValue((aircraftId, barNode), out CrossingRequest? standing))
        {
            _crossings[(aircraftId, barNode)] = change(standing);
        }
    }

    private void RemoveWhere(Func<CrossingRequest, bool> gone)
    {
        foreach (CrossingRequest crossing in _crossings.Values.Where(gone).ToList())
        {
            _crossings.Remove((crossing.AircraftId, crossing.BarNode));
        }
    }

    private List<CrossingRequest> InOrder(Func<CrossingRequest, bool> wanted) =>
        [
            .. _crossings
                .Values.Where(wanted)
                .OrderBy(crossing => crossing.RequestedAtSeconds)
                .ThenBy(crossing => crossing.AircraftId, StringComparer.Ordinal)
                .ThenBy(crossing => crossing.BarNode),
        ];
}

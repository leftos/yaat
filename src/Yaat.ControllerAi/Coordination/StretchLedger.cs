namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// The taxiway stretches the positions of one run have asked their owners for, and the approvals. Every list is read by the time of the
/// first request, then the aircraft's id, ordinal, then the hold. A request lost to a rewind is made again. Runway crossings are kept
/// apart (<see cref="CrossingLedger"/>): an approval there claims a runway, and one here claims none.
/// </summary>
public sealed class StretchLedger
{
    private readonly Dictionary<(string AircraftId, int HoldNode), StretchRequest> _requests = [];

    /// <summary>Nothing has been asked that still stands.</summary>
    public bool IsEmpty => _requests.Count == 0;

    /// <summary>
    /// Posts a request. A repeat of one that still stands keeps its place in line and its answer, and takes the new time of asking; one
    /// whose aircraft was released starts over.
    /// </summary>
    /// <param name="request">The request.</param>
    public void Request(StretchRequest request)
    {
        (string AircraftId, int HoldNode) key = (request.AircraftId, request.HoldNode);
        _requests[key] =
            _requests.TryGetValue(key, out StretchRequest? standing) && !standing.IsReleased
                ? standing with
                {
                    LastAskedAtSeconds = request.LastAskedAtSeconds,
                }
                : request;
    }

    /// <summary>The request that stands for the aircraft at the hold, whatever its answer.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    /// <returns>Null when there is none.</returns>
    public StretchRequest? RequestFor(string aircraftId, int holdNode) => _requests.GetValueOrDefault((aircraftId, holdNode));

    /// <summary>Approves a request that stands; nothing happens when none does.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    /// <param name="positionId">The position that approves.</param>
    /// <param name="nowSeconds">The time.</param>
    public void Approve(string aircraftId, int holdNode, string positionId, double nowSeconds) =>
        Replace(aircraftId, holdNode, standing => standing with { ApprovedBy = positionId, ApprovedAtSeconds = nowSeconds });

    /// <summary>Takes back an approval not used yet; the request is open again.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    public void WithdrawApproval(string aircraftId, int holdNode) =>
        Replace(aircraftId, holdNode, standing => standing.IsReleased ? standing : standing with { ApprovedBy = null, ApprovedAtSeconds = null });

    /// <summary>Puts a request back whose release the aircraft never acted on: it is open again, in its old place.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    public void Reopen(string aircraftId, int holdNode) =>
        Replace(aircraftId, holdNode, standing => standing with { ApprovedBy = null, ApprovedAtSeconds = null, IsReleased = false });

    /// <summary>Notes that the aircraft cannot go now, whatever the answer; its request keeps its place.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    /// <param name="nowSeconds">The time.</param>
    public void MarkKept(string aircraftId, int holdNode, double nowSeconds) =>
        Replace(aircraftId, holdNode, standing => standing with { KeptAtSeconds = nowSeconds });

    /// <summary>The approval that lets the aircraft past the hold.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    /// <returns>Null when there is none or it has been used.</returns>
    public StretchRequest? ApprovalFor(string aircraftId, int holdNode) =>
        RequestFor(aircraftId, holdNode) is { IsApproved: true, IsReleased: false } approval ? approval : null;

    /// <summary>Uses the request up: its aircraft has been released, and an approval lets nobody else through.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <param name="holdNode">The node of the hold.</param>
    public void MarkReleased(string aircraftId, int holdNode) => Replace(aircraftId, holdNode, standing => standing with { IsReleased = true });

    /// <summary>The requests at a field that wait for an answer.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <returns>The requests, in the ledger's order.</returns>
    public IReadOnlyList<StretchRequest> OpenRequests(string fieldId) =>
        InOrder(request => !request.IsApproved && !request.IsReleased && string.Equals(request.FieldId, fieldId, StringComparison.Ordinal));

    /// <summary>Whether an approval for the stretch, whoever gave it, has not been used.</summary>
    /// <param name="fieldId">The field, as normalised by the host.</param>
    /// <param name="stretch">The stretch's name.</param>
    /// <returns>True while an aircraft is approved and not yet released.</returns>
    public bool IsApprovalOut(string fieldId, string stretch) =>
        _requests.Values.Any(request =>
            request is { IsApproved: true, IsReleased: false }
            && string.Equals(request.FieldId, fieldId, StringComparison.Ordinal)
            && string.Equals(request.Stretch, stretch, StringComparison.Ordinal)
        );

    /// <summary>The approvals a position has given that have not been used.</summary>
    /// <param name="positionId">The position.</param>
    /// <returns>The approved requests, in the ledger's order.</returns>
    public IReadOnlyList<StretchRequest> UnusedApprovalsBy(string positionId) =>
        InOrder(request => !request.IsReleased && string.Equals(request.ApprovedBy, positionId, StringComparison.Ordinal));

    /// <summary>Drops every request of a position, approved or not, for an aircraft it no longer asks for.</summary>
    /// <param name="positionId">The position.</param>
    /// <param name="stillAsking">The aircraft it still asks for.</param>
    public void KeepRequests(string positionId, IReadOnlySet<string> stillAsking) =>
        RemoveWhere(request => string.Equals(request.RequestedBy, positionId, StringComparison.Ordinal) && !stillAsking.Contains(request.AircraftId));

    /// <summary>
    /// Drops what no longer stands: a request the host says is over, or whose asker is not at work. An unused approval of a position
    /// that is not at work is taken back.
    /// </summary>
    /// <param name="isOver">Whether the aircraft is gone, or the hold is cleared or no longer ahead of it.</param>
    /// <param name="activePositionIds">The positions at work.</param>
    public void Prune(Func<StretchRequest, bool> isOver, IReadOnlySet<string> activePositionIds)
    {
        RemoveWhere(request => !activePositionIds.Contains(request.RequestedBy) || isOver(request));
        foreach (StretchRequest request in InOrder(r => (r.ApprovedBy is { } approver) && !activePositionIds.Contains(approver)))
        {
            WithdrawApproval(request.AircraftId, request.HoldNode);
        }
    }

    /// <summary>Drops everything.</summary>
    public void Clear() => _requests.Clear();

    private void Replace(string aircraftId, int holdNode, Func<StretchRequest, StretchRequest> change)
    {
        if (RequestFor(aircraftId, holdNode) is { } standing)
        {
            _requests[(aircraftId, holdNode)] = change(standing);
        }
    }

    private void RemoveWhere(Func<StretchRequest, bool> gone)
    {
        foreach (StretchRequest request in _requests.Values.Where(gone).ToList())
        {
            _requests.Remove((request.AircraftId, request.HoldNode));
        }
    }

    private List<StretchRequest> InOrder(Func<StretchRequest, bool> wanted) =>
        [
            .. _requests
                .Values.Where(wanted)
                .OrderBy(request => request.RequestedAtSeconds)
                .ThenBy(request => request.AircraftId, StringComparer.Ordinal)
                .ThenBy(request => request.HoldNode),
        ];
}

using Yaat.Sim;

namespace Yaat.Client.Services;

/// <summary>What the controller approved and planned along the taxi route, name for name as the server's <c>AircraftStateDto</c> sends it.</summary>
public partial record AircraftDto
{
    /// <summary>
    /// The bars ahead on the active or stored taxi route in route order, cleared or not; empty when none is left, null without a
    /// route.
    /// </summary>
    public IReadOnlyList<TaxiHoldShortDto>? TaxiHoldShorts { get; init; }

    /// <summary>The ground-layout node the active or stored taxi route ends at; null without a route.</summary>
    public int? TaxiRouteEndNodeId { get; init; }

    /// <summary>
    /// The departure clearance stored for the end of the taxi, "LineUpAndWait" or "ClearedForTakeoff"; null when none is stored,
    /// or once it is used or cancelled.
    /// </summary>
    public string? DepartureClearanceStored { get; init; }

    /// <summary>
    /// The runway a bare <c>CTO</c> or <c>LUAW</c> would clear the aircraft for, by the end to name ("28R"); null when the situation
    /// flags offer neither.
    /// </summary>
    public string? DepartureClearanceRunway { get; init; }
}

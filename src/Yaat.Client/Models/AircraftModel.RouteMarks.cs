using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Services;
using Yaat.Sim;

namespace Yaat.Client.Models;

/// <summary>What the server sends about the taxi route beyond its taxiways: the bars ahead, a stored departure clearance, the meetings.</summary>
public partial class AircraftModel
{
    /// <summary>
    /// The bars ahead on the taxi route in route order, cleared or not (<see cref="AircraftDto.TaxiHoldShorts"/>); null without a
    /// route.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<TaxiHoldShortDto>? _taxiHoldShorts;

    /// <summary>The node the simulation's taxi route ends at (<see cref="AircraftDto.TaxiRouteEndNodeId"/>); null without a route.</summary>
    [ObservableProperty]
    private int? _taxiRouteEndNodeId;

    /// <summary>
    /// The departure clearance stored for the end of the taxi, "LineUpAndWait" or "ClearedForTakeoff"
    /// (<see cref="AircraftDto.DepartureClearanceStored"/>); null when none is stored.
    /// </summary>
    [ObservableProperty]
    private string? _departureClearanceStored;

    /// <summary>The runway a bare CTO or LUAW would clear the aircraft for (<see cref="AircraftDto.DepartureClearanceRunway"/>).</summary>
    [ObservableProperty]
    private string? _departureClearanceRunway;

    private void ApplyRouteMarks(AircraftDto dto)
    {
        MeetPoints = dto.MeetPoints;
        TaxiHoldShorts = dto.TaxiHoldShorts;
        TaxiRouteEndNodeId = dto.TaxiRouteEndNodeId;
        DepartureClearanceStored = dto.DepartureClearanceStored;
        DepartureClearanceRunway = dto.DepartureClearanceRunway;
    }
}

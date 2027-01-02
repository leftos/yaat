using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Data.Airport;

/// <summary>The bars a route still holds the aircraft at, for a reader outside the simulation.</summary>
public sealed partial class TaxiRoute
{
    /// <summary>
    /// The node the route ends at, null for a route without segments: a hold short given after the clearance adds a bar and leaves
    /// the end where it was, which no list of bars tells.
    /// </summary>
    public int? EndNodeId => Segments.Count == 0 ? null : Segments[^1].ToNodeId;

    /// <summary>
    /// The hold shorts <paramref name="aircraft"/> still has on this route, cleared or not, in the order it reaches them. The bar it
    /// holds at comes first until it leaves it, released or not, though the route index has moved past it; then the ones that bind
    /// ahead (<see cref="BindingSegmentIndexAhead"/>). A bar already left, and one the route only leaves a runway over, are not
    /// listed. Empty when none is left.
    /// </summary>
    public IReadOnlyList<TaxiHoldShortDto> HoldShortsAhead(AircraftState aircraft)
    {
        var holding = aircraft.Phases?.CurrentPhase as HoldingShortPhase;
        int? heldNodeId = holding?.HoldShort.NodeId;
        var ahead = new List<(int Index, HoldShortPoint Hold)>(HoldShortPoints.Count);
        foreach (HoldShortPoint hold in HoldShortPoints)
        {
            int index = BindingSegmentIndexAhead(hold);
            if ((index != int.MaxValue) && (hold.NodeId != heldNodeId))
            {
                ahead.Add((index, hold));
            }
        }

        double lengthFt = AircraftLength.ResolveFt(aircraft.AircraftType);
        IEnumerable<TaxiHoldShortDto> rows = ahead.OrderBy(bar => bar.Index).Select(bar => Row(bar.Hold, bar.Hold.IsCleared, lengthFt));
        return holding is null ? [.. rows] : [Row(holding.HoldShort, IsReleased(holding), lengthFt), .. rows];
    }

    /// <summary>Whether the hold is over: the clearance that satisfies it marks the bar cleared only as the phase next ticks.</summary>
    private static bool IsReleased(HoldingShortPhase holding) => holding.HoldShort.IsCleared || holding.Requirements.Any(req => req.IsSatisfied);

    private TaxiHoldShortDto Row(HoldShortPoint hold, bool cleared, double aircraftLengthFt)
    {
        bool stopsAtTheNode = HoldingShortPhase.ProtectsRunway(hold) || HoldShortTarget.IsSpotTargetName(hold.TargetName);
        LatLon? holdsAt = stopsAtTheNode ? null : HoldShortAnnotator.NoseStop(this, hold, aircraftLengthFt);
        return new TaxiHoldShortDto(hold.NodeId, hold.TargetName, hold.Reason.ToString(), cleared, holdsAt);
    }
}

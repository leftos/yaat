using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Situation;

/// <summary>Which departure clearances the aircraft would take, as <see cref="DepartureClearanceHandler.JudgeBareClearance"/> answers them.</summary>
public static partial class SituationFlagCalculator
{
    /// <summary>
    /// The runway a bare <c>CTO</c> or <c>LUAW</c> would clear the aircraft for, by the display designator of the end departed; null
    /// when <paramref name="flags"/>, this second's, say neither is offered.
    /// </summary>
    public static string? DepartureClearanceRunway(AircraftState ac, SituationFlags flags)
    {
        ClearanceType type = Had(flags, SituationFlags.TakesTakeoffClearance) ? ClearanceType.ClearedForTakeoff : ClearanceType.LineUpAndWait;
        bool offered = (flags & (SituationFlags.TakesTakeoffClearance | SituationFlags.TakesLineUp)) != SituationFlags.None;
        return (offered && (DepartureClearanceHandler.JudgeBareClearance(ac, type).Runway is { } runway))
            ? RunwayIdentifier.ToDisplayDesignator(runway.Designator)
            : null;
    }

    /// <summary>The clearances offered: taken if given bare now, not already held, and not at a bar the aircraft only crosses.</summary>
    private static SituationFlags OfferedDepartureClearances(AircraftState ac) =>
        When(SituationFlags.TakesTakeoffClearance, IsOffered(ac, ClearanceType.ClearedForTakeoff))
        | When(SituationFlags.TakesLineUp, IsOffered(ac, ClearanceType.LineUpAndWait));

    private static bool IsOffered(AircraftState ac, ClearanceType type) =>
        ac.IsOnGround
        && (NavigationDatabase.InstanceOrNull is not null)
        && (ac.Phases is { } phases)
        && (!IsCrossingWithNoRunwayAssigned(ac, phases))
        && (!DepartureClearanceHandler.HoldsDepartureClearance(phases, type))
        && DepartureClearanceHandler.JudgeBareClearance(ac, type).IsTaken;

    /// <summary>
    /// Held short of a runway crossed on the way, with no runway assigned, such as an arrival taxiing to its stand: a clearance given there
    /// is taken for that runway, but the aircraft is on its way to no departure. The bar is a crossing's, or one the controller told the
    /// aircraft to hold short at with the route taxiing across that runway (<see cref="TaxisAcross"/>); a route that ends at such a bar,
    /// just behind it or on the runway is a departure's.
    /// </summary>
    private static bool IsCrossingWithNoRunwayAssigned(AircraftState ac, PhaseList phases) =>
        (phases is { AssignedRunway: null, CurrentPhase: HoldingShortPhase holding })
        && holding.HoldShort.Reason switch
        {
            HoldShortReason.RunwayCrossing => true,
            HoldShortReason.ExplicitHoldShort => (DepartureClearanceHandler.HeldShortRunway(ac, holding) is { } runway)
                && (ac.Ground.AssignedTaxiRoute is { } route)
                && TaxisAcross(route, holding.HoldShort.NodeId, runway),
            _ => false,
        };

    /// <summary>Whether <paramref name="route"/>, behind the bar at <paramref name="barNodeId"/>, comes to another hold bar of that runway.</summary>
    private static bool TaxisAcross(TaxiRoute route, int barNodeId, RunwayInfo runway) =>
        route
            .Segments.SkipWhile(segment => segment.FromNodeId != barNodeId)
            .Any(segment =>
                (segment.ToNodeId != barNodeId)
                && (segment.Edge.ToNode is { Type: GroundNodeType.RunwayHoldShort, RunwayId: { } barRunway })
                && barRunway.Overlaps(runway.Id)
            );
}

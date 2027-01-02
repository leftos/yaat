using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>The bars a takeoff or line-up clearance opens, and taking such a clearance back.</summary>
internal static partial class DepartureClearanceHandler
{
    /// <summary>
    /// Opens <paramref name="departureBar"/> and every crossing of <paramref name="runway"/> on the way to it (taxiway B at OAK crosses 28L before
    /// it reaches the 28L threshold), and returns the bars open by takeoff or line-up clearance: these and those the clearance stored before this
    /// one had opened. Taking the clearance back closes exactly them, never a crossing cleared by LV, RC or CROSS.
    /// </summary>
    private static List<int> OpenBarsForDeparture(AircraftState aircraft, TaxiRoute route, HoldShortPoint departureBar, RunwayInfo runway)
    {
        IReadOnlyList<int> openedBefore = aircraft.Phases?.DepartureClearance?.PreClearedHoldShortNodeIds ?? [];
        List<int> opened = [.. route.HoldShortPoints.Where(hs => hs.IsCleared && openedBefore.Contains(hs.NodeId)).Select(hs => hs.NodeId)];
        if (!departureBar.IsCleared)
        {
            departureBar.IsCleared = true;
            opened.Add(departureBar.NodeId);
        }

        foreach (HoldShortPoint hs in route.HoldShortPoints)
        {
            if (
                hs.Reason == HoldShortReason.RunwayCrossing
                && hs.TargetName is not null
                && RunwayIdentifier.Parse(hs.TargetName).Contains(runway.Designator)
                && !hs.IsCleared
            )
            {
                hs.IsCleared = true;
                opened.Add(hs.NodeId);
            }
        }

        return opened;
    }

    /// <summary>
    /// Takes a takeoff or line-up clearance back from an aircraft that has not left its departure bar: the clearance stored for the taxi goes, the
    /// bars it had opened are closed again (only those: a crossing cleared on its own stays open), a hold it satisfied holds again, and the
    /// altitude, the intersection and the expedite that came with it go. The departure runway stays. The phases behind a hold or a crossing are
    /// the caller's.
    /// </summary>
    internal static void RevertDepartureClearance(AircraftState aircraft)
    {
        aircraft.Targets.AssignedAltitude = null;
        aircraft.Ground.IsExpeditingLineup = false;
        aircraft.Ground.TakeoffClearedInTransmission = null;
        aircraft.Ground.LineUpClearedInTransmission = null;
        aircraft.Ground.TakeoffClearedAtSeconds = null;
        if (aircraft.Phases is not { } phases)
        {
            return;
        }

        HashSet<int> opened = [.. phases.DepartureClearance?.PreClearedHoldShortNodeIds ?? []];
        foreach (HoldShortPoint hold in aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.Where(point => opened.Contains(point.NodeId)) ?? [])
        {
            hold.IsCleared = false;
        }

        if (phases.CurrentPhase is HoldingShortPhase holding)
        {
            foreach (ClearanceRequirement requirement in holding.Requirements)
            {
                requirement.IsSatisfied = false;
            }
        }

        phases.DepartureClearance = null;
        phases.LineUpIntersectionTaxiway = null;
    }
}

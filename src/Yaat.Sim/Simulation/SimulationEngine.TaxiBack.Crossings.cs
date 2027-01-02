using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>
/// The rest of the way back of a pilot who gave up his takeoff, once he is off the runway: with nobody on Ground the simulated tower clears him
/// across each runway on it.
/// </summary>
public sealed partial class SimulationEngine
{
    /// <summary>
    /// Whether the aircraft gave up a takeoff the simulated tower is still bringing it back from: no automatic takeoff clearance is due till then.
    /// </summary>
    private static bool IsBroughtBackByTheTower(AircraftState ac, SimScenarioState scenario) =>
        (ac.Ground.RejectedTakeoff is not null) && scenario.PilotContacts.TowerIsSimulatedAt(PilotContactRoster.SurfaceAirportOf(ac));

    /// <summary>
    /// With nobody on Ground: clears him across the runway whose bar he holds at, makes him due for his takeoff clearance at the end of the way, and
    /// forgets his rejected takeoff once he is sent elsewhere.
    /// </summary>
    private void BringBackToTheBar(AircraftState ac, AirportGroundLayout layout, List<AircraftState> traffic)
    {
        if (IsSentElsewhere(ac, layout))
        {
            ac.Ground.RejectedTakeoff = null;
            return;
        }

        if (
            (ac.Phases?.CurrentPhase is not HoldingShortPhase hold)
            || (ac.Ground.AssignedTaxiRoute is not { } route)
            || !TaxiBackPlanner.LeadsBack(ac, layout, route)
        )
        {
            return;
        }

        if (hold.HoldShort.Reason == HoldShortReason.DestinationRunway)
        {
            AwaitAnotherClearance(ac);
        }
        else if ((hold.HoldShort.Reason == HoldShortReason.RunwayCrossing) && !IsClearedAcross(hold))
        {
            CrossWhenClear(ac, hold, layout, traffic);
        }
    }

    /// <summary>
    /// With somebody on Ground, whose taxi clearance replaces the tower's way back: once he is on Ground's frequency, his rejected takeoff is
    /// forgotten when he holds at a departure bar or is sent elsewhere. Without it he is due for takeoff only once sent to the tower again.
    /// </summary>
    private static void LeaveTheRestToGround(AircraftState ac, AirportGroundLayout layout)
    {
        bool atADepartureBar = ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway };
        if (ac.Ground.ReleasedToGround && (atADepartureBar || IsSentElsewhere(ac, layout)))
        {
            ac.Ground.RejectedTakeoff = null;
        }
    }

    /// <summary>
    /// Parked, or taxiing to parking, to a spot, to another runway or to a bar farther down his own. The route of an aircraft that does not drive
    /// it may be the one it came to the runway by, and says nothing.
    /// </summary>
    private static bool IsSentElsewhere(AircraftState ac, AirportGroundLayout layout) =>
        ac.Phases?.CurrentPhase switch
        {
            AtParkingPhase => true,
            TaxiingPhase or HoldingShortPhase or CrossingRunwayPhase => (ac.Ground.AssignedTaxiRoute is { } route)
                && LeadsElsewhere(ac, layout, route),
            _ => false,
        };

    private static bool LeadsElsewhere(AircraftState ac, AirportGroundLayout layout, TaxiRoute route) =>
        (route.DestinationParking ?? route.DestinationSpot ?? route.DestinationParkingArea) is not null
        || ((TaxiBackPlanner.DestinationBar(route) is not null) && !TaxiBackPlanner.LeadsBack(ac, layout, route));

    private static bool IsClearedAcross(HoldingShortPhase hold) => hold.HoldShort.IsCleared || hold.IsCrossingCleared;

    /// <summary>Clears him across the one runway he holds short of unless the crossing gate gives a reason to wait, which is logged.</summary>
    private void CrossWhenClear(AircraftState ac, HoldingShortPhase hold, AirportGroundLayout layout, List<AircraftState> traffic)
    {
        string runway = hold.RunwayEndFacing(ac, Scenario!.ActiveRunways);
        string? reason = ReasonNotToCross(ac, hold.HoldShort, layout, traffic);
        if (reason is null)
        {
            var cross = new CompoundCommand([new ParsedBlock(null, [new CrossRunwayCommand([runway], [], Expedite: false)])]);
            CommandResult crossing = CommandDispatcher.DispatchCompound(cross, ac, SimulatedTowerDispatchContext(ac));
            reason = crossing.Success ? null : crossing.Message ?? $"cannot cross runway {runway}";
        }

        if (reason is not null)
        {
            LogSimulatedTowerWait(ac.Callsign, reason);
            return;
        }

        _simulatedTowerWaitReasons.Remove(ac.Callsign);
        EmitTerminal("System", ac.Callsign, $"[Sim tower] Cross runway {runway}");
    }

    private static string? ReasonNotToCross(AircraftState ac, HoldShortPoint bar, AirportGroundLayout layout, List<AircraftState> traffic)
    {
        if (RunwayCrossingGate.PavementFor(bar.TargetName ?? "", RunwayOccupancy.AirportRunways(layout.AirportId)) is not { } pavement)
        {
            return $"no runway {bar.TargetName} known";
        }

        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(ac, bar, layout);
        return RunwayCrossingGate.IsClear(ac, pavement, traffic, site, out string reason) ? null : reason;
    }

    /// <summary>
    /// Why a takeoff from <paramref name="runway"/> waits for a pilot the simulated tower itself has sent across it, from the second it did: the
    /// runway guard sees him only once he is on the pavement. Null for nobody.
    /// </summary>
    private string? SentAcross(List<AircraftState> traffic, RunwayInfo runway)
    {
        AircraftState? crosser = traffic.Find(ac =>
            (ac.Ground.RejectedTakeoff is not null) && IsOnItsWayAcross(ac, runway) && (GroundAnswering(ac) is null)
        );
        return crosser is null ? null : $"{crosser.Callsign} sent across runway {runway.Designator}";
    }

    private static bool IsOnItsWayAcross(AircraftState ac, RunwayInfo runway)
    {
        string? crossed = ac.Phases?.CurrentPhase switch
        {
            HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing } hold when IsClearedAcross(hold) => hold.HoldShort.TargetName,
            CrossingRunwayPhase crossing => crossing.RunwayId,
            _ => null,
        };
        return (crossed is not null)
            && ClearedRunwayEntry.IsOf(crossed, runway)
            && NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(ac), runway.AirportId);
    }
}

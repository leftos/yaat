using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Soak;

/// <summary>Why a ground aircraft stands still.</summary>
public enum GroundStopCause
{
    /// <summary>Another aircraft is in the way.</summary>
    GroundConflict,

    /// <summary>It holds short of a runway it has not been cleared across.</summary>
    RunwayCrossing,

    /// <summary>It waits for its departure runway.</summary>
    DepartureRunway,

    /// <summary>It was ordered to stop.</summary>
    OrderedHold,

    /// <summary>It has no clearance to move.</summary>
    WaitingForController,
}

/// <summary>
/// Judges why a stopped ground aircraft stands still, from the world it stands in. The first rule that matches wins: its
/// departure runway, another runway bar or a taxiway hold-short, the cause at the head of its wait chain, an ordered stop, no
/// clearance to move, and otherwise a ground conflict.
/// </summary>
public static class GroundStopClassifier
{
    /// <summary>The cause of <paramref name="aircraft"/>'s stop.</summary>
    /// <param name="aircraft">The stopped aircraft.</param>
    /// <param name="byCallsign">The world by callsign.</param>
    /// <returns>The cause.</returns>
    public static GroundStopCause Classify(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign)
    {
        if (BarCause(aircraft) is { } bar)
        {
            return bar;
        }

        if (WaitsOnAnother(aircraft))
        {
            return CauseAtHead(aircraft, byCallsign);
        }

        if (StuckAircraftRule.IsOrderedStop(aircraft))
        {
            return GroundStopCause.OrderedHold;
        }

        return HasNoClearance(aircraft) ? GroundStopCause.WaitingForController : GroundStopCause.GroundConflict;
    }

    /// <summary>The cause the aircraft's own phase names: its departure runway, or a hold-short it has not been cleared past.</summary>
    private static GroundStopCause? BarCause(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is LinedUpAndWaitingPhase)
        {
            return GroundStopCause.DepartureRunway;
        }

        if (aircraft.Phases?.CurrentPhase is not HoldingShortPhase holding)
        {
            return null;
        }

        if (aircraft.Ground.HeldForRelease || GroundWaitChain.IsAtOwnDepartureBar(aircraft))
        {
            return GroundStopCause.DepartureRunway;
        }

        if (holding.HoldShort.IsCleared)
        {
            return null;
        }

        // The route ran out short of the destination: the pilot waits for further taxi.
        if (holding.HoldShort.Reason == HoldShortReason.RouteIncomplete)
        {
            return GroundStopCause.WaitingForController;
        }

        return HoldingShortPhase.ProtectsRunway(holding.HoldShort) ? GroundStopCause.RunwayCrossing : GroundStopCause.OrderedHold;
    }

    /// <summary>Whether another aircraft holds it up: a yield target or follow lead, a wait-for blocker, or a tow wait.</summary>
    internal static bool WaitsOnAnother(AircraftState aircraft) =>
        (GroundWaitChain.ChainNext(aircraft) is not null)
        || (aircraft.Ground.WaitBlockersLastPass is { Count: > 0 })
        || (aircraft.Ground.TowWaitsFor.Count > 0)
        || (aircraft.Ground.TaxierHeldFor.Count > 0);

    /// <summary>
    /// The cause of the aircraft at the head of the wait chain; a ground conflict when the chain has no head, or the head is
    /// moving, waits itself or has no clearance: that aircraft is in the way.
    /// </summary>
    private static GroundStopCause CauseAtHead(AircraftState aircraft, IReadOnlyDictionary<string, AircraftState> byCallsign)
    {
        AircraftState? head = GroundWaitChain.HeadOf(aircraft, byCallsign);
        if ((head is null) || ReferenceEquals(head, aircraft) || (head.GroundSpeed >= GroundConflictDetector.HeldStationarySpeedKts))
        {
            return GroundStopCause.GroundConflict;
        }

        GroundStopCause? named = BarCause(head) ?? (StuckAircraftRule.IsOrderedStop(head) ? GroundStopCause.OrderedHold : null);
        return named is null or GroundStopCause.WaitingForController ? GroundStopCause.GroundConflict : named.Value;
    }

    private static bool HasNoClearance(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingInPositionPhase or HoldingAfterExitPhase or HoldingAfterPushbackPhase)
        || (aircraft.Ground.AssignedTaxiRoute is null or { IsComplete: true });
}

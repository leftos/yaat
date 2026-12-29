using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>An aircraft's departure that wake turbulence is judged behind: the runway it used and the times its interval runs from.</summary>
/// <param name="Runway">The runway, oriented to the end it departed from.</param>
/// <param name="RollStartedAtSeconds">
/// Scenario seconds its takeoff roll began; null for a touch-and-go, stop-and-go, low approach or go-around, and when unknown.
/// </param>
/// <param name="AirborneAtSeconds">Scenario seconds it lifted off or crossed the landing threshold; null while it has not, and when unknown.</param>
/// <param name="RollStartedAlongFt">
/// Feet from the pavement end in use to where its roll began, or will begin while it awaits it; the full length, 0, when unknown.
/// </param>
internal sealed record LeadDeparture(RunwayInfo Runway, double? RollStartedAtSeconds, double? AirborneAtSeconds, double RollStartedAlongFt)
{
    /// <summary>
    /// The takeoff <paramref name="lead"/> is cleared for on a parallel and has not begun, with no times; null when there is none. One cleared
    /// onto the runway in use itself closes the gate as a line-up operation, not by its wake. A line-up alone owes none: it is no departure
    /// until it is cleared for takeoff.
    /// </summary>
    /// <param name="lead">The aircraft ahead.</param>
    /// <param name="pavements">The runway in use and its close parallels (<see cref="OppositeDirection.PavementsOf"/>).</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static LeadDeparture? AwaitedBy(AircraftState lead, IReadOnlyList<RunwayInfo> pavements, GateInputs inputs)
    {
        RunwayInfo? cleared = pavements.FirstOrDefault(pavement =>
            !GateTraffic.IsSamePavement(pavement, inputs.Runway) && RunwayClearance.IsClearedForTakeoff(lead, pavement)
        );
        return cleared is null ? null : new LeadDeparture(cleared, null, null, RollStart.Of(lead, inputs with { Runway = cleared }).AlongFt);
    }

    /// <summary>
    /// The departure <paramref name="lead"/> has made, or null when it made none. The runway and times are those of its
    /// <see cref="AircraftState.LastRunwayUse"/>, wherever it flies now. An aircraft with no recorded use, or a broken-off one, counts only while it
    /// rolls for takeoff or climbs over a runway, with no times.
    /// </summary>
    /// <param name="lead">The aircraft ahead.</param>
    /// <param name="inputs">The gate's inputs.</param>
    public static LeadDeparture? MadeBy(AircraftState lead, GateInputs inputs)
    {
        if (lead.LastRunwayUse is { IsBrokenOff: false } use)
        {
            return (GateTraffic.RecordedRunway(use, inputs) is { } runway)
                ? new LeadDeparture(runway, use.RollStartedAtSeconds, use.AirborneAtSeconds, use.RollStartedAlongFt ?? 0)
                : null;
        }

        RunwayInfo? departing = inputs
            .AirportRunways.Select(pavement => GateTraffic.EndInUse(lead, pavement, inputs))
            .FirstOrDefault(end => (end is not null) && IsDeparting(lead, end, inputs));
        return departing is null ? null : new LeadDeparture(departing, null, null, 0);
    }

    private static bool IsDeparting(AircraftState aircraft, RunwayInfo end, GateInputs inputs) =>
        (RunwayOccupancy.Classify(aircraft, end, inputs.Layout)?.Kind == RunwayUseKind.Departing)
        || GateTraffic.IsDepartingOver(aircraft, end, inputs);
}

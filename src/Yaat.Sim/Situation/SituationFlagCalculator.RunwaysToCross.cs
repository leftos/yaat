using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Situation;

/// <summary>A runway still to cross: the runway, and the display designator of the end it is named by.</summary>
public sealed record RunwayToCross(RunwayIdentifier Runway, string Name);

public static partial class SituationFlagCalculator
{
    /// <summary>
    /// The runways on the way to the departure runway not yet crossed (7110.65 §3-9-10.d): the one being crossed now, then
    /// every runway-crossing bar, cleared or not, left on the route before its departure-runway bar. The departure runway is one
    /// of them only where the route crosses it before reaching its entry bar. Empty when holding short of the departure runway
    /// itself, which is an intersection departure, and once lining up on it or beyond.
    /// </summary>
    /// <param name="ac">The aircraft.</param>
    /// <param name="layout">The aircraft's airport ground layout; null when none is loaded.</param>
    /// <param name="departureRunway">The runway of the takeoff clearance.</param>
    /// <param name="activeRunways">The room's active runways, which choose the end to name.</param>
    /// <returns>The runways in the order they are met.</returns>
    public static IReadOnlyList<RunwayToCross> RunwaysStillToCross(
        AircraftState ac,
        AirportGroundLayout? layout,
        RunwayIdentifier departureRunway,
        ActiveRunways activeRunways
    )
    {
        if (HasNothingLeftToCross(ac, layout, departureRunway))
        {
            return [];
        }

        bool entryAhead = RemainingBars(ac.ActiveOrStoredTaxiRoute)
            .Any(bar => (bar.Reason == HoldShortReason.DestinationRunway) && IsBarOfDeparture(bar, layout, departureRunway));
        var found = new List<RunwayToCross>();
        foreach (string target in RunwaysBeingCrossed(ac, layout).Concat(RunwaysAheadToCross(ac, layout)))
        {
            var runway = RunwayIdentifier.Parse(target);
            if ((entryAhead || (!departureRunway.Overlaps(runway))) && (!found.Any(f => f.Runway.Overlaps(runway))))
            {
                found.Add(new RunwayToCross(runway, RunwayCrossingEnd.Spoken(ac, target, layout, activeRunways)));
            }
        }

        return found;
    }

    private static bool HasNothingLeftToCross(AircraftState ac, AirportGroundLayout? layout, RunwayIdentifier departureRunway) =>
        ac.Phases?.CurrentPhase switch
        {
            LineUpPhase or LinedUpAndWaitingPhase or TakeoffPhase or HelicopterTakeoffPhase => true,
            HoldingShortPhase holding => IsBarOfDeparture(holding.HoldShort, layout, departureRunway),
            _ => false,
        };

    private static bool IsBarOfDeparture(HoldShortPoint bar, AirportGroundLayout? layout, RunwayIdentifier departureRunway) =>
        (CrossedRunwayTarget(bar, layout) is { } target) && departureRunway.Overlaps(RunwayIdentifier.Parse(target));

    /// <summary>
    /// The runway of a crossing phase under way, or of the crossing bar held at (a bar the route has already counted as passed).
    /// </summary>
    private static IEnumerable<string> RunwaysBeingCrossed(AircraftState ac, AirportGroundLayout? layout)
    {
        if (ac.Phases?.CurrentPhase is CrossingRunwayPhase { RunwayId: { } crossing })
        {
            yield return crossing;
        }

        if ((ac.Phases?.CurrentPhase is HoldingShortPhase holding) && IsRunwayCrossingBar(holding.HoldShort, layout))
        {
            if (CrossedRunwayTarget(holding.HoldShort, layout) is { } held)
            {
                yield return held;
            }
        }
    }

    /// <summary>The runways of the crossing bars left on the route before its departure-runway bar.</summary>
    private static IEnumerable<string> RunwaysAheadToCross(AircraftState ac, AirportGroundLayout? layout)
    {
        foreach (HoldShortPoint bar in RemainingBars(ac.ActiveOrStoredTaxiRoute))
        {
            if (bar.Reason == HoldShortReason.DestinationRunway)
            {
                yield break;
            }

            if (IsRunwayCrossingBar(bar, layout) && (CrossedRunwayTarget(bar, layout) is { } target))
            {
                yield return target;
            }
        }
    }
}

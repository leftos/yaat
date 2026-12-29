using Yaat.Sim.Data;
using Yaat.Sim.Phases;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>The fixed arrival distances San Francisco's tower works to, on top of the time tests. No other airport has any.</summary>
internal static class SfoCutoffs
{
    private const string AirportId = "SFO";

    /// <summary>
    /// How far out a same-runway separation category III arrival must still be when the departure ahead of it on the same runway starts
    /// to roll, at the latest.
    /// </summary>
    private const double SameRunwayArrivalAtRollNm = 2.0;

    /// <summary>How far out an arrival to a crossing runway must still be when a departure in position is cleared.</summary>
    private const double CrossingArrivalInPositionNm = 1.5;

    /// <summary>The same for a departure not in position yet, and from 10L or 10R against an arrival to 19L wherever it stands.</summary>
    private const double CrossingArrivalNm = 2.5;

    /// <summary>The distance a category III arrival must still be out at the latest roll start; null at an airport with no such cut-off.</summary>
    /// <param name="airportId">The airport, as FAA or ICAO code.</param>
    public static double? ArrivalAtRollNm(string airportId) =>
        NavigationDatabase.AirportIdsMatch(airportId, AirportId) ? SameRunwayArrivalAtRollNm : null;

    /// <summary>
    /// The distance an arrival to a runway that crosses the departure's must still be out when the departure is cleared for takeoff; null at an
    /// airport with no such cut-off.
    /// </summary>
    /// <param name="departing">The departure's runway, oriented to the end in use.</param>
    /// <param name="landing">The crossing runway, oriented to the end the arrival lands on.</param>
    /// <param name="inPosition">Whether the departure is lined up; one at the hold short or still lining up is not.</param>
    public static double? CrossingArrivalAtClearanceNm(RunwayInfo departing, RunwayInfo landing, bool inPosition)
    {
        if (!NavigationDatabase.AirportIdsMatch(departing.AirportId, AirportId))
        {
            return null;
        }

        bool from10To19L = (departing.IsActiveEnd("10L") || departing.IsActiveEnd("10R")) && landing.IsActiveEnd("19L");
        return inPosition && !from10To19L ? CrossingArrivalInPositionNm : CrossingArrivalNm;
    }
}

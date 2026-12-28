using Yaat.Sim.Data;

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

    /// <summary>The distance a category III arrival must still be out at the latest roll start; null at an airport with no such cut-off.</summary>
    /// <param name="airportId">The airport, as FAA or ICAO code.</param>
    public static double? ArrivalAtRollNm(string airportId) =>
        NavigationDatabase.AirportIdsMatch(airportId, AirportId) ? SameRunwayArrivalAtRollNm : null;
}

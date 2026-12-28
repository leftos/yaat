using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Training;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Fills the picture's arrivals to the runway in use, from the estimates of <see cref="ArrivalTraffic"/>.</summary>
internal static class ArrivalRows
{
    /// <summary>Every arrival to the end of <see cref="GateInputs.Runway"/>, sorted as the core requires.</summary>
    /// <param name="inputs">The runway, the world and the wind.</param>
    /// <returns>The rows.</returns>
    public static IReadOnlyList<ArrivalRow> Of(GateInputs inputs) => [.. ArrivalTraffic.To(inputs).Select(arrival => RowFor(arrival, inputs))];

    private static ArrivalRow RowFor(ArrivalEstimate arrival, GateInputs inputs)
    {
        AircraftState aircraft = inputs.Aircraft.First(candidate => candidate.Callsign == arrival.Callsign);
        return new ArrivalRow(arrival.Callsign, CategoryOf(aircraft), arrival.SecondsAtPresentSpeed, arrival.DistanceNm);
    }

    private static RunwayCategory CategoryOf(AircraftState aircraft)
    {
        SrsCategory category = SameRunwaySeparation.ResolveSrsCategory(aircraft);
        return category switch
        {
            SrsCategory.I => RunwayCategory.I,
            SrsCategory.II => RunwayCategory.II,
            SrsCategory.III => RunwayCategory.III,
            _ => throw new InvalidOperationException($"{aircraft.Callsign} has the undefined same-runway category {category}"),
        };
    }
}

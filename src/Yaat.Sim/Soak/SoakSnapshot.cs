namespace Yaat.Sim.Soak;

/// <summary>Deterministic views of a soak tick's world snapshot shared by the detectors.</summary>
internal static class SoakSnapshot
{
    /// <summary>The snapshot in ordinal callsign order.</summary>
    internal static List<AircraftState> Ordered(IReadOnlyList<AircraftState> snapshot) =>
        [.. snapshot.OrderBy(a => a.Callsign, StringComparer.Ordinal)];

    /// <summary>The snapshot by callsign, case-insensitive (the first in ordinal order wins a clash).</summary>
    internal static Dictionary<string, AircraftState> IndexByCallsign(IReadOnlyList<AircraftState> snapshot)
    {
        var byCallsign = new Dictionary<string, AircraftState>(StringComparer.OrdinalIgnoreCase);
        foreach (AircraftState aircraft in Ordered(snapshot))
        {
            byCallsign.TryAdd(aircraft.Callsign, aircraft);
        }

        return byCallsign;
    }
}

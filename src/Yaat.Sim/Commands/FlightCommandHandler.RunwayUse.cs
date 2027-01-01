namespace Yaat.Sim.Commands;

/// <summary>What a warp makes an aircraft forget of the runway it was using.</summary>
internal static partial class FlightCommandHandler
{
    /// <summary>
    /// Drops the line the runway was entered by and a runway use not made yet: a warp ends the takeoff roll, whose wake no liftoff would then
    /// time, and the flight toward the threshold. After the phases are cleared, since a go-around writes such a use as it ends.
    /// </summary>
    private static void DropOpenRunwayUse(AircraftState aircraft)
    {
        aircraft.Ground.RunwayEntryBarNodeId = null;
        if (aircraft.LastRunwayUse is { AirborneAtSeconds: null } or { ToCome: not null })
        {
            aircraft.LastRunwayUse = null;
        }
    }
}

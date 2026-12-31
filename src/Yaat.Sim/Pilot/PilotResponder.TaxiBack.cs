namespace Yaat.Sim.Pilot;

/// <summary>The call of a pilot who gave up his takeoff and has left the runway.</summary>
public static partial class PilotResponder
{
    /// <summary>
    /// The call to ground for taxi back to <paramref name="runway"/>, clear of it at <paramref name="taxiway"/>:
    /// <c>"San Francisco Ground, clear of runway 28R at N, request taxi back to runway 28R."</c> (terminal), with the callsign after the
    /// station and the runway and taxiway spelled when spoken.
    /// </summary>
    public static PilotSpeechText BuildTaxiBackRequest(AircraftState aircraft, string facilityCallName, string runway, string? taxiway)
    {
        ExitSpot? at = taxiway is { Length: > 0 } ? ExitSpotOf(aircraft, runway, taxiway) : null;
        return SayCallUp(aircraft, CleanFacilityCallName(facilityCallName, "ground"), new TaxiBackRequestItem(runway, at));
    }
}

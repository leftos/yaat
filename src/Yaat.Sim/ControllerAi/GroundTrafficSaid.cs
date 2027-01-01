using Yaat.Sim.Authoring;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// How AI Ground names other traffic to a crew: by operator or type, never both, with its weight class when heavy or super, the
/// compass direction it moves in and the taxiway it is on.
/// </summary>
internal static class GroundTrafficSaid
{
    /// <summary>The nearest of the eight compass points to <paramref name="heading"/>, in words.</summary>
    public static string Direction(TrueHeading heading) => Compass.Word(Compass.Nearest(heading.Degrees));

    /// <summary>
    /// The taxiway a standing aircraft is on: the name of the taxi edge nearest it; null when the layout has none, or a ramp edge is
    /// nearer, since one standing on the ramp is on no taxiway a crew could look for it on.
    /// </summary>
    public static string? Taxiway(AircraftState aircraft, AirportGroundLayout layout)
    {
        if (layout.FindNearestTaxiEdge(aircraft.Position) is not { } nearest)
        {
            return null;
        }

        bool isOnRamp = GroundSpawnSnap.NearestRampEdgeFt(layout, aircraft.Position) < (nearest.DistNm * GeoMath.FeetPerNm);
        return isOnRamp ? null : nearest.Edge.TaxiwayName;
    }

    /// <summary>
    /// The traffic as a standby gives it: <c>traffic SWA taxiing southeast on W</c> for one with a route, <c>traffic SWA on W</c>
    /// for one that stands with none; in words, "traffic southwest taxiing southeast on whiskey". One with a route is on the taxiway nearest
    /// it, one that stands on the one <see cref="Taxiway"/> gives; with none to name it is "on your route".
    /// </summary>
    public static SaidReason Traffic(AircraftState aircraft, AirportGroundLayout layout, bool hasRoute)
    {
        TrafficOnRoute seen = Seen(aircraft, layout, hasRoute);
        string? taxiway = seen.Taxiway;
        string named = (TrafficName.Of(aircraft) is { } name) ? $"traffic {name.Coded}" : "traffic";
        string moving = hasRoute ? $" taxiing {Direction(aircraft.TrueHeading)}" : "";
        return SaidReason.Of($"{named}{moving} on {taxiway ?? "your route"}", seen);
    }

    /// <summary>
    /// The traffic as it is seen: its name, and for one that is <paramref name="taxiing"/> the direction it moves in and the taxiway
    /// nearest it; for one that is not, no direction and the taxiway <see cref="Taxiway"/> gives.
    /// </summary>
    public static TrafficOnRoute Seen(AircraftState aircraft, AirportGroundLayout layout, bool taxiing)
    {
        // One that taxies may be leaving the ramp, so the nearest taxiway still says where to look for it.
        string? taxiway = taxiing ? layout.FindNearestTaxiEdge(aircraft.Position)?.Edge.TaxiwayName : Taxiway(aircraft, layout);
        CompassPoint? way = taxiing ? Compass.Nearest(aircraft.TrueHeading.Degrees) : null;
        return new TrafficOnRoute(Called(aircraft), way, taxiway);
    }

    /// <summary>
    /// What the words name the aircraft by: its airline, else its type (<see cref="AirlinerModelNames.TypeWords"/>), with its weight
    /// class; no name when nothing names them.
    /// </summary>
    private static Traffic Called(AircraftState aircraft)
    {
        string? airline = ScenarioFleetRealism.AirlineOf(aircraft.Callsign);
        (string Written, string Spoken)? words =
            ((airline is null) ? null : TrafficName.AirlineWords(airline))
            ?? AirlinerModelNames.TypeWords(ScenarioFleetRealism.BaseType(aircraft.AircraftType));
        return new Traffic(TrafficName.NameFrom(words), TrafficName.WakeOf(aircraft.AircraftType));
    }
}

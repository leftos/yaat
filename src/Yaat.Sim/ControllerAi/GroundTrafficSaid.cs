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

    /// <summary>The name of the taxi edge nearest the aircraft; null when the layout has none.</summary>
    public static string? Taxiway(AircraftState aircraft, AirportGroundLayout layout) =>
        layout.FindNearestTaxiEdge(aircraft.Position)?.Edge.TaxiwayName;

    /// <summary>
    /// The traffic as a standby gives it: <c>traffic SWA taxiing southeast on W</c> for one with a route, <c>traffic SWA on W</c>
    /// for one that stands with none; in words, "traffic southwest taxiing southeast on whiskey".
    /// </summary>
    public static SaidReason Traffic(AircraftState aircraft, AirportGroundLayout layout, bool hasRoute)
    {
        string? taxiway = Taxiway(aircraft, layout);
        CompassPoint? taxiing = hasRoute ? Compass.Nearest(aircraft.TrueHeading.Degrees) : null;
        string named = (TrafficName.Of(aircraft) is { } name) ? $"traffic {name.Coded}" : "traffic";
        string moving = hasRoute ? $" taxiing {Direction(aircraft.TrueHeading)}" : "";
        return SaidReason.Of($"{named}{moving} on {taxiway ?? "your route"}", new TrafficOnRoute(Called(aircraft), taxiing, taxiway));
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

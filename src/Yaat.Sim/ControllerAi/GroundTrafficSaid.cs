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
    /// <summary>What an aircraft with no airline callsign and no type is called.</summary>
    private static readonly SaidReason Unnamed = SaidReason.Plain("traffic");

    private static readonly string[] CompassPoints = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];

    /// <summary>The nearest of the eight compass points to <paramref name="heading"/>, in words.</summary>
    public static string Direction(TrueHeading heading) => CompassPoints[(int)Math.Round(heading.Degrees / 45.0) % CompassPoints.Length];

    /// <summary>The name of the taxi edge nearest the aircraft; null when the layout has none.</summary>
    public static string? Taxiway(AircraftState aircraft, AirportGroundLayout layout) =>
        layout.FindNearestTaxiEdge(aircraft.Position)?.Edge.TaxiwayName;

    /// <summary>
    /// The traffic as a standby gives it: <c>traffic SWA taxiing southeast on W</c> for one with a route, <c>traffic SWA on W</c>
    /// for one that stands with none; in words, "traffic southwest taxiing southeast on whiskey".
    /// </summary>
    public static SaidReason Traffic(AircraftState aircraft, AirportGroundLayout layout, bool hasRoute)
    {
        SaidReason where =
            (Taxiway(aircraft, layout) is { } taxiway) ? SaidReason.Plain(" on ") + SaidReason.Taxiway(taxiway) : SaidReason.Plain(" on your route");
        var moving = SaidReason.Plain(hasRoute ? $" taxiing {Direction(aircraft.TrueHeading)}" : "");
        return Called(aircraft) + moving + where;
    }

    /// <summary>
    /// "traffic" and the aircraft's <see cref="TrafficName"/>, coded in the command's text; in words its airline, else its type
    /// (<see cref="AirlinerModelNames.TypeWords"/>), with its weight class. "traffic" alone when it has neither an airline nor a type,
    /// and in words also when nothing names them.
    /// </summary>
    private static SaidReason Called(AircraftState aircraft)
    {
        if (TrafficName.Of(aircraft) is not { } name)
        {
            return Unnamed;
        }

        string? airline = ScenarioFleetRealism.AirlineOf(aircraft.Callsign);
        (string Written, string Spoken)? words =
            ((airline is null) ? null : TrafficName.AirlineWords(airline))
            ?? AirlinerModelNames.TypeWords(ScenarioFleetRealism.BaseType(aircraft.AircraftType));
        if (words is not { } said)
        {
            return Unnamed with { Coded = $"{Unnamed.Coded} {name.Coded}" };
        }

        string suffix = TrafficName.WakeSuffix(aircraft.AircraftType);
        return Unnamed + new SaidReason($" {name.Coded}", $" {said.Written}{suffix}", $" {said.Spoken}{suffix}");
    }
}

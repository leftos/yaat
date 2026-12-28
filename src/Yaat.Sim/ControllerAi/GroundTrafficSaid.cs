using Yaat.Sim.Authoring;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.ControllerAi;

/// <summary>
/// How AI Ground names other traffic to a crew: by operator or type, never both, with its weight class when heavy or super, the
/// compass direction it moves in and the taxiway it is on.
/// </summary>
internal static class GroundTrafficSaid
{
    /// <summary>What an aircraft with no airline callsign and no type is called.</summary>
    private const string Unnamed = "traffic";

    private static readonly string[] CompassPoints = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];

    /// <summary>
    /// The aircraft's airline code, or its base type for a non-airline callsign, then "heavy" or "super" by its wake class;
    /// "traffic" when it has neither an airline nor a type.
    /// </summary>
    public static string Name(AircraftState aircraft)
    {
        string name = ScenarioFleetRealism.AirlineOf(aircraft.Callsign) ?? ScenarioFleetRealism.BaseType(aircraft.AircraftType);
        if (name.Length == 0)
        {
            return Unnamed;
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        return WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category) switch
        {
            WakeTurbulenceData.WakeClass.Heavy => $"{name} heavy",
            WakeTurbulenceData.WakeClass.Super => $"{name} super",
            _ => name,
        };
    }

    /// <summary>The nearest of the eight compass points to <paramref name="heading"/>, in words.</summary>
    public static string Direction(TrueHeading heading) => CompassPoints[(int)Math.Round(heading.Degrees / 45.0) % CompassPoints.Length];

    /// <summary>The name of the taxi edge nearest the aircraft; null when the layout has none.</summary>
    public static string? Taxiway(AircraftState aircraft, AirportGroundLayout layout) =>
        layout.FindNearestTaxiEdge(aircraft.Position)?.Edge.TaxiwayName;

    /// <summary>
    /// The traffic as a standby gives it: <c>traffic SWA taxiing southeast on W</c> for one with a route, <c>traffic SWA on W</c>
    /// for one that stands with none.
    /// </summary>
    public static string Traffic(AircraftState aircraft, AirportGroundLayout layout, bool hasRoute)
    {
        string name = Name(aircraft);
        string called = (name == Unnamed) ? Unnamed : $"{Unnamed} {name}";
        string where = (Taxiway(aircraft, layout) is { } taxiway) ? $"on {taxiway}" : "on your route";
        return hasRoute ? $"{called} taxiing {Direction(aircraft.TrueHeading)} {where}" : $"{called} {where}";
    }
}

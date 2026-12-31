using Yaat.Sim.Phases;

namespace Yaat.Sim;

/// <summary>
/// The wind a pilot adds to the approach speed for: the mean and gust a report gives, never the wind blended at the threshold nor
/// the gust of the moment.
/// </summary>
/// <param name="DirectionDeg">
/// Where the mean wind comes from, in the weather's own frame: true where <see cref="WeatherProfile.WindDirectionsAreTrue"/>, else
/// the layer's number as it stands. Without meaning where <paramref name="Variable"/>.
/// </param>
/// <param name="SpeedKts">The mean speed.</param>
/// <param name="GustExcessKts">
/// The reported gust over the mean, 0 without a G group. Never the resolved amplitude of <see cref="WindVariation"/>, which makes a
/// gust out of a direction spread and caps it: a pilot has only the report.
/// </param>
/// <param name="Variable">A variable (VRB) wind, which has no headwind part.</param>
public readonly record struct LandingWind(double DirectionDeg, double SpeedKts, double GustExcessKts, bool Variable)
{
    /// <summary>No wind.</summary>
    public static readonly LandingWind Calm = new(0, 0, 0, false);

    /// <summary>The wind of a report or an authored layer, whose gust is the peak speed.</summary>
    public static LandingWind Of(double directionDeg, double speedKts, double? gustKts, bool variable) =>
        new(directionDeg, speedKts, Math.Max(0, (gustKts ?? speedKts) - speedKts), variable);

    /// <summary><see cref="WeatherProfile.LandingWindFor"/>, calm without weather.</summary>
    public static LandingWind At(WeatherProfile? weather, string? airportId, LatLon position) => weather?.LandingWindFor(airportId, position) ?? Calm;

    /// <summary>The wind for a landing on <paramref name="runway"/>.</summary>
    public static LandingWind At(WeatherProfile? weather, RunwayInfo runway) =>
        At(weather, runway.AirportId, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));

    /// <summary>The wind for a landing on the assigned runway, whose landing threshold the phase holds as <paramref name="threshold"/>.</summary>
    public static LandingWind For(PhaseContext ctx, LatLon threshold) => At(ctx.Weather, ctx.Aircraft.Phases?.AssignedRunway?.AirportId, threshold);

    /// <summary>The wind for a landing on the assigned runway, or, with none assigned, the one reported nearest the aircraft.</summary>
    public static LandingWind For(PhaseContext ctx) =>
        ctx.Aircraft.Phases?.AssignedRunway is { } runway ? At(ctx.Weather, runway) : At(ctx.Weather, null, ctx.Aircraft.Position);
}

using Yaat.Sim;

namespace Yaat.Client.ViewModels;

/// <summary>
/// A drawn waypoint on a radar route overlay. <see cref="ResolvedName"/> is empty for synthetic
/// arc-densification vertices — those draw as bare polyline points (no diamond, label, or
/// restriction). <see cref="RestrictionTokens"/> holds the crossing altitude/speed label lines for
/// a fix that carries one, each line its tokens left to right, a latent token drawn dimmed (null
/// when unrestricted, in route-drawing mode, or when the server sent no tokens).
/// </summary>
public record DrawnWaypoint(
    string ResolvedName,
    double Lat,
    double Lon,
    IReadOnlyList<IReadOnlyList<NavRouteRestrictionToken>>? RestrictionTokens = null
);

/// <summary>
/// The aircraft's own turn onto a <see cref="VectorTail"/>'s heading, as the server reports it: the present true heading the
/// turn starts from, the ground speed and turn rate that size its radius, and the side the sim turns (+1 right, -1 left).
/// </summary>
public record VectorTailTurn(double HeadingTrue, double GroundSpeedKts, int Side, double RateDegPerSec);

/// <summary>
/// A heading-vector arrow segment drawn from <see cref="FromLat"/>/<see cref="FromLon"/> on
/// <see cref="HeadingMag"/> (magnetic) for <see cref="LengthNm"/> nautical miles, after the aircraft's turn onto it when
/// <see cref="Turn"/> is set (null: the arrow alone).
/// </summary>
public record VectorTail(double FromLat, double FromLon, double HeadingMag, double LengthNm, VectorTailTurn? Turn);

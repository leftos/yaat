namespace Yaat.Client.Services;

/// <summary>A node of the ground layout's taxi graph.</summary>
/// <param name="Id">Its number.</param>
/// <param name="Latitude">Its latitude, degrees.</param>
/// <param name="Longitude">Its longitude, degrees.</param>
/// <param name="Type">Its <see cref="Yaat.Sim.Data.Airport.GroundNodeType"/>, by name.</param>
/// <param name="Name">The name of a stand, helipad or spot, else null.</param>
/// <param name="Heading">The true heading a stand is parked on, degrees, else null.</param>
/// <param name="RunwayId">The runway a hold-short node protects, else null.</param>
/// <param name="IsShortBar">
/// Whether a hold-short node is a short bar inside its runway's holding distance (true) or the runway's hold line (false), as
/// the server's layout has it (<see cref="Yaat.Sim.Data.Airport.GroundNode.IsShortBar"/>): a bar on painted marking is the hold
/// line whatever its distance. Null on any other node, and from an older server.
/// </param>
public record GroundNodeDto(
    int Id,
    double Latitude,
    double Longitude,
    string Type,
    string? Name,
    double? Heading,
    string? RunwayId,
    bool? IsShortBar
);

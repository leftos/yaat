namespace Yaat.Client.Services;

/// <summary>
/// What the client asks for when it opens a live-traffic session: the ARTCC and its position to stand at, the airport to show,
/// and the traffic filter in <see cref="Yaat.Sim.LiveTraffic.LiveTrafficFilter"/> canonical form (null/empty = everything).
/// </summary>
public record LiveSessionRequestDto(
    string ArtccId,
    string PositionId,
    string PrimaryAirportId,
    int CeilingFt,
    DateTimeOffset? StartUtc,
    string? Filter
)
{
    /// <summary>The request for <paramref name="choice"/>, the picker's answer.</summary>
    public static LiveSessionRequestDto For(LiveSessionChoice choice) =>
        new(choice.ArtccId, choice.PositionId, choice.AirportId, choice.CeilingFt, choice.StartUtc, choice.Filter);
}

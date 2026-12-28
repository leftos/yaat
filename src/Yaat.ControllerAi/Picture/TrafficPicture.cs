namespace Yaat.ControllerAi.Picture;

/// <summary>
/// The traffic as the host sees it at one instant: all a controller knows when it decides. The host builds it before any
/// controller runs. Null means unknown or never; there is no infinity and no NaN.
/// </summary>
public sealed record TrafficPicture
{
    /// <summary>The instant the picture shows, on the host's clock.</summary>
    public required double NowSeconds { get; init; }

    /// <summary>Every aircraft, sorted by <see cref="AircraftPicture.Id"/>, ordinal, each once.</summary>
    public required IReadOnlyList<AircraftPicture> Aircraft { get; init; }

    /// <summary>The tower-cab positions, sorted by <see cref="PositionPicture.Id"/>, ordinal, each once.</summary>
    public required IReadOnlyList<PositionPicture> Positions { get; init; }

    /// <summary>The position with that id.</summary>
    /// <param name="positionId">The position's id.</param>
    /// <returns>The position.</returns>
    /// <exception cref="ArgumentException">The picture has no such position.</exception>
    internal PositionPicture PositionOf(string positionId) =>
        Positions.FirstOrDefault(position => string.Equals(position.Id, positionId, StringComparison.Ordinal))
        ?? throw new ArgumentException($"The picture has no position '{positionId}'; list every position that decides", nameof(positionId));
}

namespace Yaat.ControllerAi.Picture;

/// <summary>
/// The traffic as the host sees it at one instant: all a controller knows when it decides. The host builds it before any
/// controller runs. Null means unknown or never; there is no infinity and no NaN.
/// </summary>
public sealed record TrafficPicture
{
    /// <summary>The instant the picture shows, on the host's clock.</summary>
    public required double NowSeconds { get; init; }

    /// <summary>The longest time a pilot takes from being told something to acting on it.</summary>
    public double ReactionSeconds { get; init; }

    /// <summary>Every aircraft, sorted by <see cref="AircraftPicture.Id"/>, ordinal, each once.</summary>
    public required IReadOnlyList<AircraftPicture> Aircraft { get; init; }

    /// <summary>The tower-cab positions, sorted by <see cref="PositionPicture.Id"/>, ordinal, each once.</summary>
    public required IReadOnlyList<PositionPicture> Positions { get; init; }

    /// <summary>Each field with an aircraft on its surface, sorted by <see cref="FieldPicture.Id"/>, ordinal, each once.</summary>
    public required IReadOnlyList<FieldPicture> Fields { get; init; }

    /// <summary>The position with that id.</summary>
    /// <param name="positionId">The position's id.</param>
    /// <returns>The position.</returns>
    /// <exception cref="ArgumentException">The picture has no such position.</exception>
    internal PositionPicture PositionOf(string positionId) =>
        Positions.FirstOrDefault(position => string.Equals(position.Id, positionId, StringComparison.Ordinal))
        ?? throw new ArgumentException($"The picture has no position '{positionId}'; list every position that decides", nameof(positionId));

    /// <summary>The aircraft with that id.</summary>
    /// <param name="aircraftId">The aircraft's id.</param>
    /// <returns>The aircraft.</returns>
    /// <exception cref="ArgumentException">The picture has no such aircraft.</exception>
    internal AircraftPicture AircraftOf(string aircraftId) =>
        Aircraft.FirstOrDefault(aircraft => string.Equals(aircraft.Id, aircraftId, StringComparison.Ordinal))
        ?? throw new ArgumentException($"The picture has no aircraft '{aircraftId}'; list every aircraft asked about", nameof(aircraftId));

    /// <summary>The field with that id.</summary>
    /// <param name="fieldId">The field's id.</param>
    /// <returns>The field.</returns>
    /// <exception cref="ArgumentException">The picture has no such field.</exception>
    internal FieldPicture FieldOf(string fieldId) =>
        Fields.FirstOrDefault(field => string.Equals(field.Id, fieldId, StringComparison.Ordinal))
        ?? throw new ArgumentException($"The picture has no field '{fieldId}'; list every field an aircraft is on", nameof(fieldId));
}

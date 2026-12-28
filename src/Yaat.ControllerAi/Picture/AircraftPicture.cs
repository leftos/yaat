namespace Yaat.ControllerAi.Picture;

/// <summary>One aircraft of the picture.</summary>
public sealed record AircraftPicture
{
    /// <summary>Its stable id; ordinal order breaks ties.</summary>
    public required string Id { get; init; }

    public required AircraftKind Kind { get; init; }

    /// <summary>
    /// Its departure, while the tower's plan for it is to leave and it is airborne and the AI's to work; null for any other
    /// aircraft.
    /// </summary>
    public required DepartureOut? Departing { get; init; }

    /// <summary>The field whose surface it is on, as normalised by the host; null in the air, or when unknown.</summary>
    public required string? FieldId { get; init; }

    /// <summary>The AI position responsible for it; null when none is.</summary>
    public required string? ResponsiblePositionId { get; init; }

    public required Place Place { get; init; }

    /// <summary>The taxi route it is assigned; null in the air, or when it has none.</summary>
    public required FieldRoute? Route { get; init; }
}

/// <summary>What kind of aircraft and flight it is.</summary>
/// <param name="IsIfr">Filed under instrument flight rules.</param>
/// <param name="IsHelicopter">A helicopter.</param>
/// <param name="IsMilitaryTurbine">A military turboprop or turbojet other than a transport or cargo type (7110.65 §3-9-3.b.2).</param>
public sealed record AircraftKind(bool IsIfr, bool IsHelicopter, bool IsMilitaryTurbine);

/// <summary>An airborne departure and where it goes next.</summary>
/// <param name="FieldId">The field it left, as normalised by the host.</param>
/// <param name="RunwayEnd">The runway end it left from.</param>
/// <param name="ClearOfRunwayNm">Its distance from the runway's threshold-to-end segment.</param>
/// <param name="AtTransferPoint">It has reached the point where the tower transfers it.</param>
/// <param name="HeightAboveRunwayFt">Its height above the runway.</param>
/// <param name="NextPosition">The position that works it next, by the name the pilot is told; null when none is known.</param>
/// <param name="NextPositionWhy">Which source named that position, for the developer.</param>
/// <param name="AlreadyWithNext">The pilot already talks to a radar position.</param>
public sealed record DepartureOut(
    string FieldId,
    string RunwayEnd,
    double ClearOfRunwayNm,
    bool AtTransferPoint,
    double HeightAboveRunwayFt,
    string? NextPosition,
    string? NextPositionWhy,
    bool AlreadyWithNext
);

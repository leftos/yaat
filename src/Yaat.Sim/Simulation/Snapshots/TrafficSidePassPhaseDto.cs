namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// A <see cref="Phases.TrafficSidePassPhase"/> under way, with the course it goes back to (<see cref="Phases.InterruptedCourse"/>).
/// </summary>
public sealed class TrafficSidePassPhaseDto : PhaseDto
{
    public required string TargetCallsign { get; init; }

    /// <summary>The <see cref="Phases.WingSide"/> the traffic is kept off, as its number.</summary>
    public required int Side { get; init; }
    public required int OffsetDeg { get; init; }
    public required double SecondsSinceJudged { get; init; }
    public required double FromLat { get; init; }
    public required double FromLon { get; init; }
    public required List<NavigationTargetDto> Route { get; init; }
    public NavigationTargetDto? Destination { get; init; }
    public required double CourseTrueDeg { get; init; }

    /// <summary>The magnetic heading the controller gave, degrees; null when the aircraft had none.</summary>
    public double? HeadingDeg { get; init; }
    public int? TurnDirection { get; init; }

    /// <summary>How many fixes of <see cref="Route"/>, and the destination after them, the aircraft has passed.</summary>
    public required int PassedFixes { get; init; }

    /// <summary>The true heading held since sight of the traffic was lost, degrees; null while it was not.</summary>
    public double? HeldHeadingDeg { get; init; }
}

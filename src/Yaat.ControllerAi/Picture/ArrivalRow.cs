namespace Yaat.ControllerAi.Picture;

/// <summary>
/// One arrival to the end of the runway in use. A null time or distance could not be measured, and says nothing of how far out it is.
/// </summary>
/// <param name="AircraftId">The arrival.</param>
/// <param name="Category">Its same-runway separation category.</param>
/// <param name="EarliestSeconds">The least time it needs to the landing threshold.</param>
/// <param name="DistanceNm">The path it has left to the landing threshold; zero past it.</param>
public sealed record ArrivalRow(string AircraftId, RunwayCategory Category, double? EarliestSeconds, double? DistanceNm);

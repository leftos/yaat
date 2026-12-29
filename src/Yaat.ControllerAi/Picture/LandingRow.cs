namespace Yaat.ControllerAi.Picture;

/// <summary>The arrival judged for a landing clearance. A null time or distance could not be measured, and closes the gate.</summary>
/// <param name="AircraftId">The arrival.</param>
/// <param name="Category">Its same-runway separation category.</param>
/// <param name="SecondsToThreshold">Seconds to the landing threshold at its present ground speed.</param>
/// <param name="DistanceNm">The path it has left to the landing threshold.</param>
public sealed record LandingRow(string AircraftId, RunwayCategory Category, double? SecondsToThreshold, double? DistanceNm);

using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>A <see cref="Yaat.Sim.LastRunwayUse"/>.</summary>
public sealed class LastRunwayUseDto
{
    public required string AirportId { get; init; }
    public required string Designator { get; init; }
    public double? RollStartedAtSeconds { get; init; }
    public double? AirborneAtSeconds { get; init; }

    /// <summary>Feet from the pavement end in use to where the takeoff roll began; left out of the JSON while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RollStartedAlongFt { get; init; }

    /// <summary>Feet from the pavement end in use to where the aircraft lifted off; left out of the JSON while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AirborneAlongFt { get; init; }

    /// <summary>Feet from the pavement end in use to where a touch-and-go or stop-and-go touched down; left out of the JSON while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TouchedDownAlongFt { get; init; }

    /// <summary>
    /// Where the aircraft gets to the runway, for a use still to come or broken off; left out of the JSON while null, for a use already made.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunwayUseToComeDto? ToCome { get; init; }
}

/// <summary>A <see cref="Yaat.Sim.RunwayUseToCome"/>.</summary>
public sealed class RunwayUseToComeDto
{
    public required double ThresholdLatitude { get; init; }
    public required double ThresholdLongitude { get; init; }
    public required double RunwayTrueHeadingDeg { get; init; }

    /// <summary>Whether the aircraft turned away short of the threshold; left out of the JSON while false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BrokenOff { get; init; }
}

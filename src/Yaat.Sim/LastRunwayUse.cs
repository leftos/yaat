using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// What an aircraft last did as a departure on a runway (7110.65 3-8-2, 3-9-6, 3-9-7), for the wake turbulence intervals behind
/// it: a takeoff, a touch-and-go, a stop-and-go, a low approach or a go-around. A new one replaces it, and a full-stop landing or
/// a rejected takeoff at rest clears it, as does a warp before it got airborne. Written through <see cref="GroundFrame"/>.
/// </summary>
/// <param name="AirportId">The airport of the runway.</param>
/// <param name="Designator">The end used, as <see cref="Phases.RunwayInfo.Designator"/>.</param>
/// <param name="RollStartedAtSeconds">
/// Scenario seconds at which a takeoff roll began; null for a use with no takeoff from a standstill at the runway's end.
/// </param>
/// <param name="AirborneAtSeconds">
/// Scenario seconds of the liftoff, or of the landing threshold crossing of a low approach or go-around; null until then.
/// </param>
/// <param name="RollStartedAlongFt">
/// Feet from the pavement end in use to where the takeoff roll began; null for a use with no takeoff roll and when unknown.
/// </param>
public sealed record LastRunwayUse(
    string AirportId,
    string Designator,
    double? RollStartedAtSeconds,
    double? AirborneAtSeconds,
    double? RollStartedAlongFt
)
{
    /// <summary>
    /// Feet from the pavement end in use, the end <see cref="RollStartedAlongFt"/> is measured from, to where the aircraft lifted off;
    /// null until then, for a low approach or go-around, and when unknown.
    /// </summary>
    public double? AirborneAlongFt { get; init; }

    /// <summary>
    /// Feet from the pavement end in use to where a touch-and-go or stop-and-go touched down; null for any other use and when unknown.
    /// </summary>
    public double? TouchedDownAlongFt { get; init; }

    /// <summary>The use as its snapshot DTO.</summary>
    public LastRunwayUseDto ToSnapshot() =>
        new()
        {
            AirportId = AirportId,
            Designator = Designator,
            RollStartedAtSeconds = RollStartedAtSeconds,
            AirborneAtSeconds = AirborneAtSeconds,
            RollStartedAlongFt = RollStartedAlongFt,
            AirborneAlongFt = AirborneAlongFt,
            TouchedDownAlongFt = TouchedDownAlongFt,
        };

    /// <summary>The use a snapshot DTO holds.</summary>
    public static LastRunwayUse FromSnapshot(LastRunwayUseDto dto) =>
        new(dto.AirportId, dto.Designator, dto.RollStartedAtSeconds, dto.AirborneAtSeconds, dto.RollStartedAlongFt)
        {
            AirborneAlongFt = dto.AirborneAlongFt,
            TouchedDownAlongFt = dto.TouchedDownAlongFt,
        };
}

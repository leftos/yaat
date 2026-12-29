using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim;

/// <summary>
/// What an aircraft last did as a departure on a runway (7110.65 3-8-2, 3-9-6, 3-9-7), for the wake turbulence intervals behind
/// it: a takeoff, a touch-and-go, a stop-and-go, a low approach or a go-around. A new one replaces it, and a full-stop landing or
/// a rejected takeoff at rest clears it, as does a warp before it got airborne. One still to come (<see cref="IsToCome"/>) is made when
/// the aircraft crosses the threshold, broken off (<see cref="IsBrokenOff"/>) when it turns away, and removed when it comes back to land
/// or never gets there. Written through <see cref="GroundFrame"/>.
/// </summary>
/// <param name="AirportId">The airport of the runway.</param>
/// <param name="Designator">The end used, as <see cref="Phases.RunwayInfo.Designator"/>.</param>
/// <param name="RollStartedAtSeconds">
/// Scenario seconds at which a takeoff roll began; null for a use with no takeoff from a standstill at the runway's end.
/// </param>
/// <param name="AirborneAtSeconds">
/// Scenario seconds of the liftoff, or of the landing threshold crossing of a low approach or go-around; null until then, but for a use
/// still to come or broken off (<see cref="ToCome"/>) the second the crossing is predicted for.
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
    /// <summary>Track difference from the runway heading at which a departure has turned to avert any conflict (7110.65 3-9-6.a).</summary>
    public const double TurnedAwayDeg = 30;

    /// <summary>The longest wake turbulence interval there is (7110.65 3-9-6.j.1, 3-9-7.a.3(a)).</summary>
    public const double LongestWakeSeconds = 240;

    /// <summary>
    /// Feet from the pavement end in use, the end <see cref="RollStartedAlongFt"/> is measured from, to where the aircraft lifted off;
    /// null until then, for a low approach or go-around, and when unknown.
    /// </summary>
    public double? AirborneAlongFt { get; init; }

    /// <summary>
    /// Feet from the pavement end in use to where a touch-and-go or stop-and-go touched down; null for any other use and when unknown.
    /// </summary>
    public double? TouchedDownAlongFt { get; init; }

    /// <summary>
    /// Set for a go-around or low approach that ended short of the landing threshold and has not crossed it: still to come
    /// (<see cref="IsToCome"/>) or broken off (<see cref="IsBrokenOff"/>). Null for a use already made.
    /// </summary>
    public RunwayUseToCome? ToCome { get; init; }

    /// <summary>Whether the use is still to come: the aircraft flies on toward the landing threshold.</summary>
    public bool IsToCome => ToCome is { BrokenOff: false };

    /// <summary>
    /// Whether the aircraft turned away short of the landing threshold, so that this was never a use of the runway: no wake, no departure
    /// over it and no opposite-direction traffic comes from it. It tells only that the aircraft flies out from that runway's final.
    /// </summary>
    public bool IsBrokenOff => ToCome is { BrokenOff: true };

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
            ToCome = ToCome?.ToSnapshot(),
        };

    /// <summary>The use a snapshot DTO holds.</summary>
    public static LastRunwayUse FromSnapshot(LastRunwayUseDto dto) =>
        new(dto.AirportId, dto.Designator, dto.RollStartedAtSeconds, dto.AirborneAtSeconds, dto.RollStartedAlongFt)
        {
            AirborneAlongFt = dto.AirborneAlongFt,
            TouchedDownAlongFt = dto.TouchedDownAlongFt,
            ToCome = dto.ToCome is null ? null : RunwayUseToCome.FromSnapshot(dto.ToCome),
        };
}

/// <summary>Where an aircraft gets to its runway, for a use still to come or broken off (<see cref="LastRunwayUse.ToCome"/>).</summary>
/// <param name="Threshold">The landing threshold it flies to.</param>
/// <param name="RunwayHeading">The true heading of the runway, from the end used.</param>
public sealed record RunwayUseToCome(LatLon Threshold, TrueHeading RunwayHeading)
{
    /// <summary>The aircraft has turned away short of the threshold (<see cref="LastRunwayUse.IsBrokenOff"/>).</summary>
    public bool BrokenOff { get; init; }

    /// <summary>This as its snapshot DTO.</summary>
    public RunwayUseToComeDto ToSnapshot() =>
        new()
        {
            ThresholdLatitude = Threshold.Lat,
            ThresholdLongitude = Threshold.Lon,
            RunwayTrueHeadingDeg = RunwayHeading.Degrees,
            BrokenOff = BrokenOff,
        };

    /// <summary>What a snapshot DTO holds.</summary>
    public static RunwayUseToCome FromSnapshot(RunwayUseToComeDto dto) =>
        new(new LatLon(dto.ThresholdLatitude, dto.ThresholdLongitude), new TrueHeading(dto.RunwayTrueHeadingDeg)) { BrokenOff = dto.BrokenOff };
}

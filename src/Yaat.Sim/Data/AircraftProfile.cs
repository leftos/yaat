using System.Text.Json.Serialization;

namespace Yaat.Sim.Data;

/// <summary>
/// Per-type aircraft performance profile from AircraftProfiles.json.
/// Speed fields may contain Mach numbers (values &lt; 1.0) for high-altitude entries.
/// Zero values in altitude-banded fields mean the aircraft cannot reach that altitude.
/// </summary>
public sealed record AircraftProfile
{
    [JsonPropertyName("typeCode")]
    public required string TypeCode { get; init; }

    [JsonPropertyName("manufacturer")]
    public string Manufacturer { get; init; } = "";

    [JsonPropertyName("model")]
    public string Model { get; init; } = "";

    [JsonPropertyName("isProp")]
    public bool IsProp { get; init; }

    [JsonPropertyName("isHelo")]
    public bool IsHelo { get; init; }

    [JsonPropertyName("isHeavy")]
    public bool IsHeavy { get; init; }

    [JsonPropertyName("isSpeedLimitWaived")]
    public bool IsSpeedLimitWaived { get; init; }

    [JsonPropertyName("airborneAccelRate")]
    public double AirborneAccelRate { get; init; }

    [JsonPropertyName("airborneDecelRate")]
    public double AirborneDecelRate { get; init; }

    /// <summary>
    /// Steady takeoff-roll acceleration (kt/s) for this type, when the data source has one. Null
    /// means the category value (<see cref="CategoryPerformance.GroundAccelRate"/>) applies — the
    /// source database has no such field, so only hand-checked types carry a value.
    /// </summary>
    [JsonPropertyName("groundAccelRate")]
    public double? GroundAccelRate { get; init; }

    /// <summary>
    /// Seconds a static-start type holds on the centreline with the brakes set, running its engines up, before it releases
    /// them (the afterburning fighters). Null for every other type: it starts its roll as soon as it is cleared. A type
    /// makes a static start exactly when this is set.
    /// </summary>
    [JsonPropertyName("staticRunUpSeconds")]
    public double? StaticRunUpSeconds { get; init; }

    /// <summary>
    /// Acceleration (kt/s) of a static-start type at brake release, in place of the category's idle-roll rate. Null means
    /// the category value (<see cref="CategoryPerformance.GroundAccelIdleRate"/>).
    /// </summary>
    [JsonPropertyName("staticReleaseAccelRate")]
    public double? StaticReleaseAccelRate { get; init; }

    /// <summary>
    /// Seconds a static-start type takes from brake release to its steady rate, in place of the category's spool time. Null
    /// means the category value (<see cref="CategoryPerformance.GroundAccelSpoolSeconds"/>).
    /// </summary>
    [JsonPropertyName("staticSpoolSeconds")]
    public double? StaticSpoolSeconds { get; init; }

    [JsonPropertyName("takeoffDistance")]
    public double TakeoffDistance { get; init; }

    [JsonPropertyName("rotateSpeed")]
    public double RotateSpeed { get; init; }

    [JsonPropertyName("climbSpeedInitial")]
    public double ClimbSpeedInitial { get; init; }

    [JsonPropertyName("climbSpeedFl150")]
    public double ClimbSpeedFl150 { get; init; }

    [JsonPropertyName("climbSpeedFl240")]
    public double ClimbSpeedFl240 { get; init; }

    /// <summary>Climb speed above FL240. Often a Mach number (e.g. 0.78).</summary>
    [JsonPropertyName("climbSpeedFinal")]
    public double ClimbSpeedFinal { get; init; }

    [JsonPropertyName("climbRateInitial")]
    public double ClimbRateInitial { get; init; }

    [JsonPropertyName("climbRateFl150")]
    public double ClimbRateFl150 { get; init; }

    [JsonPropertyName("climbRateFl240")]
    public double ClimbRateFl240 { get; init; }

    [JsonPropertyName("climbRateFinal")]
    public double ClimbRateFinal { get; init; }

    /// <summary>Cruise speed: TAS in knots (typical jet cruise ~460 KTAS), or Mach when &lt; 1.0.</summary>
    [JsonPropertyName("cruiseSpeed")]
    public double CruiseSpeed { get; init; }

    /// <summary>
    /// Reference altitude (ft MSL) at which <see cref="CruiseSpeed"/> was measured. Used to
    /// convert the stored TAS value to a constant cruise IAS via <c>TasToIas(cruiseSpeed, cruiseAltitude)</c>.
    /// Helicopters and ground vehicles use 0 (their values are already IAS-equivalent at sea level).
    /// </summary>
    [JsonPropertyName("cruiseAltitude")]
    public double CruiseAltitude { get; init; }

    [JsonPropertyName("ceiling")]
    public double Ceiling { get; init; }

    /// <summary>Descent speed at high altitude. Often a Mach number (e.g. 0.78).</summary>
    [JsonPropertyName("descentSpeedInitial")]
    public double DescentSpeedInitial { get; init; }

    [JsonPropertyName("descentSpeedFl100")]
    public double DescentSpeedFl100 { get; init; }

    [JsonPropertyName("initialApproachSpeed")]
    public double InitialApproachSpeed { get; init; }

    [JsonPropertyName("descentRateInitial")]
    public double DescentRateInitial { get; init; }

    [JsonPropertyName("descentRateFl100")]
    public double DescentRateFl100 { get; init; }

    [JsonPropertyName("descentRateApproach")]
    public double DescentRateApproach { get; init; }

    [JsonPropertyName("finalApproachSpeed")]
    public double FinalApproachSpeed { get; init; }

    [JsonPropertyName("landingSpeed")]
    public double LandingSpeed { get; init; }

    [JsonPropertyName("landingDistance")]
    public double LandingDistance { get; init; }

    [JsonPropertyName("patternSpeed")]
    public double PatternSpeed { get; init; }

    [JsonPropertyName("holdingSpeed")]
    public double HoldingSpeed { get; init; }

    [JsonPropertyName("length")]
    public double Length { get; init; }

    /// <summary>Override for standard turn rate (deg/sec). 0 means use category default.</summary>
    [JsonPropertyName("standardTurnRateOverride")]
    public double StandardTurnRateOverride { get; init; }
}

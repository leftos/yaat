namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>One entry of <see cref="AircraftLiveTrafficDto.History"/>.</summary>
public sealed class LiveTrafficHistoryPointDto
{
    public double ObservedAtSimSeconds { get; init; }
    public double Lat { get; init; }
    public double Lon { get; init; }
    public double AltitudeFt { get; init; }
    public double TrueTrackDeg { get; init; }
    public double GroundSpeedKts { get; init; }

    /// <summary>Source of the sample; null in snapshots written before the field existed, which read as the shadow's own source.</summary>
    public int? Source { get; init; }
}

/// <summary>
/// Snapshot form of <see cref="LiveTraffic.AircraftLiveTraffic"/>. Present only on shadow aircraft;
/// <see cref="AircraftSnapshotDto.LiveTraffic"/> is null for every other aircraft and for snapshots
/// written before the field existed.
/// </summary>
public sealed class AircraftLiveTrafficDto
{
    public int Source { get; init; }
    public double ObservedAtSimSeconds { get; init; }

    /// <summary>Sim second the sample was applied (delivery time); null in snapshots written before the field existed.</summary>
    public double? AppliedAtSimSeconds { get; init; }

    public double SecondsSinceSample { get; init; }

    /// <summary>Delivery silence at the snapshot (s); 0 in snapshots written before the field existed, as a restore read it then.</summary>
    public double DeliverySilenceSeconds { get; init; }

    public double SampleLat { get; init; }
    public double SampleLon { get; init; }
    public double SampleAltitude { get; init; }
    public double SampleGroundSpeed { get; init; }
    public double SampleTrueTrack { get; init; }
    public double SampleVerticalSpeed { get; init; }
    public double FloorAltitudeFt { get; init; }
    public List<LiveTrafficHistoryPointDto>? History { get; init; }
    public bool IsCoasting { get; init; }
    public bool SourceCoasting { get; init; }
    public double? AssignedAltitudeFt { get; init; }
    public double? InterimAltitudeFt { get; init; }
    public double? ClearedHeadingDeg { get; init; }
    public double? ClearedSpeedKts { get; init; }
    public string? ClearanceText { get; init; }
    public bool? AirborneHold { get; init; }
    public string? HoldFix { get; init; }
    public string? ExternalId { get; init; }
    public int? LastRunwayUse { get; init; }
    public bool LandedOnRunway { get; init; }

    /// <summary>The shadow was last seen in the air, by flag or by speed; false in snapshots written before the field existed.</summary>
    public bool CameFromTheAir { get; init; }

    public bool DepartedOnRunway { get; init; }
    public string? LatchedRunwayAirport { get; init; }
    public string? LatchedRunwayDesignator { get; init; }

    /// <summary>A controller amended the shadow's flight rules; false in snapshots written before the field existed.</summary>
    public bool FlightRulesAmended { get; init; }
}

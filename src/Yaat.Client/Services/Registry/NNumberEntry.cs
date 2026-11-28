using Yaat.Sim;

namespace Yaat.Client.Services.Registry;

/// <summary>One US-registered aircraft the N-number index can offer: its registration, ICAO type and where its owner is.</summary>
public sealed record NNumberEntry
{
    /// <summary>The callsign: "N" followed by the registry's N-NUMBER.</summary>
    public required string NNumber { get; init; }

    /// <summary>The ICAO type designator the registry make and model matched.</summary>
    public required string IcaoType { get; init; }

    /// <summary>Which aircraft data gave <see cref="IcaoType"/>: the FAA characteristics data, else the vNAS aircraft specs.</summary>
    public required RegistryTypeSource TypeSource { get; init; }

    /// <summary>The registry's TYPE-ACFT says rotorcraft.</summary>
    public required bool IsHelicopter { get; init; }

    public required string Manufacturer { get; init; }

    public required string Model { get; init; }

    public required string City { get; init; }

    public required string State { get; init; }

    /// <summary>The owner's five-digit ZIP code.</summary>
    public required string Zip { get; init; }

    /// <summary>The ZIP code's centroid: where the aircraft is "registered near".</summary>
    public required LatLon Centroid { get; init; }
}

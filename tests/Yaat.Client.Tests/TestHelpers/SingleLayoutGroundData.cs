using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Tests.TestHelpers;

/// <summary>Ground data holding exactly one airport layout, for an engine driven against the layout its test also reads.</summary>
internal sealed class SingleLayoutGroundData(AirportGroundLayout layout) : IAirportGroundData
{
    public AirportGroundLayout? GetLayout(string airportId) =>
        string.Equals(airportId.TrimStart('K'), layout.AirportId, StringComparison.OrdinalIgnoreCase) ? layout : null;

#pragma warning disable IDE0060 // IAirportGroundData member: this one-layout stub has no source GeoJSON for any airport.
    public string? GetSourceGeoJson(string airportId) => null;
#pragma warning restore IDE0060
}

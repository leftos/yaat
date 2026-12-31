using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;

namespace Yaat.SpeechSandbox;

/// <summary>
/// Loads an airport ground layout from a GeoJSON file on disk, parsed as <see cref="AirportLayoutDownloader"/> parses a download.
/// It lives in the sandbox, not under Yaat.Sim's <c>Data/Airport</c>, whose files key the precompute cache.
/// </summary>
public static class AirportLayoutFile
{
    /// <summary>
    /// Parses the airport's ground layout from <paramref name="geoJsonPath"/>, with the airport's stand lead-ins from the loaded
    /// navigation database's sidecars (none when no database is loaded). A missing file or a parse error propagates.
    /// </summary>
    /// <param name="geoJsonPath">The ATCTrainer-format GeoJSON file.</param>
    /// <param name="airportId">The airport, FAA or ICAO form ("OAK" or "KOAK").</param>
    /// <returns>The parsed layout.</returns>
    public static AirportGroundLayout Load(string geoJsonPath, string airportId)
    {
        string faaCode = AirportLayoutDownloader.ToFaaCode(airportId);
        AirportSidecarCatalog sidecars = NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty;
        return GeoJsonParser.Parse(
            faaCode.ToLowerInvariant(),
            File.ReadAllText(geoJsonPath),
            faaCode,
            new LayoutInputs(
                sidecars.GetStandLeadIns(faaCode),
                VideoMap: null,
                SpotEdges: sidecars.GetSpotEdges(faaCode),
                CornerFillets: sidecars.GetCornerFillets(faaCode),
                Helipads: sidecars.GetHelipads(faaCode)
            )
        );
    }
}

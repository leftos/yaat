using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport.Precompute;

/// <summary>
/// The hash of an airport's ground sidecars (<c>{ARTCCs}/{ARTCC}/Airports/*.json</c>), which the push targets depend on
/// through the movement-area classification, so a sidecar edit stales the push half of a precompute entry.
/// </summary>
public static class AirportSidecarHash
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirportSidecarHash");

    /// <summary>
    /// The SHA-256 of the airport's sidecars: each file whose inner <c>airportId</c> normalises
    /// (<see cref="NavigationDatabase.NormalizeAirport"/>) to the airport is SHA-256'd over its bytes; the lowercase hex
    /// hashes, ordered by the files' forward-slash paths relative to <paramref name="artccsBaseDir"/> (ordinal), are
    /// concatenated and that ASCII string is SHA-256'd again. With no matching file, the SHA-256 of the empty string. A file
    /// that is not JSON or names no airport is skipped with a warning, as the sidecar loader skips it.
    /// </summary>
    /// <param name="artccsBaseDir">The ARTCCs data directory.</param>
    /// <param name="airportId">The airport, with or without its K prefix.</param>
    /// <returns>The hash, lowercase hex.</returns>
    /// <exception cref="DirectoryNotFoundException"><paramref name="artccsBaseDir"/> does not exist.</exception>
    public static string For(string artccsBaseDir, string airportId)
    {
        if (!Directory.Exists(artccsBaseDir))
        {
            throw new DirectoryNotFoundException($"ARTCCs directory not found: {artccsBaseDir}");
        }

        var concatenated = new StringBuilder();
        foreach (string file in SidecarFilesOf(artccsBaseDir, airportId))
        {
            concatenated.Append(Sha256Hex(File.ReadAllBytes(file)));
        }

        return Sha256Hex(Encoding.ASCII.GetBytes(concatenated.ToString()));
    }

    /// <summary>
    /// The hash of the sidecar sections the layout build reads, the stand lead-ins, the spot-edge chains, the corner fillet
    /// overrides and the helipads: the airport's
    /// sidecars (the files <see cref="For"/> hashes) are loaded and their merged sections hashed by
    /// <see cref="OfLayoutSidecar"/>, so an edit to any of them stales the layout half of a precompute entry while any other
    /// sidecar edit leaves it current.
    /// </summary>
    /// <param name="artccsBaseDir">The ARTCCs data directory.</param>
    /// <param name="airportId">The airport, with or without its K prefix.</param>
    /// <returns>The hash, lowercase hex.</returns>
    /// <exception cref="DirectoryNotFoundException"><paramref name="artccsBaseDir"/> does not exist.</exception>
    public static string ForLayoutSidecar(string artccsBaseDir, string airportId)
    {
        if (!Directory.Exists(artccsBaseDir))
        {
            throw new DirectoryNotFoundException($"ARTCCs directory not found: {artccsBaseDir}");
        }

        // The load's warnings are dropped here: the sidecar catalog's own load reports them.
        var catalog = new AirportSidecarCatalog(AirportSidecarLoader.LoadFiles(SidecarFilesOf(artccsBaseDir, airportId)).Airports);
        return OfLayoutSidecar(
            catalog.GetStandLeadIns(airportId),
            catalog.GetSpotEdges(airportId),
            catalog.GetCornerFillets(airportId),
            catalog.GetHelipads(airportId)
        );
    }

    /// <summary>
    /// The SHA-256 of a canonical form of <paramref name="leadIns"/>, <paramref name="spotEdges"/>,
    /// <paramref name="cornerFillets"/> and <paramref name="helipads"/>: one line per lead-in, in order, of its stand, taxiway,
    /// latitude and longitude
    /// (round-trip invariant text), tab-separated; then, only when there are chains, a <c>spotEdges</c> line and per chain, in
    /// order, a <c>chain</c> line with its name followed by one tab-led line per point of its kind, spot, junction taxiways,
    /// taxiway, latitude and longitude (empty when absent); then, only when there are corner overrides, a
    /// <c>cornerFillets</c> line and one <c>corner</c> line per override with every field of it, each override's taxiway pair
    /// ordered (ordinal, then by bearing) with its bearings and tangents following, and the overrides sorted by apex latitude,
    /// apex longitude and that ordered pair; then, only when there are helipads, a <c>helipads</c> line and one line per name,
    /// upper-cased (invariant) and in ordinal order. Notes are left out, since they do not shape the layout. An airport without
    /// chains, corner overrides or helipads so hashes exactly as its lead-ins alone; none of the four gives the SHA-256 of the
    /// empty string.
    /// </summary>
    /// <param name="leadIns">An airport's stand lead-ins (<see cref="AirportSidecarCatalog.GetStandLeadIns"/>).</param>
    /// <param name="spotEdges">An airport's spot-edge chains (<see cref="AirportSidecarCatalog.GetSpotEdges"/>).</param>
    /// <param name="cornerFillets">An airport's per-corner fillet overrides (<see cref="AirportSidecarCatalog.GetCornerFillets"/>).</param>
    /// <param name="helipads">An airport's sidecar helipads (<see cref="AirportSidecarCatalog.GetHelipads"/>).</param>
    /// <returns>The hash, lowercase hex.</returns>
    public static string OfLayoutSidecar(
        IReadOnlyList<StandLeadIn> leadIns,
        IReadOnlyList<SpotEdgeChain> spotEdges,
        CornerFilletOverrides cornerFillets,
        IReadOnlyList<string> helipads
    )
    {
        var canonical = new StringBuilder();
        foreach (StandLeadIn leadIn in leadIns)
        {
            canonical.Append(CultureInfo.InvariantCulture, $"{leadIn.Stand}\t{leadIn.Taxiway}\t{leadIn.Point.Lat:R}\t{leadIn.Point.Lon:R}\n");
        }

        if (spotEdges.Count > 0)
        {
            canonical.Append("spotEdges\n");
            foreach (SpotEdgeChain chain in spotEdges)
            {
                AppendChain(canonical, chain);
            }
        }

        if (cornerFillets.Entries.Count > 0)
        {
            canonical.Append("cornerFillets\n");
            foreach (CornerFilletOverride corner in CanonicalCorners(cornerFillets))
            {
                AppendCorner(canonical, corner);
            }
        }

        AppendHelipads(canonical, helipads);
        return Sha256Hex(Encoding.UTF8.GetBytes(canonical.ToString()));
    }

    /// <summary>Appends a <c>helipads</c> line and one line per name, upper-cased and in ordinal order; nothing when there are none.</summary>
    private static void AppendHelipads(StringBuilder canonical, IReadOnlyList<string> helipads)
    {
        if (helipads.Count == 0)
        {
            return;
        }

        canonical.Append("helipads\n");
        foreach (string name in helipads.Select(n => n.ToUpperInvariant()).Order(StringComparer.Ordinal))
        {
            canonical.Append(name).Append('\n');
        }
    }

    /// <summary>
    /// The overrides, each with -0 read as 0 and its taxiway pair ordered, sorted by apex, pair and bearings and then by every
    /// edit field, so the order is total and any input order gives the same text.
    /// </summary>
    private static IEnumerable<CornerFilletOverride> CanonicalCorners(CornerFilletOverrides cornerFillets) =>
        cornerFillets
            .Entries.Select(corner => Oriented(WithoutNegativeZero(corner)))
            .OrderBy(corner => corner.ApexLat)
            .ThenBy(corner => corner.ApexLon)
            .ThenBy(corner => corner.TaxiwayA, StringComparer.Ordinal)
            .ThenBy(corner => corner.TaxiwayB, StringComparer.Ordinal)
            .ThenBy(corner => corner.BearingA)
            .ThenBy(corner => corner.BearingB)
            .ThenBy(corner => corner.Suppress)
            .ThenBy(corner => corner.RadiusFt)
            .ThenBy(corner => corner.Force)
            .ThenBy(corner => corner.TangentAFt)
            .ThenBy(corner => corner.TangentBFt);

    /// <summary>The override with every -0 replaced by 0, which formats differently but means the same.</summary>
    private static CornerFilletOverride WithoutNegativeZero(CornerFilletOverride corner) =>
        corner with
        {
            ApexLat = corner.ApexLat + 0.0,
            ApexLon = corner.ApexLon + 0.0,
            BearingA = corner.BearingA + 0.0,
            BearingB = corner.BearingB + 0.0,
            RadiusFt = corner.RadiusFt + 0.0,
            TangentAFt = corner.TangentAFt + 0.0,
            TangentBFt = corner.TangentBFt + 0.0,
        };

    /// <summary>The override with A the ordinal-lower taxiway (the lower bearing on a tie), its bearing and tangent following it.</summary>
    private static CornerFilletOverride Oriented(CornerFilletOverride corner)
    {
        int order = string.CompareOrdinal(corner.TaxiwayA, corner.TaxiwayB);
        bool swap = (order > 0) || ((order == 0) && (corner.BearingA > corner.BearingB));
        return swap
            ? corner with
            {
                TaxiwayA = corner.TaxiwayB,
                TaxiwayB = corner.TaxiwayA,
                BearingA = corner.BearingB,
                BearingB = corner.BearingA,
                TangentAFt = corner.TangentBFt,
                TangentBFt = corner.TangentAFt,
            }
            : corner;
    }

    private static void AppendCorner(StringBuilder canonical, CornerFilletOverride corner)
    {
        canonical.Append(
            CultureInfo.InvariantCulture,
            $"corner\t{corner.ApexLat:R}\t{corner.ApexLon:R}\t{corner.TaxiwayA}\t{corner.TaxiwayB}\t{corner.BearingA:R}\t{corner.BearingB:R}"
        );
        canonical.Append(
            CultureInfo.InvariantCulture,
            $"\t{corner.Suppress}\t{corner.RadiusFt:R}\t{corner.Force}\t{corner.TangentAFt:R}\t{corner.TangentBFt:R}\n"
        );
    }

    private static void AppendChain(StringBuilder canonical, SpotEdgeChain chain)
    {
        canonical.Append(CultureInfo.InvariantCulture, $"chain\t{chain.Name}\n");
        foreach (SpotEdgePoint point in chain.Path)
        {
            string lat = string.Empty;
            string lon = string.Empty;
            if (point.Position is { } position)
            {
                lat = position.Lat.ToString("R", CultureInfo.InvariantCulture);
                lon = position.Lon.ToString("R", CultureInfo.InvariantCulture);
            }

            canonical.Append(
                CultureInfo.InvariantCulture,
                $"\t{point.Kind}\t{point.Spot}\t{point.JunctionA}\t{point.JunctionB}\t{point.Taxiway}\t{lat}\t{lon}\n"
            );
        }
    }

    private static IEnumerable<string> SidecarFilesOf(string artccsBaseDir, string airportId)
    {
        string wanted = NavigationDatabase.NormalizeAirport(airportId);
        return AirportSidecarLoader
            .SidecarFilesInLoadOrder(artccsBaseDir)
            .Where(file => (SidecarAirport(file) is { } id) && (NavigationDatabase.NormalizeAirport(id) == wanted));
    }

    private static string? SidecarAirport(string file)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (!property.Name.Equals("airportId", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (property.Value.ValueKind == JsonValueKind.String)
                    {
                        return property.Value.GetString();
                    }

                    Log.SidecarHasAAirportIdNotA(file, property.Value.ValueKind);
                    return null;
                }
            }
        }
        catch (JsonException ex)
        {
            Log.SidecarIsNotValidJSONIt(ex, file);
            return null;
        }

        Log.SidecarNamesNoAirportIdItIs(file);
        return null;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}

internal static partial class AirportSidecarHashLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Sidecar {File} has a {Kind} airportId, not a string; it is left out of every airport's sidecar hash"
    )]
    internal static partial void SidecarHasAAirportIdNotA(this ILogger logger, string file, JsonValueKind kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sidecar {File} is not valid JSON; it is left out of its airport's sidecar hash")]
    internal static partial void SidecarIsNotValidJSONIt(this ILogger logger, Exception ex, string file);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sidecar {File} names no airportId; it is left out of every airport's sidecar hash")]
    internal static partial void SidecarNamesNoAirportIdItIs(this ILogger logger, string file);
}

using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;

namespace Yaat.Client.Services.Registry;

/// <summary>
/// The US-registered aircraft the FAA registry lists, each with the ICAO type its make and model match and the centroid of
/// its owner's ZIP code, queried by distance from an airport. A registration is dropped when its status is not a registered one, its owner is not in the US, its
/// make and model match no type in the FAA data or the aircraft specs, or its ZIP code has no centroid; each drop is counted.
/// </summary>
public sealed class NNumberIndex
{
    private static readonly ILogger Log = AppLog.CreateLogger<NNumberIndex>();

    /// <summary>
    /// The MASTER STATUS CODE values kept: an allow-list from the FAA releasable-database layout (ardata.pdf) of the codes
    /// under which an aircraft still holds or awaits a registration. V valid, M valid under a manufacturer's dealer
    /// certificate, T valid from a trainee, R registration pending, N non-citizen corporation flight-hour report not
    /// returned, A and S first and second triennial form mailed, 1 triennial form returned undeliverable, 8 second
    /// triennial mailing unanswered, 14 and 15 first and second re-registration notice, 24 third re-registration notice,
    /// 25, 26 and 28 first, second and third renewal notice. Every other code is dropped: cancelled, revoked, sale reported,
    /// reserved, assigned but not registered, and expired (13, 16, 27, 29).
    /// </summary>
    public static readonly IReadOnlySet<string> RegisteredStatusCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "V",
        "M",
        "T",
        "R",
        "N",
        "A",
        "S",
        "1",
        "8",
        "14",
        "15",
        "24",
        "25",
        "26",
        "28",
    };

    private NNumberIndex(List<NNumberEntry> entries, Tally tally)
    {
        Entries = entries;
        NotRegisteredCount = tally.NotRegistered;
        ForeignCount = tally.Foreign;
        UnmatchedCount = tally.Unmatched;
        NoCentroidCount = tally.NoCentroid;
    }

    /// <summary>Every registration the index kept.</summary>
    public IReadOnlyList<NNumberEntry> Entries { get; }

    /// <summary>Registrations dropped for a status not in <see cref="RegisteredStatusCodes"/>.</summary>
    public int NotRegisteredCount { get; }

    /// <summary>Registered aircraft dropped because the owner's COUNTRY is not US.</summary>
    public int ForeignCount { get; }

    /// <summary>Registrations dropped because their MFR MDL CODE has no ACFTREF row or their make and model match no type.</summary>
    public int UnmatchedCount { get; }

    /// <summary>Registrations with a type dropped because their ZIP code has no centroid.</summary>
    public int NoCentroidCount { get; }

    /// <summary>Build the index from the registry's MASTER and ACFTREF files and the GeoNames US postal codes.</summary>
    /// <exception cref="InvalidDataException">A registry file is empty or lacks a column the index reads.</exception>
    public static NNumberIndex Build(TextReader master, TextReader aircraftReference, TextReader zipCentroids, RegistryTypeMatch typeMatch)
    {
        IReadOnlyList<RegistryMasterRow> rows = RegistryParser.ReadMaster(master);
        IReadOnlyDictionary<string, RegistryAircraftReference> references = RegistryParser.ReadAircraftReference(aircraftReference);
        IReadOnlyDictionary<string, LatLon> centroids = RegistryParser.ReadZipCentroids(zipCentroids);

        var tally = new Tally(references, centroids, typeMatch);
        var entries = new List<NNumberEntry>(rows.Count);
        foreach (RegistryMasterRow row in rows)
        {
            if (tally.Admit(row) is { } entry)
            {
                entries.Add(entry);
            }
        }

        if ((tally.NoCentroid > 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("N-number index: {Count} registrations dropped because their ZIP code has no centroid", tally.NoCentroid);
        }

        return new NNumberIndex(entries, tally);
    }

    /// <summary>
    /// The entries within <paramref name="radiusNm"/> of <paramref name="airport"/> (great-circle distance to the ZIP code
    /// centroid), nearest first and by N-number on a tie, at most <paramref name="maxRows"/>. A type filter keeps only that
    /// exact ICAO designator (case-insensitive); a null or blank one keeps every type.
    /// </summary>
    /// <param name="excludeHelicopters">
    /// Drop rotorcraft (the registry's TYPE-ACFT 6).
    /// </param>
    public IReadOnlyList<NNumberEntry> Near(LatLon airport, double radiusNm, int maxRows, string? icaoTypeFilter, bool excludeHelicopters)
    {
        if (maxRows <= 0)
        {
            return [];
        }

        string? type = string.IsNullOrWhiteSpace(icaoTypeFilter) ? null : icaoTypeFilter.Trim();
        return
        [
            .. Entries
                .Where(e => !(excludeHelicopters && e.IsHelicopter))
                .Where(e => (type is null) || e.IcaoType.Equals(type, StringComparison.OrdinalIgnoreCase))
                .Select(e => (Entry: e, DistanceNm: GeoMath.DistanceNm(airport, e.Centroid)))
                .Where(x => x.DistanceNm <= radiusNm)
                .OrderBy(x => x.DistanceNm)
                .ThenBy(x => x.Entry.NNumber, StringComparer.Ordinal)
                .Take(maxRows)
                .Select(x => x.Entry),
        ];
    }

    /// <summary>Admits a MASTER row as an entry or counts why it is dropped.</summary>
    private sealed class Tally(
        IReadOnlyDictionary<string, RegistryAircraftReference> references,
        IReadOnlyDictionary<string, LatLon> centroids,
        RegistryTypeMatch typeMatch
    )
    {
        public int NotRegistered { get; private set; }

        public int Foreign { get; private set; }

        public int Unmatched { get; private set; }

        public int NoCentroid { get; private set; }

        public NNumberEntry? Admit(RegistryMasterRow row)
        {
            if (!RegisteredStatusCodes.Contains(row.StatusCode))
            {
                NotRegistered++;
                return null;
            }

            if (!row.Country.Equals("US", StringComparison.OrdinalIgnoreCase))
            {
                Foreign++;
                return null;
            }

            if (
                !references.TryGetValue(row.MfrMdlCode, out RegistryAircraftReference? aircraft)
                || (typeMatch.Match(aircraft.Manufacturer, aircraft.Model) is not { } type)
            )
            {
                Unmatched++;
                return null;
            }

            if (!centroids.TryGetValue(row.Zip5, out LatLon centroid))
            {
                NoCentroid++;
                return null;
            }

            return CreateEntry(row, aircraft, type, centroid);
        }

        private static NNumberEntry CreateEntry(
            RegistryMasterRow row,
            RegistryAircraftReference aircraft,
            RegistryTypeResult type,
            LatLon centroid
        ) =>
            new()
            {
                NNumber = "N" + row.RegistryNumber,
                IcaoType = type.Icao,
                TypeSource = type.Source,
                IsHelicopter = aircraft.IsHelicopter,
                Manufacturer = aircraft.Manufacturer,
                Model = aircraft.Model,
                City = row.City,
                State = row.State,
                Zip = row.Zip5,
                Centroid = centroid,
            };
    }
}

using System.Collections.Concurrent;

namespace Yaat.Sim.Data.Odps;

/// <summary>
/// The obstacle departure procedures of every airport with a <c>Data/ARTCCs/{ARTCC}/Odps/{FAAIDENT}.json</c> file, keyed by the
/// owning database's airport key, so the FAA ("MER") and ICAO ("KMER") ids both resolve. <see cref="OdpLoader.LoadAll"/> indexes
/// the file names; each airport's file is read on its first lookup, and its warnings join <see cref="Warnings"/> then.
/// </summary>
public sealed class OdpCatalog
{
    /// <summary>A catalog with no airports.</summary>
    public static OdpCatalog Empty { get; } = new(new Dictionary<string, string>(), [], NavigationDatabase.NormalizeAirport);

    private readonly IReadOnlyDictionary<string, string> _filesByKey;
    private readonly Func<string, string> _airportKey;
    private readonly ConcurrentDictionary<string, Lazy<OdpAirport?>> _airports = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _warnings;

    /// <summary>A catalog over <paramref name="filesByKey"/>, airport key to file path, with the warnings indexing them gave.</summary>
    internal OdpCatalog(IReadOnlyDictionary<string, string> filesByKey, IEnumerable<string> indexWarnings, Func<string, string> airportKey)
    {
        _filesByKey = filesByKey;
        _airportKey = airportKey;
        _warnings = [.. indexWarnings];
    }

    /// <summary>The airport key of every indexed file, in no particular order.</summary>
    public IReadOnlyCollection<string> AirportIds => [.. _filesByKey.Keys];

    /// <summary>The warnings so far: those indexing gave, then those of each airport file read since, in read order.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (_warnings)
            {
                return [.. _warnings];
            }
        }
    }

    /// <summary>
    /// The airport's obstacle departure procedure by FAA or ICAO id, read from its file on the first call. Null when the airport
    /// has no file or its file is not an obstacle departure file.
    /// </summary>
    public OdpAirport? For(string airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return null;
        }

        string key = _airportKey(airportId);
        if (!_filesByKey.TryGetValue(key, out string? path))
        {
            return null;
        }

        return _airports.GetOrAdd(key, _ => new Lazy<OdpAirport?>(() => Read(path))).Value;
    }

    private OdpAirport? Read(string path)
    {
        var warnings = new List<string>();
        OdpAirport? airport = OdpLoader.LoadFile(path, warnings);
        lock (_warnings)
        {
            _warnings.AddRange(warnings);
        }

        return airport;
    }
}

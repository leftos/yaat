using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Speech;

/// <summary>One airline of <c>airlines.tsv</c>.</summary>
/// <param name="Icao">The three-letter ICAO code, upper-cased.</param>
/// <param name="Telephony">The telephony designator, upper-cased.</param>
/// <param name="Name">The airline's name, empty when the file gives none.</param>
public sealed record AirlineRecord(string Icao, string Telephony, string Name);

/// <summary>One airline suggested for a gate area's airline field.</summary>
/// <param name="Icao">The three-letter ICAO code.</param>
/// <param name="Name">The airline's name, empty when <c>airlines.tsv</c> does not hold the code.</param>
/// <param name="ServesAirport">Whether YAAT's airline data has the airline serving the airport.</param>
public sealed record AirlineSuggestion(string Icao, string Name, bool ServesAirport)
{
    /// <summary>Gets the suggestion as listed: the code, two spaces and the name (<c>"ASA  Alaska Airlines"</c>), or the code alone.</summary>
    public string Label => Name.Length > 0 ? $"{Icao}  {Name}" : Icao;
}

/// <summary>
/// The airlines of <c>Speech/Data/airlines.tsv</c> (OpenFlights, ODbL 1.0) by ICAO code, with their names: the same file
/// <see cref="AirlineTelephony"/> reads, for the Airport Editor's airline suggestions. The first row of a code wins, as there.
/// </summary>
public static class AirlineDirectory
{
    private static readonly ILogger Log = SimLog.CreateLogger("AirlineDirectory");

    private static readonly Lazy<Data> _data = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets every airline in the file, in file order (by code).</summary>
    public static IReadOnlyList<AirlineRecord> All => _data.Value.Records;

    /// <summary>The name of the airline with the code, case-insensitive.</summary>
    /// <param name="icao">The three-letter ICAO code.</param>
    /// <param name="name">The name, or null when the file does not hold the code or gives no name.</param>
    /// <returns>True when a name was found.</returns>
    public static bool TryGetName(string? icao, [NotNullWhen(true)] out string? name)
    {
        name = null;
        if (string.IsNullOrWhiteSpace(icao) || !_data.Value.ByIcao.TryGetValue(icao.Trim(), out AirlineRecord? record) || (record.Name.Length == 0))
        {
            return false;
        }

        name = record.Name;
        return true;
    }

    /// <summary>Whether the file holds the code, case-insensitive.</summary>
    /// <param name="icao">The three-letter ICAO code.</param>
    /// <returns>True when held.</returns>
    public static bool Contains(string? icao) => (!string.IsNullOrWhiteSpace(icao)) && _data.Value.ByIcao.ContainsKey(icao.Trim());

    /// <summary>
    /// The airline suggestions for a gate area at the airport: the airlines YAAT's airline data has serving it
    /// (<see cref="AirportAirlines"/>), most arrivals first, then every other airline of the file by code.
    /// </summary>
    /// <param name="airportId">The airport, FAA or ICAO, or null.</param>
    /// <returns>The suggestions.</returns>
    public static IReadOnlyList<AirlineSuggestion> Suggestions(string? airportId)
    {
        List<string> served = AirportAirlines.TryGetAirlinesForAirport(airportId ?? "", out IReadOnlyList<AirportAirlineEntry>? entries)
            ? [.. entries.OrderByDescending(e => e.Arrivals).Select(e => e.Icao.Trim().ToUpperInvariant()).Distinct()]
            : [];
        var servedSet = new HashSet<string>(served, StringComparer.Ordinal);
        List<AirlineSuggestion> suggestions =
        [
            .. served.Select(code => new AirlineSuggestion(code, TryGetName(code, out string? name) ? name : "", true)),
        ];
        suggestions.AddRange(
            All.Where(r => !servedSet.Contains(r.Icao))
                .OrderBy(r => r.Icao, StringComparer.Ordinal)
                .Select(r => new AirlineSuggestion(r.Icao, r.Name, false))
        );
        return suggestions;
    }

    private static Data Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Speech", "Data", "airlines.tsv");
        var records = new List<AirlineRecord>();
        var byIcao = new Dictionary<string, AirlineRecord>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            Log.AirlinesTsvNotFoundAtThe(path);
            return new Data(records, byIcao);
        }

        foreach (string line in File.ReadLines(path))
        {
            if ((Parse(line) is { } record) && byIcao.TryAdd(record.Icao, record))
            {
                records.Add(record);
            }
        }

        return new Data(records, byIcao);
    }

    // A row: icao, callsign, name, country; null for a comment, a blank line or a row without a code and telephony.
    private static AirlineRecord? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
        {
            return null;
        }

        string[] fields = line.Split('\t');
        if (fields.Length < 2)
        {
            return null;
        }

        string icao = fields[0].Trim().ToUpperInvariant();
        string telephony = fields[1].Trim().ToUpperInvariant();
        string name = fields.Length > 2 ? fields[2].Trim() : "";
        return (icao.Length == 0) || (telephony.Length == 0) ? null : new AirlineRecord(icao, telephony, name);
    }

    private sealed record Data(IReadOnlyList<AirlineRecord> Records, IReadOnlyDictionary<string, AirlineRecord> ByIcao);
}

internal static partial class AirlineDirectoryLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "airlines.tsv not found at {Path}; the airline directory will be empty")]
    internal static partial void AirlinesTsvNotFoundAtThe(this ILogger logger, string path);
}

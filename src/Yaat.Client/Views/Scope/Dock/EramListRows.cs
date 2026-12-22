using System.Globalization;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Scope.Dock;

/// <summary>
/// The lines of ERAM's WX REPORT, ALTIM SET and CODE views, as CRC's ViewWeatherStationReport, ViewAltimeterSettings and
/// ViewBeaconCodeList draw them, read from the room's METARs: the station's FAA id padded to five, a space, the observation's
/// HHmm (empty when the METAR has no time), a space, then the report (the METAR after its station and time, cut at 240
/// characters) or the altimeter setting without its first digit; <c>-M-</c> in place of either, with no time, for a station the
/// room has no METAR for, and in place of the setting for a METAR with no inHg group. Stations list newest first.
/// </summary>
internal static class EramListRows
{
    /// <summary>What a list shows for a station whose report is missing.</summary>
    internal const string Missing = "-M-";

    // CRC cuts a report at 240 characters.
    private const int MaxReportLength = 240;

    /// <summary>The WX REPORT view's lines for <paramref name="stations"/> (oldest first, as requested).</summary>
    internal static IReadOnlyList<string> WeatherRows(IReadOnlyList<string> stations, IEnumerable<MetarEntry> metars)
    {
        MetarEntry[] held = [.. metars];
        return [.. stations.Reverse().Select(station => WeatherRow(station, MetarOf(held, station)))];
    }

    /// <summary>The ALTIM SET view's lines for <paramref name="stations"/> (oldest first, as requested).</summary>
    internal static IReadOnlyList<string> AltimeterRows(IReadOnlyList<string> stations, IEnumerable<MetarEntry> metars)
    {
        MetarEntry[] held = [.. metars];
        return [.. stations.Reverse().Select(station => AltimeterRow(station, MetarOf(held, station)))];
    }

    /// <summary>The CODE view's lines: each selected code with the period CRC marks a manually added code with.</summary>
    internal static IReadOnlyList<string> CodeRows(IReadOnlyList<string> codes) => [.. codes.Select(code => code + ".")];

    /// <summary>
    /// The raw METAR the room holds for <paramref name="station"/> (its ICAO id), or null when it holds none: matched on the
    /// entry's already parsed station id, in either case, as the ICAO id or its display form (OAK for KOAK).
    /// </summary>
    internal static string? MetarOf(IEnumerable<MetarEntry> metars, string station) =>
        metars.FirstOrDefault(m => IsStation(m.StationId, station))?.Raw;

    /// <summary>The id a list shows for <paramref name="station"/>: a US ICAO id without its K, as CRC shows the FAA id.</summary>
    internal static string DisplayId(string station) => ((station.Length == 4) && (station[0] is 'K' or 'k')) ? station[1..] : station;

    private static bool IsStation(string? id, string station) =>
        (id is not null)
        && (
            string.Equals(id, station, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, DisplayId(station), StringComparison.OrdinalIgnoreCase)
        );

    // The report: the METAR after its station and, when it has one, its observation time.
    private static string WeatherRow(string station, string? metar)
    {
        if (metar is null)
        {
            return Row(station, "", Missing);
        }

        string[] tokens = ReportTokens(metar);
        string time = TimeOf(tokens);
        string report = string.Join(' ', tokens.Skip((time.Length == 0) ? 1 : 2));
        return Row(station, time, report[..Math.Min(MaxReportLength, report.Length)]);
    }

    // The altimeter setting: the METAR's Annnn group without its first digit; -M- without one (an hPa-only Qnnnn included).
    private static string AltimeterRow(string station, string? metar)
    {
        if (metar is null)
        {
            return Row(station, "", Missing);
        }

        string[] tokens = ReportTokens(metar);
        string setting = (tokens.FirstOrDefault(IsAltimeterGroup) is { } group) ? group[2..] : Missing;
        return Row(station, TimeOf(tokens), setting);
    }

    private static string Row(string station, string time, string value) =>
        string.Create(CultureInfo.InvariantCulture, $"{DisplayId(station).PadRight(5)} {time} {value}");

    // The METAR's words from its station on, a leading METAR or SPECI dropped.
    private static string[] ReportTokens(string metar) =>
        [.. metar.Split(' ', StringSplitOptions.RemoveEmptyEntries).SkipWhile(token => token is "METAR" or "SPECI")];

    // The HHmm of the ddHHmmZ observation time after the station; empty when the METAR has none there.
    private static string TimeOf(string[] tokens) =>
        ((tokens.Length > 1) && (tokens[1].Length == 7) && (tokens[1][^1] == 'Z') && tokens[1][..6].All(char.IsAsciiDigit)) ? tokens[1][2..6] : "";

    // An inHg altimeter group: A then four digits.
    private static bool IsAltimeterGroup(string token) => (token.Length == 5) && (token[0] == 'A') && token[1..].All(char.IsAsciiDigit);
}

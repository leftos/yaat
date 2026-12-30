using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;

namespace Yaat.Client.Services;

/// <summary>
/// Fetches live METARs and Winds Aloft from aviationweather.gov and assembles
/// a <see cref="WeatherProfile"/> compatible with the existing weather pipeline.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Lives for the process; MainWindow.OnClosing does not dispose it, given the close path's freeze history."
)]
public sealed partial class LiveWeatherService
{
    private const string AwcBase = "https://aviationweather.gov/api/data";

    private static readonly ILogger Log = AppLog.CreateLogger<LiveWeatherService>();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Builds a WeatherProfile from live aviationweather.gov data.
    /// Returns null if both METAR and FD fetches fail.
    /// </summary>
    public async Task<WeatherProfile?> BuildLiveWeatherAsync(string artccId, IReadOnlyList<string> airportIds)
    {
        if (airportIds.Count == 0)
        {
            Log.NoAirportIDsProvidedForLive();
            return null;
        }

        // Fetch METARs and FD winds in parallel
        var icaoIds = airportIds.Select(MetarParser.ToIcao).ToList();
        Task<List<MetarJson>?> metarTask = FetchMetarsAsync(icaoIds);
        Task<List<StationWinds>?> fdTask = FetchWindsAloftAsync(artccId);

        await Task.WhenAll(metarTask, fdTask);

        List<MetarJson>? metars = metarTask.Result is { } fetched ? CurrentReports(fetched, DateTime.UtcNow) : null;
        List<StationWinds>? fdStations = fdTask.Result;

        if ((metars is null || metars.Count == 0) && (fdStations is null || fdStations.Count == 0))
        {
            Log.BothMETARAndFDFetchesFailed();
            return null;
        }

        return BuildProfile(artccId, metars, fdStations);
    }

    /// <summary>
    /// The live weather's profile from its two fetches, either of which may have failed (null) or come back empty. METAR text and
    /// FD winds are both true (AIM 7-1-28 and 7-1-5; ATIS and ASOS voice is magnetic, AIM 7-1-10), so the layers keep their
    /// directions and the profile is marked as holding true ones, and as one in which an aircraft near an airport flies that
    /// airport's own METAR wind rather than the averaged surface layer.
    /// </summary>
    public static WeatherProfile BuildProfile(string artccId, List<MetarJson>? metars, List<StationWinds>? fdStations)
    {
        // Build wind layers from FD data
        var windLayers = new List<WindLayer>();

        if (fdStations is { Count: > 0 })
        {
            windLayers.AddRange(BuildWindLayersFromFd(fdStations));
        }

        // Add surface wind from METARs
        if (metars is { Count: > 0 })
        {
            WindLayer? surfaceWind = BuildSurfaceWindLayer(metars);
            if (surfaceWind is not null)
            {
                windLayers.Insert(0, surfaceWind);
            }
        }

        // Assemble METAR strings
        var allMetarStrings = new List<string>();
        if (metars is not null)
        {
            allMetarStrings.AddRange(metars.Select(m => m.RawOb).Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        string timestamp = DateTime.UtcNow.ToString("HH:mm", CultureInfo.InvariantCulture);
        return new WeatherProfile
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            ArtccId = artccId,
            Name = $"Live Weather ({timestamp}Z)",
            WindLayers = windLayers,
            Metars = allMetarStrings,
            WindDirectionsAreTrue = true,
            StationSurfaceWinds = true,
        };
    }

    private async Task<List<MetarJson>?> FetchMetarsAsync(IReadOnlyList<string> icaoIds)
    {
        try
        {
            string ids = string.Join(",", icaoIds);
            string url = $"{AwcBase}/metar?ids={ids}&format=json";
            string json = await _http.GetStringAsync(url);
            return ParseMetars(json);
        }
        catch (Exception ex)
        {
            Log.FailedToFetchMETARs(ex);
            return null;
        }
    }

    /// <summary>
    /// Deserializes an aviationweather.gov METAR JSON array, skipping any element that
    /// fails to convert so one malformed station never discards the whole response.
    /// </summary>
    public static List<MetarJson>? ParseMetars(string json)
    {
        List<JsonElement>? elements = JsonSerializer.Deserialize<List<JsonElement>>(json, JsonOpts);
        if (elements is null)
        {
            return null;
        }

        var metars = new List<MetarJson>(elements.Count);
        foreach (JsonElement element in elements)
        {
            try
            {
                MetarJson? metar = element.Deserialize<MetarJson>(JsonOpts);
                if (metar is not null)
                {
                    metars.Add(metar);
                }
            }
            catch (JsonException ex)
            {
                Log.SkippingUnparseableMETARElement(ex, element.GetRawText());
            }
        }

        return metars;
    }

    /// <summary>
    /// The age past which a report says nothing about the wind now: a judgement, taken from no reference. Routine reports come
    /// hourly, so a station that is still reporting has a younger one.
    /// </summary>
    private static readonly TimeSpan MaxReportAge = TimeSpan.FromMinutes(90);

    /// <summary>
    /// The newest report of each station in <paramref name="metars"/>, in the order the stations first appear, without those more
    /// than 90 minutes old at <paramref name="fetchedAtUtc"/> by their own day-and-time group. A report without a readable time
    /// counts as older than any with one, but is kept when it is its station's only one; one without a readable station is kept.
    /// </summary>
    public static List<MetarJson> CurrentReports(IReadOnlyList<MetarJson> metars, DateTime fetchedAtUtc)
    {
        var kept = new List<MetarJson>();
        var held = new Dictionary<string, (int Index, DateTime ObservedUtc)>(StringComparer.OrdinalIgnoreCase);
        foreach (MetarJson metar in metars)
        {
            DateTime? observedUtc = ObservationTimeUtc(metar.RawOb, fetchedAtUtc);
            if ((fetchedAtUtc - observedUtc) > MaxReportAge)
            {
                Log.LeavingOutOldReport(metar.RawOb);
                continue;
            }

            DateTime orderedUtc = observedUtc ?? DateTime.MinValue;
            if ((MetarParser.Parse(metar.RawOb)?.StationId is not { } station) || held.TryAdd(station, (kept.Count, orderedUtc)))
            {
                kept.Add(metar);
            }
            else if (orderedUtc > held[station].ObservedUtc)
            {
                int index = held[station].Index;
                kept[index] = metar;
                held[station] = (index, orderedUtc);
            }
        }

        return kept;
    }

    /// <summary>
    /// When a report was observed. Its group gives the day of the month and the time alone, so the month is the latest that does
    /// not put it after the fetch, give or take a clock that runs ahead by no more than <see cref="MaxReportAge"/>. Null when the
    /// report has no such group or it names no real time.
    /// </summary>
    private static DateTime? ObservationTimeUtc(string? rawOb, DateTime fetchedAtUtc)
    {
        Match match = ObservationTimeRegex().Match(rawOb ?? "");
        if (!match.Success)
        {
            return null;
        }

        int day = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        int hour = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
        if ((day < 1) || (hour > 23) || (minute > 59))
        {
            return null;
        }

        // Two months back is enough for any day: of two months in a row, one has 31.
        var month = new DateTime(fetchedAtUtc.Year, fetchedAtUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int offset = 1; offset >= -2; offset--)
        {
            DateTime first = month.AddMonths(offset);
            DateTime observedUtc = first.AddDays(day - 1).AddHours(hour).AddMinutes(minute);
            if ((day <= DateTime.DaysInMonth(first.Year, first.Month)) && (observedUtc <= fetchedAtUtc + MaxReportAge))
            {
                return observedUtc;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\b(\d{2})(\d{2})(\d{2})Z\b")]
    private static partial Regex ObservationTimeRegex();

    private async Task<List<StationWinds>?> FetchWindsAloftAsync(string artccId)
    {
        string? region = FdRegionMapping.GetRegion(artccId);
        if (region is null)
        {
            Log.NoFDRegionMappingForARTCC(artccId);
            return null;
        }

        try
        {
            string url = $"{AwcBase}/windtemp?region={region}&level=low&fcst=06";
            string text = await _http.GetStringAsync(url);
            return WindsAloftParser.Parse(text);
        }
        catch (Exception ex)
        {
            Log.FailedToFetchWindsAloftFor(ex, region);
            return null;
        }
    }

    private static List<WindLayer> BuildWindLayersFromFd(List<StationWinds> stations)
    {
        // Collect all altitude levels present
        var allLevels = new HashSet<int>();
        foreach (StationWinds station in stations)
        {
            foreach (WindAtLevel wind in station.Winds)
            {
                allLevels.Add(wind.AltitudeFt);
            }
        }

        var layers = new List<WindLayer>();

        foreach (int level in allLevels.Order())
        {
            // Collect all non-light-variable reports at this level
            double sinSum = 0,
                cosSum = 0,
                speedSum = 0;
            int count = 0;

            foreach (StationWinds station in stations)
            {
                foreach (WindAtLevel wind in station.Winds)
                {
                    if (wind.AltitudeFt != level || wind.IsLightVariable)
                    {
                        continue;
                    }

                    double rad = wind.DirectionTrue * Math.PI / 180.0;
                    sinSum += Math.Sin(rad);
                    cosSum += Math.Cos(rad);
                    speedSum += wind.SpeedKts;
                    count++;
                }
            }

            if (count == 0)
            {
                // All reports were light/variable — add a calm layer
                layers.Add(
                    new WindLayer
                    {
                        Id = $"fd-{level}",
                        Altitude = level,
                        Direction = 0,
                        Speed = 0,
                    }
                );
                continue;
            }

            double avgDirection = Math.Atan2(sinSum / count, cosSum / count) * 180.0 / Math.PI;
            if (avgDirection < 0)
            {
                avgDirection += 360.0;
            }

            double avgSpeed = speedSum / count;

            layers.Add(
                new WindLayer
                {
                    Id = $"fd-{level}",
                    Altitude = level,
                    Direction = Math.Round(avgDirection, 1),
                    Speed = Math.Round(avgSpeed, 1),
                }
            );
        }

        return layers;
    }

    public static WindLayer? BuildSurfaceWindLayer(List<MetarJson> metars)
    {
        // Parse each station's raw METAR so VRB winds, gusts, and dddVddd spreads all
        // contribute — the JSON Wdir/Wspd fields are the fallback when the text is absent.
        // Directional stations vector-average; VRB stations contribute speed only (their
        // direction is undefined), and an all-VRB region produces a Variable layer.
        double sinSum = 0,
            cosSum = 0,
            speedSum = 0;
        int directionalCount = 0;
        int speedCount = 0;
        int vrbCount = 0;
        double gustSum = 0;
        int gustCount = 0;
        double halfSpreadSum = 0;
        int halfSpreadCount = 0;

        foreach (MetarJson m in metars)
        {
            MetarParser.ParsedMetar? parsed = string.IsNullOrWhiteSpace(m.RawOb) ? null : MetarParser.Parse(m.RawOb);
            int? dir = parsed?.WindDirectionDeg ?? m.Wdir;
            int? spd = parsed?.WindSpeedKts ?? m.Wspd;
            bool variable = parsed?.WindVariable ?? ((m.Wdir is null) && (m.Wspd is not null));

            if (spd is not { } speed)
            {
                continue;
            }

            if (variable)
            {
                if (speed > 0)
                {
                    speedSum += speed;
                    speedCount++;
                    vrbCount++;
                }
            }
            else if (dir is { } direction)
            {
                if (direction == 0 && speed == 0)
                {
                    continue;
                }

                double rad = direction * Math.PI / 180.0;
                sinSum += Math.Sin(rad);
                cosSum += Math.Cos(rad);
                speedSum += speed;
                speedCount++;
                directionalCount++;
            }
            else
            {
                continue;
            }

            if (parsed?.WindGustKts is { } gust && gust > speed)
            {
                gustSum += gust;
                gustCount++;
            }

            if (parsed is { WindVarFromDeg: { } varFrom, WindVarToDeg: { } varTo })
            {
                double arc = ((varTo - varFrom) + 360) % 360;
                if (arc > 0)
                {
                    halfSpreadSum += arc / 2.0;
                    halfSpreadCount++;
                }
            }
        }

        if (speedCount == 0)
        {
            return null;
        }

        double avgSpeed = speedSum / speedCount;
        bool allVariable = directionalCount == 0;

        double avgDir = 0;
        if (!allVariable)
        {
            avgDir = Math.Atan2(sinSum / directionalCount, cosSum / directionalCount) * 180.0 / Math.PI;
            if (avgDir < 0)
            {
                avgDir += 360.0;
            }
        }

        double? avgGust = gustCount > 0 ? Math.Round(gustSum / gustCount, 1) : null;
        if (avgGust is { } g && g <= avgSpeed)
        {
            avgGust = null;
        }

        return new WindLayer
        {
            Id = "surface",
            Altitude = 0,
            Direction = Math.Round(avgDir, 1),
            Speed = Math.Round(avgSpeed, 1),
            Gusts = avgGust,
            DirectionVariabilityDeg = halfSpreadCount > 0 ? Math.Round(halfSpreadSum / halfSpreadCount, 1) : null,
            Variable = allVariable ? true : null,
        };
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    // Minimal DTOs for aviationweather.gov JSON responses
    public sealed class MetarJson
    {
        public string RawOb { get; set; } = "";

        [JsonConverter(typeof(LenientNullableIntConverter))]
        public int? Wdir { get; set; }

        [JsonConverter(typeof(LenientNullableIntConverter))]
        public int? Wspd { get; set; }
    }

    /// <summary>
    /// Reads an aviationweather.gov numeric field that may arrive as a JSON number, a numeric
    /// string, or a non-numeric string such as "VRB" (variable wind direction → null).
    /// </summary>
    public sealed class LenientNullableIntConverter : JsonConverter<int?>
    {
        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.Number => reader.GetInt32(),
                JsonTokenType.String => int.TryParse(reader.GetString(), out int value) ? value : null,
                _ => throw new JsonException($"Unexpected token {reader.TokenType} for nullable int"),
            };
        }

        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
        {
            if (value is { } v)
            {
                writer.WriteNumberValue(v);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}

internal static partial class LiveWeatherServiceLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No airport IDs provided for live weather")]
    internal static partial void NoAirportIDsProvidedForLive(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Both METAR and FD fetches failed or returned empty")]
    internal static partial void BothMETARAndFDFetchesFailed(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch METARs")]
    internal static partial void FailedToFetchMETARs(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipping unparseable METAR element: {Element}")]
    internal static partial void SkippingUnparseableMETARElement(this ILogger logger, Exception ex, string element);

    [LoggerMessage(Level = LogLevel.Information, Message = "Leaving out a METAR too old for the wind now: {RawOb}")]
    internal static partial void LeavingOutOldReport(this ILogger logger, string rawOb);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No FD region mapping for ARTCC {Artcc}")]
    internal static partial void NoFDRegionMappingForARTCC(this ILogger logger, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch winds aloft for region {Region}")]
    internal static partial void FailedToFetchWindsAloftFor(this ILogger logger, Exception ex, string region);
}

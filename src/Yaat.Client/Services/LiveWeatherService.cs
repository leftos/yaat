using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;
using Yaat.Sim.Data;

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
public sealed class LiveWeatherService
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

        List<MetarJson>? metars = metarTask.Result;
        List<StationWinds>? fdStations = fdTask.Result;

        if ((metars is null || metars.Count == 0) && (fdStations is null || fdStations.Count == 0))
        {
            Log.BothMETARAndFDFetchesFailed();
            return null;
        }

        // Build wind layers from FD data
        var windLayers = new List<WindLayer>();

        if (fdStations is { Count: > 0 })
        {
            windLayers.AddRange(BuildWindLayersFromFd(fdStations, artccId));
        }

        // Add surface wind from METARs
        if (metars is { Count: > 0 })
        {
            WindLayer? surfaceWind = BuildSurfaceWindLayer(metars, GetArtccCenter(artccId));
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

    private static List<WindLayer> BuildWindLayersFromFd(List<StationWinds> stations, string artccId)
    {
        // Get ARTCC center for magnetic declination
        LatLon artccCenter = GetArtccCenter(artccId);
        double centerLat = artccCenter.Lat;
        double centerLon = artccCenter.Lon;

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

            // Convert true → magnetic
            double magDirection = MagneticDeclination.TrueToMagnetic(avgDirection, centerLat, centerLon);

            layers.Add(
                new WindLayer
                {
                    Id = $"fd-{level}",
                    Altitude = level,
                    Direction = Math.Round(magDirection, 1),
                    Speed = Math.Round(avgSpeed, 1),
                }
            );
        }

        return layers;
    }

    public static WindLayer? BuildSurfaceWindLayer(List<MetarJson> metars, LatLon declinationReference)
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

        // METAR text winds are TRUE (AIM 7-1-28; only ATIS/ASOS voice is magnetic) while
        // WindLayer.Direction is magnetic — convert like the FD layers do, using the ARTCC
        // center as the declination proxy.
        double magDir = allVariable ? 0 : MagneticDeclination.TrueToMagnetic(avgDir, declinationReference.Lat, declinationReference.Lon);
        return new WindLayer
        {
            Id = "surface",
            Altitude = 0,
            Direction = Math.Round(magDir, 1),
            Speed = Math.Round(avgSpeed, 1),
            Gusts = avgGust,
            DirectionVariabilityDeg = halfSpreadCount > 0 ? Math.Round(halfSpreadSum / halfSpreadCount, 1) : null,
            Variable = allVariable ? true : null,
        };
    }

    /// <summary>
    /// Returns the ARTCC's primary-airport position, used purely as a magnetic-declination proxy.
    /// Unmapped ARTCCs fall back to mid-CONUS.
    /// </summary>
    public static LatLon GetArtccCenter(string artccId)
    {
        // Try to resolve the primary airport as a proxy for ARTCC center
        string? primaryAirport = artccId.ToUpperInvariant() switch
        {
            "ZOA" => "SFO",
            "ZLA" => "LAX",
            "ZNY" => "JFK",
            "ZBW" => "BOS",
            "ZDC" => "IAD",
            "ZTL" => "ATL",
            "ZJX" => "JAX",
            "ZMA" => "MIA",
            "ZHU" => "IAH",
            "ZAU" => "ORD",
            "ZMP" => "MSP",
            "ZKC" => "MCI",
            "ZID" => "CVG",
            "ZCL" => "CLE",
            "ZFW" => "DFW",
            "ZME" => "MEM",
            "ZAB" => "ABQ",
            "ZDV" => "DEN",
            "ZLC" => "SLC",
            "ZSE" => "SEA",
            "ZAN" => "ANC",
            "ZOB" => "CLE",
            "ZHN" => "HNL",
            "ZUA" => "GUM",
            "ZSU" => "SJU",
            _ => null,
        };

        if (primaryAirport is not null)
        {
            (double Lat, double Lon)? pos = NavigationDatabase.Instance.GetAirportPosition(primaryAirport);
            if (pos is not null)
            {
                return new LatLon(pos.Value.Lat, pos.Value.Lon);
            }
        }

        // Fallback: middle of CONUS
        return new LatLon(39.0, -98.0);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "No FD region mapping for ARTCC {Artcc}")]
    internal static partial void NoFDRegionMappingForARTCC(this ILogger logger, string artcc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch winds aloft for region {Region}")]
    internal static partial void FailedToFetchWindsAloftFor(this ILogger logger, Exception ex, string region);
}

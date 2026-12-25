using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Fetches weather profiles from the vNAS data API. Training scenarios are read through
/// <see cref="Yaat.Sim.Data.Vnas.VnasTrainingClient"/>.
/// </summary>
public static class TrainingDataService
{
    private static readonly ILogger Log = AppLog.CreateLogger(typeof(TrainingDataService).FullName!);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private const string BaseUrl = "https://data-api.vnas.vatsim.net/api/training";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task<List<WeatherProfileDto>> GetWeatherProfilesAsync(string artccId)
    {
        try
        {
            string url = $"{BaseUrl}/weather/by-artcc/{artccId}";
            string json = await Http.GetStringAsync(url);
            return JsonSerializer.Deserialize<List<WeatherProfileDto>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex)
        {
            Log.FailedToFetchWeatherProfilesFor(ex, artccId);
            return [];
        }
    }

    public static async Task<string?> GetWeatherJsonAsync(string weatherId)
    {
        try
        {
            string url = $"{BaseUrl}/weather/{weatherId}";
            return await Http.GetStringAsync(url);
        }
        catch (Exception ex)
        {
            Log.FailedToFetchWeather(ex, weatherId);
            return null;
        }
    }
}

public sealed record WeatherProfileDto(
    string Id,
    string Name,
    string ArtccId,
    string? Precipitation,
    List<WeatherProfileLayerDto> WindLayers,
    List<string>? Metars
);

public sealed record WeatherProfileLayerDto(string Id, int Altitude, int Direction, int Speed);

internal static partial class TrainingDataServiceLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch weather profiles for {ArtccId}")]
    internal static partial void FailedToFetchWeatherProfilesFor(this ILogger logger, Exception ex, string artccId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch weather {WeatherId}")]
    internal static partial void FailedToFetchWeather(this ILogger logger, Exception ex, string weatherId);
}

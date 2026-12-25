using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Sim;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.Services;

/// <summary>
/// Fetches and caches the vNAS configuration JSON to provide base URLs
/// for tower cab images and video maps. Falls back to cached config
/// if the network fetch fails.
/// </summary>
public sealed class VnasConfigService : IDisposable
{
    private static readonly string CachePath = YaatPaths.Combine("cache", "vnas-config.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly ILogger _log = AppLog.CreateLogger<VnasConfigService>();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string VideoMapBaseUrl { get; private set; } = "";
    public string TowerCabImagesBaseUrl { get; private set; } = "";
    public bool IsInitialized { get; private set; }

    public async Task InitializeAsync()
    {
        VnasConfig? config = null;

        try
        {
            string json = await _http.GetStringAsync(VnasConfig.Url);
            config = JsonSerializer.Deserialize<VnasConfig>(json, JsonOptions);

            if (config is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                await File.WriteAllTextAsync(CachePath, json);
                _log.VNASConfigFetchedAndCached();
            }
        }
        catch (Exception ex)
        {
            _log.FailedToFetchVNASConfigTrying(ex);
        }

        if (config is null && File.Exists(CachePath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(CachePath);
                config = JsonSerializer.Deserialize<VnasConfig>(json, JsonOptions);
                _log.LoadedVNASConfigFromCache();
            }
            catch (Exception ex)
            {
                _log.FailedToLoadCachedVNASConfig(ex);
            }
        }

        if (config is not null)
        {
            VideoMapBaseUrl = config.VideoMapBaseUrl;
            TowerCabImagesBaseUrl = config.TowerCabImagesBaseUrl;
            IsInitialized = true;

            LogConfigUrls();
        }
        else
        {
            _log.NoVNASConfigAvailableTowerCab();
        }
    }

    /// <summary>Logs at Information the video-map and tower-cab image base URLs the vNAS config set.</summary>
    private void LogConfigUrls() => _log.VNASConfigVideoMapBaseUrlTowerCabImagesBaseUrl(VideoMapBaseUrl, TowerCabImagesBaseUrl);

    public void Dispose() => _http.Dispose();
}

internal static partial class VnasConfigServiceLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "vNAS config fetched and cached")]
    internal static partial void VNASConfigFetchedAndCached(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch vNAS config; trying cache")]
    internal static partial void FailedToFetchVNASConfigTrying(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Loaded vNAS config from cache")]
    internal static partial void LoadedVNASConfigFromCache(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load cached vNAS config")]
    internal static partial void FailedToLoadCachedVNASConfig(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No vNAS config available; tower cab layers will be unavailable")]
    internal static partial void NoVNASConfigAvailableTowerCab(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "vNAS config: VideoMapBaseUrl={VideoMapBase}, TowerCabImagesBaseUrl={TowerCabBase}")]
    internal static partial void VNASConfigVideoMapBaseUrlTowerCabImagesBaseUrl(this ILogger logger, string videoMapBase, string towerCabBase);
}

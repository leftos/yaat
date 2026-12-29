using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Proto;

namespace Yaat.Sim.Data.Vnas;

/// <summary>
/// Downloads and caches VNAS data files (NavData,
/// AircraftSpecs, AircraftCwt) with serial-based
/// staleness detection and AIRAC cycle awareness.
/// </summary>
public sealed class VnasDataService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private static readonly ILogger Log = SimLog.CreateLogger<VnasDataService>();

    private readonly HttpClient _http;
    private readonly string _cacheDir;

    public NavDataSet? NavData { get; private set; }
    public IReadOnlyList<AircraftSpecEntry> AircraftSpecs { get; private set; } = [];
    public IReadOnlyList<AircraftCwtEntry> AircraftCwt { get; private set; } = [];
    public string CurrentAiracCycle { get; private set; } = "";

    /// <summary>
    /// Base URL the vNAS config publishes for tower-cab videomaps, or empty when the config fetch failed.
    /// A downloader given an empty URL serves whatever is cached on disk, without a network request.
    /// </summary>
    public string VideoMapBaseUrl { get; private set; } = "";

    public VnasDataService()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        _cacheDir = YaatPaths.Combine("cache");
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_cacheDir);

        string airac = AiracCycle.GetCurrentCycleId();
        CurrentAiracCycle = airac;
        Log.CurrentAIRACCycle(airac);

        DateOnly nextDate = AiracCycle.GetNextCycleDate(DateOnly.FromDateTime(DateTime.UtcNow));
        int daysUntilNext = nextDate.DayNumber - DateOnly.FromDateTime(DateTime.UtcNow).DayNumber;
        Log.NextAIRACCycleEffectiveInDays(daysUntilNext, nextDate);

        CacheManifest? manifest = LoadManifest();
        VnasConfig? config = null;

        try
        {
            config = await FetchConfigAsync();
        }
        catch (Exception ex)
        {
            Log.FailedToFetchVNASConfigUsing(ex);
        }

        VideoMapBaseUrl = config?.VideoMapBaseUrl ?? "";

        await LoadNavDataAsync(config, manifest);
        await LoadAircraftSpecsAsync(config, manifest);
        await LoadAircraftCwtAsync(config, manifest);

        InitializeAircraftCategorization();

        await InitializeFaaAcdAsync();

        InitializeAircraftProfiles();

        // Install the Eurocontrol/BADA profile correction adapter (adjusts speeds and climb rates
        // using FAA ACD approach speed as ground truth — see EurocontrolProfileCorrectionAdapter.cs)
        // wrapped so authoritative AircraftProfileOverrides.json fields bypass the rescaling.
        AircraftPerformance.SetProfileCorrectionAdapter(new OverrideAwareProfileCorrectionAdapter(new EurocontrolProfileCorrectionAdapter()));

        // Verify the AircraftGenerator type pool resolves end-to-end through the data
        // DBs we just loaded. Catches the next time someone adds a non-ICAO string
        // (the original 'PA28' instead of 'P28A') or a code lacking profile data.
        try
        {
            Yaat.Sim.Scenarios.AircraftGenerator.AssertEveryTypeResolves();
        }
        catch (InvalidOperationException ex)
        {
            Log.AircraftGeneratorTypeValidationFailedGeneratedArrivals(ex);
        }

        await SaveManifestAsync(config, manifest);

        LogSummary();
    }

    public void Dispose() => _http.Dispose();

    private async Task<VnasConfig?> FetchConfigAsync()
    {
        Log.FetchingVNASConfigFrom(VnasConfig.Url);

        string json = await _http.GetStringAsync(VnasConfig.Url);
        return JsonSerializer.Deserialize<VnasConfig>(json, JsonOptions);
    }

    private async Task LoadNavDataAsync(VnasConfig? config, CacheManifest? manifest)
    {
        string cachePath = Path.Combine(_cacheDir, "NavData.dat");

        bool needsDownload = config is not null && (manifest is null || config.NavDataSerial != manifest.NavDataSerial || !File.Exists(cachePath));

        if (needsDownload && config is not null)
        {
            try
            {
                Log.DownloadingNavDataDatSerial(config.NavDataSerial);

                byte[] bytes = await _http.GetByteArrayAsync(config.NavDataUrl);
                if (!await CacheFile.WriteBytesAsync(cachePath, bytes, Log, CancellationToken.None))
                {
                    throw CacheFile.HeldOpen(cachePath);
                }

                Log.NavDataDatCachedSize(bytes.Length);
            }
            catch (Exception ex)
            {
                Log.FailedToDownloadNavDataDat(ex);
            }
        }

        if (File.Exists(cachePath))
        {
            try
            {
                byte[] bytes = await File.ReadAllBytesAsync(cachePath);
                NavData = NavDataSet.Parser.ParseFrom(bytes);

                Log.NavDataLoadedAirportsFixesAirwaysSIDs(
                    NavData.Airports.Count,
                    NavData.Fixes.Count,
                    NavData.Airways.Count,
                    NavData.Sids.Count,
                    NavData.Stars.Count
                );
            }
            catch (Exception ex)
            {
                Log.FailedToParseNavDataDat(ex);
            }
        }
        else
        {
            Log.NoNavDataAvailableNoCacheNo();
        }
    }

    private async Task LoadAircraftSpecsAsync(VnasConfig? config, CacheManifest? manifest)
    {
        string cachePath = Path.Combine(_cacheDir, "AircraftSpecs.json");

        bool needsDownload =
            config is not null && (manifest is null || config.AircraftSpecsSerial != manifest.AircraftSpecsSerial || !File.Exists(cachePath));

        if (needsDownload && config is not null)
        {
            try
            {
                Log.DownloadingAircraftSpecsJsonSerial(config.AircraftSpecsSerial);

                string json = await _http.GetStringAsync(config.AircraftSpecsUrl);
                if (!await CacheFile.WriteTextAsync(cachePath, json, Log, CancellationToken.None))
                {
                    throw CacheFile.HeldOpen(cachePath);
                }
            }
            catch (Exception ex)
            {
                Log.FailedToDownloadAircraftSpecsJson(ex);
            }
        }

        if (File.Exists(cachePath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(cachePath);
                List<AircraftSpecEntry>? specs = JsonSerializer.Deserialize<List<AircraftSpecEntry>>(json, JsonOptions);
                AircraftSpecs = specs ?? [];

                Log.AircraftSpecsLoadedAircraftTypes(AircraftSpecs.Count);
            }
            catch (Exception ex)
            {
                Log.FailedToParseAircraftSpecsJson(ex);
            }
        }
    }

    private async Task LoadAircraftCwtAsync(VnasConfig? config, CacheManifest? manifest)
    {
        string cachePath = Path.Combine(_cacheDir, "AircraftCwt.json");

        bool needsDownload =
            config is not null && (manifest is null || config.AircraftCwtSerial != manifest.AircraftCwtSerial || !File.Exists(cachePath));

        if (needsDownload && config is not null)
        {
            try
            {
                Log.DownloadingAircraftCwtJsonSerial(config.AircraftCwtSerial);

                string json = await _http.GetStringAsync(config.AircraftCwtUrl);
                if (!await CacheFile.WriteTextAsync(cachePath, json, Log, CancellationToken.None))
                {
                    throw CacheFile.HeldOpen(cachePath);
                }
            }
            catch (Exception ex)
            {
                Log.FailedToDownloadAircraftCwtJson(ex);
            }
        }

        if (File.Exists(cachePath))
        {
            try
            {
                string json = await File.ReadAllTextAsync(cachePath);
                List<AircraftCwtEntry>? cwt = JsonSerializer.Deserialize<List<AircraftCwtEntry>>(json, JsonOptions);
                AircraftCwt = cwt ?? [];

                Log.AircraftCwtLoadedEntries(AircraftCwt.Count);
            }
            catch (Exception ex)
            {
                Log.FailedToParseAircraftCwtJson(ex);
            }
        }
    }

    private CacheManifest? LoadManifest()
    {
        string path = Path.Combine(_cacheDir, "manifest.json");

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<CacheManifest>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private async Task SaveManifestAsync(VnasConfig? config, CacheManifest? previous)
    {
        var manifest = new CacheManifest
        {
            NavDataSerial = config?.NavDataSerial ?? previous?.NavDataSerial ?? 0,
            AircraftSpecsSerial = config?.AircraftSpecsSerial ?? previous?.AircraftSpecsSerial ?? 0,
            AircraftCwtSerial = config?.AircraftCwtSerial ?? previous?.AircraftCwtSerial ?? 0,
            AiracCycle = CurrentAiracCycle,
            LastUpdated = DateTime.UtcNow,
        };

        string path = Path.Combine(_cacheDir, "manifest.json");
        string json = JsonSerializer.Serialize(manifest, IndentedJsonOptions);
        try
        {
            if (!await CacheFile.WriteTextAsync(path, json, Log, CancellationToken.None))
            {
                Log.CouldNotSaveTheCacheManifest(CacheFile.HeldOpen(path), path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.CouldNotSaveTheCacheManifest(ex, path);
        }
    }

    private void InitializeAircraftCategorization()
    {
        if (AircraftSpecs.Count == 0)
        {
            Log.NoAircraftSpecsDataCategorizationWillDefault();
            return;
        }

        var lookup = new Dictionary<string, AircraftCategory>(StringComparer.OrdinalIgnoreCase);

        foreach (AircraftSpecEntry spec in AircraftSpecs)
        {
            if (string.IsNullOrEmpty(spec.Designator))
            {
                continue;
            }

            AircraftCategory cat;
            if (spec.AircraftDescription.Equals("Helicopter", StringComparison.OrdinalIgnoreCase))
            {
                cat = AircraftCategory.Helicopter;
            }
            else
            {
                cat = spec.EngineType switch
                {
                    "Piston" => AircraftCategory.Piston,
                    "Turboprop" or "Turboprop/Turboshaft" => AircraftCategory.Turboprop,
                    "Jet" => AircraftCategory.Jet,
                    _ => AircraftCategory.Jet,
                };
            }

            lookup.TryAdd(spec.Designator, cat);
        }

        AircraftCategorization.Initialize(lookup);
        AircraftTypeCatalog.Initialize(AircraftSpecs);

        Log.AircraftCategorizationInitializedTypeMappings(lookup.Count);

        InitializeCwtData();
    }

    private void InitializeCwtData()
    {
        if (AircraftCwt.Count == 0)
        {
            return;
        }

        var cwtLookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (AircraftCwtEntry entry in AircraftCwt)
        {
            if (!string.IsNullOrEmpty(entry.TypeCode) && !string.IsNullOrEmpty(entry.CwtCode))
            {
                cwtLookup.TryAdd(entry.TypeCode, entry.CwtCode);
            }
        }

        WakeTurbulenceData.Initialize(cwtLookup);

        Log.CWTWakeTurbulenceDataInitializedCWT(cwtLookup.Count);
    }

    private static async Task InitializeFaaAcdAsync()
    {
        try
        {
            using var faaService = new FaaAircraftDataService();
            await faaService.InitializeAsync();
        }
        catch (Exception ex)
        {
            Log.FAAACDInitializationFailedCategoryDefaults(ex);
        }
    }

    private static void InitializeAircraftProfiles()
    {
        // Sibling map first: AircraftProfileDatabase.Initialize merges no-base overrides onto a
        // sibling's profile or a category baseline, so the sibling map and categorization (already
        // initialized above) must be ready before profiles are loaded.
        try
        {
            string siblingPath = Path.Combine(AppContext.BaseDirectory, "Data", "AircraftProfileSiblings.json");
            if (File.Exists(siblingPath))
            {
                Dictionary<string, string> siblings = AircraftSiblingMap.LoadFromFile(siblingPath);
                AircraftSiblingMap.Initialize(siblings);
            }
        }
        catch (Exception ex)
        {
            Log.FailedToLoadAircraftSiblingMap(ex);
        }

        try
        {
            string envelopeClassPath = Path.Combine(AppContext.BaseDirectory, "Data", "AircraftSpeedEnvelopeClasses.json");
            if (File.Exists(envelopeClassPath))
            {
                AircraftSpeedEnvelope.Initialize(AircraftSpeedEnvelope.LoadFromFile(envelopeClassPath));
            }
            else
            {
                Log.AircraftSpeedEnvelopeClassesJsonNotFoundAtOnly(envelopeClassPath);
            }
        }
        catch (Exception ex)
        {
            Log.FailedToLoadAircraftSpeedEnvelope(ex);
        }

        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Data", "AircraftProfiles.json");
            if (!File.Exists(path))
            {
                Log.AircraftProfilesJsonNotFoundAtCategory(path);
                return;
            }

            Dictionary<string, AircraftProfile> profiles = AircraftProfileDatabase.LoadFromFile(path);
            string overridePath = Path.Combine(AppContext.BaseDirectory, "Data", "AircraftProfileOverrides.json");
            IReadOnlyList<AircraftProfileOverride> overrides = AircraftProfileDatabase.LoadOverridesFromFile(overridePath);
            AircraftProfileDatabase.Initialize(profiles, overrides);
        }
        catch (Exception ex)
        {
            Log.FailedToLoadAircraftProfilesCategory(ex);
        }
    }

    private void LogSummary()
    {
        bool hasNav = NavData is not null;
        bool hasSpecs = AircraftSpecs.Count > 0;
        bool hasCwt = AircraftCwt.Count > 0;

        if (hasNav && hasSpecs && hasCwt)
        {
            Log.VNASDataFullyLoadedAIRAC(CurrentAiracCycle);
        }
        else
        {
            Log.VNASDataPartiallyLoadedNavDataSpecs(hasNav, hasSpecs, hasCwt);
        }
    }
}

internal static partial class VnasDataServiceLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Current AIRAC cycle: {Cycle}")]
    internal static partial void CurrentAIRACCycle(this ILogger logger, string cycle);

    [LoggerMessage(Level = LogLevel.Information, Message = "Next AIRAC cycle effective in {Days} days ({Date:yyyy-MM-dd})")]
    internal static partial void NextAIRACCycleEffectiveInDays(this ILogger logger, int days, DateOnly date);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to fetch VNAS config; " + "using cached data if available")]
    internal static partial void FailedToFetchVNASConfigUsing(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "AircraftGenerator type validation failed — generated arrivals may use jet defaults")]
    internal static partial void AircraftGeneratorTypeValidationFailedGeneratedArrivals(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fetching VNAS config from {Url}")]
    internal static partial void FetchingVNASConfigFrom(this ILogger logger, string url);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading NavData.dat (serial {Serial})")]
    internal static partial void DownloadingNavDataDatSerial(this ILogger logger, long serial);

    [LoggerMessage(Level = LogLevel.Information, Message = "NavData.dat cached ({Size:N0} bytes)")]
    internal static partial void NavDataDatCachedSize(this ILogger logger, int size);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to download NavData.dat")]
    internal static partial void FailedToDownloadNavDataDat(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "NavData loaded: {Airports} airports, {Fixes} fixes, {Airways} airways, {Sids} SIDs, {Stars} STARs"
    )]
    internal static partial void NavDataLoadedAirportsFixesAirwaysSIDs(
        this ILogger logger,
        int airports,
        int fixes,
        int airways,
        int sids,
        int stars
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to parse NavData.dat")]
    internal static partial void FailedToParseNavDataDat(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No NavData available (no cache, no download)")]
    internal static partial void NoNavDataAvailableNoCacheNo(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save the cache manifest {Path}; the next start downloads or saves again")]
    internal static partial void CouldNotSaveTheCacheManifest(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading AircraftSpecs.json (serial {Serial})")]
    internal static partial void DownloadingAircraftSpecsJsonSerial(this ILogger logger, long serial);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to download AircraftSpecs.json")]
    internal static partial void FailedToDownloadAircraftSpecsJson(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "AircraftSpecs loaded: {Count} aircraft types")]
    internal static partial void AircraftSpecsLoadedAircraftTypes(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to parse AircraftSpecs.json")]
    internal static partial void FailedToParseAircraftSpecsJson(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading AircraftCwt.json (serial {Serial})")]
    internal static partial void DownloadingAircraftCwtJsonSerial(this ILogger logger, long serial);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to download AircraftCwt.json")]
    internal static partial void FailedToDownloadAircraftCwtJson(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "AircraftCwt loaded: {Count} entries")]
    internal static partial void AircraftCwtLoadedEntries(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to parse AircraftCwt.json")]
    internal static partial void FailedToParseAircraftCwtJson(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No AircraftSpecs data — " + "categorization will default to Jet")]
    internal static partial void NoAircraftSpecsDataCategorizationWillDefault(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Aircraft categorization initialized: {Count} type mappings")]
    internal static partial void AircraftCategorizationInitializedTypeMappings(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "CWT/wake turbulence data initialized: {Count} CWT mappings")]
    internal static partial void CWTWakeTurbulenceDataInitializedCWT(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FAA ACD initialization failed; category defaults will be used for approach speeds")]
    internal static partial void FAAACDInitializationFailedCategoryDefaults(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to load aircraft sibling map; missing-profile types will fall through to category defaults"
    )]
    internal static partial void FailedToLoadAircraftSiblingMap(this ILogger logger, Exception ex);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "AircraftSpeedEnvelopeClasses.json not found at {Path}; only override Vmo/Mmo figures will limit speeds"
    )]
    internal static partial void AircraftSpeedEnvelopeClassesJsonNotFoundAtOnly(this ILogger logger, string path);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to load aircraft speed envelope classes; only override Vmo/Mmo figures will limit speeds"
    )]
    internal static partial void FailedToLoadAircraftSpeedEnvelope(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AircraftProfiles.json not found at {Path}; category defaults will be used")]
    internal static partial void AircraftProfilesJsonNotFoundAtCategory(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load aircraft profiles; category defaults will be used")]
    internal static partial void FailedToLoadAircraftProfilesCategory(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "VNAS data fully loaded (AIRAC {Cycle})")]
    internal static partial void VNASDataFullyLoadedAIRAC(this ILogger logger, string cycle);

    [LoggerMessage(Level = LogLevel.Warning, Message = "VNAS data partially loaded — " + "NavData:{Nav}, Specs:{Specs}, CWT:{Cwt}")]
    internal static partial void VNASDataPartiallyLoadedNavDataSpecs(this ILogger logger, bool nav, bool specs, bool cwt);
}

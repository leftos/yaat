using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Manages CRC DevEnvironments.json configuration — adds/updates YAAT server entries.
/// Detects CRC's per-user config directory (where its JSON files live) by probing
/// platform-specific candidate paths for a marker file.
/// The list of YAAT entries is loaded from the embedded `crc-environments.json` resource
/// (sourced from `docs/crc-environments.json` — the same file the standalone
/// `yaat-crc-config` Rust tool and `Setup-CrcEnvironment.ps1` consume).
/// </summary>
public static class CrcConfigService
{
    private static readonly ILogger Log = AppLog.CreateLogger("CrcConfigService");

    private const string CrcRegKey = @"Software\CRC";
    private const string CrcRegValue = "Install_Dir";
    private const string MarkerFileName = "GeneralSettings.json";
    private const string EnvironmentsFileName = "DevEnvironments.json";
    private const string EmbeddedEnvironmentsResourceName = "crc-environments.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static readonly Lazy<CrcEnvironmentEntry[]> YaatEntriesLazy = new(LoadEmbeddedYaatEntries);

    internal static CrcEnvironmentEntry[] YaatEntries => YaatEntriesLazy.Value;

    private static CrcEnvironmentEntry[] LoadEmbeddedYaatEntries()
    {
        Assembly assembly = typeof(CrcConfigService).Assembly;
        using Stream stream =
            assembly.GetManifestResourceStream(EmbeddedEnvironmentsResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded resource '{EmbeddedEnvironmentsResourceName}' not found in {assembly.GetName().Name}. "
                    + $"Available resources: {string.Join(", ", assembly.GetManifestResourceNames())}"
            );
        using var reader = new StreamReader(stream);
        string json = reader.ReadToEnd();
        CrcEnvironmentEntry[] entries =
            JsonSerializer.Deserialize<CrcEnvironmentEntry[]>(json, JsonOptions)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedEnvironmentsResourceName}' deserialized to null");
        if (entries.Length == 0)
        {
            throw new InvalidOperationException($"Embedded resource '{EmbeddedEnvironmentsResourceName}' contained no entries");
        }
        return entries;
    }

    public static bool IsCrcInstalled() => GetCrcConfigDir() is not null;

    public static bool AreYaatEntriesPresent()
    {
        string? configDir = GetCrcConfigDir();
        if (configDir is null)
        {
            return false;
        }

        string jsonPath = Path.Combine(configDir, EnvironmentsFileName);
        if (!File.Exists(jsonPath))
        {
            return false;
        }

        try
        {
            string json = File.ReadAllText(jsonPath);
            List<CrcEnvironmentEntry> environments = JsonSerializer.Deserialize<List<CrcEnvironmentEntry>>(json, JsonOptions) ?? [];

            foreach (CrcEnvironmentEntry expected in YaatEntries)
            {
                CrcEnvironmentEntry? existing = environments.Find(e => string.Equals(e.Name, expected.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    return false;
                }

                if (
                    !string.Equals(existing.ClientHubUrl, expected.ClientHubUrl, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(existing.ApiBaseUrl, expected.ApiBaseUrl, StringComparison.OrdinalIgnoreCase)
                )
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.FailedToReadCRCDevEnvironmentsJson(ex, jsonPath);
            return false;
        }
    }

    public static void Configure()
    {
        string? configDir = GetCrcConfigDir();
        if (configDir is null)
        {
            Log.CRCConfigDirectoryNotFoundCannot();
            return;
        }

        string jsonPath = Path.Combine(configDir, EnvironmentsFileName);

        try
        {
            List<CrcEnvironmentEntry> environments;
            if (File.Exists(jsonPath))
            {
                string json = File.ReadAllText(jsonPath);
                environments = JsonSerializer.Deserialize<List<CrcEnvironmentEntry>>(json, JsonOptions) ?? [];
            }
            else
            {
                environments = [];
            }

            foreach (CrcEnvironmentEntry entry in YaatEntries)
            {
                CrcEnvironmentEntry? existing = environments.Find(e => string.Equals(e.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
                if (existing is not null)
                {
                    LogUpdatingEnvironment(entry);
                    existing.ClientHubUrl = entry.ClientHubUrl;
                    existing.ApiBaseUrl = entry.ApiBaseUrl;
                    existing.IsDisabled = entry.IsDisabled;
                    existing.IsSweatbox = entry.IsSweatbox;
                }
                else
                {
                    LogAddingEnvironment(entry);
                    environments.Add(
                        new CrcEnvironmentEntry
                        {
                            Name = entry.Name,
                            ClientHubUrl = entry.ClientHubUrl,
                            ApiBaseUrl = entry.ApiBaseUrl,
                            IsDisabled = entry.IsDisabled,
                            IsSweatbox = entry.IsSweatbox,
                        }
                    );
                }
            }

            string output = JsonSerializer.Serialize(environments, JsonOptions);
            File.WriteAllText(jsonPath, output);
            LogEnvironmentsUpdated(jsonPath);
        }
        catch (Exception ex)
        {
            Log.FailedToConfigureCRCDevEnvironmentsJson(ex, jsonPath);
        }
    }

    /// <summary>Logs at Information that an existing CRC environment of the entry's name is being updated.</summary>
    private static void LogUpdatingEnvironment(CrcEnvironmentEntry entry) => Log.UpdatingExistingCRCEnvironment(entry.Name);

    /// <summary>Logs at Information that the entry is being added as a new CRC environment.</summary>
    private static void LogAddingEnvironment(CrcEnvironmentEntry entry) => Log.AddingCRCEnvironment(entry.Name);

    /// <summary>Logs at Information that DevEnvironments.json was written at the path.</summary>
    private static void LogEnvironmentsUpdated(string jsonPath) => Log.CRCDevEnvironmentsJsonUpdatedAt(jsonPath);

    internal static string? GetCrcConfigDir() => FindFirstConfigDir(EnumerateCandidates());

    internal static string? FindFirstConfigDir(IEnumerable<string> candidates)
    {
        foreach (string candidate in candidates)
        {
            try
            {
                if (File.Exists(Path.Combine(candidate, MarkerFileName)))
                {
                    return candidate;
                }
            }
            catch (Exception ex)
            {
                Log.ErrorProbingCRCCandidatePath(ex, candidate);
            }
        }

        return null;
    }

    internal static IEnumerable<string> EnumerateCandidates()
    {
        if (OperatingSystem.IsWindows())
        {
            string? fromRegistry = TryGetWindowsInstallDirFromRegistry();
            if (fromRegistry is not null)
            {
                yield return fromRegistry;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(localAppData))
            {
                yield return Path.Combine(localAppData, "CRC");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                yield return Path.Combine(home, "Library", "Application Support", "CRC");
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
            {
                yield return Path.Combine(home, ".config", "CRC");
            }
        }
    }

    private static string? TryGetWindowsInstallDirFromRegistry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(CrcRegKey);
            if (key?.GetValue(CrcRegValue) is not string installDir)
            {
                return null;
            }

            return string.IsNullOrEmpty(installDir) ? null : installDir;
        }
        catch (Exception ex)
        {
            Log.FailedToReadCRCRegistryKey(ex);
            return null;
        }
    }

    internal sealed class CrcEnvironmentEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("clientHubUrl")]
        public string ClientHubUrl { get; set; } = "";

        [JsonPropertyName("apiBaseUrl")]
        public string ApiBaseUrl { get; set; } = "";

        [JsonPropertyName("isDisabled")]
        public bool IsDisabled { get; set; }

        [JsonPropertyName("isSweatbox")]
        public bool IsSweatbox { get; set; }
    }
}

internal static partial class CrcConfigServiceLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to read CRC DevEnvironments.json at {Path}")]
    internal static partial void FailedToReadCRCDevEnvironmentsJson(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "CRC config directory not found — cannot configure environments")]
    internal static partial void CRCConfigDirectoryNotFoundCannot(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to configure CRC DevEnvironments.json at {Path}")]
    internal static partial void FailedToConfigureCRCDevEnvironmentsJson(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Updating existing CRC environment '{Name}'")]
    internal static partial void UpdatingExistingCRCEnvironment(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Adding CRC environment '{Name}'")]
    internal static partial void AddingCRCEnvironment(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "CRC DevEnvironments.json updated at {Path}")]
    internal static partial void CRCDevEnvironmentsJsonUpdatedAt(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Error probing CRC candidate path {Path}")]
    internal static partial void ErrorProbingCRCCandidatePath(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to read CRC registry key")]
    internal static partial void FailedToReadCRCRegistryKey(this ILogger logger, Exception ex);
}

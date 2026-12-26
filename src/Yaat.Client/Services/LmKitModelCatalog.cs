using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LMKit.Hardware.Gpu;
using LMKit.Model;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>
/// Recommendation tier for an <see cref="LmKitModelEntry"/>. Used to annotate entries in the
/// Settings dropdowns so users can spot the YAAT-validated default without reading through the
/// full LM-Kit catalog. Everything else in the filtered set stays available as a fallback.
/// </summary>
public enum LmKitModelTier
{
    /// <summary>Standard — unlabeled entry in the picker.</summary>
    Standard,

    /// <summary>YAAT's validated default. Preselected when no user preference is set.</summary>
    Recommended,
}

/// <summary>
/// A single LM-Kit model presented to the Settings UI. Wraps a <see cref="ModelCard"/> with
/// observable download state so the picker can show Ready / Downloading / Not downloaded per row
/// and the user can trigger a download without leaving Settings. The underlying ModelCard is
/// authoritative for everything else (size, parameters, license, local path).
/// </summary>
public sealed partial class LmKitModelEntry : ObservableObject
{
    /// <summary>The LM-Kit ModelCard this entry wraps. Never null.</summary>
    public ModelCard Card { get; }

    private readonly string? _modelIdOverride;

    /// <summary>
    /// Model source written into preferences when the user picks this entry: an LM-Kit curated
    /// ID (e.g. <c>gemma4:e4b</c>) for predefined cards, or the explicit override for custom
    /// URI-backed entries — <see cref="ModelCard"/>s built from a <see cref="Uri"/> have an empty
    /// <see cref="ModelCard.ModelID"/>, which would otherwise blank the preference on selection
    /// and break <see cref="LmKitModelCatalog.FindById"/> preselection.
    /// </summary>
    public string ModelId => _modelIdOverride ?? Card.ModelID;

    /// <summary>Friendly name: the ModelCard's ShortModelName with a recommendation badge appended for the default.</summary>
    public string DisplayName { get; }

    /// <summary>
    /// Approximate file size in megabytes, snapshotted from <see cref="ModelCard.FileSize"/> at
    /// construction. Deliberately a stored value rather than a pass-through: for remote-URI cards
    /// FileSize resolves over the network sync-over-async, so a live read from a XAML binding would
    /// run that resolve on the UI thread and deadlock it.
    /// </summary>
    public int ApproxSizeMb { get; }

    /// <summary>Recommendation tier; drives highlight state and default selection.</summary>
    public LmKitModelTier Tier { get; }

    /// <summary>
    /// True when the model is large enough that CPU inference will be painful and a discrete
    /// GPU is strongly recommended. Heuristic: anything over 2 GB. Smaller models run fine on
    /// CPU for the single-shot command-mapping workload YAAT uses the LLM for.
    /// </summary>
    public bool GpuRecommended { get; }

    /// <summary>Short one-liner shown under the dropdown when this entry is selected.</summary>
    public string Description { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    private bool _isLocallyAvailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    private bool _isDownloading;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    private string _statusMessage = "";

    /// <summary>
    /// True when the Download button should be enabled: the model is NOT already cached and
    /// there is no download in flight. XAML binds directly so the button flips from enabled to
    /// disabled the moment <see cref="IsLocallyAvailable"/> or <see cref="IsDownloading"/>
    /// changes. <c>[NotifyPropertyChangedFor]</c> on the backing fields wires the notifications.
    /// </summary>
    public bool CanDownload => !IsLocallyAvailable && !IsDownloading;

    /// <summary>True when the Delete button should be enabled: model is cached and no download in flight.</summary>
    public bool CanDelete => IsLocallyAvailable && !IsDownloading;

    public LmKitModelEntry(ModelCard card, string displayName, LmKitModelTier tier, string description, string? modelIdOverride)
    {
        Card = card;
        _modelIdOverride = modelIdOverride;
        DisplayName = displayName;
        Tier = tier;
        Description = description;

        // Resolve the network-capable metadata exactly once, here. Catalog construction runs off the
        // UI thread (see LmKitModelCatalog callers), so a remote-URI card's size resolve completes on
        // a thread pool thread where there is no SynchronizationContext to deadlock against.
        long fileSize = card.FileSize;
        ApproxSizeMb = (int)(fileSize / (1024 * 1024));
        GpuRecommended = fileSize > 2L * 1024 * 1024 * 1024;
        _isLocallyAvailable = card.IsLocallyAvailable;
        _statusMessage = _isLocallyAvailable ? "Ready" : $"Not downloaded (~{ApproxSizeMb} MB)";
    }

    /// <summary>
    /// Deletes the cached model file at <see cref="ModelCard.LocalPath"/> and refreshes the
    /// observable state so the UI flips back to the "not downloaded" presentation. LM-Kit has
    /// no public <c>ModelCard.Delete</c> method, so we do the file-level delete ourselves;
    /// <see cref="ModelCard.IsLocallyAvailable"/> is backed by a file-existence check so it
    /// reflects the deletion immediately without any LM-Kit-side cache invalidation.
    ///
    /// Returns false on IO errors — most commonly a sharing violation when the file is mmapped
    /// by a currently-loaded <see cref="LM"/> instance. The UI should surface the
    /// <see cref="StatusMessage"/> in that case so the user knows to unload the model first.
    /// </summary>
    public bool Delete()
    {
        if (!IsLocallyAvailable)
        {
            StatusMessage = "Already deleted";
            return true;
        }

        string path = Card.LocalPath;
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            IsLocallyAvailable = Card.IsLocallyAvailable;
            StatusMessage = IsLocallyAvailable ? $"Delete did not clear {Path.GetFileName(path)}" : $"Deleted (~{ApproxSizeMb} MB freed)";
            return !IsLocallyAvailable;
        }
        catch (IOException ex)
        {
            // Most likely cause on Windows: another process (LocalLlmService / WhisperSttEngine
            // running in the main app) still has the file mmapped. Surface the message so the
            // user understands they need to close the feature before deleting.
            StatusMessage = $"Cannot delete: {ex.Message}";
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            StatusMessage = $"Cannot delete: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Downloads the model to LM-Kit's cache via <see cref="ModelCard.DownloadAsync"/>. Idempotent:
    /// LM-Kit returns immediately when the file already exists locally. Updates the observable
    /// progress / status / local-availability properties so the UI can react without extra wiring.
    /// </summary>
    public async Task<bool> DownloadAsync(CancellationToken ct)
    {
        if (IsDownloading)
        {
            return false;
        }

        IsDownloading = true;
        DownloadProgress = 0;
        StatusMessage = "Starting download...";

        try
        {
            await Card.DownloadAsync(
                    (path, length, read) =>
                    {
                        if (ct.IsCancellationRequested)
                        {
                            return false;
                        }
                        if (length.HasValue && length.Value > 0)
                        {
                            DownloadProgress = (double)read / length.Value;
                            StatusMessage = $"Downloading {DownloadProgress * 100:F0}% ({read / (1024 * 1024)} / {length.Value / (1024 * 1024)} MB)";
                        }
                        else
                        {
                            StatusMessage = $"Downloading {read / (1024 * 1024)} MB";
                        }
                        return true;
                    }
                )
                .ConfigureAwait(true);

            IsLocallyAvailable = Card.IsLocallyAvailable;
            StatusMessage = IsLocallyAvailable ? "Ready" : "Download did not complete";
            return IsLocallyAvailable;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Download cancelled";
            return false;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Download failed: {ex.Message}";
            return false;
        }
        finally
        {
            IsDownloading = false;
            DownloadProgress = 0;
        }
    }
}

/// <summary>
/// Runtime catalog of LM-Kit STT and LLM models exposed to YAAT's Settings UI. Unlike a
/// hand-rolled static list, this queries <see cref="ModelCard.GetPredefinedModelCards"/> at
/// construction time so LM-Kit catalog additions automatically appear in YAAT without code
/// changes. Filters:
/// <list type="bullet">
///   <item><description>STT entries: must have <see cref="ModelCapabilities.SpeechToText"/>.</description></item>
///   <item><description>LLM entries: must have <see cref="ModelCapabilities.TextGeneration"/> AND
///     <see cref="ModelCapabilities.Chat"/>; excluded if the model's primary focus is Vision /
///     OCR / Translation (YAAT uses the LLM only for text-only canonical-command mapping); file
///     size between 500 MB and 16 GB (below 500 MB the model is too small for grammar-constrained
///     instruction following, above 16 GB it's impractical for typical dev boxes).</description></item>
/// </list>
/// The validated defaults (the ATC-fine-tuned Whisper medium for STT — a non-predefined URI
/// entry, see <see cref="RecommendedWhisperId"/> — and <c>gemma4:e4b</c> for LLM) are flagged as
/// <see cref="LmKitModelTier.Recommended"/>. The full filtered set stays available; the UI
/// preselects the recommended entry when no user preference exists.
/// </summary>
public static class LmKitModelCatalog
{
    private static readonly ILogger Log = AppLog.CreateLogger(nameof(LmKitModelCatalog));

    /// <summary>
    /// Validated default Whisper model source. Preselected in the picker. This is NOT an LM-Kit
    /// curated ID — it's jacktol's ATC-domain Whisper-medium fine-tune (ggml conversion by
    /// borisdiakur, MIT), loaded via <see cref="WhisperSttEngine"/>'s URI path and cached by
    /// LM-Kit like any curated model. A/B on the real-mic eval corpus (2026-07-30) measured
    /// mean WER 8.3% vs 18.1% for <c>whisper-large-turbo3</c>, with faster warm inference
    /// (~230 ms vs ~370 ms) at a smaller download — and it natively resolves the ATC-cadence
    /// mishears ("descendant maintain", "to 7-0") the generic model needed deterministic
    /// recovery passes for.
    /// </summary>
    public const string RecommendedWhisperId =
        "https://huggingface.co/borisdiakur/whisper-finetuned-for-ATC-ggml/resolve/main/whisper-medium-v3-finetuned-for-ATC-ggml.bin";

    /// <summary>Validated default LLM model ID. Preselected in the picker.</summary>
    public const string RecommendedLlmId = "gemma4:e4b";

    /// <summary>
    /// Builds the Whisper STT catalog, sorted by size ascending (tiny → large). The Whisper set
    /// is small (7 entries) and all share the "OpenAI Whisper" prefix, so size-order reads more
    /// naturally than alphabetical for this picker.
    /// </summary>
    public static ObservableCollection<LmKitModelEntry> BuildWhisperCatalog()
    {
        ObservableCollection<LmKitModelEntry> catalog = BuildCatalog(
            // whisper-large-turbo3 is deliberately delisted: it was the pre-ATC-fine-tune
            // default, and leaving it in the picker invites users back onto a model the corpus
            // A/B showed losing on every axis (WER, latency, download size). A saved preference
            // that still points at it keeps loading — the engine accepts any curated ID — the
            // picker just shows no selection for it, like any other custom source.
            predicate: card =>
                card.Capabilities.HasFlag(ModelCapabilities.SpeechToText)
                && !string.Equals(card.ModelID, "whisper-large-turbo3", StringComparison.OrdinalIgnoreCase),
            recommendedId: RecommendedWhisperId,
            descriptionFor: DescribeWhisper,
            sorter: cards => cards.OrderBy(c => c.FileSize)
        );

        // The recommended STT model is not in LM-Kit's predefined catalog — it's an ATC-domain
        // fine-tune loaded by URI (see RecommendedWhisperId). Build its ModelCard explicitly and
        // put it first so the picker leads with the recommendation. Guarded separately from
        // BuildCatalog's try/catch: a failure here (bad URI parse, LM-Kit internals) must not
        // discard the predefined entries.
        try
        {
            var card = new ModelCard(new Uri(RecommendedWhisperId));
            catalog.Insert(
                0,
                new LmKitModelEntry(
                    card,
                    displayName: "Whisper Medium · ATC fine-tune ★ Recommended",
                    LmKitModelTier.Recommended,
                    description: "jacktol ATC-domain fine-tune (ggml conversion, MIT) · trained on ATC radio corpora · ~1,463 MB",
                    modelIdOverride: RecommendedWhisperId
                )
            );
        }
        catch (Exception ex)
        {
            Log.FailedToAddTheRecommendedATC(ex);
        }

        return catalog;
    }

    /// <summary>
    /// Builds the LLM catalog filtered for YAAT-relevant instruction-following models, sorted
    /// alphabetically by family name then by size ascending within each family. This keeps
    /// variants of the same model family (e.g. four Google Gemma 4 entries) grouped together in
    /// the picker so the user can compare sizes without scrolling past unrelated entries.
    /// </summary>
    public static ObservableCollection<LmKitModelEntry> BuildLlmCatalog()
    {
        return BuildCatalog(
            predicate: card =>
            {
                ModelCapabilities cap = card.Capabilities;
                if (!cap.HasFlag(ModelCapabilities.TextGeneration) || !cap.HasFlag(ModelCapabilities.Chat))
                {
                    return false;
                }
                // Exclude OCR and Translation primaries — they're tuned for different workloads
                // and bring no advantage for command mapping. We KEEP models that have Vision as
                // a secondary capability (e.g. gemma3:4b) because their text generation is still
                // good for our use case.
                if (cap.HasFlag(ModelCapabilities.OCR) || cap.HasFlag(ModelCapabilities.Translation))
                {
                    return false;
                }
                // Size bounds: 500 MB floor (below this the model is too small for reliable
                // grammar-constrained instruction following), 16 GB ceiling (too large for
                // typical dev hardware).
                long sizeMb = card.FileSize / (1024 * 1024);
                return sizeMb is >= 500 and <= 16_384;
            },
            recommendedId: RecommendedLlmId,
            descriptionFor: DescribeLlm,
            sorter: cards => cards.OrderBy(c => c.ShortModelName ?? c.ModelID, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.FileSize)
        );
    }

    private static ObservableCollection<LmKitModelEntry> BuildCatalog(
        Func<ModelCard, bool> predicate,
        string recommendedId,
        Func<ModelCard, string> descriptionFor,
        Func<IEnumerable<ModelCard>, IOrderedEnumerable<ModelCard>> sorter
    )
    {
        var result = new ObservableCollection<LmKitModelEntry>();
        try
        {
            List<ModelCard> cards = ModelCard.GetPredefinedModelCards();
            foreach (ModelCard card in sorter(cards.Where(predicate)))
            {
                bool isRecommended = string.Equals(card.ModelID, recommendedId, StringComparison.OrdinalIgnoreCase);
                LmKitModelTier tier = isRecommended ? LmKitModelTier.Recommended : LmKitModelTier.Standard;
                string shortName = card.ShortModelName ?? card.ModelName ?? card.ModelID;
                string? paramLabel = FormatParameterCount(card.ParameterCount);
                // Parameter count disambiguates same-family variants (four "Google Gemma 4" entries
                // at different sizes all share ShortModelName). The middle-dot separator keeps the
                // format readable in the dropdown without looking like a code identifier.
                string baseName = paramLabel is null ? shortName : $"{shortName} · {paramLabel}";
                string displayName = isRecommended ? $"{baseName} ★ Recommended" : baseName;
                result.Add(new LmKitModelEntry(card, displayName, tier, descriptionFor(card), modelIdOverride: null));
            }
        }
        catch (Exception ex)
        {
            Log.FailedToBuildLMKitModel(ex);
        }
        return result;
    }

    /// <summary>
    /// Formats a raw parameter count as a short human-readable label: <c>5.1B</c> for 5.1 billion,
    /// <c>760M</c> for 760 million, <c>72M</c> for 72 million, and so on. Returns null when the
    /// parameter count is missing or zero (should never happen for real <see cref="ModelCard"/>
    /// entries but we defend against bad metadata). <see cref="ModelCard.ParameterCount"/> is a
    /// <c>ulong</c> so the parameter type matches to avoid an unnecessary cast at every call site.
    /// </summary>
    private static string? FormatParameterCount(ulong count)
    {
        if (count == 0)
        {
            return null;
        }
        if (count >= 1_000_000_000)
        {
            return $"{count / 1_000_000_000.0:F1}B";
        }
        if (count >= 1_000_000)
        {
            return $"{count / 1_000_000:F0}M";
        }
        return count.ToString(CultureInfo.InvariantCulture);
    }

    private static string DescribeWhisper(ModelCard card)
    {
        long sizeMb = card.FileSize / (1024 * 1024);
        return $"{card.Publisher} · {card.License} · {card.ParameterCount / 1_000_000:N0} M parameters · {sizeMb:N0} MB";
    }

    private static string DescribeLlm(ModelCard card)
    {
        long sizeMb = card.FileSize / (1024 * 1024);
        var caps = new List<string>();
        if (card.Capabilities.HasFlag(ModelCapabilities.Reasoning))
        {
            caps.Add("Reasoning");
        }
        if (card.Capabilities.HasFlag(ModelCapabilities.ToolsCall))
        {
            caps.Add("ToolsCall");
        }
        if (card.Capabilities.HasFlag(ModelCapabilities.Math))
        {
            caps.Add("Math");
        }
        string capStr = caps.Count > 0 ? $" · {string.Join(", ", caps)}" : string.Empty;
        return $"{card.Publisher} · {card.License} · {card.ParameterCount / 1_000_000_000.0:F1} B parameters · {sizeMb:N0} MB{capStr}";
    }

    /// <summary>
    /// Finds the entry in <paramref name="catalog"/> whose <see cref="LmKitModelEntry.ModelId"/>
    /// matches <paramref name="modelId"/> case-insensitively. Returns null when the stored
    /// preference is a custom file path or URI not in the catalog — callers should treat null as
    /// "user has a custom source, leave the dropdown unselected" rather than an error.
    /// </summary>
    public static LmKitModelEntry? FindById(IEnumerable<LmKitModelEntry> catalog, string modelId) =>
        catalog.FirstOrDefault(e => string.Equals(e.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Snapshot of the GPUs LM-Kit can see at runtime, used by the Settings UI to tell the user
/// whether the heavy catalog entries will actually accelerate. Computed lazily on first access
/// via <see cref="LMKit.Hardware.Gpu.GpuDeviceInfo.Devices"/>.
/// </summary>
public sealed record LmKitGpuSnapshot(IReadOnlyList<LmKitGpuDevice> Devices, bool IsResolved)
{
    /// <summary>
    /// Placeholder shown while detection runs on a background thread. Distinct from a resolved
    /// empty result so the panel says "detecting" rather than claiming there is no GPU.
    /// </summary>
    public static LmKitGpuSnapshot Pending { get; } = new([], IsResolved: false);

    /// <summary>True when LM-Kit detected at least one CUDA / Vulkan / Metal GPU device.</summary>
    public bool HasGpu => Devices.Count > 0;

    /// <summary>
    /// Free VRAM on the first detected GPU, in MB, or 0 when no GPU is detected. UI uses this
    /// to flag heavy LLM catalog entries as too large for the user's hardware.
    /// </summary>
    public int LargestFreeVramMb => Devices.Count == 0 ? 0 : Devices.Max(d => d.FreeMemoryMb);

    /// <summary>One-line summary suitable for a Settings panel header.</summary>
    public string Summary
    {
        get
        {
            if (!IsResolved)
            {
                return "Detecting GPUs…";
            }
            if (Devices.Count == 0)
            {
                return "No compatible GPU detected — models will run on CPU.";
            }
            if (Devices.Count == 1)
            {
                LmKitGpuDevice d = Devices[0];
                return $"GPU detected: {d.Description} ({d.FreeMemoryMb} MB free / {d.TotalMemoryMb} MB total)";
            }
            return $"{Devices.Count} GPUs detected. Largest free VRAM: {LargestFreeVramMb} MB.";
        }
    }
}

/// <summary>
/// One GPU device LM-Kit can see, projected from <see cref="LMKit.Hardware.Gpu.GpuDeviceInfo"/>
/// into a UI-friendly shape that doesn't leak LMKit types into the view layer.
/// </summary>
public sealed record LmKitGpuDevice(string Name, string Description, string DeviceType, int TotalMemoryMb, int FreeMemoryMb);

/// <summary>
/// Helper that wraps <see cref="LMKit.Hardware.Gpu.GpuDeviceInfo.Devices"/> in a defensive
/// try/catch so a startup-time enumeration failure can't crash the Settings UI. LM-Kit's device
/// enumeration touches native code on first call (CUDA driver, Vulkan loader); on a machine with
/// broken drivers this can throw, and we want the Settings panel to gracefully say "no GPU"
/// instead of dying.
/// </summary>
public static class LmKitGpuDetector
{
    public static LmKitGpuSnapshot Detect()
    {
        try
        {
            IReadOnlyList<GpuDeviceInfo> devices = LMKit.Hardware.Gpu.GpuDeviceInfo.Devices;
            var projected = new List<LmKitGpuDevice>(capacity: devices.Count);
            foreach (GpuDeviceInfo? d in devices)
            {
                projected.Add(
                    new LmKitGpuDevice(
                        Name: d.DeviceName ?? "<unknown>",
                        Description: d.DeviceDescription ?? "<no description>",
                        DeviceType: d.DeviceType.ToString(),
                        TotalMemoryMb: (int)(d.TotalMemorySize / (1024 * 1024)),
                        FreeMemoryMb: (int)(d.FreeMemorySize / (1024 * 1024))
                    )
                );
            }
            return new LmKitGpuSnapshot(projected, IsResolved: true);
        }
        catch
        {
            // Driver / loader / initialization failure — fall back to "no GPU detected" so the
            // UI keeps working. We deliberately swallow the exception type because it's library
            // internals (CudaInteropException, dependency load failures) the user can't act on.
            return new LmKitGpuSnapshot([], IsResolved: true);
        }
    }
}

internal static partial class LmKitModelCatalogLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to add the recommended ATC Whisper entry to the catalog")]
    internal static partial void FailedToAddTheRecommendedATC(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to build LM-Kit model catalog")]
    internal static partial void FailedToBuildLMKitModel(this ILogger logger, Exception ex);
}

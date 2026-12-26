using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services.Speech;

namespace Yaat.Client.ViewModels;

/// <summary>
/// One card of the Settings > Speech model picker: a model of the download manifest, with its download state and commands, or
/// the legacy Whisper engine, which downloads its sizes from LM-Kit elsewhere.
/// </summary>
public sealed partial class SttModelCardViewModel : ObservableObject, IDisposable
{
    /// <summary>The measured line of a card whose model, in the selected mode and device, the last benchmark run did not measure.</summary>
    public const string NotMeasuredText = "Not measured: run the benchmark";

    /// <summary>The int8 card's note.</summary>
    private const string Int8NoteText =
        "Less accurate than fp32: it gets more words and callsigns wrong. Pick it when memory or download size matters more.";

    private const string LicenceFileName = "LICENSE";

    private static readonly ILogger Log = AppLog.CreateLogger<SttModelCardViewModel>();

    /// <summary>The upstream page (the published model card) each manifest model's licence link opens before the model is downloaded.</summary>
    private static readonly Dictionary<string, string> UpstreamPages = new(StringComparer.Ordinal)
    {
        ["rasr-parakeet-v2-fp32"] = "https://huggingface.co/twangodev/rasr-parakeet-v2",
        ["rasr-parakeet-v2-int8"] = "https://huggingface.co/twangodev/rasr-parakeet-v2",
    };

    private readonly SttModelDownload? _model;
    private readonly SttModelInstaller? _installer;
    private readonly string _modelRoot;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>The measured latency and memory line, for the mode and device Settings has selected; Settings sets it.</summary>
    [ObservableProperty]
    private string _measuredText = NotMeasuredText;

    private SttModelCardViewModel(
        SttEngine engine,
        string title,
        string tag,
        string sizeText,
        SttModelDownload? model,
        SttModelInstaller? installer,
        string modelRoot,
        UiThreadMirror? install
    )
    {
        Engine = engine;
        Title = title;
        Tag = tag;
        SizeText = sizeText;
        _model = model;
        _installer = installer;
        _modelRoot = modelRoot;
        Install = install;
        install?.PropertyChanged += OnInstallChanged;
    }

    /// <summary>The engine this card selects.</summary>
    public SttEngine Engine { get; }

    /// <summary>The card's name: <c>rasr-parakeet v2 · fp32</c>.</summary>
    public string Title { get; }

    /// <summary>The subtle tag beside the name: <c>Default</c>, <c>Legacy</c>, or empty.</summary>
    public string Tag { get; }

    /// <summary>The download size: <c>2.55 GB</c>.</summary>
    public string SizeText { get; }

    /// <summary>Where the model runs best: <c>GPU, or a fast CPU</c>; empty for Whisper.</summary>
    public string BestOnText =>
        Engine switch
        {
            SttEngine.RasrV2Fp32 => "GPU, or a fast CPU",
            SttEngine.RasrV2Int8 => "CPU with little memory",
            _ => "",
        };

    /// <summary>The card's note: the legacy Whisper card's and the int8 card's; null for fp32.</summary>
    public string? NoteText =>
        Engine switch
        {
            SttEngine.Whisper => "One hypothesis only, so accurate mode is unavailable. Removed in a later release.",
            SttEngine.RasrV2Int8 => Int8NoteText,
            _ => null,
        };

    /// <summary>Whether this is the legacy Whisper card, which has no Accurate mode and no download here.</summary>
    public bool IsWhisper => Engine == SttEngine.Whisper;

    /// <summary>Whether the card carries "Built with Llama": the rasr models, released under the Llama 3.2 Community License.</summary>
    public bool UsesLlama => !IsWhisper;

    /// <summary>The model installer's state on the UI thread; null for Whisper.</summary>
    public UiThreadMirror? Install { get; }

    /// <summary>
    /// The state line: <c>Ready (2.55 GB on disk)</c>, <c>1.1 of 2.55 GB</c> while downloading, why a download was refused, else
    /// the size; empty for Whisper.
    /// </summary>
    public string StateText =>
        ((Install is null) || (_model is null)) ? ""
        : Install.IsInstalled ? SttSizeText.Ready(_model.TotalBytes)
        : Install.IsBusy ? SttSizeText.Progress(Install.Progress, _model.TotalBytes)
        : SttModelInstaller.IsRefusal(Install.StatusMessage) ? Install.StatusMessage
        : SizeText;

    /// <summary>A card for a manifest model, its installer mirrored with <paramref name="post"/>.</summary>
    /// <param name="engine">The engine the model runs as.</param>
    /// <param name="model">The manifest model.</param>
    /// <param name="installer">The model's app-lifetime installer.</param>
    /// <param name="modelRoot">The folder the model installs under.</param>
    /// <param name="isDefault">Whether this is the engine fresh preferences select.</param>
    /// <param name="post">Queues a callback on the UI thread.</param>
    public static SttModelCardViewModel ForModel(
        SttEngine engine,
        SttModelDownload model,
        SttModelInstaller installer,
        string modelRoot,
        bool isDefault,
        Action<Action> post
    ) =>
        new(
            engine,
            TitleOf(engine),
            isDefault ? "Default" : "",
            SttSizeText.Total(model.TotalBytes),
            model,
            installer,
            modelRoot,
            UiThreadMirror.Of(installer, post)
        );

    /// <summary>The legacy Whisper card.</summary>
    public static SttModelCardViewModel ForWhisper() =>
        new(SttEngine.Whisper, TitleOf(SttEngine.Whisper), "Legacy", "Per Whisper size, from LM-Kit", null, null, "", null);

    /// <summary>Stops mirroring the installer, which keeps running after Settings closes.</summary>
    public void Dispose()
    {
        if (Install is not null)
        {
            Install.PropertyChanged -= OnInstallChanged;
            Install.Dispose();
        }
    }

    /// <summary>
    /// Why Accurate mode cannot run for <paramref name="engine"/>, or null when it can. The one copy of the rule: Settings
    /// shows it beside the Accurate radio, and Speech Debug reads it to name the mode speech recognition runs in.
    /// </summary>
    /// <param name="engine">The model the preferences save.</param>
    /// <param name="nbest">Whether the sherpa-onnx native can run Accurate mode, and why not when it cannot.</param>
    internal static string? AccurateUnavailableReason(SttEngine engine, (bool Available, string? Reason) nbest) =>
        (engine == SttEngine.Whisper) ? SherpaNativeLoader.WhisperAccurateReason
        : nbest.Available ? null
        : nbest.Reason;

    /// <summary>
    /// The mode speech recognition runs in: the saved mode, or Fast when Accurate cannot run for
    /// <paramref name="accurateUnavailableReason"/>.
    /// </summary>
    /// <param name="saved">The mode the preferences save.</param>
    /// <param name="accurateUnavailableReason">Why Accurate cannot run, or null when it can.</param>
    internal static SttMode EffectiveMode(SttMode saved, string? accurateUnavailableReason) =>
        ((saved == SttMode.Accurate) && (accurateUnavailableReason is not null)) ? SttMode.Fast : saved;

    public static string TitleOf(SttEngine engine) =>
        engine switch
        {
            SttEngine.RasrV2Fp32 => "rasr-parakeet v2 · fp32",
            SttEngine.RasrV2Int8 => "rasr-parakeet v2 · int8",
            SttEngine.Whisper => "Whisper (LM-Kit)",
            _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unknown speech-recognition engine"),
        };

    private bool CanDownload() => Install is { IsBusy: false, IsInstalled: false };

    private bool CanCancelDownload() => Install is { IsBusy: true };

    private bool CanDelete() => Install is { IsBusy: false, IsInstalled: true };

    private bool CanViewLicence() => (_model is not null) && ((Install?.IsInstalled == true) || UpstreamPages.ContainsKey(_model.Id));

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (_installer is null)
        {
            return;
        }
        // No token of this card's: the installer's own Cancel stops the download from any later Settings window too.
        try
        {
            await _installer.InstallAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Log.TheDownloadWasCancelled(Title);
        }
        catch (Exception ex)
        {
            // The installer logged the failure (or the refusal) and set its StatusMessage; StateText shows a refusal.
            Log.TheDownloadDidNotComplete(ex, Title);
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelDownload))]
    private void CancelDownload() => _installer?.Cancel();

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync()
    {
        if (_installer is null)
        {
            return;
        }
        try
        {
            await _installer.DeleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log.RemovingTheModelFailed(ex, Title);
        }
    }

    [RelayCommand(CanExecute = nameof(CanViewLicence))]
    private void ViewLicence()
    {
        if (_model is null)
        {
            return;
        }
        string? page = UpstreamPages.GetValueOrDefault(_model.Id);
        if (Install?.IsInstalled == true)
        {
            string licence = Path.Combine(SttModelInstaller.ModelDir(_modelRoot, _model.Id), LicenceFileName);
            try
            {
                Process.Start(new ProcessStartInfo { FileName = licence, UseShellExecute = true });
                return;
            }
            catch (Win32Exception ex)
            {
                // LICENSE has no extension, so the shell may have nothing to open it with; the upstream page carries the licence too.
                Log.OpeningTheLicenceFailedOpeningIts(ex, Title, licence);
            }
        }
        if (page is not null)
        {
            ShellOpen(page);
        }
    }

    private void ShellOpen(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.OpeningTheLicenceFailed(ex, Title, target);
        }
    }

    private void OnInstallChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(StateText));
        DownloadCommand.NotifyCanExecuteChanged();
        CancelDownloadCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        ViewLicenceCommand.NotifyCanExecuteChanged();
    }
}

internal static partial class SttModelCardViewModelLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "The {Model} download was cancelled")]
    internal static partial void TheDownloadWasCancelled(this ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The {Model} download did not complete")]
    internal static partial void TheDownloadDidNotComplete(this ILogger logger, Exception ex, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the {Model} model failed")]
    internal static partial void RemovingTheModelFailed(this ILogger logger, Exception ex, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Opening the {Model} licence {Target} failed; opening its upstream page instead")]
    internal static partial void OpeningTheLicenceFailedOpeningIts(this ILogger logger, Exception ex, string model, string target);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Opening the {Model} licence {Target} failed")]
    internal static partial void OpeningTheLicenceFailed(this ILogger logger, Exception ex, string model, string target);
}

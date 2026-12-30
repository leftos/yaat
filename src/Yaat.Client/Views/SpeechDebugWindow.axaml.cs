using Avalonia.Controls;
using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Yaat.Client.Logging;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views;

/// <summary>
/// Speech-recognition debugger window. Master-detail layout:
/// <list type="bullet">
///   <item>Left: scrollable list of recent push-to-talk sessions (always populated).</item>
///   <item>Right: per-session detail — playback for sessions with saved audio, expandable
///         pipeline trace, scenario context snapshot, and Export / Delete actions.</item>
/// </list>
/// Opt-in capture is gated by <see cref="UserPreferences.SpeechSampleCaptureEnabled"/> — the
/// header pill makes the current state visible at a glance, and a Settings shortcut deep-links
/// to the right tab without forcing the user to navigate manually.
/// </summary>
public sealed partial class SpeechDebugWindow : Window, IDisposable
{
    private static readonly ILogger Log = AppLog.CreateLogger<SpeechDebugWindow>();

    private readonly SpeechDebugViewModel? _viewModel;
    private WaveOutEvent? _waveOut;
    private WaveFileReader? _waveReader;
    private bool _disposed;

    public SpeechDebugWindow()
    {
        InitializeComponent();
        WireCommonButtons();
    }

    public SpeechDebugWindow(SpeechRecognitionService service, SpeechSampleStore sampleStore, UserPreferences preferences)
        : this()
    {
        _viewModel = new SpeechDebugViewModel(service, sampleStore, preferences);
        DataContext = _viewModel;

        new WindowGeometryHelper(this, preferences, "SpeechDebug", 1120, 720).Restore();

        Closed += (_, _) => Dispose();
    }

    /// <summary>Stops playback and disposes the view model; called when the window closes. Harmless when called again.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        DisposePlayback();
        _viewModel?.Dispose();
    }

    private void WireCommonButtons()
    {
        // Only wire buttons that live in the Window's main chrome here — the detail-pane buttons
        // (Play / Stop / Export this sample) are inside a DataTemplate and aren't present in the
        // visual tree at ctor time. Those are wired via Click="…" attributes in the XAML, which
        // Avalonia resolves against this class each time the template inflates.
        Button? closeBtn = this.FindControl<Button>("CloseButton");
        closeBtn?.Click += (_, _) => Close();

        Button? settingsBtn = this.FindControl<Button>("SettingsButton");
        settingsBtn?.Click += OnSettingsClick;

        Button? exportSelectedBtn = this.FindControl<Button>("ExportSelectedButton");
        exportSelectedBtn?.Click += OnExportSelectedClick;
    }

    /// <summary>
    /// Raised by the Settings button. The window that opened Speech Debug shows Settings on its Speech
    /// section, so the live preview and the refresh after Apply run as they do from Tools › Settings.
    /// </summary>
    public event Action? SettingsRequested;

    private void OnSettingsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SettingsRequested?.Invoke();

    public void OnPlayClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        string? path = _viewModel?.SelectedRow?.Sample?.AudioPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        DisposePlayback();

        try
        {
            _waveReader = new WaveFileReader(path);
            _waveOut = new WaveOutEvent();
            _waveOut.Init(_waveReader);
            _waveOut.PlaybackStopped += (_, args) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    string? cause = args.Exception?.Message.TrimEnd('.');
                    SetPlaybackStatus(cause is null ? string.Empty : $"Could not play the recording: {cause}.");
                    DisposePlayback();
                });
            };
            _waveOut.Play();
            SetPlaybackStatus($"Playing… ({_waveReader.TotalTime.TotalSeconds:F1}s)");
        }
        catch (Exception ex)
        {
            Log.FailedToPlaySpeechSample(ex, path);
            SetPlaybackStatus("Could not play the recording: yaat-client.log has the reason.");
            DisposePlayback();
        }
    }

    public void OnStopClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _waveOut?.Stop();
        SetPlaybackStatus(string.Empty);
    }

    public async void OnExportSingleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel?.SelectedRow?.Sample is null)
        {
            return;
        }

        SpeechSampleEntry sample = _viewModel.SelectedRow.Sample;
        string? path = await PromptForBundlePath($"{sample.Id}.yaat-speech-sample.zip");
        if (path is null)
        {
            return;
        }

        bool ok = _viewModel.ExportSingle(path);
        if (!ok)
        {
            Log.SingleSampleExportToReturnedFalse(path);
        }
    }

    private async void OnExportSelectedClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null || _viewModel.SelectedForExportCount == 0)
        {
            return;
        }

        string defaultName = $"yaat-speech-samples-{DateTime.UtcNow:yyyyMMdd-HHmmss}.yaat-speech-sample.zip";
        string? path = await PromptForBundlePath(defaultName);
        if (path is null)
        {
            return;
        }

        int written = _viewModel.ExportSelectedBundle(path);
        Log.ExportedSpeechSamplesTo(written, path);
    }

    private async Task<string?> PromptForBundlePath(string suggestedName)
    {
        string? path = await FilePickerFactory
            .Create(this)
            .SaveFileAsync(
                new SaveFileOptions(
                    Title: "Export Speech Recordings",
                    SuggestedFileName: suggestedName,
                    Filters: [new FilePickerFilter("YAAT speech sample", ["*.yaat-speech-sample.zip", "*.zip"])],
                    DefaultExtension: "zip"
                )
            );

        return string.IsNullOrEmpty(path) ? null : path;
    }

    private void SetPlaybackStatus(string text) => _viewModel?.PlaybackStatus = text;

    private void DisposePlayback()
    {
        try
        {
            _waveOut?.Dispose();
        }
        catch (Exception ex)
        {
            Log.WaveOutDisposeThrew(ex);
        }
        try
        {
            _waveReader?.Dispose();
        }
        catch (Exception ex)
        {
            Log.WaveFileReaderDisposeThrew(ex);
        }
        _waveOut = null;
        _waveReader = null;
    }
}

internal static partial class SpeechDebugWindowLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to play speech sample {Path}")]
    internal static partial void FailedToPlaySpeechSample(this ILogger logger, Exception ex, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Single-sample export to {Path} returned false")]
    internal static partial void SingleSampleExportToReturnedFalse(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Count} speech samples to {Path}")]
    internal static partial void ExportedSpeechSamplesTo(this ILogger logger, int count, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "WaveOut dispose threw")]
    internal static partial void WaveOutDisposeThrew(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "WaveFileReader dispose threw")]
    internal static partial void WaveFileReaderDisposeThrew(this ILogger logger, Exception ex);
}

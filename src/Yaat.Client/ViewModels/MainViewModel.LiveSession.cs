using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Yaat.Client.Services;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Live-traffic sessions: opening one at a position/airport (no authored scenario), and the LIVE / PAUSED / PLAYBACK
/// badge with the "Go Live" action that rejoins real time from a pause or a scrub. The server owns the state; this
/// partial only mirrors <c>IsLiveSession</c> from the three scenario-activation DTOs and derives the display from it.
/// </summary>
public partial class MainViewModel
{
    public const string LiveBadgeColor = "#2F6F3E";
    public const string PausedBadgeColor = "#8A6D1F";
    public const string PlaybackBadgeColor = "#553A8C";
    public const string FeedLostBadgeColor = "#8C2F2F";

    /// <summary>The active scenario was synthesized for a live-traffic session (server-computed; never set locally).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveSessionBadgeText))]
    [NotifyPropertyChangedFor(nameof(LiveSessionBadgeBrush))]
    [NotifyPropertyChangedFor(nameof(ShowGoLive))]
    [NotifyPropertyChangedFor(nameof(ShowPlaybackBadge))]
    [NotifyPropertyChangedFor(nameof(ShowTakeControl))]
    private bool _isLiveSession;

    /// <summary>Mentor/instructor in a room, on a server whose feed is configured.</summary>
    public bool CanStartLiveSession => CanLoadScenario && LiveTrafficAvailable;

    // What the greyed Start live session item says it needs; the Scenario menu's load items say the same.
    private const string LoadScenarioNeeds = "Needs a mentor or instructor, and a room where no scenario is loading.";

    public string StartLiveSessionToolTip =>
        LiveTrafficAvailable
            ? "Starts a session in this room at a position you choose, with real traffic from the SWIM feed. " + LoadScenarioNeeds
            : "Live traffic is not enabled on this server.";

    /// <summary>
    /// LIVE while running on the feed, LIVE −mm:ss while replaying behind real time, PREPARING while the replay's lead-in
    /// runs; PAUSED / PLAYBACK while the room is off real time; feed loss is called out.
    /// </summary>
    public string LiveSessionBadgeText =>
        DescribeLiveSession(
            IsLiveSession,
            IsPaused,
            IsPlaybackMode,
            LiveTrafficStatus?.Connected == true,
            LiveTrafficStatus?.BehindSeconds,
            LiveTrafficStatus?.Preparing == true
        );

    public string LiveSessionBadgeBrush =>
        IsPlaybackMode ? PlaybackBadgeColor
        : IsPaused ? PausedBadgeColor
        : LiveTrafficStatus?.Preparing == true ? PausedBadgeColor
        : LiveTrafficStatus?.Connected == true ? LiveBadgeColor
        : FeedLostBadgeColor;

    /// <summary>The room stands behind real time (replaying the raw log): Go Live is offered even while running.</summary>
    public bool IsBehindRealTime => IsLiveSession && LiveTrafficStatus?.BehindSeconds is not null;

    /// <summary>The feed instant the room stands at, for the DVR flyout; null while live traffic is off.</summary>
    public DateTimeOffset? LiveFeedTimeUtc => LiveTrafficStatus?.FeedTimeUtc;

    public string LiveFeedTimeText => LiveFeedTimeUtc is { } t ? $"{t:HH:mm:ss}Z" : "—";

    /// <summary>The generic PLAYBACK badge belongs to scenario rooms; a live session shows its own badge instead.</summary>
    public bool ShowPlaybackBadge => IsPlaybackMode && !IsLiveSession;

    public bool ShowTakeControl => IsPlaybackMode && !IsLiveSession;

    /// <summary>"Go Live" is offered whenever a live session is off real time — in playback, paused, or replaying behind.</summary>
    public bool ShowGoLive => IsLiveSession && (IsPlaybackMode || IsPaused || LiveTrafficStatus?.BehindSeconds is not null);

    public static string DescribeLiveSession(
        bool isLiveSession,
        bool isPaused,
        bool isPlaybackMode,
        bool feedConnected,
        double? behindSeconds,
        bool preparing
    )
    {
        if (!isLiveSession)
        {
            return "";
        }

        if (isPlaybackMode)
        {
            return "PLAYBACK";
        }

        if (isPaused)
        {
            return "PAUSED";
        }

        if (preparing)
        {
            return "PREPARING";
        }

        if (behindSeconds is { } behind && behind >= 1)
        {
            var span = TimeSpan.FromSeconds(behind);
            string text =
                span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:D2}:{span.Seconds:D2}" : $"{span.Minutes:D2}:{span.Seconds:D2}";
            return feedConnected ? $"LIVE −{text}" : $"LIVE −{text} · feed lost";
        }

        return feedConnected ? "LIVE" : "LIVE · feed lost";
    }

    /// <summary>The raw-log span the server can replay; fetched when the DVR flyout opens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LiveWindowText))]
    private LiveTrafficWindowDto? _liveTrafficWindow;

    public string LiveWindowText =>
        LiveTrafficWindow is { Available: true, StartUtc: { } start, EndUtc: { } end }
            ? $"Feed log: {start:HH:mm}Z – {end:HH:mm}Z · {LiveTrafficWindow.ActiveReplays}/{LiveTrafficWindow.MaxReplays} rooms replaying"
            : LiveTrafficWindow?.Reason ?? "Feed log: unknown";

    public async Task RefreshLiveTrafficWindowAsync()
    {
        try
        {
            LiveTrafficWindow = await _connection.GetLiveTrafficWindowAsync();
        }
        catch (Exception ex)
        {
            _log.LiveTrafficWindowQueryFailed(ex);
            LiveTrafficWindow = new LiveTrafficWindowDto(false, null, null, 0, 0, ex.Message);
        }
    }

    /// <summary>Stands the room at a feed instant inside the window; the server drops every non-shadow aircraft and re-acquires the shadows there.</summary>
    public async Task SeekLiveTrafficAsync(DateTimeOffset feedUtc)
    {
        try
        {
            StatusText = $"Moving live traffic to {feedUtc:HH:mm:ss}Z…";
            CommandResultDto result = await _connection.SeekLiveTrafficAsync(feedUtc);
            StatusText = result.Success
                ? $"Live traffic at {feedUtc:HH:mm:ss}Z"
                : (result.Message ?? FailureText.CouldNot("move live traffic to that time", reason: null));
        }
        catch (Exception ex)
        {
            _log.LiveTrafficSeekFailed(ex);
            StatusText = FailureText.CouldNot("move live traffic to that time", ex);
        }
    }

    /// <summary>
    /// Opens a live session at the picked position/airport. On success the returned load result is applied like any
    /// scenario load, the choice is remembered for the next picker, and live weather is fetched so the room's METARs
    /// and winds match the real traffic on the scope.
    /// </summary>
    public async Task StartLiveSessionAsync(LiveSessionChoice choice)
    {
        LoadOverlay.BeginLocal("Live session");
        try
        {
            StatusText = $"Starting live session at {choice.PositionLabel} / {choice.AirportId}…";
            LoadScenarioResultDto result = await _connection.StartLiveSessionAsync(
                new LiveSessionRequestDto(choice.PositionId, choice.AirportId, choice.CeilingFt, choice.StartUtc, choice.Filter)
            );
            if (result.Success || (result.Steps.Count > 0))
            {
                LoadOverlay.ApplyResult(result);
            }
            else
            {
                LoadOverlay.ApplyRefusal();
            }

            if (!result.Success)
            {
                string reason = result.Warnings.FirstOrDefault() ?? "Live session refused";
                _log.LiveSessionRefused(reason);
                StatusText = reason;
                AddSystemEntry($"Live session refused: {reason}");
                return;
            }

            ApplyScenarioResult(result);
            _preferences.SetLastLiveSession(choice);
            _log.LiveSessionStarted(result.Name, result.ScenarioId);

            StatusText = $"Live session: {result.Name}";
            AddSystemEntry($"Live session started: {result.Name}");

            if (LoadLiveWeatherCommand.CanExecute(null))
            {
                await LoadLiveWeatherCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            _log.StartLiveSessionError(ex);
            LoadOverlay.ApplyRefusal();
            ReportScenarioActionFailure(FailureText.CouldNot("start the live session", ex));
        }
    }

    /// <summary>
    /// Sends a bulk live-traffic assume and writes one terminal line summarizing it. Each refused hand-off already reached
    /// the terminal through the per-command echo, so the summary only counts them.
    /// </summary>
    public async Task AssumeLiveTrafficAsync(AssumeLiveTrafficRequestDto request)
    {
        try
        {
            AssumeLiveTrafficResultDto result = await _connection.AssumeLiveTrafficAsync(request);
            if (_log.IsEnabled(LogLevel.Information))
            {
                _log.BulkLiveTrafficAssumeOfError(request.Mode, result.Assumed, result.Considered, result.Error ?? "none");
            }

            AddSystemEntry(FormatAssumeLiveTrafficSummary(result));
        }
        catch (Exception ex)
        {
            _log.BulkLiveTrafficAssumeFailed(ex);
            AddSystemEntry(FailureText.CouldNot("assume live traffic", ex));
        }
    }

    /// <summary>Assumes the listed live-traffic shadows (the aircraft list's multi-selection), stale ones included.</summary>
    public Task AssumeSelectedLiveTrafficAsync(List<string> callsigns) =>
        AssumeLiveTrafficAsync(
            new AssumeLiveTrafficRequestDto
            {
                Mode = AssumeLiveTrafficMode.Selected,
                Center = null,
                RadiusNm = null,
                Rules = Yaat.Sim.LiveTraffic.LiveTrafficRulesFilter.Both,
                Callsigns = callsigns,
                Initials = _preferences.UserInitials,
            }
        );

    /// <summary>
    /// "Assumed 3 of 5 live-traffic shadows (1 on the ground, 1 coasting)": the counts that are non-zero go in the parentheses, in
    /// that order, with refusals last; a refused request is its error text alone.
    /// </summary>
    public static string FormatAssumeLiveTrafficSummary(AssumeLiveTrafficResultDto result)
    {
        if (result.Error is { } error)
        {
            return error;
        }

        List<string> parts = [];
        if (result.SkippedOnGround > 0)
        {
            parts.Add($"{result.SkippedOnGround} on the ground");
        }

        if (result.SkippedStale > 0)
        {
            parts.Add($"{result.SkippedStale} coasting");
        }

        if (result.Refused.Count > 0)
        {
            parts.Add($"{result.Refused.Count} refused");
        }

        string summary = $"Assumed {result.Assumed} of {result.Considered} live-traffic shadows";
        return parts.Count == 0 ? summary : $"{summary} ({string.Join(", ", parts)})";
    }

    /// <summary>Leaves playback / pause and rejoins real time. No confirmation: the tape's future is only feed samples.</summary>
    [RelayCommand]
    private async Task GoLive()
    {
        try
        {
            CommandResultDto result = await _connection.GoLiveAsync();
            if (!result.Success)
            {
                StatusText = result.Message ?? FailureText.CouldNot("go live", reason: null);
                return;
            }

            IsPlaybackMode = false;
            PlaybackTapeEnd = 0;
            IsPaused = false;
            OnPropertyChanged(nameof(TapeEndDisplay));
            OnPropertyChanged(nameof(TimelineMaximum));
            OnPropertyChanged(nameof(PlayPauseIcon));
            StatusText = "Live";
        }
        catch (Exception ex)
        {
            _log.GoLiveFailed(ex);
            StatusText = FailureText.CouldNot("go live", ex);
        }
    }
}

internal static partial class MainViewModelLiveSessionLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Live-traffic window query failed")]
    internal static partial void LiveTrafficWindowQueryFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Live-traffic seek failed")]
    internal static partial void LiveTrafficSeekFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live session refused: {Reason}")]
    internal static partial void LiveSessionRefused(this ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live session started: '{Name}' ({Id})")]
    internal static partial void LiveSessionStarted(this ILogger logger, string name, string id);

    [LoggerMessage(Level = LogLevel.Error, Message = "Start live session error")]
    internal static partial void StartLiveSessionError(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bulk live-traffic assume ({Mode}): {Assumed} of {Considered}, error {Error}")]
    internal static partial void BulkLiveTrafficAssumeOfError(
        this ILogger logger,
        AssumeLiveTrafficMode mode,
        int assumed,
        int considered,
        string error
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Bulk live-traffic assume failed")]
    internal static partial void BulkLiveTrafficAssumeFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "GoLive failed")]
    internal static partial void GoLiveFailed(this ILogger logger, Exception ex);
}

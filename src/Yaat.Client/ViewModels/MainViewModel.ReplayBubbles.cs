using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Yaat.Client.Models;

namespace Yaat.Client.ViewModels;

/// <summary>
/// The Timeline Bar replay's command bubbles: the bar's toggle, the gate (a scenario replay, not a live session, with the toggle
/// on), the command lines fed in as they become visible, and the wall-clock tick that ages the bubbles while the replay plays.
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan ReplayBubbleTickInterval = TimeSpan.FromMilliseconds(100);

    private DispatcherTimer? _replayBubbleTimer;
    private long _replayBubbleLastTick;

    /// <summary>The bubbles the replay shows at each aircraft; the Radar and Ground views draw them.</summary>
    public ReplayCommandBubbles ReplayCommandBubbles { get; } = new();

    /// <summary>The Timeline Bar's command bubbles toggle, saved with the preferences.</summary>
    [ObservableProperty]
    private bool _showReplayCommandBubbles;

    partial void OnShowReplayCommandBubblesChanged(bool value)
    {
        _preferences.SetShowReplayCommandBubbles(value);
        UpdateReplayBubbleGate();
    }

    partial void OnIsPausedChanged(bool value) => UpdateReplayBubbleGate();

    partial void OnIsLiveSessionChanged(bool value) => UpdateReplayBubbleGate();

    /// <summary>Re-reads the gate and the play state; leaving the replay (Take Control, Go Live) clears the bubbles.</summary>
    private void UpdateReplayBubbleGate()
    {
        ReplayCommandBubbles.SetGate(IsPlaybackMode && !IsLiveSession, ShowReplayCommandBubbles);
        ReplayCommandBubbles.SetPlaying(!IsPaused);
        SyncReplayBubbleTimer();
    }

    /// <summary>Gives each command line that has just become visible its bubble, at the current replay position.</summary>
    private void RevealReplayBubbles(IEnumerable<TerminalEntry> entries)
    {
        foreach (TerminalEntry entry in entries)
        {
            ReplayCommandBubbles.Reveal(entry, ScenarioElapsedSeconds);
        }

        SyncReplayBubbleTimer();
    }

    // The tick runs only while a bubble is up and the replay plays; a restart takes its first interval from the restart, so
    // paused time never counts.
    private void SyncReplayBubbleTimer()
    {
        if (!ReplayCommandBubbles.HasAny || !ReplayCommandBubbles.IsPlaying)
        {
            _replayBubbleTimer?.Stop();
            return;
        }

        if (_replayBubbleTimer is null)
        {
            _replayBubbleTimer = new DispatcherTimer { Interval = ReplayBubbleTickInterval };
            _replayBubbleTimer.Tick += OnReplayBubbleTick;
        }

        if (!_replayBubbleTimer.IsEnabled)
        {
            _replayBubbleLastTick = Stopwatch.GetTimestamp();
            _replayBubbleTimer.Start();
        }
    }

    private void OnReplayBubbleTick(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        ReplayCommandBubbles.Advance(Stopwatch.GetElapsedTime(_replayBubbleLastTick, now));
        _replayBubbleLastTick = now;
        SyncReplayBubbleTimer();
    }
}

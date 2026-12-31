using Microsoft.Extensions.Logging;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views;
using Yaat.Sim.Commands;

namespace Yaat.Client.ViewModels;

/// <summary>
/// SignalR event handlers for aircraft updates, terminal entries, and membership changes.
/// </summary>
public partial class MainViewModel
{
    private void AddTerminalEntry(TerminalEntry entry)
    {
        _log.Terminal(entry.Kind, entry.Initials, entry.Callsign, entry.Message);
        TerminalEntries.Add(entry);
        TrimTerminal();

        MaybePlaySoundCue(entry);
    }

    /// <summary>
    /// The one predicate for "the pilot voice speaks": the solo pilot voice is on, this is a solo session, and a voice pack
    /// and an output device are there. It gates text-to-speech and keeps a spoken transmission from also playing the SAY cue.
    /// </summary>
    private bool PilotVoiceSpeaks => _preferences.PilotVoiceEnabled && SessionSoloTrainingMode && _pilotVoice.IsAvailable;

    /// <summary>
    /// Plays the SAY or WRN sound cue a live entry calls for (<see cref="SoundCueRules.Decide"/>). Only entries that are SAY,
    /// pilot speech or warnings ask whether the pilot voice speaks, since that check touches the disk. In a solo session a pilot
    /// line spoken on another position's frequency plays no cue at all: the student does not hear it (<see cref="SoundCueRules.IsHeard"/>).
    /// </summary>
    private void MaybePlaySoundCue(TerminalEntry entry)
    {
        if (entry.IsHistory || (entry.Kind is not (TerminalEntryKind.Say or TerminalEntryKind.PilotSpeech or TerminalEntryKind.Warning)))
        {
            return;
        }

        if (!SoundCueRules.IsHeard(SessionSoloTrainingMode, entry.Frequency, ActiveStudentPositionKey))
        {
            return;
        }

        bool spokenAloud =
            (entry.Kind != TerminalEntryKind.Warning) && SoundCueRules.IsSpokenAloud(PilotVoiceSpeaks, _preferences.PilotVoiceVolume, entry.Voiced);
        var settings = new SoundCueSettings(_preferences.SoundCueSayEnabled, _preferences.SoundCueWarningEnabled);
        if (SoundCueRules.Decide(entry.Kind, entry.IsHistory, IsEntryVisible(entry), spokenAloud, settings) is { } cue)
        {
            _soundCues.Play(cue);
        }
    }

    /// <summary>
    /// The lines of the last loaded recording that are still in <see cref="TerminalEntries"/>. Each shows only once playback
    /// has reached its time (<see cref="HasPlaybackReached"/>); lines the live session adds are not in it and always show.
    /// Leaving playback and every new run drop the lines not yet reached and empty it.
    /// </summary>
    private readonly HashSet<TerminalEntry> _recordedTerminalEntries = new(ReferenceEqualityComparer.Instance);

    /// <summary>A recorded line playback has just reached, with its index in <see cref="TerminalEntries"/>.</summary>
    public sealed record RevealedTerminalEntry(TerminalEntry Entry, int Index);

    /// <summary>
    /// Recorded lines playback has just reached moving forward, in terminal order with their collection indexes, so the
    /// terminal can insert each where a rebuild would put it without rebuilding. A seek back that hides lines raises
    /// <see cref="TerminalFilterChanged"/> instead.
    /// </summary>
    public event Action<IReadOnlyList<RevealedTerminalEntry>>? TerminalEntriesRevealed;

    /// <summary>
    /// Replaces the terminal with the history captured in a loaded recording, so each line carries the
    /// sim-elapsed time needed to scrub the replay. Added directly (not via <see cref="AddTerminalEntry"/>)
    /// to avoid logging every historical line. A line later than the playback position stays hidden until
    /// playback reaches it.
    /// </summary>
    public void RepopulateTerminalFromRecording(IReadOnlyList<TerminalBroadcastDto> terminalLog)
    {
        _recordedTerminalEntries.Clear();
        TerminalEntries.Clear();
        foreach (TerminalBroadcastDto dto in terminalLog)
        {
            TerminalEntry entry = TerminalEntryFromBroadcast(dto, isHistory: true);
            _recordedTerminalEntries.Add(entry);
            TerminalEntries.Add(entry);
        }

        TrimTerminal();
    }

    /// <summary>Empties the terminal pane and forgets the recorded lines it held (the pane's Clear menu).</summary>
    public void ClearTerminal()
    {
        _recordedTerminalEntries.Clear();
        TerminalEntries.Clear();
    }

    /// <summary>Drops the oldest lines past the pane's cap, recorded ones from the recorded set too.</summary>
    private void TrimTerminal()
    {
        while (TerminalEntries.Count > 2000)
        {
            _recordedTerminalEntries.Remove(TerminalEntries[0]);
            TerminalEntries.RemoveAt(0);
        }
    }

    /// <summary>
    /// Whether the terminal may show <paramref name="entry"/> for the playback position: a recorded line once
    /// <see cref="ScenarioElapsedSeconds"/> has reached its time, any other line always.
    /// </summary>
    internal bool HasPlaybackReached(TerminalEntry entry) => !_recordedTerminalEntries.Contains(entry) || IsReached(entry, ScenarioElapsedSeconds);

    private static bool IsReached(TerminalEntry entry, double position) => (entry.ElapsedSeconds ?? 0) <= position;

    /// <summary>
    /// Moves the queued commands' countdowns to the new second, then re-evaluates the recorded lines, whenever the playback
    /// position moves (load, play, seek either way): moving forward reveals the lines it reached for appending; moving back
    /// past a line rebuilds the terminal to hide it.
    /// </summary>
    partial void OnScenarioElapsedSecondsChanged(double oldValue, double newValue)
    {
        RefreshPendingTimers(newValue);
        if (newValue < oldValue)
        {
            ReplayCommandBubbles.Clear();
        }

        RevealRecordedLines(oldValue, newValue);
        ReplayCommandBubbles.EndJump();
    }

    /// <summary>Re-evaluates the recorded lines for a position move: reveals those reached going forward, hides those left going back.</summary>
    private void RevealRecordedLines(double oldValue, double newValue)
    {
        if (_recordedTerminalEntries.Count == 0)
        {
            return;
        }

        if (newValue > oldValue)
        {
            List<RevealedTerminalEntry> revealed = CollectRevealed(oldValue, newValue);
            if (revealed.Count > 0)
            {
                TerminalEntriesRevealed?.Invoke(revealed);
                RevealReplayBubbles(revealed.Select(r => r.Entry));
            }
        }
        else if (_recordedTerminalEntries.Any(e => IsReached(e, oldValue) && !IsReached(e, newValue)))
        {
            TerminalFilterChanged?.Invoke();
        }
    }

    /// <summary>
    /// Recomposes the pending text of every aircraft with a running timer: the server sends only the second a timer ends, so
    /// the clock alone moves the countdown, forward or back.
    /// </summary>
    private void RefreshPendingTimers(double scenarioElapsedSeconds)
    {
        bool anyChanged = false;
        foreach (AircraftModel aircraft in Aircraft)
        {
            if (aircraft.HasPendingTimer)
            {
                anyChanged |= aircraft.RefreshPendingText(scenarioElapsedSeconds);
            }
        }

        if (anyChanged)
        {
            ScheduleAircraftModelUpdated();
        }
    }

    /// <summary>A model of an aircraft new to the list, its pending text composed at the current scenario second.</summary>
    private AircraftModel CreateAircraftModel(AircraftDto dto)
    {
        var model = AircraftModel.FromDto(dto, ComputeDistance);
        model.RefreshPendingText(ScenarioElapsedSeconds);
        return model;
    }

    /// <summary>The recorded lines reached between the two positions, in terminal order with their collection indexes.</summary>
    private List<RevealedTerminalEntry> CollectRevealed(double oldValue, double newValue)
    {
        List<RevealedTerminalEntry> revealed = [];
        for (int i = 0; i < TerminalEntries.Count; i++)
        {
            TerminalEntry entry = TerminalEntries[i];
            if (_recordedTerminalEntries.Contains(entry) && !IsReached(entry, oldValue) && IsReached(entry, newValue))
            {
                revealed.Add(new RevealedTerminalEntry(entry, i));
            }
        }

        return revealed;
    }

    /// <summary>Leaving playback (Take Control, Go Live) discards the tape's future on the server, so its lines go too.</summary>
    partial void OnIsPlaybackModeChanged(bool oldValue, bool newValue)
    {
        if (!newValue)
        {
            ForgetUnreachedRecordedLines();
        }

        UpdateReplayBubbleGate();
    }

    /// <summary>
    /// Removes the recorded lines playback has not reached from the terminal and forgets the recording, so the lines it
    /// had reached stay as ordinary lines.
    /// </summary>
    private void ForgetUnreachedRecordedLines()
    {
        if (_recordedTerminalEntries.Count == 0)
        {
            return;
        }

        List<TerminalEntry> kept = [.. TerminalEntries.Where(HasPlaybackReached)];
        _recordedTerminalEntries.Clear();
        if (kept.Count == TerminalEntries.Count)
        {
            return;
        }

        // One reset and appends, rather than a rebuild per removed line.
        TerminalEntries.Clear();
        foreach (TerminalEntry entry in kept)
        {
            TerminalEntries.Add(entry);
        }
    }

    /// <summary>
    /// Scenario-elapsed seconds to stamp on a client-local terminal entry, or null when no
    /// scenario is active (so the entry is not a replay-scrub target).
    /// </summary>
    private double? CurrentEntryElapsedSeconds => ActiveScenarioName is not null ? ScenarioElapsedSeconds : null;

    /// <summary>
    /// The wall clock behind the client's own time stamps: client-local terminal entries (system and warning lines) and
    /// the default METAR shown when no weather is loaded. <see cref="TimeProvider.System"/> in the app; the user-guide
    /// screenshot harness pins it so its captures come out identical run to run.
    /// </summary>
    public static TimeProvider WallClock { get; set; } = TimeProvider.System;

    public void AddSystemEntry(string message)
    {
        AddTerminalEntry(
            new TerminalEntry
            {
                Timestamp = WallClock.GetUtcNow().LocalDateTime,
                ElapsedSeconds = CurrentEntryElapsedSeconds,
                Initials = "",
                Kind = TerminalEntryKind.System,
                Callsign = "",
                Message = message,
                PilotKind = null,
                Voiced = false,
            }
        );
    }

    public void AddWarningEntry(string message)
    {
        AddTerminalEntry(
            new TerminalEntry
            {
                Timestamp = WallClock.GetUtcNow().LocalDateTime,
                ElapsedSeconds = CurrentEntryElapsedSeconds,
                Initials = "",
                Kind = TerminalEntryKind.Warning,
                Callsign = "",
                Message = message,
                PilotKind = null,
                Voiced = false,
            }
        );
    }

    /// <summary>
    /// Adds an amber Warning terminal entry attributed to a specific aircraft and (when the user has
    /// opted in) an anchored speech bubble on it. Unlike <see cref="AddWarningEntry"/> the callsign is
    /// set, so <see cref="MaybeAttachSpeechBubble"/> can anchor the bubble.
    /// </summary>
    public void AddAircraftWarning(string callsign, string message)
    {
        AddTerminalEntry(
            new TerminalEntry
            {
                Timestamp = WallClock.GetUtcNow().LocalDateTime,
                ElapsedSeconds = CurrentEntryElapsedSeconds,
                Initials = "",
                Kind = TerminalEntryKind.Warning,
                Callsign = callsign,
                Message = message,
                PilotKind = null,
                Voiced = false,
            }
        );
        MaybeAttachSpeechBubble(TerminalEntryKind.Warning, callsign, message);
    }

    /// <summary>
    /// Maps a wire <see cref="TerminalBroadcastDto"/> to a client <see cref="TerminalEntry"/>.
    /// SAY-class verbs (SayPosition, SaySpeed, SayMach, SayAltitude, SayHeading,
    /// SayExpectedApproach) and the freeform "Say" all collapse into the Say channel; the
    /// dispatcher uses verb-specific Kind strings so future filters can split them apart, but
    /// the visible categorization is uniform. Reused for both live broadcasts and recording-load
    /// terminal repopulation.
    /// </summary>
    public static TerminalEntry TerminalEntryFromBroadcast(TerminalBroadcastDto dto, bool isHistory)
    {
        TerminalEntryKind kind;
        if (dto.Kind.StartsWith("Say", StringComparison.Ordinal))
        {
            kind = TerminalEntryKind.Say;
        }
        else if (!Enum.TryParse(dto.Kind, out kind))
        {
            kind = TerminalEntryKind.System;
        }

        return new TerminalEntry
        {
            Timestamp = dto.Timestamp.ToLocalTime(),
            ElapsedSeconds = dto.ElapsedSeconds,
            Initials = dto.Initials,
            Kind = kind,
            Callsign = dto.Callsign,
            Message = dto.Message,
            PilotKind = dto.PilotKind,
            Voiced = dto.Voiced,
            Frequency = dto.Frequency,
            IsHistory = isHistory,
        };
    }

    internal void OnTerminalEntry(TerminalBroadcastDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            TerminalEntry entry = TerminalEntryFromBroadcast(dto, isHistory: false);
            AddTerminalEntry(entry);
            MaybeAttachSpeechBubble(entry.Kind, dto.Callsign, dto.Message);
            RevealReplayBubbles([entry]);
        });
    }

    /// <summary>
    /// When the user has opted in to speech bubbles (Settings → Display → Overlays), attach a
    /// transient bubble to the matching aircraft for SAY-family and RPO pilot-speech entries
    /// (suppressed in solo-training mode, where TTS already covers pilot transmissions) and —
    /// when the WARN opt-in is on — amber WARN-channel entries (shown in solo mode too, since
    /// warnings are controller-facing and not TTS'd). The radar and ground renderers pick it up
    /// on the next frame. A second message for the same callsign replaces the existing bubble
    /// (single slot, no queue). Unknown / empty callsigns are dropped silently. Gating is
    /// delegated to <see cref="AircraftSpeechBubble.TryBuild"/> so the predicate can be
    /// unit-tested without fabricating a full view-model.
    /// </summary>
    private void MaybeAttachSpeechBubble(TerminalEntryKind kind, string callsign, string message)
    {
        if (string.IsNullOrEmpty(callsign))
        {
            return;
        }
        // dotnet format style rewrites `var` here to the explicit type while the build's IDE0007 asks for `var`: the two
        // disagree on whether a nullable static factory makes the type apparent.
#pragma warning disable IDE0007
        AircraftSpeechBubble? bubble = AircraftSpeechBubble.TryBuild(
            _preferences.ShowSpeechBubbles,
            _preferences.ShowWarningSpeechBubbles,
            SessionSoloTrainingMode && (Environment.GetEnvironmentVariable("YAAT_DEV_SOLO_SPEECH_BUBBLES") != "1"),
            kind,
            message,
            _preferences.SpeechBubbleDurationMultiplier,
            _preferences.SpeechBubblesStayUntilClicked,
            DateTime.UtcNow
        );
#pragma warning restore IDE0007
        if (bubble is null)
        {
            return;
        }
        AircraftModel? aircraft = FindAircraft(callsign);
        if (aircraft is null)
        {
            return;
        }
        aircraft.SpeechBubble = bubble;
    }

    private void OnPilotTransmissionReceived(PilotTransmissionBroadcastDto dto)
    {
        if (!SoundCueRules.IsVoiced(PilotVoiceSpeaks, dto.ScenarioId, ActiveScenarioId, dto.Frequency, ActiveStudentPositionKey))
        {
            return;
        }

        _pilotVoice.Enqueue(
            dto,
            _preferences.PilotVoiceVolume,
            _preferences.PilotVoiceRadioFxEnabled,
            PilotSpeechRateNudge.Apply(_preferences.PilotVoiceSpeechRate, dto.SpeechRateFactor)
        );
    }

    internal void OnAircraftUpdated(AircraftDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            AircraftModel? existing = FindAircraft(dto.Callsign);
            if (existing is not null)
            {
                bool wasDelayed = existing.IsDelayed;
                bool wasUnsupported = existing.IsUnsupported;
                bool wasGhostOverlay = existing.IsGhostOverlay;
                bool wasOnGround = existing.IsOnGround;
                existing.UpdateFromDto(dto, ComputeDistance);
                existing.RefreshPendingText(ScenarioElapsedSeconds);
                ApplyAutoClearedToLand(existing);
                ApplyDelayedSpawnTransition(wasDelayed, existing.IsDelayed);
                EvaluateCfrAlerts(existing, wasOnGround);
                existing.UpdateCfrBadge(DateTime.UtcNow);
                if (existing.IsDelayed != wasDelayed || existing.IsUnsupported != wasUnsupported || existing.IsGhostOverlay != wasGhostOverlay)
                {
                    RefreshAircraftView();
                }
            }
            else
            {
                AircraftModel model = CreateAircraftModel(dto);
                ApplyAutoClearedToLand(model);
                // ConflictPeerCallsign rides its own broadcast, not AircraftDto, so a conflict that
                // opened before this aircraft's first update has to be applied here. The ATPA pairing
                // fields ride the AtpaResultsChanged broadcast the same way.
                SeedConflictPeer(model);
                SeedAtpaResult(model);
                Aircraft.Add(model);
                EvaluateCfrAlerts(model, wasOnGround: model.IsOnGround);
                model.UpdateCfrBadge(DateTime.UtcNow);
                if (model.IsDelayed)
                {
                    PendingDelayedSpawnCount++;
                }
                // A full refresh re-filters and re-sorts the view. The DataGridCollectionView's
                // incremental sorted-insert on Add mis-places a new row when the active filter has
                // shrunk the view (it appends at the bottom instead of sorting in), so rebuild.
                RefreshAircraftView();
            }

            ScheduleShownRouteRefresh();
            ScheduleAircraftModelUpdated();
        });
    }

    /// <summary>
    /// Raised on the UI thread once after each burst of aircraft updates the client receives has been applied to
    /// <see cref="Aircraft"/> (<see cref="ScheduleAircraftModelUpdated"/>), not once per aircraft.
    /// </summary>
    public event Action? AircraftModelUpdated;

    private bool _aircraftModelUpdatedScheduled;

    /// <summary>
    /// Coalesces <see cref="AircraftModelUpdated"/> as <see cref="ScheduleShownRouteRefresh"/> coalesces the route rebuilds: the
    /// server broadcasts one <see cref="OnAircraftUpdated"/> per aircraft, and an observer's pass reads every aircraft, so raising
    /// the event per update made a busy tick O(n²) on the UI thread. It is raised once, at background priority, after the burst.
    /// </summary>
    private void ScheduleAircraftModelUpdated()
    {
        if (_aircraftModelUpdatedScheduled)
        {
            return;
        }

        _aircraftModelUpdatedScheduled = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                _aircraftModelUpdatedScheduled = false;
                AircraftModelUpdated?.Invoke();
            },
            Avalonia.Threading.DispatcherPriority.Background
        );
    }

    private bool _shownRouteRefreshScheduled;

    /// <summary>
    /// Coalesces the global shown-route/path rebuilds. The server broadcasts one
    /// <see cref="OnAircraftUpdated"/> per aircraft, so calling the O(n)
    /// <see cref="GroundViewModel.RefreshShownTaxiRoutes"/>
    /// directly from each update made a busy tick O(n²) and flooded the UI thread with allocations
    /// (macOS freeze, issue #280). Instead we mark the rebuild pending and run it once at background
    /// priority, after the current burst of updates has drained.
    /// </summary>
    private void ScheduleShownRouteRefresh()
    {
        if (_shownRouteRefreshScheduled)
        {
            return;
        }

        _shownRouteRefreshScheduled = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                _shownRouteRefreshScheduled = false;
                foreach (GroundViewModel ground in AllGroundViews)
                {
                    ground.RefreshShownTaxiRoutes();
                }
            },
            Avalonia.Threading.DispatcherPriority.Background
        );
    }

    private readonly CfrAlertMonitor _cfrMonitor = new();

    /// <summary>
    /// Per-second sweep that raises the "release window expired while still on the ground" alert. A held
    /// departure stops broadcasting once stationary, so this can't ride the <see cref="OnAircraftUpdated"/>
    /// stream. Wired to a 1 s <c>DispatcherTimer</c> in the constructor.
    /// </summary>
    internal void SweepCfrExpiry()
    {
        DateTime now = DateTime.UtcNow;
        foreach (AircraftModel ac in Aircraft)
        {
            ac.UpdateCfrBadge(now);
            if (ac.CfrWindowStartUtc is not null)
            {
                EvaluateCfrAlerts(ac, wasOnGround: ac.IsOnGround);
            }
        }
    }

    /// <summary>
    /// Evaluates one aircraft's Call-For-Release window against real UTC and surfaces any newly-tripped
    /// violation as an instructor warning. <paramref name="wasOnGround"/> is the ground state before the
    /// current update (equal to the current state for the periodic sweep, so only expiry-while-grounded
    /// can fire there). Alert-only — never affects the simulation (GitHub issue #230).
    /// </summary>
    private void EvaluateCfrAlerts(AircraftModel ac, bool wasOnGround)
    {
        CfrAlertKind? kind = _cfrMonitor.Evaluate(ac.Callsign, ac.CfrWindowStartUtc, ac.CfrWindowEndUtc, ac.IsOnGround, wasOnGround, DateTime.UtcNow);
        if (kind is { } fired)
        {
            AddAircraftWarning(ac.Callsign, FormatCfrAlert(fired, ac));
        }
    }

    private static string FormatCfrAlert(CfrAlertKind kind, AircraftModel ac)
    {
        string window = $"{ac.CfrWindowStartUtc:HHmm}–{ac.CfrWindowEndUtc:HHmm}Z";
        return kind switch
        {
            CfrAlertKind.EarlyTakeoff => $"{ac.Callsign} departed before its release window opened ({window})",
            CfrAlertKind.LateTakeoff => $"{ac.Callsign} departed after its release window expired ({window})",
            CfrAlertKind.ExpiredGrounded => $"{ac.Callsign} release window expired ({window}) — still holding for release",
            _ => $"{ac.Callsign} release window alert ({window})",
        };
    }

    /// <summary>
    /// A room member restarted the scenario. The reload tears the world down with broadcasts
    /// suppressed, so no <see cref="OnAircraftDeleted"/> ever arrives for the abandoned run's
    /// aircraft, and <see cref="OnAircraftUpdated"/> only adds or updates — left alone, every aircraft
    /// that did not survive the restart stays on the scope frozen where it was. The server therefore
    /// sends its post-restart manifest and we replace the list wholesale, the same way a rewind does. The
    /// restart keeps the room's active runways and never asks for them; the payload's list replaces ours.
    /// </summary>
    internal void OnScenarioRestarted(ScenarioRestartedDto restarted) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ApplyScenarioRestart(restarted.Aircraft, restarted.SessionStartUtc);
            ApplyActiveRunways(restarted.ActiveRunways);
        });

    /// <summary>
    /// Replaces the aircraft list with <paramref name="manifest"/>. Split out of
    /// <see cref="OnScenarioRestarted"/> so it runs on the UI thread by contract rather than by
    /// dispatch, same as <see cref="ApplySessionSettings"/>.
    /// </summary>
    /// <remarks>
    /// The server's own restart line arrives before this broadcast, so clearing the terminal here takes it too; the
    /// client then says the scenario restarted itself.
    /// </remarks>
    /// <param name="manifest">The post-restart aircraft manifest.</param>
    /// <param name="sessionStartUtc">The restarted scenario's session start; the session clock restarts from it at zero.</param>
    internal void ApplyScenarioRestart(List<AircraftDto> manifest, DateTime? sessionStartUtc)
    {
        StartRun(TerminalEntry.LastSequence);
        ReplaceAircraftFromManifest(manifest);
        SessionStartUtc = sessionStartUtc;

        // Before the clock restarts, so the recording's lines are judged at the position the run ended on.
        bool cleared = ClearTerminalForNewRun();
        ScenarioElapsedSeconds = 0;

        // Only a restart drops the tape, so only a restart drops the bookmarks placed against it (the
        // server clears them too — see RestartScenarioAsync). A rewind keeps both.
        ClearBookmarks();

        if (cleared)
        {
            AddSystemEntry("Scenario restarted with new traffic");
        }
    }

    /// <summary>
    /// Empties the terminal pane for a new run when the user's setting asks for it; the Up/Down command history is kept.
    /// </summary>
    /// <returns>Whether the pane was cleared.</returns>
    private bool ClearTerminalForNewRun()
    {
        // Every new run drops the recording's lines playback had not reached, whatever the setting.
        ForgetUnreachedRecordedLines();
        if (!_preferences.ClearTerminalOnScenarioLoad)
        {
            return false;
        }

        TerminalEntries.Clear();
        return true;
    }

    /// <summary>
    /// Another room member rewound the timeline. Same additive-stream problem the restart has — the
    /// reload is broadcast-suppressed, so aircraft that do not exist at the target time are never
    /// deleted on our side. The client that issued the rewind is excluded from this
    /// broadcast; it applies the rewound aircraft from the RPC result instead
    /// (<see cref="ApplyRewindResult(RewindResultDto, double, string)"/>).
    /// </summary>
    internal void OnScenarioRewound(List<AircraftDto> manifest) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyScenarioRewind(manifest));

    /// <summary>
    /// The rewind counterpart to <see cref="ApplyScenarioRestart"/> — same UI-thread-by-contract split,
    /// and deliberately no <see cref="ClearBookmarks"/>: bookmarks are timeline-global and survive a
    /// scrub (<c>RewindAsync</c> carries them across the reload server-side).
    /// </summary>
    internal void ApplyScenarioRewind(List<AircraftDto> manifest) => ReplaceAircraftFromManifest(manifest);

    /// <summary>
    /// Rebuilds the aircraft list from a server manifest, dropping the per-aircraft state that belongs
    /// to the aircraft being replaced. Shared by the restart and rewind paths, which differ only in
    /// whether the bookmarks survive.
    /// </summary>
    private void ReplaceAircraftFromManifest(List<AircraftDto> manifest)
    {
        // Another member's restart or rewind is a jump: the bubbles belong to the timeline that just went away.
        ReplayCommandBubbles.ClearAtRemoteJump();
        foreach (AircraftModel ac in Aircraft)
        {
            _cfrMonitor.Remove(ac.Callsign);
        }

        FlightPlanEditorManager.Close();
        foreach (GroundViewModel ground in AllGroundViews)
        {
            ground.ClearShownTaxiRoutes();
            ground.DataBlockState.Clear();
        }

        // A rewind re-adds the same callsigns: the Scope's per-track state belongs to the timeline that just went away.
        foreach (ScopeViewModel scope in AllScopeViews)
        {
            scope.ClearTrackState();
        }

        ResetRangeBearingEntries();
        ClearAircraftList();

        int delayed = 0;
        foreach (AircraftDto dto in manifest)
        {
            AircraftModel model = CreateAircraftModel(dto);
            ApplyAutoClearedToLand(model);
            Aircraft.Add(model);
            if (model.IsDelayed)
            {
                delayed++;
            }
        }

        InitialDelayedSpawnCount = delayed;
        PendingDelayedSpawnCount = delayed;
    }

    /// <summary>
    /// Empties the aircraft list, first ending every Ground View's route drawing: a drawing holds the model of the aircraft it
    /// was started for, which a re-added callsign does not bring back. The list is cleared nowhere else.
    /// </summary>
    private void ClearAircraftList()
    {
        foreach (GroundViewModel ground in AllGroundViews)
        {
            ground.CancelDrawRoute();
            ground.CancelBehind();
        }

        Aircraft.Clear();
    }

    internal void OnAircraftDeleted(string callsign)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _cfrMonitor.Remove(callsign);
            FlightPlanEditorManager.HandleAircraftDeleted(callsign);
            foreach (GroundViewModel ground in AllGroundViews)
            {
                ground.RemoveShownTaxiRoute(callsign);
                ground.CancelDrawRouteFor(callsign);
                ground.CancelBehindFor(callsign);
            }

            AircraftModel? ac = FindAircraft(callsign);
            if (ac is not null)
            {
                if (ac.IsDelayed && PendingDelayedSpawnCount > 0)
                {
                    PendingDelayedSpawnCount--;
                }
                RemoveAircraftFromList(ac);
            }
        });
    }

    /// <summary>
    /// Removes an aircraft from the list-backing collection without tripping Avalonia's
    /// <c>DataGridCollectionView.AdjustCurrencyForRemove</c>, which dereferences a stale
    /// <c>CurrentPosition</c> and throws <see cref="ArgumentOutOfRangeException"/> when the grid's
    /// currency has drifted out of sync with the filtered/sorted view at the moment the source item
    /// is removed (GitHub issue #237). Moving currency to "before first" first makes every branch of
    /// that method a no-op; the try/catch is a last-resort net that rebuilds the view if any residual
    /// desync still slips through (the item is already gone from the source at that point). A
    /// selection on a <em>different</em> aircraft is preserved.
    /// </summary>
    private void RemoveAircraftFromList(AircraftModel ac)
    {
        HoldingSelection(() => RemoveKeepingSelection(ac));

        // A measurement latched to this aircraft has nothing left to follow; drop it rather than leave a
        // line frozen at the last known position (CRC drops RBLs on a dropped track the same way).
        Measure.PruneMissing(FindAircraft);
        foreach (ScopeViewModel scope in AllScopeViews)
        {
            scope.ClearRings(ac.Callsign);
            scope.ClearPtl(ac.Callsign);
            scope.ClearLensPath(ac.Callsign);
        }
    }

    private void RemoveKeepingSelection(AircraftModel ac)
    {
        AircraftModel? selectionToKeep = ReferenceEquals(SelectedAircraft, ac) ? null : SelectedAircraft;

        AircraftView.MoveCurrentToPosition(-1);

        try
        {
            Aircraft.Remove(ac);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _log.DataGridCollectionViewCurrencyDesyncRemovingRebuiltView(ex, ac.Callsign);
            AircraftView.Refresh();
        }

        SelectedAircraft = (selectionToKeep is not null && Aircraft.Contains(selectionToKeep)) ? selectionToKeep : null;
    }

    private void OnAircraftSpawned(AircraftDto dto)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            AircraftModel? existing = FindAircraft(dto.Callsign);
            if (existing is not null)
            {
                bool wasDelayed = existing.IsDelayed;
                bool wasUnsupported = existing.IsUnsupported;
                bool wasGhostOverlay = existing.IsGhostOverlay;
                existing.UpdateFromDto(dto, ComputeDistance);
                existing.RefreshPendingText(ScenarioElapsedSeconds);
                ApplyAutoClearedToLand(existing);
                ApplyDelayedSpawnTransition(wasDelayed, existing.IsDelayed);
                if (existing.IsDelayed != wasDelayed || existing.IsUnsupported != wasUnsupported || existing.IsGhostOverlay != wasGhostOverlay)
                {
                    RefreshAircraftView();
                }
            }
            else
            {
                AircraftModel model = CreateAircraftModel(dto);
                ApplyAutoClearedToLand(model);
                // ConflictPeerCallsign rides its own broadcast, not AircraftDto, so a conflict that
                // opened before this aircraft's first update has to be applied here. The ATPA pairing
                // fields ride the AtpaResultsChanged broadcast the same way.
                SeedConflictPeer(model);
                SeedAtpaResult(model);
                Aircraft.Add(model);
                if (model.IsDelayed)
                {
                    PendingDelayedSpawnCount++;
                }
                // See OnAircraftUpdated: rebuild so a new row sorts into place under the active filter.
                RefreshAircraftView();
            }
        });
    }

    private void ApplyDelayedSpawnTransition(bool wasDelayed, bool isDelayed)
    {
        if (wasDelayed == isDelayed)
        {
            return;
        }
        if (wasDelayed && PendingDelayedSpawnCount > 0)
        {
            PendingDelayedSpawnCount--;
        }
        else if (isDelayed)
        {
            PendingDelayedSpawnCount++;
        }
    }

    private void OnSimulationStateChanged(bool paused, int rate, double elapsed, bool isPlayback, double tapeEnd)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ApplySimState(paused, rate, elapsed, isPlayback, tapeEnd);
        });
    }

    private AircraftModel? FindAircraft(string callsign)
    {
        foreach (AircraftModel a in Aircraft)
        {
            if (a.Callsign == callsign)
            {
                return a;
            }
        }
        return null;
    }

    private void ApplyAutoClearedToLand(AircraftModel model) =>
        // Drives the radar / tower-cab "NoLndgClnc" datablock suppression. The Info-column status
        // is computed server-side (AircraftStatusDescriber) and already accounts for the session
        // auto-clear setting, so no client-side status recompute is needed here.
        model.IsAutoClearedToLand = _isAutoClearedToLand;
}

internal static partial class MainViewModelAircraftLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "[Terminal] [{Kind}] {Initials} {Callsign}: {Message}")]
    internal static partial void Terminal(this ILogger logger, TerminalEntryKind kind, string initials, string callsign, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "DataGridCollectionView currency desync removing {Callsign}; rebuilt view")]
    internal static partial void DataGridCollectionViewCurrencyDesyncRemovingRebuiltView(this ILogger logger, Exception ex, string callsign);
}

using Yaat.Sim.Asdex;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Coast;
using Yaat.Sim.Simulation.Strips;
using Yaat.Sim.Simulation.Tdls;
using Yaat.Sim.Training;

namespace Yaat.Sim.Simulation.Spine;

/// <summary>
/// The host of a bare engine — a <see cref="RunKind.Test"/> run stepped through <see cref="SimulationEngine.TickOneSecond"/>.
/// Every host step is empty: there is no room, no feed, no controller to broadcast to. The consumers fire the
/// engine's events (<see cref="SimulationEngine.WarningEmitted"/>, <see cref="SimulationEngine.TerminalEntryEmitted"/>,
/// <see cref="SimulationEngine.PilotSpeechEmitted"/>) so tests
/// and the solo client observe the same lines the RPO would see. As an <see cref="IActionHost"/> it discards every
/// consumer: every recorded state change has an engine body, so there is nothing to refuse. The replay host delegates everything it does not
/// override here.
/// </summary>
internal sealed class BareHost(SimulationEngine engine) : ISimulationHost
{
    private readonly SimulationEngine _engine = engine;

    public void ApplyPreTickRecordedActions(int second) { }

    public void RundownBroadcast() { }

    public void LiveTrafficStatusBroadcast() { }

    public void PerSecondBroadcasts() { }

    public void IssueMetars() { }

    public void ApplyRecordedActions() { }

    public void OnPrePhysics(TickPrePhysicsResult result) { }

    /// <summary>Discarded: a bare engine has no terminal. <see cref="SimulationEngine.TerminalEntryEmitted"/> already fired on add.</summary>
    public void OnTerminalEntries(List<TerminalEntry> entries) { }

    public void OnConflictAlerts(ConflictAlertChanges changes) { }

    public void OnEramConflictAlerts(EramConflictAlertChanges changes) { }

    /// <summary>Discarded: there is no controller to notify. The evaluator's own record of the findings is engine state.</summary>
    public void OnSoloTrainingEvents(IReadOnlyList<SoloTrainingEvent> events) { }

    /// <summary>Nothing to tear down: a bare engine has no room state keyed by callsign and nobody to broadcast to.</summary>
    public void OnAutoDeleted(IReadOnlyList<AircraftState> removed) { }

    /// <summary>Nothing to mirror: the world already holds the profile.</summary>
    public void OnWeatherAdvanced(WeatherProfile profile) { }

    /// <summary>No feed: every second of the live-traffic sync is inert.</summary>
    public ILiveTrafficFeedPort LiveTrafficFeed => EmptyLiveTrafficFeedPort.Instance;

    /// <summary>
    /// Discarded: a bare engine has no room for the shadow to join. Reached by a recorded sample applied on this host
    /// or by a caller driving the sync step with its own port, never through the empty feed.
    /// </summary>
    public void OnLiveTrafficSpawned(AircraftState shadow, LiveTrafficSource source) { }

    public void OnLiveTrafficRemoved(AircraftState shadow, LiveTrafficRemovalReason reason) { }

    public void OnLiveTrafficCallsignInUse(string callsign) { }

    public void OnLiveTrafficFilteredOut(int count) { }

    public void OnLiveTrafficReacquired(int shadows) { }

    public void OnWarnings(List<(string Callsign, string Warning)> warnings)
    {
        foreach ((string? callsign, string? warning) in warnings)
        {
            _engine.FireWarningEmitted(callsign, warning);
        }
    }

    public void OnNotifications(List<(string Callsign, string Notification)> notifications)
    {
        foreach ((string? callsign, string? notification) in notifications)
        {
            _engine.EmitTerminal("Response", callsign, notification);
        }
    }

    public void OnPilotSpeech(List<(string Callsign, PilotSpeechText PilotSpeech)> speech)
    {
        foreach ((string? callsign, PilotSpeechText? text) in speech)
        {
            _engine.EmitTerminal("PilotSpeech", callsign, text.TerminalForRpo);
            _engine.FirePilotSpeechEmitted(callsign, text);
        }
    }

    public void OnPilotReadbacks(List<(string Callsign, string Readback)> readbacks)
    {
        foreach ((string? callsign, string? readback) in readbacks)
        {
            _engine.EmitPilotLineEcho("SayReadback", callsign, readback);
        }
    }

    public void OnPilotTransmissions(List<PilotTransmission> transmissions)
    {
        foreach (PilotTransmission transmission in transmissions)
        {
            string text = transmission.IsGarbled ? PilotTransmissionLines.MarkGarbled(transmission.Text) : transmission.Text;
            _engine.EmitPilotLineEcho(SimulationEngine.ToSayKind(transmission), transmission.Callsign, text);
        }
    }

    /// <summary>Discarded: the scores are consumed by the approach evaluator only where a controller can be debriefed.</summary>
    public void OnApproachScores(List<ApproachScore> scores) { }

    // --- IActionHost: no room, so every consumer is a no-op ---

    public void OnAircraftSpawned(AircraftState aircraft) { }

    public void OnAircraftDeleted(string callsign, AircraftState? lastState) { }

    public void OnPositionSelected(string connectionId, TrackOwner owner, string tcpCode) { }

    public void OnGhostOverlayRemoved(string callsign) { }

    public void OnAsdexTrackTerminated(string callsign) { }

    public void OnSaidTrackTerminated(string callsign) { }

    /// <summary>Discarded: a bare engine has no vStrips client to push items to. The mutations themselves are engine state.</summary>
    public void OnStripsChanged(StripChangeSet changes) { }

    /// <summary>Discarded: a bare engine has no vTDLS client to push items to. The mutations themselves are engine state.</summary>
    public void OnTdlsChanged(TdlsChangeSet changes) { }

    /// <summary>Discarded: a bare engine has no CRC client to re-push the coordination topic to. The lists are engine state.</summary>
    public void OnCoordinationChanged() { }

    /// <summary>Discarded: a bare engine has no room to re-send the bookmark list to. The bookmarks are engine state.</summary>
    public void OnBookmarksChanged() { }

    /// <summary>Discarded: a bare engine has no room to re-send the sim state to. The clock is engine state.</summary>
    public void OnSimStateChanged() { }

    /// <summary>Discarded: a bare engine has no CRC client to re-push the CRR topic to. The groups are engine state.</summary>
    public void OnEramCrrGroupsChanged() { }

    /// <summary>Discarded: a bare engine has no CRC client to re-filter the alerts for. The settings are engine state.</summary>
    public void OnEramConflictSettingsChanged() { }

    /// <summary>Discarded: a bare engine has no surface display to alert. The standing set is engine state.</summary>
    public void OnAsdexAlertsChanged(string facilityId, IReadOnlyList<AsdexSafetyAlert> newAlerts, IReadOnlyList<string> clearedAlertIds) { }

    /// <summary>Discarded: a bare engine has no surface display to draw the bars on. The statuses last reported are engine state.</summary>
    public void OnAsdexHoldBarsChanged(string facilityId, IReadOnlyList<AsdexHoldBarState> changed) { }

    /// <summary>Discarded: a bare engine has no surface display to send the configuration to. The configuration is engine state.</summary>
    public void OnAsdexSafetyLogicConfigsChanged(IReadOnlyList<string> facilityIds) { }

    /// <summary>Discarded: a bare engine has no display coasting a track. The coasts are engine state.</summary>
    public void OnDisconnectCoastExpired(IReadOnlyList<ExpiredDisconnectCoastFacet> expired) { }

    /// <summary>Discarded: a bare engine has no display coasting a track. The coasts are engine state.</summary>
    public void OnDisconnectCoastsCleared(IReadOnlyList<string> callsigns) { }

    public void OnTimersChanged() { }

    public void OnConsolidationChanged() { }

    public void OnHeldDeparturesChanged() { }

    public void OnActiveRunwaysChanged() { }

    public void OnWeatherChanged() { }

    public void OnQueuedCommandsShown(string connectionId, string callsign, IReadOnlyList<string> lines) { }
}

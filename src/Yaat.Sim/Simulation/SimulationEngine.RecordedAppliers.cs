using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Simulation;

// The bodies the router's spawn arms and derived-record appliers call: queued-spawn control, the ADD spawn, and the
// setting / weather / generator appliers a recorded change replays through.
public sealed partial class SimulationEngine
{
    /// <summary>
    /// <c>ADD</c>: generates an aircraft from the spawn arguments and puts it into the world. The generation and the
    /// CID draw from the shared RNG and the beacon pool on every run kind, so a replay advances both exactly as the
    /// live run did. When the action comes from a recording, <paramref name="recorded"/> is the aircraft the live run
    /// produced: a derivation that agrees with it changes nothing, and one that disagrees (a divergent world, a
    /// generator that has changed since) is replaced by the recorded aircraft with a <c>replay-fidelity</c> warning —
    /// the recording is the authority for what existed, the derivation for what the shared streams consumed.
    /// <paramref name="checksNavaidCapability"/> refuses a typed spawn at a fix-radial-distance off a navaid that cannot
    /// give it (<see cref="SpawnParser.Parse(string, bool)"/>).
    /// </summary>
    public AddAircraftOutcome AddAircraft(string args, AircraftSnapshotDto? recorded, bool checksNavaidCapability)
    {
        if (Scenario is not { } scenario)
        {
            return AddAircraftOutcome.Refused("No active scenario");
        }

        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(args, checksNavaidCapability);
        if (request is null)
        {
            return AddAircraftOutcome.Refused(parseError);
        }

        AirportGroundLayout? groundLayout = scenario.PrimaryAirportId is not null ? _groundData.GetLayout(scenario.PrimaryAirportId) : null;
        (AircraftState? derived, string? generationError) = AircraftGenerator.Generate(
            request,
            scenario.PrimaryAirportId,
            World.GetSnapshot(),
            groundLayout,
            World.Rng,
            BeaconCodePool
        );

        if (derived is not null)
        {
            derived.ScenarioId = scenario.ScenarioId;
            derived.Ground.Layout = groundLayout;
            ScratchpadRuleEngine.Apply(derived, scenario.ArtccConfig?.GetStarsConfigForFacility(scenario.StudentPosition?.FacilityId ?? ""));
            AddToWorld(derived);
        }

        if (recorded is null)
        {
            return derived is null ? AddAircraftOutcome.Refused(generationError) : new AddAircraftOutcome(derived, derived.ToSnapshot(), null);
        }

        AircraftState state = ReconcileRecordedSpawn(args, recorded, derived, generationError);
        return new AddAircraftOutcome(state, state.ToSnapshot(), null);
    }

    /// <summary>
    /// Holds a recorded <c>ADD</c>'s derivation against the aircraft the live run recorded. Equal snapshots keep the
    /// derived aircraft; otherwise the derived one leaves the world and the pool, the recorded one takes its place, and
    /// the disagreement is logged — it is the instrument that turns a bundle's "commands to X were refused" into a
    /// named cause.
    /// </summary>
    private AircraftState ReconcileRecordedSpawn(string args, AircraftSnapshotDto recorded, AircraftState? derived, string? generationError)
    {
        if ((derived is not null) && (JsonSerializer.Serialize(derived.ToSnapshot()) == JsonSerializer.Serialize(recorded)))
        {
            return derived;
        }

        if (derived is null)
        {
            _logger.ReplayFidelityADDAtTDerived(args, Scenario?.ElapsedSeconds ?? 0, generationError ?? "(no message)", recorded.Callsign);
        }
        else
        {
            _logger.ReplayFidelityADDAtTDerived2(args, Scenario?.ElapsedSeconds ?? 0, derived.Callsign, recorded.Callsign);
            RemoveFromWorld(derived.Callsign);
            BeaconCodePool.Release(derived.Transponder.AssignedCode);
        }

        var state = AircraftState.FromSnapshot(recorded, ResolveSpawnLayout(recorded));
        if (state.Transponder.AssignedCode > 0)
        {
            BeaconCodePool.MarkUsed(state.Transponder.AssignedCode);
        }

        AddToWorld(state);
        return state;
    }

    /// <summary>
    /// <c>SPAWN</c>: pulls a still-queued delayed spawn into the world now and dispatches its presets. Returns the
    /// spawned aircraft, or null when nothing by that callsign is queued.
    /// </summary>
    internal AircraftState? SpawnNow(string callsign)
    {
        SimScenarioState? scenario = Scenario;
        if (scenario is null)
        {
            return null;
        }

        DelayedSpawn? entry = scenario.DelayedQueue.FirstOrDefault(e =>
            e.Aircraft.State.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)
        );
        if (entry is null)
        {
            return null;
        }

        scenario.DelayedQueue.Remove(entry);
        AircraftState state = entry.Aircraft.State;
        state.SpawnedAtSeconds = scenario.ElapsedSeconds;
        // A ground departure manually spawned under an armed airport still holds short until released.
        HeldReleaseService.MarkHeldOnSpawnIfArmed(scenario, state);
        AddToWorld(state);
        DispatchPresetCommands(entry.Aircraft);
        foreach (string msg in entry.Aircraft.AutoTrackMessages)
        {
            EmitTerminal("System", state.Callsign, msg);
        }

        if (state.Approach.Expected is { } expected)
        {
            EmitTerminal("System", state.Callsign, ApproachIds.ExpectingText(expected));
        }

        return state;
    }

    /// <summary>
    /// <c>SPAWNDELAY</c>: re-times a still-queued delayed spawn to <paramref name="seconds"/> from now. False when nothing
    /// by that callsign is queued.
    /// </summary>
    internal bool SpawnDelay(string callsign, int seconds)
    {
        SimScenarioState? scenario = Scenario;
        if (scenario is null)
        {
            return false;
        }

        DelayedSpawn? entry = scenario.DelayedQueue.FirstOrDefault(e =>
            e.Aircraft.State.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)
        );
        if (entry is null)
        {
            return false;
        }

        entry.SpawnAtSeconds = (int)scenario.ElapsedSeconds + seconds;
        return true;
    }

    /// <summary>
    /// A recorded weather load (JSON present) or clear (JSON null), including the METAR re-issuance intent it carried.
    /// The live re-issuer is torn down either way: it is runtime-only, anchored to the wall clock of the run that built
    /// it, and the live host rebuilds it on return to live when re-issuance is still intended.
    /// </summary>
    internal void ApplyRecordedWeatherChange(RecordedWeatherChange weather)
    {
        if (weather.WeatherJson is not null)
        {
            ApplyWeatherJson(weather.WeatherJson);
            if (Scenario is not null)
            {
                Scenario.MetarIssuer = null;
                Scenario.MetarReissuanceEnabled = weather.ReconstructMetars;
            }

            return;
        }

        World.Weather = null;
        if (Scenario is not null)
        {
            Scenario.WeatherTimeline = null;
            Scenario.WeatherSourceJson = null;
            Scenario.MetarIssuer = null;
            Scenario.MetarReissuanceEnabled = false;
        }
    }

    /// <summary>
    /// A replayed automatic go-around change: "AutoGoArounds" carries the reasons (<see cref="AutoGoAroundReasonsExtensions.TryParse"/>);
    /// a recording made before them carries "AutoGoAroundOnOccupiedRunway", the on/off switch of the occupied-runway go-around,
    /// which sets or clears only <see cref="AutoGoAroundReasons.RunwayOccupied"/>.
    /// </summary>
    private static void ApplyAutoGoArounds(SimScenarioState scenario, string setting, string? value)
    {
        if (setting == "AutoGoArounds")
        {
            if (AutoGoAroundReasonsExtensions.TryParse(value, out AutoGoAroundReasons reasons))
            {
                scenario.AutoGoArounds = reasons;
            }

            return;
        }

        if (bool.TryParse(value, out bool occupiedOn))
        {
            scenario.AutoGoArounds = occupiedOn
                ? scenario.AutoGoArounds | AutoGoAroundReasons.RunwayOccupied
                : scenario.AutoGoArounds & ~AutoGoAroundReasons.RunwayOccupied;
        }
    }

    /// <summary>A replayed auto-cross mode change: the scenario takes the mode, and every assigned route is re-checked against it.</summary>
    private void ApplyAutoCrossRunwayMode(SimScenarioState scenario, AutoCrossRunwayMode mode)
    {
        scenario.AutoCrossRunwayMode = mode;
        World.ApplyAutoCrossToActiveTaxiRoutes(mode, scenario.ActiveRunways);
    }

    /// <summary>
    /// A replayed controller-AI configuration (the JSON of <see cref="ControllerAiConfigDto"/>); an empty value turns the AI off
    /// and clears the positions it was published at, so pilots stop calling them in the same second.
    /// One that does not read is logged and leaves the scenario's configuration as it is.
    /// </summary>
    private void ApplyControllerAi(SimScenarioState scenario, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            TurnControllerAiOff(scenario);
            return;
        }

        try
        {
            ControllerAiConfigDto? config = JsonSerializer.Deserialize<ControllerAiConfigDto>(value);
            if (config is null)
            {
                TurnControllerAiOff(scenario);
                return;
            }

            scenario.ControllerAi = ControllerAiConfig.FromSnapshot(config);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            Logger.RecordedControllerAiConfigurationUnreadable(ex, value);
        }
    }

    private static void TurnControllerAiOff(SimScenarioState scenario)
    {
        scenario.ControllerAi = null;
        scenario.SetAiStaffedPositions([]);
    }

    internal void ApplySettingChange(RecordedSettingChange setting)
    {
        SimScenarioState? scenario = Scenario;
        if (scenario is null)
        {
            return;
        }

        // Mirrors yaat-server's SimControlService recorders. Every setting the
        // server records mid-session must round-trip through replay so bundle
        // playback (and snapshot regeneration at export time) matches what the
        // user actually saw live.
        switch (setting.Setting)
        {
            case "AutoClearedToLand":
                if (bool.TryParse(setting.Value, out bool ctl))
                {
                    scenario.AutoClearedToLand = ctl;
                }
                break;
            case "AutoCrossRunwayMode":
                if (Enum.TryParse(setting.Value, out AutoCrossRunwayMode acrMode) && Enum.IsDefined(acrMode))
                {
                    ApplyAutoCrossRunwayMode(scenario, acrMode);
                }
                break;
            case "AutoCrossRunway":
                // A recording made before the three-state mode carries the on/off switch: on pre-cleared every crossing.
                if (bool.TryParse(setting.Value, out bool acr))
                {
                    ApplyAutoCrossRunwayMode(scenario, acr ? AutoCrossRunwayMode.All : AutoCrossRunwayMode.Off);
                }
                break;
            case "StudentLowestWorkedLevel":
                if (setting.Value is "")
                {
                    scenario.StudentLowestWorkedLevel = null;
                }
                else if ((setting.Value is { } lowestCode) && Pilot.AtcPositionLevels.TryParse(lowestCode, out Pilot.AtcPositionLevel lowest))
                {
                    scenario.StudentLowestWorkedLevel = lowest;
                }
                break;
            case "AutoPullUpToParallel":
                // Only affects future landing exits — no active-route walk needed.
                if (bool.TryParse(setting.Value, out bool apup))
                {
                    scenario.AutoPullUpToParallel = apup;
                }
                break;
            case "AutoGoArounds":
            case "AutoGoAroundOnOccupiedRunway":
                ApplyAutoGoArounds(scenario, setting.Setting, setting.Value);
                break;
            case "AutoRejectTakeoffOnOccupiedRunway":
                if (bool.TryParse(setting.Value, out bool arto))
                {
                    scenario.AutoRejectTakeoffOnOccupiedRunway = arto;
                }
                break;
            case "AutoArrivalSpacingOnOccupiedRunway":
                if (bool.TryParse(setting.Value, out bool aaso))
                {
                    scenario.AutoArrivalSpacingOnOccupiedRunway = aaso;
                }
                break;
            case "RunScenarioStripMoves":
                if (bool.TryParse(setting.Value, out bool rssm))
                {
                    scenario.RunScenarioStripMoves = rssm;
                }
                break;
            case "LiveTrafficEnabled":
                if (bool.TryParse(setting.Value, out bool live))
                {
                    scenario.LiveTrafficEnabled = live;
                }
                break;
            case "LiveTrafficCeilingFt":
                if (int.TryParse(setting.Value, out int ceiling))
                {
                    scenario.LiveTrafficCeilingFt = ceiling;
                }
                break;
            case "LiveTrafficFilter":
                scenario.LiveTrafficFilter = setting.Value ?? "";
                break;
            case "LiveTrafficFeedTimeUtc":
                // Diagnostic: where the room stood in the feed. Replay is driven by the recorded samples themselves.
                break;
            case "AutoAcceptDelay":
                if (int.TryParse(setting.Value, out int seconds))
                {
                    scenario.AutoAcceptDelay = seconds < 0 ? TimeSpan.FromSeconds(-1) : TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 60));
                }
                break;
            case "CommandRunDelayMinSeconds":
                if (int.TryParse(setting.Value, out int crdMin))
                {
                    scenario.CommandRunDelayMinSeconds = Math.Clamp(crdMin, 0, 60);
                }
                break;
            case "CommandRunDelayMaxSeconds":
                if (int.TryParse(setting.Value, out int crdMax))
                {
                    scenario.CommandRunDelayMaxSeconds = Math.Clamp(crdMax, 0, 60);
                }
                break;
            case "AutoDeleteMode":
                // Server writes ClientAutoDeleteOverride, not ScenarioAutoDeleteMode.
                // Null/empty string is a valid value: it means "clear the override and
                // fall back to the scenario default".
                scenario.ClientAutoDeleteOverride = string.IsNullOrEmpty(setting.Value) ? null : setting.Value;
                break;
            case "DepartureAutoDeleteDistanceNm":
                // Invariant-culture nm; null/empty turns the departure sweep off.
                if (string.IsNullOrEmpty(setting.Value))
                {
                    scenario.DepartureAutoDeleteDistanceNm = null;
                }
                else if (double.TryParse(setting.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double departureRangeNm))
                {
                    scenario.DepartureAutoDeleteDistanceNm = departureRangeNm;
                }
                break;
            case "ValidateDctFixes":
                if (bool.TryParse(setting.Value, out bool validate))
                {
                    scenario.ValidateDctFixes = validate;
                }
                break;
            case "SoloTrainingMode":
                if (bool.TryParse(setting.Value, out bool soloTrainingMode))
                {
                    scenario.SoloTrainingMode = soloTrainingMode;
                }
                break;
            case "SoloRpoCommandsAllowed":
                if (bool.TryParse(setting.Value, out bool soloRpoCommandsAllowed))
                {
                    scenario.SoloRpoCommandsAllowed = soloRpoCommandsAllowed;
                }
                break;
            case "SoloParkingInitialCallupRatePercent":
                if (int.TryParse(setting.Value, out int parkingRate))
                {
                    ApplySoloPacingRates(
                        parkingRate,
                        scenario.SoloArrivalGeneratorRatePercent,
                        scenario.SoloGoAroundProbabilityPercent,
                        rescheduleFromNow: setting.ElapsedSeconds > 0
                    );
                }
                break;
            case "SoloArrivalGeneratorRatePercent":
                if (int.TryParse(setting.Value, out int arrivalRate))
                {
                    ApplySoloPacingRates(
                        scenario.SoloParkingInitialCallupRatePercent,
                        arrivalRate,
                        scenario.SoloGoAroundProbabilityPercent,
                        rescheduleFromNow: setting.ElapsedSeconds > 0
                    );
                }
                break;
            case "SoloGoAroundProbabilityPercent":
                if (int.TryParse(setting.Value, out int goAroundPct))
                {
                    ApplySoloPacingRates(
                        scenario.SoloParkingInitialCallupRatePercent,
                        scenario.SoloArrivalGeneratorRatePercent,
                        goAroundPct,
                        rescheduleFromNow: setting.ElapsedSeconds > 0
                    );
                }
                break;
            case "ControllerAi":
                ApplyControllerAi(scenario, setting.Value);
                break;
            case "RpoShowPilotSpeech":
                if (bool.TryParse(setting.Value, out bool rpoShowPilotSpeech))
                {
                    scenario.RpoShowPilotSpeech = rpoShowPilotSpeech;
                }
                break;
            case "PilotsSayWhenToDescend":
                if (bool.TryParse(setting.Value, out bool pilotsSayWhenToDescend))
                {
                    scenario.PilotsSayWhenToDescend = pilotsSayWhenToDescend;
                }
                break;
        }
    }

    /// <summary>
    /// Replaces every generator on the live scenario from a <see cref="GeneratorsPayload"/> JSON document.
    /// A generator whose id survives the edit keeps its spawn cadence and activation, so toggling one row
    /// does not re-phase the rest of the traffic; a newly added generator starts one interval from now.
    /// Already-spawned aircraft keep flying. The swap is best-effort per generator: entries with
    /// unresolvable runways are dropped and reported in the returned warnings.
    /// </summary>
    public List<string> ApplyGeneratorsJson(string generatorsJson)
    {
        var warnings = new List<string>();
        SimScenarioState? scenario = Scenario;
        if (scenario is null)
        {
            warnings.Add("No active scenario");
            return warnings;
        }

        GeneratorsPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<GeneratorsPayload>(generatorsJson);
        }
        catch (JsonException ex)
        {
            warnings.Add($"Invalid generators JSON: {ex.Message}");
            return warnings;
        }

        if (payload is null)
        {
            warnings.Add("Generators JSON deserialized to null");
            return warnings;
        }

        var priorCadence = scenario
            .Generators.Cast<IGeneratorRuntimeState>()
            .Concat(scenario.VfrArrivalGenerators)
            .Concat(scenario.OverflightGenerators)
            .GroupBy(g => g.ConfigBase.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (g.First().NextSpawnSeconds, g.First().WasActive), StringComparer.Ordinal);

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string airportId = scenario.PrimaryAirportId ?? "";

        var newArrivals = new List<GeneratorState>();
        foreach (ScenarioGeneratorConfig cfg in payload.AircraftGenerators)
        {
            string runwayId = cfg.Runway ?? "";
            RunwayInfo? runway = navDb.GetRunway(airportId, runwayId);
            if (runway is null)
            {
                warnings.Add($"Generator '{cfg.Id}': runway {RunwayIdentifier.ToDisplayDesignator(runwayId)} not found at {airportId}");
                continue;
            }

            (double next, bool wasActive) = ResumeCadence(cfg, scaledByArrivalRate: true);
            newArrivals.Add(
                new GeneratorState
                {
                    Config = cfg,
                    Runway = runway,
                    NextSpawnSeconds = next,
                    WasActive = wasActive,
                }
            );
        }

        var newVfrArrivals = new List<VfrArrivalGeneratorState>();
        foreach (VfrArrivalGeneratorConfig cfg in payload.VfrArrivalGenerators)
        {
            (double next, bool wasActive) = ResumeCadence(cfg, scaledByArrivalRate: true);
            newVfrArrivals.Add(
                new VfrArrivalGeneratorState
                {
                    Config = cfg,
                    NextSpawnSeconds = next,
                    WasActive = wasActive,
                }
            );
        }

        var newOverflights = new List<OverflightGeneratorState>();
        foreach (OverflightGeneratorConfig cfg in payload.OverflightGenerators)
        {
            (double next, bool wasActive) = ResumeCadence(cfg, scaledByArrivalRate: false);
            newOverflights.Add(
                new OverflightGeneratorState
                {
                    Config = cfg,
                    NextSpawnSeconds = next,
                    WasActive = wasActive,
                }
            );
        }

        scenario.Generators.Clear();
        scenario.Generators.AddRange(newArrivals);
        scenario.VfrArrivalGenerators.Clear();
        scenario.VfrArrivalGenerators.AddRange(newVfrArrivals);
        scenario.OverflightGenerators.Clear();
        scenario.OverflightGenerators.AddRange(newOverflights);
        return warnings;

        (double NextSpawnSeconds, bool WasActive) ResumeCadence(IGeneratorConfig cfg, bool scaledByArrivalRate)
        {
            if (priorCadence.TryGetValue(cfg.Id, out (double NextSpawnSeconds, bool WasActive) prior))
            {
                return prior;
            }

            double interval = scaledByArrivalRate
                ? ScenarioPacing.EffectiveArrivalGeneratorIntervalSeconds(cfg.IntervalTime, scenario.SoloArrivalGeneratorRatePercent)
                : cfg.IntervalTime;
            return (scenario.ElapsedSeconds + interval, false);
        }
    }

    internal void ApplyWeatherJson(string weatherJson)
    {
        WeatherParseResult parseResult = WeatherTimelineParser.Parse(weatherJson);
        if (parseResult.IsTimeline)
        {
            if (Scenario is not null)
            {
                Scenario.WeatherTimeline = parseResult.Timeline;
                Scenario.WeatherSourceJson = weatherJson;
            }
            World.Weather = parseResult.Timeline!.GetWeatherAt(Scenario?.ElapsedSeconds ?? 0);
        }
        else if (parseResult.IsProfile)
        {
            if (Scenario is not null)
            {
                Scenario.WeatherTimeline = null;
                Scenario.WeatherSourceJson = weatherJson;
            }
            World.Weather = parseResult.Profile;
        }
    }
}

internal static partial class SimulationEngineRecordedAppliersLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Recorded controller AI configuration ignored, it does not read: {Value}")]
    internal static partial void RecordedControllerAiConfigurationUnreadable(this ILogger logger, Exception ex, string value);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "replay-fidelity: ADD '{Args}' at t={Seconds} derived no aircraft ({Error}); spawning the recorded {Recorded} instead"
    )]
    internal static partial void ReplayFidelityADDAtTDerived(this ILogger logger, string args, double seconds, string error, string recorded);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "replay-fidelity: ADD '{Args}' at t={Seconds} derived {Derived} where the live session recorded {Recorded}; "
            + "spawning the recorded aircraft instead"
    )]
    internal static partial void ReplayFidelityADDAtTDerived2(this ILogger logger, string args, double seconds, string derived, string recorded);
}

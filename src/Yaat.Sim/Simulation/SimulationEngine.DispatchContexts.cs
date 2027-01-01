using Yaat.Sim.Asdex;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Simulation;

/// <summary>The dispatch contexts the engine builds from its room state, one per route a command takes to the dispatcher.</summary>
public sealed partial class SimulationEngine
{
    /// <summary>The dispatch context for a controller-issued command against <paramref name="aircraft"/> on this engine.</summary>
    internal DispatchContext BuildDispatchContext(AircraftState aircraft, bool isScenarioScripted, bool isControllerAi, string? facilityHint)
    {
        AirportGroundLayout? groundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft);
        return new DispatchContext
        {
            GroundLayout = groundLayout,
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = Scenario?.ValidateDctFixes ?? true,
            AutoCrossRunwayMode = Scenario?.AutoCrossRunwayMode ?? AutoCrossRunwayMode.Off,
            AutoPullUpToParallel = Scenario?.AutoPullUpToParallel ?? false,
            SoloTrainingMode = Scenario?.SoloTrainingMode ?? false,
            SoloRpoCommandsAllowed = Scenario?.SoloRpoCommandsAllowed ?? false,
            RpoShowPilotSpeech = Scenario?.RpoShowPilotSpeech ?? false,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = AwaitQueuedReadbacks,
            PilotRetuned = null,
            ArtccConfig = Scenario?.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario?.AsdexSafetyLogicConfigs ?? AsdexSafetyLogicSeed.Empty,
            ToweredAirports = Scenario?.ToweredAirports ?? ToweredAirports.Empty,
            ActiveRunways = Scenario?.ActiveRunways ?? ActiveRunways.Empty,
            ScenarioElapsedSeconds = Scenario?.ElapsedSeconds ?? 0,
            SessionStartUtc = Scenario?.SessionStartUtc ?? SimScenarioState.ProcessDayUtc,
            PreserveConditionals = false,
            IsScenarioScripted = isScenarioScripted,
            IsControllerAi = isControllerAi,
            FacilityHint = facilityHint ?? Scenario?.StudentPosition?.FacilityId,
            StudentPosition = Scenario?.StudentPosition,
            AtcPositions = Scenario?.AtcPositions ?? [],
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => DispatchSpeechContextFor(ac, isScenarioScripted),
            PilotContacts = Scenario?.PilotContacts ?? PilotContactRoster.Empty,
            ScriptedArm = ScriptedArmFor(null),
        };
    }

    /// <summary>The context a scenario preset fires under, acting as <paramref name="actingAs"/>.</summary>
    private DispatchContext BuildTimedPresetContext(AircraftState aircraft, TrackOwner? actingAs)
    {
        SimScenarioState scenario = Scenario!;
        return new DispatchContext
        {
            GroundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft),
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = scenario.ValidateDctFixes,
            AutoCrossRunwayMode = scenario.AutoCrossRunwayMode,
            AutoPullUpToParallel = scenario.AutoPullUpToParallel,
            SoloTrainingMode = scenario.SoloTrainingMode,
            SoloRpoCommandsAllowed = scenario.SoloRpoCommandsAllowed,
            RpoShowPilotSpeech = scenario.RpoShowPilotSpeech,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ArtccConfig = scenario.ArtccConfig,
            AsdexSafetyLogicConfigs = scenario.AsdexSafetyLogicConfigs,
            ToweredAirports = scenario.ToweredAirports,
            ActiveRunways = scenario.ActiveRunways,
            ScenarioElapsedSeconds = scenario.ElapsedSeconds,
            SessionStartUtc = scenario.SessionStartUtc,
            PreserveConditionals = false,
            IsScenarioScripted = true,
            IsControllerAi = false,
            FacilityHint = scenario.StudentPosition?.FacilityId,
            StudentPosition = scenario.StudentPosition,
            AtcPositions = scenario.AtcPositions,
            ActingAs = actingAs,
            ScriptedArm = ScriptedArmFor(actingAs),
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => PilotSpeechContextFor(ac, ac.HasControllerAcknowledgedInitialContact),
        };
    }

    /// <summary>The context a queued block restored from a snapshot is rebuilt under.</summary>
    private DispatchContext BuildRehydrationContext(AircraftState aircraft, CommandBlock block)
    {
        AirportGroundLayout? groundLayout = aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft);
        return new DispatchContext
        {
            GroundLayout = groundLayout,
            Rng = World.Rng,
            Weather = World.Weather,
            FindAircraft = FindAircraft,
            ListAircraft = () => World.GetSnapshot(),
            ValidateDctFixes = Scenario?.ValidateDctFixes ?? true,
            AutoCrossRunwayMode = Scenario?.AutoCrossRunwayMode ?? AutoCrossRunwayMode.Off,
            AutoPullUpToParallel = Scenario?.AutoPullUpToParallel ?? false,
            SoloTrainingMode = Scenario?.SoloTrainingMode ?? false,
            SoloRpoCommandsAllowed = Scenario?.SoloRpoCommandsAllowed ?? false,
            RpoShowPilotSpeech = Scenario?.RpoShowPilotSpeech ?? false,
            TerminalEmitter = AddTerminalEntry,
            AwaitReadbacks = AwaitQueuedReadbacks,
            PilotRetuned = null,
            ArtccConfig = Scenario?.ArtccConfig,
            AsdexSafetyLogicConfigs = Scenario?.AsdexSafetyLogicConfigs ?? AsdexSafetyLogicSeed.Empty,
            ToweredAirports = Scenario?.ToweredAirports ?? ToweredAirports.Empty,
            ActiveRunways = Scenario?.ActiveRunways ?? ActiveRunways.Empty,
            ScenarioElapsedSeconds = Scenario?.ElapsedSeconds ?? 0,
            SessionStartUtc = Scenario?.SessionStartUtc ?? SimScenarioState.ProcessDayUtc,
            PreserveConditionals = true,
            IsScenarioScripted = block.IsScenarioScripted,
            IsControllerAi = block.IsControllerAi,
            FacilityHint = Scenario?.StudentPosition?.FacilityId,
            ScriptedArm = ScriptedArmFor(null),
            StudentPosition = Scenario?.StudentPosition,
            AtcPositions = Scenario?.AtcPositions ?? [],
            LayoutForAirport = ResolveAirportLayout,
            SpeechContextFor = ac => DispatchSpeechContextFor(ac, block.IsScenarioScripted),
        };
    }
}

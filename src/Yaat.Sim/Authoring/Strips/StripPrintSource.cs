using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>Where a scenario aircraft's printed strip fields come from.</summary>
public enum StripPrintSourceKind
{
    /// <summary>Nothing prints: no flight plan and no DA preset the session runs.</summary>
    None,

    /// <summary>The scenario's flight plan.</summary>
    FlightPlan,

    /// <summary>A DA preset, which files the plan and prints the strip when it fires.</summary>
    DaPreset,
}

/// <summary>A scenario aircraft's printed strip and where it comes from.</summary>
/// <param name="Source">Where the fields come from.</param>
/// <param name="Fields">The printed fields as the engine's strip code builds them; null for <see cref="StripPrintSourceKind.None"/>.</param>
/// <param name="PresetId">The DA preset's id, for <see cref="StripPrintSourceKind.DaPreset"/>.</param>
/// <param name="PresetText">The DA preset's command text, for <see cref="StripPrintSourceKind.DaPreset"/>.</param>
/// <param name="FiringTimeSeconds">When the DA fires, in seconds after spawn, for <see cref="StripPrintSourceKind.DaPreset"/>.</param>
public sealed record StripPrintResult(
    StripPrintSourceKind Source,
    IReadOnlyList<string>? Fields,
    string? PresetId,
    string? PresetText,
    int? FiringTimeSeconds
);

/// <summary>The DA preset the session runs for a planless aircraft.</summary>
/// <param name="PresetId">The preset's id.</param>
/// <param name="PresetText">The preset's command text.</param>
/// <param name="Command">The DA it files.</param>
/// <param name="FiringTimeSeconds">
/// When it fires: the preset's offset, or behind a leading WAIT the second the engine fires its payload
/// (<c>SimulationEngine.WaitPayloadFiringSecond</c>); behind a WAITD its earliest, the preset's offset.
/// </param>
public sealed record StripDaPreset(string PresetId, string PresetText, CreateAbbreviatedFlightPlanCommand Command, int FiringTimeSeconds);

/// <summary>
/// What a scenario aircraft's strip prints, from Yaat.Sim's own strip code (<see cref="StripMutations"/>): a filed plan's
/// fields; for an aircraft with no plan, the fields its DA preset files (<see cref="FlightPlanNormalization.FromCreateAbbreviatedCommand"/>
/// applied by the engine's own amendment code), which print to the departure printer when the DA fires; else nothing. A
/// DA is read as the engine's scripted route reads a preset, so a DA the session refuses (behind a condition, after
/// another block, with a departure*destination token, on an aircraft with a plan) is no DA here.
/// </summary>
public static class StripPrintSource
{
    /// <summary>Box 5 of a DA with no code of its own: the engine draws one from its pool when the DA fires.</summary>
    public const string UndrawnBeacon = "####";

    private static readonly ILogger Log = SimLog.CreateLogger("StripPrintSource");

    /// <summary>The printed strip of a scenario aircraft and its source.</summary>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <param name="primaryAirportId">The scenario's primary airport.</param>
    /// <param name="primaryApproach">The scenario's primary approach, or null.</param>
    /// <param name="displayDestinationAirportIds">Whether box 8 shows the destination beside the departure.</param>
    /// <param name="arrivalEtaMinutes">The ETA an arrival strip prints; null for a departure strip.</param>
    /// <returns>The source and the fields.</returns>
    public static StripPrintResult Resolve(
        ScenarioAircraft aircraft,
        string? primaryAirportId,
        string? primaryApproach,
        bool displayDestinationAirportIds,
        double? arrivalEtaMinutes
    )
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        AircraftState state = ScenarioLoader.CreateBaseState(aircraft, primaryAirportId, primaryApproach);
        StripPrintResult result;
        if (aircraft.FlightPlan is not null)
        {
            string[] fields =
                (arrivalEtaMinutes is { } eta)
                    ? StripMutations.BuildArrivalStripFields(state, (DateTime?)null, eta)
                    : StripMutations.BuildDepartureStripFields(state, (DateTime?)null, displayDestinationAirportIds);
            result = new StripPrintResult(StripPrintSourceKind.FlightPlan, fields, null, null, null);
        }
        else if (FindDaPreset(aircraft) is { } da)
        {
            result = new StripPrintResult(
                StripPrintSourceKind.DaPreset,
                DaFields(state, da, displayDestinationAirportIds),
                da.PresetId,
                da.PresetText,
                da.FiringTimeSeconds
            );
        }
        else
        {
            result = new StripPrintResult(StripPrintSourceKind.None, null, null, null, null);
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Strip print source of {Callsign}: {Source}", aircraft.AircraftId, result.Source);
        }

        return result;
    }

    /// <summary>
    /// The DA preset the session runs for an aircraft with no flight plan: the first the engine fires (by firing time,
    /// then a second's presets before its WAIT payloads, then <c>SimulationEngine.SameSecondPresetRank</c>) of the presets
    /// the scripted route takes as a block holding a DA (<c>SimulationEngine.ScriptedPresetCommands</c>), read after a
    /// leading <c>AS {tcp}</c> as the engine splits it. Null for an aircraft with a plan, whose DA the engine refuses
    /// (DUP NEW ID).
    /// </summary>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <returns>The DA preset, or null.</returns>
    public static StripDaPreset? FindDaPreset(ScenarioAircraft aircraft)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        if (aircraft.FlightPlan is not null)
        {
            return null;
        }

        List<PresetCommand> presets = aircraft.PresetCommands;
        bool spawnsAtLoad = SimulationEngine.SpawnsAtLoad(aircraft);
        return presets
            .SelectMany<PresetCommand, (StripDaPreset Da, bool Deferred, int TimeOffset, int Index)>(
                (preset, index) => (DaOf(preset, spawnsAtLoad) is { } found) ? [(found.Da, found.Deferred, preset.TimeOffset, Index: index)] : []
            )
            .OrderBy(e => e.Da.FiringTimeSeconds)
            .ThenBy(e => e.Deferred)
            .ThenBy(e => e.TimeOffset)
            .ThenBy(e => SimulationEngine.SameSecondPresetRank(e.TimeOffset, e.Index))
            .Select(e => e.Da)
            .FirstOrDefault();
    }

    // The preset's DA when the scripted route runs it: its first DA, unless the block holds a verb a preset refuses; and
    // whether it fires from a WAIT or WAITD deferral, in its second's physics after that second's presets. Its firing
    // second depends on whether the aircraft spawns at load (SimulationEngine.WaitPayloadFiringSecond).
    private static (StripDaPreset Da, bool Deferred)? DaOf(PresetCommand preset, bool spawnsAtLoad)
    {
        string command = PresetActingAs.Split(preset.Command).Command;
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, null, ctx: FixResolutionContext.None);
        if (
            (!parsed.IsSuccess)
            || (parsed.Value is not { } compound)
            || (SimulationEngine.ScriptedPresetCommands(compound, out ParsedCommand? gate) is not { } commands)
            || commands.Exists(SimulationEngine.IsRefusedInPreset)
            || (commands.OfType<CreateAbbreviatedFlightPlanCommand>().FirstOrDefault() is not { } da)
        )
        {
            return null;
        }

        int waitSeconds = (gate is WaitCommand wait) ? (int)Math.Ceiling(wait.Seconds) : 0;
        int firing = SimulationEngine.WaitPayloadFiringSecond(preset.TimeOffset, waitSeconds, spawnsAtLoad);
        return (new StripDaPreset(preset.Id, preset.Command, da, firing), gate is not null);
    }

    // The departure strip the DA prints: the base state amended as the engine amends it, box 5 marked when the DA gives no
    // code.
    private static string[] DaFields(AircraftState state, StripDaPreset da, bool displayDestinationAirportIds)
    {
        SimulationEngine.ApplyFlightPlanAmendment(state, FlightPlanNormalization.FromCreateAbbreviatedCommand(da.Command));
        string[] fields = StripMutations.BuildDepartureStripFields(state, (DateTime?)null, displayDestinationAirportIds);
        if (string.IsNullOrEmpty(fields[StripMutations.FieldIdxBeacon]))
        {
            fields[StripMutations.FieldIdxBeacon] = UndrawnBeacon;
        }

        return fields;
    }
}

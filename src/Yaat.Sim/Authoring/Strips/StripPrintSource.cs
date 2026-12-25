using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>Where a scenario aircraft's printed strip fields come from.</summary>
public enum StripPrintSourceKind
{
    /// <summary>Nothing prints: no flight plan and no filing preset (DA, FP or VP) the session runs.</summary>
    None,

    /// <summary>The scenario's flight plan.</summary>
    FlightPlan,

    /// <summary>A DA preset, which files the plan and prints the strip when it fires.</summary>
    DaPreset,

    /// <summary>An FP or VP preset, which files the plan and prints the strip when it fires.</summary>
    FpPreset,
}

/// <summary>A scenario aircraft's printed strip and where it comes from.</summary>
/// <param name="Source">Where the fields come from.</param>
/// <param name="Fields">The printed fields as the engine's strip code builds them; null for <see cref="StripPrintSourceKind.None"/>.</param>
/// <param name="PresetId">The filing preset's id, for a DA or FP preset source.</param>
/// <param name="PresetText">The filing preset's command text, for a DA or FP preset source.</param>
/// <param name="FiringTimeSeconds">When the filing preset fires, in seconds after spawn, for a DA or FP preset source.</param>
/// <param name="Verb">The filing preset's verb (<c>DA</c>, <c>FP</c> or <c>VP</c>), for a DA or FP preset source.</param>
public sealed record StripPrintResult(
    StripPrintSourceKind Source,
    IReadOnlyList<string>? Fields,
    string? PresetId,
    string? PresetText,
    int? FiringTimeSeconds,
    string? Verb
);

/// <summary>The filing preset (DA, FP or VP) the session runs first for a planless aircraft.</summary>
/// <param name="Verb">The filing verb: <c>DA</c>, <c>FP</c> or <c>VP</c>.</param>
/// <param name="PresetId">The preset's id.</param>
/// <param name="PresetText">The preset's command text.</param>
/// <param name="Command">
/// The command it files: a <see cref="CreateAbbreviatedFlightPlanCommand"/> for a DA, a <see cref="CreateFlightPlanCommand"/>
/// for an FP or VP.
/// </param>
/// <param name="FiringTimeSeconds">
/// When it fires: the preset's offset, or behind a leading WAIT the second the engine fires its payload
/// (<c>SimulationEngine.WaitPayloadFiringSecond</c>); behind a WAITD its earliest, the preset's offset.
/// </param>
public sealed record StripFilingPreset(string Verb, string PresetId, string PresetText, ParsedCommand Command, int FiringTimeSeconds);

/// <summary>
/// What a scenario aircraft's strip prints, from Yaat.Sim's own strip code (<see cref="StripMutations"/>): a filed plan's
/// fields; for an aircraft with no plan, the fields its first filing preset files (a DA through
/// <see cref="FlightPlanNormalization.FromCreateAbbreviatedCommand"/>, an FP or VP through
/// <see cref="FlightPlanNormalization.FromCreateCommand"/>, applied by the engine's own amendment code), which print to
/// the departure printer when it fires; else nothing. A filing preset is read as the engine's scripted route reads a
/// preset, so one the session refuses (behind a condition, after another block, with a departure*destination token,
/// joined behind an offset-0 CFIX, on an aircraft with a plan) is none here.
/// </summary>
public static class StripPrintSource
{
    /// <summary>Box 5 of a filing preset with no code of its own: the engine draws one from its pool when it fires.</summary>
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
            result = new StripPrintResult(StripPrintSourceKind.FlightPlan, fields, null, null, null, null);
        }
        else if (FindFilingPreset(aircraft) is { } filing)
        {
            result = new StripPrintResult(
                (filing.Command is CreateAbbreviatedFlightPlanCommand) ? StripPrintSourceKind.DaPreset : StripPrintSourceKind.FpPreset,
                FilingFields(state, filing, displayDestinationAirportIds),
                filing.PresetId,
                filing.PresetText,
                filing.FiringTimeSeconds,
                filing.Verb
            );
        }
        else
        {
            result = new StripPrintResult(StripPrintSourceKind.None, null, null, null, null, null);
        }

        Log.StripPrintSourceOf(aircraft.AircraftId, result.Source);

        return result;
    }

    /// <summary>
    /// The filing preset (DA, FP or VP) the session runs first for an aircraft with no flight plan: the first the engine
    /// fires (by firing time, then a second's presets before its WAIT payloads, then
    /// <c>SimulationEngine.SameSecondPresetRank</c>) of the presets the scripted route takes as a block holding a filing
    /// command (<c>SimulationEngine.ScriptedPresetCommands</c>), read after a leading <c>AS {tcp}</c> as the engine splits
    /// it. A later filing preset amends the plan the first one filed (a DA answers DUP NEW ID), so it is not the print
    /// source. Offset-0 presets the engine joins behind a CFIX (<c>SimulationEngine.ComposesCfix</c>) are refused there and
    /// are skipped. Null for an aircraft with a plan.
    /// </summary>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <returns>The filing preset, or null.</returns>
    public static StripFilingPreset? FindFilingPreset(ScenarioAircraft aircraft)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        if (aircraft.FlightPlan is not null)
        {
            return null;
        }

        List<PresetCommand> presets = aircraft.PresetCommands;
        bool spawnsAtLoad = SimulationEngine.SpawnsAtLoad(aircraft);
        bool skipsComposed = SimulationEngine.ComposesCfix([.. presets.Where(IsComposable).Select(p => p.Command)]);
        return presets
            .SelectMany<PresetCommand, (StripFilingPreset Filing, bool Deferred, int TimeOffset, int Index)>(
                (preset, index) =>
                    ((!skipsComposed || !IsComposable(preset)) && (FilingOf(preset, spawnsAtLoad) is { } found))
                        ? [(found.Filing, found.Deferred, preset.TimeOffset, Index: index)]
                        : []
            )
            .OrderBy(e => e.Filing.FiringTimeSeconds)
            .ThenBy(e => e.Deferred)
            .ThenBy(e => e.TimeOffset)
            .ThenBy(e => SimulationEngine.SameSecondPresetRank(e.TimeOffset, e.Index))
            .Select(e => e.Filing)
            .FirstOrDefault();
    }

    // An offset-0 preset not led by AS {tcp}: one the engine may join with the others at spawn (DispatchPresetCommands).
    private static bool IsComposable(PresetCommand preset) => (preset.TimeOffset <= 0) && (PresetActingAs.Split(preset.Command).Tcp is null);

    // The preset's filing command when the scripted route runs it: its first DA, FP or VP, unless the block holds a verb a
    // preset refuses; and whether it fires from a WAIT or WAITD deferral, in its second's physics after that second's
    // presets. Its firing second depends on whether the aircraft spawns at load (SimulationEngine.WaitPayloadFiringSecond).
    private static (StripFilingPreset Filing, bool Deferred)? FilingOf(PresetCommand preset, bool spawnsAtLoad)
    {
        string command = PresetActingAs.Split(preset.Command).Command;
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, null, ctx: FixResolutionContext.None);
        if (
            (!parsed.IsSuccess)
            || (parsed.Value is not { } compound)
            || (SimulationEngine.ScriptedPresetCommands(compound, out ParsedCommand? gate) is not { } commands)
            || commands.Exists(SimulationEngine.IsRefusedInPreset)
            || (commands.Find(c => c is CreateAbbreviatedFlightPlanCommand or CreateFlightPlanCommand) is not { } filing)
        )
        {
            return null;
        }

        int waitSeconds = (gate is WaitCommand wait) ? (int)Math.Ceiling(wait.Seconds) : 0;
        int firing = SimulationEngine.WaitPayloadFiringSecond(preset.TimeOffset, waitSeconds, spawnsAtLoad);
        return (new StripFilingPreset(VerbOf(filing), preset.Id, preset.Command, filing, firing), gate is not null);
    }

    // FP and VP parse to one command, told apart by the rules they file: VP files VFR, FP IFR or OTP.
    private static string VerbOf(ParsedCommand filing) =>
        filing switch
        {
            CreateFlightPlanCommand create => string.Equals(create.FlightRules, "VFR", StringComparison.OrdinalIgnoreCase) ? "VP" : "FP",
            _ => "DA",
        };

    // The departure strip the filing prints: the base state amended as the engine amends it (ActionArms.FlightPlan), box 5
    // marked when the filing gives no code.
    private static string[] FilingFields(AircraftState state, StripFilingPreset filing, bool displayDestinationAirportIds)
    {
        FlightPlanAmendment amendment = filing.Command switch
        {
            CreateAbbreviatedFlightPlanCommand abbreviated => FlightPlanNormalization.FromCreateAbbreviatedCommand(abbreviated),
            CreateFlightPlanCommand create => FlightPlanNormalization.FromCreateCommand(create),
            _ => throw new InvalidOperationException($"Filing preset {filing.PresetId} holds no filing command: {filing.Command.GetType().Name}"),
        };
        SimulationEngine.ApplyFlightPlanAmendment(state, amendment);
        string[] fields = StripMutations.BuildDepartureStripFields(state, (DateTime?)null, displayDestinationAirportIds);
        if (string.IsNullOrEmpty(fields[StripMutations.FieldIdxBeacon]))
        {
            fields[StripMutations.FieldIdxBeacon] = UndrawnBeacon;
        }

        return fields;
    }
}

internal static partial class StripPrintSourceLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Strip print source of {Callsign}: {Source}")]
    internal static partial void StripPrintSourceOf(this ILogger logger, string callsign, StripPrintSourceKind source);
}

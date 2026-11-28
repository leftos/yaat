using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// The Scenario Editor's strip checks for one aircraft: its owned strip steps replayed in time order over where the
/// strip starts (<see cref="StripSpawnDefault"/>), each judged by the handlers' own preconditions
/// (<see cref="StripPreconditions"/>), plus the arrival and approach-student timing notes and the spawn-placement
/// notes. An aircraft with no strip step and no spawn placement gets none; with no ARTCC configuration or student
/// position the checks report themselves not checked.
/// </summary>
public static class StripChecks
{
    /// <summary>The note on an arrival's steps: its strip prints only when the aircraft is close.</summary>
    public static readonly string ArrivalPrintText = string.Create(
        CultureInfo.InvariantCulture,
        $"prints when airborne and less than {StripMutations.ArrivalAutoPrintMinutes:0} minutes from arrival (facility must enable arrival strips)"
    );

    /// <summary>The note on a spawn placement stored for an arrival.</summary>
    public const string ArrivalPlacementText = "spawn bay is not used for arrival strips; they print to the arrival printer";

    /// <summary>The note on an arrival whose student facility does not enable arrival strips.</summary>
    public const string ArrivalStripsOffText = "no arrival strip will print automatically";

    /// <summary>
    /// The finding on a step of airborne pattern traffic that names its <c>ARRIVAL_</c> strip: the engine prints that
    /// strip too, which the checks do not model.
    /// </summary>
    public const string PatternArrivalStripText = "Not checked: pattern traffic also gets an arrival strip";

    /// <summary>The finding when no ARTCC configuration is loaded.</summary>
    public const string NoConfigText = "Not checked: no ARTCC config";

    /// <summary>The finding when the scenario names no student position the configuration resolves.</summary>
    public const string NoStudentText = "Not checked: no student position";

    private static readonly ILogger Log = SimLog.CreateLogger("StripChecks");

    private enum StripLocation
    {
        Absent,
        Printer,
        Bay,
        Pending,
    }

    /// <summary>The approach student's note: where and when the strip appears.</summary>
    /// <param name="bayName">The takeoff-roll bay's name.</param>
    /// <returns>The text.</returns>
    public static string TakeoffRollText(string bayName) =>
        $"the strip appears in the {bayName} bay when the aircraft starts its takeoff roll. A step before then fails unless a spawn bay is set.";

    /// <summary>Checks one aircraft's strip steps and spawn placement. Never throws on a scenario it can read.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <returns>The findings.</returns>
    public static IReadOnlyList<ScenarioEditIssue> Check(Scenario scenario, ScenarioAircraft aircraft, StripCheckInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(aircraft);
        ArgumentNullException.ThrowIfNull(inputs);
        IReadOnlyList<StripStep> owned = StripPresets.Read(aircraft, inputs.PrimaryAirportId).Owned;
        ScenarioStripBayAssignment? assignment = StripSpawnPlacement.Get(scenario, aircraft.Id);
        if ((owned.Count == 0) && (assignment is null))
        {
            return [];
        }

        // A spawn placement alone is no strip step: without its inputs it is skipped, not reported.
        if (NotCheckedReason(inputs) is { } reason)
        {
            return (owned.Count == 0) ? [] : [AircraftIssue(ScenarioEditIssueSeverity.NotChecked, aircraft, ScenarioEditFields.FlightStrip, reason)];
        }

        var issues = new List<ScenarioEditIssue>();
        StripSpawnTarget target = StripSpawnDefault.Resolve(inputs, aircraft, assignment);
        AddTargetFindings(aircraft, assignment, target, issues);
        AddStepFindings(new Replay(aircraft, inputs, target), owned, issues);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("Strip checks of {Callsign}: {Count} findings over {Steps} steps", aircraft.AircraftId, issues.Count, owned.Count);
        }

        return issues;
    }

    private static string? NotCheckedReason(StripCheckInputs inputs) =>
        (inputs.Config is null) ? NoConfigText
        : string.IsNullOrEmpty(inputs.StudentCallsign) ? NoStudentText
        : null;

    private static void AddTargetFindings(
        ScenarioAircraft aircraft,
        ScenarioStripBayAssignment? assignment,
        StripSpawnTarget target,
        List<ScenarioEditIssue> issues
    )
    {
        bool isArrival = target.Kind is StripSpawnTargetKind.ArrivalPrinter or StripSpawnTargetKind.ArrivalStripsOff;
        if (isArrival && (assignment is not null))
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.StripSpawnBay, ArrivalPlacementText));
        }

        if (target.Kind == StripSpawnTargetKind.ArrivalStripsOff)
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.FlightStrip, ArrivalStripsOffText));
        }
    }

    // Replays the owned steps in time order (ties in preset order, as the preset queue fires them), moving the strip's
    // place as a move or a delete would, and judging each step where the strip is when it fires.
    private static void AddStepFindings(Replay replay, IReadOnlyList<StripStep> owned, List<ScenarioEditIssue> issues)
    {
        foreach (StripStep step in owned.OrderBy(s => s.TimeOffsetSeconds))
        {
            if (replay.Location == StripLocation.Pending)
            {
                issues.Add(TakeoffRollIssue(replay, step));
                continue;
            }

            if (replay.NamesUntrackedArrivalStrip(step))
            {
                issues.Add(StepIssue(ScenarioEditIssueSeverity.NotChecked, replay.Aircraft, step, PatternArrivalStripText));
                continue;
            }

            if (replay.Target.Kind == StripSpawnTargetKind.ArrivalPrinter)
            {
                issues.Add(StepIssue(ScenarioEditIssueSeverity.Warning, replay.Aircraft, step, ArrivalPrintText));
            }

            if (replay.Apply(step) is { } error)
            {
                issues.Add(StepIssue(ScenarioEditIssueSeverity.Error, replay.Aircraft, step, error));
            }
        }
    }

    private static ScenarioEditIssue TakeoffRollIssue(Replay replay, StripStep step) =>
        StepIssue(
            (step.TimeOffsetSeconds <= 0) ? ScenarioEditIssueSeverity.Error : ScenarioEditIssueSeverity.Warning,
            replay.Aircraft,
            step,
            TakeoffRollText(replay.Target.Bay?.Bay.Name ?? "")
        );

    private static ScenarioEditIssue StepIssue(ScenarioEditIssueSeverity severity, ScenarioAircraft aircraft, StripStep step, string message) =>
        new(severity, aircraft.Id, aircraft.AircraftId, ScenarioEditFields.PresetCommand, step.PresetId, message);

    private static ScenarioEditIssue AircraftIssue(ScenarioEditIssueSeverity severity, ScenarioAircraft aircraft, string field, string message) =>
        new(severity, aircraft.Id, aircraft.AircraftId, field, null, message);

    private static StripLocation StartOf(StripSpawnTarget target) =>
        target.Kind switch
        {
            StripSpawnTargetKind.Bay => StripLocation.Bay,
            StripSpawnTargetKind.DeparturePrinter or StripSpawnTargetKind.ArrivalPrinter => StripLocation.Printer,
            StripSpawnTargetKind.TakeoffRollBay => StripLocation.Pending,
            _ => StripLocation.Absent,
        };

    // One aircraft's strip as its steps move it: where it is, and what each step's handler would answer there.
    private sealed class Replay(ScenarioAircraft aircraft, StripCheckInputs inputs, StripSpawnTarget target)
    {
        private readonly string? _arrivalStripId = StripCommandText.ArrivalStripId(aircraft, inputs.PrimaryAirportId);

        // The replay tracks the strip its target follows: a departure-classified aircraft (pattern traffic included)
        // its departure strip, whatever its arrival id says.
        private readonly bool _isDeparture = StripSpawnDefault.IsDepartureScenarioAircraft(aircraft, inputs.PrimaryAirportId);

        // The ARRIVAL_ id of the strip the replay tracks; null when it tracks the departure strip.
        private readonly string? _trackedArrivalId = StripSpawnDefault.IsDepartureScenarioAircraft(aircraft, inputs.PrimaryAirportId)
            ? null
            : StripCommandText.ArrivalStripId(aircraft, inputs.PrimaryAirportId);

        public ScenarioAircraft Aircraft { get; } = aircraft;

        public StripSpawnTarget Target { get; } = target;

        public StripLocation Location { get; private set; } = StartOf(target);

        private string Callsign => Aircraft.AircraftId.Trim();

        private bool IsIdForm => _trackedArrivalId is not null;

        private string StripId => _trackedArrivalId ?? $"{StripMutations.DepartureStripIdPrefix}{Callsign}";

        // True for a full-strip step of departure-classified traffic that names its ARRIVAL_ strip, which is not tracked.
        public bool NamesUntrackedArrivalStrip(StripStep step) =>
            _isDeparture
            && (_arrivalStripId is not null)
            && (step.Kind is StripStepKind.Move or StripStepKind.Annotate or StripStepKind.Offset or StripStepKind.Delete);

        // The step's refusal where the strip is now, or null; a move that lands and a delete move the strip.
        public string? Apply(StripStep step) =>
            step.Kind switch
            {
                StripStepKind.Move => Move(step),
                StripStepKind.Annotate or StripStepKind.Offset => MustBeInBay(),
                StripStepKind.Delete => Delete(),
                StripStepKind.HalfCreate => HalfCreate(step),
                _ => null,
            };

        private string? MustBeInBay()
        {
            string? bayId = Location switch
            {
                StripLocation.Bay => Target.Bay?.Bay.Id ?? "bay",
                StripLocation.Printer => "",
                _ => null,
            };
            return StripPreconditions.MustBeInBay(bayId, StripId, Callsign, IsIdForm);
        }

        // The handler's refusal of a step on a strip that does not exist.
        private string? NoStrip() => StripPreconditions.MustBeInBay(null, StripId, Callsign, IsIdForm);

        private string? Delete()
        {
            if (Location == StripLocation.Absent)
            {
                return NoStrip();
            }

            Location = StripLocation.Absent;
            return null;
        }

        private string? Move(StripStep step)
        {
            if (Parse(step) is not StripMoveCommand move)
            {
                return null;
            }

            IReadOnlyList<string> tokens =
                ((move.Tokens.Count > 0) && StripPreconditions.IsFullStripId(move.Tokens[0])) ? [.. move.Tokens.Skip(1)] : move.Tokens;
            // The handler checks the destination before the strip's existence.
            string? error = StripPreconditions.ResolveMoveDestination(inputs.Config, inputs.StudentCallsign, tokens).Error;
            if (error is not null)
            {
                return error;
            }

            if (Location == StripLocation.Absent)
            {
                return NoStrip();
            }

            Location = StripLocation.Bay;
            return null;
        }

        private string? HalfCreate(StripStep step)
        {
            if (Parse(step) is not HalfStripCreateCommand create)
            {
                return null;
            }

            (AccessibleBay? bay, string? error) = StripPreconditions.ResolveBay(
                inputs.Config,
                inputs.StudentCallsign,
                create.FacilityId,
                create.BayName
            );
            if ((error is not null) || (bay is null))
            {
                return error;
            }

            return StripPreconditions.RackOutOfRange(bay.Bay, create.Rack ?? 0)
                ?? StripPreconditions.LineCapError("HSC", StripPreconditions.HalfStripLineCount(Callsign, create.Lines?.Count ?? 0));
        }

        // The step's preset parsed as the preset queue parses it: its one strip command.
        private ParsedCommand? Parse(StripStep step)
        {
            PresetCommand? preset = Aircraft.PresetCommands.FirstOrDefault(p => string.Equals(p.Id, step.PresetId, StringComparison.Ordinal));
            if (preset is null)
            {
                return null;
            }

            var context = new FixResolutionContext(Aircraft.FlightPlan?.Destination, Aircraft.FlightPlan?.Departure);
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(preset.Command, Aircraft.FlightPlan?.Route, ctx: context);
            return parsed.Value?.Blocks.FirstOrDefault()?.Commands.FirstOrDefault();
        }
    }
}

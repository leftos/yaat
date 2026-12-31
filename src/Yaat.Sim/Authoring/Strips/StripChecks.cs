using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// The Scenario Editor's strip checks for one aircraft: its owned strip steps and the external steps that target its strip
/// at a certain time, replayed in time order over where the strip starts (<see cref="StripSpawnDefault"/>), each judged
/// by the handlers' own preconditions (<see cref="StripPreconditions"/>), plus the arrival and approach-student timing
/// notes and the spawn-placement notes. An aircraft with no strip step and no spawn placement gets none; with no ARTCC configuration or student
/// position the checks report themselves not checked.
/// </summary>
public static class StripChecks
{
    /// <summary>The note on an arrival's steps: its strip prints only when the aircraft is close.</summary>
    public static readonly string ArrivalPrintText = string.Create(
        CultureInfo.InvariantCulture,
        $"The strip prints when the aircraft is airborne and less than {StripMutations.ArrivalAutoPrintMinutes:0} minutes from arrival."
    );

    /// <summary>The note on a spawn placement stored for an arrival.</summary>
    public const string ArrivalPlacementText = "The spawn bay is not used: arrival strips print to the arrival printer.";

    /// <summary>The note on an arrival whose student facility does not enable arrival strips.</summary>
    public const string ArrivalStripsOffText = "No arrival strip will print by itself: the student's facility has arrival strips turned off.";

    /// <summary>The note on a spawn placement for an aircraft that gets no strip at spawn.</summary>
    public const string NoSpawnStripText = "The spawn bay is not used: this aircraft gets no strip at spawn.";

    /// <summary>
    /// The finding on a step of airborne pattern traffic that names its <c>ARRIVAL_</c> strip: the engine prints that
    /// strip too, which the checks do not model.
    /// </summary>
    public const string PatternArrivalStripText = "Not checked: pattern traffic also gets an arrival strip, and this step names it.";

    /// <summary>The finding when no ARTCC configuration is loaded.</summary>
    public const string NoConfigText = "Not checked: YAAT has no ARTCC config for this scenario.";

    /// <summary>The finding when the scenario names no student position the configuration resolves.</summary>
    public const string NoStudentText = "Not checked: the scenario has no student position.";

    /// <summary>
    /// The finding on an HSC while the aircraft's half-strip exists: the handler makes a second one, after which every
    /// half-strip verb fails to tell them apart.
    /// </summary>
    public const string SecondHalfStripText =
        "This aircraft already has a half-strip. A second one makes every later half-strip step fail, because YAAT can't tell the two apart.";

    /// <summary>The note on an aircraft whose owned steps are both full-strip and half-strip steps.</summary>
    public const string MixedStripKindsText = "This aircraft has full-strip and half-strip steps. An aircraft has one or the other, not both.";

    private static readonly ILogger Log = SimLog.CreateLogger("StripChecks");

    /// <summary>
    /// The finding on an external step that applies to this aircraft's strip but fires only at or after its derived time:
    /// the checks do not replay it, so they cannot judge it.
    /// </summary>
    /// <param name="condition">The step's condition text (<see cref="StripStep.ConditionText"/>).</param>
    /// <returns>The text.</returns>
    public static string ConditionalStepText(string condition) => $"Not checked: this step waits for a condition ({condition}).";

    /// <summary>The finding on an external step that targets this aircraft but that the editor cannot rebuild as a command.</summary>
    /// <param name="source">The step's preset text (<see cref="StripStep.SourceText"/>).</param>
    /// <returns>The text.</returns>
    public static string CannotPreviewText(string source) => $"Not checked: YAAT can't preview {source}.";

    /// <summary>The note on a spawn placement whose bay the student position cannot target.</summary>
    /// <param name="bayName">The stored bay's name, or null when the configuration has no bay of the stored id.</param>
    /// <param name="position">The student position's callsign.</param>
    /// <returns>The text.</returns>
    public static string SpawnBayUnavailableText(string? bayName, string position)
    {
        return (bayName is null)
            ? $"The stored spawn bay is not in {position}'s facility; the YAAT default applies."
            : $"{position} has no spawn bay {bayName}; the YAAT default applies.";
    }

    /// <summary>
    /// The warning that replaces a step's location- or state-dependent error when an unreplayed conditional step that
    /// targets this strip may fire before it and move, delete or make the strip first.
    /// </summary>
    /// <param name="message">The error the step would raise.</param>
    /// <param name="conditionalSource">The conditional step's preset text (<see cref="StripStep.SourceText"/>).</param>
    /// <param name="earliestSeconds">The conditional step's earliest firing time, in seconds after spawn.</param>
    /// <returns>The text.</returns>
    public static string MayDifferText(string message, string conditionalSource, int earliestSeconds) =>
        $"{message.TrimEnd('.')}, unless {conditionalSource}, which runs at T+{ScenarioTime.Format(earliestSeconds)} or later, "
        + "has changed the strip first.";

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
        $"The strip appears in the {bayName} bay when the aircraft starts its takeoff roll. A step before then fails unless a spawn bay is set.";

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
        (IReadOnlyList<StripStep> owned, IReadOnlyList<StripStep> external) = StripPresets.Read(
            aircraft,
            inputs.PrimaryAirportId,
            StripPreconditions.CommandTargetableBays(inputs.Config, inputs.StudentCallsign)
        );
        List<StripStep> applying = [.. external.Where(s => s.AppliesHere)];
        int stepCount = owned.Count + applying.Count + external.Count(s => s.CannotPreview);
        ScenarioStripBayAssignment? assignment = StripSpawnPlacement.Get(scenario, aircraft.Id);
        if ((stepCount == 0) && (assignment is null))
        {
            return [];
        }

        // The mixed-kinds note reads the steps alone, so it needs neither the configuration nor the student position.
        var issues = new List<ScenarioEditIssue>();
        if (HasMixedKinds([.. owned, .. applying]))
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.FlightStrip, MixedStripKindsText));
        }

        // A spawn placement alone is no strip step: without its inputs it is skipped, not reported.
        if (NotCheckedReason(inputs) is { } reason)
        {
            if (stepCount > 0)
            {
                issues.Add(AircraftIssue(ScenarioEditIssueSeverity.NotChecked, aircraft, ScenarioEditFields.FlightStrip, reason));
            }

            return issues;
        }

        StripSpawnTarget target = StripSpawnDefault.Resolve(inputs, aircraft, assignment);
        AddTargetFindings(aircraft, assignment, inputs, target, issues);
        var replay = new Replay(aircraft, inputs, target, StripPrintSource.FindFilingPreset(aircraft)?.FiringTimeSeconds);
        AddStepFindings(replay, StripViewAtTime.Applied(owned, external), new Conditionals(owned, external), issues);
        AddUnreplayedFindings(aircraft, external, issues);
        Log.StripChecksOfFindingsOverSteps(aircraft.AircraftId, issues.Count, stepCount);

        return issues;
    }

    // An external half-strip step that targets this aircraft beside full-strip steps mixes kinds as an owned one does.
    private static bool HasMixedKinds(IReadOnlyList<StripStep> steps) =>
        steps.Any(s => HalfStripState.IsHalfStripKind(s.Kind)) && steps.Any(s => IsFullStripKind(s.Kind));

    // External steps that target this aircraft but are not replayed: one whose time is only its earliest (the checks
    // never raise an error from a guessed time), and one the editor cannot rebuild as a command.
    private static void AddUnreplayedFindings(ScenarioAircraft aircraft, IEnumerable<StripStep> external, List<ScenarioEditIssue> issues)
    {
        foreach (StripStep step in external)
        {
            string? message =
                step.CannotPreview ? CannotPreviewText(step.SourceText ?? "")
                : (step.AppliesHere && step.AtOrAfter) ? ConditionalStepText(step.ConditionText ?? "")
                : null;
            if (message is not null)
            {
                issues.Add(StepIssue(ScenarioEditIssueSeverity.NotChecked, aircraft, step, message));
            }
        }
    }

    private static string? NotCheckedReason(StripCheckInputs inputs) =>
        (inputs.Config is null) ? NoConfigText
        : string.IsNullOrEmpty(inputs.StudentCallsign) ? NoStudentText
        : null;

    // A spawn placement on an aircraft that gets no strip at spawn, or whose bay the student position cannot target: one
    // note per aircraft. The arrival branch follows StripSpawnDefault.Resolve's order, so pattern traffic filed from and
    // to the primary airport is judged as a departure; then the no-strip note, then the unavailable bay.
    private static void AddTargetFindings(
        ScenarioAircraft aircraft,
        ScenarioStripBayAssignment? assignment,
        StripCheckInputs inputs,
        StripSpawnTarget target,
        List<ScenarioEditIssue> issues
    )
    {
        if (target.Kind == StripSpawnTargetKind.ArrivalStripsOff)
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.FlightStrip, ArrivalStripsOffText));
        }

        if (assignment is null)
        {
            return;
        }

        bool isArrival =
            (!StripSpawnDefault.IsDepartureScenarioAircraft(aircraft, inputs.PrimaryAirportId))
            && (StripCommandText.IsArrival(aircraft, inputs.PrimaryAirportId));
        if (isArrival)
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.StripSpawnBay, ArrivalPlacementText));
            return;
        }

        if (IgnoredSpawnBayText(aircraft, assignment, inputs, target) is { } text)
        {
            issues.Add(AircraftIssue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.StripSpawnBay, text));
        }
    }

    // Why a stored spawn placement does nothing, or null when it does: an aircraft the loader drops gets no note, one that
    // gets no strip at spawn gets NoSpawnStripText, and one whose bay the student position cannot target gets the
    // unavailable-bay note.
    private static string? IgnoredSpawnBayText(
        ScenarioAircraft aircraft,
        ScenarioStripBayAssignment assignment,
        StripCheckInputs inputs,
        StripSpawnTarget target
    )
    {
        if (!ScenarioLoader.WillLoad(aircraft))
        {
            return null;
        }

        return (target.Kind == StripSpawnTargetKind.None) ? NoSpawnStripText
            : (StripSpawnDefault.ResolveConfigured(inputs, assignment) is null)
                ? SpawnBayUnavailableText(BayNameOf(inputs.Config?.Facility, assignment.BayId), inputs.StudentCallsign)
            : null;
    }

    private static string? BayNameOf(FacilityConfig? facility, string bayId)
    {
        if (facility is null)
        {
            return null;
        }

        StripBayConfig? bay = facility.FlightStripsConfiguration?.StripBays.FirstOrDefault(b => b.Id == bayId);
        return bay?.Name ?? facility.ChildFacilities.Select(c => BayNameOf(c, bayId)).FirstOrDefault(n => n is not null);
    }

    /// <summary>True for the four full-strip step kinds.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Whether it is a full-strip kind.</returns>
    public static bool IsFullStripKind(StripStepKind kind) =>
        kind is StripStepKind.Move or StripStepKind.Annotate or StripStepKind.Offset or StripStepKind.Delete;

    // Replays the owned steps and the time-certain applying external steps in firing order (StripViewAtTime.Applied: ties
    // as the engine fires them), moving the strip's place as a move or a delete
    // would, and judging each step where the strip is when it fires. Half-strips skip the printer, so the takeoff-roll
    // and arrival-printer notes are the full strip's alone.
    private static void AddStepFindings(Replay replay, IEnumerable<StripStep> steps, Conditionals conditionals, List<ScenarioEditIssue> issues)
    {
        foreach (StripStep step in steps)
        {
            replay.Advance(StripViewAtTime.FiringTime(step));
            if (HalfStripState.IsHalfStripKind(step.Kind))
            {
                AddIssue(replay, step, replay.Apply(step), conditionals, issues);
                continue;
            }

            if (replay.Location == StripLocation.Pending)
            {
                issues.Add(TakeoffRollIssue(replay, step, conditionals));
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

            AddIssue(replay, step, replay.Apply(step), conditionals, issues);
        }
    }

    private static void AddIssue(Replay replay, StripStep step, Refusal? refusal, Conditionals conditionals, List<ScenarioEditIssue> issues)
    {
        if (refusal is not { } found)
        {
            return;
        }

        (ScenarioEditIssueSeverity severity, string message) = found.DependsOnStrip
            ? conditionals.Judge(step, found.Message)
            : (ScenarioEditIssueSeverity.Error, found.Message);
        issues.Add(StepIssue(severity, replay.Aircraft, step, message));
    }

    private static ScenarioEditIssue TakeoffRollIssue(Replay replay, StripStep step, Conditionals conditionals)
    {
        string text = TakeoffRollText(replay.Target.Bay?.Bay.Name ?? "");
        (ScenarioEditIssueSeverity severity, string message) =
            (StripViewAtTime.FiringTime(step) <= 0) ? conditionals.Judge(step, text) : (ScenarioEditIssueSeverity.Warning, text);
        return StepIssue(severity, replay.Aircraft, step, message);
    }

    // The kinds of step that move, delete or make a strip or half-strip; the others change nothing the checks judge.
    private static bool ChangesStrip(StripStepKind kind) =>
        kind is StripStepKind.Move or StripStepKind.Delete or StripStepKind.HalfCreate or StripStepKind.HalfMove or StripStepKind.HalfDelete;

    // The half-strip findings that depend on which half-strips exist: the lookup's none or several, and a second HSC.
    private static bool IsHalfStripStateError(string message) =>
        string.Equals(message, SecondHalfStripText, StringComparison.Ordinal)
        || message.StartsWith("No half-strip matching ", StringComparison.Ordinal)
        || message.Contains(HalfStripState.SeveralMatchText, StringComparison.Ordinal);

    // A step's refusal, and whether it depends on where the strip is or which half-strips exist.
    private readonly record struct Refusal(string Message, bool DependsOnStrip);

    // The external steps that target this strip but wait for a condition, so the replay does not run them, and that may
    // move, delete or make the strip; and the owned steps they may fire before.
    private sealed class Conditionals(IReadOnlyList<StripStep> owned, IEnumerable<StripStep> external)
    {
        private readonly HashSet<StripStep> _owned = new(owned, ReferenceEqualityComparer.Instance);

        private readonly List<StripStep> _steps = [.. external.Where(s => s.AppliesHere && s.AtOrAfter && ChangesStrip(s.Kind))];

        // An owned step's location- or state-dependent error: a warning naming the first conditional step of the same
        // strip kind (full or half) whose earliest time is at or before the step's, which may have changed the strip
        // first; else the error.
        public (ScenarioEditIssueSeverity Severity, string Message) Judge(StripStep step, string message)
        {
            int time = StripViewAtTime.FiringTime(step);
            bool isHalf = HalfStripState.IsHalfStripKind(step.Kind);
            StripStep? first = _owned.Contains(step)
                ? _steps.Find(c => (HalfStripState.IsHalfStripKind(c.Kind) == isHalf) && (StripViewAtTime.FiringTime(c) <= time))
                : null;
            if (first is null)
            {
                return (ScenarioEditIssueSeverity.Error, message);
            }

            string source =
                first.SourceText ?? throw new InvalidOperationException($"External strip step {first.PresetId} ({first.Kind}) has no source text");
            return (ScenarioEditIssueSeverity.Warning, MayDifferText(message, source, StripViewAtTime.FiringTime(first)));
        }
    }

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

    // One aircraft's strip as its steps move it: where it is, and what each step's handler would answer there. A planless
    // aircraft's filing preset (DA, FP or VP) prints its strip to the departure printer at its firing time
    // (filingPrintSeconds), as the fold has it.
    private sealed class Replay(ScenarioAircraft aircraft, StripCheckInputs inputs, StripSpawnTarget target, int? filingPrintSeconds)
    {
        private int? _filingPrintSeconds = filingPrintSeconds;

        private readonly string? _arrivalStripId = StripCommandText.ArrivalStripId(aircraft, inputs.PrimaryAirportId);

        // The aircraft's half-strip, judged as the fold judges it.
        private readonly HalfStripState _half = new(inputs, aircraft.AircraftId.Trim());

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
        public bool NamesUntrackedArrivalStrip(StripStep step) => _isDeparture && (_arrivalStripId is not null) && IsFullStripKind(step.Kind);

        // The filing preset's print once a step fires at or after its time: a strip that does not exist yet appears in the printer.
        public void Advance(int timeSeconds)
        {
            if ((_filingPrintSeconds is not { } at) || (timeSeconds < at))
            {
                return;
            }

            _filingPrintSeconds = null;
            if (Location == StripLocation.Absent)
            {
                Location = StripLocation.Printer;
            }
        }

        // The step's refusal where the strip is now, or null; a move that lands and a delete move the strip.
        public Refusal? Apply(StripStep step) =>
            step.Kind switch
            {
                StripStepKind.Move => Move(step),
                StripStepKind.Annotate or StripStepKind.Offset => OnStrip(MustBeInBay()),
                StripStepKind.Delete => OnStrip(Delete()),
                _ when HalfStripState.IsHalfStripKind(step.Kind) => OfHalfStrip(_half.Apply(step)),
                _ => null,
            };

        private static Refusal? OnStrip(string? message) => (message is null) ? null : new Refusal(message, true);

        private static Refusal? OfHalfStrip(string? message) => (message is null) ? null : new Refusal(message, IsHalfStripStateError(message));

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

        private Refusal? Move(StripStep step)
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
                return new Refusal(error, false);
            }

            if (Location == StripLocation.Absent)
            {
                return OnStrip(NoStrip());
            }

            Location = StripLocation.Bay;
            return null;
        }

        // The step's preset parsed as the preset queue parses it: its one strip command. An external step's preset may hold
        // other commands first, so its command is the one its fields write.
        private ParsedCommand? Parse(StripStep step)
        {
            if (step.DerivedTimeSeconds is not null)
            {
                return Formatted(step);
            }

            PresetCommand? preset = Aircraft.PresetCommands.FirstOrDefault(p => string.Equals(p.Id, step.PresetId, StringComparison.Ordinal));
            if (preset is null)
            {
                return null;
            }

            var context = new FixResolutionContext(Aircraft.FlightPlan?.Destination, Aircraft.FlightPlan?.Departure);
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(preset.Command, Aircraft.FlightPlan?.Route, ctx: context);
            return parsed.Value?.Blocks.FirstOrDefault()?.Commands.FirstOrDefault();
        }

        private static ParsedCommand? Formatted(StripStep step)
        {
            if (!StripCommandText.TryFormat(step, null, out string? text, out _))
            {
                return null;
            }

            return CommandParser.ParseCompound(text, null, ctx: FixResolutionContext.None).Value?.Blocks.FirstOrDefault()?.Commands.FirstOrDefault();
        }
    }
}

internal static partial class StripChecksLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Strip checks of {Callsign}: {Count} findings over {Steps} steps")]
    internal static partial void StripChecksOfFindingsOverSteps(this ILogger logger, string callsign, int count, int steps);
}

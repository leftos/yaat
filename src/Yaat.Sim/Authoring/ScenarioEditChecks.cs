using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Gates;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Authoring;

/// <summary>How much a live-validation finding matters. None blocks an export.</summary>
public enum ScenarioEditIssueSeverity
{
    /// <summary>The scenario will not run as written: a preset that does not parse, a field its start needs, a TAXI that does not route.</summary>
    Error,

    /// <summary>The scenario runs, but not as the author may expect: a changed procedure version, a position no config lists.</summary>
    Warning,

    /// <summary>The scenario runs as written; a note on how YAAT treats it: a type its airline does not fly, a hold-for-release start.</summary>
    Info,

    /// <summary>A check that could not run on this field, for want of its input (a map, a @GATE destination).</summary>
    NotChecked,
}

/// <summary>One live-validation finding, keyed to the field it is shown beside.</summary>
/// <param name="Severity">How much it matters.</param>
/// <param name="AircraftId">The scenario aircraft's document id (its ULID); null for a scenario-level finding.</param>
/// <param name="Callsign">The aircraft's callsign; null for a scenario-level finding.</param>
/// <param name="Field">The field it belongs to, one of <see cref="ScenarioEditFields"/>.</param>
/// <param name="PresetId">The preset command's id for a preset finding; null otherwise.</param>
/// <param name="Message">The text shown beside the field.</param>
public sealed record ScenarioEditIssue(
    ScenarioEditIssueSeverity Severity,
    string? AircraftId,
    string? Callsign,
    string Field,
    string? PresetId,
    string Message
);

/// <summary>What the live checks read besides the scenario; a null position set or layout source skips its check.</summary>
/// <param name="IsNavDataLoaded">Whether navdata is loaded; when it is not, no check runs and the one finding says so.</param>
/// <param name="PositionIds">
/// The position ids of the ARTCC's own config and its neighbours' configs; null when a config could not be read, which skips
/// the position checks.
/// </param>
/// <param name="Layouts">
/// The airport ground layouts TAXI presets are routed on; null reports the TAXI of each aircraft that starts on the ground as not checked.
/// </param>
/// <param name="ArtccConfig">
/// The scenario ARTCC's configuration the strip checks read (bays, the student position); null reports the strip steps of
/// each aircraft that has any as not checked.
/// </param>
/// <param name="GroundMaps">
/// The vNAS ground-map checks of the scenario's map-required airports, keyed by FAA id (case-insensitive); null means the
/// maps were not fetched, and both ground-map checks (an airport with no map, a parking spot not on its map) are skipped.
/// </param>
/// <param name="SidecarOnly">
/// The editing session's sidecar-only settings, whose active runways stand in for an ARWY trigger; null when the checks run
/// without a session's sidecar (the merge window's).
/// </param>
public sealed record ScenarioEditInputs(
    Func<bool> IsNavDataLoaded,
    IReadOnlySet<string>? PositionIds,
    IAirportGroundData? Layouts,
    ArtccConfigRoot? ArtccConfig,
    IReadOnlyDictionary<string, GroundMapCheckResult>? GroundMaps,
    ScenarioSidecarOnly? SidecarOnly
);

/// <summary>The field keys of <see cref="ScenarioEditIssue.Field"/>; a starting condition's member is keyed by its JSON name.</summary>
public static partial class ScenarioEditFields
{
    /// <summary>The list an <see cref="AtcPosition"/> key names, as <see cref="ListItemOf"/> returns it.</summary>
    public const string AtcList = "atc";

    /// <summary>The list a <see cref="VfrArrivalGenerator"/> key names, as <see cref="ListItemOf"/> returns it.</summary>
    public const string VfrArrivalGeneratorList = "vfrArrivalGenerators";

    /// <summary>The list an <see cref="OverflightGenerator"/> key names, as <see cref="ListItemOf"/> returns it.</summary>
    public const string OverflightGeneratorList = "overflightGenerators";

    /// <summary>A finding about the whole scenario, shown in the window's status bar.</summary>
    public const string Scenario = "scenario";

    /// <summary>The aircraft's callsign.</summary>
    public const string Callsign = "callsign";

    /// <summary>The aircraft's type.</summary>
    public const string AircraftType = "aircraftType";

    /// <summary>The aircraft's airport id.</summary>
    public const string AirportId = "airportId";

    /// <summary>The starting-condition kind.</summary>
    public const string StartKind = "type";

    /// <summary>The starting conditions' parking spot.</summary>
    public const string Parking = "parking";

    /// <summary>The starting conditions' runway.</summary>
    public const string Runway = "runway";

    /// <summary>The starting conditions' fix or fix-radial-distance.</summary>
    public const string Fix = "fix";

    /// <summary>The starting conditions' coordinates.</summary>
    public const string Coordinates = "coordinates";

    /// <summary>The starting conditions' navigation path.</summary>
    public const string NavigationPath = "navigationPath";

    /// <summary>A preset command's text; the finding carries the preset's id.</summary>
    public const string PresetCommand = "presetCommand";

    /// <summary>The auto-track position.</summary>
    public const string AutoTrackPosition = "autoTrack.positionId";

    /// <summary>The aircraft's flight strip as a whole: its arrival-strip notes, or why its strip steps were not checked.</summary>
    public const string FlightStrip = "flightStrip";

    /// <summary>The aircraft's spawn bay (its row in the scenario's flight strip configurations).</summary>
    public const string StripSpawnBay = "flightStripSpawnBay";

    /// <summary>The scenario's student position.</summary>
    public const string StudentPosition = "studentPositionId";

    /// <summary>The student's lowest position, a sidecar-only setting.</summary>
    public const string StudentLowestPosition = "studentLowestPosition";

    /// <summary>The position of the ATC row at <paramref name="index"/> of the scenario's ATC list.</summary>
    /// <param name="index">The row's index into the scenario's ATC list.</param>
    /// <returns>The field key.</returns>
    public static string AtcPosition(int index) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"atc[{index}].positionId");

    /// <summary>The scenario's minimum rating.</summary>
    public const string MinimumRating = "minimumRating";

    /// <summary>The scenario's primary airport.</summary>
    public const string PrimaryAirport = "primaryAirport";

    /// <summary>The scenario's name.</summary>
    public const string Name = "name";

    /// <summary>The scenario's initialization triggers as a whole.</summary>
    public const string Triggers = "initializationTriggers";

    /// <summary>The scenario's aircraft list as a whole: the finding of a scenario with no aircraft.</summary>
    public const string Aircraft = "aircraft";

    /// <summary>The VFR arrival generator at <paramref name="index"/> of the scenario's VFR arrival generators.</summary>
    /// <param name="index">The generator's index into the scenario's VFR arrival generators.</param>
    /// <returns>The field key.</returns>
    public static string VfrArrivalGenerator(int index) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"vfrArrivalGenerators[{index}]");

    /// <summary>The overflight generator at <paramref name="index"/> of the scenario's overflight generators.</summary>
    /// <param name="index">The generator's index into the scenario's overflight generators.</param>
    /// <returns>The field key.</returns>
    public static string OverflightGenerator(int index) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"overflightGenerators[{index}]");

    /// <summary>
    /// Reads the list and the index out of a key made by <see cref="AtcPosition"/>, <see cref="VfrArrivalGenerator"/> or
    /// <see cref="OverflightGenerator"/>.
    /// </summary>
    /// <param name="field">The field key of a finding.</param>
    /// <returns>
    /// The list (<see cref="AtcList"/>, <see cref="VfrArrivalGeneratorList"/> or <see cref="OverflightGeneratorList"/>) and the
    /// item's index into it; null for a key that names no list item.
    /// </returns>
    public static (string List, int Index)? ListItemOf(string field)
    {
        ArgumentNullException.ThrowIfNull(field);
        Match match = ListItemRegex().Match(field);
        return match.Success ? (match.Groups[1].Value, int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    [GeneratedRegex(@"^(atc|vfrArrivalGenerators|overflightGenerators)\[(\d+)\]")]
    private static partial Regex ListItemRegex();
}

/// <summary>
/// The Scenario Editor's live checks: <see cref="ScenarioValidator"/>'s findings mapped to the aircraft, field and preset they
/// belong to, then the editor's own checks: duplicate callsigns, auto-track without a position, positions no config lists, the
/// fields a starting-condition kind needs, whether an aircraft that starts on the ground can taxi its first TAXI preset, and
/// two aircraft naming one stand when at least one names it as its first TAXI preset's destination; then the checks of
/// upstream YAAT Check that need no network: unknown types, fleet realism, hold-for-release starts, the ARWY trigger, the
/// minimum rating, the name's facility prefix, generator ranges and an empty scenario.
/// </summary>
public static partial class ScenarioEditChecks
{
    /// <summary>The scenario-level finding when navdata is not loaded: nothing else is checked.</summary>
    public const string NavdataNotLoadedText = "Navdata not loaded: the scenario was not checked.";

    /// <summary>
    /// The finding of a scenario with aircraft that sets no active runways at its start: no ARWY initialization trigger, and
    /// no active runways in the sidecar.
    /// </summary>
    public const string NoArwyTriggerText =
        "No ARWY initialization trigger or active runways; YAAT will ask the mentor to choose active runways when this scenario loads. "
        + "Set them in Active runways.";

    private static readonly ILogger Log = SimLog.CreateLogger("ScenarioEditChecks");

    private static readonly GroundCommandHandler.TaxiDispatch PresetTaxiDispatch = new(
        AutoCrossRunwayMode.Off,
        ActiveRunways.Empty,
        IsScenarioScripted: true,
        ResultReachesController: false,
        () => [],
        GroundCommandHandler.DepartureRunwayClearance.Taxi
    )
    {
        ClearsHeldCrossing = false,
    };

    /// <summary>Runs every check on <paramref name="scenario"/>, in document order. Never throws on a scenario it can read.</summary>
    /// <param name="scenario">The scenario as the editor holds it; left unchanged.</param>
    /// <param name="inputs">The navdata, position ids and layouts the checks read.</param>
    /// <returns>The findings; only <see cref="NavdataNotLoadedText"/> when navdata is not loaded.</returns>
    public static IReadOnlyList<ScenarioEditIssue> Run(Scenario scenario, ScenarioEditInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(inputs);
        if (!inputs.IsNavDataLoaded())
        {
            return [new ScenarioEditIssue(ScenarioEditIssueSeverity.Warning, null, null, ScenarioEditFields.Scenario, null, NavdataNotLoadedText)];
        }

        var issues = new List<ScenarioEditIssue>();
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            AddValidatorFindings(scenario, aircraft, issues);
        }

        AddDuplicateCallsigns(scenario, issues);
        var stripInputs = StripCheckInputs.From(scenario, inputs.ArtccConfig);
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            AddAutoTrack(aircraft, inputs.PositionIds, issues);
            AddKindFields(aircraft, scenario.PrimaryAirportId, issues);
            AddStripChecks(scenario, aircraft, stripInputs, issues);
        }

        AddScenarioPositions(scenario, inputs.PositionIds, issues);
        AddTaxiPresets(scenario, inputs.Layouts, issues);
        AddSharedStands(scenario, issues);
        AddUnknownTypes(scenario, issues);
        AddFleetRealism(scenario, issues);
        AddHoldForRelease(scenario, inputs.Layouts, issues);
        AddArwyTrigger(scenario, inputs.SidecarOnly, issues);
        AddLowestPosition(stripInputs, inputs.SidecarOnly, issues);
        AddMinimumRating(scenario, issues);
        AddFacilityPrefix(scenario, issues);
        AddVfrArrivalGenerators(scenario, issues);
        AddOverflightGenerators(scenario, issues);
        AddEmptyScenario(scenario, issues);
        AddGroundMaps(scenario, inputs, issues);
        Log.LiveChecksOfFindings(scenario.Id, issues.Count);

        return issues;
    }

    /// <summary>
    /// The scenario validator's findings on one aircraft, as <see cref="Run"/> reports them: preset parse failures, procedure issues, transition
    /// fix substitutions and filed-type mismatches. Reads <see cref="NavigationDatabase.Instance"/>, so navdata must be loaded.
    /// </summary>
    /// <param name="scenario">The aircraft's scenario, read for its id and name; left unchanged.</param>
    /// <param name="aircraft">The aircraft validated alone; left unchanged.</param>
    /// <returns>The findings, in the order <see cref="Run"/> lists them.</returns>
    public static IReadOnlyList<ScenarioEditIssue> ValidatorFindings(Scenario scenario, ScenarioAircraft aircraft)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(aircraft);
        var issues = new List<ScenarioEditIssue>();
        AddValidatorFindings(scenario, aircraft, issues);
        return issues;
    }

    // ScenarioValidator over a scenario of this one aircraft, so each finding belongs to it whatever callsign another shares;
    // a parse failure names its preset by its command text, the first of the aircraft's presets with that text not yet named.
    private static void AddValidatorFindings(Scenario scenario, ScenarioAircraft aircraft, List<ScenarioEditIssue> issues)
    {
        var single = new Scenario
        {
            Id = scenario.Id,
            Name = scenario.Name,
            Aircraft = [aircraft],
        };
        ScenarioValidationResult result = ScenarioValidator.Validate(single);
        int next = 0;
        foreach (PresetParseFailure failure in result.Failures)
        {
            int at = aircraft.PresetCommands.FindIndex(next, p => string.Equals(p.Command, failure.Command, StringComparison.Ordinal));
            next = (at >= 0) ? at + 1 : next;
            string? presetId = (at >= 0) ? aircraft.PresetCommands[at].Id : null;
            string message = $"The command does not parse: {failure.Reason ?? "no reason given"}";
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, ScenarioEditFields.PresetCommand, presetId, message));
        }

        issues.AddRange(result.ProcedureIssues.Select(p => ProcedureIssueOf(aircraft, p)));
        issues.AddRange(result.TransitionFixSubstitutions.Select(s => TransitionIssueOf(aircraft, s)));
        issues.AddRange(
            result.AircraftTypeMismatches.Select(m =>
                Issue(
                    ScenarioEditIssueSeverity.Warning,
                    aircraft,
                    ScenarioEditFields.AircraftType,
                    null,
                    $"The aircraft type {m.ActualType} differs from the filed type {m.FiledType}"
                )
            )
        );
    }

    private static ScenarioEditIssue ProcedureIssueOf(ScenarioAircraft aircraft, ProcedureIssue issue) =>
        (issue.Kind == ProcedureIssueKind.NotFound)
            ? Issue(
                ScenarioEditIssueSeverity.Error,
                aircraft,
                ScenarioEditFields.NavigationPath,
                null,
                $"The procedure {issue.ProcedureId} is not in the navdata"
            )
            : Issue(
                ScenarioEditIssueSeverity.Warning,
                aircraft,
                ScenarioEditFields.NavigationPath,
                null,
                $"The procedure {issue.ProcedureId} is now {issue.ResolvedId}"
            );

    private static ScenarioEditIssue TransitionIssueOf(ScenarioAircraft aircraft, TransitionFixSubstitution sub)
    {
        string replaced = (sub.NewFix is { } newFix) ? $"{newFix} replaces it" : "no transition fix replaces it";
        string message = $"{sub.OldFix} is not on {sub.ProcedureId}; {replaced}";
        return Issue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.NavigationPath, null, message);
    }

    // Every aircraft of a callsign that more than one aircraft has, compared case-insensitively; a blank callsign is not one.
    private static void AddDuplicateCallsigns(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        IEnumerable<IGrouping<string, ScenarioAircraft>> groups = scenario
            .Aircraft.Where(a => !string.IsNullOrWhiteSpace(a.AircraftId))
            .GroupBy(a => a.AircraftId.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Skip(1).Any());
        var duplicated = new HashSet<ScenarioAircraft>(groups.SelectMany(g => g), ReferenceEqualityComparer.Instance);
        foreach (ScenarioAircraft aircraft in scenario.Aircraft.Where(duplicated.Contains))
        {
            int count = scenario.Aircraft.Count(a =>
                string.Equals(a.AircraftId?.Trim(), aircraft.AircraftId.Trim(), StringComparison.OrdinalIgnoreCase)
            );
            string message = $"{count} aircraft have the callsign {aircraft.AircraftId.Trim()}";
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, ScenarioEditFields.Callsign, null, message));
        }
    }

    private static void AddAutoTrack(ScenarioAircraft aircraft, IReadOnlySet<string>? positionIds, List<ScenarioEditIssue> issues)
    {
        if (aircraft.AutoTrackConditions is not { } autoTrack)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(autoTrack.PositionId))
        {
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, ScenarioEditFields.AutoTrackPosition, null, "Auto-track needs a position"));
        }
        else if (IsMissingPosition(autoTrack.PositionId, positionIds))
        {
            issues.Add(
                Issue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.AutoTrackPosition, null, NotInConfig(autoTrack.PositionId))
            );
        }
    }

    // The members ScenarioLoader needs to place an aircraft of its kind, and the airport it looks the start up at.
    private static void AddKindFields(ScenarioAircraft aircraft, string? primaryAirportId, List<ScenarioEditIssue> issues)
    {
        StartingConditions conditions = aircraft.StartingConditions;
        string kind = conditions.Type ?? "";
        if (!StartingConditionKinds.Kinds.Contains(kind, StringComparer.Ordinal))
        {
            string unknown = $"Unknown starting-condition kind '{kind}'";
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, ScenarioEditFields.StartKind, null, unknown));
            return;
        }

        foreach (string member in StartingConditionKinds.RequiredOf(kind).Where(m => IsMissing(conditions, m)))
        {
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, member, null, $"A {kind} start needs {MemberLabel(member)}"));
        }

        if (StartAirportId(aircraft, kind, primaryAirportId) is { Length: 0 })
        {
            issues.Add(Issue(ScenarioEditIssueSeverity.Error, aircraft, ScenarioEditFields.AirportId, null, $"A {kind} start needs an airport"));
        }
    }

    private static bool IsMissing(StartingConditions conditions, string member) =>
        member switch
        {
            ScenarioEditFields.Parking => string.IsNullOrEmpty(conditions.Parking),
            ScenarioEditFields.Runway => string.IsNullOrEmpty(conditions.Runway),
            ScenarioEditFields.Fix => string.IsNullOrWhiteSpace(conditions.Fix),
            ScenarioEditFields.Coordinates => conditions.Coordinates is null,
            _ => false,
        };

    private static string MemberLabel(string member) =>
        member switch
        {
            ScenarioEditFields.Parking => "a parking spot",
            ScenarioEditFields.Runway => "a runway",
            ScenarioEditFields.Fix => "a fix",
            ScenarioEditFields.Coordinates => "coordinates",
            _ => member,
        };

    // The airport ScenarioLoader places a start of the kind at, empty when it has none; null for a kind that needs none.
    private static string? StartAirportId(ScenarioAircraft aircraft, string kind, string? primaryAirportId) =>
        kind switch
        {
            StartingConditionKinds.Parking => aircraft.AirportId ?? primaryAirportId ?? aircraft.FlightPlan?.Departure ?? "",
            StartingConditionKinds.OnRunway or StartingConditionKinds.OnFinal => aircraft.AirportId ?? aircraft.FlightPlan?.Departure ?? "",
            _ => null,
        };

    // The aircraft's strip steps and spawn placement (StripChecks); a check that throws is logged and reported as not checked.
    private static void AddStripChecks(Scenario scenario, ScenarioAircraft aircraft, StripCheckInputs inputs, List<ScenarioEditIssue> issues)
    {
        try
        {
            issues.AddRange(StripChecks.Check(scenario, aircraft, inputs));
        }
        catch (Exception ex)
        {
            Log.LiveChecksOfCheckingSStrip(ex, scenario.Id, aircraft.AircraftId);
            issues.Add(
                new ScenarioEditIssue(
                    ScenarioEditIssueSeverity.NotChecked,
                    aircraft.Id,
                    aircraft.AircraftId,
                    ScenarioEditFields.FlightStrip,
                    null,
                    $"Not checked: the check failed ({ex.Message})"
                )
            );
        }
    }

    private static void AddScenarioPositions(Scenario scenario, IReadOnlySet<string>? positionIds, List<ScenarioEditIssue> issues)
    {
        if (positionIds is null)
        {
            return;
        }

        if ((!string.IsNullOrWhiteSpace(scenario.StudentPositionId)) && (IsMissingPosition(scenario.StudentPositionId, positionIds)))
        {
            issues.Add(ScenarioIssue(ScenarioEditFields.StudentPosition, NotInConfig(scenario.StudentPositionId)));
        }

        List<ScenarioAtc> atc = scenario.Atc ?? [];
        for (int i = 0; i < atc.Count; i++)
        {
            if ((!string.IsNullOrWhiteSpace(atc[i].PositionId)) && (IsMissingPosition(atc[i].PositionId, positionIds)))
            {
                issues.Add(ScenarioIssue(ScenarioEditFields.AtcPosition(i), NotInConfig(atc[i].PositionId)));
            }
        }
    }

    private static bool IsMissingPosition(string positionId, IReadOnlySet<string>? positionIds) =>
        (positionIds is not null) && (!positionIds.Contains(positionId.Trim()));

    private static string NotInConfig(string positionId) => $"{positionId.Trim()} is not in the ARTCC's config or its neighbours'";

    // Each aircraft's first TAXI preset, routed from where ScenarioLoader places that aircraft alone. A placement or a routing
    // that throws is logged and reported as not checked, so one bad TAXI never hides the other findings.
    private static void AddTaxiPresets(Scenario scenario, IAirportGroundData? layouts, List<ScenarioEditIssue> issues)
    {
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            if ((FirstTaxi(aircraft) is { } first) && (CheckTaxi(scenario, first, layouts) is { } issue))
            {
                issues.Add(issue);
            }
        }
    }

    private static ScenarioEditIssue? CheckTaxi(
        Scenario scenario,
        (ScenarioAircraft Aircraft, PresetCommand Preset, TaxiCommand Taxi) first,
        IAirportGroundData? layouts
    )
    {
        try
        {
            return JudgeTaxi(first.Aircraft, first.Preset, first.Taxi, Place(scenario, first.Aircraft, layouts));
        }
        catch (Exception ex)
        {
            Log.LiveChecksOfCheckingSTAXI(ex, scenario.Id, first.Aircraft.AircraftId);
            return StartsOnTheGround(first.Aircraft)
                ? NotChecked(first.Aircraft, first.Preset, $"Not checked: the check failed ({ex.Message})")
                : null;
        }
    }

    // The aircraft's first preset that parses to a command list holding a TAXI; null when it has none.
    private static (ScenarioAircraft, PresetCommand, TaxiCommand)? FirstTaxi(ScenarioAircraft aircraft)
    {
        var context = new FixResolutionContext(aircraft.FlightPlan?.Destination, aircraft.FlightPlan?.Departure);
        foreach (PresetCommand preset in aircraft.PresetCommands.Where(p => !string.IsNullOrWhiteSpace(p.Command)))
        {
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(preset.Command, aircraft.FlightPlan?.Route, ctx: context);
            if (parsed.Value?.Blocks.SelectMany(b => b.Commands).OfType<TaxiCommand>().FirstOrDefault() is { } taxi)
            {
                return (aircraft, preset, taxi);
            }
        }

        return null;
    }

    // The aircraft as ScenarioLoader places it in a scenario of only itself, so its start is its own; null when the loader drops it.
    private static LoadedAircraft? Place(Scenario scenario, ScenarioAircraft aircraft, IAirportGroundData? layouts)
    {
        var single = new Scenario
        {
            Id = scenario.Id,
            Name = scenario.Name,
            PrimaryAirportId = scenario.PrimaryAirportId,
            PrimaryApproach = scenario.PrimaryApproach,
            Aircraft = [aircraft],
        };
        ScenarioLoadResult result = ScenarioLoader.Load(ScenarioDocument.FromScenario(single).Write(), layouts, new Random(0), DateTime.UtcNow);
        return result.ImmediateAircraft.Concat(result.DelayedAircraft).Concat(result.DeferredAircraft).FirstOrDefault();
    }

    // Null when the TAXI routes, the aircraft starts airborne or the loader did not place it (its kind check says why).
    private static ScenarioEditIssue? JudgeTaxi(ScenarioAircraft aircraft, PresetCommand preset, TaxiCommand taxi, LoadedAircraft? loaded)
    {
        if (loaded is null)
        {
            return null;
        }

        if (loaded.DeferralReason is { } reason)
        {
            return StartsOnTheGround(aircraft) ? NotChecked(aircraft, preset, $"Not checked: the aircraft is not placed ({reason})") : null;
        }

        AircraftState state = loaded.State;
        if (!state.IsOnGround)
        {
            return null;
        }

        if (state.Ground.Layout is not { } layout)
        {
            return NotChecked(aircraft, preset, "Not checked: no airport map");
        }

        if (IsUnresolvedDestination(taxi))
        {
            return NotChecked(aircraft, preset, "Not checked: a @GATE or stand-prefix destination is not routed yet");
        }

        GroundCommandHandler.TaxiRouteResolution resolution = GroundCommandHandler.ResolveTaxiRouteWithFailure(
            state,
            taxi,
            layout,
            PresetTaxiDispatch
        );
        return (resolution.Route is not null)
            ? null
            : Issue(
                ScenarioEditIssueSeverity.Error,
                aircraft,
                ScenarioEditFields.PresetCommand,
                preset.Id,
                $"The TAXI does not route from the aircraft's start: {resolution.Failure?.HumanMessage ?? "no route"}"
            );
    }

    // Each aircraft whose parked start or first TAXI preset's destination names a stand another aircraft at the same airport
    // names too, one warning per field and other aircraft; two parked starts alone do not warn, since gate ranking's occupancy
    // covers them. The stand is named as the first claim on it wrote it. No timing is read.
    private static void AddSharedStands(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        List<StandClaim> claims = [.. scenario.Aircraft.SelectMany(a => StandClaims(a, scenario.PrimaryAirportId))];
        var written = new Dictionary<(string Airport, string Stand), string>();
        foreach (StandClaim claim in claims)
        {
            written.TryAdd((claim.Airport, claim.Stand), claim.Written);
        }

        var warned = new HashSet<(ScenarioAircraft Aircraft, string Field, ScenarioAircraft Other)>();
        foreach (StandClaim claim in claims)
        {
            foreach (StandClaim other in claims)
            {
                if (!SharesStand(claim, other) || !warned.Add((claim.Aircraft, claim.Field, other.Aircraft)))
                {
                    continue;
                }

                string stand = written[(claim.Airport, claim.Stand)];
                string message =
                    $"{claim.Aircraft.AircraftId.Trim()} and {other.Aircraft.AircraftId.Trim()} both name stand {stand} at {claim.Airport}";
                issues.Add(Issue(ScenarioEditIssueSeverity.Warning, claim.Aircraft, claim.Field, claim.PresetId, message));
            }
        }
    }

    private static bool SharesStand(StandClaim claim, StandClaim other) =>
        (!ReferenceEquals(claim.Aircraft, other.Aircraft))
        && (claim.IsTaxi || other.IsTaxi)
        && string.Equals(claim.Stand, other.Stand, StringComparison.Ordinal)
        && string.Equals(claim.Airport, other.Airport, StringComparison.Ordinal);

    // The stands an aircraft names: its parked start's and its first TAXI preset's.
    private static IEnumerable<StandClaim> StandClaims(ScenarioAircraft aircraft, string? primaryAirportId) =>
        new[] { ParkedClaim(aircraft, primaryAirportId), TaxiClaim(aircraft, primaryAirportId) }.OfType<StandClaim>();

    // A parked start's stand at the airport the loader places it at.
    private static StandClaim? ParkedClaim(ScenarioAircraft aircraft, string? primaryAirportId)
    {
        string kind = aircraft.StartingConditions.Type ?? "";
        string? parking = aircraft.StartingConditions.Parking;
        if (
            !string.Equals(kind, StartingConditionKinds.Parking, StringComparison.Ordinal)
            || (parking is null)
            || (StandKey(parking) is not { } stand)
            || (AirportKey(StartAirportId(aircraft, kind, primaryAirportId)) is not { } airport)
        )
        {
            return null;
        }

        return new StandClaim(aircraft, airport, stand, parking.Trim(), ScenarioEditFields.Parking, null, false);
    }

    // The first TAXI preset's concrete stand destination at the airport the aircraft taxis at.
    private static StandClaim? TaxiClaim(ScenarioAircraft aircraft, string? primaryAirportId)
    {
        if (
            (FirstTaxi(aircraft) is not (_, PresetCommand preset, TaxiCommand taxi))
            || IsUnresolvedDestination(taxi)
            || (taxi.DestinationParking is not { } destination)
            || (StandKey(destination) is not { } stand)
            || (AirportKey(TaxiAirportId(aircraft, primaryAirportId)) is not { } airport)
        )
        {
            return null;
        }

        return new StandClaim(aircraft, airport, stand, destination.Trim(), ScenarioEditFields.PresetCommand, preset.Id, true);
    }

    // The airport an aircraft taxis at: a ground start's airport, else its airport, its destination or the primary one.
    private static string? TaxiAirportId(ScenarioAircraft aircraft, string? primaryAirportId) =>
        StartsOnTheGround(aircraft)
            ? StartAirportId(aircraft, aircraft.StartingConditions.Type ?? "", primaryAirportId)
            : aircraft.AirportId ?? aircraft.FlightPlan?.Destination ?? primaryAirportId;

    private static string? StandKey(string? stand) => ((stand is null) || (GateRanking.Compact(stand) is not { Length: > 0 } key)) ? null : key;

    private static string? AirportKey(string? airportId) =>
        string.IsNullOrWhiteSpace(airportId) ? null : NavigationDatabase.NormalizeAirport(airportId);

    // One stand an aircraft names, compacted and upper-cased, as written (trimmed), at its normalized airport, keyed to the field that names it.
    private sealed record StandClaim(
        ScenarioAircraft Aircraft,
        string Airport,
        string Stand,
        string Written,
        string Field,
        string? PresetId,
        bool IsTaxi
    );

    private static bool StartsOnTheGround(ScenarioAircraft aircraft) =>
        aircraft.StartingConditions.Type is StartingConditionKinds.Parking or StartingConditionKinds.OnRunway;

    // A destination ResolveTaxiRouteWithFailure does not resolve, as the clearance's preparation would.
    private static bool IsUnresolvedDestination(TaxiCommand taxi) =>
        (string.Equals(taxi.DestinationParking, GroundCommandHandler.RemarkGateAlias, StringComparison.OrdinalIgnoreCase))
        || (GroundCommandHandler.IsStandPrefix(taxi.DestinationParking));

    // A type whose flown type (the loader's split: no element a, no equipment suffix) the engine does not know, directly
    // or through a sibling, which is the category it then flies as; quoted as written. An empty catalog (not fed yet)
    // knows none and never warns.
    private static void AddUnknownTypes(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        if (AircraftTypeCatalog.IsEmpty)
        {
            return;
        }

        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            string type = aircraft.AircraftType?.Trim() ?? "";
            if ((type.Length > 0) && (!AircraftCategorization.IsKnownType(FlightPlanNormalization.SplitTypeAndSuffix(type).Type)))
            {
                string message = $"YAAT doesn't recognise type {type}; it will fly with generic jet performance.";
                issues.Add(Issue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.AircraftType, null, message));
            }
        }
    }

    // An airline-style callsign whose airline the fleet data records as not flying the type; an unknown airline or type is silent.
    private static void AddFleetRealism(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            string type = aircraft.AircraftType ?? "";
            if ((ScenarioFleetRealism.AirlineOf(aircraft.AircraftId) is { } airline) && (ScenarioFleetRealism.Operates(airline, type) == false))
            {
                string message = $"{airline} doesn't operate the {ScenarioFleetRealism.BaseType(type)} (YAAT fleet data).";
                issues.Add(Issue(ScenarioEditIssueSeverity.Info, aircraft, ScenarioEditFields.AircraftType, null, message));
            }
        }
    }

    // A spawn the engine holds while HFR is armed for its flight-plan departure: a delayed spawn (the loader's DelayedAircraft)
    // that DepartureSpawnClassifier marks held (SimulationEngine.Scenario's DelayedSpawn.HeldForRelease, which
    // HeldReleaseService.IsSpawnHeld reads). A preset does not exempt it: the spawn is held and the preset fires after the
    // release. Only delayed OnRunway starts with a departure are placed; a placement that throws is logged and skipped.
    private static void AddHoldForRelease(Scenario scenario, IAirportGroundData? layouts, List<ScenarioEditIssue> issues)
    {
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            if (DelayedRunwayDepartureOf(aircraft) is not { } airport)
            {
                continue;
            }

            try
            {
                if (
                    (Place(scenario, aircraft, layouts) is { DeferralReason: null, SpawnDelaySeconds: > 0 } loaded)
                    && (DepartureSpawnClassifier.IsHeldSpawnCandidate(loaded))
                )
                {
                    string message = $"While HFR {airport} is armed, this departure does not spawn until released (REL).";
                    issues.Add(Issue(ScenarioEditIssueSeverity.Info, aircraft, ScenarioEditFields.StartKind, null, message));
                }
            }
            catch (Exception ex)
            {
                Log.LiveChecksOfCheckingSHold(ex, scenario.Id, aircraft.AircraftId);
            }
        }
    }

    // The flight-plan departure (trimmed, as written) of an OnRunway start with a spawn delay, the departure an armed HFR can
    // match (HeldReleaseService.DepartureAirportOf); null for any other aircraft or a blank departure.
    private static string? DelayedRunwayDepartureOf(ScenarioAircraft aircraft) =>
        (
            (string.Equals(aircraft.StartingConditions.Type, StartingConditionKinds.OnRunway, StringComparison.Ordinal))
            && (aircraft.SpawnDelay > 0)
            && (aircraft.FlightPlan?.Departure is { } departure)
            && (!string.IsNullOrWhiteSpace(departure))
        )
            ? departure.Trim()
            : null;

    [GeneratedRegex(@"(^|\s)ARWY(\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ArwyRegex();

    // A scenario with aircraft whose room would ask for active runways: no initialization trigger runs ARWY, and the
    // session's sidecar-only settings give no airport active runways (the room skips the question when the sidecar has any).
    private static void AddArwyTrigger(Scenario scenario, ScenarioSidecarOnly? sidecarOnly, List<ScenarioEditIssue> issues)
    {
        bool sidecarRunways = sidecarOnly?.HasActiveRunways ?? false;
        if (
            (scenario.Aircraft.Count > 0)
            && !sidecarRunways
            && (!(scenario.InitializationTriggers ?? []).Any(t => ArwyRegex().IsMatch(t.Command ?? "")))
        )
        {
            issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Info, ScenarioEditFields.Triggers, NoArwyTriggerText));
        }
    }

    // A sidecar lowest position above the student position's level, which the room ignores. Silent without the session's
    // sidecar-only settings (the merge window's checks), without a lowest position, and when the student position has no
    // level (no student, not in the config, or a callsign of no position type), where the room ignores it silently too.
    private static void AddLowestPosition(StripCheckInputs stripInputs, ScenarioSidecarOnly? sidecarOnly, List<ScenarioEditIssue> issues)
    {
        string callsign = stripInputs.StudentCallsign;
        if (
            (sidecarOnly?.StudentLowestPosition is not { } lowest)
            || (AtcPositionLevels.LevelOf(callsign) is not { } own)
            || !AtcPositionLevels.ExceedsStudent(lowest, callsign)
        )
        {
            return;
        }

        string message =
            $"Student lowest position {AtcPositionLevels.Code(lowest)} is above the student position {callsign} ({AtcPositionLevels.Code(own)}); "
            + "the room ignores it.";
        issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StudentLowestPosition, message));
    }

    private static void AddMinimumRating(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        if ((!string.IsNullOrWhiteSpace(scenario.MinimumRating)) && (ScenarioRatingClassifier.OrdinalOf(scenario.MinimumRating) is null))
        {
            string message = $"YAAT doesn't recognise minimum rating \"{scenario.MinimumRating.Trim()}\".";
            issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Warning, ScenarioEditFields.MinimumRating, message));
        }
    }

    private static void AddFacilityPrefix(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        if (string.Equals(ScenarioFacility.Of(scenario.Name), ScenarioFacility.Unknown, StringComparison.Ordinal))
        {
            const string message =
                "Name doesn't start with an \"S1-OAK\"-style prefix, so Load Scenario's facility filter lists it under \"Unknown\".";
            issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Info, ScenarioEditFields.Name, message));
        }
    }

    // Each VFR arrival generator's ranges and its direct-to; a resolution that throws is logged and reported as not checked.
    private static void AddVfrArrivalGenerators(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        List<VfrArrivalGeneratorConfig> generators = scenario.VfrArrivalGenerators ?? [];
        for (int i = 0; i < generators.Count; i++)
        {
            VfrArrivalGeneratorConfig generator = generators[i];
            string field = ScenarioEditFields.VfrArrivalGenerator(i);
            AddGeneratorBands((generator.InitialDistance, generator.MaxDistance), (generator.AltitudeMin, generator.AltitudeMax), field, issues);
            string directTo = generator.DirectTo?.Trim() ?? "";
            if ((directTo.Length > 0) && (DirectToFinding(scenario, directTo, field) is { } finding))
            {
                issues.Add(finding);
            }
        }
    }

    // The direct-to as a generated arrival reads it (SimulationEngine.Generators through
    // ArrivalRouteResolver.PopulateNavigationRoute): RouteExpander's fixes, each resolved by ResolveFixOrFrd, where one that
    // does not resolve is skipped; null when every one resolves.
    private static ScenarioEditIssue? DirectToFinding(Scenario scenario, string directTo, string field)
    {
        try
        {
            NavigationDatabase navDb = NavigationDatabase.Instance;
            List<string> fixes = RouteExpander.Expand(directTo, navDb, includeAllTransitionsOnMismatch: false);
            return fixes.TrueForAll(fix => navDb.ResolveFixOrFrd(fix) is not null)
                ? null
                : ScenarioFinding(
                    ScenarioEditIssueSeverity.Warning,
                    field,
                    $"Direct-to \"{directTo}\" does not resolve; generated arrivals skip it."
                );
        }
        catch (Exception ex)
        {
            Log.LiveChecksOfResolvingDirectTo(ex, scenario.Id, directTo);
            return ScenarioFinding(ScenarioEditIssueSeverity.NotChecked, field, $"Not checked: the check failed ({ex.Message})");
        }
    }

    // Each overflight generator's ranges and its exit distance against the spawn ring.
    private static void AddOverflightGenerators(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        List<OverflightGeneratorConfig> generators = scenario.OverflightGenerators ?? [];
        for (int i = 0; i < generators.Count; i++)
        {
            OverflightGeneratorConfig generator = generators[i];
            string field = ScenarioEditFields.OverflightGenerator(i);
            AddGeneratorBands((generator.InitialDistance, generator.MaxDistance), (generator.AltitudeMin, generator.AltitudeMax), field, issues);
            if ((generator.ExitDistance is { } exit) && (exit <= generator.MaxDistance))
            {
                const string message = "Exit distance is inside the spawn ring; a transit spawned beyond it is deleted at once.";
                issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Warning, field, message));
            }
        }
    }

    // A generator's spawn distances and altitude band, each out of order only when its low end is above its high end.
    private static void AddGeneratorBands(
        (double Initial, double Max) distance,
        (double Min, double Max) altitude,
        string field,
        List<ScenarioEditIssue> issues
    )
    {
        if (distance.Initial > distance.Max)
        {
            issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Warning, field, "Initial distance is beyond max distance."));
        }

        if (altitude.Min > altitude.Max)
        {
            issues.Add(ScenarioFinding(ScenarioEditIssueSeverity.Warning, field, "Min altitude is above max altitude."));
        }
    }

    private static void AddEmptyScenario(Scenario scenario, List<ScenarioEditIssue> issues)
    {
        bool hasGenerators =
            ((scenario.AircraftGenerators ?? []).Count > 0)
            || ((scenario.VfrArrivalGenerators ?? []).Count > 0)
            || ((scenario.OverflightGenerators ?? []).Count > 0);
        if ((scenario.Aircraft.Count == 0) && (!hasGenerators))
        {
            issues.Add(
                ScenarioFinding(ScenarioEditIssueSeverity.Warning, ScenarioEditFields.Aircraft, "Scenario has no aircraft and no generators.")
            );
        }
    }

    // The vNAS ground-map findings: an airport the scenario needs a map of that has none, or whose map could not be checked,
    // and a parked start whose spot is not on its airport's map. Skipped when the maps were not fetched.
    private static void AddGroundMaps(Scenario scenario, ScenarioEditInputs inputs, List<ScenarioEditIssue> issues)
    {
        if (inputs.GroundMaps is not { } maps)
        {
            return;
        }

        AddGroundMapOutcomes(scenario.PrimaryAirportId, maps, issues);
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            try
            {
                if (OffMapParking(aircraft, scenario.PrimaryAirportId, inputs.Layouts, maps) is { } issue)
                {
                    issues.Add(issue);
                }
            }
            catch (Exception ex)
            {
                Log.LiveChecksOfCheckingSParking(ex, scenario.Id, aircraft.AircraftId);
                issues.Add(
                    Issue(
                        ScenarioEditIssueSeverity.NotChecked,
                        aircraft,
                        ScenarioEditFields.Parking,
                        null,
                        $"Not checked: the check failed ({ex.Message})"
                    )
                );
            }
        }
    }

    // Each airport's map outcome that is a finding, keyed to the primary airport when it is that airport, else to the scenario.
    private static void AddGroundMapOutcomes(
        string? primaryAirportId,
        IReadOnlyDictionary<string, GroundMapCheckResult> maps,
        List<ScenarioEditIssue> issues
    )
    {
        string? primary = FaaKey(primaryAirportId);
        foreach ((string airport, GroundMapCheckResult result) in maps)
        {
            if (GroundMapFinding(airport, result) is { } finding)
            {
                bool isPrimary = string.Equals(FaaKey(airport), primary, StringComparison.OrdinalIgnoreCase);
                issues.Add(
                    ScenarioFinding(finding.Severity, isPrimary ? ScenarioEditFields.PrimaryAirport : ScenarioEditFields.Scenario, finding.Message)
                );
            }
        }
    }

    private static (ScenarioEditIssueSeverity Severity, string Message)? GroundMapFinding(string airport, GroundMapCheckResult result) =>
        result.Outcome switch
        {
            GroundMapOutcome.NoMap => (
                ScenarioEditIssueSeverity.Warning,
                $"vNAS has no ground map for {airport}. YAAT can't park or taxi aircraft there; only runway spawns work."
            ),
            GroundMapOutcome.FetchFailed => (
                ScenarioEditIssueSeverity.NotChecked,
                $"Not checked: the ground map for {airport} could not be fetched."
            ),
            GroundMapOutcome.ParseFailed => (
                ScenarioEditIssueSeverity.NotChecked,
                $"Not checked: the ground map for {airport} could not be read ({result.Error})."
            ),
            _ => null,
        };

    // A parked start whose spot the loader's lookup does not find on its airport's map, when that map was checked and has stands.
    private static ScenarioEditIssue? OffMapParking(
        ScenarioAircraft aircraft,
        string? primaryAirportId,
        IAirportGroundData? layouts,
        IReadOnlyDictionary<string, GroundMapCheckResult> maps
    )
    {
        if (
            (ParkedSpot(aircraft, primaryAirportId) is not ({ } spot, { } airport))
            || (MappedLayoutWithStands(airport, layouts, maps) is not { } layout)
        )
        {
            return null;
        }

        if ((layout.FindParkingByName(spot) ?? layout.FindSpotByName(spot)) is not null)
        {
            return null;
        }

        string message = $"Parking spot \"{spot}\" isn't on the vNAS ground map for {airport}; YAAT may not be able to place this aircraft.";
        return Issue(ScenarioEditIssueSeverity.Warning, aircraft, ScenarioEditFields.Parking, null, message);
    }

    // A Parking start's non-blank spot and the FAA id of the airport the loader places it at; null for any other start.
    private static (string Spot, string Airport)? ParkedSpot(ScenarioAircraft aircraft, string? primaryAirportId)
    {
        string kind = aircraft.StartingConditions.Type ?? "";
        string? spot = aircraft.StartingConditions.Parking;
        if (
            !string.Equals(kind, StartingConditionKinds.Parking, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(spot)
            || (FaaKey(StartAirportId(aircraft, kind, primaryAirportId)) is not { } airport)
        )
        {
            return null;
        }

        return (spot, airport);
    }

    // The airport's layout when its map check came out Ok and the layout has at least one stand; null otherwise.
    private static AirportGroundLayout? MappedLayoutWithStands(
        string airport,
        IAirportGroundData? layouts,
        IReadOnlyDictionary<string, GroundMapCheckResult> maps
    )
    {
        if ((!maps.TryGetValue(airport, out GroundMapCheckResult? map)) || (map.Outcome != GroundMapOutcome.Ok))
        {
            return null;
        }

        return ((layouts?.GetLayout(airport) is { } layout) && (layout.Nodes.Values.Any(n => n.Type == GroundNodeType.Parking))) ? layout : null;
    }

    // An airport id as the resource manifest keys map-required airports: trimmed and FAA-coded; null for a blank id.
    private static string? FaaKey(string? airportId) =>
        string.IsNullOrWhiteSpace(airportId) ? null : AirportLayoutDownloader.ToFaaCode(airportId.Trim());

    private static ScenarioEditIssue ScenarioFinding(ScenarioEditIssueSeverity severity, string field, string message) =>
        new(severity, null, null, field, null, message);

    private static ScenarioEditIssue NotChecked(ScenarioAircraft aircraft, PresetCommand preset, string message) =>
        Issue(ScenarioEditIssueSeverity.NotChecked, aircraft, ScenarioEditFields.PresetCommand, preset.Id, message);

    private static ScenarioEditIssue ScenarioIssue(string field, string message) =>
        new(ScenarioEditIssueSeverity.Warning, null, null, field, null, message);

    private static ScenarioEditIssue Issue(
        ScenarioEditIssueSeverity severity,
        ScenarioAircraft aircraft,
        string field,
        string? presetId,
        string message
    ) => new(severity, aircraft.Id, aircraft.AircraftId, field, presetId, message);
}

internal static partial class ScenarioEditChecksLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Live checks of {ScenarioId}: {Count} findings")]
    internal static partial void LiveChecksOfFindings(this ILogger logger, string scenarioId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live checks of {ScenarioId}: checking {Callsign}'s strip steps failed")]
    internal static partial void LiveChecksOfCheckingSStrip(this ILogger logger, Exception ex, string scenarioId, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live checks of {ScenarioId}: checking {Callsign}'s TAXI failed")]
    internal static partial void LiveChecksOfCheckingSTAXI(this ILogger logger, Exception ex, string scenarioId, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live checks of {ScenarioId}: checking {Callsign}'s hold for release failed")]
    internal static partial void LiveChecksOfCheckingSHold(this ILogger logger, Exception ex, string scenarioId, string callsign);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live checks of {ScenarioId}: resolving direct-to {DirectTo} failed")]
    internal static partial void LiveChecksOfResolvingDirectTo(this ILogger logger, Exception ex, string scenarioId, string directTo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live checks of {ScenarioId}: checking {Callsign}'s parking spot failed")]
    internal static partial void LiveChecksOfCheckingSParking(this ILogger logger, Exception ex, string scenarioId, string callsign);
}

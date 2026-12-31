using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.ControllerAi.Knowledge;

/// <summary>A knowledge file failed validation; the message lists every problem found so the author fixes them in one pass.</summary>
public sealed class FacilityOpsValidationException(string file, IReadOnlyList<string> errors) : Exception($"{file}: {string.Join("; ", errors)}")
{
    public string File { get; } = file;

    public IReadOnlyList<string> Errors { get; } = errors;
}

/// <summary>
/// The process-wide set of facility knowledge files (<c>Data/FacilityOps/*.json</c>), loaded and cross-validated against
/// navdata at startup — an unknown runway, a dangling configuration name or an unknown enum value is a load error, never a
/// silent skip. Static like <see cref="NavigationDatabase"/>: <see cref="Initialize"/> at startup, <see cref="SetInstance"/>
/// in tests, <see cref="For"/> at every consult site (null when the airport has no file — the generic rules stand alone).
/// </summary>
public static class FacilityOpsDatabase
{
    private static readonly ILogger Log = SimLog.CreateLogger("FacilityOpsDatabase");
    private static IReadOnlyList<FacilityOps> _files = [];

    public static bool IsInitialized { get; private set; }

    public static IReadOnlyList<FacilityOps> Files => _files;

    public static void Initialize(string directory, NavigationDatabase navigation) => SetInstance(LoadDirectory(directory, navigation));

    public static void SetInstance(IReadOnlyList<FacilityOps> files)
    {
        _files = files;
        IsInitialized = true;
    }

    /// <summary>The knowledge for an airport given as FAA or ICAO id, or null when no file covers it.</summary>
    public static FacilityOps? For(string? airportId)
    {
        if (string.IsNullOrWhiteSpace(airportId))
        {
            return null;
        }

        return _files.FirstOrDefault(f => NavigationDatabase.AirportIdsMatch(f.AirportId, airportId));
    }

    /// <summary>
    /// Parses and validates every <c>*.json</c> in <paramref name="directory"/> (missing directory ⇒ no knowledge, not an error).
    /// </summary>
    public static IReadOnlyList<FacilityOps> LoadDirectory(string directory, NavigationDatabase navigation)
    {
        if (!Directory.Exists(directory))
        {
            Log.NoFacilityKnowledgeDirectoryAtBrains(directory);
            return [];
        }

        var files = new List<FacilityOps>();
        foreach (string? path in Directory.GetFiles(directory, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            files.Add(Load(path, navigation));
        }

        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.LoadedFacilityKnowledgeFor(string.Join(", ", files.Select(f => f.AirportId)));
        }
        return files;
    }

    public static FacilityOps Load(string path, NavigationDatabase navigation)
    {
        FacilityOps? ops;
        try
        {
            ops = JsonSerializer.Deserialize<FacilityOps>(File.ReadAllText(path), FacilityOpsJson.Options);
        }
        catch (JsonException ex)
        {
            throw new FacilityOpsValidationException(Path.GetFileName(path), [ex.Message]);
        }

        if (ops is null)
        {
            throw new FacilityOpsValidationException(Path.GetFileName(path), ["the file is empty"]);
        }

        IReadOnlyList<string> errors = FacilityOpsValidator.Validate(ops, navigation);
        if (errors.Count > 0)
        {
            throw new FacilityOpsValidationException(Path.GetFileName(path), errors);
        }

        return ops;
    }
}

/// <summary>Cross-checks a knowledge file against navdata and against itself.</summary>
public static class FacilityOpsValidator
{
    public static IReadOnlyList<string> Validate(FacilityOps ops, NavigationDatabase navigation)
    {
        var errors = new List<string>();
        if (ops.SchemaVersion != FacilityOps.CurrentSchemaVersion)
        {
            errors.Add($"schemaVersion {ops.SchemaVersion} is not {FacilityOps.CurrentSchemaVersion}");
        }

        RequireText(errors, ops.FacilityId, "facilityId");
        RequireText(errors, ops.AirportId, "airportId");
        RequireText(errors, ops.SourceDocument, "sourceDocument");
        if (!string.IsNullOrWhiteSpace(ops.AirportId) && !navigation.TryResolveAirport(ops.AirportId, out _))
        {
            errors.Add($"airportId {ops.AirportId} is not in navdata");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RunwayConfiguration configuration in ops.RunwayConfigurations)
        {
            ValidateConfiguration(errors, names, configuration, navigation);
        }

        if (ops.RunwaySelection is { } selection)
        {
            ValidateSelection(errors, ops, selection, navigation);
        }

        foreach (RunwayAssignmentRule rule in ops.RunwayAssignmentPolicy)
        {
            ValidateAssignmentRule(errors, ops, rule, navigation);
        }

        foreach (AgainstFlowStretch stretch in ops.AgainstTheFlow)
        {
            ValidateStretch(errors, ops, stretch, navigation);
        }

        ValidateRunwaySides(errors, ops, ops.SetOutAheadOff, "setOutAheadOff[]", navigation);
        ValidateCrossesNoRunwayOff(errors, ops, navigation);
        ValidateBorrowedStretches(errors, ops, navigation);
        return errors;
    }

    private static void ValidateBorrowedStretches(List<string> errors, FacilityOps ops, NavigationDatabase navigation)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (BorrowedStretch stretch in ops.BorrowedStretches)
        {
            RequireText(errors, stretch.Name, "borrowedStretches[].name");
            string where = $"borrowedStretches[{stretch.Name}]";
            if (!names.Add(stretch.Name))
            {
                errors.Add($"{where} is declared twice");
            }

            ValidateBorrowedStretch(errors, ops, stretch, where, navigation);
        }
    }

    private static void ValidateBorrowedStretch(
        List<string> errors,
        FacilityOps ops,
        BorrowedStretch stretch,
        string where,
        NavigationDatabase navigation
    )
    {
        RequireText(errors, stretch.Taxiway, $"{where}.taxiway");
        RequireText(errors, stretch.From, $"{where}.from");
        RequireText(errors, stretch.To, $"{where}.to");
        RequireText(errors, stretch.Source, $"{where}.source");
        if (string.Equals(stretch.From, stretch.To, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{where} runs from {stretch.From} to itself");
        }

        // The enum's converter refuses an unknown word but takes any number.
        if (!Enum.IsDefined(stretch.Owner))
        {
            errors.Add($"{where}.owner {stretch.Owner} is no position that owns a stretch");
        }

        if (stretch.WhileDeparting.Count == 0)
        {
            errors.Add($"{where}.whileDeparting names no runway");
        }

        foreach (string runway in stretch.WhileDeparting)
        {
            RequireRunway(errors, ops, runway, $"{where}.whileDeparting[]", navigation);
        }
    }

    private static void ValidateCrossesNoRunwayOff(List<string> errors, FacilityOps ops, NavigationDatabase navigation)
    {
        ValidateRunwaySides(errors, ops, ops.CrossesNoRunwayOff, "crossesNoRunwayOff[]", navigation);
        foreach (SourcedRunwaySide off in ops.CrossesNoRunwayOff)
        {
            RequireText(errors, off.Source, "crossesNoRunwayOff[].source");
        }
    }

    private static void ValidateConfiguration(
        List<string> errors,
        HashSet<string> names,
        RunwayConfiguration configuration,
        NavigationDatabase navigation
    )
    {
        RequireText(errors, configuration.Name, "runwayConfigurations[].name");
        RequireText(errors, configuration.Source, $"runwayConfigurations[{configuration.Name}].source");
        if (!names.Add(configuration.Name))
        {
            errors.Add($"runway configuration {configuration.Name} is declared twice");
        }

        if (configuration.Runways.Count == 0)
        {
            errors.Add($"runway configuration {configuration.Name} names no airport");
        }

        var airports = configuration.Runways.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        for (int i = 0; i < airports.Count; i++)
        {
            for (int j = i + 1; j < airports.Count; j++)
            {
                if (NavigationDatabase.AirportIdsMatch(airports[i], airports[j]))
                {
                    errors.Add($"runway configuration {configuration.Name} names the same airport as both {airports[i]} and {airports[j]}");
                }
            }
        }

        foreach ((string? airport, ConfigurationRunways? sets) in configuration.Runways)
        {
            if (!navigation.TryResolveAirport(airport, out _))
            {
                errors.Add($"runway configuration {configuration.Name}: airport {airport} is not in navdata");
                continue;
            }

            foreach (string? runway in sets.Departure.Concat(sets.Arrival))
            {
                if (navigation.GetRunway(airport, runway) is null)
                {
                    errors.Add($"runway configuration {configuration.Name}: {airport} has no runway {runway}");
                }
            }
        }
    }

    private static void ValidateSelection(List<string> errors, FacilityOps ops, RunwaySelectionPolicy selection, NavigationDatabase navigation)
    {
        RequireText(errors, selection.Source, "runwaySelection.source");
        ValidateForm(errors, ops, selection, navigation);
        ValidateCouplings(errors, ops, selection, navigation);
    }

    /// <summary>A selection is exactly one whole form: the wind form or the preference.</summary>
    private static void ValidateForm(List<string> errors, FacilityOps ops, RunwaySelectionPolicy selection, NavigationDatabase navigation)
    {
        bool[] windFields =
        [
            selection.CalmWindBelowKt != 0,
            !string.IsNullOrEmpty(selection.CalmConfiguration),
            selection.WindAlignedCandidates.Count > 0,
        ];
        if (selection.Preference is { } preference)
        {
            if (windFields.Contains(true))
            {
                errors.Add("runwaySelection has both the wind form and a preference");
            }

            if (selection.PartnerCouplings.Count > 0)
            {
                errors.Add("runwaySelection.partnerCouplings are not used with a preference");
            }

            ValidatePreference(errors, ops, preference, navigation);
        }
        else if (!windFields.Contains(true))
        {
            errors.Add("runwaySelection has neither the wind form nor a preference");
        }
        else if (windFields.Contains(false))
        {
            errors.Add("runwaySelection has half of the wind form: calmWindBelowKt, calmConfiguration and windAlignedCandidates go together");
        }
        else
        {
            ValidateWindForm(errors, ops, selection);
        }
    }

    private static void ValidateWindForm(List<string> errors, FacilityOps ops, RunwaySelectionPolicy selection)
    {
        if (selection.CalmWindBelowKt <= 0)
        {
            errors.Add("runwaySelection.calmWindBelowKt must be positive");
        }

        RequireConfiguration(errors, ops, selection.CalmConfiguration, "runwaySelection.calmConfiguration");
        foreach (string candidate in selection.WindAlignedCandidates)
        {
            RequireConfiguration(errors, ops, candidate, "runwaySelection.windAlignedCandidates[]");
        }
    }

    private static void ValidatePreference(List<string> errors, FacilityOps ops, RunwayPreference preference, NavigationDatabase navigation)
    {
        ValidateOrder(errors, ops, preference.Order);
        ValidateLimits(errors, preference.Limits);
        if (preference.Waiver is { } waiver)
        {
            ValidateWaiver(errors, ops, waiver, navigation);
        }
    }

    private static void ValidateOrder(List<string> errors, FacilityOps ops, List<string> order)
    {
        if (order.Count == 0)
        {
            errors.Add("runwaySelection.preference.order is empty");
        }

        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in order)
        {
            RequireConfiguration(errors, ops, name, "runwaySelection.preference.order[]");
            RequireBothUses(errors, ops, name);
            if (!named.Add(name))
            {
                errors.Add($"runwaySelection.preference.order names {name} twice");
            }
        }
    }

    /// <summary>A preferred configuration is judged and used at the facility's own airport, so it must depart and land there.</summary>
    private static void RequireBothUses(List<string> errors, FacilityOps ops, string name)
    {
        if (
            ops.Configuration(name) is { } configuration
            && (configuration.RunwaysAt(ops.AirportId) is not { Departure.Count: > 0, Arrival.Count: > 0 })
        )
        {
            errors.Add($"runwaySelection.preference.order[]: configuration {name} names no departure or no arrival runway at {ops.AirportId}");
        }
    }

    private static void ValidateLimits(List<string> errors, RunwayWindLimits limits)
    {
        const string Where = "runwaySelection.preference.limits";
        RequireText(errors, limits.Source, $"{Where}.source");
        RequirePositive(errors, limits.CrosswindDryKt, $"{Where}.crosswindDryKt");
        RequirePositive(errors, limits.CrosswindWetKt, $"{Where}.crosswindWetKt");
        RequirePositive(errors, limits.TailwindDryKt, $"{Where}.tailwindDryKt");
        RequirePositive(errors, limits.TailwindWetKt, $"{Where}.tailwindWetKt");
    }

    private static void ValidateWaiver(List<string> errors, FacilityOps ops, RunwayWaiver waiver, NavigationDatabase navigation)
    {
        const string Where = "runwaySelection.preference.waiver";
        RequireText(errors, waiver.Source, $"{Where}.source");
        RequirePositive(errors, waiver.CrosswindDryKt, $"{Where}.crosswindDryKt");
        RequirePositive(errors, waiver.TailwindDryKt, $"{Where}.tailwindDryKt");
        RequirePositive(errors, waiver.TailwindWetKt, $"{Where}.tailwindWetKt");
        foreach (string runway in waiver.Landing.Concat(waiver.Departing))
        {
            if (navigation.GetRunway(ops.AirportId, runway) is null)
            {
                errors.Add($"runway waiver: {ops.AirportId} has no runway {runway}");
            }
        }
    }

    private static void RequirePositive(List<string> errors, double value, string where)
    {
        if (value <= 0)
        {
            errors.Add($"{where} must be positive");
        }
    }

    private static void ValidateCouplings(List<string> errors, FacilityOps ops, RunwaySelectionPolicy selection, NavigationDatabase navigation)
    {
        foreach (PartnerCoupling coupling in selection.PartnerCouplings)
        {
            RequireText(errors, coupling.Source, "runwaySelection.partnerCouplings[].source");
            if (!navigation.TryResolveAirport(coupling.PartnerAirportId, out _))
            {
                errors.Add($"partner coupling: airport {coupling.PartnerAirportId} is not in navdata");
            }

            RequireConfiguration(errors, ops, coupling.UseConfiguration, "runwaySelection.partnerCouplings[].useConfiguration");
            if (ops.Configuration(coupling.UseConfiguration)?.RunwaysAt(coupling.PartnerAirportId) is null)
            {
                errors.Add($"partner coupling: configuration {coupling.UseConfiguration} names no runways at {coupling.PartnerAirportId}");
            }
        }
    }

    private static void ValidateAssignmentRule(List<string> errors, FacilityOps ops, RunwayAssignmentRule rule, NavigationDatabase navigation)
    {
        RequireText(errors, rule.Id, "runwayAssignmentPolicy[].id");
        RequireText(errors, rule.Source, $"runwayAssignmentPolicy[{rule.Id}].source");
        if (rule.Runways.Count == 0)
        {
            errors.Add($"runway assignment rule {rule.Id} names no runway");
        }

        foreach (string runway in rule.Runways)
        {
            if (navigation.GetRunway(ops.AirportId, runway) is null)
            {
                errors.Add($"runway assignment rule {rule.Id}: {ops.AirportId} has no runway {runway}");
            }
        }

        if (rule.Applies.IsEmpty)
        {
            errors.Add($"runway assignment rule {rule.Id} applies to nothing (empty predicate)");
        }
    }

    private static void ValidateStretch(List<string> errors, FacilityOps ops, AgainstFlowStretch stretch, NavigationDatabase navigation)
    {
        RequireText(errors, stretch.Runway, "againstTheFlow[].runway");
        RequireText(errors, stretch.Taxiway, "againstTheFlow[].taxiway");
        string where = $"againstTheFlow[{stretch.Runway} {stretch.Taxiway}]";
        RequireText(errors, stretch.From, $"{where}.from");
        RequireText(errors, stretch.To, $"{where}.to");
        RequireText(errors, stretch.Source, $"{where}.source");
        if (!string.IsNullOrWhiteSpace(stretch.Runway) && (navigation.GetRunway(ops.AirportId, stretch.Runway) is null))
        {
            errors.Add($"{where}: {ops.AirportId} has no runway {stretch.Runway}");
        }

        if (string.Equals(stretch.From, stretch.To, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"{where} runs from {stretch.From} to itself");
        }

        if (stretch.CostNm <= 0)
        {
            errors.Add($"{where}.costNm must be positive");
        }

        foreach (string taxiway in stretch.ExceptFrom)
        {
            RequireText(errors, taxiway, $"{where}.exceptFrom[]");
        }

        ValidateStretchScope(errors, ops, stretch, where, navigation);
    }

    private static void ValidateRunwaySides(
        List<string> errors,
        FacilityOps ops,
        IReadOnlyList<RunwaySide> sides,
        string where,
        NavigationDatabase navigation
    )
    {
        foreach (RunwaySide off in sides)
        {
            RequireRunway(errors, ops, off.Runway, $"{where}.runway", navigation);
            // The enum's converter refuses an unknown word but takes any number.
            if (!Enum.IsDefined(off.Side))
            {
                errors.Add($"{where}.side {off.Side} is neither left nor right");
            }
        }
    }

    private static void ValidateStretchScope(
        List<string> errors,
        FacilityOps ops,
        AgainstFlowStretch stretch,
        string where,
        NavigationDatabase navigation
    )
    {
        if (stretch.ToRunway is not { } runway)
        {
            return;
        }

        RequireText(errors, runway, $"{where}.toRunway");
        if (stretch.ArrivalsOnly)
        {
            errors.Add($"{where} binds arrivals only and departures to {runway}: nobody");
        }

        if (!string.IsNullOrWhiteSpace(runway) && (navigation.GetRunway(ops.AirportId, runway) is null))
        {
            errors.Add($"{where}: {ops.AirportId} has no runway {runway}");
        }
    }

    private static void RequireRunway(List<string> errors, FacilityOps ops, string runway, string where, NavigationDatabase navigation)
    {
        RequireText(errors, runway, where);
        if (!string.IsNullOrWhiteSpace(runway) && (navigation.GetRunway(ops.AirportId, runway) is null))
        {
            errors.Add($"{where}: {ops.AirportId} has no runway {runway}");
        }
    }

    private static void RequireConfiguration(List<string> errors, FacilityOps ops, string name, string where)
    {
        if (ops.Configuration(name) is null)
        {
            errors.Add($"{where}: configuration {name} is not declared");
        }
    }

    private static void RequireText(List<string> errors, string? value, string where)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{where} is missing");
        }
    }
}

internal static partial class FacilityOpsDatabaseLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "No facility knowledge directory at {Directory}; brains run their generic rules everywhere"
    )]
    internal static partial void NoFacilityKnowledgeDirectoryAtBrains(this ILogger logger, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded facility knowledge for {Airports}")]
    internal static partial void LoadedFacilityKnowledgeFor(this ILogger logger, string airports);
}

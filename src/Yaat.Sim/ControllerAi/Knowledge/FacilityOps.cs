using System.Text.Json;
using System.Text.Json.Serialization;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.ControllerAi.Knowledge;

/// <summary>
/// One facility's codified SOP knowledge (the layer above generic 7110.65 that a controller working the facility is
/// expected to know), as checked-in JSON. Every entry cites its SOP paragraph so a brain decision can be traced to the
/// line that produced it. Sections absent from a file simply do not apply; the brains fall back to their generic rules.
/// </summary>
public sealed class FacilityOps
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("schemaVersion")]
    public required int SchemaVersion { get; init; }

    /// <summary>The vNAS facility id (e.g. <c>OAK</c>).</summary>
    [JsonPropertyName("facilityId")]
    public required string FacilityId { get; init; }

    /// <summary>The airport the facility's runways belong to (e.g. <c>KOAK</c>).</summary>
    [JsonPropertyName("airportId")]
    public required string AirportId { get; init; }

    /// <summary>Provenance of the whole file — the SOP edition it was transcribed from.</summary>
    [JsonPropertyName("sourceDocument")]
    public required string SourceDocument { get; init; }

    [JsonPropertyName("runwayConfigurations")]
    public List<RunwayConfiguration> RunwayConfigurations { get; init; } = [];

    [JsonPropertyName("runwaySelection")]
    public RunwaySelectionPolicy? RunwaySelection { get; init; }

    [JsonPropertyName("runwayAssignmentPolicy")]
    public List<RunwayAssignmentRule> RunwayAssignmentPolicy { get; init; } = [];

    /// <summary>The taxiway stretches kept for one direction of traffic while a runway is in use.</summary>
    [JsonPropertyName("againstTheFlow")]
    public List<AgainstFlowStretch> AgainstTheFlow { get; init; } = [];

    /// <summary>The sides of a runway from which an arrival just off it never turns about while another way to its stand is ahead.</summary>
    [JsonPropertyName("setOutAheadOff")]
    public List<RunwaySide> SetOutAheadOff { get; init; } = [];

    /// <summary>
    /// The sides of a runway from which an arrival just off it is taxied to a stand, spot or helipad across that runway without crossing a
    /// runway, while such a way exists.
    /// </summary>
    [JsonPropertyName("crossesNoRunwayOff")]
    public List<SourcedRunwaySide> CrossesNoRunwayOff { get; init; } = [];

    /// <summary>The taxiway stretches Ground asks another position for while its runways depart.</summary>
    [JsonPropertyName("borrowedStretches")]
    public List<BorrowedStretch> BorrowedStretches { get; init; } = [];

    public RunwayConfiguration? Configuration(string name) =>
        RunwayConfigurations.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The named configuration's runway sets at <paramref name="airportId"/> (FAA or ICAO form), or null.</summary>
    public ConfigurationRunways? RunwaysAt(string configurationName, string airportId) => Configuration(configurationName)?.RunwaysAt(airportId);
}

/// <summary>One side of a runway, seen along the landing direction of one of its ends.</summary>
public class RunwaySide
{
    /// <summary>The runway end landed on.</summary>
    [JsonPropertyName("runway")]
    public required string Runway { get; init; }

    [JsonPropertyName("side")]
    public required ExitSide Side { get; init; }
}

/// <summary>A runway side with the provenance of the rule that names it.</summary>
public sealed class SourcedRunwaySide : RunwaySide
{
    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>
/// A named runway configuration: per-airport departure and arrival runway sets (a plan may span airports, e.g. OAK's
/// configurations name SFO's runways too).
/// </summary>
public sealed class RunwayConfiguration
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Airport id → runway sets.</summary>
    [JsonPropertyName("runways")]
    public required Dictionary<string, ConfigurationRunways> Runways { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    public ConfigurationRunways? RunwaysAt(string airportId) =>
        Runways
            .Where(kv => NavigationDatabase.AirportIdsMatch(kv.Key, airportId))
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Value)
            .FirstOrDefault();
}

public sealed class ConfigurationRunways
{
    [JsonPropertyName("departure")]
    public required List<string> Departure { get; init; }

    [JsonPropertyName("arrival")]
    public required List<string> Arrival { get; init; }
}

/// <summary>
/// A stretch of <see cref="Taxiway"/> that costs a taxi route extra when it is driven from <see cref="From"/> toward
/// <see cref="To"/> while <see cref="Runway"/> is in use: the other way is the flow.
/// </summary>
public sealed class AgainstFlowStretch
{
    [JsonPropertyName("runway")]
    public required string Runway { get; init; }

    [JsonPropertyName("taxiway")]
    public required string Taxiway { get; init; }

    /// <summary>The taxiway that bounds the stretch where the costly direction starts.</summary>
    [JsonPropertyName("from")]
    public required string From { get; init; }

    /// <summary>The taxiway that bounds the stretch where the costly direction ends.</summary>
    [JsonPropertyName("to")]
    public required string To { get; init; }

    /// <summary>What a route pays each time it enters the stretch against the flow, however much of it it drives, in nm.</summary>
    [JsonPropertyName("costNm")]
    public required double CostNm { get; init; }

    /// <summary>The taxiways an aircraft may start on and drive the stretch at no cost: a runway's exits.</summary>
    [JsonPropertyName("exceptFrom")]
    public List<string> ExceptFrom { get; init; } = [];

    /// <summary>Whether the stretch binds only a route that ends at a parking, a spot or a helipad.</summary>
    [JsonPropertyName("arrivalsOnly")]
    public bool ArrivalsOnly { get; init; }

    /// <summary>
    /// The runway the stretch binds departures to, and no one else; null when it binds whatever the goal. A holding bar names both ends of
    /// its pavement, so a route to either end of that pavement is bound.
    /// </summary>
    [JsonPropertyName("toRunway")]
    public string? ToRunway { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }

    /// <summary>Whether <paramref name="goal"/> is where an arrival's taxi ends: a parking, a spot or a helipad.</summary>
    /// <param name="goal">The node a route ends at.</param>
    /// <returns>False for a runway's bar and any other node.</returns>
    internal static bool EndsAnArrival(GroundNode goal) => goal.Type is GroundNodeType.Parking or GroundNodeType.Spot or GroundNodeType.Helipad;

    /// <summary>
    /// Whether <see cref="ArrivalsOnly"/> and <see cref="ToRunway"/> let the stretch bind a route that ends at <paramref name="goal"/>; a
    /// stretch with neither binds them all.
    /// </summary>
    /// <param name="goal">The node the route ends at.</param>
    /// <returns>False when one of the two leaves the route out.</returns>
    internal bool ScopeCovers(GroundNode goal) =>
        ArrivalsOnly
            ? EndsAnArrival(goal)
            : (ToRunway is not { } runway) || ((goal.Type == GroundNodeType.RunwayHoldShort) && (goal.RunwayId is { } bar) && bar.Contains(runway));

    /// <summary>Whether two designators name one runway end, however each writes a leading zero.</summary>
    /// <param name="end">A runway end.</param>
    /// <param name="other">The other; null names none.</param>
    /// <returns>False when <paramref name="other"/> is null.</returns>
    internal static bool IsSameEnd(string end, string? other) =>
        (other is not null) && (RunwayIdentifier.NormalizeDesignator(end) == RunwayIdentifier.NormalizeDesignator(other));
}

/// <summary>
/// A stretch of <see cref="Taxiway"/> between two others that belongs to <see cref="Owner"/> while one of <see cref="WhileDeparting"/> is a
/// departure runway in use. It binds a taxi either way along it.
/// </summary>
public sealed class BorrowedStretch
{
    /// <summary>What the positions call it; no other stretch of the facility has the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("taxiway")]
    public required string Taxiway { get; init; }

    /// <summary>The taxiway that bounds the stretch at one end.</summary>
    [JsonPropertyName("from")]
    public required string From { get; init; }

    /// <summary>The taxiway that bounds the stretch at the other end.</summary>
    [JsonPropertyName("to")]
    public required string To { get; init; }

    [JsonPropertyName("owner")]
    public required StretchOwner Owner { get; init; }

    /// <summary>The runway ends whose departures the stretch is kept clear for.</summary>
    [JsonPropertyName("whileDeparting")]
    public required List<string> WhileDeparting { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>The position a borrowed stretch belongs to.</summary>
public enum StretchOwner
{
    Local,
}

/// <summary>
/// How the facility picks its configuration, in exactly one of two forms: the wind form (partner coupling first, then the
/// calm-wind configuration, then the wind-aligned candidate) or the <see cref="Preference"/> form (the first
/// configuration of the SOP's order within the wind limits).
/// </summary>
public sealed class RunwaySelectionPolicy
{
    /// <summary>Wind form: reported wind below this (kt) uses <see cref="CalmConfiguration"/>; zero when the form is not used.</summary>
    [JsonPropertyName("calmWindBelowKt")]
    public double CalmWindBelowKt { get; init; }

    /// <summary>Wind form: the calm-wind configuration; empty when the form is not used.</summary>
    [JsonPropertyName("calmConfiguration")]
    public string CalmConfiguration { get; init; } = "";

    /// <summary>
    /// Wind form: the configurations the wind may select, in the SOP's order (ties resolve to the earlier one, after the
    /// calm configuration); empty when the form is not used.
    /// </summary>
    [JsonPropertyName("windAlignedCandidates")]
    public List<string> WindAlignedCandidates { get; init; } = [];

    /// <summary>Preference form: the order of preference and its wind limits.</summary>
    [JsonPropertyName("preference")]
    public RunwayPreference? Preference { get; init; }

    [JsonPropertyName("partnerCouplings")]
    public List<PartnerCoupling> PartnerCouplings { get; init; } = [];

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>The SOP's order of preference: the first configuration whose runways are all within the wind limits is used.</summary>
public sealed class RunwayPreference
{
    /// <summary>Configuration names, most preferred first.</summary>
    [JsonPropertyName("order")]
    public required List<string> Order { get; init; }

    /// <summary>The wind limits of every runway the waiver does not cover.</summary>
    [JsonPropertyName("limits")]
    public required RunwayWindLimits Limits { get; init; }

    /// <summary>The runways allowed more wind than usual, or null when the SOP has no such waiver.</summary>
    [JsonPropertyName("waiver")]
    public RunwayWaiver? Waiver { get; init; }
}

/// <summary>The most crosswind and tailwind (kt) a runway may have, dry and wet.</summary>
public sealed class RunwayWindLimits
{
    [JsonPropertyName("crosswindDryKt")]
    public required double CrosswindDryKt { get; init; }

    [JsonPropertyName("crosswindWetKt")]
    public required double CrosswindWetKt { get; init; }

    [JsonPropertyName("tailwindDryKt")]
    public required double TailwindDryKt { get; init; }

    [JsonPropertyName("tailwindWetKt")]
    public required double TailwindWetKt { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>
/// A waiver of the general limits, held separately for landing and departing runways. A waived runway that is wet keeps the
/// general wet crosswind limit.
/// </summary>
public sealed class RunwayWaiver
{
    [JsonPropertyName("landing")]
    public required List<string> Landing { get; init; }

    [JsonPropertyName("departing")]
    public required List<string> Departing { get; init; }

    [JsonPropertyName("crosswindDryKt")]
    public required double CrosswindDryKt { get; init; }

    [JsonPropertyName("tailwindDryKt")]
    public required double TailwindDryKt { get; init; }

    [JsonPropertyName("tailwindWetKt")]
    public required double TailwindWetKt { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>"When the partner airport is in configuration X, use configuration Y."</summary>
public sealed class PartnerCoupling
{
    [JsonPropertyName("partnerAirportId")]
    public required string PartnerAirportId { get; init; }

    [JsonPropertyName("partnerConfiguration")]
    public required string PartnerConfiguration { get; init; }

    [JsonPropertyName("useConfiguration")]
    public required string UseConfiguration { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>
/// A runway-assignment constraint: aircraft matching <see cref="Applies"/> are kept off
/// (<see cref="RunwayAssignmentEffect.Exclude"/>) the listed runways — a request the assigner drops when nothing else fits.
/// </summary>
public sealed class RunwayAssignmentRule
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("runways")]
    public required List<string> Runways { get; init; }

    [JsonPropertyName("effect")]
    public required RunwayAssignmentEffect Effect { get; init; }

    [JsonPropertyName("applies")]
    public required AircraftPredicate Applies { get; init; }

    [JsonPropertyName("source")]
    public required string Source { get; init; }
}

/// <summary>Which aircraft a rule applies to; every stated field must match.</summary>
public sealed class AircraftPredicate
{
    [JsonPropertyName("category")]
    public AircraftCategory? Category { get; init; }

    [JsonPropertyName("sopClass")]
    public SopAircraftClass? SopClass { get; init; }

    [JsonPropertyName("mtowOverLb")]
    public double? MtowOverLb { get; init; }

    [JsonPropertyName("engineCount")]
    public int? EngineCount { get; init; }

    public bool IsEmpty => (Category is null) && (SopClass is null) && (MtowOverLb is null) && (EngineCount is null);
}

public enum RunwayAssignmentEffect
{
    Exclude,
}

/// <summary>
/// The P / T / J aircraft classes the ZOA-area SOPs define (NCT SOP 1-7): prop ≤ 179 kt, turboprop ≥ 180 kt, jet or
/// four-engine turboprop.
/// </summary>
public enum SopAircraftClass
{
    P,
    T,
    J,
}

/// <summary>Strict JSON for knowledge files: unknown properties and unknown enum values are errors, not silent skips.</summary>
public static class FacilityOpsJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}

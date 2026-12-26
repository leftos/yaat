using Yaat.Sim.Data;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>A departure position a Local transfers to: the callsign the CT names, and which source picked it.</summary>
/// <param name="Callsign">The position's callsign, as the CT names it.</param>
/// <param name="Source">Which step of the lookup found it, for the decision log.</param>
public sealed record DepartureTarget(string Callsign, string Source);

/// <summary>
/// The departure-control position a departure off a tower-cab airport is transferred to, AI, student or unstaffed alike.
/// No config says which position works a runway's departures, so the first found of: the aircraft's radar track owner;
/// the scenario's auto-track position for the airport; the solo student's radar position when the student works approach
/// at the airport (whatever AI positions the pilot-contact roster also holds); an active AI Approach position
/// covering it; the ARTCC catalog's first Approach position covering it by callsign. Tower-cab positions (TWR, GND, DEL)
/// never count. Null when none is found.
/// </summary>
public sealed class DeparturePosition
{
    private readonly Dictionary<string, string?> _catalogByAirport = new(StringComparer.OrdinalIgnoreCase);

    public DepartureTarget? Resolve(AiRuleScope scope, AircraftState aircraft, string airport)
    {
        if (RadarOwner(aircraft) is { } owner)
        {
            return new DepartureTarget(owner, "radar track owner");
        }

        if (AutoTrackPosition(scope, airport) is { } autoTrack)
        {
            return new DepartureTarget(autoTrack, "scenario auto-track position");
        }

        if (StudentRadarPosition(scope, airport) is { } student)
        {
            return new DepartureTarget(student, "student's radar position");
        }

        if (ActiveAiApproach(scope, airport) is { } ai)
        {
            return new DepartureTarget(ai, "active AI approach");
        }

        return (CatalogApproach(scope, airport) is { } catalog) ? new DepartureTarget(catalog, "catalog approach") : null;
    }

    /// <summary>Forgets the per-airport catalog lookup (after a scenario reload the ARTCC config may differ).</summary>
    public void Reset() => _catalogByAirport.Clear();

    /// <summary>Whether a position callsign names a radar position: anything a tower-cab type (TWR, GND, DEL) does not classify.</summary>
    public static bool IsRadar(string callsign) => AtcPositionTypeClassifier.Classify(callsign) is not ("TWR" or "GND");

    private static string? RadarOwner(AircraftState aircraft) =>
        ((aircraft.Track.Owner is { IsNasPosition: true } owner) && IsRadar(owner.Callsign)) ? owner.Callsign : null;

    private static string? AutoTrackPosition(AiRuleScope scope, string airport) =>
        scope
            .Tick.Scenario.AtcPositions.FirstOrDefault(p =>
                IsRadar(p.Owner.Callsign) && p.Source.AutoTrackAirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, airport))
            )
            ?.Owner.Callsign;

    private static string? ActiveAiApproach(AiRuleScope scope, string airport) =>
        scope.Tick.Staffing.ActivePositions.FirstOrDefault(p => (p.Role == ControlRole.Approach) && Covers(p, airport))?.Callsign;

    /// <summary>
    /// The solo student's position when it is a radar position that works approach at the airport: with no worked range the
    /// student works every type, as the pilot-contact roster's student step reads it.
    /// </summary>
    private static string? StudentRadarPosition(AiRuleScope scope, string airport)
    {
        Simulation.SimScenarioState scenario = scope.Tick.Scenario;
        if (!scenario.SoloTrainingMode || (scenario.StudentPosition is not { } student) || !IsRadar(student.Callsign))
        {
            return null;
        }

        StudentWorkedRange? range = scenario.PilotContacts.StudentRange;
        bool worksApproach = (range is null) || ((AtcPositionLevels.LevelOfType("APP") is { } level) && range.Works(level, airport));
        return worksApproach ? student.Callsign : null;
    }

    private string? CatalogApproach(AiRuleScope scope, string airport)
    {
        if (_catalogByAirport.TryGetValue(airport, out string? cached))
        {
            return cached;
        }

        string? callsign = null;
        if ((scope.Tick.Scenario.ArtccConfig is { } config) && AiPositionResolver.IsTowered(config, airport))
        {
            IReadOnlyDictionary<string, ControlRole> overrides =
                scope.Tick.Scenario.ControllerAi?.RoleOverrides ?? new Dictionary<string, ControlRole>(StringComparer.Ordinal);
            callsign = AiPositionResolver
                .Catalog(config, airport, overrides)
                .Where(p => (p.Role == ControlRole.Approach) && Covers(p, airport) && IsRadar(p.Callsign))
                .Select(p => p.Callsign)
                .Order(StringComparer.Ordinal)
                .FirstOrDefault();
        }

        _catalogByAirport[airport] = callsign;
        return callsign;
    }

    private static bool Covers(AiPositionConfig position, string airport) =>
        position.AirportIds.Any(id => NavigationDatabase.AirportIdsMatch(id, airport));
}

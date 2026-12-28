using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>Builds the picture the controller core decides from, sorted as the core requires whatever order the tick lists its traffic in.</summary>
internal static class PictureBuilder
{
    /// <summary>
    /// The ICAO designators of the military turboprops and turbojets other than transport and cargo types (7110.65 §3-9-3.b.2):
    /// the fighters, attack aircraft, bombers and jet or turboprop trainers.
    /// </summary>
    private static readonly HashSet<string> MilitaryTurbojetAndTurbopropTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "A10",
        "AJET",
        "B1",
        "B2",
        "B52",
        "BT7",
        "E2",
        "EUFI",
        "F117",
        "F14",
        "F15",
        "F16",
        "F18",
        "F18H",
        "F18S",
        "F22",
        "F35",
        "F4",
        "F5",
        "HAR",
        "HAWK",
        "L39",
        "M346",
        "MG29",
        "MIR2",
        "P3",
        "RFAL",
        "SB39",
        "SU27",
        "T38",
        "TEX2",
        "TOR",
        "U2",
    };

    /// <summary>The tick's traffic and its active AI tower-cab positions.</summary>
    /// <param name="scope">The rule scope of the tick.</param>
    /// <param name="nextPositions">Finds the position that works a departure next.</param>
    /// <returns>The picture.</returns>
    public static TrafficPicture Build(AiRuleScope scope, DeparturePosition nextPositions)
    {
        List<AircraftPicture> traffic =
        [
            .. scope
                .Tick.Snapshot.OrderBy(aircraft => aircraft.Callsign, StringComparer.Ordinal)
                .Select(aircraft => AircraftOf(scope, aircraft, nextPositions)),
        ];
        return new TrafficPicture
        {
            NowSeconds = scope.Now,
            Aircraft = traffic,
            Positions =
            [
                .. scope
                    .Tick.Staffing.ActivePositions.Where(position => CabRolesOf(position.Role) != CabRoles.None)
                    .OrderBy(position => position.PositionId, StringComparer.Ordinal)
                    .Select(PositionOf),
            ],
            Fields =
            [
                .. traffic
                    .Select(aircraft => aircraft.FieldId)
                    .OfType<string>()
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(field => new FieldPicture(field, CabStaffing.TowerCallsign(scope, field))),
            ],
        };
    }

    /// <summary>What kind of aircraft and flight it is.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Its kind.</returns>
    public static AircraftKind KindOf(AircraftState aircraft) =>
        new(
            IsIfr: string.Equals(aircraft.FlightPlan.FlightRules, "IFR", StringComparison.OrdinalIgnoreCase),
            IsHelicopter: AircraftCategorization.Categorize(aircraft.AircraftType) == AircraftCategory.Helicopter,
            IsMilitaryTurbine: MilitaryTurbojetAndTurbopropTypes.Contains(aircraft.AircraftType)
        );

    private static AircraftPicture AircraftOf(AiRuleScope scope, AircraftState aircraft, DeparturePosition nextPositions) =>
        new()
        {
            Id = aircraft.Callsign,
            Kind = KindOf(aircraft),
            Departing = DepartureRows.RowFor(scope, aircraft, nextPositions),
            FieldId = FieldOf(aircraft),
            ResponsiblePositionId = scope.Tick.View.ResponsiblePosition(aircraft)?.PositionId,
            Place = RouteRows.PlaceOf(aircraft),
            Route = aircraft.IsOnGround ? RouteRows.RouteOf(aircraft, scope.Tick.LayoutFor(aircraft)) : null,
        };

    private static string? FieldOf(AircraftState aircraft) =>
        (aircraft.IsOnGround && (PilotContactRoster.SurfaceAirportOf(aircraft) is { } airport)) ? NavigationDatabase.NormalizeAirport(airport) : null;

    private static PositionPicture PositionOf(AiPositionConfig position) =>
        new(
            position.PositionId,
            CabRolesOf(position.Role),
            StaffedBy.Ai,
            [.. position.AirportIds.Where(id => !string.IsNullOrEmpty(id)).Select(NavigationDatabase.NormalizeAirport)]
        );

    private static CabRoles CabRolesOf(ControlRole role) =>
        role switch
        {
            ControlRole.Ground => CabRoles.Ground,
            ControlRole.Local => CabRoles.Local,
            _ => CabRoles.None,
        };
}

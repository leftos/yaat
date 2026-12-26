using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// Where a strip goes without a command: the scenario's spawn placement, else YAAT's default for the student's position
/// type (Tower: the first own "Ground" bay; Ground, Center and unknown: the departure printer; Approach: the position's
/// bay on the takeoff roll), and the arrival printer for an arrival. The engine's print paths
/// (<c>PrintSpawnStrip</c>, <c>TickAutoApproachDepartureStrips</c>, <c>TickAutoArrivalStrips</c>) and the Scenario
/// Editor both call these, so the editor says what the session does. These defaults are simulator behaviour, not FAA
/// procedure.
/// </summary>
public static class StripSpawnDefault
{
    /// <summary>The slowest ground speed, in knots, at which an arrival's ETA is computed and its strip can print.</summary>
    public const double ArrivalMinGroundSpeedKts = 30.0;

    private const string GroundBayPrefix = "Ground";

    private static readonly ILogger Log = SimLog.CreateLogger("StripSpawnDefault");

    /// <summary>
    /// Where a scenario aircraft's strip goes: a departure from the primary airport takes its spawn placement, else the
    /// default; an arrival to it the arrival printer (a spawn placement never applies to it); any other aircraft, an
    /// aircraft the loader drops included, none.
    /// </summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <param name="assignment">Its spawn placement, or null.</param>
    /// <returns>The target.</returns>
    public static StripSpawnTarget Resolve(StripCheckInputs inputs, ScenarioAircraft aircraft, ScenarioStripBayAssignment? assignment)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(aircraft);
        StripSpawnTarget target =
            !ScenarioLoader.WillLoad(aircraft) ? StripSpawnTarget.None
            : IsDepartureScenarioAircraft(aircraft, inputs.PrimaryAirportId)
                ? (ResolveConfigured(inputs, assignment) ?? ResolveDepartureDefault(inputs, aircraft))
            : StripCommandText.IsArrival(aircraft, inputs.PrimaryAirportId) ? ResolveArrival(inputs)
            : StripSpawnTarget.None;
        Log.StripSpawnTargetOf(aircraft.AircraftId, target.Kind);

        return target;
    }

    /// <summary>
    /// True when a scenario aircraft gets a departure strip, by <see cref="IsDepartureStripAircraft"/> over the state it
    /// spawns with. Pattern traffic (filed from and to the primary airport) is a departure-strip aircraft.
    /// </summary>
    /// <param name="aircraft">The scenario aircraft.</param>
    /// <param name="primaryAirportId">The scenario's primary airport.</param>
    /// <returns>Whether it is a departure-strip aircraft.</returns>
    public static bool IsDepartureScenarioAircraft(ScenarioAircraft aircraft, string? primaryAirportId)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        AircraftState state = ScenarioLoader.CreateBaseState(aircraft, primaryAirportId, primaryApproach: null);
        return IsDepartureStripAircraft(state, primaryAirportId);
    }

    /// <summary>True when the aircraft gets a departure strip: no live-traffic shadow, filed out of the primary airport.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="primaryAirportId">The scenario's primary airport.</param>
    /// <returns>Whether it is a departure-strip aircraft.</returns>
    public static bool IsDepartureStripAircraft(AircraftState aircraft, string? primaryAirportId)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        return (!aircraft.IsShadow) && NavigationDatabase.AirportIdsMatch(aircraft.FlightPlan.Departure, primaryAirportId);
    }

    /// <summary>
    /// The configured spawn placement's bay, when the student can target it (the facility id is not read, only the bay
    /// id), with the rack clamped to the bay's racks; null when there is none or the bay does not resolve.
    /// </summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <param name="assignment">The aircraft's spawn placement, or null.</param>
    /// <returns>The configured target, or null.</returns>
    public static StripSpawnTarget? ResolveConfigured(StripCheckInputs inputs, ScenarioStripBayAssignment? assignment)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if ((assignment is null) || (inputs.Config?.GetAccessibleStripBayById(inputs.StudentCallsign, assignment.BayId) is not { } bay))
        {
            return null;
        }

        int rack = Math.Clamp(assignment.Rack, 0, Math.Max(0, bay.Bay.NumberOfRacks - 1));
        return InBay(StripSpawnTargetKind.Bay, bay, rack, isConfigured: true);
    }

    /// <summary>YAAT's default for a departure strip with no spawn placement, by the student's position type.</summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <returns>The default target.</returns>
    public static StripSpawnTarget ResolveDefault(StripCheckInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.StudentPositionType is "APP")
        {
            return ResolveTakeoffRoll(inputs) ?? StripSpawnTarget.None;
        }

        if ((inputs.Config is null) || (OwnBay(inputs) is null))
        {
            return StripSpawnTarget.None;
        }

        if (TowerGroundBay(inputs) is { } ground)
        {
            return InBay(StripSpawnTargetKind.Bay, ground, 0, isConfigured: false);
        }

        (string facilityId, bool showDestination) = DeparturePrintOwner(inputs);
        return new StripSpawnTarget(StripSpawnTargetKind.DeparturePrinter, null, 0, facilityId, showDestination);
    }

    /// <summary>
    /// The facility an auto-printed departure strip belongs to, and that facility's
    /// <c>displayDestinationAirportIds</c> flag: a tower student's Ground bay owns them (the same rule as
    /// <see cref="ResolveDefault"/>, which places the strip in that bay), else the student's first own bay's owner;
    /// empty and false without a config, a student position or an own bay. The spawn default and the amendment reprint
    /// both read it, so a printed strip's printer owner is worked out in one place.
    /// </summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <returns>The facility id and that facility's destination-in-field-8 flag.</returns>
    internal static (string FacilityId, bool ShowDestination) DeparturePrintOwner(StripCheckInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return ((TowerGroundBay(inputs) ?? OwnBay(inputs)) is { } bay) ? (bay.Owner.Id, ShowDestination(bay)) : ("", false);
    }

    /// <summary>
    /// The approach student's takeoff-roll bay: the first own bay whose name starts with the position's name, rack 1;
    /// null for any other student, or when there is no primary airport, position name or such bay.
    /// </summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <returns>The takeoff-roll target, or null.</returns>
    public static StripSpawnTarget? ResolveTakeoffRoll(StripCheckInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (
            (inputs.Config is not { } config)
            || (inputs.StudentPositionType is not "APP")
            || string.IsNullOrEmpty(inputs.PrimaryAirportId)
            || string.IsNullOrEmpty(inputs.StudentCallsign)
            || (config.FindPositionByCallsign(inputs.StudentCallsign, facilityHint: null)?.Name is not { Length: > 0 } name)
        )
        {
            return null;
        }

        return (config.FindFirstOwnBayWithNamePrefix(inputs.StudentCallsign, name) is { } bay)
            ? InBay(StripSpawnTargetKind.TakeoffRollBay, bay, 0, isConfigured: false)
            : null;
    }

    /// <summary>
    /// An arrival's target: the arrival printer for the student's first own bay's facility when that facility enables
    /// arrival strips, <see cref="StripSpawnTargetKind.ArrivalStripsOff"/> when it does not, none without a primary
    /// airport or an own bay.
    /// </summary>
    /// <param name="inputs">The session's strip inputs.</param>
    /// <returns>The arrival target.</returns>
    public static StripSpawnTarget ResolveArrival(StripCheckInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (string.IsNullOrEmpty(inputs.PrimaryAirportId) || (OwnBay(inputs) is not { } ownBay))
        {
            return StripSpawnTarget.None;
        }

        StripSpawnTargetKind kind =
            (ownBay.Owner.FlightStripsConfiguration?.EnableArrivalStrips == true)
                ? StripSpawnTargetKind.ArrivalPrinter
                : StripSpawnTargetKind.ArrivalStripsOff;
        return new StripSpawnTarget(kind, null, 0, ownBay.Owner.Id, ShowDestination(ownBay));
    }

    /// <summary>
    /// True when an arrival this far out at this ground speed is due its strip: at least
    /// <see cref="ArrivalMinGroundSpeedKts"/> and an ETA within <see cref="StripMutations.ArrivalAutoPrintMinutes"/>.
    /// </summary>
    /// <param name="distanceNm">The distance to the airport, in nautical miles.</param>
    /// <param name="groundSpeedKts">The ground speed, in knots.</param>
    /// <param name="etaMinutes">The ETA in minutes; 0 below the minimum ground speed.</param>
    /// <returns>Whether the strip prints now.</returns>
    public static bool IsArrivalPrintDue(double distanceNm, double groundSpeedKts, out double etaMinutes)
    {
        etaMinutes = 0;
        if (groundSpeedKts < ArrivalMinGroundSpeedKts)
        {
            return false;
        }

        etaMinutes = (distanceNm / groundSpeedKts) * 60.0;
        return etaMinutes <= StripMutations.ArrivalAutoPrintMinutes;
    }

    /// <summary>The editor's text for a default target: "YAAT default: {destination}. Set a spawn bay to override."</summary>
    /// <param name="target">The target.</param>
    /// <returns>The text.</returns>
    public static string DefaultText(StripSpawnTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return $"YAAT default: {target.Destination}. Set a spawn bay to override.";
    }

    // A departure's default with no spawn placement. An approach student's strip prints on the takeoff roll, which an
    // airborne spawn never makes, so that aircraft gets no strip.
    private static StripSpawnTarget ResolveDepartureDefault(StripCheckInputs inputs, ScenarioAircraft aircraft)
    {
        if ((inputs.StudentPositionType is "APP") && ScenarioLoader.IsAirborneSpawn(aircraft, inputs.PrimaryAirportId))
        {
            return StripSpawnTarget.None;
        }

        return ResolveDefault(inputs);
    }

    // The tower student's Ground-prefixed own bay, whose owner owns an auto-printed departure strip's printer.
    private static AccessibleBay? TowerGroundBay(StripCheckInputs inputs) =>
        ((inputs.Config is { } config) && (inputs.StudentPositionType is "TWR"))
            ? config.FindFirstOwnBayWithNamePrefix(inputs.StudentCallsign, GroundBayPrefix)
            : null;

    // The student's first accessible own (non-external) bay, the facility auto-printed strips belong to.
    private static AccessibleBay? OwnBay(StripCheckInputs inputs) =>
        ((inputs.Config is not { } config) || string.IsNullOrEmpty(inputs.StudentCallsign))
            ? null
            : config.GetAllAccessibleStripBays(inputs.StudentCallsign).FirstOrDefault(b => !b.IsExternal);

    // A bay target: the flag and the facility are the bay owner's.
    private static StripSpawnTarget InBay(StripSpawnTargetKind kind, AccessibleBay bay, int rack, bool isConfigured) =>
        new(kind, bay, rack, bay.Owner.Id, ShowDestination(bay), isConfigured);

    private static bool ShowDestination(AccessibleBay bay) => bay.Owner.FlightStripsConfiguration?.DisplayDestinationAirportIds ?? false;
}

internal static partial class StripSpawnDefaultLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Strip spawn target of {Callsign}: {Kind}")]
    internal static partial void StripSpawnTargetOf(this ILogger logger, string callsign, StripSpawnTargetKind kind);
}

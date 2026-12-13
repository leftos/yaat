namespace Yaat.Sim.Commands;

/// <summary>
/// The altitude a <c>HOLDP</c>'s standard leg (1 minute at or below 14,000 ft, 1½ above) is judged at: the altitude the aircraft
/// will hold at. The last altitude assignment in the hold's own block (<see cref="CommandDispatcher.AssignedAltitudeOf"/>: a CM,
/// a DM, a forced altitude or an expedite to an altitude; not a PA), else the assigned altitude,
/// else the present one; crossing restrictions are not read. The dispatched hold
/// (<see cref="NavigationCommandHandler.DispatchHoldingPattern"/>) and the queued hold's dashed racetrack
/// (<see cref="NavRouteOverlayProjector"/>) both read it, so the flown leg and the drawn one agree.
/// </summary>
internal static class HoldLegAltitude
{
    /// <summary>The altitude a hold in a block of <paramref name="blockCommands"/> is held at.</summary>
    internal static double HeldAtFt(AircraftState aircraft, IEnumerable<ParsedCommand> blockCommands) =>
        HeldAtFt(aircraft, LastAssignedFt(blockCommands));

    /// <summary>
    /// The altitude a hold is held at, given <paramref name="blockAltitudeFt"/>, the last altitude its block assigns
    /// (<see cref="LastAssignedFt"/>), or null when the block assigns none.
    /// </summary>
    internal static double HeldAtFt(AircraftState aircraft, int? blockAltitudeFt) =>
        blockAltitudeFt ?? aircraft.Targets.AssignedAltitude ?? aircraft.Altitude;

    /// <summary>
    /// The altitude the last altitude assignment among <paramref name="commands"/> assigns
    /// (<see cref="CommandDispatcher.AssignedAltitudeOf"/>), or null.
    /// </summary>
    internal static int? LastAssignedFt(IEnumerable<ParsedCommand> commands) =>
        commands.Select(CommandDispatcher.AssignedAltitudeOf).LastOrDefault(altitude => altitude is not null);
}

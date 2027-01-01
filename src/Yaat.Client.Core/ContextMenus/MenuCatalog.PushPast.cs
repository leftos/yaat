using Avalonia.Controls;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Client.ContextMenus;

/// <summary>The catalog's tug moves to a right-clicked point, and back past a point behind a stopped aircraft.</summary>
public static partial class MenuCatalog
{
    /// <summary>
    /// Push back past…, for an aircraft on a taxiway (<see cref="CanPushBackPast"/>, <see cref="IMenuHost.StandsOnPushTaxiway"/>):
    /// the points behind it once it stands still, grayed with what it needs while it rolls.
    /// </summary>
    private static MenuCatalogEntry PushPastEntry =>
        HostLeaf(MenuIds.GroundPushPast, "Push back past…", (ac, _) => CanPushBackPast(ac), BuildPushPast);

    /// <summary>Push back past the right-clicked taxi node, for an aircraft stopped ahead of it on its taxiway.</summary>
    private static MenuCatalogEntry PointPushPastEntry =>
        PointEntry(MenuIds.PointPushPast, "Push back past here", AtNodeStoppedOnTaxiway, BuildPointPushPast);

    /// <summary>Push to the right-clicked named stand or spot.</summary>
    private static MenuCatalogEntry PointPushToEntry => PointEntry(MenuIds.PointPushTo, "Push to", AtNodePushable, BuildPointPushTo);

    /// <summary>
    /// Whether the aircraft is one the user commands, no helicopter, and off its stand. Which phases <c>PUSHP</c> starts from is
    /// the host's to answer (<see cref="IMenuHost.StandsOnPushTaxiway"/>, <see cref="IMenuHost.GetPushPastAt"/>).
    /// </summary>
    private static bool CanPushBackPast(IMenuAircraft? ac) =>
        AircraftCommandApplicability.IsControllable(ac)
        && !AircraftCommandApplicability.IsHelicopter(ac)
        && !AircraftCommandApplicability.IsOnItsStand(ac);

    private static bool IsRolling(IMenuAircraft aircraft) => aircraft.GroundSpeedKnots > TugReleasePhase.AtRestKts;

    private static MenuItem? BuildPushPast(string label, IMenuAircraft? aircraft, MenuContext context, IMenuHost host)
    {
        if ((aircraft is null) || !host.StandsOnPushTaxiway(context.Callsign))
        {
            return null;
        }

        return IsRolling(aircraft) ? PushPastSubmenu.BuildRolling(label) : PushPastSubmenu.Build(label, context, host);
    }

    private static bool AtNodeStoppedOnTaxiway(IMenuAircraft? aircraft, MenuContext context) =>
        (context.Click.Point?.Node is not null) && CanPushBackPast(aircraft) && (aircraft is { } ac) && !IsRolling(ac);

    /// <summary>
    /// The host's one row for the node, which draws its tow while pointed at or focused; null when it is no point to push back past
    /// from here.
    /// </summary>
    private static MenuItem? BuildPointPushPast(IMenuAircraft aircraft, MenuPoint point, MenuContext context, IMenuHost host)
    {
        if ((point.Node is not { } node) || (host.GetPushPastAt(context.Callsign, node).Rows is not [{ } row, ..]))
        {
            return null;
        }

        MenuItem item = BuildSend("Push back past here", row.Command, context, host);
        new PushPastTow(context.Callsign, host).Follow(item, row);
        return item;
    }

    /// <summary>A click on a named stand or spot with an aircraft that can push back, which Push to sends there.</summary>
    private static bool AtNodePushable(IMenuAircraft? aircraft, MenuContext context) =>
        (context.Click.Point?.Node is { Type: "Parking" or "Spot", Name: not null }) && AircraftCommandApplicability.CanPushBack(aircraft);

    /// <summary>
    /// Push to the clicked named spot (<c>PUSH $SPOT</c>) or stand (<c>PUSH @STAND</c>); null when the tug cannot reach it
    /// (<see cref="IMenuHost.CanTugReach"/>).
    /// </summary>
    private static MenuItem? BuildPointPushTo(IMenuAircraft aircraft, MenuPoint point, MenuContext context, IMenuHost host) =>
        (point.Node is { Type: "Parking" or "Spot", Name: { } name } node) && host.CanTugReach(context.Callsign, node)
            ? BuildSend($"Push to {name}", $"PUSH {((node.Type == "Spot") ? '$' : '@')}{name}", context, host)
            : null;
}

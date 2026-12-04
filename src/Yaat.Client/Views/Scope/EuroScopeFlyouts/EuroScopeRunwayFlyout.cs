using Avalonia.Controls;
using Avalonia.Media;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Client.Views.Scope.EuroScopeFlyouts;

/// <summary>
/// Assigned runway picker. Lists every runway end at the relevant airport (departure when
/// on the ground, destination when airborne) sorted numerically. Selection dispatches
/// RWY &lt;designator&gt;.
/// </summary>
internal static class EuroScopeRunwayFlyout
{
    public static ContextMenu Build(AircraftModel aircraft, IMenuHost host)
    {
        string initials = host.Session.Initials;
        var menu = new ContextMenu();
        ThemePin.RadarMenu(menu);
        FlyoutAppearance.ApplyFontSize(menu);
        menu.Items.Add(
            new MenuItem
            {
                Header = $"Runway — {aircraft.Callsign}",
                IsEnabled = false,
                FontWeight = FontWeight.Bold,
            }
        );
        if (!string.IsNullOrEmpty(aircraft.AssignedRunway))
        {
            menu.Items.Add(
                new MenuItem
                {
                    Header = $"Currently assigned: {RunwayIdentifier.ToDisplayDesignator(aircraft.AssignedRunway)}",
                    IsEnabled = false,
                    FontStyle = FontStyle.Italic,
                }
            );
        }
        menu.Items.Add(new Separator());

        var clear = new MenuItem { Header = "Clear assigned runway" };
        clear.Click += async (_, _) => await host.SendAsync(aircraft.Callsign, "RWY", initials);
        menu.Items.Add(clear);

        string airport = AirportFor(aircraft);
        if (!string.IsNullOrEmpty(airport))
        {
            List<string> ends = CollectRunwayEnds(airport);
            if (ends.Count > 0)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(
                    new MenuItem
                    {
                        Header = $"{airport} runways ({(aircraft.IsOnGround ? "departure" : "approach")})",
                        IsEnabled = false,
                        FontStyle = FontStyle.Italic,
                    }
                );
                foreach (string end in ends)
                {
                    string designator = end;
                    string display = RunwayIdentifier.ToDisplayDesignator(designator);
                    string label = string.Equals(aircraft.AssignedRunway, designator, System.StringComparison.OrdinalIgnoreCase)
                        ? $"▶ {display}"
                        : display;
                    var item = new MenuItem { Header = label };
                    item.Click += async (_, _) => await host.SendAsync(aircraft.Callsign, $"RWY {designator}", initials);
                    menu.Items.Add(item);
                }
            }
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(
            new MenuItem
            {
                Header = "(For other airports: type 'RWY 28L' in the command bar)",
                IsEnabled = false,
                FontStyle = FontStyle.Italic,
            }
        );
        return menu;
    }

    // Pick the relevant airport: on-ground aircraft want a departure runway, airborne aircraft
    // want an approach runway. Fall back to the other if the primary is empty.
    private static string AirportFor(AircraftModel aircraft)
    {
        string primary = aircraft.IsOnGround ? aircraft.Departure : aircraft.Destination;
        string fallback = aircraft.IsOnGround ? aircraft.Destination : aircraft.Departure;
        return !string.IsNullOrEmpty(primary) ? primary : fallback;
    }

    /// <summary>
    /// Returns the unique runway-end designators for an airport, sorted numerically
    /// (e.g. 01L, 01R, 09, 10, 27R, 28L, 28R). NavigationDatabase returns one RunwayInfo
    /// per physical runway with both ends as End1/End2 — both ends are included.
    /// </summary>
    private static List<string> CollectRunwayEnds(string airport)
    {
        IReadOnlyList<RunwayInfo> runways = NavigationDatabase.Instance.GetRunways(airport);
        var unique = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (RunwayInfo r in runways)
        {
            if (!string.IsNullOrEmpty(r.Id.End1))
            {
                unique.Add(r.Id.End1);
            }
            if (!string.IsNullOrEmpty(r.Id.End2))
            {
                unique.Add(r.Id.End2);
            }
        }
        return [.. unique.OrderBy(d => d, RunwayDesignatorComparer.Instance)];
    }
}

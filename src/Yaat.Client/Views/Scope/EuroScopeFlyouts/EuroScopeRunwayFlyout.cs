using Avalonia.Controls;
using Avalonia.Media;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;
using Yaat.Sim.Data.Airport;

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
            IReadOnlyList<string> ends = RunwayDesignators.EndsAt(airport);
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
                Header = "(For another airport, type RWY 28L in the command input)",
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
}

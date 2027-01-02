using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.ContextMenus;

/// <summary>The catalog's pattern entries: enter left or right downwind, left or right base, and make straight-in.</summary>
public static partial class MenuCatalog
{
    /// <summary>
    /// A pattern entry: the flyout over the runway ends of its airport (<see cref="PatternRunwayChoices.AirportOf"/>;
    /// <see cref="BuildPatternRunwayFlyout"/>), an assigned runway among them; without runway ends there, a leaf naming the
    /// assigned runway that sends the verb for it as assigned; with neither, disabled with the reason beside its label and its
    /// strip button inert.
    /// </summary>
    private static MenuCatalogEntry PatternEntry(string id, Func<IMenuAircraft?, MenuContext, bool> isApplicable) =>
        new(id, PatternEntrySpec(id).Label, MenuFlightRules.Both, isApplicable, (ac, context, host) => BuildPatternEntry(id, ac, context, host));

    private static MenuItem BuildPatternEntry(string id, IMenuAircraft? aircraft, MenuContext context, IMenuHost host)
    {
        (string label, string command) = PatternEntrySpec(id);
        if (BuildPatternRunwayFlyout(id, label, aircraft, context, host) is { } flyout)
        {
            return flyout;
        }

        string? airport = PatternRunwayChoices.AirportOf(aircraft, context.Session.PrimaryAirportId);
        if ((aircraft is not null) && (PatternRunwayChoices.AssignedRunwayOf(aircraft) is { Length: > 0 } runway))
        {
            string send = $"{PatternEntryVerb(command, aircraft, airport)} {runway}";
            return BuildSend($"{label} {RunwayIdentifier.ToDisplayDesignator(runway)}", send, context, host);
        }

        return Unavailable(label, (airport is not null) ? NoRunwayDataReason(airport) : NoAirportReason);
    }

    /// <summary>
    /// What a pattern entry sends before the runway: <paramref name="command"/> alone for an aircraft with a destination. Without
    /// one, <c>APT</c> goes in front (<c>APT KOAK, ERD</c>), which makes <paramref name="airport"/> the destination, so the
    /// simulation finds the runway at the airport the row was offered for.
    /// </summary>
    private static string PatternEntryVerb(string command, IMenuAircraft aircraft, string? airport) =>
        (airport is null) || !string.IsNullOrEmpty(aircraft.Destination) ? command : $"APT {airport}, {command}";

    /// <summary>
    /// A submenu labelled <paramref name="label"/>, which names the airport when it is not the aircraft's own destination, over
    /// every runway end at that airport
    /// (<see cref="PatternRunwayChoices.For"/>): the room's arrival or both-way active ends, a separator, then the rest,
    /// the ends too short for the physical type (<see cref="IMenuAircraft.BaseAircraftType"/>) last in each group, dimmed
    /// with a "short" note and still clickable. Each row draws the entry's glyph turned to the end
    /// (<see cref="PatternRunwayChoices.Glyph"/>) and sends entry <paramref name="id"/>'s command for it. The aircraft's
    /// assigned runway row, when it has one here, takes the focus as the submenu or the strip's flyout opens, so Enter sends
    /// that row's command. Null when there is no airport or the navigation data has no runways there.
    /// </summary>
    private static MenuItem? BuildPatternRunwayFlyout(string id, string label, IMenuAircraft? aircraft, MenuContext context, IMenuHost host)
    {
        if ((aircraft is null) || (PatternRunwayChoices.AirportOf(aircraft, context.Session.PrimaryAirportId) is not { } airport))
        {
            return null;
        }

        IReadOnlyList<PatternRunwayChoice> choices = host.GetPatternRunwayChoices(airport, aircraft.BaseAircraftType);
        if (choices.Count == 0)
        {
            return null;
        }

        string command = PatternEntryVerb(PatternEntrySpec(id).Command, aircraft, airport);
        var flyout = new MenuItem { Header = string.IsNullOrEmpty(aircraft.Destination) ? $"{label} at {airport}" : label };
        MenuItem? assigned = null;
        for (int i = 0; i < choices.Count; i++)
        {
            if ((i > 0) && choices[i - 1].IsActive && !choices[i].IsActive)
            {
                flyout.Items.Add(new Separator());
            }

            MenuItem row = BuildPatternRunwayRow(id, command, choices[i], context, host);
            flyout.Items.Add(row);
            if (IsAssignedRunway(aircraft, choices[i]))
            {
                assigned = row;
            }
        }

        if (assigned is not null)
        {
            QuickCommandStrip.FollowInFlyout(flyout, new AssignedRunwayFocus((MenuItem)assigned));
            flyout.SubmenuOpened += (_, _) =>
                Dispatcher.UIThread.Post(
                    () =>
                    {
                        if (flyout.IsSubMenuOpen)
                        {
                            assigned.Focus(NavigationMethod.Directional);
                        }
                    },
                    DispatcherPriority.Loaded
                );
        }

        return flyout;
    }

    /// <summary>
    /// Focuses the assigned runway's row when the quick-command strip opens the entry's flyout, where the submenu
    /// (<see cref="MenuItem.IsSubMenuOpen"/>) never opens, unless the flyout closed before the focus ran.
    /// </summary>
    private sealed class AssignedRunwayFocus(MenuItem row) : IStripFlyoutContent
    {
        private bool _open;

        public void Opened(ItemCollection items, Action close)
        {
            _open = true;
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (_open)
                    {
                        row.Focus(NavigationMethod.Directional);
                    }
                },
                DispatcherPriority.Loaded
            );
        }

        public void PointerInside(bool inside) { }

        public void Closed() => _open = false;
    }

    /// <summary>Whether <paramref name="choice"/> is the runway <paramref name="aircraft"/> is assigned.</summary>
    private static bool IsAssignedRunway(IMenuAircraft aircraft, PatternRunwayChoice choice) =>
        (PatternRunwayChoices.AssignedRunwayOf(aircraft) is { Length: > 0 } assigned)
        && string.Equals(RunwayIdentifier.ToDisplayDesignator(assigned), choice.Designator, StringComparison.OrdinalIgnoreCase);

    private static MenuItem BuildPatternRunwayRow(string id, string command, PatternRunwayChoice choice, MenuContext context, IMenuHost host)
    {
        string send = $"{command} {choice.Designator}";
        var row = new MenuGlyphRow
        {
            Glyph = PatternRunwayChoices.Glyph(id, choice.End),
            Label = $"Runway {choice.Designator}",
            Note = choice.IsLandable ? null : "short",
            IsDimmed = !choice.IsLandable,
            Command = send,
        };
        return BuildTemplatedSend(row, MenuGlyphRowTemplate.Instance, send, context, host);
    }
}

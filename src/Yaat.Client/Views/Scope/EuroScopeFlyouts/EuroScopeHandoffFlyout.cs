using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;

namespace Yaat.Client.Views.Scope.EuroScopeFlyouts;

/// <summary>
/// Handoff text-entry popup. Focused TextBox accepts a position alias (Enter to dispatch
/// HO &lt;position&gt;, Esc to cancel). Includes an "Accept handoff" action button when an
/// inbound handoff is pending.
/// </summary>
internal static class EuroScopeHandoffFlyout
{
    public static Popup Build(Control anchor, AircraftModel aircraft, IMenuHost host)
    {
        string initials = host.Session.Initials;
        string? subtitle = string.IsNullOrEmpty(aircraft.HandoffDisplay) ? null : $"Pending: {aircraft.HandoffDisplay}";

        var actions = new List<(string Label, Func<Task> Action)>();
        if (!string.IsNullOrEmpty(aircraft.HandoffDisplay))
        {
            actions.Add(("Accept handoff", () => host.SendAsync(aircraft.Callsign, "ACCEPT", initials)));
        }

        Popup popup = TextEntryPopup.Build(
            anchor,
            title: $"Handoff — {aircraft.Callsign}",
            subtitle: subtitle,
            initialText: "",
            watermark: "TCP, sector or callsign",
            presets: [],
            extraActions: actions,
            showClear: true,
            onSubmit: async value =>
            {
                string trimmed = value.Trim();
                if (trimmed.Length == 0)
                {
                    return;
                }
                await host.SendAsync(aircraft.Callsign, $"HO {trimmed}", initials);
            }
        );
        ThemePin.RadarMenu(popup);
        return popup;
    }
}

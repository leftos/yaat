using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Theming;

namespace Yaat.Client.Views.Scope.EuroScopeFlyouts;

/// <summary>
/// Scratchpad text-entry popup. Focused TextBox pre-filled with the current value;
/// Enter submits, Esc cancels, click-outside dismisses. Below the input are
/// EuroScope-convention preset buttons (CLEA / NOTC / ST-UP / PUSH / TAXI / DEPA -- see
/// docs/euroscope/flight-data.md).
/// </summary>
internal static class EuroScopeScratchpadFlyout
{
    private static readonly (string Label, string Value)[] Presets =
    [
        ("CLEA", "CLEA"),
        ("NOTC", "NOTC"),
        ("ST-UP", "ST-UP"),
        ("PUSH", "PUSH"),
        ("TAXI", "TAXI"),
        ("DEPA", "DEPA"),
    ];

    public static Popup Build(Control anchor, AircraftModel aircraft, IMenuHost host, int slot)
    {
        string initials = host.Session.Initials;
        string verb = slot == 2 ? "SP2" : "SP1";
        string? current = slot == 2 ? aircraft.Scratchpad2 : aircraft.Scratchpad1;
        string? subtitle = string.IsNullOrEmpty(current) ? null : $"Current: \"{current}\"";

        Popup popup = TextEntryPopup.Build(
            anchor,
            title: $"Scratchpad {slot} — {aircraft.Callsign}",
            subtitle: subtitle,
            initialText: current ?? "",
            watermark: $"Scratchpad {slot}",
            presets: Presets,
            extraActions: [],
            showClear: true,
            onSubmit: async value =>
            {
                string trimmed = value.Trim();
                string command = trimmed.Length == 0 ? verb : $"{verb} {trimmed}";
                await host.SendAsync(aircraft.Callsign, command, initials);
            }
        );
        ThemePin.RadarMenu(popup);
        return popup;
    }
}

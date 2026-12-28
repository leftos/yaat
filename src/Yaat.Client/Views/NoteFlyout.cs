using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Yaat.Sim;

namespace Yaat.Client.Views;

/// <summary>
/// Instructor-note text-entry popup. Focused TextBox pre-filled with the current note;
/// Enter submits, Esc cancels, the Clear button (and a bare submit) clears the note,
/// click-outside dismisses. No presets — notes are free-form. View-model-agnostic: the
/// caller supplies the command sink so every view's menu host can open it.
/// </summary>
internal static class NoteFlyout
{
    /// <summary>Builds the note popup. <paramref name="sendCommand"/> receives the full canonical command.</summary>
    public static Popup Build(Control anchor, string callsign, string currentNote, Func<string, Task> sendCommand)
    {
        string? subtitle = string.IsNullOrEmpty(currentNote) ? null : $"Current: \"{currentNote}\"";

        return TextEntryPopup.Build(
            anchor,
            title: $"Note — {callsign}",
            subtitle: subtitle,
            initialText: currentNote,
            watermark: $"Note (max {AircraftState.MaxNoteLength})",
            presets: [],
            extraActions: [],
            showClear: true,
            onSubmit: async value =>
            {
                string trimmed = value.Trim();
                string command = trimmed.Length == 0 ? "NOTE" : $"NOTE {trimmed}";
                await sendCommand(command);
            }
        );
    }
}

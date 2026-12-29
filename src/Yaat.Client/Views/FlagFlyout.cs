using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Yaat.Client.Views;

/// <summary>
/// Flag text-entry popup: a focused, empty TextBox for what to look at, titled with the aircraft and the moment the flag
/// stands at. Enter submits, Esc cancels, click-outside dismisses; an empty note closes the popup and sends nothing.
/// View-model-agnostic: the caller supplies the sink.
/// </summary>
internal static class FlagFlyout
{
    /// <summary>
    /// Builds the flag popup for <paramref name="callsign"/> (null for a flag about no aircraft) at
    /// <paramref name="timeSeconds"/>. <paramref name="sendNote"/> receives the trimmed note.
    /// </summary>
    public static Popup Build(Control anchor, string? callsign, double timeSeconds, Func<string, Task> sendNote)
    {
        string time = TerminalPanelView.FormatElapsed(timeSeconds);

        return TextEntryPopup.Build(
            anchor,
            title: callsign is null ? $"Flag at {time}" : $"Flag — {callsign} at {time}",
            subtitle: null,
            initialText: "",
            watermark: "What to look at",
            presets: [],
            extraActions: [],
            showClear: false,
            onSubmit: async value =>
            {
                string note = value.Trim();
                if (note.Length > 0)
                {
                    await sendNote(note);
                }
            }
        );
    }
}

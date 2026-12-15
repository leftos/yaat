using System.Globalization;
using System.Text;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Pure helpers that convert UI state into canonical strip-command strings for
/// <see cref="ServerConnection.SendCommandAsync"/>. Every user action in the vStrips
/// view — drag/drop, delete, offset toggle, annotation edit, separator or blank
/// creation — funnels through one of these builders so the wire format stays
/// replay-safe and the command pipeline mirrors every other yaat-client surface.
///
/// <para>The canonical wire format uses <b>1-based</b> rack/index values and
/// <b>slash-compound destination specs</b> (<c>facility/bay/rack/index</c>) across every
/// vStrips verb — STRIP, HSC, HSM, SEP, SEPE, SEPD, BLANK, BLANKD, BLANKM. Users think
/// in "rack 1" and "slot 1", not "rack 0" / "slot 0"; callers pass 0-based
/// integers (matching the view-model representation) and the builders add +1 on
/// the wire. The server's canonical parser performs the reverse mapping inside
/// a single <c>TryParseStripDestSpec</c> helper, eliminating the greedy bay
/// matching the older space-separated form required.</para>
///
/// <para>The facility segment is required; omitting trailing parts is valid:
/// <c>facility/bay</c> alone appends to the first rack, <c>facility/bay/rack</c>
/// appends to that rack (first free slot bottom-up), and
/// <c>facility/bay/rack/index</c> targets a specific slot. On
/// STRIP specifically, a null index also emits the shorter form so the server
/// gets the "append to tail" signal — pass <c>index = null</c> to
/// <see cref="BuildStripMove"/> for that.</para>
/// </summary>
public static class VStripsCanonicalBuilder
{
    /// <summary>
    /// Move the currently-selected aircraft's full strip — terminal-shorthand
    /// callsign-keyed form. UI emit sites that know the strip id should call
    /// <see cref="BuildStripMoveById"/> instead so scanned copies (which share
    /// a callsign with the original) round-trip unambiguously.
    /// Pass <paramref name="index"/> <c>null</c> to append to the tail of the
    /// rack (the first-available bottom slot).
    /// </summary>
    public static string BuildStripMove(string facilityId, string bayName, int rack, int? index) =>
        index is int i
            ? $"STRIP {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(i)}"
            : $"STRIP {BaySpec(facilityId, bayName)}/{OneBased(rack)}";

    /// <summary>
    /// Move a specific full strip identified by id (e.g. a scanned copy
    /// <c>STRIP_{callsign}_{shortGuid}</c>). Always emitted by the strips
    /// UI; the server's parser detects the leading <c>STRIP_</c> token and
    /// dispatches against that exact strip rather than synthesizing
    /// <c>STRIP_{dispatchCallsign}</c>.
    /// </summary>
    public static string BuildStripMoveById(string stripId, string facilityId, string bayName, int rack, int? index) =>
        index is int i
            ? $"STRIP {stripId} {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(i)}"
            : $"STRIP {stripId} {BaySpec(facilityId, bayName)}/{OneBased(rack)}";

    /// <summary>
    /// Copy a full strip (departure/arrival) into an external facility's bay
    /// while leaving the original strip untouched. Pass <paramref name="index"/>
    /// <c>null</c> to append to the tail of the rack. Destination must be an
    /// external bay; the server rejects internal-bay scans (use STRIP for
    /// in-facility moves). Each scan creates a fresh copy with its own id, so
    /// repeated scans to the same bay stack rather than dedupe.
    /// </summary>
    public static string BuildStripScan(string facilityId, string bayName, int rack, int? index) =>
        index is int i
            ? $"SCAN {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(i)}"
            : $"SCAN {BaySpec(facilityId, bayName)}/{OneBased(rack)}";

    /// <summary>Delete the full strip owned by the currently-selected aircraft (terminal shorthand).</summary>
    public static string BuildStripDelete() => "STRIPD";

    /// <summary>
    /// Delete a specific full strip by id. Used by every UI emit site so a
    /// scanned copy <c>STRIP_{callsign}_{shortGuid}</c> can be removed
    /// without disturbing the original <c>STRIP_{callsign}</c>.
    /// </summary>
    public static string BuildStripDeleteById(string stripId) => $"STRIPD {stripId}";

    /// <summary>Toggle offset on the full strip owned by the currently-selected aircraft (terminal shorthand).</summary>
    public static string BuildStripOffset() => "STRIPO";

    /// <summary>Toggle offset on a specific full strip by id; mirrors <see cref="BuildStripDeleteById"/>.</summary>
    public static string BuildStripOffsetById(string stripId) => $"STRIPO {stripId}";

    /// <summary>
    /// Edit a single annotation slot — terminal shorthand keyed by the
    /// dispatch callsign. UI emit sites should call
    /// <see cref="BuildAnnotateById"/> so scanned copies are addressable.
    /// <paramref name="box"/> is the canonical slot id — <c>"1"</c>..<c>"9"</c>
    /// for the 3×3 grid (maps to FieldValues[10..18] server-side), or
    /// <c>"8a"</c>/<c>"8b"</c> for the col-3 freeform slots below field 8
    /// (FieldValues[19..20]). Empty or whitespace-only <paramref name="text"/>
    /// clears the slot.
    /// </summary>
    public static string BuildAnnotate(string box, string? text)
    {
        string? trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? $"AN {box}" : $"AN {box} {trimmed}";
    }

    /// <summary>
    /// Edit an annotation slot on a specific full strip by id. Server peels
    /// the leading <c>STRIP_</c> token before parsing the box/text — the
    /// terminal-shorthand form (<see cref="BuildAnnotate"/>) stays available
    /// for human entry.
    /// </summary>
    public static string BuildAnnotateById(string stripId, string box, string? text)
    {
        string? trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) ? $"AN {stripId} {box}" : $"AN {stripId} {box} {trimmed}";
    }

    /// <summary>Create a new half-strip in a bay/rack with the given lines (max 6).</summary>
    public static string BuildHalfStripCreate(string facilityId, string bayName, int rack, IReadOnlyList<string> lines)
    {
        StringBuilder sb = new StringBuilder("HSC ").Append(BaySpec(facilityId, bayName)).Append('/').Append(OneBased(rack));
        if (lines.Count > 0)
        {
            sb.Append(' ');
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('\\');
                }
                sb.Append(lines[i]);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Amend an existing half-strip by its <c>HSTRIP_…</c> id. UI emit sites
    /// always call this with <c>strip.Id</c> so two half-strips with the
    /// same first-line text remain distinguishable. Server parser detects
    /// the <c>HSTRIP_</c> prefix and falls back to first-line matching only
    /// when terminal users type a non-id key. Lines are <c>\</c>-joined —
    /// the same separator HSC uses — so an empty line is preserved and the
    /// inline cell grid can clear a single slot without collapsing the array.
    /// </summary>
    public static string BuildHalfStripAmend(string stripId, IReadOnlyList<string> newLines) =>
        newLines.Count == 0 ? $"HSA {stripId}" : $"HSA {stripId} {string.Join('\\', newLines)}";

    /// <summary>Move a half-strip by stripId to a destination bay/rack/index.</summary>
    public static string BuildHalfStripMove(string stripId, string destFacilityId, string destBayName, int rack, int index) =>
        $"HSM {stripId} {BaySpec(destFacilityId, destBayName)}/{OneBased(rack)}/{OneBased(index)}";

    /// <summary>Delete a half-strip by stripId.</summary>
    public static string BuildHalfStripDelete(string stripId) => $"HSD {stripId}";

    /// <summary>Toggle offset on a half-strip by stripId.</summary>
    public static string BuildHalfStripOffset(string stripId) => $"HSO {stripId}";

    /// <summary>Slide a half-strip (toggle Left ↔ Right) by stripId.</summary>
    public static string BuildHalfStripSlide(string stripId) => $"HSS {stripId}";

    /// <summary>
    /// Create a separator of the given style at a bay position with an optional
    /// label. Emits <c>SEP style bay/rack/index [label]</c>; label may contain
    /// spaces and is captured as the remainder of the line.
    /// </summary>
    public static string BuildSeparatorCreate(SeparatorStyle style, string facilityId, string bayName, int rack, int? index, string? label)
    {
        // Index null → wire omits the slash-index, signaling "append at the
        // top of the rack" to the server. Used by the empty-rack add-menu so
        // a freshly added separator stacks above any existing strips instead
        // of pushing them upward off the visual top.
        StringBuilder sb = new StringBuilder("SEP ")
            .Append(StyleChar(style))
            .Append(' ')
            .Append(BaySpec(facilityId, bayName))
            .Append('/')
            .Append(OneBased(rack));
        if (index is int explicitIndex)
        {
            sb.Append('/').Append(OneBased(explicitIndex));
        }
        string? trimmed = label?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            sb.Append(' ').Append(trimmed);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Delete a separator by bay + label (preferred) or bay + position fallback.
    /// Label form: <c>SEPD bay/rack label-text</c>. Position form:
    /// <c>SEPD bay/rack 1-based-index</c>. Either trailing token is interpreted
    /// first as a label; if it's purely numeric it falls through to position.
    /// </summary>
    public static string BuildSeparatorDelete(string facilityId, string bayName, int rack, string? label, int? index)
    {
        string? trimmed = label?.Trim();
        string tail = !string.IsNullOrEmpty(trimmed) ? trimmed : OneBased(index ?? 0);
        return $"SEPD {BaySpec(facilityId, bayName)}/{OneBased(rack)} {tail}";
    }

    /// <summary>
    /// Delete a separator by stripId. Emits <c>SEPD &lt;stripId&gt;</c> — the
    /// server detects the <c>SEP_</c> prefix and skips the bay/rack/label
    /// resolution so the command can't desync between the right-click and
    /// the dispatch.
    /// </summary>
    public static string BuildSeparatorDeleteById(string stripId) => $"SEPD {stripId}";

    /// <summary>
    /// Atomic separator label edit. Emits <c>SEPE bay/rack/index newLabel</c>
    /// where <paramref name="rack"/> / <paramref name="index"/> are 0-based
    /// internally and converted to 1-based on the wire. Replaces the prior
    /// delete+create pattern which was racy under reconnect. New label may
    /// contain spaces — the server joins remaining tokens after the locator.
    /// </summary>
    public static string BuildSeparatorEdit(string facilityId, string bayName, int rack, int index, string newLabel)
    {
        string trimmed = newLabel.Trim();
        return $"SEPE {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(index)} {trimmed}";
    }

    /// <summary>
    /// Atomic separator label edit by stripId. Emits <c>SEPE &lt;stripId&gt;
    /// &lt;newLabel&gt;</c>. The server detects the id form via the
    /// <c>SEP_</c> prefix and bypasses bay/rack/index resolution — useful
    /// when the inline edit dispatches without knowing the current rack
    /// position (the strip might have been moved by another client between
    /// keystrokes).
    /// </summary>
    public static string BuildSeparatorEditById(string stripId, string newLabel)
    {
        string trimmed = newLabel.Trim();
        return string.IsNullOrEmpty(trimmed) ? $"SEPE {stripId}" : $"SEPE {stripId} {trimmed}";
    }

    /// <summary>
    /// Move a separator by stripId to a new bay/rack/index. Emits
    /// <c>SEPM &lt;stripId&gt; &lt;bay&gt;/&lt;rack&gt;/&lt;index&gt;</c>.
    /// True relocate (not a delete+create) so existing label and style stick
    /// with the strip across the move.
    /// </summary>
    public static string BuildSeparatorMove(string stripId, string facilityId, string bayName, int rack, int index) =>
        $"SEPM {stripId} {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(index)}";

    /// <summary>
    /// Turn a rack's auto-sort on or off. Emits <c>RACKSORT &lt;bay&gt;/&lt;rack&gt; ON|OFF</c>, the
    /// 0-based <paramref name="rack"/> converted to 1-based on the wire.
    /// </summary>
    public static string BuildRackSort(string facilityId, string bayName, int rack, bool on) =>
        $"RACKSORT {BaySpec(facilityId, bayName)}/{OneBased(rack)} {(on ? "ON" : "OFF")}";

    /// <summary>
    /// Create a blank strip. Null bay = printer queue; otherwise bay[/rack[/index]].
    /// Omitting <paramref name="index"/> tells the server to append at the
    /// top of the rack (matches the empty-rack add-menu intent).
    /// </summary>
    public static string BuildBlankCreate(string? facilityId, string? bayName, int? rack, int? index)
    {
        if (facilityId is null || bayName is null)
        {
            return "BLANK";
        }
        StringBuilder sb = new StringBuilder("BLANK ").Append(BaySpec(facilityId, bayName)).Append('/').Append(OneBased(rack ?? 0));
        if (index is int explicitIndex)
        {
            sb.Append('/').Append(OneBased(explicitIndex));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Move a blank strip by stripId. Emits <c>BLANKM &lt;stripId&gt; &lt;bay&gt;/&lt;rack&gt;[/&lt;index&gt;]</c>; the strip keeps
    /// its id, text and ink. A null <paramref name="index"/> appends to the tail of the rack.
    /// </summary>
    public static string BuildBlankMove(string stripId, string facilityId, string bayName, int rack, int? index) =>
        index is int i
            ? $"BLANKM {stripId} {BaySpec(facilityId, bayName)}/{OneBased(rack)}/{OneBased(i)}"
            : $"BLANKM {stripId} {BaySpec(facilityId, bayName)}/{OneBased(rack)}";

    /// <summary>
    /// Delete a blank strip by stripId. Emits <c>BLANKD &lt;stripId&gt;</c> —
    /// the server detects the <c>BLANK_</c> prefix and removes the strip
    /// wherever it lives (printer queue or a bay rack), so the printer
    /// modal's Delete button can wire through without resolving a bay.
    /// </summary>
    public static string BuildBlankDeleteById(string stripId) => $"BLANKD {stripId}";

    /// <summary>Delete one blank strip from a bay (blanks are fungible — server picks first match).</summary>
    public static string BuildBlankDelete(string facilityId, string bayName, int? rack)
    {
        if (rack is null)
        {
            return $"BLANKD {BaySpec(facilityId, bayName)}";
        }
        return $"BLANKD {BaySpec(facilityId, bayName)}/{OneBased(rack.Value)}";
    }

    /// <summary>
    /// The facility-qualified bay token every verb takes: <c>FACILITY/BAY</c>.
    /// Bay names are only unique within a facility, so a strips window opened for
    /// a non-student facility could not otherwise address its own bays.
    /// </summary>
    private static string BaySpec(string facilityId, string bayName) => $"{facilityId}/{bayName}";

    /// <summary>Converts a 0-based view-model index into its 1-based wire form.</summary>
    private static string OneBased(int zeroBased) => (zeroBased + 1).ToString(CultureInfo.InvariantCulture);

    private static char StyleChar(SeparatorStyle style) =>
        style switch
        {
            SeparatorStyle.Handwritten => 'H',
            SeparatorStyle.White => 'W',
            SeparatorStyle.Red => 'R',
            SeparatorStyle.Green => 'G',
            _ => 'H',
        };
}

public enum SeparatorStyle
{
    Handwritten = 0,
    White = 1,
    Red = 2,
    Green = 3,
}

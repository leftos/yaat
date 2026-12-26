using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Simulation.Strips;

/// <summary>
/// Where a departure strip a request prints belongs: the bay facility that owns it, and whether that facility packs the
/// destination alongside the departure airport in field 8.
/// </summary>
public readonly record struct StripPrintTarget(string FacilityId, bool DisplayDestinationAirportIds);

/// <summary>The bay and rack a strip placed straight into a bay lands in, at the end of that rack's row.</summary>
public readonly record struct StripBaySlot(string BayId, int Rack);

/// <summary>The id a strip prints under and the bay facility that owns it — both required.</summary>
public readonly record struct StripPlacement(string StripId, string FacilityId);

/// <summary>
/// Stateless helpers shared between <see cref="StripCommandHandler"/>, the engine's auto-print hooks and the server's
/// CRC→canonical translation layer. Every method takes the per-run
/// <see cref="FlightStripState.Gate"/> lock so that multi-slice updates (Items + Bays +
/// printer queues) stay atomic even when multiple clients issue commands concurrently, and records what it touched in
/// <see cref="FlightStripState.Changes"/> — the id for a per-item push, a full-state flag for anything that reordered a
/// rack or a printer queue — which the host drains and turns into broadcasts.
/// </summary>
public static class StripMutations
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripMutations");

    public const int DepartureStripType = 0;
    public const int ArrivalStripType = 1;

    /// <summary>The id prefix an arrival-format strip is keyed by; one per callsign, so an arrival print is idempotent.</summary>
    public const string ArrivalStripIdPrefix = "ARRIVAL_";

    /// <summary>The id prefix a departure-format strip is keyed by, ahead of the call sign and any duplicate-copy suffix.</summary>
    public const string DepartureStripIdPrefix = "STRIP_";

    /// <summary>The id prefix a half-strip is keyed by.</summary>
    public const string HalfStripIdPrefix = "HSTRIP_";

    /// <summary>The id prefix a separator is keyed by.</summary>
    public const string SeparatorIdPrefix = "SEP_";

    /// <summary>The id prefix a blank strip is keyed by.</summary>
    public const string BlankIdPrefix = "BLANK_";
    public const int HalfStripLeft = 6;
    public const int HalfStripRight = 7;
    public const int BlankStripType = 8;

    // Departure-strip field layout, matching docs/crc/vstrips.md Departure Strip Fields.
    // FieldValues[0..9] are the derived "printed" fields (aircraft id, rev, equipment,
    // cid, beacon, prop dep, alt, dep, 8A, route+remarks). Controller annotation boxes
    // map past those via TryResolveAnnotationFieldIndex: boxes 1..9 → FieldValues[10..18],
    // box 8a → [19], box 8b → [20]. The array is built DepartureFieldCount long, so the
    // top boxes (18/19/20) are grown on demand by SetAnnotationBox.
    public const int DepartureFieldCount = 18;
    public const int FieldIdxAircraftId = 0;
    public const int FieldIdxRevision = 1;
    public const int FieldIdxEquipment = 2;
    public const int FieldIdxCid = 3;
    public const int FieldIdxBeacon = 4;
    public const int FieldIdxPropDep = 5;
    public const int FieldIdxReqAlt = 6;
    public const int FieldIdxDeparture = 7;
    public const int FieldIdx8A = 8;
    public const int FieldIdxRouteRemarks = 9;

    // Arrival-strip field layout, matching docs/crc/vstrips.md Arrival Strip Fields.
    // Shared indices [0..4] (Aircraft id, revision, equipment, CID, beacon). Then at
    // [5..9]: previous fix / coordination fix / ETA / flight rules / dest+remarks.
    // Annotation boxes live at the same FieldValues[10..18] (+ [19]/[20] for 8a/8b)
    // as departure strips, via TryResolveAnnotationFieldIndex.
    public const int FieldIdxPrevFix = 5;
    public const int FieldIdxCoordFix = 6;
    public const int FieldIdxEta = 7;
    public const int FieldIdxFlightRules = 8;
    public const int FieldIdxDestRemarks = 9;

    /// <summary>
    /// Arrivals auto-print when the aircraft is within this many minutes of its
    /// destination, matching the real vStrips behavior (see docs/crc/vstrips.md
    /// Arrival Flight Strips section).
    /// </summary>
    public const double ArrivalAutoPrintMinutes = 20.0;

    // ── Create / update / delete primitives ──────────────────────

    /// <summary>
    /// Appends an item to the given bay/rack. Wire order is oldest-first
    /// (index 0 = first-placed strip). The view renders index 0 at the visual
    /// bottom of the rack via a bottom-docking panel, so later arrivals stack
    /// upward — matching CRC bottom-up FIFO: strip #1 at bottom, strip #2
    /// above, strip #3 above that. Removes prior placement first so calling
    /// this on an already-placed strip relocates it to the tail (top). Like <see cref="MoveStripToBayRack"/>, it
    /// rewrites the slot the appended record and every record in a row it left caches. An auto-sorted rack then
    /// moves the strip to its sorted spot.
    /// </summary>
    public static void AppendStripToBay(FlightStripState state, string bayId, int rack, string stripId)
    {
        lock (state.Gate)
        {
            List<(string BayId, int Rack)> vacated = RemoveFromAllBaysLocked(state, stripId);
            EnsureRack(state, bayId, rack).Add(stripId);
            SyncPlacementRecords(state, bayId, rack);
            SyncVacatedRows(state, vacated);
            ResortRackIfAuto(state, bayId, rack);
            state.Changes.MarkChanged(stripId);
            state.Changes.MarkFullState();
        }
    }

    /// <summary>
    /// Relocates an existing strip to the specified bay/rack/index, shifting other rows. Marks the moved id and then
    /// the full state, the same order <see cref="AppendStripToBay"/> uses: the id so every viewer that has not seen
    /// the record — the receiving facility of a push or a scan — is sent it, and the full state for the rack layout no
    /// per-item message describes. Every relocating verb goes through here, so no caller marks the move itself.
    /// <para>
    /// The move rewrites the slot every affected record caches — the one that moved, the ones it shifted in the
    /// destination row, and the ones it left behind in a row it came out of. A record's Rack and Index name where it
    /// sits, and the picks that order candidates by them (a bay-wide <c>BLANKD</c>, <c>SEPD</c>'s 1-based fallback)
    /// read the cached copies, so a stale one addresses the wrong strip.
    /// </para>
    /// <para>
    /// An auto-sorted destination then sorts the run the strip was dropped into, so the strip keeps the segment the
    /// index chose (between which separators) but takes its sorted spot within it; a separator keeps the slot it was
    /// dropped at and the runs on both sides of it sort.
    /// </para>
    /// </summary>
    /// <returns>
    /// The index the strip was inserted at, <paramref name="destIndex"/> clamped to the row, before any sort moved it;
    /// null when there is no such strip.
    /// </returns>
    public static int? MoveStripToBayRack(FlightStripState state, string stripId, string destBayId, int destRack, int destIndex)
    {
        lock (state.Gate)
        {
            if (!state.Items.ContainsKey(stripId))
            {
                return null;
            }

            List<(string BayId, int Rack)> vacated = RemoveFromAllBaysLocked(state, stripId);
            RemoveFromPrinterQueuesLocked(state, stripId);

            List<string> row = EnsureRack(state, destBayId, destRack);
            int clamped = destIndex < 0 ? 0 : (destIndex > row.Count ? row.Count : destIndex);
            row.Insert(clamped, stripId);

            SyncPlacementRecords(state, destBayId, destRack);
            SyncVacatedRows(state, vacated);
            ResortRackIfAuto(state, destBayId, destRack);

            state.Changes.MarkChanged(stripId);
            state.Changes.MarkFullState();
            return clamped;
        }
    }

    /// <summary>
    /// Whether a strip type is one of the four separator styles (handwritten, white, red, green — see
    /// <c>StripItemType</c>). Separators carry no aircraft and are the controller's own workspace lines,
    /// so several paths (SEPD/SEPE/SEPM targeting, the restart carry-over) need to tell them apart.
    /// </summary>
    public static bool IsSeparator(int type) => type is 2 or 3 or 4 or 5;

    /// <summary>The strip type a <c>SEP</c> style creates.</summary>
    public static int TypeFor(SeparatorStyle style) =>
        (int)(
            style switch
            {
                SeparatorStyle.Handwritten => StripItemType.HandwrittenSeparator,
                SeparatorStyle.White => StripItemType.WhiteSeparator,
                SeparatorStyle.Red => StripItemType.RedSeparator,
                SeparatorStyle.Green => StripItemType.GreenSeparator,
                _ => StripItemType.HandwrittenSeparator,
            }
        );

    /// <summary>
    /// The inverse: the <c>SEP</c> style behind a separator's strip type, for a caller rebuilding the command that
    /// would create it. Throws on any other type — a caller that has not filtered on <see cref="IsSeparator"/> is
    /// asking about a strip that no <c>SEP</c> ever made, and answering "handwritten" would silently turn it into one.
    /// </summary>
    public static SeparatorStyle StyleOf(int type) =>
        (StripItemType)type switch
        {
            StripItemType.HandwrittenSeparator => SeparatorStyle.Handwritten,
            StripItemType.WhiteSeparator => SeparatorStyle.White,
            StripItemType.RedSeparator => SeparatorStyle.Red,
            StripItemType.GreenSeparator => SeparatorStyle.Green,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a separator strip type"),
        };

    /// <summary>
    /// Removes a strip from Items, every bay rack, and both printer queues. The items behind it in a row it left each
    /// move down a slot, and their records are rewritten to name the slot they now hold.
    /// </summary>
    public static bool DeleteStrip(FlightStripState state, string stripId)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryRemove(stripId, out _))
            {
                return false;
            }

            List<(string BayId, int Rack)> vacated = RemoveFromAllBaysLocked(state, stripId);
            SyncVacatedRows(state, vacated);
            RemoveFromPrinterQueuesLocked(state, stripId);
            state.Changes.MarkFullState();
            return true;
        }
    }

    /// <summary>
    /// The mutation behind a <see cref="Yaat.Sim.Simulation.RecordedStripInk"/>: decodes the one-stroke vNAS payload and
    /// appends it as <see cref="AppendInk(FlightStripState, string, StripInk)"/> does. A payload that does not decode is
    /// refused as "Unreadable ink stroke".
    /// </summary>
    public static CommandResult AppendInk(FlightStripState state, string stripId, byte[] stroke) =>
        StripInkCodec.Decode(stroke).Ink is { } ink ? AppendInk(state, stripId, ink) : new CommandResult(false, UnreadableInkStroke);

    /// <summary>
    /// Draws one pen stroke on a strip: <paramref name="stroke"/> must hold exactly one well-formed stroke of at most
    /// <see cref="StripInk.MaxPointsPerStroke"/> points, and the strip fewer than <see cref="StripInk.MaxStrokes"/>
    /// strokes. On success the strip's ink becomes its earlier strokes plus this one and the strip is marked changed;
    /// a refusal leaves the strip untouched.
    /// </summary>
    public static CommandResult AppendInk(FlightStripState state, string stripId, StripInk stroke)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return InkRefused(stripId, "No such strip");
            }

            if (InkRefusal(existing, stroke) is { } refusal)
            {
                return InkRefused(stripId, refusal);
            }

            StripInk ink = existing.Ink?.Append(stroke.Strokes[0]) ?? stroke;
            state.Items[stripId] = existing with { Ink = ink };
            state.Changes.MarkChanged(stripId);
            return new CommandResult(true, $"Ink stroke {ink.Strokes.Count} added to {stripId}");
        }
    }

    private const string UnreadableInkStroke = "Unreadable ink stroke";

    private static CommandResult InkRefused(string stripId, string refusal)
    {
        // Debug, not Warning: the stroke comes from a client, which could otherwise flood the log.
        Log.InkStrokeOnRefused(stripId, refusal);

        return new CommandResult(false, refusal);
    }

    private static string? InkRefusal(StripItemRecord existing, StripInk stroke)
    {
        if ((stroke.Strokes.Count != 1) || !IsWellFormed(stroke.Strokes[0]))
        {
            return UnreadableInkStroke;
        }

        if (stroke.Strokes[0].Points.Count > StripInk.MaxPointsPerStroke)
        {
            return $"Ink stroke too long ({StripInk.MaxPointsPerStroke} points max)";
        }

        return ((existing.Ink?.Strokes.Count ?? 0) >= StripInk.MaxStrokes) ? $"Strip ink is full ({StripInk.MaxStrokes} strokes)" : null;
    }

    /// <summary>
    /// A stroke the codec can write back unchanged: a palette colour (0-3; the format would read any other as black), at
    /// least one point, a first point the format's unsigned varints can hold, and one width delta per point exactly when
    /// the width varies.
    /// </summary>
    private static bool IsWellFormed(StripInkStroke stroke) =>
        (stroke.ColourIndex is >= 0 and < StripInkCodec.PaletteSize)
        && (stroke.Points.Count > 0)
        && (stroke.Points[0].X >= 0)
        && (stroke.Points[0].Y >= 0)
        && (stroke.WidthDeltas.Count == (stroke.VaryingWidth ? stroke.Points.Count : 0));

    /// <summary>Toggles the offset flag on an existing strip; returns the new value or null if missing.</summary>
    public static bool? ToggleOffset(FlightStripState state, string stripId)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return null;
            }

            StripItemRecord updated = existing with { IsOffset = !existing.IsOffset };
            state.Items[stripId] = updated;
            state.Changes.MarkChanged(stripId);
            return updated.IsOffset;
        }
    }

    /// <summary>Replaces the type (used by HSS slide to toggle HalfStripLeft ↔ HalfStripRight).</summary>
    public static StripItemRecord? UpdateStripType(FlightStripState state, string stripId, int newType)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return null;
            }

            StripItemRecord updated = existing with { Type = newType };
            state.Items[stripId] = updated;
            state.Changes.MarkChanged(stripId);
            return updated;
        }
    }

    /// <summary>
    /// Replaces <see cref="StripItemRecord.FieldValues"/> wholesale. The first field is a half strip's box 1, the key an
    /// auto-sorted rack orders it by, so the strip's rack re-sorts; the returned record names the slot it then holds.
    /// </summary>
    public static StripItemRecord? UpdateStripFields(FlightStripState state, string stripId, string[] newFields)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return null;
            }

            StripItemRecord updated = existing with { FieldValues = newFields };
            state.Items[stripId] = updated;
            state.Changes.MarkChanged(stripId);
            if (updated.BayId.Length > 0)
            {
                ResortRackIfAuto(state, updated.BayId, updated.Rack);
            }

            return state.Items[stripId];
        }
    }

    /// <summary>
    /// Turns a rack's auto-sort on or off. On sorts the rack at once; off leaves every strip where it is. Either way the
    /// full state is marked, since the flag travels with the rack layout.
    /// </summary>
    public static void SetRackAutoSort(FlightStripState state, string bayId, int rack, bool on)
    {
        lock (state.Gate)
        {
            // The rack is created if missing, so the snapshot (which walks the racks) carries the flag.
            EnsureRack(state, bayId, rack);
            if (on)
            {
                state.AutoSortedRacks.Add((bayId, rack));
                ResortRackIfAuto(state, bayId, rack);
            }
            else
            {
                state.AutoSortedRacks.Remove((bayId, rack));
            }

            state.Changes.MarkFullState();
        }
    }

    /// <summary>
    /// Sorts a rack by <see cref="StripRackSort"/> when it is auto-sorted, rewriting the slot every moved record caches
    /// and marking the full state; a rack that is not auto-sorted, or already in order, is left alone. Every mutation
    /// that can put a rack out of order ends here.
    /// </summary>
    public static void ResortRackIfAuto(FlightStripState state, string bayId, int rack)
    {
        lock (state.Gate)
        {
            if (!state.AutoSortedRacks.Contains((bayId, rack)))
            {
                return;
            }

            if (
                !state.Bays.TryGetValue(bayId, out Dictionary<string, List<string>[]>? racks)
                || !racks.TryGetValue(rack.ToString(System.Globalization.CultureInfo.InvariantCulture), out List<string>[]? rackRows)
                || rackRows.Length == 0
            )
            {
                return;
            }

            List<string> row = rackRows[0];
            List<string> sorted = StripRackSort.Sort([.. row.Select(id => SortEntryOf(state, id))]);
            if (sorted.SequenceEqual(row, StringComparer.Ordinal))
            {
                return;
            }

            row.Clear();
            row.AddRange(sorted);
            SyncPlacementRecords(state, bayId, rack);
            state.Changes.MarkFullState();
        }
    }

    /// <summary>
    /// The 0-based slot a strip holds in an auto-sorted rack, or null when the strip is missing or its rack is not
    /// auto-sorted — what a move's result line reports when the sort moved the strip off the slot asked for.
    /// </summary>
    public static int? AutoSortedIndexOf(FlightStripState state, string stripId)
    {
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? record) || !state.AutoSortedRacks.Contains((record.BayId, record.Rack)))
            {
                return null;
            }

            return record.Index;
        }
    }

    /// <summary>
    /// A rack id as the sort sees it. An id with no record (none is expected: every placement writes the record first)
    /// sorts as a blank, so it keeps its place at the segment bottom rather than failing the mutation.
    /// </summary>
    private static StripRackSortEntry SortEntryOf(FlightStripState state, string id) =>
        state.Items.TryGetValue(id, out StripItemRecord? record)
            ? StripRackSortEntry.Of(id, record.Type, record.FieldValues)
            : new StripRackSortEntry(id, BlankStripType, "");

    /// <summary>
    /// Sets a single annotation slot, growing the FieldValues array as needed.
    /// <paramref name="box"/> is the canonical slot id produced by
    /// <c>CommandParser.ParseStripAnnotate</c>:
    /// <list type="bullet">
    /// <item><c>"1"</c>..<c>"9"</c> → FieldValues[10..18] (3×3 grid).</item>
    /// <item><c>"8a"</c> → FieldValues[19], <c>"8b"</c> → FieldValues[20]
    ///   (col-3 freeform slots below field 8).</item>
    /// </list>
    /// Returns <c>null</c> for unknown box ids or missing strip ids.
    /// </summary>
    public static StripItemRecord? SetAnnotationBox(FlightStripState state, string stripId, string box, string? text)
    {
        if (!TryResolveAnnotationFieldIndex(box, out int fieldIndex))
        {
            return null;
        }

        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return null;
            }

            string[] fields = existing.FieldValues;
            if (fields.Length <= fieldIndex)
            {
                string[] grown = new string[fieldIndex + 1];
                Array.Copy(fields, grown, fields.Length);
                for (int i = fields.Length; i < grown.Length; i++)
                {
                    grown[i] = "";
                }
                fields = grown;
            }
            else
            {
                fields = (string[])fields.Clone();
            }

            fields[fieldIndex] = text ?? "";
            StripItemRecord updated = existing with { FieldValues = fields };
            state.Items[stripId] = updated;
            state.Changes.MarkChanged(stripId);
            return updated;
        }
    }

    /// <summary>
    /// Maps a canonical annotation box id to its FieldValues index. Accepts
    /// the parser's canonical outputs: <c>"1"</c>..<c>"9"</c>, <c>"8a"</c>,
    /// <c>"8b"</c>. Returns <c>false</c> for any other token.
    /// </summary>
    public static bool TryResolveAnnotationFieldIndex(string box, out int fieldIndex)
    {
        switch (box)
        {
            case "8a":
                fieldIndex = 19;
                return true;
            case "8b":
                fieldIndex = 20;
                return true;
        }
        if (int.TryParse(box, out int n) && n is >= 1 and <= 9)
        {
            fieldIndex = n + 9;
            return true;
        }
        fieldIndex = 0;
        return false;
    }

    // ── Printer queue operations ─────────────────────────────────

    public static void EnqueueArrivalPrinter(FlightStripState state, string stripId)
    {
        lock (state.Gate)
        {
            RemoveFromPrinterQueuesLocked(state, stripId);
            state.ArrivalPrinterQueue.Add(stripId);
            state.Changes.MarkFullState();
        }
    }

    // ── Auto-departure strip synthesis ───────────────────────────

    /// <summary>
    /// Builds the <see cref="StripItemRecord.FieldValues"/> array for a departure strip per
    /// docs/crc/vstrips.md Departure Strip Fields. Annotation boxes 10-18 are left empty for
    /// subsequent <c>AN</c> updates.
    /// </summary>
    public static string[] BuildDepartureStripFields(AircraftState ac, SimScenarioState scenario, bool displayDestinationAirportIds) =>
        BuildDepartureStripFields(ac, scenario.SimTimeUtc, displayDestinationAirportIds);

    /// <summary>
    /// Builds a departure strip's fields at a given session clock. With no clock (a scenario aircraft not yet in a
    /// session) the proposed departure time comes back empty; every other field prints as the engine prints it.
    /// </summary>
    public static string[] BuildDepartureStripFields(AircraftState ac, DateTime? simTimeUtc, bool displayDestinationAirportIds)
    {
        string[] fields = new string[DepartureFieldCount];
        for (int i = 0; i < DepartureFieldCount; i++)
        {
            fields[i] = "";
        }

        fields[FieldIdxAircraftId] = ac.Callsign ?? "";
        fields[FieldIdxRevision] =
            ac.FlightPlan.RevisionNumber > 0 ? ac.FlightPlan.RevisionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        fields[FieldIdxEquipment] = FormatEquipment(ac);
        fields[FieldIdxCid] = ac.Cid ?? "";
        fields[FieldIdxBeacon] = FormatBeacon(ac.Transponder.AssignedCode);
        fields[FieldIdxPropDep] = simTimeUtc is { } printedAt ? FormatProposedDepartureTime(printedAt) : "";
        fields[FieldIdxReqAlt] = FormatRequestedAltitude(ac.FlightPlan.Altitude);
        fields[FieldIdxDeparture] = ac.FlightPlan.Departure ?? "";
        // Field 8 (col 3 row 1) shows the departure airport, optionally with
        // the destination appended ("KOAK KSTS") when the owning facility sets
        // displayDestinationAirportIds=true in its flightStripConfiguration.
        // Tower ATCTs typically enable this; Centers leave it off.
        string dep = ac.FlightPlan.Departure ?? "";
        string dest = ac.FlightPlan.Destination ?? "";
        fields[FieldIdx8A] = !displayDestinationAirportIds || string.IsNullOrEmpty(dest) ? dep : (string.IsNullOrEmpty(dep) ? dest : $"{dep} {dest}");
        fields[FieldIdxRouteRemarks] = FormatRouteField(ac);
        return fields;
    }

    /// <summary>
    /// Aircraft-scoped departure-strip creator. Idempotent: if a departure strip already
    /// exists for this callsign, returns the existing record without printing again.
    /// Otherwise creates a new strip, adds it to <see cref="FlightStripState.Items"/>, and
    /// enqueues it on the departure printer queue.
    /// </summary>
    public static StripItemRecord RequestDepartureStripForAircraft(
        FlightStripState state,
        AircraftState ac,
        SimScenarioState scenario,
        StripPrintTarget target
    )
    {
        lock (state.Gate)
        {
            string stripId = $"{DepartureStripIdPrefix}{ac.Callsign}";
            if (state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                MarkPrinted(state, stripId);
                return existing;
            }

            string[] fields = BuildDepartureStripFields(ac, scenario, target.DisplayDestinationAirportIds);
            var record = new StripItemRecord(stripId, ac.Callsign, DepartureStripType, false, fields, target.FacilityId, "", 0, 0);

            state.Items[stripId] = record;
            state.DeparturePrinterQueue.Add(stripId);
            MarkPrinted(state, stripId);
            return record;
        }
    }

    /// <summary>
    /// User-initiated (re)print of a departure strip under an id minted by
    /// <see cref="MintStripId"/>. Unlike the idempotent
    /// <see cref="RequestDepartureStripForAircraft"/> (used by the automatic print
    /// triggers), this ALWAYS prints a fresh strip, so multiple strips for one aircraft
    /// stack in the printer. Matches real vStrips, where clicking "Request Strip" stacks
    /// another copy (docs/crc/vstrips.md). Returns null for an empty callsign.
    /// </summary>
    public static StripItemRecord? PrintDepartureStripForAircraft(
        FlightStripState state,
        AircraftState ac,
        SimScenarioState scenario,
        string stripId,
        StripPrintTarget target
    )
    {
        if (string.IsNullOrEmpty(ac.Callsign))
        {
            return null;
        }

        lock (state.Gate)
        {
            string[] fields = BuildDepartureStripFields(ac, scenario, target.DisplayDestinationAirportIds);
            var record = new StripItemRecord(stripId, ac.Callsign, DepartureStripType, false, fields, target.FacilityId, "", 0, 0);

            state.Items[stripId] = record;
            state.DeparturePrinterQueue.Add(stripId);
            MarkPrinted(state, stripId);
            return record;
        }
    }

    /// <summary>
    /// The id a user-initiated "Request Strip" prints under, drawn once at the live request so the
    /// <see cref="Yaat.Sim.Simulation.RecordedStripRequest"/> can bake it and a reconstruction reuses it instead of
    /// minting a second copy. An arrival is the fixed <c>ARRIVAL_{callsign}</c> (its print is idempotent); a departure
    /// is the canonical <c>STRIP_{callsign}</c> when free, otherwise a distinct duplicate id.
    /// </summary>
    public static string MintStripId(FlightStripState state, string callsign, bool isArrival)
    {
        if (isArrival)
        {
            return $"{ArrivalStripIdPrefix}{callsign}";
        }

        lock (state.Gate)
        {
            return NewDepartureStripId(state, callsign);
        }
    }

    /// <summary>
    /// Returns the canonical <c>STRIP_{callsign}</c> id when it's free, otherwise a
    /// distinct <c>STRIP_{callsign}_{hex8}</c> duplicate id (re-rolling on the rare
    /// collision, falling back to a full GUID). Keeping the <c>STRIP_</c> prefix lets
    /// vStrips render the copy as a normal full strip and lets the id-forms of
    /// <c>STRIPD</c>/<c>STRIPO</c>/<c>AN</c> address it. Callers already hold the gate.
    /// </summary>
    private static string NewDepartureStripId(FlightStripState state, string callsign)
    {
        string canonical = $"{DepartureStripIdPrefix}{callsign}";
        if (!state.Items.ContainsKey(canonical))
        {
            return canonical;
        }
        for (int attempt = 0; attempt < 6; attempt++)
        {
            string candidate = $"{DepartureStripIdPrefix}{callsign}_{Guid.NewGuid().ToString("N")[..8]}";
            if (!state.Items.ContainsKey(candidate))
            {
                return candidate;
            }
        }
        return $"{DepartureStripIdPrefix}{callsign}_{Guid.NewGuid():N}";
    }

    /// <summary>
    /// Removes the aircraft's outdated departure strips that are still sitting in the
    /// PRINTER queue (both the id and the record), leaving copies already moved into a
    /// bay rack untouched. Called on a flight-plan amendment before printing the new
    /// revised strip — matching vStrips (docs/crc/vstrips.md:73-75): a revised strip
    /// clears prior printer copies, but bay copies must be removed by a controller.
    /// </summary>
    public static void RemoveOutdatedDeparturePrinterStrips(FlightStripState state, string callsign)
    {
        lock (state.Gate)
        {
            var stale = state
                .DeparturePrinterQueue.Where(id =>
                    state.Items.TryGetValue(id, out StripItemRecord? r)
                    && r.Type == DepartureStripType
                    && string.Equals(r.AircraftId, callsign, StringComparison.Ordinal)
                )
                .ToList();
            foreach (string? id in stale)
            {
                DeleteStrip(state, id);
            }
        }
    }

    /// <summary>
    /// Aircraft-scoped departure-strip creator that places the strip directly into a bay
    /// rack (rather than the printer queue). Idempotent: returns the existing record if
    /// one already exists for this callsign. Used by auto-routing flows (tower student →
    /// Ground bay; approach student → matching facility bay on takeoff roll) to skip
    /// the printer entirely.
    /// </summary>
    public static StripItemRecord? RequestDepartureStripForAircraftIntoBay(
        FlightStripState state,
        AircraftState ac,
        SimScenarioState scenario,
        StripBaySlot slot,
        StripPrintTarget target
    )
    {
        if (string.IsNullOrEmpty(ac.Callsign))
        {
            return null;
        }

        lock (state.Gate)
        {
            string stripId = $"{DepartureStripIdPrefix}{ac.Callsign}";
            if (state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                MarkPrinted(state, stripId);
                return existing;
            }

            string[] fields = BuildDepartureStripFields(ac, scenario, target.DisplayDestinationAirportIds);
            List<string> row = EnsureRack(state, slot.BayId, slot.Rack);
            int index = row.Count;
            var record = new StripItemRecord(
                stripId,
                ac.Callsign,
                DepartureStripType,
                false,
                fields,
                target.FacilityId,
                slot.BayId,
                slot.Rack,
                index
            );

            state.Items[stripId] = record;
            row.Add(stripId);
            ResortRackIfAuto(state, slot.BayId, slot.Rack);
            MarkPrinted(state, stripId);
            return state.Items[stripId];
        }
    }

    /// <summary>
    /// Builds the <see cref="StripItemRecord.FieldValues"/> array for an arrival strip per
    /// docs/crc/vstrips.md Arrival Strip Fields. ETA is the session clock at print time plus the
    /// supplied minutes-to-arrival, formatted <c>HHmm</c>.
    /// </summary>
    public static string[] BuildArrivalStripFields(AircraftState ac, SimScenarioState scenario, double etaMinutes) =>
        BuildArrivalStripFields(ac, scenario.SimTimeUtc, etaMinutes);

    /// <summary>
    /// Builds an arrival strip's fields at a given session clock. With no clock the ETA comes back empty; every other
    /// field prints as the engine prints it.
    /// </summary>
    public static string[] BuildArrivalStripFields(AircraftState ac, DateTime? simTimeUtc, double etaMinutes)
    {
        string[] fields = new string[DepartureFieldCount];
        for (int i = 0; i < DepartureFieldCount; i++)
        {
            fields[i] = "";
        }

        fields[FieldIdxAircraftId] = ac.Callsign ?? "";
        fields[FieldIdxRevision] =
            ac.FlightPlan.RevisionNumber > 0 ? ac.FlightPlan.RevisionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        fields[FieldIdxEquipment] = FormatEquipment(ac);
        fields[FieldIdxCid] = ac.Cid ?? "";
        fields[FieldIdxBeacon] = FormatBeacon(ac.Transponder.AssignedCode);
        // Previous fix and coordination fix are controller artifacts — left empty for v1.
        fields[FieldIdxEta] = simTimeUtc is { } printedAt ? FormatEta(printedAt, etaMinutes) : "";
        fields[FieldIdxFlightRules] = ac.FlightPlan.FlightRules ?? "";
        fields[FieldIdxDestRemarks] = FormatDestRemarks(ac);
        return fields;
    }

    /// <summary>
    /// Aircraft-scoped arrival-strip creator. Idempotent — if an arrival strip (or
    /// departure strip, for an aircraft that was originally a departure but is now returning)
    /// already exists for this callsign, returns the existing record. Prints via the arrival
    /// printer queue rather than the departure queue. The placement's id comes from
    /// <see cref="MintStripId"/> so a recorded request prints under the id the live run used.
    /// </summary>
    public static StripItemRecord? RequestArrivalStripForAircraft(
        FlightStripState state,
        AircraftState ac,
        SimScenarioState scenario,
        double etaMinutes,
        StripPlacement placement
    )
    {
        if (string.IsNullOrEmpty(ac.Callsign))
        {
            return null;
        }

        string stripId = placement.StripId;
        string facilityId = placement.FacilityId;
        lock (state.Gate)
        {
            if (state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                MarkPrinted(state, stripId);
                return existing;
            }

            string[] fields = BuildArrivalStripFields(ac, scenario, etaMinutes);
            var record = new StripItemRecord(stripId, ac.Callsign, ArrivalStripType, false, fields, facilityId, "", 0, 0);

            state.Items[stripId] = record;
            state.ArrivalPrinterQueue.Add(stripId);
            MarkPrinted(state, stripId);
            return record;
        }
    }

    // ── Half-strip + blank id generation ─────────────────────────

    /// <summary>
    /// Mints a fresh half-strip id with an 8-char hex suffix (e.g. <c>HSTRIP_aece26a3</c>).
    /// 8 hex chars = 2^32 distinct values per room — at hundreds of strips per
    /// session the birthday-collision probability is ~1e-6, but the loop below
    /// re-rolls on the rare collision against an existing id so the result is
    /// always unique within the room. Older 32-char ids in legacy recordings
    /// keep working: parser/handler match by prefix + exact id, not length.
    /// </summary>
    public static string NewHalfStripId(FlightStripState? state = null) => MintShortId(HalfStripIdPrefix, state);

    /// <summary>
    /// The next blank id off the room's counter, for a typed <c>BLANK</c>. The counter is snapshotted, so a run
    /// restored from a snapshot resumes numbering where the captured one left off — which is why the id a typed
    /// <c>BLANK</c> drew is baked onto its record like the guid-minted ones: re-minting over a restore would hand out
    /// the next number and stack a second blank beside the restored one. A deferred or preset <c>BLANK</c> draws
    /// nothing from the counter: it bakes the id <see cref="DeferredStripId"/> derives for it.
    /// </summary>
    public static string NewBlankId(FlightStripState state)
    {
        lock (state.Gate)
        {
            int id = state.NextBlankId++;
            return $"{BlankIdPrefix}{id}";
        }
    }

    /// <summary>Same scheme as <see cref="NewHalfStripId"/> but with a <c>SEP_</c> prefix.</summary>
    public static string NewSeparatorId(FlightStripState? state = null) => MintShortId(SeparatorIdPrefix, state);

    /// <summary>
    /// Same scheme again for the copy a <c>SCAN</c> puts in an external bay: <c>STRIP_{callsign}_{suffix}</c>. The
    /// <c>STRIP_</c> prefix keeps vStrips' full-strip rendering path; the suffix is what differentiates copies and
    /// keeps them off the canonical <c>STRIP_{callsign}</c> record.
    /// </summary>
    public static string NewScanStripId(string callsign, FlightStripState state) => MintShortId($"STRIP_{callsign}_", state);

    /// <summary>
    /// The id prefix of the item a creating verb mints at dispatch — the copy a <c>SCAN</c> prints, a half-strip, a
    /// separator, a blank — or null for a verb that mints nothing. Each one bakes a
    /// <see cref="DeferredStripId"/> from its prefix, so a dispatch re-fired over strips that already hold that id
    /// creates nothing.
    /// </summary>
    public static string? MintedIdPrefix(ParsedCommand command) =>
        command switch
        {
            StripScanCommand => DepartureStripIdPrefix,
            HalfStripCreateCommand => HalfStripIdPrefix,
            SeparatorCreateCommand => SeparatorIdPrefix,
            BlankCreateCommand => BlankIdPrefix,
            _ => null,
        };

    /// <summary>
    /// The id a preset or deferred creating verb creates its item under: <c>{prefix}{callsign}_{second}_{sequence}</c>,
    /// from the aircraft whose queue fired it, the elapsed second it fired in and its place among that aircraft's
    /// creating dispatches in that second. The queue carries no record to bake a drawn id onto, so the id is derived
    /// from state every run kind shares, and a reconstruction lands on the id the live run used. A typed verb's id ends
    /// in a hex run or a counter, with no underscore in it, so a derived id — two underscore-separated numbers —
    /// never equals one.
    /// </summary>
    public static string DeferredStripId(string prefix, string callsign, long second, int sequence) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prefix}{callsign}_{second}_{sequence}");

    private static string MintShortId(string prefix, FlightStripState? state)
    {
        // 6 attempts is more than enough — at the practical strip count per
        // room, even one collision is an outlier; six chained collisions are
        // essentially impossible. If it ever happens we fall back to the
        // full GUID so we never block the caller.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            string candidate = prefix + Guid.NewGuid().ToString("N")[..8];
            if (state is null || !state.Items.ContainsKey(candidate))
            {
                return candidate;
            }
        }
        return prefix + Guid.NewGuid().ToString("N");
    }

    // ── STRIP tokens → (bay, rack, index) resolver ───────────────

    /// <summary>
    /// Greedy longest-prefix bay match for the extended STRIP verb. Walks the accessible
    /// bay list trying to match the longest concatenation of leading tokens against a bay
    /// name (whitespace-insensitive, case-insensitive). Remaining tokens are parsed as
    /// rack / index (up to 2).
    ///
    /// <para>The canonical wire format uses <b>1-based</b> rack/index tokens — users
    /// think in "rack 1" and "slot 1", not "rack 0" / "slot 0". This method converts
    /// to the 0-based internal representation (rack 1 → 0, index 1 → 0) and rejects
    /// any token &lt; 1. The <c>Index</c> return is <c>null</c> when the caller omitted
    /// the index token entirely — <see cref="HandleStripMoveAsync"/> treats that as
    /// "append to the tail of the rack" (CRC bottom-up first-available semantics),
    /// while other callers coerce null to 0.</para>
    ///
    /// Returns null on ambiguity, no match, or sub-1 rack/index tokens.
    /// </summary>
    public static (StripBayConfig Bay, string FacilityId, int Rack, int? Index)? ResolveStripTokens(
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> accessibleBays
    )
    {
        if (tokens.Count == 0 || accessibleBays.Count == 0)
        {
            return null;
        }

        AccessibleBay? bestMatch = null;
        int bestTokenCount = 0;

        for (int len = Math.Min(tokens.Count, 6); len >= 1; len--)
        {
            string candidate = string.Join(' ', tokens.Take(len));
            string normalized = candidate.Replace(" ", "", StringComparison.Ordinal);

            foreach (AccessibleBay entry in accessibleBays)
            {
                string bayNameNorm = entry.Bay.Name.Replace(" ", "", StringComparison.Ordinal);
                if (bayNameNorm.Equals(normalized, StringComparison.OrdinalIgnoreCase))
                {
                    if (len > bestTokenCount)
                    {
                        bestMatch = entry;
                        bestTokenCount = len;
                    }
                    break;
                }
            }

            if (bestMatch is not null)
            {
                break;
            }
        }

        if (bestMatch is null)
        {
            return null;
        }

        int remaining = tokens.Count - bestTokenCount;
        int rack = 0;
        int? index = null;

        if (remaining >= 1)
        {
            // 1-based rack on the wire → 0-based internal. "Rack 0" is not a
            // thing users can type; reject it so off-by-one bugs surface loudly.
            if (!int.TryParse(tokens[bestTokenCount], out int rackOneBased) || rackOneBased < 1)
            {
                return null;
            }
            rack = rackOneBased - 1;
        }

        if (remaining >= 2)
        {
            // 1-based index on the wire → 0-based internal. Omitting the token
            // entirely keeps Index null (→ HandleStripMoveAsync appends).
            if (!int.TryParse(tokens[bestTokenCount + 1], out int indexOneBased) || indexOneBased < 1)
            {
                return null;
            }
            index = indexOneBased - 1;
        }

        if (remaining > 2)
        {
            return null;
        }

        return (bestMatch.Bay, bestMatch.Owner.Id, rack, index);
    }

    /// <summary>
    /// Resolves a slash-compound vStrips destination spec from a token sequence
    /// against the set of accessible bays. The dest-spec is
    /// <c>[FACILITY/]bay[/rack[/index]]</c> on the wire with <b>1-based</b> rack and index;
    /// this method returns the 0-based internal values. Bay names may contain
    /// spaces — anything before the first <c>/</c> (across all provided tokens,
    /// joined with spaces) is taken as the bay name; whitespace is stripped
    /// before comparing against accessible bay names case-insensitively.
    ///
    /// <para>A spec whose first segment names an accessible facility resolves
    /// against that facility's bays only. Any other spec is a bare bay, as
    /// vNAS ATCTrainer scenarios write it (<c>STRIP Local</c>): it resolves
    /// against the position's own bays, never an external facility's, and
    /// resolves to nothing when it matches a bay in more than one own facility.</para>
    ///
    /// <para><c>TokensConsumed</c> is the number of leading input tokens the
    /// dest-spec ate, so callers that have trailing arguments (SEP label,
    /// SEPE new-label, SEPD locator) can slice them off via
    /// <c>tokens.Skip(result.Value.TokensConsumed)</c>.</para>
    ///
    /// Returns <c>null</c> on an unknown bay, missing rack when required,
    /// malformed rack/index, or sub-1 rack/index tokens.
    /// </summary>
    public static (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? ResolveStripDest(
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> accessibleBays
    )
    {
        if (tokens.Count == 0 || accessibleBays.Count == 0)
        {
            return null;
        }

        // Peel the optional leading FACILITY/ qualifier off token 0. It has to come
        // off the raw string rather than the token list because a bay name may
        // contain spaces: "O90/BAY Sutro/1/1" tokenizes as ["O90/BAY", "Sutro/1/1"],
        // so the qualifier and the first word of the bay share a token. A token 0
        // with no slash, or whose text before the first slash names no accessible
        // facility ("Local/2"), starts a bare bay spec.
        if (FacilityQualifier(tokens[0], accessibleBays) is not { } facilityId)
        {
            return ResolveBareBay(tokens, [.. accessibleBays.Where(b => !b.IsExternal)]);
        }
        var facilityBays = accessibleBays.Where(b => b.Owner.Id.Equals(facilityId, StringComparison.OrdinalIgnoreCase)).ToList();

        string remainderHead = tokens[0][(facilityId.Length + 1)..];
        bool droppedLeadingToken = remainderHead.Length == 0;
        List<string> inner = droppedLeadingToken ? [.. tokens.Skip(1)] : [remainderHead, .. tokens.Skip(1)];
        (AccessibleBay Bay, int Rack, int? Index, int TokensConsumed)? resolved = ResolveBayWithinFacility(inner, facilityBays);
        if (resolved is null)
        {
            return null;
        }

        int consumed = resolved.Value.TokensConsumed + (droppedLeadingToken ? 1 : 0);
        return (resolved.Value.Bay.Bay, resolved.Value.Bay.Owner.Id, resolved.Value.Rack, resolved.Value.Index, consumed);
    }

    /// <summary>
    /// The facility a destination spec's first token names: the text before its
    /// first <c>/</c> when that names a facility among <paramref name="accessibleBays"/>'
    /// owners, else <c>null</c> (a bare bay spec).
    /// </summary>
    public static string? FacilityQualifier(string firstToken, IReadOnlyList<AccessibleBay> accessibleBays)
    {
        int qualifierSlash = firstToken.IndexOf('/');
        if (qualifierSlash <= 0)
        {
            return null;
        }

        string prefix = firstToken[..qualifierSlash];
        return accessibleBays.Any(b => b.Owner.Id.Equals(prefix, StringComparison.OrdinalIgnoreCase)) ? prefix : null;
    }

    /// <summary>
    /// A bare <c>bay[/rack[/index]]</c> spec against <paramref name="candidateBays"/>, one owning facility at a
    /// time: <see cref="ResolveStripDest"/> passes the position's own bays, SCAN the external ones. A name that
    /// resolves in more than one candidate facility is ambiguous and resolves to <c>null</c>.
    /// </summary>
    public static (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? ResolveBareBay(
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> candidateBays
    )
    {
        List<string> all = [.. tokens];
        (AccessibleBay Bay, int Rack, int? Index, int TokensConsumed)? found = null;
        foreach (IGrouping<string, AccessibleBay> facility in candidateBays.GroupBy(b => b.Owner.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (ResolveBayWithinFacility(all, [.. facility]) is not { } match)
            {
                continue;
            }
            if (found is not null)
            {
                return null;
            }
            found = match;
        }

        return found is { } m ? (m.Bay.Bay, m.Bay.Owner.Id, m.Rack, m.Index, m.TokensConsumed) : null;
    }

    /// <summary>
    /// The unqualified half of <see cref="ResolveStripDest"/>: matches
    /// <c>bay[/rack[/index]]</c> across <paramref name="tokens"/> against a single
    /// facility's bays. Anything before the first <c>/</c> (across all tokens,
    /// joined with spaces) is the bay name; whitespace is stripped before the
    /// case-insensitive comparison.
    /// </summary>
    private static (AccessibleBay Bay, int Rack, int? Index, int TokensConsumed)? ResolveBayWithinFacility(
        List<string> tokens,
        IReadOnlyList<AccessibleBay> accessibleBays
    )
    {
        if (tokens.Count == 0)
        {
            return null;
        }

        // Find the first token containing '/'. Tokens before it (plus any part
        // of that token before the slash) form the bay name; the slash tail
        // goes on to parse as rack/index.
        int slashTokIdx = -1;
        int slashCharIdx = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            int idx = tokens[i].IndexOf('/');
            if (idx >= 0)
            {
                slashTokIdx = i;
                slashCharIdx = idx;
                break;
            }
        }

        string bayPart;
        string tail;
        int tokensConsumed;
        if (slashTokIdx < 0)
        {
            bayPart = string.Join(' ', tokens);
            tail = "";
            tokensConsumed = tokens.Count;
        }
        else
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < slashTokIdx; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(tokens[i]);
            }
            if (slashCharIdx > 0)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }
                sb.Append(tokens[slashTokIdx], 0, slashCharIdx);
            }
            bayPart = sb.ToString();
            tail = tokens[slashTokIdx][slashCharIdx..];
            tokensConsumed = slashTokIdx + 1;
        }

        if (bayPart.Length == 0)
        {
            return null;
        }

        string bayNorm = bayPart.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        AccessibleBay? match = null;
        foreach (AccessibleBay entry in accessibleBays)
        {
            string entryNorm = entry.Bay.Name.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
            if (entryNorm == bayNorm)
            {
                match = entry;
                break;
            }
        }
        if (match is null)
        {
            return null;
        }

        int rack = 0;
        int? index = null;
        if (tail.Length > 0)
        {
            string[] parts = tail.Split('/');
            // tail starts with "/", so parts[0] is empty; parts[1] = rack, parts[2] = index.
            if (parts.Length is < 2 or > 3)
            {
                return null;
            }
            if (!int.TryParse(parts[1], out int rWire) || rWire < 1)
            {
                return null;
            }
            rack = rWire - 1;
            if (parts.Length >= 3)
            {
                if (!int.TryParse(parts[2], out int iWire) || iWire < 1)
                {
                    return null;
                }
                index = iWire - 1;
            }
        }

        return (match, rack, index, tokensConsumed);
    }

    // ── Field formatters (exposed for tests) ─────────────────────

    /// <summary>
    /// Strip-field equipment format: "{CWT}/{baseType}/{suffix}", e.g.
    /// "C/B763/L" for a 767 with CWT C, DME/TCAS suffix. Drops the CWT prefix
    /// when unknown and drops the "/{suffix}" tail when the aircraft has no
    /// equipment suffix. Uses <see cref="AircraftFlightPlan.BaseAircraftType"/>
    /// (the *filed* type) — strips are flight-plan-driven, so blanking the type
    /// in the FP editor blanks the equipment column too.
    /// </summary>
    internal static string FormatEquipment(AircraftState ac)
    {
        string baseType = ac.FlightPlan.BaseAircraftType;
        string suffix = ac.FlightPlan.EquipmentSuffix ?? "";
        string? cwt = WakeTurbulenceData.GetCwt(baseType);
        string withSuffix = string.IsNullOrEmpty(suffix) ? baseType : $"{baseType}/{suffix}";
        return string.IsNullOrEmpty(cwt) ? withSuffix : $"{cwt}/{withSuffix}";
    }

    internal static string FormatBeacon(uint beacon)
    {
        if (beacon == 0)
        {
            return "";
        }
        // SimulationWorld.GenerateBeaconCode already stores the code as a decimal
        // integer whose digits are each in 0..7 (e.g. 3447). The strip label is the
        // digit pattern as assigned, zero-padded to 4 chars — NOT a base conversion
        // to octal (which would turn 3447 into 6567 and mislabel every strip).
        return beacon.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats a print-time session clock (<see cref="SimScenarioState.SimTimeUtc"/>) as <c>HHmm</c>
    /// for the Proposed Departure Time field. The clock is anchored at the session start and advances with
    /// the scenario, so the same strip reprints the same text on a rewind or a reconstruction.
    /// </summary>
    internal static string FormatProposedDepartureTime(DateTime simTimeUtc) =>
        simTimeUtc.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats a filed cruise altitude for the strip's requested-altitude box and any
    /// other CRC field that follows the same convention. Delegates to the shared
    /// <see cref="FlightPlanAltitude.Format"/> so IFR/VFR/OTP all use one rendering.
    /// </summary>
    public static string FormatRequestedAltitude(PlannedAltitude altitude) => FlightPlanAltitude.Format(altitude);

    /// <summary>
    /// Formats the arrival's ETA as <c>HHmm</c>: the print-time session clock
    /// (<see cref="SimScenarioState.SimTimeUtc"/>) plus <paramref name="minutesUntilArrival"/>.
    /// </summary>
    internal static string FormatEta(DateTime simTimeUtc, double minutesUntilArrival)
    {
        if (minutesUntilArrival < 0)
        {
            minutesUntilArrival = 0;
        }
        DateTime eta = simTimeUtc.AddMinutes(minutesUntilArrival);
        return eta.ToString("HHmm", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Packs destination + remarks into arrival-strip field 9 with a <c>\n</c>
    /// separator when both are present. Client splits on the separator so row 3
    /// can be reserved for remarks (per CRC reference docs/crc/img/arrival-strip.png
    /// where the last row shows "KBOS ○NEW PILOT" = destination + remark token).
    /// </summary>
    internal static string FormatDestRemarks(AircraftState ac)
    {
        string head = ac.FlightPlan.Destination ?? "";
        string remarks = ac.FlightPlan.Remarks ?? "";
        if (string.IsNullOrEmpty(remarks))
        {
            return head;
        }
        if (string.IsNullOrEmpty(head))
        {
            return "\n" + remarks;
        }
        return head + "\n" + remarks;
    }

    /// <summary>
    /// Packs departure + route + destination + remarks into departure-strip
    /// field 9 with a <c>\n</c> between the route/dest head and the remarks
    /// tail. The route text starts with the departure airport and ends with
    /// the destination airport per CRC convention (docs/crc/img/departure-strip.png,
    /// e.g. "KBOS CELTK6 CELTK FRILL TUSKY N261A JOOPY***EGLL"). Departure
    /// and destination are only prepended/appended when <see cref="AircraftState.Route"/>
    /// doesn't already start/end with them, so scenarios that ship the route
    /// already wrapped with the airports don't get doubled labels.
    /// The client uses the newline separator to keep remarks on row 3 and wrap
    /// the route across rows 1-2 (or across all 3 rows when no remarks are
    /// present).
    /// </summary>
    internal static string FormatRouteField(AircraftState ac)
    {
        string route = (ac.FlightPlan.Route ?? "").Trim();
        string departure = (ac.FlightPlan.Departure ?? "").Trim();
        string destination = (ac.FlightPlan.Destination ?? "").Trim();

        string head = route;
        if (!string.IsNullOrEmpty(departure) && !StartsWithToken(head, departure))
        {
            head = string.IsNullOrEmpty(head) ? departure : departure + " " + head;
        }
        if (!string.IsNullOrEmpty(destination) && !EndsWithToken(head, destination))
        {
            head = string.IsNullOrEmpty(head) ? destination : head + " " + destination;
        }

        string remarks = ac.FlightPlan.Remarks ?? "";
        if (string.IsNullOrEmpty(remarks))
        {
            return head;
        }
        if (string.IsNullOrEmpty(head))
        {
            return "\n" + remarks;
        }
        return head + "\n" + remarks;
    }

    /// <summary>
    /// True when <paramref name="text"/> begins with <paramref name="token"/>
    /// followed by whitespace or end-of-string — avoids mistaking "KBOSTON" for
    /// a prepended "KBOS" departure airport.
    /// </summary>
    private static bool StartsWithToken(string text, string token)
    {
        if (!text.StartsWith(token, StringComparison.Ordinal))
        {
            return false;
        }
        return text.Length == token.Length || char.IsWhiteSpace(text[token.Length]);
    }

    /// <summary>
    /// True when <paramref name="text"/> ends with <paramref name="token"/>
    /// preceded by whitespace or start-of-string — mirror of
    /// <see cref="StartsWithToken"/> for the destination airport.
    /// </summary>
    private static bool EndsWithToken(string text, string token)
    {
        if (!text.EndsWith(token, StringComparison.Ordinal))
        {
            return false;
        }
        int before = text.Length - token.Length;
        return before == 0 || char.IsWhiteSpace(text[before - 1]);
    }

    // ── Private helpers (callers already hold the gate) ─────────

    /// <summary>
    /// A print marks both: the item, so a receiver has the payload, and the full state, so it learns which printer
    /// queue or rack the id now sits in — the items-then-full-state order every strip broadcast uses. Marked for a
    /// repeat request that found the strip already there too, since that is what the callers push.
    /// </summary>
    private static void MarkPrinted(FlightStripState state, string stripId)
    {
        state.Changes.MarkChanged(stripId);
        state.Changes.MarkFullState();
    }

    private static List<string> EnsureRack(FlightStripState state, string bayId, int rack)
    {
        if (!state.Bays.TryGetValue(bayId, out Dictionary<string, List<string>[]>? racks))
        {
            racks = [];
            state.Bays[bayId] = racks;
        }

        string key = rack.ToString(CultureInfo.InvariantCulture);
        if (!racks.TryGetValue(key, out List<string>[]? rackRows))
        {
            rackRows =
            [
                [],
            ];
            racks[key] = rackRows;
        }

        if (rackRows.Length == 0)
        {
            racks[key] =
            [
                [],
            ];
            rackRows = racks[key];
        }

        return rackRows[0];
    }

    /// <summary>
    /// Takes a strip id out of every bay row holding it and reports the rows it was actually removed from, so a
    /// caller that closed a gap in them can rewrite the records behind it.
    /// </summary>
    private static List<(string BayId, int Rack)> RemoveFromAllBaysLocked(FlightStripState state, string stripId)
    {
        var vacated = new List<(string BayId, int Rack)>();
        foreach ((string bayId, Dictionary<string, List<string>[]> racks) in state.Bays)
        {
            foreach ((string rackKey, List<string>[] rackRows) in racks)
            {
                foreach (List<string> row in rackRows)
                {
                    if (row.Remove(stripId))
                    {
                        vacated.Add((bayId, int.Parse(rackKey, System.Globalization.CultureInfo.InvariantCulture)));
                    }
                }
            }
        }

        return vacated;
    }

    /// <summary>
    /// Rewrites the slot every record in one rack row caches, so each names the position it actually holds. The row is
    /// the source of truth for placement; the cached copy is what the position-ordered picks read, so an insert or a
    /// removal that shifts the row has to move the copies with it. A record already naming its slot is left alone.
    /// </summary>
    private static void SyncPlacementRecords(FlightStripState state, string bayId, int rack)
    {
        if (!state.Bays.TryGetValue(bayId, out Dictionary<string, List<string>[]>? racks))
        {
            return;
        }

        string key = rack.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!racks.TryGetValue(key, out List<string>[]? rackRows) || rackRows.Length == 0)
        {
            return;
        }

        // Only row 0 is resynced: every rack holds exactly one row, because EnsureRack creates the rack with one row and
        // every placement goes through it, and a record's slot (bay, rack, index) has no row to name a second one by.
        List<string> row = rackRows[0];
        for (int index = 0; index < row.Count; index++)
        {
            if (!state.Items.TryGetValue(row[index], out StripItemRecord? record))
            {
                continue;
            }
            if (string.Equals(record.BayId, bayId, StringComparison.Ordinal) && (record.Rack == rack) && (record.Index == index))
            {
                continue;
            }

            state.Items[row[index]] = record with { BayId = bayId, Rack = rack, Index = index };
        }
    }

    /// <summary>
    /// Rewrites the records of every row <see cref="RemoveFromAllBaysLocked"/> closed a gap in, and re-sorts each that is
    /// auto-sorted: a separator that left merges the segments on both sides of it into one run.
    /// </summary>
    private static void SyncVacatedRows(FlightStripState state, List<(string BayId, int Rack)> vacated)
    {
        foreach ((string bayId, int rack) in vacated)
        {
            SyncPlacementRecords(state, bayId, rack);
            ResortRackIfAuto(state, bayId, rack);
        }
    }

    private static void RemoveFromPrinterQueuesLocked(FlightStripState state, string stripId)
    {
        state.DeparturePrinterQueue.Remove(stripId);
        state.ArrivalPrinterQueue.Remove(stripId);
    }
}

internal static partial class StripMutationsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Ink stroke on {StripId} refused: {Refusal}")]
    internal static partial void InkStrokeOnRefused(this ILogger logger, string stripId, string refusal);
}

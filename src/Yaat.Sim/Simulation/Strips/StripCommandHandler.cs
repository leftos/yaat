using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Simulation.Strips;

/// <summary>
/// What a strip verb answers: the verdict, and — for a verb that creates an item under a minted id (<c>SEP</c>,
/// <c>HSC</c>, <c>SCAN</c>, <c>BLANK</c>) — the id it minted or reused. Null for every other strip verb and for a refusal; the
/// router bakes a non-null one onto the record so replay creates the item under the same id.
/// </summary>
internal sealed record StripApplyResult(CommandResult Result, string? StripId);

/// <summary>
/// Single dispatch point for every canonical strip command — STRIP, AN, STRIPD, STRIPO,
/// HSC, HSA, HSD, HSM, HSO, HSS, SEP, SEPD, SEPE, SEPM, RACKSORT, BLANK, BLANKD, BLANKM. Handlers mutate the engine's
/// <see cref="SimulationEngine.Strips"/> through <see cref="StripMutations"/>, which records what they touched in
/// <see cref="FlightStripState.Changes"/>; the host drains that and broadcasts. The bay and position lookups are the
/// <see cref="ArtccConfigResolver"/> extensions over <see cref="SimScenarioState.ArtccConfig"/>, so the verbs decide
/// from engine state alone and every run kind reaches the same verdict.
/// </summary>
internal static class StripCommandHandler
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripCommandHandler");

    /// <summary>
    /// Applies one strip verb. <paramref name="bakedStripId"/> is the id a creating verb minted at the live run,
    /// replayed from the record so the item is created under it; null on a fresh action, where the verb mints its own
    /// and reports it back for the router to bake.
    /// </summary>
    internal static StripApplyResult Handle(SimulationEngine engine, ParsedCommand parsed, string callsign, string? bakedStripId)
    {
        try
        {
            return parsed switch
            {
                StripMoveCommand cmd => Verdict(HandleStripMove(engine, callsign, cmd)),
                StripScanCommand cmd => HandleStripScan(engine, callsign, cmd, bakedStripId),
                StripAnnotateCommand cmd => Verdict(HandleStripAnnotate(engine, callsign, cmd)),
                StripDeleteCommand cmd => Verdict(HandleStripDelete(engine, callsign, cmd)),
                StripOffsetCommand cmd => Verdict(HandleStripOffset(engine, callsign, cmd)),
                HalfStripCreateCommand cmd => HandleHalfStripCreate(engine, callsign, cmd, bakedStripId),
                HalfStripAmendCommand cmd => Verdict(HandleHalfStripAmend(engine, callsign, cmd)),
                HalfStripDeleteCommand cmd => Verdict(HandleHalfStripDelete(engine, callsign, cmd)),
                HalfStripMoveCommand cmd => Verdict(HandleHalfStripMove(engine, callsign, cmd)),
                HalfStripOffsetCommand cmd => Verdict(HandleHalfStripOffset(engine, callsign, cmd)),
                HalfStripSlideCommand cmd => Verdict(HandleHalfStripSlide(engine, callsign, cmd)),
                SeparatorCreateCommand cmd => HandleSeparatorCreate(engine, cmd, bakedStripId),
                SeparatorDeleteCommand cmd => Verdict(HandleSeparatorDelete(engine, cmd)),
                SeparatorEditCommand cmd => Verdict(HandleSeparatorEdit(engine, cmd)),
                SeparatorMoveCommand cmd => Verdict(HandleSeparatorMove(engine, cmd)),
                RackSortCommand cmd => Verdict(HandleRackSort(engine, cmd)),
                BlankCreateCommand cmd => HandleBlankCreate(engine, cmd, bakedStripId),
                BlankDeleteCommand cmd => Verdict(HandleBlankDelete(engine, cmd)),
                BlankMoveCommand cmd => Verdict(HandleBlankMove(engine, cmd)),
                _ => Verdict(new CommandResult(false, "Unknown strip command")),
            };
        }
        catch (Exception ex)
        {
            Log.StripCommandHandlerThrewForCallsign(ex, parsed.GetType().Name, callsign);
            return Verdict(new CommandResult(false, $"Strip command error: {ex.Message}"));
        }
    }

    /// <summary>A verb that mints no id: the verdict alone.</summary>
    private static StripApplyResult Verdict(CommandResult result) => new(result, null);

    // ── Full strips ───────────────────────────────────────────────

    private static CommandResult HandleStripMove(SimulationEngine engine, string callsign, StripMoveCommand cmd)
    {
        // Optional leading STRIP_<id> token: strips-tab and translator paths
        // emit it so a scanned copy <c>STRIP_{callsign}_{shortGuid}</c> can be
        // moved without colliding with the original. Terminal users keep
        // typing <c>STRIP bay/rack/index</c> and resolve via callsign.
        string? explicitId = null;
        IReadOnlyList<string> dstTokens = cmd.Tokens;
        if ((cmd.Tokens.Count > 0) && StripPreconditions.IsFullStripId(cmd.Tokens[0]))
        {
            explicitId = cmd.Tokens[0];
            dstTokens = [.. cmd.Tokens.Skip(1)];
        }

        if ((explicitId is null) && string.IsNullOrEmpty(callsign))
        {
            return new CommandResult(false, "STRIP requires an aircraft selection");
        }

        (StripBayConfig? bay, string? facilityId, int rack, int? indexOrNull, string? destError) = StripPreconditions.ResolveMoveDestination(
            engine.Scenario?.ArtccConfig,
            engine.Scenario?.StudentPosition?.Callsign,
            dstTokens
        );
        if ((destError is not null) || (bay is null) || (facilityId is null))
        {
            return new CommandResult(false, destError ?? "Unknown strip bay");
        }

        // STRIP moves an existing flight strip; it never fabricates one. Both the
        // id-form and the bare-callsign form require the target to already exist.
        // A bare-callsign STRIP for an aircraft with no strip — e.g. an arrival,
        // whose strip is keyed ARRIVAL_{callsign} rather than STRIP_{callsign} —
        // previously synthesized an empty phantom DepartureStrip and reported
        // success, which was the source of the issue #278 "Move All to Bay" spam.
        string stripId = explicitId ?? $"STRIP_{callsign}";
        if (!engine.Strips.Items.ContainsKey(stripId))
        {
            return new CommandResult(false, explicitId is not null ? $"No flight strip {stripId}" : $"No flight strip for {callsign}");
        }
        FlightStripState state = engine.Strips;

        // Index omitted → append to the tail of the rack (CRC bottom-up FIFO:
        // the new strip lands at the first available bottom slot). Resolved
        // under the state gate so concurrent STRIP requests don't race.
        int index;
        lock (state.Gate)
        {
            if (indexOrNull is int explicitIndex)
            {
                index = explicitIndex;
            }
            else
            {
                // Compute the append index (tail of the rack). Read directly to
                // avoid EnsureRack's side effect — a rack that doesn't exist yet
                // means index 0. rackRows is List<string>[] so check Length, not
                // Count (Count on an array only resolves to the LINQ extension).
                int currentCount = 0;
                if (
                    state.Bays.TryGetValue(bay.Id, out Dictionary<string, List<string>[]>? racks)
                    && racks.TryGetValue(rack.ToString(System.Globalization.CultureInfo.InvariantCulture), out List<string>[]? rackRows)
                    && rackRows.Length > 0
                )
                {
                    currentCount = rackRows[0].Count;
                }
                // If the strip is already in this rack, moving "to the end" is
                // relative to the other N-1 strips, not N (the source slot
                // will vacate). RemoveFromAllBaysLocked runs before the insert
                // inside MoveStripToBayRack, so subtract 1 when already present.
                bool alreadyInThisRack =
                    state.Items.TryGetValue(stripId, out StripItemRecord? existingRecord)
                    && string.Equals(existingRecord.BayId, bay.Id, StringComparison.Ordinal)
                    && existingRecord.Rack == rack;
                index = alreadyInThisRack && currentCount > 0 ? currentCount - 1 : currentCount;
            }

            // Existence is guaranteed by the guard above; update the record's
            // facility in place (never synthesize) — MoveStripToBayRack writes
            // the slot. The TryGetValue guards only against a concurrent
            // removal between the guard and this lock.
            if (state.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                state.Items[stripId] = existing with { FacilityId = facilityId };
            }
        }

        int? insertedAt = StripMutations.MoveStripToBayRack(state, stripId, bay.Id, rack, index);

        // Task #19 — push-warning for external bays. If the destination bay is
        // owned by another facility (IsExternal=true) and no connected CRC
        // controller is staffed at a position in that facility, the pushed
        // strip has no receiver. Surface this via the command-result message
        // so the pushing client sees it in the status bar / terminal log.
        string dest = FormatResolvedSlot(bay.Name, rack, index, indexOrNull is null, SlotTheSortMovedTo(state, stripId, insertedAt));
        AccessibleBay? accessibleEntry = ResolveAccessibleBays(engine).FirstOrDefault(a => a.Bay.Id == bay.Id);
        if (accessibleEntry is { IsExternal: true } && !AnyControllerStaffsFacility(engine, accessibleEntry.Owner.Id))
        {
            return new CommandResult(true, $"Strip moved to {dest} — WARNING: no controller connected at {accessibleEntry.Owner.Id}");
        }
        return new CommandResult(true, $"Strip moved to {dest}");
    }

    /// <summary>
    /// A SCAN destination: a qualified spec resolves as STRIP's does; a bare one names a bay of an external facility,
    /// since a scan sends a copy to another facility, and resolves to nothing when two external facilities share the name.
    /// </summary>
    private static (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? ResolveScanDest(
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> accessible
    ) =>
        ((tokens.Count > 0) && (StripMutations.FacilityQualifier(tokens[0], accessible) is null))
            ? StripMutations.ResolveBareBay(tokens, [.. accessible.Where(b => b.IsExternal)])
            : StripMutations.ResolveStripDest(tokens, accessible);

    /// <summary>
    /// SCAN — copies the aircraft's full strip into an external facility's bay
    /// while leaving the original strip in place. Differs from STRIP (which
    /// relocates) so the originating controller keeps the working copy on
    /// their rack while the receiving facility gets a coordination preview.
    ///
    /// The destination must be marked <c>IsExternal</c> on the resolved
    /// <see cref="AccessibleBay"/>; in-facility moves should use STRIP. The
    /// copy gets a fresh id <c>STRIP_{callsign}_{guid}</c> (keeps the STRIP_
    /// prefix so vStrips renders it as a regular full strip; suffix lets
    /// multiple SCANs to the same bay stack as distinct copies). Each scan
    /// is independent — no cascade on STRIPD, no annotation sync, no
    /// canonical-command path to delete a copy directly (the receiving CRC
    /// vStrips can drop it via its own DeleteStripItem).
    /// </summary>
    private static StripApplyResult HandleStripScan(SimulationEngine engine, string callsign, StripScanCommand cmd, string? bakedStripId)
    {
        if (string.IsNullOrEmpty(callsign))
        {
            return Verdict(new CommandResult(false, "SCAN requires an aircraft selection"));
        }

        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return Verdict(new CommandResult(false, "No accessible strip bays for current position"));
        }

        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = ResolveScanDest(cmd.Tokens, accessible);
        if (resolved is null)
        {
            return Verdict(new CommandResult(false, $"Unknown strip bay or invalid rack/index: {string.Join(' ', cmd.Tokens)}"));
        }

        (StripBayConfig? bay, string? facilityId, int rack, int? indexOrNull, int _) = resolved.Value;
        if (rack < 0 || rack >= bay.NumberOfRacks)
        {
            return Verdict(new CommandResult(false, $"Rack {rack + 1} out of range (bay {bay.Name} has {bay.NumberOfRacks} racks)"));
        }

        AccessibleBay? accessibleEntry = accessible.FirstOrDefault(a => a.Bay.Id == bay.Id);
        if (accessibleEntry is not { IsExternal: true })
        {
            return Verdict(new CommandResult(false, $"SCAN destination must be an external bay (use STRIP for in-facility moves)"));
        }

        string sourceStripId = $"STRIP_{callsign}";
        FlightStripState state = engine.Strips;

        // A run that already holds the recorded copy — a snapshot-based restore the record is re-applied over —
        // must not stack a second one under a fresh id; the print is idempotent, like a recorded strip request's.
        if (bakedStripId is not null && state.Items.ContainsKey(bakedStripId))
        {
            return new StripApplyResult(new CommandResult(true, "Strip already scanned"), bakedStripId);
        }

        string copyId;
        int index;
        StripItemRecord copyRecord;
        lock (state.Gate)
        {
            if (!state.Items.TryGetValue(sourceStripId, out StripItemRecord? source))
            {
                return Verdict(new CommandResult(false, $"No flight strip for {callsign} to scan"));
            }

            if (indexOrNull is int explicitIndex)
            {
                index = explicitIndex;
            }
            else
            {
                // Append-to-tail: read current rack count without going through
                // EnsureRack (which mutates). The copy is always fresh, so no
                // "already in this rack" subtraction like HandleStripMoveAsync.
                int currentCount = 0;
                if (
                    state.Bays.TryGetValue(bay.Id, out Dictionary<string, List<string>[]>? racks)
                    && racks.TryGetValue(rack.ToString(System.Globalization.CultureInfo.InvariantCulture), out List<string>[]? rackRows)
                    && rackRows.Length > 0
                )
                {
                    currentCount = rackRows[0].Count;
                }
                index = currentCount;
            }

            // The id the live run drew, or a fresh one keyed on callsign + short guid suffix. Keeping the
            // STRIP_ prefix lets vStrips reuse its full-strip rendering path;
            // the suffix is what differentiates copies and prevents collision
            // with the canonical STRIP_{callsign} record.
            copyId = bakedStripId ?? StripMutations.NewScanStripId(callsign, state);

            // Deep-copy FieldValues — StripItemRecord stores it as string[] (mutable),
            // so a shared reference would let later annotations on either strip leak
            // into the other. The ink is carried as is: it is immutable, and a later
            // stroke on either strip builds a new value for that strip alone.
            copyRecord = new StripItemRecord(
                copyId,
                callsign,
                source.Type,
                source.IsOffset,
                [.. source.FieldValues],
                facilityId,
                bay.Id,
                rack,
                index,
                source.Ink
            );
            state.Items[copyId] = copyRecord;
        }

        int? insertedAt = StripMutations.MoveStripToBayRack(state, copyId, bay.Id, rack, index);

        string dest = FormatResolvedSlot(bay.Name, rack, index, indexOrNull is null, SlotTheSortMovedTo(state, copyId, insertedAt));
        if (!AnyControllerStaffsFacility(engine, accessibleEntry.Owner.Id))
        {
            return new StripApplyResult(
                new CommandResult(true, $"Strip scanned to {dest} — WARNING: no controller connected at {accessibleEntry.Owner.Id}"),
                copyId
            );
        }
        return new StripApplyResult(new CommandResult(true, $"Strip scanned to {dest}"), copyId);
    }

    /// <summary>
    /// Formats the final resolved slot as a user-facing destination string —
    /// <c>"Ground 1/2/3"</c>. When <paramref name="appended"/> is true the
    /// wire omitted the index so the server picked the bottom-up
    /// first-available slot; append <c>" (appended)"</c> so the terminal
    /// makes that distinction clear. <paramref name="sortedTo"/> is the slot an
    /// auto-sorted rack's sort moved the strip to (null when it did not move it);
    /// that slot is named instead, marked <c>" (auto-sorted)"</c>.
    /// </summary>
    private static string FormatResolvedSlot(string bayName, int rack, int resolvedIndex, bool appended, int? sortedTo)
    {
        if (sortedTo is int landed)
        {
            return $"{bayName}/{rack + 1}/{landed + 1} (auto-sorted)";
        }

        string wire = $"{bayName}/{rack + 1}/{resolvedIndex + 1}";
        return appended ? $"{wire} (appended)" : wire;
    }

    /// <summary>
    /// The slot an auto-sorted rack's sort moved a strip to after <see cref="StripMutations.MoveStripToBayRack"/>
    /// inserted it at <paramref name="insertedAt"/>, or null when the sort left it there or its rack is not sorted. The
    /// comparison is with the clamped insertion slot, not the slot asked for: an index past the top is clamped, and a
    /// clamp is not a sort.
    /// </summary>
    private static int? SlotTheSortMovedTo(FlightStripState state, string stripId, int? insertedAt) =>
        (StripMutations.AutoSortedIndexOf(state, stripId) is int landed) && (landed != insertedAt) ? landed : null;

    /// <summary>
    /// True when at least one attended CRC position sits in <paramref name="facilityId"/>. Used to decide whether a
    /// strip pushed to an external bay has a live receiver; a false return yields a client-visible push warning, and a
    /// session with nobody signed on (a Yaat-only room) always returns false — the trainer alone cannot receive their
    /// own push.
    ///
    /// <para>
    /// Attendance is the recorded derivation of the room's CRC clients, so every run kind answers this the same way;
    /// secondary positions are not in it, so a controller who staffs the receiving facility only as a secondary reads
    /// as absent here.
    /// </para>
    /// </summary>
    private static bool AnyControllerStaffsFacility(SimulationEngine engine, string facilityId)
    {
        if (string.IsNullOrEmpty(facilityId) || engine.Scenario?.ArtccConfig is not { } config)
        {
            return false;
        }

        return engine.Attendance.PositionIds.Any(id => string.Equals(config.FindPosition(id).FacilityId, facilityId, StringComparison.Ordinal));
    }

    private static CommandResult HandleStripAnnotate(SimulationEngine engine, string callsign, StripAnnotateCommand cmd)
    {
        // Id-form: <c>AN STRIP_{id} 3 RV</c> targets a specific strip (e.g.
        // a scanned copy that shares its callsign with the original).
        // Terminal entry uses the bare <c>AN 3 RV</c> form keyed by callsign.
        FlightStripState state = engine.Strips;
        string stripId;
        bool isIdForm = cmd.StripId is not null;
        if (isIdForm)
        {
            stripId = cmd.StripId!;
        }
        else
        {
            if (string.IsNullOrEmpty(callsign))
            {
                return new CommandResult(false, "AN requires an aircraft selection");
            }
            stripId = $"STRIP_{callsign}";
        }

        // A strip must be filed into a bay before it can be annotated — real vStrips edits
        // annotation boxes in a bay; the printer view only offers "Move to Bay". Rejecting here
        // (rather than silently mutating an unfiled strip) surfaces the "still in the printer"
        // state instead of hiding it.
        string? guardError = StripMustBeInBayError(state, stripId, callsign, isIdForm);
        if (guardError is not null)
        {
            return new CommandResult(false, guardError);
        }

        // CRC vStrips convention: pressing Shift+/ inserts a checkmark (U+2713)
        // per docs/crc/vstrips.md:130. Replace every '?' in the annotation text
        // with '✓' so both the inline editor UI (which sends AN with the raw
        // character) and terminal input ('AN 3 ?') get the same substitution.
        string? text = cmd.Text?.Replace('?', '✓');

        StripItemRecord? updated = StripMutations.SetAnnotationBox(state, stripId, cmd.Box, text);
        if (updated is null)
        {
            return new CommandResult(false, $"Invalid annotation box {cmd.Box}");
        }

        string desc = string.IsNullOrEmpty(text) ? $"Box {cmd.Box} cleared" : $"Box {cmd.Box}: {text}";
        return new CommandResult(true, desc);
    }

    private static CommandResult HandleStripDelete(SimulationEngine engine, string callsign, StripDeleteCommand cmd)
    {
        // Id-form (<c>STRIPD STRIP_{id}</c>) targets a specific full strip —
        // the only way to address a scanned copy <c>STRIP_{callsign}_{short}</c>
        // without removing the original. Bare <c>STRIPD</c> resolves via the
        // selected callsign (terminal entry).
        string? stripId = cmd.StripId;
        if (stripId is null)
        {
            if (string.IsNullOrEmpty(callsign))
            {
                return new CommandResult(false, "STRIPD requires an aircraft selection");
            }
            stripId = $"STRIP_{callsign}";
        }

        if (!StripMutations.DeleteStrip(engine.Strips, stripId))
        {
            return new CommandResult(false, cmd.StripId is not null ? $"No flight strip {stripId}" : $"No flight strip for {callsign}");
        }

        return new CommandResult(true, $"Flight strip {stripId} deleted");
    }

    private static CommandResult HandleStripOffset(SimulationEngine engine, string callsign, StripOffsetCommand cmd)
    {
        string? stripId = cmd.StripId;
        bool isIdForm = stripId is not null;
        if (stripId is null)
        {
            if (string.IsNullOrEmpty(callsign))
            {
                return new CommandResult(false, "STRIPO requires an aircraft selection");
            }
            stripId = $"STRIP_{callsign}";
        }

        // Offset slides a strip within its rack — meaningless for a strip that isn't filed into a
        // bay yet, so reject it in the printer for the same reason as annotation (above).
        string? guardError = StripMustBeInBayError(engine.Strips, stripId, callsign, isIdForm);
        if (guardError is not null)
        {
            return new CommandResult(false, guardError);
        }

        bool? result = StripMutations.ToggleOffset(engine.Strips, stripId);
        if (result is null)
        {
            return new CommandResult(false, cmd.StripId is not null ? $"No flight strip {stripId}" : $"No flight strip for {callsign}");
        }

        return new CommandResult(true, result.Value ? "Offset on" : "Offset off");
    }

    /// <summary>
    /// Guard for full-strip operations that only make sense once a strip is filed into a bay
    /// (annotation, offset). Returns an error message when the strip is missing or still in the
    /// printer (<see cref="StripItemRecord.BayId"/> empty), or null when it's in a bay. The label
    /// tracks the id-form vs callsign-form entry so the message matches the user's input.
    /// </summary>
    private static string? StripMustBeInBayError(FlightStripState state, string stripId, string callsign, bool isIdForm) =>
        StripPreconditions.MustBeInBay(
            state.Items.TryGetValue(stripId, out StripItemRecord? record) ? record.BayId ?? "" : null,
            stripId,
            callsign,
            isIdForm
        );

    // ── Half-strip create / amend / delete ────────────────────────

    private static StripApplyResult HandleHalfStripCreate(SimulationEngine engine, string callsign, HalfStripCreateCommand cmd, string? bakedStripId)
    {
        (StripBayConfig? Bay, string? OwnerFacilityId, string? Error) resolved = ResolveBayByName(engine, cmd.FacilityId, cmd.BayName);
        if (resolved.Error is not null)
        {
            return Verdict(new CommandResult(false, resolved.Error));
        }

        StripBayConfig bay = resolved.Bay!;
        string ownerFacilityId = resolved.OwnerFacilityId!;
        int rack = cmd.Rack ?? 0;
        if (StripPreconditions.RackOutOfRange(bay, rack) is { } rackError)
        {
            return Verdict(new CommandResult(false, rackError));
        }

        IReadOnlyList<string> userLines = cmd.Lines ?? [];
        int totalLines = StripPreconditions.HalfStripLineCount(callsign, userLines.Count);
        if (StripPreconditions.LineCapError("HSC", totalLines) is { } lineError)
        {
            return Verdict(new CommandResult(false, lineError));
        }

        // A run that already holds the recorded half strip — a snapshot-based restore the record is re-applied
        // over — keeps the one it has rather than creating a second under a fresh id.
        if (bakedStripId is not null && engine.Strips.Items.ContainsKey(bakedStripId))
        {
            return new StripApplyResult(new CommandResult(true, $"Half-strip already at {bay.Name}/{rack + 1}"), bakedStripId);
        }

        // An empty half-strip is permitted — context-menu "Add half-strip"
        // creates one with no callsign and no lines so the controller can
        // fill the 3×2 inline cell grid afterwards. The fields array always
        // has at least one (empty) slot so the LookupKey resolution path
        // doesn't trip on a zero-length array.
        string[] fields = totalLines == 0 ? [string.Empty] : BuildHalfStripLines(callsign, userLines, totalLines);
        string stripId = bakedStripId ?? StripMutations.NewHalfStripId(engine.Strips);
        var record = new StripItemRecord(
            stripId,
            string.IsNullOrEmpty(callsign) ? null : callsign,
            StripMutations.HalfStripLeft,
            false,
            fields,
            ownerFacilityId,
            bay.Id,
            rack,
            0
        );

        FlightStripState strips = engine.Strips;
        lock (strips.Gate)
        {
            strips.Items[stripId] = record;
        }
        StripMutations.AppendStripToBay(strips, bay.Id, rack, stripId);

        return new StripApplyResult(new CommandResult(true, $"Half-strip created at {bay.Name}/{rack + 1}"), stripId);
    }

    private static string[] BuildHalfStripLines(string callsign, IReadOnlyList<string> userLines, int totalLines)
    {
        string[] fields = new string[totalLines];
        int idx = 0;
        if (!string.IsNullOrEmpty(callsign))
        {
            fields[idx++] = callsign;
        }

        for (int i = 0; i < userLines.Count; i++, idx++)
        {
            fields[idx] = userLines[i];
        }

        return fields;
    }

    private static CommandResult HandleHalfStripAmend(SimulationEngine engine, string callsign, HalfStripAmendCommand cmd)
    {
        (string? BayId, string Suffix, string? Error) scope = ResolveOptionalBayScope(engine, cmd.FacilityId, cmd.BayName);
        if (scope.Error is not null)
        {
            return new CommandResult(false, scope.Error);
        }

        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        (string? LookupKey, string[]? NewFields, string? Error) decisionResult = DecideAmendFields(callsign, tokens);
        if (decisionResult.Error is not null)
        {
            return new CommandResult(false, decisionResult.Error);
        }

        string lookupKey = decisionResult.LookupKey!;
        string[] newFields = decisionResult.NewFields!;

        if (StripPreconditions.LineCapError("HSA", newFields.Length) is { } lineError)
        {
            return new CommandResult(false, lineError);
        }

        List<StripItemRecord> matches = FindHalfStripMatches(engine, lookupKey, scope.BayId, cmd.Rack);
        string? matchErr = SingleMatchOrError(matches, lookupKey, scope.Suffix);
        if (matchErr is not null)
        {
            return new CommandResult(false, matchErr);
        }

        StripItemRecord? updated = StripMutations.UpdateStripFields(engine.Strips, matches[0].Id, newFields);
        if (updated is null)
        {
            return new CommandResult(false, "Half-strip disappeared during amend");
        }

        return new CommandResult(true, $"Half-strip '{lookupKey}' amended");
    }

    /// <summary>
    /// Resolves the HSA lookup key and replacement lines. The <c>HSTRIP_</c> id form
    /// is always a literal replacement (key = id, lines = the remaining tokens) no
    /// matter which aircraft is selected — the strips UI and the CRC translator
    /// send the full FieldValues, callsign line included. The callsign-prepend
    /// convenience applies only to the aircraft-scoped text shorthand.
    /// </summary>
    private static (string? LookupKey, string[]? NewFields, string? Error) DecideAmendFields(string callsign, IReadOnlyList<string> tokens)
    {
        bool headIsStripId = tokens.Count > 0 && tokens[0].StartsWith("HSTRIP_", StringComparison.Ordinal);
        if (string.IsNullOrEmpty(callsign) || headIsStripId)
        {
            if (tokens.Count == 0)
            {
                return (null, null, "HSA requires a lookup key (and at least one replacement line)");
            }
            if (tokens.Count == 1)
            {
                return (null, null, "HSA needs at least one replacement line after the key");
            }

            string lookup = tokens[0];
            string[] fields = new string[tokens.Count - 1];
            for (int i = 1; i < tokens.Count; i++)
            {
                fields[i - 1] = tokens[i];
            }
            return (lookup, fields, null);
        }

        string[] scoped = new string[tokens.Count + 1];
        scoped[0] = callsign;
        for (int i = 0; i < tokens.Count; i++)
        {
            scoped[i + 1] = tokens[i];
        }
        return (callsign, scoped, null);
    }

    private static CommandResult HandleHalfStripDelete(SimulationEngine engine, string callsign, HalfStripDeleteCommand cmd)
    {
        (string? BayId, string Suffix, string? Error) scope = ResolveOptionalBayScope(engine, cmd.FacilityId, cmd.BayName);
        if (scope.Error is not null)
        {
            return new CommandResult(false, scope.Error);
        }

        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        string lookupKey;
        if (string.IsNullOrEmpty(callsign))
        {
            if (tokens.Count != 1)
            {
                return new CommandResult(false, "HSD requires exactly one lookup key in global mode");
            }
            lookupKey = tokens[0];
        }
        else
        {
            lookupKey = tokens.Count == 1 ? tokens[0] : callsign;
        }

        List<StripItemRecord> matches = FindHalfStripMatches(engine, lookupKey, scope.BayId, cmd.Rack);
        string? matchErr = SingleMatchOrError(matches, lookupKey, scope.Suffix);
        if (matchErr is not null)
        {
            return new CommandResult(false, matchErr);
        }

        StripMutations.DeleteStrip(engine.Strips, matches[0].Id);
        return new CommandResult(true, $"Half-strip '{lookupKey}' deleted");
    }

    // ── Half-strip move / offset / slide ──────────────────────────

    private static CommandResult HandleHalfStripMove(SimulationEngine engine, string callsign, HalfStripMoveCommand cmd)
    {
        if (cmd.Tokens.Count == 0)
        {
            return new CommandResult(false, "HSM requires a destination bay");
        }

        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return new CommandResult(false, "No accessible strip bays for current position");
        }

        // Walk backward from the end: the destination spec ends with the last
        // token (which contains a slash for rack/index). Try the smallest
        // suffix that resolves as a valid bay/rack/index — this lets multi-word
        // bays like "Local 1" round-trip through whitespace tokenization.
        StripBayConfig? destBay = null;
        int destRack = 0;
        int? destIndex = null;
        int destStartIdx = -1;
        for (int suffixLen = 1; suffixLen <= cmd.Tokens.Count; suffixLen++)
        {
            var candidate = new List<string>(cmd.Tokens.Skip(cmd.Tokens.Count - suffixLen));
            (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
                candidate,
                accessible
            );
            if (resolved is not null && resolved.Value.TokensConsumed == suffixLen)
            {
                destBay = resolved.Value.Bay;
                destRack = resolved.Value.Rack;
                destIndex = resolved.Value.Index;
                destStartIdx = cmd.Tokens.Count - suffixLen;
                break;
            }
        }

        if (destBay is null)
        {
            return new CommandResult(false, $"Unknown strip bay or invalid rack/index: {string.Join(' ', cmd.Tokens)}");
        }
        if (StripPreconditions.RackOutOfRange(destBay, destRack) is { } rackError)
        {
            return new CommandResult(false, rackError);
        }

        // Leading tokens (everything before the destination) carry the optional
        // source-bay scope and the optional lookup key.
        var leading = cmd.Tokens.Take(destStartIdx).ToList();
        string? srcBayId = null;
        string srcSuffix = "";
        int? srcRack = null;
        string? lookupKey = null;
        if (leading.Count == 1)
        {
            lookupKey = leading[0];
        }
        else if (leading.Count >= 2)
        {
            // Forward-greedy: peel off a source-bay-spec from the front. The
            // smallest match that leaves exactly one trailing token (the
            // lookup key) wins. Source-bay-spec must not include an explicit
            // index (it scopes the lookup, not the destination).
            bool matched = false;
            for (int srcLen = 1; srcLen < leading.Count; srcLen++)
            {
                var srcCandidate = leading.Take(srcLen).ToList();
                (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? srcResolved = StripMutations.ResolveStripDest(
                    srcCandidate,
                    accessible
                );
                if (
                    srcResolved is not null
                    && srcResolved.Value.TokensConsumed == srcLen
                    && srcResolved.Value.Index is null
                    && leading.Count - srcLen == 1
                )
                {
                    srcBayId = srcResolved.Value.Bay.Id;
                    srcRack = srcResolved.Value.Rack;
                    srcSuffix = $" in {srcResolved.Value.Bay.Name}";
                    lookupKey = leading[^1];
                    matched = true;
                    break;
                }
            }
            if (!matched)
            {
                return new CommandResult(false, $"Could not resolve HSM source/key tokens: {string.Join(' ', leading)}");
            }
        }

        lookupKey ??= string.IsNullOrEmpty(callsign) ? null : callsign;
        if (string.IsNullOrEmpty(lookupKey))
        {
            return new CommandResult(false, "HSM requires a lookup key or an aircraft selection");
        }

        List<StripItemRecord> matches = FindHalfStripMatches(engine, lookupKey, srcBayId, srcRack);
        string? matchErr = SingleMatchOrError(matches, lookupKey, srcSuffix);
        if (matchErr is not null)
        {
            return new CommandResult(false, matchErr);
        }

        int resolvedDestIndex = destIndex ?? 0;
        int? insertedAt = StripMutations.MoveStripToBayRack(engine.Strips, matches[0].Id, destBay.Id, destRack, resolvedDestIndex);

        string dest = FormatResolvedSlot(
            destBay.Name,
            destRack,
            resolvedDestIndex,
            appended: destIndex is null,
            SlotTheSortMovedTo(engine.Strips, matches[0].Id, insertedAt)
        );
        return new CommandResult(true, $"Half-strip '{lookupKey}' moved to {dest}");
    }

    private static CommandResult HandleHalfStripOffset(SimulationEngine engine, string callsign, HalfStripOffsetCommand cmd)
    {
        (string? BayId, string Suffix, string? Error) scope = ResolveOptionalBayScope(engine, cmd.FacilityId, cmd.BayName);
        if (scope.Error is not null)
        {
            return new CommandResult(false, scope.Error);
        }

        string? lookupKey = cmd.LookupKey ?? (string.IsNullOrEmpty(callsign) ? null : callsign);
        if (string.IsNullOrEmpty(lookupKey))
        {
            return new CommandResult(false, "HSO requires a lookup key or an aircraft selection");
        }

        List<StripItemRecord> matches = FindHalfStripMatches(engine, lookupKey, scope.BayId, cmd.Rack);
        string? matchErr = SingleMatchOrError(matches, lookupKey, scope.Suffix);
        if (matchErr is not null)
        {
            return new CommandResult(false, matchErr);
        }

        bool? newValue = StripMutations.ToggleOffset(engine.Strips, matches[0].Id);
        return new CommandResult(true, newValue == true ? $"Half-strip '{lookupKey}' offset on" : $"Half-strip '{lookupKey}' offset off");
    }

    private static CommandResult HandleHalfStripSlide(SimulationEngine engine, string callsign, HalfStripSlideCommand cmd)
    {
        (string? BayId, string Suffix, string? Error) scope = ResolveOptionalBayScope(engine, cmd.FacilityId, cmd.BayName);
        if (scope.Error is not null)
        {
            return new CommandResult(false, scope.Error);
        }

        string? lookupKey = cmd.LookupKey ?? (string.IsNullOrEmpty(callsign) ? null : callsign);
        if (string.IsNullOrEmpty(lookupKey))
        {
            return new CommandResult(false, "HSS requires a lookup key or an aircraft selection");
        }

        List<StripItemRecord> matches = FindHalfStripMatches(engine, lookupKey, scope.BayId, cmd.Rack);
        string? matchErr = SingleMatchOrError(matches, lookupKey, scope.Suffix);
        if (matchErr is not null)
        {
            return new CommandResult(false, matchErr);
        }

        StripItemRecord existing = matches[0];
        int newType = existing.Type == StripMutations.HalfStripLeft ? StripMutations.HalfStripRight : StripMutations.HalfStripLeft;
        StripMutations.UpdateStripType(engine.Strips, existing.Id, newType);
        return new CommandResult(true, $"Half-strip '{lookupKey}' slid {(newType == StripMutations.HalfStripRight ? "right" : "left")}");
    }

    // ── Separators ────────────────────────────────────────────────

    private static StripApplyResult HandleSeparatorCreate(SimulationEngine engine, SeparatorCreateCommand cmd, string? bakedStripId)
    {
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return Verdict(new CommandResult(false, "No accessible strip bays for current position"));
        }

        // Greedy longest-prefix bay match (like STRIP), then rack + index + optional label.
        (StripBayConfig? bay, string? facilityId, int rack, int? indexOrNull, string? label, string? err) = ParseSeparatorPosition(
            tokens,
            accessible
        );
        if (err is not null)
        {
            return Verdict(new CommandResult(false, err));
        }

        if (bay is null || facilityId is null)
        {
            return Verdict(new CommandResult(false, "Separator position resolution failed"));
        }

        if (rack < 0 || rack >= bay.NumberOfRacks)
        {
            return Verdict(new CommandResult(false, $"Rack {rack + 1} out of range (bay {bay.Name} has {bay.NumberOfRacks} racks)"));
        }

        // A run that already holds the recorded separator — a snapshot-based restore the record is re-applied
        // over — keeps the one it has rather than creating a second under a fresh id.
        if (bakedStripId is not null && engine.Strips.Items.ContainsKey(bakedStripId))
        {
            return new StripApplyResult(new CommandResult(true, "Separator already placed"), bakedStripId);
        }

        // Index omitted → append at the rack tail (visual top). Empty-rack
        // add-menu intent: stack a new separator above existing strips.
        int index = indexOrNull ?? CurrentRackCount(engine.Strips, bay.Id, rack);
        string stripId = bakedStripId ?? StripMutations.NewSeparatorId(engine.Strips);
        var record = new StripItemRecord(
            stripId,
            null,
            StripMutations.TypeFor(cmd.Style),
            false,
            label is null ? [] : [label],
            facilityId!,
            bay.Id,
            rack,
            index
        );

        FlightStripState strips = engine.Strips;
        lock (strips.Gate)
        {
            strips.Items[stripId] = record;
        }
        int? insertedAt = StripMutations.MoveStripToBayRack(strips, stripId, bay.Id, rack, index);

        string loc = FormatResolvedSlot(bay.Name, rack, index, appended: false, SlotTheSortMovedTo(strips, stripId, insertedAt));
        return new StripApplyResult(
            new CommandResult(true, label is null ? $"Separator created at {loc}" : $"Separator '{label}' created at {loc}"),
            stripId
        );
    }

    private static (StripBayConfig? Bay, string? FacilityId, int Rack, int? IndexOrNull, string? Label, string? Err) ParseSeparatorPosition(
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> accessible
    )
    {
        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
            tokens,
            accessible
        );
        if (resolved is null)
        {
            return (null, null, 0, null, null, $"Unknown strip bay or invalid position: {string.Join(' ', tokens)}");
        }
        // Caller (HandleSeparatorCreateAsync) resolves indexOrNull to either
        // the explicit slot or the rack tail (visual top). Pulling the
        // append default into the handler keeps this static helper free of
        // FlightStripState dependencies.
        (StripBayConfig? bay, string? facilityId, int rack, int? indexOrNull, int consumed) = resolved.Value;
        var trailing = tokens.Skip(consumed).ToList();
        string? label = trailing.Count == 0 ? null : string.Join(' ', trailing);
        return (bay, facilityId, rack, indexOrNull, label, null);
    }

    private static CommandResult HandleSeparatorDelete(SimulationEngine engine, SeparatorDeleteCommand cmd)
    {
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        if (tokens.Count == 0)
        {
            return new CommandResult(false, "SEPD requires a locator");
        }

        // Id form: a single SEP_<guid> token deletes by stripId. Symmetric
        // with the SEPE id form so the inline-edit / drag-delete UI doesn't
        // need to derive bay/rack/index for a separator it already has the
        // record for.
        if (
            tokens.Count == 1
            && tokens[0].StartsWith("SEP_", StringComparison.Ordinal)
            && engine.Strips.Items.TryGetValue(tokens[0], out StripItemRecord? byId)
        )
        {
            if (!StripMutations.IsSeparator(byId.Type))
            {
                return new CommandResult(false, $"Strip '{tokens[0]}' is not a separator");
            }
            StripMutations.DeleteStrip(engine.Strips, tokens[0]);
            return new CommandResult(true, "Separator deleted");
        }

        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return new CommandResult(false, "No accessible strip bays for current position");
        }

        (string? StripId, string? Error) match = FindSeparatorToDelete(engine, tokens, accessible);
        if (match.Error is not null)
        {
            return new CommandResult(false, match.Error);
        }

        StripMutations.DeleteStrip(engine.Strips, match.StripId!);
        return new CommandResult(true, "Separator deleted");
    }

    private static (string? StripId, string? Error) FindSeparatorToDelete(
        SimulationEngine engine,
        IReadOnlyList<string> tokens,
        IReadOnlyList<AccessibleBay> accessible
    )
    {
        // Wire: SEPD bay[/rack] label-or-1-based-index. Dest-spec covers the
        // leading bay/rack; everything after it is the locator (label-first,
        // 1-based index fallback for numeric-only).
        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
            tokens,
            accessible
        );
        if (resolved is null)
        {
            return (null, $"Unknown strip bay or invalid position: {string.Join(' ', tokens)}");
        }
        (StripBayConfig? bay, string _, int rack, int? _, int consumed) = resolved.Value;
        var trailing = tokens.Skip(consumed).ToList();
        if (trailing.Count == 0)
        {
            return (null, "SEPD requires a label or 1-based position after bay[/rack]");
        }
        string locator = string.Join(' ', trailing);

        // Label match (case-insensitive) wins over position.
        foreach (StripItemRecord item in engine.Strips.Items.Values)
        {
            if (!StripMutations.IsSeparator(item.Type))
            {
                continue;
            }
            if (!string.Equals(item.BayId, bay.Id, StringComparison.Ordinal) || item.Rack != rack)
            {
                continue;
            }
            if (item.FieldValues.Length == 0)
            {
                continue;
            }
            if (string.Equals(item.FieldValues[0], locator, StringComparison.OrdinalIgnoreCase))
            {
                return (item.Id, null);
            }
        }

        // Position fallback: numeric locator (1-based on the wire).
        if (int.TryParse(locator, out int posWire) && posWire >= 1)
        {
            int pos = posWire - 1;
            foreach (StripItemRecord item in engine.Strips.Items.Values)
            {
                if (!StripMutations.IsSeparator(item.Type))
                {
                    continue;
                }
                if (string.Equals(item.BayId, bay.Id, StringComparison.Ordinal) && item.Rack == rack && item.Index == pos)
                {
                    return (item.Id, null);
                }
            }
        }

        return (null, $"No separator matching {locator}");
    }

    /// <summary>
    /// Returns the current strip count in <c>Bays[bayId][rack][0]</c> — i.e.
    /// the index at which the next "append" insert lands. 0 when the rack
    /// doesn't exist yet. Used by SEP / BLANK / HSC create paths to resolve
    /// "no index given → top of rack" without racing against concurrent
    /// inserts (the value is captured under the state gate via the caller's
    /// MoveStripToBayRack invocation, which clamps out-of-range indices).
    /// </summary>
    private static int CurrentRackCount(FlightStripState state, string bayId, int rack)
    {
        lock (state.Gate)
        {
            if (!state.Bays.TryGetValue(bayId, out Dictionary<string, List<string>[]>? racks))
            {
                return 0;
            }
            string key = rack.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!racks.TryGetValue(key, out List<string>[]? rackRows) || rackRows.Length == 0)
            {
                return 0;
            }
            return rackRows[0].Count;
        }
    }

    /// <summary>
    /// Reads the strip id at <c>Bays[bayId][rack][0][index]</c>, ignoring
    /// the rack-row inner array shape (every existing rack uses a single
    /// row at index 0). Returns null when the bay/rack doesn't exist or the
    /// index is out of range — callers turn that into a user-facing error.
    /// </summary>
    private static string? ResolveStripIdAt(FlightStripState state, string bayId, int rack, int index)
    {
        lock (state.Gate)
        {
            if (!state.Bays.TryGetValue(bayId, out Dictionary<string, List<string>[]>? racks))
            {
                return null;
            }
            string key = rack.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!racks.TryGetValue(key, out List<string>[]? rackRows) || rackRows.Length == 0)
            {
                return null;
            }
            List<string> row = rackRows[0];
            if (index < 0 || index >= row.Count)
            {
                return null;
            }
            return row[index];
        }
    }

    /// <summary>
    /// SEPE bay rack locator newLabel…
    ///   locator = old label (matched case-insensitively against FieldValues[0])
    ///           OR a 1-based slot index fallback.
    /// Replaces the prior client-side delete+create pattern so the edit is a
    /// single atomic mutation under the state gate — no broadcast gap, no
    /// race with concurrent moves.
    /// </summary>
    private static CommandResult HandleSeparatorEdit(SimulationEngine engine, SeparatorEditCommand cmd)
    {
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        if (tokens.Count == 0)
        {
            return new CommandResult(false, "SEPE requires a locator and a new label");
        }

        // Two locator forms: "SEPE <stripId> <newLabel>" (id-by-prefix; the
        // separator's id always starts with "SEP_") and the original
        // positional "SEPE bay/rack/index <newLabel>". The id form lets the
        // inline-edit TextBox dispatch without re-resolving rack/index — a
        // remote move between keystrokes can't desync the lookup.
        string stripId;
        string newLabel;
        if (tokens[0].StartsWith("SEP_", StringComparison.Ordinal) && engine.Strips.Items.ContainsKey(tokens[0]))
        {
            stripId = tokens[0];
            newLabel = tokens.Count > 1 ? string.Join(' ', tokens.Skip(1)) : "";
        }
        else
        {
            if (tokens.Count < 2)
            {
                return new CommandResult(false, "SEPE requires bay/rack/index and a new label");
            }

            IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
            if (accessible.Count == 0)
            {
                return new CommandResult(false, "No accessible strip bays for current position");
            }

            (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
                tokens,
                accessible
            );
            if (resolved is null)
            {
                return new CommandResult(false, $"Unknown strip bay or invalid position: {string.Join(' ', tokens)}");
            }
            (StripBayConfig? bay, string _, int rack, int? indexOrNull, int consumed) = resolved.Value;
            if (indexOrNull is not int index)
            {
                return new CommandResult(false, "SEPE requires an explicit slot index — use bay/rack/index");
            }
            var newLabelTokens = tokens.Skip(consumed).ToList();
            if (newLabelTokens.Count == 0)
            {
                return new CommandResult(false, "SEPE requires a new label after bay/rack/index");
            }
            newLabel = string.Join(' ', newLabelTokens);

            // Locate the separator at the given position by walking the bay rack array, the source of truth for
            // placement; each record's Rack/Index is the copy the row mutations keep in step with it.
            string? resolvedStripId = ResolveStripIdAt(engine.Strips, bay.Id, rack, index);
            if (resolvedStripId is null)
            {
                return new CommandResult(false, $"No separator at {bay.Name} rack {rack + 1} index {index + 1}");
            }
            stripId = resolvedStripId;
        }

        if (!engine.Strips.Items.TryGetValue(stripId, out StripItemRecord? atSlot) || !StripMutations.IsSeparator(atSlot.Type))
        {
            return new CommandResult(false, $"No separator with id '{stripId}'");
        }

        FlightStripState strips = engine.Strips;
        lock (strips.Gate)
        {
            if (!strips.Items.TryGetValue(stripId, out StripItemRecord? existing))
            {
                return new CommandResult(false, "Separator disappeared during edit");
            }
            string[] fields = existing.FieldValues.Length > 0 ? [.. existing.FieldValues] : new string[1];
            fields[0] = newLabel;
            strips.Items[existing.Id] = existing with { FieldValues = fields };
            // Edited here rather than through a mutation, so the edit marks its own id.
            strips.Changes.MarkChanged(existing.Id);
        }

        if (!strips.Items.ContainsKey(stripId))
        {
            return new CommandResult(false, "Separator disappeared during edit");
        }

        return new CommandResult(true, $"Separator relabeled to '{newLabel}'");
    }

    /// <summary>
    /// SEPM: relocate a separator to a new bay/rack/index by stripId.
    /// True move (delete from current row, insert at destination) so the
    /// existing label and style stick — replaces the prior client-side
    /// "drag = delete + recreate" pattern that duplicated the separator.
    /// </summary>
    private static CommandResult HandleSeparatorMove(SimulationEngine engine, SeparatorMoveCommand cmd)
    {
        if (string.IsNullOrEmpty(cmd.StripId))
        {
            return new CommandResult(false, "SEPM requires a strip id");
        }
        if (!engine.Strips.Items.TryGetValue(cmd.StripId, out StripItemRecord? existing))
        {
            return new CommandResult(false, $"No strip with id '{cmd.StripId}'");
        }
        if (!StripMutations.IsSeparator(existing.Type))
        {
            return new CommandResult(false, $"Strip '{cmd.StripId}' is not a separator");
        }

        if (ResolveMoveByIdDest(engine, cmd.DestTokens) is not { } target)
        {
            return new CommandResult(false, $"Unknown strip bay or invalid rack/index: {string.Join(' ', cmd.DestTokens)}");
        }
        (StripBayConfig bayCfg, int destRack, int? destIndex) = target;
        if (destIndex is not int index)
        {
            return new CommandResult(false, "SEPM destination requires bay/rack/index (rack and index 1-based)");
        }
        if (StripPreconditions.RackOutOfRange(bayCfg, destRack) is { } rackError)
        {
            return new CommandResult(false, rackError);
        }

        // The move keeps the record's BayId/Rack/Index naming the slot it landed in, so other lookups see no stale
        // facility or position.
        int? insertedAt = StripMutations.MoveStripToBayRack(engine.Strips, cmd.StripId, bayCfg.Id, destRack, index);

        string dest = FormatResolvedSlot(bayCfg.Name, destRack, index, appended: false, SlotTheSortMovedTo(engine.Strips, cmd.StripId, insertedAt));
        return new CommandResult(true, $"Separator moved to {dest}");
    }

    /// <summary>The bay, 0-based rack and optional index a SEPM or BLANKM destination names, resolved whole; null when it does not.</summary>
    private static (StripBayConfig Bay, int Rack, int? Index)? ResolveMoveByIdDest(SimulationEngine engine, IReadOnlyList<string> tokens)
    {
        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if ((StripMutations.ResolveStripDest(tokens, accessible) is not { } dest) || (dest.TokensConsumed != tokens.Count))
        {
            return null;
        }

        return (dest.Bay, dest.Rack, dest.Index);
    }

    /// <summary>
    /// RACKSORT: turns a rack's auto-sort on (sorting it at once) or off (leaving every strip where it is). The flag is
    /// bay layout, shared by every viewer of the bay.
    /// </summary>
    private static CommandResult HandleRackSort(SimulationEngine engine, RackSortCommand cmd)
    {
        (StripBayConfig? bay, string? ownerFacilityId, string? err) = ResolveBayByName(engine, cmd.FacilityId, cmd.BayName);
        if (err is not null)
        {
            return new CommandResult(false, err);
        }

        StripBayConfig bayCfg = bay!;
        if (cmd.Rack < 0 || cmd.Rack >= bayCfg.NumberOfRacks)
        {
            return new CommandResult(false, $"Rack {cmd.Rack + 1} out of range (bay {bayCfg.Name} has {bayCfg.NumberOfRacks} racks)");
        }

        StripMutations.SetRackAutoSort(engine.Strips, bayCfg.Id, cmd.Rack, cmd.On);
        return new CommandResult(true, $"Rack {ownerFacilityId}/{bayCfg.Name}/{cmd.Rack + 1} auto-sort {(cmd.On ? "on" : "off")}");
    }

    // ── Blanks ────────────────────────────────────────────────────

    private static StripApplyResult HandleBlankCreate(SimulationEngine engine, BlankCreateCommand cmd, string? bakedStripId)
    {
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];

        // A run that already holds the recorded blank — a snapshot-based restore the record is re-applied over —
        // keeps the one it has, and a deferred BLANK re-fired over strips a rewind did not reset does too: its
        // dispatch bakes the id it derives, so the blank is found rather than placed again. Without the guard a
        // re-mint would draw the *next* counter value (the counter is snapshotted too) and stack a second blank
        // beside the restored one.
        if (bakedStripId is not null && engine.Strips.Items.ContainsKey(bakedStripId))
        {
            return new StripApplyResult(new CommandResult(true, "Blank strip already placed"), bakedStripId);
        }

        string stripId = bakedStripId ?? StripMutations.NewBlankId(engine.Strips);

        if (tokens.Count == 0)
        {
            var record = new StripItemRecord(stripId, null, StripMutations.BlankStripType, false, [], "", "", 0, 0);
            FlightStripState printerStrips = engine.Strips;
            lock (printerStrips.Gate)
            {
                printerStrips.Items[stripId] = record;
                printerStrips.DeparturePrinterQueue.Add(stripId);
                // Written here rather than through a mutation: the item carries the payload, the full state the
                // printer-queue membership.
                printerStrips.Changes.MarkChanged(stripId);
                printerStrips.Changes.MarkFullState();
            }

            return new StripApplyResult(new CommandResult(true, "Blank strip added to printer queue"), stripId);
        }

        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return Verdict(new CommandResult(false, "No accessible strip bays for current position"));
        }

        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
            tokens,
            accessible
        );
        if (resolved is null)
        {
            return Verdict(new CommandResult(false, $"Unknown strip bay or invalid position: {string.Join(' ', tokens)}"));
        }

        // Index omitted → append at the rack tail (visual top). Empty-rack
        // add-menu intent: stack a new blank above any existing strips.
        (StripBayConfig? bay, string? facilityId, int rack, int? indexOrNull, int _) = resolved.Value;
        if (rack < 0 || rack >= bay.NumberOfRacks)
        {
            return Verdict(new CommandResult(false, $"Rack {rack + 1} out of range (bay {bay.Name} has {bay.NumberOfRacks} racks)"));
        }
        int index = indexOrNull ?? CurrentRackCount(engine.Strips, bay.Id, rack);

        var bayRecord = new StripItemRecord(stripId, null, StripMutations.BlankStripType, false, [], facilityId, bay.Id, rack, index);
        FlightStripState strips = engine.Strips;
        lock (strips.Gate)
        {
            strips.Items[stripId] = bayRecord;
            // Written here rather than through a mutation, so it marks its own id; the move below marks the full state.
            strips.Changes.MarkChanged(stripId);
        }
        int? insertedAt = StripMutations.MoveStripToBayRack(strips, stripId, bay.Id, rack, index);

        string loc = FormatResolvedSlot(bay.Name, rack, index, appended: false, SlotTheSortMovedTo(strips, stripId, insertedAt));
        return new StripApplyResult(new CommandResult(true, $"Blank strip created at {loc}"), stripId);
    }

    private static CommandResult HandleBlankDelete(SimulationEngine engine, BlankDeleteCommand cmd)
    {
        IReadOnlyList<string> tokens = cmd.Tokens ?? [];
        if (tokens.Count == 0)
        {
            return new CommandResult(false, "BLANKD requires a bay name or strip id");
        }

        CommandResult? byIdResult = TryDeleteBlankById(engine.Strips, tokens);
        if (byIdResult is not null)
        {
            return byIdResult;
        }

        IReadOnlyList<AccessibleBay> accessible = ResolveAccessibleBays(engine);
        if (accessible.Count == 0)
        {
            return new CommandResult(false, "No accessible strip bays for current position");
        }

        (StripBayConfig Bay, string FacilityId, int Rack, int? Index, int TokensConsumed)? resolved = StripMutations.ResolveStripDest(
            tokens,
            accessible
        );
        if (resolved is null)
        {
            return new CommandResult(false, $"Unknown strip bay: {string.Join(' ', tokens)}");
        }

        (StripBayConfig? bay, string _, int rack, int? indexOrNull, int _) = resolved.Value;
        // A rack past the bay's count is a typo, not an empty slot: without this the pick below searches a rack that
        // cannot exist and answers "No blank strips in <bay>" — a message about the bay rather than the rack that was
        // asked for. Same text the BLANK create answers the same input with. The bay-only form resolves rack 0, which
        // every bay carries, so the guard never fires for it.
        if (rack < 0 || rack >= bay.NumberOfRacks)
        {
            return new CommandResult(false, $"Rack {rack + 1} out of range (bay {bay.Name} has {bay.NumberOfRacks} racks)");
        }

        // BLANKD bay vs bay/rack: a rack was typed iff the tokens carry more slashes than the optional
        // FACILITY/ qualifier accounts for (one when token 0 is qualified, none for a bare bay). The bay
        // name may share the qualifier's token ("OAK/Ground" / "Sutro/1/1"), so a token count cannot tell
        // the forms apart. The resolver returns rack = 0 both for "no rack" and for explicit "/1" (→ 0).
        int slashCount = tokens.Sum(tok => tok.Count(c => c == '/'));
        int qualifierSlashes = (StripMutations.FacilityQualifier(tokens[0], accessible) is null) ? 0 : 1;
        bool hasRackArg = slashCount > qualifierSlashes;
        _ = indexOrNull;

        StripItemRecord? target = PickBlank(engine.Strips, bay.Id, hasRackArg, rack);
        if (target is null)
        {
            return new CommandResult(false, $"No blank strips in {bay.Name}");
        }

        StripMutations.DeleteStrip(engine.Strips, target.Id);
        return new CommandResult(true, $"Blank strip deleted from {bay.Name}");
    }

    /// <summary>
    /// The id form of <c>BLANKD</c>: a single <c>BLANK_&lt;n&gt;</c> token deletes that specific blank strip wherever it
    /// lives — printer queue or bay rack. Symmetric with the SEPD/SEPE id forms so the printer-modal Delete button can
    /// remove a blank without a bay locator (printer-queue blanks have no bay). Null when the tokens are not an id of an
    /// existing strip, so the caller falls through to the bay form.
    /// </summary>
    private static CommandResult? TryDeleteBlankById(FlightStripState strips, IReadOnlyList<string> tokens)
    {
        if (
            (tokens.Count != 1)
            || !tokens[0].StartsWith("BLANK_", StringComparison.Ordinal)
            || !strips.Items.TryGetValue(tokens[0], out StripItemRecord? byId)
        )
        {
            return null;
        }

        if (byId.Type != StripMutations.BlankStripType)
        {
            return new CommandResult(false, $"Strip '{tokens[0]}' is not a blank");
        }

        StripMutations.DeleteStrip(strips, tokens[0]);
        return new CommandResult(true, "Blank strip deleted");
    }

    /// <summary>
    /// BLANKM: relocate a blank strip to a new bay/rack/index by stripId, out of a rack or a printer queue. The strip keeps
    /// its id, text and ink. No index appends at the rack's tail.
    /// </summary>
    private static CommandResult HandleBlankMove(SimulationEngine engine, BlankMoveCommand cmd)
    {
        if (!engine.Strips.Items.TryGetValue(cmd.StripId, out StripItemRecord? existing))
        {
            return new CommandResult(false, $"No strip with id '{cmd.StripId}'");
        }
        if (existing.Type != StripMutations.BlankStripType)
        {
            return new CommandResult(false, $"Strip '{cmd.StripId}' is not a blank strip");
        }

        if (ResolveMoveByIdDest(engine, cmd.DestTokens) is not { } target)
        {
            return new CommandResult(false, $"Unknown strip bay or invalid rack/index: {string.Join(' ', cmd.DestTokens)}");
        }
        (StripBayConfig bayCfg, int destRack, int? destIndex) = target;
        if (StripPreconditions.RackOutOfRange(bayCfg, destRack) is { } rackError)
        {
            return new CommandResult(false, rackError);
        }

        // The move takes the strip out of its old row before it clamps the index, so an index past any row is the tail
        // even when the strip already sits in the target rack.
        int? insertedAt = StripMutations.MoveStripToBayRack(engine.Strips, cmd.StripId, bayCfg.Id, destRack, destIndex ?? int.MaxValue);
        if (insertedAt is not int landed)
        {
            return new CommandResult(false, $"No strip with id '{cmd.StripId}'");
        }

        int? sortedTo = SlotTheSortMovedTo(engine.Strips, cmd.StripId, insertedAt);
        string dest = FormatResolvedSlot(bayCfg.Name, destRack, landed, appended: destIndex is null, sortedTo);
        return new CommandResult(true, $"Blank strip moved to {dest}");
    }

    /// <summary>
    /// The blank a bay-form <c>BLANKD</c> deletes: the first blank in the bay (in the rack, when one was typed) by
    /// <see cref="PrecedesBlank"/>. The item store is a ConcurrentDictionary and enumerates in no stable order, so the
    /// pick has to be total-ordered by hand: a recording replays byte-for-byte only if the same blank is chosen every run.
    /// </summary>
    private static StripItemRecord? PickBlank(FlightStripState strips, string bayId, bool hasRackArg, int rack)
    {
        StripItemRecord? target = null;
        foreach (StripItemRecord item in strips.Items.Values)
        {
            if (item.Type != StripMutations.BlankStripType)
            {
                continue;
            }
            if (!string.Equals(item.BayId, bayId, StringComparison.Ordinal))
            {
                continue;
            }
            if (hasRackArg && item.Rack != rack)
            {
                continue;
            }
            if (PrecedesBlank(item, target))
            {
                target = item;
            }
        }

        return target;
    }

    /// <summary>
    /// The total order the no-rack <c>BLANKD</c> pick walks its candidates in: lowest rack, then lowest
    /// index, then ordinal id. The item store enumerates in no stable order, so only a total order makes two
    /// runs of the same recording delete the same blank.
    /// </summary>
    private static bool PrecedesBlank(StripItemRecord item, StripItemRecord? target)
    {
        if (target is null)
        {
            return true;
        }
        if (item.Rack != target.Rack)
        {
            return item.Rack < target.Rack;
        }
        if (item.Index != target.Index)
        {
            return item.Index < target.Index;
        }
        return string.CompareOrdinal(item.Id, target.Id) < 0;
    }

    // ── Helpers ───────────────────────────────────────────────────

    /// <summary>
    /// The bays a command from the student's position may target — command-targetable, not the position's own display
    /// set: a strips tab opened for another accessible facility addresses that facility's bays too. Empty without a
    /// scenario, an ARTCC configuration or a student position, exactly as an unknown ARTCC id was.
    /// </summary>
    private static IReadOnlyList<AccessibleBay> ResolveAccessibleBays(SimulationEngine engine)
    {
        if (engine.Scenario is not { ArtccConfig: { } config } scenario)
        {
            return [];
        }

        string positionCallsign = scenario.StudentPosition?.Callsign ?? "";
        return string.IsNullOrEmpty(positionCallsign) ? [] : config.GetAllCommandTargetableStripBays(positionCallsign);
    }

    private static (StripBayConfig? Bay, string? OwnerFacilityId, string? Error) ResolveBayByName(
        SimulationEngine engine,
        string facilityId,
        string bayName
    )
    {
        if (engine.Scenario is not { } scenario)
        {
            return (null, null, "No active scenario");
        }

        (AccessibleBay? resolved, string? error) = StripPreconditions.ResolveBay(
            scenario.ArtccConfig,
            scenario.StudentPosition?.Callsign,
            facilityId,
            bayName
        );
        return (resolved is null) ? (null, null, error) : (resolved.Bay, resolved.Owner.Id, null);
    }

    private static (string? BayId, string Suffix, string? Error) ResolveOptionalBayScope(SimulationEngine engine, string? facilityId, string? bayName)
    {
        if (facilityId is null || bayName is null)
        {
            return (null, "", null);
        }

        (StripBayConfig? Bay, string? OwnerFacilityId, string? Error) resolved = ResolveBayByName(engine, facilityId, bayName);
        if (resolved.Error is not null)
        {
            return (null, "", resolved.Error);
        }

        return (resolved.Bay!.Id, $" in {resolved.OwnerFacilityId} {resolved.Bay.Name}", null);
    }

    private static List<StripItemRecord> FindHalfStripMatches(SimulationEngine engine, string lookupKey, string? scopedBayId, int? scopedRack)
    {
        // Strip-id form: empty half-strips have no first-line text, so the
        // embedded vStrips UI emits the strip's id as the lookup key. Match
        // by Id directly, mirroring SEPD/BLANKD's id-prefix handling.
        bool lookupIsStripId = lookupKey.StartsWith("HSTRIP_", StringComparison.Ordinal);

        var matches = new List<StripItemRecord>();
        foreach (StripItemRecord item in engine.Strips.Items.Values)
        {
            if (item.Type != StripMutations.HalfStripLeft && item.Type != StripMutations.HalfStripRight)
            {
                continue;
            }
            if (lookupIsStripId)
            {
                if (!string.Equals(item.Id, lookupKey, StringComparison.Ordinal))
                {
                    continue;
                }
            }
            else
            {
                if (item.FieldValues.Length == 0)
                {
                    continue;
                }
                if (!string.Equals(item.FieldValues[0], lookupKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }
            if (scopedBayId is not null && !string.Equals(item.BayId, scopedBayId, StringComparison.Ordinal))
            {
                continue;
            }
            if (scopedRack is int r && item.Rack != r)
            {
                continue;
            }

            matches.Add(item);
        }

        return matches;
    }

    private static string? SingleMatchOrError(List<StripItemRecord> matches, string lookupKey, string scopeSuffix)
    {
        if (matches.Count == 0)
        {
            return $"No half-strip matching '{lookupKey}'{scopeSuffix}";
        }
        if (matches.Count > 1)
        {
            string locations = string.Join(", ", matches.Select(m => $"{m.BayId}/{m.Rack}"));
            return $"Multiple half-strips match '{lookupKey}' — specify bay: {locations}";
        }
        return null;
    }
}

internal static partial class StripCommandHandlerLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Strip command handler threw for {Type} callsign={Callsign}")]
    internal static partial void StripCommandHandlerThrewForCallsign(this ILogger logger, Exception ex, string type, string callsign);
}

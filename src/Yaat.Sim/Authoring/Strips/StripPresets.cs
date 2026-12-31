using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Strips;

namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// Reads a scenario aircraft's strip steps from its preset commands and writes them back. A preset is an owned step
/// when its whole command is one strip command in the editor's spelling (aircraft-scoped, not keyed, no bay-scoped or
/// <c>HSTRIP_</c> half-strip form, the arrival id for an arrival's full strip) with its time in the preset's time
/// offset; any other preset holding a strip command is an external step, which Write never touches. Ownership is
/// derived on every read from the parser's records (<see cref="CommandParser.ParseCompound"/>), never stored.
/// </summary>
public static class StripPresets
{
    private static readonly ILogger Log = SimLog.CreateLogger("StripPresets");

    /// <summary>The route and fix context a preset's command parses with, from the aircraft's filed plan.</summary>
    private static (string? Route, FixResolutionContext Context) Parsing(ScenarioAircraft aircraft) =>
        aircraft.FlightPlan is { } plan
            ? (plan.Route, new FixResolutionContext(plan.Destination, plan.Departure))
            : (null, FixResolutionContext.None);

    /// <summary>The step kind of every strip command record; a command not listed is not a strip command.</summary>
    private static readonly Dictionary<Type, StripStepKind> KindByRecord = new()
    {
        [typeof(StripMoveCommand)] = StripStepKind.Move,
        [typeof(StripAnnotateCommand)] = StripStepKind.Annotate,
        [typeof(StripOffsetCommand)] = StripStepKind.Offset,
        [typeof(StripDeleteCommand)] = StripStepKind.Delete,
        [typeof(HalfStripCreateCommand)] = StripStepKind.HalfCreate,
        [typeof(HalfStripAmendCommand)] = StripStepKind.HalfAmend,
        [typeof(HalfStripMoveCommand)] = StripStepKind.HalfMove,
        [typeof(HalfStripOffsetCommand)] = StripStepKind.HalfOffset,
        [typeof(HalfStripSlideCommand)] = StripStepKind.HalfSlide,
        [typeof(HalfStripDeleteCommand)] = StripStepKind.HalfDelete,
        [typeof(StripScanCommand)] = StripStepKind.Other,
        [typeof(SeparatorCreateCommand)] = StripStepKind.Other,
        [typeof(SeparatorDeleteCommand)] = StripStepKind.Other,
        [typeof(SeparatorEditCommand)] = StripStepKind.Other,
        [typeof(SeparatorMoveCommand)] = StripStepKind.Other,
        [typeof(RackSortCommand)] = StripStepKind.Other,
        [typeof(BlankCreateCommand)] = StripStepKind.Other,
        [typeof(BlankDeleteCommand)] = StripStepKind.Other,
        [typeof(BlankMoveCommand)] = StripStepKind.Other,
    };

    /// <summary>
    /// Reads the owned and external strip steps of an aircraft's own presets, in preset order. An external preset gives one
    /// step per strip command, in command order, each with its derived time, condition and whether it targets this strip.
    /// </summary>
    /// <param name="aircraft">The aircraft whose presets are read: its route, fix context and arrival id come from it.</param>
    /// <param name="primaryAirportId">The scenario's primary airport, which decides the arrival strip forms; null means no arrival.</param>
    /// <param name="bays">
    /// The bays the student position can target, which a bare bay spec (<c>STRIP Local</c>) resolves against as the engine
    /// does; with none, every spec reads as typed.
    /// </param>
    public static (IReadOnlyList<StripStep> Owned, IReadOnlyList<StripStep> External) Read(
        ScenarioAircraft aircraft,
        string? primaryAirportId,
        IReadOnlyList<AccessibleBay> bays
    )
    {
        (string? route, FixResolutionContext context) = Parsing(aircraft);
        var owner = new StripOwner(StripCommandText.ArrivalStripId(aircraft, primaryAirportId), aircraft.AircraftId.Trim(), bays);
        bool spawnsAtLoad = SimulationEngine.SpawnsAtLoad(aircraft);
        var owned = new List<StripStep>();
        var external = new List<StripStep>();
        for (int index = 0; index < aircraft.PresetCommands.Count; index++)
        {
            (StripStep? ownedStep, IReadOnlyList<StripStep> externalSteps) = Classify(
                aircraft.PresetCommands[index],
                route,
                context,
                owner,
                spawnsAtLoad
            );
            if (ownedStep is not null)
            {
                owned.Add(ownedStep with { PresetIndex = index });
            }
            else
            {
                external.AddRange(externalSteps.Select(s => s with { PresetIndex = index }));
            }
        }

        return (owned, external);
    }

    /// <summary>
    /// The aircraft's new preset list, from its own presets: every preset that is not an owned step kept as the same
    /// object in its order, and the owned block replaced by <paramref name="steps"/> sorted by time, then move,
    /// annotate, offset, delete (ties keep the given order), placed where the first owned preset stood or appended when
    /// there was none. A step whose <see cref="StripStep.PresetId"/> names an owned preset keeps that id and its
    /// extension data; every other step gets an id from <paramref name="idFactory"/>. The aircraft is left unchanged.
    /// </summary>
    /// <exception cref="ArgumentException">A step cannot be written (<see cref="StripCommandText.TryFormat"/>).</exception>
    public static List<PresetCommand> Write(
        ScenarioAircraft aircraft,
        string? primaryAirportId,
        IReadOnlyList<StripStep> steps,
        Func<string> idFactory
    )
    {
        ArgumentNullException.ThrowIfNull(idFactory);
        (string? route, FixResolutionContext context) = Parsing(aircraft);
        string? arrivalStripId = StripCommandText.ArrivalStripId(aircraft, primaryAirportId);
        var owner = new StripOwner(arrivalStripId, aircraft.AircraftId.Trim(), []);
        var ownedById = new Dictionary<string, PresetCommand>(StringComparer.Ordinal);
        int blockAt = -1;
        var kept = new List<PresetCommand>();
        foreach (PresetCommand preset in aircraft.PresetCommands)
        {
            if (Classify(preset, route, context, owner, SimulationEngine.SpawnsAtLoad(aircraft)).Owned is null)
            {
                kept.Add(preset);
                continue;
            }

            blockAt = blockAt < 0 ? kept.Count : blockAt;
            ownedById.TryAdd(preset.Id, preset);
        }

        List<PresetCommand> block = BuildBlock(steps, ownedById, idFactory, arrivalStripId);
        kept.InsertRange(blockAt < 0 ? kept.Count : blockAt, block);
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.WroteStripPresetsBesideOthers(block.Count, kept.Count - block.Count);
        }
        return kept;
    }

    private static List<PresetCommand> BuildBlock(
        IReadOnlyList<StripStep> steps,
        Dictionary<string, PresetCommand> ownedById,
        Func<string> idFactory,
        string? arrivalStripId
    )
    {
        var block = new List<PresetCommand>();
        // One second's steps fire move, annotate, offset, delete; within a kind a step read from a preset keeps its place in
        // the engine's firing order (its preset rank) and a new step fires after them, in the given order. The engine fires
        // a timed second's presets later-listed first, so they are written in the order its preset rank fires them so.
        List<StripStep> firing =
        [
            .. steps
                .Select((step, index) => (Step: step, Index: index))
                .OrderBy(e => e.Step.TimeOffsetSeconds)
                .ThenBy(e => WriteRank(e.Step.Kind))
                .ThenBy(e => e.Step.PresetIndex is null)
                .ThenBy(e => (e.Step.PresetIndex is { } preset) ? SimulationEngine.SameSecondPresetRank(e.Step.TimeOffsetSeconds, preset) : e.Index)
                .Select(e => e.Step),
        ];
        IEnumerable<StripStep> ordered = firing
            .Select((step, index) => (Step: step, Index: index))
            .OrderBy(e => e.Step.TimeOffsetSeconds)
            .ThenBy(e => SimulationEngine.SameSecondPresetRank(e.Step.TimeOffsetSeconds, e.Index))
            .Select(e => e.Step);
        foreach (StripStep step in ordered)
        {
            if (!StripCommandText.TryFormat(step, arrivalStripId, out string? command, out string? error))
            {
                throw new ArgumentException($"strip step {step.Kind} at {step.TimeOffsetSeconds}s cannot be written: {error}", nameof(steps));
            }

            PresetCommand? reused = ((step.PresetId is { } id) && ownedById.Remove(id, out PresetCommand? found)) ? found : null;
            block.Add(
                new PresetCommand
                {
                    Id = reused?.Id ?? idFactory(),
                    Command = command,
                    TimeOffset = step.TimeOffsetSeconds,
                    ExtensionData = reused?.ExtensionData,
                }
            );
        }

        return block;
    }

    /// <summary>The write order within one second: moves and creates, then annotations and amends, then offsets and slides, then deletes.</summary>
    private static int WriteRank(StripStepKind kind) =>
        kind switch
        {
            StripStepKind.Move or StripStepKind.HalfCreate or StripStepKind.HalfMove => 0,
            StripStepKind.Annotate or StripStepKind.HalfAmend => 1,
            StripStepKind.Offset or StripStepKind.HalfOffset or StripStepKind.HalfSlide => 2,
            _ => 3,
        };

    private static (StripStep? Owned, IReadOnlyList<StripStep> External) Classify(
        PresetCommand preset,
        string? route,
        FixResolutionContext context,
        StripOwner owner,
        bool spawnsAtLoad
    )
    {
        if (string.IsNullOrWhiteSpace(preset.Command))
        {
            return (null, []);
        }

        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(preset.Command, route, null, context);
        if (parsed.Value is not { } compound)
        {
            return (null, []);
        }

        if ((OwnedCommand(compound) is { } single) && (OwnedStep(single, owner.ArrivalStripId) is { } owned))
        {
            return (owned with { TimeOffsetSeconds = preset.TimeOffset, PresetId = preset.Id }, []);
        }

        return (null, External(compound, preset, owner, spawnsAtLoad));
    }

    private static ParsedCommand? OwnedCommand(CompoundCommand compound) =>
        compound.Blocks is [{ Condition: null, Commands: [ParsedCommand single] }] ? single : null;

    /// <summary>
    /// One external step per strip command of the preset, in command order: its command's fields, its derived time (the
    /// second the engine fires it, <see cref="SimulationEngine.WaitPayloadFiringSecond"/>, which depends on whether the
    /// aircraft spawns at load), whether that time is only its earliest, its condition text, and whether it provably
    /// targets this aircraft's strip.
    /// </summary>
    private static List<StripStep> External(CompoundCommand compound, PresetCommand preset, StripOwner owner, bool spawnsAtLoad)
    {
        var steps = new List<StripStep>();
        var timing = new ExternalTiming();
        foreach (ParsedBlock block in compound.Blocks)
        {
            timing.EnterBlock(block.Condition);
            foreach (ParsedCommand command in block.Commands)
            {
                if (!KindByRecord.TryGetValue(command.GetType(), out StripStepKind kind))
                {
                    timing.Note(command);
                    continue;
                }

                steps.Add(
                    Previewable(ExternalFields(command, kind, owner)) with
                    {
                        TimeOffsetSeconds = preset.TimeOffset,
                        PresetId = preset.Id,
                        SourceText = preset.Command,
                        ConditionText = timing.Text(),
                        DerivedTimeSeconds = SimulationEngine.WaitPayloadFiringSecond(preset.TimeOffset, timing.Seconds, spawnsAtLoad),
                        AtOrAfter = timing.AtOrAfter,
                        FiresDeferred = timing.Seconds > 0,
                    }
                );
            }

            timing.LeaveBlock();
        }

        return steps;
    }

    /// <summary>An external strip command's fields as an owned step carries them, and whether it targets this aircraft's strip.</summary>
    private static StripStep ExternalFields(ParsedCommand command, StripStepKind kind, StripOwner owner) =>
        command switch
        {
            StripAnnotateCommand annotate => new StripStep(
                kind,
                0,
                Box: StripBox.FromCanonical(annotate.Box),
                Text: annotate.Text,
                AppliesHere: owner.IsOwnStrip(annotate.StripId),
                TargetKey: annotate.StripId,
                TargetsOtherStrip: owner.IsOtherStrip(annotate.StripId)
            ),
            StripMoveCommand move => ExternalMove(move, owner),
            StripOffsetCommand offset => new StripStep(
                kind,
                0,
                AppliesHere: owner.IsOwnStrip(offset.StripId),
                TargetKey: offset.StripId,
                TargetsOtherStrip: owner.IsOtherStrip(offset.StripId)
            ),
            StripDeleteCommand delete => new StripStep(
                kind,
                0,
                AppliesHere: owner.IsOwnStrip(delete.StripId),
                TargetKey: delete.StripId,
                TargetsOtherStrip: owner.IsOtherStrip(delete.StripId)
            ),
            _ => ExternalHalfFields(command, kind, owner),
        };

    private static StripStep ExternalHalfFields(ParsedCommand command, StripStepKind kind, StripOwner owner) =>
        command switch
        {
            HalfStripCreateCommand create => new StripStep(
                kind,
                0,
                FacilityId: create.FacilityId,
                BayName: create.BayName,
                Rack: (create.Rack ?? 0) + 1,
                Lines: create.Lines,
                AppliesHere: true
            ),
            HalfStripAmendCommand amend => new StripStep(
                kind,
                0,
                Lines: amend.Tokens,
                AppliesHere: (amend.FacilityId is null) && (!IsHalfStripId(amend.Tokens)),
                TargetKey: HalfKey(amend.FacilityId, amend.BayName, amend.Rack, IsHalfStripId(amend.Tokens) ? amend.Tokens[0] : null)
            ),
            HalfStripMoveCommand move => ExternalHalfMove(move, owner),
            HalfStripOffsetCommand offset => new StripStep(
                kind,
                0,
                AppliesHere: (offset.FacilityId is null) && owner.IsOwnKey(offset.LookupKey),
                TargetKey: HalfKey(offset.FacilityId, offset.BayName, offset.Rack, offset.LookupKey),
                TargetsOtherStrip: owner.IsOtherKey(offset.LookupKey)
            ),
            HalfStripSlideCommand slide => new StripStep(
                kind,
                0,
                AppliesHere: (slide.FacilityId is null) && owner.IsOwnKey(slide.LookupKey),
                TargetKey: HalfKey(slide.FacilityId, slide.BayName, slide.Rack, slide.LookupKey),
                TargetsOtherStrip: owner.IsOtherKey(slide.LookupKey)
            ),
            HalfStripDeleteCommand delete => new StripStep(
                kind,
                0,
                AppliesHere: (delete.FacilityId is null) && owner.IsOwnKey(delete.Tokens),
                TargetKey: HalfKey(
                    delete.FacilityId,
                    delete.BayName,
                    delete.Rack,
                    (delete.Tokens.Count > 0) ? string.Join(' ', delete.Tokens) : null
                ),
                TargetsOtherStrip: owner.IsOtherKey((delete.Tokens.Count == 1) ? delete.Tokens[0] : null)
            ),
            _ => new StripStep(kind, 0),
        };

    /// <summary>
    /// The half-strip an external command names, as typed: its source bay (<c>FAC/Bay[/rack]</c>) and its key (a callsign
    /// or an <c>HSTRIP_</c> id), joined by a space; null when it names neither.
    /// </summary>
    private static string? HalfKey(string? facilityId, string? bayName, int? rack, string? key)
    {
        string? scope =
            (facilityId is null)
                ? null
                : $"{facilityId}/{bayName}" + ((rack is { } index) ? string.Create(CultureInfo.InvariantCulture, $"/{index + 1}") : "");
        string joined = string.Join(' ', new[] { scope, key }.Where(p => p is not null));
        return (joined.Length == 0) ? null : joined;
    }

    /// <summary>True when the first token is an <c>HSTRIP_</c> half-strip id.</summary>
    private static bool IsHalfStripId(IReadOnlyList<string> tokens) =>
        (tokens.Count > 0) && tokens[0].StartsWith(StripMutations.HalfStripIdPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>A STRIP move's bay and the strip it names: a leading STRIP_/ARRIVAL_ id, or none for the bare form.</summary>
    private static StripStep ExternalMove(StripMoveCommand move, StripOwner owner)
    {
        IReadOnlyList<string> tokens = move.Tokens;
        string? stripId = null;
        if ((tokens.Count > 0) && StripPreconditions.IsFullStripId(tokens[0]))
        {
            stripId = tokens[0];
            tokens = [.. tokens.Skip(1)];
        }

        StripStep fields = ExternalBayStep(StripStepKind.Move, tokens, owner.Bays) ?? new StripStep(StripStepKind.Move, 0);
        return fields with { AppliesHere = owner.IsOwnStrip(stripId), TargetKey = stripId, TargetsOtherStrip = owner.IsOtherStrip(stripId) };
    }

    /// <summary>An HSM's destination, unkeyed or keyed by this aircraft's callsign (<c>HSM SWA1 OAK/Local/1</c>).</summary>
    private static StripStep ExternalHalfMove(HalfStripMoveCommand move, StripOwner owner)
    {
        if (ExternalBayStep(StripStepKind.HalfMove, move.Tokens, owner.Bays) is { } unkeyed)
        {
            return unkeyed with { AppliesHere = true };
        }

        string? key = (move.Tokens.Count >= 2) ? move.Tokens[0] : null;
        bool keyed = (key is not null) && owner.IsOwnKey(key);
        StripStep? fields = keyed ? ExternalBayStep(StripStepKind.HalfMove, [.. move.Tokens.Skip(1)], owner.Bays) : null;
        return fields is null
            ? new StripStep(StripStepKind.HalfMove, 0, TargetKey: key, TargetsOtherStrip: owner.IsOtherKey(key))
            : fields with
            {
                AppliesHere = true,
                TargetKey = key,
            };
    }

    /// <summary>
    /// A bay step as the engine reads an external command's destination: <c>FAC/Bay</c> with no rack is rack 1, the
    /// engine's rack index 0 (<see cref="StripMutations.ResolveStripDest"/>). A spec whose first segment names no facility
    /// among <paramref name="bays"/> resolves through the engine's resolver as a bare bay (<c>STRIP Local</c>); one it
    /// does not resolve, or any spec when there are no bays, reads as typed.
    /// </summary>
    private static StripStep? ExternalBayStep(StripStepKind kind, IReadOnlyList<string> tokens, IReadOnlyList<AccessibleBay> bays)
    {
        if ((bays.Count > 0) && (tokens.Count > 0) && (StripMutations.FacilityQualifier(tokens[0], bays) is null))
        {
            if (ResolvedBayStep(kind, tokens, bays) is { } resolved)
            {
                return resolved;
            }
        }

        string joined = string.Join(' ', tokens);
        return BayStep(kind, tokens) ?? ((joined.Split('/').Length == 2) ? BayStep(kind, [joined + "/1"]) : null);
    }

    /// <summary>A bay step from the engine's resolver, rack and slot 1-based; null when the spec does not resolve whole.</summary>
    private static StripStep? ResolvedBayStep(StripStepKind kind, IReadOnlyList<string> tokens, IReadOnlyList<AccessibleBay> bays)
    {
        if ((StripMutations.ResolveStripDest(tokens, bays) is not { } dest) || (dest.TokensConsumed != tokens.Count))
        {
            return null;
        }

        return new StripStep(
            kind,
            0,
            FacilityId: dest.FacilityId.ToUpperInvariant(),
            BayName: dest.Bay.Name.ToUpperInvariant(),
            Rack: dest.Rack + 1,
            Slot: dest.Index + 1
        );
    }

    /// <summary>
    /// An applying external step the editor's judges cannot rebuild (<see cref="StripCommandText.TryFormat"/>) applies
    /// nowhere and is marked <see cref="StripStep.CannotPreview"/>, so the checks say so instead of silently skipping it.
    /// </summary>
    private static StripStep Previewable(StripStep step)
    {
        if ((!step.AppliesHere) || StripCommandText.TryFormat(step, null, out _, out _))
        {
            return step;
        }

        return step with
        {
            AppliesHere = false,
            CannotPreview = true,
        };
    }

    /// <summary>The owned step one strip command reads as (time and preset id unset), or null when it is not in the editor's spelling.</summary>
    private static StripStep? OwnedStep(ParsedCommand command, string? arrivalStripId) =>
        command switch
        {
            StripAnnotateCommand annotate => OwnedAnnotate(annotate, arrivalStripId),
            StripMoveCommand move => OwnedMove(move, arrivalStripId),
            StripOffsetCommand offset => Bare(StripStepKind.Offset, IdMatches(offset.StripId, arrivalStripId)),
            StripDeleteCommand delete => Bare(StripStepKind.Delete, IdMatches(delete.StripId, arrivalStripId)),
            _ => OwnedHalfStep(command),
        };

    private static StripStep? OwnedHalfStep(ParsedCommand command) =>
        command switch
        {
            HalfStripCreateCommand create => OwnedHalfCreate(create),
            HalfStripAmendCommand amend => OwnedHalfAmend(amend),
            HalfStripMoveCommand move => BayStep(StripStepKind.HalfMove, move.Tokens),
            HalfStripOffsetCommand offset => Bare(StripStepKind.HalfOffset, Unscoped(offset.FacilityId, offset.LookupKey)),
            HalfStripSlideCommand slide => Bare(StripStepKind.HalfSlide, Unscoped(slide.FacilityId, slide.LookupKey)),
            HalfStripDeleteCommand delete => OwnedHalfDelete(delete),
            _ => null,
        };

    /// <summary><c>HSO</c> / <c>HSS</c> in the editor's spelling: no source bay and no first-line key.</summary>
    private static bool Unscoped(string? facilityId, string? lookupKey) => (facilityId is null) && (lookupKey is null);

    /// <summary><c>HSD</c> in the editor's spelling: no source bay and no half-strip id.</summary>
    private static StripStep? OwnedHalfDelete(HalfStripDeleteCommand delete) =>
        Bare(StripStepKind.HalfDelete, (delete.FacilityId is null) && (delete.Tokens.Count == 0));

    private static StripStep? Bare(StripStepKind kind, bool owned) => owned ? new StripStep(kind, 0) : null;

    /// <summary>True when a full-strip command's id is the editor's: none for a departure, the arrival id for an arrival.</summary>
    private static bool IdMatches(string? stripId, string? arrivalStripId) =>
        arrivalStripId is null ? stripId is null : string.Equals(stripId, arrivalStripId, StringComparison.OrdinalIgnoreCase);

    private static StripStep? OwnedAnnotate(StripAnnotateCommand annotate, string? arrivalStripId)
    {
        if ((!IdMatches(annotate.StripId, arrivalStripId)) || (StripBox.FromCanonical(annotate.Box) is not { } box))
        {
            return null;
        }

        return new StripStep(StripStepKind.Annotate, 0, Box: box, Text: annotate.Text);
    }

    private static StripStep? OwnedMove(StripMoveCommand move, string? arrivalStripId)
    {
        IReadOnlyList<string> tokens = move.Tokens;
        if (arrivalStripId is not null)
        {
            if ((tokens.Count == 0) || (!tokens[0].Equals(arrivalStripId, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            tokens = [.. tokens.Skip(1)];
        }

        // A departure's STRIP_/ARRIVAL_ id token joins the facility segment ("STRIP_X OAK"), which BayStep refuses.
        return BayStep(StripStepKind.Move, tokens);
    }

    private static StripStep? OwnedHalfCreate(HalfStripCreateCommand create)
    {
        if ((create.Rack is not { } rack) || (create.Lines.Count > StripCommandText.MaxHalfStripUserLines))
        {
            return null;
        }

        return new StripStep(
            StripStepKind.HalfCreate,
            0,
            FacilityId: create.FacilityId,
            BayName: create.BayName,
            Rack: rack + 1,
            Lines: create.Lines
        );
    }

    private static StripStep? OwnedHalfAmend(HalfStripAmendCommand amend)
    {
        bool keyedById = (amend.Tokens.Count > 0) && amend.Tokens[0].StartsWith(StripMutations.HalfStripIdPrefix, StringComparison.OrdinalIgnoreCase);
        if ((amend.FacilityId is not null) || keyedById || (amend.Tokens.Count > StripCommandText.MaxHalfStripUserLines))
        {
            return null;
        }

        return new StripStep(StripStepKind.HalfAmend, 0, Lines: amend.Tokens);
    }

    /// <summary>A bay step from <c>FAC/Bay/rack[/slot]</c> tokens, names upper-cased as the parser's bay specs are; null for
    /// any other shape.</summary>
    private static StripStep? BayStep(StripStepKind kind, IReadOnlyList<string> tokens)
    {
        string[] segments = string.Join(' ', tokens).Split('/');
        string facility = segments[0].Trim();
        string bay = segments.Length > 1 ? segments[1].Trim() : "";
        (int? rack, int? slot) = ParseRackAndSlot(segments);
        if ((rack is null) || (facility.Length == 0) || facility.Contains(' ') || (bay.Length == 0))
        {
            return null;
        }

        return new StripStep(kind, 0, FacilityId: facility.ToUpperInvariant(), BayName: bay.ToUpperInvariant(), Rack: rack, Slot: slot);
    }

    /// <summary>The rack and optional slot of <c>FAC/Bay/rack[/slot]</c> segments; a null rack when either is malformed.</summary>
    private static (int? Rack, int? Slot) ParseRackAndSlot(string[] segments)
    {
        if (segments.Length is not (3 or 4))
        {
            return (null, null);
        }

        int? rack = ParseIndex(segments[2]);
        int? slot = segments.Length == 4 ? ParseIndex(segments[3]) : null;
        bool slotMalformed = (segments.Length == 4) && (slot is null);
        return slotMalformed ? (null, null) : (rack, slot);
    }

    /// <summary>The condition text of a step that waits on an earlier part of its preset.</summary>
    public const string EarlierBlockText = "after an earlier part of the preset";

    /// <summary>A 1-based rack or slot number, or null for anything else.</summary>
    private static int? ParseIndex(string text) =>
        (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && (value >= 1)) ? value : null;

    private static string? DescribeCondition(BlockCondition? condition) =>
        condition switch
        {
            null => null,
            LevelCondition level => string.Create(CultureInfo.InvariantCulture, $"at {level.Altitude} ft"),
            AtFixCondition fix => $"at {fix.FixName}",
            AtGroundEntityCondition ground => $"at {ground.Token}",
            GiveWayCondition giveWay => $"after giving way to {giveWay.TargetCallsign}",
            DistanceFinalCondition final => string.Create(CultureInfo.InvariantCulture, $"at {final.DistanceNm} nm final"),
            _ => DescribeEventCondition(condition),
        };

    private static string DescribeEventCondition(BlockCondition condition) =>
        condition switch
        {
            OnHandoffCondition => "on handoff",
            OnHoldShortCondition => "on hold short",
            OnTheGoCondition => "on the go",
            AtDepartureTurnGateCondition => "after the departure turn",
            _ => condition.GetType().Name,
        };

    /// <summary>The strip an aircraft's strip commands target: its arrival strip id, or its departure strip by callsign.</summary>
    /// <param name="ArrivalStripId">The aircraft's <see cref="StripCommandText.ArrivalStripId"/>; null for a departure.</param>
    /// <param name="Callsign">The aircraft's callsign, trimmed: the half-strip's lookup key.</param>
    private sealed record StripOwner(string? ArrivalStripId, string Callsign, IReadOnlyList<AccessibleBay> Bays)
    {
        private string DepartureStripId => $"{StripMutations.DepartureStripIdPrefix}{Callsign}";

        private string OwnStripId => ArrivalStripId ?? DepartureStripId;

        // A full-strip command's id, or the departure strip for the bare form, names this aircraft's strip.
        public bool IsOwnStrip(string? stripId) => string.Equals(stripId ?? DepartureStripId, OwnStripId, StringComparison.OrdinalIgnoreCase);

        // A full-strip command's id names a strip, and not this aircraft's; the bare form names none.
        public bool IsOtherStrip(string? stripId) => (stripId is not null) && (!IsOwnStrip(stripId));

        // A half-strip lookup key is absent or this aircraft's callsign.
        public bool IsOwnKey(string? key) => (key is null) || string.Equals(key, Callsign, StringComparison.OrdinalIgnoreCase);

        // A half-strip lookup key provably names another strip: a callsign not this aircraft's. An HSTRIP_ id cannot be
        // told to be another strip, so it never is.
        public bool IsOtherKey(string? key) =>
            (key is not null) && (!IsOwnKey(key)) && (!key.StartsWith(StripMutations.HalfStripIdPrefix, StringComparison.OrdinalIgnoreCase));

        // An HSD's tokens are none or this aircraft's callsign alone.
        public bool IsOwnKey(IReadOnlyList<string> tokens) => (tokens.Count == 0) || ((tokens.Count == 1) && IsOwnKey(tokens[0]));
    }

    /// <summary>
    /// The time and condition of each strip command as the preset queue reaches it: WAIT seconds add up; a block's own
    /// condition, a distance wait (WAITD) or an earlier block holding a condition or a command that must complete makes the
    /// time only the earliest, and each such gate is named once, in order, with the WAIT seconds before the first gate
    /// ("after WAIT 5") and after the last one ("then 5s"); a command behind WAITs alone reads "after WAIT {seconds}".
    /// </summary>
    private sealed class ExternalTiming
    {
        private readonly List<string> _gates = [];
        private double _seconds;
        private double _secondsAfterGate;
        private string? _blockCondition;
        private bool _blockGates;

        public int Seconds => (int)Math.Ceiling(_seconds);

        public bool AtOrAfter => (_gates.Count > 0) || (_blockCondition is not null);

        public void EnterBlock(BlockCondition? condition)
        {
            _blockCondition = DescribeCondition(condition);
            _blockGates = condition is not null;
            _secondsAfterGate = (condition is null) ? _secondsAfterGate : 0;
        }

        public void Note(ParsedCommand command)
        {
            switch (command)
            {
                case WaitCommand wait:
                    _seconds += wait.Seconds;
                    _secondsAfterGate += wait.Seconds;
                    break;
                case WaitDistanceCommand distance:
                    AddGate(string.Create(CultureInfo.InvariantCulture, $"after {distance.DistanceNm:0.##} nm"));
                    break;
                default:
                    _blockGates = true;
                    break;
            }
        }

        public void LeaveBlock()
        {
            if (_blockGates)
            {
                AddGate(EarlierBlockText);
            }

            _blockCondition = null;
        }

        public string? Text()
        {
            List<string> parts = [.. _gates];
            if ((_blockCondition is not null) && (!parts.Contains(_blockCondition)))
            {
                parts.Add(_blockCondition);
            }

            if (parts.Count == 0)
            {
                return (_seconds > 0) ? WaitText(_seconds) : null;
            }

            // The WAIT seconds before the last gate come first, as the queue reaches them.
            double before = _seconds - _secondsAfterGate;
            if (before > 0)
            {
                parts.Insert(0, WaitText(before));
            }

            string text = string.Join(", ", parts);
            return (_secondsAfterGate > 0) ? string.Create(CultureInfo.InvariantCulture, $"{text}, then {Math.Ceiling(_secondsAfterGate)}s") : text;
        }

        private static string WaitText(double seconds) => string.Create(CultureInfo.InvariantCulture, $"after WAIT {seconds:0.##}");

        private void AddGate(string gate)
        {
            if (!_gates.Contains(gate))
            {
                _gates.Add(gate);
            }

            _secondsAfterGate = 0;
        }
    }
}

internal static partial class StripPresetsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Wrote {Count} strip presets beside {Kept} others")]
    internal static partial void WroteStripPresetsBesideOthers(this ILogger logger, int count, int kept);
}

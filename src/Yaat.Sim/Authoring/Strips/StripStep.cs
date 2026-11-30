namespace Yaat.Sim.Authoring.Strips;

/// <summary>
/// One strip step of a scenario aircraft, read from or written to one of its preset commands. An owned step is a
/// preset holding exactly one strip command in the editor's spelling; an external step is any other preset holding a
/// strip command, carried with its source text and never rewritten.
/// </summary>
/// <param name="Kind">What the step does.</param>
/// <param name="TimeOffsetSeconds">Seconds after spawn the preset fires (the preset's time offset).</param>
/// <param name="PresetId">The preset the step was read from; null for a step not yet written.</param>
/// <param name="FacilityId">The bay's facility, for <see cref="StripStepKind.Move"/>, <see cref="StripStepKind.HalfCreate"/>
/// and <see cref="StripStepKind.HalfMove"/>.</param>
/// <param name="BayName">The bay's name as the command spells it (upper case after a read).</param>
/// <param name="Rack">The 1-based rack.</param>
/// <param name="Slot">The optional 1-based slot within the rack (<see cref="StripStepKind.Move"/> and <see cref="StripStepKind.HalfMove"/>).</param>
/// <param name="Box">The annotation box, for <see cref="StripStepKind.Annotate"/>.</param>
/// <param name="Text">The annotation text; null clears the box.</param>
/// <param name="Lines">The half-strip's user lines, for <see cref="StripStepKind.HalfCreate"/> and <see cref="StripStepKind.HalfAmend"/>.</param>
/// <param name="SourceText">An external step's whole preset command text; null for an owned step.</param>
/// <param name="ConditionText">An external step's condition, as text, with the WAIT seconds before it ("after WAIT 5");
/// null when it has neither a condition nor a wait.</param>
/// <param name="DerivedTimeSeconds">An external step's derived firing time in seconds after spawn: the preset's time offset
/// plus every WAIT/DELAY second before its strip command in the preset; a lower bound when <paramref name="AtOrAfter"/>
/// is true. Every external step carries it; null for an owned step.</param>
/// <param name="AtOrAfter">True when an external step's <paramref name="DerivedTimeSeconds"/> is only its earliest time:
/// a block condition, a distance wait (WAITD) or an earlier block whose completion gates it. False for an owned step.</param>
/// <param name="AppliesHere">True when an external step provably targets this aircraft's strip and is not
/// <see cref="StripStepKind.Other"/>: unscoped, keyed by the aircraft's own callsign, or naming its own strip id. False for
/// an owned step, whose meaning is "owned" (<paramref name="PresetId"/> names an owned preset).</param>
/// <param name="CannotPreview">True for an external step that targets this aircraft's strip but whose fields the editor
/// cannot write back as a command (<see cref="StripCommandText.TryFormat"/>), so neither the folds nor the checks can
/// apply it; its <paramref name="AppliesHere"/> is then false. False for an owned step.</param>
/// <param name="PresetIndex">The step's preset's place in the aircraft's preset list, which orders steps due in one second
/// as the engine fires them (<c>SimulationEngine.SameSecondPresetRank</c>); null for a step not read from a preset.</param>
/// <param name="FiresDeferred">True for an external step behind a WAIT: it fires from a deferral in its second's physics,
/// after every preset of that second. False for an owned step.</param>
/// <param name="TargetKey">The strip an external step's command names, as typed: a full strip's <c>STRIP_</c> or
/// <c>ARRIVAL_</c> id, or a half-strip's source bay and key (a callsign or an <c>HSTRIP_</c> id); null when the command names no strip
/// (it acts on the aircraft's own), and for an owned step.</param>
/// <param name="TargetsOtherStrip">True when an external step's command provably names a strip other than this aircraft's:
/// a full-strip id that is not its own, or a half-strip key that is not its callsign. False when it names this aircraft's
/// strip or none, when that cannot be told (an <c>HSTRIP_</c> id), and for an owned step.</param>
public sealed record StripStep(
    StripStepKind Kind,
    int TimeOffsetSeconds,
    string? PresetId = null,
    string? FacilityId = null,
    string? BayName = null,
    int? Rack = null,
    int? Slot = null,
    StripBox? Box = null,
    string? Text = null,
    IReadOnlyList<string>? Lines = null,
    string? SourceText = null,
    string? ConditionText = null,
    int? DerivedTimeSeconds = null,
    bool AtOrAfter = false,
    bool AppliesHere = false,
    bool CannotPreview = false,
    int? PresetIndex = null,
    bool FiresDeferred = false,
    string? TargetKey = null,
    bool TargetsOtherStrip = false
);

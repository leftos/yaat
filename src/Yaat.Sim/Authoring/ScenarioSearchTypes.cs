using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>An aircraft field Search and Replace reads; every field but <see cref="ScenarioName"/> can also be replaced.</summary>
public enum ScenarioSearchField
{
    /// <summary>The callsign (<see cref="ScenarioAircraft.AircraftId"/>).</summary>
    Callsign,

    /// <summary>The aircraft type.</summary>
    AircraftType,

    /// <summary>The transponder mode.</summary>
    Transponder,

    /// <summary>The difficulty.</summary>
    Difficulty,

    /// <summary>The aircraft's airport (<see cref="ScenarioAircraft.AirportId"/>).</summary>
    Airport,

    /// <summary>The starting-condition kind (<see cref="StartingConditions.Type"/>).</summary>
    StartKind,

    /// <summary>The start's parking spot, runway or fix, by its kind; a coordinates start has none.</summary>
    StartDetail,

    /// <summary>The start's navigation path.</summary>
    NavigationPath,

    /// <summary>The flight plan's departure airport.</summary>
    FlightPlanDeparture,

    /// <summary>The flight plan's destination airport.</summary>
    FlightPlanDestination,

    /// <summary>The flight plan's aircraft type.</summary>
    FlightPlanAircraftType,

    /// <summary>The flight plan's route.</summary>
    FlightPlanRoute,

    /// <summary>The flight plan's rules.</summary>
    FlightPlanRules,

    /// <summary>The preset commands: searched as one text of lines, replaced one command at a time.</summary>
    PresetCommands,

    /// <summary>The auto-track position id.</summary>
    AutoTrackPosition,

    /// <summary>The auto-track scratchpad.</summary>
    AutoTrackScratchPad,

    /// <summary>The spawn delay, as <see cref="ScenarioTime"/> text.</summary>
    SpawnTime,

    /// <summary>The scenario's name: a filter on whole scenarios, never replaced.</summary>
    ScenarioName,
}

/// <summary>How a condition compares a field's value; every comparison ignores case.</summary>
public enum ScenarioSearchOperator
{
    /// <summary>The value holds the text anywhere.</summary>
    Contains,

    /// <summary>The whole value is the text.</summary>
    Equals,

    /// <summary>The value starts with the text.</summary>
    StartsWith,

    /// <summary>The value ends with the text.</summary>
    EndsWith,

    /// <summary>The value does not hold the text; an empty value matches.</summary>
    NotContains,

    /// <summary>The value is not the text; an empty value matches.</summary>
    NotEquals,

    /// <summary>The value is missing, empty or whitespace.</summary>
    IsEmpty,

    /// <summary>The value has a character other than whitespace.</summary>
    IsNotEmpty,
}

/// <summary>How a filter's conditions combine.</summary>
public enum ScenarioSearchJoin
{
    /// <summary>An aircraft matches when every condition does.</summary>
    All,

    /// <summary>An aircraft matches when any condition does.</summary>
    Any,
}

/// <summary>One condition of a search filter.</summary>
/// <param name="Field">The field it reads.</param>
/// <param name="Operator">How it compares the field.</param>
/// <param name="Value">The text compared; a condition with an empty value is ignored unless it tests emptiness.</param>
/// <param name="IsRegex">Whether <paramref name="Value"/> is a regular expression rather than plain text.</param>
public sealed record ScenarioSearchCondition(ScenarioSearchField Field, ScenarioSearchOperator Operator, string Value, bool IsRegex);

/// <summary>The conditions an aircraft must meet; with no condition every aircraft matches.</summary>
/// <param name="Conditions">The conditions, numbered from one in errors.</param>
/// <param name="Join">Whether all or any of them must match.</param>
public sealed record ScenarioSearchFilter(IReadOnlyList<ScenarioSearchCondition> Conditions, ScenarioSearchJoin Join);

/// <summary>Where a searched document came from.</summary>
public enum ScenarioSourceKind
{
    /// <summary>A working copy, written in place.</summary>
    WorkingCopy,

    /// <summary>A server mirror, never written: a change to it is made on a new working copy.</summary>
    Mirror,
}

/// <summary>The identity of a searched document, carried into every hit, change and route issue.</summary>
/// <param name="Kind">Working copy or mirror.</param>
/// <param name="Id">The copy's or mirror's id in the store.</param>
public sealed record ScenarioCopyRef(ScenarioSourceKind Kind, string Id);

/// <summary>One scenario document searched, with the identity of the copy it came from.</summary>
/// <param name="Copy">The document's kind and id.</param>
/// <param name="Document">The document read from the copy.</param>
public sealed record ScenarioSearchSource(ScenarioCopyRef Copy, ScenarioDocument Document);

/// <summary>One aircraft a search found.</summary>
/// <param name="Copy">The document it belongs to.</param>
/// <param name="ScenarioName">Its scenario's name.</param>
/// <param name="AircraftId">Its document id (ULID).</param>
/// <param name="Callsign">Its callsign.</param>
public sealed record ScenarioSearchHit(ScenarioCopyRef Copy, string ScenarioName, string AircraftId, string Callsign);

/// <summary>What a search found, or why it could not run.</summary>
/// <param name="Hits">The aircraft found, in source and document order; empty on an error.</param>
/// <param name="Error">The bad or slow pattern that stopped the search, naming its condition; null when it ran.</param>
public sealed record ScenarioSearchResult(IReadOnlyList<ScenarioSearchHit> Hits, string? Error);

/// <summary>How a replacement treats the field it writes.</summary>
public enum ScenarioReplaceMode
{
    /// <summary>Writes the new value over the old one (or over the found part, for a partial replace).</summary>
    Replace,

    /// <summary>Appends: a new preset command for <see cref="ScenarioSearchField.PresetCommands"/>, the text otherwise.</summary>
    Add,
}

/// <summary>What a replacement writes, to the aircraft a filter selects.</summary>
/// <param name="Field">The field written; never <see cref="ScenarioSearchField.ScenarioName"/>.</param>
/// <param name="Mode">Replace or append.</param>
/// <param name="NewValue">The value written, appended, or put in place of each found part; with a regex find, $1-style groups expand.</param>
/// <param name="Find">
/// For a partial replace, the part replaced; for a whole replace of preset commands, the commands replaced (equal to it,
/// or matching it whole when a regex); empty replaces every command. Used as given, not trimmed.
/// </param>
/// <param name="Partial">Whether only the parts matching <paramref name="Find"/> are replaced.</param>
/// <param name="FindIsRegex">Whether <paramref name="Find"/> is a regular expression.</param>
public sealed record ScenarioReplaceSpec(
    ScenarioSearchField Field,
    ScenarioReplaceMode Mode,
    string NewValue,
    string Find,
    bool Partial,
    bool FindIsRegex
);

/// <summary>What a planned change does.</summary>
public enum ScenarioChangeKind
{
    /// <summary>Writes a field, or one preset command's text.</summary>
    Set,

    /// <summary>Appends a new preset command.</summary>
    AddPreset,

    /// <summary>Not made: the aircraft has nothing to write it to, or the value cannot be written; the reason says which.</summary>
    Skipped,
}

/// <summary>One change of a replacement plan.</summary>
/// <param name="Copy">The document it belongs to.</param>
/// <param name="AircraftId">The aircraft's document id (ULID).</param>
/// <param name="Callsign">The aircraft's callsign when planned.</param>
/// <param name="Field">The field written.</param>
/// <param name="Kind">Set, add or skipped.</param>
/// <param name="PresetId">The preset command written or added; null for any other field.</param>
/// <param name="OldValue">The value before; null when there was none.</param>
/// <param name="NewValue">The value after.</param>
/// <param name="SkipReason">Why a skipped change is not made; null otherwise.</param>
public sealed record ScenarioChange(
    ScenarioCopyRef Copy,
    string AircraftId,
    string Callsign,
    ScenarioSearchField Field,
    ScenarioChangeKind Kind,
    string? PresetId,
    string? OldValue,
    string? NewValue,
    string? SkipReason
);

/// <summary>A replacement worked out without changing anything, or why it could not be.</summary>
/// <param name="Changes">The changes, skipped ones included, in source and document order; empty on an error.</param>
/// <param name="Error">The refusal, or the bad or slow pattern that stopped the plan; null when it ran.</param>
public sealed record ScenarioReplacePlan(IReadOnlyList<ScenarioChange> Changes, string? Error);

/// <summary>A route issue a planned replacement adds to an aircraft it changes.</summary>
/// <param name="Copy">The document the aircraft belongs to.</param>
/// <param name="AircraftId">The aircraft's document id (ULID).</param>
/// <param name="Callsign">The aircraft's callsign after the replacement.</param>
/// <param name="Issue">The validator finding the replacement adds.</param>
public sealed record ScenarioRouteIssue(ScenarioCopyRef Copy, string AircraftId, string Callsign, ScenarioEditIssue Issue);

/// <summary>The issues a plan adds to the aircraft it changes, or why the check could not run.</summary>
/// <param name="Issues">The new issues, in source and document order; empty on a refusal.</param>
/// <param name="Refusal">Why the check did not run; null when it ran.</param>
public sealed record ScenarioRouteCheck(IReadOnlyList<ScenarioRouteIssue> Issues, string? Refusal);

/// <summary>What became of one copy when a plan was written.</summary>
public enum ScenarioCopyWriteOutcome
{
    /// <summary>Written: a working copy in place, or a mirror's changes on a new working copy of it.</summary>
    Saved,

    /// <summary>Not written: the copy is open in the editor, or a mirror already has a working copy.</summary>
    Refused,

    /// <summary>Not written: reading or writing failed (a backup that could not be written, say); the copy is as it was.</summary>
    Failed,

    /// <summary>Not written: the copy's file is not a readable scenario.</summary>
    SkippedCorrupt,

    /// <summary>Not written: none of its changes still applies (its aircraft or preset commands are gone).</summary>
    Unchanged,
}

/// <summary>One copy's result of writing a plan.</summary>
/// <param name="Copy">The copy the changes were planned on.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="WorkingCopyId">The working copy written: the copy's own id, or the new copy's for a mirror; null unless saved.</param>
/// <param name="Applied">The number of changes made; zero unless saved.</param>
/// <param name="Reason">Why it was not written; null when saved.</param>
/// <param name="PreviousText">
/// A saved working copy's text before the write, which a revert restores; null for a copy made from a mirror (a revert
/// deletes it) and for a copy not saved.
/// </param>
/// <param name="WrittenText">
/// The text the write left in the working copy, which a revert requires the copy still to hold; null unless saved.
/// </param>
public sealed record ScenarioCopyWrite(
    ScenarioCopyRef Copy,
    ScenarioCopyWriteOutcome Outcome,
    string? WorkingCopyId,
    int Applied,
    string? Reason,
    string? PreviousText,
    string? WrittenText
);

/// <summary>What writing a plan did, per copy; carries what a revert needs.</summary>
/// <param name="Copies">One result per copy the plan's changes touch, in the order the changes first name them.</param>
public sealed record ScenarioSearchWriteResult(IReadOnlyList<ScenarioCopyWrite> Copies);

/// <summary>What became of one saved copy when a write was reverted.</summary>
public enum ScenarioRevertOutcome
{
    /// <summary>The working copy's previous text was saved back (and the reverted text backed up).</summary>
    Restored,

    /// <summary>The working copy the write made from a mirror was deleted.</summary>
    Deleted,

    /// <summary>Not reverted: the revert's write failed, or the copy is already gone (nothing is recreated).</summary>
    Failed,

    /// <summary>Not reverted: the copy is open in the editor, or its text changed since the write; it is left as it is.</summary>
    Refused,
}

/// <summary>One copy's result of a revert.</summary>
/// <param name="Copy">The copy the changes were planned on.</param>
/// <param name="WorkingCopyId">The working copy restored or deleted.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="Reason">Why it was not reverted; null otherwise.</param>
public sealed record ScenarioCopyRevert(ScenarioCopyRef Copy, string WorkingCopyId, ScenarioRevertOutcome Outcome, string? Reason);

/// <summary>What a revert did, per copy the write saved.</summary>
/// <param name="Copies">One result per saved copy, in the write's order.</param>
public sealed record ScenarioSearchRevertResult(IReadOnlyList<ScenarioCopyRevert> Copies);

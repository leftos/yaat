namespace Yaat.Sim.Authoring;

/// <summary>Where in a scenario a procedure name was found.</summary>
public enum ProcedureFixupField
{
    /// <summary>The flight-plan route of an aircraft.</summary>
    Route,

    /// <summary>The starting-condition navigation path of an aircraft.</summary>
    NavigationPath,

    /// <summary>A preset command of an aircraft (JARR, ARR, STAR, JSTAR).</summary>
    Preset,

    /// <summary>An initialization trigger command (an "Arrival on STAR" ADD spawn).</summary>
    Trigger,
}

/// <summary>What the author is offered for a row.</summary>
public enum ProcedureFixupAction
{
    /// <summary>A rewrite selected by default.</summary>
    Auto,

    /// <summary>A rewrite shown but not selected.</summary>
    Suggest,

    /// <summary>Read-only: the author must act.</summary>
    List,

    /// <summary>Never offered as a rewrite; shown read-only with its reason.</summary>
    Refuse,
}

/// <summary>How much an out-of-date procedure name changes when it is brought current.</summary>
public enum ProcedureFixupClass
{
    /// <summary>Rename only: every dependent token is on the new procedure.</summary>
    RenameOnly,

    /// <summary>Rename plus a transition or runway change offered as its own row.</summary>
    RenameWithChange,

    /// <summary>Needs re-authoring or re-spawning by hand.</summary>
    Reauthor,
}

/// <summary>Whether a row is about a departure or an arrival procedure.</summary>
public enum ProcedureFixupKind
{
    /// <summary>A standard instrument departure.</summary>
    Sid,

    /// <summary>A standard terminal arrival.</summary>
    Star,
}

/// <summary>
/// One finding of <see cref="ProcedureFixup.Analyze"/>: a procedure name, or a token that depends on one, and what to do
/// about it.
/// </summary>
public sealed record ProcedureFixupRow
{
    /// <summary>The aircraft's <see cref="Scenarios.ScenarioAircraft.Id"/>; empty for a trigger row.</summary>
    public required string AircraftId { get; init; }

    /// <summary>The aircraft's callsign; empty for a trigger row.</summary>
    public required string Callsign { get; init; }

    /// <summary>The text field the token sits in.</summary>
    public required ProcedureFixupField Field { get; init; }

    /// <summary>
    /// The preset or trigger index for <see cref="ProcedureFixupField.Preset"/> and <see cref="ProcedureFixupField.Trigger"/>;
    /// 0 otherwise.
    /// </summary>
    public int ItemIndex { get; init; }

    /// <summary>The whitespace token index of the token in the field's text.</summary>
    public required int TokenIndex { get; init; }

    /// <summary>The name as written (no suffix).</summary>
    public required string Old { get; init; }

    /// <summary>The name to write, or null when the row offers no rewrite.</summary>
    public string? New { get; init; }

    /// <summary>What the author is offered.</summary>
    public required ProcedureFixupAction Action { get; init; }

    /// <summary>The change class of the procedure the row belongs to.</summary>
    public required ProcedureFixupClass Class { get; init; }

    /// <summary>Whether the procedure is a SID or a STAR.</summary>
    public required ProcedureFixupKind Kind { get; init; }

    /// <summary>Why the row exists, for the author.</summary>
    public required string Reason { get; init; }

    /// <summary>The filed airport the procedure was judged against.</summary>
    public required string Airport { get; init; }

    /// <summary>Read-only choices the author may pick from by hand (transitions, runway transitions, current procedures).</summary>
    public IReadOnlyList<string> Candidates { get; init; } = [];

    /// <summary>
    /// The token indexes of every occurrence of <see cref="Old"/> in the field that the analysis classed as the same
    /// procedure kind; a rename rewrites all of them. Empty means <see cref="TokenIndex"/> alone.
    /// </summary>
    public IReadOnlyList<int> Occurrences { get; init; } = [];

    /// <summary>True when the row replaces only the token at <see cref="TokenIndex"/> (a transition fix), not every occurrence.</summary>
    public bool IsSubstitution { get; init; }

    /// <summary>True when <see cref="ProcedureFixup.Apply"/> acts on the row.</summary>
    public bool IsRewrite => (New is not null) && (Action is ProcedureFixupAction.Auto or ProcedureFixupAction.Suggest);
}

/// <summary>The findings of one <see cref="ProcedureFixup.Analyze"/> run.</summary>
/// <param name="Rows">The rows, in aircraft, field and token order.</param>
/// <param name="Refusal">Why nothing could be judged (no navigation data), or null.</param>
public sealed record ProcedureFixupPlan(IReadOnlyList<ProcedureFixupRow> Rows, string? Refusal)
{
    /// <summary>True when the analysis could not run.</summary>
    public bool IsRefused => Refusal is not null;
}

/// <summary>One text field <see cref="ProcedureFixup.Apply"/> rewrote.</summary>
/// <param name="AircraftId">The aircraft's id; empty for a trigger.</param>
/// <param name="Field">The field rewritten.</param>
/// <param name="ItemIndex">The preset or trigger index, 0 otherwise.</param>
/// <param name="Before">The text before.</param>
/// <param name="After">The text after.</param>
public sealed record ProcedureFixupChange(string AircraftId, ProcedureFixupField Field, int ItemIndex, string Before, string After);

/// <summary>One working copy in an ARTCC-wide procedure fixup analysis.</summary>
/// <param name="CopyId">The working copy's id.</param>
/// <param name="Name">The scenario's name; empty when the copy could not be read.</param>
/// <param name="Plan">The copy's findings; null when the copy could not be analysed.</param>
/// <param name="Reason">Why the copy could not be analysed; null when it was.</param>
public sealed record ProcedureFixupCopy(string CopyId, string Name, ProcedureFixupPlan? Plan, string? Reason);

/// <summary>The findings of one ARTCC-wide analysis, one entry per working copy.</summary>
/// <param name="Copies">The copies, in the store's listing order.</param>
public sealed record ProcedureFixupArtccPlan(IReadOnlyList<ProcedureFixupCopy> Copies);

/// <summary>What became of one working copy in an ARTCC-wide fixup write.</summary>
/// <param name="CopyId">The working copy's id.</param>
/// <param name="Name">The scenario's name; empty when the copy was not read (open in the editor) or could not be read.</param>
/// <param name="Outcome">What became of the copy.</param>
/// <param name="Changes">
/// The fields the selection rewrote when the copy was written; empty for a copy open in the editor, whose selection the
/// editor applies to its own scenario inside one undo step.
/// </param>
/// <param name="Reason">
/// Why the copy was not written: its read or save failed, it is corrupt, or it is open in the editor and so left to the
/// editor; null when it was written or the selection changed nothing.
/// </param>
public sealed record ProcedureFixupCopyOutcome(
    string CopyId,
    string Name,
    ScenarioCopyWriteOutcome Outcome,
    IReadOnlyList<ProcedureFixupChange> Changes,
    string? Reason
);

/// <summary>What an ARTCC-wide fixup write did, per copy.</summary>
/// <param name="Copies">One outcome per copy of the selection, in copy-id order.</param>
public sealed record ProcedureFixupArtccResult(IReadOnlyList<ProcedureFixupCopyOutcome> Copies);

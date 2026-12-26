using System.Diagnostics;
using System.Globalization;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Views;
using Yaat.Client.Views.Map;
using Yaat.Client.Views.Scope;
using Yaat.Client.Views.Scope.Dock;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.FieldMenus;
using Yaat.Client.Views.Scope.Prefs;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Client.Views.Scope.Toolbar;
using Yaat.Client.Views.Scope.Toolbar.Dcb;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Client.ViewModels;

/// <summary>What the Scope's response shows after an entry ran.</summary>
public enum ScopeResponseKind
{
    /// <summary>A success with nothing to say: <c>ACCEPT</c>.</summary>
    Accept,

    /// <summary>A success with an echo of its own.</summary>
    Text,

    /// <summary>The entry failed or was refused.</summary>
    Error,

    /// <summary>
    /// A server readout of an accepted STARS function (CRC's readout area: a DA or VP's two plan lines), shown on every layout
    /// in the plain text colour until the next entry.
    /// </summary>
    Readout,
}

/// <summary>The response to one Scope entry: its kind, its message, any lines under it and the entry it echoes.</summary>
/// <param name="Kind">Accept, text or error.</param>
/// <param name="Message">The message: <c>ACCEPT</c>, the echo text or the error.</param>
/// <param name="Echo">The entry as it was typed.</param>
/// <param name="Detail">The lines under the message, such as an ERAM acceptance's descriptor and ACID; empty for none.</param>
public sealed record ScopeEntryResponse(ScopeResponseKind Kind, string Message, string Echo, IReadOnlyList<string> Detail);

/// <summary>One line of a Scope response: its text, and whether it is the message (else the entry's echo).</summary>
internal readonly record struct ScopeResponseLine(string Text, bool IsMessage);

/// <summary>
/// Typing on the Scope: the entry being typed, the Scope's own entry history and the response to the last entry. Enter runs
/// the entry through <see cref="MainViewModel.SendTextAsync(string, ICommandTextSink, CommandScheme)"/> with a sink of the
/// Scope's own, so the main command line's text and status are never touched. A STARS entry sends the YAAT command it
/// translates to, resolved here from the slewed track's state where it needs it (a clicked track, else the selected aircraft:
/// bare <c>HND</c>, <c>*J</c>/<c>*P</c>, <c>**</c>); a STARS entry with no YAAT command
/// is refused with <c>NOT SUPPORTED</c> and nothing is sent. An ERAM entry goes to the server's ERAM dispatch
/// (<see cref="EramEntrySender"/>), which answers as CRC's ERAM does. A <c>$</c> YAAT command sends what follows the <c>$</c>,
/// as it reads (a clicked track's callsign is in it already; with none, it is for the selected aircraft); an entry that reads
/// as none of these sends nothing and is answered <see cref="FormatMessage"/>. A slow answer never overwrites a later entry's
/// or a measure prompt. On a STARS profile the response goes at the next entry's first key, and an answer still in flight
/// then is dropped: it never shows on the Scope (the terminal history still logs the entry). On ERAM and Mixed the response
/// stays until the next entry is sent, and a late answer landing while that entry is typed still shows. On STARS only a
/// refusal shows in the response area, as CRC's short code; an accepted entry leaves it empty and the preview cleared.
/// Esc clears both.
/// </summary>
public sealed partial class ScopeViewModel
{
    /// <summary>How many characters one line of the preview or the response holds.</summary>
    internal const int EntryLineWidth = 30;

    /// <summary>How many lines of the entry the preview shows: the last ones, where the caret is.</summary>
    internal const int PreviewLineCap = 3;

    /// <summary>How many lines of the response the feedback shows.</summary>
    internal const int FeedbackLineCap = 5;

    internal const string NotSupportedMessage = StarsErrorText.NotSupported;

    /// <summary>ERAM's answer to <c>.FP</c> with a callsign no aircraft has (the server's ERAM FLID NOT STORED).</summary>
    internal const string FlidNotStoredMessage = EramResponseTexts.FlidNotStored;

    /// <summary>The answer to an entry that reads as neither a STARS or ERAM entry nor a <c>$</c> YAAT command.</summary>
    internal const string FormatMessage = "FORMAT - $ FOR A YAAT COMMAND";

    internal const string AcceptMessage = "ACCEPT";

    /// <summary>The Scope's answer to a CA inhibit that left the track inhibited, on the student's display too.</summary>
    internal const string CaInhibitedMessage = "CA INHIBITED (student display)";

    /// <summary>The Scope's answer to a CA inhibit that re-enabled the track's conflict alerts, on the student's display too.</summary>
    internal const string CaEnabledMessage = "CA ENABLED (student display)";

    /// <summary>The caret drawn after the entry being typed.</summary>
    internal const string Caret = "_";

    /// <summary>The caret drawn under the character the entry's caret is on while ERAM's insert mode is on: an open box.</summary>
    internal const string InsertCaret = "\u2423";

    /// <summary>
    /// Where the next typed character goes in <see cref="EntryText"/>, 0 to its length. On ERAM and Mixed it moves with Left,
    /// Right, Ctrl+PgUp and Ctrl+PgDn; on STARS it stays at the end.
    /// </summary>
    [ObservableProperty]
    private int _entryCaret;

    /// <summary>Whether ERAM's insert mode is on (Ins); off, the default, a typed character overstrikes the one at the caret.</summary>
    [ObservableProperty]
    private bool _isEntryInsert;

    /// <summary>The row of <see cref="EntryPreviewLines"/> the ERAM caret is drawn on: its line less the window's first.</summary>
    internal int EntryCaretRow => CaretLine - EramWindowStart;

    /// <summary>The column the ERAM caret is drawn under on its row.</summary>
    internal int EntryCaretColumn => EntryCaret % EntryLineWidth;

    /// <summary>The ERAM caret's glyph: <see cref="Caret"/> in overstrike, <see cref="InsertCaret"/> in insert.</summary>
    internal string EntryCaretGlyph => IsEntryInsert ? InsertCaret : Caret;

    // The first entry line the ERAM preview shows: the PreviewLineCap lines end at the caret's line.
    private int EramWindowStart => Math.Max(0, CaretLine - (PreviewLineCap - 1));

    // The ERAM preview line the caret is on: its line of the entry, after a pending command's prompt line.
    private int CaretLine => (EntryCaret / EntryLineWidth) + PromptLines.Count;

    // A pending command's prompt line, which the ERAM layout draws apart from the entry; none for a typed entry.
    private IReadOnlyList<string> PromptLines => (_entryKey?.Prompt is { } prompt) ? [prompt] : [];

    /// <summary>How many entries the Scope's own history keeps, as the main command box does.</summary>
    private const int EntryHistoryCap = 50;

    // Each line is the entry run, with the key command it ran under (null for a typed entry), which a recall makes pending again.
    private readonly List<(string Text, ScopeKeyBinding? Key)> _entryHistory = [];

    // The history line Up/Down shows, or -1 when the entry is not a recalled one.
    private int _entryHistoryIndex = -1;

    // The half-typed entry the first Up left, which Down past the newest line puts back.
    private string _savedEntry = "";

    // The callsign of the track a click last filled into the entry (or a Field A middle click's QF named), sent as a pick of
    // that aircraft while its token is still in the entry; null when the entry holds no clicked track.
    private string? _pickedCallsign;

    // The pick of the half-typed entry the first Up left (_savedEntry), which Down past the newest line puts back with it.
    private string? _savedPickedCallsign;

    // The callsigns the clicks on tracks filled into the entry, in order: CRC's slews. A MIN runs only on these, and a STARS
    // entry ending in the last one runs on that track (ClickedSlew). In CRC a click is never text, so any change to EntryText
    // that a click fill did not make drops the whole record (OnEntryTextChanged), typing the same text back included; that
    // covers typing, Backspace, history, staging, Esc and the run's own clear.
    private readonly List<string> _clickSlews = [];

    // True while a click fill writes the entry, so its own write keeps the record.
    private bool _fillingFromClick;

    // Whether the last click fill changed the entry: false when the entry already ended with the clicked track's callsign, which
    // the fill therefore did not append, so ClickedSlew keeps that word as the entry's own text instead of stripping it.
    private bool _lastFillChanged;

    // Whether the entry is an RP (StarsEntryParser.TrackRepositionType), and the owner kind of the track selected when its RP
    // word went in (F2's seed or the typed word), which its dialect reads from until it has a first clicked track
    // (RepositionOwnerTemplateId).
    private bool _repositionOpen;
    private string? _repositionSeedOwnerTemplateId;

    // The STARS key command pending (YAAT-3813), as CRC's StartCommand sets it: the key's row, whose prompt the preview draws and
    // whose command the entry reads as, EntryText then holding only the parameters typed after it. Null for a typed entry, whose
    // first word is text, so a typed word that spells a key command is no key command. Only Esc, a run, a recalled or staged
    // entry and another key take it down; Backspace never deletes the prompt.
    private ScopeKeyBinding? _entryKey;

    // The pending command of the half-typed entry the first Up left (_savedEntry), which Down past the newest line puts back.
    private ScopeKeyBinding? _savedEntryKey;

    /// <summary>The STARS key command pending, or null for a typed entry (CRC's implied entry).</summary>
    internal ScopeKeyBinding? EntryKey => _entryKey;

    /// <summary>Whether the preview holds an entry: typed text, or a pending key command (whose parameters may still be empty).</summary>
    internal bool HasEntry => (EntryText.Length > 0) || (_entryKey is not null);

    // Sets the pending key command (null for none) and re-reads whether the entry is an open RP.
    private void SetEntryKey(ScopeKeyBinding? key)
    {
        _entryKey = key;
        SeedRepositionOwner(EntryText);
        OnPropertyChanged(nameof(EntryKey));
    }

    partial void OnEntryTextChanged(string value)
    {
        // STARS keeps its caret after the text; ERAM and Mixed keep theirs, inside the text.
        EntryCaret = IsEramEntryLayout ? Math.Min(EntryCaret, value.Length) : value.Length;
        if (!_fillingFromClick)
        {
            _clickSlews.Clear();
            SeedRepositionOwner(value);
        }
    }

    // Keeps the selection's owner kind when the entry becomes an RP, and drops it when the entry stops being one; a click fill
    // never reaches here, so neither the click nor the selection change it makes moves the RP's dialect.
    private void SeedRepositionOwner(string value)
    {
        bool reposition = StarsEntryParser.TryRead(value.Trim(), _entryKey) is { ServerType: StarsEntryParser.TrackRepositionType };
        if (reposition && !_repositionOpen)
        {
            _repositionSeedOwnerTemplateId = SelectedOwnerTemplateId;
        }

        _repositionOpen = reposition;
    }

    /// <summary>
    /// The owner kind an entry reads its dialect from on Mixed: an open RP's own for its whole life
    /// (<see cref="RepositionOwnerTemplateId"/>), whatever track is clicked or selected since, else
    /// <paramref name="ownerTemplateId"/>, as the caller reads it for any other entry. Every path that reads an open RP's dialect
    /// (a track click, the map hook, Enter, and the preview's reading, <see cref="EntryReading"/>, with its label and keys) reads
    /// it here.
    /// </summary>
    private string? EntryOwnerFor(string? ownerTemplateId) => _repositionOpen ? RepositionOwnerTemplateId : ownerTemplateId;

    // An open RP's owner kind: its first clicked track's when it has one (RepositionSlewsOf, forms 2 and 3), else the selection's
    // when its RP word went in.
    private string? RepositionOwnerTemplateId =>
        (RepositionSlewsOf(EntryText, _clickSlews, _entryKey) is [var first, ..]) ? OwnerTemplateIdOf(first) : _repositionSeedOwnerTemplateId;

    // Records a click on callsign whose fill (fill) wrote the entry, and whether that fill changed it.
    private void FillFromClick(string callsign, Action fill)
    {
        _lastFillChanged = ScopeEntryFill.ChangesTrack(EntryText, callsign, FillContext(callsign), IsKnownCallsign);
        _fillingFromClick = true;
        try
        {
            fill();
        }
        finally
        {
            _fillingFromClick = false;
        }

        _clickSlews.Add(callsign);
    }

    /// <summary>A STARS entry's slew: the track it acts on, the entry text without a clicked callsign, and whether a click gave it.</summary>
    private readonly record struct ScopeSlew(AircraftModel? Aircraft, string Text, bool Clicked);

    /// <summary>
    /// One entry as Enter runs it: its text (a pending key command's parameters, else the whole entry), the pending command's key
    /// (null for a typed entry), and the entry as the history and the response echo it (<see cref="EntryEcho"/>).
    /// </summary>
    private readonly record struct EntryRun(string Text, ScopeKeyBinding? Key, string Echo)
    {
        // The entry as an ERAM reading sends it: a pending command's word, then its parameters.
        public string Sent => (Key is null) ? Text : $"{Key.Command} {Text}".TrimEnd();
    }

    // An entry as the history and the response echo it: a pending command's prompt, then its parameters (MULTIFUNC's F glued to
    // them, as CRC's preview draws it); a typed entry as typed.
    private static string EntryEcho(string text, ScopeKeyBinding? key) =>
        key switch
        {
            { Prompt: { } prompt, PromptTakesFirstCharacter: true } => prompt + text,
            { Prompt: { } prompt } => $"{prompt} {text}".TrimEnd(),
            _ => text,
        };

    // The number of the latest entry run, bumped as each starts, as a measure prompt shows (ScopeViewModel.Measure.cs) and at a
    // STARS entry's first key; a run answers only while its number is still the latest, so a slow answer never overwrites a
    // later one. Esc does not bump it.
    private int _entrySeq;

    /// <summary>The entry being typed on the Scope.</summary>
    [ObservableProperty]
    private string _entryText = "";

    /// <summary>The response to the last entry, or null when none is shown.</summary>
    [ObservableProperty]
    private ScopeEntryResponse? _entryResponse;

    /// <summary>The run of the last entry Enter started. Test seam.</summary>
    internal Task LastEntryRun { get; private set; } = Task.CompletedTask;

    /// <summary>The text the last entry sent through the send path; null while no entry was sent. Test seam.</summary>
    internal string? LastSentEntryText { get; private set; }

    /// <summary>Whether the Scope draws ERAM's boxes (an ERAM, Mixed or EuroScope profile) rather than STARS's one area.</summary>
    public bool IsEramEntryLayout => ProfileKind != ScopeProfileKind.Stars;

    // Whether the ERAM side answers the entry: the ERAM layout, or on Mixed an entry read in the ERAM dialect (not a STARS-owned
    // track, nor a pending STARS key). When the STARS side answers, the STARS wording stays.
    private bool IsEramAnswerPath(string? ownerTemplateId, ScopeKeyBinding? key) =>
        ScopeEntryClassifier.DialectOf(ProfileKind, ownerTemplateId, key?.Dialect) != ScopeProfileKind.Stars;

    // CRC's NOT ADAPTED for a key answer on the pure ERAM layout; a STARS DCB key on Mixed keeps the STARS NOT SUPPORTED.
    private string KeyNotSupportedText => (ProfileKind == ScopeProfileKind.Eram) ? EramResponseTexts.NotAdapted : NotSupportedMessage;

    /// <summary>How the entry being typed reads: in the selected track's dialect, an open RP in its own (<see cref="EntryOwnerFor"/>).</summary>
    internal ScopeEntryReading EntryReading =>
        ScopeEntryClassifier.Classify(EntryText, ProfileKind, EntryOwnerFor(SelectedOwnerTemplateId), Main.Preferences.CommandScheme, _entryKey);

    // How a click on the track callsign reads the entry it fills: in its owner's dialect (an open RP's own: EntryOwnerFor), with
    // the user's command scheme.
    private ScopeEntryContext FillContext(string callsign) =>
        new(ProfileKind, EntryOwnerFor(OwnerTemplateIdOf(callsign)), Main.Preferences.CommandScheme, _entryKey);

    /// <summary>
    /// The owner kind of the selected track (<see cref="ScopeOwnerKind.TemplateIdFor"/>), which picks an entry's dialect on a
    /// Mixed or EuroScope profile; null with no track selected.
    /// </summary>
    internal string? SelectedOwnerTemplateId => (SelectedAircraft is { } ac) ? EntryOwnerTemplateId(ac) : null;

    /// <summary>
    /// The owner kind an entry reads <paramref name="ac"/>'s dialect from (<see cref="ScopeOwnerKind.TemplateIdFor"/>): an
    /// unowned track takes the zoom band's <see cref="ScopeZoomBand.Unowned"/> on the Mixed profile, and ERAM on any other.
    /// </summary>
    private string EntryOwnerTemplateId(AircraftModel ac) =>
        ScopeOwnerKind.TemplateIdFor(ac, (ProfileKind == ScopeProfileKind.Mixed) ? EffectiveBand.Unowned : ScopeTemplates.EramId);

    /// <summary>
    /// The entry wrapped, <see cref="PreviewLineCap"/> lines of it; empty while nothing is typed. On STARS the caret follows the
    /// text and the last lines show; on ERAM and Mixed the caret is drawn apart (<see cref="EntryCaretRow"/>,
    /// <see cref="EntryCaretColumn"/>) and the lines up to the caret's own show. An entry that reads as ERAM shows ERAM's own
    /// characters as its marks.
    /// </summary>
    internal IReadOnlyList<string> EntryPreviewLines =>
        !HasEntry ? [] : (IsEramEntryLayout ? EramPreviewLines() : [.. StarsPreviewLines().TakeLast(PreviewLineCap)]);

    // The STARS preview's lines: a pending command's prompt on a line of its own (MULTIFUNC's F with the first parameter
    // character, as CRC's preview area draws it), then the parameters and the caret, wrapped.
    private List<string> StarsPreviewLines()
    {
        string text = EntryText + Caret;
        return _entryKey switch
        {
            { Prompt: { } prompt, PromptTakesFirstCharacter: true } => [prompt + text[..1], .. Wrap(text[1..])],
            { Prompt: { } prompt } => [prompt, .. Wrap(text)],
            _ => [.. Wrap(text)],
        };
    }

    // The ERAM preview's lines: the entry's, with an empty one for a caret past the last, from EramWindowStart.
    private List<string> EramPreviewLines()
    {
        List<string> lines = [.. PromptLines, .. Wrap(EntryDisplayText)];
        while (lines.Count <= CaretLine)
        {
            lines.Add("");
        }

        return [.. lines.Skip(EramWindowStart).Take(PreviewLineCap)];
    }

    // The entry as the ERAM preview shows it, one character for each typed one: an ERAM entry through ERAM's keyboard and marks.
    private string EntryDisplayText =>
        (EntryReading.Kind == ScopeEntryKind.Eram) ? ScopeEramKeys.ToDisplay(ScopeEramKeys.MapTyped(EntryText)) : EntryText;

    /// <summary>The response's message, its detail lines, then its echo, wrapped, the first <see cref="FeedbackLineCap"/> lines.</summary>
    internal IReadOnlyList<ScopeResponseLine> EntryResponseLines =>
        EntryResponse is not { } response
            ? []
            :
            [
                .. new[] { response.Message }
                    .Concat(response.Detail)
                    .Select(ScopeEramKeys.ToDisplay)
                    .SelectMany(Wrap)
                    .Select(line => new ScopeResponseLine(line, true))
                    .Concat(Wrap(ScopeEramKeys.ToDisplay(response.Echo)).Select(line => new ScopeResponseLine(line, false)))
                    .Take(FeedbackLineCap),
            ];

    /// <summary>
    /// Sends an ERAM entry to the server and returns its answer: <see cref="MainViewModel.SendScopeEramEntryAsync"/> unless set.
    /// Test seam.
    /// </summary>
    internal Func<ScopeEramEntryDto, Task<ScopeEramEntryResultDto>>? EramEntrySender { get; set; }

    /// <summary>
    /// Sends a STARS function to the server and returns its answer: <see cref="MainViewModel.SendScopeStarsEntryAsync"/> unless set.
    /// Test seam.
    /// </summary>
    internal Func<ScopeStarsEntryDto, Task<ScopeStarsEntryResultDto>>? StarsEntrySender { get; set; }

    /// <summary>
    /// Sends a non-ERAM entry's YAAT command through the pilot path with the Scope's sink, read in the command scheme it is
    /// written in: <see cref="MainViewModel.SendTextAsync(string, ICommandTextSink, CommandScheme)"/> unless set. Test seam.
    /// </summary>
    internal Func<string, ICommandTextSink, CommandScheme, Task>? YaatEntrySender { get; set; }

    /// <summary>
    /// Adds typed <paramref name="text"/> to the entry. A STARS entry takes printable ASCII only (0x20-0x7E), upper-cased as
    /// typed, as CRC's STARS preview does; a <c>$</c> entry (a YAAT command) and ERAM and Mixed drop control characters only.
    /// </summary>
    /// <returns>False when nothing printable was typed.</returns>
    public bool TypeEntryText(string? text)
    {
        bool starsEntry = (ProfileKind == ScopeProfileKind.Stars) && !(EntryText + text).TrimStart().StartsWith(ScopeEntryClassifier.YaatPrefix);
        string printable = starsEntry
            ? new([.. (text ?? "").Where(c => c is >= ' ' and <= '~').Select(char.ToUpperInvariant)])
            : new([.. (text ?? "").Where(c => !char.IsControl(c))]);
        if (printable.Length == 0)
        {
            return false;
        }

        if (IsEramEntryLayout)
        {
            TypeAtCaret(printable);
        }
        else
        {
            SetEntry(EntryText + printable);
        }

        _entryHistoryIndex = -1;
        return true;
    }

    // ERAM's typing, a character at a time: insert puts each at the caret, overstrike replaces the one there (or appends past
    // the end); the caret follows each.
    private void TypeAtCaret(string printable)
    {
        string text = EntryText;
        int caret = EntryCaret;
        foreach (char c in printable)
        {
            text = (IsEntryInsert || (caret == text.Length)) ? text.Insert(caret, c.ToString()) : text.Remove(caret, 1).Insert(caret, c.ToString());
            caret++;
        }

        SetEntry(text);
        EntryCaret = caret;
    }

    /// <summary>Left and Right on ERAM and Mixed: steps the caret by <paramref name="step"/>.</summary>
    /// <returns>False on STARS, or at the end the step would leave.</returns>
    public bool MoveEntryCaret(int step)
    {
        int next = EntryCaret + step;
        if (!IsEramEntryLayout || (next < 0) || (next > EntryText.Length))
        {
            return false;
        }

        EntryCaret = next;
        return true;
    }

    /// <summary>
    /// Ctrl+PgUp and Ctrl+PgDn on ERAM and Mixed: the caret to the entry's start, or its end (<paramref name="toEnd"/>), or to
    /// the other end when it is there already, as CRC's are.
    /// </summary>
    /// <returns>False on STARS or with nothing typed.</returns>
    public bool JumpEntryCaret(bool toEnd)
    {
        if (!IsEramEntryLayout || (EntryText.Length == 0))
        {
            return false;
        }

        int target = toEnd ? EntryText.Length : 0;
        EntryCaret = (EntryCaret == target) ? (EntryText.Length - target) : target;
        return true;
    }

    /// <summary>
    /// Starts the entry a Radar key binds: STARS binds F2 (RP), F3, F4, F5, F6 (DA), F7, F9 (VP), F11, F13 and Shift+F3 (CO), End
    /// for MIN, Ctrl+F10 (RANGE), Ctrl+F4 (LLL), Ctrl+F11 (WX), Home (.CONTACTME) and Ctrl+F6 (.FP); ERAM binds F1-F9, Shift+F1,
    /// Shift+F2 (QD), Shift+F7 (WR), Shift+F8, Home (.CONTACTME) and Ctrl+F6 (.FP). The seed starts in place of what the preview
    /// held and drops a pending <c>*T</c> anchor, as CRC's ResetInput does. The dialect is the profile's own; on Mixed it is the
    /// selected track's owner's,
    /// and with no track selected or an unowned one a key only one dialect binds acts in that dialect, F9 (QB), F6 (QU) and F2 (QP) act in
    /// ERAM's, and F13 and Shift+F3 start nothing.
    /// </summary>
    /// <returns>False when the key's dialect binds it no word, as for another key or a modifier.</returns>
    internal bool StartKeyEntry(Key key, KeyModifiers modifiers)
    {
        if ((ScopeKeyDialect(key, modifiers) is not { } dialect) || (ScopeKeyTable.Find(key, modifiers, dialect) is not { Word: not null } row))
        {
            return false;
        }

        SeedKeyEntry(row);
        return true;
    }

    /// <summary>
    /// The row a Radar key binds in its dialect, by <see cref="StartKeyEntry"/>'s rule: its word row, else its action row; null
    /// when the key's dialect binds it nothing.
    /// </summary>
    internal ScopeKeyBinding? KeyRowFor(Key key, KeyModifiers modifiers) =>
        (ScopeKeyDialect(key, modifiers) is { } dialect)
            ? (ScopeKeyTable.Find(key, modifiers, dialect) ?? ScopeKeyTable.FindAction(key, modifiers, dialect))
            : null;

    // Starts the entry row's key begins in place of what the preview held, dropping a pending *T anchor, as CRC's ResetInput
    // does: a STARS key with a prompt makes its command pending (CRC's StartCommand), the entry then holding only the parameters
    // typed after it; any other key types its word as text, as CRC's ERAM keys do.
    private void SeedKeyEntry(ScopeKeyBinding row)
    {
        ResetRangeBearingEntry();
        ClearEntry();
        IsEntryInsert = false;
        if (row.Prompt is null)
        {
            SetEntry(row.Word ?? "");
        }
        else
        {
            _entrySeq++;
            SetEntryKey(row);
        }

        _entryHistoryIndex = -1;
    }

    /// <summary>
    /// Runs the action a Radar action key binds (<see cref="ScopeKeyTable.FindAction"/>): CRC's STARS DCB keys, Ctrl+F1, F2, F3,
    /// F5, F7, F8 and F9 and Ins, and ERAM's PgUp and PgDn (the vector one step longer or shorter), Ctrl+Shift+B (the default
    /// brightness), Ctrl+Shift+O (the next RDB offset), Ctrl+Shift+D (the next declutter level) and Ins (insert or overstrike),
    /// by the same dialect rule as <see cref="StartKeyEntry"/>. A key that fires on its release (Ctrl+Shift+D) is only taken
    /// here, its press and repeats running nothing; <see cref="RunKeyRelease"/> runs it. MAPS, RNG RING and PREF SET make CRC's
    /// MAP, RR and PREF command pending in place of the entry; the others leave it as it was. With no STARS DCB on the Scope (the
    /// Mixed profile's classic bar) a key that opens a DCB page or makes RR or PREF pending answers NOT SUPPORTED.
    /// </summary>
    /// <returns>False when the key's dialect binds it no action.</returns>
    internal bool RunKeyAction(Key key, KeyModifiers modifiers)
    {
        if (KeyActionRow(key, modifiers) is not { Action: { } action } row)
        {
            return false;
        }

        if (!row.FiresOnRelease)
        {
            RunAction(action, row.Label);
        }

        return true;
    }

    /// <summary>
    /// Runs the action of a key that fires on its release (<see cref="ScopeKeyBinding.FiresOnRelease"/>: ERAM's Ctrl+Shift+D,
    /// which steps the declutter level), let go of with exactly <paramref name="modifiers"/> still held, by the same dialect rule
    /// as <see cref="RunKeyAction"/>, except at declutter level 3 (<see cref="ReleaseRow"/>).
    /// </summary>
    /// <returns>False when the key's dialect binds it no action that fires on release.</returns>
    internal bool RunKeyRelease(Key key, KeyModifiers modifiers)
    {
        if (ReleaseRow(key, modifiers) is not { Action: { } action, FiresOnRelease: true } row)
        {
            return false;
        }

        RunAction(action, row.Label);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="key"/> with <paramref name="modifiers"/> is, in its dialect, a key that fires on its release, whose
    /// press the entry takes even while it takes no other key (<see cref="BlocksEntryKeys"/>).
    /// </summary>
    internal bool IsReleaseKey(Key key, KeyModifiers modifiers) => ReleaseRow(key, modifiers) is { FiresOnRelease: true };

    // The row a key's press and release read for firing on release: at declutter level 3 (BlocksEntryKeys) ERAM's own whatever
    // is selected, as CRC's declutter toggle sits above every gate, so a STARS-owned track selected on Mixed never takes the
    // only key back; at the other levels the key's dialect's (KeyActionRow).
    private ScopeKeyBinding? ReleaseRow(Key key, KeyModifiers modifiers) =>
        BlocksEntryKeys ? ScopeKeyTable.FindAction(key, modifiers, ScopeProfileKind.Eram) : KeyActionRow(key, modifiers);

    // The action row the key's dialect binds it, or null.
    private ScopeKeyBinding? KeyActionRow(Key key, KeyModifiers modifiers) =>
        (ScopeKeyDialect(key, modifiers) is { } dialect) ? ScopeKeyTable.FindAction(key, modifiers, dialect) : null;

    // One action key's run: ERAM's keys on the Scope's own state, else a STARS DCB key.
    private void RunAction(ScopeKeyAction action, string label)
    {
        if (!RunEramAction(action))
        {
            RunStarsAction(action, label);
        }
    }

    // ERAM's action keys, which act on the Scope's own state directly or through its own verbs; false for any other action.
    private bool RunEramAction(ScopeKeyAction action)
    {
        switch (action)
        {
            case ScopeKeyAction.VectorLonger:
                StepSpinner(ScopeButtonId.Vector, 1);
                return true;
            case ScopeKeyAction.VectorShorter:
                StepSpinner(ScopeButtonId.Vector, -1);
                return true;
            case ScopeKeyAction.BriteDefault:
                RunCommand(MainViewModel.ScopeBriteDefaultCommand);
                return true;
            case ScopeKeyAction.InsertToggle:
                IsEntryInsert = !IsEntryInsert;
                return true;
            case ScopeKeyAction.RdbOffsetNext:
                RunCommand(MainViewModel.ScopeRdbCommand(ScopeCrrReadout.NextOffset(RdbOffset)));
                return true;
            case ScopeKeyAction.DeclutterNext:
                StepDeclutter();
                return true;
            default:
                return false;
        }
    }

    // A STARS DCB key: its pages through the bar's requests, CNTR and DCB directly, MAPS, RNG RING and PREF SET as pending
    // commands, and an answer in the response area for a key YAAT has no function for.
    private void RunStarsAction(ScopeKeyAction action, string label)
    {
        if (DcbPageOf(action) is { } page)
        {
            ShowBarPage(page, label);
            return;
        }

        switch (action)
        {
            case ScopeKeyAction.Center:
                AnswerCenter();
                break;
            case ScopeKeyAction.Maps:
                StartMapsEntry(label);
                break;
            case ScopeKeyAction.Dcb:
                SetBarHidden(!IsBarHidden);
                break;
            case ScopeKeyAction.RangeRing:
            case ScopeKeyAction.PrefSet:
                StartDcbPrompt(action, label);
                break;
            default:
                AnswerKey(KeyError(KeyNotSupportedText, label));
                break;
        }
    }

    // The DCB page a STARS key opens (BRITE, CHAR SIZE, SHIFT's Aux), or null for a key that opens none.
    private static StarsDcbPage? DcbPageOf(ScopeKeyAction action) =>
        action switch
        {
            ScopeKeyAction.Brite => StarsDcbPage.Brite,
            ScopeKeyAction.CharSize => StarsDcbPage.CharSize,
            ScopeKeyAction.Shift => StarsDcbPage.Aux,
            _ => null,
        };

    // CNTR: recentres and answers as .scope center does.
    private void AnswerCenter() =>
        AnswerKey(
            Recenter()
                ? new ScopeEntryResponse(ScopeResponseKind.Text, MainViewModel.ScopeCentred, "", [])
                : KeyError(MainViewModel.ScopeNoHomeCenter, "")
        );

    // MAPS: seeds the MAPS entry, then opens the DCB's MAPS page (or answers that there is no STARS DCB to open it on).
    private void StartMapsEntry(string label)
    {
        SeedKeyEntry(ScopeKeyTable.Actions.First(row => row.Action == ScopeKeyAction.Maps));
        ShowBarPage(StarsDcbPage.Maps, label);
    }

    // Asks the STARS DCB for page; with no STARS DCB on the Scope the key named label answers NOT SUPPORTED.
    private void ShowBarPage(StarsDcbPage page, string label)
    {
        if (HasStarsDcb)
        {
            RequestBarPage(page);
        }
        else
        {
            AnswerKey(KeyError(KeyNotSupportedText, label));
        }
    }

    // RNG RING and PREF SET: on the STARS DCB the key makes CRC's RR or PREF command pending, PREF SET also opening the DCB's
    // PREF page; with no STARS DCB on the Scope the key named label answers NOT SUPPORTED.
    private void StartDcbPrompt(ScopeKeyAction action, string label)
    {
        if (!HasStarsDcb)
        {
            AnswerKey(KeyError(KeyNotSupportedText, label));
            return;
        }

        SeedKeyEntry(ScopeKeyTable.Actions.First(row => row.Action == action));
        if (action == ScopeKeyAction.PrefSet)
        {
            RequestBarPage(StarsDcbPage.Pref);
        }
    }

    // Whether the Scope's bar is the STARS DCB (the STARS profile); the Mixed profile shows the classic bar.
    private bool HasStarsDcb => ScopeBarPicker.KindFor(ProfileKind) == ScopeBarKind.Stars;

    // Shows response as the answer to a key, in place of any later answer a run started before it would give.
    private void AnswerKey(ScopeEntryResponse response)
    {
        _entrySeq++;
        ShowResponse(response);
    }

    // Shows response in the Scope's one response area: on the STARS layout only a refusal or a server readout shows there, an
    // accepted entry otherwise leaving it empty and the preview cleared, as CRC's ResetInput does; ERAM and Mixed show the
    // server's feedback as it comes.
    private void ShowResponse(ScopeEntryResponse response) =>
        EntryResponse = ((response.Kind is ScopeResponseKind.Error or ScopeResponseKind.Readout) || IsEramEntryLayout) ? response : null;

    private static ScopeEntryResponse KeyError(string message, string echo) => new(ScopeResponseKind.Error, message, echo, []);

    // The dialect a Radar key acts in on the profile; null when the profile has no row for it.
    private ScopeProfileKind? ScopeKeyDialect(Key key, KeyModifiers modifiers) => KeyDialect(ScopeKeyTable.UnownedMixedDialectOf(key, modifiers));

    /// <summary>
    /// The dialect a Radar hold key acts in, by the same rule as an entry key's over the hold rows: the profile's own; on Mixed
    /// the selected track's owner's, else the one dialect whose hold rows bind the key.
    /// </summary>
    internal ScopeProfileKind? HoldKeyDialect(Key key, KeyModifiers modifiers) => KeyDialect(ScopeKeyTable.OnlyHoldDialectOf(key, modifiers));

    // The profile's dialect, or on Mixed the selected track's owner's, else onlyBinder: the one dialect that binds the key.
    private ScopeProfileKind? KeyDialect(ScopeProfileKind? onlyBinder) =>
        ProfileKind switch
        {
            ScopeProfileKind.Stars => ScopeProfileKind.Stars,
            ScopeProfileKind.Eram => ScopeProfileKind.Eram,
            _ => MixedKeyDialect(onlyBinder),
        };

    // The Mixed profile's dialect: the selected track's owner's kind; with no track selected or an unowned one the dialect that
    // binds the key when only one does (onlyBinder).
    private ScopeProfileKind? MixedKeyDialect(ScopeProfileKind? onlyBinder)
    {
        string? owner = (SelectedAircraft is { } ac) ? ScopeOwnerKind.OwnerTemplateIdOrNull(ac) : null;
        return owner switch
        {
            ScopeTemplates.StarsId => ScopeProfileKind.Stars,
            ScopeTemplates.EramId => ScopeProfileKind.Eram,
            _ => onlyBinder,
        };
    }

    /// <summary>
    /// Stages <paramref name="command"/> for <paramref name="callsign"/> in the entry (<see cref="ScopeEntryStaging.Text"/>): appended
    /// to a <c>$</c> entry for the same aircraft, else in place of the entry.
    /// </summary>
    internal void StageEntry(string callsign, string command)
    {
        SetEntryKey(null);
        SetEntry(ScopeEntryStaging.Text(EntryText, callsign, command, Main.Preferences.CommandScheme));
        _entryHistoryIndex = -1;
    }

    /// <summary>
    /// Stages the bare ERAM <paramref name="entry"/> a Shift+click on <paramref name="callsign"/>'s block produced, in place of
    /// whatever the preview holds (never appended), with <paramref name="callsign"/> as the clicked track, so Enter sends it as a
    /// pick; the shown response clears.
    /// </summary>
    internal void StageEramText(string callsign, string entry)
    {
        EntryResponse = null;
        SetEntryKey(null);
        SetEntry(entry);
        _pickedCallsign = callsign;
        _entryHistoryIndex = -1;
    }

    /// <summary>
    /// Fills the track <paramref name="callsign"/> into the entry (<see cref="ScopeEntryFill.Track"/>), as a click on it with text
    /// in the preview does: first in a <c>$</c> entry, else appended, the entry read in the clicked track's dialect on Mixed.
    /// </summary>
    internal void FillTrack(string callsign)
    {
        // A *T entry takes the click as its slew and runs, as CRC's does.
        if (TryRunRangeBearingSlew(RblEndpoint.OnAircraft(callsign)))
        {
            return;
        }

        FillFromClick(callsign, () => SetEntry(ScopeEntryFill.Track(EntryText, callsign, FillContext(callsign), IsKnownCallsign)));
        _pickedCallsign = callsign;
        _entryHistoryIndex = -1;
    }

    /// <summary>
    /// A middle click on a track with text in the preview: fills the track (<see cref="FillTrack"/>) and runs the entry, both
    /// read in the clicked track's dialect on Mixed, whatever is selected.
    /// </summary>
    internal void FillTrackAndRun(string callsign)
    {
        // The second track of a MIN entry runs it already, the first track again included.
        if (CompletesMinSep(callsign))
        {
            FillTrackFromClick(callsign);
            return;
        }

        FillTrack(callsign);
        RunEntry(EntryOwnerFor(OwnerTemplateIdOf(callsign)));
    }

    /// <summary>
    /// A left click on a track, as CRC's runs one: on a STARS-dialect track an entry that takes one clicked track runs on it at
    /// once (<see cref="FillTrackAndRun"/>), a dot command included; anything else fills and waits as it did
    /// (<see cref="FillTrackFromClick"/>): the two-click entries (the implied <c>*</c>, <c>MIN</c>), a <c>*T</c> line's slew, an
    /// ERAM entry, an entry that reads as nothing and an empty preview.
    /// </summary>
    internal void LeftClickTrack(string callsign)
    {
        if (!RunsOnLeftClick(callsign))
        {
            FillTrackFromClick(callsign);
            return;
        }

        // The clicked track is the run's target whatever was selected before: an entry with no slew of its own is resolved
        // against the selection (ResolveEntry).
        SelectAircraft(callsign);
        FillTrackAndRun(callsign);
    }

    // Whether a left click on callsign runs the entry at once, as CRC's HandleItemClicked does, rather than filling it: it is
    // no entry that waits for a second click, and it takes one clicked track.
    private bool RunsOnLeftClick(string callsign) => HasEntry && !AwaitsSecondClick && TakesOneClickedTrack(callsign);

    // Whether the entry takes the click and waits for another one (CRC's CurrentCommandRequiresTwoClickedItems): a *T line,
    // whose press is its slew, MIN, whose second clicked track runs it, and an RP with no FLID and no track yet, whose second
    // click (a track, or the map: TryCompleteRepositionAt) runs it.
    private bool AwaitsSecondClick =>
        RangeBearingEntryTakesPress
        || ((_entryKey is null) && (StarsEntryParser.ReadRangeBearing(EntryText) is not null))
        || (StarsEntryParser.TryRead(EntryText.Trim(), _entryKey) is { Need: StarsEntryNeed.MinimumSeparation })
        || (RepositionSlewsOf(EntryText, _clickSlews, _entryKey) is { Count: 0 });

    // Whether the entry takes one clicked track and runs: a supported STARS entry read in the clicked track's dialect (an open
    // RP's own: EntryOwnerFor), or a dot command with text after the dot on a display that reads STARS for that track (a lone dot
    // names no command).
    private bool TakesOneClickedTrack(string callsign) =>
        ScopeEntryClassifier.Classify(
            EntryText,
            ProfileKind,
            EntryOwnerFor(OwnerTemplateIdOf(callsign)),
            Main.Preferences.CommandScheme,
            _entryKey
        ) switch
        {
            { Kind: ScopeEntryKind.Stars, Supported: true } => true,
            { Kind: ScopeEntryKind.Dot } when EntryText.Trim().Length > 1 => ReadsStarsAt(callsign),
            _ => false,
        };

    // Whether a dot command typed here reads on a STARS display, by the classifier's own dialect rule (DialectOf): a dot
    // command names no verb, so none of the rule's verb cases apply.
    private bool ReadsStarsAt(string callsign) =>
        ScopeEntryClassifier.DialectOf(ProfileKind, OwnerTemplateIdOf(callsign), null) == ScopeProfileKind.Stars;

    /// <summary>
    /// The owner kind of the track <paramref name="callsign"/> names (<see cref="ScopeOwnerKind.TemplateIdFor"/>), which a click on
    /// it reads the entry's dialect from on Mixed; null, the profile's own dialect, when no known aircraft has that callsign.
    /// </summary>
    private string? OwnerTemplateIdOf(string callsign) => (FindAircraft(callsign) is { } ac) ? EntryOwnerTemplateId(ac) : null;

    /// <summary>
    /// Appends the clicked point to the entry: <paramref name="frd"/> when known, else its ERAM lat/long. A <c>*T</c> entry takes
    /// it as its slew, and an open RP of clicked tracks as its location (<see cref="TryCompleteRepositionAt"/>).
    /// A dot command ignores the point, as CRC's does: the entry stays as it is.
    /// </summary>
    /// <returns>
    /// True when the RP took the point, sent or kept open, or a dot command ignored it, so there is nothing left for a middle
    /// click to run.
    /// </returns>
    internal bool FillPoint(LatLon point, string? frd)
    {
        if (EntryText.TrimStart().StartsWith('.'))
        {
            return true;
        }

        if (TryRunRangeBearingSlew(RblEndpoint.AtPoint(point, frd ?? "")))
        {
            return false;
        }

        if (TryCompleteRepositionAt(point))
        {
            return true;
        }

        SetEntry(ScopeEntryFill.Point(EntryText, point, frd));
        _entryHistoryIndex = -1;
        return false;
    }

    /// <summary>
    /// A middle click on an ERAM Field A with an empty preview: runs <c>QF {callsign}</c> through the entry, read in the clicked
    /// track's dialect on Mixed and sent to the server as any ERAM entry is.
    /// </summary>
    internal void RunQuickFlight(string callsign)
    {
        SetEntryKey(null);
        SetEntry($"QF {callsign}");
        _pickedCallsign = callsign;
        _entryHistoryIndex = -1;
        RunEntry(OwnerTemplateIdOf(callsign));
    }

    /// <summary>
    /// Whether a left click fills the entry: text in the preview, the Rings tool not armed, and, on a track
    /// (<paramref name="callsign"/> not null), the second track of a <c>MIN</c> entry (<see cref="CompletesMinSep"/>, even the
    /// first track again), the slew of a <c>*T</c> entry or of text typed while this Scope's <c>*T</c> anchor is pending
    /// (<see cref="RangeBearingEntryTakesPress"/>) or a fill that would change the entry (<see cref="ScopeEntryFill.ChangesTrack"/>).
    /// </summary>
    internal bool FillsOnLeftClick(string? callsign) =>
        HasEntry
        && !IsRingToolArmed
        && (
            (callsign is null)
            || CompletesMinSep(callsign)
            || RangeBearingEntryTakesPress
            || ScopeEntryFill.ChangesTrack(EntryText, callsign, FillContext(callsign), IsKnownCallsign)
        );

    /// <summary>
    /// Whether a left click on an ERAM target or block, off its Field A and any field with an action, puts the track's callsign in
    /// the preview, as CRC's ERAM inserts a pick: the preview empty, no key pending, the Rings tool not armed.
    /// </summary>
    internal bool InsertsPickOnLeftClick => !HasEntry && !IsRingToolArmed;

    private bool IsKnownCallsign(string word) => Main.Aircraft.Any(a => string.Equals(a.Callsign, word, StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes the character left of the caret off the entry: on STARS, whose caret follows the text, the last one.</summary>
    /// <returns>False when the caret is at the start.</returns>
    public bool BackspaceEntry()
    {
        int at = EntryCaret - 1;
        if (at < 0)
        {
            return false;
        }

        EntryText = EntryText.Remove(at, 1);
        EntryCaret = at;
        _entryHistoryIndex = -1;
        return true;
    }

    /// <summary>
    /// Walks the Scope's entry history: <paramref name="older"/> for Up, else Down. The first Up keeps the half-typed entry, and
    /// Down past the newest line puts it back.
    /// </summary>
    /// <returns>False when there is nothing to walk to.</returns>
    public bool WalkEntryHistory(bool older)
    {
        if (_entryHistory.Count == 0)
        {
            return false;
        }

        if (older)
        {
            if (_entryHistoryIndex < 0)
            {
                _savedEntry = EntryText;
                _savedPickedCallsign = _pickedCallsign;
                _savedEntryKey = _entryKey;
            }

            SetEntryKey(null);
            _pickedCallsign = null;
            IsEntryInsert = false;

            _entryHistoryIndex = (_entryHistoryIndex < 0) ? (_entryHistory.Count - 1) : Math.Max(0, _entryHistoryIndex - 1);
            RecallHistoryLine(_entryHistory[_entryHistoryIndex]);
            return true;
        }

        if (_entryHistoryIndex < 0)
        {
            return false;
        }

        SetEntryKey(null);
        _pickedCallsign = null;
        IsEntryInsert = false;
        _entryHistoryIndex++;
        if (_entryHistoryIndex < _entryHistory.Count)
        {
            RecallHistoryLine(_entryHistory[_entryHistoryIndex]);
            return true;
        }

        _entryHistoryIndex = -1;
        SetEntry(_savedEntry);
        SetEntryKey(_savedEntryKey);
        _savedEntryKey = null;
        _pickedCallsign = _savedPickedCallsign;
        _savedEntry = "";
        _savedPickedCallsign = null;
        return true;
    }

    // Puts a history line back in the preview: its text, and the key command it ran under pending again (a typed line has none).
    private void RecallHistoryLine((string Text, ScopeKeyBinding? Key) line)
    {
        SetEntryKey(null);
        SetEntry(line.Text);
        SetEntryKey(line.Key);
    }

    /// <summary>Ctrl+R on ERAM and Mixed: puts the last entry back in the preview.</summary>
    /// <returns>False on STARS or with no entry yet.</returns>
    public bool RecallLastEntry()
    {
        if (!IsEramEntryLayout || (_entryHistory.Count == 0))
        {
            return false;
        }

        RecallHistoryLine(_entryHistory[^1]);
        IsEntryInsert = false;
        _pickedCallsign = null;
        _entryHistoryIndex = -1;
        return true;
    }

    /// <summary>
    /// Ctrl+Del on ERAM and Mixed: clears the response, whatever its kind, as CRC clears its Response Area, leaving the entry,
    /// its pick and the history walk as they were.
    /// </summary>
    /// <returns>False on STARS or with no response shown.</returns>
    public bool ClearResponse()
    {
        if (!IsEramEntryLayout || (EntryResponse is null))
        {
            return false;
        }

        EntryResponse = null;
        return true;
    }

    /// <summary>Esc: clears the entry and the response, and turns ERAM's insert mode off.</summary>
    /// <returns>False when there was neither.</returns>
    public bool ClearEntry()
    {
        IsEntryInsert = false;
        if ((EntryText.Length == 0) && (EntryResponse is null) && (_entryKey is null))
        {
            return false;
        }

        SetEntryKey(null);
        EntryText = "";
        EntryResponse = null;
        _pickedCallsign = null;
        _entryHistoryIndex = -1;
        return true;
    }

    /// <summary>
    /// Enter: runs the entry, read in the selected track's dialect on Mixed, which leaves the preview for the response.
    /// </summary>
    /// <returns>
    /// False when nothing is typed (unless a <c>*T</c> anchor is pending, which answers FORMAT), or the entry is only the
    /// <c>$</c>, which has nothing to send.
    /// </returns>
    public bool ExecuteEntry() => RunEntry(EntryOwnerFor(SelectedOwnerTemplateId));

    // Runs the entry, read in the dialect the owner kind ownerTemplateId picks on Mixed.
    private bool RunEntry(string? ownerTemplateId)
    {
        string entry = EntryText.Trim();
        if ((entry.Length == 0) && (_entryKey is null))
        {
            IsEntryInsert = false;
            return AnswerEmptyRangeBearingEntry();
        }

        // An unsupported STARS entry and an entry that reads as nothing send nothing but still run, to be answered; so does any
        // entry while a *T anchor waits for its completion.
        ScopeEntryReading reading = ScopeEntryClassifier.Classify(entry, ProfileKind, ownerTemplateId, Main.Preferences.CommandScheme, _entryKey);
        if ((reading.Kind is not (ScopeEntryKind.Stars or ScopeEntryKind.None)) && (reading.SendText.Length == 0) && !HasRangeBearingEntryPending)
        {
            return false;
        }

        LastEntryRun = RunEntryAsync(new EntryRun(entry, _entryKey, EntryEcho(entry, _entryKey)), ownerTemplateId, ++_entrySeq);
        return true;
    }

    // Shows response as the answer to the run numbered seq, unless a later run has started since.
    private void Answer(int seq, ScopeEntryResponse response)
    {
        if (seq == _entrySeq)
        {
            ShowResponse(response);
        }
    }

    // Runs the entry run, read in the dialect the owner kind ownerTemplateId picks on Mixed; the run numbered seq.
    private async Task RunEntryAsync(EntryRun run, string? ownerTemplateId, int seq)
    {
        string entry = run.Text;
        ScopeEntryReading reading = ScopeEntryClassifier.Classify(entry, ProfileKind, ownerTemplateId, Main.Preferences.CommandScheme, run.Key);
        bool eramPath = IsEramAnswerPath(ownerTemplateId, run.Key);
        IReadOnlyList<string> clicks = [.. _clickSlews];
        ScopeSlew? clicked = ClickedSlew(run, clicks);
        string? pickedCallsign = TakeEntry(run);

        // A *T entry, and any entry completing a *T anchor, runs on the Scope (ScopeViewModel.Measure.cs) and sends nothing.
        if (TryRunRangeBearingEntry(run.Echo, reading))
        {
            return;
        }

        if (reading.Kind == ScopeEntryKind.Eram)
        {
            await RunEramEntryAsync(run.Sent, pickedCallsign, seq);
            return;
        }

        // MIN, MAPS and a map number, RR, WX, PREF, .FP and .CONTACTME run on the Scope and send nothing (TryRunOnScope).
        if (TryRunOnScope(run, reading, clicks, eramPath))
        {
            return;
        }

        // A function the server runs as CRC's STARS does goes to its STARS dispatch.
        if ((reading.Kind == ScopeEntryKind.Stars) && reading.Supported && (StarsServerEntry(run, clicked, clicks) is { } serverEntry))
        {
            await RunStarsServerEntryAsync(run.Echo, serverEntry, seq);
            return;
        }

        (string? sendText, string? refusal) = ResolveEntry(run, reading, clicked, ownerTemplateId, eramPath);
        if (sendText is null)
        {
            Main.AddHistory("", run.Echo);
            Answer(seq, new ScopeEntryResponse(ScopeResponseKind.Error, refusal ?? "", run.Echo, []));
            return;
        }

        await SendEntryAsync(run.Echo, sendText, SendSchemeFor(reading.Kind), seq, eramPath);
    }

    // An entry the Scope runs itself, sending nothing: a supported STARS MIN (ScopeViewModel.MinSep.cs), MAPS and a map number,
    // RR, WX and PREF (TryRunScopeKeyCommand); and the dot commands CRC's Home and Ctrl+F6 type (TryRunScopeDot).
    private bool TryRunOnScope(EntryRun run, ScopeEntryReading reading, IReadOnlyList<string> clicks, bool eramPath) =>
        reading.Kind switch
        {
            ScopeEntryKind.Stars when reading.Supported => TryRunMinSep(run, clicks) || TryRunMapToggle(run) || TryRunScopeKeyCommand(run),
            ScopeEntryKind.Dot => TryRunScopeDot(run, eramPath),
            _ => false,
        };

    /// <summary>
    /// Runs CRC's RR, WX and PREF key commands on the Scope, sending nothing: RR's spacing and WX's A or C through their
    /// <c>.scope</c> command, and PREF's set by name or, bare, its DCB page (<see cref="LoadPrefSetByKey"/>).
    /// </summary>
    /// <returns>False when the entry is none of these.</returns>
    private bool TryRunScopeKeyCommand(EntryRun run)
    {
        if (
            StarsEntryParser.TryRead(run.Text, run.Key)
            is not { Need: StarsEntryNeed.ScopeCommand or StarsEntryNeed.PrefSetLoad, Translation: { } command } read
        )
        {
            return false;
        }

        Main.AddHistory("", run.Echo);
        string? refusal = null;
        if (read.Need == StarsEntryNeed.PrefSetLoad)
        {
            refusal = LoadPrefSetByKey(read.PrefSetName);
        }
        else
        {
            // RR's and WX's .scope command refuses nothing: the parser reads only values it takes.
            RunCommand(command);
        }

        ShowResponse(OnScopeAnswer(refusal, run.Echo));
        return true;
    }

    // The answer to an entry run on the Scope: its refusal, else ACCEPT.
    private static ScopeEntryResponse OnScopeAnswer(string? refusal, string echo) =>
        (refusal is null) ? new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, echo, []) : KeyError(refusal, echo);

    // PREF: the set named name loads through .scope pref load and the DCB leaves its PREF page, as CRC's PREF finishes its DCB
    // function; ILL PREFSET for a name no set of the position's facility has, or a facility id no pref-set folder can carry;
    // with no name the DCB's PREF page opens.
    private string? LoadPrefSetByKey(string? name)
    {
        if (name is null)
        {
            RequestBarPage(StarsDcbPage.Pref);
            return null;
        }

        string? facility = Viewer.EramFacilityId;
        if (
            !ScopePrefSetStore.TryNormalizeName(name, out string? normalized)
            || !ScopePrefSetStore.IsSafeFacility(facility)
            || (PrefStore?.FindSet(facility, normalized) is null)
        )
        {
            return StarsErrorText.IllegalPrefSet;
        }

        RunCommand($".scope pref load {normalized}");
        if (IsBarSubmenuOpen)
        {
            LeaveBarSubmenus();
        }

        return null;
    }

    /// <summary>
    /// Runs the dot commands CRC's Home and Ctrl+F6 type on the Scope, sending nothing: <c>.CONTACTME</c> answers NOT SUPPORTED
    /// (YAAT has no contact-me message), and <c>.FP</c> opens the flight plan editor (<see cref="OpenFlightPlan"/>).
    /// </summary>
    /// <returns>False for any other dot command, which is sent as typed.</returns>
    private bool TryRunScopeDot(EntryRun run, bool eramPath)
    {
        string[] words = run.Text.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words is not [".CONTACTME" or ".FP", ..])
        {
            return false;
        }

        Main.AddHistory("", run.Echo);
        string? refusal = (words[0] == ".FP") ? OpenFlightPlan(words, eramPath) : ((eramPath) ? EramResponseTexts.NotAdapted : NotSupportedMessage);
        ShowResponse(OnScopeAnswer(refusal, run.Echo));
        return true;
    }

    // .FP [callsign]: the flight plan editor opens for the callsign's aircraft, else the selected one's, as Ctrl+click on its
    // track opens it; a callsign no aircraft has answers NO FLIGHT on STARS and ERAM's FLID NOT STORED on the ERAM, Mixed and
    // EuroScope layouts; no callsign with nothing selected, or more than one word, answers FORMAT (ERAM's ".FP FORMAT" on the ERAM path).
    private string? OpenFlightPlan(string[] words, bool eramPath)
    {
        AircraftModel? aircraft = words switch
        {
            [_] => Main.SelectedAircraft,
            [_, var callsign] => FindAircraft(callsign),
            _ => null,
        };
        if (aircraft is not null)
        {
            FlightPlanEditorManager.Open(aircraft, Main);
            return null;
        }

        if (words.Length != 2)
        {
            return (eramPath) ? EramResponseTexts.FormatOf(words[0]) : StarsErrorText.Format;
        }

        return (IsEramEntryLayout) ? FlidNotStoredMessage : StarsErrorText.NoFlight;
    }

    /// <summary>
    /// Runs a <c>MAPS</c> entry with a map number on the Scope, sending nothing: toggles the map with that STARS id
    /// (<see cref="ToggleMapByStarsId"/>) and has the bars leave their open submenu, as the MAPS page closes on CRC; a number no
    /// map has answers <see cref="StarsErrorText.IllegalMap"/>, and the MAPS page stays open.
    /// </summary>
    /// <returns>False when <paramref name="entry"/> is no <c>MAPS</c> entry with a map number.</returns>
    private bool TryRunMapToggle(EntryRun run)
    {
        if (StarsEntryParser.TryRead(run.Text, run.Key) is not { Need: StarsEntryNeed.MapToggle, MapId: { } mapId })
        {
            return false;
        }

        string entry = run.Echo;
        Main.AddHistory("", entry);
        if (!ToggleMapByStarsId(mapId))
        {
            ShowResponse(new ScopeEntryResponse(ScopeResponseKind.Error, StarsErrorText.IllegalMap, entry, []));
            return true;
        }

        if (IsBarSubmenuOpen)
        {
            LeaveBarSubmenus();
        }

        ShowResponse(new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, []));
        return true;
    }

    // A STARS entry ending in the callsign a click filled runs without it, on that track (CRC's slew); any other on the
    // selected aircraft.
    private (string? Text, string? Refusal) ResolveEntry(
        EntryRun run,
        ScopeEntryReading reading,
        ScopeSlew? clicked,
        string? ownerTemplateId,
        bool eramPath
    ) =>
        (clicked is { } slew)
            ? ResolveSendText(
                slew.Text,
                ScopeEntryClassifier.Classify(slew.Text, ProfileKind, ownerTemplateId, Main.Preferences.CommandScheme, run.Key),
                slew,
                run.Key,
                eramPath
            )
            : ResolveSendText(run.Text, reading, new ScopeSlew(Main.SelectedAircraft, run.Text, false), run.Key, eramPath);

    /// <summary>
    /// The slew a click gave <paramref name="entry"/>: when its last word is the callsign the last click filled, and the entry
    /// without that word reads, in the clicked track's dialect (an open RP's own: <see cref="EntryOwnerFor"/>), as a STARS entry
    /// whose CRC form ends in a slew (one with an answer for no slew, bare <c>HND</c>, bare <c>*J</c>/<c>*P</c>, or a server
    /// function), that track and the entry without its callsign; null otherwise, so a typed trailing callsign reads as typed.
    /// </summary>
    private ScopeSlew? ClickedSlew(EntryRun run, IReadOnlyList<string> clicks)
    {
        if ((clicks.Count == 0) || (WithoutClickedCallsign(run, clicks[^1]) is not { } rest))
        {
            return null;
        }

        string callsign = clicks[^1];
        bool stars =
            ScopeEntryClassifier.Classify(rest, ProfileKind, EntryOwnerFor(OwnerTemplateIdOf(callsign)), Main.Preferences.CommandScheme, run.Key).Kind
            == ScopeEntryKind.Stars;
        return (stars && EndsInSlew(StarsEntryParser.TryRead(rest, run.Key)) && (FindAircraft(callsign) is { } ac))
            ? new ScopeSlew(ac, rest, true)
            : null;
    }

    // The entry without its last word when that word is callsign, the last click's: a pending key command's parameters may be
    // the callsign alone, the command then the rest. The last word is the click's own only when its fill appended it: a click on
    // a track the entry already names leaves the entry as it was, and that word stays the entry's text. Null when the last word
    // is not callsign.
    private string? WithoutClickedCallsign(EntryRun run, string callsign)
    {
        string entry = run.Text;
        int space = entry.LastIndexOf(' ');
        if (((space < 0) && (run.Key is null)) || !string.Equals(entry[(space + 1)..], callsign, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _lastFillChanged ? entry[..Math.Max(space, 0)].TrimEnd() : entry;
    }

    // Whether a STARS entry's CRC form ends in a slew, or takes an optional one (a server function other than CO, whose flight
    // is a FLID in its text, so a clicked callsign stays text).
    private static bool EndsInSlew(StarsEntryRead? read) =>
        read
            is (
                    { WithoutSlew: not null }
                    or { Need: StarsEntryNeed.RingRemoval }
                    or { Need: StarsEntryNeed.HandoffAccept, Callsign: null }
                    or { Need: StarsEntryNeed.ServerCommand }
                )
                and not { ServerType: "Coordination" };

    // The command scheme an entry's YAAT command is written in: a STARS entry's translation in the default verbs, any other
    // entry in the user's own.
    private CommandScheme SendSchemeFor(ScopeEntryKind kind) =>
        (kind == ScopeEntryKind.Stars) ? CommandScheme.Default() : Main.Preferences.CommandScheme;

    // Puts the entry Enter ran in the Scope's history and empties the preview; returns the clicked track the entry held.
    private string? TakeEntry(EntryRun run)
    {
        _entryHistory.Add((run.Text, run.Key));
        if (_entryHistory.Count > EntryHistoryCap)
        {
            _entryHistory.RemoveAt(0);
        }

        _entryHistoryIndex = -1;
        _savedEntry = "";
        _savedPickedCallsign = null;
        _savedEntryKey = null;
        SetEntryKey(null);
        string? pickedCallsign = _pickedCallsign;
        _pickedCallsign = null;
        EntryText = "";
        IsEntryInsert = false;
        return pickedCallsign;
    }

    // The text a non-ERAM entry sends, or null and its refusal: an entry that reads as nothing answers FORMAT, a STARS entry
    // with no YAAT command CRC's category where CRC refuses it (StarsRefusal), else NOT SUPPORTED. A $ command sends as it reads:
    // a clicked track is in its text already (the click fill wrote it), and one naming no callsign is for the selected aircraft,
    // which SendTextAsync supplies.
    private (string? Text, string? Refusal) ResolveSendText(
        string entry,
        ScopeEntryReading reading,
        ScopeSlew slew,
        ScopeKeyBinding? key,
        bool eramPath
    ) =>
        reading.Kind switch
        {
            ScopeEntryKind.None => (null, (eramPath) ? EramResponseTexts.FormatOf(entry) : FormatMessage),
            _ when !reading.Supported => (null, StarsRefusal(entry, slew.Aircraft, key)),
            ScopeEntryKind.Stars => ResolveStarsEntry(entry, reading.SendText, slew, key),
            _ => (reading.SendText, null),
        };

    // The answer to a STARS entry with no YAAT command: CRC's category where CRC refuses it, else, with no slewed aircraft, its
    // answer for no slew, else NOT SUPPORTED.
    private static string StarsRefusal(string entry, AircraftModel? slewed, ScopeKeyBinding? key) =>
        StarsEntryParser.TryRead(entry, key) switch
        {
            { Error: { } error } => error,
            { WithoutSlew: { } withoutSlew } when slewed is null => withoutSlew,
            _ => NotSupportedMessage,
        };

    // Sends sendText, the entry's YAAT command written in scheme, through the pilot path with the Scope's own sink; its answer
    // the response.
    private async Task SendEntryAsync(string entry, string sendText, CommandScheme scheme, int seq, bool eramPath)
    {
        var sink = new ScopeEntrySink(Main, (error, echo) => PilotRefusalText(error, echo, eramPath));
        try
        {
            LastSentEntryText = sendText;
            await ((YaatEntrySender is { } send) ? send(sendText, sink, scheme) : Main.SendTextAsync(sendText, sink, scheme));
        }
        catch (Exception ex)
        {
            Log.ScopeEntryFailed(ex);
            sink.ReportError(ex.Message);
        }

        if (!sink.AddedHistory)
        {
            Main.AddHistory("", entry);
        }

        Answer(seq, CaInhibitAnswer(sendText, sink.ResponseTo(entry)));
    }

    // CRC's wording for a refusal the pilot path words long: the STARS short code on the STARS layout, CRC's ERAM text on the ERAM
    // path; on Mixed's STARS path (a STARS-owned track or pending STARS key) the pilot path's
    // own wording stays, and any other text as it came.
    private string PilotRefusalText(string error, string entry, bool eramPath) =>
        (!IsEramEntryLayout) ? StarsPilotRefusalText(error)
        : (eramPath) ? EramPilotRefusalText(error, entry)
        : error;

    private static string StarsPilotRefusalText(string error) =>
        error switch
        {
            MainViewModel.NoAircraftMatchedMessage => StarsErrorText.NoTrack,
            MainViewModel.SelectAircraftFirstMessage => StarsErrorText.Format,
            _ => error,
        };

    private static string EramPilotRefusalText(string error, string entry) =>
        error switch
        {
            MainViewModel.NoAircraftMatchedMessage => EramResponseTexts.FlidNotStored,
            MainViewModel.SelectAircraftFirstMessage => EramResponseTexts.FormatOf(entry),
            _ => error,
        };

    /// <summary>
    /// <paramref name="response"/>, unless <paramref name="sendText"/> is a CA inhibit (<c>CAINH</c>, which STARS <c>CA K</c>
    /// and F11's <c>CA </c> send) and the Sim answered it: that inhibit acts on the student's display as well, so the Scope
    /// names it (7110.65 §5-14-6.c.4), its direction the Sim's own "inhibited" or "enabled".
    /// </summary>
    internal static ScopeEntryResponse CaInhibitAnswer(string sendText, ScopeEntryResponse response)
    {
        string[] words = sendText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool isInhibit = (words.Length > 0) && words[^1].TrimStart('$').Equals("CAINH", StringComparison.OrdinalIgnoreCase);
        if ((response.Kind != ScopeResponseKind.Text) || !isInhibit)
        {
            return response;
        }

        string? message =
            response.Message.Contains("inhibited", StringComparison.OrdinalIgnoreCase) ? CaInhibitedMessage
            : response.Message.Contains("enabled", StringComparison.OrdinalIgnoreCase) ? CaEnabledMessage
            : null;
        return (message is null) ? response : response with { Message = message };
    }

    /// <summary>
    /// Runs the ERAM <paramref name="entry"/> a click on <paramref name="callsign"/>'s block produced: to the server's ERAM
    /// dispatch with <paramref name="callsign"/> as the clicked track (sent as a pick where it is a token of its own), its
    /// answer the response. As CRC's automatic entries, it joins no Scope entry recall (Up, Down, Ctrl+R), though the terminal
    /// log still records it, and the preview text is left as it is.
    /// </summary>
    internal Task RunEramText(string callsign, string entry)
    {
        Task run = RunEramEntryAsync(entry, callsign, ++_entrySeq);
        LastEntryRun = run;
        return run;
    }

    // An ERAM entry the Scope answers itself (ScopeEntryClassifier.IsLocalEramEntry): MR, WR, AR, QD, or a QB of codes only.
    private ScopeEntryResponse RunLocalEramEntry(string entry)
    {
        string[] words = entry.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words[0] switch
        {
            "WR" => RunWr(entry, words[1..]),
            "AR" => RunAr(entry, words[1..]),
            "QD" => RunQd(entry, words[1..]),
            ScopeEntryClassifier.BeaconCodeVerb => RunQb(entry, words[1..]),
            "MR" => RunMr(entry),
            _ => throw new UnreachableException($"No local ERAM entry for the verb '{words[0]}'."),
        };
    }

    // WR, CRC's weather request (InputManager.ProcessWR), answered here with nothing sent: WR <station> adds the station to the
    // WX REPORT list or removes it, ACCEPT WEATHER STAT REQ; WR R <station> prints the room's METAR for it, or NOT ADAPTED when
    // the room has none. CRC's own refusals: MESSAGE TOO SHORT or TOO LONG, <station> FORMAT.
    private ScopeEntryResponse RunWr(string entry, string[] parameters)
    {
        bool print = (parameters.Length > 0) && (parameters[0] == "R");
        int count = print ? 2 : 1;
        if ((ParameterCountError(parameters, count, count) ?? StationFormatError(parameters[^1])) is { } error)
        {
            return KeyError(error, entry);
        }

        string station = MetarParser.ToIcao(parameters[^1]);
        if (!print)
        {
            EramWeatherReports = Toggled(EramWeatherReports, station);
            return new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, ["WEATHER STAT REQ"]);
        }

        return (EramListRows.MetarOf(Main.Metars, station) is { } metar)
            ? new ScopeEntryResponse(ScopeResponseKind.Text, metar, entry, [])
            : KeyError(EramResponseTexts.NotAdapted, entry);
    }

    // AR, CRC's altimeter request (InputManager.ProcessAR), answered here with nothing sent: AR <station> adds the station to the
    // ALTIM SET list or removes it, ACCEPT ALTIMETER REQ; MESSAGE TOO SHORT or TOO LONG, <station> FORMAT.
    private ScopeEntryResponse RunAr(string entry, string[] parameters)
    {
        if ((ParameterCountError(parameters, 1, 1) ?? StationFormatError(parameters[0])) is { } error)
        {
            return KeyError(error, entry);
        }

        EramAltimeters = Toggled(EramAltimeters, MetarParser.ToIcao(parameters[0]));
        return new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, ["ALTIMETER REQ"]);
    }

    // QD, CRC's altitude limit entry (InputManager.ProcessQD), answered here with nothing sent: three digits, B, three digits
    // with the low below the high sets the target and LDB limits both, ACCEPT MODIFIED ALT LIMITS, else INVALID ALTITUDE LIMITS;
    // any other argument is an AR (so QD 1B99 is a station). CRC's own refusals: MESSAGE TOO SHORT or TOO LONG.
    private ScopeEntryResponse RunQd(string entry, string[] parameters)
    {
        if (ParameterCountError(parameters, 1, 1) is { } error)
        {
            return KeyError(error, entry);
        }

        if (!EramAltitudeLimits.IsQdShape(parameters[0]))
        {
            return RunAr(entry, parameters);
        }

        if (EramAltitudeLimits.ParseQd(parameters[0]) is not { } limits)
        {
            return KeyError(EramResponseTexts.InvalidAltitudeLimits, entry);
        }

        EramTargetAltitudeLimits = limits;
        EramLdbAltitudeLimits = limits;
        return new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, ["MODIFIED ALT LIMITS"]);
    }

    // QB of four-digit codes only, CRC's beacon code list update (InputManager.ProcessBeaconCodeSelectionListUpdate): the entry's
    // codes, each once (a repeat dropped, order kept), are each added to the CODE list or removed, ACCEPT BC LIST UPDATE. A code
    // that is not octal answers BCN CODE FORMAT; more than nine distinct codes in the entry, or a list that would hold more than
    // nine, MESSAGE TOO LONG; either way the list is unchanged.
    private ScopeEntryResponse RunQb(string entry, string[] codes)
    {
        if (!codes.All(IsOctalCode))
        {
            return KeyError(EramResponseTexts.BcnCodeFormat, entry);
        }

        string[] distinct = [.. codes.Distinct(StringComparer.Ordinal)];
        List<string> next = [.. EramBeaconCodes];
        foreach (string code in distinct)
        {
            next = Toggled(next, code);
        }

        if ((distinct.Length > MaxEramBeaconCodes) || (next.Count > MaxEramBeaconCodes))
        {
            return KeyError(EramResponseTexts.MessageTooLong, entry);
        }

        EramBeaconCodes = next;
        return new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, ["BC LIST UPDATE"]);
    }

    // CRC's RequireParameterCount: MESSAGE TOO SHORT below min, MESSAGE TOO LONG above max, else null.
    private static string? ParameterCountError(string[] parameters, int min, int max) =>
        (parameters.Length < min) ? EramResponseTexts.MessageTooShort
        : (parameters.Length > max) ? EramResponseTexts.MessageTooLong
        : null;

    // CRC's AirportIdRegex: three or four letters or digits, else "<station> FORMAT".
    private static string? StationFormatError(string station) =>
        ((station.Length is 3 or 4) && station.All(char.IsAsciiLetterOrDigit)) ? null : $"{station} FORMAT";

    // The list with the item removed when it holds it, else added at the end: how CRC's WR, AR and QB toggle an entry.
    private static List<string> Toggled(IReadOnlyList<string> list, string item) =>
        list.Contains(item, StringComparer.Ordinal) ? [.. list.Where(i => i != item)] : [.. list, item];

    // MR, CRC's GeoMap request (InputManager.ProcessMR), answered here with nothing sent: bare, the GeoMaps' names or NO MAPS
    // DEFINED; with one GeoMap name (any case), a switch to that GeoMap; an unknown name, or none loaded, MAP UNAVAILABLE; more
    // than one parameter, MESSAGE TOO LONG.
    private ScopeEntryResponse RunMr(string entry)
    {
        string[] parameters = entry.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1..];
        if (parameters.Length > 1)
        {
            return KeyError(EramResponseTexts.MessageTooLong, entry);
        }

        IReadOnlyList<EramGeoMapConfig> geoMaps = Main.ScopeMaps.EramGeoMaps;
        if (parameters.Length == 0)
        {
            return (geoMaps.Count == 0)
                ? KeyError("NO MAPS DEFINED", entry)
                : new ScopeEntryResponse(ScopeResponseKind.Text, "AVAILABLE GEOMAPS: " + string.Join(' ', geoMaps.Select(g => g.Name)), entry, []);
        }

        if (geoMaps.FirstOrDefault(g => string.Equals(g.Name, parameters[0], StringComparison.OrdinalIgnoreCase)) is not { } match)
        {
            return KeyError("MAP UNAVAILABLE", entry);
        }

        // CRC clears every filter on a map request, the current GeoMap's included.
        EramActiveFilters = 0;
        SetEramGeoMap(match.Id);
        return new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, ["MAP REQUEST", match.Name]);
    }

    // An ERAM entry, the run numbered seq: in the history as typed, then to the server's ERAM dispatch with ERAM's own
    // characters where its keys typed them, its answer the response. Only this path maps: a $ command typed on an ERAM Scope
    // sends as typed. The clicked track's callsign, when still in the entry, goes as a pick of that aircraft.
    private async Task RunEramEntryAsync(string entry, string? pickedCallsign, int seq)
    {
        Main.AddHistory("", entry);
        if (ScopeEntryClassifier.IsLocalEramEntry(entry))
        {
            Answer(seq, RunLocalEramEntry(entry));
            return;
        }

        Func<ScopeEramEntryDto, Task<ScopeEramEntryResultDto>> send = EramEntrySender ?? Main.SendScopeEramEntryAsync;
        try
        {
            ScopeEramEntryResultDto result = await send(ScopeEramEntryBuilder.Build(ScopeEramKeys.MapTyped(entry), pickedCallsign));
            Answer(seq, ScopeEramEntryBuilder.ResponseTo(result, entry));
        }
        catch (Exception ex)
        {
            Log.ScopeERAMEntryFailed(ex);
            string failure = (Main.IsConnected) ? EramResponseTexts.MessageFailed : EramResponseTexts.NotConnected;
            Answer(seq, new ScopeEntryResponse(ScopeResponseKind.Error, failure, entry, []));
        }
    }

    /// <summary>
    /// Runs <paramref name="dto"/>, a STARS function, on the server as Enter runs an entry that reads as one
    /// (<see cref="StarsEntryNeed.ServerCommand"/>), with <paramref name="entry"/> as typed for the history and the answer. Test
    /// seam.
    /// </summary>
    internal Task RunStarsServerText(string entry, ScopeStarsEntryDto dto)
    {
        Task run = RunStarsServerEntryAsync(entry, dto, ++_entrySeq);
        LastEntryRun = run;
        return run;
    }

    // The server function a STARS entry reads as (StarsEntryNeed.ServerCommand): its function, the translation of the entry
    // without its clicked callsign as the parameter text, and its slew's callsign. An entry that acts on CRC's slew (a VP voice
    // letter: WithoutSlew) takes the clicked track, else the selected one, as every Scope slew entry does; with neither it is
    // null, so ResolveEntry answers its WithoutSlew and nothing is sent. An RP of clicked tracks only (clicks, the entry's click
    // record) sends them as its two slews, never as text. Null for any other entry.
    private ScopeStarsEntryDto? StarsServerEntry(EntryRun run, ScopeSlew? clicked, IReadOnlyList<string> clicks)
    {
        if (RepositionSlewsOf(run.Text, clicks, run.Key) is { } slews)
        {
            return RepositionEntry(slews, null);
        }

        if (StarsEntryParser.TryRead(clicked?.Text ?? run.Text, run.Key) is not { Need: StarsEntryNeed.ServerCommand, ServerType: { } type } read)
        {
            return null;
        }

        bool needsSlew = read.WithoutSlew is not null;
        AircraftModel? slew = needsSlew ? (clicked?.Aircraft ?? Main.SelectedAircraft) : clicked?.Aircraft;
        return (needsSlew && (slew is null)) ? null : new ScopeStarsEntryDto(type, read.Translation, slew?.Callsign, null, null, null);
    }

    // The clicked tracks of an RP entry whose text after the word is only the tracks its clicks filled, in order (CRC's slew
    // forms 2 and 3: no track yet, a first slew, or both); null for any other entry, an RP with a typed FLID included (form 1,
    // which runs on its one clicked track as any server function does).
    private static IReadOnlyList<string>? RepositionSlewsOf(string entry, IReadOnlyList<string> clicks, ScopeKeyBinding? key) =>
        (
            (clicks.Count <= 2)
            && (StarsEntryParser.TryRead(entry.Trim(), key) is { ServerType: StarsEntryParser.TrackRepositionType } read)
            && (read.Translation ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).SequenceEqual(clicks, StringComparer.OrdinalIgnoreCase)
        )
            ? clicks
            : null;

    // An RP of clicked tracks as the server's TrackReposition takes it: the first slew, then the second slew or the clicked map
    // location, and no parameter text.
    private static ScopeStarsEntryDto RepositionEntry(IReadOnlyList<string> slews, LatLon? location) =>
        new(
            StarsEntryParser.TrackRepositionType,
            null,
            slews.ElementAtOrDefault(0),
            slews.ElementAtOrDefault(1),
            null,
            (location is { } at) ? new ScopeLatLonDto(at.Lat, at.Lon) : null
        );

    // A left click on the map while an RP of clicked tracks reads as STARS (CRC's form 2): after its first slew the point is the
    // reposition target and the entry runs; before any slew the click is taken and does nothing, the entry staying open and
    // nothing sent. False for any other entry, whose click fills the point as before.
    private bool TryCompleteRepositionAt(LatLon point)
    {
        if ((RepositionSlewsOf(EntryText, _clickSlews, _entryKey) is not { } slews) || !RepositionReadsStars)
        {
            return false;
        }

        if (slews.Count == 1)
        {
            string text = EntryText.Trim();
            var run = new EntryRun(text, _entryKey, EntryEcho(text, _entryKey));
            ScopeStarsEntryDto dto = RepositionEntry(slews, point);
            TakeEntry(run);
            LastEntryRun = RunStarsServerEntryAsync(run.Echo, dto, ++_entrySeq);
        }

        return true;
    }

    // Whether the RP entry reads as STARS in its own dialect (EntryOwnerFor): its first slew's owner's, else the selection's when
    // its RP word went in.
    private bool RepositionReadsStars =>
        ScopeEntryClassifier.Classify(EntryText, ProfileKind, EntryOwnerFor(SelectedOwnerTemplateId), Main.Preferences.CommandScheme, _entryKey).Kind
        == ScopeEntryKind.Stars;

    // A STARS function the server runs, the run numbered seq: in the history as typed, then to the server's STARS dispatch. An
    // acceptance with a readout shows its lines, as CRC's readout area does; one without answers as any accepted STARS entry
    // does (nothing shown); a refusal of YAAT's own shows unchanged, and a CRC DisplayError as CRC's preview shows it
    // (StarsRefusalText).
    private async Task RunStarsServerEntryAsync(string entry, ScopeStarsEntryDto dto, int seq)
    {
        Main.AddHistory("", entry);
        Func<ScopeStarsEntryDto, Task<ScopeStarsEntryResultDto>> send = StarsEntrySender ?? Main.SendScopeStarsEntryAsync;
        try
        {
            ScopeStarsEntryResultDto result = await send(dto);
            Answer(seq, StarsServerAnswer(entry, result));
        }
        catch (Exception ex)
        {
            Log.ScopeSTARSEntryFailed(ex);
            Answer(seq, new ScopeEntryResponse(ScopeResponseKind.Error, ex.Message, entry, []));
        }
    }

    // The answer to a server STARS function: a refusal, else the readout's lines with no echo, else a silent accept.
    private static ScopeEntryResponse StarsServerAnswer(string entry, ScopeStarsEntryResultDto result) =>
        result switch
        {
            { Ok: false } => new ScopeEntryResponse(ScopeResponseKind.Error, StarsRefusalText(result.Error), entry, []),
            { Readout: [var first, ..] lines } => new ScopeEntryResponse(ScopeResponseKind.Readout, first, "", [.. lines.Skip(1)]),
            _ => new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, []),
        };

    /// <summary>
    /// A server refusal as the Scope shows it: one of YAAT's own (<see cref="ServerConnection.IsYaatStarsRefusal"/>) as it is, a CRC
    /// DisplayError as CRC's STARS preview shows one (its ShowError): upper-cased, with no trailing period.
    /// </summary>
    internal static string StarsRefusalText(string? error)
    {
        if (ServerConnection.IsYaatStarsRefusal(error))
        {
            return error;
        }

        string text = (error ?? "").Trim();
        return (text.EndsWith('.') ? text[..^1] : text).ToUpperInvariant();
    }

    /// <summary>
    /// The text a supported STARS entry sends, once the rows that need the Scope's state have it. <paramref name="slew"/> is
    /// CRC's slew (a clicked track, else the selected aircraft): an entry that acts on one (it has a
    /// <see cref="StarsEntryRead.WithoutSlew"/>) answers that when there is none, else runs on it (<see cref="ResolveOnSlew"/>);
    /// any other runs by what it needs (<see cref="ResolveStarsNeed"/>). An MF Y entry's one token: with a track slewed it is that
    /// track's scratchpad 1 text; with none it is the FLID, whose scratchpad 1 is cleared, or its answer for no slew when no
    /// aircraft has that callsign (<see cref="StarsEntryRead.TranslationWithoutSlew"/>).
    /// </summary>
    /// <returns>The text to send, or null and the refusal to answer with.</returns>
    private (string? Text, string? Refusal) ResolveStarsEntry(string entry, string translation, ScopeSlew slew, ScopeKeyBinding? key)
    {
        if (StarsEntryParser.TryRead(entry, key) is not { } read)
        {
            return (translation, null);
        }

        if (read.WithoutSlew is not { } withoutSlew)
        {
            return ResolveStarsNeed(read, translation, slew);
        }

        if (slew.Aircraft is { } slewed)
        {
            return ResolveOnSlew(read, translation, slewed);
        }

        return (read.TranslationWithoutSlew is { } onCallsign) ? ResolveTokenAsCallsign(read, onCallsign, withoutSlew) : (null, withoutSlew);
    }

    // With nothing slewed the entry's token is a FLID: sends the entry's command for no slew when the Scope has that callsign,
    // else its answer for no slew.
    private (string? Text, string? Refusal) ResolveTokenAsCallsign(StarsEntryRead read, string onCallsign, string withoutSlew) =>
        ((read.Callsign is { } callsign) && IsKnownCallsign(callsign)) ? (onCallsign, null) : (null, withoutSlew);

    /// <summary>
    /// An entry that acts on the slewed track <paramref name="slewed"/>: <c>*J</c>/<c>*P</c> with a size and bare <c>MF R</c>
    /// name it after the translation, bare <c>**</c> converts its point-out or force-quicklooks it
    /// (<see cref="ResolvePointoutOrQuicklook"/>), and a leader direction names it first.
    /// </summary>
    private (string? Text, string? Refusal) ResolveOnSlew(StarsEntryRead read, string translation, AircraftModel slewed) =>
        read.Need switch
        {
            StarsEntryNeed.RingPlacement or StarsEntryNeed.SelectedTrack => ($"{translation} {slewed.Callsign}", null),
            StarsEntryNeed.ConvertPointoutOrQuicklook => ResolvePointoutOrQuicklook(translation, slewed),
            _ => ($"{slewed.Callsign} {translation}", null),
        };

    /// <summary>
    /// An entry that needs no slew by what it needs: bare <c>HND</c> accepts a handoff (<see cref="ResolveHandoff"/>), bare
    /// <c>*J</c>/<c>*P</c> remove the slewed track's Scope ring, and <c>MF L&lt;d&gt; &lt;id&gt;</c> finds the id's track
    /// (<see cref="ResolveLeaderForTrack"/>).
    /// </summary>
    private (string? Text, string? Refusal) ResolveStarsNeed(StarsEntryRead read, string translation, ScopeSlew slew) =>
        read.Need switch
        {
            StarsEntryNeed.HandoffAccept => ResolveHandoff(read, translation, slew),
            StarsEntryNeed.RingRemoval => ResolveRingRemoval(read.Ring, slew.Aircraft),
            StarsEntryNeed.LeaderForTrack when read.TrackId is { } id => ResolveLeaderForTrack(id, translation),
            // The parser always gives MF L<d> <id> its id; an entry without one cannot be read.
            StarsEntryNeed.LeaderForTrack => (null, StarsErrorText.Format),
            _ => (translation, null),
        };

    /// <summary>
    /// <c>HND</c> with no handoff id accepts, never cancels: a typed (partial) callsign is matched as the pilot path matches one,
    /// and the command names the matched aircraft's full callsign; with none typed it is for the slewed track (a click, else the
    /// selected aircraft); with no slew either, for the handoff to the acting position nearest the home centre, else
    /// <see cref="StarsErrorText.NoFlight"/>, as CRC's bare HND (InputManager.ProcessHandoffCommand).
    /// </summary>
    private (string? Text, string? Refusal) ResolveHandoff(StarsEntryRead read, string translation, ScopeSlew slew)
    {
        if (read.Callsign is { } callsign)
        {
            return (CallsignMatcher.Match(callsign, Main.Aircraft).Match is { } typed) ? ($"{typed.Callsign} ACCEPT", null) : (translation, null);
        }

        if (slew.Aircraft is { } slewed)
        {
            return (slew.Clicked ? $"{slewed.Callsign} {translation}" : translation, null);
        }

        return (NearestIncomingHandoff() is { } nearest) ? ($"{nearest.Callsign} {translation}", null) : (null, StarsErrorText.NoFlight);
    }

    // The aircraft in handoff to the acting position nearest the Scope's home centre (its map source centre: the primary
    // airport when its position is known, else the first area's centre; CRC orders the area's visibility centre first, a
    // difference booked on its own), or the display centre while there is no home centre; null with none, or while the acting
    // position is unknown.
    private AircraftModel? NearestIncomingHandoff()
    {
        if (ActingAs() is not { } acting)
        {
            return null;
        }

        LatLon centre = HomeCenter(Main.ScopeMaps) ?? new LatLon(CenterLat, CenterLon);
        return Main
            .Aircraft.Where(ac => TrackCoordinationView.IsHandoffToActing(HandoffPeerOf(ac), RedirectedByOf(ac), acting))
            .MinBy(ac => GeoMath.DistanceNm(ac.Position, centre));
    }

    /// <summary>
    /// Bare <c>**</c> on the slewed track: <c>POHO</c> converts a point-out pending to the acting position, else <c>FQL</c>
    /// force-quicklooks the track to the acting position's own TCP, each named for the track;
    /// <see cref="StarsErrorText.IllegalPosition"/> while the acting position is unknown.
    /// </summary>
    private (string? Text, string? Refusal) ResolvePointoutOrQuicklook(string translation, AircraftModel ac)
    {
        if (ActingAs() is not { } acting)
        {
            return (null, StarsErrorText.IllegalPosition);
        }

        bool pointoutToUs =
            AircraftCommandApplicability.HasPendingPointout(ac) && TrackCoordinationView.IsPointoutToActing(ac.PointoutRecipientCode, acting);
        return ($"{ac.Callsign} {(pointoutToUs ? translation : $"FQL {Main.ActiveTcp}")}", null);
    }

    /// <summary>
    /// <c>MF L&lt;d&gt; &lt;id&gt;</c>: <paramref name="direction"/> (the translation, <c>LDR d</c>) for the track <paramref name="id"/>
    /// names, as CRC's LookupAssociatedTrack finds it: a four-digit beacon code (<see cref="MainViewModel.TracksWithBeacon"/>),
    /// else a callsign matched whole, ignoring case. None is <see cref="StarsErrorText.NoTrack"/>, several
    /// <see cref="StarsErrorText.DuplicateTrack"/>; a one- or two-digit line number has no YAAT meaning
    /// (<see cref="StarsErrorText.NotSupported"/>).
    /// </summary>
    private (string? Text, string? Refusal) ResolveLeaderForTrack(string id, string direction)
    {
        if ((id.Length <= 2) && id.All(char.IsAsciiDigit))
        {
            return (null, StarsErrorText.NotSupported);
        }

        AircraftModel[] tracks =
            (id.Length == 4) && id.All(char.IsAsciiDigit)
                ? Main.TracksWithBeacon(id)
                : [.. Main.Aircraft.Where(ac => string.Equals(ac.Callsign, id, StringComparison.OrdinalIgnoreCase))];
        return tracks switch
        {
            [] => (null, StarsErrorText.NoTrack),
            [AircraftModel track] => ($"{track.Callsign} {direction}", null),
            _ => (null, StarsErrorText.DuplicateTrack),
        };
    }

    // The position the client acts as; null while it is unknown.
    private ActingPosition? ActingAs() =>
        string.IsNullOrEmpty(Main.ActiveTcp) ? null : new ActingPosition(Main.ActingCallsign, Main.ActingTrackFacilityId, Main.ActiveTcp);

    private static TrackPositionIdentity HandoffPeerOf(AircraftModel ac) => new(ac.HandoffPeer, ac.HandoffPeerFacilityId, ac.HandoffPeerSectorCode);

    private static TrackPositionIdentity RedirectedByOf(AircraftModel ac) =>
        new(ac.HandoffRedirectedByCallsign, ac.HandoffRedirectedByFacilityId, ac.HandoffRedirectedBySectorCode);

    // Bare *J / *P: the slewed track's ring of that kind, at its size, which the ring command toggles off. With no slew it is
    // CRC's FORMAT, a ring removal needing a track; on a track with no such ring CRC's ILL FNCT ("Selected track is not
    // displaying a J-Ring"). ERAM and Mixed keep YAAT's own wording, their layout unchanged.
    private (string? Text, string? Refusal) ResolveRingRemoval(ScopeRingTool tool, AircraftModel? slewed)
    {
        if (slewed is not { } ac)
        {
            return (null, IsEramEntryLayout ? MainViewModel.NoAircraftMatchedMessage : StarsErrorText.Format);
        }

        ScopeTrackRings rings = RingsOf(ac.Callsign);
        double? size = (tool == ScopeRingTool.JRing) ? rings.JRingNm : rings.ConeNm;
        string kind = ScopeRingTools.NameOf(tool);
        return (size is { } nm)
            ? ($".scope rings {kind} {nm.ToString("0.#", CultureInfo.InvariantCulture)} {ac.Callsign}", null)
            : (null, NoRingText(tool, ac.Callsign));
    }

    // A track with no ring of the kind asked for: CRC's ILL FNCT on STARS, YAAT's own wording on ERAM and Mixed.
    private string NoRingText(ScopeRingTool tool, string callsign) =>
        IsEramEntryLayout ? $"No {((tool == ScopeRingTool.JRing) ? "J-ring" : "cone")} on {callsign}" : StarsErrorText.IllegalFunction;

    // A new entry on STARS takes the place of the response shown in its one area, and drops the answer of a run still in flight.
    private void SetEntry(string text)
    {
        if (!IsEramEntryLayout && (EntryText.Length == 0) && (text.Length > 0))
        {
            EntryResponse = null;
            _entrySeq++;
        }

        EntryText = text;
        EntryCaret = text.Length;
    }

    private static IEnumerable<string> Wrap(string text)
    {
        for (int start = 0; start < text.Length; start += EntryLineWidth)
        {
            yield return text.Substring(start, Math.Min(EntryLineWidth, text.Length - start));
        }
    }

    /// <summary>
    /// Where a Scope entry reports: its last error or status becomes the Scope's response, its history and warnings go to the
    /// terminal as the command line's do, and its clear does nothing, as the Scope empties its preview on every Enter.
    /// </summary>
    private sealed class ScopeEntrySink(MainViewModel main, Func<string, string, string> refusalCode) : ICommandTextSink
    {
        private string? _error;
        private string _status = "";

        public bool AddedHistory { get; private set; }

        public void ReportStatus(string status) => _status = status;

        public void ReportError(string message) => _error = message;

        public void ClearInput() { }

        public void AddHistory(string callsign, string command)
        {
            main.AddHistory(callsign, command);
            AddedHistory = true;
        }

        public void AddWarning(string message) => main.AddWarningEntry(message);

        public ScopeEntryResponse ResponseTo(string entry) =>
            _error is { } error ? new ScopeEntryResponse(ScopeResponseKind.Error, refusalCode(error, entry), entry, [])
            : string.IsNullOrWhiteSpace(_status) ? new ScopeEntryResponse(ScopeResponseKind.Accept, AcceptMessage, entry, [])
            : new ScopeEntryResponse(ScopeResponseKind.Text, _status, entry, []);
    }
}

internal static partial class ScopeViewModelEntryLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Scope entry failed")]
    internal static partial void ScopeEntryFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Scope ERAM entry failed")]
    internal static partial void ScopeERAMEntryFailed(this ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Scope STARS entry failed")]
    internal static partial void ScopeSTARSEntryFailed(this ILogger logger, Exception ex);
}

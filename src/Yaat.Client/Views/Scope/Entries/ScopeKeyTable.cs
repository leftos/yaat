using Avalonia.Input;
using Yaat.Client.ViewModels;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Views.Scope.Entries;

/// <summary>
/// One Radar key: the key and modifiers that start it, the profile dialect it acts in, and either the entry word it types or
/// the action it runs (exactly one of the two).
/// </summary>
/// <param name="Key">The key pressed.</param>
/// <param name="Modifiers">The modifiers held, matched exactly.</param>
/// <param name="Dialect">The profile dialect the row binds the key for.</param>
/// <param name="Word">The entry word the key starts in the entry; null for an action row.</param>
internal sealed record ScopeKeyBinding(Key Key, KeyModifiers Modifiers, ScopeProfileKind Dialect, string? Word)
{
    /// <summary>The action the key runs (<see cref="ScopeViewModel.RunKeyAction(Key, KeyModifiers)"/>); null for a word row.</summary>
    public ScopeKeyAction? Action { get; init; }

    /// <summary>
    /// Whether, on Mixed with no owned track selected, this row's dialect takes the key even though the other dialect binds it
    /// too (ERAM's F9 stays QB, its F6 QU and its F2 QP there; STARS's VP, DA and RP need a STARS-owned track).
    /// </summary>
    public bool WinsUnownedMixed { get; init; }

    /// <summary>
    /// Whether, on Mixed, the key acts only when a track owned in this row's dialect is selected: with no track or an unowned
    /// one it starts nothing (STARS's CO, which ERAM's CO verb would otherwise read).
    /// </summary>
    public bool OwnedTrackOnlyOnMixed { get; init; }

    /// <summary>
    /// Whether the action runs when the key is let go of rather than when it is pressed (ERAM's Ctrl+Shift+D, as CRC steps its
    /// declutter level on release): the press only takes the key, so it types nothing and reaches no window hot key.
    /// </summary>
    public bool FiresOnRelease { get; init; }

    /// <summary>The key's name as Settings and the docs show it: CRC's key name for an action row, the word for a word row.</summary>
    public string Label { get; init; } = Word?.Trim() ?? "";

    /// <summary>
    /// The prompt CRC's STARS preview draws for the command the key starts (its PromptLines word), or null for a key that types
    /// its word as text, as CRC's ERAM keys do. A key with a prompt makes its command pending
    /// (<see cref="ScopeViewModel.EntryKey"/>): the entry then holds only the parameters typed after it, and the prompt is no text.
    /// </summary>
    public string? Prompt { get; init; }

    /// <summary>Whether the prompt is drawn with the first parameter character on its line (CRC's MULTIFUNC <c>F</c>).</summary>
    public bool PromptTakesFirstCharacter { get; init; }

    /// <summary>The command a pending key entry reads as: the row's word, else (MAPS) its label.</summary>
    public string Command => (Word ?? Label).Trim();
}

/// <summary>
/// What a Radar action key runs: CRC's STARS DCB keys and ERAM's PgUp, PgDn, Ctrl+Shift+B, Ctrl+Shift+O, Ctrl+Shift+D and Ins,
/// which start no entry word of their own (MAPS, RNG RING and PREF SET also make CRC's MAP, RR and PREF command pending).
/// </summary>
internal enum ScopeKeyAction
{
    /// <summary>CNTR: recentres the Radar on its home centre, as OFF CNTR does.</summary>
    Center,

    /// <summary>MAPS: opens the DCB's MAPS submenu and starts a <c>MAPS</c> entry, whose map number and Enter toggle that map.</summary>
    Maps,

    /// <summary>BRITE: opens the DCB's BRITE submenu.</summary>
    Brite,

    /// <summary>CHAR SIZE: opens the DCB's CHAR SIZE submenu.</summary>
    CharSize,

    /// <summary>SHIFT: shows the DCB's Aux page, or its Main page while Aux shows.</summary>
    Shift,

    /// <summary>DCB: hides the bar, or shows it again.</summary>
    Dcb,

    /// <summary>
    /// RNG RING: makes CRC's RR command pending, whose spacing (2, 5, 10 or 20) and Enter set the range ring spacing.
    /// </summary>
    RangeRing,

    /// <summary>PREF SET: opens the DCB's PREF submenu and makes CRC's PREF command pending, whose set name and Enter load that set.</summary>
    PrefSet,

    /// <summary>ERAM's PgUp: steps the vector one step longer along YAAT's VECTOR ladder, stopping at its longest.</summary>
    VectorLonger,

    /// <summary>ERAM's PgDn: steps the vector one step shorter along YAAT's VECTOR ladder, stopping at 0.</summary>
    VectorShorter,

    /// <summary>ERAM's Ctrl+Shift+B: resets every BRITE group to its default through <c>.scope brite default</c>.</summary>
    BriteDefault,

    /// <summary>ERAM's Ctrl+Shift+O: turns the range data block's offset to the next one, D45 after D315, through <c>.scope rdb</c>.</summary>
    RdbOffsetNext,

    /// <summary>ERAM's Ctrl+Shift+D, on release: steps the declutter level 0, 1, 2, 3 and back to 0.</summary>
    DeclutterNext,

    /// <summary>ERAM's Ins: toggles the entry between overstrike (the default) and insert.</summary>
    InsertToggle,
}

/// <summary>What a Radar hold key shows while it is held.</summary>
internal enum ScopeHoldKind
{
    /// <summary>STARS beacon code readout: each STARS block shows the beacon code in place of the callsign.</summary>
    BeaconReadout,

    /// <summary>ERAM type readout: the FDB's line 4 shows the aircraft type, as the TYPE DB-field button does.</summary>
    TypeReadout,
}

/// <summary>One Radar hold key: the key and modifiers that hold it, the dialect it acts in, and the readout it shows while held.</summary>
/// <param name="Key">The key held.</param>
/// <param name="Modifiers">The modifiers held when it is pressed, matched exactly.</param>
/// <param name="Dialect">The profile dialect the row binds the key for.</param>
/// <param name="Hold">The readout the key shows until it is let go.</param>
internal sealed record ScopeHoldBinding(Key Key, KeyModifiers Modifiers, ScopeProfileKind Dialect, ScopeHoldKind Hold);

/// <summary>
/// The Radar's key table: which key, with which modifiers, starts which entry word or runs which action in which dialect. A
/// row matches only the exact modifiers it names, so Shift+F3 never matches F3. The table holds the STARS and ERAM word rows,
/// the action rows (CRC's STARS DCB keys; ERAM's PgUp, PgDn, Ctrl+Shift+B, Ctrl+Shift+O, Ctrl+Shift+D and Ins; Ctrl+Shift+D's
/// fires on release, <see cref="ScopeKeyBinding.FiresOnRelease"/>), and apart from them the hold rows:
/// <see cref="Find"/> reads only the word rows, <see cref="FindAction"/> only the action rows, and <see cref="DialectsOf"/> and
/// <see cref="OnlyDialectOf(Key, KeyModifiers)"/> both. <see cref="Chords"/> lists every row's chord, which Settings' clash check reads.
/// </summary>
internal static class ScopeKeyTable
{
    private static readonly ScopeKeyBinding[] Bindings =
    [
        new(Key.F2, KeyModifiers.None, ScopeProfileKind.Stars, "RP ") { Prompt = "RP" },
        new(Key.F3, KeyModifiers.None, ScopeProfileKind.Stars, "INIT ") { Prompt = "IC" },
        new(Key.F4, KeyModifiers.None, ScopeProfileKind.Stars, "TERM ") { Prompt = "TC" },
        new(Key.F5, KeyModifiers.None, ScopeProfileKind.Stars, "HND ") { Prompt = "HD" },
        new(Key.F6, KeyModifiers.None, ScopeProfileKind.Stars, "DA ") { Prompt = "DA" },
        new(Key.F7, KeyModifiers.None, ScopeProfileKind.Stars, "MF ") { Prompt = "F", PromptTakesFirstCharacter = true },
        new(Key.F9, KeyModifiers.None, ScopeProfileKind.Stars, "VP ") { Prompt = "VP" },
        new(Key.F11, KeyModifiers.None, ScopeProfileKind.Stars, "CA ") { Prompt = "CA" },
        new(Key.F13, KeyModifiers.None, ScopeProfileKind.Stars, "CO ") { OwnedTrackOnlyOnMixed = true, Prompt = "RD" },
        new(Key.F3, KeyModifiers.Shift, ScopeProfileKind.Stars, "CO ") { OwnedTrackOnlyOnMixed = true, Prompt = "RD" },
        new(Key.End, KeyModifiers.None, ScopeProfileKind.Stars, "MIN ") { Prompt = "MIN" },
        new(Key.F10, KeyModifiers.Control, ScopeProfileKind.Stars, "RANGE ") { Prompt = "RANGE" },
        new(Key.F4, KeyModifiers.Control, ScopeProfileKind.Stars, "LLL ") { Prompt = "LLL" },
        new(Key.F11, KeyModifiers.Control, ScopeProfileKind.Stars, "WX ") { Prompt = "WX" },
        new(Key.Home, KeyModifiers.None, ScopeProfileKind.Stars, ".CONTACTME "),
        new(Key.F6, KeyModifiers.Control, ScopeProfileKind.Stars, ".FP "),
        StarsAction(Key.F1, KeyModifiers.Control, ScopeKeyAction.Center, "CNTR"),
        StarsAction(Key.F2, KeyModifiers.Control, ScopeKeyAction.Maps, "MAPS") with
        {
            Prompt = "MAP",
        },
        StarsAction(Key.F3, KeyModifiers.Control, ScopeKeyAction.Brite, "BRITE"),
        StarsAction(Key.F5, KeyModifiers.Control, ScopeKeyAction.CharSize, "CHAR SIZE"),
        StarsAction(Key.F7, KeyModifiers.Control, ScopeKeyAction.Shift, "SHIFT"),
        StarsAction(Key.F8, KeyModifiers.Control, ScopeKeyAction.Dcb, "DCB"),
        StarsAction(Key.F9, KeyModifiers.Control, ScopeKeyAction.RangeRing, "RNG RING") with
        {
            Prompt = "RR",
        },
        StarsAction(Key.Insert, KeyModifiers.None, ScopeKeyAction.PrefSet, "PREF SET") with
        {
            Prompt = "PREF",
        },
        new(Key.F1, KeyModifiers.None, ScopeProfileKind.Eram, "QF "),
        new(Key.F2, KeyModifiers.None, ScopeProfileKind.Eram, "QP ") { WinsUnownedMixed = true },
        new(Key.F3, KeyModifiers.None, ScopeProfileKind.Eram, "QT "),
        new(Key.F4, KeyModifiers.None, ScopeProfileKind.Eram, "QX "),
        new(Key.F5, KeyModifiers.None, ScopeProfileKind.Eram, "QZ "),
        new(Key.F6, KeyModifiers.None, ScopeProfileKind.Eram, "QU ") { WinsUnownedMixed = true },
        new(Key.F7, KeyModifiers.None, ScopeProfileKind.Eram, "QL "),
        new(Key.F8, KeyModifiers.None, ScopeProfileKind.Eram, "QQ "),
        new(Key.F9, KeyModifiers.None, ScopeProfileKind.Eram, "QB ") { WinsUnownedMixed = true },
        new(Key.F1, KeyModifiers.Shift, ScopeProfileKind.Eram, "DM "),
        new(Key.F8, KeyModifiers.Shift, ScopeProfileKind.Eram, "QR "),
        new(Key.F2, KeyModifiers.Shift, ScopeProfileKind.Eram, "QD "),
        new(Key.F7, KeyModifiers.Shift, ScopeProfileKind.Eram, "WR "),
        new(Key.Home, KeyModifiers.None, ScopeProfileKind.Eram, ".CONTACTME ") { WinsUnownedMixed = true },
        new(Key.F6, KeyModifiers.Control, ScopeProfileKind.Eram, ".FP ") { WinsUnownedMixed = true },
        EramAction(Key.PageUp, KeyModifiers.None, ScopeKeyAction.VectorLonger, "VECTOR LONGER"),
        EramAction(Key.PageDown, KeyModifiers.None, ScopeKeyAction.VectorShorter, "VECTOR SHORTER"),
        EramAction(Key.B, KeyModifiers.Control | KeyModifiers.Shift, ScopeKeyAction.BriteDefault, "BRITE DEFAULT"),
        EramAction(Key.O, KeyModifiers.Control | KeyModifiers.Shift, ScopeKeyAction.RdbOffsetNext, "RDB OFFSET"),
        EramAction(Key.D, KeyModifiers.Control | KeyModifiers.Shift, ScopeKeyAction.DeclutterNext, "DECLUTTER") with
        {
            FiresOnRelease = true,
        },
        EramAction(Key.Insert, KeyModifiers.None, ScopeKeyAction.InsertToggle, "INSERT") with
        {
            WinsUnownedMixed = true,
        },
    ];

    private static readonly ScopeHoldBinding[] HoldBindings =
    [
        new(Key.F1, KeyModifiers.None, ScopeProfileKind.Stars, ScopeHoldKind.BeaconReadout),
        new(Key.F10, KeyModifiers.None, ScopeProfileKind.Eram, ScopeHoldKind.TypeReadout),
    ];

    /// <summary>The Radar's key chords for Settings' clash check on this platform (<see cref="ChordsFor"/>).</summary>
    public static IReadOnlyList<(string Name, string Chord)> Chords { get; } = ChordsFor(OperatingSystem.IsMacOS());

    /// <summary>The action rows: CRC's STARS DCB keys, then ERAM's action keys, in table order.</summary>
    public static IReadOnlyList<ScopeKeyBinding> Actions => [.. Bindings.Where(row => row.Action is not null)];

    /// <summary>The hold rows: keys that show a readout while held and start no entry word.</summary>
    public static IReadOnlyList<ScopeHoldBinding> Holds => HoldBindings;

    /// <summary>
    /// The readout <paramref name="dialect"/>'s hold row gives <paramref name="key"/> with exactly <paramref name="modifiers"/>;
    /// null when no hold row binds it there.
    /// </summary>
    public static ScopeHoldKind? FindHold(Key key, KeyModifiers modifiers, ScopeProfileKind dialect) =>
        Array.Find(HoldBindings, row => (row.Key == key) && (row.Modifiers == modifiers) && (row.Dialect == dialect))?.Hold;

    /// <summary>The one dialect whose hold rows bind <paramref name="key"/> with <paramref name="modifiers"/>, or null.</summary>
    public static ScopeProfileKind? OnlyHoldDialectOf(Key key, KeyModifiers modifiers) =>
        OnlyDialectOf([.. HoldBindings.Where(row => (row.Key == key) && (row.Modifiers == modifiers)).Select(row => row.Dialect)]);

    /// <summary>
    /// The row <paramref name="dialect"/> gives <paramref name="key"/> with exactly <paramref name="modifiers"/>; null when no
    /// row binds it there.
    /// </summary>
    public static ScopeKeyBinding? Find(Key key, KeyModifiers modifiers, ScopeProfileKind dialect) =>
        Array.Find(Bindings, row => (row.Word is not null) && (row.Key == key) && (row.Modifiers == modifiers) && (row.Dialect == dialect));

    /// <summary>
    /// The action row <paramref name="dialect"/> gives <paramref name="key"/> with exactly <paramref name="modifiers"/>; null when
    /// no action row binds it there.
    /// </summary>
    public static ScopeKeyBinding? FindAction(Key key, KeyModifiers modifiers, ScopeProfileKind dialect) =>
        Array.Find(Bindings, row => (row.Action is not null) && (row.Key == key) && (row.Modifiers == modifiers) && (row.Dialect == dialect));

    /// <summary>
    /// The modifiers the table reads <paramref name="modifiers"/> as: on macOS (<paramref name="mac"/>) Cmd and Ctrl trade
    /// places, so Cmd reads as the rows' Control, as the Radar's other action chords use Cmd there, and a physical Ctrl reads
    /// as Meta, which no row binds, so it passes on; elsewhere as held.
    /// </summary>
    public static KeyModifiers NormalizeModifiers(KeyModifiers modifiers, bool mac)
    {
        if (!mac)
        {
            return modifiers;
        }

        KeyModifiers others = modifiers & ~(KeyModifiers.Meta | KeyModifiers.Control);
        return others
            | (modifiers.HasFlag(KeyModifiers.Meta) ? KeyModifiers.Control : KeyModifiers.None)
            | (modifiers.HasFlag(KeyModifiers.Control) ? KeyModifiers.Meta : KeyModifiers.None);
    }

    /// <summary>
    /// Every row's chord, word, action and hold rows alike, named "Radar {dialect} {label}" for Settings' clash check, with the
    /// chord written as Settings writes it (Ctrl+F2, Shift+F1, Insert). On macOS (<paramref name="mac"/>) the Control rows
    /// are left out: they are Cmd chords there, which Settings cannot capture.
    /// </summary>
    public static IReadOnlyList<(string Name, string Chord)> ChordsFor(bool mac) =>
        [
            .. Bindings
                .Select(row => (row.Key, row.Modifiers, row.Dialect, row.Label))
                .Concat(HoldBindings.Select(row => (row.Key, row.Modifiers, row.Dialect, Label: HoldLabel(row.Hold))))
                .Where(row => !mac || !row.Modifiers.HasFlag(KeyModifiers.Control))
                .Select(row => ($"Radar {DialectName(row.Dialect)} {row.Label}", ChordText(row.Key, row.Modifiers))),
        ];

    /// <summary>The dialects whose word or action rows bind <paramref name="key"/> with exactly <paramref name="modifiers"/>.</summary>
    public static IReadOnlyList<ScopeProfileKind> DialectsOf(Key key, KeyModifiers modifiers)
    {
        List<ScopeProfileKind> dialects = [];
        foreach (ScopeKeyBinding row in Bindings)
        {
            if ((row.Key == key) && (row.Modifiers == modifiers))
            {
                dialects.Add(row.Dialect);
            }
        }

        return dialects;
    }

    /// <summary>
    /// The one dialect that binds <paramref name="key"/> with <paramref name="modifiers"/>, or null when none does or both do
    /// (a key bound in both dialects is ambiguous and passes on).
    /// </summary>
    public static ScopeProfileKind? OnlyDialectOf(Key key, KeyModifiers modifiers) => OnlyDialectOf(DialectsOf(key, modifiers));

    /// <summary>
    /// The dialect <paramref name="key"/> with <paramref name="modifiers"/> acts in on Mixed when no owned track decides it: the
    /// dialect of the row marked to win there (<see cref="ScopeKeyBinding.WinsUnownedMixed"/>: ERAM's F9, F6 and F2, which stay
    /// QB, QU and QP unless a STARS-owned track is selected); none for a key whose only row needs an owned track there
    /// (<see cref="ScopeKeyBinding.OwnedTrackOnlyOnMixed"/>: STARS's F13 and Shift+F3, CO); else the one dialect that binds the
    /// key (<see cref="OnlyDialectOf(Key, KeyModifiers)"/>).
    /// </summary>
    public static ScopeProfileKind? UnownedMixedDialectOf(Key key, KeyModifiers modifiers)
    {
        ScopeKeyBinding[] rows = [.. Bindings.Where(row => (row.Key == key) && (row.Modifiers == modifiers))];
        if (Array.Find(rows, row => row.WinsUnownedMixed) is { } winner)
        {
            return winner.Dialect;
        }

        return (rows is [{ OwnedTrackOnlyOnMixed: true }]) ? null : OnlyDialectOf([.. rows.Select(row => row.Dialect)]);
    }

    /// <summary><paramref name="dialects"/>' single dialect, or null when the key is bound in none or in more than one.</summary>
    internal static ScopeProfileKind? OnlyDialectOf(IReadOnlyList<ScopeProfileKind> dialects) => (dialects.Count == 1) ? dialects[0] : null;

    private static ScopeKeyBinding StarsAction(Key key, KeyModifiers modifiers, ScopeKeyAction action, string label) =>
        new(key, modifiers, ScopeProfileKind.Stars, null) { Action = action, Label = label };

    private static ScopeKeyBinding EramAction(Key key, KeyModifiers modifiers, ScopeKeyAction action, string label) =>
        new(key, modifiers, ScopeProfileKind.Eram, null) { Action = action, Label = label };

    private static string HoldLabel(ScopeHoldKind hold) =>
        hold switch
        {
            ScopeHoldKind.BeaconReadout => "beacon readout",
            _ => "type readout",
        };

    private static string DialectName(ScopeProfileKind dialect) => (dialect == ScopeProfileKind.Eram) ? "ERAM" : "STARS";

    // A chord as Settings writes it (KeybindHelper.ParseKeybind reads it back): Ctrl, Alt, Shift, then the key.
    private static string ChordText(Key key, KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl+" : "")
        + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt+" : "")
        + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : "")
        + key;
}

using Avalonia.Input;
using Yaat.Client.Views.Scope.Profiles;

namespace Yaat.Client.Views.Scope.Entries;

/// <summary>One Radar key: the key and modifiers that start it, the profile dialect it acts in, and the entry word it types.</summary>
/// <param name="Key">The key pressed.</param>
/// <param name="Modifiers">The modifiers held, matched exactly.</param>
/// <param name="Dialect">The profile dialect the row binds the key for.</param>
/// <param name="Word">The entry word the key starts in the entry.</param>
internal sealed record ScopeKeyBinding(Key Key, KeyModifiers Modifiers, ScopeProfileKind Dialect, string Word);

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
/// The Radar's key table: which key, with which modifiers, starts which entry word in which dialect. A row matches only the
/// exact modifiers it names, so Shift+F3 never matches F3. The table holds the STARS and ERAM rows, and apart from them the
/// hold rows, which start no entry word: <see cref="Find"/>, <see cref="DialectsOf"/> and <see cref="OnlyDialectOf(Key, KeyModifiers)"/>
/// read only the word rows.
/// </summary>
internal static class ScopeKeyTable
{
    private static readonly ScopeKeyBinding[] Bindings =
    [
        new(Key.F3, KeyModifiers.None, ScopeProfileKind.Stars, "INIT "),
        new(Key.F4, KeyModifiers.None, ScopeProfileKind.Stars, "TERM "),
        new(Key.F5, KeyModifiers.None, ScopeProfileKind.Stars, "HND "),
        new(Key.F7, KeyModifiers.None, ScopeProfileKind.Stars, "MF "),
        new(Key.F11, KeyModifiers.None, ScopeProfileKind.Stars, "CA "),
        new(Key.End, KeyModifiers.None, ScopeProfileKind.Stars, "MIN "),
        new(Key.F1, KeyModifiers.None, ScopeProfileKind.Eram, "QF "),
        new(Key.F2, KeyModifiers.None, ScopeProfileKind.Eram, "QP "),
        new(Key.F3, KeyModifiers.None, ScopeProfileKind.Eram, "QT "),
        new(Key.F4, KeyModifiers.None, ScopeProfileKind.Eram, "QX "),
        new(Key.F5, KeyModifiers.None, ScopeProfileKind.Eram, "QZ "),
        new(Key.F6, KeyModifiers.None, ScopeProfileKind.Eram, "QU "),
        new(Key.F7, KeyModifiers.None, ScopeProfileKind.Eram, "QL "),
        new(Key.F8, KeyModifiers.None, ScopeProfileKind.Eram, "QQ "),
        new(Key.F9, KeyModifiers.None, ScopeProfileKind.Eram, "QB "),
        new(Key.F1, KeyModifiers.Shift, ScopeProfileKind.Eram, "DM "),
        new(Key.F8, KeyModifiers.Shift, ScopeProfileKind.Eram, "QR "),
    ];

    private static readonly ScopeHoldBinding[] HoldBindings =
    [
        new(Key.F1, KeyModifiers.None, ScopeProfileKind.Stars, ScopeHoldKind.BeaconReadout),
        new(Key.F10, KeyModifiers.None, ScopeProfileKind.Eram, ScopeHoldKind.TypeReadout),
    ];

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
        Array.Find(Bindings, row => (row.Key == key) && (row.Modifiers == modifiers) && (row.Dialect == dialect));

    /// <summary>The dialects whose rows bind <paramref name="key"/> with exactly <paramref name="modifiers"/>.</summary>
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

    /// <summary><paramref name="dialects"/>' single dialect, or null when the key is bound in none or in more than one.</summary>
    internal static ScopeProfileKind? OnlyDialectOf(IReadOnlyList<ScopeProfileKind> dialects) => (dialects.Count == 1) ? dialects[0] : null;
}

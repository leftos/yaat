using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Views.Scope;

/// <summary>The ERAM datablock kinds CRC's FONT menu sizes each on its own.</summary>
public enum EramFontKind
{
    /// <summary>FDB: the full datablocks, a hovered or dwell-locked limited block among them.</summary>
    Fdb,

    /// <summary>LDB: the limited, partial and ground blocks.</summary>
    Ldb,

    /// <summary>RDB: the range data block, YAAT's CRR distance readout.</summary>
    Rdb,
}

/// <summary>One ERAM kind's resolved text: its Terminus strike when the ERAM text is realistic, else its compact points.</summary>
/// <param name="StrikePx">The Terminus strike in px, or null when the text is compact.</param>
/// <param name="Points">The compact font's points; read only when <paramref name="StrikePx"/> is null.</param>
public readonly record struct EramKindFont(int? StrikePx, float Points);

/// <summary>Each ERAM kind's resolved text for one frame, read on the render thread.</summary>
/// <param name="Fdb">The full blocks' text.</param>
/// <param name="Ldb">The limited blocks' text.</param>
/// <param name="Rdb">The range data blocks' text.</param>
public sealed record EramKindFonts(EramKindFont Fdb, EramKindFont Ldb, EramKindFont Rdb)
{
    /// <summary>
    /// An FDB's line 4 text, at <see cref="EramFontSizes.Line4Size"/>; null draws line 4 in <see cref="Fdb"/>'s text.
    /// </summary>
    public EramKindFont? Line4 { get; init; }

    /// <summary>The text of <paramref name="kind"/>.</summary>
    public EramKindFont this[EramFontKind kind] =>
        kind switch
        {
            EramFontKind.Fdb => Fdb,
            EramFontKind.Ldb => Ldb,
            _ => Rdb,
        };
}

/// <summary>
/// CRC's ERAM FONT sizes (CRC <c>EramDisplaySettings</c> and <c>FontSizeExtensions</c>): FDB 1 to 5, LDB 1 to 5 and RDB 1 to 3,
/// each 1 by default. Each size steps from the Scope's ERAM text base: realistic text one ladder index a step from the ERAM text
/// size preference (<see cref="RealisticSize"/>), compact text 2 pt a step from CHAR (<see cref="CompactPoints"/>), so the
/// defaults draw the text the base alone draws. CRC's FONT LINE 4 (<see cref="Line4"/>) sizes an FDB's line 4 relative to the
/// FDB size. One set per Scope, kept in pref sets.
/// </summary>
/// <param name="Fdb">The FDB size, 1 to 5.</param>
/// <param name="Ldb">The LDB size, 1 to 5.</param>
/// <param name="Rdb">The RDB size, 1 to 3.</param>
public sealed record EramFontSizes(int Fdb, int Ldb, int Rdb)
{
    /// <summary>Every kind's smallest size.</summary>
    public const int Min = 1;

    /// <summary>Every kind's size by default.</summary>
    public const int DefaultSize = 1;

    /// <summary>The smallest FONT LINE 4 (<see cref="Line4"/>).</summary>
    public const int Line4Min = -2;

    /// <summary>The largest FONT LINE 4 (<see cref="Line4"/>), and its default.</summary>
    public const int Line4Max = 0;

    /// <summary>The points one size adds to compact text.</summary>
    public const float CompactStepPoints = 2f;

    /// <summary>CRC's defaults: 1 for each kind.</summary>
    public static EramFontSizes Default { get; } = new(DefaultSize, DefaultSize, DefaultSize);

    /// <summary>The largest size of <paramref name="kind"/>: 3 for RDB, 5 for FDB and LDB.</summary>
    public static int MaxOf(EramFontKind kind) => (kind == EramFontKind.Rdb) ? 3 : 5;

    /// <summary>
    /// CRC's FONT LINE 4: an FDB's line 4 size relative to <see cref="Fdb"/>, -2 to 0, 0 by default (CRC <c>Style</c>: line 4
    /// draws at FDB + LINE 4). A set saved without it reads 0.
    /// </summary>
    public int Line4 { get; init; }

    /// <summary>The size an FDB's line 4 draws at: <see cref="Fdb"/> + <see cref="Line4"/>, held at 0 as CRC holds it.</summary>
    [JsonIgnore]
    public int Line4Size => Math.Max(0, Fdb + Line4);

    /// <summary>FONT LINE 4's value as CRC's button shows it: <c>=</c> at 0, else the signed step (<c>-1</c>, <c>-2</c>).</summary>
    public static string Line4Label(int line4) => (line4 == 0) ? "=" : line4.ToString(CultureInfo.InvariantCulture);

    /// <summary>The size of <paramref name="kind"/>.</summary>
    public int this[EramFontKind kind] =>
        kind switch
        {
            EramFontKind.Fdb => Fdb,
            EramFontKind.Ldb => Ldb,
            _ => Rdb,
        };

    /// <summary>These sizes with <paramref name="kind"/>'s set to <paramref name="size"/>.</summary>
    public EramFontSizes With(EramFontKind kind, int size) =>
        kind switch
        {
            EramFontKind.Fdb => this with { Fdb = size },
            EramFontKind.Ldb => this with { Ldb = size },
            _ => this with { Rdb = size },
        };

    /// <summary>
    /// The kind a block at <paramref name="level"/> sizes as: FDB for a Full or Dwell block (a hovered or dwell-locked limited
    /// block shows full content), LDB for every other.
    /// </summary>
    public static EramFontKind KindOf(ScopeBlockLevel level) =>
        (level is ScopeBlockLevel.Full or ScopeBlockLevel.Dwell) ? EramFontKind.Fdb : EramFontKind.Ldb;

    /// <summary>
    /// The ERAM text-size ladder index (<see cref="ScopeTextFonts.EramStrikePx"/>) realistic text at <paramref name="size"/>
    /// draws at: <paramref name="baseSize"/> (the ERAM text size preference) plus <paramref name="size"/> - 1, held to the ladder.
    /// </summary>
    public static int RealisticSize(int baseSize, int size) => Math.Clamp(baseSize + (size - 1), 0, ScopeTextFonts.EramStrikePx.Count - 1);

    /// <summary>
    /// The points compact text at <paramref name="size"/> draws at: <paramref name="charSize"/> (CHAR) plus
    /// <see cref="CompactStepPoints"/> a size past the first, held to CHAR's range.
    /// </summary>
    public static float CompactPoints(float charSize, int size) =>
        Math.Clamp(charSize + (CompactStepPoints * (size - 1)), ScopeDbSettings.MinCharSize, ScopeDbSettings.MaxCharSize);

    /// <summary>Whether every size is within its kind's range.</summary>
    public bool IsInRange() =>
        InRange(Fdb, EramFontKind.Fdb) && InRange(Ldb, EramFontKind.Ldb) && InRange(Rdb, EramFontKind.Rdb) && (Line4 is >= Line4Min and <= Line4Max);

    /// <summary>The sizes as a pref set saves them: null at the defaults, so the file leaves them out.</summary>
    public EramFontSizes? ToSaved() => Equals(Default) ? null : this;

    /// <summary>
    /// The sizes a pref set saved: <see cref="Default"/> for none, as in a set saved before them; the saved sizes when each is
    /// in its range; else <paramref name="current"/>, with a warning naming the set.
    /// </summary>
    /// <param name="saved">The saved sizes, or null.</param>
    /// <param name="current">The Scope's sizes, kept when a saved size is out of range.</param>
    /// <param name="setName">The pref set's name for the warning, or null for the saved state.</param>
    /// <param name="log">Where the warning goes.</param>
    public static EramFontSizes FromSaved(EramFontSizes? saved, EramFontSizes current, string? setName, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (saved is null)
        {
            return Default;
        }

        if (saved.IsInRange())
        {
            return saved;
        }

        log.PrefSetERAMFontSizesFDB(setName ?? "(saved state)", saved.Fdb, saved.Ldb, saved.Rdb, saved.Line4, current);
        return current;
    }

    private static bool InRange(int size, EramFontKind kind) => size >= Min && size <= MaxOf(kind);
}

internal static partial class EramFontSizesLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Pref set {Set}: ERAM font sizes FDB {Fdb}, LDB {Ldb}, RDB {Rdb}, LINE4 {Line4} are out of range "
            + "(FDB, LDB 1-5; RDB 1-3; LINE4 -2-0); keeping {Current}"
    )]
    internal static partial void PrefSetERAMFontSizesFDB(
        this ILogger logger,
        string set,
        int fdb,
        int ldb,
        int rdb,
        int line4,
        EramFontSizes current
    );
}

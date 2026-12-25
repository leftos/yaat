using System.Collections.Immutable;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using Yaat.Client.Logging;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// The CRC ERAM display brightness groups the BRIGHT menu steps on its own cells: CRC's <c>Bcg</c> members other than TEXT,
/// FDB, the GeoMap BCGs and NONADSB, then its <c>BcgModifier</c> members SLDB and PORTAL (CRC
/// <c>Vatsim.Nas.Crc.Ui.Displays.Eram.Styles/Bcg.cs</c> and <c>BcgModifier.cs</c>).
/// </summary>
public enum EramBcg
{
    /// <summary>BCKGRD: the display background.</summary>
    Background,

    /// <summary>CURSOR: the cursor.</summary>
    Cursor,

    /// <summary>PR TGT: the target of a track paired with a flight plan.</summary>
    PairedTarget,

    /// <summary>UNP TGT: the target of a track with no flight plan.</summary>
    UnpairedTarget,

    /// <summary>PR HST: the history of a paired track.</summary>
    PairedHistory,

    /// <summary>UNP HST: the history of an unpaired track.</summary>
    UnpairedHistory,

    /// <summary>LDB: the limited datablocks.</summary>
    Ldb,

    /// <summary>WX: the weather.</summary>
    Weather,

    /// <summary>NEXRAD: the NEXRAD precipitation.</summary>
    Nexrad,

    /// <summary>BCKLGHT: CRC's system brightness.</summary>
    SystemBrightness,

    /// <summary>BUTTON: the toolbar buttons' fill.</summary>
    Button,

    /// <summary>BORDER: the toolbar buttons' border.</summary>
    Border,

    /// <summary>TOOLBAR: the toolbar's background.</summary>
    Toolbar,

    /// <summary>TB BRDR: the toolbar's border.</summary>
    ToolbarBorder,

    /// <summary>AB BRDR: the active border.</summary>
    ActiveBorderBorder,

    /// <summary>SATCOMM: the SATCOMM indicator.</summary>
    SatComm,

    /// <summary>ON-FREQ: the on-frequency (VCI) indicator.</summary>
    OnFreq,

    /// <summary>FENCE: the portal fence.</summary>
    Fence,

    /// <summary>DBFEL: the datablock FEL indicator.</summary>
    DbFel,

    /// <summary>OUTAGE: the outage indicators.</summary>
    Outage,

    /// <summary>SLDB: the modifier for a selected LDB (CRC <c>BcgModifier.Sldb</c>).</summary>
    Sldb,

    /// <summary>PORTAL: the modifier for a portal FDB (CRC <c>BcgModifier.Portal</c>).</summary>
    Portal,
}

/// <summary>One ERAM BCG's default, range and BRIGHT-menu step.</summary>
/// <param name="Bcg">The BCG.</param>
/// <param name="Default">CRC's default value.</param>
/// <param name="Min">The lowest value.</param>
/// <param name="Max">The highest value.</param>
/// <param name="Step">How far one middle or left click moves the value.</param>
public sealed record EramBcgRange(EramBcg Bcg, int Default, int Min, int Max, int Step)
{
    /// <summary>Whether <paramref name="value"/> lies in the range.</summary>
    public bool Contains(int value) => (value >= Min) && (value <= Max);
}

/// <summary>
/// The ERAM Scope's display brightness, one value per <see cref="EramBcg"/>, apart from the STARS BRITE groups of
/// <see cref="ScopeBrightness"/>. Defaults are CRC's <c>BcgExtensions.DEFAULTS</c> and <c>MODIFIER_DEFAULTS</c>; ranges and
/// steps are CRC's <c>IncDecButton.GetMin</c>, <c>GetMax</c> and <c>GetStepSize</c> (a BCG steps by 2 from 0, NEXRAD from 30,
/// to 100, BCKGRD to 60; SLDB steps by 1 from 0 to 20, PORTAL by 1 from -10 to 10). Display state: kept in pref sets and the
/// saved state, never sent to the server.
/// </summary>
public sealed record EramBrightness
{
    private static readonly ILogger Log = AppLog.CreateLogger<EramBrightness>();

    private readonly ImmutableArray<int> _values;

    private EramBrightness(ImmutableArray<int> values) => _values = values;

    /// <summary>Every BCG's range, in <see cref="EramBcg"/> order.</summary>
    public static IReadOnlyList<EramBcgRange> Ranges { get; } =
    [
        Bcg(EramBcg.Background, 26, 0, 60),
        Bcg(EramBcg.Cursor, 100, 0, 100),
        Bcg(EramBcg.PairedTarget, 92, 0, 100),
        Bcg(EramBcg.UnpairedTarget, 92, 0, 100),
        Bcg(EramBcg.PairedHistory, 16, 0, 100),
        Bcg(EramBcg.UnpairedHistory, 16, 0, 100),
        Bcg(EramBcg.Ldb, 60, 0, 100),
        Bcg(EramBcg.Weather, 50, 0, 100),
        Bcg(EramBcg.Nexrad, 50, 30, 100),
        Bcg(EramBcg.SystemBrightness, 90, 0, 100),
        Bcg(EramBcg.Button, 80, 0, 100),
        Bcg(EramBcg.Border, 56, 0, 100),
        Bcg(EramBcg.Toolbar, 40, 0, 100),
        Bcg(EramBcg.ToolbarBorder, 50, 0, 100),
        Bcg(EramBcg.ActiveBorderBorder, 56, 0, 100),
        Bcg(EramBcg.SatComm, 90, 0, 100),
        Bcg(EramBcg.OnFreq, 90, 0, 100),
        Bcg(EramBcg.Fence, 90, 0, 100),
        Bcg(EramBcg.DbFel, 80, 0, 100),
        Bcg(EramBcg.Outage, 80, 0, 100),
        new(EramBcg.Sldb, 5, 0, 20, 1),
        new(EramBcg.Portal, 0, -10, 10, 1),
    ];

    /// <summary>CRC's defaults.</summary>
    public static EramBrightness Default { get; } = new([.. Ranges.Select(r => r.Default)]);

    /// <summary>The value of <paramref name="bcg"/>.</summary>
    public int this[EramBcg bcg] => _values[(int)bcg];

    /// <summary>The range of <paramref name="bcg"/>.</summary>
    public static EramBcgRange RangeOf(EramBcg bcg) => Ranges[(int)bcg];

    /// <summary>A copy with <paramref name="bcg"/> set to <paramref name="value"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value lies outside the BCG's range.</exception>
    public EramBrightness With(EramBcg bcg, int value)
    {
        EramBcgRange range = RangeOf(bcg);
        if (!range.Contains(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Outside {bcg}'s {range.Min} to {range.Max}");
        }

        return new EramBrightness(_values.SetItem((int)bcg, value));
    }

    /// <summary>
    /// The values as a pref set saves them, keyed by the camelCase BCG name, or null while every value is CRC's default.
    /// </summary>
    public IReadOnlyDictionary<string, int>? ToSaved() =>
        Equals(Default) ? null : Ranges.ToDictionary(r => SavedName(r.Bcg), r => this[r.Bcg], StringComparer.Ordinal);

    /// <summary>
    /// The values a pref set saved: each named BCG clamped to its range, any BCG not named at CRC's default, and names that are
    /// no BCG ignored, with one warning naming every value clamped or ignored; names that differ only in case take the last
    /// value. Null, as in a set saved before the ERAM values, gives <see cref="Default"/>.
    /// </summary>
    /// <param name="saved">The saved values by BCG name, or null.</param>
    /// <param name="setName">The pref set's name for the warning, or null for the saved state.</param>
    public static EramBrightness FromSaved(IReadOnlyDictionary<string, int>? saved, string? setName)
    {
        if (saved is null)
        {
            return Default;
        }

        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> entry in saved)
        {
            byName[entry.Key] = entry.Value;
        }

        WarnOff(setName, byName);
        return new EramBrightness([.. Ranges.Select(r => byName.TryGetValue(SavedName(r.Bcg), out int v) ? Math.Clamp(v, r.Min, r.Max) : r.Default)]);
    }

    /// <summary>
    /// <paramref name="color"/>, the colour YAAT draws at <paramref name="bcg"/>'s CRC default, scaled by
    /// <paramref name="value"/> over that default (each channel truncated and capped at 255, alpha kept); the identity at the
    /// default, so the default draws today's pixels.
    /// </summary>
    internal static SKColor Scale(SKColor color, EramBcg bcg, int value)
    {
        int def = RangeOf(bcg).Default;
        return new SKColor(Channel(color.Red, value, def), Channel(color.Green, value, def), Channel(color.Blue, value, def), color.Alpha);
    }

    /// <inheritdoc/>
    public bool Equals(EramBrightness? other) => (other is not null) && _values.SequenceEqual(other._values);

    /// <inheritdoc/>
    public override int GetHashCode() => _values.Aggregate(17, (hash, v) => (hash * 31) + v);

    // Logs one warning naming the saved values FromSaved cannot take as they are: a name that is no BCG, or a value outside
    // its BCG's range.
    private static void WarnOff(string? setName, Dictionary<string, int> byName)
    {
        List<string> off =
        [
            .. byName
                .Where(entry => !((FindRange(entry.Key) is { } range) && range.Contains(entry.Value)))
                .Select(entry => string.Create(CultureInfo.InvariantCulture, $"{entry.Key} = {entry.Value}")),
        ];
        if (off.Count > 0)
        {
            Log.PrefSetHoldsERAMDisplayBrightness(setName, string.Join(", ", off));
        }
    }

    // The range of the BCG saved as name (case-insensitive), or null for a name that is no BCG.
    private static EramBcgRange? FindRange(string name) =>
        Ranges.FirstOrDefault(r => string.Equals(SavedName(r.Bcg), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The pref-set name of <paramref name="bcg"/>: its enum name in camelCase.</summary>
    private static string SavedName(EramBcg bcg)
    {
        string name = bcg.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static byte Channel(byte channel, int value, int def) => (byte)Math.Clamp(channel * Math.Max(value, 0) / Math.Max(def, 1), 0, 255);

    private static EramBcgRange Bcg(EramBcg bcg, int defaultValue, int min, int max) => new(bcg, defaultValue, min, max, 2);
}

internal static partial class EramBrightnessLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Pref set '{Name}' holds ERAM display brightness that names no BCG or lies outside its range ({Values}); "
            + "clamping to the range and ignoring unknown names"
    )]
    internal static partial void PrefSetHoldsERAMDisplayBrightness(this ILogger logger, string? name, string values);
}

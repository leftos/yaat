namespace Yaat.Sim.Commands;

/// <summary>
/// A kind of position a CT or MON can name without naming the position: the word typed (<c>TWR</c>), which is also the callsign
/// suffix of its positions, and the word a radio name ends in ("Oakland Tower").
/// </summary>
internal sealed record FacilityWord(string Suffix, string Noun, string Plural)
{
    public static readonly FacilityWord Tower = new("TWR", "tower", "towers");

    public static readonly FacilityWord Ground = new("GND", "ground", "grounds");

    public static readonly FacilityWord Departure = new("DEP", "departure", "departures");

    public static readonly FacilityWord Approach = new("APP", "approach", "approaches");

    public static readonly FacilityWord Center = new("CTR", "center", "centers");

    private static readonly FacilityWord[] All = [Tower, Ground, Departure, Approach, Center];

    /// <summary>True for the words one TRACON position often works together, which a handoff to either answers.</summary>
    public bool IsTerminalRadar => (this == Departure) || (this == Approach);

    /// <summary>The word <paramref name="target"/> is, or null.</summary>
    /// <param name="target">The command's argument.</param>
    /// <returns>The word, or null.</returns>
    public static FacilityWord? FromWord(string target) => Array.Find(All, w => w.Suffix.Equals(target.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The kind a radio name of two or more words ends in, or null when <paramref name="target"/> is none.</summary>
    /// <param name="target">The command's argument.</param>
    /// <returns>The kind, or null.</returns>
    public static FacilityWord? FromRadioName(string target)
    {
        string[] words = Words(target);
        return (words.Length < 2) ? null : Array.Find(All, w => w.Noun.Equals(words[^1], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The words of a radio name, without the config's stray spaces and with a hyphen ("Reid-Hillview Tower") as speech has it.</summary>
    /// <param name="name">The radio name.</param>
    /// <returns>The words.</returns>
    public static string[] Words(string name) => name.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// Whether a position callsign is of this kind, by its raw suffix: <see cref="AtcPositionTypeClassifier"/> puts clearance
    /// delivery with ground and departure with approach, which a controller naming one of them does not.
    /// </summary>
    /// <param name="callsign">The position callsign.</param>
    /// <returns>True when it is.</returns>
    public bool Names(string callsign) => callsign.EndsWith($"_{Suffix}", StringComparison.OrdinalIgnoreCase);
}

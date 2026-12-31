namespace Yaat.Sim.Authoring;

/// <summary>
/// The merge editor's sections and the top-level scenario key each one lists, in the order the editor shows them: one table
/// read by the editor's view models and by the engine's field labels.
/// </summary>
public static class ScenarioSections
{
    /// <summary>The General tab's settings section: every top-level key no list on the tab covers.</summary>
    public const string General = "General";

    /// <summary>The Aircraft tab's section.</summary>
    public const string Aircraft = "Aircraft";

    /// <summary>The General tab's list of arrival generators.</summary>
    public const string ArrivalGenerators = "Generators";

    /// <summary>The General tab's list of VFR arrival generators.</summary>
    public const string VfrArrivalGenerators = "VFR arrival generators";

    /// <summary>The General tab's list of overflight generators.</summary>
    public const string OverflightGenerators = "Overflight generators";

    // One table in view order: a section, the scenario member it lists (null for General), and the noun for one of its items.
    private static readonly (string Section, string? Key, string? Noun)[] Table =
    [
        (General, null, null),
        ("ATC positions", "atc", "ATC position"),
        ("Initialization triggers", "initializationTriggers", "Initialization trigger"),
        (ArrivalGenerators, "aircraftGenerators", "Arrival generator"),
        (VfrArrivalGenerators, "vfrArrivalGenerators", "VFR arrival generator"),
        (OverflightGenerators, "overflightGenerators", "Overflight generator"),
        ("Strip bays", "flightStripConfigurations", "Strip bay"),
        (Aircraft, "aircraft", "Aircraft"),
    ];

    /// <summary>
    /// Gets the General tab's lists in view order, each root key with its section; the Aircraft list belongs to the Aircraft
    /// tab and is not here.
    /// </summary>
    public static IReadOnlyList<(string Key, string Section)> GeneralLists { get; } =
    [.. Table.Where(entry => (entry.Key is not null) && (entry.Section != Aircraft)).Select(entry => (entry.Key!, entry.Section))];

    // The table as the engine's field labels read it, one entry per section.
    internal static IReadOnlyList<(string Section, string? Key, string? Noun)> Entries => Table;

    /// <summary>Gets whether a top-level scenario key is a list the editor shows on a tab of its own, the Aircraft list included.</summary>
    /// <param name="rootKey">The top-level scenario key.</param>
    /// <returns>True for a list's root key.</returns>
    public static bool IsListKey(string rootKey) => Table.Any(entry => entry.Key == rootKey);

    /// <summary>Gets the section a top-level scenario key's value sits on.</summary>
    /// <param name="rootKey">The top-level scenario key.</param>
    /// <returns>The key's section, or <see cref="General"/> for a key no list covers.</returns>
    public static string SectionOf(string rootKey)
    {
        foreach ((string section, string? key, _) in Table)
        {
            if (key == rootKey)
            {
                return section;
            }
        }

        return General;
    }

    /// <summary>Gets a section's place in the editor's order.</summary>
    /// <param name="section">The section name.</param>
    /// <returns>The section's rank, <see cref="General"/> being 0.</returns>
    /// <exception cref="KeyNotFoundException">The section is not one the editor shows.</exception>
    public static int Rank(string section)
    {
        for (int rank = 0; rank < Table.Length; rank++)
        {
            if (Table[rank].Section == section)
            {
                return rank;
            }
        }

        throw new KeyNotFoundException($"The merge editor has no section named '{section}'.");
    }

    /// <summary>Gets the label the editor gives a General-tab settings field.</summary>
    /// <param name="rootKey">The top-level scenario key.</param>
    /// <returns>The field's label.</returns>
    public static string FieldLabel(string rootKey) => ScenarioFieldLabels.Label(General, rootKey);

    /// <summary>Gets the label the editor gives a field of a section, such as a generator's.</summary>
    /// <param name="section">The section the field sits on.</param>
    /// <param name="member">The field's JSON member name; a nested field's names are joined by a slash.</param>
    /// <returns>The field's label.</returns>
    /// <exception cref="KeyNotFoundException">The section is unknown, or the editor has no label for that field of it.</exception>
    public static string FieldLabel(string section, string member) => ScenarioFieldLabels.KnownLabel(section, member);
}

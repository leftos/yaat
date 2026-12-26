using System.Text.Json;
using Yaat.Sim.Commands;

namespace Yaat.Client.Services;

/// <summary>
/// The result of reading a shareable command-verb file.
/// </summary>
/// <param name="Verbs">Alias lists keyed by the command they belong to; only commands the file listed appear here.</param>
/// <param name="UnknownCommands">Command names in the file that this build does not know, reported rather than thrown.</param>
public sealed record CommandSchemeImport(Dictionary<CanonicalCommandType, List<string>> Verbs, IReadOnlyList<string> UnknownCommands);

/// <summary>
/// Reads and writes the shareable command-verb file (<c>*.yaat-verbs.json</c>) that the Settings → Commands
/// tab imports and exports.
///
/// The file carries the full scheme — every command with its alias list, keyed by the canonical command name —
/// so it stays readable and portable on its own. That is deliberately unlike the preferences store, which keeps
/// only the rows that differ from the built-in defaults.
/// </summary>
public static class CommandSchemeFile
{
    /// <summary>The file extension (including the dot) used for exported command-verb files.</summary>
    public const string Extension = ".yaat-verbs.json";

    /// <summary>
    /// Serializes a complete command scheme to the shareable file format.
    /// </summary>
    /// <param name="scheme">The scheme to write; every entry in <see cref="CommandScheme.Patterns"/> is included.</param>
    /// <returns>Indented JSON of the form <c>{ "verbs": { "FlyHeading": ["FH", "H"] } }</c>, ordered by command name.</returns>
    public static string Serialize(CommandScheme scheme)
    {
        var verbs = new Dictionary<string, List<string>?>(StringComparer.Ordinal);
        foreach ((CanonicalCommandType type, CommandPattern? pattern) in scheme.Patterns.OrderBy(kvp => kvp.Key.ToString(), StringComparer.Ordinal))
        {
            verbs[type.ToString()] = [.. pattern.Aliases];
        }

        return JsonSerializer.Serialize(new VerbFile { Verbs = verbs }, UserPreferences.JsonOptions);
    }

    /// <summary>
    /// Parses a shareable command-verb file.
    ///
    /// Command names this build does not know are collected into <see cref="CommandSchemeImport.UnknownCommands"/>
    /// rather than thrown, so a file written by a newer build still imports the commands it shares. Aliases are
    /// trimmed, blank ones are dropped, and a command whose alias list ends up empty is skipped entirely — a scheme
    /// with no verb for a command would make that command unreachable.
    /// </summary>
    /// <param name="json">The file contents.</param>
    /// <returns>The commands the file listed plus the names it could not resolve.</returns>
    /// <exception cref="JsonException">The text is not valid JSON, or it has no <c>verbs</c> object.</exception>
    public static CommandSchemeImport Deserialize(string json)
    {
        VerbFile? file = JsonSerializer.Deserialize<VerbFile>(json, UserPreferences.JsonOptions);
        if (file?.Verbs is null)
        {
            throw new JsonException("Command verb file has no 'verbs' object.");
        }

        var verbs = new Dictionary<CanonicalCommandType, List<string>>();
        var unknown = new List<string>();

        foreach ((string? name, List<string>? aliases) in file.Verbs)
        {
            if (!Enum.TryParse<CanonicalCommandType>(name, ignoreCase: true, out CanonicalCommandType type) || !Enum.IsDefined(type))
            {
                unknown.Add(name);
                continue;
            }

            if (aliases is null)
            {
                continue;
            }

            var cleaned = aliases.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).ToList();
            if (cleaned.Count == 0)
            {
                continue;
            }

            verbs[type] = cleaned;
        }

        MigrateRetiredAliases(verbs);
        return new CommandSchemeImport(verbs, unknown);
    }

    /// <summary>
    /// Brings alias lists written before consolidation moved to CONS / CONS+ up to the current verbs, in place: a Consolidate
    /// or Consolidate (Full) list has CON / CON+ renamed to CONS / CONS+; a Contact list equal to the retired default
    /// (CT, CONT) takes the current default; and, when a retired consolidation verb was renamed, any other Contact list gains
    /// CON and CONTACT, each only when no other list claims it. A scheme with nothing retired in it is left as it was. Every alias the user chose is kept, in its order. The preferences load and the verb-file import both call
    /// it, so either path resolves CON to Contact.
    /// </summary>
    /// <param name="lists">Alias lists keyed by command: the whole scheme, or only the commands an import listed.</param>
    internal static void MigrateRetiredAliases(Dictionary<CanonicalCommandType, List<string>> lists)
    {
        bool renamed = RenameRetiredAlias(lists, CanonicalCommandType.Consolidate, "CON", "CONS");
        renamed |= RenameRetiredAlias(lists, CanonicalCommandType.ConsolidateFull, "CON+", "CONS+");
        if (lists.TryGetValue(CanonicalCommandType.Contact, out List<string>? contact))
        {
            lists[CanonicalCommandType.Contact] = MigrateContactAliases(contact, lists, renamed);
        }
    }

    private static readonly string[] RetiredContactDefault = ["CT", "CONT"];

    private static readonly string[] AddedContactAliases = ["CON", "CONTACT"];

    /// <summary>Renames <paramref name="retired"/> in the command's list; returns whether the list held it.</summary>
    private static bool RenameRetiredAlias(
        Dictionary<CanonicalCommandType, List<string>> lists,
        CanonicalCommandType type,
        string retired,
        string current
    )
    {
        if ((!lists.TryGetValue(type, out List<string>? aliases)) || (!aliases.Contains(retired, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        IEnumerable<string> renamed = aliases.Select(a => string.Equals(a, retired, StringComparison.OrdinalIgnoreCase) ? current : a);
        lists[type] = [.. renamed.Distinct(StringComparer.OrdinalIgnoreCase)];
        return true;
    }

    /// <summary>
    /// The Contact list after the migration: the current default for the retired default, else the list with CON and
    /// CONTACT appended where unclaimed when <paramref name="consolidateRenamed"/>, else the list as saved.
    /// </summary>
    private static List<string> MigrateContactAliases(
        List<string> contact,
        Dictionary<CanonicalCommandType, List<string>> lists,
        bool consolidateRenamed
    )
    {
        bool isRetiredDefault =
            (contact.Count == RetiredContactDefault.Length) && RetiredContactDefault.All(a => contact.Contains(a, StringComparer.OrdinalIgnoreCase));
        if (isRetiredDefault)
        {
            return [.. CommandScheme.Default().Patterns[CanonicalCommandType.Contact].Aliases];
        }

        if (!consolidateRenamed)
        {
            return contact;
        }

        List<string> migrated = [.. contact];
        foreach (string alias in AddedContactAliases)
        {
            if (!migrated.Contains(alias, StringComparer.OrdinalIgnoreCase) && !IsClaimedByAnotherCommand(lists, alias))
            {
                migrated.Add(alias);
            }
        }

        return migrated;
    }

    private static bool IsClaimedByAnotherCommand(Dictionary<CanonicalCommandType, List<string>> lists, string alias) =>
        lists.Any(kvp => (kvp.Key != CanonicalCommandType.Contact) && kvp.Value.Contains(alias, StringComparer.OrdinalIgnoreCase));

    private sealed class VerbFile
    {
        public Dictionary<string, List<string>?>? Verbs { get; set; }
    }
}

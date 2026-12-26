using Microsoft.Extensions.Logging;
using Yaat.Client.Logging;

namespace Yaat.Client.Services;

/// <summary>Outcome of a <see cref="CrcAliasStore.Load" />, for the status line shown to the user.</summary>
/// <param name="Directory">Directory the files were read from, or null when no CRC install was found.</param>
/// <param name="FilesLoaded">File names actually read, in load order.</param>
/// <param name="AliasCount">Aliases available after duplicates collapsed.</param>
/// <param name="ShadowedByBuiltins">Alias names that a YAAT built-in dot command takes precedence over.</param>
public sealed record CrcAliasLoadResult(
    string? Directory,
    IReadOnlyList<string> FilesLoaded,
    int AliasCount,
    IReadOnlyList<string> ShadowedByBuiltins
);

/// <summary>
/// Holds the CRC aliases read from the user's CRC installation and expands terminal input against them.
/// </summary>
/// <remarks>
/// Deliberately mirrors CRC's <c>AliasParser</c> so an alias means the same thing in both clients:
/// only <c>{ArtccId}.txt</c> and <c>MyAliases.txt</c> are read (never a directory glob), the personal
/// file loads second so it overrides the ARTCC file, names match case-insensitively, and expansion
/// recurses at token level so an alias body may reference other aliases.
/// </remarks>
public sealed class CrcAliasStore
{
    /// <summary>Matches CRC's cap on total substitution work, which guards against a self-referential alias.</summary>
    private const int MaxSubstitutions = 1000;

    private const string PersonalAliasesFileName = "MyAliases.txt";
    private const string AliasesDirectoryName = "Aliases";

    private static readonly ILogger Log = AppLog.CreateLogger("CrcAliasStore");

    private readonly Lock _swapGate = new();
    private volatile AliasState _state = new(
        new Dictionary<string, CrcAlias>(StringComparer.InvariantCultureIgnoreCase),
        new CrcAliasLoadResult(null, [], 0, [])
    );
    private int _latestTicket;

    public int Count => _state.Aliases.Count;

    public CrcAliasLoadResult LastLoad => _state.LastLoad;

    public bool Contains(string name) => _state.Aliases.ContainsKey(name);

    public bool TryGet(string name, out CrcAlias alias) => _state.Aliases.TryGetValue(name, out alias!);

    /// <summary>Reserves a ticket for a load, so a load a newer one has superseded cannot swap its table in.</summary>
    public int BeginLoad() => Interlocked.Increment(ref _latestTicket);

    /// <summary>
    /// Resolves the alias directory: <paramref name="overrideDirectory" /> when set, otherwise the
    /// <c>Aliases</c> folder inside the detected CRC config directory. Null when CRC isn't installed.
    /// </summary>
    public static string? ResolveDirectory(string? overrideDirectory)
    {
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return overrideDirectory;
        }

        string? configDir = CrcConfigService.GetCrcConfigDir();
        return configDir is null ? null : Path.Combine(configDir, AliasesDirectoryName);
    }

    /// <summary>
    /// Replaces the alias table from disk. A missing directory or missing file is a normal no-op — plenty
    /// of users have no CRC installed, or an ARTCC whose alias file was never downloaded.
    /// </summary>
    /// <param name="ticket">The ticket from <see cref="BeginLoad" /> this load was started under.</param>
    /// <param name="overrideDirectory">User-configured alias directory, or null to auto-detect CRC.</param>
    /// <param name="artccId">ARTCC whose <c>{id}.txt</c> to load, or null to load only the personal file.</param>
    /// <param name="reservedNames">YAAT built-in dot commands, which take precedence over an alias of the same name.</param>
    /// <returns>The load's outcome, or null when a newer ticket was already handed out and nothing changed.</returns>
    public CrcAliasLoadResult? Load(int ticket, string? overrideDirectory, string? artccId, IReadOnlySet<string> reservedNames)
    {
        var aliases = new Dictionary<string, CrcAlias>(StringComparer.InvariantCultureIgnoreCase);
        string? directory = ResolveDirectory(overrideDirectory);
        if (directory is null || !Directory.Exists(directory))
        {
            CrcAliasLoadResult missing = new(directory, [], 0, []);
            if (Commit(ticket, aliases, missing) is null)
            {
                return null;
            }

            if (Log.IsEnabled(LogLevel.Information))
            {
                Log.NoCRCAliasDirectoryFoundResolved(directory ?? "<none>");
            }

            return missing;
        }

        var filesLoaded = new List<string>();

        // Order matters and mirrors CRC: the ARTCC file first, the personal file second so it wins.
        if (!string.IsNullOrWhiteSpace(artccId))
        {
            LoadFile(Path.Combine(directory, $"{artccId}.txt"), aliases, filesLoaded);
        }

        LoadFile(Path.Combine(directory, PersonalAliasesFileName), aliases, filesLoaded);

        List<string> shadowed = [.. aliases.Keys.Where(reservedNames.Contains).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
        CrcAliasLoadResult result = new(directory, filesLoaded, aliases.Count, shadowed);
        if (Commit(ticket, aliases, result) is null)
        {
            return null;
        }

        if (shadowed.Count > 0)
        {
            Log.CRCAliasEsAreShadowedBy(shadowed.Count, string.Join(", ", shadowed));
        }

        LogLoaded(aliases.Count, filesLoaded);
        return result;
    }

    /// <summary>
    /// Publishes the table and its load outcome when <paramref name="ticket" /> is still the latest handed out.
    /// </summary>
    private CrcAliasLoadResult? Commit(int ticket, IReadOnlyDictionary<string, CrcAlias> aliases, CrcAliasLoadResult result)
    {
        lock (_swapGate)
        {
            if (Volatile.Read(ref _latestTicket) != ticket)
            {
                return null;
            }

            _state = new AliasState(aliases, result);
            return result;
        }
    }

    /// <summary>Logs at Information how many aliases the load left in the table and which files they came from.</summary>
    private static void LogLoaded(int aliasCount, List<string> filesLoaded)
    {
        if (Log.IsEnabled(LogLevel.Information))
        {
            Log.LoadedCRCAliasesFrom(aliasCount, string.Join(", ", filesLoaded));
        }
    }

    private static void LoadFile(string path, Dictionary<string, CrcAlias> aliases, List<string> filesLoaded)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            foreach (CrcAlias alias in CrcAliasFileParser.Parse(File.ReadAllLines(path), Path.GetFileName(path)))
            {
                aliases[alias.Name] = alias;
            }

            filesLoaded.Add(Path.GetFileName(path));
        }
        catch (Exception ex)
        {
            Log.FailedToReadCRCAliasFile(ex, path);
        }
    }

    /// <summary>
    /// Expands every alias reference in <paramref name="input" /> and returns the resulting command text.
    /// </summary>
    /// <remarks>
    /// Follows CRC exactly: scan right-to-left, and after each substitution restart the scan from the new
    /// end of the token list, so aliases referenced inside a replacement body get expanded too. Arguments
    /// are the tokens immediately following the alias name — missing ones substitute as empty string, and
    /// any the body doesn't declare are left in place, ending up appended after the expansion.
    /// </remarks>
    public bool TryExpand(string input, out string expanded, out string? error)
    {
        error = null;
        AliasState state = _state;
        List<string> tokens = [.. CrcAliasFileParser.Tokenize(input)];
        int budget = MaxSubstitutions;

        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            if (--budget <= 0)
            {
                expanded = "";
                error = "Infinite recursion detected. Possible self-referential alias.";
                return false;
            }

            if (!state.Aliases.TryGetValue(tokens[i], out CrcAlias? alias))
            {
                continue;
            }

            var arguments = new List<string>(alias.ArgumentCount);
            int consumed = 0;
            for (int a = 0; a < alias.ArgumentCount; a++)
            {
                int index = i + 1 + a;
                if (index < tokens.Count)
                {
                    arguments.Add(tokens[index]);
                    consumed++;
                }
                else
                {
                    arguments.Add("");
                }
            }

            IReadOnlyList<string> replacement =
                arguments.Count == 0 ? alias.ReplacementTokens : SubstituteArguments(alias.ReplacementTokens, arguments);
            tokens.RemoveRange(i, consumed + 1);
            tokens.InsertRange(i, replacement);
            i = tokens.Count;
        }

        expanded = string.Join(" ", tokens);
        return true;
    }

    /// <summary>
    /// Replaces <c>$1</c>..<c>$n</c> in each replacement token. Plain ordered substring replacement, as in
    /// CRC — which is why a body can write <c>$1Z</c> to mean "argument one followed by a literal Z".
    /// </summary>
    private static List<string> SubstituteArguments(IReadOnlyList<string> tokens, List<string> arguments)
    {
        var result = new List<string>(tokens.Count);
        foreach (string token in tokens)
        {
            string substituted = token;
            for (int a = 0; a < arguments.Count; a++)
            {
                substituted = substituted.Replace($"${a + 1}", arguments[a], StringComparison.Ordinal);
            }

            result.Add(substituted);
        }

        return result;
    }

    private sealed class AliasState(IReadOnlyDictionary<string, CrcAlias> aliases, CrcAliasLoadResult lastLoad)
    {
        public IReadOnlyDictionary<string, CrcAlias> Aliases { get; } = aliases;
        public CrcAliasLoadResult LastLoad { get; } = lastLoad;
    }
}

internal static partial class CrcAliasStoreLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "No CRC alias directory found (resolved {Directory}); CRC aliases unavailable")]
    internal static partial void NoCRCAliasDirectoryFoundResolved(this ILogger logger, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} CRC alias(es) are shadowed by YAAT built-in commands: {Names}")]
    internal static partial void CRCAliasEsAreShadowedBy(this ILogger logger, int count, string names);

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Count} CRC aliases from {Files}")]
    internal static partial void LoadedCRCAliasesFrom(this ILogger logger, int count, string files);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to read CRC alias file {Path}")]
    internal static partial void FailedToReadCRCAliasFile(this ILogger logger, Exception ex, string path);
}

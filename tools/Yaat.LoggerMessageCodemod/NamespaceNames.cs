using Microsoft.CodeAnalysis;

namespace Yaat.LoggerMessageCodemod;

/// <summary>
/// Generated method names already used per namespace. Extension methods of two classes in one namespace with the same name and
/// signature make a call ambiguous, so a name is unique within its namespace, not only within its class.
/// </summary>
internal sealed class NamespaceNames
{
    private static readonly string[] Reserved =
    [
        "Log",
        "IsEnabled",
        "BeginScope",
        "LogTrace",
        "LogDebug",
        "LogInformation",
        "LogWarning",
        "LogError",
        "LogCritical",
        "Equals",
        "GetHashCode",
        "ToString",
        "GetType",
    ];

    private readonly Dictionary<string, HashSet<string>> _taken = new(StringComparer.Ordinal);

    public NamespaceNames(Compilation compilation)
    {
        IEnumerable<IMethodSymbol> existing = compilation
            .GetSymbolsWithName(_ => true, SymbolFilter.Member)
            .OfType<IMethodSymbol>()
            .Where(m => m.GetAttributes().Any(a => a.AttributeClass?.Name == "LoggerMessageAttribute"));
        foreach (IMethodSymbol method in existing)
        {
            Names(method.ContainingNamespace.ToDisplayString()).Add(method.Name);
        }
    }

    public HashSet<string> Names(string ns)
    {
        if (!_taken.TryGetValue(ns, out HashSet<string>? names))
        {
            names = new HashSet<string>(Reserved, StringComparer.Ordinal);
            _taken[ns] = names;
        }

        return names;
    }

    /// <summary>The base name, or the base name with 2, 3, … appended when it is taken; the result is marked taken.</summary>
    public string Claim(string ns, string baseName)
    {
        HashSet<string> names = Names(ns);
        string name = baseName;
        for (int n = 2; names.Contains(name); n++)
        {
            name = baseName + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        names.Add(name);
        return name;
    }
}

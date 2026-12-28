namespace Yaat.Sim.Data;

/// <summary>A sidecar stand pattern: a stand name, or a prefix ending in <c>*</c>.</summary>
internal static class StandPattern
{
    /// <summary>A stand pattern against a layout stand name, case-insensitive: equal, or a prefix when the pattern ends in <c>*</c>.</summary>
    public static bool Matches(string pattern, string name) =>
        pattern.EndsWith('*')
            ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase);
}

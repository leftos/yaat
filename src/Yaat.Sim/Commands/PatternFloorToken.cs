using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Yaat.Sim.Commands;

/// <summary>
/// The "at or above" altitude token a pattern entry (ELD/ERD/ELC/ERC/ELB/ERB/EF) or a CVA/CVAF takes after its runway
/// (<c>ERD 29R A025</c> is at or above 2,500 ft MSL): an A then 2 to 4 digits anywhere after the first argument (the runway or
/// airport position, never a floor), resolved as <c>CM A025</c> resolves its altitude (<see cref="AltitudeResolver.Resolve"/>).
/// </summary>
internal static partial class PatternFloorToken
{
    /// <summary>
    /// Takes the floor token out of <paramref name="arg"/>: <paramref name="rest"/> is the other arguments in their order (null
    /// when none are left) and <paramref name="atOrAboveFt"/> the floor, null with no token. False, with
    /// <paramref name="error"/>, for a second token or one that resolves to no altitude. A token <paramref name="isNotAFloor"/> claims
    /// (a CVA's known airport identifier) stays among the arguments.
    /// </summary>
    internal static bool TryStrip(
        string? arg,
        out string? rest,
        out double? atOrAboveFt,
        [NotNullWhen(false)] out string? error,
        Func<string, bool> isNotAFloor
    )
    {
        rest = arg;
        atOrAboveFt = null;
        error = null;
        if (arg is null)
        {
            return true;
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool IsFloor(string token, int index) => (index > 0) && FloorTokenRegex().IsMatch(token) && !isNotAFloor(token);
        string[] floorTokens = [.. tokens.Where(IsFloor)];
        if (floorTokens.Length == 0)
        {
            return true;
        }

        if ((floorTokens.Length > 1) || (AltitudeResolver.Resolve(floorTokens[0][1..]) is not { } floorFt))
        {
            error = floorTokens.Length > 1 ? $"only one altitude floor allowed: '{arg}'" : $"invalid altitude floor '{floorTokens[0]}'";
            return false;
        }

        string[] others = [.. tokens.Where((t, i) => !IsFloor(t, i))];
        rest = others.Length == 0 ? null : string.Join(' ', others);
        atOrAboveFt = floorFt;
        return true;
    }

    [GeneratedRegex(@"^A\d{2,4}$", RegexOptions.IgnoreCase)]
    private static partial Regex FloorTokenRegex();
}

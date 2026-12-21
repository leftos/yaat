using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Yaat.Sim.Commands;

/// <summary>
/// The "at or above" altitude token a pattern entry (ELD/ERD/ELC/ERC/ELB/ERB/EF) or a CVA/CVAF takes after its runway
/// (<c>ERD 29R A025</c> is at or above 2,500 ft MSL): an A then 2 to 4 digits anywhere after the first argument (the runway or
/// airport position, never a floor), resolved as <c>CM A025</c> resolves its altitude (<see cref="AltitudeResolver.Resolve"/>).
/// A CVA with a runway first also takes the bare digits (<c>CVA 29R 025</c>, see <see cref="TryStripWithBareFloor"/>); the pattern entries do not,
/// since their bare numbers are downwind widths and base distances.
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
    ) => TryStripCore(arg, out rest, out atOrAboveFt, out error, (tokens, i) => PrefixedFloorDigits(tokens, i, isNotAFloor));

    /// <summary>
    /// <see cref="TryStrip"/> for a CVA: a bare 2 to 4 digit token after the first argument is the floor too, with the value its
    /// A-prefixed form gives (<c>CVA 29R 025</c> is <c>CVA 29R A025</c>), unless <paramref name="isNotAFloor"/> claims it or it
    /// follows <c>FOLLOW</c> (the callsign).
    /// </summary>
    internal static bool TryStripWithBareFloor(
        string? arg,
        out string? rest,
        out double? atOrAboveFt,
        [NotNullWhen(false)] out string? error,
        Func<string, bool> isNotAFloor
    ) => TryStripCore(arg, out rest, out atOrAboveFt, out error, (tokens, i) => BareOrPrefixedFloorDigits(tokens, i, isNotAFloor));

    /// <summary>The altitude digits of an <c>A025</c> token after the first argument, null when the token is no floor.</summary>
    private static string? PrefixedFloorDigits(string[] tokens, int index, Func<string, bool> isNotAFloor) =>
        ((index > 0) && FloorTokenRegex().IsMatch(tokens[index]) && !isNotAFloor(tokens[index])) ? tokens[index][1..] : null;

    /// <summary><see cref="PrefixedFloorDigits"/>, or the token itself when it is bare digits outside the FOLLOW callsign slot.</summary>
    private static string? BareOrPrefixedFloorDigits(string[] tokens, int index, Func<string, bool> isNotAFloor)
    {
        bool bareFloor =
            (index > 0)
            && BareFloorTokenRegex().IsMatch(tokens[index])
            && !tokens[index - 1].Equals("FOLLOW", StringComparison.OrdinalIgnoreCase)
            && !isNotAFloor(tokens[index]);
        return bareFloor ? tokens[index] : PrefixedFloorDigits(tokens, index, isNotAFloor);
    }

    /// <summary>
    /// Takes out the one token <paramref name="floorDigits"/> reads as a floor (its altitude digits, null for any other token).
    /// </summary>
    private static bool TryStripCore(
        string? arg,
        out string? rest,
        out double? atOrAboveFt,
        [NotNullWhen(false)] out string? error,
        Func<string[], int, string?> floorDigits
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
        List<(int Index, string Digits)> floors = [];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (floorDigits(tokens, i) is { } digits)
            {
                floors.Add((i, digits));
            }
        }

        if (floors.Count == 0)
        {
            return true;
        }

        if ((floors.Count > 1) || (AltitudeResolver.Resolve(floors[0].Digits) is not { } floorFt))
        {
            error = floors.Count > 1 ? $"only one altitude floor allowed: '{arg}'" : $"invalid altitude floor '{tokens[floors[0].Index]}'";
            return false;
        }

        int floorIndex = floors[0].Index;
        string[] others = [.. tokens.Where((_, i) => i != floorIndex)];
        rest = others.Length == 0 ? null : string.Join(' ', others);
        atOrAboveFt = floorFt;
        return true;
    }

    [GeneratedRegex(@"^A\d{2,4}$", RegexOptions.IgnoreCase)]
    private static partial Regex FloorTokenRegex();

    [GeneratedRegex(@"^\d{2,4}$")]
    private static partial Regex BareFloorTokenRegex();
}

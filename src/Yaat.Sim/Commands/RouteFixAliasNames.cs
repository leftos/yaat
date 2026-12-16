using System.Globalization;

namespace Yaat.Sim.Commands;

/// <summary>A route-fix alias as its name spells it.</summary>
/// <param name="IsFiled">True for the filed route (<c>rte</c>), false for the route being flown (<c>nav</c>).</param>
/// <param name="Position">The fix it names, counted from 1 (0 as typed names none), or null for every fix.</param>
public readonly record struct RouteFixAlias(bool IsFiled, int? Position);

/// <summary>
/// The <c>&amp;name</c> slot names that stand for an aircraft's route fixes rather than a macro parameter or a favorite field:
/// <c>rte</c> and <c>nav</c>, alone or followed by digits only, ignoring case.
/// </summary>
public static class RouteFixAliasNames
{
    private const string FiledRoute = "rte";
    private const string FlownRoute = "nav";

    /// <summary>Whether <paramref name="name"/>, without its <c>&amp;</c>, is a route-fix alias.</summary>
    public static bool IsAlias(string name) => Parse(name) is not null;

    /// <summary>Whether <paramref name="token"/>, its <c>&amp;</c> included, is an alias of the route being flown and nothing more.</summary>
    public static bool IsFlown(string token) => token.StartsWith('&') && (Parse(token[1..]) is { IsFiled: false });

    /// <summary>The alias <paramref name="name"/> spells, without its <c>&amp;</c>; null when it is an ordinary slot name.</summary>
    public static RouteFixAlias? Parse(string name)
    {
        bool isFiled = name.StartsWith(FiledRoute, StringComparison.OrdinalIgnoreCase);
        if (!isFiled && !name.StartsWith(FlownRoute, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string digits = name[FiledRoute.Length..];
        if (digits.Length == 0)
        {
            return new RouteFixAlias(isFiled, null);
        }

        if (!digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        // A number too large to read is past the end of any route.
        int position = int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int read) ? read : int.MaxValue;
        return new RouteFixAlias(isFiled, position);
    }
}

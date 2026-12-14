using System.Globalization;
using Yaat.Client.Views.Scope.Entries;
using Yaat.Client.Views.Scope.Profiles;
using Yaat.Sim;
using Yaat.Sim.Commands;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// How a fill reads the entry it fills (<see cref="ScopeEntryClassifier.Classify"/>): on a <paramref name="Profile"/> profile, for a
/// track whose owner kind is <paramref name="OwnerTemplateId"/> (which picks the dialect on Mixed), with the user's command
/// <paramref name="Scheme"/>.
/// </summary>
/// <param name="Key">The STARS key command pending, whose parameters the entry is; null for a typed entry.</param>
internal readonly record struct ScopeEntryContext(ScopeProfileKind Profile, string? OwnerTemplateId, CommandScheme Scheme, ScopeKeyBinding? Key);

/// <summary>
/// The text a click fills into the Scope's preview. A track: in a <c>$</c> YAAT command (<see cref="ScopeEntryClassifier"/>),
/// its callsign goes first (after the <c>$</c> and any <c>** </c> override), in place of a first word that is already a known
/// aircraft's callsign; any other entry gets the callsign appended. A point: its FRD appended, else its ERAM lat/long
/// (<c>//DDMMN/DDDMMW</c>).
/// </summary>
internal static class ScopeEntryFill
{
    private const string OverridePrefix = "** ";

    /// <summary>
    /// <paramref name="entry"/> with <paramref name="callsign"/> filled in, read as <paramref name="context"/> says (the profile, the
    /// owner kind of the track the entry is for, which picks the dialect on Mixed, and the user's command scheme);
    /// <paramref name="isKnownCallsign"/> says whether a word is a known aircraft's callsign.
    /// </summary>
    public static string Track(string entry, string callsign, ScopeEntryContext context, Func<string, bool> isKnownCallsign)
    {
        string trimmed = entry.Trim();
        if (trimmed.Length == 0)
        {
            return callsign;
        }

        if (
            ScopeEntryClassifier.Classify(trimmed, context.Profile, context.OwnerTemplateId, context.Scheme, context.Key).Kind != ScopeEntryKind.Pilot
        )
        {
            return EndsWithCallsign(trimmed, callsign) ? trimmed : $"{trimmed} {callsign}";
        }

        (string prefix, string rest) = SplitPrefixes(trimmed);
        string first = FirstWord(rest);
        if ((first.Length > 0) && isKnownCallsign(first))
        {
            rest = rest[first.Length..].TrimStart();
        }

        return (rest.Length == 0) ? $"{prefix}{callsign}" : $"{prefix}{callsign} {rest}";
    }

    /// <summary>
    /// Whether filling <paramref name="callsign"/> would change <paramref name="entry"/> (case aside): false when its <c>$</c> entry
    /// already names the track first, or its last word is the track's callsign, where a click acts as with an empty preview;
    /// <paramref name="context"/> reads the entry as <see cref="Track"/> does.
    /// </summary>
    public static bool ChangesTrack(string entry, string callsign, ScopeEntryContext context, Func<string, bool> isKnownCallsign) =>
        !EndsWithCallsign(entry.Trim(), callsign)
        && !string.Equals(Track(entry, callsign, context, isKnownCallsign), entry.Trim(), StringComparison.OrdinalIgnoreCase);

    // The leading $ with the spaces typed after it, then a leading ** override, each kept in front of the filled callsign; the
    // rest after them.
    private static (string Prefix, string Remainder) SplitPrefixes(string trimmed)
    {
        string prefix = "";
        string rest = trimmed;
        if ((rest.Length > 0) && (rest[0] == ScopeEntryClassifier.YaatPrefix))
        {
            rest = rest[1..].TrimStart();
            prefix = trimmed[..(trimmed.Length - rest.Length)];
        }

        if (rest.StartsWith(OverridePrefix, StringComparison.Ordinal))
        {
            prefix += OverridePrefix;
            rest = rest[OverridePrefix.Length..].TrimStart();
        }

        return (prefix, rest);
    }

    private static bool EndsWithCallsign(string trimmed, string callsign)
    {
        int space = trimmed.LastIndexOf(' ');
        return string.Equals((space < 0) ? trimmed : trimmed[(space + 1)..], callsign, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><paramref name="entry"/> with the point appended: <paramref name="frd"/> when known, else its ERAM lat/long.</summary>
    public static string Point(string entry, LatLon point, string? frd)
    {
        string text = frd ?? EramLatLon(point);
        string trimmed = entry.Trim();
        return (trimmed.Length == 0) ? text : $"{trimmed} {text}";
    }

    /// <summary>The point as an ERAM lat/long location, <c>//DDMMN/DDDMMW</c>, rounded to the minute.</summary>
    public static string EramLatLon(LatLon point) =>
        $"//{DegreesMinutes(Math.Abs(point.Lat), 2)}{((point.Lat >= 0) ? 'N' : 'S')}/"
        + $"{DegreesMinutes(Math.Abs(point.Lon), 3)}{((point.Lon < 0) ? 'W' : 'E')}";

    private static string DegreesMinutes(double degrees, int degreeDigits)
    {
        int totalMinutes = (int)Math.Round(degrees * 60, MidpointRounding.AwayFromZero);
        string whole = (totalMinutes / 60).ToString(CultureInfo.InvariantCulture).PadLeft(degreeDigits, '0');
        return whole + (totalMinutes % 60).ToString("D2", CultureInfo.InvariantCulture);
    }

    private static string FirstWord(string text)
    {
        int space = text.IndexOf(' ');
        return (space < 0) ? text : text[..space];
    }
}

using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Data;

/// <summary>
/// What a navaid gives a pilot: a radial (a VOR, or the azimuth of a TACAN), a distance (a DME, or a TACAN's ranging), or a
/// bearing (an NDB).
/// </summary>
[Flags]
public enum NavaidCapability
{
    /// <summary>Nothing: a record with no VOR and no ranging facility.</summary>
    None = 0,

    /// <summary>The navaid gives radials (VOR, VOR/DME, VORTAC, TACAN).</summary>
    Radial = 1,

    /// <summary>The navaid gives a distance (VOR/DME, VORTAC, TACAN, DME, ILS/DME).</summary>
    Distance = 2,

    /// <summary>The navaid gives a bearing an ADF reads (an NDB): a course to or from it, never a fix-radial-distance.</summary>
    Bearing = 4,
}

/// <summary>
/// The one check of whether a navaid can give what a typed command asks of it: a course (JRADO, JRADI: a radial or an NDB
/// bearing), a radial (an AT on a radial), a distance, or both (a fix-radial-distance). Only a loaded CIFP navaid is ever
/// refused: an RNAV fix, an intersection, an airport, a custom fix or an FRD-named NavData fix gives whatever is asked.
/// </summary>
public static class NavaidCapabilities
{
    private static readonly ILogger Log = SimLog.CreateLogger("NavaidCapabilities");

    /// <summary>
    /// The capability an ARINC 424 navaid class (field 5.35, columns 28-32) gives: char 0 'V' is a VOR (radials), char 1
    /// 'D' a DME and 'I' the DME of an ILS (distance), 'T' or 'M' a TACAN (radials and distance). An NDB gives a bearing.
    /// </summary>
    public static NavaidCapability FromClass(bool isNdb, ReadOnlySpan<char> navClass)
    {
        if (isNdb)
        {
            return NavaidCapability.Bearing;
        }

        char vor = navClass.Length > 0 ? navClass[0] : ' ';
        char ranging = navClass.Length > 1 ? navClass[1] : ' ';
        NavaidCapability capability = vor == 'V' ? NavaidCapability.Radial : NavaidCapability.None;
        return ranging switch
        {
            'T' or 'M' => capability | NavaidCapability.Radial | NavaidCapability.Distance,
            'D' or 'I' => capability | NavaidCapability.Distance,
            _ => capability,
        };
    }

    /// <summary>
    /// Why <paramref name="ident"/> cannot give what is asked, or null when it can or is not a loaded navaid:
    /// "{IDENT} is a {type} and gives no radial", "... gives no distance", or, when both are asked and either is missing,
    /// "... cannot define a fix-radial-distance". A VOR with no DME reads "a VOR without DME".
    /// </summary>
    public static string? Refusal(NavigationDatabase navDb, string ident, bool needsRadial, bool needsDistance)
    {
        if ((navDb.GetNavaidType(ident) is not { } type) || (navDb.GetNavaidCapability(ident) is not { } capability))
        {
            return null;
        }

        bool lacksRadial = needsRadial && !capability.HasFlag(NavaidCapability.Radial);
        bool lacksDistance = needsDistance && !capability.HasFlag(NavaidCapability.Distance);
        if (!lacksRadial && !lacksDistance)
        {
            return null;
        }

        string label = Label(type, capability);
        string subject = $"{ident.ToUpperInvariant()} is {Article(label)} {label}";
        string refusal = $"{subject} {Shortfall(needsRadial, needsDistance, lacksRadial)}";
        Log.NavaidCapabilityRefusalCapability(refusal, capability);

        return refusal;
    }

    /// <summary>
    /// Why <paramref name="ident"/> cannot give a course to or from it (JRADO, JRADI), or null: a radial or an NDB's bearing
    /// will do, so only a navaid with neither (a standalone DME) is refused, as "gives no radial".
    /// </summary>
    public static string? CourseRefusal(NavigationDatabase navDb, string ident)
    {
        NavaidCapability? capability = navDb.GetNavaidCapability(ident);
        bool givesCourse = (capability is { } known) && ((known & (NavaidCapability.Radial | NavaidCapability.Bearing)) != 0);
        return givesCourse ? null : Refusal(navDb, ident, needsRadial: true, needsDistance: false);
    }

    /// <summary>
    /// The refusal of an FRD-shaped <paramref name="token"/> (<c>{FIX}{radial}</c> or <c>{FIX}{radial}{distance}</c>) whose
    /// anchor cannot give the radial, or the radial and the distance, it names; null for a bare fix or a capable anchor.
    /// Call it only for a token that is not itself a fix (an FRD-named NavData fix such as <c>OAK169001</c> is one).
    /// </summary>
    public static string? FrdRefusal(NavigationDatabase navDb, string token)
    {
        if (FrdResolver.ParseFrd(token) is not { Radial: not null } parsed)
        {
            return null;
        }

        return Refusal(navDb, parsed.Fix, needsRadial: true, needsDistance: parsed.Distance is not null);
    }

    /// <summary>
    /// The <see cref="FrdRefusal"/> of a typed command's token; null when <paramref name="ctx"/> does not check (scenario,
    /// restore, CRC).
    /// </summary>
    public static string? TypedFrdRefusal(NavigationDatabase navDb, string token, FixResolutionContext ctx) =>
        ctx.ChecksNavaidCapability ? FrdRefusal(navDb, token) : null;

    /// <summary>The <see cref="CourseRefusal"/> of a typed JRADO/JRADI; null when <paramref name="ctx"/> does not check.</summary>
    public static string? TypedCourseRefusal(NavigationDatabase navDb, string ident, FixResolutionContext ctx) =>
        ctx.ChecksNavaidCapability ? CourseRefusal(navDb, ident) : null;

    /// <summary>
    /// What a refusal says the navaid lacks: "cannot define a fix-radial-distance" when both a radial and a distance are
    /// asked, else "gives no radial" or "gives no distance".
    /// </summary>
    private static string Shortfall(bool needsRadial, bool needsDistance, bool lacksRadial) =>
        (needsRadial && needsDistance) ? "and cannot define a fix-radial-distance"
        : lacksRadial ? "and gives no radial"
        : "and gives no distance";

    /// <summary>The type as a refusal names it: a VOR that gives no distance is "VOR without DME".</summary>
    private static string Label(string type, NavaidCapability capability) =>
        (type == "VOR") && !capability.HasFlag(NavaidCapability.Distance) ? "VOR without DME" : type;

    /// <summary>"an" before a vowel sound (an NDB, an ILS/DME), "a" otherwise (a VOR, a DME, a TACAN).</summary>
    private static string Article(string label) =>
        (label.StartsWith("NDB", StringComparison.Ordinal) || "AEIOU".Contains(label[0], StringComparison.Ordinal)) ? "an" : "a";
}

internal static partial class NavaidCapabilitiesLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Navaid capability refusal: {Refusal} (capability {Capability})")]
    internal static partial void NavaidCapabilityRefusalCapability(this ILogger logger, string refusal, NavaidCapability capability);
}

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// The groups (branches) of a VCOA, built from its own notes: each <c>on_course_when</c> or <c>branch</c> note in note order, its
/// leg index into the VCOA's legs, and the radial or bearing sector its condition names ("radials 214 CW 296", "R-078 CW R-292",
/// "bearings 150° CW 340°"). A VCOA's notes are read here rather than its clause's groups, whose leg indexes, sectors and wording
/// differ from the VCOA's (<see cref="OdpGroupSelector.SelectVcoa"/> chooses among them).
/// </summary>
internal static partial class OdpVcoaGroups
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpVcoaGroups");

    [GeneratedRegex(@"(?:R-?)?(?<from>\d{3})°?\s+CW\s+(?:to\s+)?(?:R-?)?(?<to>\d{3})°?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SectorWords();

    /// <summary>
    /// The VCOA's groups, one per <c>on_course_when</c> ("onCourseWhen", on course) or <c>branch</c> ("branch", on course when its
    /// note says so) note, in note order: the condition verbatim, the note's leg index and the sector the condition names.
    /// </summary>
    internal static IReadOnlyList<OdpGroupEntry> Groups(OdpVcoaEntry vcoa)
    {
        List<OdpGroupEntry> groups = [];
        foreach ((string kind, JsonElement value) in (vcoa.Notes ?? []).SelectMany(n => n))
        {
            if (kind is "on_course_when" or "branch")
            {
                groups.Add(Group(kind, value));
            }
        }

        return groups;
    }

    /// <summary>One note's group; a note that is a bare string is its condition alone, with no leg.</summary>
    private static OdpGroupEntry Group(string kind, JsonElement value)
    {
        bool onCourseWhen = kind == "on_course_when";
        string? when = (value.ValueKind == JsonValueKind.String) ? value.GetString() : Property(value, "when", JsonValueKind.String)?.GetString();
        return new OdpGroupEntry
        {
            Kind = onCourseWhen ? "onCourseWhen" : "branch",
            When = when,
            Leg = Property(value, "leg", JsonValueKind.Number)?.GetInt32(),
            OnCourse = onCourseWhen || (Property(value, "on_course", JsonValueKind.True) is not null),
            Sector = SectorIn(when),
        };
    }

    /// <summary>The note's property of that name and kind; null when the note is no object or has none.</summary>
    private static JsonElement? Property(JsonElement value, string name, JsonValueKind kind) =>
        ((value.ValueKind == JsonValueKind.Object) && value.TryGetProperty(name, out JsonElement e) && (e.ValueKind == kind)) ? e : null;

    /// <summary>The first sector a group's condition names, clockwise from its first radial or bearing to its last; null for none.</summary>
    internal static OdpSectorEntry? SectorIn(string? when)
    {
        Match match = SectorWords().Match(when ?? "");
        if (!match.Success)
        {
            return null;
        }

        return new OdpSectorEntry
        {
            From = int.Parse(match.Groups["from"].Value, CultureInfo.InvariantCulture),
            To = int.Parse(match.Groups["to"].Value, CultureInfo.InvariantCulture),
            Clockwise = true,
        };
    }

    /// <summary>
    /// The path without its closing FM leg when it ends on course with one: a course "to intercept and climb on course" on the
    /// filed airway (Aurora's "intercept BTG R-175" for V23) never ends in the departure procedure, so the aircraft joins the filed
    /// route after the climb instead. Any other path is unchanged.
    /// </summary>
    internal static OdpPath WithoutClosingFm(OdpPath path)
    {
        bool closingFm = path.OnCourse && (path.Legs.Count > 0) && string.Equals(path.Legs[^1].Type, "FM", StringComparison.OrdinalIgnoreCase);
        return closingFm ? OdpPath.Of([.. path.Legs.Take(path.Legs.Count - 1)], true, path.OnCourseTurn) : path;
    }

    /// <summary>
    /// The VCOA as a clause the group selector reads: the clause's runway, coding, guards and airway altitudes, with the VCOA's text,
    /// legs, on-course, groups (<see cref="Groups"/>) and notes in place of the clause's.
    /// </summary>
    internal static OdpProcedure Clause(OdpProcedure clause, OdpVcoaEntry vcoa)
    {
        IReadOnlyList<OdpGroupEntry> groups = Groups(vcoa);
        if ((groups.Count > 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.VCOARunwayBranches(clause.Runway, groups.Count, string.Join(" | ", groups.Select(g => g.When)));
        }

        return new OdpProcedure
        {
            Runway = clause.Runway,
            IsCoded = clause.IsCoded,
            Text = vcoa.Text ?? "",
            Guards = clause.Guards,
            Legs = vcoa.Legs ?? [],
            OnCourse = vcoa.OnCourse,
            HeadingRangeAlternatives = [],
            Alternatives = [],
            AlternativeFixes = [],
            Groups = groups,
            Crossings = [],
            RouteAltitudes = clause.RouteAltitudes,
            MinimumAltitudes = clause.MinimumAltitudes,
            Notes = vcoa.Notes ?? [],
        };
    }
}

internal static partial class OdpVcoaGroupsLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "VCOA runway {Runway}: {Count} branches: {Whens}")]
    internal static partial void VCOARunwayBranches(this ILogger logger, string runway, int count, string whens);
}

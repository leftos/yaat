using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yaat.Sim.Data.Odps;

/// <summary>
/// One <c>Data/ARTCCs/{ARTCC}/Odps/{FAAIDENT}.json</c> file, as <c>tools/odp/build_textual_odps.py export</c> writes it from the
/// FAA's textual obstacle departure procedures: camelCase, read case-insensitively. <see cref="OdpLoader"/> reads it into an
/// <see cref="OdpAirport"/>.
/// </summary>
public sealed class OdpFile
{
    /// <summary>The schema version; 1 is the only one.</summary>
    public int Schema { get; init; }

    /// <summary>The airport's FAA ident ("MER", "O41").</summary>
    public string? Airport { get; init; }

    /// <summary>The airport's ICAO id ("KMER"), or null for an airport that has none.</summary>
    public string? Icao { get; init; }

    /// <summary>The ARTCC the export filed the airport under.</summary>
    public string? Artcc { get; init; }

    /// <summary>The FAA chart cycle the text came from ("2612").</summary>
    public string? Cycle { get; init; }

    /// <summary>The Terminal Procedures Publication volume the text came from ("SW-2").</summary>
    public string? Volume { get; init; }

    /// <summary>One entry per clause of the airport's procedure text, in clause order.</summary>
    public IReadOnlyList<OdpProcedureEntry>? Procedures { get; init; }
}

/// <summary>One clause of an airport's obstacle departure procedure: the runway it serves, its text and its coded legs.</summary>
public sealed class OdpProcedureEntry
{
    /// <summary>The runway designator ("30", "28R") or "ALL".</summary>
    public string? Runway { get; init; }

    /// <summary>The FAA wording of the clause.</summary>
    public string? Text { get; init; }

    /// <summary>The SHA-256 of <see cref="Text"/> (UTF-8, hex).</summary>
    public string? TextHash { get; init; }

    /// <summary>"parsed" when the export coded the whole clause.</summary>
    public string? Status { get; init; }

    /// <summary>The parser's guards; a non-empty list means the clause is not fully coded.</summary>
    public IReadOnlyList<string>? Guards { get; init; }

    /// <summary>The text the parser did not read.</summary>
    public string? Unparsed { get; init; }

    /// <summary>The coded legs, as ARINC 424 path terminators.</summary>
    public IReadOnlyList<OdpLegEntry>? Legs { get; init; }

    /// <summary>Whether the clause ends by proceeding on course.</summary>
    public bool OnCourse { get; init; }

    /// <summary>The turn onto course after the last leg: "L", "R" or null.</summary>
    public string? OnCourseTurn { get; init; }

    /// <summary>The direction the clause names for the on-course leg, informational.</summary>
    public string? OnCourseDirection { get; init; }

    /// <summary>The clause's range of initial headings, or null.</summary>
    public OdpHeadingRangeEntry? HeadingRange { get; init; }

    /// <summary>Further valid heading ranges a note names.</summary>
    public IReadOnlyList<OdpHeadingRangeEntry>? HeadingRangeAlternatives { get; init; }

    /// <summary>The assigned heading the clause ends on, or null.</summary>
    public OdpAssignedHeadingEntry? AssignedHeading { get; init; }

    /// <summary>The published departure the clause refers to, or null.</summary>
    public OdpReferralEntry? Referral { get; init; }

    /// <summary>Set when the clause does not authorise departures from its runway.</summary>
    public OdpNotAuthorisedEntry? NotAuthorised { get; init; }

    /// <summary>Whether the clause offers the next clause as an alternative.</summary>
    public bool OrNextClause { get; init; }

    /// <summary>The alternative routes the clause names, verbatim.</summary>
    public IReadOnlyList<string>? Alternatives { get; init; }

    /// <summary>The alternative fixes the clause names, verbatim.</summary>
    public IReadOnlyList<JsonElement>? AlternativeFixes { get; init; }

    /// <summary>The leg groups chosen by direction or route.</summary>
    public IReadOnlyList<OdpGroupEntry>? Groups { get; init; }

    /// <summary>The clause-level crossing restrictions.</summary>
    public IReadOnlyList<OdpCrossingEntry>? Crossings { get; init; }

    /// <summary>The altitudes that depend on the route flown after a fix.</summary>
    public IReadOnlyList<OdpRouteAltitudeEntry>? RouteAltitudes { get; init; }

    /// <summary>The airway minimums for each fix carrying a symbolic altitude.</summary>
    public IReadOnlyList<OdpMinimumAltitudeEntry>? MinimumAltitudes { get; init; }

    /// <summary>The clause's climb in visual conditions over the airport, or null.</summary>
    public OdpVcoaEntry? Vcoa { get; init; }

    /// <summary>Every other note, verbatim, each a one-key object.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, JsonElement>>? Notes { get; init; }
}

/// <summary>One coded leg: an ARINC 424 path terminator and its fields.</summary>
public sealed class OdpLegEntry
{
    /// <summary>The path terminator ("VA", "VI", "CF", "DF", ...).</summary>
    public string? Type { get; init; }

    /// <summary>The turn direction: "L", "R" or null.</summary>
    public string? Turn { get; init; }

    /// <summary>The heading in degrees; null on a VA or VI means runway heading.</summary>
    public int? Heading { get; init; }

    /// <summary>The course in degrees.</summary>
    public double? Course { get; init; }

    /// <summary>The fix the leg ends at.</summary>
    public OdpFixEntry? Fix { get; init; }

    /// <summary>The recommended navaid.</summary>
    public string? Navaid { get; init; }

    /// <summary>The radial from <see cref="Navaid"/>.</summary>
    public double? Radial { get; init; }

    /// <summary>The DME distance from <see cref="Navaid"/>.</summary>
    public double? Dme { get; init; }

    /// <summary>The altitude restriction, or null.</summary>
    public OdpAltitudeEntry? Altitude { get; init; }

    /// <summary>The holding pattern on an HA, HF or HM leg.</summary>
    public OdpHoldEntry? Hold { get; init; }

    /// <summary>The speed ceiling on the leg.</summary>
    public int? SpeedMaxKias { get; init; }

    /// <summary>The text the leg was parsed from.</summary>
    public string? Source { get; init; }

    /// <summary>Whether the course is intercepted after the previous leg.</summary>
    public bool InterceptAfter { get; init; }

    /// <summary>The airway the leg intercepts, or null.</summary>
    public string? InterceptAirway { get; init; }
}

/// <summary>A fix a leg ends at, named or defined by a radial and distance.</summary>
public sealed class OdpFixEntry
{
    /// <summary>The fix ident.</summary>
    public string? Ident { get; init; }

    /// <summary>The navaid that defines the fix.</summary>
    public string? Navaid { get; init; }

    /// <summary>The radial from <see cref="Navaid"/>.</summary>
    public double? Radial { get; init; }

    /// <summary>The DME distance from <see cref="Navaid"/>.</summary>
    public double? Dme { get; init; }
}

/// <summary>An at-or-above and an at-or-below altitude, each feet or a symbol.</summary>
public sealed class OdpAltitudeEntry
{
    /// <summary>The minimum altitude, or null.</summary>
    public OdpAltitudeValue? AtOrAbove { get; init; }

    /// <summary>The maximum altitude, or null.</summary>
    public OdpAltitudeValue? AtOrBelow { get; init; }
}

/// <summary>A holding pattern.</summary>
public sealed class OdpHoldEntry
{
    /// <summary>The inbound course in degrees.</summary>
    public double? InboundCourse { get; init; }

    /// <summary>The turn direction: "L" or "R".</summary>
    public string? Turn { get; init; }

    /// <summary>The side of the fix the pattern lies on ("SE").</summary>
    public string? Side { get; init; }
}

/// <summary>A range of headings a departure may climb on.</summary>
public sealed class OdpHeadingRangeEntry
{
    /// <summary>The first heading of the range.</summary>
    public int From { get; init; }

    /// <summary>The last heading of the range.</summary>
    public int To { get; init; }

    /// <summary>Whether the range runs clockwise from <see cref="From"/> to <see cref="To"/>.</summary>
    public bool Clockwise { get; init; }

    /// <summary>The turn onto the heading: "L", "R" or null.</summary>
    public string? Turn { get; init; }

    /// <summary>The altitude restriction, or null.</summary>
    public OdpAltitudeEntry? Altitude { get; init; }

    /// <summary>The index of the leg the range applies to.</summary>
    public int? Leg { get; init; }

    /// <summary>The speed ceiling.</summary>
    public int? SpeedMaxKias { get; init; }
}

/// <summary>An assigned heading the clause ends on.</summary>
public sealed class OdpAssignedHeadingEntry
{
    /// <summary>The turn onto the heading: "L", "R" or null.</summary>
    public string? Turn { get; init; }

    /// <summary>The DME distance the heading is assigned within, or null.</summary>
    public double? WithinDme { get; init; }

    /// <summary>The navaid of <see cref="WithinDme"/>.</summary>
    public string? Navaid { get; init; }
}

/// <summary>A published departure procedure the clause refers to.</summary>
public sealed class OdpReferralEntry
{
    /// <summary>The departure's name as the text gives it ("YUBBA").</summary>
    public string? Name { get; init; }

    /// <summary>The departure's CIFP id ("YUBBA1"), or null when the export could not resolve it.</summary>
    public string? SidId { get; init; }
}

/// <summary>A clause that does not authorise departures.</summary>
public sealed class OdpNotAuthorisedEntry
{
    /// <summary>The reason the text gives, or null.</summary>
    public string? Reason { get; init; }
}

/// <summary>A group of legs chosen by direction or route.</summary>
public sealed class OdpGroupEntry
{
    /// <summary>The note kind ("branch", "onCourseWhen", ...).</summary>
    public string? Kind { get; init; }

    /// <summary>The condition text, verbatim.</summary>
    public string? When { get; init; }

    /// <summary>The index of the leg the group applies from.</summary>
    public int? Leg { get; init; }

    /// <summary>Whether the group ends on course.</summary>
    public bool? OnCourse { get; init; }

    /// <summary>The turn onto course: "L", "R" or null.</summary>
    public string? TurnOnCourse { get; init; }

    /// <summary>The crossing restriction the group adds, or null.</summary>
    public OdpCrossingEntry? Cross { get; init; }

    /// <summary>The radial sector the group applies to, or null; null too when its condition names two or more (<see cref="Sectors"/>).</summary>
    public OdpSectorEntry? Sector { get; init; }

    /// <summary>The radial sectors the group applies to when its condition names two or more, in text order; null otherwise.</summary>
    public IReadOnlyList<OdpSectorEntry>? Sectors { get; init; }
}

/// <summary>A fix to cross at or above an altitude.</summary>
public sealed class OdpCrossingEntry
{
    /// <summary>The fix ident.</summary>
    public string? Fix { get; init; }

    /// <summary>The altitude, feet or a symbol.</summary>
    public OdpAltitudeValue? AtOrAbove { get; init; }
}

/// <summary>A radial sector.</summary>
public sealed class OdpSectorEntry
{
    /// <summary>The first radial.</summary>
    public double From { get; init; }

    /// <summary>The last radial.</summary>
    public double To { get; init; }

    /// <summary>Whether the sector runs clockwise.</summary>
    public bool Clockwise { get; init; }
}

/// <summary>
/// The note <c>{"sector_altitudes": {"fix", "sectors": [{"from", "to", "at_or_above"}]}}</c>: the altitude to cross
/// <paramref name="Fix"/> at or above by the radial the aircraft departs it on, each sector clockwise from its first radial to its last.
/// </summary>
/// <param name="Fix">The fix crossed.</param>
/// <param name="Sectors">The sectors, in text order.</param>
public sealed record OdpSectorAltitudes(string Fix, IReadOnlyList<OdpSectorAltitudeEntry> Sectors)
{
    private const string Key = "sector_altitudes";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The clause's first <c>sector_altitudes</c> note with a fix, typed; null when it has none.</summary>
    public static OdpSectorAltitudes? From(IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes)
    {
        foreach (IReadOnlyDictionary<string, JsonElement> note in notes)
        {
            if (note.TryGetValue(Key, out JsonElement value) && (value.ValueKind == JsonValueKind.Object))
            {
                NoteEntry? read = value.Deserialize<NoteEntry>(Options);
                if (read?.Fix is { } fix)
                {
                    return new OdpSectorAltitudes(fix, read.Sectors ?? []);
                }
            }
        }

        return null;
    }

    /// <summary>The note as the file writes it.</summary>
    private sealed class NoteEntry
    {
        public string? Fix { get; init; }

        public IReadOnlyList<OdpSectorAltitudeEntry>? Sectors { get; init; }
    }
}

/// <summary>Which departures a climb gradient note applies to (its <c>"applies"</c> kind).</summary>
public enum OdpGradientKind
{
    /// <summary>Every departure on the clause (no "for" text).</summary>
    All,

    /// <summary>The headings outside the clause's own ranges ("all other courses").</summary>
    Other,

    /// <summary>The headings of <see cref="OdpClimbGradient.Headings"/>.</summary>
    Headings,

    /// <summary>A noise abatement gradient, never a limit on the departure.</summary>
    NoiseAbatement,
}

/// <summary>
/// The note <c>{"climb_gradient": {"ft_per_nm", "to", "for", "applies": {"kind", "headings": [{"from", "to"}]}}}</c>: a climb of
/// <paramref name="FtPerNm"/> feet per nautical mile to <paramref name="ToFt"/> for the departures <paramref name="Kind"/> names.
/// </summary>
/// <param name="FtPerNm">The climb gradient in feet per nautical mile.</param>
/// <param name="ToFt">The altitude in feet MSL the gradient holds to.</param>
/// <param name="Kind">Which departures it applies to.</param>
/// <param name="Headings">For <see cref="OdpGradientKind.Headings"/>, the heading ranges, each clockwise, both ends included.</param>
public sealed record OdpClimbGradient(int FtPerNm, int ToFt, OdpGradientKind Kind, IReadOnlyList<OdpGradientHeadings> Headings)
{
    private const string Key = "climb_gradient";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// The clause's climb gradient notes, typed, in note order; a note with no <c>"applies"</c> or no altitude in feet is left out.
    /// </summary>
    public static IReadOnlyList<OdpClimbGradient> From(IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes)
    {
        List<OdpClimbGradient> gradients = [];
        foreach (IReadOnlyDictionary<string, JsonElement> note in notes)
        {
            if (note.TryGetValue(Key, out JsonElement value) && (value.ValueKind == JsonValueKind.Object) && (Read(value) is { } gradient))
            {
                gradients.Add(gradient);
            }
        }

        return gradients;
    }

    private static OdpClimbGradient? Read(JsonElement value)
    {
        NoteEntry? entry = value.Deserialize<NoteEntry>(Options);
        if ((entry is not { FtPerNm: { } ftPerNm, To.Feet: { } toFt }) || (KindOf(entry.Applies?.Kind) is not { } kind))
        {
            return null;
        }

        return new OdpClimbGradient(ftPerNm, toFt, kind, entry.Applies?.Headings ?? []);
    }

    private static OdpGradientKind? KindOf(string? kind) =>
        kind switch
        {
            "all" => OdpGradientKind.All,
            "other" => OdpGradientKind.Other,
            "headings" => OdpGradientKind.Headings,
            "noise_abatement" => OdpGradientKind.NoiseAbatement,
            _ => null,
        };

    /// <summary>The note as the file writes it.</summary>
    private sealed class NoteEntry
    {
        [JsonPropertyName("ft_per_nm")]
        public int? FtPerNm { get; init; }

        public OdpAltitudeValue? To { get; init; }

        public AppliesEntry? Applies { get; init; }
    }

    private sealed class AppliesEntry
    {
        public string? Kind { get; init; }

        public IReadOnlyList<OdpGradientHeadings>? Headings { get; init; }
    }
}

/// <summary>A heading range a climb gradient applies to, clockwise from <see cref="From"/> to <see cref="To"/>, both included.</summary>
public sealed class OdpGradientHeadings
{
    /// <summary>The first heading.</summary>
    public int From { get; init; }

    /// <summary>The last heading.</summary>
    public int To { get; init; }
}

/// <summary>One sector of a <see cref="OdpSectorAltitudes"/>: the radials, clockwise, both included, and its altitude.</summary>
public sealed class OdpSectorAltitudeEntry
{
    /// <summary>The first radial.</summary>
    public int From { get; init; }

    /// <summary>The last radial.</summary>
    public int To { get; init; }

    /// <summary>The altitude to cross the fix at or above, feet or a symbol.</summary>
    [JsonPropertyName("at_or_above")]
    public OdpAltitudeValue? AtOrAbove { get; init; }
}

/// <summary>An altitude at a fix that applies to one route after it.</summary>
public sealed class OdpRouteAltitudeEntry
{
    /// <summary>The fix ident.</summary>
    public string? Fix { get; init; }

    /// <summary>The route after the fix, verbatim ("V244 westbound").</summary>
    public string? Route { get; init; }

    /// <summary>The altitude, feet or a symbol.</summary>
    public OdpAltitudeValue? AtOrAbove { get; init; }
}

/// <summary>The airway minimums at a fix that carries a symbolic altitude.</summary>
public sealed class OdpMinimumAltitudeEntry
{
    /// <summary>The fix ident.</summary>
    public string? Fix { get; init; }

    /// <summary>The symbol the procedure names ("MEA", "MEA/MCA").</summary>
    public string? Symbol { get; init; }

    /// <summary>One entry per airway segment leaving the fix.</summary>
    public IReadOnlyList<OdpSegmentEntry>? Segments { get; init; }
}

/// <summary>The minimums of one airway segment leaving a fix.</summary>
public sealed class OdpSegmentEntry
{
    /// <summary>The airway.</summary>
    public string? Airway { get; init; }

    /// <summary>The next fix along the airway.</summary>
    public string? Toward { get; init; }

    /// <summary>The minimum enroute altitude, feet.</summary>
    public int? Mea { get; init; }

    /// <summary>The minimum crossing altitude, feet.</summary>
    public int? Mca { get; init; }

    /// <summary>The minimum obstruction clearance altitude, feet.</summary>
    public int? Moca { get; init; }
}

/// <summary>A climb in visual conditions over the airport.</summary>
public sealed class OdpVcoaEntry
{
    /// <summary>The airport to climb over, as the text names it.</summary>
    public string? Airport { get; init; }

    /// <summary>The altitude to cross it at or above.</summary>
    public OdpAltitudeValue? AtOrAbove { get; init; }

    /// <summary>The direction to cross the airport in, as the text gives it ("eastbound", "south-westbound", "Northeast bound"), or null.</summary>
    public string? CrossDirection { get; init; }

    /// <summary>The VCOA weather minimums from the runway's takeoff-minimums text, or null when none is published.</summary>
    public OdpVcoaMinimumsEntry? Minimums { get; init; }

    /// <summary>The FAA wording.</summary>
    public string? Text { get; init; }

    /// <summary>The coded legs.</summary>
    public IReadOnlyList<OdpLegEntry>? Legs { get; init; }

    /// <summary>Whether the climb ends by proceeding on course.</summary>
    public bool OnCourse { get; init; }

    /// <summary>The VCOA notes, verbatim, each a one-key object.</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, JsonElement>>? Notes { get; init; }

    /// <summary>The text the parser did not read.</summary>
    public string? Unparsed { get; init; }

    /// <summary>The navaid or fix the climb crosses when the text names one rather than an airport ("BLD VORTAC"), or null.</summary>
    public OdpVcoaOverEntry? Over { get; init; }

    /// <summary>The distance in NM the VCOA publishes to remain within during the climb ("Remain within 4 NM"), or null.</summary>
    public double? RemainWithinNm { get; init; }
}

/// <summary>
/// The navaid or fix a VCOA crosses: its ident, the navaid, radial and DME that define it when the text gives them
/// ("WAVOR (LHS 023/29 DME)"), and the magnetic course of the VCOA's first leg after it.
/// </summary>
public sealed class OdpVcoaOverEntry
{
    /// <summary>The navaid or fix ident ("BLD", "MARRG", "WAVOR").</summary>
    public string? Ident { get; init; }

    /// <summary>The navaid that defines the fix, or null.</summary>
    public string? Navaid { get; init; }

    /// <summary>The radial from <see cref="Navaid"/>, or null.</summary>
    public double? Radial { get; init; }

    /// <summary>The DME distance from <see cref="Navaid"/>, or null.</summary>
    public double? Dme { get; init; }

    /// <summary>The magnetic course of the VCOA's first leg after the crossing, or null when it has no legs or the leg no course.</summary>
    public double? Course { get; init; }
}

/// <summary>The ceiling and visibility a VCOA needs: "2200-3 for climb in visual conditions".</summary>
/// <param name="CeilingFt">The ceiling in feet.</param>
/// <param name="VisibilitySm">The visibility in statute miles.</param>
public sealed record OdpVcoaMinimumsEntry(int CeilingFt, double VisibilitySm);

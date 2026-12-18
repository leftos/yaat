using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>What ends an obstacle departure speed note's limit, as its <c>until</c> text names it.</summary>
internal enum OdpSpeedLimitUntil
{
    /// <summary>The whole procedure: no <c>until</c>, or "until established on course".</summary>
    ProcedureEnd,

    /// <summary>Reaching or leaving an altitude.</summary>
    Altitude,

    /// <summary>The climb in the holding pattern ("when climb-in-hold").</summary>
    InHold,

    /// <summary>Established on a course, heading or radial, or the turn completed.</summary>
    Established,

    /// <summary>Passing a fix or navaid.</summary>
    PassingFix,

    /// <summary>Crossing the airport on course, a VCOA's end.</summary>
    FieldCrossing,
}

/// <summary>
/// One <c>speed_max_kias</c> note: the limit in knots, what ends it, the altitude an <see cref="OdpSpeedLimitUntil.Altitude"/>
/// end reads, the fix a <see cref="OdpSpeedLimitUntil.PassingFix"/> end names, and the <c>until</c> text (null when none).
/// </summary>
internal sealed record OdpSpeedLimitNote(int MaxKias, OdpSpeedLimitUntil Until, int? AltitudeFt, string? Fix, string? Text);

/// <summary>
/// Reads an obstacle departure's speed notes (<c>speed_max_kias</c> with its <c>until</c>), puts each limit on the path legs it
/// holds on (<see cref="ProcedureSpeedLimit"/>), and refuses a limit below the type's minimum departure speed
/// (<see cref="AircraftPerformance.MinimumDepartureSpeedKts"/>).
/// </summary>
internal static partial class OdpSpeedLimits
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^when climb-in-hold$", Options)]
    private static partial Regex InHoldText();

    [GeneratedRegex(@"^until (reaching|leaving) (\d[\d,]*)", Options)]
    private static partial Regex AltitudeText();

    [GeneratedRegex(@"^until established on course$", Options)]
    private static partial Regex OnCourseText();

    [GeneratedRegex(@"^until (established|intercepting)\b|turn (is )?complet|completion of turn|turn completion", Options)]
    private static partial Regex EstablishedText();

    [GeneratedRegex(@"^until crossing .+ air(port|park) on course$", Options)]
    private static partial Regex FieldCrossingText();

    [GeneratedRegex(@"\bR-\d|\bradial\b|\bcourse\b|^until intercepting\b", Options)]
    private static partial Regex CourseText();

    [GeneratedRegex(@"\b([A-Z]{2,5})( VORTAC| VOR/DME| VOR)? R-\d", RegexOptions.CultureInvariant)]
    private static partial Regex RadialNavaidText();

    [GeneratedRegex(@"^until (passing )?([A-Z0-9]{2,5})( VORTAC| VOR/DME| VOR| NDB)?\)?$", Options)]
    private static partial Regex PassingFixText();

    /// <summary>
    /// The speed notes among <paramref name="notes"/>, each with its typed end; <paramref name="unreadableUntil"/> is the first
    /// <c>until</c> text no reading fits (that note is left out), null when every note reads.
    /// </summary>
    internal static IReadOnlyList<OdpSpeedLimitNote> Read(IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes, out string? unreadableUntil)
    {
        unreadableUntil = null;
        var read = new List<OdpSpeedLimitNote>();
        foreach (IReadOnlyDictionary<string, JsonElement> note in notes)
        {
            if (KiasOf(note) is not { } kias)
            {
                continue;
            }

            string? until = UntilOf(note);
            if (ReadUntil(kias, until) is { } typed)
            {
                read.Add(typed);
            }
            else
            {
                unreadableUntil ??= until;
            }
        }

        return read;
    }

    /// <summary>The speed notes of a VCOA (<see cref="Read"/>).</summary>
    internal static IReadOnlyList<OdpSpeedLimitNote> ReadVcoa(OdpVcoaEntry vcoa, out string? unreadableUntil) =>
        Read(vcoa.Notes ?? [], out unreadableUntil);

    /// <summary>The path with each leg's speed limit (<see cref="Assign"/>) from the clause's notes.</summary>
    internal static OdpPath WithLimits(IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> notes, OdpPath path) =>
        path with
        {
            SpeedLimits = Assign(Read(notes, out _), path),
        };

    /// <summary>
    /// One limit per path leg, null where none holds: a procedure-long limit and an altitude limit on every leg, an in-hold limit
    /// on the HA legs, an "established" limit up to its anchor (the last leg with a published speed, else the first leg) and
    /// ending there (moved to the next leg past a VI or CI intercept when the text names a radial, a course or "intercepting"), a "passing"
    /// limit up to and through the leg ending at its fix (else the leg with a published speed; with
    /// neither, every leg). Where two notes hold on a leg, the lower speed wins.
    /// </summary>
    internal static IReadOnlyList<ProcedureSpeedLimit?> Assign(IReadOnlyList<OdpSpeedLimitNote> notes, OdpPath path)
    {
        var limits = new ProcedureSpeedLimit?[path.Legs.Count];
        foreach (OdpSpeedLimitNote note in notes)
        {
            int anchor = AnchorOf(note, path.Legs) ?? ((note.Until == OdpSpeedLimitUntil.Established) ? 0 : int.MaxValue);
            Apply(limits, note, path.Legs, anchor);
        }

        return limits;
    }

    /// <summary>
    /// The limit on a VCOA's climb over the airport, and one per VCOA leg (<see cref="Assign"/>), the climb counted as the first
    /// leg: a field crossing ends on the climb, and an "established" or "passing" limit with no anchor among the VCOA legs holds on
    /// the climb alone.
    /// </summary>
    internal static (ProcedureSpeedLimit? Climb, IReadOnlyList<ProcedureSpeedLimit?> Legs) AssignVcoa(
        IReadOnlyList<OdpSpeedLimitNote> notes,
        OdpPath vcoaPath
    )
    {
        ProcedureSpeedLimit? climb = null;
        var limits = new ProcedureSpeedLimit?[vcoaPath.Legs.Count];
        foreach (OdpSpeedLimitNote note in notes)
        {
            climb = Lower(climb, ClimbLimit(note));
            Apply(limits, note, vcoaPath.Legs, AnchorOf(note, vcoaPath.Legs) ?? RadialLeg(note, vcoaPath.Legs) ?? -1);
        }

        return (climb, limits);
    }

    /// <summary>
    /// The refusal of a speed limit below the type's minimum departure speed: the lowest of <paramref name="limits"/>, the limits assigned to
    /// the flown path, against
    /// <see cref="AircraftPerformance.MinimumDepartureSpeedKts"/>, worded after <paramref name="lead"/> ("The runway 8 obstacle
    /// departure at KIZA"); null when none is below it.
    /// </summary>
    internal static string? RefuseBelowFloor(IEnumerable<ProcedureSpeedLimit?> limits, OdpRequest request, string lead)
    {
        if (limits.OfType<ProcedureSpeedLimit>().Select(l => (int?)l.MaxKias).Min() is not { } kias)
        {
            return null;
        }

        string type = AircraftState.NormalizedBaseType(request.AircraftType);
        int floor = (int)Math.Ceiling(AircraftPerformance.MinimumDepartureSpeedKts(type, AircraftCategorization.Categorize(type)));
        return (kias < floor) ? $"{lead} limits the speed to {kias} KIAS, below the {type}'s minimum departure speed of {floor} KIAS" : null;
    }

    private static int? KiasOf(IReadOnlyDictionary<string, JsonElement> note) =>
        (note.TryGetValue("speed_max_kias", out JsonElement kias) && (kias.ValueKind == JsonValueKind.Number)) ? kias.GetInt32() : null;

    private static string? UntilOf(IReadOnlyDictionary<string, JsonElement> note) =>
        (note.TryGetValue("until", out JsonElement until) && (until.ValueKind == JsonValueKind.String)) ? until.GetString() : null;

    /// <summary>The note's typed end, by the first reading its <c>until</c> fits; null when none fits.</summary>
    private static OdpSpeedLimitNote? ReadUntil(int kias, string? until)
    {
        if (until is null)
        {
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.ProcedureEnd, null, null, null);
        }

        string text = until.Trim();
        if (InHoldText().IsMatch(text))
        {
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.InHold, null, null, until);
        }

        if (AltitudeText().Match(text) is { Success: true } altitude)
        {
            int feet = int.Parse(altitude.Groups[2].Value.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.Altitude, feet, null, until);
        }

        return ReadEvent(kias, text, until);
    }

    /// <summary>The note's end when it is no altitude and no hold (<see cref="ReadUntil"/>).</summary>
    private static OdpSpeedLimitNote? ReadEvent(int kias, string text, string until)
    {
        if (OnCourseText().IsMatch(text))
        {
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.ProcedureEnd, null, null, until);
        }

        if (EstablishedText().IsMatch(text))
        {
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.Established, null, null, until);
        }

        if (FieldCrossingText().IsMatch(text))
        {
            return new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.FieldCrossing, null, null, until);
        }

        Match fix = PassingFixText().Match(text);
        return fix.Success ? new OdpSpeedLimitNote(kias, OdpSpeedLimitUntil.PassingFix, null, fix.Groups[2].Value.ToUpperInvariant(), until) : null;
    }

    /// <summary>
    /// The leg an "established" limit ends on (the last leg with a published speed, or the leg after it when that is a VI or CI intercept of a
    /// named radial or course) or a "passing" limit runs through (the first
    /// leg ending at its fix, else the last with a published speed); null for any other note, or when the legs give neither.
    /// </summary>
    private static int? AnchorOf(OdpSpeedLimitNote note, IReadOnlyList<OdpLegEntry> legs) =>
        note.Until switch
        {
            OdpSpeedLimitUntil.Established => PastTheIntercept(note, legs, LastLimited(legs)),
            OdpSpeedLimitUntil.PassingFix => FirstAtFix(legs, note.Fix) ?? LastLimited(legs),
            _ => null,
        };

    /// <summary>
    /// The leg after <paramref name="anchor"/> when the anchor is a VI or CI leg and the limit ends established on the course or
    /// radial it intercepts (the course leg after it); the anchor itself otherwise, a turn's completion included.
    /// </summary>
    private static int? PastTheIntercept(OdpSpeedLimitNote note, IReadOnlyList<OdpLegEntry> legs, int? anchor) =>
        ((anchor is { } a) && ((a + 1) < legs.Count) && (legs[a].Type is "VI" or "CI") && CourseText().IsMatch(note.Text ?? "")) ? a + 1 : anchor;

    /// <summary>
    /// For an "established" limit that names a navaid's radial ("until established on JOH R-336"), the first leg ending at that
    /// navaid or flown from it; null for any other note, or when no leg does.
    /// </summary>
    private static int? RadialLeg(OdpSpeedLimitNote note, IReadOnlyList<OdpLegEntry> legs)
    {
        Match radial = RadialNavaidText().Match(note.Text ?? "");
        if ((note.Until != OdpSpeedLimitUntil.Established) || (!radial.Success))
        {
            return null;
        }

        string navaid = radial.Groups[1].Value;
        return Enumerable.Range(0, legs.Count).Where(i => FliesFrom(legs[i], navaid)).Select(i => (int?)i).FirstOrDefault();
    }

    private static bool FliesFrom(OdpLegEntry leg, string navaid) =>
        string.Equals(leg.Fix?.Ident, navaid, StringComparison.OrdinalIgnoreCase)
        || string.Equals(leg.Navaid, navaid, StringComparison.OrdinalIgnoreCase);

    private static int? LastLimited(IReadOnlyList<OdpLegEntry> legs) =>
        Enumerable.Range(0, legs.Count).Where(i => legs[i].SpeedMaxKias is not null).Select(i => (int?)i).LastOrDefault();

    private static int? FirstAtFix(IReadOnlyList<OdpLegEntry> legs, string? fix) =>
        Enumerable.Range(0, legs.Count).Where(i => EndsAt(legs[i], fix)).Select(i => (int?)i).FirstOrDefault();

    /// <summary>Whether the leg's fix (an FM leg's navaid) is <paramref name="fix"/>.</summary>
    private static bool EndsAt(OdpLegEntry leg, string? fix)
    {
        string? at = leg.Fix?.Ident ?? (string.Equals(leg.Type, "FM", StringComparison.OrdinalIgnoreCase) ? leg.Navaid : null);
        return (fix is not null) && string.Equals(at, fix, StringComparison.OrdinalIgnoreCase);
    }

    private static void Apply(ProcedureSpeedLimit?[] limits, OdpSpeedLimitNote note, IReadOnlyList<OdpLegEntry> legs, int anchor)
    {
        for (int i = 0; i < limits.Length; i++)
        {
            limits[i] = Lower(limits[i], LegLimit(note, legs[i], i, anchor));
        }
    }

    /// <summary>The note's limit on leg <paramref name="index"/> of a path whose anchor (<see cref="AnchorOf"/>) is given.</summary>
    private static ProcedureSpeedLimit? LegLimit(OdpSpeedLimitNote note, OdpLegEntry leg, int index, int anchor) =>
        note.Until switch
        {
            OdpSpeedLimitUntil.ProcedureEnd => new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.LegEnd, null),
            OdpSpeedLimitUntil.Altitude => new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.Altitude, note.AltitudeFt),
            OdpSpeedLimitUntil.InHold => IsHold(leg) ? new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.InHold, null) : null,
            OdpSpeedLimitUntil.Established or OdpSpeedLimitUntil.PassingFix => UpToAnchor(note, index, anchor),
            _ => null,
        };

    /// <summary>An "established" or "passing" limit: to the end of each leg before the anchor, and on the anchor itself.</summary>
    private static ProcedureSpeedLimit? UpToAnchor(OdpSpeedLimitNote note, int index, int anchor)
    {
        if ((index == anchor) && (note.Until == OdpSpeedLimitUntil.Established))
        {
            return new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.Established, null);
        }

        return (index <= anchor) ? new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.LegEnd, null) : null;
    }

    /// <summary>The note's limit on a VCOA's climb over the airport: none for an in-hold limit, else to the end of the climb.</summary>
    private static ProcedureSpeedLimit? ClimbLimit(OdpSpeedLimitNote note) =>
        note.Until switch
        {
            OdpSpeedLimitUntil.Altitude => new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.Altitude, note.AltitudeFt),
            OdpSpeedLimitUntil.InHold => null,
            _ => new ProcedureSpeedLimit(note.MaxKias, ProcedureSpeedLimitEnd.LegEnd, null),
        };

    private static bool IsHold(OdpLegEntry leg) => string.Equals(leg.Type, "HA", StringComparison.OrdinalIgnoreCase);

    /// <summary>The lower of two limits; the first when they are equal, and the other when either is null.</summary>
    private static ProcedureSpeedLimit? Lower(ProcedureSpeedLimit? a, ProcedureSpeedLimit? b)
    {
        if ((a is null) || (b is null))
        {
            return a ?? b;
        }

        return (b.MaxKias < a.MaxKias) ? b : a;
    }
}

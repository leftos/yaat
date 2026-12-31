using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Authoring.Gates;

/// <summary>The outcome of one airline code typed into a gate area.</summary>
/// <param name="Code">The code to add, upper-cased; null when refused, a duplicate or blank.</param>
/// <param name="Refusal">Why the code is refused, or null.</param>
/// <param name="Notes">The warnings and information lines an accepted code shows, in order.</param>
public sealed record AirlineCodeCheck(string? Code, string? Refusal, IReadOnlyList<string> Notes)
{
    /// <summary>Gets whether the code is added.</summary>
    public bool Accepted => Code is not null;
}

/// <summary>What a stand edit of a gate area does.</summary>
public enum StandEditOutcome
{
    /// <summary>The stand is added to, or taken out of, the area's stands.</summary>
    Allowed,

    /// <summary>Nothing changes: a pattern of the area already covers the stand being added.</summary>
    NoOp,

    /// <summary>The edit is refused; the message says why.</summary>
    Refused,
}

/// <summary>The outcome of one stand edit of a gate area.</summary>
/// <param name="Outcome">What the edit does.</param>
/// <param name="Message">Why it is refused, or null.</param>
public sealed record StandEditCheck(StandEditOutcome Outcome, string? Message);

/// <summary>
/// The Airport Editor's gate-area rules and texts, without state: airline code entry, the size warnings, overlap and
/// no-match warnings, and the stand and name refusals. Stands are resolved with <see cref="ArrivalExitSide.AllAreaStands"/>,
/// the sim's own matcher; stand counts are by layout node.
/// </summary>
public static class GateAreaRules
{
    /// <summary>The size control's label.</summary>
    public const string SizeLabel = "Largest Airplane Design Group (by wingspan)";

    /// <summary>The size picker's default, which writes no <c>maxAdg</c>.</summary>
    public const string EstimateOption = "Not set: YAAT estimates it from the stand spacing";

    /// <summary>An area with no airline listed.</summary>
    public const string AnyAirline = "Any airline (untagged)";

    /// <summary>The fixed hint under the airline field.</summary>
    public const string RegionalHint = "Regional flights match by their own code: a United Express gate also needs SKW, RPA and the like.";

    /// <summary>The information line when ADG VI is chosen.</summary>
    public const string ViInfo = "Only an area marked ADG VI takes aircraft with a wingspan of 262 ft or more.";

    /// <summary>The information line when the first airline is added.</summary>
    public const string ExclusiveInfo =
        "Tagged areas are kept for the listed airlines: other airlines and general-aviation callsigns will not be assigned here.";

    /// <summary>The chip text of a stand the area names that the layout does not hold.</summary>
    public const string NotInLayout = "not on this map";

    /// <summary>The refusal of an empty area name.</summary>
    public const string EmptyNameRefusal = "An area needs a name.";

    private static readonly ILogger Log = SimLog.CreateLogger("GateAreaRules");

    /// <summary>
    /// One airline code typed into an area: trimmed and upper-cased; two letters is refused as IATA, anything but three
    /// ASCII letters as a bad format; a code already listed is dropped silently; a code neither airline file knows is
    /// warned about and accepted; a known code YAAT's airline data has not serving the airport gets an information line.
    /// The first code of an untagged area adds <see cref="ExclusiveInfo"/>.
    /// </summary>
    /// <param name="text">The text typed.</param>
    /// <param name="current">The area's airline codes so far.</param>
    /// <param name="airportId">The map's airport, FAA or ICAO, or null.</param>
    /// <returns>The outcome.</returns>
    public static AirlineCodeCheck CheckAirline(string? text, IReadOnlyList<string> current, string? airportId)
    {
        ArgumentNullException.ThrowIfNull(current);
        string code = (text ?? "").Trim().ToUpperInvariant();
        if ((code.Length == 0) || current.Contains(code, StringComparer.OrdinalIgnoreCase))
        {
            return new AirlineCodeCheck(null, null, []);
        }

        if (FormatRefusal(code) is { } refusal)
        {
            return new AirlineCodeCheck(null, refusal, []);
        }

        var notes = new List<string>();
        string? note = IsKnownAirline(code) ? NotServedInfo(code, airportId) : UnknownCodeWarning(code);
        if (note is not null)
        {
            notes.Add(note);
        }

        if (current.Count == 0)
        {
            notes.Add(ExclusiveInfo);
        }

        return new AirlineCodeCheck(code, null, notes);
    }

    private static string? FormatRefusal(string code)
    {
        if ((code.Length == 2) && code.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)))
        {
            return IataRefusal(code);
        }

        return ((code.Length != 3) || !code.All(char.IsAsciiLetterUpper)) ? BadFormatRefusal(code) : null;
    }

    /// <summary>The refusal of a two-letter code.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The text.</returns>
    public static string IataRefusal(string code) =>
        $"\"{code}\" looks like an IATA two-letter code. Use the ICAO three-letter code (for example UAL).";

    /// <summary>The refusal of a code that is not three letters.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The text.</returns>
    public static string BadFormatRefusal(string code) => $"\"{code}\" is not a three-letter ICAO airline code.";

    /// <summary>The warning for a code no airline file knows.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The text.</returns>
    public static string UnknownCodeWarning(string code) =>
        $"\"{code}\" is not a known ICAO airline code. It will still match callsigns starting with {code}.";

    /// <summary>
    /// The information line for a known code YAAT's airline data has not serving the airport; null when it serves it or the
    /// data holds nothing for the airport.
    /// </summary>
    /// <param name="code">The code, upper-cased.</param>
    /// <param name="airportId">The airport, or null.</param>
    /// <returns>The text, or null.</returns>
    public static string? NotServedInfo(string code, string? airportId)
    {
        if (
            string.IsNullOrWhiteSpace(airportId)
            || !AirportAirlines.TryGetAirlinesForAirport(airportId, out IReadOnlyList<AirportAirlineEntry>? served)
            || served.Any(e => string.Equals(e.Icao, code, StringComparison.OrdinalIgnoreCase))
        )
        {
            return null;
        }

        string named = AirlineDirectory.TryGetName(code, out string? known) ? $"{known} ({code})" : code;
        return $"{named} is not among the airlines that serve {airportId.Trim().ToUpperInvariant()} in YAAT's airline data.";
    }

    /// <summary>
    /// The size lines for a declared group: the above-estimate warning, the above-ceiling warning and the ADG VI line, each
    /// when it applies; none for the estimate (null).
    /// </summary>
    /// <param name="declared">The declared group, or null for the estimate.</param>
    /// <param name="fit">The area's stand estimates (<see cref="GateAreaFit.ForArea"/>).</param>
    /// <param name="ceiling">The airport's group (<see cref="GateAreaFit.AirportCeiling"/>).</param>
    /// <returns>The lines, in that order.</returns>
    public static IReadOnlyList<string> SizeNotes(AirplaneDesignGroup? declared, GateAreaFitResult fit, AirplaneDesignGroup ceiling)
    {
        ArgumentNullException.ThrowIfNull(fit);
        if (declared is not { } group)
        {
            return [];
        }

        var notes = new List<string>();
        AirplaneDesignGroup measured = (group < ceiling) ? group : ceiling;
        if (AboveEstimateWarning(group, measured, fit) is { } above)
        {
            notes.Add(above);
        }

        if (group > ceiling)
        {
            notes.Add(AboveCeilingWarning(group, ceiling));
        }

        if (group == AirplaneDesignGroup.VI)
        {
            notes.Add(ViInfo);
        }

        return notes;
    }

    /// <summary>
    /// The warning for a declared group above some stands' estimates, or null when none is below it. The stands are counted
    /// against the lower of the declared group and the airport's, since every estimate is capped at the airport's group.
    /// </summary>
    /// <param name="declared">The declared group, which the text names.</param>
    /// <param name="measured">The group the stands' estimates are counted against.</param>
    /// <param name="fit">The area's stand estimates.</param>
    /// <returns>The text, or null.</returns>
    public static string? AboveEstimateWarning(AirplaneDesignGroup declared, AirplaneDesignGroup measured, GateAreaFitResult fit)
    {
        ArgumentNullException.ThrowIfNull(fit);
        int below = fit.CountBelow(measured);
        if ((below == 0) || (fit.Tightest is not { } tightest))
        {
            return null;
        }

        return $"ADG {declared} is larger than stand spacing suggests for {below} of {fit.Stands.Count} stands "
            + $"(tightest: {tightest.Name}, about ADG {tightest.About}). Every stand in this area will take ADG {declared} aircraft. "
            + $"Keep it only if the airport's gate chart says these stands take ADG {declared}; otherwise split the area.";
    }

    /// <summary>The warning for a declared group above the airport's own.</summary>
    /// <param name="declared">The declared group.</param>
    /// <param name="ceiling">The airport's group.</param>
    /// <returns>The text.</returns>
    public static string AboveCeilingWarning(AirplaneDesignGroup declared, AirplaneDesignGroup ceiling) =>
        $"ADG {declared} is larger than this airport's design group (ADG {ceiling}, from its widest runway). "
        + "Aircraft that size are unlikely to operate here.";

    /// <summary>
    /// One warning per earlier area that takes some of this area's stands first: the first area covering a stand wins, so
    /// each stand is counted under the first of <paramref name="earlier"/> covering it. Entries the loader skips are ignored.
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <param name="file">The file the area is in; an earlier area of another file is named with its file.</param>
    /// <param name="earlier">The areas before this one in match order: the other files' areas, then the target file's before it.</param>
    /// <param name="area">The area, as it would be written (<see cref="ParkingAreaState.ToAlias"/>).</param>
    /// <returns>The warnings, in the earlier areas' order.</returns>
    public static IReadOnlyList<string> OverlapWarnings(
        AirportGroundLayout layout,
        string? file,
        IReadOnlyList<SidecarParkingArea> earlier,
        ParkingAreaAlias area
    )
    {
        ArgumentNullException.ThrowIfNull(earlier);
        List<SidecarParkingArea> live = [.. earlier.Where(a => a.Alias is not null)];
        var firstArea = new Dictionary<GroundNode, int>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<(ParkingAreaAlias Alias, List<(GroundNode Node, string Name, string Area)> Stands)> covered = ArrivalExitSide.AllAreaStands(
            layout,
            [.. live.Select(a => a.Alias!)]
        );
        for (int i = 0; i < covered.Count; i++)
        {
            foreach ((GroundNode node, _, _) in covered[i].Stands)
            {
                firstArea.TryAdd(node, i);
            }
        }

        int[] counts = new int[live.Count];
        foreach ((GroundNode node, _, _) in ArrivalExitSide.AllAreaStands(layout, [area])[0].Stands)
        {
            if (firstArea.TryGetValue(node, out int i))
            {
                counts[i]++;
            }
        }

        var warnings = new List<string>();
        for (int i = 0; i < live.Count; i++)
        {
            if (counts[i] > 0)
            {
                string? otherFile = string.Equals(live[i].File, file, StringComparison.Ordinal) ? null : live[i].File;
                warnings.Add(file is null ? OverlapWarning(counts[i], live[i].Area) : OverlapWarning(counts[i], live[i].Area, otherFile));
            }
        }

        if ((warnings.Count > 0) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.AreaOverlapWarnings(layout.AirportId, area.Area, warnings.Count);
        }

        return warnings;
    }

    /// <summary>The warning for stands an earlier area takes first, when no file names where the areas come from.</summary>
    /// <param name="count">How many of this area's stands it takes.</param>
    /// <param name="other">The earlier area.</param>
    /// <returns>The text.</returns>
    public static string OverlapWarning(int count, string other) => TakenFirstText(count, other, null);

    /// <summary>The warning for stands an earlier area takes first.</summary>
    /// <param name="count">How many of this area's stands it takes.</param>
    /// <param name="other">The earlier area.</param>
    /// <param name="otherFile">The earlier area's file when it is another of the airport's files, or null for the same file.</param>
    /// <returns>The text.</returns>
    public static string OverlapWarning(int count, string other, string? otherFile) => TakenFirstText(count, other, otherFile);

    private static string TakenFirstText(int count, string other, string? otherFile)
    {
        (string verb, string pronoun) = (count == 1) ? ("is", "it") : ("are", "them");
        string where = (otherFile is null) ? "" : $" in {otherFile}";
        return $"{count} of this area's stands {verb} already in area \"{other}\"{where}, which comes first; "
            + $"this area's airlines and size will not apply to {pronoun}.";
    }

    /// <summary>The refusal of an area write when the file's entries cannot be paired with what the loader reads from it.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The text.</returns>
    public static string LoaderMismatchRefusal(string file) =>
        $"YAAT could not match every gate area in {file} to an entry of the file, so no gate area was written. "
        + "Check its parkingAreas entries by hand.";

    /// <summary>One warning per stand pattern (<c>*</c> or <c>{n}</c>) of the area that covers no stand in the layout.</summary>
    /// <param name="layout">The layout.</param>
    /// <param name="area">The area.</param>
    /// <returns>The warnings, in the stands' order.</returns>
    public static IReadOnlyList<string> NoMatchWarnings(AirportGroundLayout layout, ParkingAreaState area)
    {
        ArgumentNullException.ThrowIfNull(area);
        var warnings = new List<string>();
        foreach (string pattern in area.Stands.Where(SidecarParkingArea.IsPattern))
        {
            if (Covering(layout, area, pattern).Count == 0)
            {
                warnings.Add(NoMatchWarning(pattern.Trim()));
            }
        }

        return warnings;
    }

    /// <summary>The warning for a stand pattern that covers no stand in the layout.</summary>
    /// <param name="pattern">The pattern.</param>
    /// <returns>The text.</returns>
    public static string NoMatchWarning(string pattern) => $"\"{pattern}\" matches no stand on this map.";

    /// <summary>
    /// What adding a stand to, or taking it out of, the area does: refused for an area with <c>{n}</c>; for a stand a
    /// <c>*</c> pattern of the area covers, a no-op to add and refused to take out; refused to add a stand whose name the
    /// sidecar would read as a pattern; otherwise allowed. A <c>nonGateParking</c> stand is the caller's
    /// (<see cref="NonGateRefusal"/>).
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <param name="area">The area as shown.</param>
    /// <param name="stand">The stand.</param>
    /// <param name="add">True to add, false to take out.</param>
    /// <returns>The outcome.</returns>
    public static StandEditCheck CheckStandEdit(AirportGroundLayout layout, ParkingAreaState area, GroundNode stand, bool add)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(stand);
        string name = stand.Name?.Trim() ?? "";
        if (area.UsesNumber)
        {
            return new StandEditCheck(StandEditOutcome.Refused, NumberAreaRefusal(area.Name));
        }

        if (
            area.Stands.Where(s => s.Contains('*')).FirstOrDefault(p => Covering(layout, area, p).Any(s => ReferenceEquals(s.Node, stand))) is
            { } pattern
        )
        {
            return add
                ? new StandEditCheck(StandEditOutcome.NoOp, null)
                : new StandEditCheck(StandEditOutcome.Refused, PatternRefusal(name, pattern.Trim()));
        }

        if (add && (name.IndexOfAny(['*', '{', '}']) >= 0))
        {
            return new StandEditCheck(StandEditOutcome.Refused, PatternNameRefusal(name));
        }

        return new StandEditCheck(StandEditOutcome.Allowed, null);
    }

    /// <summary>The refusal of taking out a stand a pattern covers.</summary>
    /// <param name="stand">The stand.</param>
    /// <param name="pattern">The pattern.</param>
    /// <returns>The text.</returns>
    public static string PatternRefusal(string stand, string pattern) =>
        $"{stand} is covered by the pattern \"{pattern}\"; edit it in the sidecar file.";

    /// <summary>The refusal of a stand edit in an area with <c>{n}</c>.</summary>
    /// <param name="area">The area.</param>
    /// <returns>The text.</returns>
    public static string NumberAreaRefusal(string area) => $"Stands of \"{area}\" follow its {{n}} pattern; edit them in the sidecar file.";

    /// <summary>The refusal of tagging a stand whose name holds <c>*</c>, <c>{</c> or <c>}</c>.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>The text.</returns>
    public static string PatternNameRefusal(string stand) => $"{stand} cannot be tagged: the sidecar would read its name as a stand pattern.";

    /// <summary>The refusal of tagging a stand the airport lists under <c>nonGateParking</c>.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>The text.</returns>
    public static string NonGateRefusal(string stand) =>
        $"{stand} is marked as not a gate (nonGateParking in the sidecar), so arrivals never park there and it can't be tagged.";

    /// <summary>The refusal of tagging a stand flagged as a helipad.</summary>
    /// <param name="stand">The stand.</param>
    /// <returns>The text.</returns>
    public static string HelipadRefusal(string stand) => $"{stand} is flagged as a helipad, so it is never arrival parking and cannot be tagged.";

    /// <summary>The refusal of a new or renamed area named as an entry the loader skips.</summary>
    /// <param name="file">The file holding the entry.</param>
    /// <param name="area">The entry's area.</param>
    /// <returns>The text.</returns>
    public static string InvalidEntryRefusal(string file, string area) =>
        $"{file} already has an invalid entry named \"{area}\"; fix it by hand first.";

    /// <summary>The refusal of a new or renamed area named as another area.</summary>
    /// <param name="area">The other area.</param>
    /// <param name="file">The file holding it, or null when unknown.</param>
    /// <returns>The text.</returns>
    public static string AreaExistsRefusal(string area, string? file) =>
        file is null ? $"An area named \"{area}\" already exists." : $"An area named \"{area}\" already exists in {file}.";

    /// <summary>
    /// Why a new or renamed area's name is refused, or null: empty, or naming (by <see cref="ParkingAreaState.Compact"/>)
    /// an entry the loader skips, or another area of any of the airport's files.
    /// </summary>
    /// <param name="name">The name typed.</param>
    /// <param name="self">The area being renamed, or null for a new area.</param>
    /// <param name="areas">Every area of the airport: the target file's, the other files', and any pending new ones.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? CheckAreaName(string? name, SidecarParkingArea? self, IEnumerable<SidecarParkingArea> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        string key = ParkingAreaState.Compact(name);
        if (key.Length == 0)
        {
            return EmptyNameRefusal;
        }

        foreach (SidecarParkingArea area in areas)
        {
            if (ReferenceEquals(area, self) || (ParkingAreaState.Compact(area.Area) != key))
            {
                continue;
            }

            return area.Skipped ? InvalidEntryRefusal(area.File ?? "The sidecar", area.Area) : AreaExistsRefusal(area.Area, area.File);
        }

        return null;
    }

    /// <summary>The name "New area" gives: "Area {n}" with the smallest n whose compacted name no area of the airport has.</summary>
    /// <param name="areas">Every area of the airport, skipped entries included.</param>
    /// <returns>The name.</returns>
    public static string NewAreaName(IEnumerable<SidecarParkingArea> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        var used = new HashSet<string>(areas.Select(a => ParkingAreaState.Compact(a.Area)), StringComparer.Ordinal);
        int n = 1;
        while (used.Contains($"AREA{n}"))
        {
            n++;
        }

        return $"Area {n}";
    }

    /// <summary>How an area of another of the airport's files is listed.</summary>
    /// <param name="area">The area.</param>
    /// <param name="file">Its file.</param>
    /// <returns>"{area} (in {file})".</returns>
    public static string OtherFileLabel(string area, string file) => $"{area} (in {file})";

    private static bool IsKnownAirline(string code) =>
        AirlineDirectory.Contains(code) || AirlineFleets.AllAirlineIcaos().Contains(code, StringComparer.OrdinalIgnoreCase);

    // The stands one of the area's patterns covers, through the sim's matcher.
    private static List<(GroundNode Node, string Name, string Area)> Covering(AirportGroundLayout layout, ParkingAreaState area, string pattern)
    {
        var alias = new ParkingAreaAlias(ParkingAreaState.Compact(area.Name), [pattern.Trim().ToUpperInvariant()], null);
        return ArrivalExitSide.AllAreaStands(layout, [alias])[0].Stands;
    }
}

internal static partial class GateAreaRulesLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Airport} area {Area}: {Count} overlap warnings")]
    internal static partial void AreaOverlapWarnings(this ILogger logger, string airport, string area, int count);
}

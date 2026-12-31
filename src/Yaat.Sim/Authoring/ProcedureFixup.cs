using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

/// <summary>
/// Finds the SIDs and STARs a scenario names that the loaded navigation data has out of date at the filed airport, classes
/// each finding, and rewrites the ones the author accepts. A SID is judged against the departure's SIDs and a STAR against
/// the destination's STARs (current cycle plus committed ARTCC fragments); a name is out of date when its exact id is not
/// published there while a procedure with the same base name is.
/// </summary>
public static partial class ProcedureFixup
{
    private static readonly ILogger Log = SimLog.CreateLogger("ProcedureFixup");

    /// <summary>The refusal of an analysis with no navigation data.</summary>
    public const string NoNavigationData = "Navdata is not loaded, so no procedure can be checked.";

    /// <summary>Lists every out-of-date SID and STAR the scenario's aircraft name, with what to do about each.</summary>
    /// <param name="scenario">The scenario to read; not changed.</param>
    /// <param name="navigation">The loaded navigation data (callers pass <see cref="NavigationDatabase.InstanceOrNull"/>).</param>
    /// <returns>The rows, or a refusal with no rows when <paramref name="navigation"/> is null.</returns>
    public static ProcedureFixupPlan Analyze(Scenario scenario, NavigationDatabase? navigation)
    {
        if (navigation is null)
        {
            Log.ProcedureFixupOfScenarioRefusedNo(scenario.Id);
            return new ProcedureFixupPlan([], NoNavigationData);
        }

        var rows = new List<ProcedureFixupRow>();
        foreach (ScenarioAircraft aircraft in scenario.Aircraft)
        {
            AnalyzeText(new FieldScan(aircraft, ProcedureFixupField.Route, RouteTokens.Split(aircraft.FlightPlan?.Route), 0, null), navigation, rows);
            AnalyzeText(
                new FieldScan(aircraft, ProcedureFixupField.NavigationPath, RouteTokens.Split(aircraft.StartingConditions.NavigationPath), 0, null),
                navigation,
                rows
            );
            AnalyzePresets(aircraft, navigation, rows);
        }

        AnalyzeTriggers(scenario, navigation, rows);

        Log.ProcedureFixupOfScenarioRows(scenario.Id, rows.Count);
        return new ProcedureFixupPlan(WithOccurrences(rows), null);
    }

    // Each rename row carries every token index of its name that Analyze classed as the same procedure kind in the same
    // field, so applying any one of them rewrites all of them and none of another kind.
    private static List<ProcedureFixupRow> WithOccurrences(List<ProcedureFixupRow> rows)
    {
        ILookup<(string, ProcedureFixupField, int, string, ProcedureFixupKind), int> occurrences = rows.Where(IsRename)
            .ToLookup(r => (r.AircraftId, r.Field, r.ItemIndex, r.Old.ToUpperInvariant(), r.Kind), r => r.TokenIndex);
        return
        [
            .. rows.Select(r =>
                IsRename(r)
                    ? r with
                    {
                        Occurrences = [.. occurrences[(r.AircraftId, r.Field, r.ItemIndex, r.Old.ToUpperInvariant(), r.Kind)].Distinct().Order()],
                    }
                    : r
            ),
        ];
    }

    private static bool IsRename(ProcedureFixupRow row) => row.IsRewrite && !row.IsSubstitution;

    private static void AnalyzeText(FieldScan scan, NavigationDatabase nav, List<ProcedureFixupRow> rows)
    {
        for (int i = 0; i < scan.Tokens.Count; i++)
        {
            string name = Head(scan.Tokens[i]);
            if (IsVersionedName(name, nav))
            {
                rows.AddRange(AnalyzeToken(scan, i, name, nav));
            }
        }
    }

    private static IEnumerable<ProcedureFixupRow> AnalyzeToken(FieldScan scan, int index, string name, NavigationDatabase nav)
    {
        PublishedSet[] sets = PublishedSets(scan, index, nav);
        if (sets.SelectMany(set => set.Procedures).FirstOrDefault(p => SameName(p.Id, name)) is { } exact)
        {
            ProcedureFixupRow template = Base(scan, index, name, exact.Kind, exact.Airport);
            return SuffixRows(template, RouteTokens.SplitDotted(scan.Tokens[index]).Rest, exact);
        }

        foreach (PublishedSet set in sets)
        {
            Procedure[] versions = [.. set.Procedures.Where(p => SameBase(p.Id, name))];
            if (versions.Length > 0)
            {
                return VersionRows(scan, index, set, versions, nav);
            }
        }

        return Unpublished(scan, index, name, sets, nav);
    }

    // The filed airport's procedures in the order the token's place suggests: the last token is tried as a STAR first.
    private static PublishedSet[] PublishedSets(FieldScan scan, int index, NavigationDatabase nav)
    {
        ProcedureFixupKind[] order =
            index == (scan.Tokens.Count - 1) ? [ProcedureFixupKind.Star, ProcedureFixupKind.Sid] : [ProcedureFixupKind.Sid, ProcedureFixupKind.Star];
        return [.. order.Select(kind => new PublishedSet(kind, scan.AirportFor(kind), Published(nav, kind, scan.AirportFor(kind))))];
    }

    private static List<ProcedureFixupRow> VersionRows(FieldScan scan, int index, PublishedSet set, Procedure[] versions, NavigationDatabase nav)
    {
        string name = Head(scan.Tokens[index]);
        return OnlyVersion(versions) is { } current
            ? Renamed(scan, index, name, current, nav)
            : [Uncertain(Base(scan, index, name, set.Kind, set.Airport), versions)];
    }

    // The one current-cycle version of the base name at the filed airport, or null when the only version comes from an ARTCC
    // fragment or the airport carries several: those are the author's choice, never picked by id order.
    private static Procedure? OnlyVersion(Procedure[] versions) => ((versions.Length == 1) && !versions[0].FromFragment) ? versions[0] : null;

    private static ProcedureFixupRow Uncertain(ProcedureFixupRow template, Procedure[] versions)
    {
        string[] ids = Sorted(versions.Select(p => p.Id));
        string reason =
            versions.Length == 1
                ? $"{Label(template.Kind)} {template.Old}: {ids[0]} at {template.Airport} "
                    + "comes only from an ARTCC's own procedure file; choose by hand"
                : $"{Label(template.Kind)} {template.Old}: {template.Airport} publishes {string.Join(", ", ids)}; choose by hand";
        return template with { Reason = reason, Candidates = ids };
    }

    private static IEnumerable<ProcedureFixupRow> Unpublished(FieldScan scan, int index, string name, PublishedSet[] sets, NavigationDatabase nav)
    {
        foreach (PublishedSet set in sets)
        {
            string? elsewhere = set.Kind == ProcedureFixupKind.Sid ? nav.ResolveSidId(name) : nav.ResolveStarId(name);
            if ((elsewhere is not null) && SameName(elsewhere, name))
            {
                return NotPublished(scan, index, name, set, nav);
            }
        }

        return Retired(scan, index, name, sets, nav);
    }

    // The exact name is published, but not at the filed airport: refused, unless the airport is absent from the data.
    private static IEnumerable<ProcedureFixupRow> NotPublished(FieldScan scan, int index, string name, PublishedSet set, NavigationDatabase nav)
    {
        if ((set.Procedures.Count == 0) && !InData(set.Airport, nav))
        {
            return [];
        }

        string reason = $"{Label(set.Kind)} {name} is not published at {set.Airport}";
        return [Base(scan, index, name, set.Kind, set.Airport) with { Action = ProcedureFixupAction.Refuse, Reason = reason }];
    }

    private static IEnumerable<ProcedureFixupRow> Retired(FieldScan scan, int index, string name, PublishedSet[] sets, NavigationDatabase nav)
    {
        ProcedureFixupKind? kind = SlotKind(scan.Tokens.Count, index);
        PublishedSet? set = sets.FirstOrDefault(s => s.Kind == kind);
        if ((nav.GetFixPosition(name) is not null) || (set is null))
        {
            return [];
        }

        if (set.Procedures.Count == 0)
        {
            return NotPublished(scan, index, name, set, nav);
        }

        string reason = $"{set.Airport} publishes no version of {Label(set.Kind)} {name} now; choose a procedure by hand";
        return [Base(scan, index, name, set.Kind, set.Airport) with { Reason = reason, Candidates = RetiredCandidates(scan, index, set) }];
    }

    // A token in the procedure slot: the last is a STAR (as in PublishedSets, so a one-token field is a STAR), the first a
    // SID; any other place names no procedure.
    private static ProcedureFixupKind? SlotKind(int count, int index) =>
        index == (count - 1) ? ProcedureFixupKind.Star
        : index == 0 ? ProcedureFixupKind.Sid
        : null;

    // The filed airport's current procedures that reach the route's neighbouring fix (after a SID, before a STAR).
    private static string[] RetiredCandidates(FieldScan scan, int index, PublishedSet set)
    {
        int neighbour = set.Kind == ProcedureFixupKind.Sid ? NextIndex(scan.Tokens, index) : PreviousIndex(scan.Tokens, index);
        if (neighbour < 0)
        {
            return [];
        }

        string neighbourName = Head(scan.Tokens[neighbour]);
        return [.. set.Procedures.Where(p => p.HasFix(neighbourName)).Select(p => p.Id)];
    }

    private static bool InData(string airport, NavigationDatabase nav) =>
        !string.IsNullOrWhiteSpace(airport)
        && ((nav.GetSids(airport).Count > 0) || (nav.GetStars(airport).Count > 0) || (nav.GetApproaches(airport).Count > 0));

    private static List<ProcedureFixupRow> Renamed(FieldScan scan, int index, string name, Procedure current, NavigationDatabase nav)
    {
        ProcedureFixupRow rename = RenameRow(scan, index, name, current);
        string rest = RouteTokens.SplitDotted(scan.Tokens[index]).Rest;
        if ((scan.Field != ProcedureFixupField.NavigationPath) || (current.Kind != ProcedureFixupKind.Star))
        {
            ProcedureFixupRow[] transitions = IsSidTransitionSuffix(current, rest) ? [] : [.. TransitionRows(scan, index, current, nav)];
            return WithExtras(rename, [.. transitions, .. SuffixRows(rename, rest, current)]);
        }

        int previous = PreviousIndex(scan.Tokens, index);
        string? spawnFix = previous >= 0 ? Head(scan.Tokens[previous]) : null;
        return SpawnRows(rename, new SpawnOnStar(spawnFix, previous, scan.Aircraft?.StartingConditions.Altitude, rest), current, nav);
    }

    // A SID token's .TRANS suffix is judged by its suffix row, so the following fix is not checked as well.
    private static bool IsSidTransitionSuffix(Procedure current, string rest) =>
        (current.Kind == ProcedureFixupKind.Sid) && (rest.Length > 0) && (RunwayOf(rest) is null);

    private static ProcedureFixupRow RenameRow(FieldScan scan, int index, string name, Procedure current) =>
        Base(scan, index, name, current.Kind, current.Airport) with
        {
            New = current.Id,
            Action = ProcedureFixupAction.Auto,
            Class = ProcedureFixupClass.RenameOnly,
            Reason = $"{Label(current.Kind)} {name} is now {current.Id} at {current.Airport}",
        };

    private static List<ProcedureFixupRow> WithExtras(ProcedureFixupRow rename, List<ProcedureFixupRow> extras) =>
        [extras.Count == 0 ? rename : rename with { Class = ProcedureFixupClass.RenameWithChange }, .. extras];

    private static IEnumerable<ProcedureFixupRow> TransitionRows(FieldScan scan, int index, Procedure current, NavigationDatabase nav)
    {
        bool isSid = current.Kind == ProcedureFixupKind.Sid;
        int at = isSid ? NextIndex(scan.Tokens, index) : PreviousIndex(scan.Tokens, index);
        if (current.IsRadarVector || (at < 0) || IsOn(Head(scan.Tokens[at]), current, nav))
        {
            return [];
        }

        int beyond = isSid ? NextIndex(scan.Tokens, at) : PreviousIndex(scan.Tokens, at);
        ProcedureFixupRow row = Base(scan, at, Head(scan.Tokens[at]), current.Kind, current.Airport);
        return [SubstitutionOrList(row, beyond >= 0 ? Head(scan.Tokens[beyond]) : null, current, nav)];
    }

    // The fix off the new procedure: SUGGEST its nearest transition when the route element beyond it joins that transition,
    // else LIST the transitions for the author.
    private static ProcedureFixupRow SubstitutionOrList(ProcedureFixupRow row, string? beyondName, Procedure current, NavigationDatabase nav)
    {
        string fix = row.Old;
        string? nearest = ScenarioLoader.FindClosestTransitionFix(fix, current.TransitionList(), nav);
        if ((nearest is not null) && (beyondName is not null) && Connects(nearest, beyondName, nav))
        {
            return row with
            {
                New = nearest,
                Action = ProcedureFixupAction.Suggest,
                Class = ProcedureFixupClass.RenameWithChange,
                IsSubstitution = true,
                Reason = $"{fix} is not on {current.Id}; its nearest transition {nearest} joins {beyondName}",
            };
        }

        string listReason =
            current.Enroute.Count == 0
                ? $"{fix} is not on {current.Id}, which has no en route transitions; rewrite the route by hand"
                : $"{fix} is not on {current.Id}; choose one of its transitions by hand";
        return row with { Reason = listReason, Candidates = [.. current.Enroute.Keys.Order(StringComparer.Ordinal)] };
    }

    private static bool Connects(string transition, string beyondName, NavigationDatabase nav) => nav.AirwayContainsFix(beyondName, transition);

    private static bool IsOn(string fix, Procedure procedure, NavigationDatabase nav) =>
        procedure.HasFix(fix)
        || (
            procedure.Kind == ProcedureFixupKind.Sid
                ? ScenarioLoader.IsFixOnSid(fix, procedure.Id, procedure.Airport, nav)
                : ScenarioLoader.IsFixOnStar(fix, procedure.Id, procedure.Airport, nav)
        );

    private static ProcedureFixupRow Base(FieldScan scan, int index, string old, ProcedureFixupKind kind, string airport) =>
        new()
        {
            AircraftId = scan.Aircraft?.Id ?? "",
            Callsign = scan.Aircraft?.AircraftId ?? "",
            Field = scan.Field,
            ItemIndex = scan.ItemIndex,
            TokenIndex = index,
            Old = old,
            Action = ProcedureFixupAction.List,
            Class = ProcedureFixupClass.Reauthor,
            Kind = kind,
            Reason = "",
            Airport = airport,
        };

    private static IReadOnlyList<Procedure> Published(NavigationDatabase nav, ProcedureFixupKind kind, string airport)
    {
        if (string.IsNullOrWhiteSpace(airport))
        {
            return [];
        }

        return kind == ProcedureFixupKind.Sid
            ?
            [
                .. nav.GetSids(airport).Select(sid => Procedure.Of(sid) with { Airport = airport }),
                .. nav.GetArtccFragmentSids(airport).Select(sid => Procedure.Of(sid) with { Airport = airport, FromFragment = true }),
            ]
            :
            [
                .. nav.GetStars(airport).Select(star => Procedure.Of(star) with { Airport = airport }),
                .. nav.GetArtccFragmentStars(airport).Select(star => Procedure.Of(star) with { Airport = airport, FromFragment = true }),
            ];
    }

    private static bool IsVersionedName(string name, NavigationDatabase nav) =>
        (name.Length > 2) && char.IsLetter(name[0]) && char.IsDigit(name[^1]) && !char.IsDigit(name[^2]) && !nav.IsAirway(name);

    private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SameBase(string procedureId, string name)
    {
        string baseId = NavigationDatabase.StripTrailingDigits(procedureId);
        return (baseId.Length < procedureId.Length) && SameName(baseId, NavigationDatabase.StripTrailingDigits(name));
    }

    private static string Label(ProcedureFixupKind kind) => kind == ProcedureFixupKind.Sid ? "SID" : "STAR";

    private static string Head(string token) => RouteTokens.SplitDotted(token).Head;

    private static bool IsNumeric(string token) => double.TryParse(Head(token), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static int NextIndex(IReadOnlyList<string> tokens, int index)
    {
        for (int i = index + 1; i < tokens.Count; i++)
        {
            if (!IsNumeric(tokens[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static int PreviousIndex(IReadOnlyList<string> tokens, int index)
    {
        for (int i = index - 1; i >= 0; i--)
        {
            if (!IsNumeric(tokens[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private sealed record FieldScan(
        ScenarioAircraft? Aircraft,
        ProcedureFixupField Field,
        IReadOnlyList<string> Tokens,
        int ItemIndex,
        string? Airport
    )
    {
        public string AirportFor(ProcedureFixupKind kind) =>
            Airport ?? (kind == ProcedureFixupKind.Sid ? Aircraft?.FlightPlan?.Departure : Aircraft?.FlightPlan?.Destination) ?? "";
    }

    private sealed record PublishedSet(ProcedureFixupKind Kind, string Airport, IReadOnlyList<Procedure> Procedures);

    private sealed record Procedure(
        ProcedureFixupKind Kind,
        string Airport,
        string Id,
        IReadOnlyList<CifpLeg> CommonLegs,
        IReadOnlyDictionary<string, CifpTransition> Enroute,
        IReadOnlyDictionary<string, CifpTransition> Runway
    )
    {
        public bool IsRadarVector { get; init; }

        public bool FromFragment { get; init; }

        public static Procedure Of(CifpSidProcedure sid) =>
            new(ProcedureFixupKind.Sid, sid.Airport, sid.ProcedureId, sid.CommonLegs, sid.EnrouteTransitions, sid.RunwayTransitions)
            {
                IsRadarVector = sid.RouteKind == ProcedureRouteKind.RadarVector,
            };

        public static Procedure Of(CifpStarProcedure star) =>
            new(ProcedureFixupKind.Star, star.Airport, star.ProcedureId, star.CommonLegs, star.EnrouteTransitions, star.RunwayTransitions);

        public IEnumerable<CifpLeg> AllLegs =>
            CommonLegs.Concat(Enroute.Values.SelectMany(t => t.Legs)).Concat(Runway.Values.SelectMany(t => t.Legs));

        public bool HasFix(string fix) =>
            Enroute.Keys.Contains(fix, StringComparer.OrdinalIgnoreCase) || AllLegs.Any(leg => SameName(leg.FixIdentifier, fix));

        public IReadOnlyList<CifpLeg> PathThrough(string fix)
        {
            CifpTransition? entry = Enroute.Values.FirstOrDefault(t => t.Legs.Any(leg => SameName(leg.FixIdentifier, fix)));
            return entry is null ? CommonLegs : [.. entry.Legs, .. CommonLegs];
        }

        public IReadOnlyList<(string Name, IReadOnlyList<string> Fixes)> TransitionList() =>
            [.. Enroute.Select(t => (t.Key, (IReadOnlyList<string>)[.. t.Value.Legs.Select(leg => leg.FixIdentifier)]))];
    }
}

internal static partial class ProcedureFixupLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Procedure fixup of scenario {ScenarioId} refused: no navigation data")]
    internal static partial void ProcedureFixupOfScenarioRefusedNo(this ILogger logger, string scenarioId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Procedure fixup of scenario {ScenarioId}: {Rows} rows")]
    internal static partial void ProcedureFixupOfScenarioRows(this ILogger logger, string scenarioId, int rows);
}

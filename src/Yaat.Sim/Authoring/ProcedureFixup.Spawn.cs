using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Authoring.Stamping;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Authoring;

public static partial class ProcedureFixup
{
    // ADD {rules} {weight} {engine} {WAYPOINT.STAR[.RUNWAY]}: the spawn route is the fifth token.
    private const int SpawnRouteTokenIndex = 4;

    // A nav path or spawn string that starts the aircraft on the STAR: the spawn fix must stay on it, and the starting
    // altitude is checked against the published restrictions there.
    private static List<ProcedureFixupRow> SpawnRows(ProcedureFixupRow rename, SpawnOnStar spawn, Procedure current, NavigationDatabase nav)
    {
        ProcedureFixupRow[] suffix = SuffixRows(rename, spawn.Rest, current);
        if ((spawn.Fix is not null) && !IsOn(spawn.Fix, current, nav))
        {
            string reason = $"{spawn.Fix} is not on {current.Id}; choose another spawn fix by hand";
            return [rename with { Action = ProcedureFixupAction.List, Class = ProcedureFixupClass.Reauthor, Reason = reason }, .. suffix];
        }

        ProcedureFixupRow[] altitude = AltitudeRow(rename, spawn, current) is { } advisory ? [advisory] : [];
        return WithExtras(rename, [.. suffix, .. altitude]);
    }

    private static ProcedureFixupRow? AltitudeRow(ProcedureFixupRow rename, SpawnOnStar spawn, Procedure current)
    {
        if ((spawn.Fix is not { } fix) || (spawn.Altitude is not { } altitude))
        {
            return null;
        }

        IReadOnlyList<CifpLeg> path = current.PathThrough(fix);
        int at = path.ToList().FindIndex(leg => SameName(leg.FixIdentifier, fix));
        if ((at < 0) || !ConflictsAt(path, at, altitude))
        {
            return null;
        }

        string reason = $"starting altitude {altitude:0} ft conflicts with {current.Id}'s published restriction at or after {fix}; kept as written";
        return rename with
        {
            Old = fix,
            New = null,
            TokenIndex = spawn.FixIndex,
            Action = ProcedureFixupAction.List,
            Class = ProcedureFixupClass.Reauthor,
            Reason = reason,
        };
    }

    // The altitude breaks the restriction at the spawn fix, or is under the floor of the next fix (a STAR never climbs).
    private static bool ConflictsAt(IReadOnlyList<CifpLeg> path, int at, double altitude)
    {
        bool conflictsHere = (path[at].Altitude is { } here) && !Satisfies(altitude, here);
        bool belowNextFloor = (at + 1 < path.Count) && (path[at + 1].Altitude is { } next) && (Floor(next) > altitude);
        return conflictsHere || belowNextFloor;
    }

    private static bool Satisfies(double altitude, CifpAltitudeRestriction restriction) =>
        restriction.Type switch
        {
            CifpAltitudeRestrictionType.At => Math.Abs(altitude - restriction.Altitude1Ft) < 1,
            CifpAltitudeRestrictionType.AtOrAbove => altitude >= restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.AtOrBelow => altitude <= restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.Between => (altitude >= Floor(restriction))
                && (altitude <= Math.Max(restriction.Altitude1Ft, restriction.Altitude2Ft ?? restriction.Altitude1Ft)),
            _ => true,
        };

    private static int Floor(CifpAltitudeRestriction restriction) =>
        restriction.Type switch
        {
            CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrAbove => restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.Between => Math.Min(restriction.Altitude1Ft, restriction.Altitude2Ft ?? restriction.Altitude1Ft),
            _ => int.MinValue,
        };

    private static void AnalyzePresets(ScenarioAircraft aircraft, NavigationDatabase nav, List<ProcedureFixupRow> rows)
    {
        var context = new FixResolutionContext(aircraft.FlightPlan?.Destination, aircraft.FlightPlan?.Departure);
        for (int k = 0; k < aircraft.PresetCommands.Count; k++)
        {
            string command = aircraft.PresetCommands[k].Command;
            ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(command, aircraft.FlightPlan?.Route, ctx: context);
            if (parsed.Value is not { } compound)
            {
                LogSkipped("preset", command, parsed.Reason);
                continue;
            }

            var scan = new FieldScan(aircraft, ProcedureFixupField.Preset, RouteTokens.Split(command), k, null);
            foreach (JoinStarCommand join in compound.Blocks.SelectMany(b => b.Commands).OfType<JoinStarCommand>())
            {
                rows.AddRange(PresetRows(scan, join, nav));
            }
        }
    }

    private static List<ProcedureFixupRow> PresetRows(FieldScan scan, JoinStarCommand join, NavigationDatabase nav)
    {
        int starIndex = SegmentIndex(scan.Tokens, join.StarId);
        string runwayRest = join.RunwayTransition is { } runway ? "." + runway : "";
        if ((starIndex < 0) || (LookupStar(scan, join.StarId, nav) is not { } lookup))
        {
            LogSkippedIf(starIndex < 0, scan, join.StarId);
            return [];
        }

        if (lookup.Current is not { } current)
        {
            return NonRenameRows(scan, starIndex, lookup, runwayRest);
        }

        ProcedureFixupRow rename = RenameRow(scan, starIndex, join.StarId, current);
        List<ProcedureFixupRow> extras = [];
        if ((join.Transition is { } entry) && !IsOn(entry, current, nav))
        {
            extras.AddRange(EntryRows(scan, entry, current));
        }

        if (SuffixRow(rename, runwayRest, current) is { } suffix)
        {
            extras.Add(suffix);
        }

        return WithExtras(rename, extras);
    }

    // The entry fix off the new STAR, kept as written; skipped (and logged) when the parsed fix is not in the command text.
    private static ProcedureFixupRow[] EntryRows(FieldScan scan, string entry, Procedure current)
    {
        int index = SegmentIndex(scan.Tokens, entry);
        LogSkippedIf(index < 0, scan, entry);
        return index < 0
            ? []
            :
            [
                Base(scan, index, entry, ProcedureFixupKind.Star, current.Airport) with
                {
                    Reason = $"entry fix {entry} is not on {current.Id}; kept as written",
                    Candidates = Sorted(current.Enroute.Keys),
                },
            ];
    }

    private static void LogSkippedIf(bool skipped, FieldScan scan, string name)
    {
        if (skipped)
        {
            LogSkipped("preset", RouteTokens.Join(scan.Tokens), $"{name} is not in the command text");
        }
    }

    private static void AnalyzeTriggers(Scenario scenario, NavigationDatabase nav, List<ProcedureFixupRow> rows)
    {
        for (int k = 0; k < scenario.InitializationTriggers.Count; k++)
        {
            if (TryParseOnStarTrigger(scenario.InitializationTriggers[k].Command, out IReadOnlyList<string> tokens, out SpawnRequest? request))
            {
                string airport = request.DestinationAirportId ?? scenario.PrimaryAirportId ?? "";
                rows.AddRange(SpawnStarRows(new FieldScan(null, ProcedureFixupField.Trigger, tokens, k, airport), request, nav));
            }
        }
    }

    // An "ADD ... WAYPOINT.STAR[.RUNWAY]" trigger, parsed by the spawn parser; a parse failure is logged and skipped.
    private static bool TryParseOnStarTrigger(string command, out IReadOnlyList<string> tokens, [NotNullWhen(true)] out SpawnRequest? request)
    {
        tokens = RouteTokens.Split(command);
        request = null;
        if ((tokens.Count <= SpawnRouteTokenIndex) || !SameName(tokens[0], "ADD"))
        {
            return false;
        }

        (request, string? error) = SpawnParser.Parse(string.Join(' ', tokens.Skip(1)));
        if (request is null)
        {
            LogSkipped("trigger", command, error);
            return false;
        }

        return request.PositionType == SpawnPositionType.OnStar;
    }

    private static void LogSkipped(string what, string command, string? error) => Log.ProcedureFixupSkipped(what, command, error);

    private static List<ProcedureFixupRow> SpawnStarRows(FieldScan scan, SpawnRequest request, NavigationDatabase nav)
    {
        string rest = request.StarRunway is { } runway ? "." + runway : "";
        if (LookupStar(scan, request.StarId, nav) is not { } lookup)
        {
            return [];
        }

        if (lookup.Current is not { } current)
        {
            return NonRenameRows(scan, SpawnRouteTokenIndex, lookup, rest);
        }

        ProcedureFixupRow rename = RenameRow(scan, SpawnRouteTokenIndex, request.StarId, current);
        return SpawnRows(rename, new SpawnOnStar(request.StarEntryFix, SpawnRouteTokenIndex, request.StarAltitude, rest), current, nav);
    }

    // The STAR versions a preset or spawn names at the scan's destination; null when the name carries no version.
    private static StarLookup? LookupStar(FieldScan scan, string name, NavigationDatabase nav)
    {
        if (!IsVersionedName(name, nav))
        {
            return null;
        }

        IReadOnlyList<Procedure> stars = Published(nav, ProcedureFixupKind.Star, scan.AirportFor(ProcedureFixupKind.Star));
        Procedure? exact = stars.FirstOrDefault(p => SameName(p.Id, name));
        Procedure[] versions = exact is null ? [.. stars.Where(p => SameBase(p.Id, name))] : [];
        return new StarLookup(name, scan.AirportFor(ProcedureFixupKind.Star), exact, versions);
    }

    // A STAR name that needs no rename: a current one gets only its suffix check, an uncertain version a LIST row.
    private static List<ProcedureFixupRow> NonRenameRows(FieldScan scan, int index, StarLookup lookup, string rest)
    {
        ProcedureFixupRow template = Base(scan, index, lookup.Name, ProcedureFixupKind.Star, lookup.Airport);
        if (lookup.Exact is { } exact)
        {
            return [.. SuffixRows(template, rest, exact)];
        }

        return lookup.Versions.Length == 0 ? [] : [Uncertain(template, lookup.Versions)];
    }

    private static int SegmentIndex(IReadOnlyList<string> tokens, string name)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Split('.').Any(segment => SameName(segment.TrimEnd(',', ';'), name)))
            {
                return i;
            }
        }

        return -1;
    }

    private sealed record SpawnOnStar(string? Fix, int FixIndex, double? Altitude, string Rest);

    private sealed record StarLookup(string Name, string Airport, Procedure? Exact, Procedure[] Versions)
    {
        public Procedure? Current => Exact is null ? OnlyVersion(Versions) : null;
    }
}

internal static partial class ProcedureFixupSpawnLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Procedure fixup skipped {What} {Command}: {Error}")]
    internal static partial void ProcedureFixupSkipped(this ILogger logger, string what, string command, string? error);
}

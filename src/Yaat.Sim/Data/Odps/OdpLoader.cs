using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands.Arguments;

namespace Yaat.Sim.Data.Odps;

/// <summary>
/// Reads the obstacle departure files <c>Data/ARTCCs/{ARTCC}/Odps/{FAAIDENT}.json</c>. <see cref="LoadAll"/> only indexes the file
/// names; <see cref="OdpCatalog"/> parses an airport's file on its first lookup through <see cref="LoadFile"/>.
/// Warn-don't-throw: a bad file or clause adds a warning, which is also logged, and is skipped or marked uncoded; the rest still load.
/// </summary>
public static class OdpLoader
{
    private static readonly ILogger Log = SimLog.CreateLogger("OdpLoader");

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The ARINC 424 path terminators.</summary>
    private static readonly HashSet<string> PathTerminators = new(StringComparer.Ordinal)
    {
        "IF",
        "TF",
        "CF",
        "DF",
        "FA",
        "FC",
        "FD",
        "FM",
        "CA",
        "CD",
        "CI",
        "CR",
        "RF",
        "AF",
        "VA",
        "VD",
        "VI",
        "VM",
        "VR",
        "PI",
        "HA",
        "HF",
        "HM",
    };

    /// <summary>
    /// Indexes every <c>{artccsBaseDir}/{ARTCC}/Odps/*.json</c> by its file name through <paramref name="airportKey"/>,
    /// in the ordinal order of the files' relative paths. A second file for an airport is warned and skipped. A missing directory
    /// gives an empty catalog and no warning.
    /// </summary>
    public static OdpCatalog LoadAll(string artccsBaseDir, Func<string, string> airportKey)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        foreach (string path in OdpFilesInLoadOrder(artccsBaseDir))
        {
            string key = airportKey(FileStem(path));
            if (files.TryGetValue(key, out string? other))
            {
                Warn(warnings, $"{path}: airport {key} is already loaded from {other}, skipped");
                continue;
            }

            files[key] = path;
        }

        return new OdpCatalog(files, warnings, airportKey);
    }

    /// <summary>
    /// The airport ident a file is named for: its name without the extension and without one trailing "_", which the export adds to
    /// an ident that is a reserved Windows device name (<c>NUL_.json</c> is NUL). An FAA ident never ends in "_".
    /// </summary>
    private static string FileStem(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return stem.EndsWith('_') ? stem[..^1] : stem;
    }

    private static IEnumerable<string> OdpFilesInLoadOrder(string artccsBaseDir)
    {
        if (string.IsNullOrEmpty(artccsBaseDir) || !Directory.Exists(artccsBaseDir))
        {
            return [];
        }

        return Directory
            .EnumerateDirectories(artccsBaseDir)
            .Select(artccDir => Path.Combine(artccDir, "Odps"))
            .Where(Directory.Exists)
            .SelectMany(odpsDir => Directory.EnumerateFiles(odpsDir, "*.json"))
            .OrderBy(file => Path.GetRelativePath(artccsBaseDir, file).Replace('\\', '/'), StringComparer.Ordinal);
    }

    /// <summary>Reads one airport's file, adding each problem to <paramref name="warnings"/>; null when it is not an ODP file.</summary>
    internal static OdpAirport? LoadFile(string filePath, List<string> warnings)
    {
        OdpFile? file;
        try
        {
            file = JsonSerializer.Deserialize<OdpFile>(File.ReadAllText(filePath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Warn(warnings, $"Failed to parse {filePath}: {ex.Message}");
            return null;
        }

        if ((file is null) || (file.Schema != 1) || string.IsNullOrWhiteSpace(file.Airport))
        {
            Warn(warnings, $"{filePath}: not an ODP file (expected schema 1 with an airport)");
            return null;
        }

        IReadOnlyList<OdpProcedureEntry> entries = file.Procedures ?? [];
        var procedures = new List<OdpProcedure>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            if (ToProcedure(entries[i], i, filePath, warnings) is { } procedure)
            {
                procedures.Add(procedure);
            }
        }

        return new OdpAirport
        {
            Airport = file.Airport.Trim().ToUpperInvariant(),
            Icao = file.Icao,
            Artcc = file.Artcc,
            Cycle = file.Cycle,
            Volume = file.Volume,
            SourceFile = filePath,
            Procedures = procedures,
        };
    }

    private static OdpProcedure? ToProcedure(OdpProcedureEntry entry, int i, string filePath, List<string> warnings)
    {
        string? runway = NormaliseRunway(entry.Runway);
        if (runway is null)
        {
            Warn(warnings, $"{filePath}: procedure {i} runway '{entry.Runway}' is not a runway designator or ALL, skipped");
            return null;
        }

        IReadOnlyList<OdpLegEntry> legs = entry.Legs ?? [];
        IReadOnlyList<string> guards = entry.Guards ?? [];
        bool legsValid = LegsAreValid(legs, $"{filePath}: procedure {i} leg", "procedure", warnings);
        return new OdpProcedure
        {
            Runway = runway,
            IsCoded = legsValid && (entry.Status == "parsed") && (guards.Count == 0),
            Text = entry.Text ?? "",
            TextHash = entry.TextHash,
            Status = entry.Status,
            Guards = guards,
            Unparsed = entry.Unparsed,
            Legs = legs,
            OnCourse = entry.OnCourse,
            OnCourseTurn = entry.OnCourseTurn,
            OnCourseDirection = entry.OnCourseDirection,
            HeadingRange = entry.HeadingRange,
            HeadingRangeAlternatives = entry.HeadingRangeAlternatives ?? [],
            AssignedHeading = entry.AssignedHeading,
            Referral = entry.Referral,
            NotAuthorised = entry.NotAuthorised,
            OrNextClause = entry.OrNextClause,
            Alternatives = entry.Alternatives ?? [],
            AlternativeFixes = entry.AlternativeFixes ?? [],
            Groups = entry.Groups ?? [],
            Crossings = entry.Crossings ?? [],
            RouteAltitudes = entry.RouteAltitudes ?? [],
            MinimumAltitudes = entry.MinimumAltitudes ?? [],
            Vcoa = entry.Vcoa,
            VcoaIsCoded = VcoaIsCoded(entry.Vcoa, guards, $"{filePath}: procedure {i} VCOA", warnings),
            Notes = entry.Notes ?? [],
        };
    }

    /// <summary>The runway designator normalised by <see cref="RunwayArgument.TryParse"/>, <see cref="OdpProcedure.AllRunways"/>, or null.</summary>
    private static string? NormaliseRunway(string? runway)
    {
        string? trimmed = runway?.Trim().ToUpperInvariant();
        return trimmed == OdpProcedure.AllRunways ? OdpProcedure.AllRunways : RunwayArgument.TryParse(trimmed);
    }

    /// <summary>
    /// Whether the VCOA is fully coded: an airport, an altitude in feet, nothing unparsed, valid legs and no clause guard. Its legs and
    /// an altitude that is neither feet nor a known symbol are warned with <paramref name="where"/> ("{path}: procedure {i} VCOA").
    /// </summary>
    private static bool VcoaIsCoded(OdpVcoaEntry? vcoa, IReadOnlyList<string> guards, string where, List<string> warnings)
    {
        if (vcoa is null)
        {
            return false;
        }

        bool legsValid = LegsAreValid(vcoa.Legs ?? [], $"{where} leg", "VCOA", warnings);
        bool altitudeIsFeet = VcoaAltitudeIsFeet(vcoa.AtOrAbove, where, warnings);
        return legsValid && altitudeIsFeet && VcoaIsComplete(vcoa, guards);
    }

    /// <summary>Whether the VCOA altitude is feet, warning when it is neither feet nor a known symbol.</summary>
    private static bool VcoaAltitudeIsFeet(OdpAltitudeValue? altitude, string where, List<string> warnings)
    {
        if (altitude is { IsKnown: false } alt)
        {
            Warn(warnings, $"{where} altitude '{alt}' is neither feet nor a known symbol, VCOA marked uncoded");
        }

        return altitude?.Feet is not null;
    }

    /// <summary>Whether the VCOA names an airport, the parser read all of it and the clause has no guard.</summary>
    private static bool VcoaIsComplete(OdpVcoaEntry vcoa, IReadOnlyList<string> guards) =>
        !string.IsNullOrWhiteSpace(vcoa.Airport) && string.IsNullOrEmpty(vcoa.Unparsed) && (guards.Count == 0);

    /// <summary>
    /// Whether every leg is valid, warning once for each leg that is not: <paramref name="where"/>, the leg index, the problem, then
    /// "<paramref name="what"/> marked uncoded".
    /// </summary>
    private static bool LegsAreValid(IReadOnlyList<OdpLegEntry> legs, string where, string what, List<string> warnings)
    {
        bool valid = true;
        for (int j = 0; j < legs.Count; j++)
        {
            if (LegProblem(legs[j]) is { } problem)
            {
                Warn(warnings, $"{where} {j} {problem}, {what} marked uncoded");
                valid = false;
            }
        }

        return valid;
    }

    /// <summary>What is wrong with a leg, worded to follow <c>leg {j}</c>, or null when it is valid.</summary>
    private static string? LegProblem(OdpLegEntry leg)
    {
        if ((leg.Type is null) || !PathTerminators.Contains(leg.Type))
        {
            return $"has unknown type '{leg.Type}'";
        }

        if ((leg.Heading is { } heading) && (heading is < 1 or > 360))
        {
            return $"heading {heading} is outside 1-360";
        }

        OdpAltitudeValue? unknown = new[] { leg.Altitude?.AtOrAbove, leg.Altitude?.AtOrBelow }.FirstOrDefault(a => a is { IsKnown: false });
        return unknown is { } alt ? $"altitude '{alt}' is neither feet nor a known symbol" : HoldToAltitudeProblem(leg);
    }

    /// <summary>
    /// What an HA leg (a climb in a holding pattern) lacks of what its hold is flown by, worded to follow <c>leg {j}</c>: "HA needs"
    /// then each of its hold's inbound course and turn ("L" or "R"), an at-or-above altitude and a fix it lacks. Null for any other
    /// leg and for a complete HA.
    /// </summary>
    private static string? HoldToAltitudeProblem(OdpLegEntry leg)
    {
        if (leg.Type != "HA")
        {
            return null;
        }

        (bool Missing, string Field)[] fields =
        [
            (leg.Hold?.InboundCourse is null, "hold.inboundCourse"),
            (leg.Hold?.Turn?.ToUpperInvariant() is not ("L" or "R"), "hold.turn"),
            (leg.Altitude?.AtOrAbove is null, "an at-or-above altitude"),
            ((leg.Fix?.Ident ?? leg.Fix?.Navaid) is null, "a fix"),
        ];
        string[] missing = [.. fields.Where(f => f.Missing).Select(f => f.Field)];
        return (missing.Length > 0) ? $"HA needs {string.Join(", ", missing)}" : null;
    }

    private static void Warn(List<string> warnings, string warning)
    {
        warnings.Add(warning);
        Log.ObstacleDeparture(warning);
    }
}

internal static partial class OdpLoaderLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Obstacle departure: {Warning}")]
    internal static partial void ObstacleDeparture(this ILogger logger, string warning);
}

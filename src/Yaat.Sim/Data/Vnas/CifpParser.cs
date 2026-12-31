using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Data.Vnas;

/// <summary>
/// Single-pass ARINC 424 CIFP parser that extracts FAF fix
/// names per (airport, runway) and terminal waypoint coordinates.
///
/// Reference parsers for ARINC 424 column offsets and field meanings
/// (cloned git-untracked into the repo — see CLAUDE.md):
///   - reference/cifp/cifparse/  — Python (misterrodg/cifparse, AUTHORITATIVE for column widths;
///     procedure leg widths in src/cifparse/records/procedure/widths.py PrimaryIndices class)
///   - reference/cifp/parseCifp/ — Perl (rstory1/parseCifp, used by ZOA reference tooling)
///
/// Use tools/Yaat.CifpInspector to inspect parsed procedures from the CLI when debugging.
/// </summary>
public static class CifpParser
{
    private static readonly ILogger Log = SimLog.CreateLogger("CifpParser");

    // Approach type priority: ILS > LOC > RNAV (GPS) > RNAV (RNP) > GPS > everything else.
    // Lower value = higher priority.
    private static readonly Dictionary<char, int> ApproachTypePriority = new()
    {
        ['I'] = 0, // ILS
        ['L'] = 1, // LOC
        ['R'] = 2, // RNAV (GPS)
        ['H'] = 3, // RNAV (RNP)
        ['P'] = 4, // GPS
    };

    private const int DefaultPriority = 10;

    /// <summary>
    /// An approach type's rank where one runway has several approaches (lower ranks first): ILS, LOC, RNAV (GPS), RNAV (RNP),
    /// GPS, then every other type.
    /// </summary>
    /// <param name="typeCode">The CIFP approach type code.</param>
    /// <returns>The rank.</returns>
    internal static int ApproachTypeRank(char typeCode) => ApproachTypePriority.GetValueOrDefault(typeCode, DefaultPriority);

    public static CifpParseResult Parse(string cifpFilePath)
    {
        var fafByApproach = new Dictionary<string, FafCandidate>();
        var terminalWaypoints = new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase);

        (int approachRecords, int waypointRecords) = ScanAirportRecords(cifpFilePath, fafByApproach, terminalWaypoints);

        // Convert per-approach FAF map to per-(airport, runway) map,
        // preferring higher-priority approach types
        var fafFixes = new Dictionary<(string Airport, string Runway), string>();

        foreach ((string _, FafCandidate? candidate) in fafByApproach)
        {
            (string Airport, string Runway) key = (candidate.Airport, candidate.Runway);

            if (fafFixes.TryGetValue(key, out string? existingFafFix))
            {
                // Only replace if this approach has higher priority
                FafCandidate? existingKey = fafByApproach.Values.FirstOrDefault(c =>
                    c.Airport == candidate.Airport && c.Runway == candidate.Runway && c.FafFix == existingFafFix
                );
                if (existingKey is not null && candidate.Priority < existingKey.Priority)
                {
                    fafFixes[key] = candidate.FafFix;
                }
            }
            else
            {
                fafFixes[key] = candidate.FafFix;
            }
        }

        Log.CIFPParsedApproachRecordsWaypointRecords(approachRecords, waypointRecords, fafFixes.Count, terminalWaypoints.Count);

        return new CifpParseResult(fafFixes, terminalWaypoints);
    }

    /// <summary>
    /// Reads every airport-section record of every area into the FAF candidates and the terminal waypoints. A terminal
    /// waypoint ident takes its first record, and the USA records win an ident another area also uses (the file lists
    /// the USA area last), so the USA waypoints are the ones a USA-only read chose.
    /// </summary>
    private static (int Approaches, int Waypoints) ScanAirportRecords(
        string cifpFilePath,
        Dictionary<string, FafCandidate> fafByApproach,
        Dictionary<string, (double Lat, double Lon)> terminalWaypoints
    )
    {
        var otherAreaWaypoints = new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase);
        int approachRecords = 0;
        int waypointRecords = 0;

        foreach (string line in File.ReadLines(cifpFilePath))
        {
            if ((line.Length < 50) || !CifpAirportIndex.IsAirportRecord(line))
            {
                continue;
            }

            char subsection = line[12];
            if (subsection == 'F')
            {
                ProcessApproachRecord(line, fafByApproach);
                approachRecords++;
            }
            else if (subsection == 'C')
            {
                ProcessTerminalWaypoint(line, CifpAirportIndex.IsUsaRecord(line) ? terminalWaypoints : otherAreaWaypoints);
                waypointRecords++;
            }
        }

        AddMissing(terminalWaypoints, otherAreaWaypoints);
        return (approachRecords, waypointRecords);
    }

    private static void AddMissing<T>(Dictionary<string, T> into, Dictionary<string, T> from)
    {
        foreach ((string key, T value) in from)
        {
            into.TryAdd(key, value);
        }
    }

    // Approach type code → human-readable name
    private static readonly Dictionary<char, string> ApproachTypeNames = new()
    {
        ['B'] = "LOC BC",
        ['D'] = "VOR/DME",
        ['F'] = "FMS",
        ['G'] = "IGS",
        ['H'] = "RNP",
        ['I'] = "ILS",
        ['J'] = "GLS",
        ['L'] = "LOC",
        ['N'] = "NDB",
        ['P'] = "GPS",
        ['Q'] = "NDB/DME",
        ['R'] = "RNAV",
        ['S'] = "VOR",
        ['T'] = "TACAN",
        ['U'] = "SDF",
        ['V'] = "VOR",
        ['W'] = "MLS",
        ['X'] = "LDA",
        ['M'] = "MLS",
        ['Y'] = "MLS",
    };

    // Hold-in-lieu path terminators per AIM 5-4-9.e
    private static readonly HashSet<string> HoldInLieuTerminators = ["HA", "HF", "HM"];

    /// <summary>
    /// Parses terminal waypoint (subsection C) coordinates for a specific airport.
    /// Returns a dictionary of fix identifier → (lat, lon) for CIFP-internal waypoints
    /// that may not exist in NavData (e.g., RF arc center fixes like CFPTK).
    /// </summary>
    public static IReadOnlyDictionary<string, (double Lat, double Lon)> ParseTerminalWaypoints(string cifpFilePath, string airportIcao)
    {
        string normalizedIcao = airportIcao.ToUpperInvariant().PadRight(4);
        var waypoints = new Dictionary<string, (double Lat, double Lon)>(StringComparer.OrdinalIgnoreCase);

        foreach (string line in CifpAirportIndex.ReadAirportLines(cifpFilePath, normalizedIcao))
        {
            if (line.Length < 50)
            {
                continue;
            }

            if (!CifpAirportIndex.IsAirportRecord(line))
            {
                continue;
            }

            if (line[12] != 'C')
            {
                continue;
            }

            string icao = line[6..10];
            if (!icao.Equals(normalizedIcao, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ProcessTerminalWaypoint(line, waypoints);
        }

        Log.CIFPTerminalWaypointsForParsed(airportIcao, waypoints.Count);

        return waypoints;
    }

    public static IReadOnlyList<CifpApproachProcedure> ParseApproaches(string cifpFilePath, string airportIcao)
    {
        string normalizedIcao = airportIcao.ToUpperInvariant().PadRight(4);

        // Accumulate raw leg data keyed by approach ID
        // Each leg tagged with route type and transition name
        var approachLegs = new Dictionary<string, List<RawApproachLeg>>(StringComparer.Ordinal);

        foreach (string line in CifpAirportIndex.ReadAirportLines(cifpFilePath, normalizedIcao))
        {
            if (line.Length < 100)
            {
                continue;
            }

            if (!CifpAirportIndex.IsAirportRecord(line))
            {
                continue;
            }

            // Subsection F = approach
            if (line[12] != 'F')
            {
                continue;
            }

            // Airport ICAO at positions 7-10 (0-indexed: 6-9)
            string icao = line[6..10];
            if (!icao.Equals(normalizedIcao, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            RawApproachLeg? leg = ParseApproachLeg(line);
            if (leg is null)
            {
                continue;
            }

            if (!approachLegs.TryGetValue(leg.ApproachId, out List<RawApproachLeg>? list))
            {
                list = [];
                approachLegs[leg.ApproachId] = list;
            }

            list.Add(leg);
        }

        // Load terminal waypoints for resolving RF arc center fixes
        IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints = ParseTerminalWaypoints(cifpFilePath, airportIcao);

        var results = new List<CifpApproachProcedure>(approachLegs.Count);
        string faaAirport = normalizedIcao.Trim();
        if (faaAirport.StartsWith('K'))
        {
            faaAirport = faaAirport[1..];
        }

        foreach ((string? approachId, List<RawApproachLeg>? rawLegs) in approachLegs)
        {
            CifpApproachProcedure? procedure = BuildApproachProcedure(faaAirport, approachId, rawLegs, terminalWaypoints);
            if (procedure is not null)
            {
                results.Add(procedure);
            }
        }

        Log.CIFPApproachesForProceduresParsed(faaAirport, results.Count);

        return results;
    }

    /// <summary>
    /// Extracts shared column data from an ARINC 424 procedure leg record.
    /// Columns are identical for subsections D (SID), E (STAR), and F (approach).
    /// </summary>
    public static IReadOnlyList<CifpSidProcedure> ParseSids(string cifpFilePath, string airportIcao) =>
        ParseSidStarProcedures(cifpFilePath, airportIcao, 'D', BuildSidProcedure);

    public static IReadOnlyList<CifpStarProcedure> ParseStars(string cifpFilePath, string airportIcao) =>
        ParseSidStarProcedures(cifpFilePath, airportIcao, 'E', BuildStarProcedure);

    private static List<T> ParseSidStarProcedures<T>(
        string cifpFilePath,
        string airportIcao,
        char subsection,
        Func<string, string, List<RawProcedureLeg>, IReadOnlyDictionary<string, (double Lat, double Lon)>, T?> builder
    )
    {
        string normalizedIcao = airportIcao.ToUpperInvariant().PadRight(4);

        var legsByProcedure = new Dictionary<string, List<RawProcedureLeg>>(StringComparer.Ordinal);

        foreach (string line in CifpAirportIndex.ReadAirportLines(cifpFilePath, normalizedIcao))
        {
            if (line.Length < 100)
            {
                continue;
            }

            if (!CifpAirportIndex.IsAirportRecord(line))
            {
                continue;
            }

            if (line[12] != subsection)
            {
                continue;
            }

            string icao = line[6..10];
            if (!icao.Equals(normalizedIcao, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            RawProcedureLeg? leg = ParseProcedureLeg(line);
            if (leg is null)
            {
                continue;
            }

            if (!legsByProcedure.TryGetValue(leg.ProcedureId, out List<RawProcedureLeg>? list))
            {
                list = [];
                legsByProcedure[leg.ProcedureId] = list;
            }

            list.Add(leg);
        }

        // Load terminal waypoints for resolving RF arc center fixes
        IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints = ParseTerminalWaypoints(cifpFilePath, airportIcao);

        string faaAirport = normalizedIcao.Trim();
        if (faaAirport.StartsWith('K'))
        {
            faaAirport = faaAirport[1..];
        }

        var results = new List<T>(legsByProcedure.Count);
        foreach ((string? procedureId, List<RawProcedureLeg>? rawLegs) in legsByProcedure)
        {
            T? procedure = builder(faaAirport, procedureId, rawLegs, terminalWaypoints);
            if (procedure is not null)
            {
                results.Add(procedure);
            }
        }

        string kind = subsection == 'D' ? "SIDs" : "STARs";
        Log.CIFPForProceduresParsed(kind, faaAirport, results.Count);

        return results;
    }

    /// <summary>
    /// Classifies SID/STAR transition legs by their transition name prefix.
    /// "RW*" → runway transition, empty/"ALL" → common, anything else → enroute.
    /// </summary>
    private static (
        List<CifpLeg> CommonLegs,
        Dictionary<string, CifpTransition> RunwayTransitions,
        Dictionary<string, CifpTransition> EnrouteTransitions
    ) ClassifySidStarLegs(List<RawProcedureLeg> rawLegs, IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints)
    {
        rawLegs.Sort(
            (a, b) =>
            {
                int cmp = a.RouteType.CompareTo(b.RouteType);
                return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
            }
        );

        var commonLegs = new List<CifpLeg>();
        var runwayLegs = new Dictionary<string, List<CifpLeg>>(StringComparer.Ordinal);
        var enrouteLegs = new Dictionary<string, List<CifpLeg>>(StringComparer.Ordinal);

        foreach (RawProcedureLeg raw in rawLegs)
        {
            CifpLeg leg = BuildCifpLeg(raw, terminalWaypoints);

            string transName = raw.TransitionName;

            if (transName.Length == 0 || transName.Equals("ALL", StringComparison.OrdinalIgnoreCase))
            {
                commonLegs.Add(leg);
            }
            else if (transName.StartsWith("RW", StringComparison.OrdinalIgnoreCase))
            {
                if (!runwayLegs.TryGetValue(transName, out List<CifpLeg>? list))
                {
                    list = [];
                    runwayLegs[transName] = list;
                }

                list.Add(leg);
            }
            else
            {
                if (!enrouteLegs.TryGetValue(transName, out List<CifpLeg>? list))
                {
                    list = [];
                    enrouteLegs[transName] = list;
                }

                list.Add(leg);
            }
        }

        var runwayTransitions = new Dictionary<string, CifpTransition>(runwayLegs.Count, StringComparer.Ordinal);
        foreach ((string? name, List<CifpLeg>? legs) in runwayLegs)
        {
            runwayTransitions[name] = new CifpTransition(name, legs);
        }

        var enrouteTransitions = new Dictionary<string, CifpTransition>(enrouteLegs.Count, StringComparer.Ordinal);
        foreach ((string? name, List<CifpLeg>? legs) in enrouteLegs)
        {
            enrouteTransitions[name] = new CifpTransition(name, legs);
        }

        return (commonLegs, runwayTransitions, enrouteTransitions);
    }

    private static CifpSidProcedure? BuildSidProcedure(
        string airport,
        string procedureId,
        List<RawProcedureLeg> rawLegs,
        IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints
    )
    {
        if (procedureId.Length == 0)
        {
            return null;
        }

        (List<CifpLeg>? common, Dictionary<string, CifpTransition>? runway, Dictionary<string, CifpTransition>? enroute) = ClassifySidStarLegs(
            rawLegs,
            terminalWaypoints
        );
        return new CifpSidProcedure(airport, procedureId, common, runway, enroute, ClassifyRouteKind(rawLegs, isSid: true));
    }

    /// <summary>
    /// The procedure's route kind from its legs' ARINC 424 route types: a SID with any T/V leg is radar vector; any
    /// 4/5/6 leg makes it RNAV; otherwise conventional (1/2/3).
    /// </summary>
    private static ProcedureRouteKind ClassifyRouteKind(List<RawProcedureLeg> rawLegs, bool isSid)
    {
        if (isSid && rawLegs.Exists(leg => leg.RouteType is 'T' or 'V'))
        {
            return ProcedureRouteKind.RadarVector;
        }

        return rawLegs.Exists(leg => leg.RouteType is '4' or '5' or '6') ? ProcedureRouteKind.Rnav : ProcedureRouteKind.Conventional;
    }

    private static CifpStarProcedure? BuildStarProcedure(
        string airport,
        string procedureId,
        List<RawProcedureLeg> rawLegs,
        IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints
    )
    {
        if (procedureId.Length == 0)
        {
            return null;
        }

        (List<CifpLeg>? common, Dictionary<string, CifpTransition>? runway, Dictionary<string, CifpTransition>? enroute) = ClassifySidStarLegs(
            rawLegs,
            terminalWaypoints
        );
        return new CifpStarProcedure(airport, procedureId, common, enroute, runway, ClassifyRouteKind(rawLegs, isSid: false));
    }

    private static RawProcedureLeg? ParseProcedureLeg(string line)
    {
        // Continuation record number at position 39 (0-indexed: 38). Primary records carry
        // ' ', '0', or '1'; continuation records ('2'-'9', 'A'-'Z') repeat the fix with a
        // different field layout (e.g. the speed-limit columns become reserved padding). We
        // only parse primary records — otherwise the padding is misread as leg data (a stray
        // "2" in the speed-limit columns becomes a 2-knot restriction) and the fix is
        // duplicated. See CifpParserTests.ParseApproaches_RealKiahH08Ry_*.
        if (line.Length > 38 && line[38] is not (' ' or '0' or '1'))
        {
            return null;
        }

        // Procedure ID at positions 14-19 (0-indexed: 13-18)
        string procedureId = line[13..19].Trim();
        if (procedureId.Length == 0)
        {
            return null;
        }

        // Route type at position 20 (0-indexed: 19)
        char routeType = line[19];

        // Transition identifier at positions 21-25 (0-indexed: 20-24)
        string transitionName = line[20..25].Trim();

        // Sequence number at positions 27-29 (0-indexed: 26-28)
        string seqStr = line[26..29].Trim();
        if (!int.TryParse(seqStr, out int sequence))
        {
            sequence = 0;
        }

        // Fix identifier at positions 30-34 (0-indexed: 29-33)
        string fixId = line[29..34].Trim();

        // Waypoint description at positions 40-43 (0-indexed: 39-42)
        // Fly-over flag: 2nd character of waypoint description (position 41, 0-indexed: 40)
        bool isFlyOver = line.Length > 40 && line[40] == 'Y';

        // Fix role from character at position 43 (0-indexed: 42)
        CifpFixRole fixRole = CifpFixRole.None;
        char? fixRoleCode = null;
        if (line.Length > 42)
        {
            fixRoleCode = line[42];
            fixRole = line[42] switch
            {
                'A' or 'I' => CifpFixRole.IAF,
                'B' => CifpFixRole.IF,
                'D' or 'F' => CifpFixRole.FAF,
                'M' => CifpFixRole.MAP,
                _ => CifpFixRole.None,
            };
        }

        // Turn direction at position 44 (0-indexed: 43)
        char? turnDir = null;
        if (line.Length > 43 && line[43] is 'L' or 'R')
        {
            turnDir = line[43];
        }

        // Path terminator at positions 48-49 (0-indexed: 47-48)
        string pathTermStr = line.Length > 48 ? line[47..49].Trim() : "";
        CifpPathTerminator pathTerm = ParsePathTerminator(pathTermStr);

        // Altitude description at char 82
        char altDesc = line.Length > 82 ? line[82] : ' ';

        // Altitude 1 at chars 84-88
        string alt1Str = line.Length > 88 ? line[84..89] : "";

        // Altitude 2 at chars 89-93
        string alt2Str = line.Length > 93 ? line[89..94] : "";

        CifpAltitudeRestriction? altitude = ParseAltitudeRestriction(altDesc, alt1Str, alt2Str);

        // Speed limit at chars 99-101; ARINC 424 §5.261 speed-limit description at char 117.
        string speedStr = line.Length > 101 ? line[99..102] : "";
        char speedDesc = line.Length > 117 ? line[117] : ' ';
        CifpSpeedRestriction? speed = ParseSpeedRestriction(speedStr, speedDesc);

        // Column ranges below match cifparse PrimaryIndices
        // (reference/cifp/cifparse/src/cifparse/records/procedure/widths.py).
        // C# range syntax: [a..b] = chars at indices a..b-1 inclusive.

        // Recommended navaid (rec_vhf) at chars 50-53
        string? recommendedNavaid = null;
        if (line.Length > 53)
        {
            string navStr = line[50..54].Trim();
            if (navStr.Length > 0)
            {
                recommendedNavaid = navStr;
            }
        }

        // Arc radius at chars 56-61, thousandths of NM
        double? arcRadiusNm = null;
        if (line.Length > 61 && int.TryParse(line[56..62].Trim(), out int arcRadiusRaw) && arcRadiusRaw > 0)
        {
            arcRadiusNm = arcRadiusRaw / 1000.0;
        }

        // Theta at chars 62-65, tenths of degrees
        double? theta = null;
        if (line.Length > 65 && int.TryParse(line[62..66].Trim(), out int thetaRaw) && thetaRaw > 0)
        {
            theta = thetaRaw / 10.0;
        }

        // Rho at chars 66-69, tenths of NM
        double? rho = null;
        if (line.Length > 69 && int.TryParse(line[66..70].Trim(), out int rhoRaw) && rhoRaw > 0)
        {
            rho = rhoRaw / 10.0;
        }

        // Outbound (magnetic) course at chars 70-73, tenths of degrees
        double? outboundCourse = null;
        if (line.Length > 73 && int.TryParse(line[70..74].Trim(), out int courseRaw) && courseRaw > 0)
        {
            outboundCourse = courseRaw / 10.0;
        }

        // Leg distance / hold time (dist_time) at chars 74-77, tenths of NM
        double? legDistanceNm = null;
        if (line.Length > 77 && int.TryParse(line[74..78].Trim(), out int distRaw) && distRaw > 0)
        {
            legDistanceNm = distRaw / 10.0;
        }

        // Center fix identifier at chars 106-110
        string? centerFixId = null;
        if (line.Length > 110)
        {
            string cfStr = line[106..111].Trim();
            if (cfStr.Length > 0)
            {
                centerFixId = cfStr;
            }
        }

        return new RawProcedureLeg(
            procedureId,
            routeType,
            transitionName,
            fixId,
            pathTerm,
            pathTermStr,
            turnDir,
            altitude,
            speed,
            fixRole,
            sequence,
            arcRadiusNm,
            centerFixId,
            recommendedNavaid,
            theta,
            rho,
            outboundCourse,
            legDistanceNm,
            isFlyOver,
            ReadRecommendedNavaidRegion(line, recommendedNavaid),
            ReadRecommendedNavaidSection(line, recommendedNavaid),
            fixRoleCode
        );
    }

    // The leg's recommended navaid ICAO region (ARINC 424 field 5.14) at 0-based index 54-55 (columns 55-56) and its section
    // and subsection codes (fields 5.4 and 5.5) at 0-based index 78-79 (columns 79-80), as cifparse's procedure PrimaryIndices rec_vhf_region = (54, 56),
    // rec_vhf_sec_code = (78, 79), rec_vhf_sub_code = (79, 80).
    private const int RecommendedNavaidRegionStart = 54;
    private const int RecommendedNavaidSectionStart = 78;

    /// <summary>The leg's recommended navaid's ICAO region (<c>K5</c>), or null when the leg names no navaid or no region.</summary>
    private static string? ReadRecommendedNavaidRegion(string line, string? recommendedNavaid) =>
        ReadRecommendedNavaidField(line, recommendedNavaid, RecommendedNavaidRegionStart);

    /// <summary>
    /// The leg's recommended navaid's section and subsection codes, trimmed: <c>D</c> a VHF navaid, <c>DB</c> an NDB,
    /// <c>PN</c> a terminal NDB, <c>PI</c> a localizer; null when the leg names no navaid.
    /// </summary>
    private static string? ReadRecommendedNavaidSection(string line, string? recommendedNavaid) =>
        ReadRecommendedNavaidField(line, recommendedNavaid, RecommendedNavaidSectionStart);

    private static string? ReadRecommendedNavaidField(string line, string? recommendedNavaid, int start)
    {
        if ((recommendedNavaid is null) || (line.Length < start + 2))
        {
            return null;
        }

        string field = line[start..(start + 2)].Trim();
        return field.Length > 0 ? field : null;
    }

    private static RawApproachLeg? ParseApproachLeg(string line)
    {
        RawProcedureLeg? raw = ParseProcedureLeg(line);
        if (raw is null)
        {
            return null;
        }

        // For approaches: route type 'A' = named transition, others = common
        string transName = raw.RouteType == 'A' ? raw.TransitionName : "";

        return new RawApproachLeg(
            raw.ProcedureId,
            raw.RouteType,
            transName,
            raw.FixIdentifier,
            raw.PathTerminator,
            raw.PathTerminatorRaw,
            raw.TurnDirection,
            raw.Altitude,
            raw.Speed,
            raw.FixRole,
            raw.Sequence,
            raw.ArcRadiusNm,
            raw.CenterFixId,
            raw.RecommendedNavaidId,
            raw.Theta,
            raw.Rho,
            raw.OutboundCourse,
            raw.LegDistanceNm,
            raw.IsFlyOver,
            raw.RecommendedNavaidRegion,
            raw.RecommendedNavaidSection,
            raw.FixRoleCode
        );
    }

    /// <summary>
    /// An approach's ARINC 424 type: the route type of its final-approach legs (every leg but a transition's). A circling id
    /// names its type by a prefix (GPS-A, LBC-B, VDM-A), so its first letter is not the type; it stands in only when no
    /// final-approach leg carries a route type.
    /// </summary>
    private static char ApproachTypeCode(string approachId, List<RawApproachLeg> rawLegs)
    {
        foreach (RawApproachLeg raw in rawLegs)
        {
            if (IsApproachRouteType(raw.RouteType))
            {
                return raw.RouteType;
            }
        }

        return approachId[0];
    }

    /// <summary>Whether an approach record's route type (column 20) names the approach's type; a transition's (A) does not.</summary>
    private static bool IsApproachRouteType(char routeType) => (routeType != 'A') && char.IsAsciiLetterUpper(routeType);

    private static CifpApproachProcedure? BuildApproachProcedure(
        string airport,
        string approachId,
        List<RawApproachLeg> rawLegs,
        IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints
    )
    {
        if (approachId.Length == 0)
        {
            return null;
        }

        char typeCode = ApproachTypeCode(approachId, rawLegs);
        string typeName = ApproachTypeNames.GetValueOrDefault(typeCode, "UNKNOWN");
        string? runway = RunwayIdentifier.FromApproachId(approachId);

        // Separate transition legs, common legs, and missed approach legs
        var transitionLegs = new Dictionary<string, List<CifpLeg>>(StringComparer.Ordinal);
        var commonLegs = new List<CifpLeg>();
        var missedLegs = new List<CifpLeg>();
        bool pastMap = false;
        CifpLeg? holdInLieuLeg = null;
        CifpLeg? procedureTurnLeg = null;

        // Sort by route type then sequence for deterministic ordering
        rawLegs.Sort(
            (a, b) =>
            {
                int cmp = a.RouteType.CompareTo(b.RouteType);
                return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
            }
        );

        foreach (RawApproachLeg raw in rawLegs)
        {
            CifpLeg leg = BuildCifpLegFromApproach(raw, terminalWaypoints);

            if (raw.RouteType == 'A')
            {
                // Transition leg
                if (!transitionLegs.TryGetValue(raw.TransitionName, out List<CifpLeg>? tList))
                {
                    tList = [];
                    transitionLegs[raw.TransitionName] = tList;
                }

                tList.Add(leg);

                // Hold-in-lieu can appear in transitions too
                if (holdInLieuLeg is null && HoldInLieuTerminators.Contains(raw.PathTerminatorRaw))
                {
                    holdInLieuLeg = leg;
                }

                // Capture the first PI (procedure turn) leg from any transition.
                if (procedureTurnLeg is null && raw.PathTerminatorRaw == "PI")
                {
                    procedureTurnLeg = leg;
                }
            }
            else
            {
                // Common leg or missed approach leg
                if (pastMap || raw.FixRole == CifpFixRole.MAP)
                {
                    if (raw.FixRole == CifpFixRole.MAP)
                    {
                        // MAP itself goes in common legs; legs after it are missed approach
                        commonLegs.Add(leg);
                        pastMap = true;
                    }
                    else
                    {
                        missedLegs.Add(leg);
                    }
                }
                else
                {
                    commonLegs.Add(leg);
                }

                // Check for hold-in-lieu in common legs
                if (holdInLieuLeg is null && HoldInLieuTerminators.Contains(raw.PathTerminatorRaw))
                {
                    holdInLieuLeg = leg;
                }

                // Capture PI in common legs too (rare, but allowed by ARINC 424).
                if (procedureTurnLeg is null && raw.PathTerminatorRaw == "PI")
                {
                    procedureTurnLeg = leg;
                }
            }
        }

        var transitions = new Dictionary<string, CifpTransition>(transitionLegs.Count, StringComparer.Ordinal);
        foreach ((string? name, List<CifpLeg>? legs) in transitionLegs)
        {
            transitions[name] = new CifpTransition(name, legs);
        }

        return new CifpApproachProcedure(
            airport,
            approachId,
            typeCode,
            typeName,
            runway,
            commonLegs,
            transitions,
            missedLegs,
            holdInLieuLeg is not null,
            holdInLieuLeg,
            procedureTurnLeg
        );
    }

    private static CifpLeg BuildCifpLeg(RawProcedureLeg raw, IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints)
    {
        double? arcCenterLat = null;
        double? arcCenterLon = null;

        if (raw.CenterFixId is not null && terminalWaypoints.TryGetValue(raw.CenterFixId, out (double Lat, double Lon) centerPos))
        {
            arcCenterLat = centerPos.Lat;
            arcCenterLon = centerPos.Lon;
        }

        double? fixLat = null;
        double? fixLon = null;

        if (!string.IsNullOrEmpty(raw.FixIdentifier) && terminalWaypoints.TryGetValue(raw.FixIdentifier, out (double Lat, double Lon) fixPos))
        {
            fixLat = fixPos.Lat;
            fixLon = fixPos.Lon;
        }

        return new CifpLeg(
            raw.FixIdentifier,
            raw.PathTerminator,
            raw.TurnDirection,
            raw.Altitude,
            raw.Speed,
            raw.FixRole,
            raw.Sequence,
            raw.OutboundCourse,
            raw.LegDistanceNm,
            null,
            raw.ArcRadiusNm,
            arcCenterLat,
            arcCenterLon,
            raw.RecommendedNavaidId,
            raw.Theta,
            raw.Rho,
            raw.IsFlyOver,
            FixLat: fixLat,
            FixLon: fixLon,
            RecommendedNavaidRegion: raw.RecommendedNavaidRegion,
            RecommendedNavaidSection: raw.RecommendedNavaidSection,
            FixRoleCode: raw.FixRoleCode
        );
    }

    private static CifpLeg BuildCifpLegFromApproach(RawApproachLeg raw, IReadOnlyDictionary<string, (double Lat, double Lon)> terminalWaypoints)
    {
        double? arcCenterLat = null;
        double? arcCenterLon = null;

        if (raw.CenterFixId is not null && terminalWaypoints.TryGetValue(raw.CenterFixId, out (double Lat, double Lon) centerPos))
        {
            arcCenterLat = centerPos.Lat;
            arcCenterLon = centerPos.Lon;
        }

        double? fixLat = null;
        double? fixLon = null;

        if (!string.IsNullOrEmpty(raw.FixIdentifier) && terminalWaypoints.TryGetValue(raw.FixIdentifier, out (double Lat, double Lon) fixPos))
        {
            fixLat = fixPos.Lat;
            fixLon = fixPos.Lon;
        }

        return new CifpLeg(
            raw.FixIdentifier,
            raw.PathTerminator,
            raw.TurnDirection,
            raw.Altitude,
            raw.Speed,
            raw.FixRole,
            raw.Sequence,
            raw.OutboundCourse,
            raw.LegDistanceNm,
            null,
            raw.ArcRadiusNm,
            arcCenterLat,
            arcCenterLon,
            raw.RecommendedNavaidId,
            raw.Theta,
            raw.Rho,
            raw.IsFlyOver,
            FixLat: fixLat,
            FixLon: fixLon,
            RecommendedNavaidRegion: raw.RecommendedNavaidRegion,
            RecommendedNavaidSection: raw.RecommendedNavaidSection,
            FixRoleCode: raw.FixRoleCode
        );
    }

    private static CifpPathTerminator ParsePathTerminator(string s)
    {
        return s switch
        {
            "IF" => CifpPathTerminator.IF,
            "TF" => CifpPathTerminator.TF,
            "CF" => CifpPathTerminator.CF,
            "DF" => CifpPathTerminator.DF,
            "RF" => CifpPathTerminator.RF,
            "AF" => CifpPathTerminator.AF,
            "HA" => CifpPathTerminator.HA,
            "HF" => CifpPathTerminator.HF,
            "HM" => CifpPathTerminator.HM,
            "PI" => CifpPathTerminator.PI,
            "CA" => CifpPathTerminator.CA,
            "FA" => CifpPathTerminator.FA,
            "VA" => CifpPathTerminator.VA,
            "VM" => CifpPathTerminator.VM,
            "VI" => CifpPathTerminator.VI,
            "CI" => CifpPathTerminator.CI,
            "FM" => CifpPathTerminator.FM,
            "CD" => CifpPathTerminator.CD,
            "VD" => CifpPathTerminator.VD,
            "FD" => CifpPathTerminator.FD,
            "FC" => CifpPathTerminator.FC,
            "CR" => CifpPathTerminator.CR,
            "VR" => CifpPathTerminator.VR,
            _ => CifpPathTerminator.Other,
        };
    }

    internal static CifpAltitudeRestriction? ParseAltitudeRestriction(char description, string alt1Str, string alt2Str)
    {
        int? alt1 = ParseArinc424Altitude(alt1Str);
        int? alt2 = ParseArinc424Altitude(alt2Str);

        if (alt1 is null)
        {
            return null;
        }

        CifpAltitudeRestrictionType type = description switch
        {
            '+' or 'H' => CifpAltitudeRestrictionType.AtOrAbove,
            '-' => CifpAltitudeRestrictionType.AtOrBelow,
            'B' when alt2 is not null => CifpAltitudeRestrictionType.Between,
            'G' or 'I' or 'J' => CifpAltitudeRestrictionType.GlideSlopeIntercept,
            _ => CifpAltitudeRestrictionType.At,
        };

        return new CifpAltitudeRestriction(type, alt1.Value, alt2);
    }

    /// <summary>
    /// Parses a procedure-leg speed limit (ARINC 424 §5.72 value, §5.261 description).
    /// '+' is a minimum (at or above), '-' a maximum (at or below), and a blank qualifier a
    /// charted speed with no qualifier (Mandatory). Returns null for an absent or zero speed.
    /// </summary>
    internal static CifpSpeedRestriction? ParseSpeedRestriction(string speedStr, char description)
    {
        if (!int.TryParse(speedStr.Trim(), out int speedKts) || speedKts <= 0)
        {
            return null;
        }

        CifpSpeedRestrictionType type = description switch
        {
            '+' => CifpSpeedRestrictionType.AtOrAbove,
            '-' => CifpSpeedRestrictionType.AtOrBelow,
            _ => CifpSpeedRestrictionType.Mandatory,
        };

        return new CifpSpeedRestriction(speedKts, type);
    }

    internal static int? ParseArinc424Altitude(string s)
    {
        // Per cifparse field_530 (_get_altitude_fl): altitudes are stored either as
        //   "FLnnn" — flight level nnn × 100 ft
        //   "00000" — direct altitude in feet (5-digit zero-padded)
        // The previous implementation here multiplied numeric values by 10 to compensate for
        // a column off-by-one read; now that the column is correct, the value is feet directly.
        s = s.Trim();
        if (s.Length == 0)
        {
            return null;
        }

        if (s.StartsWith("FL", StringComparison.Ordinal))
        {
            string flStr = s[2..].Trim();
            return int.TryParse(flStr, out int fl) && fl > 0 ? fl * 100 : null;
        }

        // All-zero or empty altitude fields in CIFP indicate "no restriction" — treat as null.
        return int.TryParse(s, out int val) && val > 0 ? val : null;
    }

    private sealed record RawProcedureLeg(
        string ProcedureId,
        char RouteType,
        string TransitionName,
        string FixIdentifier,
        CifpPathTerminator PathTerminator,
        string PathTerminatorRaw,
        char? TurnDirection,
        CifpAltitudeRestriction? Altitude,
        CifpSpeedRestriction? Speed,
        CifpFixRole FixRole,
        int Sequence,
        double? ArcRadiusNm,
        string? CenterFixId,
        string? RecommendedNavaidId,
        double? Theta,
        double? Rho,
        double? OutboundCourse,
        double? LegDistanceNm,
        bool IsFlyOver,
        string? RecommendedNavaidRegion,
        string? RecommendedNavaidSection,
        char? FixRoleCode
    );

    private sealed record RawApproachLeg(
        string ApproachId,
        char RouteType,
        string TransitionName,
        string FixIdentifier,
        CifpPathTerminator PathTerminator,
        string PathTerminatorRaw,
        char? TurnDirection,
        CifpAltitudeRestriction? Altitude,
        CifpSpeedRestriction? Speed,
        CifpFixRole FixRole,
        int Sequence,
        double? ArcRadiusNm,
        string? CenterFixId,
        string? RecommendedNavaidId,
        double? Theta,
        double? Rho,
        double? OutboundCourse,
        double? LegDistanceNm,
        bool IsFlyOver,
        string? RecommendedNavaidRegion,
        string? RecommendedNavaidSection,
        char? FixRoleCode
    );

    private static void ProcessApproachRecord(string line, Dictionary<string, FafCandidate> fafByApproach)
    {
        // Waypoint description code at position 43 (0-indexed: 42)
        char waypointDesc = line[42];
        if (waypointDesc is not ('D' or 'F'))
        {
            return; // Not a FAF
        }

        // Airport ICAO at positions 7-10 (0-indexed: 6-9)
        string icao = line[6..10].Trim();
        string airport = icao.StartsWith('K') ? icao[1..] : icao;

        // Approach ID at positions 14-19 (0-indexed: 13-18)
        string approachId = line[13..19].Trim();
        if (approachId.Length == 0)
        {
            return;
        }

        // Extract runway from approach ID
        string? runway = RunwayIdentifier.FromApproachId(approachId);
        if (runway is null)
        {
            return;
        }

        // Fix identifier at positions 30-34 (0-indexed: 29-33)
        string fixId = line[29..34].Trim();
        if (fixId.Length == 0)
        {
            return;
        }

        // Approach type priority from the record's route type (column 20)
        char typeCode = IsApproachRouteType(line[19]) ? line[19] : approachId[0];
        int priority = ApproachTypeRank(typeCode);

        string key = $"{airport}:{approachId}";

        // Keep the last FAF in each approach (highest sequence wins)
        if (!fafByApproach.TryGetValue(key, out FafCandidate? existing) || existing.Priority > priority)
        {
            fafByApproach[key] = new FafCandidate(airport, runway, fixId, priority);
        }
    }

    private static void ProcessTerminalWaypoint(string line, Dictionary<string, (double Lat, double Lon)> waypoints)
    {
        // Waypoint identifier at positions 14-18 (0-indexed: 13-17)
        string ident = line[13..18].Trim();
        if (ident.Length == 0 || waypoints.ContainsKey(ident))
        {
            return;
        }

        // Scan for N/S latitude marker starting from position 28
        int latStart = -1;
        int scanEnd = Math.Min(45, line.Length);
        for (int i = 28; i < scanEnd; i++)
        {
            if (line[i] is 'N' or 'S')
            {
                latStart = i;
                break;
            }
        }

        if (latStart < 0 || line.Length < latStart + 19)
        {
            return;
        }

        double? lat = ParseArinc424Latitude(line.AsSpan(latStart, 9));
        double? lon = ParseArinc424Longitude(line.AsSpan(latStart + 9, 10));

        if (lat is not null && lon is not null)
        {
            waypoints[ident] = (lat.Value, lon.Value);
        }
    }

    /// <summary>
    /// What the CIFP airport records give each runway end, keyed by (ICAO airport, runway designator), e.g. ("KSJC", "30L"):
    /// its landing threshold elevation (feet MSL) and the ILS category (1, 2 or 3) of the localizer serving it.
    /// </summary>
    /// <param name="ThresholdElevationsFt">Each end's landing threshold elevation (<see cref="ReadThresholdElevation"/>).</param>
    /// <param name="LocalizerCategories">Each end's ILS category (<see cref="ReadLocalizerCategory"/>).</param>
    /// <param name="LocalizerDeclinations">
    /// Each localizer's own magnetic variation (east-positive degrees), keyed by (ICAO airport, localizer identifier), e.g.
    /// ("KDNV", "IDNV") (<see cref="ReadLocalizerDeclination"/>). A course referenced to the localizer is charted against it.
    /// </param>
    public sealed record CifpRunwayEnds(
        IReadOnlyDictionary<(string Airport, string Runway), double> ThresholdElevationsFt,
        IReadOnlyDictionary<(string Airport, string Runway), int> LocalizerCategories,
        IReadOnlyDictionary<(string Airport, string Localizer), double> LocalizerDeclinations
    );

    /// <summary>
    /// Reads every runway end's landing threshold elevation (airport runway records, section P subsection G), and every
    /// localizer's ILS category and magnetic variation (airport localizer records, section P subsection I), in one pass
    /// over the CIFP file. Only primary records (continuation 0 or 1) carry these fields.
    /// </summary>
    public static CifpRunwayEnds ParseRunwayEnds(string cifpFilePath)
    {
        var elevations = new Dictionary<(string, string), double>();
        var categories = new Dictionary<(string, string), int>();
        var declinations = new Dictionary<(string, string), double>();

        foreach (string line in File.ReadLines(cifpFilePath))
        {
            if ((line.Length < 32) || (line[0] != 'S') || (line[4] != 'P') || (line[21] is not ('0' or '1')))
            {
                continue;
            }

            if (line[12] == 'G')
            {
                ReadThresholdElevation(line, elevations);
            }
            else if (line[12] == 'I')
            {
                ReadLocalizerDeclination(line, declinations);
                ReadLocalizerCategory(line, categories);
            }
        }

        return new CifpRunwayEnds(elevations, categories, declinations);
    }

    /// <summary>
    /// Records the landing threshold elevation of an airport runway record's end.
    ///
    /// This is the elevation of each runway END, which is what a glidepath is referenced to (AIM
    /// 5-4-5.m.5(c) measures the TCH above the threshold). The vNAS nav data carries only one elevation per
    /// airport, so without this a sloped runway's two ends both read field elevation: KASE 15 is 7,680 ft
    /// and 33 is 7,820 ft against a 7,838 ft field. Every threshold sits at or below field elevation,
    /// which is the definition of the latter — a useful sanity check on the column offsets.
    ///
    /// ARINC 424 airport-runway record, 1-based columns: 5 section (P), 7-10 airport, 13 subsection (G),
    /// 14-18 runway identifier ("RW12L"), 22 continuation record number, 67-71 landing threshold
    /// elevation. Verified against the published data rather than the spec alone — the same records'
    /// displaced-threshold field (72-75) reproduces the airport map's own displacements exactly
    /// (KSJC 30L 2,537 ft, 12R 1,297 ft), which pins the offsets.
    /// </summary>
    private static void ReadThresholdElevation(string line, Dictionary<(string, string), double> elevations)
    {
        if (line.Length < 71)
        {
            return;
        }

        string airport = line[6..10].Trim();
        string runway = line[13..18].Trim();
        if (!runway.StartsWith("RW", StringComparison.Ordinal))
        {
            return;
        }

        runway = RunwayIdentifier.NormalizeDesignator(runway[2..]);
        if ((airport.Length == 0) || (runway.Length == 0))
        {
            return;
        }

        if (int.TryParse(line[66..71].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int elevationFt))
        {
            elevations.TryAdd((airport, runway), elevationFt);
        }
    }

    // The localizer record's magnetic variation (ARINC 424 field 5.66, 1-based columns 91-95) at index 90, as cifparse's
    // loc_gs/widths.py mag_var = (90, 95).
    private const int LocalizerMagneticVariationStart = 90;

    /// <summary>
    /// Records an airport localizer record's own magnetic variation (columns 91-95, read by
    /// <see cref="ParseArinc424MagneticVariation"/>) under (airport, localizer identifier). Every localizer counts, a
    /// localizer-only one (category 0) and one serving no runway included. When two records share the key, the first one read
    /// (the primary, continuation 0) wins.
    /// </summary>
    private static void ReadLocalizerDeclination(string line, Dictionary<(string, string), double> declinations)
    {
        if (line.Length < LocalizerMagneticVariationStart + 5)
        {
            return;
        }

        string airport = line[6..10].Trim();
        string localizer = line[13..17].Trim();
        if ((airport.Length == 0) || (localizer.Length == 0))
        {
            return;
        }

        if (ParseArinc424MagneticVariation(line.AsSpan(LocalizerMagneticVariationStart, 5)) is not { } declination)
        {
            return;
        }

        if ((!declinations.TryAdd((airport, localizer), declination)) && (Log.IsEnabled(LogLevel.Debug)))
        {
            Log.CIFPLocalizerALaterRecordS(airport, localizer, declination, declinations[(airport, localizer)]);
        }
    }

    /// <summary>
    /// Records the ILS category of an airport localizer record's runway end. A localizer-only record (category 0) gives the
    /// end no entry; an end served by more than one localizer takes the highest category.
    ///
    /// ARINC 424 localizer record, 1-based columns: 5 section (P), 7-10 airport, 13 subsection (I), 14-17 localizer
    /// identifier, 18 ILS category, 22 continuation record number, 28-32 runway identifier ("RW30"), 91-95 magnetic
    /// variation (<see cref="ReadLocalizerDeclination"/>), as cifparse's
    /// <c>loc_gs/widths.py</c> has them.
    /// </summary>
    private static void ReadLocalizerCategory(string line, Dictionary<(string, string), int> categories)
    {
        if (line[17] is not ('1' or '2' or '3'))
        {
            return;
        }

        string airport = line[6..10].Trim();
        string runway = line[27..32].Trim();
        if (!runway.StartsWith("RW", StringComparison.Ordinal))
        {
            return;
        }

        runway = RunwayIdentifier.NormalizeDesignator(runway[2..]);
        if ((airport.Length == 0) || (runway.Length == 0))
        {
            return;
        }

        int category = line[17] - '0';
        if (categories.TryGetValue((airport, runway), out int existing))
        {
            category = Math.Max(existing, category);
        }

        categories[(airport, runway)] = category;
    }

    /// <summary>
    /// Parses VHF navaid records (VOR, VOR/DME, VORTAC, TACAN, DME and ILS/DME) and NDB records, both section D of any area
    /// ("SUSAD", "SPACD", "SCAND", …), and terminal NDBs (section PN) from CIFP data. Returns a dictionary of navaid
    /// identifier → <see cref="CifpNavaid"/> for supplementing NavData fixes. The published navaid name (e.g. "WOODSIDE"
    /// for OSI) sits at columns 93-123 of the primary record per ARINC 424 field 5.71. An ident takes its first record, and
    /// a USA record wins an ident another area also uses (the file lists the USA area last), so the USA navaids are the
    /// ones a USA-only read chose.
    /// </summary>
    public static IReadOnlyDictionary<string, CifpNavaid> ParseNavaids(string cifpFilePath) => ParseNavaidSet(cifpFilePath).ByIdent;

    /// <summary>
    /// The navaids of a CIFP file read two ways in one pass. <paramref name="ByIdent"/> is
    /// <see cref="ParseNavaids"/>'s one navaid per identifier. <paramref name="ByRegion"/> keeps every navaid by
    /// (identifier, ICAO region, NDB or VHF), the first record of each key winning, so a terminal NDB that duplicates an
    /// enroute one is the same entry: it tells apart the navaids that share an identifier (MF is an NDB in region K4 and
    /// another in K5).
    /// </summary>
    public sealed record CifpNavaidSet(
        IReadOnlyDictionary<string, CifpNavaid> ByIdent,
        IReadOnlyDictionary<(string Ident, string Region, bool IsNdb), CifpNavaid> ByRegion
    );

    /// <summary>
    /// Reads the navaids <see cref="ParseNavaids"/> reads, keeping besides every (identifier, region, kind) record
    /// (<see cref="CifpNavaidSet"/>).
    /// </summary>
    public static CifpNavaidSet ParseNavaidSet(string cifpFilePath)
    {
        var navaids = new Dictionary<string, CifpNavaid>(StringComparer.OrdinalIgnoreCase);
        var otherAreaNavaids = new Dictionary<string, CifpNavaid>(StringComparer.OrdinalIgnoreCase);
        var byRegion = new Dictionary<(string, string, bool), CifpNavaid>();

        foreach (string line in File.ReadLines(cifpFilePath))
        {
            if ((!TryClassifyNavaidLine(line, out string ident, out bool isNdb)) || (ParseNavaidRecord(line, isNdb) is not { } navaid))
            {
                continue;
            }

            byRegion.TryAdd((ident, navaid.Region, isNdb), navaid);
            (CifpAirportIndex.IsUsaRecord(line) ? navaids : otherAreaNavaids).TryAdd(ident, navaid);
        }

        AddMissing(navaids, otherAreaNavaids);

        Log.CIFPNavaidsParsedByIdentifierBy(navaids.Count, byRegion.Count);

        return new CifpNavaidSet(navaids, byRegion);
    }

    // The enroute waypoint record's waypoint type (ARINC 424 field 5.42, 1-based columns 27-29) at index 26: W an RNAV
    // waypoint, C a combined named intersection and RNAV waypoint, R a named intersection, V a VFR waypoint, else blank.
    private const int EnrouteWaypointTypeIndex = 26;
    private const char RnavWaypointType = 'W';

    /// <summary>
    /// Parses enroute waypoint records (section EA, any area: "SUSAEAENRT", "SPACEAENRT", …) into identifier → waypoint
    /// type, the first character of the ARINC 424 waypoint type field (columns 27-29): W an RNAV waypoint, C a combined
    /// named intersection and RNAV waypoint, R a named intersection, V a VFR waypoint, blank when it codes none. An
    /// identifier keeps the first type it gets that is not W, so a fix with a C or R record anywhere is not reported as
    /// RNAV-only.
    /// </summary>
    public static IReadOnlyDictionary<string, char> ParseEnrouteWaypointTypes(string cifpFilePath)
    {
        var types = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in File.ReadLines(cifpFilePath))
        {
            if (!TryClassifyEnrouteWaypointLine(line, out string ident))
            {
                continue;
            }

            if (!types.TryGetValue(ident, out char existing) || (existing == RnavWaypointType))
            {
                types[ident] = line[EnrouteWaypointTypeIndex];
            }
        }

        Log.CIFPEnrouteWaypointTypesParsed(types.Count);

        return types;
    }

    /// <summary>
    /// Whether <paramref name="line"/> is an enroute waypoint primary record of any area: section E (column 5), subsection
    /// A (column 6) and a continuation record number of 0 or 1 (column 22). <paramref name="ident"/> is its identifier
    /// (columns 14-18).
    /// </summary>
    private static bool TryClassifyEnrouteWaypointLine(string line, out string ident)
    {
        if ((line.Length < 50) || (line[0] != 'S') || (line[4] != 'E') || (line[5] != 'A') || (line[21] is not ('0' or '1')))
        {
            ident = "";
            return false;
        }

        ident = line[13..18].Trim();
        return ident.Length > 0;
    }

    /// <summary>
    /// Whether <paramref name="line"/> is a navaid record: section D (VHF "SUSAD " and NDB "SUSADB") or a terminal NDB
    /// (section PN, "SUSAPN"), of any area ("SPACD", "SCANPN", …), which share the enroute NDB record layout.
    /// <paramref name="ident"/> is its identifier (columns 14-18), <paramref name="isNdb"/> whether it is an NDB.
    /// </summary>
    private static bool TryClassifyNavaidLine(string line, out string ident, out bool isNdb)
    {
        bool isTerminalNdb = CifpAirportIndex.IsAirportRecord(line) && (line.Length > 5) && (line[5] == 'N');
        if ((line.Length < 50) || !(isTerminalNdb || CifpAirportIndex.IsNavaidRecord(line)))
        {
            ident = "";
            isNdb = false;
            return false;
        }

        ident = line[13..18].Trim();
        isNdb = isTerminalNdb || (line[5] == 'B');
        return ident.Length > 0;
    }

    /// <summary>
    /// One navaid primary record. Its position is the VOR's (columns 33-51) when the record has a VOR, else the DME's
    /// (columns 56-74), which a standalone TACAN, DME or ILS/DME carries in place of a VOR position; null when the record holds
    /// neither.
    /// </summary>
    internal static CifpNavaid? ParseNavaidRecord(string line, bool isNdb)
    {
        int latStart = NavaidPositionStart(line);
        if (latStart < 0)
        {
            Log.CIFPNavaidRecordWithoutAVOR(line);
            return null;
        }

        double? lat = ParseArinc424Latitude(line.AsSpan(latStart, 9));
        double? lon = ParseArinc424Longitude(line.AsSpan(latStart + 9, 10));
        if (lat is null || lon is null)
        {
            return null;
        }

        string name = line.Length >= 123 ? line[93..123].Trim() : "";
        // Navaid class (ARINC 424 field 5.35) lives at fixed columns 27–32. Used to spell the facility type in pilot speech
        // and to tell a NAVAID that gives both a radial and a DME (which may anchor an FRD) from a plain VOR or a standalone DME.
        ReadOnlySpan<char> navClass = line.Length >= 32 ? line.AsSpan(27, 5) : default;
        if (ClassifyNavaid(isNdb, navClass) is not { } type)
        {
            Log.CIFPNavaidRecordWithNoVOR(line);
            return null;
        }

        // Station declination (VHF field 5.66) / NDB magnetic variation (field 5.39) at columns 75-79.
        double? stationDeclination = line.Length >= 79 ? ParseArinc424MagneticVariation(line.AsSpan(74, 5)) : null;
        NavaidCapability capabilities = NavaidCapabilities.FromClass(isNdb, navClass);
        NavaidServiceVolume serviceVolume = NavaidServiceVolumes.FromClass(isNdb, navClass);
        string region = line[19..21].Trim();
        return new CifpNavaid(lat.Value, lon.Value, name, type, stationDeclination, IsDomesticRegion(line), capabilities, serviceVolume, region);
    }

    // VOR latitude (ARINC 424 field 5.36) at index 32, DME latitude (field 5.36 of the DME) at index 55; each a 9-char
    // latitude then a 10-char longitude.
    private const int VorPositionStart = 32;
    private const int DmePositionStart = 55;

    /// <summary>The index of the record's position: the VOR's when it has one, else the DME's; -1 when it holds neither.</summary>
    private static int NavaidPositionStart(string line)
    {
        foreach (int start in (ReadOnlySpan<int>)[VorPositionStart, DmePositionStart])
        {
            if ((line.Length >= start + 19) && (line[start] is 'N' or 'S'))
            {
                return start;
            }
        }

        return -1;
    }

    /// <summary>
    /// The US ICAO regions besides the K1-K7 CONUS ones: Alaska, Hawaii, Guam and the Marianas, Midway, Wake, Puerto Rico and
    /// the US Virgin Islands. The USA area also files a few foreign records (Bahamas MY, Bermuda TX), so the area code does
    /// not decide this.
    /// </summary>
    private static readonly HashSet<string> NonConusUsRegions = new(StringComparer.Ordinal) { "PA", "PH", "PG", "PM", "PW", "TJ", "TI" };

    /// <summary>Whether a navaid record's ICAO region (columns 20-21) is a US region (see <see cref="NonConusUsRegions"/>).</summary>
    private static bool IsDomesticRegion(string line)
    {
        string region = line[19..21];
        return (region[0] == 'K') || NonConusUsRegions.Contains(region);
    }

    /// <summary>
    /// Classifies a CIFP navaid into a spoken facility type ("VOR", "VORTAC", "TACAN", "DME", "ILS/DME", "NDB").
    /// Section DB (sub_code 'B') and section PN are NDBs. For VHF navaids the ARINC 424 class field encodes the
    /// VOR presence in char 0 ('V') and the colocated ranging facility in char 1. With a VOR, 'T'/'M' (TACAN)
    /// yields VORTAC and 'D' (DME) a plain VOR/DME spoken simply as "VOR". Without one, 'T'/'M' is a standalone
    /// (or military) TACAN, 'D' a standalone DME and 'I' the DME of an ILS. A record with no VOR and none of those
    /// ranging facilities is null: there is no facility type to name it by, and it is never spoken as a "VOR".
    /// </summary>
    internal static string? ClassifyNavaid(bool isNdb, ReadOnlySpan<char> navClass)
    {
        if (isNdb)
        {
            return "NDB";
        }

        char vor = navClass.Length > 0 ? navClass[0] : ' ';
        char ranging = navClass.Length > 1 ? navClass[1] : ' ';

        if (vor == 'V')
        {
            return ranging is 'T' or 'M' ? "VORTAC" : "VOR";
        }

        return ranging switch
        {
            'T' or 'M' => "TACAN",
            'D' => "DME",
            'I' => "ILS/DME",
            _ => null,
        };
    }

    /// <summary>
    /// Reads the airport reference (PA) record's magnetic variation of record — the declination the
    /// published procedure courses were charted against, in east-positive degrees. Returns null when
    /// the airport record is absent or marked true-oriented. Converting published magnetic courses with
    /// this variation (rather than the current WMM declination) keeps them aligned with the runways
    /// they were drawn for; the two drift apart as the live magnetic field changes across AIRAC epochs.
    /// </summary>
    public static double? ParseAirportMagneticVariation(string cifpFilePath, string airportIcao)
    {
        string normalizedIcao = airportIcao.ToUpperInvariant().PadRight(4);

        foreach (string line in CifpAirportIndex.ReadAirportLines(cifpFilePath, normalizedIcao))
        {
            // PA = airport reference point (subsection A). These records are shorter than the
            // ~130-char procedure records, so they don't share the approach parser's length gate.
            if (line.Length < 56 || !CifpAirportIndex.IsAirportRecord(line) || line[12] != 'A')
            {
                continue;
            }

            if (!line[6..10].Equals(normalizedIcao, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return ParseArinc424MagneticVariation(line.AsSpan(51, 5));
        }

        return null;
    }

    /// <summary>
    /// Parses an ARINC 424 magnetic-variation field: a hemisphere char (E/W, or T for a true-oriented
    /// airport, G for a grid-oriented VHF station) followed by four digits giving degrees to a tenth — e.g.
    /// <c>"E0030"</c> = +3.0°, <c>"W0110"</c> = -11.0°. East is positive (true = magnetic + variation); T and G read
    /// as 0, as cifparse's field 5.66 does. Null on a malformed field.
    /// </summary>
    internal static double? ParseArinc424MagneticVariation(ReadOnlySpan<char> field)
    {
        if (field.Length < 5 || !int.TryParse(field[1..5], out int tenths))
        {
            return null;
        }

        double magnitude = tenths / 10.0;
        return field[0] switch
        {
            'E' => magnitude,
            'W' => -magnitude,
            'T' or 'G' => 0.0,
            _ => null,
        };
    }

    internal static double? ParseArinc424Latitude(ReadOnlySpan<char> s)
    {
        if (s.Length < 9)
        {
            return null;
        }

        char hemisphere = s[0];
        if (hemisphere is not ('N' or 'S'))
        {
            return null;
        }

        if (
            !int.TryParse(s[1..3], out int deg)
            || !int.TryParse(s[3..5], out int min)
            || !int.TryParse(s[5..7], out int sec)
            || !int.TryParse(s[7..9], out int hundredths)
        )
        {
            return null;
        }

        double result = deg + min / 60.0 + (sec + hundredths / 100.0) / 3600.0;
        return hemisphere == 'S' ? -result : result;
    }

    internal static double? ParseArinc424Longitude(ReadOnlySpan<char> s)
    {
        if (s.Length < 10)
        {
            return null;
        }

        char hemisphere = s[0];
        if (hemisphere is not ('E' or 'W'))
        {
            return null;
        }

        if (
            !int.TryParse(s[1..4], out int deg)
            || !int.TryParse(s[4..6], out int min)
            || !int.TryParse(s[6..8], out int sec)
            || !int.TryParse(s[8..10], out int hundredths)
        )
        {
            return null;
        }

        double result = deg + min / 60.0 + (sec + hundredths / 100.0) / 3600.0;
        return hemisphere == 'W' ? -result : result;
    }

    private sealed record FafCandidate(string Airport, string Runway, string FafFix, int Priority);
}

/// <summary>
/// Result of parsing a CIFP file: FAF fix names per runway
/// and terminal waypoint coordinates.
/// </summary>
public sealed class CifpParseResult(
    Dictionary<(string Airport, string Runway), string> fafFixes,
    Dictionary<string, (double Lat, double Lon)> terminalWaypoints
)
{
    /// <summary>
    /// (airport FAA ID, runway ID) → FAF fix identifier.
    /// </summary>
    public Dictionary<(string Airport, string Runway), string> FafFixes { get; } = fafFixes;

    /// <summary>
    /// Fix identifier → (lat, lon) for terminal waypoints.
    /// </summary>
    public Dictionary<string, (double Lat, double Lon)> TerminalWaypoints { get; } = terminalWaypoints;
}

internal static partial class CifpParserLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "CIFP parsed: {Approaches} approach records, {Waypoints} waypoint records, {FafCount} FAF fixes, {WpCount} terminal waypoints"
    )]
    internal static partial void CIFPParsedApproachRecordsWaypointRecords(
        this ILogger logger,
        int approaches,
        int waypoints,
        int fafCount,
        int wpCount
    );

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP terminal waypoints for {Airport}: {Count} parsed")]
    internal static partial void CIFPTerminalWaypointsForParsed(this ILogger logger, string airport, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP approaches for {Airport}: {Count} procedures parsed")]
    internal static partial void CIFPApproachesForProceduresParsed(this ILogger logger, string airport, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP {Kind} for {Airport}: {Count} procedures parsed")]
    internal static partial void CIFPForProceduresParsed(this ILogger logger, string kind, string airport, int count);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "CIFP localizer {Airport} {Localizer}: a later record's declination {Later} ignored, keeping {First}"
    )]
    internal static partial void CIFPLocalizerALaterRecordS(this ILogger logger, string airport, string localizer, double later, double first);

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP navaids parsed: {Count} by identifier, {Records} by region")]
    internal static partial void CIFPNavaidsParsedByIdentifierBy(this ILogger logger, int count, int records);

    [LoggerMessage(Level = LogLevel.Information, Message = "CIFP enroute waypoint types parsed: {Count}")]
    internal static partial void CIFPEnrouteWaypointTypesParsed(this ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Debug, Message = "CIFP navaid record without a VOR or DME position skipped: {Line}")]
    internal static partial void CIFPNavaidRecordWithoutAVOR(this ILogger logger, string line);

    [LoggerMessage(Level = LogLevel.Debug, Message = "CIFP navaid record with no VOR and an unknown ranging class skipped: {Line}")]
    internal static partial void CIFPNavaidRecordWithNoVOR(this ILogger logger, string line);
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using PR = Yaat.Sim.Commands.ParseResult<Yaat.Sim.Commands.ParsedCommand>;

namespace Yaat.Sim.Commands;

internal static partial class ApproachCommandParser
{
    /// <summary>
    /// Parses CAPP [AT|DCT fix] [CFIX alt] approachId.
    /// The approach ID is always the last token.
    /// AT fix approachId — clear approach at a fix.
    /// DCT fix approachId — direct to fix then approach.
    /// DCT fix CFIX altToken approachId — direct to fix, crossing fix altitude, then approach.
    /// </summary>
    internal static PR ParseCapp(string? arg, bool force, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new ClearedApproachCommand(null, null, force, null, null, null, null, null, null, null, null));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("CAPP requires an approach ID");
        }

        // Approach ID is always the last token
        string approachId = tokens[^1].ToUpperInvariant();

        if (tokens.Length == 1)
        {
            // Simple: CAPP ILS28R
            return PR.Ok(new ClearedApproachCommand(approachId, null, force, null, null, null, null, null, null, null, null));
        }

        string keyword = tokens[0].ToUpperInvariant();
        NavigationDatabase navDb = NavigationDatabase.Instance;

        if (keyword == "AT" && tokens.Length >= 3)
        {
            // AT fixName approachId
            string fixName = tokens[1].ToUpperInvariant();
            (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
            if (pos is null)
            {
                return PR.Fail($"fix '{fixName}' not found");
            }

            return PR.Ok(new ClearedApproachCommand(approachId, null, force, fixName, pos.Value.Lat, pos.Value.Lon, null, null, null, null, null));
        }

        if (keyword == "DCT" && tokens.Length >= 3)
        {
            // DCT fixName [CFIX altToken] approachId
            string dctFixName = tokens[1].ToUpperInvariant();
            (double Lat, double Lon)? dctPos = FlownAliasFix.Position(navDb, dctFixName, ctx);
            if (dctPos is null)
            {
                return PR.Fail($"fix '{dctFixName}' not found");
            }

            // Check for CFIX keyword: DCT fix CFIX altToken approachId (5 tokens)
            if (tokens.Length == 5 && tokens[2].Equals("CFIX", StringComparison.OrdinalIgnoreCase))
            {
                (int? crossAlt, CrossFixAltitudeType crossAltType) = ParseCfixAltitudeToken(tokens[3]);
                if (crossAlt is null)
                {
                    return PR.Fail($"invalid crossing altitude '{tokens[3]}'");
                }

                return PR.Ok(
                    new ClearedApproachCommand(
                        approachId,
                        null,
                        force,
                        null,
                        null,
                        null,
                        dctFixName,
                        dctPos.Value.Lat,
                        dctPos.Value.Lon,
                        crossAlt,
                        crossAltType
                    )
                );
            }

            // Simple DCT: DCT fixName approachId
            return PR.Ok(
                new ClearedApproachCommand(approachId, null, force, null, null, null, dctFixName, dctPos.Value.Lat, dctPos.Value.Lon, null, null)
            );
        }

        // 2 tokens: approachId airportCode (e.g., "CAPP I9 MIA")
        // Reject if second token is a known command verb (prevents greedy over-matching)
        if (tokens.Length == 2 && !CommandRegistry.AliasToCanonicType.ContainsKey(approachId))
        {
            return PR.Ok(new ClearedApproachCommand(keyword, approachId, force, null, null, null, null, null, null, null, null));
        }

        return PR.Fail($"invalid CAPP args '{arg}'");
    }

    /// <summary>
    /// Parses CAPPSI approachId [airportCode].
    /// Returns a straight-in approach clearance.
    /// </summary>
    internal static PR ParseCappSi(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("CAPPSI requires an approach ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("CAPPSI requires an approach ID");
        }

        string approachId = tokens[0].ToUpperInvariant();
        string? airport = tokens.Length > 1 ? tokens[1].ToUpperInvariant() : null;
        return PR.Ok(new ClearedApproachStraightInCommand(approachId, airport));
    }

    /// <summary>
    /// Parses JAPP approachId [airportCode].
    /// </summary>
    internal static PR ParseJapp(string? arg, bool force)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("JAPP requires an approach ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("JAPP requires an approach ID");
        }

        string approachId = tokens[0].ToUpperInvariant();
        string? airport = tokens.Length > 1 ? tokens[1].ToUpperInvariant() : null;
        return PR.Ok(new JoinApproachCommand(approachId, airport, force));
    }

    /// <summary>
    /// Parses JAPPSI approachId [airportCode].
    /// </summary>
    internal static PR ParseJappSi(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("JAPPSI requires an approach ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("JAPPSI requires an approach ID");
        }

        string approachId = tokens[0].ToUpperInvariant();
        string? airport = tokens.Length > 1 ? tokens[1].ToUpperInvariant() : null;
        return PR.Ok(new JoinApproachStraightInCommand(approachId, airport));
    }

    /// <summary>
    /// Parses JFAC approachId.
    /// </summary>
    internal static PR ParseJfac(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new JoinFinalApproachCourseCommand(null));
        }

        return PR.Ok(new JoinFinalApproachCourseCommand(arg.Trim().ToUpperInvariant()));
    }

    /// <summary>
    /// Parses the JARR overloads: <c>JARR star</c>, <c>JARR star entryFix</c>,
    /// <c>JARR star runway</c>, and <c>JARR star entryFix runway</c>. In the two-token form a
    /// runway-shaped token (e.g. <c>27</c>, <c>26R</c>) is the runway transition; anything else
    /// is the enroute entry fix. The STAR id may omit its version digit (resolved in the handler).
    /// </summary>
    internal static PR ParseJarr(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("JARR requires a STAR ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("JARR requires a STAR ID");
        }

        string starId = tokens[0].ToUpperInvariant();
        string? entryFix = null;
        string? runwayTransition = null;

        if (tokens.Length == 2)
        {
            string second = tokens[1].ToUpperInvariant();
            if (IsRunwayDesignator(second))
            {
                runwayTransition = second;
            }
            else
            {
                entryFix = second;
            }
        }
        else if (tokens.Length >= 3)
        {
            entryFix = tokens[1].ToUpperInvariant();
            runwayTransition = tokens[2].ToUpperInvariant();
        }

        return PR.Ok(new JoinStarCommand(starId, entryFix, runwayTransition));
    }

    /// <summary>
    /// True when <paramref name="token"/> looks like a runway designator (1–36 with an optional
    /// L/C/R suffix). Enroute transition / fix names never match this shape, so it cleanly
    /// separates the runway-transition argument from the entry-fix argument in <c>JARR star X</c>.
    /// </summary>
    private static bool IsRunwayDesignator(string token)
    {
        int digitLen = token.Length;
        if (digitLen > 0 && token[^1] is 'L' or 'C' or 'R')
        {
            digitLen--;
        }

        if (digitLen is < 1 or > 2)
        {
            return false;
        }

        for (int i = 0; i < digitLen; i++)
        {
            if (!char.IsDigit(token[i]))
            {
                return false;
            }
        }

        return int.TryParse(token[..digitLen], out int n) && n is >= 1 and <= 36;
    }

    internal static PR ParseJawy(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("JAWY requires an airway ID");
        }

        return PR.Ok(new JoinAirwayCommand(arg.Trim().ToUpperInvariant()));
    }

    /// <summary>
    /// Parses JRADO fixRadial — a single token where the last 3 digits are the radial
    /// and the rest is the fix name (e.g., "OAK090" → fix=OAK, radial=090).
    /// </summary>
    internal static PR ParseJrado(string? arg, FixResolutionContext ctx) => ParseRadialCommand(arg, outbound: true, ctx);

    /// <summary>
    /// Parses JRADI fixRadial — same format as JRADO but inbound.
    /// </summary>
    internal static PR ParseJradi(string? arg, FixResolutionContext ctx) => ParseRadialCommand(arg, outbound: false, ctx);

    /// <summary>
    /// Parses HOLDP fixName inboundCourse [legLength[M]] [direction] [entry] [EFC HHMM|EFC +N].
    /// The EFC pair may sit anywhere after the fix; it is stripped before the token count, so the forms below count only the rest.
    /// Flexible token counts:
    ///   3 tokens: fix course direction OR fix course leg (defaults direction=Right)
    ///   4 tokens: fix course leg direction (standard) OR fix course leg numericLeg (defaults direction=Right)
    ///   5 tokens: fix course leg direction entry
    /// Default direction is Right per 7110.65. An omitted leg is the altitude standard (AIM 5-3-8(j)(4)(a)), resolved when the
    /// hold is dispatched.
    /// </summary>
    internal static PR ParseHold(string? arg, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("HOLDP requires fix name and inbound course");
        }

        string[] allTokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (StripEfc(allTokens, out string[] tokens, out HoldEfc? efc) is { } efcError)
        {
            return PR.Fail(efcError);
        }

        if (tokens.Length < 3)
        {
            return PR.Fail("HOLDP requires fix name, inbound course, and direction/leg");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = tokens[0].ToUpperInvariant();
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            return PR.Fail($"fix '{fixName}' not found");
        }

        if (!TryParseInboundCourse(tokens[1], out int inboundCourse))
        {
            return PR.Fail($"invalid inbound course '{tokens[1]}' (001-360)");
        }

        if (TryParseHoldShape(tokens, out HoldShape shape) is { } shapeError)
        {
            return PR.Fail(shapeError);
        }

        return PR.Ok(
            new HoldingPatternCommand(
                fixName,
                pos.Value.Lat,
                pos.Value.Lon,
                inboundCourse,
                shape.LegLength,
                shape.IsMinuteBased,
                shape.Direction,
                shape.Entry,
                efc
            )
        );
    }

    private const string EfcForms = "EFC must be HHMM (0000-2359) or +minutes (1-99)";

    /// <summary>
    /// Removes the <c>EFC value</c> pair from a HOLDP's tokens (case-insensitive keyword, anywhere after the fix), leaving the rest
    /// for the token-count forms. Returns the refusal for a second EFC, an EFC with no value or an invalid value; null otherwise.
    /// </summary>
    private static string? StripEfc(string[] tokens, out string[] rest, out HoldEfc? efc)
    {
        efc = null;
        rest = tokens;
        var kept = new List<string>(tokens.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            if ((i == 0) || !tokens[i].Equals("EFC", StringComparison.OrdinalIgnoreCase))
            {
                kept.Add(tokens[i]);
                continue;
            }

            if (efc is not null)
            {
                return $"duplicate EFC: {EfcForms}";
            }

            if (i + 1 >= tokens.Length)
            {
                return $"EFC needs a time: {EfcForms}";
            }

            i++;
            efc = ParseEfcValue(tokens[i]);
            if (efc is null)
            {
                return $"invalid EFC '{tokens[i]}': {EfcForms}";
            }
        }

        rest = [.. kept];
        return null;
    }

    /// <summary>An EFC value: four-digit HHMM (0000-2359, MM under 60) or <c>+minutes</c> (1-99); null when it is neither.</summary>
    private static HoldEfc? ParseEfcValue(string value)
    {
        if (value.StartsWith('+'))
        {
            bool isMinutes = int.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int minutes);
            return (isMinutes && (minutes is >= 1 and <= 99)) ? HoldEfc.InMinutes(minutes) : null;
        }

        if ((value.Length != 4) || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int hhmm))
        {
            return null;
        }

        return ((hhmm / 100 <= 23) && (hhmm % 100 < 60)) ? HoldEfc.AtZulu(hhmm) : null;
    }

    private static bool TryParseInboundCourse(string token, out int inboundCourse) =>
        int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out inboundCourse) && (inboundCourse >= 1) && (inboundCourse <= 360);

    /// <summary>A HOLDP's leg, direction and entry, as its token count decides them.</summary>
    private readonly record struct HoldShape(TurnDirection Direction, double? LegLength, bool IsMinuteBased, HoldingEntry? Entry);

    /// <summary>
    /// Reads the leg, direction and entry from a HOLDP's tokens (fix and course first, EFC stripped): 3 tokens are
    /// direction or leg; 4 or more are leg, then direction (a numeric one keeps Right), then entry. Returns the refusal, or null.
    /// </summary>
    private static string? TryParseHoldShape(string[] tokens, out HoldShape shape)
    {
        // Defaults: right turns per 7110.65; an omitted leg is the altitude standard, resolved at dispatch.
        shape = new HoldShape(TurnDirection.Right, null, true, null);
        if (tokens.Length == 3)
        {
            // 3 tokens: fix course (direction | leg)
            if (TryParseDirection(tokens[2], out TurnDirection dir3))
            {
                shape = shape with { Direction = dir3 };
                return null;
            }

            if (TryParseLeg(tokens[2], out double leg3, out bool min3))
            {
                shape = shape with { LegLength = leg3, IsMinuteBased = min3 };
                return null;
            }

            return $"invalid hold direction or leg '{tokens[2]}'";
        }

        // Token[2] is always leg
        if (!TryParseLeg(tokens[2], out double explicitLeg, out bool explicitIsMinuteBased))
        {
            return $"invalid hold leg length '{tokens[2]}'";
        }

        // Token[3] is direction (or numeric → default direction Right); token[4] is entry if present
        TurnDirection direction = TryParseDirection(tokens[3], out TurnDirection dir4) ? dir4 : TurnDirection.Right;
        HoldingEntry? entry = tokens.Length >= 5 ? ParseEntry(tokens[4]) : null;
        shape = new HoldShape(direction, explicitLeg, explicitIsMinuteBased, entry);
        return null;
    }

    private static bool TryParseDirection(string token, out TurnDirection direction)
    {
        string upper = token.ToUpperInvariant();
        if (upper is "R" or "RIGHT")
        {
            direction = TurnDirection.Right;
            return true;
        }

        if (upper is "L" or "LEFT")
        {
            direction = TurnDirection.Left;
            return true;
        }

        direction = default;
        return false;
    }

    private static bool TryParseLeg(string token, out double legLength, out bool isMinuteBased)
    {
        string upper = token.ToUpperInvariant();
        isMinuteBased = upper.EndsWith('M');
        string valueStr = isMinuteBased ? upper[..^1] : upper;
        if (
            double.TryParse(valueStr, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out legLength)
            && double.IsFinite(legLength)
            && legLength > 0
        )
        {
            return true;
        }

        legLength = 0;
        isMinuteBased = false;
        return false;
    }

    private static HoldingEntry? ParseEntry(string token)
    {
        return token.ToUpperInvariant() switch
        {
            "D" => HoldingEntry.Direct,
            "T" => HoldingEntry.Teardrop,
            "P" => HoldingEntry.Parallel,
            _ => null,
        };
    }

    /// <summary>
    /// Parses PTAC/PTACF [[L|R]heading|PH] [altitude|PA] [approachId]. An L or R glued before the heading forces the turn
    /// direction ("PTAC L240 030 ILS28R"); it is refused with PH, which issues no new vector.
    /// Supports flexible token counts with PH (present heading) and PA (present altitude). PH keeps
    /// the last assigned heading while the aircraft is on no navigation route and still steering to
    /// it, even mid-turn; otherwise it takes the present heading.
    /// Examples: "PTAC 280 025 ILS30", "PTAC PH PA ILS30", "PTAC PH PA", "PTAC 280 025", "PTAC".
    /// When <paramref name="forced"/> is true, error messages use the "PTACF" label.
    /// </summary>
    internal static PR ParsePtac(string? arg, bool forced)
    {
        string verb = forced ? "PTACF" : "PTAC";

        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new PositionTurnAltitudeClearanceCommand(null, null, null, null, forced));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (tokens.Length < 2 || tokens.Length > 3)
        {
            return PR.Fail($"{verb} requires [[L|R]heading|PH] [altitude|PA] [approachId]");
        }

        // Token 0: heading — integer 1-360, L or R glued before one (the turn direction), or PH
        MagneticHeading? heading = null;
        TurnDirection? direction = null;
        if (!tokens[0].Equals("PH", StringComparison.OrdinalIgnoreCase))
        {
            (direction, string headingText) = SplitPtacTurnDirection(tokens[0]);
            if ((direction is not null) && headingText.Equals("PH", StringComparison.OrdinalIgnoreCase))
            {
                return PR.Fail($"{verb} turn direction needs a heading, not PH");
            }

            if (!int.TryParse(headingText, NumberStyles.None, CultureInfo.InvariantCulture, out int h) || (h < 1) || (h > 360))
            {
                return PR.Fail($"invalid {verb} heading '{tokens[0]}' (expected 1-360, L or R plus 1-360, or PH)");
            }

            heading = new MagneticHeading(h);
        }

        // Token 1: altitude — hundreds or PA
        int? altitude;
        if (tokens[1].Equals("PA", StringComparison.OrdinalIgnoreCase))
        {
            altitude = null;
        }
        else
        {
            altitude = AltitudeResolver.Resolve(tokens[1]);
            if (altitude is null)
            {
                return PR.Fail($"invalid {verb} altitude '{tokens[1]}' (expected altitude in hundreds or PA)");
            }
        }

        // Token 2: approachId (optional)
        string? approachId = tokens.Length == 3 ? tokens[2].ToUpperInvariant() : null;

        return PR.Ok(new PositionTurnAltitudeClearanceCommand(heading, direction, altitude, approachId, forced));
    }

    /// <summary>
    /// Splits a PTAC heading token's leading <c>L</c> or <c>R</c> (any case) off as the turn direction; a token without one
    /// has no direction and is returned whole.
    /// </summary>
    private static (TurnDirection? Direction, string Heading) SplitPtacTurnDirection(string token) =>
        char.ToUpperInvariant(token[0]) switch
        {
            'L' => (TurnDirection.Left, token[1..]),
            'R' => (TurnDirection.Right, token[1..]),
            _ => (null, token),
        };

    /// <summary>
    /// Parses CVIA [altitude], the altitude read by <see cref="AltitudeResolver.Resolve"/>.
    /// Example: "CVIA" or "CVIA 190"
    /// </summary>
    internal static PR ParseCvia(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new ClimbViaCommand(null));
        }

        if (AltitudeResolver.Resolve(arg.Trim()) is not { } altitude)
        {
            return PR.Fail($"invalid CVIA altitude '{arg}'");
        }

        return PR.Ok(new ClimbViaCommand(altitude));
    }

    /// <summary>
    /// Parses DVIA [altitude] or DVIA SPD &lt;speed&gt; &lt;fix&gt;.
    /// Example: "DVIA", "DVIA 040", "DVIA SPD 230 GOSHI"
    /// </summary>
    internal static PR ParseDvia(string? arg, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Ok(new DescendViaCommand(null));
        }

        string[] parts = arg.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // DVIA SPD <speed> [fix]
        if (parts.Length >= 2 && parts[0].Equals("SPD", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(parts[1], out int speed) || speed <= 0)
            {
                return PR.Fail($"invalid DVIA speed '{parts[1]}'");
            }

            if (parts.Length < 3)
            {
                return PR.Ok(new DescendViaCommand(null, speed));
            }

            string fixName = parts[2].ToUpperInvariant();
            NavigationDatabase navDb = NavigationDatabase.Instance;
            (double Lat, double Lon)? fixPos = FlownAliasFix.Position(navDb, fixName, ctx);
            if (fixPos is null)
            {
                return PR.Fail($"fix '{fixName}' not found");
            }

            return PR.Ok(new DescendViaCommand(null, speed, fixName, fixPos.Value.Lat, fixPos.Value.Lon));
        }

        // An altitude as AltitudeResolver reads it (040 = 4,000 ft)
        if (AltitudeResolver.Resolve(parts[0]) is { } altitude)
        {
            return PR.Ok(new DescendViaCommand(altitude));
        }

        // A token shaped like an altitude (a leading digit or +, or AIRPORT+digits) that does not resolve is a bad altitude
        if (char.IsAsciiDigit(parts[0][0]) || (parts[0][0] == '+') || AltitudeResolver.IsAltitudeShape(parts[0]))
        {
            return PR.Fail($"invalid DVIA altitude '{parts[0]}'");
        }

        // Anything else is a STAR name (e.g., "DVIA HHOOD5" = join STAR + descend via)
        return PR.Ok(new JoinStarCommand(parts[0].ToUpperInvariant(), parts.Length > 1 ? parts[1].ToUpperInvariant() : null, null));
    }

    /// <summary>
    /// Parses DVXM &lt;speed&gt; [fix]: descend via, except maintain a speed until a fix (with no fix, until ATC changes it). The speed
    /// is knots IAS or a Mach number ("M.78" or ".78"). Example: "DVXM 250 SUNOL", "DVXM 250", "DVXM M.78 SUNOL".
    /// </summary>
    internal static PR ParseDvxm(string? arg, FixResolutionContext ctx)
    {
        string[] parts = (arg ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if ((parts.Length == 0) || (parts.Length > 2))
        {
            return PR.Fail("DVXM expects a speed and an optional fix, e.g. DVXM 250 SUNOL");
        }

        (int? speed, double? mach, string? error) = ParseDvxmSpeed(parts[0]);
        if (error is not null)
        {
            return PR.Fail(error);
        }

        if (parts.Length == 1)
        {
            return PR.Ok(new DescendViaExceptSpeedCommand(speed, mach, null, null, null));
        }

        string fixName = parts[1].ToUpperInvariant();
        (double Lat, double Lon)? fixPos = FlownAliasFix.Position(NavigationDatabase.Instance, fixName, ctx);
        if (fixPos is null)
        {
            return PR.Fail($"fix '{fixName}' not found");
        }

        return PR.Ok(new DescendViaExceptSpeedCommand(speed, mach, fixName, fixPos.Value.Lat, fixPos.Value.Lon));
    }

    /// <summary>DVXM's speed token: whole knots, or a Mach number written with an M prefix or a decimal point.</summary>
    private static (int? Speed, double? Mach, string? Error) ParseDvxmSpeed(string token)
    {
        if (int.TryParse(token, out int knots))
        {
            return (knots > 0) ? (knots, null, null) : (null, null, $"invalid DVXM speed '{token}'");
        }

        bool machPrefix = token.StartsWith('M') || token.StartsWith('m');
        if (!machPrefix && !token.Contains('.'))
        {
            return (null, null, $"invalid DVXM speed '{token}'");
        }

        return CommandParser.ParseMach(machPrefix ? token[1..] : token).Value is MachCommand parsed
            ? (null, parsed.MachNumber, null)
            : (null, null, $"invalid DVXM Mach number '{token}'");
    }

    /// <summary>
    /// Parses CFIX fixName [A|B|AT]altitudeHundreds [speed].
    /// Accepts: "CFIX SUNOL A040", "CFIX SUNOL 040 250", "CFIX SUNOL AT 360"
    /// The "AT" keyword form splits altitude into a separate token.
    /// </summary>
    internal static PR ParseCfix(string? arg, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("CFIX requires fix name and altitude");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
        {
            return PR.Fail("CFIX requires fix name and altitude");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = tokens[0].ToUpperInvariant();
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            return PR.Fail($"fix '{fixName}' not found");
        }

        int altTokenIndex = 1;
        int? altitude;
        CrossFixAltitudeType altType;

        // "CFIX SCTRR AT 360" — explicit AT keyword separates fix from altitude
        if (tokens[1].Equals("AT", StringComparison.OrdinalIgnoreCase) && tokens.Length >= 3)
        {
            altTokenIndex = 2;
            (altitude, _) = ParseCfixAltitudeToken(tokens[2]);
            if (altitude is null)
            {
                return PR.Fail($"invalid CFIX altitude '{tokens[2]}'");
            }

            altType = CrossFixAltitudeType.At;
        }
        else
        {
            (altitude, altType) = ParseCfixAltitudeToken(tokens[1]);
            if (altitude is null)
            {
                return PR.Fail($"invalid CFIX altitude '{tokens[1]}'");
            }
        }

        int? speed = null;
        if (tokens.Length > altTokenIndex + 1 && int.TryParse(tokens[altTokenIndex + 1], out int parsedSpeed) && parsedSpeed > 0)
        {
            speed = parsedSpeed;
        }

        return PR.Ok(new CrossFixCommand(fixName, pos.Value.Lat, pos.Value.Lon, altitude.Value, altType, speed));
    }

    /// <summary>
    /// Parses DEPART fixName heading.
    /// Example: "DEPART SUNOL 270"
    /// </summary>
    internal static PR ParseDepart(string? arg, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("DEPART requires fix name and heading");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length != 2)
        {
            return PR.Fail("DEPART requires exactly fix name and heading");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = tokens[0].ToUpperInvariant();
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            return PR.Fail($"fix '{fixName}' not found");
        }

        if (!int.TryParse(tokens[1], out int heading) || heading < 1 || heading > 360)
        {
            return PR.Fail($"invalid DEPART heading '{tokens[1]}'");
        }

        return PR.Ok(new DepartFixCommand(fixName, pos.Value.Lat, pos.Value.Lon, new MagneticHeading(heading)));
    }

    /// <summary>
    /// Parses APPS [airportCode].
    /// </summary>
    internal static ParsedCommand ParseApps(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return new ListApproachesCommand(null);
        }

        return new ListApproachesCommand(arg.Trim().ToUpperInvariant());
    }

    /// <summary>
    /// Parses <c>CVA [runway] [airport] [LEFT|RIGHT] [FOLLOW callsign]</c>, with an "at or above" floor token (<c>A025</c>, or
    /// <c>025</c> when a runway comes first) anywhere after the first argument, unless it is a known airport.
    /// The runway (digits with an optional L/R/C) comes first when given; any other non-keyword token in the leading slots is the airport, so <c>CVA OAK</c> is the
    /// airport-level visual, bare <c>CVA</c> is the airport-level visual to the destination, and an airport ahead of the
    /// runway (<c>CVA OAK 28R</c>) or a second airport is refused.
    /// </summary>
    internal static PR ParseCva(string? arg, bool force)
    {
        if (StartsWithRunway(arg))
        {
            return PatternFloorToken.TryStripWithBareFloor(arg, out string? rest, out double? floorFt, out string? error, IsKnownAirport)
                ? ParseCvaArguments(rest, force, floorFt)
                : PR.Fail(error);
        }

        return PatternFloorToken.TryStrip(arg, out string? others, out double? prefixedFloorFt, out string? floorError, IsKnownAirport)
            ? ParseCvaArguments(others, force, prefixedFloorFt)
            : PR.Fail(floorError);
    }

    /// <summary>
    /// The first CVA argument is a runway, which opens the bare floor slot (<c>CVA 29R 025</c>); after an airport a bare number
    /// stays a runway out of order (<c>CVA OAK 30</c>).
    /// </summary>
    private static bool StartsWithRunway(string? arg)
    {
        string[] tokens = (arg ?? "").Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        return (tokens.Length > 0) && CvaRunwayRegex().IsMatch(tokens[0]);
    }

    /// <summary>A known airport identifier (<c>A39</c>), which a CVA reads as its airport, never as an "at or above" floor.</summary>
    private static bool IsKnownAirport(string token) => NavigationDatabase.Instance.GetAirportPosition(token) is not null;

    /// <summary>The CVA arguments once the "at or above" floor token (<see cref="PatternFloorToken"/>) is out of them.</summary>
    private static PR ParseCvaArguments(string? arg, bool force, double? floorFt)
    {
        string verb = force ? "CVAF" : "CVA";
        string[] tokens = (arg ?? "").ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int keywordStart = Array.FindIndex(tokens, t => t is "LEFT" or "RIGHT" or "FOLLOW");
        string[] leading = keywordStart < 0 ? tokens : tokens[..keywordStart];
        if (!TryReadCvaRunwayAndAirport(leading, verb, out string? runwayId, out string? airport, out string? error))
        {
            return PR.Fail(error);
        }

        PatternDirection? direction = null;
        string? followCallsign = null;
        for (int i = leading.Length; i < tokens.Length; i++)
        {
            if (tokens[i] == "LEFT")
            {
                direction = PatternDirection.Left;
            }
            else if (tokens[i] == "RIGHT")
            {
                direction = PatternDirection.Right;
            }
            else if ((tokens[i] == "FOLLOW") && (i + 1 < tokens.Length))
            {
                followCallsign = tokens[i + 1];
                break;
            }
        }

        return PR.Ok(new ClearedVisualApproachCommand(runwayId, airport, direction, followCallsign, force, floorFt));
    }

    /// <summary>
    /// The tokens ahead of the first keyword: none, a runway, a runway then an airport, or an airport alone.
    /// </summary>
    private static bool TryReadCvaRunwayAndAirport(
        string[] leading,
        string verb,
        out string? runwayId,
        out string? airport,
        [NotNullWhen(false)] out string? error
    )
    {
        runwayId = null;
        airport = null;
        error = null;
        int next = 0;
        if ((leading.Length > 0) && CvaRunwayRegex().IsMatch(leading[0]))
        {
            runwayId = leading[0];
            next = 1;
        }

        if (next < leading.Length)
        {
            airport = leading[next];
            next++;
        }

        if (next < leading.Length)
        {
            error = CvaRunwayRegex().IsMatch(leading[next])
                ? $"{verb} takes the runway before the airport: {verb} {leading[next]} {airport}"
                : $"Unexpected {verb} argument '{leading[next]}'; expected {verb} [runway] [airport] [LEFT|RIGHT] [floor] [FOLLOW callsign]";
            return false;
        }

        return true;
    }

    [GeneratedRegex(@"^\d{1,2}[LRC]?$")]
    private static partial Regex CvaRunwayRegex();

    /// <summary>
    /// Shared parser for radial commands (JRADO and JRADI).
    /// Splits a single token like "OAK090" into fix name + radial.
    /// </summary>
    private static PR ParseRadialCommand(string? arg, bool outbound, FixResolutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(arg))
        {
            return PR.Fail("radial command requires fixRadial (e.g., OAK090)");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string token = arg.Trim().ToUpperInvariant();

        // Minimum length: 2-char fix + 3-digit radial = 5 chars
        if (token.Length < 5)
        {
            return PR.Fail($"invalid radial format '{arg}' (too short)");
        }

        // Last 3 chars must be digits (radial)
        string radialStr = token[^3..];
        if (!radialStr.All(char.IsDigit))
        {
            return PR.Fail($"invalid radial format '{arg}' (last 3 chars must be digits)");
        }

        string fixName = token[..^3];
        (double Lat, double Lon)? pos = FlownAliasFix.Position(navDb, fixName, ctx);
        if (pos is null)
        {
            return PR.Fail($"fix '{fixName}' not found");
        }

        if (NavaidCapabilities.TypedCourseRefusal(navDb, fixName, ctx) is { } refusal)
        {
            return PR.Fail(refusal);
        }

        int radial = int.Parse(radialStr, CultureInfo.InvariantCulture);
        if (radial < 0 || radial > 360)
        {
            return PR.Fail($"invalid radial {radial} (expected 0-360)");
        }

        if (outbound)
        {
            return PR.Ok(new JoinRadialOutboundCommand(fixName, pos.Value.Lat, pos.Value.Lon, radial));
        }

        return PR.Ok(new JoinRadialInboundCommand(fixName, pos.Value.Lat, pos.Value.Lon, radial));
    }

    /// <summary>
    /// Parses a CFIX altitude token with optional A/B prefix.
    /// A = AtOrAbove, B = AtOrBelow, no prefix = At.
    /// The altitude reads as <see cref="AltitudeResolver.Resolve"/> reads it ("040" = 4,000 ft, "4000" = 4,000 ft,
    /// "KOAK+010" = 1,000 ft above KOAK). The whole token is tried first, so an airport whose code starts with A or B
    /// ("BFI+010") is not read as a prefix.
    /// Returns (altitude in feet, CrossFixAltitudeType); a null altitude when the token does not parse.
    /// </summary>
    internal static (int? Altitude, CrossFixAltitudeType AltType) ParseCfixAltitudeToken(string token)
    {
        if (AltitudeResolver.Resolve(token) is { } at)
        {
            return (at, CrossFixAltitudeType.At);
        }

        if ((token.Length > 1) && (token[0] is 'A' or 'B'))
        {
            CrossFixAltitudeType altType = (token[0] == 'A') ? CrossFixAltitudeType.AtOrAbove : CrossFixAltitudeType.AtOrBelow;
            return (AltitudeResolver.Resolve(token[1..]), altType);
        }

        return (null, CrossFixAltitudeType.At);
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using Yaat.Sim.Commands.Arguments;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using PR = Yaat.Sim.Commands.ParseResult<Yaat.Sim.Commands.ParsedCommand>;

namespace Yaat.Sim.Commands;

internal static partial class DepartureCommandParser
{
    /// <summary>
    /// Parses the unified CTO modifier grammar.
    /// CTO [runway] [modifier [altitude]] | CTO [runway] [heading [altitude]] | CTO [runway] [altitude]
    /// A named runway is the first argument only: one or two digits, 01 to 36, with an optional L/C/R (<c>CTO 28L</c>, <c>CTO 4</c>).
    /// When no lateral modifier is present, a bare heading is exactly three digits (001-360), and the number after it is the altitude.
    /// </summary>
    internal static PR ParseCtoArg(string? arg, FixResolutionContext ctx)
    {
        if (SplitLeadingRunway(arg) is not { } split)
        {
            return ParseCtoInstruction(arg, ctx);
        }

        PR instruction = ParseCtoInstruction(split.Remainder, ctx);
        if (instruction.Value is not ClearedForTakeoffCommand cto)
        {
            return instruction;
        }

        if ((cto.Departure.ObstacleDepartureRunway is { } odpRunway) && (odpRunway != split.Runway))
        {
            return PR.Fail(
                $"CTO names runway {RunwayIdentifier.ToDisplayDesignator(split.Runway)} and the obstacle departure of runway "
                    + RunwayIdentifier.ToDisplayDesignator(odpRunway)
            );
        }

        return PR.Ok(cto with { Runway = split.Runway });
    }

    /// <summary>
    /// The runway the first token names (<see cref="RunwayArgument.TryParse"/>, normalised) and the arguments after it (null when
    /// none), or null when the first token is not a runway.
    /// </summary>
    private static (string Runway, string? Remainder)? SplitLeadingRunway(string? arg)
    {
        string[] tokens = arg?.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries) ?? [];
        if ((tokens.Length == 0) || (RunwayArgument.TryParse(tokens[0]) is not { } runway))
        {
            return null;
        }

        return (runway, tokens.Length > 1 ? tokens[1].Trim() : null);
    }

    /// <summary>The CTO grammar after any named runway: the departure instruction, the altitude and the tower modifiers.</summary>
    private static PR ParseCtoInstruction(string? arg, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Ok(new ClearedForTakeoffCommand(new DefaultDeparture()));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        (bool cautionWakeTurbulence, bool immediate) = StripTowerModifiers(ref tokens);
        if (tokens.Length == 0)
        {
            return PR.Ok(
                new ClearedForTakeoffCommand(new DefaultDeparture()) { CautionWakeTurbulence = cautionWakeTurbulence, Immediate = immediate }
            );
        }

        string mod = tokens[0].ToUpperInvariant();

        // Special case: TLDCT/TRDCT/DCT require a fix name (and optional altitude after)
        if (mod is "TLDCT" or "TRDCT" or "DCT")
        {
            TurnDirection? direction = mod switch
            {
                "TLDCT" => (TurnDirection?)TurnDirection.Left,
                "TRDCT" => TurnDirection.Right,
                _ => null,
            };
            return WithModifiers(ParseCtoDct(tokens, direction, ctx), cautionWakeTurbulence, immediate);
        }

        // Try to parse as a named modifier (MRC, MRD, RH, OC, H270, etc.)
        DepartureInstruction? departure = ParseCtoModifier(mod);

        // For closed traffic: CTO MLT [runway] [altitude]
        if (departure is ClosedTrafficDeparture ct)
        {
            return WithModifiers(ParseCtoClosedTraffic(ct, tokens), cautionWakeTurbulence, immediate);
        }

        if (departure is not null)
        {
            if (!TryResolveTrailingAltitude(tokens, consumed: 1, "CTO", out int? alt, out string? error))
            {
                return PR.Fail(error);
            }

            return PR.Ok(new ClearedForTakeoffCommand(departure, alt) { CautionWakeTurbulence = cautionWakeTurbulence, Immediate = immediate });
        }

        if (TryParseObstacleDeparture(tokens) is { } obstacle)
        {
            return WithModifiers(obstacle, cautionWakeTurbulence, immediate);
        }

        // Bare number: a three-digit heading (001-360), then the altitude. One or two digits are a runway, named only first.
        if (TryParseThreeDigitHeading(mod) is { } bareHeading)
        {
            if (!TryResolveTrailingAltitude(tokens, consumed: 1, "CTO", out int? alt, out string? error))
            {
                return PR.Fail(error);
            }

            return PR.Ok(
                new ClearedForTakeoffCommand(new FlyHeadingDeparture(bareHeading, null), alt)
                {
                    CautionWakeTurbulence = cautionWakeTurbulence,
                    Immediate = immediate,
                }
            );
        }

        return PR.Fail($"CTO does not understand '{arg}'");
    }

    /// <summary>
    /// The obstacle departure forms, <c>ODP{runway} [TL|TR] [heading] [altitude]</c> and <c>VCOA{runway} [TL|TR] [altitude]</c>, with
    /// the command's runway set to the procedure's; null when the first token is neither. A heading after <c>ODP{runway}</c> is
    /// exactly three digits (001-360), as the bare CTO heading is.
    /// </summary>
    private static PR? TryParseObstacleDeparture(string[] tokens)
    {
        Match match = ObstacleDepartureToken().Match(tokens[0]);
        if (!match.Success)
        {
            return null;
        }

        if (RunwayArgument.TryParse(match.Groups[2].Value) is not { } runway)
        {
            return PR.Fail($"CTO does not understand '{tokens[0]}' — expected ODP or VCOA and a runway (ODP30, VCOA28R)");
        }

        bool isOdp = match.Groups[1].Value.Equals("ODP", StringComparison.OrdinalIgnoreCase);
        (TurnDirection? turn, MagneticHeading? heading, int consumed) = ReadObstacleModifiers(tokens, isOdp);
        if (!TryResolveTrailingAltitude(tokens, consumed, "CTO", out int? alt, out string? error))
        {
            return PR.Fail(error);
        }

        DepartureInstruction departure = isOdp ? new OdpDeparture(runway, heading, turn) : new VcoaDeparture(runway, turn);
        return PR.Ok(new ClearedForTakeoffCommand(departure, alt) { Runway = runway });
    }

    /// <summary>
    /// What follows the procedure token: the controller's turn (<c>TL</c>/<c>TR</c>, only right after it), then for an obstacle
    /// departure a three-digit heading; with how many tokens, the procedure token included, they take.
    /// </summary>
    private static (TurnDirection? Turn, MagneticHeading? Heading, int Consumed) ReadObstacleModifiers(string[] tokens, bool isOdp)
    {
        int consumed = 1;
        TurnDirection? turn = (tokens.Length > consumed) ? ObstacleTurnToken(tokens[consumed]) : null;
        if (turn is not null)
        {
            consumed++;
        }

        MagneticHeading? heading = (isOdp && (tokens.Length > consumed)) ? TryParseThreeDigitHeading(tokens[consumed]) : null;
        if (heading is not null)
        {
            consumed++;
        }

        return (turn, heading, consumed);
    }

    /// <summary>The turn a <c>TL</c> or <c>TR</c> token gives, in any case; null for any other token.</summary>
    private static TurnDirection? ObstacleTurnToken(string token) =>
        token.ToUpperInvariant() switch
        {
            "TL" => TurnDirection.Left,
            "TR" => TurnDirection.Right,
            _ => null,
        };

    /// <summary>A heading written as exactly three digits, 001 to 360, or null for any other token.</summary>
    private static MagneticHeading? TryParseThreeDigitHeading(string token) =>
        ((token.Length == 3) && token.All(char.IsAsciiDigit) && int.TryParse(token, out int degrees) && (degrees >= 1) && (degrees <= 360))
            ? new MagneticHeading(degrees)
            : null;

    [GeneratedRegex(@"^(ODP|VCOA)(\d{1,2}[LCR]?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ObstacleDepartureToken();

    /// <summary>
    /// Parses the LUAW grammar: an optional runway as the first argument, as CTO's (<c>LUAW 28L</c>), then an optional IMM/WD/ND
    /// modifier ("line up and wait, without delay"). Any other token is rejected.
    /// </summary>
    internal static PR ParseLuawArg(string? arg)
    {
        (string Runway, string? Remainder)? split = SplitLeadingRunway(arg);
        string? rest = split is { } named ? named.Remainder : arg;
        if (rest is null)
        {
            return PR.Ok(new LineUpAndWaitCommand { Runway = split?.Runway });
        }

        string[] tokens = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool withoutDelay = TryStripImmediate(ref tokens);
        if (tokens.Length > 0)
        {
            return PR.Fail($"LUAW does not understand '{string.Join(' ', tokens)}'");
        }

        return PR.Ok(new LineUpAndWaitCommand { WithoutDelay = withoutDelay, Runway = split?.Runway });
    }

    /// <summary>
    /// Strips trailing CWT and IMM/WD/ND suffixes from a CTO token list in any order,
    /// returning whether each was present.
    /// </summary>
    private static (bool CautionWakeTurbulence, bool Immediate) StripTowerModifiers(ref string[] tokens)
    {
        bool cautionWakeTurbulence = false;
        bool immediate = false;
        bool stripped = true;
        while (stripped)
        {
            stripped = false;
            if (TryStripCautionWakeTurbulence(ref tokens))
            {
                cautionWakeTurbulence = true;
                stripped = true;
            }
            if (TryStripImmediate(ref tokens))
            {
                immediate = true;
                stripped = true;
            }
        }
        return (cautionWakeTurbulence, immediate);
    }

    private static bool TryStripCautionWakeTurbulence(ref string[] tokens)
    {
        if (tokens.Length == 0 || !tokens[^1].Equals("CWT", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        tokens = tokens[..^1];
        return true;
    }

    /// <summary>
    /// Strips a trailing "immediate"/"without delay" modifier — IMM, WD, or ND
    /// (interchangeable aliases) — returning whether one was present.
    /// </summary>
    private static bool TryStripImmediate(ref string[] tokens)
    {
        if (tokens.Length == 0)
        {
            return false;
        }

        string last = tokens[^1];
        bool match =
            last.Equals("IMM", StringComparison.OrdinalIgnoreCase)
            || last.Equals("WD", StringComparison.OrdinalIgnoreCase)
            || last.Equals("ND", StringComparison.OrdinalIgnoreCase);
        if (!match)
        {
            return false;
        }

        tokens = tokens[..^1];
        return true;
    }

    /// <summary>
    /// Applies the CWT advisory and/or the immediate modifier to a successful
    /// <see cref="ClearedForTakeoffCommand"/> result; failures and other command
    /// types pass through unchanged.
    /// </summary>
    private static PR WithModifiers(PR result, bool cautionWakeTurbulence, bool immediate)
    {
        if (result.Value is not ClearedForTakeoffCommand cto)
        {
            return result;
        }

        return PR.Ok(cto with { CautionWakeTurbulence = cto.CautionWakeTurbulence || cautionWakeTurbulence, Immediate = cto.Immediate || immediate });
    }

    /// <summary>
    /// Validates the optional trailing altitude for a CTO/CTOPP form. After the leading
    /// modifier token(s), there may be either nothing or exactly one valid altitude token.
    /// Fails on an unparseable altitude or any extra tokens so malformed input is rejected
    /// rather than silently ignored.
    /// </summary>
    private static bool TryResolveTrailingAltitude(
        string[] tokens,
        int consumed,
        string verb,
        out int? altitude,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(false)] out string? error
    )
    {
        altitude = null;
        error = null;

        if (tokens.Length <= consumed)
        {
            return true;
        }

        if (tokens.Length > consumed + 1)
        {
            error = $"{verb} does not understand extra arguments: '{string.Join(' ', tokens[(consumed + 1)..])}'";
            return false;
        }

        string altToken = tokens[consumed];
        int? resolved = AltitudeResolver.Resolve(altToken);
        if (resolved is null)
        {
            error = $"{verb} does not understand '{altToken}' — expected an altitude";
            return false;
        }

        altitude = resolved;
        return true;
    }

    /// <summary>
    /// Parses a single CTO modifier token into a DepartureInstruction,
    /// or returns null if the token is not a recognized modifier.
    /// </summary>
    internal static DepartureInstruction? ParseCtoModifier(string mod)
    {
        // Relative turns: MRC (90R), MRD (180R), MR{N}, MLC, MLD, ML{N}
        if (mod.StartsWith("MR", StringComparison.Ordinal) && mod.Length > 2)
        {
            string suffix = mod[2..];
            return suffix switch
            {
                "C" => new PatternExitDeparture(PatternEntryLeg.Crosswind, PatternDirection.Right),
                "D" => new PatternExitDeparture(PatternEntryLeg.Downwind, PatternDirection.Right),
                "H" => new RunwayHeadingDeparture(),
                "T" => new ClosedTrafficDeparture(PatternDirection.Right, null, null),
                _ when int.TryParse(suffix, out int deg) && deg >= 1 && deg <= 359 => new RelativeTurnDeparture(deg, TurnDirection.Right),
                _ => null,
            };
        }

        if (mod.StartsWith("ML", StringComparison.Ordinal) && mod.Length > 2)
        {
            string suffix = mod[2..];
            return suffix switch
            {
                "C" => new PatternExitDeparture(PatternEntryLeg.Crosswind, PatternDirection.Left),
                "D" => new PatternExitDeparture(PatternEntryLeg.Downwind, PatternDirection.Left),
                "T" => new ClosedTrafficDeparture(PatternDirection.Left, null, null),
                _ when int.TryParse(suffix, out int deg) && deg >= 1 && deg <= 359 => new RelativeTurnDeparture(deg, TurnDirection.Left),
                _ => null,
            };
        }

        // Runway heading aliases: MSO reads back "straight-out departure", MRH and RH "fly runway heading"
        if (mod is "MRH" or "MSO" or "RH")
        {
            return new RunwayHeadingDeparture { StraightOut = mod is "MSO" };
        }

        // Pattern traffic aliases
        if (mod is "MRT")
        {
            return new ClosedTrafficDeparture(PatternDirection.Right, null, null);
        }
        if (mod is "MLT")
        {
            return new ClosedTrafficDeparture(PatternDirection.Left, null, null);
        }

        // On course
        if (mod is "OC")
        {
            return new OnCourseDeparture();
        }

        // Fly heading: H{N}, RH{N}, LH{N}, RT{N}, LT{N}
        if (mod.StartsWith("H", StringComparison.Ordinal) && mod.Length > 1 && int.TryParse(mod[1..], out int hHdg) && hHdg >= 1 && hHdg <= 360)
        {
            return new FlyHeadingDeparture(new MagneticHeading(hHdg), null);
        }

        // RH{digits} — must have digits to distinguish from bare RH (runway heading)
        if (mod.StartsWith("RH", StringComparison.Ordinal) && mod.Length > 2 && int.TryParse(mod[2..], out int rhHdg) && rhHdg >= 1 && rhHdg <= 360)
        {
            return new FlyHeadingDeparture(new MagneticHeading(rhHdg), TurnDirection.Right);
        }

        if (mod.StartsWith("LH", StringComparison.Ordinal) && mod.Length > 2 && int.TryParse(mod[2..], out int lhHdg) && lhHdg >= 1 && lhHdg <= 360)
        {
            return new FlyHeadingDeparture(new MagneticHeading(lhHdg), TurnDirection.Left);
        }

        if (mod.StartsWith("RT", StringComparison.Ordinal) && mod.Length > 2 && int.TryParse(mod[2..], out int rtHdg) && rtHdg >= 1 && rtHdg <= 360)
        {
            return new FlyHeadingDeparture(new MagneticHeading(rtHdg), TurnDirection.Right);
        }

        if (mod.StartsWith("LT", StringComparison.Ordinal) && mod.Length > 2 && int.TryParse(mod[2..], out int ltHdg) && ltHdg >= 1 && ltHdg <= 360)
        {
            return new FlyHeadingDeparture(new MagneticHeading(ltHdg), TurnDirection.Left);
        }

        return null;
    }

    /// <summary>
    /// The pattern runway and pattern altitude a <c>MLT</c>/<c>MRT</c> modifier carries, or why the
    /// arguments could not be read. <see cref="AltitudeText"/> is the altitude token exactly as typed,
    /// carried so canonical text renders what the controller wrote — an AGL altitude
    /// (<c>KOAK+005</c> = 509 ft at OAK) has no numeric form that reads back as the same number.
    /// <see cref="Failure"/> is non-null only on failure and carries the message tail; the caller
    /// prefixes its own verb so each keeps its own wording.
    /// </summary>
    internal readonly record struct PatternModifierArgs(string? RunwayId, int? Altitude, string? AltitudeText, string? Failure);

    /// <summary>
    /// The overload shapes of the pattern modifier's argument tail: nothing, a runway, an altitude, or
    /// a runway followed by an altitude.
    /// </summary>
    private static readonly CommandArgumentType[][] PatternModifierShapes =
    [
        [],
        [CommandArgumentType.Runway],
        [CommandArgumentType.Altitude],
        [CommandArgumentType.Runway, CommandArgumentType.Altitude],
    ];

    /// <summary>
    /// Parses the <c>[runway] [altitude]</c> tail every pattern modifier takes — the arguments of a bare
    /// <c>MLT</c>/<c>MRT</c>, of <c>CTO MLT</c>, and of the option clearances' <c>TG|SG|LA|COPT MLT</c> —
    /// from <paramref name="tokens"/> starting at <paramref name="start"/>. Forms: none, <c>28R</c>,
    /// <c>33</c>, <c>015</c>, <c>28R 15</c>. Which type claims a token is positional
    /// (<see cref="CommandArgumentResolver"/>): where both are candidates a runway wins, so <c>MLT 15</c>
    /// is runway 15 and a field's 12/15/30/33 can be named; once the runway slot is bound only an
    /// altitude is left, so <c>MLT 15 15</c> is runway 15 at 1,500 ft.
    /// </summary>
    internal static PatternModifierArgs ParsePatternModifierArgs(string[] tokens, int start)
    {
        CommandArgumentResolution resolution = CommandArgumentResolver.Resolve(tokens[start..], PatternModifierShapes);
        if (resolution.Failure is { } failure)
        {
            return new PatternModifierArgs(null, null, null, failure);
        }

        return new PatternModifierArgs(
            resolution.ValueOf<string>(CommandArgumentType.Runway),
            resolution.Has(CommandArgumentType.Altitude) ? resolution.ValueOf<int>(CommandArgumentType.Altitude) : null,
            resolution.TokenOf(CommandArgumentType.Altitude),
            null
        );
    }

    /// <summary>
    /// Parses CTO closed traffic with optional runway and altitude.
    /// Forms: CTO MLT, CTO MLT 28R, CTO MLT 33, CTO MLT 015, CTO MLT 28R 015.
    /// </summary>
    private static PR ParseCtoClosedTraffic(ClosedTrafficDeparture ct, string[] tokens)
    {
        // tokens[0] = "MLT"/"MRT", rest are runway and/or altitude
        PatternModifierArgs args = ParsePatternModifierArgs(tokens, 1);
        if (args.Failure is { } failure)
        {
            return PR.Fail($"CTO {tokens[0].ToUpperInvariant()} {failure}");
        }

        return PR.Ok(
            new ClearedForTakeoffCommand(
                ct with
                {
                    RunwayId = args.RunwayId,
                    PatternAltitude = args.Altitude,
                    PatternAltitudeText = args.AltitudeText,
                }
            )
        );
    }

    /// <summary>
    /// Parses CTO DCT/TLDCT/TRDCT {fix} [altitude].
    /// </summary>
    internal static PR ParseCtoDct(string[] tokens, TurnDirection? direction, FixResolutionContext ctx)
    {
        // tokens[0] = "DCT"/"TLDCT"/"TRDCT", tokens[1] = fix name, tokens[2] = optional altitude
        string keyword = tokens[0].ToUpperInvariant();
        if (tokens.Length < 2)
        {
            return PR.Fail($"{keyword} requires a fix name");
        }

        NavigationDatabase navDb = NavigationDatabase.Instance;
        string fixName = tokens[1].ToUpperInvariant();
        if (FlownAliasFix.TakeoffRefusal(fixName, ctx) is { } aliasRefusal)
        {
            return PR.Fail(aliasRefusal);
        }

        (double Lat, double Lon)? pos = navDb.GetFixPosition(fixName, ctx);
        if (pos is null)
        {
            if (NavaidCapabilities.TypedFrdRefusal(navDb, fixName, ctx) is { } refusal)
            {
                return PR.Fail(refusal);
            }

            LatLon? frd = FrdResolver.Resolve(fixName, navDb, ctx);
            if (frd is null)
            {
                return PR.Fail($"{keyword} does not understand '{fixName}' — unknown fix");
            }
            pos = (frd.Value.Lat, frd.Value.Lon);
        }

        if (!TryResolveTrailingAltitude(tokens, consumed: 2, keyword, out int? alt, out string? error))
        {
            return PR.Fail(error);
        }

        return PR.Ok(new ClearedForTakeoffCommand(new DirectFixDeparture(fixName, pos.Value.Lat, pos.Value.Lon, direction), alt));
    }

    /// <summary>
    /// Parses CTOPP modifier grammar — same shape as CTO but rejects runway-only forms
    /// (RH/MRH/MSO/MLT/MRT and relative turns) since vertical liftoff has no runway.
    /// Bare CTOPP and CTOPP +AGL hold position (vertical liftoff to a hover). All other
    /// forms (heading, LT/RT heading, OC, DCT/TLDCT/TRDCT fix, optional altitude) depart.
    /// </summary>
    internal static PR ParseCtoppArg(string? arg, FixResolutionContext ctx)
    {
        if (arg is null)
        {
            return PR.Ok(new ClearedTakeoffPresentCommand(new PresentPositionHoverDeparture()));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Ok(new ClearedTakeoffPresentCommand(new PresentPositionHoverDeparture()));
        }

        string mod = tokens[0].ToUpperInvariant();

        // Present-position AGL hover: CTOPP +001 / +002 (no airport — relative to present position).
        if (mod.StartsWith('+'))
        {
            int? hoverAgl = ParsePresentPositionAgl(mod);
            if (hoverAgl is null)
            {
                return PR.Fail($"CTOPP does not understand altitude '{mod}' — use +0XX feet AGL (e.g. +001 = 100 ft)");
            }

            if (tokens.Length > 1)
            {
                return PR.Fail($"CTOPP does not understand extra arguments: '{string.Join(' ', tokens[1..])}'");
            }

            return PR.Ok(new ClearedTakeoffPresentCommand(new PresentPositionHoverDeparture(hoverAgl.Value)));
        }

        if (mod is "TLDCT")
        {
            return ToCtopp(ParseCtoDct(tokens, TurnDirection.Left, ctx));
        }
        if (mod is "TRDCT")
        {
            return ToCtopp(ParseCtoDct(tokens, TurnDirection.Right, ctx));
        }
        if (mod is "DCT")
        {
            return ToCtopp(ParseCtoDct(tokens, null, ctx));
        }

        DepartureInstruction? departure = ParseCtoModifier(mod);

        if (departure is RunwayHeadingDeparture or ClosedTrafficDeparture or RelativeTurnDeparture or PatternExitDeparture)
        {
            return PR.Fail($"CTOPP does not accept '{mod}' — runway-relative modifiers are not valid for vertical liftoff");
        }

        if (departure is OnCourseDeparture)
        {
            if (!TryResolveTrailingAltitude(tokens, consumed: 1, "CTOPP", out int? alt, out string? error))
            {
                return PR.Fail(error);
            }

            return PR.Ok(new ClearedTakeoffPresentCommand(departure, alt));
        }

        if (departure is FlyHeadingDeparture fh)
        {
            if (!TryResolveTrailingAltitude(tokens, consumed: 1, "CTOPP", out int? alt, out string? error))
            {
                return PR.Fail(error);
            }

            return PR.Ok(new ClearedTakeoffPresentCommand(fh, alt));
        }

        if (int.TryParse(mod, out int bareNum) && bareNum >= 1 && bareNum <= 360)
        {
            if (!TryResolveTrailingAltitude(tokens, consumed: 1, "CTOPP", out int? alt, out string? error))
            {
                return PR.Fail(error);
            }

            return PR.Ok(new ClearedTakeoffPresentCommand(new FlyHeadingDeparture(new MagneticHeading(bareNum), null), alt));
        }

        return PR.Fail($"CTOPP does not understand '{arg}'");
    }

    private static PR ToCtopp(PR result)
    {
        if (result.Value is not ClearedForTakeoffCommand c)
        {
            return result;
        }

        return PR.Ok(new ClearedTakeoffPresentCommand(c.Departure, c.AssignedAltitude));
    }

    /// <summary>
    /// Parses a present-position AGL token "+0XX" into feet AGL (no airport).
    /// Digits are interpreted like <see cref="AltitudeResolver"/>: under 1000 means hundreds
    /// (+001 = 100 ft, +010 = 1000 ft); 1000+ is taken literally. Returns null if malformed.
    /// </summary>
    private static int? ParsePresentPositionAgl(string token)
    {
        if (!token.StartsWith('+') || token.Length < 2)
        {
            return null;
        }

        if (!int.TryParse(token[1..], out int digits) || digits <= 0)
        {
            return null;
        }

        return digits < 1000 ? digits * 100 : digits;
    }

    /// <summary>
    /// Disambiguates a single argument as runway or no-arg for ELC/ERC/EF, after taking out an "at or above" floor token
    /// (<see cref="PatternFloorToken"/>).
    /// </summary>
    internal static PR ParsePatternRunwayEntry(string? arg, Func<string?, ParsedCommand> factory)
    {
        if (!PatternFloorToken.TryStrip(arg, out string? rest, out double? floorFt, out string? error, static _ => false))
        {
            return PR.Fail(error);
        }

        ParsedCommand entry = PatternRunwayEntry(rest, factory);
        return PR.Ok(floorFt is { } ft ? WithRunwayEntryFloor(entry, ft) : entry);
    }

    private static ParsedCommand PatternRunwayEntry(string? arg, Func<string?, ParsedCommand> factory)
    {
        string token = (arg ?? "").Trim();
        return token.Length == 0 ? factory(null) : factory(token.ToUpperInvariant());
    }

    /// <summary>An ELC/ERC/EF entry with its "at or above" floor.</summary>
    private static ParsedCommand WithRunwayEntryFloor(ParsedCommand entry, double floorFt) =>
        entry switch
        {
            EnterLeftCrosswindCommand elc => elc with { AtOrAboveFt = floorFt },
            EnterRightCrosswindCommand erc => erc with { AtOrAboveFt = floorFt },
            EnterFinalCommand ef => ef with { AtOrAboveFt = floorFt },
            _ => entry,
        };

    /// <summary>The narrowest downwind width ELD/ERD take, in NM (the PS range).</summary>
    internal const double MinDownwindWidthNm = 0.25;

    /// <summary>The widest downwind width ELD/ERD take, in NM (the PS range).</summary>
    internal const double MaxDownwindWidthNm = 10.0;

    /// <summary>
    /// Disambiguates arguments for ELD/ERD: [runway [width]], with an "at or above" floor token anywhere
    /// (<see cref="PatternFloorToken"/>). A lone argument is always the runway (upper-cased, checked at dispatch); a width comes
    /// only after a runway and must lie in <see cref="MinDownwindWidthNm"/>..<see cref="MaxDownwindWidthNm"/>.
    /// </summary>
    internal static PR ParsePatternDownwindEntry(string? arg, bool right)
    {
        if (!PatternFloorToken.TryStrip(arg, out string? rest, out double? floorFt, out string? error, static _ => false))
        {
            return PR.Fail(error);
        }

        string[] tokens = (rest ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Length switch
        {
            0 => PR.Ok(DownwindEntry(right, null, null, floorFt)),
            1 => PR.Ok(DownwindEntry(right, tokens[0].ToUpperInvariant(), null, floorFt)),
            2 => DownwindWidthEntry(right, tokens[0].ToUpperInvariant(), tokens[1], floorFt),
            _ => PR.Fail($"invalid downwind entry args '{arg}'"),
        };
    }

    private static PR DownwindWidthEntry(bool right, string? runwayId, string widthArg, double? floorFt)
    {
        if (
            !double.TryParse(widthArg, NumberStyles.Float, CultureInfo.InvariantCulture, out double width)
            || (width < MinDownwindWidthNm)
            || (width > MaxDownwindWidthNm)
        )
        {
            return PR.Fail($"invalid downwind width '{widthArg}' (0.25 to 10 NM)");
        }

        return PR.Ok(DownwindEntry(right, runwayId, width, floorFt));
    }

    private static ParsedCommand DownwindEntry(bool right, string? runwayId, double? widthNm, double? floorFt) =>
        right ? new EnterRightDownwindCommand(runwayId, widthNm, floorFt) : new EnterLeftDownwindCommand(runwayId, widthNm, floorFt);

    /// <summary>
    /// Disambiguates arguments for ELB/ERB: [runway [distance]], with an "at or above" floor token anywhere
    /// (<see cref="PatternFloorToken"/>). A lone argument is always the runway (upper-cased, checked at dispatch), so ELB 4 is
    /// runway 4; a final distance comes only after a runway.
    /// </summary>
    internal static PR ParsePatternBaseEntry(string? arg, bool right = false)
    {
        if (!PatternFloorToken.TryStrip(arg, out string? rest, out double? floorFt, out string? error, static _ => false))
        {
            return PR.Fail(error);
        }

        string[] tokens = (rest ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Ok(BaseEntry(right, null, null, floorFt));
        }

        if (tokens.Length == 1)
        {
            return PR.Ok(BaseEntry(right, tokens[0].ToUpperInvariant(), null, floorFt));
        }

        if (tokens.Length == 2)
        {
            string rwy = tokens[0].Trim().ToUpperInvariant();
            if (!double.TryParse(tokens[1].Trim(), out double dist2) || dist2 <= 0)
            {
                return PR.Fail($"invalid base entry distance '{tokens[1]}'");
            }

            return PR.Ok(BaseEntry(right, rwy, dist2, floorFt));
        }

        return PR.Fail($"invalid base entry args '{arg}'");
    }

    private static ParsedCommand BaseEntry(bool right, string? runwayId, double? finalDistanceNm, double? floorFt) =>
        right ? new EnterRightBaseCommand(runwayId, finalDistanceNm, floorFt) : new EnterLeftBaseCommand(runwayId, finalDistanceNm, floorFt);
}

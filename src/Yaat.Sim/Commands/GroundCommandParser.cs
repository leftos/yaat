using System.Globalization;
using Yaat.Sim.Data.Airport;
using PR = Yaat.Sim.Commands.ParseResult<Yaat.Sim.Commands.ParsedCommand>;

namespace Yaat.Sim.Commands;

internal static class GroundCommandParser
{
    /// <summary>
    /// Parses PUSH [@parking|$spot|#node|taxiway] [orientation].
    /// Orientation forms: <c>&lt;C</c> (tail toward cardinal C), <c>&gt;C</c> (face cardinal C),
    /// <c>FACE C</c>, <c>TAIL C</c>, or a second taxiway name (face along push-taxiway toward it).
    /// Cardinals: N, NE, E, SE, S, SW, W, NW.
    /// Examples: PUSH, PUSH &lt;E, PUSH FACE NE, PUSH TE, PUSH TE TAIL W, PUSH TE T, PUSH @A10, PUSH $7A FACE E, PUSH #1926.
    /// A stand destination takes no facing, neither an orientation nor a facing taxiway: the aircraft parks on the
    /// stand's own heading.
    /// </summary>
    /// <param name="arg">The arguments after the verb, or null for a bare push.</param>
    /// <param name="forced">The verb was <c>PUSHF</c>: the command carries <see cref="PushbackCommand.Forced"/>.</param>
    /// <returns>The command, or why the arguments do not parse.</returns>
    internal static PR ParsePushback(string? arg, bool forced)
    {
        PR parsed = ParsePushbackForm(arg, forced);
        if (parsed.Value is not PushbackCommand push)
        {
            return parsed;
        }

        if ((push.Destination?.Parking is { } stand) && ((push.MagneticHeading is not null) || (push.FacingTaxiway is not null)))
        {
            return PR.Fail(StandFacingRefusal($"PUSH @{stand}"));
        }

        if (push.Destination?.FreePose is { } pose)
        {
            if (push.FacingTaxiway is not null)
            {
                return PR.Fail("a marked point takes its facing as ~<lat>/<lon>/<facing> or FACE/TAIL, not a facing taxiway");
            }

            if ((pose.Facing is not null) && (push.MagneticHeading is not null))
            {
                return PR.Fail(FacingGivenTwice);
            }
        }

        return parsed;
    }

    private const string FacingGivenTwice = "facing given twice — the marked point already carries one";

    /// <summary>
    /// Reads one tug-move target token: a <c>$spot</c>, <c>@stand</c>, <c>#node</c> or <c>~lat/lon[/facing]</c> marked
    /// point, with an optional <c>/PUSH</c> or <c>/PULL</c> suffix forcing the tug motion on the leg that ends there.
    /// </summary>
    /// <param name="token">The token as typed.</param>
    /// <returns>
    /// The destination; or the reason the token is malformed; or neither when the token carries no target sigil (a
    /// taxiway, a facing), which the caller words for its own grammar.
    /// </returns>
    private static (PushDestination? Destination, string? Error) ParseTarget(string token)
    {
        // A marked point's fields are slash-separated, its leg kind the trailing alphabetic field.
        if ((token.Length > 1) && (token[0] == '~'))
        {
            return ParseFreePose(token);
        }

        int slash = token.IndexOf('/');
        string body = slash < 0 ? token : token[..slash];
        (PushbackLegKind? forced, string? suffixError) = slash < 0 ? default : ParseTargetSuffix(token, body, token[(slash + 1)..]);
        return suffixError is null ? (NamedTarget(body, forced), null) : (null, suffixError);
    }

    /// <summary>The leg kind a <c>$spot</c>, <c>@stand</c> or <c>#node</c> target's suffix names, or why it cannot carry one.</summary>
    private static (PushbackLegKind? Kind, string? Error) ParseTargetSuffix(string token, string body, string suffix) =>
        IsTargetSigil(body) ? ParseForcedKind(token, suffix) : (null, SuffixOnNonTarget(token));

    /// <summary>The <c>$spot</c>, <c>@stand</c> or <c>#node</c> a suffix-free target names, or null when it names none.</summary>
    private static PushDestination? NamedTarget(string body, PushbackLegKind? forced)
    {
        if (body.Length < 2)
        {
            return null;
        }

        string name = body[1..].ToUpperInvariant();
        return body[0] switch
        {
            '$' => PushDestination.AtSpot(name, forced),
            '@' => PushDestination.AtParking(name, forced),
            '#' when NodeRefToken.IsNodeReference(body) => PushDestination.AtNode(NodeRefToken.ParseNodeId(body), forced),
            _ => null,
        };
    }

    private static bool IsTargetSigil(string body) => (body.Length > 0) && (body[0] is '$' or '@' or '#' or '~');

    private static string SuffixOnNonTarget(string token) =>
        $"'{token.ToUpperInvariant()}': only a $spot, @gate, #node or ~point takes /PUSH or /PULL";

    /// <summary>The leg kind a target's suffix names, or why the suffix is not one.</summary>
    private static (PushbackLegKind? Kind, string? Error) ParseForcedKind(string token, string suffix)
    {
        if (suffix.Length == 0)
        {
            return (null, $"'{token.ToUpperInvariant()}' needs PUSH or PULL after the slash — $7A/PULL");
        }

        if (suffix.Contains('/'))
        {
            return (null, $"'{token.ToUpperInvariant()}' carries more than one leg kind — one /PUSH or /PULL per target");
        }

        return suffix.ToUpperInvariant() switch
        {
            "PUSH" => (PushbackLegKind.Push, null),
            "PULL" => (PushbackLegKind.Pull, null),
            _ => (null, $"'/{suffix.ToUpperInvariant()}' is not a leg kind — use /PUSH or /PULL"),
        };
    }

    /// <summary>
    /// A marked point, <c>~lat/lon</c> or <c>~lat/lon/facing</c>, with an optional trailing <c>/PUSH</c> or <c>/PULL</c>.
    /// The position is decimal degrees in invariant culture, finite and in range, rounded to the six decimals the canonical
    /// text carries; the facing a magnetic heading 1–360 like every typed heading. Slashes, not commas: a comma chains
    /// commands.
    /// </summary>
    private static (PushDestination? Destination, string? Error) ParseFreePose(string token)
    {
        (string[] fields, PushbackLegKind? forced, string? kindError) = StripFreePoseLegKind(token, token[1..].Split('/'));
        if (kindError is not null)
        {
            return (null, kindError);
        }

        if (!TryParseLatLon(fields, out double lat, out double lon))
        {
            return (null, $"'{token}' is not a marked point — ~<lat>/<lon> or ~<lat>/<lon>/<facing>, e.g. ~37.61523/-122.38604/090");
        }

        if (LatLonRangeError(fields, lat, lon) is { } rangeError)
        {
            return (null, rangeError);
        }

        (MagneticHeading? facing, string? facingError) = fields.Length == 3 ? TryParseFacing(fields[2]) : default;
        if (facingError is not null)
        {
            return (null, facingError);
        }

        var pose = new PushFreePose(Math.Round(lat, 6), Math.Round(lon, 6), facing);
        return (PushDestination.AtFreePose(pose, forced), null);
    }

    /// <summary>
    /// Splits a marked point's leg-kind suffix off its fields: the last field is the leg kind when it is empty or alphabetic
    /// and the fields before it read as a position (<see cref="TryParseLatLon"/>). Otherwise the fields are returned whole,
    /// so <c>~abc/def</c> is no marked point rather than a bad leg kind.
    /// </summary>
    private static (string[] Fields, PushbackLegKind? Kind, string? Error) StripFreePoseLegKind(string token, string[] fields)
    {
        string last = fields[^1];
        bool kindShaped = (last.Length == 0) || last.All(char.IsLetter);
        if (!kindShaped || !TryParseLatLon(fields[..^1], out _, out _))
        {
            return (fields, null, null);
        }

        (PushbackLegKind? kind, string? kindError) = ParseForcedKind(token, last);
        string[] before = fields[..^1];
        if ((kindError is null) && (before[^1].Length > 0) && before[^1].All(char.IsLetter))
        {
            kindError = $"'{token.ToUpperInvariant()}' carries more than one leg kind — one /PUSH or /PULL per target";
        }

        return (before, kind, kindError);
    }

    /// <summary>Whether the fields are a marked point's position and optional facing: two or three, the first two decimal degrees.</summary>
    private static bool TryParseLatLon(string[] fields, out double lat, out double lon)
    {
        const NumberStyles DecimalDegrees = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        lat = 0.0;
        lon = 0.0;
        return (fields.Length is 2 or 3)
            && double.TryParse(fields[0], DecimalDegrees, CultureInfo.InvariantCulture, out lat)
            && double.TryParse(fields[1], DecimalDegrees, CultureInfo.InvariantCulture, out lon);
    }

    /// <summary>Why a parsed position is no place on the earth — not finite, or out of range — or null.</summary>
    private static string? LatLonRangeError(string[] fields, double lat, double lon)
    {
        if (!double.IsFinite(lat) || (Math.Abs(lat) > 90.0))
        {
            return $"latitude '{fields[0]}' is out of range (-90 to 90)";
        }

        return !double.IsFinite(lon) || (Math.Abs(lon) > 180.0) ? $"longitude '{fields[1]}' is out of range (-180 to 180)" : null;
    }

    /// <summary>A marked point's facing field as a magnetic heading 1–360, or why it is not one.</summary>
    private static (MagneticHeading? Facing, string? Error) TryParseFacing(string field) =>
        int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out int degrees) && (degrees >= 1) && (degrees <= 360)
            ? (new MagneticHeading(degrees), null)
            : (null, $"marked-point facing '{field}' is not a heading 001-360");

    /// <summary>
    /// Why a stand destination with a facing is refused: the parser for <c>PUSH @stand</c>, and the handler for a hand-built
    /// one, a <c>PUSH #node</c> naming a stand and a <c>PUSHM</c> ending on one.
    /// </summary>
    /// <param name="subject">The command as the controller reads it back: <c>PUSH @B13</c>, <c>PUSH #953</c>, <c>PUSHM to D15</c>.</param>
    /// <returns>The refusal text.</returns>
    internal static string StandFacingRefusal(string subject) => $"{subject} does not take a facing — the aircraft parks on the stand's own heading";

    private static PR ParsePushbackForm(string? arg, bool forced)
    {
        if (arg is null)
        {
            return PR.Ok(new PushbackCommand(null, null, null, null, forced));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Ok(new PushbackCommand(null, null, null, null, forced));
        }

        // Strip optional leading @parking, $spot, #node or ~point token, with its /PUSH or /PULL; remember which.
        (PushDestination? destination, string? targetError) = ParseTarget(tokens[0]);
        if (targetError is not null)
        {
            return PR.Fail(targetError);
        }

        int idx = destination is null ? 0 : 1;

        // Remaining tokens describe taxiway and/or orientation. A sigil with no name behind it names
        // nothing, and only the first token carries a destination sigil, so a later one would be misread
        // as a facing taxiway (PUSH TE @B27) — refuse both rather than guess. A leg-kind suffix belongs to a
        // destination, so none of these tokens may carry one.
        string[] rest = tokens[idx..];
        foreach (string token in rest)
        {
            if (token == "~")
            {
                return PR.Fail("~ needs a point — PUSH ~37.61523/-122.38604/090");
            }

            if (token == "@")
            {
                return PR.Fail("@ needs a gate or helipad name — PUSH @A10");
            }

            if (token == "$")
            {
                return PR.Fail("$ needs a spot name — PUSH $7A");
            }

            if (token == "#")
            {
                return PR.Fail("# needs a node id — PUSH #1926");
            }

            if (token.StartsWith('#') && !NodeRefToken.IsNodeReference(token))
            {
                return PR.Fail($"'{token.ToUpperInvariant()}' is not a node id — PUSH #1926");
            }

            if ((token.Length > 1) && IsTargetSigil(token))
            {
                return PR.Fail(
                    $"'{token.ToUpperInvariant()}' must be the first PUSH argument — a @gate, $spot, #node or ~point comes before any taxiway or facing"
                );
            }

            if (token.Contains('/'))
            {
                return PR.Fail(SuffixOnNonTarget(token));
            }
        }

        bool hasDestination = destination is not null;

        // Bare PUSH or just @parking/$spot/#node — no taxiway, no orientation.
        if (rest.Length == 0)
        {
            return PR.Ok(new PushbackCommand(null, null, null, destination, forced));
        }

        // Helper to assemble the result with a taxiway and an optional magnetic facing heading.
        PushbackCommand Build(MagneticHeading? hdg, bool isTail, string? taxiway, string? facingTwy, PushDestination? dest) =>
            new(hdg, taxiway, facingTwy, dest, forced) { IsTail = isTail };

        // First, try to read an orientation directly (no taxiway): PUSH <E, PUSH FACE E, PUSH $7A TAIL W.
        (MagneticHeading? Hdg, bool IsTail, int Consumed, string? Error) orient = TryOrientation(rest, 0);
        if (orient.Error is not null)
        {
            return PR.Fail(orient.Error);
        }

        if (orient.Hdg is not null)
        {
            if (orient.Consumed != rest.Length)
            {
                return PR.Fail("unexpected tokens after PUSH orientation");
            }

            return PR.Ok(Build(orient.Hdg, orient.IsTail, null, null, destination));
        }

        // Otherwise the first remaining token is a taxiway (or a destination name).
        // Reject pure-numeric tokens — PUSH no longer accepts numeric headings.
        if (int.TryParse(rest[0], out _))
        {
            return PR.Fail("PUSH no longer accepts numeric headings — use FACE/TAIL or </> with a cardinal (N, NE, E, SE, S, SW, W, NW)");
        }

        string taxiway = rest[0].ToUpperInvariant();

        if (rest.Length == 1)
        {
            // PUSH TE / PUSH @A10 TE / PUSH $7A TE
            // For a destination (parking, spot or node), a trailing token is a facing taxiway; for plain PUSH it's the push-onto taxiway.
            return hasDestination ? PR.Ok(Build(null, false, null, taxiway, destination)) : PR.Ok(Build(null, false, taxiway, null, destination));
        }

        // Look for an orientation starting at rest[1].
        (MagneticHeading? Hdg, bool IsTail, int Consumed, string? Error) orient2 = TryOrientation(rest, 1);
        if (orient2.Error is not null)
        {
            return PR.Fail(orient2.Error);
        }

        if (orient2.Hdg is not null)
        {
            if (1 + orient2.Consumed != rest.Length)
            {
                return PR.Fail("unexpected tokens after PUSH orientation");
            }

            // PUSH TE <E / PUSH TE FACE E / PUSH $7A FACE E
            // For a destination, the taxiway slot is unused; orientation is absolute facing.
            return hasDestination
                ? PR.Ok(Build(orient2.Hdg, orient2.IsTail, null, null, destination))
                : PR.Ok(Build(orient2.Hdg, orient2.IsTail, taxiway, null, destination));
        }

        if (rest.Length == 2 && !int.TryParse(rest[1], out _))
        {
            // PUSH TE T → onto TE facing toward T (kept form).
            string facingTwy = rest[1].ToUpperInvariant();
            return PR.Ok(Build(null, false, taxiway, facingTwy, destination));
        }

        return PR.Fail("unrecognized PUSH arguments");
    }

    /// <summary>
    /// Parses PUSHP &lt;taxiway&gt; &lt;past&gt; &lt;orientation&gt;, strictly positional: push onto the taxiway, past a
    /// taxiway or a <c>$spot</c>, <c>@gate</c> or <c>#node</c> (read as <see cref="ParseTarget"/> reads them, without a
    /// marked point or a leg kind), ending on a facing: a bare cardinal (FACE), <c>FACE C</c>, <c>TAIL C</c>,
    /// <c>&lt;C</c> or <c>&gt;C</c>. Examples: PUSHP A G N, PUSHP A $24 FACE S, PUSHP Y @B14 TAIL S, PUSHP Y #1926 &gt;N.
    /// </summary>
    /// <param name="arg">The arguments after the verb.</param>
    /// <returns>The command, or why the arguments do not parse.</returns>
    internal static PR ParsePushbackPast(string? arg)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        string? slotError = tokens.Take(2).Select((token, slot) => PushPastSlotError(token, past: slot == 1)).FirstOrDefault(e => e is not null);
        if (slotError is not null)
        {
            return PR.Fail(slotError);
        }

        if (tokens.Length < 3)
        {
            return PR.Fail(PushPastMissing(tokens.Length));
        }

        (MagneticHeading facing, bool isTail, string? orientationError) = ParsePushPastOrientation(tokens);
        if (orientationError is not null)
        {
            return PR.Fail(orientationError);
        }

        string taxiway = tokens[0].ToUpperInvariant();
        return IsTargetSigil(tokens[1])
            ? PR.Ok(new PushbackPastCommand(taxiway, null, NamedTarget(tokens[1], null), facing, isTail))
            : PR.Ok(new PushbackPastCommand(taxiway, tokens[1].ToUpperInvariant(), null, facing, isTail));
    }

    private const string PushPastExample = "PUSHP A G FACE N";

    private static string PushPastMissing(int given) =>
        given switch
        {
            0 => $"PUSHP needs a taxiway, a point to push past and a facing — {PushPastExample}",
            1 => $"PUSHP needs a point to push past after the taxiway — a taxiway, $spot, @gate or #node: {PushPastExample}",
            _ => $"PUSHP needs a facing after the point to push past — a cardinal, FACE C, TAIL C, <C or >C: {PushPastExample}",
        };

    /// <summary>
    /// Why a token cannot fill a <c>PUSHP</c> taxiway slot — the push taxiway (<paramref name="past"/> false) or the point
    /// pushed past — or null when it can. A facing there means the point was left out.
    /// </summary>
    private static string? PushPastSlotError(string token, bool past)
    {
        if (IsTargetSigil(token))
        {
            return past ? PushPastPointError(token) : PushPastNotATaxiway(token);
        }

        if (IsOrientationShaped(token))
        {
            return $"PUSHP needs a point to push past before the facing — {PushPastExample}";
        }

        if (token.Contains('/'))
        {
            return PushPastNoLegKind(token);
        }

        return token.All(char.IsAsciiDigit) ? $"'{token}' is not a taxiway — a spot is ${token}" : null;
    }

    private static bool IsOrientationShaped(string token) =>
        (token[0] is '<' or '>')
        || token.Equals("FACE", StringComparison.OrdinalIgnoreCase)
        || token.Equals("TAIL", StringComparison.OrdinalIgnoreCase);

    private static string PushPastNotATaxiway(string token) =>
        $"'{token.ToUpperInvariant()}' is not a taxiway — PUSHP names the taxiway first, then the $spot, @gate or #node to push past: "
        + "PUSHP A $24 FACE S";

    private static string PushPastNoLegKind(string token) =>
        $"'{token.ToUpperInvariant()}': PUSHP takes no /PUSH or /PULL — the tug pushes onto the taxiway";

    /// <summary>Why a sigil token is no <c>$spot</c>, <c>@gate</c> or <c>#node</c> a <c>PUSHP</c> can push past, or null.</summary>
    private static string? PushPastPointError(string token)
    {
        string upper = token.ToUpperInvariant();
        if (token[0] == '~')
        {
            return $"'{upper}': PUSHP pushes past a taxiway, $spot, @gate or #node, not a ~point";
        }

        if (token.Contains('/'))
        {
            return PushPastNoLegKind(token);
        }

        if ((token.Length > 1) && (token[0] == '#') && !NodeRefToken.IsNodeReference(token))
        {
            return $"'{upper}' is not a node id — PUSHP Y #1926 FACE N";
        }

        return NamedTarget(token, null) is null
            ? $"'{upper}' names no spot, gate or node — PUSHP A $24 FACE S, PUSHP Y @B14 TAIL S, PUSHP Y #1926 FACE N"
            : null;
    }

    /// <summary>
    /// The facing in a <c>PUSHP</c>'s third slot onward: any <see cref="TryOrientation"/> form, or a bare cardinal read as
    /// FACE; nothing may follow it. The facing is meaningful only when the error is null.
    /// </summary>
    private static (MagneticHeading Facing, bool IsTail, string? Error) ParsePushPastOrientation(string[] tokens)
    {
        (MagneticHeading? heading, bool isTail, int consumed, string? error) = TryOrientation(tokens, 2);
        if (error is not null)
        {
            return (default, false, error);
        }

        if ((heading is null) && (ParseCardinal(tokens[2]) is { } bare))
        {
            (heading, consumed) = (new MagneticHeading(bare), 1);
        }

        if (heading is not { } facing)
        {
            return (default, false, UnknownPushPastFacing(tokens[2]));
        }

        return (2 + consumed == tokens.Length) ? (facing, isTail, null) : (default, false, "unexpected tokens after PUSHP orientation");
    }

    private static string UnknownPushPastFacing(string token) =>
        int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? "PUSHP takes no numeric heading — use a cardinal, FACE/TAIL or </> with a cardinal (N, NE, E, SE, S, SW, W, NW)"
            : $"'{token.ToUpperInvariant()}' is not a facing — a cardinal, FACE C, TAIL C, <C or >C with C one of N, NE, E, SE, S, SW, W, NW";

    /// <summary>
    /// Parses PUSHM &lt;target&gt; [&lt;target&gt; …] [orientation] — a tug move through one or more ramp points;
    /// a single target is accepted by the handler only while the aircraft is already under tow. A target is a spot
    /// (<c>$6A</c>), a parking stand or helipad (<c>@D15</c>) or a graph node
    /// (<c>#1926</c>), and the sigil is mandatory on every one of them: without it a name is ambiguous between a
    /// spot, a gate and a taxiway. The optional trailing orientation is the final rest facing, in the same
    /// 8-point cardinal grammar <c>PUSH</c> uses (<c>FACE C</c>, <c>TAIL C</c>, <c>&gt;C</c>, <c>&lt;C</c>).
    /// Examples: PUSHM $6A $6B, PUSHM #1926 $5A, PUSHM @D15 $6A FACE E.
    /// </summary>
    /// <param name="arg">The arguments after the verb.</param>
    /// <param name="forced">The verb was <c>PUSHMF</c>: the command carries <see cref="PushbackMultiCommand.Forced"/>.</param>
    /// <returns>The command, or why the arguments do not parse.</returns>
    internal static PR ParsePushbackMulti(string? arg, bool forced)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        var legs = new List<PushDestination>();
        MagneticHeading? finalFacing = null;
        bool finalIsTail = false;

        for (int i = 0; i < tokens.Length; i++)
        {
            (MagneticHeading? Hdg, bool IsTail, int Consumed, string? Error) orient = TryOrientation(tokens, i);
            if (orient.Error is not null)
            {
                return PR.Fail(orient.Error);
            }

            if (orient.Hdg is not null)
            {
                if (i + orient.Consumed != tokens.Length)
                {
                    return PR.Fail("takes the facing last — put FACE/TAIL or </> with a cardinal after the final target");
                }

                finalFacing = orient.Hdg;
                finalIsTail = orient.IsTail;
                break;
            }

            (PushDestination? leg, string? targetError) = ParseTarget(tokens[i]);
            if (targetError is not null)
            {
                return PR.Fail(targetError);
            }

            if (leg is null)
            {
                return PR.Fail(
                    $"target '{tokens[i]}' needs a sigil — $ for a spot ($6A), @ for a gate or helipad (@D15), # for a graph node (#1926), "
                        + "~ for a marked point (~37.61523/-122.38604/090)"
                );
            }

            legs.Add(leg);
        }

        if (legs.Count == 0)
        {
            return PR.Fail("needs at least one target");
        }

        if ((finalFacing is not null) && (legs[^1].FreePose?.Facing is not null))
        {
            return PR.Fail(FacingGivenTwice);
        }

        return PR.Ok(new PushbackMultiCommand(legs, finalFacing, forced) { IsTail = finalIsTail });
    }

    /// <summary>
    /// Reads an orientation (<c>&lt;C</c>, <c>&gt;C</c>, <c>FACE C</c>, <c>TAIL C</c>) starting at
    /// <paramref name="start"/>. Returns the resolved magnetic facing, whether it was named by the tail (<c>TAIL</c>,
    /// <c>&lt;</c>), how many tokens it used, and a message when the tokens looked like an orientation but did not parse
    /// as one.
    /// </summary>
    private static (MagneticHeading? Hdg, bool IsTail, int Consumed, string? Error) TryOrientation(string[] tokens, int start)
    {
        if (start >= tokens.Length)
        {
            return (null, false, 0, null);
        }

        string t = tokens[start];

        // <C / >C — single token, arrow + cardinal (no whitespace).
        if (t.Length >= 2 && ((t[0] == '<') || (t[0] == '>')))
        {
            bool tail = t[0] == '<';
            int? card = ParseCardinal(t[1..]);
            if (card is null)
            {
                return (null, false, 0, $"invalid cardinal '{t[1..]}' after '{t[0]}'");
            }

            int facing = tail ? (card.Value + 180) % 360 : card.Value;
            if (facing == 0)
            {
                facing = 360;
            }

            return (new MagneticHeading(facing), tail, 1, null);
        }

        // FACE C / TAIL C — two tokens.
        bool isFace = t.Equals("FACE", StringComparison.OrdinalIgnoreCase);
        bool isTail = t.Equals("TAIL", StringComparison.OrdinalIgnoreCase);
        if (isFace || isTail)
        {
            if (start + 1 >= tokens.Length)
            {
                return (null, false, 0, $"{t.ToUpperInvariant()} requires a cardinal direction (N/NE/E/SE/S/SW/W/NW)");
            }

            int? card = ParseCardinal(tokens[start + 1]);
            if (card is null)
            {
                return (null, false, 0, $"invalid cardinal '{tokens[start + 1]}' after {t.ToUpperInvariant()}");
            }

            int facing = isTail ? (card.Value + 180) % 360 : card.Value;
            if (facing == 0)
            {
                facing = 360;
            }

            return (new MagneticHeading(facing), isTail, 2, null);
        }

        return (null, false, 0, null);
    }

    /// <summary>The eight cardinal tokens the pushback grammar accepts, in 45° order from north.</summary>
    private static readonly string[] Cardinals = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

    /// <summary>The eight cardinals as words, in the order of <see cref="Cardinals"/>.</summary>
    private static readonly string[] CardinalWords = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];

    /// <summary>
    /// A heading as the 8-point compass word a push readback speaks (90 → <c>east</c>), on the same sector boundaries
    /// as <see cref="CardinalToken"/>: a heading between two of the eight points goes to the nearest.
    /// </summary>
    /// <param name="heading">The magnetic heading.</param>
    /// <returns>north, northeast, east, southeast, south, southwest, west or northwest.</returns>
    internal static string CardinalWord(MagneticHeading heading) => CardinalWords[CardinalBucket(heading)];

    private static int CardinalBucket(MagneticHeading heading) => (int)Math.Round((((heading.Degrees % 360.0) + 360.0) % 360.0) / 45.0) % 8;

    /// <summary>
    /// The cardinal token that renders a facing back into the command grammar (90 → <c>E</c>) — the inverse of
    /// <see cref="ParseCardinal"/> over the eight headings it produces, so a canonical form round-trips. A
    /// facing that is not one of the eight snaps to the nearest, the rule the ground view's own facing menu
    /// already applies when it composes a <c>PUSH FACE &lt;cardinal&gt;</c>.
    /// </summary>
    internal static string CardinalToken(MagneticHeading heading) => Cardinals[CardinalBucket(heading)];

    /// <summary>
    /// 8-point compass cardinal → magnetic heading degrees.
    /// Returns null for invalid input. North maps to 360 to match display semantics.
    /// </summary>
    private static int? ParseCardinal(string s) =>
        s.ToUpperInvariant() switch
        {
            "N" => 360,
            "NE" => 45,
            "E" => 90,
            "SE" => 135,
            "S" => 180,
            "SW" => 225,
            "W" => 270,
            "NW" => 315,
            _ => null,
        };

    /// <summary>
    /// Parses TAXI path [RWY runway] [HS runway...].
    /// Also handles trailing runway: TAXI T U W 30 → path=[T,U,W], dest=30, and a lone runway:
    /// TAXI 1L → path=[], dest=1L (only honoured when the aircraft is already at that runway).
    /// Keywords: HS starts hold-short list, RWY sets destination runway.
    /// </summary>
    internal static PR ParseTaxi(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("TAXI requires a path");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (RepeatedTaxiFailure(tokens) is { } repeatedTaxi)
        {
            return repeatedTaxi;
        }

        return ParseTaxiTokens(tokens, detectTrailingRunway: true);
    }

    private const string ReRouteTaxiNeedsPathMessage = "RTAXI requires a path";

    private const string TaxiToParkingNeedsPathMessage = "TTP needs a taxi route; use TAXIAUTO @GATE to route automatically";

    private const string TaxiToParkingOtherStandMessage = "TTP taxis to the gate in the flight plan remarks; use TAXI ... @{stand} for another stand";

    /// <summary>
    /// Parses RTAXI path [HS …] [CROSS …] [EXP]: the TAXI grammar (<see cref="ParseTaxiTokens"/>), wrapped as a re-route that
    /// keeps the aircraft's taxi destination. A path is required; a trailing destination is kept for the handler to compare.
    /// </summary>
    internal static PR ParseReRouteTaxi(string? arg)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (tokens.Length == 0)
        {
            return PR.Fail(ReRouteTaxiNeedsPathMessage);
        }

        PR parsed = ParseTaxiTokens(tokens, detectTrailingRunway: true);
        if ((!parsed.IsSuccess) || (parsed.Value is not TaxiCommand taxi))
        {
            return parsed;
        }

        return (taxi.Path.Count == 0) ? PR.Fail(ReRouteTaxiNeedsPathMessage) : PR.Ok(new ReRouteTaxiCommand(taxi));
    }

    /// <summary>
    /// Parses TTP path [HS …] [CROSS …] [NODEL] [EXP]: the TAXI grammar (<see cref="ParseTaxiTokens"/>) with the flight-plan-remark
    /// stand's destination <c>@GATE</c> placed ahead of the first modifier, so the clearance reads, logs, reads back and
    /// replays as the <c>TAXI … @GATE</c> it expands to. A path is required; a stand of its own or the <c>RWY</c> keyword the
    /// expansion cannot carry is refused.
    /// </summary>
    internal static PR ParseTaxiToParking(string? arg)
    {
        string[] tokens = arg?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (tokens.Length == 0)
        {
            return PR.Fail(TaxiToParkingNeedsPathMessage);
        }

        if (RepeatedTaxiFailure(tokens) is { } repeatedTaxi)
        {
            return repeatedTaxi;
        }

        if (tokens.Any(IsOtherStandOrRunwayToken))
        {
            return PR.Fail(TaxiToParkingOtherStandMessage);
        }

        PR parsed = ParseTaxiTokens(WithRemarkGate(tokens), detectTrailingRunway: true);
        if ((!parsed.IsSuccess) || (parsed.Value is not TaxiCommand taxi))
        {
            return parsed;
        }

        return (taxi.Path.Count == 0) ? PR.Fail(TaxiToParkingNeedsPathMessage) : parsed;
    }

    private static bool IsOtherStandOrRunwayToken(string token) => token.StartsWith('@') || token.Equals("RWY", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The typed route with <c>@GATE</c> ahead of the first modifier keyword, where the TAXI grammar reads it as the parking
    /// destination: inside or after a hold-short or crossing clause it is a target of that clause instead.
    /// </summary>
    private static string[] WithRemarkGate(string[] tokens)
    {
        var placed = new List<string>(tokens.Length + 1);
        bool inserted = false;
        foreach (string token in tokens)
        {
            if ((!inserted) && IsGateInsertionKeyword(token))
            {
                placed.Add(RemarkGateToken);
                inserted = true;
            }

            placed.Add(token);
        }

        if (!inserted)
        {
            placed.Add(RemarkGateToken);
        }

        return [.. placed];
    }

    private const string RemarkGateToken = "@" + GroundCommandHandler.RemarkGateAlias;

    private static bool IsGateInsertionKeyword(string token) =>
        token.Equals("HS", StringComparison.OrdinalIgnoreCase)
        || token.Equals("CROSS", StringComparison.OrdinalIgnoreCase)
        || token.Equals("EXP", StringComparison.OrdinalIgnoreCase)
        || token.Equals("NODEL", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a bare <c>@*</c> destination is refused with: the wildcard needs the stand-name prefix it matches.</summary>
    private const string BareStandWildcardMessage = "@* needs a stand-name prefix: @B* taxis to a free stand whose name starts with B";

    /// <summary>
    /// A <c>@*</c> destination: the stand wildcard (<see cref="GroundCommandHandler.IsStandPrefix"/>) with no prefix before the
    /// <c>*</c>, which would match every stand.
    /// </summary>
    private static bool IsBareStandWildcard(string token) => token == "@*";

    private const string RepeatedTaxiMessage = "TAXI given twice: send the route once, after a single TAXI";

    /// <summary>
    /// A leading TAXI inside a taxi route would be read as a taxiway name and fail later as
    /// "Cannot find taxiway TAXI in layout."; refuse it with the message instead. Only the leading
    /// token is checked, since KA and other real taxiways look like command words.
    /// </summary>
    private static PR? RepeatedTaxiFailure(string[] tokens) =>
        (tokens.Length > 0) && tokens[0].Equals("TAXI", StringComparison.OrdinalIgnoreCase) ? PR.Fail(RepeatedTaxiMessage) : null;

    /// <summary>
    /// Parses RWY {runway} [TAXI] path [HS runway...].
    /// Standalone RWY {runway} (no path) returns AssignRunwayCommand.
    /// </summary>
    internal static PR ParseRwyTaxi(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("RWY requires a runway ID");
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Fail("RWY requires a runway ID");
        }

        string destRunway = tokens[0].ToUpperInvariant();
        int startIdx = 1;

        // Skip optional TAXI keyword
        if (startIdx < tokens.Length && tokens[startIdx].Equals("TAXI", StringComparison.OrdinalIgnoreCase))
        {
            startIdx++;
        }

        string[] remaining = tokens[startIdx..];
        if (remaining.Length == 0)
        {
            // Standalone RWY {runway} — assign runway without taxi
            return PR.Ok(new AssignRunwayCommand(destRunway));
        }

        if (RepeatedTaxiFailure(remaining) is { } repeatedTaxi)
        {
            return repeatedTaxi;
        }

        PR result = ParseTaxiTokens(remaining, detectTrailingRunway: false);
        if (!result.IsSuccess || result.Value is not TaxiCommand taxi)
        {
            return result.IsSuccess ? PR.Fail("invalid RWY taxi path") : result;
        }

        if (taxi.DestinationParking is not null || taxi.DestinationSpot is not null)
        {
            return PR.Fail("a taxi clearance cannot name both a runway (RWY) and a parking/spot destination");
        }

        return PR.Ok(
            new TaxiCommand(
                taxi.Path,
                taxi.HoldShorts,
                taxi.Expedite,
                destRunway,
                taxi.NoDelete,
                taxi.DestinationParking,
                taxi.CrossRunways,
                taxi.DestinationSpot,
                taxi.PathTurnHints
            )
        );
    }

    /// <summary>
    /// Shared taxi token parser. Handles path, HS, RWY, CROSS keywords, @parking, and $spot tokens.
    /// If detectTrailingRunway is true and no explicit RWY keyword was found,
    /// treats the last path token as a destination runway if it looks like one.
    /// Outside an HS clause, a token starting with @ sets DestinationParking; a token starting with $ joins
    /// the path in order and only a trailing one becomes DestinationSpot, so a spot named before a @gate
    /// ("A $7B @E2") is a via the route passes through and the two destination fields are never both set.
    /// An HS clause owns every following token until the next keyword: <c>$17</c> there is a spot
    /// hold-short target and <c>@A12</c> is rejected (ATCTrainer grammar — the path optionally ends
    /// with a runway, parking, or spot destination, then the hold-short list follows).
    /// </summary>
    internal static PR ParseTaxiTokens(string[] tokens, bool detectTrailingRunway)
    {
        if (tokens.Length == 0)
        {
            return PR.Fail("empty taxi route");
        }

        var path = new List<string>();
        var pathTurnHints = new List<TurnDirection?>();
        var holdShorts = new List<HoldShortTarget>();
        List<string>? crossRunways = null;
        string? destRunway = null;
        string? destParking = null;
        string? destSpot = null;
        bool inHoldShort = false;
        bool inRwy = false;
        bool inCross = false;
        bool noDelete = false;
        bool expedite = false;

        foreach (string token in tokens)
        {
            if (token.Equals("NODEL", StringComparison.OrdinalIgnoreCase))
            {
                noDelete = true;
                continue;
            }

            // EXP ("taxi without delay", 7110.65 §3-7-2.j) is a reserved keyword: it ends an HS / CROSS / RWY list
            // rather than being read as a hold-short target, a crossing or a runway.
            if (token.Equals("EXP", StringComparison.OrdinalIgnoreCase))
            {
                expedite = true;
                inHoldShort = false;
                inRwy = false;
                inCross = false;
                continue;
            }

            if (token.Equals("HS", StringComparison.OrdinalIgnoreCase))
            {
                inHoldShort = true;
                inRwy = false;
                inCross = false;
                continue;
            }

            if (token.Equals("RWY", StringComparison.OrdinalIgnoreCase))
            {
                inRwy = true;
                inHoldShort = false;
                inCross = false;
                continue;
            }

            if (token.Equals("CROSS", StringComparison.OrdinalIgnoreCase))
            {
                inCross = true;
                inHoldShort = false;
                inRwy = false;
                continue;
            }

            if (inRwy)
            {
                destRunway = token.ToUpperInvariant();
                inRwy = false;
                continue;
            }

            if (inCross)
            {
                crossRunways ??= [];
                crossRunways.Add(token.ToUpperInvariant());
                continue;
            }

            if (inHoldShort)
            {
                if (!HoldShortTarget.TryParse(token, out HoldShortTarget holdShortTarget, out string? holdShortError))
                {
                    return PR.Fail(holdShortError!);
                }

                holdShorts.Add(holdShortTarget);
                continue;
            }

            // @token = parking destination, $token = spot destination (strip prefix); @{prefix}* is any free stand by name
            if (token.StartsWith('@') && token.Length > 1)
            {
                if (IsBareStandWildcard(token))
                {
                    return PR.Fail(BareStandWildcardMessage);
                }

                destParking = token[1..].ToUpperInvariant();
                continue;
            }

            // $token = spot. Collected in path order; only a trailing one is the destination (below).
            if (token.StartsWith('$') && token.Length > 1)
            {
                path.Add(token.ToUpperInvariant());
                pathTurnHints.Add(null);
                continue;
            }

            // #nodeId = node reference (pass through as-is, no uppercasing)
            if (token.StartsWith('#') && token.Length > 1)
            {
                path.Add(token);
                pathTurnHints.Add(null);
                continue;
            }

            // A leading > / < prefixes a per-taxiway turn-direction hint ("> A" = right onto A).
            (TurnDirection? hint, string? name) = StripTurnHint(token);
            path.Add(name.ToUpperInvariant());
            pathTurnHints.Add(hint);
        }

        // A trailing spot is the destination ("TAXI T5 $5A"); every earlier one is a via the route has to
        // pass through ("TAXI A $7B @E2" — through 7B's lane, park at E2). A clearance that already names a
        // gate has its destination, so even its last spot stays a via — the two can never both be set.
        if (destParking is null && path.Count > 0 && path[^1].StartsWith('$'))
        {
            destSpot = path[^1][1..];
            path.RemoveAt(path.Count - 1);
            pathTurnHints.RemoveAt(pathTurnHints.Count - 1);
        }

        // If no explicit RWY keyword, check if last path token is a runway. A lone runway token
        // (TAXI 1L) is a destination too — the aircraft is expected to already be at that runway;
        // TryTaxi enforces that. A runway followed by taxiways (TAXI 28R G D) stays a path
        // segment the aircraft taxis along, as does a runway before a parking / spot destination
        // (TAXI G 28R @B12 taxis along 28R to the ramp — the destination is the ramp).
        if (detectTrailingRunway && destRunway is null && destParking is null && destSpot is null && path.Count >= 1)
        {
            string last = path[^1];
            if (CommandParser.IsRunwayArg(last))
            {
                destRunway = last;
                path.RemoveAt(path.Count - 1);
                pathTurnHints.RemoveAt(pathTurnHints.Count - 1);
            }
        }

        // Carry hints only when at least one taxiway was actually prefixed; otherwise leave null so
        // the common un-hinted command is unchanged and the parallel list never desyncs from Path.
        List<TurnDirection?>? turnHints = pathTurnHints.Exists(h => h is not null) ? pathTurnHints : null;

        // A takeoff-runway assignment and a ramp destination contradict each other (7110.65 §3-7-2.b's
        // leading-runway form is for an assigned takeoff runway).
        if (destRunway is not null && (destParking is not null || destSpot is not null || path.Exists(t => t.StartsWith('$'))))
        {
            return PR.Fail("a taxi clearance cannot name both a runway (RWY) and a parking/spot destination");
        }

        // Allow an empty path when a destination is set (the handler resolves the route)
        if (path.Count == 0 && destRunway is null && destParking is null && destSpot is null)
        {
            return PR.Fail("empty taxi route");
        }

        return PR.Ok(new TaxiCommand(path, holdShorts, expedite, destRunway, noDelete, destParking, crossRunways, destSpot, turnHints));
    }

    /// <summary>
    /// Splits an optional leading turn-direction glyph off a taxiway token: <c>&gt;A</c> → (Right, "A"),
    /// <c>&lt;B7</c> → (Left, "B7"), <c>C</c> → (null, "C"). A bare glyph with no following name is left
    /// intact (returned as the name) so it fails the later taxiway lookup rather than adding an empty leg.
    /// </summary>
    private static (TurnDirection? Hint, string Name) StripTurnHint(string token)
    {
        if (token.Length > 1)
        {
            if (token[0] == '>')
            {
                return (TurnDirection.Right, token[1..]);
            }

            if (token[0] == '<')
            {
                return (TurnDirection.Left, token[1..]);
            }
        }

        return (null, token);
    }

    /// <summary>What TAXIALL is refused with for a <c>@{prefix}*</c> or bare <c>@*</c> destination.</summary>
    private const string TaxiAllStandPrefixMessage = "TAXIALL takes a stand name, not a prefix (@B*); use TAXIAUTO @B* per aircraft";

    /// <summary>
    /// Parses TAXIALL {runway|@spot}.
    /// Each parked aircraft gets A* pathfinding to the destination.
    /// </summary>
    internal static PR ParseTaxiAll(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("TAXIALL requires a destination");
        }

        string token = arg.Trim();
        if (token.Length == 0)
        {
            return PR.Fail("TAXIALL requires a destination");
        }

        // TAXIALL sends every parked aircraft to one stand; a prefix (and a bare @*) is TAXIAUTO's, one aircraft at a time.
        if (token.StartsWith('@') && token.EndsWith('*'))
        {
            return PR.Fail(TaxiAllStandPrefixMessage);
        }

        if (token.StartsWith('@') && token.Length > 1)
        {
            return PR.Ok(new TaxiAllCommand(DestinationParking: token[1..].ToUpperInvariant()));
        }

        if (token.StartsWith('$') && token.Length > 1)
        {
            return PR.Ok(new TaxiAllCommand(DestinationSpot: token[1..].ToUpperInvariant()));
        }

        return PR.Ok(new TaxiAllCommand(DestinationRunway: token.ToUpperInvariant()));
    }

    /// <summary>
    /// Parses TAXIAUTO {runway|@parking|$spot} — the same destination sigils as TAXI. The handler uses A*
    /// pathfinding to discover a taxiway sequence from the aircraft's current position and delegates to the
    /// regular Taxi pipeline. A trailing <c>EXP</c> is "taxi without delay" (7110.65 §3-7-2.j).
    /// </summary>
    internal static PR ParseTaxiAuto(string? arg)
    {
        const string MissingDestination = "TAXIAUTO requires a destination (runway, @parking, or $spot)";
        if (arg is null)
        {
            return PR.Fail(MissingDestination);
        }

        List<string> tokens = [.. arg.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        bool expedite = tokens.RemoveAll(t => t.Equals("EXP", StringComparison.OrdinalIgnoreCase)) > 0;
        if (tokens.Count == 0)
        {
            return PR.Fail(MissingDestination);
        }

        if (tokens.Count > 1)
        {
            return PR.Fail($"TAXIAUTO takes one destination, got '{string.Join(" ", tokens)}'");
        }

        string token = tokens[0];
        if (IsBareStandWildcard(token))
        {
            return PR.Fail(BareStandWildcardMessage);
        }

        if (token.StartsWith('@') && token.Length > 1)
        {
            return PR.Ok(new TaxiAutoCommand(null, token[1..].ToUpperInvariant(), null, expedite));
        }

        if (token.StartsWith('$') && token.Length > 1)
        {
            return PR.Ok(new TaxiAutoCommand(null, null, token[1..].ToUpperInvariant(), expedite));
        }

        return PR.Ok(new TaxiAutoCommand(token.ToUpperInvariant(), null, null, expedite));
    }

    /// <summary>
    /// Parses RES [CROSS &lt;rwy&gt; [&lt;rwy&gt;...]] [HS &lt;target&gt; [&lt;target&gt;...]].
    /// CROSS and HS modifiers are independent and can appear in either order;
    /// each is a mode that consumes subsequent tokens until the next mode-switch
    /// keyword. Runway/target tokens are uppercased.
    /// </summary>
    internal static PR ParseResume(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new ResumeCommand([], []));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Ok(new ResumeCommand([], []));
        }

        var crossRunways = new List<string>();
        var holdShorts = new List<HoldShortTarget>();
        ParseMode mode = ParseMode.None;

        foreach (string raw in tokens)
        {
            if (raw.Equals("CROSS", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseMode.Cross;
                continue;
            }
            if (raw.Equals("HS", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseMode.HoldShort;
                continue;
            }

            switch (mode)
            {
                case ParseMode.Cross:
                    crossRunways.Add(raw.ToUpperInvariant());
                    break;
                case ParseMode.HoldShort:
                    if (!HoldShortTarget.TryParse(raw, out HoldShortTarget holdShortTarget, out string? holdShortError))
                    {
                        return PR.Fail(holdShortError!);
                    }

                    holdShorts.Add(holdShortTarget);
                    break;
                default:
                    return PR.Fail($"RES: unexpected argument '{raw}' (expected CROSS, HS, or no argument)");
            }
        }

        // If a keyword appeared but no targets followed, fail with an actionable message.
        if (mode == ParseMode.Cross && crossRunways.Count == 0)
        {
            return PR.Fail("RES CROSS requires at least one runway");
        }
        if (mode == ParseMode.HoldShort && holdShorts.Count == 0)
        {
            return PR.Fail("RES HS requires at least one target");
        }

        return PR.Ok(new ResumeCommand(crossRunways, holdShorts));
    }

    private enum ParseMode
    {
        None,
        Cross,
        HoldShort,
    }

    /// <summary>
    /// Parses CROSS [&lt;rwy&gt; [&lt;rwy&gt;...]] [HS &lt;target&gt; [&lt;target&gt;...]].
    /// The verb starts in "cross" mode, so leading tokens are crossing runways; an
    /// <c>HS</c> keyword switches to hold-short targets. Bare CROSS (no argument)
    /// produces <c>CrossRunwayCommand([], [])</c>, which clears the next uncleared
    /// hold-short on the route. Mirrors <see cref="ParseResume"/>'s mode loop.
    /// </summary>
    internal static PR ParseCross(string? arg)
    {
        if (arg is null)
        {
            return PR.Ok(new CrossRunwayCommand([], [], Expedite: false));
        }

        string[] tokens = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return PR.Ok(new CrossRunwayCommand([], [], Expedite: false));
        }

        var crossRunways = new List<string>();
        var holdShorts = new List<HoldShortTarget>();
        ParseMode mode = ParseMode.Cross;
        bool expedite = false;

        foreach (string raw in tokens)
        {
            // EXP ("cross without delay", 7110.65 §3-7-2.j) is reserved: it ends the runway / HS list.
            if (raw.Equals("EXP", StringComparison.OrdinalIgnoreCase))
            {
                if ((mode == ParseMode.HoldShort) && (holdShorts.Count == 0))
                {
                    return PR.Fail("CROSS HS requires at least one target");
                }

                expedite = true;
                mode = ParseMode.None;
                continue;
            }

            if (raw.Equals("HS", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseMode.HoldShort;
                continue;
            }
            if (raw.Equals("CROSS", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseMode.Cross;
                continue;
            }

            switch (mode)
            {
                case ParseMode.Cross:
                    crossRunways.Add(raw.ToUpperInvariant());
                    break;
                case ParseMode.HoldShort:
                    if (!HoldShortTarget.TryParse(raw, out HoldShortTarget holdShortTarget, out string? holdShortError))
                    {
                        return PR.Fail(holdShortError!);
                    }

                    holdShorts.Add(holdShortTarget);
                    break;
                default:
                    return PR.Fail($"CROSS: unexpected argument '{raw}'");
            }
        }

        // A keyword with no targets following is an actionable error.
        if (mode == ParseMode.HoldShort && holdShorts.Count == 0)
        {
            return PR.Fail("CROSS HS requires at least one target");
        }

        // A hold-short-only CROSS crosses nothing, so it has nothing to expedite.
        if (expedite && (crossRunways.Count == 0) && (holdShorts.Count > 0))
        {
            return PR.Fail("CROSS EXP needs a runway to cross: CROSS <runway> [HS <target>] EXP, or bare CROSS EXP for the next hold short");
        }

        return PR.Ok(new CrossRunwayCommand(crossRunways, holdShorts, expedite));
    }

    /// <summary>
    /// Parses HS target (taxiway or runway).
    /// </summary>
    internal static PR ParseHoldShort(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("HS requires a target");
        }

        if (arg.Trim().Length == 0)
        {
            return PR.Fail("HS requires a target");
        }

        if (!HoldShortTarget.TryParse(arg, out HoldShortTarget target, out string? error))
        {
            return PR.Fail(error!);
        }

        return PR.Ok(new HoldShortCommand(target));
    }

    /// <summary>
    /// Parses FOLLOWG callsign (ground follow).
    /// </summary>
    internal static PR ParseFollowGround(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("FOLLOWG requires a callsign");
        }

        string callsign = arg.Trim();
        if (callsign.Length == 0)
        {
            return PR.Fail("FOLLOWG requires a callsign");
        }

        return PR.Ok(new FollowGroundCommand(callsign));
    }

    /// <summary>
    /// Parses GIVEWAY / BEHIND callsign.
    /// </summary>
    internal static PR ParseGiveWay(string? arg)
    {
        if (arg is null)
        {
            return PR.Fail("GIVEWAY requires a callsign");
        }

        // GW {callsign} [{runway/taxiway}]
        // The optional location is a single token (runway or taxiway name).
        // If there are more tokens, this is a compound form handled by ParseBlock.
        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return PR.Fail("GIVEWAY requires a callsign");
        }

        string callsign = parts[0].ToUpperInvariant();
        string? location = parts.Length == 2 ? parts[1].Trim().ToUpperInvariant() : null;
        return PR.Ok(new GiveWayCommand(callsign, location));
    }

    /// <summary>
    /// Parses the argument of an exit command (EL/ER/EXIT) into an optional
    /// taxiway plus the NODEL/EXP keyword modifiers, accepted in any order. The
    /// first token that is not a recognized modifier is taken as the taxiway
    /// name; any further non-modifier token is an error. A hold-short alias
    /// (<c>HS</c>) is never a taxiway, so <c>ER HS F</c> splits as <c>ER, HS F</c>.
    /// </summary>
    private static (string? Taxiway, bool NoDelete, bool Expedite, string? Error) ParseExitModifiers(string? arg)
    {
        string? taxiway = null;
        bool noDelete = false;
        bool expedite = false;

        if (arg is null)
        {
            return (null, false, false, null);
        }

        foreach (string token in arg.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("NODEL", StringComparison.OrdinalIgnoreCase))
            {
                noDelete = true;
            }
            else if (token.Equals("EXP", StringComparison.OrdinalIgnoreCase))
            {
                expedite = true;
            }
            else if (CommandRegistry.IsAliasFor(CanonicalCommandType.HoldShort, token))
            {
                return (null, false, false, $"'{token.ToUpperInvariant()}' is the hold-short command, not an exit taxiway");
            }
            else if (taxiway is null)
            {
                taxiway = token.ToUpperInvariant();
            }
            else
            {
                return (null, false, false, $"unexpected token '{token}'");
            }
        }

        return (taxiway, noDelete, expedite, null);
    }

    /// <summary>
    /// Parses EL [taxiway] [NODEL] [EXP] in any modifier order.
    /// </summary>
    internal static PR ParseExitLeft(string? arg)
    {
        (string? taxiway, bool noDelete, bool expedite, string? error) = ParseExitModifiers(arg);
        return error is not null ? PR.Fail($"EL: {error}") : PR.Ok(new ExitLeftCommand(noDelete, taxiway, expedite));
    }

    /// <summary>
    /// Parses ER [taxiway] [NODEL] [EXP] in any modifier order.
    /// </summary>
    internal static PR ParseExitRight(string? arg)
    {
        (string? taxiway, bool noDelete, bool expedite, string? error) = ParseExitModifiers(arg);
        return error is not null ? PR.Fail($"ER: {error}") : PR.Ok(new ExitRightCommand(noDelete, taxiway, expedite));
    }

    /// <summary>
    /// Parses EXIT taxiway [NODEL] [EXP]. The taxiway is required.
    /// </summary>
    internal static PR ParseExitTaxiway(string arg)
    {
        (string? taxiway, bool noDelete, bool expedite, string? error) = ParseExitModifiers(arg);
        if (error is not null)
        {
            return PR.Fail($"EXIT: {error}");
        }

        return taxiway is null ? PR.Fail("EXIT requires a taxiway") : PR.Ok(new ExitTaxiwayCommand(taxiway, noDelete, expedite));
    }
}

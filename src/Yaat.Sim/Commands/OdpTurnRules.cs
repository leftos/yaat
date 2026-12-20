using System.Text.Json;
using Yaat.Sim.Data.Odps;

namespace Yaat.Sim.Commands;

/// <summary>
/// The controller's turn direction on an obstacle departure or a VCOA (<c>CTO ODP32 TL</c>, <c>CTO VCOA32 TR</c>) against the clause:
/// the turn it bars (a <c>turn_not_authorised</c> note), the first turn it publishes, and where a turn it leaves open is written.
/// </summary>
internal static class OdpTurnRules
{
    private const string NotAuthorisedNote = "turn_not_authorised";
    private const string EitherNote = "turn_either";

    /// <summary>The turn the clause's notes do not authorise; null when none is barred.</summary>
    internal static TurnDirection? Barred(OdpProcedure clause) =>
        clause
            .Notes.Select(note =>
                (note.TryGetValue(NotAuthorisedNote, out JsonElement value) && (value.ValueKind == JsonValueKind.String))
                    ? FromLetter(value.GetString())
                    : null
            )
            .FirstOrDefault(turn => turn is not null);

    /// <summary>
    /// The clause's first published turn: for a range of headings the range's turn, else the assigned heading's; for legs the first
    /// turn on the legs up to and including the first direct-to-fix leg, else the turn onto course. Null when the turn is open: none
    /// published, or a <c>turn_either</c> note.
    /// </summary>
    internal static TurnDirection? Published(OdpProcedure clause, OdpPath path)
    {
        if (clause.Notes.Any(note => note.ContainsKey(EitherNote)))
        {
            return null;
        }

        if (clause.HeadingRange is { } range)
        {
            return FromLetter(range.Turn ?? clause.AssignedHeading?.Turn);
        }

        return LegsTurn(path.Legs) ?? FromLetter(path.OnCourseTurn);
    }

    /// <summary>The first turn on the legs up to and including the first direct-to-fix leg; null for none.</summary>
    private static TurnDirection? LegsTurn(IReadOnlyList<OdpLegEntry> legs)
    {
        foreach (OdpLegEntry leg in legs)
        {
            if (FromLetter(leg.Turn) is { } turn)
            {
                return turn;
            }

            if (IsDirect(leg))
            {
                return null;
            }
        }

        return null;
    }

    private static bool IsDirect(OdpLegEntry leg) => string.Equals(leg.Type, "DF", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first turn a clause flies: the published one, else the controller's, else the way the clause does not bar.</summary>
    internal static TurnDirection? FirstTurn(OdpProcedure clause, OdpPath path, TurnDirection? requested) =>
        Published(clause, path) ?? requested ?? Opposite(Barred(clause));

    /// <summary>
    /// The turn written where the clause leaves its first turn open (<see cref="WithFirstTurn"/>): the controller's, else the way the
    /// clause does not bar; null when the clause publishes its turn.
    /// </summary>
    internal static TurnDirection? OpenTurn(OdpProcedure clause, OdpPath path, TurnDirection? requested) =>
        (Published(clause, path) is null) ? (requested ?? Opposite(Barred(clause))) : null;

    /// <summary>
    /// The refusal of the controller's turn, in order: a turn the clause bars, a turn opposite the one it publishes, any turn on a
    /// referral, then a turn on a clause that publishes none and has nowhere to fly one. Null when no turn is given or it is accepted.
    /// </summary>
    internal static string? Refuse(OdpProcedure clause, OdpPath path, TurnDirection? requested, OdpRouteResolver.OdpPlace place)
    {
        if (requested is not { } turn)
        {
            return null;
        }

        string lead = $"Unable {Word(turn)} turn, the runway {place.Runway} obstacle departure at {place.Airport}";
        TurnDirection? published = Published(clause, path);
        if (RefuseBarred(clause, turn, place) is { } barred)
        {
            return barred;
        }

        if ((published is { } flown) && (flown != turn))
        {
            return $"{lead} turns {Word(flown)}";
        }

        if (clause.Referral is { } referral)
        {
            return $"{lead} flies the {ReferralName(referral)} departure";
        }

        return ((published is not null) || HasOpenTurnTarget(clause, path)) ? null : $"{lead} has no turn to choose";
    }

    /// <summary>The departure a referral names, as the referral refusals name it: its SID id, else its name.</summary>
    private static string? ReferralName(OdpReferralEntry referral) => referral.SidId ?? referral.Name;

    /// <summary>The refusal of a turn the clause bars (a <c>turn_not_authorised</c> note); null for any other turn or none.</summary>
    internal static string? RefuseBarred(OdpProcedure clause, TurnDirection? requested, OdpRouteResolver.OdpPlace place) =>
        ((requested is { } turn) && (Barred(clause) == turn))
            ? $"Unable {Word(turn)} turn, {Word(turn)} turns not authorized on the runway {place.Runway} departure at {place.Airport}"
            : null;

    /// <summary>Whether an open turn has somewhere to go: a range of headings, a direct-to-fix leg, or a turn onto course.</summary>
    private static bool HasOpenTurnTarget(OdpProcedure clause, OdpPath path) =>
        (clause.HeadingRange is not null) || path.Legs.Any(IsDirect) || path.OnCourse;

    /// <summary>
    /// The procedure legs with an open first turn written where it is flown: the first direct-to-fix leg, else the last leg's turn
    /// onto course when it ends on course; only where that turn is not already set. A heading or course leg's own turn is never
    /// written. Unchanged when <paramref name="turn"/> is null.
    /// </summary>
    internal static List<ProcedureLeg> WithFirstTurn(List<ProcedureLeg> legs, TurnDirection? turn)
    {
        if (turn is null)
        {
            return legs;
        }

        int direct = legs.FindIndex(leg => leg.Type == ProcedureLegType.DirectToFix);
        if (direct >= 0)
        {
            legs[direct] = (legs[direct].Turn is null) ? new ProcedureLeg(legs[direct]) { Turn = turn } : legs[direct];
            return legs;
        }

        if ((legs.Count > 0) && legs[^1].JoinsRouteAhead && (legs[^1].OnCourseTurn is null))
        {
            legs[^1] = new ProcedureLeg(legs[^1]) { OnCourseTurn = turn };
        }

        return legs;
    }

    /// <summary>The turn as the token the controller types after the procedure: " TL", " TR", or "" for none.</summary>
    internal static string TokenSuffix(TurnDirection? turn) =>
        turn switch
        {
            TurnDirection.Left => " TL",
            TurnDirection.Right => " TR",
            _ => "",
        };

    /// <summary>The turn as an Odps file and a snapshot write it: "L", "R", or null.</summary>
    internal static string? ToLetter(TurnDirection? turn) =>
        turn switch
        {
            TurnDirection.Left => "L",
            TurnDirection.Right => "R",
            _ => null,
        };

    /// <summary>A turn written "L"/"R" or "Left"/"Right", in any case; null for anything else.</summary>
    internal static TurnDirection? FromLetter(string? text) =>
        string.IsNullOrEmpty(text)
            ? null
            : char.ToUpperInvariant(text[0]) switch
            {
                'L' => TurnDirection.Left,
                'R' => TurnDirection.Right,
                _ => null,
            };

    internal static TurnDirection? Opposite(TurnDirection? turn) =>
        turn switch
        {
            TurnDirection.Left => TurnDirection.Right,
            TurnDirection.Right => TurnDirection.Left,
            _ => null,
        };

    private static string Word(TurnDirection turn) => (turn == TurnDirection.Right) ? "right" : "left";
}

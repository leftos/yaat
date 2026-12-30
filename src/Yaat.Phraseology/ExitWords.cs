namespace Yaat.Phraseology;

/// <summary>
/// The words of a pilot's unable to leave the runway as instructed. A runway designator is written as the host gives it and spelled
/// when spoken.
/// </summary>
internal static class ExitWords
{
    /// <summary>The written text and the spoken body.</summary>
    internal static Phrase Words(ExitUnableItem item) =>
        item.Call switch
        {
            ExitCall.ByTaxiway call => Phrase.Plain("unable ") + Phrase.Taxiway(call.Taxiway) + Phrase.Plain("."),
            ExitCall.NoneAhead call => Phrase.Plain("unable, no ") + Phrase.Taxiway(call.Taxiway) + Phrase.Plain(" ahead."),
            ExitCall.OntoRunway call => new Phrase($"Unable runway {call.Runway}", $"unable runway {Spell(call.Runway)}."),
            ExitCall.RunwayBehind call => new Phrase($"Unable, runway {call.Runway} behind", $"unable, runway {Spell(call.Runway)} is behind us."),
            ExitCall.RunwayDoesNotCross call => new Phrase(
                $"Unable, runway {call.Runway} does not cross runway {call.LandingRunway}",
                $"unable, runway {Spell(call.Runway)} doesn't cross {Spell(call.LandingRunway)}."
            ),
            ExitCall.NoRoomShortOf call => new Phrase(
                $"Unable runway {call.Runway}: no room short of {call.ShortOf}",
                $"unable runway {Spell(call.Runway)}, not enough room short of {Spell(call.ShortOf)}."
            ),
            ExitCall.OnSide call => OnSide(call),
            ExitCall.Stopped call => Stopped(call.BackTaxiTo),
            _ => throw new ArgumentException($"Unknown exit call {item.Call.GetType().Name}", nameof(item)),
        };

    // Not Phrase.Runway: that one trims and upper-cases the written designator, which these calls write as given.
    private static string Spell(string runway) => NameWords.Runway(runway);

    private static Phrase OnSide(ExitCall.OnSide call)
    {
        string side = call.Side switch
        {
            ExitTurn.Left => "left",
            ExitTurn.Right => "right",
            _ => throw new ArgumentException($"Unknown exit turn {call.Side}", nameof(call)),
        };
        return new Phrase($"Unable {side} on runway {call.Runway}", $"unable {side} on runway {Spell(call.Runway)}.");
    }

    // The back-taxi taxiway is spoken as written, not spelled.
    private static Phrase Stopped(string? backTaxiTo) =>
        Phrase.Plain(backTaxiTo is null ? "unable to exit the runway." : $"unable to exit, request back-taxi to {backTaxiTo}.");
}

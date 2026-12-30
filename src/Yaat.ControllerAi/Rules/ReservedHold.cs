using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Rules;

/// <summary>A taxi request that a held push's reservation may hold, and what is needed to tell.</summary>
internal sealed record HoldQuestion
{
    /// <summary>The aircraft that asks, with its open request.</summary>
    public required AircraftPicture Asker { get; init; }

    /// <summary>The name of the rule that answers it, which owns the wait it records.</summary>
    public required string Rule { get; init; }

    /// <summary>The tick's reservations.</summary>
    public required Reservations Reservations { get; init; }

    /// <summary>The position's waits, which the answer changes.</summary>
    public required WaitGraph Waits { get; init; }

    /// <summary>The ids an aircraft yields to by itself or was told to wait for.</summary>
    public required Func<string, IEnumerable<string>> YieldsOf { get; init; }
}

/// <summary>A standby for the host to say, and why it is given.</summary>
/// <param name="Instruction">The standby.</param>
/// <param name="Why">Why, for the developer, and the rule that gives it.</param>
internal sealed record StandbyAnswer(Instruction.Standby Instruction, Reason Why);

/// <summary>What holds a taxi request.</summary>
/// <param name="By">The reservation.</param>
/// <param name="Standby">What to tell the crew; null when the request has had its answer.</param>
internal sealed record HeldRequest(Reservation By, StandbyAnswer? Standby);

/// <summary>
/// Holds a taxi request whose route would enter the alley a held push has reserved (<see cref="Reservations.TakenBy"/>): the crew is
/// told once per asking to stand by for the push, and the request waits on it.
/// </summary>
internal static class ReservedHold
{
    /// <summary>
    /// Whether a reservation holds the request. One that is held waits on the holder from now on, and one that is not waits for nothing
    /// under this rule. Nothing is judged, and no wait changes, when nothing could be said: the position cannot transmit and the request
    /// has its answer.
    /// </summary>
    /// <param name="question">The request.</param>
    /// <param name="canTransmit">The position may speak now.</param>
    /// <param name="wouldTaxi">Finds the route it would taxi, or null when there is none; called only when some reservation can hold it.</param>
    /// <returns>What holds it; null when nothing does.</returns>
    public static HeldRequest? Judge(HoldQuestion question, bool canTransmit, Func<FieldRoute?> wouldTaxi)
    {
        if (!canTransmit && AskOf(question.Asker).Answered)
        {
            return null;
        }

        if (ReservationOn(question, wouldTaxi) is not { } reservation)
        {
            question.Waits.Clear(question.Rule, question.Asker.Id);
            return null;
        }

        return new HeldRequest(reservation, StandBy(question, reservation));
    }

    /// <summary>The reservation whose alley the route would enter. It changes no wait.</summary>
    /// <param name="question">The request.</param>
    /// <param name="wouldTaxi">Finds the route, or null when there is none; called only when some reservation can hold the asker.</param>
    /// <returns>The reservation; null when none holds the request.</returns>
    public static Reservation? ReservationOn(HoldQuestion question, Func<FieldRoute?> wouldTaxi) =>
        (question.Reservations.Held.Count == 0) ? null : question.Reservations.TakenBy(question.Asker, question.Waits, question.YieldsOf, wouldTaxi);

    /// <summary>Records that the asker waits on the holder of the reservation.</summary>
    /// <param name="question">The request.</param>
    /// <param name="reservation">The reservation that holds it.</param>
    /// <returns>What to tell the crew; null when the request has had its answer.</returns>
    public static StandbyAnswer? StandBy(HoldQuestion question, Reservation reservation)
    {
        question.Waits.Set(question.Rule, question.Asker.Id, reservation.HolderId);
        if (AskOf(question.Asker).Answered)
        {
            return null;
        }

        string detail = $"taxi requested; standby: {reservation.HolderId} pushing off {reservation.StandName} ahead of you (it holds the alley)";
        return new StandbyAnswer(
            new Instruction.Standby(StandbyCause.PushingAhead, [reservation.HolderId]) { Stand = reservation.StandName },
            new Reason(question.Rule, detail)
        );
    }

    private static PilotAsk AskOf(AircraftPicture asker) =>
        asker.Ask ?? throw new ArgumentException($"{asker.Id} has no open taxi request to hold", nameof(asker));
}

using System.Diagnostics;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Rules;

/// <summary>What came of answering a taxi request on one tick.</summary>
public enum TaxiAnswerOutcome
{
    /// <summary>The taxi was issued.</summary>
    Issued,

    /// <summary>The request waits: for other traffic, for a held push, or for a route that can be put into words.</summary>
    Held,

    /// <summary>Nothing could be said yet; a later tick tries again.</summary>
    NotSaid,
}

/// <summary>A taxi request whose goal is known, and what is needed to answer it.</summary>
internal sealed record TaxiRequest
{
    /// <summary>What the answer is chosen from; its asker has its open request.</summary>
    public required TaxiQuestion Question { get; init; }

    /// <summary>The same request as a held push's reservation holds it, with the name of the rule that answers.</summary>
    public required HoldQuestion Hold { get; init; }

    /// <summary>The reservation that <see cref="TaxiQuestion.EntersReservedAlley"/> last found; null when it found none.</summary>
    public required Func<Reservation?> ReservationFound { get; init; }

    /// <summary>Why a taxi to the goal is given, for the developer.</summary>
    public required string Why { get; init; }

    /// <summary>The position may speak now.</summary>
    public required bool CanTransmit { get; init; }

    /// <summary>The position's desk.</summary>
    public required Desk Desk { get; init; }

    /// <summary>What the position remembers of the asker.</summary>
    public required AircraftMemory Memory { get; init; }
}

/// <summary>What was decided on a taxi request, for the host to say and to remember.</summary>
internal sealed record TaxiReply
{
    /// <summary>What came of it.</summary>
    public required TaxiAnswerOutcome Outcome { get; init; }

    /// <summary>The instruction to send, numbered by the desk; null when nothing is said on this tick.</summary>
    public IssuedInstruction? Issued { get; init; }

    /// <summary>What is wrong with the wait; null when it ends by itself.</summary>
    public Finding.EndlessTaxiWait? Finding { get; init; }

    /// <summary>The route of the taxi that was issued; null for any other outcome.</summary>
    public WordedRoute? Route { get; init; }

    /// <summary>The reservation that holds the request; null when none does.</summary>
    public Reservation? HeldBy { get; init; }
}

/// <summary>
/// Answers a taxi request with what <see cref="TaxiChoice"/> chooses: a taxi, or a standby said once per asking. It keeps the wait the
/// request leaves behind and what is remembered of it; the host words the answer and sends it.
/// </summary>
internal static class TaxiAnswer
{
    /// <summary>Answers the request. No route is asked for on a tick that could not transmit the answer.</summary>
    /// <param name="request">The request.</param>
    /// <returns>What was decided.</returns>
    /// <exception cref="ArgumentException">The asker has no open request.</exception>
    public static TaxiReply To(TaxiRequest request)
    {
        PilotAsk ask = AskOf(request);
        if (!IsReady(request, ask))
        {
            // The desk would only keep the think time running now, and there is no answer to give it yet.
            request.Memory.StartThinking(request.Hold.Rule, request.Question.Traffic.NowSeconds);
            return new TaxiReply { Outcome = TaxiAnswerOutcome.NotSaid };
        }

        return TaxiChoice.ForRequest(request.Question, ask.FirstAskedAtSeconds, request.Memory) switch
        {
            TaxiChoice.Standby standby => StandBy(request, ask, standby),
            TaxiChoice.Reserved => HoldForPush(request, ask),
            TaxiChoice.Issue issue => Issue(request, ask, issue),
            var other => throw new UnreachableException($"{other.GetType().Name} is no answer to a taxi request"),
        };
    }

    private static bool IsReady(TaxiRequest request, PilotAsk ask) =>
        request.CanTransmit
        && (request.Question.Traffic.NowSeconds >= ask.HeardAtSeconds + Pacing.ThinkSeconds(request.Question.Asker.Id, request.Hold.Rule));

    /// <summary>
    /// Records what the asker waits on and tells it to stand by, once per asking. A wait that never ends by itself is found on every
    /// tick it lasts, whether or not the crew has had its standby.
    /// </summary>
    private static TaxiReply StandBy(TaxiRequest request, PilotAsk ask, TaxiChoice.Standby standby)
    {
        string asker = request.Question.Asker.Id;
        request.Question.Waits.Set(request.Hold.Rule, asker, standby.Blockers.ToHashSet(StringComparer.Ordinal));
        Finding.EndlessTaxiWait? finding = null;
        if (standby.NeverEnds is { } detail)
        {
            request.Memory.EndlessWaitAskedAtSeconds = ask.FirstAskedAtSeconds;
            finding = new Finding.EndlessTaxiWait(request.Desk.PositionId, asker, ask.FirstAskedAtSeconds, detail);
        }

        var instruction = new Instruction.Standby(standby.Cause, standby.Blockers);
        return new TaxiReply
        {
            Outcome = TaxiAnswerOutcome.Held,
            Issued = ask.Answered ? null : Give(request, ask, instruction, $"taxi requested; standby: {standby.Logged}"),
            Finding = finding,
        };
    }

    private static TaxiReply HoldForPush(TaxiRequest request, PilotAsk ask)
    {
        Reservation reservation =
            request.ReservationFound()
            ?? throw new InvalidOperationException($"{request.Question.Asker.Id} is held for a reservation no route entered");
        StandbyAnswer? standby = ReservedHold.StandBy(request.Hold, reservation);
        return new TaxiReply
        {
            Outcome = TaxiAnswerOutcome.Held,
            Issued = (standby is null) ? null : Give(request, ask, standby.Instruction, standby.Why.Detail),
            HeldBy = reservation,
        };
    }

    private static TaxiReply Issue(TaxiRequest request, PilotAsk ask, TaxiChoice.Issue issue)
    {
        var taxi = new Instruction.Taxi(issue.Route.Taxiways, request.Question.Goal, issue.Route.Ticket, issue.Route.HoldShortOf, issue.Condition);
        string detail = (issue.Why.Length == 0) ? request.Why : $"{request.Why}; {issue.Why}";
        if (Give(request, ask, taxi, detail) is not { } issued)
        {
            return new TaxiReply { Outcome = TaxiAnswerOutcome.NotSaid };
        }

        request.Question.Waits.Clear(request.Hold.Rule, request.Question.Asker.Id);
        request.Memory.EndlessWaitAskedAtSeconds = null;
        return new TaxiReply
        {
            Outcome = TaxiAnswerOutcome.Issued,
            Issued = issued,
            Route = issue.Route,
        };
    }

    private static IssuedInstruction? Give(TaxiRequest request, PilotAsk ask, Instruction instruction, string detail) =>
        request.Desk.TryAnswer(request.Question.Asker.Id, instruction, new Reason(request.Hold.Rule, detail), ask.HeardAtSeconds);

    private static PilotAsk AskOf(TaxiRequest request) =>
        request.Question.Asker.Ask ?? throw new ArgumentException($"{request.Question.Asker.Id} has no open taxi request to answer", nameof(request));
}

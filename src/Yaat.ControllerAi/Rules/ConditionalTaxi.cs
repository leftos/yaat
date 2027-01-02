using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// A taxi that waits for the one aircraft in its way. 7110.65 3-7-1.a asks that this aircraft is seen to taxi on the movement area under
/// its clearance and cannot be mistaken, and bars conditions on a runway's arrivals and departures. That nothing holds the aircraft, that it
/// has no other order to come and that the host can tell when it has passed are this program's own tests.
/// </summary>
internal static class ConditionalTaxi
{
    /// <summary>The condition the first choice is issued with. The caller makes sure the aircraft does not wait on the asker.</summary>
    /// <param name="question">What the answer is chosen from.</param>
    /// <param name="first">The first choice, which the blocker keeps from being issued plain.</param>
    /// <param name="blockers">What is in its way.</param>
    /// <returns>The condition; null when the asker has to stand by.</returns>
    public static TrafficCondition? Of(TaxiQuestion question, WordedRoute first, IReadOnlyList<RouteConflict> blockers) =>
        (blockers is [{ Kind: RouteConflictKind.HeadOn or RouteConflictKind.Junction } only])
        && CanBeWaitedFor(question.Traffic.AircraftOf(only.AircraftId))
        && (question.IssuedTo(only.AircraftId) is not { InFlight: true })
        && (question.ConditionFor(first, only) is { } form)
            ? new TrafficCondition(form, only.AircraftId)
            : null;

    /// <summary>The condition in words, for the developer.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>The words.</returns>
    public static string WordsOf(TrafficCondition condition) =>
        condition.Form switch
        {
            TrafficConditionForm.GiveWay => $"gives way to {condition.AircraftId}",
            TrafficConditionForm.Behind => $"behind {condition.AircraftId}",
            _ => throw new ArgumentOutOfRangeException(nameof(condition), condition.Form, "Not a defined TrafficConditionForm value"),
        };

    private static bool CanBeWaitedFor(AircraftPicture traffic) => IsTaxiing(traffic) && HasNothingToWaitFor(traffic) && !IsByARunway(traffic);

    /// <summary>One told to follow another is left out: the picture does not say whom it follows, so whom it may wait for.</summary>
    private static bool IsTaxiing(AircraftPicture traffic) =>
        traffic.Rolling
        && (traffic.Place.Kind == PlaceKind.Taxiing)
        && (traffic.Route is { StartsInSeconds: not null } route)
        && (route.LegsDriven < route.Legs.Count)
        && (traffic.OnMovementArea == true);

    /// <summary>One that rolls on in line behind another waits for nobody.</summary>
    private static bool HasNothingToWaitFor(AircraftPicture traffic) =>
        traffic.HeldUpBy.All(held => held.Cause == HoldCause.InTrail) && (traffic.Told.Count == 0);

    internal static bool IsByARunway(AircraftPicture traffic) => traffic.UsingRunway || traffic.TailInsideRunway || traffic.StoppedOnRunwayExit;
}

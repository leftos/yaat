using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Services;

/// <summary>The runway a departure is to taxi to.</summary>
/// <param name="RunwayEnd">The runway end, as normalised by the host.</param>
/// <param name="Why">Why that one, for the developer.</param>
public sealed record DepartureRunway(string RunwayEnd, string Why);

/// <summary>The stand an arrival is to taxi to, or why there is none.</summary>
/// <param name="Stand">The stand's name; null when the one asked for is taken and no other fits.</param>
/// <param name="Why">Why that one, or why none, for the developer.</param>
public sealed record ArrivalStand(string? Stand, string Why);

/// <summary>A taxi about to be issued that meets one other aircraft, for the host to say how the asker could wait for it.</summary>
/// <param name="AircraftId">The id of the aircraft that asks to taxi.</param>
/// <param name="Ticket">The host's number for the route in words.</param>
/// <param name="TrafficId">The id of the aircraft it meets.</param>
/// <param name="Leg">
/// The index of the leg the conflict is about: the one that enters the place both pass, or the first one driven the other way.
/// </param>
/// <param name="LastLeg">
/// The index of the last leg driven the other way in that one stretch; <paramref name="Leg"/> where they are not head-on.
/// </param>
/// <param name="IsHeadOn">They meet head-on; false where their routes cross or merge.</param>
public sealed record ConditionQuery(string AircraftId, int Ticket, string TrafficId, int Leg, int LastLeg, bool IsHeadOn);

/// <summary>
/// What the host answers while a taxi request is served. Each is asked only when the answer needs it, and an aircraft's goal before
/// any route to it: the host may keep its first answer of a tick, so the order of the questions is part of the contract.
/// </summary>
public interface ITaxiAnswerHost
{
    /// <summary>The search for taxi routes and their words, one for as long as this host answers.</summary>
    IRouteSearch Routes { get; }

    /// <summary>The runway in use that a departure is to taxi to.</summary>
    /// <param name="aircraftId">The id of the aircraft that asks to taxi out.</param>
    /// <returns>The runway; null when its field has none in use.</returns>
    DepartureRunway? DepartureRunwayOf(string aircraftId);

    /// <summary>The stand an arrival is to taxi to: the one it asked for, or another when that one is taken.</summary>
    /// <param name="aircraftId">The id of the aircraft that asks to taxi in.</param>
    /// <returns>The stand, or why there is none.</returns>
    ArrivalStand ArrivalStandOf(string aircraftId);

    /// <summary>The first route the host would choose, not yet put into words: enough to tell which alleys it enters.</summary>
    /// <param name="aircraftId">The id of the aircraft that asks to taxi.</param>
    /// <param name="goal">Where it is to taxi.</param>
    /// <returns>The route, none of it driven; null when there is none.</returns>
    FieldRoute? RoughRoute(string aircraftId, TaxiGoal goal);

    /// <summary>
    /// How the asker can be told to wait for the traffic, so that the host lets it go on once the traffic has passed that very place and
    /// the asker waits clear of the traffic's path.
    /// </summary>
    /// <param name="query">The taxi and the traffic.</param>
    /// <returns>The form; null when no condition would do that.</returns>
    TrafficConditionForm? ConditionFor(ConditionQuery query);
}

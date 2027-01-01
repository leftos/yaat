using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Rules;

/// <summary>What the answer to a taxi request is chosen from.</summary>
internal sealed record TaxiQuestion
{
    /// <summary>The aircraft asking to taxi.</summary>
    public required AircraftPicture Asker { get; init; }

    /// <summary>Where it is to taxi.</summary>
    public required TaxiGoal Goal { get; init; }

    /// <summary>The traffic its route is compared with.</summary>
    public required TrafficPicture Traffic { get; init; }

    /// <summary>The host's search for routes and their words.</summary>
    public required IRouteSearch Routes { get; init; }

    /// <summary>The taxi last issued to another aircraft; null when it has none.</summary>
    public required Func<string, IssuedRoute?> IssuedTo { get; init; }

    /// <summary>Who waits on whom, by the requests held so far.</summary>
    public required WaitGraph Waits { get; init; }

    /// <summary>Whether a route enters an alley reserved for a held push that can hold the asker.</summary>
    public required Func<WordedRoute, bool> EntersReservedAlley { get; init; }

    /// <summary>How the asker can be told to wait for the aircraft its route meets (<see cref="ITaxiAnswerHost.ConditionFor"/>).</summary>
    public required Func<WordedRoute, RouteConflict, TrafficConditionForm?> ConditionFor { get; init; }
}

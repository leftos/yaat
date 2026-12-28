namespace Yaat.ControllerAi.Picture;

/// <summary>What an aircraft is doing where it is.</summary>
public enum PlaceKind
{
    /// <summary>Parked.</summary>
    Stand,

    /// <summary>Being pushed or towed, the tug still attached at the end of it included.</summary>
    Pushing,

    /// <summary>Stopped where its push ended.</summary>
    HoldingAfterPush,

    /// <summary>Taxiing along its route, or stopped on it for traffic.</summary>
    Taxiing,

    /// <summary>Taxiing behind another aircraft it was told to follow.</summary>
    Following,

    /// <summary>Stopped where it was told to hold position.</summary>
    HoldingInPosition,

    /// <summary>Stopped at a bar of its route (<see cref="Place.Bar"/>).</summary>
    HoldingShort,

    /// <summary>Crossing a runway.</summary>
    CrossingRunway,

    /// <summary>Leaving the runway it landed on, or stopped once clear of it.</summary>
    OnRunwayExit,

    /// <summary>On a runway to use it.</summary>
    OnRunway,

    /// <summary>In the air.</summary>
    Airborne,

    /// <summary>On the ground, doing none of these.</summary>
    Other,
}

/// <summary>What a bar on a route protects.</summary>
public enum BarKind
{
    /// <summary>A runway the route crosses.</summary>
    RunwayCrossing,

    /// <summary>The runway the aircraft departs from.</summary>
    DepartureRunway,

    /// <summary>Anything else the aircraft was told to hold short of.</summary>
    Taxiway,
}

/// <summary>A place on a route where the aircraft stops until it is cleared on.</summary>
/// <param name="Node">The number of the place; a name, not an order.</param>
/// <param name="Kind">What the bar protects.</param>
/// <param name="IsCleared">The aircraft may pass it.</param>
public sealed record HoldBar(int Node, BarKind Kind, bool IsCleared);

/// <summary>Where an aircraft is.</summary>
/// <param name="Kind">What it is doing there.</param>
/// <param name="Bar">The bar it holds short at; null unless it is <see cref="PlaceKind.HoldingShort"/>.</param>
public sealed record Place(PlaceKind Kind, HoldBar? Bar);

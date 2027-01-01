namespace Yaat.ControllerAi.Picture;

/// <summary>One leg of a taxi route.</summary>
/// <param name="To">The number of the place it ends at.</param>
/// <param name="EndFt">How far its end is from the start of the route.</param>
public sealed record RouteLeg(int To, double EndFt)
{
    /// <summary>The number of the place it starts at.</summary>
    public int From { get; init; }

    /// <summary>Its own length, in feet: sums of these, leg by leg, not differences of <see cref="EndFt"/>.</summary>
    public double LengthFt { get; init; }

    /// <summary>The line it is driven along, in travel order: a curve as its chords, a bent straight through each bend.</summary>
    public IReadOnlyList<FieldPoint> Shape { get; init; } = [];

    /// <summary>The number of the place at the corner a curved leg cuts; null on a leg that cuts none.</summary>
    public int? CornerNode { get; init; }

    /// <summary>The straight distance from the leg's start to that corner, in feet; null on a leg that cuts none.</summary>
    public double? CornerFt { get; init; }

    /// <summary>The place it ends at is off the movement area: no movement-area taxiway or runway passes it.</summary>
    public bool EndsOffMovementArea { get; init; }

    /// <summary>The corner it cuts is off the movement area, as <see cref="EndsOffMovementArea"/>; false on a leg that cuts none.</summary>
    public bool CornerOffMovementArea { get; init; }
}

/// <summary>A bar at the end of a leg.</summary>
/// <param name="Leg">The leg's index in <see cref="FieldRoute.Legs"/>.</param>
/// <param name="Bar">The bar; its <see cref="HoldBar.Node"/> is its leg's <see cref="RouteLeg.To"/>.</param>
public sealed record RouteBar(int Leg, HoldBar Bar);

/// <summary>
/// A whole taxi route of an aircraft, with how much of it is driven. Driving does not change the legs: a host builds them
/// once, and again when the route is extended or changed.
/// </summary>
/// <param name="Legs">The legs, in the order they are driven.</param>
/// <param name="Bars">The bars, sorted by leg, at most one to a leg.</param>
/// <param name="LegsDriven">
/// How many legs are behind the aircraft, and so the index of the leg it is on. It equals the number of legs on a finished route.
/// </param>
/// <param name="DrivenFt">
/// How far along the route the aircraft is: the end of the leg it is on, less the straight distance to there. Before the leg's
/// start for an aircraft that far from it. On a finished route it is the last leg's end.
/// </param>
public sealed record FieldRoute(IReadOnlyList<RouteLeg> Legs, IReadOnlyList<RouteBar> Bars, int LegsDriven, double DrivenFt)
{
    /// <summary>When the aircraft moves along it, seconds from now; 0 when it does already. Null when nothing says: it is stopped or held.</summary>
    public double? StartsInSeconds { get; init; }

    /// <summary>
    /// The straight distance from the aircraft to the end of the leg it is on, in feet. Null on a finished route, and when the host does
    /// not work it out: the core then measures it in the field's frame.
    /// </summary>
    public double? LegLeftFt { get; init; }

    /// <summary>
    /// Whether the bar the route starts at is still to be put behind the aircraft: it is not cleared, or the runway crossing it leads
    /// into is not over. That bar ends no leg, so <see cref="Bars"/> does not list it.
    /// </summary>
    public bool StartBarAhead { get; init; }

    /// <summary>The straight distance from the aircraft to the corner the leg it is on cuts, in feet; null when that leg cuts none.</summary>
    public double? CornerLeftFt { get; init; }
}

using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Routes;

/// <summary>One place a route passes.</summary>
/// <param name="Node">The number of the place.</param>
/// <param name="EnteredFrom">The number of the place it is entered from.</param>
/// <param name="AlongFt">How far along the route it lies, from where the aircraft is.</param>
/// <param name="Leg">The index of the leg that enters it, or cuts its corner.</param>
/// <param name="OffMovementArea">Whether it lies off the movement area.</param>
internal readonly record struct NodePass(int Node, int EnteredFrom, double AlongFt, int Leg, bool OffMovementArea);

/// <summary>A route from where its aircraft is now, with the distance and the time at each of its places.</summary>
internal sealed class TimedRoute
{
    private const double FeetPerSecondPerKnot = 1.68781;

    private readonly FieldRoute _route;

    /// <summary>The distance to the end of each leg from <see cref="First"/> on; zero for a driven one.</summary>
    private readonly double[] _endFt;

    /// <summary>When the aircraft starts, seconds from now; null when nothing says.</summary>
    private readonly double? _startsInSeconds;

    /// <summary>The leg ending at the first bar not cleared, or past the end when there is none.</summary>
    private readonly int _barLeg;

    private TimedRoute(AircraftPicture aircraft, FieldRoute route, double? startsInSeconds, bool stopsAtBars)
    {
        Aircraft = aircraft;
        _route = route;
        _startsInSeconds = startsInSeconds;
        FeetPerSecond = aircraft.Kind.TaxiSpeedKts * FeetPerSecondPerKnot;
        _endFt = new double[Legs.Count];
        double alongFt = 0;
        for (int i = First; i < Legs.Count; i++)
        {
            alongFt += (i == First) ? LeftOfFirstLegFt() : Legs[i].LengthFt;
            _endFt[i] = alongFt;
        }

        RouteBar? bar = stopsAtBars ? route.Bars.FirstOrDefault(bar => (bar.Leg >= First) && !bar.Bar.IsCleared) : null;
        _barLeg = bar?.Leg ?? Legs.Count;
    }

    public AircraftPicture Aircraft { get; }

    public IReadOnlyList<RouteLeg> Legs => _route.Legs;

    /// <summary>The first leg still ahead of the aircraft.</summary>
    public int First => _route.LegsDriven;

    public double FeetPerSecond { get; }

    /// <summary>The route the asker would drive, past every bar as if cleared across it.</summary>
    /// <param name="asker">The asker.</param>
    /// <param name="route">The route.</param>
    /// <param name="startsInSeconds">When it starts, seconds from now.</param>
    /// <returns>The timed route.</returns>
    public static TimedRoute OfCandidate(AircraftPicture asker, FieldRoute route, double startsInSeconds) =>
        new(asker, route, startsInSeconds, stopsAtBars: false);

    /// <summary>What is left of the traffic's route.</summary>
    /// <param name="entry">The traffic.</param>
    /// <returns>Null when it stands with none.</returns>
    public static TimedRoute? OfTraffic(RouteTraffic entry) =>
        (entry.Route is { } route) ? new(entry.Aircraft, route, route.StartsInSeconds, stopsAtBars: true) : null;

    /// <summary>The distance to where a leg starts.</summary>
    /// <param name="leg">The leg's index; the leg count for the route's end.</param>
    /// <returns>Feet; zero for the leg in progress.</returns>
    public double StartFt(int leg) => (leg <= First) ? 0 : _endFt[leg - 1];

    /// <summary>The time at a distance along the route, for a route whose start is known.</summary>
    /// <param name="alongFt">The distance.</param>
    /// <returns>Seconds from now.</returns>
    public double SecondsAtFt(double alongFt) => (_startsInSeconds ?? 0) + (alongFt / FeetPerSecond);

    /// <summary>The time where a leg starts.</summary>
    /// <param name="leg">The leg's index; the leg count for the route's end.</param>
    /// <returns>Seconds from now; null when the start is unknown or a bar not cleared comes before it.</returns>
    public double? SecondsAtStart(int leg) => ((_startsInSeconds is null) || (leg - 1 > _barLeg)) ? null : SecondsAtFt(StartFt(leg));

    /// <summary>
    /// Every place the route enters, in order, each curved leg's end preceded by the corner it cuts: traffic straight through that
    /// intersection passes in front of the aircraft on the curve.
    /// </summary>
    /// <returns>The places.</returns>
    public IEnumerable<NodePass> NodePasses()
    {
        for (int i = First; i < Legs.Count; i++)
        {
            RouteLeg leg = Legs[i];
            if (leg.CornerNode is { } corner)
            {
                yield return new NodePass(corner, leg.From, StartFt(i) + ToCornerFt(i), i, leg.CornerOffMovementArea);
            }

            yield return new NodePass(leg.To, leg.From, _endFt[i], i, leg.EndsOffMovementArea);
        }
    }

    private double ToCornerFt(int leg) =>
        ((leg == First) ? _route.CornerLeftFt : Legs[leg].CornerFt)
        ?? throw new ArgumentException($"Leg {leg} of a route for {Aircraft.Id} cuts a corner; say how far away that is");

    private double LeftOfFirstLegFt()
    {
        if (_route.LegLeftFt is { } leftFt)
        {
            return leftFt;
        }

        FieldPoint position = Aircraft.Position ?? throw new ArgumentException($"{Aircraft.Id} has a route to measure and no position");
        return FieldMath.DistanceFt(position, Legs[First].Shape[^1]);
    }
}

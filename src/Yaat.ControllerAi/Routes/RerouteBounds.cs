using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Routes;

/// <summary>How much worse than the shortest route another one may be and still be taken.</summary>
public static class RerouteBounds
{
    /// <summary>A route costing at most this much more than the shortest is not too long, seconds.</summary>
    public const double MaxExtraSeconds = 60.0;

    /// <summary>A route costing at most this many times the shortest is not too long.</summary>
    public const double MaxFactor = 1.5;

    /// <summary>The cosine of 100 degrees, written out because the core works out no cosine.</summary>
    private const double AboutTurnCosine = -0.17364817766693035;

    /// <summary>Whether a route takes too much longer than the shortest: longer than both bounds allow.</summary>
    /// <param name="shortestSeconds">How long the shortest route takes.</param>
    /// <param name="seconds">How long the route takes.</param>
    /// <returns>False on the wider bound itself.</returns>
    public static bool CostsTooMuchLonger(double shortestSeconds, double seconds) =>
        seconds > Math.Max(shortestSeconds + MaxExtraSeconds, shortestSeconds * MaxFactor);

    /// <summary>Whether a route turns the aircraft about as it sets out: more than 100 degrees off its nose.</summary>
    /// <param name="facing">Which way the nose points.</param>
    /// <param name="leavesToward">The direction the route sets out in.</param>
    /// <returns>False at 100 degrees.</returns>
    public static bool TurnsAbout(FieldDirection facing, FieldDirection leavesToward) => FieldMath.Dot(facing, leavesToward) < AboutTurnCosine;
}

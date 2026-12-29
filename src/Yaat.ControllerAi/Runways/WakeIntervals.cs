using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>A wake turbulence interval and the paragraph that sets it.</summary>
/// <param name="Seconds">The interval.</param>
/// <param name="Rule">The paragraph, as <c>7110.65 §3-9-6(f)</c>.</param>
public sealed record WakeInterval(double Seconds, string Rule);

/// <summary>The wake turbulence intervals between two departures, by their categories (7110.65 3-9-6.f and .g).</summary>
public static class WakeIntervals
{
    /// <summary>
    /// The interval a departure from the full length of the same runway, or of a parallel less than 2,500 ft away, waits behind another
    /// departure, from that one's start of takeoff roll (3-9-6 NOTE 2). Two departures whose flight paths cross on intersecting or
    /// converging runways wait as long (3-9-8.b.4, 3-9-9.c), as on one runway. Intersection departures (3-9-7) are not covered.
    /// </summary>
    /// <param name="lead">The category of the departure ahead.</param>
    /// <param name="follower">The category of the departure behind it.</param>
    /// <param name="asOneRunway">
    /// The same runway, or a parallel less than 700 ft away, where 3-9-6.g's two minutes behind a category E apply to a category I; false for
    /// a parallel 700 to 2,500 ft away.
    /// </param>
    /// <returns>The interval, or null when the categories need none.</returns>
    public static WakeInterval? BehindDeparture(WakeCategory lead, WakeCategory follower, bool asOneRunway)
    {
        if (asOneRunway && (lead == WakeCategory.E) && (follower == WakeCategory.I))
        {
            return new WakeInterval(120, "7110.65 §3-9-6(g)");
        }

        if ((lead == WakeCategory.A) && (follower >= WakeCategory.B))
        {
            return new WakeInterval(180, "7110.65 §3-9-6(f)");
        }

        bool behindBOrD = (lead is WakeCategory.B or WakeCategory.D) && (follower >= WakeCategory.B);
        bool behindC = (lead == WakeCategory.C) && (follower >= WakeCategory.E);
        return (behindBOrD || behindC) ? new WakeInterval(120, "7110.65 §3-9-6(f)") : null;
    }
}

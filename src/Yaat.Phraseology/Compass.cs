namespace Yaat.Phraseology;

/// <summary>The eight compass points a direction is said by, clockwise from north.</summary>
public enum CompassPoint
{
    North,
    Northeast,
    East,
    Southeast,
    South,
    Southwest,
    West,
    Northwest,
}

/// <summary>Directions in words.</summary>
public static class Compass
{
    private static readonly string[] Words = ["north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest"];

    /// <summary>The compass point nearest to a direction.</summary>
    /// <param name="degrees">The direction in degrees clockwise from north, of any size and sign.</param>
    public static CompassPoint Nearest(double degrees) =>
        (CompassPoint)((int)Math.Round((((degrees % 360.0) + 360.0) % 360.0) / 45.0) % Words.Length);

    /// <summary>The point's word ("southeast"), the same written and spoken.</summary>
    public static string Word(CompassPoint point) => Words[(int)point];
}

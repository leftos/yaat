using System.Globalization;
using Yaat.Sim.Commands;

namespace Yaat.Sim.Data;

public static class FrdResolver
{
    private const double NmToRadians = Math.PI / (180.0 * 60.0);

    public static LatLon? Resolve(string frdString, NavigationDatabase navDb) => Resolve(frdString, navDb, FixResolutionContext.None);

    /// <summary>
    /// Resolves a fix or FRD string whose anchor fix may be a CIFP terminal waypoint of the aircraft's airports
    /// (<see cref="NavigationDatabase.GetFixPosition(string, FixResolutionContext)"/>).
    /// </summary>
    public static LatLon? Resolve(string frdString, NavigationDatabase navDb, FixResolutionContext ctx)
    {
        (string Fix, int? Radial, int? Distance)? parsed = ParseFrd(frdString);
        return (parsed is { } frd) ? PositionFrom(frd, navDb.GetFixPosition(frd.Fix, ctx), navDb) : null;
    }

    /// <summary>
    /// Resolves a place a scope entry, an ERAM location or a spawn names: a fix or FRD as <see cref="Resolve(string, NavigationDatabase)"/>
    /// does, whose fix may also be an airport by any of its ids (<see cref="NavigationDatabase.GetFixOrAirportPosition"/>), so
    /// "PAO" and "PAO090005" are placed from Palo Alto airport. Never for a token a pilot flies.
    /// </summary>
    public static LatLon? ResolveLocation(string frdString, NavigationDatabase navDb)
    {
        (string Fix, int? Radial, int? Distance)? parsed = ParseFrd(frdString);
        return (parsed is { } frd) ? PositionFrom(frd, navDb.GetFixOrAirportPosition(frd.Fix), navDb) : null;
    }

    private static LatLon? PositionFrom((string Fix, int? Radial, int? Distance) frd, (double Lat, double Lon)? fixPos, NavigationDatabase navDb)
    {
        if (fixPos is not { } anchor)
        {
            return null;
        }

        if ((frd.Radial is not { } radial) || (frd.Distance is not { } distance))
        {
            return new LatLon(anchor.Lat, anchor.Lon);
        }

        // FRD radials are magnetic (AIM 4-2-10; 7110.65 4-4-3.a.1.2), referenced to the anchor's variation of record.
        TrueHeading trueRadial = RadialConversion.ToTrue(navDb, frd.Fix, new LatLon(anchor.Lat, anchor.Lon), radial);
        return ProjectPosition(anchor.Lat, anchor.Lon, trueRadial.Degrees, distance);
    }

    public static (string Fix, int? Radial, int? Distance)? ParseFrd(string frdString)
    {
        if (string.IsNullOrWhiteSpace(frdString))
        {
            return null;
        }

        string s = frdString.Trim();

        // Format: {FIX}{radial:3}{distance:3} — fix names are 2-5 chars
        if (s.Length >= 8)
        {
            string suffix = s[^6..];
            if (suffix.All(char.IsDigit))
            {
                string fixName = s[..^6];
                if (fixName.Length >= 2)
                {
                    int radial = int.Parse(suffix[..3], CultureInfo.InvariantCulture);
                    int distance = int.Parse(suffix[3..], CultureInfo.InvariantCulture);
                    return (fixName, radial, distance);
                }
            }
        }

        // Format: {FIX}{radial:3} — fix names are 2+ chars, radial is 3 digits
        if (s.Length >= 5)
        {
            string suffix = s[^3..];
            if (suffix.All(char.IsDigit))
            {
                string fixName = s[..^3];
                if (fixName.Length >= 2)
                {
                    int radial = int.Parse(suffix, CultureInfo.InvariantCulture);
                    return (fixName, radial, null);
                }
            }
        }

        // Bare fix name (no radial/distance)
        return (s, null, null);
    }

    /// <summary>
    /// True when the identifier is itself an FRD string (e.g. <c>OAK169001</c>) rather than a plain fix
    /// name. vNAS NavData publishes thousands of these adapted fixes, so they land in the nav database
    /// alongside real waypoints; anchoring a deduced FRD on one produces an unreadable FRD-of-an-FRD such
    /// as <c>OAK169001231001</c>. Typed identifiers stay valid — this only gates FRD deduction and the
    /// scope's fix overlay.
    /// </summary>
    /// <remarks>
    /// Matches the <c>{FIX}{radial:3}{distance:3}</c> shape only: a 2-5 letter anchor plus six digits whose
    /// leading three form a valid azimuth (001-360). The radial-only <c>{FIX}{radial:3}</c> shape is
    /// deliberately not matched — real 5-character letter+digit identifiers exist in NavData.
    /// </remarks>
    public static bool IsFrdIdentifier(string name)
    {
        // 2-5 character anchor + 6 digits.
        if (name.Length is < 8 or > 11)
        {
            return false;
        }

        for (int i = name.Length - 6; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i]))
            {
                return false;
            }
        }

        for (int i = 0; i < name.Length - 6; i++)
        {
            if (!char.IsAsciiLetter(name[i]))
            {
                return false;
            }
        }

        int radial = int.Parse(name.AsSpan(name.Length - 6, 3), System.Globalization.CultureInfo.InvariantCulture);
        return radial is >= 1 and <= 360;
    }

    /// <summary>
    /// Whether an FRD may be measured from <paramref name="name"/>: not an FRD itself, and, when it is a navaid, one that gives
    /// both a radial and a distance (<see cref="NavaidCapabilities.Refusal"/>): a plain VOR, a standalone DME (AIM 1-1-7b) and
    /// an NDB cannot, so a string built here can always be typed back.
    /// </summary>
    private static bool IsFrdAnchor(string name, NavigationDatabase navDb) =>
        !IsFrdIdentifier(name) && (NavaidCapabilities.Refusal(navDb, name, needsRadial: true, needsDistance: true) is null);

    /// <summary>
    /// Whether a spoken position report may be measured from <paramref name="name"/>: not an FRD itself and not a standalone
    /// DME. A plain VOR or an NDB is a reporting point a pilot names, though its FRD could not be typed back.
    /// </summary>
    private static bool IsSpokenAnchor(string name, NavigationDatabase navDb) => !IsFrdIdentifier(name) && (navDb.GetNavaidType(name) != "DME");

    /// <summary>
    /// <see cref="ToFrd"/> for a pilot's spoken position report: the anchor is the nearest reporting point of any kind but a
    /// standalone DME (<see cref="IsSpokenAnchor"/>), a plain VOR or an NDB included, since the string is said, not typed back.
    /// </summary>
    public static string? ToSpokenFrd(
        double lat,
        double lon,
        IReadOnlyList<(string Name, double Lat, double Lon)> fixes,
        NavigationDatabase navDb,
        double maxNm
    ) => NameNearest(new LatLon(lat, lon), fixes, navDb, maxNm, IsSpokenAnchor);

    /// <summary>
    /// Names a point as the nearest non-FRD fix within <paramref name="maxNm"/>: the fix itself within 0.1 nm, else
    /// <c>{FIX}{radial:D3}{distance:D3}</c> with the radial read against the anchor's variation of record, so
    /// <see cref="Resolve"/> over the same <paramref name="navDb"/> maps the string back to the point.
    /// </summary>
    /// <param name="lat">The point's latitude.</param>
    /// <param name="lon">The point's longitude.</param>
    /// <param name="fixes">The candidate anchors.</param>
    /// <param name="navDb">The navigation database the anchor's declination of record comes from.</param>
    /// <param name="maxNm">The farthest an anchor may be.</param>
    public static string? ToFrd(
        double lat,
        double lon,
        IReadOnlyList<(string Name, double Lat, double Lon)> fixes,
        NavigationDatabase navDb,
        double maxNm = 50.0
    ) => NameNearest(new LatLon(lat, lon), fixes, navDb, maxNm, IsFrdAnchor);

    private static string? NameNearest(
        LatLon point,
        IReadOnlyList<(string Name, double Lat, double Lon)> fixes,
        NavigationDatabase navDb,
        double maxNm,
        Func<string, NavigationDatabase, bool> isAnchor
    )
    {
        (double lat, double lon) = (point.Lat, point.Lon);

        // Sitting on a fix, name it directly — including an FRD-shaped identifier, which is a real,
        // resolvable fix. Building a *new* FRD on one is what must never happen.
        string? exactName = null;
        double exactDist = Math.Min(0.1, maxNm);

        string? anchorName = null;
        double anchorLat = 0,
            anchorLon = 0;
        double anchorDist = maxNm;

        foreach ((string Name, double Lat, double Lon) fix in fixes)
        {
            double dist = GeoMath.DistanceNm(lat, lon, fix.Lat, fix.Lon);
            if (dist < exactDist)
            {
                exactDist = dist;
                exactName = fix.Name;
            }

            if ((dist < anchorDist) && isAnchor(fix.Name, navDb))
            {
                anchorDist = dist;
                anchorName = fix.Name;
                anchorLat = fix.Lat;
                anchorLon = fix.Lon;
            }
        }

        if (exactName is not null)
        {
            return exactName;
        }

        if (anchorName is null)
        {
            return null;
        }

        // FRD radials are magnetic (AIM 4-2-10; 7110.65 4-4-3.a.1.2), referenced to the anchor's variation of record.
        var trueBearing = new TrueHeading(GeoMath.BearingTo(anchorLat, anchorLon, lat, lon));
        MagneticHeading magneticRadial = RadialConversion.ToMagnetic(navDb, anchorName, new LatLon(anchorLat, anchorLon), trueBearing);
        int radial = (int)Math.Round(magneticRadial.Degrees);
        if (radial <= 0)
        {
            radial = 360;
        }

        int distance = (int)Math.Round(anchorDist);
        if (distance > 999)
        {
            return null;
        }

        if (distance == 0)
        {
            return anchorName;
        }

        return $"{anchorName}{radial:D3}{distance:D3}";
    }

    private static LatLon ProjectPosition(double latDeg, double lonDeg, double radialDeg, int distanceNm)
    {
        double lat1 = latDeg * Math.PI / 180.0;
        double lon1 = lonDeg * Math.PI / 180.0;
        double bearing = radialDeg * Math.PI / 180.0;
        double angularDist = distanceNm * NmToRadians;

        double lat2 = Math.Asin(Math.Sin(lat1) * Math.Cos(angularDist) + Math.Cos(lat1) * Math.Sin(angularDist) * Math.Cos(bearing));

        double lon2 =
            lon1 + Math.Atan2(Math.Sin(bearing) * Math.Sin(angularDist) * Math.Cos(lat1), Math.Cos(angularDist) - Math.Sin(lat1) * Math.Sin(lat2));

        return new LatLon(lat2 * 180.0 / Math.PI, lon2 * 180.0 / Math.PI);
    }
}

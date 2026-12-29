using System.Globalization;

namespace Yaat.Phraseology;

/// <summary>The written forms of runways, headings and altitudes, as a controller writes them.</summary>
public static class Compact
{
    /// <summary>"08R" → "8R", "28L" → "28L". Drops the padding leading zero, uppercases.</summary>
    public static string Runway(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return "";
        }

        string s = id.Trim().ToUpperInvariant();
        if ((s.Length > 1) && (s[0] == '0'))
        {
            s = s[1..];
        }
        return s;
    }

    /// <summary>A heading in whole degrees → "270" (3-digit, leading zeros kept — controllers write "090").</summary>
    public static string Heading(int degrees)
    {
        int deg = ((degrees % 360) + 360) % 360;
        return deg.ToString("D3", CultureInfo.InvariantCulture);
    }

    /// <summary>Altitude → "5000" / "FL350" (mirrors the FL180+ threshold of the spoken form).</summary>
    public static string Altitude(int feet)
    {
        if (feet <= 0)
        {
            return "";
        }

        if (NumberWords.IsFlightLevel(feet))
        {
            return "FL" + (feet / 100).ToString("D3", CultureInfo.InvariantCulture);
        }
        return feet.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Altitude as a pilot's report writes it: "5,000" below 18000, "FL180" from there up, on any value.</summary>
    public static string GroupedAltitude(int feet) =>
        (feet >= 18000) ? "FL" + (feet / 100).ToString(CultureInfo.InvariantCulture) : feet.ToString("N0", CultureInfo.InvariantCulture);
}

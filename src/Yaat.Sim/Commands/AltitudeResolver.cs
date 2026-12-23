using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Commands;

public static class AltitudeResolver
{
    private static readonly ILogger Log = SimLog.CreateLogger("AltitudeResolver");

    /// <summary>
    /// Resolves an altitude argument that may be numeric (e.g., "050", "5000")
    /// or AGL with an airport prefix (e.g., "KOAK+010").
    /// Returns the final MSL altitude in feet, or null if the argument is invalid.
    /// The number is ASCII digits only (no sign, no spaces): a value under 1000 is hundreds of feet
    /// (so 999 = 99,900 ft is the most the hundreds form reads), 1000 and above is feet.
    /// </summary>
    public static int? Resolve(string? arg)
    {
        if (arg is null)
        {
            return null;
        }

        if (ParseNumber(arg) is { } feet)
        {
            return feet;
        }

        return ResolveAgl(arg);
    }

    /// <summary>
    /// True when <paramref name="arg"/> has the shape <see cref="Resolve"/> reads — a number, or an
    /// "AIRPORT+number" AGL form — without looking the airport up.
    /// </summary>
    public static bool IsAltitudeShape(string arg)
    {
        if (ParseNumber(arg) is not null)
        {
            return true;
        }

        int plusIndex = arg.IndexOf('+');
        return (plusIndex > 0) && (ParseNumber(arg[(plusIndex + 1)..]) is not null);
    }

    /// <summary>
    /// The shared number rule: ASCII digits only and positive; one to three digits are hundreds of feet (050 = 5,000 ft,
    /// 999 = 99,900 ft), four or more are feet (0500 = 500 ft, 5000 = 5,000 ft). Returns feet, or null when
    /// <paramref name="digits"/> is not such a number.
    /// </summary>
    public static int? ParseNumber(string digits)
    {
        if ((digits.Length == 0) || !digits.All(char.IsAsciiDigit))
        {
            return null;
        }

        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || (value <= 0))
        {
            return null;
        }

        return (digits.Length <= 3) ? value * 100 : value;
    }

    /// <summary>
    /// The token <see cref="Resolve"/> reads back as exactly <paramref name="feet"/>, in feet where it can be: feet from 1,000 ft
    /// up; below that a whole hundred as three-digit hundreds (500 = 005) and anything else as four-digit feet (550 = 0550,
    /// 40 = 0040), since four or more digits are feet.
    /// </summary>
    public static string FormatFeetToken(int feet)
    {
        if (feet >= 1000)
        {
            return feet.ToString(CultureInfo.InvariantCulture);
        }

        return ((feet % 100) == 0) ? (feet / 100).ToString("D3", CultureInfo.InvariantCulture) : feet.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The token <see cref="Resolve"/> reads back as <paramref name="feet"/>, in hundreds where it can be: three-digit hundreds
    /// for a whole hundred up to 99,900 ft (1000 = 010), otherwise <see cref="FormatFeetToken"/> (1009, 0550).
    /// </summary>
    public static string FormatHundredsToken(int feet)
    {
        if (((feet % 100) == 0) && (feet is > 0 and <= 99_900))
        {
            return (feet / 100).ToString("D3", CultureInfo.InvariantCulture);
        }

        return FormatFeetToken(feet);
    }

    // AGL format: {airport}+{digits} e.g., "KOAK+010"
    private static int? ResolveAgl(string arg)
    {
        int plusIndex = arg.IndexOf('+');
        if (plusIndex <= 0)
        {
            return null;
        }

        if (ParseNumber(arg[(plusIndex + 1)..]) is not { } aglAltitude)
        {
            return null;
        }

        string airport = arg[..plusIndex];
        double? elevation = NavigationDatabase.Instance.GetAirportElevation(airport);
        if (elevation is null)
        {
            Log.UnknownAirportInAGLAltitudeToken(airport, arg);
            return null;
        }

        return (int)Math.Round(elevation.Value) + aglAltitude;
    }
}

internal static partial class AltitudeResolverLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Unknown airport '{Airport}' in AGL altitude token '{Token}'")]
    internal static partial void UnknownAirportInAGLAltitudeToken(this ILogger logger, string airport, string token);
}

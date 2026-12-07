using System.Globalization;

namespace Yaat.Client.Views.Map;

/// <summary>
/// The clock line the Radar and Ground views draw: the real-world UTC time in CRC's <c>HHmm/ss</c>, as the SSA shows it, then,
/// while a scenario is loaded, two spaces and the sim clock, the time the sim has run since its first unpause, as
/// <c>+HH:MM:SS</c> (<c>1523/41  +00:42:17</c>).
/// </summary>
public static class ClockLine
{
    /// <summary>Builds the line.</summary>
    /// <param name="utcNow">The real-world UTC time, shown as <c>HHmm/ss</c>.</param>
    /// <param name="simElapsedSeconds">The sim's elapsed seconds, or null with no scenario loaded: the line is then the time alone.</param>
    public static string Build(DateTime utcNow, double? simElapsedSeconds)
    {
        string zulu = Zulu(utcNow);
        return (simElapsedSeconds is { } elapsed) ? $"{zulu}  {SimClock(elapsed)}" : zulu;
    }

    /// <summary>The real-world UTC time in CRC's <c>HHmm/ss</c>, as the clock line and the SSA show it.</summary>
    public static string Zulu(DateTime utcNow) => utcNow.ToString("HHmm'/'ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// The sim clock: whole seconds as <c>+HH:MM:SS</c>, the hours growing past two digits; a negative or non-finite value
    /// shows <c>+00:00:00</c>.
    /// </summary>
    public static string SimClock(double elapsedSeconds)
    {
        long total = double.IsFinite(elapsedSeconds) ? (long)Math.Floor(Math.Max(0, elapsedSeconds)) : 0;
        long hours = total / 3600;
        long minutes = (total % 3600) / 60;
        long seconds = total % 60;
        return string.Create(CultureInfo.InvariantCulture, $"+{hours:00}:{minutes:00}:{seconds:00}");
    }
}

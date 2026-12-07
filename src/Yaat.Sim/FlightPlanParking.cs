using System.Text.RegularExpressions;

namespace Yaat.Sim;

/// <summary>
/// Where a flight-plan remark says the aircraft parks: an area name (<see cref="Area"/>, <c>SIGNATURE</c> or <c>PLOT 9</c>),
/// a stand id (<see cref="Stand"/>, <c>F14</c> or <c>9-5A</c>), or both when the remark gives the stand in parentheses after
/// the area. Upper-cased; the area's inner whitespace is collapsed to one space.
/// </summary>
public sealed record ParkingRemark(string? Area, string? Stand);

/// <summary>
/// Reads where an arrival parks from its flight-plan remarks. Training scenarios write it as
/// <c>/V/ GATE F14, 28R</c>, <c>/V/ PARKING SIGNATURE, 28R</c> or <c>/v/ Parking Plot 9 (9-5A), 28R</c>: the keyword
/// <c>GATE</c>, <c>PARKING</c> or <c>PARK</c>, then an area name or a stand id. The trailing runway names the arrival runway,
/// not the spot, and is not read. Some scenarios write only the stand, as <c>/V/ C3</c>: that bare form is read only by the
/// overload given a stand check, and only when the check says the airport has a stand by that name, since the same slot also
/// carries free text. A VATSIM scenario convention, not an FAA flight-plan field.
/// </summary>
public static partial class FlightPlanParking
{
    // A stand id: up to three letters, one to three digits, an optional letter, then any hyphenated parts (F14, SIG4, 9-5A).
    // It must contain a digit, so "Gate UNKN" (no spot) and "GOLDEN GATE" (callsign text) name nothing.
    private const string StandId = @"[A-Z]{0,3}\d{1,3}[A-Z]?(?:-[A-Z0-9]+)*";

    // GATE takes only a stand id. PARKING (or PARK, optionally "AT") takes a stand id, or else area words up to a comma, an
    // opening parenthesis or the end, optionally followed by the stand in parentheses; the airport's parkingAreas decide what
    // an area covers. A bare id with no keyword ("/V/ C3") is read only by BareStandRegex, never here.
    [GeneratedRegex(
        @"(?<![A-Z0-9])(?:"
            + $@"GATE\s+@?(?<stand>{StandId})(?![A-Z0-9-])"
            + @"|PARK(?:ING)?\s+(?:AT\s+)?@?(?:"
            + $@"(?<stand>{StandId})(?![A-Z0-9-])"
            + @"|(?<area>[A-Z0-9][^,()]*?)\s*(?:\(\s*(?<stand>[A-Z0-9]+(?:-[A-Z0-9]+)*)\s*\))?\s*(?=[,(]|$)"
            + @"))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    )]
    private static partial Regex ParkingRegex();

    // A bare stand id: the whole /V/ text is one stand id (optionally after @), up to a comma or the end ("/V/ C3", "/V/ C3, 28R").
    // Text after the id ("/V/ C3 EXTRA") or before it ("/V/ FOO C3") names nothing; the caller still checks the id is a stand.
    [GeneratedRegex($@"/V/\s*@?(?<stand>{StandId})(?![A-Z0-9-])\s*(?=,|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareStandRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// The parking the leftmost <c>GATE</c>/<c>PARKING</c> remark names, or null when <paramref name="remarks"/> names none.
    /// </summary>
    public static ParkingRemark? Parse(string? remarks)
    {
        if (string.IsNullOrWhiteSpace(remarks))
        {
            return null;
        }

        Match match = ParkingRegex().Match(remarks);
        if (!match.Success)
        {
            return null;
        }

        Group area = match.Groups["area"];
        Group stand = match.Groups["stand"];
        return new ParkingRemark(
            area.Success ? WhitespaceRegex().Replace(area.Value, " ").Trim().ToUpperInvariant() : null,
            stand.Success ? stand.Value.ToUpperInvariant() : null
        );
    }

    /// <summary>
    /// The parking the remarks name, reading a bare <c>/V/ {stand}</c> remark too when <paramref name="isStand"/> says the
    /// airport has a stand by that id. A <c>GATE</c>/<c>PARKING</c> remark wins over a bare id.
    /// </summary>
    public static ParkingRemark? Parse(string? remarks, Func<string, bool> isStand)
    {
        if (Parse(remarks) is { } keyword)
        {
            return keyword;
        }

        return ((ParseBareStand(remarks) is { } stand) && isStand(stand)) ? new ParkingRemark(null, stand) : null;
    }

    /// <summary>
    /// The stand id a bare <c>/V/ {stand}</c> remark names, upper-cased, unchecked against any layout; null when the remarks
    /// carry no such form. A candidate only: the caller decides whether the airport has that stand.
    /// </summary>
    public static string? ParseBareStand(string? remarks)
    {
        if (string.IsNullOrWhiteSpace(remarks))
        {
            return null;
        }

        Match match = BareStandRegex().Match(remarks);
        return match.Success ? match.Groups["stand"].Value.ToUpperInvariant() : null;
    }
}

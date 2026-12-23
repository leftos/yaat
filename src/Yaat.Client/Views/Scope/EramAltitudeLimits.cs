using System.Globalization;
using System.Text.RegularExpressions;

namespace Yaat.Client.Views.Scope;

/// <summary>
/// One ERAM altitude limit block (CRC's <c>AltitudeBlock</c>): the lowest and highest altitude, in hundreds of feet, both
/// inclusive. The Radar keeps one for targets and one for limited data blocks (CRC's ALT LIM menu and the QD entry), each
/// opening at <see cref="Default"/>, <c>000B999</c>.
/// </summary>
public sealed partial record EramAltitudeLimits(int Low, int High)
{
    /// <summary>CRC's default block, every altitude: <c>000B999</c>.</summary>
    public static EramAltitudeLimits Default { get; } = new(0, 999);

    /// <summary>Whether <paramref name="altitude"/>, in hundreds of feet, lies inside the block, both ends included.</summary>
    internal bool Contains(int altitude) => (altitude >= Low) && (altitude <= High);

    /// <summary>The block as CRC prints it, three digits each side of a <c>B</c>: <c>100B230</c>.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Low:000}B{High:000}");

    /// <summary>
    /// The block the ALT LIM menu's input reads from <paramref name="text"/>, as CRC's <c>AltitudeLimitsMenu</c>: one to three
    /// digits, <c>B</c>, one to three digits, the high not below the low (equal allowed); null for anything else.
    /// </summary>
    internal static EramAltitudeLimits? ParseMenu(string text)
    {
        Match match = MenuShape().Match(text);
        if (!match.Success)
        {
            return null;
        }

        EramAltitudeLimits limits = new(Number(match.Groups[1].Value), Number(match.Groups[2].Value));
        return (limits.High >= limits.Low) ? limits : null;
    }

    /// <summary>
    /// Whether <paramref name="text"/> has the QD entry's altitude limit shape (CRC's <c>InputManager.ProcessQD</c>): exactly
    /// three digits, <c>B</c>, three digits. A QD argument of any other shape is not an altitude limit.
    /// </summary>
    internal static bool IsQdShape(string text) => QdShape().IsMatch(text);

    /// <summary>
    /// The block a QD argument sets: <paramref name="text"/> of the QD shape (<see cref="IsQdShape"/>) with the low below the
    /// high (equal refused, unlike the menu); null for anything else.
    /// </summary>
    internal static EramAltitudeLimits? ParseQd(string text)
    {
        if (!IsQdShape(text))
        {
            return null;
        }

        EramAltitudeLimits limits = new(Number(text[..3]), Number(text[4..]));
        return (limits.Low < limits.High) ? limits : null;
    }

    private static int Number(string digits) => int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^([0-9]{1,3})B([0-9]{1,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex MenuShape();

    [GeneratedRegex(@"^[0-9]{3}B[0-9]{3}$", RegexOptions.CultureInvariant)]
    private static partial Regex QdShape();
}

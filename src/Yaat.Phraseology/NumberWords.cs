using System.Globalization;
using System.Text;

namespace Yaat.Phraseology;

/// <summary>Numbers as a controller or a pilot says them: digits, altitudes, headings, speeds, distances and frequencies.</summary>
public static class NumberWords
{
    private static readonly string[] DigitToWord = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>Generic positive integer, digit by digit ("250" → "two five zero"), padded to <paramref name="minWidth"/> digits.</summary>
    /// <param name="value">The number; a negative one is returned as written.</param>
    /// <param name="minWidth">The fewest digits to say, or 0 for no padding.</param>
    public static string Digits(int value, int minWidth)
    {
        if (value < 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        string s =
            minWidth > 0
                ? value.ToString(string.Create(CultureInfo.InvariantCulture, $"D{minWidth}"), CultureInfo.InvariantCulture)
                : value.ToString(CultureInfo.InvariantCulture);
        return string.Join(' ', s.Select(SpellDigit));
    }

    /// <summary>
    /// Cardinal word for a small non-negative integer: 5 → "five", 21 → "twenty one". Used for spoken procedure version
    /// numbers ("RAZRR Five"). Values of 100 and above fall back to digit-by-digit spelling.
    /// </summary>
    /// <param name="value">The number, 0 or above.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is negative.</exception>
    public static string Cardinal(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value >= 100)
        {
            return DigitsOfTable(value);
        }

        if (value < 10)
        {
            return DigitToWord[value];
        }

        return PairWords((char)('0' + (value / 10)), (char)('0' + (value % 10)));
    }

    /// <summary>Relative-turn degrees: 45 → "forty five", 270 → "two seventy".</summary>
    public static string Degrees(int degrees)
    {
        if (degrees is >= 1 and <= 99)
        {
            return TwoDigits(degrees);
        }

        if (degrees is >= 100 and <= 360)
        {
            int hundreds = degrees / 100;
            int remainder = degrees % 100;
            string leading = SpellDigit((char)('0' + hundreds));
            return remainder switch
            {
                0 => $"{leading} hundred",
                < 10 => $"{leading} zero {SpellDigit((char)('0' + remainder))}",
                _ => $"{leading} {TwoDigits(remainder)}",
            };
        }

        return Digits(degrees, 0);
    }

    /// <summary>A heading in whole degrees → "two seven zero" (always 3 digits, ATC convention).</summary>
    public static string HeadingDigits(int degrees)
    {
        int deg = ((degrees % 360) + 360) % 360;
        return string.Join(' ', deg.ToString("D3", CultureInfo.InvariantCulture).Select(SpellDigit));
    }

    /// <summary>Whether an altitude is spoken as a flight level: at least 18000 ft and a multiple of 100.</summary>
    /// <param name="feet">The altitude in feet MSL.</param>
    /// <returns>True for a flight level.</returns>
    public static bool IsFlightLevel(int feet) => (feet >= 18000) && (feet % 100 == 0);

    /// <summary>
    /// An altitude in feet MSL as spoken. Below 18000: "five thousand", "one one thousand five hundred". At or above
    /// 18000: "flight level three five zero".
    /// </summary>
    public static string Altitude(int feet)
    {
        if (feet <= 0)
        {
            return "";
        }

        // Flight level form for FL180+. FL is feet / 100, spoken digit-by-digit.
        if (IsFlightLevel(feet))
        {
            string digits = (feet / 100).ToString("D3", CultureInfo.InvariantCulture);
            return "flight level " + string.Join(' ', digits.Select(c => DigitToWord[c - '0']));
        }

        // Sub-FL form: N thousand [M hundred]
        int thousands = feet / 1000;
        int hundreds = (feet % 1000) / 100;
        var parts = new List<string>();
        if (thousands > 0)
        {
            parts.Add(DigitsOfTable(thousands));
            parts.Add("thousand");
        }
        if (hundreds > 0)
        {
            parts.Add(DigitToWord[hundreds]);
            parts.Add("hundred");
        }
        return parts.Count == 0 ? "" : string.Join(' ', parts);
    }

    /// <summary>Whether an altitude has a group form of its own: from 10,000 to 17,999 ft.</summary>
    public static bool IsGroupFormRange(int feet) => feet is >= 10000 and < 18000;

    /// <summary>
    /// Altitude → the group form a busy pilot may speak (7110.65 2-4-17.b.1 NOTE): from 10,000 to 17,999 ft the thousands
    /// as one number and the hundreds as <see cref="Altitude"/> speaks them ("eleven thousand", "seventeen thousand nine
    /// hundred"). A flight level, or any other altitude, is exactly <see cref="Altitude"/>.
    /// </summary>
    public static string AltitudeGroup(int feet)
    {
        if (!IsGroupFormRange(feet))
        {
            return Altitude(feet);
        }

        string thousands = $"{TwoDigits(feet / 1000)} thousand";
        string hundreds = Altitude(feet % 1000);
        return hundreds.Length == 0 ? thousands : $"{thousands} {hundreds}";
    }

    /// <summary>
    /// Airspeed (knots) → separate digits ("two five zero"), the form a speed readback takes in every band and in the
    /// canonical readback (AIM 4-2-11; 7110.65 2-4-17.l.1). Only a busy pilot may speak the group form
    /// (<see cref="SpeedGroup"/>), and always with "knots" or "speed".
    /// </summary>
    public static string Speed(int speedKnots) => Digits(speedKnots, 0);

    /// <summary>
    /// Airspeed (knots) → the group form a busy pilot may speak: round tens from 100 to 999 as "two hundred" / "two fifty",
    /// any other speed as separate digits.
    /// </summary>
    public static string SpeedGroup(int speedKnots)
    {
        if ((speedKnots is < 100 or >= 1000) || (speedKnots % 10 != 0))
        {
            return Digits(speedKnots, 0);
        }
        int hundreds = speedKnots / 100;
        int remainder = speedKnots % 100;
        string leading = SpellDigit((char)('0' + hundreds));
        return remainder == 0 ? $"{leading} hundred" : $"{leading} {TwoDigits(remainder)}";
    }

    /// <summary>
    /// A distance in NM rounded to two decimals, whole miles spoken digit by digit (7110.65 2-4-17): 3 → "three",
    /// 10 → "one zero", 2.5 → "two point five", 0.25 → "point two five".
    /// </summary>
    public static string Miles(double nm)
    {
        double rounded = Math.Round(nm, 2);
        int whole = (int)Math.Floor(rounded);
        int hundredths = (int)Math.Round((rounded - whole) * 100);
        if (hundredths == 0)
        {
            return Digits(whole, 0);
        }

        string digits = hundredths.ToString("D2", CultureInfo.InvariantCulture).TrimEnd('0');
        string fraction = "point " + string.Join(' ', digits.Select(SpellDigit));
        return whole == 0 ? fraction : $"{Digits(whole, 0)} {fraction}";
    }

    /// <summary>A Mach number to two decimals: 0.78 → "point seven eight".</summary>
    public static string Mach(double mach)
    {
        int integerPart = (int)Math.Floor(mach);
        double fractional = mach - integerPart;
        string fractionalDigits = ((int)Math.Round(fractional * 100)).ToString("D2", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        if (integerPart > 0)
        {
            sb.Append(SpellDigit((char)('0' + integerPart)));
            sb.Append(" point ");
        }
        else
        {
            sb.Append("point ");
        }

        sb.Append(string.Join(' ', fractionalDigits.Select(SpellDigit)));
        return sb.ToString();
    }

    /// <summary>
    /// A flight number digit by digit: 123 → "one two three", 4500 → "four five zero zero". The unambiguous alternate to
    /// <see cref="FlightNumberPaired"/>; empty for a negative number.
    /// </summary>
    public static string FlightNumberDigits(int flightNumber) => flightNumber < 0 ? "" : DigitsOfTable(flightNumber);

    /// <summary>
    /// A flight number paired right-to-left, the natural form pilots use on the radio for airline flights:
    /// <list type="bullet">
    ///   <item><description>1 digit: "5" → "five"</description></item>
    ///   <item><description>2 digits: "42" → "forty two", "12" → "twelve"</description></item>
    ///   <item><description>3 digits: "123" → "one twenty three" (1 leader + pair 23)</description></item>
    ///   <item><description>4 digits: "1234" → "twelve thirty four" (pair 12 + pair 34)</description></item>
    ///   <item><description>5 digits: "12345" → "one twenty three forty five"</description></item>
    /// </list>
    /// Pairs with a leading zero fall back to digit-by-digit ("05" → "zero five"), since there is no English cardinal for
    /// a zero-leading pair.
    /// </summary>
    public static string FlightNumberPaired(int flightNumber)
    {
        if (flightNumber < 0)
        {
            return "";
        }
        string digits = flightNumber.ToString(CultureInfo.InvariantCulture);
        var parts = new List<string>();
        int i = 0;
        if (digits.Length % 2 == 1)
        {
            parts.Add(DigitToWord[digits[0] - '0']);
            i = 1;
        }
        while (i < digits.Length)
        {
            parts.Add(PairWords(digits[i], digits[i + 1]));
            i += 2;
        }
        return string.Join(' ', parts);
    }

    /// <summary>
    /// Spoken radio frequency per FAA 7110.65 §2-4-17.k.1: separate digits before and after the decimal, "point" at the
    /// decimal. Truncates after the second fractional digit; drops trailing zeros so 121.5 MHz reads "one two one point
    /// five" (not "...point five zero"). Whole numbers like 369.0 read "three six nine point zero" (single zero after
    /// point).
    /// </summary>
    public static string Frequency(double mhz)
    {
        int integerPart = (int)Math.Floor(mhz);
        double fractional = mhz - integerPart;
        // 7110.65 §2-4-17.k.1: omit digits after the second decimal — truncate, don't round.
        // The 1e-9 nudge absorbs binary-fp drift (e.g. 119.6 → 119.60000000000001) so
        // 119.6 reads "point six" instead of "point five nine".
        int hundredths = (int)Math.Floor(fractional * 100 + 1e-9);
        var sb = new StringBuilder();
        sb.Append(string.Join(' ', integerPart.ToString(CultureInfo.InvariantCulture).Select(SpellDigit)));
        sb.Append(" point ");
        if (hundredths == 0)
        {
            sb.Append("zero");
        }
        else if (hundredths % 10 == 0)
        {
            // Single non-zero tenths digit (e.g. 121.5 → "five", not "five zero")
            sb.Append(SpellDigit((char)('0' + hundredths / 10)));
        }
        else
        {
            sb.Append(string.Join(' ', hundredths.ToString("D2", CultureInfo.InvariantCulture).Select(SpellDigit)));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Spoken radio frequency, grouped the way a pilot on a busy frequency says it when <paramref name="grouped"/>: the
    /// leading 1 dropped and the digits paired ("twenty five thirty five" for 125.35, "twenty one point five" for 121.5).
    /// Only a frequency from 110 to 199 MHz whose first decimal is not 0 groups; any other frequency, and every frequency
    /// when <paramref name="grouped"/> is false, reads as <see cref="Frequency(double)"/>. Truncates after the second
    /// decimal as that method does.
    /// </summary>
    public static string Frequency(double mhz, bool grouped)
    {
        int integerPart = (int)Math.Floor(mhz);
        int hundredths = (int)Math.Floor((mhz - integerPart) * 100 + 1e-9);
        int tenths = hundredths / 10;
        if (!grouped || (integerPart < 110) || (integerPart > 199) || (tenths == 0))
        {
            return Frequency(mhz);
        }

        string megahertz = TwoDigits(integerPart - 100);
        return (hundredths % 10) == 0 ? $"{megahertz} point {SpellDigit((char)('0' + tenths))}" : $"{megahertz} {TwoDigits(hundredths)}";
    }

    internal static string SpellDigit(char c) => c is >= '0' and <= '9' ? DigitToWord[c - '0'] : c.ToString();

    private static string DigitsOfTable(int value) =>
        string.Join(' ', value.ToString(CultureInfo.InvariantCulture).Select(c => DigitToWord[c - '0']));

    private static string TwoDigits(int value) =>
        value switch
        {
            0 => "zero",
            1 => "one",
            2 => "two",
            3 => "three",
            4 => "four",
            5 => "five",
            6 => "six",
            7 => "seven",
            8 => "eight",
            9 => "nine",
            10 => "ten",
            11 => "eleven",
            12 => "twelve",
            13 => "thirteen",
            14 => "fourteen",
            15 => "fifteen",
            16 => "sixteen",
            17 => "seventeen",
            18 => "eighteen",
            19 => "nineteen",
            < 30 => "twenty" + OnesSuffix(value - 20),
            < 40 => "thirty" + OnesSuffix(value - 30),
            < 50 => "forty" + OnesSuffix(value - 40),
            < 60 => "fifty" + OnesSuffix(value - 50),
            < 70 => "sixty" + OnesSuffix(value - 60),
            < 80 => "seventy" + OnesSuffix(value - 70),
            < 90 => "eighty" + OnesSuffix(value - 80),
            < 100 => "ninety" + OnesSuffix(value - 90),
            _ => Digits(value, 0),
        };

    private static string OnesSuffix(int value) => value == 0 ? "" : " " + TwoDigits(value);

    private static string PairWords(char d1, char d2)
    {
        int tens = d1 - '0';
        int ones = d2 - '0';

        // Leading-zero pair: no English cardinal, fall back to digit-by-digit.
        if (tens == 0)
        {
            return DigitToWord[0] + " " + DigitToWord[ones];
        }

        return TwoDigits((tens * 10) + ones);
    }
}

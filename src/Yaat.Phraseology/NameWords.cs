using System.Globalization;
using System.Text;

namespace Yaat.Phraseology;

/// <summary>Runways, taxiways, destination names and military routes as a controller or a pilot says them.</summary>
public static class NameWords
{
    /// <summary>"28R" → "two eight right"; "08R" → "eight right". Letters expand; digits spell out.</summary>
    public static string Runway(string runway)
    {
        if (string.IsNullOrEmpty(runway))
        {
            return "";
        }

        // Runway designators are 01–36, so a leading zero is padding and is
        // not spoken — "runway eight right" / "runway nine", not "runway zero eight". Only the
        // first character can be a padding zero. Headings keep their leading zero via HeadingDigits.
        if ((runway.Length > 1) && (runway[0] == '0'))
        {
            runway = runway[1..];
        }

        var sb = new StringBuilder();
        foreach (char c in runway)
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            switch (c)
            {
                case 'L':
                case 'l':
                    sb.Append("left");
                    break;
                case 'R':
                case 'r':
                    sb.Append("right");
                    break;
                case 'C':
                case 'c':
                    sb.Append("center");
                    break;
                default:
                    sb.Append(char.IsDigit(c) ? NumberWords.SpellDigit(c) : char.ToLowerInvariant(c).ToString());
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Military training route designator in the form FAA JO 7110.65 §2-5-1.f prescribes: "State the
    /// letters 'I-R' or 'V-R' followed by the number of the route in group form."
    /// <para>
    /// "IR531" → "I-R five thirty one"; "VR52" → "V-R fifty two" — the section's own two examples.
    /// The prefix is hyphenated so text-to-speech reads the letters rather than a word, and an
    /// alternate-route letter suffix (AIM 3-5-2.d.1.c, e.g. "IR008A") expands phonetically.
    /// </para>
    /// </summary>
    public static string MilitaryRoute(string designator)
    {
        if (string.IsNullOrWhiteSpace(designator))
        {
            return "";
        }

        string text = designator.Trim().Replace("-", string.Empty).ToUpperInvariant();
        if ((text.Length < 3) || !char.IsLetter(text[0]) || !char.IsLetter(text[1]))
        {
            return designator;
        }

        string prefix = $"{char.ToLowerInvariant(text[0])}-{char.ToLowerInvariant(text[1])}";
        string rest = text[2..];
        string digits = new([.. rest.TakeWhile(char.IsDigit)]);
        string suffix = rest[digits.Length..];

        if ((digits.Length == 0) || !int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
        {
            return designator;
        }

        // Group form says "hundred" for a round hundred — §2-5-1.e's own ATS-route example is
        // "Alfa Seven Hundred". The shared flight-number speller pairs digits instead ("nine zero
        // zero"), which is right for a callsign but not for a route number, so the hundreds case is
        // handled here rather than by changing a helper every callsign readback depends on.
        string groupForm =
            (number >= 100) && (number % 100 == 0)
                ? $"{NumberWords.FlightNumberPaired(number / 100)} hundred"
                : NumberWords.FlightNumberPaired(number);
        string spoken = $"{prefix} {groupForm}";
        foreach (char c in suffix)
        {
            spoken += " " + NatoPhoneticAlphabet.SpellChar(c);
        }

        return spoken;
    }

    /// <summary>Taxiway "B6" → "bravo six"; "AA" → "alpha alpha".</summary>
    public static string Taxiway(string tw)
    {
        if (string.IsNullOrEmpty(tw))
        {
            return "";
        }

        var sb = new StringBuilder();
        foreach (char c in tw)
        {
            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(char.IsDigit(c) ? NumberWords.SpellDigit(c) : NatoPhoneticAlphabet.SpellChar(c));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Parking / spot name as spoken: codes character by character ("B12" → "bravo one two", "7A" →
    /// "seven alpha", "41-10" → "four one dash one zero", "FDX1" → "foxtrot delta xray one"), but a
    /// pronounceable word — four or more letters with a vowel, the "CARGO1" / "JANET" / "HELI1" names
    /// real layouts carry — is said as the word ("cargo one"). A leading word that merely repeats the
    /// destination noun is dropped: PHL's "SPOT7" reads "spot seven", not "spot spot seven".
    /// </summary>
    public static string DestinationName(string name, string noun)
    {
        var runs = new List<string>();
        string trimmed = name.Trim();
        int i = 0;
        while (i < trimmed.Length)
        {
            char c = trimmed[i];
            if (char.IsLetter(c))
            {
                int start = i;
                while ((i < trimmed.Length) && char.IsLetter(trimmed[i]))
                {
                    i++;
                }

                string letters = trimmed[start..i];
                if ((runs.Count == 0) && string.Equals(letters, noun, StringComparison.OrdinalIgnoreCase) && (i < trimmed.Length))
                {
                    continue;
                }

                runs.Add(
                    IsPronounceableWord(letters) ? letters.ToLowerInvariant() : string.Join(' ', letters.Select(NatoPhoneticAlphabet.SpellChar))
                );
                continue;
            }

            if (char.IsDigit(c))
            {
                runs.Add(NumberWords.SpellDigit(c));
            }
            else if (c == '-')
            {
                runs.Add("dash");
            }

            i++;
        }

        return string.Join(' ', runs);
    }

    /// <summary>A letter run that reads as a word: four or more letters, at least one of them a vowel.</summary>
    public static bool IsPronounceableWord(string letters) => (letters.Length >= 4) && letters.Any(c => "AEIOUaeiou".Contains(c));

    /// <summary>True when any letter run of a name reads as a word ("KILO RAMP", "SIGNATURE", "CARGO1") — such a name
    /// takes no gate/parking noun.</summary>
    public static bool ContainsPronounceableWord(string name)
    {
        int i = 0;
        while (i < name.Length)
        {
            if (!char.IsLetter(name[i]))
            {
                i++;
                continue;
            }

            int start = i;
            while ((i < name.Length) && char.IsLetter(name[i]))
            {
                i++;
            }

            if (IsPronounceableWord(name[start..i]))
            {
                return true;
            }
        }

        return false;
    }
}

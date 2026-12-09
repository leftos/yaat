using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Identifies a physical runway by both end designators (e.g., "28R" and "10L").
/// Provides matching semantics: strict equality (order-independent), single-end
/// containment, and overlap detection.
/// </summary>
public readonly partial struct RunwayIdentifier : IEquatable<RunwayIdentifier>
{
    public string End1 { get; }
    public string End2 { get; }

    [JsonConstructor]
    public RunwayIdentifier(string end1, string end2)
    {
        End1 = Normalize(end1);
        End2 = Normalize(end2);
    }

    /// <summary>
    /// Create from a single designator, inferring the opposite end.
    /// E.g., "10L" → End1="10L", End2="28R".
    /// </summary>
    public RunwayIdentifier(string designator)
    {
        string norm = Normalize(designator);
        End1 = norm;
        End2 = ComputeOpposite(norm);
    }

    /// <summary>
    /// Parse a combined runway string in "/" or " - " format.
    /// E.g., "28R/10L", "28R - 10L", or just "28R" (infers opposite).
    /// </summary>
    public static RunwayIdentifier Parse(string input)
    {
        int slashIdx = input.IndexOf('/');
        if (slashIdx >= 0)
        {
            return new RunwayIdentifier(input[..slashIdx].Trim(), input[(slashIdx + 1)..].Trim());
        }

        int dashIdx = input.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIdx >= 0)
        {
            return new RunwayIdentifier(input[..dashIdx].Trim(), input[(dashIdx + 3)..].Trim());
        }

        return new RunwayIdentifier(input.Trim());
    }

    /// <summary>
    /// Compute the opposite runway designator. 10L→28R, 10C→28C, 10→28.
    /// </summary>
    internal static string ComputeOpposite(string designator)
    {
        // Extract numeric part and optional suffix (L/R/C)
        int numLen = 0;
        for (int i = 0; i < designator.Length; i++)
        {
            if (char.IsAsciiDigit(designator[i]))
            {
                numLen = i + 1;
            }
            else
            {
                break;
            }
        }

        if (numLen == 0)
        {
            return designator;
        }

        int number = int.Parse(designator[..numLen], CultureInfo.InvariantCulture);
        string suffix = designator[numLen..];

        // Opposite number: add/subtract 18 (mod 36, with 0→36)
        int opposite = number <= 18 ? number + 18 : number - 18;
        if (opposite <= 0)
        {
            opposite += 36;
        }

        if (opposite > 36)
        {
            opposite -= 36;
        }

        // Flip L↔R, keep C
        string oppSuffix = suffix.ToUpperInvariant() switch
        {
            "L" => "R",
            "R" => "L",
            _ => suffix,
        };

        // Normalize so the inferred opposite is zero-padded like every other stored end
        // (e.g. opposite of "19" is "01", not "1"); an unpadded end is unmatchable by Contains.
        return Normalize($"{opposite}{oppSuffix}");
    }

    /// <summary>
    /// Returns true if <paramref name="designator"/> matches either end
    /// (case-insensitive). Single-digit designators are normalized (e.g., "1R" matches "01R").
    /// </summary>
    public bool Contains(string designator)
    {
        string norm = Normalize(designator);
        return string.Equals(End1, norm, StringComparison.OrdinalIgnoreCase) || string.Equals(End2, norm, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if this identifier and <paramref name="other"/> share
    /// at least one designator (i.e., they reference the same physical runway).
    /// </summary>
    public bool Overlaps(RunwayIdentifier other) => Contains(other.End1) || Contains(other.End2);

    public bool Equals(RunwayIdentifier other) =>
        // Order-independent: (28R,10L) == (10L,28R)
        (Eq(End1, other.End1) && Eq(End2, other.End2)) || (Eq(End1, other.End2) && Eq(End2, other.End1));

    public override bool Equals(object? obj) => obj is RunwayIdentifier other && Equals(other);

    public override int GetHashCode()
    {
        // Order-independent hash
        int h1 = StringComparer.OrdinalIgnoreCase.GetHashCode(End1);
        int h2 = StringComparer.OrdinalIgnoreCase.GetHashCode(End2);
        return h1 ^ h2;
    }

    /// <summary>
    /// Returns "{End1}/{End2}" preserving construction order.
    /// </summary>
    public override string ToString() => string.Equals(End1, End2, StringComparison.OrdinalIgnoreCase) ? End1 : $"{End1}/{End2}";

    public static bool operator ==(RunwayIdentifier left, RunwayIdentifier right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(RunwayIdentifier left, RunwayIdentifier right)
    {
        return !left.Equals(right);
    }

    /// <summary>
    /// Extracts the runway designator from a procedure identifier.
    /// </summary>
    /// <param name="approachId">
    /// Approach or procedure id as published by vNAS/CIFP: a type prefix ("I", "L", "R", "H", "VIS", …)
    /// followed by the runway designator, optionally followed by a multiple-approach letter
    /// ("I29RY" = ILS Y runway 29R) or a circling suffix ("VDM-A").
    /// </param>
    /// <returns>
    /// The runway designator ("I29RY" → "29R", "H09" → "09"), or null when the id carries no runway
    /// (circling approaches such as "VDM-A", or an empty/unprefixed id).
    /// </returns>
    public static string? FromApproachId(string approachId)
    {
        Match match = ApproachIdRunwayRegex().Match(approachId);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"^[A-Z]+(\d{1,2}[LRC]?)")]
    private static partial Regex ApproachIdRunwayRegex();

    /// <summary>
    /// Pads a single-digit runway number to two digits (e.g., "1R" → "01R", "9" → "09").
    /// Two-digit and non-numeric designators are returned unchanged. Public wrapper over the
    /// same normalization applied to <see cref="End1"/>/<see cref="End2"/>, so callers can align
    /// a free-form designator with the stored ends.
    /// </summary>
    public static string NormalizeDesignator(string designator) => Normalize(designator);

    /// <summary>
    /// The magnetic heading (degrees, 0–350) a runway designator's leading runway number encodes: "28R" → 280, "36" → 0. Null
    /// when the designator has no leading runway number (1–36).
    /// </summary>
    public static double? DesignatorHeadingDeg(string designator)
    {
        int number = 0;
        int digits = 0;
        while ((digits < designator.Length) && char.IsAsciiDigit(designator[digits]))
        {
            number = (number * 10) + (designator[digits] - '0');
            digits++;
            if (number > 36)
            {
                return null;
            }
        }

        return number is >= 1 and <= 36 ? (number % 36) * 10.0 : null;
    }

    /// <summary>
    /// Strips the leading zero from zero-padded single-digit runway designators for display,
    /// the inverse of <see cref="NormalizeDesignator"/>. FAA convention omits the leading zero,
    /// so this is the form shown to users (UI labels, command results, TTS): "08R" → "8R",
    /// "09" → "9". Robust to combined identifiers and prefixed forms — every space/slash-delimited
    /// token is de-padded independently ("08R/26L" → "8R/26L", "26L/08R" → "26L/8R",
    /// "RWY 08R" → "RWY 8R"). Two-digit and non-numeric tokens are returned unchanged.
    /// </summary>
    public static string ToDisplayDesignator(string designator)
    {
        string result = "";
        int start = 0;
        for (int i = 0; i <= designator.Length; i++)
        {
            if (i == designator.Length || designator[i] is ' ' or '/')
            {
                result += DePadToken(designator[start..i]);
                if (i < designator.Length)
                {
                    result += designator[i];
                }

                start = i + 1;
            }
        }

        return result;
    }

    private static string DePadToken(string token)
    {
        if (token.Length >= 2 && token[0] == '0' && char.IsAsciiDigit(token[1]))
        {
            return token[1..];
        }

        return token;
    }

    /// <summary>
    /// FAA-style display form of the combined identifier ("08R/26L" → "8R/26L"), de-padding
    /// each end. Mirrors <see cref="ToString"/> for user-facing labels.
    /// </summary>
    public string ToDisplayString()
    {
        string e1 = DePadToken(End1);
        string e2 = DePadToken(End2);
        return string.Equals(e1, e2, StringComparison.OrdinalIgnoreCase) ? e1 : $"{e1}/{e2}";
    }

    /// <summary>
    /// Pads a single-digit runway number to two digits (e.g., "1R" → "01R", "9" → "09").
    /// Two-digit and non-numeric designators are returned unchanged.
    /// </summary>
    private static string Normalize(string designator)
    {
        int numLen = 0;
        while (numLen < designator.Length && char.IsAsciiDigit(designator[numLen]))
        {
            numLen++;
        }

        if (numLen == 1)
        {
            return "0" + designator;
        }

        return designator;
    }

    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

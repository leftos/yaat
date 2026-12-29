using System.Text.RegularExpressions;

namespace Yaat.Phraseology;

/// <summary>The last touch on a text before a voice speaks it.</summary>
public static partial class SpokenText
{
    /// <summary>
    /// Spelling fixups that only a voice needs: "x-ray" → "xray" and de-hyphenating word-joined hyphens ("three-mile" →
    /// "three mile").
    /// </summary>
    public static string Normalize(string text) => InnerHyphenRegex().Replace(XRayWordRegex().Replace(text, "xray"), " ");

    [GeneratedRegex(@"\bx-ray\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XRayWordRegex();

    [GeneratedRegex(@"(?<=\w)-(?=\w)")]
    private static partial Regex InnerHyphenRegex();
}

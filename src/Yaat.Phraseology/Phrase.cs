namespace Yaat.Phraseology;

/// <summary>A piece of a text in both its forms, joined to others with <c>+</c>.</summary>
internal readonly record struct Phrase(string Written, string Spoken)
{
    internal static readonly Phrase None = new("", "");

    internal static Phrase Plain(string text) => new(text, text);

    internal static Phrase Runway(string id) => new($"runway {Compact.Runway(id)}", $"runway {NameWords.Runway(id)}");

    internal static Phrase Taxiway(string name) => new(name, NameWords.Taxiway(name));

    /// <summary>"gate 29", or the name alone when it takes no noun.</summary>
    internal static Phrase Stand(StandName stand)
    {
        string noun = Noun(stand.Noun);
        return (noun.Length == 0) ? StandAlone(stand) : Plain($"{noun} ") + StandAlone(stand);
    }

    /// <summary>The stand's name without its noun. Neither form of a spot's name repeats that noun.</summary>
    internal static Phrase StandAlone(StandName stand)
    {
        string written = (stand.Noun == StandNoun.Spot) ? DropLeadingSpotWord(stand.Name) : stand.Name;
        return new Phrase(written, NameWords.DestinationName(stand.Name, Noun(stand.Noun)));
    }

    internal static string Noun(StandNoun noun) =>
        noun switch
        {
            StandNoun.None => "",
            StandNoun.Gate => "gate",
            StandNoun.Parking => "parking",
            StandNoun.Spot => "spot",
            _ => throw new ArgumentOutOfRangeException(nameof(noun), noun, "a stand noun without a word"),
        };

    internal Said ToSaid() => new(Written, Spoken);

    // A spot name's leading "SPOT" would repeat the noun ("SPOT7" reads "7"); a name that is only the word keeps it.
    private static string DropLeadingSpotWord(string name)
    {
        string trimmed = name.Trim();
        if ((trimmed.Length > 4) && trimmed.StartsWith("SPOT", StringComparison.OrdinalIgnoreCase) && !char.IsLetter(trimmed[4]))
        {
            return trimmed[4..].TrimStart(' ', '-');
        }

        return trimmed;
    }

    public static Phrase operator +(Phrase a, Phrase b) => new(a.Written + b.Written, a.Spoken + b.Spoken);
}

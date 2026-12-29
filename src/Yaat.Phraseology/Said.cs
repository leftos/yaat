namespace Yaat.Phraseology;

/// <summary>
/// What is said, as the text a screen shows and the text a voice speaks. Both are made together from the same values, never one from
/// the other. A host that sends <see cref="Spoken"/> to a voice passes it through
/// <see cref="SpokenText.Normalize"/>; the library never does.
/// </summary>
/// <param name="Written">The text to read: "runway 28R".</param>
/// <param name="Spoken">The text for a voice: "runway two eight right".</param>
public sealed record Said(string Written, string Spoken)
{
    /// <summary>The written text with what a student must not see; null when it is the same as <see cref="Written"/>.</summary>
    public string? WrittenForInstructor { get; init; }
}

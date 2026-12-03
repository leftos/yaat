using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A <c>PUSHP</c> read back from its parsed command: the terminal text names the past point as typed, the spoken text
/// spells it, a node's past clause is dropped from speech only, and a TAIL facing reads as the tail, never the nose.
/// </summary>
public class PushPastReadbackWordsTests
{
    [Theory]
    [InlineData("PUSHP A G N", "push onto A, past G, face north", "push onto alpha, past golf, face north")]
    [InlineData("PUSHP A $24 FACE S", "push onto A, past spot 24, face south", "push onto alpha, past spot two four, face south")]
    [InlineData("PUSHP Y @B14 TAIL S", "push onto Y, past gate B14, tail south", "push onto yankee, past gate bravo one four, tail south")]
    [InlineData("PUSHP Y #1926 FACE N", "push onto Y, past node 1926, face north", "push onto yankee, face north")]
    public void ReadbackWords_TerminalAndSpoken(string input, string expectedTerminal, string expectedTts)
    {
        PushbackPastCommand push = Assert.IsType<PushbackPastCommand>(CommandParser.Parse(input).Value);

        PilotSpeechText spoken = PushReadbackPhrases.FromCommand(push).ToSpeech();

        Assert.Equal(expectedTerminal, spoken.Terminal);
        Assert.Equal(expectedTts, spoken.Tts);
        Assert.DoesNotContain("approved", spoken.Tts, StringComparison.OrdinalIgnoreCase);
    }
}

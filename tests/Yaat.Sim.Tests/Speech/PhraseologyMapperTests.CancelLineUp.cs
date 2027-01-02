using Xunit;
using Yaat.Sim.Speech;

namespace Yaat.Sim.Tests.Speech;

public partial class PhraseologyMapperTests
{
    /// <summary>A line-up clearance taken back is not heard as one given.</summary>
    [Theory]
    [InlineData("cancel line up and wait", "CTOC")]
    [InlineData("cancel line up and wait clearance", "CTOC")]
    [InlineData("cancel line up and wait runway two eight right", "CTOC")]
    [InlineData("cancel line up and wait clearance runway two eight right", "CTOC")]
    [InlineData("runway two eight right cancel line up and wait", "CTOC")]
    [InlineData("runway two eight right cancel line up and wait clearance", "CTOC")]
    [InlineData("line up and wait", "LUAW")]
    [InlineData("runway two eight right line up and wait", "LUAW 28R")]
    [InlineData("line up and wait runway two eight right", "LUAW 28R")]
    public void CancelledLineUp_IsNotHeardAsALineUp(string transcript, string expected) =>
        Assert.Equal(expected, PhraseologyMapper.Map(transcript, NoContext)?.CanonicalCommand);
}

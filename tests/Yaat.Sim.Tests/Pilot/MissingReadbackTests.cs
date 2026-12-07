using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The spoken readbacks of the commands that had none (YAAT-3530): descend via names the active STAR, the radial and airway
/// joins fly present heading, a final approach course join names the localizer or the final approach course and its runway,
/// and a runway assignment echoes the runway. Each row is a <see cref="ReadbackAgreementTests"/> row, dispatched on its own
/// fixture; the Terminal and the spoken text are exact, the spoken text up to the callsign.
/// </summary>
public class MissingReadbackTests
{
    public MissingReadbackTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(
        "DVIA 11000",
        "descend via the SERFR4 arrival, except maintain 11000",
        "descend via the surfer four arrival, except maintain one one thousand"
    )]
    [InlineData(
        "DVXM 280 EPICK",
        "descend via the SERFR4 arrival, except maintain 280 knots until EPICK",
        "descend via the surfer four arrival, except maintain two eight zero knots until epic"
    )]
    [InlineData(
        "JRADO SJC 270",
        "fly present heading, intercept the SJC 270 radial outbound",
        "fly present heading, intercept the San Jose VOR two seven zero radial outbound"
    )]
    [InlineData(
        "JRADI SJC 090",
        "fly present heading, intercept the SJC 090 radial inbound",
        "fly present heading, intercept the San Jose VOR zero nine zero radial inbound"
    )]
    [InlineData("JAWY V334", "fly present heading, join V334", "fly present heading, join victor three thirty four")]
    [InlineData("JFAC ILS28R", "join the localizer runway 28R", "join the localizer runway two eight right")]
    [InlineData("RWY 28R airborne", "runway 28R", "runway two eight right")]
    public void Readback_SaysTheInstruction(string row, string terminal, string tts)
    {
        ReadbackAgreementTests.AgreementRow agreementRow = ReadbackAgreementTests.Rows.Single(r => r.Name == row);
        ReadbackAgreementTests.AgreementFixture fixture = agreementRow.Setup!();
        CompoundCommand compound = agreementRow.Command!();

        CommandResult result = CommandDispatcher.DispatchCompound(compound, fixture.Aircraft, fixture.Context);
        Assert.True(result.Success, result.Message);
        PilotSpeechText? readback = PilotResponder.BuildReadback(compound, fixture.Aircraft, fixture.ActiveRunways);

        Assert.NotNull(readback);
        Assert.Equal(terminal, readback.Terminal);
        Assert.StartsWith($"{tts}, ", readback.Tts, StringComparison.Ordinal);
    }
}

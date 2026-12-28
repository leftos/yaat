using Xunit;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.Pilot;

public class PilotTransmissionLinesTests
{
    private static PilotTransmission Garbled(string text, string? rpoText) =>
        new("N123AB", text, text, "Proactive", PilotTransmissionKind.Proactive, 2.0) { IsGarbled = true, RpoText = rpoText };

    [Fact]
    public void StudentLine_IsBlocked() => Assert.Equal("(blocked)", PilotTransmissionLines.BlockedStudentLine);

    [Fact]
    public void RpoLine_WithoutRpoText_MarksThePilotsText() =>
        Assert.Equal("traffic in sight (garbled)", PilotTransmissionLines.GarbledRpoLine(Garbled("traffic in sight", rpoText: null)));

    [Fact]
    public void RpoLine_WithRpoText_MarksTheInstructorsForm() =>
        Assert.Equal(
            "traffic SWA12 in sight (garbled)",
            PilotTransmissionLines.GarbledRpoLine(Garbled("traffic in sight", rpoText: "traffic SWA12 in sight"))
        );
}

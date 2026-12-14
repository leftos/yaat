using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Commands;

public class ListApproachesDisplayTests
{
    /// <summary>
    /// The approach list (APPS) names each approach as a readback names it, then its CIFP id in parentheses, the id a
    /// controller types: an RNP approach reads RNAV, a circling approach its type and letter.
    /// </summary>
    [Theory]
    [InlineData("KOAK", "I30", "ILS runway 30 (I30)")]
    [InlineData("KOAK", "R28LY", "RNAV Y runway 28L (R28LY)")]
    [InlineData("KOAK", "H28LZ", "RNAV Z runway 28L (H28LZ)")]
    [InlineData("KMFR", "LBC-B", "LOC BC B (LBC-B)")]
    [InlineData("KAVX", "VDM-B", "VOR DME B (VDM-B)")]
    public void FormatApproachDisplay_ReadbackNameThenId(string airport, string id, string expected)
    {
        TestVnasData.EnsureInitialized();
        CifpApproachProcedure? procedure = NavigationDatabase.Instance.GetApproach(airport, id);

        Assert.NotNull(procedure);
        Assert.Equal(expected, NavigationCommandHandler.FormatApproachDisplay(procedure));
    }
}

using Xunit;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A recording made before snapshot schema 66 consolidated with CON / CON+, which are now CONS / CONS+ (CON became a contact
/// alias). The rewrite keeps each such unit a consolidation, after any prefix and in every chained unit, and leaves all other
/// text alone.
/// </summary>
public class ConsolidationVerbCanonicalRewriterTests
{
    [Theory]
    [InlineData("CON 1T 1F", "CONS 1T 1F")]
    [InlineData("CON+ 1N 1R", "CONS+ 1N 1R")]
    [InlineData("con 1T 1F", "CONS 1T 1F")]
    [InlineData("AS NCT_APP CON 1T 1F", "AS NCT_APP CONS 1T 1F")]
    [InlineData("AS NCT_APP CON+ 1N 1R", "AS NCT_APP CONS+ 1N 1R")]
    [InlineData("WAIT 10 CON 1T 1F", "WAIT 10 CONS 1T 1F")]
    [InlineData("CON 1T 1F; DECON 1F", "CONS 1T 1F; DECON 1F")]
    [InlineData("DECON 1F, CON+ 1N 1R", "DECON 1F, CONS+ 1N 1R")]
    [InlineData("CON", "CONS")]
    public void Rewrite_PreConsVerbForm_StaysAConsolidation(string recorded, string expected) =>
        Assert.Equal(expected, ConsolidationVerbCanonicalRewriter.Rewrite(recorded));

    [Theory]
    [InlineData("CONS 1T 1F")]
    [InlineData("CONS+ 1N 1R")]
    [InlineData("AS NCT_APP CONS 1T 1F")]
    [InlineData("CT OAK_TWR")]
    [InlineData("CONT 4U")]
    [InlineData("CONTACT 4U")]
    [InlineData("DECON 1F")]
    [InlineData("CONE 5")]
    [InlineData("AS CON CT 4U")]
    [InlineData("FH 270")]
    public void Rewrite_FormOutsideThePreConsGrammar_IsReturnedUnchanged(string recorded) =>
        Assert.Same(recorded, ConsolidationVerbCanonicalRewriter.Rewrite(recorded));

    [Theory]
    [InlineData(65, true)]
    [InlineData(66, false)]
    public void PredatesConsVerb_IsTrueOnlyBelowSchema66(int schema, bool expected) =>
        Assert.Equal(expected, ConsolidationVerbCanonicalRewriter.PredatesConsVerb(schema));
}

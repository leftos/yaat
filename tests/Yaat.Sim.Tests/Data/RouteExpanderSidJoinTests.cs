using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests.Data;

/// <summary>
/// A SID that follows a fix in the route is joined at that fix. KOAK's COAST9 has the body <c>SEGUL CYPRS MCKEY</c> and
/// the transitions <c>FLW</c> (<c>MCKEY MQO FLW</c>) and <c>GVO</c> (<c>MCKEY MQO GVO</c>).
/// </summary>
public class RouteExpanderSidJoinTests
{
    public RouteExpanderSidJoinTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("COAST9 FLW", "SEGUL CYPRS MCKEY MQO FLW")]
    [InlineData("CYPRS COAST9 FLW", "CYPRS MCKEY MQO FLW")]
    [InlineData("MCKEY COAST9 FLW", "MCKEY MQO FLW")]
    [InlineData("MQO COAST9 FLW", "MQO FLW")]
    [InlineData("GVO COAST9 FLW", "GVO SEGUL CYPRS MCKEY MQO FLW")]
    [InlineData("OAK COAST9 FLW", "OAK SEGUL CYPRS MCKEY MQO FLW")]
    [InlineData("OAK NIMI5 SAC", "OAK SAC")]
    public void Expand_SidAfterAFix_GoesOnFromThatFix(string route, string expected)
    {
        List<string> expanded = RouteExpander.Expand(route, NavigationDatabase.Instance, includeAllTransitionsOnMismatch: false);

        Assert.Equal(expected, string.Join(' ', expanded));
    }
}

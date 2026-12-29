using Xunit;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The taxiway Ground names a crossing's bar by, on the real taxi from OAK's SIG1 to runway 30.</summary>
public class CrossingAskRowsTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public CrossingAskRowsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("named")]
    [InlineData("no route")]
    [InlineData("blank")]
    [InlineData("RWY10L/28R:link")]
    public void BarWithNoTaxiwayOnItsSegment_IsNamedAfterATaxiwayOfItsNode(string segment)
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.Taxiing(_zoa);
        AiTestFixture.TickUntil(run.Engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 300);
        int bar = ((HoldingShortPhase)run.Aircraft.Phases!.CurrentPhase!).HoldShort.NodeId;
        int leg = run.Route.Segments.FindIndex(driven => driven.ToNodeId == bar);
        string taxiway = run.Route.Segments[leg].TaxiwayName;
        Assert.NotEmpty(taxiway);
        if (segment == "no route")
        {
            run.Aircraft.Ground.AssignedTaxiRoute = null;
        }
        else if (segment != "named")
        {
            run.Route.Segments[leg] = new TaxiRouteSegment { Edge = run.Route.Segments[leg].Edge, TaxiwayName = (segment == "blank") ? "" : segment };
        }

        var probe = new RuleProbe(run.Engine, TestAiPositions.OakGround(_zoa));

        Assert.Equal(taxiway, CrossingAskRows.AskOf(probe.Scope([run.Aircraft], 1000), run.Aircraft)?.TaxiwayAtBar);
    }
}

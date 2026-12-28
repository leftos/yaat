using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Pathfinding;

/// <summary>Which of the listed taxi starts <see cref="TaxiStartChooser.FirstRoutable"/> takes. Real SFO nodes.</summary>
public class TaxiStartChooserTests
{
    private readonly GroundNode[] _starts;
    private readonly List<int> _tried = [];

    public TaxiStartChooserTests()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout("SFO"));
        _starts = [.. layout.Nodes.Values.Where(n => n.Edges.Count > 0).OrderBy(n => n.Id).Take(3)];
    }

    [Fact]
    public void FirstFails_SecondRoutes_TakesTheSecond_AndTriesNoFurther()
    {
        (GroundNode Candidate, string Result)? chosen = Choose(_starts, routesFrom: _starts[1]);

        Assert.Equal((_starts[1], $"route from {_starts[1].Id}"), chosen);
        Assert.Equal([_starts[0].Id, _starts[1].Id], _tried);
    }

    [Fact]
    public void EveryStartFails_TheFirstOnesRefusalIsTheAnswer()
    {
        (GroundNode Candidate, string Result)? chosen = Choose(_starts, routesFrom: null);

        Assert.Equal((_starts[0], $"refusal from {_starts[0].Id}"), chosen);
        Assert.Equal([.. _starts.Select(n => n.Id)], _tried);
    }

    [Fact]
    public void NoStart_ChoosesNothing() => Assert.Null(Choose([], routesFrom: null));

    private (GroundNode Candidate, string Result)? Choose(IEnumerable<GroundNode> starts, GroundNode? routesFrom) =>
        TaxiStartChooser.FirstRoutable(starts, node => node, node => Resolve(node, routesFrom), "UAL1");

    private (string Result, string? Failure) Resolve(GroundNode node, GroundNode? routesFrom)
    {
        _tried.Add(node.Id);
        return (node == routesFrom) ? ($"route from {node.Id}", null) : ($"refusal from {node.Id}", "unreachable");
    }
}

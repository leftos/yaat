using Xunit;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Tests;

/// <summary>Who waits on whom: the edges rules write, and what they reach with each aircraft's own yields.</summary>
public class WaitGraphTests
{
    private const string Taxi = "taxi";
    private const string Push = "push";

    [Fact]
    public void Reach_FollowsAChain_DirectIncluded()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");
        graph.Set(Push, "B", "C");

        AssertReached(["A", "B", "C"], graph, "A");
    }

    [Fact]
    public void Reach_EndsAtACycle()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");
        graph.Set(Taxi, "B", "A");

        AssertReached(["A", "B"], graph, "A");
    }

    [Fact]
    public void Clear_ByAnotherOwner_KeepsTheEdges()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");

        graph.Clear(Push, "A");
        Assert.Equal(["B"], graph.WaitsOf("A"));

        graph.Clear(Taxi, "A");
        Assert.Empty(graph.WaitsOf("A"));
    }

    [Fact]
    public void Set_ReplacesWhoeverWroteIt()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");

        graph.Set(Push, "A", "C");

        Assert.Equal(["C"], graph.WaitsOf("A"));
        graph.Clear(Taxi, "A");
        Assert.Equal(["C"], graph.WaitsOf("A"));
    }

    [Fact]
    public void Set_Empty_ClearsOnlyTheOwnersEdges()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");

        graph.Set(Push, "A", Ids());
        Assert.Equal(["B"], graph.WaitsOf("A"));

        graph.Set(Taxi, "A", Ids());
        Assert.Empty(graph.WaitsOf("A"));
    }

    [Fact]
    public void Set_CopiesTheCallersSet()
    {
        var graph = new WaitGraph();
        var waitsOn = new HashSet<string>(StringComparer.Ordinal) { "B" };
        graph.Set(Taxi, "A", waitsOn);

        waitsOn.Add("C");

        Assert.Equal(["B"], graph.WaitsOf("A"));
    }

    [Fact]
    public void KeepOwned_DropsOnlyThatOwnersOtherWaiters()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "X");
        graph.Set(Taxi, "B", "X");
        graph.Set(Push, "C", "X");

        graph.KeepOwned(Taxi, Ids("B"));

        Assert.Empty(graph.WaitsOf("A"));
        Assert.Equal(["X"], graph.WaitsOf("B"));
        Assert.Equal(["X"], graph.WaitsOf("C"));
    }

    [Fact]
    public void KeepOnly_DropsTheWaitersThatLeft_AndResetDropsAll()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "A", "B");
        graph.Set(Push, "B", "C");

        graph.KeepOnly(Ids("B"));
        Assert.Empty(graph.WaitsOf("A"));
        Assert.Equal(["C"], graph.WaitsOf("B"));

        graph.Reset();
        Assert.Empty(graph.WaitsOf("B"));
    }

    [Fact]
    public void Reach_FollowsEachReachedAircraftsYields()
    {
        var graph = new WaitGraph();
        graph.Set(Taxi, "B", "C");

        HashSet<string> reached = graph.Reach(
            Ids("A"),
            id =>
                (id == "A") ? ["B"]
                : (id == "C") ? ["D", "A"]
                : []
        );

        Assert.Equal(["A", "B", "C", "D"], reached.Order(StringComparer.Ordinal));
    }

    private static HashSet<string> Ids(params string[] ids) => new(ids, StringComparer.Ordinal);

    private static void AssertReached(string[] expected, WaitGraph graph, string from) =>
        Assert.Equal(expected, graph.Reach(Ids(from), _ => []).Order(StringComparer.Ordinal));
}

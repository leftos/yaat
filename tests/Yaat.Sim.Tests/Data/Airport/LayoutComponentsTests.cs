using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// <see cref="LayoutComponents"/> on the first committed test layout with an island: the non-runway graph is returned as
/// components ordered by node count descending, then by smallest node id, the order both of its readers share.
/// </summary>
public class LayoutComponentsTests
{
    public LayoutComponentsTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void ACommittedLayoutWithAnIsland_HasItsComponentsLargestFirst_ThenBySmallestNodeId()
    {
        if (GraphComponents.FindDisconnectedPair() is not { } split)
        {
            return;
        }

        List<HashSet<int>> components = LayoutComponents.Of(split.Layout);

        Assert.True(components.Count >= 2, "the layout found has islands, so it has more than one component");
        for (int index = 1; index < components.Count; index++)
        {
            Assert.True(
                ComesBefore(components[index - 1], components[index]),
                $"component {index} of {components.Count} ({components[index].Count} nodes, smallest #{components[index].Min()}) "
                    + $"follows one of {components[index - 1].Count} nodes, smallest #{components[index - 1].Min()}"
            );
        }
    }

    private static bool ComesBefore(HashSet<int> left, HashSet<int> right) =>
        (left.Count > right.Count) || ((left.Count == right.Count) && (left.Min() < right.Min()));
}

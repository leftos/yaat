using Xunit;
using Yaat.Sim.Soak;
using Yaat.Sim.Soak.Detectors;

namespace Yaat.Sim.Tests.Soak;

public class SoakDetectorRegistryTests
{
    [Fact]
    public void All_CoversEveryConcreteDetectorTypeInYaatSim()
    {
        HashSet<Type> built = [.. SoakDetectorRegistry.All.Select(entry => entry.Create(new FindingAggregator()).GetType())];
        HashSet<Type> concrete =
        [
            .. typeof(ISoakDetector).Assembly.GetTypes().Where(type => !type.IsAbstract && typeof(ISoakDetector).IsAssignableFrom(type)),
        ];

        Assert.True(
            concrete.SetEquals(built),
            $"Registry builds [{string.Join(", ", built.Select(type => type.Name))}], "
                + $"missing [{string.Join(", ", concrete.Except(built).Select(type => type.Name))}]"
        );
    }

    [Fact]
    public void All_OrdersByTierThenOrdinalId()
    {
        IReadOnlyList<SoakDetectorEntry> all = SoakDetectorRegistry.All;
        for (int i = 1; i < all.Count; i++)
        {
            SoakDetectorEntry previous = all[i - 1];
            SoakDetectorEntry current = all[i];
            int comparison = ((int)previous.Tier).CompareTo((int)current.Tier);
            if (comparison == 0)
            {
                comparison = string.CompareOrdinal(previous.Id, current.Id);
            }

            Assert.True(comparison < 0, $"{previous.Id} ({previous.Tier}) must precede {current.Id} ({current.Tier})");
        }
    }

    [Fact]
    public void Find_ReturnsTheEntryForItsId_AndNullOtherwise()
    {
        foreach (SoakDetectorEntry entry in SoakDetectorRegistry.All)
        {
            Assert.Equal(entry, SoakDetectorRegistry.Find(entry.Id));
        }

        Assert.Null(SoakDetectorRegistry.Find("no-such-detector"));
        Assert.Null(SoakDetectorRegistry.Find(AiRejectionDetector.DetectorId.ToUpperInvariant()));
    }

    [Fact]
    public void Create_BuildsDetectorMatchingEntryIdAndTier()
    {
        foreach (SoakDetectorEntry entry in SoakDetectorRegistry.All)
        {
            ISoakDetector detector = entry.Create(new FindingAggregator());

            Assert.Equal(entry.Id, detector.Id);
            Assert.Equal(entry.Tier, detector.Tier);
            Assert.False(string.IsNullOrWhiteSpace(entry.Description));
        }
    }
}

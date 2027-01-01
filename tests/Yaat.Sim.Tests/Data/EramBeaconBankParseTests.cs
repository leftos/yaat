using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data;

public sealed class EramBeaconBankParseTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Theory]
    [InlineData("Internal", "Primary", 1, 4201, 4277)]
    [InlineData("External", "Tertiary", 2, 2212, 2235)]
    public void Deserialize_ZoaSnapshot_ReadsTheEramBanks(string category, string priority, int subset, int start, int end)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "artcc-zoa-snapshot.json");
        ArtccConfigRoot root = JsonSerializer.Deserialize<ArtccConfigRoot>(File.ReadAllText(path), JsonOptions)!;

        List<EramBeaconCodeBankConfig> banks = root.Facility.EramConfiguration!.BeaconCodeBanks;

        Assert.Contains(
            banks,
            b => (b.Category == category) && (b.Priority == priority) && (b.Subset == subset) && (b.Start == start) && (b.End == end)
        );
    }
}

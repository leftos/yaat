using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data;

public sealed class BeaconBankSetTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static ArtccConfigRoot LoadZoa()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "artcc-zoa-snapshot.json");
        return JsonSerializer.Deserialize<ArtccConfigRoot>(File.ReadAllText(path), JsonOptions)!;
    }

    private static int[] Starts(BeaconBankSet set, BeaconFlight flight) => [.. set.For(flight).Select(r => r.Start)];

    [Theory]
    [InlineData("KSFO", true)]
    [InlineData("SFO", true)]
    [InlineData("KLAX", false)]
    [InlineData("", false)]
    public void Eram_Destination_PicksTheCategory(string destination, bool isInternal)
    {
        var set = BeaconBankSet.FromEram(LoadZoa().Facility.EramConfiguration!.BeaconCodeBanks, ["SFO"]);

        int[] starts = Starts(set, new BeaconFlight(false, destination));

        int[] expected = isInternal ? [4201, 4501, 4301, 5501, 7001] : [3201, 3301, 1701, 3601, 3701, 6301, 601, 2212, 3001, 7441];
        Assert.Equal(expected, starts);
    }

    [Theory]
    [InlineData(true, new[] { 301, 5301, 5701 })]
    [InlineData(false, new[] { 4601, 5601 })]
    public void Stars_Nct_GivesTheBanksOfTheFlightRulesInFileOrder(bool isVfr, int[] expected)
    {
        FacilityConfig nct = LoadZoa().Facility.ChildFacilities.Single(f => f.Id == "NCT");
        var set = BeaconBankSet.FromStars(nct.StarsConfiguration!.BeaconCodeBanks);

        Assert.Equal(expected, Starts(set, new BeaconFlight(isVfr, "")));
    }

    [Theory]
    [InlineData(true, new[] { 601 })]
    [InlineData(false, new[] { 401, 601 })]
    public void Stars_AnyBankFollowsTheBanksOfTheRules(bool isVfr, int[] expected)
    {
        var set = BeaconBankSet.FromStars([
            new BeaconCodeBankConfig
            {
                Type = "any",
                Start = 601,
                End = 610,
            },
            new BeaconCodeBankConfig
            {
                Type = "IFR",
                Start = 401,
                End = 436,
            },
        ]);

        Assert.Equal(expected, Starts(set, new BeaconFlight(isVfr, "")));
    }

    [Fact]
    public void BanksWithAnUnknownWordOrReversedRange_AreLeftOut()
    {
        var stars = BeaconBankSet.FromStars([
            new BeaconCodeBankConfig
            {
                Type = "Military",
                Start = 101,
                End = 110,
            },
            new BeaconCodeBankConfig
            {
                Type = "Ifr",
                Start = 210,
                End = 201,
            },
        ]);
        var eram = BeaconBankSet.FromEram(
            [
                new EramBeaconCodeBankConfig
                {
                    Category = "Other",
                    Priority = "Primary",
                    Start = 101,
                    End = 110,
                },
                new EramBeaconCodeBankConfig
                {
                    Category = "External",
                    Priority = "Last",
                    Start = 101,
                    End = 110,
                },
                new EramBeaconCodeBankConfig
                {
                    Category = "external",
                    Priority = "primary",
                    Start = 210,
                    End = 201,
                },
            ],
            []
        );

        Assert.Empty(stars.For(new BeaconFlight(false, "")));
        Assert.Empty(eram.For(new BeaconFlight(false, "")));
    }
}

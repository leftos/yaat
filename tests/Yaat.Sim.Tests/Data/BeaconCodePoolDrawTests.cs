using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data;

/// <summary>A pool drawing at random from a facility's beacon code banks.</summary>
public sealed class BeaconCodePoolDrawTests
{
    private const int Seed = 4747;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly BeaconFlight Internal = new(false, "SFO");

    private static ArtccConfigRoot LoadZoa()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "artcc-zoa-snapshot.json");
        return JsonSerializer.Deserialize<ArtccConfigRoot>(File.ReadAllText(path), JsonOptions)!;
    }

    private static BeaconBankSet ZoaEram() => BeaconBankSet.FromEram(LoadZoa().Facility.EramConfiguration!.BeaconCodeBanks, ["SFO"]);

    private static BeaconBankSet NctStars() =>
        BeaconBankSet.FromStars(LoadZoa().Facility.ChildFacilities.Single(f => f.Id == "NCT").StarsConfiguration!.BeaconCodeBanks);

    private static BeaconBankSet Stars(params (string Type, int Start, int End)[] banks) =>
        BeaconBankSet.FromStars([
            .. banks.Select(b => new BeaconCodeBankConfig
            {
                Type = b.Type,
                Start = b.Start,
                End = b.End,
            }),
        ]);

    private static BeaconCodePool Drawing(BeaconBankSet banks, int seed)
    {
        var pool = new BeaconCodePool();
        pool.DrawFromBanks(banks, seed);
        return pool;
    }

    private static uint[] Draw(BeaconCodePool pool, BeaconFlight flight, int count) =>
        [.. Enumerable.Range(0, count).Select(_ => pool.AssignCode(flight))];

    /// <summary>The codes from <paramref name="start"/> to <paramref name="end"/> written with octal digits only.</summary>
    private static uint[] OctalCodes(int start, int end) =>
        [
            .. Enumerable
                .Range(start, end - start + 1)
                .Where(c => c.ToString("D4", CultureInfo.InvariantCulture).All(d => d < '8'))
                .Select(c => (uint)c),
        ];

    private static void Fill(BeaconCodePool pool, int start, int end)
    {
        foreach (uint code in OctalCodes(start, end))
        {
            pool.MarkUsed(code);
        }
    }

    [Theory]
    [InlineData("SFO", 0, 4201, 4277)]
    [InlineData("KLAX", 0, 3201, 3277)]
    [InlineData("SFO", 1, 4501, 4577)]
    [InlineData("KLAX", 1, 3301, 3377)]
    [InlineData("SFO", 2, 4301, 4377)]
    [InlineData("KLAX", 2, 1701, 1777)]
    public void Eram_DrawsFromTheFirstBankThatHasRoom(string destination, int fullBanks, int start, int end)
    {
        BeaconBankSet banks = ZoaEram();
        var flight = new BeaconFlight(false, destination);
        BeaconCodePool pool = Drawing(banks, Seed);
        foreach (BeaconCodeRange range in banks.For(flight).Take(fullBanks))
        {
            Fill(pool, range.Start, range.End);
        }

        Assert.InRange(pool.AssignCode(flight), (uint)start, (uint)end);
    }

    [Theory]
    [InlineData("SFO")]
    [InlineData("KLAX")]
    public void Eram_EveryBankOfTheCategoryFull_GivesASequentialCode(string destination)
    {
        BeaconBankSet banks = ZoaEram();
        var flight = new BeaconFlight(false, destination);
        BeaconCodePool pool = Drawing(banks, Seed);
        foreach (BeaconCodeRange range in banks.For(flight))
        {
            Fill(pool, range.Start, range.End);
        }

        uint code = pool.AssignCode(flight);

        Assert.Equal(1u, code);
        Assert.True(pool.IsAssigned(code));
    }

    [Fact]
    public void Stars_Vfr_UsesTheFirstListedBankUntilItIsFull()
    {
        BeaconCodePool pool = Drawing(NctStars(), Seed);
        var vfr = new BeaconFlight(true, "");
        uint[] first = OctalCodes(301, 377);

        Assert.Equal(first, Draw(pool, vfr, first.Length).Order());
        Assert.InRange(pool.AssignCode(vfr), 5301u, 5377u);
    }

    [Fact]
    public void Stars_Ifr_DrawsFromTheIfrBankListedFirst() =>
        Assert.InRange(Drawing(NctStars(), Seed).AssignCode(new BeaconFlight(false, "")), 4601u, 4677u);

    [Fact]
    public void Stars_NoBankForTheRules_DrawsFromTheAnyBank()
    {
        BeaconCodePool pool = Drawing(Stars(("Vfr", 301, 377), ("Any", 601, 677)), Seed);

        Assert.InRange(pool.AssignCode(new BeaconFlight(false, "")), 601u, 677u);
    }

    [Fact]
    public void EmptySet_GivesSequentialCodes() => Assert.Equal([1u, 2u, 3u], Draw(Drawing(Stars(), Seed), Internal, 3));

    [Fact]
    public void OneSeed_GivesTheSameCodes_AnotherSeedDoesNot()
    {
        uint[] first = Draw(Drawing(ZoaEram(), Seed), Internal, 20);

        Assert.Equal(first, Draw(Drawing(ZoaEram(), Seed), Internal, 20));
        Assert.NotEqual(first, Draw(Drawing(ZoaEram(), Seed + 1), Internal, 20));
    }

    [Fact]
    public void Codes_AreNotHandedOutInAscendingOrder()
    {
        uint[] codes = Draw(Drawing(ZoaEram(), Seed), Internal, 20);

        Assert.NotEqual(codes.Order(), codes);
    }

    [Fact]
    public void ReleasedCode_CanBeDrawnAgain()
    {
        BeaconCodePool pool = Drawing(ZoaEram(), Seed);
        Fill(pool, 4201, 4277);

        pool.Release(4230);

        Assert.Equal(4230u, pool.AssignCode(Internal));
    }

    [Fact]
    public void Range_GivesOnlyOctalCodes()
    {
        BeaconCodePool pool = Drawing(Stars(("Ifr", 401, 420)), Seed);
        uint[] expected = OctalCodes(401, 420);

        Assert.Equal(expected, Draw(pool, Internal, expected.Length).Order());
        Assert.Equal(1u, pool.AssignCode(Internal));
    }

    [Fact]
    public void RangeWithNoCodeToGive_LeavesTheStreamUntouched()
    {
        BeaconCodePool withEmpty = Drawing(Stars(("Ifr", 801, 877), ("Ifr", 601, 677)), Seed);
        BeaconCodePool without = Drawing(Stars(("Ifr", 601, 677)), Seed);

        Assert.Equal(Draw(without, Internal, 10), Draw(withEmpty, Internal, 10));
    }

    [Fact]
    public void Clear_StartsTheStreamAgain()
    {
        BeaconCodePool pool = Drawing(ZoaEram(), Seed);
        uint[] first = Draw(pool, Internal, 5);

        pool.Clear();

        Assert.Equal(first, Draw(pool, Internal, 5));
    }

    [Fact]
    public void ConfigureBanks_PutsThePoolBackToDrawingInOrder()
    {
        BeaconCodePool pool = Drawing(ZoaEram(), Seed);

        pool.ConfigureBanks([
            new BeaconCodeBankConfig
            {
                Type = "Ifr",
                Start = 401,
                End = 436,
            },
        ]);

        Assert.Equal([401u, 402u], Draw(pool, Internal, 2));
    }
}

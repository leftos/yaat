using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

public class ApproachDatabaseTests
{
    private static NavigationDatabase? GetNavDb()
    {
        TestVnasData.EnsureInitialized();
        return TestVnasData.NavigationDb;
    }

    [Fact]
    public void GetApproaches_ReturnsNonEmpty()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        IReadOnlyList<CifpApproachProcedure> approaches = db.GetApproaches("OAK");
        Assert.NotEmpty(approaches);
    }

    [Fact]
    public void GetApproach_ExactId_ReturnsCorrectProcedure()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        CifpApproachProcedure? proc = db.GetApproach("OAK", "I28R");

        Assert.NotNull(proc);
        Assert.Equal("I28R", proc.ApproachId);
        Assert.Equal("ILS", proc.ApproachTypeName);
        Assert.Equal("28R", proc.Runway);
    }

    [Fact]
    public void GetApproach_KPrefixNormalized()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        // Both "KOAK" and "OAK" should resolve the same approach
        Assert.NotNull(db.GetApproach("KOAK", "I28R"));
        Assert.NotNull(db.GetApproach("OAK", "I28R"));
    }

    [Theory]
    [InlineData("ILS28R", "I28R")]
    [InlineData("I28R", "I28R")]
    [InlineData("LOC28R", "L28R")]
    [InlineData("RNAV28L", "R28LY")] // RNAV (GPS) Y ahead of RNAV (RNP) Z on the same runway
    [InlineData("H28L", "H28LZ")] // a typed RNP code still names the RNP approach
    public void ResolveApproachId_VariousShorthands_ResolvesCorrectly(string shorthand, string expectedId)
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        string? result = db.ResolveApproachId("OAK", shorthand);
        Assert.Equal(expectedId, result);
    }

    [Fact]
    public void ResolveApproachId_RunwayOnly_ReturnsHighestPriority()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        // "28R" has both ILS (I28R) and LOC (L28R) — ILS should be preferred
        string? result = db.ResolveApproachId("OAK", "28R");
        Assert.Equal("I28R", result);
    }

    /// <summary>
    /// KOAK 28L has an RNAV (GPS) Y (R28LY) and an RNAV (RNP) Z (H28LZ) and no ILS: a runway-only shorthand ranks the RNAV
    /// (GPS) first.
    /// </summary>
    [Fact]
    public void ResolveApproachId_RunwayOnly_RanksRnavGpsAheadOfRnp()
    {
        NavigationDatabase? db = GetNavDb();
        Assert.NotNull(db);

        Assert.Equal("R28LY", db.ResolveApproachId("OAK", "28L"));
        Assert.Equal(["R28LY", "H28LZ"], db.ResolveApproachCandidates("OAK", "28L"));
    }

    [Theory]
    [InlineData("I7L", "I07L")] // single-letter type + no-leading-zero runway (FAA style)
    [InlineData("ILS7L", "I07L")] // spelled-out type + no-leading-zero runway
    [InlineData("L6R", "L06R")] // LOC, different single-digit runway
    [InlineData("7L", "I07L")] // runway-only, no-leading-zero, highest priority wins
    [InlineData("I07L", "I07L")] // canonical zero-padded form still resolves
    [InlineData("I25R", "I25R")] // two-digit runway unaffected by normalization
    public void ResolveApproachId_NoLeadingZeroRunway_NormalizesAndResolves(string shorthand, string expectedId)
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        // KLAX has single-digit runways 06/07 with ILS, LOC and RNAV approaches in the test CIFP.
        string? result = db.ResolveApproachId("LAX", shorthand);
        Assert.Equal(expectedId, result);
    }

    [Theory]
    [InlineData("I8R", "I08R", true)] // single-letter type, no leading zero
    [InlineData("ILS8R", "I08R", true)] // spelled-out type, no leading zero
    [InlineData("ILS28R", "I28R", true)] // spelled-out type, two-digit runway
    [InlineData("ILS", "I08R", true)] // type word alone surfaces all its approaches
    [InlineData("LOC6R", "L06R", true)] // spelled LOC → L code
    [InlineData("RNAV6L", "R06LY", true)] // spelled RNAV → R code
    [InlineData("i8r", "I08R", true)] // case-insensitive
    [InlineData("I8R", "I08L", false)] // different runway side
    [InlineData("28R", "I28R", false)] // runway-only never prefixes a type-coded id
    public void NormalizeApproachShorthand_AsPrefix_MatchesCanonicalId(string typed, string storedId, bool shouldMatch)
    {
        // Mirrors the autocomplete suggester filter: storedId.StartsWith(normalized, OrdinalIgnoreCase).
        string normalized = NavigationDatabase.NormalizeApproachShorthand(typed);
        Assert.Equal(shouldMatch, storedId.StartsWith(normalized, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    // The speech pipeline verbalizes "cleared VOR runway N approach" → "CAPP VOR{rwy}"
    // (PhraseologyRules), so the VOR shorthand MUST resolve a straight-in VOR approach. The FAA
    // CIFP codes those approaches with ARINC-424 route type 'S' (VOR) or 'D' (VOR/DME), not 'V'
    // (which is reserved for circling VOR-A style approaches). KOAK's VOR RWY 10R is "S10R".
    // NDB ('N') pairs with NDB/DME ('Q') the same way, but no Q-coded approach exists anywhere in
    // the current US CIFP cycle, so that arm has no data-backed case here.
    [InlineData("OAK", "VOR10R", "S10R")] // spelled-out VOR → S-coded approach
    [InlineData("OAK", "V10R", "S10R")] // single-letter V → S-coded approach
    [InlineData("CCR", "VOR19R", "S19R")]
    [InlineData("APC", "VOR06", "S06")]
    public void ResolveApproachId_NavaidFamilyShorthand_ResolvesFamilyCodedApproach(string airport, string shorthand, string expectedId)
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        // Sanity: the family-coded approach really is published in the test CIFP.
        Assert.NotNull(db.GetApproach(airport, expectedId));

        Assert.Equal(expectedId, db.ResolveApproachId(airport, shorthand));
        Assert.Contains(expectedId, db.ResolveApproachCandidates(airport, shorthand));
    }

    [Fact]
    public void ResolveApproachId_UnknownShorthand_ReturnsNull()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        Assert.Null(db.ResolveApproachId("OAK", "ILS99"));
        Assert.Null(db.ResolveApproachId("OAK", ""));
        Assert.Null(db.ResolveApproachId("OAK", "NONSENSE"));
    }

    [Fact]
    public void GetApproaches_CachesPerAirport()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        // First call loads from file
        IReadOnlyList<CifpApproachProcedure> result1 = db.GetApproaches("OAK");
        // Second call should return same cached list
        IReadOnlyList<CifpApproachProcedure> result2 = db.GetApproaches("OAK");

        Assert.Same(result1, result2);
    }

    [Fact]
    public void GetApproaches_UnknownAirport_ReturnsEmpty()
    {
        NavigationDatabase? db = GetNavDb();
        if (db is null)
        {
            return;
        }

        IReadOnlyList<CifpApproachProcedure> result = db.GetApproaches("ZZZ");
        Assert.Empty(result);
    }
}

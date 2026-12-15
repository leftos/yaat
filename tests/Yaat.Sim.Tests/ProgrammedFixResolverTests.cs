using Xunit;

namespace Yaat.Sim.Tests;

public class ProgrammedFixResolverTests
{
    public ProgrammedFixResolverTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Resolve_PlainRoute_ExtractsAllFixes()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("SUNOL MODESTO OXNARD", null, null, null, null, null, null);

        Assert.Contains("SUNOL", result);
        Assert.Contains("MODESTO", result);
        Assert.Contains("OXNARD", result);
        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void Resolve_DotAirwaySuffix_ExtractsFixBeforeDot()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("PORTE.V25 CNDEL", null, null, null, null, null, null);

        Assert.Contains("PORTE", result);
        Assert.Contains("CNDEL", result);
        Assert.DoesNotContain("V25", result);
        Assert.DoesNotContain("PORTE.V25", result);
    }

    [Fact]
    public void Resolve_EmptyRoute_ReturnsEmpty()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("", null, null, null, null, null, null);

        Assert.Empty(result);
    }

    [Fact]
    public void Resolve_NullRoute_ReturnsEmpty()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve(null, null, null, null, null, null, null);

        Assert.Empty(result);
    }

    [Fact]
    public void Resolve_CaseInsensitive()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("sunol MODESTO", null, null, null, null, null, null);

        Assert.Contains("sunol", result);
        Assert.Contains("SUNOL", result); // HashSet with OrdinalIgnoreCase
    }

    [Fact]
    public void Resolve_ActiveApproachFixes_Included()
    {
        var approachFixes = new List<string> { "GROVE", "FITKI", "BERYL" };

        HashSet<string> result = ProgrammedFixResolver.Resolve("SUNOL", null, null, null, approachFixes, null, null);

        Assert.Contains("SUNOL", result);
        Assert.Contains("GROVE", result);
        Assert.Contains("FITKI", result);
        Assert.Contains("BERYL", result);
        Assert.Equal(4, result.Count);
    }

    [Fact]
    public void Resolve_MultipleDotTokens_ExtractsAllFixes()
    {
        // PORTE.V25 CNDEL.V244 SFO — two dot-format tokens + one plain
        HashSet<string> result = ProgrammedFixResolver.Resolve("PORTE.V25 CNDEL.V244 SFO", null, null, null, null, null, null);

        Assert.Contains("PORTE", result);
        Assert.Contains("CNDEL", result);
        Assert.Contains("SFO", result);
        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void Resolve_DotWithNoFixName_Skips()
    {
        // Edge case: ".V25 CNDEL" — empty fix name before dot
        HashSet<string> result = ProgrammedFixResolver.Resolve(".V25 CNDEL", null, null, null, null, null, null);

        Assert.Contains("CNDEL", result);
        Assert.DoesNotContain("V25", result);
    }

    [Fact]
    public void Resolve_RouteWithDuplicates_DeduplicatesViaCaseInsensitiveSet()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("SUNOL MODESTO SUNOL", null, null, null, null, null, null);

        Assert.Equal(2, result.Count);
        Assert.Contains("SUNOL", result);
        Assert.Contains("MODESTO", result);
    }

    [Fact]
    public void Resolve_RouteWithNamedSidAndStar_IncludesTheProceduresFixes()
    {
        HashSet<string> result = ProgrammedFixResolver.Resolve("BULL3 NTELL FRAME TTE HIHWY IVINS2", null, null, null, null, null, null);

        Assert.Contains("MAIDD", result);
        Assert.Contains("IVINS", result);
        Assert.Contains("IVINS2", result);
    }

    [Fact]
    public void GetProgrammedFixes_ExpectedApproach_DoesNotIncludeMissedApproachFixes()
    {
        var aircraft = new AircraftState
        {
            Callsign = "N739TW",
            AircraftType = "C172",
            Position = new LatLon(37.5, -121.8),
            TrueHeading = new TrueHeading(170),
            Altitude = 6500,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KPAO",
                Destination = "KDTA",
                Route = "EACKS",
            },
            Approach = new AircraftApproachState { Expected = "D17" },
        };

        HashSet<string> fixes = aircraft.GetProgrammedFixes();

        Assert.Contains("EACKS", fixes);
        Assert.DoesNotContain("DUDTE", fixes);
    }
}

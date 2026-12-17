using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// Guards the committed KSFO stand-types table (<c>TestData/StandTypes/KSFO.json</c>) and its helper
/// <see cref="RealStandTypes"/>: the types <c>For</c> returns come from the table in rank order, lookups ignore case,
/// and the table's gate names mostly name a real parking node in the KSFO ground layout.
/// </summary>
public sealed class RealStandTypesTests(ITestOutputHelper output)
{
    private const string StandTypesPath = "TestData/StandTypes/KSFO.json";

    /// <summary>
    /// Runs the test's assertions against the committed table: <c>For</c> returns the stand's ranked types and
    /// <c>MostCommon</c> is the first of them; the table's gate names must mostly match a KSFO layout parking node name.
    /// </summary>
    [Fact]
    public void MostCommon_ReturnsTheFirstTypeOfFor()
    {
        IReadOnlyList<(string Type, int Count)> types = RealStandTypes.For("KSFO", "D3");

        Assert.NotEmpty(types);
        Assert.Equal(types[0].Type, RealStandTypes.MostCommon("KSFO", "D3"));
    }

    [Fact]
    public void Lookup_MatchesTheStandNameCaseInsensitively()
    {
        Assert.Equal(RealStandTypes.For("KSFO", "D3"), RealStandTypes.For("KSFO", "d3"));
        Assert.NotNull(RealStandTypes.MostCommon("KSFO", "D3"));
        Assert.Equal(RealStandTypes.MostCommon("KSFO", "D3"), RealStandTypes.MostCommon("KSFO", "d3"));
    }

    [Fact]
    public void Lookup_ReturnsEmptyOrNull_ForAnUnknownStand()
    {
        Assert.Empty(RealStandTypes.For("KSFO", "NOPE"));
        Assert.Null(RealStandTypes.MostCommon("KSFO", "NOPE"));
    }

    [Fact]
    public void Lookup_ThrowsForAMissingAirportTable_NamingThePathAndRefreshCommand()
    {
        FileNotFoundException forError = Assert.Throws<FileNotFoundException>(() => RealStandTypes.For("KOAK", "A1"));
        Assert.Contains("KOAK.json", forError.Message);
        Assert.Contains("run-aeroapi-stand-types.ps1", forError.Message);

        FileNotFoundException mostCommonError = Assert.Throws<FileNotFoundException>(() => RealStandTypes.MostCommon("KOAK", "A1"));
        Assert.Contains("KOAK.json", mostCommonError.Message);
    }

    /// <summary>Guards the table's own ordering: the builder owns it and the helper no longer re-sorts.</summary>
    [Fact]
    public void TableRows_AreSortedByCountDescendingThenTypeName()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(StandTypesPath));

        foreach (JsonProperty gate in document.RootElement.GetProperty("gates").EnumerateObject())
        {
            List<(string Type, int Count)> row = [.. gate.Value.EnumerateObject().Select(p => (p.Name, p.Value.GetInt32()))];
            List<(string Type, int Count)> sorted =
            [
                .. row.OrderByDescending(entry => entry.Count).ThenBy(entry => entry.Type, StringComparer.Ordinal),
            ];
            string rendered = string.Join(", ", row.Select(entry => $"{entry.Type}={entry.Count}"));
            Assert.True(row.SequenceEqual(sorted), $"gate {gate.Name} is not sorted by count descending then type name: {rendered}");
        }
    }

    /// <summary>
    /// Data-health check against the real KSFO layout: most table gates must name a parking node the layout knows, and
    /// the test prints the gates the layout lacks and the A–G parking nodes with no table entry so drift is visible.
    /// </summary>
    [Fact]
    public void TableGates_MostlyMatchTheKsfoLayoutParkingNames()
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        if (layout is null)
        {
            return;
        }

        List<string> parkingNames = [.. layout.Nodes.Values.Where(n => (n.Type == GroundNodeType.Parking)).Select(n => n.Name).OfType<string>()];
        HashSet<string> layoutNames = new(parkingNames, StringComparer.OrdinalIgnoreCase);
        List<string> gates = ReadTableGateNames();
        HashSet<string> gateNames = new(gates, StringComparer.OrdinalIgnoreCase);

        List<string> unmatchedGates = [.. gates.Where(g => !layoutNames.Contains(g)).Order(StringComparer.Ordinal)];
        List<string> untabledParking =
        [
            .. parkingNames
                .Where(n => (n.Length > 0) && (char.ToUpperInvariant(n[0]) is 'A' or 'B' or 'C' or 'D' or 'E' or 'F' or 'G'))
                .Where(n => !gateNames.Contains(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal),
        ];

        output.WriteLine($"table gates with no KSFO parking node: {string.Join(", ", unmatchedGates)}");
        output.WriteLine($"A-G KSFO parking nodes with no table entry: {string.Join(", ", untabledParking)}");

        int matched = gates.Count - unmatchedGates.Count;
        double matchedShare = (double)matched / gates.Count;
        string message =
            $"{matched} of {gates.Count} table gates ({matchedShare:P0}) match a KSFO parking node name; expected at least 80%. "
            + $"Unmatched: {string.Join(", ", unmatchedGates)}";
        Assert.True(matchedShare >= 0.80, message);
    }

    private static List<string> ReadTableGateNames()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(StandTypesPath));
        return [.. document.RootElement.GetProperty("gates").EnumerateObject().Select(p => p.Name)];
    }
}

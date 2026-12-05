using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="ApproachCommandHandler.ExtractMapAltitude"/> reads the MAP leg's published altitude as a minimum only
/// when the MAP is a named fix. A runway-fix MAP leg carries the threshold crossing height on the ARINC 424 record
/// (KSFO ILS 28L's RW28L: threshold elevation plus threshold crossing height = 65 ft), not a DA or MDA, which CIFP
/// does not publish for any approach type. Real committed CIFP. The 65 ft assertion on KSFO I28L is the real pin: the
/// sweep would pass on an extractor that returned null for every approach.
/// </summary>
public class ApproachMapAltitudeTests
{
    public ApproachMapAltitudeTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ExtractMapAltitude_KsfoIls28L_RunwayFixMap_ReturnsNull()
    {
        CifpApproachProcedure procedure = CifpParser
            .ParseApproaches(TestVnasData.GetCifpPath()!, "KSFO")
            .Single(p => p.ApproachId.Equals("I28L", StringComparison.Ordinal));
        CifpLeg mapLeg = Assert.Single(procedure.CommonLegs, leg => (leg.FixRole == CifpFixRole.MAP) && (leg.Altitude is not null));
        Assert.StartsWith("RW", mapLeg.FixIdentifier);
        Assert.Equal(65, mapLeg.Altitude!.Altitude1Ft);

        Assert.Null(ApproachCommandHandler.ExtractMapAltitude(procedure));
    }

    [Fact]
    public void ExtractMapAltitude_EveryCifpApproach_RunwayFixMapIsNullAndNamedFixMapKeepsItsAltitude()
    {
        string cifpPath = TestVnasData.GetCifpPath()!;
        List<string> runwayFixMaps = [];
        List<string> namedFixMaps = [];

        foreach (string airport in ApproachAirports(cifpPath))
        {
            foreach (CifpApproachProcedure procedure in CifpParser.ParseApproaches(cifpPath, airport))
            {
                CifpLeg? mapLeg = procedure.CommonLegs.FirstOrDefault(leg => (leg.FixRole == CifpFixRole.MAP) && (leg.Altitude is not null));
                if (mapLeg is null)
                {
                    continue;
                }

                string label = $"{procedure.Airport} {procedure.ApproachId} ({mapLeg.FixIdentifier})";
                int? extracted = ApproachCommandHandler.ExtractMapAltitude(procedure);
                if (mapLeg.FixIdentifier.StartsWith("RW", StringComparison.Ordinal))
                {
                    runwayFixMaps.Add(label);
                    Assert.Null(extracted);
                }
                else
                {
                    namedFixMaps.Add(label);
                    Assert.Equal(mapLeg.Altitude!.Altitude1Ft, extracted);
                }
            }
        }

        Assert.NotEmpty(runwayFixMaps);
        Assert.NotEmpty(namedFixMaps);
    }

    /// <summary>Every airport in the CIFP that carries approach (subsection F) records, in one pass over the file.</summary>
    private static List<string> ApproachAirports(string cifpPath)
    {
        var airports = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string line in File.ReadLines(cifpPath))
        {
            if ((line.Length >= 13) && CifpAirportIndex.IsAirportRecord(line) && (line[12] == 'F'))
            {
                airports.Add(line[6..10].Trim());
            }
        }

        return [.. airports];
    }
}

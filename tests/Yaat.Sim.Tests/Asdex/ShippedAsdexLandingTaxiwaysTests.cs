using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Asdex;

/// <summary>
/// Every shipped airport sidecar's <c>asdexLandingTaxiways</c> names only taxiways the airport's committed layout carries: a
/// name the layout has no taxiway for would silently mute the taxiway-landing alert, with nothing to show for the mis-spelling.
/// </summary>
public class ShippedAsdexLandingTaxiwaysTests
{
    public ShippedAsdexLandingTaxiwaysTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// Each sidecar carrying an <c>asdexLandingTaxiways</c> list has the airport's committed layout fixture under
    /// <c>tests/Yaat.Sim.Tests/TestData</c>, and every name the list carries is one of that layout's taxiways. No shipped
    /// sidecar declares the list today, so the check runs over no lists and passes.
    /// </summary>
    [Fact]
    public void EveryShippedList_NamesTaxiwaysItsLayoutCarries()
    {
        string artccs = Path.Combine(TickRecorder.FindRepoRoot(), "src", "Yaat.Sim", "Data", "ARTCCs");
        var layouts = new TestAirportGroundData();
        var problems = new List<string>();

        foreach (AirportSidecar sidecar in AirportSidecarLoader.LoadAll(artccs).Airports)
        {
            if (sidecar.AsdexLandingTaxiways is not { } names)
            {
                continue;
            }

            string fixture = $"{NavigationDatabase.NormalizeAirport(sidecar.AirportId).ToLowerInvariant()}.geojson";
            if (layouts.GetLayout(sidecar.AirportId) is not { } layout)
            {
                problems.Add(
                    $"{sidecar.AirportId} ({sidecar.SourceFile}) lists asdexLandingTaxiways, but "
                        + $"tests/Yaat.Sim.Tests/TestData/{fixture} is missing; add the airport's layout fixture "
                        + "(python tools/refresh-test-layouts.py)"
                );
                continue;
            }

            IReadOnlyList<string> unknown = AsdexConfiguredTaxiways.UnknownNames(SimulationEngine.BuildAsdexTaxiwaySegments(layout), names);
            if (unknown.Count > 0)
            {
                problems.Add(
                    $"{sidecar.AirportId} ({sidecar.SourceFile}) lists asdexLandingTaxiways "
                        + $"{string.Join(", ", unknown)}, which no taxiway of its layout carries"
                );
            }
        }

        Assert.Empty(problems);
    }
}

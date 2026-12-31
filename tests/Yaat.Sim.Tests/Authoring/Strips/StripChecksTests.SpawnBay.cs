using Xunit;
using Yaat.Sim.Authoring;
using Yaat.Sim.Authoring.Strips;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;

namespace Yaat.Sim.Tests.Authoring.Strips;

public partial class StripChecksTests
{
    [Fact]
    public void Departure_StaleSpawnBay_WarnsThatItIsUnavailable()
    {
        if (_zoa is null)
        {
            return;
        }

        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        StoreStaleBay(scenario, aircraft);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal((ScenarioEditIssueSeverity.Warning, ScenarioEditFields.StripSpawnBay), (issue.Severity, issue.Field));
        Assert.Equal(StripChecks.SpawnBayUnavailableText(null, "OAK_TWR"), issue.Message);
    }

    [Fact]
    public void Departure_SpawnBayOutsideThePositionsReach_WarnsNamingTheBay()
    {
        if (_zoa is null)
        {
            return;
        }

        FacilityConfig far = FacilitiesOf(_zoa.Facility).Single(f => f.Id == "FAT");
        StripBayConfig bay = far.FlightStripsConfiguration!.StripBays[0];
        (Scenario scenario, ScenarioAircraft aircraft) = WithSteps(OnGroundAt("OAK"));
        StoreBay(scenario, aircraft, far.Id, bay.Id);

        ScenarioEditIssue issue = Assert.Single(Check(scenario, aircraft, "OAK_TWR", "TWR"));

        Assert.Equal(ScenarioEditFields.StripSpawnBay, issue.Field);
        Assert.Equal(StripChecks.SpawnBayUnavailableText(bay.Name, "OAK_TWR"), issue.Message);
        Assert.Contains(bay.Name, issue.Message, StringComparison.Ordinal);
    }

    private static IEnumerable<FacilityConfig> FacilitiesOf(FacilityConfig facility) =>
        facility.ChildFacilities.SelectMany(FacilitiesOf).Prepend(facility);
}

using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Recording: C1-ZOA-05, Area South sequencing, student on OAK_16_CTR. The session gave its aircraft 0001, 0002, 0003 … in load
/// order although ZOA's ERAM configuration lists beacon code banks. The recording keeps those codes; a new session on the
/// same scenario takes them from the banks.
/// </summary>
public class Yaat4747BeaconBankBundleTests
{
    private const string RecordingPath = "TestData/yaat4747-zoa-beacon-codes-recording.yaat-bug-report-bundle.zip";

    private static SimulationEngine NewEngine() =>
        new(RecordingGroundData.VersionPinned(RecordingPath, "the codes the recorded session gave at load"), PushPlanStore.CreateShipped());

    private static List<AircraftState> LoadedAircraft(SimulationEngine engine) =>
        [.. engine.World.GetSnapshot(), .. engine.Scenario!.DelayedQueue.Select(d => d.Aircraft.State)];

    private static bool InBanks(EramFacilityConfig eram, string category, uint code) =>
        eram.BeaconCodeBanks.Any(b => (b.Category == category) && (code >= b.Start) && (code <= b.End));

    [Fact]
    public void Recording_ReplayedFromZero_KeepsTheCodesItHad()
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive archive = RecordingLoader.OpenArchive(RecordingPath)!;
        SimulationEngine engine = NewEngine();

        engine.Replay(archive.ToBaseSessionRecording(), 0);

        List<AircraftState> aircraft = LoadedAircraft(engine);
        Assert.Equal(1u, aircraft.Single(a => a.Callsign == "FJO648").Transponder.AssignedCode);
        Assert.Equal(2u, aircraft.Single(a => a.Callsign == "SWA2236").Transponder.AssignedCode);
    }

    [Fact]
    public void Scenario_LoadedFresh_TakesEveryCodeFromZoasBanks()
    {
        TestVnasData.EnsureInitialized();
        using RecordingArchive archive = RecordingLoader.OpenArchive(RecordingPath)!;
        SessionRecording recording = archive.ToBaseSessionRecording();
        // The recording's own copy of the config was written by a build that did not read ERAM beacon code banks, so it has none.
        ArtccConfigRoot config = TestArtccConfig.LoadZoa()!;
        TrackOwner student = recording.StudentPositionState!.Position!;
        Assert.Equal(("OAK_16_CTR", "ZOA"), (student.Callsign, student.FacilityId));
        SimulationEngine engine = NewEngine();

        engine.LoadScenario(
            recording.ScenarioJson,
            recording.RngSeed,
            recording.SessionStartUtc!.Value,
            scenario =>
            {
                scenario.ArtccConfig = config;
                scenario.StudentPosition = student;
                scenario.BeaconAllocation = BeaconAllocation.Banked;
            }
        );

        List<AircraftState> filed = [.. LoadedAircraft(engine).Where(a => a.FlightPlan.HasFlightPlan)];
        EramFacilityConfig eram = config.Facility.EramConfiguration!;
        List<string> airports = AirportsOf(config.Facility);
        ILookup<bool, AircraftState> byInternal = filed.ToLookup(a =>
            airports.Any(id => NavigationDatabase.AirportIdsMatch(id, a.FlightPlan.Destination))
        );
        Assert.NotEmpty(byInternal[true]);
        Assert.NotEmpty(byInternal[false]);
        Assert.All(byInternal[true], a => Assert.True(InBanks(eram, "Internal", a.Transponder.AssignedCode), a.Callsign));
        Assert.All(byInternal[false], a => Assert.True(InBanks(eram, "External", a.Transponder.AssignedCode), a.Callsign));
        Assert.Distinct(filed.Select(a => a.Transponder.AssignedCode));
        Assert.All(filed, a => Assert.True(a.Transponder.AssignedCode >= 100, a.Callsign));
    }

    private static List<string> AirportsOf(FacilityConfig facility) =>
        [facility.Id, .. facility.StarsConfiguration?.InternalAirports ?? [], .. facility.ChildFacilities.SelectMany(AirportsOf)];
}

using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3787: <c>TAXI … @2*</c> at OAK was refused with "No free stand matching 2* at this airport" although five of its
/// <c>2*</c> stands were empty. The stands admitted were compared in raw feet against <see cref="StandFit"/>'s spacing
/// estimate, which rejects stands a B737 (117.4 ft) uses; the pool now compares design groups instead.
/// </summary>
public class Yaat3787OakStandPrefixFitTests
{
    private readonly ITestOutputHelper _output;
    private const string RecordingPath = "TestData/yaat3785-oak-s1-oak7-eval-prep-recording.yaat-bug-report-bundle.zip";

    private const string Callsign = "SWA7501";

    /// <summary>The recorded moment the clearance was issued, seconds into the session.</summary>
    private const int SnapshotTime = 2161;

    private const string Command = "TAXI W V T TC @2*";

    /// <summary>The OAK <c>2*</c> stands empty at t=2161 whose span estimate falls short of the B737's wingspan.</summary>
    private static readonly string[] EmptyTwoStands = ["21", "23", "26", "27", "29"];

    /// <summary>The OAK <c>2*</c> stands other aircraft held at t=2161.</summary>
    private static readonly string[] HeldTwoStands = ["20", "24", "25"];

    public Yaat3787OakStandPrefixFitTests(ITestOutputHelper output)
    {
        _output = output;

        // Pin singletons before any [Fact] body runs (parallel-class race guard).
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void RecordedWildcardTaxiToTwoStar_PicksAnEmptyTwoStand()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            _output.WriteLine($"missing fixture {RecordingPath} — skipping");
            return;
        }

        using (archive)
        {
            TimedSnapshot? snapshot = archive.ReadSnapshotAt(SnapshotTime);
            if (snapshot is null)
            {
                _output.WriteLine($"no snapshot near t={SnapshotTime} — skipping");
                return;
            }

            var engine = new SimulationEngine(
                RecordingGroundData.Evergreen("OAK's 2* stands and their spacing must keep taking a B737 on today's layout"),
                PushPlanStore.CreateShipped()
            );
            engine.Replay(archive.ToBaseSessionRecording(), 0);
            engine.RestoreFromSnapshot(snapshot.State);

            HashSet<string> taken = ArrivalParkingPicker.TakenSpots([.. engine.World.GetSnapshot()], Callsign);
            _output.WriteLine($"taken 2* stands: {string.Join(" ", taken.Order(StringComparer.Ordinal))}");
            Assert.All(HeldTwoStands, s => Assert.Contains(s, taken));
            Assert.All(EmptyTwoStands, s => Assert.DoesNotContain(s, taken));

            CommandResult result = engine.SendCommand(Callsign, Command);
            _output.WriteLine($"{Command}: success={result.Success} | {result.Message}");
            Assert.True(result.Success, result.Message);

            AircraftState aircraft = Assert.IsType<AircraftState>(engine.World.FindAircraft(Callsign));
            string? picked = aircraft.Ground.AssignedTaxiRoute?.DestinationParking;
            _output.WriteLine($"picked stand: {picked}");
            Assert.Contains(picked, EmptyTwoStands);
        }
    }
}

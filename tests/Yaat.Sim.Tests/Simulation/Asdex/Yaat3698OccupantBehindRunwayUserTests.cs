using Xunit;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.Asdex;

/// <summary>
/// YAAT-3698 (GitHub #1440): at t=1108 of S2-SFO-3 "High Intensity", QXE5921 was taking off on SFO 1L, about 3,000 ft
/// down the runway at 130+ kt and still below 200 ft, when SKW5989, cleared to line up and wait on 1L behind it, entered
/// the 1L footprint at the threshold. YAAT raised "RWY 1L / QXE5921, SKW5989 / RWY OCCUPIED": the detector pairs a runway
/// user with every aircraft occupying the footprint, ahead of it or behind it. Safety logic predicts the path of the
/// landing or departing aircraft (P/CG SAFETY LOGIC SYSTEM) and alerts when that path conflicts with an occupant (NTSB
/// A-00-66: "predicted to conflict with another aircraft occupying the runway"); an aircraft behind a departure that is
/// moving away is not in its path, and lining up behind a departure is the routine LUAW of 7110.65 3-9-4.a. Every
/// RWY OCCUPIED measured on vNAS (yaat-server docs/plans/asdex-probe-sfo) had the occupant ahead of the runway user.
/// </summary>
public sealed class Yaat3698OccupantBehindRunwayUserTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/yaat3698-sfo-1l-lineup-behind-departure-recording.yaat-bug-report-bundle.zip";
    private const string Sfo = "SFO";
    private const string Departure = "QXE5921";
    private const string Occupant = "SKW5989";

    /// <summary>
    /// The recorded session, replayed from t=1080 through SKW5989 lining up on 1L behind the departing QXE5921, raises no
    /// RWY OCCUPIED for the pair on any second; the replay must still show SKW5989 on the 1L centreline area behind
    /// QXE5921 while QXE5921 is a runway user, or it no longer reproduces the report.
    /// </summary>
    [Fact]
    public void RecordedLineUpBehindTheDepartingAircraft_RaisesNoOccupiedRunway()
    {
        TestVnasData.EnsureInitialized();
        if (RecordingLoader.OpenArchive(RecordingPath) is not { } archive)
        {
            output.WriteLine($"Skipped: {RecordingPath} is not present");
            return;
        }

        using (archive)
        {
            TimedSnapshot snapshot = archive.ReadSnapshotAt(1080) ?? throw new InvalidOperationException("no snapshot at or before t=1080");
            var groundData = RecordingGroundData.VersionPinned(
                RecordingPath,
                "SKW5989's line-up path onto 1L and the 1L footprint are replayed as the archive bundles them"
            );
            var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            engine.RestoreFromSnapshot(snapshot.State);
            engine.ArmReplay(recording.Actions);

            var axis = new AsdexRunwayAxis(End("1L"));
            var raisedAt = new List<string>();
            bool sawBehind = false;
            for (int t = (int)snapshot.ElapsedSeconds + 1; t <= 1125; t++)
            {
                engine.ReplayOneSecond();
                sawBehind |= OccupantBehindTheDepartureWhileAUser(engine, axis, t);
                raisedAt.AddRange(OccupiedPairAlerts(engine).Select(alert => $"t={t}: {alert.Id} {string.Join(" / ", alert.MessageLines)}"));
            }

            foreach (string line in raisedAt)
            {
                output.WriteLine(line);
            }

            Assert.True(
                sawBehind,
                $"{Occupant} never sat on 1L behind {Departure} while it was a runway user; the replay no longer reproduces the report"
            );
            Assert.Empty(raisedAt);
        }
    }

    /// <summary>
    /// Logs the pair's geometry along <paramref name="axis"/> at second <paramref name="t"/>; true when the departure is a
    /// runway user and the occupant sits within 100 ft of the centreline behind it in its direction of travel.
    /// </summary>
    private bool OccupantBehindTheDepartureWhileAUser(SimulationEngine engine, AsdexRunwayAxis axis, int t)
    {
        AircraftState departure = Find(engine, Departure, t);
        AircraftState occupant = Find(engine, Occupant, t);
        double runwayElevationFt = (axis.Runway.Elevation1Ft + axis.Runway.Elevation2Ft) / 2;
        int direction = (Math.Cos((departure.TrueTrack.Degrees - axis.BearingDeg) * Math.PI / 180.0) >= 0) ? 1 : -1;
        double depAlong = axis.Along(departure.Position);
        double occAlong = axis.Along(occupant.Position);
        double occLateral = axis.Lateral(occupant.Position);
        double depHeight = departure.Altitude - runwayElevationFt;
        bool departureIsUser =
            (departure.GroundSpeed >= AsdexRunwayUsers.DepartureRollingSpeedKts) && (depHeight < AsdexRunwayUsers.OverRunwayCeilingFt);
        bool occupantBehind = (Math.Abs(occLateral) <= 100) && (((occAlong - depAlong) * direction) < 0);
        output.WriteLine(
            $"t={t} {Departure} along={depAlong:F0} ft dir={direction} gs={departure.GroundSpeed:F0} kt h={depHeight:F0} ft "
                + $"phase={departure.Phases?.CurrentPhase?.Name} | {Occupant} along={occAlong:F0} lat={occLateral:F0} ft "
                + $"gs={occupant.GroundSpeed:F0} kt phase={occupant.Phases?.CurrentPhase?.Name}"
        );
        return departureIsUser && occupantBehind;
    }

    /// <summary>The standing RWY OCCUPIED alerts at SFO that pair the departure with the occupant.</summary>
    private static IEnumerable<AsdexSafetyAlert> OccupiedPairAlerts(SimulationEngine engine) =>
        engine
            .Scenario!.ActiveAsdexAlerts.GetValueOrDefault(Sfo, SimScenarioState.NoAsdexAlerts)
            .Values.Where(alert =>
                (alert.Kind == AsdexAlertKind.OccupiedRunway) && alert.Callsigns.Contains(Departure) && alert.Callsigns.Contains(Occupant)
            );

    private static AircraftState Find(SimulationEngine engine, string callsign, int t) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is gone at t={t}");

    private static RunwayInfo End(string end) =>
        NavigationDatabase.Instance.GetRunway(Sfo, end)
        ?? NavigationDatabase.Instance.GetRunway("K" + Sfo, end)
        ?? throw new InvalidOperationException($"{Sfo} {end} is not in navdata");
}

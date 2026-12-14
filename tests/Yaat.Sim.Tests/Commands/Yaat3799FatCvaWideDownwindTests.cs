using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3799 (GitHub 1454): N621RT, about 3.5 nm right of the KFAT 29R final and half a mile past abeam its threshold on a
/// wide right downwind at 3,000 ft, is cleared for the visual at t=1920. It flew back west to a lead-in point 1.5 nm up the
/// downwind before joining; under the owner-approved CVA pattern-entry rule (case A) it continues its own downwind,
/// descends from the clearance and turns base about 2.5 nm out. Restored from the owner's bundle.
/// </summary>
public sealed class Yaat3799FatCvaWideDownwindTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1454-fat-cva-29r-downwind-backtrack-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "N621RT";

    /// <summary>The true heading the aircraft flies when cleared.</summary>
    private const double ClearedHeadingDeg = 132.0;

    /// <summary>How far the heading may swing off the cleared heading before base (no backtrack to the west).</summary>
    private const double MaxSwingBeforeBaseDeg = 60.0;

    private const int GuardSeconds = 600;

    /// <summary>Seconds after the clearance by which case A has descended from it.</summary>
    private const int DescentCheckSeconds = 60;

    /// <summary>The least descent (ft) from the clearance altitude by <see cref="DescentCheckSeconds"/>.</summary>
    private const double MinDescentFt = 200.0;

    [Fact]
    public void CvaFromTheWideDownwind_ContinuesTheDownwind_TurnsBaseInsideThreeMiles_AndLands()
    {
        if (Restore(1915) is not { } session)
        {
            return;
        }

        using RecordingArchive archive = session.Archive;
        session.StepTo(1919);
        session.SendInPlace("CVA");
        double clearedAltitudeFt = session.Aircraft().Altitude;
        double? altitudeAtCheckFt = null;

        RunwayInfo rwy = NavigationDatabase.Instance.GetRunway("FAT", "29R") ?? throw new InvalidOperationException("KFAT 29R missing");
        var threshold = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude);
        double? baseAtNm = null;
        bool landed = false;
        for (int t = 0; (t < GuardSeconds) && !landed; t++)
        {
            session.Tick();
            AircraftState ac = session.Aircraft();
            Phase? current = ac.Phases?.CurrentPhase;
            if ((baseAtNm is null) && (current is BasePhase))
            {
                baseAtNm = GeoMath.AlongTrackDistanceNm(ac.Position, threshold, rwy.TrueHeading.ToReciprocal());
                output.WriteLine($"base at t+{t}s, {baseAtNm:F2} nm out");
            }

            if (baseAtNm is null)
            {
                double swing = GeoMath.AbsBearingDifference(ac.TrueHeading.Degrees, ClearedHeadingDeg);
                Assert.True(swing <= MaxSwingBeforeBaseDeg, $"heading {ac.TrueHeading.Degrees:F0} at t+{t}s, {swing:F0} off {ClearedHeadingDeg}");
            }

            if (t + 1 == DescentCheckSeconds)
            {
                altitudeAtCheckFt = ac.Altitude;
            }

            landed = current is LandingPhase;
        }

        session.Describe("end");
        Assert.NotNull(altitudeAtCheckFt);
        Assert.True(
            altitudeAtCheckFt.Value <= clearedAltitudeFt - MinDescentFt,
            $"at {altitudeAtCheckFt:F0} ft {DescentCheckSeconds} s after the clearance at {clearedAltitudeFt:F0} ft"
        );
        Assert.NotNull(baseAtNm);
        Assert.InRange(baseAtNm.Value, 2.0, 3.0);
        Assert.True(landed, $"never reached the landing within {GuardSeconds} s");
        Assert.Equal("29R", session.Aircraft().Phases?.AssignedRunway?.Designator);
    }

    /// <summary>The latest snapshot at or before <paramref name="seconds"/> with the replay driver armed behind it.</summary>
    private Session? Restore(double seconds)
    {
        TestVnasData.EnsureInitialized();
        if (RecordingLoader.OpenArchive(RecordingPath) is not { } archive)
        {
            output.WriteLine($"Skipped: {RecordingPath} is not present");
            return null;
        }

        if (archive.ReadSnapshotAt(seconds) is not { } snapshot)
        {
            archive.Dispose();
            output.WriteLine($"Skipped: no snapshot at or before t={seconds}");
            return null;
        }

        var groundData = RecordingGroundData.VersionPinned(
            RecordingPath,
            "the recorded KFAT state is replayed on the airport as the archive bundles it"
        );
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        SessionRecording recording = archive.ToBaseSessionRecording();
        engine.Replay(recording, 0);
        engine.RestoreFromSnapshot(snapshot.State);
        engine.ArmReplay(recording.Actions);

        var session = new Session(engine, archive, snapshot.ElapsedSeconds, output);
        session.Describe("restored");
        return session;
    }

    private sealed class Session(SimulationEngine engine, RecordingArchive archive, double startedSeconds, ITestOutputHelper output)
    {
        private double _now = startedSeconds;

        public RecordingArchive Archive { get; } = archive;

        public AircraftState Aircraft() => engine.FindAircraft(Callsign) ?? throw new InvalidOperationException($"{Callsign} is not in the world");

        /// <summary>Replays the recorded actions up to <paramref name="seconds"/>.</summary>
        public void StepTo(int seconds)
        {
            while (_now < seconds)
            {
                engine.ReplayOneSecond();
                _now++;
            }
        }

        /// <summary>One bare second: physics and phases, no recorded actions (the recorded CVA is replaced by ours).</summary>
        public void Tick()
        {
            engine.TickOneSecond();
            _now++;
        }

        /// <summary>Sends <paramref name="command"/> and asserts it was cleared: accepted, read back as "Cleared …".</summary>
        public void SendInPlace(string command)
        {
            CommandResult result = engine.SendCommand(Callsign, command);
            output.WriteLine($"{command} -> success={result.Success} message={result.Message}");
            Assert.True(result.Success, result.Message);
            Assert.StartsWith("Cleared", result.Message ?? "", StringComparison.Ordinal);
            Describe($"after {command}");
        }

        public void Describe(string label)
        {
            AircraftState aircraft = Aircraft();
            string phases = aircraft.Phases is { } pl
                ? string.Join(">", pl.Phases.Select(p => ReferenceEquals(p, pl.CurrentPhase) ? $"[{p.Name}]" : p.Name))
                : "none";
            string route = string.Join(",", aircraft.Targets.NavigationRoute.Select(n => n.Name));
            output.WriteLine(
                $"{label} t={_now:F0} {aircraft.Callsign}: phases={phases} route=[{route}] "
                    + $"alt={aircraft.Altitude:F0} hdg={aircraft.TrueHeading.Degrees:F1} pos={aircraft.Position.Lat:F4},{aircraft.Position.Lon:F4}"
            );
        }
    }
}

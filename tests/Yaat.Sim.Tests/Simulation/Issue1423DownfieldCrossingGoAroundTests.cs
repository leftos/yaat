using Microsoft.Extensions.Logging;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// GitHub #1423 (YAAT-3335): an S2-SFO-3 session with the occupied-runway go-around on. DAL159, cleared to land 28L, went
/// around at t=339 for EIN252 crossing 28L at T 7,400 ft down at 16 kt, and SKW859 at t=227 for UAL880 on the same T to B
/// crossing. Each crosser's route stops at the hold-short of B with part of it inside 28L's far hold marking, which classified the
/// moving crosser a fouler and refused it with no projection. The owner's ruling: a crossing is judged by what the arriving pilot
/// sees, the runway pavement and its edge, with its motion projected to the arrival's threshold crossing; an occupant with every
/// part past the edge is clear whether or not it stops short of its hold line. Both crossers come to rest past the edge well before
/// the threshold, so neither arrival goes around. The control holds EIN252 on the centreline,
/// where the go-around must still fire.
///
/// Hybrid replay (docs/e2e-tdd-issue-debugging.md §5b, §5c): restore the recorded snapshot before the go-around, replay the recorded
/// actions to just before the trigger, then tick physics and phases alone, so the instructor's own correction (CLANDF DAL159 at
/// t=344) is never applied.
/// </summary>
public class Issue1423DownfieldCrossingGoAroundTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/issue1423-sfo-downfield-crossing-goaround-recording.yaat-bug-report-bundle.zip";

    /// <summary>
    /// The second the arrival first entered <see cref="GoAroundPhase"/>, the second it first entered <see cref="LandingPhase"/>, and,
    /// with a HOLD sent, where the held aircraft is when the watch ends (<see cref="LeaderRest"/>).
    /// </summary>
    private sealed record Outcome(int? GoAroundAt, int? LandedAt, LeaderRest? Leader);

    /// <summary>
    /// The held aircraft at the end of the watch: its gear's offset (ft) from 28R's centreline, its ground speed (kt), and the
    /// offset (ft) from that centreline of the runway hold-short node nearest it (the bar on its exit), and whether a part of it is
    /// over 28R's strict paved half-width (<see cref="RunwayOccupancy.AnyPartOverStrictPavement"/>).
    /// </summary>
    private sealed record LeaderRest(double OffCentrelineFt, double GroundSpeedKts, double BarOffCentrelineFt, bool PartOverStrictPavement);

    /// <summary>
    /// Restores at <paramref name="restoreAt"/>, replays through <paramref name="replayUntil"/>, then ticks through
    /// <paramref name="endAt"/>, watching <paramref name="arrival"/>; with <paramref name="hold"/>, sends HOLD to that aircraft at
    /// that second. Null when the fixture or the snapshot is unavailable (silent skip).
    /// </summary>
    private Outcome? Observe(string arrival, int restoreAt, int replayUntil, int endAt, (string Callsign, int At)? hold)
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if (archive is null)
        {
            return null;
        }

        using (archive)
        {
            if (RestoreAt(archive, restoreAt) is not { } engine)
            {
                return null;
            }

            int? goAroundAt = null;
            for (int t = restoreAt + 1; t <= endAt; t++)
            {
                StepOneSecond(engine, t, replayUntil, hold);

                Phase? phase = engine.FindAircraft(arrival)?.Phases?.CurrentPhase;
                if ((phase is GoAroundPhase) && (goAroundAt is null))
                {
                    goAroundAt = t;
                    output.WriteLine($"t={t}: {arrival} went around");
                }

                if (phase is LandingPhase)
                {
                    output.WriteLine($"t={t}: {arrival} landing");
                    return new Outcome(goAroundAt, t, RestOf(engine, hold));
                }
            }

            return new Outcome(goAroundAt, null, RestOf(engine, hold));
        }
    }

    /// <summary>Where the aircraft <paramref name="hold"/> names is now (<see cref="LeaderRest"/>); null without a HOLD.</summary>
    private LeaderRest? RestOf(SimulationEngine engine, (string Callsign, int At)? hold)
    {
        if (hold is not { } h)
        {
            return null;
        }

        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(h.Callsign));
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(
            RecordingGroundData.Evergreen("the held leader's exit bar on today's SFO").GetLayout("SFO")
        );
        GroundNode bar = Assert.IsType<GroundNode>(
            layout.Nodes.Values.Where(n => n.Type == GroundNodeType.RunwayHoldShort).MinBy(n => GeoMath.DistanceNm(n.Position, aircraft.Position))
        );
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        bool overPavement = RunwayOccupancy.AnyPartOverStrictPavement(
            AircraftBody.Of(aircraft.AircraftType),
            AircraftBody.AllParts,
            (aircraft.Position, aircraft.TrueHeading.Degrees),
            runway
        );
        var rest = new LeaderRest(Off28RCentrelineFt(aircraft.Position), aircraft.GroundSpeed, Off28RCentrelineFt(bar.Position), overPavement);
        output.WriteLine($"{h.Callsign} at the end: {rest}; nearest hold-short node {bar.Id}");
        return rest;
    }

    /// <summary>The distance (ft) of <paramref name="position"/> from SFO 28R's centreline.</summary>
    private static double Off28RCentrelineFt(LatLon position)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, threshold, runway.TrueHeading)) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// The engine at <paramref name="restoreAt"/>: the archive's base session replayed and its snapshot restored. Null when the
    /// archive holds no snapshot there.
    /// </summary>
    private SimulationEngine? RestoreAt(RecordingArchive archive, int restoreAt)
    {
        SimLogBuilder.CreateForTest(output).EnableCategory("OccupiedRunwayGoAround", LogLevel.Debug).InitializeSimLog();
        var engine = new SimulationEngine(
            RecordingGroundData.Evergreen("a crossing that comes to rest past the runway edge must not send the arrival around"),
            PushPlanStore.CreateShipped()
        );
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        if (archive.ReadSnapshotAt(restoreAt) is not { } snapshot)
        {
            return null;
        }

        engine.RestoreFromSnapshot(snapshot.State);
        Assert.True(engine.Scenario!.AutoGoArounds.HasFlag(AutoGoAroundReasons.RunwayOccupied));
        return engine;
    }

    /// <summary>
    /// One second at <paramref name="t"/>: the recorded action while the replay runs, physics afterwards, and the optional HOLD at
    /// its own second.
    /// </summary>
    private void StepOneSecond(SimulationEngine engine, int t, int replayUntil, (string Callsign, int At)? hold)
    {
        if (t <= replayUntil)
        {
            engine.ReplayOneSecond();
        }
        else
        {
            engine.TickOneSecond();
        }

        if ((hold is { } h) && (t == h.At))
        {
            CommandResult result = engine.SendCommand(h.Callsign, "HOLD");
            output.WriteLine($"t={t}: HOLD {h.Callsign} -> {result.Success} {result.Message}");
        }
    }

    [Fact]
    public void ArrivalLandsWhenDownfieldCrosserComesToRestPastTheRunwayEdge()
    {
        // EIN252 passes 28L's far edge and rests at B with every part past it, short of the hold line; DAL159 crosses the threshold
        // at about t=367.
        Outcome? outcome = Observe("DAL159", restoreAt: 320, replayUntil: 343, endAt: 380, hold: null);
        if (outcome is null)
        {
            return;
        }

        Assert.True(outcome.GoAroundAt is null, $"DAL159 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void ArrivalStillGoesAroundWhenTheCrosserStopsOnTheRunway()
    {
        // HOLD at t=347 stops EIN252 about 3 ft from the 28L centreline, 19 s before DAL159's threshold.
        Outcome? outcome = Observe("DAL159", restoreAt: 320, replayUntil: 343, endAt: 380, hold: ("EIN252", 347));
        if (outcome is null)
        {
            return;
        }

        // The HOLD at t=347 is outright, so the go-around fires on the next tick; the 15 s commit path would not fire until about
        // t=351-352.
        Assert.InRange(outcome.GoAroundAt!.Value, 347, 349);
        Assert.Null(outcome.LandedAt);
    }

    [Fact]
    public void SecondArrivalLandsWhenTheFarSideCrosserComesToRestPastTheRunwayEdge()
    {
        // SKW859 went around at t=227 for UAL880, past the centreline on the same T to B crossing, which passes 28L's far edge and
        // rests at B with every part past it, short of the hold line; SKW859 crosses the threshold at about t=256.
        Outcome? outcome = Observe("SKW859", restoreAt: 200, replayUntil: 225, endAt: 280, hold: null);
        if (outcome is null)
        {
            return;
        }

        Assert.True(outcome.GoAroundAt is null, $"SKW859 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void QXE539LandsBehindTheLeaderRollingOutOnTheExit()
    {
        // YAAT-3340: QXE539 went around at about t=156 for UAL880, landed on 28R and still rolling out to its exit 30 s before
        // QXE539's threshold. A moving landed leader blocks only by its projection, so QXE539 watches it down to 100 ft above the runway.
        Outcome? outcome = Observe("QXE539", restoreAt: 130, replayUntil: 155, endAt: 195, hold: null);

        Assert.NotNull(outcome);
        Assert.True(outcome.GoAroundAt is null, $"QXE539 went around at t={outcome.GoAroundAt}");
        Assert.NotNull(outcome.LandedAt);
    }

    [Fact]
    public void QXE539StillGoesAroundWhenTheLeaderIsHeldOnTheRunway()
    {
        // HOLD at the last second UAL880's gear is under 60 ft from 28R's centreline as it turns off (about t=147) stops it on
        // 28R's pavement: a held leader blocks outright, so QXE539 goes around.
        int? holdAt = LastSecondUnderCentrelineOffset("UAL880", restoreAt: 130, replayUntil: 155, endAt: 195, LeaderHeldOnPavementFt);
        int holdSecond = Assert.NotNull(holdAt);
        Outcome? outcome = Observe("QXE539", restoreAt: 130, replayUntil: 155, endAt: 195, hold: ("UAL880", holdSecond));

        Assert.NotNull(outcome);
        Assert.NotNull(outcome.GoAroundAt);
        Assert.InRange(outcome.GoAroundAt.Value - holdSecond, GoAroundAfterHoldMinSeconds, GoAroundAfterHoldMaxSeconds);
        Assert.Null(outcome.LandedAt);
        LeaderRest leader = Assert.IsType<LeaderRest>(outcome.Leader);
        Assert.True(leader.GroundSpeedKts < 0.5, $"UAL880 is still rolling at {leader.GroundSpeedKts:F2} kt");
        Assert.True(
            leader.PartOverStrictPavement,
            $"UAL880 rests {leader.OffCentrelineFt:F0} ft off 28R's centreline with no part over its pavement"
        );
        Assert.True(
            leader.OffCentrelineFt < leader.BarOffCentrelineFt,
            $"UAL880 rests {leader.OffCentrelineFt:F0} ft off the centreline, past its exit bar at {leader.BarOffCentrelineFt:F0} ft"
        );
    }

    /// <summary>
    /// How many seconds after the HOLD QXE539 goes around (HOLD at about t=147, go-around at t=155-157 as measured).
    /// </summary>
    private const int GoAroundAfterHoldMinSeconds = 8;

    private const int GoAroundAfterHoldMaxSeconds = 10;

    /// <summary>How far (ft) off 28R's centreline the leader's gear may be when the HOLD stops it on 28R's pavement.</summary>
    private const double LeaderHeldOnPavementFt = 60.0;

    /// <summary>
    /// The last second, with no HOLD, at which <paramref name="callsign"/>'s gear is still under <paramref name="offsetFt"/> from
    /// SFO 28R's centreline before it first reaches it (its turn-off); null when it never does by <paramref name="endAt"/> or the
    /// fixture is unavailable.
    /// </summary>
    private int? LastSecondUnderCentrelineOffset(string callsign, int restoreAt, int replayUntil, int endAt, double offsetFt)
    {
        using RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        if ((archive is null) || (RestoreAt(archive, restoreAt) is not { } engine))
        {
            return null;
        }

        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        for (int t = restoreAt + 1; t <= endAt; t++)
        {
            StepOneSecond(engine, t, replayUntil, hold: null);
            AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(callsign));
            double offFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading)) * GeoMath.FeetPerNm;
            if (offFt >= offsetFt)
            {
                output.WriteLine($"t={t}: {callsign} {offFt:F0} ft off 28R's centreline; HOLD at t={t - 1}");
                return t - 1;
            }
        }

        return null;
    }
}

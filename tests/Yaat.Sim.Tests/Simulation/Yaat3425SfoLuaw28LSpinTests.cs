using System.Diagnostics.CodeAnalysis;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3425: AAL436 (B77W) "spins in place" when told LUAW holding short of KSFO 28L at taxiway F.
///
/// <para>
/// Recording: S2-SFO-3 High Intensity, ZOA. AAL436 holds short of 28L on F at t=2535 facing 34.0° true, about 7 ft
/// left of the F centreline and level with F node 296 (7.05 ft away, 87.5° right of the nose). LUAW at t=2618.
/// <see cref="LineUpGraphRoute.TryPlan"/> starts the route at the nearest node not behind the nose; node 296 is
/// abeam (its along-nose projection is +0.3 ft), so it qualifies, and because it is farther than the 5 ft
/// "standing on it" radius the route opens with a 7.05 ft virtual approach segment bearing 121.5°. The navigator
/// answers that 87.5° delta with an entry-alignment turn at the tight-turn pivot speed (1.86 kt), swinging the nose
/// right from 34° to 118.5°, then left again through 34° to 8° onto the 32.4° F edge: some 195° of rotation over
/// 21 s while the aircraft moves about 30 ft, before the real ~96° left turn onto 28L.
/// </para>
///
/// <para>
/// The bundle's snapshots end at t=2441 (the export stopped there; the action log runs to t=3270), so this restores
/// that snapshot and replays the recorded actions forward to just past the LUAW.
/// </para>
/// </summary>
[Collection("NavDbMutator")]
public class Yaat3425SfoLuaw28LSpinTests(ITestOutputHelper output)
{
    private const string RecordingPath = "TestData/yaat3425-sfo-28l-luaw-spin-recording.yaat-bug-report-bundle.zip";
    private const string Callsign = "AAL436";

    /// <summary>The last snapshot in the bundle.</summary>
    private const int RestoreSeconds = 2441;

    /// <summary>One second past the recorded LUAW at t=2618.</summary>
    private const int LuawReplaySeconds = 2619;

    /// <summary>AAL436's pose at the LUAW, read from the replay at full precision.</summary>
    private static readonly LatLon HoldShortPose = new(37.61081160619911, -122.3591881538776);

    private const double HoldShortHeadingDeg = 33.999167579103016;

    /// <summary>28L's true heading (deg), the line-up's target.</summary>
    private const double Runway28LHeadingDeg = 297.91;

    /// <summary>
    /// Right turn (deg) the line-up may make off the hold-short heading. The line-up onto 28L (297.9°) from 34° is a
    /// left turn, and the F edges ahead bear 32.4°, 26.7° and 27.7°, so any rightward swing is steering noise at most.
    /// </summary>
    private const double MaxRightSwingDeg = 10.0;

    /// <summary>
    /// Total heading change (deg, absolute, summed per second) the line-up may accumulate. The legitimate turn is
    /// 34° to 297.9° = 96° left, plus a few degrees of taxiway bends on F.
    /// </summary>
    private const double MaxTotalRotationDeg = 130.0;

    /// <summary>The general taxi tracking bound (ft): how far off a taxiway's centreline the aircraft may stop or track.</summary>
    private const double MaxCentrelineOffsetFt = 5.0;

    /// <summary>
    /// The graph route must open on a bearing the navigator flies without an entry-alignment turn: within
    /// <see cref="GroundNavigator.EntryAlignmentThresholdDeg"/> of the nose. Fails today: the first segment is the
    /// 7.05 ft virtual approach to abeam node 296, bearing 121.5° (87.5° off the nose).
    /// </summary>
    [Fact]
    public void Aal436Pose_HoldingShort28LAtF_RouteStartsAheadOfTheNose()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo? runway = TestVnasData.NavigationDb?.GetRunway("KSFO", "28L");
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        if ((runway is null) || (layout is null))
        {
            output.WriteLine("SKIP: KSFO 28L or the SFO layout not available");
            return;
        }

        LineUpArcFollowPlan? plan = LineUpGraphRoute.TryPlan(
            layout,
            HoldShortPose,
            new TrueHeading(HoldShortHeadingDeg),
            runway,
            AircraftCategory.Jet
        );
        Assert.NotNull(plan);

        for (int i = 0; i < plan.Route.Segments.Count; i++)
        {
            TaxiRouteSegment s = plan.Route.Segments[i];
            output.WriteLine(
                $"[segment {i}] {s.TaxiwayName} {s.FromNodeId}->{s.ToNodeId} len={s.Edge.DistanceNm * GeoMath.FeetPerNm:F2}ft "
                    + $"dep={s.Edge.DepartureBearing:F1}° arr={s.Edge.ArrivalBearing:F1}°"
            );
        }

        TaxiRouteSegment first = plan.Route.Segments[0];
        double deltaDeg = GeoMath.AbsBearingDifference(first.Edge.DepartureBearing, HoldShortHeadingDeg);
        Assert.True(
            deltaDeg <= GroundNavigator.EntryAlignmentThresholdDeg,
            $"first route segment {first.FromNodeId}->{first.ToNodeId} departs on {first.Edge.DepartureBearing:F1}°, {deltaDeg:F1}° off the "
                + $"nose ({HoldShortHeadingDeg:F1}°), over {first.Edge.DistanceNm * GeoMath.FeetPerNm:F2}ft — an abeam start node turns the "
                + "line-up into an entry-alignment pivot"
        );
    }

    /// <summary>
    /// Replayed from the recording: after the LUAW, AAL436 lines up onto 28L with one left turn, never swinging right
    /// off its hold-short heading. Fails today: it swings right to 118.5° (+84.5°) and back.
    /// </summary>
    [Fact]
    public void Aal436_LuawHoldingShortAtF_LinesUpWithoutSpinning()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        SimulationEngine? engine = BuildEngine();
        if ((archive is null) || (engine is null))
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            TimedSnapshot? snap = archive.ReadSnapshotAt(RestoreSeconds);
            Assert.NotNull(snap);
            engine.RestoreFromSnapshot(snap.State);
            engine.FastForwardTo(LuawReplaySeconds, recording.Actions);

            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            Assert.IsType<LineUpPhase>(ac.Phases?.CurrentPhase);

            double startHdg = HoldShortHeadingDeg;
            double prevHdg = ac.TrueHeading.Degrees;
            double maxRightDeg = Math.Max(0.0, GeoMath.SignedBearingDifference(startHdg, prevHdg));
            double totalDeg = GeoMath.AbsBearingDifference(startHdg, prevHdg);
            bool linedUp = false;

            for (int t = 1; t <= 120; t++)
            {
                engine.TickOneSecond();
                ac = engine.FindAircraft(Callsign);
                Assert.NotNull(ac);

                double hdg = ac.TrueHeading.Degrees;
                totalDeg += GeoMath.AbsBearingDifference(prevHdg, hdg);
                maxRightDeg = Math.Max(maxRightDeg, GeoMath.SignedBearingDifference(startHdg, hdg));
                prevHdg = hdg;
                output.WriteLine(
                    $"t=+{t} phase={ac.Phases?.CurrentPhase?.Name ?? "-"} hdg={hdg:F1} gs={ac.GroundSpeed:F2} "
                        + $"pos=({ac.Position.Lat:F6},{ac.Position.Lon:F6}) right={maxRightDeg:F1} total={totalDeg:F1}"
                );

                if (ac.Phases?.CurrentPhase is LinedUpAndWaitingPhase)
                {
                    linedUp = true;
                    break;
                }
            }

            Assert.True(
                maxRightDeg < MaxRightSwingDeg,
                $"{Callsign} swung {maxRightDeg:F1}° right of its hold-short heading {startHdg:F1}° lining up onto 28L — the line-up is a "
                    + "left turn, a rightward swing is the entry-alignment pivot onto an abeam start node"
            );
            Assert.True(totalDeg < MaxTotalRotationDeg, $"{Callsign} rotated {totalDeg:F1}° in total lining up (the turn onto 28L is ~96°)");
            Assert.True(linedUp, $"{Callsign} never reached LinedUpAndWaiting within 120 s of the LUAW");
        }
    }

    /// <summary>
    /// YAAT-3468: AAL436 taxis up F to hold short of 28L at node 296, the stop target at the end of the chord chain. It must stop on
    /// F's centreline (the line through 296 and the route node before it) within the general taxi tracking bound of 5 ft: the pre-turn
    /// blend stands down at a stop target on a chain, as the chain lead does, rather than leaning toward the 296-297 corner the taxi
    /// never turns (5.14 ft before the stand-down, 3.18 ft after). Measured before the LUAW.
    /// </summary>
    [Fact]
    public void Aal436_HoldingShortOfTheRunwayAtF_StopsOnFsCentreline()
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        SimulationEngine? engine = BuildEngine();
        if ((archive is null) || (engine is null))
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            TimedSnapshot? snap = archive.ReadSnapshotAt(RestoreSeconds);
            Assert.NotNull(snap);
            engine.RestoreFromSnapshot(snap.State);
            engine.FastForwardTo(LuawReplaySeconds - 2, recording.Actions);

            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            Assert.True(ac.GroundSpeed < 0.5, $"{Callsign} is still moving ({ac.GroundSpeed:F2} kt) before the LUAW, not holding short");

            TaxiRoute? route = ac.ActiveOrStoredTaxiRoute;
            Assert.NotNull(route);
            TaxiRouteSegment? intoF296 = route.Segments.LastOrDefault(s => s.ToNodeId == 296);
            Assert.NotNull(intoF296);

            LatLon from = intoF296.Edge.FromNode.Position;
            LatLon to = intoF296.Edge.ToNode.Position;
            double offsetFt = Math.Abs(
                GeoMath.SignedCrossTrackDistanceNm(ac.Position, from, new TrueHeading(GeoMath.BearingTo(from, to))) * GeoMath.FeetPerNm
            );
            output.WriteLine(
                $"stopped at ({ac.Position.Lat:F8},{ac.Position.Lon:F8}) hdg={ac.TrueHeading.Degrees:F2} gs={ac.GroundSpeed:F2}, "
                    + $"{offsetFt:F2}ft off F's centreline {intoF296.FromNodeId}->{intoF296.ToNodeId}"
            );
            Assert.True(
                offsetFt <= MaxCentrelineOffsetFt,
                $"{Callsign} stopped holding short at F node 296 {offsetFt:F2} ft off F's centreline ({intoF296.FromNodeId}->296), past the "
                    + $"general {MaxCentrelineOffsetFt} ft taxi tracking bound — the pre-turn blend leaned toward a corner past the stop target"
            );
        }
    }

    /// <summary>
    /// YAAT-3447: the line-up's turn onto 28L is a closed-form arc, and the straight after it starts from the yaw rate the arc
    /// handed over. Wherever the arc's last sub-tick step falls (moved here by shifting the hold-short pose along the nose),
    /// the nose must not carry the arc's rate past the runway heading: once within 5° of 28L it stays within 2° of it on the
    /// far side, and it ends lined up within 0.5°.
    /// </summary>
    [Theory]
    [InlineData(-3.0)]
    [InlineData(-2.5)]
    [InlineData(-2.0)]
    [InlineData(-1.0)]
    [InlineData(0.0)]
    [InlineData(1.0)]
    [InlineData(2.5)]
    [InlineData(3.5)]
    public void Aal436_LuawFromShiftedHoldShortPose_NoOvershootOffTheArcOnto28L(double offsetFt)
    {
        RecordingArchive? archive = RecordingLoader.OpenArchive(RecordingPath);
        SimulationEngine? engine = BuildEngine();
        if ((archive is null) || (engine is null))
        {
            output.WriteLine("SKIP: recording or navdata not available");
            return;
        }

        using (archive)
        {
            SessionRecording recording = archive.ToBaseSessionRecording();
            engine.Replay(recording, 0);
            TimedSnapshot? snap = archive.ReadSnapshotAt(RestoreSeconds);
            Assert.NotNull(snap);
            engine.RestoreFromSnapshot(snap.State);
            engine.FastForwardTo(LuawReplaySeconds - 2, recording.Actions);

            AircraftState? ac = engine.FindAircraft(Callsign);
            Assert.NotNull(ac);
            ac.Position = GeoMath.ProjectPointRaw(ac.Position, HoldShortHeadingDeg, offsetFt / GeoMath.FeetPerNm);
            engine.FastForwardTo(LuawReplaySeconds, recording.Actions);

            bool near28L = false;
            double maxPastDeg = 0.0;
            bool linedUp = false;
            for (int t = 1; t <= 120; t++)
            {
                engine.TickOneSecond();
                ac = engine.FindAircraft(Callsign);
                Assert.NotNull(ac);

                double hdg = ac.TrueHeading.Degrees;
                double signedOff28LDeg = GeoMath.SignedBearingDifference(Runway28LHeadingDeg, hdg);
                near28L |= (Math.Abs(signedOff28LDeg) <= 5.0);
                if (near28L)
                {
                    // The line-up is a left turn onto 28L, so "past" the runway heading is to its left.
                    maxPastDeg = Math.Max(maxPastDeg, -signedOff28LDeg);
                }

                output.WriteLine(
                    $"t=+{t} phase={ac.Phases?.CurrentPhase?.Name ?? "-"} hdg={hdg:F2} off28L={signedOff28LDeg:F2} past={maxPastDeg:F2}"
                );
                if (ac.Phases?.CurrentPhase is LinedUpAndWaitingPhase)
                {
                    linedUp = true;
                    break;
                }
            }

            Assert.True(linedUp, $"{Callsign} (hold-short pose shifted {offsetFt:F1} ft) never reached LinedUpAndWaiting within 120 s");
            Assert.True(
                maxPastDeg <= 2.0,
                $"{Callsign} (hold-short pose shifted {offsetFt:F1} ft) swung {maxPastDeg:F2}° past 28L's heading {Runway28LHeadingDeg}° "
                    + "off the line-up arc — the arc's last yaw rate carried on into the straight"
            );
            double finalOffDeg = GeoMath.AbsBearingDifference(Runway28LHeadingDeg, ac.TrueHeading.Degrees);
            Assert.True(finalOffDeg <= 0.5, $"{Callsign} (hold-short pose shifted {offsetFt:F1} ft) ended {finalOffDeg:F2}° off 28L's heading");
        }
    }

    /// <summary>
    /// The route must start ahead of the nose inside the navigator's entry-alignment cone. At the AAL436 pose,
    /// node 296 lies 7.05 ft away abeam the nose (87.5° right of it), so it is skipped and the route opens over a
    /// 50.8 ft virtual approach to node 297 at 6.4° off the nose instead.
    /// </summary>
    [Fact]
    public void NearestForwardNode_NodeBesideTheNoseBeyondCoincident_IsSkipped()
    {
        if (!TryResolveSfo28L(out RunwayInfo? runway, out AirportGroundLayout? layout))
        {
            return;
        }

        GroundNode beside = layout.Nodes[296];
        GroundNode ahead = layout.Nodes[297];
        double besideFt = DistanceFt(HoldShortPose, beside.Position);
        double besideOffNoseDeg = BearingOffNoseDeg(HoldShortPose, HoldShortHeadingDeg, beside.Position);
        output.WriteLine(
            $"node 296 is {besideFt:F2}ft away, {besideOffNoseDeg:F1}° off the nose; node 297 is "
                + $"{DistanceFt(HoldShortPose, ahead.Position):F2}ft away, "
                + $"{BearingOffNoseDeg(HoldShortPose, HoldShortHeadingDeg, ahead.Position):F1}° off the nose"
        );
        Assert.True(
            (besideFt > LineUpGraphRoute.StartNodeCoincidentFt) && (besideOffNoseDeg > GroundNavigator.EntryAlignmentThresholdDeg),
            $"the pose no longer puts node 296 beside the nose beyond the standing-on radius ({besideFt:F2}ft, {besideOffNoseDeg:F1}°)"
        );

        LineUpArcFollowPlan? plan = LineUpGraphRoute.TryPlan(
            layout,
            HoldShortPose,
            new TrueHeading(HoldShortHeadingDeg),
            runway,
            AircraftCategory.Jet
        );
        Assert.NotNull(plan);

        TaxiRouteSegment first = plan.Route.Segments[0];
        Assert.True(first.FromNodeId < 0, $"route starts on real node {first.FromNodeId} instead of over the virtual approach to node 297");
        Assert.Equal(297, first.ToNodeId);
    }

    /// <summary>
    /// A node the aircraft is standing on stays eligible whatever its bearing (issue #438): UAL859 stops 2.8 ft
    /// past the A1 node holding short of 01R, so the node is behind the nose, outside the cone, and the route must
    /// still start on it with no approach segment at all.
    /// </summary>
    [Fact]
    public void NearestForwardNode_NodeWithinCoincidentDistance_StillPicked()
    {
        if (!TryResolve("01R", out RunwayInfo? runway, out AirportGroundLayout? layout))
        {
            return;
        }

        var pose = new LatLon(37.60687155024075, -122.381946548138);
        const double headingDeg = 120.85;
        GroundNode? standingOn = layout.Nodes.Values.MinBy(n => DistanceFt(pose, n.Position));
        Assert.NotNull(standingOn);
        double distFt = DistanceFt(pose, standingOn.Position);
        double offNoseDeg = BearingOffNoseDeg(pose, headingDeg, standingOn.Position);
        output.WriteLine($"nearest node {standingOn.Id} is {distFt:F2}ft away, {offNoseDeg:F1}° off the nose");
        Assert.True(distFt <= LineUpGraphRoute.StartNodeCoincidentFt, $"nearest node {standingOn.Id} is {distFt:F2}ft away — not a standing-on pose");
        Assert.True(
            offNoseDeg > GroundNavigator.EntryAlignmentThresholdDeg,
            $"node {standingOn.Id} is {offNoseDeg:F1}° off the nose — inside the cone, so the pose does not pin the exemption"
        );

        LineUpArcFollowPlan? plan = LineUpGraphRoute.TryPlan(layout, pose, new TrueHeading(headingDeg), runway, AircraftCategory.Jet);
        Assert.NotNull(plan);

        TaxiRouteSegment first = plan.Route.Segments[0];
        Assert.True(
            first.FromNodeId >= 0,
            $"route starts on virtual node {first.FromNodeId}: the aircraft is standing on node {standingOn.Id}, so the route "
                + "must begin on the real taxiway edge"
        );
        Assert.Equal(standingOn.Id, first.FromNodeId);
    }

    /// <summary>
    /// The cone's edge is inclusive: a node exactly <see cref="GroundNavigator.EntryAlignmentThresholdDeg"/> off the
    /// nose and beyond the standing-on radius stays eligible. The heading is the bearing to node 296 minus the
    /// threshold, so the pose sits exactly on the edge.
    /// </summary>
    [Fact]
    public void NearestForwardNode_NodeAtTheConeEdge_IsEligible()
    {
        if (!TryResolveSfo28L(out RunwayInfo? runway, out AirportGroundLayout? layout))
        {
            return;
        }

        GroundNode beside = layout.Nodes[296];
        double distFt = DistanceFt(HoldShortPose, beside.Position);
        double headingDeg = GeoMath.BearingTo(HoldShortPose, beside.Position) - GroundNavigator.EntryAlignmentThresholdDeg;
        double offNoseDeg = BearingOffNoseDeg(HoldShortPose, headingDeg, beside.Position);
        output.WriteLine($"node 296 is {distFt:F2}ft away at exactly {offNoseDeg:F4}° off heading {headingDeg:F2}°");
        Assert.Equal(GroundNavigator.EntryAlignmentThresholdDeg, offNoseDeg);
        Assert.True(
            distFt > LineUpGraphRoute.StartNodeCoincidentFt,
            $"node 296 is {distFt:F2}ft away — inside the standing-on radius, so the cone never applies"
        );

        LineUpArcFollowPlan? plan = LineUpGraphRoute.TryPlan(layout, HoldShortPose, new TrueHeading(headingDeg), runway, AircraftCategory.Jet);
        Assert.NotNull(plan);
        Assert.Equal(296, plan.Route.Segments[0].ToNodeId);
    }

    /// <summary>KSFO 28L and the SFO layout, or false with a SKIP line when either is unavailable.</summary>
    private bool TryResolveSfo28L([NotNullWhen(true)] out RunwayInfo? runway, [NotNullWhen(true)] out AirportGroundLayout? layout) =>
        TryResolve("28L", out runway, out layout);

    private bool TryResolve(string runwayDesignator, [NotNullWhen(true)] out RunwayInfo? runway, [NotNullWhen(true)] out AirportGroundLayout? layout)
    {
        runway = null;
        layout = null;
        TestVnasData.EnsureInitialized();
        RunwayInfo? resolvedRunway = TestVnasData.NavigationDb?.GetRunway("KSFO", runwayDesignator);
        AirportGroundLayout? resolvedLayout = new TestAirportGroundData().GetLayout("SFO");
        if ((resolvedRunway is null) || (resolvedLayout is null))
        {
            output.WriteLine($"SKIP: KSFO {runwayDesignator} or the SFO layout not available");
            return false;
        }

        runway = resolvedRunway;
        layout = resolvedLayout;
        return true;
    }

    private static double DistanceFt(LatLon from, LatLon to) => GeoMath.DistanceNm(from, to) * GeoMath.FeetPerNm;

    private static double BearingOffNoseDeg(LatLon pos, double headingDeg, LatLon target) =>
        GeoMath.AbsBearingDifference(headingDeg, GeoMath.BearingTo(pos, target));

    private SimulationEngine? BuildEngine()
    {
        TestVnasData.EnsureInitialized();
        if (TestVnasData.NavigationDb is null)
        {
            return null;
        }

        var groundData = RecordingGroundData.Evergreen("a LUAW from a taxiway hold-short lining up without an entry-alignment pivot");
        if (groundData.GetLayout("SFO") is null)
        {
            return null;
        }

        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        return new SimulationEngine(groundData, PushPlanStore.CreateShipped());
    }
}

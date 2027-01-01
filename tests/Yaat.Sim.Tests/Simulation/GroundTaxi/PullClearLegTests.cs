using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The way out past a runway's exit bar and back to it (<see cref="PullClearLeg"/>), on real KOAK: an arrival off 28R at G gets all of
/// itself past G's line, turns about there and comes back to hold short of it.
/// </summary>
public sealed class PullClearLegTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const double AtTurnPointFt = 5.0;
    private const double DistanceToleranceFt = 0.1;

    /// <summary>A nose within this (deg) of a leg's bearing points along it.</summary>
    private const double AlongTheWayDeg = 5.0;

    private const int SettleSeconds = 5;

    /// <summary>The ends of the straight of G the leg turns about on, the first and second nodes past the bar away from the runway.</summary>
    private static readonly LatLon FirstPastTheBar = new(37.728205, -122.212845);

    private static readonly LatLon SecondPastTheBar = new(37.728373, -122.212805);

    /// <summary>The arrival on its way out, the route installed on it, and the pieces the route was put together from.</summary>
    private sealed record Staged(Run Run, TaxiRoute Route, PullClearLeg Leg, List<TaxiRouteSegment> Lead, GroundNode Bar, RunwayInfo Runway)
    {
        public int FirstOut => Lead.Count;

        public int IntoTurnPoint => Lead.Count + Leg.Out.Count - 1;

        public int IntoBar => Lead.Count + Leg.Out.Count + Leg.Back.Count - 1;
    }

    /// <summary>Where the aircraft was after one physics sub-tick.</summary>
    private sealed record Sample(LatLon Position, double HeadingDeg, double SpeedKts, int Segment, string? Phase, bool IsTurningAbout);

    /// <summary>Where in the manoeuvre a snapshot is taken.</summary>
    public enum Stage
    {
        WayOut,
        Jog,
        Reversal,
    }

    private static double Ft(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    private static RunwayInfo Runway28R() => RunwayOccupancy.AirportRunways("OAK").Single(runway => runway.Id.Contains("28R"));

    /// <summary>
    /// The arrival off 28R's pavement and short of G's line, with the way out and back installed ahead of the rest of a taxi back over
    /// 28R. The approach to the line and the way on from it are cut from the route a TAXI out by C and back up G gives.
    /// </summary>
    private Staged? StageOnTheWayOut(string type)
    {
        if (ArriveAs(type, run => Exiting(run) && !RunwayOccupancy.IsWithinPavement(run.Aircraft.Position, Runway28R())) is not { } run)
        {
            return null;
        }

        Send(run, "TAXI C G RWY 28L");
        TaxiRoute around = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        List<int> barsOnG = Bars(run, "28R", "G");
        int exit = around.Segments.FindIndex(s => barsOnG.Contains(s.ToNodeId));
        GroundNode bar = around.Segments[exit].Edge.ToNode;
        int entry = around.Segments.FindLastIndex(s => s.ToNodeId == bar.Id);
        Assert.True(entry > exit, "the taxi around does not come back over the line");

        List<TaxiRouteSegment> lead = [.. around.Segments.Take(exit + 1)];
        List<TaxiRouteSegment> onwardSegments = [.. around.Segments.Skip(entry + 1)];
        var onward = new TaxiRoute
        {
            Segments = onwardSegments,
            HoldShortPoints = [.. around.HoldShortPoints.Where(h => (h.NodeId == bar.Id) || onwardSegments.Exists(s => s.ToNodeId == h.NodeId))],
        };
        PullClearLeg leg = LegPast(run.Layout, lead[^1].Edge, type, StartOf(run.Aircraft, lead));
        Assert.True(leg.Fits, $"{type} does not fit");
        TaxiRoute route = PullClearLeg.Compose(run.Layout, lead, leg, onward);
        var staged = new Staged(run, route, leg, lead, bar, Runway28R());
        Install(staged);
        Output.WriteLine($"lead {Legs(lead)} out {Legs(leg.Out)} back {Legs(leg.Back)} onward {Legs(onwardSegments)}");
        return staged;
    }

    private static string Legs(IEnumerable<TaxiRouteSegment> segments) =>
        string.Join(" ", segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}({s.Edge.DistanceNm * GeoMath.FeetPerNm:F1})"));

    private static PullClearStart StartOf(AircraftState aircraft, List<TaxiRouteSegment> lead) =>
        new(aircraft.Position, aircraft.TrueHeading.Degrees, aircraft.IndicatedAirspeed, null, false, lead);

    /// <summary>The leg for an aircraft at rest where <paramref name="toBar"/> starts.</summary>
    private static PullClearLeg LegPast(AirportGroundLayout layout, DirectionalEdge toBar, string type) =>
        LegPast(
            layout,
            toBar,
            type,
            new PullClearStart(
                toBar.FromNode.Position,
                toBar.DepartureBearing,
                0.0,
                null,
                false,
                [new TaxiRouteSegment { TaxiwayName = toBar.Edge.TaxiwayName, Edge = toBar }]
            )
        );

    private static PullClearLeg LegPast(AirportGroundLayout layout, DirectionalEdge toBar, string type, PullClearStart start) =>
        PullClearLeg.Of(new PullClearInput(layout, toBar, type, toBar.ToNode.RunwayId!.Value, Callsign, start, NullLogger.Instance));

    private static void Install(Staged staged)
    {
        AircraftState aircraft = staged.Run.Aircraft;
        aircraft.Ground.AssignedTaxiRoute = staged.Route;
        GroundCommandHandler.RecomputeHoldShortPositions(aircraft, staged.Run.Layout, staged.Route, ActiveRunways.Empty);
        var phases = new PhaseList();
        phases.Add(new TaxiingPhase());
        aircraft.Phases = phases;
        phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, staged.Run.Layout));
    }

    /// <summary>What the taxi's navigator is playing; null in every other phase.</summary>
    private static GroundNavigatorPlaybackDto? PlaybackOf(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is TaxiingPhase taxi) ? (taxi.ToSnapshot() as TaxiingPhaseDto)?.Navigator?.Playback : null;

    /// <summary>Flies one second, adding a sample after each physics sub-tick.</summary>
    private static void FlySecond(Staged staged, List<Sample> samples)
    {
        AircraftState aircraft = staged.Run.Aircraft;
        TurnAboutAtRunwayBarFootprintTests.TickOneSecondBySubTick(
            staged.Run.Engine,
            _ =>
                samples.Add(
                    new Sample(
                        aircraft.Position,
                        aircraft.TrueHeading.Degrees,
                        aircraft.GroundSpeed,
                        aircraft.Ground.AssignedTaxiRoute!.CurrentSegmentIndex,
                        aircraft.Phases?.CurrentPhase?.Name,
                        PlaybackOf(aircraft) is { TurnAboutBrake: null } playback
                            && ((playback.PendingTurnAboutArc is not null) || (playback.TurnAboutReversalPlaying == true))
                    )
                )
        );
    }

    /// <summary>Flies until the aircraft holds short of a runway, and a few seconds more.</summary>
    private static List<Sample> FlyToTheHold(Staged staged)
    {
        List<Sample> samples = [];
        for (int second = 0; (second < MaxSeconds) && (staged.Run.Aircraft.Phases?.CurrentPhase is not HoldingShortPhase); second++)
        {
            FlySecond(staged, samples);
        }

        for (int second = 0; second < SettleSeconds; second++)
        {
            FlySecond(staged, samples);
        }

        return samples;
    }

    /// <summary>How far (ft) the part of the aircraft nearest the runway is outside G's line; negative while a part is inside.</summary>
    private static double OutsideFt(Staged staged, Sample at)
    {
        var body = AircraftBody.Of(staged.Run.Aircraft.AircraftType);
        return -AircraftBody.AllParts.Max(part =>
            RunwayHoldBars.DepthPastMarkingFt(
                staged.Run.Layout,
                staged.Runway,
                staged.Bar,
                body.PointOf(part, at.Position, at.HeadingDeg),
                at.Position
            )
        );
    }

    private static double OffDeg(double a, double b) => GeoMath.AbsBearingDifference(a, b);

    /// <summary>The index of the last sample on the leg out to the turn-about point: the turn about is laid as that leg ends.</summary>
    private static int LastOnTheWayOut(Staged staged, List<Sample> samples)
    {
        int last = samples.FindLastIndex(s => s.Segment <= staged.IntoTurnPoint);
        Assert.InRange(last, 0, samples.Count - 2);
        return last;
    }

    /// <summary>
    /// The way out ends, and the turn about is laid, at the turn-about point; the turn's first arc starts past it, once the aircraft has
    /// braked to its pivot speed, within the roll the placement of the point allows for.
    /// </summary>
    private void AssertTurnsAtTheTurnPoint(Staged staged, List<Sample> samples)
    {
        int arrival = LastOnTheWayOut(staged, samples);
        LatLon turnPoint = staged.Leg.ClearPoint.Position;
        Sample arrived = samples[arrival];
        Output.WriteLine(
            $"way out ends {Ft(arrived.Position, turnPoint):F2} ft from the turn-about point, {Ft(arrived.Position, staged.Bar.Position):F1} ft "
                + $"from the bar, {OffDeg(arrived.HeadingDeg, staged.Leg.Out[^1].Edge.ArrivalBearing):F1} deg off it, at {arrived.SpeedKts:F2} kt; "
                + $"the least any part is outside from then on is {samples.Skip(arrival).Min(s => OutsideFt(staged, s)):F1} ft"
        );
        double endOffFt = Ft(arrived.Position, turnPoint);
        Assert.True(endOffFt <= AtTurnPointFt, $"the way out ends {endOffFt:F1} ft from the turn-about point");
        int turning = samples.FindIndex(s => s.IsTurningAbout);
        Assert.True(turning > 0, "never turns about on the taxiway");
        var outward = new TrueHeading(staged.Leg.Out[^1].Edge.ArrivalBearing);
        double pastFt = GeoMath.AlongTrackDistanceNm(samples[turning - 1].Position, turnPoint, outward) * GeoMath.FeetPerNm;
        Output.WriteLine($"first arc starts {pastFt:F2} ft past the turn-about point, at sub-tick {turning}");
        Assert.InRange(pastFt, 0.0, PullClearLeg.RollPastFt);
    }

    private void AssertStaysOutsideOnceOut(Staged staged, List<Sample> samples)
    {
        int clear = samples.FindIndex(s => OutsideFt(staged, s) >= 0.0);
        Assert.True(clear >= 0, "never wholly outside the line");
        (double leastFt, int at) = samples.Skip(clear).Select((s, i) => (OutsideFt(staged, s), clear + i)).Min();
        Output.WriteLine($"outside from sub-tick {clear}; least {leastFt:F2} ft outside, at sub-tick {at}");
        Assert.True(leastFt >= 0.0, $"{-leastFt:F1} ft inside the line at sub-tick {at}, {samples[at]}");
    }

    private void AssertHoldsShortFacingTheRunway(Staged staged, List<Sample> samples)
    {
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(staged.Run.Aircraft.Phases?.CurrentPhase);
        Assert.Equal(staged.Bar.Id, hold.HoldShort.NodeId);
        double offDeg = OffDeg(samples[^1].HeadingDeg, staged.Leg.Back[^1].Edge.ArrivalBearing);
        Output.WriteLine($"holds {OutsideFt(staged, samples[^1]):F2} ft outside the line, {offDeg:F1} deg off the way in");
        Assert.True(offDeg < AlongTheWayDeg, $"holds {offDeg:F0} deg off the way in");
        Assert.True(OutsideFt(staged, samples[^1]) >= 0.0, "holds with a part inside the line");
    }

    private void AssertPullsClearAndHoldsShort(Staged staged, List<Sample> samples)
    {
        AssertStaysOutsideOnceOut(staged, samples);
        AssertHoldsShortFacingTheRunway(staged, samples);
        AssertTurnsAtTheTurnPoint(staged, samples);
    }

    [Theory]
    [InlineData("C172")]
    [InlineData("PC12")]
    [InlineData("C208")]
    [InlineData("BE20")]
    public void OutAndBack_TurnsAtTheTurnPointAndHoldsShortAllOutside(string type)
    {
        if (StageOnTheWayOut(type) is not { } staged)
        {
            return;
        }

        AssertPullsClearAndHoldsShort(staged, FlyToTheHold(staged));
    }

    /// <summary>A snapshot restored at any stage goes on exactly as the run that was never interrupted.</summary>
    [Theory]
    [InlineData("C172", Stage.WayOut)]
    [InlineData("C172", Stage.Jog)]
    [InlineData("C172", Stage.Reversal)]
    [InlineData("PC12", Stage.WayOut)]
    [InlineData("PC12", Stage.Jog)]
    [InlineData("PC12", Stage.Reversal)]
    public void OutAndBack_RestoredOnTheWay_FliesTheSamePath(string type, Stage stage)
    {
        if ((StageOnTheWayOut(type) is not { } unbroken) || (StageOnTheWayOut(type) is not { } staged))
        {
            return;
        }

        List<Sample> expected = FlyToTheHold(unbroken);
        List<Sample> samples = [];
        for (int second = 0; (second < MaxSeconds) && !IsAt(staged, stage); second++)
        {
            FlySecond(staged, samples);
        }

        Assert.True(IsAt(staged, stage), $"never at {stage}");
        int before = samples.Count;
        Staged restored = Restored(staged);
        Assert.True(restored.Route.IsTurnAboutPoint(staged.Leg.ClearPoint.Id), "the restored route has lost its turn-about point");
        samples.AddRange(FlyToTheHold(restored));

        Output.WriteLine($"restored at sub-tick {before}, segment {(before > 0 ? samples[before - 1].Segment : 0)}");
        Assert.Equal(expected, samples);
        AssertPullsClearAndHoldsShort(restored, samples);
    }

    private static bool IsAt(Staged staged, Stage stage)
    {
        GroundNavigatorPlaybackDto? playback = PlaybackOf(staged.Run.Aircraft);
        return stage switch
        {
            Stage.WayOut => staged.Route.CurrentSegmentIndex >= staged.FirstOut,
            Stage.Jog => playback is { PendingTurnAboutArc: not null, TurnAboutBrake: null },
            Stage.Reversal => playback?.TurnAboutReversalPlaying == true,
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "unknown stage"),
        };
    }

    private static Staged Restored(Staged staged)
    {
        SimulationEngine engine = staged.Run.Engine;
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        engine.RestoreFromSnapshot(Assert.IsType<StateSnapshotDto>(JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)));
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
        Assert.NotSame(staged.Run.Aircraft, aircraft);
        return staged with { Run = staged.Run with { Aircraft = aircraft }, Route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute) };
    }

    /// <summary>
    /// Cleared back over the runway before it turns, the aircraft still gets all of itself clear and turns about at the same point, then
    /// crosses without stopping at the line.
    /// </summary>
    [Theory]
    [InlineData("C172")]
    [InlineData("PC12")]
    public void ClearedBeforeTheTurn_TurnsAtTheTurnPointAndCrossesWithoutStopping(string type)
    {
        if (StageOnTheWayOut(type) is not { } staged)
        {
            return;
        }

        Send(staged.Run, "CROSS 28R");
        Assert.True(staged.Route.HoldOfNode(staged.Bar.Id)?.IsCleared, "CROSS 28R did not clear the line of the way back");

        List<Sample> samples = FlyToTheHold(staged);

        double backDeg = staged.Leg.Back[^1].Edge.ArrivalBearing;
        int turned = samples.FindIndex(LastOnTheWayOut(staged, samples), s => OffDeg(s.HeadingDeg, backDeg) < AlongTheWayDeg);
        AssertStaysOutsideOnceOut(staged, samples[..(turned + 1)]);
        Assert.NotEqual(staged.Bar.Id, Assert.IsType<HoldingShortPhase>(staged.Run.Aircraft.Phases?.CurrentPhase).HoldShort.NodeId);
        int crossing = samples.FindIndex(s => s.Phase == new CrossingRunwayPhase(0, 0, null).Name);
        Assert.True(crossing > turned, "the crossing did not start after the turn");
        int crossed = samples.FindLastIndex(s => s.Phase == samples[crossing].Phase);
        Sample slowest = samples[turned..(crossed + 1)].MinBy(s => s.SpeedKts)!;
        Output.WriteLine($"turned at sub-tick {turned}, crossing {crossing}..{crossed}, slowest {slowest}");
        Assert.True(slowest.SpeedKts > 0.5, $"stopped on the way across: {slowest}");
        AssertTurnsAtTheTurnPoint(staged, samples);
    }

    [Theory]
    [InlineData("C172", 23.6)]
    [InlineData("PC12", 33.7)]
    public void TurnPoint_IsAtTheOrdinaryClearPointOnTheStraightPastTheBar(string type, double expectedFt)
    {
        if (ArrivedOnG() is not { } at)
        {
            return;
        }

        PullClearLeg leg = LegPast(at.Layout, at.ToBar, type);

        double pastBarFt = leg.Out.Sum(s => s.Edge.DistanceNm) * GeoMath.FeetPerNm;
        Output.WriteLine($"{type}: {pastBarFt:F2} ft past the bar, out {Legs(leg.Out)} back {Legs(leg.Back)}");
        Assert.True(leg.Fits);
        Assert.Null(leg.CutShortOf);
        Assert.InRange(pastBarFt, expectedFt - DistanceToleranceFt, expectedFt + DistanceToleranceFt);
        GroundEdge edge = Assert.IsType<GroundEdge>(at.Layout.FindOccupiedTaxiEdge(leg.ClearPoint.Position));
        Assert.True(edge.MatchesTaxiway("G"));
        Assert.All([FirstPastTheBar, SecondPastTheBar], end => Assert.Contains(edge.Nodes, node => Ft(node.Position, end) <= 1.0));

        Assert.Equal(leg.Out.Select(s => (s.ToNodeId, s.FromNodeId)).Reverse(), leg.Back.Select(s => (s.FromNodeId, s.ToNodeId)));
        Assert.Equal("G", leg.Back[0].TaxiwayName);
    }

    [Fact]
    public void TypeWithNoRoomToTurnAbout_DoesNotFit()
    {
        if (ArrivedOnG() is not { } at)
        {
            return;
        }

        PullClearLeg leg = LegPast(at.Layout, at.ToBar, "B738");

        Output.WriteLine($"B738 out {Legs(leg.Out)}, cut short of #{leg.CutShortOf?.Id}");
        Assert.False(leg.Fits);
        Assert.Empty(leg.Back);
        double pastBarFt = leg.Out.Sum(s => s.Edge.DistanceNm) * GeoMath.FeetPerNm;
        double ordinaryFt = RunwayTailClearance.PastBarFt(AircraftLength.ResolveFt("B738"));
        Assert.InRange(pastBarFt, ordinaryFt - 1.0, ordinaryFt + 1.0);
        var onward = new TaxiRoute { Segments = [], HoldShortPoints = [] };
        Assert.Throws<ArgumentException>(() => PullClearLeg.Compose(at.Layout, [], leg, onward));
    }

    /// <summary>
    /// The aircraft rolls on past the turn-about point while it brakes, so a point nearer than that and the pivot radius to the next node
    /// ahead is passed over: C and L off 15/33 have a better one farther on, C's past the node a corner fillet leaves it at.
    /// </summary>
    [Theory]
    [InlineData("C", 37.730349, -122.218652, 38.6)]
    [InlineData("L", 37.734455, -122.221352, 38.6)]
    public void NodeAheadWithinTheRollPastTheTurnPoint_StepsOnOrDoesNotFit(string taxiway, double barLat, double barLon, double? expectedFt)
    {
        if (ArrivedOnG() is not { } at)
        {
            return;
        }

        var barAt = new LatLon(barLat, barLon);
        GroundNode bar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(at.Layout, "15", taxiway).MinBy(node => Ft(node.Position, barAt))!;
        Assert.InRange(Ft(bar.Position, barAt), 0.0, 1.0);
        IGroundEdge fromRunway = bar
            .Edges.Where(e => e.MatchesTaxiway(taxiway))
            .Single(e => RouteRunwayBars.RoleAt(at.Layout, bar, e.OtherNode(bar).Position, null) == RunwayBarRole.Exit);

        PullClearLeg leg = LegPast(at.Layout, fromRunway.Directed(fromRunway.OtherNode(bar), bar), Type);

        double pastBarFt = leg.Out.Sum(s => s.Edge.DistanceNm) * GeoMath.FeetPerNm;
        Output.WriteLine($"{taxiway}: fits {leg.Fits}, {pastBarFt:F1} ft past the bar, out {Legs(leg.Out)}");
        Assert.Equal(expectedFt is not null, leg.Fits);
        double ordinaryFt = RunwayTailClearance.PastBarFt(AircraftLength.ResolveFt(Type));
        Assert.InRange(pastBarFt, (expectedFt ?? ordinaryFt) - DistanceToleranceFt, (expectedFt ?? ordinaryFt) + DistanceToleranceFt);
    }

    /// <summary>The roll past the turn-about point must end before the nose would reach another runway's bar.</summary>
    [Theory]
    [InlineData(23.6, null, true)]
    [InlineData(23.6, 40.0, true)]
    [InlineData(23.5, 33.5, true)]
    [InlineData(23.5, 33.4, false)]
    [InlineData(23.6, 23.6, false)]
    public void OtherRunwaysBarWithinTheRollPastTheTurnPoint_LeavesNoRoom(double clearPointFt, double? cutFt, bool leavesRoom) =>
        Assert.Equal(leavesRoom, PullClearLeg.LeavesRoomToRoll(clearPointFt, cutFt));

    /// <summary>KOAK and G's edge from 28R to its hold line on the side the exit leaves by; null without the layout.</summary>
    private static (AirportGroundLayout Layout, DirectionalEdge ToBar)? ArrivedOnG()
    {
        TestVnasData.EnsureInitialized();
        if ((TestVnasData.NavigationDb is null) || (new TestAirportGroundData().GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        GroundNode bar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28R", "G").MinBy(node => Ft(node.Position, FirstPastTheBar))!;
        IGroundEdge fromRunway = bar.Edges.Where(e => e.MatchesTaxiway("G")).MaxBy(e => Ft(e.OtherNode(bar).Position, FirstPastTheBar))!;
        return (layout, fromRunway.Directed(fromRunway.OtherNode(bar), bar));
    }

    /// <summary>
    /// The line is an exit on the way out and the entry of the crossing on the way back, and binds only then, with its painted stop on
    /// the taxiway side; from the turn-about point that stop is far enough on that the hold is not taken before the turn.
    /// </summary>
    [Fact]
    public void ReadersOfTheRoute_SeeTheLineLeftThenEntered()
    {
        if (StageOnTheWayOut(Type) is not { } staged)
        {
            return;
        }

        (Run run, TaxiRoute route, GroundNode bar) = (staged.Run, staged.Route, staged.Bar);
        IReadOnlyList<RouteRunwayBar> rows = RouteRunwayBars.Of(run.Layout, route.Segments);
        Assert.Equal(
            [(staged.FirstOut - 1, RunwayBarRole.Exit), (staged.IntoBar, RunwayBarRole.Entry)],
            rows.Where(row => row.NodeId == bar.Id).Select(row => (row.SegmentIndex, row.Role))
        );
        RouteRunwayBar far = Assert.IsType<RouteRunwayBar>(RouteRunwayBars.FarBarOf(rows, staged.IntoBar));
        Assert.Contains(far.NodeId, Bars(run, "28R", "G"));
        Assert.NotEqual(bar.Id, far.NodeId);
        Assert.Equal((staged.IntoBar + 1, far.SegmentIndex), route.CrossingSegments(bar.Id, far.NodeId));

        HoldShortPoint hold = Assert.IsType<HoldShortPoint>(route.HoldOfNode(bar.Id));
        Assert.Same(hold, route.NextUnclearedHoldShortAhead());
        Assert.Null(route.HoldAtSegmentEnd(staged.FirstOut - 1));
        Assert.Same(hold, route.HoldAtSegmentEnd(staged.IntoBar));
        Assert.True(route.PassesHoldFreely(bar.Id));
        Assert.DoesNotContain("G G", route.FormatTaxiwaySequence(), StringComparison.Ordinal);

        double halfLengthFt = AircraftLength.ResolveFt(Type) / 2.0;
        var stop = new LatLon(hold.Latitude!.Value, hold.Longitude!.Value);
        LatLon turnPoint = staged.Leg.ClearPoint.Position;
        Assert.InRange(Ft(stop, bar.Position), halfLengthFt - 0.5, halfLengthFt + 0.5);
        Assert.True(Ft(stop, turnPoint) < Ft(bar.Position, turnPoint), "the stop is on the runway side of the line");
        route.CurrentSegmentIndex = staged.IntoTurnPoint;
        double toStopFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(run.Layout, route, turnPoint, hold);
        Assert.InRange(toStopFt, RunwayTailClearance.MarginFt - 1.0, RunwayTailClearance.MarginFt + 1.0);
    }

    /// <summary>
    /// The runway is the one being left, and is being vacated, until the tail is past the line; the aircraft is free to pass the line on the
    /// way to it, and once past it only a clearance frees it to come back.
    /// </summary>
    [Fact]
    public void RunwayJudges_OnTheWayOutAndBack()
    {
        if (StageOnTheWayOut(Type) is not { } staged)
        {
            return;
        }

        (Run run, TaxiRoute route, RunwayInfo runway) = (staged.Run, staged.Route, staged.Runway);
        int insideSeconds = 0;
        List<Sample> samples = [];
        while (route.CurrentSegmentIndex <= staged.IntoTurnPoint)
        {
            RunwayUnderway? underway = RouteCrossings.Of(run.Aircraft, route, run.Layout).Underway();
            bool tailInside = OutsideFt(staged, new Sample(run.Aircraft.Position, run.Aircraft.TrueHeading.Degrees, 0.0, 0, null, false)) < 0.0;
            insideSeconds += tailInside ? 1 : 0;
            Assert.Equal(tailInside, underway is not null);
            Assert.True(!tailInside || RunwayIdentifier.Parse(underway!.Value.RunwayId).Contains("28R"));
            Assert.Null(underway?.CrossingBarNodeId);
            Assert.Equal(tailInside, RunwayOccupancy.IsVacating(run.Aircraft, AircraftBody.Of(Type), runway, run.Layout));
            Assert.Equal(route.CurrentSegmentIndex < staged.FirstOut, RunwayOccupancy.IsClearedPastTheMarking(run.Aircraft, runway, run.Layout));
            Assert.False(RunwayOccupancy.IsRestrictedShortOfTheMarking(run.Aircraft, runway, run.Layout), "stops short of clear on the way out");
            Assert.True(samples.Count < (MaxSeconds * SimulationEngine.PhysicsSubTickRate), "never reached the turn-about point");
            FlySecond(staged, samples);
        }

        Assert.True(insideSeconds > 0, "the aircraft was clear of the line from the start");
        Assert.False(RunwayOccupancy.IsClearedPastTheMarking(run.Aircraft, runway, run.Layout), "free to pass the line on the way back");
        Assert.False(RunwayOccupancy.IsRestrictedShortOfTheMarking(run.Aircraft, runway, run.Layout), "stops with a part inside on the way back");
    }

    /// <summary>
    /// The way on brings its hold at the line as its own resolution left it, bound on every pass; the whole route lets the way out by.
    /// </summary>
    [Fact]
    public void OnwardHoldAtTheLine_NeverStamped_BindsOnTheWayBackOnly()
    {
        if (ArrivedOnG() is not { } at)
        {
            return;
        }

        PullClearLeg leg = LegPast(at.Layout, at.ToBar, Type);
        var hold = new HoldShortPoint
        {
            NodeId = at.ToBar.ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "28R/10L",
        };
        var over = new TaxiRouteSegment { TaxiwayName = "G", Edge = at.ToBar.Edge.Directed(at.ToBar.ToNode, at.ToBar.FromNode) };
        List<TaxiRouteSegment> lead = [new TaxiRouteSegment { TaxiwayName = "G", Edge = at.ToBar }];

        TaxiRoute route = PullClearLeg.Compose(at.Layout, lead, leg, new TaxiRoute { Segments = [over], HoldShortPoints = [hold] });

        Assert.Null(route.HoldAtSegmentEnd(0));
        Assert.Same(hold, route.HoldAtSegmentEnd(lead.Count + leg.Out.Count + leg.Back.Count - 1));
    }

    /// <summary>
    /// A departure from the runway it lands on: the route ends holding at the line, which the way out still passes, also when the route
    /// starts on the line.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DepartureHoldAtTheLine_IsExemptOnTheWayOut(bool startsBeforeTheLine)
    {
        if (ArrivedOnG() is not { } at)
        {
            return;
        }

        int barId = at.ToBar.ToNodeId;
        PullClearLeg leg = LegPast(at.Layout, at.ToBar, Type);
        var hold = new HoldShortPoint
        {
            NodeId = barId,
            Reason = HoldShortReason.DestinationRunway,
            TargetName = "28R/10L",
        };
        List<TaxiRouteSegment> lead = startsBeforeTheLine ? [new TaxiRouteSegment { TaxiwayName = "G", Edge = at.ToBar }] : [];

        TaxiRoute route = PullClearLeg.Compose(at.Layout, lead, leg, new TaxiRoute { Segments = [], HoldShortPoints = [hold] });

        Assert.Equal(startsBeforeTheLine ? at.ToBar.FromNodeId : barId, hold.ExemptFromNodeId);
        Assert.Null(startsBeforeTheLine ? route.HoldAtSegmentEnd(0) : route.HoldAtStart());
        Assert.Same(hold, route.HoldAtSegmentEnd(route.Segments.Count - 1));
    }
}

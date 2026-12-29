using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Simulation.GroundTaxi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A TAXI with no destination given to an aircraft rolling along the taxiway edge that ends at a runway's bar holds short of
/// that runway, as the same TAXI given one edge earlier does: a route issued up to a runway's hold-short point holds the
/// aircraft there (7110.65 §3-7-2.a.1), so auto-cross All does not clear it and only a CROSS takes the aircraft across.
/// </summary>
public class TaxiFromRollingOnTheEdgeToARunwayBarTests(ITestOutputHelper output)
{
    private const string BundlePath = "TestData/sfo-arrival-cross-19r-recording.yaat-bug-report-bundle.zip";

    private const string Callsign = "JBU577";

    /// <summary>The recorded snapshot JBU577 (A321) is restored from, on its 19L rollout.</summary>
    private const int RestoreAtSeconds = 410;

    /// <summary>19R's near bar on H, the end of the H edge JBU577 rolls along after leaving 19L.</summary>
    private const int NearBar = 880;

    /// <summary>B's junction node on H, where TAXI H B ends a route with no destination.</summary>
    private const int BNode = 1430;

    /// <summary>Less than the edge's length minus half an A321, so the aircraft's centre is on the edge the bar ends.</summary>
    private const double GivenWithinFt = 148.0;

    /// <summary>Far enough back that the aircraft's centre is on the edge before the one the bar ends.</summary>
    private const double OneEdgeEarlierFt = 389.0;

    private const double NoseOverLineToleranceFt = 1.0;

    private const double StoppedKts = 0.5;

    /// <summary>
    /// JBU577 exiting 19L onto H, its nose 148 ft short of 19R's near bar (#880) at 22 kt, given <c>TAXI H B</c> under
    /// auto-cross All (as recorded): the bar is an uncleared hold and the aircraft stops with its nose at the line.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBRollingOnTheEdgeTo19rsBar_HoldsShortOf19r()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        output.WriteLine(
            $"TAXI H B with the nose {NoseToFt(session.Aircraft, session.Bar):F1} ft from #{NearBar} at {session.Aircraft.GroundSpeed:F1} kt"
        );
        Assert.InRange(NoseToFt(session.Aircraft, session.Bar), 100.0, GivenWithinFt);
        Assert.True(session.Aircraft.GroundSpeed > 15.0, $"{Callsign} should still be rolling; gs={session.Aircraft.GroundSpeed:F1}");
        Assert.Equal(AutoCrossRunwayMode.All, session.Engine.Scenario?.AutoCrossRunwayMode);

        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        Assert.True(taxi.Success, taxi.Message);
        AssertHoldsShortOf19r(session);
    }

    /// <summary>
    /// The same aircraft stopped by <c>HOLD</c> about 70 ft short of 19R's bar on H: <c>TAXI H B</c> still holds it there under
    /// auto-cross All.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBHeldByHoldAbout70FtShort_HoldsShortOf19r()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        CommandResult hold = session.Engine.SendCommand(Callsign, "HOLD");
        Assert.True(hold.Success, $"HOLD was refused: {hold.Message}");
        TickUntilStopped(session, maxSeconds: 60);
        double noseShortFt = NoseToFt(session.Aircraft, session.Bar);
        output.WriteLine($"HOLD: nose {noseShortFt:F1} ft short at {session.Aircraft.GroundSpeed:F1} kt");
        Assert.InRange(noseShortFt, 30.0, 120.0);
        Assert.True(session.Aircraft.GroundSpeed < StoppedKts, $"{Callsign} should be stopped after HOLD");

        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        output.WriteLine($"TAXI H B: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, taxi.Message);
        AssertHoldsShortOf19r(session);
    }

    /// <summary>
    /// JBU577 rolling to 19R's bar under <see cref="AutoCrossRunwayMode.InactiveOnly"/> with 28L the active runway: 19R is
    /// inactive, yet a route issued up to its bar still holds at it, so the bar is not cleared by auto-cross.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBInactiveOnlyWith28lActive_HoldsShortOf19r()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        session.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.InactiveOnly;
        session.Engine.Scenario.ActiveRunways = ActiveRunways.Empty.With("SFO", [new ActiveRunway("28L", ActiveRunwayUse.Both)]);

        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        Assert.True(taxi.Success, taxi.Message);
        AssertHoldsShortOf19r(session);
    }

    /// <summary>
    /// JBU577 rolling to 19R's bar (#880, its nose 148 ft short) given <c>TAXI H B</c> under auto-cross All, the bar left held,
    /// then <c>CROSS 19R</c> while still rolling: the bar is cleared, the route is not extended or made non-contiguous, and the
    /// aircraft crosses 19R once.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBRolling_Cross19r_ClearsTheBarWithoutExtendingTheRoute()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = RequireRoute(session.Aircraft);
        WriteRoute(route);
        int segmentsBefore = route.Segments.Count;
        HoldShortPoint hold = RequireHold(route, NearBar);
        Assert.False(hold.IsCleared, $"TAXI H B with no CROSS cleared 19R's near bar #{NearBar}");

        CrossingTracker tracker = new(session.Layout, session.Aircraft.Position);
        CommandResult cross = session.Engine.SendCommand(Callsign, "CROSS 19R");
        output.WriteLine($"CROSS 19R: {cross.Success} '{cross.Message}'");
        Assert.True(cross.Success, cross.Message);
        Assert.True(hold.IsCleared, $"CROSS 19R did not clear 19R's near bar #{NearBar}");
        Assert.Equal(segmentsBefore, route.Segments.Count);
        AssertContiguous(route);
        TickFor(session, 120, tracker);
        Assert.Equal(1, tracker.Crossings);
    }

    /// <summary>
    /// JBU577 held at 19R's bar (#880) on a <c>TAXI H B</c> route under auto-cross Off, sent <c>CROSS 19R</c>: it crosses 19R
    /// once and holds at B (node #1430), where the destination-less route ends.
    /// </summary>
    [Fact]
    public void Jbu577_HeldAt19rBar_Cross19r_CrossesOnceAndHoldsAtB()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        HoldAtNearBarUnderOff(session);
        CrossingTracker tracker = new(session.Layout, session.Aircraft.Position);

        CommandResult cross = session.Engine.SendCommand(Callsign, "CROSS 19R");
        output.WriteLine($"CROSS 19R: {cross.Success} '{cross.Message}'");
        Assert.True(cross.Success, cross.Message);
        bool heldAtB = false;
        for (int second = 0; (second < 180) && !heldAtB; second++)
        {
            session.Engine.TickOneSecond();
            tracker.Sample(session.Aircraft.Position);
            heldAtB = session.Aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.NodeId: BNode };
        }

        output.WriteLine(
            $"held at B: {heldAtB}; phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}; gs={session.Aircraft.GroundSpeed:F1}"
        );
        Assert.True(
            heldAtB,
            $"{Callsign} did not hold at B (#{BNode}) after CROSS 19R; phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}"
        );
        Assert.Equal(1, tracker.Crossings);
        Assert.True(session.Aircraft.GroundSpeed < StoppedKts, $"{Callsign} should be stopped at B; gs={session.Aircraft.GroundSpeed:F1}");
    }

    /// <summary>
    /// JBU577 already holding short at 19R's bar (#880) after <c>TAXI H B</c> under auto-cross Off, given <c>TAXI H B</c> again
    /// with auto-cross All: the implicit first-crossing clearance carries over, so it crosses 19R.
    /// </summary>
    [Fact]
    public void Jbu577_HeldAt19rBar_TaxiHBUnderAll_Crosses()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        HoldAtNearBarUnderOff(session);
        session.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        CrossingTracker tracker = new(session.Layout, session.Aircraft.Position);

        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        output.WriteLine($"second TAXI H B: {taxi.Success} — {taxi.Message} (readback '{taxi.PilotReadback?.Speech.Terminal}')");
        Assert.True(taxi.Success, taxi.Message);
        bool crossed = false;
        for (int second = 0; (second < 120) && !crossed; second++)
        {
            session.Engine.TickOneSecond();
            tracker.Sample(session.Aircraft.Position);
            crossed = tracker.Crossings >= 1;
        }

        output.WriteLine($"crossed 19R: {crossed}; phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}");
        Assert.True(crossed, $"{Callsign} did not cross 19R after TAXI H B while holding short at #{NearBar}");
    }

    /// <summary>
    /// JBU577 rolling to 19R's bar given <c>TAXI H B @B12</c>, a route with a real destination: under All it crosses 19R, and
    /// under Off it holds at 19R's near bar (#880).
    /// </summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.Off)]
    public void Jbu577_TaxiHBToParking_CrossesUnderAllAndHoldsUnderOff(AutoCrossRunwayMode mode)
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        session.Engine.Scenario!.AutoCrossRunwayMode = mode;
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B @B12");
        output.WriteLine($"TAXI H B @B12 under {mode}: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = RequireRoute(session.Aircraft);
        WriteRoute(route);
        HoldShortPoint hold = RequireHold(route, NearBar);
        if (mode == AutoCrossRunwayMode.All)
        {
            Assert.True(hold.IsCleared, $"TAXI H B @B12 under All left 19R's near bar #{NearBar} uncleared");
            CrossingTracker tracker = new(session.Layout, session.Aircraft.Position);
            TickFor(session, 120, tracker);
            Assert.True(tracker.Crossings >= 1, $"{Callsign} did not cross 19R under All");
            return;
        }

        Assert.False(hold.IsCleared, $"TAXI H B @B12 under Off cleared 19R's near bar #{NearBar}");
        AssertStopsAtNearBar(session);
    }

    /// <summary>
    /// JBU577's nose already past 19R's bar (#880) when given <c>TAXI H B</c>: the bar is behind the line, so the
    /// route holds the aircraft at it no more.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBWithNosePast19rBar_PutsNoUnclearedHoldOnTheBar()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        CommandResult first = session.Engine.SendCommand(Callsign, "TAXI H B @B12");
        Assert.True(first.Success, first.Message);
        TrueHeading alongEdge = session.Aircraft.TrueHeading;
        LatLon bar = session.Bar;
        for (int second = 0; (second < 60) && (NosePastFt(session.Aircraft, bar, alongEdge) < 15.0); second++)
        {
            session.Engine.TickOneSecond();
        }

        double pastFt = NosePastFt(session.Aircraft, bar, alongEdge);
        output.WriteLine($"second TAXI H B with the nose {pastFt:F1} ft past #{NearBar}");
        Assert.InRange(pastFt, 15.0, 120.0);
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        output.WriteLine($"second TAXI H B: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = RequireRoute(session.Aircraft);
        WriteRoute(route);
        Assert.DoesNotContain(route.HoldShortPoints, hold => (hold.NodeId == NearBar) && !hold.IsCleared);
    }

    /// <summary>
    /// JBU577 rolling to 19R's bar (#880, its nose 148 ft short) given <c>TAXI H B</c> with no CROSS: the pilot reads back the
    /// hold short of 19R and no crossing, in the words the same TAXI gets from one edge earlier.
    /// </summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.All, false)]
    [InlineData(AutoCrossRunwayMode.All, true)]
    [InlineData(AutoCrossRunwayMode.Off, false)]
    [InlineData(AutoCrossRunwayMode.Off, true)]
    public void Jbu577_TaxiHBRolling_ReadsBackTheHoldShortOf19r(AutoCrossRunwayMode mode, bool noseAtTheLine)
    {
        if ((Load() is not { } session) || (Load() is not { } earlier))
        {
            return;
        }

        TickToNoseWithin(earlier, OneEdgeEarlierFt);
        PilotSpeechText fromEarlier = TaxiHBReadback(earlier, mode);
        Assert.DoesNotContain(RequireRoute(earlier.Aircraft).Segments, s => s.FromNodeId == NearBar);

        TickToNoseWithin(session, GivenWithinFt);
        if (noseAtTheLine)
        {
            MoveNoseToTheLine(session);
        }

        PilotSpeechText speech = TaxiHBReadback(session, mode);
        Assert.Equal(noseAtTheLine, RequireRoute(session.Aircraft).Segments[0].FromNodeId == NearBar);
        Assert.Equal("taxi via hotel, hold short of runway one nine right", speech.Tts);
        Assert.Equal("taxi via H, hold short of runway 19R", speech.Terminal);
        Assert.Equal(fromEarlier, speech);
    }

    /// <summary>
    /// The same staging with <c>CROSS 19R</c> in the TAXI's own transmission: the start bar is cleared, so the crossing is read
    /// and the hold short is B's.
    /// </summary>
    [Fact]
    public void Jbu577_TaxiHBWithCross19rRolling_ReadsBackTheCrossing()
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B CROSS 19R");
        output.WriteLine($"{taxi.Success} — {taxi.Message}; readback '{taxi.PilotReadback?.Speech.Tts}'");
        Assert.True(taxi.Success, taxi.Message);
        Assert.Equal("taxi via hotel, cross runway one nine right, hold short of taxiway bravo", taxi.PilotReadback?.Speech.Tts);
    }

    /// <summary>
    /// JBU577 rolling to 19R's bar (#880) on a <c>TAXI H B</c> route, sent <c>CROSS</c> with no runway: the bar ahead of the nose is
    /// the next hold, so it is the one cleared; B's hold stays and the aircraft crosses 19R once and holds short of B.
    /// </summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.All, false)]
    [InlineData(AutoCrossRunwayMode.All, true)]
    [InlineData(AutoCrossRunwayMode.Off, false)]
    [InlineData(AutoCrossRunwayMode.Off, true)]
    public void Jbu577_TaxiHBRolling_BareCross_Clears19rsBarAndHoldsAtB(AutoCrossRunwayMode mode, bool noseAtTheLine)
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        if (noseAtTheLine)
        {
            MoveNoseToTheLine(session);
        }

        TaxiHBReadback(session, mode);
        TaxiRoute route = RequireRoute(session.Aircraft);
        WriteRoute(route);
        HoldShortPoint bar = RequireHold(route, NearBar);
        HoldShortPoint atB = RequireHold(route, BNode);
        Assert.False(bar.IsCleared, $"TAXI H B with no CROSS cleared 19R's near bar #{NearBar}");

        CommandResult cross = session.Engine.SendCommand(Callsign, "CROSS");
        output.WriteLine($"CROSS: {cross.Success} '{cross.Message}' (readback '{cross.PilotReadback?.Speech.Tts}')");
        Assert.True(cross.Success, cross.Message);
        Assert.True(bar.IsCleared, $"CROSS did not clear 19R's near bar #{NearBar}");
        Assert.False(atB.IsCleared, $"CROSS cleared B's hold #{BNode}, which lies past 19R");
        Assert.Equal("cross runway one nine right, continue taxi via hotel, hold short of taxiway bravo", cross.PilotReadback?.Speech.Tts);
        AssertCrossesOnceAndHoldsAtB(session);
    }

    /// <summary>
    /// <c>TAXI H B HS 19R</c> with the nose at 19R's line makes both of 19R's bars (#880, #879) the controller's hold shorts; a bare
    /// <c>CROSS</c> while rolling clears the one crossing they make, so the aircraft crosses 19R once and holds short of B.
    /// </summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.Off)]
    public void Jbu577_TaxiHBHs19rNoseAtTheLine_BareCross_CrossesAndHoldsAtB(AutoCrossRunwayMode mode)
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        MoveNoseToTheLine(session);
        session.Engine.Scenario!.AutoCrossRunwayMode = mode;
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B HS 19R");
        output.WriteLine($"TAXI H B HS 19R: {taxi.Success} — {taxi.Message} (readback '{taxi.PilotReadback?.Speech.Terminal}')");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = RequireRoute(session.Aircraft);
        WriteRoute(route);
        Assert.False(RequireHold(route, NearBar).IsCleared, $"HS 19R left 19R's near bar #{NearBar} cleared");

        CommandResult cross = session.Engine.SendCommand(Callsign, "CROSS");
        output.WriteLine($"CROSS: {cross.Success} '{cross.Message}' (readback '{cross.PilotReadback?.Speech.Tts}')");
        Assert.True(cross.Success, cross.Message);
        WriteRoute(route);
        Assert.False(RequireHold(route, BNode).IsCleared, $"CROSS cleared B's hold #{BNode}, which lies past 19R");
        AssertCrossesOnceAndHoldsAtB(session);
    }

    /// <summary>
    /// KOAK <c>TAXI B C HS 28L</c> with the nose 1 ft short of B's south 28L bar: the route is seen to cross 28L, so that bar, on the
    /// route's start node, is the runway's only hold. The pilot reads back the hold short of 28L and no crossing.
    /// </summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.Off)]
    public void OakTaxiBCHs28l_NoseAtTheStartBar_ReadsBackTheHoldShort(AutoCrossRunwayMode mode)
    {
        TestVnasData.EnsureInitialized();
        var groundData = RecordingGroundData.Evergreen("the readback of an explicit hold short at the bar a KOAK taxi starts on");
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            return;
        }

        SimulationEngine engine = BareTaxiFirstStepHeadingTests.BuildOakEngine(groundData, mode);
        (GroundNode bar, _, double towardRunwayDeg) = BareTaxiFirstStepHeadingTests.Bars28LOnB(layout);
        var heading = new TrueHeading(towardRunwayDeg);
        AircraftState aircraft = BareTaxiFirstStepHeadingTests.SpawnAt(layout, bar.Position, heading, new HoldingInPositionPhase());
        double backFt = (AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0) + 1.0;
        aircraft.Position = GeoMath.ProjectPoint(bar.Position, heading, -backFt / GeoMath.FeetPerNm);
        engine.World.AddAircraft(aircraft);

        CommandResult taxi = engine.SendCommand(aircraft.Callsign, "TAXI B C HS 28L");
        output.WriteLine($"TAXI B C HS 28L: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, taxi.Message);
        TaxiRoute route = RequireRoute(aircraft);
        WriteRoute(route);
        Assert.Equal(bar.Id, route.Segments[0].FromNodeId);
        HoldShortPoint hold = Assert.Single(route.HoldShortPoints, h => HoldShortAnnotator.TargetMatches(h.TargetName, "28L"));
        Assert.Equal((bar.Id, HoldShortReason.ExplicitHoldShort, false), (hold.NodeId, hold.Reason, hold.IsCleared));

        PilotSpeechText speech = Assert.IsType<HandlerReadback>(taxi.PilotReadback).Speech;
        Assert.Equal("taxi via bravo, hold short of runway two eight left", speech.Tts);
        Assert.Equal("taxi via B, hold short of runway 28L", speech.Terminal);
    }

    /// <summary>
    /// <c>HS 19R</c> on the start bar of a <c>TAXI H B</c> route (#880) re-arms it as the controller's own hold short; a later
    /// <c>CROSS 19R</c>, rolling toward the bar or stopped at it, is accepted and the aircraft crosses 19R once.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jbu577_TaxiHBThenHs19r_Cross19r_IsAcceptedAndCrosses(bool stoppedAtBar)
    {
        if (Load() is not { } session)
        {
            return;
        }

        TickToNoseWithin(session, GivenWithinFt);
        TaxiHBReadback(session, AutoCrossRunwayMode.All);
        CommandResult holdShort = session.Engine.SendCommand(Callsign, "HS 19R");
        output.WriteLine($"HS 19R: {holdShort.Success} '{holdShort.Message}'");
        Assert.True(holdShort.Success, holdShort.Message);
        WriteRoute(RequireRoute(session.Aircraft));
        HoldShortPoint bar = RequireHold(RequireRoute(session.Aircraft), NearBar);
        Assert.Equal(HoldShortReason.ExplicitHoldShort, bar.Reason);
        Assert.False(bar.IsCleared, $"HS 19R left 19R's near bar #{NearBar} cleared");
        if (stoppedAtBar)
        {
            AssertStopsAtNearBar(session);
        }

        CommandResult cross = session.Engine.SendCommand(Callsign, "CROSS 19R");
        output.WriteLine($"CROSS 19R: {cross.Success} '{cross.Message}'");
        Assert.True(cross.Success, cross.Message);
        AssertCrossesOnceAndHoldsAtB(session);
    }

    /// <summary>
    /// KLAX <c>TAXI H5 B J H</c> from an H5 bar: the route leaves the bar's runway by a far bar with no centreline node on the way
    /// and crosses it back through one, so it is seen to cross that runway and auto-cross All clears the start bar, as it does
    /// for the same route from one edge earlier.
    /// </summary>
    [Fact]
    public void LaxTaxiH5BJH_FromTheH5Bar_SeenToCrossBack_DoesNotHoldAtTheStartBar()
    {
        TestVnasData.EnsureInitialized();
        if (new TestAirportGroundData().GetLayout("LAX") is not { } layout)
        {
            return;
        }

        GroundNode junction = Assert.IsType<GroundNode>(layout.FindIntersectionNode("H5", "B"));
        double FtFromB(GroundNode n) => GeoMath.DistanceNm(n.Position, junction.Position) * GeoMath.FeetPerNm;
        GroundNode bar = layout
            .Nodes.Values.Where(n => (n.Type == GroundNodeType.RunwayHoldShort) && n.Edges.Any(e => e.MatchesTaxiway("H5")))
            .MaxBy(FtFromB)!;
        GroundNode behind = bar.Edges.Select(e => e.OtherNode(bar)).MaxBy(FtFromB)!;
        RunwayIdentifier runway = Assert.IsType<RunwayIdentifier>(bar.RunwayId);

        TaxiRoute fromBar = ResolveLaxH5BJH(layout, bar, behind);
        int farBar = fromBar.Segments.FindIndex(s => layout.Nodes[s.ToNodeId].RunwayId is { } id && id.Equals(runway));
        int centreline = fromBar.Segments.FindIndex(s => AirportGroundLayout.HasRunwayCenterlineEdge(layout.Nodes[s.ToNodeId]));
        Assert.True((farBar > 0) && (centreline > farBar), $"not seen to cross {runway} only on the way back: {farBar}, {centreline}");
        HoldShortPoint startBar = RequireHold(fromBar, bar.Id);
        Assert.True(startBar.IsCleared, $"auto-cross All left the start bar #{bar.Id} of {runway} held");
        Assert.False(startBar.EndsNoDestinationRoute);

        TaxiRoute fromBehind = ResolveLaxH5BJH(layout, behind, behind);
        Assert.True(RequireHold(fromBehind, bar.Id).IsCleared, $"from one edge earlier #{bar.Id} is held");
    }

    /// <summary>
    /// KLAX <c>TAXI H5 B J H</c> from <paramref name="start"/> under auto-cross All, for a B738 on the edge from
    /// <paramref name="behind"/> that ends at the H5 bar.
    /// </summary>
    private TaxiRoute ResolveLaxH5BJH(AirportGroundLayout layout, GroundNode start, GroundNode behind)
    {
        GroundNode ahead = ReferenceEquals(start, behind)
            ? behind.Edges.Select(e => e.OtherNode(behind)).First(n => n.Type == GroundNodeType.RunwayHoldShort)
            : start;
        var heading = new TrueHeading(GeoMath.BearingTo(behind.Position, ahead.Position));
        double backFt = ReferenceEquals(start, behind) ? 0.0 : 100.0;
        var aircraft = new AircraftState
        {
            Callsign = "N267",
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(start.Position, heading, -backFt / GeoMath.FeetPerNm),
            TrueHeading = heading,
        };
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPath(
            layout,
            start.Id,
            ["H5", "B", "J", "H"],
            out string? failReason,
            new ExplicitPathOptions
            {
                StartPose = StartPose.Of(aircraft),
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = AircraftLength.ResolveFt(aircraft.AircraftType),
            },
            new TaxiClass(AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );
        Assert.Null(failReason);
        TaxiRoute resolved = Assert.IsType<TaxiRoute>(route);
        TaxiRouteAutoCross.Apply(resolved, AutoCrossRunwayMode.All, []);
        WriteRoute(resolved);
        return resolved;
    }

    /// <summary>
    /// Gives <c>TAXI H B</c> under auto-cross Off from the rolling edge and ticks until the aircraft holds short at 19R's bar.
    /// </summary>
    private void HoldAtNearBarUnderOff(Fixture session)
    {
        session.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.Off;
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        output.WriteLine($"TAXI H B under Off: {taxi.Success} — {taxi.Message}");
        Assert.True(taxi.Success, taxi.Message);
        for (int second = 0; second < 60; second++)
        {
            session.Engine.TickOneSecond();
            if (session.Aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.NodeId: NearBar })
            {
                return;
            }
        }

        Assert.Fail($"{Callsign} did not hold at 19R's bar #{NearBar}; phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}");
    }

    /// <summary>Asserts the aircraft's <c>TAXI H B</c> route holds uncleared at 19R's bar and stops the aircraft there.</summary>
    private void AssertHoldsShortOf19r(Fixture session)
    {
        AircraftState aircraft = session.Aircraft;
        TaxiRoute route = RequireRoute(aircraft);
        WriteRoute(route);
        HoldShortPoint hold = RequireHold(route, NearBar);
        Assert.Equal(HoldShortReason.RunwayCrossing, hold.Reason);
        Assert.False(hold.IsCleared, $"TAXI H B with no CROSS cleared 19R's near bar #{NearBar}");

        TrueHeading alongEdge = aircraft.TrueHeading;
        LatLon bar = session.Bar;
        double furthestPastFt = double.MinValue;
        for (int second = 0; second < 60; second++)
        {
            session.Engine.TickOneSecond();
            furthestPastFt = Math.Max(furthestPastFt, GeoMath.AlongTrackDistanceNm(Nose(aircraft), bar, alongEdge) * GeoMath.FeetPerNm);
        }

        output.WriteLine(
            $"{aircraft.Phases?.CurrentPhase?.GetType().Name} gs={aircraft.GroundSpeed:F1} furthest past the bar {furthestPastFt:F1} ft"
        );
        Assert.True(furthestPastFt <= NoseOverLineToleranceFt, $"{Callsign}'s nose went {furthestPastFt:F1} ft past 19R's bar with no CROSS");
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(NearBar, holding.HoldShort.NodeId);
        Assert.True(aircraft.GroundSpeed < StoppedKts, $"{Callsign} should be stopped at 19R's bar; gs={aircraft.GroundSpeed:F1}");
    }

    /// <summary>Asserts the aircraft stops with its nose at 19R's bar, holding short at it.</summary>
    private void AssertStopsAtNearBar(Fixture session)
    {
        AircraftState aircraft = session.Aircraft;
        LatLon bar = session.Bar;
        TrueHeading alongEdge = aircraft.TrueHeading;
        double furthestPastFt = double.MinValue;
        for (int second = 0; second < 60; second++)
        {
            session.Engine.TickOneSecond();
            furthestPastFt = Math.Max(furthestPastFt, GeoMath.AlongTrackDistanceNm(Nose(aircraft), bar, alongEdge) * GeoMath.FeetPerNm);
        }

        output.WriteLine(
            $"{aircraft.Phases?.CurrentPhase?.GetType().Name} gs={aircraft.GroundSpeed:F1} furthest past the bar {furthestPastFt:F1} ft"
        );
        Assert.True(furthestPastFt <= NoseOverLineToleranceFt, $"{Callsign}'s nose went {furthestPastFt:F1} ft past 19R's bar with no CROSS");
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(NearBar, holding.HoldShort.NodeId);
    }

    /// <summary>Gives <c>TAXI H B</c> under <paramref name="mode"/> and returns the pilot's readback of it.</summary>
    private PilotSpeechText TaxiHBReadback(Fixture session, AutoCrossRunwayMode mode)
    {
        session.Engine.Scenario!.AutoCrossRunwayMode = mode;
        CommandResult taxi = session.Engine.SendCommand(Callsign, "TAXI H B");
        output.WriteLine($"TAXI H B under {mode}: {taxi.Success} — {taxi.Message} (readback '{taxi.PilotReadback?.Speech.Terminal}')");
        Assert.True(taxi.Success, taxi.Message);
        return Assert.IsType<HandlerReadback>(taxi.PilotReadback).Speech;
    }

    /// <summary>Ticks until the aircraft holds short of B (#1430), stopped, having crossed 19R's centreline once.</summary>
    private void AssertCrossesOnceAndHoldsAtB(Fixture session)
    {
        CrossingTracker tracker = new(session.Layout, session.Aircraft.Position);
        bool heldAtB = false;
        for (int second = 0; (second < 180) && !heldAtB; second++)
        {
            session.Engine.TickOneSecond();
            tracker.Sample(session.Aircraft.Position);
            heldAtB = session.Aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.NodeId: BNode };
        }

        output.WriteLine($"held at B: {heldAtB}; phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}; crossings={tracker.Crossings}");
        Assert.True(heldAtB, $"{Callsign} did not hold at B (#{BNode}); phase={session.Aircraft.Phases?.CurrentPhase?.GetType().Name}");
        Assert.Equal(1, tracker.Crossings);
        Assert.True(session.Aircraft.GroundSpeed < StoppedKts, $"{Callsign} should be stopped at B; gs={session.Aircraft.GroundSpeed:F1}");
    }

    /// <summary>
    /// Moves the aircraft on along its heading, still rolling, until its nose is 1 ft short of 19R's bar: too near its stop for an
    /// approach leg, so a TAXI's route leaves the bar with no segment ending at it.
    /// </summary>
    private static void MoveNoseToTheLine(Fixture session)
    {
        AircraftState aircraft = session.Aircraft;
        double aheadFt = NoseToFt(aircraft, session.Bar) - 1.0;
        aircraft.Position = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, aheadFt / GeoMath.FeetPerNm);
    }

    private static void AssertContiguous(TaxiRoute route)
    {
        for (int i = 1; i < route.Segments.Count; i++)
        {
            Assert.Equal(route.Segments[i - 1].ToNodeId, route.Segments[i].FromNodeId);
        }
    }

    /// <summary>Ticks up to <paramref name="maxSeconds"/>, sampling the aircraft's side of 19R on each second.</summary>
    private static void TickFor(Fixture session, int maxSeconds, CrossingTracker tracker)
    {
        for (int second = 0; second < maxSeconds; second++)
        {
            session.Engine.TickOneSecond();
            tracker.Sample(session.Aircraft.Position);
        }
    }

    private void TickToNoseWithin(Fixture session, double withinFt)
    {
        for (int second = 0; (second < 60) && (NoseToFt(session.Aircraft, session.Bar) > withinFt); second++)
        {
            session.Engine.TickOneSecond();
        }

        double noseFt = NoseToFt(session.Aircraft, session.Bar);
        output.WriteLine($"nose {noseFt:F1} ft from #{NearBar} at {session.Aircraft.GroundSpeed:F1} kt");
        Assert.InRange(noseFt, 100.0, withinFt);
        Assert.True(session.Aircraft.GroundSpeed > 15.0, $"{Callsign} should still be rolling; gs={session.Aircraft.GroundSpeed:F1}");
    }

    private static void TickUntilStopped(Fixture session, int maxSeconds)
    {
        for (int second = 0; (second < maxSeconds) && (session.Aircraft.GroundSpeed >= StoppedKts); second++)
        {
            session.Engine.TickOneSecond();
        }
    }

    private void WriteRoute(TaxiRoute route)
    {
        output.WriteLine($"segments={route.Segments.Count}");
        output.WriteLine($"  [{string.Join(" ", route.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}({s.TaxiwayName})"))}]");
        output.WriteLine(
            $"  holds=[{string.Join(
                " | ",
                route.HoldShortPoints.Select(h => $"{h.NodeId}:{h.Reason}:{h.TargetName}:cleared={h.IsCleared}:ends={h.EndsNoDestinationRoute}")
            )}]"
        );
    }

    private static TaxiRoute RequireRoute(AircraftState aircraft) => Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);

    private static HoldShortPoint RequireHold(TaxiRoute route, int nodeId) => Assert.IsType<HoldShortPoint>(route.GetHoldShortAt(nodeId));

    private static LatLon Nose(AircraftState aircraft) =>
        GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0 / GeoMath.FeetPerNm);

    private static double NoseToFt(AircraftState aircraft, LatLon node) => GeoMath.DistanceNm(Nose(aircraft), node) * GeoMath.FeetPerNm;

    private static double NosePastFt(AircraftState aircraft, LatLon bar, TrueHeading alongEdge) =>
        GeoMath.AlongTrackDistanceNm(Nose(aircraft), bar, alongEdge) * GeoMath.FeetPerNm;

    private static Fixture? Load()
    {
        // Pinned to the recorded layout: the restored exit and the bar named here are the recorded graph's node ids.
        var groundData = RecordingGroundData.VersionPinned(BundlePath, "an arrival taxiing toward the parallel's bar");
        if (groundData.GetLayout("SFO") is not { } layout)
        {
            return null;
        }

        TestVnasData.EnsureInitialized();
        using RecordingArchive archive = Assert.IsType<RecordingArchive>(RecordingLoader.OpenArchive(BundlePath));
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.Replay(archive.ToBaseSessionRecording(), 0);
        TimedSnapshot snapshot = Assert.IsType<TimedSnapshot>(archive.ReadSnapshotAt(RestoreAtSeconds));
        engine.RestoreFromSnapshot(snapshot.State);
        AircraftState aircraft = Assert.IsType<AircraftState>(engine.FindAircraft(Callsign));
        return new Fixture(engine, layout, aircraft);
    }

    private sealed record Fixture(SimulationEngine Engine, AirportGroundLayout Layout, AircraftState Aircraft)
    {
        public LatLon Bar => Layout.Nodes[NearBar].Position;
    }

    /// <summary>Counts the aircraft's sign changes across 19R's centreline.</summary>
    private sealed class CrossingTracker
    {
        private readonly LatLon _threshold;
        private readonly TrueHeading _heading;
        private int _lastSign;

        public CrossingTracker(AirportGroundLayout layout, LatLon start)
        {
            GroundRunway runway = Assert.IsType<GroundRunway>(layout.FindRunway("19R"));
            RunwayRectangle rect = RunwayCrossingDetector.BuildRunwayRectangle(runway);
            _threshold = new LatLon(rect.RefLat, rect.RefLon);
            _heading = rect.TrueHeading;
            _lastSign = SignAt(start);
        }

        public int Crossings { get; private set; }

        public void Sample(LatLon position)
        {
            int sign = SignAt(position);
            if ((sign != 0) && (_lastSign != 0) && (sign != _lastSign))
            {
                Crossings++;
            }

            if (sign != 0)
            {
                _lastSign = sign;
            }
        }

        private int SignAt(LatLon position) => Math.Sign(GeoMath.SignedCrossTrackDistanceNm(position, _threshold, _heading));
    }
}

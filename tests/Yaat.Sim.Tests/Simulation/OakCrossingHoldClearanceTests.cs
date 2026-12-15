using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Clearances given while the aircraft holds short of 28R on its way to 28L: a CTO naming 28R departs it from the
/// intersection, and a CROSS in the same transmission is carried into the clearance's implicit taxi or refused
/// whole. Shares the S1-OAK-P harness with <see cref="OakCtoAtTaxiwayHoldShortTests"/>.
/// </summary>
public class OakCrossingHoldClearanceTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    // ---- At the hold short of 28R on J, crossed on the way to 28L (TAXI D J RWY 28L) ----
    /// <summary>
    /// Held short of 28R on the way to 28L, <c>CTO 28R</c> departs 28R from J, an intersection departure, and 28R becomes the
    /// assigned runway: the pilot reads the departure point back, "cleared for takeoff runway 28R at J" (7110.65 3-9-10.b).
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cto28R_Departs28R()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        CommandResult cto = SendCto(engine, "CTO 28R");

        AssertReadsBack28RAtJ(engine, cto);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal("28R", aircraft.Procedure.DepartureRunway);
        AircraftState rolling = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, NamedRunwayTakeoffLimitSeconds, "in TakeoffPhase");
        Assert.Equal("28R", rolling.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Held short of 28R on the way to 28L, <c>CTO 28L</c> needs the crossing of 28R: the pilot says unable, nothing changes.</summary>
    [Fact]
    public void CrossingHoldOf28R_Cto28L_SaysUnableNeedToCross28R()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        CommandResult result = AssertRefusedSaying(engine, "CTO 28L", ", unable, need to cross runway two eight right");

        Assert.Equal("unable, need to cross runway 28R", result.PilotUnable?.Terminal);
        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal("28L", after.Phases?.AssignedRunway?.Designator);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>Held short of 28R on the way to 28L, <c>CTO 33</c> names neither: the pilot queries it, nothing changes.</summary>
    [Fact]
    public void CrossingHoldOf28R_Cto33_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        AssertRefusedSaying(engine, "CTO 33", ", confirm runway three three? we're holding short of runway two eight right for two eight left");

        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal("28L", after.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// Held short of 28R/10L on J on the way to 28L, <c>CTO 10L</c> names the opposite end: the aircraft departs 10L, from J, an
    /// intersection departure for 10L as well, read back "cleared for takeoff runway 10L at J".
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cto10L_Departs10L()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        CommandResult cto = SendCto(engine, "CTO 10L");

        PilotSpeechText readback = AppliedCtoReadback(engine, cto);
        Assert.StartsWith("cleared for takeoff runway 10L at J", readback.Terminal);
        Assert.Contains("cleared for takeoff runway one zero left at juliett", readback.Tts);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal("10L", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal("10L", aircraft.Procedure.DepartureRunway);
        AircraftState rolling = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, NamedRunwayTakeoffLimitSeconds, "in TakeoffPhase");
        Assert.Equal("10L", rolling.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// Held short of 28R on the way to 28L, a bare <c>CTO</c>, <c>CTOMLT</c> or <c>LUAW</c> is judged as one for the assigned runway
    /// 28L: the pilot says unable to cross 28R and nothing changes.
    /// </summary>
    [Theory]
    [InlineData("CTO")]
    [InlineData("CTOMLT")]
    [InlineData("LUAW")]
    public void CrossingHoldOf28R_BareTakeoffOrLineUp_SaysUnableNeedToCross28R(string command)
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        CommandResult result = AssertRefusedSaying(engine, command, ", unable, need to cross runway two eight right");

        Assert.Equal("unable, need to cross runway 28R", result.PilotUnable?.Terminal);
        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal("28L", after.Phases?.AssignedRunway?.Designator);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>
    /// Held short of 28R on J on the way to 28L, <c>LUAW 28R</c> lines up on 28R at J; the takeoff clearance that follows reads back
    /// "cleared for takeoff runway 28R at J".
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Luaw28RThenCto_ReadsBackAtJ()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);
        SendCto(engine, "LUAW 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");

        CommandResult cto = SendCto(engine, "CTO");

        AssertReadsBack28RAtJ(engine, cto);
    }

    /// <summary>
    /// Held short of 28R on J on the way to 28L, <c>LUAW 28R</c> lines up on 28R at J and remembers J; a <c>RWY 28L</c> afterwards changes
    /// the runway, so the takeoff clearance that follows is for 28L and does not name J, which is where 28R was entered.
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Luaw28RThenRwy28L_Cto_ReadsBackNoIntersection()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);
        SendCto(engine, "LUAW 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("J", engine.FindAircraft(Callsign)!.Phases?.LineUpIntersectionTaxiway);

        CommandResult runway = engine.SendCommand(Callsign, "RWY 28L");
        Assert.True(runway.Success, $"RWY 28L refused: {runway.Message}");
        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.LineUpIntersectionTaxiway);
        CommandResult cto = engine.SendCommand(Callsign, "CTO");
        Output.WriteLine($"[CTO] success={cto.Success} message={cto.Message}");

        PilotSpeechText readback = AppliedCtoReadback(engine, cto);
        Assert.StartsWith("cleared for takeoff runway 28L", readback.Terminal);
        Assert.DoesNotContain(" at J", readback.Terminal);
    }

    // ---- At the hold short of 28R on J re-armed by the controller (TAXI D J HS 28R RWY 28L) ----
    /// <summary>
    /// Held short of 28R on J, a crossing on the way to 28L that the controller re-armed with <c>HS 28R</c>: <c>CTO 28L</c> needs
    /// that crossing, so the pilot says unable and nothing changes.
    /// </summary>
    [Fact]
    public void ExplicitHsCrossingHoldOf28R_Cto28L_SaysUnableNeedToCross28R()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort);
        HoldingShortPhase holding = AssertHeldShortOfExplicitRunwayHold(engine);

        CommandResult result = AssertRefusedSaying(engine, "CTO 28L", ", unable, need to cross runway two eight right");

        Assert.Equal("unable, need to cross runway 28R", result.PilotUnable?.Terminal);
        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal("28L", after.Phases?.AssignedRunway?.Designator);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>
    /// Held short of 28R on J, a crossing on the way to 28L that the controller re-armed with <c>HS 28R</c>: a bare <c>CTO</c> is
    /// judged as one for 28L, so the pilot says unable to cross 28R and nothing changes.
    /// </summary>
    [Fact]
    public void ExplicitHsCrossingHoldOf28R_BareCto_SaysUnableNeedToCross28R()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort);
        HoldingShortPhase holding = AssertHeldShortOfExplicitRunwayHold(engine);

        CommandResult result = AssertRefusedSaying(engine, "CTO", ", unable, need to cross runway two eight right");

        Assert.Equal("unable, need to cross runway 28R", result.PilotUnable?.Terminal);
        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal("28L", after.Phases?.AssignedRunway?.Designator);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>
    /// Held short of 28R on J, a crossing on the way to 28L that the controller re-armed with <c>HS 28R</c>: <c>CTO 28R</c> departs
    /// 28R from J, which becomes the assigned runway.
    /// </summary>
    [Fact]
    public void ExplicitHsCrossingHoldOf28R_Cto28R_Departs28R()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J HS 28R RWY 28L", HoldShortReason.ExplicitHoldShort);
        AssertHeldShortOfExplicitRunwayHold(engine);

        CommandResult cto = SendCto(engine, "CTO 28R");

        AssertReadsBack28RAtJ(engine, cto);
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal("28R", aircraft.Procedure.DepartureRunway);
        AircraftState rolling = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, NamedRunwayTakeoffLimitSeconds, "in TakeoffPhase");
        Assert.Equal("28R", rolling.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Lined up on 28R at E, <c>CTO 10L</c> names the other end: a different runway, so the pilot queries it.</summary>
    [Fact]
    public void LinedUpOn28R_Cto10L_ConfirmsRunway_StoresNothing()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        LineUpAtE(engine);

        AssertRefusedSaying(engine, "CTO 10L", "confirm runway one zero left? we're lined up on runway two eight right");

        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.IsType<LinedUpAndWaitingPhase>(after.Phases?.CurrentPhase);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// Held short of J with no runway assigned, <c>CTO 28L</c> needs the crossing of 28R/10L on J: with no active end listed the
    /// pilot names the end parallel to the runway named (28R, within 45° of 28L), not the end nearer the aircraft, and nothing
    /// is assigned.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_NoAssignedRunway_Cto28L_NamesTheParallelEndToCross()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Phases!.AssignedRunway = null;
        Assert.NotEqual("28R", RunwayCrossingEnd.Spoken(aircraft, "28R/10L", aircraft.Ground.Layout, ActiveRunways.Empty));

        AssertRefusedSaying(engine, "CTO 28L", "unable, need to cross runway two eight right, holding short of juliett");

        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.AssignedRunway);
    }

    /// <summary>
    /// Held short of K on D, the implicit taxi to 33 reaches its bar along K with no runway to cross (the reach path), and traffic
    /// stands at rest on K between the aircraft and that bar: <c>CTO 33</c> draws the pilot's unable, and the runway the reach path
    /// assigned for the taxi is restored to 28R.
    /// </summary>
    [Fact]
    public void HeldShortOfK_TrafficOnK_Cto33_SaysUnable_RestoresTheRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("K");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        TaxiRoute? route = ImplicitRoute(engine, "K", "33");
        LogRoute("K to 33", route);
        Assert.NotNull(route);
        Assert.DoesNotContain(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.RunwayCrossing);
        Assert.Contains(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.DestinationRunway);
        TaxiRouteSegment onK = route.Segments.Last(s => string.Equals(s.TaxiwayName, "K", StringComparison.OrdinalIgnoreCase));
        LatLon from = aircraft.Ground.Layout!.Nodes[onK.FromNodeId].Position;
        LatLon to = aircraft.Ground.Layout.Nodes[onK.ToNodeId].Position;
        double alongK = GeoMath.BearingTo(from, to);
        AddTraffic(engine, GeoMath.ProjectPoint(from, new TrueHeading(alongK), GeoMath.DistanceNm(from, to) / 2.0), alongK, TrafficState.AtRest);

        CommandResult result = AssertRefusedSaying(engine, "CTO 33", ", unable, traffic on kilo");

        Assert.Equal("unable, traffic on K", result.PilotUnable?.Terminal);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Null(after.Phases?.DepartureClearance);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
        Assert.Equal("28R", after.Procedure.DepartureRunway);
        Assert.True(IsHoldingShortOf(after, "K"));
    }

    /// <summary>Taxiing to 28R, <c>CTO 28L</c> draws the pilot's query naming the runway it taxis to, and nothing is stored.</summary>
    [Fact]
    public void TaxiingTo28R_Cto28L_ConfirmsRunway()
    {
        SimulationEngine engine = EngineTaxiing("TAXI D C HS E RWY 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is TaxiingPhase, TaxiToHoldLimitSeconds, "taxiing");

        AssertRefusedSaying(engine, "CTO 28L", "confirm runway two eight left? we're taxiing to runway two eight right");

        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.DepartureClearance);
    }

    // ---- CROSS {runway} with a takeoff or line-up clearance in the same transmission, at a taxiway hold short ----
    /// <summary>
    /// Held short of J on D, <c>CROSS 28R; CTO 28L</c>: the CROSS installs nothing and the CTO, fired from the queue on the next
    /// tick, carries the crossing into its implicit taxi along J, which crosses 28R cleared and departs 28L from J.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_Cross28RThenCto28L_Departs28LViaJ()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        SendCto(engine, "CROSS 28R; CTO 28L");

        AircraftState sent = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, sent.Phases?.CurrentPhase);
        Assert.Null(sent.Phases?.DepartureClearance);
        engine.TickOneSecond();
        AssertImplicitRouteTo28LCrosses28RCleared(engine);
        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Held short of J on D, <c>CROSS 28R, CTO 28L</c> in one block departs 28L via J as the sequenced form does.</summary>
    [Fact]
    public void HeldShortOfJ_Cross28RWithCto28L_Departs28LViaJ()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        SendCto(engine, "CROSS 28R, CTO 28L");

        AssertImplicitRouteTo28LCrosses28RCleared(engine);
        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Held short of J on D, <c>CROSS 28R; LUAW 28L</c> crosses 28R on J and lines up on 28L at J.</summary>
    [Fact]
    public void HeldShortOfJ_Cross28RThenLuaw28L_LinesUpOn28LAtJ()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        SendCto(engine, "CROSS 28R; LUAW 28L");

        engine.TickOneSecond();
        AssertImplicitRouteTo28LCrosses28RCleared(engine);
        AircraftState linedUp = TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("28L", linedUp.Phases?.AssignedRunway?.Designator);
        Assert.Equal("J", linedUp.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>Held short of J on D, <c>CROSS 28L; CTO 28L</c> names the takeoff runway as a crossing: refused whole, nothing applied.</summary>
    [Fact]
    public void HeldShortOfJ_Cross28LThenCto28L_RefusedWhole()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        CommandResult result = AssertTransmissionRefusedAndStillHeld(engine, "J", "CROSS 28L; CTO 28L");

        Assert.Equal("CROSS 28L: 28L is the runway of the takeoff clearance", result.Message);
    }

    /// <summary>Held short of J on D, <c>CROSS 33; CTO 28L</c> names a runway the route to 28L never crosses: refused whole.</summary>
    [Fact]
    public void HeldShortOfJ_Cross33ThenCto28L_RefusedWhole()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        CommandResult result = AssertTransmissionRefusedAndStillHeld(engine, "J", "CROSS 33; CTO 28L");

        Assert.Equal("CROSS 33 not applied — the route crosses no runway 33", result.Message);
    }

    /// <summary>
    /// Held short of J on D with no runway assigned (the assignment its taxi made removed), <c>CROSS 33; CTO</c>: the clearance has no
    /// runway, so no implicit taxi carries the crossing, and the transmission is refused whole, nothing applied.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_NoRunway_Cross33ThenCto_RefusedWhole()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Phases!.AssignedRunway = null;
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        int queuedBefore = aircraft.Queue.Blocks.Count;

        CommandResult result = engine.SendCommand(Callsign, "CROSS 33; CTO");
        Output.WriteLine($"[CROSS 33; CTO] success={result.Success} message={result.Message}");
        Assert.False(result.Success, $"CROSS 33; CTO with no runway was accepted: {result.Message}");
        Assert.Equal("CROSS 33: no departure route to carry the crossing", result.Message);
        TickUnableHoldCheck(engine);

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Equal(queuedBefore, after.Queue.Blocks.Count);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>
    /// Held short of E on C, <c>CROSS 28R; CTO 28L</c>: E never reaches 28L, so the implicit taxi to it does not resolve and nothing
    /// carries the crossing; the transmission is refused whole, nothing applied.
    /// </summary>
    [Fact]
    public void HeldShortOfE_Cross28RThenCto28L_NoImplicitTaxi_RefusedWhole()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");

        CommandResult result = AssertTransmissionRefusedAndStillHeld(engine, "E", "CROSS 28R; CTO 28L");

        Assert.Equal("CROSS 28R: no departure route to carry the crossing", result.Message);
    }

    /// <summary>
    /// Held short of J on D and held for release, <c>CROSS 28R; CTO 28L</c>: the CTO waits in the queue for the release, carrying
    /// the crossing through a snapshot of its block, and once released departs 28L via J across 28R.
    /// </summary>
    [Fact]
    public void HeldForRelease_HeldShortOfJ_Cross28RThenCto28L_WaitsThenDepartsAcross28R()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Ground.HeldForRelease = true;

        SendCto(engine, "CROSS 28R; CTO 28L");
        TickUnableHoldCheck(engine);

        AircraftState waiting = engine.FindAircraft(Callsign)!;
        Assert.True(IsHoldingShortOf(waiting, "J"), $"{Callsign} left the hold short of J while held for release");
        CommandBlock queued = Assert.Single(waiting.Queue.Blocks, b => !b.IsApplied);
        Assert.True(queued.WaitingForRelease);
        Assert.Equal("28R", Assert.Single(queued.CrossingsClearedInTransmission ?? []));
        var restored = CommandBlock.FromSnapshot(JsonSerializer.Deserialize<CommandBlockDto>(JsonSerializer.Serialize(queued.ToSnapshot()))!);
        Assert.Equal("28R", Assert.Single(restored.CrossingsClearedInTransmission ?? []));

        Assert.True(engine.SendCommand(Callsign, $"REL {Callsign}").Success);
        TickUntil(
            engine,
            a => a.Ground.AssignedTaxiRoute?.HoldShortPoints.Exists(Is28LDestination) == true,
            CtoToTakeoffLimitSeconds,
            "taxiing for 28L"
        );
        AssertImplicitRouteTo28LCrosses28RCleared(engine);
        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// At the crossing hold of 28R on the way to 28L (<c>TAXI D J RWY 28L</c>), <c>CROSS 28R; CTO 28L</c> crosses 28R and departs
    /// 28L: the CTO fires after the crossing, as part A's crossing hold already did.
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cross28RThenCto28L_Departs28L()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        SendCto(engine, "CROSS 28R; CTO 28L");

        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// At the crossing hold of 28R on the way to 28L (<c>TAXI D J RWY 28L</c>), <c>CROSS 28R, CTO 28L</c> in one block, the 7110.65
    /// 3-9-10.e transmission, crosses 28R and departs 28L as the sequenced form does.
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cross28RWithCto28L_Departs28L()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        CommandResult cto = SendCto(engine, "CROSS 28R, CTO 28L");

        Assert.Contains("28L", cto.PilotReadback?.Speech.Terminal ?? "");
        Assert.DoesNotContain("cleared for takeoff runway 28R", cto.PilotReadback?.Speech.Terminal ?? "");
        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// At the crossing hold of 28R on the way to 28L (<c>TAXI D J RWY 28L</c>), <c>CROSS 28R, CTO</c> in one block crosses 28R and
    /// departs 28L: the crossing is applied first, so the bare takeoff clearance has nothing left to cross.
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cross28RWithBareCto_Departs28L()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        CommandResult cto = SendCto(engine, "CROSS 28R, CTO");

        Assert.Contains("28L", cto.PilotReadback?.Speech.Terminal ?? "");
        Assert.DoesNotContain("cleared for takeoff runway 28R", cto.PilotReadback?.Speech.Terminal ?? "");
        AircraftState airborne = TickUntil(engine, a => !a.IsOnGround, CtoToTakeoffLimitSeconds, "airborne");
        Assert.Equal("28L", airborne.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// At the crossing hold of 28R on the way to 28L (<c>TAXI D J RWY 28L</c>), <c>CROSS 28R, LUAW 28L</c> in one block crosses 28R
    /// and lines up on 28L as the sequenced form does.
    /// </summary>
    [Fact]
    public void CrossingHoldOf28R_Cross28RWithLuaw28L_LinesUpOn28L()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D J RWY 28L", HoldShortReason.RunwayCrossing);

        SendCto(engine, "CROSS 28R, LUAW 28L");

        AircraftState linedUp = TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("28L", linedUp.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// From the ramp, <c>TAXI D C HS J RWY 28R; CROSS 28R; CTO 28L</c> in two identical runs, one of which restores its queued blocks
    /// from their snapshot during the taxi: the restored CROSS, fired at the hold short of J, carries into the CTO as the live one
    /// does, so both runs install the same routes up to the CTO's route to 28L (no J-across-28R route of the CROSS's own before it).
    /// </summary>
    [Fact]
    public void FromTheRamp_TaxiHsJThenCross28RThenCto28L_QueueRestoredDuringTheTaxi_InstallsTheLiveRoute()
    {
        const string Transmission = "TAXI D C HS J RWY 28R; CROSS 28R; CTO 28L";
        SimulationEngine live = EngineTaxiing(Transmission);
        SimulationEngine restored = EngineTaxiing(Transmission);
        TickUnableHoldCheck(live);
        TickUnableHoldCheck(restored);
        RestoreQueuedBlocksFromTheirSnapshot(restored.FindAircraft(Callsign)!);

        List<string> liveRoutes = RoutesUntilTaxiingFor28L(live, "live");
        List<string> restoredRoutes = RoutesUntilTaxiingFor28L(restored, "restored");

        Assert.Equal(liveRoutes, restoredRoutes);
    }
}

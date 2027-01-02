using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A clearance naming a runway, given at a taxiway hold short: whether the runway is confirmed, refused, or
/// stored, when the implicit taxi cannot resolve and when the route never reaches the named end. Shares the
/// S1-OAK-P harness with <see cref="OakCtoAtTaxiwayHoldShortTests"/>.
/// </summary>
public class OakHoldShortRunwayClearanceTests(ITestOutputHelper output, OakPrefixFixture prefix) : OakCtoAtTaxiwayHoldShortTestsBase(output, prefix)
{
    /// <summary>
    /// A CTO at a taxiway hold short whose implicit taxi to the assigned runway cannot be resolved (here: no ground layout,
    /// so <c>TAXI E RWY 28R</c> fails) keeps the aircraft held, stores the takeoff clearance on its route for the runway
    /// it already goes on to, and reads back where it holds: "cleared for takeoff runway 28R, holding short of E".
    /// </summary>
    [Fact]
    public void ImplicitTaxiUnresolvable_Cto_KeepsTheHold_ReadsBackHoldingShort()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy28R = Oak28R();
        (AircraftState ac, HoldingShortPhase holding) = HeldShortOfEWithoutLayout(rwy28R);
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy28R));

        CommandResult result = DispatchCto(ac);

        Assert.True(result.Success, $"CTO refused: {result.Message}");
        Assert.Equal("cleared for takeoff runway 28R, holding short of E", result.PilotReadback?.Speech.Terminal);
        Assert.Equal("cleared for takeoff runway two eight right, holding short of echo", result.PilotReadback?.Speech.Tts);
        Assert.NotNull(ac.Phases!.DepartureClearance);
        Assert.Equal(ClearanceType.ClearedForTakeoff, ac.Phases.DepartureClearance!.Type);
        AssertStillHeldAfterTenSeconds(ac, holding, rwy28R);
    }

    /// <summary>
    /// A LUAW at a taxiway hold short whose implicit taxi to the assigned runway cannot be resolved keeps the aircraft held as a CTO
    /// there does, stores the line-up on its route, and reads back where it holds: "line up and wait runway 28R, holding short of E".
    /// </summary>
    [Fact]
    public void ImplicitTaxiUnresolvable_Luaw_KeepsTheHold_ReadsBackHoldingShort()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy28R = Oak28R();
        (AircraftState ac, HoldingShortPhase holding) = HeldShortOfEWithoutLayout(rwy28R);
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy28R));

        CommandResult result = CommandDispatcher.Dispatch(new LineUpAndWaitCommand(), ac, TestDispatch.Context(Random.Shared));
        Output.WriteLine($"[LUAW] success={result.Success} message={result.Message}");
        Output.WriteLine($"[LUAW] readback terminal={result.PilotReadback?.Speech.Terminal} spoken={result.PilotReadback?.Speech.Tts}");

        Assert.True(result.Success, $"LUAW refused: {result.Message}");
        Assert.Equal("line up and wait runway 28R, holding short of E", result.PilotReadback?.Speech.Terminal);
        Assert.Equal("line up and wait runway two eight right, holding short of echo", result.PilotReadback?.Speech.Tts);
        Assert.Equal(ClearanceType.LineUpAndWait, ac.Phases!.DepartureClearance?.Type);
        Assert.Null(ac.Phases.LineUpIntersectionTaxiway);
        AssertStillHeldAfterTenSeconds(ac, holding, rwy28R);
    }

    /// <summary>
    /// A "without delay" LUAW at a taxiway hold short whose implicit taxi cannot be resolved leaves the aircraft standing, so its
    /// readback drops "without delay": "line up and wait runway 28R, holding short of E".
    /// </summary>
    [Fact]
    public void ImplicitTaxiUnresolvable_LuawWithoutDelay_DropsWithoutDelay_ReadsBackHoldingShort()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy28R = Oak28R();
        AircraftState ac = HeldShortOfEWithoutLayout(rwy28R).Aircraft;
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy28R));

        CommandResult result = CommandDispatcher.Dispatch(new LineUpAndWaitCommand { WithoutDelay = true }, ac, TestDispatch.Context(Random.Shared));

        Assert.True(result.Success, $"LUAW WD refused: {result.Message}");
        Assert.Equal("line up and wait runway 28R, holding short of E", result.PilotReadback?.Speech.Terminal);
        Assert.Equal("line up and wait runway two eight right, holding short of echo", result.PilotReadback?.Speech.Tts);
    }

    /// <summary>
    /// A bare CTO at a taxiway hold short with no runway assigned is refused. One naming the runway the route goes on to, with no layout
    /// for an implicit taxi, is stored for it and the aircraft stays held short of E.
    /// </summary>
    [Fact]
    public void NoAssignedRunway_Cto_KeepsTheHold()
    {
        TestVnasData.EnsureInitialized();
        RunwayInfo rwy28R = Oak28R();
        (AircraftState ac, HoldingShortPhase holding) = HeldShortOfEWithoutLayout(assignedRunway: null);
        using IDisposable _ = NavigationDatabase.ScopedOverride(TestNavDbFactory.WithRunways(rwy28R));

        Assert.False(DispatchCto(ac).Success);
        Assert.Null(ac.Phases?.AssignedRunway);

        CommandResult result = CommandDispatcher.Dispatch(
            new ClearedForTakeoffCommand(new DefaultDeparture()) { Runway = "28R" },
            ac,
            TestDispatch.Context(Random.Shared)
        );

        Assert.True(result.Success, $"CTO refused: {result.Message}");
        Assert.Equal("cleared for takeoff runway 28R, holding short of E", result.PilotReadback?.Speech.Terminal);
        AssertStillHeldAfterTenSeconds(ac, holding, rwy28R);
    }

    /// <summary>
    /// Held short of E with no ground layout, <c>CTO 33</c> names a runway whose implicit taxi cannot be judged: the pilot queries
    /// the runway, and nothing changes: no clearance is stored, the assigned runway stays 28R and the aircraft stays held.
    /// </summary>
    [Fact]
    public void HeldShortOfE_NoLayout_Cto33_ConfirmsRunway()
    {
        TestVnasData.EnsureInitialized();
        Assert.NotNull(NavigationDatabase.Instance.GetRunway("OAK", "33"));
        RunwayInfo rwy28R = Oak28R();
        (AircraftState ac, HoldingShortPhase holding) = HeldShortOfEWithoutLayout(rwy28R);
        string? departureRunwayBefore = ac.Procedure.DepartureRunway;

        CommandResult result = CommandDispatcher.Dispatch(
            new ClearedForTakeoffCommand(new DefaultDeparture()) { Runway = "33" },
            ac,
            TestDispatch.Context(Random.Shared)
        );
        Output.WriteLine($"[CTO 33] success={result.Success} message={result.Message} spoken={result.PilotUnable?.Tts}");

        Assert.False(result.Success, $"CTO 33 without a layout was accepted: {result.Message}");
        Assert.Equal("confirm runway 33? we're holding short of E for 28R", result.PilotUnable?.Terminal);
        Assert.Null(ac.Phases!.DepartureClearance);
        Assert.Equal("28R", ac.Phases.AssignedRunway?.Designator);
        Assert.Equal(departureRunwayBefore, ac.Procedure.DepartureRunway);
        AssertStillHeldAfterTenSeconds(ac, holding, rwy28R);
    }

    /// <summary>
    /// Held short of K on D, 33's hold line is reached along K without crossing another runway: <c>CTO 33</c> is an intersection
    /// departure from 33 at K. The runway becomes the assigned and departure runway, and the pilot reads it back in full.
    /// </summary>
    [Fact]
    public void HeldShortOfK_Cto33_DepartsRunway33AtK()
    {
        SimulationEngine engine = EngineHoldingShortOf("K");

        CommandResult cto = SendCto(engine, "CTO 33");

        Assert.StartsWith("cleared for takeoff runway 33 at K", cto.PilotReadback?.Speech.Terminal ?? "");
        Assert.Contains("cleared for takeoff runway three three at kilo", cto.PilotReadback?.Speech.Tts ?? "");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal("33", aircraft.Phases?.AssignedRunway?.Designator);
        Assert.Equal("33", aircraft.Procedure.DepartureRunway);
        AircraftState rolling = TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, NamedRunwayTakeoffLimitSeconds, "in TakeoffPhase");
        Assert.Equal("33", rolling.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// Held short of K on D with a takeoff clearance for 28R stored on its route, <c>CTO 33</c> departs 33 at K, a runway
    /// change: the controller is warned, naming the clearance that changed the runway ("takeoff clearance names runway 33 …"), that
    /// the takeoff clearance issued for 28R is void.
    /// </summary>
    [Fact]
    public void HeldShortOfK_TakeoffClearanceStoredFor28R_Cto33_WarnsOfTheRunwayChange()
    {
        SimulationEngine engine = EngineHoldingShortOf("K");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        Assert.Equal("28R", aircraft.Procedure.DepartureRunway);
        aircraft.Phases!.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.ClearedForTakeoff,
            Departure = new DefaultDeparture(),
        };
        aircraft.PendingWarnings.Clear();

        SendCto(engine, "CTO 33");

        AircraftState after = engine.FindAircraft(Callsign)!;
        Output.WriteLine($"[CTO 33] warnings=[{string.Join(" | ", after.PendingWarnings)}]");
        Assert.Equal("33", after.Procedure.DepartureRunway);
        Assert.Contains(
            after.PendingWarnings,
            w =>
                w.StartsWith("takeoff clearance names runway 33 but the departure runway assigned is 28R", StringComparison.Ordinal)
                && w.Contains("the takeoff clearance issued for 28R is void", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// Held short of K on D with a takeoff clearance for 28R stored on its route, <c>LUAW 33</c> changes the departure runway: the
    /// warning names the clearance that changed it, "line up and wait clearance names runway 33 …".
    /// </summary>
    [Fact]
    public void HeldShortOfK_TakeoffClearanceStoredFor28R_Luaw33_WarnsOfTheRunwayChange()
    {
        SimulationEngine engine = EngineHoldingShortOf("K");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Phases!.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.ClearedForTakeoff,
            Departure = new DefaultDeparture(),
        };
        aircraft.PendingWarnings.Clear();

        SendCto(engine, "LUAW 33");

        AircraftState after = engine.FindAircraft(Callsign)!;
        Output.WriteLine($"[LUAW 33] warnings=[{string.Join(" | ", after.PendingWarnings)}]");
        Assert.Contains(
            after.PendingWarnings,
            w => w.StartsWith("line up and wait clearance names runway 33 but the departure runway assigned is 28R", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// Held short of J on D, 28L's hold line on J lies beyond 28R: the clearance does not include that crossing, so the pilot says
    /// unable, naming the runway to cross, and stays held short of J with the assigned runway and route unchanged.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_Cto28L_NeedsToCross28R_SaysUnable_KeepsTheHold()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        CommandResult result = AssertRefusedAndStillHeld(engine, "J", "CTO 28L");

        Assert.Equal("unable, need to cross runway 28R, holding short of J", result.PilotUnable!.Terminal);
        Assert.Contains("unable, need to cross runway two eight right, holding short of juliett", result.PilotUnable.Tts);
    }

    /// <summary>
    /// Held short of E on C, E reaches no runway but 28R/10L: <c>CTO 33</c> draws the pilot's query instead of a takeoff, and
    /// nothing changes.
    /// </summary>
    [Fact]
    public void HeldShortOfE_Cto33_NeverReaches_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        Assert.Null(ImplicitRoute(engine, "E", "33"));

        CommandResult result = AssertRefusedAndStillHeld(engine, "E", "CTO 33");

        Assert.Equal("confirm runway 33? we're holding short of E for 28R", result.PilotUnable!.Terminal);
        Assert.Contains("confirm runway three three? we're holding short of echo for two eight right", result.PilotUnable.Tts);
    }

    /// <summary>Held short of E on C, <c>CTO 28L</c> draws the same query: E does not reach 28L.</summary>
    [Fact]
    public void HeldShortOfE_Cto28L_NeverReaches_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        Assert.Null(ImplicitRoute(engine, "E", "28L"));

        CommandResult result = AssertRefusedAndStillHeld(engine, "E", "CTO 28L");

        Assert.Contains("confirm runway two eight left? we're holding short of echo for two eight right", result.PilotUnable!.Tts);
    }

    /// <summary>
    /// Held short of J on D, the implicit taxi to 33 resolves but never reaches 33's hold line (it stops where the route needs C): the
    /// pilot queries the runway and the aircraft does not leave the hold.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_Cto33_RouteNeverReaches_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        TaxiRoute? route = ImplicitRoute(engine, "J", "33");
        LogRoute("J to 33", route);
        Assert.NotNull(route);
        Assert.DoesNotContain(route.HoldShortPoints, hs => hs.Reason == HoldShortReason.DestinationRunway);

        CommandResult result = AssertRefusedAndStillHeld(engine, "J", "CTO 33");

        Assert.Contains("confirm runway three three? we're holding short of juliett for two eight right", result.PilotUnable!.Tts);
    }

    /// <summary>
    /// Lined up on 28R at E, <c>CTO 28L</c> names a runway the aircraft is not on: the pilot queries it and no clearance is
    /// stored, so the aircraft stays lined up and waiting.
    /// </summary>
    [Fact]
    public void LinedUpOn28R_Cto28L_ConfirmsRunway_StoresNothing()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        LineUpAtE(engine);

        CommandResult result = engine.SendCommand(Callsign, "CTO 28L");
        Output.WriteLine($"[CTO 28L] success={result.Success} message={result.Message} spoken={result.PilotUnable?.Tts}");

        Assert.False(result.Success, $"CTO 28L lined up on 28R was accepted: {result.Message}");
        Assert.Equal("confirm runway 28L? we're lined up on runway 28R", result.PilotUnable?.Terminal);
        Assert.Contains("confirm runway two eight left? we're lined up on runway two eight right", result.PilotUnable?.Tts ?? "");
        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.IsType<LinedUpAndWaitingPhase>(after.Phases?.CurrentPhase);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Lined up on 28R at E, <c>CTO 28R</c> names the runway it is on: the clearance a bare CTO there is.</summary>
    [Fact]
    public void LinedUpOn28R_Cto28R_IsABareCto()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        LineUpAtE(engine);

        CommandResult cto = SendCto(engine, "CTO 28R");

        Assert.Contains("cleared for takeoff runway two eight right at echo", AppliedCtoReadback(engine, cto).Tts);
        TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, CtoToTakeoffLimitSeconds, "in TakeoffPhase");
    }

    /// <summary>
    /// Held short of 28R at the end of <c>TAXI D C E RWY 28R</c>, <c>CTO 28L</c> draws the pilot's query naming the runway it
    /// holds short of, and the aircraft stays held.
    /// </summary>
    [Fact]
    public void HoldingShortOf28R_Cto28L_ConfirmsRunway_KeepsTheHold()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D C E RWY 28R");
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        CommandResult result = engine.SendCommand(Callsign, "CTO 28L");
        Output.WriteLine($"[CTO 28L] success={result.Success} message={result.Message} spoken={result.PilotUnable?.Tts}");

        Assert.False(result.Success, $"CTO 28L held short of 28R was accepted: {result.Message}");
        Assert.Contains("confirm runway two eight left? we're holding short of runway two eight right", result.PilotUnable?.Tts ?? "");
        for (int t = 0; t < UnableHoldCheckSeconds; t++)
        {
            engine.TickOneSecond();
        }

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>
    /// Held short of 28R at E, reached through its destination-runway bar, a LUAW reads back the intersection as the taxiway-hold path
    /// does: "line up and wait runway 28R at E" (YAAT-3033).
    /// </summary>
    [Fact]
    public void HoldingShortOf28ROnE_Luaw_ReadsBack28RAtE()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D C E RWY 28R");
        CommandResult luaw = SendCto(engine, "LUAW");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        var compound = new CompoundCommand([new ParsedBlock(null, [new LineUpAndWaitCommand()])]);
        PilotSpeechText? readback = PilotResponder.BuildReadbackAsApplied(
            compound,
            luaw,
            aircraft,
            PilotSpeechContext.Canonical,
            ActiveRunways.Empty
        );
        Assert.NotNull(readback);
        Assert.StartsWith("line up and wait runway 28R at E", readback.Terminal);
        Assert.Contains("line up and wait runway two eight right at echo", readback.Tts);
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);
    }

    /// <summary>Held short of 28R, <c>CTO 28R</c> is the clearance a bare CTO there is.</summary>
    [Fact]
    public void HoldingShortOf28R_Cto28R_IsABareCto()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D C E RWY 28R");

        SendCto(engine, "CTO 28R");

        Assert.Equal("28R", engine.FindAircraft(Callsign)!.Phases?.AssignedRunway?.Designator);
        TickUntil(engine, a => a.Phases?.CurrentPhase is TakeoffPhase, CtoToTakeoffLimitSeconds, "in TakeoffPhase");
    }

    // ---- LUAW {runway}: a line-up clearance naming a runway (7110.65 3-9-4) ----
    /// <summary>
    /// Held short of J on D, <c>LUAW 28L</c> needs the crossing of 28R the clearance does not include: the pilot says unable, naming
    /// the runway to cross, and nothing changes.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_Luaw28L_NeedsToCross28R_SaysUnable_KeepsTheHold()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");

        CommandResult result = AssertRefusedAndStillHeld(engine, "J", "LUAW 28L");

        Assert.Equal("unable, need to cross runway 28R, holding short of J", result.PilotUnable!.Terminal);
        Assert.Contains("unable, need to cross runway two eight right, holding short of juliett", result.PilotUnable.Tts);
    }

    /// <summary>
    /// Held short of J with no runway assigned, <c>LUAW 28L</c> is judged at the taxiway hold as a named runway is: the pilot says
    /// unable for the crossing on J, and nothing is assigned.
    /// </summary>
    [Fact]
    public void HeldShortOfJ_NoAssignedRunway_Luaw28L_SaysUnable()
    {
        SimulationEngine engine = EngineHoldingShortOf("J");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Phases!.AssignedRunway = null;

        AssertRefusedSaying(engine, "LUAW 28L", "unable, need to cross runway two eight right, holding short of juliett");

        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Null(after.Phases?.AssignedRunway);
        Assert.Null(after.Phases?.DepartureClearance);
        Assert.True(IsHoldingShortOf(after, "J"));
    }

    /// <summary>
    /// Held short of E on C, <c>LUAW 28R</c> names the assigned runway: the intersection line-up a bare LUAW there is, read back
    /// "line up and wait runway 28R at E", lined up on 28R at E.
    /// </summary>
    [Fact]
    public void HeldShortOfE_Luaw28R_LinesUpOn28RAtE()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");

        CommandResult luaw = SendCto(engine, "LUAW 28R");

        Assert.StartsWith("line up and wait runway 28R at E", luaw.PilotReadback?.Speech.Terminal ?? "");
        Assert.Contains("line up and wait runway two eight right at echo", luaw.PilotReadback?.Speech.Tts ?? "");
        AircraftState aircraft = TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("E", aircraft.Phases?.LineUpIntersectionTaxiway);
        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>
    /// Held short of K on D with a takeoff clearance for 28R stored on its route, <c>LUAW 33</c> reaches 33's hold line along K: the
    /// line-up is on 33 at K, which becomes the assigned and departure runway, and the controller is warned of the runway change.
    /// </summary>
    [Fact]
    public void HeldShortOfK_Luaw33_LinesUpOn33AtK_WarnsOfTheRunwayChange()
    {
        SimulationEngine engine = EngineHoldingShortOf("K");
        AircraftState aircraft = engine.FindAircraft(Callsign)!;
        aircraft.Phases!.DepartureClearance = new DepartureClearanceInfo
        {
            Type = ClearanceType.ClearedForTakeoff,
            Departure = new DefaultDeparture(),
        };
        aircraft.PendingWarnings.Clear();

        CommandResult luaw = SendCto(engine, "LUAW 33");

        Assert.StartsWith("line up and wait runway 33 at K", luaw.PilotReadback?.Speech.Terminal ?? "");
        AircraftState after = engine.FindAircraft(Callsign)!;
        Output.WriteLine($"[LUAW 33] warnings=[{string.Join(" | ", after.PendingWarnings)}]");
        Assert.Equal("33", after.Phases?.AssignedRunway?.Designator);
        Assert.Equal("33", after.Procedure.DepartureRunway);
        Assert.Contains(after.PendingWarnings, w => w.Contains("names runway 33 but the departure runway assigned is 28R", StringComparison.Ordinal));
        AircraftState linedUp = TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("33", linedUp.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Held short of E on C, <c>LUAW 33</c> names a runway E never reaches: the pilot queries it, and nothing changes.</summary>
    [Fact]
    public void HeldShortOfE_Luaw33_NeverReaches_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");

        CommandResult result = AssertRefusedAndStillHeld(engine, "E", "LUAW 33");

        Assert.Equal("confirm runway 33? we're holding short of E for 28R", result.PilotUnable!.Terminal);
    }

    /// <summary>Lined up on 28R at E, <c>LUAW 28R</c> is refused as a bare LUAW there is: the aircraft is already lined up.</summary>
    [Fact]
    public void LinedUpOn28R_Luaw28R_IsRefusedAsABareLuaw()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        LineUpAtE(engine);

        CommandResult named = engine.SendCommand(Callsign, "LUAW 28R");
        CommandResult bare = engine.SendCommand(Callsign, "LUAW");
        Output.WriteLine($"[LUAW 28R] success={named.Success} message={named.Message}");

        Assert.False(named.Success, $"LUAW 28R lined up on 28R was accepted: {named.Message}");
        Assert.Equal("Line up and wait requires aircraft to be taxiing or holding short", named.Message);
        Assert.Equal(bare.Message, named.Message);
        Assert.IsType<LinedUpAndWaitingPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);
    }

    /// <summary>Lined up on 28R at E, <c>LUAW 28L</c> names a runway the aircraft is not on: the pilot queries it.</summary>
    [Fact]
    public void LinedUpOn28R_Luaw28L_ConfirmsRunway()
    {
        SimulationEngine engine = EngineHoldingShortOf("E");
        LineUpAtE(engine);

        CommandResult result = AssertRefusedSaying(engine, "LUAW 28L", "confirm runway two eight left? we're lined up on runway two eight right");

        Assert.Equal("confirm runway 28L? we're lined up on runway 28R", result.PilotUnable?.Terminal);
        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.IsType<LinedUpAndWaitingPhase>(after.Phases?.CurrentPhase);
        Assert.Equal("28R", after.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Held short of 28R, <c>LUAW 28L</c> draws the pilot's query naming the runway it holds short of, and it stays held.</summary>
    [Fact]
    public void HoldingShortOf28R_Luaw28L_ConfirmsRunway_KeepsTheHold()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D C E RWY 28R");
        HoldingShortPhase holding = Assert.IsType<HoldingShortPhase>(engine.FindAircraft(Callsign)!.Phases?.CurrentPhase);

        AssertRefusedSaying(engine, "LUAW 28L", "confirm runway two eight left? we're holding short of runway two eight right");

        TickUnableHoldCheck(engine);
        AircraftState after = engine.FindAircraft(Callsign)!;
        Assert.Same(holding, after.Phases?.CurrentPhase);
        Assert.Null(after.Phases?.DepartureClearance);
    }

    /// <summary>Held short of 28R, <c>LUAW 28R</c> is the line-up a bare LUAW there is.</summary>
    [Fact]
    public void HoldingShortOf28R_Luaw28R_LinesUp()
    {
        SimulationEngine engine = EngineHoldingShortOfRunway("TAXI D C E RWY 28R");

        SendCto(engine, "LUAW 28R");

        AircraftState linedUp = TickUntil(engine, a => a.Phases?.CurrentPhase is LinedUpAndWaitingPhase, CtoToTakeoffLimitSeconds, "lined up");
        Assert.Equal("28R", linedUp.Phases?.AssignedRunway?.Designator);
    }

    /// <summary>Taxiing to 28R, <c>LUAW 28L</c> draws the pilot's query naming the runway it taxis to, and nothing is stored.</summary>
    [Fact]
    public void TaxiingTo28R_Luaw28L_ConfirmsRunway()
    {
        SimulationEngine engine = EngineTaxiing("TAXI D C HS E RWY 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is TaxiingPhase, TaxiToHoldLimitSeconds, "taxiing");

        AssertRefusedSaying(engine, "LUAW 28L", "confirm runway two eight left? we're taxiing to runway two eight right");

        Assert.Null(engine.FindAircraft(Callsign)!.Phases?.DepartureClearance);
    }

    /// <summary>Taxiing to 28R's hold short on E, <c>LUAW 28R</c> is stored on the route as a bare LUAW is.</summary>
    [Fact]
    public void TaxiingTo28R_Luaw28R_StoresTheLineUp()
    {
        SimulationEngine engine = EngineTaxiing("TAXI D C E RWY 28R");
        TickUntil(engine, a => a.Phases?.CurrentPhase is TaxiingPhase, TaxiToHoldLimitSeconds, "taxiing");

        SendCto(engine, "LUAW 28R");

        Assert.Equal(ClearanceType.LineUpAndWait, engine.FindAircraft(Callsign)!.Phases?.DepartureClearance?.Type);
    }
}

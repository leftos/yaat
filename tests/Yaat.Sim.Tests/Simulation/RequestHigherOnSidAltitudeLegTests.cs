using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// YAAT-3849: a SID departure levelled below the altitude that ends its heading or course leg (VA, CA, FA) keeps the
/// heading, and its pilot asks a radar student once for higher: "level three thousand, heading zero niner five until four
/// thousand, request higher" (AIM 5-2-9.e.1, 5-2-9.h.10, 4-4-10.a), "course" in place of "heading" on a CA or FA leg (AIM
/// 4-2-10). A PDC/TDLS hold (a maintain, or a climb via whose top came from the PDC) calls on levelling at the hold itself; a
/// controller's own lower altitude (a maintain or an in-flight climb via) calls 60 s after levelling, each altitude command
/// restarting the wait, and a climb to the leg's altitude before then cancels it. A level-off away from the altitude in force
/// (above a hold, or under a crossing), an RPO session and an obstacle departure make no call, and a phase snapshot keeps the
/// once-flag and the level-off stamp. Real KSAN ECHHO2 RW09 (VA 095 to 4,000 at or above), KMTJ HBU3 RW35 (CA 348 to 7,900)
/// and KLND ODP22 navdata; solo training with a departure student.
/// </summary>
public class RequestHigherOnSidAltitudeLegTests
{
    private const string TerminalLine = "level 3,000, heading 095 until 4,000, request higher.";
    private const string SpokenTail = ", level three thousand, heading zero niner five until four thousand, request higher.";
    private const int LevelFt = 3000;
    private const int LegEndFt = 4000;
    private const double LevelToleranceFt = 10.0;
    private const int ControllerWaitSeconds = 60;

    /// <summary>The hand-set SID hold above the leg's altitude for the crossing staging.</summary>
    private const int HighHoldFt = 5000;

    private static readonly SidSpec Echho2 = new("KSAN", "09", "KPHX", "ECHHO2 IKAYE");

    private readonly ITestOutputHelper _output;

    public RequestHigherOnSidAltitudeLegTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    /// <summary>A SID departure to stage: from <paramref name="Runway"/> at <paramref name="Airport"/> on <paramref name="Route"/>.</summary>
    private sealed record SidSpec(string Airport, string Runway, string Destination, string Route);

    private sealed record Call(double AtSeconds, PilotTransmission Line);

    private sealed record Airborne(AircraftState Aircraft, RunwayInfo Runway);

    private sealed record Flight(AircraftState Aircraft, PhaseContext Context, SimScenarioState Scenario, List<Call> Calls)
    {
        public List<Call> RequestsHigher => [.. Calls.Where(c => c.Line.Text.Contains("request higher", StringComparison.Ordinal))];
    }

    // ---- (a) PDC/TDLS hold ----

    [Fact]
    public void PdcHoldBelowTheLegAltitude_CallsOnceRightAfterLevelling()
    {
        Flight flight = StartEchho2(LevelFt, solo: true);
        AssertFirstLegIsVa095To4000(flight.Aircraft);

        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, 5);

        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff, levelOff + 2);
        Assert.Equal(TerminalLine, call.Line.Text);
        Assert.EndsWith(SpokenTail, call.Line.SpeechText, StringComparison.Ordinal);
        Assert.Equal(PilotTransmissionKind.Proactive, call.Line.Kind);
        Assert.Null(flight.Aircraft.PendingPilotRequest);

        Fly(flight, 300);
        Assert.Single(flight.RequestsHigher);
        AssertLevelOnTheLeg(flight.Aircraft, LevelFt);
    }

    /// <summary>Case (a) through the engine's own tick (<c>SimulationEngine.TickPilotProactive</c>) and frequency.</summary>
    [Fact]
    public void PdcHoldBelowTheLegAltitude_ThroughTheEngine_SpeaksOnce()
    {
        Airborne airborne = BuildAirborne(Echho2, LevelFt, null);
        AircraftState ac = airborne.Aircraft;
        SimScenarioState scenario = Scenario(solo: true);
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = scenario };
        engine.World.AddAircraft(ac);

        var spoken = new List<AircraftLastPilotTransmission>();
        double? lastAt = ac.LastPilotTransmission?.AtSeconds;
        for (int t = 0; t < 600; t++)
        {
            engine.TickOneSecond();
            if ((ac.LastPilotTransmission is { } line) && (line.AtSeconds != lastAt))
            {
                lastAt = line.AtSeconds;
                spoken.Add(line);
            }
        }

        _output.WriteLine(
            $"alt={ac.Altitude:F0} phase={ac.Phases?.CurrentPhase?.GetType().Name} lines={string.Join(" | ", spoken.Select(l => l.Text))}"
        );
        AircraftLastPilotTransmission call = Assert.Single(spoken, l => l.Text.Contains("request higher", StringComparison.Ordinal));
        Assert.Equal(TerminalLine, call.Text);
        AssertLevelOnTheLeg(ac, LevelFt);
    }

    // ---- (1) a climb via: from the PDC, or the student's ----

    [Fact]
    public void PdcClimbViaTopBelowTheLegAltitude_CallsRightAfterLevelling()
    {
        Flight flight = StartSid(Echho2, null, LevelFt, solo: true);
        Assert.True(flight.Aircraft.Procedure.ClimbViaTopFromTdls, "setup: the PDC climb via is not the TDLS default");
        Assert.Equal(LevelFt, flight.Aircraft.Procedure.ClimbViaTargetFt);

        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, 5);

        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff, levelOff + 2);
        Assert.Equal(TerminalLine, call.Line.Text);
        Assert.EndsWith(SpokenTail, call.Line.SpeechText, StringComparison.Ordinal);
    }

    [Fact]
    public void StudentClimbViaInFlightBelowTheLegAltitude_CallsOnce60SecondsAfterLevelling()
    {
        Flight flight = StartEchho2(null, solo: true);
        Dispatch(flight.Aircraft, "CVIA 030");
        Assert.False(flight.Aircraft.Procedure.ClimbViaTopFromTdls);

        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, ControllerWaitSeconds - 2);
        Assert.Empty(flight.RequestsHigher);

        Fly(flight, 4);
        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff + ControllerWaitSeconds, levelOff + ControllerWaitSeconds + 2);
        Assert.Equal(TerminalLine, call.Line.Text);
    }

    // ---- (2) above the hold ----

    /// <summary>
    /// A hold of 3,000 that arrives once the aircraft has climbed past it on the VA leg: the aircraft levels where it is, above
    /// the hold and below the leg's 4,000, and is not level at the altitude in force (the hold itself), so it makes no call.
    /// </summary>
    [Fact]
    public void LevelAboveTheSidHold_NoCall()
    {
        Flight flight = StartEchho2(null, solo: true);
        FlyUntil(flight, () => flight.Aircraft.Altitude >= 3500, 300);
        flight.Aircraft.Procedure.SidInitialAltitudeFt = LevelFt;

        Fly(flight, 180);

        _output.WriteLine($"held at alt={flight.Aircraft.Altitude:F0}");
        Assert.InRange(flight.Aircraft.Altitude, 3500, LegEndFt - 1);
        AssertOnTheLeg(flight.Aircraft, ProcedureLegType.HeadingToAltitude);
        Assert.Empty(flight.RequestsHigher);
    }

    // ---- (b) a controller's own lower altitude ----

    [Fact]
    public void ControllerMaintainBelowTheLegAltitude_CallsOnce60SecondsAfterLevelling()
    {
        Flight flight = StartEchho2(null, solo: true);
        Assert.Null(flight.Aircraft.Procedure.SidInitialAltitudeFt);
        Dispatch(flight.Aircraft, "CM 030");

        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, ControllerWaitSeconds - 2);
        Assert.Empty(flight.RequestsHigher);

        Fly(flight, 4);
        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff + ControllerWaitSeconds, levelOff + ControllerWaitSeconds + 2);
        Assert.Equal(TerminalLine, call.Line.Text);
        Assert.EndsWith(SpokenTail, call.Line.SpeechText, StringComparison.Ordinal);

        Fly(flight, 240);
        Assert.Single(flight.RequestsHigher);
    }

    // ---- (4) every altitude command restarts the wait ----

    [Fact]
    public void ClimbViaAfterAMaintain_RestartsTheWaitFromTheNewLevelOff()
    {
        Flight flight = StartEchho2(null, solo: true);
        Dispatch(flight.Aircraft, "CM 030");
        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, 50);

        Dispatch(flight.Aircraft, "CVIA 030");
        double reissued = flight.Scenario.ElapsedSeconds;
        Fly(flight, ControllerWaitSeconds - 2);
        Assert.True(reissued + ControllerWaitSeconds - 2 > levelOff + ControllerWaitSeconds, "setup: the wait did not pass the first stamp");
        Assert.Empty(flight.RequestsHigher);

        Fly(flight, 4);
        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, reissued + ControllerWaitSeconds, reissued + ControllerWaitSeconds + 2);
    }

    /// <summary>A crossing that assigns a new altitude (CFIX at or above 3,500 under CM 030) restarts the wait from the new level-off.</summary>
    [Fact]
    public void CrossingThatAssignsANewAltitude_RestartsTheWaitFromTheNewLevelOff()
    {
        const int newLevelFt = 3500;
        Flight flight = StartEchho2(null, solo: true);
        Dispatch(flight.Aircraft, "CM 030");
        FlyUntilLevel(flight, LevelFt);
        Fly(flight, 50);

        Dispatch(flight.Aircraft, "CFIX BAUCA A035");
        Assert.Equal(newLevelFt, flight.Aircraft.Targets.AssignedAltitude);
        double levelOff = FlyUntilLevel(flight, newLevelFt);
        Fly(flight, ControllerWaitSeconds - 2);
        Assert.Empty(flight.RequestsHigher);

        Fly(flight, 4);
        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff + ControllerWaitSeconds, levelOff + ControllerWaitSeconds + 2);
        Assert.Equal("level 3,500, heading 095 until 4,000, request higher.", call.Line.Text);
    }

    // ---- (c) a controller climb before the call ----

    [Fact]
    public void ControllerClimbsAboveTheLegAltitudeBeforeTheCall_NoCall()
    {
        Flight flight = StartEchho2(null, solo: true);
        Dispatch(flight.Aircraft, "CM 030");
        FlyUntilLevel(flight, LevelFt);
        Fly(flight, 30);

        Dispatch(flight.Aircraft, "CM 050");
        Fly(flight, 300);

        Assert.True(flight.Aircraft.Altitude > LegEndFt, $"setup: the climb never passed the leg's altitude: {flight.Aircraft.Altitude:F0}");
        Assert.Empty(flight.RequestsHigher);
    }

    // ---- (d) a crossing at BAUCA, the DF leg's fix after the VA leg ----

    /// <summary>
    /// A hold of 5,000 above the leg's 4,000, the climb levelled at 3,000 by the crossing: the altitude in force is above the
    /// leg's end.
    /// </summary>
    [Fact]
    public void AltitudeInForceAboveTheLegEnd_LevelledByACrossing_NoCall() => AssertNoCallUnderCrossing(HighHoldFt, 3000);

    /// <summary>A PDC hold of 3,000 below the leg's 4,000, the climb levelled at 2,500 by the crossing, below the altitude in force.</summary>
    [Fact]
    public void LevelledByACrossingBelowTheAltitudeInForce_NoCall() => AssertNoCallUnderCrossing(LevelFt, 2500);

    private void AssertNoCallUnderCrossing(int holdFt, int crossingFt)
    {
        Flight flight = StartEchho2(holdFt, solo: true);
        Dispatch(flight.Aircraft, $"CFIX BAUCA {crossingFt / 100:D3}");
        Assert.Null(flight.Aircraft.Targets.AssignedAltitude);

        FlyUntilLevel(flight, crossingFt);
        Fly(flight, 120);

        AssertLevelOnTheLeg(flight.Aircraft, crossingFt);
        Assert.Empty(flight.RequestsHigher);
    }

    // ---- (e) RPO ----

    [Fact]
    public void RpoSession_NoCall()
    {
        Flight flight = StartEchho2(LevelFt, solo: false);

        FlyUntilLevel(flight, LevelFt);
        Fly(flight, 300);

        AssertLevelOnTheLeg(flight.Aircraft, LevelFt);
        Assert.Empty(flight.RequestsHigher);
    }

    // ---- (7) a course leg says "course" ----

    /// <summary>
    /// A real course leg leading its SID (no constructed leg): KMTJ HBU3 RW35's CA 347.8 to 7,900, held by hand below the leg's
    /// altitude. An FA leg is covered through it, since ProcedureLegResolver maps CA and FA to the same CourseToAltitude leg.
    /// </summary>
    [Theory]
    [InlineData(
        "KMTJ",
        "35",
        "KDEN",
        "HBU3 HBU",
        7000,
        "level 7,000, course 348 until 7,900, request higher.",
        ", level seven thousand, course three four eight until "
    )]
    public void PdcHoldOnACourseLeg_SaysCourse(
        string airport,
        string runway,
        string destination,
        string route,
        int holdFt,
        string terminal,
        string spokenHead
    )
    {
        Flight flight = StartSid(new SidSpec(airport, runway, destination, route), holdFt, null, solo: true);
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(flight.Aircraft.Phases!.CurrentPhase);
        _output.WriteLine($"legs={string.Join(",", procedure.Legs.Select(l => $"{l.Type}:{l.FixName}:{l.CourseMagnetic}:{l.TargetAltitudeFt}"))}");
        Assert.Equal(ProcedureLegType.CourseToAltitude, procedure.Legs[procedure.ActiveLegIndex].Type);

        FlyUntilLevel(flight, holdFt);
        Fly(flight, 5);

        Call call = Assert.Single(flight.RequestsHigher);
        Assert.Equal(terminal, call.Line.Text);
        Assert.Contains(spokenHead, call.Line.SpeechText, StringComparison.Ordinal);
        Assert.EndsWith(", request higher.", call.Line.SpeechText, StringComparison.Ordinal);
    }

    // ---- (f) an obstacle departure ----

    [Fact]
    public void ObstacleDepartureLevelledBelowItsLegAltitude_NoCall()
    {
        const int odpLevelFt = 7000;
        AircraftState ac = Spawn("KLND", "I S P 22 RIW");
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse("CTO ODP22").Value);
        CommandResult result = CommandDispatcher.Dispatch(cto, ac, TestDispatch.Context(Random.Shared));
        Assert.True(result.Success, result.Message);
        Assert.IsType<OdpDeparture>(Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>()).Departure);
        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;
        Flight flight = new(ac, FlightContext(ac), Scenario(solo: true), []);
        FlyUntil(flight, () => ac.Phases.CurrentPhase is DepartureProcedurePhase, 300);
        Assert.True(ac.Altitude < odpLevelFt - 500, $"setup: the departure phase started at {ac.Altitude:F0}");
        Dispatch(ac, "CM 070");

        FlyUntilLevel(flight, odpLevelFt);
        Fly(flight, ControllerWaitSeconds + 60);

        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(ac.Phases.CurrentPhase);
        ProcedureLeg leg = procedure.Legs[procedure.ActiveLegIndex];
        Assert.Equal(ProcedureLegType.CourseToAltitude, leg.Type);
        Assert.True(leg.TargetAltitudeFt > odpLevelFt, $"setup: the ODP leg ends at {leg.TargetAltitudeFt}");
        Assert.Empty(flight.RequestsHigher);
    }

    // ---- (g) snapshot round trip ----

    [Fact]
    public void PhaseSnapshotAfterLevellingBeforeTheCall_KeepsTheStampAndTheOnceFlag()
    {
        Flight flight = StartEchho2(null, solo: true);
        Dispatch(flight.Aircraft, "CM 030");
        double levelOff = FlyUntilLevel(flight, LevelFt);
        Fly(flight, 30);

        RoundTripPhase(flight.Aircraft);
        Fly(flight, ControllerWaitSeconds - 30 + 2);
        Call call = Assert.Single(flight.RequestsHigher);
        Assert.InRange(call.AtSeconds, levelOff + ControllerWaitSeconds, levelOff + ControllerWaitSeconds + 2);

        RoundTripPhase(flight.Aircraft);
        Fly(flight, 240);
        Assert.Single(flight.RequestsHigher);
    }

    // ---- staging ----

    private Flight StartEchho2(int? holdFt, bool solo) => StartSid(Echho2, holdFt, null, solo);

    /// <summary>
    /// <see cref="BuildAirborne"/>, then flown into the DepartureProcedurePhase under a departure student (solo) or an RPO session.
    /// </summary>
    private Flight StartSid(SidSpec spec, int? holdFt, int? pdcClimbViaFt, bool solo)
    {
        Airborne airborne = BuildAirborne(spec, holdFt, pdcClimbViaFt);
        AircraftState ac = airborne.Aircraft;
        PhaseContext ctx = NewContext(ac, airborne.Runway);
        Flight flight = new(ac, ctx, Scenario(solo), []);
        FlyUntil(flight, () => ac.Phases!.CurrentPhase is DepartureProcedurePhase, 180);
        _output.WriteLine($"departure phase at alt={ac.Altitude:F0} tgt={ac.Targets.TargetAltitude:F0}");
        return flight;
    }

    /// <summary>
    /// A B738 off <paramref name="spec"/>'s runway, cleared for takeoff with no ARTCC config and airborne just past the DER in its
    /// initial climb, as CfixCodedLegWindowTests stages it: its SID hold altitude set to <paramref name="holdFt"/> by hand (none
    /// when null), or with <paramref name="pdcClimbViaFt"/> a sent PDC "climb via SID except maintain" that altitude, which the
    /// takeoff clearance puts in force as the TDLS default; its check-in made and acknowledged.
    /// </summary>
    private static Airborne BuildAirborne(SidSpec spec, int? holdFt, int? pdcClimbViaFt)
    {
        RunwayInfo rwy = Runway(spec.Airport, spec.Runway);
        var ac = new AircraftState
        {
            Callsign = "SWA1822",
            AircraftType = "B738",
            Position = new LatLon(rwy.ThresholdLatitude, rwy.ThresholdLongitude),
            TrueHeading = rwy.TrueHeading,
            Altitude = rwy.ElevationFt,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = spec.Airport,
                Destination = spec.Destination,
                Route = spec.Route,
                Altitude = PlannedAltitude.Ifr(39000),
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = rwy },
        };
        if (pdcClimbViaFt is { } via)
        {
            ac.Procedure.SentPdcAltitudeKind = TdlsDepartureAltitudeKind.ClimbVia;
            ac.Procedure.SentPdcAltitudeFt = via;
        }

        DepartureClearanceHandler.StoreSidInitialAltitude(ac, TestDispatch.Context(Random.Shared), null, isTakeoffClearance: true);
        ac.Phases.Add(new HoldingInPositionPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        CommandResult cto = DepartureClearanceHandler.TryDepartureClearance(
            ac,
            new DepartureClearanceHandler.DepartureRequest(
                ClearanceType.ClearedForTakeoff,
                new DefaultDeparture(),
                null,
                null,
                [],
                Immediate: false,
                WithoutDelay: false
            ),
            TestDispatch.Context(Random.Shared),
            TestDispatch.EmptyTaxi,
            NullLogger.Instance
        );
        Assert.True(cto.Success, cto.Message);

        ac.IsOnGround = false;
        ac.Position = GeoMath.ProjectPoint(new LatLon(rwy.EndLatitude, rwy.EndLongitude), rwy.TrueHeading, 0.2);
        ac.TrueHeading = rwy.TrueHeading;
        ac.Altitude = rwy.ElevationFt + 450;
        ac.IndicatedAirspeed = 170;
        if (pdcClimbViaFt is null)
        {
            ac.Procedure.SidInitialAltitudeFt = holdFt;
        }

        ac.HasMadeInitialContact = true;
        ac.HasControllerAcknowledgedInitialContact = true;
        ac.Phases.SkipTo<InitialClimbPhase>(NewContext(ac, rwy));
        return new Airborne(ac, rwy);
    }

    private static SimScenarioState Scenario(bool solo) =>
        new()
        {
            ScenarioId = "request-higher",
            ScenarioName = "Request higher on a SID altitude leg",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "SAN",
            SoloTrainingMode = solo,
            StudentPositionType = "DEP",
        };

    private void AssertFirstLegIsVa095To4000(AircraftState ac)
    {
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(ac.Phases!.CurrentPhase);
        _output.WriteLine($"legs={string.Join(",", procedure.Legs.Select(l => $"{l.Type}:{l.FixName}:{l.CourseMagnetic}:{l.TargetAltitudeFt}"))}");
        Assert.Equal(0, procedure.ActiveLegIndex);
        ProcedureLeg leg = procedure.Legs[0];
        Assert.Equal(ProcedureLegType.HeadingToAltitude, leg.Type);
        Assert.Equal(95, leg.CourseMagnetic);
        Assert.Equal(LegEndFt, leg.TargetAltitudeFt);
    }

    private static void AssertLevelOnTheLeg(AircraftState ac, int altitudeFt)
    {
        AssertOnTheLeg(ac, ProcedureLegType.HeadingToAltitude);
        Assert.InRange(ac.Altitude, altitudeFt - LevelToleranceFt, altitudeFt + LevelToleranceFt);
    }

    private static void AssertOnTheLeg(AircraftState ac, ProcedureLegType type)
    {
        Phase? current = ac.Phases!.CurrentPhase;
        string where = $"alt={ac.Altitude:F0} phase={current?.GetType().Name} tgt={ac.Targets.TargetAltitude} assigned={ac.Targets.AssignedAltitude}";
        Assert.True(current is DepartureProcedurePhase, where);
        var procedure = (DepartureProcedurePhase)current;
        Assert.Equal(type, procedure.Legs[procedure.ActiveLegIndex].Type);
    }

    /// <summary>Replaces the current DepartureProcedurePhase with its own snapshot, through JSON.</summary>
    private static void RoundTripPhase(AircraftState ac)
    {
        PhaseList phases = Assert.IsType<PhaseList>(ac.Phases);
        DepartureProcedurePhase procedure = Assert.IsType<DepartureProcedurePhase>(phases.CurrentPhase);
        string json = JsonSerializer.Serialize(procedure.ToSnapshot(), RecordingJsonOptions.Default);
        var restored = DepartureProcedurePhase.FromSnapshot(
            Assert.IsType<DepartureProcedurePhaseDto>(JsonSerializer.Deserialize<DepartureProcedurePhaseDto>(json, RecordingJsonOptions.Default))
        );
        phases.Phases[phases.Phases.IndexOf(procedure)] = restored;
    }

    /// <summary>Flies until the aircraft is level at <paramref name="altitudeFt"/>; returns the scenario second it levelled.</summary>
    private double FlyUntilLevel(Flight flight, int altitudeFt)
    {
        FlyUntil(flight, () => Math.Abs(flight.Aircraft.Altitude - altitudeFt) <= LevelToleranceFt, 600);
        _output.WriteLine($"level at {altitudeFt} at t={flight.Scenario.ElapsedSeconds}");
        return flight.Scenario.ElapsedSeconds;
    }

    private static void FlyUntil(Flight flight, Func<bool> done, int maxSeconds)
    {
        for (int t = 0; (t < maxSeconds) && (!done()); t++)
        {
            Fly(flight, 1);
        }

        Assert.True(done(), $"the condition did not hold within {maxSeconds} s");
    }

    /// <summary>
    /// Flies <paramref name="seconds"/> one-second ticks: the phases, the request-higher proactive tick, physics. Each line
    /// the pilot queued is logged with the tick's scenario second and taken off the queue, as the frequency would.
    /// </summary>
    private static void Fly(Flight flight, int seconds)
    {
        AircraftState ac = flight.Aircraft;
        for (int t = 0; t < seconds; t++)
        {
            PhaseRunner.Tick(ac, flight.Context);
            PilotProactive.TickRequestHigher(ac, flight.Scenario);
            foreach (PilotTransmission line in ac.PendingPilotTransmissions)
            {
                flight.Calls.Add(new Call(flight.Scenario.ElapsedSeconds, line));
            }

            ac.PendingPilotTransmissions.Clear();
            FlightPhysics.Update(ac, 1.0);
            flight.Scenario.ElapsedSeconds += 1.0;
        }
    }

    private void Dispatch(AircraftState aircraft, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"parse failed for '{text}': {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(
            Assert.IsType<CompoundCommand>(parsed.Value),
            aircraft,
            TestDispatch.Context(Random.Shared)
        );
        _output.WriteLine($"{text} -> {result.Message}");
        Assert.True(result.Success, $"'{text}' was refused: {result.Message}");
    }

    private static AircraftState Spawn(string airport, string spawn)
    {
        (SpawnRequest? request, string? parseError) = SpawnParser.Parse(spawn);
        Assert.Null(parseError);
        Assert.NotNull(request);
        (AircraftState? ac, string? error) = AircraftGenerator.Generate(
            request,
            primaryAirportId: airport,
            existingAircraft: [],
            groundLayout: null,
            rng: new Random(42),
            new BeaconCodePool()
        );
        Assert.True(ac is not null, error);
        ac.Phases!.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    private static PhaseContext FlightContext(AircraftState ac)
    {
        PhaseContext minimal = CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty);
        return new PhaseContext
        {
            ActiveRunways = minimal.ActiveRunways,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = minimal.Category,
            DeltaSeconds = 1.0,
            Runway = minimal.Runway,
            FieldElevation = minimal.FieldElevation,
            Logger = minimal.Logger,
        };
    }

    /// <summary>The runway <paramref name="end"/> at <paramref name="airport"/> as the navdata publishes it, that end as end 1.</summary>
    private static RunwayInfo Runway(string airport, string end)
    {
        RunwayInfo phys = Assert.IsType<RunwayInfo>(
            NavigationDatabase.Instance.GetRunways(airport).FirstOrDefault(r => (r.Id.End1 == end) || (r.Id.End2 == end))
        );
        bool isEnd2 = phys.Id.End2 == end;
        return new RunwayInfo
        {
            AirportId = airport,
            Id = phys.Id,
            Designator = end,
            Lat1 = isEnd2 ? phys.Lat2 : phys.Lat1,
            Lon1 = isEnd2 ? phys.Lon2 : phys.Lon1,
            Elevation1Ft = isEnd2 ? phys.Elevation2Ft : phys.Elevation1Ft,
            TrueHeading1 = isEnd2 ? phys.TrueHeading2 : phys.TrueHeading1,
            Lat2 = isEnd2 ? phys.Lat1 : phys.Lat2,
            Lon2 = isEnd2 ? phys.Lon1 : phys.Lon2,
            Elevation2Ft = isEnd2 ? phys.Elevation1Ft : phys.Elevation2Ft,
            TrueHeading2 = isEnd2 ? phys.TrueHeading1 : phys.TrueHeading2,
            WidthFt = phys.WidthFt,
        };
    }

    private static PhaseContext NewContext(AircraftState ac, RunwayInfo rwy) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategorization.Categorize(ac.AircraftType),
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy.ElevationFt,
            Logger = NullLogger.Instance,
        };
}

using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Pattern;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-1943: a speed given with CTO in one block was silently dropped. The tower driver applied the takeoff clearance,
/// then the sibling had no tower handler and <c>ApplyTowerDriverSiblings</c> skipped the null result, so the speed never
/// reached the aircraft and the RPO saw only the clearance. Each test below pins what a sibling with no tower handler
/// does now: it is judged at the phase gate, and a refusal there refuses the whole transmission (YAAT-93: the block is
/// judged on a dry-run copy first, so the driver does not apply either), or it applies when the phase allows it.
/// </summary>
public class TowerDriverSiblingTests
{
    private readonly ITestOutputHelper _output;

    public TowerDriverSiblingTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static CommandResult Dispatch(AircraftState aircraft, string text, Func<string, AircraftState?>? findAircraft = null)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text, aircraft.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, $"Parse failed for '{text}': {parsed.Reason}");
        return CommandDispatcher.DispatchCompound(
            parsed.Value!,
            aircraft,
            TestDispatch.Context(new Random(42), validateDctFixes: false, findAircraft: findAircraft)
        );
    }

    /// <summary>As <see cref="Dispatch"/>, on an airport's real ground layout.</summary>
    private static CommandResult DispatchOn(AircraftState aircraft, AirportGroundLayout layout, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text, aircraft.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, $"Parse failed for '{text}': {parsed.Reason}");
        return CommandDispatcher.DispatchCompound(
            parsed.Value!,
            aircraft,
            TestDispatch.Context(new Random(42), validateDctFixes: false, groundLayout: layout)
        );
    }

    /// <summary>A B763 pushed back on the OAK north cargo ramp, holding after pushback, with OAK's real layout.</summary>
    private static (AircraftState Aircraft, AirportGroundLayout Layout) PushedBackAtOak(string callsign)
    {
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("OAK");
        Assert.NotNull(layout);
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B763",
            Position = new LatLon(37.7184, -122.2187),
            TrueHeading = new TrueHeading(297),
            Altitude = 9,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "MEM" },
            Phases = new PhaseList(),
        };
        ac.Phases.Add(new HoldingAfterPushbackPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        return (ac, layout);
    }

    /// <summary>
    /// The pattern fixture the downwind tests share: on a left downwind for 28 with a landing phase pending behind it, so
    /// a tower landing clearance has an approach ending to replace.
    /// </summary>
    private static AircraftState DownwindAircraft(string callsign, string type = "C172", double ias = 90, double altitude = 1100)
    {
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = type,
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(100),
            TrueTrack = new TrueHeading(100),
            Altitude = altitude,
            IndicatedAirspeed = ias,
            Approach = new AircraftApproachState(),
            FlightPlan = new AircraftFlightPlan { Destination = "KTEST", FlightRules = "VFR" },
            Phases = new PhaseList { AssignedRunway = TestRunwayFactory.Make(designator: "28", heading: 280, elevationFt: 0) },
        };
        ac.Phases.Add(new DownwindPhase());
        ac.Phases.Add(new LandingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    /// <summary>
    /// "CTO, SPD 230" — the speed is refused by the same lined-up phase gate that refuses it on its own, and the refusal
    /// refuses the whole transmission: the aircraft is not cleared for takeoff, and the RPO reads "unable …" with the
    /// gate's reason.
    /// </summary>
    [Fact]
    public void CtoCommaSpeed_RefusesTheTransmission()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        CommandResult result = Dispatch(ac, "CTO, SPD 230");

        _output.WriteLine($"CTO, SPD 230: Success={result.Success} Message={result.Message} Advisory={result.Advisory}");
        Assert.False(result.Success, result.Message);
        Assert.Equal("unable maintain 230 knots: aircraft is lined up and waiting on the runway; only CTO/CTOC, CM/DM, or DEL apply", result.Message);
        Assert.Null(ac.Targets.AssignedSpeed);
        LinedUpAndWaitingPhase lineUp = Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases!.CurrentPhase);
        Assert.False(lineUp.HasTakeoffClearance, "The refused transmission must not clear the aircraft for takeoff");
    }

    /// <summary>
    /// "CTO, SPD 230; CVIA" — the refused speed fails the transmission, so the block after it is not enqueued.
    /// </summary>
    [Fact]
    public void CtoCommaSpeed_ThenQueuedClimbVia_EnqueuesNothing()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        CommandResult result = Dispatch(ac, "CTO, SPD 230; CVIA");

        _output.WriteLine($"CTO, SPD 230; CVIA: Success={result.Success} Message={result.Message} Advisory={result.Advisory}");
        Assert.False(result.Success, result.Message);
        Assert.Empty(ac.Queue.Blocks);
        Assert.False(Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases!.CurrentPhase).HasTakeoffClearance);
    }

    /// <summary>
    /// "CTO, CM 050" — a sibling the lined-up phase allows applies: the altitude reaches the aircraft and the block
    /// reports success.
    /// </summary>
    [Fact]
    public void CtoCommaAltitude_AppliesTheAltitudeSibling()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound("CTO, CM 050", ac.FlightPlan.Route);
        Assert.True(parsed.IsSuccess, parsed.Reason);
        Assert.Equal(2, parsed.Value!.Blocks[0].Commands.Count);

        CommandResult result = Dispatch(ac, "CTO, CM 050");

        _output.WriteLine($"CTO, CM 050: Success={result.Success} AssignedAltitude={ac.Targets.AssignedAltitude} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal(5000, ac.Targets.AssignedAltitude!.Value);
    }

    /// <summary>
    /// "CTO, NODEL" — NODEL never reaches the phase gate (it is pure controller bookkeeping), so it applies beside the
    /// takeoff clearance exactly as it does alone, with no "unable" advisory.
    /// </summary>
    [Fact]
    public void CtoCommaNoDelete_AppliesWithoutTheGate()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        CommandResult result = Dispatch(ac, "CTO, NODEL");

        _output.WriteLine($"CTO, NODEL: Success={result.Success} Message={result.Message} Advisory={result.Advisory}");
        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("unable", result.Message);
        Assert.Contains("Auto-delete cancelled", result.Message);
        Assert.True(ac.Ground.NoDeleteRequested);
        Assert.True(ac.Ground.AutoDeleteExempt);
    }

    /// <summary>
    /// "CLAND, FH 270" on a downwind: the heading clears the phase, so the sibling is skipped as before and the pattern
    /// leg's heading target is untouched.
    /// </summary>
    [Fact]
    public void ClandCommaHeading_OnDownwind_KeepsTheHeadingTarget()
    {
        AircraftState ac = DownwindAircraft("FOLL");
        TrueHeading? headingBefore = ac.Targets.TargetTrueHeading;

        CommandResult result = Dispatch(ac, "CLAND, FH 270");

        _output.WriteLine($"CLAND, FH 270: Success={result.Success} Heading={ac.Targets.TargetTrueHeading} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal(headingBefore, ac.Targets.TargetTrueHeading);
    }

    /// <summary>
    /// "CLAND, FOLLOWF LEAD" on a downwind: FOLLOWF is FOLLOW with the traffic-in-sight requirement folded in, so the
    /// gate must read it as FOLLOW (which the downwind allows) and the follow must apply as a lone FOLLOWF would.
    /// </summary>
    [Fact]
    public void ClandCommaFollowF_OnDownwind_AppliesTheFollow()
    {
        AircraftState ac = DownwindAircraft("FOLL");
        AircraftState lead = DownwindAircraft("LEAD");

        CommandResult result = Dispatch(ac, "CLAND, FOLLOWF LEAD", cs => (cs == "LEAD") ? lead : null);

        _output.WriteLine($"CLAND, FOLLOWF LEAD: Success={result.Success} Following={ac.Approach.FollowingCallsign} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal("LEAD", ac.Approach.FollowingCallsign);
        Assert.True(ac.Approach.HasReportedTrafficInSight, "FOLLOWF folds the traffic-in-sight report in");
    }

    /// <summary>
    /// "L360" then "CLAND, SPD 150" on a jet downwind: the turn reduces the speed when it starts; the speed sibling
    /// applies during it and the phase is notified, so the turn's end does not put the pre-turn speed back over the
    /// controller's 150.
    /// </summary>
    [Fact]
    public void TurnCommaSpeed_SpeedSurvivesTheEndOfTheTurn()
    {
        AircraftState ac = DownwindAircraft("FOLL", type: "B738", ias: 250, altitude: 3000);
        // Well above the holding speed the turn reduces to, so the turn has a speed of its own to put back.
        ac.Targets.TargetSpeed = 300;

        CommandResult turn = Dispatch(ac, "L360");
        Assert.True(turn.Success, turn.Message);
        Assert.IsType<MakeTurnPhase>(ac.Phases!.CurrentPhase);

        CommandResult result = Dispatch(ac, "CLAND, SPD 150");

        _output.WriteLine($"L360 then CLAND, SPD 150: Success={result.Success} Speed={ac.Targets.TargetSpeed} Message={result.Message}");
        Assert.True(result.Success, result.Message);
        Assert.Equal(150, ac.Targets.AssignedSpeed!.Value);

        // The engine ends the turn once it completes; its OnEnd puts the captured pre-turn speed back unless the phase
        // was told a speed had been taken over mid-manoeuvre.
        ac.Phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));

        Assert.Equal(150, ac.Targets.TargetSpeed!.Value);
        Assert.True(ac.Targets.HasExplicitSpeedCommand);
    }

    /// <summary>
    /// "CTO, PS FOO; CVIA" — an unsupported verb reaches the sibling path without throwing, and fails the transmission
    /// the way a lone unsupported command does; the block behind it is dropped.
    /// </summary>
    [Fact]
    public void CtoCommaUnsupported_ThenCvia_FailsTheTransmission()
    {
        AircraftState ac = LinedUpAircraft.AtOak28R("TEST1");

        CommandResult result = Dispatch(ac, "CTO, PS FOO; CVIA");

        _output.WriteLine($"CTO, PS FOO; CVIA: Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.Contains("Command not yet supported", result.Message);
        Assert.Empty(ac.Queue.Blocks);
        Assert.False(Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases!.CurrentPhase).HasTakeoffClearance);
    }

    /// <summary>
    /// "TAXI B3, FH 270" from the hold after pushback: the taxi the driver starts refuses the heading, so the whole
    /// transmission is refused before anything applies — no taxi, no heading, the queue untouched.
    /// </summary>
    [Fact]
    public void Direct_TaxiCommaFh_FromPostPushbackHold_RefusesWhole()
    {
        (AircraftState ac, AirportGroundLayout layout) = PushedBackAtOak("TEST2");

        CommandResult result = DispatchOn(ac, layout, "TAXI B3, FH 270");

        _output.WriteLine($"TAXI B3, FH 270: Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.StartsWith("unable", result.Message, StringComparison.Ordinal);
        Assert.Empty(ac.Queue.Blocks);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases!.CurrentPhase);
    }

    /// <summary>"TAXI B3, CM 050" from the hold after pushback: the taxi refuses the climb, so nothing of it applies.</summary>
    [Fact]
    public void Direct_TaxiCommaClimb_RefusesWhole()
    {
        (AircraftState ac, AirportGroundLayout layout) = PushedBackAtOak("TEST3");

        CommandResult result = DispatchOn(ac, layout, "TAXI B3, CM 050");

        _output.WriteLine($"TAXI B3, CM 050: Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.StartsWith("unable", result.Message, StringComparison.Ordinal);
        Assert.Empty(ac.Queue.Blocks);
        Assert.Null(ac.Ground.AssignedTaxiRoute);
        Assert.Null(ac.Targets.AssignedAltitude);
        Assert.IsType<HoldingAfterPushbackPhase>(ac.Phases!.CurrentPhase);
    }

    /// <summary>
    /// "CLAND, SPD 150" three miles out on the SFO 28L final: inside 5 NM the final refuses a speed (7110.65 §5-7-1.b.4),
    /// so the whole transmission is refused and the landing clearance is not given.
    /// </summary>
    [Fact]
    public void Direct_ClandCommaSpeed150_Inside5Nm_RefusesWhole()
    {
        (AircraftState ac, AirportGroundLayout layout) = InsideFiveNmOnSfo28LFinal("TEST4");

        CommandResult result = DispatchOn(ac, layout, "CLAND, SPD 150");

        _output.WriteLine($"CLAND, SPD 150: Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.Equal("unable maintain 150 knots: inside 5nm final [7110.65 §5-7-1.b.4]", result.Message);
        Assert.Null(ac.Phases!.LandingClearance);
        Assert.Null(ac.Targets.AssignedSpeed);
    }

    /// <summary>
    /// "SPDN 140, SPD 150" three miles out on the SFO 28L final, with another transmission's conditional already queued: the
    /// final takes the forced speed (no tower handler claims it) and refuses the plain one inside 5 NM, so the whole
    /// transmission is refused before anything applies, and the other transmission's block stays queued, untouched.
    /// </summary>
    [Fact]
    public void Direct_NonTowerDriverCommaRejectedSibling_RefusesWhole_KeepsAnotherTransmissionsBlock()
    {
        (AircraftState ac, AirportGroundLayout layout) = InsideFiveNmOnSfo28LFinal("TEST5");
        CommandResult queued = DispatchOn(ac, layout, "LV 100 SQ 1234");
        Assert.True(queued.Success, queued.Message);
        CommandBlock other = Assert.Single(ac.Queue.Blocks);

        CommandResult result = DispatchOn(ac, layout, "SPDN 140, SPD 150");

        _output.WriteLine($"SPDN 140, SPD 150: Success={result.Success} Message={result.Message}");
        Assert.False(result.Success, result.Message);
        Assert.Equal("unable maintain 150 knots: inside 5nm final [7110.65 §5-7-1.b.4]", result.Message);
        Assert.Same(other, Assert.Single(ac.Queue.Blocks));
        Assert.False(other.IsApplied);
        Assert.Null(ac.Targets.AssignedSpeed);
        Assert.Equal(160, ac.IndicatedAirspeed);
        Assert.IsType<FinalApproachPhase>(ac.Phases!.CurrentPhase);
    }

    /// <summary>A B738 three miles out on the SFO 28L final, in its final approach phase, with SFO's real layout.</summary>
    private static (AircraftState Aircraft, AirportGroundLayout Layout) InsideFiveNmOnSfo28LFinal(string callsign)
    {
        RunwayInfo? runway = NavigationDatabase.Instance.GetRunway("SFO", "28L");
        Assert.NotNull(runway);
        AirportGroundLayout? layout = new TestAirportGroundData().GetLayout("SFO");
        Assert.NotNull(layout);
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        var ac = new AircraftState
        {
            Callsign = callsign,
            AircraftType = "B738",
            Position = GeoMath.ProjectPoint(threshold, new TrueHeading(runway.TrueHeading.Degrees + 180), 3.0),
            TrueHeading = runway.TrueHeading,
            TrueTrack = runway.TrueHeading,
            Altitude = runway.ElevationFt + 1000,
            IndicatedAirspeed = 160,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "LAX",
                Destination = "SFO",
                FlightRules = "IFR",
            },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        ac.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        ac.Phases.Add(new LandingPhase());
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty, layout));
        Assert.IsType<FinalApproachPhase>(ac.Phases.CurrentPhase).DistanceToThresholdNm = 3.0;
        return (ac, layout);
    }

    /// <summary>A VFR M20P north of OAK (a right downwind to 28R) or south of it (a left downwind to 28L), at 3,500 ft, in an engine.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) AirborneNearOak(bool north)
    {
        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "pattern-entry-siblings",
                ScenarioName = "pattern-entry-siblings",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("OAK");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        var ac = new AircraftState
        {
            Callsign = "N435C",
            AircraftType = "M20P",
            Position = north ? new LatLon(37.87, -122.22) : new LatLon(37.57, -122.13),
            TrueHeading = new TrueHeading(north ? 180 : 360),
            TrueTrack = new TrueHeading(north ? 180 : 360),
            Altitude = 3500,
            IndicatedAirspeed = 110,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                HasFlightPlan = true,
                FlightRules = "VFR",
                Destination = "KOAK",
            },
        };
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    /// <summary>Every entry with a level of its own, the altitude before or after it, in a phase or in none, restored or not.</summary>
    public static TheoryData<string, string, bool, bool, bool> EntriesWithAnAltitude()
    {
        var rows = new TheoryData<string, string, bool, bool, bool>();
        bool[] either = [false, true];
        foreach (string entry in new[] { "ERD 28R", "ELD 28L", "ERC 28R", "ELC 28L", "ERB 28R 5", "ELB 28L 5" })
        {
            foreach (bool altitudeFirst in either)
            {
                foreach (bool inPhase in either)
                {
                    rows.Add(entry, "CM 015", altitudeFirst, inPhase, false);
                    rows.Add(entry, "CM 015", altitudeFirst, inPhase, true);
                }
            }
        }

        rows.Add("ERD 28R", "DM 015", false, false, false);
        rows.Add("ERD 28R", "DM 015", true, true, false);
        return rows;
    }

    /// <summary>
    /// "ERD 28R, CM 015" and "CM 015, ERD 28R" are one instruction: the entry stays and is flown at 1,500 ft until the leg's own
    /// descent, on an aircraft in a phase (the same entry given before) and on one in none alike, a snapshot restore before the
    /// entry starts included.
    /// </summary>
    [Theory]
    [MemberData(nameof(EntriesWithAnAltitude))]
    public void PatternEntryCommaAltitude_FliesTheEntryAtTheAltitude(string entry, string altitude, bool altitudeFirst, bool inPhase, bool restore)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: entry.Contains("28R", StringComparison.Ordinal));
        if (inPhase)
        {
            SendOk(engine, ac, entry);
            engine.TickOneSecond();
            Assert.NotNull(ac.Phases?.CurrentPhase);
        }

        ac.PendingWarnings.Clear();
        SendOk(engine, ac, altitudeFirst ? $"{altitude}, {entry}" : $"{entry}, {altitude}");
        Assert.Equal(1500, ac.Targets.AssignedAltitude);
        Assert.DoesNotContain(ac.PendingWarnings, w => w.Contains("cancelled", StringComparison.Ordinal));
        if (restore)
        {
            // Before the entry starts: its level crosses the restore with it.
            Assert.Equal(PhaseStatus.Pending, ac.Phases?.CurrentPhase?.Status);
            ac = Restore(engine, ac);
        }

        Assert.InRange(LevelAtTheLeg(engine, ac), 1450, 1550);
    }

    private void SendOk(SimulationEngine engine, AircraftState ac, string text)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        Assert.True(result.Success, result.Message);
    }

    /// <summary>The aircraft replaced in the engine by its own snapshot.</summary>
    private static AircraftState Restore(SimulationEngine engine, AircraftState ac)
    {
        var restored = AircraftState.FromSnapshot(ac.ToSnapshot(), null);
        engine.World.RemoveAircraft(ac.Callsign);
        engine.World.AddAircraft(restored);
        return restored;
    }

    /// <summary>Flies the pattern entry to its end: the lowest altitude on it, which it also has as the leg it joins begins.</summary>
    private double LevelAtTheLeg(SimulationEngine engine, AircraftState ac)
    {
        double lowest = double.MaxValue;
        for (int t = 0; t < 900; t++)
        {
            engine.TickOneSecond();
            if (ac.Phases?.CurrentPhase is PatternEntryPhase)
            {
                lowest = Math.Min(lowest, ac.Altitude);
            }
            else if (lowest < double.MaxValue)
            {
                _output.WriteLine($"lowest on the entry {lowest:F0}, {ac.Altitude:F0} at {ac.Phases?.CurrentPhase?.Name}");
                Assert.InRange(ac.Altitude, lowest - 50, lowest + 50);
                return lowest;
            }
        }

        Assert.Fail("the aircraft never flew the pattern entry to its end");
        return 0;
    }

    /// <summary>A final entry flies the glideslope, so an altitude beside it, in either order, refuses the transmission whole.</summary>
    [Theory]
    [InlineData("EF 28R, CM 015", "climb and maintain 1,500", false)]
    [InlineData("EF 28R, CM 015", "climb and maintain 1,500", true)]
    [InlineData("CM 015, EF 28R", "climb and maintain 1,500", false)]
    [InlineData("CM 015, EF 28R", "climb and maintain 1,500", true)]
    [InlineData("EF 28R, DM 015", "descend and maintain 1,500", false)]
    public void FinalEntryWithAnAltitude_RefusesWhole(string text, string command, bool inPhase)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: true);
        if (inPhase)
        {
            SendOk(engine, ac, "ERD 28R");
            engine.TickOneSecond();
        }

        Phase? before = ac.Phases?.CurrentPhase;
        CommandResult result = engine.SendCommand(ac.Callsign, text);

        Assert.False(result.Success, result.Message);
        Assert.Equal($"unable {command}: a final entry flies the glideslope", result.Message);
        Assert.Same(before, ac.Phases?.CurrentPhase);
        Assert.Null(ac.Targets.AssignedAltitude);
        Assert.DoesNotContain(ac.Queue.Blocks, b => !b.IsApplied);
    }

    /// <summary>
    /// The altitude beside an entry belongs to that entry: cancelled by a lone climb, or replaced by an entry to another runway,
    /// it is gone; the same entry given again bare keeps it.
    /// </summary>
    [Theory]
    [InlineData("ERD 28R, CM 015", "CM 030", "ERD 28R", 1009)]
    [InlineData("ERD 28R, CM 015", "DM 020", "ERD 28R", 1009)]
    [InlineData("ERD 28R, CM 015", null, "ERD 28R", 1500)]
    [InlineData("ERD 28R, CM 015", "FH 180", "ERD 28R", 1500)]
    public void AltitudeBesideAnEntry_StaysWithThatEntry(string first, string? between, string again, int level)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: true);
        SendOk(engine, ac, first);
        engine.TickOneSecond();
        if (between is not null)
        {
            SendOk(engine, ac, between);
            engine.TickOneSecond();
        }

        SendOk(engine, ac, again);

        Assert.InRange(LevelAtTheLeg(engine, ac), level - 30, level + 30);
    }

    /// <summary>An entry to another runway flies that runway's own altitude, also after a vector or a restore in between.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("FH 360", false)]
    [InlineData(null, true)]
    public void AltitudeBesideAnEntry_IsNotCarriedToAnotherRunway(string? between, bool restore)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: false);
        SendOk(engine, ac, "ERD 28R, CM 015");
        engine.TickOneSecond();
        if (between is not null)
        {
            SendOk(engine, ac, between);
            engine.TickOneSecond();
        }

        ac = restore ? Restore(engine, ac) : ac;
        SendOk(engine, ac, "ELD 28L");

        Assert.Null(ac.Pattern.AltitudeOverrideFt);
        Assert.InRange(LevelAtTheLeg(engine, ac), 579, 639);
    }

    /// <summary>A queued "CM 015, ERD 28R" fires as the entry at 1,500 ft, live and after a snapshot restore.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QueuedAltitudeCommaPatternEntry_FliesTheEntryAtTheAltitude(bool restore)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: true);
        SendOk(engine, ac, "ONHO CM 015, ERD 28R");
        ac = restore ? Restore(engine, ac) : ac;

        ac.Track.HandoffAccepted = true;

        Assert.InRange(LevelAtTheLeg(engine, ac), 1450, 1550);
    }

    /// <summary>
    /// A base entry with no distance, from the wrong side: "CM 015, ERB 28R" crosses midfield exactly as "ERB 28R, CM 015" does.
    /// </summary>
    [Theory]
    [InlineData("ERB 28R", false)]
    [InlineData("ELB 28L", true)]
    public void AltitudeCommaWrongSideBaseEntry_CrossesMidfieldAsTheOtherOrderDoes(string entry, bool north)
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north);
        (SimulationEngine otherEngine, AircraftState other) = AirborneNearOak(north);
        SendOk(engine, ac, $"CM 015, {entry}");
        SendOk(otherEngine, other, $"{entry}, CM 015");
        Assert.Equal(1500, Assert.Single(other.Phases!.Phases.OfType<MidfieldCrossingPhase>()).Waypoints?.PatternAltitude);
        Assert.Equal(1500, Assert.Single(ac.Phases!.Phases.OfType<MidfieldCrossingPhase>()).Waypoints?.PatternAltitude);

        for (int t = 0; t < 400; t++)
        {
            engine.TickOneSecond();
            otherEngine.TickOneSecond();
            Assert.Equal(other.Altitude, ac.Altitude, 3);
        }
    }

    /// <summary>
    /// A climb on the 28R circuit is that circuit's altitude, not the one of the pattern "COPT MLT 28L" armed for the next: the
    /// entry to 28R given again keeps it.
    /// </summary>
    [Fact]
    public void AltitudeOnACircuitWithAnotherRunwayArmed_StaysWithTheFlownRunway()
    {
        (SimulationEngine engine, AircraftState ac) = AirborneNearOak(north: true);
        SendOk(engine, ac, "ERD 28R");
        for (int t = 0; (t < 900) && (ac.Phases?.CurrentPhase is not DownwindPhase); t++)
        {
            engine.TickOneSecond();
        }

        SendOk(engine, ac, "COPT MLT 28L");
        Assert.Equal("28L", ac.Phases?.PatternRunway?.Designator);
        SendOk(engine, ac, "CM 015");
        SendOk(engine, ac, "ERD 28R");

        Assert.Equal(1500, ac.Pattern.AltitudeOverrideFt);
        Assert.Equal(1500, ac.Phases!.Phases.OfType<DownwindPhase>().First().Waypoints?.PatternAltitude);
    }
}

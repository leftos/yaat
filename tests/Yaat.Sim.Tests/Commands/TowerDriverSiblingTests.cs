using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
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
}

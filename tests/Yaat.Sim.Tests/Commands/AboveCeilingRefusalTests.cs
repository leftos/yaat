using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// An altitude above the type's ceiling is refused when it is issued: the pilot says "unable 17000, maximum altitude 13000"
/// and nothing the command would set is applied, in every path that assigns an altitude (CM, CFIX, CVIA, CTO, PTAC, CMTR),
/// conditional and queued blocks included. An altitude at the ceiling, an at-or-below bound and any descent are flown. Real
/// profiles (C172 13,000, SR22 18,000, B738), real navdata near KOAK, KSFO's TRUKN2 and IR-149.
/// </summary>
public sealed class AboveCeilingRefusalTests
{
    private readonly ITestOutputHelper _output;

    public AboveCeilingRefusalTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    private static AircraftState Airborne(string type, double altitude)
    {
        var ac = new AircraftState
        {
            Callsign = "N172SP",
            AircraftType = type,
            Position = new LatLon(37.70, -122.10),
            TrueHeading = new TrueHeading(270),
            TrueTrack = new TrueHeading(270),
            Altitude = altitude,
            IndicatedAirspeed = 110,
            FlightPlan = new AircraftFlightPlan
            {
                FlightRules = "IFR",
                HasFlightPlan = true,
                Departure = "KSAC",
                Destination = "OAK",
            },
        };
        ac.Targets.TargetTrueHeading = new TrueHeading(270);
        ac.Targets.TargetAltitude = altitude;
        ac.Targets.AssignedAltitude = altitude;
        return ac;
    }

    private CommandResult Send(AircraftState aircraft, string text)
    {
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, $"'{text}' should parse: {parsed.Reason}");
        CommandResult result = CommandDispatcher.DispatchCompound(parsed.Value!, aircraft, TestDispatch.Context(new SerializableRandom(1)));
        _output.WriteLine($"{text} -> success={result.Success} message={result.Message} unable={result.PilotUnable?.Terminal}");
        return result;
    }

    /// <summary>An expected refusal: the instructor's message, the pilot's terminal line, and the end of the spoken line.</summary>
    private sealed record Refusal(string Message, string Terminal, string SpokenTail);

    private static readonly Refusal C172At17000 = new(
        "Unable 17000, maximum altitude 13000.",
        "unable 17000, maximum altitude 13000.",
        ", unable one seven thousand, maximum altitude one three thousand."
    );

    private static readonly Refusal C172At15000 = new(
        "Unable 15000, maximum altitude 13000.",
        "unable 15000, maximum altitude 13000.",
        ", unable one five thousand, maximum altitude one three thousand."
    );

    private static readonly Refusal Sr22AtFl200 = new(
        "Unable FL200, maximum altitude FL180.",
        "unable FL200, maximum altitude FL180.",
        ", unable flight level two zero zero, maximum altitude flight level one eight zero."
    );

    private static void AssertRefused(CommandResult result, Refusal expected)
    {
        Assert.False(result.Success);
        Assert.Equal(expected.Message, result.Message);
        PilotSpeechText unable = Assert.IsType<PilotSpeechText>(result.PilotUnable);
        Assert.Equal(expected.Terminal, unable.Terminal);
        Assert.EndsWith(expected.SpokenTail, unable.Tts);
    }

    private static AircraftState LinedUpC172(out LinedUpAndWaitingPhase luaw)
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("OAK", "30"));
        var ac = new AircraftState
        {
            Callsign = "N172SP",
            AircraftType = "C172",
            Position = new LatLon(37.7015, -122.2214),
            TrueHeading = new TrueHeading(310),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", FlightRules = "IFR" },
            Phases = new PhaseList { AssignedRunway = runway },
        };
        luaw = new LinedUpAndWaitingPhase();
        ac.Phases.Add(luaw);
        ac.Phases.Start(CommandDispatcher.BuildMinimalContext(ac, ActiveRunways.Empty));
        return ac;
    }

    [Fact]
    public void Cm_C172To17000_IsRefusedWithMaximumAltitude()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CM 170");

        AssertRefused(result, C172At17000);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.Equal(5000, ac.Targets.TargetAltitude);
    }

    [Fact]
    public void Cm_C172To13000_IsAccepted()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CM 130");

        Assert.True(result.Success, result.Message);
        Assert.Equal(13000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dm_C172From15000_IsAccepted()
    {
        AircraftState ac = Airborne("C172", 15000);

        CommandResult result = Send(ac, "DM 050");

        Assert.True(result.Success, result.Message);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Cfix_C172AtOrAbove15000_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CFIX SUNOL A150");

        AssertRefused(result, C172At15000);
        Assert.DoesNotContain(ac.Targets.NavigationRoute, f => f.Name == "SUNOL");
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void CmWithAtOrBelow_IsExempt()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CM B170");

        Assert.True(result.Success, result.Message);
        Assert.Equal(17000, ac.Targets.AltitudeCeiling);
    }

    [Fact]
    public void Compound_CmAboveCeilingThenHeading_RejectsTheWholeCommand()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CM 170, FH 180");

        AssertRefused(result, C172At17000);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Conditional_AtFixCmAboveCeiling_IsRefusedAtIssue()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "AT SUNOL CM 170");

        AssertRefused(result, C172At17000);
        Assert.Empty(ac.Queue.Blocks);
    }

    /// <summary>A queued restricted low approach above the ceiling (LA 600 is 60,000 ft) is refused at issue, as CM is.</summary>
    [Fact]
    public void Queued_LaAboveCeilingAfterDirect_IsRefusedAtIssue()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "DCT VPCOL; LA 600");

        Assert.False(result.Success, $"accepted: {result.Message}");
        Assert.StartsWith("Unable ", result.Message);
        Assert.EndsWith("maximum altitude 13000.", result.Message);
        Assert.Empty(ac.Queue.Blocks);
    }

    [Fact]
    public void Queued_CmAboveCeilingAfterHeading_IsRefusedAtIssue()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "FH 180; CM 170");

        AssertRefused(result, C172At17000);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Empty(ac.Queue.Blocks);
    }

    [Fact]
    public void Cto_C172With170_IsRefused()
    {
        AircraftState ac = LinedUpC172(out LinedUpAndWaitingPhase luaw);
        var cto = new ClearedForTakeoffCommand(new RunwayHeadingDeparture(), 17000);

        CommandResult result = DepartureClearanceHandler.TryClearedForTakeoff(cto, ac, luaw, TestDispatch.Context(new SerializableRandom(1)));

        AssertRefused(result, C172At17000);
        Assert.Null(luaw.AssignedAltitude);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    /// <summary>An SR22 at TYDYE on KSFO's TRUKN2 from runways 1, the SID active, filed with the DEDHD transition.</summary>
    private static AircraftState Sr22OnTrukn2()
    {
        (double Lat, double Lon) tydye = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("TYDYE"));
        var ac = new AircraftState
        {
            Callsign = "N22SR",
            AircraftType = "SR22",
            Position = new LatLon(tydye.Lat, tydye.Lon),
            TrueHeading = new TrueHeading(100),
            TrueTrack = new TrueHeading(100),
            Altitude = 3000,
            IndicatedAirspeed = 150,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KSFO",
                Destination = "KLAS",
                Route = "TRUKN2 DEDHD",
                FlightRules = "IFR",
            },
        };
        ac.Procedure.ActiveSidId = "TRUKN2";
        ac.Procedure.DepartureRunway = "01B";
        return ac;
    }

    /// <summary>
    /// A climb via whose assigned top ("except maintain" FL200) is above an SR22's 18,000 is refused as a whole, and no via is
    /// put in force.
    /// </summary>
    [Fact]
    public void Cvia_AssignedTopAboveSr22Ceiling_IsRefused()
    {
        AircraftState ac = Sr22OnTrukn2();

        CommandResult result = Send(ac, "CVIA 200");

        AssertRefused(result, Sr22AtFl200);
        Assert.False(ac.Procedure.SidViaMode);
        Assert.Null(ac.Procedure.ClimbViaTargetFt);
    }

    /// <summary>
    /// TRUKN2 from runways 1 publishes no ceiling on its flown legs, so a bare climb via tops out at YAAT's FL190 stand-in
    /// (<see cref="NavigationCommandHandler.ClimbViaDefaultTopFt"/>), which no one cleared: the SR22 accepts it, and the
    /// physics clamp levels it at its ceiling.
    /// </summary>
    [Fact]
    public void Cvia_DefaultTopOnSidWithNoCeiling_IsAccepted()
    {
        AircraftState ac = Sr22OnTrukn2();

        CommandResult result = Send(ac, "CVIA");

        Assert.True(result.Success, result.Message);
        Assert.True(ac.Procedure.SidViaMode);
        Assert.Equal(NavigationCommandHandler.ClimbViaDefaultTopFt, ac.Procedure.ClimbViaTargetFt);
    }

    /// <summary>
    /// A climb via is judged on the lesser of its top and the filed cruise altitude: "except maintain" FL230 with 10,000 filed
    /// climbs no higher than 10,000, within an SR22's 18,000, and is accepted. No SID reachable from the SR22 spawn publishes a
    /// top above 18,000 (TRUKN2 publishes none), so the top is assigned.
    /// </summary>
    [Fact]
    public void Cvia_TopAboveCeilingWithCruiseBelow_IsAccepted()
    {
        AircraftState ac = Sr22OnTrukn2();
        ac.FiledCruiseAltitudeFt = 10000;
        ac.ClimbViaCruiseCapFt = 10000;

        CommandResult result = Send(ac, "CVIA 230");

        Assert.True(result.Success, result.Message);
        Assert.True(ac.Procedure.SidViaMode);
    }

    /// <summary>"Except maintain" FL230 with FL200 filed is judged at FL200, above an SR22's 18,000, and refused.</summary>
    [Fact]
    public void Cvia_TopAboveCeilingWithCruiseAbove_IsRefusedAtCruise()
    {
        AircraftState ac = Sr22OnTrukn2();
        ac.FiledCruiseAltitudeFt = 20000;
        ac.ClimbViaCruiseCapFt = 20000;

        CommandResult result = Send(ac, "CVIA 230");

        AssertRefused(result, Sr22AtFl200);
        Assert.False(ac.Procedure.SidViaMode);
    }

    /// <summary>
    /// KSJC's TECKY4 from runways 12 publishes TECKY at or above 13,000. A P28A (ceiling 12,000) filed for 6,000 and cleared
    /// "except maintain" 15,000 is judged at the mandatory floor it would have to climb to, 13,000, not at its cruise, and
    /// is refused.
    /// </summary>
    [Fact]
    public void Cvia_PublishedFloorAboveCeilingWithCruiseBelow_IsRefusedAtTheFloor()
    {
        (double Lat, double Lon) nevse = Assert.NotNull(NavigationDatabase.Instance.GetFixPosition("NEVSE"));
        var ac = new AircraftState
        {
            Callsign = "N28PA",
            AircraftType = "P28A",
            Position = new LatLon(nevse.Lat, nevse.Lon),
            TrueHeading = new TrueHeading(90),
            TrueTrack = new TrueHeading(90),
            Altitude = 3000,
            IndicatedAirspeed = 100,
            FlightPlan = new AircraftFlightPlan
            {
                Departure = "KSJC",
                Destination = "KSAC",
                Route = "TECKY4 JFREE",
                FlightRules = "IFR",
            },
            FiledCruiseAltitudeFt = 6000,
            ClimbViaCruiseCapFt = 6000,
        };
        ac.Procedure.ActiveSidId = "TECKY4";
        ac.Procedure.DepartureRunway = "12B";

        CommandResult result = Send(ac, "CVIA 150");

        AssertRefused(
            result,
            new Refusal(
                "Unable 13000, maximum altitude 12000.",
                "unable 13000, maximum altitude 12000.",
                ", unable one three thousand, maximum altitude one two thousand."
            )
        );
        Assert.False(ac.Procedure.SidViaMode);
        Assert.Null(ac.Procedure.ClimbViaTargetFt);
    }

    [Fact]
    public void Cto_C172With170_ThroughDispatch_IsRefused()
    {
        AircraftState ac = LinedUpC172(out LinedUpAndWaitingPhase luaw);

        CommandResult result = Send(ac, "CTO RH 170");

        AssertRefused(result, C172At17000);
        Assert.Null(luaw.AssignedAltitude);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Luaw_CtoThenCmAboveCeiling_IsRefusedAtIssue()
    {
        AircraftState ac = LinedUpC172(out LinedUpAndWaitingPhase luaw);

        CommandResult result = Send(ac, "CTO; CM 170");

        AssertRefused(result, C172At17000);
        Assert.Null(luaw.AssignedAltitude);
        Assert.Empty(ac.Queue.Blocks);
        Assert.IsType<LinedUpAndWaitingPhase>(ac.Phases!.CurrentPhase);
    }

    [Fact]
    public void Dm_C172ClimbingTo17000_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "DM 170");

        AssertRefused(result, C172At17000);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Cm_C172DescendingFromAboveCeiling_IsAccepted()
    {
        AircraftState ac = Airborne("C172", 15000);

        CommandResult result = Send(ac, "CM 140");

        Assert.True(result.Success, result.Message);
        Assert.Equal(14000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Pa_C172AboveCeiling_IsAccepted()
    {
        AircraftState ac = Airborne("C172", 15000);

        CommandResult result = Send(ac, "CM PA");

        Assert.True(result.Success, result.Message);
        Assert.Equal(15000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Exp_C172To17000_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "EXP 170");

        AssertRefused(result, C172At17000);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.False(ac.Procedure.IsExpediting);
    }

    [Fact]
    public void Queued_ExpAboveCeiling_IsRefusedAtIssue()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "FH 180; EXP 170");

        AssertRefused(result, C172At17000);
        Assert.Null(ac.Targets.AssignedMagneticHeading);
        Assert.Empty(ac.Queue.Blocks);
    }

    [Fact]
    public void Wait_CmAboveCeiling_IsRefusedAtIssue()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "WAIT 30; CM 170");

        AssertRefused(result, C172At17000);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Empty(ac.Queue.Blocks);
    }

    [Fact]
    public void CfixB_IsExempt()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CFIX SUNOL B170");

        Assert.True(result.Success, result.Message);
    }

    /// <summary>PA11, the Piper Cub Special, has no aircraft profile and no sibling: no ceiling, so nothing is judged.</summary>
    [Fact]
    public void NoProfileType_IsNotJudged()
    {
        Assert.Null(AircraftPerformance.Ceiling("PA11"));
        AircraftState ac = Airborne("PA11", 5000);

        CommandResult result = Send(ac, "CM 170");

        Assert.True(result.Success, result.Message);
        Assert.Equal(17000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Dctf_C172ConstraintAt170_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "DCTF SUNOL/A170");

        AssertRefused(result, C172At17000);
        Assert.DoesNotContain(ac.Targets.NavigationRoute, f => f.Name == "SUNOL");
    }

    [Fact]
    public void Capp_C172CrossingAt170_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "CAPP DCT SUNOL CFIX A170 ILS28R");

        AssertRefused(result, C172At17000);
        Assert.Null(ac.Phases);
    }

    [Fact]
    public void Xmtr_C172To24000_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "XMTR KTCM 24000");

        AssertRefused(
            result,
            new Refusal(
                "Unable FL240, maximum altitude 13000.",
                "unable FL240, maximum altitude 13000.",
                ", unable flight level two four zero, maximum altitude one three thousand."
            )
        );
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    /// <summary>An R44, a piston helicopter with a 14,000 ft ceiling, cleared for takeoff from present position to 17,000.</summary>
    [Fact]
    public void Ctopp_R44To170_IsRefused()
    {
        var ac = new AircraftState
        {
            Callsign = "N44RH",
            AircraftType = "R44",
            Position = new LatLon(37.7015, -122.2214),
            TrueHeading = new TrueHeading(310),
            Altitude = 6,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", FlightRules = "VFR" },
        };

        CommandResult result = Send(ac, "CTOPP 340 170");

        AssertRefused(
            result,
            new Refusal(
                "Unable 17000, maximum altitude 14000.",
                "unable 17000, maximum altitude 14000.",
                ", unable one seven thousand, maximum altitude one four thousand."
            )
        );
        Assert.True(ac.IsOnGround);
        Assert.Null(ac.Targets.AssignedAltitude);
    }

    [Theory]
    [InlineData("CM 170")]
    [InlineData("WAIT 30; CM 170")]
    public void JudgeAtIssue_CmAboveCeiling_IsRefused(string text)
    {
        AircraftState ac = Airborne("C172", 5000);
        ParseResult<CompoundCommand> parsed = CommandParser.ParseCompound(text);
        Assert.True(parsed.IsSuccess, parsed.Reason);

        IssueJudgement judgement = CommandDispatcher.JudgeAtIssue(
            parsed.Value!,
            ac,
            TestDispatch.Context(new SerializableRandom(1)),
            earlierPrerequisitePends: false
        );

        CommandResult refusal = Assert.IsType<CommandResult>(judgement.Refusal);
        AssertRefused(refusal, C172At17000);
        Assert.Empty(ac.DeferredDispatches);
        Assert.Empty(ac.Queue.Blocks);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Ptac_C172With170_IsRefused()
    {
        AircraftState ac = Airborne("C172", 5000);

        CommandResult result = Send(ac, "PTAC 280 170 ILS28R");

        AssertRefused(result, C172At17000);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
        Assert.Null(ac.Phases);
    }

    [Fact]
    public void Cmtr_C172With170_IsRefused()
    {
        Yaat.Sim.Data.MilitaryRoutes.MilitaryRoute route = Assert.IsType<Yaat.Sim.Data.MilitaryRoutes.MilitaryRoute>(
            NavigationDatabase.Instance.GetMilitaryRoute("IR149")
        );
        LatLon entry = route.Points[0].Position;
        AircraftState ac = Airborne("C172", 5000);
        ac.Position = new LatLon(entry.Lat - 0.2, entry.Lon);

        CommandResult result = Send(ac, "CMTR IR149 170");

        AssertRefused(result, C172At17000);
        Assert.Null(ac.MilitaryRoute.Designator);
        Assert.Equal(5000, ac.Targets.AssignedAltitude);
    }

    [Fact]
    public void Cm_B738ToFl350_IsAccepted()
    {
        AircraftState ac = Airborne("B738", 20000);

        CommandResult result = Send(ac, "CM 350");

        Assert.True(result.Success, result.Message);
        Assert.Equal(35000, ac.Targets.AssignedAltitude);
    }
}

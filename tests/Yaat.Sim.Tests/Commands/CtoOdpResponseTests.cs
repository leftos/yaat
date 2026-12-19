using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// YAAT-3884: what a textual obstacle departure (<c>CTO ODP31</c>, <c>CTO ODP14 200</c>, <c>CTO VCOA31</c>) says back: the
/// clearance's suffix, the pilot's readback, the status line, and the takeoff fold beside it at KMER.
/// </summary>
public class CtoOdpResponseTests
{
    private readonly ITestOutputHelper _output;

    public CtoOdpResponseTests(ITestOutputHelper output)
    {
        _output = output;
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Suffix_Odp_SaysObstacleDepartureProcedure() =>
        Assert.Equal(", obstacle departure procedure", DepartureClearanceHandler.FormatDepartureInstructionSuffix(new OdpDeparture("31", null)));

    [Fact]
    public void Suffix_OdpWithHeading_AddsTheHeading()
    {
        Assert.Equal(
            ", obstacle departure procedure, heading 090",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new OdpDeparture("14", new MagneticHeading(90)))
        );
    }

    [Fact]
    public void Suffix_Vcoa_SaysClimbInVisualConditions()
    {
        Assert.Equal(
            ", climb in visual conditions over the airport",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new VcoaDeparture("31"))
        );
    }

    private static PilotSpeechText ReadbackOf(string text)
    {
        ClearedForTakeoffCommand cto = Assert.IsType<ClearedForTakeoffCommand>(CommandParser.Parse(text).Value);
        var ac = new AircraftState
        {
            Callsign = "N436MS",
            AircraftType = "B738",
            Ground = new AircraftGroundOps(),
        };
        ac.FlightPlan.FlightRules = "IFR";
        ac.Procedure.DepartureRunway = cto.Runway;
        CompoundCommand compound = new([new ParsedBlock(null, [cto])]);
        PilotSpeechText readback = PilotResponder.BuildReadback(compound, ac, ActiveRunways.Empty)!;
        return readback;
    }

    [Fact]
    public void Readback_Odp_SaysObstacleDepartureProcedure()
    {
        PilotSpeechText readback = ReadbackOf("CTO ODP31");

        Assert.Contains("obstacle departure procedure", readback.Terminal);
        Assert.Contains("obstacle departure procedure", readback.Tts);
    }

    [Fact]
    public void Readback_OdpWithHeading_SaysTheHeadingInBothForms()
    {
        var heading = new MagneticHeading(200);
        PilotSpeechText readback = ReadbackOf("CTO ODP14 200");

        Assert.Contains($"obstacle departure procedure, heading {PhraseologyVerbalizer.HeadingNumber(heading)}", readback.Terminal);
        Assert.Contains($"obstacle departure procedure, heading {PhraseologyVerbalizer.HeadingDigits(heading)}", readback.Tts);
    }

    [Fact]
    public void Readback_Vcoa_SaysClimbInVisualConditions()
    {
        PilotSpeechText readback = ReadbackOf("CTO VCOA31");

        Assert.Contains("climb in visual conditions over the airport", readback.Terminal);
        Assert.Contains("climb in visual conditions over the airport", readback.Tts);
    }

    private static string StatusOf(DepartureInstruction departure) =>
        AircraftStatusDescriber
            .Describe(
                new AircraftStatusDescriber.AircraftStatusView
                {
                    CurrentPhase = "InitialClimb",
                    DepartureRunway = "31",
                    Departure = departure,
                    TargetAltitude = 3000,
                }
            )
            .Text;

    [Fact]
    public void Status_Odp_NamesTheRunway() => Assert.Equal("Departing 31, ODP 31, ↑ 3,000", StatusOf(new OdpDeparture("31", null)));

    [Fact]
    public void Status_OdpWithHeading_AddsTheHeading() =>
        Assert.Equal("Departing 31, ODP 31, hdg 270, ↑ 3,000", StatusOf(new OdpDeparture("31", new MagneticHeading(270))));

    [Fact]
    public void Status_Vcoa_NamesTheRunway() => Assert.Equal("Departing 31, VCOA 31, ↑ 3,000", StatusOf(new VcoaDeparture("31")));

    [Fact]
    public void Status_OdpWithTurn() => Assert.Equal("Departing 31, ODP 31 TL, ↑ 3,000", StatusOf(new OdpDeparture("31", null, TurnDirection.Left)));

    [Fact]
    public void Status_VcoaWithTurn() => Assert.Equal("Departing 31, VCOA 31 TR, ↑ 3,000", StatusOf(new VcoaDeparture("31", TurnDirection.Right)));

    [Fact]
    public void Suffix_OdpWithTurn()
    {
        Assert.Equal(
            ", obstacle departure procedure, turn left",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new OdpDeparture("32", null, TurnDirection.Left))
        );
        Assert.Equal(
            ", obstacle departure procedure, turn left heading 270",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new OdpDeparture("32", new MagneticHeading(270), TurnDirection.Left))
        );
        Assert.Equal(
            DepartureClearanceHandler.VcoaSuffix + ", turn right",
            DepartureClearanceHandler.FormatDepartureInstructionSuffix(new VcoaDeparture("32", TurnDirection.Right))
        );
    }

    [Fact]
    public void Readback_OdpWithTurn_LeadsWithTheTurnThenTheRunway()
    {
        PilotSpeechText readback = ReadbackOf("CTO ODP32 TL");

        Assert.Equal("turn left, runway 32, cleared for takeoff", readback.Terminal);
        Assert.Equal("turn left, runway three two, cleared for takeoff, november four three six mike sierra.", readback.Tts);
    }

    [Fact]
    public void Readback_OdpWithTurnAndHeading()
    {
        PilotSpeechText readback = ReadbackOf("CTO ODP32 TL 270");

        Assert.Equal("turn left heading 270, runway 32, cleared for takeoff", readback.Terminal);
        Assert.Equal("turn left heading two seven zero, runway three two, cleared for takeoff, november four three six mike sierra.", readback.Tts);
    }

    /// <summary>An IFR jet lined up on KMER 31, in an engine with the MER runway fixture.</summary>
    private static (SimulationEngine Engine, AircraftState Aircraft) LinedUpAtMerced31()
    {
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("KMER", "31"));
        AircraftState ac = LinedUpAircraft.On(runway, "ODPF1");
        ac.FlightPlan.Departure = "KMER";
        ac.FlightPlan.FlightRules = "IFR";
        ac.FlightPlan.Altitude = PlannedAltitude.Ifr(9000);

        var groundData = new TestAirportGroundData();
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "cto-odp-fold",
                ScenarioName = "cto-odp-fold",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "MER",
            },
        };
        engine.World.GroundLayout = groundData.GetLayout("MER");
        engine.World.ReactionDelayRng = new SerializableRandom(42);
        engine.World.AddAircraft(ac);
        return (engine, ac);
    }

    private CommandResult Send(SimulationEngine engine, AircraftState ac, string text)
    {
        CommandResult result = engine.SendCommand(ac.Callsign, text);
        _output.WriteLine($"{text}: Success={result.Success} Message={result.Message}");
        return result;
    }

    [Fact]
    public void Fold_OdpThenHeading_IsRefusedAsAlreadyAssigned()
    {
        (SimulationEngine engine, AircraftState ac) = LinedUpAtMerced31();

        CommandResult result = Send(engine, ac, "CTO ODP31, H270");

        Assert.False(result.Success);
        Assert.Contains("the takeoff clearance already assigns obstacle departure procedure", result.Message);
    }

    [Fact]
    public void Fold_OdpThenClimb_FoldsTheAltitude()
    {
        (SimulationEngine engine, AircraftState ac) = LinedUpAtMerced31();

        CommandResult result = Send(engine, ac, "CTO ODP31, CM 50");

        Assert.True(result.Success, result.Message);
        Assert.Equal(5000, Assert.Single(ac.Phases!.Phases.OfType<InitialClimbPhase>()).AssignedAltitude);
    }
}
